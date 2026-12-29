using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// mprotect over a whole range [start, end): native Sys.Protect (one page)
/// and LAL mprotect (any page-aligned range) both end here.
///
/// All or nothing - nothing changes unless everything can:
///   1. every page must be mapped in a user window (else ENOMEM, as Linux)
///      and not be device memory or the signal window (EINVAL);
///   2. the frames the change needs (a private copy of a shared page made
///      writable) must be free - the shared zero frame is never copied here,
///      it gets Cow instead (AddressSpace.Protect);
///   3. the new VMA rows (each overlapped row split into up to three
///      pieces, then neighbours with equal protection merged) must fit in
///      RowsPerProc rows (else ENOMEM).
/// Only then are the PTEs rewritten and the rows committed. The old
/// per-page loop could change some pages and then stop with ENOMEM, and
/// every page of a VMA could cost one row (8 rows = 8 pages at most).
///
/// PROT_NONE_K: a row (and its PTEs) with no access at all - Present but
/// not User, so a ring-3 access faults (SIGSEGV) while the frame and the
/// row stay, ready for a later mprotect. Only the LAL asks for
/// it (Linux PROT_NONE): in the frozen native ABI prot 0 means read-only.
/// </summary>
public static partial class VMA
{
    public const int PROT_NONE_K = 0x200;

    private static long[] prS;
    private static long[] prE;
    private static int[] prP;
    private static int protectBugs;      // a PTE change failed after the prechecks (diagnostic)

    /// <summary>The PTE of va in cr3 (flags included), 0 if not mapped by a
    /// present 4K entry.</summary>
    private static long PteOf(long cr3, long va)
    {
        long pml4e = Memory.ReadU64(cr3);
        if ((pml4e & Paging.Present) == 0)
            return 0;
        long pdpte = Memory.ReadU64((pml4e & Paging.PhysMask) + ((va >> 30) & 511) * 8);
        if ((pdpte & Paging.Present) == 0)
            return 0;
        long pde = Memory.ReadU64((pdpte & Paging.PhysMask) + ((va >> 21) & 511) * 8);
        if ((pde & Paging.Present) == 0 || (pde & Paging.Huge) != 0)
            return 0;
        long pte = Memory.ReadU64((pde & Paging.PhysMask) + ((va >> 12) & 511) * 8);
        if ((pte & Paging.Present) == 0)
            return 0;
        return pte;
    }

    // the live row holding page, or -1
    /// <summary>
    /// madvise(MADV_DONTNEED / MADV_FREE) over [start, end) of the current
    /// process (already checked mapped): a private page reads as zeros
    /// afterwards (Linux) - a frame only this page owns is zeroed in place,
    /// a COW-shared one (or the zero frame) is swapped for the zero frame
    /// (Cow if the page may be written). A MAP_SHARED page keeps its data
    /// (Linux: it refaults from the shared object). Device pages untouched.
    /// </summary>
    public static int MadviseDontNeed(long start, long end)
    {
        int pid = Process.MemOf(Process.GetCurrentId());
        if (pid < 0 || pid >= Process.SlotCap)
            return Capability.Fail(Capability.EINVAL);
        if (InGcReserve(start, end) != 0)
            return Capability.Fail(Capability.EPERM);      // the GC range's pages are the runtime's (GcReserveStart)
        long cr3 = Process.GetCr3(pid);
        long page = start & -Memory.FrameSize;
        while (page < end)
        {
            long pte = PteOf(cr3, page);
            if (pte != 0 && (pte & Paging.Shared) == 0 && (pte & Paging.User) != 0)
            {
                long phys = pte & Paging.PhysMask;
                if (VMA.IsDevicePhys(phys) == 0 && phys != ZeroFramePhys)
                {
                    if (Memory.RefCountOf(phys) == 1)
                        Memory.ZeroPage(phys);
                    else
                    {
                        int fl = Paging.Present | Paging.User;
                        if ((pte & Paging.NxBit) != 0)
                            fl = fl | Paging.NoExecute;
                        if ((pte & (Paging.Writable | Paging.Cow)) != 0)
                            fl = fl | Paging.Cow;
                        AddressSpace.Unmap(cr3, page);
                        if (AddressSpace.Map(cr3, page, ZeroFramePhys, fl) != 0)
                            return Capability.Fail(Capability.ENOMEM);
                        Memory.RetainFrame(ZeroFramePhys);
                        Memory.ReleaseFrame(phys);
                    }
                }
            }
            page = page + Memory.FrameSize;
        }
        return 0;
    }

    /// <summary>1 iff every byte of [start, end) is mapped for the current
    /// process (msync: Linux ENOMEM otherwise): inside the mmap window by
    /// VMA rows (a shared file row's pages past EOF count - the row exists),
    /// elsewhere by the process's image / heap / stack windows.</summary>
    public static int RangeMapped(long start, long end)
    {
        int pid = Process.MemOf(Process.GetCurrentId());
        if (pid < 0 || pid >= Process.SlotCap || start < 0)
            return 0;
        int baseSlot = VmaSlotIndex(pid, 0);
        long a = start;
        while (a < end)
        {
            long ia = a;
            if (InMapWindow(ia, ia + 1) != 0)
            {
                int r = RowAt(baseSlot, ia & -Memory.FrameSize);
                if (r < 0)
                    return 0;                       // a hole between rows
                a = VmaEnd[r];
                continue;
            }
            long we = UserAccess.UserWindowEnd(ia);
            if (we == 0)
                return 0;
            a = we;
        }
        return 1;
    }

