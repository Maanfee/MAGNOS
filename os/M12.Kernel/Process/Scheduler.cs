using X64 = M12.Arch.Common.X64;
using M12.Compiler.Core;

namespace M12.Kernel;

/// <summary>
/// Scheduling policy. Process owns lifecycle and the PCB state machine;
/// Scheduler owns WHERE each schedulable process is. Every process is in
/// exactly one place (Where[]), and only this class moves it:
///   RUNNING  - the current process (single core: at most one)
///   READY    - in the FIFO ready queue of its priority level
///   SLEEPING - in the sleep queue, ordered by wake-up deadline
///   BLOCKED  - waiting on an object: WHICH wait list is kept by the object's
///              owner (WaitQueue), WHY in the PCB (WaitReason/WaitObject)
///   NONE     - empty slot or dead process
///
/// Priority: multilevel feedback queue with NPRIO levels (0 = highest),
/// round-robin within a level, highest non-empty level runs first.
///   - new processes (create, fork) start at level 0;
///   - using a whole timeslice drops one level (CPU-bound work sinks);
///   - blocking, sleeping or yielding keeps the level (interactive work
///     stays on top);
///   - level L gets a BASE_SLICE << L tick slice (lower = longer);
///   - a process of a higher level made ready on a CPU takes it at that CPU's
///     next tick (1 ms), not at the end of the running one's slice (up to
///     80 ms); the preempted one keeps what is left of its slice;
///   - every BOOST_TICKS every process returns to level 0 (no starvation).
///
/// When nothing is ready, IdleUntilRunnable idles with no current process
/// until an interrupt (timer: sleepers; IPC from an IRQ) makes one ready.
///
/// Formal invariants (checked; a violation is a kernel bug):
///   S1 P RUNNING  => P is in no ready queue, and is the one current
///                    process (single core)       - Verify rules 5, 9
///   S2 P READY    => P is in exactly one ready queue, the one of its level
///                                                - Verify rules 4, 6
///   S3 P SLEEPING => P is in the sleep queue exactly once (and BLOCKED in
///                    WAITREASON_SLEEP), deadlines ordered - Verify rule 8
///   S4 P BLOCKED  => exactly one wait object: one WaitQueue membership
///                    matching its WaitReason, or the sleep queue (SLEEP),
///                    or none at all (SIGSUSPEND - only a signal ends it)
///                    - Process.CheckWaitInvariants rules 4, 5, 7
///   S5 P not EMPTY => valid PCB (known state; live: address space, kernel
///                    stack, sane ranges, an existing parent; a sleep
///                    deadline only while sleeping) - Process.VerifyPcbs
///   Where[] always matches the PCB state      - Verify rule 7
/// Verify runs every (1 + slots / 32) ticks, CheckWaitInvariants every
/// INVARIANT_TICKS times that;
/// both on demand through SYS_SCHED_VERIFY / SYS_WAITQ_CHECK and
/// SYS_INVARIANTS (PI_CHECK runs both).
/// </summary>
public static class Scheduler
{
    private const int MAX = Process.SLOT_LIMIT;   // the tables: small, sized by the limit (loops run to Process.SlotCap)
    public const int NPRIO = 4;
    private const int BASE_SLICE = 10;   // ticks (1 ms each) at level 0
    private const int BOOST_TICKS = 1000;
    private const int GC_TICKS = 5000;

    public const int WHERE_NONE = 0;
    public const int WHERE_RUNNING = 1;
    public const int WHERE_READY = 2;
    public const int WHERE_SLEEPING = 3;
    public const int WHERE_BLOCKED = 4;

    private static int[]? Where;
    private static int[]? Level;

    // Ready queues, one set per CPU (stage 6): queue q's level lv is the
    // circular FIFO (q * NPRIO + lv), MAX entries each, flat in ReadyRing.
    // A process is in at most one ring (QueueOf); it goes back to the CPU it
    // last ran on unless that queue is longer than the shortest by more than
    // one (Place); a CPU takes from its own queue first, then steals from the
    // longest. The slice left is per CPU (its area's PCPU_SLICE).
    private static int NQ;                 // queues = the CPUs SMP found
    private static int[]? ReadyRing;
    private static int[]? RHead;
    private static int[]? RTail;
    private static int[]? RCount;
    private static int[]? QCount;           // [q] entries over its levels
    private static int[]? QueueOf;          // [pid] its queue while READY
    private static int[]? SliceLeft;        // [pid] ticks left of the slice a higher level cut short (0: a fresh one)
    private static int[]? LastCpu;          // [pid] where it last ran (-1 never)
    private static int[]? RunningOn;        // [pid] the CPU running it (-1 none)
    private static long[]? ReadySince;      // [pid] when it last became READY (Clock.NowUs)
    private static int ReadyTotal;
    private static int steals;
    private static int wakes;

    // Sleep queue: pids ordered by Process.GetSleepUntil, earliest first,
    // so a tick only ever looks at the head.
    private static int[] SleepOrder;
    private static int SleepCount;

