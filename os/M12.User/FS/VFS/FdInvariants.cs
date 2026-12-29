namespace M12.User;

public static partial class VFS
{
    // FD-lifetime checker: recounts every reference from scratch and
    // compares it with the counters the code maintains. Runs every
    // Scheduler invariant period and on demand (SYS_FD_INFO, FD_VERIFY).
    // Rules (printed as "FD INVARIANT r broken: id=.. have=.. counted=.."):
    //   1 OFD refcount != number of fd slots (any process) pointing at it
    //   2 an fd slot points at an invalid OFD index or a free OFD
    //   3 pipe readers != live OFDs on its read end
    //   4 pipe writers != live OFDs on its write end
    //   5 pipe slot "used" disagrees with its ends (used with no end open,
    //     or free while an OFD still points at it)
    //   6 inode refcount != live OFDs on it (FAT/RAM backends)
    //   7 an EMPTY or DEAD process still owns an fd slot
    //   8 a live OFD's ofdFile is out of range for its backend
    //   9 a file without a name (InoOrphan) that no OFD holds, or with links
    private static int[] fdvOfdRefs;
    private static int[] fdvReaders;
    private static int[] fdvWriters;
    private static int[] fdvInodeRefs;
    private static int fdvRuns;
    private static int fdvTotal;
    private static int fdvReports;

    public static int VerifyFds()
    {
        int flags = FsHw.SaveFlagsAndCli();
        fdvRuns = fdvRuns + 1;
        // the tables grow (OfdCap, PipeCap, InodeCap): the counters with them
        if (fdvOfdRefs.Length < OfdCap)
            fdvOfdRefs = new int[OfdCap];
        if (fdvReaders.Length < PipeCap)
        {
            fdvReaders = new int[PipeCap];
            fdvWriters = new int[PipeCap];
        }
        if (fdvInodeRefs.Length < InodeCap)
            fdvInodeRefs = new int[InodeCap];
        int bad = 0;
        int i = 0;
        while (i < OfdCap)
        {
            fdvOfdRefs[i] = 0; i = i + 1;
        }
        i = 0;
        while (i < PipeCap)
        {
            fdvReaders[i] = 0; fdvWriters[i] = 0; i = i + 1;
        }
        i = 0;
        while (i < InodeCap)
        {
            fdvInodeRefs[i] = 0; i = i + 1;
        }

        // fd slots -> OFDs
        int pid = 0;
        while (pid < Process.SLOT_LIMIT)
        {
            int st = Process.GetState(pid);
            // a thread's fd table IS its process's (FilesOf): counted once,
            // under the owner - not again per thread
            if (FilesOf(pid) != pid)
            {
                pid = pid + 1;
                continue;
            }
            int f = 0;
            while (f < FdCount(pid))
            {
                int ofd = FdAt(FdSlotIndex(pid, f));
                if (ofd >= 0)
                {
                    if (st == Process.STATE_EMPTY || st == Process.STATE_DEAD)
                        bad = bad + FdViolation(7, pid, f, st);
                    if (ofd >= OfdCap || OfdTable[ofd].ofdRefcount <= 0)
                        bad = bad + FdViolation(2, pid, f, ofd);
                    else
                        fdvOfdRefs[ofd] = fdvOfdRefs[ofd] + 1;
                }
                f = f + 1;
            }
            pid = pid + 1;
        }

        // OFDs -> refcounts, pipe ends, inodes
        i = 0;
        while (i < OfdCap)
        {
            int rc = OfdTable[i].ofdRefcount;
            if (rc != fdvOfdRefs[i])
                bad = bad + FdViolation(1, i, rc, fdvOfdRefs[i]);
            if (rc > 0)
            {
                int be = OfdTable[i].ofdBackend;
                int id = OfdTable[i].ofdFile;
                if (be == BACKEND_PIPE_R || be == BACKEND_PIPE_W)
                {
                    if (id < 0 || id >= PipeCap)
                        bad = bad + FdViolation(8, i, be, id);
                    else if (PipeTable[id].pipeUsed == 0)
                        bad = bad + FdViolation(5, id, 0, i);
                    else if (be == BACKEND_PIPE_R)
                        fdvReaders[id] = fdvReaders[id] + 1;
                    else
                        fdvWriters[id] = fdvWriters[id] + 1;
                }
                else if (be == BACKEND_TTY_S || be == BACKEND_TTY_M)
                {
                    // a terminal side: its slot must be in use (refs: TtyRefsOk)
                    if (id < 0 || id >= MAX_TTYS || ttyUsed[id] == 0)
                        bad = bad + FdViolation(8, i, be, id);
                }
                else if (be == BACKEND_DEV)
                {
                    if (id < DEV_NULL || id > DEV_FULL)
                        bad = bad + FdViolation(8, i, be, id);
                }
                else if (be == BACKEND_SOCK)
                {
                    // a socket fd: its slot is open (SocketManager.cs)
                    if (SockValid(id) == 0 || SockTable[id].Use != SU_OPEN)
                        bad = bad + FdViolation(8, i, be, id);
                }
                else
                {
                    if (id < 0 || id >= InodeCap)
                        bad = bad + FdViolation(8, i, be, id);
                    else
                        fdvInodeRefs[id] = fdvInodeRefs[id] + 1;
                }
            }
            i = i + 1;
        }
        i = 0;
        while (i < PipeCap)
        {
            if (PipeTable[i].pipeUsed != 0)
            {
                if (PipeTable[i].pipeReaders != fdvReaders[i])
                    bad = bad + FdViolation(3, i, PipeTable[i].pipeReaders, fdvReaders[i]);
                if (PipeTable[i].pipeWriters != fdvWriters[i])
                    bad = bad + FdViolation(4, i, PipeTable[i].pipeWriters, fdvWriters[i]);
                if (PipeTable[i].pipeReaders == 0 && PipeTable[i].pipeWriters == 0)
                    bad = bad + FdViolation(5, i, 1, 0);
            }
            i = i + 1;
        }
        i = 0;
        while (i < InodeCap)
        {
            if (InodeTable[i].InoUsed != 0 && InodeTable[i].InoRefcount != fdvInodeRefs[i])
                bad = bad + FdViolation(6, i, InodeTable[i].InoRefcount, fdvInodeRefs[i]);
            else if (InodeTable[i].InoUsed != 0 && InodeTable[i].InoOrphan != 0 && (fdvInodeRefs[i] == 0 || InodeTable[i].InoNlink != 0))
                bad = bad + FdViolation(9, i, InodeTable[i].InoNlink, fdvInodeRefs[i]);
            else if (InodeTable[i].InoUsed == 0 && fdvInodeRefs[i] != 0)
                bad = bad + FdViolation(6, i, -1, fdvInodeRefs[i]);
            i = i + 1;
        }

        fdvTotal = fdvTotal + bad;
        FsHw.RestoreFlags(flags);
        return bad;
    }

