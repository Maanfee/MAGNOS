namespace M12.User;

// The disk driver's test hooks: their ops + VFS.ELF's client
// Protocol layer (docs/EN/UserLayout.md): the wire contract of one server -
// its RPC ops - and the client proxy everything else calls it through.
// Depends only on Servers/Common (RPC, the shims); never on a server.

/// <summary>A test disk: one the disk tests may write raw sectors on - past its
/// file system, at places that may hold someone's data. The harness's and
/// run.sh's disks say so by their serial number: it begins "m12test" or
/// "m12slow". No other disk is one, the disks of a real computer above all
/// (else `test all` would write - and put back - sectors near the
/// end of whatever disk it finds; a crash or a power cut in between loses them).
/// The driver reads the serial number (AHCI, NVMe: IDENTIFY; USB: the device's
/// string descriptor) and says the mark in state word MARK; the disk server
/// (DiskServer.MayWrite) refuses a writing test without it, whoever asks.</summary>
public static class TestDisk
{
    public const int MARK = 10;                  // the state word: 1 = a test disk
    public const int REFUSED = -200;             // a writing test's answer on any other disk: nothing was written

    /// <summary>1 iff a serial number whose first 8 characters are a and b (4 an
    /// int, the first in the low byte) is a test disk's.</summary>
    public static int Marked(int a, int b)
    {
        int rest = b & 0xFFFFFF;
        if (a == 0x7432316D && rest == 0x747365)
            return 1;                            // "m12t" "est"
        if (a == 0x7332316D && rest == 0x776F6C)
            return 1;                            // "m12s" "low"
        return 0;
    }
}

/// <summary>The disk driver's own ops past the block-driver contract
/// (BlkDrvOps): the crash test's simulated power cut, `test fserr`'s
/// injected failures, `test lba48`'s check - Drivers/DiskFaults.cs,
/// DiskServer.HighTest - and, passed on, the disk driver's (DrvOps).
/// (They were DRV/ATA.ELF's, the same numbers.)</summary>
public static class DiskTestOps
{
    public const int ARM = BlkDrvOps.FIRST_PRIVATE;        // A = writes still allowed
    public const int DISARM = BlkDrvOps.FIRST_PRIVATE + 1;
    public const int CUT = BlkDrvOps.FIRST_PRIVATE + 2;    // writes that reached the disk since arming
    public const int LOST = BlkDrvOps.FIRST_PRIVATE + 3;   // 1 = the power is "off"
    public const int HIGH_TEST = BlkDrvOps.FIRST_PRIVATE + 4;   // `test lba48`: DiskServer.HighTest
    public const int FAIL_IO = BlkDrvOps.FIRST_PRIVATE + 5;     // A kind (0 read, 1 write/flush), B k: the k-th fails (`test fserr`)
    public const int FAILURES = BlkDrvOps.FIRST_PRIVATE + 6;    // requests failed on purpose since boot
    public const int RECOVERY_TEST = BlkDrvOps.FIRST_PRIVATE + 7;   // `test ahci` / `test nvme`: AHCI.RecoveryTest / NVMe.RecoveryTest
    public const int DRIVER_CRASH = BlkDrvOps.FIRST_PRIVATE + 8;    // `test ahci` / `test nvme`: DiskServer.DriverCrash (the driver dies and comes back); A 1 = in the middle of a recovery
    public const int RW_TEST = BlkDrvOps.FIRST_PRIVATE + 10;        // `test ahci` / `test nvme`: DiskServer.RwTest (sectors at unaligned places, 512e)
    public const int DRIVER_HANG = BlkDrvOps.FIRST_PRIVATE + 9;     // `test ahci` / `test nvme`: DiskServer.DriverHang (A 1 / 2: a command that hangs)
    public const int UNIT_TEST = BlkDrvOps.FIRST_PRIVATE + 11;      // `test ahci`: DiskServer.UnitTest (this unit offline, unit A goes on)
    public const int VEC_TEST = BlkDrvOps.FIRST_PRIVATE + 12;       // `test ahci`: DiskServer.VecTest (READV / WRITEV; A 1 queued, 0 not)
    public const int PERF = BlkDrvOps.FIRST_PRIVATE + 13;           // `test diskperf`: DiskServer.Perf (A the workload) -> its I/O time (us), or < 0
    public const int PERF_INFO = BlkDrvOps.FIRST_PRIVATE + 14;      // A k: the last workload's figure k (DiskServer.PerfInfo)
    public const int DRV_STATS = BlkDrvOps.FIRST_PRIVATE + 15;      // A what: the driver's DrvOps.STATS for this unit (`test usbhub`)
}

