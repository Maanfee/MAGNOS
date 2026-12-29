// Groups 4-9 of BclTest: List<T>'s other members, dictionaries, sets, queues,
// sorted collections; enums and tuples (C# roadmap 4.1).

using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;


namespace M12.CompilerTests;

public static partial class BclTest
{
    // the same numbers on every machine
    private sealed class Dice
    {
        private uint x;
        public Dice(uint seed) { x = seed; }
        public int Next(int n)
        {
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            return (int)(x % (uint)n);
        }
    }

    private sealed class NoCase : IEqualityComparer<string>, IComparer<string>
    {
        private static string Low(string? s)
        {
            string r = "";
            if (s != null)
                foreach (char c in s)
                    r += (char)(c >= 'A' && c <= 'Z' ? c + 32 : c);
            return r;
        }
        public bool Equals(string? a, string? b) => Low(a) == Low(b);
        public int GetHashCode(string s) => Low(s).Length;      // many collisions, on purpose
        public int Compare(string? a, string? b) => string.CompareOrdinal(Low(a), Low(b));
    }

    private static IEnumerable<int> Upto(int n)
    {
        for (int i = 0; i < n; i++)
            yield return i;
    }

    // ---- 4: List<T>

    private static void Lists()
    {
        var l = new List<int>(new[] { 5, 3, 9, 1 });
        P("ctor", l, l.Count, l.Capacity);
        l = new List<int>(Upto(6));
        P("ctor lazy", l, l.Count, l.Capacity);
        l.AddRange(new[] { 10, 11 });
        l.AddRange(Upto(2));
        l.AddRange(l);
        P("added", l, l.Count, l.Capacity);
        l.InsertRange(1, new[] { 77, 78 });
        l.InsertRange(3, Upto(2));
        P("inserted", l);
        l.InsertRange(2, l);
        P("inserted itself", l);
        P("removed", l.RemoveAll(x => x % 2 == 0));
        P("left", l, l.Count, l.Capacity);
        P("range", l.GetRange(1, 3));
        l.Sort();
        P("sorted", l);
        P("binary", l.BinarySearch(5), l.BinarySearch(6), l.BinarySearch(1000));
        l.Sort((a, b) => b - a);
        P("down", l);
        l.Sort(2, 5, null);
        P("part", l);
        l.Reverse(0, 4);
        P("turned", l);
        P("find", l.Find(x => x > 5), l.FindLast(x => x < 5), l.Find(x => x > 5000));
        P("find index", l.FindIndex(x => x == 5), l.FindIndex(3, x => x == 5), l.FindLastIndex(x => x == 5));
        P("find all", l.FindAll(x => x < 8));
        P(l.Exists(x => x == 77), l.Exists(x => x == 76), l.TrueForAll(x => x > 0));
        P(l.IndexOf(5, 2), l.IndexOf(1, 0, 2), l.LastIndexOf(5), l.LastIndexOf(5, 3));
        int sum = 0;
        l.ForEach(x => sum += x);
        P("sum", sum);
        P("convert", l.ConvertAll(x => "n" + x));
        P("read only", l.AsReadOnly());
        l.TrimExcess();
        P("trimmed", l.Capacity == l.Count);
        var a = new int[4];
        l.CopyTo(1, a, 1, 3);
        P("copied", a);
        X("copy short", () => { l.CopyTo(a); return 0; });
        M("range bad", () => l.GetRange(3, 1000));
        X("range negative", () => l.GetRange(-1, 1));
        X("null", () => { l.AddRange(null!); return 0; });
        X("null match", () => l.Find(null!));
        X("changed", () => { l.ForEach(x => l.Add(x)); return 0; });
        X("changed 2", () => { foreach (int x in l) l.Remove(x); return 0; });
        X("sort throws", () => { l.Sort((p, q) => throw new FormatException()); return 0; });
        X("no order", () => { new List<Plain> { new Plain(), new Plain() }.Sort(); return 0; });

        IList old = l;
        P("old add", old.Add(500), old.Contains(500), old.IndexOf("x"));
        M("old add wrong", () => old.Add("text"));
        X("old add null", () => old.Add(null));
        old.Remove(500);
        old.Insert(0, -1);
        old[1] = -2;
        P("old", old, old.Count, old[0]);
        var texts = new List<string?> { "pear", "Apple", null, "fig", "apple" };
        P("old null", ((IList)texts).Contains(null), ((IList)texts).IndexOf("fig"));
        texts.Sort();
        P("texts", texts);
        texts.Sort(string.CompareOrdinal);
        P("texts ordinal", texts);
        var w = new List<Weight> { new Weight(4), new Weight(2), new Weight(8) };
        w.Sort();
        P("weights", w, w.IndexOf(new Weight(8)), w.BinarySearch(new Weight(3)));

        // big sorts: the order of equal items must be .NET's
        var d = new Dice(12345);
        var pairs = new List<(int K, int N)>();
        for (int i = 0; i < 500; i++)
            pairs.Add((d.Next(20), i));
        pairs.Sort((p, q) => p.K - q.K);
        var sb = new List<string>();
        foreach (var p in pairs)
            sb.Add(p.K + ":" + p.N);
        P("unstable", sb);
        var up = new List<int>(Upto(300));
        up.Sort((p, q) => (p % 7) - (q % 7));
        P("unstable 2", up);
    }

