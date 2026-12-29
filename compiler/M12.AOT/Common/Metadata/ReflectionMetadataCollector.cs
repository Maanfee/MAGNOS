using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.Generics;
using M12.AOT.IL;
using static M12.Abi.ReflectionABI;
using static M12.AOT.Metadata.ReflectionTables;

namespace M12.AOT.Metadata;

/// <summary>
/// What the reflection tables of a unit say: one table per type that has a
/// descriptor, except M12.CoreLib's own (they stand for corlib types whose
/// members differ: List&lt;T&gt;, Nullable&lt;T&gt;, ...) and the compiler's open
/// generic definitions. Reads the unit's metadata and what the compiler
/// decided about it (labels, offsets, layouts); writes no text: ReflectionTables does.
/// </summary>
public sealed class ReflectionMetadataCollector
{
    private readonly MetadataReader _md;
    private readonly ObjectModel _om;

    public ReflectionMetadataCollector(MetadataReader md, ObjectModel om)
    {
        _md = md;
        _om = om;
    }

    public required IReadOnlyDictionary<TypeDefinitionHandle, string> VtableLabelOf { private get; init; }
    public required IReadOnlyDictionary<TypeDefinitionHandle, bool> IsInterface { private get; init; }
    public required IReadOnlyDictionary<TypeDefinitionHandle, bool> IsStruct { private get; init; }
    public required IReadOnlyDictionary<TypeDefinitionHandle, int> StructSizes { private get; init; }
    public required IReadOnlyDictionary<TypeDefinitionHandle, int> ObjectSizes { private get; init; }
    /// <summary>A type's token: the collector's layout of its boxes.</summary>
    public required Func<int, string?> LayoutOfBox { private get; init; }
    public required Func<TypeDefinitionHandle, string?> LayoutOfClass { private get; init; }
    /// <summary>A method's token: the label of its code, null if it was not compiled.</summary>
    public required Func<int, string?> MethodLabel { private get; init; }
    /// <summary>A method's token: its virtual slot, -1 for none.</summary>
    public required Func<int, int> SlotOf { private get; init; }
    public required IReadOnlyDictionary<int, int> FieldOffset { private get; init; }
    /// <summary>A static field's token: its label, null if it has no one address ([ThreadStatic]).</summary>
    public required Func<int, string?> StaticFieldLabel { private get; init; }
    public required Func<TypeDefinitionHandle, string?> StaticConstructor { private get; init; }

    /// <summary>The unit has M12.CoreLib's reflection.</summary>
    public static bool UsesReflection(MetadataReader md) => md.TypeDefinitions.Any(t =>
        md.GetString(md.GetTypeDefinition(t).Name) == "ReflectionRuntime"
        && md.GetString(md.GetTypeDefinition(t).Namespace) == "M12.CoreLib.Reflection");

    public IEnumerable<(TypeDefinitionHandle Type, TypeTable Table)> Collect()
    {
        foreach (var th in VtableLabelOf.Keys.OrderBy(t => VtableLabelOf[t], StringComparer.Ordinal))
            if (TableOf(th) is { } table)
                yield return (th, table);
    }

