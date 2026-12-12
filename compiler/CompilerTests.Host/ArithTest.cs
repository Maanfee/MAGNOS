namespace M12.CompilerTests;

// Integer arithmetic at the boundaries, for int / uint / long / ulong.
//
// Values: 0, 1, -1, INT_MAX, INT_MIN, UINT_MAX, LONG_MAX, LONG_MIN - kept as
// 64-bit patterns and taken into each type by an unchecked conversion (so
// int sees 0, 1, -1, MAX, MIN, -1, -1, 0; ulong sees 2^64-1 for -1; ...).
// Operators: + - * / % << >> & | ^ ~, negation, and all six comparisons -
// the full cross product of the 8 values. / and % skip a zero divisor and
// MIN / -1 (both raise #DE on x86 and throw on the CLR; in M12 they kill
// the process with SIGFPE - checked separately by `test arith`).
// Shift counts: 0 1 31 32 33 63 64 65 -1 (C# masks them: & 31 for 32-bit,
// & 63 for 64-bit operands - so long << 64 is << 0, << 65 is << 1).
// Group 13 per type uses LITERAL right operands (x * 8, x / 8u, x % 2^33,
// x << 65, ...), which M12's StrengthReduction rewrites into shifts/masks.
//
// Each (type, group) folds every result into one checksum; the expected
// checksums were produced by running this exact code on the CLR - regenerate
// with: dotnet run --project compiler/tools/TableGen -- ArithTest (see
// ArithExpected below), so a mismatch names the type and the operator.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same source
// runs on the host CLR - the oracle, compiler/CompilerTests.Host - and, compiled
// by M12AOT, as ring-3 code inside M12 (BIN/CTEST.ELF, `test compiler`).
// Run() returns 1 if every check passed; each failure is reported via CT.
public static class ArithTest
{
    private const int NV = 8;
    private const int NS = 9;
    public const int Groups = 14;

    private static long V(int k)
    {
        if (k == 0) return 0;
        if (k == 1) return 1;
        if (k == 2) return -1;
        if (k == 3) return int.MaxValue;
        if (k == 4) return int.MinValue;
        if (k == 5) return 4294967295L;       // UINT_MAX
        if (k == 6) return long.MaxValue;
        return long.MinValue;
    }

    private static int SC(int k)
    {
        if (k == 0) return 0;
        if (k == 1) return 1;
        if (k == 2) return 31;
        if (k == 3) return 32;
        if (k == 4) return 33;
        if (k == 5) return 63;
        if (k == 6) return 64;
        if (k == 7) return 65;
        return -1;
    }

    private static int Mix(int h, long v)
    {
        return h * 31 + ((int)v ^ (int)(v >> 32));
    }

    private static int Cmp(int lt, int gt, int eq, int le, int ge, int ne)
    {
        return lt + gt * 2 + eq * 4 + le * 8 + ge * 16 + ne * 32;
    }

    // ---------------- int ----------------
    public static int SumInt(int g)
    {
        int h = 17;
        int i = 0;
        while (i < NV)
        {
            int a = (int)V(i);
            if (g == 10) h = Mix(h, ~a);
            if (g == 11) h = Mix(h, -a);
            if (g == 13)
            {
                h = Mix(h, a * 8);
                h = Mix(h, a * 1);
                h = Mix(h, a / 8);
                h = Mix(h, a % 8);
                h = Mix(h, a << 33);
                h = Mix(h, a >> 33);
                h = Mix(h, a << 31);
                h = Mix(h, a >> 31);
            }
            int j = 0;
            while (j < NV && g <= 12 && g != 10 && g != 11)
            {
                int b = (int)V(j);
                if (g == 0) h = Mix(h, a + b);
                if (g == 1) h = Mix(h, a - b);
                if (g == 2) h = Mix(h, a * b);
                if (g == 3 && b != 0 && (a != int.MinValue || b != -1)) h = Mix(h, a / b);
                if (g == 4 && b != 0 && (a != int.MinValue || b != -1)) h = Mix(h, a % b);
                if (g == 7) h = Mix(h, a & b);
                if (g == 8) h = Mix(h, a | b);
                if (g == 9) h = Mix(h, a ^ b);
                if (g == 12)
                {
                    int lt = 0, gt = 0, eq = 0, le = 0, ge = 0, ne = 0;
                    if (a < b) lt = 1;
                    if (a > b) gt = 1;
                    if (a == b) eq = 1;
                    if (a <= b) le = 1;
                    if (a >= b) ge = 1;
                    if (a != b) ne = 1;
                    h = Mix(h, Cmp(lt, gt, eq, le, ge, ne));
                }
                j = j + 1;
            }
            int s = 0;
            while (s < NS && (g == 5 || g == 6))
            {
                if (g == 5) h = Mix(h, a << SC(s));
                if (g == 6) h = Mix(h, a >> SC(s));
                s = s + 1;
            }
            i = i + 1;
        }
        return h;
    }

