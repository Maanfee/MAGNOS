// System.Text.Encoding: UTF-8, UTF-16 (both orders), UTF-32, ASCII, Latin-1. What
// can not be written is U+FFFD (or '?'), as .NET's replacement fallback, or an
// exception (throwOnInvalidBytes).

namespace M12.CoreLib.Bcl.Text;

public class DecoderFallbackException : ArgumentException
{
    public DecoderFallbackException() : base("Value does not fall within the expected range.") { }
    public DecoderFallbackException(string? message) : base(message) { }
}

public class EncoderFallbackException : ArgumentException
{
    public EncoderFallbackException() : base("Value does not fall within the expected range.") { }
    public EncoderFallbackException(string? message) : base(message) { }
}

public abstract unsafe class Encoding
{
    private static Encoding? utf8, utf16, utf16be, utf32, ascii, latin1;

    public static Encoding UTF8 { get { return utf8 ??= new UTF8Encoding(true); } }
    public static Encoding Default { get { return defaultOne ??= new UTF8Encoding(false); } }
    public static Encoding Unicode { get { return utf16 ??= new UnicodeEncoding(false, true); } }
    public static Encoding BigEndianUnicode { get { return utf16be ??= new UnicodeEncoding(true, true); } }
    public static Encoding UTF32 { get { return utf32 ??= new UTF32Encoding(false, true); } }
    public static Encoding ASCII { get { return ascii ??= new ASCIIEncoding(); } }
    public static Encoding Latin1 { get { return latin1 ??= new Latin1Encoding(); } }
    private static Encoding? defaultOne;

    public static Encoding GetEncoding(string name)
    {
        if (name == null)
            throw new ArgumentNullException("name");
        switch (name.ToLowerInvariant())
        {
            case "utf-8": case "utf8": case "unicode-1-1-utf-8": case "unicode-2-0-utf-8": case "x-unicode-1-1-utf-8": return UTF8;
            case "utf-16": case "utf-16le": case "unicode": case "ucs-2": return Unicode;
            case "utf-16be": case "unicodefffe": return BigEndianUnicode;
            case "utf-32": case "utf-32le": return UTF32;
            case "us-ascii": case "ascii": return ASCII;
            case "iso-8859-1": case "latin1": return Latin1;
        }
        throw new ArgumentException("'" + name + "' is not a supported encoding name. For information on defining a custom encoding, see the documentation for the Encoding.RegisterProvider method.", "name");
    }

    public static Encoding GetEncoding(int codepage)
    {
        switch (codepage)
        {
            case 0: return Default;
            case 65001: return UTF8;
            case 1200: return Unicode;
            case 1201: return BigEndianUnicode;
            case 12000: return UTF32;
            case 20127: return ASCII;
            case 28591: return Latin1;
        }
        if (codepage < 0 || codepage > 65535)
            throw new ArgumentOutOfRangeException("codepage");
        throw new NotSupportedException("No data is available for encoding " + codepage.ToString() + ". For information on defining a custom encoding, see the documentation for the Encoding.RegisterProvider method.");
    }

    /// <summary>The bytes of n characters into d (null: count only).</summary>
    internal abstract int Encode(char* s, int n, byte* d);

    /// <summary>The characters of n bytes into d (null: count only). A sequence
    /// cut off at the end is an error with flush, else left: used tells how many
    /// bytes were read.</summary>
    internal abstract int Decode(byte* s, int n, char* d, bool flush, out int used);

    public abstract string WebName { get; }
    public abstract string EncodingName { get; }
    public abstract int CodePage { get; }
    public virtual bool IsSingleByte { get { return false; } }
    public virtual byte[] GetPreamble() { return new byte[0]; }
    public abstract int GetMaxByteCount(int charCount);
    public abstract int GetMaxCharCount(int byteCount);

    private static void Range(Array a, int index, int count, string array, string at, string n)
    {
        if (a == null)
            throw new ArgumentNullException(array);
        if (index < 0)
            throw new ArgumentOutOfRangeException(at, "Non-negative number required.");
        if (count < 0)
            throw new ArgumentOutOfRangeException(n, "Non-negative number required.");
        if (a.Length - index < count)
            throw new ArgumentOutOfRangeException(array, "Index and count must refer to a location within the buffer.");
    }

