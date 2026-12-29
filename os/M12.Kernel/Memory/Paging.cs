namespace M12.Kernel;
using X64 = M12.Arch.Common.X64;

/// <summary>
/// Page tables 4KB + MapPage / UnmapPage + demand paging.
/// Boot: identity-map 1GB with 2MB pages.
/// MapPage splits a huge page into 512 4KB PTEs if needed.
/// </summary>
public static class Paging
{
    public const int CR0_WP = 1 << 16;     // CR0: ring 0 obeys read-only pages too

    public const int Present = 1;
    public const int Writable = 2;
    public const int User = 4;
    public const int Huge = 0x80;          // PS bit (2MB)
    // (W^X): a software-only marker, not a real PTE bit - PTE bit 9 is
    // "available for OS use" per the AMD64 architecture spec (never
    // interpreted by hardware), so it can't collide with Present/Writable/
    // User/Huge above. Every PTE-writing site below strips this bit out of
    // the value it actually writes and instead sets the REAL no-execute
    // bit (63) via NxBit.
    public const int NoExecute = 0x200;
    // PWT / PCD: device registers (MMIO BARs) are mapped uncached - every
    // access reaches the device, in program order (Core/PCI.cs)
    public const int WriteThrough = 0x08;
    public const int CacheDisable = 0x10;
    // (COW): another software-only marker, PTE bit 10 - also "available
    // for OS use", also confirmed unused elsewhere in this file. Unlike
    // NoExecute, this needs NO translation to a different real bit at
    // write time - hardware ignores bits 9-11 entirely, so it just passes
    // through MapPage's/AddressSpace.Protect's existing flags-OR logic
    // untouched. Marks a Present-but-not-Writable page whose write fault
    // should be resolved (allocate+copy+remap) instead of killing the
    // process - see IsCowPage/ResolveCowPage/ResolveCowRange below and
    // HandleFault's own use of them.
    public const int Cow = 0x400;
    // (MAP_SHARED): software PTE bit 11 - a page of a shared mapping
    // (anonymous MAP_SHARED, or a file page from the page cache, PageCache.cs).
    // Its frame has several owners AND is writable in each of them on
    // purpose: fork shares it as is (no COW), mprotect sets Writable
    // directly, Verify accepts the multi-owner writable mapping.
    public const int Shared = 0x800;
    // hardware: the CPU sets it on the first write through the PTE (dirty
    // file pages for write-back, PageCache.CollectDirty)
    public const int Dirty = 0x40;
    public const int DefaultFlags = Present | Writable;

    // 64-bit physical addressing: a PTE/PDE/PDPTE/PML4E is
    // now stored/read as ONE genuine 64-bit value via Memory.ReadU64/
    // WriteU64, replacing the old lo/hi-32-bit-split-with-NxBitHigh hack
    // (bit 63 used to have to land in a separate high dword because every
    // entry was two Memory.ReadU32/WriteU32 calls). -9223372036854775808L
    // is bit 63 set, nothing else (same "plain literal, avoid relying on
    // an unchecked cast or a BCL static field this compiler subset may not
    // resolve" reasoning NxBitHigh used to state for its int form) - OR it
    // directly into the 64-bit entry.
    public const long NxBit = -9223372036854775808L;

    // Physical-address field of a PTE/PDE/PDPTE/PML4E: bits 12-51 (4K) or
    // 21-51 (2MB huge PDE). Must be used instead of `& -4096L` when
    // extracting an address from an entry - -4096L also keeps bits 52-63,
    // including NX (bit 63), so an NX entry came back as a non-canonical
    // "address" and the first kernel access through it #GP'd. Latent until
    // ELF image pages first carried NX (the W^X linker split): both that
    // change hit it on boot.
    // Plain decimal literals, same reasoning as NxBit above.
    public const long PhysMask = 4503599627366400L;       // 0x000FFFFFFFFFF000
    public const long HugePhysMask = 4503599625273344L;   // 0x000FFFFFFFE00000

    // Boot.asm now identity-maps this many PDPT entries (1GB each) -
    // MUST stay in sync with boot.asm's own PD-table count (Boot/boot.asm,
    // setup_page_tables) and Memory.MaxPhysMemSize (IdentityMapPdptEntries
    // * 1GB must equal MaxPhysMemSize). These can't literally share a
    // symbol - boot.asm is assembled before any C# exists - so this is a
    // loud, cross-referenced constant the same way Memory.ReservedEnd
    // cross-references Process's own copy of that number.
    public const int IdentityMapPdptEntries = M12.Abi.KernelConstants.IDENTITY_MAP_PDPT_ENTRIES;

    private const int PageSize = M12.Abi.KernelConstants.PAGE_SIZE;
    private const int HugeSize = M12.Abi.KernelConstants.HUGE_PAGE_SIZE; // 2MB

    // Demand region: first access -> AllocFrame + Map
    /// <summary>The kernel demand-paging demo page (Initialize unmaps its
    /// identity mapping). Its physical frame is reserved (Memory.Initialize):
    /// the kernel reaches that frame only through this virtual address,
    /// which a fault remaps to some other frame.</summary>
    public const int DemandPage = 0x2000000;   // 32MB
    private static int DemandStart;
    private static int DemandEnd;

    public static void Initialize()
    {
        long cr3 = X64.ReadCR3();
        if (cr3 == 0)
        {
            Terminal.WriteLine("Paging: WARNING CR3=0");
            return;
        }

        // We unmap one page at 32MB so demand paging can be tested
        // (after split from a huge page)
        DemandStart = DemandPage;
        DemandEnd = DemandStart + PageSize;

        // First map with 4KB (split), then unmap so it's not present
        long phys = Memory.AllocFrame();
        if (phys != 0)
        {
            MapPage(DemandStart, phys, DefaultFlags);
            UnmapPage(DemandStart);
            // We don't keep phys — demand will Alloc again
            Memory.ReleaseFrame(phys);
        }

        Terminal.WriteLine("Paging: 4K map/unmap + demand region ready");
    }

