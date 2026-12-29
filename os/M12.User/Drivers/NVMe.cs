namespace M12.User;

/// <summary>
/// DRV/NVME.ELF, the hardware side (Drivers/NVMeDriver.cs serves it to
/// SRV/NVME.ELF, Servers/NVMeServer.cs -> DiskServer.cs): the first active
/// namespace of the first NVM Express controller (PCI class 010802).
///
/// Finding the controller: the driver is boot module 8 (SVC_NVME) and starts
/// before the PCI manager, which is a file on the disk it may serve. So it scans
/// the PCI buses itself (DEV_CFG_READ), lists the NVMe function (DEV_ADD) and
/// takes it (DEV_ASSIGN) - the kernel allows exactly that to the SVC_NVME
/// service (Core/PCI.cs IsDiskDriver / IsDiskFunction), nothing else.
///
/// The controller (NVMe 1.4): BAR0 mapped uncached. It is DISABLED before bus
/// mastering is switched on (memory decoding only meanwhile): a controller a
/// firmware - or a driver that died - left enabled still holds queues in
/// memory that is no longer theirs, and a command of theirs still in flight
/// would complete into it. Then one DMA region (DEV_DMA_ALLOC): a 64 KB data
/// buffer, the admin submission / completion queues, one I/O queue pair, a
/// PRP list page and an identify page. Enabled with 4 KB pages, 64-byte
/// submission and 16-byte completion entries; IDENTIFY CONTROLLER (the largest
/// transfer: MDTS), the active namespace list (the first namespace), IDENTIFY
/// NAMESPACE (its size; 512-byte blocks, no metadata - anything else is not
/// served); the number of queues (one pair), the I/O completion queue (on the
/// controller's interrupt) and submission queue.
///
/// One command at a time: the entry written, the submission queue's tail
/// doorbell, then the completion with this command's id and the current phase
/// tag; its head doorbell. The wait: the controller's message (MSI-X / MSI
/// vector 0, DEV_MSI_BIND - the admin queue's and the I/O queue's) - a few
/// looks, then SYS_NOTIFY_WAIT for at most WaitSliceMs at a time, so a lost
/// interrupt costs a slice, never a hang. Without one it is polled.
///
/// Commands: READ (0x02) / WRITE (0x01) with PRP1 / PRP2 (a PRP list past two
/// pages), FLUSH (0x00). A command the controller completes with an error
/// status is EIO (counted), the controller is fine. One that is not completed
/// in time - or a controller fatal status (CSTS.CFS) - is EIO and the
/// controller is reset (RecoverController, the one place for it). Never
/// retried here: the layer above sees the error.
/// </summary>
public static class NVMe
{
    // controller registers (BAR0)
    private const int RegCap = 0x00;             // 64 bits: MQES, TO, DSTRD, CSS, MPSMIN
    private const int RegVs = 0x08;
    private const int RegCc = 0x14;
    private const int RegCsts = 0x1C;
    private const int RegAqa = 0x24;
    private const int RegAsq = 0x28;             // 64 bits
    private const int RegAcq = 0x30;             // 64 bits
    private const int CcEn = 1;
    private const int CstsRdy = 1;
    private const int CstsCfs = 2;
    // CC: IOCQES 4 (16 bytes), IOSQES 6 (64 bytes), MPS 0 (4 KB), CSS 0 (NVM), AMS 0
    private const int CcValue = (4 << 20) | (6 << 16);

    // admin commands
    private const int AdmCreateSq = 0x01;
    private const int AdmCreateCq = 0x05;
    private const int AdmIdentify = 0x06;
    private const int AdmSetFeatures = 0x09;
    // NVM commands
    private const int NvmFlush = 0x00;
    private const int NvmWrite = 0x01;
    private const int NvmRead = 0x02;

    private const int Page = 4096;
    private const int QMax = 64;                 // entries per queue (or the controller's MQES + 1)

    // the DMA region: data, then the queues, the PRP list, the identify page
    private const int DataBytes = 65536;
    private const int OffAsq = 0x10000;
    private const int OffAcq = 0x11000;
    private const int OffIosq = 0x12000;
    private const int OffIocq = 0x13000;
    private const int OffPrp = 0x14000;
    private const int OffIdent = 0x15000;
    private const int DmaTotal = 0x16000;

    // The time limits: Protocol/DiskTimes.cs. One request - the command and, if
    // it fails, the recovery - ends by reqEnd (Begin), whatever the hardware
    // does: every wait here ends by stageEnd, the limit of the step it is in,
    // which is never after reqEnd. (SVC.RunTime(), compared by difference.)
    private static int reqEnd;
    private static int stageEnd;
    private const int WaitSliceMs = 100;         // one wait for the interrupt, at most

    private static int ready;                    // the namespace is served
    private static int up;                       // the controller is enabled, its queues made
    private static long sectorCount;             // in 512-byte sectors (what the layers above count in)
    private static int maxSectors = BlkDrvOps.MAX_SECTORS;
    // The namespace's own blocks: 2^blockShift sectors of 512 bytes each (0: 512-byte
    // blocks, 3: 4 KB). The layers above count in 512-byte sectors; a 4 KB namespace is
    // served as 512e: a request that covers its blocks only in part reads them, puts
    // the sectors in, writes them whole (a block write is atomic in NVMe - AWUPF is
    // at least one block - and this driver serves one request at a time).
    private static int blockShift;
    private static long blockCount;
    public static int RmwWrites;                 // writes that had to read their blocks first (512e)
    private static int nsid;
    private static nint bar;                     // the mapped BAR0 (user address, the high window: whole)
    private static int dstrd;                    // the doorbell stride: 4 << DSTRD bytes
    private static int qEntries;
    private static int timeoutMs;                // CAP.TO: the controller's own limit for RDY
    private static long dma;                     // the DMA region (user address)
    private static long dmaPhys;
    private static int irqBit;                   // the controller's message (a notification bit), 0 = polled
    private static DeviceHandle? device;
    // queue state: [0] admin, [1] I/O
    private static int sqTail0, sqTail1, cqHead0, cqHead1, phase0, phase1;
    private static int cid;                      // the last command id

