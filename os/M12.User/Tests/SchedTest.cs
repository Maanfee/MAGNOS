namespace M12.User;

/// <summary>
/// `test smpsched`: the SMP scheduler (docs/EN/SmpPlan.md stage 6) - processes run
/// on every CPU at once under the big kernel lock:
///   A  parallel: one CPU-bound child per CPU, each noting every CPU it ran
///      on (its exit status: a bit per CPU) - together they used at least
///      min(CPUs, children) CPUs, and N children took far less than N times
///      one child's time
///   B  sleep / wake at once: a child per CPU sleeps 10 x 30 ms - every
///      sleep lasts at least its time, all wake, the whole in well under the
///      sum
///   C  IPC across CPUs: parent and child ping-pong 1000 numbered bytes
///      through two pipes - every one comes back in order
///   D  memory at once: a child per CPU maps, fills, checks and unmaps 16
///      pages 100 times; afterwards the free frames are back
///   E  create / exit over and over: a child per CPU forks and reaps 40
///      grandchildren
///   G  a wake-up runs at once on a busy machine: with two CPU-bound children
///      per CPU, 50 sleeps of 1 ms in the parent end soon after their time -
///      it is of a higher level than what runs, and takes that CPU
///      at its next tick (Scheduler.HigherReady). It waited for the end of the running
///      process's slice, up to 80 ms each time.
///   F  the kernel's invariants (scheduler, wait queues, forks) clean; no
///      process current on two CPUs (Scheduler.Verify, PI_CHECK)
/// The verdict names the CPUs, the steals and the lock waits.
/// </summary>
public static partial class Test
{
    private static int SchedInfo(int what, int arg)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, what, arg);
    }

    // A child: busy work, noting this CPU's index; exit status = the CPUs seen
    private static void SchedBusyChild(int rounds)
    {
        int seen = 0;
        int x = 1;
        int r = 0;
        while (r < rounds)
        {
            int k = 0;
            while (k < 20000)
            {
                x = x * 1103515245 + 12345;
                k = k + 1;
            }
            int cpu = SpinInfo(10, 0);
            if (cpu >= 0 && cpu < 8)
                seen = seen | (1 << cpu);
            r = r + 1;
        }
        if (x == 7)
            seen = seen | 0x80;                                     // keeps the loop
        Sys.ExitStatus(seen & 0xFF);
    }

    // G: 1 = 50 sleeps of 1 ms, every CPU busy with user code, took under a
    // second together (3.5 s when a wake-up waited for the slice of what ran)
    private static int SchedWakeBusy(int cpus)
    {
        int[] hog = new int[cpus * 2];
        int i = 0;
        while (i < hog.Length)
        {
            hog[i] = Sys.Fork();
            if (hog[i] == 0)
            {
                long end = Sys.Uptime() + 20000;                     // (killed long before)
                int x = 1;
                while (Sys.Uptime() < end)
                {
                    int k = 0;
                    while (k < 5000000)
                    {
                        x = x * 1103515245 + 12345;
                        k = k + 1;
                    }
                }
                Sys.ExitStatus(x & 1);
            }
            i = i + 1;
        }
        Sys.Sleep(400);                                              // each has used whole slices: at the lowest level
        long t0 = Sys.Uptime();
        long worst = 0;
        i = 0;
        while (i < 50)
        {
            long t = Sys.Uptime();
            Sys.Sleep(1);
            t = Sys.Uptime() - t;
            if (t > worst)
                worst = t;
            i = i + 1;
        }
        long all = Sys.Uptime() - t0;
        int started = 0;
        i = 0;
        while (i < hog.Length)
        {
            if (hog[i] > 0)
            {
                started = started + 1;
                Sys.Kill(hog[i]);
                PxWaitStatus(hog[i]);
            }
            i = i + 1;
        }
        Console.WriteLine($"smpsched: G 50 sleeps of 1 ms, {started} CPU-bound processes on {cpus} CPUs: {all} ms, the longest {worst} ms");
        return started == hog.Length && all < 1000 ? 1 : 0;
    }

    private static int SchedFork(int kind, int arg)
    {
        int c = Sys.Fork();
        if (c != 0)
            return c;
        if (kind == 0)
            SchedBusyChild(arg);
        else if (kind == 1)
            SchedSleepChild();
        else if (kind == 2)
            SchedMemChild();
        else
            SchedForkChild();
        Sys.ExitStatus(0);
        return 0;
    }

    private static void SchedSleepChild()
    {
        int bad = 0;
        int i = 0;
        while (i < 10)
        {
            long t0 = Sys.Uptime();
            Sys.Sleep(30);
            if (Sys.Uptime() - t0 < 30)
                bad = bad + 1;
            i = i + 1;
        }
        Sys.ExitStatus(bad);
    }

    private static void SchedMemChild()
    {
        int bad = 0;
        int i = 0;
        while (i < 100 && bad == 0)
        {
            int m = Sys.MmapLow(16 * 4096, Sys.PROT_READ | Sys.PROT_WRITE, Sys.MAP_ANONYMOUS);
            if (m <= 0)
            {
                bad = 1;
                break;
            }
            int p = 0;
            while (p < 16)
            {
                PokeLE32(m + p * 4096, i * 16 + p);
                p = p + 1;
            }
            p = 0;
            while (p < 16)
            {
                if (PeekLE32(m + p * 4096) != i * 16 + p)
                    bad = 2;
                p = p + 1;
            }
            if (Sys.Munmap(m, 16 * 4096) != 0)
                bad = 3;
            i = i + 1;
        }
        Sys.ExitStatus(bad);
    }

    private static void SchedForkChild()
    {
        int bad = 0;
        int i = 0;
        while (i < 40)
        {
            int g = Sys.Fork();
            if (g == 0)
                Sys.ExitStatus(5);
            if (g < 0 || PxWaitStatus(g) != 5)
                bad = bad + 1;
            i = i + 1;
        }
        Sys.ExitStatus(bad);
    }

    // n children of kind at once; the OR of their statuses (A) or the
    // number that failed (other kinds: a nonzero status)
    private static int SchedRun(int kind, int n, int arg)
    {
        int[] kids = new int[n];
        int i = 0;
        while (i < n)
        {
            kids[i] = SchedFork(kind, arg);
            i = i + 1;
        }
        int acc = 0;
        i = 0;
        while (i < n)
        {
            int st = PxWaitStatus(kids[i]);
            if (kind == 0)
            {
                if (st < 0)
                    acc = acc | 0x100;
                else
                    acc = acc | st;
            }
            else if (st != 0)
                acc = acc + 1;
            i = i + 1;
        }
        return acc;
    }

    // until no CPU runs a process but this one (at most 1 s)
    private static void SchedWaitQuiet(int cpus)
    {
        int tries = 0;
        while (tries < 200)
        {
            int busy = 0;
            int c = 0;
            while (c < cpus)
            {
                if (SchedInfo(45, c) >= 0)
                    busy = busy + 1;
                c = c + 1;
            }
            if (busy <= 1)
                return;
            Sys.Sleep(5);
            tries = tries + 1;
        }
    }

    // n children at once took `all` ms, one alone `one`: not at once, and they waited for a CPU
    private static bool SchedSerial(int all, int one, int n, int waited)
    {
        if (all * 10 < one * n * 8)
            return false;
        bool serial = waited * 2 >= one;
        Console.WriteLine($"smpsched: A {n} at once took {all} ms, one {one} ms; {waited} ms in the ready queues: {(serial ? "one after the other" : "the CPUs were slow")}");
        return serial;
    }

    private static int Bits(int v)
    {
        int n = 0;
        while (v != 0)
        {
            n = n + (v & 1);
            v = v >> 1;
        }
        return n;
    }

    private static void RunSmpSchedTest()
    {
        PxBegin();
        int cpus = SchedInfo(1, 0);                                  // Online
        int n = cpus;
        if (n < 2)
            n = 2;
        if (n > 8)
            n = 8;
        int steal0 = SchedInfo(39, 0);

        // A - parallel
        SchedWaitQuiet(cpus);
        long t0 = Sys.Uptime();
        SchedRun(0, 1, 600);
        int one = (int)(Sys.Uptime() - t0);
        // A needs the CPUs free: the test before may have left work behind -
        // the VGA server drawing its last lines kept one CPU ~100 ms (after
        // `test timer`'s long line, in `test all`), so 8 children had 7
        SchedWaitQuiet(cpus);
        SchedInfo(62, 0);                                            // the lock's measures from 0
        int waited0 = SchedInfo(169, 0);                             // ... and the time its children waited for a CPU
        t0 = Sys.Uptime();
        int seen = SchedRun(0, n, 600);
        int all = (int)(Sys.Uptime() - t0);
        int waited = SchedInfo(169, 0) - waited0;
        int used = Bits(seen & 0xFF);
        int want = cpus;
        if (want > n)
            want = n;
        PxEq(1, (seen & 0x100) == 0 ? 1 : 0, 1);
        PxEq(2, used >= want ? 1 : 0, 1);
        if (used < want)
            Console.WriteLine("smpsched: the children ran on CPUs {0:x} only ({1} of {2}) in {3} ms; BSP ticks skipped {4}, run late {5}, processed {6}",
                seen & 0xFF, used, want, all, SchedInfo(50, 0), SchedInfo(52, 0), SchedInfo(51, 0));
        Console.WriteLine("smpsched: A lock: held {0} us at most (cpu {1}, pid {2}); waited {3} us at most in a kernel entry, {4} us idle (cpu {5})",
            SchedInfo(56, 0), SchedInfo(57, 0), SchedInfo(58, 0), SchedInfo(59, 0), SchedInfo(60, 0), SchedInfo(61, 0));
        if (used < want)
        {
            int cc = 0;
            while (cc < cpus)
            {
                int k0 = SchedInfo(22, cc);
                Sys.Sleep(20);
                int slot = SchedInfo(45, cc);
                int pidOf = slot < 0 ? -1 : Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_PROC, 3, slot);
                Console.WriteLine("smpsched: cpu {0}: state {1}, idle {2}, current slot {3} (pid {4}), queue {5}, ticks +{6} in 20 ms",
                    cc, SchedInfo(3, cc), SchedInfo(16, cc), slot, pidOf, SchedInfo(43, cc), SchedInfo(22, cc) - k0);
                cc = cc + 1;
            }
        }
        // Under 80% of serial: they overlapped. A time, so a VM whose host gives
        // a CPU to others spoils one: 66 ms instead of 36 once in `test all` on 2
        // CPUs. The kernel's part is the time a child was ready and
        // no CPU ran it: run one after the other, they wait for `one` ms at
        // least; slow without that wait is the machine. Something else that runs
        // makes them wait too: measured again, at most twice.
        bool serial = cpus >= 2 && SchedSerial(all, one, n, waited);
        for (int again = 0; again < 2 && serial; again++)
        {
            SchedWaitQuiet(cpus);
            waited0 = SchedInfo(169, 0);
            t0 = Sys.Uptime();
            SchedRun(0, n, 600);
            all = (int)(Sys.Uptime() - t0);
            waited = SchedInfo(169, 0) - waited0;
            serial = SchedSerial(all, one, n, waited);
        }
        if (cpus >= 2)
            PxEq(3, serial ? 1 : 0, 0);

        // The measure itself: what A judges by is its own children's waiting and
        // nobody else's. Two busy processes a CPU wait for each other, but
        // count only when they have been reaped here.
        SchedWaitQuiet(cpus);
        int[] busy = new int[2 * cpus];
        waited0 = SchedInfo(169, 0);
        for (int i = 0; i < busy.Length; i++)
            busy[i] = SchedFork(0, 600);
        Sys.Sleep(2 * one + 20);
        PxEq(4, SchedInfo(169, 0) - waited0, 0);
        for (int i = 0; i < busy.Length; i++)
            PxWaitStatus(busy[i]);
        waited = SchedInfo(169, 0) - waited0;
        PxEq(5, waited * 2 >= one ? 1 : 0, 1);
        Console.WriteLine($"smpsched: A {busy.Length} busy children on {cpus} CPUs waited {waited} ms, none of it counted before they were reaped");

        Console.WriteLine("smpsched: A parallel done");
        // B - sleep / wake at once
        t0 = Sys.Uptime();
        PxEq(10, SchedRun(1, n, 0), 0);
        int slept = (int)(Sys.Uptime() - t0);
        PxEq(11, slept >= 300 && slept < 300 * n ? 1 : 0, 1);

        Console.WriteLine("smpsched: B sleep done");
        // C - IPC across CPUs: two pipes, 1000 numbered bytes there and back
        nint pa = Heap.Alloc(16);
        nint pb = pa + 8;
        nint buf = Heap.Alloc(16);
        PxEq(20, Sys.Pipe(pa) == 0 && Sys.Pipe(pb) == 0 ? 1 : 0, 1);
        int toChild = PeekLE32(pa + 4);
        int fromParent = PeekLE32(pa);
        int toParent = PeekLE32(pb + 4);
        int fromChild = PeekLE32(pb);
        int echo = Sys.Fork();
        if (echo == 0)
        {
            int k = 0;
            while (k < 1000)
            {
                if (Sys.Read(fromParent, buf, 1) != 1)
                    Sys.ExitStatus(1);
                if (Sys.FWrite(toParent, buf, 1) != 1)
                    Sys.ExitStatus(2);
                k = k + 1;
            }
            Sys.ExitStatus(0);
        }
        int wrong = 0;
        int j = 0;
        while (j < 1000)
        {
            PokeLE32(buf, j & 0xFF);
            if (Sys.FWrite(toChild, buf, 1) != 1)
                wrong = wrong + 1;
            PokeLE32(buf, 0xEE);
            if (Sys.Read(fromChild, buf, 1) != 1 || (PeekLE32(buf) & 0xFF) != (j & 0xFF))
                wrong = wrong + 1;
            j = j + 1;
        }
        PxEq(21, wrong, 0);
        PxEq(22, PxWaitStatus(echo), 0);
        Sys.Close(toChild);
        Sys.Close(fromParent);
        Sys.Close(toParent);
        Sys.Close(fromChild);

        Console.WriteLine("smpsched: C pipes done");
        // D - memory at once (frames back afterwards)
        int free0 = Sys.MemFree();
        PxEq(30, SchedRun(2, n, 0), 0);
        Sys.Sleep(50);                                               // deferred frees (a tick)
        int free1 = Sys.MemFree();
        PxEq(31, free1 >= free0 - 4 ? 1 : 0, 1);

        Console.WriteLine("smpsched: D memory done");
        // E - create / exit over and over
        PxEq(40, SchedRun(3, n, 0), 0);

        Console.WriteLine("smpsched: E fork done");
        // G - a wake-up on a machine whose every CPU is busy
        PxEq(60, SchedWakeBusy(cpus), 1);
        // F - invariants
        PxKernelClean(50);
        int doubled = 0;
        int c = 0;
        while (c < SchedInfo(0, 0))
        {
            int pc = SchedInfo(45, c);
            int d = c + 1;
            while (d < SchedInfo(0, 0))
            {
                if (pc >= 0 && SchedInfo(45, d) == pc)
                    doubled = doubled + 1;
                d = d + 1;
            }
            c = c + 1;
        }
        PxEq(54, doubled, 0);

        if (pxBad == 0)
            TestVerdict.Pass("smpsched (stage 6: processes on every CPU - {0} CPU(s), the children used {1} at once; sleep/wake, pipes across CPUs, mmap and fork/exit at once; invariants clean; {2} checks)", cpus, used, pxChecks);
        else
            TestVerdict.Fail("smpsched: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
        Console.Write("smpsched: one child ");
        Console.Write(one);
        Console.Write(" ms, ");
        Console.Write(n);
        Console.Write(" at once ");
        Console.Write(all);
        Console.Write(" ms; steals ");
        Console.Write(SchedInfo(39, 0) - steal0);
        Console.Write(", lock waits ");
        Console.Write(SchedInfo(41, 0));
        Console.Write(", AP ticks without the lock ");
        Console.WriteLine(SchedInfo(48, 0));
    }
}