    /// <summary>
    /// Maps virt -> phys with flags. Splits a huge page if needed.
    /// Output: 0 = success, -1 = failure (missing PML4/PDPT or page-table
    /// allocation failed) — the caller must free the pre-allocated frame itself.
    /// </summary>
    public static int MapPage(long virt, long phys, int flags)
    {
        return MapPageIn(X64.ReadCR3(), virt, phys, flags);
    }

    private static int sharedPtRefusals;     // user pages refused in a shared table (must stay 0)
    private static int cowReused;            // COW breaks of a frame this space alone held: made writable in place
    private static int cowCopied;            // ... of a shared one: copied

    /// <summary>COW breaks: what 0 made writable in place (the last sharer), 1 copied.</summary>
    public static int CowBreaks(int what)
    {
        return what == 0 ? cowReused : cowCopied;
    }

    /// <summary>User pages refused because their table is shared by every
    /// address space (the kernel's, AddressSpace.SharedKernelPt): must stay 0.</summary>
    public static int SharedPtRefusals()
    {
        return sharedPtRefusals;
    }

    /// <summary>A PDPT entry of the high window (AddressSpace.HighBase..HighEnd,
    /// 64-bit plan step 4.3) is the space's own: its PD is made the first time
    /// a page is mapped there (zeroed, User - the PTEs decide), and freed with
    /// the space (AddressSpace.Free walks every PDPT entry). Returns the new
    /// entry, or 0: not the high window (no PD is ever made elsewhere - the
    /// GBs below come from AddressSpace.Create) or no frame.</summary>
    private static long HighPd(long pdpteAddr, long virt)
    {
        if (virt < AddressSpace.HighBase || virt >= AddressSpace.HighEnd)
            return 0;
        long pd = Memory.AllocFrame();
        if (pd == 0)
            return 0;
        Memory.ZeroPage(pd);
        long e = pd | Present | Writable | User;
        Memory.WriteU64(pdpteAddr, e);
        return e;
    }

    /// <summary>The page table (physical) holding virt's entry in the
    /// address space cr3, made if missing - MapPageIn's PDE step alone (a
    /// huge PDE is split, a user mapping gets User on the PDE). 0 = no
    /// table and none could be made (or it is shared: no user page there).
    /// For a caller that writes many entries of one table itself
    /// (AddressSpace.CloneRange: one walk a 2 MB piece, not one a page).</summary>
    public static long PtIn(long cr3, long virt, int user)
    {
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return 0;
        long pdpte = Memory.ReadU64((pml4e & PhysMask) + ((virt >> 30) & 511) * 8);
        if ((pdpte & Present) == 0)
            pdpte = HighPd((pml4e & PhysMask) + ((virt >> 30) & 511) * 8, virt);
        if ((pdpte & Present) == 0)
            return 0;
        long pd = pdpte & PhysMask;
        if (Memory.RefCountOf(pd) > 1)
        {
            sharedPtRefusals = sharedPtRefusals + 1;   // the kernel's shared PD: never written through a space
            return 0;
        }
        long pdIndex = (virt >> 21) & 511;
        long pde = Memory.ReadU64(pd + pdIndex * 8);
        int pdeFlags = Present | Writable;
        if (user != 0)
            pdeFlags = pdeFlags | User;
        long pt;
        if ((pde & Present) != 0 && (pde & Huge) != 0)
        {
            pt = SplitHugePage(pd, (int)pdIndex, pde);
            if (pt == 0)
                return 0;
            Memory.WriteU64(pd + pdIndex * 8, pt | (long)pdeFlags);
        }
        else if ((pde & Present) != 0)
        {
            pt = pde & PhysMask;
            if (user != 0 && Memory.RefCountOf(pt) > 1)
            {
                sharedPtRefusals = sharedPtRefusals + 1;   // (as MapPageIn)
                return 0;
            }
            if (user != 0 && (pde & User) == 0)
                Memory.WriteU64(pd + pdIndex * 8, pde | User);
        }
        else
        {
            pt = Memory.AllocFrame();
            if (pt == 0)
                return 0;
            Memory.ZeroPage(pt);
            Memory.WriteU64(pd + pdIndex * 8, pt | (long)pdeFlags);
        }
        return pt;
    }

    /// <summary>Pages MapRangeTo mapped in its last call.</summary>
    public static int MappedByRange;

    /// <summary>Every not-present page of [start, end) in cr3 maps phys
    /// (flags as MapPageIn's) - one table walk a 2 MB piece (PtIn), not
    /// one a page; a present page is left as it is. No TLB work: a
    /// not-present entry is never cached. Returns end, or the page where no
    /// table could be had (MappedByRange: the pages mapped before it). Used
    /// for the heap's zero-frame pages (Process.Sbrk).</summary>
    public static long MapRangeTo(long cr3, long start, long end, long phys, int flags)
    {
        MappedByRange = 0;
        flags = flags | Present;
        long entry = (phys & PhysMask) | (long)(flags & ~NoExecute);
        if ((flags & NoExecute) != 0)
            entry = entry | NxBit;
        int user = (flags & User) != 0 ? 1 : 0;
        long page = start & -4096;
        while (page < end)
        {
            long pt = PtIn(cr3, page, user);
            if (pt == 0)
                return page;
            long stop = (page & -0x200000) + 0x200000;
            if (stop > end || stop <= 0)
                stop = end;
            while (page < stop)
            {
                long a = pt + ((page >> 12) & 511) * 8;
                if ((Memory.ReadU64(a) & Present) == 0)
                {
                    Memory.WriteU64(a, entry);
                    MappedByRange = MappedByRange + 1;
                }
                page = page + 4096;
            }
        }
        return end;
    }

