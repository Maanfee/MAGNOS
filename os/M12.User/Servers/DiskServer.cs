namespace M12.User;

/// <summary>
/// A disk server: SRV/AHCI.ELF (boot module 2 = SVC_DISK, over DRV/AHCI.ELF,
/// SVC_AHCI), SRV/NVME.ELF (module 7 = SVC_NVME_DISK, over DRV/NVME.ELF,
/// SVC_NVME) and SRV/USBDISK.ELF (module 9 = SVC_USB_DISK, over DRV/XHCI.ELF,
/// SVC_USB - the root volume's disk) - the same code, Run
/// with its driver's service id
/// (Servers/AHCIServer.cs, Servers/NVMeServer.cs, Servers/UsbDiskServer.cs). It serves the block-driver
/// contract (Protocol/BlockDriverProtocol.cs) to its volume's block layer
/// (Volumes.BlockOfDriver: the USB disk to SRV/BLOCK.ELF, the AHCI disks to
/// SRV/SATABLK.ELF, the NVMe disk to SRV/NVMEBLK.ELF) and the test hooks to VFS.ELF (DiskTestOps: the power
/// cut, the injected failures, the LBA48 check, the driver's recovery, crash
/// and hang). The hardware is another process's: the controller's driver,
/// whose only client this is, asked in the same words (BlkDrvClient) plus the
/// drivers' own test ops (DrvOps). No device, no privilege here; no policy, no
/// test hook there.
///
/// A driver that dies or does not answer in DiskTimes.DriverMs is one EIO: its
/// channel is gone, the kernel has quiesced the controller, RPCClient has a new
/// driver started (SVC_RESTART) and the next request reconnects. BLOCK.ELF keeps
/// this same server all along: what one request may cost here (ServerMs) is
/// below its patience. A command that hangs is not that case: the driver
/// recovers within RequestMs, which is below DriverMs (Protocol/DiskTimes.cs).
/// Without its controller or a disk both stay up, not ready (state word 0 is
/// 0, no sectors): BLOCK.ELF passes the server by.
/// </summary>
public static class DiskServer
{
    private static BlkDrvClient drv;
    private static int drvSvc;               // the driver's service id (SVC_AHCI, SVC_NVME)
    private static string drvName;

    public static void Run(int driverSvc, string name)
    {
        drvSvc = driverSvc;
        drvName = name;
        FsShim.InitLocal();
        // registered first (answered once the driver is there): the block
        // layer finds it while the controller is still probed. Its block layer:
        // the USB disk's is the root volume's (SVC_BLOCK), the AHCI disks' and the
        // NVMe disk's a secondary volume's (Volumes.BlockOfDriver)
        RPCServer.Start(Volumes.BlockOfDriver(driverSvc), M12.Abi.SyscallABI.SVC_VFS);
        drv = new BlkDrvClient(drvSvc, DiskTimes.DriverMs);
        SVC.SetKind(M12.Abi.SyscallABI.SVC_KIND_BLOCKDRV);
        // connects: the first connect waits for the driver to register - the USB
        // disk's too (DRV/XHCI.ELF a boot module the kernel
        // starts again; until then Init started it from the volume, through
        // VFS, so this server could not wait for it: NoStartWait, EIO at once)
        drv.Ready();
        Console.Write(name);
        Console.WriteLine(": server up");
        while (true)
        {
            int op = RPCServer.Next();
            drv.SetBudget(DiskTimes.ServerMs);
            int r = Serve(op);
            RPCServer.State(0, drv.StateWord(0));
            RPCServer.State(1, drv.StateWord(1));
            RPCServer.State(2, BlkDrvOps.SECTOR);
            RPCServer.State(3, BlkDrvOps.MAX_SECTORS);
            RPCServer.State(4, drv.StateWord(4));
            RPCServer.State(5, drv.StateWord(5));
            RPCServer.State(6, drv.StateWord(6));   // 1: the controller is still starting (not ready yet, not failed)
            RPCServer.State(7, drv.StateWord(7));   // the disk's own block size (0: 512)
            RPCServer.State(8, drv.StateWord(8));   // a bring-up put off: how long it took (ms)
            RPCServer.State(9, drv.StateWord(9));   // the controller's disks (units)
            RPCServer.State(TestDisk.MARK, drv.StateWord(TestDisk.MARK));   // 1: a test disk
            RPCServer.Reply(r);
        }
    }

    // the disk's sectors, as the driver's last reply gave them
    private static long SectorCount()
    {
        return (long)(uint)drv.StateWord(1) | ((long)drv.StateWord(4) << 32);
    }

    // n sectors (1..120) from lba into buf: 0 or -1
    private static int ReadSectors(long lba, int n, long buf)
    {
        if (DiskFaults.Injected(0) != 0)
            return -1;                           // `test fserr`: this read fails
        return drv.Read(lba, n, buf);
    }

    // n sectors from buf to lba: 0 or -1. Under the simulated power cut only
    // the sectors it still lets through are written, in order; the rest is
    // dropped silently - as if every sector were a request of its own.
    private static int WriteSectors(long lba, int n, long buf)
    {
        if (DiskFaults.Injected(1) != 0)
            return -1;                           // `test fserr`: this write fails
        int allowed = 0;
        while (allowed < n && DiskFaults.CutGate() == 0)
            allowed = allowed + 1;
        if (allowed == 0)
            return 0;                            // the power is gone: reported done
        return drv.Write(lba, allowed, buf);
    }

    // 1 iff the tests may write raw sectors on the disk selected now: the driver,
    // asked at this moment, says it is a test disk (TestDisk). The one gate: every
    // test below that writes past the file system asks it before its first write
    // and answers TestDisk.REFUSED without it.
    private static int MayWrite()
    {
        if (drv.Private(BlkDrvOps.INFO, 0) != 0)
            return 0;
        return drv.StateWord(TestDisk.MARK) == 1 ? 1 : 0;
    }

    private static int Flush()
    {
        if (DiskFaults.Injected(1) != 0)
            return -1;
        if (DiskFaults.FlushDropped() != 0)
            return 0;
        return drv.Flush();
    }

