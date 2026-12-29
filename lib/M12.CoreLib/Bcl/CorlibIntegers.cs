// The integer types' members (C# roadmap 4.1): order, text to number, number to
// text with a provider, and the small arithmetic ones (Max, Clamp, PopCount ...).
// Text: NumberParse.cs / NumberFormat.cs. ToString(format) of the ten types is
// in M12.CoreLib/CorlibNumbers.cs (the kernel has it too).

using System.Globalization;

namespace M12.CoreLib.Bcl;

public static class CorlibSByte
{
    public static System.TypeCode GetTypeCode(ref sbyte self) { return System.TypeCode.SByte; }
    public static string ToString(ref sbyte self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref sbyte self, string? format, IFormatProvider? provider) { return NumberFormat.FormatInt64((long)self, format, 1); }

    public static int CompareTo(ref sbyte self, sbyte value)
    {
        return self - value;
    }

    public static int CompareTo(ref sbyte self, object? value)
    {
        if (value == null)
            return 1;
        if (value is sbyte v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type SByte.");
    }

    public static sbyte Parse(string s) { return (sbyte)NumberParse.Integer(s, NumberStyles.Integer, 8, true, "a signed byte"); }
    public static sbyte Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static sbyte Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static sbyte Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (sbyte)NumberParse.Integer(s, style, 8, true, "a signed byte");
    }

    public static sbyte Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static sbyte Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out sbyte result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 8, true, out long v) == ParseResult.Ok;
        result = (sbyte)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out sbyte result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out sbyte result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out sbyte result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 8, true, out long v) == ParseResult.Ok;
        result = (sbyte)v;
        return ok;
    }

    public static sbyte Max(sbyte x, sbyte y) { return x >= y ? x : y; }
    public static sbyte Min(sbyte x, sbyte y) { return x <= y ? x : y; }

    public static sbyte Clamp(sbyte value, sbyte min, sbyte max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static int Sign(sbyte value) { return value > 0 ? 1 : value < 0 ? -1 : 0; }
    public static bool IsNegative(sbyte value) { return value < 0; }
    public static bool IsPositive(sbyte value) { return value >= 0; }

    public static sbyte Abs(sbyte value)
    {
        if (value < 0)
        {
            value = (sbyte)(-value);
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static bool IsEvenInteger(sbyte value) { return (value & 1) == 0; }
    public static bool IsOddInteger(sbyte value) { return (value & 1) != 0; }
    public static bool IsPow2(sbyte value) { return (value & (value - 1)) == 0 && value > 0; }
    public static sbyte PopCount(sbyte value) { return (sbyte)Bits.PopCount((byte)value); }
    public static sbyte LeadingZeroCount(sbyte value) { return (sbyte)(Bits.LeadingZeros((byte)value) - 56); }
    public static sbyte TrailingZeroCount(sbyte value) { return (sbyte)(value == 0 ? 8 : Bits.TrailingZeros((byte)value)); }
    public static sbyte RotateLeft(sbyte value, int rotateAmount) { return (sbyte)((byte)value << (rotateAmount & 7) | (byte)value >> (8 - (rotateAmount & 7) & 7)); }
    public static sbyte RotateRight(sbyte value, int rotateAmount) { return (sbyte)((byte)value >> (rotateAmount & 7) | (byte)value << (8 - (rotateAmount & 7) & 7)); }
}

public static class CorlibByte
{
    public static System.TypeCode GetTypeCode(ref byte self) { return System.TypeCode.Byte; }
    public static string ToString(ref byte self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref byte self, string? format, IFormatProvider? provider) { return NumberFormat.FormatUInt64((ulong)self, format); }

    public static int CompareTo(ref byte self, byte value)
    {
        return self - value;
    }

    public static int CompareTo(ref byte self, object? value)
    {
        if (value == null)
            return 1;
        if (value is byte v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type Byte.");
    }

    public static byte Parse(string s) { return (byte)NumberParse.Integer(s, NumberStyles.Integer, 8, false, "an unsigned byte"); }
    public static byte Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static byte Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static byte Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (byte)NumberParse.Integer(s, style, 8, false, "an unsigned byte");
    }

    public static byte Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static byte Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out byte result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 8, false, out long v) == ParseResult.Ok;
        result = (byte)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out byte result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out byte result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out byte result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 8, false, out long v) == ParseResult.Ok;
        result = (byte)v;
        return ok;
    }

    public static byte Max(byte x, byte y) { return x >= y ? x : y; }
    public static byte Min(byte x, byte y) { return x <= y ? x : y; }

    public static byte Clamp(byte value, byte min, byte max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static bool IsEvenInteger(byte value) { return (value & 1) == 0; }
    public static bool IsOddInteger(byte value) { return (value & 1) != 0; }
    public static bool IsPow2(byte value) { return (value & (value - 1)) == 0 && value > 0; }
    public static byte PopCount(byte value) { return (byte)Bits.PopCount((byte)value); }
    public static byte LeadingZeroCount(byte value) { return (byte)(Bits.LeadingZeros((byte)value) - 56); }
    public static byte TrailingZeroCount(byte value) { return (byte)(value == 0 ? 8 : Bits.TrailingZeros((byte)value)); }
    public static byte RotateLeft(byte value, int rotateAmount) { return (byte)((byte)value << (rotateAmount & 7) | (byte)value >> (8 - (rotateAmount & 7) & 7)); }
    public static byte RotateRight(byte value, int rotateAmount) { return (byte)((byte)value >> (rotateAmount & 7) | (byte)value << (8 - (rotateAmount & 7) & 7)); }
}

