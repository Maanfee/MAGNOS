namespace M12.User;

/// <summary>
/// DRV/XHCI.ELF - the USB host controller driver, its own process: an
/// xHCI controller (PCI class 0C0330 - the USB host interface of every PC
/// since about 2012, USB 1.1 to 3.x), the first boot-protocol keyboard and
/// every USB disk (mass storage, SCSI over Bulk-Only: Drivers/UsbStorage.cs;
/// up to 8, each a unit), on its root ports and behind hubs (Drivers/UsbHub.cs,
/// up to 5 tiers). Up to 16 devices (hubs included), each a slot of its own (a
/// device record: its slot, root port, route string, speed, transaction
/// translator, output context and rings - its own block of the DMA region).
/// Every xHCI controller (up to 4 - a PC often has two, the boot stick may be
/// on either): one process drives them
/// all, each with its own registers, DMA region, rings, slots and interrupt
/// (CtrlSel; a device record names its controller).
///
/// The controller: the PCI manager lists it; this driver - privileged
/// (CAP_SYS_RAWIO, from Init) - takes it while it is free (DEV_ASSIGN:
/// Core/PCI.cs allows exactly that), maps BAR0 uncached, halts and
/// resets it, and gives it one DMA region (below 4 GB, 64 KiB aligned):
///   the device context base array, the command ring, one event ring and
///   its segment table, an input context and each device's output context,
///   each device's control endpoint ring, the keyboard endpoint's ring, the
///   disk's two bulk rings, a buffer for control data, 8 report buffers, the
///   disk's command / status blocks and its 64 KiB data buffer (on a 64 KiB
///   boundary: one TRB moves it); the controller's scratchpad pages after
///   them when it asks for any.
/// Rings are 64 TRBs, the last one a link back with the cycle toggle.
///
/// The keyboard: a root port with a device connected is reset (USB 2;
/// USB 3 links train themselves), then Enable Slot, Address Device, the
/// device and configuration descriptors (GET_DESCRIPTOR on EP0), the first
/// interface of class 3 / subclass 1 / protocol 1 (HID boot keyboard) and
/// its interrupt IN endpoint, SET_CONFIGURATION, SET_PROTOCOL (boot),
/// SET_IDLE (reports on change only), Configure Endpoint, and 8 Normal TRBs
/// queued on the endpoint. Each 8-byte boot report that comes back goes to
/// the keyboard's class driver (DRV/KEYBOARD.ELF, Drivers/Keyboard.cs) as
/// three mailbox messages (Protocol/UsbProtocol.cs) and its TRB is queued
/// again. LEDs: SET_REPORT (output), on the class driver's request.
///
/// The split: this file was part of KEYBOARD.ELF; the host
/// controller is its own driver so more class drivers (USB storage, a
/// mouse) can use it. The enumeration knows two classes: the boot keyboard
/// (its interrupt reports streamed) and the USB disk (served to
/// its disk server SRV/USBDISK.ELF over RPC: this process is the service
/// SVC_USB and answers SVC_USB_DISK).
///
/// A boot module (SVC_USB, module 10; the kernel starts it
/// again when its client or Init asks - ProcessSvc): the USB disk can hold the
/// volume, so its driver cannot be a file on it. It finds and lists its
/// controller itself (Dev.FindFunction, DEV_ADD - the PCI manager comes later,
/// from the volume), as DRV/AHCI.ELF and DRV/NVME.ELF; no capability (until
/// then Init started it with CAP_SYS_RAWIO and it claimed SVC_USB). It still
/// announces itself to Init (its parent); Init learns its pid from the kernel
/// (SVC_PID - never from the announce: anyone may send Init a message) and
/// hands it to the keyboard's class driver.
///
/// Waiting: the controller's interrupt - interrupter 0's own message (MSI-X /
/// MSI, DEV_MSI_BIND), else polling (every 8 ms; no line - INTx - is
/// used) - the mailbox and the disk's RPC port, all in one wait
/// (SYS_NOTIFY_WAIT flags 1 | 2); a disk request waits for its transfer by
/// the interrupt (polled without one); the rest of this file polls the event
/// ring.
/// </summary>
public static partial class xHCI
{
    // capability registers
    private const int CapLength = 0x00;
    private const int HcsParams1 = 0x04;
    private const int HcsParams2 = 0x08;
    private const int HccParams1 = 0x10;
    private const int DbOff = 0x14;
    private const int RtsOff = 0x18;
    // operational registers (bar + CAPLENGTH)
    private const int UsbCmd = 0x00;
    private const int UsbSts = 0x04;
    private const int PageSize = 0x08;
    private const int Crcr = 0x18;
    private const int Dcbaap = 0x30;
    private const int Config = 0x38;
    private const int PortBase = 0x400;
    private const int CmdRun = 1;
    private const int CmdReset = 2;
    private const int CmdInte = 4;
    private const int StsHalted = 1;
    private const int StsEint = 8;
    private const int StsCnr = 1 << 11;
    // PORTSC
    private const int PsCcs = 1;
    private const int PsPed = 2;
    private const int PsPr = 1 << 4;
    private const int PsPrc = 1 << 21;
    private const int PsCsc = 1 << 17;
    private const int PsKeep = 0x0E00C3E0;      // the RW bits a write must keep (PLS, PP, PIC, wake); the W1C ones as 0
    // interrupter 0 (runtime + 0x20)
    private const int Iman = 0x00;
    private const int Erstsz = 0x08;
    private const int Erstba = 0x10;
    private const int Erdp = 0x18;

    // TRB types
    private const int TrbNormal = 1;
    private const int TrbSetup = 2;
    private const int TrbData = 3;
    private const int TrbStatus = 4;
    private const int TrbLink = 6;
    private const int TrbEnableSlot = 9;
    private const int TrbAddressDevice = 11;
    private const int TrbConfigureEp = 12;
    private const int TrbDisableSlot = 10;
    private const int TrbEvaluateCtx = 13;
    private const int TrbResetEp = 14;
    private const int TrbSetDequeue = 16;
    private const int TrbStopEp = 15;
    private const int TrbNoOpCmd = 23;
    private const int EvTransfer = 32;
    private const int EvCommand = 33;
    private const int CcSuccess = 1;
    private const int CcStall = 6;
    private const int CcShort = 13;
    private const int CcSlotNotEnabled = 11;
    private const int CcCmdRingStopped = 24;
    private const int CcCmdAborted = 25;
    // the USB Legacy Support extended capability (xECP id 1)
    private const int CapLegacy = 1;
    private const int LegBiosOwned = 1 << 16;
    private const int LegOsOwned = 1 << 24;
    private const int LegKeepBits = (0x7 << 1) | (0xFF << 5) | (0x7 << 17);   // USBLEGCTLSTS: the SMI enables cleared, reserved kept
    private const int LegSmiEvents = 0x7 << 29;                               // ... its W1C SMI events cleared

    // the DMA region
    private const int OffDcbaa = 0x0000;         // 256 slots x 8
    private const int OffCmd = 0x1000;
    private const int OffEvent = 0x1400;
    private const int OffErst = 0x1800;
    private const int OffInput = 0x2000;         // 33 contexts of up to 64 bytes
    private const int OffIntr = 0x4400;          // the keyboard's interrupt IN ring
    private const int OffCtrlBuf = 0x5000;       // 512 bytes
    private const int OffReports = 0x5400;       // 8 x 64
    // the device records' blocks (many devices, hubs): record i's
    // at OffDevs + i * DevBytes - its output context, EP0 ring, and a disk's
    // bulk rings, CBW and CSW
    private const int OffDevs = 0x10000;
    private const int DevBytes = 0x2000;
    private const int DevOut = 0x0000;           // the output context (32 x up to 64 bytes)
    private const int DevEp0 = 0x0800;           // the EP0 ring
    private const int DevBulkIn = 0x0C00;        // a disk's bulk IN ring
    private const int DevBulkOut = 0x1000;       // ... its bulk OUT ring
    private const int DevCbw = 0x1400;           // ... its command block wrapper (31 bytes)
    private const int DevCsw = 0x1440;           // ... its status wrapper (13 bytes)
    // each disk's data buffer (64 KiB on a 64 KiB boundary: one TRB moves it):
    // disk u's at OffDisks + u * DataBytes - its own, so an endpoint never
    // confirmed stopped (DiskOff) can write into no other disk's buffer
    private const int OffDisks = 0x30000;
    private const int DataBytes = 0x10000;
    private const int MaxDisks = 8;
    private const int RegionBytes = 0xB0000;     // the scratchpad array, then its pages, from here
    private const int MaxRegion = 4 * 1024 * 1024;   // the kernel's DMA_ALLOC limit
    private const int Ring = 64;
    private const int Reports = 8;

