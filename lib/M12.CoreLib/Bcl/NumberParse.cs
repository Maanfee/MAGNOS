// Numbers from text: what Int32.Parse, Double.TryParse ... do (C# roadmap 4.1).
//
// Integers and floating point share one reader of the text (NumberText: signs,
// white space, thousands, a decimal point, an exponent - as NumberStyles
// allow), as .NET. A double is correctly rounded: digits * 10^e is divided out
// exactly (Big) when the short way - 15 digits, 10^22 - cannot be exact.

using System.Globalization;

namespace M12.CoreLib.Bcl;

internal enum ParseResult
{
    Ok,
    Format,
    Overflow,
}

/// <summary>The digits of a number's text: 0.d1d2d3... * 10^Scale.</summary>
internal sealed class NumberText
{
    // a double needs at most 767 digits; more are only "not zero"
    private const int MaxDigits = 780;

    internal readonly byte[] Digit;
    internal int Count;
    internal int Scale;
    internal bool Negative;
    internal bool Tail;            // a digit beyond Digit was not zero

    internal NumberText(int length)
    {
        Digit = new byte[length < MaxDigits ? length : MaxDigits];
    }

    private static int Skip(string s, int i, int n)
    {
        while (i < n && (s[i] == ' ' || (uint)(s[i] - 9) <= 4))
            i++;
        return i;
    }

    /// <summary>false: not a number in this style.</summary>
    internal bool Read(string s, NumberStyles style)
    {
        int n = s.Length;
        int i = 0;
        if ((style & NumberStyles.AllowLeadingWhite) != 0)
            i = Skip(s, i, n);
        bool sign = false;
        bool paren = false;
        bool currency = false;
        // a sign, a parenthesis and the currency symbol, in any order
        while (i < n)
        {
            char c = s[i];
            if ((c == '-' || c == '+') && (style & NumberStyles.AllowLeadingSign) != 0 && !sign && !paren)
            {
                sign = true;
                Negative = c == '-';
            }
            else if (c == '(' && (style & NumberStyles.AllowParentheses) != 0 && !sign)
            {
                sign = true;
                paren = true;
                Negative = true;
            }
            else if (c == '\u00A4' && (style & NumberStyles.AllowCurrencySymbol) != 0 && !currency)
                currency = true;
            else if ((c == ' ' || (uint)(c - 9) <= 4) && (style & NumberStyles.AllowLeadingWhite) != 0 && (!sign || currency))
            {
            }
            else
                break;
            i++;
        }
        bool any = false;
        bool point = false;
        bool nonZero = false;
        while (i < n)
        {
            char c = s[i];
            if ((uint)(c - '0') <= 9)
            {
                any = true;
                if (c != '0' || nonZero)
                {
                    nonZero = true;
                    if (Count < Digit.Length)
                    {
                        Digit[Count] = (byte)(c - '0');
                        Count++;
                    }
                    else if (c != '0')
                        Tail = true;
                    if (!point)
                        Scale++;
                }
                else if (point)
                    Scale--;
            }
            else if (c == '.' && (style & NumberStyles.AllowDecimalPoint) != 0 && !point)
                point = true;
            else if (c == ',' && (style & NumberStyles.AllowThousands) != 0 && any && !point)
            {
            }
            else
                break;
            i++;
        }
        if (!any)
            return false;
        if (i < n && (s[i] | 0x20) == 'e' && (style & NumberStyles.AllowExponent) != 0)
        {
            int k = i + 1;
            bool minus = false;
            if (k < n && (s[k] == '+' || s[k] == '-'))
            {
                minus = s[k] == '-';
                k++;
            }
            if (k < n && (uint)(s[k] - '0') <= 9)
            {
                int e = 0;
                while (k < n && (uint)(s[k] - '0') <= 9)
                {
                    if (e < 100000000)
                        e = e * 10 + (s[k] - '0');
                    k++;
                }
                Scale += minus ? -e : e;
                i = k;
            }
        }
        // trailing white space, a sign, the parenthesis, the currency symbol
        while (i < n)
        {
            char c = s[i];
            if ((c == ' ' || (uint)(c - 9) <= 4) && (style & NumberStyles.AllowTrailingWhite) != 0)
            {
            }
            else if ((c == '-' || c == '+') && (style & NumberStyles.AllowTrailingSign) != 0 && !sign)
            {
                sign = true;
                Negative = c == '-';
            }
            else if (c == ')' && paren)
                paren = false;
            else if (c == '\u00A4' && (style & NumberStyles.AllowCurrencySymbol) != 0 && !currency)
                currency = true;
            else
                break;
            i++;
        }
        if (paren)
            return false;
        while (i < n && s[i] == '\0')
            i++;
        if (i < n)
            return false;
        while (Count > 0 && Digit[Count - 1] == 0 && !Tail)
            Count--;
        if (Count == 0)
            Scale = 0;
        return true;
    }
}

