namespace M12.Kernel;

/// <summary>
/// PCI configuration space. Two ways in:
///   * ECAM (PCI Express): memory-mapped, 4096 bytes a function, at the base
///     the ACPI MCFG table gives (PCI segment 0) - a function's space is at
///     base + (bdf &lt;&lt; 12). Every access is one load or store of its own
///     width, so no lock is needed. The window is mapped uncached (Initialize).
///     Used whenever the table is there and its first function answers the
///     same through it as through the ports.
///   * mechanism #1, the ports 0xCF8 / 0xCFC - the fallback on a board without
///     an MCFG table (QEMU's i440fx "pc"): 256 bytes a function; the address /
///     data pair is one operation under KLock.Pci.
/// A narrow write is a narrow store (ECAM) or a narrow OUT at the data port's
/// byte - never a read-modify-write of the dword, which would write back
/// (and so clear) the write-1-to-clear status bits next to the command
/// register. The kernel holds no PCI logic beyond this and the grant checks
/// (Core/PCI.cs); the bus is enumerated by the user-space PCI manager
/// (SYS_DEV CFG_READ / CFG_WRITE). bdf = bus &lt;&lt; 8 | device &lt;&lt; 3 | function.
/// </summary>
public static class PciConfig
{
    private const int AddrPort = 0xCF8;
    private const int DataPort = 0xCFC;
    private const long FourGb = 0x100000000L;

    private static long ecam;            // the ECAM base (bus 0's address), 0 = the ports
    private static int firstBus;
    private static int lastBus;

    /// <summary>Boot, after Paging.ProtectKernel and before the first address
    /// space: the uncached windows, then ECAM if the machine has it.</summary>
    public static void Initialize()
    {
        // nothing below 4 GB past the end of RAM is RAM: device registers,
        // the firmware's own - the identity map is uncached there
        LoadRam();
        long huge = M12.Abi.KernelConstants.HUGE_PAGE_SIZE;
        long hole = (Multiboot.GetLowAvailableEnd() + huge - 1) & -huge;
        if (hole > 0 && hole < FourGb)
            Paging.SetUncached(hole, FourGb);
        else
            hole = FourGb;
        FramebufferPages(hole);

        long b = ACPI.GetMcfgBase();
        int s = ACPI.GetMcfgStartBus();
        int e = ACPI.GetMcfgEndBus();
        long end = b + ((long)(e + 1) << 20);
        if (b == 0)
        {
            Terminal.WriteLine("PCI: no ACPI MCFG table - configuration space by the ports 0xCF8/0xCFC");
            return;
        }
        // whole, aligned, in the kernel's identity map, and not RAM
        long from = b + ((long)s << 20);
        if (e < s || (b & 0xFFFFFL) != 0 || end > Memory.MaxPhysMemSize || InRam(from, end) != 0)
        {
            Terminal.WriteLine("PCI: the MCFG window is not usable - the ports 0xCF8/0xCFC");
            return;
        }
        Paging.SetUncached(from, end);
        // the first function the two ways: the window must really be there
        int byPorts = PortRead32(s << 8, 0);
        int byEcam = Memory.ReadU32(from);
        if (byPorts == -1 || byPorts != byEcam)
        {
            Terminal.WriteLine("PCI: ECAM does not answer as the ports do - the ports 0xCF8/0xCFC");
            return;
        }
        firstBus = s;
        lastBus = e;
        ecam = b;
        Terminal.Write("PCI: ECAM at 0x{0:x}", b);
        Terminal.WriteLine(", buses {0}-{1}, 4096 bytes a function", s, e);
    }

    /// <summary>The boot framebuffer's pages (Platform.CoreLib.FbCache.Summary:
    /// 0 none, 1 in the uncached PCI hole, 2 identity pages made uncached, 3
    /// every page RAM - WB everywhere, 4 past the identity map, 5 RAM and
    /// device pages - each its own type). SVC_BOOTINFO BOOTINFO_FB_CACHE.</summary>
    public static int FbCache;
    public static int FbPages;                   // its 4 KB pages (BOOTINFO 20: FbRamPages of them RAM)
    public static int FbRamPages;
    public static int FbSplits;                  // identity 2 MB pages split into 4 KB entries (BOOTINFO 21)
    public static int FbRefused;                 // 1: a split failed - the framebuffer is not mapped (MapDevice EINVAL)
    public static int SplitSelfTest;             // BOOTINFO 22: Paging.SplitIdentitySelfTest at boot (0 ok, 0xFF no mixed 2 MB page here)
    public static int SplitSynthTest;            // BOOTINFO 23: Paging.SplitSyntheticSelfTest at boot (0 ok)

