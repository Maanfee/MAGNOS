namespace M12.Kernel;

/// <summary>
/// The system's timed work - sleep and futex deadlines (us), ITIMER_REAL
/// alarms and service alarms (ms) - as deadline work of its own, not a side
/// effect of the BSP's tick. Next is the earliest of them (Clock.NowUs).
/// It runs (RunDue) on whichever CPU first holds the big kernel lock past
/// it: at that CPU's tick, in its idle loop, or at the deadline itself - the
/// CPU that set Next (an arm site, or the last run finding the next one)
/// arms its own TSC-deadline timer for it (Timer.Arm: the earlier of its
/// next tick and Next), so a sleeper wakes when its time is up, not at the
/// next tick of the BSP. Only that one CPU (the owner) arms it: no
/// interrupt on every CPU for every deadline. Everything here runs with the
/// big kernel lock (interrupts off), except Due and ArmTsc (a timer
/// interrupt, lock-free reads: a stale value costs one early interrupt, or
/// a wakeup at the next tick).
/// </summary>
public static class SysTimer
{
    private static long next;           // the earliest deadline (us), 0 none
    private static int owner1;          // 1 + the CPU whose timer is armed for it, 0 none
    private static int runs;            // RunDue runs that found work due
    private static int apRuns;          // ... of them on a CPU other than the BSP
    private static long maxLateUs;      // the longest from a deadline to its run

    /// <summary>An arm site (a sleep, futex wait, alarm, service alarm): a
    /// deadline at us. The earliest yet: this CPU's timer is armed for it.</summary>
    public static void Note(long us)
    {
        if (us <= 0)
            return;
        if (next != 0 && next <= us)
            return;
        next = us;
        ArmHere();
    }

    private static void ArmHere()
    {
        int cpu = SMP.CurrentCpu();
        owner1 = cpu + 1;
        Timer.Arm(cpu);
    }

    /// <summary>Without the lock: is work due (a timer interrupt that is not
    /// a tick - the owner's deadline - decides to take the lock)?</summary>
    public static int Due()
    {
        long n = next;
        if (n != 0 && Clock.NowUs() >= n)
            return 1;
        return 0;
    }

    /// <summary>Timer.Arm: the TSC value of Next if cpu is its owner and
    /// it is within a few ms, else 0 (only the tick matters then).</summary>
    public static long ArmTsc(int cpu)
    {
        long n = next;
        if (n == 0 || owner1 != cpu + 1)
            return 0;
        if (n - Clock.NowUs() > 4000)
            return 0;
        return Clock.TscAtUs(n);
    }

    /// <summary>With the big kernel lock (a tick or the idle loop of any
    /// CPU; the owner's deadline interrupt): what is due runs - alarms,
    /// sleepers, service alarms - and Next becomes the earliest left (one
    /// comparison when nothing is due).</summary>
    public static void RunDue()
    {
        long n = next;
        if (n == 0)
            return;
        long now = Clock.NowUs();
        if (now < n)
            return;
        if (now - n > maxLateUs)
            maxLateUs = now - n;
        runs = runs + 1;
        if (SMP.CurrentCpu() != 0)
            apRuns = apRuns + 1;
        next = 0;
        long a = Process.TimerTick();           // ITIMER_REAL: SIGALRM
        Process.WakeExpiredSleepers();
        long s = Process.SvcTick();             // SYS_SERVICE alarms (RPC timeouts)
        long first = Scheduler.NextSleepDeadline();
        if (a != 0 && (first == 0 || a * 1000 < first))
            first = a * 1000;
        if (s != 0 && (first == 0 || s * 1000 < first))
            first = s * 1000;
        if (first != 0 && (next == 0 || first < next))
            next = first;                       // (next: an arm site meanwhile - a signal's handler path)
        if (next != 0)
            ArmHere();
        else
            owner1 = 0;
    }

    /// <summary>PI_SMP 126..129 (`test timer` F): runs with work due, of them
    /// off the BSP, the longest a deadline waited for its run (us; read
    /// resets), the next deadline's distance (us, -1 none).</summary>
    public static int Info(int what)
    {
        if (what == 126)
            return runs;
        if (what == 127)
            return apRuns;
        if (what == 128)
        {
            int late = (int)maxLateUs;
            maxLateUs = 0;
            return late;
        }
        if (what == 129)
        {
            long n = next;
            if (n == 0)
                return -1;
            return (int)(n - Clock.NowUs());
        }
        return -1;
    }
}
