namespace M12.CompilerTests;

// Real generics (docs/EN/CompilerFeatures.md, "Generics"): M12AOT specializes
// every instantiation (compiler/M12.AOT/Common/Generics/GenericInstantiator.cs) - a
// closed copy of the type / method per distinct argument list, with every
// signature, field and token substituted - so value-type arguments get their
// real size and every instantiation its own static fields. Groups:
//   1xx  generic classes: reference + value type arguments, own members
//   2xx  generic methods: static, instance, inside generic types, inference
//   3xx  generic interfaces, generic base classes, virtual dispatch
//   4xx  static fields and static constructors per instantiation
//   5xx  constraints: class / struct / new() / base class / interface,
//        constrained calls, default(T), boxing T
//   6xx  generic structs (own)
//   7xx  Nullable<T>                     8xx  Span<T> / ReadOnlySpan<T>
//   9xx  generic delegates + lambdas in generic code, generic virtual methods
// Shared compiler-correctness suite: the host CLR is the oracle; the same
// source compiled by M12AOT runs inside M12 (`test compiler`).

public sealed class GNode
{
    public int V;

    public GNode(int v)
    {
        V = v;
    }
}

public class GBox<T>
{
    private T _value;

    public GBox(T value)
    {
        _value = value;
    }

    public T Get()
    {
        return _value;
    }

    public void Set(T value)
    {
        _value = value;
    }

    public GBox<T> Clone()
    {
        return new GBox<T>(_value);
    }
}

public sealed class GPair<TFirst, TSecond>
{
    public TFirst First;
    public TSecond Second;

    public GPair(TFirst a, TSecond b)
    {
        First = a;
        Second = b;
    }

    public GPair<TSecond, TFirst> Swap()
    {
        return new GPair<TSecond, TFirst>(Second, First);
    }

    public TResult Map<TResult>(System.Func<TFirst, TSecond, TResult> f)
    {
        return f(First, Second);
    }
}

public sealed class GList<T>
{
    private T[] _items;
    private int _count;

    public GList()
    {
        _items = new T[2];
    }

    public int Count
    {
        get { return _count; }
    }

    public void Add(T item)
    {
        if (_count == _items.Length)
        {
            T[] bigger = new T[_items.Length * 2];
            for (int i = 0; i < _count; i++)
                bigger[i] = _items[i];
            _items = bigger;
        }
        _items[_count] = item;
        _count++;
    }

    public T this[int index]
    {
        get
        {
            if (index < 0 || index >= _count)
                throw new System.IndexOutOfRangeException();
            return _items[index];
        }
        set
        {
            _items[index] = value;
        }
    }

    public int IndexOf(T item)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_items[i].Equals(item))
                return i;
        }
        return -1;
    }

    public ref T RefAt(int index)
    {
        return ref _items[index];
    }
}

public interface IGStore<T>
{
    void Put(T v);
    T Take();
    int Size();
}

public sealed class GStack<T> : IGStore<T>
{
    private readonly GList<T> _list = new GList<T>();
    private int _taken;

    public void Put(T v)
    {
        _list.Add(v);
    }

    public T Take()
    {
        _taken++;
        return _list[_list.Count - _taken];
    }

    public int Size()
    {
        return _list.Count - _taken;
    }
}

public class GBase<T>
{
    protected T Held;

    public GBase(T held)
    {
        Held = held;
    }

    public virtual int Score()
    {
        return 1;
    }

    public T Peek()
    {
        return Held;
    }
}

public sealed class GIntChild : GBase<int>
{
    public GIntChild(int v) : base(v)
    {
    }

    public override int Score()
    {
        return Held * 10;
    }
}

public sealed class GChild<T> : GBase<T>
{
    public GChild(T v) : base(v)
    {
    }

    public override int Score()
    {
        return 2;
    }
}

public static class GCounter<T>
{
    public static int Hits;

    public static int Bump()
    {
        Hits++;
        return Hits;
    }
}

public static class GInit<T>
{
    public static int Value = Compute();
    public static int Runs;

    private static int Compute()
    {
        Runs++;
        return 40 + Runs;
    }
}

public interface IGShape
{
    int Area();
}

public struct GSquare : IGShape
{
    public int Side;

    public GSquare(int side)
    {
        Side = side;
    }

    public int Area()
    {
        return Side * Side;
    }

    public void Grow()
    {
        Side = Side + 1;
    }
}

public sealed class GRect : IGShape
{
    public int W;
    public int H;

