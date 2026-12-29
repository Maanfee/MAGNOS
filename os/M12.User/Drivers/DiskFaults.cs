namespace M12.User;

/// <summary>
/// The disk server's test hooks (SRV/AHCI.ELF),
/// driven through VFS by SYS_FAT_CRASH
/// (Protocol/DiskTestProtocol.cs: DiskTestOps, DiskTestClient):
///   - the simulated power cut (`test crashfs`): armed with n, the next n
///     sector writes reach the disk, then the "power is gone" - every later
///     write and flush is silently dropped and reported done (a dying
///     machine reports no errors either), so the disk is frozen exactly as a
///     real cut after the n-th write would leave it;
///   - injected I/O errors (`test fserr`): the k-th read (kind 0) or write /
///     flush (kind 1) from the arming fails once, without touching the disk;
///     the ones after it succeed again - a transient error the layers above
///     must report, never hide.
/// </summary>
public static class DiskFaults
{
    private static int cutArmed;
    private static int cutLeft;
    public static int CutWrites;         // writes that reached the disk since arming
    public static int PowerLost;
    private static int failIn0;          // reads until the failing one (0 = off)
    private static int failIn1;          // writes / flushes until the failing one
    public static int InjectedFailures;  // requests failed on purpose since boot

    public static void ArmPowerCut(int n)
    {
        cutArmed = 1;
        cutLeft = n;
        CutWrites = 0;
        PowerLost = 0;
    }

    public static void DisarmPowerCut()
    {
        cutArmed = 0;
        PowerLost = 0;
    }

    /// <summary>1 = drop this sector write (the power is gone).</summary>
    public static int CutGate()
    {
        if (cutArmed == 0)
            return 0;
        if (PowerLost != 0)
            return 1;
        if (cutLeft <= 0)
        {
            PowerLost = 1;
            return 1;
        }
        cutLeft = cutLeft - 1;
        CutWrites = CutWrites + 1;
        return 0;
    }

    /// <summary>1 = a flush is dropped (reported done): the power is gone.</summary>
    public static int FlushDropped()
    {
        if (cutArmed != 0 && PowerLost != 0)
            return 1;
        return 0;
    }

    public static void ArmFailure(int kind, int k)
    {
        if (kind == 0)
            failIn0 = k;
        else
            failIn1 = k;
    }

    /// <summary>0 = the failures so far; 1 / 2 = the writes / reads left
    /// before the armed one.</summary>
    public static int FailureState(int k)
    {
        if (k == 1)
            return failIn1;
        if (k == 2)
            return failIn0;
        return InjectedFailures;
    }

    /// <summary>1 = this request (kind 0 read, 1 write / flush) fails: it is
    /// the k-th of its kind since the arming.</summary>
    public static int Injected(int kind)
    {
        int left = kind == 0 ? failIn0 : failIn1;
        if (left <= 0)
            return 0;
        left = left - 1;
        if (kind == 0)
            failIn0 = left;
        else
            failIn1 = left;
        if (left != 0)
            return 0;
        InjectedFailures = InjectedFailures + 1;
        return 1;
    }
}
