namespace M12.CompilerTests;

// Compiler features added with docs/EN/CompilerFeatures.md - ONLY the new
// ones (the older suites cover the rest). Groups (check numbers):
//   1xx  prefixes (volatile.)                     2xx  ref / out / in, ref returns, ldind/stind.ref
//   3xx  reference arrays, ldelem.i1/i2/u4/i      4xx  ldobj / stobj / sizeof / localloc
//   5xx  checked arithmetic + conv.ovf.*          6xx  non-ASCII literals, 15/16-argument calls
//   7xx  structs: nested, instance methods,       8xx  exceptions: typed / multiple catch, when,
//        constructors, overrides                       runtime + hardware faults as exceptions
//   9xx  isinst / castclass / interfaces          10xx box / unbox / Object methods / Type
//   11xx static constructors (lazy)               12xx delegates (ldftn / ldvirtftn / Invoke)
//   13xx typeof / ldtoken / array initializers    14xx $"..." and String.Concat
// Expected values follow C# semantics; the host CLR is the oracle. Every
// check is self-contained (no output order), and allocation stays small:
// ctest.elf has a 64 KB heap and no GC.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same
// source runs on the host CLR and, compiled by M12AOT, inside M12
// (BIN/CTEST.ELF, `test compiler`; BIN/CTEST0.ELF for `test opt`).

public class FeErr : System.Exception
{
    public int Code;

    public FeErr(int code)
    {
        Code = code;
    }
}

public sealed class FeErrA : FeErr
{
    public FeErrA(int code) : base(code)
    {
    }
}

public sealed class FeErrB : FeErr
{
    public FeErrB(int code) : base(code)
    {
    }
}

public interface IFeShape
{
    int Area();
}

public interface IFeNamed
{
    int Tag();
}

public class FeBox : IFeShape
{
    public int W;
    public int H;

    public FeBox(int w, int h)
    {
        W = w;
        H = h;
    }

    public virtual int Area()
    {
        return W * H;
    }

    public override int GetHashCode()
    {
        return W * 100 + H;
    }

    public override bool Equals(object o)
    {
        FeBox b = o as FeBox;
        if (b == null)
            return false;
        return b.W == W && b.H == H;
    }
}

public sealed class FeSquare : FeBox, IFeNamed
{
    public FeSquare(int s) : base(s, s)
    {
    }

    public override int Area()
    {
        return W * W + 1;
    }

    public int Tag()
    {
        return 77;
    }
}

public sealed class FeDisp : System.IDisposable
{
    public static int Disposed;

    public void Dispose()
    {
        Disposed = Disposed + 1;
    }
}

public sealed class FeNode
{
    public int V;
    public FeNode Next;

    public FeNode(int v)
    {
        V = v;
    }
}

public struct FeVec
{
    public int X;
    public int Y;

    public FeVec(int x, int y)
    {
        X = x;
        Y = y;
    }

    public int Dot(FeVec o)
    {
        return X * o.X + Y * o.Y;
    }

    public void Scale(int k)
    {
        X = X * k;
        Y = Y * k;
    }

    public override int GetHashCode()
    {
        return X * 1000 + Y;
    }

    public override string ToString()
    {
        return "vec";
    }
}

public struct FeLine
{
    public FeVec A;
    public FeVec B;
    public long Id;

    public FeLine(FeVec a, FeVec b, long id)
    {
        A = a;
        B = b;
        Id = id;
    }

    public int Len2()
    {
        int dx = B.X - A.X;
        int dy = B.Y - A.Y;
        return dx * dx + dy * dy;
    }

    public FeLine Shifted(int d)
    {
        return new FeLine(new FeVec(A.X + d, A.Y + d), new FeVec(B.X + d, B.Y + d), Id + d);
    }
}

public sealed class FeHolder
{
    public FeLine Line;
    public int X;
    public volatile int Flag;
    public static volatile int SFlag;
}

public static class FeInitLog
{
    public static int Count;
}

public static class FeLazy
{
    public static int Value = Compute();
    public static readonly int[] Primes = { 2, 3, 5, 7, 11, 13 };

    private static int Compute()
    {
        FeInitLog.Count = FeInitLog.Count + 1;
        return 42;
    }
}

public static class FePrecise
{
    public static int Hits;

