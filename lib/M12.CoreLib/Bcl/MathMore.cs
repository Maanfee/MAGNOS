// The members of System.Math and System.MathF that M12.CoreLib/
// CorlibMath.cs does not have. The functions computed with a series are within
// a few units of the last place of .NET's, not always the same bits.
#pragma warning disable CS1718   // x != x is the NaN test throughout this file (true only for NaN), not a mistake

namespace M12.CoreLib.Bcl;

public static unsafe class CorlibMath
{
    private const double PiHigh = 3.141592653589793116;
    private const double PiLow = 1.2246467991473532e-16;

    private static ArgumentException MinMax(object min, object max)
    {
        return new ArgumentException("'" + min + "' cannot be greater than " + max + ".");
    }

    public static int Clamp(int value, int min, int max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static uint Clamp(uint value, uint min, uint max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static long Clamp(long value, long min, long max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static ulong Clamp(ulong value, ulong min, ulong max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static short Clamp(short value, short min, short max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static ushort Clamp(ushort value, ushort min, ushort max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static byte Clamp(byte value, byte min, byte max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static sbyte Clamp(sbyte value, sbyte min, sbyte max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static double Clamp(double value, double min, double max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }
    public static float Clamp(float value, float min, float max) { return min > max ? throw MinMax(min, max) : value < min ? min : value > max ? max : value; }

    public static int DivRem(int a, int b, out int result)
    {
        int q = a / b;
        result = a - q * b;
        return q;
    }

    public static long DivRem(long a, long b, out long result)
    {
        long q = a / b;
        result = a - q * b;
        return q;
    }

    public static (int Quotient, int Remainder) DivRem(int left, int right) { return (left / right, left % right); }
    public static (uint Quotient, uint Remainder) DivRem(uint left, uint right) { return (left / right, left % right); }
    public static (long Quotient, long Remainder) DivRem(long left, long right) { return (left / right, left % right); }
    public static (ulong Quotient, ulong Remainder) DivRem(ulong left, ulong right) { return (left / right, left % right); }

    public static long BigMul(int a, int b) { return (long)a * b; }
    public static ulong BigMul(uint a, uint b) { return (ulong)a * b; }

    public static ulong BigMul(ulong a, ulong b, out ulong low)
    {
        ulong al = (uint)a, ah = a >> 32, bl = (uint)b, bh = b >> 32;
        ulong m = al * bl;
        ulong t = ah * bl + (m >> 32);
        ulong u = al * bh + (uint)t;
        low = (u << 32) | (uint)m;
        return ah * bh + (t >> 32) + (u >> 32);
    }

    public static double CopySign(double x, double y)
    {
        long r = (*(long*)&x & long.MaxValue) | (*(long*)&y & long.MinValue);
        return *(double*)&r;
    }

    public static double BitIncrement(double x)
    {
        long b = *(long*)&x;
        if (x != x || x == double.PositiveInfinity)
            return x;
        b = x == 0 ? 1 : b < 0 ? b - 1 : b + 1;
        return *(double*)&b;
    }

    public static double BitDecrement(double x) { return -BitIncrement(-x); }

    public static double MaxMagnitude(double x, double y)
    {
        double a = Math.Abs(x), b = Math.Abs(y);
        return a > b || a != a ? x : a == b ? (x < 0 || 1 / x < 0 ? y : x) : y;
    }

    public static double MinMagnitude(double x, double y)
    {
        double a = Math.Abs(x), b = Math.Abs(y);
        return a < b || a != a ? x : a == b ? (x < 0 || 1 / x < 0 ? x : y) : y;
    }

    public static double IEEERemainder(double x, double y)
    {
        if (x != x || y != y)
            return double.NaN;
        double r = x % y;
        if (r != r)
            return double.NaN;
        if (r == 0 && (x < 0 || 1 / x < 0))
            return -0.0;
        double alt = r - Math.Abs(y) * Math.Sign(x);
        if (Math.Abs(alt) == Math.Abs(r))
        {
            double q = x / y;
            double n = Math.Round(q);
            return Math.Abs(n) > Math.Abs(q) ? alt : r;
        }
        return Math.Abs(alt) < Math.Abs(r) ? alt : r;
    }

    public static double ScaleB(double x, int n)
    {
        // at most three factors: past them every x is 0 or infinity already
        if (n > 1023)
        {
            x *= 8.98846567431158e+307;         // 2^1023
            n -= 1023;
            if (n > 1023)
            {
                x *= 8.98846567431158e+307;
                n = Math.Min(n - 1023, 1023);
            }
        }
        else if (n < -1022)
        {
            // 2^-969 = 2^-1022 * 2^53: a step that ends below the normal
            // range is the last one, so the result is rounded once
            x *= 2.004168360008973e-292;
            n += 969;
            if (n < -1022)
            {
                x *= 2.004168360008973e-292;
                n = Math.Max(n + 969, -1022);
            }
        }
        long p = (long)(n + 1023) << 52;
        return x * *(double*)&p;
    }

    public static int ILogB(double x)
    {
        if (x != x)
            return int.MaxValue;
        long b = *(long*)&x & long.MaxValue;
        if (b == 0)
            return int.MinValue;
        if (b == 0x7FF0000000000000)
            return int.MaxValue;
        int e = (int)(b >> 52);
        return e != 0 ? e - 1023 : 63 - Bits.LeadingZeros((ulong)b) - 1074;
    }

    public static double Log2(double x)
    {
        if (!(x > 0) || x == double.PositiveInfinity)
            return Math.Log(x);
        int e = ILogB(x);
        double m = ScaleB(x, -e);
        if (m > 1.4142135623730951)             // x just below 1: e + log2(m) would cancel
        {
            m /= 2;
            e++;
        }
        return m == 1 ? e : e + Math.Log(m) * 1.4426950408889634;
    }

    public static double Cbrt(double d)
    {
        if (d == 0 || d != d || double.IsInfinity(d))
            return d;
        double a = Math.Abs(d);
        double r = Math.Exp(Math.Log(a) / 3);
        r = r - (r - a / (r * r)) / 3;
        r = r - (r - a / (r * r)) / 3;
        return d < 0 ? -r : r;
    }

    // atan of |x| <= 1 / 8 by its series, the rest halved to that
    public static double Atan(double d)
    {
        if (d != d || d == 0)
            return d;
        double x = Math.Abs(d);
        double r;
        if (x > 1e17)
            r = PiHigh / 2;
        else if (x > 1)
            r = PiHigh / 2 - (Small(1 / x) - PiLow / 2);
        else
            r = Small(x);
        return d < 0 ? -r : r;
    }

    private static double Small(double x)
    {
        // atan(x) = atan(c) + atan((x - c) / (1 + x c)), c = k / 8
        int k = (int)(x * 8 + 0.5);
        double c = k / 8.0;
        double t = (x - c) / (1 + x * c);
        double z = t * t;
        double s = 0;
        for (int i = 21; i >= 3; i -= 2)
            s = (((i >> 1) & 1) == 0 ? 1.0 : -1.0) / i + z * s;
        return AtanOf(k) + (t + t * z * s);
    }

    private static double AtanOf(int k)
    {
        switch (k)
        {
            case 0: return 0;
            case 1: return 0.12435499454676144;
            case 2: return 0.24497866312686414;
            case 3: return 0.3587706702705722;
            case 4: return 0.4636476090008061;
            case 5: return 0.5585993153435624;
            case 6: return 0.6435011087932844;
            case 7: return 0.7188299996216245;
            default: return 0.7853981633974483;
        }
    }

    public static double Atan2(double y, double x)
    {
        if (x != x || y != y)
            return double.NaN;
        bool ny = y < 0 || (y == 0 && 1 / y < 0);
        bool nx = x < 0 || (x == 0 && 1 / x < 0);
        double r;
        if (y == 0)
            r = nx ? PiHigh : 0;
        else if (x == 0)
            r = PiHigh / 2;
        else if (double.IsInfinity(x))
            r = double.IsInfinity(y) ? (nx ? 2.356194490192345 : 0.7853981633974483) : nx ? PiHigh : 0;
        else if (double.IsInfinity(y))
            r = PiHigh / 2;
        else
        {
            r = Atan(Math.Abs(y / x));
            if (nx)
                r = PiHigh - (r - PiLow);
        }
        return ny ? -r : r;
    }

    public static double Asin(double d)
    {
        if (d == 0)
            return d;
        if (!(d >= -1 && d <= 1))
            return double.NaN;
        return Atan2(d, Math.Sqrt((1 - d) * (1 + d)));
    }

    public static double Acos(double d)
    {
        if (!(d >= -1 && d <= 1))
            return double.NaN;
        return Atan2(Math.Sqrt((1 - d) * (1 + d)), d);
    }

    public static double Sinh(double value)
    {
        if (value == 0 || double.IsInfinity(value))
            return value;
        double x = Math.Abs(value);
        double r;
        if (x < 0.3)
        {
            double z = x * x;
            r = x * (1 + z / 6 * (1 + z / 20 * (1 + z / 42 * (1 + z / 72 * (1 + z / 110)))));
        }
        else
        {
            double h = Math.Exp(x / 2);
            r = h / 2 * h - 0.5 / h / h;
        }
        return value < 0 ? -r : r;
    }

    public static double Cosh(double value)
    {
        double h = Math.Exp(Math.Abs(value) / 2);
        return h / 2 * h + 0.5 / h / h;
    }

    public static double Tanh(double value)
    {
        if (value > 22)
            return 1;
        if (value < -22)
            return -1;
        return Sinh(value) / Cosh(value);
    }

    private static double Log1p(double x)
    {
        double u = 1 + x;
        return u == 1 || u == double.PositiveInfinity ? x : Math.Log(u) * x / (u - 1);
    }

    public static double Asinh(double d)
    {
        if (d == 0 || double.IsInfinity(d))
            return d;
        double x = Math.Abs(d);
        double r = x > 1e8 ? Math.Log(x) + 0.6931471805599453 : Log1p(x + x * x / (1 + Math.Sqrt(x * x + 1)));
        return d < 0 ? -r : r;
    }

    public static double Acosh(double d)
    {
        if (!(d >= 1))
            return double.NaN;
        return d > 1e8 ? Math.Log(d) + 0.6931471805599453 : Log1p(d - 1 + Math.Sqrt((d - 1) * (d + 1)));
    }

    public static double Atanh(double d)
    {
        if (d == 0)
            return d;
        double x = Math.Abs(d);
        double r = Log1p(2 * x / (1 - x)) / 2;
        return d < 0 ? -r : r;
    }

    public static (double Sin, double Cos) SinCos(double x) { return (Math.Sin(x), Math.Cos(x)); }
    public static double ReciprocalEstimate(double d) { return 1 / d; }
    public static double ReciprocalSqrtEstimate(double d) { return 1 / Math.Sqrt(d); }
}

/// <summary>Computed as double and rounded once.</summary>
public static class CorlibMathF
{
    public static float Abs(float x) { return Math.Abs(x); }
    public static float Max(float x, float y) { return Math.Max(x, y); }
    public static float Min(float x, float y) { return Math.Min(x, y); }
    public static int Sign(float x) { return Math.Sign(x); }
    public static float Sqrt(float x) { return (float)Math.Sqrt(x); }
    public static float Cbrt(float x) { return (float)Math.Cbrt(x); }
    public static float Floor(float x) { return (float)Math.Floor(x); }
    public static float Ceiling(float x) { return (float)Math.Ceiling(x); }
    public static float Truncate(float x) { return (float)Math.Truncate(x); }
    public static float Round(float x) { return (float)Math.Round(x); }
    public static float Round(float x, int digits) { return (float)Math.Round(x, digits); }
    public static float Round(float x, MidpointRounding mode) { return (float)Math.Round(x, mode); }
    public static float Exp(float x) { return (float)Math.Exp(x); }
    public static float Log(float x) { return (float)Math.Log(x); }
    public static float Log(float x, float y) { return (float)Math.Log(x, y); }
    public static float Log2(float x) { return (float)Math.Log2(x); }
    public static float Log10(float x) { return (float)Math.Log10(x); }
    public static float Pow(float x, float y) { return (float)Math.Pow(x, y); }
    public static float Sin(float x) { return (float)Math.Sin(x); }
    public static float Cos(float x) { return (float)Math.Cos(x); }
    public static float Tan(float x) { return (float)Math.Tan(x); }
    public static float Asin(float x) { return (float)Math.Asin(x); }
    public static float Acos(float x) { return (float)Math.Acos(x); }
    public static float Atan(float x) { return (float)Math.Atan(x); }
    public static float Atan2(float y, float x) { return (float)Math.Atan2(y, x); }
    public static float Sinh(float x) { return (float)Math.Sinh(x); }
    public static float Cosh(float x) { return (float)Math.Cosh(x); }
    public static float Tanh(float x) { return (float)Math.Tanh(x); }
}
