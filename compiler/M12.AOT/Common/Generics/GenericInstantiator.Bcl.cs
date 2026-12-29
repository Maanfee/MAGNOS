using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace M12.AOT.Generics;

// What the base class library (lib/M12.CoreLib/Bcl, C# roadmap 4.1)
// needs from the instantiator:
//
//  - M12.CoreLib.ByType: a generic method M<T> of that class is a choice
//    the compiler makes per type argument, once and for all: M_Nullable<U> when
//    T is U?, M<underlying> when T is an enum, M_Generic<T> when T implements
//    IEquatable<T> (IComparable<T> for Compare),
//    M_String for a string, else M<T> itself. M12.CoreLib.Equality.Same<T>
//    (List<T>, tuples: also the kernel's) is ByType.Equal<T> where the class exists. EqualityComparer<T>.Default and
//    Comparer<T>.Default compare that way without a box and without a run-time
//    type test (.NET builds a comparer class per T by reflection).
//
//  - M12.CoreLib.Bcl.SzArray<X>: what an array does as an IEnumerable<X>,
//    ICollection<X>, IList<X>, IReadOnlyList<X>: one instantiation for every X
//    whose interface a call names and that some array of the unit converts to
//    (InterfaceImplementations binds the calls; CoreCLR's SZArrayHelper).
internal sealed partial class GenericInstantiator
{
    private static readonly HashSet<string> ArrayInterfaces = new()
    {
        "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.ICollection`1", "System.Collections.Generic.IList`1",
        "System.Collections.Generic.IReadOnlyCollection`1", "System.Collections.Generic.IReadOnlyList`1",
    };

    private readonly SortedDictionary<string, TS> _arrayInterfaceArgs = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, TS> _arrayElements = new(StringComparer.Ordinal);
    private readonly HashSet<string> _arrayHelpersDone = new();
    private TypeDefinitionHandle _byTypeDef, _equalityDef;

    private TypeDefinitionHandle _mdArrayDef;

    /// <summary>A method of the array type T[,] itself (its constructor, Get,
    /// Set, Address): M12.CoreLib.Bcl.MdArray's of that name and rank.</summary>
    private MOwn ArrayMethod(TArr t, MemberReference mr)
    {
        if (_mdArrayDef.IsNil || !_originals.TryGetValue(_mdArrayDef, out var ot))
            throw new NotSupportedException("a multi-dimensional array (only programs have them: M12.CoreLib.Bcl.MdArray)");
        string name = _md.GetString(mr.Name);
        int n = MethodSig(mr.Signature).ParameterTypes.Length - (name == "Set" ? 1 : 0);
        if (n != t.Shape.Rank)
            throw new NotSupportedException("a multi-dimensional array with lower bounds");
        name = (name == ".ctor" ? "New" : name) + n;
        foreach (var mh in _md.GetTypeDefinition(_mdArrayDef).GetMethods())
            if (_md.GetString(_md.GetMethodDefinition(mh).Name) == name)
                return new MOwn(GetClosedMethod(ot, mh, new[] { t.Elem }));
        throw new NotSupportedException($"an array of rank {t.Shape.Rank} (2 to 4 are supported)");
    }

    /// <summary>SzArray`1 of every element type an array of the unit is used
    /// as; true when it made a new one.</summary>
    private bool ArrayHelpers()
    {
        TypeDefinitionHandle def = default;
        foreach (var th in _md.TypeDefinitions)
        {
            var td = _md.GetTypeDefinition(th);
            if (_md.GetString(td.Name) == "SzArray`1" && _md.GetString(td.Namespace) == "M12.CoreLib.Bcl")
                def = th;
        }
        if (def.IsNil)
            return false;
        bool any = false;
        foreach (var (key, x) in _arrayInterfaceArgs.ToList())
        {
            if (_arrayHelpersDone.Contains(key))
                continue;
            bool used = IsValueType(x)
                ? _arrayElements.Values.Any(e => IsValueType(e) && (e.Key == key || (ReducedCode(e) != 0 && ReducedCode(e) == ReducedCode(x))))
                : _arrayElements.Values.Any(e => !IsValueType(e));
            if (!used)
                continue;
            _arrayHelpersDone.Add(key);
            GetClosed(def, new[] { x });
            any = true;
        }
        return any;
    }

    // ECMA I.8.7.1 "reduced type": int[] and uint[] (and an enum's array) are
    // compatible; 0 = not a primitive
    private byte ReducedCode(TS t)
    {
        byte c = t is TPrim p ? p.Code : t is TNamed { Handle.Kind: HandleKind.TypeDefinition } n && n.IsValue ? EnumUnderlying((TypeDefinitionHandle)n.Handle) : (byte)0;
        return c switch { 0x05 => 0x04, 0x07 => 0x06, 0x09 => 0x08, 0x0B => 0x0A, 0x19 => 0x18, _ => c };
    }

