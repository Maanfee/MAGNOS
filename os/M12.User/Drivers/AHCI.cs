namespace M12.User;

/// <summary>
/// One SATA port of the AHCI controller - one disk (a unit of DRV/AHCI.ELF).
/// Everything a port needs is its own: its registers, its DMA region (data
/// buffer, command list, FIS area, command tables), whether it is ready, its
/// size, its recovery state and its counters - so one disk that fails, hangs
/// or goes offline changes nothing for another. Data only: the code is
/// Drivers/AHCI.cs's, on the port it selected (AHCI.Select).
/// </summary>
public sealed class AhciPort
{
    public int No;                 // the port number (0..31)
    public nint Pr;                // its registers: abar + 0x100 + No * 0x80
    public long Dma;               // its DMA region (user address)
    public long DmaPhys;           // ... and its bus address
    public int Ready;              // 1 = identified and up; 0 = offline (requests EIO)
    public long SectorCount;
    public int Lba48;
    public int RecoverLater;       // 1 = a recovery is due before its next command
    public int Hang;               // `test ahci`: 1 never completes, 2 until a COMRESET
    public int Errors;             // its commands that failed since boot
    public int ComResets;          // its COMRESETs since boot
    public int Depth;              // NCQ: the queue depth (HBA and disk), 0 = none
    public int NcqError;           // 1 = its last failure was a queued command's (RecoverPort reads the log)
    public int NcqCmds;            // queued commands issued since boot
    public int NcqDone;            // ... of them completed without error
    public int MaxOut;             // the most queued commands the disk was seen holding at once (OutNow; since STATS 12)
    public int Vectors;            // vectors (READV / WRITEV) since boot
    public int[] Serial;           // its serial number (IDENTIFY words 10 - 19): 20 characters, 4 an int (DrvOps.STATS 13 - 17)
    public int SigLate;            // 1 = no signature when the port was found (FIS receive was off): checked once started
}

/// <summary>
/// DRV/AHCI.ELF, the hardware side (Drivers/AHCIDriver.cs serves it to
/// SRV/AHCI.ELF, Servers/AHCIServer.cs): every SATA disk on an AHCI
/// controller (PCI class 0106), the interface of every SATA controller of the
/// last twenty years (there is no IDE driver).
///
/// Finding the controller: the driver is boot module 6 (SVC_AHCI) and starts
/// before the PCI manager, which is a file on the disk it serves. So it scans
/// the PCI buses itself (DEV_CFG_READ), lists the AHCI function (DEV_ADD) and
/// takes it (DEV_ASSIGN) - the kernel allows exactly that to the SVC_AHCI
/// service (Core/PCI.cs IsAhciDriver), nothing else.
///
/// The controller: ABAR (BAR5) mapped uncached; AHCI mode on (GHC.AE). Every
/// implemented port whose link is up (SSTS: DET 3, IPM 1) with an ATA
/// signature (0x101) is a disk - a unit, in port order (unit 0 the first;
/// at most MaxUnits). Each port has its own DMA region (DEV_DMA_ALLOC, below
/// 4 GB): a 64 KB data buffer, then its command list (1 KB), its
/// received-FIS area (256 bytes) and its command tables (one per slot: the
/// FIS, the PRD entries). A single command: slot 0, issue (PxCI bit 0), wait
/// until the HBA clears it or reports a task-file error (PxIS.TFES). A vector
/// (READV / WRITEV: up to 32 ranges, BlkVec) - every range a command of its
/// own slot, its data its own part of the port's buffer: with NCQ (HBA
/// CAP.SNCQ and the disk's IDENTIFY word 76; the depth the smaller of the HBA's
/// slots and the disk's word 75) READ / WRITE FPDMA QUEUED, tag = slot, PxSACT
/// then PxCI - the disk runs them at once, in its own order; without, READ /
/// WRITE DMA (EXT) in as many slots, which the HBA runs one after another. In
/// waves of the depth (slots); a wave is done when its PxCI (and PxSACT) bits
/// are clear. Any error: all of it EIO, and the port recovered - stopped,
/// confirmed (CR 0: the HBA has cleared PxCI and PxSACT, nothing of it is in
/// flight any more; only then is the buffer used again - a port that does not
/// stop is offline, its buffer never used again); after a queued command's
/// error the disk's NCQ error log (READ LOG EXT 10h) is read, as the disk
/// wants before it takes commands again - else a COMRESET. The wait: the controller's message-signaled interrupt
/// (DEV_MSI_BIND; one for all its ports) - a few looks, then SYS_NOTIFY_WAIT
/// for at most WaitSliceMs at a time, so a lost interrupt costs a slice, never
/// a hang. Without MSI it is polled.
///
/// Commands: IDENTIFY (0xEC) for the sector count and LBA48; READ/WRITE DMA
/// EXT (0x25/0x35) with LBA48, else READ/WRITE DMA (0xC8/0xCA); FLUSH CACHE
/// (EXT) 0xEA / 0xE7. A failed command recovers its port (stop, clear the
/// errors, start; else COMRESET) and is reported as EIO; it is not retried
/// here (the block layer above sees the error).
/// </summary>
public static class AHCI
{
    // HBA (generic host control) registers
    private const int Cap = 0x00;
    private const int Ghc = 0x04;
    private const int GlobalIs = 0x08;
    private const int Pi = 0x0C;
    private const int Vs = 0x10;
    private const int GhcAe = unchecked((int)0x80000000);
    private const int GhcIe = 2;
    private const int GhcHr = 1;                 // HBA reset (self-clearing)
    // a port's registers: 0x100 + port * 0x80
    private const int PxClb = 0x00;
    private const int PxClbu = 0x04;
    private const int PxFb = 0x08;
    private const int PxFbu = 0x0C;
    private const int PxIs = 0x10;
    private const int PxIe = 0x14;
    private const int PxCmd = 0x18;
    private const int PxTfd = 0x20;
    private const int PxSig = 0x24;
    private const int PxSsts = 0x28;
    private const int PxSctl = 0x2C;
    private const int PxSerr = 0x30;
    private const int PxSact = 0x34;
    private const int PxCi = 0x38;
    private const int CmdSt = 0x0001;
    private const int CmdSud = 0x0002;
    private const int CmdPod = 0x0004;
    private const int CmdFre = 0x0010;
    private const int CmdFr = 0x4000;
    private const int CmdCr = 0x8000;
    private const int TfdErr = 0x01;
    private const int TfdDrq = 0x08;
    private const int TfdBsy = 0x80;
    private const int IsTfes = 0x40000000;
    // what interrupts (PxIE): a FIS from the device (D2H, PIO setup, DMA setup,
    // set device bits), a task-file / host bus / interface error
    private const int IeBits = 0x7C00000F;
    private const int SigAta = 0x00000101;
    private const int SigNone = -1;              // PxSIG before the device's first D2H FIS (all ones)
    private const int SigMs = 1000;              // how long a started port's signature may take

    // ATA commands
    private const int AtaIdentify = 0xEC;
    private const int AtaReadDma = 0xC8;
    private const int AtaWriteDma = 0xCA;
    private const int AtaReadDmaExt = 0x25;
    private const int AtaWriteDmaExt = 0x35;
    private const int AtaFlush = 0xE7;
    private const int AtaFlushExt = 0xEA;
    private const int AtaReadFpdma = 0x60;       // READ FPDMA QUEUED (NCQ)
    private const int AtaWriteFpdma = 0x61;      // WRITE FPDMA QUEUED (NCQ)
    private const int AtaReadLogExt = 0x2F;      // READ LOG EXT (page 10h: the NCQ error log)

    // a port's DMA region: data, then the command list, the FIS area, the
    // command tables (CtBytes each: the FIS at 0, the PRD entries from 0x80)
    private const int DataBytes = 65536;
    private const int OffClb = 65536;
    private const int OffFb = 65536 + 1024;
    private const int OffCt = 65536 + 2048;
    private const int CtBytes = 256;
    private const int Slots = 32;
    private const int DmaTotal = OffCt + Slots * CtBytes;

