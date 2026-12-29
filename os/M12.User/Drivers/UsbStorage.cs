namespace M12.User;

/// <summary>
/// The USB disk in DRV/XHCI.ELF: a mass-storage device (class 8)
/// that speaks SCSI (subclass 6) over Bulk-Only Transport (protocol 0x50 -
/// every USB stick and USB hard disk; UAS-only disks are not used), on a root
/// port of the xHCI controller or behind a hub, its first logical unit,
/// 512-byte sectors. Every such disk (up to MaxDisks) is a unit of its own.
///
/// Bulk-Only (USB Mass Storage Class, Bulk-Only Transport 1.0): every SCSI
/// command is three transfers - a 31-byte Command Block Wrapper on the bulk
/// OUT endpoint, the data (in or out, at most the 64 KiB buffer: one TRB), a
/// 13-byte Command Status Wrapper on the bulk IN endpoint (since 1.2.0 the CBW
/// and the data queued at once, the CSW once the data is done: Pipe). The CSW says good
/// (0), failed (1: the device's sense data says why - REQUEST SENSE), or phase
/// error (2). The transport fails when a transfer does not complete in time,
/// ends in an error, or the CSW is not valid (its signature, its tag, 13
/// bytes): then the reset recovery (BOT 5.3.4) - Bulk-Only Mass Storage Reset
/// on EP0, CLEAR_FEATURE(ENDPOINT_HALT) of both bulk endpoints, and on the
/// host's side both endpoints dropped and added again (fresh rings, the data
/// toggles back at 0). A STALL in the data stage or on the CSW is the device's
/// way to end a transfer early: the halt is cleared (Reset Endpoint, a new
/// dequeue pointer, CLEAR_FEATURE) and the CSW read (again). A recovery that
/// fails: the disk is offline (every request EIO). A failed command is never
/// retried (EIO), as in the other disk drivers.
///
/// SCSI: INQUIRY (a direct-access device), TEST UNIT READY (up to 5 s, the
/// sense read between - a unit attention, a disk spinning up), READ CAPACITY
/// (10; 16 when the disk has 2^32 sectors or more), READ / WRITE (10; 16 past
/// LBA 2^32), SYNCHRONIZE CACHE (10; a disk that refuses it - ILLEGAL REQUEST -
/// has nothing to flush).
///
/// Time: as the other disk drivers, one request ends within
/// DiskTimes.RequestMs (Begin): a command's transfers wait at most CommandMs together, the
/// recovery ResetMs; a request with no time left for a recovery puts it off to
/// the start of the next one. The waits count the running time (SVC.RunTime)
/// (this process is the service SVC_USB).
///
/// Served to SRV/USBDISK.ELF (SVC_USB_DISK, Servers/UsbDiskServer.cs ->
/// DiskServer.cs) over RPC: this process is the service SVC_USB (a boot
/// module) and waits for the RPC port, the controller's interrupt and its
/// mailbox at once (SYS_NOTIFY_WAIT flags 1 | 2).
/// </summary>
public static partial class xHCI
{
    private const int CbwSig = 0x43425355;       // "USBC"
    private const int CswSig = 0x53425355;       // "USBS"
    private const int MaxSecs = BlkDrvOps.MAX_SECTORS;   // a request: 120 sectors (60 KiB <= the buffer)
    private const int CcBabble = 3;
    private const int CcTransaction = 4;

    // The disks (every USB disk, up to MaxDisks - unit u is the
    // u-th found; until then the first one only). The fields below are those of
    // unit cu (DiskSel loads them, saves the one before); a request names its
    // unit (RPC.H_D), as the AHCI driver's ports.
    private static int disks;                    // units set up
    private static int cu = -1;                  // the unit the fields below are of, -1 none
    private static int[] uRec, uSlot, uIfc, uEpIn, uEpOut, uDciIn, uDciOut, uMpsIn, uMpsOut, uReady, uLater, uDead;
    private static long[] uSectors;
    private static int[] uMark;

    private static int diskSlot;                 // the disk's slot (its transfers' events), 0 none
    private static int diskRec = -1;
    private static int dIfc;                     // its interface
    private static int epIn, epOut;              // its bulk endpoints' addresses
    private static int dciIn, dciOut;            // ... and DCIs
    private static int mpsIn, mpsOut;
    private static int dReady;                   // 1 = requests may be made
    private static long dSectors;
    private static int dMark;                    // 1 = a test disk (TestDisk: its serial number)
    private static int dTag;
    private static int[] cdb;
    private static int moved;                    // the last command's data bytes moved
    private static int senseKey, senseAsc, senseAscq;   // the last sense read
    private static int recoverLater;             // a recovery put off to the next request
    private static int dDead;                    // 1 = a reset recovery failed: offline until the driver starts again

    // the transfer awaited on a bulk endpoint
    private static long xferExpect;
    private static int xferDci;
    private static int xferDone, xferCode, xferResidue;
    private static int dropBulkBell;             // `test usbdisk`: the next bulk doorbell not rung
    private static int shortWaitMs;              // `test usbdisk`: the next transfer's wait (0 = the stage's)
    private static int badCbw;                   // `test usbdisk`: the next CBW's signature wrong

    // a command's transfers queued at once: 0 the CBW, 1 the
    // data, 2 the CSW - their TRBs (0: none awaited), endpoints, results
    private static long[] xfTrb;
    private static int[] xfDci, xfDone, xfCode, xfRes;
    private static int inOwed;                   // the CSW queued once the data is done

    // statistics (DrvOps.STATS 20 - 25, `test usbdisk`)
    public static int DiskCommands, DiskFailed, DiskResets, DiskStalls, DiskTimeouts, DiskLate, DiskConfigs;

    private static int reqEnd;                   // the request's end (Now)

    // ---- the units ----