    public virtual int GetByteCount(string s)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        fixed (char* p = s)
            return Encode(p, s.Length, null);
    }

    public virtual int GetByteCount(char[] chars) { return GetByteCount(chars, 0, chars == null ? 0 : chars.Length); }

    public virtual int GetByteCount(char[] chars, int index, int count)
    {
        Range(chars, index, count, "chars", "index", "count");
        if (count == 0)
            return 0;
        fixed (char* p = &chars[0])
            return Encode(p + index, count, null);
    }

    public virtual int GetByteCount(System.ReadOnlySpan<char> chars) { return GetByteCount(chars.ToArray()); }

    public virtual byte[] GetBytes(string s)
    {
        byte[] b = new byte[GetByteCount(s)];
        if (b.Length > 0)
            fixed (char* p = s)
                fixed (byte* q = &b[0])
                    Encode(p, s.Length, q);
        return b;
    }

    public byte[] GetBytes(string s, int index, int count)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        return GetBytes(s.Substring(index, count));
    }

    public virtual byte[] GetBytes(char[] chars) { return GetBytes(chars, 0, chars == null ? 0 : chars.Length); }

    public virtual byte[] GetBytes(char[] chars, int index, int count)
    {
        byte[] b = new byte[GetByteCount(chars, index, count)];
        if (b.Length > 0)
            fixed (char* p = &chars[0])
                fixed (byte* q = &b[0])
                    Encode(p + index, count, q);
        return b;
    }

    public virtual int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
    {
        return Put(GetBytes(chars, charIndex, charCount), bytes, byteIndex);
    }

    public virtual int GetBytes(string s, int charIndex, int charCount, byte[] bytes, int byteIndex)
    {
        return Put(GetBytes(s, charIndex, charCount), bytes, byteIndex);
    }

    private int Put(byte[] b, byte[] bytes, int byteIndex)
    {
        if (bytes == null)
            throw new ArgumentNullException("bytes");
        if (byteIndex < 0 || byteIndex > bytes.Length)
            throw new ArgumentOutOfRangeException("byteIndex", "Index was out of range. Must be non-negative and less than the size of the collection.");
        if (b.Length > bytes.Length - byteIndex)
            throw new ArgumentException("The output byte buffer is too small to contain the encoded data, encoding codepage '" + CodePage + "' and fallback 'System.Text.EncoderReplacementFallback'.", "bytes");
        Array.Copy(b, 0, bytes, byteIndex, b.Length);
        return b.Length;
    }

    public virtual int GetCharCount(byte[] bytes) { return GetCharCount(bytes, 0, bytes == null ? 0 : bytes.Length); }

    public virtual int GetCharCount(byte[] bytes, int index, int count)
    {
        Range(bytes, index, count, "bytes", "index", "count");
        if (count == 0)
            return 0;
        fixed (byte* p = &bytes[0])
            return Decode(p + index, count, null, true, out _);
    }

    public virtual char[] GetChars(byte[] bytes) { return GetChars(bytes, 0, bytes == null ? 0 : bytes.Length); }

    public virtual char[] GetChars(byte[] bytes, int index, int count)
    {
        char[] c = new char[GetCharCount(bytes, index, count)];
        if (c.Length > 0)
            fixed (byte* p = &bytes[0])
                fixed (char* q = &c[0])
                    Decode(p + index, count, q, true, out _);
        return c;
    }

    public virtual int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
    {
        char[] c = GetChars(bytes, byteIndex, byteCount);
        if (chars == null)
            throw new ArgumentNullException("chars");
        if (charIndex < 0 || charIndex > chars.Length)
            throw new ArgumentOutOfRangeException("charIndex", "Index was out of range. Must be non-negative and less than the size of the collection.");
        if (c.Length > chars.Length - charIndex)
            throw new ArgumentException("The output char buffer is too small to contain the decoded characters, encoding codepage '" + CodePage + "' and fallback 'System.Text.DecoderReplacementFallback'.", "chars");
        Array.Copy(c, 0, chars, charIndex, c.Length);
        return c.Length;
    }

    public virtual string GetString(byte[] bytes)
    {
        if (bytes == null)
            throw new ArgumentNullException("bytes");
        return new string(GetChars(bytes, 0, bytes.Length));
    }

    public virtual string GetString(byte[] bytes, int index, int count) { return new string(GetChars(bytes, index, count)); }
    public string GetString(System.ReadOnlySpan<byte> bytes) { return GetString(bytes.ToArray()); }

    /// <summary>What a stream reader has: characters into c, bytes used.</summary>
    internal int Next(byte[] b, int from, int n, char[] c, bool flush, out int used)
    {
        used = 0;
        if (n == 0)
            return 0;
        fixed (byte* p = &b[0])
            fixed (char* q = &c[0])
                return Decode(p + from, n, q, flush, out used);
    }

    public static byte[] Convert(Encoding srcEncoding, Encoding dstEncoding, byte[] bytes)
    {
        if (srcEncoding == null)
            throw new ArgumentNullException("srcEncoding");
        if (dstEncoding == null)
            throw new ArgumentNullException("dstEncoding");
        return dstEncoding.GetBytes(srcEncoding.GetChars(bytes));
    }

    public override bool Equals(object? value) { return value is Encoding e && e.CodePage == CodePage && e.GetPreamble().Length == GetPreamble().Length; }
    public override int GetHashCode() { return CodePage; }

    // the code point at s[i] (i moves past it); -1: half a surrogate pair
    internal static int Point(char* s, int n, ref int i)
    {
        int c = s[i];
        i++;
        if (c < 0xD800 || c > 0xDFFF)
            return c;
        if (c > 0xDBFF || i >= n || s[i] < 0xDC00 || s[i] > 0xDFFF)
            return -1;
        c = 0x10000 + ((c - 0xD800) << 10) + (s[i] - 0xDC00);
        i++;
        return c;
    }

    internal static int Write(char* d, int at, int c)
    {
        if (c < 0x10000)
        {
            if (d != null)
                d[at] = (char)c;
            return at + 1;
        }
        if (d != null)
        {
            d[at] = (char)(0xD800 + ((c - 0x10000) >> 10));
            d[at + 1] = (char)(0xDC00 + ((c - 0x10000) & 0x3FF));
        }
        return at + 2;
    }
}