    public const int MaxUnits = 8;               // disks served (the first ports linked)

    // The time limits: Protocol/DiskTimes.cs. One request - the command and, if
    // it fails, the recovery - ends by reqEnd (Begin), whatever the hardware
    // does: every wait here ends by stageEnd, the limit of the step it is in,
    // which is never after reqEnd. (SVC.RunTime(), compared by difference.)
    private static int reqEnd;
    private static int stageEnd;
    private const int WaitSliceMs = 100;         // one wait for the interrupt, at most
    private const int StopMs = 500;              // the port's engines to stop / start

    private static nint abar;                    // the mapped ABAR (user address, the high window: whole)
    private static AhciPort[] ports;             // the units, in port order
    private static int units;
    private static AhciPort P;                   // the port every function below works on (Select)
    public static int Errors;                    // commands that failed since boot (all ports)
    public static int ComResets;                 // COMRESETs issued since boot (all ports)
    private static int irqBit;                   // the controller's message (a notification bit), 0 = polled
    private static int polled;                   // `test diskperf` (DrvOps.POLL): 1 = polled although there is a message

    // the port's interrupt enables: none while polled
    private static int Ie()
    {
        return irqBit != 0 && polled == 0 ? IeBits : 0;
    }

    // 1 = a wait sleeps until the message (at most a slice), 0 = it polls
    private static int Asleep()
    {
        return irqBit != 0 && polled == 0 ? 1 : 0;
    }

    /// <summary>DrvOps.POLL (`test diskperf`): 1 = every wait polls (Yield
    /// between looks) and the selected port raises no interrupt - the path a
    /// controller without MSI takes; 0 = back to the message. -> 1 when there
    /// is a message to go back to, 0 when the driver polls anyway.</summary>
    public static int SetPolled(int on)
    {
        polled = on != 0 ? 1 : 0;
        if (P != null && P.Ready != 0)
            PW(PxIe, Ie());
        return irqBit != 0 ? 1 : 0;
    }
    private static int slotsN;                   // the HBA's command slots (CAP.NCS + 1)
    private static int sncq;                     // 1 = the HBA does NCQ (CAP.SNCQ)
    private static int ncqOn = 1;                // `test ahci`: 0 = vectors without NCQ (DrvOps.NCQ)

    /// <summary>The disks found (units 0 .. Units() - 1).</summary>
    public static int Units()
    {
        return units;
    }

    /// <summary>Unit u is the port every call below works on: 0, or -1 (no such unit).</summary>
    public static int Select(int u)
    {
        if (u < 0 || u >= units)
            return -1;
        P = ports[u];
        return 0;
    }

    public static int IsReady()
    {
        return P != null ? P.Ready : 0;
    }

    /// <summary>1: the selected disk is a test disk (TestDisk: its serial number).</summary>
    public static int IsTestDisk()
    {
        return P != null && P.Serial != null ? TestDisk.Marked(P.Serial[0], P.Serial[1]) : 0;
    }

    public static long GetSectorCount()
    {
        return P != null ? P.SectorCount : 0;
    }
    public static int HasLba48()
    {
        return P != null ? P.Lba48 : 0;
    }
    public static int Port()
    {
        return P != null ? P.No : -1;
    }

    private static int R(int reg)
    {
        return Sys.MmioRead32(abar + reg);
    }
    private static void W(int reg, int v)
    {
        Sys.MmioWrite32(abar + reg, v);
    }
    private static int PR(int reg)
    {
        return Sys.MmioRead32(P.Pr + reg);
    }
    private static void PW(int reg, int v)
    {
        Sys.MmioWrite32(P.Pr + reg, v);
    }

    public static void Initialize()
    {
        units = 0;
        ports = new AhciPort[MaxUnits];
        P = null;
        DeviceHandle? device = DeviceHandle.OpenClass(M12.Abi.SyscallABI.PCI_CLASS_AHCI, "AHCI");
        if (device == null)
            return;
        // memory decoding only: every port's engines are stopped before the HBA
        // may master again. A port a firmware - or a driver that died - left
        // running still has its command list and FIS area in memory that is no
        // longer theirs (the dead driver's DMA region is freed), and a command
        // of theirs in flight would complete into it once bus mastering is on.
        abar = device.MapBar(5);
        if (abar == 0)
            return;
        W(Ghc, R(Ghc) | GhcAe);                  // AHCI mode (an HBA may start in legacy mode)
        W(Ghc, R(Ghc) & ~GhcIe);
        if (QuiesceHba() != 0)
        {
            Console.WriteLine("AHCI: the HBA's engines do not stop - not served");
            return;
        }
        // the disks: every implemented port linked with an ATA device, each
        // with a DMA region of its own (allocated before bus mastering is on)
        int pi = R(Pi);
        int p = 0;
        while (p < 32 && units < MaxUnits)
        {
            if (((pi >> p) & 1) != 0)
            {
                int ssts = Sys.MmioRead32(abar + 0x100 + p * 0x80 + PxSsts);
                int sig = Sys.MmioRead32(abar + 0x100 + p * 0x80 + PxSig);
                // a linked port (DET 3, IPM active) with an ATA disk's signature -
                // or with none yet (all ones): the signature comes with the
                // device's first D2H FIS, which reaches PxSIG only once FIS
                // receive is on. A firmware that reset the HBA leaves it so: OVMF
                // does at ExitBootServices (every SATA disk was missed
                // under UEFI). Such a port is checked once it is started
                // (BringUp: SigCheck); not an ATA disk then - dropped.
                if ((ssts & 0xF) == 3 && ((ssts >> 8) & 0xF) == 1 && (sig == SigAta || sig == SigNone))
                {
                    DmaBuffer mem = device.AllocDma(DmaTotal, 4096);
                    if (mem.Address == 0)
                        break;                   // (the disks before it are served)
                    AhciPort port = new AhciPort();
                    port.No = p;
                    port.Pr = abar + 0x100 + p * 0x80;
                    port.Dma = mem.Address;
                    port.DmaPhys = mem.Bus;
                    port.SigLate = sig == SigAta ? 0 : 1;
                    ports[units] = port;
                    units = units + 1;
                }
            }
            p = p + 1;
        }
        if (units == 0)
        {
            Console.WriteLine("AHCI: no SATA disk on the controller");
            return;
        }
        if (!device.EnableDma())
        {
            units = 0;
            return;
        }
        W(GlobalIs, -1);
        int cap = R(Cap);
        slotsN = ((cap >> 8) & 31) + 1;
        sncq = (cap >> 30) & 1;
        irqBit = device.BindMessage(0);
        if (irqBit != 0)                         // else polled, no interrupts from the HBA
            W(Ghc, R(Ghc) | GhcIe);
        int vs = R(Vs);
        int u = 0;
        while (u < units)
        {
            P = ports[u];
            int up = BringUp();
            if (up == -2)
            {
                // no ATA disk on the port after all (SigCheck): not a unit -
                // its engines stopped, the ports after it move down one
                StopPort();
                SigDropped = SigDropped + 1;
                int k = u;
                while (k + 1 < units)
                {
                    ports[k] = ports[k + 1];
                    k = k + 1;
                }
                units = units - 1;
                ports[units] = null;
                continue;
            }
            if (up == 0)
            {
                Console.Write("AHCI: SATA disk ");
                Console.Write(u);
                Console.Write(" on port ");
                Console.Write(P.No);
                Console.Write(", ");
                Console.Write(P.Lba48 != 0 ? "LBA48, " : "LBA28, ");
                Console.Write((int)(P.SectorCount / 2048));
                Console.Write(" MiB (AHCI ");
                Console.Write((vs >> 16) & 0xFFFF);
                Console.Write(".");
                Console.Write((vs >> 8) & 0xFF);
                if (P.Depth > 0)
                {
                    Console.Write("), NCQ depth ");
                    Console.WriteLine(P.Depth);
                }
                else
                {
                    Console.Write("), no NCQ, ");
                    Console.Write(slotsN);
                    Console.WriteLine(" slots");
                }
            }
            u = u + 1;
        }
        P = ports[0];
        if (irqBit != 0)
        {
            Console.Write("AHCI: ");
            Console.Write(units);
            Console.Write(units == 1 ? " disk, " : " disks, ");
            device.WriteMessage();
        }
        else
        {
            Console.Write("AHCI: ");
            Console.Write(units);
            Console.WriteLine(units == 1 ? " disk, polled" : " disks, polled");
        }
    }

