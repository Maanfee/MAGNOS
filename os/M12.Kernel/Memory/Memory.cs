using M12.Compiler.Core;
using X64 = M12.Arch.Common.X64;

namespace M12.Kernel;

/// <summary>
/// Bitmap physical frame allocator.
/// Each frame = 4KB. The actual managed size () is computed from the
/// Multiboot memory map in Initialize() - not always assumed to be exactly
/// 1GB - its ceiling is MaxPhysMemSize (the boot identity-map architectural
/// limit), not the actual installed size. Bit 1 = free, bit 0 = used.
/// </summary>
public static class Memory
{
    // Access to identity-mapped memory (virt == phys for the first 64GB -
    // it used to be 1GB, see MaxPhysMemSize)
    //
    // 64-bit physical addressing: addr is now `long` for
    // every primitive except Invlpg - it's a real physical address, which
    // can exceed the old 1GB/4GB ceiling now that boot.asm identity-maps
    // up to MaxPhysMemSize. The DATA value (ReadU32/WriteU32's `int
    // value`) stays 32-bit - most data this touches (VGA chars, ATA
    // sector bytes, FAT32 cluster bytes, syscall args) is genuinely
    // 32-bit; only the ADDRESS needed widening. Invlpg's addr stays `int`
    // - it invalidates a TLB entry for a VIRTUAL address, and no virtual
    // address in this kernel ever exceeds the small, fixed process/kernel
    // layout (see docs/EN/MemoryLayout.md) regardless of physical RAM size.
    [Intrinsic(TargetArchitecture.X64, "load32")]
    public static extern int ReadU32(long addr);
    [Intrinsic(TargetArchitecture.X64, "store32")]
    public static extern void WriteU32(long addr, int value);
    /// <summary>A 16 / 8-bit store (device registers: PciConfig, ECAM).</summary>
    [Intrinsic(TargetArchitecture.X64, "store16")]
    public static extern void WriteMmio16(long addr, int value);
    [Intrinsic(TargetArchitecture.X64, "store8")]
    public static extern void WriteMmio8(long addr, int value);
    [Intrinsic(TargetArchitecture.X64, "invlpg")]
    public static extern void Invlpg(long addr);
    public static void ZeroPage(long addr) { X64.RepStosq(addr, 0, 512); }
    public static void CopyPage(long src, long dst) { X64.RepMovsq(dst, src, 512); }
    /// <summary>len bytes from src to dst, identity-mapped, not overlapping.</summary>
    public static void Copy(long dst, long src, int len) { X64.RepMovsb(dst, src, (uint)len); }
    /// <summary>len zero bytes at dst.</summary>
    public static void Zero(long dst, int len) { X64.RepStosb(dst, 0, (uint)len); }
    /// <summary>Every dword of the 4KB frame at addr = value.</summary>
    public static void FillPage(long addr, int value) { X64.RepStosd(addr, value, 1024); }
    /// <summary>1 iff every dword of the 4KB frame at addr is value.</summary>
    public static int CheckPage(long addr, int value) { return X64.RepeScasd(addr, value, 1024); }

    // Reads/writes a full 64-bit value in one op - used by
    // Paging.cs/AddressSpace.cs to store a genuine 64-bit page-table
    // entry (bits 0-11 flags, 12-51 physical address, 63 = NX) instead of
    // the old lo/hi-dword-split-with-NxBitHigh hack.
    [Intrinsic(TargetArchitecture.X64, "load64")]
    public static extern long ReadU64(long addr);
    [Intrinsic(TargetArchitecture.X64, "store64")]
    public static extern void WriteU64(long addr, long value);

    /// <summary>
    /// One byte, read through an ALIGNED 32-bit load. `ReadU32(addr) & 255`
    /// looks equivalent but loads addr..addr+3: for the last bytes of a
    /// page it also reads the next page, and when that page is unmapped (a
    /// user string or buffer ending at a page boundary) the kernel takes a
    /// ring-0 page fault and halts. That pattern was in ~20 places (SYS_WRITE
    /// to stdout, rename, path lookup, mount, RamFS, Block copies) - any
    /// process could stop the kernel with a string ending at a page edge
    /// (found by test ptr: PAGE FAULT CR2 = the unmapped page). An aligned
    /// dword never crosses a page, so this only touches addr's own page.
    /// </summary>
    public static int ReadU8(long addr)
    {
        int shift = (int)(addr & 3) * 8;
        return (ReadU32(addr & -4L) >> shift) & 255;
    }

    public const int FrameSize = M12.Abi.KernelConstants.PAGE_SIZE;

    // 64-bit physical addressing: the hard architectural
    // ceiling, not the assumed size - boot.asm's page tables now identity-
    // map the first 64GB (64 PDPT entries, see Paging.IdentityMapPdptEntries -
    // the two constants must stay in sync, boot.asm can't reference this
    // one directly since it's assembled before any C# exists), so this
    // kernel can never safely manage physical memory beyond this point no
    // matter how much RAM is actually installed. This one stays a true
    // compile-time constant (Multiboot.cs needs it during its own scan,
    // before PhysMemSize below is known - see ScanMemMapTag's doc comment).
    //
    // PHYSICAL ADDRESS MODEL (docs/EN/MemoryLayout.md has the rationale):
    //     physical address width = long (a real 64-bit value now, always
    //         kept non-negative by zero-extending raw 32-bit hi/lo dwords
    //         wherever one is combined - e.g. Multiboot.ScanMemMapTag -
    //         the same idiom already proven for FAT32 file sizes; ordinary
    //         signed comparisons are always correct since no real address
    //         here ever approaches long.MaxValue)
    //     max physical address managed = MaxPhysMemSize - 1
    public const long MaxPhysMemSize = (long)M12.Abi.KernelConstants.IDENTITY_MAP_PDPT_ENTRIES << 30; // one GB per identity-mapped PDPT entry (64GB)

    // Previously these three were hardcoded consts assuming exactly
    // 1GB of RAM was always installed - a machine actually booted with
    // less (128MB/256MB/512MB, all realistic QEMU configurations) would
    // have every frame between its real installed RAM and the assumed 1GB
    // silently treated as free, since nothing marks an address range the
    // memory map never even mentions as "used". Initialize() below now
    // computes these from the REAL highest available byte the Multiboot
    // memory map reports (Multiboot.GetHighestAvailableEnd()), capped at
    // MaxPhysMemSize - so on a smaller machine, TotalFrames genuinely
    // shrinks instead of pretending memory exists that doesn't.
    //
    // PhysMemSize is `long` (a byte-granular ceiling that can now
    // exceed int range at 64GB). TotalFrames/BitmapWords stay `int` -
    // even at the full 64GB ceiling that's 16,777,216 frames / 524,288
    // bitmap words, comfortably inside int range with huge headroom.
    public static long PhysMemSize;
    public static int TotalFrames;
    public static int BitmapWords;

    // (real installed RAM, distinct from TotalFrames): TotalFrames/
    // PhysMemSize are a CEILING - the highest address any available mmap
    // region reaches, needed to size the bitmap far enough to cover (and
    // then correctly mark reserved) any sub-4GB PCI/MMIO hole real PC
    // hardware and QEMU both carve out on machines with enough RAM to hit
    // it. That ceiling is NOT the same number as how much RAM is actually
    // installed whenever such a hole exists - see Multiboot.cs's
    // totalAvailBytes doc comment for the exact mechanism (a `-m 6G` QEMU
    // VM reporting a hole-inflated ~7GB ceiling is the concrete bug this
    // field fixes). InstalledFrames is computed from the SUM of available
    // region lengths instead, and is what Sys.MemTotal()/the `info`
    // command report as "total RAM" - TotalFrames itself stays exactly
    // as before for its existing internal uses (Bitmap/RefCount bounds).
    public static int InstalledFrames;

    // Frames below this address are reserved for the kernel/boot tables.
    // Made public because Process (FreeAddressSpace) also needs this same
    // threshold to tell which frame is a page-table it allocated itself (so
    // it should free it) and which is part of the kernel/identity-map
    // structure (don't touch it). Previously Process hardcoded a
    // separate copy of this same number (0x800000) directly - if it changed
    // here, that copy would silently stay stale.
    public const int ReservedEnd = 0x800000;      // 8MB