    /// <summary>T implements the corlib interface `iface` - of itself when the
    /// interface is generic (IEquatable`1 of T).</summary>
    private bool ImplementsSelf(TS t, string iface)
    {
        bool generic = iface.EndsWith("`1", StringComparison.Ordinal);
        if (t is TPrim p)
            return p.Code is >= 0x02 and <= 0x0E or 0x18 or 0x19;
        if (t is not (TNamed or TGen))
            return false;
        bool Is(TS i) => generic
            ? i is TGen { Def.Kind: HandleKind.TypeReference, Args.Length: 1 } g && RefFullName((TypeReferenceHandle)g.Def) == iface && g.Args[0].Equals(t)
            : i is TNamed { Handle.Kind: HandleKind.TypeReference } n && RefFullName((TypeReferenceHandle)n.Handle) == iface;
        bool Reaches(TS i) => Is(i) || (OwnOrNull(i) is { } oi && oi.Interfaces.Any(Reaches));
        for (var o = OwnOrNull(t); o != null; o = o.Base != null ? OwnOrNull(o.Base) : null)
            if (o.Interfaces.Any(Reaches))
                return true;
        return false;
    }

    private OType? OwnOrNull(TS t) =>
        t is TNamed { Handle.Kind: HandleKind.TypeDefinition } or TGen { Def.Kind: HandleKind.TypeDefinition } ? OwnTypeOf(t) : null;

    private MethodDefinitionHandle ByTypeMethod(string name) =>
        _md.GetTypeDefinition(_byTypeDef).GetMethods().First(mh => _md.GetString(_md.GetMethodDefinition(mh).Name) == name);

    // ---- ValueType.Equals / GetHashCode (roadmap 4.1.1)
    // .NET compares a struct without its own Equals field by field, each with
    // its Equals. The unit's structs get that as real overrides:
    //   bool Equals(object o) => o is S s && ByType.Equal(f0, s.f0) && ...
    //   int GetHashCode()     => ByType.Hash(f0) * 31 + ByType.Hash(f1) ...
    // (the hash value itself is .NET's own business; equal structs hash equally).
    // Not for a struct with a pointer, a fixed buffer or an explicit layout:
    // it keeps the comparison of its bytes.

