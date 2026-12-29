namespace M12.Kernel;
using X64 = M12.Arch.Common.X64;

/// <summary>
/// The kernel's one clock (docs/EN/SmpPlan.md stage 4): the TSC, calibrated once
/// at boot, independent of any timer interrupt - every "now" in the kernel
/// (sleeps, timeouts, poll, alarms, CLOCK_MONOTONIC, uptime) is NowMs, and
/// it reads the same on every CPU. The reference for the calibration is the
/// ACPI PM timer (3.579545 MHz, the FADT's port - no interrupt needed);
/// without one, the rate CPUID reports (leaf 0x15 or 0x16).
/// </summary>
public static class Clock
{
    public const int SourceNone = 0, SourcePmTimer = 1, SourceCpuid = 2;
    private const int PmHz = 3579545;
    private const int CalibrateMs = 50;

    private static long tscPerMs;       // 0 = not calibrated
    private static long bootTsc;        // the TSC at calibration (NowMs 0 ~ boot)
    private static int source;

    /// <summary>Boot, after ACPI.Initialize: calibrate against the ACPI PM
    /// timer if the FADT names one (interrupts may be off).</summary>
    public static void Initialize()
    {
        bootTsc = M12.Arch.Common.X64.ReadTsc();
        invariant = ReadInvariant();
        int port = ACPI.GetPmTimerPort();
        if (port == 0)
        {
            FromCpuid();
            return;
        }
        long mask = 0xFFFFFFL;
        if (ACPI.GetPmTimerBits() == 32)
            mask = 0xFFFFFFFFL;
        long want = (long)PmHz * CalibrateMs / 1000;
        long p0 = (X64.InL(port) & 0xFFFFFFFFL) & mask;
        long t0 = X64.ReadTsc();
        long elapsed = 0;
        long guard = 0;
        while (elapsed < want && guard < 100000000L)
        {
            long p = (X64.InL(port) & 0xFFFFFFFFL) & mask;
            elapsed = (p - p0) & mask;
            guard = guard + 1;
        }
        long t1 = X64.ReadTsc();
        if (elapsed < want)
        {
            FromCpuid();                             // the counter does not move: no reference
            return;
        }
        tscPerMs = (t1 - t0) * PmHz / (elapsed * 1000);
        if (tscPerMs > 0)
            source = SourcePmTimer;
        else
            tscPerMs = 0;
    }

    private static int invariant;

    // CPUID 80000007h EDX bit 8: the TSC counts at one rate whatever the CPU's
    // frequency and sleep states. The highest extended leaf (80000000h) is a
    // negative int; a CPU without extended leaves answers something else.
    private static int ReadInvariant()
    {
        int leaf = unchecked((int)0x80000007);
        int max = X64.Cpuid(unchecked((int)0x80000000), 0, 0);
        if (max >= 0 || max < leaf)
            return 0;
        return (X64.Cpuid(leaf, 0, 3) >> 8) & 1;
    }

    /// <summary>1 = the CPU promises a TSC of constant rate (PI_SMP 165). Not
    /// needed to boot: a virtual machine does not report it unless asked to
    /// (QEMU +invtsc). init says so on the console: the kernel prints nothing.</summary>
    public static int IsInvariant()
    {
        return invariant;
    }

    // no PM timer: the rate the CPU reports - CPUID 0x15 (TSC / crystal ratio
    // and the crystal's Hz) or 0x16 (base MHz); else uncalibrated (0), and
    // Timer refuses to run
    private static void FromCpuid()
    {
        int max = X64.Cpuid(0, 0, 0);
        if (max >= 0x15)
        {
            long den = X64.Cpuid(0x15, 0, 0) & 0xFFFFFFFFL;
            long num = X64.Cpuid(0x15, 0, 1) & 0xFFFFFFFFL;
            long hz = X64.Cpuid(0x15, 0, 2) & 0xFFFFFFFFL;
            if (den != 0 && num != 0 && hz != 0)
            {
                tscPerMs = hz * num / den / 1000;
                source = SourceCpuid;
                return;
            }
        }
        if (max >= 0x16)
        {
            long mhz = X64.Cpuid(0x16, 0, 0) & 0xFFFF;
            if (mhz != 0)
            {
                tscPerMs = mhz * 1000;
                source = SourceCpuid;
            }
        }
    }

