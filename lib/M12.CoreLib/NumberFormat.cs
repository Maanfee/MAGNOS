// Numbers as text, the way .NET (invariant culture) writes them: the engine
// behind Magnos's $"{x:F2}", x.ToString(), x.ToString("N0") ...
// (docs/CSharpCompatibility.md 1.2 / 1.4).
//
// Integers: D, X / x, B, N, F, E / e, G, P (and none = G), with an optional
// precision; ties round away from zero (25:G1 = 3E+01), as corlib does.
// Doubles / floats: F, N, E / e, G, P, R (and none = shortest round-trip),
// formatted from their EXACT binary value - Dragon4 over a small big-integer
// (Steele & White / Burger & Dybvig): the shortest digits that read back as
// the same value, or exactly the digits asked for with ties to even
// (0.125:F2 = 0.12, 2.5:F0 = 2), so 0.1:F20 = 0.10000000000000000555 as in
// .NET Core 3.0+. NaN, Infinity, -Infinity; -0 keeps its sign (-0.00).
// The shortest form switches to E notation when the decimal exponent is
// above 17 (float: 9) or below -4; G with a precision when it is above it.
//
// Custom formats ("0.00", "#,##0") and C (currency) are for user programs only
// (Bcl/CustomFormat.cs, through CustomText); in the kernel they are a
// NotSupportedException, never a wrong text. An unknown letter is a
// FormatException, as in corlib. Only the invariant culture exists on Magnos.
//
// Written in the kernel's subset (no ternary, no delegates): M12.CoreLib
// is linked into M12.Kernel too. The text is built as bytes and made a string
// by CorlibString.Make.

#nullable enable

namespace M12.CoreLib;

public static unsafe partial class NumberFormat
{
    /// <summary>The text of a custom or currency format, else text stays null.
    /// source: 0 signed, 1 unsigned, 2 the bits of a double, 3 of a float.</summary>
    static partial void CustomText(long value, int source, string? format, ref string? text);

    // ================================================================ entry

    /// <summary>A signed integer of `width` bytes (1, 2, 4, 8) in `format`
    /// (null / "" = G).</summary>
    public static string FormatInt64(long value, string? format, int width)
    {
        string? custom = null;
        CustomText(value, 0, format, ref custom);
        if (custom != null)
            return custom;
        NumBuf b = new NumBuf();
        int kind = 0;
        int prec = -1;
        ParseStandard(format, ref kind, ref prec);
        ulong mag = (ulong)value;
        bool neg = value < 0;
        if (neg)
            mag = (ulong)(-value);   // long.MinValue: 2^63, the right magnitude
        if (kind == 'X' || kind == 'x' || kind == 'B')
        {
            ulong bits = (ulong)value;
            if (width < 8)
                bits = bits & ((1UL << (width * 8)) - 1);
            AppendRadix(b, bits, kind, prec);
            return b.ToText();
        }
        AppendInteger(b, mag, neg, kind, prec);
        return b.ToText();
    }

    /// <summary>An unsigned integer in `format` (null / "" = G).</summary>
    public static string FormatUInt64(ulong value, string? format)
    {
        string? custom = null;
        CustomText((long)value, 1, format, ref custom);
        if (custom != null)
            return custom;
        NumBuf b = new NumBuf();
        int kind = 0;
        int prec = -1;
        ParseStandard(format, ref kind, ref prec);
        if (kind == 'X' || kind == 'x' || kind == 'B')
        {
            AppendRadix(b, value, kind, prec);
            return b.ToText();
        }
        AppendInteger(b, value, false, kind, prec);
        return b.ToText();
    }

    /// <summary>A double in `format` (null / "" = shortest round-trip).</summary>
    public static string FormatDouble(double value, string? format)
    {
        long bits = *(long*)&value;
        string? custom = null;
        CustomText(bits, 2, format, ref custom);
        if (custom != null)
            return custom;
        return FormatFloating(bits, false, format);
    }