    private void AddStructEquality(OType t)
    {
        if (_byTypeDef.IsNil || !t.IsValue || t.Def.IsNil || EnumUnderlying(t.Def) != 0)
            return;
        var td = _md.GetTypeDefinition(t.Def);
        string ns = _md.GetString(td.Namespace);
        if ((td.Attributes & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout || td.IsNested && _md.GetString(td.Name).StartsWith("<", StringComparison.Ordinal)
            || ns.StartsWith("M12.CoreLib", StringComparison.Ordinal) && !ns.StartsWith("M12.CoreLib.Bcl", StringComparison.Ordinal))
            return;
        bool hasEquals = false, hasHash = false;
        foreach (var mh in td.GetMethods())
        {
            var md = _md.GetMethodDefinition(mh);
            if ((md.Attributes & MethodAttributes.Virtual) == 0)
                continue;
            string name = _md.GetString(md.Name);
            hasEquals |= name == "Equals" && MethodSig(md.Signature).ParameterTypes is [TPrim { Code: 0x1C }];
            hasHash |= name == "GetHashCode" && MethodSig(md.Signature).ParameterTypes.Length == 0;
        }
        var fields = InstanceFields(t);
        if (fields.Any(f => TypeSigOps.StripMods(FieldTypeOf(f)) is TPtr or TFn or TRef or TArr or TPrim { Code: 0x16 }
            || FieldTypeOf(f) is TGen { IsValue: true } g && (IsShim(g, "System.Span`1") || IsShim(g, "System.ReadOnlySpan`1"))
            || _md.GetFieldDefinition(f.Def).GetCustomAttributes().Any(IsFixedBuffer)))
            return;
        foreach (var (kind, name, has) in new[] { (Synth.StructEquals, "Equals", hasEquals), (Synth.StructHash, "GetHashCode", hasHash) })
        {
            if (has)
                continue;
            var m = new OMethod { Owner = t, Name = name, Synthetic = kind, SynthType = CurType(t) };
            t.Methods.Add(m);
            _work.Enqueue(m);
        }
    }

    private bool IsFixedBuffer(CustomAttributeHandle h)
    {
        var a = _md.GetCustomAttribute(h);
        return a.Constructor.Kind == HandleKind.MemberReference && _md.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent is { Kind: HandleKind.TypeReference } p
            && _md.GetString(_md.GetTypeReference((TypeReferenceHandle)p).Name) == "FixedBufferAttribute";
    }

    private List<OField> InstanceFields(OType t) =>
        t.Fields.Where(f => (_md.GetFieldDefinition(f.Def).Attributes & FieldAttributes.Static) == 0).ToList();

    private TS FieldTypeOf(OField f) => Subst(FieldSig(_md.GetFieldDefinition(f.Def).Signature), CtxOf(f.Owner));

    // ByType.Equal / Hash of each field's type
    private List<(OField Field, OMethod Call)> StructFieldCalls(OMethod m)
    {
        var l = new List<(OField, OMethod)>();
        var by = _originals[_byTypeDef];
        foreach (var f in InstanceFields(m.Owner))
        {
            var (def, args) = SelectByType(ByTypeMethod(m.Synthetic == Synth.StructEquals ? "Equal" : "Hash"), new[] { TypeSigOps.StripMods(FieldTypeOf(f)) });
            l.Add((f, args.Length == 0 ? by.MethodOf[def] : GetClosedMethod(by, def, args)));
        }
        return l;
    }

    /// <summary>ByType.NoConstructor: what Activator.CreateInstance&lt;T&gt;() of a
    /// class without a parameterless constructor calls - it throws .NET's
    /// MissingMethodException when (and only if) the program runs it.</summary>
    private OMethod? NoConstructor() => _byTypeDef.IsNil ? null : _originals[_byTypeDef].MethodOf[ByTypeMethod("NoConstructor")];

    private int EmitStructEquality(OMethod m, MethodBodyStreamEncoder bodies)
    {
        var self = TypeToken(m.SynthType!);
        var ie = new InstructionEncoder(new BlobBuilder(), new ControlFlowBuilder());
        StandaloneSignatureHandle locals = default;
        var calls = StructFieldCalls(m);
        if (m.Synthetic == Synth.StructEquals)
        {
            var ls = new BlobBuilder();
            ls.WriteByte(0x07);
            ls.WriteCompressedInteger(1);
            EncType(ls, m.SynthType!);
            locals = _mb!.AddStandaloneSignature(_mb.GetOrAddBlob(ls));
            var no = ie.DefineLabel();
            ie.LoadArgument(1);
            ie.OpCode(ILOpCode.Isinst);
            ie.Token(self);
            ie.Branch(ILOpCode.Brfalse, no);
            ie.LoadArgument(1);
            ie.OpCode(ILOpCode.Unbox_any);
            ie.Token(self);
            ie.StoreLocal(0);
            foreach (var (f, call) in calls)
            {
                ie.LoadArgument(0);
                ie.OpCode(ILOpCode.Ldfld);
                ie.Token(f.Out);
                ie.LoadLocal(0);
                ie.OpCode(ILOpCode.Ldfld);
                ie.Token(f.Out);
                ie.Call(call.Out);
                ie.Branch(ILOpCode.Brfalse, no);
            }
            ie.LoadConstantI4(1);
            ie.OpCode(ILOpCode.Ret);
            ie.MarkLabel(no);
            ie.LoadConstantI4(0);
        }
        else
        {
            ie.LoadConstantI4(17);
            foreach (var (f, call) in calls)
            {
                ie.LoadConstantI4(31);
                ie.OpCode(ILOpCode.Mul);
                ie.LoadArgument(0);
                ie.OpCode(ILOpCode.Ldfld);
                ie.Token(f.Out);
                ie.Call(call.Out);
                ie.OpCode(ILOpCode.Add);
            }
        }
        ie.OpCode(ILOpCode.Ret);
        return bodies.AddMethodBody(ie, maxStack: 4, localVariablesSignature: locals);
    }

    private (MethodDefinitionHandle, TS[]) SelectByType(MethodDefinitionHandle def, TS[] margs)
    {
        string name = _md.GetString(_md.GetMethodDefinition(def).Name);
        if (margs.Length != 1 || name.Contains('_'))
            return (def, margs);
        MethodDefinitionHandle? Form(string suffix)
        {
            foreach (var mh in _md.GetTypeDefinition(_byTypeDef).GetMethods())
                if (_md.GetString(_md.GetMethodDefinition(mh).Name) == name + suffix)
                    return mh;
            return null;
        }
        var t = margs[0];
        if (IsShim(t, "System.Nullable`1") && Form("_Nullable") is { } nullable)
            return (nullable, new[] { ((TGen)t).Args[0] });
        if (t is TNamed { Handle.Kind: HandleKind.TypeDefinition } en && en.IsValue && EnumUnderlying((TypeDefinitionHandle)en.Handle) is var code and not 0)
            return SelectByType(def, new TS[] { new TPrim(code) });
        if (t is TPrim { Code: 0x0E } && Form("_String") is { } text)
            return (text, TypeSigOps.None);
        if (Form("_Generic") is { } generic && ImplementsSelf(t, name == "Compare" ? "System.IComparable`1" : "System.IEquatable`1"))
            return (generic, margs);
        return (def, margs);
    }
}