/// <summary>A disk controller driver's own test ops (DRV/AHCI.ELF, DRV/NVME.ELF;
/// its disk server - Servers/DiskServer.cs - is its only client): the same
/// numbers and meaning for each, the driver's own way (AHCI: the port; NVMe:
/// the controller).</summary>
public static class DrvOps
{
    public const int RECOVERY_TEST = BlkDrvOps.FIRST_PRIVATE;       // AHCI.RecoveryTest
    public const int CRASH = BlkDrvOps.FIRST_PRIVATE + 1;           // the next call kills the driver (RPCServer.Fault)
    public const int HANG = BlkDrvOps.FIRST_PRIVATE + 2;            // A: AHCI.Hang (0 = off again, the port brought up if it is down)
    public const int BAD_READ = BlkDrvOps.FIRST_PRIVATE + 3;        // a read past the end; A 1 = the driver dies in its recovery
    public const int OFFLINE = BlkDrvOps.FIRST_PRIVATE + 4;         // A 1: the unit's disk offline (its port stopped), 0: up again (AHCI)
    public const int NCQ = BlkDrvOps.FIRST_PRIVATE + 5;             // A 1 / 0: vectors queued (NCQ) or not; -> the depth in use (AHCI)
    public const int BAD_VEC = BlkDrvOps.FIRST_PRIVATE + 6;         // a vector with a range past the end: -1, recovered (AHCI)
    public const int STATS = BlkDrvOps.FIRST_PRIVATE + 7;           // A what: AHCI.Stats
    public const int LOSE_IRQ = BlkDrvOps.FIRST_PRIVATE + 8;        // A n: the next n single commands without their interrupt (AHCI)
    public const int POLL = BlkDrvOps.FIRST_PRIVATE + 9;            // A 1: the driver's waits poll, no interrupt; 0: back (AHCI)
    // the USB disk (DRV/XHCI.ELF, Drivers/UsbStorage.cs) answers RECOVERY_TEST
    // (its own cases), CRASH, NCQ (0: nothing queued), STATS (its numbers past
    // 19: xHCI.DiskStats) and BAD_VEC
}

/// <summary>VFS.ELF's control of the disk driver's test hooks (SYS_FAT_CRASH:
/// the crash test's power cut, `test fserr`'s failures, `test lba48`);
/// sectors go through BLOCK.ELF. The driver is the one that holds the
/// volume - BLOCK's state word 4 (its service id; SVC_DISK, SRV/AHCI.ELF).</summary>
public static class DiskTestClient
{
    private static RPCClient ch;

    // the disk driver BLOCK.ELF uses (its INFO, state word 4); SVC_DISK when
    // BLOCK cannot say (a RAM disk: nothing to cut). Asked through FAT32.ELF
    // (FatOps.DISK_DRIVER, its own channel to BLOCK): a client of VFS's own
    // would keep one of VFS's shm attach slots for good.
    // (BLOCK's word 4: the service id | the volume's unit << 8)
    private static int DriverId()
    {
        int id = FatClient.DiskDriver();
        if (id <= 0)
            return M12.Abi.SyscallABI.SVC_DISK;
        return id & 255;
    }

    // the volume's unit on its disk server (0 when BLOCK cannot say)
    private static int VolumeUnit()
    {
        int id = FatClient.DiskDriver();
        if (id <= 0)
            return 0;
        return (id >> 8) & 255;
    }

    /// <summary>The disk server that holds the volume | its unit << 8 (BLOCK's
    /// state word 4), 0 or less: none.</summary>
    public static int VolumeDisk()
    {
        return FatClient.DiskDriver();
    }

