namespace M12.User;

/// <summary>
/// `test walltime`: the wall clock's boot time.
///   A the conversion the kernel uses (M12.CoreLib.WallTime.EfiToEpoch -
///     the same source file is compiled into the kernel) over a table of known
///     dates: epoch values from an independent tool (GNU date -u), leap years
///     (2000, 2024 yes; 1900, 2026, 2100 no), past 2^31, the zone and daylight
///     fields (UTC = local - TimeZone minutes - 1 hour IN_DAYLIGHT; 2047
///     unspecified: the hardware clock's offset - rtcoffset=, 0 by default),
///     and every kind of field out of range (-1);
///   B what this boot did (SVC_BOOTINFO 5 - 11): with an EFI system table (a
///     UEFI boot) the time came from EFI GetTime (status 0, source 1), and it
///     agrees with the CMOS clock within 2 s when the zone is unspecified (QEMU:
///     both UTC); no system table is a failure (Magnos is UEFI only -
///     the CMOS clock stays the kernel's fallback when GetTime
///     fails); the wall clock at boot is the chosen source's time, and the
///     wall clock now (PI_REALTIME) is not before it; the command line gave a
///     valid rtcoffset= (build.sh's MAGNOS.CFG: 0).
/// </summary>
public static partial class Test
{
    private static int wtBad;
    private static int wtCases;

    private static void WtCase(int y, int mo, int d, int h, int mi, int s, int tz, int dl, long want)
    {
        wtCases = wtCases + 1;
        long got = M12.CoreLib.WallTime.EfiToEpoch(y, mo, d, h, mi, s, tz, dl);
        if (got != want)
        {
            if (wtBad == 0)
            {
                Console.WriteLine("walltime: case {0}: {1}-{2}", wtCases, y, mo);
                Console.WriteLine("walltime:   day {0} {1}:{2}", d, h, mi);
                Console.WriteLine("walltime:   sec {0} zone {1} daylight {2}", s, tz, dl);
                Console.WriteLine("walltime:   got {0}, wanted {1}", got, want, 0);
            }
            wtBad = wtBad + 1;
        }
    }

    private static void WtCaseAt(int y, int mo, int d, int h, int mi, int s, int tz, int dl, int off, long want)
    {
        wtCases = wtCases + 1;
        long got = M12.CoreLib.WallTime.EfiToEpochAt(y, mo, d, h, mi, s, tz, dl, off);
        if (got != want)
        {
            if (wtBad == 0)
                Console.WriteLine("walltime: case {0}: offset {1}: got {2}, wanted {3}", wtCases, off, got, want);
            wtBad = wtBad + 1;
        }
    }

