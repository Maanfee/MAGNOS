namespace M12.Kernel;

/// <summary>
/// Per-process virtual memory areas for mmap/munmap: anonymous private and
/// shared rows, MAP_SHARED file rows (PageCache.cs), device rows
/// (VmaDevice.cs). No demand paging exists for arbitrary user memory in
/// this kernel, but fresh anonymous pages ARE lazily populated via
/// Copy-on-Write: every new mapping starts by sharing ONE canonical,
/// system-wide zero-filled physical frame (ZeroFramePhys, refcounted via
/// Memory.RetainFrame/ReleaseFrame - see Paging.cs's Cow marker bit and
/// HandleFault's resolve branch), only diverging into a real private frame
/// on first write (a genuine fault, or - since this kernel's own syscalls
/// write into user buffers from ring 0 under the user's own CR3 - via
/// UserAccess.IsValidUserBufferForWrite's explicit resolve step). Teardown
/// (Munmap/FreeAllForProcess) goes through AddressSpace.UnmapAndFreeRange/
/// FreeMappedRange exactly as before - those two now call
/// Memory.ReleaseFrame internally, so a still-shared frame is correctly
/// decremented rather than freed out from under other mappings, and this
/// class needs no changes of its own for that.
///
/// Fixed window, NOT multiplied by MAX_PROCESSES (see AddressSpace.MmapBase's
/// own doc comment): every process reuses the identical VA range
/// [MmapBase, MmapWindowEnd) in its own CR3, exactly like Shm's window.
///
/// No general VA allocator exists elsewhere in this kernel (see
/// AddressSpace.cs's own doc comment - Shm/the image/heap/stack windows
/// are all fixed-slot, no free-list of their own), but Mmap's own window
/// has a real one: FirstFitStart scans this pid's (at most
/// RowsPerProc) live VMA rows directly - no separate free-range
/// tree/list needed at this scale - and reuses a Munmap'd hole when one
/// is big enough, instead of only ever growing a high-water mark. See
/// FirstFitStart's own doc comment for the search itself.
/// </summary>
public static partial class VMA
{
    // Rows per process: a threaded or dynamically linked program has many
    // mappings (each thread stack + its guard page, every DSO segment, malloc
    // arenas). No fixed number (the model of docs/EN/ProcessList.md): 64 to
    // start; when a process needs more, every process's row space doubles
    // (EnsureRows -> GrowRows, a re-layout: rows stay packed and sorted per
    // process), up to VMA_LIMIT (Linux's default max_map_count is 65530; M12's row space is one stride for
    // every slot, so the limit is what the kernel heap affords).
    public const int VMA_LIMIT = 1024;          // the row space is slots x rows: 1024 x 1024 x 12 bytes = 12 MB of the kernel heap
    public const int ROWS_AT_BOOT = 64;
    public static int RowsPerProc = ROWS_AT_BOOT;
    private static int rowGrowths;      // GrowRows runs (diagnostic)

    // mmap() flags bits: MAP_PRIVATE|MAP_ANONYMOUS (flags 0 too) - private
    // zero pages, COW; MAP_SHARED - an anonymous shared row
    // (MapRowShared: real frames, shared with fork children). File
    // mappings come through the LAL mmap (ProcessLal.cs): private, or
    // MAP_SHARED through the page cache (PageCache.cs, MmapEx shared = 2).
    public const int MAP_PRIVATE = M12.Abi.SyscallABI.MAP_PRIVATE;
    public const int MAP_ANONYMOUS = M12.Abi.SyscallABI.MAP_ANONYMOUS;
    public const int MAP_SHARED = M12.Abi.SyscallABI.MAP_SHARED;

    // Flat parallel arrays, Process.SlotCap * RowsPerProc (they grow
    // with the slots - Grow),
    // indexed via VmaSlotIndex(pid, slot) - the same convention as
    // VFS.ProcessFd/FdSlotIndex. VmaStart[idx] == -1 means the slot is
    // free; no separate "used" array needed (same sentinel idiom
    // ProcessFd already uses).
    private static int[] VmaStart;
    private static int[] VmaEnd;
    private static int[] VmaProt; // Process.PROT_* bits this VMA was created with

    // (COW): the one canonical zero-filled frame every fresh anonymous
    // page starts out sharing - see this class's own doc comment.
    private static long ZeroFramePhys;

    /// <summary>The shared zero frame (Memory.Verify: its RefCount carries
    /// one permanent floor reference on top of its mappings).</summary>
    public static long GetZeroFrame()
    {
        return ZeroFramePhys;
    }

    // Signals: a permanently-reserved 2-page window at the very START of
    // the mmap range - page 0 is a small kernel-built trampoline
    // (read+execute, never writable), page 1 is a dedicated 1-frame stack
    // used only while a signal handler runs (read+write, never
    // executable - matches the same W^X rule Mmap/Process.Protect already
    // enforce). Placed inside AddressSpace.MmapBase specifically so
    // AddressSpace.Create's existing mmapOverlap exclusion already keeps
    // this range out of the shared kernel-clone path - no change needed
    // there. Reserved via a permanent VMA row (see ReserveSignalPages)
    // rather than a brand-new fixed window, so FirstFitStart's own
    // collision check already keeps Mmap() from ever handing these two
    // pages out, and Munmap is guarded separately below.
    public const int SignalTrampolineBase = AddressSpace.MmapBase;
    public const int SignalStackPage = SignalTrampolineBase + Memory.FrameSize;
    public const int SignalStackTop = SignalStackPage + Memory.FrameSize;
    public const int SignalWindowEnd = SignalStackTop;
    public const int LalTrampolineOffset = 8;

