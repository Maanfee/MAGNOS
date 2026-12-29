namespace M12.Kernel;

/// <summary>
/// Kernel-side VMA invariant checker. Runs after every operation that
/// changes a process's mmap window - mmap, munmap, mprotect, fork (parent
/// and child), exec, exit/kill (Reap: before and after teardown), and a
/// COW fault (hardware #PF resolve or kernel-mode ResolveCowRange) - plus
/// a full sweep of every process every INVARIANT_TICKS timer ticks.
///
/// Row rules (the table itself, per pid - see VMA.Normalize):
///   R1 packed:       live rows are slots [0, n), free rows after them
///   R2 well-formed:  start &lt; end, both page-aligned
///   R3 in window:    [start, end) inside [MmapBase, MmapWindowEnd)
///   R3b signal:      only the signal row ([SignalTrampolineBase,
///                    SignalWindowEnd) exactly) may cover the signal window
///   R4 sorted:       start[i] &lt; start[i+1]
///   R5 non-overlap:  end[i] &lt;= start[i+1]
///   R6 W^X:          no row is PROT_WRITE|PROT_EXEC
///   R7 empty:        an EMPTY pid (never used, or reaped) has no rows
/// Page rules (the page tables must agree with the rows, pid's own CR3):
///   P1 every page of a row is Present+User; no page outside every row is
///      Present (nothing in the mmap window is mapped behind VMA's back);
///      no 2MB huge mapping in the window
///   P2 PROT_WRITE row: page is Writable or Cow; otherwise never Writable
///   P3 Writable and Cow never both set; the shared zero frame is never
///      Writable (a write there would leak into every other mapping)
///   P4 NX set exactly when the row has no PROT_EXEC
///   P5 a Shared (MAP_SHARED) page only in a shared row; a shared file row
///      may lack the pages past the end of its file, and a device row the
///      pages of an MSI-X table, which are the kernel alone's (P1 exceptions)
/// (P2/P4 skip the signal row: one row, two pages - an R-X trampoline and
/// an RW- NX stack - see VMA.ReserveSignalPages.)
///
/// A violation is printed ("VMA INVARIANT pid N after op: ..."), counted,
/// never acted on. SYS_VMA_INFO (87) exposes the counters and runs the
/// checker on demand (test vma).
/// </summary>
public static partial class VMA
{
    public const int OP_QUERY = M12.Abi.SyscallABI.VMA_OP_QUERY;       // SYS_VMA_INFO on demand
    public const int OP_MMAP = M12.Abi.SyscallABI.VMA_OP_MMAP;
    public const int OP_MUNMAP = M12.Abi.SyscallABI.VMA_OP_MUNMAP;
    public const int OP_MPROTECT = M12.Abi.SyscallABI.VMA_OP_MPROTECT;
    public const int OP_FORK = M12.Abi.SyscallABI.VMA_OP_FORK;
    public const int OP_EXEC = M12.Abi.SyscallABI.VMA_OP_EXEC;
    public const int OP_EXIT = M12.Abi.SyscallABI.VMA_OP_EXIT;
    public const int OP_COWFAULT = M12.Abi.SyscallABI.VMA_OP_COWFAULT;
    public const int OP_TICK = M12.Abi.SyscallABI.VMA_OP_TICK;
    public const int OP_COUNT = M12.Abi.SyscallABI.VMA_OP_COUNT;

    private static int[] checkCount;     // checks run, per OP_*
    private static long[] stS;           // SelfTest scratch table (allocated once)
    private static long[] stE;
    private static int[] stP;
    private static int violationTotal;
    private static int reports;
    private const int MaxReports = 16;

    private static void InitVerify()
    {
        checkCount = new int[OP_COUNT];
        stS = new long[RowsPerProc];
        stE = new long[RowsPerProc];
        stP = new int[RowsPerProc];
        if (checkCount == null || stS == null || stE == null || stP == null)
            PanicScreen.Stop("FATAL: VMA: no memory for the invariant checker's tables");
        violationTotal = 0;
        reports = 0;
    }

