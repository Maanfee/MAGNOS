// System.Enum's members (C# roadmap 4.1). An enum type's descriptor carries its
// constants (TypeDescriptorWriter.EnumNames, the word at d-64): flags (1: [Flags]), the
// underlying type's code, the count, then (value, name) by value, unsigned.

using static M12.Abi.ObjectABI;
using System.Globalization;

namespace M12.CoreLib.Bcl;

public static unsafe class CorlibEnum
{


    private static long* TableAt(long descriptor)
    {
        return *(long**)(descriptor + TYPE_ENUM_TABLE);
    }

    private static long DescriptorOf(Enum e)
    {
        if (e == null)
            throw new NullReferenceException();
        return *(long*)RawObject.AddressOf(e);
    }

    private static long EnumType(Type t, string name)
    {
        if (t == null)
            throw new ArgumentNullException(name);
        long d = RawObject.DescriptorOf(t);
        if ((*(long*)(d + TYPE_FLAGS) & TYPE_FLAG_ENUM) == 0)
            throw new ArgumentException("Type provided must be an Enum.", name);
        return d;
    }

    // the value in a box, extended to 64 bits
    private static long ValueOf(object box, long code)
    {
        byte* p = (byte*)RawObject.AddressOf(box) + 8;
        switch (code)
        {
            case 2: case 5: return *p;
            case 4: return *(sbyte*)p;
            case 3: case 7: return *(ushort*)p;
            case 6: return *(short*)p;
            case 8: return *(int*)p;
            case 9: return *(uint*)p;
            default: return *(long*)p;
        }
    }

    private static bool Signed(long code) { return code == 4 || code == 6 || code == 8 || code == 10; }
    private static int SizeOf(long code) { return code <= 2 || code == 4 || code == 5 ? 1 : code <= 7 ? 2 : code <= 9 ? 4 : 8; }

    private static string Name(long* t, int i) { return (string)RawObject.ObjectAt(t[4 + 2 * i]); }
    private static long Value(long* t, int i) { return t[3 + 2 * i]; }

    private static int Find(long* t, long v)
    {
        int lo = 0;
        int hi = (int)t[2] - 1;
        while (lo <= hi)
        {
            int m = (lo + hi) >> 1;
            long x = Value(t, m);
            if ((ulong)x < (ulong)v)
                lo = m + 1;
            else if (x == v && (m == 0 || Value(t, m - 1) != v))
                return m;
            else
                hi = m - 1;
        }
        return -1;
    }

    private static string Number(long v, long code) { return Signed(code) ? v.ToString() : ((ulong)v).ToString(); }

    // "Read, Write": every bit a name's; null when some are not
    private static string? FlagNames(long* t, long v)
    {
        int n = (int)t[2];
        if (v == 0)
            return n > 0 && Value(t, 0) == 0 ? Name(t, 0) : "0";
        ulong left = (ulong)v;
        string r = "";
        for (int i = n - 1; i >= 0 && left != 0; i--)
        {
            ulong x = (ulong)Value(t, i);
            if (x == 0)
                break;
            if ((left & x) == x)
            {
                left -= x;
                r = r.Length == 0 ? Name(t, i) : Name(t, i) + ", " + r;
            }
        }
        return left != 0 ? null : r;
    }

    private static string Text(long* t, long v, bool flags)
    {
        int i = Find(t, v);
        if (i >= 0)
            return Name(t, i);
        return (flags ? FlagNames(t, v) : null) ?? Number(v, t[1]);
    }

    public static string ToString(Enum self)
    {
        long* t = TableAt(DescriptorOf(self));
        return Text(t, ValueOf(self, t[1]), (t[0] & 1) != 0);
    }

    public static string ToString(Enum self, IFormatProvider? provider) { return ToString(self); }
    public static string ToString(Enum self, string? format, IFormatProvider? provider) { return ToString(self, format); }

    public static string ToString(Enum self, string? format)
    {
        if (format == null || format.Length == 0)
            return ToString(self);
        long* t = TableAt(DescriptorOf(self));
        return Formatted(t, ValueOf(self, t[1]), format);
    }

    private static string Formatted(long* t, long v, string format)
    {
        if (format.Length == 1)
        {
            switch (format[0])
            {
                case 'G': case 'g': return Text(t, v, (t[0] & 1) != 0);
                case 'F': case 'f': return Text(t, v, true);
                case 'D': case 'd': return Number(v, t[1]);
                case 'X': case 'x':
                {
                    int size = SizeOf(t[1]);
                    ulong bits = size == 8 ? (ulong)v : (ulong)v & ((1UL << (size * 8)) - 1);
                    return NumberFormat.FormatUInt64(bits, "X" + (size * 2).ToString());
                }
            }
        }
        throw new FormatException("Format string can be only \"G\", \"g\", \"X\", \"x\", \"F\", \"f\", \"D\" or \"d\".");
    }

