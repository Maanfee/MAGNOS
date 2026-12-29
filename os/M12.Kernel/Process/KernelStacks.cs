using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// Per-process kernel stacks with a guard page and a canary.
///
/// Before: one 4KB physical frame per process, used straight through the
/// identity map - an overflow silently overwrote whatever physical frame
/// lay below it (a page table, another process's memory).
///
/// Now: a fixed kernel window (WindowBase, KSTACK_WINDOW_SIZE: SLOT_LIMIT
/// slots, 32MB since step 5 of docs/EN/ProcessList.md), one SlotSize slot per
/// process slot:
///   [ guard: GuardBytes, never mapped ][ stack: StackPages mapped, NX ]
///   ^ slot base                        ^ Bottom(pid)          Top(pid) ^
/// Overflowing into the guard faults. The CPU cannot push that #PF's frame
/// onto the same dead stack, so it raises #DF, which runs on its own IST1
/// stack (gdt.asm/idt.asm) and panics with "KERNEL STACK OVERFLOW" (isr.asm)
/// instead of triple-faulting.
///
/// The window must look identical in EVERY address space: kernel code keeps
/// running on the current kernel stack right after SwitchTo loads another
/// process's CR3. AddressSpace.Create clones the kernel's page tables, so
/// the window's page tables (one per 2MB piece, IsSharedPt) are instead
/// LINKED into every new PD and never freed with it - mapping/unmapping a stack here is then visible
/// everywhere at once. The window sits inside the identity-mapped range
/// (addresses here must stay below 4GB), so Memory.Initialize reserves its
/// physical frames: nothing allocatable may hide behind it.
///
/// Debug aids: a canary at the bottom of every stack (checked each tick by
/// CheckCanaries) and a fill pattern that lets HighWater measure the
/// deepest point any stack ever reached.
/// </summary>
public static class KernelStacks
{
    public const int WindowBase = M12.Abi.KernelConstants.KSTACK_WINDOW_BASE;     // 2MB-aligned, one PD entry
    public const int WindowBytes = M12.Abi.KernelConstants.KSTACK_WINDOW_SIZE;     // SLOT_LIMIT slots
    public const int Chunks = WindowBytes >> 21;  // 2MB pieces, one shared page table each
    public const int SlotSize = M12.Abi.KernelConstants.KSTACK_SLOT_SIZE;          // 32KB per slot
    public const int StackPages = 4;             // 16KB of stack...
    public const int GuardBytes = SlotSize - StackPages * 4096; // ...over a 16KB guard
    public const long Canary = 0x5941_4E43_4B54_534BL; // "KSTKCNAY"
    private const int FillWord = 0x4B53_4B53;    // "KSKS": never-touched stack word
    public const int CanaryChecks = 1;           // debug: verify canaries every tick
    // Debug only, keep 0: 1 makes SchedVerify(99) recurse in the kernel until
    // the stack hits its guard page - proves guard -> #DF -> IST1 -> message
    // ("KERNEL STACK OVERFLOW"), and halts the machine. Never ship as 1: any
    // process could stop the kernel with it.
    public const int OverflowSelfTest = 0;

    private static long[] sharedPts;             // [chunk] its page table (physical)
    private static int deferredPid;
    private static int canaryReports;
    private static int maxUsed;                  // deepest use seen, bytes (any pid)

    /// <summary>1 iff pt is one of the window's page tables, shared by every
    /// address space (AddressSpace.Create links them, Free must skip them).</summary>
    public static int IsSharedPt(long pt)
    {
        int c = 0;
        while (sharedPts != null && c < Chunks)
        {
            if (sharedPts[c] == pt)
                return 1;
            c = c + 1;
        }
        return 0;
    }

    /// <summary>1 iff the 2MB piece at va is part of the window.</summary>
    public static int InWindow(long va)
    {
        if (va >= WindowBase && va < (long)WindowBase + WindowBytes)
            return 1;
        return 0;
    }

    /// <summary>1 iff the 16 bytes at va are on a process's kernel stack (its
    /// pages, not the guard) or on this CPU's own (gs-free: any CPU's).</summary>
    public static int InStack(long va)
    {
        if (InWindow(va) != 0)
            return (va - WindowBase) % SlotSize >= GuardBytes ? 1 : 0;
        int c = 0;
        while (c < SMP.CpuCount())
        {
            long top = CpuArea.Get64(c, M12.Abi.PerCpu.PCPU_KSTACK);
            if (va < top && top - va <= StackPages * 4096)
                return 1;
            c = c + 1;
        }
        return 0;
    }

    public static long Top(int pid)
    {
        return (long)WindowBase + (long)(pid + 1) * SlotSize;
    }

    public static long Bottom(int pid)
    {
        return (long)WindowBase + (long)pid * SlotSize + GuardBytes;
    }

