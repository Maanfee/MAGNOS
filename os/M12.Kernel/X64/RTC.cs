using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The CMOS real-time clock, read once at boot: the wall-clock time the
/// LAL's CLOCK_REALTIME / gettimeofday / time() count from
/// (BootEpochMs + Clock.NowMs - the TSC). Before this every clock started at boot.
///
/// Ports 0x70 (index, bit 7 = NMI disable, kept set) / 0x71 (data).
/// Registers: 0 sec, 2 min, 4 hour, 7 day, 8 month, 9 year, 0x32 century
/// (ACPI FADT century register on PCs and QEMU; absent = 20xx), 0x0A bit 7 =
/// update in progress, 0x0B bit 2 = binary (else BCD), bit 1 = 24-hour (else
/// 12-hour with bit 7 of the hour = PM). The time is taken as UTC (QEMU's
/// default -rtc base=utc). Read twice until two reads agree, so an update
/// between the registers cannot tear it.
///
/// The boot time's source: under UEFI the firmware's
/// GetTime first (X64/EfiRuntime.cs: its zone and daylight applied,
/// M12.CoreLib.WallTime), else the CMOS clock, else none - the wall clock
/// then counts from 1970-01-01 00:00:00 UTC at boot (Valid 0). Which one: Source
/// (SVC_BOOTINFO BOOTINFO_TIME_SOURCE) and the boot line "RTC: ...". The
/// monotonic clock (Clock, the TSC) is not touched by any of it.
/// </summary>
public static class RTC
{
    private static long bootEpochMs;
    private static long bootTicks;
    private static int valid;
    public const int SourceNone = 0, SourceEfi = 1, SourceCmos = 2;
    public static int Source;
    public static long CmosEpoch = -1;   // the CMOS clock at boot (seconds), -1 unreadable

    private static int Reg(int r)
    {
        X64.OutB(0x70, 0x80 | r);
        return X64.InB(0x71) & 0xFF;
    }

    private static int FromBcd(int v)
    {
        return (v & 0x0F) + ((v >> 4) * 10);
    }

    private static long ReadOnce()
    {
        int guard = 0;
        while ((Reg(0x0A) & 0x80) != 0 && guard < 1000000)
            guard = guard + 1;
        int sec = Reg(0x00);
        int min = Reg(0x02);
        int hour = Reg(0x04);
        int day = Reg(0x07);
        int mon = Reg(0x08);
        int year = Reg(0x09);
        int cent = Reg(0x32);
        int b = Reg(0x0B);
        int pm = hour & 0x80;
        hour = hour & 0x7F;
        if ((b & 4) == 0)
        {
            sec = FromBcd(sec);
            min = FromBcd(min);
            hour = FromBcd(hour);
            day = FromBcd(day);
            mon = FromBcd(mon);
            year = FromBcd(year);
            cent = FromBcd(cent);
        }
        if ((b & 2) == 0)
        {
            if (hour == 12)
                hour = 0;
            if (pm != 0)
                hour = hour + 12;
        }
        if (cent < 19 || cent > 30)
            cent = 20;
        long fullYear = cent * 100 + year;
        if (M12.CoreLib.WallTime.ValidDate(fullYear, mon, day, hour, min, sec) == 0)
            return -1;
        // the CMOS clock has no zone: UTC + rtcoffset= (Multiboot.RtcOffset, 0 by default)
        return M12.CoreLib.WallTime.DaysFromCivil(fullYear, mon, day) * 86400 + hour * 3600 + min * 60 + sec
            - (long)Multiboot.RtcOffset * 60;
    }

    public static void Initialize()
    {
        long a = ReadOnce();
        long b = ReadOnce();
        int tries = 0;
        while (a != b && tries < 5)
        {
            a = b;
            b = ReadOnce();
            tries = tries + 1;
        }
        CmosEpoch = b;
        long efi = EfiRuntime.ReadTime();
        bootTicks = Clock.NowMs();
        Source = SourceNone;
        if (efi >= 0)
        {
            bootEpochMs = efi * 1000;
            Source = SourceEfi;
        }
        else if (b > 0)
        {
            bootEpochMs = b * 1000;
            Source = SourceCmos;
        }
        if (Source != SourceNone)
            valid = 1;
        Terminal.Write("RTC: epoch ");
        Terminal.Write(bootEpochMs / 1000);
        if (Source == SourceEfi)
        {
            Terminal.Write(" from EFI GetTime (zone ");
            Terminal.Write(EfiRuntime.Zone);
            if (EfiRuntime.Zone == M12.CoreLib.WallTime.UnspecifiedZone)
            {
                Terminal.Write(" unspecified: the hardware clock taken as UTC");
                if (Multiboot.RtcOffset != 0)
                {
                    Terminal.Write(" + ");
                    Terminal.Write(Multiboot.RtcOffset);
                    Terminal.Write(" min");
                }
                if (Multiboot.RtcOffsetGiven != 0)
                    Terminal.Write(" (rtcoffset=)");
                else
                    Terminal.Write(" (no rtcoffset= - Magnos's default)");
            }
            Terminal.Write(", daylight ");
            Terminal.Write(EfiRuntime.Daylight);
            Terminal.Write(")");
        }
        else if (Source == SourceCmos)
            Terminal.Write(" from the CMOS clock");
        else
            Terminal.Write(" - no clock readable: counting from 1970-01-01 at boot");
        Terminal.Write("; CMOS ");
        Terminal.Write(b);
        Terminal.Write(", EFI status ");
        Terminal.Write(EfiRuntime.Status);
        Terminal.WriteLine();
    }

    /// <summary>The CMOS clock now (epoch seconds, -1 unreadable) - `test
    /// timer` checks Clock against it.</summary>
    public static long ReadNowSeconds()
    {
        return ReadOnce();
    }

    /// <summary>1 if the RTC gave a plausible time at boot.</summary>
    public static int Valid()
    {
        return valid;
    }

    /// <summary>Wall-clock milliseconds since 1970-01-01 UTC (0-based
    /// from boot if the RTC was unreadable).</summary>
    public static long NowMs()
    {
        return bootEpochMs + (Clock.NowMs() - bootTicks);
    }

    /// <summary>Microseconds since 1970-01-01 UTC, -1 if no clock was readable
    /// at boot (TC_CLOCK: DateTime.UtcNow in a program).</summary>
    public static long NowUs()
    {
        if (valid == 0)
            return -1;
        return bootEpochMs * 1000 + (Clock.NowUs() - bootTicks * 1000);
    }

    public static long BootEpochSeconds()
    {
        return bootEpochMs / 1000;
    }
}