    // Several controllers (a PC often has two - the
    // chipset's and one of its own for USB 3.x or the front ports - and the boot
    // stick may be on either; until then the first one only). One process drives
    // them all, up to MaxCtl: each has its own registers, DMA region (its device
    // context array, command and event rings, scratchpad; its devices' records'
    // blocks and its disks' buffers), slots and interrupt. The fields below are
    // those of controller curCtl: CtrlSel loads a controller's, saving the one
    // before (as DiskSel does a disk's); a device record names its controller
    // (dCtrl) and Use(rec) selects it. The rings' offsets are the same in every
    // region; ring 0 (commands) is a controller's own, the others a record's.
    private const int MaxCtl = 4;
    private static int nCtl;                     // controllers found
    private static int curCtl = -1;
    private static nint[] cBar, cOp, cIr, cDb;         // register addresses (the high window: whole)
    private static DeviceHandle?[] cDev;
    private static int[] cBdf, cOk, cCtx, cPorts, cIrq, cMsi, cEvIdx, cEvCcs, cCmdIdx, cCmdPcs, cSlotsOn, cCmdBroken, cEp0Off;
    private static long[] cMem, cPhys;
    private static int[] dCtrl;                  // a device record's controller
    public static int Controllers;               // controllers running (DrvOps.STATS 35)

    private static nint bar;                     // the mapped BAR0 (the high window: whole)
    private static nint op;                      // operational registers
    private static nint ir;                      // interrupter 0
    private static nint db;                      // doorbell array
    private static int ctxSize;                  // 32 or 64 bytes
    private static int maxPorts;
    private static long mem;                     // the DMA region (user address)
    private static long phys;
    private static DeviceHandle? dev;            // the controller, null: not to be had
    public static int IrqBit;                    // the controller's notification bit, 0 = polled
    private static int msi;                      // 1 = a message (MSI-X / MSI): no acknowledge

    // rings: 0 command, 1 the keyboard endpoint, then three of each device
    // record: its EP0, a disk's bulk IN and bulk OUT (Ep0Ring, BulkInRing,
    // BulkOutRing)
    private const int RingKbd = 1;
    private const int Rings = 2 + 3 * Devs;
    private static int Ep0Ring(int rec) { return 2 + 3 * rec; }
    private static int BulkInRing(int rec) { return 3 + 3 * rec; }
    private static int BulkOutRing(int rec) { return 4 + 3 * rec; }
    private static int DevOff(int rec) { return OffDevs + rec * DevBytes; }
    private static int OutOff(int rec) { return DevOff(rec) + DevOut; }
    private static int[] ringOff;
    private static int[] ringIdx;
    private static int[] ringPcs;
    private static int evIdx;
    private static int evCcs;
    private static long[] trbBuf;                // the keyboard ring's TRB i -> its report buffer

    // the device EP0 requests act on now (Use): its record, slot, root port,
    // EP0 ring
    private static int curRec = -1;
    private static int slot;
    private static int port;
    private static int ep0R = 2;
    // the device records (Devs - the devices and hubs set up, at most this
    // many slots): slot (0 = free), root port, speed (1 full, 2 low, 3 high,
    // 4 super), route string (the hub ports below the root port, a nibble a
    // tier), tier (0: on a root port), the transaction translator a full / low
    // speed device behind a high-speed hub uses (that hub's slot and port, 0
    // none), and a hub's port count (0: not a hub)
    private const int Devs = 16;
    private static int[] dSlot;
    private static int[] dPort;
    private static int[] dSpeed;
    private static int[] dRoute;
    private static int[] dTier;
    private static int[] dTtSlot;
    private static int[] dTtPort;
    private static int[] dHubPorts;
    private static int slotsOn;                  // slots enabled (CONFIG): min(the controller's, Devs)
    private static int kbdRec = -1;              // the keyboard's record, -1 none
    private static int kbdSlot;                  // the keyboard's slot (its reports' events)
    private static int kbdDci;
    private static int kbdIface;
    private static int kbdConfig;                // its configuration value (SET_CONFIGURATION)
    // the last command / control transfer's completion
    private static int cmdDone;
    private static int cmdCode;
    private static int cmdSlot;
    private static int ctrlDone;
    private static int ctrlCode;
    // which completion is awaited: the command's TRB, the control transfer's
    // TRBs (setup, data, status) and slot. An event for any other TRB is a
    // late one - of a request that timed out - and never completes the one
    // waiting now (it did: a flag set by whatever came).
    private static long cmdExpect;
    private static long ctrlT0, ctrlT1, ctrlT2;
    private static int ctrlSlotExp;
    private static int cmdBroken;                // the command ring could not be stopped after a timeout: no more commands
    public static int LateEvents;                // completions of no awaited request (diagnostics, `test usb`)
    private static int dropCmdBell, dropCtrlBell;   // `test usb`: the next doorbell not rung (a request that never completes)
    private static int forceAbort;               // self-test 2: AbortCommand as with a running ring (QEMU's never runs between commands)
    private static long abortAt;                 // the last command aborted (AbortCommand, running ring)
    public static int CmdReRuns;                 // completions of abortAt or a command before it in its 64-byte line after an abort: ran (again)
    private static int reRunSlot;                // the slot of the last such completion (an Enable Slot that ran late)
    private static int ep0Off;                   // 1 = an EP0 not confirmed stopped: no more control transfers (StopEp)
    private static int failEp;                   // `test usbdisk`: the next StopEp's commands taken as failed (2: after a real Stop)
    public static int EpNotStopped;              // StopEp found an endpoint not stopped (DrvOps.STATS 28)
    public static int Ready;                     // 1 = the keyboard's reports flow
    public static int InitError;                 // 1 = the BIOS kept the controller (USB off; subscribers get NoDevice)

    // controller c's fields from now on (the current one's saved first)
    private static void CtrlSel(int c)
    {
        if (c == curCtl || c < 0 || c >= nCtl)
            return;
        if (curCtl >= 0)
        {
            int o = curCtl;
            cBar[o] = bar;
            cOp[o] = op;
            cIr[o] = ir;
            cDb[o] = db;
            cCtx[o] = ctxSize;
            cPorts[o] = maxPorts;
            cDev[o] = dev;
            cIrq[o] = IrqBit;
            cMsi[o] = msi;
            cEvIdx[o] = evIdx;
            cEvCcs[o] = evCcs;
            cCmdIdx[o] = ringIdx[0];
            cCmdPcs[o] = ringPcs[0];
            cSlotsOn[o] = slotsOn;
            cCmdBroken[o] = cmdBroken;
            cEp0Off[o] = ep0Off;
            cMem[o] = mem;
            cPhys[o] = phys;
        }
        curCtl = c;
        bar = cBar[c];
        op = cOp[c];
        ir = cIr[c];
        db = cDb[c];
        ctxSize = cCtx[c];
        maxPorts = cPorts[c];
        dev = cDev[c];
        IrqBit = cIrq[c];
        msi = cMsi[c];
        evIdx = cEvIdx[c];
        evCcs = cEvCcs[c];
        ringIdx[0] = cCmdIdx[c];
        ringPcs[0] = cCmdPcs[c];
        slotsOn = cSlotsOn[c];
        cmdBroken = cCmdBroken[c];
        ep0Off = cEp0Off[c];
        mem = cMem[c];
        phys = cPhys[c];
    }

    // the arrays every controller shares (once, before any controller)
    private static void CommonInit()
    {
        cBdf = new int[MaxCtl];
        cOk = new int[MaxCtl];
        cBar = new nint[MaxCtl];
        cOp = new nint[MaxCtl];
        cIr = new nint[MaxCtl];
        cDb = new nint[MaxCtl];
        cCtx = new int[MaxCtl];
        cPorts = new int[MaxCtl];
        cDev = new DeviceHandle?[MaxCtl];
        cIrq = new int[MaxCtl];
        cMsi = new int[MaxCtl];
        cEvIdx = new int[MaxCtl];
        cEvCcs = new int[MaxCtl];
        cCmdIdx = new int[MaxCtl];
        cCmdPcs = new int[MaxCtl];
        cSlotsOn = new int[MaxCtl];
        cCmdBroken = new int[MaxCtl];
        cEp0Off = new int[MaxCtl];
        cMem = new long[MaxCtl];
        cPhys = new long[MaxCtl];
        int c = 0;
        while (c < MaxCtl)
        {
            cEvCcs[c] = 1;
            cCmdPcs[c] = 1;
            c = c + 1;
        }
        ringOff = new int[Rings];
        ringIdx = new int[Rings];
        ringPcs = new int[Rings];
        trbBuf = new long[Ring];
        ringOff[0] = OffCmd;
        ringOff[RingKbd] = OffIntr;
        int rr = 0;
        while (rr < Devs)
        {
            ringOff[Ep0Ring(rr)] = DevOff(rr) + DevEp0;
            ringOff[BulkInRing(rr)] = DevOff(rr) + DevBulkIn;
            ringOff[BulkOutRing(rr)] = DevOff(rr) + DevBulkOut;
            rr = rr + 1;
        }
        dSlot = new int[Devs];
        dPort = new int[Devs];
        dSpeed = new int[Devs];
        dRoute = new int[Devs];
        dTier = new int[Devs];
        dTtSlot = new int[Devs];
        dTtPort = new int[Devs];
        dHubPorts = new int[Devs];
        dCtrl = new int[Devs];
        DisksInit();
        HotPlugInit();
        int k = 0;
        while (k < Rings)
        {
            ringIdx[k] = 0;
            ringPcs[k] = 1;
            k = k + 1;
        }
    }