    /// <summary>A float in `format` (null / "" = shortest round-trip).</summary>
    public static string FormatSingle(float value, string? format)
    {
        int bits = *(int*)&value;
        string? custom = null;
        CustomText(bits, 3, format, ref custom);
        if (custom != null)
            return custom;
        return FormatFloatingSingle(bits, format);
    }

    // ============================================================ formats

    // format -> its letter and precision (-1: none). null / "" -> 'G'.
    private static void ParseStandard(string? format, ref int kind, ref int prec)
    {
        kind = 'G';
        prec = -1;
        if (format == null)
            return;
        int length = format.Length;
        if (length == 0)
            return;
        fixed (char* f = format)
        {
            int c = f[0];
            bool letter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
            int i = 1;
            int p = 0;
            bool digits = false;
            while (letter && i < length)
            {
                if (f[i] < '0' || f[i] > '9' || i > 9)
                {
                    letter = false;
                    break;
                }
                p = p * 10 + (f[i] - '0');
                digits = true;
                i = i + 1;
            }
            if (!letter)
                throw new System.NotSupportedException("custom numeric format strings are not supported on Magnos");
            if (c == 'C' || c == 'c')
                throw new System.NotSupportedException("the currency format is not supported on Magnos (no culture)");
            int up = c;
            if (up >= 'a' && up <= 'z')
                up = up - 32;
            if (up != 'D' && up != 'X' && up != 'B' && up != 'N' && up != 'F' && up != 'E' && up != 'G' && up != 'P' && up != 'R')
                throw new System.FormatException("Format specifier was invalid.");
            kind = up;
            // lower case: hex digits a-f (x), exponent letter e (e, g, r)
            if (c == 'x' || c == 'e' || c == 'g' || c == 'r')
                kind = c;
            if (digits)
                prec = p;
        }
    }

    // the exponent letter of a format: e for e / g / r, else E
    private static int ExpChar(int kind)
    {
        if (kind == 'e' || kind == 'g' || kind == 'r')
            return 'e';
        return 'E';
    }

    private static int Upper(int kind)
    {
        if (kind >= 'a' && kind <= 'z')
            return kind - 32;
        return kind;
    }

    // X / x / B: the bits as they are, at least prec digits
    private static void AppendRadix(NumBuf b, ulong bits, int kind, int prec)
    {
        byte* tmp = stackalloc byte[64];
        int n = 0;
        int shift = 4;
        ulong mask = 15;
        if (kind == 'B')
        {
            shift = 1;
            mask = 1;
        }
        int a = 'A' - 10;
        if (kind == 'x')
            a = 'a' - 10;
        do
        {
            int d = (int)(bits & mask);
            if (d < 10)
                tmp[n] = (byte)('0' + d);
            else
                tmp[n] = (byte)(a + d);
            n = n + 1;
            bits = bits >> shift;
        } while (bits != 0);
        for (int z = n; z < prec; z++)
            b.Put('0');
        while (n > 0)
        {
            n = n - 1;
            b.Put(tmp[n]);
        }
    }

    // D, N, F, E, G, P, R of an integer
    private static void AppendInteger(NumBuf b, ulong mag, bool neg, int kind, int prec)
    {
        int expChar = ExpChar(kind);
        kind = Upper(kind);
        if (kind == 'R')
            throw new System.FormatException("Format specifier was invalid.");
        Digits d = new Digits();
        d.FromInteger(mag);
        if (kind == 'D')
        {
            if (neg)
                b.Put('-');
            int min = prec;
            if (min < 1)
                min = 1;                     // zero is "0" (it has no digits)
            for (int z = d.Count; z < min; z++)
                b.Put('0');
            AppendDigits(b, d, 0, d.Count);
            return;
        }
        if (kind == 'G')
        {
            int p = prec;
            if (p <= 0)
                p = d.Count;
            d.RoundAwayAt(p);
            if (neg && d.Count > 0)
                b.Put('-');
            AppendGeneral(b, d, p, expChar, true);
            return;
        }
        if (kind == 'E')
        {
            int p = prec;
            if (p < 0)
                p = 6;
            d.RoundAwayAt(p + 1);
            if (neg)
                b.Put('-');
            AppendScientific(b, d, p, expChar, 3);
            return;
        }
        int dec = prec;
        if (dec < 0)
            dec = 2;
        if (kind == 'P')
            d.Scale = d.Scale + 2;
        if (neg)
            b.Put('-');
        AppendFixed(b, d, dec, kind == 'N' || kind == 'P');
        if (kind == 'P')
        {
            b.Put(' ');
            b.Put('%');
        }
    }

