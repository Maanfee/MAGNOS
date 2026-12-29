using M12.Compiler.Core;

namespace M12.Kernel;

public static class Multiboot
{
    public const int TagEnd = 0;
    public const int TagCmdLine = 1;
    public const int TagLoaderName = 2;
    public const int TagModule = 3;
    public const int TagMemMap = 6;
    public const int TagFramebuffer = 8;
    public const int TagEfi64 = 12;            // the EFI system table (64-bit)
    public const int TagAcpiOld = 14;          // a copy of the RSDP (ACPI 1.0)
    public const int TagAcpiNew = 15;          // a copy of the RSDP (ACPI 2.0+: XSDT)
    // Tags read at most: GRUB EFI added the EFI ones (system table, its memory
    // map, image handle, ...) to the modules (16) and the rest - 64 would be close;
    // the Magnos EFI loader gives fewer.
    private const int MaxTags = 256;

    // The boot framebuffer (tag 8): what the loader left the
    // screen in - a graphics mode (RGB): the UEFI GOP's (no VGA text mode,
    // no BIOS). The console is drawn there
    // (Core/TextPage.cs, Drivers/Framebuffer.cs). FbType -1 (no tag), 2 (EGA text) or 0
    // (indexed): no screen - nothing drawn, the console on COM1.
    public static int FbType;
    public static long FbAddr;
    public static int FbPitch;
    public static int FbWidth;
    public static int FbHeight;
    public static int FbBpp;
    public static int FbRedPos, FbRedSize, FbGreenPos, FbGreenSize, FbBluePos, FbBlueSize;

    // The RSDP copy the loader put in the info (tag 15, else 14), 0 none: the
    // only RSDP ACPI.FindRsdp takes (the BIOS areas are not scanned;
    // only read while ACPI.Initialize runs, right after Initialize -
    // the info is intact then).
    public static int RsdpCopy;
    // The EFI system table the loader passed (tag 12), 0 none:
    // X64/EfiRuntime.cs calls its runtime GetTime once at boot.
    public static long EfiSystemTable;
    // Who loaded the kernel (tag 2, the boot loader's name): 2 the Magnos EFI
    // loader ("Magnos ..."), 0 no tag / another (1 was GRUB - it
    // cannot start the kernel: no Multiboot2 header, no
    // 32-bit entry).
    public static int LoaderKind;
    // init + the system servers and drivers (module index = service id,
    // ProcessSvc.ModuleOf; the NVMe pair made it 9, the USB disk server 10, the
    // USB volume's pair 12, DRV/XHCI.ELF 13) + room. A module past it is not
    // kept - said at boot (it was dropped silently: DRV/NVME.ELF, module 8 of a
    // limit of 8, never ran and SRV/NVME.ELF waited for it).
    public const int MaxModules = 16;
    private static int modDropped;

    /// <summary>The FAT volume serial the loader started from: the command
    /// line's `root=XXXX-XXXX` (MAGNOS.CFG's $bootvol). SYS_SERVICE SVC_BOOTVOL;
    /// SRV/BLOCK.ELF takes the USB disk volume with it as the root.</summary>
    public static int BootVol;
    public static int BootVolKnown;

    /// <summary>The hardware clock's offset from UTC in minutes when the
    /// firmware does not give one (EFI TimeZone 2047, and the CMOS clock):
    /// the command line's `rtcoffset=<minutes>` (-1440 - 1440, MAGNOS.CFG);
    /// not given: 0 - the hardware clock keeps UTC (else
    /// an unspecified zone would be UTC with no way to say otherwise).
    /// RtcOffsetGiven 1 when the line had a valid one.</summary>
    public static int RtcOffset;
    public static int RtcOffsetGiven;
    // The memory map's entries are all read - its regions are kept in
    // arrays as long as the map (ScanMemMapTag); a map longer than this is
    // refused at boot (a broken map, not one to read in part).
    public const int MaxMemMapEntries = 4096;

    // Regions the Multiboot2 memory map (mmap tag, type 6 - built by the
    // bootloader from the firmware's real E820-style map) reports as NOT
    // freely usable RAM: type != MemAvailable, e.g. reserved, ACPI
    // reclaimable/NVS, or defective. These can legitimately sit anywhere in
    // the physical range, not just below Memory.ReservedEnd.
    private const int MemAvailable = 1;