    public static void Initialize()
    {
        VmaStart = null;
        RowsPerProc = ROWS_AT_BOOT;
        Grow(Process.SLOTS_AT_BOOT);

        // (COW): AllocFrame's own reference is VMA's permanent floor and
        // is never released, so however many mappings come and go this
        // frame can never reach RefCount 0 and return to the allocator.
        // Every real VMA page that maps it retains ON TOP of this floor.
        ZeroFramePhys = Memory.AllocFrame();
        if (ZeroFramePhys == 0)
        {
            // Never continue half-initialized: with 0 here Mmap would map
            // physical address 0 as every process's zero page.
            X64.Cli();
            Terminal.DebugMode = true;
            Terminal.WriteLine("FATAL: VMA: no frame for the shared zero page - halting");
            while (true) { X64.Hlt(); }
        }
        Memory.ZeroPage(ZeroFramePhys);
        InitVerify();

        Terminal.WriteLine("VMA: ready");
    }

    /// <summary>The slots grew to cap (Process.GrowSlots; at boot: from none):
    /// the rows follow, the new slots' rows free.</summary>
    public static void Grow(int cap)
    {
        int old = 0;
        if (VmaStart != null)
            old = VmaStart.Length;
        int total = cap * RowsPerProc;
        VmaStart = Process.GrowInts(VmaStart, total);
        VmaEnd = Process.GrowInts(VmaEnd, total);
        VmaProt = Process.GrowInts(VmaProt, total);
        int i = old;
        while (i < total)
        {
            VmaStart[i] = -1;
            i = i + 1;
        }
    }

    /// <summary>Before an operation that may add up to `extra` rows to pid (a
    /// new mapping, a split): room for them - the row space grown if needed.
    /// Called only at an operation's entry: nothing may hold a row index
    /// across the re-layout. 1 = room; 0 = at VMA_LIMIT or no memory (the
    /// operation answers ENOMEM, as it did at the old fixed 64).</summary>
    private static int EnsureRows(int pid, int extra)
    {
        int need = RowCount(pid) + extra;
        if (need <= RowsPerProc)
            return 1;
        int rows = RowsPerProc;
        while (rows < need && rows < VMA_LIMIT)
            rows = rows * 2;
        if (rows > VMA_LIMIT)
            rows = VMA_LIMIT;
        if (rows <= RowsPerProc || need > rows)
            return 0;
        return GrowRows(rows);
    }

    // every slot's row space becomes `rows` long: each process's rows are
    // copied to the same place in its new, longer run (still packed, sorted)
    private static int GrowRows(int rows)
    {
        int old = RowsPerProc;
        int slots = VmaStart.Length / old;
        int total = slots * rows;
        int[] s = new int[total];
        int[] e = new int[total];
        int[] p = new int[total];
        if (s == null || e == null || p == null)
            return 0;
        int k = 0;
        while (k < slots)
        {
            int r = 0;
            while (r < rows)
            {
                int to = k * rows + r;
                s[to] = -1;
                if (r < old)
                {
                    int from = k * old + r;
                    s[to] = VmaStart[from];
                    e[to] = VmaEnd[from];
                    p[to] = VmaProt[from];
                }
                r = r + 1;
            }
            k = k + 1;
        }
        VmaStart = s;
        VmaEnd = e;
        VmaProt = p;
        RowsPerProc = rows;
        prS = null;                      // the scratch rows (VmaProtect.cs, VmaVerify.cs) follow
        stS = new int[rows];
        stE = new int[rows];
        stP = new int[rows];
        rowGrowths = rowGrowths + 1;
        return 1;
    }

    public static int RowGrowths() { return rowGrowths; }

    private static int VmaSlotIndex(int pid, int slot)
    {
        return pid * RowsPerProc + slot;
    }