    private static int BoostTicks;
    private static int GcTicks;
    private const int INVARIANT_TICKS = 250;
    private static int InvariantTicks;
    private static int vmaTicks;           // GlobalTick: VMA.VerifyNext every 8
    private static int CheckTicks;
    private static int watchTicks;       // Memory.CheckWatch every 16 ticks

    // Scheduler.Verify (see there): run on every tick - it is a few hundred
    // integer operations over fixed-size tables, cheap enough to leave on.
    private static int[] VerifyReadySeen;   // per pid: occurrences in ready rings
    private static int[] VerifyReadyLevel;  // per pid: ring level it was found in
    private static int[] VerifySleepSeen;   // per pid: occurrences in the sleep queue
    private static int VerifyRuns;
    private static int VerifyViolationsTotal;
    private static int verifyReports;

    public static void Initialize()
    {
        NQ = SMP.CpuCount();
        if (NQ < 1)
            NQ = 1;
        Where = new int[MAX];
        Level = new int[MAX];
        ReadyRing = new int[NQ * NPRIO * MAX];
        RHead = new int[NQ * NPRIO];
        RTail = new int[NQ * NPRIO];
        RCount = new int[NQ * NPRIO];
        QCount = new int[NQ];
        QueueOf = new int[MAX];
        SliceLeft = new int[MAX];
        LastCpu = new int[MAX];
        RunningOn = new int[MAX];
        ReadySince = new long[MAX];
        SleepOrder = new int[MAX];
        VerifyReadySeen = new int[MAX];
        VerifyReadyLevel = new int[MAX];
        VerifySleepSeen = new int[MAX];
        VerifyRuns = 0;
        VerifyViolationsTotal = 0;
        verifyReports = 0;
        ReadyTotal = 0;
        SleepCount = 0;
        BoostTicks = 0;
        GcTicks = 0;
        int i = 0;
        while (i < MAX)
        {
            Where[i] = WHERE_NONE;
            Level[i] = 0;
            LastCpu[i] = -1;
            RunningOn[i] = -1;
            i = i + 1;
        }
        Terminal.WriteLine("Scheduler: MLFQ ready queues per CPU + sleep queue initialized");
    }

    public static int ReadyCount() { 
        return ReadyTotal; }

    public static int SleepingCount() { 
        return SleepCount; }

    public static int WhereIs(int pid)
    {
        if (pid < 0 || pid >= MAX)
            return WHERE_NONE;
        return Where[pid];
    }

    public static int GetLevel(int pid)
    {
        if (pid < 0 || pid >= MAX) 
            return 0;
        return Level[pid];
    }

    // ---- ready queues (callers hold interrupts off; SMP: and the big kernel lock) ----

    private static void RingPush(int q, int lv, int pid)
    {
        int r = q * NPRIO + lv;
        ReadyRing[r * MAX + RTail[r]] = pid;
        RTail[r] = RTail[r] + 1;
        if (RTail[r] >= MAX) RTail[r] = 0;
        RCount[r] = RCount[r] + 1;
        QCount[q] = QCount[q] + 1;
        ReadyTotal = ReadyTotal + 1;
        QueueOf[pid] = q;
    }

    private static int RingPop(int q, int lv)
    {
        int r = q * NPRIO + lv;
        int pid = ReadyRing[r * MAX + RHead[r]];
        RHead[r] = RHead[r] + 1;
        if (RHead[r] >= MAX) RHead[r] = 0;
        RCount[r] = RCount[r] - 1;
        QCount[q] = QCount[q] - 1;
        ReadyTotal = ReadyTotal - 1;
        return pid;
    }

    // Rotate the level's queue once, dropping pid; keeps everyone else's order.
    private static void RingRemove(int q, int lv, int pid)
    {
        int n = RCount[q * NPRIO + lv];
        int i = 0;
        while (i < n)
        {
            int p = RingPop(q, lv);
            if (p != pid)
                RingPush(q, lv, p);
            i = i + 1;
        }
    }

    // the queue a ready pid goes to: the CPU it last ran on (its caches)
    // unless that one is Online no more or longer than the shortest by more
    // than one; else the shortest Online one (an idle CPU first)
    private static int Place(int pid)
    {
        int best = -1;
        int bestLen = 0;
        int q = 0;
        while (q < NQ)
        {
            if (q == 0 || CpuArea.State(q) == M12.Abi.PerCpu.CPU_ONLINE)
            {
                int len = QCount[q];
                if (CpuArea.Get(q, M12.Abi.PerCpu.PCPU_CURRENT) >= 0)
                    len = len + 1;                       // busy: counts as one more
                if (best < 0 || len < bestLen)
                {
                    best = q;
                    bestLen = len;
                }
            }
            q = q + 1;
        }
        int last = LastCpu[pid];
        if (last >= 0 && last < NQ && (last == 0 || CpuArea.State(last) == M12.Abi.PerCpu.CPU_ONLINE))
        {
            int l = QCount[last];
            if (CpuArea.Get(last, M12.Abi.PerCpu.PCPU_CURRENT) >= 0 && CpuArea.Get(last, M12.Abi.PerCpu.PCPU_CURRENT) != pid)
                l = l + 1;
            if (l <= bestLen + 1)
                return last;
        }
        if (best < 0)
            best = 0;
        return best;
    }

