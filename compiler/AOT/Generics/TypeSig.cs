using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;

namespace M12.AOT.Generics;

/// <summary>
/// A type as the instantiator sees it (GenericInstantiator.cs): decoded from
/// a signature blob by SRM's SignatureDecoder, substituted (!n / !!n ->
/// concrete arguments) and encoded back. Equality is structural through
/// <see cref="Key"/>, which also keys every instantiation table - two
/// spellings of the same closed type are one instantiation.
/// Handles inside are always the INPUT module's handles; mapping to the
/// output module happens only when a type is encoded.
/// </summary>
internal abstract class TS : IEquatable<TS>
{
    private string? _key;

    public string Key => _key ??= BuildKey();

    protected abstract string BuildKey();

    public bool Equals(TS? other) => other is not null && other.Key == Key;

    public override bool Equals(object? obj) => obj is TS t && Equals(t);

    public override int GetHashCode() => Key.GetHashCode();

    public override string ToString() => Key;

    /// <summary>True if no !n / !!n occurs anywhere inside.</summary>
    public abstract bool IsClosed { get; }

    protected static string Tok(EntityHandle h) => MetadataTokens.GetToken(h).ToString("X8");
}

/// <summary>An ECMA element-type primitive: void, bool ... string, object, IntPtr.</summary>
internal sealed class TPrim : TS
{
    public readonly byte Code;

    public TPrim(byte code)
    {
        Code = code;
    }

    public override bool IsClosed => true;

    protected override string BuildKey() => "p" + Code.ToString("X2");

    public bool IsReference => Code == 0x0E || Code == 0x1C;
}

/// <summary>A non-generic TypeDef / TypeRef.</summary>
internal sealed class TNamed : TS
{
    public readonly EntityHandle Handle;
    public readonly bool IsValue;

    public TNamed(EntityHandle handle, bool isValue)
    {
        Handle = handle;
        IsValue = isValue;
    }

    public override bool IsClosed => true;

    protected override string BuildKey() => "n" + Tok(Handle);
}

/// <summary>GENERICINST: a generic TypeDef / TypeRef with its arguments.</summary>
internal sealed class TGen : TS
{
    public readonly EntityHandle Def;
    public readonly bool IsValue;
    public readonly TS[] Args;

    public TGen(EntityHandle def, bool isValue, TS[] args)
    {
        Def = def;
        IsValue = isValue;
        Args = args;
    }

    public override bool IsClosed => Args.All(a => a.IsClosed);

    protected override string BuildKey()
    {
        var sb = new StringBuilder("g").Append(Tok(Def)).Append('<');
        for (int i = 0; i < Args.Length; i++)
        {
            if (i > 0)
                sb.Append(',');
            sb.Append(Args[i].Key);
        }
        return sb.Append('>').ToString();
    }
}

internal sealed class TSz : TS
{
    public readonly TS Elem;

    public TSz(TS elem)
    {
        Elem = elem;
    }

    public override bool IsClosed => Elem.IsClosed;

    protected override string BuildKey() => "sz(" + Elem.Key + ")";
}

internal sealed class TArr : TS
{
    public readonly TS Elem;
    public readonly ArrayShape Shape;

    public TArr(TS elem, ArrayShape shape)
    {
        Elem = elem;
        Shape = shape;
    }

    public override bool IsClosed => Elem.IsClosed;

    protected override string BuildKey() =>
        "md" + Shape.Rank + "[" + string.Join(",", Shape.Sizes) + "|" + string.Join(",", Shape.LowerBounds) + "](" + Elem.Key + ")";
}

internal sealed class TPtr : TS
{
    public readonly TS Elem;

    public TPtr(TS elem)
    {
        Elem = elem;
    }

    public override bool IsClosed => Elem.IsClosed;

    protected override string BuildKey() => "ptr(" + Elem.Key + ")";
}

internal sealed class TRef : TS
{
    public readonly TS Elem;

    public TRef(TS elem)
    {
        Elem = elem;
    }

    public override bool IsClosed => Elem.IsClosed;

    protected override string BuildKey() => "ref(" + Elem.Key + ")";
}

internal sealed class TPinned : TS
{
    public readonly TS Elem;

    public TPinned(TS elem)
    {
        Elem = elem;
    }

    public override bool IsClosed => Elem.IsClosed;

    protected override string BuildKey() => "pin(" + Elem.Key + ")";
}

/// <summary>!n - a type parameter of the declaring generic type.</summary>
internal sealed class TVar : TS
{
    public readonly int Index;

    public TVar(int index)
    {
        Index = index;
    }

    public override bool IsClosed => false;

    protected override string BuildKey() => "!" + Index;
}

/// <summary>!!n - a type parameter of the generic method.</summary>
internal sealed class TMVar : TS
{
    public readonly int Index;

    public TMVar(int index)
    {
        Index = index;
    }

    public override bool IsClosed => false;

    protected override string BuildKey() => "!!" + Index;
}

/// <summary>modreq / modopt: kept when encoding, ignored when matching members.</summary>
internal sealed class TMod : TS
{
    public readonly bool Required;
    public readonly TS Modifier;
    public readonly TS Inner;

