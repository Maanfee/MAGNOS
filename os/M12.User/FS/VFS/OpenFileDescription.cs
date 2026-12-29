namespace M12.User;

public static partial class VFS
{
    // Owns OfdTable: the system-wide pool of open file descriptions (POSIX
    // OFDs) - position, flags, backend, mount. Invariant: ofdRefcount counts
    // the fd slots (any process) pointing at it; ReleaseOfd frees it, and
    // drops its inode/pipe-end reference, only when that reaches 0.

    // real per-process fd table: an OfdRecord is POSIX's "open file
    // description" - the shared state behind one or more per-process fd
    // numbers. ofdPos/ofdFlags/ofdBackend are exactly the old FdRecord's
    // fields (unchanged meaning); ofdRefcount is new - it counts how many
    // per-process fd slots (ProcessFd entries, across any process)
    // currently point at this OFD, so Dup2() and fd-inheritance
    // (SetPendingShare/ApplyPendingShare) can make two fd numbers share one
    // offset instead of copying it once, and so the OFD is only actually
    // released (backend cleanup + slot freed) when the last such fd closes.
    // There is deliberately no ownership field here (no more fdPid) -
    // ownership is now structural: the only way to reach an OFD is through
    // ProcessFd, and a process can only ever look up its OWN row of that
    // table (see OfdOf()/CurOfd()), so a stale/guessed fd number can never
    // resolve to another process's OFD the way a guessed global fd index
    // used to.
    //
    // Real Inode layer: ofdFile's meaning now depends on ofdBackend.
    // For BACKEND_PIPE_R/BACKEND_PIPE_W it is still directly a PipeTable
    // slot index (pipes have no inode - same as real Unix, where a pipe is
    // its own kind of object, not file-backed). For BACKEND_FAT/BACKEND_RAM
    // it is now an index into InodeTable, NOT the raw backend key (FAT
    // cluster / RamFS slot) directly - that real key now lives in
    // InodeTable[ofdFile].InoKey. ofdSize is GONE: it used to be a private
    // per-OFD cache of the file's size, which meant two independent Open()
    // calls on the SAME file each kept their OWN stale copy - a write
    // through one fd that grew the file was invisible to Fstat/Lseek on the
    // other. InodeTable[ofdFile].InoSize is now the single canonical size,
    // shared (and refcounted - see AcquireInode/ReleaseInode) by every fd
    // that points at the same underlying file, fixing that staleness class
    // of bug instead of just re-hosting it under a new name.
    private struct OfdRecord
    {
        public int ofdFile;
        // File offsets/sizes -> long: a fd's byte position
        // can legitimately exceed 2GiB on a real FAT32 file now that InoSize
        // itself does (see InodeRecord.InoSize's comment) - widened so
        // Read/Write/Lseek's own position math (ofdPos + n, SEEK_END's
        // size+offset, ...) doesn't silently wrap/misbehave past that point.
        public long ofdPos;
        public int ofdFlags;
        public int ofdBackend;
        public int ofdRefcount;
        /// <summary>Mount table index this OFD was opened through (-1 = pipe/unknown).
        /// Used by Unmount busy-check.</summary>
        public int ofdMount;
        public nint ofdDirPath;   // a directory's absolute path (DIRPATH_MAX bytes, LinuxFile.cs), 0 = none
    }

    // Two layers: OfdTable (the shared open-file-description pool, grown on
    // demand - OfdCap, OFD_LIMIT) and the per-process fd rows
    // (FileDescriptorTable.cs), whose slots hold an OfdTable index or -1.
    private static OfdRecord[] OfdTable;
    private static int ofdHint;                 // where the next search for a free one starts

    private static int AllocOfd()
    {
        int n = 0;
        while (n < 2)
        {
            int k = 0;
            while (k < OfdCap)
            {
                int i = ofdHint + k;
                if (i >= OfdCap)
                    i = i - OfdCap;
                if (OfdTable[i].ofdRefcount == 0)
                {
                    // reserve immediately so a second AllocOfd cannot get the same slot
                    OfdTable[i].ofdRefcount = 1;
                    OfdTable[i].ofdFile = 0;
                    OfdTable[i].ofdMount = -1;
                    ofdHint = i + 1;
                    if (ofdHint >= OfdCap)
                        ofdHint = 0;
                    return i;
                }
                k = k + 1;
            }
            if (GrowOfds() == 0)
                return -1;                      // OFD_LIMIT or no memory: ENFILE
            n = n + 1;
        }
        return -1;
    }

