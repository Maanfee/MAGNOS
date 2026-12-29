// System.Math for Magnos (docs/CSharpCompatibility.md 1.3): the instantiator
// binds every Math.X call to the static method of the same name and
// signature here (GenericInstantiator.StaticShim, class Corlib<X>).
//
// Exact by construction (the same bits as .NET): Abs, Min, Max, Sign, Sqrt
// (SSE sqrtsd, an intrinsic), Floor, Ceiling, Truncate, Round (every
// MidpointRounding, with digits - corlib's own algorithm).
// Within an ulp of .NET (whose own results differ by an ulp between Windows
// and Linux - they come from the C runtime):
//   Exp, Log, Log10, Pow - x87 with 64-bit significands (fyl2x, f2xm1,
//   fscale: intrinsics m12_rt_f_*), the special cases (NaN, infinities,
//   zeros, negative bases) in C# as C99 Annex F / .NET;
//   Sin, Cos, Tan - fdlibm's polynomial kernels after an exact reduction by
//   pi/2: Cody-Waite (three parts of pi/2) below 2^20 * pi/2, Payne-Hanek
//   (2/pi to 1344 bits) above.
//
// Kernel subset (no ternary, no delegates): M12.CoreLib is linked into
// M12.Kernel too.

using System;

namespace M12.CoreLib;

public static unsafe class CorlibMath
{
    // ================================================================ bits

    private static long Bits(double d)
    {
        return *(long*)&d;
    }

    private static double FromBits(long b)
    {
        return *(double*)&b;
    }

    private static int High(double d)
    {
        return (int)(Bits(d) >> 32);
    }

    private static double WithLowZero(double d)
    {
        return FromBits(Bits(d) & unchecked((long)0xFFFFFFFF00000000UL));
    }

#pragma warning disable CS1718   // d != d is the NaN test (true only for NaN), not a mistake
    private static bool IsNaN(double d)
    {
        return d != d;
    }
#pragma warning restore CS1718

    // ================================================================ Abs

    public static double Abs(double value)
    {
        return FromBits(Bits(value) & 0x7FFFFFFFFFFFFFFFL);
    }

    public static float Abs(float value)
    {
        int b = *(int*)&value & 0x7FFFFFFF;
        return *(float*)&b;
    }

