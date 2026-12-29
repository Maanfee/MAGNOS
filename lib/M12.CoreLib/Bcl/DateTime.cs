// System.DateTime (C# roadmap 4.1). Magnos has no time zones: local time is UTC,
// as on a .NET machine whose zone is UTC. The invariant culture's names only.

namespace M12.CoreLib.Bcl;

public enum DateTimeKind
{
    Unspecified = 0,
    Utc = 1,
    Local = 2
}

public enum DayOfWeek
{
    Sunday = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 3,
    Thursday = 4,
    Friday = 5,
    Saturday = 6
}

public readonly struct DateTime : IComparable, IComparable<DateTime>, IEquatable<DateTime>, IFormattable
{
    private const long MaxTicks = 3155378975999999999;
    private const long Mask = 0x3FFFFFFFFFFFFFFF;

    public static readonly DateTime MinValue = new DateTime(0);
    public static readonly DateTime MaxValue = new DateTime(MaxTicks);
    public static readonly DateTime UnixEpoch = new DateTime(621355968000000000, DateTimeKind.Utc);

    private readonly ulong data;            // the kind in the two upper bits

    public DateTime(long ticks) : this(ticks, DateTimeKind.Unspecified) { }

    public DateTime(long ticks, DateTimeKind kind)
    {
        if (ticks < 0 || ticks > MaxTicks)
            throw new ArgumentOutOfRangeException("ticks", "Ticks must be between DateTime.MinValue.Ticks and DateTime.MaxValue.Ticks.");
        if ((uint)kind > 2)
            throw new ArgumentException("Invalid DateTimeKind value.", "kind");
        data = (ulong)ticks | (ulong)kind << 62;
    }

    public DateTime(int year, int month, int day) : this(DateTicks(year, month, day)) { }
    public DateTime(int year, int month, int day, int hour, int minute, int second) : this(DateTicks(year, month, day) + TimeTicks(hour, minute, second, 0)) { }
    public DateTime(int year, int month, int day, int hour, int minute, int second, DateTimeKind kind) : this(DateTicks(year, month, day) + TimeTicks(hour, minute, second, 0), kind) { }
    public DateTime(int year, int month, int day, int hour, int minute, int second, int millisecond) : this(DateTicks(year, month, day) + TimeTicks(hour, minute, second, millisecond)) { }
    public DateTime(int year, int month, int day, int hour, int minute, int second, int millisecond, DateTimeKind kind) : this(DateTicks(year, month, day) + TimeTicks(hour, minute, second, millisecond), kind) { }

    private static ArgumentOutOfRangeException BadDate() { return new ArgumentOutOfRangeException(null, "Year, Month, and Day parameters describe an un-representable DateTime."); }

    internal static long DateTicks(int year, int month, int day)
    {
        if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1 || day > DaysInMonth(year, month))
            throw BadDate();
        return (WallTime.DaysFromCivil(year, month, day) + 719162) * TimeSpan.TicksPerDay;
    }

    internal static long TimeTicks(int hour, int minute, int second, int millisecond)
    {
        if ((uint)hour > 23 || (uint)minute > 59 || (uint)second > 59)
            throw new ArgumentOutOfRangeException(null, "Hour, Minute, and Second parameters describe an un-representable DateTime.");
        if ((uint)millisecond > 999)
            throw new ArgumentOutOfRangeException("millisecond", "Valid values are between 0 and 999, inclusive.");
        return (hour * 3600 + minute * 60 + second) * TimeSpan.TicksPerSecond + millisecond * TimeSpan.TicksPerMillisecond;
    }

    public static int DaysInMonth(int year, int month)
    {
        if (month < 1 || month > 12)
            throw new ArgumentOutOfRangeException("month", "Month must be between one and twelve.");
        if (year < 1 || year > 9999)
            throw new ArgumentOutOfRangeException("year", "Year must be between 1 and 9999.");
        return WallTime.DaysInMonth(year, month);
    }

    public static bool IsLeapYear(int year)
    {
        if (year < 1 || year > 9999)
            throw new ArgumentOutOfRangeException("year", "Year must be between 1 and 9999.");
        return WallTime.IsLeap(year) != 0;
    }

    public static DateTime UtcNow
    {
        get
        {
            long us = M12.CoreLib.Threading.ThreadRuntime.ControlLong(M12.Abi.ThreadABI.TC_CLOCK, 1);
            if (us < 0)
                throw new InvalidOperationException("The machine's clock could not be read.");
            return new DateTime(621355968000000000 + us * 10, DateTimeKind.Utc);
        }
    }

    public static DateTime Now { get { return new DateTime(UtcNow.Ticks, DateTimeKind.Local); } }
    public static DateTime Today { get { return Now.Date; } }
    public static DateTime SpecifyKind(DateTime value, DateTimeKind kind) { return new DateTime(value.Ticks, kind); }

    public long Ticks { get { return (long)data & Mask; } }
    public DateTimeKind Kind { get { return (DateTimeKind)(data >> 62); } }

    /// <summary>The civil date of a day number (Howard Hinnant's civil_from_days).</summary>
    internal static void Civil(long ticks, out int year, out int month, out int day)
    {
        int z = (int)(ticks / TimeSpan.TicksPerDay) + 306;       // days since 0000-03-01
        int era = z / 146097;
        int doe = z - era * 146097;
        int yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        int doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        int mp = (5 * doy + 2) / 153;
        day = doy - (153 * mp + 2) / 5 + 1;
        month = mp < 10 ? mp + 3 : mp - 9;
        year = yoe + era * 400 + (month <= 2 ? 1 : 0);
    }

    public int Year { get { Civil(Ticks, out int y, out _, out _); return y; } }
    public int Month { get { Civil(Ticks, out _, out int m, out _); return m; } }
    public int Day { get { Civil(Ticks, out _, out _, out int d); return d; } }
    public int DayOfYear { get { return (int)((Ticks - DateTicks(Year, 1, 1)) / TimeSpan.TicksPerDay) + 1; } }
    public DayOfWeek DayOfWeek { get { return (DayOfWeek)((Ticks / TimeSpan.TicksPerDay + 1) % 7); } }
    public int Hour { get { return (int)(Ticks / TimeSpan.TicksPerHour % 24); } }
    public int Minute { get { return (int)(Ticks / TimeSpan.TicksPerMinute % 60); } }
    public int Second { get { return (int)(Ticks / TimeSpan.TicksPerSecond % 60); } }
    public int Millisecond { get { return (int)(Ticks / TimeSpan.TicksPerMillisecond % 1000); } }
    public int Microsecond { get { return (int)(Ticks / 10 % 1000); } }
    public int Nanosecond { get { return (int)(Ticks % 10 * 100); } }
    public TimeSpan TimeOfDay { get { return new TimeSpan(Ticks % TimeSpan.TicksPerDay); } }
    public DateTime Date { get { return new DateTime(Ticks - Ticks % TimeSpan.TicksPerDay, Kind); } }

    private DateTime Plus(long ticks)
    {
        long t = Ticks;
        if (ticks > MaxTicks - t || ticks < -t)
            throw new ArgumentOutOfRangeException("value", "The added or subtracted value results in an un-representable DateTime.");
        return new DateTime(t + ticks, Kind);
    }

    private DateTime Plus(double value, long scale)
    {
        double t = value * scale;
        if (!(t < 1e19 && t > -1e19))
            throw new ArgumentOutOfRangeException("value", "Value to add was out of range.");
        if (t >= 9.2e18 || t <= -9.2e18)
            throw new ArgumentOutOfRangeException("value", "The added or subtracted value results in an un-representable DateTime.");
        return Plus((long)t);
    }

    public DateTime Add(TimeSpan value) { return Plus(value.Ticks); }
    public DateTime AddTicks(long value) { return Plus(value); }
    public DateTime AddMicroseconds(double value) { return Plus(value, 10); }
    public DateTime AddMilliseconds(double value) { return Plus(value, TimeSpan.TicksPerMillisecond); }
    public DateTime AddSeconds(double value) { return Plus(value, TimeSpan.TicksPerSecond); }
    public DateTime AddMinutes(double value) { return Plus(value, TimeSpan.TicksPerMinute); }
    public DateTime AddHours(double value) { return Plus(value, TimeSpan.TicksPerHour); }
    public DateTime AddDays(double value) { return Plus(value, TimeSpan.TicksPerDay); }

    public DateTime AddMonths(int months)
    {
        if (months < -120000 || months > 120000)
            throw new ArgumentOutOfRangeException("months", "Months value must be between +/-120000.");
        Civil(Ticks, out int y, out int m, out int d);
        int q = y * 12 + (m - 1) + months;
        y = q / 12;
        m = q % 12 + 1;
        if (q < 12 || y > 9999)
            throw new ArgumentOutOfRangeException("months", "The added or subtracted value results in an un-representable DateTime.");
        int last = DaysInMonth(y, m);
        return new DateTime(DateTicks(y, m, d > last ? last : d) + Ticks % TimeSpan.TicksPerDay, Kind);
    }

    public DateTime AddYears(int value)
    {
        if (value < -10000 || value > 10000)
            throw new ArgumentOutOfRangeException("years", "Years value must be between +/-10000.");
        return AddMonths(value * 12);
    }

    public TimeSpan Subtract(DateTime value) { return new TimeSpan(Ticks - value.Ticks); }
    public DateTime Subtract(TimeSpan value) { return this - value; }

    public DateTime ToUniversalTime() { return Kind == DateTimeKind.Utc ? this : new DateTime(Ticks, DateTimeKind.Utc); }
    public DateTime ToLocalTime() { return Kind == DateTimeKind.Local ? this : new DateTime(Ticks, DateTimeKind.Local); }

    public static DateTime operator +(DateTime d, TimeSpan t) { return d.Plus(t.Ticks); }

    public static DateTime operator -(DateTime d, TimeSpan t)
    {
        if (t.Ticks > d.Ticks || t.Ticks < d.Ticks - MaxTicks)
            throw new ArgumentOutOfRangeException("value", "The added or subtracted value results in an un-representable DateTime.");
        return new DateTime(d.Ticks - t.Ticks, d.Kind);
    }

    public static TimeSpan operator -(DateTime d1, DateTime d2) { return new TimeSpan(d1.Ticks - d2.Ticks); }
    public static bool operator ==(DateTime d1, DateTime d2) { return d1.Ticks == d2.Ticks; }
    public static bool operator !=(DateTime d1, DateTime d2) { return d1.Ticks != d2.Ticks; }
    public static bool operator <(DateTime t1, DateTime t2) { return t1.Ticks < t2.Ticks; }
    public static bool operator <=(DateTime t1, DateTime t2) { return t1.Ticks <= t2.Ticks; }
    public static bool operator >(DateTime t1, DateTime t2) { return t1.Ticks > t2.Ticks; }
    public static bool operator >=(DateTime t1, DateTime t2) { return t1.Ticks >= t2.Ticks; }

    public static int Compare(DateTime t1, DateTime t2) { return t1.Ticks < t2.Ticks ? -1 : t1.Ticks > t2.Ticks ? 1 : 0; }
    public int CompareTo(DateTime value) { return Compare(this, value); }

    public int CompareTo(object? value)
    {
        if (value == null)
            return 1;
        return value is DateTime d ? Compare(this, d) : throw new ArgumentException("Object must be of type DateTime.");
    }

    public static bool Equals(DateTime t1, DateTime t2) { return t1.Ticks == t2.Ticks; }
    public bool Equals(DateTime value) { return value.Ticks == Ticks; }
    public override bool Equals(object? value) { return value is DateTime d && d.Ticks == Ticks; }
    public override int GetHashCode() { long t = Ticks; return (int)t ^ (int)(t >> 32); }

    public override string ToString() { return DateTimeText.Format(this, null); }
    public string ToString(string? format) { return DateTimeText.Format(this, format); }
    public string ToString(IFormatProvider? provider) { return DateTimeText.Format(this, null); }
    public string ToString(string? format, IFormatProvider? provider) { return DateTimeText.Format(this, format); }
    public string ToShortDateString() { return ToString("d"); }
    public string ToLongDateString() { return ToString("D"); }
    public string ToShortTimeString() { return ToString("t"); }
    public string ToLongTimeString() { return ToString("T"); }

    private static FormatException Bad(string s) { return new FormatException("String '" + s + "' was not recognized as a valid DateTime."); }

    public static DateTime Parse(string s) { return Parse(s, null); }

    public static DateTime Parse(string s, IFormatProvider? provider)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        return DateTimeText.Read(s, out DateTime d) ? d : throw Bad(s);
    }

    public static DateTime Parse(string s, IFormatProvider? provider, System.Globalization.DateTimeStyles styles)
    {
        return Styled(Parse(s, provider), s, styles);
    }

    // what the styles say of the kind (local time is UTC here: the ticks stay)
    private static DateTime Styled(DateTime d, string s, System.Globalization.DateTimeStyles styles)
    {
        int st = (int)styles;
        bool utc = (st & (int)System.Globalization.DateTimeStyles.AdjustToUniversal) != 0;
        if (d.Kind == DateTimeKind.Unspecified)
        {
            if ((st & (int)(System.Globalization.DateTimeStyles.AssumeLocal | System.Globalization.DateTimeStyles.AssumeUniversal)) == 0)
                return d;
        }
        else if ((st & (int)System.Globalization.DateTimeStyles.RoundtripKind) != 0 && s.TrimEnd().EndsWith("Z"))
            utc = true;
        return new DateTime(d.Ticks, utc ? DateTimeKind.Utc : DateTimeKind.Local);
    }

    public static bool TryParse(string? s, out DateTime result) { return DateTimeText.Read(s, out result); }
    public static bool TryParse(string? s, IFormatProvider? provider, out DateTime result) { return DateTimeText.Read(s, out result); }

    public static bool TryParse(string? s, IFormatProvider? provider, System.Globalization.DateTimeStyles styles, out DateTime result)
    {
        if (!DateTimeText.Read(s, out result))
            return false;
        result = Styled(result, s!, styles);
        return true;
    }

    public static DateTime ParseExact(string s, string format, IFormatProvider? provider, System.Globalization.DateTimeStyles style)
    {
        return Styled(ParseExact(s, format, provider), s, style);
    }

    public static DateTime ParseExact(string s, string format, IFormatProvider? provider)
    {
        if (s == null)
            throw new ArgumentNullException("s");
        if (format == null)
            throw new ArgumentNullException("format");
        return DateTimeText.ReadExact(s, format, out DateTime d) ? d : throw new FormatException("String '" + s + "' was not recognized as a valid DateTime.");
    }

    public static bool TryParseExact(string? s, string? format, IFormatProvider? provider, System.Globalization.DateTimeStyles style, out DateTime result)
    {
        result = default;
        if (s == null || format == null || !DateTimeText.ReadExact(s, format, out result))
            return false;
        result = Styled(result, s, style);
        return true;
    }
}