    /// <summary>MapPage in the address space cr3, active here or not: its
    /// tables are reached by physical address, so no CR3 switch (without
    /// PCID each one flushes the TLB - AddressSpace.Map switched twice a
    /// page: most of a fork's address-space clone, `test spawnbench`).
    /// Another CPU running cr3 drops an old entry (TLBShootdown); this
    /// one holds none of a space it does not run (no PCID, no global
    /// user pages: the switch away flushed them).</summary>
    public static int MapPageIn(long cr3, long virt, long phys, int flags)
    {
        virt = virt & -4096;
        phys = phys & PhysMask;
        flags = flags | Present;

        // PML4 index is always 0 for addresses below 512GB in the current identity mapping
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return -1;
        long pdpt = pml4e & PhysMask;

        long pdptIndex = (virt >> 30) & 511;   // 1GB window
        long pdpte = Memory.ReadU64(pdpt + pdptIndex * 8);
        if ((pdpte & Present) == 0)
            pdpte = HighPd(pdpt + pdptIndex * 8, virt);
        if ((pdpte & Present) == 0)
            return -1;
        long pd = pdpte & PhysMask;
        if (Memory.RefCountOf(pd) > 1)
        {
            // the kernel's template PD, shared by every space
            // (AddressSpace.Create): nothing is mapped through it
            sharedPtRefusals = sharedPtRefusals + 1;
            return -1;
        }

        long pdIndex = (virt >> 21) & 511;     // 2MB window
        long pde = Memory.ReadU64(pd + pdIndex * 8);

        long pt;
        int pdeFlags = Present | Writable;
        if ((flags & User) != 0)
            pdeFlags = pdeFlags | User;

        if ((pde & Present) != 0 && (pde & Huge) != 0)
        {
            // Split 2MB huge page into 512 PTEs
            pt = SplitHugePage(pd, (int)pdIndex, pde);
            if (pt == 0)
                return -1;
            // SplitHugePage wrote PDE without User — fix for Ring3 walks
            Memory.WriteU64(pd + pdIndex * 8, pt | (long)pdeFlags);
        }
        else if ((pde & Present) != 0)
        {
            pt = pde & PhysMask;
            // a user page never goes into a table every space shares (the
            // kernel's: AddressSpace.SharedKernelPt - one reference a space)
            if ((flags & User) != 0 && Memory.RefCountOf(pt) > 1)
            {
                sharedPtRefusals = sharedPtRefusals + 1;
                return -1;
            }
            // Ensure User bit on existing PDE when mapping user pages
            if ((flags & User) != 0 && (pde & User) == 0)
                Memory.WriteU64(pd + pdIndex * 8, pde | User);
        }
        else
        {
            // Empty PDE — create a new PT
            pt = Memory.AllocFrame();
            if (pt == 0)
                return -1;
            Memory.ZeroPage(pt);
            // Explicit (long) cast - pdeFlags is always small/non-
            // negative (Present|Writable[|User], max 7), so sign- vs zero-
            // extend is a non-issue here, but the explicit cast documents
            // that and silences CS0675 (bitwise-or on an implicitly
            // sign-extended operand).
            Memory.WriteU64(pd + pdIndex * 8, pt | (long)pdeFlags);
        }

        long ptIndex = (virt >> 12) & 511;
        // (W^X): NoExecute (see its own doc comment above) is a
        // software marker, not a real PTE bit - strip it out of what
        // actually gets OR'd with phys, and translate it into the real NX
        // bit (63) instead. : now a single 64-bit WriteU64 instead of
        // a lo/hi WriteU32 pair.
        long entry = phys | (long)(flags & ~NoExecute);
        if ((flags & NoExecute) != 0)
            entry = entry | NxBit;
        long was = Memory.ReadU64(pt + ptIndex * 8);
        // Another frame in place of one that may be in a TLB (a copy-on-write
        // break): the old entry gone from every CPU first, then the new one, as
        // Linux (wp_page_copy). Written over it, a CPU that walked the tables
        // wrote to the new frame while one not shot down yet still read the old:
        // a thread saw a count another had published and not the data written
        // before it (`test threads` 142). A CPU that faults in between
        // waits for the kernel lock and finds the new entry (AllowsUserAccess).
        if ((was & Present) != 0 && (was & PhysMask) != phys)
        {
            Memory.WriteU64(pt + ptIndex * 8, 0);
            Memory.Invlpg(virt);
            TLBShootdown.Page(cr3, virt);
            was = 0;
        }
        Memory.WriteU64(pt + ptIndex * 8, entry);
        Memory.Invlpg(virt);
        if ((was & Present) != 0)
            TLBShootdown.Page(cr3, virt);   // other CPUs holding the old one (stage 7)
        return 0;
    }

    /// <summary>
    /// Removes the mapping (turns off Present).
    /// </summary>
    public static void UnmapPage(long virt)
    {
        UnmapPageIn(X64.ReadCR3(), virt);
    }

    /// <summary>UnmapPage in the address space cr3 (see MapPageIn).</summary>
    public static void UnmapPageIn(long cr3, long virt)
    {
        virt = virt & -4096;

        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return;
        long pdpt = pml4e & PhysMask;

        long pdptIndex = (virt >> 30) & 511;
        long pdpte = Memory.ReadU64(pdpt + pdptIndex * 8);
        if ((pdpte & Present) == 0)
            return;
        long pd = pdpte & PhysMask;

        long pdIndex = (virt >> 21) & 511;
        long pde = Memory.ReadU64(pd + pdIndex * 8);
        if ((pde & Present) == 0)
            return;

        if ((pde & Huge) != 0)
        {
            // To unmap one page from a huge page, it must first be split
            long pt = SplitHugePage(pd, (int)pdIndex, pde);
            if (pt == 0)
                return;
            long ptIndex = (virt >> 12) & 511;
            Memory.WriteU64(pt + ptIndex * 8, 0);
            Memory.Invlpg(virt);
            TLBShootdown.Page(cr3, virt);
            return;
        }

        long pt2 = pde & PhysMask;
        long ptIdx = (virt >> 12) & 511;
        long was = Memory.ReadU64(pt2 + ptIdx * 8);
        Memory.WriteU64(pt2 + ptIdx * 8, 0);
        Memory.Invlpg(virt);
        if ((was & Present) != 0)
            TLBShootdown.Page(cr3, virt);         // before the caller frees the frame
    }