    // every running controller's events (Poll)
    private static void PollAll()
    {
        int c = 0;
        while (c < nCtl)
        {
            if (cOk[c] != 0)
            {
                CtrlSel(c);
                Poll();
            }
            c = c + 1;
        }
    }

    // 1 if every running controller has its interrupt (none polled)
    private static int AllIrq()
    {
        int c = 0;
        while (c < nCtl)
        {
            if (cOk[c] != 0 && (c == curCtl ? IrqBit : cIrq[c]) == 0)
                return 0;
            c = c + 1;
        }
        return 1;
    }

    private static int FirstOk()
    {
        int c = 0;
        while (c < nCtl && cOk[c] == 0)
            c = c + 1;
        return c < nCtl ? c : 0;
    }

    private static int R(nint a) { return Sys.MmioRead32(a); }
    private static void W(nint a, int v) { Sys.MmioWrite32(a, v); }
    private static void W64(nint a, long v)
    {
        Sys.MmioWrite32(a, (int)v);
        Sys.MmioWrite32(a + 4, (int)(v >> 32));
    }
    private static void M32(long off, int v)
    {
        FsMem.WriteU32(mem + off, v);
    }
    private static int M32r(long off)
    {
        return FsMem.ReadU32(mem + off);
    }

    /// <summary>Every xHCI controller (class 0C0330; up to MaxCtl), each
    /// listed, taken, reset and running; then the devices on each (the
    /// keyboard, the disks, hubs). 0 when at least one runs, or -1 (a message
    /// says why).</summary>
    public static int Start()
    {
        CommonInit();
        int bdf = -1;
        nCtl = 0;
        while (nCtl < MaxCtl)
        {
            bdf = Dev.FindFunctionAfter(M12.Abi.SyscallABI.PCI_CLASS_XHCI, "usb", bdf);    // serial bus, USB, xHCI
            if (bdf < 0)
                break;
            cBdf[nCtl] = bdf;
            nCtl = nCtl + 1;
        }
        if (nCtl == 0)
        {
            Console.WriteLine("usb: no xHCI controller");
            return -1;
        }
        int c = 0;
        while (c < nCtl)
        {
            CtrlSel(c);
            if (StartOne(cBdf[c]) == 0)
            {
                cOk[c] = 1;
                Controllers = Controllers + 1;
                Console.Write("usb: controller ");
                Console.Write(c);
                Console.Write(" (PCI ");
                Console.Write((cBdf[c] >> 8) & 255);
                Console.Write(":");
                Console.Write((cBdf[c] >> 3) & 31);
                Console.Write(".");
                Console.Write(cBdf[c] & 7);
                Console.Write("), ");
                Console.Write(maxPorts);
                Console.WriteLine(" ports");
            }
            c = c + 1;
        }
        if (Controllers == 0)
            return -1;
        c = 0;
        while (c < nCtl)
        {
            if (cOk[c] != 0)
            {
                CtrlSel(c);
                Enumerate();
            }
            c = c + 1;
        }
        CtrlSel(FirstOk());
        if (kbdRec < 0)
            Console.WriteLine("usb: no keyboard found");
        if (disks == 0)
            Console.WriteLine("usb: no USB disk found");
        return 0;
    }

    // controller bdf (the current one, CtrlSel): listed, taken from the
    // firmware, reset and running. 0, or -1 (a message says why).
    private static int StartOne(int bdf)
    {
        dev = DeviceHandle.Open(bdf, "usb");
        if (dev == null)
            return -1;
        // memory decoding only until the firmware has let go: this driver's
        // bus mastering never overlaps the BIOS's use of the controller
        bar = dev.MapBar(0);
        if (bar == 0)
            return -1;
        if (TakeFromBios() != 0)
        {
            // the firmware still owns it: no register of it is written any
            // more, our bus mastering stays off, and it stays assigned to
            // this driver so no other process takes it. Not released: that
            // would turn memory decoding off under the firmware's SMI code.
            // USB stays off (subscribers: NoDevice) - an initialization error.
            InitError = 1;
            Console.WriteLine("usb: the BIOS did not hand the xHCI controller over in 1 s; USB is off (initialization error)");
            return -1;
        }
        if (!dev.EnableDma())
            return -1;
        if (Reset() != 0)
            return -1;
        return 0;
    }

    private static int WaitReg(nint a, int mask, int want, int ms)
    {
        long start = Sys.Uptime();
        while ((R(a) & mask) != want)
        {
            if (Sys.Uptime() - start > ms)
                return -1;
            Sys.Yield();
        }
        return 0;
    }

    // The BIOS -> OS handoff (xHCI 4.22.1): a firmware that drove the
    // controller for its own USB keyboard (SMIs) gives it up when the OS
    // sets OS Owned in the USB Legacy Support capability; it has 1 s to
    // clear BIOS Owned. Then the legacy SMIs are disabled. Without the
    // capability (QEMU) there is nothing to take over. 0, or -1: the BIOS
    // kept it - clearing BIOS Owned ourselves would not stop the firmware's
    // SMI code from driving the controller, so that is never done.
    private static int TakeFromBios()
    {
        long barSize = dev!.BarSize(0);
        int at = ((R(bar + HccParams1) >> 16) & 0xFFFF) * 4;
        int n = 0;
        while (at != 0 && at + 8 <= barSize && n < 64)
        {
            int c = R(bar + at);
            if ((c & 0xFF) == CapLegacy)
            {
                if ((c & LegBiosOwned) != 0)
                {
                    W(bar + at, c | LegOsOwned);
                    if (WaitReg(bar + at, LegBiosOwned, 0, 1000) != 0)
                        return -1;
                    Console.WriteLine("usb: the BIOS handed the controller over");
                }
                else
                    W(bar + at, c | LegOsOwned);
                W(bar + at + 4, (R(bar + at + 4) & LegKeepBits) | LegSmiEvents);   // no more SMIs
                return 0;
            }
            int next = (c >> 8) & 0xFF;
            at = next == 0 ? 0 : at + next * 4;
            n = n + 1;
        }
        return 0;
    }

