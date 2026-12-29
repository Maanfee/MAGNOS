// System.Char's members (C# roadmap 4.1). Categories and cases: CharData.cs.

using System.Globalization;

namespace M12.CoreLib.Bcl;

public static class CorlibChar
{
    public static System.TypeCode GetTypeCode(ref char self) { return System.TypeCode.Char; }
    public const char MaxValue = '\uFFFF';

    public static string ToString(ref char self, IFormatProvider? provider) { return ToString(self); }
    public static string ToString(ref char self, string? format, IFormatProvider? provider) { return ToString(self); }
    public static string ToString(char c) { return CorlibString.Ctor(c, 1); }

    public static int CompareTo(ref char self, char value) { return self - value; }

    public static int CompareTo(ref char self, object? value)
    {
        if (value == null)
            return 1;
        if (value is char c)
            return self - c;
        throw new ArgumentException("Object must be of type Char.");
    }

    public static double GetNumericValue(char c) { return CharData.Number(c); }
    public static UnicodeCategory GetUnicodeCategory(char c) { return (UnicodeCategory)CharData.Category(c); }

    private static bool In(char c, int mask) { return (mask >> CharData.Category(c) & 1) != 0; }

    private const int Letters = 0x1F;
    private const int Punctuations = 0x7F << 18;
    private const int Symbols = 0xF << 25;

    public static bool IsLetter(char c)
    {
        if (c < 128)
            return (uint)((c | 0x20) - 'a') <= 25;
        return In(c, Letters);
    }

    public static bool IsDigit(char c)
    {
        if (c < 256)
            return (uint)(c - '0') <= 9;
        return CharData.Category(c) == 8;
    }

    public static bool IsNumber(char c)
    {
        if (c < 128)
            return (uint)(c - '0') <= 9;
        return In(c, 7 << 8);
    }

    public static bool IsLetterOrDigit(char c)
    {
        if (c < 128)
            return (uint)((c | 0x20) - 'a') <= 25 || (uint)(c - '0') <= 9;
        return In(c, Letters | 1 << 8);
    }

    public static bool IsWhiteSpace(char c) { return CharData.IsWhite(c); }
    public static bool IsUpper(char c) { return c < 128 ? (uint)(c - 'A') <= 25 : CharData.Category(c) == 0; }
    public static bool IsLower(char c) { return c < 128 ? (uint)(c - 'a') <= 25 : CharData.Category(c) == 1; }
    public static bool IsPunctuation(char c) { return In(c, Punctuations); }
    public static bool IsSymbol(char c) { return In(c, Symbols); }
    public static bool IsSeparator(char c) { return In(c, 7 << 11); }
    public static bool IsControl(char c) { return c < 32 || (c >= 127 && c < 160); }
    public static bool IsAscii(char c) { return c < 128; }
    public static bool IsAsciiDigit(char c) { return (uint)(c - '0') <= 9; }
    public static bool IsAsciiLetter(char c) { return (uint)((c | 0x20) - 'a') <= 25; }
    public static bool IsAsciiLetterUpper(char c) { return (uint)(c - 'A') <= 25; }
    public static bool IsAsciiLetterLower(char c) { return (uint)(c - 'a') <= 25; }
    public static bool IsAsciiLetterOrDigit(char c) { return IsAsciiLetter(c) || IsAsciiDigit(c); }
    public static bool IsAsciiHexDigit(char c) { return IsAsciiDigit(c) || (uint)((c | 0x20) - 'a') <= 5; }
    public static bool IsAsciiHexDigitUpper(char c) { return IsAsciiDigit(c) || (uint)(c - 'A') <= 5; }
    public static bool IsAsciiHexDigitLower(char c) { return IsAsciiDigit(c) || (uint)(c - 'a') <= 5; }
    public static bool IsBetween(char c, char minInclusive, char maxInclusive) { return c >= minInclusive && c <= maxInclusive; }
    public static bool IsHighSurrogate(char c) { return c >= 0xD800 && c <= 0xDBFF; }
    public static bool IsLowSurrogate(char c) { return c >= 0xDC00 && c <= 0xDFFF; }
    public static bool IsSurrogate(char c) { return c >= 0xD800 && c <= 0xDFFF; }
    public static bool IsSurrogatePair(char highSurrogate, char lowSurrogate) { return IsHighSurrogate(highSurrogate) && IsLowSurrogate(lowSurrogate); }

