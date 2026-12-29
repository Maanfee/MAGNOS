// The CIL and metadata features of ECMA-335 the other groups do not touch
// (C# roadmap 4.4, docs/Ecma335.md): default interface methods, static
// abstract members, multi-dimensional arrays, Nullable's box and unbox,
// exception filters, module initializers, explicit layout, checked arithmetic,
// function pointers, generic virtual methods, ref fields and returns.

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace M12.CompilerTests;

public interface IIlA
{
    string Name { get; }
    string Hello() => "hello " + Name;
    string Twice() => Hello() + Hello();
    int Plus(int x) { return x + One(); }
    private int One() { return 1; }
    static string Shared(IIlA a) { return "<" + a.Hello() + ">"; }
}

public interface IIlB : IIlA
{
    string IIlA.Hello() => "B " + Name;
    long Wide(long a, long b) => a * b;
}

public interface IIlBox<T>
{
    T Value { get; }
    T Or(T other) => Value == null ? other : Value;
    string Kind() => typeof(T).Name;
}

// the diamond (II.12.2): the most specific one; two of them: the class decides
public interface IIlTop { string Say() => "top"; string Both() => "both top"; }
public interface IIlLeft : IIlTop { string IIlTop.Say() => "left"; string IIlTop.Both() => "both left"; }
public interface IIlRight : IIlTop { string IIlTop.Both() => "both right"; }
public interface IIlLow : IIlLeft { string IIlTop.Say() => "low"; }
public interface IIlAgain : IIlTop { abstract string IIlTop.Say(); }        // abstract again

public class IlDiamond : IIlLow, IIlRight
{
    string IIlTop.Both() { return "both class"; }
}

public class IlAgain : IIlAgain
{
    string IIlTop.Say() { return "again"; }
}

// covariant returns: Make's slot in IlBuilds holds IlBuildsB's / C's method
public class IlBuilds { public virtual object Make() { return "object"; } public virtual IlPlain Its { get { return new IlPlain(); } } }
public class IlBuildsB : IlBuilds { public override string Make() { return "string"; } public override IlOwn Its { get { return new IlOwn(); } } }
public class IlBuildsC : IlBuildsB { public override string Make() { return "C " + base.Make(); } }

public class IlPlain : IIlA
{
    public string Name { get { return "plain"; } }
}

public class IlOwn : IlPlain, IIlA
{
    public string Hello() { return "own " + Name; }
}

public class IlDeep : IIlB, IIlBox<string?>
{
    public virtual string Name { get { return "deep"; } }
    public string? Value { get { return null; } }
}

public sealed class IlDeeper : IlDeep
{
    public override string Name { get { return "deeper"; } }
}

public struct IlSpot : IIlB, IIlBox<int>
{
    public int X;
    public string Name { get { X++; return "spot" + X; } }
    public int Value { get { return X; } }
}

public interface IIlSum<T> where T : IIlSum<T>
{
    static abstract T Zero { get; }
    static abstract T operator +(T a, T b);
    static virtual string Unit() { return "none"; }
    int Raw { get; }
}

public struct IlMeters : IIlSum<IlMeters>
{
    public int V;
    public IlMeters(int v) { V = v; }
    public static IlMeters Zero { get { return new IlMeters(0); } }
    public static IlMeters operator +(IlMeters a, IlMeters b) { return new IlMeters(a.V + b.V); }
    public static string Unit() { return "m"; }
    public int Raw { get { return V; } }
}

public sealed class IlWords : IIlSum<IlWords>
{
    public readonly string W;
    public IlWords(string w) { W = w; }
    static IlWords IIlSum<IlWords>.Zero { get { return new IlWords("!"); } }
    static IlWords IIlSum<IlWords>.operator +(IlWords a, IlWords b) { return new IlWords(a.W + b.W); }
    public int Raw { get { return W.Length; } }
}

[StructLayout(LayoutKind.Explicit)]
public struct IlUnion
{
    [FieldOffset(0)] public int Whole;
    [FieldOffset(0)] public byte Low;
    [FieldOffset(2)] public ushort High;
    [FieldOffset(4)] public float Real;
    [FieldOffset(4)] public int Bits;
}