    private static void RunWallTimeTest()
    {
        int U = M12.CoreLib.WallTime.UnspecifiedZone;
        wtBad = 0;
        wtCases = 0;
        // A - valid dates (want: GNU date -u -d ... +%s)
        WtCase(1970, 1, 1, 0, 0, 0, U, 0, 0);
        WtCase(1970, 1, 1, 0, 0, 59, U, 0, 59);
        WtCase(1999, 12, 31, 23, 59, 59, U, 0, 946684799);
        WtCase(2000, 2, 29, 12, 0, 0, U, 0, 951825600);          // 2000: leap (div. by 400)
        WtCase(2000, 3, 1, 0, 0, 0, U, 0, 951868800);
        WtCase(2024, 2, 29, 23, 59, 59, U, 0, 1709251199);
        WtCase(2026, 12, 9, 10, 30, 15, U, 0, 1796812215);
        WtCase(2026, 12, 9, 10, 30, 15, 0, 0, 1796812215);       // zone 0 = UTC
        WtCase(2026, 12, 9, 13, 30, 15, 210, 0, 1796810415);     // UTC+3:30: 10:00:15 UTC
        WtCase(2026, 6, 15, 8, 0, 0, -300, 3, 1781524800);       // UTC-5 in daylight (EDT): 12:00 UTC
        WtCase(2026, 6, 15, 8, 0, 0, -300, 1, 1781528400);       // ADJUST only, not in daylight: 13:00 UTC
        WtCase(2026, 12, 9, 10, 30, 15, 1440, 0, 1796725815);    // the zone's ends
        WtCase(2026, 12, 9, 10, 30, 15, -1440, 0, 1796898615);
        WtCase(2038, 1, 19, 3, 14, 7, U, 0, 2147483647);
        WtCase(2038, 1, 19, 3, 14, 8, U, 0, 2147483648);         // past 2^31
        WtCase(2100, 3, 1, 0, 0, 0, U, 0, 4107542400);
        WtCase(9999, 12, 31, 23, 59, 59, U, 0, 253402300799);
        // A - not valid: -1
        WtCase(2026, 2, 29, 0, 0, 0, U, 0, -1);                  // 2026: no leap year
        WtCase(1900, 2, 29, 0, 0, 0, U, 0, -1);                  // 1900: div. by 100, not 400
        WtCase(2100, 2, 29, 0, 0, 0, U, 0, -1);
        WtCase(2024, 2, 30, 0, 0, 0, U, 0, -1);
        WtCase(2026, 4, 31, 0, 0, 0, U, 0, -1);
        WtCase(2026, 13, 1, 0, 0, 0, U, 0, -1);
        WtCase(2026, 0, 1, 0, 0, 0, U, 0, -1);
        WtCase(2026, 1, 0, 0, 0, 0, U, 0, -1);
        WtCase(2026, 1, 1, 24, 0, 0, U, 0, -1);
        WtCase(2026, 1, 1, 0, 60, 0, U, 0, -1);
        WtCase(2026, 1, 1, 0, 0, 60, U, 0, -1);
        WtCase(2026, 1, 1, 0, 0, 0, 1441, 0, -1);
        WtCase(2026, 1, 1, 0, 0, 0, -1441, 0, -1);
        WtCase(2026, 1, 1, 0, 0, 0, 2046, 0, -1);
        WtCase(2026, 1, 1, 0, 0, 0, U, 4, -1);                   // an unknown Daylight bit
        WtCase(1899, 12, 31, 0, 0, 0, U, 0, -1);
        WtCase(10000, 1, 1, 0, 0, 0, U, 0, -1);
        WtCase(1900, 3, 1, 0, 0, 0, U, 0, -1);                   // before 1970
        WtCase(1970, 1, 1, 0, 30, 0, 60, 0, -1);                 // UTC+1: 1969-12-31 23:30 UTC
        // A - zone 2047 with the hardware clock's offset (rtcoffset=)
        WtCaseAt(2026, 12, 9, 13, 30, 15, U, 0, 210, 1796810415);    // a clock on UTC+3:30
        WtCaseAt(2026, 12, 9, 5, 30, 15, U, 0, -300, 1796812215);    // on UTC-5: 10:30:15 UTC
        WtCaseAt(2026, 12, 9, 10, 30, 15, 0, 0, 210, 1796812215);    // a zone given: the offset not used
        WtCaseAt(2026, 12, 9, 10, 30, 15, U, 0, 1441, -1);           // the offset out of range
        WtCaseAt(2026, 12, 9, 10, 30, 15, U, 0, -1441, -1);

        // B - this boot
        int src = BootInfo(M12.Abi.SyscallABI.BOOTINFO_TIME_SOURCE);
        int st = BootInfo(M12.Abi.SyscallABI.BOOTINFO_EFI_TIME_STATUS);
        int efi = BootInfo(M12.Abi.SyscallABI.BOOTINFO_TIME_EFI);
        int cmos = BootInfo(M12.Abi.SyscallABI.BOOTINFO_TIME_CMOS);
        int boot = BootInfo(M12.Abi.SyscallABI.BOOTINFO_TIME_BOOT);
        int zone = BootInfo(M12.Abi.SyscallABI.BOOTINFO_EFI_ZONE);
        int dl = BootInfo(M12.Abi.SyscallABI.BOOTINFO_EFI_DAYLIGHT);
        int now = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_REALTIME, 0, 0);
        Console.WriteLine("walltime: source {0} (1 EFI, 2 CMOS, 0 none), EFI status {1} (0 read, 1 no system table), zone {2}", src, st, zone);
        Console.WriteLine("walltime: EFI {0}, CMOS {1}, boot {2}", efi, cmos, boot);
        Console.WriteLine("walltime: now {0}, daylight {1}", now, dl, 0);
        // UEFI only: no system table from the loader = a loader bug
        int live = 0;
        if (st == 1)
            live = 7;
        else if (st != 0 || src != 1)
            live = 3;
        else if (boot != efi)
            live = 4;
        else if (zone == M12.CoreLib.WallTime.UnspecifiedZone && dl == 0 && (efi - cmos > 2 || cmos - efi > 2))
            live = 5;
        if (live == 0 && (boot <= 0 || now < boot || now - boot > 100000))
            live = 6;
        // the hardware clock's offset: build.sh's MAGNOS.CFG gives rtcoffset= (0)
        int off = BootInfo(M12.Abi.SyscallABI.BOOTINFO_RTC_OFFSET);
        int offGiven = BootInfo(M12.Abi.SyscallABI.BOOTINFO_RTC_OFFSET_GIVEN);
        Console.WriteLine("walltime: rtcoffset {0} minutes (given {1})", off, offGiven);
        if (live == 0 && (offGiven != 1 || off < -1440 || off > 1440))
            live = 8;
        if (wtBad != 0)
            TestVerdict.Fail("walltime: {0} of {1} conversion cases wrong", wtBad, wtCases);
        else if (live != 0)
            TestVerdict.Fail("walltime: this boot's time: step {0} (3 not from EFI; 4 boot != EFI; 5 EFI and CMOS apart; 6 the clock now; 7 the Magnos EFI loader gave no EFI system table; 8 no valid rtcoffset= on the command line)", live);
        else
            TestVerdict.Pass("walltime ({0} conversion cases: leap years, past 2^31, zones and daylight, every field out of range; this boot (UEFI): EFI GetTime, zone {1}, within 2 s of the CMOS clock)", wtCases, zone);
    }
}
