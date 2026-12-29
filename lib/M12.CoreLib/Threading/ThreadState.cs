namespace M12.CoreLib.Threading;

/// <summary>System.Threading.ThreadState, .NET's values (Magnos uses Running,
/// Background, Unstarted, Stopped and WaitSleepJoin).</summary>
[System.Flags]
public enum ThreadState
{
    Running = 0,
    StopRequested = 1,
    SuspendRequested = 2,
    Background = 4,
    Unstarted = 8,
    Stopped = 16,
    WaitSleepJoin = 32,
    Suspended = 64,
    AbortRequested = 128,
    Aborted = 256,
}
