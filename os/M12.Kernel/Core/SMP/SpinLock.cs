namespace M12.Kernel;

/// <summary>
/// A spinlock (docs/EN/SmpPlan.md stage 2): a ticket lock - CPUs get the lock in
/// the order they asked, none starves. One lock is Size bytes of Atomic.Words
/// (a 32-bit address, below 2 GB):
///   +0  next ticket (lock xadd)       +4  ticket served (written by the holder)
///   +8  holder CPU + 1 (0 = free)     +12 acquisitions that had to wait
/// Interrupts off, preemption off and holding a lock are three separate
/// things: Acquire turns preemption off (Preemption.cs) and takes the lock;
/// AcquireIrqSave also turns interrupts off first - the form for a lock an
/// interrupt handler takes too (KLock is built on it).
/// Never taken again by its holder: that is a deadlock on SMP, so it stops
/// the kernel with a message here instead of spinning forever.
/// </summary>
public static class SpinLock
{
    public const int Size = 16;
    private const int SpinReport = 100000000;   // spins before "stuck?" is counted

    private static int stuckWord;               // waits past SpinReport (a shared word, each counted once)

    /// <summary>A new, free lock; 0 = no memory.</summary>
    public static int Create()
    {
        return Atomic.Words(Size);
    }

    public static void Acquire(int l)
    {
        Preemption.Disable();
        Take(l);
    }

    public static void Release(int l)
    {
        Give(l);
        Preemption.Enable();
    }

    /// <summary>Interrupts off, then Acquire; returns what ReleaseIrqRestore needs.</summary>
    public static int AcquireIrqSave(int l)
    {
        int f = X64.SaveFlagsAndCli();
        Acquire(l);
        return f;
    }

    public static void ReleaseIrqRestore(int l, int flags)
    {
        Release(l);
        X64.RestoreFlags(flags);
    }

    /// <summary>1 = taken (preemption off, as Acquire), 0 = held by someone.</summary>
    public static int TryAcquire(int l)
    {
        Preemption.Disable();
        int t = Atomic.Load(l);
        if (Atomic.Load(l + 4) == t && Atomic.CompareExchange(l, t + 1, t) == t)
        {
            Atomic.Store(l + 8, SMP.CurrentCpu() + 1);
            return 1;
        }
        Preemption.Enable();
        return 0;
    }

    /// <summary>1 iff some CPU holds l.</summary>
    public static int IsHeld(int l)
    {
        if (Atomic.Load(l) != Atomic.Load(l + 4))
            return 1;
        return 0;
    }

    /// <summary>1 iff this CPU holds l.</summary>
    public static int HeldByMe(int l)
    {
        if (Atomic.Load(l + 8) == SMP.CurrentCpu() + 1)
            return 1;
        return 0;
    }

    /// <summary>Acquisitions of l that found it held and waited.</summary>
    public static int Contended(int l)
    {
        return Atomic.Load(l + 12);
    }

    private static void Take(int l)
    {
        int me = SMP.CurrentCpu() + 1;
        if (Atomic.Load(l + 8) == me)
            SelfDeadlock(l);
        int ticket = Atomic.Increment(l) - 1;
        int spins = 0;
        while (Atomic.Load(l + 4) != ticket)
        {
            X64.Pause();
            spins = spins + 1;
            if (spins == SpinReport && stuckWord != 0)
                Atomic.Increment(stuckWord);
        }
        Atomic.Store(l + 8, me);
        if (spins != 0)
            Atomic.Increment(l + 12);
    }

    private static void Give(int l)
    {
        Atomic.Store(l + 8, 0);
        Atomic.Store(l + 4, Atomic.Load(l + 4) + 1);   // only the holder writes it: a plain store releases
    }

    /// <summary>Boot, after Memory: the shared counter of long waits.</summary>
    public static void Initialize()
    {
        stuckWord = Atomic.Words(8);
    }

    /// <summary>Waits that spun past SpinReport times (0 expected).</summary>
    public static int StuckCount()
    {
        if (stuckWord == 0)
            return 0;
        return Atomic.Load(stuckWord);
    }

    // `test spin`: a lock and the counter it guards (in shared words, so
    // several CPUs - stage 5 on - count into one place)
    private static int testLock;
    private static int testCount;
    private static int selfLock;

    private static int TestWords()
    {
        if (testLock == 0)
        {
            testLock = Create();
            testCount = Atomic.Words(8);
        }
        if (testLock == 0 || testCount == 0)
            return -1;
        return 0;
    }

