using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace M12.AOT.Generics;

/// <summary>
/// Real generics for M12AOT: instantiation by specialization
/// (monomorphization), done at the metadata level so the rest of the
/// compiler - which is keyed on metadata tokens and TypeDefinitionHandles
/// everywhere (layouts, vtables, descriptors, static fields, cctors, GC maps,
/// interface dispatch) - sees nothing but ordinary, non-generic types.
///
/// Input: the unit's PE image. Output: a new PE image (same assembly) where
///   - every generic type / generic method that the program really uses with
///     some argument list exists as its own closed TypeDef / MethodDef
///     ("GBox`1[System.Int32]", "Max[System.Int64]"): every signature, field,
///     local, base type, interface and IL token substituted (!n / !!n ->
///     the arguments), so a value-type argument gets its real size and every
///     instantiation its own static fields and static constructor;
///   - every reference to an instantiation (a MemberRef on a GENERICINST
///     TypeSpec, a MethodSpec, a TypeSpec token) is rewritten to the closed
///     member - so a call into Box&lt;int&gt; is a plain call to a MethodDef;
///   - open generic definitions are gone (nothing can compile them), and
///     instantiations nobody reaches are never created (on demand, from the
///     non-generic code outward: a worklist over method bodies);
///   - corlib generic VALUE types the unit implements itself (M12.CoreLib
///     Nullable`1 / Span`1 / ReadOnlySpan`1 - C# sources linked into the
///     unit, compiler/Corlib/CorlibShims.cs) replace the System ones: every
///     System.Nullable`1&lt;X&gt; is M12.CoreLib.Nullable`1&lt;X&gt;, member
///     references are bound by name + signature, and box / unbox.any of a
///     Nullable become calls to its M12Box / M12Unbox (ECMA boxing rules);
///   - `new T()` (Activator.CreateInstance&lt;T&gt;) becomes a generated
///     method per T (newobj of its default constructor, or a zeroed value).
/// Corlib generic types the runtime already models (Func / Action /
/// Predicate delegates, IEnumerable`1 / IEnumerator`1 / IEquatable`1 ...
/// interfaces) stay MemberRefs on GENERICINST TypeSpecs, with the arguments
/// substituted - the object model dispatches them (CorlibCalls.Map).
///
/// Generic virtual methods: an instantiation of a virtual generic method
/// also instantiates every override in the classes derived from its owner
/// (and every same-name implementation in a class implementing its interface)
/// - each closed override has the same name ("Visit[System.Int32]"), so the
/// ordinary (name, parameter count) virtual slot dispatches it.
///
/// Constraints are verified per instantiation (class / struct / new() / base
/// class / interfaces): Roslyn already rejects violations in C#, so one here
/// means a substitution bug - a hard error.
///
/// Instruction sizes never change (a token is rewritten in place, box/unbox.any
/// of a Nullable become same-size calls), so branch offsets and exception
/// regions are copied as they are.
///
/// An assembly with no generic definitions is returned as null: the compiler
/// then reads the original image, byte for byte as before.
/// </summary>
internal sealed partial class GenericInstantiator
{
    private const int MaxInstantiations = 20000;
    private const int MaxTypeDepth = 12;

    private readonly PEReader _pe;
    private readonly MetadataReader _md;
    private readonly Action<string> _log;
    private readonly SignatureDecoder<TS, object?> _dec;

    // output model
    private readonly List<OType> _types = new();
    private readonly Dictionary<TypeDefinitionHandle, OType> _originals = new();
    private readonly Dictionary<string, OType> _closed = new();
    private readonly Dictionary<string, OMethod> _closedMethods = new();
    private readonly Queue<OMethod> _work = new();
    private readonly Queue<OType> _typeExtras = new();
    // System.Nullable`1 -> M12.CoreLib.Nullable`1, ...
    private readonly Dictionary<string, TypeDefinitionHandle> _shimByCorlibName = new();
    private readonly HashSet<TypeDefinitionHandle> _shimDefs = new();
    // System.String -> M12.CoreLib.CorlibString, ...: corlib members
    // implemented in C# (static methods; an instance member's `this` is the
    // first parameter, by reference for a value type) - StaticShim
    private readonly Dictionary<string, List<TypeDefinitionHandle>> _staticShims = new();   // several: M12.CoreLib's and M12.CoreLib.Bcl's
    private readonly HashSet<TypeDefinitionHandle> _staticShimDefs = new();
    private TypeDefinitionHandle _refSlotDef;
    // the corlib namespaces a CorlibX may stand for (X's own name decides)
    private static readonly string[] StaticShimNamespaces =
    {
        "System", "System.Runtime.CompilerServices", "System.Runtime.InteropServices", "System.Collections.Generic",
    };
    private readonly Dictionary<string, OMethod> _createInstance = new();
    private OType? _holder;
    private bool _emitting;
    private int _closedTypeCount, _closedMethodCount;

    /// <summary>The last Expand's closed types with a variant type parameter:
    /// closed TypeDef token -> (definition token of the input, variance per
    /// parameter - GenericParameterAttributes Covariant 1 / Contravariant 2 -,
    /// the type arguments as tokens of the output image).</summary>
    public static readonly Dictionary<int, (int Def, byte[] Variance, int[] Args)> LastVariance = new();

    /// <summary>The last Expand's closed types (their output TypeDef token)
    /// -> their type arguments' tokens (TypeDef / TypeRef / TypeSpec of the
    /// output image): Type.GetGenericArguments (ReflectionTables.cs, 2.7).</summary>
    public static readonly Dictionary<int, int[]> LastClosedArgs = new();

    public static byte[]? Expand(byte[] image, Action<string> log)
    {
        LastVariance.Clear();
        LastClosedArgs.Clear();
        LastAttributeFactories.Clear();
        LastDefinitionOf.Clear();
        LastDefinitions.Clear();
        using var pe = new PEReader(ImmutableArray.Create(image));
        var md = pe.GetMetadataReader();
        bool any = md.TypeDefinitions.Any(t => md.GetTypeDefinition(t).GetGenericParameters().Count > 0)
            || md.MethodDefinitions.Any(m => md.GetMethodDefinition(m).GetGenericParameters().Count > 0)
            // a merged library's members (AssemblyMerger): resolved here, too
            || md.MemberReferences.Any(r => md.GetMemberReference(r).Parent.Kind == HandleKind.TypeDefinition);
        if (!any)
            return null;
        var gi = new GenericInstantiator(pe, md, log);
        return gi.Run();
    }

    private GenericInstantiator(PEReader pe, MetadataReader md, Action<string> log)
    {
        _pe = pe;
        _md = md;
        _log = log;
        _dec = new SignatureDecoder<TS, object?>(new Provider(this), md, null);
    }

    // ================================================================ model

    private sealed class OType
    {
        public TypeDefinitionHandle Def;          // nil for the generated holder type
        public TS[] Args = TypeSigOps.None;
        public string Key = "";
        public string Name = "";
        public string Namespace = "";
        public TypeAttributes Attributes;
        public bool IsValue;
        public OType? Enclosing;
        public TS? Base;
        public readonly List<TS> Interfaces = new();
        public readonly List<OField> Fields = new();
        public readonly List<OMethod> Methods = new();
        public readonly Dictionary<MethodDefinitionHandle, OMethod> MethodOf = new();
        public readonly Dictionary<FieldDefinitionHandle, OField> FieldOf = new();
        public TypeDefinitionHandle Out;
        public int FirstField, FirstMethod;

        public bool IsClosed => Args.Length > 0;
    }

    private sealed class OField
    {
        public FieldDefinitionHandle Def;
        public OType Owner = null!;
        public FieldDefinitionHandle Out;
    }

    private enum Synth
    {
        None,
        CreateInstance,
        // ValueType.Equals(object) / GetHashCode() of a struct that has none
        // of its own: field by field (GenericInstantiator.Bcl.cs)
        StructEquals,
        StructHash,
        // the attributes of a type or member, made anew (GenericInstantiator.Attributes.cs)
        Attributes,
    }

    private sealed class OMethod
    {
        public MethodDefinitionHandle Def;
        public OType Owner = null!;
        public TS[] MethodArgs = TypeSigOps.None;
        public string Name = "";
        public Synth Synthetic;
        public TS? SynthType;
        public MethodDefinitionHandle Out;
        public int FirstParam;
        public int BodyOffset = -1;
    }

    private readonly record struct Ctx(TS[] TypeArgs, TS[] MethodArgs)
    {
        public static readonly Ctx Empty = new(TypeSigOps.None, TypeSigOps.None);
    }

    private static Ctx CtxOf(OMethod m) => new(m.Owner.Args, m.MethodArgs);

    private static Ctx CtxOf(OType t) => new(t.Args, TypeSigOps.None);

    private static TS Subst(TS t, Ctx c) => TypeSigOps.Subst(t, c.TypeArgs, c.MethodArgs);