/// <summary>A date as text and back, the invariant culture's forms.</summary>
internal static class DateTimeText
{
    private static readonly string[] months = { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };
    private static readonly string[] days = { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" };

    private static FormatException Bad() { return new FormatException("Input string was not in a correct format."); }

    /// <summary>'text' or "text" at format[i]: its length, the text to b.</summary>
    internal static int Quoted(string format, int i, System.Text.StringBuilder b)
    {
        char q = format[i];
        int from = i++;
        while (i < format.Length)
        {
            char c = format[i++];
            if (c == q)
                return i - from;
            if (c == '\\')
            {
                if (i >= format.Length)
                    throw Bad();
                c = format[i++];
            }
            b.Append(c);
        }
        throw new FormatException("Cannot find a matching quote character for the character '" + q + "'.");
    }

    private static string Long(char f)
    {
        switch (f)
        {
            case 'd': return "MM/dd/yyyy";
            case 'D': return "dddd, dd MMMM yyyy";
            case 'f': return "dddd, dd MMMM yyyy HH:mm";
            case 'F': case 'U': return "dddd, dd MMMM yyyy HH:mm:ss";
            case 'g': return "MM/dd/yyyy HH:mm";
            case 'G': return "MM/dd/yyyy HH:mm:ss";
            case 'm': case 'M': return "MMMM dd";
            case 'o': case 'O': return "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffffK";
            case 'r': case 'R': return "ddd, dd MMM yyyy HH':'mm':'ss 'GMT'";
            case 's': return "yyyy'-'MM'-'dd'T'HH':'mm':'ss";
            case 't': return "HH:mm";
            case 'T': return "HH:mm:ss";
            case 'u': return "yyyy'-'MM'-'dd HH':'mm':'ss'Z'";
            case 'y': case 'Y': return "yyyy MMMM";
        }
        throw Bad();
    }

    internal static string Format(DateTime d, string? format)
    {
        if (string.IsNullOrEmpty(format))
            format = "G";
        if (format.Length == 1)
            format = Long(format[0]);
        System.Text.StringBuilder b = new System.Text.StringBuilder();
        int day = d.Day, month = d.Month, year = d.Year, hour = d.Hour;
        int i = 0;
        while (i < format.Length)
        {
            char c = format[i];
            int n = 1;
            while (i + n < format.Length && format[i + n] == c)
                n++;
            switch (c)
            {
                case 'd':
                    if (n <= 2)
                        Digits(b, day, n);
                    else
                        b.Append(n == 3 ? days[(int)d.DayOfWeek].Substring(0, 3) : days[(int)d.DayOfWeek]);
                    break;
                case 'M':
                    if (n <= 2)
                        Digits(b, month, n);
                    else
                        b.Append(n == 3 ? months[month - 1].Substring(0, 3) : months[month - 1]);
                    break;
                case 'y':
                    if (n <= 2)
                        Digits(b, year % 100, n);
                    else
                        b.Append(year.ToString("D" + n));
                    break;
                case 'h':
                    Digits(b, hour % 12 == 0 ? 12 : hour % 12, n);
                    break;
                case 'H':
                    Digits(b, hour, n);
                    break;
                case 'm':
                    Digits(b, d.Minute, n);
                    break;
                case 's':
                    Digits(b, d.Second, n);
                    break;
                case 'f': case 'F':
                    if (n > 7)
                        throw Bad();
                    string f = ((int)(d.Ticks % 10000000)).ToString("D7").Substring(0, n);
                    if (c == 'F')
                    {
                        f = f.TrimEnd('0');
                        if (f.Length == 0 && b.Length > 0 && b[b.Length - 1] == '.')
                            b.Remove(b.Length - 1, 1);
                    }
                    b.Append(f);
                    break;
                case 't':
                    b.Append(n == 1 ? (hour < 12 ? "A" : "P") : hour < 12 ? "AM" : "PM");
                    break;
                case 'g':
                    b.Append("A.D.");
                    break;
                case 'K':
                    n = 1;
                    b.Append(d.Kind == DateTimeKind.Utc ? "Z" : d.Kind == DateTimeKind.Local ? "+00:00" : "");
                    break;
                case 'z':
                    b.Append(n == 1 ? "+0" : n == 2 ? "+00" : "+00:00");
                    break;
                case '\'': case '"':
                    n = Quoted(format, i, b);
                    break;
                case '%':
                    if (i + 1 >= format.Length || format[i + 1] == '%')
                        throw Bad();
                    n = 1;
                    break;
                case '\\':
                    if (i + 1 >= format.Length)
                        throw Bad();
                    b.Append(format[i + 1]);
                    n = 2;
                    break;
                default:
                    b.Append(c);
                    n = 1;
                    break;
            }
            i += n;
        }
        return b.ToString();
    }

    private static void Digits(System.Text.StringBuilder b, int v, int n)
    {
        if (n == 1)
            b.Append(v);
        else
            TimeSpan.Two(b, v);
    }

    // the forms Parse knows: the standard ones, and ISO 8601's
    private static readonly string[] forms =
    {
        "MM/dd/yyyy HH:mm:ss", "MM/dd/yyyy HH:mm", "MM/dd/yyyy", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mmK",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ssK", "yyyy-MM-dd HH:mm", "yyyy-MM-dd", "yyyy/MM/dd HH:mm:ss", "yyyy/MM/dd HH:mm", "yyyy/MM/dd",
        "ddd, dd MMM yyyy HH':'mm':'ss 'GMT'", "dddd, dd MMMM yyyy HH:mm:ss", "dddd, dd MMMM yyyy HH:mm", "dddd, dd MMMM yyyy", "dd MMMM yyyy HH:mm:ss", "dd MMMM yyyy",
        "dd MMM yyyy", "MMMM dd, yyyy", "MMM dd, yyyy", "MM/dd/yyyy hh:mm:ss tt", "MM/dd/yyyy hh:mm tt", "yyyy MMMM"
    };

    internal static bool Read(string? s, out DateTime d)
    {
        d = default;
        if (s == null)
            return false;
        s = s.Trim();
        for (int i = 0; i < forms.Length; i++)
            if (Scan(s, forms[i], out d, true))
                return true;
        return false;
    }

    internal static bool ReadExact(string s, string format, out DateTime d)
    {
        if (format.Length == 1)
            format = Long(format[0]);
        return Scan(s, format, out d, false);
    }

    private static bool Number(string s, ref int i, int least, int most, out int v)
    {
        int from = i;
        v = 0;
        while (i < s.Length && i - from < most && s[i] >= '0' && s[i] <= '9')
            v = v * 10 + (s[i++] - '0');
        return i - from >= least;
    }

    private static bool Name(string s, ref int i, string[] names, bool whole, out int at)
    {
        for (at = 0; at < names.Length; at++)
        {
            string n = whole ? names[at] : names[at].Substring(0, 3);
            if (string.Compare(s, i, n, 0, n.Length, System.StringComparison.OrdinalIgnoreCase) == 0)
            {
                i += n.Length;
                return true;
            }
        }
        return false;
    }

    // loose (Parse): one digit is enough for a day, a month and an hour
    private static bool Scan(string s, string format, out DateTime d, bool loose)
    {
        d = default;
        int year = -1, month = 1, day = 1, hour = 0, minute = 0, second = 0, fraction = 0, half = -1, week = -1;
        long offset = 0;
        DateTimeKind kind = DateTimeKind.Unspecified;
        int i = 0;
        int k = 0;
        while (k < format.Length)
        {
            char c = format[k];
            int n = 1;
            while (k + n < format.Length && format[k + n] == c)
                n++;
            int least = n >= 2 && !loose ? 2 : 1;
            switch (c)
            {
                case 'y':
                    if (n <= 2)
                    {
                        if (!Number(s, ref i, n, 2, out year))
                            return false;
                        year += year < 50 ? 2000 : 1900;
                    }
                    else if (!Number(s, ref i, 4, 4, out year))
                        return false;
                    break;
                case 'M':
                    if (n <= 2)
                    {
                        if (!Number(s, ref i, least, 2, out month))
                            return false;
                    }
                    else
                    {
                        if (!Name(s, ref i, months, n > 3, out month))
                            return false;
                        month++;
                    }
                    break;
                case 'd':
                    if (n <= 2)
                    {
                        if (!Number(s, ref i, least, 2, out day))
                            return false;
                    }
                    else if (!Name(s, ref i, days, n > 3, out week))
                        return false;
                    break;
                case 'H':
                    if (!Number(s, ref i, least, 2, out hour))
                        return false;
                    break;
                case 'h':
                    if (!Number(s, ref i, least, 2, out hour) || hour < 1 || hour > 12)
                        return false;
                    hour %= 12;
                    if (half < 0)
                        half = 0;
                    break;
                case 'm':
                    if (!Number(s, ref i, least, 2, out minute))
                        return false;
                    break;
                case 's':
                    if (!Number(s, ref i, least, 2, out second))
                        return false;
                    break;
                case 'f': case 'F':
                    int from = i;
                    if (!Number(s, ref i, c == 'f' ? n : 0, n, out fraction))
                        return false;
                    for (int j = i - from; j < 7; j++)
                        fraction *= 10;
                    break;
                case 't':
                    if (i >= s.Length || !(s[i] == 'A' || s[i] == 'a' || s[i] == 'P' || s[i] == 'p'))
                        return false;
                    half = s[i] == 'P' || s[i] == 'p' ? 1 : 0;
                    i++;
                    if (n >= 2 && (i >= s.Length || (s[i++] | 0x20) != 'm'))
                        return false;
                    break;
                case 'K': case 'z':
                    if (c == 'K')
                        n = 1;
                    if (i < s.Length && s[i] == 'Z' && c == 'K')
                    {
                        i++;
                        kind = DateTimeKind.Utc;
                    }
                    else if (i < s.Length && (s[i] == '+' || s[i] == '-'))
                    {
                        bool minus = s[i++] == '-';
                        if (!Number(s, ref i, c == 'z' && n == 1 ? 1 : 2, 2, out int oh))
                            return false;
                        int om = 0;
                        if (c == 'K' || n >= 3)
                            if (i >= s.Length || s[i++] != ':' || !Number(s, ref i, 2, 2, out om))
                                return false;
                        offset = (oh * 60 + om) * TimeSpan.TicksPerMinute;
                        if (minus)
                            offset = -offset;
                        kind = DateTimeKind.Local;
                    }
                    else if (c == 'z')
                        return false;
                    break;
                case '\'': case '"':
                    System.Text.StringBuilder q = new System.Text.StringBuilder();
                    n = Quoted(format, k, q);
                    if (string.CompareOrdinal(s, i, q.ToString(), 0, q.Length) != 0)
                        return false;
                    i += q.Length;
                    break;
                case '%':
                    n = 1;
                    break;
                default:
                    if (c == '\\' && k + 1 < format.Length)
                    {
                        c = format[k + 1];
                        n = 2;
                    }
                    else
                        n = 1;
                    // a fraction that is not there takes its point with it
                    if (c == '.' && k + 1 < format.Length && format[k + 1] == 'F' && (i >= s.Length || s[i] != '.'))
                        break;
                    if (i >= s.Length || s[i] != c)
                        return false;
                    i++;
                    break;
            }
            k += n;
        }
        if (i != s.Length)
            return false;
        if (half == 1)
            hour += 12;
        if (year < 0)
            year = DateTime.UtcNow.Year;
        if (year < 1 || month < 1 || month > 12 || day < 1 || day > WallTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            return false;
        long t = DateTime.DateTicks(year, month, day) + DateTime.TimeTicks(hour, minute, second, 0) + fraction;
        // a time with a zone is local time: here UTC, and marked so
        t -= offset;
        if (t < 0 || t > 3155378975999999999)
            return false;
        if (kind == DateTimeKind.Utc)
            kind = DateTimeKind.Local;
        d = new DateTime(t, kind);
        return week < 0 || (int)d.DayOfWeek == week;
    }
}