    static FePrecise()
    {
        Hits = 100;
        FeInitLog.Count = FeInitLog.Count + 10;
    }

    public static int Get()
    {
        return Hits;
    }
}

public delegate int FeBinOp(int a, int b);
public delegate long FeWide(long a, int b, long c, int d, long e, int f);

public class FeAdder
{
    public int Bias;

    public int Add(int a, int b)
    {
        return a + b + Bias;
    }

    public virtual int Twice(int a, int b)
    {
        return 2 * (a + b);
    }
}

public static class CompilerFeatureTest
{
    private static int pass;

    private static void Check(int id, int expected, int actual)
    {
        if (expected != actual)
        {
            CT.FailValues("CompilerFeatureTest", "check", id, expected, actual);
            pass = 0;
        }
    }

    public static int Run()
    {
        pass = 1;
        Prefixes();
        Refs();
        RefArrays();
        TypedMemory();
        Checked();
        StringsAndArgs();
        Structs();
        Exceptions();
        Casts();
        Boxing();
        StaticCtors();
        Delegates();
        Tokens();
        Interpolation();
        return pass;
    }

    // ---------------------------------------------------------------- 1xx
    private static void Prefixes()
    {
        var h = new FeHolder();
        h.Flag = 5;
        FeHolder.SFlag = 9;
        Check(101, 5, h.Flag);
        Check(102, 9, FeHolder.SFlag);
        h.Flag = h.Flag + FeHolder.SFlag;
        Check(103, 14, h.Flag);
    }

    // ---------------------------------------------------------------- 2xx
    private static void Bump(ref int x, int by)
    {
        x = x + by;
    }

    private static int TryHalf(int v, out int half)
    {
        half = v / 2;
        return v % 2;
    }

    private static void SetLong(out long v)
    {
        v = -1234567890123L;
    }

    private static int AreaOf(in FeLine l)
    {
        return l.Len2() + (int)l.Id;
    }

    private static ref int Pick(int[] a, int i)
    {
        return ref a[i];
    }

    private static void Renew(ref FeNode n, int v)
    {
        FeNode old = n;
        n = new FeNode(v);
        n.Next = old;
    }

    private static void SwapRefs(ref FeNode a, ref FeNode b)
    {
        FeNode t = a;
        a = b;
        b = t;
    }

    private static void Refs()
    {
        int x = 10;
        Bump(ref x, 5);
        Bump(ref x, -3);
        Check(201, 12, x);

        int r = TryHalf(9, out int h);
        Check(202, 1, r);
        Check(203, 4, h);

        SetLong(out long lv);
        Check(204, -1234567890, (int)(lv / 1000));

        var line = new FeLine(new FeVec(1, 2), new FeVec(4, 6), 7);
        Check(205, 32, AreaOf(in line));

        int[] arr = new int[4];
        Pick(arr, 2) = 33;
        ref int slot = ref Pick(arr, 3);
        slot = 44;
        slot = slot + 1;
        Check(206, 33, arr[2]);
        Check(207, 45, arr[3]);

        var holder = new FeHolder();
        Bump(ref holder.X, 7);
        Bump(ref holder.X, 7);
        Check(208, 14, holder.X);

        FeNode n = new FeNode(1);
        Renew(ref n, 2);
        Check(209, 2, n.V);
        Check(210, 1, n.Next.V);

        FeNode p = new FeNode(3);
        FeNode q = new FeNode(4);
        SwapRefs(ref p, ref q);
        Check(211, 4, p.V);
        Check(212, 3, q.V);
    }

