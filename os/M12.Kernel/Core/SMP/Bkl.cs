using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The big kernel lock (docs/EN/SmpPlan.md stage 6). User code runs on every
/// CPU at once; the kernel itself on one CPU at a time - the code written
/// for one CPU (interrupts off as its "lock": Memory, Paging, the
/// scheduler, Process, IPC, VMA, PageCache, the C# heap and GC) stays
/// correct unchanged.
///
///   - every kernel entry takes it (the stubs: syscalls, exceptions, device
///     IRQs, the timer - Enter / Exit), with a depth on this CPU: a fault
///     inside the kernel (a user-memory access) re-enters without waiting;
///   - leaving the kernel releases it: the iretq of a stub (Exit), the
///     switch into a process (ProcessIretq - Leave) and the idle loop
///     before hlt (Leave; AcquireIdle after);
///   - the IPIs that other CPUs wait for while they hold it never take it:
///     the TLB shootdown, a reschedule IPI that finds the CPU idle, posted
///     work; a CPU waiting for it services TLB requests aimed at it, runs
///     posted work and (idle) lets interrupts in between tries.
///
/// A CPU waiting for it whose process another CPU (the holder) is killing
/// parks (StopRemote's request): onto the kernel's address space, off the
/// process's kernel stack (its own idle stack), never back to the process -
/// so the holder can free the process's memory, stack and slot.
///
/// The word: 0 free, else the holder's CPU index + 1 (compare-exchange; not
/// a ticket lock: an idle CPU must be able to give up a try).
/// </summary>
public static class Bkl
{
    private static int word;
    private static int ready;
    private static int waits;           // acquisitions that found it held

    // Anti-starvation: a waiter past StarveMs claims the next release - while
    // the claim is another CPU's, nobody else even tries (TryTake), so the
    // release goes to it; it clears the claim once it has the lock. One
    // claimer at a time; the claimer itself may still take the lock in a
    // nested interrupt (its own claim). Not a ticket lock: an idle CPU and a
    // CPU that parks must be able to give up a try. Measured (`test timer`
    // E2, six 1 ms holders): the idle loop, which polls more slowly than an
    // entry spins, waited up to 12 ms where entries waited 5 to 7.
    private static int claim;           // the claimer's CPU index + 1, 0 = none
    private const int StarveMs = 1;
    private static int claims;          // claims made (diagnostic)

    // the lock, if it is free and no other CPU has claimed the next release
    private static int TryTake(int me1)
    {
        int s = Atomic.Load(claim);
        if (s != 0 && s != me1)
            return 0;
        if (Atomic.CompareExchange(word, me1, 0) != 0)
            return 0;
        if (s == me1)
            Atomic.Store(claim, 0);
        return 1;
    }

    // waiting since w0 (TSC): past StarveMs, this CPU claims the next release
    private static void MaybeClaim(int me1, long w0)
    {
        if (Atomic.Load(claim) != 0)
            return;
        long per = Clock.TscPerMs() * StarveMs;
        if (per > 0 && M12.Arch.Common.X64.ReadTsc() - w0 > per && Atomic.CompareExchange(claim, me1, 0) == 0)
            claims = claims + 1;
    }

    // this CPU stops waiting for good (Park): its claim goes
    private static void DropClaim(int me1)
    {
        if (Atomic.Load(claim) == me1)
            Atomic.CompareExchange(claim, 0, me1);
    }

    /// <summary>This CPU stops for good (SMP.Stop's park, before its INIT):
    /// its claim on the next release goes - a claim left by a CPU that is
    /// reset would keep every other CPU from the lock until it is back.</summary>
    public static void DropClaimHere()
    {
        if (ready != 0)
            DropClaim(M12.Arch.Common.X64.GsRead32(M12.Abi.PerCpu.PCPU_INDEX) + 1);
    }

    public static int Claims()
    {
        return claims;
    }

    // Measures (PI_SMP 56..60, read and reset by Measure): TSC counts
    private static long holdStart;      // written by the holder only
    private static long maxHold, maxEnterWait, maxIdleWait;
    private static int maxHoldCpu, maxHoldPid, maxIdleWaitCpu;