    private static int Reset()
    {
        int capLen = R(bar + CapLength) & 0xFF;
        int hcs1 = R(bar + HcsParams1);
        int hcs2 = R(bar + HcsParams2);
        int hcc1 = R(bar + HccParams1);
        op = bar + capLen;
        db = bar + (R(bar + DbOff) & ~3);
        ir = bar + (R(bar + RtsOff) & ~0x1F) + 0x20;
        maxPorts = (hcs1 >> 24) & 0xFF;
        int maxSlots = hcs1 & 0xFF;
        ctxSize = ((hcc1 >> 2) & 1) != 0 ? 64 : 32;
        int scratch = (((hcs2 >> 21) & 0x1F) << 5) | ((hcs2 >> 27) & 0x1F);

        W(op + UsbCmd, R(op + UsbCmd) & ~CmdRun);
        if (WaitReg(op + UsbSts, StsHalted, StsHalted, 1000) != 0)
        {
            Console.WriteLine("usb: the controller does not halt");
            return -1;
        }
        W(op + UsbCmd, CmdReset);
        if (WaitReg(op + UsbCmd, CmdReset, 0, 1000) != 0 || WaitReg(op + UsbSts, StsCnr, 0, 1000) != 0)
        {
            Console.WriteLine("usb: the controller does not reset");
            return -1;
        }

        // scratchpad pages are the controller's page size (PAGESIZE: bit n =
        // 2^(n+12) bytes), page aligned; their array (64-byte aligned) first
        int pageBits = R(op + PageSize) & 0xFFFF;
        int page = 0;
        int b = 0;
        while (b < 16 && page == 0)
        {
            if ((pageBits & (1 << b)) != 0)
                page = 4096 << b;
            b = b + 1;
        }
        if (page == 0 || page > 65536)
        {
            Console.Write("usb: unsupported controller page size bits ");
            Console.WriteLine(pageBits);
            return -1;
        }
        int arrBytes = (scratch * 8 + page - 1) / page * page;
        long bytes = (long)RegionBytes + (scratch > 0 ? arrBytes + (long)scratch * page : 0);
        if (bytes > MaxRegion)
        {
            Console.Write("usb: the controller asks for too many scratchpad pages: ");
            Console.WriteLine(scratch);
            return -1;
        }
        DmaBuffer region = dev!.AllocDma((int)bytes, 65536);
        if (region.Address == 0)
            return -1;
        mem = region.Address;
        phys = region.Bus;
        ringIdx[0] = 0;                          // this controller's command ring
        ringPcs[0] = 1;
        cmdBroken = 0;
        ep0Off = 0;
        // scratchpad pages, if the controller wants any (up to 1023): their
        // array at RegionBytes, the pages after it, the array in DCBAA[0]
        if (scratch > 0)
        {
            int i = 0;
            while (i < scratch)
            {
                long p = phys + RegionBytes + arrBytes + (long)i * page;
                M32(RegionBytes + i * 8, (int)p);
                M32(RegionBytes + i * 8 + 4, (int)(p >> 32));
                i = i + 1;
            }
            long arr = phys + RegionBytes;
            M32(OffDcbaa, (int)arr);
            M32(OffDcbaa + 4, (int)(arr >> 32));
        }
        slotsOn = maxSlots < Devs ? maxSlots : Devs;
        W(op + Config, slotsOn);
        W64(op + Dcbaap, phys + OffDcbaa);
        W64(op + Crcr, (phys + OffCmd) | 1);
        // one event ring segment of Ring TRBs
        M32(OffErst, (int)(phys + OffEvent));
        M32(OffErst + 4, (int)((phys + OffEvent) >> 32));
        M32(OffErst + 8, Ring);
        evIdx = 0;
        evCcs = 1;
        W(ir + Erstsz, 1);
        W64(ir + Erdp, phys + OffEvent);
        W64(ir + Erstba, phys + OffErst);

        // the interrupt as a notification bit: a message of its own (MSI-X /
        // MSI); polled without one (no line - INTx - is used)
        IrqBit = dev.BindMessage(0);
        msi = IrqBit != 0 ? 1 : 0;
        W(ir + Iman, 3);                         // IE, and a pending IP cleared
        int cmd = CmdRun;
        if (IrqBit != 0)
            cmd = cmd | CmdInte;
        W(op + UsbCmd, cmd);
        if (WaitReg(op + UsbSts, StsHalted, 0, 1000) != 0)
        {
            Console.WriteLine("usb: the controller does not run");
            return -1;
        }
        return 0;
    }

    // ---- rings ----

    // one TRB on ring r (its cycle bit last); its bus address
    private static long Enqueue(int r, int d0, int d1, int d2, int d3)
    {
        int i = ringIdx[r];
        long off = ringOff[r] + i * 16;
        M32(off, d0);
        M32(off + 4, d1);
        M32(off + 8, d2);
        M32(off + 12, d3 | ringPcs[r]);
        long at = phys + off;
        i = i + 1;
        if (i == Ring - 1)
        {
            // the link back to the start, the producer's cycle toggled after it
            long linkOff = ringOff[r] + (Ring - 1) * 16;
            long start = phys + ringOff[r];
            M32(linkOff, (int)start);
            M32(linkOff + 4, (int)(start >> 32));
            M32(linkOff + 8, 0);
            M32(linkOff + 12, (TrbLink << 10) | 2 | ringPcs[r]);
            ringPcs[r] = ringPcs[r] ^ 1;
            i = 0;
        }
        ringIdx[r] = i;
        return at;
    }

    private static void Ring0(int target)
    {
        W(db, target);
    }

    private static void RingSlot(int s, int target)
    {
        W(db + s * 4, target);
    }

    // ---- events ----

    /// <summary>Every event the controller has posted: command completions
    /// and control transfers recorded, keyboard reports handed on and their
    /// TRBs queued again. The interrupt's pending bits cleared.</summary>
    public static void Poll()
    {
        // the pending bits first (xHCI 4.17.5): USBSTS.EINT, then IMAN.IP -
        // an event posted while the ring is drained raises them again
        W(op + UsbSts, StsEint);
        W(ir + Iman, 3);                         // IP cleared (W1C), IE kept
        int n = 0;
        while (true)
        {
            long off = OffEvent + evIdx * 16;
            int d3 = M32r(off + 12);
            if ((d3 & 1) != evCcs)
                break;
            int d0 = M32r(off);
            int d1 = M32r(off + 4);
            int d2 = M32r(off + 8);
            Event(d0, d1, d2, d3);
            evIdx = evIdx + 1;
            if (evIdx == Ring)
            {
                evIdx = 0;
                evCcs = evCcs ^ 1;
            }
            n = n + 1;
        }
        if (n > 0)
            W64(ir + Erdp, (phys + OffEvent + evIdx * 16) | 8);   // EHB: handled
    }

    private static void Event(int d0, int d1, int d2, int d3)
    {
        int type = (d3 >> 10) & 0x3F;
        int code = (d2 >> 24) & 0xFF;
        long evTrb = (long)(uint)d0 | ((long)d1 << 32);
        if (type == EvCommand)
        {
            if (cmdExpect == 0 || evTrb != cmdExpect)
            {
                LateEvents = LateEvents + 1;     // a command that timed out, a ring stop: not the awaited one
                // the aborted command, or one before it in its 64-byte line,
                // completed after the abort: it ran late, or the ring
                // restarted before it (AbortCommand). The ring's stop event
                // names it too - that is no run.
                if (abortAt != 0 && evTrb >= (abortAt & ~(long)0x3F) && evTrb <= abortAt && code != CcCmdRingStopped && code != CcCmdAborted)
                {
                    CmdReRuns = CmdReRuns + 1;
                    reRunSlot = (d3 >> 24) & 0xFF;
                }
                return;
            }
            cmdCode = code;
            cmdSlot = (d3 >> 24) & 0xFF;
            cmdDone = 1;
            return;
        }
        if (type == EvPortChange)
        {
            PortChangeEvent(d0);                 // handled in the main loop (HotPlug)
            return;
        }
        if (type != EvTransfer)
            return;
        int ep = (d3 >> 16) & 0x1F;
        if (ep == 1)
        {
            if (((d3 >> 24) & 0xFF) != ctrlSlotExp || evTrb == 0
                || (evTrb != ctrlT0 && evTrb != ctrlT1 && evTrb != ctrlT2))
            {
                LateEvents = LateEvents + 1;     // a transfer that timed out (or another slot's): not this one
                return;
            }
            ctrlCode = code;
            ctrlDone = 1;
            return;
        }
        int evSlot = (d3 >> 24) & 0xFF;
        if (IsDiskSlot(evSlot) != 0)
        {
            DiskEvent(ep, evTrb, code, d2 & 0xFFFFFF);
            return;
        }
        if (HubEvent(evSlot, ep, code, evTrb) != 0)
            return;                              // a hub's status change (HotPlug)
        if (ep != kbdDci || Ready == 0 || evSlot != kbdSlot || curCtl != dCtrl[kbdRec])
            return;
        long trb = ((long)(uint)d0 | ((long)d1 << 32)) - (phys + OffIntr);
        int i = (int)(trb / 16);
        if (i < 0 || i >= Ring)
            return;
        long buf = trbBuf[i];
        if (code == CcSuccess || code == CcShort)
            Deliver(buf);
        if (code == CcSuccess || code == CcShort)
            QueueReport(buf);
    }

    // ---- the class driver (Protocol/UsbProtocol.cs) ----

    private static int subscriber = -1;          // the keyboard driver's pid, -1 none
    private static int allowed = -1;             // the one pid Init lets subscribe (UsbMsg.KeyboardPid)
    public static int Dropped;                   // reports no subscriber took (its mailbox full)
    public static int Denials;                   // subscriptions refused (not the named driver)

    // one boot report to the subscriber: three messages, in order. A full
    // mailbox is waited for a little (the driver drains it at once), then
    // the report is dropped - never the reports after it.
    private static void Deliver(long buf)
    {
        if (subscriber < 0)
            return;
        int m0 = (UsbMsg.Report0 << 24) | (FsMem.ReadU8(buf) << 16) | (FsMem.ReadU8(buf + 2) << 8) | FsMem.ReadU8(buf + 3);
        int m1 = (UsbMsg.Report1 << 24) | (FsMem.ReadU8(buf + 4) << 16) | (FsMem.ReadU8(buf + 5) << 8) | FsMem.ReadU8(buf + 6);
        int m2 = (UsbMsg.Report2 << 24) | (FsMem.ReadU8(buf + 7) << 16);
        if (SendTo(m0) != 0 || SendTo(m1) != 0 || SendTo(m2) != 0)
            Dropped = Dropped + 1;
    }

