using M12.AOT.CodeGen;
using M12.AOT.IL;
using M12.AOT.Metadata;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace M12.AOT;

/// <summary>
/// The M12 object model (docs/CompilerFeatures.md): which type a token means,
/// its descriptor's label, its bases and interfaces, and the types outside
/// the unit it needs descriptors of (corlib's, generic interfaces', arrays').
/// Metadata/TypeDescriptorWriter.cs writes the descriptors; the routines that
/// read them at run time are Arch/X64/Runtime's.
///
/// Every class, struct, enum, interface and delegate of the unit gets a
/// type descriptor; external (corlib) types it touches get a synthetic one
/// (m12_type_System_X). An object's header word (offset 0) points at its
/// descriptor - the label IS the vtable (slot k at +8k), so virtual dispatch
/// is unchanged; the type information sits just below it (abi/ObjectABI.inc,
/// TYPE_*):
///
///   d-56  reflection  the type's reflection table (Metadata/ReflectionTables.cs), a WEAK
///                     reference: 0 unless the program links it (2.7)
///   d-48  full name   (a string object, "Namespace.Outer+Inner")
///   d-40  short name  (Type.Name)
///   d-32  flags       bit0 interface, bit1 value type, bit2 delegate,
///                     bit3 array, bit4 an interface arrays have in .NET,
///                     bit5 an interface string has in .NET
///   d-24  value size  (boxed payload bytes; 0 for a class)
///   d-64  enum table  (FlagEnum only: EnumTable below)
///   d-16  interfaces  (dq count, dq descriptor...) - flattened: every
///                     interface the type or any base implements
///   d-8   parent      descriptor (0 for System.Object and interfaces)
///   d+0   vtable slots
///
/// Slots 0..2 are System.Object's ToString / Equals / GetHashCode in every
/// unit (UnitMethods.Slots seeds them first); a type that does not override one
/// gets the runtime default (m12_rt_obj_* / m12_rt_box_* for a boxed value).
/// </summary>
public sealed class ObjectModel
{
    private readonly MetadataReader _md;
    private readonly Dictionary<TypeDefinitionHandle, bool> _isStruct;
    private readonly Dictionary<TypeDefinitionHandle, TypeDefinitionHandle?> _baseOf;
    private readonly Dictionary<TypeDefinitionHandle, int> _structSizes;
    private readonly Dictionary<TypeDefinitionHandle, string> _qname;

    /// <summary>Synthetic descriptors needed: label -> (namespace, name).</summary>
    public readonly SortedDictionary<string, (string Ns, string Name)> Externals = new(StringComparer.Ordinal);

    /// <summary>Slots, interfaces and types by the names that tell them apart.</summary>
    public SlotNames Names { get; }

    public ObjectModel(MetadataReader md, Dictionary<TypeDefinitionHandle, bool> isStruct,
        Dictionary<TypeDefinitionHandle, bool> isInterface, Dictionary<TypeDefinitionHandle, TypeDefinitionHandle?> baseOf,
        Dictionary<TypeDefinitionHandle, int> structSizes, Dictionary<TypeDefinitionHandle, string> qname)
    {
        _md = md;
        _isStruct = isStruct;
        _baseOf = baseOf;
        _structSizes = structSizes;
        _qname = qname;
        Names = new SlotNames(md, qname, isInterface);
        // The runtime throws these itself (overflow, bounds, null, casts,
        // hardware faults) and boxes these, so they always exist.
        foreach (var n in new[] { "Object", "ValueType", "Exception", "SystemException", "ArithmeticException",
                     "OverflowException", "DivideByZeroException", "IndexOutOfRangeException", "NullReferenceException",
                     "InvalidCastException", "Int32", "UInt32", "Int64", "UInt64", "Int16", "UInt16", "Byte", "SByte",
                     "Boolean", "Char", "ArrayTypeMismatchException", "NotSupportedException", "Array", "String", "Type" })
            External("System", n);
    }

    // ---------------------------------------------------------------- names

    public string External(string ns, string name)
    {
        string label = "m12_type_" + SymbolMangler.Sanitize(ns.Length > 0 ? ns + "_" + name : name);
        Externals.TryAdd(label, (ns, name));
        return label;
    }

