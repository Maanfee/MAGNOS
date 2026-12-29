namespace M12.CompilerTests;

/// <summary>
/// The C# compatibility roadmap's tests (docs/CSharpCompatibility.md): one
/// group per feature, numbered by its roadmap item (2xxx = Phase 1). Like
/// every shared suite (CT.cs) it runs in three layers: on the host CLR - the
/// oracle of the expected values -, linked into ctest.elf, and as `test
/// compiler` on Magnos. A check that passes on the host and fails on Magnos is
/// a compiler / runtime bug.
///
/// Each group has positive cases (the feature's results), negative cases (its
/// exceptions and edge values: null, empty, NaN ...) and regression cases (the
/// forms that worked before it).
///
///   21xx  1.1 String.Concat
///   22xx  1.2 interpolated strings: alignment, standard numeric formats
///         (integers, doubles, floats; typed, boxed, generic holes), null,
///         escaping, invariant culture; ToString(format)
///   23xx  1.3 System.Math: exact (Abs Min Max Sign Sqrt Floor Ceiling
///         Truncate Round - .NET's bits), within 1 ulp (Sin Cos Tan Exp Log
///         Log10 Pow - .NET's own results differ by an ulp between OSes),
///         special values, exceptions
///   24xx  1.4 Single / Double: ToString, Equals, CompareTo, GetHashCode,
///         IsNaN / IsInfinity / IsFinite / IsNegative / IsNormal / IsSubnormal
/// </summary>
public static class CSharpCompatibilityTests
{
    private static int pass;

    private static void Check(int id, int expected, int actual)
    {
        if (expected != actual)
        {
            CT.FailValues("CSharpCompatibilityTests", "check", id, expected, actual);
            pass = 0;
        }
    }

    public static int Run()
    {
        pass = 1;
        StringConcat();
        Interpolation();
        FloatingPoint();
        MathFunctions();
        MulticastDelegates();
        EmptyArrays();
        Tuples();
        KeyValuePairs();
        ArrayTypes();
        ArrayCovariance();
        ArrayCasts();
        GenericInterfaces();
        Nullables();
        GenericStructs();
        Reflections();
        return pass;
    }

    // ------------------------------------------------- 21xx  1.1 String.Concat

    private sealed class CcNamed
    {
        public override string ToString()
        {
            return "named";
        }
    }

    private sealed class CcNullText
    {
        public override string ToString()
        {
            return null;
        }
    }

    private static string Five(string a, string b, string c, string d, string e)
    {
        return a + b + c + d + e;                    // Roslyn: Concat(string[])
    }

    private static void StringConcat()
    {
        string a = "Hello";
        string b = "World";
        // regression: 2 - 4 strings (the runtime routines m12_rt_str_concat2/3/4)
        Check(2101, CT.Text("HelloWorld"), CT.Text(string.Concat(a, b)));
        Check(2102, CT.Text("HelloWorld!123"), CT.Text(string.Concat(a, b, "!", "123")));
        string none = null;
        Check(2103, CT.Text("Hello"), CT.Text(string.Concat(a, none)));
        // an array, and five or more strings (Roslyn builds the array)
        string[] values = { "A", "B", "C", "D" };
        Check(2104, CT.Text("ABCD"), CT.Text(string.Concat(values)));
        Check(2105, CT.Text("HelloWorld!123Hello"), CT.Text(Five(a, b, "!", "123", a)));
        Check(2106, CT.Text("1234567890abcdefghij"), CT.Text("1" + Pass("2") + "3" + Pass("4") + "5" + Pass("6") + "7" + Pass("8") + "9" + Pass("0")
            + "a" + Pass("b") + "c" + Pass("d") + "e" + Pass("f") + "g" + Pass("h") + "i" + Pass("j")));
        // null elements are empty; an empty array is the empty string
        string[] holes = { "x", null, "y", null };
        Check(2107, CT.Text("xy"), CT.Text(string.Concat(holes)));
        Check(2108, CT.Text(""), CT.Text(string.Concat(new string[0])));
        // negative: a null array
        int thrown = 0;
        try
        {
            string[] nothing = null;
            string.Concat(nothing);
        }
        catch (System.ArgumentNullException)
        {
            thrown = 1;
        }
        Check(2109, 1, thrown);
        // objects: their ToString(), null (or a null ToString()) empty
        object five = 5;
        object nil = null;
        Check(2110, CT.Text("5"), CT.Text(string.Concat(five)));
        Check(2111, CT.Text(""), CT.Text(string.Concat(nil)));
        Check(2112, CT.Text("5named"), CT.Text(string.Concat(five, new CcNamed())));
        Check(2113, CT.Text("5named"), CT.Text(string.Concat(five, nil, new CcNamed())));
        Check(2114, CT.Text("55"), CT.Text(string.Concat(five, new CcNullText(), five)));
        // C# 13: params ReadOnlySpan<object> (Roslyn: an InlineArray5 on the stack)
        Check(2115, CT.Text("1aTruec-7"), CT.Text(string.Concat(1, 'a', true, 'c', -7L)));
        thrown = 0;
        try
        {
            object[] nothing = null;
            string.Concat(nothing);
        }
        catch (System.ArgumentNullException)
        {
            thrown = 1;
        }
        Check(2116, 1, thrown);
        // C# 13: params ReadOnlySpan<string> - 5 and 16 strings written as a call, a null among them
        Check(2120, CT.Text("HelloWorldHelloWorldHello"), CT.Text(string.Concat(a, b, a, b, a)));
        Check(2121, CT.Text("abcdefghijklmnop"), CT.Text(string.Concat("a", Pass("b"), "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o", Pass("p"))));
        Check(2122, CT.Text("HelloWorld"), CT.Text(string.Concat(a, none, b, none, none)));
        Check(2123, CT.Text("1234567890123456"), CT.Text(string.Concat(1, 2, 3, 4, 5, 6, 7, 8, 9, 0, 1, 2, 3, 4, 5, 6)));
        // s.Length (String::get_Length -> CorlibString.get_Length)
        Check(2124, 5, a.Length);
        Check(2125, 0, "".Length);
        Check(2126, 10 + 20, (a + b).Length + string.Concat(a, b, a, b).Length);
        Check(2127, 3, (12 * 10 - 1).ToString().Length + Pass("").Length);
        Check(2128, 5, "héllo".Length);
        string? nullText = PassMaybe(null);
        int lengthOfNull = -1;
        try
        {
            lengthOfNull = nullText!.Length;
        }
        catch (NullReferenceException)
        {
            lengthOfNull = -2;
        }
        Check(2129, -2, lengthOfNull);
        int count = 0;
        for (int i = 0; i < b.Length; i++)
            count++;
        Check(2130, 5, count);
        // regression: a string and a number (Int32.ToString + Concat of 2)
        Check(2117, CT.Text("n=42"), CT.Text("n=" + 42.ToString()));
        // a long result (20 x 10 characters) and repeated use
        string acc = "";
        for (int i = 0; i < 20; i++)
            acc = string.Concat(new string[] { acc, "0123456789" });
        Check(2118, CT.Text("01234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789"), CT.Text(acc));
        Check(2119, CT.Text(acc), CT.Text(acc + ""));
    }

    // a string the optimizer cannot fold into a constant
    private static string Pass(string s)
    {
        return s;
    }

    private static string? PassMaybe(string? s)
    {
        return s;
    }

    // ------------------------------------------------- 22xx  1.2 interpolation

    private static void T(int id, string expected, string actual)
    {
        if (!CT.SameText("CSharpCompatibilityTests", id, expected, actual))
            pass = 0;
    }

    // a hole of a type parameter: DefaultInterpolatedStringHandler.AppendFormatted<T>
    private static string Hole<TV>(TV v, string head)
    {
        return $"{head}{v,8:F2}|{v}";
    }

    private static string Thrown(int which)
    {
        try
        {
            if (which == 0)
                return 1.5.ToString("Q");                 // no such format letter
            if (which == 1)
                return 1.5.ToString("D");                 // D is for integers
            return 7.ToString("Z3");
        }
        catch (FormatException)
        {
            return "FormatException";
        }
    }

    private static void Interpolation()
    {
        // integers: none, alignment, D X B N F E G P
        int i = 42;
        T(2201, "42", $"{i}");
        T(2202, "   -7|-7   |", $"{-7,5}|{-7,-5}|");
        T(2203, "FF 00ff FFFFFFFF", $"{255:X} {255:x4} {-1:X}");
        T(2204, "FB FFFB FFFFFFFFFFFFFFFB", $"{(sbyte)-5:X} {(short)-5:X} {-5L:X}");
        T(2205, "00001234 -001 0", $"{1234:D8} {-1:D3} {0:D}");
        T(2206, "1,234,567 1,234.00 -1,234.00", $"{1234567:N0} {1234:N} {-1234:N}");
        T(2207, "1234.0 1.23E+003 1.23E+03 3E+01", $"{1234:F1} {1234:E2} {1234:G3} {25:G1}");
        T(2208, "123,400.00 % 000011111111", $"{1234:P} {255:B12}");
        T(2209, "4294967295 FFFFFFFFFFFFFFFF", $"{uint.MaxValue} {ulong.MaxValue:X}");
        T(2210, "-9223372036854775808 -9,223,372,036,854,775,808", $"{long.MinValue} {long.MinValue:N0}");
        // doubles: shortest round-trip, exact digits, ties to even
        double third = 1.0 / 3;
        T(2211, "0.1 0.3333333333333333 2.5", $"{0.1} {third} {2.5}");
        T(2212, "2.67 0.12 0.38 2 4 -0", $"{2.675:F2} {0.125:F2} {0.375:F2} {2.5:F0} {3.5:F0} {-0.5:F0}");
        T(2213, "0.10000000000000000555", $"{0.1:F20}");
        T(2214, "100000000000000 1000000000000000 10000000000000000 1E+17", $"{1e14} {1e15} {1e16} {1e17}");
        T(2215, "1E-05 0.0001 0.00012345", $"{1e-5} {0.0001} {0.00012345}");
        T(2216, "-1,234.57 1.234568E+005 1.23e+005 1.2346E+05", $"{-1234.5678:N} {123456.789:E} {123456.789:e2} {123456.789:G5}");
        T(2217, "0.10000000000000001 50 % 12.5 % -25.00 %", $"{0.1:G17} {0.5:P0} {0.125:P1} {-0.25:P}");
        T(2218, "NaN Infinity -Infinity", $"{double.NaN} {double.PositiveInfinity:F2} {double.NegativeInfinity}");
        double negZero = -0.0;
        T(2219, "-0 -0.00 -0.000000E+000", $"{negZero} {negZero:F2} {negZero:E}");
        T(2220, "5E-324 4.940656E-324 1.7976931348623157E+308", $"{double.Epsilon} {double.Epsilon:E} {double.MaxValue}");
        T(2221, "1.1 1.2 9.99 0.001 1E+100 1e+20", $"{1.05:F1} {1.25:F1} {9.995:F2} {0.0005:F3} {1e100:G} {1e20:g}");
        // floats: their own shortest form (E above 9 digits)
        T(2222, "0.1 1.1 100000000 1E+09 123456790", $"{0.1f} {1.1f} {1e8f} {1e9f} {123456789f}");
        T(2223, "0.1000000015 0.100000001 3.4028235E+38 1E-45", $"{0.1f:F10} {0.1f:G9} {float.MaxValue} {float.Epsilon}");
        // alignment with a format, null, escaping, a string with a format
        T(2224, "[ 12.00] [12.0  ]", $"[{12,6:F2}] [{12,-6:F1}]");
        object nothing = null;
        string noText = null;
        T(2225, "[    ] [] {x}", $"[{nothing,4}] [{noText}] {{x}}");
        T(2226, "ab|  ab", $"{"ab":X}|{"ab",4}");
        // boxed numbers (the object hole) and generic holes
        object bi = 255;
        object bd = 2.5;
        object bf = 0.5f;
        T(2227, "FF 2.5 50.0 %", $"{bi:X} {bd:F1} {bf:P1}");
        T(2228, "v=    3.14|3.14159", Hole(3.14159, "v="));
        T(2229, "n=    7.00|7", Hole(7, "n="));
        T(2230, "s=      ab|ab", Hole("ab", "s="));
        // ToString(format) on the numbers themselves
        T(2231, "FF 2.500 1,000 1.5", 255.ToString("X") + " " + 2.5.ToString("F3") + " " + 1000L.ToString("N0") + " " + 1.5f.ToString("G"));
        T(2232, "-001 0x7F", (-1).ToString("D3") + " 0x" + ((byte)127).ToString("X"));
        // negative: an unknown or wrong format letter
        T(2233, "FormatException", Thrown(0));
        T(2234, "FormatException", Thrown(1));
        T(2235, "FormatException", Thrown(2));
        // regression: the D / X holes the old handler had
        T(2236, "0042 2a", $"{i:D4} {i:x}");
    }

    // ------------------------------------------------- 24xx  1.4 Single / Double