    /// <summary>After Paging.Initialize, before any process exists: replace
    /// the window's 2MB identity mappings in the kernel's own page tables with
    /// empty page tables (every slot starts unmapped).</summary>
    public static void Initialize()
    {
        deferredPid = -1;
        canaryReports = 0;
        maxUsed = 0;
        sharedPts = new long[Chunks];
        releasedFrames = new long[ReleasedMax * StackPages];
        releasedPid = new int[ReleasedMax];
        releasedCount = 0;
        long cr3 = X64.ReadCR3();
        long pdpt = Memory.ReadU64(cr3) & Paging.PhysMask;
        long pd = Memory.ReadU64(pdpt) & Paging.PhysMask;     // PDPT[0]: 0..1GB
        int c = 0;
        while (c < Chunks)
        {
            long pt = Memory.AllocFrame();
            if (pt == 0)
            {
                PanicScreen.Stop("FATAL: no frame for the kernel stack page tables");
            }
            Memory.ZeroPage(pt);
            Memory.WriteU64(pd + ((WindowBase >> 21) + c) * 8L, pt | Paging.Present | Paging.Writable);
            sharedPts[c] = pt;
            c = c + 1;
        }
        X64.WriteCR3(cr3);                                     // flush the old huge entries
    }

    private static long PteAddr(long va)
    {
        long off = va - WindowBase;
        return sharedPts[(int)(off >> 21)] + ((off >> 12) & 511) * 8;
    }

    /// <summary>Map pid's stack (fresh zeroed frames, NX, supervisor) and
    /// return its top, or 0 if out of memory (nothing left mapped).</summary>
    public static long Map(int pid)
    {
        if (pid < 0 || pid >= M12.Abi.KernelConstants.SLOT_LIMIT)
            return 0;
        FreeDeferredIfSafe();
        // its slot's last stack may still wait for its shootdown: then it gets
        // those same frames back - another CPU's stale translation of these
        // addresses points at them, so none is needed (the slot is reused at
        // once after a reap: a fork would flush every time)
        int k = ReleasedIndex(pid);
        long bottom = Bottom(pid);
        int i = 0;
        while (i < StackPages)
        {
            long va = bottom + (long)i * 4096;
            long frame = 0;
            if (k >= 0)
            {
                frame = releasedFrames[k * StackPages + i];
                releasedFrames[k * StackPages + i] = 0;
            }
            if (frame == 0)
                frame = Memory.AllocFrame();
            if (frame == 0 && releasedCount > 0)
            {
                FlushReleased();                  // the waiting frames first (entry k too: gone)
                k = -1;
                frame = Memory.AllocFrame();
            }
            if (frame == 0)
            {
                UnmapRange(bottom, i, pid);
                FlushReleased();
                return 0;
            }
            Memory.ZeroPage(frame);
            Memory.WriteU64(PteAddr(va), frame | Paging.Present | Paging.Writable | Paging.NxBit);
            Memory.Invlpg((int)va);
            i = i + 1;
        }
        if (k >= 0)
            DropReleased(k);
        // Fill with the pattern (HighWater), then the canary at the very bottom.
        long a = bottom;
        long top = Top(pid);
        while (a < top)
        {
            Memory.WriteU32(a, FillWord);
            a = a + 4;
        }
        Memory.WriteU64(bottom, Canary);
        return top;
    }

    /// <summary>pid is gone: unmap and free its stack - unless we are
    /// running on it right now (Reap runs inside SwitchTo on the dying
    /// child's own stack), then it is freed at the next safe point.</summary>
    public static void Release(int pid)
    {
        if (pid < 0 || pid >= M12.Abi.KernelConstants.SLOT_LIMIT)
            return;
        NoteHighWater(pid);
        long rsp = X64.ReadRSP();
        if (rsp >= (long)WindowBase + (long)pid * SlotSize && rsp < Top(pid))
        {
            FreeDeferredIfSafe();                 // at most one can be deferred
            deferredPid = pid;
            return;
        }
        UnmapRange(Bottom(pid), StackPages, pid);
    }

    /// <summary>Free a deferred stack once we no longer run on it (called on
    /// every Map, the BSP's timer tick, a CPU going idle and the free-memory
    /// queries). SMP: safe from any CPU - only the CPU holding the big kernel
    /// lock can be on a dead pid's stack, and it moves to its own stack
    /// (gs:PCPU_KSTACK) before it lets the lock go.</summary>
    public static void FreeDeferredIfSafe()
    {
        int d = deferredPid;
        if (d < 0)
            return;
        long rsp = X64.ReadRSP();
        if (rsp >= (long)WindowBase + (long)d * SlotSize && rsp < Top(d))
            return;
        deferredPid = -1;
        UnmapRange(Bottom(d), StackPages, d);
    }

    /// <summary>The free-memory queries (exact counts): the deferred stack
    /// and every released one waiting for its shootdown are freed now.</summary>
    public static void FreeAllReleased()
    {
        FreeDeferredIfSafe();
        FlushReleased();
    }