public class IlMaker
{
    public virtual string Make<T>(T x) { return "make " + typeof(T).Name + " " + x; }
}

public sealed class IlLoud : IlMaker
{
    public override string Make<T>(T x) { return "LOUD " + typeof(T).Name + " " + x; }
}

public ref struct IlRef
{
    public ref int At;
    public IlRef(ref int at) { At = ref at; }
}

public static unsafe class IlInit
{
    internal static int Ran;

#pragma warning disable CA2255   // an application's own initializer: what the test is about
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void First() { Ran++; }
}

public static partial class BclTest
{
    private static T Total<T>(params T[] all) where T : IIlSum<T>
    {
        T t = T.Zero;
        foreach (T x in all)
            t = t + x;
        return t;
    }

    private static string UnitOf<T>() where T : IIlSum<T> { return T.Unit(); }
    private static string Said<T>(T x) where T : IIlA { return x.Hello() + "," + x.Hello(); }

    private static void DefaultMethods()
    {
        foreach (IIlA a in new IIlA[] { new IlPlain(), new IlOwn(), new IlDeep(), new IlDeeper(), new IlSpot { X = 5 } })
            P(a.Hello(), a.Twice(), a.Plus(4), IIlA.Shared(a));
        IIlB b = new IlDeeper();
        P(b.Wide(1L << 33, 3), ((IIlBox<string?>)b).Or("other"), ((IIlBox<string?>)b).Kind(), ((IIlBox<int>)new IlSpot { X = 9 }).Or(3));
        P(Said(new IlSpot()), Said(new IlDeep()), Said<IIlA>(new IlOwn()));
        IIlTop[] tops = { new IlDiamond(), new IlAgain() };
        foreach (IIlTop x in tops)
            P("diamond", x.Say() + " " + x.Both());
        foreach (IlBuilds m in new IlBuilds[] { new IlBuilds(), new IlBuildsB(), new IlBuildsC() })
            P("covariant return", m.Make() + " " + m.Its.GetType().Name);
        IlBuildsB mb = new IlBuildsC();
        P("covariant use", mb.Make().Length + ((IIlA)mb.Its).Hello());
        P("static", Total(new IlMeters(3), new IlMeters(4)).V, Total(new IlWords("a"), new IlWords("b")).W, UnitOf<IlMeters>() + UnitOf<IlWords>());
    }

