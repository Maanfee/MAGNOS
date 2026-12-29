namespace M12.User;

/// <summary>
/// `test ahci` (CAP_SYS_ADMIN from the runner): the AHCI driver (DRV/AHCI.ELF)
/// behind its server (SRV/AHCI.ELF). A - its port
/// recovery (Drivers/AHCI.cs: RecoverPort - the one place that decides it,
/// used at the boot's start and by every failed command), run by the driver
/// itself on the live disk (SYS_FAT_CRASH 17 -> DiskTestOps.RECOVERY_TEST ->
/// AHCI.RecoveryTest):
///   1 the start works                          -> identified, ready
///   2 the start fails, recovery's restart works  -> identified, ready
///   3 the restart fails too, COMRESET + start    -> identified, ready
///   4 every start fails                        -> offline, requests EIO
///   5 a read fails (a real device error), recovered -> EIO, the next read works
///   6 a write fails, the recovery fails         -> EIO, offline, the next read EIO
///   7 a read fails, the engines do not stop     -> no COMRESET, offline, EIO
///   8 a wait's time goes by while the process is not run -> the wait fails
///   9 a request's time is gone before its recovery       -> EIO, not offline,
///                                                the next request recovers
/// The results of the waits for CR and for the stop are injected (never a
/// register); the command errors are the device's own (a sector past the
/// end). The disk is up again after each offline case, before the request
/// returns.
/// B - the driver's process dies on a request (SYS_FAT_CRASH 18 ->
/// DiskServer.DriverCrash): that request is EIO, the next one is served by a
/// new driver process with the same disk, and its interrupt works. Again with
/// the process dying in the middle of its own recovery, the port stopped.
/// C - the time limits (Protocol/DiskTimes.cs, SYS_FAT_CRASH 19): a command
/// that hangs and a device that never gets ready again cost the whole of
/// RequestMs and not more - EIO from the driver itself, the same process,
/// offline; one that a COMRESET frees is recovered in CommandMs + RestartMs.
/// In `test all` the limits are DiskTimes.HangDiv times shorter while the hang is on.
/// After each, a file is written and read back through the file system. The
/// driver's commands are interrupt-driven (MSI): its message count grows.
/// A disk that is not a test disk (TestDisk: its serial number - every disk of a
/// real computer) is only read: no write command is sent to it (case 6, its
/// sectors, the vectors and the units' independence are left out) - said.
/// </summary>
public static partial class Test
{
    private static void RunAhciTest()
    {
        if (Fsck.HaveAdmin("ahci", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        // the AHCI server's disks (units, one per SATA port - state word 9; SYS_FAT_CRASH
        // 11 with the disk server in bits 16 and up, the unit in 8 - 15): the hooks go to
        // that server and unit (target: the same bits of their argument)
        int ahci = M12.Abi.SyscallABI.SVC_DISK << 16;
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, ahci, 0) != 1)
        {
            TestVerdict.Skip("ahci: no SATA disk on the AHCI controller (the harness and run.sh give one: the volume or a second disk)");
            return;
        }
        int units = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, ahci | 9, 0);
        if (units < 1)
            units = 1;
        target = ahci;                           // unit 0
        int readOnly = 0;                        // the disks nothing may be written on
        int mark0 = IsTestDisk(ahci);
        int mark1 = units >= 2 ? IsTestDisk(ahci | (1 << 8)) : 0;
        int hookBad = 0;                         // a writing hook such a disk did not refuse
        int ro = 0;
        while (ro < units)
        {
            if (IsTestDisk(ahci | (ro << 8)) == 0)
            {
                readOnly = readOnly + 1;
                Console.WriteLine("ahci: disk (unit) {0} is not a test disk (serial number m12test... / m12slow...) - only read, nothing is written on it", ro);
                if (hookBad == 0)
                    hookBad = WriteHooksRefused(ahci | (ro << 8));
                if (hookBad == 0 && units >= 2 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 33, ahci | ((ro == 0 ? 1 : 0) << 8) | ro, 0) != TestDisk.REFUSED)
                    hookBad = 33;
            }
            ro = ro + 1;
        }
        int d = AhciDevice();
        int kind = d >= 0 ? Dev.Info(d, 23, 0) : 0;
        AhciStep("port recovery on disk 0 (failures made on purpose: \"failed\", \"does not recover\" below are part of it)");
        int r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 17, target, 0);
        AhciStep("a file written and read back");
        int fsOk = AhciFsRoundTrip();
        AhciStep("the driver killed on a request");
        int drv0 = d >= 0 ? Dev.Info(d, 2, 0) : 0;
        int crash = r == 0 ? Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 18, target, 0) : -1;
        int drv1 = d >= 0 ? Dev.Info(d, 2, 0) : 0;
        AhciStep("the driver killed in its recovery");
        int crash2 = crash == 0 ? Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 18, target | 1, 0) : -1;
        int drv2 = d >= 0 ? Dev.Info(d, 2, 0) : 0;
        AhciStep("a file written and read back");
        int fsOk2 = AhciFsRoundTrip();
        // the new driver took the controller, and its messages arrive (its
        // IDENTIFY and reads already sent some)
        int irqs = kind != 0 ? Dev.Info(d, 27, 0) : 0;
        // D - every other disk: ready, its own recovery cases, its sectors; then each
        // of the first two offline in turn while the other goes on (DiskServer.UnitTest)
        int unitBad = 0;
        int unitStep = 0;
        int u = 1;
        while (u < units && unitBad == 0)
        {
            int t = ahci | (u << 8);
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, t, 0) != 1)
                unitStep = 1;
            else
            {
                AhciStep("port recovery on the next disk");
                unitStep = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 17, t, 0);
                if (unitStep == 0 && IsTestDisk(t) != 0 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, t, 0) != 0)
                    unitStep = 3;
            }
            if (unitStep != 0)
                unitBad = u;
            u = u + 1;
        }
        int offline1 = 0, offline0 = 0;
        if (unitBad == 0 && units >= 2 && mark0 != 0 && mark1 != 0)
        {
            offline1 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 33, ahci | (1 << 8) | 0, 0);
            offline0 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 33, ahci | (0 << 8) | 1, 0);
        }
        // E - vectors (READV / WRITEV): queued (NCQ) and not, on unit 0 and on unit 1
        int vecQ = mark0 == 0 ? 0 : Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 34, ahci | 1, 0);
        int vecS = mark0 == 0 ? 0 : Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 34, ahci | 0, 0);
        int vecU = mark1 != 0 ? Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 34, ahci | (1 << 8) | 1, 0) : 0;
        // the harness's slow test disk (serial m12slow..., QEMU-throttled: build/m12vm.py
        // disk4.img), if there is one: queued vectors there must be seen several at once
        int slowUnit = -1;
        int vecSlow = 0;
        u = 0;
        while (u < units && slowUnit < 0)
        {
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 35, ahci | (u << 8) | 31, 0) == 1)
                slowUnit = u;
            u = u + 1;
        }
        if (slowUnit >= 0)
            vecSlow = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 34, ahci | (slowUnit << 8) | 1, 0);
        else
            Console.WriteLine("ahci: no slow test disk (serial m12slow...): several queued commands at once are reported, not required");
        int fsOk3 = AhciFsRoundTrip();
        // ports found without a signature (FIS receive off: a firmware - OVMF -
        // had reset the HBA), an ATA disk once started / dropped (STATS 20, 21)
        Console.WriteLine("ahci: ports found without a signature: {0} disks once started, {1} dropped",
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 37, ahci | 20, 0),
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 37, ahci | 21, 0));
        if (hookBad != 0)
            TestVerdict.Fail("ahci: a disk that is not a test disk: the writing hook {0} was not refused", hookBad);
        else if (r == 2)
            TestVerdict.Fail("ahci: no sector past the end reachable (cases 5 - 7 not run)");
        else if (r != 0 || fsOk != 0)
            TestVerdict.Fail("ahci: recovery case/step {0}, file round trip {1}", r, fsOk);
        else if (crash != 0 || fsOk2 != 0 || drv1 <= 0 || drv1 == drv0)
            TestVerdict.Fail("ahci: driver crash step {0}, file round trip {1}, driver pid {2}", crash, fsOk2, drv1);
        else if (crash2 != 0 || drv2 <= 0 || drv2 == drv1)
            TestVerdict.Fail("ahci: driver death in a recovery, step {0}, driver pid {1}", crash2, drv2);
        else if (kind != 0 && irqs <= 0)
            TestVerdict.Fail("ahci: no interrupt of the new driver arrived (messages: {0})", irqs);
        else if (mark0 != 0 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, target, 0) != 0)
            TestVerdict.Fail("ahci: sectors at unaligned places not read back as written");
        else if (unitBad != 0)
            TestVerdict.Fail("ahci: disk (unit) {0}: step {1} (1 not ready, recovery case/step, 3 its sectors not read back)", unitBad, unitStep);
        else if (offline1 != 0 || offline0 != 0 || fsOk3 != 0)
            TestVerdict.Fail("ahci: one disk offline, the other must go on: unit 1 offline step {0}, unit 0 offline step {1}, file round trip {2}", offline1, offline0, fsOk3);
        else if (vecQ != 0 || vecS != 0 || vecU != 0)
            TestVerdict.Fail("ahci: vectors: queued (NCQ) step {0}, not queued step {1}, unit 1 queued step {2}", vecQ, vecS, vecU);
        else if (vecSlow != 0)
            TestVerdict.Fail("ahci: vectors on the slow test disk (unit {0}): step {1} (42 = never several queued commands in the disk at once)", slowUnit, vecSlow);
        else if (AhciTimes() != 0)
            TestVerdict.Fail("ahci: time limits: a hang took {0} ms, one a COMRESET ends {1} ms", hangMs, resetMs);
        else if (readOnly != 0)
            TestVerdict.Pass($"ahci ({units} disks, {readOnly} of them not test disks: only read, nothing written on those - the write cases, the unaligned sectors, the vectors and the units' independence need test disks; a hang: {hangMs} ms then offline, one a COMRESET ends: {resetMs} ms; port recovery, the read cases; the driver process killed (on a request; in its recovery) -> one EIO, a new one, same disk, its messages arrive; the file system works after each)");
        else
            TestVerdict.Pass("ahci ({2} disks: each recovered and written on its own, each offline while the other goes on; vectors of up to 32 ranges, queued (NCQ) and not, on each: written, read back, refused ones write nothing, one the disk refuses is EIO and recovered, queued ones issued as FPDMA and all completed, the most held at once reset per test, <= 1 for one command, never past a wave (several at once: required on the slow test disk when there is one - QEMU-throttled, serial m12slow - and elsewhere reported, QEMU completes them before the driver looks); sectors at unaligned places read back, neighbours untouched; a hang: {0} ms then offline, one a COMRESET ends: {1} ms, the same driver both times; port recovery, 9 cases: start ok; start failed -> restart; restart failed -> COMRESET; all failed -> offline + EIO, up again; a real read error -> EIO, next read ok; a real write error + failed recovery -> offline, EIO, up again; engines that do not stop -> no COMRESET, offline; a wait past its time fails; no time to recover -> the next request does; the driver process killed (on a request; in its recovery) -> one EIO, a new one, same disk, its messages arrive; the file system works after each)", hangMs, resetMs, units);
    }

    private static int hangMs, resetMs;
    private static int target;                   // `test ahci` / `test nvme`: the disk server's id << 16, 0 = the volume's

    // What comes next, on the screen before it starts (the cursor is read: that
    // waits for DRV/FB.ELF) - should the machine stop in it, a photo says where
    // (`test ahci` hung on a real computer, its last line the one before).
    private static void AhciStep(string what)
    {
        Console.Write("ahci: next: ");
        Console.WriteLine(what);
        Console.GetCursorPosition(out int _, out int _);
    }

    // C - 0 = both hangs ended as they must (with 400 ms to spare for the
    // machine: the server measures), and the file system works after each
    private static int AhciTimes()
    {
        int bad = 0;
        // in `test all` the limits are shorter while the hang is on, by name the
        // real ones (DiskTimes.HangDiv)
        int div = inRun ? DiskTimes.HangDiv : 1;
        int brief = inRun ? DiskTimes.HangShort : 0;
        AhciStep(inRun ? "a command that hangs until a COMRESET (1 s)" : "a command that hangs until a COMRESET (4 s)");
        resetMs = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 19, target | brief | 2, 0);
        int want = (DiskTimes.CommandMs + DiskTimes.RestartMs) / div;
        if (resetMs < want - 50 || resetMs > want + 400 || AhciFsRoundTrip() != 0)
            bad = 1;
        AhciStep(inRun ? "a command that hangs for good (2 s)" : "a command that hangs for good (8 s)");
        hangMs = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 19, target | brief | 1, 0);
        want = DiskTimes.RequestMs / div;
        if (hangMs < want - 50 || hangMs > want + 400 || AhciFsRoundTrip() != 0)
            bad = 1;
        return bad;
    }

    // the listed AHCI function that has a driver, -1 none
    private static int AhciDevice()
    {
        int n = Dev.Info(0, 9, 0);
        int d = 0;
        while (d < n)
        {
            if (Dev.Info(d, 10, 0) == 0x010601 && Dev.Info(d, 2, 0) > 0)
                return d;
            d = d + 1;
        }
        return -1;
    }

    // a small file written and read back: 0 or the failed step
    private static int AhciFsRoundTrip()
    {
        nint path = Sys.StrPtr("/VAR/TMP/AHCIREC.TMP");
        Sys.Unlink(path);
        int fd = Sys.OpenPtr(path, 6);                      // create, read/write
        if (fd < 0)
            return 1;
        nint buf = Heap.Alloc(512);
        int i = 0;
        while (i < 512)
        {
            FsMem.WriteU8(buf + i, (i * 7 + 3) & 255);
            i = i + 1;
        }
        int w = Sys.FWrite(fd, buf, 512);
        Sys.Close(fd);
        if (w != 512)
            return 2;
        fd = Sys.OpenPtr(path, 0);
        if (fd < 0)
            return 3;
        nint back = Heap.Alloc(512);
        int n = Sys.Read(fd, back, 512);
        Sys.Close(fd);
        Sys.Unlink(path);
        if (n != 512)
            return 4;
        i = 0;
        while (i < 512)
        {
            if (FsMem.ReadU8(back + i) != ((i * 7 + 3) & 255))
                return 5;
            i = i + 1;
        }
        return 0;
    }
}
