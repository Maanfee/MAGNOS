using M12.Compiler.Core;

namespace M12.Kernel;

/// <summary>
/// The UEFI firmware's clock: EFI_RUNTIME_SERVICES.GetTime,
/// called once at boot (RTC.Initialize).
///
/// The Magnos EFI loader passes the EFI system table (Multiboot2 tag 12) and has called
/// ExitBootServices; the runtime services stay callable, at their physical
/// addresses (SetVirtualAddressMap is never called - the kernel's identity map
/// is the firmware's view). Before the call every pointer on the way is
/// checked, and nothing is called that fails a check:
///   the system table: signature "IBI SYST", header size, the runtime
///     services pointer;
///   the runtime services table: signature "RUNTSERV", header size, GetTime;
///   each of the three (and the function's first bytes) inside the identity
///     map (64 GiB) and inside one region the memory map lists as not
///     available RAM (runtime code / data are reserved) - never memory the
///     kernel hands out.
/// The call itself: Boot/../X64/x64.asm m12_efi_get_time (Microsoft x64
/// convention, registers saved). Before interrupts are on and before the APs
/// start: nothing else runs.
///
/// Status (SVC_BOOTINFO BOOTINFO_EFI_TIME_STATUS): 0 the time was read and is
/// valid; 1 no system table (the loader gave none); 2 a check failed (the table, its
/// pointers); 3 GetTime returned an error; 4 the time it gave is not valid
/// (WallTime.EfiToEpoch -1).
/// </summary>
public static class EfiRuntime
{
    public const int StatusOk = 0;
    public const int StatusNoTable = 1;
    public const int StatusBadTable = 2;
    public const int StatusCallFailed = 3;
    public const int StatusBadTime = 4;

    private const long SystemTableSignature = 0x5453595320494249L;   // "IBI SYST"
    private const long RuntimeSignature = 0x56524553544E5552L;       // "RUNTSERV"
    private const long IdentityLimit = 64L << 30;

    public static int Status = StatusNoTable;
    public static long LastEfiStatus;    // GetTime's EFI_STATUS (status 3)
    public static long Epoch = -1;       // the time it gave, UTC seconds (status 0)
    public static int Zone;              // its TimeZone field (2047 unspecified)
    public static int Daylight;          // its Daylight field

    // [Native] methods
    [Native(TargetArchitecture.X64, "m12_efi_get_time")]
    public static extern long AsmGetTime(long fn);
    [Native(TargetArchitecture.X64, "m12_efi_time_buf")]
    public static extern long AsmTimeBuf();

    private static int Usable(long addr, long len)
    {
        if (addr <= 0 || addr + len > IdentityLimit)
            return 0;
        return Multiboot.InReserved(addr, len);
    }

    /// <summary>Reads the firmware's time (see the class comment): the UTC
    /// epoch seconds, or -1 (Status says why).</summary>
    public static long ReadTime()
    {
        long st = Multiboot.EfiSystemTable;
        if (st == 0)
        {
            Status = StatusNoTable;
            return -1;
        }
        Status = StatusBadTable;
        if (Usable(st, 120) == 0 || Memory.ReadU64(st) != SystemTableSignature
            || Memory.ReadU32(st + 12) < 120)
            return -1;
        long rt = Memory.ReadU64(st + 88);
        if (Usable(rt, 32) == 0 || Memory.ReadU64(rt) != RuntimeSignature
            || Memory.ReadU32(rt + 12) < 32)
            return -1;
        long fn = Memory.ReadU64(rt + 24);
        if (Usable(fn, 16) == 0)
            return -1;
        long r = AsmGetTime(fn);
        if (r != 0)
        {
            LastEfiStatus = r;
            Status = StatusCallFailed;
            return -1;
        }
        long t = AsmTimeBuf();
        int year = Memory.ReadU8(t) | (Memory.ReadU8(t + 1) << 8);
        int zone = Memory.ReadU8(t + 12) | (Memory.ReadU8(t + 13) << 8);
        if (zone >= 0x8000)
            zone = zone - 0x10000;                  // INT16
        Zone = zone;
        Daylight = Memory.ReadU8(t + 14);
        long e = M12.CoreLib.WallTime.EfiToEpochAt(year, Memory.ReadU8(t + 2), Memory.ReadU8(t + 3),
            Memory.ReadU8(t + 4), Memory.ReadU8(t + 5), Memory.ReadU8(t + 6), zone, Daylight, Multiboot.RtcOffset);   // zone 2047: UTC + rtcoffset=
        if (e < 0)
        {
            Status = StatusBadTime;
            return -1;
        }
        Status = StatusOk;
        Epoch = e;
        return e;
    }
}