    // ---------------------------------------------------------------- 3xx
    private static void RefArrays()
    {
        FeNode[] nodes = new FeNode[5];
        for (int i = 0; i < nodes.Length; i++)
            nodes[i] = new FeNode(i * 3);
        int sum = 0;
        for (int i = 0; i < nodes.Length; i++)
            sum = sum + nodes[i].V;
        Check(301, 30, sum);
        nodes[1] = nodes[4];
        nodes[4] = null;
        Check(302, 12, nodes[1].V);
        Check(303, 1, nodes[4] == null ? 1 : 0);

        IFeShape[] shapes = new IFeShape[2];
        shapes[0] = new FeBox(2, 3);
        shapes[1] = new FeSquare(4);
        Check(304, 6 + 17, shapes[0].Area() + shapes[1].Area());

        object[] objs = new object[3];
        objs[0] = new FeNode(8);
        objs[1] = 99;
        objs[2] = shapes[0];
        Check(305, 8, ((FeNode)objs[0]).V);
        Check(306, 99, (int)objs[1]);

        sbyte[] sb = new sbyte[3];
        sb[0] = -5;
        sb[1] = 127;
        sb[2] = -128;
        Check(307, -6, sb[0] + sb[1] + sb[2]);

        short[] sh = new short[2];
        sh[0] = -30000;
        sh[1] = 1234;
        Check(308, -28766, sh[0] + sh[1]);

        uint[] ua = new uint[2];
        ua[0] = 0xFFFFFFF0u;
        ua[1] = 0x10u;
        Check(309, 0, (int)(ua[0] + ua[1]));
        Check(310, 1, ua[0] > ua[1] ? 1 : 0);

        nint[] na = new nint[3];
        na[0] = 5;
        na[1] = -7;
        na[2] = na[0] * na[1];
        Check(311, -35, (int)na[2]);
    }

    // ---------------------------------------------------------------- 4xx
    private static FeLine CopyThrough(ref FeLine src)
    {
        FeLine copy = src;
        src.Id = 999;
        return copy;
    }

    private static void StoreThrough(ref FeVec dst, FeVec v)
    {
        dst = v;
    }

    private static unsafe int StackSum(int n)
    {
        int* p = stackalloc int[n];
        for (int i = 0; i < n; i++)
            p[i] = i * i;
        int s = 0;
        for (int i = 0; i < n; i++)
            s = s + p[i];
        return s;
    }

    private static unsafe int StackBytes()
    {
        byte* b = stackalloc byte[37];
        int zeros = 0;
        for (int i = 0; i < 37; i++)
            if (b[i] == 0)
                zeros = zeros + 1;
        b[36] = 200;
        return zeros * 1000 + b[36];
    }

    private static unsafe int NativeInd()
    {
        nint v = 40;
        nint* p = &v;
        *p = *p + 2;
        return (int)v;
    }

    private static unsafe void TypedMemory()
    {
        var a = new FeLine(new FeVec(1, 1), new FeVec(2, 2), 5);
        FeLine c = CopyThrough(ref a);
        Check(401, 5, (int)c.Id);
        Check(402, 999, (int)a.Id);

        FeVec v = new FeVec(0, 0);
        StoreThrough(ref v, new FeVec(6, 7));
        Check(403, 67, v.X * 10 + v.Y);

        Check(404, 8, sizeof(FeVec));
        Check(405, 24, sizeof(FeLine));

        Check(406, 285, StackSum(10));
        Check(407, 37200, StackBytes());
        Check(408, 1254, StackSum(16) + StackSum(4));
        Check(409, 42, NativeInd());
    }

    // ---------------------------------------------------------------- 5xx
    private static int AddChecked(int a, int b)
    {
        return checked(a + b);
    }

    private static long MulChecked(long a, long b)
    {
        return checked(a * b);
    }

    private static uint SubChecked(uint a, uint b)
    {
        return checked(a - b);
    }

    private static ulong AddCheckedU(ulong a, ulong b)
    {
        return checked(a + b);
    }

    private static int Overflows(int which, int v)
    {
        try
        {
            if (which == 0) return checked((byte)v);
            if (which == 1) return checked((sbyte)v);
            if (which == 2) return checked((ushort)v);
            if (which == 3) return checked((short)v);
            if (which == 4) return (int)checked((uint)v);
            if (which == 5) return checked((int)(uint)v);
            return -1;
        }
        catch (System.OverflowException)
        {
            return -999;
        }
    }

    private static int LongToInt(long v)
    {
        try
        {
            return checked((int)v);
        }
        catch (System.OverflowException)
        {
            return -999;
        }
    }

    private static int ULongFromLong(long v)
    {
        try
        {
            return (int)checked((ulong)v);
        }
        catch (System.OverflowException)
        {
            return -999;
        }
    }