    // ---- 5: dictionaries

    private static void Dictionaries()
    {
        var d = new Dictionary<string, int> { ["one"] = 1, ["two"] = 2, ["three"] = 3 };
        P("d", d);
        P(d.Count, d["two"], d.ContainsKey("four"), d.ContainsValue(3));
        P(d.TryGetValue("three", out int v), v, d.TryGetValue("x", out v), v);
        M("double", () => { d.Add("one", 5); return 0; });
        M("missing", () => d["nine"]);
        X("null key", () => d[null!]);
        P(d.TryAdd("one", 9), d.TryAdd("four", 4), d["one"], d["four"]);
        P(d.Remove("two"), d.Remove("two"), d.Remove("one", out v), v);
        d["five"] = 5;
        d["six"] = 6;
        d["seven"] = 7;
        P("reused", d);
        P("keys", d.Keys, d.Keys.Count);
        P("values", d.Values, d.Values.Count);
        foreach (var p in d)
            if (p.Value < 6)
                d.Remove(p.Key);
        P("removed while", d);
        X("add while", () => { foreach (var p in d) d["new"] = 1; return 0; });
        X("keys fixed", () => { ((ICollection<string>)d.Keys).Add("x"); return 0; });
        var (key, value) = new KeyValuePair<string, int>("k", 8);
        P(key, value, new KeyValuePair<string, int>("k", 8));

        var n = new Dictionary<string, int>(new NoCase());
        foreach (string s in new[] { "Ab", "aB", "cd", "CD", "ef", "xyz", "XYz" })
            n[s] = n.TryGetValue(s, out int c) ? c + 1 : 1;
        P("no case", n);
        P(n.ContainsKey("AB"), n.Remove("xYZ"), n.Count);

        var k = new Dice(99);
        var big = new Dictionary<int, long>();
        long sum = 0;
        for (int i = 0; i < 3000; i++)
        {
            int x = k.Next(1500);
            if (k.Next(3) == 0)
                big.Remove(x);
            else
                big[x] = big.GetValueOrDefault(x) + i;
        }
        int at = 0;
        foreach (var p in big)
            sum += p.Key * (long)++at + p.Value;
        P("big", big.Count, sum);
        P("capacity", new Dictionary<int, int>(100).EnsureCapacity(0), big.EnsureCapacity(5000));
        big.TrimExcess();
        at = 0;
        long again = 0;
        foreach (var p in big)
            again += p.Key * (long)++at + p.Value;
        P("trimmed", big.Count, big.EnsureCapacity(0), again);
        big.Clear();
        P("cleared", big.Count, big);

        var copy = new Dictionary<string, int>(d);
        P("copy", copy);
        IDictionary old = copy;
        old["z"] = 26;
        P(old.Contains("z"), old["z"], old["none"], old.Contains(5));
        X("old wrong", () => { old["z"] = "text"; return 0; });
        foreach (DictionaryEntry e in old)
            P(e.Key, e.Value, "");
        ICollection<KeyValuePair<string, int>> pairs = copy;
        P(pairs.Contains(new KeyValuePair<string, int>("z", 26)), pairs.Contains(new KeyValuePair<string, int>("z", 27)), pairs.Remove(new KeyValuePair<string, int>("z", 26)));
        var arr = new KeyValuePair<string, int>[copy.Count + 1];
        pairs.CopyTo(arr, 1);
        P("array", arr);
        IReadOnlyDictionary<string, int> ro = copy;
        P(ro.GetValueOrDefault("six"), ro.GetValueOrDefault("none"), ro.GetValueOrDefault("none", 7));

        var byHue = new Dictionary<Hue, string> { [Hue.Red] = "r", [Hue.Blue] = "b" };
        P("enum key", byHue[Hue.Blue], byHue.ContainsKey(Hue.Green));
        var byPair = new Dictionary<(int, string), object?> { [(1, "a")] = null, [(2, "b")] = 5.5 };
        P(byPair[(2, "b")], byPair.ContainsKey((1, "a")), byPair.ContainsKey((1, "b")));
        var byPlain = new Dictionary<Plain, int> { [new Plain { A = 1, B = "x" }] = 1 };
        P("struct key", byPlain.ContainsKey(new Plain { A = 1, B = "x" }), byPlain.ContainsKey(new Plain { A = 1 }));
        var byNumber = new Dictionary<double, int> { [double.NaN] = 1, [0.0] = 2 };
        P("double key", byNumber[double.NaN], byNumber[-0.0]);
        var nested = new Dictionary<string, List<int>>();
        for (int i = 0; i < 6; i++)
        {
            string s = i % 2 == 0 ? "even" : "odd";
            if (!nested.TryGetValue(s, out var list))
                nested[s] = list = new List<int>();
            list.Add(i);
        }
        P("nested", nested["even"], nested["odd"]);
    }