    // ---------------- uint ----------------
    public static int SumUInt(int g)
    {
        int h = 17;
        int i = 0;
        while (i < NV)
        {
            uint a = (uint)V(i);
            if (g == 10) h = Mix(h, ~a);
            if (g == 11) h = Mix(h, 0u - a);
            if (g == 13)
            {
                h = Mix(h, a * 8u);
                h = Mix(h, a / 8u);
                h = Mix(h, a % 8u);
                h = Mix(h, a / 1u);
                h = Mix(h, a % 1u);
                h = Mix(h, a / 0x80000000u);
                h = Mix(h, a % 0x80000000u);
                h = Mix(h, a / 0x40000000u);
                h = Mix(h, a % 0x40000000u);
                h = Mix(h, a << 33);
                h = Mix(h, a >> 33);
            }
            int j = 0;
            while (j < NV && g <= 12 && g != 10 && g != 11)
            {
                uint b = (uint)V(j);
                if (g == 0) h = Mix(h, a + b);
                if (g == 1) h = Mix(h, a - b);
                if (g == 2) h = Mix(h, a * b);
                if (g == 3 && b != 0) h = Mix(h, a / b);
                if (g == 4 && b != 0) h = Mix(h, a % b);
                if (g == 7) h = Mix(h, a & b);
                if (g == 8) h = Mix(h, a | b);
                if (g == 9) h = Mix(h, a ^ b);
                if (g == 12)
                {
                    int lt = 0, gt = 0, eq = 0, le = 0, ge = 0, ne = 0;
                    if (a < b) lt = 1;
                    if (a > b) gt = 1;
                    if (a == b) eq = 1;
                    if (a <= b) le = 1;
                    if (a >= b) ge = 1;
                    if (a != b) ne = 1;
                    h = Mix(h, Cmp(lt, gt, eq, le, ge, ne));
                }
                j = j + 1;
            }
            int s = 0;
            while (s < NS && (g == 5 || g == 6))
            {
                if (g == 5) h = Mix(h, a << SC(s));
                if (g == 6) h = Mix(h, a >> SC(s));
                s = s + 1;
            }
            i = i + 1;
        }
        return h;
    }

    // ---------------- long ----------------
    public static int SumLong(int g)
    {
        int h = 17;
        int i = 0;
        while (i < NV)
        {
            long a = V(i);
            if (g == 10) h = Mix(h, ~a);
            if (g == 11) h = Mix(h, -a);
            if (g == 13)
            {
                h = Mix(h, a * 8L);
                h = Mix(h, a * 0x100000000L);
                h = Mix(h, a * 0x4000000000000000L);
                h = Mix(h, a / 8L);
                h = Mix(h, a % 8L);
                h = Mix(h, a / 0x100000000L);
                h = Mix(h, a % 0x100000000L);
                h = Mix(h, a << 64);
                h = Mix(h, a << 65);
                h = Mix(h, a >> 64);
                h = Mix(h, a >> 65);
                h = Mix(h, a << 63);
                h = Mix(h, a >> 63);
            }
            int j = 0;
            while (j < NV && g <= 12 && g != 10 && g != 11)
            {
                long b = V(j);
                if (g == 0) h = Mix(h, a + b);
                if (g == 1) h = Mix(h, a - b);
                if (g == 2) h = Mix(h, a * b);
                if (g == 3 && b != 0 && (a != long.MinValue || b != -1)) h = Mix(h, a / b);
                if (g == 4 && b != 0 && (a != long.MinValue || b != -1)) h = Mix(h, a % b);
                if (g == 7) h = Mix(h, a & b);
                if (g == 8) h = Mix(h, a | b);
                if (g == 9) h = Mix(h, a ^ b);
                if (g == 12)
                {
                    int lt = 0, gt = 0, eq = 0, le = 0, ge = 0, ne = 0;
                    if (a < b) lt = 1;
                    if (a > b) gt = 1;
                    if (a == b) eq = 1;
                    if (a <= b) le = 1;
                    if (a >= b) ge = 1;
                    if (a != b) ne = 1;
                    h = Mix(h, Cmp(lt, gt, eq, le, ge, ne));
                }
                j = j + 1;
            }
            int s = 0;
            while (s < NS && (g == 5 || g == 6))
            {
                if (g == 5) h = Mix(h, a << SC(s));
                if (g == 6) h = Mix(h, a >> SC(s));
                s = s + 1;
            }
            i = i + 1;
        }
        return h;
    }

