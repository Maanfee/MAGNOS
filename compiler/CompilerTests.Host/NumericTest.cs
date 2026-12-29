namespace M12.CompilerTests;

/// <summary>
/// float / double (SSE2), the integer edge cases (MinValue / -1, division
/// by zero, unsigned compares, narrow conversions), function pointers
/// (ldftn + calli) and struct layout / nesting with float fields. Every
/// expected value is what the CLR computes (layer 1 checks them there);
/// floats are compared by their exact IEEE bits.
///   14xx float / double     15xx integers     16xx calli     17xx structs
/// </summary>
public static unsafe class NumericTest
{
    private static int pass;

    private static void Check(int id, long expected, long actual)
    {
        if (expected != actual)
        {
            CT.FailValues("NumericTest", "check", id, (int)expected, (int)actual);
            pass = 0;
        }
    }

    private static long Bits(double d) { return *(long*)&d; }
    private static int BitsF(float f) { return *(int*)&f; }

    public static int Run()
    {
        pass = 1;
        Floats();
        FloatConversions();
        FloatStorage();
        Integers();
        FunctionPointers();
        Layout();
        return pass;
    }

    // ---------------------------------------------------------------- 14xx
    private static double Half(double x) { return x / 2.0; }
    private static float Scale(float x, float k) { return x * k; }
    private static double Sum6(double a, double b, double c, double d, double e, double f) { return a + b * 2 + c * 3 + d * 4 + e * 5 + f * 6; }

    private static int Lt(double a, double b) { if (a < b) return 1; return 0; }
    private static int Gt(double a, double b) { if (a > b) return 1; return 0; }
    private static int Le(double a, double b) { if (a <= b) return 1; return 0; }
    private static int Ge(double a, double b) { if (a >= b) return 1; return 0; }
    private static int Eq(double a, double b) { if (a == b) return 1; return 0; }
    private static int Ne(double a, double b) { if (a != b) return 1; return 0; }
    private static int NotLe(double a, double b) { return !(a <= b) ? 1 : 0; }
    private static int NotGe(float a, float b) { return !(a >= b) ? 1 : 0; }
    private static bool LtB(float a, float b) { return a < b; }

    private static double Pick(bool c) { return c ? 1.5 : 2.5; }

    private static double Newton(double v)
    {
        double x = v;
        int i = 0;
        while (i < 20)
        {
            x = (x + v / x) / 2.0;
            i = i + 1;
        }
        return x;
    }

    private static void Floats()
    {
        double a = 0.1, b = 0.2;
        Check(1401, 0x3FD3333333333334, Bits(a + b));
        Check(1402, BitsF(3.375f), BitsF(Scale(1.5f, 2.25f)));
        double zero = 0.0;
        Check(1403, 0x7FF0000000000000, Bits(1.0 / zero));
        Check(1404, unchecked((long)0xFFF0000000000000), Bits(-1.0 / zero));
        double nan = zero / zero;
        Check(1405, 1, Ne(nan, nan));
        Check(1406, 0, Eq(nan, nan));
        Check(1407, 0, Lt(nan, 1.0) + Gt(nan, 1.0) + Le(nan, 1.0) + Ge(nan, 1.0));
        Check(1408, 1, NotLe(nan, 1.0));
        Check(1409, 1, NotGe(float.NaN, 1.0f));
        Check(1410, 1 + 10 + 100, Lt(1.0, 2.0) + 10 * Le(2.0, 2.0) + 100 * Ge(3.0, 2.0));
        Check(1411, 1, LtB(-1.5f, -1.25f) ? 1 : 0);
        Check(1412, Bits(1.5), Bits(7.5 % 2.0));
        Check(1413, Bits(-1.5), Bits(-7.5 % 2.0));
        Check(1414, Bits(1.5), Bits(7.5 % -2.0));
        Check(1415, BitsF(0.5f), BitsF(5.5f % 1.25f));
        Check(1416, 1, Ne(1.0 % zero, 1.0 % zero));          // x % 0 = NaN
        Check(1417, unchecked((long)0x8000000000000000), Bits(-zero));
        Check(1418, 1, Eq(zero, -zero));
        Check(1419, 0x3FF6A09E667F3BCC, Bits(Newton(2.0)));   // the CLR's converged value (1 ulp below the literal)
        Check(1420, Bits(1.5) + Bits(2.5), Bits(Pick(true)) + Bits(Pick(false)));
        Check(1421, Bits(1 + 2.0 * 2 + 3.0 * 3 + 4.0 * 4 + 5.0 * 5 + 6.0 * 6), Bits(Sum6(1, 2, 3, 4, 5, 6)));
        Check(1422, Bits(0.25), Bits(Half(Half(1.0))));
        double acc = 0;
        int k = 1;
        while (k <= 100)
        {
            acc = acc + k / 2.0;
            k = k + 1;
        }
        Check(1423, Bits(2525.0), Bits(acc));
        float neg = -Scale(2.0f, 0.75f);
        Check(1424, BitsF(-1.5f), BitsF(neg));
    }