    // ============================================================ decoding

    private sealed class Provider : ISignatureTypeProvider<TS, object?>
    {
        private readonly GenericInstantiator _g;

        public Provider(GenericInstantiator g)
        {
            _g = g;
        }

        public TS GetPrimitiveType(PrimitiveTypeCode typeCode) => new TPrim((byte)typeCode);
        public TS GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => _g.Named(handle, rawTypeKind);
        public TS GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => _g.Named(handle, rawTypeKind);
        public TS GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => _g.DecodeTypeSpec(handle);
        public TS GetSZArrayType(TS elementType) => new TSz(elementType);
        public TS GetArrayType(TS elementType, ArrayShape shape) => new TArr(elementType, shape);
        public TS GetByReferenceType(TS elementType) => new TRef(elementType);
        public TS GetPointerType(TS elementType) => new TPtr(elementType);
        public TS GetPinnedType(TS elementType) => new TPinned(elementType);
        public TS GetGenericInstantiation(TS genericType, ImmutableArray<TS> typeArguments) => _g.Instantiation(genericType, typeArguments.ToArray());
        public TS GetGenericTypeParameter(object? genericContext, int index) => new TVar(index);
        public TS GetGenericMethodParameter(object? genericContext, int index) => new TMVar(index);
        public TS GetFunctionPointerType(MethodSignature<TS> signature) => new TFn(signature);
        public TS GetModifiedType(TS modifier, TS unmodifiedType, bool isRequired) => new TMod(isRequired, modifier, unmodifiedType);
    }

    private static readonly Dictionary<string, byte> PrimitiveByName = new()
    {
        ["Void"] = 0x01, ["Boolean"] = 0x02, ["Char"] = 0x03, ["SByte"] = 0x04, ["Byte"] = 0x05, ["Int16"] = 0x06,
        ["UInt16"] = 0x07, ["Int32"] = 0x08, ["UInt32"] = 0x09, ["Int64"] = 0x0A, ["UInt64"] = 0x0B, ["Single"] = 0x0C,
        ["Double"] = 0x0D, ["String"] = 0x0E, ["TypedReference"] = 0x16, ["IntPtr"] = 0x18, ["UIntPtr"] = 0x19, ["Object"] = 0x1C,
    };

    private static readonly HashSet<string> KnownValueRefs = new()
    {
        "System.Decimal", "System.DateTime", "System.TimeSpan", "System.Guid", "System.RuntimeTypeHandle",
        "System.RuntimeFieldHandle", "System.RuntimeMethodHandle", "System.Nullable`1", "System.Span`1",
        "System.ReadOnlySpan`1", "System.Collections.Generic.KeyValuePair`2", "System.ValueTuple`2", "System.ValueTuple`3",
    };

    private TS Named(TypeDefinitionHandle h, byte raw) => new TNamed(h, raw == 0x11 || IsValueDef(h));

    private TS Named(TypeReferenceHandle h, byte raw)
    {
        var tr = _md.GetTypeReference(h);
        string ns = _md.GetString(tr.Namespace);
        string name = _md.GetString(tr.Name);
        if (ns == "System" && tr.ResolutionScope.Kind != HandleKind.TypeReference && PrimitiveByName.TryGetValue(name, out byte code))
            return new TPrim(code);
        // a non-generic corlib value type the unit implements (the generic
        // ones are replaced in Instantiation); nested: YieldAwaitable.YieldAwaiter
        if (!name.Contains('`') && _shimByCorlibName.TryGetValue(RefFullName(h), out var shim)
            && _md.GetTypeDefinition(shim).GetGenericParameters().Count == 0)
            return new TNamed(shim, IsValueDef(shim));   // a class too: System.Reflection.MethodInfo (2.7)
        return new TNamed(h, raw == 0x11 || KnownValueRefs.Contains(ns + "." + name));
    }

    private TS Instantiation(TS genericType, TS[] args)
    {
        if (genericType is not TNamed n)
            throw new NotSupportedException("generic: GENERICINST of a non-named type");
        if (n.Handle.Kind == HandleKind.TypeReference && _shimByCorlibName.TryGetValue(RefFullName((TypeReferenceHandle)n.Handle), out var shim))
            return new TGen(shim, IsValueDef(shim), args);
        // M12.CoreLib.Ref<R> is R itself (CorlibUnsafe.cs): ReadOnlySpan<Ref<string>>
        // in C# is ReadOnlySpan<string> here - the type corlib's signatures have
        if (!_refSlotDef.IsNil && n.Handle.Kind == HandleKind.TypeDefinition && (TypeDefinitionHandle)n.Handle == _refSlotDef && args.Length == 1)
            return args[0];
        return new TGen(n.Handle, n.IsValue, args);
    }

    private TS DecodeTypeSpec(TypeSpecificationHandle h)
    {
        var blob = _md.GetBlobReader(_md.GetTypeSpecification(h).Signature);
        return _dec.DecodeType(ref blob);
    }

    private TS TypeOfHandle(EntityHandle h) => h.Kind switch
    {
        HandleKind.TypeDefinition => Named((TypeDefinitionHandle)h, 0),
        HandleKind.TypeReference => Named((TypeReferenceHandle)h, 0),
        HandleKind.TypeSpecification => DecodeTypeSpec((TypeSpecificationHandle)h),
        _ => throw new NotSupportedException($"generic: type token of kind {h.Kind}"),
    };

    private MethodSignature<TS> MethodSig(BlobHandle sig)
    {
        var blob = _md.GetBlobReader(sig);
        return _dec.DecodeMethodSignature(ref blob);
    }

    private TS FieldSig(BlobHandle sig)
    {
        var blob = _md.GetBlobReader(sig);
        return _dec.DecodeFieldSignature(ref blob);
    }

    private bool IsValueDef(TypeDefinitionHandle h)
    {
        var td = _md.GetTypeDefinition(h);
        if (td.BaseType.Kind != HandleKind.TypeReference)
            return false;
        var tr = _md.GetTypeReference((TypeReferenceHandle)td.BaseType);
        string full = _md.GetString(tr.Namespace) + "." + _md.GetString(tr.Name);
        return full == "System.ValueType" || full == "System.Enum";
    }

    private string RefFullName(TypeReferenceHandle h)
    {
        var tr = _md.GetTypeReference(h);
        string name = _md.GetString(tr.Name);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            return RefFullName((TypeReferenceHandle)tr.ResolutionScope) + "+" + name;
        string ns = _md.GetString(tr.Namespace);
        return ns.Length > 0 ? ns + "." + name : name;
    }

    private string DefFullName(TypeDefinitionHandle h)
    {
        var td = _md.GetTypeDefinition(h);
        string name = _md.GetString(td.Name);
        if (td.IsNested)
            return DefFullName(td.GetDeclaringType()) + "+" + name;
        string ns = _md.GetString(td.Namespace);
        return ns.Length > 0 ? ns + "." + name : name;
    }

    private static string PrimName(byte code) => code switch
    {
        0x01 => "System.Void", 0x02 => "System.Boolean", 0x03 => "System.Char", 0x04 => "System.SByte", 0x05 => "System.Byte",
        0x06 => "System.Int16", 0x07 => "System.UInt16", 0x08 => "System.Int32", 0x09 => "System.UInt32", 0x0A => "System.Int64",
        0x0B => "System.UInt64", 0x0C => "System.Single", 0x0D => "System.Double", 0x0E => "System.String",
        0x16 => "System.TypedReference", 0x18 => "System.IntPtr", 0x19 => "System.UIntPtr", 0x1C => "System.Object",
        _ => "?" + code,
    };

    /// <summary>CLR-style display name ("System.Int32", "Ns.GBox`1[System.Int64]").</summary>
    private string Display(TS t) => t switch
    {
        TPrim p => PrimName(p.Code),
        TNamed n => n.Handle.Kind == HandleKind.TypeDefinition ? DefFullName((TypeDefinitionHandle)n.Handle) : RefFullName((TypeReferenceHandle)n.Handle),
        TGen g => (g.Def.Kind == HandleKind.TypeDefinition ? DefFullName((TypeDefinitionHandle)g.Def) : RefFullName((TypeReferenceHandle)g.Def))
                  + "[" + string.Join(",", g.Args.Select(Display)) + "]",
        TSz s => Display(s.Elem) + "[]",
        TArr a => Display(a.Elem) + "[" + new string(',', a.Shape.Rank - 1) + "]",
        TPtr p => Display(p.Elem) + "*",
        TRef r => Display(r.Elem) + "&",
        TMod m => Display(m.Inner),
        TPinned pn => Display(pn.Elem),
        _ => t.Key,
    };

    private static bool IsValueType(TS t) => t switch
    {
        TPrim p => !p.IsReference,
        TNamed n => n.IsValue,
        TGen g => g.IsValue,
        TPtr => true,
        TFn => true,
        _ => false,
    };

