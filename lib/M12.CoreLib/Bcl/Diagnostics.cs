// System.Diagnostics.Stopwatch and Debug (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.Diagnostics;

public class Stopwatch
{
    // the kernel's clock counts microseconds; a tick is 100 ns, as .NET's TimeSpan
    public static readonly long Frequency = 10000000;
    public static readonly bool IsHighResolution = true;

    private long before;
    private long from;
    private bool on;

    public static long GetTimestamp() { return M12.CoreLib.Threading.ThreadRuntime.ControlLong(M12.Abi.ThreadABI.TC_CLOCK, 0) * 10; }
    public static TimeSpan GetElapsedTime(long startingTimestamp) { return new TimeSpan(GetTimestamp() - startingTimestamp); }
    public static TimeSpan GetElapsedTime(long startingTimestamp, long endingTimestamp) { return new TimeSpan(endingTimestamp - startingTimestamp); }

    public static System.Diagnostics.Stopwatch StartNew()
    {
        System.Diagnostics.Stopwatch s = new System.Diagnostics.Stopwatch();
        s.Start();
        return s;
    }

    public void Start()
    {
        if (on)
            return;
        from = GetTimestamp();
        on = true;
    }

    public void Stop()
    {
        if (!on)
            return;
        before += GetTimestamp() - from;
        on = false;
    }

    public void Reset()
    {
        before = 0;
        on = false;
    }

    public void Restart()
    {
        before = 0;
        from = GetTimestamp();
        on = true;
    }

    public bool IsRunning { get { return on; } }
    public long ElapsedTicks { get { return on ? before + (GetTimestamp() - from) : before; } }
    public long ElapsedMilliseconds { get { return ElapsedTicks / 10000; } }
    public TimeSpan Elapsed { get { return new TimeSpan(ElapsedTicks); } }
    public override string ToString() { return Elapsed.ToString(); }
}
