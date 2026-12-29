namespace M12.User.DDK;

public enum DriverState
{
    /// <summary>Listed, nothing started for it.</summary>
    Unbound,
    /// <summary>The process runs and has not said it is ready.</summary>
    Starting,
    Running,
    /// <summary>It ended; the next start is due at DriverLife.DueAt.</summary>
    Waiting,
    /// <summary>Given up.</summary>
    Failed,
    /// <summary>Ended on request, or its work was done.</summary>
    Stopped,
}

/// <summary>What the end of a driver's process says to the manager: its exit
/// code. Any other code, and 128 + a signal, is a crash.</summary>
public static class DriverExit
{
    public const int Done = 0;
    /// <summary>Its hardware needs a new start: at once, and no failure.</summary>
    public const int Reset = 3;
    /// <summary>It cannot drive this hardware, and that will not change.</summary>
    public const int NotSupported = 4;
    /// <summary>The hardware failed: tried again, as after a crash.</summary>
    public const int Hardware = 5;
}

/// <summary>What the manager has to do now (DriverLife.Next).</summary>
public enum DriverAction
{
    None,
    /// <summary>Start the process, then call Started (or StartFailed).</summary>
    Start,
    /// <summary>It was not ready in time: end it. Its exit brings the next start.</summary>
    Kill,
}

/// <summary>
/// The life of one device's driver, or of a program that is watched like one:
/// its state, and what has to be done when. It decides and does nothing itself -
/// no system call, the time comes in as an argument - so all of it runs in the
/// host tests. The manager starts and ends processes as it says, and tells it
/// what happened.
/// </summary>
public sealed class DriverLife
{
    private readonly RestartPolicy policy;
    private readonly int startMs;
    private long startedAt;
    private bool stopping;                   // Stop was called: its exit is no failure
    private bool killed;                     // Next said Kill for this start

    /// <summary>startMs: how long a start may take until Ready.</summary>
    public DriverLife(bool critical, int startMs)
    {
        policy = new RestartPolicy(critical);
        this.startMs = startMs;
    }

    public DriverState State { get; private set; }

    /// <summary>All starts so far.</summary>
    public int Starts { get; private set; }

    /// <summary>When the next start is due (Waiting).</summary>
    public long DueAt { get; private set; }

    /// <summary>A driver was found for it: the first start is due now.</summary>
    public void Bind(long now)
    {
        if (State != DriverState.Unbound)
            return;
        State = DriverState.Waiting;
        DueAt = now;
    }

    /// <summary>What to do now.</summary>
    public DriverAction Next(long now)
    {
        if (State == DriverState.Waiting && now >= DueAt)
            return DriverAction.Start;
        if (State == DriverState.Starting && !killed && now - startedAt >= startMs)
        {
            killed = true;
            return DriverAction.Kill;
        }
        return DriverAction.None;
    }

    /// <summary>When Next will have something to do if nothing happens, or
    /// long.MaxValue: how long the manager may wait.</summary>
    public long NextAt()
    {
        if (State == DriverState.Waiting)
            return DueAt;
        if (State == DriverState.Starting && !killed)
            return startedAt + startMs;
        return long.MaxValue;
    }

    /// <summary>The process was started.</summary>
    public void Started(long now)
    {
        if (State != DriverState.Waiting)
            return;
        State = DriverState.Starting;
        startedAt = now;
        killed = false;
        Starts++;
    }

    /// <summary>There is no such program, or the kernel refused it.</summary>
    public void StartFailed()
    {
        if (State == DriverState.Waiting)
            State = DriverState.Failed;
    }

    /// <summary>The process said it is ready (the caller checked that it was this
    /// one). Too late when it is being ended: false.</summary>
    public bool Ready()
    {
        if (State != DriverState.Starting || killed || stopping)
            return false;
        State = DriverState.Running;
        return true;
    }

    /// <summary>Ends it for good. True: a process runs, end it - Exited makes it
    /// Stopped. False: there was none, it is Stopped now.</summary>
    public bool Stop()
    {
        if (State == DriverState.Starting || State == DriverState.Running)
        {
            stopping = true;
            return true;
        }
        State = DriverState.Stopped;
        return false;
    }

    /// <summary>The process ended with this wait status (its exit code, or 128 +
    /// the signal).</summary>
    public void Exited(int status, long now)
    {
        if (State != DriverState.Starting && State != DriverState.Running)
            return;
        bool wasReady = State == DriverState.Running;
        if (stopping)
        {
            State = DriverState.Stopped;
            return;
        }
        if (!policy.Critical && status == DriverExit.Done)
        {
            State = DriverState.Stopped;
            return;
        }
        if (!policy.Critical && status == DriverExit.NotSupported)
        {
            State = DriverState.Failed;
            return;
        }
        // a reset of a driver that never was ready is a failure like any other:
        // it would start again without a pause, for ever
        int wait = 0;
        if (status != DriverExit.Reset || !wasReady)
            wait = policy.Failed(now - startedAt);
        if (wait == RestartPolicy.GiveUp)
        {
            State = DriverState.Failed;
            return;
        }
        State = DriverState.Waiting;
        DueAt = now + wait;
    }
}