    public static void Enqueue(int pid)
    {
        if (pid < 0 || pid >= MAX)
            return;
        int flags = KLock.Acquire(KLock.Sched);
        int w = Where[pid];
        if (w != WHERE_READY)
        {
            if (w == WHERE_SLEEPING)
                SleepRemove(pid);
            if (w == WHERE_NONE)
            {
                Level[pid] = 0; // a new process starts at the top
                // ... and has run on no CPU: LastCpu is still its slot's last
                // occupant's. Kept, two new children whose slots last ran on
                // one CPU both went to it (Place takes the last CPU up to one
                // longer than the shortest queue) while another idled -
                // `smpsched` #2 in `test all`, where slots are reused a lot
                LastCpu[pid] = -1;
                SliceLeft[pid] = 0;
            }
            if (w == WHERE_RUNNING && RunningOn[pid] >= 0)
                RunningOn[pid] = -1;                    // its CPU puts it back (Reschedule)
            int q = Place(pid);
            RingPush(q, Level[pid], pid);
            ReadySince[pid] = Clock.NowUs();
            Where[pid] = WHERE_READY;
            if (q != SMP.CurrentCpu())
                wakes = wakes + 1;
            SMP.Wake(q);                                // an idle CPU takes it at once
        }
        KLock.Release(KLock.Sched, flags);
    }

    /// <summary>The next process for this CPU (-1 none): its own queue by
    /// level, else one stolen from the longest other queue.</summary>
    public static int Dequeue()
    {
        int flags = KLock.Acquire(KLock.Sched);
        int me = SMP.CurrentCpu();
        if (me >= NQ)
            me = 0;
        int pid = PopFrom(me);
        if (pid < 0 && ReadyTotal > 0)
        {
            int victim = -1;
            int q = 0;
            while (q < NQ)
            {
                if (q != me && QCount[q] > 0 && (victim < 0 || QCount[q] > QCount[victim]))
                    victim = q;
                q = q + 1;
            }
            if (victim >= 0)
            {
                pid = PopFrom(victim);
                if (pid >= 0)
                    steals = steals + 1;
            }
        }
        if (pid >= 0)
        {
            Where[pid] = WHERE_RUNNING;
            RunningOn[pid] = me;
            LastCpu[pid] = me;
            long waited = Clock.NowUs() - ReadySince[pid];
            if (waited > 0)                             // (the CPUs' clocks: a few us apart)
                Process.AccountWaited(pid, waited);
        }
        KLock.Release(KLock.Sched, flags);
        return pid;
    }

    private static int PopFrom(int q)
    {
        int lv = 0;
        while (lv < NPRIO)
        {
            if (RCount[q * NPRIO + lv] > 0)
                return RingPop(q, lv);
            lv = lv + 1;
        }
        return -1;
    }

    public static void Remove(int pid)
    {
        if (pid < 0 || pid >= MAX)
            return;
        int flags = KLock.Acquire(KLock.Sched);
        int w = Where[pid];
        if (w == WHERE_READY)
            RingRemove(QueueOf[pid], Level[pid], pid);
        if (w == WHERE_SLEEPING)
            SleepRemove(pid);
        Where[pid] = WHERE_NONE;
        RunningOn[pid] = -1;
        KLock.Release(KLock.Sched, flags);
    }

    /// <summary>`test sched`: 0 steals, 1 processes queued on another CPU, 2 queues, 3 cpu's queue
    /// length, 4 the CPU running pid (-1), 5 where pid last ran.</summary>
    public static int Info(int what, int arg)
    {
        if (what == 0)
            return steals;
        if (what == 1)
            return wakes;
        if (what == 2)
            return NQ;
        if (what == 3)
        {
            if (arg < 0 || arg >= NQ)
                return -1;
            return QCount[arg];
        }
        if (what == 4 || what == 5)
        {
            if (arg < 0 || arg >= MAX)
                return -1;
            if (what == 4)
                return RunningOn[arg];
            return LastCpu[arg];
        }
        return -1;
    }

    public static void NoteBlocked(int pid)
    {
        if (pid < 0 || pid >= MAX)
            return;
        int flags = KLock.Acquire(KLock.Sched);
        Where[pid] = WHERE_BLOCKED;
        KLock.Release(KLock.Sched, flags);
    }

    private static int idleSkips;       // idle wakeups that halted again without the big kernel lock (PI_SMP 147)
    private static int idleTakes;       // ... that took it: work for this CPU, or timed work due (PI_SMP 148)