    private static int[] modPtr;
    private static int[] modSize;
    private static int modCount;

    // 64-bit physical addressing: base/length are real
    // physical addresses/lengths, now `long` (can exceed the old 1GB/4GB
    // ceiling - see Memory.MaxPhysMemSize's own comment). Wrapped in a
    // struct because this compiler's `ldelem.i8`/`stelem.i8` (direct
    // long[] element access) is unimplemented - the same struct-array
    // workaround already used by VFS's InodeRecord/OfdRecord.
    private struct ReservedRegion
    {
        public long Base;
        public long Length;
    }

    private static ReservedRegion[] resv;
    private static int resvCount;
    // the AVAILABLE regions too: Memory.Initialize reserves every gap
    // between them - an address the map does not name is not RAM (the PCI
    // hole below 4 GB, typically not listed at all)
    private static ReservedRegion[] avail;
    private static int availCount;

    public static int GetAvailRegionCount() { return availCount; }

    public static long GetAvailRegionBase(int i)
    {
        if (i < 0 || i >= availCount)
            return 0;
        return avail[i].Base;
    }

    public static long GetAvailRegionLength(int i)
    {
        if (i < 0 || i >= availCount)
            return 0;
        return avail[i].Length;
    }

    // a memory map this kernel cannot take whole: no boot (a region left out
    // would be handed out as free RAM)
    private static void Refuse(string why)
    {
        PanicScreen.Stop(why);
    }

    // room for n more regions in r (count used), the old ones kept
    private static ReservedRegion[] Room(ReservedRegion[] r, int used, int n)
    {
        if (r != null && r.Length - used >= n)
            return r;
        ReservedRegion[] g = new ReservedRegion[used + n];
        if (g == null)
            Refuse("FATAL: no memory for the memory map's regions");
        int i = 0;
        while (i < used)
        {
            g[i].Base = r[i].Base;
            g[i].Length = r[i].Length;
            i = i + 1;
        }
        return g;
    }

    // (real physical-memory-size detection): the highest byte any
    // AVAILABLE (type==MemAvailable) mmap region actually reaches, clamped
    // to Memory.MaxPhysMemSize (the architectural identity-map ceiling -
    // see that constant's own doc comment). 0 if no memmap tag was ever
    // seen (or it had no available regions at all - shouldn't happen on a
    // real machine, but Memory.Initialize() falls back safely either way).
    // Memory.cs uses this as the REAL size of physical memory to manage,
    // instead of always assuming exactly 1GB is installed - see
    // ScanMemMapTag's doc comment for the concrete failure this replaces.
    // `long` now - can exceed int range at the new 64GB ceiling.
    private static long highestAvailEnd;

    // (real installed RAM, distinct from highestAvailEnd): the SUM of every
    // AVAILABLE region's length, not the highest END address any of them
    // reaches. These differ whenever the map has more than one available
    // region with a gap between them - the standard case on real PC
    // hardware and QEMU alike, which reserve a sub-4GB window (~3-3.5GB
    // upward, size varies by machine type/version) for the PCI/MMIO
    // address space and relocate whatever RAM would have landed there to
    // start at 4GB instead. E.g. `-m 6G` on a machine with a 1GB-wide hole
    // below 4GB typically reports available regions [0, ~3GB) and
    // [4GB, 7GB) - highestAvailEnd is 7GB (the hole's own address range
    // counted as if it were real, trackable memory - needed anyway, to
    // size the frame bitmap far enough to cover and then correctly mark
    // that hole reserved), but the actual INSTALLED ram is still exactly
    // the requested 6GB, i.e. the SUM (3GB + 3GB), not the max end.
    // Memory.cs exposes this sum (not highestAvailEnd/PhysMemSize) as
    // "total RAM" to userspace (Sys.MemTotal / the `info` command) - using
    // the ceiling there was the exact bug that made a 6GB VM report 7GB.
    private static long totalAvailBytes;

    // the highest byte any available region below 4 GB reaches
    private static long lowAvailEnd;

    /// <summary>Where RAM below 4 GB ends (PciConfig: what is above it, up to
    /// 4 GB, is no RAM).</summary>
    public static long GetLowAvailableEnd()
    {
        return lowAvailEnd;
    }