    public GRect(int w, int h)
    {
        W = w;
        H = h;
    }

    public int Area()
    {
        return W * H;
    }
}

public class GAnimal
{
    public virtual int Legs()
    {
        return 0;
    }
}

public sealed class GDog : GAnimal
{
    public override int Legs()
    {
        return 4;
    }
}

public class GMade
{
    public int Tag = 7;
}

public struct GKv<TK, TV>
{
    public TK Key;
    public TV Value;

    public GKv(TK k, TV v)
    {
        Key = k;
        Value = v;
    }

    public TV GetValue()
    {
        return Value;
    }

    public GKv<TV, TK> Flip()
    {
        return new GKv<TV, TK>(Value, Key);
    }
}

public class GVisitor
{
    public virtual int Visit<T>(T v)
    {
        return 1;
    }
}

public sealed class GVisitor2 : GVisitor
{
    public override int Visit<T>(T v)
    {
        return 2;
    }
}

public static class GenericTest
{
    private static int pass;

    private static void Check(int id, int expected, int actual)
    {
        if (expected != actual)
        {
            CT.FailValues("GenericTest", "check", id, expected, actual);
            pass = 0;
        }
    }

    private static void CheckL(int id, long expected, long actual)
    {
        if (expected != actual)
        {
            CT.FailValues("GenericTest", "check64", id, (int)expected, (int)actual);
            pass = 0;
        }
    }

    public static int Run()
    {
        pass = 1;
        Classes();
        Methods();
        Interfaces();
        Statics();
        Constraints();
        Structs();
        Nullables();
        Spans();
        Delegates();
        return pass;
    }

    // ------------------------------------------------------------ 1xx

    private static void Classes()
    {
        var bi = new GBox<int>(41);
        Check(101, 41, bi.Get());
        bi.Set(42);
        Check(102, 42, bi.Clone().Get());

        var bl = new GBox<long>(1L << 40);
        CheckL(103, 1L << 40, bl.Get());

        var bn = new GBox<GNode>(new GNode(5));
        Check(104, 5, bn.Get().V);
        bn.Set(null);
        Check(105, 1, bn.Get() == null ? 1 : 0);

        var bb = new GBox<byte>(250);
        Check(106, 250, bb.Get());

        var p = new GPair<int, long>(3, 7L << 33);
        var q = p.Swap();
        CheckL(107, 7L << 33, q.First);
        Check(108, 3, q.Second);

        var li = new GList<int>();
        for (int i = 0; i < 9; i++)
            li.Add(i * 3);
        Check(109, 9, li.Count);
        Check(110, 24, li[8]);
        Check(111, 5, li.IndexOf(15));
        Check(112, -1, li.IndexOf(16));
        li[2] = 100;
        Check(113, 100, li[2]);
        li.RefAt(3) = 77;
        Check(114, 77, li[3]);

        var ln = new GList<GNode>();
        var n1 = new GNode(1);
        var n2 = new GNode(2);
        ln.Add(n1);
        ln.Add(n2);
        ln.Add(n1);
        Check(115, 1, ln.IndexOf(n2));
        Check(116, 2, ln[1].V);

        var ll = new GList<long>();
        ll.Add(-5L);
        ll.Add(1L << 50);
        ll.Add(9L);
        CheckL(117, 1L << 50, ll[1]);
        Check(118, 2, ll.IndexOf(9L));

        int caught = 0;
        try
        {
            li[50] = 0;
            int unused = li[60];
            caught = unused;
        }
        catch (System.IndexOutOfRangeException)
        {
            caught = -1;
        }
        Check(119, -1, caught);
    }

    // ------------------------------------------------------------ 2xx

    private static T Identity<T>(T v)
    {
        return v;
    }

    private static void Swap<T>(ref T a, ref T b)
    {
        T t = a;
        a = b;
        b = t;
    }

