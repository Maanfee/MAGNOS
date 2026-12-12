namespace M12.Kernel;

/// <summary>
/// PCI devices for user-space drivers (SYS_DEV; docs/EN/Devices.md). The PCI
/// logic is the user-space PCI manager's - it enumerates the bus (config
/// reads), picks drivers and asks for grants. The kernel is the authority
/// over the hardware and holds only what that needs:
///   * the device table: a function is listed (DEV_ADD) after the kernel
///     probed it and sized its BARs itself - with memory / I/O decoding off
///     meanwhile, 64-bit BARs as one, every register restored - so no size
///     reported by user space is ever trusted;
///   * ownership: one owner process per device (DEV_ASSIGN by the manager,
///     a hand-over by the owner, or an administrator claiming a free one);
///   * register access: only the owner maps a memory BAR, exactly its range,
///     uncached (PCD | PWT), as a PROT_DEVICE row (never RAM, not inherited);
///     the command register only through DEV_COMMAND (its I/O, memory and bus
///     master bits); the manager cannot rewrite the
///     command / BAR / ROM registers of an assigned device;
///   * interrupts: messages (MSI-X / MSI: DEV_MSI_BIND, X64/SMP/MSI.cs) - a vector
///     of its own each; the kernel alone programs them: the capability
///     registers are refused to the manager while the device is owned, the
///     MSI-X table is not in the owner's mapping of its BAR. Messages only: no
///     device's line (INTx) is ever used (2026-12-02) - its INTx Disable bit is
///     set at its listing and whenever the kernel writes its command register
///     (every line is masked at the I/O APIC anyway), and DEV_IRQ_BIND /
///     DEV_IRQ_ACK are retired (ENOSYS). A device without a message is polled;
///   * DMA memory: physically contiguous, zeroed, pinned frames the kernel
///     owns (PROT_DEVICE rows: the process's teardown only unmaps them),
///     below a limit the caller gives (the device's addressing reach), with
///     the bus address returned. When an owner goes (exit, exec, release),
///     its devices are quiesced - bus mastering off - BEFORE its DMA frames
///     return to the allocator, so no device ever writes into reused memory.
/// No IOMMU: a device's DMA is not confined; ownership + quiesce are the
/// guarantee (docs/EN/Devices.md).
/// Locking: KLock.Dev for the tables; Irq / Pci are taken inside (slot order).
/// </summary>
public static class PCI
{
    public const int MaxDevices = 32;
    public const int MaxDma = 64;
    public const int Bars = 6;
    public const int KindNone = 0, KindMem32 = 1, KindMem64 = 2, KindIo = 3, KindUpper = 4;

    private const int CmdIo = 1, CmdMem = 2, CmdMaster = 4, CmdIntxOff = 0x400;
    private const int CmdOwnerBits = CmdIo | CmdMem | CmdMaster;
    private const long MaxBarMap = 64L * 1024 * 1024;     // a mapping's ceiling
    private const int MaxDmaBytes = 4 * 1024 * 1024;

    private static int count;
    private static int managerPid = -1;
    private static int[] bdf;
    private static int[] ids;                // vendor | device << 16
    private static int[] owner;              // -1 = free
    private static int[] msiCap;             // the MSI capability's offset, 0 none
    private static int[] msixCap;            // the MSI-X capability's, 0 none
    private static int[] msixCount;          // its table's entries
    private static int[] msixOk;             // 1 = its table and pending bits are where the kernel can program them
    private static int[] msgOn;              // 1 = its messages were not confirmed off (MsiOff)
    private static int msiOffFailLeft;       // `test msi` (DEV_INFO 34): the next n "messages off" are not confirmed
    private static int entryFailLeft;        // ... and the next n entry masks
    private static int[] stuck;              // 1 = its last stop was not confirmed (QuiesceLocked): it may still master the bus
    private static int quiesceFailLeft;      // `test pci` (DEV_INFO 20): the next n stops count as not confirmed
    private static long[] barBase;           // [dev * Bars + i]
    private static long[] barSize;
    private static int[] barKind;
    private static int[] barMapped;          // the owner's address of a mapped BAR, 0 = none
    private static int[] dmaOwner;           // -1 = free slot
    private static int[] dmaAddr;
    private static long[] dmaPhys;
    private static int[] dmaFrames;
    private static long[] dmaUntil;            // a quarantined slot's release time (Clock.NowMs)

    private static void Ensure()
    {
        if (bdf != null)
            return;
        bdf = new int[MaxDevices];
        ids = new int[MaxDevices];
        owner = new int[MaxDevices];
        stuck = new int[MaxDevices];
        msiCap = new int[MaxDevices];
        msixCap = new int[MaxDevices];
        msixCount = new int[MaxDevices];
        msixOk = new int[MaxDevices];
        msgOn = new int[MaxDevices];
        barBase = new long[MaxDevices * Bars];
        barSize = new long[MaxDevices * Bars];
        barKind = new int[MaxDevices * Bars];
        barMapped = new int[MaxDevices * Bars];
        dmaOwner = new int[MaxDma];
        dmaAddr = new int[MaxDma];
        dmaPhys = new long[MaxDma];
        dmaFrames = new int[MaxDma];
        dmaUntil = new long[MaxDma];
        int i = 0;
        while (i < MaxDma)
        {
            dmaOwner[i] = DmaUnused;
            i = i + 1;
        }
    }

    private static int Self()
    {
        return Process.MemOf(Process.GetCurrentId());     // a thread acts for its process
    }

    private static int Live(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        int st = Process.GetState(pid);
        if (st == Process.STATE_EMPTY || st == Process.STATE_DEAD)
            return 0;
        return 1;
    }

    private static int IsManager(int self)
    {
        if (managerPid >= 0 && managerPid == self && Live(self) != 0)
            return 1;
        return 0;
    }

    private static int ValidDev(int d)
    {
        if (d < 0 || d >= count)
            return 0;
        return 1;
    }

    // ---- SYS_DEV ----

