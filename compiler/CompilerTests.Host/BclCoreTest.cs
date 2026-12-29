// Groups 0-3 of BclTest: comparers, interfaces of strings, numbers and arrays,
// structs compared field by field.

using System.Collections;
using System.Collections.Generic;

namespace M12.CompilerTests;

public static partial class BclTest
{
    public const int Groups = 32;

    private static void Group(int g)
    {
        switch (g)
        {
            case 0: Comparers(); break;
            case 1: Interfaces(); break;
            case 2: ArraysAsCollections(); break;
            case 3: StructEquality(); break;
            case 4: Lists(); break;
            case 5: Dictionaries(); break;
            case 6: Sets(); break;
            case 7: Linear(); break;
            case 8: SortedMaps(); break;
            case 9: EnumsAndTuples(); break;
            case 10: StringSearch(); break;
            case 11: StringShape(); break;
            case 12: Characters(); break;
            case 13: Reading(); break;
            case 14: Writing(); break;
            case 15: ArrayMembers(); break;
            case 16: Builders(); break;
            case 17: Encodings(); break;
            case 18: Maths(); break;
            case 19: Times(); break;
            case 20: Linq1(); break;
            case 21: Linq2(); break;
            case 22: Small(); break;
            case 23: Files(); break;
            case 24: Streams(); break;
            case 25: Handles(); break;
            case 26: Async(); break;
            case 27: External(); break;
            case 28: Reflected(); break;
            case 29: DefaultMethods(); break;
            case 30: Grids(); break;
            case 31: Il(); break;
        }
    }

    // ---- 0: comparers (4.1.1)

    private enum Hue : byte { Red, Green = 5, Blue = 200 }

    private sealed class Weight : IComparable<Weight>, IEquatable<Weight>
    {
        public int W;
        public Weight(int w) { W = w; }
        public int CompareTo(Weight? o) => o == null ? 1 : W.CompareTo(o.W);
        public bool Equals(Weight? o) => o != null && o.W == W;
        public override bool Equals(object? o) => o is Weight w && Equals(w);
        public override int GetHashCode() => W;
        public override string ToString() => "W" + W;
    }

    private sealed class OldWay : IComparable
    {
        public int V;
        public OldWay(int v) { V = v; }
        public int CompareTo(object? o) => o is OldWay w ? V.CompareTo(w.V) : throw new ArgumentException("no");
    }

    private struct Plain { public int A; public string? B; }

    private struct Ordered : IComparable<Ordered>
    {
        public int A;
        public int CompareTo(Ordered o) => A.CompareTo(o.A);
    }

    private static string Cmp<T>(T a, T b)
    {
        var c = Comparer<T>.Default;
        var e = EqualityComparer<T>.Default;
        return Sign(c.Compare(a, b)) + Sign(c.Compare(b, a)) + Sign(c.Compare(a, a)) + (e.Equals(a, b) ? "=" : "!") + (e.Equals(b, b) ? "=" : "!")
            + (e.GetHashCode(a!) == e.GetHashCode(a!) ? "h" : "?");
    }

    private static string Eq<T>(T a, T b)
    {
        var e = EqualityComparer<T>.Default;
        return (e.Equals(a, b) ? "=" : "!") + (e.Equals(a, a) ? "=" : "!") + (e.GetHashCode(a!) == e.GetHashCode(a!) ? "h" : "?");
    }

    private static string Sign(int n) => n < 0 ? "<" : n > 0 ? ">" : "0";

