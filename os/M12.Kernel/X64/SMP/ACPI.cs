// Advanced Configuration and Power Interface
namespace M12.Kernel;

/// <summary>
/// Minimal ACPI MADT support for SMP: RSDP → RSDT/XSDT → MADT.
///
/// AOT: no long[] (IL ldelem.i8 / 0x96 not implemented). Store firmware
/// u32 phys as int bit-patterns; zero-extend with U32ToPhys at API boundary.
/// </summary>
public static class ACPI
{
    private const int SigRSDP_lo = 0x20445352; // "RSD "
    private const int SigRSDP_hi = 0x20525450; // "PTR "
    private const int SigRSDT = 0x54445352; // "RSDT"
    private const int SigXSDT = 0x54445358; // "XSDT"
    private const int SigMADT = 0x43495041; // "APIC"
    private const int SigFADT = 0x50434146; // "FACP"
    private const int SigMCFG = 0x4746434D; // "MCFG"

    private const int MadtLocalApic = 0;
    private const int MadtIoApic = 1;
    private const int MadtIsaOverride = 2;
    private const int MadtLocalX2Apic = 9;

    // MPS INTI flags of an override (ACPI 5.2.12.5): polarity bits 0-1,
    // trigger mode bits 2-3; 0 = "conforms to the bus" (ISA: edge, high)
    public const int IntiPolarityHigh = 1, IntiPolarityLow = 3;
    public const int IntiTriggerEdge = 1, IntiTriggerLevel = 3;

    private const int MaxCpus = M12.Abi.KernelConstants.CPU_LIMIT;
    private const int MaxIoApics = 8;

    private static int rsdpAddr;
    private static int madtAddr;
    private static int madtLength;
    private static int localApicAddress;
    private static int cpuCount;
    private static int ioApicCount;
    private static int[] cpuApicIds;
    private static int[] cpuEnabled;        // 1 enabled; 2 disabled but online-capable (not used now)
    private static int dupCpus;             // entries naming an APIC ID already listed (dropped)
    private static int capableCpus;         // disabled but online-capable entries
    private static int[] ioApicIds;
    private static int[] ioApicAddrs;
    private static int[] ioApicGsiBases;
    private static int[] isaGsi;            // [isa irq] its GSI (identity unless overridden)
    private static int[] isaFlags;          // [isa irq] the override's INTI flags (0 = ISA default)
    private static int overrideCount;
    private static int ready;
    private static int pmTimerPort;         // the ACPI PM timer (FADT), 0 = none
    private static int pmTimerBits;
    private static long mcfgBase;           // the ECAM window of PCI segment 0 (MCFG): the address of bus 0, 0 = none
    private static int mcfgStart;           // its first / last bus
    private static int mcfgEnd;

    public static long GetMcfgBase() { return mcfgBase; }
    public static int GetMcfgStartBus() { return mcfgStart; }
    public static int GetMcfgEndBus() { return mcfgEnd; }

    /// <summary>The GSI ISA IRQ irq (0-15) is wired to: identity, unless the
    /// MADT overrides it (QEMU/PCs: IRQ0, the PIT, is GSI 2).</summary>
    public static int GetIsaGsi(int irq)
    {
        if (isaGsi == null || irq < 0 || irq >= 16)
            return irq;
        return isaGsi[irq];
    }

    /// <summary>The INTI flags of ISA IRQ irq's override, 0 = none (ISA:
    /// edge-triggered, active high).</summary>
    public static int GetIsaFlags(int irq)
    {
        if (isaFlags == null || irq < 0 || irq >= 16)
            return 0;
        return isaFlags[irq];
    }

    public static int GetOverrideCount()
    {
        return overrideCount;
    }

    public static int IsReady()
    {
        return ready;
    }
    public static int GetCpuCount()
    {
        return cpuCount;
    }
    public static int GetIoApicCount()
    {
        return ioApicCount;
    }

    /// <summary>Local APIC MMIO (zero-extended long; often 0xFEE00000).</summary>
    public static long GetLocalApicAddress()
    {
        return U32ToPhys(localApicAddress);
    }

    public static int GetCpuApicId(int i)
    {
        if (i < 0 || i >= cpuCount)
            return -1;
        return cpuApicIds[i];
    }

