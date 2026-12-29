using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace M12.AOT.Generics;

/// <summary>
/// Reflection's needs of the metadata (C# roadmap 4.3): custom attributes and
/// generic type definitions.
///
/// A custom attribute is data in the metadata; the program sees an object. For
/// every type / method / field / property that has attributes whose class the
/// unit has (its own, or corlib's ObsoleteAttribute ... that M12.CoreLib
/// implements), one static method is written that makes them - `new object[] {
/// new A(args) { Name = value }, ... }` in IL - so strings, enums, arrays and
/// typeof are compiled as anywhere else. The type's reflection table names the
/// method (ReflectionTables.cs); a program without reflection links none of them.
/// An attribute of a class the unit does not have (the compiler's
/// NullableAttribute, CompilerGeneratedAttribute) is not in the tables.
///
/// `typeof(Box&lt;&gt;)` and Type.GetGenericTypeDefinition need a descriptor for the
/// definition itself, which has no code: an empty type of the same name.
/// </summary>
internal sealed partial class GenericInstantiator
{
    /// <summary>Token of a type / method / field / property of the last output
    /// image -> token of the method that makes its attributes.</summary>
    public static readonly Dictionary<int, int> LastAttributeFactories = new();

    /// <summary>A closed type's token -> its definition's (the empty type).</summary>
    public static readonly Dictionary<int, int> LastDefinitionOf = new();

    /// <summary>The definitions' tokens; true: of a value type.</summary>
    public static readonly Dictionary<int, bool> LastDefinitions = new();

    private sealed record AttributeUse(OMethod Ctor, CustomAttributeValue<TS> Value, (TS Type, OMethod? Setter, OField? Field)[] Named);

    private readonly Dictionary<int, OMethod> _factories = new();                  // by the source entity's token
    private readonly Dictionary<OMethod, List<AttributeUse>> _attributeUses = new();
    private readonly Dictionary<TypeDefinitionHandle, OType> _definitions = new();
    private int _attributesDone;
    private bool _reflects;

    private bool Reflects() => _md.TypeDefinitions.Any(h => _md.GetString(_md.GetTypeDefinition(h).Name) == "ReflectionRuntime"
        && _md.GetString(_md.GetTypeDefinition(h).Namespace) == "M12.CoreLib.Reflection");

    // ------------------------------------------------- generic definitions

    /// <summary>The empty type that stands for a generic type definition.</summary>
    private OType Definition(TypeDefinitionHandle def)
    {
        if (_definitions.TryGetValue(def, out var known))
            return known;
        if (_emitting)
            throw new InvalidOperationException("generic: definition discovered while emitting");
        var td = _md.GetTypeDefinition(def);
        var t = new OType
        {
            Key = "d" + MetadataTokens.GetToken(def).ToString("X8"),
            Name = _md.GetString(td.Name),
            Namespace = _md.GetString(td.Namespace),
            Attributes = td.Attributes & ~(TypeAttributes.LayoutMask | TypeAttributes.BeforeFieldInit),
            Base = (td.Attributes & TypeAttributes.Interface) != 0 ? null : new TPrim(0x1C),
        };
        _definitions[def] = t;
        if (td.IsNested)
        {
            var e = td.GetDeclaringType();
            t.Enclosing = _md.GetTypeDefinition(e).GetGenericParameters().Count == 0 ? _originals[e] : Definition(e);
        }
        _types.Add(t);
        return t;
    }

    /// <summary>`ldtoken` of an open generic type, null for any other.</summary>
    private OType? OpenDefinition(EntityHandle h)
    {
        TypeDefinitionHandle def;
        if (h.Kind == HandleKind.TypeDefinition)
            def = (TypeDefinitionHandle)h;
        else if (h.Kind != HandleKind.TypeReference || !_shimByCorlibName.TryGetValue(RefFullName((TypeReferenceHandle)h), out def))
            return null;
        return _md.GetTypeDefinition(def).GetGenericParameters().Count > 0 ? Definition(def) : null;
    }

    // ---------------------------------------------------- custom attributes