    private static void DisksInit()
    {
        disks = 0;
        cu = -1;
        uRec = new int[MaxDisks];
        uSlot = new int[MaxDisks];
        uIfc = new int[MaxDisks];
        uEpIn = new int[MaxDisks];
        uEpOut = new int[MaxDisks];
        uDciIn = new int[MaxDisks];
        uDciOut = new int[MaxDisks];
        uMpsIn = new int[MaxDisks];
        uMpsOut = new int[MaxDisks];
        uReady = new int[MaxDisks];
        uLater = new int[MaxDisks];
        uDead = new int[MaxDisks];
        uSectors = new long[MaxDisks];
        uMark = new int[MaxDisks];
        xfTrb = new long[3];
        xfDci = new int[3];
        xfDone = new int[3];
        xfCode = new int[3];
        xfRes = new int[3];
    }

    // unit cu's fields back into its row
    private static void DiskSave()
    {
        if (cu < 0 || cu >= MaxDisks)
            return;
        uRec[cu] = diskRec;
        uSlot[cu] = diskSlot;
        uIfc[cu] = dIfc;
        uEpIn[cu] = epIn;
        uEpOut[cu] = epOut;
        uDciIn[cu] = dciIn;
        uDciOut[cu] = dciOut;
        uMpsIn[cu] = mpsIn;
        uMpsOut[cu] = mpsOut;
        uReady[cu] = dReady;
        uLater[cu] = recoverLater;
        uDead[cu] = dDead;
        uSectors[cu] = dSectors;
        uMark[cu] = dMark;
    }

    // requests from now on act on unit u (one set up: u < disks)
    private static void DiskSel(int u)
    {
        if (u >= 0 && u < disks && uRec[u] >= 0)
            CtrlSel(dCtrl[uRec[u]]);              // its controller
        if (u == cu)
            return;
        DiskSave();
        cu = u;
        diskRec = uRec[u];
        diskSlot = uSlot[u];
        dIfc = uIfc[u];
        epIn = uEpIn[u];
        epOut = uEpOut[u];
        dciIn = uDciIn[u];
        dciOut = uDciOut[u];
        mpsIn = uMpsIn[u];
        mpsOut = uMpsOut[u];
        dReady = uReady[u];
        recoverLater = uLater[u];
        dDead = uDead[u];
        dSectors = uSectors[u];
        dMark = uMark[u];
    }

    // 1 if slot s is a disk's (its transfer events go to DiskEvent: the one
    // awaited, or a late one)
    private static int IsDiskSlot(int s)
    {
        if (s <= 0)
            return 0;
        if (s == diskSlot && diskRec >= 0 && dCtrl[diskRec] == curCtl)
            return 1;
        int u = 0;
        while (u < disks)
        {
            if (uSlot[u] == s && uRec[u] >= 0 && dCtrl[uRec[u]] == curCtl)   // slots are a controller's own
                return 1;
            u = u + 1;
        }
        return 0;
    }

    // the current disk's CBW, CSW and data buffer (region offsets)
    private static long CbwOff() { return DevOff(diskRec) + DevCbw; }
    private static long CswOff() { return DevOff(diskRec) + DevCsw; }
    private static long DataOff() { return OffDisks + (long)cu * DataBytes; }

    // ---- time ----

    // the running time (a machine that stood still uses none of it): this
    // process is a system server (SVC_USB) from its start
    private static int Now()
    {
        return SVC.RunTime();
    }

    private static void Begin(int ms)
    {
        reqEnd = Now() + ms;
    }

    // a step of at most ms, never past the request's end
    private static int Stage(int ms)
    {
        int left = reqEnd - Now();
        return left < ms ? left : ms;
    }

    // ---- events, transfers ----

    // a transfer event of the disk's slot (xHCI.Event)
    private static void DiskEvent(int ep, long trb, int code, int residue)
    {
        int k = 0;
        while (k < 3)
        {
            if (xfTrb[k] != 0 && trb == xfTrb[k] && ep == xfDci[k] && xfDone[k] == 0)
            {
                xfCode[k] = code;
                xfRes[k] = residue;
                xfDone[k] = 1;
                return;
            }
            k = k + 1;
        }
        if (xferExpect == 0 || trb != xferExpect || ep != xferDci)
        {
            DiskLate = DiskLate + 1;             // a transfer abandoned (its stop), not the awaited one
            LateEvents = LateEvents + 1;
            return;
        }
        xferCode = code;
        xferResidue = residue;
        xferDone = 1;
    }

    // a queued command (Pipe) has something to act on: its CSW done, its CBW
    // failed, or its data done (the CSW owed)
    private static int PipeEvent()
    {
        if (xfDone[2] != 0)
            return 1;
        if (xfDone[0] != 0 && xfCode[0] != CcSuccess)
            return 1;
        if (xfDone[1] != 0 && inOwed != 0)
            return 1;
        return 0;
    }