    // ---------------- ulong ----------------
    public static int SumULong(int g)
    {
        int h = 17;
        int i = 0;
        while (i < NV)
        {
            ulong a = (ulong)V(i);
            if (g == 10) h = Mix(h, (long)~a);
            if (g == 11) h = Mix(h, (long)(0UL - a));
            if (g == 13)
            {
                h = Mix(h, (long)(a * 8UL));
                h = Mix(h, (long)(a * 0x200000000UL));
                h = Mix(h, (long)(a / 8UL));
                h = Mix(h, (long)(a % 8UL));
                h = Mix(h, (long)(a / 0x100000000UL));
                h = Mix(h, (long)(a % 0x100000000UL));
                h = Mix(h, (long)(a / 0x200000000UL));
                h = Mix(h, (long)(a % 0x200000000UL));
                h = Mix(h, (long)(a % 0x4000000000000000UL));
                h = Mix(h, (long)(a / 0x8000000000000000UL));
                h = Mix(h, (long)(a % 0x8000000000000000UL));
                h = Mix(h, (long)(a << 65));
                h = Mix(h, (long)(a >> 65));
            }
            int j = 0;
            while (j < NV && g <= 12 && g != 10 && g != 11)
            {
                ulong b = (ulong)V(j);
                if (g == 0) h = Mix(h, (long)(a + b));
                if (g == 1) h = Mix(h, (long)(a - b));
                if (g == 2) h = Mix(h, (long)(a * b));
                if (g == 3 && b != 0) h = Mix(h, (long)(a / b));
                if (g == 4 && b != 0) h = Mix(h, (long)(a % b));
                if (g == 7) h = Mix(h, (long)(a & b));
                if (g == 8) h = Mix(h, (long)(a | b));
                if (g == 9) h = Mix(h, (long)(a ^ b));
                if (g == 12)
                {
                    int lt = 0, gt = 0, eq = 0, le = 0, ge = 0, ne = 0;
                    if (a < b) lt = 1;
                    if (a > b) gt = 1;
                    if (a == b) eq = 1;
                    if (a <= b) le = 1;
                    if (a >= b) ge = 1;
                    if (a != b) ne = 1;
                    h = Mix(h, Cmp(lt, gt, eq, le, ge, ne));
                }
                j = j + 1;
            }
            int s = 0;
            while (s < NS && (g == 5 || g == 6))
            {
                if (g == 5) h = Mix(h, (long)(a << SC(s)));
                if (g == 6) h = Mix(h, (long)(a >> SC(s)));
                s = s + 1;
            }
            i = i + 1;
        }
        return h;
    }

    public static int Sum(int t, int g)
    {
        if (t == 0) return SumInt(g);
        if (t == 1) return SumUInt(g);
        if (t == 2) return SumLong(g);
        return SumULong(g);
    }

    private static string TypeName(int t)
    {
        if (t == 0) return "int";
        if (t == 1) return "uint";
        if (t == 2) return "long";
        return "ulong";
    }

    public static int Run()
    {
        int pass = 1;
        int t = 0;
        while (t < 4)
        {
            int g = 0;
            while (g < Groups)
            {
                int got = Sum(t, g);
                int want = ArithExpected(t * Groups + g);
                if (got != want)
                {
                    // check id = group: 0 + 1 - 2 * 3 / 4 % 5 << 6 >> 7 & 8 | 9 ^
                    // 10 ~ 11 neg 12 compare 13 literal operands
                    CT.FailValues("ArithTest", TypeName(t), g, want, got);
                    pass = 0;
                }
                g = g + 1;
            }
            t = t + 1;
        }
        return pass;
    }

    // Generated on the CLR from Sum(t, g) - index t * Groups + g.
    private static int ArithExpected(int i)
    {
        if (i == 0) return 1097199057;
        if (i == 1) return 1944116110;
        if (i == 2) return 904684398;
        if (i == 3) return -171397613;
        if (i == 4) return 1557521552;
        if (i == 5) return 561793647;
        if (i == 6) return 804195250;
        if (i == 7) return -2071546920;
        if (i == 8) return -97812654;
        if (i == 9) return 1590490323;
        if (i == 10) return 224595570;
        if (i == 11) return -635201489;
        if (i == 12) return -858835823;
        if (i == 13) return 201777683;
        if (i == 14) return 1602020505;
        if (i == 15) return -573167479;
        if (i == 16) return 1821640782;
        if (i == 17) return 719259539;
        if (i == 18) return 1589338217;
        if (i == 19) return 2014741040;
        if (i == 20) return -1836432304;
        if (i == 21) return 964858454;
        if (i == 22) return 1337018964;
        if (i == 23) return 1072017423;
        if (i == 24) return 115165008;
        if (i == 25) return -1519904816;
        if (i == 26) return -1289007071;
        if (i == 27) return 1788464351;
        if (i == 28) return -239316275;
        if (i == 29) return 1186699703;
        if (i == 30) return -2126382491;
        if (i == 31) return 1694701191;
        if (i == 32) return 1339288492;
        if (i == 33) return -1131097866;
        if (i == 34) return -993035148;
        if (i == 35) return 311524087;
        if (i == 36) return -839814165;
        if (i == 37) return 660369549;
        if (i == 38) return 224594609;
        if (i == 39) return -635174581;
        if (i == 40) return -609344289;
        if (i == 41) return -675823633;
        if (i == 42) return -239316275;
        if (i == 43) return 1186699703;
        if (i == 44) return -2126382491;
        if (i == 45) return 2115740530;
        if (i == 46) return 554343406;
        if (i == 47) return -1131097866;
        if (i == 48) return -571682310;
        if (i == 49) return 311524087;
        if (i == 50) return -839814165;
        if (i == 51) return 660369549;
        if (i == 52) return 224594609;
        if (i == 53) return -635174581;
        if (i == 54) return 97631911;
        if (i == 55) return -427385686;
        return 0;
    }
}