    private static void P(string name, object? a, object? b)
    {
        L(name + "=" + T(a) + " " + T(b));
    }

    // ---- 6: sets

    private static void Sets()
    {
        var s = new HashSet<int> { 5, 1, 9, 5, 1 };
        P("set", s, s.Count);
        P(s.Add(5), s.Add(6), s.Contains(9), s.Remove(9));
        s.Add(44);
        P("reused", s);
        foreach (string op in new[] { "union", "except", "intersect", "symmetric" })
        {
            var h = new HashSet<int> { 1, 2, 3, 4 };
            var t = new SortedSet<int> { 1, 2, 3, 4 };
            int[] other = { 3, 4, 4, 5, 6, 3 };
            foreach (ISet<int> x in new ISet<int>[] { h, t })
            {
                switch (op)
                {
                    case "union": x.UnionWith(other); break;
                    case "except": x.ExceptWith(other); break;
                    case "intersect": x.IntersectWith(other); break;
                    default: x.SymmetricExceptWith(other); break;
                }
                P(op, x, x.Count);
            }
        }
        var sets = new int[][] { new int[0], new[] { 1, 2 }, new[] { 1, 2, 3 }, new[] { 2, 1, 1 }, new[] { 7 } };
        foreach (var x in sets)
            foreach (var y in sets)
            {
                string r = "";
                foreach (ISet<int> a in new ISet<int>[] { new HashSet<int>(x), new SortedSet<int>(x) })
                    r += (a.IsSubsetOf(y) ? "s" : "-") + (a.IsProperSubsetOf(y) ? "p" : "-") + (a.IsSupersetOf(y) ? "S" : "-") + (a.IsProperSupersetOf(y) ? "P" : "-")
                        + (a.Overlaps(y) ? "o" : "-") + (a.SetEquals(y) ? "=" : "-") + " ";
                P(x, y, r);
            }
        var w = new HashSet<string>(new[] { "b", "B", "a", "c", "A" }, new NoCase());
        P("no case", w);
        P("where", w.RemoveWhere(x => x == "a"), w);
        P("value", w.TryGetValue("C", out string? found), found);
        w.Clear();
        P("clear", w.Count);
        var nulls = new HashSet<string?> { null, "x", null };
        P("null", nulls, nulls.Contains(null));
        P("equal sets", HashSet<int>.CreateSetComparer().Equals(new HashSet<int> { 1, 2 }, new HashSet<int> { 2, 1 }));

        var t2 = new SortedSet<int>(new[] { 50, 20, 40, 10, 30, 20 });
        P("sorted", t2, t2.Min, t2.Max);
        P("reverse", t2.Reverse());
        var view = t2.GetViewBetween(15, 40);
        P("view", view, view.Count, view.Max);
        t2.Add(25);
        view.Remove(30);
        view.Add(16);
        P("view later", view, t2);
        X("view out", () => view.Add(100));
        X("view bad", () => t2.GetViewBetween(5, 1));
        view.Clear();
        P("view clear", t2, view.Min);
        X("while", () => { foreach (int x in t2) t2.Add(x + 1); return 0; });
        X("no order", () => new SortedSet<Plain> { new Plain() });
        var texts = new SortedSet<string>(new NoCase()) { "b", "A", "B", "c" };
        P("texts", texts, texts.Contains("C"), texts.RemoveWhere(x => x == "A"));
        P("empty", new SortedSet<int>(), new SortedSet<int>().Min, new SortedSet<string>().Max);

        // the tree against the hash set
        var d = new Dice(4242);
        var tree = new SortedSet<int>();
        var hash = new HashSet<int>();
        bool same = true;
        for (int i = 0; i < 4000; i++)
        {
            int x = d.Next(600);
            same &= d.Next(2) == 0 ? tree.Add(x) == hash.Add(x) : tree.Remove(x) == hash.Remove(x);
            same &= tree.Count == hash.Count;
        }
        int last = -1;
        long sum = 0;
        foreach (int x in tree)
        {
            same &= x > last && hash.Contains(x);
            last = x;
            sum = sum * 31 + x;
        }
        P("tree", same, tree.Count, sum);
        int order = 0;
        long hsum = 0;
        foreach (int x in hash)
            hsum += x * (long)++order;
        P("hash order", hsum);
    }