    private bool IsShim(TS t, string corlibName) =>
        t is TGen g && g.Def.Kind == HandleKind.TypeDefinition && _shimByCorlibName.TryGetValue(corlibName, out var s) && s == (TypeDefinitionHandle)g.Def;

    // ====================================================== the instantiation

    private byte[] Run()
    {
        CollectShims();
        _reflects = Reflects();
        // 1. every non-generic type, as it is
        foreach (var th in _md.TypeDefinitions)
        {
            var td = _md.GetTypeDefinition(th);
            if (td.GetGenericParameters().Count > 0)
                continue;
            var t = new OType
            {
                Def = th,
                Key = "o" + MetadataTokens.GetToken(th).ToString("X8"),
                Name = _md.GetString(td.Name),
                Namespace = _md.GetString(td.Namespace),
                Attributes = td.Attributes,
                IsValue = IsValueDef(th),
            };
            _originals[th] = t;
            _types.Add(t);
        }
        // 2. their members (instantiations they reference are created on the way)
        foreach (var t in _types.ToList())
            Populate(t);
        // 3. method bodies (worklist) + generic virtual method closure
        do
        {
            Drain();
            GenericVirtualClosure();
        } while (ArrayHelpers() | AttributeFactories());
        if (_reflects)
            foreach (var t in _types.ToList())
                if (t.IsClosed && !t.Def.IsNil)
                    Definition(t.Def);
        if (_missing.Count > 0)
            throw new NotSupportedException(string.Join("\n", _missing));
        _log($"[GENERICS] {_closedTypeCount} closed type(s), {_closedMethodCount} closed method(s) instantiated"
             + (_shimDefs.Count > 0 ? $"; corlib value types implemented by M12.CoreLib: {string.Join(", ", _shimByCorlibName.Keys.OrderBy(k => k))}" : ""));
        return Emit();
    }

    /// <summary>The corlib namespace whose types a M12.CoreLib namespace
    /// implements: the threading library's (roadmap phase 3), and
    /// M12.CoreLib.Bcl[.X] = System[.X] (phase 4.1).</summary>
    private static string? CorlibNamespace(string ns) => ns switch
    {
        "M12.CoreLib.Bcl" => "System",
        _ when ns.StartsWith("M12.CoreLib.Bcl.", StringComparison.Ordinal) => "System" + ns.Substring("M12.CoreLib.Bcl".Length),
        "M12.CoreLib.Threading" => "System.Threading",
        "M12.CoreLib.Threading.Tasks" => "System.Threading.Tasks",
        "M12.CoreLib.Threading.Compiler" => "System.Runtime.CompilerServices",
        "M12.CoreLib.Threading.Exceptions" => "System",
        "M12.CoreLib.Threading.ExceptionServices" => "System.Runtime.ExceptionServices",
        _ => null,
    };