    private static void Checked()
    {
        Check(501, 7, AddChecked(3, 4));
        int got = 0;
        try
        {
            got = AddChecked(int.MaxValue, 1);
        }
        catch (System.OverflowException)
        {
            got = -1;
        }
        Check(502, -1, got);
        try
        {
            got = AddChecked(int.MinValue, -1);
        }
        catch (System.OverflowException)
        {
            got = -2;
        }
        Check(503, -2, got);

        Check(504, 600, (int)MulChecked(20, 30));
        long big = 0;
        try
        {
            big = MulChecked(0x100000000L, 0x100000000L);
        }
        catch (System.OverflowException)
        {
            big = -3;
        }
        Check(505, -3, (int)big);

        Check(506, 5, (int)SubChecked(8, 3));
        uint u = 1;
        try
        {
            u = SubChecked(3, 8);
        }
        catch (System.OverflowException)
        {
            u = 77;
        }
        Check(507, 77, (int)u);

        ulong ul = 0;
        try
        {
            ul = AddCheckedU(0xFFFFFFFFFFFFFFFFUL, 1);
        }
        catch (System.OverflowException)
        {
            ul = 88;
        }
        Check(508, 88, (int)ul);
        Check(509, 10, (int)AddCheckedU(4, 6));

        Check(510, 255, Overflows(0, 255));
        Check(511, -999, Overflows(0, 256));
        Check(512, -999, Overflows(0, -1));
        Check(513, -128, Overflows(1, -128));
        Check(514, -999, Overflows(1, 128));
        Check(515, 65535, Overflows(2, 65535));
        Check(516, -999, Overflows(2, 65536));
        Check(517, -32768, Overflows(3, -32768));
        Check(518, -999, Overflows(3, 32768));
        Check(519, -999, Overflows(4, -1));
        Check(520, 12, Overflows(4, 12));
        Check(521, -999, Overflows(5, -1));
        Check(522, 2147483647, Overflows(5, 2147483647));

        Check(523, -5, LongToInt(-5));
        Check(524, -999, LongToInt(0x80000000L));
        Check(525, -999, LongToInt(-0x80000001L));
        Check(526, -2147483648, LongToInt(-0x80000000L));
        Check(527, -999, ULongFromLong(-1));
        Check(528, 9, ULongFromLong(9));
    }

    // ---------------------------------------------------------------- 6xx
    private static int Sum15(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7,
        int a8, int a9, int a10, int a11, int a12, int a13, int a14)
    {
        return a0 + 2 * a1 + 3 * a2 + 4 * a3 + 5 * a4 + 6 * a5 + 7 * a6 + 8 * a7
            + 9 * a8 + 10 * a9 + 11 * a10 + 12 * a11 + 13 * a12 + 14 * a13 + 15 * a14;
    }

    private sealed class Wide16
    {
        public long Total;

        public Wide16(long a0, int a1, long a2, int a3, long a4, int a5, long a6, int a7,
            long a8, int a9, long a10, int a11, long a12, int a13, long a14)
        {
            Total = a0 - a1 + a2 - a3 + a4 - a5 + a6 - a7 + a8 - a9 + a10 - a11 + a12 - a13 + a14;
        }

        public long Mix(long b0, int b1, long b2, int b3, long b4, int b5, long b6, int b7,
            long b8, int b9, long b10, int b11, long b12, int b13, long b14)
        {
            return Total * 1000 + b0 + b1 * 2 + b2 * 3 + b3 * 4 + b4 * 5 + b5 * 6 + b6 * 7 + b7 * 8
                + b8 * 9 + b9 * 10 + b10 * 11 + b11 * 12 + b12 * 13 + b13 * 14 + b14 * 15;
        }
    }

    private static void StringsAndArgs()
    {
        string fa = "سلام دنیا";
        string mixed = "M12 - تست";
        Check(601, CT.Text("???? ????"), CT.Text(fa));
        Check(602, CT.Text("M12 - ???"), CT.Text(mixed));
        Check(603, 120, Sum15(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1));
        Check(604, 680, Sum15(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) + Sum15(15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1));
        var w = new Wide16(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);
        Check(605, 8, (int)w.Total);
        Check(606, 9240, (int)w.Mix(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15));
    }

    // ---------------------------------------------------------------- 7xx
    private static FeVec MakeVec(int a)
    {
        return new FeVec(a, a + 1);
    }

    private static int DotOf(FeVec a, FeVec b)
    {
        return a.Dot(b);
    }

    // A struct value loaded, then its place written before the value is
    // used: the value must not change (Roslyn may drop the temp local).
    private static FeLine aliasStatic;

