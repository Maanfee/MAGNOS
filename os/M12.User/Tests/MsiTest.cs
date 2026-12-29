namespace M12.User;

/// <summary>
/// `test msi` (CAP_SYS_ADMIN from the runner): PCI Express configuration space
/// (ECAM, Core/PciConfig.cs) and message-signaled interrupts (MSI / MSI-X:
/// Core/PCI.cs DEV_MSI_BIND, X64/SMP/MSI.cs) on QEMU's q35 board.
///   A  ECAM: 4096 bytes a function, the device's identity and an EXTENDED
///      capability (offset 0x100, which the ports 0xCF8 / 0xCFC cannot reach);
///      the drivers in use have messages of their own: the xHCI controller
///      (MSI-X), the AHCI controller (MSI), and interrupts came in on them
///   B  refusals: not the owner (EPERM), a device without messages (ENODEV),
///      no such message, memory decoding off (EINVAL), a line - retired, ENOSYS
///      (no line is used)
///   C  the MSI-X table is the kernel's: a process that reads it through its
///      own mapping of the BAR dies (SIGSEGV)
///   D  end to end on QEMU's e1000e (a PCI Express device behind a root port,
///      driven by nobody): three messages - three vectors, three notification
///      bits, CPUs in turn - each raised by its own cause (two receive queues,
///      "other"), 20 rounds each: exactly its own bit, every time
///   E  release and exit: the vectors are free again, MSI-X is off in the device
///   F  the timed NotifyWait: no event, 0 after its time
///   G  a vector is not reused while an old message of it may still arrive:
///      one is raised and, before its CPU can run its handler (one syscall),
///      its device is switched off and a second device asks for a vector with
///      only that one allowed - EAGAIN; the old message then reaches nobody
///      (a stray); the second device gets the same vector afterwards, with no
///      event pending, and its own message arrives on it. Then with the CPU
///      taking no interrupt for 120 ms (the old message pending all that time):
///      EAGAIN throughout - the wait is for that CPU's answer, not for a time
///   H  a message the device does not take (injected, DEV_INFO 31): EIO, MSI-X
///      off again, no vector kept - and its line (INTx) stays off, as always;
///      with another message bound that message works
///   I  the first message of a device whose capability a firmware left on, with a
///      live entry of its own (DEV_INFO 33; shown to be live: its message arrives):
///      after the first bind it sends nothing, every entry but the bound one is
///      masked; a second bind leaves the first alone. And DEV_COMMAND switches
///      such messages off before it gives bus mastering
///   J  messages that are not confirmed off (injected, DEV_INFO 34) after one was
///      not taken: INTx off, no bus mastering (EIO); once they are off bus
///      mastering is given (INTx still off). The entry not confirmed masked
///      either: its vector is lost
/// On a board without ECAM (M12_MACHINE=pc) A checks the port access's 256
/// bytes; without an e1000e C - E are not run, and (a real computer) the
/// drivers' messages may be MSI or MSI-X, the AHCI controller absent.
/// </summary>
public static partial class Test
{
    private const int E1000eId = 0x10D38086;
    private const int E8Icr = 0xC0, E8Ics = 0xC8, E8Ims = 0xD0, E8Imc = 0xD8, E8Eiac = 0xDC, E8Ivar = 0xE4;
    private const int IcrRxq0 = 1 << 20, IcrRxq1 = 1 << 21, IcrOther = 1 << 24;

    private static int MsiBindCall(int d, int i)
    {
        return Dev.MsiBind(d, i);
    }

    // the first listed, driven function of class code cls, -1 none
    private static int DrivenOf(int cls)
    {
        int n = Dev.Info(0, 9, 0);
        int d = 0;
        while (d < n)
        {
            if (Dev.Info(d, 10, 0) == cls && Dev.Info(d, 2, 0) > 0)
                return d;
            d = d + 1;
        }
        return -1;
    }

    // the dword at off of device d's configuration space (DEV_INFO 28)
    private static int Cfg32(int d, int off)
    {
        return Dev.Info(d, 28, off);
    }