    /// <summary>n rounds of kind (SMP.Work*) on the test counter - on any
    /// CPU (an AP runs it as posted work: no allocation here; the words exist
    /// - ResetTestCounter made them).</summary>
    public static void Work(int kind, int n)
    {
        if (testLock == 0)
            return;
        int i = 0;
        while (i < n)
        {
            if (kind == SMP.WorkSpin)
            {
                int f = AcquireIrqSave(testLock);
                int v = Atomic.Load(testCount);
                X64.Pause();
                X64.Pause();
                Atomic.Store(testCount, v + 1);
                ReleaseIrqRestore(testLock, f);
            }
            else if (kind == SMP.WorkAtomic)
                Atomic.Increment(testCount);
            else if (kind == SMP.WorkRacy)
            {
                int v = Atomic.Load(testCount);
                X64.Pause();
                Atomic.Store(testCount, v + 1);
            }
            i = i + 1;
        }
    }

    /// <summary>The test words made, the counter 0; -1 = no memory.</summary>
    public static int ResetTestCounter()
    {
        if (TestWords() != 0)
            return -1;
        Atomic.Store(testCount, 0);
        return 0;
    }

    public static int TestCounter()
    {
        if (testCount == 0)
            return 0;
        return Atomic.Load(testCount);
    }

    // the API on one fresh lock, held by this CPU (0 = as documented)
    private static int SelfTest()
    {
        int r = Atomic.SelfTest();
        if (r != 0)
            return r;
        if (selfLock == 0)
            selfLock = Create();
        int l = selfLock;
        if (l == 0)
            return 20;
        Memory.Zero(l, Size);                            // fresh: ticket 0, free
        int p0 = Preemption.Count();
        if (IsHeld(l) != 0 || HeldByMe(l) != 0)
            return 21;
        if (TryAcquire(l) != 1 || IsHeld(l) != 1 || HeldByMe(l) != 1)
            return 22;
        if (Preemption.Count() != p0 + 1)
            return 23;                                   // held: preemption off
        if (TryAcquire(l) != 0 || Preemption.Count() != p0 + 1)
            return 24;                                   // held: refused, count unchanged
        Release(l);
        if (IsHeld(l) != 0 || HeldByMe(l) != 0 || Preemption.Count() != p0)
            return 25;
        int i = 0;
        while (i < 1000)
        {
            Acquire(l);
            Release(l);
            i = i + 1;
        }
        if (Atomic.Load(l) != 1001 || Atomic.Load(l + 4) != 1001)
            return 26;                                   // tickets: one per acquisition, all served
        if (Contended(l) != 0)
            return 27;                                   // one CPU: never waited
        int f = AcquireIrqSave(l);
        int inside = X64.SaveFlagsAndCli();
        X64.RestoreFlags(inside);
        ReleaseIrqRestore(l, f);
        if (inside != 0)
            return 28;                                   // interrupts were off inside
        if (Preemption.Count() != p0)
            return 29;
        return 0;
    }

    /// <summary>PI_SPIN(what, arg) - `test spin`: 0 the self-test (0 =
    /// passed, else the failed check), 1 arg increments of the test counter,
    /// each a read - pause - write under the test lock (a lost update shows
    /// in the total), 2 the counter, 3 reset it, 4 KLock slots are spinlocks
    /// (1), 5 this CPU's preemption count, 6 the test lock's waits, 7 long
    /// waits (StuckCount), 8 preemption underflows, 9 deferred preemptions,
    /// 10 this CPU's index; stage 5: 11 / 12 / 13 arg rounds of locked /
    /// atomic / unlocked increments on every Online CPU at once (SMP.Parallel:
    /// the total).</summary>
    public static int Info(int what, int arg)
    {
        if (what == 0)
            return SelfTest();
        if (what == 4)
            return KLock.OnSpinLocks();
        if (what == 5)
            return Preemption.Count();
        if (what == 7)
            return StuckCount();
        if (what == 8)
            return Preemption.Underflows();
        if (what == 9)
            return Preemption.Deferred();
        if (what == 10)
            return SMP.CurrentCpu();
        if (TestWords() != 0)
            return Capability.Fail(Capability.ENOMEM);
        if (what == 1)
        {
            if (arg < 0 || arg > 100000)
                return Capability.Fail(Capability.EINVAL);
            Work(SMP.WorkSpin, arg);
            return 0;
        }
        if (what >= 11 && what <= 13)
        {
            if (arg < 0 || arg > 1000000)
                return Capability.Fail(Capability.EINVAL);
            return SMP.Parallel(what - 10, arg);         // SMP.WorkSpin / WorkAtomic / WorkRacy
        }
        if (what == 2)
            return Atomic.Load(testCount);
        if (what == 3)
        {
            Atomic.Store(testCount, 0);
            return 0;
        }
        if (what == 6)
            return Contended(testLock);
        return Capability.Fail(Capability.EINVAL);
    }

    private static void SelfDeadlock(int l)
    {
        X64.Cli();
        Terminal.Write("SpinLock: lock ");
        Terminal.WriteHex(l);
        Terminal.WriteLine(" taken again by the CPU that holds it - halted");
        while (true)
        {
            X64.Hlt();
        }
    }
}
