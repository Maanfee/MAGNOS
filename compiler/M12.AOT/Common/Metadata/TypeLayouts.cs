using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.CodeGen;
using M12.AOT.Compilation;
using M12.AOT.IL;
using M12.AOT.Runtime;
using static M12.AOT.Metadata.MetadataQueries;
using static M12.AOT.Metadata.SignatureTypes;

namespace M12.AOT.Metadata;

/// <summary>Step 3: field offsets, object sizes, and the unit's static fields.</summary>
internal sealed class TypeLayouts(CompilationUnit unit, UnitTypes types, ObjectModel om)
{
    private readonly MetadataReader mdReader = unit.Reader;
    private readonly RuntimeProfile runtime = unit.Runtime;

    // A field's byte size and signedness are not kept here: the code generator
    // reads them off instr.ResultType (set by Verifier.cs's resolveFieldKind
    // from the same ResolveTypeSize data this step computes offsets from).
    public readonly Dictionary<int, int> FieldOffset = new();
    public readonly Dictionary<TypeDefinitionHandle, int> ObjectSize = new();
    /// <summary>By constructor token: the type it constructs.</summary>
    public readonly Dictionary<int, TypeDefinitionHandle> ConstructedType = new();
    /// <summary>A struct's fields in order, a nested struct's flattened into them.</summary>
    private readonly Dictionary<TypeDefinitionHandle, StructFieldInfo[]> structFields = new();

    // A static field belongs to no instance and is not part of any object's
    // layout: each one gets its own symbol, m12_sfld_{Type}_{Field} (defined
    // in step 7), sized to its real type. Its initial value is zero, the
    // constant a simple .cctor stores (StaticInitialValue), or whatever a
    // real .cctor stores when it runs (lazily, on first access).
    public readonly Dictionary<int, string> StaticLabel = new();
    // Real byte size of each static field (1/2/4/8, or a struct's size):
    // step 7 reserves exactly this much storage, and LdSFld/StSFld access it
    // at that width (their size and signedness come from instr.ResultType).
    public readonly Dictionary<int, int> StaticSize = new();
    // [ThreadStatic] fields: their storage is in section m12_tls, the main
    // thread's copy; every other thread has its own (docs/Threads.md).
    public readonly HashSet<int> ThreadStatic = new();

    // Initial values of static fields whose .cctor is only "ldc.i4 X; stsfld
    // F" pairs (e.g. `public static bool DebugMode = false;`, `= true;`, any
    // int/bool/byte constant): resolved by the compiler and written straight
    // into .data (instead of .bss, which is zero) - no code runs for them. A
    // .cctor that does anything else is compiled and runs lazily
    // (StaticConstructors.Lazy, CctorRuntimeGenerator.CctorFile).
    public readonly Dictionary<int, int> StaticInitialValue = new();

    // Labels of static fields that hold a heap-managed reference
    // (Object/Array - see GcRefKind): registered as GC roots in step 9.
    // Without them the first collection would free every array that lives
    // only in a static field (the kernel's permanent tables) - data corruption.
    public readonly List<string> StaticRootLabels = new();
    // struct-typed static fields: (label, struct type) - their inner object
    // references are added to StaticRootLabels as label+offset once every
    // layout is known (after the ComputeLayoutFor loop)
    private readonly List<(string Label, TypeDefinitionHandle Type)> staticStructRoots = new();
    private readonly HashSet<TypeDefinitionHandle> layoutComputed = new();

    public void Compute()
    {
        foreach (var typeHandle in mdReader.TypeDefinitions)
        {
            ComputeLayoutFor(typeHandle);

            var type = mdReader.GetTypeDefinition(typeHandle);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = mdReader.GetMethodDefinition(methodHandle);
                string methodName = mdReader.GetString(method.Name);
                if (methodName != ".ctor")
                    continue;

                int ctorToken = MetadataTokens.GetToken(methodHandle);
                ConstructedType[ctorToken] = typeHandle;
            }
        }

