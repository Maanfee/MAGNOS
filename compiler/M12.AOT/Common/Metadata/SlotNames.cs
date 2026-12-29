using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.IL;

namespace M12.AOT.Metadata;

/// <summary>
/// Names that say whether two members are the same one: types as slot names
/// spell them, virtual slots (name, parameter types, the declaring interface)
/// and interfaces (InterfaceKey).
/// </summary>
public sealed class SlotNames(MetadataReader md, IReadOnlyDictionary<TypeDefinitionHandle, string> qname, IReadOnlyDictionary<TypeDefinitionHandle, bool> isInterface)
{
    /// <summary>True for the interface key (InterfaceKey) of a variant
    /// interface instantiation (IEnumerable&lt;Animal&gt;): CorlibCalls.Map gives
    /// its members a slot even when no type implements it itself - the
    /// variance pass fills it (set by GenericVariance).</summary>
    public Func<string, bool>? IsVariantInterfaceKey { get; set; }

    /// <summary>May a member of the interface (InterfaceKey) have a slot nobody asked for
    /// yet? Also one nothing in the unit implements (ICustomFormatter in
    /// string.Format): legal C#, the call is never reached.</summary>
    public bool MayHaveSlot(string key) => ImplementedInterfaces.Contains(key) || CorlibTypes.IsInterfaceName(key) || IsVariantInterfaceKey?.Invoke(key) == true;

    private HashSet<string>? _interfaceKeys;

