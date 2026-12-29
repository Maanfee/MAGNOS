namespace M12.User;

/// <summary>
/// VFS: open/read/write/close.
/// When FAT32 is ready, paths go to disk; otherwise tiny RamFS fallback.
/// </summary>
public static partial class VFS
{
    // VFS is one static class split across VFS/*.cs by the state each file
    // owns. This file: public constants, the VFS lock (every public VFS
    // operation holds VfsLock for its whole duration), Initialize, the two
    // backend objects, and the kernel path-scratch buffers. A file may read
    // another file's pool, but should change it only through that file's
    // helpers - `partial` does not enforce this, the file headers state it.

    // Per-process fd table: FD_LIMIT is the per-process fd ceiling (fd
    // numbers are meaningful only within their owning process's own row -
    // FileDescriptorTable.cs, grown on demand), not a system-wide cap. The OFD table is the
    // separate, shared pool of actual open-file state (POSIX's "open file
    // description") that multiple per-process fd slots - across different
    // processes, or the same process after Dup2 - can point at together.
    // Open file descriptions: no fixed pool - OfdCap entries, doubled when
    // every one is taken (GrowOfds), up to OFD_LIMIT (ENFILE past it).
    public const int OFD_LIMIT = 16384;
    private static int OfdCap;

    public const int O_RDONLY = M12.Abi.SyscallABI.O_RDONLY;
    public const int O_WRONLY = M12.Abi.SyscallABI.O_WRONLY;
    public const int O_RDWR = M12.Abi.SyscallABI.O_RDWR;
    public const int O_CREAT = M12.Abi.SyscallABI.O_CREAT;
    public const int O_TRUNC = M12.Abi.SyscallABI.O_TRUNC;
    public const int O_APPEND = M12.Abi.SyscallABI.O_APPEND;
    public const int O_DIRECTORY = M12.Abi.SyscallABI.O_DIRECTORY;

    // Unix permission bits (VFS-level; backends like FAT store via side table)
    public const int S_IFREG = 0x8000;
    public const int S_IFDIR = 0x4000;
    public const int S_IRUSR = 0x100;
    public const int S_IWUSR = 0x80;
    public const int S_IXUSR = 0x40;
    public const int S_IRGRP = 0x20;
    public const int S_IWGRP = 0x10;
    public const int S_IXGRP = 0x8;
    public const int S_IROTH = 0x4;
    public const int S_IWOTH = 0x2;
    public const int S_IXOTH = 0x1;
    public const int MODE_FILE = 0x81A4; // S_IFREG|0644
    public const int MODE_DIR = 0x41ED; // S_IFDIR|0755
    // 256: a slot stays with every file opened since
    // boot until it is unlinked, and a mapped one (InoMapped) is never
    // evicted - `test cmap` maps 80 files (AcquireInode evicts the rest)
    // Inodes: a cache of InodeCap records (unreferenced ones are evicted when
    // it is full); doubled when every one is held (GrowInodes), up to
    // INODE_LIMIT.
    public const int INODE_LIMIT = 16384;
    private static int InodeCap;
    // The dentry cache: DenCap entries, 128 to start, doubled when full up to
    // DENTRY_LIMIT (only a full table at the limit is purged, as the fixed 128
    // always was); looked up through a (parent, name) hash (DentryCache.cs).
    public const int DENTRY_LIMIT = 8192;
    private static int DenCap;
    public const int MAX_MOUNTS = 4;
    public const int MAX_SUPER = 4;

    // ---- VFS memory model (fixed pools + a few frames) ----
    // Managed tables (GC/heap of the AOT image, sized once in Initialize):
    //   OfdTable[OfdCap], the fd rows (fdRows), PipeTable - grown on demand,
    //   InodeTable[InodeCap], DentryTable[DenCap], DenNames,
    //   MountTable, SuperBlocks, MntPaths.
    // Physical frames (FsMem.AllocFrame, identity-mapped):
    //   PipeRecord.pipeBuf -> each pipe's ring buffer (one frame a pipe)
    //   pathScratchPhys -> kernel C-string scratch (not user stack)
    //   RamFS nameBase/dataBase -> file name table + payload pages
    //   FAT32 sectorBuf -> one sector bounce buffer
    // Reclaim: MaybeFreeInode (nlink=0 & refcount=0); PurgeDentryCache on
    // unmount or when AllocDentry hits DenCap.
    public const int MNT_PATH_LEN = 32;
    public const int DNAME_LEN = 12; // component name storage (8.3 + slack)
    public const int SEEK_SET = 0;
    public const int SEEK_CUR = 1;
    public const int SEEK_END = 2;
    // Kernel path-scratch frame (identity-mapped). Replaces borrowing the
    // caller's user stack for temporary C strings (mount-relative paths).
    // Layout: 4 slots x 128 bytes = 512 bytes at the start of the frame.
    private static long pathScratchPhys;
    private const int PATH_SCRATCH_SLOT = 128;
    private const int PATH_SCRATCH_SLOTS = 4;

