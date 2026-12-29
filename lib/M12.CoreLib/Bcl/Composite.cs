// Composite formats: string.Format, StringBuilder.AppendFormat, Console.Write(format, ...).

namespace M12.CoreLib.Bcl;

internal static class Composite
{
    private static FormatException Bad(int at, string why)
    {
        return new FormatException("Input string was not in a correct format. Failure to parse near offset " + at.ToString() + ". " + why);
    }

    private const string Ends = "Format item ends prematurely.";

    internal static string Format(IFormatProvider? provider, string format, object?[] args)
    {
        if (format == null)
            throw new ArgumentNullException("format");
        if (args == null)
            throw new ArgumentNullException("args");
        CharBuffer b = new CharBuffer(format.Length + args.Length * 8);
        Format(b, provider, format, args);
        return b.ToString();
    }

    internal static void Format(CharBuffer b, IFormatProvider? provider, string format, object?[] args)
    {
        ICustomFormatter? custom = provider == null ? null : (ICustomFormatter?)provider.GetFormat(typeof(ICustomFormatter));
        int n = format.Length;
        int i = 0;
        while (i < n)
        {
            char c = format[i];
            i++;
            if (c != '{' && c != '}')
            {
                b.Append(c);
                continue;
            }
            if (i < n && format[i] == c)
            {
                b.Append(c);
                i++;
                continue;
            }
            if (i >= n)
                throw Bad(i, Ends);
            if (c == '}')
                throw Bad(i, "Unexpected closing brace without a corresponding opening brace.");
            // the argument's number, then `, alignment` and `:format`
            if ((uint)(format[i] - '0') > 9)
                throw Bad(i, "Expected an ASCII digit.");
            int index = 0;
            while (i < n && (uint)(format[i] - '0') <= 9)
            {
                if (index < 1000000)
                    index = index * 10 + (format[i] - '0');
                i++;
            }
            while (i < n && format[i] == ' ')
                i++;
            int width = 0;
            bool left = false;
            if (i < n && format[i] == ',')
            {
                i++;
                while (i < n && format[i] == ' ')
                    i++;
                if (i < n && format[i] == '-')
                {
                    left = true;
                    i++;
                }
                if (i >= n)
                    throw Bad(i, Ends);
                if ((uint)(format[i] - '0') > 9)
                    throw Bad(i, "Expected an ASCII digit.");
                while (i < n && (uint)(format[i] - '0') <= 9)
                {
                    if (width < 1000000)
                        width = width * 10 + (format[i] - '0');
                    i++;
                }
                while (i < n && format[i] == ' ')
                    i++;
            }
            string? item = null;
            if (i < n && format[i] == ':')
            {
                i++;
                int from = i;
                while (i < n && format[i] != '}')
                {
                    if (format[i] == '{')
                        throw Bad(i, "Unexpected opening brace inside of a format item.");
                    i++;
                }
                item = CorlibString.Substring(format, from, i - from);
            }
            if (i >= n)
                throw Bad(i, Ends);
            if (format[i] != '}')
                throw Bad(i, "Expected a closing brace.");
            i++;
            if (index >= args.Length)
                throw new FormatException("Index (zero based) must be greater than or equal to zero and less than the size of the argument list.");
            object? arg = args[index];
            string? s = custom != null ? custom.Format(item, arg, provider) : null;
            if (s == null)
                s = arg is IFormattable f ? f.ToString(item, provider) : arg?.ToString();
            int pad = width - (s == null ? 0 : s.Length);
            if (!left)
                b.Append(' ', pad);
            b.Append(s);
            if (left)
                b.Append(' ', pad);
        }
    }
}
