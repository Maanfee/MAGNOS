// System.Guid (C# roadmap 4.1). NewGuid's bits come from Random.Shared: unique
// enough for names, not for secrets.

namespace M12.CoreLib.Bcl;

public readonly struct Guid : IFormattable, IComparable, IComparable<System.Guid>, IEquatable<System.Guid>
{
    public static readonly System.Guid Empty = default;

    // the text's 32 digits, two words
    private readonly ulong hi;
    private readonly ulong lo;

    private Guid(ulong hi, ulong lo)
    {
        this.hi = hi;
        this.lo = lo;
    }

    public Guid(int a, short b, short c, byte[] d)
    {
        if (d == null)
            throw new ArgumentNullException("d");
        if (d.Length != 8)
            throw new ArgumentException("Byte array for Guid must be exactly 8 bytes long.", "d");
        hi = (ulong)(uint)a << 32 | (ulong)(ushort)b << 16 | (ushort)c;
        for (int i = 0; i < 8; i++)
            lo = lo << 8 | d[i];
    }

    public Guid(byte[] b)
    {
        if (b == null)
            throw new ArgumentNullException("b");
        if (b.Length != 16)
            throw new ArgumentException("Byte array for Guid must be exactly 16 bytes long.", "b");
        hi = (ulong)BitConverter.ToUInt32(b, 0) << 32 | (ulong)BitConverter.ToUInt16(b, 4) << 16 | BitConverter.ToUInt16(b, 6);
        for (int i = 8; i < 16; i++)
            lo = lo << 8 | b[i];
    }

    public Guid(string g)
    {
        if (g == null)
            throw new ArgumentNullException("g");
        if (!Read(g, out hi, out lo))
            throw new FormatException("Unrecognized Guid format.");
    }

    // 32 digits; 8-4-4-4-12; that in {} or ()
    private static bool Read(string g, out ulong hi, out ulong lo)
    {
        hi = lo = 0;
        string s = g.Trim();
        if (s.Length == 38 && ((s[0] == '{' && s[37] == '}') || (s[0] == '(' && s[37] == ')')))
            s = s.Substring(1, 36);
        bool lines = s.Length == 36;
        if (!lines && s.Length != 32)
            return false;
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (lines && (i == 8 || i == 13 || i == 18 || i == 23))
            {
                if (s[i] != '-')
                    return false;
                continue;
            }
            char c = s[i];
            if (!char.IsAsciiHexDigit(c))
                return false;
            uint d = (uint)(c <= '9' ? c - '0' : (c | 32) - 'a' + 10);
            if (n++ < 16)
                hi = hi << 4 | d;
            else
                lo = lo << 4 | d;
        }
        return n == 32;
    }

    private static System.Guid Out(ulong hi, ulong lo) { return (System.Guid)(object)new Guid(hi, lo); }

    public static System.Guid Parse(string input)
    {
        return new System.Guid(input == null ? throw new ArgumentNullException("input") : input);
    }

    public static bool TryParse(string? input, out System.Guid result)
    {
        ulong hi = 0;
        ulong lo = 0;
        bool ok = input != null && Read(input, out hi, out lo);
        result = ok ? Out(hi, lo) : default;
        return ok;
    }

    public static System.Guid NewGuid()
    {
        ulong a = (ulong)System.Random.Shared.NextInt64(long.MinValue, long.MaxValue);
        ulong b = (ulong)System.Random.Shared.NextInt64(long.MinValue, long.MaxValue);
        return Out(a & ~0xF000UL | 0x4000UL, b & 0x3FFFFFFFFFFFFFFFUL | 0x8000000000000000UL);
    }

    public byte[] ToByteArray()
    {
        byte[] b = new byte[16];
        BitConverter.GetBytes((uint)(hi >> 32)).CopyTo(b, 0);
        BitConverter.GetBytes((ushort)(hi >> 16)).CopyTo(b, 4);
        BitConverter.GetBytes((ushort)hi).CopyTo(b, 6);
        for (int i = 0; i < 8; i++)
            b[8 + i] = (byte)(lo >> (56 - 8 * i));
        return b;
    }

    public override string ToString() { return ToString("D", null); }
    public string ToString(string? format) { return ToString(format, null); }

    public string ToString(string? format, IFormatProvider? provider)
    {
        string n = hi.ToString("x16") + lo.ToString("x16");
        if (string.IsNullOrEmpty(format))
            format = "D";
        char f = format.Length == 1 ? (char)(format[0] | 32) : '?';
        if (f == 'n')
            return n;
        if (f != 'd' && f != 'b' && f != 'p')
            throw new FormatException("Format string can be only \"D\", \"d\", \"N\", \"n\", \"P\", \"p\", \"B\", \"b\", \"X\" or \"x\".");
        string d = n.Substring(0, 8) + "-" + n.Substring(8, 4) + "-" + n.Substring(12, 4) + "-" + n.Substring(16, 4) + "-" + n.Substring(20);
        return f == 'd' ? d : f == 'b' ? "{" + d + "}" : "(" + d + ")";
    }

    public int CompareTo(System.Guid value)
    {
        Guid o = (Guid)(object)value;
        return hi != o.hi ? hi < o.hi ? -1 : 1 : lo != o.lo ? lo < o.lo ? -1 : 1 : 0;
    }

    public int CompareTo(object? value) { return value == null ? 1 : value is System.Guid g ? CompareTo(g) : throw new ArgumentException("Object must be of type GUID.", "value"); }
    public bool Equals(System.Guid g) { return CompareTo(g) == 0; }
    public override bool Equals(object? o) { return o is System.Guid g && Equals(g); }
    public override int GetHashCode() { ulong x = hi ^ lo; return (int)x ^ (int)(x >> 32); }
    public static bool operator ==(Guid a, Guid b) { return a.hi == b.hi && a.lo == b.lo; }
    public static bool operator !=(Guid a, Guid b) { return a.hi != b.hi || a.lo != b.lo; }
}