    public static int Errors;                    // commands that failed since boot (an error status or no completion)
    public static int Resets;                    // controller resets (recoveries) since boot
    public static int Waits;                     // sleeps for the interrupt since boot

    public static int IsReady() { return ready; }
    public static int IsStarting() { return starting; }
    public static int StartedMs() { return startedMs; }
    public static int IsTestDisk() { return testDisk; }
    private static int testDisk;                 // 1: its serial number is a test disk's (TestDisk)

    // A controller that is not ready within the boot's request (its CAP.TO not
    // past - a real drive may take 10 - 30 s): not given up, "starting" (state
    // word 6). Every request after it goes on with the same bring-up
    // (ContinueStart: the disable / enable waits resumed, then IDENTIFY) until it
    // is ready - or CAP.TO is past: offline. BLOCK.ELF waits for a starting disk
    // (bounded). It was: not ready at the boot's end = not served in that boot.
    private static int starting;
    private static int startAt;                  // SVC.RunTime() when the bring-up began
    private static int startedMs;                // how long a bring-up that was put off took (0: none)
    // `test nvme` C (the harness's M12_NVME_SLOW): a controller whose serial number
    // reads "m12slow<ms>" behaves as one that needs <ms> to get ready after an
    // enable - once, at the boot (slowUntil; its CAP.TO taken as <ms> + 10 s)
    private static int slowMs;
    private static int slowUntil;
    // what one request lends a bring-up put off: a slow second disk holds a request
    // (BLOCK.ELF's disk search, a test) up a second, not a whole request's time
    private const int StartSliceMs = 1000;
    public static long GetSectorCount() { return sectorCount; }
    public static int BlockBytes() { return 512 << blockShift; }
    public static int MaxSectors() { return maxSectors; }

    private static int R(int reg) { return Sys.MmioRead32(bar + reg); }
    private static void W(int reg, int v) { Sys.MmioWrite32(bar + reg, v); }

    // a 64-bit register: the low half first (NVMe allows two 32-bit accesses)
    private static void W64(int reg, long v)
    {
        W(reg, (int)v);
        W(reg + 4, (int)(v >> 32));
    }

    public static void Initialize()
    {
        ready = 0;
        up = 0;
        sectorCount = 0;
        device = DeviceHandle.OpenClass(M12.Abi.SyscallABI.PCI_CLASS_NVME, "NVMe");
        if (device == null)
            return;
        // the controller is stopped (Disable) before it may master the bus
        bar = device.MapBar(0);
        if (bar == 0)
            return;
        int capLo = R(RegCap);
        int capHi = R(RegCap + 4);
        dstrd = capHi & 0xF;
        qEntries = (capLo & 0xFFFF) + 1;
        if (qEntries > QMax || qEntries < 2)
            qEntries = QMax;
        timeoutMs = ((capLo >> 24) & 0xFF) * 500;
        if (timeoutMs <= 0)
            timeoutMs = 500;
        if (((capHi >> 5) & 1) == 0 || ((capHi >> 16) & 0xF) != 0)
        {
            Console.WriteLine("NVMe: no NVM command set or no 4 KB pages - not served");
            return;
        }
        Begin();                                 // (the whole request's time: CAP.TO may be seconds)
        if (Disable() != 0)
        {
            disableAt = 0;
            Console.WriteLine("NVMe: the controller does not stop - not served");
            return;
        }
        DmaBuffer mem = device.AllocDma(DmaTotal, Page);
        if (mem.Address == 0)
            return;
        dma = mem.Address;
        dmaPhys = mem.Bus;
        if (!device.EnableDma())
            return;
        irqBit = device.BindMessage(0);          // 0: polled
        startAt = SVC.RunTime();
        int up0 = BringUp();
        if (up0 == 0 && slowMs > 0)
        {
            // M12_NVME_SLOW: from here a controller that needs slowMs after an enable
            ready = 0;
            if (timeoutMs < slowMs + 10000)
                timeoutMs = slowMs + 10000;
            slowUntil = 0;
            Begin();
            Stage(DiskTimes.RestartMs);
            Disable();
            EnableStart();
            slowUntil = SVC.RunTime() + slowMs;
            if (slowUntil == 0)
                slowUntil = 1;
            startAt = SVC.RunTime();
            starting = 1;                        // (the first request goes on with it: Initialize stays within DriverMs)
            Console.Write("NVMe: the controller is still starting (its time limit CAP.TO: ");
            Console.Write(timeoutMs);
            Console.WriteLine(" ms) - brought up as requests come");
            return;
        }
        else if (up0 == NotYet)
        {
            starting = 1;
            Console.Write("NVMe: the controller is still starting (its time limit CAP.TO: ");
            Console.Write(timeoutMs);
            Console.WriteLine(" ms) - brought up as requests come");
            return;
        }
        else if (up0 != 0)
            return;
        Announce();
    }