    // a double / float (its bits already split by the caller)
    private static string FormatFloating(long bits, bool single, string? format)
    {
        int kind = 0;
        int prec = -1;
        ParseStandard(format, ref kind, ref prec);
        if (kind == 'D' || kind == 'X' || kind == 'x' || kind == 'B')
            throw new System.FormatException("Format specifier was invalid.");
        bool neg = bits < 0;
        int bexp = (int)((bits >> 52) & 0x7FF);
        ulong frac = (ulong)bits & 0xFFFFFFFFFFFFFUL;
        ulong mant;
        int e2;
        if (bexp == 0x7FF)
            return Special(frac != 0, neg);
        if (bexp == 0)
        {
            mant = frac;
            e2 = -1074;
        }
        else
        {
            mant = frac | (1UL << 52);
            e2 = bexp - 1075;
        }
        return FormatParts(mant, e2, neg, frac == 0 && bexp > 1, 17, kind, prec);
    }

    private static string FormatFloatingSingle(int bits, string? format)
    {
        int kind = 0;
        int prec = -1;
        ParseStandard(format, ref kind, ref prec);
        if (kind == 'D' || kind == 'X' || kind == 'x' || kind == 'B')
            throw new System.FormatException("Format specifier was invalid.");
        bool neg = bits < 0;
        int bexp = (bits >> 23) & 0xFF;
        uint frac = (uint)bits & 0x7FFFFFu;
        ulong mant;
        int e2;
        if (bexp == 0xFF)
            return Special(frac != 0, neg);
        if (bexp == 0)
        {
            mant = frac;
            e2 = -149;
        }
        else
        {
            mant = frac | (1u << 23);
            e2 = bexp - 150;
        }
        return FormatParts(mant, e2, neg, frac == 0 && bexp > 1, 9, kind, prec);
    }

    private static string Special(bool nan, bool neg)
    {
        if (nan)
            return "NaN";
        if (neg)
            return "-Infinity";
        return "Infinity";
    }

    // mant * 2^e2 in `kind`; unequalGaps: a power of two above the smallest
    // normal (the gap below is half the one above);
    // roundTrip: 17 (double) / 9 (float) - the shortest form's E threshold
    private static string FormatParts(ulong mant, int e2, bool neg, bool unequalGaps, int roundTrip, int kind, int prec)
    {
        int expChar = ExpChar(kind);
        kind = Upper(kind);
        NumBuf b = new NumBuf();
        Digits d = new Digits();
        if (mant == 0)
        {
            d.Count = 0;
            d.Scale = 0;
        }
        if (kind == 'R' || (kind == 'G' && prec <= 0))
        {
            if (mant != 0)
                d.Shortest(mant, e2, unequalGaps);
            if (neg)
                b.Put('-');
            AppendGeneral(b, d, roundTrip, expChar, false);
            return b.ToText();
        }
        if (kind == 'G')
        {
            if (mant != 0)
                d.Exact(mant, e2, prec, false);
            if (neg)
                b.Put('-');
            AppendGeneral(b, d, prec, expChar, false);
            return b.ToText();
        }
        if (kind == 'E')
        {
            int p = prec;
            if (p < 0)
                p = 6;
            if (mant != 0)
                d.Exact(mant, e2, p + 1, false);
            if (neg)
                b.Put('-');
            AppendScientific(b, d, p, expChar, 3);
            return b.ToText();
        }
        // F, N, P: digits up to `dec` places after the point (P: 2 more)
        int dec = prec;
        if (dec < 0)
            dec = 2;
        int places = dec;
        if (kind == 'P')
            places = dec + 2;
        if (mant != 0)
            d.Exact(mant, e2, places, true);
        if (kind == 'P')
            d.Scale = d.Scale + 2;
        if (neg)
            b.Put('-');
        AppendFixed(b, d, dec, kind == 'N' || kind == 'P');
        if (kind == 'P')
        {
            b.Put(' ');
            b.Put('%');
        }
        return b.ToText();
    }