    /// <summary>IO APIC MMIO (zero-extended long). No long[] load.</summary>
    public static long GetIoApicAddress(int i)
    {
        if (i < 0 || i >= ioApicCount)
            return 0;
        int bits = ioApicAddrs[i];
        return U32ToPhys(bits);
    }

    public static int GetIoApicGsiBase(int i)
    {
        if (i < 0 || i >= ioApicCount)
            return 0;
        return ioApicGsiBases[i];
    }

    private static long U32ToPhys(int v)
    {
        long lo = v & 0xFFFF;
        long hi = (v >> 16) & 0xFFFF;
        return lo | (hi << 16);
    }

    private static int Phys32Or0(int lo, int hi)
    {
        if (hi != 0 || lo == 0) 
            return 0;

        return lo;
    }

    // a MADT processor entry (type 0 or 9): flags bit 0 enabled, bit 1 online
    // capable (a CPU the firmware left off that may be started - recorded, not
    // used now); a CPU listed twice (type 0 and type 9 for one APIC ID) once;
    // neither flag: not present
    private static void AddCpu(int apicId, int flags)
    {
        int state = 0;
        if ((flags & 1) != 0)
            state = 1;
        else if ((flags & 2) != 0)
            state = 2;
        if (state == 0)
            return;
        int i = 0;
        while (i < cpuCount)
        {
            if (cpuApicIds[i] == apicId)
            {
                dupCpus = dupCpus + 1;
                return;
            }
            i = i + 1;
        }
        if (cpuCount >= MaxCpus)
            return;
        cpuApicIds[cpuCount] = apicId;
        cpuEnabled[cpuCount] = state;
        if (state == 2)
            capableCpus = capableCpus + 1;
        cpuCount = cpuCount + 1;
    }

    /// <summary>1 enabled, 2 disabled but online-capable (not started now), 0 none.</summary>
    public static int GetCpuEnabled(int i)
    {
        if (i < 0 || i >= cpuCount)
            return 0;
        return cpuEnabled[i];
    }

    public static int GetDuplicateCpus() { return dupCpus; }
    public static int GetOnlineCapableCpus() { return capableCpus; }

    public static void Initialize()
    {
        ready = 0;
        rsdpAddr = 0;
        madtAddr = 0;
        madtLength = 0;
        localApicAddress = 0;
        cpuCount = 0;
        ioApicCount = 0;
        cpuApicIds = new int[MaxCpus];
        cpuEnabled = new int[MaxCpus];
        ioApicIds = new int[MaxIoApics];
        ioApicAddrs = new int[MaxIoApics];
        ioApicGsiBases = new int[MaxIoApics];
        isaGsi = new int[16];
        isaFlags = new int[16];
        overrideCount = 0;
        dupCpus = 0;
        capableCpus = 0;
        pmTimerPort = 0;
        pmTimerBits = 0;
        mcfgBase = 0;
        mcfgStart = 0;
        mcfgEnd = 0;
        int i = 0;
        while (i < 16)
        {
            isaGsi[i] = i;
            i = i + 1;
        }

        rsdpAddr = FindRsdp();
        if (rsdpAddr == 0)
        {
            Terminal.WriteLine("ACPI: RSDP not found");
            return;
        }
        Terminal.Write("ACPI: RSDP @ ");
        Terminal.Write("0x{0:x8}", (uint)rsdpAddr);
        Terminal.WriteLine();

        if (ParseRsdpFindMadt() == 0)
        {
            Terminal.WriteLine("ACPI: MADT not found");
            return;
        }

        ParseMadt();
        ready = 1;

        Terminal.Write("ACPI: MADT @ ");
        Terminal.Write("0x{0:x8}", (uint)madtAddr);
        Terminal.Write("  LocalAPIC=");
        Terminal.Write("0x{0:x8}", (uint)localApicAddress);
        Terminal.Write("  CPUs=");
        Terminal.Write(cpuCount);
        Terminal.Write("  IOAPICs=");
        Terminal.Write(ioApicCount);
        Terminal.Write("  overrides=");
        Terminal.WriteLine(overrideCount);
    }

    // The RSDP: the loader's copy (Multiboot2 tag 15 / 14 - the firmware hands
    // it over in its configuration table), checked as the
    // ACPI specification says. Magnos is UEFI only: the BIOS
    // areas (the EBDA's first KB, 0xE0000 - 0xFFFFF) are not scanned -
    // a UEFI machine need not have an RSDP there.
    /// <summary>Where the RSDP came from: 1 the loader's copy, 0 none
    /// (SVC_BOOTINFO; 2 was the BIOS areas).</summary>
    public static int RsdpFrom;