    /// <summary>
    /// Where the frame metadata table (need bytes) goes: the lowest page from
    /// ReservedEnd up where it lies whole inside one available region of the
    /// memory map and touches no boot module and not the demand-paging page,
    /// ending below the machine-area table (the windows above it are the
    /// kernel's). Not simply ReservedEnd, or right after the
    /// modules when they reach past it: OVMF keeps ACPI NVS ranges at 8 - 9 MB, and a UEFI loader puts the
    /// modules wherever the firmware has room (near 2 GB: a table "after"
    /// them would run into the kernel-stack window). -1: no such place.
    /// No memory map (an older loader): the old rule.
    /// </summary>
    /// <summary>1 if the frame table lies whole inside one available region
    /// of the memory map and on no boot module (SVC_BOOTINFO); a map-less
    /// boot: the module check only.</summary>
    public static int FrameMetaInRam()
    {
        long b = FrameMetaBase;
        long e = b + (long)FrameMetaFrames * FrameSize;
        int na = Multiboot.GetAvailRegionCount();
        int ok = na > 0 ? 0 : 1;
        int k = 0;
        while (k < na)
        {
            long rb = Multiboot.GetAvailRegionBase(k);
            if (rb <= b && e <= rb + Multiboot.GetAvailRegionLength(k))
                ok = 1;
            k = k + 1;
        }
        int i = 0;
        while (i < Multiboot.GetModuleCount())
        {
            long mb = (long)(uint)Multiboot.GetModulePtrAt(i);
            if (mb < e && b < mb + (uint)Multiboot.GetModuleSizeAt(i))
                ok = 0;
            i = i + 1;
        }
        return ok;
    }

    private static long FrameMetaPlace(long need)
    {
        long b = ReservedEnd;
        int nMod = Multiboot.GetModuleCount();
        int na = Multiboot.GetAvailRegionCount();
        int guard = 0;
        while (guard < 4096)
        {
            guard = guard + 1;
            long e = b + need;
            if (e > M12.Abi.KernelConstants.MACHINE_AREA_TABLE)
                return -1;
            long next = b;
            // inside one available region (else: its end, or the next region's start)
            if (na > 0)
            {
                int inside = 0;
                long nextBase = -1;
                int k = 0;
                while (k < na)
                {
                    long rb = Multiboot.GetAvailRegionBase(k);
                    long re = rb + Multiboot.GetAvailRegionLength(k);
                    if (rb <= b && b < re)
                    {
                        if (e <= re)
                            inside = 1;
                        else if (re > next)
                            next = re;
                    }
                    else if (rb > b && (nextBase < 0 || rb < nextBase))
                        nextBase = rb;
                    k = k + 1;
                }
                if (inside == 0 && next == b)
                {
                    if (nextBase < 0)
                        return -1;
                    next = nextBase;
                }
            }
            // no module in it
            int i = 0;
            while (i < nMod)
            {
                long mb = (long)(uint)Multiboot.GetModulePtrAt(i);
                long me = mb + (uint)Multiboot.GetModuleSizeAt(i);
                if (mb < e && b < me && me > next)
                    next = me;
                i = i + 1;
            }
            // not the demand-paging page (Paging.DemandPage: reserved below)
            if (Paging.DemandPage < e && b < Paging.DemandPage + FrameSize && Paging.DemandPage + FrameSize > next)
                next = Paging.DemandPage + FrameSize;
            if (next == b)
                return b;
            b = (next + FrameSize - 1) & -(long)FrameSize;
        }
        return -1;
    }

    private static int[] Bitmap;
    private static int FreeCount;
    private static int SearchHint;                 // where the next search starts

    // (real per-frame metadata): a genuine per-PHYSICAL-FRAME table - one
    // 32-bit word for every frame in [0, TotalFrames), O(1)-indexed by
    // frame number, not a search. Supersedes the old fixed-capacity
    // sparse table (64 slots originally, briefly 2048 for fork()'s COW-
    // sharing needs) which could only ever track a BOUNDED number of
    // DISTINCT shared frames and silently stopped tracking new ones once
    // full - a real, dangerous failure mode once fork()/shared-anonymous-
    // pages/MAP_SHARED are in real use (RetainFrame no-ops past capacity,
    // then a later ReleaseFrame on an untracked-but-still-shared frame
    // falls through to a hard FreeFrame while another process still has a
    // live PTE to it - cross-process corruption, not just a perf issue).
    //
    // WHY this can't just be `new int[TotalFrames]` through the ordinary
    // C# heap: the kernel's entire static heap is a fixed 1MB (HEAP_SIZE
    // in runtime.asm) - at just 1GB of RAM that's already 262,144 frames
    // x 4 bytes = 1MB, the ENTIRE heap for this one structure alone, and
    // this compiler has no exceptions, so m12_rt_alloc returning null on
    // an oversized request produces a silently-null array (the exact
    // "per-frame array scales with RAM" trap that caused a real boot-
    // blocking null-deref bug earlier in this project's history).
    //
    // So this table lives OUTSIDE the object heap entirely: a raw
    // physical-memory region reserved directly at boot (FrameMetaBase,
    // sized from the real detected TotalFrames), accessed via
    // ReadU32/WriteU32 exactly the way page tables themselves already are
    // (Paging.cs/AddressSpace.cs never represent a PTE as a C# object
    // either - it's always raw physical memory read/written directly).
    // Real RAM is spent proportionally (like the frame allocator's own
    // Bitmap already does, 1 bit/frame) instead of trying to fit a
    // RAM-proportional structure inside a fixed-size heap - the same
    // fundamental tradeoff real kernels make (e.g. Linux's per-frame
    // `struct page` array, ~64 bytes/frame, carved out of physical memory
    // at boot rather than allocated from any general kernel heap) - this
    // is just far more compact per entry, since M12 doesn't need
    // anything like Linux's LRU/slab/compound-page bookkeeping.
    //
    // Bit layout of each 32-bit word:
    //   0-23  RefCount (owners; see the ownership contract below)
    //   25    Poisoned: the frame is free and filled with FramePoison
    //   26    Reserved: permanently excluded (low memory, E820-reserved,
    //         boot modules, this table, the identity-hidden windows, and
    //         frames quarantined after a detected misuse) - set by
    //         MarkRangeUsed / Quarantine, never cleared
    //   27-31 scratch counter, used only while Verify runs
    // COW is a PTE-level state (Paging.Cow), not a frame flag: a frame is
    // "COW-shared" exactly when RefCount > 1, and Verify checks that every
    // mapping of such a frame is read-only.
    public static long FrameMetaBase;
    public static int FrameMetaFrames; // how many frames FrameMetaBase itself occupies

    private const int FM_REFCOUNT_MASK = 0xFFFFFF;
    private const int FM_QUARANTINE = 1 << 24;   // held by the quarantine (QuarantineBegin)
    private const int FM_POISONED = 1 << 25;
    private const int FM_RESERVED = 1 << 26;

    /// <summary>What every dword of a free frame holds (FreeFrameUnlocked
    /// writes it; AllocFrame checks it is still intact - anything else
    /// means a stale owner wrote to the frame after freeing it).</summary>
    public const int FramePoison = 0x0FEE0FEE;
    /// <summary>1 = poison freed frames and check the poison on allocation
    /// (a 4KB fill per free, a 4KB compare per allocation).</summary>
    public const int PoisonFrames = 1;

    private static long FrameMetaAddr(long phys)
    {
        long frame = phys / FrameSize;
        return FrameMetaBase + frame * 4;
    }