    /// <summary>
    /// Page Fault handler - called from isr.asm. inUaccess = 1 for a ring-0
    /// fault inside the user-access routines (x64.asm, UserCopy).
    /// cr2: the whole fault address (isr.asm FAULT_ADDRESS).
    /// Output: 0 = handled (retry the instruction), 1 = fatal (panic),
    /// 2 = kill the ring-3 process, 3 = user-access fault: resume at
    /// m12_uaccess_fixup (the copy returns -1, the syscall EFAULT).
    /// </summary>
    public static int HandleFault(long cr2, int errorCode, int inUaccess)
    {
        Bkl.HoldForEntry(3);                    // `test bkltop`: a page fault
        // Bit 2 is U/S: 1 means the fault originated in Ring 3.
        int fromUser = (errorCode & 4) != 0 ? 1 : 0;

        // Past what the walkers can name (AddressSpace.WalkLimit): in nobody's
        // memory - walked, it would be taken for the page 512 GB lower. Ring 3
        // dies of it; ring 0 (a uaccess copy's kernel operand, any other access)
        // is a kernel bug.
        if (cr2 < 0 || cr2 >= AddressSpace.WalkLimit)
            return fromUser != 0 ? 2 : 1;

        if (fromUser != 0)
        {
            // (COW): a write to a Present-but-not-Writable page carrying
            // the Cow marker is a legitimate copy-on-write fault, not a
            // real violation - resolve it and retry instead of killing
            // the process. errorCode bit0=Present, bit1=Write; every
            // other Ring-3 fault (not-present, or a present non-Cow page -
            // a genuine violation, e.g. the demand-paging demo's own
            // "don't let Ring-3 touch it" guard this replaces) still falls
            // through to the kill return below unchanged. Safe against
            // reentrancy/preemption mid-resolve: #PF is an interrupt gate
            // (IF cleared for the whole handler, see idt.asm) and isr.asm
            // has taken the big kernel lock (another CPU's fault on the same
            // page waits: AllowsUserAccess below) - nothing in this branch
            // may itself enable interrupts or block.
            if ((errorCode & 3) == 3)
            {
                long faultVirt = cr2 & -4096;
                long pt0 = Prof.Now();
                if (IsCowPage(faultVirt) != 0 && ResolveCowPage(faultVirt) != 0)
                {
                    VMA.CheckCowFault(Process.MemOf(Process.GetCurrentId()), faultVirt);
                    Prof.Add(11, pt0);
                    return 0; // isr.asm's existing iretq path resumes the faulting instruction
                }
            }
            // SMP: two threads wrote one copy-on-write page at once and the
            // other CPU resolved it while this fault waited for the kernel
            // lock (test cthread group 12 died of this on 8 CPUs) - the
            // page allows the access now: retry it.
            if (AllowsUserAccess(cr2, errorCode) != 0)
            {
                Memory.Invlpg(cr2 & -4096);
                return 0;
            }
            return 2;
        }

        // Ring 0 inside UserCopy's access routines: an expected fault on a
        // user address - the mapping may have changed since any earlier
        // check (TOCTOU), or there never was one. A write to a still
        // copy-on-write page gets its private copy and is retried, exactly
        // like the ring-3 case above; anything else becomes EFAULT through
        // the fixup. A fault on the routine's KERNEL operand (cr2 outside
        // the current process's user windows) is a kernel bug: fatal.
        if (inUaccess != 0)
        {
            if (UserAccess.UserWindowEnd(cr2) == 0 || UserAccess.IsUaccessUserFault(cr2) == 0)
                return 1;
            if ((errorCode & 3) == 3)
            {
                long uVirt = cr2 & -4096;
                if (IsCowPage(uVirt) != 0 && ResolveCowPage(uVirt) != 0)
                {
                    VMA.CheckCowFault(Process.MemOf(Process.GetCurrentId()), uVirt);
                    return 0;
                }
            }
            // resolved by another CPU meanwhile (see the ring-3 case)
            if (AllowsUserAccess(cr2, errorCode) != 0)
            {
                Memory.Invlpg(cr2 & -4096);
                return 0;
            }
            UserAccess.NoteUaccessFault();
            return 3;
        }

        // Ring 0 anywhere else. A protection fault (Present) is fatal -
        // with CR0.WP=1 a write to a read-only or copy-on-write user page
        // lands here, and COW is deliberately NOT resolved: every
        // legitimate kernel access to user memory runs in UserCopy's
        // routines (handled above), so getting here means a path bypassed
        // them. isr.asm panics ("WRITE-PROTECT VIOLATION"), except for
        // SYS_WP_TEST's one recoverable probe store.
        // Only not-present faults are eligible for the kernel demand demo.
        if ((errorCode & 1) != 0)
            return 1;
        if (cr2 < DemandStart || cr2 >= DemandEnd)
            return 1;

        long virt = cr2 & -4096;
        long phys = Memory.AllocFrame();
        if (phys == 0)
            return 1;

        if (MapPage(virt, phys, DefaultFlags) != 0)
        {
            Memory.FreeFrame(phys);
            return 1;
        }
        return 0;
    }

