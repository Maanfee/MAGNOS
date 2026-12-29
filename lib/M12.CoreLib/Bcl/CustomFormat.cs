// Custom numeric formats ("0.00", "#,##0;(#)", "0.0e+0") and currency: what
// NumberFormat.cs leaves to user programs. The steps are .NET's
// (Number.NumberToStringFormat), invariant culture: 15 significant digits of a
// double, 7 of a float, half away from zero from there on.

using M12.CoreLib.Bcl;

namespace M12.CoreLib;

public static unsafe partial class NumberFormat
{
    static partial void CustomText(long value, int source, string? format, ref string? text)
    {
        if (format == null || format.Length == 0)
            return;
        char c = format[0];
        if (c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z')
        {
            int i = 1;
            while (i < format.Length && format[i] >= '0' && format[i] <= '9')
                i++;
            if (i == format.Length && i <= 10)
            {
                if (c == 'C' || c == 'c')
                    text = Currency(value, source, format);
                return;
            }
        }
        text = new CustomNumber(value, source).Write(format);
    }

    internal static string Plain(long value, int source, string? format)
    {
        if (source == 0)
            return FormatInt64(value, format, 8);
        if (source == 1)
            return FormatUInt64((ulong)value, format);
        if (source == 2)
            return FormatDouble(*(double*)&value, format);
        int bits = (int)value;
        return FormatSingle(*(float*)&bits, format);
    }

    private static string Currency(long value, int source, string format)
    {
        string s = Plain(value, source, format.Length == 1 ? "N2" : "N" + Bcl.CorlibString.Substring(format, 1));
        if (s[0] == 'N' || s[0] == 'I' || s.Length > 1 && s[1] == 'I')
            return s;
        return s[0] == '-' ? "(\u00A4" + Bcl.CorlibString.Substring(s, 1) + ")" : "\u00A4" + s;
    }
}

internal sealed class CustomNumber
{
    private readonly char[] dig = new char[32];     // the digits without trailing zeros, then '\0'
    private int scale;                              // where the decimal point is
    private bool negative;
    private readonly bool floating;
    private readonly string? special;

    internal CustomNumber(long value, int source)
    {
        floating = source >= 2;
        string s = NumberFormat.Plain(value, source, source == 2 ? "E14" : source == 3 ? "E6" : null);
        if (s[0] == 'N' || s[0] == 'I' || s.Length > 1 && s[1] == 'I')
        {
            special = s;
            return;
        }
        int i = 0;
        if (s[0] == '-')
        {
            negative = true;
            i = 1;
        }
        int n = 0;
        int point = -1;
        for (; i < s.Length && s[i] != 'E'; i++)
        {
            if (s[i] == '.')
                point = n;
            else
                dig[n++] = s[i];
        }
        scale = point < 0 ? n : point;
        if (i < s.Length)
        {
            int e = 0;
            for (int k = i + 2; k < s.Length; k++)
                e = e * 10 + s[k] - '0';
            scale += s[i + 1] == '-' ? -e : e;
        }
        while (n > 0 && dig[n - 1] == '0')
            n--;
        dig[n] = '\0';
        if (n == 0)
            scale = 0;
    }

    private void Round(int pos)
    {
        int i = 0;
        while (i < pos && dig[i] != 0)
            i++;
        if (i == pos && dig[i] >= '5')
        {
            while (i > 0 && dig[i - 1] == '9')
                i--;
            if (i > 0)
                dig[i - 1]++;
            else
            {
                scale++;
                dig[0] = '1';
                i = 1;
            }
        }
        else
            while (i > 0 && dig[i - 1] == '0')
                i--;
        if (i == 0)
        {
            if (!floating)
                negative = false;
            scale = 0;
        }
        dig[i] = '\0';
    }

    private static int Section(string f, int section)
    {
        if (section == 0)
            return 0;
        int i = 0;
        while (i < f.Length)
        {
            char c = f[i++];
            if (c == '\'' || c == '"')
            {
                while (i < f.Length && f[i++] != c)
                {
                }
            }
            else if (c == '\\')
                i++;
            else if (c == ';' && --section == 0)
                return i < f.Length && f[i] != ';' ? i : 0;
        }
        return 0;
    }

    private static char At(string f, int i) { return i < f.Length ? f[i] : '\0'; }

