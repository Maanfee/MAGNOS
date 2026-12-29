using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.CodeGen;
using M12.AOT.Compilation;
using static M12.AOT.Metadata.MetadataQueries;
using static M12.AOT.Metadata.SignatureTypes;

namespace M12.AOT.Metadata;

/// <summary>
/// Step 1: the unit's types: the name each has in labels, its base class,
/// interface or struct, and the size of every struct.
/// </summary>
internal sealed class UnitTypes(CompilationUnit unit)
{
    private readonly MetadataReader mdReader = unit.Reader;

    /// <summary>The type's name in labels: its short name, unless another type shares it.</summary>
    public Dictionary<TypeDefinitionHandle, string> LabelName { get; private set; } = new();
    // BaseOf maps every type to the metadata handle of its base class
    // (not just its name) - the layout step (step 3) reads the base's size
    // straight from TypeLayouts.ObjectSize. It is set only when the base is defined in
    // this same assembly; a base outside it (System.Object, ...) means "root
    // class, no local base".
    public readonly Dictionary<TypeDefinitionHandle, TypeDefinitionHandle?> BaseOf = new();
    // IsInterface: newobj / TypeLayouts.ObjectSize / TypeLayouts.FieldOffset never apply to an
    // interface (it is never instantiated) - step 3 skips them.
    public readonly Dictionary<TypeDefinitionHandle, bool> IsInterface = new();
    // Step 1.5: struct sizes (value types of this assembly, derived from
    // System.ValueType), computed before anything else because step 2 (struct
    // parameters / returns) and step 3 (struct fields inside classes, arrays
    // of structs) need them. A struct may contain another struct; sizes are
    // computed in rounds (ComputeStructSizes). A field type that cannot be laid out is a
    // clear NotSupportedException from ResolveTypeSize, never a wrong size.
    public readonly Dictionary<TypeDefinitionHandle, bool> IsStruct = new();
    public readonly Dictionary<TypeDefinitionHandle, int> StructSizes = new();
    // a struct's alignment: its widest member's (at most 8), as .NET and C -
    // a nested struct field aligns by it, not by its whole size
    // (struct { int; struct { short; int } } is 12 bytes, not 16;
    // C# roadmap 2.6)
    private readonly Dictionary<TypeDefinitionHandle, int> structAlign = new();

    public void Collect()
    {
        ResolveLabelNames();

        foreach (var typeHandle in mdReader.TypeDefinitions)
        {
            var type = mdReader.GetTypeDefinition(typeHandle);
            IsInterface[typeHandle] = (type.Attributes & TypeAttributes.Interface) != 0;

            // BaseClass resolution - only set when the base is defined in this
            // same assembly (a TypeDefinition, not a TypeReference like
            // System.Object) - external bases mean "root class, no local base".
            BaseOf[typeHandle] = null;
            // (no try/catch: the cast is guarded by Kind - bad metadata must surface)
            if (!type.BaseType.IsNil && type.BaseType.Kind == HandleKind.TypeDefinition)
                BaseOf[typeHandle] = (TypeDefinitionHandle)type.BaseType;
        }

        foreach (var typeHandle in mdReader.TypeDefinitions)
            IsStruct[typeHandle] = IsValueType(mdReader, mdReader.GetTypeDefinition(typeHandle));
        ComputeStructSizes();
    }

    // Resolve each type's own label-facing name ONCE, up front - short
    // name alone unless another type in this assembly shares it (see
    // SymbolMangler.ResolveTypeNames's own doc comment for why this matters -
    // hand-written boot asm and the build script hardcode a number of
    // unqualified entry-point labels, e.g. m12_Kernel_Init/m12_Shell_Main).
    // Pure metadata read, no dependency on anything computed later.
    private void ResolveLabelNames()
    {
        var typeNameInfo = new Dictionary<TypeDefinitionHandle, (string Namespace, string ShortName)>();
        foreach (var typeHandleForNames in mdReader.TypeDefinitions)
        {
            var typeForNames = mdReader.GetTypeDefinition(typeHandleForNames);
            // A nested type has no namespace of its own: its "namespace" for
            // collision resolution is the enclosing type's full name, so two
            // compiler-generated `<>c` (lambda caches of different classes) get
            // distinct labels instead of one duplicate symbol.
            string nsForNames = mdReader.GetString(typeForNames.Namespace);
            for (var enc = typeForNames; enc.IsNested;)
            {
                enc = mdReader.GetTypeDefinition(enc.GetDeclaringType());
                nsForNames = (mdReader.GetString(enc.Namespace) is { Length: > 0 } encNs ? encNs + "." : "") + mdReader.GetString(enc.Name)
                    + (nsForNames.Length > 0 ? "." + nsForNames : "");
            }
            typeNameInfo[typeHandleForNames] = (nsForNames, mdReader.GetString(typeForNames.Name));
        }
        LabelName = SymbolMangler.ResolveTypeNames(typeNameInfo);
    }