    /// <summary>
    /// Raw PML4->PDPT->PD->PT walk off the CURRENTLY loaded CR3 (matching
    /// MapPage's own convention - a page fault always concerns the
    /// currently-running process, no cr3 param needed). Returns the raw
    /// 64-bit PTE value, or 0 if any level is absent. Rejects a huge PDE
    /// (returns 0) rather than misreading its low bits as a PT pointer -
    /// no user mapping is huge today (AddressSpace.Create excludes every
    /// user window from the kernel's huge-page clone), but this is cheap
    /// to guard and expensive to debug if skipped.
    /// </summary>
    private static long ReadCurrentPte(long virt)
    {
        long cr3 = X64.ReadCR3();
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return 0;
        long pdpt = pml4e & PhysMask;
        long pdpte = Memory.ReadU64(pdpt + ((virt >> 30) & 511) * 8);
        if ((pdpte & Present) == 0)
            return 0;
        long pd = pdpte & PhysMask;
        long pde = Memory.ReadU64(pd + ((virt >> 21) & 511) * 8);
        if ((pde & Present) == 0)
            return 0;
        if ((pde & Huge) != 0)
            return 0;
        long pt = pde & PhysMask;
        return Memory.ReadU64(pt + ((virt >> 12) & 511) * 8);
    }

    /// <summary>1 iff the current tables already allow this ring-3 access
    /// (errorCode: bit1 write, bit4 instruction fetch) at every level -
    /// the fault is stale: the page changed after it was taken (another
    /// thread of the process, on another CPU, resolved the same
    /// copy-on-write page first, or mapped it) or this CPU's TLB still
    /// held the old entry. A reserved-bit fault (bit3) never is.</summary>
    public static int AllowsUserAccess(long virt, int errorCode)
    {
        if ((errorCode & 8) != 0)
            return 0;
        long need = Present | User;
        if ((errorCode & 2) != 0)
            need = need | Writable;
        long cr3 = X64.ReadCR3();
        long e = Memory.ReadU64(cr3 & PhysMask);       // PML4 entry 0: user space is below 2GB
        long all = e;
        long nx = e & NxBit;
        if ((e & Present) == 0)
            return 0;
        e = Memory.ReadU64((e & PhysMask) + ((virt >> 30) & 511) * 8);
        all = all & e;
        nx = nx | (e & NxBit);
        if ((e & Present) == 0 || (e & Huge) != 0)
            return 0;
        e = Memory.ReadU64((e & PhysMask) + ((virt >> 21) & 511) * 8);
        all = all & e;
        nx = nx | (e & NxBit);
        if ((e & Present) == 0 || (e & Huge) != 0)
            return 0;
        e = Memory.ReadU64((e & PhysMask) + ((virt >> 12) & 511) * 8);
        all = all & e;
        nx = nx | (e & NxBit);
        if ((all & need) != need)
            return 0;
        if ((errorCode & 16) != 0 && nx != 0)
            return 0;
        return 1;
    }

    /// <summary>True iff virt's current page is Present, not already
    /// Writable, and carries the Cow marker - i.e. a legitimate
    /// copy-on-write page, not a genuine read-only mapping.</summary>
    public static int IsCowPage(long virt)
    {
        long pte = ReadCurrentPte(virt & -4096);
        if (pte == 0)
            return 0;
        if ((pte & Writable) != 0)
            return 0;
        return (pte & Cow) != 0 ? 1 : 0;
    }

    /// <summary>
    /// Caller must have already confirmed IsCowPage(virt)==1. Allocates a
    /// fresh private frame, copies the shared frame's content into it,
    /// remaps Present|Writable|User (+NoExecute preserved from the
    /// original), releases this page's reference to the old shared frame.
    /// Returns 0 only on allocation/mapping failure (ENOMEM-equivalent).
    /// </summary>
    public static int ResolveCowPage(long virt)
    {
        virt = virt & -4096;
        long pte = ReadCurrentPte(virt);
        long oldPhys = pte & PhysMask;
        int newFlags0 = Present | Writable | User;
        if ((pte & NxBit) != 0)
            newFlags0 = newFlags0 | NoExecute;
        // The last sharer (its other side exited or exec'd - fork + exec, a
        // child gone): the frame is this space's alone, so it becomes
        // writable in place - no frame, no copy (as Linux's do_wp_page reuse).
        // A frame the page cache still holds has the cache's own reference
        // (PageCache: "the cache's own"), the zero frame its permanent
        // floor: both are 2 or more and copied as before.
        if (Memory.RefCountOf(oldPhys) == 1 && oldPhys != VMA.GetZeroFrame())
        {
            if (MapPage(virt, oldPhys, newFlags0) != 0)
                return 0;
            cowReused = cowReused + 1;
            return 1;
        }
        cowCopied = cowCopied + 1;
        long newPhys = Memory.AllocFrame();
        if (newPhys == 0)
            return 0;
        Memory.CopyPage(oldPhys, newPhys);
        int newFlags = Present | Writable | User;
        if ((pte & NxBit) != 0)
            newFlags = newFlags | NoExecute;
        if (MapPage(virt, newPhys, newFlags) != 0)
        {
            Memory.FreeFrame(newPhys);
            return 0;
        }
        Memory.ReleaseFrame(oldPhys);
        return 1;
    }

    /// <summary>
    /// Resolve every still-COW page in [ptr, ptr+len) - called from
    /// UserAccess.IsValidUserBufferForWrite before the kernel writes into
    /// a user buffer under the user's own CR3 at ring 0. With CR0.WP=1 a
    /// ring-0 write to a still-COW page faults, and HandleFault does NOT
    /// resolve COW for ring-0 faults (a kernel write that gets there
    /// skipped UserCopy - a bug, so it panics); this is the one place a
    /// kernel write's COW copy is made. Mirrors
    /// AddressSpace.IsUserRangeMapped's page-walk shape.
    /// Caller (UserAccess) has already overflow-checked ptr/len.
    /// </summary>
    public static int ResolveCowRange(long ptr, int len)
    {
        if (len <= 0)
            return 1;
        long page = ptr & -Memory.FrameSize;
        long end = ptr + len;
        int resolved = 0;
        while (page < end)
        {
            if (IsCowPage(page) != 0)
            {
                if (ResolveCowPage(page) == 0)
                    return 0;
                resolved = resolved + 1;
            }
            page = page + Memory.FrameSize;
        }
        // A kernel-mode write into a COW page is a COW fault resolved early.
        if (resolved != 0)
            VMA.Check(Process.MemOf(Process.GetCurrentId()), VMA.OP_COWFAULT);
        return 1;
    }