    // Every implemented port's command and FIS-receive engines off, confirmed
    // (PxCMD.CR and FR 0, StopMs each). A port whose engines do not stop: the
    // whole HBA is reset (GHC.HR, cleared by the HBA within 1 s - AHCI 10.4.3:
    // it stops every port), AHCI mode on again, and the links given 1 s to come
    // back. 0, or -1: not even the reset is confirmed - the HBA is left without
    // bus mastering. Before Initialize lets the HBA master.
    private static int QuiesceHba()
    {
        int pi = R(Pi);
        int ok = 1;
        int p = 0;
        while (p < 32)
        {
            if (((pi >> p) & 1) != 0 && StopEngines(abar + 0x100 + p * 0x80) != 0)
                ok = 0;
            p = p + 1;
        }
        if (ok != 0)
            return 0;
        HbaResets = HbaResets + 1;
        int linked = Linked(pi);                 // the disks there are: all of them come back
        W(Ghc, R(Ghc) | GhcHr);
        if (WaitReg(abar + Ghc, GhcHr, 0, 1000) != 0)
            return -1;
        W(Ghc, R(Ghc) | GhcAe);
        W(Ghc, R(Ghc) & ~GhcIe);
        // an HBA with staggered spin-up (CAP.SSS) leaves its ports off after the
        // reset until PxCMD.SUD says so (AHCI 1.3.1, 10.1.1); elsewhere the bits
        // are read-only. Not seen on QEMU (no SSS).
        p = 0;
        while (p < 32)
        {
            nint cmdReg = abar + 0x100 + p * 0x80 + PxCmd;
            if (((pi >> p) & 1) != 0)
                Sys.MmioWrite32(cmdReg, Sys.MmioRead32(cmdReg) | CmdSud | CmdPod);
            p = p + 1;
        }
        // every link there was comes up again (DET 3), at most 1 s
        // (were the first one enough, a second disk could be missed)
        int start = SVC.RunTime();
        while (SVC.RunTime() - start < 1000)
        {
            int now = Linked(pi);
            if (now != 0 && (now & linked) == linked)
                return 0;
            Sys.Sleep(5);
        }
        return 0;                                // no disk linked: none is served, but the HBA is still
    }

    // the ports of pi with a device linked (DET 3), a bit each
    private static int Linked(int pi)
    {
        int m = 0;
        int p = 0;
        while (p < 32)
        {
            if (((pi >> p) & 1) != 0 && (Sys.MmioRead32(abar + 0x100 + p * 0x80 + PxSsts) & 0xF) == 3)
                m = m | (1 << p);
            p = p + 1;
        }
        return m;
    }

    public static int HbaResets;                 // HBA resets at the start (QuiesceHba) since boot

    // one port's engines (registers at pbase) off: ST cleared, CR 0; FRE
    // cleared, FR 0 - StopMs each. 0 or -1.
    private static int StopEngines(nint pbase)
    {
        int c = Sys.MmioRead32(pbase + PxCmd);
        if ((c & (CmdSt | CmdCr | CmdFre | CmdFr)) == 0)
            return 0;
        Sys.MmioWrite32(pbase + PxCmd, c & ~CmdSt);
        if (WaitReg(pbase + PxCmd, CmdCr, 0, StopMs) != 0)
            return -1;
        Sys.MmioWrite32(pbase + PxCmd, Sys.MmioRead32(pbase + PxCmd) & ~CmdFre);
        return WaitReg(pbase + PxCmd, CmdFr, 0, StopMs);
    }

    // (reg & mask) == want within ms (running time): 0 or -1
    private static int WaitReg(nint addr, int mask, int want, int ms)
    {
        int start = SVC.RunTime();
        while (true)
        {
            int v = Sys.MmioRead32(addr);
            if (v != -1 && (v & mask) == want)
                return 0;
            if (SVC.RunTime() - start > ms)
                return -1;
            Sys.Yield();
        }
    }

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
    // shorter (hangDiv 1: `test ahci` by name, the real limits)
    private static int hangDiv = 1;

    private static int HangMs(int ms)
    {
        return P.Hang != 0 ? ms / hangDiv : ms;
    }

    // the step's time is up
    private static int Late()
    {
        if (SVC.RunTime() - stageEnd >= 0)
            return 1;
        return 0;
    }

    // wait until (reg & mask) == want, at most ms and never past the step's
    // end; 0 or -1. The time is checked after the register and before success,
    // too: a process that was not run for a while and finds the register as it
    // should be, but its time gone, has failed - a limit that a later look can
    // undo is none.
    private static int WaitPort(int reg, int mask, int want, int ms)
    {
        int start = SVC.RunTime();
        int k = 0;
        while (true)
        {
            int value = PR(reg);
            while (stall != 0 && Late() == 0)
                Sys.Sleep(2);                    // `test ahci`: not run from here until the time is gone
            if (SVC.RunTime() - start > ms || Late() != 0)
                return -1;
            if ((value & mask) == want)
                return 0;
            if (k > 64)
                Sys.Yield();
            k = k + 1;
        }
    }

    private static int stall;

    // both engines off and confirmed off (CR, then FR): 0 or -1
    private static int StopPort()
    {
        PW(PxCmd, PR(PxCmd) & ~CmdSt);
        if (stopFailLeft > 0)
        {
            stopFailLeft = stopFailLeft - 1;     // `test ahci`: the wait's result is faked
            return -1;
        }
        if (WaitPort(PxCmd, CmdCr, 0, StopMs) != 0)
            return -1;
        PW(PxCmd, PR(PxCmd) & ~CmdFre);
        return WaitPort(PxCmd, CmdFr, 0, StopMs);
    }

    // stopped, pointed at its command list and FIS area, errors cleared,
    // FIS receive on, then the command engine on and confirmed (CR): 0 or -1
    private static int StartPort()
    {
        if (StopPort() != 0)
            return -1;
        long clb = P.DmaPhys + OffClb;
        long fb = P.DmaPhys + OffFb;
        PW(PxClb, (int)clb);
        PW(PxClbu, (int)(clb >> 32));
        PW(PxFb, (int)fb);
        PW(PxFbu, (int)(fb >> 32));
        PW(PxSerr, -1);                          // write 1 to clear
        PW(PxIs, -1);
        W(GlobalIs, 1 << P.No);
        PW(PxIe, Ie());
        PW(PxCmd, PR(PxCmd) | CmdFre | CmdSud | CmdPod);
        if (WaitReady() != 0)
            return -1;
        PW(PxCmd, PR(PxCmd) | CmdSt);
        // the command engine really runs: CR (command list running) set
        // before the port counts as started
        if (WaitCr() != 0)
        {
            PW(PxCmd, PR(PxCmd) & ~CmdSt);
            return -1;
        }
        return 0;
    }

    // the device neither busy nor with data pending, by the step's end
    private static int WaitReady()
    {
        while (P.Hang != 0 && Late() == 0)
            Sys.Yield();                         // `test ahci`: it does not get ready
        if (P.Hang != 0)
            return -1;
        return WaitPort(PxTfd, TfdBsy | TfdDrq, 0, DiskTimes.RequestMs);
    }