    // a corlib type and its public nested types ("Outer+Inner")
    private void AddCorlibType(string corlibName, TypeDefinitionHandle th)
    {
        _shimByCorlibName[corlibName] = th;
        _shimDefs.Add(th);
        foreach (var nh in _md.GetTypeDefinition(th).GetNestedTypes())
        {
            var nt = _md.GetTypeDefinition(nh);
            if ((nt.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPublic)
                AddCorlibType(corlibName + "+" + _md.GetString(nt.Name), nh);
        }
    }

    private void AddStaticShim(string corlibName, TypeDefinitionHandle th)
    {
        if (!_staticShims.TryGetValue(corlibName, out var l))
            _staticShims[corlibName] = l = new List<TypeDefinitionHandle>();
        l.Add(th);
    }

    private void CollectShims()
    {
        foreach (var th in _md.TypeDefinitions)
        {
            var td = _md.GetTypeDefinition(th);
            // the shims' namespace: M12.CoreLib (lib/M12.CoreLib,
            // linked into the unit as source)
            string shimNs = _md.GetString(td.Namespace);
            // corlib's System.Reflection.MethodBase / MethodInfo / FieldInfo /
            // PropertyInfo / ParameterInfo (M12.CoreLib/Reflection, M12.User
            // only; C# roadmap 2.7). Not MemberInfo: a Type is one too, and a
            // Type is a descriptor here (ObjectModel maps MemberInfo.Name)
            if (!td.IsNested && shimNs == "M12.CoreLib.Reflection"
                && _md.GetString(td.Name) is "MethodBase" or "MethodInfo" or "ConstructorInfo" or "FieldInfo" or "PropertyInfo" or "ParameterInfo")
            {
                _shimByCorlibName["System.Reflection." + _md.GetString(td.Name)] = th;
                _shimDefs.Add(th);
                continue;
            }
            // corlib's threading types (M12.CoreLib/Threading, M12.User
            // only; C# roadmap phase 3): every type of these namespaces stands
            // for the corlib one of its own name, a static class CorlibX for
            // the members of X
            if (!td.IsNested && CorlibNamespace(shimNs) is string corlibNs)
            {
                string tn = _md.GetString(td.Name);
                if (tn.StartsWith("Corlib", StringComparison.Ordinal) && (td.Attributes & TypeAttributes.Abstract) != 0 && (td.Attributes & TypeAttributes.Sealed) != 0)
                {
                    AddStaticShim(corlibNs + "." + tn.Substring(6), th);
                    _staticShimDefs.Add(th);
                }
                else if (tn == "MdArray")
                    _mdArrayDef = th;
                else if (tn == "ByType")
                    _byTypeDef = th;
                else if ((td.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public)
                    AddCorlibType(corlibNs + "." + tn, th);
                continue;
            }
            if (td.IsNested || shimNs != "M12.CoreLib")
                continue;
            string name = _md.GetString(td.Name);
            if (name == "Equality")
                _equalityDef = th;
            // ... and System.ValueTuple`1 .. `8 (M12.CoreLib/CorlibTuples.cs:
            // tuple syntax, roadmap 1.7)
            if (name is "Nullable`1" or "Span`1" or "ReadOnlySpan`1" || name.StartsWith("ValueTuple`", StringComparison.Ordinal))
            {
                _shimByCorlibName["System." + name] = th;
                _shimDefs.Add(th);
            }
            // corlib's KeyValuePair<TKey, TValue> (M12.CoreLib/CorlibKeyValuePair.cs, roadmap 1.8)
            if (name == "KeyValuePair`2")
            {
                _shimByCorlibName["System.Collections.Generic." + name] = th;
                _shimDefs.Add(th);
            }
            // corlib's List<T> (a class) and its nested List<T>.Enumerator
            // (M12.CoreLib/List.cs): programs write List<T>
            if (name == "List`1")
            {
                _shimByCorlibName["System.Collections.Generic.List`1"] = th;
                _shimDefs.Add(th);
                foreach (var nh in td.GetNestedTypes())
                {
                    _shimByCorlibName["System.Collections.Generic.List`1+" + _md.GetString(_md.GetTypeDefinition(nh).Name)] = nh;
                    _shimDefs.Add(nh);
                }
            }
            // corlib's InlineArray2`1 .. InlineArray16`1: the buffer of a
            // `params ReadOnlySpan<T>` call with 2 - 16 arguments
            // (M12.CoreLib/InlineArrays.cs: N fields of T)
            if (name.StartsWith("InlineArray", StringComparison.Ordinal) && name.EndsWith("`1", StringComparison.Ordinal))
            {
                _shimByCorlibName["System.Runtime.CompilerServices." + name] = th;
                _shimDefs.Add(th);
            }
            // Ref`1<R>: R itself (Instantiation) - ReadOnlySpan<Ref<string>> in
            // a CorlibX method is ReadOnlySpan<string>, which C# cannot write
            // with the spans' `unmanaged` constraint
            if (name == "Ref`1")
                _refSlotDef = th;
            // $"..." lowers to this (non-generic) struct: every reference to
            // the corlib one names the unit's own (Named below)
            if (name == "DefaultInterpolatedStringHandler")
            {
                _shimByCorlibName["System.Runtime.CompilerServices." + name] = th;
                _shimDefs.Add(th);
            }
            // CorlibX: members of corlib's System.X (String.Concat(string[]),
            // Math.Sqrt, Delegate.Combine ...) - a call is bound to the method
            // of the same name and signature here (StaticShim); one without a
            // match stays what it was (the object model's runtime routine, or
            // a clear error)
            if (name.Length > 6 && name.StartsWith("Corlib", StringComparison.Ordinal) && !name.Contains('`')
                && (td.Attributes & TypeAttributes.Abstract) != 0 && (td.Attributes & TypeAttributes.Sealed) != 0)
            {
                foreach (string ns in StaticShimNamespaces)
                    AddStaticShim(ns + "." + name.Substring(6), th);
                _staticShimDefs.Add(th);
            }
        }
    }

    /// <summary>A closed type's / method's name, which its labels and .asm
    /// file names are made of: over 80 characters it keeps its first 48 and a
    /// 64-bit FNV-1a hash of the whole (stable between builds, distinct for
    /// distinct names). (1, 2, .., 10) = ValueTuple`8[.., ValueTuple`3[..]]
    /// made 194-character file names: past Windows' 260-character paths in
    /// the determinism check's copy.</summary>
    private static string CapName(string name)
    {
        if (name.Length <= 80)
            return name;
        ulong h = 14695981039346656037UL;
        foreach (char c in name)
        {
            h ^= c;
            h *= 1099511628211UL;
        }
        return name.Substring(0, 48) + "~" + h.ToString("x16");
    }

    private void Populate(OType t)
    {
        var td = _md.GetTypeDefinition(t.Def);
        var ctx = CtxOf(t);
        if (td.IsNested)
        {
            var e = td.GetDeclaringType();
            int k = _md.GetTypeDefinition(e).GetGenericParameters().Count;
            t.Enclosing = k == 0 ? _originals[e] : GetClosed(e, t.Args.Take(k).ToArray());
        }
        if (!td.BaseType.IsNil)
        {
            t.Base = Subst(TypeOfHandle(td.BaseType), ctx);
            Require(t.Base);
        }
        foreach (var ih in td.GetInterfaceImplementations())
        {
            var it = Subst(TypeOfHandle(_md.GetInterfaceImplementation(ih).Interface), ctx);
            Require(it);
            t.Interfaces.Add(it);
        }
        foreach (var fh in td.GetFields())
        {
            var f = new OField { Def = fh, Owner = t };
            t.Fields.Add(f);
            t.FieldOf[fh] = f;
            Require(Subst(FieldSig(_md.GetFieldDefinition(fh).Signature), ctx));
        }
        foreach (var mh in td.GetMethods())
        {
            var md = _md.GetMethodDefinition(mh);
            if (md.GetGenericParameters().Count > 0)
                continue;   // instantiated on demand (GetClosedMethod)
            var m = new OMethod { Def = mh, Owner = t, Name = _md.GetString(md.Name) };
            t.Methods.Add(m);
            t.MethodOf[mh] = m;
            _work.Enqueue(m);
        }
        AddStructEquality(t);
        _typeExtras.Enqueue(t);
    }

    /// <summary>Every instantiation a type mentions exists (recursively).</summary>
    private void Require(TS t)
    {
        foreach (var x in TypeSigOps.Walk(t))
        {
            switch (x)
            {
                case TVar or TMVar:
                    throw new NotSupportedException($"generic: unsubstituted type parameter {x.Key}");
                case TGen g when g.Def.Kind == HandleKind.TypeDefinition:
                    GetClosed((TypeDefinitionHandle)g.Def, g.Args);
                    break;
                case TSz sz:
                    _arrayElements.TryAdd(sz.Elem.Key, sz.Elem);
                    break;
                case TNamed n when n.Handle.Kind == HandleKind.TypeDefinition && !_originals.ContainsKey((TypeDefinitionHandle)n.Handle):
                    throw new NotSupportedException($"generic: open generic type {DefFullName((TypeDefinitionHandle)n.Handle)} used without type arguments");
            }
        }
    }

    /// <summary>The output type of an own (TypeDef) type - original or
    /// closed instantiation; null for corlib types and type shapes.</summary>
    private OType? OwnTypeOf(TS t)
    {
        if (t is TNamed n && n.Handle.Kind == HandleKind.TypeDefinition)
        {
            if (_originals.TryGetValue((TypeDefinitionHandle)n.Handle, out var o))
                return o;
            throw new NotSupportedException($"generic: open generic type {DefFullName((TypeDefinitionHandle)n.Handle)} used without type arguments");
        }
        if (t is TGen g && g.Def.Kind == HandleKind.TypeDefinition)
            return GetClosed((TypeDefinitionHandle)g.Def, g.Args);
        return null;
    }

    private OType GetClosed(TypeDefinitionHandle def, TS[] args)
    {
        foreach (var a in args)
        {
            if (!a.IsClosed)
                throw new NotSupportedException($"generic: open argument {a.Key} for {DefFullName(def)}");
        }
        string key = "c" + MetadataTokens.GetToken(def).ToString("X8") + "<" + string.Join(",", args.Select(a => a.Key)) + ">";
        if (_closed.TryGetValue(key, out var known))
            return known;
        if (_emitting)
            throw new InvalidOperationException($"generic: instantiation {key} discovered only while emitting (scan missed it)");
        var td = _md.GetTypeDefinition(def);
        if (td.GetGenericParameters().Count != args.Length)
            throw new NotSupportedException($"generic: {DefFullName(def)} takes {td.GetGenericParameters().Count} type argument(s), got {args.Length}");
        if (++_closedTypeCount > MaxInstantiations || args.Any(a => TypeSigOps.Depth(a) > MaxTypeDepth))
            throw new NotSupportedException($"generic: instantiation of {DefFullName(def)} does not terminate (recursive generic expansion)");
        foreach (var a in args)
            Require(a);
        var t = new OType
        {
            Def = def,
            Args = args,
            Key = key,
            Name = CapName(_md.GetString(td.Name) + "[" + string.Join(",", args.Select(Display)) + "]"),
            Namespace = _md.GetString(td.Namespace),
            Attributes = td.Attributes,
            IsValue = IsValueDef(def),
        };
        _closed[key] = t;
        _types.Add(t);
        if (!_shimDefs.Contains(def))
            CheckConstraints(td.GetGenericParameters(), new Ctx(args, TypeSigOps.None), args, t.Name);
        Populate(t);
        return t;
    }

    private OMethod GetClosedMethod(OType owner, MethodDefinitionHandle def, TS[] margs)
    {
        string key = owner.Key + "::" + MetadataTokens.GetToken(def).ToString("X8") + "<" + string.Join(",", margs.Select(a => a.Key)) + ">";
        if (_closedMethods.TryGetValue(key, out var known))
            return known;
        if (_emitting)
            throw new InvalidOperationException($"generic: method instantiation {key} discovered only while emitting (scan missed it)");
        var md = _md.GetMethodDefinition(def);
        if (md.GetGenericParameters().Count != margs.Length)
            throw new NotSupportedException($"generic: {_md.GetString(md.Name)} takes {md.GetGenericParameters().Count} type argument(s), got {margs.Length}");
        if (++_closedMethodCount > MaxInstantiations || margs.Any(a => TypeSigOps.Depth(a) > MaxTypeDepth))
            throw new NotSupportedException($"generic: instantiation of {_md.GetString(md.Name)} does not terminate (recursive generic expansion)");
        foreach (var a in margs)
            Require(a);
        var m = new OMethod
        {
            Def = def,
            Owner = owner,
            MethodArgs = margs,
            Name = CapName(_md.GetString(md.Name) + "[" + string.Join(",", margs.Select(Display)) + "]"),
        };
        _closedMethods[key] = m;
        owner.Methods.Add(m);
        // a CorlibX method's `unmanaged` only lets C# compile its pointer
        // arithmetic (Unsafe.Add of a reference: an 8-byte slot), as for the
        // span shims' types
        if (!_staticShimDefs.Contains(owner.Def))
            CheckConstraints(md.GetGenericParameters(), new Ctx(owner.Args, margs), margs, owner.Name + "::" + m.Name);
        _work.Enqueue(m);
        return m;
    }

    private readonly List<string> _missing = new();

    private void Drain()
    {
        while (_work.Count > 0 || _typeExtras.Count > 0)
        {
            if (_work.Count > 0)
            {
                Scan(_work.Dequeue());
                continue;
            }
            ScanTypeExtras(_typeExtras.Dequeue());
        }
    }

    // MethodImpl declarations (explicit interface implementations) may name
    // instantiations (IEnumerator`1<int32>::get_Current) - resolved once in
    // scan mode so emitting never discovers anything new.
    private void ScanTypeExtras(OType t)
    {
        if (t.Def.IsNil)
            return;
        foreach (var mih in _md.GetTypeDefinition(t.Def).GetMethodImplementations())
        {
            var mi = _md.GetMethodImplementation(mih);
            if (mi.MethodBody.Kind != HandleKind.MethodDefinition || !t.MethodOf.ContainsKey((MethodDefinitionHandle)mi.MethodBody))
                continue;
            ResolveMethod(MetadataTokens.GetToken(mi.MethodDeclaration), CtxOf(t));
        }
    }

    private void Scan(OMethod m)
    {
        if (m.Synthetic != Synth.None)
        {
            ScanSynthetic(m);
            return;
        }
        var ctx = CtxOf(m);
        var md = _md.GetMethodDefinition(m.Def);
        var sig = TypeSigOps.SubstSig(MethodSig(md.Signature), ctx.TypeArgs, ctx.MethodArgs);
        Require(sig.ReturnType);
        foreach (var p in sig.ParameterTypes)
            Require(p);
        if (md.RelativeVirtualAddress == 0)
            return;
        var body = _pe.GetMethodBody(md.RelativeVirtualAddress);
        if (!body.LocalSignature.IsNil)
        {
            foreach (var l in Locals(body.LocalSignature))
                Require(Subst(l, ctx));
        }
        foreach (var r in body.ExceptionRegions)
        {
            if (r.Kind == ExceptionRegionKind.Catch)
                Require(Subst(TypeOfHandle(r.CatchType), ctx));
        }
        WalkIL(body.GetILBytes()!, ctx, null, m);
    }

    private ImmutableArray<TS> Locals(StandaloneSignatureHandle h)
    {
        var blob = _md.GetBlobReader(_md.GetStandaloneSignature(h).Signature);
        return _dec.DecodeLocalSignature(ref blob);
    }

    // ------------------------------------------------- generic virtual methods

    private void GenericVirtualClosure()
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var gm in _closedMethods.Values.ToList())
            {
                if (gm.Synthetic != Synth.None)
                    continue;
                var md = _md.GetMethodDefinition(gm.Def);
                if ((md.Attributes & MethodAttributes.Virtual) == 0)
                    continue;
                string name = _md.GetString(md.Name);
                int arity = gm.MethodArgs.Length;
                int pc = MethodSig(md.Signature).ParameterTypes.Length;
                foreach (var t in _types.ToList())
                {
                    if (t == gm.Owner || t.Def.IsNil || !DerivesFrom(t, gm.Owner))
                        continue;
                    foreach (var mh in _md.GetTypeDefinition(t.Def).GetMethods())
                    {
                        var cand = _md.GetMethodDefinition(mh);
                        if ((cand.Attributes & MethodAttributes.Virtual) == 0 || cand.GetGenericParameters().Count != arity
                            || _md.GetString(cand.Name) != name || MethodSig(cand.Signature).ParameterTypes.Length != pc)
                            continue;
                        int before = _closedMethods.Count;
                        GetClosedMethod(t, mh, gm.MethodArgs);
                        if (_closedMethods.Count != before)
                            changed = true;
                    }
                }
            }
            Drain();
        }
    }

    private bool DerivesFrom(OType t, OType target)
    {
        bool targetIsInterface = (target.Attributes & TypeAttributes.Interface) != 0;
        for (OType? cur = t; cur != null; cur = cur.Base != null ? OwnTypeOf(cur.Base) : null)
        {
            if (cur == target)
                return true;
            if (targetIsInterface && cur.Interfaces.Any(i => OwnTypeOf(i) == target))
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------ constraints

    private void CheckConstraints(GenericParameterHandleCollection gps, Ctx ctx, TS[] args, string where)
    {
        foreach (var gph in gps)
        {
            var gp = _md.GetGenericParameter(gph);
            var a = args[gp.Index];
            string pname = _md.GetString(gp.Name);
            var special = gp.Attributes & GenericParameterAttributes.SpecialConstraintMask;
            if ((special & GenericParameterAttributes.ReferenceTypeConstraint) != 0 && IsValueType(a))
                Violation(where, pname, a, "class");
            if ((special & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0 && (!IsValueType(a) || IsShim(a, "System.Nullable`1")))
                Violation(where, pname, a, "struct");
            if ((special & GenericParameterAttributes.DefaultConstructorConstraint) != 0 && !IsValueType(a) && !HasDefaultCtor(a))
                Violation(where, pname, a, "new()");
            foreach (var ch in gp.GetConstraints())
            {
                var c = Subst(TypeOfHandle(_md.GetGenericParameterConstraint(ch).Type), ctx);
                if (!Satisfies(a, c))
                    Violation(where, pname, a, Display(c));
            }
        }
    }

    private void Violation(string where, string param, TS arg, string constraint) =>
        throw new NotSupportedException($"generic: {Display(arg)} does not satisfy the constraint '{param} : {constraint}' of {where}");

    private bool HasDefaultCtor(TS t)
    {
        var o = t is TNamed or TGen ? OwnTypeOf(t) : null;
        if (o == null)
            return true;   // a corlib class: assumed (Roslyn checked it)
        foreach (var mh in _md.GetTypeDefinition(o.Def).GetMethods())
        {
            var md = _md.GetMethodDefinition(mh);
            if (_md.GetString(md.Name) == ".ctor" && MethodSig(md.Signature).ParameterTypes.Length == 0)
                return true;
        }
        return false;
    }

    // Decidable cases only: an own argument against an own or corlib
    // constraint type; a corlib argument (int : IComparable<int>, ...) passes.
    private bool Satisfies(TS arg, TS constraint)
    {
        if (constraint is TPrim { Code: 0x1C })
            return true;
        if (constraint is TNamed cn && cn.Handle.Kind == HandleKind.TypeReference)
        {
            string full = RefFullName((TypeReferenceHandle)cn.Handle);
            if (full == "System.ValueType")
                return IsValueType(arg);
        }
        var own = arg is TNamed or TGen ? (arg is TGen ag && ag.Def.Kind != HandleKind.TypeDefinition ? null : OwnTypeOf(arg)) : null;
        if (own == null)
            return true;
        for (OType? cur = own; cur != null; cur = BaseOf(cur) is { } cb ? OwnTypeOf(cb) : null)
        {
            if (BaseOf(cur) is { } b && b.Equals(constraint))
                return true;
            if (TypeSigOps.StripMods(constraint) is var sc && (CurType(cur).Equals(sc) || InterfacesOf(cur).Any(i => i.Equals(sc) || InterfaceExtends(i, sc))))
                return true;
        }
        return false;
    }

    private TS CurType(OType t) =>
        t.IsClosed ? new TGen(t.Def, t.IsValue, t.Args) : new TNamed(t.Def, t.IsValue);

    private bool InterfaceExtends(TS iface, TS target)
    {
        var o = iface is TNamed { Handle.Kind: HandleKind.TypeDefinition } or TGen { Def.Kind: HandleKind.TypeDefinition } ? OwnTypeOf(iface) : null;
        return o != null && InterfacesOf(o).Any(i => i.Equals(target) || InterfaceExtends(i, target));
    }

    // from the metadata: the type may still be waiting to be populated, or be in
    // the middle of it (`struct M : ISum<M>`, `ISum<T> where T : ISum<T>`)
    private IEnumerable<TS> InterfacesOf(OType o) =>
        _md.GetTypeDefinition(o.Def).GetInterfaceImplementations().Select(ih => Subst(TypeOfHandle(_md.GetInterfaceImplementation(ih).Interface), CtxOf(o)));

    private TS? BaseOf(OType o) => _md.GetTypeDefinition(o.Def).BaseType is { IsNil: false } b ? Subst(TypeOfHandle(b), CtxOf(o)) : null;

    // ============================================================ resolution

    private abstract class MTarget
    {
    }

    private sealed class MOwn : MTarget
    {
        public readonly OMethod M;

        public MOwn(OMethod m)
        {
            M = m;
        }
    }

    // a corlib member: the original MemberRef, re-parented on the substituted type
    private sealed class MExt : MTarget
    {
        public readonly TS Parent;
        public readonly MemberReferenceHandle Ref;

        public MExt(TS parent, MemberReferenceHandle mref)
        {
            Parent = parent;
            Ref = mref;
        }
    }

    private sealed class MExtSpec : MTarget
    {
        public readonly MExt Method;
        public readonly TS[] Args;

        public MExtSpec(MExt method, TS[] args)
        {
            Method = method;
            Args = args;
        }
    }

    private abstract class FTarget
    {
    }

    private sealed class FOwn : FTarget
    {
        public readonly OField F;

        public FOwn(OField f)
        {
            F = f;
        }
    }

    private sealed class FExt : FTarget
    {
        public readonly TS Parent;
        public readonly MemberReferenceHandle Ref;

        public FExt(TS parent, MemberReferenceHandle mref)
        {
            Parent = parent;
            Ref = mref;
        }
    }

    private MTarget ResolveMethod(int token, Ctx ctx)
    {
        var h = MetadataTokens.EntityHandle(token);
        switch (h.Kind)
        {
            case HandleKind.MethodDefinition:
                {
                    var mdh = (MethodDefinitionHandle)h;
                    var md = _md.GetMethodDefinition(mdh);
                    if (md.GetGenericParameters().Count > 0)
                        throw new NotSupportedException($"generic: generic method {_md.GetString(md.Name)} referenced without type arguments");
                    if (!_originals.TryGetValue(md.GetDeclaringType(), out var ot))
                        throw new NotSupportedException($"generic: member {_md.GetString(md.Name)} of generic type {DefFullName(md.GetDeclaringType())} referenced through its definition");
                    return new MOwn(ot.MethodOf[mdh]);
                }
            case HandleKind.MemberReference:
                {
                    var mrh = (MemberReferenceHandle)h;
                    var mr = _md.GetMemberReference(mrh);
                    var pt = ParentType(mr.Parent, ctx);
                    if (pt is TArr md2)
                        return ArrayMethod(md2, mr);
                    var own = OwnTypeOf(pt);
                    if (own != null)
                        return new MOwn(own.MethodOf[FindMethod(own, mr, 0)]);
                    var shimmed = StaticShim(pt, mr, TypeSigOps.None);
                    if (shimmed != null)
                        return shimmed;
                    if (!_emitting && pt is TGen { Def.Kind: HandleKind.TypeReference, Args.Length: 1 } ig && ArrayInterfaces.Contains(RefFullName((TypeReferenceHandle)ig.Def)))
                        _arrayInterfaceArgs.TryAdd(ig.Args[0].Key, ig.Args[0]);
                    return new MExt(pt, mrh);
                }
            case HandleKind.MethodSpecification:
                {
                    var ms = _md.GetMethodSpecification((MethodSpecificationHandle)h);
                    var blob = _md.GetBlobReader(ms.Signature);
                    var margs = _dec.DecodeMethodSpecificationSignature(ref blob).Select(a => Subst(a, ctx)).ToArray();
                    foreach (var a in margs)
                        Require(a);
                    if (ms.Method.Kind == HandleKind.MethodDefinition)
                    {
                        var mdh = (MethodDefinitionHandle)ms.Method;
                        var dt = _md.GetMethodDefinition(mdh).GetDeclaringType();
                        if (!_originals.TryGetValue(dt, out var ot))
                            throw new NotSupportedException($"generic: generic method of generic type {DefFullName(dt)} referenced through its definition");
                        if (!_byTypeDef.IsNil && (dt == _byTypeDef || dt == _equalityDef))
                        {
                            (mdh, margs) = SelectByType(dt == _equalityDef ? ByTypeMethod("Equal") : mdh, margs);
                            ot = _originals[_byTypeDef];
                            if (margs.Length == 0)
                                return new MOwn(ot.MethodOf[mdh]);
                        }
                        return new MOwn(GetClosedMethod(ot, mdh, margs));
                    }
                    if (ms.Method.Kind != HandleKind.MemberReference)
                        throw new NotSupportedException($"generic: method specification of a {ms.Method.Kind}");
                    var mrh = (MemberReferenceHandle)ms.Method;
                    var mr = _md.GetMemberReference(mrh);
                    var pt = ParentType(mr.Parent, ctx);
                    var own = OwnTypeOf(pt);
                    if (own != null)
                        return new MOwn(GetClosedMethod(own, FindMethod(own, mr, margs.Length), margs));
                    if (pt is TNamed { Handle.Kind: HandleKind.TypeReference } an && RefFullName((TypeReferenceHandle)an.Handle) == "System.Activator"
                        && _md.GetString(mr.Name) == "CreateInstance" && margs.Length == 1)
                        return new MOwn(CreateInstanceFor(margs[0]));
                    var shimmedSpec = StaticShim(pt, mr, margs);
                    if (shimmedSpec != null)
                        return shimmedSpec;
                    return new MExtSpec(new MExt(pt, mrh), margs);
                }
            default:
                throw new NotSupportedException($"generic: method token of kind {h.Kind}");
        }
    }

    /// <summary>A corlib method implemented in C# by M12.CoreLib.CorlibX
    /// (X = the corlib type's name): the static method of the same name and
    /// generic arity whose signature is the reference's - for an instance
    /// member, with `this` as the first parameter (by reference for a value
    /// type: ldarga / ldloca pass its address). null: none - the reference
    /// stays a MemberRef (the object model's runtime routine, or an error).</summary>
    private MOwn? StaticShim(TS pt, MemberReference mr, TS[] margs)
    {
        string corlib = CorlibNameOf(pt);
        if (corlib.Length == 0 || !_staticShims.TryGetValue(corlib, out var shimDefs))
            return null;
        foreach (var shimDef in shimDefs)
            if (_originals.TryGetValue(shimDef, out var shim) && StaticShimIn(shimDef, shim, pt, mr, margs) is { } found)
                return found;
        return null;
    }

    // the full name of a corlib type that is not generic, else ""
    private string CorlibNameOf(TS t) => t switch
    {
        TPrim p => PrimName(p.Code),
        TNamed { Handle.Kind: HandleKind.TypeReference } n => RefFullName((TypeReferenceHandle)n.Handle),
        _ => "",
    };

    private MOwn? StaticShimIn(TypeDefinitionHandle shimDef, OType shim, TS pt, MemberReference mr, TS[] margs)
    {
        string name = _md.GetString(mr.Name);
        var rs = MethodSig(mr.Signature);
        var want = new List<TS>();
        // `new string(...)`: String's length is only known to the constructor, so
        // it is a method that returns the string (CorlibString.Ctor)
        bool ctor = name == ".ctor" && pt is TPrim { Code: 0x0E };
        if (rs.Header.IsInstance && !ctor)
            want.Add(IsValueType(pt) ? new TRef(pt) : pt);
        foreach (var p in rs.ParameterTypes)
            want.Add(TypeSigOps.StripMods(p));
        var ret = ctor ? pt : TypeSigOps.StripMods(rs.ReturnType);
        if (ctor)
            name = "Ctor";
        // a static and an instance member of one name may come out with the
        // same parameters (String.Equals(a, b) and a.Equals(b)): the instance
        // one is "Instance" + the name then
        if (rs.Header.IsInstance && !ctor && _md.GetTypeDefinition(shimDef).GetMethods().Any(mh =>
                _md.GetString(_md.GetMethodDefinition(mh).Name) == "Instance" + name
                && MethodSig(_md.GetMethodDefinition(mh).Signature).ParameterTypes.Select(TypeSigOps.StripMods).SequenceEqual(want)))
            name = "Instance" + name;
        foreach (var mh in _md.GetTypeDefinition(shimDef).GetMethods())
        {
            var md = _md.GetMethodDefinition(mh);
            if (_md.GetString(md.Name) != name || md.GetGenericParameters().Count != margs.Length)
                continue;
            var ms = MethodSig(md.Signature);
            if (ms.Header.IsInstance || ms.ParameterTypes.Length != want.Count || !TypeSigOps.StripMods(ms.ReturnType).Equals(ret))
                continue;
            if (!ms.ParameterTypes.Select(TypeSigOps.StripMods).SequenceEqual(want))
                continue;
            return margs.Length == 0 ? new MOwn(shim.MethodOf[mh]) : new MOwn(GetClosedMethod(shim, mh, margs));
        }
        return null;
    }

    private TS ParentType(EntityHandle parent, Ctx ctx)
    {
        if (parent.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
            return Subst(TypeOfHandle(parent), ctx);
        throw new NotSupportedException($"generic: member reference with a {parent.Kind} parent (vararg / module members are not supported)");
    }

    private FTarget ResolveField(int token, Ctx ctx)
    {
        var h = MetadataTokens.EntityHandle(token);
        if (h.Kind == HandleKind.FieldDefinition)
        {
            var fdh = (FieldDefinitionHandle)h;
            var dt = _md.GetFieldDefinition(fdh).GetDeclaringType();
            if (!_originals.TryGetValue(dt, out var ot))
                throw new NotSupportedException($"generic: field of generic type {DefFullName(dt)} referenced through its definition");
            return new FOwn(ot.FieldOf[fdh]);
        }
        if (h.Kind != HandleKind.MemberReference)
            throw new NotSupportedException($"generic: field token of kind {h.Kind}");
        var mrh = (MemberReferenceHandle)h;
        var mr = _md.GetMemberReference(mrh);
        var pt = ParentType(mr.Parent, ctx);
        var own = OwnTypeOf(pt);
        string name = _md.GetString(mr.Name);
        if (own == null)
        {
            // a corlib type's static field: CorlibX's of the same name
            if (_staticShims.TryGetValue(CorlibNameOf(pt), out var shims))
                foreach (var sh in shims)
                    foreach (var f in (_originals.TryGetValue(sh, out var st) ? st.Fields : new List<OField>()))
                        if (_md.GetString(_md.GetFieldDefinition(f.Def).Name) == name)
                            return new FOwn(f);
            return new FExt(pt, mrh);
        }
        foreach (var f in own.Fields)
        {
            if (_md.GetString(_md.GetFieldDefinition(f.Def).Name) == name)
                return new FOwn(f);
        }
        throw new NotSupportedException($"generic: {own.Name} has no field {name}");
    }

    /// <summary>The method of own type `owner` that a MemberRef names: same
    /// name, generic arity, instance-ness and (modifier-free) signature - both
    /// sides are written in the definition's own !n terms.</summary>
    private MethodDefinitionHandle FindMethod(OType owner, MemberReference mr, int genericArity)
    {
        string name = _md.GetString(mr.Name);
        var rs = MethodSig(mr.Signature);
        foreach (var mh in _md.GetTypeDefinition(owner.Def).GetMethods())
        {
            var md = _md.GetMethodDefinition(mh);
            if (_md.GetString(md.Name) != name || md.GetGenericParameters().Count != genericArity)
                continue;
            var ms = MethodSig(md.Signature);
            if (ms.Header.IsInstance != rs.Header.IsInstance || ms.ParameterTypes.Length != rs.ParameterTypes.Length)
                continue;
            if (!TypeSigOps.StripMods(ms.ReturnType).Equals(TypeSigOps.StripMods(rs.ReturnType)))
                continue;
            bool same = true;
            for (int i = 0; i < ms.ParameterTypes.Length && same; i++)
                same = TypeSigOps.StripMods(ms.ParameterTypes[i]).Equals(TypeSigOps.StripMods(rs.ParameterTypes[i]));
            if (same)
                return mh;
        }
        string what = _shimDefs.Contains(owner.Def) ? $"M12.CoreLib does not implement {name} of {owner.Name}" : $"{owner.Name} has no member {name} matching the reference";
        throw new NotSupportedException("generic: " + what);
    }

    private OType Holder()
    {
        if (_holder != null)
            return _holder;
        if (_emitting)
            throw new InvalidOperationException("generic: holder type created while emitting");
        _holder = new OType
        {
            Key = "holder",
            Name = "<M12Generic>",
            Namespace = "",
            Attributes = TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.NotPublic | TypeAttributes.BeforeFieldInit,
            Base = new TPrim(0x1C),
        };
        _types.Add(_holder);
        return _holder;
    }

    /// <summary>`new T()` (Activator.CreateInstance&lt;T&gt;) for one T.</summary>
    private OMethod CreateInstanceFor(TS t)
    {
        if (_createInstance.TryGetValue(t.Key, out var known))
            return known;
        if (_emitting)
            throw new InvalidOperationException("generic: CreateInstance discovered while emitting");
        var holder = Holder();
        var m = new OMethod { Owner = holder, Name = "CreateInstance[" + Display(t) + "]", Synthetic = Synth.CreateInstance, SynthType = t };
        holder.Methods.Add(m);
        _createInstance[t.Key] = m;
        _work.Enqueue(m);
        return m;
    }

    private void ScanSynthetic(OMethod m)
    {
        var t = m.SynthType!;
        if (m.Synthetic == Synth.Attributes)
        {
            ScanAttributes(m);
            return;
        }
        Require(t);
        if (m.Synthetic != Synth.CreateInstance)
        {
            StructFieldCalls(m);
            return;
        }
        if (!IsValueType(t) && DefaultCtorOf(t) == null && NoConstructor() == null)
            throw new NotSupportedException($"generic: new {Display(t)}() - no parameterless constructor M12 can call");
    }

    private OMethod? DefaultCtorOf(TS t)
    {
        var o = t is TNamed or TGen ? OwnTypeOf(t) : null;
        if (o == null)
            return null;
        foreach (var m in o.Methods)
        {
            if (m.Synthetic != Synth.None || m.MethodArgs.Length > 0 || m.Name != ".ctor")
                continue;
            var md = _md.GetMethodDefinition(m.Def);
            if (MethodSig(md.Signature).ParameterTypes.Length == 0 && md.Signature.IsNil == false)
                return m;
        }
        return null;
    }

    // ================================================================== IL

    private static readonly OpCode[] OneByte = new OpCode[0x100];
    private static readonly OpCode[] TwoByte = new OpCode[0x100];

    static GenericInstantiator()
    {
        foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (f.GetValue(null) is not OpCode op)
                continue;
            ushort v = (ushort)op.Value;
            if (op.Size == 1)
                OneByte[v] = op;
            else
                TwoByte[v & 0xFF] = op;
        }
    }

    /// <summary>
    /// Walks one body; resolves every token in the method's context (creating
    /// instantiations while scanning) and, when `outIl` is given, writes the
    /// output token in place - plus the two same-size opcode retargets
    /// (box / unbox.any of a Nullable -> call M12Box / M12Unbox).
    /// </summary>
    private void WalkIL(byte[] il, Ctx ctx, byte[]? outIl, OMethod owner)
    {
        int pos = 0;
        int constrainedAt = -1;             // the prefix right before this instruction
        while (pos < il.Length)
        {
            int opStart = pos;
            OpCode op;
            byte b = il[pos++];
            if (b == 0xFE)
            {
                if (pos >= il.Length)
                    throw new NotSupportedException("generic: truncated IL");
                op = TwoByte[il[pos++]];
            }
            else
                op = OneByte[b];
            if (op.Size == 0)
                throw new NotSupportedException($"generic: unknown IL opcode 0x{b:X2} at IL_{opStart:X4} in {owner.Owner.Name}::{owner.Name}");
            switch (op.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    pos += 1;
                    break;
                case OperandType.InlineVar:
                    pos += 2;
                    break;
                case OperandType.InlineBrTarget:
                case OperandType.InlineI:
                case OperandType.ShortInlineR:
                    pos += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    pos += 8;
                    break;
                case OperandType.InlineSwitch:
                    pos += 4 + 4 * BitConverter.ToInt32(il, pos);
                    break;
                case OperandType.InlineMethod:
                case OperandType.InlineField:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                case OperandType.InlineString:
                case OperandType.InlineSig:
                    {
                        int tok = BitConverter.ToInt32(il, pos);
                        int newTok = MapToken(op, tok, ctx, out byte newOpcode, owner, opStart);
                        if (constrainedAt >= 0 && constrainedAt == opStart - 6 && op.Value == OpCodes.Call.Value
                            && ResolveMethod(tok, ctx) is MOwn cm
                            && StaticVirtual(cm.M, Subst(TypeOfHandle(MetadataTokens.EntityHandle(BitConverter.ToInt32(il, constrainedAt + 2))), ctx)) is { } bound)
                        {
                            newTok = _emitting ? MetadataTokens.GetToken(bound.Out) : tok;
                            outIl?.AsSpan(constrainedAt, 6).Clear();        // nops
                        }
                        constrainedAt = op.Value == OpCodes.Constrained.Value ? opStart : -1;
                        if (outIl != null)
                        {
                            if (newTok == NopPadded)
                            {
                                // a one-byte opcode + nops: same size, so no offset moves
                                outIl[opStart] = newOpcode;
                                for (int k = opStart + 1; k < pos + 4; k++)
                                    outIl[k] = 0x00;
                            }
                            else
                            {
                                BitConverter.TryWriteBytes(outIl.AsSpan(pos), newTok);
                                if (newOpcode != 0)
                                    outIl[opStart] = newOpcode;
                            }
                        }
                        pos += 4;
                        break;
                    }
                default:
                    throw new NotSupportedException($"generic: IL operand type {op.OperandType}");
            }
        }
    }

    // MapToken's result for "replace the whole instruction by newOpcode + nops"
    private const int NopPadded = int.MinValue;

    /// <summary>ldelem.X / stelem.X for an element type that is not a struct
    /// (0 = a struct: keep ldelem / stelem &lt;token&gt;).</summary>
    private byte TypedElemOpcode(TS t, bool load)
    {
        byte code;
        if (t is TPrim p)
            code = p.Code;
        else if (t is TNamed { Handle.Kind: HandleKind.TypeDefinition } n && n.IsValue)
        {
            code = EnumUnderlying((TypeDefinitionHandle)n.Handle);
            if (code == 0)
                return 0;   // a struct
        }
        else if (t is TPtr or TFn)
            code = 0x18;
        else if (IsValueType(t))
            return 0;       // a struct (own generic struct, Nullable, Span)
        else
            code = 0x1C;    // a reference
        if (load)
        {
            return code switch
            {
                0x02 or 0x05 => (byte)OpCodes.Ldelem_U1.Value,
                0x04 => (byte)OpCodes.Ldelem_I1.Value,
                0x03 or 0x07 => (byte)OpCodes.Ldelem_U2.Value,
                0x06 => (byte)OpCodes.Ldelem_I2.Value,
                0x08 => (byte)OpCodes.Ldelem_I4.Value,
                0x09 => (byte)OpCodes.Ldelem_U4.Value,
                0x0A or 0x0B => (byte)OpCodes.Ldelem_I8.Value,
                0x0C => (byte)OpCodes.Ldelem_R4.Value,
                0x0D => (byte)OpCodes.Ldelem_R8.Value,
                0x18 or 0x19 => (byte)OpCodes.Ldelem_I.Value,
                0x0E or 0x1C => (byte)OpCodes.Ldelem_Ref.Value,
                _ => throw new NotSupportedException($"generic: ldelem of element type 0x{code:X2}"),
            };
        }
        return code switch
        {
            0x02 or 0x04 or 0x05 => (byte)OpCodes.Stelem_I1.Value,
            0x03 or 0x06 or 0x07 => (byte)OpCodes.Stelem_I2.Value,
            0x08 or 0x09 => (byte)OpCodes.Stelem_I4.Value,
            0x0A or 0x0B => (byte)OpCodes.Stelem_I8.Value,
            0x0C => (byte)OpCodes.Stelem_R4.Value,
            0x0D => (byte)OpCodes.Stelem_R8.Value,
            0x18 or 0x19 => (byte)OpCodes.Stelem_I.Value,
            0x0E or 0x1C => (byte)OpCodes.Stelem_Ref.Value,
            _ => throw new NotSupportedException($"generic: stelem of element type 0x{code:X2}"),
        };
    }

    // An enum's underlying primitive (the type of its value__ field), 0 if not an enum.
    private byte EnumUnderlying(TypeDefinitionHandle h)
    {
        var td = _md.GetTypeDefinition(h);
        if (td.BaseType.Kind != HandleKind.TypeReference || RefFullName((TypeReferenceHandle)td.BaseType) != "System.Enum")
            return 0;
        foreach (var fh in td.GetFields())
        {
            var fd = _md.GetFieldDefinition(fh);
            if ((fd.Attributes & FieldAttributes.Static) == 0 && FieldSig(fd.Signature) is TPrim ep)
                return ep.Code;
        }
        return 0;
    }

    private int MapToken(OpCode op, int tok, Ctx ctx, out byte newOpcode, OMethod owner, int offset)
    {
        newOpcode = 0;
        try
        {
            switch (op.OperandType)
            {
                case OperandType.InlineString:
                    return _emitting ? MetadataTokens.GetToken(_mb!.GetOrAddUserString(_md.GetUserString((UserStringHandle)MetadataTokens.Handle(tok)))) : tok;
                case OperandType.InlineMethod:
                    {
                        var target = ResolveMethod(tok, ctx);
                        // a corlib instance member bound to a CorlibX static
                        // method: callvirt -> call (same size; the method
                        // checks `this` for null itself)
                        if (target is MOwn so && so.M.Owner.Def.IsNil == false && (_staticShimDefs.Contains(so.M.Owner.Def) || so.M.Owner.Def == _mdArrayDef)
                            && (op.Value == OpCodes.Callvirt.Value || op.Value == OpCodes.Newobj.Value))    // newobj String(...): CorlibString.Ctor
                            newOpcode = (byte)OpCodes.Call.Value;
                        return MethodToken(target);
                    }
                case OperandType.InlineField:
                    {
                        var ft = ResolveField(tok, ctx);
                        // string.Empty: the literal "" (the same object, as in .NET)
                        if (op.Value == OpCodes.Ldsfld.Value && ft is FExt { Parent: TPrim { Code: 0x0E } } fe
                            && _md.GetString(_md.GetMemberReference(fe.Ref).Name) == "Empty")
                        {
                            newOpcode = (byte)OpCodes.Ldstr.Value;
                            return _emitting ? MetadataTokens.GetToken(_mb!.GetOrAddUserString("")) : tok;
                        }
                        return FieldToken(ft);
                    }
                case OperandType.InlineSig:
                    {
                        var sh = (StandaloneSignatureHandle)MetadataTokens.EntityHandle(tok);
                        var sig = TypeSigOps.SubstSig(MethodSig(_md.GetStandaloneSignature(sh).Signature), ctx.TypeArgs, ctx.MethodArgs);
                        Require(sig.ReturnType);
                        foreach (var p in sig.ParameterTypes)
                            Require(p);
                        if (!_emitting)
                            return tok;
                        var b = new BlobBuilder();
                        EncMethodSig(b, sig, stripGeneric: false);
                        return MetadataTokens.GetToken(_mb!.AddStandaloneSignature(_mb.GetOrAddBlob(b)));
                    }
                case OperandType.InlineType:
                    {
                        var t = Subst(TypeOfHandle(MetadataTokens.EntityHandle(tok)), ctx);
                        Require(t);
                        short v = op.Value;
                        if (v == OpCodes.Newarr.Value && !_emitting)
                            _arrayElements.TryAdd(t.Key, t);
                        if (IsShim(t, "System.Nullable`1"))
                        {
                            if (v == OpCodes.Box.Value || v == OpCodes.Unbox_Any.Value)
                            {
                                var nt = OwnTypeOf(t)!;
                                string helper = v == OpCodes.Box.Value ? "M12Box" : "M12Unbox";
                                var hm = nt.Methods.FirstOrDefault(x => x.Name == helper)
                                    ?? throw new NotSupportedException($"generic: M12.CoreLib.Nullable`1 has no {helper}");
                                newOpcode = (byte)OpCodes.Call.Value;
                                return _emitting ? MetadataTokens.GetToken(hm.Out) : tok;
                            }
                            // isinst / castclass Nullable<X> (`o as int?`, `o is int?`):
                            // a boxed Nullable is a boxed X (or null), so the test is
                            // isinst / castclass X (ECMA III.4.6, III.4.3;
                            // C# roadmap 2.5) - the same token size, no offset moves
                            if (v == OpCodes.Isinst.Value || v == OpCodes.Castclass.Value)
                            {
                                var under = ((TGen)t).Args[0];
                                return _emitting ? MetadataTokens.GetToken(TypeToken(under)) : tok;
                            }
                            if (v == OpCodes.Unbox.Value)
                                throw new NotSupportedException($"generic: {op.Name} of a Nullable<T> is not supported");
                        }
                        if (v == OpCodes.Ldelem.Value || v == OpCodes.Stelem.Value)
                        {
                            // ldelem / stelem <T> with T known: the typed form the
                            // compiler implements (ldelem.i4, stelem.ref, ...);
                            // a struct element keeps the token form.
                            byte typed = TypedElemOpcode(t, v == OpCodes.Ldelem.Value);
                            if (typed != 0)
                            {
                                newOpcode = typed;
                                return NopPadded;
                            }
                        }
                        return _emitting ? MetadataTokens.GetToken(TypeToken(t)) : tok;
                    }
                case OperandType.InlineTok:
                    {
                        var h = MetadataTokens.EntityHandle(tok);
                        switch (h.Kind)
                        {
                            case HandleKind.TypeDefinition:
                            case HandleKind.TypeReference:
                            case HandleKind.TypeSpecification:
                                {
                                    if (OpenDefinition(h) is { } open)
                                        return _emitting ? MetadataTokens.GetToken(open.Out) : tok;
                                    var t = Subst(TypeOfHandle(h), ctx);
                                    Require(t);
                                    return _emitting ? MetadataTokens.GetToken(TypeToken(t)) : tok;
                                }
                            case HandleKind.FieldDefinition:
                                return FieldToken(ResolveField(tok, ctx));
                            case HandleKind.MemberReference when _md.GetMemberReference((MemberReferenceHandle)h).GetKind() == MemberReferenceKind.Field:
                                return FieldToken(ResolveField(tok, ctx));
                            default:
                                return MethodToken(ResolveMethod(tok, ctx));
                        }
                    }
                default:
                    throw new NotSupportedException($"generic: token operand {op.OperandType}");
            }
        }
        catch (NotSupportedException ex) when (!ex.Message.Contains(" at IL_"))
        {
            // members M12.CoreLib does not have: all of them in one message
            if (!_emitting && ex.Message.Contains("does not implement"))
            {
                _missing.Add($"{ex.Message} at IL_{offset:X4} in {owner.Owner.Name}::{owner.Name}");
                return tok;
            }
            throw new NotSupportedException($"{ex.Message} ({OperandName(tok)}) at IL_{offset:X4} in {owner.Owner.Name}::{owner.Name}", ex);
        }
    }

    /// <summary>A generic corlib method no class of M12.CoreLib has, whose
    /// signature uses a type it does have (ReadOnlySpan&lt;!!0&gt;): it cannot be
    /// named in the output - reported with the other missing members.</summary>
    private void NamesOwnGeneric(MExt m)
    {
        try
        {
            EncMethodSig(new BlobBuilder(), MethodSig(_md.GetMemberReference(m.Ref).Signature), stripGeneric: false);
        }
        catch (NotSupportedException)
        {
            throw new NotSupportedException($"generic: M12.CoreLib does not implement {OperandName(MetadataTokens.GetToken(m.Ref))}");
        }
    }

    /// <summary>The member an instruction names, for a message: "Reverse of MemoryExtensions".</summary>
    private string OperandName(int tok)
    {
        var h = (tok >> 24) is 0x0A or 0x2B ? MetadataTokens.EntityHandle(tok) : default;
        if (h.Kind == HandleKind.MethodSpecification && !h.IsNil)
            h = _md.GetMethodSpecification((MethodSpecificationHandle)h).Method;
        if (h.IsNil || h.Kind != HandleKind.MemberReference)
            return $"token {tok:X8}";
        var mr = _md.GetMemberReference((MemberReferenceHandle)h);
        string of = mr.Parent.Kind == HandleKind.TypeReference ? _md.GetString(_md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name) : mr.Parent.Kind.ToString();
        return $"{_md.GetString(mr.Name)} of {of}";
    }
}