    // ---- internal ----

    /// <summary>
    /// Replaces the PDE for a huge page with a PT full of 4KB entries.
    /// Output: PT address or 0.
    /// </summary>
    private static long SplitHugePage(long pd, int pdIndex, long pde)
    {
        long hugePhys = pde & HugePhysMask;   // 2MB base
        long pt = Memory.AllocFrame();
        if (pt == 0)
            return 0;

        Memory.ZeroPage(pt);

        int i = 0;
        while (i < 512)
        {
            long entry = (hugePhys + i * PageSize) | Present | Writable;
            Memory.WriteU64(pt + i * 8, entry);
            i = i + 1;
        }

        // Replace the PDE with the new PT (without the Huge bit)
        Memory.WriteU64(pd + pdIndex * 8, pt | Present | Writable);
        return pt;
    }

    /// <summary>The 2 MB pages of the identity map in [from, to) uncached (PCD | PWT)
    /// - device registers: PciConfig.Initialize, at boot, before any address
    /// space shares these tables (AddressSpace.EnsureKernelTemplate copies
    /// the entries as they are) and before the APs run on them.</summary>
    public static void SetUncached(long from, long to)
    {
        long cr3 = X64.ReadCR3();
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return;
        long pdpt = pml4e & PhysMask;
        long at = from & -(long)HugeSize;
        while (at < to)
        {
            int pi = (int)(at >> 30);
            if (pi >= IdentityMapPdptEntries)
                break;
            long pdpte = Memory.ReadU64(pdpt + pi * 8L);
            if ((pdpte & Present) != 0)
            {
                long e = (pdpte & PhysMask) + ((at >> 21) & 511) * 8;
                long pde = Memory.ReadU64(e);
                if ((pde & Present) != 0 && (pde & Huge) != 0)
                    Memory.WriteU64(e, pde | CacheDisable | WriteThrough);
            }
            at = at + HugeSize;
        }
        X64.WriteCR3(cr3);
    }

    /// <summary>The identity map's 2 MB page at h (2 MB aligned) as 512 4 KB
    /// entries, each its own memory type: WB if PciConfig.PageIsRam (the
    /// memory map's RAM), else UC (PCD | PWT) - the framebuffer's 2 MB pages
    /// that hold RAM and device memory both (PciConfig.FramebufferPages).
    /// Boot only, as SetUncached: before any address space
    /// shares these tables and before the APs run on them. 1, or 0 (not a
    /// huge page, no frame for the table).</summary>
    public static int SplitIdentity(long h)
    {
        long cr3 = X64.ReadCR3();
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return 0;
        int pi = (int)(h >> 30);
        if (pi >= IdentityMapPdptEntries)
            return 0;
        long pdpte = Memory.ReadU64((pml4e & PhysMask) + pi * 8L);
        if ((pdpte & Present) == 0)
            return 0;
        int r = SplitTyped(pdpte & PhysMask, (int)((h >> 21) & 511), h, PciConfig.RamBases, PciConfig.RamLengths, PciConfig.RamCount);
        X64.WriteCR3(cr3);                       // no global pages (boot.asm: CR4.PGE off) - every entry flushed
        return r;
    }

    // pd's huge entry idx (mapping h) replaced by a table of 512 4 KB entries:
    // the huge entry's access bits (Present, Writable, User, Global, NX) on
    // each, the type its own - WB on RAM by the map given (FbCache.PageRam:
    // PciConfig's for the identity map, a made-up one in the self-test), UC
    // (PCD | PWT) on the rest (the huge entry's PCD / PWT / PAT not carried).
    // 1, or 0.
    private static int SplitTyped(long pd, int idx, long h, long[] bases, long[] lengths, int n)
    {
        long pde = Memory.ReadU64(pd + idx * 8);
        if ((pde & Present) == 0 || (pde & Huge) == 0 || (pde & HugePhysMask) != h)
            return 0;
        long pt = Memory.AllocFrame();
        if (pt == 0)
            return 0;
        long keep = pde & (NxBit | 0x100L | User | Writable | Present);
        int i = 0;
        while (i < 512)
        {
            long p = h + (long)i * PageSize;
            long f = keep;
            if (M12.CoreLib.FbCache.PageRam(p, bases, lengths, n) == 0)
                f = f | CacheDisable | WriteThrough;
            Memory.WriteU64(pt + i * 8, p | f);
            i = i + 1;
        }
        Memory.WriteU64(pd + idx * 8, pt | (pde & (User | Writable | Present)));
        return 1;
    }

    /// <summary>SplitTyped on this machine's memory map: the first 2 MB page of
    /// the map that holds RAM and other memory both (SplitCheck). Boot
    /// (PciConfig: SVC_BOOTINFO 22, `test fb`). 0, the step that failed, or
    /// 0xFF - not applicable: no such 2 MB page in this map (the split is then
    /// tested on the made-up map alone, SplitSyntheticSelfTest).</summary>
    public static int SplitIdentitySelfTest()
    {
        long h = 0;
        long idEnd = (long)IdentityMapPdptEntries << 30;
        while (h < idEnd && PciConfig.HugePlanAt(h) != M12.CoreLib.FbCache.PlanSplit)
            h = h + HugeSize;
        if (h >= idEnd)
            return 0xFF;
        return SplitCheck(h, PciConfig.RamBases, PciConfig.RamLengths, PciConfig.RamCount, -1);
    }

