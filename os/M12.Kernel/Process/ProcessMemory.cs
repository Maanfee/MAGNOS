namespace M12.Kernel;

public static partial class Process
{
    // The process heap (Sbrk) and page protection (Protect). Invariant:
    // HeapEnd advances only after a whole grow succeeded (a partial grow is
    // rolled back), and heap pages are dropped with ReleaseFrame - after
    // fork() they are COW-shared with the other process.

    /// <summary>
    /// Undo a partially-succeeded Sbrk grow: unmap + free every page in
    /// [start, end) that this call itself just mapped. Table[pid].HeapEnd is only
    /// advanced after the whole grow loop succeeds, so on a mid-loop failure
    /// those pages would otherwise become orphans - mapped, backed by a real
    /// frame, but outside [HeapStart, HeapEnd). Reap() only frees data frames
    /// found within that range (AddressSpace.Free(cr3) itself frees just the
    /// page-table bookkeeping frames, never the frame a PTE points at), so an
    /// un-rolled-back orphan here leaks its physical frame permanently, even
    /// once the whole process is later reaped.
    /// [start, end) is always a subrange of pages this call could have
    /// mapped (never anything from an earlier Sbrk) - the HeapEnd invariant
    /// guarantees every page from oldBreak's page boundary onward was
    /// unmapped before this call started, so it's always safe to free
    /// whatever Translate finds mapped in this range.
    /// Unmapped first, every CPU's TLB flushed, then released
    /// (AddressSpace.UnmapReleaseRange: also the zero frame's pages of a lazy
    /// grow, and holes). It released each frame before its unmap: another
    /// CPU running a thread of this space could still reach a frame already
    /// handed to another process.
    /// </summary>
    private static void RollbackSbrkGrow(long cr3, long start, long end)
    {
        if (start < end)
            AddressSpace.UnmapReleaseRange(cr3, start, end);
    }

    /// <summary>
    /// A shrink's tail: [newBreak, newBreak + tail) of the last kept page
    /// zeroed, or an errno (nothing changed). A frame this space alone holds
    /// is zeroed through its physical address - also a read-only page (the
    /// bytes are past the break, no longer the program's). A shared one
    /// (COW after fork) is split first, through the user mapping: no frame
    /// for the copy = ENOMEM. A shared page that is not COW (read-only in
    /// both processes) gets a private copy here, still read-only.
    /// </summary>
    private static int ZeroHeapTail(long cr3, long newBreak, int tail, long tailPhys, int pid, long pageEnd, long oldBreak)
    {
        if (Memory.RefCountOf(tailPhys) == 1)
        {
            Memory.Zero(tailPhys + (newBreak & (Memory.FrameSize - 1)), tail);
            return 0;
        }
        long pa = AddressSpace.PteAddr(cr3, newBreak & -Memory.FrameSize);
        if (pa == 0)
            return Capability.EFAULT;
        long pte = Memory.ReadU64(pa);
        int cow = (pte & Paging.Cow) != 0 ? 1 : 0;
        if (cow == 0)
        {
            // shared and not COW: read-only in both processes (fork shares
            // such pages as they are). A private copy for this space, its
            // tail zeroed, mapped with the same flags - still read-only
            // (MapPageIn flushes the old entry everywhere, then the old
            // frame's reference goes)
            Memory.FailScope = GetCurrentId();
            long fresh = Memory.AllocFrame();
            Memory.FailScope = -1;
            if (fresh == 0)
                return Capability.ENOMEM;
            Memory.CopyPage(tailPhys, fresh);
            Memory.Zero(fresh + (newBreak & (Memory.FrameSize - 1)), tail);
            int fl = Paging.Present | Paging.User | ((int)pte & Paging.Writable);
            if ((pte & Paging.NxBit) != 0)
                fl = fl | Paging.NoExecute;
            if (Paging.MapPageIn(cr3, newBreak & -Memory.FrameSize, fresh, fl) != 0)
            {
                Memory.FreeFrame(fresh);
                return Capability.ENOMEM;
            }
            Memory.ReleaseFrame(tailPhys);
            return 0;
        }
        // the heap window opened to the page end for just this copy
        Table[pid].HeapEnd = pageEnd;
        Memory.FailScope = GetCurrentId();             // (PI_SMP 153: the split's frame may fail here)
        int ok = UserAccess.IsValidUserBufferForWrite(newBreak, tail);
        Memory.FailScope = -1;
        int copied = UserCopy.OK;
        if (ok != 0)
            copied = UserCopy.CopyToUser(newBreak, VMA.GetZeroFrame(), tail);
        Table[pid].HeapEnd = oldBreak;
        if (ok == 0)
            return Capability.ENOMEM;                 // no frame for the COW copy
        if (copied != UserCopy.OK)
            return Capability.EFAULT;
        return 0;
    }

    /// <summary>
    /// Classic sbrk: grow/shrink the process heap by delta bytes.
    /// Returns the previous program break on success, or -1 on failure.
    /// delta == 0 -> query current break without changing anything.
    /// </summary>
    // a grow of more pages than this maps the zero frame (Sbrk)
    private const int LazyGrowPages = 64;

