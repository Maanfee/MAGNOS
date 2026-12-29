namespace M12.Kernel;

/// <summary>
/// The real-time interval timer of a process (ITIMER_REAL: LAL alarm,
/// setitimer, getitimer): checked on every timer tick (1 ms), it raises
/// SIGALRM when due - to the process (one of its threads that does not block
/// it), pending until it resumes (TimerRaise) - and re-arms itself with its
/// interval. One timer per process,
/// kept by exec, cleared at reap (a new process in the slot starts without
/// one; a fork child gets none, as POSIX says).
/// </summary>
public static partial class Process
{
    private static int alarmsArmed;

    private static void TimerEnsure()
    {
        if (Table != null)
            return;
    }

    /// <summary>SysTimer.RunDue: the due timers raise SIGALRM; the earliest
    /// timer left (Clock ms), 0 none.</summary>
    public static long TimerTick()
    {
        if (alarmsArmed == 0 || Table == null)
            return 0;
        long now = Clock.NowMs();
        long first = 0;
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].AlarmEnd != 0 && now >= Table[p].AlarmEnd)
            {
                if (Table[p].AlarmInterval > 0)
                    Table[p].AlarmEnd = now + Table[p].AlarmInterval;
                else
                {
                    Table[p].AlarmEnd = 0;
                    alarmsArmed = alarmsArmed - 1;
                }
                TimerRaise(p);
            }
            if (Table[p].AlarmEnd != 0 && (first == 0 || Table[p].AlarmEnd < first))
                first = Table[p].AlarmEnd;
            p = p + 1;
        }
        return first;
    }

    // In the timer interrupt: never the kill path of kill() (it may end the
    // current process right here). SIGALRM only goes pending - as
    // RaiseSignal does - and a blocked target is woken with EINTR; the
    // handler or the default action (the end of the process) happens when
    // it resumes (SwitchTo -> CheckPendingSignal -> DeliverPending).
    private static void TimerRaise(int p)
    {
        int sig = M12.Abi.SyscallABI.SIGALRM;
        int st = Table[p].State;
        if (st == STATE_EMPTY || st == STATE_DEAD)
            return;
        long h = Signal.GetHandler(p, sig);
        if (h == Signal.SIG_IGN || (p == INIT_PID && h == Signal.SIG_DFL))
            return;
        int t = p;
        if (Table != null && GroupSizeOf(p) > 1)
        {
            t = ProcessTarget(p, sig);
            if (t < 0)
            {
                Signal.MarkPendingFromIrq(p, sig, 0);   // all block it: the process's
                return;
            }
        }
        Signal.MarkPendingFromIrq(t, sig, 1);
        if (Signal.IsBlocked(t, sig) == 0 && Table[t].State == STATE_BLOCKED)
            InterruptWait(t);
    }

    /// <summary>ms left before pid's timer fires (0 = disarmed).</summary>
    private static long TimerLeft(int pid)
    {
        TimerEnsure();
        int o = MmOf(pid);
        if (Table[o].AlarmEnd == 0)
            return 0;
        long left = Table[o].AlarmEnd - Clock.NowMs();
        if (left < 1)
            left = 1;                            // due this very tick: still armed
        return left;
    }

    private static long TimerInterval(int pid)
    {
        TimerEnsure();
        return Table[MmOf(pid)].AlarmInterval;
    }

    /// <summary>pid's timer fires in ms (0 = disarm), then every interval ms.</summary>
    private static void TimerSet(int pid, long ms, long interval)
    {
        TimerEnsure();
        int o = MmOf(pid);
        if (Table[o].AlarmEnd != 0)
            alarmsArmed = alarmsArmed - 1;
        Table[o].AlarmEnd = 0;
        Table[o].AlarmInterval = 0;
        if (ms <= 0)
            return;
        Table[o].AlarmEnd = Clock.NowMs() + ms;
        Table[o].AlarmInterval = interval;
        alarmsArmed = alarmsArmed + 1;
        SysTimer.Note(Table[o].AlarmEnd * 1000);
    }

    /// <summary>Reap: the slot's timer is gone.</summary>
    private static void TimerReset(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return;
        if (Table[pid].AlarmEnd != 0)
            alarmsArmed = alarmsArmed - 1;
        Table[pid].AlarmEnd = 0;
        Table[pid].AlarmInterval = 0;
    }
}