    // the memory map's available regions (FbCache.RamIn's arrays), kept from boot
    public static long[] RamBases;               // (Paging.SplitIdentity reads them too)
    public static long[] RamLengths;
    public static int RamCount;

    private static void LoadRam()
    {
        int n = Multiboot.GetAvailRegionCount();
        RamBases = new long[n > 0 ? n : 1];
        RamLengths = new long[n > 0 ? n : 1];
        int i = 0;
        while (i < n)
        {
            RamBases[i] = Multiboot.GetAvailRegionBase(i);
            RamLengths[i] = Multiboot.GetAvailRegionLength(i);
            i = i + 1;
        }
        RamCount = n;
    }

    /// <summary>1 iff the 4 KB page at page is RAM (the memory map's available
    /// regions) - its type in every mapping: WB (Paging.SplitIdentity,
    /// Pat.FramebufferPageFlags).</summary>
    public static int PageIsRam(long page)
    {
        return Platform.CoreLib.FbCache.PageRam(page, RamBases, RamLengths, RamCount);
    }

    /// <summary>FbCache.HugePlan of the 2 MB page at h by this machine's map.</summary>
    public static int HugePlanAt(long h)
    {
        return Platform.CoreLib.FbCache.HugePlan(h, RamBases, RamLengths, RamCount);
    }

    // The framebuffer's pages each with its own type (third 2026-12-10 review:
    // before, any RAM in its 2 MB identity pages made the WHOLE framebuffer WB,
    // its device pages too). Per 4 KB page: RAM - WB everywhere; the device's -
    // the driver's mapping WC, the identity map UC: a 2 MB identity page without
    // RAM made UC (as the PCI hole is), one with RAM and device pages split into
    // 4 KB entries (Paging.SplitIdentity), one all RAM left WB.
    private static void FramebufferPages(long hole)
    {
        FbCache = Platform.CoreLib.FbCache.None;
        SplitSelfTest = Paging.SplitIdentitySelfTest();
        SplitSynthTest = Paging.SplitSyntheticSelfTest();
        if (TextPage.Graphics == 0 || Multiboot.FbAddr == 0)
            return;
        long huge = M12.Abi.KernelConstants.HUGE_PAGE_SIZE;
        long fs = Multiboot.FbAddr & -4096L;
        long fe = (Multiboot.FbAddr + (long)Multiboot.FbPitch * Multiboot.FbHeight + 4095) & -4096L;
        FbPages = (int)((fe - fs) >> 12);
        FbRamPages = 0;
        long p = fs;
        while (p < fe)
        {
            FbRamPages = FbRamPages + PageIsRam(p);
            p = p + 4096;
        }
        long s = fs & -huge;
        long e = (fe + huge - 1) & -huge;
        long idEnd = (long)Paging.IdentityMapPdptEntries << 30;
        FbCache = Platform.CoreLib.FbCache.Summary(s, e, hole, FourGb, idEnd, FbRamPages, FbPages);
        long h = s;
        while (h < e && h < idEnd)
        {
            if (h < hole || h + huge > FourGb)       // the PCI hole is UC already
            {
                int plan = Platform.CoreLib.FbCache.HugePlan(h, RamBases, RamLengths, RamCount);
                if (plan == Platform.CoreLib.FbCache.PlanUc)
                    Paging.SetUncached(h, h + huge);
                else if (plan == Platform.CoreLib.FbCache.PlanSplit)
                {
                    if (Paging.SplitIdentity(h) != 0)
                        FbSplits = FbSplits + 1;
                    else
                        FbRefused = 1;               // no frame for the table: no mapping with two types
                }
            }
            h = h + huge;
        }
        Terminal.Write("PCI: framebuffer ");
        Terminal.WriteHex(Multiboot.FbAddr);
        Terminal.Write(" pages: ");
        Terminal.Write(FbCache);
        Terminal.Write(" (1 PCI hole, 2 made UC, 3 RAM - WB, 4 past the identity map, 5 mixed), RAM pages ");
        Terminal.Write(FbRamPages);
        Terminal.Write(" of ");
        Terminal.Write(FbPages);
        Terminal.Write(", 2 MB pages split ");
        Terminal.Write(FbSplits);
        Terminal.Write(", split self-test ");
        Terminal.Write(SplitSelfTest);
        Terminal.WriteLine();
        if (FbRefused != 0)
            Terminal.WriteLine("PCI: an identity page of the framebuffer could not be split - the framebuffer is not mapped");
    }