    public static long Sbrk(long delta)
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        if (Table[pid].State != STATE_RUNNING && Table[pid].State != STATE_READY)
            return Capability.Fail(Capability.EINVAL);
        pid = MemOf(pid);                    // a thread: its group's break (Thread.cs); a vfork child: its owner's

        long cr3 = Table[pid].Cr3;
        if (cr3 == 0)
            return Capability.Fail(Capability.EINVAL);

        long oldBreak = Table[pid].HeapEnd;
        if (delta == 0)
            return oldBreak;

        long heapLimit = AddressSpace.HeapBase + AddressSpace.HeapMaxSize;
        // The delta against the room on each side, never oldBreak + delta: a
        // 64-bit delta (whole) near long.MaxValue would wrap
        // and be refused as EINVAL ("below the heap") instead of ENOMEM ("too
        // big"), as 0x7FFFFFFF did in 32 bits. Nothing mapped either way.
        if (delta < AddressSpace.HeapBase - oldBreak)
            return Capability.Fail(Capability.EINVAL);
        if (delta > heapLimit - oldBreak)
            return Capability.Fail(Capability.ENOMEM);
        long newBreak = oldBreak + delta;

        long pt0 = Prof.Now();               // `test sbrkbench`: Prof 14 grow / 15 shrink
        int flags = Paging.Present | Paging.Writable | Paging.User | Paging.NoExecute; // W^X: heap is data, never code

        if (delta > 0)
        {
            // Grow: map new pages [oldBreak, newBreak)
            long loopStart = oldBreak & -(long)Memory.FrameSize;
            // if oldBreak is mid-page, start from next full page
            if (loopStart < oldBreak)
                loopStart = loopStart + Memory.FrameSize;
            long page = loopStart;
            long last = (newBreak + Memory.FrameSize - 1) & -(long)Memory.FrameSize;
            // Fast: every new page maps the shared zero frame, copy-on-write
            // (as an anonymous mmap: VMA.Mmap) - a page gets a frame of its
            // own at its first write (Paging.ResolveCowPage; a kernel write
            // through UserAccess.IsValidUserBufferForWrite), one never
            // written costs no frame. The mapping a page table at a time
            // (Paging.MapRangeTo). Before, each page was allocated, checked
            // for poison, zeroed and mapped on its own, all under the big
            // kernel lock: 1.7 us a page, 27 ms for 64 MB (`test
            // sbrkbench`). The zero frame's references are taken first, so
            // its count never lags its mappings; with no room left in it
            // (16.7 M), the pages are allocated as before. A small grow (at
            // most LazyGrowPages - every runtime heap grows by its next
            // allocation) is allocated as before too: ~110 us at most, and a
            // process's small heap keeps its frames from the grow on.
            long zero = VMA.GetZeroFrame();
            int want = (int)((last - loopStart) / Memory.FrameSize);
            if (want > LazyGrowPages && zero != 0 && Memory.AddRefs(zero, want) == 0)
            {
                long stop = Paging.MapRangeTo(cr3, loopStart, last, zero,
                    Paging.Present | Paging.User | Paging.NoExecute | Paging.Cow);
                int mapped = Paging.MappedByRange;
                if (mapped < want)
                    Memory.AddRefs(zero, mapped - want);    // already present / not reached: not ours
                page = stop;                // no table there (Paging.PtIn makes no PDPT): the rest eagerly

            }
            while (page < last)
            {
                // already mapped? skip
                if (AddressSpace.Translate(cr3, page) == 0)
                {
                    Memory.FailScope = GetCurrentId();     // (PI_SMP 153/154: `test sbrkstress` D)
                    long phys = Memory.AllocFrame();
                    Memory.FailScope = -1;
                    if (phys == 0)
                    {
                        RollbackSbrkGrow(cr3, loopStart, page);
                        return Capability.Fail(Capability.ENOMEM);
                    }
                    // Fresh heap memory reads zero. AllocFrame does not
                    // clear, so this used to hand out whatever the frame's
                    // last owner left in it - any process's freed data
                    // (found by test sbrkstress: a regrown page read back
                    // the bytes this process had just shrunk away).
                    Memory.ZeroPage(phys);
                    if (AddressSpace.Map(cr3, page, phys, flags) != 0)
                    {
                        Memory.FreeFrame(phys);
                        RollbackSbrkGrow(cr3, loopStart, page);
                        return Capability.Fail(Capability.ENOMEM);
                    }
                }
                page = page + Memory.FrameSize;
            }
        }
        else
        {
            // The whole rest of the last kept page past the new break is no
            // longer heap: zero ALL of [newBreak, end of page) - also bytes past
            // the old break the program may have touched there (the page is
            // User+Writable as a whole) - so a later grow can never hand any of
            // it back. Through the user mapping: a COW page is split first,
            // never written under the other process. The heap window is opened
            // to the page end for just this copy (interrupts are off).
            long pageEnd = (newBreak + Memory.FrameSize - 1) & -(long)Memory.FrameSize;
            int tail = (int)(pageEnd - newBreak);
            long tailPhys = AddressSpace.Translate(cr3, newBreak & -Memory.FrameSize) & Paging.PhysMask;
            // (a page still on the zero frame reads zero already: not split
            // just to be written with zeros)
            if (tail > 0 && tailPhys != 0 && tailPhys != VMA.GetZeroFrame())
            {
                // Not zeroed = not shrunk: a regrow would hand those bytes
                // back. Before, a failed split (no frame for the COW copy)
                // or a read-only page skipped the zeroing and the shrink went
                // on. Nothing has changed yet, so a failure returns as is.
                int zerr = ZeroHeapTail(cr3, newBreak, tail, tailPhys, pid, pageEnd, oldBreak);
                if (zerr != 0)
                    return Capability.Fail(zerr);
            }
            // Shrink: unmap and free pages that are fully below newBreak
            // a page table at a time, one TLB shootdown, each frame released
            // only after it (AddressSpace.UnmapReleaseRange). Release, never
            // Free: after fork() a heap page is COW-shared with the other
            // process (CloneRange retained it); the zero frame's pages give
            // their references back in one step.
            long page = (newBreak + Memory.FrameSize - 1) & -(long)Memory.FrameSize;
            long last = (oldBreak + Memory.FrameSize - 1) & -(long)Memory.FrameSize;
            if (page < last)
                AddressSpace.UnmapReleaseRange(cr3, page, last);
        }