    private static long Keep(FeLine l, long dummy)
    {
        return l.Id;
    }

    private static long AliasLocal()
    {
        var a = new FeLine(new FeVec(1, 2), new FeVec(3, 4), 7);
        FeLine c = a;
        a.Id = 99;
        return Keep(c, a.Id);
    }

    private static long AliasArg(FeLine a)
    {
        FeLine c = a;
        a.Id = 98;
        return Keep(c, a.Id);
    }

    private static long AliasField()
    {
        var h = new FeHolder();
        h.Line = new FeLine(new FeVec(0, 0), new FeVec(1, 1), 11);
        FeLine c = h.Line;
        h.Line.Id = 97;
        return Keep(c, h.Line.Id);
    }

    private static long AliasStatic()
    {
        aliasStatic = new FeLine(new FeVec(0, 0), new FeVec(1, 1), 21);
        FeLine c = aliasStatic;
        aliasStatic.Id = 96;
        return Keep(c, aliasStatic.Id);
    }

    private static long AliasElem()
    {
        var arr = new FeLine[2];
        arr[1] = new FeLine(new FeVec(0, 0), new FeVec(1, 1), 31);
        FeLine c = arr[1];
        arr[1].Id = 95;
        return Keep(c, arr[1].Id);
    }

    private static void Structs()
    {
        FeVec v = new FeVec(3, 4);
        Check(701, 25, v.Dot(v));
        v.Scale(2);
        Check(702, 68, v.X * 10 + v.Y);
        Check(703, 6008, v.GetHashCode());
        Check(704, CT.Text("vec"), CT.Text(v.ToString()));
        Check(705, 1 * 5 + 2 * 6, DotOf(MakeVec(1), new FeVec(5, 6)));

        FeLine l = new FeLine(new FeVec(0, 0), new FeVec(3, 4), 10);
        Check(706, 25, l.Len2());
        FeLine s = l.Shifted(5);
        Check(707, 25, s.Len2());
        Check(708, 15, (int)s.Id);
        Check(709, 5, s.A.X);
        Check(710, 9, s.B.Y);

        var holder = new FeHolder();
        holder.Line = s;
        holder.Line.A.Scale(3);
        Check(711, 15, holder.Line.A.X);
        Check(712, (9 - 15) * (9 - 15) + (8 - 15) * (8 - 15), holder.Line.Len2());

        FeLine[] lines = new FeLine[2];
        lines[1] = l;
        lines[1].B.Scale(2);
        Check(713, 100, lines[1].Len2());

        object boxed = new FeVec(7, 8);
        Check(714, 7008, boxed.GetHashCode());
        Check(715, CT.Text("vec"), CT.Text(boxed.ToString()));
        FeVec back = (FeVec)boxed;
        Check(716, 78, back.X * 10 + back.Y);
        Check(717, 1, boxed.Equals(new FeVec(7, 8)) ? 1 : 0);
        Check(718, 0, boxed.Equals(new FeVec(8, 7)) ? 1 : 0);
        Check(719, 7, (int)AliasLocal());
        Check(720, 3, (int)AliasArg(new FeLine(new FeVec(1, 1), new FeVec(2, 2), 3)));
        Check(721, 11, (int)AliasField());
        Check(722, 21, (int)AliasStatic());
        Check(723, 31, (int)AliasElem());
    }

    // ---------------------------------------------------------------- 8xx
    private static void Throw(int k)
    {
        if (k == 1) throw new FeErrA(10);
        if (k == 2) throw new FeErrB(20);
        if (k == 3) throw new FeErr(30);
        if (k == 4) throw new System.InvalidOperationException();
    }

    private static int Classify(int k)
    {
        try
        {
            Throw(k);
            return 0;
        }
        catch (FeErrA e)
        {
            return 100 + e.Code;
        }
        catch (FeErrB e)
        {
            return 200 + e.Code;
        }
        catch (FeErr e)
        {
            return 300 + e.Code;
        }
        catch (System.Exception)
        {
            return 400;
        }
    }

    private static int Filtered(int k, int want)
    {
        try
        {
            Throw(k);
            return 0;
        }
        catch (FeErr e) when (e.Code == want)
        {
            return 1;
        }
        catch (FeErr)
        {
            return 2;
        }
    }

    private static int log;

