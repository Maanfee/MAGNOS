// What System.Char knows about a character (CharTables.cs is generated).

using System.Globalization;

namespace M12.CoreLib.Bcl;

internal static class CharData
{
    internal static int Category(int c)
    {
        ushort[] start = CharTables.RunStart;
        int lo = 0;
        int hi = start.Length - 1;
        while (lo < hi)
        {
            int m = (lo + hi + 1) >> 1;
            if (start[m] <= c)
                lo = m;
            else
                hi = m - 1;
        }
        return CharTables.RunCategory[lo];
    }

    private static int Map(ushort[] t, int c)
    {
        int lo = 0;
        int hi = t.Length / 4 - 1;
        while (lo <= hi)
        {
            int m = (lo + hi) >> 1;
            if (c > t[4 * m + 1])
                lo = m + 1;
            else if (c < t[4 * m])
                hi = m - 1;
            else
                return (c - t[4 * m]) % t[4 * m + 2] == 0 ? (c + t[4 * m + 3]) & 0xFFFF : c;
        }
        return c;
    }

    internal static int Upper(int c)
    {
        if (c < 128)
            return (uint)(c - 'a') <= 25 ? c - 32 : c;
        return Map(CharTables.Upper, c);
    }

    internal static int Lower(int c)
    {
        if (c < 128)
            return (uint)(c - 'A') <= 25 ? c + 32 : c;
        return Map(CharTables.Lower, c);
    }

    /// <summary>-1: not a number.</summary>
    internal static double Number(int c)
    {
        if (c < 128)
            return (uint)(c - '0') <= 9 ? c - '0' : -1;
        ushort[] t = CharTables.NumberRun;
        int lo = 0;
        int hi = t.Length / 2 - 1;
        while (lo <= hi)
        {
            int m = (lo + hi) >> 1;
            if (c > t[2 * m + 1])
                lo = m + 1;
            else if (c < t[2 * m])
                hi = m - 1;
            else
                return CharTables.NumberValue[m] + (c - t[2 * m]);
        }
        return -1;
    }

    internal static bool IsWhite(int c)
    {
        if (c < 128)
            return c == ' ' || (uint)(c - 9) <= 4;
        if (c < 256)
            return c == 0xA0 || c == 0x85;
        return (uint)(Category(c) - (int)UnicodeCategory.SpaceSeparator) <= 2;
    }
}

/// <summary>Characters in the making, then a string.</summary>
internal sealed unsafe class CharBuffer
{
    private char[] buf;
    private int len;

    internal CharBuffer(int capacity)
    {
        buf = new char[capacity < 16 ? 16 : capacity];
    }

    internal int Length
    {
        get { return len; }
        set { len = value; }
    }

    internal char this[int i]
    {
        get { return buf[i]; }
    }

    private void Room(int more)
    {
        if (more > buf.Length - len)
        {
            long n = (long)buf.Length * 2;
            if (n < (long)len + more)
                n = (long)len + more;
            if (n > 0x3FFFFFDF)
            {
                n = 0x3FFFFFDF;
                if (n < (long)len + more)
                    throw new OutOfMemoryException();
            }
            char[] b = new char[(int)n];
            CorlibArray.Copy(buf, 0, b, 0, len);
            buf = b;
        }
    }

    internal void Append(char c)
    {
        if (len == buf.Length)
            Room(1);
        buf[len] = c;
        len++;
    }

    internal void Append(char c, int count)
    {
        for (int i = 0; i < count; i++)
            Append(c);
    }

    internal void Append(string? s)
    {
        if (s != null)
            Append(s, 0, s.Length);
    }

    internal void Append(string s, int from, int count)
    {
        if (count <= 0)
            return;
        Room(count);
        fixed (char* f = s)
        {
            fixed (char* t = buf)
            {
                M12.CoreLib.CorlibString.CopyChars(f + from, t + len, count);
            }
        }
        len += count;
    }

    public override string ToString()
    {
        fixed (char* p = buf)
        {
            return M12.CoreLib.CorlibString.Make(p, len);
        }
    }
}