    // The window is shared: every CPU flushes before a frame is freed. A
    // released stack's entries are cleared at once (and on this CPU), its
    // frames wait: one shootdown for ReleasedMax stacks, then their frames
    // (FlushReleased). Was one a page - StackPages IPI rounds to every CPU
    // a reap, then one a stack: ~140 us each, the halted CPUs wake for it
    // (most of a reap's second half, `test spawnbench`). pages <= StackPages.
    private const int ReleasedMax = 8;
    private static long[] releasedFrames;        // [stack * StackPages + page], made in Initialize
    private static int[] releasedPid;            // [stack] its slot
    private static int releasedCount;

    private static void UnmapRange(long bottom, int pages, int pid)
    {
        if (releasedCount >= ReleasedMax)
            FlushReleased();
        int k = releasedCount;
        int any = 0;
        int i = 0;
        while (i < StackPages)
        {
            long f = 0;
            if (i < pages)
            {
                long va = bottom + (long)i * 4096;
                long pte = Memory.ReadU64(PteAddr(va));
                if ((pte & Paging.Present) != 0)
                {
                    Memory.WriteU64(PteAddr(va), 0);
                    Memory.Invlpg((int)va);
                    f = pte & Paging.PhysMask;
                    any = 1;
                }
            }
            releasedFrames[k * StackPages + i] = f;
            i = i + 1;
        }
        if (any == 0)
            return;
        releasedPid[k] = pid;
        releasedCount = k + 1;
        if (releasedCount >= ReleasedMax)
            FlushReleased();
    }

    /// <summary>One shootdown for every released stack waiting, then their
    /// frames (a full list, a slot mapped again, a free-memory query).</summary>
    public static void FlushReleased()
    {
        if (releasedCount == 0)
            return;
        TLBShootdown.Space(0);
        int n = releasedCount * StackPages;
        int i = 0;
        while (i < n)
        {
            if (releasedFrames[i] != 0)
                Memory.ReleaseFrame(releasedFrames[i]);
            releasedFrames[i] = 0;
            i = i + 1;
        }
        releasedCount = 0;
    }

    // the waiting entry of pid's slot, -1 none
    private static int ReleasedIndex(int pid)
    {
        int k = 0;
        while (k < releasedCount)
        {
            if (releasedPid[k] == pid)
                return k;
            k = k + 1;
        }
        return -1;
    }

    // entry k taken back (its frames all mapped again): the last moves in
    private static void DropReleased(int k)
    {
        int last = releasedCount - 1;
        if (k != last)
        {
            releasedPid[k] = releasedPid[last];
            int i = 0;
            while (i < StackPages)
            {
                releasedFrames[k * StackPages + i] = releasedFrames[last * StackPages + i];
                i = i + 1;
            }
        }
        int j = 0;
        while (j < StackPages)
        {
            releasedFrames[last * StackPages + j] = 0;
            j = j + 1;
        }
        releasedCount = last;
    }

    private static int IsMapped(int pid)
    {
        long pte = Memory.ReadU64(PteAddr(Bottom(pid)));
        if ((pte & Paging.Present) != 0)
            return 1;
        return 0;
    }

    /// <summary>Bytes of pid's stack ever used: from the top down to the
    /// lowest word that no longer holds the fill pattern.</summary>
    public static int Used(int pid)
    {
        if (IsMapped(pid) == 0)
            return 0;
        long a = Bottom(pid) + 8;                 // above the canary
        long top = Top(pid);
        while (a < top && Memory.ReadU32(a) == FillWord)
            a = a + 4;
        return (int)(top - a);
    }

    private static void NoteHighWater(int pid)
    {
        int u = Used(pid);
        if (u > maxUsed)
            maxUsed = u;
    }

    /// <summary>Deepest kernel stack use seen so far, bytes (live stacks
    /// are measured now, released ones when they were released).</summary>
    public static int HighWater()
    {
        int p = 0;
        while (p < Process.SlotCap)
        {
            if (p != deferredPid)
                NoteHighWater(p);
            p = p + 1;
        }
        return maxUsed;
    }

    /// <summary>Debug: every live stack's canary must be intact; returns the
    /// number of smashed ones (each printed once).</summary>
    public static int CheckCanaries()
    {
        int bad = 0;
        int p = 0;
        while (p < Process.SlotCap)
        {
            if (p != deferredPid && IsMapped(p) != 0 && Memory.ReadU64(Bottom(p)) != Canary)
            {
                bad = bad + 1;
                if (canaryReports < 8)
                {
                    canaryReports = canaryReports + 1;
                    Terminal.Write("KERNEL STACK CANARY smashed: pid ");
                    Terminal.Write(p);
                    Terminal.WriteLine(" (its kernel stack reached the guard page)");
                }
            }
            p = p + 1;
        }
        return bad;
    }

    /// <summary>OverflowSelfTest only: unbounded kernel recursion (each frame
    /// holds a few locals) - ends in the guard page by design.</summary>
    public static int Burn(int depth)
    {
        int a = depth + 1;
        int b = a * 3;
        int c = Burn(a) + b;
        return c;
    }
}