    internal string Write(string f)
    {
        if (special != null)
            return special;
        int digits;
        int point;
        int first;
        int last;
        bool scientific;
        bool groups;
        int section = Section(f, dig[0] == 0 ? 2 : negative ? 1 : 0);
        int i;
        while (true)
        {
            digits = 0;
            point = -1;
            first = int.MaxValue;
            last = 0;
            scientific = false;
            groups = false;
            int comma = -1;
            int commas = 0;
            int shift = 0;
            i = section;
            while (i < f.Length && f[i] != ';')
            {
                char c = f[i++];
                switch (c)
                {
                    case '#':
                        digits++;
                        break;
                    case '0':
                        if (first == int.MaxValue)
                            first = digits;
                        digits++;
                        last = digits;
                        break;
                    case '.':
                        if (point < 0)
                            point = digits;
                        break;
                    case ',':
                        if (digits > 0 && point < 0)
                        {
                            if (comma >= 0)
                            {
                                if (comma == digits)
                                {
                                    commas++;
                                    break;
                                }
                                groups = true;
                            }
                            comma = digits;
                            commas = 1;
                        }
                        break;
                    case '%':
                        shift += 2;
                        break;
                    case '\u2030':
                        shift += 3;
                        break;
                    case '\'':
                    case '"':
                        while (i < f.Length && f[i++] != c)
                        {
                        }
                        break;
                    case '\\':
                        i++;
                        break;
                    case 'E':
                    case 'e':
                        if (At(f, i) == '0' || (At(f, i) == '+' || At(f, i) == '-') && At(f, i + 1) == '0')
                        {
                            do
                                i++;
                            while (At(f, i) == '0');
                            scientific = true;
                        }
                        break;
                }
            }
            if (point < 0)
                point = digits;
            if (comma >= 0)
            {
                if (comma == point)
                    shift -= commas * 3;
                else
                    groups = true;
            }
            if (dig[0] == 0)
            {
                if (!floating)
                    negative = false;
                scale = 0;
                break;
            }
            scale += shift;
            Round(scientific ? digits : scale + digits - point);
            if (dig[0] != 0)
                break;
            int zero = Section(f, 2);
            if (zero == section)
                break;
            section = zero;
        }

        first = first < point ? point - first : 0;
        last = last > point ? point - last : 0;
        int at;                 // the place of the next digit, 1 = the units
        int adjust;
        if (scientific)
        {
            at = point;
            adjust = 0;
        }
        else
        {
            at = scale > point ? scale : point;
            adjust = scale - point;
        }
        int whole = at + (adjust < 0 ? adjust : 0);
        if (first > whole)
            whole = first;
        CharBuffer b = new CharBuffer(f.Length + 16);
        if (negative && section == 0 && scale != 0)
            b.Append('-');
        bool pointDone = false;
        int d = 0;
        i = section;
        while (i < f.Length && f[i] != ';')
        {
            char c = f[i++];
            if (adjust > 0 && (c == '#' || c == '0' || c == '.'))
                while (adjust > 0)
                {
                    b.Append(dig[d] != 0 ? dig[d++] : '0');
                    if (groups && at > 1 && at <= whole && (at - 1) % 3 == 0)
                        b.Append(',');
                    at--;
                    adjust--;
                }
            switch (c)
            {
                case '#':
                case '0':
                    char x;
                    if (adjust < 0)
                    {
                        adjust++;
                        x = at <= first ? '0' : '\0';
                    }
                    else
                        x = dig[d] != 0 ? dig[d++] : at > last ? '0' : '\0';
                    if (x != 0)
                    {
                        b.Append(x);
                        if (groups && at > 1 && at <= whole && (at - 1) % 3 == 0)
                            b.Append(',');
                    }
                    at--;
                    break;
                case '.':
                    if (at == 0 && !pointDone && (last < 0 || point < digits && dig[d] != 0))
                    {
                        b.Append('.');
                        pointDone = true;
                    }
                    break;
                case ',':
                    break;
                case '\'':
                case '"':
                    while (i < f.Length && f[i] != c)
                        b.Append(f[i++]);
                    i++;
                    break;
                case '\\':
                    if (i < f.Length)
                        b.Append(f[i++]);
                    break;
                case 'E':
                case 'e':
                    if (!scientific)
                    {
                        b.Append(c);
                        if (At(f, i) == '+' || At(f, i) == '-')
                            b.Append(f[i++]);
                        while (At(f, i) == '0')
                            b.Append(f[i++]);
                        break;
                    }
                    bool plus = At(f, i) == '+';
                    int places = At(f, i) == '0' ? 1 : 0;
                    if (places == 0 && !((plus || At(f, i) == '-') && At(f, i + 1) == '0'))
                    {
                        b.Append(c);
                        break;
                    }
                    i++;
                    while (At(f, i) == '0')
                    {
                        places++;
                        i++;
                    }
                    int e = dig[0] == 0 ? 0 : scale - point;
                    b.Append(c);
                    if (e < 0)
                        b.Append('-');
                    else if (plus)
                        b.Append('+');
                    b.Append(NumberFormat.FormatInt64(e < 0 ? -e : e, "D" + (places > 10 ? 10 : places).ToString(), 8));
                    scientific = false;
                    break;
                default:
                    b.Append(c);
                    break;
            }
        }
        string s = b.ToString();
        return negative && section == 0 && scale == 0 && s.Length > 0 ? "-" + s : s;
    }
}