    // ============================================================ layouts

    private static void AppendDigits(NumBuf b, Digits d, int from, int to)
    {
        for (int i = from; i < to; i++)
            b.Put('0' + d.At(i));
    }

    // ddd,ddd.ff (group: N / P) - `dec` digits after the point
    private static void AppendFixed(NumBuf b, Digits d, int dec, bool group)
    {
        int intDigits = d.Scale;
        if (intDigits <= 0 || d.Count == 0)
            b.Put('0');
        else
        {
            for (int i = 0; i < intDigits; i++)
            {
                if (group && i > 0 && (intDigits - i) % 3 == 0)
                    b.Put(',');
                b.Put('0' + d.At(i));
            }
        }
        if (dec > 0)
        {
            b.Put('.');
            for (int i = 0; i < dec; i++)
                b.Put('0' + d.At(d.Scale + i));
        }
    }

    // d.ddddE+xxx: `dec` digits after the point, at least minExp exponent digits
    private static void AppendScientific(NumBuf b, Digits d, int dec, int expChar, int minExp)
    {
        b.Put('0' + d.At(0));
        if (dec > 0)
        {
            b.Put('.');
            for (int i = 1; i <= dec; i++)
                b.Put('0' + d.At(i));
        }
        int exp = 0;
        if (d.Count > 0)
            exp = d.Scale - 1;
        AppendExponent(b, exp, expChar, minExp);
    }

    private static void AppendExponent(NumBuf b, int exp, int expChar, int minExp)
    {
        b.Put(expChar);
        if (exp < 0)
        {
            b.Put('-');
            exp = -exp;
        }
        else
            b.Put('+');
        byte* tmp = stackalloc byte[12];
        int n = 0;
        do
        {
            tmp[n] = (byte)('0' + exp % 10);
            n = n + 1;
            exp = exp / 10;
        } while (exp != 0);
        for (int z = n; z < minExp; z++)
            b.Put('0');
        while (n > 0)
        {
            n = n - 1;
            b.Put(tmp[n]);
        }
    }

    // G: fixed unless the exponent is above `limit` digits or below -4; no
    // trailing zeros; E with at least 2 exponent digits
    private static void AppendGeneral(NumBuf b, Digits d, int limit, int expChar, bool integer)
    {
        int count = d.Count;
        while (count > 0 && d.At(count - 1) == 0)
            count = count - 1;
        if (count == 0)
        {
            b.Put('0');
            return;
        }
        int scale = d.Scale;
        if (scale > limit || scale < -3)
        {
            b.Put('0' + d.At(0));
            if (count > 1)
            {
                b.Put('.');
                AppendDigits(b, d, 1, count);
            }
            AppendExponent(b, scale - 1, expChar, 2);
            return;
        }
        if (scale <= 0)
        {
            b.Put('0');
            b.Put('.');
            for (int i = 0; i < -scale; i++)
                b.Put('0');
            AppendDigits(b, d, 0, count);
            return;
        }
        for (int i = 0; i < scale; i++)
            b.Put('0' + d.At(i));
        if (count > scale)
        {
            b.Put('.');
            AppendDigits(b, d, scale, count);
        }
    }
}

/// <summary>The decimal digits of a number: value = 0.d0 d1 d2 ... x 10^Scale
/// (Count digits; past them, zeros). No digits = zero.</summary>
internal sealed unsafe class Digits
{
    public byte[] D = new byte[800];
    public int Count;
    public int Scale;

    public int At(int i)
    {
        if (i < 0 || i >= Count)
            return 0;
        return D[i];
    }