    // DrivenOf, the one whose messages came in most often (a computer may
    // have several USB controllers, one without a device)
    private static int BusiestOf(int cls)
    {
        int best = -1;
        int n = Dev.Info(0, 9, 0);
        int d = 0;
        while (d < n)
        {
            if (Dev.Info(d, 10, 0) == cls && Dev.Info(d, 2, 0) > 0
                && (best < 0 || Dev.Info(d, 27, 0) > Dev.Info(best, 27, 0)))
                best = d;
            d = d + 1;
        }
        return best;
    }

    // the offset of capability id of device d, 0 none
    private static int CapOf(int d, int id)
    {
        int p = Cfg32(d, 0x34) & 0xFC;
        int guard = 0;
        while (p >= 0x40 && guard < 48)
        {
            int w = Cfg32(d, p);
            if ((w & 0xFF) == id)
                return p;
            p = (w >> 8) & 0xFC;
            guard = guard + 1;
        }
        return 0;
    }

    private static void RunMsiTest()
    {
        PxBegin();
        int me = Sys.GetPid();
        int ecam = Dev.Info(0, 21, 0) == 4096 ? 1 : 0;
        // a free e1000e (the network driver owns one: the
        // harness gives QEMU a third for it)
        int e = SecondE1000e(-1);

        // A - configuration space
        if (ecam != 0)
        {
            PxEq(1, Dev.Info(0, 22, 0) != 0 || Dev.Info(0, 22, 1) != 0 ? 1 : 0, 1);
            PxEq(2, Dev.Info(0, 22, 2), 0);
            PxEq(3, Dev.Info(0, 22, 3) > 0 ? 1 : 0, 1);
        }
        else
        {
            PxEq(4, Dev.Info(0, 21, 0), 256);
            PxEq(5, Cfg32(0, 256), -1);
        }
        PxEq(6, Cfg32(0, 0), Dev.Info(0, 1, 0));
        PxEq(7, Cfg32(0, 4096), -1);
        PxEq(8, Dev.Call(M12.Abi.SyscallABI.DEV_CFG_READ, 0, 0x100, 4, 0), -1);   // the manager's alone
        PxEq(9, Sys.Errno(), 1);
        if (ecam != 0 && e >= 0)
        {
            // the e1000e's first extended capability: AER (id 1), version 1 or 2
            int x = Cfg32(e, 0x100);
            PxEq(10, x & 0xFFFF, 0x0001);
            PxEq(11, ((x >> 16) & 0xF) >= 1 ? 1 : 0, 1);
            PxEq(12, Dev.Info(e, 0, 0) >= 0x100 ? 1 : 0, 1);       // behind the root port: not bus 0
        }

        // ... and the drivers' own messages
        int usb = BusiestOf(0x0C0330);
        int ahci = BusiestOf(0x010601);
        int xKind = usb >= 0 ? Dev.Info(usb, 23, 0) : -1;
        int aKind = ahci >= 0 ? Dev.Info(ahci, 23, 0) : -1;
        // with the harness's cards every controller is known; a real one has
        // MSI or MSI-X (Intel's chipset xHCI: MSI only), an AHCI controller or none
        int lab = e >= 0 ? 1 : 0;
        PxEq(13, usb >= 0 && (ahci >= 0 || lab == 0) ? 1 : 0, 1);
        PxEq(14, lab == 0 && xKind == 1 ? 2 : xKind, 2);
        int xVec = Dev.Info(usb, 25, 0);
        PxEq(15, xVec >= 0x40 && xVec < 0x80 ? 1 : 0, 1);
        PxEq(16, Dev.Info(usb, 27, 0) > 0 ? 1 : 0, 1);             // keys were typed
        // each controller with a disk (SYS_FAT_CRASH 11, the disk server in bits 16 and
        // up: ready) - the volume's or a second disk: its messages came in
        int ahciDisk = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, M12.Abi.SyscallABI.SVC_DISK << 16, 0);
        int nvmeDisk = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, M12.Abi.SyscallABI.SVC_NVME_DISK << 16, 0);
        if (aKind == 1 || (lab == 0 && aKind == 2))
        {
            int aVec = Dev.Info(ahci, 25, 0);
            PxEq(17, aVec >= 0x40 && aVec < 0x80 && aVec != xVec ? 1 : 0, 1);
            if (ahciDisk == 1)
                PxEq(18, Dev.Info(ahci, 27, 0) > 0 ? 1 : 0, 1);
        }
        if (lab != 0)
            PxEq(19, aKind, 1);
        else if (ahci >= 0)
            PxEq(19, aKind == 1 || aKind == 2 ? 1 : 0, 1);
        // the NVMe controller (the harness's M12_DISK=nvme): its own MSI-X vector
        int nvme = DrivenOf(0x010802);
        if (nvmeDisk == 1)
        {
            PxEq(229, nvme >= 0 ? Dev.Info(nvme, 23, 0) : -1, 2);
            int nVec = nvme >= 0 ? Dev.Info(nvme, 25, 0) : -1;
            PxEq(230, nVec >= 0x40 && nVec < 0x80 && nVec != xVec ? 1 : 0, 1);
            PxEq(231, nvme >= 0 && Dev.Info(nvme, 27, 0) > 0 ? 1 : 0, 1);
        }

        // F - the timed wait (nothing is bound to this process)
        long t0 = Sys.Uptime();
        int got = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, 60 << 8, 0, 0);
        int dt = (int)(Sys.Uptime() - t0);
        PxEq(20, got, 0);
        PxEq(21, dt >= 59 && dt < 1000 ? 1 : 0, 1);

        // B - refusals
        PxEq(30, MsiBindCall(usb, 0), -1);
        PxEq(31, Sys.Errno(), 1);                                  // EPERM: the driver's
        int plain = FreePlain();
        if (plain >= 0)
        {
            PxEq(32, Dev.Info(plain, 23, 0), 0);
            PxEq(33, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, plain, me), 0);
            PxEq(34, MsiBindCall(plain, 0), -1);
            PxEq(35, Sys.Errno(), M12.Abi.SyscallABI.ENODEV);
            PxEq(36, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, plain, 0), 0);
        }
        int strays0 = IrqInfo(14, 0);
        if (e >= 0 && Dev.Info(e, 2, 0) < 0)
        {
            MsiTableChecks(e);
            MsiEndToEnd(e, strays0);
            MsiUndoChecks(e);
            MsiFirmwareChecks(e);
            MsiOffChecks(e);
            int e2 = SecondE1000e(e);
            PxEq(100, e2 >= 0 ? 1 : 0, 1);
            if (e2 >= 0)
                MsiReuseChecks(e, e2);
        }
        PxEq(91, IrqInfo(17, 0), 0);                               // no vector was lost
        PxEq(90, IrqInfo(8, 0), 0);                                // no nested KLock anywhere
        if (pxBad != 0)
            TestVerdict.Fail("msi: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
        else if (e >= 0)
            TestVerdict.Pass("msi (ECAM, extended capabilities; xHCI on MSI-X, AHCI on MSI; e1000e: 3 messages - own vectors, bits, CPUs, 20 rounds each; the table is the kernel's; freed on release and exit; a vector not reused before its old message is ruled out, 10 rounds; a message not taken: off again, its line too (never used); a firmware's live MSI-X entry silenced by the first bind; messages not confirmed off: no bus mastering, the vector lost; timed wait; {0} checks)", pxChecks);
        else
            TestVerdict.Pass("msi (no e1000e: xHCI on {0}, AHCI {1} - 0 none, 1 MSI, 2 MSI-X; refusals; timed wait; {2} checks)", xKind, aKind < 0 ? 0 : aKind, pxChecks);
    }

    private static int SecondE1000e(int first)
    {
        int n = Dev.Info(0, 9, 0);
        int k = 0;
        while (k < n)
        {
            if (k != first && Dev.Info(k, 1, 0) == E1000eId && Dev.Info(k, 2, 0) < 0)
                return k;
            k = k + 1;
        }
        return -1;
    }

    // an e1000e taken and ready for messages: its registers' address
    private static nint TakeE1000e(int e)
    {
        if (DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, Sys.GetPid()) != 0)
            return 0;
        if ((DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6) & 6) != 6)
            return 0;
        nint regs = DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, 0);
        if (regs <= 0)
            return 0;
        Sys.MmioWrite32(regs + E8Imc, -1);
        Sys.MmioWrite32(regs + E8Icr, -1);
        Sys.MmioWrite32(regs + E8Ivar, 0x8 | (0x9 << 4) | (0xA << 16));
        Sys.MmioWrite32(regs + E8Eiac, IcrRxq0 | IcrRxq1 | IcrOther);
        return regs;
    }

    private static int Drain(int ms)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, ms << 8, 0, 0);
    }

    // G
    private static void MsiReuseChecks(int e, int e2)
    {
        nint regs = TakeE1000e(e);
        nint regs2 = TakeE1000e(e2);
        PxEq(101, regs > 0 && regs2 > 0 ? 1 : 0, 1);
        if (regs <= 0 || regs2 <= 0)
            return;
        int round = 0;
        while (round < 10)
        {
            int b = MsiBindCall(e, 0);
            PxEq(102, b > 0 ? 1 : 0, 1);
            int v = Dev.Info(e, 25, 0);
            int strays = IrqInfo(14, 0);
            Drain(1);
            PxEq(103, Dev.Info(e, 30, e2), -1);                    // raised, switched off, asked for: not now
            PxEq(104, Sys.Errno(), M12.Abi.SyscallABI.EAGAIN);
            PxEq(105, Dev.Info(e2, 25, 0), -1);
            PxEq(106, Drain(30), 0);                               // the old message reaches nobody
            PxEq(107, IrqInfo(14, 0), strays + 1);                 // (it did arrive)
            int b2 = MsiBindCall(e2, 0);                           // (tried again until it is safe)
            PxEq(108, b2 > 0 ? 1 : 0, 1);
            PxEq(109, Dev.Info(e2, 25, 0), v);                     // the same vector
            PxEq(110, Drain(30), 0);
            PxEq(111, Dev.Info(e2, 27, 0), 0);
            PxEq(112, RaiseAndWait(regs2, IcrRxq0, b2), 1);        // and its own message arrives on it
            PxEq(113, Dev.Info(e, 30, -1), 0);                     // any vector again
            PxEq(114, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e2, 0), 0);
            regs2 = TakeE1000e(e2);
            PxEq(115, regs2 > 0 ? 1 : 0, 1);
            if (regs2 <= 0)
                return;
            round = round + 1;
        }
        MsiDeafChecks(e, e2);
        PxEq(116, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(117, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e2, 0), 0);
        // every retired vector comes free again (its CPU answered)
        int w = 0;
        while (IrqInfo(16, 0) != 0 && w < 100)
        {
            Sys.Sleep(10);
            w = w + 1;
        }
        PxEq(118, IrqInfo(16, 0), 0);
    }

    // G, the pending message: its CPU (not the boot CPU: posted work runs on the
    // others) takes no interrupt for 120 ms
    private static void MsiDeafChecks(int e, int e2)
    {
        int b = 0;
        int tries = 0;
        while (tries < 16)
        {
            b = MsiBindCall(e, 0);
            if (b > 0 && Dev.Info(e, 26, 0) > 0)
                break;
            DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0);
            TakeE1000e(e);
            tries = tries + 1;
        }
        PxEq(150, b > 0 && Dev.Info(e, 26, 0) > 0 ? 1 : 0, 1);
        int v = Dev.Info(e, 25, 0);
        int target = Dev.Info(e, 26, 0);
        int strays = IrqInfo(14, 0);
        Drain(1);
        // asked for by a helper: a CPU cannot be asked by a process that runs on it
        // (on 2 CPUs this test may well); then asleep, so that CPU goes idle
        int posted = 0;
        int w = 0;
        while (posted == 0 && w < 100)
        {
            int h = Sys.Fork();
            if (h == 0)
                Sys.ExitStatus(Dev.Info(e, 32, 120) == 1 ? 7 : 8);
            if (PxWaitStatus(h) == 7)
                posted = 1;
            else
                Sys.Sleep(2);
            w = w + 1;
        }
        PxEq(151, posted, 1);
        w = 0;
        while (Dev.Info(e, 32, 0) != target + 1 && w < 300)
        {
            Sys.Sleep(1);
            w = w + 1;
        }
        PxEq(152, Dev.Info(e, 32, 0), target + 1);
        long t0 = Sys.Uptime();
        PxEq(153, Dev.Info(e, 30, e2), -1);
        // well past the 10 ms, the CPU still deaf: never
        int refused = 0;
        int got = 0;
        while (Dev.Info(e, 32, 0) == target + 1 && got == 0)
        {
            int r = Dev.Call(M12.Abi.SyscallABI.DEV_MSI_BIND, e2, 0, 0, 0);
            if (r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EAGAIN)
            {
                if (Sys.Uptime() - t0 > 30)
                    refused = refused + 1;
            }
            else if (Dev.Info(e, 32, 0) == target + 1)
                got = 1;                                           // a vector while its old message is pending
            Sys.Sleep(2);
        }
        PxEq(154, got, 0);
        PxEq(155, refused > 5 ? 1 : 0, 1);
        int b2 = MsiBindCall(e2, 0);                               // it answers: the vector is free
        PxEq(156, b2 > 0 ? 1 : 0, 1);
        PxEq(157, Dev.Info(e2, 25, 0), v);
        PxEq(158, Drain(50), 0);                                   // the old message: to nobody
        PxEq(159, IrqInfo(14, 0), strays + 1);
        PxEq(160, Dev.Info(e, 30, -1), 0);
    }

    private const int CmdIntxOffBit = 0x400;

    // H
    private static void MsiUndoChecks(int e)
    {
        int cap = CapOf(e, 0x11);
        int used = IrqInfo(13, 0);
        nint regs = TakeE1000e(e);
        PxEq(120, regs > 0 ? 1 : 0, 1);
        if (regs <= 0)
            return;
        // INTx off (always: never used), the message not taken: EIO, MSI-X off,
        // no vector kept - and its line still off
        PxEq(121, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);
        Dev.Info(e, 31, 1);
        PxEq(122, MsiBindCall(e, 0), -1);
        PxEq(123, Sys.Errno(), 5);                                 // EIO
        PxEq(124, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);
        PxEq(125, (Cfg32(e, cap) >> 31) & 1, 0);
        PxEq(126, IrqInfo(13, 0), used);
        PxEq(127, DevCall(M12.Abi.SyscallABI.DEV_IRQ_BIND, e, 0), -1);   // no line to fall back on
        PxEq(128, Sys.Errno(), 38);                                // ENOSYS
        PxEq(131, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        // INTx off before: still off
        regs = TakeE1000e(e);
        DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6 | CmdIntxOffBit);
        Dev.Info(e, 31, 1);
        PxEq(132, MsiBindCall(e, 0), -1);
        PxEq(133, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);
        // another message bound: INTx stays off, MSI-X on, that message works
        DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6);
        int b0 = MsiBindCall(e, 0);
        PxEq(134, b0 > 0 ? 1 : 0, 1);
        Dev.Info(e, 31, 1);
        PxEq(135, MsiBindCall(e, 1), -1);
        PxEq(136, Sys.Errno(), 5);
        PxEq(137, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);
        PxEq(138, (Cfg32(e, cap) >> 31) & 1, 1);
        PxEq(139, Dev.Info(e, 25, 1), -1);
        Drain(1);
        PxEq(140, RaiseAndWait(regs, IcrRxq0, b0), 1);
        Sys.MmioWrite32(regs + E8Ims, IcrRxq1);                    // the one not taken is masked: nothing
        Sys.MmioWrite32(regs + E8Ics, IcrRxq1);
        PxEq(141, Drain(50), 0);
        int b1 = MsiBindCall(e, 1);                                // taken this time
        PxEq(142, b1 > 0 && b1 != b0 ? 1 : 0, 1);
        Drain(5);
        PxEq(143, RaiseAndWait(regs, IcrRxq1, b1), 1);
        PxEq(144, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(145, IrqInfo(13, 0), used);
    }

    // I
    private static void MsiFirmwareChecks(int e)
    {
        int cap = CapOf(e, 0x11);
        nint regs = TakeE1000e(e);
        PxEq(170, regs > 0 ? 1 : 0, 1);
        if (regs <= 0)
            return;
        int stale = Dev.Info(e, 33, 1);
        PxEq(171, stale >= 0x40 ? 1 : 0, 1);
        PxEq(172, (Cfg32(e, cap) >> 30) & 3, 2);                   // on, the function not masked
        // it is live: its cause (receive queue 1) sends the old message - a stray
        int s0 = IrqInfo(14, 0);
        Sys.MmioWrite32(regs + E8Ims, IcrRxq1);
        Sys.MmioWrite32(regs + E8Ics, IcrRxq1);
        Sys.Sleep(30);
        int s1 = IrqInfo(14, 0);
        PxEq(173, s1 > s0 ? 1 : 0, 1);
        int b0 = MsiBindCall(e, 0);
        PxEq(174, b0 > 0 ? 1 : 0, 1);
        PxEq(175, Dev.Info(e, 25, 0) != stale ? 1 : 0, 1);
        PxEq(176, (Cfg32(e, cap) >> 30) & 3, 2);
        int i = 0;
        int masked = 0;
        while (i < 5)
        {
            if ((Dev.Info(e, 35, i) & 1) != 0)
                masked = masked + 1;
            i = i + 1;
        }
        PxEq(177, masked, 4);                                      // all but the bound one
        PxEq(178, Dev.Info(e, 35, 0) & 1, 0);
        Drain(5);
        s1 = IrqInfo(14, 0);
        Sys.MmioWrite32(regs + E8Ims, IcrRxq1);
        Sys.MmioWrite32(regs + E8Ics, IcrRxq1);
        Sys.Sleep(30);
        PxEq(179, IrqInfo(14, 0), s1);                             // nothing of the old entry
        PxEq(180, Drain(1), 0);
        PxEq(181, RaiseAndWait(regs, IcrRxq0, b0), 1);
        // the second message: its own entry only
        int b1 = MsiBindCall(e, 1);
        PxEq(182, b1 > 0 && b1 != b0 ? 1 : 0, 1);
        PxEq(183, Dev.Info(e, 35, 0) & 1, 0);
        PxEq(184, Dev.Info(e, 35, 1) & 1, 0);
        PxEq(185, Dev.Info(e, 35, 2) & 1, 1);
        Drain(10);                                                 // (what was pending in the masked entry is its own now)
        PxEq(186, RaiseAndWait(regs, IcrRxq1, b1), 1);
        PxEq(187, RaiseAndWait(regs, IcrRxq0, b0), 1);
        PxEq(188, IrqInfo(14, 0), s1);
        PxEq(189, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        // bus mastering only with such messages off
        regs = TakeE1000e(e);
        stale = Dev.Info(e, 33, 1);
        PxEq(190, (Cfg32(e, cap) >> 31) & 1, 1);
        PxEq(191, DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6) & 6, 6);
        PxEq(192, (Cfg32(e, cap) >> 31) & 1, 0);
        PxEq(193, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
    }

    // J
    private static void MsiOffChecks(int e)
    {
        int used = IrqInfo(13, 0);
        int lost = IrqInfo(17, 0);
        nint regs = TakeE1000e(e);
        PxEq(200, regs > 0 ? 1 : 0, 1);
        if (regs <= 0)
            return;
        PxEq(201, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);
        Dev.Info(e, 31, 1);                                        // the message is not taken ...
        Dev.Info(e, 34, 1);                                        // ... and "off" is not confirmed
        PxEq(202, MsiBindCall(e, 0), -1);
        PxEq(203, Sys.Errno(), 5);
        PxEq(204, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);     // fail closed
        PxEq(205, IrqInfo(13, 0), used);
        PxEq(206, IrqInfo(17, 0), lost);                           // its entry is confirmed masked: not lost
        Dev.Info(e, 34, 1);
        PxEq(209, DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6), -1);
        PxEq(210, Sys.Errno(), 5);
        PxEq(211, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);
        // confirmed now: bus mastering is given - and INTx stays off
        PxEq(212, DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6) & (6 | CmdIntxOffBit), 6 | CmdIntxOffBit);
        PxEq(216, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        // the entry not confirmed masked either: the vector is lost, not reused
        regs = TakeE1000e(e);
        Dev.Info(e, 31, 1);
        Dev.Info(e, 34, 257);
        PxEq(217, MsiBindCall(e, 0), -1);
        PxEq(218, IrqInfo(17, 0), lost + 1);
        Sys.Sleep(50);
        IrqInfo(16, 0);                                            // (its steps would be due)
        PxEq(219, IrqInfo(17, 0), lost + 1);
        PxEq(220, Cfg32(e, 4) & CmdIntxOffBit, CmdIntxOffBit);
        PxEq(221, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(222, IrqInfo(17, 0), lost + 1);
        // the test knows the device is off: the vector goes back (retired first)
        PxEq(223, Dev.Info(e, 36, 0), lost + 1);
        PxEq(224, IrqInfo(17, 0), 0);
        // and the device is as good as new
        regs = TakeE1000e(e);
        PxEq(225, regs > 0 ? 1 : 0, 1);
        int b0 = MsiBindCall(e, 0);
        PxEq(226, b0 > 0 ? 1 : 0, 1);
        PxEq(227, RaiseAndWait(regs, IcrRxq0, b0), 1);
        PxEq(228, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        Dev.Info(e, 34, 0);
        Dev.Info(e, 31, 0);
    }

    // a free device without messages, safe to claim and release (its decoding is
    // switched off then): the chipset's SMBus controller (class 0C0500 - ICH9 on q35),
    // which nothing uses. (It was the 82540EM, the e1000 - not in the machine any more:
    // INTx only, and no line is used.) -1 none: the checks are skipped
    private static int FreePlain()
    {
        int n = Dev.Info(0, 9, 0);
        int k = 0;
        while (k < n)
        {
            if (Dev.Info(k, 10, 0) == 0x0C0500 && Dev.Info(k, 2, 0) < 0 && Dev.Info(k, 23, 0) == 0)
                return k;
            k = k + 1;
        }
        return -1;
    }

    // C - a child takes the e1000e, maps the BAR of the MSI-X table, reads a
    // register of it that is not the table's page (if any) and then the table:
    // it dies there. Its messages go with it.
    private static void MsiTableChecks(int e)
    {
        int cap = CapOf(e, 0x11);
        PxEq(40, cap != 0 ? 1 : 0, 1);
        int bir = Cfg32(e, cap + 4) & 7;
        int off = Cfg32(e, cap + 4) & ~7;
        int used = IrqInfo(13, 0);
        int c = Sys.Fork();
        if (c == 0)
        {
            if (DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, Sys.GetPid()) != 0)
                Sys.ExitStatus(1);
            DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6);
            nint bar = DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, bir);
            if (bar <= 0)
                Sys.ExitStatus(2);
            if (MsiBindCall(e, 0) <= 0)
                Sys.ExitStatus(3);
            Sys.MmioRead32(bar + off);
            Sys.ExitStatus(4);                                     // it read the table
        }
        PxEq(41, PxWaitStatus(c), 139);                            // SIGSEGV
        PxEq(42, IrqInfo(13, 0), used);                            // its vector is free again
        PxEq(43, Dev.Info(e, 2, 0), -1);
        PxEq(44, (Cfg32(e, cap) >> 31) & 1, 0);                    // MSI-X off in the device
    }

    // one cause, its message: 1 iff the wait returned exactly bit b. QEMU sends a
    // second, throttled message (EITR, ~128 us later) for each cause: what
    // arrives in the next 3 ms may be b alone, never another bit.
    private static int RaiseAndWait(nint regs, int cause, int b)
    {
        Sys.MmioWrite32(regs + E8Ims, cause);                      // (the device masks it and clears it as it is sent: EIAC)
        Sys.MmioWrite32(regs + E8Ics, cause);
        int got = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, 500 << 8, 0, 0);
        int late = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, 3 << 8, 0, 0);
        return got == b && (late == 0 || late == b) ? 1 : 0;
    }

    private static void MsiEndToEnd(int e, int strays0)
    {
        int me = Sys.GetPid();
        int used = IrqInfo(13, 0);
        PxEq(50, DevCall(M12.Abi.SyscallABI.DEV_ASSIGN, e, me), 0);
        PxEq(51, Dev.Info(e, 23, 0), 2);
        PxEq(52, Dev.Info(e, 24, 0), 5);                           // QEMU's e1000e: 5 messages
        DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 0);
        PxEq(53, MsiBindCall(e, 0), -1);                           // memory decoding off
        PxEq(54, Sys.Errno(), M12.Abi.SyscallABI.EINVAL);
        PxEq(55, DevCall(M12.Abi.SyscallABI.DEV_COMMAND, e, 6) & 6, 6);
        nint regs = DevAddr(M12.Abi.SyscallABI.DEV_MAP_BAR, e, 0);
        PxEq(56, regs > 0 ? 1 : 0, 1);
        PxEq(57, MsiBindCall(e, 5), -1);                           // no such message
        PxEq(58, Sys.Errno(), M12.Abi.SyscallABI.EINVAL);
        PxEq(59, MsiBindCall(e, -1), -1);
        int b0 = MsiBindCall(e, 0);
        int b1 = MsiBindCall(e, 1);
        int b2 = MsiBindCall(e, 2);
        PxEq(60, b0 > 0 && b1 > 0 && b2 > 0 ? 1 : 0, 1);
        PxEq(61, (b0 & b1) | (b0 & b2) | (b1 & b2), 0);            // a bit each
        PxEq(62, MsiBindCall(e, 1), b1);                           // bound already
        int v0 = Dev.Info(e, 25, 0);
        int v1 = Dev.Info(e, 25, 1);
        int v2 = Dev.Info(e, 25, 2);
        PxEq(63, v0 != v1 && v1 != v2 && v0 != v2 && v0 >= 0x40 && v1 >= 0x40 && v2 >= 0x40 ? 1 : 0, 1);
        PxEq(64, IrqInfo(13, 0), used + 3);
        PxEq(65, Dev.Info(e, 25, 3), -1);
        int cpus = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 1, 0);
        PxEq(66, Dev.Info(e, 26, 0) != Dev.Info(e, 26, 1) ? 1 : 0, cpus > 1 ? 1 : 0);
        PxEq(67, DevCall(M12.Abi.SyscallABI.DEV_IRQ_BIND, e, 0), -1);   // no line: retired
        PxEq(68, Sys.Errno(), 38);                                 // ENOSYS
        if (regs <= 0 || b0 <= 0 || b1 <= 0 || b2 <= 0)
            return;

        // receive queue 0 -> message 0, queue 1 -> message 1, "other" -> message 2
        Sys.MmioWrite32(regs + E8Imc, -1);
        Sys.MmioWrite32(regs + E8Ivar, 0x8 | (0x9 << 4) | (0xA << 16));
        Sys.MmioWrite32(regs + E8Eiac, IcrRxq0 | IcrRxq1 | IcrOther);
        Sys.MmioWrite32(regs + E8Icr, -1);
        int ok0 = 0;
        int ok1 = 0;
        int ok2 = 0;
        int r = 0;
        while (r < 20)
        {
            if (RaiseAndWait(regs, IcrRxq0, b0) == 1)
                ok0 = ok0 + 1;
            if (RaiseAndWait(regs, IcrRxq1, b1) == 1)
                ok1 = ok1 + 1;
            if (RaiseAndWait(regs, IcrOther, b2) == 1)
                ok2 = ok2 + 1;
            r = r + 1;
        }
        Sys.MmioWrite32(regs + E8Imc, -1);
        Sys.MmioWrite32(regs + E8Icr, -1);
        PxEq(70, ok0, 20);
        PxEq(71, ok1, 20);
        PxEq(72, ok2, 20);
        PxEq(73, Dev.Info(e, 27, 0) >= 20 && Dev.Info(e, 27, 1) >= 20 && Dev.Info(e, 27, 2) >= 20 ? 1 : 0, 1);
        // masked in the device: nothing comes
        Sys.MmioWrite32(regs + E8Eiac, 0);
        Sys.MmioWrite32(regs + E8Ics, IcrRxq0);
        PxEq(74, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, 100 << 8, 0, 0), 0);
        Sys.MmioWrite32(regs + E8Icr, -1);

        // E - release: the vectors free, MSI-X off in the device
        int cap = CapOf(e, 0x11);
        PxEq(80, (Cfg32(e, cap) >> 31) & 1, 1);
        PxEq(81, DevCall(M12.Abi.SyscallABI.DEV_RELEASE, e, 0), 0);
        PxEq(82, IrqInfo(13, 0), used);
        PxEq(83, Dev.Info(e, 25, 0), -1);
        PxEq(84, (Cfg32(e, cap) >> 31) & 1, 0);
        PxEq(85, MsiBindCall(e, 0), -1);
        PxEq(86, Sys.Errno(), 1);
        PxEq(87, IrqInfo(14, 0), strays0);                         // no message without an owner
    }
}