    private static int Nested(int k)
    {
        log = 0;
        try
        {
            try
            {
                Throw(k);
            }
            catch (FeErrA)
            {
                log = log * 10 + 1;
            }
            finally
            {
                log = log * 10 + 2;
            }
        }
        catch (FeErrB)
        {
            log = log * 10 + 3;
        }
        return log;
    }

    private static int Rethrown(int k)
    {
        try
        {
            try
            {
                Throw(k);
            }
            catch (FeErrA)
            {
                throw;
            }
        }
        catch (FeErr e)
        {
            return e.Code;
        }
        return -1;
    }

    private static int Divide(int a, int b)
    {
        return a / b;
    }

    private static int ReadX(FeHolder h)
    {
        return h.X;
    }

    private static int CallArea(IFeShape s)
    {
        return s.Area();
    }

    private static int RuntimeKind(int k)
    {
        int[] small = new int[2];
        object o = new FeNode(1);
        try
        {
            if (k == 0) return small[k + 2];
            if (k == 1) return CallArea(null);
            if (k == 2) return ((FeBox)o).W;
            if (k == 3) return Divide(7, k - 3);
            if (k == 4) return ReadX(null);
            return 0;
        }
        catch (System.IndexOutOfRangeException)
        {
            return 1;
        }
        catch (System.NullReferenceException)
        {
            return 2;
        }
        catch (System.InvalidCastException)
        {
            return 3;
        }
        catch (System.DivideByZeroException)
        {
            return 4;
        }
    }

    private static int Disposing()
    {
        FeDisp.Disposed = 0;
        using (var d = new FeDisp())
        {
            FeDisp.Disposed = FeDisp.Disposed + 10;
        }
        try
        {
            using (var d2 = new FeDisp())
            {
                Throw(1);
            }
        }
        catch (FeErrA)
        {
            FeDisp.Disposed = FeDisp.Disposed + 100;
        }
        return FeDisp.Disposed;
    }

    private static void Exceptions()
    {
        Check(801, 110, Classify(1));
        Check(802, 220, Classify(2));
        Check(803, 330, Classify(3));
        Check(804, 400, Classify(4));
        Check(805, 0, Classify(0));
        Check(806, 1, Filtered(2, 20));
        Check(807, 2, Filtered(2, 21));
        Check(808, 1, Filtered(3, 30));
        Check(809, 12, Nested(1));
        Check(810, 23, Nested(2));
        Check(811, 2, Nested(0));
        Check(812, 10, Rethrown(1));
        Check(813, 20, Rethrown(2));
        Check(814, 1, RuntimeKind(0));
        Check(815, 2, RuntimeKind(1));
        Check(816, 3, RuntimeKind(2));
        Check(817, 4, RuntimeKind(3));
        Check(818, 2, RuntimeKind(4));
        Check(819, 112, Disposing());
        Check(820, 7, Divide(14, 2));
    }

    // ---------------------------------------------------------------- 9xx
    private static void Casts()
    {
        object b = new FeBox(2, 5);
        object s = new FeSquare(3);
        object n = new FeNode(1);
        object nothing = null;
        Check(901, 1, b is FeBox ? 1 : 0);
        Check(902, 0, b is FeSquare ? 1 : 0);
        Check(903, 1, s is FeBox ? 1 : 0);
        Check(904, 1, s is IFeShape ? 1 : 0);
        Check(905, 1, s is IFeNamed ? 1 : 0);
        Check(906, 0, b is IFeNamed ? 1 : 0);
        Check(907, 0, n is IFeShape ? 1 : 0);
        Check(908, 0, nothing is FeBox ? 1 : 0);
        Check(909, 1, (n as FeBox) == null ? 1 : 0);
        Check(910, 10, ((FeBox)b).Area());
        Check(911, 10, ((IFeShape)s).Area());
        Check(912, 77, ((IFeNamed)s).Tag());
        if (s is FeSquare sq)
            Check(913, 3, sq.W);
        else
            Check(913, 3, -1);
        int caught = 0;
        try
        {
            IFeNamed bad = (IFeNamed)b;
            caught = bad.Tag();
        }
        catch (System.InvalidCastException)
        {
            caught = -1;
        }
        Check(914, -1, caught);
        Check(915, 1, (FeBox)nothing == null ? 1 : 0);
        Check(916, 1, b is object ? 1 : 0);
        Check(917, 1, b.Equals(new FeBox(2, 5)) ? 1 : 0);
        Check(918, 205, b.GetHashCode());
    }