    /// <summary>SplitTyped on a made-up memory map, on every machine
    /// (a map with no mixed 2 MB page leaves the split
    /// untested): a framebuffer-like 2 MB page at 2 GiB that is RAM for its
    /// first 1 MB and for one lone page at +1.5 MB, the rest device memory -
    /// 257 RAM pages WB, 255 UC (SplitCheck). Also FbCache.HugePlan must call
    /// that page a split (step 10). Boot (PciConfig: SVC_BOOTINFO 23, `test
    /// fb`). 0 or the step that failed.</summary>
    public static int SplitSyntheticSelfTest()
    {
        long h = 0x80000000L;
        long[] b = new long[] { 0, h + 0x180000L, 0x100000000L };
        long[] l = new long[] { h + 0x100000L, PageSize, 0x40000000L };
        if (M12.CoreLib.FbCache.HugePlan(h, b, l, 3) != M12.CoreLib.FbCache.PlanSplit)
            return 10;
        return SplitCheck(h, b, l, 3, 257);
    }

    // SplitTyped on a table of its own (never loaded in CR3): a huge entry for
    // h, NX and UC set on it; after the split every entry maps its own 4 KB,
    // carries Present, Writable and NX, and is UC exactly where the page is not
    // RAM by the map given (at least one of each kind; wantRam of them RAM
    // unless -1); a second split of the same entry is refused. 0 or the step.
    private static int SplitCheck(long h, long[] bases, long[] lengths, int n, int wantRam)
    {
        long pd = Memory.AllocFrame();
        if (pd == 0)
            return 1;
        Memory.ZeroPage(pd);
        Memory.WriteU64(pd + 5 * 8, h | NxBit | Huge | CacheDisable | WriteThrough | Writable | Present);
        int r = 0;
        if (SplitTyped(pd, 5, h, bases, lengths, n) != 1)
            r = 2;
        long pde = Memory.ReadU64(pd + 5 * 8);
        long pt = pde & PhysMask;
        if (r == 0 && ((pde & Huge) != 0 || (pde & (Present | Writable)) != (Present | Writable) || pt == 0))
            r = 3;
        int ram = 0;
        int dev = 0;
        int i = 0;
        while (r == 0 && i < 512)
        {
            long p = h + (long)i * PageSize;
            long pte = Memory.ReadU64(pt + i * 8);
            int isRam = M12.CoreLib.FbCache.PageRam(p, bases, lengths, n);
            if ((pte & PhysMask) != p)
                r = 4;
            else if ((pte & (Present | Writable)) != (Present | Writable) || (pte & NxBit) == 0 || (pte & Huge) != 0)
                r = 5;
            else if (isRam != 0 && (pte & (CacheDisable | WriteThrough)) != 0)
                r = 6;
            else if (isRam == 0 && (pte & (CacheDisable | WriteThrough)) != (CacheDisable | WriteThrough))
                r = 7;
            if (isRam != 0)
                ram = ram + 1;
            else
                dev = dev + 1;
            i = i + 1;
        }
        if (r == 0 && (ram == 0 || dev == 0 || (wantRam >= 0 && ram != wantRam)))
            r = 8;
        if (r == 0 && SplitTyped(pd, 5, h, bases, lengths, n) != 0)
            r = 9;
        if (pt != 0 && r != 2)
            Memory.FreeFrame(pt);
        Memory.FreeFrame(pd);
        return r;
    }

    /// <summary>
    /// Clear User bit on all 2MB PDEs in the current address space (kernel CR3).
    /// After this, Ring 3 cannot touch identity-mapped RAM until MakeUserAccessible.
    /// </summary>
    // 64-bit physical addressing: generalized from "walk
    // exactly one PD (PDPT index 0, 512 entries = 1GB)" to walking every
    // one of the kernel's up to IdentityMapPdptEntries Present PDPT
    // entries, each with its own PD of 512 entries - boot.asm now
    // identity-maps up to 64GB (64 PDPT entries), not just 1GB.
    public static void ProtectKernel()
    {
        long cr3 = X64.ReadCR3();
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return;
        long pdpt = pml4e & PhysMask;

        int pdptIdx = 0;
        while (pdptIdx < IdentityMapPdptEntries)
        {
            long pdpte = Memory.ReadU64(pdpt + pdptIdx * 8L);
            if ((pdpte & Present) != 0)
            {
                long pd = pdpte & PhysMask;
                int i = 0;
                while (i < 512)
                {
                    long pde = Memory.ReadU64(pd + i * 8);
                    if ((pde & Present) != 0)
                    {
                        pde = pde & (~(long)User);
                        Memory.WriteU64(pd + i * 8, pde);
                    }
                    i = i + 1;
                }
            }
            pdptIdx = pdptIdx + 1;
        }
        // Reload CR3 to flush TLB globally
        X64.WriteCR3(cr3);
        Terminal.WriteLine("Paging: kernel identity is supervisor-only");
    }

    /// <summary>
    /// Set User bit on the mapping that covers virt (huge PDE or 4K PTE).
    /// Used so registered user entry points and stacks are reachable from Ring 3.
    /// </summary>
    public static void MakeUserAccessible(long virt)
    {
        virt = virt & -4096;
        long cr3 = X64.ReadCR3();
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return;
        long pdpt = pml4e & PhysMask;
        long pdptIndex = (virt >> 30) & 511;
        long pdpte = Memory.ReadU64(pdpt + pdptIndex * 8);
        if ((pdpte & Present) == 0)
            return;
        long pd = pdpte & PhysMask;
        long pdIndex = (virt >> 21) & 511;
        long pde = Memory.ReadU64(pd + pdIndex * 8);
        if ((pde & Present) == 0)
            return;

        if ((pde & Huge) != 0)
        {
            Memory.WriteU64(pd + pdIndex * 8, pde | User);
            Memory.Invlpg(virt);
            TLBShootdown.Page(cr3, virt);
            return;
        }

        long pt = pde & PhysMask;
        long ptIndex = (virt >> 12) & 511;
        long pte = Memory.ReadU64(pt + ptIndex * 8);
        if ((pte & Present) == 0)
            return;
        Memory.WriteU64(pt + ptIndex * 8, pte | User);
        Memory.Invlpg(virt);
        TLBShootdown.Page(cr3, virt);
    }