        Table[pid].HeapEnd = newBreak;
        Prof.Add(delta > 0 ? 14 : 15, pt0);
        return oldBreak;
    }


    // (Sys.Protect policy): POSIX-familiar mprotect()-style bits,
    // replacing the old plain writable/non-writable boolean. PROT_READ has
    // no independent effect - this architecture (like most) can't deny
    // read access to a page that's mapped at all without unmapping it
    // outright, so it's accepted for API familiarity but every mapped page
    // is implicitly readable regardless of whether callers pass it.
    public const int PROT_READ = M12.Abi.SyscallABI.PROT_READ;
    public const int PROT_WRITE = M12.Abi.SyscallABI.PROT_WRITE;
    public const int PROT_EXEC = M12.Abi.SyscallABI.PROT_EXEC;

    /// <summary>Sys.Protect (native, frozen): the page holding virt; prot 0
    /// is read-only there.</summary>
    public static int Protect(long virt, int prot)
    {
        return ProtectRange(virt & -Memory.FrameSize, Memory.FrameSize, prot, 0);
    }

    /// <summary>
    /// mprotect over [start, start + len): start page-aligned, len &gt; 0
    /// (rounded up to a page), the range inside the user address space -
    /// EINVAL otherwise, before anything changes. noAccess = 1: Linux
    /// PROT_NONE (LAL only) - no access at all, see VMA.PROT_NONE_K.
    /// All or nothing (VMA.ProtectRange).
    /// </summary>
    public static int ProtectRange(long start, long len, int prot, int noAccess)
    {
        int pid = MemOf(GetCurrentId());
        if (pid < 0 || pid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        long cr3 = Table[pid].Cr3;
        if (cr3 == 0)
            return Capability.Fail(Capability.EINVAL);
        if ((start & (Memory.FrameSize - 1)) != 0 || len <= 0)
            return Capability.Fail(Capability.EINVAL);
        long rounded = (len + Memory.FrameSize - 1) & -(long)Memory.FrameSize;
        long areaEnd = UserAccess.AreaEnd(start);     // below 1 GB or the high window (step 4.3)
        if (rounded <= 0 || areaEnd == 0 || rounded > areaEnd - start)
            return Capability.Fail(Capability.EINVAL);
        // the GC range is the runtime's (VMA.GcReserveStart): SYS_PROTECT and
        // the LAL's mprotect alike
        if (VMA.InGcReserve(start, start + rounded) != 0)
            return Capability.Fail(Capability.EPERM);
        // (W^X policy): a page can never be both writable and
        // executable - the same policy LoadElfIntoAs already enforces at
        // ELF load time (every PF_W segment gets NoExecute there). Without
        // this, a process could just Sys.Protect its way around that
        // load-time guarantee on any page it owns.
        if ((prot & PROT_WRITE) != 0 && (prot & PROT_EXEC) != 0)
            return Capability.Fail(Capability.EINVAL);
        int flags = Paging.Present | Paging.User;
        if ((prot & PROT_WRITE) != 0)
            flags = flags | Paging.Writable;
        if ((prot & PROT_EXEC) == 0)
            flags = flags | Paging.NoExecute;
        int vmaProt = prot & (PROT_READ | PROT_WRITE | PROT_EXEC);
        if (noAccess != 0)
        {
            flags = Paging.Present | Paging.NoExecute;
            vmaProt = VMA.PROT_NONE_K;
        }
        int r = VMA.ProtectRange(pid, cr3, start, start + rounded, flags, vmaProt);
        VMA.CheckRange(pid, VMA.OP_MPROTECT, start, start + rounded);
        return r;
    }
}