    private void Push(int digit)
    {
        if (Count == D.Length)
        {
            byte[] n = new byte[D.Length * 2];
            for (int i = 0; i < Count; i++)
                n[i] = D[i];
            D = n;
        }
        D[Count] = (byte)digit;
        Count = Count + 1;
    }

    public void FromInteger(ulong v)
    {
        Count = 0;
        Scale = 0;
        if (v == 0)
            return;
        byte* tmp = stackalloc byte[24];
        int n = 0;
        while (v != 0)
        {
            tmp[n] = (byte)(v % 10);
            n = n + 1;
            v = v / 10;
        }
        while (n > 0)
        {
            n = n - 1;
            Push(tmp[n]);
        }
        Scale = Count;
    }

    /// <summary>Keep `keep` significant digits, ties away from zero (corlib's
    /// rounding of integers).</summary>
    public void RoundAwayAt(int keep)
    {
        if (keep < 0 || keep >= Count)
            return;
        bool up = D[keep] >= 5;
        Count = keep;
        if (up)
            Increment();
    }

    // +1 in the last kept digit, carrying (999 -> 1000: one digit more in Scale)
    private void Increment()
    {
        int i = Count - 1;
        while (i >= 0)
        {
            if (D[i] < 9)
            {
                D[i] = (byte)(D[i] + 1);
                return;
            }
            D[i] = 0;
            i = i - 1;
        }
        // all nines: 1 followed by zeros, one place higher
        if (Count == 0)
            Push(1);
        else
        {
            D[0] = 1;
            for (int k = 1; k < Count; k++)
                D[k] = 0;
        }
        Scale = Scale + 1;
    }

    // ---- Dragon4 ----

    // r / s = the value; mp / mm = half the gaps to the neighbours (shortest)
    private Big r = new Big();
    private Big s = new Big();
    private Big mp = new Big();
    private Big mm = new Big();
    private Big t = new Big();

    // r/s = mant * 2^e2, scaled by 2 (room for the half gaps); returns the
    // estimate k of the decimal exponent (value about 10^k)
    private int Setup(ulong mant, int e2, bool unequalGaps, bool margins)
    {
        int shift = 1;
        if (unequalGaps)
            shift = 2;
        r.Set(mant);
        if (e2 >= 0)
        {
            r.ShiftLeft(e2 + shift);
            s.Set(1);
            s.ShiftLeft(shift);
            if (margins)
            {
                mp.Set(1);
                mp.ShiftLeft(e2 + shift - 1);
                mm.Set(1);
                mm.ShiftLeft(e2);
            }
        }
        else
        {
            r.ShiftLeft(shift);
            s.Set(1);
            s.ShiftLeft(-e2 + shift);
            if (margins)
            {
                mp.Set(1);
                mp.ShiftLeft(shift - 1);
                mm.Set(1);
            }
        }
        // floor(log10(2^hi)) for the value's highest bit (an underestimate by at most 1)
        int hi = Big.BitLength(mant) - 1 + e2;
        int k = (hi * 78913) >> 18;
        return k + 1;
    }

    // value/10^k into [0.1, 1): s *= 10^k (k > 0) or r (and gaps) *= 10^-k
    private void ScaleBy(int k, bool margins)
    {
        if (k > 0)
            s.MulPow10(k);
        else if (k < 0)
        {
            r.MulPow10(-k);
            if (margins)
            {
                mp.MulPow10(-k);
                mm.MulPow10(-k);
            }
        }
    }