    private static void FloatingPoint()
    {
        double nan = double.NaN;
        double inf = double.PositiveInfinity;
        double ninf = double.NegativeInfinity;
        double negZero = -0.0;
        double tiny = double.Epsilon;                       // the smallest subnormal
        Check(2401, 1, double.IsNaN(nan) ? 1 : 0);
        Check(2402, 0, double.IsNaN(1.0) ? 1 : 0);
        Check(2403, 1, double.IsInfinity(inf) && double.IsInfinity(ninf) ? 1 : 0);
        Check(2404, 0, double.IsInfinity(nan) ? 1 : 0);
        Check(2405, 1, double.IsPositiveInfinity(inf) && !double.IsPositiveInfinity(ninf) ? 1 : 0);
        Check(2406, 1, double.IsNegativeInfinity(ninf) && !double.IsNegativeInfinity(inf) ? 1 : 0);
        Check(2407, 1, double.IsFinite(double.MaxValue) && !double.IsFinite(nan) && !double.IsFinite(inf) ? 1 : 0);
        Check(2408, 1, double.IsNegative(negZero) && !double.IsNegative(0.0) && double.IsNegative(ninf) ? 1 : 0);
        Check(2409, 1, double.IsSubnormal(tiny) && !double.IsNormal(tiny) && double.IsNormal(1.0) && !double.IsNormal(0.0) ? 1 : 0);
        // Equals: NaN equals NaN (unlike ==), 0 equals -0
        Check(2410, 1, nan.Equals(nan) ? 1 : 0);
#pragma warning disable CS1718   // NaN == NaN is false: the comparison is the test
        Check(2411, 0, nan == nan ? 1 : 0);
#pragma warning restore CS1718
        Check(2412, 1, 0.0.Equals(negZero) ? 1 : 0);
        Check(2413, 0, 1.0.Equals(2.0) ? 1 : 0);
        object boxedOne = 1.0;
        object boxedInt = 1;
        Check(2414, 1, 1.0.Equals(boxedOne) ? 1 : 0);
        Check(2415, 0, 1.0.Equals(boxedInt) ? 1 : 0);   // an int is no double
        // CompareTo: NaN below every number, equal to NaN
        Check(2416, -1, 1.0.CompareTo(2.0));
        Check(2417, 1, 2.0.CompareTo(1.0));
        Check(2418, 0, 2.0.CompareTo(2.0));
        Check(2419, -1, nan.CompareTo(ninf));
        Check(2420, 1, ninf.CompareTo(nan));
        Check(2421, 0, nan.CompareTo(nan));
        object noObj = null;
        Check(2422, 1, 1.0.CompareTo(noObj));
        Check(2423, 0, 1.0.CompareTo(boxedOne));
        int thrown = 0;
        try
        {
            1.0.CompareTo(boxedInt);
        }
        catch (ArgumentException)
        {
            thrown = 1;
        }
        Check(2424, 1, thrown);
        // GetHashCode: corlib's values; 0 / -0 alike
        Check(2425, 1072693248, 1.0.GetHashCode());
        Check(2426, 0.0.GetHashCode(), negZero.GetHashCode());
        Check(2427, nan.GetHashCode(), (0.0 / Zero()).GetHashCode());
        // ToString
        T(2428, "0.1 -1.5 1E+300", 0.1.ToString() + " " + (-1.5).ToString() + " " + 1e300.ToString());
        // Single
        float fnan = float.NaN;
        float fneg = -0.0f;
        Check(2429, 1, float.IsNaN(fnan) && !float.IsNaN(1f) ? 1 : 0);
        Check(2430, 1, float.IsInfinity(float.NegativeInfinity) && float.IsPositiveInfinity(float.PositiveInfinity) ? 1 : 0);
        Check(2431, 1, float.IsFinite(float.MaxValue) && float.IsNegative(fneg) && float.IsSubnormal(float.Epsilon) ? 1 : 0);
        Check(2432, 1, fnan.Equals(fnan) && 0f.Equals(fneg) ? 1 : 0);
        Check(2433, -1, fnan.CompareTo(1f));
        Check(2434, 1069547520, 1.5f.GetHashCode());
        Check(2435, 0f.GetHashCode(), fneg.GetHashCode());
        T(2436, "1.5 -0 3.4028235E+38", 1.5f.ToString() + " " + fneg.ToString() + " " + float.MaxValue.ToString());
        // boxed: the object's own slots (ToString / Equals / GetHashCode)
        object bd = 2.5;
        object bf = -0.25f;
        T(2437, "2.5 -0.25", bd.ToString() + " " + bf.ToString());
        object bz = 0.0;
        object bnz = negZero;
        object bnan = nan;
        Check(2438, 1, bz.Equals(bnz) && bnan.Equals(bnan) && !bd.Equals(bz) ? 1 : 0);
        Check(2439, bz.GetHashCode(), bnz.GetHashCode());
        Check(2440, 1072693248, ((object)1.0).GetHashCode());
    }

    // 0.0 the compiler cannot fold (0.0 / Zero() is a NaN made at run time)
    private static double Zero()
    {
        return 0.0;
    }

    // ------------------------------------------------- 23xx  1.3 System.Math

    private static unsafe long Bits(double d)
    {
        return *(long*)&d;
    }

    private static unsafe double FromBits(long b)
    {
        return *(double*)&b;
    }

    // within `ulps` of .NET's result (expected: its bits on the CLR); 0 = exact
    private static void Near(int id, long expected, double actual, int ulps)
    {
        long diff = Bits(actual) - expected;
        if (diff < -ulps || diff > ulps)
            T(id, FromBits(expected).ToString("R"), actual.ToString("R"));
    }

    private static string MathThrows(int which)
    {
        try
        {
            if (which == 0)
                return Math.Abs(int.MinValue).ToString();
            if (which == 1)
                return Math.Sign(double.NaN).ToString();
            if (which == 2)
                return Math.Round(1.5, -1).ToString();         // .NET 11: any digits >= 0
            if (which == 3)
                return Math.Round(1.5, (MidpointRounding)9).ToString();
            if (which == 4)
                return Math.Abs(long.MinValue).ToString();
            return Math.Abs(short.MinValue).ToString();
        }
        catch (OverflowException)
        {
            return "OverflowException";
        }
        catch (ArithmeticException)
        {
            return "ArithmeticException";
        }
        catch (ArgumentOutOfRangeException)
        {
            return "ArgumentOutOfRangeException";
        }
        catch (ArgumentException)
        {
            return "ArgumentException";
        }
    }

    private static void MathFunctions()
    {
        double nan = double.NaN;
        double negZero = -0.0;
        // exact: Abs Min Max Sign
        Near(2301, 0x400C000000000000L, Math.Abs(-3.5), 0);
        Near(2302, 0L, Math.Abs(negZero), 0);
        Check(2303, 7, Math.Abs(-7) + Math.Max(-3, -9) + Math.Min(3, 9) + (int)Math.Abs(-0L) - 3 + 3);
        Check(2304, 1, Math.Max(2L, -1L) == 2L && Math.Min(5u, 3u) == 3u && Math.Max((byte)4, (byte)200) == 200 && Math.Min((short)-4, (short)2) == -4 ? 1 : 0);
        Check(2305, 1, double.IsNaN(Math.Max(nan, 1.0)) && double.IsNaN(Math.Min(1.0, nan)) && double.IsNaN(Math.Max(1.0, nan)) ? 1 : 0);
        Near(2306, 0L, Math.Max(negZero, 0.0), 0);                        // +0
        Near(2307, unchecked((long)0x8000000000000000UL), Math.Min(0.0, negZero), 0);   // -0
        Check(2308, 1, Math.Max(1.5f, -2f) == 1.5f && Math.Min(1.5f, -2f) == -2f ? 1 : 0);
        Check(2309, -1 * 100 + 1 * 10 + 0, Math.Sign(-2.5) * 100 + Math.Sign(7L) * 10 + Math.Sign(negZero));
        // exact: Sqrt Floor Ceiling Truncate Round
        Near(2310, 0x3FF6A09E667F3BCDL, Math.Sqrt(2), 0);
        Near(2311, 0x1FC1297872D9CBAEL, Math.Sqrt(1e-310), 0);         // a subnormal
        Check(2312, 1, double.IsNaN(Math.Sqrt(-1)) && Math.Sqrt(double.PositiveInfinity) == double.PositiveInfinity ? 1 : 0);
        Near(2313, unchecked((long)0xC008000000000000UL), Math.Floor(-2.5), 0);        // -3
        Near(2314, unchecked((long)0x8000000000000000UL), Math.Floor(negZero), 0);     // -0
        Near(2315, unchecked((long)0x8000000000000000UL), Math.Ceiling(-0.5), 0);      // -0
        Near(2316, 0x4008000000000000L, Math.Ceiling(2.1), 0);
        Near(2317, unchecked((long)0xC000000000000000UL), Math.Truncate(-2.7), 0);
        Near(2318, 0x4330000000000001L, Math.Floor(4503599627370497.0), 0);   // 2^52 + 1: whole already
        Check(2319, 1, Math.Round(2.5) == 2 && Math.Round(3.5) == 4 && Math.Round(-2.5) == -2 && Math.Round(2.5000001) == 3 ? 1 : 0);
        Near(2320, unchecked((long)0x8000000000000000UL), Math.Round(-0.4), 0);       // -0
        Near(2321, unchecked((long)0xC008000000000000UL), Math.Round(-2.5, MidpointRounding.AwayFromZero), 0);
        Near(2322, 0L, Math.Round(0.49999999999999994, MidpointRounding.AwayFromZero), 0);
        Check(2323, 1, Math.Round(2.7, MidpointRounding.ToZero) == 2 && Math.Round(2.1, MidpointRounding.ToPositiveInfinity) == 3
            && Math.Round(-2.1, MidpointRounding.ToNegativeInfinity) == -3 ? 1 : 0);
        Near(2324, 0x4002CCCCCCCCCCCDL, Math.Round(2.345, 2), 0);
        Near(2325, 0x40055C28F5C28F5CL, Math.Round(2.675, 2), 0);
        Near(2326, unchecked((long)0xBFF3333333333333UL), Math.Round(-1.25, 1), 0);
        Near(2327, 0x3FF0000000000000L, Math.Round(1.005, 2, MidpointRounding.AwayFromZero), 0);
        Near(2328, 0x3FC0A3D70A3D70A4L, Math.Round(0.125, 2, MidpointRounding.AwayFromZero), 0);
        Near(2329, unchecked((long)0xBFF3C0CC78E9F6A9UL), Math.Round(-1.23456789, 5, MidpointRounding.ToNegativeInfinity), 0);
        Near(2330, 0x3FF3C0CC78E9F6A9L, Math.Round(1.23456789, 5, MidpointRounding.ToPositiveInfinity), 0);
        // within an ulp of .NET: Sin Cos Tan (small, medium and huge arguments)
        Near(2331, 0x3FDEAEE8744B05F0L, Math.Sin(0.5), 1);
        Near(2332, unchecked((long)0xBFC210386DB6D55BUL), Math.Sin(-3), 1);
        Near(2333, unchecked((long)0xBFD6664B2568D867UL), Math.Sin(1e6), 1);
        Near(2334, unchecked((long)0xBFEB453AB76BF397UL), Math.Sin(1e22), 1);
        Near(2335, unchecked((long)0xBFEA2C16B010E385UL), Math.Sin(1e300), 1);
        Near(2336, 0x3FE14A280FB5068CL, Math.Cos(1), 1);
        Near(2337, 0x3FEBF098901C931AL, Math.Cos(1e10), 1);
        Near(2338, unchecked((long)0xBFE9A2F7EF858B7DUL), Math.Cos(-2.5), 1);
        Near(2339, 0x3FE6A09E667F3BCDL, Math.Cos(0.7853981633974483), 1);
        Near(2340, 0x3FF8EB245CBEE3A6L, Math.Tan(1), 1);
        Near(2341, 0x434D02967C31CDB5L, Math.Tan(1.5707963267948966), 1);
        Near(2342, unchecked((long)0xBFEAF406C2FC78AEUL), Math.Tan(-0.7), 1);
        Near(2343, unchecked((long)0xC004829E83F49589UL), Math.Tan(1e8), 1);
        Near(2344, unchecked((long)0xBFC23EF71254B86FUL), Math.Tan(3), 1);
        Near(2345, unchecked((long)0x8000000000000000UL), Math.Sin(negZero), 0);
        Check(2346, 1, double.IsNaN(Math.Sin(double.PositiveInfinity)) && double.IsNaN(Math.Cos(nan)) && double.IsNaN(Math.Tan(double.NegativeInfinity)) ? 1 : 0);
        // Exp Log Log10 Pow
        Near(2347, 0x4005BF0A8B145769L, Math.Exp(1), 1);
        Near(2348, 0x3FD78B56362CEF38L, Math.Exp(-1), 1);
        Near(2349, 0x7F0D945DF4F8EC8EL, Math.Exp(700), 1);
        Near(2350, 0x0000000000000055L, Math.Exp(-740), 1);
        Near(2351, 0x3FFA61298E1E069CL, Math.Exp(0.5), 1);
        Check(2352, 1, Math.Exp(710) == double.PositiveInfinity && Math.Exp(-746) == 0 && Math.Exp(0) == 1 && double.IsNaN(Math.Exp(nan)) ? 1 : 0);
        Near(2353, 0x40026BB1BBB55516L, Math.Log(10), 1);
        Near(2354, unchecked((long)0xC01BA18A998FFFA0UL), Math.Log(0.001), 1);
        Near(2355, 0x4085963447F87FB5L, Math.Log(1e300), 1);
        Near(2356, unchecked((long)0xC0874385446D71C3UL), Math.Log(double.Epsilon), 1);
        Check(2357, 1, Math.Log(0) == double.NegativeInfinity && double.IsNaN(Math.Log(-1)) && Math.Log(1) == 0 ? 1 : 0);
        Near(2358, 0x3FD34413509F79FFL, Math.Log10(2), 1);
        Near(2359, 0x4008000000000000L, Math.Log10(1000), 0);
        Near(2360, unchecked((long)0xC072C00000000000UL), Math.Log10(1e-300), 0);
        Near(2361, 0x4008000000000000L, Math.Log(8, 2), 0);
        Near(2362, 0x3FF6A09E667F3BCDL, Math.Pow(2, 0.5), 1);
        Near(2363, 0x3F847AE147AE147BL, Math.Pow(10, -2), 0);
        Near(2364, 0x48F349445C228792L, Math.Pow(1.0000001, 1e9), 1);
        Near(2365, 0x43E517168A4523FDL, Math.Pow(3, 40), 0);
        Near(2366, unchecked((long)0xC020000000000000UL), Math.Pow(-2, 3), 0);
        Near(2367, 0x0000000000000001L, Math.Pow(2, -1074), 0);
        Near(2368, 0x5219CBB4039CE341L, Math.Pow(7.5, 100), 1);
        Check(2369, 1, Math.Pow(nan, 0) == 1 && Math.Pow(1, nan) == 1 && double.IsNaN(Math.Pow(-8, 1.0 / 3)) && Math.Pow(2, 10) == 1024 ? 1 : 0);
        Check(2370, 1, Math.Pow(0.0, -1) == double.PositiveInfinity && Math.Pow(negZero, -3) == double.NegativeInfinity
            && Math.Pow(-1, double.PositiveInfinity) == 1 && Math.Pow(0.5, double.NegativeInfinity) == double.PositiveInfinity
            && Math.Pow(double.NegativeInfinity, 3) == double.NegativeInfinity && Math.Pow(double.NegativeInfinity, -2) == 0 ? 1 : 0);
        // negative: the exceptions
        T(2371, "OverflowException", MathThrows(0));
        T(2372, "ArithmeticException", MathThrows(1));
        T(2373, "ArgumentOutOfRangeException", MathThrows(2));
        T(2374, "ArgumentException", MathThrows(3));
        T(2375, "OverflowException", MathThrows(4));
        // Round with digits rounds the double's exact value (.NET 11)
        Near(2376, 0x3FE37CED916872B0L, Math.Round(0.6085, 3), 0);          // 0.60850000000000004 -> 0.609
        Near(2377, unchecked((long)0xC000FEC56D5CFAADUL), Math.Round(-2.1245, 4, MidpointRounding.ToZero), 0);   // -2.1244
        Near(2378, unchecked((long)0xBF50624DD2F1A9FCUL), Math.Round(-0.0005, 3), 0);   // -0.001
        Near(2379, unchecked((long)0x8000000000000000UL), Math.Round(-0.0004, 3), 0);   // -0
        // more than 15 digits (.NET 11 dropped the limit): exact as well
        Near(2380, 0x01AA92CB39722383L, Math.Round(1.2345e-300, 302, MidpointRounding.ToPositiveInfinity), 0);   // 1.24E-300
        Near(2381, 0x3FBF9ADD3746F65EL, Math.Round(0.12345678901234567, 20), 0);
        Near(2382, 0x3FF8000000000000L, Math.Round(1.5, int.MaxValue), 0);
        Near(2383, 0x0000000000000001L, Math.Round(5e-324, 330), 0);
        Near(2384, 0L, Math.Round(5e-21, 20, MidpointRounding.AwayFromZero), 0);   // the double is below 5e-21
        // the other integer overloads
        Check(2385, 5 + 3 - 1 - 1, Math.Abs((short)-5) + Math.Abs((sbyte)-3) + Math.Sign((short)-2) + Math.Sign((sbyte)-9));
        Check(2386, 1, Math.Max(ulong.MaxValue, 1UL) == ulong.MaxValue && Math.Min((ushort)7, (ushort)65535) == 7
            && Math.Min((sbyte)-128, (sbyte)127) == -128 && Math.Max(-1L, long.MinValue) == -1 && Math.Sign(float.NegativeInfinity) == -1 ? 1 : 0);
        T(2387, "OverflowException", MathThrows(5));
    }