    // --------------------------------------------------------------- 10xx
    private static object BoxLong(long v)
    {
        return v;
    }

    private static void Boxing()
    {
        object i = 42;
        Check(1001, 42, (int)i);
        Check(1002, 1, i is int ? 1 : 0);
        Check(1003, 0, i is long ? 1 : 0);
        Check(1004, 42, i.GetHashCode());
        Check(1005, 1, i.Equals(42) ? 1 : 0);
        Check(1006, 0, i.Equals(43) ? 1 : 0);
        Check(1007, CT.Text("42"), CT.Text(i.ToString()));
        object l = BoxLong(-5000000000L);
        Check(1008, unchecked((int)-5000000000L ^ (int)(-5000000000L >> 32)), l.GetHashCode());
        Check(1009, CT.Text("-5000000000"), CT.Text(l.ToString()));
        int caught = 0;
        try
        {
            caught = (int)l;
        }
        catch (System.InvalidCastException)
        {
            caught = -1;
        }
        Check(1010, -1, caught);
        object c = 'A';
        Check(1011, 65 | (65 << 16), c.GetHashCode());
        object t = true;
        Check(1012, 1, t.GetHashCode());
        Check(1013, CT.Text("True"), CT.Text(t.ToString()));
        object sb = (short)-2;
        Check(1014, -2, sb.GetHashCode());

        int x = -123;
        Check(1015, CT.Text("-123"), CT.Text(x.ToString()));
        long big = long.MinValue;
        Check(1016, CT.Text("-9223372036854775808"), CT.Text(big.ToString()));
        uint um = uint.MaxValue;
        Check(1017, CT.Text("4294967295"), CT.Text(um.ToString()));
        ulong ux = ulong.MaxValue;
        Check(1018, CT.Text("18446744073709551615"), CT.Text(ux.ToString()));
        byte by = 7;
        Check(1019, CT.Text("7"), CT.Text(by.ToString()));
        Check(1020, 1, x.Equals(-123) ? 1 : 0);
        Check(1021, 99, 99.GetHashCode());

        object node = new FeNode(3);
        Check(1022, CT.Text("M12.CompilerTests.FeNode"), CT.Text(node.ToString()));
        Check(1023, 1, node.GetType() == typeof(FeNode) ? 1 : 0);
        Check(1024, 0, node.GetType() == typeof(FeBox) ? 1 : 0);
        Check(1025, CT.Text("FeNode"), CT.Text(node.GetType().Name));
        Check(1026, 1, object.ReferenceEquals(node, node) ? 1 : 0);
        Check(1027, 0, object.ReferenceEquals(node, new FeNode(3)) ? 1 : 0);
        Check(1028, 1, i.GetType() == typeof(int) ? 1 : 0);
    }

    // --------------------------------------------------------------- 11xx
    private static void StaticCtors()
    {
        Check(1101, 42, FeLazy.Value);
        Check(1102, 41, FeLazy.Primes[0] + FeLazy.Primes[1] + FeLazy.Primes[2] + FeLazy.Primes[3] + FeLazy.Primes[4] + FeLazy.Primes[5]);
        Check(1103, 100, FePrecise.Get());
        FePrecise.Hits = FePrecise.Hits + 1;
        Check(1104, 101, FePrecise.Get());
        Check(1105, 42, FeLazy.Value);
        Check(1106, 11, FeInitLog.Count);
    }

    // --------------------------------------------------------------- 12xx
    private static int Mul(int a, int b)
    {
        return a * b;
    }

    private static long WideMix(long a, int b, long c, int d, long e, int f)
    {
        return a * 100000 + b * 10000 + c * 1000 + d * 100 + e * 10 + f;
    }

    private static int Apply(FeBinOp op, int a, int b)
    {
        return op(a, b);
    }

    private static int counter;