public unsafe class UTF8Encoding : Encoding
{
    private readonly bool mark;
    private readonly bool strict;

    public UTF8Encoding() : this(false, false) { }
    public UTF8Encoding(bool encoderShouldEmitUTF8Identifier) : this(encoderShouldEmitUTF8Identifier, false) { }

    public UTF8Encoding(bool encoderShouldEmitUTF8Identifier, bool throwOnInvalidBytes)
    {
        mark = encoderShouldEmitUTF8Identifier;
        strict = throwOnInvalidBytes;
    }

    public override string WebName { get { return "utf-8"; } }
    public override string EncodingName { get { return "Unicode (UTF-8)"; } }
    public override int CodePage { get { return 65001; } }
    public override byte[] GetPreamble() { return mark ? new byte[] { 0xEF, 0xBB, 0xBF } : new byte[0]; }
    public override int GetMaxByteCount(int charCount) { return (charCount + 1) * 3; }
    public override int GetMaxCharCount(int byteCount) { return byteCount + 1; }

    internal override int Encode(char* s, int n, byte* d)
    {
        int at = 0;
        int i = 0;
        while (i < n)
        {
            int from = i;
            int c = Point(s, n, ref i);
            if (c < 0)
            {
                if (strict)
                    throw new EncoderFallbackException("Unable to translate Unicode character \\u" + ((int)s[from]).ToString("X4") + " at index " + from + " to specified code page.");
                c = 0xFFFD;
            }
            int len = c < 0x80 ? 1 : c < 0x800 ? 2 : c < 0x10000 ? 3 : 4;
            if (d != null)
            {
                byte* p = d + at;
                if (len == 1)
                    p[0] = (byte)c;
                else if (len == 2)
                {
                    p[0] = (byte)(0xC0 | (c >> 6));
                    p[1] = (byte)(0x80 | (c & 0x3F));
                }
                else if (len == 3)
                {
                    p[0] = (byte)(0xE0 | (c >> 12));
                    p[1] = (byte)(0x80 | ((c >> 6) & 0x3F));
                    p[2] = (byte)(0x80 | (c & 0x3F));
                }
                else
                {
                    p[0] = (byte)(0xF0 | (c >> 18));
                    p[1] = (byte)(0x80 | ((c >> 12) & 0x3F));
                    p[2] = (byte)(0x80 | ((c >> 6) & 0x3F));
                    p[3] = (byte)(0x80 | (c & 0x3F));
                }
            }
            at += len;
        }
        return at;
    }

