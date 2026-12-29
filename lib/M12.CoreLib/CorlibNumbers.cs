#pragma warning disable CS1718   // x != x is the NaN test throughout this file (true only for NaN), not a mistake
// Corlib's number members that Magnos has no runtime routine for, as plain
// C# (docs/CSharpCompatibility.md 1.2 / 1.4). The instantiator binds a
// member reference of System.X to the static method of the same name and
// signature in class CorlibX (GenericInstantiator.StaticShim): an instance
// method's `this` is the first parameter, `ref` for a value type. A
// `constrained. T callvirt` on such a T (T = double in generic code) finds
// the same method (Program.ConstrainedImplOf).
//
// Integers: ToString(format) - the format engine (NumberFormat.cs);
// ToString() stays the runtime's m12_rt_<k>_tostring.
// Double / Single: ToString, ToString(format), Equals (NaN equals NaN, as
// corlib's Equals - unlike ==), CompareTo (NaN below every number), GetHashCode
// (0 and -0 alike, every NaN alike), IsNaN, IsInfinity, IsPositiveInfinity,
// IsNegativeInfinity, IsFinite, IsNegative, IsNormal, IsSubnormal - by the
// IEEE 754 bit pattern.
//
// Kernel subset (no ternary, no delegates): M12.CoreLib is linked into
// M12.Kernel too.

#nullable enable

namespace M12.CoreLib;

public static class CorlibSByte
{
    public static string ToString(ref sbyte self, string? format)
    {
        return NumberFormat.FormatInt64(self, format, 1);
    }
}

public static class CorlibByte
{
    public static string ToString(ref byte self, string? format)
    {
        return NumberFormat.FormatUInt64(self, format);
    }
}

public static class CorlibInt16
{
    public static string ToString(ref short self, string? format)
    {
        return NumberFormat.FormatInt64(self, format, 2);
    }
}

public static class CorlibUInt16
{
    public static string ToString(ref ushort self, string? format)
    {
        return NumberFormat.FormatUInt64(self, format);
    }
}

public static class CorlibInt32
{
    public static string ToString(ref int self, string? format)
    {
        return NumberFormat.FormatInt64(self, format, 4);
    }
}

public static class CorlibUInt32
{
    public static string ToString(ref uint self, string? format)
    {
        return NumberFormat.FormatUInt64(self, format);
    }
}

public static class CorlibInt64
{
    public static string ToString(ref long self, string? format)
    {
        return NumberFormat.FormatInt64(self, format, 8);
    }
}

public static class CorlibUInt64
{
    public static string ToString(ref ulong self, string? format)
    {
        return NumberFormat.FormatUInt64(self, format);
    }
}

public static unsafe class CorlibDouble
{
    private const long SignBit = unchecked((long)0x8000000000000000UL);
    private const long ExpBits = 0x7FF0000000000000L;
    private const long FracBits = 0x000FFFFFFFFFFFFFL;

    private static long Bits(double d)
    {
        return *(long*)&d;
    }

    public static string ToString(ref double self)
    {
        return NumberFormat.FormatDouble(self, null);
    }

    public static string ToString(ref double self, string? format)
    {
        return NumberFormat.FormatDouble(self, format);
    }

    public static bool Equals(ref double self, double obj)
    {
        if (self == obj)
            return true;
        return self != self && obj != obj;     // both NaN
    }

    public static bool Equals(ref double self, object? obj)
    {
        if (obj is double d)
            return Equals(ref self, d);
        return false;
    }

    public static int CompareTo(ref double self, double value)
    {
        if (self < value)
            return -1;
        if (self > value)
            return 1;
        if (self == value)
            return 0;
        // at least one NaN: NaN is below every number, equal to NaN
        if (self != self)
        {
            if (value != value)
                return 0;
            return -1;
        }
        return 1;
    }

    public static int CompareTo(ref double self, object? value)
    {
        if (value == null)
            return 1;
        if (value is double d)
            return CompareTo(ref self, d);
        throw new System.ArgumentException("Object must be of type Double.");
    }

    public static int GetHashCode(ref double self)
    {
        long bits = Bits(self);
        // 0 / -0 and every NaN: one hash (Equals says they are equal)
        if (((bits - 1) & ~SignBit) >= ExpBits)
            bits = bits & ExpBits;
        return unchecked((int)bits) ^ (int)(bits >> 32);
    }

    public static bool IsNaN(double d)
    {
        return d != d;
    }

    public static bool IsInfinity(double d)
    {
        return (Bits(d) & ~SignBit) == ExpBits;
    }

    public static bool IsPositiveInfinity(double d)
    {
        return Bits(d) == ExpBits;
    }

    public static bool IsNegativeInfinity(double d)
    {
        return Bits(d) == (ExpBits | SignBit);
    }

    public static bool IsFinite(double d)
    {
        return (Bits(d) & ExpBits) != ExpBits;
    }

    public static bool IsNegative(double d)
    {
        return Bits(d) < 0;
    }

    public static bool IsNormal(double d)
    {
        long e = Bits(d) & ExpBits;
        return e != 0 && e != ExpBits;
    }

    public static bool IsSubnormal(double d)
    {
        long b = Bits(d);
        return (b & ExpBits) == 0 && (b & FracBits) != 0;
    }
}

public static unsafe class CorlibSingle
{
    private const int SignBit = unchecked((int)0x80000000u);
    private const int ExpBits = 0x7F800000;
    private const int FracBits = 0x007FFFFF;

    private static int Bits(float f)
    {
        return *(int*)&f;
    }

    public static string ToString(ref float self)
    {
        return NumberFormat.FormatSingle(self, null);
    }

    public static string ToString(ref float self, string? format)
    {
        return NumberFormat.FormatSingle(self, format);
    }

    public static bool Equals(ref float self, float obj)
    {
        if (self == obj)
            return true;
        return self != self && obj != obj;
    }

    public static bool Equals(ref float self, object? obj)
    {
        if (obj is float f)
            return Equals(ref self, f);
        return false;
    }

    public static int CompareTo(ref float self, float value)
    {
        if (self < value)
            return -1;
        if (self > value)
            return 1;
        if (self == value)
            return 0;
        if (self != self)
        {
            if (value != value)
                return 0;
            return -1;
        }
        return 1;
    }

    public static int CompareTo(ref float self, object? value)
    {
        if (value == null)
            return 1;
        if (value is float f)
            return CompareTo(ref self, f);
        throw new System.ArgumentException("Object must be of type Single.");
    }

    public static int GetHashCode(ref float self)
    {
        int bits = Bits(self);
        if (((bits - 1) & ~SignBit) >= ExpBits)
            bits = bits & ExpBits;
        return bits;
    }

    public static bool IsNaN(float f)
    {
        return f != f;
    }

    public static bool IsInfinity(float f)
    {
        return (Bits(f) & ~SignBit) == ExpBits;
    }

    public static bool IsPositiveInfinity(float f)
    {
        return Bits(f) == ExpBits;
    }

    public static bool IsNegativeInfinity(float f)
    {
        return Bits(f) == (ExpBits | SignBit);
    }

    public static bool IsFinite(float f)
    {
        return (Bits(f) & ExpBits) != ExpBits;
    }

    public static bool IsNegative(float f)
    {
        return Bits(f) < 0;
    }

    public static bool IsNormal(float f)
    {
        int e = Bits(f) & ExpBits;
        return e != 0 && e != ExpBits;
    }

    public static bool IsSubnormal(float f)
    {
        int b = Bits(f);
        return (b & ExpBits) == 0 && (b & FracBits) != 0;
    }
}