    private static void Delegates()
    {
        FeBinOp m = Mul;
        Check(1201, 42, m(6, 7));
        var adder = new FeAdder();
        adder.Bias = 100;
        FeBinOp a = adder.Add;
        Check(1202, 105, a(2, 3));
        adder.Bias = 1;
        Check(1203, 6, Apply(a, 2, 3));
        FeBinOp tw = adder.Twice;
        Check(1204, 10, tw(2, 3));

        System.Func<int, int> sq = v => v * v;
        Check(1205, 81, sq(9));
        int captured = 5;
        System.Func<int, int> plus = v => v + captured;
        captured = 7;
        Check(1206, 10, plus(3));
        counter = 0;
        System.Action bump = () => counter = counter + 3;
        bump();
        bump();
        Check(1207, 6, counter);

        FeWide w = WideMix;
        Check(1208, 123456, (int)w(1, 2, 3, 4, 5, 6));
        System.Func<long, int, long, int, long, int, long> wf = WideMix;
        Check(1209, 654321, (int)wf(6, 5, 4, 3, 2, 1));

        FeBinOp none = null;
        int caught = 0;
        try
        {
            caught = none(1, 2);
        }
        catch (System.NullReferenceException)
        {
            caught = -1;
        }
        Check(1210, -1, caught);
        Check(1211, 1, Apply((x, y) => x - y, 3, 2));
    }

    // --------------------------------------------------------------- 13xx
    private static void Tokens()
    {
        Check(1301, 1, typeof(FeBox) == typeof(FeBox) ? 1 : 0);
        Check(1302, 0, typeof(FeBox) == typeof(FeSquare) ? 1 : 0);
        Check(1303, CT.Text("FeSquare"), CT.Text(typeof(FeSquare).Name));
        Check(1304, CT.Text("M12.CompilerTests.FeErrA"), CT.Text(typeof(FeErrA).FullName));
        int[] t = { 3, 1, 4, 1, 5, 9, 2, 6, 5, 3 };
        int s = 0;
        for (int i = 0; i < t.Length; i++)
            s = s * 3 + t[i];
        Check(1305, 77157, s);
        byte[] b = { 1, 2, 3, 250, 251, 252, 7, 8, 9, 10, 11 };
        int bs = 0;
        foreach (byte x in b)
            bs = bs + x;
        Check(1306, 804, bs);
        long[] ls = { -1L, 0x123456789AL, 42L };
        Check(1307, 0x12345678 + 41, (int)(ls[1] >> 8) + (int)(ls[0] + ls[2]));
    }

    // --------------------------------------------------------------- 14xx
    // $"..." (Platform.CoreLib's DefaultInterpolatedStringHandler) and
    // String.Concat (`a + b`, and $"..." whose holes are all strings)
    private static void Interpolation()
    {
        int waited = 42;
        Check(1401, CT.Text(" worker: waited=42"), CT.Text($" worker: waited={waited}"));
        int neg = -17;
        long big = 1234567890123L;
        Check(1402, CT.Text("a-17b1234567890123c"), CT.Text($"a{neg}b{big}c"));
        int ff = 255;
        int m1 = -1;
        long lm1 = -1L;
        Check(1403, CT.Text("000000FF|ff|FFFFFFFF|ffffffffffffffff"), CT.Text($"{ff:X8}|{ff:x}|{m1:X}|{lm1:x}"));
        short sm = -2;
        Check(1404, CT.Text("FFFE|-00042|7"), CT.Text($"{sm:X}|{-42:D5}|{7:D}"));
        int n = 42;
        Check(1405, CT.Text("[   42][42   ][  0x2A]"), CT.Text($"[{n,5}][{n,-5}][  0x{n:X}]"));
        Check(1406, CT.Text("[   2A]"), CT.Text($"[{n,5:X}]"));
        bool t = true;
        char c = 'q';
        uint u = 4000000000;
        Check(1407, CT.Text("True q 4000000000"), CT.Text($"{t} {c} {u}"));
        FeBox box = null;
        object o = 5;
        Check(1408, CT.Text("<><5>"), CT.Text($"<{box}><{o}>"));
        string s1 = "ab";
        string s2 = null;
        string s3 = "cd";
        Check(1409, CT.Text("ab-cd"), CT.Text(s1 + "-" + s3));
        Check(1410, CT.Text("[]cd"), CT.Text($"[{s2}]{s3}"));       // 4 strings: Concat
        Check(1411, CT.Text("abcd"), CT.Text(s1 + s3));
        Check(1412, CT.Text("x=ab, n=42"), CT.Text($"x={s1}, n={n}"));
    }
}