    // ---- 7: queue, stack, linked list, priority queue

    private static void Linear()
    {
        var q = new Queue<int>();
        for (int i = 0; i < 5; i++)
            q.Enqueue(i);
        P(q.Dequeue(), q.Dequeue(), q.Peek(), q.Count);
        for (int i = 5; i < 12; i++)
            q.Enqueue(i);
        P("queue", q, q.Count, q.Contains(7));
        P("array", q.ToArray(), q.Contains(1));
        q.TrimExcess();
        P(q.TryDequeue(out int a), a, q.TryPeek(out a), a);
        X("while", () => { foreach (int x in q) q.Enqueue(1); return 0; });
        q.Clear();
        P(q.TryDequeue(out a), a, q.TryPeek(out a), a);
        M("empty", () => q.Dequeue());
        M("peek empty", () => q.Peek());
        P("from", new Queue<string>(new[] { "a", "b" }), new Queue<string>().Count);

        var s = new Stack<string>();
        foreach (string x in new[] { "a", "b", "c", "d", "e" })
            s.Push(x);
        P(s.Pop(), s.Peek(), s.Count, s);
        P(s.Contains("a"), s.Contains("e"), s.ToArray(), s.TryPop(out string? t));
        P("from", new Stack<int>(Upto(4)));
        s.Clear();
        P(s.TryPop(out t), t, s.TryPeek(out t), s.Count);
        M("empty", () => s.Pop());
        M("peek empty", () => s.Peek());

        var l = new LinkedList<int>(new[] { 1, 2, 3 });
        var n = l.Find(2)!;
        l.AddBefore(n, 10);
        l.AddAfter(n, 20);
        l.AddFirst(0);
        l.AddLast(9);
        P("linked", l, l.Count, l.First!.Value);
        P(n.Previous!.Value, n.Next!.Value, l.Last!.Next, l.First.Previous);
        l.Remove(n);
        P(n.List == null, n.Next, l.Remove(3), l.Remove(77));
        l.RemoveFirst();
        l.RemoveLast();
        P("removed", l);
        X("node of none", () => { l.Remove(n); return 0; });
        X("node taken", () => { l.AddLast(l.First!); return 0; });
        l.AddLast(n);
        l.AddLast(1);
        P("back", l, l.FindLast(1) == l.Last, l.Contains(2));
        n.Value = 5;
        P("value", l);
        l.Clear();
        P("clear", l.Count, l.First);
        X("remove empty", () => { l.RemoveFirst(); return 0; });

        var p = new PriorityQueue<string, int>();
        foreach (var (e, k) in new[] { ("c", 3), ("a", 1), ("b", 2), ("a2", 1), ("z", 26), ("c2", 3), ("b2", 2), ("a3", 1) })
            p.Enqueue(e, k);
        P(p.Peek(), p.Count, p.EnqueueDequeue("first", 0), p.EnqueueDequeue("mid", 2));
        string all = "";
        while (p.TryDequeue(out string? e, out int k))
            all += e + k + " ";
        P("priorities", all);
        M("empty", () => p.Dequeue());
        var pq = new PriorityQueue<int, int>(Pairs(200), Comparer<int>.Create((x, y) => y.CompareTo(x)));
        all = "";
        while (pq.Count > 0)
            all += pq.Dequeue() + " ";
        P("heap order", all);
        pq.EnqueueRange(new[] { 1, 2, 3 }, 5);
        pq.EnqueueRange(new[] { (4, 9), (5, 1) });
        P("unordered", pq.UnorderedItems, pq.UnorderedItems.Count);
        P("remove", pq.Remove(2, out int r, out int rp), r, rp);
        P("left", pq.UnorderedItems);
    }

