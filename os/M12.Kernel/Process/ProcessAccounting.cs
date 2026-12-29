namespace M12.Kernel;

/// <summary>
/// CPU time accounting for wait4's / getrusage's struct rusage:
/// every timer tick (1 ms, the TSC-deadline timer) is charged to the process that
/// was running (a thread's ticks to its process). When a child is reaped, its
/// ticks plus those of its own reaped children go to the reaper - the
/// child's total for that wait (wait4's rusage), and added to the reaper's
/// children total (getrusage RUSAGE_CHILDREN). M12 does not tell user from
/// system time: it is all ru_utime.
///
/// The time a process was READY and no CPU ran it is kept the same way, in
/// microseconds: its own, and its reaped children's (PI_SMP 169).
/// </summary>
public static partial class Process
{

    private static void AccountEnsure()
    {
        if (Table != null)
            return;
    }

    /// <summary>Timer tick: one more millisecond for the running process.</summary>
    public static void AccountTick()
    {
        int p = GetCurrentId();
        if (p < 0 || p >= SlotCap)
            return;
        AccountEnsure();
        int owner = MmOf(p);
        Table[owner].CpuTicks = Table[owner].CpuTicks + 1;
    }

    /// <summary>n ticks of CPU time for p (Bkl.Enter: what the lock-free AP
    /// ticks counted - stage 6). Under the big kernel lock.</summary>
    public static void AccountTicks(int p, int n)
    {
        if (p < 0 || p >= SlotCap || n <= 0)
            return;
        AccountEnsure();
        int owner = MmOf(p);
        Table[owner].CpuTicks = Table[owner].CpuTicks + n;
    }

    /// <summary>Reap: child's time goes to the reaper; the slot starts at 0.</summary>
    private static void AccountReap(int child, int reaper)
    {
        AccountEnsure();
        long total = Table[child].CpuTicks + Table[child].ChildTicks;
        if (reaper >= 0 && reaper < SlotCap)
        {
            Table[reaper].LastWaitTicks = total;
            Table[reaper].ChildTicks = Table[reaper].ChildTicks + total;
            Table[reaper].ChildWaitedUs = Table[reaper].ChildWaitedUs + Table[child].WaitedUs + Table[child].ChildWaitedUs;
        }
        Table[child].WaitedUs = 0;
        Table[child].ChildWaitedUs = 0;
        Table[child].CpuTicks = 0;
        Table[child].ChildTicks = 0;
        Table[child].LastWaitTicks = 0;
    }

    /// <summary>p was in a ready queue for us microseconds and now runs
    /// (Scheduler.Dequeue, under its lock: two threads of one process may
    /// start on two CPUs at once).</summary>
    public static void AccountWaited(int p, long us)
    {
        int owner = MmOf(p);
        Table[owner].WaitedUs = Table[owner].WaitedUs + us;
    }

    /// <summary>PI_SMP 169: the milliseconds the reaped children of the caller
    /// (and theirs) waited in the ready queues, since it started. Work that took
    /// long while it did not wait was slow because the CPU was (a VM's host gave
    /// it to others), not for the scheduler. Nobody else's waiting is in it.</summary>
    public static int ChildrenWaitedMs()
    {
        int p = GetCurrentId();
        return p < 0 ? 0 : (int)(Table[MmOf(p)].ChildWaitedUs / 1000);
    }

    /// <summary>who: 0 = pid's process, 1 = its reaped children, 2 = the
    /// child its last wait reaped. Milliseconds.</summary>
    public static long CpuMillis(int pid, int who)
    {
        if (pid < 0 || pid >= SlotCap)
            return 0;
        AccountEnsure();
        if (who == 1)
            return Table[MmOf(pid)].ChildTicks;
        if (who == 2)
            return Table[MmOf(pid)].LastWaitTicks;
        return Table[MmOf(pid)].CpuTicks;
    }

    /// <summary>A Linux struct rusage (144 bytes) at user address buf:
    /// ru_utime = ms, everything else 0. 0, or -1 (not writable).</summary>
    private static int PutRusage(long buf, long ms)
    {
        if (UserAccess.IsValidUserBufferForWrite(buf, 144) == 0)
            return -1;
        int i = 0;
        while (i < 144)
        {
            if (UserCopy.WriteU64ToUser(buf + i, 0) != UserCopy.OK)
                return -1;
            i = i + 8;
        }
        if (UserCopy.WriteU64ToUser(buf, ms / 1000) != UserCopy.OK
            || UserCopy.WriteU64ToUser(buf + 8, (ms % 1000) * 1000) != UserCopy.OK)
            return -1;
        return 0;
    }
}