        foreach (var (label, sty) in staticStructRoots)
        {
            var offs = new List<int>();
            AddStructRefOffsets(sty, 0, offs);
            foreach (int off in offs)
                StaticRootLabels.Add(off == 0 ? label : $"{label}+{off}");
        }
    }

    // Instance fields are laid out with their real sizes (ResolveTypeSize):
    // each field is aligned to its own size (at most 8) and the type's total
    // size is rounded up to its largest alignment, as for a C struct.
    //
    // Inheritance-aware layout: every class (not a struct, not an interface)
    // starts with its header (offset 0: the type descriptor pointer that
    // newobj writes and callvirt reads); its own fields start after the
    // header (a root class) or after the end of its base's fields (a derived
    // class - ObjectSize of the base, computed recursively and memoized
    // here). A struct has no header and no base.
    private int ComputeLayoutFor(TypeDefinitionHandle typeHandle)
    {
        if (layoutComputed.Contains(typeHandle))
            return ObjectSize.TryGetValue(typeHandle, out var cached) ? cached : 0;
        layoutComputed.Add(typeHandle); // before recursing: a broken / cyclic hierarchy cannot loop

        var type = mdReader.GetTypeDefinition(typeHandle);
        string typeNameForFields = mdReader.GetString(type.Name); // short name - kept for diagnostics only
        string qNameForFields = types.LabelName[typeHandle];
        bool isStructHere = types.IsStruct.TryGetValue(typeHandle, out var s) && s;
        bool isInterfaceHere = types.IsInterface.TryGetValue(typeHandle, out var i) && i;
        var structFieldList = new List<StructFieldInfo>();

        int offset;
        if (isStructHere || isInterfaceHere)
        {
            offset = 0;
        }
        else if (types.BaseOf.TryGetValue(typeHandle, out var baseHandle) && baseHandle.HasValue)
        {
            offset = ComputeLayoutFor(baseHandle.Value);
        }
        else
        {
            offset = om.ExternalBaseSize(typeHandle);   // header (+ exception message / delegate target+function)
        }

        int maxAlign = 1;
        int fieldsFrom = UnitTypes.ExplicitLayout(type) ? offset : 0;     // a class: after its base
        foreach (var fieldHandle in type.GetFields())
        {
            var field = mdReader.GetFieldDefinition(fieldHandle);
            int ftoken = MetadataTokens.GetToken(fieldHandle);

            if ((field.Attributes & FieldAttributes.Static) != 0)
            {
                // A literal field (a const, or an enum member such as
                // VGAColor.Black = 0) needs no storage: the C# compiler
                // substitutes its value (ldc.i4) at every use and never emits
                // ldsfld for it. Without this check an enum's members (typed
                // as the enum itself, a value type) would be mistaken for
                // struct-typed static fields.
                if ((field.Attributes & (FieldAttributes.Literal | FieldAttributes.HasFieldRVA)) != 0)   // const, or array-initializer data (read only via ldtoken: m12_fdata_*)
                    continue;

                bool threadStatic = field.GetCustomAttributes().Any(a => IsAttribute(mdReader, a, "System", "ThreadStaticAttribute"));
                if (threadStatic)
                    runtime.Require(RuntimeCapability.Threads);
                string fieldName = mdReader.GetString(field.Name);
                var sblob = mdReader.GetBlobReader(field.Signature);
                sblob.ReadSignatureHeader();
                var peekReader = sblob; // BlobReader is a struct: this is an independent copy
                byte peek = peekReader.ReadByte();
                string sfldLabel = SymbolMangler.StaticField(qNameForFields, fieldName);
                // A struct-typed static is plain storage of the struct's size
                // (LdSFld/StSFld treat it like a struct field: address +
                // copy). Object references INSIDE it become GC static roots
                // after all layouts are known (staticStructRoots below). This
                // used to throw - and abort the whole compilation.
                if (peek == 0x11 && peekReader.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } sth && !threadStatic
                    && types.IsStruct.TryGetValue((TypeDefinitionHandle)sth, out var sIsStruct) && sIsStruct)
                    staticStructRoots.Add((sfldLabel, (TypeDefinitionHandle)sth));
                StaticLabel[ftoken] = sfldLabel;
                if (threadStatic)
                    ThreadStatic.Add(ftoken);

                // Read the signature once more with ResolveTypeSize: the
                // reference kind (GC roots) and the real size of the field.
                var rkBlob = mdReader.GetBlobReader(field.Signature);
                rkBlob.ReadSignatureHeader();
                int sfldSize = ResolveTypeSize(ref rkBlob, types.StructSizes, out var sfldRefKind, out _, out _, out _, out _);
                StaticSize[ftoken] = sfldSize;
                if (sfldRefKind != GcRefKind.None && !threadStatic)      // (a thread's copies: user_gc_runtime.asm)
                    StaticRootLabels.Add(sfldLabel);
                continue;
            }

            var blob = mdReader.GetBlobReader(field.Signature);
            blob.ReadSignatureHeader();
            // Only the size is needed for the layout here: a field's
            // kind / width / signedness are resolved by Verifier.cs's
            // resolveFieldKind when the field is accessed. A struct also
            // records each field's GcRefKind (structFields); a nested struct field is
            // flattened into its own reference fields.
            var typeAt = blob;
            int size = ResolveTypeSize(ref blob, types.StructSizes, out var fieldKind, out _, out _, out _, out _);

            // natural alignment, at most 8 (a nested struct field aligns like
            // its widest member - same rule as the struct-size pre-pass)
            int falign = types.FieldAlign(typeAt, size);
            int end = offset;
            offset = types.FieldPlace(type, field, offset - fieldsFrom, ref falign) + fieldsFrom;
            FieldOffset[ftoken] = offset;
            if (isStructHere)
            {
                var nb = mdReader.GetBlobReader(field.Signature);
                nb.ReadSignatureHeader();
                if (nb.ReadByte() == 0x11 && nb.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } nth
                    && types.IsStruct.TryGetValue((TypeDefinitionHandle)nth, out var nIsStruct) && nIsStruct)
                {
                    ComputeLayoutFor((TypeDefinitionHandle)nth);
                    foreach (var inner in structFields[(TypeDefinitionHandle)nth])
                        structFieldList.Add(new StructFieldInfo(offset + inner.Offset, inner.Size, inner.Kind));
                }
                else
                    structFieldList.Add(new StructFieldInfo(offset, size, fieldKind));
            }
            offset = Math.Max(end, offset + size);
            if (falign > maxAlign) maxAlign = falign;
        }

        if (isStructHere)
            structFields[typeHandle] = structFieldList.ToArray();
        // a field over a reference would hide it from the collector (.NET:
        // TypeLoadException): only a reference may lie at another's offset
        if (isStructHere && UnitTypes.ExplicitLayout(type))
            foreach (var r in structFieldList)
                foreach (var f in structFieldList)
                    if (r.Kind != GcRefKind.None && r.Offset < f.Offset + f.Size && f.Offset < r.Offset + r.Size && (f.Offset != r.Offset || f.Kind != r.Kind))
                        throw new NotSupportedException($"{typeNameForFields}: an explicit layout with a field over an object reference");

        int total = Math.Max(AlignUp(offset, maxAlign), isStructHere ? type.GetLayout().Size : fieldsFrom + type.GetLayout().Size);
        ObjectSize[typeHandle] = total;
        return total;
    }

    // GC roots inside struct-typed statics: every object/array reference
    // field of the struct, recursively through nested structs, registered
    // as `label+offset` (the GC root list holds slot ADDRESSES).
    private void AddStructRefOffsets(TypeDefinitionHandle th, int baseOff, List<int> acc)
    {
        foreach (var fh in mdReader.GetTypeDefinition(th).GetFields())
        {
            var fd = mdReader.GetFieldDefinition(fh);
            if ((fd.Attributes & FieldAttributes.Static) != 0)
                continue;
            int off = baseOff + FieldOffset[MetadataTokens.GetToken(fh)];
            var fb = mdReader.GetBlobReader(fd.Signature);
            fb.ReadSignatureHeader();
            var peekB = fb;
            if (peekB.ReadByte() == 0x11 && peekB.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } nth
                && types.IsStruct.TryGetValue((TypeDefinitionHandle)nth, out var nIsStruct) && nIsStruct)
            {
                AddStructRefOffsets((TypeDefinitionHandle)nth, off, acc);
                continue;
            }
            ResolveTypeSize(ref fb, types.StructSizes, out var rk, out _, out _, out _, out _);
            if (rk != GcRefKind.None)
                acc.Add(off);
        }
    }
}