public static class CorlibInt16
{
    public static System.TypeCode GetTypeCode(ref short self) { return System.TypeCode.Int16; }
    public static string ToString(ref short self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref short self, string? format, IFormatProvider? provider) { return NumberFormat.FormatInt64((long)self, format, 2); }

    public static int CompareTo(ref short self, short value)
    {
        return self - value;
    }

    public static int CompareTo(ref short self, object? value)
    {
        if (value == null)
            return 1;
        if (value is short v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type Int16.");
    }

    public static short Parse(string s) { return (short)NumberParse.Integer(s, NumberStyles.Integer, 16, true, "an Int16"); }
    public static short Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static short Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static short Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (short)NumberParse.Integer(s, style, 16, true, "an Int16");
    }

    public static short Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static short Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out short result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 16, true, out long v) == ParseResult.Ok;
        result = (short)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out short result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out short result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out short result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 16, true, out long v) == ParseResult.Ok;
        result = (short)v;
        return ok;
    }

    public static short Max(short x, short y) { return x >= y ? x : y; }
    public static short Min(short x, short y) { return x <= y ? x : y; }

    public static short Clamp(short value, short min, short max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static int Sign(short value) { return value > 0 ? 1 : value < 0 ? -1 : 0; }
    public static bool IsNegative(short value) { return value < 0; }
    public static bool IsPositive(short value) { return value >= 0; }

    public static short Abs(short value)
    {
        if (value < 0)
        {
            value = (short)(-value);
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static bool IsEvenInteger(short value) { return (value & 1) == 0; }
    public static bool IsOddInteger(short value) { return (value & 1) != 0; }
    public static bool IsPow2(short value) { return (value & (value - 1)) == 0 && value > 0; }
    public static short PopCount(short value) { return (short)Bits.PopCount((ushort)value); }
    public static short LeadingZeroCount(short value) { return (short)(Bits.LeadingZeros((ushort)value) - 48); }
    public static short TrailingZeroCount(short value) { return (short)(value == 0 ? 16 : Bits.TrailingZeros((ushort)value)); }
    public static short RotateLeft(short value, int rotateAmount) { return (short)((ushort)value << (rotateAmount & 15) | (ushort)value >> (16 - (rotateAmount & 15) & 15)); }
    public static short RotateRight(short value, int rotateAmount) { return (short)((ushort)value >> (rotateAmount & 15) | (ushort)value << (16 - (rotateAmount & 15) & 15)); }
}

public static class CorlibUInt16
{
    public static System.TypeCode GetTypeCode(ref ushort self) { return System.TypeCode.UInt16; }
    public static string ToString(ref ushort self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref ushort self, string? format, IFormatProvider? provider) { return NumberFormat.FormatUInt64((ulong)self, format); }

    public static int CompareTo(ref ushort self, ushort value)
    {
        return self - value;
    }

    public static int CompareTo(ref ushort self, object? value)
    {
        if (value == null)
            return 1;
        if (value is ushort v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type UInt16.");
    }

    public static ushort Parse(string s) { return (ushort)NumberParse.Integer(s, NumberStyles.Integer, 16, false, "a UInt16"); }
    public static ushort Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static ushort Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static ushort Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (ushort)NumberParse.Integer(s, style, 16, false, "a UInt16");
    }

    public static ushort Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static ushort Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out ushort result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 16, false, out long v) == ParseResult.Ok;
        result = (ushort)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out ushort result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out ushort result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out ushort result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 16, false, out long v) == ParseResult.Ok;
        result = (ushort)v;
        return ok;
    }

    public static ushort Max(ushort x, ushort y) { return x >= y ? x : y; }
    public static ushort Min(ushort x, ushort y) { return x <= y ? x : y; }

    public static ushort Clamp(ushort value, ushort min, ushort max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static bool IsEvenInteger(ushort value) { return (value & 1) == 0; }
    public static bool IsOddInteger(ushort value) { return (value & 1) != 0; }
    public static bool IsPow2(ushort value) { return (value & (value - 1)) == 0 && value > 0; }
    public static ushort PopCount(ushort value) { return (ushort)Bits.PopCount((ushort)value); }
    public static ushort LeadingZeroCount(ushort value) { return (ushort)(Bits.LeadingZeros((ushort)value) - 48); }
    public static ushort TrailingZeroCount(ushort value) { return (ushort)(value == 0 ? 16 : Bits.TrailingZeros((ushort)value)); }
    public static ushort RotateLeft(ushort value, int rotateAmount) { return (ushort)((ushort)value << (rotateAmount & 15) | (ushort)value >> (16 - (rotateAmount & 15) & 15)); }
    public static ushort RotateRight(ushort value, int rotateAmount) { return (ushort)((ushort)value >> (rotateAmount & 15) | (ushort)value << (16 - (rotateAmount & 15) & 15)); }
}