    private static void Comparers()
    {
        P("int", Cmp(3, 5));
        P("int min", Cmp(int.MinValue, int.MaxValue));
        P("uint", Cmp(3u, 0xFFFFFFFFu));
        P("long", Cmp(-1L, long.MaxValue));
        P("ulong", Cmp(1UL, ulong.MaxValue));
        P("sbyte", Cmp((sbyte)-1, (sbyte)1));
        P("byte", Cmp((byte)200, (byte)100));
        P("short", Cmp((short)-300, (short)300));
        P("ushort", Cmp((ushort)65535, (ushort)1));
        P("char", Cmp('a', 'b'));
        P("bool", Cmp(false, true));
        P("nint", Cmp((nint)(-5), (nint)5));
        P("nuint", Cmp((nuint)5, (nuint)5));
        P("double", Cmp(1.5, 2.5));
        P("double nan", Cmp(double.NaN, 2.5));
        P("double nan nan", Cmp(double.NaN, double.NaN));
        P("double zero", Cmp(0.0, -0.0));
        P("float", Cmp(-1f, float.PositiveInfinity));
        P("string", Cmp("abc", "abd"));
        P("string case", Cmp("a", "B"));
        P("string null", Cmp(null!, "x"));
        P("string longer", Cmp("ab", "abc"));
        P("int? null", Cmp<int?>(null, 5));
        P("int? both", Cmp<int?>(7, 5));
        P("int? none", Cmp<int?>(null, null));
        P("enum", Cmp(Hue.Red, Hue.Blue));
        P("enum same", Cmp(Hue.Green, Hue.Green));
        P("weight", Cmp(new Weight(3), new Weight(4)));
        P("weight null", Cmp(null!, new Weight(4)));
        P("weight same", Cmp(new Weight(4), new Weight(4)));
        P("old", Sign(Comparer<OldWay>.Default.Compare(new OldWay(1), new OldWay(2))) + Sign(Comparer<OldWay>.Default.Compare(null!, new OldWay(2))));
        P("ordered", Sign(Comparer<Ordered>.Default.Compare(new Ordered { A = 2 }, new Ordered { A = 1 })));
        P("tuple", Cmp((1, "b"), (1, "a")));
        X("object", () => Comparer<object>.Default.Compare(new object(), new object()));
        P("object int", Sign(Comparer<object>.Default.Compare(1, 2)));
        X("object mixed", () => Comparer<object>.Default.Compare(1, 2L));
        P("object same", Eq<object>("a" + 1, "a" + 1) + Eq<object>(5, 5) + Eq<object>(5, 5L) + Eq<object>(new object(), 1));
        P("plain", Eq(new Plain { A = 1, B = "x" }, new Plain { A = 1, B = "x" }) + Eq(new Plain { A = 1 }, new Plain { A = 2 }));
        P("array", Eq(new int[1], new int[1]));
        // identity of Default
        P("default same", ReferenceEquals(Comparer<int>.Default, Comparer<int>.Default) && ReferenceEquals(EqualityComparer<string>.Default, EqualityComparer<string>.Default));
        P("null hash", EqualityComparer<string>.Default.GetHashCode(null!) + EqualityComparer<int?>.Default.GetHashCode(null));
        // made from functions, and the old interfaces
        var by = Comparer<string>.Create((a, b) => a.Length - b.Length);
        P("create", Sign(by.Compare("zz", "aaa")) + Sign(by.Compare("a", "b")));
        X("create null", () => Comparer<int>.Create(null!));
        var mod = EqualityComparer<int>.Create((a, b) => a % 10 == b % 10, a => a % 10);
        P("eq create", mod.Equals(13, 23) + " " + mod.GetHashCode(45));
        X("eq create no hash", () => EqualityComparer<int>.Create((a, b) => a == b).GetHashCode(4));
        IComparer old = Comparer<int>.Default;
        P("old interface", old.Compare(5, 4) + " " + old.Compare(null, 4) + " " + old.Compare(4, null) + " " + old.Compare(null, null));
        X("old interface type", () => old.Compare("5", 4));
        IEqualityComparer olde = EqualityComparer<int>.Default;
        P("old equality", olde.Equals(5, 5) + " " + olde.Equals(null, 5) + " " + olde.Equals(null, null) + " " + olde.GetHashCode(null!));
        X("old equality type", () => olde.Equals("5", 5));
        P("Comparer.Default", Comparer.Default.Compare(3, 4) + " " + Comparer.Default.Compare(null, 4) + " " + Sign(Comparer.Default.Compare("b", "a")));
        X("Comparer.Default none", () => Comparer.Default.Compare(new object(), new object()));
        object o1 = "k" + 1, o2 = "k" + 1;
        P("reference", ReferenceEqualityComparer.Instance.Equals(o1, o2) + " " + ReferenceEqualityComparer.Instance.Equals(o1, o1) + " "
            + (ReferenceEqualityComparer.Instance.GetHashCode(o1) == ReferenceEqualityComparer.Instance.GetHashCode(o1)));
    }

    // ---- 1: the interfaces of strings and numbers (4.1.2)

    private static T Max<T>(T a, T b) where T : IComparable<T> => a.CompareTo(b) >= 0 ? a : b;
    private static bool Same<T>(T a, T b) where T : IEquatable<T> => a.Equals(b);
    private static string Fmt<T>(T a, string f) where T : IFormattable => a.ToString(f, null);