    // WaitQueue refactor: the per-pipe read/write waiter lists that
    // used to live here as their own flat PipeCap*MAX_PROCESSES arrays
    // (see the old "multi-waiter pipe fix" comment this replaces - a
    // second simultaneous waiter on the same pipe end, e.g. two processes
    // sharing it via dup2/inherit, used to silently overwrite the first on
    // a single pid field) are now WaitQueue.PIPE_READ_BASE/PIPE_WRITE_BASE
    // + slot - one queue per pipe per direction, on the same shared
    // backing storage every other blocking mechanism in the kernel now
    // uses.  (continuation redesign): wake is no longer a blind
    // WakeAll - CompletePipeReadWaiters/CompletePipeWriteWaiters walk the
    // queue in FIFO order (Count/MemberAt(queue,0)) and complete each
    // waiter directly, leaving anyone the event can't satisfy yet still
    // queued, instead of waking everyone to re-race. The single-byte
    // WriteFdChar path shares the SAME write-waiter queue as bulk
    // PipeWrite: both wait on "space available in this pipe slot" and are
    // woken by the same event (a reader consuming bytes) - see
    // pendingPipeWriteIsChar above for how completion tells them apart.
    public const int BACKEND_RAM = 0;
    public const int BACKEND_FAT = 1;
    public const int BACKEND_PIPE_R = 2;
    public const int BACKEND_PIPE_W = 3;
    /// <summary>The secondary FAT volumes (FatClient volumes 1 and 2: the AHCI
    /// disks' at /SATA, the NVMe disk's at /NVME - Volumes): their own
    /// identities - a cluster names a file of one volume only.</summary>
    public const int BACKEND_FATS = 8;
    public const int BACKEND_FATN = 9;

    // IFileSystem: one shared instance per backend, created once here
    // rather than per-call - both are stateless adapters (see FS/IFileSystem.cs),
    // so there's nothing per-fd to keep in them; Read()/Write() just pick
    // which one to call through fdBackend, same as before, but via a real
    // interface call instead of inline per-backend code.
    private static IFileSystem RamBackend;
    private static IFileSystem FatBackend;

    private static int VfsLock()
    {
        return FsHw.SaveFlagsAndCli();
    }

    private static void VfsUnlock(int flags)
    {
        FsHw.RestoreFlags(flags);
    }