    private static int[,] Table(int n, int m)
    {
        var t = new int[n, m];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < m; j++)
                t[i, j] = i * 10 + j;
        return t;
    }

    private static void Grids()
    {
        int[,] t = Table(3, 4);
        P(t.Length, t.Rank, t.GetLength(0), t.GetLength(1), t[2, 3]);
        t[1, 1] += 100;
        ref int r = ref t[0, 2];
        r = 77;
        int sum = 0;
        foreach (int x in t)
            sum += x;
        P(sum, t[0, 2], t[1, 1], t.GetUpperBound(1));
        X("out", () => t[3, 0]);
        X("out 2", () => t[0, -1]);
        X("out 3", () => { t[0, 4] = 1; return 0; });
        X("negative", () => new int[2, Zero() - 1]);
        var s = new string[2, 2, 2];
        s[1, 0, 1] = "x";
        P(s[1, 0, 1], s[0, 0, 0] == null, s.Rank, s.Length);
        int[,] lit = { { 1, 2 }, { 3, 4 }, { 5, 6 } };
        P(lit[2, 1], lit.GetLength(0), lit.Length, lit);
        var c = (int[,])lit.Clone();
        c[0, 0] = 9;
        P(lit[0, 0], c[0, 0], lit.GetType() == c.GetType(), (object)lit is int[,], (object)lit is int[]);
        var o = new object[2, 1];
        o[1, 0] = "text";
        o[0, 0] = 5;
        P("objects", o);
        var pairs = new (int A, string B)[2, 2];
        pairs[1, 1].A = 4;
        pairs[1, 1].B = "b";
        GC.Collect();
        P("pairs", pairs[1, 1].A + pairs[1, 1].B + pairs[0, 1].A);
        var d = new double[2, 3];
        d[1, 2] = 2.5;
        P(d[1, 2], d.GetType(), lit.GetType(), typeof(string[,,]).Name, new byte[0, 5].Length);
        X("wrong", () => { object[,] q = new string[1, 1]; q[0, 0] = 5; return 0; });
        P("value", lit.GetValue(1, 0));
        lit.SetValue(44, 1, 0);
        P("set value", lit[1, 0]);
    }

    private static int Zero() { return 0; }
    private static bool Say(List<string> log, string s, bool r) { log.Add(s); return r; }

    private static void Throws(List<string> log)
    {
        try
        {
            throw new FormatException("f");
        }
        catch (InvalidOperationException)
        {
            log.Add("wrong");
        }
    }

    private static int? Maybe(int x) { return x > 0 ? x : null; }

    private static unsafe void Il()
    {
        // Nullable<T> in a box (III.4.32, III.1.8.2.4)
        object? n = Maybe(5), none = Maybe(0);
        P(n!.GetType(), none == null, (int?)n, (int?)none, (int)n);
        X("unbox null", () => (int)none!);
        X("unbox other", () => (int?)(object)5L);
        X("unbox enum", () => (DayOfWeek)(object)3);
        P(n is int, none is int?, n is int v ? v : -1, n as int?);

        // filters, in order (that one runs after the finally blocks inside it,
        // not before them as in .NET, is a known difference: docs/Ecma335.md)
        var log = new List<string>();
        try
        {
            try
            {
                Throws(log);
            }
            catch (Exception e) when (Say(log, "no " + e.Message, false))
            {
                log.Add("wrong");
            }
        }
        catch (FormatException e) when (Say(log, "yes " + e.Message, true))
        {
            log.Add("caught");
        }
        P("filter", log);

        // checked arithmetic, conversions
        int big = int.MaxValue - Zero();
        X("add.ovf", () => checked(big + 1));
        X("mul.ovf", () => checked(big * 2));
        X("sub.ovf.un", () => checked((uint)Zero() - 1));
        X("conv.ovf", () => checked((byte)(big + Zero())));
        X("conv.ovf.un", () => checked((sbyte)(ulong)big));
        X("conv.ovf real", () => checked((int)(big * 4.0)));
        X("div", () => big / Zero());
        X("div min", () => (int.MinValue + Zero()) / (Zero() - 1));
        P(big >> 33, (uint)big >> 1, -7 / 2, -7 % 3, ((uint)Zero() + 7u - 9u) % 5);
        P(5.5 % 2, -5.5f % 2, double.NaN > 1, !(double.NaN <= 1), (int)-2.9);

        // explicit layout
        var u = new IlUnion { Whole = 0x01020304, Real = 1f };
        P(u.Low, u.High, u.Bits, sizeof(IlUnion));

        // generic virtual methods, function pointers, ref fields
        IlMaker m = new IlLoud();
        P(m.Make(5), m.Make("s"), new IlMaker().Make(2.5));
        Func<int, string> g = m.Make<int>;
        P("ldvirtftn", g(6));
        delegate*<int, int, int> f = &Math.Max;
        P("calli", f(3, 8));
        int cell = 4;
        var w = new IlRef(ref cell);
        w.At += 6;
        P("ref field", cell);
        Span<int> st = stackalloc int[3];
        P("localloc", st[0] + st[2]);
        P("module initializer", IlInit.Ran);
        P("switch", Which(3) + Which(-1) + Which(99));
        X("rethrow", () => { try { Throws(new List<string>()); } catch (FormatException) { throw; } return 0; });
    }

    private static string Which(int x)
    {
        switch (x)
        {
            case 0: return "a";
            case 1: return "b";
            case 2: return "c";
            case 3: return "d";
            case 4: return "e";
            default: return "?";
        }
    }
}
