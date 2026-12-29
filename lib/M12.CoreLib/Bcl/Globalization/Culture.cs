// System.Globalization as far as Magnos has it: the invariant culture. There is
// no culture data - as .NET in its invariant globalization mode -, so
// CurrentCulture is the invariant one and no other can be made.

using System.Globalization;

namespace M12.CoreLib.Bcl.Globalization;

public enum UnicodeCategory
{
    UppercaseLetter = 0,
    LowercaseLetter = 1,
    TitlecaseLetter = 2,
    ModifierLetter = 3,
    OtherLetter = 4,
    NonSpacingMark = 5,
    SpacingCombiningMark = 6,
    EnclosingMark = 7,
    DecimalDigitNumber = 8,
    LetterNumber = 9,
    OtherNumber = 10,
    SpaceSeparator = 11,
    LineSeparator = 12,
    ParagraphSeparator = 13,
    Control = 14,
    Format = 15,
    Surrogate = 16,
    PrivateUse = 17,
    ConnectorPunctuation = 18,
    DashPunctuation = 19,
    OpenPunctuation = 20,
    ClosePunctuation = 21,
    InitialQuotePunctuation = 22,
    FinalQuotePunctuation = 23,
    OtherPunctuation = 24,
    MathSymbol = 25,
    CurrencySymbol = 26,
    ModifierSymbol = 27,
    OtherSymbol = 28,
    OtherNotAssigned = 29,
}

[Flags]
public enum CompareOptions
{
    None = 0,
    IgnoreCase = 1,
    IgnoreNonSpace = 2,
    IgnoreSymbols = 4,
    IgnoreKanaType = 8,
    IgnoreWidth = 16,
    NumericOrdering = 32,
    OrdinalIgnoreCase = 0x10000000,
    StringSort = 0x20000000,
    Ordinal = 0x40000000,
}

[Flags]
public enum NumberStyles
{
    None = 0,
    AllowLeadingWhite = 1,
    AllowTrailingWhite = 2,
    AllowLeadingSign = 4,
    AllowTrailingSign = 8,
    AllowParentheses = 0x10,
    AllowDecimalPoint = 0x20,
    AllowThousands = 0x40,
    AllowExponent = 0x80,
    AllowCurrencySymbol = 0x100,
    AllowHexSpecifier = 0x200,
    AllowBinarySpecifier = 0x400,
    Integer = 7,
    HexNumber = 0x203,
    BinaryNumber = 0x403,
    Number = 0x6F,
    Float = 0xA7,
    Currency = 0x17F,
    Any = 0x1FF,
}

/// <summary>The invariant culture's number symbols, the only ones there are.</summary>
public sealed class NumberFormatInfo : IFormatProvider
{
    private static readonly NumberFormatInfo invariant = new NumberFormatInfo();

    private NumberFormatInfo()
    {
    }

    public static NumberFormatInfo InvariantInfo { get { return invariant; } }
    public static NumberFormatInfo CurrentInfo { get { return invariant; } }
    public static NumberFormatInfo GetInstance(IFormatProvider? formatProvider) { return invariant; }

    public bool IsReadOnly { get { return true; } }
    public string NegativeSign { get { return "-"; } }
    public string PositiveSign { get { return "+"; } }
    public string NumberDecimalSeparator { get { return "."; } }
    public string NumberGroupSeparator { get { return ","; } }
    public int NumberDecimalDigits { get { return 2; } }
    public string NaNSymbol { get { return "NaN"; } }
    public string PositiveInfinitySymbol { get { return "Infinity"; } }
    public string NegativeInfinitySymbol { get { return "-Infinity"; } }
    public string PercentSymbol { get { return "%"; } }
    public string CurrencySymbol { get { return "\u00A4"; } }

    public object? GetFormat(Type? formatType)
    {
        return formatType == typeof(System.Globalization.NumberFormatInfo) ? this : null;
    }
}

public class CultureInfo : IFormatProvider
{
    private static readonly CultureInfo invariant = new CultureInfo();

    private CultureInfo()
    {
    }

    public static CultureInfo InvariantCulture { get { return invariant; } }
    public static CultureInfo CurrentCulture { get { return invariant; } }
    public static CultureInfo CurrentUICulture { get { return invariant; } }
    public static CultureInfo InstalledUICulture { get { return invariant; } }

    public virtual string Name { get { return ""; } }
    public virtual string EnglishName { get { return "Invariant Language (Invariant Country)"; } }
    public virtual string DisplayName { get { return EnglishName; } }
    public virtual string TwoLetterISOLanguageName { get { return "iv"; } }
    public virtual int LCID { get { return 127; } }
    public bool IsReadOnly { get { return true; } }
    public virtual TextInfo TextInfo { get { return TextInfo.Invariant; } }
    public virtual NumberFormatInfo NumberFormat { get { return NumberFormatInfo.InvariantInfo; } }

    public virtual object? GetFormat(Type? formatType)
    {
        return formatType == typeof(System.Globalization.NumberFormatInfo) ? NumberFormat : null;
    }

    public override string ToString()
    {
        return Name;
    }
}