internal static class NumberParse
{
    internal static void CheckInteger(NumberStyles style)
    {
        if (((int)style & ~0x7FF) != 0)
            throw new ArgumentException("An undefined NumberStyles value is being used.", "style");
        if ((style & NumberStyles.AllowHexSpecifier) != 0 && ((int)style & ~(int)NumberStyles.HexNumber) != 0)
            throw new ArgumentException("With the AllowHexSpecifier or AllowBinarySpecifier bit set in the enum bit field, the only other valid bits that can be combined into the enum value must be AllowLeadingWhite and AllowTrailingWhite.", "style");
        if ((style & NumberStyles.AllowBinarySpecifier) != 0 && ((int)style & ~(int)NumberStyles.BinaryNumber) != 0)
            throw new ArgumentException("With the AllowHexSpecifier or AllowBinarySpecifier bit set in the enum bit field, the only other valid bits that can be combined into the enum value must be AllowLeadingWhite and AllowTrailingWhite.", "style");
    }

    internal static void CheckFloat(NumberStyles style)
    {
        if (((int)style & ~0x7FF) != 0)
            throw new ArgumentException("An undefined NumberStyles value is being used.", "style");
        if ((style & (NumberStyles.AllowHexSpecifier | NumberStyles.AllowBinarySpecifier)) != 0)
            throw new NotSupportedException("floating point numbers in hexadecimal");
    }

    /// <summary>An integer of `bits` bits, as its value extended to 64.</summary>
    internal static ParseResult Integer(string? s, NumberStyles style, int bits, bool signed, out long value)
    {
        value = 0;
        if (s == null)
            return ParseResult.Format;
        if ((style & (NumberStyles.AllowHexSpecifier | NumberStyles.AllowBinarySpecifier)) != 0)
            return Radix(s, style, bits, signed, out value);
        NumberText t = new NumberText(s.Length);
        if (!t.Read(s, style))
            return ParseResult.Format;
        ulong limit = bits == 64 ? 0xFFFFFFFFFFFFFFFFUL : (1UL << bits) - 1;
        if (signed)
            limit = (1UL << (bits - 1)) - (t.Negative ? 0UL : 1UL);
        else if (t.Negative)
            limit = 0;
        // digits right of the point other than 0
        if (t.Scale < t.Count || t.Scale > 20)
            return ParseResult.Overflow;
        ulong v = 0;
        for (int i = 0; i < t.Scale; i++)
        {
            uint d = i < t.Count ? t.Digit[i] : 0u;
            if (v > (limit - d) / 10 || d > limit)
                return ParseResult.Overflow;
            v = v * 10 + d;
        }
        value = t.Negative ? -(long)v : (long)v;
        return ParseResult.Ok;
    }

    private static ParseResult Radix(string s, NumberStyles style, int bits, bool signed, out long value)
    {
        value = 0;
        int i = 0;
        int n = s.Length;
        if ((style & NumberStyles.AllowLeadingWhite) != 0)
            while (i < n && (s[i] == ' ' || (uint)(s[i] - 9) <= 4))
                i++;
        int shift = (style & NumberStyles.AllowHexSpecifier) != 0 ? 4 : 1;
        ulong v = 0;
        int start = i;
        bool over = false;
        while (i < n)
        {
            int d = Hex(s[i]);
            if (d < 0 || d >> shift != 0)
                break;
            if (v >> (bits - shift) != 0)
                over = true;
            v = v << shift | (uint)d;
            i++;
        }
        if (i == start)
            return ParseResult.Format;
        if ((style & NumberStyles.AllowTrailingWhite) != 0)
            while (i < n && (s[i] == ' ' || (uint)(s[i] - 9) <= 4))
                i++;
        while (i < n && s[i] == '\0')
            i++;
        if (i < n)
            return ParseResult.Format;
        if (over)
            return ParseResult.Overflow;
        int up = 64 - bits;
        value = signed ? (long)(v << up) >> up : (long)v;
        return ParseResult.Ok;
    }

    internal static int Hex(int c)
    {
        if ((uint)(c - '0') <= 9)
            return c - '0';
        c |= 0x20;
        return (uint)(c - 'a') <= 5 ? c - 'a' + 10 : -1;
    }