    /// <summary>The shortest digits that read back as mant * 2^e2 (round to
    /// even: the bounds are inclusive when mant is even).</summary>
    public void Shortest(ulong mant, int e2, bool unequalGaps)
    {
        Count = 0;
        bool even = (mant & 1) == 0;
        int k = Setup(mant, e2, unequalGaps, true);
        ScaleBy(k, true);
        // the high bound reaches 10^k: one place more
        t.Copy(r);
        t.Add(mp);
        int c = Big.Compare(t, s);
        if (c > 0 || (even && c == 0))
        {
            k = k + 1;
            s.MulSmall(10);
        }
        else
        {
            // a low estimate: r/s below 0.1 - bring the first digit up
            t.Copy(r);
            t.Add(mp);
            t.MulSmall(10);
            int c2 = Big.Compare(t, s);
            if (c2 < 0 || (!even && c2 == 0))
            {
                k = k - 1;
                r.MulSmall(10);
                mp.MulSmall(10);
                mm.MulSmall(10);
            }
        }
        Scale = k;
        while (true)
        {
            r.MulSmall(10);
            mp.MulSmall(10);
            mm.MulSmall(10);
            int digit = 0;
            while (Big.Compare(r, s) >= 0)
            {
                r.Sub(s);
                digit = digit + 1;
            }
            int lc = Big.Compare(r, mm);
            bool low = lc < 0 || (even && lc == 0);
            t.Copy(r);
            t.Add(mp);
            int hc = Big.Compare(t, s);
            bool high = hc > 0 || (even && hc == 0);
            if (!low && !high)
            {
                Push(digit);
                continue;
            }
            if (low && high)
            {
                // both neighbours' halves reached: the nearer of d, d+1
                t.Copy(r);
                t.ShiftLeft(1);
                int c3 = Big.Compare(t, s);
                if (c3 > 0 || (c3 == 0 && (digit & 1) != 0))
                    digit = digit + 1;
            }
            else if (high)
                digit = digit + 1;
            if (digit == 10)
            {
                Push(9);
                Increment();
            }
            else
                Push(digit);
            return;
        }
    }

    /// <summary>The exact digits of mant * 2^e2, rounded (ties to even) to
    /// `n` significant digits, or (afterPoint) to `n` places after the
    /// decimal point.</summary>
    public void Exact(ulong mant, int e2, int n, bool afterPoint)
    {
        Count = 0;
        int k = Setup(mant, e2, false, false);
        ScaleBy(k, false);
        if (Big.Compare(r, s) >= 0)
        {
            k = k + 1;
            s.MulSmall(10);
        }
        else
        {
            t.Copy(r);
            t.MulSmall(10);
            if (Big.Compare(t, s) < 0)
            {
                k = k - 1;
                r.MulSmall(10);
            }
        }
        Scale = k;
        int want = n;
        if (afterPoint)
            want = k + n;
        if (want < 0)
        {
            // below half of the last place: zero
            Count = 0;
            Scale = 0;
            return;
        }
        for (int i = 0; i < want; i++)
        {
            r.MulSmall(10);
            int digit = 0;
            while (Big.Compare(r, s) >= 0)
            {
                r.Sub(s);
                digit = digit + 1;
            }
            Push(digit);
        }
        // the rest decides: above half up, half to even, below down
        t.Copy(r);
        t.ShiftLeft(1);
        int c = Big.Compare(t, s);
        bool up = c > 0;
        if (c == 0)
        {
            int last = 0;
            if (Count > 0)
                last = D[Count - 1];
            up = (last & 1) != 0;
        }
        if (up)
        {
            if (Count == 0)
            {
                Push(1);
                Scale = Scale + 1;
            }
            else
                Increment();
        }
        if (afterPoint && Count == 0)
            Scale = 0;
    }
}

/// <summary>A non-negative big integer for Dragon4: base 2^32 words, least
/// significant first. Only what the digit loop needs.</summary>
internal sealed class Big
{
    private uint[] w = new uint[48];
    private int n;

    public void Set(ulong v)
    {
        n = 0;
        if (v != 0)
        {
            w[0] = (uint)v;
            n = 1;
            uint hi = (uint)(v >> 32);
            if (hi != 0)
            {
                w[1] = hi;
                n = 2;
            }
        }
    }

    public void Copy(Big o)
    {
        Grow(o.n);
        for (int i = 0; i < o.n; i++)
            w[i] = o.w[i];
        n = o.n;
    }

    private void Grow(int words)
    {
        if (words <= w.Length)
            return;
        uint[] nw = new uint[words + 16];
        for (int i = 0; i < n; i++)
            nw[i] = w[i];
        w = nw;
    }