    // the awaited transfer done (0; pipe 1: PipeEvent), or ms gone (-1): by the
    // interrupt, slices of at most 100 ms; polled without one
    private static int WaitXfer(int ms, int pipe)
    {
        int start = Now();
        int k = 0;
        while (true)
        {
            Poll();
            if (pipe != 0 ? PipeEvent() != 0 : xferDone != 0)
                return 0;
            int left = ms - (Now() - start);
            if (left <= 0)
                return -1;
            if (IrqBit != 0 && k >= 4)
            {
                if (left > 100)
                    left = 100;
                Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, left << 8, 0, 0);
            }
            else
                Sys.Yield();
            k = k + 1;
        }
    }

    // One bulk transfer (in = 1: device to host) of len bytes at region offset
    // off - one TRB (the data buffer never crosses 64 KiB). Its completion
    // code (xferResidue: the bytes not moved), or -2: not done in ms - then the
    // endpoint is stopped and its dequeue pointer set past it (it never runs).
    private static int Bulk(int dirIn, long off, int len, int ms)
    {
        int r = dirIn != 0 ? BulkInRing(diskRec) : BulkOutRing(diskRec);
        int dci = dirIn != 0 ? dciIn : dciOut;
        xferDone = 0;
        xferCode = 0;
        xferResidue = 0;
        xferDci = dci;
        long b = phys + off;
        long at = Enqueue(r, (int)b, (int)(b >> 32), len, (TrbNormal << 10) | (1 << 5) | (1 << 2));   // IOC, ISP
        xferExpect = at;
        if (dropBulkBell != 0)
            dropBulkBell = 0;
        else
            RingSlot(diskSlot, dci);
        if (shortWaitMs > 0)
        {
            ms = shortWaitMs;
            shortWaitMs = 0;
        }
        if (ms < 1)
            ms = 1;
        if (WaitXfer(ms, 0) != 0)
        {
            xferExpect = 0;
            DiskTimeouts = DiskTimeouts + 1;
            if (StopBulk(r, dci) == -2)
                DiskOff("a bulk endpoint did not stop");
            return -2;
        }
        xferExpect = 0;
        return xferCode;
    }

    // a bulk endpoint stopped (or reset, if it halted) and its dequeue pointer
    // set to the ring's next TRB: whatever was on it never runs. 0, -1 (stopped,
    // the pointer not set: the reset recovery gives it a fresh ring), or -2:
    // not confirmed stopped (StopEp) - the controller may still move data on
    // its ring and the disk's buffers: none of them is used again (DiskOff).
    private static int StopBulk(int r, int dci)
    {
        if (StopEp(diskSlot, OutOff(diskRec), dci) != 0)
            return -2;
        long deq = phys + ringOff[r] + ringIdx[r] * 16;
        if (Command((int)deq | ringPcs[r], (int)(deq >> 32), (TrbSetDequeue << 10) | (dci << 16) | (diskSlot << 24)) != CcSuccess)
            return -1;
        return 0;
    }

    // A bulk endpoint the device halted (STALL): on the host's side Reset
    // Endpoint (its sequence back at 0) and a dequeue pointer past the
    // transfer, on the device's CLEAR_FEATURE(ENDPOINT_HALT). 0 or -1.
    private static int ClearHalt(int dirIn)
    {
        int r = dirIn != 0 ? BulkInRing(diskRec) : BulkOutRing(diskRec);
        int dci = dirIn != 0 ? dciIn : dciOut;
        DiskStalls = DiskStalls + 1;
        if (Command(0, 0, (TrbResetEp << 10) | (dci << 16) | (diskSlot << 24)) != CcSuccess)
            return -1;
        long deq = phys + ringOff[r] + ringIdx[r] * 16;
        if (Command((int)deq | ringPcs[r], (int)(deq >> 32), (TrbSetDequeue << 10) | (dci << 16) | (diskSlot << 24)) != CcSuccess)
            return -1;
        Use(diskRec);
        if (Ok(Control(0x02, 1, 0, dirIn != 0 ? epIn : epOut, 0)) == 0)
            return -1;
        return 0;
    }

    // The bulk endpoints configured (Configure Endpoint): added (drop 0) or
    // dropped and added again (drop 1: the reset recovery - fresh rings, the
    // host's data toggles at 0, whatever state they were in). 0 or -1.
    private static int ConfigureBulk(int drop)
    {
        int bits = (1 << dciIn) | (1 << dciOut);
        int top = dciIn > dciOut ? dciIn : dciOut;
        ClearRing(BulkInRing(diskRec));
        ClearRing(BulkOutRing(diskRec));
        Zero(OffInput, 33 * ctxSize);
        M32(In(0), drop != 0 ? bits : 0);
        M32(In(0) + 4, 1 | bits);
        SlotCtx(diskRec, top, 0);
        BulkCtx(dciIn, 6, mpsIn, BulkInRing(diskRec));    // bulk IN
        BulkCtx(dciOut, 2, mpsOut, BulkOutRing(diskRec)); // bulk OUT
        long inPhys = phys + OffInput;
        DiskConfigs = DiskConfigs + 1;
        if (Command((int)inPhys, (int)(inPhys >> 32), (TrbConfigureEp << 10) | (diskSlot << 24)) != CcSuccess)
            return -1;
        return 0;
    }

    private static void BulkCtx(int dci, int type, int mps, int r)
    {
        long epc = In(dci + 1);
        long ring = phys + ringOff[r];
        M32(epc, 0);
        M32(epc + 4, (3 << 1) | (type << 3) | (mps << 16));    // CErr 3
        M32(epc + 8, (int)ring | 1);                           // DCS 1
        M32(epc + 12, (int)(ring >> 32));
        M32(epc + 16, 3072);                                   // average TRB length (bulk)
    }

    // ---- Bulk-Only ----

    private static void W8(long off, int v) { FsMem.WriteU8(mem + off, v); }
    private static int R8(long off) { return FsMem.ReadU8(mem + off); }

    // One SCSI command (cdb[0 .. n)) over Bulk-Only: CBW, data (len bytes, in or
    // out, at the data buffer), CSW. 0 good, 1 failed (CHECK CONDITION: the
    // sense says why), -1 the transport failed (recovered: the reset recovery,
    // or put off). moved: the data bytes moved.
    private static int Scsi(int n, int len, int dirIn)
    {
        DiskCommands = DiskCommands + 1;
        moved = 0;
        dTag = dTag + 1;
        M32(CbwOff(), badCbw != 0 ? 0x12345678 : CbwSig);
        badCbw = 0;
        M32(CbwOff() + 4, dTag);
        M32(CbwOff() + 8, len);
        W8(CbwOff() + 12, dirIn != 0 ? 0x80 : 0);
        W8(CbwOff() + 13, 0);                      // LUN 0
        W8(CbwOff() + 14, n);
        int i = 0;
        while (i < 16)
        {
            W8(CbwOff() + 15 + i, i < n ? cdb[i] : 0);
            i = i + 1;
        }
        int c = Pipe(len, dirIn);
        if (c == -1)
            return Transport();
        // a STALL on the CSW: the halt cleared, read once more (BOT 6.7.2)
        if (c == CcStall)
        {
            if (ClearHalt(1) != 0)
                return Transport();
            c = Bulk(1, CswOff(), 13, Stage(DiskTimes.CommandMs));
        }
        if (c != CcSuccess || M32r(CswOff()) != CswSig || M32r(CswOff() + 4) != dTag)
            return Transport();
        int residue = M32r(CswOff() + 8);
        int status = R8(CswOff() + 12);
        if (status == 0 || status == 1)
        {
            if (residue < 0 || residue > len)
                return Transport();
            if (moved > len - residue)
                moved = len - residue;
            if (status == 1)
                DiskFailed = DiskFailed + 1;
            return status;
        }
        return Transport();                      // 2: phase error (or not a status)
    }

    // The command's transfers queued with few waits (not
    // one after another, a wait each): the CBW and the data at once - the
    // CBW (and a data OUT) on the bulk OUT ring, a data IN on the bulk IN ring,
    // both doorbells rung - then the CSW, queued once the data is done (a
    // device may take an IN token queued behind the data as more data, or hold
    // it - QEMU's never completes it; Linux too reads the CSW only after the
    // data). A command without data: the CBW and the CSW at once. The
    // transfers wait at most CommandMs together. Sets moved. The CSW's
    // completion code, or -1 (the transport failed: the endpoints still busy
    // stopped).
    private static int Pipe(int len, int dirIn)
    {
        int inR = BulkInRing(diskRec);
        int outR = BulkOutRing(diskRec);
        int k = 0;
        while (k < 3)
        {
            xfTrb[k] = 0;
            xfDone[k] = 0;
            xfCode[k] = 0;
            xfRes[k] = 0;
            k = k + 1;
        }
        long b = phys + CbwOff();
        xfDci[0] = dciOut;
        xfTrb[0] = Enqueue(outR, (int)b, (int)(b >> 32), 31, NormalIoc);
        if (len > 0)
        {
            b = phys + DataOff();
            xfDci[1] = dirIn != 0 ? dciIn : dciOut;
            xfTrb[1] = Enqueue(dirIn != 0 ? inR : outR, (int)b, (int)(b >> 32), len, NormalIoc);
            inOwed = 1;
        }
        else
        {
            QueueCsw();
            inOwed = 0;
        }
        if (dropBulkBell != 0)
            dropBulkBell = 0;                    // `test usbdisk`: the command's doorbells not rung
        else
        {
            RingSlot(diskSlot, dciOut);
            if (dirIn != 0 || len == 0)
                RingSlot(diskSlot, dciIn);
        }
        int ms = Stage(DiskTimes.CommandMs);
        if (shortWaitMs > 0)
        {
            ms = shortWaitMs;
            shortWaitMs = 0;
        }
        int start = Now();
        while (true)
        {
            int left = ms - (Now() - start);
            if (left < 1 || WaitXfer(left, 1) != 0)
            {
                DiskTimeouts = DiskTimeouts + 1;
                return PipeStop();
            }
            if (xfDone[0] != 0 && xfCode[0] != CcSuccess)
                return PipeStop();               // the CBW not taken
            if (xfDone[1] != 0 && inOwed != 0)
            {
                int c1 = xfCode[1];
                if (c1 == CcSuccess)
                    moved = len;
                else if (c1 == CcShort || c1 == CcStall)
                    moved = len - xfRes[1];
                else
                    return PipeStop();
                xfTrb[1] = 0;
                inOwed = 0;
                // a STALL ends the data early: the halt cleared (the ring's
                // dequeue pointer past it), then the CSW read (BOT 6.7.2, 6.7.3)
                if (c1 == CcStall && ClearHalt(dirIn) != 0)
                    return PipeStop();
                QueueCsw();
                RingSlot(diskSlot, dciIn);
            }
            if (xfDone[2] != 0)
            {
                xfTrb[0] = 0;
                xfTrb[2] = 0;
                return xfCode[2];
            }
        }
    }

    private const int NormalIoc = (TrbNormal << 10) | (1 << 5) | (1 << 2);    // IOC, ISP

    private static void QueueCsw()
    {
        long b = phys + CswOff();
        xfDci[2] = dciIn;
        xfDone[2] = 0;
        xfTrb[2] = Enqueue(BulkInRing(diskRec), (int)b, (int)(b >> 32), 13, NormalIoc);
    }

    // a queued command abandoned: every bulk endpoint with a transfer of it not
    // done stopped (its ring's dequeue pointer past them: they never run) - one
    // not confirmed stopped: the disk is offline. -1.
    private static int PipeStop()
    {
        int stopIn = 0;
        int stopOut = 0;
        int k = 0;
        while (k < 3)
        {
            if (xfTrb[k] != 0 && xfDone[k] == 0)
            {
                if (xfDci[k] == dciIn)
                    stopIn = 1;
                else
                    stopOut = 1;
            }
            xfTrb[k] = 0;
            k = k + 1;
        }
        inOwed = 0;
        int bad = 0;
        if (stopOut != 0 && StopBulk(BulkOutRing(diskRec), dciOut) == -2)
            bad = 1;
        if (stopIn != 0 && StopBulk(BulkInRing(diskRec), dciIn) == -2)
            bad = 1;
        if (bad != 0)
            DiskOff("a bulk endpoint did not stop");
        return -1;
    }

    // the transport failed: the reset recovery now, or at the start of the
    // next request when this one has no time left for it (none for a disk
    // offline). -1.
    private static int Transport()
    {
        if (dDead != 0)
            return -1;
        if (reqEnd - Now() < DiskTimes.ResetMs)
        {
            recoverLater = 1;
            return -1;
        }
        ResetRecovery();
        return -1;
    }

    // BOT 5.3.4: Bulk-Only Mass Storage Reset, both bulk endpoints' halts
    // cleared on the device, both configured again on the host. A device that
    // does not take it is offline. 0 or -1.
    private static int ResetRecovery()
    {
        if (dDead != 0)
            return -1;
        DiskResets = DiskResets + 1;
        recoverLater = 0;
        Use(diskRec);
        int ok = 1;
        int c = Control(0x21, 0xFF, 0, dIfc, 0);
        if (c == CcStall)
            RecoverEp0();
        if (Ok(c) == 0)
            ok = 0;
        if (ok != 0)
        {
            c = Control(0x02, 1, 0, epIn, 0);
            if (c == CcStall)
                RecoverEp0();
            if (Ok(c) == 0)
                ok = 0;
        }
        if (ok != 0)
        {
            c = Control(0x02, 1, 0, epOut, 0);
            if (c == CcStall)
                RecoverEp0();
            if (Ok(c) == 0)
                ok = 0;
        }
        if (ok != 0 && ConfigureBulk(1) != 0)
            ok = 0;
        if (ok == 0)
        {
            DiskOff("the disk does not take the reset recovery");
            return -1;
        }
        return 0;
    }

    // The disk offline until the driver starts again: every request EIO, no
    // recovery - its rings, CBW, CSW and data buffer never used again (an
    // endpoint not stopped may still write them; when this process ends, the
    // kernel stops the controller's bus mastering, confirmed, and its
    // successor resets the controller).
    private static void DiskOff(string why)
    {
        dReady = 0;
        dDead = 1;
        recoverLater = 0;
        Console.Write("usb: ");
        Console.Write(why);
        Console.WriteLine("; the disk is offline");
    }

    // REQUEST SENSE: the key, ASC and ASCQ of why the last command failed
    private static void Sense()
    {
        senseKey = -1;
        Cdb6(0x03, 18);
        if (Scsi(6, 18, 1) == 0 && moved >= 14)
        {
            senseKey = R8(DataOff() + 2) & 0xF;
            senseAsc = R8(DataOff() + 12);
            senseAscq = R8(DataOff() + 13);
        }
    }

    private static void Cdb6(int opcode, int alloc)
    {
        Zero16();
        cdb[0] = opcode;
        cdb[4] = alloc;
    }

    private static void Zero16()
    {
        if (cdb == null)
            cdb = new int[16];
        int i = 0;
        while (i < 16)
        {
            cdb[i] = 0;
            i = i + 1;
        }
    }

    private static void Be32(int at, long v)
    {
        cdb[at] = (int)((v >> 24) & 255);
        cdb[at + 1] = (int)((v >> 16) & 255);
        cdb[at + 2] = (int)((v >> 8) & 255);
        cdb[at + 3] = (int)(v & 255);
    }

    private static long DataBe32(int at)
    {
        return ((long)R8(DataOff() + at) << 24) | ((long)R8(DataOff() + at + 1) << 16) | ((long)R8(DataOff() + at + 2) << 8) | (long)R8(DataOff() + at + 3);
    }

    // READ / WRITE (10), or (16) past LBA 2^32: its CDB length
    private static int RwCdb(int write, long lba, int n)
    {
        Zero16();
        if (lba + n <= 0xFFFFFFFFL)
        {
            cdb[0] = write != 0 ? 0x2A : 0x28;
            Be32(2, lba);
            cdb[7] = (n >> 8) & 255;
            cdb[8] = n & 255;
            return 10;
        }
        cdb[0] = write != 0 ? 0x8A : 0x88;
        Be32(2, lba >> 32);
        Be32(6, lba);
        Be32(10, n);
        return 16;
    }

    // ---- the set-up ----

    // The disk (record rec): configured, its bulk endpoints added, the SCSI
    // device asked what it is and how big. 0, or -1 (not a disk this driver
    // uses, or it failed).
    private static int DiskSetUp(int rec, int p, int speed, int configValue, int iface, int inAddr, int inMps, int outAddr, int outMps)
    {
        if ((inAddr & 0xF) == 0 || (outAddr & 0xF) == 0 || inMps < 8 || outMps < 8 || disks >= MaxDisks)
            return -1;
        DiskSave();
        cu = disks;                              // the next unit (counted when it is up)
        dDead = 0;
        recoverLater = 0;
        dSectors = 0;
        dMark = 0;
        diskRec = rec;
        diskSlot = slot;
        dIfc = iface;
        epIn = inAddr;
        epOut = outAddr;
        dciIn = (inAddr & 0xF) * 2 + 1;
        dciOut = (outAddr & 0xF) * 2;
        mpsIn = inMps;
        mpsOut = outMps;
        dReady = 0;
        if (Ok(Control(0x00, 9, configValue, 0, 0)) == 0 || ConfigureBulk(0) != 0)
        {
            Console.WriteLine("usb: the disk's configuration failed");
            diskSlot = 0;
            cu = -1;
            return -1;
        }
        Begin(20000);                            // the bring-up: a disk spinning up may take seconds
        if (Bringup() != 0)
        {
            diskSlot = 0;
            cu = -1;
            return -1;
        }
        dMark = ReadMark();
        dReady = 1;
        disks = disks + 1;
        DiskSave();
        Console.Write("usb: disk ");
        Console.Write(cu);
        Console.Write(dTier[rec] > 0 ? " behind a hub, root port " : " on port ");
        Console.Write(p);
        Console.Write(" (");
        if (nCtl > 1)
        {
            Console.Write("controller ");
            Console.Write(curCtl);
            Console.Write(", ");
        }
        Console.Write("slot ");
        Console.Write(slot);
        Console.Write(speed == 4 ? ", super speed), " : (speed == 3 ? ", high speed), " : ", full speed), "));
        Console.Write((int)(dSectors / 2048));
        Console.WriteLine(" MiB, 512-byte sectors");
        return 0;
    }

    // 1 = the disk just set up is a test disk (TestDisk): its serial number, the
    // string descriptor the device descriptor names (iSerialNumber; UTF-16, US
    // English). A device that has none, or does not give it: 0 - the disk is used
    // as ever, only the tests write nothing on it.
    private static int ReadMark()
    {
        Zero(OffCtrlBuf, 512);
        int c = Control(0x80, 6, 0x0100, 0, 18);
        int index = Ok(c) != 0 && Cb(0) >= 18 && Cb(1) == 1 ? Cb(16) : 0;
        if (index != 0)
        {
            Zero(OffCtrlBuf, 512);
            c = Control(0x80, 6, 0x0300 | index, 0x0409, 255);
        }
        if (c == CcStall)
            RecoverEp0();
        if (index == 0 || Ok(c) == 0 || Cb(0) < 2 + 7 * 2 || Cb(1) != 3)
            return 0;
        int a = 0;
        int b = 0;
        int i = 0;
        while (i < 7)
        {
            if (Cb(2 + i * 2 + 1) != 0)
                return 0;
            if (i < 4)
                a = a | (Cb(2 + i * 2) << (i * 8));
            else
                b = b | (Cb(2 + i * 2) << ((i - 4) * 8));
            i = i + 1;
        }
        return TestDisk.Marked(a, b);
    }

    private static int Bringup()
    {
        // INQUIRY: a direct-access block device (peripheral type 0)
        Cdb6(0x12, 36);
        if (Scsi(6, 36, 1) != 0 || moved < 5)
        {
            Console.WriteLine("usb: the disk does not answer INQUIRY");
            return -1;
        }
        if ((R8(DataOff()) & 0x1F) != 0)
        {
            Console.WriteLine("usb: the mass-storage device is not a disk (SCSI peripheral type)");
            return -1;
        }
        // TEST UNIT READY until it is (a unit attention after its reset, a disk
        // spinning up): up to 5 s
        int t = 0;
        int ready = 0;
        while (t < 50 && ready == 0)
        {
            Zero16();
            int r = Scsi(6, 0, 0);
            if (r == 0)
                ready = 1;
            else if (r == 1)
            {
                Sense();
                Sys.Sleep(100);
            }
            else if (dDead != 0)
                return -1;
            t = t + 1;
        }
        if (ready == 0)
        {
            Console.WriteLine("usb: the disk is not ready in 5 s");
            return -1;
        }
        // READ CAPACITY (10); (16) when the last LBA does not fit in 32 bits
        Zero16();
        cdb[0] = 0x25;
        if (Scsi(10, 8, 1) != 0 || moved < 8)
        {
            Console.WriteLine("usb: READ CAPACITY failed");
            return -1;
        }
        long last = DataBe32(0);
        long block = DataBe32(4);
        if (last == 0xFFFFFFFFL)
        {
            Zero16();
            cdb[0] = 0x9E;
            cdb[1] = 0x10;                       // service action: READ CAPACITY (16)
            cdb[13] = 32;
            if (Scsi(16, 32, 1) != 0 || moved < 12)
            {
                Console.WriteLine("usb: READ CAPACITY (16) failed");
                return -1;
            }
            last = (DataBe32(0) << 32) | DataBe32(4);
            block = DataBe32(8);
        }
        if (block != 512)
        {
            Console.Write("usb: the disk's blocks are ");
            Console.Write((int)block);
            Console.WriteLine(" bytes - only 512 are used");
            return -1;
        }
        dSectors = last + 1;
        return 0;
    }

    // ---- requests ----

    // 1 iff a request may be made: the disk is there, a recovery put off done
    private static int Able()
    {
        if (cu < 0 || diskRec < 0 || dReady == 0)
            return 0;
        Use(diskRec);
        if (recoverLater != 0)
            ResetRecovery();
        return dReady;
    }

    // n sectors (1 .. MaxSecs) at lba from / to buf. 0, or -1 (EIO).
    private static int DiskIo(int write, long lba, int n, long buf)
    {
        if (Able() == 0 || n < 1 || n > MaxSecs)
            return -1;
        if (write != 0)
            FsMem.Copy(mem + DataOff(), buf, n * 512);
        int len = RwCdb(write, lba, n);
        int r = Scsi(len, n * 512, write != 0 ? 0 : 1);
        if (r == 0 && moved == n * 512)
        {
            if (write == 0)
                FsMem.Copy(buf, mem + DataOff(), n * 512);
            return 0;
        }
        if (r == 1)
            Sense();
        return -1;
    }

    private static int DiskFlush()
    {
        if (Able() == 0)
            return -1;
        Zero16();
        cdb[0] = 0x35;                           // SYNCHRONIZE CACHE (10): all of it
        int r = Scsi(10, 0, 0);
        if (r == 0)
            return 0;
        if (r == 1)
        {
            Sense();
            if (senseKey == 5)
                return 0;                        // ILLEGAL REQUEST: no cache command - nothing held back
        }
        return -1;
    }

    // ---- the service ----

    // the RPC port of SVC_USB registered (the USB disk's server is the only
    // client) - when the controller is this process's. 1 = serving.
    private static int ClaimDisk()
    {
        if (dev == null || dev.IsOurs() == 0)
            return 0;                            // the controller is not this process's
        // a server's errors go into the reply (Capability.Fail -> RPCServer.Errno);
        // without it a refused request faulted the process (RequestContext)
        FsShim.InitLocal();
        RPCServer.Start(M12.Abi.SyscallABI.SVC_USB_DISK, 0);
        return 1;
    }

    // every request waiting on the RPC port, answered
    private static void ServeDisk()
    {
        while (true)
        {
            int op = RPCServer.TryNext();
            if (op < 0)
                return;
            int unit = RPCServer.Arg(RPC.H_D);
            int here = unit >= 0 && unit < disks ? 1 : 0;
            int r;
            if (here != 0)
            {
                DiskSel(unit);
                r = DiskServe(op);
            }
            else
                r = op == BlkDrvOps.INFO ? 0 : Capability.Fail(M12.Abi.SyscallABI.ENODEV);
            long count = here != 0 && dReady != 0 ? dSectors : 0;
            RPCServer.State(0, here != 0 ? dReady : 0);
            RPCServer.State(1, (int)count);
            RPCServer.State(2, BlkDrvOps.SECTOR);
            RPCServer.State(3, MaxSecs);
            RPCServer.State(4, (int)(count >> 32));
            RPCServer.State(5, 1);               // 64-bit block numbers (READ / WRITE 16)
            RPCServer.State(6, 0);
            RPCServer.State(7, 512);
            RPCServer.State(8, 0);
            RPCServer.State(9, disks > 0 ? disks : 1);   // units: the disks found (unit 0 not ready: none)
            RPCServer.State(TestDisk.MARK, here != 0 ? dMark : 0);
            RPCServer.Reply(r);
        }
    }

    private static int DiskServe(int op)
    {
        long a = (long)(uint)RPCServer.Arg(RPC.H_A) | ((long)RPCServer.Arg(RPC.H_C) << 32);
        int n = BlkDrvOps.Count(RPCServer.Arg(RPC.H_B));
        if (op == BlkDrvOps.INFO)
            return 0;
        Begin(DiskTimes.RequestMs);              // everything below: within it
        if (op == BlkDrvOps.READ || op == BlkDrvOps.WRITE)
        {
            if (a < 0 || n < 1 || n > dSectors || a > dSectors - n || n > MaxSecs)
                return Capability.Fail(Capability.EINVAL);
            if (DiskIo(op == BlkDrvOps.WRITE ? 1 : 0, a, n, RPCServer.Data()) != 0)
                return Capability.Fail(Capability.EIO);
            if (op == BlkDrvOps.READ)
                RPCServer.Wrote(RPCServer.Data(), n * BlkDrvOps.SECTOR);
            return 0;
        }
        if (op == BlkDrvOps.READV || op == BlkDrvOps.WRITEV)
        {
            // one range after the other, each in commands of at most MaxSecs
            int k = RPCServer.Arg(RPC.H_B);
            long list = RPCServer.Path0();
            int total = BlkVec.Check(list, k, dSectors);
            if (total < 0)
                return Capability.Fail(Capability.EINVAL);
            int write = op == BlkDrvOps.WRITEV ? 1 : 0;
            int off = 0;
            int i = 0;
            while (i < k)
            {
                long lba = BlkVec.Lba(list, i);
                int cnt = BlkVec.Count(list, i);
                int done = 0;
                while (done < cnt)
                {
                    int c = cnt - done;
                    if (c > MaxSecs)
                        c = MaxSecs;
                    if (DiskIo(write, lba + done, c, RPCServer.Data() + (long)(off + done) * BlkDrvOps.SECTOR) != 0)
                        return Capability.Fail(Capability.EIO);
                    done = done + c;
                }
                off = off + cnt;
                i = i + 1;
            }
            if (write == 0)
                RPCServer.Wrote(RPCServer.Data(), total * BlkDrvOps.SECTOR);
            return 0;
        }
        if (op == BlkDrvOps.FLUSH)
        {
            if (DiskFlush() != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == DrvOps.CRASH)
        {
            RPCServer.Fault = 1;                 // the next call: a write to address 16, the kernel kills us
            return 0;
        }
        if (op == DrvOps.NCQ)
            return 0;                            // vectors never queued here
        if (op == DrvOps.STATS)
            return DiskStats((int)a);
        if (op == DrvOps.BAD_VEC)
            return BadVector();
        if (op == DrvOps.RECOVERY_TEST)
            return a == 1 ? DiskStopTest() : DiskRecoveryTest();
        return Capability.Fail(Capability.EINVAL);
    }

    // DrvOps.STATS as the AHCI driver's numbers where they mean the same (5
    // failed commands, 6 resets; nothing queued: 0 - 2, 11, 18 are 0), and the
    // USB disk's own: 20 SCSI commands, 21 failed (CHECK CONDITION), 22 reset
    // recoveries, 23 halts cleared, 24 transfers that timed out, 25 late
    // events, 26 the last sense key, 27 its ASC << 8 | ASCQ, 28 endpoints not
    // confirmed stopped (StopEp), 29 bulk endpoint configurations; 30 hubs
    // set up, 31 devices set up behind a hub, 32 disks (units), 33 the tier of
    // this unit's disk (0: on a root port), 34 the keyboard's tier (-1: none);
    // 41 hub status-change transfers that failed, 42 recovered, 43 hubs whose
    // hot plug was given up; 44 device records quarantined
    // (their Disable Slot failed)
    private static int DiskStats(int what)
    {
        if (what == 30)
            return Hubs;
        if (what == 31)
            return HubDevices;
        if (what == 32)
            return disks;
        if (what == 33)
            return diskRec >= 0 ? dTier[diskRec] : -1;
        if (what == 34)
            return kbdRec >= 0 ? dTier[kbdRec] : -1;
        if (what == 35)
            return Controllers;
        if (what == 36)
            return diskRec >= 0 ? dCtrl[diskRec] : -1;
        if (what == 37)
            return kbdRec >= 0 ? dCtrl[kbdRec] : -1;
        if (what == 38)
            return Plugs;
        if (what == 39)
            return Unplugs;
        if (what == 41)
            return HubErrors;
        if (what == 42)
            return HubRecovers;
        if (what == 43)
            return HubOff;
        if (what == 44)
            return Quarantined;
        if (what == 40)
            return cu < 0 ? -1 : (uGone[cu] != 0 ? 0 : (dReady != 0 ? 1 : 2));   // the unit: 0 gone, 1 ready, 2 not ready
        if (what == 5 || what == 21)
            return DiskFailed;
        if (what == 6 || what == 22)
            return DiskResets;
        if (what == 20)
            return DiskCommands;
        if (what == 23)
            return DiskStalls;
        if (what == 24)
            return DiskTimeouts;
        if (what == 25)
            return DiskLate;
        if (what == 26)
            return senseKey;
        if (what == 27)
            return (senseAsc << 8) | senseAscq;
        if (what == 28)
            return EpNotStopped;
        if (what == 29)
            return DiskConfigs;
        if (what >= 0 && what <= 19)
            return 0;
        return -1;
    }

    // DrvOps.BAD_VEC (`test usbdisk`, DiskServer.VecTest): reads of sectors 0
    // and 8, one past the end (the disk refuses it: CHECK CONDITION), and 16 -
    // -1 expected, the disk still usable
    private static int BadVector()
    {
        if (testBuf == 0)
            testBuf = FsMem.AllocFrame();
        long b = testBuf;
        if (b == 0)
            return -2;
        if (DiskIo(0, 0, 1, b) != 0 || DiskIo(0, 8, 1, b) != 0)
            return -3;
        if (DiskIo(0, dSectors + 8, 1, b) == 0)
            return -4;
        return -1;
    }

    private static long testBuf;

    // DrvOps.RECOVERY_TEST (`test usbdisk`): the disk's own recovery cases, each
    // followed by a read that must work. 0, or the step that failed.
    //   1 - 4: a read past the end - the device fails it (CSW 1), the sense
    //          ILLEGAL REQUEST (5), no reset recovery;
    //   11 - 15: a CBW whose signature is wrong - the device halts its
    //          endpoints (BOT 6.6.1): the transport fails, one reset recovery;
    //   21 - 25: a transfer whose doorbell is not rung (it never completes):
    //          its wait ends (500 ms), the endpoint stopped, one reset recovery;
    //          the data read after it is the disk's
    private static int DiskRecoveryTest()
    {
        if (testBuf == 0)
            testBuf = FsMem.AllocFrame();
        if (testBuf == 0)
            return 100;
        if (Able() == 0)
            return 101;
        if (DiskIo(0, 0, 1, testBuf) != 0)
            return 102;
        int first = FsMem.ReadU32(testBuf);
        // 1: past the end
        int resets = DiskResets;
        if (DiskIo(0, dSectors, 1, testBuf) != -1)
            return 1;
        if (senseKey != 5)
            return 2;
        if (DiskResets != resets)
            return 3;
        if (DiskIo(0, 0, 1, testBuf) != 0 || FsMem.ReadU32(testBuf) != first)
            return 4;
        // 2: a CBW the device does not take
        Begin(DiskTimes.RequestMs);
        resets = DiskResets;
        badCbw = 1;
        if (DiskIo(0, 0, 1, testBuf) != -1)
            return 11;
        if (DiskResets != resets + 1)
            return 12;
        if (dReady == 0)
            return 13;
        if (DiskIo(0, 0, 1, testBuf) != 0)
            return 14;
        if (FsMem.ReadU32(testBuf) != first)
            return 15;
        // 3: a transfer that never completes
        Begin(DiskTimes.RequestMs);
        resets = DiskResets;
        int timeouts = DiskTimeouts;
        dropBulkBell = 1;
        shortWaitMs = 500;
        if (DiskIo(0, 8, 1, testBuf) != -1)
            return 21;
        if (DiskTimeouts != timeouts + 1)
            return 22;
        if (DiskResets != resets + 1 || dReady == 0)
            return 23;
        if (DiskIo(0, 0, 1, testBuf) != 0)
            return 24;
        if (FsMem.ReadU32(testBuf) != first)
            return 25;
        return 0;
    }

    // DrvOps.RECOVERY_TEST 1 (`test usbdisk` G): a transfer that never
    // completes (its doorbell not rung, a 500 ms wait), and Stop Endpoint and
    // Reset Endpoint both taken as failed (StopEp's failEp):
    //   31 - 36: the endpoint really stopped first (failEp 2) - its state read
    //          back says Stopped: the reset recovery as usual, the disk reads;
    //   41 - 46: it was not (failEp 1) - the state says Running: the disk is
    //          offline at once, no reset recovery, its rings never configured
    //          again (DiskConfigs), the next read EIO. The disk stays offline
    //          until the driver starts again (the test kills it: DriverCrash 3).
    // 0, or the step that failed.
    private static int DiskStopTest()
    {
        if (testBuf == 0)
            testBuf = FsMem.AllocFrame();
        if (testBuf == 0)
            return 100;
        if (Able() == 0)
            return 101;
        if (DiskIo(0, 0, 1, testBuf) != 0)
            return 102;
        int first = FsMem.ReadU32(testBuf);
        // stopped after all
        Begin(DiskTimes.RequestMs);
        int resets = DiskResets;
        int timeouts = DiskTimeouts;
        int notStopped = EpNotStopped;
        dropBulkBell = 1;
        shortWaitMs = 500;
        failEp = 2;
        if (DiskIo(0, 8, 1, testBuf) != -1)
            return 31;
        if (DiskTimeouts != timeouts + 1)
            return 32;
        if (EpNotStopped != notStopped)
            return 33;
        if (DiskResets != resets + 1 || dReady == 0)
            return 34;
        if (DiskIo(0, 0, 1, testBuf) != 0)
            return 35;
        if (FsMem.ReadU32(testBuf) != first)
            return 36;
        // not stopped
        Begin(DiskTimes.RequestMs);
        resets = DiskResets;
        timeouts = DiskTimeouts;
        int configs = DiskConfigs;
        dropBulkBell = 1;
        shortWaitMs = 500;
        failEp = 1;
        if (DiskIo(0, 8, 1, testBuf) != -1)
            return 41;
        if (DiskTimeouts != timeouts + 1)
            return 42;
        if (EpNotStopped != notStopped + 1)
            return 43;
        if (DiskResets != resets || DiskConfigs != configs)
            return 44;
        if (dReady != 0)
            return 45;
        if (DiskIo(0, 0, 1, testBuf) != -1 || DiskConfigs != configs)
            return 46;
        return 0;
    }
}