    /// <summary>
    /// Requires Multiboot.Initialize() to already have run (Kernel.Init()
    /// calls it first specifically for this) - the bootloader's own memory
    /// map and module list aren't known any other way, and neither is
    /// guaranteed to stay under ReservedEnd. Without this, AllocFrame() would
    /// happily hand out a frame overlapping a boot module still being read,
    /// or firmware-reserved/ACPI RAM the memory map explicitly excluded.
    /// </summary>
    public static void Initialize()
    {
        // (real physical-memory-size detection): derive the actual
        // managed window from the real Multiboot memory map instead of
        // always assuming exactly 1GB is installed. The two failure modes
        // are NOT symmetric, so they're no longer handled the same way:
        //   - no valid mmap at all (highest <= 0): we have zero real data
        //     about installed RAM. Fabricating MaxPhysMemSize here would
        //     let AllocFrame() hand out frames with no physical backing -
        //     silent corruption, not just a perf issue. Halt with a clear
        //     diagnostic instead of guessing.
        //   - mmap valid but reports more than MaxPhysMemSize: real data,
        //     just past the architectural identity-map ceiling. Clamping
        //     DOWN to MaxPhysMemSize is safe (we manage less than what's
        //     really there, never more), so this case still proceeds.
        long highest = Multiboot.GetHighestAvailableEnd();
        if (highest <= 0)
        {
            // No valid mmap arrived from the bootloader - we don't know how
            // much real RAM exists. Assuming 64GB here is exactly the danger
            // this file previously (with its 1GB assumption) already fixed.
            // Instead of guessing, halt the boot.
            PanicScreen.Stop("FATAL: no valid Multiboot memory map - refusing to guess RAM size");
        }
        if (highest > MaxPhysMemSize)
            highest = MaxPhysMemSize; // safe: we lower the bound, never raise it
        PhysMemSize = highest & -FrameSize;
        if (PhysMemSize < FrameSize)
            PhysMemSize = FrameSize; // pathological safety floor - never zero
        // TotalFrames stays `int` (see its own doc comment above) -
        // safe to narrow here since PhysMemSize is capped at MaxPhysMemSize
        // (64GB), giving at most 16,777,216 frames, well within int range.
        TotalFrames = (int)(PhysMemSize / FrameSize);

        // (real installed RAM) - see InstalledFrames' own doc comment.
        // Same degenerate-fallback reasoning as `highest` above: if the
        // memmap gave us no usable available-region sum at all, fall back
        // to matching TotalFrames rather than reporting 0 installed RAM.
        long avail = Multiboot.GetTotalAvailableBytes();
        if (avail <= 0 || avail > PhysMemSize)
            avail = PhysMemSize;
        InstalledFrames = (int)(avail / FrameSize);

        BitmapWords = (TotalFrames + 31) / 32; // ceiling division - TotalFrames
                                               // is no longer guaranteed to be an
                                               // exact multiple of 32 now that it
                                               // isn't always exactly 1GB

        Bitmap = new int[BitmapWords];

        // Mark everything free (0xFFFFFFFF = 32 free bits)
        int i = 0;
        while (i < BitmapWords)
        {
            Bitmap[i] = -1;   // all bits 1
            i = i + 1;
        }

        // Since BitmapWords is now a ceiling division, the last word
        // can hold "padding" bits above the real TotalFrames that the fill
        // loop above just marked free. AllocFrame never itself checks
        // "frame < TotalFrames" (it never needed to before, when
        // BitmapWords*32 always equalled TotalFrames exactly) - clear
        // those padding bits now, or it could hand out a physical address
        // at or beyond PhysMemSize.
        int lastWord = BitmapWords - 1;
        int validBitsInLastWord = TotalFrames - lastWord * 32;
        if (validBitsInLastWord < 32)
        {
            int keepMask = (1 << validBitsInLastWord) - 1;
            Bitmap[lastWord] = Bitmap[lastWord] & keepMask;
        }

        // (real per-frame metadata): place the table immediately after the
        // fixed low-memory reservation, sized from the now-known
        // TotalFrames - must happen before FreeCount/MarkRangeUsed below,
        // since MarkRangeUsed itself writes into this table (setting the
        // Reserved bit for every excluded frame, including the table's
        // own). ZeroPage per frame (not a WriteU32-per-4-bytes loop) -
        // this table can be megabytes at real RAM sizes, and ZeroPage is
        // the same efficient per-page primitive every fresh page table
        // frame already uses.
        // Never over a boot module: the zeroing below would make it a bad
        // ELF. FrameMetaPlace finds a free place in RAM.
        long frameMetaBytes = (long)TotalFrames * 4;
        FrameMetaFrames = (int)((frameMetaBytes + FrameSize - 1) / FrameSize);
        FrameMetaBase = FrameMetaPlace((long)FrameMetaFrames * FrameSize);
        if (FrameMetaBase < 0)
        {
            PanicScreen.Stop("FATAL: no room for the frame metadata table below the kernel's windows");
        }
        long zAddr = FrameMetaBase;
        int zi = 0;
        while (zi < FrameMetaFrames)
        {
            ZeroPage(zAddr);
            zAddr = zAddr + FrameSize;
            zi = zi + 1;
        }

        FreeCount = TotalFrames;

        // Low memory: kernel image, boot page tables, legacy BIOS/EBDA/VGA
        // regions - always reserved regardless of what the memory map says.
        MarkRangeUsed(0, ReservedEnd);

        // The per-frame metadata table's own frames - must be excluded
        // from AllocFrame exactly like any other permanently-reserved
        // range, or the allocator would eventually hand out (and let
        // something overwrite) the very table backing it.
        MarkRangeUsed(FrameMetaBase, (long)FrameMetaFrames * FrameSize);

        // The kernel-stack window (KernelStacks): its 2MB identity mapping
        // is replaced by the shared stack page table, so a frame whose
        // identity address falls in it is hidden from the kernel (a page
        // table or user frame allocated there would be read and written
        // through the window instead). Such frames are never handed out.
        MarkRangeUsed(KernelStacks.WindowBase, KernelStacks.WindowBytes);
        // The machine-area table (process.asm, just below the window): one
        // entry per slot, read by the context switch through its identity address.
        MarkRangeUsed(M12.Abi.KernelConstants.MACHINE_AREA_TABLE, (long)M12.Abi.KernelConstants.SLOT_LIMIT * 8);
        // The C# heap: its own segment (build/linker.ld), outside the image.
        MarkRangeUsed(M12.Abi.MemoryLayout.KERNEL_HEAP_BASE, M12.Abi.MemoryLayout.KERNEL_HEAP_SIZE);
        // And the demand-paging demo page (Paging.Initialize unmaps its
        // identity mapping; a kernel fault there maps a fresh frame). The
        // physical frame at that address was still handed out: zeroing,
        // poisoning or verifying it went to whatever frame the current
        // address space had demand-mapped there - "free frame written after
        // free 0x2000000" plus a FreeCount/bitmap drift after `test table`
        // (it showed only when the allocator reused that frame at a bad time).
        MarkRangeUsed(Paging.DemandPage, FrameSize);
        // Same again for the USER windows: AddressSpace.Create leaves every
        // 2MB identity page that touches the stack window, SHM + mmap, the
        // image area or the heap out of each process's address space (those
        // addresses are the process's own pages there). A frame whose
        // identity address lies in them is unreachable for the kernel while
        // a process's CR3 is loaded - zeroing or copying it would hit that
        // process's user page instead (or fault). They were not excluded:
        // harmless only because allocation is lowest-first and nothing has
        // used that much memory yet. UserAccess.UserWindowEnd also relies on
        // it: an address in a user window is never a kernel buffer.
        long hp = AddressSpace.HugeSize;
        long stackLo = (long)AddressSpace.UserStackBase & -hp;
        long stackHi = ((long)AddressSpace.UserStackEnd + hp - 1) & -hp;
        MarkRangeUsed(stackLo, stackHi - stackLo);
        long mmapLo = (long)AddressSpace.MmapBase & -hp;
        long mmapHi = ((long)AddressSpace.MmapWindowEnd + hp - 1) & -hp;
        MarkRangeUsed(mmapLo, mmapHi - mmapLo);
        long imageLo = (long)AddressSpace.UserImageBase & -hp;
        long heapHi = ((long)AddressSpace.LowUserEnd + hp - 1) & -hp;   // the low window's user part (the heap is high)
        MarkRangeUsed(imageLo, heapHi - imageLo);
        if (FrameMetaBase + (long)FrameMetaFrames * FrameSize > KernelStacks.WindowBase)
        {
            // The metadata table (4 bytes per frame of RAM, from 8 MB) grew
            // into the kernel-stack window (about 20 GB of RAM): its
            // accesses would land in the stacks. Refuse to run rather than
            // corrupt them.
            PanicScreen.Stop("FATAL: frame metadata overlaps the kernel-stack window (too much RAM for this layout)");
        }

        // The real (firmware/E820-derived) memory map: anything it marks
        // as not available can be anywhere in the physical range, not just
        // below ReservedEnd.
        int mmCount = Multiboot.GetReservedRegionCount();
        i = 0;
        while (i < mmCount)
        {
            MarkRangeUsed(Multiboot.GetReservedRegionBase(i), Multiboot.GetReservedRegionLength(i));
            i = i + 1;
        }

        // And every address the map does NOT call available: the gaps between
        // its available regions, up to PhysMemSize. The bitmap starts all
        // free; only the map's reserved entries were taken out - an address
        // the firmware does not list at all (the PCI hole below 4 GB: ECAM,
        // the local and I/O APICs, device BARs - none of it in QEMU's map)
        // stayed free, for the allocator to hand out once low RAM ran out.
        gapFrames = 0;
        int na = Multiboot.GetAvailRegionCount();
        if (na > 0)
        {
            // (a struct array: this compiler has no long[] element access)
            Span[] av = new Span[na];
            int k = 0;
            while (k < na)
            {
                av[k].B = Multiboot.GetAvailRegionBase(k);
                av[k].E = av[k].B + Multiboot.GetAvailRegionLength(k);
                k = k + 1;
            }
            // by base (a map is short: insertion sort)
            k = 1;
            while (k < na)
            {
                long b0 = av[k].B;
                long e0 = av[k].E;
                int j = k - 1;
                while (j >= 0 && av[j].B > b0)
                {
                    av[j + 1].B = av[j].B;
                    av[j + 1].E = av[j].E;
                    j = j - 1;
                }
                av[j + 1].B = b0;
                av[j + 1].E = e0;
                k = k + 1;
            }
            long cursor = 0;
            k = 0;
            while (k < na)
            {
                if (av[k].B > cursor)
                    MarkGap(cursor, av[k].B - cursor);
                if (av[k].E > cursor)
                    cursor = av[k].E;
                k = k + 1;
            }
            if (cursor < PhysMemSize)
                MarkGap(cursor, PhysMemSize - cursor);
        }

        // boot module images (e.g. the multiboot-fallback /BIN/INIT payload)
        // sit in ordinary "available" RAM as far as the memory map is
        // concerned - it does not know or care that the kernel still needs
        // to read them. Reserve their exact byte ranges too.
        int modCount = Multiboot.GetModuleCount();
        i = 0;
        while (i < modCount)
        {
            MarkRangeUsed(Multiboot.GetModulePtrAt(i), Multiboot.GetModuleSizeAt(i));
            i = i + 1;
        }

        // the boot framebuffer: a framebuffer in
        // memory the map calls available - system memory a GPU scans out -
        // was handed out as free frames, the screen driver drawing into some
        // process's pages. Its device memory is out of the allocator already
        // (a gap or a reserved region).
        if (Multiboot.FbAddr != 0 && Multiboot.FbPitch > 0 && Multiboot.FbHeight > 0)
            MarkRangeUsed(Multiboot.FbAddr, (long)Multiboot.FbPitch * Multiboot.FbHeight);

        SearchHint = (int)((FrameMetaBase + (long)FrameMetaFrames * FrameSize) / FrameSize);

        Terminal.Write("Memory: managed phys mem=");
        Terminal.Write(PhysMemSize / (1024 * 1024));
        Terminal.Write("MB (addressable ceiling, includes any PCI/MMIO hole), installed=");
        Terminal.Write((long)InstalledFrames * FrameSize / (1024 * 1024));
        Terminal.Write("MB, bitmap allocator ready, free frames=");
        Terminal.Write(FreeCount);
        Terminal.WriteLine();
    }