    // ---------------------------------------------------------------- 145x
    private static int ToInt(double d) { return (int)d; }
    private static uint ToUInt(double d) { return (uint)d; }
    private static long ToLong(double d) { return (long)d; }
    private static ulong ToULong(double d) { return (ulong)d; }
    private static byte ToByte(double d) { return (byte)d; }
    private static sbyte ToSByte(double d) { return (sbyte)d; }
    private static short ToShortF(float f) { return (short)f; }
    private static ushort ToUShortD(double d) { return (ushort)d; }
    private static short ToShortD(double d) { return (short)d; }
    private static int CheckedInt(double d) { return checked((int)d); }
    private static int CheckedTry(double d)
    {
        try
        {
            return checked((int)d);
        }
        catch (System.OverflowException)
        {
            return -77;
        }
    }

    private static void FloatConversions()
    {
        Check(1450, 3, ToInt(3.99));
        Check(1451, -3, ToInt(-3.99));
        Check(1452, int.MaxValue, ToInt(1e10));
        Check(1453, int.MinValue, ToInt(-1e10));
        Check(1454, 0, ToInt(double.NaN));
        Check(1455, 0, ToUInt(-1.5));
        Check(1456, unchecked((int)3000000000u), (int)ToUInt(3e9));
        Check(1457, long.MaxValue, ToLong(1e19));
        Check(1458, unchecked((long)10000000000000000000UL), unchecked((long)ToULong(1e19)));
        Check(1459, unchecked((long)ulong.MaxValue), unchecked((long)ToULong(1e30)));
        Check(1461, 255, ToByte(300.7));                     // .NET 11: saturated to the small type
        Check(1462, -128, ToSByte(-200.0));
        Check(1464, 0, ToByte(-1.5));
        Check(1465, 65535, ToUShortD(70000.2));
        Check(1466, -32768, ToShortD(-40000.0));
        Check(1467, 127, ToSByte(200.5));
        Check(1468, 0, ToByte(double.NaN));
        Check(1463, 12345, ToShortF(12345.9f));
        Check(1464, 2, CheckedInt(2.5));
        Check(1465, -77, CheckedTry(1e10));
        Check(1466, -77, CheckedTry(double.NaN));
        int im = int.MinValue;
        uint um = uint.MaxValue;
        long lm = long.MinValue;
        ulong ulm = ulong.MaxValue;
        Check(1467, Bits(-2147483648.0), Bits(im));
        Check(1468, Bits(4294967295.0), Bits(um));
        Check(1469, Bits(-9223372036854775808.0), Bits(lm));
        Check(1470, Bits(18446744073709551615.0), Bits(ulm));
        ulong half = 0x8000000000000801UL;
        Check(1471, Bits((double)0x8000000000000801UL), Bits(half));
        long big = 123456789012345L;
        Check(1472, BitsF(123456789012345f), BitsF(big));
        float tenth = 0.1f;
        Check(1473, Bits((double)0.1f), Bits(tenth));
        double d1 = 0.1;
        Check(1474, BitsF(0.1f), BitsF((float)d1));
        Check(1475, BitsF(16777216f), BitsF((float)16777217));     // rounding to even
    }