    /// <summary>PI_SMP 147 / 148: idle wakeups that went back to hlt without
    /// the big kernel lock / that took it.</summary>
    public static int IdleInfo(int what)
    {
        return what == 147 ? idleSkips : idleTakes;
    }

    /// <summary>The idle loop, without the big kernel lock: 1 if a process
    /// is ready for this CPU - in its own queue, or one to steal (Dequeue) -
    /// or the timed work is due (SysTimer.Due, a lock-free read). Under
    /// Sched: its acquire is a full fence, so a wake can not be lost between
    /// this check and the hlt - an Enqueue that this check missed held Sched
    /// after it and so sees PCPU_IDLE = 1 (set before) and sends the wake
    /// IPI, which ends the hlt. woke 1: after a hlt (counted).</summary>
    private static int HasWork(int cpu, int woke)
    {
        int flags = KLock.Acquire(KLock.Sched);
        int r = 0;
        if (ReadyTotal > 0 || (cpu >= 0 && cpu < NQ && QCount[cpu] > 0) || SysTimer.Due() != 0)
            r = 1;
        if (woke != 0)
        {
            if (r != 0)
                idleTakes = idleTakes + 1;
            else
                idleSkips = idleSkips + 1;
        }
        KLock.Release(KLock.Sched, flags);
        return r;
    }

    // ---- sleep queue ----

    /// <summary>pid (already BLOCKED, deadline in its PCB) joins the sleep
    /// queue at its deadline's position.</summary>
    public static void Sleep(int pid)
    {
        if (pid < 0 || pid >= MAX)
            return;
        int flags = KLock.Acquire(KLock.Sched);
        long d = Process.GetSleepUntil(pid);
        int pos = 0;
        while (pos < SleepCount && Process.GetSleepUntil(SleepOrder[pos]) <= d)
            pos = pos + 1;
        int i = SleepCount;
        while (i > pos)
        {
            SleepOrder[i] = SleepOrder[i - 1];
            i = i - 1;
        }
        SleepOrder[pos] = pid;
        SleepCount = SleepCount + 1;
        Where[pid] = WHERE_SLEEPING;
        SysTimer.Note(d);
        KLock.Release(KLock.Sched, flags);
    }

    /// <summary>The earliest sleeper's deadline (us), 0 none (SysTimer).</summary>
    public static long NextSleepDeadline()
    {
        if (SleepCount <= 0)
            return 0;
        return Process.GetSleepUntil(SleepOrder[0]);
    }

    private static void SleepRemove(int pid)
    {
        int i = 0;
        while (i < SleepCount && SleepOrder[i] != pid)
            i = i + 1;
        if (i >= SleepCount)
            return;
        while (i < SleepCount - 1)
        {
            SleepOrder[i] = SleepOrder[i + 1];
            i = i + 1;
        }
        SleepCount = SleepCount - 1;
    }

    /// <summary>The earliest sleeper whose deadline has passed, moved out of
    /// the sleep queue (still BLOCKED until Process.Wake), or -1.</summary>
    public static int PopExpiredSleeper(long now)
    {
        int flags = KLock.Acquire(KLock.Sched);
        int pid = -1;
        if (SleepCount > 0 && now >= Process.GetSleepUntil(SleepOrder[0]))
        {
            pid = SleepOrder[0];
            SleepRemove(pid);
            Where[pid] = WHERE_BLOCKED;
        }
        KLock.Release(KLock.Sched, flags);
        return pid;
    }

    // ---- dispatch ----