    // 1 iff [from, to) meets RAM: one of the memory map's available regions
    // itself (second 2026-12-10 review: "below the highest RAM end" took a
    // reserved gap between two RAM regions above 4 GiB - a 64-bit BAR - for RAM)
    private static int InRam(long from, long to)
    {
        return Platform.CoreLib.FbCache.RamIn(from, to, RamBases, RamLengths, RamCount);
    }

    /// <summary>A function's configuration space: 4096 bytes (ECAM), else 256.</summary>
    public static int Bytes()
    {
        if (ecam != 0)
            return 4096;
        return 256;
    }

    /// <summary>DEV_INFO 22: the ECAM base's low (0) / high (1) half, its first
    /// (2) / last (3) bus; 0 without ECAM.</summary>
    public static int EcamInfo(int i)
    {
        if (ecam == 0)
            return 0;
        if (i == 0)
            return (int)ecam;
        if (i == 1)
            return (int)(ecam >> 32);
        if (i == 2)
            return firstBus;
        return lastBus;
    }

    // the ECAM address of (bdf, off), 0 outside the window's buses
    private static long EcamAddr(int bdf, int off)
    {
        int bus = (bdf >> 8) & 0xFF;
        if (bus < firstBus || bus > lastBus)
            return 0;
        return ecam + ((long)(bdf & 0xFFFF) << 12) + (off & 0xFFF);
    }

    private static int Address(int bdf, int off)
    {
        return unchecked((int)0x80000000) | ((bdf & 0xFFFF) << 8) | (off & 0xFC);
    }

    // the dword at off through the ports (off < 256)
    private static int PortRead32(int bdf, int off)
    {
        int f = KLock.Acquire(KLock.Pci);
        X64.OutL(AddrPort, Address(bdf, off));
        int v = X64.InL(DataPort);
        KLock.Release(KLock.Pci, f);
        return v;
    }

    /// <summary>The dword at off (dword-aligned); all ones where there is no
    /// function, or past the space the machine's access reaches.</summary>
    public static int Read32(int bdf, int off)
    {
        if (off < 0 || off >= Bytes())
            return -1;
        if (ecam != 0)
        {
            long a = EcamAddr(bdf, off & ~3);
            if (a == 0)
                return -1;
            return Memory.ReadU32(a);
        }
        return PortRead32(bdf, off);
    }

    public static void Write32(int bdf, int off, int value)
    {
        Write(bdf, off, 4, value);
    }

    /// <summary>width 1, 2 or 4 bytes at off (naturally aligned).</summary>
    public static int Read(int bdf, int off, int width)
    {
        int v = Read32(bdf, off);
        int sh = (off & 3) * 8;
        if (width == 1)
            return (v >> sh) & 0xFF;
        if (width == 2)
            return (v >> sh) & 0xFFFF;
        return v;
    }

    /// <summary>width 1, 2 or 4 bytes at off: exactly those bytes are written.</summary>
    public static void Write(int bdf, int off, int width, int value)
    {
        if (off < 0 || off >= Bytes())
            return;
        if (ecam != 0)
        {
            long a = EcamAddr(bdf, off);
            if (a == 0)
                return;
            if (width == 4)
                Memory.WriteU32(a, value);
            else if (width == 2)
                Memory.WriteMmio16(a, value);
            else
                Memory.WriteMmio8(a, value);
            return;
        }
        int f = KLock.Acquire(KLock.Pci);
        X64.OutL(AddrPort, Address(bdf, off));
        if (width == 4)
            X64.OutL(DataPort, value);
        else if (width == 2)
            X64.OutW(DataPort + (off & 2), value & 0xFFFF);
        else
            X64.OutB(DataPort + (off & 3), value & 0xFF);
        KLock.Release(KLock.Pci, f);
    }
}