    // ---------------------------------------------------------------- 148x
    private sealed class FHolder
    {
        public float F;
        public double D;
        public FPoint P;
    }

    private static double sd;

    private static FPoint Mid(FPoint a, FPoint b) { return new FPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2); }

    private static void FloatStorage()
    {
        float[] fa = new float[4];
        fa[1] = 2.5f;
        fa[2] = fa[1] * 2;
        Check(1480, BitsF(5.0f), BitsF(fa[2]));
        Check(1481, 0, BitsF(fa[3]));
        double[] da = new double[3];
        da[0] = 1.25;
        da[2] = da[0] + 0.5;
        Check(1482, Bits(1.75), Bits(da[2]));
        var h = new FHolder();
        h.F = 1.5f;
        h.D = h.F * 4.0;
        Check(1483, Bits(6.0), Bits(h.D));
        sd = h.D / 3;
        Check(1484, Bits(2.0), Bits(sd));
        object o = 2.5;
        Check(1485, Bits(2.5), Bits((double)o));
        object of = 1.25f;
        Check(1486, BitsF(1.25f), BitsF((float)of));
        var m = Mid(new FPoint(1, 2), new FPoint(3, 6));
        Check(1487, Bits(2.0) + Bits(4.0), Bits(m.X) + Bits(m.Y));
        h.P = m;
        h.P.X = h.P.X + 0.5;
        Check(1488, Bits(2.5), Bits(h.P.X));
        FPoint[] pa = new FPoint[2];
        pa[1] = new FPoint(-1, -2);
        Check(1489, Bits(-3.0), Bits(pa[1].X + pa[1].Y));
        double* p = stackalloc double[2];
        p[1] = 9.5;
        Check(1490, Bits(9.5), Bits(p[1]));
        float* pf = stackalloc float[2];
        pf[0] = -0.5f;
        Check(1491, BitsF(-0.5f), BitsF(pf[0]));
    }

    // ---------------------------------------------------------------- 15xx
    private static int Div(int a, int b) { return a / b; }
    private static int Rem(int a, int b) { return a % b; }
    private static long DivL(long a, long b) { return a / b; }
    private static int TryDiv(int a, int b)
    {
        try
        {
            return Div(a, b);
        }
        catch (System.OverflowException)
        {
            return -1001;
        }
        catch (System.DivideByZeroException)
        {
            return -1002;
        }
    }
    private static int TryRem(int a, int b)
    {
        try
        {
            return Rem(a, b);
        }
        catch (System.OverflowException)
        {
            return -1001;
        }
        catch (System.DivideByZeroException)
        {
            return -1002;
        }
    }
    private static long TryDivL(long a, long b)
    {
        try
        {
            return DivL(a, b);
        }
        catch (System.OverflowException)
        {
            return -1001;
        }
        catch (System.DivideByZeroException)
        {
            return -1002;
        }
    }
    private static int UGt(uint a, uint b) { return a > b ? 1 : 0; }
    private static int ULt(ulong a, ulong b) { if (a < b) return 1; return 0; }
    private static int ByteChecked(int v)
    {
        try
        {
            return checked((byte)v);
        }
        catch (System.OverflowException)
        {
            return -1;
        }
    }

    private static void Integers()
    {
        Check(1501, -1001, TryDiv(int.MinValue, -1));
        Check(1502, -1001, TryRem(int.MinValue, -1));
        Check(1503, -1001, TryDivL(long.MinValue, -1));
        Check(1504, -1002, TryDiv(5, 0));
        Check(1505, -1002, TryRem(5, 0));
        Check(1506, -1002, TryDivL(5, 0));
        Check(1507, -7, Div(7, -1));
        Check(1508, 0, Rem(7, -1));
        Check(1509, -2, Div(-8, 3));
        Check(1510, -2, Rem(-8, 3));
        Check(1511, int.MaxValue, Div(int.MinValue + 1, -1));
        Check(1512, 1, UGt(0xFFFFFFFFu, 1u));
        Check(1513, 0, UGt(1u, 0xFFFFFFFFu));
        Check(1514, 1, ULt(1UL, 0x8000000000000000UL));
        uint um = uint.MaxValue;
        Check(1515, 1431655765, (int)(um / 3u));
        ulong ulm = ulong.MaxValue;
        Check(1516, (int)(ulong.MaxValue % 7UL), (int)(ulm % 7UL));
        int i200 = 200, i70k = 70000, m1 = -1;
        Check(1517, -56, (sbyte)i200);
        Check(1518, 4464, (short)i70k);
        Check(1519, 255, (byte)m1);
        Check(1520, 65535, (ushort)m1);
        Check(1521, -1, ByteChecked(300));
        Check(1522, 200, ByteChecked(200));
    }

    // ---------------------------------------------------------------- 16xx
    private static int Add2(int a, int b) { return a + b; }
    private static int Mix6(int a, int b, int c, int d, int e, int f) { return a + 10 * b + 100 * c + 1000 * d + 10000 * e + 100000 * f; }
    private static double Twice(double x) { return x * 2; }
    private static long counter;
    private static void Bump(long by) { counter = counter + by; }

    private static void FunctionPointers()
    {
        delegate*<int, int, int> f = &Add2;
        Check(1601, 7, f(3, 4));
        delegate*<int, int, int, int, int, int, int> g = &Mix6;
        Check(1602, 654321, g(1, 2, 3, 4, 5, 6));
        delegate*<double, double> t = &Twice;
        Check(1603, Bits(5.0), Bits(t(2.5)));
        delegate*<long, void> v = &Bump;
        counter = 1;
        v(41);
        Check(1604, 42, counter);
        delegate*<int, int, int>[] table = new delegate*<int, int, int>[2];
        table[0] = &Add2;
        table[1] = &Add2;
        Check(1605, 12, table[0](1, 2) + table[1](4, 5));
    }

    // ---------------------------------------------------------------- 17xx
    private static void Layout()
    {
        Check(1701, sizeof(LMixed), sizeof(LMixed));
        Check(1702, 24, sizeof(LMixed));
        LMixed m = default;
        byte* bp = (byte*)&m;
        Check(1703, 4, (int)((byte*)&m.B - bp));
        Check(1704, 16, (int)((byte*)&m.D - bp));
        Check(1705, 16, sizeof(FPoint));
        Check(1706, 8, sizeof(LFloats));
        Check(1707, 40, sizeof(LNested));
        LNested n = default;
        Check(1708, 8, (int)((byte*)&n.P - (byte*)&n));
        Check(1709, 24, (int)((byte*)&n.Tail - (byte*)&n));
        n.P = new FPoint(1.5, -2.5);
        n.Tail = 7;
        LNested copy = n;
        copy.P.X = 100;
        Check(1710, Bits(1.5), Bits(n.P.X));          // a copy, not an alias
        Check(1711, Bits(100.0), Bits(copy.P.X));
        Check(1712, 7, copy.Tail);
    }
}

public struct FPoint
{
    public double X;
    public double Y;

    public FPoint(double x, double y)
    {
        X = x;
        Y = y;
    }
}

public struct LMixed
{
    public byte A;
    public int B;
    public byte C;
    public long D;
}

public struct LFloats
{
    public float A;
    public float B;
}

public struct LNested
{
    public byte Tag;
    public FPoint P;
    public long Tail;
    public float W;
}