    /// <summary>
    /// Keep pid's rows in canonical order: live rows packed into slots
    /// [0, n), ascending by start, free slots after them (the "sorted"
    /// invariant VmaVerify.cs checks). Every mutation (Mmap, Munmap,
    /// Protect's split, fork's clone, ReserveSignalPages) fills or frees
    /// whichever slot is convenient and ends with this - an insertion sort
    /// over RowsPerProc (8) rows. The signal row, at MmapBase, is
    /// always slot 0 when present.
    /// </summary>
    private static void Normalize(int baseSlot)
    {
        int i = 1;
        while (i < RowsPerProc)
        {
            int s = VmaStart[baseSlot + i];
            int e = VmaEnd[baseSlot + i];
            int p = VmaProt[baseSlot + i];
            int j = i - 1;
            // Move row i down past every row that should come after it:
            // a free row (live rows go first) or a live row with a larger start.
            while (j >= 0 && s >= 0 && (VmaStart[baseSlot + j] < 0 || VmaStart[baseSlot + j] > s))
            {
                VmaStart[baseSlot + j + 1] = VmaStart[baseSlot + j];
                VmaEnd[baseSlot + j + 1] = VmaEnd[baseSlot + j];
                VmaProt[baseSlot + j + 1] = VmaProt[baseSlot + j];
                j = j - 1;
            }
            VmaStart[baseSlot + j + 1] = s;
            VmaEnd[baseSlot + j + 1] = e;
            VmaProt[baseSlot + j + 1] = p;
            i = i + 1;
        }
        // Adjacent rows with the same protection (and kind: VMA_SHARED_K /
        // VMA_NOWRITE_K are part of it) become one, as Linux merges VMAs -
        // never the signal row or device memory (the same rule as
        // ProtectRange). Without it every mmap was a row of its own until an
        // mprotect merged them, and a MAP_SHARED read-write file mapping is
        // never mprotected: the 64th such mapping was ENOMEM (`test cmap`,
        // 80 files mapped at once).
        int w = 0;
        i = 0;
        while (i < RowsPerProc && VmaStart[baseSlot + i] >= 0)
        {
            if (w > 0 && VmaEnd[baseSlot + w - 1] == VmaStart[baseSlot + i]
                && VmaProt[baseSlot + w - 1] == VmaProt[baseSlot + i]
                && VmaStart[baseSlot + w - 1] != SignalTrampolineBase
                && (VmaProt[baseSlot + i] & PROT_DEVICE) == 0)
                VmaEnd[baseSlot + w - 1] = VmaEnd[baseSlot + i];
            else
            {
                VmaStart[baseSlot + w] = VmaStart[baseSlot + i];
                VmaEnd[baseSlot + w] = VmaEnd[baseSlot + i];
                VmaProt[baseSlot + w] = VmaProt[baseSlot + i];
                w = w + 1;
            }
            i = i + 1;
        }
        while (w < i)
        {
            VmaStart[baseSlot + w] = -1;
            VmaEnd[baseSlot + w] = 0;
            VmaProt[baseSlot + w] = 0;
            w = w + 1;
        }
    }

    /// <summary>
    /// Signals: allocates two real (non-shared, non-COW) frames, writes a
    /// small kernel-built trampoline into the first, and maps both at the
    /// fixed SignalTrampolineBase/SignalStackPage addresses in `cr3` -
    /// called once per process (CreateFromElf and Fork) right after the
    /// address space exists. Registers VMA slot 0 for this pid as
    /// permanently occupying [SignalTrampolineBase, SignalWindowEnd), so
    /// Mmap's own FirstFitStart collision check already keeps this range
    /// from ever being handed out (Munmap is separately guarded below,
    /// since a slot's mere existence doesn't stop an unrelated munmap()
    /// call from matching its address range and tearing it down).
    ///
    /// 0 = mapped; -1 = not (no free row, no frame, no page table - only
    /// under real memory pressure). The outcome is recorded per process
    /// (SignalPagesReady) so the kernel never promises what it cannot do:
    ///   * fork fails with ENOMEM (the child would inherit the parent's
    ///     handlers with no window to run them);
    ///   * exec / spawn go on (their point of no return is past), but the
    ///     process starts with default actions only and installing a
    ///     catching handler is refused with ENOMEM (Process.CheckHandler) -
    ///     instead of "succeeding" and then dying on the unmapped trampoline
    ///     at the first caught signal. SIG_DFL / SIG_IGN keep working.
    /// </summary>
    private static int[] sigReady;      // [pid] 1 = the signal window is mapped
    private static int sigFailNext;     // FT_SIGFAIL test hook: the next reservation fails

    /// <summary>1 iff pid's signal trampoline + stack are mapped.</summary>
    public static int SignalPagesReady(int pid)
    {
        if (sigReady == null || pid < 0 || pid >= Process.SlotCap)
            return 0;
        return sigReady[pid];
    }

    public static void FailNextSignalPages(int on)
    {
        sigFailNext = 0;
        if (on != 0)
            sigFailNext = 1;
    }

    public static int ReserveSignalPages(int pid, long cr3)
    {
        if (sigReady == null)
            sigReady = new int[Process.SLOT_LIMIT];
        sigReady[pid] = 0;
        if (sigFailNext != 0)
        {
            sigFailNext = 0;                     // FT_SIGFAIL: as if out of frames
            return -1;
        }
        // A free row first: this used to write slot 0 unconditionally, which
        // would overwrite a live row (e.g. a fork child whose parent had no
        // signal row, so the clone put a real mapping in slot 0).
        EnsureRows(pid, 1);
        int baseSlot = VmaSlotIndex(pid, 0);
        int row = FindFreeVmaSlot(baseSlot);
        if (row < 0)
            return -1;
        long codeFrame = Memory.AllocFrame();
        long stackFrame = Memory.AllocFrame();
        if (codeFrame == 0 || stackFrame == 0)
        {
            if (codeFrame != 0) Memory.FreeFrame(codeFrame);
            if (stackFrame != 0) Memory.FreeFrame(stackFrame);
            return -1;
        }
        Memory.ZeroPage(codeFrame);
        Memory.ZeroPage(stackFrame);

        // mov eax, <SYS_SIGRETURN> ; int 0x80 ; hlt (pad to 8 bytes, never
        // reached - sigreturn never returns to this point). Built from the
        // real syscall constant via shifts, not a hand-computed hex
        // literal, so this can never silently drift from the real number.
        int sr = Syscall.SYS_SIGRETURN;
        long code = 0xB8L
            | ((long)(sr & 0xFF) << 8)
            | ((long)((sr >> 8) & 0xFF) << 16)
            | ((long)((sr >> 16) & 0xFF) << 24)
            | ((long)((sr >> 24) & 0xFF) << 32)
            | (0xCDL << 40)
            | (0x80L << 48)
            | (0xF4L << 56);
        Memory.WriteU64(codeFrame, code);
        // +8: the LAL one, for an rt_sigaction handler without SA_RESTORER:
        // mov eax, 15 (rt_sigreturn) ; syscall ; hlt
        Memory.WriteU64(codeFrame + LalTrampolineOffset, 0xB8L | (15L << 8) | (0x0FL << 40) | (0x05L << 48) | (0xF4L << 56));

        // Both mappings or neither, and the VMA row only after both: a
        // failed Map (no page-table frame) must not leave a row that claims
        // the window is mapped, or a frame mapped with no row to free it.
        if (AddressSpace.Map(cr3, SignalTrampolineBase, codeFrame, Paging.Present | Paging.User) != 0)
        {
            Memory.FreeFrame(codeFrame);
            Memory.FreeFrame(stackFrame);
            return -1;
        }
        if (AddressSpace.Map(cr3, SignalStackPage, stackFrame, Paging.Present | Paging.User | Paging.Writable | Paging.NoExecute) != 0)
        {
            AddressSpace.Unmap(cr3, SignalTrampolineBase);
            Memory.FreeFrame(codeFrame);
            Memory.FreeFrame(stackFrame);
            return -1;
        }

        VmaStart[row] = SignalTrampolineBase;
        VmaEnd[row] = SignalWindowEnd;
        VmaProt[row] = Process.PROT_READ | Process.PROT_EXEC;
        Normalize(baseSlot);
        sigReady[pid] = 1;
        return 0;
    }