    private static void Interfaces()
    {
        P(Max(3, 9), Max("abc", "abd"), Max(2.5, -1.0), Max('x', 'y'));
        P(Max(3L, 9L), Max((byte)3, (byte)9), Max(true, false), Max((nint)3, (nint)9));
        P(Same(3, 9), Same("abc", "ab" + 'c'), Same(double.NaN, double.NaN), Same('x', 'y'));
        P(Fmt(255, "X4"), Fmt(1.5, "F3"), Fmt(12345L, "N0"), Fmt((byte)7, "D3"));
        object[] all = { 1, 2u, 3L, 4UL, (short)5, (ushort)6, (byte)7, (sbyte)8, 'c', true, 1.5, 2.5f, "text", (nint)9, (nuint)10 };
        foreach (object o in all)
        {
            var c = (IComparable)o;
            string s = o.GetType().Name + " " + Sign(c.CompareTo(o)) + Sign(c.CompareTo(null)) + (o is IFormattable f ? " " + f.ToString(null, null) : " -");
            string x;
            try
            {
                x = c.CompareTo(new object()).ToString();
            }
            catch (ArgumentException e)
            {
                x = e.Message;
            }
            L(s + " " + x);
        }
        object i5 = 5;
        P("is", (i5 is IComparable<int>) + " " + (i5 is IComparable<long>) + " " + (i5 is IEquatable<int>) + " " + (i5 is IEnumerable) + " " + (i5 is IDisposable));
        object str = "héllo";
        P("string is", (str is IComparable<string>) + " " + (str is IEnumerable<char>) + " " + (str is IEnumerable) + " " + (str is IEquatable<string>)
            + " " + (str is IEnumerable<int>) + " " + (str is IFormattable));
        P("cast compare", ((IComparable<string>)str).CompareTo("hallo") > 0);
        int n = 0;
        foreach (char c in (IEnumerable<char>)str)
            n = n * 31 + c;
        P("characters", n);
        n = 0;
        foreach (object? c in (IEnumerable)str)
            n = n * 31 + (char)c!;
        P("characters old", n);
        var en = "ab".GetEnumerator();
        string got = "";
        while (en.MoveNext())
            got += en.Current;
        P("CharEnumerator", got + en.MoveNext());
        X("CharEnumerator end", () => en.Current);
        en.Reset();
        X("CharEnumerator reset", () => en.Current);
        P("string", "b".CompareTo("a") + " " + "b".CompareTo((object?)null) + " " + "a".CompareTo((string?)null));
        X("string type", () => "a".CompareTo(5));
        IComparable<object>? none = str as IComparable<object>;
        P("variance", none == null);
        IEnumerable<object>? objs = str as IEnumerable<object>;
        P("no variance over char", objs == null);
        Func<int, IComparable> box = v => v;
        P("through Func", box(5).CompareTo(4));
    }

    // ---- 2: arrays as collections (4.1.2)

    private static int Total(IEnumerable<int> xs)
    {
        int t = 0;
        foreach (int x in xs)
            t += x;
        return t;
    }

    private static int CountOf<T>(IReadOnlyCollection<T> c) => c.Count;
    private static string Join<T>(IEnumerable<T> xs)
    {
        string r = "";
        foreach (T x in xs)
            r += x + ";";
        return r;
    }

    private interface INamed { string Name { get; } }
    private sealed class Named : INamed
    {
        public string Name { get; }
        public Named(string n) { Name = n; }
    }

    private static void ArraysAsCollections()
    {
        int[] a = { 5, 3, 9 };
        P("sum", Total(a));
        P("count", CountOf(a) + CountOf(new string[4]));
        P("join", Join(a) + Join(new[] { "x", "y" }) + Join(new[] { 1.5, 2.5 }) + Join(new[] { Hue.Red, Hue.Green }));
        IList<int> l = a;
        l[1] = 30;
        P("list", l[0] + " " + l[1] + " " + l.Count + " " + l.IndexOf(9) + " " + l.IndexOf(8) + " " + l.Contains(30) + " " + l.IsReadOnly);
        X("list add", () => { l.Add(1); return 0; });
        X("list remove", () => l.Remove(5));
        X("list clear", () => { l.Clear(); return 0; });
        X("list insert", () => { l.Insert(0, 1); return 0; });
        X("list index", () => l[3]);
        X("list set index", () => l[-1] = 4);
        int[] to = new int[5];
        l.CopyTo(to, 1);
        P("copy", to);
        X("copy short", () => { l.CopyTo(to, 3); return 0; });
        IReadOnlyList<string> r = new[] { "p", "q" };
        P("read only", r[1] + r.Count);
        IEnumerable<object> co = new string[] { "a", "b" };
        P("covariant", Join(co));
        IReadOnlyList<INamed> named = new Named[] { new Named("n1"), new Named("n2") };
        P("interface items", named[0].Name + named[1].Name + named.Count);
        var en = ((IEnumerable<int>)a).GetEnumerator();
        X("before", () => en.Current);
        P("steps", en.MoveNext() + " " + en.Current + " " + en.MoveNext() + " " + en.MoveNext() + " " + en.Current + " " + en.MoveNext() + " " + en.MoveNext());
        X("after", () => en.Current);
        // the non-generic side
        IList ol = a;
        P("IList", ol[0] + " " + ol.Count + " " + ol.IsFixedSize + " " + ol.IsReadOnly + " " + ol.IsSynchronized + " " + ReferenceEquals(ol.SyncRoot, a));
        ol[0] = 77;
        P("IList set", a[0] + " " + ol.IndexOf(9) + " " + ol.Contains(77) + " " + ol.Contains("x"));
        X("IList set type", () => ol[0] = "text");
        X("IList add", () => ol.Add(1));
        object?[] os = new object?[4];
        ((ICollection)a).CopyTo(os, 1);
        P("box copy", os);
        P("enumerate old", T(new Hue[] { Hue.Blue, Hue.Red }) + T(new Plain[2]) + T(new int?[] { 1, null }) + T(new string?[] { "s", null }));
        P("nested", T(new int[][] { new[] { 1 }, new[] { 2, 3 } }));
        object any = a;
        P("is", (any is IEnumerable<int>) + " " + (any is IList<int>) + " " + (any is IReadOnlyList<int>) + " " + (any is IEnumerable<uint>) + " " + (any is IEnumerable<long>)
            + " " + (any is IEnumerable<object>) + " " + (any is ICollection) + " " + (any is IDisposable));
        object anys = new string[] { "1" };
        P("is string[]", (anys is IEnumerable<object>) + " " + (anys is IList<string>) + " " + (anys is IList<object>) + " " + (anys is IEnumerable<IComparable>) + " " + (anys is IEnumerable<int>));
        // Array itself
        Array arr = new long[] { 4, 5, 6 };
        P("GetValue", arr.GetValue(1) + " " + arr.Length + " " + arr.GetLength(0) + " " + arr.GetUpperBound(0) + " " + arr.GetLowerBound(0) + " " + arr.GetValue(1)!.GetType().Name);
        arr.SetValue(50L, 1);
        X("SetValue type", () => { arr.SetValue("x", 0); return 0; });
        X("GetValue range", () => arr.GetValue(3));
        P("Array", arr);
        var clone = (long[])arr.Clone();
        clone[0] = 0;
        P("Clone", T(clone) + T(arr) + clone.GetType().Name);
        IEnumerable<IComparable<string>> var2 = new List<string> { "u" };
        foreach (var c in var2)
            P("list variance", c.CompareTo("u"));
    }