    private static IEnumerable<(int, int)> Pairs(int n)
    {
        var d = new Dice(7);
        for (int i = 0; i < n; i++)
            yield return (i, d.Next(15));
    }

    // ---- 8: sorted dictionary, sorted list, bits, wrappers

    private static void SortedMaps()
    {
        foreach (var d in new IDictionary<string, int>[] { new SortedDictionary<string, int>(new NoCase()), new SortedList<string, int>(new NoCase()) })
        {
            d["pear"] = 1;
            d.Add("Apple", 2);
            d["fig"] = 3;
            d["APPLE"] = 22;
            P("map", d, d.Count, d["apple"]);
            P("keys", d.Keys, d.Keys.Count);
            P("values", d.Values, d.Values.Contains(3));
            X("double", () => { d.Add("FIG", 0); return 0; });
            M("missing", () => d["kiwi"]);
            X("null", () => d[null!]);
            P(d.Remove("pear"), d.Remove("pear"), d.TryGetValue("fig", out int v), v);
            X("while", () => { foreach (var p in d) d["zz"] = 0; return 0; });
            X("fixed", () => { d.Keys.Add("x"); return 0; });
            foreach (DictionaryEntry e in (IDictionary)d)
                P(e.Key, e.Value, ((IDictionary)d)["none"]);
            P(d.Contains(new KeyValuePair<string, int>("fig", 3)), d.Contains(new KeyValuePair<string, int>("fig", 4)), d.IsReadOnly);
            d.Clear();
            P("clear", d, d.Count);
        }
        var l = new SortedList<int, string> { { 5, "five" }, { 1, "one" }, { 3, "three" }, { 9, "nine" } };
        P(l.IndexOfKey(3), l.IndexOfKey(4), l.IndexOfValue("nine"), l.GetKeyAtIndex(0));
        P(l.Keys[2], l.Values[2], l.GetValueAtIndex(1), l.Capacity);
        l.RemoveAt(0);
        l.SetValueAtIndex(0, "THREE");
        P("list", l, l.ContainsValue("one"), l.Keys);
        X("index", () => l.Values[7]);
        M("add", () => { l.Add(5, "x"); return 0; });
        var sd = new SortedDictionary<int, int>();
        var dice = new Dice(5);
        for (int i = 0; i < 800; i++)
        {
            int k = dice.Next(200);
            if (dice.Next(3) == 0)
                sd.Remove(k);
            else
                sd[k] = i;
        }
        long sum = 0;
        foreach (var p in sd)
            sum = sum * 7 + p.Key * 1000 + p.Value;
        P("sorted big", sd.Count, sum);
        P("from", new SortedDictionary<int, string>(new Dictionary<int, string> { [3] = "c", [1] = "a" }), sd.ContainsValue(-1));

        var b = new BitArray(10);
        b[3] = true;
        b.Set(7, true);
        P("bits", b, b.Count, b.Get(3));
        P("or", new BitArray(new[] { true, false, true }).Or(new BitArray(new[] { false, false, true })));
        P("not", new BitArray(new[] { true, false, true }).Not());
        P("xor", new BitArray(new byte[] { 0x0F }).Xor(new BitArray(new byte[] { 0x3C })));
        b.Length = 40;
        b[39] = true;
        var ints = new int[2];
        b.CopyTo(ints, 0);
        P("ints", ints, b.LeftShift(1));
        var bytes = new byte[5];
        b.RightShift(4).CopyTo(bytes, 0);
        P("bytes", bytes, b.HasAnySet(), b.HasAllSet());
        X("bits index", () => b[40]);
        X("bits length", () => b.And(new BitArray(3)));

        var c = new Shouting { "a", "b" };
        c.Insert(1, "x");
        c[0] = "y";
        c.Remove("X!");
        P("collection", c, c.Count, c.Contains("B!"));
        var ro = new ReadOnlyCollection<string>(c);
        c.Add("z");
        P("read only", ro, ro.Count, ro.IndexOf("Z!"));
        X("read only add", () => { ((IList<string>)ro).Add("q"); return 0; });
        P("extensions", new Dictionary<int, int> { [1] = 2 }.GetValueOrDefault(1), new List<int> { 3 }.AsReadOnly()[0]);
    }