    // Widened to `long` so it can print PhysMemSize/(1024*1024)
    // directly at the new 64GB ceiling (up to 65536) - the recursive
    // divide-by-10 logic is width-agnostic.
    /// <summary>
    /// Mark every frame overlapping [base, base+length) as used, guarded
    /// per-frame so overlapping calls (e.g. a memory-map region and the flat
    /// low reservation both covering the same page) never double-decrement
    /// FreeCount. Silently clamps to [0, PhysMemSize) - anything outside
    /// that is address space this allocator never owned in the first place.
    /// </summary>
    private struct Span
    {
        public long B;
        public long E;
    }

    // frames in a gap of the memory map (Initialize): counted, then reserved
    private static int gapFrames;

    private static void MarkGap(long base_, long length)
    {
        if (length <= 0 || base_ >= PhysMemSize)
            return;
        long e = base_ + length;
        if (e > PhysMemSize)
            e = PhysMemSize;
        gapFrames = gapFrames + (int)((((e + FrameSize - 1) & -FrameSize) - (base_ & -FrameSize)) / FrameSize);
        MarkRangeUsed(base_, e - base_);
    }

    /// <summary>FT_OUTSIDE_RAM: frames the allocator holds free that lie in no
    /// AVAILABLE region of the memory map (0 = it hands out RAM only); arg 1:
    /// the frames of the map's gaps reserved at boot.</summary>
    public static int FreeOutsideRam(int arg)
    {
        if (arg == 1)
            return gapFrames;
        int na = Multiboot.GetAvailRegionCount();
        if (na <= 0)
            return 0;
        int bad = 0;
        int frame = 0;
        while (frame < TotalFrames)
        {
            int word = frame / 32;
            if (Bitmap[word] == 0)
            {
                frame = (word + 1) * 32;          // a word all used
                continue;
            }
            if ((Bitmap[word] & (1 << (frame - word * 32))) != 0)
            {
                long a = (long)frame * FrameSize;
                int inside = 0;
                int k = 0;
                while (k < na && inside == 0)
                {
                    long b = Multiboot.GetAvailRegionBase(k);
                    if (a >= b && a + FrameSize <= b + Multiboot.GetAvailRegionLength(k))
                        inside = 1;
                    k = k + 1;
                }
                if (inside == 0)
                    bad = bad + 1;
            }
            frame = frame + 1;
        }
        return bad;
    }

    private static void MarkRangeUsed(long base_, long length)
    {
        if (length <= 0)
            return;
        // Base_/length are now `long`, combined via the zero-extend
        // idiom by callers (Multiboot.ScanMemMapTag) rather than read
        // directly as a raw, possibly-negative 32-bit int - but the same
        // "outside [0, PhysMemSize) means skip, not clamp toward frame 0"
        // reasoning still applies (a bad/degenerate value clamped to 0
        // would reserve the whole tracked range and zero out FreeCount).
        if (base_ < 0 || base_ >= PhysMemSize)
            return;

        long start = base_ & -FrameSize;
        long rawEnd = base_ + length;
        if (rawEnd < base_ || rawEnd > PhysMemSize)   // rawEnd < base_ => overflow
            rawEnd = PhysMemSize;
        long end = (rawEnd + FrameSize - 1) & -FrameSize;
        if (end > PhysMemSize)
            end = PhysMemSize;

        long addr = start;
        while (addr < end)
        {
            // safe to narrow: addr < PhysMemSize <= MaxPhysMemSize (64GB),
            // so frame < TotalFrames, which fits int with huge headroom.
            int frame = (int)(addr / FrameSize);
            int word = frame / 32;
            int bit = frame - word * 32;
            int mask = 1 << bit;
            int bits = Bitmap[word];
            if ((bits & mask) != 0)
            {
                Bitmap[word] = bits & (~mask);
                FreeCount = FreeCount - 1;
            }
            // (real per-frame metadata): every permanently-excluded frame
            // (low memory, real E820-reserved regions, boot modules, and
            // the frame-metadata table's own frames - every caller of
            // this function) gets its Reserved bit set too, same pass, no
            // separate loop over the same range needed.
            long metaAddr = FrameMetaAddr(addr);
            int metaWord = ReadU32(metaAddr);
            WriteU32(metaAddr, metaWord | FM_RESERVED);
            addr = addr + FrameSize;
        }
    }

    public static int FreeFrameCount()
    {
        return FreeCount;
    }

    // ---- Frame ownership contract ----
    // RefCount = number of owners (PTEs, kernel structures) holding the
    // frame. There is no implicit owner:
    //   AllocFrame   -> RefCount 1; the caller holds that one reference.
    //   RetainFrame  -> +1 for every ADDITIONAL owner (COW share, fork).
    //   ReleaseFrame -> -1; the frame returns to the allocator at 0. This
    //                   is how every owner gives a frame up, shared or not.
    //   FreeFrame    -> allocator rollback ONLY: a frame this same code
    //                   path just got from AllocFrame and never published
    //                   (e.g. Map() failed). Refuses a shared frame.
    // Handing a frame from a local variable to a PTE/table is not an API
    // call: the reference just moves, the count does not change.
    //
    // Hard invariants - checked by EVERY operation below at the moment it
    // happens (not only by Verify afterwards):
    //   I1 allocated  <=> bitmap bit clear (used)   (the bitmap is the truth)
    //   I2 free       => RefCount 0, not Reserved, no flag but Poisoned
    //   I3 RefCount>0 => allocated (I1 + I2)
    //   I4 Reserved   => never allocatable: bitmap used forever, RefCount 0,
    //                    every ownership op on it refused
    //   I5 free       => the frame holds FramePoison (nobody wrote to it
    //                    since it was freed) - checked when it is handed out
    //   I6 no double free: freeing / releasing / retaining a frame that is
    //      already free is refused - the frame stays free, FreeCount does
    //      not move, nothing is poisoned twice
    //   I7 RefCount never wraps: retain at the 24-bit maximum is refused
    // Verify (on demand) adds the global ones: FreeCount == free bits,
    // RefCount == number of user PTEs mapping the frame (so "COW =>
    // RefCount >= mappings" holds exactly), no PTE maps a free frame, and a
    // frame with more than one owner is mapped read-only everywhere.
    //
    // A violation is a kernel bug. It is refused (a refused free leaks at
    // most one frame; performing it could free memory still mapped
    // elsewhere), counted in FrameBugs - which makes every later Verify,
    // i.e. every SYS_MEM_VERIFY a test runs, report it - and printed in
    // DebugMode. A frame whose free-state is found broken on allocation
    // (I2/I5) is quarantined: marked Reserved and never handed out again.

    // ---- misuse accounting ----
    public const int BUG_DOUBLE_FREE = 1;        // free/release of a free frame
    public const int BUG_FREE_SHARED = 2;        // FreeFrame (rollback) on a frame with RefCount > 1
    public const int BUG_RETAIN_FREE = 3;        // retain of a free frame
    public const int BUG_RESERVED = 4;           // any ownership op on a Reserved frame
    public const int BUG_BAD_ADDRESS = 5;        // misaligned / outside managed memory
    public const int BUG_REFCOUNT_OVERFLOW = 6;  // retain at the maximum
    public const int BUG_FREE_NOT_CLEAN = 7;     // a free bit, but the metadata says busy (I2)
    public const int BUG_USE_AFTER_FREE = 8;     // the poison of a free frame was overwritten (I5)