    // ------------------------------------------------- 25xx  1.5 multicast delegates

    private static long dlog;

    private static void M1()
    {
        dlog = dlog * 10 + 1;
    }

    private static void M2()
    {
        dlog = dlog * 10 + 2;
    }

    private static void M3()
    {
        dlog = dlog * 10 + 3;
    }

    private static void Thrower()
    {
        dlog = dlog * 10 + 9;
        throw new InvalidOperationException("stop");
    }

    private static int R1()
    {
        dlog = dlog * 10 + 1;
        return 1;
    }

    private static int R2()
    {
        dlog = dlog * 10 + 2;
        return 2;
    }

    private static double D1()
    {
        return 1.5;
    }

    private static double D2()
    {
        return 2.5;
    }

    private static int Six(int a, int b, int c, int d, int e, int f)
    {
        dlog = dlog * 10 + (a + b + c + d + e + f) % 10;
        return a * 100000 + b * 10000 + c * 1000 + d * 100 + e * 10 + f;
    }

    private static int SixPlus(int a, int b, int c, int d, int e, int f)
    {
        dlog = dlog * 10 + 7;
        return a + b + c + d + e + f;
    }

    private delegate int CcSixArgs(int a, int b, int c, int d, int e, int f);

    private delegate long CcScale(long x);

    private sealed class CcCounter
    {
        public long Total;
        public long Factor;

        public CcCounter(long factor)
        {
            Factor = factor;
        }

        public long Add(long x)
        {
            Total = Total + x * Factor;
            dlog = dlog * 10 + Factor;
            return Total;
        }

        public void Tick()
        {
            dlog = dlog * 10 + Factor;
        }
    }

    private static long RunLog(Action? a)
    {
        dlog = 0;
        if (a != null)
            a();
        return dlog;
    }

    private static string DelegateThrows(int which)
    {
        try
        {
            if (which == 0)
            {
                Action a = M1;
                a += Thrower;
                a += M3;
                dlog = 0;
                a();
                return "no exception";
            }
            if (which == 1)
            {
                Action a = M1;
                Action<int> b = x => { };
                Delegate? c = Delegate.Combine(a, b);
                return c == null ? "null" : "combined";
            }
            Action? n = null;
            n();
            return "no exception";
        }
        catch (InvalidOperationException e)
        {
            return "InvalidOperationException " + e.Message + " " + dlog.ToString();
        }
        catch (ArgumentException)
        {
            return "ArgumentException";
        }
        catch (NullReferenceException)
        {
            return "NullReferenceException";
        }
    }

    private static void MulticastDelegates()
    {
        // the roadmap's example: subscribers in order, removal
        Action action = M1;
        action += M2;
        action += M3;
        Check(2501, 123, (int)RunLog(action));
        action -= M2;
        Check(2502, 13, (int)RunLog(action));
        // single-cast still works (regression)
        Action single = M2;
        Check(2503, 2, (int)RunLog(single));
        // Remove takes the last occurrence; a sublist; absent -> the same object
        Action twice = M1;
        twice += M2;
        twice += M1;
        Check(2504, 12, (int)RunLog(twice - (Action)M1));
        Action three = (Action)M1 + M2 + M3;
        Check(2505, 1, (int)RunLog(three - ((Action)M2 + M3)));
        Check(2506, 123, (int)RunLog(three - ((Action)M3 + M2)));             // not a contiguous sublist in that order
        Action two = (Action)M1 + M2;
        Check(2507, 1, ReferenceEquals(two - (Action)M3, two) ? 1 : 0);
        Action? none = (Action)M1 - (Action)M1;
        Check(2508, 1, none == null ? 1 : 0);
        Action? fromNull = null;
        fromNull += M1;
        Check(2509, 1, (int)RunLog(fromNull));
        fromNull -= M1;
        Check(2510, 1, fromNull == null ? 1 : 0);
        // the last subscriber's result; all run, in order
        Func<int> f = R1;
        f += R2;
        dlog = 0;
        int last = f();
        Check(2511, 2 * 1000 + 12, last * 1000 + (int)dlog);
        Func<double> fd = D1;
        fd += D2;
        T(2512, "2.5", fd().ToString());
        // invocation list
        Delegate[] list = three.GetInvocationList();
        dlog = 0;
        for (int i = 0; i < list.Length; i++)
            ((Action)list[i])();
        Check(2513, 3 * 1000 + 123, list.Length * 1000 + (int)dlog);
        Check(2514, 1, single.GetInvocationList().Length);
        // equality
        Action x1 = M1;
        Action x2 = M1;
        Check(2515, 1, x1 == x2 && !(x1 != x2) ? 1 : 0);
        Check(2516, 1, ((Action)M1 + M2) == ((Action)M1 + M2) ? 1 : 0);
        Check(2517, 0, ((Action)M1 + M2) == ((Action)M2 + M1) ? 1 : 0);
        Check(2518, 0, x1 == (Action)M2 ? 1 : 0);
        Check(2519, 1, two != x1 && x1 != null && !(x1 == null) ? 1 : 0);
        var c1 = new CcCounter(1);
        var c2 = new CcCounter(2);
        Action t1 = c1.Tick;
        Action t1b = c1.Tick;
        Action t2 = c2.Tick;
        Check(2520, 10, (t1 == t1b ? 10 : 0) + (t1 == t2 ? 1 : 0));         // same method, different target: not equal
        // instance targets and closures, many subscribers
        CcScale scale = c1.Add;
        scale += c2.Add;
        dlog = 0;
        long r = scale(5);
        Check(2521, 12 * 1000 + 10, (int)(dlog * 1000 + r));                 // c1.Total 5, c2.Total 10: last = 10
        int sum = 0;
        Action<int> add = v => sum += v;
        add += v => sum += 10 * v;
        add(3);
        Check(2522, 33, sum);
        int calls = 0;
        Action many = () => calls++;
        Action one = many;
        for (int i = 0; i < 9; i++)
            many += one;
        many();
        Check(2523, 10 * 100 + 10, calls * 100 + many.GetInvocationList().Length);
        for (int i = 0; i < 9; i++)
            many -= one;
        calls = 0;
        many();
        Check(2524, 1, calls);
        // six arguments (two on the stack) through every subscriber; a user delegate type
        CcSixArgs six = Six;
        six += SixPlus;
        dlog = 0;
        int sr = six(1, 2, 3, 4, 5, 6);
        Check(2525, 21 * 100 + 17, sr * 100 + (int)dlog);
        Func<int, int, int, int, int, int, int> six2 = Six;
        six2 += Six;
        dlog = 0;
        Check(2526, 123456, six2(1, 2, 3, 4, 5, 6));
        Check(2527, 11, (int)dlog);
        // Delegate.Combine(params), RemoveAll
        Action? cp = (Action?)Delegate.Combine(new Delegate?[] { (Action)M1, null, (Action)M2 });
        Check(2528, 12, (int)RunLog(cp));
        Action rep = (Action)M1 + M2 + M1 + M3;
        Check(2529, 23, (int)RunLog((Action?)Delegate.RemoveAll(rep, (Action)M1)));
        Check(2530, 1, Delegate.Combine(null, null) == null && Delegate.Remove(null, (Action)M1) == null ? 1 : 0);
        // negative: an exception stops the list; types must match; null invoke
        T(2531, "InvalidOperationException stop 19", DelegateThrows(0));
        T(2532, "ArgumentException", DelegateThrows(1));
        T(2533, "NullReferenceException", DelegateThrows(2));
    }

    // ------------------------------------------------- 26xx  1.6 Array.Empty<T>

#pragma warning disable CS0649   // never assigned on purpose: the tests read the default values
    private struct CcPoint
    {
        public int X;
        public int Y;
    }
#pragma warning restore CS0649

    private static int CountParams(params int[] values)
    {
        return values.Length;
    }

    private static int[] ParamsArray(params int[] values)
    {
        return values;
    }

    private static string EmptyThrows()
    {
        try
        {
            int[] e = Array.Empty<int>();
            return e[0].ToString();
        }
        catch (IndexOutOfRangeException)
        {
            return "IndexOutOfRangeException";
        }
    }