    private static int Serve(int op)
    {
        // the LBA: A its low 32 bits, C its high ones (BlkDrvOps)
        long a = (long)(uint)RPCServer.Arg(RPC.H_A) | ((long)RPCServer.Arg(RPC.H_C) << 32);
        int n = BlkDrvOps.Count(RPCServer.Arg(RPC.H_B));
        // the disk (unit) it names: every driver call of this request names it, so
        // the state words below - its size too - are always that unit's
        int unit = RPCServer.Arg(RPC.H_D);
        if (drv.Unit != unit)
        {
            drv.Unit = unit;
            if (op != BlkDrvOps.INFO)
                drv.Private(BlkDrvOps.INFO, 0);  // its state, before the range check
        }
        if (op == BlkDrvOps.INFO)
        {
            // the driver's state as it is now. The USB disk: EIO when its driver
            // does not answer - "no disk" is the driver's own answer (ready 0),
            // so `test usbdisk` skips only then (it skipped a driver that hung)
            if (drv.Private(BlkDrvOps.INFO, 0) != 0 && drvSvc == M12.Abi.SyscallABI.SVC_USB)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == BlkDrvOps.READ || op == BlkDrvOps.WRITE)
        {
            // an offline disk keeps its size: EIO from the driver, not EINVAL
            if (a < 0 || n > SectorCount() || a > SectorCount() - n)
                return Capability.Fail(Capability.EINVAL);
            if (op == BlkDrvOps.READ)
            {
                if (ReadSectors(a, n, RPCServer.Data()) != 0)
                    return Capability.Fail(Capability.EIO);
                RPCServer.Wrote(RPCServer.Data(), n * BlkDrvOps.SECTOR);
                return 0;
            }
            if (WriteSectors(a, n, RPCServer.Data()) != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == BlkDrvOps.READV || op == BlkDrvOps.WRITEV)
            return Vector(op);
        if (op == BlkDrvOps.FLUSH)
        {
            if (Flush() != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        // the test hooks (DiskTestOps, through VFS: SYS_FAT_CRASH) - the same
        // contract the removed DRV/ATA.ELF served, on the disk that holds the volume
        if (op == DiskTestOps.ARM)
        {
            DiskFaults.ArmPowerCut((int)a);
            return 0;
        }
        if (op == DiskTestOps.DISARM)
        {
            DiskFaults.DisarmPowerCut();
            return 0;
        }
        if (op == DiskTestOps.CUT)
            return DiskFaults.CutWrites;
        if (op == DiskTestOps.LOST)
            return DiskFaults.PowerLost;
        if (op == DiskTestOps.FAIL_IO)
        {
            DiskFaults.ArmFailure(RPCServer.Arg(RPC.H_A), RPCServer.Arg(RPC.H_B));
            return 0;
        }
        if (op == DiskTestOps.FAILURES)
            return DiskFaults.FailureState((int)a);
        if (op == DiskTestOps.HIGH_TEST)
            return HighTest();
        if (op == DiskTestOps.RW_TEST)
            return RwTest();
        if (op == DiskTestOps.RECOVERY_TEST)
            return drv.Private(DrvOps.RECOVERY_TEST, (int)a);
        if (op == DiskTestOps.DRIVER_CRASH)
            return DriverCrash((int)a);
        if (op == DiskTestOps.DRIVER_HANG)
            return DriverHang((int)a);
        if (op == DiskTestOps.UNIT_TEST)
            return UnitTest((int)a);
        if (op == DiskTestOps.VEC_TEST)
            return VecTest((int)a);
        if (op == DiskTestOps.PERF)
            return Perf((int)a);
        if (op == DiskTestOps.PERF_INFO)
            return PerfInfo((int)a);
        if (op == DiskTestOps.DRV_STATS)
            return drv.Private(DrvOps.STATS, (int)a);
        return Capability.Fail(Capability.EINVAL);
    }

    // DiskTestOps.RW_TEST (`test ahci`, `test nvme`): 32 sectors near the disk's end
    // (from an 8-aligned sector) saved, then written at places that cover 4 KB
    // blocks only in part - 1 sector inside one, 2 across a boundary, 20 with a
    // part-covered block at both ends - and whole (8 aligned, 24 aligned); after
    // each, the whole area read back against what it must hold (the neighbours
    // untouched). The area is put back on every path once it was saved (a failed
    // put-back: a CRITICAL console line, step 90). 0, or the step that failed.
    // Through the driver itself (no injected failures, no power cut).
    private static nint rwSave, rwWant, rwWork;

    private static int RwTest()
    {
        drv.SetBudget(0);
        if (MayWrite() == 0)
            return TestDisk.REFUSED;
        if (rwSave == 0)
        {
            rwSave = Heap.Alloc(32 * 512);
            rwWant = Heap.Alloc(32 * 512);
            rwWork = Heap.Alloc(32 * 512);
        }
        if (rwSave == 0 || rwWant == 0 || rwWork == 0)
            return 100;
        long count = SectorCount();
        if (count < 128)
            return 101;
        long b = (count - 64) & ~7L;
        if (drv.Read(b, 32, rwSave) != 0)
            return 1;
        // a base pattern of its own in the whole area first: the neighbours of each
        // write below hold something (a blank disk's zeros would hide a block written
        // back with zeros in them)
        int i = 0;
        while (i < 32 * 128)
        {
            FsMem.WriteU32(rwWant + i * 4, (int)b * 31 + 0x5A5A0000 + i);
            i = i + 1;
        }
        int r = 0;
        if (drv.Write(b, 32, rwWant) != 0)
            r = 2;
        if (r == 0 && (drv.Read(b, 32, rwWork) != 0 || RwSame(rwWork, rwWant, 32) == 0))
            r = 3;
        if (r == 0)
            r = RwCase(b, 1, 1, 10);
        if (r == 0)
            r = RwCase(b, 7, 2, 20);
        if (r == 0)
            r = RwCase(b, 3, 20, 30);
        if (r == 0)
            r = RwCase(b, 8, 8, 40);
        if (r == 0)
            r = RwCase(b, 0, 24, 50);
        if (drv.Write(b, 32, rwSave) != 0 || drv.Flush() != 0 || drv.Read(b, 32, rwWork) != 0 || RwSame(rwWork, rwSave, 32) == 0)
        {
            Console.Write(drvName);
            Console.WriteLine(": CRITICAL - the read/write test could not put its 32 sectors back");
            return 90;
        }
        return r;
    }

    // n sectors at b + at: a pattern of this step's own written, read back alone
    // and with the whole area (what was not written: as before)
    private static int RwCase(long b, int at, int n, int step)
    {
        // the driver's buffer holds other sectors before the write (32 below the
        // area): a write that covers a block in part must read that block itself,
        // not use what is left in its buffer from the last read
        if (drv.Read(b - 32, 8, rwWork) != 0)
            return step + 5;
        int i = 0;
        while (i < n * 128)
        {
            FsMem.WriteU32(rwWork + i * 4, (int)(b + at) * 977 + step * 131 + i);
            i = i + 1;
        }
        FsMem.Copy(rwWant + at * 512, rwWork, n * 512);
        if (drv.Write(b + at, n, rwWork) != 0)
            return step + 1;
        if (drv.Read(b + at, n, rwWork) != 0 || RwSame(rwWork, rwWant + at * 512, n) == 0)
            return step + 2;
        if (drv.Read(b, 32, rwWork) != 0 || RwSame(rwWork, rwWant, 32) == 0)
            return step + 3;
        return 0;
    }

    private static int RwSame(nint a, nint w, int n)
    {
        int i = 0;
        while (i < n * 128)
        {
            if (FsMem.ReadU32(a + i * 4) != FsMem.ReadU32(w + i * 4))
                return 0;
            i = i + 1;
        }
        return 1;
    }

    private static int Buffers()
    {
        if (saveBuf == 0)
        {
            saveBuf = FsMem.AllocFrame();
            workBuf = FsMem.AllocFrame();
        }
        if (saveBuf == 0 || workBuf == 0)
            return -1;
        return 0;
    }

    // DiskTestOps.DRIVER_CRASH (`test ahci`): the driver dies on a request -
    // that one is EIO, its successor (another pid) serves the next one, with
    // the same disk. All inside one request of this server: nobody else sees
    // the gap. inRecovery 1: it dies with the port stopped in the middle of its
    // own recovery (after a real command error) - its successor brings the port
    // up from there. 0, or the step that failed.
    // The USB disk (`test usbdisk`): mode 0 ends once the driver died (steps 1 -
    // 3); the test waits for the new one outside, then mode 2: the rest (steps 4 -
    // 7: 4 = not served yet, asked again). Mode 3: the same as
    // 0 for a driver whose disk is offline (`test usbdisk` G: an endpoint that
    // did not stop) - its read must fail (8); the successor is compared with
    // what mode 0 saw (the count, sector 0).
    private static int crashPid0;
    private static long crashCount;

    private static int DriverCrash(int inRecovery)
    {
        drv.SetBudget(0);                        // (a driver started anew: more than one wait)
        if (Buffers() != 0)
            return 100;
        if (inRecovery == 2)
            return CrashAfter(crashPid0, crashCount);
        if (inRecovery == 3)
        {
            if (drvSvc != M12.Abi.SyscallABI.SVC_USB || crashCount == 0)
                return 9;
            if (drv.Read(0, 1, workBuf) != -1)
                return 8;                        // the disk is offline
            crashPid0 = SVC.Pid(drvSvc);
            if (drv.Private(DrvOps.CRASH, 0) != 0)
                return 2;
            drv.Read(0, 1, workBuf);             // the driver dies on it
            return 0;
        }
        long count = SectorCount();
        int pid0 = SVC.Pid(drvSvc);
        if (drv.Read(0, 1, saveBuf) != 0)
            return 1;
        if (inRecovery != 0)
        {
            if (drv.Private(DrvOps.BAD_READ, 1) != -1)
                return 2;                        // the driver died in the recovery
        }
        else
        {
            if (drv.Private(DrvOps.CRASH, 0) != 0)
                return 2;
            if (drv.Read(0, 1, workBuf) != -1)
                return 3;                        // the driver died on it
        }
        if (drvSvc == M12.Abi.SyscallABI.SVC_USB)
        {
            crashPid0 = pid0;
            crashCount = count;
            return 0;
        }
        return CrashAfter(pid0, count);
    }

    // DriverCrash after the driver died: the new one (another pid) reads the
    // same disk - sector 0 as before
    private static int CrashAfter(int pid0, long count)
    {
        if (drv.Read(0, 1, workBuf) != 0)
            return 4;                            // the new one reads
        if (SVC.Pid(drvSvc) == pid0)
            return 5;
        if (SectorCount() != count)
            return 6;
        int i = 0;
        while (i < 512)
        {
            if (FsMem.ReadU8(workBuf + i) != FsMem.ReadU8(saveBuf + i))
                return 7;
            i = i + 1;
        }
        return 0;
    }

    // DiskTestOps.DRIVER_HANG (`test ahci`): a command that never completes -
    // mode 1: nor does the device get ready again (the worst case: the whole of
    // RequestMs, then offline), 2: until a COMRESET (recovered). The driver must
    // answer by itself: EIO, the same process - DriverMs does not run out in the
    // middle of its recovery. HangShort: at limits HangDiv times shorter
    // (`test all`). Then the disk is up again and reads. How long the
    // request took, or the step that failed (negative).
    private static int DriverHang(int mode)
    {
        if (Buffers() != 0)
            return -100;
        drv.SetBudget(0);                        // (the one request that may take it all, and what follows)
        int pid0 = SVC.Pid(drvSvc);
        if (drv.Read(0, 1, workBuf) != 0)
            return -1;
        if (drv.Private(DrvOps.HANG, mode) != 1)
            return -2;
        long t0 = Sys.Uptime();
        int r = drv.Read(0, 1, workBuf);
        int dt = (int)(Sys.Uptime() - t0);
        int same = SVC.Pid(drvSvc) == pid0 ? 1 : 0;
        int wasReady = drv.Private(DrvOps.HANG, 0);
        int r2 = drv.Read(0, 1, workBuf);
        if (r != -1)
            return -3;
        if (same == 0)
            return -4;                           // it was restarted in the middle
        if (wasReady != ((mode & ~DiskTimes.HangShort) == 2 ? 1 : 0))
            return -5;
        if (r2 != 0)
            return -6;
        return dt;
    }

    // READV / WRITEV (BlkVec): checked on this unit, then the driver's - as one
    // request (`test fserr`'s injected failure counts it once). A write under the
    // simulated power cut: its sectors in list order, as far as the cut lets them
    // (the rest dropped silently, as WriteSectors does).
    private static long vecCut;

    private static int Vector(int op)
    {
        int k = RPCServer.Arg(RPC.H_B);
        long list = RPCServer.Path0();
        int total = BlkVec.Check(list, k, SectorCount());
        if (total < 0)
            return Capability.Fail(Capability.EINVAL);
        if (op == BlkDrvOps.READV)
        {
            if (DiskFaults.Injected(0) != 0 || drv.ReadV(k, list, RPCServer.Data()) != 0)
                return Capability.Fail(Capability.EIO);
            RPCServer.Wrote(RPCServer.Data(), total * BlkDrvOps.SECTOR);
            return 0;
        }
        if (DiskFaults.Injected(1) != 0)
            return Capability.Fail(Capability.EIO);
        if (vecCut == 0)
            vecCut = Heap.Alloc(BlkVec.MAX_SEGS * BlkVec.ENTRY);
        if (vecCut == 0)
            return Capability.Fail(Capability.EIO);
        int kk = 0;
        int cut = 0;
        int i = 0;
        while (i < k && cut == 0)
        {
            int n = BlkVec.Count(list, i);
            int m = 0;
            while (m < n && DiskFaults.CutGate() == 0)
                m = m + 1;
            if (m > 0)
            {
                BlkVec.Set(vecCut, kk, BlkVec.Lba(list, i), m);
                kk = kk + 1;
            }
            if (m < n)
                cut = 1;
            i = i + 1;
        }
        if (kk == 0)
            return 0;                            // the power is gone: reported done
        if (drv.WriteV(kk, vecCut, RPCServer.Data()) != 0)
            return Capability.Fail(Capability.EIO);
        return 0;
    }

    // DiskTestOps.VEC_TEST (`test ahci`): vectors on this unit, queued (ncq 1:
    // NCQ, the disk must have it) or not (multi-slot DMA commands). In a 64-sector
    // area near the disk's end (saved first, put back on every path): a base
    // pattern; a WRITEV of 12 ranges, not in disk order, read back whole; a READV of
    // the area in 20 ranges in reverse order; a WRITEV of 32 one-sector ranges (the
    // most a vector has: every slot, waves where the depth is less); refused
    // vectors (overlapping, past the end) write nothing; a vector the device
    // refuses (a range past its end, DrvOps.BAD_VEC: queued, an NCQ error) is
    // EIO and the port recovered - the next vector works. Queued: the commands
    // were issued as NCQ; MaxOut (reset for this test) <= 1 for one queued
    // command alone and never more than a wave; all completed but the 4 of the
    // refused one. Whether the disk was seen holding two or more at once is
    // required on the harness's slow test disk only (SlowTestDisk, step 42) and
    // printed elsewhere: QEMU completes a queued command from the host's cache in
    // microseconds, usually before the driver's first look, so it can not be
    // observed reliably on another disk (0 on one unit, >= 2 on the
    // other, same run). 0, or the step that failed.
    private static nint vSave, vWant, vData, vList;

    // 1 = this unit is the harness's slow test disk: an AHCI disk whose serial
    // number begins "m12slow" (build/m12vm.py disk4.img, QEMU throttling - its
    // requests are held back, so queued commands stay in the disk; nothing in
    // Magnos is slower for it). There `test ahci` requires the disk to be seen
    // holding several queued commands at once; on any other disk it is only
    // reported (QEMU completes them before the driver looks).
    private static int SlowTestDisk()
    {
        int a = drv.Private(DrvOps.STATS, 13);
        int b = drv.Private(DrvOps.STATS, 14);
        // "m12s" "low" (little-endian: the first character in the low byte)
        if (a == 0x7332316D && (b & 0xFFFFFF) == 0x776F6C)
            return 1;
        return 0;
    }

    private static int VecTest(int ncq)
    {
        drv.SetBudget(0);
        if (MayWrite() == 0)
            return TestDisk.REFUSED;
        if (vSave == 0)
        {
            vSave = Heap.Alloc(64 * 512);
            vWant = Heap.Alloc(64 * 512);
            vData = Heap.Alloc(BlkDrvOps.MAX_SECTORS * 512);
            vList = Heap.Alloc(BlkVec.MAX_SEGS * BlkVec.ENTRY);
        }
        if (vSave == 0 || vWant == 0 || vData == 0 || vList == 0)
            return 100;
        long count = SectorCount();
        if (count < 256)
            return 101;
        int depth = drv.Private(DrvOps.NCQ, ncq);
        if (ncq != 0 && depth <= 0)
        {
            drv.Private(DrvOps.NCQ, 1);
            return 102;                          // the disk (or HBA) has no NCQ
        }
        int ncq0 = drv.Private(DrvOps.STATS, 1);
        int done0 = drv.Private(DrvOps.STATS, 11);
        long b = (count - 128) & ~7L;
        // MaxOut (STATS 2: the most queued commands the disk was seen holding at
        // one look) is this test's own: reset; then one queued command alone
        // can not show more than 1
        if (drv.Private(DrvOps.STATS, 12) != 0 || drv.Private(DrvOps.STATS, 2) != 0)
        {
            drv.Private(DrvOps.NCQ, 1);
            return 43;
        }
        BlkVec.Set(vList, 0, b, 8);
        if (drv.ReadV(1, vList, vData) != 0 || drv.Private(DrvOps.STATS, 2) > 1)
        {
            drv.Private(DrvOps.NCQ, 1);
            return 44;
        }
        drv.Private(DrvOps.STATS, 12);
        if (drv.Read(b, 64, vSave) != 0)
        {
            drv.Private(DrvOps.NCQ, 1);
            return 1;
        }
        int r = VecSteps(b, ncq);
        if (r == 0)
        {
            int issued = drv.Private(DrvOps.STATS, 1) - ncq0;
            int completed = drv.Private(DrvOps.STATS, 11) - done0;
            int maxOut = drv.Private(DrvOps.STATS, 2);
            int wave = depth < BlkVec.MAX_SEGS ? depth : BlkVec.MAX_SEGS;
            if (ncq != 0 && issued < 64)
                r = 40;                          // the vectors' commands went queued
            else if (ncq == 0 && (issued != 0 || maxOut != 0))
                r = 41;                          // ... or not at all
            else if (ncq != 0 && maxOut > wave)
                r = 45;                          // never more than a wave (the depth, the longest vector)
            else if (ncq != 0 && issued - completed != 4)
                r = 46;                          // completed: all but BAD_VEC's 4 (one failed wave)
            int slow = SlowTestDisk();
            if (r == 0 && ncq != 0 && slow != 0 && maxOut < 2)
                r = 42;                          // the slow test disk: several at once required
            if (ncq != 0)
            {
                Console.Write(drvName);
                Console.Write(": vector test: queued commands issued {0}, completed {1}, the most the disk held at one look {2}", issued, completed, maxOut);
                if (maxOut >= 2)
                    Console.WriteLine(slow != 0 ? " - several at once observed (the slow test disk: required)" : " - several at once observed");
                else if (slow != 0)
                    Console.WriteLine(" - several at once NOT observed on the slow test disk: FAILED");
                else
                    Console.WriteLine(" - several at once NOT observed (limitation: completed before the driver looked)");
            }
        }
        drv.Private(DrvOps.NCQ, 1);
        if (drv.Write(b, 64, vSave) != 0 || drv.Flush() != 0 || drv.Read(b, 64, vData) != 0 || RwSame(vData, vSave, 64) == 0)
        {
            Console.Write(drvName);
            Console.WriteLine(": CRITICAL - the vector test could not put its 64 sectors back (its own step {0})", r);
            return 90;
        }
        return r;
    }

    private static int VecWord(long lba, int i, int salt)
    {
        return (int)lba * 977 + salt * 131 + i + 0x3C000000;
    }

    // ranges (offset in the area, sectors) into the list, their data (salt) into
    // vData and vWant (write 1) - or just the list (write 0)
    private static int VecList(long b, int[] offs, int[] ns, int write, int salt)
    {
        int at = 0;
        int i = 0;
        while (i < offs.Length)
        {
            BlkVec.Set(vList, i, b + offs[i], ns[i]);
            if (write != 0)
            {
                int j = 0;
                while (j < ns[i] * 128)
                {
                    int w = VecWord(b + offs[i] + j / 128, j % 128, salt);
                    FsMem.WriteU32(vData + (at + j / 128) * 512 + (j % 128) * 4, w);
                    FsMem.WriteU32(vWant + (offs[i] + j / 128) * 512 + (j % 128) * 4, w);
                    j = j + 1;
                }
            }
            at = at + ns[i];
            i = i + 1;
        }
        return offs.Length;
    }

    private static int VecSteps(long b, int ncq)
    {
        // a base pattern of its own in the whole area (plain writes)
        int i = 0;
        while (i < 64 * 128)
        {
            FsMem.WriteU32(vWant + i * 4, VecWord(b + i / 128, i % 128, 1));
            i = i + 1;
        }
        if (drv.Write(b, 64, vWant) != 0)
            return 2;
        if (drv.Read(b, 64, vData) != 0 || RwSame(vData, vWant, 64) == 0)
            return 3;
        // WRITEV: 12 ranges, not in disk order, 32 sectors
        int[] wo = new int[] { 40, 2, 20, 60, 10, 30, 48, 0, 14, 26, 36, 56 };
        int[] wn = new int[] { 3, 1, 5, 4, 2, 1, 6, 1, 3, 2, 2, 2 };
        int k = VecList(b, wo, wn, 1, 2);
        if (drv.WriteV(k, vList, vData) != 0)
            return 4;
        if (drv.Read(b, 64, vData) != 0 || RwSame(vData, vWant, 64) == 0)
            return 5;
        // READV: the whole area in 20 ranges, the last first
        int[] ro = new int[] { 61, 57, 55, 49, 45, 42, 40, 39, 36, 31, 27, 25, 22, 21, 15, 13, 9, 8, 3, 0 };
        int[] rn = new int[] { 3, 4, 2, 6, 4, 3, 2, 1, 3, 5, 4, 2, 3, 1, 6, 2, 4, 1, 5, 3 };
        k = VecList(b, ro, rn, 0, 0);
        if (drv.ReadV(k, vList, vData) != 0)
            return 6;
        int at = 0;
        i = 0;
        while (i < k)
        {
            if (RwSame(vData + at * 512, vWant + ro[i] * 512, rn[i]) == 0)
                return 7;
            at = at + rn[i];
            i = i + 1;
        }
        // WRITEV: 32 one-sector ranges (every other sector), read back whole
        int[] so = new int[32];
        int[] sn = new int[32];
        i = 0;
        while (i < 32)
        {
            so[i] = 62 - i * 2;
            sn[i] = 1;
            i = i + 1;
        }
        k = VecList(b, so, sn, 1, 3);
        if (drv.WriteV(k, vList, vData) != 0)
            return 8;
        if (drv.Read(b, 64, vData) != 0 || RwSame(vData, vWant, 64) == 0)
            return 9;
        // refused: two ranges overlapping, a range past the end - nothing written
        BlkVec.Set(vList, 0, b + 5, 4);
        BlkVec.Set(vList, 1, b + 7, 2);
        if (drv.WriteV(2, vList, vData) != -1)
            return 10;
        BlkVec.Set(vList, 0, b, 1);
        BlkVec.Set(vList, 1, SectorCount() - 1, 2);
        if (drv.WriteV(2, vList, vData) != -1)
            return 11;
        if (drv.Read(b, 64, vData) != 0 || RwSame(vData, vWant, 64) == 0)
            return 12;
        // the device refuses one of its ranges: EIO, the port recovered - queued,
        // with one queued command alone after it (AHCI.QueueCheck)
        int qc0 = drv.Private(DrvOps.STATS, 18);
        if (drv.Private(DrvOps.BAD_VEC, 0) != -1)
            return 13;
        if (ncq != 0 && drv.Private(DrvOps.STATS, 18) != qc0 + 1)
            return 47;
        if (ncq != 0)
        {
            Console.Write(drvName);
            Console.WriteLine(": vector test: the queued check after the refused vector: its FIS reported tags {0} completed (1 = itself alone)", drv.Private(DrvOps.STATS, 19));
        }
        if (ncq == 0 && drv.Private(DrvOps.STATS, 18) != qc0)
            return 48;
        int[] go = new int[] { 50, 10 };
        int[] gn = new int[] { 8, 8 };
        k = VecList(b, go, gn, 0, 0);
        int rv14 = drv.ReadV(k, vList, vData);
        if (rv14 != 0 || RwSame(vData, vWant + 50 * 512, 8) == 0 || RwSame(vData + 8 * 512, vWant + 10 * 512, 8) == 0)
        {
            Console.Write(drvName);
            Console.WriteLine(": vector test step 14: read {0}, failed commands {1}, COMRESETs {2}", rv14, drv.Private(DrvOps.STATS, 5), drv.Private(DrvOps.STATS, 6));
            Console.Write(drvName);
            Console.WriteLine(": ... NCQ logs read {0}", drv.Private(DrvOps.STATS, 9));
            return 14;
        }
        return 0;
    }

    // ---- `test diskperf` (DiskTestOps.PERF): workloads on this unit. A
    // workload's ranges are planned first (PerfPlan, untimed: setup); then only
    // the requests themselves are timed, each on its own (microseconds), their
    // sum the I/O time - filling the data and building a vector's list between
    // two requests is not in it (it is in the wall time). Reads anywhere on the
    // disk; writes only in the write area (its last PerfArea sectors - saved
    // first, mode 10, put back last, mode 11), read back against the workload's
    // pattern (mode 12 + w). The workloads compared are the same ranges in the
    // same order (the same seed / scramble; PerfInfo 9 a hash of them):
    //   1 random 4 KB reads, one a request      2 the same 512, vectors of 15, not queued
    //   3 the same, vectors, queued (NCQ)       4 random 512 B reads, vectors of 32, queued
    //   5 sequential reads, 120 sectors a request (the first 16 MiB)
    //   6 random 4 KB writes, one a request     7 the same 512, vectors, not queued
    //   8 the same, vectors, queued
    //   9 one read whose interrupt never comes (DrvOps.LOSE_IRQ)
    //   40 + w: workload w polled (DrvOps.POLL: no interrupt, the driver looks)
    //   30: PerfPickTest (the range picker's own cases)
    // PerfInfo k: 0 requests, 1 the driver's CPU ms, 2 this server's, 3 the worst
    // request (us), 4 failed requests, 5 the driver's sleeps for an interrupt that
    // ended by time (AHCI STATS 10: a lost or late interrupt), 6 sectors moved,
    // 7 the I/O time (us, the requests' sum), 8 the setup (us), 9 the hash of the
    // ranges, 10 the wall time (us, setup not in it), 11 the most queued commands
    // the disk held at once (AHCI STATS 2, reset first).
    private const int PerfArea = 4096;           // 2 MiB
    private const int PerfReads = 512;           // 4 KB ranges a 4 KB workload
    private const int PerfVec4K = BlkDrvOps.MAX_SECTORS / 8;     // 15 ranges of 4 KB a vector
    private static int pOps, pDrv, pSrv, pWorst, pErr, pSlice, pSectors, pIoUs, pSetupUs, pWallUs, pHash, pMaxOut;
    private static nint pBuf, pList, pSave;
    private static int pSeed;
    private static long[] pLba;                  // the workload's ranges (starts), in the order issued
    private static int pN;                       // ... how many
    private static int pSize;                    // ... sectors each
    private static int pPer;                     // ... ranges a request (1 = single requests)

    private static int Cpu(int pid)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_PROC, 16, pid);
    }

    private static int PerfRand(int range)
    {
        pSeed = pSeed * 1103515245 + 12345;
        int v = (pSeed >> 8) & 0x7FFFFF;
        return v % range;
    }

    private static int PerfInfo(int k)
    {
        int[] v = new int[] { pOps, pDrv, pSrv, pWorst, pErr, pSlice, pSectors, pIoUs, pSetupUs, pHash, pWallUs, pMaxOut };
        if (k < 0 || k >= v.Length)
            return -1;
        return v[k];
    }

    private static int PerfWord(long lba, int i, int w)
    {
        return (int)lba * 2654435 + w * 40503 + i;
    }

    // 1 = [a, a + size) shares no sector with any of arr[from .. from + k - 1]
    // (each `size` sectors too): adjacent ranges are fine
    private static int PerfFree(long[] arr, int from, int k, long a, int size)
    {
        int j = 0;
        while (j < k)
        {
            long b = arr[from + j];
            if (a < b + size && b < a + size)
                return 0;
            j = j + 1;
        }
        return 1;
    }

    // A start for a range of `size` sectors - a multiple of `align`, the range
    // inside [0, limit) - overlapping none of arr[from .. from + k - 1]: 16
    // random tries, then the first free start by a scan (deterministic, and it
    // ends: there are at most k taken). -1 when there is none.
    private static long PerfPick(long[] arr, int from, int k, int size, long limit, int align)
    {
        if (size < 1 || align < 1 || limit < size)
            return -1;
        long starts = (limit - size) / align + 1;            // 0, align, ... with start + size <= limit
        int span = starts > 0x7FFFFF ? 0x7FFFFF : (int)starts;   // PerfRand's range
        int t = 0;
        while (t < 16)
        {
            long a = (long)PerfRand(span) * align;
            if (PerfFree(arr, from, k, a, size) != 0)
                return a;
            t = t + 1;
        }
        pickScans = pickScans + 1;
        long s = 0;
        while (s < starts)
        {
            if (PerfFree(arr, from, k, s * align, size) != 0)
                return s * align;
            s = s + 1;
        }
        return -1;
    }

    private static int pickScans;                // PerfPick: picks that needed the scan (every random try taken)

    // mode 30: the picker's cases - 0, or the one that failed
    private static int PerfPickTest(long count)
    {
        long[] t = new long[256];
        pSeed = 777;
        // 1 adjacent ranges are accepted, a shared sector is not
        t[0] = 8;
        if (PerfFree(t, 0, 1, 0, 8) == 0 || PerfFree(t, 0, 1, 16, 8) == 0)
            return 1;
        if (PerfFree(t, 0, 1, 4, 8) != 0 || PerfFree(t, 0, 1, 15, 8) != 0 || PerfFree(t, 0, 1, 1, 8) != 0)
            return 2;
        // 3 a collision, then a free place: 4 places, 3 taken (not in order) -
        // the one free place found by the random tries (no scan)
        t[0] = 8;
        t[1] = 16;
        t[2] = 0;
        int scans = pickScans;
        if (PerfPick(t, 0, 3, 8, 32, 8) != 24 || pickScans != scans)
            return 3;
        // 4 no room: every place taken - and a limit that is not a multiple
        t[3] = 24;
        if (PerfPick(t, 0, 4, 8, 32, 8) != -1 || PerfPick(t, 0, 3, 8, 30, 8) != -1 || PerfPick(t, 0, 0, 8, 7, 8) != -1)
            return 4;
        // 5 fill a region of exactly 32 places: all found, none overlapping,
        // each inside it; the 33rd: no room
        int i = 0;
        while (i < 32)
        {
            t[i] = PerfPick(t, 0, i, 8, 256, 8);
            if (t[i] < 0 || t[i] > 256 - 8 || t[i] % 8 != 0)
                return 5;
            i = i + 1;
        }
        i = 0;
        while (i < 32)
        {
            if (PerfFree(t, 0, i, t[i], 8) == 0)
                return 6;
            i = i + 1;
        }
        if (PerfPick(t, 0, 32, 8, 256, 8) != -1)
            return 7;
        // 9 collision after collision: 256 places, all but one taken (place
        // 100) - every one of the 16 random tries hits a taken one (this seed:
        // the scan ran), and the scan finds the free one
        i = 0;
        while (i < 255)
        {
            t[i] = (i < 100 ? i : i + 1) * 8;
            i = i + 1;
        }
        pSeed = 777;
        scans = pickScans;
        if (PerfPick(t, 0, 255, 8, 2048, 8) != 800 || pickScans != scans + 1)
            return 9;
        // 8 on this disk: inside it, whatever the start
        pSeed = 777;
        i = 0;
        while (i < 32)
        {
            t[i] = PerfPick(t, 0, i, 8, count, 8);
            if (t[i] < 0 || t[i] + 8 > count)
                return 8;
            i = i + 1;
        }
        return 0;
    }

    // a workload's ranges into pLba (setup, untimed): 0, or -1 when no set of
    // ranges, none overlapping another of its request, fits
    private static int PerfPlan(int mode, long count, long area)
    {
        if (pLba == null)
            pLba = new long[PerfArea];
        pPer = 1;
        pSize = 8;
        if (mode == 1 || mode == 2 || mode == 3 || mode == 4 || mode == 9)
        {
            // random: the same seed for 1 - 3 (the same ranges); per vector none overlapping
            pSeed = mode == 4 ? 1004 : (mode == 9 ? 1009 : 1001);
            pSize = mode == 4 ? 1 : 8;
            pN = mode == 4 ? PerfReads * 2 : (mode == 9 ? 1 : PerfReads);
            int group = mode == 4 ? BlkVec.MAX_SEGS : PerfVec4K;
            pPer = mode == 2 || mode == 3 ? PerfVec4K : (mode == 4 ? BlkVec.MAX_SEGS : 1);
            int i = 0;
            while (i < pN)
            {
                int from = i - i % group;
                long a = PerfPick(pLba, from, i - from, pSize, count, pSize);
                if (a < 0)
                    return -1;
                pLba[i] = a;
                i = i + 1;
            }
            return 0;
        }
        if (mode == 5)
        {
            pSize = BlkDrvOps.MAX_SECTORS;
            long end = count < 32768 ? count : 32768;
            pN = (int)(end / pSize);
            int i = 0;
            while (i < pN)
            {
                pLba[i] = (long)i * pSize;
                i = i + 1;
            }
            return pN > 0 ? 0 : -1;
        }
        if (mode >= 6 && mode <= 8)
        {
            // every 4 KB block of the write area once, scrambled (197 and 512 coprime)
            pN = PerfArea / 8;
            pPer = mode == 6 ? 1 : PerfVec4K;
            int i = 0;
            while (i < pN)
            {
                pLba[i] = area + (long)((i * 197) % pN) * 8;
                i = i + 1;
            }
            return 0;
        }
        return -1;
    }

    private static int Perf(int mode)
    {
        drv.SetBudget(0);
        if (pBuf == 0)
        {
            pBuf = Heap.Alloc(BlkDrvOps.MAX_SECTORS * 512);
            pList = Heap.Alloc(BlkVec.MAX_SEGS * BlkVec.ENTRY);
        }
        if (pBuf == 0 || pList == 0)
            return -100;
        long count = SectorCount();
        if (count < PerfArea * 4)
            return -101;
        long area = (count - PerfArea) & ~7L;
        if ((mode == 10 || mode == 11) && MayWrite() == 0)
            return TestDisk.REFUSED;             // its write area: not on this disk
        if (mode == 10)
        {
            if (pSave == 0)
                pSave = Heap.Alloc(PerfArea * 512);
            if (pSave == 0)
                return -102;
            return drv.Read(area, PerfArea, pSave);
        }
        if (mode == 11)
        {
            if (pSave == 0)
                return -103;
            if (drv.Write(area, PerfArea, pSave) != 0 || drv.Flush() != 0)
                return -1;
            return 0;
        }
        if (mode >= 12 && mode < 24)
            return PerfVerify(area, mode - 12);
        if (mode == 30)
            return PerfPickTest(count);
        if (mode == 31)
            return SlowTestDisk();               // not a disk to measure (`test diskperf` picks another)
        int poll = 0;
        if (mode >= 40 && mode < 50)
        {
            poll = 1;
            mode = mode - 40;
        }
        if (mode < 1 || mode > 9)
            return -105;
        int write = mode >= 6 && mode <= 8 ? 1 : 0;
        if (write != 0 && MayWrite() == 0)
            return TestDisk.REFUSED;
        if (write != 0 && pSave == 0)
            return -104;                         // the area is saved first (mode 10)
        // setup: the ranges (and the counters), not timed with the I/O
        int u0 = SVC.RunTimeUs();
        if (PerfPlan(mode, count, area) != 0)
            return -106;
        pHash = 0;
        int i = 0;
        while (i < pN)
        {
            pHash = pHash * 31 + (int)pLba[i] * 7 + pSize;
            i = i + 1;
        }
        pSetupUs = SVC.RunTimeUs() - u0;
        int ncq = mode == 2 || mode == 7 ? 0 : 1;
        drv.Private(DrvOps.NCQ, ncq);
        if (poll != 0)
            drv.Private(DrvOps.POLL, 1);
        drv.Private(DrvOps.STATS, 12);
        int me = Sys.GetPid();
        int dpid = SVC.Pid(drvSvc);
        int d0 = Cpu(dpid);
        int s0 = Cpu(me);
        int e0 = drv.Private(DrvOps.STATS, 10);
        pOps = 0;
        pErr = 0;
        pWorst = 0;
        pIoUs = 0;
        pSectors = 0;
        int w0 = SVC.RunTimeUs();
        if (mode == 9)
            drv.Private(DrvOps.LOSE_IRQ, 1);
        int bad = 0;
        i = 0;
        while (i < pN && bad == 0)
        {
            int k = pN - i < pPer ? pN - i : pPer;
            int j = 0;
            while (j < k)
            {
                if (pPer > 1)
                    BlkVec.Set(pList, j, pLba[i + j], pSize);
                if (write != 0)
                    PerfFill(j * pSize, pLba[i + j], mode);
                j = j + 1;
            }
            if (pPer > 1 && BlkVec.Check(pList, k, count) < 0)
                bad = 1;                         // a plan the contract refuses: a setup error, not the disk's
            else
                PerfReq(write, k, pLba[i]);
            i = i + k;
        }
        pWallUs = SVC.RunTimeUs() - w0;
        pDrv = Cpu(dpid) - d0;
        pSrv = Cpu(me) - s0;
        pSlice = e0 >= 0 ? drv.Private(DrvOps.STATS, 10) - e0 : 0;
        pMaxOut = drv.Private(DrvOps.STATS, 2);
        if (poll != 0)
            drv.Private(DrvOps.POLL, 0);
        drv.Private(DrvOps.NCQ, 1);
        if (bad != 0)
            return -107;
        return pIoUs;
    }

    // a 4 KB block's pattern (workload w) into pBuf at sector `at`; a 512 B one
    // when the workload's ranges are single sectors
    private static void PerfFill(int at, long lba, int w)
    {
        int i = 0;
        while (i < pSize * 128)
        {
            FsMem.WriteU32(pBuf + at * 512 + i * 4, PerfWord(lba + i / 128, i % 128, w));
            i = i + 1;
        }
    }

    // one request (k ranges from pLba / pList), timed on its own
    private static void PerfReq(int write, int k, long lba)
    {
        int t = SVC.RunTimeUs();
        int r;
        if (pPer == 1)
            r = write != 0 ? drv.Write(lba, pSize, pBuf) : drv.Read(lba, pSize, pBuf);
        else
            r = write != 0 ? drv.WriteV(k, pList, pBuf) : drv.ReadV(k, pList, pBuf);
        int dt = SVC.RunTimeUs() - t;
        pIoUs = pIoUs + dt;
        if (dt > pWorst)
            pWorst = dt;
        pOps = pOps + 1;
        pSectors = pSectors + k * pSize;
        if (r != 0)
            pErr = pErr + 1;
    }

    // the write area holds workload w's pattern: 0, or the first bad 4 KB block + 1
    private static int PerfVerify(long area, int w)
    {
        int b = 0;
        while (b < PerfArea / 8)
        {
            if (drv.Read(area + b * 8L, 8, pBuf) != 0)
                return b + 1;
            int i = 0;
            while (i < 8 * 128)
            {
                if (FsMem.ReadU32(pBuf + i * 4) != PerfWord(area + b * 8L + i / 128, i % 128, w))
                    return b + 1;
                i = i + 1;
            }
            b = b + 1;
        }
        return 0;
    }

    // DiskTestOps.UNIT_TEST (`test ahci`, two disks on one controller): each disk
    // is a port of its own - its state, DMA and recovery. This unit is taken
    // offline (its port stopped, DrvOps.OFFLINE): its reads are EIO - and unit
    // `other` goes on: read, its sectors written and read back (RwTest's area,
    // saved and put back), ready all along. (Not a test disk: TestDisk.REFUSED,
    // this one not taken offline.) Then this one is brought up again and
    // reads. All in one request of this server. 0, or the step that failed.
    private static int UnitTest(int other)
    {
        drv.SetBudget(0);
        if (Buffers() != 0)
            return 100;
        int u = drv.Unit;
        if (other == u || other < 0 || other >= drv.Units())
            return 101;
        int r = 0;
        drv.Unit = other;
        drv.Private(BlkDrvOps.INFO, 0);
        if (drv.StateWord(TestDisk.MARK) != 1)
            r = TestDisk.REFUSED;                // its sectors are written below: not on this disk
        else if (drv.StateWord(0) != 1 || drv.Read(0, 8, workBuf) != 0)
            r = 1;                               // the other disk works before
        drv.Unit = u;
        if (r == 0 && drv.Private(DrvOps.OFFLINE, 1) != 0)
            r = 2;
        if (r == 0 && drv.Read(0, 1, workBuf) != -1)
            r = 3;                               // this one is offline: EIO
        if (r == 0 && drv.StateWord(0) != 0)
            r = 4;
        drv.Unit = other;
        drv.Private(BlkDrvOps.INFO, 0);          // its state words (its size: RwTest's area) - the last call was the other unit's
        if (r == 0)
        {
            int rw = RwTest();                   // the other one: written and read back
            if (rw != 0)
                r = 10 + rw;
        }
        if (r == 0 && (drv.Read(0, 8, workBuf) != 0 || drv.StateWord(0) != 1))
            r = 5;
        drv.Unit = u;
        if (r == TestDisk.REFUSED)
        {
            drv.Private(BlkDrvOps.INFO, 0);      // this unit was not touched: its state words back
            return r;
        }
        if (drv.Private(DrvOps.OFFLINE, 0) != 0 && r == 0)
            r = 6;                               // (always: never left offline)
        if (r == 0 && (drv.Read(0, 1, workBuf) != 0 || drv.StateWord(0) != 1))
            r = 7;
        return r;
    }

    // DiskTestOps.HIGH_TEST (`test lba48`, through VFS: SYS_FAT_CRASH 10): the
    // sectors no LBA28 command reaches, written and read back with their own
    // patterns - a 2-sector request across 2^28, the disk's last sector, an
    // 8-sector one past 2^28 - each also read alone; their contents saved
    // first and put back. 0 = all held, TestDisk.REFUSED not a test disk, -2 the disk does not reach past 2^28
    // sectors (nothing to test), -3 no LBA48, else the failed step. (As
    // the removed ATAServer.HighTest.)
    private static long saveBuf;
    private static long workBuf;

    private static int HighTest()
    {
        if (drv.StateWord(5) == 0)
            return -3;
        long count = SectorCount();
        if (count < (1L << 28) + 64)
            return -2;
        if (MayWrite() == 0)
            return TestDisk.REFUSED;
        if (Buffers() != 0)
            return 100;
        int r = HighOne((1L << 28) - 1, 2, 10);
        if (r == 0)
            r = HighOne(count - 1, 1, 20);
        if (r == 0)
            r = HighOne((1L << 28) + 32, 8, 30);
        return r;
    }

    // One range: saved, overwritten with a pattern, checked - and its saved
    // contents put back on EVERY path once the save read worked (a failed
    // step too). A failed put-back is reported on the console (the sectors'
    // old data is lost) and returns step + 7.
    private static int HighOne(long lba, int n, int step)
    {
        if (ReadSectors(lba, n, saveBuf) != 0)
            return step + 1;
        int r = HighSteps(lba, n, step);
        if (WriteSectors(lba, n, saveBuf) != 0 || Flush() != 0)
        {
            Console.Write(drvName);
            Console.Write(": CRITICAL - the high-sector test could not restore LBA ");
            Console.Write((int)lba);
            Console.Write(" (");
            Console.Write(n);
            Console.WriteLine(" sectors): their old contents are lost");
            return step + 7;
        }
        return r;
    }

    private static int HighSteps(long lba, int n, int step)
    {
        Pattern(lba, n, 0);
        if (WriteSectors(lba, n, workBuf) != 0)
            return step + 2;
        Pattern(lba, n, 1);
        if (ReadSectors(lba, n, workBuf) != 0)
            return step + 3;
        if (Matches(lba, n) == 0)
            return step + 4;
        Pattern(lba, n, 1);
        if (ReadSectors(lba, 1, workBuf) != 0 || Matches(lba, 1) == 0)
            return step + 5;
        return 0;
    }

    private static int Word(long lba, int k, int i, int other)
    {
        int w = (int)(lba + k) * 131 + (int)((lba + k) >> 32) * 7 + i;
        return other != 0 ? ~w : w;
    }

    private static void Pattern(long lba, int n, int other)
    {
        int k = 0;
        while (k < n)
        {
            int i = 0;
            while (i < 128)
            {
                FsMem.WriteU32(workBuf + k * 512 + i * 4, Word(lba, k, i, other));
                i = i + 1;
            }
            k = k + 1;
        }
    }

    private static int Matches(long lba, int n)
    {
        int k = 0;
        while (k < n)
        {
            int i = 0;
            while (i < 128)
            {
                if (FsMem.ReadU32(workBuf + k * 512 + i * 4) != Word(lba, k, i, 0))
                    return 0;
                i = i + 1;
            }
            k = k + 1;
        }
        return 1;
    }
}