    private TypeTable? TableOf(TypeDefinitionHandle th)
    {
        var td = _md.GetTypeDefinition(th);
        if (_om.IsModuleType(th) || td.GetGenericParameters().Count > 0)
            return null;
        // the class library: the public types that stand for corlib's, their public members
        bool library = TopNamespace(th).StartsWith("M12.CoreLib", StringComparison.Ordinal)
            || TopNamespace(th).StartsWith("System", StringComparison.Ordinal);
        if (library && !IsLibraryType(th))
            return null;
        int thToken = MetadataTokens.GetToken(th);
        bool isDefinition = GenericInstantiator.LastDefinitions.TryGetValue(thToken, out bool definitionIsValue);
        string desc = VtableLabelOf[th];
        bool isIface = IsInterface.TryGetValue(th, out var ii) && ii;
        bool isEnum = EnumTypes.Underlying.TryGetValue(th, out byte underCode);
        bool isValue = (IsStruct.TryGetValue(th, out var sv) && sv) || isEnum;
        int tflags = (isEnum ? RTYPE_FLAG_ENUM : 0)
            | ((td.Attributes & TypeAttributes.Abstract) != 0 ? RTYPE_FLAG_ABSTRACT : 0)
            | ((td.Attributes & TypeAttributes.Sealed) != 0 ? RTYPE_FLAG_SEALED : 0)
            | (GenericInstantiator.LastClosedArgs.ContainsKey(MetadataTokens.GetToken(th)) ? RTYPE_FLAG_GENERIC : 0)
            | (isIface ? RTYPE_FLAG_INTERFACE : 0)
            | (isValue || (isDefinition && definitionIsValue) ? RTYPE_FLAG_VALUE : 0)
            | (isDefinition ? RTYPE_FLAG_DEFINITION | RTYPE_FLAG_GENERIC : 0)
            | (library ? RTYPE_FLAG_LIBRARY : 0);
        int size = isValue ? (StructSizes.TryGetValue(th, out var ss) ? ss : isEnum ? EnumTypes.PrimitiveSize(underCode, out _, out _, out _) : 0)
            : ObjectSizes.TryGetValue(th, out var os) ? os : 0;
        string layout = (isValue ? LayoutOfBox(MetadataTokens.GetToken(th)) : isIface ? null : LayoutOfClass(th)) ?? "0";

        // methods and constructors
        var accessors = new HashSet<MethodDefinitionHandle>();
        foreach (var ph in td.GetProperties())
        {
            var acc = _md.GetPropertyDefinition(ph).GetAccessors();
            if (!acc.Getter.IsNil) accessors.Add(acc.Getter);
            if (!acc.Setter.IsNil) accessors.Add(acc.Setter);
        }
        var methods = new List<MethodRec>();
        var ctors = new List<MethodRec>();
        var indexOf = new Dictionary<MethodDefinitionHandle, int>();
        string ctor = "0";
        foreach (var mh in td.GetMethods())
        {
            var md = _md.GetMethodDefinition(mh);
            string name = _md.GetString(md.Name);
            int token = MetadataTokens.GetToken(mh);
            bool isPublic = (md.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public;
            bool isStatic = (md.Attributes & MethodAttributes.Static) != 0;
            bool genericDef = md.GetGenericParameters().Count > 0;
            string code = genericDef || (md.Attributes & MethodAttributes.Abstract) != 0 ? "0" : MethodLabel(token) ?? "0";
            var sb0 = _md.GetBlobReader(md.Signature);
            var hdr = sb0.ReadSignatureHeader();
            if (hdr.IsGeneric)
                sb0.ReadCompressedInteger();
            int pc = sb0.ReadCompressedInteger();
            if (name == ".ctor")
            {
                if (pc == 0 && isPublic && !isStatic && !isValue && code != "0" && (td.Attributes & TypeAttributes.Abstract) == 0)
                    ctor = code;
            }
            if (name == ".cctor" || (library && !isPublic && !accessors.Contains(mh)))
                continue;
            var ret = SigType(ref sb0);
            var pnames = new Dictionary<int, string>();
            var pattrs = new Dictionary<int, int>();
            foreach (var ph in md.GetParameters())
            {
                var p = _md.GetParameter(ph);
                pnames[p.SequenceNumber] = _md.GetString(p.Name);
                pattrs[p.SequenceNumber] = (int)p.Attributes;
            }
            var ps = new List<ParamRec>();
            for (int i = 0; i < pc; i++)
                ps.Add(new(pnames.TryGetValue(i + 1, out var pn) ? pn : "", SigType(ref sb0), pattrs.GetValueOrDefault(i + 1)));
            int mflags = (isStatic ? RMETHOD_FLAG_STATIC : 0) | (isPublic ? RMETHOD_FLAG_PUBLIC : 0)
                | ((md.Attributes & MethodAttributes.Virtual) != 0 ? RMETHOD_FLAG_VIRTUAL : 0)
                | ((md.Attributes & MethodAttributes.Abstract) != 0 ? RMETHOD_FLAG_ABSTRACT : 0)
                | ((md.Attributes & MethodAttributes.SpecialName) != 0 ? RMETHOD_FLAG_SPECIAL_NAME : 0)
                | (genericDef ? RMETHOD_FLAG_DEFINITION : 0)
                | ((md.Attributes & MethodAttributes.Final) != 0 ? RMETHOD_FLAG_FINAL : 0);
            int vslot = SlotOf(token);
            string sigKey = name + "(" + string.Join(",", ps.Select(p => p.Type.Desc == "0" ? "?" : p.Type.Desc)) + ")";
            var rec = new MethodRec(name, code, mflags, vslot, ret, ps, sigKey)
                { Factory = FactoryLabel(token), Attributes = (int)md.Attributes };
            if (name == ".ctor")
            {
                ctors.Add(rec);
                continue;
            }
            indexOf[mh] = methods.Count;
            methods.Add(rec);
        }

        // fields
        var fields = new List<FieldRec>();
        foreach (var fh in td.GetFields())
        {
            var fd = _md.GetFieldDefinition(fh);
            bool fPublic = (fd.Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Public;
            if ((library && !fPublic) || (fd.Attributes & FieldAttributes.RTSpecialName) != 0)
                continue;       // an enum's value__
            int ft = MetadataTokens.GetToken(fh);
            var fb = _md.GetBlobReader(fd.Signature);
            fb.ReadSignatureHeader();
            var type = SigType(ref fb);
            bool fStatic = (fd.Attributes & FieldAttributes.Static) != 0;
            bool literal = (fd.Attributes & FieldAttributes.Literal) != 0;
            int fflags = (fStatic ? RFIELD_FLAG_STATIC : 0) | (fPublic ? RFIELD_FLAG_PUBLIC : 0)
                | ((fd.Attributes & FieldAttributes.InitOnly) != 0 ? RFIELD_FLAG_INIT_ONLY : 0)
                | (literal ? RFIELD_FLAG_LITERAL : 0);
            fields.Add(new FieldRec(_md.GetString(fd.Name), type, fflags,
                FieldOffset.TryGetValue(ft, out var fo) ? fo : 0,
                fStatic && !literal ? StaticFieldLabel(ft) ?? "0" : "0",
                literal ? ConstBits(fd.GetDefaultValue()) : 0) { Factory = FactoryLabel(ft), Attributes = (int)fd.Attributes });
        }

        // properties (the library's: those with a public accessor)
        var props = new List<PropRec>();
        foreach (var ph in td.GetProperties())
        {
            var pd = _md.GetPropertyDefinition(ph);
            var acc = pd.GetAccessors();
            int g = !acc.Getter.IsNil && indexOf.TryGetValue(acc.Getter, out var gi) ? gi : -1;
            int s = !acc.Setter.IsNil && indexOf.TryGetValue(acc.Setter, out var si) ? si : -1;
            bool anyPublic = (g >= 0 && (methods[g].Flags & RMETHOD_FLAG_PUBLIC) != 0) || (s >= 0 && (methods[s].Flags & RMETHOD_FLAG_PUBLIC) != 0);
            if (library && !anyPublic)
                continue;
            var pb = _md.GetBlobReader(pd.Signature);
            pb.ReadSignatureHeader();
            int ipc = pb.ReadCompressedInteger();
            var ptype = SigType(ref pb);
            props.Add(new PropRec(_md.GetString(pd.Name), ptype, g, s, ipc)
                { Factory = FactoryLabel(MetadataTokens.GetToken(ph)), Attributes = (int)pd.Attributes });
        }

        // a closed generic type's arguments
        var targs = new List<string>();
        if (GenericInstantiator.LastClosedArgs.TryGetValue(MetadataTokens.GetToken(th), out var argToks))
            foreach (int at in argToks)
            {
                var ah = MetadataTokens.EntityHandle(at);
                string ad = "0";
                try
                {
                    if (ah.Kind == HandleKind.TypeDefinition)
                        ad = _om.DescriptorOf((TypeDefinitionHandle)ah);
                    else if (ah.Kind == HandleKind.TypeReference)
                    {
                        var (ans, an) = Sig.TypeRefNames[(TypeReferenceHandle)ah];
                        ad = _om.External(ans, an);
                    }
                    else if (ah.Kind == HandleKind.TypeSpecification)
                    {
                        var tb = _md.GetBlobReader(_md.GetTypeSpecification((TypeSpecificationHandle)ah).Signature);
                        ad = TypeOfBlob(ref tb).Desc;
                    }
                }
                catch (NotSupportedException)
                {
                    ad = "0";
                }
                targs.Add(ad);
            }

        int enumKind = 0;
        if (isEnum)
            enumKind = underCode switch
            {
                0x02 => RKIND_BOOL, 0x03 => RKIND_CHAR, 0x04 => RKIND_I1, 0x05 => RKIND_U1,
                0x06 => RKIND_I2, 0x07 => RKIND_U2, 0x08 => RKIND_I4, 0x09 => RKIND_U4,
                0x0A => RKIND_I8, 0x0B => RKIND_U8, 0x18 => RKIND_I, 0x19 => RKIND_U,
                _ => RKIND_UNKNOWN,
            };

        return new TypeTable(desc, tflags, size, layout, ctor,
            StaticConstructor(th) ?? "0", methods, fields, props, targs, enumKind)
        {
            Ctors = ctors,
            Interfaces = _om.InterfacesOf(th),
            Factory = FactoryLabel(thToken),
            Definition = GenericInstantiator.LastDefinitionOf.TryGetValue(thToken, out int defToken)
                ? _om.DescriptorOf((TypeDefinitionHandle)MetadataTokens.EntityHandle(defToken)) : isDefinition ? desc : "0",
            Declaring = td.IsNested && VtableLabelOf.ContainsKey(td.GetDeclaringType()) ? _om.DescriptorOf(td.GetDeclaringType()) : "0",
            Attributes = (int)td.Attributes,
        };
    }

    private string TopNamespace(TypeDefinitionHandle t)
    {
        var d = _md.GetTypeDefinition(t);
        while (d.IsNested)
            d = _md.GetTypeDefinition(d.GetDeclaringType());
        return _md.GetString(d.Namespace);
    }

    private TypeRefInfo SigType(ref BlobReader b)
    {
        var (d, k) = TypeOfBlob(ref b);
        return new TypeRefInfo(d, k);
    }

    // the method that makes a type's / member's attributes (GenericInstantiator.Attributes.cs)
    private string FactoryLabel(int token) =>
        GenericInstantiator.LastAttributeFactories.TryGetValue(token, out int f) ? MethodLabel(f) ?? "0" : "0";

    // public, with its enclosing types, and not a CorlibX (members of X)
    private bool IsLibraryType(TypeDefinitionHandle t)
    {
        while (true)
        {
            var d = _md.GetTypeDefinition(t);
            if ((d.Attributes & TypeAttributes.VisibilityMask) is not (TypeAttributes.Public or TypeAttributes.NestedPublic)
                || _md.GetString(d.Name).StartsWith("Corlib", StringComparison.Ordinal))
                return false;
            if (!d.IsNested)
                return true;
            t = d.GetDeclaringType();
        }
    }

    private long ConstBits(ConstantHandle ch)
    {
        if (ch.IsNil)
            return 0;
        var c = _md.GetConstant(ch);
        var r = _md.GetBlobReader(c.Value);
        return c.TypeCode switch
        {
            ConstantTypeCode.Boolean => r.ReadBoolean() ? 1 : 0,
            ConstantTypeCode.Char => r.ReadChar(),
            ConstantTypeCode.SByte => r.ReadSByte(),
            ConstantTypeCode.Byte => r.ReadByte(),
            ConstantTypeCode.Int16 => r.ReadInt16(),
            ConstantTypeCode.UInt16 => r.ReadUInt16(),
            ConstantTypeCode.Int32 => r.ReadInt32(),
            ConstantTypeCode.UInt32 => r.ReadUInt32(),
            ConstantTypeCode.Int64 => r.ReadInt64(),
            ConstantTypeCode.UInt64 => (long)r.ReadUInt64(),
            ConstantTypeCode.Single => BitConverter.SingleToInt32Bits(r.ReadSingle()),
            ConstantTypeCode.Double => BitConverter.DoubleToInt64Bits(r.ReadDouble()),
            _ => 0,
        };
    }

    private sealed class SkipProvider : ISignatureTypeProvider<int, object?>
    {
        public int GetArrayType(int e, ArrayShape s) => 0;
        public int GetByReferenceType(int e) => 0;
        public int GetFunctionPointerType(MethodSignature<int> s) => 0;
        public int GetGenericInstantiation(int g, ImmutableArray<int> a) => 0;
        public int GetGenericMethodParameter(object? c, int i) => 0;
        public int GetGenericTypeParameter(object? c, int i) => 0;
        public int GetModifiedType(int m, int u, bool r) => 0;
        public int GetPinnedType(int e) => 0;
        public int GetPointerType(int e) => 0;
        public int GetPrimitiveType(PrimitiveTypeCode t) => 0;
        public int GetSZArrayType(int e) => 0;
        public int GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => 0;
        public int GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => 0;
        public int GetTypeFromSpecification(MetadataReader r, object? c, TypeSpecificationHandle h, byte k) => 0;
    }

    /// <summary>One type of a signature blob for the reflection tables: its
    /// descriptor ("0": none Magnos can name) and value kind (RKIND_*). Reads the
    /// whole type whatever it is.</summary>
    private (string Desc, int Kind) TypeOfBlob(ref BlobReader b)
    {
        var start = b;
        byte c = b.ReadByte();
        string Prim(string n) => _om.External("System", n);
        switch (c)
        {
            case 0x01: return (Prim("Void"), RKIND_VOID);
            case 0x02: return (Prim("Boolean"), RKIND_BOOL);
            case 0x03: return (Prim("Char"), RKIND_CHAR);
            case 0x04: return (Prim("SByte"), RKIND_I1);
            case 0x05: return (Prim("Byte"), RKIND_U1);
            case 0x06: return (Prim("Int16"), RKIND_I2);
            case 0x07: return (Prim("UInt16"), RKIND_U2);
            case 0x08: return (Prim("Int32"), RKIND_I4);
            case 0x09: return (Prim("UInt32"), RKIND_U4);
            case 0x0A: return (Prim("Int64"), RKIND_I8);
            case 0x0B: return (Prim("UInt64"), RKIND_U8);
            case 0x0C: return (Prim("Single"), RKIND_R4);
            case 0x0D: return (Prim("Double"), RKIND_R8);
            case 0x18: return (Prim("IntPtr"), RKIND_I);
            case 0x19: return (Prim("UIntPtr"), RKIND_U);
            case 0x0E: return (Prim("String"), RKIND_REF);
            case 0x1C: return (Prim("Object"), RKIND_REF);
            case 0x11:
            case 0x12:
                {
                    var h = b.ReadTypeHandle();
                    if (h.Kind == HandleKind.TypeDefinition)
                    {
                        var th = (TypeDefinitionHandle)h;
                        if (EnumTypes.Underlying.ContainsKey(th))
                            return (_om.DescriptorOf(th), RKIND_ENUM);
                        if (IsStruct.TryGetValue(th, out var s) && s)
                            return (_om.DescriptorOf(th), RKIND_STRUCT);
                        return (_om.DescriptorOf(th), RKIND_REF);
                    }
                    if (h.Kind == HandleKind.TypeReference && c == 0x12)
                    {
                        var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)h];
                        return (_om.External(ns, name), RKIND_REF);
                    }
                    return ("0", RKIND_UNKNOWN);   // a corlib value type Magnos has no layout of
                }
            case 0x1D:
            case 0x14:
                {
                    var e = c == 0x14 ? start : b;
                    try
                    {
                        var of = _om.ElemOfBlob(ref b);
                        return (_om.ArrayOf(of, c == 0x14 ? ObjectModel.ReadRank(ref b) : 1).Desc, RKIND_REF);
                    }
                    catch (NotSupportedException)
                    {
                        b = e;
                        new SignatureDecoder<int, object?>(new SkipProvider(), _md, null).DecodeType(ref b);
                        return ("0", RKIND_REF);   // an array of a type parameter, pointer, ...
                    }
                }
            case 0x15:
                {
                    byte gk = b.ReadByte();
                    b.ReadTypeHandle();
                    int n = b.ReadCompressedInteger();
                    for (int i = 0; i < n; i++)
                        new SignatureDecoder<int, object?>(new SkipProvider(), _md, null).DecodeType(ref b);
                    // a corlib generic class / interface instantiation: a
                    // reference, but not one descriptor Magnos can name here
                    // (an interface's instantiation has its own)
                    return (_om.GenericInterfaceDescriptor(start) ?? "0", gk == 0x12 ? RKIND_REF : RKIND_UNKNOWN);
                }
            case 0x1F:
            case 0x20:
                b.ReadTypeHandle();
                return TypeOfBlob(ref b);
            default:
                // byref, pointer, type parameter, function pointer, md array
                b = start;
                new SignatureDecoder<int, object?>(new SkipProvider(), _md, null).DecodeType(ref b);
                return ("0", RKIND_UNKNOWN);
        }
    }
}