    internal override int Decode(byte* s, int n, char* d, bool flush, out int used)
    {
        int at = 0;
        int i = 0;
        while (i < n)
        {
            int b = s[i];
            if (b < 0x80)
            {
                if (d != null)
                    d[at] = (char)b;
                at++;
                i++;
                continue;
            }
            // a lead byte, how many follow, the range of the first of them
            int more = b >= 0xC2 && b <= 0xDF ? 1 : b >= 0xE0 && b <= 0xEF ? 2 : b >= 0xF0 && b <= 0xF4 ? 3 : 0;
            int lo = b == 0xE0 ? 0xA0 : b == 0xF0 ? 0x90 : 0x80;
            int hi = b == 0xED ? 0x9F : b == 0xF4 ? 0x8F : 0xBF;
            int c = more == 1 ? b & 0x1F : more == 2 ? b & 0x0F : b & 0x07;
            int k = 1;
            while (k <= more && i + k < n && s[i + k] >= lo && s[i + k] <= hi)
            {
                c = (c << 6) | (s[i + k] & 0x3F);
                lo = 0x80;
                hi = 0xBF;
                k++;
            }
            if (more == 0 || k <= more)
            {
                if (more != 0 && i + k >= n && !flush)
                    break;                      // the rest is still to come
                if (strict)
                    throw new DecoderFallbackException("Unable to translate bytes [" + b.ToString("X2") + "] at index " + i + " from specified code page to Unicode.");
                c = 0xFFFD;
            }
            at = Write(d, at, c);
            i += k;
        }
        used = i;
        return at;
    }
}

public unsafe class UnicodeEncoding : Encoding
{
    public const int CharSize = 2;
    private readonly bool big;
    private readonly bool mark;
    private readonly bool strict;

    public UnicodeEncoding() : this(false, true, false) { }
    public UnicodeEncoding(bool bigEndian, bool byteOrderMark) : this(bigEndian, byteOrderMark, false) { }

    public UnicodeEncoding(bool bigEndian, bool byteOrderMark, bool throwOnInvalidBytes)
    {
        big = bigEndian;
        mark = byteOrderMark;
        strict = throwOnInvalidBytes;
    }

    public override string WebName { get { return big ? "utf-16BE" : "utf-16"; } }
    public override string EncodingName { get { return big ? "Unicode (Big-Endian)" : "Unicode"; } }
    public override int CodePage { get { return big ? 1201 : 1200; } }
    public override byte[] GetPreamble() { return !mark ? new byte[0] : big ? new byte[] { 0xFE, 0xFF } : new byte[] { 0xFF, 0xFE }; }
    public override int GetMaxByteCount(int charCount) { return (charCount + 1) * 2; }
    public override int GetMaxCharCount(int byteCount) { return (byteCount >> 1) + (byteCount & 1) + 1; }

    private static void Bad()
    {
        throw new DecoderFallbackException("Unable to translate bytes from specified code page to Unicode.");
    }

    internal override int Encode(char* s, int n, byte* d)
    {
        int at = 0;
        int i = 0;
        char* two = stackalloc char[2];          // once: a stackalloc is given back when the method returns, not each round
        while (i < n)
        {
            int c = Point(s, n, ref i);
            if (c < 0)
            {
                if (strict)
                    throw new EncoderFallbackException("Unable to translate Unicode character to specified code page.");
                c = 0xFFFD;
            }
            int k = Write(two, 0, c);
            for (int j = 0; j < k; j++, at += 2)
                if (d != null)
                {
                    d[at] = (byte)(big ? two[j] >> 8 : two[j]);
                    d[at + 1] = (byte)(big ? two[j] : two[j] >> 8);
                }
        }
        return at;
    }

    private int Unit(byte* s, int i) { return big ? (s[i] << 8) | s[i + 1] : s[i] | (s[i + 1] << 8); }

    internal override int Decode(byte* s, int n, char* d, bool flush, out int used)
    {
        int at = 0;
        int i = 0;
        while (i < n)
        {
            if (i + 1 >= n)
            {
                if (!flush)
                    break;
                if (strict)
                    Bad();
                at = Write(d, at, 0xFFFD);
                i++;
                break;
            }
            int c = Unit(s, i);
            if (c >= 0xD800 && c <= 0xDFFF)
            {
                if (c <= 0xDBFF && i + 3 >= n && !flush)
                    break;
                if (c <= 0xDBFF && i + 3 < n)
                {
                    int e = Unit(s, i + 2);
                    if (e >= 0xDC00 && e <= 0xDFFF)
                    {
                        at = Write(d, at, 0x10000 + ((c - 0xD800) << 10) + (e - 0xDC00));
                        i += 4;
                        continue;
                    }
                }
                if (strict)
                    Bad();
                c = 0xFFFD;
            }
            at = Write(d, at, c);
            i += 2;
        }
        used = i;
        return at;
    }
}

