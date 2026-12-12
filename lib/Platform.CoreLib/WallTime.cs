// Calendar arithmetic for the wall clock (2026-12-09, 1.2.0): a firmware's
// date and time -> seconds since 1970-01-01 00:00:00 UTC. The kernel reads
// the boot time with it (X64/RTC.cs: EFI GetTime, else the CMOS clock);
// `test walltime` runs the same code over a table of known dates - one
// source, so the test checks what the kernel does.
//
// EFI_TIME (UEFI spec, EFI_RUNTIME_SERVICES.GetTime; MdePkg UefiBaseType.h):
// Year 1900 - 9999, Month 1 - 12, Day 1 - the month's last, Hour 0 - 23,
// Minute 0 - 59, Second 0 - 59, Nanosecond, TimeZone -1440 - 1440 minutes
// or 2047 (EFI_UNSPECIFIED_TIMEZONE), Daylight bits 0 (ADJUST_DAYLIGHT) and
// 1 (IN_DAYLIGHT). The fields are LOCAL time: local = UTC + TimeZone minutes
// (+ 1 hour when IN_DAYLIGHT) - EDK2's own RTC library converts so
// (EmbeddedPkg PL031RealTimeClockLib: GetTime adds TimeZone * 60 and an hour
// in daylight to the UTC counter, SetTime takes them off). So UTC = local -
// TimeZone * 60 - 3600 if IN_DAYLIGHT. An unspecified zone (2047) has no
// offset: the time is taken as UTC - as the CMOS clock is (QEMU's default
// -rtc base=utc; a PC whose clock keeps local time gives local time here).
//
// Written in the subset the kernel compiles (no ternary, no out parameters,
// no allocation).

namespace Platform.CoreLib;

public static class WallTime
{
    public const int UnspecifiedZone = 0x07FF;
    public const int AdjustDaylight = 1;
    public const int InDaylight = 2;

    /// <summary>1 for a leap year (proleptic Gregorian).</summary>
    public static int IsLeap(long y)
    {
        if (y % 400 == 0)
            return 1;
        if (y % 100 == 0)
            return 0;
        if (y % 4 == 0)
            return 1;
        return 0;
    }

    /// <summary>The days of month m (1 - 12) of year y; 0 for another m.</summary>
    public static int DaysInMonth(long y, int m)
    {
        if (m == 2)
            return 28 + IsLeap(y);
        if (m == 4 || m == 6 || m == 9 || m == 11)
            return 30;
        if (m >= 1 && m <= 12)
            return 31;
        return 0;
    }

    /// <summary>Days from 1970-01-01 to y-m-d (Howard Hinnant's
    /// days_from_civil; negative before 1970).</summary>
    public static long DaysFromCivil(long y, int m, int d)
    {
        if (m <= 2)
            y = y - 1;
        long era = y / 400;
        if (y < 0 && y % 400 != 0)
            era = era - 1;
        long yoe = y - era * 400;
        int mp = m + 9;
        if (m > 2)
            mp = m - 3;
        long doy = (153 * mp + 2) / 5 + d - 1;
        long doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }

    /// <summary>A date and time with every field in range (the day within its
    /// month, leap years counted; seconds 0 - 59): 1, else 0.</summary>
    public static int ValidDate(long y, int mon, int d, int h, int min, int s)
    {
        if (mon < 1 || mon > 12 || d < 1 || d > DaysInMonth(y, mon))
            return 0;
        if (h < 0 || h > 23 || min < 0 || min > 59 || s < 0 || s > 59)
            return 0;
        return 1;
    }

    /// <summary>EFI_TIME's fields -> seconds since 1970-01-01 UTC, the
    /// hardware clock taken as UTC when the zone is unspecified (EfiToEpochAt
    /// with offset 0).</summary>
    public static long EfiToEpoch(int year, int month, int day, int hour, int minute, int second,
        int timeZone, int daylight)
    {
        return EfiToEpochAt(year, month, day, hour, minute, second, timeZone, daylight, 0);
    }

    /// <summary>EFI_TIME's fields -> seconds since 1970-01-01 UTC, or -1 when
    /// a field is out of range (UEFI's ranges, above), the zone is not one
    /// (-1440 - 1440 or 2047), Daylight has another bit, unspecifiedOffset is
    /// out of -1440 - 1440, or the result is before 1970. A TimeZone of 2047
    /// (EFI_UNSPECIFIED_TIMEZONE) is local time of a zone the firmware does not
    /// know - not UTC: it is taken as UTC + unspecifiedOffset minutes (the
    /// kernel: the command line's rtcoffset=, 0 when not given - Magnos's
    /// policy, as Linux's default: the hardware clock keeps UTC; 2026-12-10
    /// review).</summary>
    public static long EfiToEpochAt(int year, int month, int day, int hour, int minute, int second,
        int timeZone, int daylight, int unspecifiedOffset)
    {
        if (unspecifiedOffset < -1440 || unspecifiedOffset > 1440)
            return -1;
        if (timeZone == UnspecifiedZone)
            return EfiToEpochZone(year, month, day, hour, minute, second, unspecifiedOffset, daylight);
        return EfiToEpochZone(year, month, day, hour, minute, second, timeZone, daylight);
    }

    private static long EfiToEpochZone(int year, int month, int day, int hour, int minute, int second,
        int timeZone, int daylight)
    {
        if (year < 1900 || year > 9999)
            return -1;
        if (ValidDate(year, month, day, hour, minute, second) == 0)
            return -1;
        if (timeZone < -1440 || timeZone > 1440)
            return -1;                           // 2047 never reaches here: EfiToEpochAt
        if ((daylight & ~(AdjustDaylight | InDaylight)) != 0)
            return -1;
        long t = DaysFromCivil(year, month, day) * 86400 + hour * 3600 + minute * 60 + second;
        t = t - (long)timeZone * 60;
        if ((daylight & InDaylight) != 0)
            t = t - 3600;
        if (t < 0)
            return -1;
        return t;
    }
}
