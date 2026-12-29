namespace M12.User;

/// <summary>
/// `test lba48`: the disk driver's 48-bit addressing (Drivers/AHCI.cs; NVMe: 64-bit, Drivers/NVMe.cs).
///   1. QEMU's IDE disk has LBA48 (IDENTIFY word 83): the driver uses the EXT
///      commands for every request - this whole boot's I/O went through them
///      - and its sector count comes from IDENTIFY words 100-103.
///   2. When the disk reaches past 2^28 sectors (128 GiB - the harness grows
///      its image sparse for this), the sectors no LBA28 command reaches are
///      written and read back by the driver itself (DiskServer.HighTest,
///      SYS_FAT_CRASH 10): a request across 2^28, the last sector, 8 sectors
///      past 2^28 by DMA, each also alone; their contents put back.
///      A smaller disk: reported, not failed. Not a test disk (TestDisk: its
///      serial number): nothing is written - skipped.
/// On the AHCI disk of /SATA (server SVC_DISK, unit 0: the harness's sata.img,
/// grown by `vmtest.sh --disk 140G`) - the volume's disk is
/// the USB disk, whose driver's 48-bit path (READ / WRITE 16) is not this.
/// </summary>
public static partial class Test
{
    private static void RunLba48Test()
    {
        if (Fsck.HaveAdmin("lba48", M12.Abi.SyscallABI.SYS_FAT_CRASH, 10) == 0)   // (10 writes the disk: CAP_SYS_ADMIN)
            return;
        int lba48 = AtaState(5);
        long count = (long)(uint)AtaState(1) | ((long)AtaState(4) << 32);
        int high = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 10, M12.Abi.SyscallABI.SVC_DISK << 16, 0);
        int gib = (int)(count / 2097152);
        int mib = (int)(count / 2048);
        if (lba48 == 1 && high == 0)
            TestVerdict.Pass($"lba48 (48-bit LBAs on every request - AHCI EXT commands, NVMe 64-bit; disk {gib} GiB ({mib} MiB); past 2^28: a request across it, the last sector and 8 sectors by DMA written and read back, each also alone)");
        else if (lba48 == 1 && high == -2 && count > 0)
            TestVerdict.Pass($"lba48 (48-bit LBAs on every request - AHCI EXT commands, NVMe 64-bit; disk {gib} GiB ({mib} MiB) - not past 2^28, so the sectors beyond LBA28 were not written: give it a disk over 128 GiB)");
        else if (high == TestDisk.REFUSED)
            TestVerdict.Skip("lba48: the disk is not a test disk (serial number m12test... / m12slow...) - the sectors past 2^28 are not written on it");
        else
            TestVerdict.Fail($"lba48: LBA48 {lba48}, {mib} MiB, the high-LBA test {high}");
    }

    // 1 iff disk `target` (disk server << 16 | unit << 8) is a test disk - one the
    // raw writes of the disk tests go to (TestDisk: state word MARK)
    private static int IsTestDisk(int target)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, target | TestDisk.MARK, 0) == 1 ? 1 : 0;
    }

    // a disk that is not a test disk: every hook that writes raw sectors must
    // answer TestDisk.REFUSED - asked directly, as a test without the check above
    // would. 0, or the first hook that did not (32 unaligned sectors, 34 vectors,
    // 35 the perf writes: 6 write, 10 save, 11 put back)
    private static int WriteHooksRefused(int target)
    {
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, target, 0) != TestDisk.REFUSED)
            return 32;
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 34, target, 0) != TestDisk.REFUSED)
            return 34;
        int[] modes = new int[] { 10, 6, 47, 11 };
        int i = 0;
        while (i < modes.Length)
        {
            int r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 35, target | modes[i], 0);
            if (r != TestDisk.REFUSED && r != -101)           // (-101: a disk too small for them)
                return 3500 + modes[i];
            i = i + 1;
        }
        return 0;
    }

    private static int AtaState(int k)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, (M12.Abi.SyscallABI.SVC_DISK << 16) | k, 0);
    }
}