    public static long GetHighestAvailableEnd()
    {
        return highestAvailEnd;
    }

    public static long GetTotalAvailableBytes()
    {
        return totalAvailBytes;
    }

    public static int GetModulePtr()
    {
        return GetModulePtrAt(0);
    }

    public static int GetModuleSize()
    {
        return GetModuleSizeAt(0);
    }

    public static int HasModule()
    {
        return modCount > 0 ? 1 : 0;
    }

    public static int GetModuleCount()
    {
        return modCount;
    }

    public static int GetModulePtrAt(int i)
    {
        if (i < 0 || i >= modCount)
            return 0;
        return modPtr[i];
    }

    public static int GetModuleSizeAt(int i)
    {
        if (i < 0 || i >= modCount) return 0;
        return modSize[i];
    }

    /// <summary>
    /// Non-available regions from the real Multiboot2 memory map (firmware/
    /// E820-derived): reserved, ACPI reclaimable/NVS, defective RAM, etc.
    /// Memory.Initialize() must reserve these on top of its flat low-memory
    /// cutoff - they are not guaranteed to fall below it.
    /// </summary>
    public static int GetReservedRegionCount()
    {
        return resvCount;
    }

    public static long GetReservedRegionBase(int i)
    {
        if (i < 0 || i >= resvCount)
            return 0;
        return resv[i].Base;
    }

    public static long GetReservedRegionLength(int i)
    {
        if (i < 0 || i >= resvCount)
            return 0;
        return resv[i].Length;
    }