    public TMod(bool required, TS modifier, TS inner)
    {
        Required = required;
        Modifier = modifier;
        Inner = inner;
    }

    public override bool IsClosed => Inner.IsClosed && Modifier.IsClosed;

    protected override string BuildKey() => (Required ? "mq(" : "mo(") + Modifier.Key + "," + Inner.Key + ")";
}

internal sealed class TFn : TS
{
    public readonly MethodSignature<TS> Sig;

    public TFn(MethodSignature<TS> sig)
    {
        Sig = sig;
    }

    public override bool IsClosed => Sig.ReturnType.IsClosed && Sig.ParameterTypes.All(p => p.IsClosed);

    protected override string BuildKey() =>
        "fn" + Sig.Header.RawValue.ToString("X2") + "(" + Sig.ReturnType.Key + ";" + string.Join(",", Sig.ParameterTypes.Select(p => p.Key)) + ")";
}

internal static class TypeSigOps
{
    public static readonly TS[] None = Array.Empty<TS>();

    /// <summary>!n -> typeArgs[n], !!n -> methodArgs[n], recursively.</summary>
    public static TS Subst(TS t, TS[] typeArgs, TS[] methodArgs)
    {
        if (t.IsClosed)
            return t;
        switch (t)
        {
            case TVar v:
                if (v.Index >= typeArgs.Length)
                    throw new NotSupportedException($"generic: type parameter !{v.Index} has no argument here");
                return typeArgs[v.Index];
            case TMVar mv:
                if (mv.Index >= methodArgs.Length)
                    throw new NotSupportedException($"generic: method type parameter !!{mv.Index} has no argument here");
                return methodArgs[mv.Index];
            case TGen g:
                {
                    var args = new TS[g.Args.Length];
                    for (int i = 0; i < args.Length; i++)
                        args[i] = Subst(g.Args[i], typeArgs, methodArgs);
                    return new TGen(g.Def, g.IsValue, args);
                }
            case TSz s:
                return new TSz(Subst(s.Elem, typeArgs, methodArgs));
            case TArr a:
                return new TArr(Subst(a.Elem, typeArgs, methodArgs), a.Shape);
            case TPtr p:
                return new TPtr(Subst(p.Elem, typeArgs, methodArgs));
            case TRef r:
                return new TRef(Subst(r.Elem, typeArgs, methodArgs));
            case TPinned pn:
                return new TPinned(Subst(pn.Elem, typeArgs, methodArgs));
            case TMod m:
                return new TMod(m.Required, Subst(m.Modifier, typeArgs, methodArgs), Subst(m.Inner, typeArgs, methodArgs));
            case TFn f:
                return new TFn(SubstSig(f.Sig, typeArgs, methodArgs));
            default:
                return t;
        }
    }

    public static MethodSignature<TS> SubstSig(MethodSignature<TS> s, TS[] typeArgs, TS[] methodArgs)
    {
        var ps = ImmutableArray.CreateBuilder<TS>(s.ParameterTypes.Length);
        foreach (var p in s.ParameterTypes)
            ps.Add(Subst(p, typeArgs, methodArgs));
        return new MethodSignature<TS>(s.Header, Subst(s.ReturnType, typeArgs, methodArgs), s.RequiredParameterCount, s.GenericParameterCount, ps.MoveToImmutable());
    }

    /// <summary>The type without custom modifiers - member matching ignores
    /// them (`ref readonly T` is `!0&amp; modreq(InAttribute)`).</summary>
    public static TS StripMods(TS t) => t switch
    {
        TMod m => StripMods(m.Inner),
        TRef r => new TRef(StripMods(r.Elem)),
        TPtr p => new TPtr(StripMods(p.Elem)),
        TSz s => new TSz(StripMods(s.Elem)),
        TPinned pn => new TPinned(StripMods(pn.Elem)),
        TGen g => new TGen(g.Def, g.IsValue, g.Args.Select(StripMods).ToArray()),
        _ => t,
    };

    /// <summary>Visits every type nested in t (t included).</summary>
    public static IEnumerable<TS> Walk(TS t)
    {
        yield return t;
        IEnumerable<TS> inner = t switch
        {
            TGen g => g.Args.SelectMany(Walk),
            TSz s => Walk(s.Elem),
            TArr a => Walk(a.Elem),
            TPtr p => Walk(p.Elem),
            TRef r => Walk(r.Elem),
            TPinned pn => Walk(pn.Elem),
            TMod m => Walk(m.Inner).Concat(Walk(m.Modifier)),
            TFn f => Walk(f.Sig.ReturnType).Concat(f.Sig.ParameterTypes.SelectMany(Walk)),
            _ => Enumerable.Empty<TS>(),
        };
        foreach (var x in inner)
            yield return x;
    }

    public static int Depth(TS t) => t switch
    {
        TGen g => 1 + (g.Args.Length == 0 ? 0 : g.Args.Max(Depth)),
        TSz s => 1 + Depth(s.Elem),
        TArr a => 1 + Depth(a.Elem),
        TPtr p => 1 + Depth(p.Elem),
        TRef r => 1 + Depth(r.Elem),
        TMod m => Depth(m.Inner),
        _ => 0,
    };
}