    private static int Up()
    {
        if (ch == null)
            ch = new RPCClient(DriverId(), DiskTimes.BlockDrvMs);
        if (ch.Connected == 0 && ch.Connect() != 0)
            return -1;
        return 0;
    }

    private static int Do(int op, int a)
    {
        return DoUnit(op, a, VolumeUnit());
    }

    // on the volume's disk server, disk (unit) `unit`: the same channel - a second
    // channel of this process to that server would take the first one's place there
    private static int DoUnit(int op, int a, int unit)
    {
        if (Up() != 0)
            return -1;
        ch.Set(RPC.H_A, a);
        ch.Set(RPC.H_D, unit);
        return ch.Call(op);
    }

    // `test ahci` / `test nvme` on a disk that does not hold the volume (svc: its
    // disk server, SVC_DISK or SVC_NVME_DISK; 0 or the volume's = Do). A channel
    // of its own, given up after each call (RPCClient.Release): VFS keeps room
    // for one more channel (`test all`'s end check, `test vfscontract` 1351) -
    // a channel kept would hold one of its shm attach slots for good.
    private static RPCClient[] other;
    private static int otherState;               // the last call's state word asked for (OnState)

    private static int DoOn(int svc, int unit, int op, int a, int stateWord)
    {
        if (svc <= 0 || svc == DriverId())
        {
            int r0 = DoUnit(op, a, svc <= 0 ? VolumeUnit() : unit);
            if (stateWord >= 0 && ch != null)
                otherState = ch.Get(RPC.STATE + stateWord * 4);
            return r0;
        }
        if (svc >= M12.Abi.SyscallABI.SVC_COUNT || (svc != M12.Abi.SyscallABI.SVC_DISK && svc != M12.Abi.SyscallABI.SVC_NVME_DISK
            && svc != M12.Abi.SyscallABI.SVC_USB_DISK))
            return Capability.Fail(Capability.EINVAL);
        if (other == null)
            other = new RPCClient[M12.Abi.SyscallABI.SVC_COUNT];
        if (other[svc] == null)
            other[svc] = new RPCClient(svc, DiskTimes.BlockDrvMs);
        RPCClient c = other[svc];
        int r = -1;
        if (c.Connect() == 0)
        {
            c.Set(RPC.H_A, a);
            c.Set(RPC.H_D, unit);
            r = c.Call(op);
            if (stateWord >= 0)
                otherState = c.Get(RPC.STATE + stateWord * 4);
        }
        RPCClient.Release(c);
        return r;
    }

    public static void ArmPowerCut(int n)
    { Do(DiskTestOps.ARM, n); }

    public static void DisarmPowerCut()
    {
        Do(DiskTestOps.DISARM, 0);
    }

    public static int CutWrites()
    {
        return Do(DiskTestOps.CUT, 0);
    }

    public static int PowerLost()
    {
        return Do(DiskTestOps.LOST, 0);
    }

    /// <summary>`test lba48` (SYS_FAT_CRASH 10): the sectors past LBA28 of disk
    /// server svc's disk `unit` (0: the volume's) written and read back
    /// (DiskServer.HighTest).</summary>
    public static int HighTest(int svc, int unit)
    {
        return DoOn(svc, unit, DiskTestOps.HIGH_TEST, 0, -1);
    }

    /// <summary>`test ahci` / `test nvme` (SYS_FAT_CRASH 17): the disk
    /// driver's recovery cases (AHCI.RecoveryTest / NVMe.RecoveryTest) on disk
    /// server svc (0 = the volume's): 0, or the case and step that failed.
    /// mode: the driver's (xHCI.DiskRecoveryTest 1: an endpoint that does not
    /// stop; the others: 0).</summary>
    public static int RecoveryTest(int svc, int unit, int mode)
    {
        return DoOn(svc, unit, DiskTestOps.RECOVERY_TEST, mode, -1);
    }

    /// <summary>`test ahci` (SYS_FAT_CRASH 33): unit `unit` of disk server svc
    /// offline while unit `other` goes on (DiskServer.UnitTest): 0, or the step
    /// that failed.</summary>
    public static int UnitTest(int svc, int unit, int other)
    {
        return DoOn(svc, unit, DiskTestOps.UNIT_TEST, other, -1);
    }