    public static void Initialize()
    {
        FatClient.OnRemount = PurgeDentriesAfterRemount;
        FatClient.OnMounted = OrphansAfterMount;
        FatClient.PathVol = FatVolOfPath;
        RamClient.OnRestart = RamRestarted;
        RamClient.Initialize();
        OfdCap = 32;
        InodeCap = 256;
        PipeCap = 16;
        OfdTable = new OfdRecord[OfdCap];
        fdRows = new FdRow[Process.SLOT_LIMIT];
        PipeTable = new PipeRecord[PipeCap];
        InodeTable = new InodeRecord[InodeCap];
        DenCap = 128;
        DentryTable = new DentryRecord[DenCap];
        DenNames = new int[DenCap * DNAME_LEN];
        DenIndexInit();
        lastDentry = 0;
        SuperBlocks = new SuperBlock[MAX_SUPER];
        MountTable = new MountRecord[MAX_MOUNTS];
        MntPaths = new int[MAX_MOUNTS * MNT_PATH_LEN];
        RootMount = 0;
        nextSbId = 1;
        nextInoNumber = 1;
        RamBackend = new RamProxy();
        FatBackend = new FatFsBackend();
        InitFdVerify();
        TtyInit();
        pathScratchPhys = FsMem.AllocFrame();
        if (pathScratchPhys != 0)
            FsMem.ZeroPage(pathScratchPhys);
        pendingShareSrc = -1;
        pendingShareOwner = -1;
        inheritFd = new int[Process.SLOT_LIMIT];   // indexed by pid
        pendingPipeReadSlot = new int[Process.SLOT_LIMIT];
        pendingPipeReadBuf = new long[Process.SLOT_LIMIT];
        pendingPipeReadLen = new int[Process.SLOT_LIMIT];
        pendingPipeWriteSlot = new int[Process.SLOT_LIMIT];
        pendingPipeWriteBuf = new long[Process.SLOT_LIMIT];
        pendingPipeWriteDone = new int[Process.SLOT_LIMIT];
        pendingPipeWriteLen = new int[Process.SLOT_LIMIT];
        pendingPipeWriteCharSlot = new int[Process.SLOT_LIMIT];
        pendingPipeWriteCharVal = new int[Process.SLOT_LIMIT];
        pendingPipeWriteIsChar = new int[Process.SLOT_LIMIT];
        int ii = 0;
        while (ii < Process.SLOT_LIMIT)           // every slot: was the first 16 only
        {
            inheritFd[ii] = -1;
            ii = ii + 1;
        }
        int pp = 0;
        while (pp < Process.SLOT_LIMIT)
        {
            pendingPipeReadSlot[pp] = -1;
            pendingPipeWriteSlot[pp] = -1;
            pendingPipeWriteCharSlot[pp] = -1;
            pp = pp + 1;
        }
        int pi = 0;
        while (pi < PipeCap)
        {
            PipeTable[pi].pipeUsed = 0;
            PipeTable[pi].pipeHead = 0;
            PipeTable[pi].pipeTail = 0;
            PipeTable[pi].pipeCount = 0;
            PipeTable[pi].pipeReaders = 0;
            PipeTable[pi].pipeWriters = 0;
            WaitQueue.Reset(WaitQueue.PIPE_READ_BASE + pi);
            WaitQueue.Reset(WaitQueue.PIPE_WRITE_BASE + pi);
            pi = pi + 1;
        }

        int i = 0;
        int mi = 0;
        while (mi < InodeCap)
        {
            InodeTable[mi].InoUsed = 0;
            InodeTable[mi].InoBackend = 0;
            InodeTable[mi].InoKey = 0;
            InodeTable[mi].InoSize = 0;
            InodeTable[mi].InoMode = 0;
            InodeTable[mi].InoUid = 0;
            InodeTable[mi].InoRefcount = 0;
            InodeTable[mi].InoNumber = 0;
            InodeTable[mi].InoNlink = 0;
            mi = mi + 1;
        }

        int di = 0;
        while (di < DenCap)
        {
            DentryTable[di].DenUsed = 0;
            DentryTable[di].DenParent = 0;
            DentryTable[di].DenInode = -1;
            DentryTable[di].DenRefcount = 0;
            DentryTable[di].DenIsDir = 0;
            int ni = 0;
            while (ni < DNAME_LEN)
            {
                DenNames[di * DNAME_LEN + ni] = 0;
                ni = ni + 1;
            }
            di = di + 1;
        }
        // Root dentry slot 0
        DentryTable[0].DenUsed = 1;
        DentryTable[0].DenParent = 0;
        DentryTable[0].DenInode = -1;
        DentryTable[0].DenRefcount = 1;
        DentryTable[0].DenIsDir = 1;

        // One SuperBlock + the root mount
        int si = 0;
        while (si < MAX_SUPER)
        {
            SuperBlocks[si].SbUsed = 0;
            SuperBlocks[si].SbBackend = 0;
            SuperBlocks[si].SbRootKey = 0;
            SuperBlocks[si].SbId = 0;
            si = si + 1;
        }
        int mi2 = 0;
        while (mi2 < MAX_MOUNTS)
        {
            MountTable[mi2].MntUsed = 0;
            MountTable[mi2].MntSb = 0;
            MountTable[mi2].MntPathLen = 0;
            int mpi = 0;
            while (mpi < MNT_PATH_LEN)
            {
                MntPaths[mi2 * MNT_PATH_LEN + mpi] = 0;
                mpi = mpi + 1;
            }
            mi2 = mi2 + 1;
        }
        // Prefer FAT as root when volume is ready; else RamFS
        SuperBlocks[0].SbUsed = 1;
        SuperBlocks[0].SbId = nextSbId;
        nextSbId = nextSbId + 1;
        if (FatClient.IsReady() != 0)
        {
            SuperBlocks[0].SbBackend = BACKEND_FAT;
            SuperBlocks[0].SbRootKey = 2; // typical FAT root cluster; driver uses own rootClus
        }
        else
        {
            SuperBlocks[0].SbBackend = BACKEND_RAM;
            SuperBlocks[0].SbRootKey = 0;
        }
        MountTable[0].MntUsed = 1;
        MountTable[0].MntSb = 0;
        MountTable[0].MntPathLen = 0; // "/"
        RootMount = 0;

        // Second mount: RamFS at /TMP (longest prefix wins over /)
        SuperBlocks[1].SbUsed = 1;
        SuperBlocks[1].SbId = nextSbId;
        nextSbId = nextSbId + 1;
        SuperBlocks[1].SbBackend = BACKEND_RAM;
        SuperBlocks[1].SbRootKey = 0;
        MountTable[1].MntUsed = 1;
        MountTable[1].MntSb = 1;
        // path component "TMP" (no leading slash stored)
        MntPaths[1 * MNT_PATH_LEN + 0] = 84;  // T
        MntPaths[1 * MNT_PATH_LEN + 1] = 77;  // M
        MntPaths[1 * MNT_PATH_LEN + 2] = 80;  // P
        MountTable[1].MntPathLen = 3;
        while (i < OfdCap)
        {
            OfdTable[i].ofdFile = -1;
            OfdTable[i].ofdPos = 0;
            OfdTable[i].ofdFlags = 0;
            OfdTable[i].ofdBackend = 0;
            OfdTable[i].ofdRefcount = 0;
            OfdTable[i].ofdMount = -1;
            i = i + 1;
        }

        int freed = ReconcileOrphans();
        if (freed > 0)
            Console.WriteLine("Vfs: {0} deleted file(s) were still open at the last shutdown - freed", freed);
        Console.WriteLine("Vfs: ready");
    }

