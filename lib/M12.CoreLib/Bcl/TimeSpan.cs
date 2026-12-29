// System.TimeSpan (C# roadmap 4.1): 100 ns ticks.
#pragma warning disable CS1718   // x != x is the NaN test throughout this file (true only for NaN), not a mistake

namespace M12.CoreLib.Bcl;

public readonly partial struct TimeSpan : IComparable, IComparable<TimeSpan>, IEquatable<TimeSpan>, IFormattable
{
    public const long NanosecondsPerTick = 100;
    public const long TicksPerMicrosecond = 10;
    public const long TicksPerMillisecond = 10000;
    public const long TicksPerSecond = 10000000;
    public const long TicksPerMinute = 600000000;
    public const long TicksPerHour = 36000000000;
    public const long TicksPerDay = 864000000000;
    public const int HoursPerDay = 24;

    public static readonly TimeSpan Zero = new TimeSpan(0);
    public static readonly TimeSpan MaxValue = new TimeSpan(long.MaxValue);
    public static readonly TimeSpan MinValue = new TimeSpan(long.MinValue);

    private readonly long _ticks;

    private static OverflowException TooLong() { return new OverflowException("TimeSpan overflowed because the duration is too long."); }

    public TimeSpan(long ticks) { _ticks = ticks; }
    public TimeSpan(int hours, int minutes, int seconds) : this(0, hours, minutes, seconds, 0, 0) { }
    public TimeSpan(int days, int hours, int minutes, int seconds) : this(days, hours, minutes, seconds, 0, 0) { }
    public TimeSpan(int days, int hours, int minutes, int seconds, int milliseconds) : this(days, hours, minutes, seconds, milliseconds, 0) { }

    public TimeSpan(int days, int hours, int minutes, int seconds, int milliseconds, int microseconds)
    {
        // microseconds of all of it: at most 2^31 * 86400 * 10^6, below 2^68 -
        // so the days are checked first
        long s = (long)days * 86400 + (long)hours * 3600 + (long)minutes * 60 + seconds;
        long us = 0;
        if (s > 922337203685 || s < -922337203685)
            throw new ArgumentOutOfRangeException(null, "TimeSpan overflowed because the duration is too long.");
        us = s * 1000000 + (long)milliseconds * 1000 + microseconds;
        if (us > long.MaxValue / 10 || us < long.MinValue / 10)
            throw new ArgumentOutOfRangeException(null, "TimeSpan overflowed because the duration is too long.");
        _ticks = us * 10;
    }

    public long Ticks { get { return _ticks; } }
    public int Days { get { return (int)(_ticks / TicksPerDay); } }
    public int Hours { get { return (int)(_ticks / TicksPerHour % 24); } }
    public int Minutes { get { return (int)(_ticks / TicksPerMinute % 60); } }
    public int Seconds { get { return (int)(_ticks / TicksPerSecond % 60); } }
    public int Milliseconds { get { return (int)(_ticks / TicksPerMillisecond % 1000); } }
    public int Microseconds { get { return (int)(_ticks / TicksPerMicrosecond % 1000); } }
    public int Nanoseconds { get { return (int)(_ticks % 10 * 100); } }
    public double TotalDays { get { return _ticks / (double)TicksPerDay; } }
    public double TotalHours { get { return _ticks / (double)TicksPerHour; } }
    public double TotalMinutes { get { return _ticks / (double)TicksPerMinute; } }
    public double TotalSeconds { get { return _ticks / (double)TicksPerSecond; } }
    public double TotalMicroseconds { get { return _ticks / 10.0; } }
    public double TotalNanoseconds { get { return _ticks * 100.0; } }

    public double TotalMilliseconds
    {
        get
        {
            double d = _ticks / (double)TicksPerMillisecond;
            return d > 922337203685477.0 ? 922337203685477.0 : d < -922337203685477.0 ? -922337203685477.0 : d;
        }
    }

    private static TimeSpan Of(double value, double scale)
    {
        if (value != value)
            throw new ArgumentException("TimeSpan does not accept floating point Not-a-Number values.");
        double t = value * scale;
        if (t > long.MaxValue || t < long.MinValue || t != t)
            throw TooLong();
        return t == long.MaxValue ? MaxValue : new TimeSpan((long)t);
    }

    public static TimeSpan FromDays(double value) { return Of(value, TicksPerDay); }
    public static TimeSpan FromHours(double value) { return Of(value, TicksPerHour); }
    public static TimeSpan FromMinutes(double value) { return Of(value, TicksPerMinute); }
    public static TimeSpan FromSeconds(double value) { return Of(value, TicksPerSecond); }
    public static TimeSpan FromMilliseconds(double value) { return Of(value, TicksPerMillisecond); }
    public static TimeSpan FromMicroseconds(double value) { return Of(value, TicksPerMicrosecond); }
    public static TimeSpan FromTicks(long value) { return new TimeSpan(value); }

    // the whole-number forms (.NET 9)
    private static TimeSpan Whole(long value, long scale)
    {
        if (value > long.MaxValue / scale || value < long.MinValue / scale)
            throw new ArgumentOutOfRangeException(null, "TimeSpan overflowed because the duration is too long.");
        return new TimeSpan(value * scale);
    }

    public static TimeSpan FromDays(int days) { return Whole(days, TicksPerDay); }
    public static TimeSpan FromHours(int hours) { return Whole(hours, TicksPerHour); }
    public static TimeSpan FromMinutes(long minutes) { return Whole(minutes, TicksPerMinute); }
    public static TimeSpan FromSeconds(long seconds) { return Whole(seconds, TicksPerSecond); }
    public static TimeSpan FromMilliseconds(long milliseconds) { return Whole(milliseconds, TicksPerMillisecond); }

    public static TimeSpan FromMilliseconds(long milliseconds, long microseconds)
    {
        return Whole(milliseconds, TicksPerMillisecond) + Whole(microseconds, TicksPerMicrosecond);
    }

    public TimeSpan Add(TimeSpan ts)
    {
        long r = _ticks + ts._ticks;
        if (((_ticks ^ r) & (ts._ticks ^ r)) < 0)
            throw TooLong();
        return new TimeSpan(r);
    }

    public TimeSpan Subtract(TimeSpan ts)
    {
        long r = _ticks - ts._ticks;
        if (((_ticks ^ ts._ticks) & (_ticks ^ r)) < 0)
            throw TooLong();
        return new TimeSpan(r);
    }

    public TimeSpan Negate()
    {
        if (_ticks == long.MinValue)
            throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");
        return new TimeSpan(-_ticks);
    }

    public TimeSpan Duration()
    {
        if (_ticks == long.MinValue)
            throw new OverflowException("The duration cannot be returned for TimeSpan.MinValue because the absolute value of TimeSpan.MinValue exceeds the value of TimeSpan.MaxValue.");
        return _ticks < 0 ? new TimeSpan(-_ticks) : this;
    }

    public TimeSpan Multiply(double factor) { return this * factor; }
    public TimeSpan Divide(double divisor) { return this / divisor; }
    public double Divide(TimeSpan ts) { return this / ts; }

    public static TimeSpan operator -(TimeSpan t) { return t.Negate(); }
    public static TimeSpan operator +(TimeSpan t) { return t; }
    public static TimeSpan operator +(TimeSpan t1, TimeSpan t2) { return t1.Add(t2); }
    public static TimeSpan operator -(TimeSpan t1, TimeSpan t2) { return t1.Subtract(t2); }

    private static TimeSpan Rounded(double t)
    {
        t = Math.Round(t);
        if (t > long.MaxValue || t < long.MinValue)
            throw TooLong();
        return t == long.MaxValue ? MaxValue : new TimeSpan((long)t);
    }

    public static TimeSpan operator *(TimeSpan timeSpan, double factor)
    {
        if (factor != factor)
            throw new ArgumentException("TimeSpan does not accept floating point Not-a-Number values.", "factor");
        return Rounded(timeSpan._ticks * factor);
    }

    public static TimeSpan operator *(double factor, TimeSpan timeSpan) { return timeSpan * factor; }

    public static TimeSpan operator /(TimeSpan timeSpan, double divisor)
    {
        if (divisor != divisor)
            throw new ArgumentException("TimeSpan does not accept floating point Not-a-Number values.", "divisor");
        return Rounded(timeSpan._ticks / divisor);
    }

    public static double operator /(TimeSpan t1, TimeSpan t2) { return t1._ticks / (double)t2._ticks; }
    public static bool operator ==(TimeSpan t1, TimeSpan t2) { return t1._ticks == t2._ticks; }
    public static bool operator !=(TimeSpan t1, TimeSpan t2) { return t1._ticks != t2._ticks; }
    public static bool operator <(TimeSpan t1, TimeSpan t2) { return t1._ticks < t2._ticks; }
    public static bool operator <=(TimeSpan t1, TimeSpan t2) { return t1._ticks <= t2._ticks; }
    public static bool operator >(TimeSpan t1, TimeSpan t2) { return t1._ticks > t2._ticks; }
    public static bool operator >=(TimeSpan t1, TimeSpan t2) { return t1._ticks >= t2._ticks; }

    public static int Compare(TimeSpan t1, TimeSpan t2) { return t1._ticks < t2._ticks ? -1 : t1._ticks > t2._ticks ? 1 : 0; }
    public int CompareTo(TimeSpan value) { return Compare(this, value); }

    public int CompareTo(object? value)
    {
        if (value == null)
            return 1;
        return value is TimeSpan t ? Compare(this, t) : throw new ArgumentException("Object must be of type TimeSpan.");
    }

    public static bool Equals(TimeSpan t1, TimeSpan t2) { return t1._ticks == t2._ticks; }
    public bool Equals(TimeSpan obj) { return obj._ticks == _ticks; }
    public override bool Equals(object? value) { return value is TimeSpan t && t._ticks == _ticks; }
    public override int GetHashCode() { return _ticks.GetHashCode(); }

    // ---- text

    public override string ToString() { return Text('c'); }
    public string ToString(string? format) { return ToString(format, null); }

    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        if (string.IsNullOrEmpty(format))
            return Text('c');
        if (format.Length == 1)
            switch (format[0])
            {
                case 'c': case 't': case 'T': return Text('c');
                case 'g': return Text('g');
                case 'G': return Text('G');
                default: throw Bad();
            }
        return Custom(format);
    }

    private static FormatException Bad() { return new FormatException("Input string was not in a correct format."); }

    private string Text(char how)
    {
        System.Text.StringBuilder b = new System.Text.StringBuilder(26);
        ulong t = _ticks < 0 ? 0 - (ulong)_ticks : (ulong)_ticks;
        if (_ticks < 0)
            b.Append('-');
        ulong days = t / (ulong)TicksPerDay;
        t %= (ulong)TicksPerDay;
        ulong f = t % (ulong)TicksPerSecond;
        int s = (int)(t / (ulong)TicksPerSecond);
        if (days != 0 || how == 'G')
            b.Append(days).Append(how == 'c' ? '.' : ':');
        if (how == 'g')
            b.Append(s / 3600);
        else
            Two(b, s / 3600);
        b.Append(':');
        Two(b, s / 60 % 60);
        b.Append(':');
        Two(b, s % 60);
        if (f != 0 || how == 'G')
        {
            string d = f.ToString("D7");
            b.Append('.').Append(how == 'g' ? d.TrimEnd('0') : d);
        }
        return b.ToString();
    }

    internal static void Two(System.Text.StringBuilder b, int v) { b.Append((char)('0' + v / 10 % 10)).Append((char)('0' + v % 10)); }

    private string Custom(string format)
    {
        System.Text.StringBuilder b = new System.Text.StringBuilder();
        ulong t = _ticks < 0 ? 0 - (ulong)_ticks : (ulong)_ticks;
        int days = (int)(t / (ulong)TicksPerDay);
        t %= (ulong)TicksPerDay;
        int fraction = (int)(t % (ulong)TicksPerSecond);
        int s = (int)(t / (ulong)TicksPerSecond);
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
                    if (n > 8)
                        throw Bad();
                    b.Append(days.ToString("D" + n));
                    break;
                case 'h': case 'm': case 's':
                    if (n > 2)
                        throw Bad();
                    int v = c == 'h' ? s / 3600 : c == 'm' ? s / 60 % 60 : s % 60;
                    if (n == 2)
                        Two(b, v);
                    else
                        b.Append(v);
                    break;
                case 'f': case 'F':
                    if (n > 7)
                        throw Bad();
                    string d = fraction.ToString("D7").Substring(0, n);
                    b.Append(c == 'f' ? d : d.TrimEnd('0'));
                    break;
                case '\'': case '"':
                    n = DateTimeText.Quoted(format, i, b);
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
                    throw Bad();
            }
            i += n;
        }
        return b.ToString();
    }

    // [ws][-]{ d | [d.]hh:mm[:ss[.fffffff]] }[ws]; d:hh:mm:ss too

    private static bool Number(string s, ref int i, out long v, int most)
    {
        int from = i;
        v = 0;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9' && i - from < most)
            v = v * 10 + (s[i++] - '0');
        return i > from;
    }

    private static int Read(string? text, out TimeSpan result)        // 0 good, 1 form, 2 too long
    {
        result = default;
        if (text == null)
            return 1;
        string s = text.Trim();
        int i = 0;
        bool minus = i < s.Length && s[i] == '-';
        if (minus)
            i++;
        long[] p = new long[4];
        int n = 0;
        bool dot = false;
        if (!Number(s, ref i, out p[n++], 8))
            return 1;
        if (i < s.Length && s[i] == '.')
        {
            dot = true;
            i++;
            if (!Number(s, ref i, out p[n++], 8))
                return 1;
        }
        while (i < s.Length && s[i] == ':' && n < 4)
        {
            i++;
            if (!Number(s, ref i, out p[n++], 8))
                return 1;
        }
        long f = 0;
        if (i < s.Length && s[i] == '.' && n >= (dot ? 4 : 3))
        {
            i++;
            int from = i;
            if (!Number(s, ref i, out f, 7))
                return 1;
            for (int k = i - from; k < 7; k++)
                f *= 10;
        }
        if (i < s.Length || (dot && n < 3))
            return 1;
        long d = 0, h = 0, m = 0, sec = 0;
        if (n == 1)
            d = p[0];
        else if (dot || n == 4)
        {
            d = p[0];
            h = p[1];
            m = p[2];
            sec = n > 3 ? p[3] : 0;
        }
        else
        {
            h = p[0];
            m = p[1];
            sec = n > 2 ? p[2] : 0;
            if (n == 3 && h > 23)           // "25:00:00" is d:hh:mm, as .NET reads it
            {
                d = h;
                h = m;
                m = sec;
                sec = 0;
            }
        }
        if (h > 23 || m > 59 || sec > 59 || d > 10675199)
            return 2;
        ulong t = (ulong)d * (ulong)TicksPerDay + (ulong)(h * 3600 + m * 60 + sec) * (ulong)TicksPerSecond + (ulong)f;
        if (t > (ulong)long.MaxValue + (minus ? 1ul : 0))
            return 2;
        result = new TimeSpan(minus ? (long)(0 - t) : (long)t);
        return 0;
    }

    public static TimeSpan Parse(string s) { return Parse(s, null); }

    public static TimeSpan Parse(string input, IFormatProvider? formatProvider)
    {
        if (input == null)
            throw new ArgumentNullException("input");
        int e = Read(input, out TimeSpan r);
        if (e == 1)
            throw new FormatException("String '" + input + "' was not recognized as a valid TimeSpan.");
        if (e == 2)
            throw new OverflowException("The TimeSpan string '" + input + "' could not be parsed because at least one of the numeric components is out of range or contains too many digits.");
        return r;
    }

    public static bool TryParse(string? s, out TimeSpan result) { return Read(s, out result) == 0; }
    public static bool TryParse(string? input, IFormatProvider? formatProvider, out TimeSpan result) { return Read(input, out result) == 0; }
}