    // [StructLayout] (C# roadmap 4.4, ECMA-335 II.10.1.2, II.22.8, II.22.16):
    // Pack limits the fields' alignment, Size is the least size, and an explicit
    // layout takes each field's own offset ([FieldOffset])
    public static bool ExplicitLayout(TypeDefinition t) => (t.Attributes & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout;

    /// <summary>Where field f of t goes, when the next free byte is `next`.</summary>
    public int FieldPlace(TypeDefinition t, FieldDefinition f, int next, ref int align)
    {
        int pack = t.GetLayout().PackingSize;
        if (pack > 0 && pack < align)
            align = pack;
        if (!ExplicitLayout(t))
            return AlignUp(next, align);
        int at = f.GetOffset();
        return at >= 0 ? at : throw new NotSupportedException($"{mdReader.GetString(t.Name)}.{mdReader.GetString(f.Name)}: an explicit layout without a [FieldOffset]");
    }

    public int FieldAlign(BlobReader fieldType, int size)
    {
        if (fieldType.ReadByte() == 0x11 && fieldType.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } fth
            && structAlign.TryGetValue((TypeDefinitionHandle)fth, out int fa))
            return fa;
        return Math.Max(1, Math.Min(size, 8));
    }

    // Struct sizes. A struct may contain another struct (nested), which can
    // be declared later in the metadata, so sizes are computed in rounds:
    // a struct whose field types are not all known yet waits for the next
    // round. No progress in a round = a cycle (a struct containing itself),
    // reported by ResolveTypeSize's own error below.
    private void ComputeStructSizes()
    {
        var pendingStructs = mdReader.TypeDefinitions.Where(t => IsStruct[t]).ToList();
        while (pendingStructs.Count > 0)
        {
            var next = new List<TypeDefinitionHandle>();
            foreach (var typeHandle in pendingStructs)
            {
                var type = mdReader.GetTypeDefinition(typeHandle);
                if (type.GetCustomAttributes().Any(a => IsAttribute(mdReader, a, "System.Runtime.CompilerServices", "InlineArrayAttribute")))
                    throw new NotSupportedException($"{mdReader.GetString(type.Name)}: an [InlineArray] struct is not supported (docs/Ecma335.md)");
                int soffset = 0;
                int smaxAlign = 1;
                bool ready = true;
                foreach (var fieldHandle in type.GetFields())
                {
                    var field = mdReader.GetFieldDefinition(fieldHandle);
                    if ((field.Attributes & FieldAttributes.Static) != 0)
                        continue;

                    var sblob = mdReader.GetBlobReader(field.Signature);
                    sblob.ReadSignatureHeader();
                    if (!StructFieldTypeKnown(sblob, StructSizes))
                    {
                        ready = false;
                        break;
                    }
                    var typeAt = sblob;
                    int fsize = ResolveTypeSize(ref sblob, StructSizes, out _, out _, out _, out _, out _);

                    // natural alignment, at most 8 - a nested struct field aligns
                    // like its widest member, not like its whole size (same rule
                    // as TypeLayouts.ComputeLayoutFor)
                    int falign = FieldAlign(typeAt, fsize);
                    soffset = Math.Max(soffset, FieldPlace(type, field, soffset, ref falign) + fsize);
                    if (falign > smaxAlign) smaxAlign = falign;
                }
                if (ready)
                {
                    // a struct without fields is one byte, as in .NET: its value
                    // has a place in a field, an array, a local (YieldAwaitable)
                    StructSizes[typeHandle] = Math.Max(soffset == 0 ? 1 : AlignUp(soffset, smaxAlign), type.GetLayout().Size);
                    structAlign[typeHandle] = smaxAlign;
                }
                else
                    next.Add(typeHandle);
            }
            if (next.Count == pendingStructs.Count)
            {
                // no progress: let ResolveTypeSize report the offending field
                foreach (var typeHandle in next)
                    foreach (var fieldHandle in mdReader.GetTypeDefinition(typeHandle).GetFields())
                    {
                        var field = mdReader.GetFieldDefinition(fieldHandle);
                        if ((field.Attributes & FieldAttributes.Static) != 0)
                            continue;
                        var sblob = mdReader.GetBlobReader(field.Signature);
                        sblob.ReadSignatureHeader();
                        ResolveTypeSize(ref sblob, StructSizes, out _, out _, out _, out _, out _);
                    }
                // every field resolved, yet no size: never leave a struct without
                // one silently (its first use failed far away, in another method)
                throw new NotSupportedException("struct size: no progress for " +
                    string.Join(", ", next.Select(t => LabelName.TryGetValue(t, out var qn) ? qn : MetadataTokens.GetToken(t).ToString("X8"))));
            }
            pendingStructs = next;
        }
    }
}