    private sealed class Shouting : Collection<string>
    {
        protected override void InsertItem(int index, string item) => base.InsertItem(index, item.ToUpperInvariant() + "!");
        protected override void SetItem(int index, string item) => base.SetItem(index, item + "?");
    }

    // ---- 9: enums and tuples

    [Flags]
    private enum Access { None = 0, Read = 1, Write = 2, Both = 3, Run = 4, All = 0x80 }
    private enum Wide : long { Small = -5, Big = long.MaxValue, Zero = 0 }
    private enum Tiny : sbyte { Minus = -1, One = 1, Uno = 1 }
    private enum Big : ulong { Top = ulong.MaxValue, One = 1 }

    private static void EnumsAndTuples()
    {
        P(Hue.Green, (Hue)77, Hue.Blue.ToString("D"), Hue.Blue.ToString("X"));
        P(Access.Read | Access.Run, Access.Both, Access.None, (Access)8);
        P(Access.Both | Access.Run, (Access)0x85, (Access)0x88, (Access)(-1));
        P(((Access)8).ToString("F"), ((Hue)5).ToString("g"), Access.Run.ToString("x"), ((Tiny)(-1)).ToString("X"));
        P(Wide.Small, Wide.Big, (Wide)12, Wide.Small.ToString("X"));
        P(Tiny.Minus, Tiny.Uno.ToString("d"), Big.Top, Big.Top.ToString("d"));
        M("bad format", () => Hue.Red.ToString("Q"));
        P("names", Enum.GetNames(typeof(Wide)), Enum.GetNames<Hue>());
        P("values", Enum.GetValues<Wide>(), Enum.GetValues<Tiny>());
        P(Enum.GetName(Hue.Green), Enum.GetName(typeof(Hue), 77), Enum.GetName(typeof(Hue), (byte)200));
        P(Enum.IsDefined(Hue.Red), Enum.IsDefined((Hue)3), Enum.IsDefined(typeof(Hue), "Blue"), Enum.IsDefined(typeof(Hue), (byte)5));
        P(Enum.Parse<Hue>("Green"), Enum.Parse<Hue>(" red ", true), Enum.Parse<Access>("Read, Run"), Enum.Parse(typeof(Hue), "200"));
        P(Enum.TryParse("blue", out Hue h), h, Enum.TryParse("blue", true, out h), h);
        P(Enum.TryParse("7", out h), h, Enum.TryParse("300", out h), h);
        P(Enum.TryParse<Hue>(null, out h), Enum.TryParse<Hue>("", out h), Enum.TryParse<Tiny>("-1", out Tiny tiny), tiny);
        M("parse", () => Enum.Parse<Hue>("Mauve"));
        M("parse empty", () => Enum.Parse<Hue>(" "));
        M("parse range", () => Enum.Parse<Hue>("256"));
        X("parse null", () => Enum.Parse<Hue>(null!));
        M("not enum", () => Enum.GetNames(typeof(int)));
        P((Access.Both | Access.Run).HasFlag(Access.Read), Access.Both.HasFlag(Access.Run), Access.Read.HasFlag(Access.None));
        P(Enum.GetUnderlyingType(typeof(Hue)).Name, Enum.GetUnderlyingType(typeof(Wide)).Name, Enum.GetUnderlyingType(typeof(Access)).Name);
        P(Enum.ToObject(typeof(Hue), 5), Enum.ToObject(typeof(Wide), -5L), Enum.Format(typeof(Hue), Hue.Green, "D"));
        P(Sign(Hue.Red.CompareTo(Hue.Green)), Sign(Wide.Small.CompareTo(Wide.Zero)), Sign(Big.Top.CompareTo(Big.One)), Hue.Red.Equals(Hue.Red));
        X("compare other", () => Hue.Red.CompareTo(Access.None));
        object box = Hue.Green;
        P(box.Equals(Hue.Green), box.Equals(5), box is IFormattable, ((IFormattable)box).ToString("D", null));
        P("in text", $"{Hue.Green} {Access.Read | Access.Write | Access.Run,-20}| {Hue.Blue:D} {Hue.Blue:X}");
        Hue? some = Hue.Red;
        P("nullable", some, some.ToString());

        P(Sign((1, "b").CompareTo((1, "a"))), Sign((1, 2, 3).CompareTo((1, 2, 4))), (1, "x").Equals((1, "x")), Sign((3, 1.5).CompareTo((3, 1.5))));
        var tuples = new List<(string Name, int N)> { ("b", 2), ("a", 9), ("b", 1), ("a", 3) };
        tuples.Sort();
        P("tuples", tuples);
        P((1, 2, 3, 4, 5, 6, 7, 8, 9), (1, (2, "x")), ("only", (string?)null));
        P(((IComparable)(1, 2)).CompareTo((1, 1)), ((IComparable)(1, 2)).CompareTo(null), ValueTuple.Create(5));
        X("tuple other", () => ((IComparable)(1, 2)).CompareTo("x"));
#pragma warning disable CS0183   // always true for the C# compiler: the test is that M12AOT agrees
        P(((System.Runtime.CompilerServices.ITuple)(1, "z", 2.5)).Length, ((System.Runtime.CompilerServices.ITuple)(1, "z", 2.5))[1], 'c' is IFormattable);
#pragma warning restore CS0183
    }
}