    private static char At(string s, int index)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        if ((uint)index >= (uint)s.Length)
            throw new ArgumentOutOfRangeException("index");
        return s[index];
    }

    public static bool IsLetter(string s, int index) { return IsLetter(At(s, index)); }
    public static bool IsDigit(string s, int index) { return IsDigit(At(s, index)); }
    public static bool IsLetterOrDigit(string s, int index) { return IsLetterOrDigit(At(s, index)); }
    public static bool IsWhiteSpace(string s, int index) { return IsWhiteSpace(At(s, index)); }
    public static bool IsUpper(string s, int index) { return IsUpper(At(s, index)); }
    public static bool IsLower(string s, int index) { return IsLower(At(s, index)); }
    public static bool IsPunctuation(string s, int index) { return IsPunctuation(At(s, index)); }
    public static bool IsHighSurrogate(string s, int index) { return IsHighSurrogate(At(s, index)); }
    public static bool IsLowSurrogate(string s, int index) { return IsLowSurrogate(At(s, index)); }
    public static bool IsSurrogatePair(string s, int index) { return IsHighSurrogate(At(s, index)) && index + 1 < s.Length && IsLowSurrogate(s[index + 1]); }

    public static char ToUpper(char c) { return (char)CharData.Upper(c); }
    public static char ToLower(char c) { return (char)CharData.Lower(c); }
    public static char ToUpper(char c, CultureInfo culture) { return (char)CharData.Upper(c); }
    public static char ToLower(char c, CultureInfo culture) { return (char)CharData.Lower(c); }
    public static char ToUpperInvariant(char c) { return (char)CharData.Upper(c); }
    public static char ToLowerInvariant(char c) { return (char)CharData.Lower(c); }

    public static int ConvertToUtf32(char highSurrogate, char lowSurrogate)
    {
        if (!IsHighSurrogate(highSurrogate))
            throw new ArgumentOutOfRangeException("highSurrogate", "A valid high surrogate character is between 0xd800 and 0xdbff, inclusive.");
        if (!IsLowSurrogate(lowSurrogate))
            throw new ArgumentOutOfRangeException("lowSurrogate", "A valid low surrogate character is between 0xdc00 and 0xdfff, inclusive.");
        return (highSurrogate - 0xD800) * 0x400 + (lowSurrogate - 0xDC00) + 0x10000;
    }

    public static int ConvertToUtf32(string s, int index)
    {
        char c = At(s, index);
        if (!IsSurrogate(c))
            return c;
        if (IsLowSurrogate(c))
            throw new ArgumentException("Found a low surrogate char without a preceding high surrogate at index: " + index.ToString() + ". The input may not be in this encoding, or may not contain valid Unicode (UTF-16) characters.", "s");
        if (index + 1 >= s.Length || !IsLowSurrogate(s[index + 1]))
            throw new ArgumentException("Found a high surrogate char without a following low surrogate at index: " + index.ToString() + ". The input may not be in this encoding, or may not contain valid Unicode (UTF-16) characters.", "s");
        return ConvertToUtf32(c, s[index + 1]);
    }

    public static string ConvertFromUtf32(int utf32)
    {
        if ((uint)utf32 > 0x10FFFF || (utf32 >= 0xD800 && utf32 <= 0xDFFF))
            throw new ArgumentOutOfRangeException("utf32", "A valid UTF32 value is between 0x000000 and 0x10ffff, inclusive, and should not include surrogate codepoint values (0x00d800 ~ 0x00dfff).");
        if (utf32 < 0x10000)
            return ToString((char)utf32);
        utf32 -= 0x10000;
        return CorlibString.Ctor(new char[] { (char)(0xD800 + (utf32 >> 10)), (char)(0xDC00 + (utf32 & 0x3FF)) });
    }

    public static bool TryParse(string? s, out char result)
    {
        if (s == null || s.Length != 1)
        {
            result = '\0';
            return false;
        }
        result = s[0];
        return true;
    }

    public static char Parse(string s)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        if (s.Length != 1)
            throw new FormatException("String must be exactly one character long.");
        return s[0];
    }
}

public static class CorlibBoolean
{
    public static System.TypeCode GetTypeCode(ref bool self) { return System.TypeCode.Boolean; }
    public static readonly string TrueString = "True";
    public static readonly string FalseString = "False";

    public static string ToString(ref bool self, IFormatProvider? provider) { return self ? "True" : "False"; }

    public static int CompareTo(ref bool self, bool value)
    {
        if (self == value)
            return 0;
        return self ? 1 : -1;
    }

    public static int CompareTo(ref bool self, object? value)
    {
        if (value == null)
            return 1;
        if (value is bool b)
            return CompareTo(ref self, b);
        throw new ArgumentException("Object must be of type Boolean.");
    }

    public static bool TryParse(string? value, out bool result)
    {
        result = false;
        if (value == null)
            return false;
        // white space and NULs around it are allowed
        int i = 0;
        int j = value.Length;
        while (i < j && (value[i] == '\0' || CharData.IsWhite(value[i])))
            i++;
        while (j > i && (value[j - 1] == '\0' || CharData.IsWhite(value[j - 1])))
            j--;
        string s = CorlibString.Substring(value, i, j - i);
        if (CorlibString.Equals(s, "True", StringComparison.OrdinalIgnoreCase))
        {
            result = true;
            return true;
        }
        return CorlibString.Equals(s, "False", StringComparison.OrdinalIgnoreCase);
    }

    public static bool Parse(string value)
    {
        if (value == null)
            throw new ArgumentNullException("value");
        if (TryParse(value, out bool r))
            return r;
        throw new FormatException("String '" + value + "' was not recognized as a valid Boolean.");
    }
}