    private static int FindRsdp()
    {
        int copy = Multiboot.RsdpCopy;
        if (copy != 0 && ValidRsdp(copy) != 0)
        {
            RsdpFrom = 1;
            return copy;
        }
        RsdpFrom = 0;
        return 0;
    }

    // 1 if an RSDP is at p: its signature, the 20-byte checksum, and (ACPI 2.0+)
    // the extended one over its length
    private static int ValidRsdp(int p)
    {
        if (Memory.ReadU32(p) != SigRSDP_lo || Memory.ReadU32(p + 4) != SigRSDP_hi || Checksum(p, 20) != 0)
            return 0;
        if (Memory.ReadU8(p + 15) < 2)
            return 1;
        int len = Memory.ReadU32(p + 20);
        return len >= 36 && len <= 4096 && Checksum(p, len) == 0 ? 1 : 0;
    }

    private static int Checksum(int addr, int len)
    {
        int sum = 0;
        int i = 0;
        while (i < len)
        {
            sum = sum + (Memory.ReadU32(U32ToPhys(addr + (i & -4))) >> ((i & 3) * 8) & 0xFF);
            i = i + 1;
        }
        return sum & 0xFF;
    }

    private static int ParseRsdpFindMadt()
    {
        int rev = Memory.ReadU32(U32ToPhys(rsdpAddr + 15)) & 0xFF;
        int rsdt = 0;
        int xsdt = 0;

        if (rev >= 2)
        {
            int lo = Memory.ReadU32(U32ToPhys(rsdpAddr + 24));
            int hi = Memory.ReadU32(U32ToPhys(rsdpAddr + 28));
            xsdt = Phys32Or0(lo, hi);
        }

        rsdt = Memory.ReadU32(U32ToPhys(rsdpAddr + 16));

        if (xsdt != 0)
        {
            if (FindMadtInRoot(xsdt, 1) != 0)
                return 1;
        }
        if (rsdt != 0)
        {
            if (FindMadtInRoot(rsdt, 0) != 0)
                return 1;
        }
        return 0;
    }

    private static int FindMadtInRoot(int root, int isXsdt)
    {
        long rootL = U32ToPhys(root);
        int sig = Memory.ReadU32(rootL);
        if (isXsdt != 0)
        {
            if (sig != SigXSDT)
                return 0;
        }
        else
        {
            if (sig != SigRSDT)
                return 0;
        }

        int len = Memory.ReadU32(rootL + 4);
        if (len < 36 || len > 0x10000)
            return 0;
        if (Checksum(root, len) != 0)
            return 0;

        int entrySize = isXsdt != 0 ? 8 : 4;
        int p = root + 36;
        int end = root + len;
        int guard = 0;

        while (p + entrySize <= end && guard < 256)
        {
            guard = guard + 1;
            int tbl;
            if (isXsdt != 0)
            {
                int lo = Memory.ReadU32(U32ToPhys(p));
                int hi = Memory.ReadU32(U32ToPhys(p + 4));
                tbl = Phys32Or0(lo, hi);
            }
            else
            {
                tbl = Memory.ReadU32(U32ToPhys(p));
            }

            if (tbl != 0)
            {
                long tblL = U32ToPhys(tbl);
                int tsig = Memory.ReadU32(tblL);
                if (tsig == SigMADT)
                {
                    int tlen = Memory.ReadU32(tblL + 4);
                    if (tlen >= 44 && tlen < 0x10000 && Checksum(tbl, tlen) == 0)
                    {
                        madtAddr = tbl;
                        madtLength = tlen;
                    }
                }
                else if (tsig == SigFADT)
                    ParseFadt(tbl);
                else if (tsig == SigMCFG)
                    ParseMcfg(tbl);
            }
            p = p + entrySize;
        }
        if (madtAddr != 0)
            return 1;
        return 0;
    }