    // every OFD is taken: twice as many (at most OFD_LIMIT); 1 = grown
    private static int GrowOfds()
    {
        if (OfdCap >= OFD_LIMIT)
            return 0;
        int cap = OfdCap * 2;
        if (cap > OFD_LIMIT)
            cap = OFD_LIMIT;
        OfdRecord[] t = new OfdRecord[cap];
        if (t == null)
            return 0;
        int i = 0;
        while (i < cap)
        {
            if (i < OfdCap)
            {
                t[i].ofdFile = OfdTable[i].ofdFile;
                t[i].ofdPos = OfdTable[i].ofdPos;
                t[i].ofdFlags = OfdTable[i].ofdFlags;
                t[i].ofdBackend = OfdTable[i].ofdBackend;
                t[i].ofdRefcount = OfdTable[i].ofdRefcount;
                t[i].ofdMount = OfdTable[i].ofdMount;
                t[i].ofdDirPath = OfdTable[i].ofdDirPath;
            }
            else
            {
                t[i].ofdFile = -1;
                t[i].ofdMount = -1;
            }
            i = i + 1;
        }
        ofdHint = OfdCap;                       // the first new one
        OfdTable = t;
        OfdCap = cap;
        return 1;
    }


    /// <summary>Drop one reference to ofd; once the last one is gone,
    /// releases backend-specific resources (pipe reader/writer accounting +
    /// wake) and frees the OFD slot - mirrors the per-close cleanup every
    /// fd-closing path in this file used to duplicate inline.</summary>
    private static void ReleaseOfd(int ofd)
    {
        if (ofd < 0 || ofd >= OfdCap)
            return;
        OfdTable[ofd].ofdRefcount = OfdTable[ofd].ofdRefcount - 1;
        if (OfdTable[ofd].ofdRefcount > 0)
            return;

        int be = OfdTable[ofd].ofdBackend;
        int id = OfdTable[ofd].ofdFile;
        if (be == BACKEND_PIPE_R && id >= 0 && id < PipeCap)
        {
            if (PipeTable[id].pipeReaders > 0)
                PipeTable[id].pipeReaders = PipeTable[id].pipeReaders - 1;
            // last reader gone: EPIPE for any writer blocked on space -
            // complete every queued writer directly with EPIPE.
            if (PipeTable[id].pipeReaders == 0)
                CompletePipeWriteWaiters(id, 1);
            if (PipeTable[id].pipeReaders == 0 && PipeTable[id].pipeWriters == 0)
                PipeTable[id].pipeUsed = 0;
        }
        if (be == BACKEND_PIPE_W && id >= 0 && id < PipeCap)
        {
            if (PipeTable[id].pipeWriters > 0)
                PipeTable[id].pipeWriters = PipeTable[id].pipeWriters - 1;
            // last writer gone: EOF for any reader blocked on empty pipe -
            // complete every queued reader directly with EOF (0).
            if (PipeTable[id].pipeWriters == 0)
                CompletePipeReadWaiters(id, 1);
            if (PipeTable[id].pipeReaders == 0 && PipeTable[id].pipeWriters == 0)
                PipeTable[id].pipeUsed = 0;
        }
        // Real Inode layer: `id` here is an InodeTable index for
        // these two backends (see OfdRecord's own doc comment) - drop this
        // OFD's reference to it. The inode SLOT itself is deliberately not
        // freed (see ReleaseInode/InodeRecord's doc comments).
        if ((IsFatBe(be) != 0 || be == BACKEND_RAM) && id >= 0 && id < InodeCap)
            ReleaseInode(id);
        if (be == BACKEND_TTY_S || be == BACKEND_TTY_M)
            TtyRelease(be, id);
        if (be == BACKEND_SOCK)
            SockRelease(id);

        DirPathFree(ofd);
        OfdTable[ofd].ofdFile = -1;
        OfdTable[ofd].ofdPos = 0;
        OfdTable[ofd].ofdFlags = 0;
        OfdTable[ofd].ofdBackend = 0;
        OfdTable[ofd].ofdRefcount = 0;
        OfdTable[ofd].ofdMount = -1;
    }
}