    /// <summary>
    /// First-fit search for a `size`-byte run inside [MmapBase,
    /// MmapWindowEnd) that doesn't overlap any of this pid's live VMAs -
    /// replaces the old pure bump allocator (only ever grew a high-water
    /// mark, never reused a Munmap'd hole - see this class's own top
    /// doc comment history). No separate free-range tree/list needed:
    /// RowsPerProc is only 8, so scanning the existing live rows
    /// directly is simpler and just as fast at this scale.
    ///
    /// Standard "bump past the collision" interval-scan algorithm: try a
    /// candidate start, check it against every live VMA; if any overlaps,
    /// jump the candidate to the furthest colliding VmaEnd and retry.
    /// Every retry either finds a fit or passes at least one more live
    /// VMA's end, so this always terminates within RowsPerProc+1
    /// tries. Correct regardless of VMA order (every live row is
    /// re-checked against the CURRENT candidate on every iteration, not
    /// incrementally) - unlike a bump allocator, this returns the LOWEST
    /// available address, so a freed hole is naturally preferred over
    /// growing the window further. Returns -1 if nothing big enough
    /// exists before MmapWindowEnd.
    /// </summary>
    private static int FirstFitStart(int baseSlot, int size)
    {
        // The signal window [SignalTrampolineBase, SignalWindowEnd) at the
        // start of the mmap window is reserved for every process, whether or
        // not its signal row exists: ReserveSignalPages may have failed under
        // memory pressure, and mmap must still never hand out the addresses
        // signal delivery writes its frames to and returns through.
        int candidate = SignalWindowEnd;
        int tries = 0;
        while (tries <= RowsPerProc)
        {
            int candidateEnd = candidate + size;
            if (candidateEnd < candidate || candidateEnd > AddressSpace.MmapWindowEnd)
                return -1; // overflow, or ran past the window - no fit

            int collidedEnd = -1;
            int i = 0;
            while (i < RowsPerProc)
            {
                int idx = baseSlot + i;
                if (VmaStart[idx] >= 0 && candidate < VmaEnd[idx] && candidateEnd > VmaStart[idx])
                {
                    if (VmaEnd[idx] > collidedEnd)
                        collidedEnd = VmaEnd[idx];
                }
                i = i + 1;
            }
            if (collidedEnd < 0)
                return candidate; // no live VMA overlaps - this is the spot

            candidate = collidedEnd;
            tries = tries + 1;
        }
        return -1;
    }

    /// <summary>
    /// mmap(MAP_ANONYMOUS|MAP_PRIVATE only). First-fit allocates `length`
    /// (rounded up to a page) somewhere in [MmapBase, MmapWindowEnd),
    /// reusing a hole freed by an earlier Munmap when one is big enough -
    /// see FirstFitStart's own doc comment for the search itself. Maps
    /// every page against the shared canonical zero frame (COW-marked if
    /// PROT_WRITE was requested - see this class's own doc comment),
    /// records a new VMA slot. Returns the chosen start VA, or a negated
    /// errno on failure.
    /// </summary>
    /// <summary>LAL mmap: shared 0 private, 1 anonymous MAP_SHARED, 2 a
    /// MAP_SHARED file row (see MapRow).</summary>
    public static int MmapEx(int length, int prot, int shared)
    {
        mmapShared = shared;
        int r = Mmap(length, prot, 0);
        mmapShared = 0;
        return r;
    }

    private static int mmapShared;