    public string DescriptorOf(TypeDefinitionHandle h) => SymbolMangler.VTable(_qname[h]);

    public bool IsModuleType(TypeDefinitionHandle h) => _md.GetString(_md.GetTypeDefinition(h).Name) == "<Module>";

    internal (string Ns, string Name)? ExternalBaseName(TypeDefinitionHandle h)
    {
        var td = _md.GetTypeDefinition(h);
        if (td.BaseType.Kind != HandleKind.TypeReference)
            return null;
        var tr = _md.GetTypeReference((TypeReferenceHandle)td.BaseType);
        return (_md.GetString(tr.Namespace), _md.GetString(tr.Name));
    }

    /// <summary>The external type a TypeDef chain ends in (System.Object, System.Exception, ...).</summary>
    public (string Ns, string Name) RootExternalBase(TypeDefinitionHandle h)
    {
        var cur = h;
        for (int guard = 0; guard < 64; guard++)
        {
            if (_baseOf.TryGetValue(cur, out var b) && b.HasValue)
            {
                cur = b.Value;
                continue;
            }
            return ExternalBaseName(cur) ?? ("System", "Object");
        }
        return ("System", "Object");
    }

    /// <summary>Exception.Message and ToString of an exception that does not
    /// override them (M12.CoreLib.Bcl.CorlibException, where the unit has it).</summary>
    public string ExceptionMessage { get; set; } = "m12_rt_ex_message";
    public string ExceptionToString { get; set; } = "m12_rt_obj_tostring";

    public bool IsDelegateType(TypeDefinitionHandle h)
    {
        var b = ExternalBaseName(h);
        return b.HasValue && (b.Value.Name == "MulticastDelegate" || b.Value.Name == "Delegate");
    }

    /// <summary>Where a class's own fields start: header 8; an exception is
    /// header + message + inner exception (24), a delegate header + target +
    /// function (24).</summary>
    public int ExternalBaseSize(TypeDefinitionHandle h)
    {
        var root = RootExternalBase(h);
        if (root.Name == "MulticastDelegate" || root.Name == "Delegate")
            return 24;
        if (CorlibTypes.IsExceptionName(root.Name))
            return 24;   // header, message, inner exception (2.7)
        return 8;
    }

    // ------------------------------------------------------------ type tokens