    public static string Format(Type enumType, object value, string format)
    {
        long* t = TableAt(EnumType(enumType, "enumType"));
        if (value == null)
            throw new ArgumentNullException("value");
        return Formatted(t, Bits(value), format);
    }

    public static bool HasFlag(Enum self, Enum flag)
    {
        long d = DescriptorOf(self);
        if (flag == null)
            throw new ArgumentNullException("flag");
        if (*(long*)RawObject.AddressOf(flag) != d)
            throw new ArgumentException("The argument type, '" + flag.GetType().ToString() + "', is not the same as the enum type '" + self.GetType().ToString() + "'.");
        long code = TableAt(d)[1];
        long f = ValueOf(flag, code);
        return (ValueOf(self, code) & f) == f;
    }

    public static int CompareTo(Enum self, object? target)
    {
        long d = DescriptorOf(self);
        if (target == null)
            return 1;
        if (*(long*)RawObject.AddressOf(target) != d)
            throw new ArgumentException("Object must be the same type as the enum. The type passed in was '" + target.GetType().ToString() + "'; the enum type was '" + self.GetType().ToString() + "'.");
        long code = TableAt(d)[1];
        long a = ValueOf(self, code), b = ValueOf(target, code);
        if (a == b)
            return 0;
        return (Signed(code) ? a < b : (ulong)a < (ulong)b) ? -1 : 1;
    }

    // the bits of an integer or enum in a box
    private static long Bits(object value)
    {
        if (value is Enum e)
            return ValueOf(e, TableAt(DescriptorOf(e))[1]);
        if (value is int i) return i;
        if (value is uint ui) return ui;
        if (value is long l) return l;
        if (value is ulong ul) return (long)ul;
        if (value is short s) return s;
        if (value is ushort us) return us;
        if (value is byte b) return b;
        if (value is sbyte sb) return sb;
        if (value is char c) return c;
        throw new ArgumentException("The value passed in must be an enum base or an underlying type for an enum, such as an Int32.", "value");
    }

    private static object Box(long descriptor, long v)
    {
        object o = RawObject.NewRaw(descriptor, 16, 0);
        byte* p = (byte*)RawObject.AddressOf(o) + 8;
        switch (SizeOf(TableAt(descriptor)[1]))
        {
            case 1: *p = (byte)v; break;
            case 2: *(ushort*)p = (ushort)v; break;
            case 4: *(uint*)p = (uint)v; break;
            default: *(long*)p = v; break;
        }
        return o;
    }

    public static object ToObject(Type enumType, int value) { return Box(EnumType(enumType, "enumType"), value); }
    public static object ToObject(Type enumType, long value) { return Box(EnumType(enumType, "enumType"), value); }
    public static object ToObject(Type enumType, object value)
    {
        long d = EnumType(enumType, "enumType");
        if (value == null)
            throw new ArgumentNullException("value");
        return Box(d, Bits(value));
    }

    public static string? GetName(Type enumType, object value)
    {
        long* t = TableAt(EnumType(enumType, "enumType"));
        if (value == null)
            throw new ArgumentNullException("value");
        int i = Find(t, Bits(value));
        return i < 0 ? null : Name(t, i);
    }

    public static string? GetName<TEnum>(TEnum value) where TEnum : struct { return GetName(typeof(TEnum), value); }

    public static string[] GetNames(Type enumType)
    {
        long* t = TableAt(EnumType(enumType, "enumType"));
        string[] r = new string[(int)t[2]];
        for (int i = 0; i < r.Length; i++)
            r[i] = Name(t, i);
        return r;
    }

    public static string[] GetNames<TEnum>() where TEnum : struct { return GetNames(typeof(TEnum)); }

    public static TEnum[] GetValues<TEnum>() where TEnum : struct
    {
        long d = EnumType(typeof(TEnum), "enumType");
        long* t = TableAt(d);
        TEnum[] r = new TEnum[(int)t[2]];
        for (int i = 0; i < r.Length; i++)
            r[i] = (TEnum)Box(d, Value(t, i));
        return r;
    }