    // the controller's line on the console, once it serves
    private static void Announce()
    {
        Console.Write("NVMe: namespace ");
        Console.Write(nsid);
        Console.Write(", ");
        Console.Write((int)(sectorCount / 2048));
        Console.Write(" MiB, ");
        Console.Write(maxSectors);
        Console.Write(" sectors a command, ");
        Console.Write(512 << blockShift);
        Console.Write("-byte blocks (NVMe ");
        int vs = R(RegVs);
        Console.Write((vs >> 16) & 0xFFFF);
        Console.Write(".");
        Console.Write((vs >> 8) & 0xFF);
        Console.Write("), ");
        if (irqBit != 0)
            device!.WriteMessage();
        else
            Console.WriteLine("polled");
    }

    // ---- the time ----

    /// <summary>A request starts: it is over in DiskTimes.RequestMs.</summary>
    public static void Begin()
    {
        reqEnd = SVC.RunTime() + DiskTimes.RequestMs;
        stageEnd = reqEnd;
    }

    // a step of at most ms starts (never past the request's end)
    private static void Stage(int ms)
    {
        stageEnd = SVC.RunTime() + ms;
        if (reqEnd - stageEnd < 0)
            stageEnd = reqEnd;
    }

    // a step's limit while a hang made by `test all` is on: HangDiv times
    // shorter (hangDiv 1: `test nvme` by name, the real limits). The disable
    // (RestartMs) keeps its whole time: it is the real controller's.
    private static int hangDiv = 1;

    private static int HangMs(int ms)
    {
        return hang != 0 ? ms / hangDiv : ms;
    }

    private static int Late()
    {
        if (SVC.RunTime() - stageEnd >= 0)
            return 1;
        return 0;
    }

    // wait until (CSTS & mask) == want, at most ms and never past the step's
    // end; 0 or -1. The time is checked after the register and before success
    // (AHCI.WaitPort: a look that comes too late does not count).
    private static int WaitCsts(int mask, int want, int ms)
    {
        if (shortHangs != 0 && ms > ShortMs)
            ms = ShortMs;
        int start = SVC.RunTime();
        int k = 0;
        while (true)
        {
            int value = R(RegCsts);
            if (hang == 1 && (want & CstsRdy) != 0)
                value = 0;                       // `test nvme`: it never gets ready again
            if (slowUntil != 0 && (want & CstsRdy) != 0 && SVC.RunTime() - slowUntil < 0)
                value = 0;                       // M12_NVME_SLOW: not ready yet
            while (stall != 0 && Late() == 0)
                Sys.Sleep(2);                    // `test nvme`: not run from here until the time is gone
            if (SVC.RunTime() - start > ms || Late() != 0)
                return -1;
            if (value != -1 && (value & mask) == want)
                return 0;
            if (k > 64)
                Sys.Yield();
            k = k + 1;
        }
    }

    private static int stall;

    // ---- the controller ----

    // The controller's own limit for RDY to follow EN (CAP.TO: 500 ms units -
    // QEMU 7.5 s, a real drive often 10 - 30 s), counted from when EN was
    // written. A step whose time (the request's) runs out first is NOT that
    // limit: the wait is resumed by the next request (recoverLater) - it was
    // 1 s / 4 s and then offline for good, a slow but healthy drive lost after
    // one reset. Only past CAP.TO is the controller taken for stuck.
    private const int NotYet = -3;
    private static int disableAt;                // SVC.RunTime() | 1 when EN was cleared, RDY not yet 0; 0 = none
    private static int enableAt;                 // ... when EN was set, RDY not yet 1

    private static int CapTo()
    {
        return shortHangs != 0 ? shortCapTo : timeoutMs;
    }

    private static int shortCapTo = ShortMs;     // RecoveryTest: CAP.TO under shortHangs (case 9: longer than a wait)

    // CC.EN off, confirmed (CSTS.RDY 0): every command it held is aborted, it
    // touches no queue any more. 0; NotYet (the step's time ran out before
    // CAP.TO: call again - EN is not written twice); -1 RDY still 1 past
    // CAP.TO: the hardware's state is unknown - the caller takes the disk
    // offline and never enables it again.
    private static int Disable()
    {
        if (disableAt == 0)
        {
            W(RegCc, R(RegCc) & ~CcEn);
            up = 0;
            enableAt = 0;
            disableAt = SVC.RunTime() | 1;
        }
        if (rdyStuckLeft > 0)
        {
            rdyStuckLeft = rdyStuckLeft - 1;     // `test nvme`: the wait's result is faked (past CAP.TO)
            disableAt = 0;
            return -1;
        }
        if (WaitCsts(CstsRdy, 0, CapTo()) == 0)
        {
            disableAt = 0;
            return 0;
        }
        if (SVC.RunTime() - disableAt >= CapTo())
        {
            disableAt = 0;
            return -1;
        }
        return NotYet;
    }

    // disabled before: the queues empty, the admin queue given, CC.EN on
    private static void EnableStart()
    {
        int i = 0;
        while (i < DmaTotal - OffAsq)
        {
            FsMem.WriteU32(dma + OffAsq + i, 0);
            i = i + 4;
        }
        sqTail0 = 0; sqTail1 = 0; cqHead0 = 0; cqHead1 = 0; phase0 = 1; phase1 = 1;
        W(RegAqa, ((qEntries - 1) << 16) | (qEntries - 1));
        W64(RegAsq, dmaPhys + OffAsq);
        W64(RegAcq, dmaPhys + OffAcq);
        W(RegCc, CcValue);
        W(RegCc, CcValue | CcEn);
        enableAt = SVC.RunTime() | 1;
    }

