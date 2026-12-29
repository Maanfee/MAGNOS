namespace M12.User;

/// <summary>
/// The memory devices /DEV/NULL, /DEV/ZERO and /DEV/FULL: an fd backend of
/// their own (BACKEND_DEV, ofdFile = DEV_NULL / DEV_ZERO / DEV_FULL), opened
/// by name like the terminals - no directory entry on disk, nothing to
/// store. Linux semantics:
///   null - read: EOF (0); write: everything accepted.
///   zero - read: zeros (the whole request); write: accepted.
///   full - read: zeros; write: ENOSPC.
/// Seeking any of them succeeds and stays at 0; fstat is a character
/// device of size 0.
/// </summary>
public static partial class VFS
{
    public const int BACKEND_DEV = 6;
    public const int DEV_NULL = 0;
    public const int DEV_ZERO = 1;
    public const int DEV_FULL = 2;
    private static long devZeroPage;

    /// <summary>Open() of a memory device, or -2 if path is not one.</summary>
    public static int DevOpenPath(nint path, int flags)
    {
        int dev = -1;
        if (PathIs(path, "DEV/NULL") != 0)
            dev = DEV_NULL;
        else if (PathIs(path, "DEV/ZERO") != 0)
            dev = DEV_ZERO;
        else if (PathIs(path, "DEV/FULL") != 0)
            dev = DEV_FULL;
        if (dev < 0)
            return -2;
        if ((flags & O_DIRECTORY) != 0)
            return Capability.Fail(Capability.ENOTDIR);
        int pid = Process.GetCurrentId();
        int fd = AllocFdFor(pid);
        if (fd < 0)
            return Capability.Fail(Capability.ENOMEM);
        int ofd = OfdOf(pid, fd);
        OfdTable[ofd].ofdBackend = BACKEND_DEV;
        OfdTable[ofd].ofdFile = dev;
        OfdTable[ofd].ofdPos = 0;
        OfdTable[ofd].ofdFlags = flags & (O_WRONLY | O_RDWR);
        return fd;
    }

    /// <summary>1 if path names a memory device (stat, access).</summary>
    public static int DevIsPath(nint path)
    {
        if (PathIs(path, "DEV/NULL") != 0 || PathIs(path, "DEV/ZERO") != 0 || PathIs(path, "DEV/FULL") != 0)
            return 1;
        return 0;
    }

    private static int DevRead(int ofd, long bufPtr, int len)
    {
        if (OfdTable[ofd].ofdFile == DEV_NULL)
            return 0;
        if (devZeroPage == 0)
        {
            devZeroPage = FsMem.AllocFrame();
            if (devZeroPage == 0)
                return Capability.Fail(Capability.ENOMEM);
            FsMem.ZeroPage(devZeroPage);
        }
        int done = 0;
        while (done < len)
        {
            int n = len - done;
            if (n > 4096)
                n = 4096;
            if (UserCopy.CopyToUser(bufPtr + done, devZeroPage, n) != UserCopy.OK)
            {
                if (done > 0)
                    return done;
                return Capability.Fail(Capability.EFAULT);
            }
            done = done + n;
        }
        return done;
    }

    private static int DevWrite(int ofd, int len)
    {
        if (OfdTable[ofd].ofdFile == DEV_FULL)
            return Capability.Fail(Capability.ENOSPC);
        return len;
    }
}