public sealed unsafe class UTF32Encoding : Encoding
{
    private readonly bool big;
    private readonly bool mark;

    public UTF32Encoding() : this(false, true) { }

    public UTF32Encoding(bool bigEndian, bool byteOrderMark)
    {
        big = bigEndian;
        mark = byteOrderMark;
    }

    public override string WebName { get { return big ? "utf-32BE" : "utf-32"; } }
    public override string EncodingName { get { return big ? "Unicode (UTF-32 Big-Endian)" : "Unicode (UTF-32)"; } }
    public override int CodePage { get { return big ? 12001 : 12000; } }
    public override byte[] GetPreamble() { return !mark ? new byte[0] : big ? new byte[] { 0, 0, 0xFE, 0xFF } : new byte[] { 0xFF, 0xFE, 0, 0 }; }
    public override int GetMaxByteCount(int charCount) { return (charCount + 1) * 4; }
    public override int GetMaxCharCount(int byteCount) { return byteCount / 2 + 2; }

    internal override int Encode(char* s, int n, byte* d)
    {
        int at = 0;
        int i = 0;
        while (i < n)
        {
            int c = Point(s, n, ref i);
            if (c < 0)
                c = 0xFFFD;
            if (d != null)
                for (int k = 0; k < 4; k++)
                    d[at + k] = (byte)(c >> (big ? 24 - 8 * k : 8 * k));
            at += 4;
        }
        return at;
    }

    internal override int Decode(byte* s, int n, char* d, bool flush, out int used)
    {
        int at = 0;
        int i = 0;
        while (i < n)
        {
            if (i + 4 > n)
            {
                if (flush)
                {
                    at = Write(d, at, 0xFFFD);
                    i = n;
                }
                break;
            }
            uint c = 0;
            for (int k = 0; k < 4; k++)
                c |= (uint)s[i + k] << (big ? 24 - 8 * k : 8 * k);
            at = Write(d, at, c > 0x10FFFF || (c >= 0xD800 && c <= 0xDFFF) ? 0xFFFD : (int)c);
            i += 4;
        }
        used = i;
        return at;
    }
}

public unsafe class ASCIIEncoding : Encoding
{
    public override string WebName { get { return "us-ascii"; } }
    public override string EncodingName { get { return "US-ASCII"; } }
    public override int CodePage { get { return 20127; } }
    public override bool IsSingleByte { get { return true; } }
    public override int GetMaxByteCount(int charCount) { return charCount + 1; }
    public override int GetMaxCharCount(int byteCount) { return byteCount; }

    internal static int Bytes(char* s, int n, byte* d, int limit)
    {
        int at = 0;
        for (int i = 0; i < n;)
        {
            int from = i;
            int c = Point(s, n, ref i);         // a surrogate pair: "??", as .NET's replacement
            if (i - from == 2)
            {
                if (d != null)
                    d[at] = (byte)'?';
                at++;
            }
            if (d != null)
                d[at] = (byte)(c >= 0 && c < limit ? c : '?');
            at++;
        }
        return at;
    }

    internal override int Encode(char* s, int n, byte* d) { return Bytes(s, n, d, 128); }

    internal override int Decode(byte* s, int n, char* d, bool flush, out int used)
    {
        used = n;
        if (d != null)
            for (int i = 0; i < n; i++)
                d[i] = s[i] < 128 ? (char)s[i] : '\uFFFD';
        return n;
    }
}

internal sealed unsafe class Latin1Encoding : Encoding
{
    public override string WebName { get { return "iso-8859-1"; } }
    public override string EncodingName { get { return "Western European (ISO)"; } }
    public override int CodePage { get { return 28591; } }
    public override bool IsSingleByte { get { return true; } }
    public override int GetMaxByteCount(int charCount) { return charCount + 1; }
    public override int GetMaxCharCount(int byteCount) { return byteCount; }

    internal override int Encode(char* s, int n, byte* d) { return ASCIIEncoding.Bytes(s, n, d, 256); }

    internal override int Decode(byte* s, int n, char* d, bool flush, out int used)
    {
        used = n;
        if (d != null)
            for (int i = 0; i < n; i++)
                d[i] = (char)s[i];
        return n;
    }
}