public static class CorlibInt32
{
    public static System.TypeCode GetTypeCode(ref int self) { return System.TypeCode.Int32; }
    public static string ToString(ref int self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref int self, string? format, IFormatProvider? provider) { return NumberFormat.FormatInt64((long)self, format, 4); }

    public static int CompareTo(ref int self, int value)
    {
        if (self < value)
            return -1;
        return self > value ? 1 : 0;
    }

    public static int CompareTo(ref int self, object? value)
    {
        if (value == null)
            return 1;
        if (value is int v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type Int32.");
    }

    public static int Parse(string s) { return (int)NumberParse.Integer(s, NumberStyles.Integer, 32, true, "an Int32"); }
    public static int Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static int Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static int Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (int)NumberParse.Integer(s, style, 32, true, "an Int32");
    }

    public static int Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static int Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out int result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 32, true, out long v) == ParseResult.Ok;
        result = (int)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out int result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out int result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out int result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 32, true, out long v) == ParseResult.Ok;
        result = (int)v;
        return ok;
    }

    public static int Max(int x, int y) { return x >= y ? x : y; }
    public static int Min(int x, int y) { return x <= y ? x : y; }

    public static int Clamp(int value, int min, int max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static int Sign(int value) { return value > 0 ? 1 : value < 0 ? -1 : 0; }
    public static bool IsNegative(int value) { return value < 0; }
    public static bool IsPositive(int value) { return value >= 0; }

    public static int Abs(int value)
    {
        if (value < 0)
        {
            value = (int)(-value);
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static bool IsEvenInteger(int value) { return (value & 1) == 0; }
    public static bool IsOddInteger(int value) { return (value & 1) != 0; }
    public static bool IsPow2(int value) { return (value & (value - 1)) == 0 && value > 0; }
    public static int PopCount(int value) { return (int)Bits.PopCount((uint)value); }
    public static int LeadingZeroCount(int value) { return (int)(Bits.LeadingZeros((uint)value) - 32); }
    public static int TrailingZeroCount(int value) { return (int)(value == 0 ? 32 : Bits.TrailingZeros((uint)value)); }
    public static int RotateLeft(int value, int rotateAmount) { return (int)((uint)value << (rotateAmount & 31) | (uint)value >> (32 - (rotateAmount & 31) & 31)); }
    public static int RotateRight(int value, int rotateAmount) { return (int)((uint)value >> (rotateAmount & 31) | (uint)value << (32 - (rotateAmount & 31) & 31)); }
}

public static class CorlibUInt32
{
    public static System.TypeCode GetTypeCode(ref uint self) { return System.TypeCode.UInt32; }
    public static string ToString(ref uint self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref uint self, string? format, IFormatProvider? provider) { return NumberFormat.FormatUInt64((ulong)self, format); }

    public static int CompareTo(ref uint self, uint value)
    {
        if (self < value)
            return -1;
        return self > value ? 1 : 0;
    }

    public static int CompareTo(ref uint self, object? value)
    {
        if (value == null)
            return 1;
        if (value is uint v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type UInt32.");
    }

    public static uint Parse(string s) { return (uint)NumberParse.Integer(s, NumberStyles.Integer, 32, false, "a UInt32"); }
    public static uint Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static uint Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static uint Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (uint)NumberParse.Integer(s, style, 32, false, "a UInt32");
    }

    public static uint Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static uint Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out uint result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 32, false, out long v) == ParseResult.Ok;
        result = (uint)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out uint result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out uint result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out uint result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 32, false, out long v) == ParseResult.Ok;
        result = (uint)v;
        return ok;
    }

    public static uint Max(uint x, uint y) { return x >= y ? x : y; }
    public static uint Min(uint x, uint y) { return x <= y ? x : y; }

    public static uint Clamp(uint value, uint min, uint max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static bool IsEvenInteger(uint value) { return (value & 1) == 0; }
    public static bool IsOddInteger(uint value) { return (value & 1) != 0; }
    public static bool IsPow2(uint value) { return (value & (value - 1)) == 0 && value > 0; }
    public static uint PopCount(uint value) { return (uint)Bits.PopCount((uint)value); }
    public static uint LeadingZeroCount(uint value) { return (uint)(Bits.LeadingZeros((uint)value) - 32); }
    public static uint TrailingZeroCount(uint value) { return (uint)(value == 0 ? 32 : Bits.TrailingZeros((uint)value)); }
    public static uint RotateLeft(uint value, int rotateAmount) { return (uint)((uint)value << (rotateAmount & 31) | (uint)value >> (32 - (rotateAmount & 31) & 31)); }
    public static uint RotateRight(uint value, int rotateAmount) { return (uint)((uint)value >> (rotateAmount & 31) | (uint)value << (32 - (rotateAmount & 31) & 31)); }
}