    public static int Abs(int value)
    {
        if (value < 0)
        {
            value = -value;
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static long Abs(long value)
    {
        if (value < 0)
        {
            value = -value;
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static short Abs(short value)
    {
        if (value < 0)
        {
            value = (short)-value;
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static sbyte Abs(sbyte value)
    {
        if (value < 0)
        {
            value = (sbyte)-value;
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    // ================================================================ Min / Max

    public static int Max(int val1, int val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static int Min(int val1, int val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    public static uint Max(uint val1, uint val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static uint Min(uint val1, uint val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    public static long Max(long val1, long val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static long Min(long val1, long val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    public static ulong Max(ulong val1, ulong val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static ulong Min(ulong val1, ulong val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    public static short Max(short val1, short val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static short Min(short val1, short val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    public static ushort Max(ushort val1, ushort val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static ushort Min(ushort val1, ushort val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    public static byte Max(byte val1, byte val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static byte Min(byte val1, byte val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    public static sbyte Max(sbyte val1, sbyte val2)
    {
        if (val1 >= val2)
            return val1;
        return val2;
    }

    public static sbyte Min(sbyte val1, sbyte val2)
    {
        if (val1 <= val2)
            return val1;
        return val2;
    }

    /// <summary>NaN if either is NaN; Max(-0, +0) = +0 (corlib).</summary>
    public static double Max(double val1, double val2)
    {
        if (val1 != val2)
        {
            if (IsNaN(val1))
                return val1;
            if (val2 < val1)
                return val1;
            return val2;
        }
        if (Bits(val2) < 0)
            return val1;
        return val2;
    }

    /// <summary>NaN if either is NaN; Min(-0, +0) = -0 (corlib).</summary>
    public static double Min(double val1, double val2)
    {
        if (val1 != val2)
        {
            if (IsNaN(val1))
                return val1;
            if (val1 < val2)
                return val1;
            return val2;
        }
        if (Bits(val1) < 0)
            return val1;
        return val2;
    }

    public static float Max(float val1, float val2)
    {
        return (float)Max((double)val1, (double)val2);
    }

    public static float Min(float val1, float val2)
    {
        return (float)Min((double)val1, (double)val2);
    }

    // ================================================================ Sign

    public static int Sign(double value)
    {
        if (value < 0)
            return -1;
        if (value > 0)
            return 1;
        if (value == 0)
            return 0;
        throw new ArithmeticException("Function does not accept floating point Not-a-Number values.");
    }

    public static int Sign(float value)
    {
        return Sign((double)value);
    }

    public static int Sign(int value)
    {
        if (value < 0)
            return -1;
        if (value > 0)
            return 1;
        return 0;
    }

    public static int Sign(long value)
    {
        if (value < 0)
            return -1;
        if (value > 0)
            return 1;
        return 0;
    }

    public static int Sign(short value)
    {
        return Sign((int)value);
    }

    public static int Sign(sbyte value)
    {
        return Sign((int)value);
    }

    // ================================================================ Sqrt

    /// <summary>Correctly rounded (sqrtsd); a negative value or NaN: NaN.</summary>
    public static double Sqrt(double d)
    {
        return SqrtCore(d);
    }

    // intrinsics (Intrinsics/Providers/CoreRuntimeIntrinsics.cs -> StringRuntimeGenerator's m12_rt_f_*): never run on the CLR
    private static double SqrtCore(double d)
    {
        return 0;
    }

    private static double LnCore(double x)
    {
        return 0;
    }

    private static double Log10Core(double x)
    {
        return 0;
    }

    private static double ExpCore(double x)
    {
        return 0;
    }

    private static double PowCore(double x, double y)
    {
        return 0;
    }

    // ================================================================ Floor / Ceiling / Truncate / Round

    public static double Truncate(double d)
    {
        long b = Bits(d);
        int e = (int)((b >> 52) & 0x7FF) - 1023;
        if (e < 0)
            return FromBits(b & unchecked((long)0x8000000000000000UL));   // +-0, the sign kept
        if (e >= 52)
            return d;                                                     // an integer already, Inf, NaN
        long mask = (1L << (52 - e)) - 1;
        return FromBits(b & ~mask);
    }

    public static double Floor(double d)
    {
        double t = Truncate(d);
        if (d < 0 && t != d)
            return t - 1;
        return t;
    }

    public static double Ceiling(double d)
    {
        double t = Truncate(d);
        if (d > 0 && t != d)
            return t + 1;
        return t;
    }

    private static bool IsOddInteger(double t)
    {
        return Truncate(t * 0.5) * 2 != t;
    }

    /// <summary>To the nearest integer, halves to even (corlib's default).</summary>
    public static double Round(double a)
    {
        double t = Truncate(a);
        double d = a - t;                    // exact: a and t share their high bits
        if (d > 0.5 || (d == 0.5 && IsOddInteger(t)))
            return t + 1;
        if (d < -0.5 || (d == -0.5 && IsOddInteger(t)))
            return t - 1;
        return t;
    }

    private static double CopySign(double magnitude, double sign)
    {
        return FromBits((Bits(magnitude) & 0x7FFFFFFFFFFFFFFFL) | (Bits(sign) & unchecked((long)0x8000000000000000UL)));
    }

    public static double Round(double value, MidpointRounding mode)
    {
        if (mode == MidpointRounding.ToEven)
            return Round(value);
        if (mode == MidpointRounding.AwayFromZero)
            return Truncate(value + CopySign(0.49999999999999994, value));   // corlib: BitDecrement(0.5)
        if (mode == MidpointRounding.ToZero)
            return Truncate(value);
        if (mode == MidpointRounding.ToNegativeInfinity)
            return Floor(value);
        if (mode == MidpointRounding.ToPositiveInfinity)
            return Ceiling(value);
        throw BadMode(mode);
    }

    // Magnos binds the one-argument exception constructors only: the message
    // without corlib's " (Parameter 'mode')" suffix
    private static ArgumentException BadMode(MidpointRounding mode)
    {
        return new ArgumentException("The value '" + ((int)mode).ToString() + "' is not valid for this usage of the type MidpointRounding.");
    }

    public static double Round(double value, int digits)
    {
        return Round(value, digits, MidpointRounding.ToEven);
    }

    /// <summary>As .NET 11 (checked against it on millions of values): the
    /// double's exact value rounded to `digits` decimals (R / 10^digits, R
    /// an integer rounded by `mode` on the exact remainder), and the double
    /// nearest R / 10^digits. 0.6085 -> 0.609: the double is
    /// 0.60850000000000004 - above the tie. Any digits >= 0 (.NET 11 dropped
    /// the limit of 15). Up to 15 digits exact in 128-bit integers (the
    /// significand times 10^15 is below 2^103), more in RoundBig.</summary>
    public static double Round(double value, int digits, MidpointRounding mode)
    {
        if (digits < 0)
            throw new ArgumentOutOfRangeException("digits");
        if (mode < MidpointRounding.ToEven || mode > MidpointRounding.ToPositiveInfinity)
            throw BadMode(mode);
        if (!(Abs(value) < double.PositiveInfinity) || value == 0)
            return value;                        // NaN, +-Inf, +-0
        long b = Bits(value);
        bool neg = b < 0;
        int e = (int)((b >> 52) & 0x7FF);
        ulong man = (ulong)(b & 0x000FFFFFFFFFFFFFL);
        if (e == 0)
            e = 1;
        else
            man = man | (1UL << 52);
        int k = 1075 - e;                        // value = man / 2^k
        if (k <= 0)
            return value;                        // whole (|value| >= 2^52)
        if (digits > 15)
            return RoundBig(value, man, k, digits, mode, neg);
        ulong p10 = 1;
        int i = 0;
        while (i < digits)
        {
            p10 = p10 * 10;
            i = i + 1;
        }
        // num = man * 10^digits (< 2^103); q = num >> k, the remainder against half of 2^k
        ulong nlo;
        ulong nhi = MulHi(man, p10, out nlo);
        ulong qhi = 0;
        ulong qlo = 0;
        int cmp = -1;                            // remainder * 2 against 2^k
        bool inexact = nhi != 0 || nlo != 0;
        if (k < 128)
        {
            Shr128(nhi, nlo, k, out qhi, out qlo);
            ulong rhi;
            ulong rlo;
            Shl128(qhi, qlo, k, out rhi, out rlo);
            Sub128(nhi, nlo, rhi, rlo, out rhi, out rlo);           // the remainder
            inexact = rhi != 0 || rlo != 0;
            ulong hhi = 0;
            ulong hlo = 0;
            Shl128(0, 1, k - 1, out hhi, out hlo);                  // half: 2^(k-1)
            cmp = Cmp128(rhi, rlo, hhi, hlo);
        }
        bool up = false;
        if (mode == MidpointRounding.ToEven)
            up = cmp > 0 || (cmp == 0 && (qlo & 1) != 0);
        else if (mode == MidpointRounding.AwayFromZero)
            up = cmp >= 0;
        else if (mode == MidpointRounding.ToNegativeInfinity)
            up = neg && inexact;
        else if (mode == MidpointRounding.ToPositiveInfinity)
            up = !neg && inexact;
        if (up)
        {
            qlo = qlo + 1;
            if (qlo == 0)
                qhi = qhi + 1;
        }
        double r = NearestRatio(qhi, qlo, p10);
        if (neg)
            return -r;                           // -0 for a negative value rounded to zero, as .NET
        return r;
    }

    /// <summary>Round with more than 15 digits (value = man / 2^k), in
    /// NumberFormat's big integers. When 10^digits >= 2^(k+3) the rounding
    /// moves the value by at most an eighth of its ulp: the nearest double
    /// is the value itself. Otherwise R = man * 10^digits / 2^k is below
    /// 2^56 (found bit by bit) and R / 10^digits comes from a binary long
    /// division (to 2^-1074 at the least: a subnormal is rounded once).</summary>
    private static double RoundBig(double value, ulong man, int k, int digits, MidpointRounding mode, bool neg)
    {
        if (digits >= 330)
            return value;                        // 10^330 > 2^(1074+3)
        Big p10 = new Big();
        p10.Set(1);
        p10.MulPow10(digits);
        Big t = new Big();
        t.Set(1);
        t.ShiftLeft(k + 3);
        if (Big.Compare(p10, t) >= 0)
            return value;
        Big num = new Big();
        num.Set(man);
        num.MulPow10(digits);
        ulong q = 0;
        int bit = 56;
        while (bit >= 0)
        {
            ulong c = q | (1UL << bit);
            t.Set(c);
            t.ShiftLeft(k);
            if (Big.Compare(t, num) <= 0)
                q = c;
            bit = bit - 1;
        }
        t.Set(q);
        t.ShiftLeft(k);
        num.Sub(t);                              // the remainder
        Big zero = new Big();
        zero.Set(0);
        bool inexact = Big.Compare(num, zero) != 0;
        num.ShiftLeft(1);
        t.Set(1);
        t.ShiftLeft(k);
        int cmp = Big.Compare(num, t);           // remainder * 2 against 2^k
        bool up = false;
        if (mode == MidpointRounding.ToEven)
            up = cmp > 0 || (cmp == 0 && (q & 1) != 0);
        else if (mode == MidpointRounding.AwayFromZero)
            up = cmp >= 0;
        else if (mode == MidpointRounding.ToNegativeInfinity)
            up = neg && inexact;
        else if (mode == MidpointRounding.ToPositiveInfinity)
            up = !neg && inexact;
        if (up)
            q = q + 1;
        if (q == 0)
            return CopySign(0.0, value);
        // m * 2^-s nearest q / 10^digits, m in [2^52, 2^53) (or s = 1074)
        Big r = new Big();
        r.Set(q);
        ulong m = 0;
        while (Big.Compare(r, p10) >= 0)
        {
            r.Sub(p10);                          // the whole part (q / 10^16 < 15)
            m = m + 1;
        }
        int s = 0;
        while (m < (1UL << 52) && s < 1074)
        {
            r.ShiftLeft(1);
            m = m * 2;
            s = s + 1;
            if (Big.Compare(r, p10) >= 0)
            {
                r.Sub(p10);
                m = m | 1;
            }
        }
        r.ShiftLeft(1);
        int c2 = Big.Compare(r, p10);
        if (c2 > 0 || (c2 == 0 && (m & 1) != 0))
            m = m + 1;                           // 2^53 at most: still exact
        double res;
        if (s <= 1022)
            res = (double)(long)m * FromBits((long)(1023 - s) << 52);
        else
            res = (double)(long)m * FromBits((long)(1023 + 1074 - s) << 52) * FromBits(1);   // exact: representable
        if (neg)
            return -res;
        return res;
    }

    // the double nearest n / d (n < 2^104, 1 <= d < 2^50), halves to even;
    // never subnormal here (n / d >= 1e-15 when n > 0)
    private static double NearestRatio(ulong nhi, ulong nlo, ulong d)
    {
        if (nhi == 0 && nlo == 0)
            return 0.0;
        // s: 2^52 <= n * 2^s / d < 2^53
        int s = 53 - (BitLength(nhi, nlo) - BitLength(0, d));
        while (true)
        {
            ulong ahi;
            ulong alo;
            ulong bhi = 0;
            ulong blo = d;
            if (s >= 0)
                Shl128(nhi, nlo, s, out ahi, out alo);
            else
            {
                ahi = nhi;
                alo = nlo;
                Shl128(0, d, -s, out bhi, out blo);
            }
            ulong qhi;
            ulong qlo;
            ulong rhi;
            ulong rlo;
            Div128(ahi, alo, bhi, blo, out qhi, out qlo, out rhi, out rlo);
            if (qhi != 0 || qlo >= (1UL << 53))
            {
                s = s - 1;
                continue;
            }
            if (qlo < (1UL << 52))
            {
                s = s + 1;
                continue;
            }
            Shl128(rhi, rlo, 1, out rhi, out rlo);                  // the remainder * 2 against b
            int c = Cmp128(rhi, rlo, bhi, blo);
            if (c > 0 || (c == 0 && (qlo & 1) != 0))
                qlo = qlo + 1;                                     // 2^53 at most: still exact
            return (double)(long)qlo * FromBits((long)(1023 - s) << 52);   // * 2^-s, exact
        }
    }

    private static int BitLength(ulong hi, ulong lo)
    {
        int n = 0;
        if (hi != 0)
        {
            n = 64;
            lo = hi;
        }
        while (lo != 0)
        {
            n = n + 1;
            lo = lo >> 1;
        }
        return n;
    }

    private static void Shl128(ulong hi, ulong lo, int s, out ulong rhi, out ulong rlo)
    {
        if (s == 0)
        {
            rhi = hi;
            rlo = lo;
        }
        else if (s >= 128)
        {
            rhi = 0;
            rlo = 0;
        }
        else if (s >= 64)
        {
            rhi = lo << (s - 64);
            rlo = 0;
        }
        else
        {
            rhi = (hi << s) | (lo >> (64 - s));
            rlo = lo << s;
        }
    }

    private static void Shr128(ulong hi, ulong lo, int s, out ulong rhi, out ulong rlo)
    {
        if (s == 0)
        {
            rhi = hi;
            rlo = lo;
        }
        else if (s >= 128)
        {
            rhi = 0;
            rlo = 0;
        }
        else if (s >= 64)
        {
            rhi = 0;
            rlo = hi >> (s - 64);
        }
        else
        {
            rhi = hi >> s;
            rlo = (lo >> s) | (hi << (64 - s));
        }
    }

    private static void Sub128(ulong ahi, ulong alo, ulong bhi, ulong blo, out ulong rhi, out ulong rlo)
    {
        rlo = alo - blo;
        rhi = ahi - bhi;
        if (alo < blo)
            rhi = rhi - 1;
    }

    private static int Cmp128(ulong ahi, ulong alo, ulong bhi, ulong blo)
    {
        if (ahi != bhi)
        {
            if (ahi < bhi)
                return -1;
            return 1;
        }
        if (alo == blo)
            return 0;
        if (alo < blo)
            return -1;
        return 1;
    }

    // n / d by shifting and subtracting (d != 0)
    private static void Div128(ulong nhi, ulong nlo, ulong dhi, ulong dlo, out ulong qhi, out ulong qlo, out ulong rhi, out ulong rlo)
    {
        qhi = 0;
        qlo = 0;
        rhi = 0;
        rlo = 0;
        int i = BitLength(nhi, nlo) - 1;
        while (i >= 0)
        {
            Shl128(rhi, rlo, 1, out rhi, out rlo);
            ulong bit;
            if (i >= 64)
                bit = (nhi >> (i - 64)) & 1;
            else
                bit = (nlo >> i) & 1;
            rlo = rlo | bit;
            Shl128(qhi, qlo, 1, out qhi, out qlo);
            if (Cmp128(rhi, rlo, dhi, dlo) >= 0)
            {
                Sub128(rhi, rlo, dhi, dlo, out rhi, out rlo);
                qlo = qlo | 1;
            }
            i = i - 1;
        }
    }

    // ================================================================ Exp / Log / Log10 / Pow

    public static double Exp(double d)
    {
        if (IsNaN(d))
            return d;
        if (d > 709.782712893384)
            return double.PositiveInfinity;
        if (d < -745.1332191019412)
            return 0.0;
        return ExpCore(d);
    }

    public static double Log(double d)
    {
        if (IsNaN(d))
            return d;
        if (d < 0)
            return double.NaN;
        if (d == 0)
            return double.NegativeInfinity;
        if (d == double.PositiveInfinity)
            return d;
        return LnCore(d);
    }

    public static double Log10(double d)
    {
        if (IsNaN(d))
            return d;
        if (d < 0)
            return double.NaN;
        if (d == 0)
            return double.NegativeInfinity;
        if (d == double.PositiveInfinity)
            return d;
        return Log10Core(d);
    }

    public static double Log(double a, double newBase)
    {
        if (IsNaN(a))
            return a;
        if (IsNaN(newBase))
            return newBase;
        if (newBase == 1)
            return double.NaN;
        if (a != 1 && (newBase == 0 || newBase == double.PositiveInfinity))
            return double.NaN;
        return Log(a) / Log(newBase);
    }

    private static bool IsInteger(double y)
    {
        return Truncate(y) == y && y - y == 0;     // finite and whole
    }

    private static bool IsOdd(double y)
    {
        // an odd integer (|y| < 2^53: above it every double is even)
        return IsInteger(y) && Abs(y) < 9007199254740992.0 && IsOddInteger(y);
    }

    /// <summary>x^y with C99 Annex F's special cases (corlib calls the C
    /// runtime's pow).</summary>
    public static double Pow(double x, double y)
    {
        if (y == 0)
            return 1.0;                          // even for a NaN x
        if (x == 1)
            return 1.0;                          // even for a NaN y
        if (IsNaN(x))
            return x;
        if (IsNaN(y))
            return y;
        double ax = Abs(x);
        if (y == double.PositiveInfinity || y == double.NegativeInfinity)
        {
            if (ax == 1)
                return 1.0;                      // (-1)^+-Inf
            bool big = ax > 1;
            if (y > 0 == big)
                return double.PositiveInfinity;
            return 0.0;
        }
        bool odd = IsOdd(y);
        if (x == 0)
        {
            if (y < 0)
            {
                if (odd)
                    return CopySign(double.PositiveInfinity, x);
                return double.PositiveInfinity;
            }
            if (odd)
                return x;                        // +-0
            return 0.0;
        }
        if (ax == double.PositiveInfinity)
        {
            double r = 0.0;
            if (y > 0)
                r = double.PositiveInfinity;
            if (x < 0 && odd)
                r = -r;
            return r;
        }
        if (x < 0)
        {
            if (!IsInteger(y))
                return double.NaN;
            double p = PowCore(ax, y);
            if (odd)
                return -p;
            return p;
        }
        return PowCore(x, y);
    }

    // ================================================================ Sin / Cos / Tan

    public static double Sin(double a)
    {
        int ix = High(a) & 0x7FFFFFFF;
        if (ix <= 0x3FE921FB)
            return KernelSin(a, 0.0, 0);
        if (ix >= 0x7FF00000)
            return a - a;                        // NaN, +-Inf -> NaN
        double y0 = 0;
        double y1 = 0;
        int n = RemPio2(a, ref y0, ref y1) & 3;
        if (n == 0)
            return KernelSin(y0, y1, 1);
        if (n == 1)
            return KernelCos(y0, y1);
        if (n == 2)
            return -KernelSin(y0, y1, 1);
        return -KernelCos(y0, y1);
    }

    public static double Cos(double d)
    {
        int ix = High(d) & 0x7FFFFFFF;
        if (ix <= 0x3FE921FB)
            return KernelCos(d, 0.0);
        if (ix >= 0x7FF00000)
            return d - d;
        double y0 = 0;
        double y1 = 0;
        int n = RemPio2(d, ref y0, ref y1) & 3;
        if (n == 0)
            return KernelCos(y0, y1);
        if (n == 1)
            return -KernelSin(y0, y1, 1);
        if (n == 2)
            return -KernelCos(y0, y1);
        return KernelSin(y0, y1, 1);
    }

    public static double Tan(double a)
    {
        int ix = High(a) & 0x7FFFFFFF;
        if (ix <= 0x3FE921FB)
            return KernelTan(a, 0.0, 1);
        if (ix >= 0x7FF00000)
            return a - a;
        double y0 = 0;
        double y1 = 0;
        int n = RemPio2(a, ref y0, ref y1);
        if ((n & 1) == 0)
            return KernelTan(y0, y1, 1);
        return KernelTan(y0, y1, -1);
    }

    // fdlibm k_sin.c: sin(x + y), |x| <= pi/4, y the tail of x (iy = 0: none)
    private const double S1 = -1.66666666666666324348e-01;
    private const double S2 = 8.33333333332248946124e-03;
    private const double S3 = -1.98412698298579493134e-04;
    private const double S4 = 2.75573137070700676789e-06;
    private const double S5 = -2.50507602534068634195e-08;
    private const double S6 = 1.58969099521155010221e-10;

    private static double KernelSin(double x, double y, int iy)
    {
        int ix = High(x) & 0x7FFFFFFF;
        if (ix < 0x3E400000 && (int)x == 0)
            return x;                            // |x| < 2^-27
        double z = x * x;
        double v = z * x;
        double r = S2 + z * (S3 + z * (S4 + z * (S5 + z * S6)));
        if (iy == 0)
            return x + v * (S1 + z * r);
        return x - ((z * (0.5 * y - v * r) - y) - v * S1);
    }

    // fdlibm k_cos.c: cos(x + y), |x| <= pi/4
    private const double C1 = 4.16666666666666019037e-02;
    private const double C2 = -1.38888888888741095749e-03;
    private const double C3 = 2.48015872894767294178e-05;
    private const double C4 = -2.75573143513906633035e-07;
    private const double C5 = 2.08757232129817482790e-09;
    private const double C6 = -1.13596475577881948265e-11;

    private static double KernelCos(double x, double y)
    {
        int ix = High(x) & 0x7FFFFFFF;
        if (ix < 0x3E400000 && (int)x == 0)
            return 1.0;
        double z = x * x;
        double r = z * (C1 + z * (C2 + z * (C3 + z * (C4 + z * (C5 + z * C6)))));
        if (ix < 0x3FD33333)                     // |x| < 0.3
            return 1.0 - (0.5 * z - (z * r - x * y));
        double qx;
        if (ix > 0x3FE90000)                     // |x| > 0.78125
            qx = 0.28125;
        else
            qx = FromBits((long)(ix - 0x00200000) << 32);   // x / 4
        double hz = 0.5 * z - qx;
        double a = 1.0 - qx;
        return a - (hz - (z * r - x * y));
    }

    // fdlibm k_tan.c: tan(x + y) (iy = 1) or -1 / tan(x + y) (iy = -1), |x| <= pi/4
    private const double T0 = 3.33333333333334091986e-01;
    private const double T1 = 1.33333333333201242699e-01;
    private const double T2 = 5.39682539762260521377e-02;
    private const double T3 = 2.18694882948595424599e-02;
    private const double T4 = 8.86323982359930005737e-03;
    private const double T5 = 3.59207910759131235356e-03;
    private const double T6 = 1.45620945432529025516e-03;
    private const double T7 = 5.88041240820264096874e-04;
    private const double T8 = 2.46463134818469906812e-04;
    private const double T9 = 7.81794442939557092300e-05;
    private const double T10 = 7.14072491382608190305e-05;
    private const double T11 = -1.85586374855275456654e-05;
    private const double T12 = 2.59073051863633712884e-05;
    private const double Pio4 = 7.85398163397448278999e-01;
    private const double Pio4Lo = 3.06161699786838301793e-17;

    private static double KernelTan(double x, double y, int iy)
    {
        int hx = High(x);
        int ix = hx & 0x7FFFFFFF;
        if (ix < 0x3E300000 && (int)x == 0)      // |x| < 2^-28
        {
            if (((ix | (int)Bits(x)) | (iy + 1)) == 0)
                return 1.0 / Abs(x);
            if (iy == 1)
                return x;
            return -1.0 / x;
        }
        bool big = ix >= 0x3FE59428;             // |x| >= 0.6744
        if (big)
        {
            if (hx < 0)
            {
                x = -x;
                y = -y;
            }
            double zz = Pio4 - x;
            double ww = Pio4Lo - y;
            x = zz + ww;
            y = 0.0;
        }
        double z = x * x;
        double w = z * z;
        double r = T1 + w * (T3 + w * (T5 + w * (T7 + w * (T9 + w * T11))));
        double v = z * (T2 + w * (T4 + w * (T6 + w * (T8 + w * (T10 + w * T12)))));
        double s = z * x;
        r = y + z * (s * (r + v) + y);
        r = r + T0 * s;
        w = x + r;
        if (big)
        {
            v = iy;
            double sign = 1.0;
            if (((hx >> 30) & 2) != 0)
                sign = -1.0;
            return sign * (v - 2.0 * (x - (w * w / (w + v) - r)));
        }
        if (iy == 1)
            return w;
        // -1 / (x + r), accurately
        double z2 = WithLowZero(w);
        double v2 = r - (z2 - x);
        double a = -1.0 / w;
        double t = WithLowZero(a);
        double s2 = 1.0 + t * z2;
        return t + a * (s2 + t * v2);
    }

    // ---- the reduction: x = n * pi/2 + (y0 + y1), |y0 + y1| <= pi/4; returns n

    private const double InvPio2 = 6.36619772367581382433e-01;
    private const double Pio2_1 = 1.57079632673412561417e+00;
    private const double Pio2_1t = 6.07710050650619224932e-11;
    private const double Pio2_2 = 6.07710050630396597660e-11;
    private const double Pio2_2t = 2.02226624879595063154e-21;
    private const double Pio2_3 = 2.02226624871116645580e-21;
    private const double Pio2_3t = 8.47842766036889956997e-32;

    private static int RemPio2(double x, ref double y0, ref double y1)
    {
        int hx = High(x);
        int ix = hx & 0x7FFFFFFF;
        if (ix > 0x413921FB)                     // |x| >= 2^20 * pi/2
            return PayneHanek(x, ref y0, ref y1);
        // fdlibm e_rem_pio2.c, the medium case (Cody-Waite, 3 parts of pi/2)
        double t = Abs(x);
        int n = (int)(t * InvPio2 + 0.5);
        double fn = n;
        double r = t - fn * Pio2_1;
        double w = fn * Pio2_1t;
        int j = ix >> 20;
        y0 = r - w;
        int i = j - ((High(y0) >> 20) & 0x7FF);
        if (i > 16)
        {
            t = r;
            w = fn * Pio2_2;
            r = t - w;
            w = fn * Pio2_2t - ((t - r) - w);
            y0 = r - w;
            i = j - ((High(y0) >> 20) & 0x7FF);
            if (i > 49)
            {
                t = r;
                w = fn * Pio2_3;
                r = t - w;
                w = fn * Pio2_3t - ((t - r) - w);
                y0 = r - w;
            }
        }
        y1 = (r - y0) - w;
        if (hx < 0)
        {
            y0 = -y0;
            y1 = -y1;
            return -n;
        }
        return n;
    }

    // 2/pi, fraction bits 1..1344 (big-endian words; generated with exact
    // integer arithmetic: pi by Machin's formula to 1600 bits)
    private static readonly ulong[] TwoOverPi = {
        0xA2F9836E4E441529UL, 0xFC2757D1F534DDC0UL, 0xDB6295993C439041UL,
        0xFE5163ABDEBBC561UL, 0xB7246E3A424DD2E0UL, 0x06492EEA09D1921CUL,
        0xFE1DEB1CB129A73EUL, 0xE88235F52EBB4484UL, 0xE99C7026B45F7E41UL,
        0x3991D639835339F4UL, 0x9C845F8BBDF9283BUL, 0x1FF897FFDE05980FUL,
        0xEF2F118B5A0A6D1FUL, 0x6D367ECF27CB09B7UL, 0x4F463F669E5FEA2DUL,
        0x7527BAC7EBE5F17BUL, 0x3D0739F78A5292EAUL, 0x6BFB5FB11F8D5D08UL,
        0x56033046FC7B6BABUL, 0xF0CFBC209AF4361DUL, 0xA9E391615EE61B08UL,
    };

    // 64 bits of 2/pi from fraction bit pos + 1 on (bits before bit 1: zero)
    private static ulong Bits64(int pos)
    {
        int k = pos >> 6;                        // floor(pos / 64), pos may be negative
        int off = pos - (k << 6);
        ulong hi = Word(k) << off;
        if (off == 0)
            return hi;
        return hi | (Word(k + 1) >> (64 - off));
    }

    private static ulong Word(int k)
    {
        if (k < 0 || k >= TwoOverPi.Length)
            return 0;
        return TwoOverPi[k];
    }

    // a * b -> hi:lo (128 bits)
    private static ulong MulHi(ulong a, ulong b, out ulong lo)
    {
        ulong a0 = a & 0xFFFFFFFFUL;
        ulong a1 = a >> 32;
        ulong b0 = b & 0xFFFFFFFFUL;
        ulong b1 = b >> 32;
        ulong p00 = a0 * b0;
        ulong p01 = a0 * b1;
        ulong p10 = a1 * b0;
        ulong p11 = a1 * b1;
        ulong mid = (p00 >> 32) + (p01 & 0xFFFFFFFFUL) + (p10 & 0xFFFFFFFFUL);
        lo = (mid << 32) | (p00 & 0xFFFFFFFFUL);
        return p11 + (p01 >> 32) + (p10 >> 32) + (mid >> 32);
    }

    // Veltkamp / Dekker: a * b = hi + lo exactly
    private static double TwoProd(double a, double b, out double lo)
    {
        double hi = a * b;
        double c = 134217729.0;                  // 2^27 + 1
        double ta = c * a;
        double ah = ta - (ta - a);
        double al = a - ah;
        double tb = c * b;
        double bh = tb - (tb - b);
        double bl = b - bh;
        lo = ((ah * bh - hi) + ah * bl + al * bh) + al * bl;
        return hi;
    }

    /// <summary>Payne-Hanek: |x| = m * 2^e, frac(|x| * 2/pi) and its quadrant
    /// from a 256-bit window of 2/pi (the bits above it add multiples of 4,
    /// the ones below less than 2^-147).</summary>
    private static int PayneHanek(double x, ref double y0, ref double y1)
    {
        long b = Bits(x);
        int e = (int)((b >> 52) & 0x7FF) - 1075;
        ulong m = (ulong)(b & 0x000FFFFFFFFFFFFFL) | (1UL << 52);
        int i0 = e - 56;
        ulong g0 = Bits64(i0);
        ulong g1 = Bits64(i0 + 64);
        ulong g2 = Bits64(i0 + 128);
        ulong g3 = Bits64(i0 + 192);
        // q = m * G (little-endian words q0..q4); |x| * 2/pi mod 4 = q / 2^200
        ulong l3;
        ulong h3 = MulHi(m, g3, out l3);
        ulong l2;
        ulong h2 = MulHi(m, g2, out l2);
        ulong l1;
        ulong h1 = MulHi(m, g1, out l1);
        ulong l0;
        ulong h0 = MulHi(m, g0, out l0);
        ulong q0 = l3;
        ulong q1 = h3 + l2;
        ulong c = 0;
        if (q1 < h3)
            c = 1;
        ulong q2 = h2 + l1;
        ulong c2 = 0;
        if (q2 < h2)
            c2 = 1;
        q2 = q2 + c;
        if (q2 < c)
            c2 = c2 + 1;
        ulong q3 = h1 + l0 + c2;               // only its low 10 bits matter
        int n = (int)((q3 >> 8) & 3);
        ulong fhi = (q3 << 56) | (q2 >> 8);
        ulong flo = (q2 << 56) | (q1 >> 8);
        bool negate = false;
        if ((fhi >> 63) != 0)
        {
            // frac >= 1/2: the next quadrant, frac - 1 (negated two's complement)
            n = n + 1;
            negate = true;
            flo = ~flo + 1;
            fhi = ~fhi;
            if (flo == 0)
                fhi = fhi + 1;
        }
        // the fraction (< 1/2) as hi + lo doubles, times pi/2 in double-double
        double d1 = (double)(fhi >> 11) * 1.1102230246251565e-16;            // 2^-53
        double d2 = ((double)(fhi & 0x7FF) + (double)(flo >> 11) * 1.1102230246251565e-16) * 5.421010862427522e-20;   // 2^-53, 2^-64
        double plo;
        double phi = TwoProd(d1, 1.5707963267948966, out plo);
        plo = plo + d1 * 6.123233995736766e-17 + d2 * 1.5707963267948966;
        double r0 = phi + plo;
        double r1 = plo - (r0 - phi);
        if (negate)
        {
            r0 = -r0;
            r1 = -r1;
        }
        if (b < 0)
        {
            y0 = -r0;
            y1 = -r1;
            return -n;
        }
        y0 = r0;
        y1 = r1;
        return n;
    }
}
