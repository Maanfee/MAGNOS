namespace M12.User;

/// <summary>
/// `test nvme` (CAP_SYS_ADMIN from the runner): the NVMe driver (DRV/NVME.ELF)
/// behind its server (SRV/NVME.ELF), on the NVMe disk: the volume's (SYS_FAT_CRASH
/// 31: the disk server BLOCK.ELF uses; the harness's M12_DISK=nvme) or a second
/// disk (the harness and build/run.sh give one) - SKIP only with no NVMe disk. The same three parts as `test ahci`, the
/// controller's way:
/// A - its recovery (Drivers/NVMe.cs: RecoverController - the one place that
/// decides it), run by the driver itself on the live disk (SYS_FAT_CRASH 17 ->
/// DiskTestOps.RECOVERY_TEST -> NVMe.RecoveryTest):
///   1 bring-up works                          -> identified, ready
///   2 a read fails (the controller's error status) -> EIO, no reset, the next read works
///   3 a write fails (an error status)          -> EIO, no reset, the next read works
///   4 a command is never completed, a reset frees it -> EIO, one reset, the next read works
///   5 ... and the controller does not get ready again -> EIO, offline, then up again
///   6 a command lost, the disable not confirmed -> EIO, offline, never re-enabled
///   7 a wait's time goes by while the process is not run -> the wait fails
///   8 a request's time is gone before its recovery -> EIO, not offline, the next request recovers
///   9 not ready in its step but within the controller's CAP.TO -> EIO, not offline; the next
///     request resumes the same enable (no new reset)
/// B - the driver's process dies on a request (SYS_FAT_CRASH 18 ->
/// DiskServer.DriverCrash): that request is EIO, the next one is served by a
/// new driver process with the same disk (it disables the controller the dead
/// one left enabled before it lets it master), and its interrupt works. Again
/// with the process dying in the middle of a reset, the controller disabled.
/// C - the time limits (Protocol/DiskTimes.cs, SYS_FAT_CRASH 19): a command
/// that is never completed costs CommandMs and the reset that frees it; with a
/// controller that does not get ready again CommandMs + ResetMs, then offline
/// - EIO from the driver itself, the same process. After each, a file is
/// written and read back through the file system.
/// A disk that is not a test disk (TestDisk: its serial number - a real computer's)
/// is only read: case 3 and part D are left out, said.
/// </summary>
public static partial class Test
{
    private static void RunNvmeTest()
    {
        if (Fsck.HaveAdmin("nvme", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        // the NVMe disk: the volume's, or a second disk (as `test ahci`)
        target = 0;
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 31, 0, 0) != M12.Abi.SyscallABI.SVC_NVME_DISK)
        {
            // a controller still starting (state word 6): each ask lets it go on -
            // asked until it serves, at most 30 s
            long t0 = Sys.Uptime();
            while (NvmeState(6) == 1 && Sys.Uptime() - t0 < 30000)
                Sys.Sleep(100);
            if (NvmeState(0) != 1)
            {
                TestVerdict.Skip("nvme: no NVMe disk (the harness and run.sh give one: the volume or a second disk)");
                return;
            }
            target = M12.Abi.SyscallABI.SVC_NVME_DISK << 16;
        }
        int d = NvmeDevice();
        int kind = d >= 0 ? Dev.Info(d, 23, 0) : 0;
        int r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 17, target, 0);
        int fsOk = AhciFsRoundTrip();
        int drv0 = d >= 0 ? Dev.Info(d, 2, 0) : 0;
        // B is not run on a controller that is slow to start (the harness's
        // M12_NVME_SLOW: state word 8 - its bring-up was put off): the new driver
        // would wait for it again, longer than the hook's call may take
        int slow = NvmeState(8) > 0 ? 1 : 0;
        if (slow != 0)
            Console.WriteLine("nvme: part B (the driver killed) not run - this controller is slow to start (M12_NVME_SLOW)");
        int crash = r == 0 && slow == 0 ? Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 18, target, 0) : 0;
        int drv1 = d >= 0 ? Dev.Info(d, 2, 0) : 0;
        int crash2 = crash == 0 && slow == 0 ? Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 18, target | 1, 0) : 0;
        int drv2 = d >= 0 ? Dev.Info(d, 2, 0) : 0;
        if (slow != 0)
        {
            drv0 = 0;                            // (not run: no new driver expected)
            drv1 = 1;
            drv2 = 2;
        }
        int fsOk2 = AhciFsRoundTrip();
        int irqs = kind != 0 ? Dev.Info(d, 27, 0) : 0;
        // D - sectors at places that cover the disk's own blocks only in part (a
        // 4 KB-block disk's 512e: read, put in, write whole), read back, the
        // neighbours untouched (SYS_FAT_CRASH 32, DiskServer.RwTest)
        int mark = IsTestDisk(target != 0 ? target : M12.Abi.SyscallABI.SVC_NVME_DISK << 16);
        if (mark == 0)
            Console.WriteLine("nvme: not a test disk (serial number m12test... / m12slow...) - only read, nothing is written on it");
        int hookBad = mark == 0 ? WriteHooksRefused(target != 0 ? target : M12.Abi.SyscallABI.SVC_NVME_DISK << 16) : 0;
        int rw = mark == 0 ? 0 : Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, target, 0);
        int bs = NvmeState(7);
        Console.WriteLine("nvme: the disk's blocks are {0} bytes", bs);
        int startedMs = NvmeState(8);
        if (startedMs > 0)
            Console.WriteLine("nvme: its controller got ready {0} ms after the bring-up began (a bring-up put off - starting)", startedMs);
        if (hookBad != 0)
            TestVerdict.Fail("nvme: not a test disk: the writing hook {0} was not refused", hookBad);
        else if (d < 0)
            TestVerdict.Fail("nvme: no NVMe function with a driver listed");
        else if (r != 0 || fsOk != 0)
            TestVerdict.Fail("nvme: recovery case/step {0}, file round trip {1}", r, fsOk);
        else if (crash != 0 || fsOk2 != 0 || drv1 <= 0 || drv1 == drv0)
            TestVerdict.Fail("nvme: driver crash step {0}, file round trip {1}, driver pid {2}", crash, fsOk2, drv1);
        else if (crash2 != 0 || drv2 <= 0 || drv2 == drv1)
            TestVerdict.Fail("nvme: driver death in a reset, step {0}, driver pid {1}", crash2, drv2);
        else if (kind == 0 || irqs <= 0)
            TestVerdict.Fail("nvme: no interrupt of the new driver arrived (kind {0}, messages {1})", kind, irqs);
        else if (rw != 0)
            TestVerdict.Fail("nvme: sectors at unaligned places (512e on {0}-byte blocks): step {1}", bs, rw);
        else if (NvmeTimes() != 0)
            TestVerdict.Fail("nvme: time limits: a lost command freed by a reset took {0} ms, one with a controller that stays down {1} ms", nvResetMs, nvHangMs);
        else if (mark == 0)
            TestVerdict.Pass("nvme (not a test disk: only read, nothing written on it - the write case and the unaligned sectors need a test disk; a lost command a reset frees: {0} ms, with the controller not ready again: {1} ms; recovery, the read cases; the driver process killed (on a request; in a reset) -> one EIO, a new one, same disk; messages {2}; the file system works after each)", nvResetMs, nvHangMs, irqs);
        else
            TestVerdict.Pass("nvme (sectors at unaligned places read back, neighbours untouched; a lost command a reset frees: {0} ms, with the controller not ready again: {1} ms, then its recovery goes on in the next request (CAP.TO not past - not offline), the same driver both times; recovery, 9 cases: bring-up; a real read / write error -> EIO, no reset, next read ok; a lost command -> one reset, next read ok; not ready again -> offline, up again; disable not confirmed -> offline, never re-enabled; a wait past its time fails; no time to recover -> the next request does; not ready within the step but within CAP.TO -> not offline, resumed; the driver process killed (on a request; in a reset) -> one EIO, a new one, same disk; messages {2}; the file system works after each)", nvResetMs, nvHangMs, irqs);
    }

    private static int nvHangMs, nvResetMs;

    // the NVMe disk's state word k (SYS_FAT_CRASH 11: the volume's server when it is
    // the NVMe disk, else SRV/NVME.ELF by its id); -1 if it does not answer
    private static int NvmeState(int k)
    {
        int svc = target != 0 ? target : (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 31, 0, 0) == M12.Abi.SyscallABI.SVC_NVME_DISK
            ? 0 : M12.Abi.SyscallABI.SVC_NVME_DISK << 16);
        if (svc == 0)
            return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, k, 0);
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, svc | k, 0);
    }

    // C - 0 = both ended as they must (400 ms to spare for the machine: the
    // server measures), and the file system works after each
    private static int NvmeTimes()
    {
        int bad = 0;
        int div = inRun ? DiskTimes.HangDiv : 1;           // as `test ahci`: shorter limits in `test all`
        int brief = inRun ? DiskTimes.HangShort : 0;
        nvResetMs = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 19, target | brief | 2, 0);
        int want = DiskTimes.CommandMs / div;
        if (nvResetMs < want - 50 || nvResetMs > want + 400 || AhciFsRoundTrip() != 0)
            bad = 1;
        nvHangMs = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 19, target | brief | 1, 0);
        want = (DiskTimes.CommandMs + DiskTimes.ResetMs) / div;
        if (nvHangMs < want - 50 || nvHangMs > want + 400 || AhciFsRoundTrip() != 0)
            bad = 1;
        return bad;
    }

    // the listed NVMe function that has a driver, -1 none
    private static int NvmeDevice()
    {
        int n = Dev.Info(0, 9, 0);
        int d = 0;
        while (d < n)
        {
            if (Dev.Info(d, 10, 0) == 0x010802 && Dev.Info(d, 2, 0) > 0)
                return d;
            d = d + 1;
        }
        return -1;
    }
}