    private static int FrameBugs;
    private static int FrameBugLastKind;
    private static long FrameBugLastPhys;

    /// <summary>Ownership violations since boot (0 = none ever).</summary>
    public static int FrameBugCount() { 
        return FrameBugs; }

    public static int FrameBugLast() { 
        return FrameBugLastKind; }

    public static long FrameBugLastPhysical() {
        return FrameBugLastPhys; }

    private static void FrameBug(int kind, long phys)
    {
        FrameBugs = FrameBugs + 1;
        FrameBugLastKind = kind;
        FrameBugLastPhys = phys;
        Terminal.Write("Memory: BUG kind=");
        Terminal.Write(kind);
        Terminal.Write(" phys=0x{0:X12}", phys);
        Terminal.WriteLine(" - refused");
    }

    // Take a frame out of circulation for good (its free-state was found
    // broken): bitmap stays used, Reserved set, RefCount 0.
    private static void Quarantine(long phys)
    {
        WriteU32(FrameMetaAddr(phys), FM_RESERVED);
    }

    private static int BitIsFree(int frame)
    {
        return (Bitmap[frame / 32] >> (frame % 32)) & 1;
    }

    // Test hook (PI_SMP 153, `test sbrkstress`): the next failLeft frame
    // allocations made while failPid runs inside a failure scope fail
    // (FailScope: Process.ZeroHeapTail's split, the eager sbrk grow, a MAP_FIXED
    // over an old mapping; PI_SMP
    // 154: the first n of them go through) - that process and that
    // path only: a test reaches an out-of-frames path without starving the
    // system, and its own stack's COW faults (after a fork) still get frames.
    private static int failPid = -1;
    private static int failLeft;
    public static int FailScope = -1;           // the pid inside a failure scope, -1 none

    private static int failSkip;                // PI_SMP 154: that many go through first

    public static int FailAllocs(int pid, int n)
    {
        failLeft = n > 0 ? n : 0;
        failPid = n > 0 ? pid : -1;
        if (n <= 0)
            failSkip = 0;
        return 0;
    }

    /// <summary>The frames the running process can have: the free ones, or
    /// in a failure scope of its own what the test hook lets through.</summary>
    public static int FreeFramesFor()
    {
        if (failLeft > 0 && failPid >= 0 && FailScope == failPid && Process.GetCurrentId() == failPid && failSkip < FreeCount)
            return failSkip;
        return FreeCount;
    }

    public static int FailAllocsAfter(int skip)
    {
        failSkip = skip > 0 ? skip : 0;
        return 0;
    }

    /// <summary>
    /// Allocates one free physical frame with RefCount 1, owned by the
    /// caller. Output: physical address, or 0 if exhausted. The frame's
    /// content is unspecified (poison) - callers that need zeros zero it.
    /// </summary>
    // Returns `long` - frame*FrameSize can now exceed int range (a
    // frame number up to ~16.7M at the 64GB ceiling, times 4096, is up to
    // ~64GB) - the multiplication itself must happen in long arithmetic
    // (`(long)frame * FrameSize`), not int-multiply-then-widen, or it
    // silently wraps for any frame beyond ~512K (2GB physical).
    public static long AllocFrame()
    {
        int _lf = X64.SaveFlagsAndCli();
        long _r = 0;
        if (failLeft > 0 && failPid >= 0 && FailScope == failPid && Process.GetCurrentId() == failPid)
        {
            if (failSkip > 0)
                failSkip = failSkip - 1;
            else
            {
                failLeft = failLeft - 1;
                X64.RestoreFlags(_lf);
                return 0;
            }
        }
        while (true)
        {
            long cand = AllocFrameUnlocked();
            if (cand == 0)
                break;
            if (FreeStateIntact(cand) != 0)
            {
                WriteU32(FrameMetaAddr(cand), 1);
                _r = cand;
                break;
            }
            Quarantine(cand);   // its bit is already taken: never free again
        }
        X64.RestoreFlags(_lf);
        return _r;
    }

    /// <summary>
    /// n physically contiguous free frames (DMA: Core/PCI.cs), the first
    /// aligned to alignFrames frames (a power of two), the last ending below
    /// limit (bytes; a device's addressing reach). Each gets RefCount 1, owned
    /// by the caller (ReleaseFrame each). 0 when no such run exists.
    /// </summary>
    public static long AllocContiguous(int n, int alignFrames, long limit)
    {
        if (n <= 0 || alignFrames <= 0 || (alignFrames & (alignFrames - 1)) != 0)
            return 0;
        int _lf = X64.SaveFlagsAndCli();
        long _r = 0;
        long top = limit / FrameSize;
        long frames = (long)BitmapWords * 32;
        if (top > frames)
            top = frames;
        int f = alignFrames;                     // never frame 0
        while (_r == 0 && f + n <= top)
        {
            int k = 0;
            while (k < n && FrameFreeIntact(f + k) != 0)
                k = k + 1;
            if (k == n)
            {
                int j = 0;
                while (j < n)
                {
                    int fr = f + j;
                    Bitmap[fr >> 5] = Bitmap[fr >> 5] & ~(1 << (fr & 31));
                    WriteU32(FrameMetaAddr((long)fr * FrameSize), 1);
                    j = j + 1;
                }
                FreeCount = FreeCount - n;
                _r = (long)f * FrameSize;
            }
            else
                f = ((f + k + 1 + alignFrames - 1) / alignFrames) * alignFrames;   // past the busy frame
        }
        X64.RestoreFlags(_lf);
        return _r;
    }

    // frame fr is free (its bit set) and its free state intact (I2 + I5, no
    // bug report: a scan only looks)
    private static int FrameFreeIntact(int fr)
    {
        if ((Bitmap[fr >> 5] & (1 << (fr & 31))) == 0)
            return 0;
        long phys = (long)fr * FrameSize;
        int word = ReadU32(FrameMetaAddr(phys));
        if ((word & ~FM_POISONED) != 0)
            return 0;
        if (PoisonFrames != 0 && (word & FM_POISONED) != 0 && CheckPage(phys, FramePoison) == 0)
            return 0;
        return 1;
    }

    // I2 + I5 for a frame whose free bit was just taken: 1 = fine to hand out.
    private static int FreeStateIntact(long phys)
    {
        int word = ReadU32(FrameMetaAddr(phys));
        if ((word & ~FM_POISONED) != 0)
        {
            FrameBug(BUG_FREE_NOT_CLEAN, phys);
            return 0;
        }
        if (PoisonFrames != 0 && (word & FM_POISONED) != 0 && CheckPage(phys, FramePoison) == 0)
        {
            FrameBug(BUG_USE_AFTER_FREE, phys);
            return 0;
        }
        return 1;
    }

    private static long AllocFrameUnlocked()
    {
        if (FreeCount <= 0)
            return 0;

        int startWord = SearchHint / 32;
        int word = startWord;

        while (word < BitmapWords)
        {
            int bits = Bitmap[word];
            if (bits != 0)
            {
                // Find the first bit that is 1
                int bit = 0;
                while (bit < 32)
                {
                    int mask = 1 << bit;
                    if ((bits & mask) != 0)
                    {
                        Bitmap[word] = bits & (~mask);
                        FreeCount = FreeCount - 1;
                        int frame = word * 32 + bit;
                        SearchHint = frame + 1;
                        return (long)frame * FrameSize;
                    }
                    bit = bit + 1;
                }
            }
            word = word + 1;
        }

        // Also search from the beginning up to startWord (wrap)
        word = 0;
        while (word < startWord)
        {
            int bits = Bitmap[word];
            if (bits != 0)
            {
                int bit = 0;
                while (bit < 32)
                {
                    int mask = 1 << bit;
                    if ((bits & mask) != 0)
                    {
                        Bitmap[word] = bits & (~mask);
                        FreeCount = FreeCount - 1;
                        int frame = word * 32 + bit;
                        SearchHint = frame + 1;
                        return (long)frame * FrameSize;
                    }
                    bit = bit + 1;
                }
            }
            word = word + 1;
        }

        return 0;
    }