    private static int SendTo(int m)
    {
        int tries = 0;
        while (tries < 200)
        {
            int r = Sys.Send(subscriber, m);
            if (r >= 0)
                return 0;
            if (Sys.Errno() == Capability.ESRCH)
            {
                subscriber = -1;                 // the driver is gone: its successor subscribes again
                return -1;
            }
            Sys.Yield();
            tries = tries + 1;
        }
        return -1;
    }

    // the mailbox: Init names the keyboard driver; only that pid may
    // subscribe (anyone else: Denied) and set the LEDs
    private static void Messages(nint sb)
    {
        while (true)
        {
            int m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV, sb, M12.Abi.SyscallABI.RECV_NOWAIT, 0);
            if (m == -1)
                return;
            int from = FsMem.ReadU32(sb);
            if (UsbMsg.Tag(m) == UsbMsg.KeyboardPid && from == Sys.GetPpid())
            {
                allowed = m & 0xFFFFFF;
                if (subscriber != allowed)
                    subscriber = -1;             // the old driver's subscription ends
            }
            else if (m == UsbMsg.SubscribeKeyboard)
            {
                if (from != allowed || allowed <= 0)
                {
                    Denials = Denials + 1;
                    Sys.Send(from, UsbMsg.Denied);
                }
                else
                {
                    subscriber = from;
                    Sys.Send(from, Ready != 0 ? UsbMsg.Ready | dPort[kbdRec] : UsbMsg.NoDevice);
                }
            }
            else if ((m & unchecked((int)0xFFFF0000)) == UsbMsg.Leds && from == subscriber)
                SetLeds(m & 7);
            else if ((m & unchecked((int)0xFFFF0000)) == UsbMsg.Test)
            {
                if ((Sys.CapInfo(M12.Abi.SyscallABI.CI_CAPS, from) & Sys.CAP_SYS_ADMIN) == 0)
                    Sys.Send(from, UsbMsg.Denied);
                else
                    Sys.Send(from, UsbMsg.TestResult | (SelfTest(m & 0xFF) & 0xFFFF));
            }
        }
    }

    /// <summary>DRV/XHCI.ELF: announces itself to Init, takes the controller
    /// once the PCI manager has listed it, sets the keyboard up, then serves:
    /// the controller's interrupt (polled every 8 ms without one) and the
    /// mailbox (class drivers: Protocol/UsbProtocol.cs).</summary>
    public static void Main()
    {
        nint sb = Heap.Alloc(8);
        int ppid = Sys.GetPpid();
        int t = 0;
        while (ppid > 0 && t < 64 && Sys.Send(ppid, UsbMsg.Announce) < 0)
        {
            Sys.Yield();
            t = t + 1;
        }
        int ok = Start();
        // the USB disk's driver (SVC_USB) - whenever the controller is this
        // process's: with no disk it answers "not ready"
        int serving = ClaimDisk();
        int wf = serving != 0 ? 3 : 1;          // the mailbox, and the RPC port when serving
        while (true)
        {
            if (ok == 0 && AllIrq() != 0)
                Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, wf, 0, 0);   // the IRQ, a message or a request
            else if (ok == 0)
                Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, wf | (8 << 8), 0, 0);   // polled: 8 ms at most
            else
                Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, wf, 0, 0);   // no controller: messages (requests) only
            if (ok == 0)
            {
                PollAll();
                HotPlug();
            }
            Messages(sb);
            if (serving != 0)
                ServeDisk();
        }
    }

    private static void QueueReport(long buf)
    {
        int i = ringIdx[RingKbd];
        trbBuf[i] = buf;
        long p = phys + (buf - mem);
        Enqueue(RingKbd, (int)p, (int)(p >> 32), 8, (TrbNormal << 10) | (1 << 5) | (1 << 2));  // IOC, ISP
        RingSlot(kbdSlot, kbdDci);              // the keyboard's doorbell - not the current device's (Use)
    }

    private static int WaitFlag(int which, int ms)
    {
        long start = Sys.Uptime();
        while (true)
        {
            Poll();
            if (which == 0 && cmdDone != 0)
                return 0;
            if (which == 1 && ctrlDone != 0)
                return 0;
            if (Sys.Uptime() - start > ms)
                return -1;
            Sys.Yield();
        }
    }

    // one command: its completion code (1 = success), -1 timed out
    private static int Command(int d0, int d1, int d3)
    {
        if (cmdBroken != 0)
            return -1;
        cmdDone = 0;
        long at = Enqueue(0, d0, d1, 0, d3);
        cmdExpect = at;
        int dropped = dropCmdBell;
        if (dropCmdBell != 0)
            dropCmdBell = 0;
        else
            Ring0(0);
        if (WaitFlag(0, 1000) != 0)
        {
            cmdExpect = 0;
            // (a real computer: `test pci` 130 / 131 failed with
            // nothing on the screen to say why - one line for each request
            // that gets no answer, the self-tests' own not-rung one apart)
            if (dropped == 0)
                Console.WriteLine("usb: command TRB type {0} (slot {1}) got no answer in 1 s", (d3 >> 10) & 63, (d3 >> 24) & 255);
            AbortCommand(at);
            return -1;
        }
        cmdExpect = 0;
        return cmdCode;
    }

    // A command that did not complete is still on the ring - it would run
    // late, ahead of the next one. A ring not running (CRR 0: QEMU's between
    // commands) runs nothing: the TRB, not yet done, is made a No Op - the
    // next doorbell runs that and goes on. A running ring (a real
    // controller's, CRR 1) is stopped (CRCR Command Abort: a command
    // executing is aborted, none starts) and restarted past it:
    // - CA is written in all 64 bits, the low dword first (as Linux since
    //   2021): some controllers act on CRCR only when its high dword is
    //   written - a real computer (`test pci` 131 = 13) never
    //   stopped on the low one alone;
    // - the pointer in it is where the ring goes on - a ring that stops
    //   between the two writes takes it. CRCR holds a 64-byte line (bits
    //   63:6), and the command after the aborted one is not always on one:
    //   the ring is padded with No Op TRBs (never run) to the next line - p,
    //   its cycle state the ring's there (RCS). Commands go one at a time,
    //   so nothing else is on the ring past the aborted one. (The aborted
    //   TRB's own line, as first written, restarted the ring up to three
    //   commands before it: they ran again, CmdReRuns);
    // - stopped, CRCR is written again with p: where the ring goes on is p
    //   whatever it did between the two writes (xHCI 5.4.5: the pointer is
    //   taken while CRR is 0);
    // - CA_WAIT_MS to stop: xHCI 4.6.1.2 has 5 s (it was 1 s).
    // A ring that does not stop: no more commands (the state is unknown).
    // No CRCR write with CRR 0 otherwise: QEMU then sets the ring's cycle
    // state 1 whatever RCS says (xhci_ring_init) - forceAbort (self-test 2)
    // takes this path there only with the ring's cycle 1.
    private const int CA_WAIT_MS = 5000;
    private static void AbortCommand(long at)
    {
        long off = at - phys;
        int running = (R(op + Crcr) & 8) != 0 ? 1 : 0;
        abortAt = at;
        if (running == 0 && forceAbort == 0)
        {
            M32(off + 12, (TrbNoOpCmd << 10) | (M32r(off + 12) & 1));   // its cycle bit kept
            return;
        }
        forceAbort = 0;
        while ((ringIdx[0] & 3) != 0)            // to the next 64-byte line (the Link TRB at the end: Enqueue)
            Enqueue(0, 0, 0, 0, TrbNoOpCmd << 10);
        long p = phys + ringOff[0] + ringIdx[0] * 16;
        int rcs = ringPcs[0];
        W64(op + Crcr, p | (uint)rcs | 4);             // CA
        long start = Sys.Uptime();
        while ((R(op + Crcr) & 8) != 0)          // CRR: still running
        {
            Poll();
            if (Sys.Uptime() - start > CA_WAIT_MS)
            {
                cmdBroken = 1;
                Console.WriteLine("usb: the command ring does not stop in {0} ms (CRCR {1:X}, USBSTS {2:X}) - no more commands", CA_WAIT_MS, R(op + Crcr), R(op + UsbSts));
                return;
            }
            Sys.Yield();
        }
        Poll();                                  // its stop / abort events (late: not awaited)
        W64(op + Crcr, p | (uint)rcs);                 // stopped: the ring goes on at p
        M32(off + 12, (TrbNoOpCmd << 10) | (M32r(off + 12) & 1));   // (never reached again: p is past it)
    }

    // a control transfer on EP0: 8 setup bytes, len bytes to/from the
    // control buffer (in = 1: device to host). The completion code (1 / 13 ok).
    private static int Control(int reqType, int request, int value, int index, int len)
    {
        if (ep0Off != 0)
            return -1;
        int in1 = (reqType & 0x80) != 0 ? 1 : 0;
        int trt = 0;
        if (len > 0)
            trt = in1 != 0 ? 3 : 2;
        ctrlDone = 0;
        ctrlSlotExp = slot;
        ctrlT1 = 0;
        // (one TD a stage, as xHCI has it - no Chain between them: Setup
        // has no CH bit, a Data stage chains only the TRBs of its own TD)
        ctrlT0 = Enqueue(ep0R, reqType | (request << 8) | (value << 16), index | (len << 16), 8,
            (TrbSetup << 10) | (1 << 6) | (trt << 16));                  // IDT
        if (len > 0)
        {
            long b = phys + OffCtrlBuf;
            ctrlT1 = Enqueue(ep0R, (int)b, (int)(b >> 32), len, (TrbData << 10) | (in1 << 16));
        }
        int statusIn = (len > 0 && in1 != 0) ? 0 : 1;
        ctrlT2 = Enqueue(ep0R, 0, 0, 0, (TrbStatus << 10) | (1 << 5) | (statusIn << 16));  // IOC
        int droppedCtrl = dropCtrlBell;
        if (dropCtrlBell != 0)
            dropCtrlBell = 0;
        else
            RingSlot(slot, 1);
        if (WaitFlag(1, 1000) != 0)
        {
            if (droppedCtrl == 0)
                Console.WriteLine("usb: control request {0:X2}/{1} on slot {2} got no answer in 1 s", reqType, request, slot);
            ctrlT0 = 0;
            ctrlT1 = 0;
            ctrlT2 = 0;
            AbandonEp0();
            return -1;
        }
        ctrlT0 = 0;
        ctrlT1 = 0;
        ctrlT2 = 0;
        return ctrlCode;
    }

    // A control transfer that timed out is still on EP0's ring: the next
    // doorbell would run it first. The endpoint is stopped (or reset, if it
    // halted) and its dequeue pointer set past it - it never runs. When that
    // fails, no control transfer is made again (on any device: they share the
    // control buffer) - the endpoint may still move data, or run the old one
    // first: the keyboard's reports go on (its interrupt endpoint), a disk
    // recovery fails (offline).
    private static int AbandonEp0()
    {
        if (slot <= 0)
            return -1;
        long deq = phys + ringOff[ep0R] + ringIdx[ep0R] * 16;
        int stop = StopEp(slot, OutOff(curRec), 1);
        int setDeq = stop == 0 ? Command((int)deq | ringPcs[ep0R], (int)(deq >> 32), (TrbSetDequeue << 10) | (1 << 16) | (slot << 24)) : 0;
        if (stop != 0 || setDeq != CcSuccess)
        {
            ep0Off = 1;
            Console.WriteLine("usb: a control endpoint did not stop (slot {0}: stop {1}, Set TR Dequeue code {2}, EP0 state {3}) - no more control transfers",
                slot, stop, setDeq, M32r(OutOff(curRec) + ctxSize) & 7);
            return -1;
        }
        return 0;
    }

    // Endpoint dci of slot s stopped - or reset, if it halted: its transfers
    // no longer run (xHCI 4.6.9, 4.6.8). When neither command succeeds (an
    // endpoint already stopped refuses both - Context State Error; a command
    // ring that does not answer), its state is read back from the device's
    // output context (outOff): Halted, Stopped or Error - quiet, its ring and
    // buffers may be used again. Anything else (Running) - the controller may
    // still move data on it: they must not be. 0 quiet, -2 not.
    private static int StopEp(int s, int outOff, int dci)
    {
        int ok;
        if (failEp != 0)
        {
            if (failEp == 2)
                Command(0, 0, (TrbStopEp << 10) | (dci << 16) | (s << 24));
            failEp = 0;
            ok = 0;
        }
        else
            ok = Command(0, 0, (TrbStopEp << 10) | (dci << 16) | (s << 24)) == CcSuccess
                || Command(0, 0, (TrbResetEp << 10) | (dci << 16) | (s << 24)) == CcSuccess ? 1 : 0;
        if (ok != 0)
            return 0;
        int state = M32r(outOff + dci * ctxSize) & 7;
        if (state == 2 || state == 3 || state == 4)
            return 0;
        EpNotStopped = EpNotStopped + 1;
        return -2;
    }

    /// <summary>`test pci` (UsbMsg.Test, from a process with CAP_SYS_ADMIN):
    /// a request whose doorbell is not rung times out, then the next one is
    /// made. A timed-out request left on its ring would run with the next
    /// doorbell - and the controller here runs both at once, so only what it
    /// did shows it: 1 - SET_CONFIGURATION 0 (it would unconfigure the
    /// keyboard), then GET_CONFIGURATION must still say the keyboard's;
    /// 2 - Enable Slot not rung, aborted, then Enable Slot: no completion of
    /// the aborted one (nor of one before it) may come (CmdReRuns - it ran). 0, or the step that failed; 0xFF no
    /// keyboard. 3 - a hub's status-change endpoint (`test usbhub`,
    /// HubSelfTest). 4 - a Disable Slot that fails quarantines its device
    /// record (`test usbhub`, QuarantineSelfTest). </summary>
    private static int SelfTest(int op1)
    {
        if (op1 == 3)
            return HubSelfTest();
        if (op1 == 4)
            return QuarantineSelfTest();
        if (op1 == 1)
        {
            if (Ready == 0 || kbdRec < 0 || kbdConfig <= 0)
                return 0xFF;
            Use(kbdRec);
            dropCtrlBell = 1;
            if (Control(0x00, 9, 0, 0, 0) != -1)  // SET_CONFIGURATION 0 - never rung
                return 1;
            Zero(OffCtrlBuf, 512);
            int gc = Control(0x80, 8, 0, 0, 1);       // GET_CONFIGURATION
            if (Ok(gc) == 0)
            {
                Console.WriteLine("usb: self-test 1: GET_CONFIGURATION code {0} after the not-rung request (control off {1}, command ring off {2})", gc, ep0Off, cmdBroken);
                return 2;
            }
            if (Cb(0) != kbdConfig)
            {
                Control(0x00, 9, kbdConfig, 0, 0);   // the late one ran: configured again
                return 3;
            }
            return 0;
        }
        if (op1 == 2)
        {
            CtrlSel(kbdRec >= 0 ? dCtrl[kbdRec] : FirstOk());
            int es = Command(0, 0, TrbEnableSlot << 10);
            if (es != CcSuccess)
            {
                Console.WriteLine("usb: self-test 2: Enable Slot code {0} (command ring off {1})", es, cmdBroken);
                return 11;
            }
            int s0 = cmdSlot;
            Command(0, 0, (TrbDisableSlot << 10) | (s0 << 24));
            // the abort as a running ring has it (forceAbort - QEMU's never
            // runs between commands), the not-rung TRB not on a 64-byte line:
            // a ring restarted at that line's start runs the commands before
            // it again (CmdReRuns). No Op commands until it is not on one,
            // with the ring's cycle 1 at p (QEMU: any CRCR write sets 1).
            int pad = 0;
            while ((ringPcs[0] == 0 || (ringIdx[0] & 3) == 0 || ringIdx[0] > Ring - 6) && pad < 2 * Ring)
            {
                Command(0, 0, TrbNoOpCmd << 10);
                pad = pad + 1;
            }
            int reRuns = CmdReRuns;
            forceAbort = 1;
            dropCmdBell = 1;
            if (Command(0, 0, TrbEnableSlot << 10) != -1)   // never rung
                return 12;
            if (cmdBroken != 0 || Command(0, 0, TrbEnableSlot << 10) != CcSuccess)
                return 13;
            int s3 = cmdSlot;
            Command(0, 0, (TrbDisableSlot << 10) | (s3 << 24));
            // the not-rung Enable Slot (or a command before it) completed
            // after the abort: it ran. (The test is not "the next
            // Enable Slot gets the slot freed last" - 14: QEMU's way; a real
            // controller need not give that one, a PC gave another.)
            if (CmdReRuns != reRuns)
            {
                Console.WriteLine("usb: self-test 2: {0} commands ran after the abort (slot {1}; the next Enable Slot got {2}, the first {3})", CmdReRuns - reRuns, reRunSlot, s3, s0);
                if (reRunSlot != 0 && reRunSlot != s3)
                    Command(0, 0, (TrbDisableSlot << 10) | (reRunSlot << 24));   // the late one's slot
                return 15;
            }
            return 0;
        }
        return 0xFE;
    }

    private static int Ok(int code)
    {
        return code == CcSuccess || code == CcShort ? 1 : 0;
    }

    private static int Cb(int i)
    {
        return FsMem.ReadU8(mem + OffCtrlBuf + i);
    }

    // ---- the devices ----

    // EP0 requests from now on go to device record rec (its slot, port and
    // EP0 ring)
    private static void Use(int rec)
    {
        CtrlSel(dCtrl[rec]);
        curRec = rec;
        slot = dSlot[rec];
        port = dPort[rec];
        ep0R = Ep0Ring(rec);
    }

    // Every root port with a device: the first boot keyboard, every USB disk
    // (up to MaxDisks - each a unit), every hub - and the devices on its ports,
    // tier by tier (Drivers/UsbHub.cs); any other device's slot is disabled
    // again (a port of a device not used stays as it is). (With
    // the first disk only, a second stick on a lower port would take the
    // boot disk's place.)
    private static void Enumerate()
    {
        int p = 1;
        while (p <= maxPorts)
        {
            RootPort(p);
            p = p + 1;
        }
    }

    // root port p of the current controller: a device connected there reset
    // (USB 2; USB 3 links train themselves) and set up (Device) - at start, and
    // when one is plugged in (Drivers/UsbHotPlug.cs). 0 set up, -1 not.
    private static int RootPort(int p)
    {
        nint a = op + PortBase + (p - 1) * 16;
        int ps = R(a);
        if ((ps & PsCcs) == 0)
            return -1;
        if ((ps & PsPed) == 0)
        {
            W(a, (ps & PsKeep) | PsPr);
            WaitReg(a, PsPrc, PsPrc, 500);
            Sys.Sleep(20);                       // reset recovery
        }
        ps = R(a);
        W(a, (ps & PsKeep) | PsPrc | PsCsc);     // the change bits cleared
        if ((R(a) & PsPed) != 0)
            return Device(p, 0, 0, (R(a) >> 10) & 0xF, 0, 0);
        return -1;
    }

    private static void Zero(long off, int bytes)
    {
        int i = 0;
        while (i < bytes)
        {
            M32(off + i, 0);
            i = i + 4;
        }
    }

    // input context entry k (0 control, 1 slot, 2 EP0, ...)
    private static long In(int k)
    {
        return OffInput + k * ctxSize;
    }

    // the device below root port p at route (0: on the root port itself; tier
    // its hubs above it), speed 1 FS, 2 LS, 3 HS, 4 SS, its transaction
    // translator (ttSlot, ttPort; 0 none), in a free device record: addressed,
    // and set up as the keyboard, a disk or a hub. 0, or -1 (none of them, or it
    // failed) - its slot then disabled again, so the next port starts clean and
    // the controller holds no half-set-up device.
    private static int Device(int p, int route, int tier, int speed, int ttSlot, int ttPort)
    {
        int rec = FreeRec();
        if (rec < 0)
            return -1;
        dCtrl[rec] = curCtl;                     // on the controller enumerating now
        int c = Command(0, 0, TrbEnableSlot << 10);
        if (c != CcSuccess)
            return -1;
        if (cmdSlot <= 0 || cmdSlot > slotsOn)
        {
            Console.WriteLine("usb: Enable Slot gave an unusable slot");
            slot = cmdSlot;
            DisableSlot();
            return -1;
        }
        dSlot[rec] = cmdSlot;
        dPort[rec] = p;
        dSpeed[rec] = speed;
        dRoute[rec] = route;
        dTier[rec] = tier;
        dTtSlot[rec] = ttSlot;
        dTtPort[rec] = ttPort;
        dHubPorts[rec] = 0;
        Use(rec);
        if (SetUp(rec, p, speed) == 0)
            return 0;
        FreeRecord(rec);                         // Use(rec) again: a hub's failed port may have chosen another
        return -1;
    }

    // the input context's slot context for record rec: route string, speed,
    // context entries, a hub's bit and port count, root port, transaction
    // translator (TT think time: a hub's, from its descriptor)
    private static void SlotCtx(int rec, int entries, int ttt)
    {
        int hub = dHubPorts[rec] > 0 ? 1 : 0;
        M32(In(1), (dRoute[rec] & 0xFFFFF) | (dSpeed[rec] << 20) | (hub << 26) | (entries << 27));
        M32(In(1) + 4, (dPort[rec] << 16) | (dHubPorts[rec] << 24));
        M32(In(1) + 8, (dTtSlot[rec] & 0xFF) | ((dTtPort[rec] & 0xFF) << 8) | ((ttt & 3) << 16));
    }

    // the current slot disabled: 0, or -1 - it may still be enabled (the
    // command failed or timed out), its DCBAA entry then left as it is (the
    // controller may still use the device context). Slot Not Enabled (11):
    // disabled already - 0.
    private static int DisableSlot()
    {
        if (slot <= 0)
            return 0;
        int c = Command(0, 0, (TrbDisableSlot << 10) | (slot << 24));
        if (c != CcSuccess && c != CcSlotNotEnabled)
        {
            Console.WriteLine("usb: Disable Slot failed");
            slot = 0;
            return -1;
        }
        if (slot <= slotsOn)
        {
            M32(OffDcbaa + slot * 8, 0);
            M32(OffDcbaa + slot * 8 + 4, 0);
        }
        slot = 0;
        return 0;
    }

    // device record rec's slot disabled and the record free again: 0. A
    // Disable Slot that failed: the slot may
    // still run its endpoints on this record's rings and post their events -
    // the record is quarantined (never given again: its rings, contexts and
    // TRB addresses stay its old device's); -1.
    private static int FreeRecord(int rec)
    {
        Use(rec);
        int r = DisableSlot();
        dSlot[rec] = 0;
        if (r == 0)
            return 0;
        dQuar[rec] = 1;
        Quarantined = Quarantined + 1;
        Console.Write("usb: device record ");
        Console.Write(rec);
        Console.WriteLine(" not used again (its slot may still be enabled)");
        return -1;
    }

    // the first free device record (no slot, not quarantined), -1 none
    private static int FreeRec()
    {
        int rec = 0;
        while (rec < Devs)
        {
            if (dSlot[rec] == 0 && dQuar[rec] == 0)
                return rec;
            rec = rec + 1;
        }
        return -1;
    }

    // a transfer ring empty again: no TRB of an earlier device's attempt left
    // with a cycle bit the controller could take as new
    private static void ClearRing(int r)
    {
        Zero(ringOff[r], Ring * 16);
        ringIdx[r] = 0;
        ringPcs[r] = 1;
    }

    // EP0 after a STALL (a request the device refused): halted until Reset
    // Endpoint; its dequeue pointer then moved past the refused transfer
    private static int RecoverEp0()
    {
        if (Command(0, 0, (TrbResetEp << 10) | (1 << 16) | (slot << 24)) != CcSuccess)
            return -1;
        long deq = phys + ringOff[ep0R] + ringIdx[ep0R] * 16;
        if (Command((int)deq | ringPcs[ep0R], (int)(deq >> 32), (TrbSetDequeue << 10) | (1 << 16) | (slot << 24)) != CcSuccess)
            return -1;
        return 0;
    }

    // a device addressed (record rec, the current one: Use), its descriptors
    // read; then the keyboard's or the disk's own set-up. 0, or -1.
    private static int SetUp(int rec, int p, int speed)
    {
        ClearRing(ep0R);
        int outOff = OutOff(rec);
        long outPhys = phys + outOff;
        M32(OffDcbaa + slot * 8, (int)outPhys);
        M32(OffDcbaa + slot * 8 + 4, (int)(outPhys >> 32));
        Zero(outOff, 32 * ctxSize);
        int mps0 = speed == 4 ? 512 : (speed == 3 ? 64 : 8);

        Zero(OffInput, 33 * ctxSize);
        M32(In(0) + 4, 3);                        // add: the slot, EP0
        SlotCtx(rec, 1, 0);                       // one context entry; route, root port, TT
        long ep0 = phys + ringOff[ep0R];
        M32(In(2) + 4, (3 << 1) | (4 << 3) | (mps0 << 16));   // CErr 3, control
        M32(In(2) + 8, (int)ep0 | 1);
        M32(In(2) + 12, (int)(ep0 >> 32));
        M32(In(2) + 16, 8);
        long inPhys = phys + OffInput;
        if (Command((int)inPhys, (int)(inPhys >> 32), (TrbAddressDevice << 10) | (slot << 24)) != CcSuccess)
        {
            Console.WriteLine("usb: Address Device failed");
            return -1;
        }
        // the device descriptor's first 8 bytes: EP0's real packet size
        Zero(OffCtrlBuf, 512);
        if (Ok(Control(0x80, 6, 0x0100, 0, 8)) == 0)
            return -1;
        if (Cb(0) < 8 || Cb(1) != 1)
        {
            Console.WriteLine("usb: bad device descriptor");
            return -1;
        }
        int devClass = Cb(4);                     // 9: a hub
        int real = Cb(7);
        if (speed < 3 && real != mps0 && (real == 8 || real == 16 || real == 32 || real == 64))
        {
            Zero(OffInput, 33 * ctxSize);
            M32(In(0) + 4, 2);                    // add: EP0
            M32(In(2) + 4, (3 << 1) | (4 << 3) | (real << 16));
            M32(In(2) + 8, (int)ep0 | ringPcs[ep0R]);
            M32(In(2) + 12, (int)(ep0 >> 32));
            M32(In(2) + 16, 8);
            if (Command((int)inPhys, (int)(inPhys >> 32), (TrbEvaluateCtx << 10) | (slot << 24)) != CcSuccess)
            {
                Console.WriteLine("usb: Evaluate Context (EP0 packet size) failed");
                return -1;
            }
        }
        // the configuration: its 9-byte head, then the whole of it (the
        // buffer zeroed first: bytes a short transfer did not write read 0)
        Zero(OffCtrlBuf, 512);
        if (Ok(Control(0x80, 6, 0x0200, 0, 9)) == 0)
            return -1;
        int total = Cb(2) | (Cb(3) << 8);
        if (Cb(0) < 9 || Cb(1) != 2 || total < 9)
        {
            Console.WriteLine("usb: bad configuration descriptor");
            return -1;
        }
        if (total > 512)
            total = 512;
        Zero(OffCtrlBuf, 512);
        if (Ok(Control(0x80, 6, 0x0200, 0, total)) == 0)
            return -1;
        if (Cb(1) != 2)
            return -1;
        int configValue = Cb(5);
        int iface = -1;
        int epAddr = 0;
        int epMps = 8;
        int epInterval = 10;
        int at = 0;
        int inKbd = 0;
        int inDisk = 0;
        int dIface = -1;
        int dIn = 0;
        int dOut = 0;
        int dInMps = 0;
        int dOutMps = 0;
        int isHub = devClass == 9 ? 1 : 0;
        int hubEp = 0;                           // the hub's status-change endpoint (interrupt IN)
        int hubMps = 1;
        int hubIval = 12;
        // each descriptor whole inside the total and as long as its type
        // needs (interface 9, endpoint 7) - a short or overlong one ends the walk
        while (at + 2 <= total)
        {
            int len = Cb(at);
            int type = Cb(at + 1);
            if (len < 2 || at + len > total)
                break;
            if ((type == 4 && len < 9) || (type == 5 && len < 7))
                break;
            if (type == 4 && Cb(at + 5) == 9)
                isHub = 1;                       // the hub class (USB 2.0 11.23.1)
            if (type == 4)
                inKbd = (Cb(at + 5) == 3 && Cb(at + 6) == 1 && Cb(at + 7) == 1 && iface < 0) ? 1 : 0;
            // mass storage (8), SCSI transparent (6), Bulk-Only (0x50); its
            // first setting (0) - a disk that also speaks UAS lists that as
            // another setting
            if (type == 4)
                inDisk = (Cb(at + 5) == 8 && Cb(at + 6) == 6 && Cb(at + 7) == 0x50 && Cb(at + 3) == 0 && dIface < 0) ? 1 : 0;
            if (type == 4 && inDisk != 0)
                dIface = Cb(at + 2);
            if (type == 5 && inDisk != 0 && (Cb(at + 3) & 3) == 2)
            {
                int mps = (Cb(at + 4) | (Cb(at + 5) << 8)) & 0x7FF;
                if ((Cb(at + 2) & 0x80) != 0 && dIn == 0)
                {
                    dIn = Cb(at + 2);
                    dInMps = mps;
                }
                else if ((Cb(at + 2) & 0x80) == 0 && dOut == 0)
                {
                    dOut = Cb(at + 2);
                    dOutMps = mps;
                }
            }
            if (type == 5 && isHub != 0 && hubEp == 0 && (Cb(at + 2) & 0x80) != 0 && (Cb(at + 3) & 3) == 3)
            {
                hubEp = Cb(at + 2);
                hubMps = (Cb(at + 4) | (Cb(at + 5) << 8)) & 0x7FF;
                hubIval = Cb(at + 6);
            }
            if (type == 4 && inKbd != 0)
                iface = Cb(at + 2);
            if (type == 5 && inKbd != 0 && epAddr == 0 && (Cb(at + 2) & 0x80) != 0 && (Cb(at + 3) & 3) == 3)
            {
                epAddr = Cb(at + 2);
                epMps = (Cb(at + 4) | (Cb(at + 5) << 8)) & 0x7FF;
                epInterval = Cb(at + 6);
            }
            at = at + len;
        }
        if (isHub != 0)
            return HubSetUp(rec, configValue, hubEp, hubMps, hubIval);
        if (iface >= 0 && epAddr != 0 && kbdRec < 0)
            return KeyboardSetUp(rec, p, speed, configValue, iface, epAddr, epMps, epInterval);
        if (dIface >= 0 && dIn != 0 && dOut != 0 && disks < MaxDisks)
            return DiskSetUp(rec, p, speed, configValue, dIface, dIn, dInMps, dOut, dOutMps);
        return -1;
    }

    // the keyboard (record rec): its interrupt IN endpoint configured, its
    // reports queued. 0, or -1.
    private static int KeyboardSetUp(int rec, int p, int speed, int configValue, int iface, int epAddr, int epMps, int epInterval)
    {
        long inPhys = phys + OffInput;
        if ((epAddr & 0xF) == 0 || epMps < 8 || epMps > 64)
        {
            Console.WriteLine("usb: the keyboard endpoint is not a boot keyboard's");
            return -1;
        }
        kbdIface = iface;
        kbdConfig = configValue;
        if (Ok(Control(0x00, 9, configValue, 0, 0)) == 0)
            return -1;
        // SET_PROTOCOL (boot): the 8-byte report layout this driver reads -
        // a keyboard that refuses it is not used
        if (Ok(Control(0x21, 0x0B, 0, iface, 0)) == 0)
        {
            Console.WriteLine("usb: SET_PROTOCOL (boot) refused");
            return -1;
        }
        // SET_IDLE (reports on change only) is optional (HID 7.2.4): a STALL
        // is fine once EP0 runs again; anything else is a failure
        int idle = Control(0x21, 0x0A, 0, iface, 0);
        if (idle == CcStall)
        {
            if (RecoverEp0() != 0)
            {
                Console.WriteLine("usb: EP0 did not recover after SET_IDLE");
                return -1;
            }
        }
        else if (Ok(idle) == 0)
        {
            Console.WriteLine("usb: SET_IDLE failed");
            return -1;
        }

        kbdDci = (epAddr & 0xF) * 2 + 1;
        // the xHCI interval: 2^n x 125 us - full / low speed give frames (ms)
        int ival;
        if (speed >= 3)
            ival = epInterval > 0 ? epInterval - 1 : 0;
        else
        {
            int frames = epInterval > 0 ? epInterval * 8 : 8;
            ival = 0;
            while ((1 << (ival + 1)) <= frames && ival < 10)
                ival = ival + 1;
            if (ival < 3)
                ival = 3;
        }
        Zero(OffInput, 33 * ctxSize);
        M32(In(0) + 4, 1 | (1 << kbdDci));
        SlotCtx(rec, kbdDci, 0);
        long ring = phys + OffIntr;
        long epc = In(kbdDci + 1);
        M32(epc, ival << 16);
        M32(epc + 4, (3 << 1) | (7 << 3) | (epMps << 16));      // CErr 3, interrupt IN
        M32(epc + 8, (int)ring | 1);
        M32(epc + 12, (int)(ring >> 32));
        M32(epc + 16, 8 | (epMps << 16));
        ClearRing(RingKbd);
        if (Command((int)inPhys, (int)(inPhys >> 32), (TrbConfigureEp << 10) | (slot << 24)) != CcSuccess)
        {
            Console.WriteLine("usb: Configure Endpoint failed");
            return -1;
        }
        kbdRec = rec;
        kbdSlot = slot;
        Ready = 1;
        if (subscriber > 0)
            Sys.Send(subscriber, UsbMsg.Ready | p);   // plugged in again: the class driver's LEDs (hot plug)
        int r = 0;
        while (r < Reports)
        {
            QueueReport(mem + OffReports + r * 64);
            r = r + 1;
        }
        Console.Write("usb: keyboard on port ");
        Console.Write(p);
        Console.Write(" (slot ");
        Console.Write(slot);
        Console.Write(", ");
        Console.Write(speed == 2 ? "low" : (speed == 1 ? "full" : (speed == 3 ? "high" : "super")));
        Console.Write(" speed), ");
        if (msi != 0)
            dev!.WriteMessage();
        else
            Console.WriteLine("polled");
        return 0;
    }

    /// <summary>The keyboard's LEDs (bit 0 Num, 1 Caps, 2 Scroll): an
    /// output report (SET_REPORT). Not from inside a report's handling.</summary>
    public static void SetLeds(int leds)
    {
        if (Ready == 0)
            return;
        Use(kbdRec);
        FsMem.WriteU8(mem + OffCtrlBuf, leds);
        Control(0x21, 0x09, 0x0200, kbdIface, 1);
    }
}