    // after EnableStart: RDY 1 with no fatal status, then the number of queues
    // and the I/O pair. 0; NotYet (RDY not yet, CAP.TO not yet past: call
    // again); -1 (past CAP.TO, a fatal status, or a queue not made).
    private static int EnableFinish()
    {
        if (WaitCsts(CstsRdy | CstsCfs, CstsRdy, CapTo()) != 0)
        {
            int cs = R(RegCsts);
            if (cs != -1 && (cs & CstsCfs) == 0 && SVC.RunTime() - enableAt < CapTo())
                return NotYet;
            enableAt = 0;
            return -1;
        }
        enableAt = 0;
        // one I/O submission and one completion queue (0 = 1 of each)
        if (Admin(AdmSetFeatures, 0, 0, 0x07, 0, 0) != 0)
            return -1;
        // the completion queue: physically contiguous, on vector 0 (interrupts if bound)
        if (Admin(AdmCreateCq, 0, dmaPhys + OffIocq, ((qEntries - 1) << 16) | 1, (irqBit != 0 ? 2 : 0) | 1, 0) != 0)
            return -1;
        if (Admin(AdmCreateSq, 0, dmaPhys + OffIosq, ((qEntries - 1) << 16) | 1, (1 << 16) | 1, 0) != 0)
            return -1;
        up = 1;
        return 0;
    }

    // The controller brought up: stopped, enabled, the namespace identified,
    // ready. The boot's path and `test nvme`'s. 0 or -1.
    // (The whole request's time for its two waits: no client waits on it the way
    // a request's does; not ready in it - the disk is not served, said.)
    private static int BringUp()
    {
        Begin();
        ready = 0;
        recoverLater = 0;
        disableAt = 0;
        enableAt = 0;
        inRecovery = 1;                          // a lost admin command: no recovery inside this one
        int r = 0;
        Stage(DiskTimes.RequestMs / 2);
        int d = Disable();
        if (d == NotYet)
            r = NotYet;
        else if (d != 0)
        {
            Console.WriteLine("NVMe: the controller does not stop; the disk is offline");
            r = -1;
        }
        if (r == 0)
        {
            EnableStart();
            Stage(DiskTimes.RequestMs);
            int e = EnableFinish();
            if (e == NotYet)
                r = NotYet;
            else if (e != 0)
            {
                Console.WriteLine("NVMe: the controller does not start; the disk is offline");
                r = -1;
            }
        }
        if (r == 0 && Identify() != 0)
            r = -1;
        inRecovery = 0;
        if (r == NotYet)
            return NotYet;                       // (the caller decides: the boot - starting)
        if (r != 0)
            return -1;
        ready = 1;
        return 0;
    }

    /// <summary>A bring-up put off (starting): the disable / enable waits
    /// resumed within this request's time, then IDENTIFY - ready; still not
    /// ready within CAP.TO: starting still; CAP.TO past, or a failure:
    /// offline. Called at the start of every request while starting.</summary>
    public static void ContinueStart()
    {
        if (starting == 0)
            return;
        Begin();
        inRecovery = 1;
        int r = 0;
        if (enableAt == 0)
        {
            Stage(StartSliceMs);
            int d = Disable();
            if (d == NotYet)
                r = NotYet;
            else if (d != 0)
                r = -1;
            else
                EnableStart();
        }
        if (r == 0)
        {
            Stage(StartSliceMs);
            int e = EnableFinish();
            if (e == NotYet)
                r = NotYet;
            else if (e != 0)
                r = -1;
        }
        if (r == 0 && Identify() != 0)
            r = -1;
        inRecovery = 0;
        if (r == NotYet)
            return;
        starting = 0;
        slowUntil = 0;
        if (r != 0)
        {
            Console.WriteLine("NVMe: the controller did not come up within its time limit (CAP.TO); the disk is offline");
            return;
        }
        ready = 1;
        startedMs = SVC.RunTime() - startAt;
        if (startedMs <= 0)
            startedMs = 1;
        Console.Write("NVMe: the controller is ready after ");
        Console.Write(startedMs);
        Console.WriteLine(" ms");
        Announce();
    }

    private static int inRecovery;               // 1 while bringing up / recovering: a lost command is not recovered inside it

    private static long Ident() { return dma + OffIdent; }

    // the serial number (IDENTIFY CONTROLLER bytes 4..23): "m12slow" and a number
    // of milliseconds - the harness's slow controller (M12_NVME_SLOW)
    private static void SlowSerial()
    {
        long sn = Ident() + 4;
        if (FsMem.ReadU8(sn) != 'm' || FsMem.ReadU8(sn + 1) != '1' || FsMem.ReadU8(sn + 2) != '2'
            || FsMem.ReadU8(sn + 3) != 's' || FsMem.ReadU8(sn + 4) != 'l' || FsMem.ReadU8(sn + 5) != 'o'
            || FsMem.ReadU8(sn + 6) != 'w')
            return;
        int ms = 0;
        int i = 7;
        while (i < 20 && FsMem.ReadU8(sn + i) >= '0' && FsMem.ReadU8(sn + i) <= '9')
        {
            ms = ms * 10 + (FsMem.ReadU8(sn + i) - '0');
            i = i + 1;
        }
        slowMs = ms;
    }

    private static long ReadU64(long a)
    {
        return (long)(uint)FsMem.ReadU32(a) | ((long)FsMem.ReadU32(a + 4) << 32);
    }