    public static bool IsDefined(Type enumType, object value)
    {
        long d = EnumType(enumType, "enumType");
        long* t = TableAt(d);
        if (value == null)
            throw new ArgumentNullException("value");
        if (value is string s)
        {
            for (int i = 0; i < (int)t[2]; i++)
                if (Name(t, i) == s)
                    return true;
            return false;
        }
        if (value is Enum e && DescriptorOf(e) != d)
            throw new ArgumentException("Object must be the same type as the enum. The type passed in was '" + e.GetType().ToString() + "'; the enum type was '" + enumType.ToString() + "'.");
        return Find(t, Bits(value)) >= 0;
    }

    public static bool IsDefined<TEnum>(TEnum value) where TEnum : struct { return IsDefined(typeof(TEnum), value); }

    public static Type GetUnderlyingType(Type enumType)
    {
        switch (TableAt(EnumType(enumType, "enumType"))[1])
        {
            case 2: return typeof(bool);
            case 3: return typeof(char);
            case 4: return typeof(sbyte);
            case 5: return typeof(byte);
            case 6: return typeof(short);
            case 7: return typeof(ushort);
            case 8: return typeof(int);
            case 9: return typeof(uint);
            case 10: return typeof(long);
            default: return typeof(ulong);
        }
    }

    // 0: read; 1: not a number or a name; 2: a number out of range
    private static int Read(long* t, string? value, bool ignoreCase, out long result)
    {
        result = 0;
        if (value == null)
            return 1;
        value = CorlibString.Trim(value);
        if (value.Length == 0)
            return 1;
        char c = value[0];
        if (c >= '0' && c <= '9' || c == '-' || c == '+')
        {
            ParseResult r = NumberParse.Integer(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowTrailingWhite, SizeOf(t[1]) * 8, Signed(t[1]), out result);
            if (r != ParseResult.Format)
                return r == ParseResult.Ok ? 0 : 2;
        }
        int at = 0;
        while (at <= value.Length)
        {
            int end = CorlibString.IndexOf(value, ',', at);
            if (end < 0)
                end = value.Length;
            string one = CorlibString.Trim(CorlibString.Substring(value, at, end - at));
            int i = 0;
            int n = (int)t[2];
            while (i < n && !CorlibString.Equals(Name(t, i), one, StringComparison.Ordinal))
                i++;
            if (i == n && ignoreCase)
            {
                i = 0;
                while (i < n && !CorlibString.Equals(Name(t, i), one, StringComparison.OrdinalIgnoreCase))
                    i++;
            }
            if (i == n)
            {
                result = 0;
                return 1;
            }
            result |= Value(t, i);
            at = end + 1;
        }
        return 0;
    }

    private static string Named(string type)
    {
        return type == "Byte" ? "an unsigned byte" : type == "SByte" ? "a signed byte" : (type[0] == 'I' ? "an " : "a ") + type;
    }

    public static object Parse(Type enumType, string value) { return Parse(enumType, value, false); }

    public static object Parse(Type enumType, string value, bool ignoreCase)
    {
        long d = EnumType(enumType, "enumType");
        if (value == null)
            throw new ArgumentNullException("value");
        int r = Read(TableAt(d), value, ignoreCase, out long v);
        if (r == 2)
            throw new OverflowException("Value was either too large or too small for " + Named(GetUnderlyingType(enumType).Name) + ".");
        if (r == 1)
        {
            if (CorlibString.Trim(value).Length == 0)
                throw new ArgumentException("Must specify valid information for parsing in the string.", "value");
            throw new ArgumentException("Requested value '" + value + "' was not found.");
        }
        return Box(d, v);
    }

    public static TEnum Parse<TEnum>(string value) where TEnum : struct { return (TEnum)Parse(typeof(TEnum), value, false); }
    public static TEnum Parse<TEnum>(string value, bool ignoreCase) where TEnum : struct { return (TEnum)Parse(typeof(TEnum), value, ignoreCase); }

    public static bool TryParse<TEnum>(string? value, out TEnum result) where TEnum : struct { return TryParse<TEnum>(value, false, out result); }

    public static bool TryParse<TEnum>(string? value, bool ignoreCase, out TEnum result) where TEnum : struct
    {
        long d = EnumType(typeof(TEnum), "enumType");
        if (Read(TableAt(d), value, ignoreCase, out long v) != 0)
        {
            result = default;
            return false;
        }
        result = (TEnum)Box(d, v);
        return true;
    }

    public static bool TryParse(Type enumType, string? value, out object? result)
    {
        long d = EnumType(enumType, "enumType");
        if (Read(TableAt(d), value, false, out long v) != 0)
        {
            result = null;
            return false;
        }
        result = Box(d, v);
        return true;
    }
}