    private static void EmptyArrays()
    {
        int[] values = Array.Empty<int>();
        string[] names = Array.Empty<string>();
        Check(2601, 0, values.Length);
        Check(2602, 0, names.Length);
        // the same array every time, one per element type
        Check(2603, 1, ReferenceEquals(values, Array.Empty<int>()) ? 1 : 0);
        Check(2604, 1, ReferenceEquals(names, Array.Empty<string>()) ? 1 : 0);
        Check(2605, 0, ReferenceEquals(Array.Empty<long>(), Array.Empty<ulong>()) ? 1 : 0);
        object[] objs = Array.Empty<object>();
        CcPoint[] points = Array.Empty<CcPoint>();
        double[] ds = Array.Empty<double>();
        Check(2606, 0, objs.Length + points.Length + ds.Length + Array.Empty<CcCounter>().Length + Array.Empty<Action>().Length);
        int n = 0;
        foreach (int v in values)
            n = n + 1 + v;
        foreach (string s in names)
            n = n + 1;
        Check(2607, 0, n);
        // Roslyn's empty params array is Array.Empty<T>()
        Check(2608, 0, CountParams());
        Check(2609, 3, CountParams(1, 2, 3));
        Check(2610, 1, ReferenceEquals(ParamsArray(), ParamsArray()) && ReferenceEquals(ParamsArray(), values) ? 1 : 0);
        // generic code
        Check(2611, 1, GenericEmpty<int>() == Array.Empty<int>() && GenericEmpty<string>().Length == 0 ? 1 : 0);
        List<int> fromEmpty = new List<int>(Array.Empty<int>().Length);
        Check(2612, 0, fromEmpty.Count);
        // negative: indexing it
        T(2613, "IndexOutOfRangeException", EmptyThrows());
    }

    private static TE[] GenericEmpty<TE>()
    {
        return Array.Empty<TE>();
    }

    // ------------------------------------------------- 27xx  1.7 ValueTuple