    // the MCFG (PCI Firmware Specification): one 16-byte entry per ECAM
    // window from offset 44 - base (the address of bus 0 of the segment),
    // segment, first and last bus. The one of segment 0 is used.
    private static void ParseMcfg(int tbl)
    {
        long t = U32ToPhys(tbl);
        int tlen = Memory.ReadU32(t + 4);
        if (tlen < 60 || tlen >= 0x10000 || Checksum(tbl, tlen) != 0)
            return;
        int off = 44;
        while (off + 16 <= tlen && mcfgBase == 0)
        {
            long b = U32ToPhys(Memory.ReadU32(t + off)) | (U32ToPhys(Memory.ReadU32(t + off + 4)) << 32);
            int w = Memory.ReadU32(t + off + 8);
            if ((w & 0xFFFF) == 0 && b > 0)
            {
                mcfgBase = b;
                mcfgStart = (w >> 16) & 0xFF;
                mcfgEnd = (w >> 24) & 0xFF;
            }
            off = off + 16;
        }
    }

    // the FADT ("FACP"): the ACPI PM timer - a 3.579545 MHz counter, 24 or
    // 32 bits (flags bit 8), in I/O space: PM_TMR_BLK (offset 76), or from
    // ACPI 2.0 X_PM_TMR_BLK (a GAS at 208: space 1 = I/O, address at 212)
    private static void ParseFadt(int tbl)
    {
        long t = U32ToPhys(tbl);
        int tlen = Memory.ReadU32(t + 4);
        if (tlen < 116 || tlen >= 0x10000 || Checksum(tbl, tlen) != 0)
            return;
        int port = Memory.ReadU32(t + 76);
        if (port == 0 && tlen >= 220 && (Memory.ReadU32(t + 208) & 0xFF) == 1)
            port = Memory.ReadU32(t + 212);
        if (port <= 0 || port > 0xFFFF)
            return;
        pmTimerPort = port;
        pmTimerBits = 24;
        if ((Memory.ReadU32(t + 112) & 0x100) != 0)
            pmTimerBits = 32;
    }

    /// <summary>The ACPI PM timer's I/O port, 0 if there is none (Clock's reference).</summary>
    public static int GetPmTimerPort() { return pmTimerPort; }

    /// <summary>Its width: 24 or 32 bits.</summary>
    public static int GetPmTimerBits() { return pmTimerBits; }

    private static void ParseMadt()
    {
        long base_ = U32ToPhys(madtAddr);
        localApicAddress = Memory.ReadU32(base_ + 36);

        int p = madtAddr + 44;
        int end = madtAddr + madtLength;
        int guard = 0;

        while (p + 2 <= end && guard < 512)
        {
            guard = guard + 1;
            int hdr = Memory.ReadU32(U32ToPhys(p));
            int typ = hdr & 0xFF;
            int elen = (hdr >> 8) & 0xFF;
            if (elen < 2)
                break;
            if (p + elen > end)
                break;

            if (typ == MadtLocalApic && elen >= 8)
            {
                int word = Memory.ReadU32(U32ToPhys(p + 2));
                AddCpu((word >> 8) & 0xFF, Memory.ReadU32(U32ToPhys(p + 4)));
            }
            else if (typ == MadtLocalX2Apic && elen >= 16)
                AddCpu(Memory.ReadU32(U32ToPhys(p + 4)), Memory.ReadU32(U32ToPhys(p + 8)));
            else if (typ == MadtIoApic && elen >= 12)
            {
                if (ioApicCount < MaxIoApics)
                {
                    int id = Memory.ReadU32(U32ToPhys(p + 2)) & 0xFF;
                    int addr = Memory.ReadU32(U32ToPhys(p + 4));
                    int gsi = Memory.ReadU32(U32ToPhys(p + 8));
                    ioApicIds[ioApicCount] = id;
                    ioApicAddrs[ioApicCount] = addr;
                    ioApicGsiBases[ioApicCount] = gsi;
                    ioApicCount = ioApicCount + 1;
                }
            }
            else if (typ == MadtIsaOverride && elen >= 10)
            {
                // bus (0 = ISA) at +2, source IRQ at +3, GSI at +4, flags at +8
                int w = Memory.ReadU32(U32ToPhys(p));
                int bus = (w >> 16) & 0xFF;
                int src = (w >> 24) & 0xFF;
                int gsi = Memory.ReadU32(U32ToPhys(p + 4));
                int flags = Memory.ReadU32(U32ToPhys(p + 8)) & 0xFFFF;
                if (bus == 0 && src < 16 && gsi >= 0 && gsi < 256)
                {
                    isaGsi[src] = gsi;
                    isaFlags[src] = flags;
                    overrideCount = overrideCount + 1;
                }
            }

            p = p + elen;
        }
    }
}