    // the holder, releasing: how long it held the lock
    private static void NoteHold()
    {
        long h = M12.Arch.Common.X64.ReadTsc() - holdStart;
        if (h > maxHold)
        {
            maxHold = h;
            maxHoldCpu = M12.Arch.Common.X64.GsRead32(M12.Abi.PerCpu.PCPU_INDEX);
            maxHoldPid = M12.Arch.Common.X64.GsRead32(M12.Abi.PerCpu.PCPU_CURRENT);
        }
        if (holdSum != null && holdKind >= 0 && holdKind < HoldKinds)
        {
            holdSum[holdKind] = holdSum[holdKind] + h;
            holdRuns[holdKind] = holdRuns[holdKind] + 1;
            if (h > holdMax[holdKind])
                holdMax[holdKind] = h;
            holdTotal = holdTotal + h;
        }
    }

    // Hold time by cause (`test bkltop`, PI_SMP 131..137): the holder names
    // what it holds the lock for (HoldFor) - 0 another entry, 1 the idle
    // loop, 2 a timer tick, 3 a page fault, 4 another exception, 5 a device
    // interrupt, 6 a kick (HoldForEntry), 10 + nr a native syscall, 300 + nr
    // a LAL one. Off until the first reset (131 makes the tables).
    public const int HoldKinds = 900;
    private static int holdKind;        // written by the holder only
    private static long[] holdSum;
    private static long[] holdMax;
    private static int[] holdRuns;
    private static long holdTotal, holdSince;
    // Waiting for it since the reset (PI_SMP 149..152): a kernel entry that
    // found it held (Enter: a CPU stalled with work to do) and the idle loop
    // (AcquireIdle: work found, the lock not yet) - total us and how many
    private static long enterWaitSum, idleWaitSum;
    private static int enterWaitRuns, idleWaitRuns;

    /// <summary>The holder: what it holds the lock for from here (a syscall's
    /// dispatch, the tick).</summary>
    public static void HoldFor(int kind)
    {
        holdKind = kind;
    }