    internal static long Integer(string s, NumberStyles style, int bits, bool signed, string type)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        ParseResult r = Integer(s, style, bits, signed, out long v);
        if (r == ParseResult.Overflow)
            throw new OverflowException("Value was either too large or too small for " + type + ".");
        if (r == ParseResult.Format)
            throw Bad(s);
        return v;
    }

    internal static FormatException Bad(string s)
    {
        return new FormatException("The input string '" + s + "' was not in a correct format.");
    }

    // ---- floating point

    private static readonly double[] powers =
    {
        1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22,
    };

    /// <summary>A double's bits (single: a float's).</summary>
    internal static bool Float(string? s, NumberStyles style, bool single, out long bits)
    {
        bits = 0;
        if (s == null)
            return false;
        NumberText t = new NumberText(s.Length);
        if (!t.Read(s, style))
            return Named(s, single, out bits);
        long sign = t.Negative ? (single ? 0x80000000L : 1L << 63) : 0;
        bits = Round(t, single) | sign;
        return true;
    }

    private static bool Named(string s, bool single, out long bits)
    {
        long inf = single ? 0x7F800000L : 0x7FF0000000000000L;
        long neg = single ? 0x80000000L : 1L << 63;
        long nan = single ? 0x7FC00000L : 0x7FF8000000000000L;
        s = CorlibString.Trim(s);
        bits = 0;
        bool Is(string text) { return CorlibString.Equals(s, text, StringComparison.OrdinalIgnoreCase); }
        if (Is("Infinity") || Is("+Infinity"))
            bits = inf;
        else if (Is("-Infinity"))
            bits = inf | neg;
        else if (Is("NaN") || Is("+NaN") || Is("-NaN"))
            bits = nan | neg;
        else
            return false;
        return true;
    }

    // the magnitude's bits, correctly rounded (to even)
    private static unsafe long Round(NumberText t, bool single)
    {
        int mantissa = single ? 24 : 53;           // with the hidden bit
        int least = single ? -149 : -1074;         // the exponent of the smallest number
        long infinity = single ? 0x7F800000L : 0x7FF0000000000000L;
        if (t.Count == 0 || t.Scale < -400)
            return 0;
        if (t.Scale > 400)
            return infinity;
        int e10 = t.Scale - t.Count;               // value = digits * 10^e10
        if (t.Count <= 15 && !t.Tail && e10 >= -22 && e10 <= 22 && !single)
        {
            long m = 0;
            for (int i = 0; i < t.Count; i++)
                m = m * 10 + t.Digit[i];
            double d = e10 < 0 ? m / powers[-e10] : m * powers[e10];
            return *(long*)&d;
        }
        Big num = new Big();
        Big one = new Big();
        for (int i = 0; i < t.Count; i++)
        {
            num.MulSmall(10);
            one.Set((ulong)t.Digit[i]);
            num.Add(one);
        }
        if (t.Tail)
        {
            num.MulSmall(10);
            one.Set((ulong)1);
            num.Add(one);
            e10--;
        }
        Big den = new Big();
        den.Set(1);
        if (e10 >= 0)
            num.MulPow10(e10);
        else
            den.MulPow10(-e10);
        // 2^e2 <= num / den * 2^-(mantissa-1) < 2^(e2+1), about; never below `least`
        int e2 = num.Bits() - den.Bits() - mantissa;
        if (e2 < least)
            e2 = least;
        if (e2 > 0)
            den.ShiftLeft(e2);
        else
            num.ShiftLeft(-e2);
        ulong q = Divide(num, den);
        if (q >> mantissa != 0)
        {
            // one bit too many: with the doubled divisor
            bool odd = (q & 1) != 0;
            q >>= 1;
            if (odd)
                num.Add(den);
            den.ShiftLeft(1);
            e2++;
        }
        num.ShiftLeft(1);
        int c = Big.Compare(num, den);
        if (c > 0 || (c == 0 && (q & 1) != 0))
        {
            q++;
            if (q >> mantissa != 0)
            {
                q >>= 1;
                e2++;
            }
        }
        if (q >> (mantissa - 1) == 0)
            return (long)q;                        // subnormal (or 0)
        long exponent = e2 - least + 1;
        if (exponent >= (single ? 255 : 2047))
            return infinity;
        return exponent << (mantissa - 1) | (long)(q & ((1UL << (mantissa - 1)) - 1));
    }

    // num / den, less than 2^56; num becomes the remainder
    private static ulong Divide(Big num, Big den)
    {
        int k = num.Bits() - den.Bits();
        if (k < 0)
            return 0;
        Big d = new Big();
        ulong q = 0;
        for (int i = k; i >= 0; i--)
        {
            d.Copy(den);
            d.ShiftLeft(i);
            q <<= 1;
            if (Big.Compare(num, d) >= 0)
            {
                num.Sub(d);
                q |= 1;
            }
        }
        return q;
    }
}