    private static void SetSlice(int ticks)
    {
        if (SMP.GsReady() != 0)
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_SLICE, ticks);
    }

    private static int Slice()
    {
        if (SMP.GsReady() != 0)
            return X64.GsRead32(M12.Abi.PerCpu.PCPU_SLICE);
        return 0;
    }

    public static void Dispatch(int next)
    {
        // Interrupts stay off from here until the iretq restores the target's
        // own RFLAGS (IF=1): a tick between SetCurrentId and the switch would
        // otherwise see a half-switched current process.
        X64.Cli();
        // the rest of a slice cut short by a higher level, else a fresh one
        // (without the rest, one cut short each time would never use a whole
        // slice, so never sink; at most its level's: the boost raises levels)
        int slice = BASE_SLICE << Level[next];
        if (SliceLeft[next] > 0 && SliceLeft[next] < slice)
            slice = SliceLeft[next];
        SliceLeft[next] = 0;
        SetSlice(slice);
        Prof.NoteRun(next);
        int flags = KLock.Acquire(KLock.Sched);
        Where[next] = WHERE_RUNNING;
        RunningOn[next] = SMP.CurrentCpu();
        LastCpu[next] = RunningOn[next];
        KLock.Release(KLock.Sched, flags);           // (interrupts stay off: they were)
        Process.SetState(next, Process.STATE_RUNNING);
        Process.SetCurrentId(next);
        Process.SwitchToPublic(next);
        // Only reached if the switch itself failed.
        X64.Sti();
    }

    /// <summary>No process to run on this CPU: idle - on its own stack (the
    /// process whose kernel stack this ran on may run on another CPU and
    /// trap onto that stack meanwhile). Never returns.</summary>
    public static void IdleUntilRunnable()
    {
        X64.Cli();
        IdleOnOwnStack();
    }

    /// <summary>process.asm m12_cpu_idle_switch: this CPU's own stack (gs:
    /// PCPU_KSTACK), then IdleBody.</summary>
    [Native(TargetArchitecture.X64, "m12_cpu_idle_switch")]
    public static extern void IdleOnOwnStack();

    /// <summary>The idle loop of every CPU (on its own stack): with the big
    /// kernel lock, a process from its queue (or a stolen one) - Dispatch
    /// never returns; else the lock goes, posted work runs, the CPU halts
    /// until an interrupt (a wake IPI, its timer) and takes the lock again.
    /// Its FPU registers are saved first: the process they belong to may
    /// resume on another CPU.</summary>
    public static void IdleBody()
    {
        X64.Cli();
        Bkl.AcquireIdle();
        int me = SMP.CurrentCpu();
        Process.SetCurrentId(-1);
        Process.FpuFlush();
        Process.UseKernelAddressSpace();        // off the last process's page tables (they may be freed)
        KernelStacks.FreeDeferredIfSafe();      // on this CPU's own stack now: a dying process's stack can go
        while (true)
        {
            SysTimer.RunDue();                  // the timed system work, if due (any CPU)
            int next = Dequeue();
            if (next >= 0)
            {
                CpuArea.Set(me, M12.Abi.PerCpu.PCPU_IDLE, 0);
                Dispatch(next);
            }
            CpuArea.Set(me, M12.Abi.PerCpu.PCPU_IDLE, 1);
            Bkl.Leave();
            // Halted until there is something for this CPU. A wakeup for
            // nothing (an idle AP's 1 ms tick, a wake whose process another
            // CPU took first, a kick) halts again without the big kernel
            // lock: the queues are looked at under Sched alone (HasWork),
            // the timed work's deadline lock-free (SysTimer.Due). Before,
            // each such wakeup took the lock: ~8000 a second over 8 CPUs.
            int woke = 0;
            while (true)
            {
                // posted work clears PCPU_IDLE while it runs: idle again
                // before the check (HasWork's fence orders the two), or a
                // wake would send no IPI and this CPU halt past it
                if (SMP.RunPostedWork(me) != 0)
                    CpuArea.Set(me, M12.Abi.PerCpu.PCPU_IDLE, 1);
                if (HasWork(me, woke) != 0)
                    break;
                woke = 1;
                X64.StiHlt();
                X64.Cli();
            }
            Bkl.AcquireIdle();
        }
    }

    // Preemption or yield: the running process goes back to its ready queue.
    private static void Reschedule(int self)
    {
        Prof.NotePreempt(self);
        Process.SetState(self, Process.STATE_READY);
        Enqueue(self);
        int next = Dequeue();
        if (next < 0 || next == self)
        {
            // Still the best choice: keep running with a fresh slice.
            Process.SetState(self, Process.STATE_RUNNING);
            Process.SetCurrentId(self);
            int flags = KLock.Acquire(KLock.Sched);
            Where[self] = WHERE_RUNNING;
            RunningOn[self] = SMP.CurrentCpu();
            KLock.Release(KLock.Sched, flags);
            SetSlice(BASE_SLICE << Level[self]);
            return;
        }
        Dispatch(next);
    }

    /// <summary>A reschedule IPI found this CPU running a process (SMP.Kick,
    /// a stop already handled by Bkl.Enter): if its state changed meanwhile
    /// (blocked, stopped elsewhere) it goes; if a reschedule is due or a
    /// signal waits, it goes through Dispatch again - SwitchTo delivers the
    /// signal (the stub saved its context). Under the big kernel lock.</summary>
    public static void OnKick()
    {
        int cur = Process.GetCurrentId();
        if (cur < 0)
            return;
        int resched = X64.GsRead32(M12.Abi.PerCpu.PCPU_RESCHED);
        X64.GsWrite32(M12.Abi.PerCpu.PCPU_RESCHED, 0);
        if (Process.GetState(cur) != Process.STATE_RUNNING)
        {
            int flags = KLock.Acquire(KLock.Sched);
            RunningOn[cur] = -1;
            KLock.Release(KLock.Sched, flags);
            Process.SwitchToNext();
            return;
        }
        if (resched == 0 && Signal.Deliverable(cur) == 0)
            return;
        Process.SetState(cur, Process.STATE_READY);
        Enqueue(cur);
        int next = Dequeue();
        if (next < 0)
            next = cur;
        Dispatch(next);
    }

    public static void Yield()
    {
        int pid = Process.GetCurrentId();
        if (pid < 0)
            return;
        Reschedule(pid);
    }

    public static void IdleLoop()
    {
        IdleUntilRunnable();
    }

    /// <summary>
    /// A CPU's timer tick (Timer.Tick): the timed system work if due (any
    /// CPU - SysTimer), on the BSP the periodic work (GC steps, priority
    /// boost, checks), then preemption of the running process. Preemption
    /// only ever hits user code: the kernel runs with interrupts on only in
    /// IdleUntilRunnable, where there is no current process.
    /// </summary>
    public static void OnTimerTick(int cpu)
    {
        // SMP: the periodic work for the whole system on the BSP; on every
        // CPU the timed work if due, its own process's CPU time and
        // preemption (its own slice)
        long st0 = Prof.Now();
        SysTimer.RunDue();
        Prof.Add(25, st0);
        if (cpu == 0)
            GlobalTick();
        Process.AccountTick();      // CPU time: 1 ms for this CPU's process (rusage)
        Prof.Add(26, st0);          // the tick's work, before a switch
        PreemptIfNeeded();
    }

    private static void GlobalTick()
    {
        GcTicks = GcTicks + 1;
        if (GcTicks >= GC_TICKS)
        {
            GcTicks = 0;
            Terminal.WriteLine("GC: cycle start");
            long g0 = Prof.Now();
            Gc.StartCycle();
            Prof.Add(20, g0);
        }

        long s0 = Prof.Now();
        int gcJustFinished = Gc.SweepStep();
        Prof.Add(21, s0);
        if (gcJustFinished != 0)
            Terminal.WriteLine("GC: cycle done");

        BoostTicks = BoostTicks + 1;
        if (BoostTicks >= BOOST_TICKS)
        {
            BoostTicks = 0;
            BoostAll();
        }

        // (alarms, sleepers, RPC timeouts: SysTimer, at their deadline)
        watchTicks = watchTicks + 1;
        if (watchTicks >= 16)
        {
            watchTicks = 0;
            long w0 = Prof.Now();
            Memory.CheckWatch(2);   // use-after-free watch, thorough check
            Prof.Add(22, w0);
        }

        // Self-check of the wait-state invariants (ProcessWait.cs); a
        // violation is printed, never acted on.
        // These checks look at every slot (or every process's VMA rows): with
        // many slots they run less often - every 1 + slots / 32 ticks - so
        // their share of the CPU stays what it is with a few (a run's work
        // grows with the slots made, SlotCap, which stays after the processes
        // are gone; so does the period).
        int spread = 1 + Process.SlotCap / 32;
        InvariantTicks = InvariantTicks + 1;
        if (InvariantTicks >= INVARIANT_TICKS * spread)
        {
            InvariantTicks = 0;
            long i0 = Prof.Now();
            Process.CheckWaitInvariants();
            Prof.Add(23, i0);
        }
        // Every pid's VMA rows against its pages: one pid every 8 ticks,
        // round-robin - about the old rate (every pid each 250 * spread
        // ticks), without the 26 ms hold of all of them in one tick
        vmaTicks = vmaTicks + 1;
        if (vmaTicks >= 8)
        {
            vmaTicks = 0;
            long q0 = Prof.Now();
            VMA.VerifyNext(VMA.OP_TICK);
            Prof.Add(27, q0);
        }
        // The queues must match the PCB states (Verify); (debug) every live
        // kernel stack's canary.
        CheckTicks = CheckTicks + 1;
        if (CheckTicks >= spread)
        {
            CheckTicks = 0;
            long v0 = Prof.Now();
            Verify();
            if (KernelStacks.CanaryChecks != 0)
                KernelStacks.CheckCanaries();
            Prof.Add(24, v0);
        }
        // Kernel stacks: free one released while we still ran on it.
        KernelStacks.FreeDeferredIfSafe();
        TLBShootdown.Poll();                // a suspect CPU (a shootdown it did not answer): flushed by now?
        Process.RetryKills();               // kills a CPU that did not answer held up
    }

    // Anti-starvation: every process back to level 0, ready queues merged
    // into level 0 in priority order.
    private static void BoostAll()
    {
        int flags = KLock.Acquire(KLock.Sched);
        int q = 0;
        while (q < NQ)
        {
            int lv = 1;
            while (lv < NPRIO)
            {
                while (RCount[q * NPRIO + lv] > 0)
                    RingPush(q, 0, RingPop(q, lv));
                lv = lv + 1;
            }
            q = q + 1;
        }
        int p = 0;
        while (p < Process.SlotCap)
        {
            Level[p] = 0;
            p = p + 1;
        }
        KLock.Release(KLock.Sched, flags);
    }

    // 1 = a process of a higher level than cur waits in this CPU's queue: a
    // sleeper or a waiter just woken (interactive work), cur CPU-bound. It
    // waited for the end of cur's slice, so with every CPU busy each 1 ms
    // sleep took up to 80 ms (`cthread` on two CPUs: 24 s, 5 s on eight).
    // Under the big kernel lock, as every change of the queues.
    private static int HigherReady(int cur)
    {
        int q = SMP.CurrentCpu();
        if (q >= NQ)
            return 0;
        int lv = 0;
        while (lv < Level[cur])
        {
            if (RCount[q * NPRIO + lv] > 0)
                return 1;
            lv = lv + 1;
        }
        return 0;
    }

    private static void PreemptIfNeeded()
    {
        int cur = Process.GetCurrentId();
        if (cur < 0)
            return;
        int left = Slice() - 1;
        SetSlice(left);
        int higher = left > 0 ? HigherReady(cur) : 0;
        if (left > 0 && higher == 0)
            return;
        // preemption off on this CPU (a spinlock held): marked due instead
        if (Preemption.MayPreempt() == 0)
            return;
        if (higher != 0)
        {
            SliceLeft[cur] = left;
            Reschedule(cur);
            return;
        }
        // Whole slice used: CPU-bound behaviour, one level down - except the
        // VFS server: every file syscall of every process waits for it, so a
        // system server is never demoted below the processes it serves (it
        // would starve behind any busy loop, and every client with it).
        if (Level[cur] < NPRIO - 1 && Process.IsSystemServer(cur) == 0)
            Level[cur] = Level[cur] + 1;
        if (ReadyTotal == 0)
        {
            SetSlice(BASE_SLICE << Level[cur]);
            return;
        }
        Reschedule(cur);
    }

    // ---- invariant checker ----

    /// <summary>
    /// Checks the scheduler's REAL data structures (ready rings, sleep
    /// queue, Where[], Level[]) against every PCB state. Returns the number
    /// of violations (0 = consistent); each is printed (capped) and added to
    /// a running total. Rules:
    ///   1 ring bookkeeping: RCount/RHead/RTail out of range or inconsistent
    ///   2 a ready ring holds an invalid pid
    ///   3 sum of RCount != ReadyTotal
    ///   4 READY but not in the ready rings exactly once (detail = count)
    ///   5 BLOCKED / DEAD / EMPTY / RUNNING found in a ready ring (detail = count)
    ///   6 READY but in the ring of another level (detail = ring level)
    ///   7 Where[] disagrees with the PCB state (detail = Where)
    ///   8 sleep queue: bad count/pid, duplicate, member not SLEEPING+BLOCKED,
    ///     SLEEPING not in it, or deadlines out of order
    ///   9 RUNNING: more than one, or not the current process, or the
    ///     current process not RUNNING (single core)
    ///  10 Level out of range
    /// Runs on every timer tick and on demand (SYS_SCHED_VERIFY). Always at
    /// a consistent point: kernel code runs with interrupts off, so a tick
    /// never lands inside a queue update.
    /// </summary>
    public static int Verify()
    {
        int flags = KLock.Acquire(KLock.Sched);
        VerifyRuns = VerifyRuns + 1;
        int bad = 0;
        int p = 0;
        while (p < Process.SlotCap)
        {
            VerifyReadySeen[p] = 0;
            VerifyReadyLevel[p] = -1;
            VerifySleepSeen[p] = 0;
            p = p + 1;
        }

        // Ready rings: walk exactly RCount entries from RHead of each ring
        // (every CPU's queue, every level); each queue's count adds up.
        int sum = 0;
        int r = 0;
        while (r < NQ * NPRIO)
        {
            int lv = r % NPRIO;
            int q = r / NPRIO;
            int n = RCount[r];
            if (n < 0 || n > MAX || RHead[r] < 0 || RHead[r] >= MAX || RTail[r] < 0 || RTail[r] >= MAX
                || (RHead[r] + n) % MAX != RTail[r])
            {
                bad = bad + VerifyViolation(1, -1, r);
            }
            else
            {
                sum = sum + n;
                int k = 0;
                while (k < n)
                {
                    int pid = ReadyRing[r * MAX + (RHead[r] + k) % MAX];
                    if (pid < 0 || pid >= MAX)
                        bad = bad + VerifyViolation(2, pid, r);
                    else
                    {
                        VerifyReadySeen[pid] = VerifyReadySeen[pid] + 1;
                        VerifyReadyLevel[pid] = lv;
                        if (QueueOf[pid] != q)
                            bad = bad + VerifyViolation(11, pid, q);
                    }
                    k = k + 1;
                }
            }
            r = r + 1;
        }
        int qs = 0;
        int qi = 0;
        while (qi < NQ)
        {
            int qn = 0;
            int l2 = 0;
            while (l2 < NPRIO)
            {
                qn = qn + RCount[qi * NPRIO + l2];
                l2 = l2 + 1;
            }
            if (qn != QCount[qi])
                bad = bad + VerifyViolation(12, -1, qi);
            qs = qs + QCount[qi];
            qi = qi + 1;
        }
        if (sum != ReadyTotal || qs != ReadyTotal)
            bad = bad + VerifyViolation(3, -1, ReadyTotal);

        // Sleep queue: valid, unique, ordered by deadline.
        if (SleepCount < 0 || SleepCount > MAX)
            bad = bad + VerifyViolation(8, -1, SleepCount);
        else
        {
            int s = 0;
            while (s < SleepCount)
            {
                int sp = SleepOrder[s];
                if (sp < 0 || sp >= MAX)
                    bad = bad + VerifyViolation(8, sp, s);
                else
                {
                    VerifySleepSeen[sp] = VerifySleepSeen[sp] + 1;
                    if (s > 0 && SleepOrder[s - 1] >= 0 && SleepOrder[s - 1] < MAX
                        && Process.GetSleepUntil(SleepOrder[s - 1]) > Process.GetSleepUntil(sp))
                        bad = bad + VerifyViolation(8, sp, s);
                }
                s = s + 1;
            }
        }

        // Every pid: queue membership and Where[] must follow its PCB state.
        int cur = Process.GetCurrentId();
        int running = 0;
        p = 0;
        while (p < Process.SlotCap)
        {
            int st = Process.GetState(p);
            int w = Where[p];
            int seen = VerifyReadySeen[p];
            if (Level[p] < 0 || Level[p] >= NPRIO)
                bad = bad + VerifyViolation(10, p, Level[p]);
            if (st == Process.STATE_READY)
            {
                if (seen != 1)
                    bad = bad + VerifyViolation(4, p, seen);
                else if (VerifyReadyLevel[p] != Level[p])
                    bad = bad + VerifyViolation(6, p, VerifyReadyLevel[p]);
                if (w != WHERE_READY)
                    bad = bad + VerifyViolation(7, p, w);
            }
            else
            {
                if (seen != 0)
                    bad = bad + VerifyViolation(5, p, seen);
                if (st == Process.STATE_RUNNING)
                {
                    running = running + 1;
                    if (w != WHERE_RUNNING)
                        bad = bad + VerifyViolation(7, p, w);
                    // SMP: on exactly one CPU, the one whose current it is
                    int on = RunningOn[p];
                    if (on < 0 || on >= NQ || CpuArea.Get(on, M12.Abi.PerCpu.PCPU_CURRENT) != p)
                        bad = bad + VerifyViolation(9, p, on);
                }
                else if (st == Process.STATE_BLOCKED)
                {
                    if (w != WHERE_BLOCKED && w != WHERE_SLEEPING)
                        bad = bad + VerifyViolation(7, p, w);
                }
                else if (w != WHERE_NONE) // DEAD, EMPTY
                {
                    bad = bad + VerifyViolation(7, p, w);
                }
            }
            int sl = VerifySleepSeen[p];
            if (w == WHERE_SLEEPING)
            {
                if (sl != 1 || st != Process.STATE_BLOCKED)
                    bad = bad + VerifyViolation(8, p, sl);
            }
            else if (sl != 0)
            {
                bad = bad + VerifyViolation(8, p, sl);
            }
            p = p + 1;
        }
        // no process current on two CPUs; as many RUNNING as CPUs running one
        int busy = 0;
        int c1 = 0;
        while (c1 < NQ)
        {
            int pc = CpuArea.Get(c1, M12.Abi.PerCpu.PCPU_CURRENT);
            if (pc >= 0)
            {
                busy = busy + 1;
                int c2 = c1 + 1;
                while (c2 < NQ)
                {
                    if (CpuArea.Get(c2, M12.Abi.PerCpu.PCPU_CURRENT) == pc)
                        bad = bad + VerifyViolation(13, pc, c2);
                    c2 = c2 + 1;
                }
            }
            c1 = c1 + 1;
        }
        if (running > busy)
            bad = bad + VerifyViolation(9, -1, running);
        if (cur >= 0 && cur < MAX && Process.GetState(cur) != Process.STATE_RUNNING)
            bad = bad + VerifyViolation(9, cur, Process.GetState(cur));

        VerifyViolationsTotal = VerifyViolationsTotal + bad;
        KLock.Release(KLock.Sched, flags);
        return bad;
    }

    /// <summary>Verify() runs since boot (ticks + on-demand).</summary>
    public static int VerifyRunCount() { return VerifyRuns; }

    /// <summary>Violations found by all Verify() runs since boot.</summary>
    public static int VerifyViolationTotal() { return VerifyViolationsTotal; }

    // Always returns 1; prints the first 16 violations since boot.
    private static int VerifyViolation(int rule, int pid, int detail)
    {
        if (verifyReports < 16)
        {
            verifyReports = verifyReports + 1;
            Terminal.Write("SCHED INVARIANT ");
            Terminal.Write(rule);
            Terminal.Write(" broken: pid=");
            Terminal.Write(pid);
            Terminal.Write(" state=");
            Terminal.Write(Process.GetState(pid));
            Terminal.Write(" where=");
            if (pid >= 0 && pid < MAX)
                Terminal.Write(Where[pid]);
            else
                Terminal.Write('-');
            Terminal.Write(" detail=");
            Terminal.WriteLine(detail);
        }
        return 1;
    }
}