    // Called from VFS.Initialize with the rest of VFS's tables. (Static
    // fields are GC roots by slot ADDRESS - m12_gc_mark rereads them every
    // cycle - so allocating later would be safe too.)
    private static void InitFdVerify()
    {
        fdvOfdRefs = new int[OfdCap];
        fdvReaders = new int[PipeCap];
        fdvWriters = new int[PipeCap];
        fdvInodeRefs = new int[InodeCap];
        fdvRuns = 0;
        fdvTotal = 0;
        fdvReports = 0;
    }

    public static int FdVerifyRuns()
    {
        return fdvRuns;
    }

    public static int FdVerifyTotal()
    {
        return fdvTotal;
    }

    /// <summary>
    /// SYS_FD_INFO(fd, what) for the calling process - read-only
    /// introspection for tests: 0 OFD refcount of fd, 1 readers / 2 writers
    /// of fd's pipe, 3 fd's OFD index (equal for fds sharing one OFD);
    /// 4 run VerifyFds now, 5 violations since boot (fd ignored for 4/5).
    /// -1/EBADF for a closed fd, -1/EINVAL for a non-pipe fd with 1/2.
    /// </summary>
    public static int FdInfo(int fd, int what)
    {
        if (what == 4)
            return VerifyFds();
        if (what == 5)
            return fdvTotal;
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        if (what == 0)
            return OfdTable[ofd].ofdRefcount;
        if (what == 3)
            return ofd;
        int be = OfdTable[ofd].ofdBackend;
        int id = OfdTable[ofd].ofdFile;
        if ((be != BACKEND_PIPE_R && be != BACKEND_PIPE_W) || id < 0 || id >= PipeCap)
            return Capability.Fail(Capability.EINVAL);
        if (what == 1)
            return PipeTable[id].pipeReaders;
        if (what == 2)
            return PipeTable[id].pipeWriters;
        return Capability.Fail(Capability.EINVAL);
    }

    // Always returns 1; prints the first 16 violations since boot.
    private static int FdViolation(int rule, int id, int have, int counted)
    {
        if (fdvReports < 16)
        {
            fdvReports = fdvReports + 1;
            Console.Write("FD INVARIANT ");
            Console.Write(rule);
            Console.Write(" broken: id=");
            Console.Write(id);
            Console.Write(" have=");
            Console.Write(have);
            Console.Write(" counted=");
            Console.Write(counted);
            Console.WriteLine();
        }
        return 1;
    }
}