    // Every interface some type of the unit implements (InterfaceKey: a
    // GENERICINST TypeSpec's instantiation, or a TypeRef / TypeDef's full name).
    private HashSet<string> ImplementedInterfaces
    {
        get
        {
            if (_interfaceKeys != null)
                return _interfaceKeys;
            _interfaceKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var th in md.TypeDefinitions)
                foreach (var key in DirectInterfacesOf(th))
                    _interfaceKeys.Add(key);
            return _interfaceKeys;
        }
    }

    public string GenericInterfaceKey(TypeSpecificationHandle h) =>
        Convert.ToHexString(md.GetBlobBytes(md.GetTypeSpecification(h).Signature));

    /// <summary>
    /// The interface part of a slot name: a GENERICINST TypeSpec's
    /// instantiation (GenericInterfaceKey), a TypeRef's or a TypeDef's full
    /// name; null for anything else.
    /// </summary>
    public string? InterfaceKey(EntityHandle iface)
    {
        switch (iface.Kind)
        {
            case HandleKind.TypeSpecification:
            {
                var ts = (TypeSpecificationHandle)iface;
                var blob = md.GetBlobReader(md.GetTypeSpecification(ts).Signature);
                return blob.ReadByte() == 0x15 ? GenericInterfaceKey(ts) : null;
            }
            case HandleKind.TypeReference:
            {
                var (ns, name) = Sig.TypeRefNames[(TypeReferenceHandle)iface];
                return ns.Length > 0 ? ns + "." + name : name;
            }
            case HandleKind.TypeDefinition:
                return qname[(TypeDefinitionHandle)iface];
            default:
                return null;
        }
    }

    /// <summary>The slot name of a method declared by an interface of this
    /// unit: name + "|" + the interface's full name.</summary>
    public string InterfaceSlotName(string method, TypeDefinitionHandle iface) => method + "|" + qname[iface];

    // ---- slot signatures (C# roadmap 2.4)
    // A virtual slot's name carries its parameter types: Save(System.Int32)
    // and Save(System.Int64) are two slots (the key was name + parameter count
    // only, so overloads of one count - IStore<int>.Save / IStore<long>.Save,
    // or a struct's Equals(S) next to its Equals(object) - shared one). The
    // return type is not part of it (C# 9 covariant return overrides). The
    // same text from a MethodDef and from a MemberRef: a generic
    // instantiation's !n are its type arguments (IComparable`1<int32>::
    // CompareTo(!0) -> CompareTo(System.Int32)), a type of the unit is its
    // full name, a corlib type its namespace + name.

    private sealed class SlotTypeNames(IReadOnlyDictionary<TypeDefinitionHandle, string> qname) : ISignatureTypeProvider<string, ImmutableArray<string>>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => "System." + typeCode;
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            qname.TryGetValue(handle, out var q) ? q : reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var (ns, name) = Sig.TypeRefNames[handle];
            return ns.Length > 0 ? ns + "." + name : name;
        }
        public string GetTypeFromSpecification(MetadataReader reader, ImmutableArray<string> genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[" + new string(',', Math.Max(0, shape.Rank - 1)) + "]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPinnedType(string elementType) => elementType;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            genericType + "<" + string.Join(",", typeArguments) + ">";
        public string GetGenericTypeParameter(ImmutableArray<string> genericContext, int index) =>
            index < genericContext.Length ? genericContext[index] : "!" + index;
        public string GetGenericMethodParameter(ImmutableArray<string> genericContext, int index) => "!!" + index;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr(" + string.Join(",", signature.ParameterTypes) + ")" + signature.ReturnType;
    }

    private readonly SlotTypeNames _typeNames = new(qname);

    /// <summary>A type's name as slot names spell it: a type of the unit its
    /// full name, a corlib type namespace + name, an instantiation
    /// "Def`n&lt;A,B&gt;", an array "T[]".</summary>
    public string TypeNameOf(EntityHandle h)
    {
        var none = ImmutableArray<string>.Empty;
        return h.Kind switch
        {
            HandleKind.TypeDefinition => _typeNames.GetTypeFromDefinition(md, (TypeDefinitionHandle)h, 0),
            HandleKind.TypeReference => _typeNames.GetTypeFromReference(md, (TypeReferenceHandle)h, 0),
            HandleKind.TypeSpecification => _typeNames.GetTypeFromSpecification(md, none, (TypeSpecificationHandle)h, 0),
            _ => "?",
        };
    }

    // slot name of a member of a corlib generic interface instantiation ->
    // its name with the open parameter types ("CompareTo(!0)"): the variance
    // pass substitutes another instantiation's arguments into it
    private readonly Dictionary<string, string> _slotOpen = new(StringComparer.Ordinal);

    /// <summary>The open form of a corlib generic interface slot's method
    /// part ("CompareTo(!0)"), null for any other slot.</summary>
    public string? SlotOpenName(string slotName) => _slotOpen.TryGetValue(slotName, out var o) ? o : null;

    private string SlotSuffix(BlobHandle signature, ImmutableArray<string> context)
    {
        var blob = md.GetBlobReader(signature);
        var ms = new SignatureDecoder<string, ImmutableArray<string>>(_typeNames, md, context).DecodeMethodSignature(ref blob);
        return ms.ParameterTypes.Length == 0 ? "" : "(" + string.Join(",", ms.ParameterTypes) + ")";
    }

    /// <summary>A method's parameter types for its slot name: "" without
    /// parameters, else "(T1,T2)".</summary>
    public string SlotSuffix(MethodDefinitionHandle h) =>
        SlotSuffix(md.GetMethodDefinition(h).Signature, ImmutableArray<string>.Empty);

    /// <summary>A method's result and parameter types: "System.Byte(System.Int32)".</summary>
    public string SignatureOf(MethodDefinition m)
    {
        var s = m.DecodeSignature(_typeNames, ImmutableArray<string>.Empty);
        return s.ReturnType + "(" + string.Join(",", s.ParameterTypes) + ")";
    }

    /// <summary>A member reference's parameter types for its slot name, the
    /// parent instantiation's type arguments put in for !n.</summary>
    public string SlotSuffix(MemberReferenceHandle h)
    {
        var mr = md.GetMemberReference(h);
        var context = ImmutableArray<string>.Empty;
        if (mr.Parent.Kind == HandleKind.TypeSpecification)
        {
            var spec = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)mr.Parent).Signature);
            if (spec.ReadByte() == 0x15)
            {
                        var dec = new SignatureDecoder<string, ImmutableArray<string>>(_typeNames, md, context);
                spec.ReadByte();
                spec.ReadTypeHandle();
                int n = spec.ReadCompressedInteger();
                var args = ImmutableArray.CreateBuilder<string>(n);
                for (int i = 0; i < n; i++)
                    args.Add(dec.DecodeType(ref spec));
                context = args.MoveToImmutable();
            }
        }
        return SlotSuffix(mr.Signature, context);
    }

    /// <summary>
    /// The virtual-slot name of a member reference: its name, or for a member
    /// of an interface some type of the unit implements its name + "|" + that
    /// interface (InterfaceKey) - so IEnumerator`1&lt;int32&gt;::get_Current,
    /// the non-generic IEnumerator::get_Current (an iterator implements both,
    /// one returning int, the other a box) and a class's own get_Current are
    /// three different slots. A member of a generic instantiation (a
    /// GENERICINST TypeSpec parent) always gets the decorated name.
    /// </summary>
    public string SlotName(MemberReferenceHandle h)
    {
        var mr = md.GetMemberReference(h);
        string name = md.GetString(mr.Name) + SlotSuffix(h);
        string? key = InterfaceKey(mr.Parent);
        if (key == null)
            return name;
        if (mr.Parent.Kind == HandleKind.TypeSpecification)
        {
            var spec = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)mr.Parent).Signature);
            if (spec.ReadByte() == 0x15)
            {
                spec.ReadByte();
                spec.ReadTypeHandle();
                int n = spec.ReadCompressedInteger();
                var open = ImmutableArray.CreateRange(Enumerable.Range(0, n).Select(i => "!" + i));
                _slotOpen.TryAdd(name + "|" + key, md.GetString(mr.Name) + SlotSuffix(mr.Signature, open));
            }
            return name + "|" + key;
        }
        bool isIface = mr.Parent.Kind == HandleKind.TypeDefinition
            ? isInterface.TryGetValue((TypeDefinitionHandle)mr.Parent, out var ii) && ii
            : ImplementedInterfaces.Contains(key) || CorlibTypes.IsInterfaceName(key);
        return isIface ? name + "|" + key : name;
    }

    /// <summary>The interfaces (InterfaceKey) a type lists itself in its
    /// InterfaceImpl rows (Roslyn lists every interface it implements,
    /// inherited interfaces included, but not those of its base classes).</summary>
    public IEnumerable<string> DirectInterfacesOf(TypeDefinitionHandle h)
    {
        foreach (var ih in md.GetTypeDefinition(h).GetInterfaceImplementations())
            if (InterfaceKey(md.GetInterfaceImplementation(ih).Interface) is { } key)
                yield return key;
    }

    /// <summary>A signature's type by the same names.</summary>
    public string TypeNameOf(BlobReader type) =>
        new SignatureDecoder<string, ImmutableArray<string>>(_typeNames, md, ImmutableArray<string>.Empty).DecodeType(ref type);
}