    // IDENTIFY DEVICE into the data buffer: the sector count, LBA48
    private static int Identify()
    {
        if (Issue(AtaIdentify, 0, 0, 0, 512, 0) != 0)
        {
            Console.Write("AHCI: IDENTIFY failed on port ");
            Console.WriteLine(P.No);
            return -1;
        }
        long w = P.Dma;
        long total = (long)(uint)(FsMem.ReadU8(w + 120) | (FsMem.ReadU8(w + 121) << 8)
            | (FsMem.ReadU8(w + 122) << 16) | (FsMem.ReadU8(w + 123) << 24));
        P.Lba48 = 0;
        if ((FsMem.ReadU8(w + 167) & 4) != 0)    // word 83 bit 10
        {
            long t48 = 0;
            int k = 3;
            while (k >= 0)
            {
                t48 = (t48 << 16) | (long)(FsMem.ReadU8(w + 200 + k * 2) | (FsMem.ReadU8(w + 201 + k * 2) << 8));
                k = k - 1;
            }
            if (t48 > 0 && t48 < (1L << 48))
            {
                P.Lba48 = 1;
                total = t48;
            }
        }
        if (P.Lba48 == 0 && total > 0xFFFFFFF)
            total = 0xFFFFFFF;
        // NCQ: the HBA's (CAP.SNCQ) and the disk's (word 76 bit 8); the depth the
        // smaller of the disk's (word 75 bits 4:0, + 1) and the HBA's slots
        P.Depth = 0;
        if (sncq != 0 && P.Lba48 != 0 && (FsMem.ReadU8(w + 153) & 1) != 0)
        {
            int qd = (FsMem.ReadU8(w + 150) & 31) + 1;
            P.Depth = qd < slotsN ? qd : slotsN;
        }
        if (total <= 0)
        {
            Console.Write("AHCI: IDENTIFY gives no sectors on port ");
            Console.WriteLine(P.No);
            return -1;
        }
        P.SectorCount = total;
        // the serial number: words 10 - 19, two characters a word, the first in
        // its high byte
        if (P.Serial == null)
            P.Serial = new int[5];
        int c = 0;
        while (c < 20)
        {
            if (c % 4 == 0)
                P.Serial[c / 4] = 0;
            P.Serial[c / 4] = P.Serial[c / 4] | (FsMem.ReadU8(w + 20 + (c ^ 1)) << ((c % 4) * 8));
            c = c + 1;
        }
        return 0;
    }

    // One command in slot 0 (Exec), its failure recovered: 0, or -1 (EIO; the
    // port recovered after the error).
    private static int Issue(int command, long lba, int count, int write, int bytes, int lbaMode)
    {
        if (Exec(command, lba, count, write, bytes, lbaMode, HangMs(DiskTimes.CommandMs)) != 0)
            return Fail();
        return 0;
    }