    private static void OrphansAfterMount()
    {
        ReconcileOrphans();
    }

    /// <summary>
    /// Kernel VA/phys for path-scratch slot 0 (mount-relative strings).
    /// Returns 0 if the scratch frame was not allocated. Prefer this over
    /// the old user-stack borrow (which could fault or collide with the
    /// app's own stack use mid-syscall).
    /// </summary>
    private static nint PathScratch()
    {
        return PathScratchSlot(0);
    }

    // 1 if p is in this server's path scratch (PathScratchSlot)
    private static int IsScratchPath(nint p)
    {
        if (pathScratchPhys == 0 || p < pathScratchPhys)
            return 0;
        return p < pathScratchPhys + PATH_SCRATCH_SLOTS * PATH_SCRATCH_SLOT ? 1 : 0;
    }

    private static nint PathScratchSlot(int slot)
    {
        if (pathScratchPhys == 0)
            return 0;
        if (slot < 0 || slot >= PATH_SCRATCH_SLOTS)
            return 0;
        return (nint)(pathScratchPhys + (long)slot * PATH_SCRATCH_SLOT);
    }

    private static void PutPathByte(nint addr, int b)
    {
        nint al = addr & -4;
        int sh = (int)(addr & 3) * 8;
        int w = FsMem.ReadU32(al);
        w = (w & ~(255 << sh)) | ((b & 255) << sh);
        FsMem.WriteU32(al, w);
    }

    /// <summary>
    /// Copy pathPtr[0..endLen) into dest as a C string (for intermediate resolves).
    /// </summary>
    private static int CopyPathPrefix(nint dest, nint pathPtr, int endLen)
    {
        int isKernelScratch = 0;
        if (pathScratchPhys != 0 && dest >= pathScratchPhys
            && dest + endLen + 1 <= pathScratchPhys + PATH_SCRATCH_SLOTS * PATH_SCRATCH_SLOT)
            isKernelScratch = 1;
        if (isKernelScratch == 0 && UserAccess.IsValidUserBufferForWrite(dest, endLen + 1) == 0)
            return 0;
        int i = 0;
        while (i < endLen)
        {
            int b = UserCopy.PathByte(pathPtr + i);
            PutPathDestByte(dest + i, b, isKernelScratch);
            i = i + 1;
        }
        PutPathDestByte(dest + endLen, 0, isKernelScratch);
        return 1;
    }

    /// <summary>
    /// One byte of a path being built at dest: a kernel path-scratch
    /// address (isKernelScratch=1, plain kernel poke) or a user buffer the
    /// caller already validated ForWrite (through UserCopy). Every current
    /// caller passes a scratch slot; the user branch keeps the old
    /// contract of PathRelativeToMount/CopyPathPrefix intact.
    /// </summary>
    private static void PutPathDestByte(nint addr, int b, int isKernelScratch)
    {
        if (isKernelScratch != 0)
            PutPathByte(addr, b);
        else
            UserCopy.WriteU8ToUser(addr, b);
    }

    private static nint PathScratchDest()
    {
        return PathScratchSlot(1);
    }

}