    /// <summary>A kernel entry that took the lock itself (depth 1): what it
    /// holds it for - a fault inside a syscall (depth 2) leaves the
    /// syscall's cause as it is. 3 a page fault, 4 another exception, 5 a
    /// device interrupt, 6 a reschedule IPI (a kick).</summary>
    public static void HoldForEntry(int kind)
    {
        if (M12.Arch.Common.X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH) == 1)
            holdKind = kind;
    }

    /// <summary>PI_SMP 131 reset (and start); of the causes by total hold,
    /// the rank-th (0 = the largest): 132 its kind (-1 none), 133 its total
    /// (us), 134 its holds, 135 its longest (us); 136 the total held (us)
    /// and 137 the time (us) since the reset.</summary>
    public static int HoldInfo(int what, int rank)
    {
        long perUs = Clock.TscPerMs() / 1000;
        if (perUs <= 0)
            perUs = 1;
        if (what == 131)
        {
            if (holdSum == null)
            {
                holdSum = new long[HoldKinds];
                holdMax = new long[HoldKinds];
                holdRuns = new int[HoldKinds];
            }
            int k = 0;
            while (k < HoldKinds)
            {
                holdSum[k] = 0;
                holdMax[k] = 0;
                holdRuns[k] = 0;
                k = k + 1;
            }
            holdTotal = 0;
            enterWaitSum = 0;
            enterWaitRuns = 0;
            idleWaitSum = 0;
            idleWaitRuns = 0;
            holdSince = M12.Arch.Common.X64.ReadTsc();
            return 0;
        }
        if (holdSum == null)
            return -1;
        if (what == 149)
            return (int)(enterWaitSum / perUs);
        if (what == 150)
            return enterWaitRuns;
        if (what == 151)
            return (int)(idleWaitSum / perUs);
        if (what == 152)
            return idleWaitRuns;
        if (what == 136)
            return (int)(holdTotal / perUs);
        if (what == 137)
            return (int)((M12.Arch.Common.X64.ReadTsc() - holdSince) / perUs);
        int kind = RankedKind(rank);
        if (what == 132 || kind < 0)
            return kind;
        if (what == 133)
            return (int)(holdSum[kind] / perUs);
        if (what == 134)
            return holdRuns[kind];
        if (what == 135)
            return (int)(holdMax[kind] / perUs);
        return -1;
    }

    // the kind with the rank-th largest total hold, -1 none
    private static int RankedKind(int rank)
    {
        long above = long.MaxValue;
        int aboveKind = -1;
        int r = 0;
        while (r <= rank)
        {
            int best = -1;
            int k = 0;
            while (k < HoldKinds)
            {
                long s = holdSum[k];
                if (s > 0 && (s < above || (s == above && k > aboveKind)) && (best < 0 || s > holdSum[best]))
                    best = k;
                k = k + 1;
            }
            if (best < 0)
                return -1;
            above = holdSum[best];
            aboveKind = best;
            r = r + 1;
        }
        return aboveKind;
    }

    /// <summary>PI_SMP 56 the longest hold (us), 57 its CPU, 58 the process
    /// it ran (-1 idle), 59 the longest wait in Enter (us), 60 the longest
    /// in AcquireIdle (us); 61 its CPU; 62 reset.</summary>
    public static int Measure(int what)
    {
        long perUs = Clock.TscPerMs() / 1000;
        if (perUs <= 0)
            perUs = 1;
        if (what == 56) return (int)(maxHold / perUs);
        if (what == 57) return maxHoldCpu;
        if (what == 58) return maxHoldPid;
        if (what == 59) return (int)(maxEnterWait / perUs);
        if (what == 60) return (int)(maxIdleWait / perUs);
        if (what == 61) return maxIdleWaitCpu;
        maxHold = 0;
        maxEnterWait = 0;
        maxIdleWait = 0;
        return 0;
    }

    /// <summary>Boot, after SMP.Discover (GS) and Atomic: the BSP holds it
    /// from here through boot; its first switch into a process releases it.</summary>
    public static void Initialize()
    {
        word = Atomic.Words(8);
        claim = Atomic.Words(8);
        if (word == 0 || claim == 0)
            return;
        Atomic.Store(word, 1);
        X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, 1);
        ready = 1;
    }

    /// <summary>A kernel entry (the stubs, interrupts off).</summary>
    public static void Enter()
    {
        if (ready == 0)
            return;
        int d = X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH);
        if (d > 0)
        {
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, d + 1);     // held here: a fault inside the kernel
            return;
        }
        int me1 = X64.GsRead32(M12.Abi.PerCpu.PCPU_INDEX) + 1;
        if (TryTake(me1) == 0)
        {
            waits = waits + 1;
            long w0 = X64.ReadTsc();
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_WAIT, 1);
            while (TryTake(me1) == 0)
            {
                TLBShootdown.ServicePending(me1 - 1);
                int sr = X64.GsRead32(M12.Abi.PerCpu.PCPU_STOP_REQ);
                if (sr != 0)
                {
                    X64.GsWrite32(M12.Abi.PerCpu.PCPU_STOP_REQ, 0);
                    if (sr - 1 == X64.GsRead32(M12.Abi.PerCpu.PCPU_CURRENT))
                    {
                        X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_WAIT, 0);   // Park does not come back
                        DropClaim(me1);
                        Park();
                    }
                }
                MaybeClaim(me1, w0);
                Lockup.Look(me1 - 1);
                X64.Pause();
            }
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_WAIT, 0);
            long ew = X64.ReadTsc() - w0;
            enterWaitSum = enterWaitSum + ew;      // (the lock is ours now: a plain add)
            enterWaitRuns = enterWaitRuns + 1;
            if (ew > maxEnterWait)
                maxEnterWait = ew;
        }
        X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, 1);
        holdStart = X64.ReadTsc();
        holdKind = 0;
        // the process this CPU entered for may have died meanwhile (killed
        // by the holder before it could park): never back into it
        int cur = X64.GsRead32(M12.Abi.PerCpu.PCPU_CURRENT);
        if (cur >= 0 && (Process.GetState(cur) == Process.STATE_DEAD || Process.GetState(cur) == Process.STATE_EMPTY))
            Abandon();
        // the CPU time the lock-free ticks counted (Timer.TickEntry) goes to
        // the process now that the tables may be touched
        int acct = X64.GsRead32(M12.Abi.PerCpu.PCPU_ACCT);
        if (acct != 0)
        {
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_ACCT, 0);
            if (cur >= 0)
                Process.AccountTicks(cur, acct);
        }
    }

    /// <summary>The lock if it is free right now (an idle BSP's tick): 1 =
    /// taken (Exit releases), 0 = held elsewhere - nothing done.</summary>
    public static int TryEnter()
    {
        if (ready == 0)
            return 1;
        if (X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH) > 0)
        {
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH) + 1);
            return 1;
        }
        int me1 = X64.GsRead32(M12.Abi.PerCpu.PCPU_INDEX) + 1;
        if (TryTake(me1) == 0)
            return 0;
        X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, 1);
        holdStart = X64.ReadTsc();
        holdKind = 2;
        return 1;
    }

    /// <summary>The matching exit of a stub that returns (its iretq).</summary>
    public static void Exit()
    {
        if (ready == 0)
            return;
        int d = X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH) - 1;
        if (d > 0)
        {
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, d);
            return;
        }
        X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, 0);
        CheckCr3();
        NoteHold();
        Atomic.Store(word, 0);
    }

    private static int cr3Wrong;        // releases with other page tables loaded than PCPU_CR3 says (PI_CHECK: must stay 0)

    public static int Cr3Wrong()
    {
        return cr3Wrong;
    }

    // What a CPU says it has loaded (PCPU_CR3) decides who gets a shootdown
    // (TLBShootdown.IsTarget) and whether page tables are freed (Process.Reap).
    // Kernel code loads another process's for a moment without saying so
    // (ProcessFs.EnterClient, ThreadUserExitAs, exec, EnterKernelTables ...) -
    // under this lock, and what is loaded is what is said again when the lock
    // goes: checked here, so no other CPU ever acts on the moment between.
    private static void CheckCr3()
    {
        if (X64.ReadCR3() != X64.GsRead64(M12.Abi.PerCpu.PCPU_CR3))
            cr3Wrong = cr3Wrong + 1;
    }

    /// <summary>Leaving the kernel for good from here (ProcessIretq, the
    /// idle loop): released whatever the depth - every frame below is
    /// abandoned.</summary>
    public static void Leave()
    {
        if (ready == 0)
            return;
        if (X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH) > 0)
        {
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, 0);
            CheckCr3();
            NoteHold();
            Atomic.Store(word, 0);
        }
    }

    /// <summary>The idle loop (interrupts off on return): taken, with
    /// interrupts let in between tries and posted work run meanwhile.</summary>
    public static void AcquireIdle()
    {
        if (ready == 0 || X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH) > 0)
            return;
        int me1 = X64.GsRead32(M12.Abi.PerCpu.PCPU_INDEX) + 1;
        long w0 = X64.ReadTsc();
        while (TryTake(me1) == 0)
        {
            TLBShootdown.ServicePending(me1 - 1);
            SMP.RunPostedWork(me1 - 1);
            MaybeClaim(me1, w0);
            X64.Sti();
            X64.Pause();
            X64.Cli();
        }
        long iw = X64.ReadTsc() - w0;
        idleWaitSum = idleWaitSum + iw;
        idleWaitRuns = idleWaitRuns + 1;
        if (iw > maxIdleWait)
        {
            maxIdleWait = iw;
            maxIdleWaitCpu = me1 - 1;
        }
        X64.GsWrite32(M12.Abi.PerCpu.PCPU_BKL_DEPTH, 1);
        holdStart = X64.ReadTsc();
        holdKind = 1;
    }

    /// <summary>1 iff this CPU holds it.</summary>
    public static int Held()
    {
        if (ready == 0)
            return 1;
        if (X64.GsRead32(M12.Abi.PerCpu.PCPU_BKL_DEPTH) > 0)
            return 1;
        return 0;
    }

    public static int Waits()
    {
        return waits;
    }

    /// <summary>The holder's CPU + 1, 0 none; since when (TSC) and what for
    /// (HoldFor) - read by a CPU that does not hold it (Lockup, PanicScreen).</summary>
    public static int Holder()
    {
        return word == 0 ? 0 : Atomic.Load(word);
    }

    public static long HoldSince()
    {
        return holdStart;
    }

    public static int HoldKind()
    {
        return holdKind;
    }

    // StopRemote's request for the process this CPU runs (it is being
    // killed): off its address space, its FPU registers and its kernel
    // stack, then idle on this CPU's own stack - StopRemote waits for
    // PCPU_CURRENT to change
    private static void Park()
    {
        Process.ParkThisCpu();
        Scheduler.IdleOnOwnStack();
    }

    // holding the lock: this CPU's process is gone - off its stack for good
    private static void Abandon()
    {
        Process.ParkThisCpu();
        Scheduler.IdleOnOwnStack();
    }
}
