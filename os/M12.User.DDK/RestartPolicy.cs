namespace M12.User.DDK;

/// <summary>
/// When a program that ended is started again. The first failure: at once; the
/// next ones after 1 and 4 s; the fourth in a row: given up. A program that ran
/// for a minute begins with a clean count, so one that dies once a week is
/// never given up. A critical one (the screen, the keyboard, the shell) never
/// is: it goes on with 4 s. Times are those of the running-time clock: a machine
/// that stood still uses none of it up.
/// </summary>
public sealed class RestartPolicy
{
    public const long CleanMs = 60000;
    public const int GiveUp = -1;
    public const int MaxFailures = 4;
    private const int LongestMs = 4000;

    public readonly bool Critical;
    private int failures;                    // in a row

    public RestartPolicy(bool critical)
    {
        Critical = critical;
    }

    public int Failures { get { return failures; } }

    /// <summary>It ended after ranMs: how long until the next start, or GiveUp.</summary>
    public int Failed(long ranMs)
    {
        if (ranMs >= CleanMs)
            failures = 0;
        if (failures < MaxFailures)
            failures++;
        if (failures == 1)
            return 0;
        if (failures == 2)
            return 1000;
        if (failures < MaxFailures || Critical)
            return LongestMs;
        return GiveUp;
    }
}