    /// <summary>
    /// Structural check of one PROCESS address space (built by
    /// AddressSpace.Create - not the kernel's own boot tables); returns the
    /// number of violations. Called by Memory.Verify, which also compares
    /// the per-frame reference counts this walk accumulates.
    ///   PML4: only slot 0 in use (Create builds nothing else).
    ///   Every PDPT/PD/PT reached is a live allocated frame (the process's
    ///   own copies - Create deep-copies even the kernel's split tables).
    ///   A huge (2MB) entry is kernel identity map: never User; its target
    ///   is not checked (the identity map covers 64GB, beyond real RAM).
    ///   A User 4K page: below 1GB, inside a user window (image, heap,
    ///   stacks, SHM, mmap/signal), a live frame, W^X (Writable => NX), and
    ///   COW => not Writable. Supervisor PTEs (cloned kernel mappings) are
    ///   skipped. Each user page outside the SHM window counts one
    ///   reference on its frame (SHM mappings don't hold references).
    /// </summary>
    public static int VerifyAddressSpace(long cr3)
    {
        int bad = Memory.VerifyLiveFrame("PML4 frame", cr3);
        if (bad != 0)
            return bad;
        int i = 0;
        while (i < 512)
        {
            long e = Memory.ReadU64(cr3 + i * 8);
            if ((e & Present) != 0 && i != 0)
                bad = bad + Memory.VerifyFail("PML4 entry outside slot 0", cr3, i);
            i = i + 1;
        }
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Present) == 0)
            return bad;
        long pdpt = pml4e & PhysMask;
        bad = bad + Memory.VerifyLiveFrame("PDPT frame", pdpt);
        int pi = 0;
        while (pi < 512)                          // the high window's entries too (step 4.3)
        {
            long pdpte = Memory.ReadU64(pdpt + pi * 8L);
            if ((pdpte & Present) != 0)
                bad = bad + VerifyPd(pdpte & PhysMask, pi);
            pi = pi + 1;
        }
        return bad;
    }

    private static int VerifyPd(long pd, int pdptIdx)
    {
        int bad = Memory.VerifyLiveFrame("PD frame", pd);
        if (bad != 0)
            return bad;
        int di = 0;
        while (di < 512)
        {
            long pde = Memory.ReadU64(pd + di * 8L);
            if ((pde & Present) != 0)
            {
                if ((pde & Huge) != 0)
                {
                    if ((pde & User) != 0)
                        bad = bad + Memory.VerifyFail("user huge page", pd, di);
                }
                else
                    bad = bad + VerifyPt(pde & PhysMask, pdptIdx, di);
            }
            di = di + 1;
        }
        return bad;
    }

    private static int VerifyPt(long pt, int pdptIdx, int pdIdx)
    {
        int bad = Memory.VerifyLiveFrame("PT frame", pt);
        if (bad != 0)
            return bad;
        int ti = 0;
        while (ti < 512)
        {
            long pte = Memory.ReadU64(pt + ti * 8L);
            if ((pte & Present) != 0 && (pte & User) != 0)
            {
                long phys = pte & PhysMask;
                {
                    // the whole address: the high window's pages are past 1 GB (step 4.3)
                    long virt = ((long)pdptIdx << 30) | ((long)pdIdx << 21) | ((long)ti << 12);
                    if (IsUserWindow(virt) == 0)
                        bad = bad + Memory.VerifyFail("user page outside user windows", virt, phys);
                    // Device memory (VMA.MapDevice - the framebuffer, the
                    // text page, for fb.elf) is not a RAM frame: no live-frame or
                    // refcount rule applies to it.
                    int device = VMA.IsDevicePhys(phys);
                    if (device == 0)
                        bad = bad + Memory.VerifyLiveFrame("user page frame", phys);
                    if ((pte & Writable) != 0 && (pte & NxBit) == 0)
                        bad = bad + Memory.VerifyFail("W+X user page", virt, phys);
                    if ((pte & Cow) != 0 && (pte & Writable) != 0)
                        bad = bad + Memory.VerifyFail("writable COW page", virt, phys);
                    if (device == 0 && (virt < AddressSpace.ShmBase || virt >= AddressSpace.ShmWindowEnd))
                    {
                        Memory.VerifyCountRef(phys);
                        // A frame with more than one owner (COW-shared after
                        // fork, the zero frame) must be read-only in EVERY
                        // mapping: one writable PTE would let that process
                        // write into the others' memory. SHM is the one
                        // deliberate writable sharing (excluded above).
                        // A MAP_SHARED page (the Shared bit) is the other one.
                        if ((pte & Writable) != 0 && (pte & Shared) == 0 && Memory.RefCountOf(phys) != 1)
                            bad = bad + Memory.VerifyFail("writable mapping of a shared frame", virt, phys);
                        if ((pte & Shared) != 0 && (pte & Cow) != 0)
                            bad = bad + Memory.VerifyFail("shared page marked COW", virt, phys);
                    }
                }
            }
            ti = ti + 1;
        }
        return bad;
    }

    // Inside one of the windows a process may map user pages in.
    private static int IsUserWindow(long virt)
    {
        if (virt >= AddressSpace.UserImageBase && virt < AddressSpace.LowUserEnd)
            return 1; // the image window and the rest of the low one (the heap is in the high window)
        if (virt >= AddressSpace.UserStackBase
            && virt < AddressSpace.UserStackEnd)
            return 1;
        if (virt >= AddressSpace.MmapBase && virt < AddressSpace.MmapWindowEnd)
            return 1; // the low mmap window (which starts with the signal pages)
        if (virt >= AddressSpace.HighBase && virt < AddressSpace.HighEnd)
            return 1; // the high window (step 4.3) - the SHM window too
        return 0;
    }
}