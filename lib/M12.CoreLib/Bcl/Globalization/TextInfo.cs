namespace M12.CoreLib.Bcl.Globalization;

[Flags]
public enum DateTimeStyles
{
    None = 0,
    AllowLeadingWhite = 1,
    AllowTrailingWhite = 2,
    AllowInnerWhite = 4,
    AllowWhiteSpaces = 7,
    NoCurrentDateDefault = 8,
    AdjustToUniversal = 16,
    AssumeLocal = 32,
    AssumeUniversal = 64,
    RoundtripKind = 128
}

/// <summary>The invariant culture's case rules.</summary>
public sealed class TextInfo
{
    internal static readonly TextInfo Invariant = new TextInfo();
    private TextInfo() { }

    public string CultureName { get { return ""; } }
    public bool IsReadOnly { get { return true; } }
    public bool IsRightToLeft { get { return false; } }
    public string ListSeparator { get { return ","; } }
    public char ToLower(char c) { return char.ToLowerInvariant(c); }
    public char ToUpper(char c) { return char.ToUpperInvariant(c); }

    public string ToLower(string str)
    {
        if (str == null)
            throw new ArgumentNullException("str");
        return str.ToLowerInvariant();
    }

    public string ToUpper(string str)
    {
        if (str == null)
            throw new ArgumentNullException("str");
        return str.ToUpperInvariant();
    }

    /// <summary>Every word's first letter in upper case, but a word all in
    /// upper case stays.</summary>
    public string ToTitleCase(string str)
    {
        if (str == null)
            throw new ArgumentNullException("str");
        System.Text.StringBuilder b = new System.Text.StringBuilder(str.Length);
        int i = 0;
        while (i < str.Length)
        {
            if (!char.IsLetter(str[i]))
            {
                b.Append(str[i++]);
                continue;
            }
            int from = i;
            bool lower = false;
            while (i < str.Length && (char.IsLetter(str[i]) || str[i] == '\'' || char.IsDigit(str[i]) || char.GetUnicodeCategory(str[i]) == System.Globalization.UnicodeCategory.NonSpacingMark))
            {
                if (char.IsLower(str[i]))
                    lower = true;
                i++;
            }
            string w = str.Substring(from, i - from);
            b.Append(char.ToUpperInvariant(w[0])).Append(lower ? w.Substring(1).ToLowerInvariant() : w.Substring(1));
        }
        return b.ToString();
    }

    public override string ToString() { return "TextInfo - "; }
}