    /// <summary>SYS_DEV(op, block): block = int[8] (in; DMA_ALLOC writes [6]/[7]).</summary>
    public static int Op(int op, int block)
    {
        if (block == 0 || UserAccess.IsValidUserBufferForWrite(block, 32) == 0)
            return Capability.Fail(Capability.EFAULT);
        Ensure();
        int a = (int)UserCopy.ReadU32FromUserOrFault(block);
        int b = (int)UserCopy.ReadU32FromUserOrFault(block + 4);
        int c = (int)UserCopy.ReadU32FromUserOrFault(block + 8);
        int d = (int)UserCopy.ReadU32FromUserOrFault(block + 12);
        int self = Self();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (op == M12.Abi.SyscallABI.DEV_INFO)
            return Info(a, b, c, self);
        if (op == M12.Abi.SyscallABI.DEV_MANAGER)
            return BecomeManager(self);
        if (op == M12.Abi.SyscallABI.DEV_CFG_READ)
            return CfgRead(self, a, b, c);
        if (op == M12.Abi.SyscallABI.DEV_CFG_WRITE)
            return CfgWrite(self, a, b, c, d);
        if (op == M12.Abi.SyscallABI.DEV_ADD)
            return Add(self, a);
        if (op == M12.Abi.SyscallABI.DEV_ASSIGN)
            return Assign(self, a, Process.FindByPid(b));   // b: a Pid (unknown: -1, not live)
        if (op == M12.Abi.SyscallABI.DEV_MAP_BAR)
            return MapBar(self, a, b);
        if (op == M12.Abi.SyscallABI.DEV_COMMAND)
            return Command(self, a, b);
        // a device's line (INTx): retired 2026-12-02 - messages only (MSI / MSI-X)
        if (op == M12.Abi.SyscallABI.DEV_IRQ_BIND || op == M12.Abi.SyscallABI.DEV_IRQ_ACK)
            return Capability.Fail(Capability.ENOSYS);
        if (op == M12.Abi.SyscallABI.DEV_MSI_BIND)
            return MsiBind(self, a, b);
        if (op == M12.Abi.SyscallABI.DEV_DMA_ALLOC)
        {
            long phys = 0;
            int r = DmaAlloc(self, a, b, c);
            if (r > 0)
                phys = PhysOfDma(self, r);
            UserCopy.WriteU32ToUser(block + 24, (int)phys);
            UserCopy.WriteU32ToUser(block + 28, (int)(phys >> 32));
            return r;
        }
        if (op == M12.Abi.SyscallABI.DEV_DMA_FREE)
            return DmaFree(self, a);
        if (op == M12.Abi.SyscallABI.DEV_RELEASE)
            return Release(self, a);
        if (op == M12.Abi.SyscallABI.DEV_NETSTACK)
        {
            // the manager names the network stack (it owns no device - the
            // driver does; docs/EN/Network.md)
            if (IsManager(self) == 0)
                return Capability.Fail(Capability.EPERM);
            int p = Process.FindByPid(a);
            if (Live(p) == 0)
                return Capability.Fail(Capability.ESRCH);
            netStack = p;
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    private static int netStack = -1;           // the network stack's slot (DEV_NETSTACK), -1 none
    private static int netSaved = -2;           // DEV_INFO 17's saved netStack (-2: nothing saved)

    // `test pci` (CAP_SYS_ADMIN): DEV_INFO 17 {pid > 0} names pid the network
    // stack (the real one saved), returns its slot; {0} restores the saved
    // one. DEV_INFO 18 {pid}: its slot. Checks that an exited stack's slot,
    // reused, does not inherit SYS_NETIO.
    private static int NetStackTest(int self, int pid)
    {
        if (Capability.Has(self, Capability.CAP_SYS_ADMIN) == 0)
            return Capability.Fail(Capability.EPERM);
        int f = KLock.Acquire(KLock.Dev);
        int r = 0;
        if (pid > 0)
        {
            int p = Process.FindByPid(pid);
            if (Live(p) == 0)
                r = Capability.Fail(Capability.ESRCH);
            else
            {
                if (netSaved == -2)
                    netSaved = netStack;
                netStack = p;
                r = p;
            }
        }
        else if (netSaved != -2)
        {
            netStack = netSaved >= 0 && Live(netSaved) != 0 ? netSaved : -1;
            netSaved = -2;
        }
        KLock.Release(KLock.Dev, f);
        return r;
    }

    /// <summary>1 iff the calling process is the network stack the manager
    /// named - SYS_NETIO's caller (its threads act for it).</summary>
    public static int IsNetStack(int slot)
    {
        int p = Process.MemOf(slot);
        if (netStack >= 0 && p == netStack && Live(p) != 0)
            return 1;
        return 0;
    }

    private static int BecomeManager(int self)
    {
        if (Capability.Has(self, Capability.CAP_SYS_RAWIO) == 0)
            return Capability.Fail(Capability.EPERM);
        int f = KLock.Acquire(KLock.Dev);
        int r = 0;
        if (managerPid >= 0 && managerPid != self && Live(managerPid) != 0)
            r = Capability.Fail(Capability.EBUSY);
        else
            managerPid = self;
        KLock.Release(KLock.Dev, f);
        return r;
    }

    private static int ConfigArgs(int bdfArg, int off, int width)
    {
        if (bdfArg < 0 || bdfArg > 0xFFFF || off < 0 || off >= PciConfig.Bytes())
            return 0;
        if (width != 1 && width != 2 && width != 4)
            return 0;
        if ((off & (width - 1)) != 0)
            return 0;
        return 1;
    }

    // The disk controllers' drivers (DRV/AHCI.ELF, boot module SVC_AHCI;
    // DRV/NVME.ELF, SVC_NVME): they start before the PCI manager - which is a
    // file on the disk they serve - so each finds its controller itself: config
    // reads, the listing of a function of ITS class (IsDiskFunction) and taking
    // it while it is free. Nothing else. 1 = the AHCI driver, 2 = the NVMe one,
    // 3 = the USB host controller's (DRV/XHCI.ELF, SVC_USB: a boot module since
    // 2026-12-06 - the USB disk can hold the volume; before, Init started it with
    // CAP_SYS_RAWIO and it took the xHCI function the PCI manager had listed).
    private static int IsDiskDriver(int self)
    {
        if (self < 0 || Live(self) == 0)
            return 0;
        if (self == Process.SvcPid(M12.Abi.SyscallABI.SVC_AHCI))
            return 1;
        if (self == Process.SvcPid(M12.Abi.SyscallABI.SVC_NVME))
            return 2;
        if (self == Process.SvcPid(M12.Abi.SyscallABI.SVC_USB))
            return 3;
        return 0;
    }

    // the function is the class self's disk driver drives: the AHCI one class 01
    // (mass storage) subclass 06 (SATA), any interface (01: AHCI 1.0); the NVMe
    // one subclass 08 (non-volatile memory), interface 02 (NVM Express)
    private static int IsDiskFunction(int self, int bdfArg)
    {
        int cls = (PciConfig.Read32(bdfArg, 0x08) >> 8) & 0xFFFFFF;
        int k = IsDiskDriver(self);
        if (k == 1 && (cls >> 8) == 0x0106)
            return 1;
        if (k == 2 && cls == 0x010802)
            return 1;
        if (k == 3 && cls == 0x0C0330)
            return 1;
        return 0;
    }

    private static int CfgRead(int self, int bdfArg, int off, int width)
    {
        if (IsManager(self) == 0 && IsDiskDriver(self) == 0)
            return Capability.Fail(Capability.EPERM);
        if (ConfigArgs(bdfArg, off, width) == 0)
            return Capability.Fail(Capability.EINVAL);
        return PciConfig.Read(bdfArg, off, width);
    }

    // 1 iff [off, off + width) touches the MSI / MSI-X capability of device d: a
    // message names a vector, so from its listing on these are the kernel's
    // alone, owned or not
    private static int MsiRegister(int d, int off, int width)
    {
        int end = off + width;
        if (msiCap[d] != 0 && off < msiCap[d] + 24 && end > msiCap[d])
            return 1;
        if (msixCap[d] != 0 && off < msixCap[d] + 12 && end > msixCap[d])
            return 1;
        return 0;
    }

    // 1 iff [off, off + width) touches the command, BAR or ROM registers
    private static int Protected(int off, int width)
    {
        int end = off + width;
        if (off < 0x06 && end > 0x04)
            return 1;
        if (off < 0x28 && end > 0x10)
            return 1;
        if (off < 0x34 && end > 0x30)
            return 1;
        return 0;
    }

    private static int CfgWrite(int self, int bdfArg, int off, int width, int value)
    {
        if (IsManager(self) == 0)
            return Capability.Fail(Capability.EPERM);
        if (ConfigArgs(bdfArg, off, width) == 0)
            return Capability.Fail(Capability.EINVAL);
        int f = KLock.Acquire(KLock.Dev);
        int d = Find(bdfArg);
        if (d >= 0 && (MsiRegister(d, off, width) != 0 || (owner[d] >= 0 && Protected(off, width) != 0)))
        {
            KLock.Release(KLock.Dev, f);
            return Capability.Fail(Capability.EBUSY);
        }
        PciConfig.Write(bdfArg, off, width, value);
        KLock.Release(KLock.Dev, f);
        return 0;
    }

    private static int Find(int bdfArg)
    {
        int i = 0;
        while (i < count)
        {
            if (bdf[i] == bdfArg)
                return i;
            i = i + 1;
        }
        return -1;
    }

    // ---- listing a function: probe + BAR sizing ----

    private static int Add(int self, int bdfArg)
    {
        if (bdfArg < 0 || bdfArg > 0xFFFF)
            return Capability.Fail(Capability.EINVAL);
        if (IsManager(self) == 0 && IsDiskFunction(self, bdfArg) == 0)
            return Capability.Fail(Capability.EPERM);
        int f = KLock.Acquire(KLock.Dev);
        int d = Find(bdfArg);
        if (d >= 0)
        {
            KLock.Release(KLock.Dev, f);
            return d;
        }
        int id = PciConfig.Read32(bdfArg, 0);
        if ((id & 0xFFFF) == 0xFFFF || count >= MaxDevices)
        {
            KLock.Release(KLock.Dev, f);
            if (count >= MaxDevices)
                return Capability.Fail(M12.Abi.SyscallABI.ENOSPC);
            return Capability.Fail(Capability.ENODEV);
        }
        d = count;
        bdf[d] = bdfArg;
        ids[d] = id;
        owner[d] = -1;
        // header type 0 has six BARs; a bridge (1) two; anything else none
        int htype = (PciConfig.Read32(bdfArg, 0x0C) >> 16) & 0x7F;
        int nbars = 0;
        if (htype == 0)
            nbars = 6;
        else if (htype == 1)
            nbars = 2;
        SizeBars(d, nbars);
        // its line (INTx) off from the start: never used (2026-12-02)
        PciConfig.Write(bdfArg, 0x04, 2, PciConfig.Read(bdfArg, 0x04, 2) | CmdIntxOff);
        FindMsi(d, htype);
        count = count + 1;
        KLock.Release(KLock.Dev, f);
        return d;
    }

    // The standard sizing: write all ones, read the mask back, restore -
    // with I/O and memory decoding off meanwhile (a half-written BAR must
    // not decode), a 64-bit BAR's two halves as one.
    private static void SizeBars(int d, int nbars)
    {
        int b = bdf[d];
        int cmd = PciConfig.Read(b, 0x04, 2);
        PciConfig.Write(b, 0x04, 2, cmd & ~(CmdIo | CmdMem));
        int i = 0;
        while (i < Bars)
        {
            barKind[d * Bars + i] = KindNone;
            barBase[d * Bars + i] = 0;
            barSize[d * Bars + i] = 0;
            barMapped[d * Bars + i] = 0;
            i = i + 1;
        }
        i = 0;
        while (i < nbars)
        {
            int off = 0x10 + i * 4;
            int orig = PciConfig.Read32(b, off);
            PciConfig.Write32(b, off, -1);
            int mask = PciConfig.Read32(b, off);
            PciConfig.Write32(b, off, orig);
            int slot = d * Bars + i;
            if ((orig & 1) != 0)
            {
                long m = (long)(uint)(mask & ~3) | unchecked((long)0xFFFFFFFF00000000L);
                if ((mask & ~3) != 0)
                {
                    barKind[slot] = KindIo;
                    barBase[slot] = (uint)(orig & ~3);
                    barSize[slot] = (-m) & 0xFFFFL;
                }
                i = i + 1;
            }
            else if (((orig >> 1) & 3) == 2 && i + 1 < nbars)
            {
                int origHi = PciConfig.Read32(b, off + 4);
                PciConfig.Write32(b, off + 4, -1);
                int maskHi = PciConfig.Read32(b, off + 4);
                PciConfig.Write32(b, off + 4, origHi);
                long m = ((long)maskHi << 32) | (uint)(mask & ~15);
                if (m != 0)
                {
                    barKind[slot] = KindMem64;
                    barBase[slot] = ((long)origHi << 32) | (uint)(orig & ~15);
                    barSize[slot] = -m;
                }
                barKind[slot + 1] = KindUpper;
                i = i + 2;
            }
            else
            {
                long m = (long)(uint)(mask & ~15) | unchecked((long)0xFFFFFFFF00000000L);
                if ((mask & ~15) != 0)
                {
                    barKind[slot] = KindMem32;
                    barBase[slot] = (uint)(orig & ~15);
                    barSize[slot] = (-m) & 0xFFFFFFFFL;
                }
                i = i + 1;
            }
        }
        PciConfig.Write(b, 0x04, 2, cmd);
    }

    // ---- ownership ----

    private static int Assign(int self, int d, int pid)
    {
        if (ValidDev(d) == 0)
            return Capability.Fail(Capability.EINVAL);
        if (Live(pid) == 0)
            return Capability.Fail(Capability.ESRCH);
        int to = Process.MemOf(pid);
        int f = KLock.Acquire(KLock.Dev);
        int r = 0;
        int cur = owner[d];
        if (cur >= 0 && Live(cur) == 0)
            cur = -1;
        if (IsManager(self) != 0 || cur == self)
        {
            if (cur >= 0 && cur != self && cur != to)
                r = Capability.Fail(Capability.EBUSY);    // the manager takes nothing from a live owner
        }
        else if (Capability.Has(self, Capability.CAP_SYS_ADMIN) != 0 && to == self)
        {
            if (cur >= 0)
                r = Capability.Fail(Capability.EBUSY);
        }
        else if (to == self && IsDiskFunction(self, bdf[d]) != 0)
        {
            // a disk driver (IsDiskDriver) takes its controller - a function of
            // its own class and only while it is free
            if (cur >= 0)
                r = Capability.Fail(Capability.EBUSY);
        }
        else
            r = Capability.Fail(Capability.EPERM);
        if (r == 0 && cur != to)
        {
            // the device moves only once it is confirmed stopped: from a
            // live owner (quiesced now), or a free one whose last stop
            // failed (tried again). Else EIO - it stays where it is.
            if ((cur >= 0 || stuck[d] != 0) && QuiesceLocked(d) == 0)
                r = Capability.Fail(Capability.EIO);
            else
                owner[d] = to;
        }
        KLock.Release(KLock.Dev, f);
        return r;
    }

    private static int Owns(int self, int d)
    {
        if (ValidDev(d) == 0 || owner[d] != self)
            return 0;
        return 1;
    }

    private static int MapBar(int self, int d, int i)
    {
        if (i < 0 || i >= Bars)
            return Capability.Fail(Capability.EINVAL);
        int f = KLock.Acquire(KLock.Dev);
        if (Owns(self, d) == 0)
        {
            KLock.Release(KLock.Dev, f);
            return Capability.Fail(Capability.EPERM);
        }
        int slot = d * Bars + i;
        int k = barKind[slot];
        long size = barSize[slot];
        long b = barBase[slot];
        int r;
        if (k != KindMem32 && k != KindMem64)
            r = Capability.Fail(Capability.EINVAL);
        else if (barMapped[slot] != 0)
            r = barMapped[slot];
        else if (size <= 0 || size > MaxBarMap || b <= 0 || (b & 4095) != 0 || b + size < b)
            r = Capability.Fail(Capability.EINVAL);
        else
        {
            r = VMA.MapDeviceRange(b, (int)size, Paging.CacheDisable | Paging.WriteThrough);
            if (r > 0)
            {
                barMapped[slot] = r;
                // not the MSI-X table (nor its pending bits): the kernel's
                if (msixCap[d] != 0)
                {
                    PunchMsix(d, i, r, 4, msixCount[d] * 16);
                    PunchMsix(d, i, r, 8, (msixCount[d] + 63) / 64 * 8);
                }
            }
        }
        KLock.Release(KLock.Dev, f);
        return r;
    }

    private static void PunchMsix(int d, int bar, int addr, int reg, int bytes)
    {
        int w = PciConfig.Read32(bdf[d], msixCap[d] + reg);
        if ((w & 7) == bar)
            VMA.PunchDeviceRange(addr, w & ~7, bytes);
    }

    private static int Command(int self, int d, int bits)
    {
        int f = KLock.Acquire(KLock.Dev);
        if (Owns(self, d) == 0)
        {
            KLock.Release(KLock.Dev, f);
            return Capability.Fail(Capability.EPERM);
        }
        // no bus mastering for a device that may send messages that are not ours
        // (a firmware's, or an earlier owner's that were never confirmed off)
        if ((bits & CmdMaster) != 0 && MessagesOn(d) != 0 && MsiOff(d, 0) == 0)
        {
            KLock.Release(KLock.Dev, f);
            return Capability.Fail(Capability.EIO);
        }
        int cmd = PciConfig.Read(bdf[d], 0x04, 2);
        // never its line (INTx): messages only - INTx Disable always set
        cmd = (cmd & ~CmdOwnerBits) | (bits & CmdOwnerBits) | CmdIntxOff;
        if ((bits & (CmdMem | CmdMaster)) != 0)
            OpenUpstream(bdf[d]);
        PciConfig.Write(bdf[d], 0x04, 2, cmd);
        cmd = PciConfig.Read(bdf[d], 0x04, 2);      // what the device took (the caller checks its bits)
        KLock.Release(KLock.Dev, f);
        return cmd;
    }

    // The bridges above a function pass memory cycles down and its DMA and
    // messages up (a firmware enables them only for what it boots from): every
    // listed bridge whose bus range holds the function's bus. Under KLock.Dev.
    private static void OpenUpstream(int bdfArg)
    {
        int bus = (bdfArg >> 8) & 0xFF;
        int i = 0;
        while (bus != 0 && i < count)
        {
            int b = bdf[i];
            if (((PciConfig.Read32(b, 0x0C) >> 16) & 0x7F) == 1)
            {
                int w = PciConfig.Read32(b, 0x18);          // primary, secondary, subordinate bus
                if (bus >= ((w >> 8) & 0xFF) && bus <= ((w >> 16) & 0xFF))
                {
                    int cmd = PciConfig.Read(b, 0x04, 2);
                    if ((cmd & (CmdMem | CmdMaster)) != (CmdMem | CmdMaster))
                        PciConfig.Write(b, 0x04, 2, cmd | CmdMem | CmdMaster);
                }
            }
            i = i + 1;
        }
    }

    // ---- message-signaled interrupts (MSI / MSI-X; the vectors: X64/SMP/MSI.cs) ----

    private const int MsiKindNone = 0, MsiKindMsi = 1, MsiKindMsix = 2;
    private const int MsixEnable = 0x8000, MsixMaskAll = 0x4000;

    // At the listing: the capability list (status bit 4, from 0x34) for MSI
    // (id 5) and MSI-X (id 0x11) - and both are switched off: whatever the
    // firmware left on would name vectors that are not ours.
    private static void FindMsi(int d, int htype)
    {
        int b = bdf[d];
        msiCap[d] = 0;
        msixCap[d] = 0;
        msixCount[d] = 0;
        msixOk[d] = 0;
        msgOn[d] = 0;
        if (htype != 0 && htype != 1)
            return;
        if ((PciConfig.Read(b, 0x06, 2) & 0x10) == 0)
            return;
        int p = PciConfig.Read(b, 0x34, 1) & 0xFC;
        int guard = 0;
        while (p >= 0x40 && guard < 48)
        {
            int id = PciConfig.Read(b, p, 1);
            if (id == 0x05 && msiCap[d] == 0)
                msiCap[d] = p;
            else if (id == 0x11 && msixCap[d] == 0)
                msixCap[d] = p;
            p = PciConfig.Read(b, p + 1, 1) & 0xFC;
            guard = guard + 1;
        }
        if (msixCap[d] != 0)
        {
            msixCount[d] = (PciConfig.Read(b, msixCap[d] + 2, 2) & 0x7FF) + 1;
            // the table and its pending bits must lie inside a memory BAR the
            // kernel reaches: else MSI-X is not used (and still switched off:
            // the capability is there, whether or not we can use it)
            if (MsixArea(d, 4, msixCount[d] * 16) != 0 && MsixArea(d, 8, (msixCount[d] + 63) / 64 * 8) != 0)
                msixOk[d] = 1;
        }
        MsiOff(d, 0);                               // not confirmed: msgOn - no bus mastering until it is (Command)
    }

    // The bus address of device d's MSI-X table (reg 4) or pending bits (reg
    // 8), `bytes` long; 0 when it is not wholly inside one of its memory BARs
    // or out of the identity map.
    private static long MsixArea(int d, int reg, int bytes)
    {
        int w = PciConfig.Read32(bdf[d], msixCap[d] + reg);
        int bir = w & 7;
        long off = (uint)(w & ~7);
        if (bir >= Bars)
            return 0;
        int slot = d * Bars + bir;
        if (barKind[slot] != KindMem32 && barKind[slot] != KindMem64)
            return 0;
        if (off + bytes > barSize[slot] || barBase[slot] <= 0 || barBase[slot] + off + bytes > Memory.MaxPhysMemSize)
            return 0;
        return barBase[slot] + off;
    }

    private static int MsiKind(int d)
    {
        if (msixOk[d] != 0)
            return MsiKindMsix;
        if (msiCap[d] != 0)
            return MsiKindMsi;
        return MsiKindNone;
    }

    private static int MsiMessages(int d)
    {
        int k = MsiKind(d);
        if (k == MsiKindMsix)
            return msixCount[d];
        if (k == MsiKindMsi)
            return 1;
        return 0;
    }

    // ---- messages off ----

    // the MSI-X capability off in the device and read back off (a device that
    // is gone reads all ones: not off). 1, or 0 not confirmed.
    private static int MsixCapOff(int d)
    {
        if (msixCap[d] == 0)
            return 1;
        int c = PciConfig.Read(bdf[d], msixCap[d] + 2, 2);
        PciConfig.Write(bdf[d], msixCap[d] + 2, 2, (c | MsixMaskAll) & ~MsixEnable);
        c = PciConfig.Read(bdf[d], msixCap[d] + 2, 2);
        return c == 0xFFFF || (c & MsixEnable) != 0 ? 0 : 1;
    }

    private static int MsiCapOff(int d)
    {
        if (msiCap[d] == 0)
            return 1;
        int c = PciConfig.Read(bdf[d], msiCap[d] + 2, 2);
        PciConfig.Write(bdf[d], msiCap[d] + 2, 2, c & ~1);
        c = PciConfig.Read(bdf[d], msiCap[d] + 2, 2);
        return c == 0xFFFF || (c & 1) != 0 ? 0 : 1;
    }

    // Device d sends no message any more; its vectors are retired (MSI.cs). Under
    // KLock.Dev (or at its listing). 1 iff the device CONFIRMED its messages off:
    // every enable bit read back off. (The read's answer cannot overtake the
    // device's own writes, so what it sent before has left the bus.) 0: they may
    // still come (msgOn) - then it gets no bus mastering (Command) until they are.
    // quiet 1: it cannot send for another reason (bus mastering confirmed off - a
    // message is a write; its one entry confirmed masked). That is enough for the
    // vectors - they are retired, not lost - and for nothing else.
    private static int MsiOff(int d, int quiet)
    {
        int x = MsixCapOff(d);                      // both, always
        int m = MsiCapOff(d);
        int off = x != 0 && m != 0 ? 1 : 0;
        if (msiOffFailLeft > 0)
        {
            msiOffFailLeft = msiOffFailLeft - 1;    // `test msi`: the device does not confirm
            off = 0;
        }
        msgOn[d] = off == 0 ? 1 : 0;
        MSI.FreeDevice(d, off != 0 || quiet != 0 ? 1 : 0);
        return off;
    }

    // 1 iff device d may send messages none of which is bound: its last "off"
    // was not confirmed, or an enable bit is on (a firmware's). Under KLock.Dev.
    private static int MessagesOn(int d)
    {
        if (MSI.CountOf(d) != 0)
            return 0;
        if (msgOn[d] != 0)
            return 1;
        if (msixCap[d] != 0 && (PciConfig.Read(bdf[d], msixCap[d] + 2, 2) & MsixEnable) != 0)
            return 1;
        if (msiCap[d] != 0 && (PciConfig.Read(bdf[d], msiCap[d] + 2, 2) & 1) != 0)
            return 1;
        return 0;
    }

    // ---- messages on ----

    // The first message of device d: whatever state a firmware (or an earlier
    // owner) left the capability in, nothing of it may go out. The function mask
    // on and read back - then every entry masked and read back; only then is an
    // entry programmed, and the function mask taken off last (ProgramMsix). 0, -1.
    private static int FirstMsix(int d, long table)
    {
        int b = bdf[d];
        int cap = msixCap[d];
        if (MsiCapOff(d) == 0)                              // never both
            return -1;
        int c = PciConfig.Read(b, cap + 2, 2);
        if (c == 0xFFFF)
            return -1;
        PciConfig.Write(b, cap + 2, 2, c | MsixEnable | MsixMaskAll);
        c = PciConfig.Read(b, cap + 2, 2);
        if (c == 0xFFFF || (c & (MsixEnable | MsixMaskAll)) != (MsixEnable | MsixMaskAll))
            return -1;
        int i = 0;
        while (i < msixCount[d])
        {
            Memory.WriteU32(table + i * 16L + 12, 1);
            i = i + 1;
        }
        i = 0;
        while (i < msixCount[d])
        {
            if ((Memory.ReadU32(table + i * 16L + 12) & 1) == 0)
                return -1;
            i = i + 1;
        }
        return 0;
    }

    // MSI-X message `index` of device d -> vector v (already taken: MSI.Alloc).
    // Its table is in a memory BAR (decoding is on - checked). The entry is
    // written masked, read back, unmasked last; a later message of a device
    // touches its own entry only - the others are in use. 0, or -1 (UndoMsi).
    private static int ProgramMsix(int d, int index, int v)
    {
        int b = bdf[d];
        int cap = msixCap[d];
        long table = MsixArea(d, 4, msixCount[d] * 16);
        if (table == 0)
            return -1;
        int first = MSI.CountOf(d) == 1 ? 1 : 0;
        if (first != 0 && FirstMsix(d, table) != 0)
            return -1;
        long e = table + index * 16L;
        Memory.WriteU32(e + 12, 1);
        Memory.WriteU32(e, MSI.Address(v));
        Memory.WriteU32(e + 4, 0);
        Memory.WriteU32(e + 8, MSI.Data(v));
        if (Memory.ReadU32(e) != MSI.Address(v) || Memory.ReadU32(e + 4) != 0
            || Memory.ReadU32(e + 8) != MSI.Data(v) || (Memory.ReadU32(e + 12) & 1) == 0)
            return -1;
        Memory.WriteU32(e + 12, 0);
        if ((Memory.ReadU32(e + 12) & 1) != 0)
            return -1;
        int c = PciConfig.Read(b, cap + 2, 2);
        if (first != 0)
        {
            PciConfig.Write(b, cap + 2, 2, c & ~MsixMaskAll);
            c = PciConfig.Read(b, cap + 2, 2);
        }
        if (c == 0xFFFF || (c & (MsixEnable | MsixMaskAll)) != MsixEnable)
            return -1;
        return 0;
    }

    // MSI: one message (an x86 without interrupt remapping takes no more). Off,
    // and read back off, while its address and data change.
    private static int ProgramMsi(int d, int v)
    {
        int b = bdf[d];
        int cap = msiCap[d];
        if (MsixCapOff(d) == 0 || MsiCapOff(d) == 0)        // never both
            return -1;
        int c = PciConfig.Read(b, cap + 2, 2) & ~0x71;      // off, one message
        PciConfig.Write(b, cap + 2, 2, c);
        PciConfig.Write(b, cap + 4, 4, MSI.Address(v));
        int data = cap + 8;
        if ((c & 0x80) != 0)                                // a 64-bit address
        {
            PciConfig.Write(b, cap + 8, 4, 0);
            data = cap + 12;
        }
        PciConfig.Write(b, data, 2, MSI.Data(v));
        if (PciConfig.Read(b, cap + 4, 4) != MSI.Address(v) || PciConfig.Read(b, data, 2) != MSI.Data(v))
            return -1;
        if ((c & 0x100) != 0)                               // per-vector masking: unmasked
            PciConfig.Write(b, data + 4, 4, 0);
        PciConfig.Write(b, cap + 2, 2, c | 1);
        c = PciConfig.Read(b, cap + 2, 2);
        if (c == 0xFFFF || (c & 1) == 0)
            return -1;
        return 0;
    }

    /// <summary>DEV_MSI_BIND {dev, index}: message `index` of the device (an
    /// MSI-X table entry; MSI has only 0) is an interrupt vector of its own,
    /// delivered to the caller as a notification bit of its own (returned). No
    /// ack: a message is an edge. ENODEV: the device has neither (it is
    /// polled - no line is used); EINVAL: no such message, or memory
    /// decoding is off (DEV_COMMAND first); ENOSPC: no vector or bit left;
    /// EAGAIN: none now, retired ones will be (MSI.cs) - try again; EIO: the
    /// device did not take it - then the message is off again (its line stays
    /// off: never used).</summary>
    private static int MsiBind(int self, int d, int index)
    {
        int f = KLock.Acquire(KLock.Dev);
        int r;
        int kind = MsiKindNone;
        if (Owns(self, d) != 0)
            kind = MsiKind(d);
        if (Owns(self, d) == 0)
            r = Capability.Fail(Capability.EPERM);
        else if (kind == MsiKindNone)
            r = Capability.Fail(Capability.ENODEV);
        else if (index < 0 || index >= MsiMessages(d))
            r = Capability.Fail(Capability.EINVAL);
        else if (MSI.Find(d, index) >= 0)
            r = MSI.Bit(MSI.Find(d, index));                // bound already
        else if (kind == MsiKindMsix && (PciConfig.Read(bdf[d], 0x04, 2) & CmdMem) == 0)
            r = Capability.Fail(Capability.EINVAL);
        else
        {
            int bit = FreeNotifyBit(self);
            int v = -1;
            if (bit >= 0)
                v = MSI.Alloc(d, index, self, bit);
            if (v == -2)
                r = Capability.Fail(Capability.EAGAIN);
            else if (v < 0)
                r = Capability.Fail(M12.Abi.SyscallABI.ENOSPC);
            else
            {
                // (INTx is off since its listing: never the same event both ways)
                int ok = kind == MsiKindMsix ? ProgramMsix(d, index, v) : ProgramMsi(d, v);
                if (msiFailLeft > 0)
                {
                    msiFailLeft = msiFailLeft - 1;          // `test msi`: the device "did not take it"
                    ok = -1;
                }
                if (ok != 0)
                {
                    UndoMsi(d, index, v);
                    r = Capability.Fail(Capability.EIO);
                }
                else
                {
                    msgOn[d] = 0;                           // what is on is ours
                    r = 1 << bit;
                }
            }
        }
        KLock.Release(KLock.Dev, f);
        return r;
    }

    private static int msiFailLeft;             // `test msi` (DEV_INFO 31): the next n programmings count as failed

    // message `index` of device d was not taken (vector v): this entry masked;
    // with no other message of the device, all off. Under KLock.Dev.
    private static void UndoMsi(int d, int index, int v)
    {
        int masked = 0;
        if (MsiKind(d) == MsiKindMsix)
        {
            long table = MsixArea(d, 4, msixCount[d] * 16);
            if (table != 0)
            {
                Memory.WriteU32(table + index * 16L + 12, 1);
                if ((Memory.ReadU32(table + index * 16L + 12) & 1) != 0)   // masked, and read back: sends no more
                    masked = 1;
            }
        }
        if (entryFailLeft > 0)
        {
            entryFailLeft = entryFailLeft - 1;              // `test msi`: not confirmed either
            masked = 0;
        }
        if (MSI.CountOf(d) > 1)                             // v is still counted
        {
            MSI.FreeVector(v, masked);
            return;
        }
        MsiOff(d, masked);                                  // retires v, too
    }

    // `test msi` (DEV_INFO 33 {d, i}; the caller owns d): the state a firmware may
    // leave - MSI-X on, the function not masked, entry i live with a message of
    // its own (to the boot CPU, a vector no device has), the others masked. The
    // vector, 0x40 up, or -1.
    private static int FirmwareTest(int self, int d, int i)
    {
        if (Owns(self, d) == 0)
            return Capability.Fail(Capability.EPERM);
        if (MsiKind(d) != MsiKindMsix || i < 0 || i >= msixCount[d])
            return Capability.Fail(Capability.EINVAL);
        int f = KLock.Acquire(KLock.Dev);
        long table = MsixArea(d, 4, msixCount[d] * 16);
        int v = MSI.TestFree();
        if (table != 0 && v >= 0)
        {
            int k = 0;
            while (k < msixCount[d])
            {
                Memory.WriteU32(table + k * 16L + 12, 1);
                k = k + 1;
            }
            Memory.WriteU32(table + i * 16L, unchecked((int)0xFEE00000) | (SMP.ApicIdOf(0) << 12));
            Memory.WriteU32(table + i * 16L + 4, 0);
            Memory.WriteU32(table + i * 16L + 8, InterruptVectors.MsiBase + v);
            Memory.WriteU32(table + i * 16L + 12, 0);
            int c = PciConfig.Read(bdf[d], msixCap[d] + 2, 2);
            PciConfig.Write(bdf[d], msixCap[d] + 2, 2, (c | MsixEnable) & ~MsixMaskAll);
        }
        KLock.Release(KLock.Dev, f);
        if (table == 0 || v < 0)
            return -1;
        return InterruptVectors.MsiBase + v;
    }

    // `test msi` (DEV_INFO 30 {d1, d2}; the caller owns both, message 0 of d1 is
    // bound): in one syscall - under the big kernel lock, so no handler of a
    // message runs meanwhile - d1's message arrives at its CPU, d1's messages are
    // switched off, and message 0 of d2 is bound with only d1's old vector
    // allowed. Safe: no vector now (EAGAIN); later binds may have it. DEV_INFO 30
    // {d1, -1}: any vector again.
    private static int ReuseTest(int self, int d1, int d2)
    {
        if (d2 < 0)
        {
            MSI.TestOnly(-1);
            return 0;
        }
        if (ValidDev(d2) == 0 || Owns(self, d1) == 0 || Owns(self, d2) == 0)
            return Capability.Fail(Capability.EPERM);
        int f = KLock.Acquire(KLock.Dev);
        int v = MSI.Find(d1, 0);
        if (v >= 0)
        {
            MSI.TestOnly(v);
            MSI.TestRaise(v);
            MsiOff(d1, 0);
        }
        KLock.Release(KLock.Dev, f);
        if (v < 0)
            return Capability.Fail(Capability.EINVAL);
        return MsiBind(self, d2, 0);
    }

    // a notification bit (0..28, not the console's 16) process slot `self`
    // uses for no line and no message yet; the highest first - the lines' bits
    // are the low ones. -1 none.
    private static int FreeNotifyBit(int self)
    {
        int used = MSI.BitsOf(self) | UserDriver.NOTIFY_CONSOLE;
        int b = 27;                              // 28 and up: NOTIFY_PORT, NOTIFY_NET, NOTIFY_MSG
        while (b >= 0)
        {
            if ((used & (1 << b)) == 0)
                return b;
            b = b - 1;
        }
        return -1;
    }

    // ---- DMA memory ----

    private static int OwnsAny(int self)
    {
        int i = 0;
        while (i < count)
        {
            if (owner[i] == self)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    private static int DmaAlloc(int self, int bytes, int align, int limitMb)
    {
        if (bytes <= 0 || bytes > MaxDmaBytes)
            return Capability.Fail(Capability.EINVAL);
        if (align == 0)
            align = Memory.FrameSize;
        if (align < Memory.FrameSize || align > 2 * 1024 * 1024 || (align & (align - 1)) != 0)
            return Capability.Fail(Capability.EINVAL);
        if (limitMb <= 0 || limitMb > 4096)
            limitMb = 4096;
        int f = KLock.Acquire(KLock.Dev);
        ReclaimLocked();
        int r;
        int s = -1;
        int i = 0;
        while (i < MaxDma && s < 0)
        {
            if (dmaOwner[i] == DmaUnused)
                s = i;
            i = i + 1;
        }
        if (OwnsAny(self) == 0)
            r = Capability.Fail(Capability.EPERM);
        else if (s < 0)
            r = Capability.Fail(M12.Abi.SyscallABI.ENOSPC);
        else
        {
            int n = (bytes + Memory.FrameSize - 1) / Memory.FrameSize;
            long phys = Memory.AllocContiguous(n, align / Memory.FrameSize, (long)limitMb * 1024 * 1024);
            if (phys == 0)
                r = Capability.Fail(Capability.ENOMEM);
            else
            {
                int k = 0;
                while (k < n)
                {
                    Memory.ZeroPage(phys + (long)k * Memory.FrameSize);
                    k = k + 1;
                }
                r = VMA.MapDeviceRange(phys, n * Memory.FrameSize, 0);
                if (r <= 0)
                {
                    FreeFrames(phys, n);
                    if (r == 0)
                        r = Capability.Fail(Capability.ENOMEM);
                }
                else
                {
                    dmaOwner[s] = self;
                    dmaAddr[s] = r;
                    dmaPhys[s] = phys;
                    dmaFrames[s] = n;
                }
            }
        }
        KLock.Release(KLock.Dev, f);
        return r;
    }

    private static long PhysOfDma(int self, int addr)
    {
        int i = 0;
        while (i < MaxDma)
        {
            if (dmaOwner[i] == self && dmaAddr[i] == addr)
                return dmaPhys[i];
            i = i + 1;
        }
        return 0;
    }

    private static void FreeFrames(long phys, int n)
    {
        int k = 0;
        while (k < n)
        {
            Memory.ReleaseFrame(phys + (long)k * Memory.FrameSize);
            k = k + 1;
        }
    }

    // A DMA slot holds its owner's slot, or one of these.
    private const int DmaUnused = -1;
    private const int DmaQuarantine = -2;     // unmapped; frames held until dmaUntil (a device's late writes land in them)
    private const int DmaLost = -3;           // its device never confirmed the stop: the frames are never reused
    public const int QuarantineMs = 100;

    // The slot leaves its owner: unmapped, then quarantined - never straight
    // back to the allocator. Under KLock.Dev.
    private static void QuarantineLocked(int i, int pid, int stopped)
    {
        VMA.UnmapDeviceRange(pid, dmaAddr[i]);
        if (stopped == 0)
        {
            dmaOwner[i] = DmaLost;
            Say("PCI: a device did not stop its DMA; {0} frames kept out of use", dmaFrames[i], 0);
            return;
        }
        dmaOwner[i] = DmaQuarantine;
        dmaUntil[i] = Clock.NowMs() + QuarantineMs;
    }

    // Quarantined frames whose time is up go back to the allocator. Under
    // KLock.Dev; run by every DMA allocation, free, owner exit and DEV_INFO 15.
    private static void ReclaimLocked()
    {
        long now = Clock.NowMs();
        int i = 0;
        while (i < MaxDma)
        {
            if (dmaOwner[i] == DmaQuarantine && now >= dmaUntil[i])
            {
                FreeFrames(dmaPhys[i], dmaFrames[i]);
                dmaOwner[i] = DmaUnused;
            }
            i = i + 1;
        }
    }

    private static int CountDma(int state)
    {
        int n = 0;
        int k = 0;
        while (k < MaxDma)
        {
            if (dmaOwner[k] == state)
                n = n + 1;
            k = k + 1;
        }
        return n;
    }

    // 1 iff a device self owns still has bus mastering on. Under KLock.Dev.
    private static int MastersAny(int self)
    {
        int d = 0;
        while (d < count)
        {
            if (owner[d] == self && (stuck[d] != 0 || (PciConfig.Read(bdf[d], 0x04, 2) & CmdMaster) != 0))
                return 1;
            d = d + 1;
        }
        return 0;
    }

    /// <summary>DEV_DMA_FREE contract (docs/EN/SyscallABI.md): the caller's
    /// devices stop DMA first - EBUSY while any device it owns has bus
    /// mastering on (clear it with DEV_COMMAND, or DEV_RELEASE the device).
    /// The buffer is unmapped at once; its frames are quarantined
    /// QuarantineMs before the allocator gets them back.</summary>
    private static int DmaFree(int self, int addr)
    {
        int f = KLock.Acquire(KLock.Dev);
        ReclaimLocked();
        int r = Capability.Fail(Capability.EINVAL);
        int i = 0;
        while (i < MaxDma)
        {
            if (dmaOwner[i] == self && dmaAddr[i] == addr)
            {
                if (MastersAny(self) != 0)
                    r = Capability.Fail(Capability.EBUSY);
                else
                {
                    QuarantineLocked(i, self, 1);
                    r = 0;
                }
            }
            i = i + 1;
        }
        KLock.Release(KLock.Dev, f);
        return r;
    }

    // ---- quiesce / release ----

    // a warning that must be seen: on the console with kernel messages off, too
    private static void Say(string format, long a, long b)
    {
        bool was = Terminal.DebugMode;
        Terminal.DebugMode = true;
        Terminal.WriteLine(format, a, b);
        Terminal.DebugMode = was;
    }

    // device d stops: no decoding, no DMA, no interrupt delivery to its
    // owner, register mappings revoked. Under KLock.Dev. 1 iff the stop is
    // confirmed: the command register read back (a non-posted read - the
    // write reached the device) has bus mastering off.
    private static int QuiesceLocked(int d)
    {
        int b = bdf[d];
        int cmd = PciConfig.Read(b, 0x04, 2);
        PciConfig.Write(b, 0x04, 2, (cmd & ~CmdOwnerBits) | CmdIntxOff);
        int back = PciConfig.Read(b, 0x04, 2);
        int stopped = back != 0xFFFF && (back & CmdMaster) == 0 ? 1 : 0;
        if (quiesceFailLeft > 0)
        {
            quiesceFailLeft = quiesceFailLeft - 1;
            stopped = 0;                        // the test's injected failure
        }
        // remembered until a later stop is confirmed: Release / Assign refuse,
        // MastersAny counts it, its owner's DMA is lost on exit
        stuck[d] = stopped == 0 ? 1 : 0;
        if (stopped == 0)
            Say("PCI: device {0} did not stop bus mastering (command {1})", d, back);
        int o = owner[d];
        MsiOff(d, stopped);
        int i = 0;
        while (i < Bars)
        {
            int slot = d * Bars + i;
            if (barMapped[slot] != 0)
            {
                VMA.UnmapDeviceRange(o, barMapped[slot]);
                barMapped[slot] = 0;
            }
            i = i + 1;
        }
        return stopped;
    }

    private static int Release(int self, int d)
    {
        int f = KLock.Acquire(KLock.Dev);
        int r = 0;
        if (ValidDev(d) == 0 || owner[d] < 0)
            r = Capability.Fail(Capability.EINVAL);
        else if (owner[d] != self && IsManager(self) == 0)
            r = Capability.Fail(Capability.EPERM);
        else if (QuiesceLocked(d) == 0)
        {
            // not confirmed stopped: the device stays its owner's (its DMA
            // cannot be freed - MastersAny; on exit it is lost), EIO
            r = Capability.Fail(Capability.EIO);
        }
        else
            owner[d] = -1;
        KLock.Release(KLock.Dev, f);
        return r;
    }

    /// <summary>pid exits or execs (UserDriver.ForgetProcess): its devices are
    /// quiesced first, then its DMA frames are freed - never the other way
    /// round. A thread of a process (pid != its owner entry) changes nothing.</summary>
    public static void ForgetProcess(int pid)
    {
        if (bdf == null)
            return;
        int f = KLock.Acquire(KLock.Dev);
        if (managerPid == pid)
            managerPid = -1;
        if (netStack == pid)
            netStack = -1;                      // the slot's next process is not the network stack
        if (netSaved == pid)
            netSaved = -1;
        int stopped = 1;
        int d = 0;
        while (d < count)
        {
            if (owner[d] == pid)
            {
                if (QuiesceLocked(d) == 0)
                    stopped = 0;
                owner[d] = -1;
            }
            d = d + 1;
        }
        int i = 0;
        while (i < MaxDma)
        {
            if (dmaOwner[i] == pid)
                QuarantineLocked(i, pid, stopped);
            i = i + 1;
        }
        ReclaimLocked();
        KLock.Release(KLock.Dev, f);
    }

    /// <summary>1 iff phys is a granted device's memory BAR or a DMA buffer -
    /// device memory, not a frame of the process that maps it (Paging's
    /// checker, VMA).</summary>
    public static int IsDevicePhys(long phys)
    {
        if (bdf == null)
            return 0;
        int i = 0;
        while (i < count * Bars)
        {
            int k = barKind[i];
            if ((k == KindMem32 || k == KindMem64) && phys >= barBase[i] && phys < barBase[i] + barSize[i])
                return 1;
            i = i + 1;
        }
        i = 0;
        while (i < MaxDma)
        {
            if (dmaOwner[i] != DmaUnused && phys >= dmaPhys[i] && phys < dmaPhys[i] + (long)dmaFrames[i] * Memory.FrameSize)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    // ---- DEV_INFO ----

    private static int Info(int d, int what, int i, int self)
    {
        if (what == 9)
            return count;
        if (what == 11)
            return Process.UserPidOfSlot(managerPid);
        if (what == 14)
        {
            if (netStack < 0 || Live(netStack) == 0)
                return -1;
            return Process.UserPidOfSlot(netStack);
        }
        if (what == 12)
            return CountDma(self);
        if (what == 21)
            return PciConfig.Bytes();               // configuration space a function: 4096 (ECAM) or 256
        if (what == 22)
            return PciConfig.EcamInfo(i);
        if (what == 15 || what == 16)
        {
            // DMA slots quarantined (the expired reclaimed first) / lost
            int f = KLock.Acquire(KLock.Dev);
            ReclaimLocked();
            int n = CountDma(what == 15 ? DmaQuarantine : DmaLost);
            KLock.Release(KLock.Dev, f);
            return n;
        }
        if (what == 17)
            return NetStackTest(self, i);
        if (what == 20)
        {
            // `test pci`: the next i device stops count as not confirmed
            if (Capability.Has(self, Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            int f = KLock.Acquire(KLock.Dev);
            quiesceFailLeft = i < 0 ? 0 : i;
            KLock.Release(KLock.Dev, f);
            return 0;
        }
        if (what == 18)
        {
            if (Capability.Has(self, Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            return Process.FindByPid(i);
        }
        if (ValidDev(d) == 0)
            return Capability.Fail(Capability.EINVAL);
        if (what == 0)
            return bdf[d];
        if (what == 1)
            return ids[d];
        if (what == 2)
        {
            if (owner[d] >= 0 && Live(owner[d]) == 0)
                return -1;
            return Process.UserPidOfSlot(owner[d]);       // user space names processes by Pid
        }
        if (what == 3)
            return -1;                          // its line (INTx): never used (2026-12-02)
        if (what == 19)
            return stuck[d];                    // its last stop was not confirmed
        if (what == 13)
        {
            // its driver is up: it took the device's interrupt (the last step of a driver's start)
            if (MSI.CountOf(d) != 0)
                return 1;
            return 0;
        }
        if (what == 23)
            return MsiKind(d);                      // 0 no messages, 1 MSI, 2 MSI-X
        if (what == 24)
            return MsiMessages(d);
        if (what >= 33 && what <= 36)
        {
            if (Capability.Has(self, Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            if (what == 33)
                return FirmwareTest(self, d, i);
            if (what == 34)
            {
                // the next (i & 255) "messages off" are not confirmed; + 256: the
                // next entry mask is not, either
                msiOffFailLeft = i & 255;
                entryFailLeft = (i >> 8) & 1;
                return 0;
            }
            if (what == 35)
            {
                // MSI-X entry i's vector control (bit 0: masked), -1 none
                long t = msixOk[d] != 0 && i >= 0 && i < msixCount[d] ? MsixArea(d, 4, msixCount[d] * 16) : 0;
                return t == 0 ? -1 : Memory.ReadU32(t + i * 16L + 12);
            }
            return MSI.TestUnlose();
        }
        if (what >= 30 && what <= 32)
        {
            if (Capability.Has(self, Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            if (what == 30)
                return ReuseTest(self, d, i);
            if (what == 32)
            {
                // i > 0: the CPU of message 0 of d takes no interrupt for i ms (1 =
                // asked for; it starts when that CPU is idle); 0: the CPU that is
                // deaf now, + 1
                if (i <= 0)
                    return SMP.DeafCpu();
                if (i > 500 || MSI.DeviceInfo(d, 0, 1) <= 0)
                    return 0;
                return SMP.Post(MSI.DeviceInfo(d, 0, 1), SMP.WorkDeaf, i);
            }
            msiFailLeft = i < 0 ? 0 : i;
            return 0;
        }
        if (what == 28)
        {
            // `test msi`: the dword at i of its configuration space (read only)
            if (Capability.Has(self, Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            if (i < 0 || (i & 3) != 0)
                return Capability.Fail(Capability.EINVAL);
            return PciConfig.Read32(bdf[d], i);
        }
        if (what >= 25 && what <= 27)
            return MSI.DeviceInfo(d, i, what - 25); // message i: its vector, its CPU, interrupts taken
        if (what == 10)
            return (PciConfig.Read32(bdf[d], 0x08) >> 8) & 0xFFFFFF;
        if (i < 0 || i >= Bars)
            return Capability.Fail(Capability.EINVAL);
        int slot = d * Bars + i;
        if (what == 4)
            return (int)barBase[slot];
        if (what == 5)
            return (int)(barBase[slot] >> 32);
        if (what == 6)
            return (int)barSize[slot];
        if (what == 7)
            return (int)(barSize[slot] >> 32);
        if (what == 8)
            return barKind[slot];
        return Capability.Fail(Capability.EINVAL);
    }
}