public static class CorlibInt64
{
    public static System.TypeCode GetTypeCode(ref long self) { return System.TypeCode.Int64; }
    public static string ToString(ref long self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref long self, string? format, IFormatProvider? provider) { return NumberFormat.FormatInt64((long)self, format, 8); }

    public static int CompareTo(ref long self, long value)
    {
        if (self < value)
            return -1;
        return self > value ? 1 : 0;
    }

    public static int CompareTo(ref long self, object? value)
    {
        if (value == null)
            return 1;
        if (value is long v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type Int64.");
    }

    public static long Parse(string s) { return (long)NumberParse.Integer(s, NumberStyles.Integer, 64, true, "an Int64"); }
    public static long Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static long Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static long Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (long)NumberParse.Integer(s, style, 64, true, "an Int64");
    }

    public static long Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static long Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out long result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 64, true, out long v) == ParseResult.Ok;
        result = (long)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out long result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out long result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out long result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 64, true, out long v) == ParseResult.Ok;
        result = (long)v;
        return ok;
    }

    public static long Max(long x, long y) { return x >= y ? x : y; }
    public static long Min(long x, long y) { return x <= y ? x : y; }

    public static long Clamp(long value, long min, long max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static int Sign(long value) { return value > 0 ? 1 : value < 0 ? -1 : 0; }
    public static bool IsNegative(long value) { return value < 0; }
    public static bool IsPositive(long value) { return value >= 0; }

    public static long Abs(long value)
    {
        if (value < 0)
        {
            value = (long)(-value);
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static bool IsEvenInteger(long value) { return (value & 1) == 0; }
    public static bool IsOddInteger(long value) { return (value & 1) != 0; }
    public static bool IsPow2(long value) { return (value & (value - 1)) == 0 && value > 0; }
    public static long PopCount(long value) { return (long)Bits.PopCount((ulong)value); }
    public static long LeadingZeroCount(long value) { return (long)(Bits.LeadingZeros((ulong)value) - 0); }
    public static long TrailingZeroCount(long value) { return (long)(value == 0 ? 64 : Bits.TrailingZeros((ulong)value)); }
    public static long RotateLeft(long value, int rotateAmount) { return (long)((ulong)value << (rotateAmount & 63) | (ulong)value >> (64 - (rotateAmount & 63) & 63)); }
    public static long RotateRight(long value, int rotateAmount) { return (long)((ulong)value >> (rotateAmount & 63) | (ulong)value << (64 - (rotateAmount & 63) & 63)); }
}

public static class CorlibUInt64
{
    public static System.TypeCode GetTypeCode(ref ulong self) { return System.TypeCode.UInt64; }
    public static string ToString(ref ulong self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref ulong self, string? format, IFormatProvider? provider) { return NumberFormat.FormatUInt64((ulong)self, format); }

    public static int CompareTo(ref ulong self, ulong value)
    {
        if (self < value)
            return -1;
        return self > value ? 1 : 0;
    }

    public static int CompareTo(ref ulong self, object? value)
    {
        if (value == null)
            return 1;
        if (value is ulong v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type UInt64.");
    }

    public static ulong Parse(string s) { return (ulong)NumberParse.Integer(s, NumberStyles.Integer, 64, false, "a UInt64"); }
    public static ulong Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static ulong Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static ulong Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (ulong)NumberParse.Integer(s, style, 64, false, "a UInt64");
    }

    public static ulong Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static ulong Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out ulong result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 64, false, out long v) == ParseResult.Ok;
        result = (ulong)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out ulong result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out ulong result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out ulong result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 64, false, out long v) == ParseResult.Ok;
        result = (ulong)v;
        return ok;
    }

    public static ulong Max(ulong x, ulong y) { return x >= y ? x : y; }
    public static ulong Min(ulong x, ulong y) { return x <= y ? x : y; }

    public static ulong Clamp(ulong value, ulong min, ulong max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static bool IsEvenInteger(ulong value) { return (value & 1) == 0; }
    public static bool IsOddInteger(ulong value) { return (value & 1) != 0; }
    public static bool IsPow2(ulong value) { return (value & (value - 1)) == 0 && value > 0; }
    public static ulong PopCount(ulong value) { return (ulong)Bits.PopCount((ulong)value); }
    public static ulong LeadingZeroCount(ulong value) { return (ulong)(Bits.LeadingZeros((ulong)value) - 0); }
    public static ulong TrailingZeroCount(ulong value) { return (ulong)(value == 0 ? 64 : Bits.TrailingZeros((ulong)value)); }
    public static ulong RotateLeft(ulong value, int rotateAmount) { return (ulong)((ulong)value << (rotateAmount & 63) | (ulong)value >> (64 - (rotateAmount & 63) & 63)); }
    public static ulong RotateRight(ulong value, int rotateAmount) { return (ulong)((ulong)value >> (rotateAmount & 63) | (ulong)value << (64 - (rotateAmount & 63) & 63)); }
}