    /// <summary>Check one pid after `op`; returns its violations.</summary>
    public static int Check(int pid, int op)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        if (op < 0 || op >= OP_COUNT)
            op = OP_QUERY;
        checkCount[op] = checkCount[op] + 1;
        int bad = CheckRows(VmaStart, VmaEnd, VmaProt, VmaSlotIndex(pid, 0), pid, op, 1);
        if (Process.GetState(pid) == Process.STATE_EMPTY)
        {
            if (VmaStart[VmaSlotIndex(pid, 0)] >= 0)
            {
                bad = bad + 1;
                Report(pid, op, "EMPTY process still owns VMA rows", VmaStart[VmaSlotIndex(pid, 0)], 0);
            }
        }
        else if (bad == 0 && Process.MemOf(pid) == pid)
        {
            // (a thread or a vfork child runs in another pid's address
            // space - checked as that pid's, against that pid's rows)
            long cr3 = Process.GetCr3(pid);
            if (cr3 != 0)
                bad = bad + CheckPages(pid, cr3, op);
        }
        violationTotal = violationTotal + bad;
        return bad;
    }

    // COW faults checked since boot (CheckCowFault)
    private static int cowFaultChecks;

    /// <summary>A COW fault at page of pid's space: the faulting page against
    /// its row - the one PTE the fault changed - and every 64th fault the
    /// whole space, as Check. The whole check walked every page of the mmap
    /// window on every fault: most of a page fault's 41 us under the big
    /// kernel lock (`test bkltop`); the tick's VerifyAll still covers every
    /// space.</summary>
    public static int CheckCowFault(int pid, long page)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        cowFaultChecks = cowFaultChecks + 1;
        if ((cowFaultChecks & 63) == 0 || Process.MemOf(pid) != pid)
            return Check(pid, OP_COWFAULT);
        checkCount[OP_COWFAULT] = checkCount[OP_COWFAULT] + 1;
        long cr3 = Process.GetCr3(pid);
        if (cr3 == 0 || VMA.InMapWindow(page, page + 1) == 0)
            return 0;                           // (the full check looks at the mmap windows only, too)
        if (InHeapReserve(page, page + 1) != 0)
            return 0;                           // a sbrk heap page: no row's (CheckPages)
        int bad = CheckPagesIn(pid, cr3, OP_COWFAULT, page & -Memory.FrameSize, (page & -Memory.FrameSize) + Memory.FrameSize);
        violationTotal = violationTotal + bad;
        return bad;
    }

    // mmap / munmap / mprotect checks since boot (CheckRange)
    private static int rangeChecks;

    /// <summary>After an mmap, munmap or mprotect of [from, to): the rows, and
    /// the pages of just that range - every 64th call the whole space, as
    /// Check (as CheckCowFault). The whole check walked every page of the
    /// mmap window after each call: most of an mprotect's 10 ms longest
    /// hold of the big kernel lock (`test bkltop`).</summary>
    public static int CheckRange(int pid, int op, long from, long to)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        if (op < 0 || op >= OP_COUNT)
            op = OP_QUERY;
        rangeChecks = rangeChecks + 1;
        if ((rangeChecks & 63) == 0 || Process.MemOf(pid) != pid || Process.GetState(pid) == Process.STATE_EMPTY)
            return Check(pid, op);
        checkCount[op] = checkCount[op] + 1;
        int bad = CheckRows(VmaStart, VmaEnd, VmaProt, VmaSlotIndex(pid, 0), pid, op, 1);
        long cr3 = Process.GetCr3(pid);
        long wLo = AddressSpace.MmapBase;
        long wHi = AddressSpace.MmapWindowEnd;
        if (from >= AddressSpace.HighBase)
        {
            wLo = AddressSpace.HighBase;       // a range in the high window (step 4.3)
            wHi = AddressSpace.HighEnd;
        }
        if (from < wLo)
            from = wLo;
        if (to > wHi)
            to = wHi;
        // never the sbrk heap's range (its pages are no row's: CheckPages) -
        // the parts of [from, to) on either side of it
        long hLo = to < HeapReserveStart ? to : HeapReserveStart;
        long hHi = from > HeapReserveEnd ? from : HeapReserveEnd;
        if (bad == 0 && cr3 != 0 && from < hLo)
            bad = bad + CheckPagesIn(pid, cr3, op, from & -Memory.FrameSize, hLo);
        if (bad == 0 && cr3 != 0 && hHi < to)
            bad = bad + CheckPagesIn(pid, cr3, op, hHi & -Memory.FrameSize, to);
        violationTotal = violationTotal + bad;
        return bad;
    }

    /// <summary>Exit: after Reap's teardown the pid must own no rows.</summary>
    public static int CheckReleased(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        checkCount[OP_EXIT] = checkCount[OP_EXIT] + 1;
        int bad = 0;
        int i = 0;
        while (i < RowsPerProc)
        {
            if (VmaStart[VmaSlotIndex(pid, i)] >= 0)
            {
                bad = bad + 1;
                Report(pid, OP_EXIT, "row left after teardown", VmaStart[VmaSlotIndex(pid, i)], VmaEnd[VmaSlotIndex(pid, i)]);
            }
            i = i + 1;
        }
        violationTotal = violationTotal + bad;
        return bad;
    }

    /// <summary>The periodic sweep (Scheduler.GlobalTick), one pid a call,
    /// round-robin: every pid at once (VerifyAll) held the big kernel lock
    /// up to 26 ms in a tick (each pid's pages walked, CheckPages).</summary>
    public static void VerifyNext(int op)
    {
        if (sweepNext >= Process.SlotCap)
            sweepNext = 0;
        Check(sweepNext, op);
        sweepNext = sweepNext + 1;
    }

    private static int sweepNext;

    /// <summary>Every pid (periodic sweep, or on demand).</summary>
    public static int VerifyAll(int op)
    {
        int bad = 0;
        int p = 0;
        while (p < Process.SlotCap)
        {
            bad = bad + Check(p, op);
            p = p + 1;
        }
        return bad;
    }

    public static int ViolationTotal() { 
        return violationTotal; }

    public static int CheckCount(int op)
    {
        if (op < 0 || op >= OP_COUNT)
            return -1;
        return checkCount[op];
    }

    /// <summary>Live rows of pid (R1 makes them slots [0, n)).</summary>
    public static int RowCount(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return -1;
        int n = 0;
        while (n < RowsPerProc && VmaStart[VmaSlotIndex(pid, n)] >= 0)
            n = n + 1;
        return n;
    }

    /// <summary>Row i of pid: which 0 = start, 1 = end, 2 = prot; -1 if
    /// out of range or free.</summary>
    public static long RowField(int pid, int i, int which)
    {
        if (pid < 0 || pid >= Process.SlotCap || i < 0 || i >= RowsPerProc)
            return -1;
        int idx = VmaSlotIndex(pid, i);
        if (VmaStart[idx] < 0)
            return -1;
        if (which == 0)
            return VmaStart[idx];
        if (which == 1)
            return VmaEnd[idx];
        return VmaProt[idx];
    }

    private static int IsSignalRow(long start, long end)
    {
        if (start == SignalTrampolineBase && end == SignalWindowEnd)
            return 1;
        return 0;
    }

    /// <summary>Rules R1-R6 over one pid's RowsPerProc rows starting
    /// at `b`. Takes the arrays as parameters so SelfTest can feed it
    /// deliberately broken tables. report=0: count only, print nothing.</summary>
    private static int CheckRows(long[] st, long[] en, int[] pr, int b, int pid, int op, int report)
    {
        int bad = 0;
        int seenFree = 0;
        long prevStart = -1;
        long prevEnd = -1;
        int i = 0;
        while (i < RowsPerProc)
        {
            long s = st[b + i];
            long e = en[b + i];
            if (s < 0)
            {
                seenFree = 1;
                i = i + 1;
                continue;
            }
            if (seenFree != 0)
            {
                bad = bad + 1;                                     // R1
                if (report != 0) Report(pid, op, "live row after a free slot (not packed)", s, i);
            }
            if (s >= e || (s & (Memory.FrameSize - 1)) != 0 || (e & (Memory.FrameSize - 1)) != 0)
            {
                bad = bad + 1;                                     // R2
                if (report != 0) Report(pid, op, "malformed row", s, e);
            }
            if (VMA.InMapWindow(s, e) == 0)
            {
                bad = bad + 1;                                     // R3
                if (report != 0) Report(pid, op, "row outside the mmap windows", s, e);
            }
            // R3b: the signal window is reserved - only the signal row itself,
            // exactly [SignalTrampolineBase, SignalWindowEnd), may cover it.
            if (s < VMA.SignalWindowEnd && e > VMA.SignalTrampolineBase
                && (s != VMA.SignalTrampolineBase || e != VMA.SignalWindowEnd))
            {
                bad = bad + 1;                                     // R3b
                if (report != 0) Report(pid, op, "row in the reserved signal window", s, e);
            }
            if (prevStart >= 0)
            {
                if (s <= prevStart)
                {
                    bad = bad + 1;                                 // R4
                    if (report != 0) Report(pid, op, "rows not sorted", prevStart, s);
                }
                if (s < prevEnd)
                {
                    bad = bad + 1;                                 // R5
                    if (report != 0) Report(pid, op, "rows overlap", prevEnd, s);
                }
            }
            int p = pr[b + i];
            if ((p & Process.PROT_WRITE) != 0 && (p & Process.PROT_EXEC) != 0)
            {
                bad = bad + 1;                                     // R6
                if (report != 0) Report(pid, op, "row is W+X", s, p);
            }
            if (InHeapReserve(s, e) != 0)
            {
                bad = bad + 1;                                     // R7
                if (report != 0) Report(pid, op, "row in the sbrk heap's range", s, e);
            }
            prevStart = s;
            prevEnd = e;
            i = i + 1;
        }
        return bad;
    }

    /// <summary>P1-P4: walk every page of the mmap window in pid's own page
    /// tables (read through the identity map - no CR3 switch). Only called
    /// once the rows passed R1-R6, so they are packed and sorted.</summary>
    private static int CheckPages(int pid, long cr3, int op)
    {
        // the high window but the sbrk heap's range: its
        // pages are Process.Sbrk's, no VMA row's (no row may be there:
        // InHeapReserve) - each one was "page mapped outside every VMA"
        return CheckPagesIn(pid, cr3, op, AddressSpace.MmapBase, AddressSpace.MmapWindowEnd)
            + CheckPagesIn(pid, cr3, op, AddressSpace.HighBase, HeapReserveStart)
            + CheckPagesIn(pid, cr3, op, HeapReserveEnd, AddressSpace.HighEnd);
    }

    // the page rules over [from, to) of the mmap window
    private static int CheckPagesIn(int pid, long cr3, int op, long from, long to)
    {
        int bad = 0;
        int b = VmaSlotIndex(pid, 0);
        long n = RowCount(pid);
        int r = 0;
        long lastChunk = -1;
        long pt = 0;
        long page = from;
        while (page < to)
        {
            long chunk = page >> 21;
            if (chunk != lastChunk)
            {
                lastChunk = chunk;
                pt = 0;
                int noPd = 1;
                long pml4e = Memory.ReadU64(cr3);
                if ((pml4e & Paging.Present) != 0)
                {
                    long pdpte = Memory.ReadU64((pml4e & Paging.PhysMask) + ((page >> 30) & 511) * 8);
                    if ((pdpte & Paging.Present) != 0)
                    {
                        noPd = 0;
                        long pde = Memory.ReadU64((pdpte & Paging.PhysMask) + ((page >> 21) & 511) * 8);
                        if ((pde & Paging.Present) != 0)
                        {
                            if ((pde & Paging.Huge) != 0)
                            {
                                bad = bad + 1;
                                Report(pid, op, "2MB huge mapping in the mmap window", page, 0);
                            }
                            else
                                pt = pde & Paging.PhysMask;
                        }
                    }
                }
                // no page table and no row in this 2MB: nothing to check
                // there (the window is ~256MB - most of it is empty)
                long chunkEnd = (chunk + 1) << 21;
                while (r < n && page >= VmaEnd[b + r])
                    r = r + 1;
                // no PD for this GB and no row in it: the whole GB (the high
                // window is 64 GB - step 4.3)
                long gbEnd = ((page >> 30) + 1) << 30;
                if (noPd != 0 && (r >= n || VmaStart[b + r] >= gbEnd))
                {
                    page = gbEnd;
                    continue;
                }
                if (pt == 0 && (r >= n || VmaStart[b + r] >= chunkEnd))
                {
                    page = chunkEnd;
                    continue;
                }
            }
            long pte = 0;
            if (pt != 0)
            {
                pte = Memory.ReadU64(pt + ((page >> 12) & 511) * 8);
                if ((pte & Paging.Present) == 0)
                    pte = 0;
            }

            while (r < n && page >= VmaEnd[b + r])
                r = r + 1;
            int inRow = 0;
            if (r < n && page >= VmaStart[b + r])
                inRow = 1;

            if (inRow == 0)
            {
                if (pte != 0)
                {
                    bad = bad + 1;                                          // P1
                    Report(pid, op, "page mapped outside every VMA", page, 0);
                }
            }
            else if (pte == 0)
            {
                // a MAP_SHARED file row has no page past the end of the file;
                // the BAR of a device has none over its MSI-X table (PCI.MapBar)
                if ((VmaProt[b + r] & (VMA_SHARED_K | PROT_DEVICE)) == 0)
                {
                    bad = bad + 1;                                          // P1
                    Report(pid, op, "VMA page not present", page, VmaStart[b + r]);
                }
            }
            else if ((pte & Paging.Shared) != 0 && (VmaProt[b + r] & VMA_SHARED_K) == 0)
            {
                bad = bad + 1;                                              // P5
                Report(pid, op, "Shared page in a private row", page, VmaStart[b + r]);
            }
            else if ((VmaProt[b + r] & PROT_NONE_K) != 0)
            {
                // no access (LAL PROT_NONE): present, never User/Writable/Cow
                if ((pte & (Paging.User | Paging.Writable | Paging.Cow)) != 0)
                {
                    bad = bad + 1;                                          // P1
                    Report(pid, op, "PROT_NONE page still accessible", page, VmaStart[b + r]);
                }
            }
            else if ((pte & Paging.User) == 0)
            {
                bad = bad + 1;                                              // P1
                Report(pid, op, "VMA page not user", page, VmaStart[b + r]);
            }
            else
            {
                if ((pte & Paging.Writable) != 0 && (pte & Paging.Cow) != 0)
                {
                    bad = bad + 1;                                          // P3
                    Report(pid, op, "page both Writable and Cow", page, 0);
                }
                if ((pte & Paging.Writable) != 0 && (pte & Paging.PhysMask) == ZeroFramePhys)
                {
                    bad = bad + 1;                                          // P3
                    Report(pid, op, "shared zero frame mapped Writable", page, 0);
                }
                if (IsSignalRow(VmaStart[b + r], VmaEnd[b + r]) == 0)
                {
                    int prot = VmaProt[b + r];
                    if ((prot & Process.PROT_WRITE) != 0)
                    {
                        if ((pte & (Paging.Writable | Paging.Cow)) == 0)
                        {
                            bad = bad + 1;                                  // P2
                            Report(pid, op, "PROT_WRITE page neither Writable nor Cow", page, prot);
                        }
                    }
                    else if ((pte & Paging.Writable) != 0)
                    {
                        bad = bad + 1;                                      // P2
                        Report(pid, op, "read-only VMA page is Writable", page, prot);
                    }
                    int nx = 0;
                    if ((pte & Paging.NxBit) != 0)
                        nx = 1;
                    int wantNx = 1;
                    if ((prot & Process.PROT_EXEC) != 0)
                        wantNx = 0;
                    if (nx != wantNx)
                    {
                        bad = bad + 1;                                      // P4
                        Report(pid, op, "NX does not match PROT_EXEC", page, prot);
                    }
                }
            }
            page = page + Memory.FrameSize;
        }
        return bad;
    }

    /// <summary>
    /// Proves the checker is not vacuous: feeds CheckRows one good table
    /// and one table per broken rule, expects 0 for the good one and &gt;0
    /// for each bad one. Returns the number of wrong verdicts (0 = ok).
    /// </summary>
    public static int SelfTest()
    {
        long[] s = stS;
        long[] e = stE;
        int[] p = stP;
        int wrong = 0;
        int c = 0;
        while (c < 9)
        {
            int i = 0;
            while (i < RowsPerProc)
            {
                s[i] = -1;
                e[i] = 0;
                p[i] = 0;
                i = i + 1;
            }
            int m = AddressSpace.MmapBase;
            int f = Memory.FrameSize;
            // good baseline: three sorted, disjoint rows (+ a touching pair)
            s[0] = m; e[0] = m + 2 * f; p[0] = Process.PROT_READ | Process.PROT_EXEC;
            s[1] = m + 2 * f; e[1] = m + 4 * f; p[1] = Process.PROT_READ | Process.PROT_WRITE;
            s[2] = m + 8 * f; e[2] = m + 9 * f; p[2] = Process.PROT_READ;
            if (c == 1) { s[1] = m + 10 * f; e[1] = m + 11 * f; }          // R4 unsorted
            if (c == 2) { e[1] = m + 9 * f; }                              // R5 overlap
            if (c == 3) { s[3] = m + 12 * f; e[3] = m + 13 * f; s[2] = -1; } // R1 hole
            if (c == 4) { s[2] = m + 8 * f + 16; }                         // R2 misaligned
            if (c == 5) { e[2] = s[2]; }                                   // R2 empty row
            if (c == 6) { s[2] = AddressSpace.MmapWindowEnd - f; e[2] = AddressSpace.MmapWindowEnd + f; } // R3
            if (c == 7) { p[1] = Process.PROT_WRITE | Process.PROT_EXEC; } // R6 W+X
            if (c == 8) { s[0] = m + f; e[0] = m + 2 * f; }                // R3b: a row inside the signal window
            int v = CheckRows(s, e, p, 0, -1, OP_QUERY, 0);
            if (c == 0 && v != 0)
                wrong = wrong + 1;
            if (c != 0 && v == 0)
                wrong = wrong + 1;
            c = c + 1;
        }
        return wrong;
    }

    private static void Report(int pid, int op, string what, long a, long b)
    {
        if (reports >= MaxReports)
            return;
        reports = reports + 1;
        Terminal.Write("VMA INVARIANT pid ");
        Terminal.Write(pid);
        Terminal.Write(" after ");
        Terminal.Write(OpName(op));
        Terminal.Write(": ");
        Terminal.Write(what);
        Terminal.Write(" (0x");
        Terminal.WriteHex(a, 8);
        Terminal.Write(", 0x");
        Terminal.WriteHex(b, 8);
        Terminal.WriteLine(")");
    }

    private static string OpName(int op)
    {
        if (op == OP_MMAP) return "mmap";
        if (op == OP_MUNMAP) return "munmap";
        if (op == OP_MPROTECT) return "mprotect";
        if (op == OP_FORK) return "fork";
        if (op == OP_EXEC) return "exec";
        if (op == OP_EXIT) return "exit";
        if (op == OP_COWFAULT) return "COW fault";
        if (op == OP_TICK) return "periodic check";
        return "query";
    }
}