    // IDENTIFY CONTROLLER (MDTS), the active namespaces (the first), IDENTIFY
    // NAMESPACE (its size, the block format): 0 or -1
    private static int Identify()
    {
        long id = dmaPhys + OffIdent;
        if (Admin(AdmIdentify, 0, id, 1, 0, 0) != 0)
        {
            Console.WriteLine("NVMe: IDENTIFY CONTROLLER failed");
            return -1;
        }
        SlowSerial();
        testDisk = TestDisk.Marked(FsMem.ReadU32(Ident() + 4), FsMem.ReadU32(Ident() + 8));
        int mdts = FsMem.ReadU8(Ident() + 77);
        int limitBytes = DataBytes;              // one command's data: the buffer, and MDTS
        if (mdts > 0 && mdts < 8 && (Page << mdts) < limitBytes)
            limitBytes = Page << mdts;
        // the active namespace list (CNS 2) is NVMe 1.1: a 1.0 controller refuses
        // it (an error status) - namespace 1 then, which IDENTIFY NAMESPACE checks
        int listed = Admin(AdmIdentify, 0, id, 2, 0, 0);
        if (listed == -2)
            return -1;                           // lost: the controller was reset
        if (listed == 0)
            nsid = FsMem.ReadU32(Ident());
        else
            nsid = 1;
        if (nsid <= 0)
        {
            Console.WriteLine("NVMe: no active namespace");
            return -1;
        }
        if (Admin(AdmIdentify, nsid, id, 0, 0, 0) != 0)
        {
            Console.WriteLine("NVMe: IDENTIFY NAMESPACE failed");
            return -1;
        }
        long size = ReadU64(Ident());
        int flbas = FsMem.ReadU8(Ident() + 26) & 0xF;
        int lbaf = FsMem.ReadU32(Ident() + 128 + flbas * 4);
        int lbads = (lbaf >> 16) & 0xFF;
        if (lbads < 9 || lbads > 12 || (lbaf & 0xFFFF) != 0)
        {
            Console.Write("NVMe: blocks of 2^");
            Console.Write(lbads);
            Console.WriteLine(" bytes or with metadata - blocks of 512 bytes to 4 KB without metadata are served");
            return -1;
        }
        if (size <= 0 || size > (0x7FFFFFFFFFFFFFFFL >> (lbads - 9)))
        {
            Console.WriteLine("NVMe: the namespace has no blocks (or too many)");
            return -1;
        }
        blockShift = lbads - 9;
        blockCount = size;
        sectorCount = size << blockShift;
        // n sectors may touch a part-covered block at either end: n + 2 (blocks - 1)
        // sectors must fit one command
        int spb = 1 << blockShift;
        maxSectors = limitBytes / 512 - 2 * (spb - 1);
        if (maxSectors > BlkDrvOps.MAX_SECTORS)
            maxSectors = BlkDrvOps.MAX_SECTORS;
        if (maxSectors < 1)
        {
            Console.WriteLine("NVMe: the largest transfer (MDTS) is below one block - not served");
            return -1;
        }
        return 0;
    }

    // ---- one command ----

    private static int SqDoorbell(int q) { return 0x1000 + (2 * q) * (4 << dstrd); }
    private static int CqDoorbell(int q) { return 0x1000 + (2 * q + 1) * (4 << dstrd); }

    private static int Admin(int opcode, int ns, long prp1, int cdw10, int cdw11, int cdw12)
    {
        return Issue(0, opcode, ns, prp1, 0, cdw10, cdw11, cdw12);
    }