    /// <summary>A type token -> what both the Verifier and CodeGen need.</summary>
    public (TypeTokenInfo Verify, TypeCodegenInfo Gen) TypeOf(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)h;
            string desc = DescriptorOf(th);
            if (_isStruct.TryGetValue(th, out var s) && s)
            {
                int size = _structSizes.TryGetValue(th, out var sz) ? sz : 0;
                var v = !StackSlot.Fits(size) ? TypedValue.FromStruct(token, size) : TypedValue.I32 with { StructToken = token };
                return (new TypeTokenInfo(v, size, true, false), new TypeCodegenInfo(size, true, false, desc, false, false));
            }
            if (EnumTypes.Underlying.TryGetValue(th, out byte ub))
            {
                int esz = EnumTypes.PrimitiveSize(ub, out bool wide, out bool signed, out var kind);
                var v = wide ? TypedValue.I64 : new TypedValue(kind);
                return (new TypeTokenInfo(v, esz, true, false), new TypeCodegenInfo(esz, true, signed, desc, false, false));
            }
            return (new TypeTokenInfo(TypedValue.Obj, 8, false, false), new TypeCodegenInfo(8, false, false, desc, false, false));
        }
        if (h.Kind == HandleKind.TypeReference)
        {
            var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
            bool signed = false;
            var pv = TypedValue.I32;
            int psz = ns == "System" ? CorlibTypes.PrimitiveSize(name, out signed, out pv) : 0;
            if (psz > 0)
                return (new TypeTokenInfo(pv, psz, true, false), new TypeCodegenInfo(psz, true, signed, External(ns, name), false, false));
            if (ns == "System" && name == "Object")
                return (new TypeTokenInfo(TypedValue.Obj, 8, false, false), new TypeCodegenInfo(8, false, false, External(ns, name), true, false));
            if (ns == "System" && name is "RuntimeTypeHandle" or "RuntimeFieldHandle" or "RuntimeMethodHandle")
                return (new TypeTokenInfo(TypedValue.NativeInt, 8, true, false), new TypeCodegenInfo(8, true, false, "", false, false));
            return (new TypeTokenInfo(TypedValue.Obj, 8, false, false), new TypeCodegenInfo(8, false, false, External(ns, name), false, false));
        }
        if (h.Kind == HandleKind.TypeSpecification)
        {
            var blob = _md.GetBlobReader(_md.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
            byte b = blob.ReadByte();
            if (b is 0x1D or 0x14)
            {
                // its array type descriptor (isinst / castclass / ldtoken); ""
                // for an element type without one (a type parameter, pointer)
                string ad = "";
                try { ad = ArrayDescriptorOfType(token); }
                catch (NotSupportedException) { }
                return (new TypeTokenInfo(TypedValue.Arr, 8, false, true), new TypeCodegenInfo(8, false, false, ad, false, true));
            }
            // a corlib generic interface instantiation: its own descriptor
            if (b == 0x15 && GenericInterfaceDescriptor((TypeSpecificationHandle)h) is string gid)
                return (new TypeTokenInfo(TypedValue.Obj, 8, false, false), new TypeCodegenInfo(8, false, false, gid, false, false));
            var g = Sig.GenericTypeOf(_md, h);
            if (!g.IsNil && b == 0x15)
                return TypeOf(MetadataTokens.GetToken(g));
            throw new NotSupportedException($"type spec 0x{token:X} (generic parameter or unsupported shape)");
        }
        throw new NotSupportedException($"type token 0x{token:X} of kind {h.Kind}");
    }

    /// <summary>Catch clause type -> descriptor, "" when the clause takes every
    /// exception (System.Object / System.Exception).</summary>
    public string CatchDescriptor(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.TypeReference)
        {
            var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
            if (ns == "System" && (name == "Object" || name == "Exception"))
                return "";
        }
        return TypeOf(token).Gen.Descriptor;
    }

    public bool IsCatchAll(int token) => token == 0 || CatchDescriptor(token).Length == 0;

    // ------------------------------------------------------ descriptor tables

    internal string FullName(TypeDefinitionHandle h)
    {
        var td = _md.GetTypeDefinition(h);
        string name = _md.GetString(td.Name);
        if (td.IsNested)
            return FullName(td.GetDeclaringType()) + "+" + name;
        string ns = _md.GetString(td.Namespace);
        return ns.Length > 0 ? ns + "." + name : name;
    }

    /// <summary>The descriptors of every interface a type has, its bases' and
    /// its interfaces' too (Type.GetInterfaces).</summary>
    public List<string> InterfacesOf(TypeDefinitionHandle h)
    {
        var acc = new SortedSet<string>(StringComparer.Ordinal);
        CollectInterfaces(h, acc);
        return acc.Select(StrongName).Distinct().ToList();
    }

    private string InterfaceDescriptor(EntityHandle h)
    {
        if (h.Kind == HandleKind.TypeDefinition)
            return DescriptorOf((TypeDefinitionHandle)h);
        if (h.Kind == HandleKind.TypeReference)
        {
            var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
            return External(ns, name);
        }
        if (h.Kind == HandleKind.TypeSpecification && GenericInterfaceDescriptor((TypeSpecificationHandle)h) is string gi)
            return gi;
        var g = Sig.GenericTypeOf(_md, h);
        return g.IsNil ? "" : InterfaceDescriptor(g);
    }

    // ---- corlib generic interface instantiations (C# roadmap 2.4)
    // IEnumerable<int> and IEnumerable<string> are two types: each
    // instantiation of a corlib generic interface gets a synthetic descriptor
    // of its own (m12_gi_*), the isinst / castclass target and the entry in an
    // implementing type's interface list - they shared the definition's
    // (m12_type_..._IEnumerable_1), so `listOfString is IEnumerable<int>` was
    // true. Names as the definition's (Type.Name "IEnumerable`1").
    public readonly SortedDictionary<string, (string Ns, string Name, string Full)> GenericInterfaces = new(StringComparer.Ordinal);

    /// <summary>The synthetic descriptor of a corlib generic interface
    /// instantiation (registered for EmitExternalTypes), null for anything
    /// else (an own type, a class, a delegate, a value type).</summary>
    public string? GenericInterfaceDescriptor(TypeSpecificationHandle h)
    {
        return GenericInterfaceDescriptor(_md.GetBlobReader(_md.GetTypeSpecification(h).Signature));
    }

    // the same for a type inside a signature (an array's element)
    internal string? GenericInterfaceDescriptor(BlobReader blob)
    {
        var type = blob;
        if (blob.ReadByte() != 0x15 || blob.ReadByte() != 0x12)
            return null;
        var gh = blob.ReadTypeHandle();
        if (gh.Kind != HandleKind.TypeReference)
            return null;
        var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)gh];
        if (!(name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1])) || CorlibTypes.IsDelegateName(name))
            return null;
        string full = Names.TypeNameOf(type);
        ulong fnv = 14695981039346656037UL;
        foreach (char c in full)
        {
            fnv ^= c;
            fnv *= 1099511628211UL;
        }
        string label = "m12_gi_" + SymbolMangler.Sanitize(name) + "_" + fnv.ToString("x16");
        GenericInterfaces.TryAdd(label, (ns, name, full));
        return label;
    }

    internal void CollectInterfaces(TypeDefinitionHandle h, SortedSet<string> acc, int depth = 0)
    {
        if (depth > 32)
            return;
        foreach (var ih in _md.GetTypeDefinition(h).GetInterfaceImplementations())
        {
            var iface = _md.GetInterfaceImplementation(ih).Interface;
            string d = InterfaceDescriptor(iface);
            if (d.Length > 0)
                acc.Add(d);
            var g = iface.Kind == HandleKind.TypeSpecification ? Sig.GenericTypeOf(_md, iface) : iface;
            if (g.Kind == HandleKind.TypeDefinition)
                CollectInterfaces((TypeDefinitionHandle)g, acc, depth + 1);
        }
        if (_baseOf.TryGetValue(h, out var b) && b.HasValue)
            CollectInterfaces(b.Value, acc, depth + 1);
    }

    /// <summary>The unit has M12.CoreLib.Bcl.CorlibEnum: enum descriptors
    /// carry their constants' names (set by TypeDescriptors).</summary>
    public bool HasEnumNames { get; set; }

    /// <summary>The reflection table of an own type (UnitOutput; null: none),
    /// stored weakly at d-56 of its descriptor.</summary>
    public Func<TypeDefinitionHandle, string?>? ReflOf { get; set; }

    /// <summary>The reflection table of an external descriptor (System.Object /
    /// System.ValueType when the unit uses reflection; null: none).</summary>
    public Func<string, string?>? ExternalReflOf { get; set; }

    // Type.Name of a closed generic type: the definition's name, as .NET
    // ("Nullable`1", "List`1"); the instantiator names the closed TypeDef
    // "Nullable`1[System.Int32]" (C# roadmap 2.5 / 2.6)
    internal static string TypeName(string name)
    {
        int tick = name.IndexOf('`');
        int open = tick < 0 ? -1 : name.IndexOf('[', tick);
        return open > 0 ? name.Substring(0, open) : name;
    }

    /// <summary>The interface descriptors (own closed interfaces, corlib
    /// instantiations) a type converts to by
    /// generic variance without implementing them itself (set by InterfaceImplementations;
    /// they go into its descriptor's interface list, for isinst).</summary>
    public Func<TypeDefinitionHandle, IEnumerable<string>>? VariantInterfacesOf { get; set; }

    // A label in a slot or an interface list that is only linked when code
    // asks for it ("extern label:weak", 0 without): what a corlib type or an
    // array implements (InterfaceImplementations.ResolveCorlibInterfaces) -
    // the call site through that slot, or the cast, names the label itself.
    public const char Weak = '?';
    internal static string StrongName(string label) => label[0] == Weak ? label.Substring(1) : label;

    /// <summary>The slots of a corlib type (full name -> its table: String and
    /// the primitives; null = no more than Object's three) and the interfaces
    /// it implements (set by InterfaceImplementations).</summary>
    public Func<string, string[]?>? ExternalSlotsOf { get; set; }
    public Func<string, List<string>>? ExternalInterfacesOf { get; set; }

    /// <summary>The interfaces an array type implements (set by InterfaceImplementations when
    /// the unit has M12.CoreLib.Bcl.SzArray).</summary>
    public Func<ArrayElem, List<string>>? ArrayInterfacesOf { get; set; }

    /// <summary>The element type of a corlib generic interface instantiation's
    /// only argument (IEnumerable&lt;X&gt; -> X).</summary>
    public ArrayElem? SingleArgOf(TypeSpecificationHandle h)
    {
        var blob = _md.GetBlobReader(_md.GetTypeSpecification(h).Signature);
        if (blob.ReadByte() != 0x15)
            return null;
        blob.ReadByte();
        blob.ReadTypeHandle();
        if (blob.ReadCompressedInteger() != 1)
            return null;
        try { return ElemOfBlob(ref blob); }
        catch (NotSupportedException) { return null; }
    }

    /// <summary>"Double/ToString" -> the label of CorlibDouble.ToString(ref
    /// double) (CorlibMethods.ShimMethod; likewise Equals(object), GetHashCode,
    /// and Single): the boxed double / float slots. Empty: none (the boxes
    /// then keep the integer routines - a unit without M12.CoreLib).</summary>
    public readonly Dictionary<string, string> BoxShimLabels = new(StringComparer.Ordinal);

    /// <summary>System.String's own ToString / Equals(object) / GetHashCode
    /// (M12.CoreLib.CorlibString, CorlibMethods.StringMethod): its slots.</summary>
    public readonly Dictionary<string, string> StringSlotLabels = new(StringComparer.Ordinal);

    // ------------------------------------------------- array type descriptors
    //
    // docs/CompilerFeatures.md §2 "Array types" (roadmap 2.1). An
    // array keeps its layout (length dword at arr-8, elements from arr); the
    // dword at arr-4, unused before, holds the address of its type's
    // descriptor (newarr stores it; images live below 4 GB, as the GC layouts).
    // Every array descriptor of a program lies between m12_arrtypes_start and
    // m12_arrtypes_end (the linker script gathers them: one file a descriptor,
    // section .data.m12_arrtypes, only those the program names), so "is this reference an array" is a range check of
    // that dword (m12_rt_arr_desc) - never a read through it. A descriptor has
    // the usual shape below its label (names "System.Int32[]" / "Int32[]",
    // flags FlagArray, parent System.Array) and above it: the element type's
    // descriptor, the rank (1), and 0 for a reference element, else the value
    // element's reduced type (ReducedPrim: int[] and uint[] are compatible).

    /// <summary>An element (or array) type: its descriptor label, names, and
    /// whether it is a value type.</summary>
    public readonly record struct ArrayElem(string Desc, string FullName, string ShortName, bool IsValue, string? Reduced = null, string? BoxLayout = null, string NullableOf = "0", int NullableAt = 0, int Rank = 1);

    // A value element's array-compatibility key (ECMA I.8.7.1 "reduced type";
    // CoreCLR GetNormalizedIntegralArrayElementType): an unsigned integer counts as
    // its signed twin, an enum as its underlying type - so an int[] is a uint[] and
    // an enum-of-int[] an int[]. Boolean and Char stay their own.
    private string ReducedPrim(string name) => External("System", name switch
    {
        "Byte" => "SByte", "UInt16" => "Int16", "UInt32" => "Int32", "UInt64" => "Int64", "UIntPtr" => "IntPtr", _ => name,
    });

    public readonly SortedDictionary<string, ArrayElem> ArrayTypes = new(StringComparer.Ordinal);

    // Rank (of the array, not the element): 1 = T[], 2 = T[,] ...
    internal static string Brackets(int rank) => "[" + new string(',', rank - 1) + "]";

    /// <summary>The descriptor of `elem[]` or, of a higher rank, `elem[,]`
    /// (registered for EmitArrayTypes).</summary>
    public ArrayElem ArrayOf(ArrayElem elem, int rank = 1)
    {
        elem = elem with { Rank = rank };
        string label = "m12_arrt_" + (elem.Desc.StartsWith("m12_", StringComparison.Ordinal) ? elem.Desc.Substring(4) : elem.Desc) + (rank > 1 ? "_rank" + rank : "");
        ArrayTypes.TryAdd(label, elem);
        return new ArrayElem(label, elem.FullName + Brackets(rank), elem.ShortName + Brackets(rank), false);
    }

    /// <summary>A value type's box layout for the collector (GcLayouts.LayoutOfBox).</summary>
    public Func<int, string?>? BoxLayoutOf { get; set; }

    /// <summary>For an instantiation of Nullable: X's descriptor, box layout and
    /// the offset of the value in it (TypeDescriptors); null for any other type.</summary>
    public Func<TypeDefinitionHandle, (string Desc, string? BoxLayout, int At)?>? NullableOf { get; set; }

    /// <summary>The element type of an array type's descriptor label.</summary>
    public ArrayElem? ElementOf(string arrayLabel) => ArrayTypes.TryGetValue(arrayLabel, out var e) ? e : null;

    /// <summary>A corlib type's full name from its descriptor label.</summary>
    public string ExternalFullName(string label) => Externals.TryGetValue(label, out var e) ? (e.Ns.Length > 0 ? e.Ns + "." + e.Name : e.Name)
        : GenericInterfaces.TryGetValue(label, out var g) ? g.Full : label;

    /// <summary>What a box must hold for `unbox` of a primitive or an enum:
    /// the element type code and the primitive's descriptor; (0, "") for any
    /// other type (its own descriptor only).</summary>
    public (int Code, string Primitive) UnboxAs(int token)
    {
        var h = MetadataTokens.EntityHandle(token);
        int code = 0;
        if (h.Kind == HandleKind.TypeDefinition && EnumTypes.Underlying.TryGetValue((TypeDefinitionHandle)h, out var ub))
            code = ub;
        else if (h.Kind == HandleKind.TypeReference && Sig.TypeRefNames[(TypeReferenceHandle)h] is { Namespace: "System" } n)
            code = Math.Max(0, Array.IndexOf(CorlibTypes.PrimitiveByCode, n.Name));
        return code < 2 || code >= CorlibTypes.PrimitiveByCode.Length ? (0, "") : (code, External("System", CorlibTypes.PrimitiveByCode[code]));
    }

    /// <summary>newarr's element type token -> the array type's descriptor label.</summary>
    public string ArrayDescriptorOfElement(int elemToken) => ArrayOf(ElemOfHandle(MetadataTokens.EntityHandle(elemToken))).Desc;

    /// <summary>An array type token (TypeSpec SZARRAY: isinst / castclass /
    /// ldtoken) -> its descriptor label.</summary>
    public string ArrayDescriptorOfType(int typeToken)
    {
        var h = MetadataTokens.EntityHandle(typeToken);
        if (h.Kind != HandleKind.TypeSpecification)
            throw new NotSupportedException($"array type token 0x{typeToken:X} is not a type spec");
        var blob = _md.GetBlobReader(_md.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
        var t = ElemOfBlob(ref blob);
        if (!t.Desc.StartsWith("m12_arrt_", StringComparison.Ordinal))
            throw new NotSupportedException($"type spec 0x{typeToken:X} is not a single-dimension array");
        return t.Desc;
    }

    /// <summary>Any type's descriptor label.</summary>
    public string DescriptorOfType(EntityHandle h) => ElemOfHandle(h).Desc;

    private ArrayElem ElemOfHandle(EntityHandle h)
    {
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)h;
            bool isEnum = EnumTypes.Underlying.TryGetValue(th, out var ub);
            bool isValue = (_isStruct.TryGetValue(th, out var s) && s) || isEnum;
            string desc = DescriptorOf(th);
            string? reduced = isEnum ? ReducedPrim(CorlibTypes.PrimitiveByCode[ub]) : isValue ? desc : null;
            string? boxLayout = isValue ? BoxLayoutOf?.Invoke(MetadataTokens.GetToken(h)) : null;
            if (NullableOf?.Invoke(th) is { } nu)
                return new ArrayElem(desc, FullName(th), TypeName(_md.GetString(_md.GetTypeDefinition(th).Name)), true, desc, nu.BoxLayout, nu.Desc, nu.At);
            return new ArrayElem(desc, FullName(th), TypeName(_md.GetString(_md.GetTypeDefinition(th).Name)), isValue, reduced, boxLayout);
        }
        if (h.Kind == HandleKind.TypeReference)
        {
            var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
            bool isValue = ns == "System" && CorlibTypes.PrimitiveSize(name, out _, out _) > 0;
            return new ArrayElem(External(ns, name), ns.Length > 0 ? ns + "." + name : name, name, isValue, isValue ? ReducedPrim(name) : null);
        }
        if (h.Kind == HandleKind.TypeSpecification)
        {
            var blob = _md.GetBlobReader(_md.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
            return ElemOfBlob(ref blob);
        }
        throw new NotSupportedException($"array element type of kind {h.Kind}");
    }

    // the shape of an array type: its rank (sizes and lower bounds: C# gives none)
    internal static int ReadRank(ref BlobReader b)
    {
        int rank = b.ReadCompressedInteger();
        for (int n = b.ReadCompressedInteger(); n > 0; n--)
            b.ReadCompressedInteger();
        for (int n = b.ReadCompressedInteger(); n > 0; n--)
            b.ReadCompressedSignedInteger();
        return rank;
    }

    internal ArrayElem ElemOfBlob(ref BlobReader b)
    {
        var start = b;
        byte c = b.ReadByte();
        switch (c)
        {
            case >= 0x02 and <= 0x0D:
                return new ArrayElem(External("System", CorlibTypes.PrimitiveByCode[c]), "System." + CorlibTypes.PrimitiveByCode[c], CorlibTypes.PrimitiveByCode[c], true, ReducedPrim(CorlibTypes.PrimitiveByCode[c]));
            case 0x18:
                return new ArrayElem(External("System", "IntPtr"), "System.IntPtr", "IntPtr", true, ReducedPrim("IntPtr"));
            case 0x19:
                return new ArrayElem(External("System", "UIntPtr"), "System.UIntPtr", "UIntPtr", true, ReducedPrim("UIntPtr"));
            case 0x1B:
                // a function pointer (delegate*<...>[]): a plain pointer-sized
                // value - System.IntPtr's descriptor, so the array still has a
                // type (no store check applies to a value element). The method
                // signature after it is not read: an array element is the
                // last type of its blob.
                return new ArrayElem(External("System", "IntPtr"), "System.IntPtr", "IntPtr", true, ReducedPrim("IntPtr"));
            case 0x0E:
                return new ArrayElem(External("System", "String"), "System.String", "String", false);
            case 0x1C:
                return new ArrayElem(External("System", "Object"), "System.Object", "Object", false);
            case 0x11:
            case 0x12:
                return ElemOfHandle(b.ReadTypeHandle());
            case 0x1D:
                return ArrayOf(ElemOfBlob(ref b));
            case 0x14:
                {
                    var e = ElemOfBlob(ref b);
                    return ArrayOf(e, ReadRank(ref b));
                }
            case 0x15:
                {
                    b.ReadByte();
                    var g = ElemOfHandle(b.ReadTypeHandle());
                    int n = b.ReadCompressedInteger();
                    for (int i = 0; i < n; i++)
                        ElemOfBlob(ref b);
                    // IDictionary<string, int>[]: the instantiation's own
                    // descriptor, the one its implementers list
                    return GenericInterfaceDescriptor(start) is string gi ? g with { Desc = gi } : g;
                }
            case 0x1F:
            case 0x20:
                b.ReadTypeHandle();
                return ElemOfBlob(ref b);
            default:
                throw new NotSupportedException($"array element type code 0x{c:X2} (a type parameter, pointer or multi-dimensional array)");
        }
    }

}