    /// <summary>1 when [addr, addr + len) lies whole in one region the memory
    /// map lists as not available RAM (reserved, ACPI, firmware runtime ...).</summary>
    public static int InReserved(long addr, long len)
    {
        if (addr < 0 || len <= 0)
            return 0;
        int i = 0;
        while (i < resvCount)
        {
            if (addr >= resv[i].Base && addr + len <= resv[i].Base + resv[i].Length)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    [Native(TargetArchitecture.X64, "m12_Multiboot_GetInfoPtr")]
    public static extern int GetInfoPtr();

    public static void Initialize()
    {
        modCount = 0;
        modPtr = new int[MaxModules];
        modSize = new int[MaxModules];
        resvCount = 0;
        resv = null;
        availCount = 0;
        avail = null;
        highestAvailEnd = 0;
        lowAvailEnd = 0;
        totalAvailBytes = 0;
        int info = GetInfoPtr();
        if (info == 0)
        {
            Terminal.WriteLine("MB2: info ptr 0");
            return;
        }
        int total = Memory.ReadU32(info);
        if (total < 16 || total > 0x200000)
        {
            Terminal.WriteLine("MB2: bad total");
            return;
        }
        Terminal.WriteLine("MB2: scanning tags");
        RsdpCopy = 0;
        EfiSystemTable = 0;
        int rsdpOld = 0;
        int p = info + 8;
        int end = info + total;
        int guard = 0;
        while (p + 8 <= end && guard < MaxTags)
        {
            guard = guard + 1;
            int typ = Memory.ReadU32(p);
            int sz = Memory.ReadU32(p + 4);
            if (sz < 8) break;
            if (typ == TagEnd) break;
            if (typ == TagModule && sz >= 16 && modCount >= MaxModules)
                modDropped = modDropped + 1;
            else if (typ == TagModule && sz >= 16 && modCount < MaxModules)
            {
                int modStart = Memory.ReadU32(p + 8);
                int modEnd = Memory.ReadU32(p + 12);
                // module addresses are kept as ints (here, ModuleSum, CreateFromElf):
                // 2 GiB or above would turn negative. The loader allocates them
                // below 2 GiB (os/M12.Boot Loader.BootLimit); one that
                // is not stops the boot - dropping it would shift every later
                // module's service id. The end is exclusive: one ending exactly at
                // 2 GiB (0x80000000) is refused too - the loader keeps every end
                // at most 0x7FFFF000 (BOOT_LIMIT one page short, ModuleFits).
                if (modStart < 0 || modEnd < 0)
                    Refuse("FATAL: a boot module at or ending past 2 GiB (the kernel keeps its addresses as 32-bit signed ints)");
                if (modEnd > modStart && (modEnd - modStart) >= 64)
                {
                    modPtr[modCount] = modStart;
                    modSize[modCount] = modEnd - modStart;
                    modCount = modCount + 1;
                }
            }
            else if (typ == TagMemMap && sz >= 16)
            {
                ScanMemMapTag(p, sz);
            }
            else if (typ == TagCmdLine && sz > 8)
            {
                ScanCmdLine(p + 8, sz - 8);
                ScanRtcOffset(p + 8, sz - 8);
            }
            else if (typ == TagAcpiNew && sz >= 8 + 36)
                RsdpCopy = p + 8;
            else if (typ == TagAcpiOld && sz >= 8 + 20)
                rsdpOld = p + 8;
            else if (typ == TagLoaderName && sz >= 8 + 6)
            {
                if (Memory.ReadU8(p + 8) == 77 && Memory.ReadU8(p + 9) == 97 && Memory.ReadU8(p + 10) == 103
                    && Memory.ReadU8(p + 11) == 110 && Memory.ReadU8(p + 12) == 111 && Memory.ReadU8(p + 13) == 115)
                    LoaderKind = 2;                                  // "Magnos"
            }
            else if (typ == TagEfi64 && sz >= 16)
                EfiSystemTable = (long)(uint)Memory.ReadU32(p + 8) | ((long)(uint)Memory.ReadU32(p + 12) << 32);
            int adv = (sz + 7) & -8;
            if (adv < 8) break;
            p = p + adv;
        }
        if (RsdpCopy == 0)
            RsdpCopy = rsdpOld;
        // each module's checksum now, untouched (SVC_BOOTINFO: ModulesChanged)
        modSum = new int[MaxModules];
        int mi = 0;
        while (mi < modCount)
        {
            modSum[mi] = ModuleSum(mi);
            mi = mi + 1;
        }
        if (modCount > 0)
        {
            Terminal.WriteLine("MB2: user module found");
            if (modCount > 1)
                Terminal.WriteLine("MB2: extra modules present");
            if (modDropped > 0)
            {
                Terminal.Write("MB2: WARNING - modules past the first ");
                Terminal.Write(MaxModules);
                Terminal.Write(" not kept: ");
                Terminal.Write(modDropped);
                Terminal.WriteLine();
            }
        }
        else
            Terminal.WriteLine("MB2: no user module");
        Terminal.Write("MB2: non-available mmap regions=");
        Terminal.Write(resvCount);
        Terminal.WriteLine();
        Terminal.Write("MB2: highest available byte=");
        Terminal.WriteLine(highestAvailEnd);
    }

    /// <summary>
    /// Every module that overlaps [lo, hi) copied to frames of its own (below
    /// 2 GB: a module's address is an int) - Kernel.Init, once the frame
    /// allocator runs, before anything reads a module: the AP trampoline's
    /// page (AP_TRAMP_BASE). A UEFI loader puts modules wherever the firmware
    /// has free memory - under OVMF GRUB EFI put one at 0x2000 - 0x37B00,
    /// across 0x8000, and SMP.StartAps would have written the trampoline into
    /// it (the Magnos EFI loader allocates from the top,
    /// checked here all the same). The old
    /// copy stays reserved (low memory). The modules moved, or -1 when one
    /// could not be (no memory: refused - the kernel would corrupt it).
    /// </summary>
    public static int ModulesMoved;
    private static int[] modSum;      // each module's checksum when the boot info was read

    // a module's bytes summed (FNV-1a over its dwords, then the tail bytes)
    private static int ModuleSum(int i)
    {
        int p = modPtr[i];
        int n = modSize[i];
        int h = unchecked((int)2166136261);
        int k = 0;
        while (k + 4 <= n)
        {
            h = (h ^ Memory.ReadU32(p + k)) * 16777619;
            k = k + 4;
        }
        while (k < n)
        {
            h = (h ^ Memory.ReadU8(p + k)) * 16777619;
            k = k + 1;
        }
        return h;
    }

    /// <summary>The modules whose bytes differ now from when the boot info
    /// was read (SVC_BOOTINFO: e.g. the AP trampoline written into one). Read
    /// through the kernel's own page tables: the call runs in the caller's, and
    /// a module may lie inside its user windows (a real computer's
    /// firmware put one at 764 MB - `test bootinfo` stopped the kernel).</summary>
    public static int ModulesChanged()
    {
        long was = Process.EnterKernelTables();
        int n = 0;
        int i = 0;
        while (i < modCount && modSum != null)
        {
            if (ModuleSum(i) != modSum[i])
                n = n + 1;
            i = i + 1;
        }
        Process.LeaveKernelTables(was);
        return n;
    }

    public static int MoveModulesOff(long lo, long hi)
    {
        int moved = 0;
        int i = 0;
        while (i < modCount)
        {
            long b = (long)(uint)modPtr[i];
            long e = b + (uint)modSize[i];
            if (b < hi && lo < e)
            {
                int frames = (int)((modSize[i] + (long)Memory.FrameSize - 1) / Memory.FrameSize);
                long dst = Memory.AllocContiguous(frames, 1, 0x80000000L);
                if (dst <= 0)
                    Refuse("FATAL: no memory to move a boot module off the AP trampoline's page");
                Memory.Copy(dst, b, modSize[i]);
                Terminal.Write("MB2: module ");
                Terminal.Write(i);
                Terminal.Write(" moved off a page the kernel uses, to ");
                Terminal.WriteHex(dst);
                Terminal.WriteLine();
                modPtr[i] = (int)dst;
                moved = moved + 1;
                ModulesMoved = ModulesMoved + 1;
            }
            i = i + 1;
        }
        return moved;
    }

    /// <summary>
    /// The framebuffer tag (8) only - TextPage.Initialize, first thing at boot,
    /// before Initialize (nothing allocated, nothing printed: the screen is
    /// what this decides). Layout: addr u64 (+8), pitch (+16), width (+20),
    /// height (+24), bpp u8 (+28), type u8 (+29); type 1 (RGB): red position
    /// and mask size, green, blue - u8 each from +32.
    /// </summary>
    public static void ScanFramebuffer()
    {
        FbType = -1;
        int info = GetInfoPtr();
        if (info == 0)
            return;
        int total = Memory.ReadU32(info);
        if (total < 16 || total > 0x200000)
            return;
        int p = info + 8;
        int end = info + total;
        int guard = 0;
        while (p + 8 <= end && guard < MaxTags)
        {
            guard = guard + 1;
            int typ = Memory.ReadU32(p);
            int sz = Memory.ReadU32(p + 4);
            if (sz < 8 || typ == TagEnd)
                return;
            if (typ == TagFramebuffer && sz >= 31)
            {
                FbAddr = (long)(uint)Memory.ReadU32(p + 8) | ((long)(uint)Memory.ReadU32(p + 12) << 32);
                FbPitch = Memory.ReadU32(p + 16);
                FbWidth = Memory.ReadU32(p + 20);
                FbHeight = Memory.ReadU32(p + 24);
                FbBpp = Memory.ReadU8(p + 28);
                FbType = Memory.ReadU8(p + 29);
                if (FbType == 1 && sz >= 38)
                {
                    FbRedPos = Memory.ReadU8(p + 32);
                    FbRedSize = Memory.ReadU8(p + 33);
                    FbGreenPos = Memory.ReadU8(p + 34);
                    FbGreenSize = Memory.ReadU8(p + 35);
                    FbBluePos = Memory.ReadU8(p + 36);
                    FbBlueSize = Memory.ReadU8(p + 37);
                }
                return;
            }
            p = p + ((sz + 7) & -8);
        }
    }

    /// <summary>
    /// Parse one mmap tag's entries (base_addr:8, length:8, type:4,
    /// reserved:4 each, per entry_size) - records every non-available
    /// region that overlaps [0, Memory.MaxPhysMemSize), AND tracks
    /// the highest byte any AVAILABLE region reaches (highestAvailEnd).
    ///
    /// (real physical-memory-size detection): this now uses
    /// Memory.MaxPhysMemSize (a true compile-time constant, the
    /// architectural 1GB identity-map ceiling) instead of Memory.PhysMemSize
    /// for its own clamping - PhysMemSize is no longer a constant, it's now
    /// COMPUTED from highestAvailEnd by Memory.Initialize(), which runs
    /// after this scan finishes. Using PhysMemSize here would be reading a
    /// value this exact scan is responsible for producing, before it's
    /// been set.
    ///
    /// Before this, Memory.cs always assumed exactly 1GB of physical RAM
    /// was installed (PhysMemSize was a hardcoded constant) - a machine
    /// actually booted with less (128MB/256MB/512MB, all plausible QEMU
    /// configurations) would have the allocator treat every frame between
    /// its real installed RAM and the assumed 1GB as free, since nothing
    /// marks that phantom range "used" (the reserved-region logic only
    /// marks ranges the map EXPLICITLY calls out as non-available - an
    /// address range the map simply never mentions, because no RAM exists
    /// there, was never touched either way). AllocFrame could then hand out
    /// a physical address that isn't backed by real RAM at all.
    ///
    /// 64-bit physical addressing: base_lo/len_lo used to
    /// come back from ReadU32 as raw 32-bit patterns stored in a signed
    /// int with no way to combine them with a high dword, so any real
    /// address >= 2GB (base_hi == 0 but base_lo >= 0x80000000 - e.g. the
    /// local APIC at 0xFEE00000, almost always present in a real map)
    /// read back NEGATIVE - memory maps virtually always contain at least
    /// one such entry. That's fixed at the source now: baseAddr/len below
    /// are combined into real non-negative `long` values via zero-
    /// extension, so ordinary signed comparisons against them (and
    /// against Memory.MaxPhysMemSize) are always correct - no more
    /// separate "baseLo >= 0" guard needed. An entry outside
    /// [0, MaxPhysMemSize) is still skipped outright (never clamped into
    /// range - clamping a bad/out-of-range base toward 0 is exactly what
    /// used to reserve the *entire* [0, PhysMemSize) window and zero out
    /// FreeCount, the original boot failure this whole check exists for).
    /// </summary>
    // 64-bit physical addressing: base_hi/len_hi are no
    // longer rejected/clamped away - they're combined with their lo dword
    // into a real `long` via the same zero-extend idiom already proven
    // for FAT32 file sizes ((long)(uint)lo | ((long)(uint)hi << 32)),
    // since a real E820 entry at or beyond 4GB is now something this
    // kernel can actually track (up to the new Memory.MaxPhysMemSize
    // ceiling), not just an out-of-range value to discard.
    // `root=XXXX-XXXX` in the command line (len bytes at s, 0-terminated):
    // eight hex digits, the dash between them - anything else names nothing
    private static void ScanCmdLine(int s, int len)
    {
        int i = 0;
        while (i + 14 <= len)
        {
            if ((i == 0 || Memory.ReadU8(s + i - 1) == 32) && Memory.ReadU8(s + i) == 114 && Memory.ReadU8(s + i + 1) == 111
                && Memory.ReadU8(s + i + 2) == 111 && Memory.ReadU8(s + i + 3) == 116 && Memory.ReadU8(s + i + 4) == 61)
            {
                int v = 0;
                int n = 0;
                int j = i + 5;
                int ok = 1;
                while (j < i + 14)
                {
                    int c = Memory.ReadU8(s + j);
                    int d = -1;
                    if (c >= 48 && c <= 57)
                        d = c - 48;
                    else if (c >= 65 && c <= 70)
                        d = c - 55;
                    else if (c >= 97 && c <= 102)
                        d = c - 87;
                    if (j == i + 9)
                    {
                        if (c != 45)
                            ok = 0;
                    }
                    else if (d < 0)
                        ok = 0;
                    else
                    {
                        v = (v << 4) | d;
                        n = n + 1;
                    }
                    j = j + 1;
                }
                int after = i + 14 < len ? Memory.ReadU8(s + i + 14) : 0;
                if (ok != 0 && n == 8 && (after == 0 || after == 32))
                {
                    BootVol = v;
                    BootVolKnown = 1;
                    Terminal.Write("MB2: boot volume serial ");
                    Terminal.WriteHex(v);
                    Terminal.WriteLine();
                }
                return;
            }
            i = i + 1;
        }
    }

    // `rtcoffset=<minutes>` in the command line: an optional sign, 1 - 4
    // digits, -1440 - 1440 (RtcOffset); anything else is said and ignored
    private static void ScanRtcOffset(int s, int len)
    {
        int i = 0;
        while (i + 11 <= len)
        {
            if ((i == 0 || Memory.ReadU8(s + i - 1) == 32) && Memory.ReadU8(s + i) == 114 && Memory.ReadU8(s + i + 1) == 116
                && Memory.ReadU8(s + i + 2) == 99 && Memory.ReadU8(s + i + 3) == 111 && Memory.ReadU8(s + i + 4) == 102
                && Memory.ReadU8(s + i + 5) == 102 && Memory.ReadU8(s + i + 6) == 115 && Memory.ReadU8(s + i + 7) == 101
                && Memory.ReadU8(s + i + 8) == 116 && Memory.ReadU8(s + i + 9) == 61)      // "rtcoffset="
            {
                int j = i + 10;
                int neg = 0;
                int c = Memory.ReadU8(s + j);
                if (c == 45 || c == 43)                                      // '-' '+'
                {
                    if (c == 45)
                        neg = 1;
                    j = j + 1;
                }
                int v = 0;
                int digits = 0;
                while (j < len && digits < 5)
                {
                    c = Memory.ReadU8(s + j);
                    if (c < 48 || c > 57)
                        break;
                    v = v * 10 + (c - 48);
                    digits = digits + 1;
                    j = j + 1;
                }
                int after = j < len ? Memory.ReadU8(s + j) : 0;
                if (neg != 0)
                    v = -v;
                if (digits >= 1 && digits <= 4 && (after == 0 || after == 32) && v >= -1440 && v <= 1440)
                {
                    RtcOffset = v;
                    RtcOffsetGiven = 1;
                    Terminal.Write("MB2: rtcoffset ");
                    Terminal.Write(v);
                    Terminal.WriteLine(" minutes (the hardware clock's offset from UTC when the firmware gives none)");
                }
                else
                    Terminal.WriteLine("MB2: rtcoffset= not -1440 .. 1440 minutes - ignored (the hardware clock taken as UTC)");
                return;
            }
            i = i + 1;
        }
    }

    private static void ScanMemMapTag(int p, int sz)
    {
        int entrySize = Memory.ReadU32(p + 8);
        if (entrySize < 24)
            return;
        int entriesEnd = p + sz;
        int n = (sz - 16) / entrySize;
        if (n <= 0)
            return;
        // Every entry is read and every region kept: the arrays are as long
        // as the map. A cap (32 regions, 128 entries before) dropped the rest
        // without a word - a reserved region dropped is RAM to the allocator.
        if (n > MaxMemMapEntries)
            Refuse("FATAL: the memory map has more entries than this kernel reads - refusing to boot");
        resv = Room(resv, resvCount, n);
        avail = Room(avail, availCount, n);
        int e = p + 16;
        int k = 0;
        while (k < n && e + entrySize <= entriesEnd)
        {
            k = k + 1;
            int baseLo = Memory.ReadU32(e);
            int baseHi = Memory.ReadU32(e + 4);
            int lenLo = Memory.ReadU32(e + 8);
            int lenHi = Memory.ReadU32(e + 12);
            int regionType = Memory.ReadU32(e + 16);
            long baseAddr = (long)(uint)baseLo | ((long)(uint)baseHi << 32);
            long len = (long)(uint)lenLo | ((long)(uint)lenHi << 32);
            if (baseAddr >= 0 && baseAddr < Memory.MaxPhysMemSize)
            {
                long remaining = Memory.MaxPhysMemSize - baseAddr;
                if (len > remaining)
                    len = remaining;
                if (len > 0)
                {
                    if (regionType == MemAvailable)
                    {
                        long availEnd = baseAddr + len;
                        if (availEnd > highestAvailEnd)
                            highestAvailEnd = availEnd;
                        if (availEnd <= 0x100000000L && availEnd > lowAvailEnd)
                            lowAvailEnd = availEnd;
                        totalAvailBytes = totalAvailBytes + len;
                        avail[availCount].Base = baseAddr;
                        avail[availCount].Length = len;
                        availCount = availCount + 1;
                    }
                    else
                    {
                        resv[resvCount].Base = baseAddr;
                        resv[resvCount].Length = len;
                        resvCount = resvCount + 1;
                    }
                }
            }
            e = e + entrySize;
        }
    }
}