    private static (int Min, int Max) MinMax(int[] values)
    {
        int lo = values[0];
        int hi = values[0];
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] < lo)
                lo = values[i];
            if (values[i] > hi)
                hi = values[i];
        }
        return (lo, hi);
    }

    // a struct with its own typed Equals next to the override (the
    // constrained call must take the override: ConstrainedImplOf)
    private struct CcPair
    {
        public int A;
        public int B;

        public CcPair(int a, int b)
        {
            A = a;
            B = b;
        }

        public bool Equals(CcPair other)
        {
            return A == other.A && B == other.B;
        }

        public override bool Equals(object? obj)
        {
            if (obj is CcPair p)
                return Equals(p);
            return false;
        }

        public override int GetHashCode()
        {
            return A * 31 + B;
        }
    }

    private static int SumPair((int A, int B) p)
    {
        return p.A + p.B;
    }

    private static (TA, TB) Swap<TA, TB>((TB, TA) p)
    {
        return (p.Item2, p.Item1);
    }

    private static void Tuples()
    {
        // the roadmap's example
        (int Id, string Name) person = (1, "John");
        var value = (10, "Hello");
        int id = person.Id;
        string name = person.Name;
        Check(2701, 1, id);
        T(2702, "John", name);
        Check(2703, 10, value.Item1);
        T(2704, "Hello", value.Item2);
        // assignment, mutation (fields), copy semantics
        var copy = person;
        copy.Id = 2;
        Check(2705, 1 * 10 + 2, person.Id * 10 + copy.Id);
        person = (3, "Ann");
        T(2706, "3 Ann", person.Id.ToString() + " " + person.Name);
        // deconstruction, swap
        var (lo, hi) = MinMax(new int[] { 5, -2, 9, 4 });
        Check(2707, -2 * 100 + 9, lo * 100 + hi);
        int a = 1;
        int b = 2;
        (a, b) = (b, a);
        Check(2708, 21, a * 10 + b);
        (int x, string s) = person;
        T(2709, "3Ann", x.ToString() + s);
        // as parameters, generic code
        Check(2710, 7, SumPair((3, 4)));
        var sw = Swap<string, int>((5, "five"));
        T(2711, "five5", sw.Item1 + sw.Item2.ToString());
        // == (element by element) and Equals
        var p1 = (1, "a", 2.5);
        var p2 = (1, "a", 2.5);
        var p3 = (1, "b", 2.5);
        Check(2712, 1, p1 == p2 && p1 != p3 && !(p1 == p3) ? 1 : 0);
        Check(2713, 1, p1.Equals(p2) && !p1.Equals(p3) ? 1 : 0);
        Check(2714, 1, p1.GetHashCode() == p2.GetHashCode() ? 1 : 0);
        Check(2715, 1, (1, 2).Equals((object)(1, 2)) && !(1, 2).Equals((object)(2, 1)) && !(1, 2).Equals((object)12) && !(1, 2).Equals(null) ? 1 : 0);
        // ToString as .NET
        T(2716, "(1, John)", (1, "John").ToString());
        T(2717, "(1.5, , True)", (1.5, (string?)null, true).ToString());
        T(2718, "(7)", ValueTuple.Create(7).ToString());
        // every arity, 8 and more (Rest)
        var t7 = (1, 2, 3, 4, 5, 6, 7);
        Check(2719, 28, t7.Item1 + t7.Item2 + t7.Item3 + t7.Item4 + t7.Item5 + t7.Item6 + t7.Item7);
        var t10 = (1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        Check(2720, 8 * 100 + 10, t10.Item8 * 100 + t10.Item10);
        T(2721, "(1, 2, 3, 4, 5, 6, 7, 8, 9, 10)", t10.ToString());
        Check(2722, 1, t10 == (1, 2, 3, 4, 5, 6, 7, 8, 9, 10) && t10.Equals((1, 2, 3, 4, 5, 6, 7, 8, 9, 10)) && t10 != (1, 2, 3, 4, 5, 6, 7, 8, 9, 0) ? 1 : 0);
        // ValueTuple.Create, nested tuples
        var c2 = ValueTuple.Create("k", 4L);
        T(2723, "(k, 4)", c2.ToString());
        var nested = ((1, 2), (3, "four"));
        T(2724, "((1, 2), (3, four))", nested.ToString());
        Check(2725, 3, nested.Item2.Item1);
        // in a List
        var list = new List<(int, string)>();
        list.Add((1, "one"));
        list.Add((2, "two"));
        Check(2726, 1 * 10 + 1, (list.Contains((2, "two")) ? 10 : 0) + list.IndexOf((2, "two")));
        Check(2727, 0, list.Contains((2, "TWO")) ? 1 : 0);
        T(2728, "two", list[1].Item2);
        // string == / != / Equals by text (tuple == with a string element uses them)
        string built = "ab" + 1.ToString();
        string? nul = null;
        Check(2729, 1, built == "ab1" && !(built != "ab1") && built != "ab2" && built != "ab" && "ab" != built ? 1 : 0);
        Check(2730, 1, nul == null && nul != "x" && "x" != nul && string.Equals(nul, null) && !string.Equals(built, nul) ? 1 : 0);
        Check(2731, 1, built.Equals("ab1") && string.Equals(built, "ab" + "1") && !built.Equals("AB1") ? 1 : 0);
        var pairs = new List<CcPair>();
        pairs.Add(new CcPair(1, 2));
        pairs.Add(new CcPair(3, 4));
        Check(2732, 1 * 10 + 1, (pairs.Contains(new CcPair(3, 4)) ? 10 : 0) + pairs.IndexOf(new CcPair(3, 4)));
    }

    // ------------------------------------------- 28xx  1.8 KeyValuePair

    private static KeyValuePair<string, int> Bump(KeyValuePair<string, int> kv)
    {
        return new KeyValuePair<string, int>(kv.Key + "!", kv.Value + 1);
    }

    private static string KeyOf<TK, TV>(KeyValuePair<TK, TV> kv)
    {
        return kv.Key!.ToString()!;
    }

    private static void KeyValuePairs()
    {
        // the roadmap's example
        KeyValuePair<string, int> item = new("Age", 30);
        Check(2801, 30, item.Value);
        T(2802, "Age", item.Key);
        // value-type semantics: a copy is its own; by value into a method
        var copy = item;
        item = new KeyValuePair<string, int>("Year", 2026);
        T(2803, "Age 30 / Year 2026", copy.Key + " " + copy.Value.ToString() + " / " + item.Key + " " + item.Value.ToString());
        var bumped = Bump(copy);
        T(2804, "Age! 31 Age 30", bumped.Key + " " + bumped.Value.ToString() + " " + copy.Key + " " + copy.Value.ToString());
        // deconstruction, Create, generic code
        var (k, v) = KeyValuePair.Create("x", 2.5);
        T(2805, "x2.5", k + v.ToString());
        Check(2806, 1, KeyOf(KeyValuePair.Create(42, "v")) == "42" ? 1 : 0);
        // ToString, Equals, GetHashCode
        T(2807, "[Age, 30]", copy.ToString());
        T(2808, "[, 1]", new KeyValuePair<string?, int>(null, 1).ToString());
        var e1 = new KeyValuePair<string, int>("a" + 1.ToString(), 5);
        var e2 = new KeyValuePair<string, int>("a1", 5);
        Check(2809, 1, e1.Equals(e2) && !e1.Equals(new KeyValuePair<string, int>("a1", 6)) && e1.GetHashCode() == e2.GetHashCode() ? 1 : 0);
        // default, an array and a List of pairs
        KeyValuePair<int, int> dflt = default;
        Check(2810, 0, dflt.Key + dflt.Value);
        var arr = new KeyValuePair<int, string>[3];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = new KeyValuePair<int, string>(i * 10, "n" + i.ToString());
        T(2811, "20 n2", arr[2].Key.ToString() + " " + arr[2].Value);
        var list = new List<KeyValuePair<string, int>>();
        list.Add(KeyValuePair.Create("one", 1));
        list.Add(KeyValuePair.Create("two", 2));
        int sum = 0;
        foreach (var (lk, lv) in list)
            sum += (lk == "one" ? 30 : 0) + (lk == "two" ? 30 : 0) + lv;
        Check(2812, 30 + 1 + 30 + 2, sum);
        Check(2813, 1, list.IndexOf(new KeyValuePair<string, int>("two", 2)));
    }

    // ============================================ Phase 2: object model

    private interface ICcPet
    {
        string Sound();
    }

    private class CcAnimal
    {
        public virtual string Name() { return "animal"; }
    }

    private class CcDog : CcAnimal, ICcPet
    {
        public override string Name() { return "dog"; }
        public string Sound() { return "woof"; }
    }

    private class CcCat : CcAnimal, ICcPet
    {
        public override string Name() { return "cat"; }
        public string Sound() { return "meow"; }
    }

    private static string ElemName<TA>()
    {
        return new TA[1].GetType().Name;
    }

    private static object AsObject(object o)
    {
        return o;
    }

    // ------------------------------------------- 31xx  2.1 array type metadata

    private static void ArrayTypes()
    {
        int[] ints = new int[3];
        string[] strs = new string[2];
        CcDog[] dogs = new CcDog[2];
        T(3101, "Int32[]", typeof(int[]).Name);
        T(3102, "System.Int32[]", typeof(int[]).FullName!);
        Check(3103, 1, ints.GetType() == typeof(int[]) && ints.GetType() != typeof(long[]) && ints.GetType() != typeof(uint[]) ? 1 : 0);
        T(3104, "String[] Double[] Byte[] Char[] Boolean[] Object[]", strs.GetType().Name + " " + new double[1].GetType().Name + " " + new byte[1].GetType().Name
            + " " + new char[1].GetType().Name + " " + new bool[1].GetType().Name + " " + new object[1].GetType().Name);
        T(3105, "CcDog[] CcPoint[]", dogs.GetType().Name + " " + new CcPoint[1].GetType().Name);
        int[][] jagged = new int[2][];
        jagged[0] = new int[4];
        T(3106, "Int32[][] Int32[]", jagged.GetType().Name + " " + jagged[0].GetType().Name);
        Check(3107, 1, jagged.GetType().GetElementType() == typeof(int[]) && typeof(int[]).GetElementType() == typeof(int) && typeof(string).GetElementType() == null ? 1 : 0);
        Check(3108, 1, typeof(int[]).IsArray && typeof(int[][]).IsArray && !typeof(int).IsArray && !typeof(CcDog).IsArray ? 1 : 0);
        // System.Array members
        Array a = new long[5];
        Check(3109, 5 * 10 + 1, a.Length * 10 + a.Rank);
        // an array through object: GetType, ToString, Equals, GetHashCode
        object o = ints;
        Check(3110, 1, o.GetType() == typeof(int[]) ? 1 : 0);
        T(3111, "System.Int32[]", o.ToString()!);
        T(3112, "System.String[]", AsObject(strs).ToString()!);
        Check(3113, 1, o.Equals(ints) && !o.Equals(new int[3]) && o.GetHashCode() == ints.GetHashCode() ? 1 : 0);
        // empty arrays, generic code, the element type in generic code
        Check(3114, 1, Array.Empty<string>().GetType() == typeof(string[]) && Array.Empty<CcDog>().GetType() == typeof(CcDog[]) ? 1 : 0);
        T(3115, "Int32[] String[] CcDog[] Int32[][]", ElemName<int>() + " " + ElemName<string>() + " " + ElemName<CcDog>() + " " + ElemName<int[]>());
        // typeof(T[]) equality and identity across allocations
        Check(3116, 1, new int[1].GetType() == new int[9].GetType() && new CcDog[0].GetType() == dogs.GetType() ? 1 : 0);
        // array initializers keep their type
        int[] init = { 1, 2, 3 };
        string[] sinit = { "a", "b" };
        Check(3117, 1, init.GetType() == typeof(int[]) && sinit.GetType() == typeof(string[]) ? 1 : 0);
    }

    // ------------------------------------------- 32xx  2.2 array covariance

    private static int StoreThrows(object[] target, int index, object? value)
    {
        try
        {
            target[index] = value;
            return 0;
        }
        catch (ArrayTypeMismatchException)
        {
            return 1;
        }
    }

    private static int StoreAnimalThrows(CcAnimal[] target, int index, CcAnimal? value)
    {
        try
        {
            target[index] = value!;
            return 0;
        }
        catch (ArrayTypeMismatchException)
        {
            return 1;
        }
    }

    private static int StoreStringThrows(object[] target, string value)
    {
        try
        {
            target[0] = value;
            return 0;
        }
        catch (ArrayTypeMismatchException)
        {
            return 1;
        }
    }

    private static void ArrayCovariance()
    {
        // the roadmap's example
        string[] strings = new string[10];
        object[] objects = strings;
        Check(3201, 1, objects.Length == 10 && objects.GetType() == typeof(string[]) ? 1 : 0);
        objects[0] = "Hello";
        Check(3202, 0, StoreStringThrows(objects, "world"));
        Check(3203, 1, StoreThrows(objects, 1, new object()));
        T(3204, "world", strings[0]);
        // a class hierarchy
        CcAnimal[] animals = new CcDog[2];
        animals[0] = new CcDog();
        Check(3205, 0, StoreAnimalThrows(animals, 1, new CcDog()));
        Check(3206, 1, StoreAnimalThrows(animals, 1, new CcCat()));
        Check(3207, 1, StoreAnimalThrows(animals, 1, new CcAnimal()));
        T(3209, "dog", animals[0].Name());
        // a real object[] takes everything, arrays included
        object[] real = new object[3];
        Check(3210, 0, StoreThrows(real, 0, new CcCat()) + StoreThrows(real, 1, new int[2]) + StoreStringThrows(real, "s"));
        // an array of arrays: int[][] is an object[] of int[]
        object[] arrays = new int[2][];
        Check(3211, 0, StoreThrows(arrays, 0, new int[1]));
        Check(3212, 1, StoreThrows(arrays, 1, new long[1]));
        Check(3213, 1, StoreThrows(arrays, 1, new CcDog()));
        Check(3214, 1, StoreStringThrows(arrays, "no"));
        // a string into an array of a class, an object into string[]
        object[] dogsAsObjects = new CcDog[1];
        Check(3215, 1, StoreStringThrows(dogsAsObjects, "no"));
        Check(3216, 1, StoreThrows(dogsAsObjects, 0, new CcCat()));
        Check(3217, 0, StoreThrows(dogsAsObjects, 0, new CcDog()));
        // interface element type: a Dog[] seen as ICcPet[]
        ICcPet[] pets = new CcDog[1];
        Check(3218, 1, pets.GetType() == typeof(CcDog[]) ? 1 : 0);
        int petThrows = 0;
        try
        {
            pets[0] = new CcCat();
        }
        catch (ArrayTypeMismatchException)
        {
            petThrows = 1;
        }
        Check(3219, 1, petThrows);
        pets[0] = new CcDog();
        T(3220, "woof", pets[0].Sound());
        // the store that throws leaves the element unchanged
        Check(3221, 1, animals[1] is CcDog ? 1 : 0);
        Check(3208, 0, StoreAnimalThrows(animals, 1, null));
        // an interface element type: implementers only
        object[] petsAsObjects = new ICcPet[2];
        Check(3223, 0, StoreThrows(petsAsObjects, 0, new CcCat()) + StoreThrows(petsAsObjects, 1, new CcDog()));
        Check(3224, 1, StoreThrows(petsAsObjects, 0, new CcAnimal()));
        Check(3225, 1, StoreThrows(petsAsObjects, 0, new int[1]));
        T(3226, "meow", ((ICcPet)petsAsObjects[0]).Sound());
        // nulls store anywhere
        Check(3222, 0, StoreThrows(objects, 2, null) + StoreThrows(arrays, 0, null));
    }

    // ------------------------------------------- 33xx  2.3 array casts

    private static string Kind(object? value)
    {
        return value switch
        {
            null => "null",
            string[] s => "string[" + s.Length.ToString() + "]",
            int[] i => "int[" + i.Length.ToString() + "]",
            CcAnimal[] an => "animal[" + an.Length.ToString() + "]",
            object[] ob => "object[" + ob.Length.ToString() + "]",
            Array => "array",
            _ => "other",
        };
    }

    private static void ArrayCasts()
    {
        // the roadmap's example
        object value = new string[10];
        bool result = value is string[];
        string[] strings = (string[])value;
        Check(3301, 1, result && strings.Length == 10 ? 1 : 0);
        Check(3302, 1, value is object[] && !(value is int[]) && !(value is CcDog[]) ? 1 : 0);
        int castFailed = 0;
        try
        {
            int[] wrong = (int[])value;
            castFailed = wrong.Length;
        }
        catch (InvalidCastException)
        {
            castFailed = -1;
        }
        Check(3303, -1, castFailed);
        // covariance in casts
        object dogs = new CcDog[3];
        Check(3304, 1, dogs is CcAnimal[] && dogs is ICcPet[] && dogs is object[] && !(dogs is CcCat[]) ? 1 : 0);
        CcAnimal[] asAnimals = (CcAnimal[])dogs;
        Check(3305, 3, asAnimals.Length);
        object nested = new CcDog[2][];
        Check(3306, 1, nested is CcAnimal[][] && nested is object[] && !(nested is CcAnimal[]) && !(nested is int[][]) ? 1 : 0);
        // value-type arrays are invariant
        object ints = new int[4];
        Check(3307, 1, ints is int[] && !(ints is object[]) && !(ints is long[]) && !(ints is short[]) ? 1 : 0);
        // as, null, non-arrays
        Check(3308, 1, (value as string[]) != null && (ints as string[]) == null && (AsObject(5) as int[]) == null ? 1 : 0);
        object? nothing = null;
        Check(3309, 1, !(nothing is string[]) && (string[]?)nothing == null ? 1 : 0);
        Check(3310, 1, !(AsObject(new CcCat()) is CcAnimal[]) && !(AsObject(7) is int[]) ? 1 : 0);
        // an array is a System.Array and an object, never one of its element's types
        Check(3311, 1, dogs is Array && !(dogs is CcAnimal) && !(dogs is ICcPet) && !(AsObject(new CcDog()) is Array) ? 1 : 0);
        int castToClass = 0;
        try
        {
            CcAnimal wrong = (CcAnimal)dogs;
            castToClass = wrong == null ? 2 : 1;
        }
        catch (InvalidCastException)
        {
            castToClass = -1;
        }
        Check(3312, -1, castToClass);
        // unbox of an array
        int unboxed = 0;
        try
        {
            unboxed = (int)ints;
        }
        catch (InvalidCastException)
        {
            unboxed = -1;
        }
        Check(3313, -1, unboxed);
        // pattern matching
        T(3314, "string[10] int[4] animal[3] object[2] array null other",
            Kind(value) + " " + Kind(ints) + " " + Kind(dogs) + " " + Kind(nested) + " " + Kind(new double[1]) + " " + Kind(null) + " " + Kind(AsObject(new CcCat())));
        // a cast back down after an upcast through object[]
        object[] up = new string[] { "x", "y" };
        string[] down = (string[])up;
        T(3315, "xy", down[0] + down[1]);
        // same-size integers that differ only in sign are one array type to
        // the runtime (ECMA I.8.7.1), an enum counts as its underlying type;
        // bool and char stay their own, and GetType keeps the real type
        Check(3316, 1, AsObject(new int[1]) is uint[] && AsObject(new ulong[1]) is long[] && AsObject(new byte[1]) is sbyte[]
            && AsObject(new short[1]) is ushort[] && AsObject(new nint[1]) is nuint[] ? 1 : 0);
        Check(3317, 1, !(AsObject(new int[1]) is long[]) && !(AsObject(new bool[1]) is byte[]) && !(AsObject(new char[1]) is ushort[])
            && !(AsObject(new byte[1]) is bool[]) && !(AsObject(new float[1]) is int[]) && !(AsObject(new nint[1]) is long[]) ? 1 : 0);
        Check(3318, 1, AsObject(new CcColor[2]) is int[] && AsObject(new CcColor[2]) is uint[] && AsObject(new int[2]) is CcColor[]
            && !(AsObject(new CcColor[2]) is long[]) && !(AsObject(new CcColor[2]) is CcShade[]) ? 1 : 0);
        uint[] asUint = (uint[])AsObject(new int[] { -1, 2 });
        Check(3319, 1, asUint[0] == 0xFFFFFFFFu && asUint[1] == 2 && asUint.GetType() == typeof(int[]) ? 1 : 0);
        Check(3320, 1, AsObject(new uint[1][]) is int[][] && !(AsObject(new uint[1][]) is long[][]) ? 1 : 0);
        // an array is never one of the program's own interfaces (as .NET)
        Check(3321, 1, !(AsObject(new CcDog[1]) is ICcPet) && !(AsObject(new int[1]) is ICcPet) && (AsObject(new int[1]) as ICcPet) == null ? 1 : 0);
        // .NET arrays implement IEnumerable, IList<T>, ...; Magnos arrays do not:
        // the answer is the CLR's `true` or NotSupportedException, never `false`
        Check(3322, 1, ArrayIfaceAnswer(new int[2]) != 0 && ArrayIfaceAnswer(new string[1]) != 0 ? 1 : 0);
    }

    private static int ArrayIfaceAnswer(object array)
    {
        try
        {
            return array is System.Collections.IEnumerable ? 1 : 0;
        }
        catch (NotSupportedException)
        {
            return 2;
        }
    }

    private enum CcColor
    {
        Red,
        Green,
    }

    private enum CcShade : long
    {
        Light,
        Dark,
    }

    // ------------------------------------------- 34xx  2.4 generic interface dispatch

    private interface IStore<T>
    {
        void Save(T value);
        string Last();
    }

    private sealed class CcStore : IStore<int>, IStore<long>
    {
        private string log = "";
        public void Save(int value) { log = log + "i" + value.ToString(); }
        public void Save(long value) { log = log + "L" + value.ToString(); }
        string IStore<int>.Last() { return "int:" + log; }
        string IStore<long>.Last() { return "long:" + log; }
        public string Log() { return log; }
    }

    private interface IGet<T>
    {
        T Get();
    }

    private sealed class CcGetBoth : IGet<int>, IGet<string>
    {
        int IGet<int>.Get() { return 42; }
        string IGet<string>.Get() { return "forty-two"; }
    }

    private class CcStoreBase : IStore<int>
    {
        protected string log = "";
        public virtual void Save(int value) { log = log + "b" + value.ToString(); }
        public string Last() { return log; }
    }

    private sealed class CcStoreDerived : CcStoreBase, IStore<string>
    {
        public override void Save(int value) { log = log + "d" + value.ToString(); }
        public void Save(string value) { log = log + "s" + value; }
    }

    private sealed class CcCompareBoth : IComparable<int>, IComparable<string>
    {
        public int CompareTo(int other) { return other > 5 ? -1 : 1; }
        public int CompareTo(string? other) { return other == "x" ? 0 : 7; }
    }

    private sealed class CcEqBoth : IEquatable<int>, IEquatable<long>
    {
        public bool Equals(int other) { return other == 1; }
        public bool Equals(long other) { return other == 2L; }
    }

    private interface IProduce<out T>
    {
        T Make();
    }

    private sealed class CcDogMaker : IProduce<CcDog>
    {
        public CcDog Make() { return new CcDog(); }
    }

    private interface IConsume<in T>
    {
        string Take(T value);
    }

    private sealed class CcAnimalTaker : IConsume<CcAnimal>
    {
        public string Take(CcAnimal value) { return "took " + value.Name(); }
    }

    private static void SaveVia<TV>(IStore<TV> store, TV value)
    {
        store.Save(value);
    }

    private static TV GetVia<TV>(IGet<TV> g)
    {
        return g.Get();
    }

    private static void GenericInterfaces()
    {
        // the roadmap's example
        var store = new CcStore();
        IStore<int> si = store;
        IStore<long> sl = store;
        si.Save(1);
        sl.Save(2L);
        store.Save(3);
        store.Save(4L);
        T(3401, "i1L2i3L4", store.Log());
        T(3402, "int:i1L2i3L4 long:i1L2i3L4", si.Last() + " " + sl.Last());
        SaveVia<int>(store, 5);
        SaveVia<long>(store, 6L);
        T(3403, "i1L2i3L4i5L6", store.Log());
        // the same method name and signature but the return type: explicit both
        var both = new CcGetBoth();
        Check(3404, 42, ((IGet<int>)both).Get());
        T(3405, "forty-two", ((IGet<string>)both).Get());
        T(3406, "42 forty-two", GetVia<int>(both).ToString() + " " + GetVia<string>(both));
        // through object: casts and is to each closed interface
        object o = both;
        Check(3407, 1, o is IGet<int> && o is IGet<string> && !(o is IGet<long>) && !(o is IStore<int>) ? 1 : 0);
        object os = store;
        Check(3408, 1, os is IStore<int> && os is IStore<long> && !(os is IStore<string>) ? 1 : 0);
        // a base implements one instantiation, the derived class another (+ an override)
        var derived = new CcStoreDerived();
        IStore<int> di = derived;
        IStore<string> ds = derived;
        di.Save(7);
        ds.Save("x");
        SaveVia<int>(derived, 8);
        T(3409, "d7sxd8", derived.Last());
        T(3410, "d7sxd8", ds.Last() == di.Last() ? di.Last() : "differ");
        // corlib generic interfaces, two instantiations each
        var cmp = new CcCompareBoth();
        IComparable<int> ci = cmp;
        IComparable<string> cs = cmp;
        Check(3411, 1 * 100 + -1 * 10 + 0, ci.CompareTo(3) * 100 + ci.CompareTo(9) * 10 + cs.CompareTo("x"));
        Check(3412, 7, cs.CompareTo("y"));
        var eq = new CcEqBoth();
        IEquatable<int> ei = eq;
        IEquatable<long> el = eq;
        Check(3413, 1, ei.Equals(1) && !ei.Equals(2) && el.Equals(2L) && !el.Equals(1L) ? 1 : 0);
        // variance: an IProduce<Dog> is an IProduce<Animal>, an IConsume<Animal> an IConsume<Dog>
        IProduce<CcDog> pd = new CcDogMaker();
        IProduce<CcAnimal> pa = pd;
        T(3414, "dog", pa.Make().Name());
        IConsume<CcAnimal> ta = new CcAnimalTaker();
        IConsume<CcDog> td = ta;
        T(3415, "took dog", td.Take(new CcDog()));
        object po = pd;
        Check(3416, 1, po is IProduce<CcAnimal> && po is IProduce<object> && !(po is IProduce<CcCat>) && !(po is IProduce<string>) ? 1 : 0);
        object to = ta;
        Check(3417, 1, to is IConsume<CcDog> && to is IConsume<CcCat> && !(to is IConsume<object>) ? 1 : 0);
        // corlib variant interfaces: IEnumerable<out T> / IEnumerator<out T>, IComparer<in T>
        var dogs = new List<CcDog>();
        dogs.Add(new CcDog());
        dogs.Add(new CcDog());
        IEnumerable<CcAnimal> animals = dogs;
        string names = "";
        foreach (var a in animals)
            names = names + a.Name() + ";";
        T(3418, "dog;dog;", names);
        IEnumerable<object> objects = dogs;
        int count = 0;
        foreach (var ob in objects)
            count = count + (ob is CcDog ? 1 : 0);
        Check(3419, 2, count);
        IComparer<CcDog> byName = new CcAnimalOrder();
        Check(3420, 0, byName.Compare(new CcDog(), new CcDog()));
        // a variant interface through a generic method
        T(3421, "dog", MakeVia<CcAnimal>(new CcDogMaker()).Name());
        // corlib generic interface instantiations are distinct types at run time
        object ints = new List<int>();
        Check(3422, 1, ints is IEnumerable<int> && !(ints is IEnumerable<long>) && !(ints is IEnumerable<string>) && !(ints is IEnumerable<CcDog>) ? 1 : 0);
        object dogList = dogs;
        Check(3423, 1, dogList is IEnumerable<CcAnimal> && dogList is IEnumerable<object> && dogList is IReadOnlyList<CcAnimal>
            && !(dogList is IEnumerable<CcCat>) && !(dogList is IList<CcAnimal>) && dogList is IList<CcDog> ? 1 : 0);
        IEnumerable<CcAnimal> castBack = (IEnumerable<CcAnimal>)dogList;
        int castCount = 0;
        foreach (var a in castBack)
            castCount = castCount + (a.Name() == "dog" ? 1 : 0);
        Check(3424, 2, castCount);
        int badCast = 0;
        try
        {
            var wrong = (IEnumerable<CcCat>)dogList;
            badCast = wrong == null ? 2 : 1;
        }
        catch (InvalidCastException)
        {
            badCast = -1;
        }
        Check(3425, -1, badCast);
        // a class's own virtual overloads of one parameter count: one slot each
        CcOverBase over = new CcOverDerived();
        T(3426, "int dlong str", over.F(1) + " " + over.F(1L) + " " + over.F("s"));
        CcOverBase plain = new CcOverBase();
        T(3427, "int long str", plain.F(1) + " " + plain.F(1L) + " " + plain.F("s"));
        // array type arguments: an IEnumerable<Dog[]> is an IEnumerable<Animal[]>
        var dogArrays = new List<CcDog[]>();
        dogArrays.Add(new CcDog[2]);
        IEnumerable<CcAnimal[]> animalArrays = dogArrays;
        int arrLen = 0;
        foreach (var arr in animalArrays)
            arrLen = arrLen + arr.Length;
        Check(3428, 2, arrLen);
        // a variance through string's interfaces: .NET's answer, or
        // NotSupportedException (Magnos strings implement no interfaces) - never a crash
        Check(3429, 1, StringVarianceAnswer() is 1 or 2 ? 1 : 0);
    }

    private static int StringVarianceAnswer()
    {
        var words = new List<string>();
        words.Add("b");
        try
        {
            IEnumerable<IComparable<string>> comparables = words;
            int n = 0;
            foreach (var c in comparables)
                n = n + (c.CompareTo("a") > 0 ? 1 : 0);
            return n;
        }
        catch (NotSupportedException)
        {
            return 2;
        }
    }

    private class CcOverBase
    {
        public virtual string F(int v) { return "int"; }
        public virtual string F(long v) { return "long"; }
        public virtual string F(string v) { return "str"; }
    }

    private sealed class CcOverDerived : CcOverBase
    {
        public override string F(long v) { return "dlong"; }
    }

    private sealed class CcAnimalOrder : IComparer<CcAnimal>
    {
        public int Compare(CcAnimal? x, CcAnimal? y) { return string.Equals(x!.Name(), y!.Name()) ? 0 : 1; }
    }

    private static TA MakeVia<TA>(IProduce<TA> producer)
    {
        return producer.Make();
    }

    // ------------------------------------------------------------ 35xx  2.5 Nullable<T>

    private struct CcMoney
    {
        public long Cents;
        public CcMoney(long cents) { Cents = cents; }
        public override string ToString() { return "$" + Cents.ToString(); }
    }

    private sealed class CcHolder
    {
        public int? Count;
        public double? Ratio;
    }

    private static TN OrDefault<TN>(TN? value, TN fallback) where TN : struct
    {
        return value ?? fallback;
    }

    private static bool HasIt<TN>(TN? value) where TN : struct
    {
        return value.HasValue;
    }

    private static TN? Wrap<TN>(TN value) where TN : struct
    {
        return value;
    }

    private static string Describe(object? o)
    {
        return o switch
        {
            null => "null",
            int i => "int " + i.ToString(),
            long l => "long " + l.ToString(),
            _ => "other",
        };
    }

    private static void Nullables()
    {
        // the roadmap's example
        int? value = null;
        bool hasValue = value.HasValue;
        int result = value ?? 10;
        int? another = 20;
        Check(3501, 1, !hasValue && result == 10 && another.Value == 20 ? 1 : 0);
        // equality between nullables (lifted ==, !=)
        int? five = 5, otherFive = 5, six = 6, none = null, none2 = null;
        Check(3502, 1, five == otherFive && five != six && none == none2 && five != none && !(none == five) ? 1 : 0);
        // lifted comparisons: false whenever one side has no value
        Check(3503, 1, five < six && six > five && five <= otherFive && !(none < five) && !(none >= five) && !(five > none) ? 1 : 0);
        // lifted arithmetic and ++
        int? sum = five + six;
        int? product = five * none;
        int? counter = 1;
        counter++;
        Check(3504, 1, sum == 11 && !product.HasValue && counter == 2 ? 1 : 0);
        // ToString / Equals / GetHashCode
        T(3505, "5||-3", five.ToString() + "|" + none.ToString() + "|" + ((int?)(-3)).ToString());
        Check(3506, 1, five.Equals(5) && !five.Equals(6) && none.Equals(null) && !none.Equals(5) && !five.Equals(null) ? 1 : 0);
        Check(3507, 1, five.GetHashCode() == 5.GetHashCode() && none.GetHashCode() == 0 ? 1 : 0);
        Check(3508, 1, five.Equals((object)otherFive) && !five.Equals((object)6L) ? 1 : 0);
        // boxing: no value -> null, a value -> the boxed T (GetType is Int32)
        object? boxedFive = five;
        object? boxedNone = none;
        Check(3509, 1, boxedNone == null && boxedFive != null && boxedFive.GetType() == typeof(int) && boxedFive is int ? 1 : 0);
        T(3510, "System.Int32", boxedFive!.GetType().FullName!);
        // unboxing and as / is
        object fortyTwo = 42;
        int? asNullable = fortyTwo as int?;
        int? asWrong = AsObject(7L) as int?;
        Check(3511, 1, asNullable == 42 && !asWrong.HasValue && (AsObject("s".Length) as int?) == 1 ? 1 : 0);
        Check(3512, 1, fortyTwo is int? && !(AsObject(7L) is int?) ? 1 : 0);
        int? maybe = fortyTwo as int?;
        int patterned = maybe is int matched ? matched : -1;
        Check(3513, 42, patterned);
        int badUnbox = 0;
        try
        {
            int? wrong = (int?)AsObject(7L);
            badUnbox = wrong.HasValue ? 1 : 2;
        }
        catch (InvalidCastException)
        {
            badUnbox = -1;
        }
        Check(3514, -1, badUnbox);
        T(3515, "null int 5 long 9", Describe(none) + " " + Describe(five) + " " + Describe((long?)9));
        // other underlying types
        double? half = 0.5;
        double? noDouble = null;
        Check(3516, 1, half * 2 == 1.0 && !(noDouble * 2).HasValue && (noDouble ?? 1.5) == 1.5 ? 1 : 0);
        CcColor? color = CcColor.Green;
        CcColor? noColor = null;
        Check(3517, 1, color == CcColor.Green && noColor != CcColor.Red && (noColor ?? CcColor.Red) == CcColor.Red ? 1 : 0);
        CcMoney? money = new CcMoney(250);
        CcMoney? noMoney = null;
        T(3518, "$250|", money.ToString() + "|" + noMoney.ToString());
        Check(3519, 250, (int)money.Value.Cents);
        long? bigOne = long.MaxValue;
        Check(3520, 1, bigOne == long.MaxValue && bigOne.Value.ToString() == "9223372036854775807" ? 1 : 0);
        // bool? three-valued logic
        bool? yes = true, no = false, unknown = null;
        Check(3521, 1, (yes & unknown) == null && (no & unknown) == false && (yes | unknown) == true && (no | unknown) == null ? 1 : 0);
        Check(3522, 1, (yes ^ no) == true && (unknown ^ yes) == null && !(unknown == true) && (unknown ?? false) == false ? 1 : 0);
        // generic code over T? (T : struct)
        Check(3523, 1, OrDefault<int>(null, 4) == 4 && OrDefault<int>(8, 4) == 8 && OrDefault<double>(null, 2.5) == 2.5 ? 1 : 0);
        Check(3524, 1, HasIt<long>(3L) && !HasIt<CcMoney>(null) && Wrap(7).Value == 7 && Wrap(new CcMoney(1)).HasValue ? 1 : 0);
        // arrays, lists and fields of nullables; default
        int?[] slots = new int?[3];
        slots[1] = 9;
        Check(3525, 1, !slots[0].HasValue && slots[1] == 9 && !slots[2].HasValue && slots.GetType() == typeof(int?[]) ? 1 : 0);
        var list = new List<int?>();
        list.Add(1);
        list.Add(null);
        list.Add(3);
        int listSum = 0, listNulls = 0;
        foreach (var item in list)
        {
            if (item.HasValue)
                listSum = listSum + item.Value;
            else
                listNulls = listNulls + 1;
        }
        Check(3526, 1, listSum == 4 && listNulls == 1 && list.Contains(null) && list.IndexOf(3) == 2 ? 1 : 0);
        var holder = new CcHolder();
        Check(3527, 1, !holder.Count.HasValue && !holder.Ratio.HasValue ? 1 : 0);
        holder.Count = 12;
        holder.Ratio = 0.25;
        Check(3528, 1, holder.Count == 12 && holder.Ratio == 0.25 ? 1 : 0);
        int? defaulted = default;
        Check(3529, 1, !defaulted.HasValue && default(int?) == null ? 1 : 0);
        // typeof(int?) and the underlying type
        T(3530, "Nullable`1 List`1 IProduce`1 KeyValuePair`2 ValueTuple`2", typeof(int?).Name + " " + typeof(List<int>).Name + " " + typeof(IProduce<CcDog>).Name
            + " " + typeof(KeyValuePair<int, string>).Name + " " + typeof((int, long)).Name);
        T(3533, "Nullable`1[] List`1[]", new int?[1].GetType().Name + " " + new List<int>[1].GetType().Name);
        // conversions: implicit T -> T?, explicit T? -> T (InvalidOperationException when none)
        int explicitBack = (int)five;
        int noneCast = 0;
        try
        {
            noneCast = (int)none;
        }
        catch (InvalidOperationException)
        {
            noneCast = -1;
        }
        Check(3531, 1, explicitBack == 5 && noneCast == -1 ? 1 : 0);
        // GetValueOrDefault, null-conditional with nullable results
        CcHolder? nobody = null;
        int? viaNobody = nobody?.Count;
        Check(3532, 1, !viaNobody.HasValue && (holder?.Count ?? 0) == 12 && none.GetValueOrDefault() == 0 && none.GetValueOrDefault(3) == 3 ? 1 : 0);
    }

    // ------------------------------------------------------------ 36xx  2.6 generic value types

    private struct GvPair<TA, TB>
    {
        public TA First;
        public TB Second;
        public GvPair(TA first, TB second) { First = first; Second = second; }
        public override string ToString() { return "<" + First!.ToString() + "," + Second!.ToString() + ">"; }
        public override bool Equals(object? obj) { return obj is GvPair<TA, TB> o && Equals(First, o.First) && Equals(Second, o.Second); }
        public override int GetHashCode() { return First!.GetHashCode() * 31 + Second!.GetHashCode(); }
        public GvPair<TB, TA> Swap() { return new GvPair<TB, TA>(Second, First); }
    }

    private struct GvBig<T>
    {
        public T A, B, C, D;
        public GvBig(T a, T b, T c, T d) { A = a; B = b; C = c; D = d; }
    }

    private struct GvCounter<T>
    {
        public static int Made;
        public T Value;
        public static GvCounter<T> Make(T v) { Made = Made + 1; return new GvCounter<T> { Value = v }; }
    }

    private interface IGvValue<T>
    {
        T Get();
        void Set(T value);
    }

    private struct GvCell<T> : IGvValue<T>
    {
        private T value;
        public T Get() { return value; }
        public void Set(T v) { value = v; }
    }

    private sealed class GvHolder<T> where T : struct
    {
        public GvPair<T, T> Both;
        public T?[] Slots = new T?[2];
    }

    private static TV ReadVia<TC, TV>(TC cell) where TC : IGvValue<TV>
    {
        return cell.Get();
    }

    private static TC SetVia<TC, TV>(TC cell, TV value) where TC : IGvValue<TV>
    {
        cell.Set(value);
        return cell;
    }

    private static GvBig<long> MakeBig(long seed)
    {
        return new GvBig<long>(seed, seed + 1, seed + 2, seed + 3);
    }

    private static void Bump(GvPair<int, long> p)
    {
        p.First = p.First + 100;
    }

    private static void BumpRef(ref GvPair<int, long> p)
    {
        p.First = p.First + 100;
    }

    private static unsafe void GenericStructs()
    {
        // layout, alignment, size (sequential, natural alignment)
        Check(3601, 16, sizeof(GvPair<byte, long>));
        Check(3602, 8, sizeof(GvPair<int, int>));
        Check(3603, 2, sizeof(GvPair<byte, byte>));
        Check(3604, 16, sizeof(GvPair<long, byte>));
        Check(3605, 12, sizeof(GvPair<int, GvPair<short, int>>));
        Check(3606, 32, sizeof(GvBig<long>));
        Check(3607, 24, sizeof(GvPair<GvPair<byte, long>, byte>));
        // fields at their offsets: written and read back through every instantiation
        var mixed = new GvPair<byte, long>(7, 1L << 40);
        Check(3608, 1, mixed.First == 7 && mixed.Second == 1L << 40 ? 1 : 0);
        var nested = new GvPair<GvPair<short, int>, GvPair<double, byte>>(new GvPair<short, int>(-3, 99), new GvPair<double, byte>(2.5, 200));
        Check(3609, 1, nested.First.First == -3 && nested.First.Second == 99 && nested.Second.First == 2.5 && nested.Second.Second == 200 ? 1 : 0);
        T(3610, "<<-3,99>,<2.5,200>>", nested.ToString());
        // copy semantics
        var orig = new GvPair<int, long>(1, 2);
        var copy = orig;
        copy.First = 50;
        Bump(orig);
        Check(3611, 1, orig.First == 1 && copy.First == 50 ? 1 : 0);
        BumpRef(ref orig);
        Check(3612, 101, orig.First);
        var bigs = new GvBig<long>[2];
        bigs[1] = MakeBig(10);
        var bigCopy = bigs[1];
        bigCopy.D = 0;
        Check(3613, 1, bigs[1].A == 10 && bigs[1].D == 13 && bigCopy.D == 0 && bigs[0].C == 0 ? 1 : 0);
        // boxing and unboxing, runtime type per closed instantiation
        object boxed = new GvPair<int, long>(3, 4);
        var unboxed = (GvPair<int, long>)boxed;
        Check(3614, 1, unboxed.First == 3 && unboxed.Second == 4 ? 1 : 0);
        Check(3615, 1, boxed is GvPair<int, long> && !(boxed is GvPair<int, int>) && !(boxed is GvPair<long, int>)
            && boxed.GetType() == typeof(GvPair<int, long>) && boxed.GetType() != typeof(GvPair<long, int>) ? 1 : 0);
        Check(3616, 1, boxed.Equals(new GvPair<int, long>(3, 4)) && !boxed.Equals(new GvPair<int, long>(3, 5)) && boxed.GetHashCode() == unboxed.GetHashCode() ? 1 : 0);
        int badUnbox = 0;
        try
        {
            var wrong = (GvPair<long, int>)boxed;
            badUnbox = wrong.First == 3 ? 1 : 2;
        }
        catch (InvalidCastException)
        {
            badUnbox = -1;
        }
        Check(3617, -1, badUnbox);
        T(3618, "GvPair`2", boxed.GetType().Name);
        // a boxed copy is its own: changing the local does not change the box
        var local = new GvPair<int, long>(1, 1);
        object box2 = local;
        local.First = 9;
        Check(3619, 1, ((GvPair<int, long>)box2).First == 1 ? 1 : 0);
        // generic methods of a generic struct, swapped instantiations
        var swapped = mixed.Swap();
        Check(3620, 1, swapped.First == 1L << 40 && swapped.Second == 7 ? 1 : 0);
        // static fields: one per instantiation
        GvCounter<int>.Make(1);
        GvCounter<int>.Make(2);
        GvCounter<long>.Make(3L);
        Check(3621, 21, GvCounter<int>.Made * 10 + GvCounter<long>.Made);
        // a struct implementing a generic interface: constrained calls and a box
        var cell = new GvCell<long>();
        cell.Set(77);
        Check(3622, 77, (int)ReadVia<GvCell<long>, long>(cell));
        var cell2 = SetVia<GvCell<long>, long>(cell, 88);
        Check(3623, 1, cell.Get() == 77 && cell2.Get() == 88 ? 1 : 0);
        IGvValue<long> asIface = cell;
        asIface.Set(5);
        Check(3624, 1, cell.Get() == 77 && asIface.Get() == 5 ? 1 : 0);
        // corlib generic value types nested in each other
        var kvTuple = new KeyValuePair<string, (int, long)>("k", (1, 2L));
        T(3625, "[k, (1, 2)]", kvTuple.ToString());
        (int, long)? maybePair = (3, 4L);
        (int, long)? noPair = null;
        Check(3626, 1, maybePair.Value.Item2 == 4L && !noPair.HasValue && maybePair.Equals((3, 4L)) ? 1 : 0);
        var tupleOfKv = (new KeyValuePair<int, int>(1, 2), new GvPair<byte, double>(3, 0.5), (long?)null);
        Check(3627, 1, tupleOfKv.Item1.Value == 2 && tupleOfKv.Item2.Second == 0.5 && !tupleOfKv.Item3.HasValue ? 1 : 0);
        var list = new List<GvPair<int, long>>();
        list.Add(new GvPair<int, long>(1, 10));
        list.Add(new GvPair<int, long>(2, 20));
        var item = list[1];
        item.Second = 0;
        Check(3628, 1, list[1].Second == 20 && list.Contains(new GvPair<int, long>(1, 10)) && list.IndexOf(new GvPair<int, long>(2, 20)) == 1 ? 1 : 0);
        // a generic struct in a generic class, with nullable slots
        var holder = new GvHolder<int>();
        holder.Both = new GvPair<int, int>(4, 5);
        holder.Slots[1] = 6;
        Check(3629, 1, holder.Both.Second == 5 && !holder.Slots[0].HasValue && holder.Slots[1] == 6 ? 1 : 0);
        // default of a generic struct: every field zero
        var zero = default(GvPair<long, double>);
        var zeroBig = default(GvBig<int>);
        Check(3630, 1, zero.First == 0 && zero.Second == 0.0 && zeroBig.A == 0 && zeroBig.D == 0 ? 1 : 0);
        // reference-type arguments: an object / string field in a generic struct
        var withRef = new GvPair<string, CcDog>("x", new CcDog());
        T(3631, "x dog", withRef.First + " " + withRef.Second.Name());
        Check(3632, 16, sizeof(GvPair<int, nint>));
        // static object.Equals(a, b): references, nulls, virtual Equals of boxes
        object? n1 = null, n2 = null, dog = new CcDog();
        Check(3633, 1, Equals(n1, n2) && !Equals(n1, dog) && !Equals(dog, n1) && Equals(dog, dog) && !Equals(dog, new CcDog())
            && Equals(AsObject(5), AsObject(5)) && !Equals(AsObject(5), AsObject(5L)) && Equals(AsObject(new GvPair<int, int>(1, 2)), AsObject(new GvPair<int, int>(1, 2))) ? 1 : 0);
    }

    // ------------------------------------------------------------ 37xx  2.7 reflection

    private interface IRfShape
    {
        int Corners();
    }

    private abstract class RfBase : IRfShape
    {
        public int BaseField = 7;
        public static int BaseStatic = 1;
        public int Shared() { return 100; }
        public virtual int Corners() { return 0; }
        public static int BaseOnly() { return 1; }
    }

    private sealed class RfTarget : RfBase
    {
        public const int Limit = 42;
        public const double Ratio = 0.5;
        public static long Counter = 5;
        public static readonly int Fixed = 3;
        public int Count;
        public long Big;
        public double Real;
        public object? Thing;
        public CcColor Shade;
#pragma warning disable CS0649   // never assigned on purpose: reflection reads its default value
        public GvPair<int, int> Pair;
#pragma warning restore CS0649
        private int hidden = 9;

        public RfTarget() { Count = 11; }

        public int Add(int a, int b) { return a + b; }
        public long Widen(long v) { return v * 2; }
        public double Half(double d) { return d / 2; }
        public static int Twice(int v) { return v * 2; }
        public void Bump() { Count = Count + 1; }
        public bool IsBig(long limit) { return Big > limit; }
        public override int Corners() { return 4; }
        public int Fail() { throw new InvalidOperationException("boom"); }
        public CcColor Next(CcColor c) { return c == CcColor.Red ? CcColor.Green : CcColor.Red; }
        public GvBig<long> MakeBig(long seed) { return new GvBig<long>(seed, seed + 1, seed + 2, seed + 3); }
        public long SumBig(GvBig<long> b) { return b.A + b.B + b.C + b.D; }
        public int PairSum(GvPair<int, int> p) { return p.First + p.Second; }
        public string? NoName(string? s) { return s; }
        public int Over(int v) { return 1; }
        public int Over(long v) { return 2; }
        public int Secret { get; private set; }
        public int Total { get { return Count + hidden; } }
        public long Level { get { return Big; } set { Big = value; } }
        private int Private() { return hidden; }
        public void SetSecret(int v) { Secret = v; }
    }

    private struct RfPoint
    {
        public int X;
        public long Y;
        public RfPoint(int x, long y) { X = x; Y = y; }
        public long Sum() { return X + Y; }
        public void Move(int dx) { X = X + dx; }
    }

    private sealed class RfNoDefault
    {
        public int V;
        public RfNoDefault(int v) { V = v; }
    }

    private static bool InSet(string s, string[] set)
    {
        foreach (var x in set)
            if (x == s)
                return true;
        return false;
    }

    private static int CountNamed(System.Reflection.MethodInfo[] ms, string name)
    {
        int n = 0;
        foreach (var m in ms)
            if (m.Name == name)
                n++;
        return n;
    }

    private static int Thrown(Func<object?> f)
    {
        try
        {
            f();
            return 0;
        }
        catch (System.Reflection.TargetInvocationException)
        {
            return 1;
        }
        catch (System.Reflection.TargetParameterCountException)
        {
            return 2;
        }
        catch (System.Reflection.TargetException)
        {
            return 3;
        }
        catch (ArgumentException)
        {
            return 4;
        }
        catch (MissingMethodException)
        {
            return 5;
        }
        catch (FieldAccessException)
        {
            return 6;
        }
        catch (System.Reflection.AmbiguousMatchException)
        {
            return 7;
        }
        catch (InvalidOperationException)
        {
            return 8;
        }
    }

    private static void Reflections()
    {
        var t = typeof(RfTarget);
        var target = new RfTarget();
        // type identity and names
        T(3701, "RfTarget|M12.CompilerTests.CSharpCompatibilityTests+RfTarget|M12.CompilerTests", t.Name + "|" + t.FullName + "|" + t.Namespace);
        Check(3702, 1, target.GetType() == t && t != typeof(RfBase) && typeof(object).Namespace == "System" ? 1 : 0);
        Check(3703, 1, !t.IsValueType && t.IsClass && !t.IsInterface && !t.IsEnum && t.IsSealed && !t.IsAbstract
            && typeof(RfBase).IsAbstract && typeof(IRfShape).IsInterface && typeof(RfPoint).IsValueType && typeof(CcColor).IsEnum
            && typeof(int).IsPrimitive && !typeof(RfPoint).IsPrimitive ? 1 : 0);
        Check(3704, 1, t.BaseType == typeof(RfBase) && typeof(RfBase).BaseType == typeof(object) && typeof(object).BaseType == null
            && typeof(RfPoint).BaseType == typeof(ValueType) && typeof(IRfShape).BaseType == null ? 1 : 0);
        // methods: own public, inherited public instance, Object's; no ctor, no private, no base static
        var ms = t.GetMethods();
        Check(3705, 1, CountNamed(ms, "Add") == 1 && CountNamed(ms, "Twice") == 1 && CountNamed(ms, "Shared") == 1 && CountNamed(ms, "Corners") == 1
            && CountNamed(ms, "ToString") == 1 && CountNamed(ms, "Equals") == 1 && CountNamed(ms, "GetHashCode") == 1 && CountNamed(ms, "GetType") == 1
            && CountNamed(ms, "Private") == 0 && CountNamed(ms, ".ctor") == 0 && CountNamed(ms, "BaseOnly") == 0 && CountNamed(ms, "Over") == 2
            && CountNamed(ms, "get_Secret") == 1 && CountNamed(ms, "set_Secret") == 0 && CountNamed(ms, "set_Level") == 1 ? 1 : 0);
        Check(3706, 6, typeof(object).GetMethods().Length);
        // invoke: instance, static, void, results boxed
        var add = t.GetMethod("Add")!;
        Check(3707, 5, (int)add.Invoke(target, new object[] { 2, 3 })!);
        Check(3708, 14, (int)t.GetMethod("Twice")!.Invoke(null, new object[] { 7 })!);
        object? none = t.GetMethod("Bump")!.Invoke(target, null);
        Check(3709, 1, none == null && target.Count == 12 ? 1 : 0);
        // virtual dispatch: the base's / interface's method on the derived object
        Check(3710, 4, (int)typeof(RfBase).GetMethod("Corners")!.Invoke(target, null)!);
        Check(3711, 4, (int)typeof(IRfShape).GetMethod("Corners")!.Invoke(target, null)!);
        // widening of primitive arguments (int -> long, int -> double), bool / double results
        Check(3712, 1, (long)t.GetMethod("Widen")!.Invoke(target, new object[] { 21 })! == 42L && (double)t.GetMethod("Half")!.Invoke(target, new object[] { 3 })! == 1.5
            && (bool)t.GetMethod("IsBig")!.Invoke(target, new object[] { (byte)0 })! == false ? 1 : 0);
        // errors as .NET
        Check(3713, 4, Thrown(() => add.Invoke(target, new object[] { 2L, 3 })));
        Check(3714, 2, Thrown(() => add.Invoke(target, new object[] { 2 })));
        Check(3715, 3, Thrown(() => add.Invoke(null, new object[] { 2, 3 })));
        Check(3716, 3, Thrown(() => add.Invoke(new RfNoDefault(1), new object[] { 2, 3 })));
        Check(3717, 1, Thrown(() => t.GetMethod("Fail")!.Invoke(target, null)));
        string inner = "";
        try
        {
            t.GetMethod("Fail")!.Invoke(target, null);
        }
        catch (System.Reflection.TargetInvocationException e)
        {
            inner = e.InnerException is InvalidOperationException ? "IOE" : "other";
        }
        T(3718, "IOE", inner);
        Check(3719, 7, Thrown(() => t.GetMethod("Over")));
        Check(3720, 2, (int)t.GetMethod("Over", new[] { typeof(long) })!.Invoke(target, new object[] { 5L })!);
        // parameters and return types
        var ps = add.GetParameters();
        Check(3721, 1, ps.Length == 2 && ps[0].Name == "a" && ps[1].Name == "b" && ps[1].Position == 1 && ps[0].ParameterType == typeof(int)
            && add.ReturnType == typeof(int) && t.GetMethod("Bump")!.ReturnType == typeof(void) ? 1 : 0);
        T(3722, "Int32 Add(Int32, Int32)|Void Bump()|Int64 Widen(Int64)", add.ToString() + "|" + t.GetMethod("Bump")!.ToString() + "|" + t.GetMethod("Widen")!.ToString());
        Check(3723, 1, !add.IsStatic && t.GetMethod("Twice")!.IsStatic && add.IsPublic && t.GetMethod("Corners")!.IsVirtual
            && typeof(RfBase).GetMethod("Shared")!.DeclaringType == typeof(RfBase) && add.DeclaringType == t
            && t.GetMethod("Shared")!.DeclaringType == typeof(RfBase) && t.GetMethod("get_Secret")!.IsSpecialName ? 1 : 0);
        // MemberInfo through the base class, and equality of the same member
        System.Reflection.MemberInfo member = add;
        Check(3724, 1, member.Name == "Add" && member.DeclaringType == t && t.GetMethod("Add") == add && t.GetMethod("Twice") != add ? 1 : 0);
        // enums, structs over 8 bytes (hidden result buffer, argument by address), small structs
        Check(3725, 1, (CcColor)t.GetMethod("Next")!.Invoke(target, new object[] { CcColor.Red })! == CcColor.Green ? 1 : 0);
        var big = (GvBig<long>)t.GetMethod("MakeBig")!.Invoke(target, new object[] { 10L })!;
        Check(3726, 1, big.A == 10 && big.D == 13 && (long)t.GetMethod("SumBig")!.Invoke(target, new object[] { big })! == 46L ? 1 : 0);
        Check(3727, 9, (int)t.GetMethod("PairSum")!.Invoke(target, new object[] { new GvPair<int, int>(4, 5) })!);
        Check(3728, 1, t.GetMethod("NoName")!.Invoke(target, new object?[] { null }) == null ? 1 : 0);
        // a struct's own methods on a box: the box is the target (Move changes it)
        object boxed = new RfPoint(2, 3);
        typeof(RfPoint).GetMethod("Move")!.Invoke(boxed, new object[] { 5 });
        Check(3729, 10, (int)(long)typeof(RfPoint).GetMethod("Sum")!.Invoke(boxed, null)!);
        // fields
        var fs = t.GetFields();
        int named = 0;
        foreach (var fi in fs)
            if (InSet(fi.Name, new[] { "Count", "Big", "Real", "Thing", "Shade", "Pair", "Limit", "Ratio", "Counter", "Fixed", "BaseField" }))
                named++;
        Check(3730, 11, named);
        Check(3731, 1, t.GetField("hidden") == null && t.GetField("BaseStatic") == null && t.GetField("Count")!.FieldType == typeof(int)
            && t.GetField("Thing")!.FieldType == typeof(object) && t.GetField("Shade")!.FieldType == typeof(CcColor) ? 1 : 0);
        var fresh = new RfTarget();
        fresh.Big = 1L << 40;
        fresh.Real = 2.25;
        fresh.Shade = CcColor.Green;
        fresh.Thing = fresh;
        Check(3732, 1, (int)t.GetField("Count")!.GetValue(fresh)! == 11 && (long)t.GetField("Big")!.GetValue(fresh)! == 1L << 40
            && (double)t.GetField("Real")!.GetValue(fresh)! == 2.25 && t.GetField("Thing")!.GetValue(fresh) == (object)fresh
            && (CcColor)t.GetField("Shade")!.GetValue(fresh)! == CcColor.Green && (int)t.GetField("BaseField")!.GetValue(fresh)! == 7 ? 1 : 0);
        t.GetField("Count")!.SetValue(fresh, 99);
        t.GetField("Big")!.SetValue(fresh, 7);
        t.GetField("Thing")!.SetValue(fresh, null);
        t.GetField("Pair")!.SetValue(fresh, new GvPair<int, int>(1, 2));
        Check(3733, 1, fresh.Count == 99 && fresh.Big == 7L && fresh.Thing == null && fresh.Pair.Second == 2
            && ((GvPair<int, int>)t.GetField("Pair")!.GetValue(fresh)!).First == 1 ? 1 : 0);
        Check(3734, 1, (int)t.GetField("Limit")!.GetValue(null)! == 42 && (double)t.GetField("Ratio")!.GetValue(null)! == 0.5
            && t.GetField("Limit")!.IsLiteral && t.GetField("Fixed")!.IsInitOnly && t.GetField("Counter")!.IsStatic ? 1 : 0);
        t.GetField("Counter")!.SetValue(null, 8L);
        Check(3735, 1, RfTarget.Counter == 8 && (long)t.GetField("Counter")!.GetValue(null)! == 8L && (int)t.GetField("Fixed")!.GetValue(null)! == 3 ? 1 : 0);
        Check(3736, 6, Thrown(() => { t.GetField("Limit")!.SetValue(null, 1); return null; }));
        Check(3737, 4, Thrown(() => t.GetField("Count")!.GetValue(new RfNoDefault(1))));
        Check(3738, 3, Thrown(() => t.GetField("Count")!.GetValue(null)));
        Check(3739, 4, Thrown(() => { t.GetField("Count")!.SetValue(fresh, "x".Length == 1 ? (object)1L : 1); return null; }));
        object pointBox = new RfPoint(1, 2);
        typeof(RfPoint).GetField("Y")!.SetValue(pointBox, 50L);
        Check(3740, 1, ((RfPoint)pointBox).Y == 50 && (int)typeof(RfPoint).GetField("X")!.GetValue(pointBox)! == 1 ? 1 : 0);
        // properties
        var props = t.GetProperties();
        int pn = 0;
        foreach (var p in props)
            if (InSet(p.Name, new[] { "Secret", "Total", "Level" }))
                pn++;
        Check(3741, 3, pn);
        var secret = t.GetProperty("Secret")!;
        var total = t.GetProperty("Total")!;
        Check(3742, 1, secret.CanRead && secret.CanWrite && secret.GetSetMethod() == null && secret.SetMethod != null && !total.CanWrite
            && total.PropertyType == typeof(int) && t.GetProperty("Level")!.PropertyType == typeof(long) && t.GetProperty("Nope") == null ? 1 : 0);
        secret.SetValue(fresh, 31);
        t.GetProperty("Level")!.SetValue(fresh, 600L);
        Check(3743, 1, fresh.Secret == 31 && (int)secret.GetValue(fresh)! == 31 && (int)total.GetValue(fresh)! == 108 && fresh.Big == 600 ? 1 : 0);
        // Activator.CreateInstance(Type)
        var made = (RfTarget)Activator.CreateInstance(t)!;
        Check(3744, 1, made.Count == 11 && made.BaseField == 7 && made.GetType() == t ? 1 : 0);
        Check(3745, 1, (int)Activator.CreateInstance(typeof(int))! == 0 && ((RfPoint)Activator.CreateInstance(typeof(RfPoint))!).Y == 0
            && (CcColor)Activator.CreateInstance(typeof(CcColor))! == CcColor.Red ? 1 : 0);
        Check(3746, 5, Thrown(() => Activator.CreateInstance(typeof(RfBase))));
        Check(3747, 5, Thrown(() => Activator.CreateInstance(typeof(IRfShape))));
        Check(3748, 5, Thrown(() => Activator.CreateInstance(typeof(RfNoDefault))));
        // generic type information
        var gp = typeof(GvPair<int, long>);
        var ga = gp.GetGenericArguments();
        Check(3749, 1, gp.IsGenericType && ga.Length == 2 && ga[0] == typeof(int) && ga[1] == typeof(long) && !t.IsGenericType
            && t.GetGenericArguments().Length == 0 && typeof(GvPair<string, CcDog>).GetGenericArguments()[1] == typeof(CcDog) ? 1 : 0);
        Check(3750, 1, (int)gp.GetField("First")!.GetValue(new GvPair<int, long>(6, 7))! == 6 && gp.GetMethod("Swap")!.ReturnType == typeof(GvPair<long, int>) ? 1 : 0);
        // reflection on an object whose type is known only at run time
        object anyObj = made;
        var tm = anyObj.GetType().GetMethod("Add")!;
        Check(3751, 1, (int)tm.Invoke(anyObj, new object[] { 40, 2 })! == 42 && tm == add ? 1 : 0);
        Check(3752, 1, (int)typeof(object).GetMethod("GetHashCode")!.Invoke(made, null)! == made.GetHashCode()
            && (bool)typeof(object).GetMethod("Equals", new[] { typeof(object) })!.Invoke(made, new object[] { made })! ? 1 : 0);
    }
}
