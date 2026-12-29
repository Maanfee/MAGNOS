namespace M12.Kernel;

/// <summary>
/// Where kernel time goes (`test spawnbench`): named sections add their TSC
/// counts and runs here; PI_SMP 70 + k reads section k's total in
/// microseconds, 300 + k its runs, 69 resets every section. A measure, cheap
/// enough to stay on (two TSC reads a section).
///   0 fork (all)   1 fork: address space + clone of image/heap/stack
///   2 fork: VMA rows (mmap)   3 fork: signal pages, SHM, kernel stack
///   4 fork: VMA.Check of both   8 fork: context, argv, caps, signals
///   9 fork: the fds (FsOnFork) and the enqueue   10 fork: VerifyForkClone
///   5 exit (to the zombie)   6 reap: the address space freed   7 reap: the rest
///   11 a copy-on-write fault (Paging.HandleFault)
///   12 fork: the child's address space made (AddressSpace.Create)
///   13 reap: the kernel stack released (KernelStacks.Release)
///   14 sbrk: a grow (Process.Sbrk, the whole call)   15 sbrk: a shrink
///   16 exec / spawn: the image staged (LoadElfPathIntoBuf)   17 execve: the stack mapped
///   18 execve: the image loaded (LoadPlanned)   19 execve: the old space torn down
///   20 tick: a GC cycle started   21 tick: a GC sweep step   22 tick: Memory.CheckWatch(2)
///   23 tick: wait invariants   24 tick: Verify + canaries   27 tick: VMA.VerifyNext (one pid)
///   25 tick: SysTimer.RunDue   26 tick: the whole work before a switch (OnTimerTick)
/// PI_SMP 400 + k: section k's longest run (us).
/// Linux syscalls by number nr: PI_SMP 1000 + nr the calls, 2000 + nr their
/// time (us) from entry until the result is in the process.
/// </summary>
public static class Prof
{
    public const int Count = 32;
    private static long[] most;         // the longest run of each (PI_SMP 400 + k, us)
    private static long[] total;        // made at the first Add (kernel arrays are made at run time)
    private static int[] runs;

    // per slot: when it was last woken from a sleep, and last given a CPU
    // (Clock.NowUs, low 32 bits) - `test timer` E splits a late wakeup
    private static int[] wakeUs;
    private static int[] runUs;
    private static int[] sleepUs;               // its last sleep call reached the kernel
    private static int[] preempts;              // its Reschedules (preemption, yield)

    public static void NoteWake(int pid)
    {
        Make();
        if (pid >= 0 && pid < wakeUs.Length)
            wakeUs[pid] = (int)Clock.NowUs();
    }

    public static void NoteSleep(int pid)
    {
        Make();
        if (pid >= 0 && pid < sleepUs.Length)
            sleepUs[pid] = (int)Clock.NowUs();
    }

    public static void NotePreempt(int pid)
    {
        Make();
        if (pid >= 0 && pid < preempts.Length)
            preempts[pid] = preempts[pid] + 1;
    }

    public static void NoteRun(int pid)
    {
        Make();
        if (pid >= 0 && pid < runUs.Length)
            runUs[pid] = (int)Clock.NowUs();
    }

    // Linux syscalls (LAL): by number, the calls and their time from entry
    // until the result is in the process (a server's reply included)
    public const int LpMax = 512;
    private static long[] lpT0;         // per slot: the call in progress began (0 none)
    private static int[] lpCount;
    private static long[] lpTsc;

    public static void LpBegin(int pid)
    {
        Make();
        if (pid >= 0 && pid < lpT0.Length)
            lpT0[pid] = M12.Arch.Common.X64.ReadTsc();
    }

    public static void LpEnd(int pid, int nr)
    {
        Make();
        if (pid < 0 || pid >= lpT0.Length || lpT0[pid] == 0)
            return;
        long d = M12.Arch.Common.X64.ReadTsc() - lpT0[pid];
        lpT0[pid] = 0;
        if (nr >= 0 && nr < LpMax)
        {
            lpCount[nr] = lpCount[nr] + 1;
            lpTsc[nr] = lpTsc[nr] + d;
        }
    }

    private static void Make()
    {
        if (total != null)
            return;
        total = new long[Count];
        runs = new int[Count];
        most = new long[Count];
        lpT0 = new long[Process.SLOT_LIMIT];
        wakeUs = new int[Process.SLOT_LIMIT];
        runUs = new int[Process.SLOT_LIMIT];
        sleepUs = new int[Process.SLOT_LIMIT];
        preempts = new int[Process.SLOT_LIMIT];
        lpCount = new int[LpMax];
        lpTsc = new long[LpMax];
    }

    public static long Now()
    {
        return M12.Arch.Common.X64.ReadTsc();
    }

    /// <summary>Section k ran from t0 to now; returns now (the next section's t0).</summary>
    public static long Add(int k, long t0)
    {
        long t = M12.Arch.Common.X64.ReadTsc();
        Make();
        if (k >= 0 && k < Count)
        {
            total[k] = total[k] + (t - t0);
            runs[k] = runs[k] + 1;
            if (t - t0 > most[k])
                most[k] = t - t0;
        }
        return t;
    }

    public static int Info(int what)
    {
        Make();
        if (what == 69)
        {
            int i = 0;
            while (i < Count)
            {
                total[i] = 0;
                runs[i] = 0;
                most[i] = 0;
                i = i + 1;
            }
            i = 0;
            while (i < LpMax)
            {
                lpCount[i] = 0;
                lpTsc[i] = 0;
                i = i + 1;
            }
            return 0;
        }
        if (what >= 70 && what < 70 + Count)
        {
            long perUs = Clock.TscPerMs() / 1000;
            if (perUs <= 0)
                perUs = 1;
            return (int)(total[what - 70] / perUs);
        }
        if (what >= 400 && what < 400 + Count)
        {
            long perUsM = Clock.TscPerMs() / 1000;
            return (int)(most[what - 400] / (perUsM > 0 ? perUsM : 1));
        }
        if (what >= 300 && what < 300 + Count)
            return runs[what - 300];
        int me = Process.GetCurrentId();
        if (what == 63)
            return me >= 0 ? wakeUs[me] : 0;
        if (what == 64)
            return me >= 0 ? runUs[me] : 0;
        if (what == 65)
            return (int)Clock.NowUs();
        if (what == 66)
            return me >= 0 ? sleepUs[me] : 0;
        if (what == 67)
            return me >= 0 ? preempts[me] : 0;
        if (what >= 1000 && what < 1000 + LpMax)
            return lpCount[what - 1000];
        if (what >= 2000 && what < 2000 + LpMax)
        {
            long perUs2 = Clock.TscPerMs() / 1000;
            if (perUs2 <= 0)
                perUs2 = 1;
            return (int)(lpTsc[what - 2000] / perUs2);
        }
        return Capability.Fail(Capability.EINVAL);
    }
}