    /// <summary>
    /// Allocator rollback ONLY (see the ownership contract above): give
    /// back a frame this code path just got from AllocFrame and never
    /// published. Every other owner drops a frame with ReleaseFrame.
    /// Refuses a frame with more than one owner - freeing it would hand
    /// memory that another PTE still maps back to the allocator - and a
    /// frame that is already free (double free).
    /// </summary>
    public static void FreeFrame(long phys)
    {
        if (IsTrackedFrame(phys) == 0)
            return;
        int _lf = X64.SaveFlagsAndCli();
        int rc = ReadU32(FrameMetaAddr(phys)) & FM_REFCOUNT_MASK;
        if (rc == 0)
            FrameBug(BUG_DOUBLE_FREE, phys);
        else if (rc > 1)
            FrameBug(BUG_FREE_SHARED, phys);
        else
            FreeFrameUnlocked(phys);
        X64.RestoreFlags(_lf);
    }

    /// <summary>Owners of phys (0 for a free, reserved or untracked frame).
    /// Read-only: AddressSpace.Protect uses it to see that a frame is shared.</summary>
    public static int RefCountOf(long phys)
    {
        if (phys <= 0 || phys >= PhysMemSize || (phys & 4095) != 0)
            return 0;
        int meta = ReadU32(FrameMetaAddr(phys));
        if ((meta & FM_RESERVED) != 0)
            return 0;
        return meta & FM_REFCOUNT_MASK;
    }

    /// <summary>1 iff phys is a 4K-aligned frame inside the managed range
    /// that is not permanently Reserved - the only frames the ownership
    /// API may touch. 0 (the "no frame" value of every allocation path)
    /// is ignored silently; anything else that fails is a misuse.</summary>
    private static int IsTrackedFrame(long phys)
    {
        if (phys == 0)
            return 0;
        if (phys < 0 || phys >= PhysMemSize || (phys & 4095) != 0)
        {
            FrameBug(BUG_BAD_ADDRESS, phys);
            return 0;
        }
        if ((ReadU32(FrameMetaAddr(phys)) & FM_RESERVED) != 0)
        {
            FrameBug(BUG_RESERVED, phys);
            return 0;
        }
        return 1;
    }

    // The ONE place a frame becomes free. Caller: interrupts off, phys
    // tracked, RefCount 1 (its last owner).
    // ---- quarantine: a CPU did not answer a TLB shootdown ----
    // It may still hold a translation to any frame freed from then on (the
    // caller frees once the shootdown returns): while the quarantine is on,
    // a frame whose last owner lets go is not freed - it keeps one reference
    // (the quarantine's, FM_QUARANTINE) and joins a chain through its own
    // first 8 bytes. QuarantineRelease frees them all once every such CPU
    // has flushed its whole TLB (TLBShootdown.Poll).
    private static int quarantineOn;
    private static long quarantineHead;
    private static int quarantined;
    private static int quarantinedTotal;

    public static void QuarantineBegin()
    {
        quarantineOn = 1;
    }

    /// <summary>Every quarantined frame freed now; the count.</summary>
    public static int QuarantineRelease()
    {
        int f = X64.SaveFlagsAndCli();
        quarantineOn = 0;
        int n = 0;
        long p = quarantineHead;
        quarantineHead = 0;
        while (p != 0)
        {
            long next = ReadU64(p);
            long addr = FrameMetaAddr(p);
            WriteU32(addr, ReadU32(addr) & ~FM_QUARANTINE);
            FreeFrameUnlocked(p);
            n = n + 1;
            p = next;
        }
        quarantined = 0;
        X64.RestoreFlags(f);
        return n;
    }

    /// <summary>Frames held now, and since boot.</summary>
    public static int Quarantined() { return quarantined; }
    public static int QuarantinedTotal() { return quarantinedTotal; }

    private static void FreeFrameUnlocked(long phys)
    {
        if (quarantineOn != 0)
        {
            long qa = FrameMetaAddr(phys);
            WriteU32(qa, (ReadU32(qa) & ~FM_REFCOUNT_MASK) | 1 | FM_QUARANTINE);
            WriteU64(phys, quarantineHead);
            quarantineHead = phys;
            quarantined = quarantined + 1;
            quarantinedTotal = quarantinedTotal + 1;
            return;
        }
        // safe to narrow: IsTrackedFrame bounded phys below PhysMemSize.
        int frame = (int)(phys / FrameSize);
        int word = frame / 32;
        int bit = frame - word * 32;
        int mask = 1 << bit;

        int bits = Bitmap[word];
        if ((bits & mask) != 0)
        {
            // I6: the bitmap already says free - whatever RefCount claims,
            // freeing again would double-count it. Touch nothing.
            FrameBug(BUG_DOUBLE_FREE, phys);
            return;
        }
        // Poison first, metadata last: the frame is free only once all of
        // it is in its free state.
        int meta = 0;
        if (PoisonFrames != 0)
        {
            FillPage(phys, FramePoison);
            meta = FM_POISONED;
        }
        WriteU32(FrameMetaAddr(phys), meta);
        Bitmap[word] = bits | mask;
        FreeCount = FreeCount + 1;
        if (frame < SearchHint)
            SearchHint = frame;
        WatchFreed(frame);
    }

    /// <summary>
    /// Add one owner to an already-allocated frame - once per ADDITIONAL
    /// PTE that will point at it (a COW mapping of the shared zero frame,
    /// fork() sharing a private page). Refuses a free frame (RefCount 0):
    /// taking a reference to memory the allocator may hand out again is a
    /// bug, not a share - and a RefCount at its maximum (it would wrap to
    /// 0 = free while mapped). O(1): the frame number indexes its word.
    /// </summary>
    /// <summary>delta owners at once (the zero frame's references from a
    /// heap grow / shrink: Process.Sbrk). 0 done; -1 refused, nothing
    /// changed: the count would pass the field (16.7 M) or reach 0 - a
    /// bulk change never frees, the frame's last owner releases it.</summary>
    public static int AddRefs(long phys, int delta)
    {
        if (IsTrackedFrame(phys) == 0)
            return -1;
        int _lf = X64.SaveFlagsAndCli();
        long addr = FrameMetaAddr(phys);
        int word = ReadU32(addr);
        long rc = word & FM_REFCOUNT_MASK;
        long now = rc + delta;
        int r = -1;
        if (rc != 0 && now >= 1 && now < FM_REFCOUNT_MASK)
        {
            WriteU32(addr, (word & ~FM_REFCOUNT_MASK) | (int)now);
            r = 0;
        }
        X64.RestoreFlags(_lf);
        return r;
    }

    public static void RetainFrame(long phys)
    {
        if (IsTrackedFrame(phys) == 0)
            return;
        int _lf = X64.SaveFlagsAndCli();
        long addr = FrameMetaAddr(phys);
        int word = ReadU32(addr);
        int rc = word & FM_REFCOUNT_MASK;
        if (rc == 0)
            FrameBug(BUG_RETAIN_FREE, phys);
        else if (rc == FM_REFCOUNT_MASK)
            FrameBug(BUG_REFCOUNT_OVERFLOW, phys);
        else
            WriteU32(addr, (word & ~FM_REFCOUNT_MASK) | (rc + 1));
        X64.RestoreFlags(_lf);
    }

    /// <summary>
    /// Drop one owner. The frame goes back to the allocator only when the
    /// last owner releases it, so this is correct whether or not the frame
    /// is shared - every owner that is done with a frame calls this.
    /// Refuses a frame that is already free (RefCount 0): that is a double
    /// release, and freeing again could return a frame that has since been
    /// reallocated to someone else.
    /// </summary>
    public static void ReleaseFrame(long phys)
    {
        if (IsTrackedFrame(phys) == 0)
            return;
        int _lf = X64.SaveFlagsAndCli();
        long addr = FrameMetaAddr(phys);
        int word = ReadU32(addr);
        int rc = word & FM_REFCOUNT_MASK;
        if (rc == 0)
            FrameBug(BUG_DOUBLE_FREE, phys);
        else if (rc == 1)
            FreeFrameUnlocked(phys);
        else
            WriteU32(addr, (word & ~FM_REFCOUNT_MASK) | (rc - 1));
        X64.RestoreFlags(_lf);
    }