    // One command on queue q (0 admin, 1 I/O), waited for to its end within
    // CommandMs. 0; -1 an error status (the controller fine); -2 no completion
    // in time, or a fatal status (the controller recovered - the command lost).
    private static int Issue(int q, int opcode, int ns, long prp1, long prp2, int cdw10, int cdw11, int cdw12)
    {
        Stage(shortHangs != 0 ? ShortMs : HangMs(DiskTimes.CommandMs));
        if (Late() != 0)
            return Lost();                       // the request's time is gone already: not sent
        long sq = dma + (q == 0 ? OffAsq : OffIosq);
        long cq = dma + (q == 0 ? OffAcq : OffIocq);
        int tail = q == 0 ? sqTail0 : sqTail1;
        int head = q == 0 ? cqHead0 : cqHead1;
        int ph = q == 0 ? phase0 : phase1;
        cid = (cid + 1) & 0xFFFF;
        long e = sq + tail * 64;
        int i = 0;
        while (i < 64)
        {
            FsMem.WriteU32(e + i, 0);
            i = i + 4;
        }
        FsMem.WriteU32(e, opcode | (cid << 16));
        FsMem.WriteU32(e + 4, ns);
        FsMem.WriteU32(e + 24, (int)prp1);
        FsMem.WriteU32(e + 28, (int)(prp1 >> 32));
        FsMem.WriteU32(e + 32, (int)prp2);
        FsMem.WriteU32(e + 36, (int)(prp2 >> 32));
        FsMem.WriteU32(e + 40, cdw10);
        FsMem.WriteU32(e + 44, cdw11);
        FsMem.WriteU32(e + 48, cdw12);
        tail = tail + 1;
        if (tail >= qEntries)
            tail = 0;
        if (q == 0)
            sqTail0 = tail;
        else
            sqTail1 = tail;
        W(SqDoorbell(q), tail);
        // (a completion the controller has posted counts, whenever this process gets
        // to see it: its data is there. Only one that is not posted in time fails.)
        long c = cq + head * 16;
        int k = 0;
        while (((FsMem.ReadU32(c + 12) >> 16) & 1) != ph || hang != 0)     // (hang: `test nvme`, never seen)
        {
            if ((R(RegCsts) & CstsCfs) != 0 && R(RegCsts) != -1)
                return Lost();
            if (Late() != 0)
                return Lost();
            if (k > 16 && irqBit != 0)
            {
                // asleep until its message (a bit left from before: one more look)
                int left = stageEnd - SVC.RunTime();
                if (left > WaitSliceMs)
                    left = WaitSliceMs;
                if (left > 0)
                    Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, left << 8, 0, 0);
                Waits = Waits + 1;
            }
            else if (k > 64)
                Sys.Yield();                     // polled: let others run
            k = k + 1;
        }
        int dw3 = FsMem.ReadU32(c + 12);
        head = head + 1;
        if (head >= qEntries)
        {
            head = 0;
            ph = ph ^ 1;
        }
        if (q == 0)
        {
            cqHead0 = head;
            phase0 = ph;
        }
        else
        {
            cqHead1 = head;
            phase1 = ph;
        }
        W(CqDoorbell(q), head);
        if ((dw3 & 0xFFFF) != cid)
            return Lost();                       // another command's completion: the queues are not as we think
        int status = (dw3 >> 17) & 0x7FFF;
        if (status != 0)
        {
            Errors = Errors + 1;
            LastStatus = status;
            return -1;
        }
        return 0;
    }

    public static int LastStatus;                // the status field of the last command that failed

    // A command not completed in time (or the controller's fatal status): EIO,
    // counted, and the controller recovered for the commands after it - the lost
    // one is never retried, so -2 even when the recovery works.
    private static int Lost()
    {
        Errors = Errors + 1;
        if (inRecovery == 0)
            RecoverController();                 // (inside a recovery: it fails, the one running decides)
        return -2;
    }

    // Recover the controller - the ONE place that decides how (the boot and
    // every lost command use it): disable it, confirmed (RDY 0: it has dropped
    // every command and touches no queue), then enable it with empty queues and
    // make the I/O pair again. The namespace is the same: not identified again.
    // A disable that is not confirmed is hardware in an unknown state: the disk
    // is offline (ready 0: every request after it is EIO), never re-enabled.
    // One that does not start again: offline too. RestartMs + ResetMs, within
    // the request's time; when the request has no time left for both (this
    // process was not run for seconds: the host stopped the machine) that says
    // nothing about the controller: not offline, the recovery is put off to the
    // start of the next request, which has its whole time (Able). 0 or -1.
    private static int RecoverController()
    {
        if (reqEnd - SVC.RunTime() < DiskTimes.RestartMs + DiskTimes.ResetMs - RecoverSlackMs)
        {
            recoverLater = 1;
            return -1;
        }
        recoverLater = 0;
        inRecovery = 1;
        int r = Recover();
        inRecovery = 0;
        if (r == NotYet)
        {
            recoverLater = 1;                    // the controller's CAP.TO not past: the next request goes on waiting
            return -1;
        }
        return r;
    }

    // RecoverController's steps - a disable or an enable put off is resumed
    private static int Recover()
    {
        if (enableAt == 0)
        {
            if (disableAt == 0)
                Resets = Resets + 1;
            Stage(DiskTimes.RestartMs);
            int d = Disable();
            if (d == NotYet)
                return NotYet;
            if (d != 0)
            {
                ready = 0;
                Console.WriteLine("NVMe: the controller does not stop; the disk is offline");
                return -1;
            }
            if (dieInRecovery != 0)
                FsMem.WriteU32(16, 0);           // `test nvme`: this process dies here, the controller stopped
            if (hang == 2)
                hang = 0;                        // `test nvme`: the reset frees the device
            EnableStart();
        }
        Stage(HangMs(DiskTimes.ResetMs));        // (hang 1 only: 2 is freed above, the real time then)
        int e = EnableFinish();
        if (e == NotYet)
            return NotYet;
        if (e != 0)
        {
            ready = 0;
            Console.WriteLine("NVMe: the controller does not start again; the disk is offline");
            return -1;
        }
        return 0;
    }

    private const int RecoverSlackMs = 500;      // what a command at its limit may have overrun
    private static int recoverLater;             // 1 = a recovery is due before the next command

    // 1 iff a command may be issued: the disk is up, a recovery put off done
    private static int Able()
    {
        if (ready != 0 && recoverLater != 0)
            RecoverController();
        return ready != 0 && recoverLater == 0 && up != 0 ? 1 : 0;
    }

    // the data buffer's first `bytes` as PRP1 / PRP2 (a PRP list past two
    // pages); PRP2 returned, 0 if none
    private static long Prps(int bytes)
    {
        int pages = (bytes + Page - 1) / Page;
        if (pages <= 1)
            return 0;
        if (pages == 2)
            return dmaPhys + Page;
        int k = 1;
        while (k < pages)
        {
            long p = dmaPhys + (long)k * Page;
            FsMem.WriteU32(dma + OffPrp + (k - 1) * 8, (int)p);
            FsMem.WriteU32(dma + OffPrp + (k - 1) * 8 + 4, (int)(p >> 32));
            k = k + 1;
        }
        return dmaPhys + OffPrp;
    }

    // nb of the namespace's own blocks from block blk, through the data buffer
    private static int Rw(int opcode, long blk, int nb)
    {
        return Issue(1, opcode, nsid, dmaPhys, Prps(nb << (blockShift + 9)), (int)blk, (int)(blk >> 32), nb - 1);
    }

    /// <summary>n sectors (1..MaxSectors) from lba into buf: 0 or -1. The
    /// blocks they lie in are read whole; the sectors are taken from them.</summary>
    public static int ReadSectors(long lba, int n, long buf)
    {
        if (Able() == 0 || n <= 0 || n > maxSectors || lba < 0 || lba > sectorCount - n)
            return -1;
        long b0 = lba >> blockShift;
        int nb = (int)(((lba + n - 1) >> blockShift) - b0 + 1);
        if (Rw(NvmRead, b0, nb) != 0)
            return -1;
        FsMem.Copy(buf, dma + ((lba - (b0 << blockShift)) << 9), n * 512);
        return 0;
    }

    /// <summary>n sectors (1..MaxSectors) from buf to lba: 0 or -1. Whole
    /// blocks are written as they are; a block the sectors cover only in part
    /// is read first and written back whole with them in it (512e).</summary>
    public static int WriteSectors(long lba, int n, long buf)
    {
        if (Able() == 0 || n <= 0 || n > maxSectors || lba < 0 || lba > sectorCount - n)
            return -1;
        int mask = (1 << blockShift) - 1;
        long b0 = lba >> blockShift;
        int nb = (int)(((lba + n - 1) >> blockShift) - b0 + 1);
        if ((lba & mask) != 0 || (n & mask) != 0)
        {
            RmwWrites = RmwWrites + 1;
            if (Rw(NvmRead, b0, nb) != 0)
                return -1;                       // nothing written
        }
        FsMem.Copy(dma + ((lba - (b0 << blockShift)) << 9), buf, n * 512);
        return Rw(NvmWrite, b0, nb) == 0 ? 0 : -1;
    }

    /// <summary>The volatile write cache on the medium: 0 or -1.</summary>
    public static int Flush()
    {
        if (Able() == 0)
            return -1;
        return Issue(1, NvmFlush, nsid, 0, 0, 0, 0, 0) == 0 ? 0 : -1;
    }

    // ---- `test nvme` (DrvOps) ----

    // a device that hangs - 1 for good (it does not get ready again either), 2
    // until a reset: no completion is seen. Only what the waits see.
    private static int hang;
    private static int dieInRecovery;
    // the next n disables report "RDY does not clear" - only the result is faked
    private static int rdyStuckLeft;
    // RecoveryTest: a command lost, or a controller that does not get ready, is
    // seen as such after ShortMs, not the real limits - the whole test is one
    // request of its server, within DiskTimes.DriverMs
    private static int shortHangs;
    private const int ShortMs = 200;

    /// <summary>DrvOps.HANG: mode 1 / 2 on -> 1. 0: off; the controller is
    /// brought up if it went down. 1 = it was ready (the reset freed it), 2 =
    /// ready with the hang still on (wrong), 0 = it was offline and is up
    /// again, -1 = it does not come up.</summary>
    public static int SetHang(int mode)
    {
        int was = hang;
        hangDiv = (mode & DiskTimes.HangShort) != 0 ? DiskTimes.HangDiv : 1;
        mode = mode & ~DiskTimes.HangShort;
        hang = mode;
        if (mode != 0)
            return 1;
        if (ready != 0 && recoverLater == 0)
            return was == 0 ? 1 : 2;
        Begin();
        if (ready != 0)
        {
            RecoverController();                 // a recovery put off (the controller not ready in time): now
            return ready != 0 && recoverLater == 0 ? 0 : -1;
        }
        if (BringUp() != 0)
            return -1;
        return 0;
    }

    /// <summary>DrvOps.BAD_READ: a read past the namespace's end (the controller
    /// refuses it: an error status, -1); die 1: then a reset, and the process
    /// dies in it with the controller disabled. -1.</summary>
    public static int BadRead(int die)
    {
        int r = Rw(NvmRead, blockCount + 8, 1);
        if (die != 0)
        {
            dieInRecovery = 1;
            Begin();
            RecoverController();
            dieInRecovery = 0;
        }
        return r == 0 ? 0 : -1;
    }

    /// <summary>`test nvme` (DiskTestOps.RECOVERY_TEST, SYS_FAT_CRASH 17): the
    /// recovery cases on the live disk, inside one request of this
    /// single-threaded server (no other request sees the offline moments; the
    /// disk is brought up again before it returns). The disable's wait for RDY
    /// (rdyStuckLeft) and a command that is never completed (hang) are
    /// injected; the command errors are real - a read / write past the end,
    /// which the controller refuses.
    ///   1 bring-up works                         -> identified, ready
    ///   2 a read fails (an error status)          -> -1, no reset, the next read works
    ///   3 a write fails (an error status)         -> -1, no reset, the next read works
    ///     (a test disk only - TestDisk: no write command, not even one past the
    ///     end, is sent to any other)
    ///   4 a command is never completed, a reset frees it -> -1, one reset, the next read works
    ///   5 ... and the controller does not start again -> -1, offline, EIO, then up again
    ///   6 a command lost, the disable not confirmed -> -1, offline (never re-enabled), EIO, then up again
    ///   7 the time goes by unseen during a wait    -> the wait fails
    ///   8 a request's time is gone before its recovery -> EIO, not offline, the next request recovers
    ///   9 the controller not ready in the step, its CAP.TO not past -> EIO, not offline; the
    ///     next request resumes that enable (no new reset) and reads
    /// 0, or 10 * case + the step that failed.</summary>
    public static int RecoveryTest(long buf)
    {
        if (ready == 0)
            return 1;
        int r = 0;
        rdyStuckLeft = 0;
        hang = 0;
        // 1
        if (BringUp() != 0 || ready != 1)
            r = 11;
        long past = blockCount + 8;              // the controller refuses it (a block number)
        // 2: an error status: EIO, nothing reset
        if (r == 0)
        {
            Begin();
            int e0 = Errors;
            int s0 = Resets;
            if (Rw(NvmRead, past, 1) != -1)
                r = 21;
            else if (Errors != e0 + 1 || Resets != s0)
                r = 22;
            else if ((LastStatus & 0xFF) != 0x80)
                r = 23;                          // LBA Out of Range
            else if (ready != 1 || ReadSectors(0, 1, buf) != 0)
                r = 24;
        }
        // 3: the same for a write
        if (r == 0 && testDisk != 0)
        {
            Begin();
            int s0 = Resets;
            if (Rw(NvmWrite, past, 1) != -1)
                r = 31;
            else if (Resets != s0 || ready != 1 || ReadSectors(0, 1, buf) != 0)
                r = 32;
        }
        shortHangs = 1;
        // 4: a read is never completed: lost, one reset, which frees it
        if (r == 0)
        {
            Begin();
            int s0 = Resets;
            hang = 2;
            if (ReadSectors(0, 1, buf) != -1)
                r = 41;
            else if (Resets != s0 + 1 || hang != 0)
                r = 42;
            else if (ready != 1)
                r = 43;
            Begin();
            if (r == 0 && ReadSectors(0, 1, buf) != 0)
                r = 44;
        }
        // 5: lost, and the controller does not get ready again: offline
        if (r == 0)
        {
            Begin();
            hang = 1;
            if (ReadSectors(0, 1, buf) != -1)
                r = 51;
            else if (ready != 0)
                r = 52;
            else if (ReadSectors(0, 1, buf) != -1)
                r = 53;                          // EIO while offline
            hang = 0;
            if (BringUp() != 0 && r == 0)
                r = 54;
            if (r == 0 && ReadSectors(0, 1, buf) != 0)
                r = 55;
        }
        // 6: lost, and the disable is not confirmed: offline, never enabled again
        if (r == 0)
        {
            Begin();
            hang = 2;
            rdyStuckLeft = 1;
            if (ReadSectors(0, 1, buf) != -1)
                r = 61;
            else if (rdyStuckLeft != 0)
                r = 62;
            else if (ready != 0 || up != 0 || hang != 2)
                r = 63;                          // not enabled again: the hang (freed by a reset) is still on
            else if (ReadSectors(0, 1, buf) != -1)
                r = 64;
            hang = 0;
            rdyStuckLeft = 0;
            if (BringUp() != 0 && r == 0)
                r = 65;
            if (r == 0 && ReadSectors(0, 1, buf) != 0)
                r = 66;
        }
        shortHangs = 0;
        // 7: a wait whose time went by while this process was not run fails,
        // though the register is as it should be; one in time does not
        if (r == 0)
        {
            Begin();
            if (WaitCsts(CstsRdy, CstsRdy, 1000) != 0)
                r = 71;
            Stage(20);
            stall = 1;
            if (r == 0 && WaitCsts(CstsRdy, CstsRdy, 1000) != -1)
                r = 72;
            stall = 0;
            if (r == 0 && WaitCsts(CstsRdy, CstsRdy, 1000) != -1)
                r = 73;                          // the step's time is gone already
            Begin();
            if (r == 0 && WaitCsts(CstsRdy, CstsRdy, 1000) != 0)
                r = 74;
        }
        // 8: a request whose time is gone before its recovery could start (the
        // machine was stopped): EIO, the disk not offline, no reset; the next
        // request recovers the controller and reads
        if (r == 0)
        {
            int s0 = Resets;
            int e0 = Errors;
            Begin();
            reqEnd = SVC.RunTime() - 1;
            if (Rw(NvmRead, 0, 1) != -2)
                r = 81;
            else if (Errors != e0 + 1 || Resets != s0)
                r = 82;
            else if (ready != 1 || recoverLater != 1)
                r = 83;
            Begin();
            if (r == 0 && ReadSectors(0, 1, buf) != 0)
                r = 84;
            else if (r == 0 && (recoverLater != 0 || ready != 1 || Resets != s0 + 1))
                r = 85;
        }
        // 9: a lost command; the enable after the disable is not confirmed in
        // its step (200 ms here), but the controller's CAP.TO (2000 ms here) is
        // not past: EIO, not offline, the recovery put off; the next request goes
        // on with the same enable - no new disable (Resets unchanged) - and reads
        if (r == 0)
        {
            shortHangs = 1;
            shortCapTo = 2000;
            Begin();
            int s0 = Resets;
            hang = 1;
            if (ReadSectors(0, 1, buf) != -1)
                r = 91;
            else if (ready != 1 || recoverLater != 1 || enableAt == 0)
                r = 92;                          // not offline: the enable goes on
            else if (Resets != s0 + 1)
                r = 93;
            hang = 0;
            Begin();
            if (r == 0 && ReadSectors(0, 1, buf) != 0)
                r = 94;
            else if (r == 0 && (Resets != s0 + 1 || recoverLater != 0 || enableAt != 0))
                r = 95;                          // resumed, not reset again
            shortCapTo = ShortMs;
            shortHangs = 0;
        }
        rdyStuckLeft = 0;
        hang = 0;
        stall = 0;
        shortHangs = 0;
        shortCapTo = ShortMs;
        Begin();
        if (ready == 0)
            BringUp();                           // never leave the root disk offline
        return r;
    }
}