    /// <summary>`test ahci` (SYS_FAT_CRASH 34): vectors (READV / WRITEV) on unit
    /// `unit` of disk server svc, queued (ncq 1) or not (DiskServer.VecTest): 0,
    /// or the step that failed.</summary>
    public static int VecTest(int svc, int unit, int ncq)
    {
        return DoOn(svc, unit, DiskTestOps.VEC_TEST, ncq, -1);
    }

    /// <summary>`test diskperf` (SYS_FAT_CRASH 35): workload `mode` on unit `unit`
    /// of disk server svc (DiskServer.Perf): its I/O time (us), or < 0. Mode 64 + k:
    /// the last workload's figure k (DiskServer.PerfInfo).</summary>
    public static int Perf(int svc, int unit, int mode)
    {
        if (mode >= 64)
            return DoOn(svc, unit, DiskTestOps.PERF_INFO, mode - 64, -1);
        return DoOn(svc, unit, DiskTestOps.PERF, mode, -1);
    }

    /// <summary>`test usbhub` (SYS_FAT_CRASH 37): the driver's number `what`
    /// (DrvOps.STATS) for unit `unit` of disk server svc.</summary>
    public static int DrvStats(int svc, int unit, int what)
    {
        return DoOn(svc, unit, DiskTestOps.DRV_STATS, what, -1);
    }

    /// <summary>`test ahci` / `test nvme` (SYS_FAT_CRASH 18): the controller's
    /// driver crashes; the disk server's next request starts a new one and
    /// works (DiskServer.DriverCrash): 0, or the step that failed.</summary>
    public static int DriverCrash(int inRecovery, int svc, int unit)
    {
        return DoOn(svc, unit, DiskTestOps.DRIVER_CRASH, inRecovery, -1);
    }

    /// <summary>`test ahci` / `test nvme` (SYS_FAT_CRASH 19): a command that
    /// hangs - mode 1: the device does not come back, 2: a reset frees it
    /// (DiskServer.DriverHang). How long the request took (ms), or the step
    /// that failed (negative).</summary>
    public static int DriverHang(int mode, int svc, int unit)
    {
        return DoOn(svc, unit, DiskTestOps.DRIVER_HANG, mode, -1);
    }

    /// <summary>`test fserr` (SYS_FAT_CRASH 12): the k-th read (kind 0) or
    /// write / flush (kind 1) from now fails once, with an error (0 = off).</summary>
    public static int FailIo(int kind, int k)
    {
        if (Up() != 0)
            return -1;
        ch.Set(RPC.H_A, kind);
        ch.Set(RPC.H_B, k);
        return ch.Call(DiskTestOps.FAIL_IO);
    }

    /// <summary>`test fserr` (SYS_FAT_CRASH 13): k 0 = how many requests
    /// failed on purpose; 1 / 2 = the writes / reads still to go before the
    /// armed failure (0 = it fired or none is armed).</summary>
    public static int Failures(int k)
    {
        return Do(DiskTestOps.FAILURES, k);
    }

    /// <summary>`test lba48` (SYS_FAT_CRASH 11): the driver's state word k
    /// (BlkDrvOps INFO: 1 / 4 the sector count low / high, 5 LBA48).</summary>
    public static int State(int k)
    {
        if (Do(BlkDrvOps.INFO, 0) != 0)
            return -1;
        return ch.Get(RPC.STATE + k * 4);
    }

    /// <summary>`test ahci` / `test nvme` (SYS_FAT_CRASH 32): sectors written and
    /// read back at unaligned places of disk server svc's disk (DiskServer.RwTest):
    /// 0, or the step that failed.</summary>
    public static int RwTest(int svc, int unit)
    {
        return DoOn(svc, unit, DiskTestOps.RW_TEST, 0, -1);
    }

    /// <summary>State word k of disk server svc (SYS_FAT_CRASH 11 with svc in
    /// bits 16 and up): 0 = not ready / no disk; -1 if it does not answer.</summary>
    public static int StateOf(int svc, int unit, int k)
    {
        if (DoOn(svc, unit, BlkDrvOps.INFO, 0, k) != 0)
            return -1;
        return otherState;
    }
}