    // ---- 3: structs compared field by field (ValueType.Equals)

    private struct Mixed
    {
        public byte A;
        public long B;
        public double C;
        public string? D;
        public object? E;
        public Inner F;
        public Hue G;
        public int? H;
    }

    private struct Inner { public short X; public string? Y; }
    private struct OwnEquals { public int V; public override bool Equals(object? o) => o is OwnEquals w && w.V / 10 == V / 10; public override int GetHashCode() => V / 10; }
    private struct HasOwn { public OwnEquals O; public int Z; }
    private struct Generic<TA> { public TA First; public int N; }
    private struct Empty { }

    private static Mixed Make() => new Mixed { A = 1, B = 2, C = 3.5, D = "d" + 1, E = 7, F = new Inner { X = 5, Y = "y" + 2 }, G = Hue.Green, H = 9 };

    private static void StructEquality()
    {
        Mixed a = Make(), b = Make();
        P("same", a.Equals(b) + " " + (a.GetHashCode() == b.GetHashCode()));
        b.D = "other";
        P("text", a.Equals(b));
        b = Make();
        b.F.Y = null;
        P("nested null", a.Equals(b) + " " + b.Equals(a));
        b = Make();
        b.E = 7L;
        P("boxed", a.Equals(b));
        b = Make();
        b.H = null;
        P("nullable", a.Equals(b));
        b = Make();
        b.C = double.NaN;
        a.C = double.NaN;
        P("nan", a.Equals(b));
        P("default", default(Mixed).Equals(default(Mixed)) + " " + default(Mixed).Equals(null) + " " + default(Mixed).Equals("x"));
        P("own", new HasOwn { O = new OwnEquals { V = 11 }, Z = 1 }.Equals(new HasOwn { O = new OwnEquals { V = 19 }, Z = 1 }) + " "
            + new HasOwn { O = new OwnEquals { V = 11 }, Z = 1 }.Equals(new HasOwn { O = new OwnEquals { V = 21 }, Z = 1 }));
        P("generic", new Generic<string> { First = "a" + 1, N = 1 }.Equals(new Generic<string> { First = "a" + 1, N = 1 }) + " "
            + new Generic<int> { First = 1 }.Equals(new Generic<long> { First = 1 }));
        P("empty", new Empty().Equals(new Empty()));
        object box1 = Make(), box2 = Make();
        P("as object", box1.Equals(box2) + " " + (box1.GetHashCode() == box2.GetHashCode()) + " " + object.Equals(box1, box2));
        KeyValuePair<string, int> k1 = new("k" + 1, 1), k2 = new("k" + 1, 1);
        P("pair", k1.Equals(k2) + " " + EqualityComparer<KeyValuePair<string, int>>.Default.Equals(k1, k2));
    }
}