    /// <summary>1 iff addr (the current process's) lies in a MAP_SHARED
    /// file row but has no page - past the end of the file (SIGBUS).</summary>
    public static int IsSharedHole(long addr)
    {
        int pid = Process.MemOf(Process.GetCurrentId());
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        int row = RowAt(VmaSlotIndex(pid, 0), addr & -Memory.FrameSize);
        if (row < 0 || (VmaProt[row] & VMA_SHARED_K) == 0)
            return 0;
        if (PteOf(Process.GetCr3(pid), addr & -Memory.FrameSize) != 0)
            return 0;
        return 1;
    }

    private static int RowAt(int baseSlot, long page)
    {
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] >= 0 && page >= VmaStart[idx] && page < VmaEnd[idx])
                return idx;
            i = i + 1;
        }
        return -1;
    }

    private static int prN;

    private static int scratchFail;      // PI_SMP 161: the scratch array (1..3) the next ScratchRows does not get

    /// <summary>The scratch rows prS / prE / prP, made if there are none (at
    /// first, and after the row space grew). 1, or 0 = no memory: none of them
    /// is kept (`new` gives null when the kernel's heap is
    /// full, and AddRow wrote through it).</summary>
    private static int ScratchRows()
    {
        if (prS != null)
            return 1;
        int fail = scratchFail;
        scratchFail = 0;
        long[] s = fail == 1 ? null : new long[3 * RowsPerProc];
        long[] e = fail == 2 ? null : new long[3 * RowsPerProc];
        int[] p = fail == 3 ? null : new int[3 * RowsPerProc];
        if (s == null || e == null || p == null)
            return 0;
        prE = e;
        prP = p;
        prS = s;
        return 1;
    }

    /// <summary>PI_SMP 161 (CAP_SYS_ADMIN; `test himem`): the scratch rows are
    /// dropped and the next mprotect does not get the which-th array (1..3; 0:
    /// gets them all).</summary>
    public static int FailScratch(int which)
    {
        if (Capability.Has(Process.GetCurrentId(), Capability.CAP_SYS_ADMIN) == 0)
            return Capability.Fail(Capability.EPERM);
        if (which < 0 || which > 3)
            return Capability.Fail(Capability.EINVAL);
        prS = null;
        scratchFail = which;
        return 0;
    }

    private static void AddRow(long s, long e, int p)
    {
        prS[prN] = s;
        prE[prN] = e;
        prP[prN] = p;
        prN = prN + 1;
    }

    /// <summary>
    /// Protect [start, end) (page-aligned, start &lt; end, checked by the
    /// caller) of pid (current, cr3 its address space): PTE flags `flags`,
    /// VMA protection `prot`. 0, or -1 with errno.
    /// </summary>
    public static int ProtectRange(int pid, long cr3, long start, long end, int flags, int prot)
    {
        EnsureRows(pid, 2);                  // a range inside a row splits it in three (if there is no room: refused at step 3)
        if (ScratchRows() == 0)
            return Capability.Fail(Capability.ENOMEM);
        int baseSlot = VmaSlotIndex(pid, 0);

        // 1 + 2: every page. No frames are needed: a shared frame made
        // writable becomes Cow, copied at its first write (AddressSpace.
        // Protect). The row and the user window of a page are looked up
        // again only when the page leaves them (a search of every row a
        // page, plus the window's: most of a long mprotect's hold).
        long page = start;
        long winEnd = 0;
        int row = -1;
        while (page < end)
        {
            long pte = PteOf(cr3, page);
            if (page >= winEnd)
            {
                winEnd = UserAccess.UserWindowEnd(page);
                if (winEnd == 0)
                    return Capability.Fail(Capability.ENOMEM);
            }
            if (row < 0 || page < VmaStart[row] || page >= VmaEnd[row])
                row = RowAt(baseSlot, page);
            if (pte == 0)
            {
                // a MAP_SHARED file row has no pages past the end of its file
                if (row < 0 || (VmaProt[row] & VMA_SHARED_K) == 0)
                    return Capability.Fail(Capability.ENOMEM);
                page = page + Memory.FrameSize;
                continue;
            }
            if (page >= SignalTrampolineBase && page < SignalWindowEnd)
                return Capability.Fail(Capability.EINVAL);
            if (row >= 0 && IsDeviceRow(row) != 0)
                return Capability.Fail(Capability.EINVAL);   // device memory: no mprotect
            if (row >= 0 && (VmaProt[row] & VMA_NOWRITE_K) != 0 && (prot & Process.PROT_WRITE) != 0)
                return Capability.Fail(Capability.EACCES);   // a shared mapping of a read-only fd
            page = page + Memory.FrameSize;
        }

        // 3: the rows after the change (rows are sorted, so are the pieces)
        prN = 0;
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            long s = VmaStart[idx];
            if (s >= 0)
            {
                long e = VmaEnd[idx];
                int p = VmaProt[idx];
                if (e <= start || s >= end)
                    AddRow(s, e, p);
                else
                {
                    if (s < start)
                        AddRow(s, start, p);
                    long ms = s;
                    if (start > ms)
                        ms = start;
                    long me = e;
                    if (end < me)
                        me = end;
                    AddRow(ms, me, prot | (p & (VMA_SHARED_K | VMA_NOWRITE_K)));    // a shared row stays shared
                    if (e > end)
                        AddRow(end, e, p);
                }
            }
            i = i + 1;
        }
        int n = prN;
        int m = 0;
        int k = 0;
        while (k < n)
        {
            if (m > 0 && prE[m - 1] == prS[k] && prP[m - 1] == prP[k]
                && prS[m - 1] != SignalTrampolineBase && (prP[k] & PROT_DEVICE) == 0)
                prE[m - 1] = prE[k];
            else
            {
                prS[m] = prS[k];
                prE[m] = prE[k];
                prP[m] = prP[k];
                m = m + 1;
            }
            k = k + 1;
        }
        if (m > RowsPerProc)
            return Capability.Fail(Capability.ENOMEM);

        // apply: PTEs, then rows. Other CPUs' TLBs: one shootdown of the
        // space after the loop (a page's each was one IPI round apiece -
        // `test bkltop`: mprotect held the lock 755 us on average)
        page = start;
        int changed = 0;
        while (page < end)
        {
            if (PteOf(cr3, page) != 0)
            {
                if (AddressSpace.Protect(cr3, page, flags, 0) != 0)
                {
                    protectBugs = protectBugs + 1;      // not reachable after the prechecks
                    if (changed != 0)
                        TLBShootdown.Space(cr3);
                    return Capability.Fail(Capability.ENOMEM);
                }
                changed = 1;
            }
            page = page + Memory.FrameSize;
        }
        if (changed != 0)
            TLBShootdown.Space(cr3);
        i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (i < m)
            {
                VmaStart[idx] = prS[i];
                VmaEnd[idx] = prE[i];
                VmaProt[idx] = prP[i];
            }
            else
            {
                VmaStart[idx] = -1;
                VmaEnd[idx] = 0;
                VmaProt[idx] = 0;
            }
            i = i + 1;
        }
        return 0;
    }

    /// <summary>Write a 32-bit value into another address space (cr3, not
    /// the current one): a copy-on-write page gets its private copy first
    /// (with cr3 loaded - ResolveCowPage acts on the loaded one). 0, or -1 if
    /// va is not a writable user page there. clone(CLONE_CHILD_SETTID).</summary>
    public static int WriteU32Into(long cr3, long va, int value)
    {
        // byte by byte: any alignment, and a word across two pages
        int i = 0;
        while (i < 4)
        {
            if (WriteU8Into(cr3, va + i, (value >> (i * 8)) & 0xFF) != 0)
                return -1;
            i = i + 1;
        }
        return 0;
    }

    private static int WriteU8Into(long cr3, long va, int value)
    {
        if (UserAccess.UserWindowEnd(va) == 0)
            return -1;
        long page = va & -Memory.FrameSize;
        long pte = PteOf(cr3, page);
        if (pte == 0 || (pte & Paging.User) == 0)
            return -1;
        if ((pte & Paging.Cow) != 0)
        {
            long saved = X64.ReadCR3();
            X64.WriteCR3(cr3);
            int ok = Paging.ResolveCowPage(page);
            X64.WriteCR3(saved);
            if (ok == 0)
                return -1;
            pte = PteOf(cr3, page);
        }
        if ((pte & Paging.Writable) == 0)
            return -1;
        long addr = (pte & Paging.PhysMask) + (va & (Memory.FrameSize - 1));
        long al = addr & -4L;                   // one byte via its aligned word
        int sh = (int)(addr & 3) * 8;
        int w = Memory.ReadU32(al);
        Memory.WriteU32(al, (w & ~(255 << sh)) | ((value & 255) << sh));
        return 0;
    }

    /// <summary>MAP_POPULATE: fault every page of [start, start + len) in now
    /// (pid current, its CR3 loaded) - a copy-on-write page (a writable
    /// mapping still on the zero frame) gets its private frame. Best effort,
    /// like Linux: out of frames it stops, the mapping stays (lazy).</summary>
    public static void Populate(int pid, long start, long len)
    {
        long end = start + ((len + Memory.FrameSize - 1) & -(long)Memory.FrameSize);
        long page = start;
        while (page < end)
        {
            if (Paging.IsCowPage(page) != 0 && Paging.ResolveCowPage(page) == 0)
                break;
            page = page + Memory.FrameSize;
        }
        CheckRange(pid, OP_MMAP, start, end);
    }

    public static int ProtectBugs()
    {
        return protectBugs;
    }
}