    public static int Mmap(int length, int prot, int flags)
    {
        int pid = Process.MemOf(Process.GetCurrentId());   // a thread: its group's rows
        if (pid < 0 || pid >= Process.SlotCap)
            return Capability.Fail(Capability.EINVAL);
        long cr3 = Process.GetCr3(pid);
        if (cr3 == 0)
            return Capability.Fail(Capability.EINVAL);

        if (length <= 0)
            return Capability.Fail(Capability.EINVAL);
        // MAP_SHARED: anonymous shared memory - real frames,
        // writable in every mapping, shared with fork children (MapRow,
        // shared = 1; file pages: PageCache.Adopt).
        int shared = mmapShared;
        if ((flags & MAP_SHARED) != 0)
            shared = 1;
        // Same W^X rule Process.Protect already enforces - reuse the
        // identical PROT_* constants, not new ones.
        if ((prot & Process.PROT_WRITE) != 0 && (prot & Process.PROT_EXEC) != 0)
            return Capability.Fail(Capability.EINVAL);

        int rounded = (length + Memory.FrameSize - 1) & -Memory.FrameSize;
        if (rounded < length) // overflow rounding up
            return Capability.Fail(Capability.EINVAL);

        EnsureRows(pid, 1);                  // before any row index is taken
        int baseSlot = VmaSlotIndex(pid, 0);

        int start = FirstFitStart(baseSlot, rounded);
        if (start < 0)
            return Capability.Fail(Capability.ENOMEM);
        return MapRow(pid, cr3, baseSlot, start, rounded, prot, shared);
    }

    /// <summary>
    /// mmap MAP_FIXED (LAL): the range [addr, addr+length) exactly, replacing
    /// whatever was mapped there (munmap first - Linux), or with noReplace
    /// (MAP_FIXED_NOREPLACE) EEXIST if anything is. Only inside the mmap
    /// window past the signal pages: elsewhere ENOMEM (M12's fixed windows).
    /// </summary>
    public static int MmapFixed(int addr, int length, int prot, int noReplace)
    {
        return MmapFixedEx(addr, length, prot, noReplace, 0);
    }

    /// <summary>MmapFixed; shared = 1: an anonymous MAP_SHARED row.</summary>
    public static int MmapFixedEx(int addr, int length, int prot, int noReplace, int shared)
    {
        int pid = Process.MemOf(Process.GetCurrentId());
        if (pid < 0 || pid >= Process.SlotCap)
            return Capability.Fail(Capability.EINVAL);
        long cr3 = Process.GetCr3(pid);
        if (cr3 == 0 || length <= 0 || (addr & (Memory.FrameSize - 1)) != 0)
            return Capability.Fail(Capability.EINVAL);
        if ((prot & Process.PROT_WRITE) != 0 && (prot & Process.PROT_EXEC) != 0)
            return Capability.Fail(Capability.EINVAL);
        int rounded = (length + Memory.FrameSize - 1) & -Memory.FrameSize;
        if (rounded < length || addr < SignalWindowEnd || addr > AddressSpace.MmapWindowEnd - rounded)
            return Capability.Fail(Capability.ENOMEM);
        EnsureRows(pid, 3);                  // the munmap below (a split) + the new row: no re-layout after this
        int baseSlot = VmaSlotIndex(pid, 0);
        int i = 0;
        while (i < RowsPerProc)
        {
            int s = VmaStart[baseSlot + i];
            if (s >= 0 && s < addr + rounded && VmaEnd[baseSlot + i] > addr)
            {
                if (noReplace != 0)
                    return Capability.Fail(Capability.EEXIST);
                if (Munmap(addr, rounded) != 0)
                    return -1;                       // errno set (a split with no free row)
                break;
            }
            i = i + 1;
        }
        return MapRow(pid, cr3, baseSlot, addr, rounded, prot, shared);
    }

    // One new row [start, start+rounded) of fresh zero pages (see Mmap).
    /// <summary>VmaProt bit of a MAP_SHARED row (anonymous or file): its pages
    /// carry Paging.Shared - one frame, writable in every mapping, fork
    /// shares it as is. Kept by mprotect splits; munmap / teardown collect
    /// its dirty file pages for write-back (PageCache).</summary>
    public const int VMA_SHARED_K = 0x400;
    /// <summary>VmaProt bit: a MAP_SHARED file row whose fd was read-only -
    /// mprotect(PROT_WRITE) on it is EACCES (Linux).</summary>
    public const int VMA_NOWRITE_K = 0x800;