    // One command in slot 0: the FIS (command, LBA, count), bytes of data
    // through the data buffer (write 1: to the device), waited for to the
    // end, at most ms. 0, or -1 - nothing recovered here (RecoverPort's own
    // command, the NCQ error log, uses it).
    private static int Exec(int command, long lba, int count, int write, int bytes, int lbaMode, int ms)
    {
        Stage(ms);
        if (WaitPort(PxTfd, TfdBsy | TfdDrq, 0, ms) != 0)
            return -1;
        long hdr = P.Dma + OffClb;
        long ct = P.Dma + OffCt;
        long ctPhys = P.DmaPhys + OffCt;
        // command header 0: the FIS length (5 dwords), W, one PRD entry if there is data
        int dw0 = 5;
        if (write != 0)
            dw0 = dw0 | 0x40;
        if (bytes > 0)
            dw0 = dw0 | (1 << 16);
        FsMem.WriteU32(hdr, dw0);
        FsMem.WriteU32(hdr + 4, 0);              // PRDBC: the HBA counts the bytes moved
        FsMem.WriteU32(hdr + 8, (int)ctPhys);
        FsMem.WriteU32(hdr + 12, (int)(ctPhys >> 32));
        // the command FIS (register host to device)
        int i = 0;
        while (i < 64)
        {
            FsMem.WriteU32(ct + i, 0);
            i = i + 4;
        }
        FsMem.WriteU8(ct, 0x27);
        FsMem.WriteU8(ct + 1, 0x80);             // C: a command
        FsMem.WriteU8(ct + 2, command);
        FsMem.WriteU8(ct + 4, (int)(lba & 255));
        FsMem.WriteU8(ct + 5, (int)((lba >> 8) & 255));
        FsMem.WriteU8(ct + 6, (int)((lba >> 16) & 255));
        if (lbaMode == 48)
        {
            FsMem.WriteU8(ct + 7, 0x40);
            FsMem.WriteU8(ct + 8, (int)((lba >> 24) & 255));
            FsMem.WriteU8(ct + 9, (int)((lba >> 32) & 255));
            FsMem.WriteU8(ct + 10, (int)((lba >> 40) & 255));
        }
        else if (lbaMode == 28)
            FsMem.WriteU8(ct + 7, 0x40 | (int)((lba >> 24) & 15));
        FsMem.WriteU8(ct + 12, count & 255);
        FsMem.WriteU8(ct + 13, (count >> 8) & 255);
        // PRD entry 0: the data buffer, its byte count - 1
        if (bytes > 0)
        {
            FsMem.WriteU32(ct + 0x80, (int)P.DmaPhys);
            FsMem.WriteU32(ct + 0x84, (int)(P.DmaPhys >> 32));
            FsMem.WriteU32(ct + 0x88, 0);
            FsMem.WriteU32(ct + 0x8C, bytes - 1);
        }
        Quiet();
        int lost = 0;
        if (loseIrq > 0)
        {
            loseIrq = loseIrq - 1;               // `test diskperf`: its interrupt never comes
            LostIrqs = LostIrqs + 1;
            lost = 1;
            PW(PxIe, 0);
        }
        PW(PxCi, 1);
        if (lost != 0 && Asleep() != 0)
        {
            // the message is the only sign looked for (as if the device were slow): it
            // never comes - the slice ends the wait (a bit left from before: again)
            int left = stageEnd - SVC.RunTime();
            while (left > 0)
            {
                if (left > WaitSliceMs)
                    left = WaitSliceMs;
                Waits = Waits + 1;
                if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, left << 8, 0, 0) == 0)
                {
                    SliceEnds = SliceEnds + 1;
                    break;
                }
                left = stageEnd - SVC.RunTime();
            }
        }
        // (a command the device has completed counts, whenever this process gets to
        // see it: its data is there. Only one that is not done in time fails.)
        int k = 0;
        while ((PR(PxCi) & 1) != 0 || P.Hang != 0)     // (Hang: `test ahci`, it never completes)
        {
            if ((PR(PxIs) & IsTfes) != 0 || Late() != 0)
            {
                if (lost != 0)
                    PW(PxIe, Ie());
                return -1;
            }
            if (k > 16 && Asleep() != 0)
            {
                // asleep until its message (a bit left from before: one more look)
                int left = stageEnd - SVC.RunTime();
                if (left > WaitSliceMs)
                    left = WaitSliceMs;
                if (left > 0 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, left << 8, 0, 0) == 0)
                    SliceEnds = SliceEnds + 1;   // no message in the slice
                Waits = Waits + 1;
            }
            else if (k > 64)
                Sys.Yield();                     // polled: let others run
            k = k + 1;
        }
        if (lost != 0)
            PW(PxIe, Ie());
        if ((PR(PxIs) & IsTfes) != 0 || (PR(PxTfd) & TfdErr) != 0)
            return -1;
        Quiet();
        return 0;
    }

    // `test diskperf` (DrvOps.LOSE_IRQ): the next n single commands raise no
    // interrupt (PxIE 0 while they run) - a lost message: the wait's slice
    // (WaitSliceMs) still sees the command done
    private static int loseIrq;
    public static int LostIrqs;

    /// <summary>DrvOps.LOSE_IRQ: the next n single commands without their
    /// interrupt. The commands that had none since boot.</summary>
    public static int LoseIrq(int n)
    {
        loseIrq = n;
        return LostIrqs;
    }

    // ---- vectors: several commands at once ----

    // Slot s's command: its header (the FIS length, W, one PRD entry), its
    // table - the FIS and the PRD entry: n sectors at bus address phys. Queued
    // (ncq 1): READ / WRITE FPDMA QUEUED, the count in the features, tag s in
    // count bits 7:3; else READ / WRITE DMA (EXT).
    private static void Build(int s, long lba, int n, int write, long phys, int ncq)
    {
        long hdr = P.Dma + OffClb + s * 32;
        long ct = P.Dma + OffCt + s * CtBytes;
        long ctPhys = P.DmaPhys + OffCt + s * CtBytes;
        int dw0 = 5 | (1 << 16);
        if (write != 0)
            dw0 = dw0 | 0x40;
        FsMem.WriteU32(hdr, dw0);
        FsMem.WriteU32(hdr + 4, 0);
        FsMem.WriteU32(hdr + 8, (int)ctPhys);
        FsMem.WriteU32(hdr + 12, (int)(ctPhys >> 32));
        int i = 0;
        while (i < 64)
        {
            FsMem.WriteU32(ct + i, 0);
            i = i + 4;
        }
        FsMem.WriteU8(ct, 0x27);
        FsMem.WriteU8(ct + 1, 0x80);
        FsMem.WriteU8(ct + 4, (int)(lba & 255));
        FsMem.WriteU8(ct + 5, (int)((lba >> 8) & 255));
        FsMem.WriteU8(ct + 6, (int)((lba >> 16) & 255));
        if (ncq != 0)
        {
            FsMem.WriteU8(ct + 2, write != 0 ? AtaWriteFpdma : AtaReadFpdma);
            FsMem.WriteU8(ct + 3, n & 255);              // features 7:0 = count
            FsMem.WriteU8(ct + 7, 0x40);
            FsMem.WriteU8(ct + 8, (int)((lba >> 24) & 255));
            FsMem.WriteU8(ct + 9, (int)((lba >> 32) & 255));
            FsMem.WriteU8(ct + 10, (int)((lba >> 40) & 255));
            FsMem.WriteU8(ct + 11, (n >> 8) & 255);      // features 15:8
            FsMem.WriteU8(ct + 12, s << 3);              // count 7:3 = the tag
        }
        else if (P.Lba48 != 0)
        {
            FsMem.WriteU8(ct + 2, write != 0 ? AtaWriteDmaExt : AtaReadDmaExt);
            FsMem.WriteU8(ct + 7, 0x40);
            FsMem.WriteU8(ct + 8, (int)((lba >> 24) & 255));
            FsMem.WriteU8(ct + 9, (int)((lba >> 32) & 255));
            FsMem.WriteU8(ct + 10, (int)((lba >> 40) & 255));
            FsMem.WriteU8(ct + 12, n & 255);
            FsMem.WriteU8(ct + 13, (n >> 8) & 255);
        }
        else
        {
            FsMem.WriteU8(ct + 2, write != 0 ? AtaWriteDma : AtaReadDma);
            FsMem.WriteU8(ct + 7, 0x40 | (int)((lba >> 24) & 15));
            FsMem.WriteU8(ct + 12, n & 255);
            FsMem.WriteU8(ct + 13, (n >> 8) & 255);
        }
        FsMem.WriteU32(ct + 0x80, (int)phys);
        FsMem.WriteU32(ct + 0x84, (int)(phys >> 32));
        FsMem.WriteU32(ct + 0x88, 0);
        FsMem.WriteU32(ct + 0x8C, n * 512 - 1);
    }

    // The commands of `mask` done: their PxCI bits clear (and, queued, their
    // PxSACT bits). The port's causes are cleared before each look, so a
    // completion after the look raises a new message (several completions
    // come one by one). 0, or -1 (an error, or the time).
    private static int WaitAll(int mask, int ncq)
    {
        int k = 0;
        while (true)
        {
            int st = PR(PxIs);
            if ((st & IsTfes) != 0)
                return -1;
            if (st != 0)
            {
                PW(PxIs, st);
                W(GlobalIs, 1 << P.No);
            }
            int ci = PR(PxCi) & mask;
            if (ncq != 0)
            {
                int sa = PR(PxSact) & mask;
                OutNow(sa & ~ci);
                if (ci == 0 && sa == 0 && P.Hang == 0)
                    break;
            }
            else if (ci == 0 && P.Hang == 0)
                break;
            if (Late() != 0)
                return -1;
            if (k > 16 && Asleep() != 0)
            {
                int left = stageEnd - SVC.RunTime();
                if (left > WaitSliceMs)
                    left = WaitSliceMs;
                if (left > 0 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, left << 8, 0, 0) == 0)
                    SliceEnds = SliceEnds + 1;   // no message in the slice
                Waits = Waits + 1;
            }
            else if (k > 64)
                Sys.Yield();
            k = k + 1;
        }
        if ((PR(PxIs) & IsTfes) != 0 || (PR(PxTfd) & TfdErr) != 0)
            return -1;
        return 0;
    }

    private static int BitCount(int v)
    {
        int n = 0;
        int i = 0;
        while (i < 32)
        {
            if (((v >> i) & 1) != 0)
                n = n + 1;
            i = i + 1;
        }
        return n;
    }

    // A vector's commands (k ranges, the list): the data at the start of the
    // port's buffer, range after range. In waves of the depth (NCQ) or of the
    // HBA's slots. 0, or -1 (EIO; the port recovered).
    private static int IssueV(int write, int k, long list)
    {
        int ncq = ncqOn != 0 && P.Depth > 0 ? 1 : 0;
        int wave = ncq != 0 ? P.Depth : slotsN;
        if (wave > Slots)
            wave = Slots;
        if (wave < 1)
            wave = 1;
        Stage(HangMs(DiskTimes.CommandMs));
        if (WaitPort(PxTfd, TfdBsy | TfdDrq, 0, DiskTimes.CommandMs) != 0)
            return Fail();
        int off = 0;
        int i = 0;
        while (i < k)
        {
            int m = k - i;
            if (m > wave)
                m = wave;
            int mask = 0;
            int j = 0;
            while (j < m)
            {
                int n = BlkVec.Count(list, i + j);
                Build(j, BlkVec.Lba(list, i + j), n, write, P.DmaPhys + off * 512L, ncq);
                off = off + n;
                mask = mask | (1 << j);
                j = j + 1;
            }
            Quiet();
            if (ncq != 0)
                PW(PxSact, mask);
            PW(PxCi, mask);
            if (ncq != 0)
                P.NcqCmds = P.NcqCmds + m;
            if (WaitAll(mask, ncq) != 0)
            {
                if (ncq != 0)
                    P.NcqError = 1;
                return Fail();
            }
            if (ncq != 0)
                P.NcqDone = P.NcqDone + m;
            i = i + m;
        }
        Quiet();
        return 0;
    }

    // A look at a wave of queued commands: `held` = its tags whose PxSACT bit is
    // still set (not completed: the disk clears it with its Set Device Bits FIS)
    // and whose PxCI bit is clear (the HBA has handed the command to the disk) -
    // the commands the disk holds at this moment. A bit the driver has just set
    // is not counted until the disk has taken its command. The most seen at one
    // look is MaxOut: a lower bound of the true most (a completion between two
    // looks is not seen), never more than the wave (<= the depth).
    private static void OutNow(int held)
    {
        int n = BitCount(held);
        if (n > P.MaxOut)
            P.MaxOut = n;
    }

    /// <summary>READV / WRITEV (BlkVec): k ranges (checked by the caller: on this
    /// disk, none overlapping, MAX_SECTORS in all) from / to buf. 0 or -1.</summary>
    public static int Vector(int write, int k, long list, long buf)
    {
        if (Able() == 0 || k < 1 || k > BlkVec.MAX_SEGS)
            return -1;
        int total = 0;
        int i = 0;
        while (i < k)
        {
            total = total + BlkVec.Count(list, i);
            i = i + 1;
        }
        if (total < 1 || total * 512 > DataBytes)
            return -1;
        if (write != 0)
            FsMem.Copy(P.Dma, buf, total * 512);
        if (IssueV(write, k, list) != 0)
            return -1;
        if (write == 0)
            FsMem.Copy(buf, P.Dma, total * 512);
        P.Vectors = P.Vectors + 1;
        return 0;
    }

    /// <summary>DrvOps.NCQ (`test ahci`): 1 vectors queued when the disk can
    /// (the start), 0 never (multi-slot DMA commands instead). The selected
    /// disk's depth in use (0 = none).</summary>
    public static int SetNcq(int on)
    {
        ncqOn = on;
        if (P == null || on == 0)
            return 0;
        return P.Depth;
    }

    /// <summary>DrvOps.STATS (the selected disk): 0 its NCQ depth, 1 queued
    /// commands issued, 2 MaxOut (the most the disk held at one look, OutNow), 3 vectors, 4 the HBA's
    /// slots, 5 failed commands, 6 COMRESETs, 7 1 = NCQ on for vectors, 8 sleeps
    /// for an interrupt, 9 NCQ error logs read, 10 sleeps that ended by time
    /// with no message (since boot; 8 - 10 the driver's, every disk), 11 queued
    /// commands completed without error, 12 MaxOut reset to 0 for a new
    /// measurement (-> 0), 13 - 17 the serial number (IDENTIFY), 4 characters
    /// each, the first in the low byte, 18 queued checks after an NCQ error
    /// (QueueCheck; the driver's, every disk), 19 the tags the last one's SDB FIS reported completed.</summary>
    public static int Stats(int what)
    {
        if (P == null)
            return -1;
        if (what == 0)
            return P.Depth;
        if (what == 1)
            return P.NcqCmds;
        if (what == 2)
            return P.MaxOut;
        if (what == 3)
            return P.Vectors;
        if (what == 4)
            return slotsN;
        if (what == 5)
            return P.Errors;
        if (what == 6)
            return P.ComResets;
        if (what == 7)
            return ncqOn;
        if (what == 8)
            return Waits;
        if (what == 9)
            return NcqLogReads;
        if (what == 10)
            return SliceEnds;
        if (what == 11)
            return P.NcqDone;
        if (what == 12)
        {
            P.MaxOut = 0;
            return 0;
        }
        if (what >= 13 && what <= 17)
            return P.Serial != null ? P.Serial[what - 13] : 0;
        if (what == 18)
            return QueueChecks;
        if (what == 19)
            return CheckSdb;
        if (what == 20)
            return SigLateTaken;
        if (what == 21)
            return SigDropped;
        return -1;
    }

    /// <summary>DrvOps.BAD_VEC (`test ahci`): a vector of 4 one-sector reads
    /// whose third lies past the disk's end - the device refuses it (queued:
    /// an NCQ error). -1 expected, the port recovered.</summary>
    public static int BadVector(long list)
    {
        if (P == null || P.Ready == 0)
            return -2;
        BlkVec.Set(list, 0, 0, 1);
        BlkVec.Set(list, 1, 8, 1);
        BlkVec.Set(list, 2, P.SectorCount + 8, 1);
        BlkVec.Set(list, 3, 16, 1);
        if (P.Lba48 == 0 && P.SectorCount + 8 >= (1L << 28))
            return -3;
        if (Able() == 0)
            return -2;
        return IssueV(0, 4, list);
    }

    // the port's interrupt causes cleared, then its bit of the HBA's: the next
    // cause is a new message
    private static void Quiet()
    {
        PW(PxIs, -1);
        W(GlobalIs, 1 << P.No);
    }

    public static int Waits;                     // sleeps for the interrupt since boot
    public static int SliceEnds;                 // ... that ended by time, no message (a lost or a late one)

    // `test ahci`: the next n stops of the port report "does not stop" - only
    // the result is faked (ST is cleared as ever)
    private static int stopFailLeft;

    // `test ahci` (RecoveryTest): the next n waits for CR report "not
    // running" - only the wait's result is faked; the registers are never
    // touched by it (0 = off, the normal path)
    private static int crFailLeft;

    // the wait for PxCMD.CR after ST (500 ms): 0, or -1
    private static int WaitCr()
    {
        if (crFailLeft > 0)
        {
            crFailLeft = crFailLeft - 1;
            return -1;
        }
        return WaitPort(PxCmd, CmdCr, CmdCr, StopMs);
    }

    // The port brought up: started (recovered if the first start fails),
    // the disk identified, ready. The boot's path and `test ahci`'s. 0 or -1;
    // -2: a port found without a signature has no ATA disk (SigCheck).
    // All of it is one request's time.
    private static int BringUp()
    {
        Begin();
        Stage(DiskTimes.RestartMs);
        if (StartPort() != 0)
        {
            Console.Write("AHCI: initial start of port ");
            Console.Write(P.No);
            Console.WriteLine(" failed; recovering");
            if (RecoverPort() != 0)
                return -1;
        }
        if (P.SigLate != 0)
        {
            int s = SigCheck();
            if (s != 0)
                return s;
        }
        if (Identify() != 0)
        {
            P.Ready = 0;
            return -1;
        }
        P.Ready = 1;
        P.RecoverLater = 0;
        return 0;
    }

    // A port found with no signature (SigLate), now started (FIS receive on):
    // the device's D2H FIS sets PxSIG - waited for SigMs; none by then: one
    // COMRESET (the device sends a new one) and a new start, waited again.
    // 0: an ATA disk (SigLate cleared); -2: no ATA disk on the port (none
    // answered, or another device, e.g. ATAPI) - BringUp's caller drops it;
    // -1: the port did not start again after the COMRESET.
    private static int SigCheck()
    {
        int sig = WaitSig();
        if (sig == SigNone)
        {
            Stage(DiskTimes.ResetMs);
            if (ComReset() != 0 || StartPort() != 0)
                return -1;
            sig = WaitSig();
        }
        Console.Write("AHCI: port ");
        Console.Write(P.No);
        if (sig != SigAta)
        {
            Console.Write(" has no ATA disk (signature ");
            Console.Write(sig);
            Console.WriteLine(") - not served");
            return -2;
        }
        Console.WriteLine(": the disk's signature came once FIS receive was on (the firmware had reset the HBA)");
        SigLateTaken = SigLateTaken + 1;
        P.SigLate = 0;
        return 0;
    }

    private static int WaitSig()
    {
        int start = SVC.RunTime();
        int sig = PR(PxSig);
        while (sig == SigNone && SVC.RunTime() - start < SigMs)
        {
            Sys.Yield();
            sig = PR(PxSig);
        }
        return sig;
    }

    public static int SigLateTaken;              // ports found without a signature, an ATA disk once started (DrvOps.STATS 20)
    public static int SigDropped;                // ... and not one: dropped (STATS 21)

    // Recover a failed port - the ONE place that decides how (tries,
    // timeouts, when the disk goes offline; the boot and every failed
    // command use it):
    //   1. stop the port (command + FIS engines), clear SERR / IS, start it
    //      (CR confirmed);
    //   2. if that fails: COMRESET (AHCI 10.4.2: DET 1 -> 0, the link back
    //      within 1 s) - only with both engines confirmed stopped (ComReset) -
    //      then one more start (CR confirmed).
    // 0 only when the command engine is confirmed running; else the disk is
    // offline (Ready 0: every request after it is EIO) and -1. Another port
    // is never touched: its disk goes on as it was.
    // Step 1 has RestartMs, step 2 ResetMs, both within the request's time.
    // When the request has no time left for both (this process was not run for
    // seconds: the host stopped the machine) that says nothing about the port:
    // it is not offline, the recovery is put off to the start of the next request,
    // which has its whole time (Able). -1.
    private static int RecoverPort()
    {
        if (reqEnd - SVC.RunTime() < DiskTimes.RestartMs + DiskTimes.ResetMs - RecoverSlackMs)
        {
            P.RecoverLater = 1;
            return -1;
        }
        P.RecoverLater = 0;
        int ok = 0;
        Stage(HangMs(DiskTimes.RestartMs));
        if (StopPort() == 0)
        {
            if (dieInRecovery != 0)
                FsMem.WriteU32(16, 0);           // `test ahci`: this process dies here, the port stopped
            PW(PxSerr, -1);
            PW(PxIs, -1);
            if (StartPort() == 0)
                ok = 1;
            // a queued command failed: the disk takes no command until its NCQ
            // error log (page 10h) is read - else the COMRESET below
            if (ok != 0 && P.NcqError != 0)
            {
                if (Exec(AtaReadLogExt, 0x10, 1, 0, 512, 48, StopMs) == 0)
                    NcqLogReads = NcqLogReads + 1;
                else
                    ok = 0;
            }
        }
        if (ok == 0)
        {
            // (a hang the COMRESET frees: the real device's own time, whole)
            Stage(P.Hang == 1 ? HangMs(DiskTimes.ResetMs) : DiskTimes.ResetMs);
            if (ComReset() == 0 && StartPort() == 0)
                ok = 1;
        }
        // a queued command failed: one queued command alone must complete
        // before any other is issued (QueueCheck). Out of time for it (this
        // process was not run): put off like the recovery itself.
        if (ok != 0 && P.NcqError != 0 && QueueCheck() != 0)
        {
            if (Late() != 0)
            {
                P.RecoverLater = 1;
                return -1;
            }
            ok = 0;
        }
        if (ok != 0)
            P.NcqError = 0;
        if (ok == 0)
        {
            P.Ready = 0;
            Console.Write("AHCI: port ");
            Console.Write(P.No);
            Console.WriteLine(" does not recover; the disk is offline");
            return -1;
        }
        return 0;
    }

    private const int RecoverSlackMs = 500;      // what a command at its limit may have overrun
    public static int QueueChecks;               // queued checks after an NCQ error since boot (STATS 18)
    public static int CheckSdb;                  // the last check's SDB FIS: the tags it reported completed (STATS 19; 1 = this one alone)

    // After a queued command's error, the port recovered: one queued read alone
    // (tag 0, LBA 0, one sector into the port's buffer - the failed request's,
    // its data void) must complete before the next request's commands. QEMU
    // (hw/ide/ahci.c, 10.2) needs it: a queued command that completes while the
    // port's FIS receive is off - its engines stopped for the recovery, the
    // COMRESET's cancel - leaves its tag in the emulated disk's "finished" set,
    // which only the next Set Device Bits FIS clears; that FIS then also clears
    // the PxSACT bits of new commands with those tags, before their data came
    // (the throttled slow test disk: the next vector read stale data
    // and its late DMA spoiled the request after it). This command's FIS carries
    // the old tags away while nothing else is queued. On a disk that aborts
    // every queued command on an error (as ATA requires) it is one more read,
    // and proof that queued commands work again. 0, or -1.
    private static int QueueCheck()
    {
        Stage(StopMs);
        if (WaitPort(PxTfd, TfdBsy | TfdDrq, 0, StopMs) != 0)
            return -1;
        Build(0, 0, 1, 0, P.DmaPhys, 1);
        FsMem.WriteU32(P.Dma + OffFb + 0x5C, 0);   // the SDB FIS's completed tags, to see this one's
        Quiet();
        PW(PxSact, 1);
        PW(PxCi, 1);
        if (WaitAll(1, 1) != 0)
            return -1;
        Quiet();
        QueueChecks = QueueChecks + 1;
        CheckSdb = FsMem.ReadU32(P.Dma + OffFb + 0x5C);
        return 0;
    }
    public static int NcqLogReads;               // NCQ error logs read in a recovery since boot

    // 1 iff a command may be issued: the disk is up, a recovery put off done
    private static int Able()
    {
        if (P == null)
            return 0;
        if (P.Ready != 0 && P.RecoverLater != 0)
            RecoverPort();
        return P.Ready != 0 && P.RecoverLater == 0 ? 1 : 0;
    }

    // A failed ATA command is EIO, counted. The port is recovered for the
    // commands after it - the failed one is never retried, so -1 even when
    // the recovery works.
    private static int Fail()
    {
        Errors = Errors + 1;
        P.Errors = P.Errors + 1;
        RecoverPort();
        return -1;
    }

    // `test ahci`: the process dies in the recovery after the next error
    private static int dieInRecovery;

    /// <summary>DrvOps.HANG on the selected port: mode 1 / 2 on -> 1. 0: off;
    /// the port is brought up if it went down. 1 = it was ready (the COMRESET
    /// freed it), 2 = ready with the hang still on (wrong), 0 = it was offline
    /// and is up again, -1 = it does not come up.</summary>
    public static int SetHang(int mode)
    {
        if (P == null)
            return -1;
        int was = P.Hang;
        hangDiv = (mode & DiskTimes.HangShort) != 0 ? DiskTimes.HangDiv : 1;
        mode = mode & ~DiskTimes.HangShort;
        P.Hang = mode;
        if (mode != 0)
            return 1;
        if (P.Ready != 0)
            return was == 0 ? 1 : 2;             // 2: ready although nothing freed the device (a wait that did not count)
        if (BringUp() != 0)
            return -1;
        return 0;
    }

    /// <summary>DrvOps.OFFLINE on the selected port (`test ahci`, the units'
    /// independence): 1 - its engines stopped (confirmed) and the disk offline,
    /// as a port that does not recover; 0 - brought up again. 0, or -1.</summary>
    public static int SetOffline(int on)
    {
        if (P == null)
            return -1;
        if (on != 0)
        {
            Begin();
            Stage(DiskTimes.RestartMs);
            P.Ready = 0;
            return StopPort();
        }
        if (P.Ready != 0)
            return 0;
        return BringUp();
    }

    /// <summary>DrvOps.BAD_READ: a read past the disk's end (the device refuses
    /// it); die 1: the process dies in the recovery that follows. -1.</summary>
    public static int BadRead(int die)
    {
        if (P == null)
            return -1;
        dieInRecovery = die;
        int r = Issue(P.Lba48 != 0 ? AtaReadDmaExt : AtaReadDma, P.SectorCount + 8, 1, 0, 512, P.Lba48 != 0 ? 48 : 28);
        dieInRecovery = 0;
        return r;
    }

    /// <summary>`test ahci` (DiskTestOps.RECOVERY_TEST, SYS_FAT_CRASH 17): the
    /// nine recovery cases on the selected port's live disk, inside one
    /// request of this single-threaded server (no other request sees the
    /// offline moments; the disk is brought up again before it returns). The
    /// results of the waits for CR (crFailLeft) and for the stop
    /// (stopFailLeft) are injected; the command errors are real - a read /
    /// write past the disk's end, which the device refuses.
    ///   1 start works                         -> identified, ready
    ///   2 start fails, recovery's restart works -> identified, ready
    ///   3 restart fails too, COMRESET + start  -> identified, ready
    ///   4 every start fails                   -> offline (Ready 0), then up again
    ///   5 a read fails, recovery works        -> -1, the next read works
    ///   6 a write fails, recovery fails       -> -1, offline, the next read EIO, then up again
    ///     (a test disk only - TestDisk: no write command, not even one past the
    ///     end, is sent to any other)
    ///   7 a read fails, the port does not stop  -> no COMRESET, offline, EIO, then up again
    ///   8 the time goes by unseen during a wait -> the wait fails
    ///   9 ... before a recovery                 -> EIO, not offline, the next request recovers
    /// 0, or 10 * case + the step that failed.</summary>
    public static int RecoveryTest(long buf)
    {
        if (P == null || P.Ready == 0)
            return 1;
        crFailLeft = 0;
        int r = 0;
        // 1
        if (BringUp() != 0 || P.Ready != 1)
            r = 11;
        // 2: the boot's start fails once
        if (r == 0)
        {
            crFailLeft = 1;
            if (BringUp() != 0 || P.Ready != 1)
                r = 21;
            else if (crFailLeft != 0)
                r = 22;
        }
        // 3: the boot's start and recovery's restart fail; COMRESET's start works
        if (r == 0)
        {
            int c0 = ComResets;
            crFailLeft = 2;
            if (BringUp() != 0 || P.Ready != 1)
                r = 31;
            else if (crFailLeft != 0)
                r = 32;
            else if (ComResets != c0 + 1)
                r = 33;
        }
        // 4: all three starts fail: offline
        if (r == 0)
        {
            crFailLeft = 3;
            if (BringUp() != -1)
                r = 41;
            else if (P.Ready != 0)
                r = 42;
            else if (ReadSectors(0, 1, buf) != -1)
                r = 43;                          // EIO while offline
            crFailLeft = 0;
            if (BringUp() != 0 && r == 0)
                r = 44;
        }
        long past = P.SectorCount + 8;           // the device refuses it
        if (P.Lba48 == 0 && past >= (1L << 28))
            past = -1;
        // 5: a real read error, recovered: the read is -1, the next one works
        if (r == 0 && past > 0)
        {
            Begin();
            int e0 = Errors;
            if (Issue(P.Lba48 != 0 ? AtaReadDmaExt : AtaReadDma, past, 1, 0, 512, P.Lba48 != 0 ? 48 : 28) != -1)
                r = 51;
            else if (Errors != e0 + 1)
                r = 52;
            else if (P.Ready != 1)
                r = 53;
            else if (ReadSectors(0, 1, buf) != 0)
                r = 54;
        }
        // 6: a real write error, and the recovery fails (both starts): offline
        if (r == 0 && past > 0 && IsTestDisk() != 0)
        {
            Begin();
            crFailLeft = 2;
            if (Issue(P.Lba48 != 0 ? AtaWriteDmaExt : AtaWriteDma, past, 1, 1, 512, P.Lba48 != 0 ? 48 : 28) != -1)
                r = 61;
            else if (P.Ready != 0)
                r = 62;
            else if (ReadSectors(0, 1, buf) != -1)
                r = 63;
            crFailLeft = 0;
            if (BringUp() != 0 && r == 0)
                r = 64;
            if (r == 0 && ReadSectors(0, 1, buf) != 0)
                r = 65;
        }
        // 7: neither stop is confirmed (the recovery's, COMRESET's own): no
        // COMRESET is sent, the disk is offline
        if (r == 0 && past > 0)
        {
            int c0 = ComResets;
            Begin();
            stopFailLeft = 2;
            if (Issue(P.Lba48 != 0 ? AtaReadDmaExt : AtaReadDma, past, 1, 0, 512, P.Lba48 != 0 ? 48 : 28) != -1)
                r = 71;
            else if (ComResets != c0)
                r = 72;
            else if (stopFailLeft != 0)
                r = 73;
            else if (P.Ready != 0 || ReadSectors(0, 1, buf) != -1)
                r = 74;
            stopFailLeft = 0;
            if (BringUp() != 0 && r == 0)
                r = 75;
            if (r == 0 && ReadSectors(0, 1, buf) != 0)
                r = 76;
        }
        // 8: a wait whose time went by while this process was not run fails,
        // though the register is as it should be; one in time does not
        if (r == 0)
        {
            Begin();
            if (WaitPort(PxTfd, TfdBsy | TfdDrq, 0, 1000) != 0)
                r = 81;
            Stage(20);
            stall = 1;
            if (r == 0 && WaitPort(PxTfd, TfdBsy | TfdDrq, 0, 1000) != -1)
                r = 82;
            stall = 0;
            if (r == 0 && WaitPort(PxTfd, TfdBsy | TfdDrq, 0, 1000) != -1)
                r = 83;                          // the step's time is gone already
            Begin();
            if (r == 0 && WaitPort(PxTfd, TfdBsy | TfdDrq, 0, 1000) != 0)
                r = 84;
        }
        // 9: a request whose time is gone before its recovery could start (the
        // machine was stopped): EIO, the disk not offline, no COMRESET; the next
        // request recovers the port and reads
        if (r == 0)
        {
            int c0 = ComResets;
            int e0 = Errors;
            Begin();
            reqEnd = SVC.RunTime() - 1;
            if (Issue(P.Lba48 != 0 ? AtaReadDmaExt : AtaReadDma, 0, 1, 0, 512, P.Lba48 != 0 ? 48 : 28) != -1)
                r = 91;
            else if (Errors != e0 + 1 || ComResets != c0)
                r = 92;
            else if (P.Ready != 1 || P.RecoverLater != 1)
                r = 93;
            Begin();
            if (ReadSectors(0, 1, buf) != 0 && r == 0)
                r = 94;
            else if (r == 0 && (P.RecoverLater != 0 || P.Ready != 1 || ComResets != c0))
                r = 95;
        }
        crFailLeft = 0;
        stopFailLeft = 0;
        stall = 0;
        Begin();
        if (P.Ready == 0)
            BringUp();                           // never leave a disk (the root disk) offline
        if (r == 0 && past <= 0)
            r = 2;                               // cases 5 - 7 not run (no sector past the end reachable)
        return r;
    }

    // COMRESET: DET = 1 for at least 1 ms, then 0; the link up again
    // (DET = 3) within 1 s, its errors cleared. Only with the command and the
    // FIS receive engine confirmed stopped: an engine that does not stop is
    // hardware in an unknown state - its link control is not touched, -1 (the
    // disk goes offline). 0 or -1.
    private static int ComReset()
    {
        if (StopPort() != 0)
            return -1;
        ComResets = ComResets + 1;
        P.ComResets = P.ComResets + 1;
        if (P.Hang == 2)
            P.Hang = 0;                          // `test ahci`: the reset frees the device
        PW(PxSctl, (PR(PxSctl) & ~0xF) | 1);
        Sys.Sleep(2);
        PW(PxSctl, PR(PxSctl) & ~0xF);
        if (WaitPort(PxSsts, 0xF, 3, 1000) != 0)
            return -1;
        PW(PxSerr, -1);
        PW(PxIs, -1);
        return 0;
    }

    /// <summary>n sectors (1..120) from lba into buf: 0 or -1.</summary>
    public static int ReadSectors(long lba, int n, long buf)
    {
        if (Able() == 0 || n <= 0 || n * 512 > DataBytes || lba < 0 || lba > P.SectorCount - n)
            return -1;
        int r;
        if (P.Lba48 != 0)
            r = Issue(AtaReadDmaExt, lba, n, 0, n * 512, 48);
        else
            r = Issue(AtaReadDma, lba, n, 0, n * 512, 28);
        if (r != 0)
            return -1;
        FsMem.Copy(buf, P.Dma, n * 512);
        return 0;
    }

    /// <summary>n sectors (1..120) from buf to lba: 0 or -1.</summary>
    public static int WriteSectors(long lba, int n, long buf)
    {
        if (Able() == 0 || n <= 0 || n * 512 > DataBytes || lba < 0 || lba > P.SectorCount - n)
            return -1;
        FsMem.Copy(P.Dma, buf, n * 512);
        if (P.Lba48 != 0)
            return Issue(AtaWriteDmaExt, lba, n, 1, n * 512, 48);
        return Issue(AtaWriteDma, lba, n, 1, n * 512, 28);
    }

    /// <summary>The drive's write cache on the medium: 0 or -1.</summary>
    public static int Flush()
    {
        if (Able() == 0)
            return -1;
        return Issue(P.Lba48 != 0 ? AtaFlushExt : AtaFlush, 0, 0, 0, 0, 0);
    }
}