    public static int BitLength(ulong v)
    {
        int b = 0;
        while (v != 0)
        {
            b = b + 1;
            v = v >> 1;
        }
        return b;
    }

    /// <summary>The number of bits it needs (0 for 0).</summary>
    public int Bits()
    {
        if (n == 0)
            return 0;
        return (n - 1) * 32 + BitLength(w[n - 1]);
    }

    public void ShiftLeft(int bits)
    {
        if (n == 0 || bits <= 0)
            return;
        int words = bits >> 5;
        int rest = bits & 31;
        Grow(n + words + 1);
        // the word above the result: an earlier, longer value may have left
        // one there (Set / Sub only lower n) - with rest == 0 it was counted
        // in n below and became the top word (CorlibMath.RoundBig, k = 512)
        w[n + words] = 0;
        if (rest == 0)
        {
            for (int i = n - 1; i >= 0; i--)
                w[i + words] = w[i];
        }
        else
        {
            for (int i = n - 1; i >= 0; i--)
            {
                w[i + words + 1] = w[i + words + 1] | (w[i] >> (32 - rest));
                w[i + words] = w[i] << rest;
            }
        }
        for (int i = 0; i < words; i++)
            w[i] = 0;
        n = n + words + 1;
        while (n > 0 && w[n - 1] == 0)
            n = n - 1;
    }

    public void MulSmall(uint m)
    {
        ulong carry = 0;
        for (int i = 0; i < n; i++)
        {
            ulong p = (ulong)w[i] * m + carry;
            w[i] = (uint)p;
            carry = p >> 32;
        }
        if (carry != 0)
        {
            Grow(n + 1);
            w[n] = (uint)carry;
            n = n + 1;
        }
    }

    public void MulPow10(int e)
    {
        while (e >= 9)
        {
            MulSmall(1000000000);
            e = e - 9;
        }
        uint m = 1;
        while (e > 0)
        {
            m = m * 10;
            e = e - 1;
        }
        if (m != 1)
            MulSmall(m);
    }

    public void Add(Big o)
    {
        int len = n;
        if (o.n > len)
            len = o.n;
        Grow(len + 1);
        for (int i = n; i < len; i++)
            w[i] = 0;
        ulong carry = 0;
        for (int i = 0; i < len; i++)
        {
            ulong sum = (ulong)w[i] + carry;
            if (i < o.n)
                sum = sum + o.w[i];
            w[i] = (uint)sum;
            carry = sum >> 32;
        }
        n = len;
        if (carry != 0)
        {
            w[n] = (uint)carry;
            n = n + 1;
        }
    }

    /// <summary>this -= o (this >= o).</summary>
    public void Sub(Big o)
    {
        long borrow = 0;
        for (int i = 0; i < n; i++)
        {
            long diff = (long)w[i] - borrow;
            if (i < o.n)
                diff = diff - o.w[i];
            borrow = 0;
            if (diff < 0)
            {
                diff = diff + 0x100000000L;
                borrow = 1;
            }
            w[i] = (uint)diff;
        }
        while (n > 0 && w[n - 1] == 0)
            n = n - 1;
    }

    public static int Compare(Big a, Big b)
    {
        if (a.n != b.n)
        {
            if (a.n < b.n)
                return -1;
            return 1;
        }
        for (int i = a.n - 1; i >= 0; i--)
        {
            if (a.w[i] != b.w[i])
            {
                if (a.w[i] < b.w[i])
                    return -1;
                return 1;
            }
        }
        return 0;
    }
}

/// <summary>Characters of a number's text, then a string (CorlibString.Make).</summary>
internal sealed unsafe class NumBuf
{
    private char[] buf = new char[64];
    private int len;

    public void Put(int c)
    {
        if (len + 1 >= buf.Length)
        {
            char[] n = new char[buf.Length * 2];
            for (int i = 0; i < len; i++)
                n[i] = buf[i];
            buf = n;
        }
        buf[len] = (char)c;
        len = len + 1;
    }

    public string ToText()
    {
        fixed (char* p = buf)
        {
            return CorlibString.Make(p, len);
        }
    }
}