    /// <summary>
    /// SYS_FRAME_TEST self-test: drives every ownership operation through
    /// its legal path and through every refused misuse - double release,
    /// double rollback free, retain of a free frame, rollback free of a
    /// shared frame, ops on a Reserved frame and a bad address, refcount
    /// overflow, a write into a freed frame (use after free) - and checks
    /// each was handled exactly as the contract says: refused, counted,
    /// nothing else changed. Interrupts off throughout. Returns the number
    /// of failed checks (0 = pass); `refused` gets how many misuses were
    /// (correctly) refused. The deliberate misuses are taken back out of
    /// FrameBugs, so it still means "real bugs since boot". Leaves the
    /// allocator exactly as it found it.
    /// </summary>
    public static int SelfTest()
    {
        int lf = X64.SaveFlagsAndCli();
        int fail = 0;
        int bugs0 = FrameBugs;
        int free0 = FreeCount;
        int expect = 0;

        long a = AllocFrame();
        if (a == 0)
        {
            X64.RestoreFlags(lf);
            return 1;
        }
        int fa = (int)(a / FrameSize);
        if (!(RefCountOf(a) == 1 && BitIsFree(fa) == 0 && FreeCount == free0 - 1))
            fail = fail + 1;

        // rollback free of a shared frame: refused, still shared
        RetainFrame(a);
        FreeFrame(a);
        expect = expect + 1;
        if (!(RefCountOf(a) == 2 && FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_FREE_SHARED))
            fail = fail + 1;

        // the last release frees it, poisoned
        ReleaseFrame(a);
        if (!(RefCountOf(a) == 1 && BitIsFree(fa) == 0))
            fail = fail + 1;
        ReleaseFrame(a);
        if (!(RefCountOf(a) == 0 && BitIsFree(fa) == 1 && FreeCount == free0))
            fail = fail + 1;
        if (PoisonFrames != 0)
            if (!(CheckPage(a, FramePoison) == 1 && ReadU32(FrameMetaAddr(a)) == FM_POISONED))
                fail = fail + 1;

        // double release / double rollback free / retain of a free frame:
        // each refused, the frame stays exactly as free as it was
        ReleaseFrame(a);
        expect = expect + 1;
        if (!(FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_DOUBLE_FREE && FreeCount == free0))
            fail = fail + 1;
        FreeFrame(a);
        expect = expect + 1;
        if (!(FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_DOUBLE_FREE && FreeCount == free0))
            fail = fail + 1;
        RetainFrame(a);
        expect = expect + 1;
        if (!(FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_RETAIN_FREE && RefCountOf(a) == 0 && BitIsFree(fa) == 1))
            fail = fail + 1;
        // the bitmap is the truth: a free bit with a (corrupted) RefCount
        // of 1 is still refused by the free path itself
        WriteU32(FrameMetaAddr(a), 1);
        ReleaseFrame(a);
        expect = expect + 1;
        if (!(FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_DOUBLE_FREE && FreeCount == free0 && BitIsFree(fa) == 1))
            fail = fail + 1;
        WriteU32(FrameMetaAddr(a), FM_POISONED);

        // a Reserved frame (low memory) and bad addresses: every op refused
        long r = 0x1000;
        int rWord = ReadU32(FrameMetaAddr(r));
        RetainFrame(r);
        ReleaseFrame(r);
        FreeFrame(r);
        expect = expect + 3;
        if (!(FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_RESERVED && ReadU32(FrameMetaAddr(r)) == rWord && BitIsFree(1) == 0))
            fail = fail + 1;
        ReleaseFrame(a + 8);
        ReleaseFrame(PhysMemSize);
        expect = expect + 2;
        if (!(FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_BAD_ADDRESS))
            fail = fail + 1;
        ReleaseFrame(0);                          // "no frame": silently ignored
        if (!(FrameBugs == bugs0 + expect))
            fail = fail + 1;

        // refcount overflow: refused, the count does not wrap to 0
        long b = AllocFrame();
        if (!(b != 0))
            fail = fail + 1;
        if (b != 0)
        {
            WriteU32(FrameMetaAddr(b), FM_REFCOUNT_MASK);
            RetainFrame(b);
            expect = expect + 1;
            if (!(FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_REFCOUNT_OVERFLOW && RefCountOf(b) == FM_REFCOUNT_MASK))
                fail = fail + 1;
            WriteU32(FrameMetaAddr(b), 1);
            ReleaseFrame(b);
        }

        // use after free: a write into the freed frame is caught when the
        // frame would be handed out again (its free bit taken by hand here,
        // so the check runs on exactly this frame)
        if (PoisonFrames != 0)
        {
            WriteU32(a + 100, 12345);
            Bitmap[fa / 32] = Bitmap[fa / 32] & ~(1 << (fa % 32));
            FreeCount = FreeCount - 1;
            int ok = FreeStateIntact(a);
            expect = expect + 1;
            if (!(ok == 0 && FrameBugs == bugs0 + expect && FrameBugLastKind == BUG_USE_AFTER_FREE))
                fail = fail + 1;
            // put it back as a clean free frame (instead of quarantining)
            FillPage(a, FramePoison);
            Bitmap[fa / 32] = Bitmap[fa / 32] | (1 << (fa % 32));
            FreeCount = FreeCount + 1;
        }
        // a free bit whose metadata says busy is refused the same way
        Bitmap[fa / 32] = Bitmap[fa / 32] & ~(1 << (fa % 32));
        FreeCount = FreeCount - 1;
        WriteU32(FrameMetaAddr(a), 3);
        int ok2 = FreeStateIntact(a);
        expect = expect + 1;
        if (!(ok2 == 0 && FrameBugLastKind == BUG_FREE_NOT_CLEAN))
            fail = fail + 1;
        WriteU32(FrameMetaAddr(a), FM_POISONED);
        Bitmap[fa / 32] = Bitmap[fa / 32] | (1 << (fa % 32));
        FreeCount = FreeCount + 1;

        selfTestRefused = FrameBugs - bugs0;
        if (!(selfTestRefused == expect && FreeCount == free0))
            fail = fail + 1;
        FrameBugs = bugs0;                        // the deliberate ones were not bugs
        X64.RestoreFlags(lf);
        return fail;
    }

    private static int selfTestRefused;

    /// <summary>How many deliberate misuses the last SelfTest saw refused.</summary>
    public static int SelfTestRefused() {
        return selfTestRefused; }

    // ---- verification (Memory.Verify + Paging.VerifyAddressSpace) ----
    // Bits 27-31 of a frame's metadata word are a scratch counter used only
    // while Verify runs (interrupts off): Paging.VerifyAddressSpace adds one
    // per user PTE mapping the frame, Verify compares with RefCount, then
    // clears it. Always 0 outside Verify; RefCount/flag code masks it out.
    private const int FM_SCRATCH_SHIFT = 27;
    private const int FM_SCRATCH_MAX = 31; // saturates: >= 31 references are not compared
    private static int verifyReports;

    // ---- use-after-free watch ----
    // The last WATCH frames that became free, with the syscall (pid * 1000 +
    // number) that freed them. CheckWatch (every syscall exit and timer
    // tick) spot-checks their poison while they stay free: a write into a
    // freed frame is reported with WHO freed it and WHEN it was found -
    // within one syscall of the culprit, instead of at the next MemVerify.
    private const int WATCH = 64;
    private static int[] watchFrame;   // frame number + 1 (0 = empty)
    private static int[] watchTag;
    private static int watchHead;
    private static int curTag;
    private static int uafReports;

    /// <summary>Syscall entry: what any frame freed now is charged to.</summary>
    public static void NoteSyscall(int pid, int number)
    {
        curTag = pid * 1000 + number;
    }

    private static void WatchFreed(int frame)
    {
        if (PoisonFrames == 0 || watchFrame == null)
            return;
        watchFrame[watchHead] = frame + 1;
        watchTag[watchHead] = curTag;
        watchHead = watchHead + 1;
        if (watchHead >= WATCH)
            watchHead = 0;
    }

    public static void CheckWatch(int where)
    {
        if (watchFrame == null)
        {
            watchFrame = new int[WATCH];
            watchTag = new int[WATCH];
            return;
        }
        int i = 0;
        while (i < WATCH)
        {
            int f1 = watchFrame[i];
            if (f1 != 0)
            {
                int frame = f1 - 1;
                long phys = (long)frame * FrameSize;
                int meta = ReadU32(FrameMetaAddr(phys));
                if (BitIsFree(frame) == 0 || (meta & FM_POISONED) == 0)
                    watchFrame[i] = 0;          // handed out again: not ours to watch
                else if (WatchPoisonIntact(phys, where) == 0)
                {
                    watchFrame[i] = 0;
                    if (uafReports < 8)
                    {
                        uafReports = uafReports + 1;
                        int quiet = 1;
                        if (Terminal.DebugMode)
                            quiet = 0;
                        Terminal.DebugMode = true;
                        Terminal.Write("USE-AFTER-FREE: frame 0x");
                        Terminal.WriteHex(phys, 12);
                        Terminal.Write(" freed in pid*1000+syscall ");
                        Terminal.Write(watchTag[i]);
                        Terminal.Write(", written before the end of ");
                        Terminal.Write(curTag);
                        Terminal.Write(" (check point ");
                        Terminal.Write(where);
                        Terminal.Write(")");
                        Terminal.WriteLine();
                        if (quiet != 0)
                            Terminal.DebugMode = false;
                    }
                }
            }
            i = i + 1;
        }
    }

    // Still poisoned: at a syscall exit (where 1) the first, middle and last
    // dword - cheap enough for every syscall; at the periodic tick check
    // 16 spread dwords (every 256 bytes) as well.
    private static int WatchPoisonIntact(long phys, int where)
    {
        if (ReadU32(phys) != FramePoison || ReadU32(phys + 2048) != FramePoison)
            return 0;
        int off = 256;
        while (where != 1 && off < FrameSize)
        {
            if (ReadU32(phys + off) != FramePoison)
                return 0;
            off = off + 256;
        }
        if (ReadU32(phys + FrameSize - 4) != FramePoison)
            return 0;
        return 1;
    }