    /// <summary>The factories of every type made since the last call; true when
    /// there is something new to scan.</summary>
    private bool AttributeFactories()
    {
        if (!_reflects)
            return false;
        int before = _factories.Count;
        for (; _attributesDone < _types.Count; _attributesDone++)
        {
            var t = _types[_attributesDone];
            if (t.Def.IsNil || DefFullName(t.Def).StartsWith("M12.CoreLib.", StringComparison.Ordinal))
            {
                // the class library: what is on its public types ([Flags]), not on their members
                if (!t.Def.IsNil && (t.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public && !t.IsClosed)
                    FactoryOf(t.Def, _md.GetTypeDefinition(t.Def).GetCustomAttributes());
                continue;
            }
            var td = _md.GetTypeDefinition(t.Def);
            FactoryOf(t.Def, td.GetCustomAttributes());
            foreach (var mh in td.GetMethods())
                FactoryOf(mh, _md.GetMethodDefinition(mh).GetCustomAttributes());
            foreach (var fh in td.GetFields())
                FactoryOf(fh, _md.GetFieldDefinition(fh).GetCustomAttributes());
            foreach (var ph in td.GetProperties())
                FactoryOf(ph, _md.GetPropertyDefinition(ph).GetCustomAttributes());
        }
        return _factories.Count > before;
    }

    private void FactoryOf(EntityHandle owner, CustomAttributeHandleCollection attributes)
    {
        int token = MetadataTokens.GetToken(owner);
        if (attributes.Count == 0 || _factories.ContainsKey(token))
            return;
        var uses = new List<AttributeUse>();
        foreach (var ah in attributes)
        {
            var ca = _md.GetCustomAttribute(ah);
            MTarget ctor;
            try
            {
                ctor = ResolveMethod(MetadataTokens.GetToken(ca.Constructor), Ctx.Empty);
            }
            catch (NotSupportedException)
            {
                continue;       // a constructor M12.CoreLib's class does not have
            }
            if (ctor is not MOwn own)
                continue;
            var value = ca.DecodeValue(new AttributeTypes(this));
            var named = new (TS, OMethod?, OField?)[value.NamedArguments.Length];
            for (int i = 0; i < named.Length; i++)
                named[i] = NamedMember(own.M.Owner, value.NamedArguments[i]);
            uses.Add(new AttributeUse(own.M, value, named));
        }
        if (uses.Count == 0)
            return;
        var holder = Holder();
        var m = new OMethod { Owner = holder, Name = "Attributes[" + token.ToString("X8") + "]", Synthetic = Synth.Attributes, SynthType = new TSz(new TPrim(0x1C)) };
        holder.Methods.Add(m);
        _attributeUses[m] = uses;
        _factories[token] = m;
        _work.Enqueue(m);
    }

    // what `Name = value` sets: a property's setter or a field, of the class or a base
    private (TS, OMethod?, OField?) NamedMember(OType t, CustomAttributeNamedArgument<TS> a)
    {
        for (OType? c = t; c != null; c = c.Base == null ? null : OwnTypeOf(c.Base))
        {
            if (c.Def.IsNil)
                break;
            foreach (var f in c.Fields)
                if (a.Kind == CustomAttributeNamedArgumentKind.Field && _md.GetString(_md.GetFieldDefinition(f.Def).Name) == a.Name)
                    return (FieldTypeOf(f), null, f);
            foreach (var m in c.Methods)
                if (a.Kind == CustomAttributeNamedArgumentKind.Property && m.Synthetic == Synth.None && m.Name == "set_" + a.Name)
                    return (Subst(TypeSigOps.StripMods(MethodSig(_md.GetMethodDefinition(m.Def).Signature).ParameterTypes[0]), CtxOf(m)), m, null);
        }
        throw new NotSupportedException($"generic: attribute {t.Name} has no member {a.Name}");
    }

    private void ScanAttributes(OMethod m)
    {
        foreach (var use in _attributeUses[m])
        {
            foreach (var a in use.Value.FixedArguments)
                RequireArgument(a.Type, a.Value);
            foreach (var a in use.Value.NamedArguments)
                RequireArgument(a.Type, a.Value);
        }
        Require(m.SynthType!);
    }

    private void RequireArgument(TS type, object? value)
    {
        Require(type);
        if (value is TS named)
            Require(named);
        if (value is ImmutableArray<CustomAttributeTypedArgument<TS>> items)
            foreach (var x in items)
                RequireArgument(x.Type, x.Value);
    }

    private int EmitAttributes(OMethod m, MethodBodyStreamEncoder bodies)
    {
        var uses = _attributeUses[m];
        var ie = new InstructionEncoder(new BlobBuilder());
        ie.LoadConstantI4(uses.Count);
        ie.OpCode(ILOpCode.Newarr);
        ie.Token(TypeToken(new TPrim(0x1C)));
        for (int i = 0; i < uses.Count; i++)
        {
            var use = uses[i];
            ie.OpCode(ILOpCode.Dup);
            ie.LoadConstantI4(i);
            var want = MethodSig(_md.GetMethodDefinition(use.Ctor.Def).Signature).ParameterTypes;
            for (int k = 0; k < want.Length; k++)
                LoadArgument(ie, Subst(TypeSigOps.StripMods(want[k]), CtxOf(use.Ctor)), use.Value.FixedArguments[k].Type, use.Value.FixedArguments[k].Value);
            ie.OpCode(ILOpCode.Newobj);
            ie.Token(use.Ctor.Out);
            for (int k = 0; k < use.Named.Length; k++)
            {
                var (type, setter, field) = use.Named[k];
                ie.OpCode(ILOpCode.Dup);
                LoadArgument(ie, type, use.Value.NamedArguments[k].Type, use.Value.NamedArguments[k].Value);
                ie.OpCode(setter != null ? ILOpCode.Callvirt : ILOpCode.Stfld);
                ie.Token(setter != null ? setter.Out : field!.Out);
            }
            ie.OpCode(ILOpCode.Stelem_ref);
        }
        ie.OpCode(ILOpCode.Ret);
        return bodies.AddMethodBody(ie, maxStack: 24);
    }

    // one argument on the stack: `want` is the parameter's type, `type` the value's
    private void LoadArgument(InstructionEncoder ie, TS want, TS type, object? value)
    {
        switch (value)
        {
            case null:
                ie.OpCode(ILOpCode.Ldnull);
                return;
            case string s:
                ie.LoadString(_mb!.GetOrAddUserString(s));
                return;
            case TS named:
                ie.OpCode(ILOpCode.Ldtoken);
                ie.Token(TypeToken(named));
                ie.Call(TypeFromHandle());
                return;
            case ImmutableArray<CustomAttributeTypedArgument<TS>> items:
                {
                    var elem = type is TSz sz ? sz.Elem : new TPrim(0x1C);
                    ie.LoadConstantI4(items.Length);
                    ie.OpCode(ILOpCode.Newarr);
                    ie.Token(TypeToken(elem));
                    for (int i = 0; i < items.Length; i++)
                    {
                        ie.OpCode(ILOpCode.Dup);
                        ie.LoadConstantI4(i);
                        LoadArgument(ie, elem, items[i].Type, items[i].Value);
                        // as the C# compiler: a primitive's own opcode, stelem T for an enum
                        var op = elem is not TPrim p ? (elem is TNamed { IsValue: true } ? ILOpCode.Stelem : ILOpCode.Stelem_ref) : p.Code switch
                        {
                            0x02 or 0x04 or 0x05 => ILOpCode.Stelem_i1,         // bool, sbyte, byte
                            0x03 or 0x06 or 0x07 => ILOpCode.Stelem_i2,         // char, short, ushort
                            0x08 or 0x09 => ILOpCode.Stelem_i4,
                            0x0A or 0x0B => ILOpCode.Stelem_i8,
                            0x0C => ILOpCode.Stelem_r4,
                            0x0D => ILOpCode.Stelem_r8,
                            _ => ILOpCode.Stelem_ref,                           // string, object
                        };
                        ie.OpCode(op);
                        if (op == ILOpCode.Stelem)
                            ie.Token(TypeToken(elem));
                    }
                    return;
                }
            case long l:
                ie.LoadConstantI8(l);
                break;
            case ulong ul:
                ie.LoadConstantI8(unchecked((long)ul));
                break;
            case float f:
                ie.LoadConstantR4(f);
                break;
            case double d:
                ie.LoadConstantR8(d);
                break;
            case bool b:
                ie.LoadConstantI4(b ? 1 : 0);
                break;
            case char c:
                ie.LoadConstantI4(c);
                break;
            case uint u:
                ie.LoadConstantI4(unchecked((int)u));
                break;
            default:
                ie.LoadConstantI4(Convert.ToInt32(value));
                break;
        }
        if (want is TPrim { Code: 0x1C })
        {
            ie.OpCode(ILOpCode.Box);
            ie.Token(TypeToken(type));
        }
    }

    // System.Type System.Type::GetTypeFromHandle(System.RuntimeTypeHandle)
    private MemberReferenceHandle TypeFromHandle()
    {
        var type = CorlibRef("Type");
        var sig = new BlobBuilder();
        sig.WriteByte(0x00);
        sig.WriteCompressedInteger(1);
        sig.WriteByte(0x12);
        sig.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(type));
        sig.WriteByte(0x11);
        sig.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(CorlibRef("RuntimeTypeHandle")));
        return MemberRef(type, "GetTypeFromHandle", sig);
    }

    private TypeReferenceHandle CorlibRef(string name)
    {
        foreach (var h in _md.TypeReferences)
        {
            var tr = _md.GetTypeReference(h);
            if (_md.GetString(tr.Name) == name && _md.GetString(tr.Namespace) == "System")
                return h;
        }
        throw new NotSupportedException($"generic: the unit has no reference to System.{name}");
    }

    /// <summary>The image's tokens for the compiler's tables.</summary>
    private void PublishReflection()
    {
        void Publish(EntityHandle source, EntityHandle output)
        {
            if (_factories.TryGetValue(MetadataTokens.GetToken(source), out var f))
                LastAttributeFactories[MetadataTokens.GetToken(output)] = MetadataTokens.GetToken(f.Out);
        }
        foreach (var t in _types)
        {
            if (t.Def.IsNil)
                continue;
            Publish(t.Def, t.Out);
            foreach (var m in t.Methods)
                if (m.Synthetic == Synth.None)
                    Publish(m.Def, m.Out);
            foreach (var f in t.Fields)
                Publish(f.Def, f.Out);
            if (t.IsClosed && _definitions.TryGetValue(t.Def, out var d))
                LastDefinitionOf[MetadataTokens.GetToken(t.Out)] = MetadataTokens.GetToken(d.Out);
        }
        foreach (var (def, d) in _definitions)
            LastDefinitions[MetadataTokens.GetToken(d.Out)] = IsValueDef(def);
    }

    /// <summary>The types an attribute's blob names.</summary>
    private sealed class AttributeTypes : ICustomAttributeTypeProvider<TS>
    {
        private readonly GenericInstantiator _g;

        public AttributeTypes(GenericInstantiator g)
        {
            _g = g;
        }

        public TS GetPrimitiveType(PrimitiveTypeCode typeCode) => new TPrim((byte)typeCode);
        public TS GetSystemType() => new TNamed(_g.CorlibRef("Type"), false);
        public TS GetSZArrayType(TS elementType) => new TSz(elementType);
        public TS GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => _g.Named(handle, rawTypeKind);
        public TS GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => _g.Named(handle, rawTypeKind);
        public bool IsSystemType(TS type) => type is TNamed { Handle.Kind: HandleKind.TypeReference } n && _g.RefFullName((TypeReferenceHandle)n.Handle) == "System.Type";

        public PrimitiveTypeCode GetUnderlyingEnumType(TS type)
        {
            if (type is TNamed { Handle.Kind: HandleKind.TypeDefinition } n && _g.EnumUnderlying((TypeDefinitionHandle)n.Handle) is var code and not 0)
                return (PrimitiveTypeCode)code;
            throw new NotSupportedException($"generic: an attribute argument of the enum {_g.Display(type)}, which the unit does not have");
        }

        /// <summary>"Ns.Outer+Inner`1[[System.Int32, ...]][], Assembly": the C# compiler's names.</summary>
        public TS GetTypeFromSerializedName(string name)
        {
            int at = 0;
            return Parse(name, ref at);
        }

        private TS Parse(string s, ref int at)
        {
            int from = at;
            while (at < s.Length && s[at] is not ('[' or ']' or ','))
                at++;
            string full = s.Substring(from, at - from).Trim();
            TS t = _g.TypeByName(full);
            while (at < s.Length && s[at] == '[')
            {
                if (at + 1 < s.Length && s[at + 1] == ']')
                {
                    at += 2;
                    t = new TSz(t);
                    continue;
                }
                if (at + 1 >= s.Length || s[at + 1] != '[')
                    throw new NotSupportedException($"generic: typeof({s}) as an attribute argument");
                var args = new List<TS>();
                at++;
                while (at < s.Length && s[at] == '[')
                {
                    at++;
                    args.Add(Parse(s, ref at));
                    while (at < s.Length && s[at] != ']')
                        at++;           // the argument's assembly
                    at++;
                    if (at < s.Length && s[at] == ',')
                        at++;
                }
                at++;
                t = _g.Instantiation(t, args.ToArray());
            }
            return t;
        }
    }

    private TS TypeByName(string full)
    {
        if (full.StartsWith("System.", StringComparison.Ordinal) && PrimitiveByName.TryGetValue(full.Substring(7), out byte code))
            return new TPrim(code);
        if (_shimByCorlibName.TryGetValue(full, out var shim))
            return new TNamed(shim, IsValueDef(shim));
        foreach (var h in _md.TypeDefinitions)
            if (DefFullName(h) == full)
                return new TNamed(h, IsValueDef(h));
        foreach (var h in _md.TypeReferences)
            if (RefFullName(h) == full)
                return new TNamed(h, KnownValueRefs.Contains(full));
        throw new NotSupportedException($"generic: typeof({full}) as an attribute argument: the unit has no such type");
    }
}