public static class CorlibIntPtr
{
    public static string ToString(ref nint self, string? format) { return NumberFormat.FormatInt64((long)self, format, 8); }
    public static string ToString(ref nint self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref nint self, string? format, IFormatProvider? provider) { return NumberFormat.FormatInt64((long)self, format, 8); }

    public static int CompareTo(ref nint self, nint value)
    {
        if (self < value)
            return -1;
        return self > value ? 1 : 0;
    }

    public static int CompareTo(ref nint self, object? value)
    {
        if (value == null)
            return 1;
        if (value is nint v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type IntPtr.");
    }

    public static nint Parse(string s) { return (nint)NumberParse.Integer(s, NumberStyles.Integer, 64, true, "an Int64"); }
    public static nint Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static nint Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static nint Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (nint)NumberParse.Integer(s, style, 64, true, "an Int64");
    }

    public static nint Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static nint Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out nint result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 64, true, out long v) == ParseResult.Ok;
        result = (nint)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out nint result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out nint result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out nint result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 64, true, out long v) == ParseResult.Ok;
        result = (nint)v;
        return ok;
    }

    public static nint Max(nint x, nint y) { return x >= y ? x : y; }
    public static nint Min(nint x, nint y) { return x <= y ? x : y; }

    public static nint Clamp(nint value, nint min, nint max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static int Sign(nint value) { return value > 0 ? 1 : value < 0 ? -1 : 0; }
    public static bool IsNegative(nint value) { return value < 0; }
    public static bool IsPositive(nint value) { return value >= 0; }

    public static nint Abs(nint value)
    {
        if (value < 0)
        {
            value = (nint)(-value);
            if (value < 0)
                throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        }
        return value;
    }

    public static bool IsEvenInteger(nint value) { return (value & 1) == 0; }
    public static bool IsOddInteger(nint value) { return (value & 1) != 0; }
    public static bool IsPow2(nint value) { return (value & (value - 1)) == 0 && value > 0; }
    public static nint PopCount(nint value) { return (nint)Bits.PopCount((ulong)value); }
    public static nint LeadingZeroCount(nint value) { return (nint)(Bits.LeadingZeros((ulong)value) - 0); }
    public static nint TrailingZeroCount(nint value) { return (nint)(value == 0 ? 64 : Bits.TrailingZeros((ulong)value)); }
    public static nint RotateLeft(nint value, int rotateAmount) { return (nint)((nuint)value << (rotateAmount & 63) | (nuint)value >> (64 - (rotateAmount & 63) & 63)); }
    public static nint RotateRight(nint value, int rotateAmount) { return (nint)((nuint)value >> (rotateAmount & 63) | (nuint)value << (64 - (rotateAmount & 63) & 63)); }
}

