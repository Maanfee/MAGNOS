namespace M12.User;

/// <summary>
/// `test timer`: the clock and the tick (Core/SMP/Clock.cs, X64/SMP/Timer.cs,
/// docs/EN/SmpPlan.md stage 4) through PI_SMP:
///   A  the clock is calibrated against a reference (the ACPI PM timer in
///      QEMU - no PIT needed), and the TSC rate is plausible
///   B  the timer is the TSC-deadline timer (the only one: QEMU needs KVM);
///      the BSP's ticks follow the clock - one per ms
///   C  every "now" agrees: a 200 ms sleep is 200 ms by the kernel clock,
///      by uptime and by CLOCK_REALTIME; the clock never goes back
///   D  the clock is real time: 3 seconds of the CMOS clock are ~3000 ms
///   F  the timed work at its own deadline (SysTimer): sleeps end on time
///      to the us, never short; E  wakeups under lock contention
///   G  Sys.Uptime past 24.8 days (PI_SMP 164 shifts it for
///      this process): all 64 bits, it goes on counting, a deadline after
///      it still comes (50-53)
/// The verdict names the clock reference and the timer.
/// </summary>
public static partial class Test
{
    private static void RunTimerTest()
    {
        PxBegin();
        // A
        int src = SmpInfo(19, 0);
        PxEq(1, src == 1 || src == 2 ? 1 : 0, 1);                // the PM timer or CPUID
        PxEq(2, SmpInfo(23, 0) > 0 ? 1 : 0, 1);                  // QEMU has the PM timer
        PxEq(3, src, 1);                                         // ... and the clock uses it
        PxEq(4, SmpInfo(18, 0) > 1000 ? 1 : 0, 1);               // > 1 MHz

        // B + C
        int mode = SmpInfo(20, 0);
        PxEq(10, mode, 1);
        int t0 = SmpInfo(22, 0);
        int c0 = SmpInfo(21, 0);
        long u0 = Sys.Uptime();
        int r0 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_REALTIME, 0, 0);
        Sys.Sleep(200);
        int t1 = SmpInfo(22, 0);
        int c1 = SmpInfo(21, 0);
        long u1 = Sys.Uptime();
        int r1 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_REALTIME, 0, 0);
        int dc = c1 - c0;
        int dt = t1 - t0;
        PxEq(11, dc >= 195 && dc < 1000 ? 1 : 0, 1);             // slept 200 ms by the clock
        PxEq(12, dt - dc <= 5 && dc - dt <= 5 ? 1 : 0, 1);        // 1 tick per ms (missed ones counted - Timer.OnLocalTimer)
        if (dt - dc > 5 || dc - dt > 5)
            Console.WriteLine("timer: the BSP counted {0} ticks in {1} ms", dt, dc);
        PxEq(13, u1 - u0 >= 195 && u1 - u0 < 1000 ? 1 : 0, 1);   // uptime is the clock
        PxEq(14, r1 - r0 >= 0 && r1 - r0 <= 2 ? 1 : 0, 1);       // wall clock: 0..2 s later
        int back = 0;
        int last = SmpInfo(21, 0);
        int i = 0;
        while (i < 2000)
        {
            int now = SmpInfo(21, 0);
            if (now < last)
                back = back + 1;
            last = now;
            i = i + 1;
        }
        PxEq(15, back, 0);

        // D - the clock against real time: the CMOS clock (QEMU: the host's)
        // turns 3 seconds; the kernel clock must say ~3000 ms
        int s0 = SmpInfo(25, 0);
        int guard = 0;
        while (SmpInfo(25, 0) == s0 && guard < 300)
        {
            Sys.Sleep(10);
            guard = guard + 1;
        }
        int m0 = SmpInfo(21, 0);
        int s1 = SmpInfo(25, 0);
        guard = 0;
        while (SmpInfo(25, 0) - s1 < 3 && guard < 1000)
        {
            Sys.Sleep(10);
            guard = guard + 1;
        }
        int realMs = SmpInfo(21, 0) - m0;
        PxEq(16, realMs >= 2700 && realMs <= 3300 ? 1 : 0, 1);

        // F - the timed work at its own deadline (SysTimer), not at a tick:
        // 40 sleeps of 3 ms on a quiet system. The sleeper's CPU arms its
        // timer for the deadline (us, not the 1 ms tick grid), so the kernel
        // wakes it within a fraction of a ms; any CPU with the lock runs it.
        int arms0 = SmpInfo(130, 0);
        int runs0 = SmpInfo(126, 0);
        int ap0 = SmpInfo(127, 0);
        SmpInfo(125, 0);                           // wake lateness (us), from 0
        SmpInfo(128, 0);
        int fSum = 0, fMax = 0, fMin = 1000000;
        i = 0;
        while (i < 40)
        {
            int f0 = SmpInfo(65, 0);
            Sys.Sleep(3);
            int f1 = SmpInfo(65, 0) - f0;
            fSum = fSum + f1;
            if (f1 > fMax)
                fMax = f1;
            if (f1 < fMin)
                fMin = f1;
            i = i + 1;
        }
        int fLateUs = SmpInfo(125, 0);
        int fRunLateUs = SmpInfo(128, 0);
        int fArms = SmpInfo(130, 0) - arms0;
        PxEq(17, fArms > 0 ? 1 : 0, 1);            // timers armed for a deadline, not the tick
        PxEq(18, fMin >= 3000 ? 1 : 0, 1);         // never short of the 3 ms asked for
        PxEq(19, fLateUs >= 0 && fLateUs < 1000 ? 1 : 0, 1);   // woken within the ms (the tick grid: up to 1 ms + lock)
        Console.WriteLine("timer: 40 sleeps of 3 ms: {0} us on average ({1}..{2}); the kernel woke them {3} us late at most (run {4} us late); deadline timers armed {5}, runs {6} ({7} off the BSP)",
            fSum / 40, fMin, fMax, fLateUs, fRunLateUs, fArms, SmpInfo(126, 0) - runs0, SmpInfo(127, 0) - ap0);

        // E - wakeups under big-kernel-lock contention: two children keep
        // the lock 3 ms at a time (PI_SMP 54) while this one sleeps 5 ms 40
        // times. The wakeups are not the BSP's tick's work (SysTimer): the
        // sleeper's CPU arms its timer for the deadline, and any CPU that has
        // the lock past it runs them - a wakeup is late by about one hold, not
        // until a BSP tick happens to find the lock free. (An idle BSP tick
        // that finds the lock busy still skips the periodic work.)
        int sk0 = SmpInfo(50, 0);
        int pr0 = SmpInfo(51, 0);
        int dr0 = SmpInfo(52, 0);
        int hold = SmpInfo(54, 1);                 // 1 = the kernel has the hook
        PxEq(30, hold, 1);
        int stop = SmpInfo(21, 0) + 40 * 5 + 400;
        int h1 = Sys.Fork();
        if (h1 == 0)
        {
            while (SmpInfo(21, 0) < stop)
                SmpInfo(54, 3);
            Sys.ExitStatus(0);
        }
        int h2 = Sys.Fork();
        if (h2 == 0)
        {
            while (SmpInfo(21, 0) < stop)
                SmpInfo(54, 3);
            Sys.ExitStatus(0);
        }
        Sys.Sleep(20);                             // the holders get going
        SmpInfo(55, 0);                            // the kernel's wake lateness, from 0
        SmpInfo(62, 0);                            // the lock's measures, from 0
        int lateMax = 0;
        int lateSum = 0;
        // the worst round, split (us, kernel stamps - Core/Prof.cs): the call
        // until woken, woken until given a CPU, given a CPU until back here
        int worstUs = 0, worstWake = 0, worstRun = 0, worstBack = 0, worstIn = 0, worstPre = 0;
        int el0 = SmpInfo(21, 0);
        i = 0;
        while (i < 40)
        {
            int w0 = SmpInfo(21, 0);
            int pre0 = SmpInfo(67, 0);
            int us0 = SmpInfo(65, 0);
            Sys.Sleep(5);
            int us1 = SmpInfo(65, 0);
            int late = SmpInfo(21, 0) - w0 - 5;
            if (late > lateMax)
                lateMax = late;
            lateSum = lateSum + late;
            if (us1 - us0 > worstUs)
            {
                int wk = SmpInfo(63, 0);
                int rn = SmpInfo(64, 0);
                worstUs = us1 - us0;
                worstIn = SmpInfo(66, 0) - us0;
                worstWake = wk - SmpInfo(66, 0);
                worstPre = SmpInfo(67, 0) - pre0;
                worstRun = rn - wk;
                worstBack = us1 - rn;
            }
            i = i + 1;
        }
        int elapsed = SmpInfo(21, 0) - el0;
        int wakeLate = SmpInfo(55, 0);
        int lockWait = SmpInfo(59, 0);
        int idleWait = SmpInfo(60, 0);
        PxEq(31, PxWaitStatus(h1), 0);
        PxEq(32, PxWaitStatus(h2), 0);
        int skippedE = SmpInfo(50, 0) - sk0;
        int processedE = SmpInfo(51, 0) - pr0;
        int deferredE = SmpInfo(52, 0) - dr0;
        // The kernel's measure: a sleeper woken at most ~two holds after its
        // deadline (the BSP's system work waits for the lock, then runs).
        // What the sleeper sees on top (lateMax) is the lock again: its
        // return from the sleep and every syscall it makes (the clock read
        // too) take the big kernel lock, which is not fair - two holders can
        // keep winning it. Printed, not checked.
        PxEq(33, wakeLate >= 0 && wakeLate <= 12 ? 1 : 0, 1);
        PxEq(34, deferredE >= 40 ? 1 : 0, 1);       // the timed work ran at its deadlines (40 sleeps at least)
        Console.WriteLine("timer: 40 sleeps of 5 ms under lock contention: woken late {0} ms at most (kernel); seen late {1} ms at most, {2} on average; the lock waited for {3} us at most (idle {4} us); BSP ticks skipped {5}; timed work runs {6} (run late {7} us at most); BSP ticks processed {8} in {9} ms",
            wakeLate, lateMax, lateSum / 40, lockWait, idleWait, skippedE, deferredE, SmpInfo(53, 0), processedE, elapsed);
        Console.WriteLine("timer: the worst sleep took {0} us: {1} us to the kernel, woken {2} us later, given a CPU {3} us later, back in the program {4} us after that; preempted {5} times; deadlines pushed past a lock wait {6}",
            worstUs, worstIn, worstWake, worstRun, worstBack, worstPre, SmpInfo(68, 0));

        // E2 - many contenders: six children take the big kernel lock 1 ms at
        // a time for 300 ms; the longest any entry waited for it (Bkl
        // measures). An unfair lock lets one waiter lose release after
        // release; this says how far.
        int[] hs = new int[6];
        int stop2 = SmpInfo(21, 0) + 320;
        int hi = 0;
        while (hi < 6)
        {
            hs[hi] = Sys.Fork();
            if (hs[hi] == 0)
            {
                while (SmpInfo(21, 0) < stop2)
                    SmpInfo(54, 1);
                Sys.ExitStatus(0);
            }
            hi = hi + 1;
        }
        Sys.Sleep(10);
        SmpInfo(62, 0);
        int cl0 = SmpInfo(124, 0);
        Sys.Sleep(250);
        int wait2 = SmpInfo(59, 0);
        int idle2 = SmpInfo(60, 0);
        hi = 0;
        while (hi < 6)
        {
            PxEq(35 + hi, PxWaitStatus(hs[hi]), 0);
            hi = hi + 1;
        }
        Console.WriteLine("timer: 6 holders of 1 ms: the lock waited for {0} us at most in a kernel entry, {1} us idle; next releases claimed {2}", wait2, idle2, SmpInfo(124, 0) - cl0);

        // ---- G: 25.5 days up (2^31 ms is 24.8 days); it was an int ----
        long g0 = Sys.Uptime();
        SmpInfo(164, 2200000);
        long g1 = Sys.Uptime();
        PxEq(50, g1 > 0x7FFFFFFFL ? 1 : 0, 1);                    // past 2^31 ms, not negative
        PxEq(51, g1 - g0 >= 2200000000L && g1 - g0 < 2200001000L ? 1 : 0, 1);
        long deadline = g1 + 100;
        int laps = 0;
        while (Sys.Uptime() < deadline && laps < 1000)
        {
            Sys.Sleep(5);
            laps = laps + 1;
        }
        long g2 = Sys.Uptime();
        PxEq(52, g2 >= deadline && g2 - g1 < 1000 ? 1 : 0, 1);    // the deadline came, on time
        SmpInfo(164, 0);
        long g3 = Sys.Uptime();
        PxEq(53, g3 < 0x7FFFFFFFL && g3 >= g0 ? 1 : 0, 1);        // back as it is
        if (pxBad != 0)
            Console.WriteLine("timer: uptime {0} -> {1} -> {2} -> {3} ms", g0, g1, g2, g3);

        Console.WriteLine("timer: invariant TSC (CPUID 80000007h): {0}", SmpInfo(165, 0));
        PxKernelClean(20);
        if (pxBad == 0)
            TestVerdict.Pass("timer (stage 4: the clock is the TSC calibrated against the ACPI PM timer; the tick is the TSC-deadline timer; a 200 ms sleep took {0} ms, {1} ticks; {2} checks)", dc, dt, pxChecks);
        else
        {
            TestVerdict.Fail("timer: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
            Console.Write("timer: 3 CMOS seconds = ");
            Console.Write(realMs);
            Console.Write(" ms by the clock; TSC per ms ");
            Console.WriteLine(SmpInfo(18, 0));
        }
    }
}