    /// <summary>TSC counts per millisecond (0 before calibration).</summary>
    public static long TscPerMs()
    {
        return tscPerMs;
    }

    /// <summary>SourcePmTimer / SourceCpuid / SourceNone.</summary>
    public static int Source()
    {
        return source;
    }

    /// <summary>Milliseconds since boot (0 before calibration).</summary>
    public static long NowMs()
    {
        if (tscPerMs == 0)
            return 0;
        return (X64.ReadTsc() - bootTsc) / tscPerMs;
    }

    // ---- running time: NowMs without the time the whole machine stood still ----
    // (a paused virtual machine, a host that slept). Every CPU's timer ticks
    // 1000 times a second whatever it runs; no tick on any CPU for StallMs is the
    // machine's stop, not a process's. Time limits on other processes (the RPC
    // alarms, DiskTimes) are in running time: after a stop every one of them was
    // up at once, and a chain of servers - each with more patience than the one
    // below it - was restarted whole. A process that is not run while
    // others are gets nothing from this.
    public const int StallMs = 1000;
    private static long alive;               // NowMs of a recent tick (any CPU)
    private static long stalled;             // ms the machine stood still
    private static int aliveSeq;             // odd while the two are written
    private static int stalls;

    // `test smp` H2 (SMP.LateStartTest 1): this CPU + 1 takes the lock at
    // every tick and holds it 20 ms - an AP taken down then would very
    // likely be inside it (SMP.Stop parks it first); 0 = off
    public static int HoldRunTime;

    /// <summary>Every CPU's timer interrupt, first thing (interrupts off).</summary>
    public static void NoteAlive()
    {
        int hold = HoldRunTime != 0 && HoldRunTime == SMP.CurrentCpu() + 1 ? 1 : 0;
        if (hold == 0 && NowMs() - alive < 8)
            return;
        int f = KLock.Acquire(KLock.RunTime);
        if (hold != 0)
            DelayUs(20000);
        long now = NowMs();
        long gap = now - alive;
        if (gap >= 8)
        {
            aliveSeq = aliveSeq + 1;
            if (alive != 0 && gap > StallMs)
            {
                stalled = stalled + gap;
                stalls = stalls + 1;
            }
            alive = now;
            aliveSeq = aliveSeq + 1;
        }
        KLock.Release(KLock.RunTime, f);
    }

    /// <summary>Running time (ms): frozen while the machine stands still - also
    /// between its going on and the first tick that notes it.</summary>
    public static long RunMs()
    {
        while (true)
        {
            int q = aliveSeq;
            long a = alive;
            long s = stalled;
            long now = NowMs();
            if ((q & 1) == 0 && q == aliveSeq)
            {
                if (a != 0 && now - a > StallMs)
                    return a - s;
                return now - s;
            }
            X64.Pause();
        }
    }

    /// <summary>PI_SMP 157 / 158: how often the machine stood still, how long (ms).</summary>
    public static int StallInfo(int what)
    {
        if (what == 0)
            return stalls;
        return (int)stalled;
    }

    /// <summary>Microseconds since boot.</summary>
    public static long NowUs()
    {
        if (tscPerMs == 0)
            return 0;
        long d = X64.ReadTsc() - bootTsc;
        return d / tscPerMs * 1000 + d % tscPerMs * 1000 / tscPerMs;   // no overflow for years
    }

    /// <summary>The TSC value ms milliseconds from now (a timer deadline).</summary>
    public static long TscAfterMs(int ms)
    {
        return X64.ReadTsc() + tscPerMs * ms;
    }

    /// <summary>The TSC value when NowUs() reaches us (a timer deadline: SysTimer).</summary>
    public static long TscAtUs(long us)
    {
        return bootTsc + us / 1000 * tscPerMs + (us % 1000 * tscPerMs + 999) / 1000;
    }

    /// <summary>Busy-wait us microseconds (interrupts on or off).</summary>
    public static void DelayUs(int us)
    {
        long per = tscPerMs;
        if (per == 0)
            per = 1000000;
        long end = X64.ReadTsc() + per * us / 1000;
        while (X64.ReadTsc() < end)
        {
            X64.Pause();
        }
    }
}