    private static int CountOf<T>(T[] items, T value)
    {
        int n = 0;
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Equals(value))
                n++;
        }
        return n;
    }

    private static TOut Convert2<TIn, TOut>(TIn v, System.Func<TIn, TOut> f)
    {
        return f(v);
    }

    private static T Last<T>(GList<T> list)
    {
        return list[list.Count - 1];
    }

    private static T[] Fill<T>(T v, int n)
    {
        var a = new T[n];
        for (int i = 0; i < n; i++)
            a[i] = v;
        return a;
    }

    private static void Methods()
    {
        Check(201, 9, Identity(9));
        CheckL(202, -3L << 36, Identity(-3L << 36));
        var node = new GNode(8);
        Check(203, 8, Identity(node).V);

        int x = 1, y = 2;
        Swap(ref x, ref y);
        Check(204, 21, x * 10 + y);
        long lx = 1L << 40, ly = 3;
        Swap(ref lx, ref ly);
        CheckL(205, 3, lx);
        var na = new GNode(1);
        var nb = new GNode(2);
        Swap(ref na, ref nb);
        Check(206, 21, na.V * 10 + nb.V);

        Check(207, 3, CountOf(new int[] { 1, 2, 1, 3, 1 }, 1));
        Check(208, 2, CountOf(new long[] { 5, 1L << 40, 5 }, 5L));
        var gl = new GList<GNode>();
        gl.Add(na);
        Check(209, 2, Last(gl).V);
        Check(210, 12, Convert2(6, v => v * 2));
        CheckL(211, 1L << 33, Convert2<int, long>(1, v => (long)v << 33));

        int[] filled = Fill(7, 4);
        Check(212, 28, filled[0] + filled[1] + filled[2] + filled[3]);
        GSquare[] squares = Fill(new GSquare(3), 3);
        Check(213, 9, squares[2].Area());
        Check(214, 1, Fill(node, 2)[1] == node ? 1 : 0);

        var pair = new GPair<int, int>(6, 7);
        Check(215, 42, pair.Map((a, b) => a * b));
        CheckL(216, 13, pair.Map<long>((a, b) => a + b));
    }

    // ------------------------------------------------------------ 3xx

    private static int Drain<T>(IGStore<T> store)
    {
        int n = 0;
        while (store.Size() > 0)
        {
            store.Take();
            n++;
        }
        return n;
    }

    private static void Interfaces()
    {
        IGStore<int> si = new GStack<int>();
        si.Put(4);
        si.Put(5);
        Check(301, 5, si.Take());
        Check(302, 1, si.Size());
        Check(303, 1, Drain(si));

        IGStore<GNode> sn = new GStack<GNode>();
        sn.Put(new GNode(11));
        sn.Put(new GNode(12));
        Check(304, 12, sn.Take().V);

        IGStore<long> sl = new GStack<long>();
        sl.Put(1L << 45);
        CheckL(305, 1L << 45, sl.Take());

        GBase<int> b1 = new GIntChild(7);
        Check(306, 70, b1.Score());
        Check(307, 7, b1.Peek());
        GBase<int> b2 = new GBase<int>(3);
        Check(308, 1, b2.Score());
        GBase<GNode> b3 = new GChild<GNode>(new GNode(9));
        Check(309, 2, b3.Score());
        Check(310, 9, b3.Peek().V);
        object o = b3;
        Check(311, 1, o is GBase<GNode> ? 1 : 0);
        Check(312, 1, o is GChild<GNode> ? 1 : 0);
        Check(313, 0, o is GChild<int> ? 1 : 0);
        Check(314, 0, o is GBase<int> ? 1 : 0);
        object si2 = si;
        Check(315, 1, si2 is IGStore<int> ? 1 : 0);
        Check(316, 0, si2 is IGStore<GNode> ? 1 : 0);
    }

    // ------------------------------------------------------------ 4xx

    private static void Statics()
    {
        GCounter<int>.Bump();
        GCounter<int>.Bump();
        GCounter<long>.Bump();
        Check(401, 2, GCounter<int>.Hits);
        Check(402, 1, GCounter<long>.Hits);
        Check(403, 0, GCounter<GNode>.Hits);
        Check(404, 41, GInit<int>.Value);
        Check(405, 41, GInit<GNode>.Value);
        Check(406, 1, GInit<int>.Runs);
        Check(407, 1, GInit<GNode>.Runs);
    }

    // ------------------------------------------------------------ 5xx

    private static int TotalArea<T>(T[] shapes) where T : IGShape
    {
        int s = 0;
        for (int i = 0; i < shapes.Length; i++)
            s += shapes[i].Area();
        return s;
    }

    private static int AreaOf<T>(T shape) where T : IGShape
    {
        return shape.Area();
    }

    private static T Make<T>() where T : new()
    {
        return new T();
    }

    private static bool IsNull<T>(T v) where T : class
    {
        return v == null;
    }

    private static bool IsNullAny<T>(T v)
    {
        return v == null;
    }

    private static T Def<T>()
    {
        return default(T);
    }

    private static int LegsOf<T>(T a) where T : GAnimal
    {
        return a.Legs();
    }

    private static int SumStruct<T>(T a, T b) where T : struct, IGShape
    {
        return a.Area() + b.Area();
    }

    private static object BoxIt<T>(T v)
    {
        return v;
    }

    private static int HashOf<T>(T v)
    {
        return v.GetHashCode();
    }

    private static void Constraints()
    {
        var sq = new GSquare[] { new GSquare(2), new GSquare(3) };
        Check(501, 13, TotalArea(sq));
        var rc = new GRect[] { new GRect(2, 5), new GRect(1, 1) };
        Check(502, 11, TotalArea(rc));
        Check(503, 16, AreaOf(new GSquare(4)));
        Check(504, 6, AreaOf(new GRect(2, 3)));
        Check(505, 7, Make<GMade>().Tag);
        Check(506, 0, Make<GSquare>().Side);
        Check(507, 0, Make<int>());
        Check(508, 1, IsNull<GNode>(null) ? 1 : 0);
        Check(509, 0, IsNull(new GNode(1)) ? 1 : 0);
        Check(510, 0, IsNullAny(5) ? 1 : 0);
        Check(511, 1, IsNullAny<GNode>(null) ? 1 : 0);
        Check(512, 0, Def<int>());
        CheckL(513, 0, Def<long>());
        Check(514, 1, Def<GNode>() == null ? 1 : 0);
        Check(515, 0, Def<GSquare>().Side);
        Check(516, 4, LegsOf(new GDog()));
        Check(517, 0, LegsOf(new GAnimal()));
        Check(518, 25, SumStruct(new GSquare(3), new GSquare(4)));
        object bx = BoxIt(77);
        Check(519, 77, (int)bx);
        var nd = new GNode(3);
        Check(520, 1, BoxIt(nd) == (object)nd ? 1 : 0);
        Check(521, 12345, HashOf(12345));
        // a constrained call on a struct mutates the struct in place (no box)
        var sqs = new GSquare[] { new GSquare(1) };
        GrowAll(sqs);
        Check(522, 2, sqs[0].Side);
    }

    private static void GrowAll<T>(T[] items) where T : struct
    {
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i] is GSquare)
            {
                GSquare s = (GSquare)(object)items[i];
                s.Grow();
                items[i] = (T)(object)s;
            }
        }
    }

    // ------------------------------------------------------------ 6xx

    private static void Structs()
    {
        var kv = new GKv<int, long>(3, 1L << 41);
        CheckL(601, 1L << 41, kv.GetValue());
        var fl = kv.Flip();
        Check(602, 3, fl.Value);
        CheckL(603, 1L << 41, fl.Key);
        var kn = new GKv<GNode, int>(new GNode(6), 2);
        Check(604, 6, kn.Key.V);
        var arr = new GKv<int, int>[3];
        arr[1] = new GKv<int, int>(4, 5);
        Check(605, 9, arr[1].Key + arr[1].Value);
        var box = new GBox<GKv<int, long>>(kv);
        CheckL(606, 1L << 41, box.Get().Value);
        var lst = new GList<GKv<long, int>>();
        lst.Add(new GKv<long, int>(1L << 35, 8));
        lst.Add(new GKv<long, int>(2, 9));
        Check(607, 9, lst[1].Value);
        CheckL(608, 1L << 35, lst[0].Key);
    }

    // ------------------------------------------------------------ 7xx

    private static int? Half(int v)
    {
        if ((v & 1) != 0)
            return null;
        return v / 2;
    }

    private static void Nullables()
    {
        int? a = 5;
        int? b = null;
        Check(701, 1, a.HasValue ? 1 : 0);
        Check(702, 0, b.HasValue ? 1 : 0);
        Check(703, 5, a.Value);
        Check(704, 0, b.GetValueOrDefault());
        Check(705, 9, b ?? 9);
        Check(706, 5, a ?? 9);
        int? c = a + 1;
        Check(707, 6, c.Value);
        int? d = a + b;
        Check(708, 0, d.HasValue ? 1 : 0);
        Check(709, 1, a == 5 ? 1 : 0);
        Check(710, 0, b == 5 ? 1 : 0);
        Check(711, 1, b == null ? 1 : 0);
        Check(712, 4, Half(8).Value);
        Check(713, 0, Half(7).HasValue ? 1 : 0);
        object boxedNull = b;
        Check(714, 1, boxedNull == null ? 1 : 0);
        object boxedA = a;
        Check(715, 5, (int)boxedA);
        int? back = (int?)boxedA;
        Check(716, 5, back.Value);
        int? backNull = (int?)boxedNull;
        Check(717, 0, backNull.HasValue ? 1 : 0);
        long? big = 1L << 42;
        CheckL(718, 1L << 42, big.Value);
        int caught = 0;
        try
        {
            caught = b.Value;
        }
        catch (System.InvalidOperationException)
        {
            caught = -1;
        }
        Check(719, -1, caught);
        GSquare? sq = new GSquare(6);
        Check(720, 36, sq.Value.Area());
        Check(721, 7, b.GetValueOrDefault(7));
        var nbox = new GBox<int?>(null);
        Check(722, 0, nbox.Get().HasValue ? 1 : 0);
        nbox.Set(3);
        Check(723, 3, nbox.Get().Value);
    }

    // ------------------------------------------------------------ 8xx

    private static int SumSpan(System.ReadOnlySpan<int> s)
    {
        int t = 0;
        foreach (int v in s)
            t += v;
        return t;
    }

    private static void Spans()
    {
        int[] arr = new int[] { 1, 2, 3, 4, 5 };
        System.Span<int> s = arr;
        Check(801, 5, s.Length);
        s[1] = 20;
        Check(802, 20, arr[1]);
        int sum = 0;
        foreach (int v in s)
            sum += v;
        Check(803, 33, sum);
        System.Span<int> sl = s.Slice(1, 3);
        Check(804, 3, sl.Length);
        Check(805, 20, sl[0]);
        sl[2] = 40;
        Check(806, 40, arr[3]);
        Check(807, 45, SumSpan(s.Slice(3)));
        System.Span<int> st = stackalloc int[4];
        for (int i = 0; i < st.Length; i++)
            st[i] = i * i;
        Check(808, 14, SumSpan(st));
        System.ReadOnlySpan<int> ro = arr;
        Check(809, 3, ro[2]);
        var part = new System.Span<int>(arr, 2, 2);
        Check(810, 43, part[0] + part[1]);
        Check(811, 0, System.Span<int>.Empty.Length);
        Check(812, 1, System.Span<int>.Empty.IsEmpty ? 1 : 0);
        long[] la = new long[] { 1L << 40, 2 };
        System.Span<long> ls = la;
        ls[1] = ls[0] + 1;
        CheckL(813, (1L << 40) + 1, la[1]);
        int caught = 0;
        try
        {
            caught = s[5];
        }
        catch (System.IndexOutOfRangeException)
        {
            caught = -1;
        }
        Check(814, -1, caught);
        s.Fill(2);
        Check(815, 10, SumSpan(s));
        s.Clear();
        Check(816, 0, SumSpan(s));
        int[] copy = new int[] { 9, 8, 7 };
        new System.ReadOnlySpan<int>(copy).CopyTo(s);
        Check(817, 24, SumSpan(s));
        int[] back = s.Slice(0, 2).ToArray();
        Check(818, 17, back[0] + back[1]);
    }

    // ------------------------------------------------------------ 9xx

    private static int Apply<T>(T v, System.Func<T, int> f)
    {
        return f(v);
    }

    private static System.Func<T, T> Twice<T>(System.Func<T, T> f)
    {
        return v => f(f(v));
    }

    private static int CountIf<T>(T[] items, System.Predicate<T> pred)
    {
        int n = 0;
        foreach (T it in items)
        {
            if (pred(it))
                n++;
        }
        return n;
    }

    private static void Delegates()
    {
        Check(901, 6, Apply(3, v => v * 2));
        Check(902, 4, Apply(new GNode(4), n => n.V));
        CheckL(903, 1L << 40, (long)Apply(1L << 40, v => (int)(v >> 40)) << 40);
        int add = 5;
        Check(904, 13, Apply(8, v => v + add));
        var inc2 = Twice<int>(v => v + 1);
        Check(905, 12, inc2(10));
        var dbl2 = Twice<long>(v => v * 2);
        CheckL(906, 4L << 40, dbl2(1L << 40));
        Check(907, 2, CountIf(new int[] { 1, 5, 7, 2 }, v => v > 4));
        GVisitor vis = new GVisitor2();
        Check(908, 2, vis.Visit(3));
        Check(909, 2, vis.Visit(new GNode(1)));
        Check(910, 1, new GVisitor().Visit(1L));
    }
}