    /// <summary>
    /// Check the whole physical-memory state; returns the number of
    /// violations (0 = consistent) and prints the first ones.
    ///   1. bitmap: FreeCount equals the number of free bits;
    ///   2. per frame: free => RefCount 0, not Reserved, no flag but
    ///      Poisoned, and the poison spot-checks intact (I2, I5); Reserved
    ///      => RefCount 0 (I4); allocated and not Reserved => RefCount >= 1
    ///      (0 = an owner lost track of it) and not Poisoned;
    ///   2b. no ownership misuse was ever refused (FrameBugs == 0) - a
    ///      stopped double free is still a kernel bug;
    ///   3. every live process address space passes
    ///      Paging.VerifyAddressSpace (table structure, flags, W^X, COW; no
    ///      PTE maps a free or Reserved frame - "free => no PTE references
    ///      it"; a frame with RefCount > 1 is mapped read-only everywhere);
    ///   4. every frame mapped by user PTEs has RefCount == number of those
    ///      PTEs (+1 for VMA's permanent zero-frame floor) - "COW =>
    ///      RefCount >= mappings", exactly. SHM frames are excluded: the
    ///      SHM object owns them, mappings don't retain.
    /// Interrupts off for the whole walk (one consistent snapshot).
    /// Debug tool: run on demand (SYS_MEM_VERIFY) or periodically when
    /// Scheduler.VERIFY_MEMORY_TICKS is non-zero.
    /// </summary>
    public static int Verify()
    {
        int flags = X64.SaveFlagsAndCli();
        int bad = 0;
        int free = 0;
        int frame = 0;
        while (frame < TotalFrames)
        {
            long phys = (long)frame * FrameSize;
            long addr = FrameMetaAddr(phys);
            int word = ReadU32(addr);
            int rc = word & FM_REFCOUNT_MASK;
            int isFree = (Bitmap[frame / 32] >> (frame % 32)) & 1;
            int fl = word & ~(FM_SCRATCH_MAX << FM_SCRATCH_SHIFT);
            if (isFree != 0)
            {
                free = free + 1;
                if ((word & FM_RESERVED) != 0)
                    bad = bad + VerifyFail("reserved frame marked free", phys, 0);
                if (rc != 0)
                    bad = bad + VerifyFail("free frame has refcount", phys, rc);
                if ((fl & ~(FM_POISONED | FM_RESERVED | FM_REFCOUNT_MASK)) != 0)
                    bad = bad + VerifyFail("free frame has flags", phys, fl);
                // I5, spot check (a full compare per free frame is a whole
                // RAM read): first, middle and last dword still poison.
                if (PoisonFrames != 0 && (word & FM_POISONED) != 0
                    && (ReadU32(phys) != FramePoison || ReadU32(phys + 2048) != FramePoison
                        || ReadU32(phys + 4092) != FramePoison))
                    bad = bad + VerifyFail("free frame written after free", phys, 0);
            }
            else if ((word & FM_RESERVED) != 0)
            {
                if (rc != 0)
                    bad = bad + VerifyFail("reserved frame has refcount", phys, rc);
            }
            else
            {
                if (rc == 0)
                    bad = bad + VerifyFail("allocated frame with refcount 0", phys, 0);
                if ((word & FM_POISONED) != 0)
                    bad = bad + VerifyFail("allocated frame still marked poisoned", phys, 0);
            }
            if (((word >> FM_SCRATCH_SHIFT) & FM_SCRATCH_MAX) != 0)
                WriteU32(addr, word & ~(FM_SCRATCH_MAX << FM_SCRATCH_SHIFT));
            frame = frame + 1;
        }
        if (free != FreeCount)
            bad = bad + VerifyFail("FreeCount != free bits", free, FreeCount);
        // Every ownership misuse ever refused (double free, ...) is a
        // kernel bug even though it was stopped: every Verify reports it.
        if (FrameBugs != 0)
            bad = bad + VerifyFail("frame ownership misuse refused", FrameBugs, FrameBugLastKind);

        int pid = 0;
        while (pid < Process.SlotCap)
        {
            long cr3 = Process.GetCr3(pid);
            if (cr3 != 0 && Process.GetState(pid) != Process.STATE_EMPTY && VerifySeen(pid, cr3) == 0)
                bad = bad + Paging.VerifyAddressSpace(cr3);
            pid = pid + 1;
        }

        long zero = VMA.GetZeroFrame();
        frame = 0;
        while (frame < TotalFrames)
        {
            long phys = (long)frame * FrameSize;
            long addr = FrameMetaAddr(phys);
            int word = ReadU32(addr);
            int refs = (word >> FM_SCRATCH_SHIFT) & FM_SCRATCH_MAX;
            if (refs != 0)
            {
                int expect = refs;
                if (phys == zero)
                    expect = refs + 1;
                expect = expect + PageCache.Holds(phys);     // the page cache's own reference
                int rc = word & FM_REFCOUNT_MASK;
                if (refs < FM_SCRATCH_MAX && rc != expect)
                    bad = bad + VerifyFail("refcount != user PTE references", phys, rc);
                WriteU32(addr, word & ~(FM_SCRATCH_MAX << FM_SCRATCH_SHIFT));
            }
            frame = frame + 1;
        }
        X64.RestoreFlags(flags);
        return bad;
    }

    // Verify: 1 iff an earlier slot has this address space - the threads of a
    // program share one, a vfork child borrows its parent's: its pages are
    // counted once
    private static int VerifySeen(int pid, long cr3)
    {
        int p = 0;
        while (p < pid)
        {
            if (Process.GetCr3(p) == cr3 && Process.GetState(p) != Process.STATE_EMPTY)
                return 1;
            p = p + 1;
        }
        return 0;
    }

    /// <summary>For Paging.VerifyAddressSpace: 0 if phys is a live
    /// (allocated, not Reserved, RefCount >= 1) frame, else a violation
    /// already reported.</summary>
    public static int VerifyLiveFrame(string what, long phys)
    {
        if (phys <= 0 || phys >= PhysMemSize)
            return VerifyFail(what, phys, -1);
        int frame = (int)(phys / FrameSize);
        int word = ReadU32(FrameMetaAddr(phys));
        if (((Bitmap[frame / 32] >> (frame % 32)) & 1) != 0)
            return VerifyFail(what, phys, -2);  // mapped but free
        if ((word & FM_RESERVED) != 0)
            return VerifyFail(what, phys, -3);  // mapped reserved frame
        if ((word & FM_REFCOUNT_MASK) == 0)
            return VerifyFail(what, phys, -4);  // mapped, no owner
        return 0;
    }

    /// <summary>For Paging.VerifyAddressSpace: one more user PTE maps phys.</summary>
    public static void VerifyCountRef(long phys)
    {
        if (phys <= 0 || phys >= PhysMemSize)
            return;
        long addr = FrameMetaAddr(phys);
        int word = ReadU32(addr);
        int refs = (word >> FM_SCRATCH_SHIFT) & FM_SCRATCH_MAX;
        if (refs < FM_SCRATCH_MAX)
            WriteU32(addr, (word & ~(FM_SCRATCH_MAX << FM_SCRATCH_SHIFT)) | ((refs + 1) << FM_SCRATCH_SHIFT));
    }

    // Always returns 1 (one violation); prints it while under the cap.
    public static int VerifyFail(string what, long a, long b)
    {
        if (verifyReports < 16)
        {
            verifyReports = verifyReports + 1;
            // A violation is a kernel bug: always shown, not only in DebugMode.
            int quiet = 1;
            if (Terminal.DebugMode)
                quiet = 0;
            Terminal.DebugMode = true;
            Terminal.Write("MEM VERIFY: ");
            Terminal.Write(what);
            Terminal.Write(" 0x");
            Terminal.WriteHex(a, 12);
            Terminal.Write(" ");
            Terminal.WriteHex(b, 12);
            Terminal.WriteLine();
            if (quiet != 0)
                Terminal.DebugMode = false;
        }
        return 1;
    }

    /// <summary>
    /// True iff phys's frame is permanently excluded from AllocFrame (low
    /// memory, a real E820-reserved region, a boot module, or this table's
    /// own backing frames) - set once, at boot, by MarkRangeUsed. The
    /// ownership API already refuses Reserved frames (IsTrackedFrame).
    /// </summary>
    public static int IsFrameReserved(long phys)
    {
        if (phys < 0 || phys >= PhysMemSize)
            return 0;
        return (ReadU32(FrameMetaAddr(phys)) & FM_RESERVED) != 0 ? 1 : 0;
    }
}
