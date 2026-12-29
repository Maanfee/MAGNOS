// UTF-8 for Magnos. A string is UTF-16 (CorlibString.cs); everything outside a
// program's own memory - files, paths, arguments, the console, the serial port -
// is UTF-8 bytes. This is the border between the two: what does not fit the
// other side (half a surrogate pair, bytes that are no UTF-8) becomes U+FFFD,
// one for each maximal part, exactly as .NET's Encoding.UTF8 does
// (StringObjectTest compares them on the host CLR).
//
// Written in the kernel's subset: M12.CoreLib is linked into M12.Kernel too.

#nullable enable

namespace M12.CoreLib;

public static unsafe class Utf8
{
    private const int Replacement = 0xFFFD;

    /// <summary>The bytes one character can need: 3 (a surrogate pair, two
    /// characters, needs 4).</summary>
    public const int MaxPerChar = 3;

    /// <summary>The character at s[i] as a code point; i moves behind it.</summary>
    private static int Next(char* s, int length, ref int i)
    {
        int c = s[i];
        i = i + 1;
        if (c < 0xD800 || c > 0xDFFF)
            return c;
        if (c <= 0xDBFF && i < length && s[i] >= 0xDC00 && s[i] <= 0xDFFF)
        {
            int low = s[i];
            i = i + 1;
            return 0x10000 + ((c - 0xD800) << 10) + (low - 0xDC00);
        }
        return Replacement;
    }

    private static int SizeOf(int v)
    {
        if (v < 0x80)
            return 1;
        if (v < 0x800)
            return 2;
        if (v < 0x10000)
            return 3;
        return 4;
    }

    /// <summary>One code point's bytes (1 - 4) to dst; how many.</summary>
    public static int Put(int v, byte* dst)
    {
        if (v < 0x80)
        {
            dst[0] = (byte)v;
            return 1;
        }
        if (v < 0x800)
        {
            dst[0] = (byte)(0xC0 | (v >> 6));
            dst[1] = (byte)(0x80 | (v & 63));
            return 2;
        }
        if (v < 0x10000)
        {
            dst[0] = (byte)(0xE0 | (v >> 12));
            dst[1] = (byte)(0x80 | ((v >> 6) & 63));
            dst[2] = (byte)(0x80 | (v & 63));
            return 3;
        }
        dst[0] = (byte)(0xF0 | (v >> 18));
        dst[1] = (byte)(0x80 | ((v >> 12) & 63));
        dst[2] = (byte)(0x80 | ((v >> 6) & 63));
        dst[3] = (byte)(0x80 | (v & 63));
        return 4;
    }

    /// <summary>How many bytes s is in UTF-8.</summary>
    public static int Count(string s)
    {
        int n = 0;
        int length = s.Length;
        fixed (char* c = s)
        {
            int i = 0;
            while (i < length)
                n = n + SizeOf(Next(c, length, ref i));
        }
        return n;
    }

    /// <summary>The bytes of s from character `from` on, as many whole
    /// characters as fit in `room` bytes at dst; how many bytes. `from` moves
    /// behind what was taken (s.Length: all of it).</summary>
    public static int Encode(string s, ref int from, byte* dst, int room)
    {
        int n = 0;
        int length = s.Length;
        fixed (char* c = s)
        {
            while (from < length)
            {
                int i = from;
                int v = Next(c, length, ref i);
                if (n + SizeOf(v) > room)
                    break;
                n = n + Put(v, dst + n);
                from = i;
            }
        }
        return n;
    }

    /// <summary>s as NUL-terminated bytes at dst (room includes the NUL): how
    /// many bytes without the NUL, or -1 - nothing usable at dst - when s does
    /// not fit or holds a NUL character itself (a path cut there would name
    /// another file).</summary>
    public static int CopyZ(string s, byte* dst, int room)
    {
        int from = 0;
        int n = Encode(s, ref from, dst, room - 1);
        if (from != s.Length)
            return -1;
        for (int i = 0; i < n; i++)
            if (dst[i] == 0)
                return -1;
        dst[n] = 0;
        return n;
    }

    // ---- bytes -> string ----

    /// <summary>The code point at p[at] (`at` moves behind it); a byte sequence
    /// that is none: U+FFFD, `at` behind its longest valid beginning, at least
    /// one byte.</summary>
    private static int Read(byte* p, int count, ref int at)
    {
        int b = p[at];
        at = at + 1;
        if (b < 0x80)
            return b;
        int need = 0;
        int v = 0;
        int lo = 0x80;              // the second byte's range: no overlong form,
        int hi = 0xBF;              // no surrogate, nothing past U+10FFFF
        if (b >= 0xC2 && b <= 0xDF)
        {
            need = 1;
            v = b & 31;
        }
        else if (b >= 0xE0 && b <= 0xEF)
        {
            need = 2;
            v = b & 15;
            if (b == 0xE0)
                lo = 0xA0;
            if (b == 0xED)
                hi = 0x9F;
        }
        else if (b >= 0xF0 && b <= 0xF4)
        {
            need = 3;
            v = b & 7;
            if (b == 0xF0)
                lo = 0x90;
            if (b == 0xF4)
                hi = 0x8F;
        }
        else
            return Replacement;
        while (need > 0)
        {
            if (at >= count || p[at] < lo || p[at] > hi)
                return Replacement;
            v = (v << 6) | (p[at] & 63);
            at = at + 1;
            lo = 0x80;
            hi = 0xBF;
            need = need - 1;
        }
        return v;
    }

    /// <summary>count UTF-8 bytes as a string.</summary>
    public static string Decode(byte* bytes, int count)
    {
        int length = 0;
        int at = 0;
        while (at < count)
        {
            length = length + 1;
            if (Read(bytes, count, ref at) >= 0x10000)
                length = length + 1;
        }
        string s = CorlibString.New(length);
        fixed (char* c = s)
        {
            at = 0;
            int i = 0;
            // (i: the bytes may be another process's to change in between)
            while (at < count && i < length)
            {
                int v = Read(bytes, count, ref at);
                if (v < 0x10000)
                {
                    c[i] = (char)v;
                    i = i + 1;
                }
                else if (i + 1 < length)
                {
                    c[i] = (char)(0xD800 + ((v - 0x10000) >> 10));
                    c[i + 1] = (char)(0xDC00 + ((v - 0x10000) & 0x3FF));
                    i = i + 2;
                }
                else
                    break;
            }
        }
        return s;
    }

    /// <summary>NUL-terminated UTF-8 bytes as a string.</summary>
    public static string DecodeZ(byte* bytes)
    {
        int n = 0;
        while (bytes[n] != 0)
            n = n + 1;
        return Decode(bytes, n);
    }
}