public static class CorlibUIntPtr
{
    public static string ToString(ref nuint self, string? format) { return NumberFormat.FormatUInt64((ulong)self, format); }
    public static string ToString(ref nuint self, IFormatProvider? provider) { return self.ToString(); }
    public static string ToString(ref nuint self, string? format, IFormatProvider? provider) { return NumberFormat.FormatUInt64((ulong)self, format); }

    public static int CompareTo(ref nuint self, nuint value)
    {
        if (self < value)
            return -1;
        return self > value ? 1 : 0;
    }

    public static int CompareTo(ref nuint self, object? value)
    {
        if (value == null)
            return 1;
        if (value is nuint v)
            return CompareTo(ref self, v);
        throw new ArgumentException("Object must be of type UIntPtr.");
    }

    public static nuint Parse(string s) { return (nuint)NumberParse.Integer(s, NumberStyles.Integer, 64, false, "a UInt64"); }
    public static nuint Parse(string s, IFormatProvider? provider) { return Parse(s); }
    public static nuint Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static nuint Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        NumberParse.CheckInteger(style);
        return (nuint)NumberParse.Integer(s, style, 64, false, "a UInt64");
    }

    public static nuint Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static nuint Parse(System.ReadOnlySpan<char> s, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s)); }

    public static bool TryParse(string? s, out nuint result)
    {
        bool ok = NumberParse.Integer(s, NumberStyles.Integer, 64, false, out long v) == ParseResult.Ok;
        result = (nuint)v;
        return ok;
    }

    public static bool TryParse(string? s, IFormatProvider? provider, out nuint result) { return TryParse(s, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out nuint result) { return TryParse(CorlibString.Ctor(s), out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out nuint result)
    {
        NumberParse.CheckInteger(style);
        bool ok = NumberParse.Integer(s, style, 64, false, out long v) == ParseResult.Ok;
        result = (nuint)v;
        return ok;
    }

    public static nuint Max(nuint x, nuint y) { return x >= y ? x : y; }
    public static nuint Min(nuint x, nuint y) { return x <= y ? x : y; }

    public static nuint Clamp(nuint value, nuint min, nuint max)
    {
        if (min > max)
            throw new ArgumentException("'" + min.ToString() + "' cannot be greater than " + max.ToString() + ".");
        return value < min ? min : value > max ? max : value;
    }

    public static bool IsEvenInteger(nuint value) { return (value & 1) == 0; }
    public static bool IsOddInteger(nuint value) { return (value & 1) != 0; }
    public static bool IsPow2(nuint value) { return (value & (value - 1)) == 0 && value > 0; }
    public static nuint PopCount(nuint value) { return (nuint)Bits.PopCount((ulong)value); }
    public static nuint LeadingZeroCount(nuint value) { return (nuint)(Bits.LeadingZeros((ulong)value) - 0); }
    public static nuint TrailingZeroCount(nuint value) { return (nuint)(value == 0 ? 64 : Bits.TrailingZeros((ulong)value)); }
    public static nuint RotateLeft(nuint value, int rotateAmount) { return (nuint)((nuint)value << (rotateAmount & 63) | (nuint)value >> (64 - (rotateAmount & 63) & 63)); }
    public static nuint RotateRight(nuint value, int rotateAmount) { return (nuint)((nuint)value >> (rotateAmount & 63) | (nuint)value << (64 - (rotateAmount & 63) & 63)); }
}

/// <summary>Bits of a 64-bit word.</summary>
internal static class Bits
{
    internal static int PopCount(ulong v)
    {
        v = v - ((v >> 1) & 0x5555555555555555UL);
        v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
        v = (v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
        return (int)((v * 0x0101010101010101UL) >> 56);
    }

    /// <summary>64 for 0.</summary>
    internal static int LeadingZeros(ulong v)
    {
        if (v == 0)
            return 64;
        int n = 0;
        if (v >> 32 == 0) { n += 32; v <<= 32; }
        if (v >> 48 == 0) { n += 16; v <<= 16; }
        if (v >> 56 == 0) { n += 8; v <<= 8; }
        if (v >> 60 == 0) { n += 4; v <<= 4; }
        if (v >> 62 == 0) { n += 2; v <<= 2; }
        if (v >> 63 == 0) { n += 1; }
        return n;
    }

    /// <summary>64 for 0.</summary>
    internal static int TrailingZeros(ulong v) { return v == 0 ? 64 : 63 - LeadingZeros(v & (0UL - v)); }
}

public static unsafe class CorlibDouble
{
    public static System.TypeCode GetTypeCode(ref double self) { return System.TypeCode.Double; }
    public static string ToString(ref double self, IFormatProvider? provider) { return NumberFormat.FormatDouble(self, null); }
    public static string ToString(ref double self, string? format, IFormatProvider? provider) { return NumberFormat.FormatDouble(self, format); }

    private const NumberStyles Usual = NumberStyles.Float | NumberStyles.AllowThousands;

    public static double Parse(string s) { return Parse(s, Usual, null); }
    public static double Parse(string s, IFormatProvider? provider) { return Parse(s, Usual, provider); }
    public static double Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static double Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        if (!TryParse(s, style, provider, out double r))
            throw NumberParse.Bad(s);
        return r;
    }

    public static double Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static bool TryParse(string? s, out double result) { return TryParse(s, Usual, null, out result); }
    public static bool TryParse(string? s, IFormatProvider? provider, out double result) { return TryParse(s, Usual, null, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out double result) { return TryParse(CorlibString.Ctor(s), Usual, null, out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out double result)
    {
        NumberParse.CheckFloat(style);
        bool ok = NumberParse.Float(s, style, false, out long v);
        result = *(double*)&v;
        return ok;
    }
}

public static unsafe class CorlibSingle
{
    public static System.TypeCode GetTypeCode(ref float self) { return System.TypeCode.Single; }
    public static string ToString(ref float self, IFormatProvider? provider) { return NumberFormat.FormatSingle(self, null); }
    public static string ToString(ref float self, string? format, IFormatProvider? provider) { return NumberFormat.FormatSingle(self, format); }

    private const NumberStyles Usual = NumberStyles.Float | NumberStyles.AllowThousands;

    public static float Parse(string s) { return Parse(s, Usual, null); }
    public static float Parse(string s, IFormatProvider? provider) { return Parse(s, Usual, provider); }
    public static float Parse(string s, NumberStyles style) { return Parse(s, style, null); }

    public static float Parse(string s, NumberStyles style, IFormatProvider? provider)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        if (!TryParse(s, style, provider, out float r))
            throw NumberParse.Bad(s);
        return r;
    }

    public static float Parse(System.ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) { return Parse(CorlibString.Ctor(s), style, provider); }
    public static bool TryParse(string? s, out float result) { return TryParse(s, Usual, null, out result); }
    public static bool TryParse(string? s, IFormatProvider? provider, out float result) { return TryParse(s, Usual, null, out result); }
    public static bool TryParse(System.ReadOnlySpan<char> s, out float result) { return TryParse(CorlibString.Ctor(s), Usual, null, out result); }

    public static bool TryParse(string? s, NumberStyles style, IFormatProvider? provider, out float result)
    {
        NumberParse.CheckFloat(style);
        bool ok = NumberParse.Float(s, style, true, out long v);
        int i = (int)v;
        result = *(float*)&i;
        return ok;
    }
}