    /// <summary>Rows of the current process inside [start, end) get
    /// VMA_NOWRITE_K (they were split there by the mprotect before).</summary>
    public static void MarkNoWrite(int start, int end)
    {
        int pid = Process.MemOf(Process.GetCurrentId());
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        int baseSlot = VmaSlotIndex(pid, 0);
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] >= start && VmaStart[idx] >= 0 && VmaEnd[idx] <= end)
                VmaProt[idx] = VmaProt[idx] | VMA_NOWRITE_K;
            i = i + 1;
        }
    }

    // An anonymous MAP_SHARED row: real zeroed frames from the start (no
    // zero-frame COW - a write must land in the frame every sharer maps).
    private static int MapRowShared(int pid, long cr3, int baseSlot, int start, int rounded, int prot)
    {
        int end = start + rounded;
        int slot = -1;
        int i = 0;
        while (i < RowsPerProc)
        {
            if (VmaStart[baseSlot + i] < 0)
            {
                slot = i;
                break;
            }
            i = i + 1;
        }
        if (slot < 0 || Memory.FreeFrameCount() < rounded / Memory.FrameSize)
            return Capability.Fail(Capability.ENOMEM);
        int pflags = SharedPteFlags(prot);
        int page = start;
        while (page < end)
        {
            long f = Memory.AllocFrame();
            if (f == 0)
            {
                AddressSpace.UnmapAndFreeRange(cr3, start, page);
                return Capability.Fail(Capability.ENOMEM);
            }
            Memory.ZeroPage(f);
            if (AddressSpace.Map(cr3, page, f, pflags) != 0)
            {
                Memory.FreeFrame(f);
                AddressSpace.UnmapAndFreeRange(cr3, start, page);
                return Capability.Fail(Capability.ENOMEM);
            }
            page = page + Memory.FrameSize;
        }
        if ((prot & PROT_NONE_K) != 0)
            prot = PROT_NONE_K;
        VmaStart[baseSlot + slot] = start;
        VmaEnd[baseSlot + slot] = end;
        VmaProt[baseSlot + slot] = prot | VMA_SHARED_K;
        Normalize(baseSlot);
        CheckRange(pid, OP_MMAP, start, end);
        return start;
    }

    /// <summary>The PTE flags of a shared page with protection prot.</summary>
    public static int SharedPteFlags(int prot)
    {
        if ((prot & PROT_NONE_K) != 0)
            return Paging.Present | Paging.NoExecute | Paging.Shared;   // no access (no User)
        int f = Paging.Present | Paging.User | Paging.Shared;
        if ((prot & Process.PROT_WRITE) != 0)
            f = f | Paging.Writable;
        if ((prot & Process.PROT_EXEC) == 0)
            f = f | Paging.NoExecute;
        return f;
    }

    private static int MapRow(int pid, long cr3, int baseSlot, int start, int rounded, int prot, int shared)
    {
        int end = start + rounded;
        if (shared == 1)
            return MapRowShared(pid, cr3, baseSlot, start, rounded, prot);
        // shared == 2: a MAP_SHARED file row - zero pages now, filled by the
        // SYS_PREAD, then adopted into the page cache (PageCache.Adopt); the
        // row is shared from the start, so it never merges with a private one

        int slot = -1;
        int i = 0;
        while (i < RowsPerProc)
        {
            if (VmaStart[baseSlot + i] < 0)
            {
                slot = i;
                break;
            }
            i = i + 1;
        }
        if (slot < 0)
            return Capability.Fail(Capability.ENOMEM);

        // (COW): every fresh page starts out mapping the shared zero
        // frame - Paging.Writable is deliberately NEVER set here even
        // when PROT_WRITE was requested. A page that WOULD be writable
        // gets Cow instead, deferring a real private frame until first
        // write (a fault, or a kernel-mode write resolved via
        // UserAccess.IsValidUserBufferForWrite). A page requested WITHOUT
        // PROT_WRITE also shares the zero frame, permanently, with no Cow
        // bit - a write attempt there is a genuine violation and correctly
        // stays fatal, matching real mmap(PROT_READ) semantics.
        int pflags = Paging.Present | Paging.User;
        if ((prot & Process.PROT_EXEC) == 0)
            pflags = pflags | Paging.NoExecute;
        if ((prot & Process.PROT_WRITE) != 0)
            pflags = pflags | Paging.Cow;
        if ((prot & PROT_NONE_K) != 0)
        {
            prot = PROT_NONE_K;                      // LAL PROT_NONE: no access (VmaProtect.cs)
            pflags = Paging.Present | Paging.NoExecute;
        }

        // Fast: the zero frame's references in one step, then a page table
        // at a time (as Process.Sbrk's grow) - one Map + RetainFrame a page
        // held the BKL up to 16 ms for a big mapping. No room left in the
        // zero frame's count: page by page below, as before.
        int want = rounded / Memory.FrameSize;
        int page = start;
        if (want > 1 && Memory.AddRefs(ZeroFramePhys, want) == 0)
        {
            int stop = Paging.MapRangeTo(cr3, start, end, ZeroFramePhys, pflags);
            int mapped = Paging.MappedByRange;
            if (mapped < want)
                Memory.AddRefs(ZeroFramePhys, mapped - want);   // already present / not reached: not ours
            page = stop;                    // no table there (PtIn makes no PDPT): the rest page by page
        }
        while (page < end)
        {
            if (AddressSpace.Map(cr3, page, ZeroFramePhys, pflags) != 0)
            {
                // (COW): use UnmapAndFreeRange, not a private rollback
                // helper - it already calls Memory.ReleaseFrame (not
                // FreeFrame) per page, which is required here: this range
                // maps the SHARED zero frame, so a naive FreeFrame would
                // fully free it back to the bitmap after rolling back just
                // one page, while it's still Present in every other
                // mapping referencing it.
                AddressSpace.UnmapAndFreeRange(cr3, start, page);
                return Capability.Fail(Capability.ENOMEM);
            }
            Memory.RetainFrame(ZeroFramePhys);
            page = page + Memory.FrameSize;
        }

        if (shared == 2)
            prot = prot | VMA_SHARED_K;
        VmaStart[baseSlot + slot] = start;
        VmaEnd[baseSlot + slot] = end;
        VmaProt[baseSlot + slot] = prot;
        Normalize(baseSlot);
        CheckRange(pid, OP_MMAP, start, end);
        return start;
    }

    /// <summary>
    /// munmap. addr must be page-aligned (POSIX: EINVAL otherwise); length
    /// rounds up to a page (POSIX behavior). Unmapping a range with no
    /// corresponding VMA at all is a silent success (matches POSIX
    /// munmap-of-unmapped-region and every real libc caller's actual
    /// expectations - different in kind from this kernel's "fail loudly"
    /// style elsewhere, which guards against broken invariants, not
    /// idempotent teardown, same category as VFS.Close's own idempotence)
    /// - only malformed *arguments* (bad align, len&lt;=0, overflow) are
    /// errors. A required split that can't get a free VMA slot fails the
    /// WHOLE call with ENOMEM before mutating anything (checked in a dry
    /// -run pass first), matching real munmap's own legitimate ENOMEM
    /// failure mode - never partially unmaps pages and then fails the
    /// metadata update, which would desync the VMA table from what's
    /// actually mapped.
    /// </summary>
    public static int Munmap(int addr, int length)
    {
        int pid = Process.MemOf(Process.GetCurrentId());   // a thread: its group's rows
        if (pid < 0 || pid >= Process.SlotCap)
            return Capability.Fail(Capability.EINVAL);
        long cr3 = Process.GetCr3(pid);
        if (cr3 == 0)
            return Capability.Fail(Capability.EINVAL);

        if (length <= 0)
            return Capability.Fail(Capability.EINVAL);
        if ((addr & (Memory.FrameSize - 1)) != 0)
            return Capability.Fail(Capability.EINVAL);

        int rounded = (length + Memory.FrameSize - 1) & -Memory.FrameSize;
        if (rounded < length)
            return Capability.Fail(Capability.EINVAL);
        int reqEnd = addr + rounded;
        if (reqEnd < addr)
            return Capability.Fail(Capability.EINVAL);

        // Signals: refuse to touch the reserved trampoline/stack window -
        // ReserveSignalPages registers it as an ordinary-looking VMA row
        // (so Mmap's own FirstFitStart naturally steers new allocations
        // around it), but that alone doesn't stop an unrelated munmap()
        // call whose address range happens to overlap it from tearing it
        // down anyway - checked explicitly here instead.
        if (addr < SignalWindowEnd && reqEnd > SignalTrampolineBase)
            return Capability.Fail(Capability.EINVAL);

        EnsureRows(pid, 1);                  // a split takes one more row
        int baseSlot = VmaSlotIndex(pid, 0);
        if (TouchesDevice(baseSlot, addr, reqEnd) != 0)
            return Capability.Fail(Capability.EINVAL);   // device memory is not unmapped piecemeal

        // Pass 1: dry run - count interior-hole splits this call would
        // need, and how many free slots exist. Fail atomically (no
        // partial unmap) if there aren't enough.
        int splitsNeeded = 0;
        int freeSlots = 0;
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] < 0)
            {
                freeSlots = freeSlots + 1;
            }
            else if (addr < VmaEnd[idx] && reqEnd > VmaStart[idx])
            {
                if (addr > VmaStart[idx] && reqEnd < VmaEnd[idx])
                    splitsNeeded = splitsNeeded + 1;
            }
            i = i + 1;
        }
        if (splitsNeeded > freeSlots)
            return Capability.Fail(Capability.ENOMEM);

        // Pass 2: apply. Every overlapping VMA is handled as exact-match/
        // fully-consumed, left-trim, right-trim, or interior split.
        i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] >= 0 && addr < VmaEnd[idx] && reqEnd > VmaStart[idx])
            {
                int vStart = VmaStart[idx];
                int vEnd = VmaEnd[idx];

                int freeStart = vStart;
                if (addr > vStart)
                    freeStart = addr;
                int freeEnd = vEnd;
                if (reqEnd < vEnd)
                    freeEnd = reqEnd;

                PageCache.CollectDirty(cr3, freeStart, freeEnd);   // MAP_SHARED file pages: written back after
                AddressSpace.UnmapAndFreeRange(cr3, freeStart, freeEnd);

                if (addr <= vStart && reqEnd >= vEnd)
                {
                    VmaStart[idx] = -1;
                    VmaEnd[idx] = 0;
                    VmaProt[idx] = 0;
                }
                else if (addr <= vStart)
                {
                    VmaStart[idx] = reqEnd;
                }
                else if (reqEnd >= vEnd)
                {
                    VmaEnd[idx] = addr;
                }
                else
                {
                    // interior hole - split into left remainder (this
                    // slot, shrunk) + right remainder (a new slot;
                    // guaranteed available by pass 1's count).
                    int rightStart = reqEnd;
                    int rightEnd = vEnd;
                    int savedProt = VmaProt[idx];
                    VmaEnd[idx] = addr;

                    int newSlot = -1;
                    int j = 0;
                    while (j < RowsPerProc)
                    {
                        if (VmaStart[baseSlot + j] < 0)
                        {
                            newSlot = j;
                            break;
                        }
                        j = j + 1;
                    }
                    VmaStart[baseSlot + newSlot] = rightStart;
                    VmaEnd[baseSlot + newSlot] = rightEnd;
                    VmaProt[baseSlot + newSlot] = savedProt;
                }
            }
            i = i + 1;
        }

        Normalize(baseSlot);
        PageCache.Trim();
        if (PageCache.DirtyCount() > 0)
            Process.FsKickWriteback();
        CheckRange(pid, OP_MUNMAP, addr, reqEnd);
        return 0;
    }

    private static int FindFreeVmaSlot(int baseSlot)
    {
        int j = 0;
        while (j < RowsPerProc)
        {
            if (VmaStart[baseSlot + j] < 0)
                return baseSlot + j;
            j = j + 1;
        }
        return -1; // unreachable - caller already verified enough free slots
    }

    /// <summary>
    /// Process teardown (called from Process.Reap, after that pid's cr3
    /// is about to be AddressSpace.Free'd - same "only safe because the
    /// whole address space dies right after" contract FreeMappedRange
    /// documents, and the same pattern Reap already uses for
    /// HeapStart/HeapEnd). Frees every live VMA's frames; does not bother
    /// unmapping (about to be torn down wholesale) or resetting slots
    /// beyond what's needed for correctness on pid reuse.
    /// </summary>
    public static void FreeAllForProcess(int pid, long cr3)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        int baseSlot = VmaSlotIndex(pid, 0);
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] >= 0)
            {
                if (IsDeviceRow(idx) != 0)
                    AddressSpace.UnmapRange(cr3, VmaStart[idx], VmaEnd[idx]);   // device frames are not RAM
                else
                {
                    if ((VmaProt[idx] & VMA_SHARED_K) != 0)
                        PageCache.CollectDirty(cr3, VmaStart[idx], VmaEnd[idx]);   // a dying process's writes still reach the file
                    AddressSpace.FreeMappedRange(cr3, VmaStart[idx], VmaEnd[idx]);
                }
                VmaStart[idx] = -1;
                VmaEnd[idx] = 0;
                VmaProt[idx] = 0;
            }
            i = i + 1;
        }
        PageCache.Trim();
        if (PageCache.DirtyCount() > 0)
            Process.FsKickWriteback();
    }

    /// <summary>
    /// fork(): clones every live VMA row (VmaStart/VmaEnd/VmaProt) from
    /// parentPid's slots into childPid's, and COW-clones each row's
    /// actual page content via AddressSpace.CloneRange. No VA translation
    /// needed - the mmap window is a fixed range identical in every
    /// process's own CR3 (see this file's own top-of-file doc comment),
    /// so a parent row's [start,end) is copied straight into the child's
    /// same-index row. Returns 0 on success, -1 on allocation failure
    /// (caller rolls back via FreeAllForProcess(childPid, dstCr3) +
    /// AddressSpace.Free, matching CloneRange's own contract).
    /// </summary>
    /// <summary>Process.VerifyForkClone: 1 iff child has exactly parent's
    /// live VMA rows (same start, end, prot - as a set), the signal row
    /// included (each process has its own, at the same fixed place).</summary>
    public static int SameRowsAfterFork(int parentPid, int childPid)
    {
        int pb = VmaSlotIndex(parentPid, 0);
        int cb = VmaSlotIndex(childPid, 0);
        int np = 0;
        int nc = 0;
        int i = 0;
        while (i < RowsPerProc)
        {
            if (VmaStart[cb + i] >= 0)
                nc = nc + 1;
            if (VmaStart[pb + i] >= 0)
            {
                np = np + 1;
                int found = 0;
                int j = 0;
                while (j < RowsPerProc)
                {
                    if (VmaStart[cb + j] == VmaStart[pb + i] && VmaEnd[cb + j] == VmaEnd[pb + i]
                        && VmaProt[cb + j] == VmaProt[pb + i])
                        found = 1;
                    j = j + 1;
                }
                if (found == 0)
                    return 0;
            }
            i = i + 1;
        }
        if (np != nc)
            return 0;
        return 1;
    }

    public static int CloneAllForFork(int parentPid, int childPid, long parentCr3, long childCr3)
    {
        if (parentPid < 0 || parentPid >= Process.SlotCap)
            return -1;
        if (childPid < 0 || childPid >= Process.SlotCap)
            return -1;
        int parentBase = VmaSlotIndex(parentPid, 0);
        int childBase = VmaSlotIndex(childPid, 0);
        int i = 0;
        while (i < RowsPerProc)
        {
            int pIdx = parentBase + i;
            int cIdx = childBase + i;
            // Signals: the reserved trampoline/stack window is deliberately
            // NOT cloned/COW-shared here - each process needs its OWN
            // independent signal-delivery stack (sharing it across a fork
            // would let concurrent signal handling in parent and child
            // corrupt each other's handler-call frame). Process.Fork calls
            // VMA.ReserveSignalPages(childPid, childCr3) separately, right
            // after this function returns, to give the child its own pages.
            if (VmaStart[pIdx] >= 0 && VmaStart[pIdx] != SignalTrampolineBase)
            {
                // Recording the child VMA only after success is safe
                // because CloneRange is all-or-nothing: a failed clone
                // leaves no child mapping behind, and every earlier,
                // already-recorded VMA is freed by FreeAllForProcess.
                // Device rows are inherited too (POSIX: every mapping is):
                // the same device pages, shared, no COW, no refcount.
                if (IsDeviceRow(pIdx) != 0)
                {
                    if (AddressSpace.CloneDeviceRange(parentCr3, childCr3, VmaStart[pIdx], VmaEnd[pIdx]) != 0)
                        return -1;
                }
                else if (AddressSpace.CloneRange(parentCr3, childCr3, VmaStart[pIdx], VmaEnd[pIdx]) != 0)
                    return -1;
                VmaStart[cIdx] = VmaStart[pIdx];
                VmaEnd[cIdx] = VmaEnd[pIdx];
                VmaProt[cIdx] = VmaProt[pIdx];
            }
            i = i + 1;
        }
        Normalize(childBase);
        return 0;
    }
}
