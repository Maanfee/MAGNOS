using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The kernel's half of the user-space file-system server (microkernel
/// split). ATA, the block layer, FAT32/RamFS and the whole VFS (fd tables,
/// open file descriptions, inodes, dentries, mounts, pipes) run in one user
/// process - os/M12.User/Servers/VfsServer.cs, loaded by the Magnos EFI loader as boot module 1 and started
/// here at boot. The kernel keeps none of that state. It only:
///
///   - forwards every file syscall to the server (FsForward): the caller
///     blocks (WAITREASON_FSCALL) in a per-pid request slot, paths already
///     copied in once by the dispatcher; the server fetches it (VOP_RECV),
///     moves data through VOP_COPYIN/COPYOUT/STRIN/CHECK - each one checked
///     against the slot's sequence number and done in the client's own
///     address space with the client as the current process (EnterClient),
///     so COW, the uaccess fixup and the user-window checks apply exactly as
///     for a local syscall - and answers with VOP_REPLY (result + errno). A
///     reply may come much later (a pipe read waits for data): the server
///     simply defers it.
///   - tells the server about process lifecycle: fork / spawn (the child is
///     held, WAITREASON_FSHOLD, until the server has set up its fds - so no
///     request of the child can overtake its own fd table), and death (the
///     fds are closed by the server; until it has acknowledged, no new
///     process is created - FsBarrier - so a pid is never reused while the
///     server still holds the old owner's descriptors).
///   - cancels: a caught signal for a client whose request the server
///     already holds becomes VK_CANCEL; the server answers it (EINTR) and
///     the normal SA_RESTART path applies.
///   - exec: the image is read by the server and copied into the kernel's
///     ELF load window (VOP_IMAGE); the client's exec syscall is then
///     re-issued (like SA_RESTART) and loads from the staged image in its
///     own context, exactly the old in-kernel exec path.
///   - keeps a per-pid stdio mask (fd 1 / fd 2 open, set by the server) so
///     console output that is not redirected never leaves the kernel.
///
/// Invariant: every pid has at most one entry in the server queue (Ring)
/// and one slot; a slot's seq changes whenever the kernel takes the request
/// back (death), so a late server operation on a stale request is refused.
/// </summary>
public static partial class Process
{
    public const int WAITREASON_FSCALL = 11;    // client: request at the VFS server
    public const int WAITREASON_FSRECV = 12;    // the VFS server: waiting for work
    public const int WAITREASON_FSHOLD = 13;    // new child: fd setup not acknowledged yet
    public const int WAITREASON_FSBARRIER = 14; // fork/exec waits for pending exits

    private const int SLOT_IDLE = 0;
    private const int SLOT_QUEUED = 1;
    private const int SLOT_INSERVICE = 2;

    private const int VK_REQ = M12.Abi.SyscallABI.VK_REQ;
    private const int VK_FORK = M12.Abi.SyscallABI.VK_FORK;
    private const int VK_SPAWN = M12.Abi.SyscallABI.VK_SPAWN;
    private const int VK_EXIT = M12.Abi.SyscallABI.VK_EXIT;
    private const int VK_CANCEL = M12.Abi.SyscallABI.VK_CANCEL;
    private const int VK_EXEC = M12.Abi.SyscallABI.VK_EXEC;
    private const int VK_EXECED = M12.Abi.SyscallABI.VK_EXECED;
    private const int VK_CLONE = M12.Abi.SyscallABI.VK_CLONE;

    private const int FS_PATH_MAX = 4096;       // = UserAccess.MaxStringLen
    private const int FS_HDR = M12.Abi.SyscallABI.VR_PATH0;   // record header bytes (88 since step 4.9)

    private static int fsServerPid;     // -1 until BootUserland (FsEnsure)
    private static int fsRejects;       // server replies refused by FsValid (ProcessDiag)
    private static int fsSeq;
    private static int[] fsRing;
    private static int fsRingHead;
    private static int fsRingCount;
    private static long fsBounce;
    private static int fsElfOwner;      // pid whose exec image is staged (ElfImage.cs), or -1
    private static int fsElfSize;
    private static int fsSavedPid;
    private static long fsSavedCr3;
    private static int fsSavedFlags;
    private static int fsForwarded;
    private static int fsReplies;

    private static void FsEnsure()
    {
        if (fsRing != null)
            return;
        fsServerPid = -1;
        fsElfOwner = -1;
        fsElfStager = -1;
        fsRing = new int[SLOT_LIMIT];       // every slot can be queued once
    }

    public static int FsServerPid() { return fsServerPid; }

    // VerifyForkClone: the child got the parent's stdio mask.
    private static int FsSameStdio(int parent, int child)
    {
        if (fsRing == null)
            return 1;
        if (Table[parent].FsStdio == Table[child].FsStdio)
            return 1;
        return 0;
    }
    public static int FsForwardedCount()
    {
        return fsForwarded;
    }

    public static int FsReplyCount()
    {
        return fsReplies;
    }

    /// <summary>Boot: init (pid 1) from module 0, then the VFS server from
    /// module 1 (privileged, parent = init so no PCB is orphaned).</summary>
    public static int BootUserland()
    {
        FsEnsure();
        int init = Create(0);
        if (init < 0)
            return init;
        if (Multiboot.GetModuleCount() < 2)
        {
            Terminal.WriteLine("Boot: no VFS server module (vfs.elf) - no file system");
            return init;
        }
        int srv = CreateFromElf(Multiboot.GetModulePtrAt(1), Multiboot.GetModuleSizeAt(1), 0);
        if (srv < 0)
        {
            Terminal.WriteLine("Boot: VFS server rejected");
            return init;
        }
        Table[srv].Parent = INIT_PID;
        fsServerPid = srv;
        Terminal.Write("Boot: VFS server pid=");
        Terminal.Write(srv);
        Terminal.WriteLine();
        // The rest of the boot services (modules 2 .. SVC_COUNT - 1: the disk
        // servers and drivers, BLOCK, FAT32, RAMFS, the /SATA and /NVME volumes):
        // ProcessSvc.cs.
        SvcBootRest(srv);
        return init;
    }

    // ---- which syscalls belong to the server ----

    /// <summary>1 iff `number` is a file-system syscall served by the VFS
    /// server (SYS_WRITE/WRITECHAR/WRITEERR only while that stream is
    /// redirected - see FsStdioRedirected).</summary>
    public static int FsIsFileSyscall(int number)
    {
        if (number == M12.Abi.SyscallABI.SYS_OPEN || number == M12.Abi.SyscallABI.SYS_READ
            || number == M12.Abi.SyscallABI.SYS_FWRITE || number == M12.Abi.SyscallABI.SYS_CLOSE
            || number == M12.Abi.SyscallABI.SYS_READDIR || number == M12.Abi.SyscallABI.SYS_BLK_READ
            || number == M12.Abi.SyscallABI.SYS_BLK_WRITE || number == M12.Abi.SyscallABI.SYS_FAT_LIST
            || number == M12.Abi.SyscallABI.SYS_FAT_READ || number == M12.Abi.SyscallABI.SYS_FD_INFO
            || number == M12.Abi.SyscallABI.SYS_MKDIR || number == M12.Abi.SyscallABI.SYS_FAT_LIST_DIR
            || number == M12.Abi.SyscallABI.SYS_FAT_READ_LEN || number == M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE
            || number == M12.Abi.SyscallABI.SYS_FAT_DELETE || number == M12.Abi.SyscallABI.SYS_FAT_RMDIR
            || number == M12.Abi.SyscallABI.SYS_RENAME || number == M12.Abi.SyscallABI.SYS_LINK
            || number == M12.Abi.SyscallABI.SYS_MOUNT || number == M12.Abi.SyscallABI.SYS_UNMOUNT
            || number == M12.Abi.SyscallABI.SYS_PIPE || number == M12.Abi.SyscallABI.SYS_DUP2
            || number == M12.Abi.SyscallABI.SYS_LSEEK || number == M12.Abi.SyscallABI.SYS_FSTAT
            || number == M12.Abi.SyscallABI.SYS_STAT || number == M12.Abi.SyscallABI.SYS_LSEEK64
            || number == M12.Abi.SyscallABI.SYS_FSTAT64 || number == M12.Abi.SyscallABI.SYS_STAT64
            || number == M12.Abi.SyscallABI.SYS_INHERITED_FD || number == M12.Abi.SyscallABI.SYS_SET_PENDING_SHARE
            || number == M12.Abi.SyscallABI.SYS_CHMOD || number == M12.Abi.SyscallABI.SYS_STAT_MODE
            || number == M12.Abi.SyscallABI.SYS_FAT_VERIFY || number == M12.Abi.SyscallABI.SYS_FAT_CRASH
            || number == M12.Abi.SyscallABI.SYS_TTY
            || number == M12.Abi.SyscallABI.SYS_FSTAT_LINUX || number == M12.Abi.SyscallABI.SYS_STAT_LINUX
            || number == M12.Abi.SyscallABI.SYS_GETDENTS64 || number == M12.Abi.SyscallABI.SYS_FCNTL
            || number == M12.Abi.SyscallABI.SYS_OPENAT || number == M12.Abi.SyscallABI.SYS_FSTATAT
            || number == M12.Abi.SyscallABI.SYS_PIPE2 || number == M12.Abi.SyscallABI.SYS_PREAD
            || number == M12.Abi.SyscallABI.SYS_PATHAT || number == M12.Abi.SyscallABI.SYS_MSYNC
            || number == M12.Abi.SyscallABI.SYS_PWRITE || number == M12.Abi.SyscallABI.SYS_CHDIR
            || number == M12.Abi.SyscallABI.SYS_FCHDIR || number == M12.Abi.SyscallABI.SYS_FDOP
            || number == M12.Abi.SyscallABI.SYS_PATHOP || number == M12.Abi.SyscallABI.SYS_SOCKCALL
            || number == M12.Abi.SyscallABI.SYS_NETIO)
            return 1;
        return 0;
    }

    /// <summary>1 iff the current process's fd `fd` (1 or 2) is open in the
    /// server - console output must then go through the server.</summary>
    public static int FsStdioRedirected(int fd)
    {
        int pid = GetCurrentId();
        if (fsRing == null || pid < 0 || pid >= SlotCap)
            return 0;
        int bit = M12.Abi.SyscallABI.STDIO_OUT;
        if (fd == 2)
            bit = M12.Abi.SyscallABI.STDIO_ERR;
        if ((Table[pid].FsStdio & bit) != 0)
            return 1;
        return 0;
    }

    // ---- client side ----

    /// <summary>
    /// Hand the current syscall to the VFS server and block until it
    /// replies. Path arguments (pathMask bits 0..2 = arg1..arg3) are kernel
    /// copies made by the dispatcher; they are copied into this pid's slot
    /// now. Never returns (the reply sets the result and wakes the caller).
    /// </summary>
    // the next forwarded request's VR_OTHER (set right before it, e.g. pread's offset)
    private static long fsNextOther;
    // the next forwarded request's VR_X1..VR_X3 (SYS_SOCKCALL's arguments 4..6)
    // - 8 bytes each in the record since step 4.9 (a pointer goes whole)
    private static long fsNextX1, fsNextX2, fsNextX3;
    // dirty MAP_SHARED file pages wait for the server (PageCache, VK_WRITEBACK)
    private static int fsWbPending;
    // [pid] the reply's aux value (VOP_REPLY d): SYS_PREAD - the file's identity

    /// <summary>munmap / exit / msync(MS_ASYNC) left dirty file pages: wake
    /// the VFS server to pull and write them (VK_WRITEBACK).</summary>
    public static void FsKickWriteback()
    {
        if (fsServerPid < 0)
            return;
        fsWbPending = 1;
        FsKick();
    }

    /// <summary>The aux value of pid's last reply (the identity of the file a
    /// SYS_PREAD read; 0 = none).</summary>
    public static int FsReplyAux(int pid)
    {
        if (fsRing == null || pid < 0 || pid >= SlotCap)
            return 0;
        return Table[pid].FsAux;
    }

    public static int FsForward(int number, long a1, long a2, long a3, int pathMask, int kind)
    {
        FsEnsure();
        int pid = GetCurrentId();
        if (pid < 0 || fsServerPid < 0)
            return Capability.Fail(Capability.ENOSYS);
        if (pid == fsServerPid)
            return Capability.Fail(Capability.EINVAL);
        Table[pid].FsKnown = 1;
        Table[pid].FsKind = kind;
        Table[pid].FsNum = number;
        Table[pid].FsA1 = a1;
        Table[pid].FsA2 = a2;
        Table[pid].FsA3 = a3;
        Table[pid].FsOther = fsNextOther;         // a 4th argument (SYS_PREAD's offset), else 0
        fsNextOther = 0;
        Table[pid].FsX1 = fsNextX1;
        Table[pid].FsX2 = fsNextX2;
        Table[pid].FsX3 = fsNextX3;
        fsNextX1 = 0;
        fsNextX2 = 0;
        fsNextX3 = 0;
        Table[pid].FsCancel = 0;
        int mask = 0;
        int k = 0;
        int i = 0;
        while (i < 3)
        {
            long v = a1;
            if (i == 1)
                v = a2;
            if (i == 2)
                v = a3;
            if ((pathMask & (1 << i)) != 0 && v != 0 && k < 2)
            {
                // a path argument is the dispatcher's kernel copy (low memory)
                int pe = FsCopyPath(pid, k, (int)v, CwdJoins(number, i, (int)a1, (int)v));
                if (pe != 0)
                    return Capability.Fail(pe);
                mask = mask | (1 << i);
                k = k + 1;
            }
            i = i + 1;
        }
        Table[pid].FsPathMask = mask;
        FsQueue(pid);
        fsForwarded = fsForwarded + 1;
        BlockCurrent(WAITREASON_FSCALL, 0);
        FsKick();
        SwitchToNext();
        return 0; // unreachable - VOP_REPLY sets the result
    }

    /// <summary>Exec*: 1 iff the server has already staged this caller's
    /// image (ElfImage.cs - the re-issued syscall); the loader then takes it
    /// (FsTakeImage).</summary>
    public static int FsImageReady()
    {
        if (fsElfOwner >= 0 && fsElfOwner == GetCurrentId())
            return 1;
        return 0;
    }

    /// <summary>After an exec attempt: an image still staged for the caller
    /// (it failed before the loader took it - bad argv, ...) is dropped,
    /// so the window is free for the next client.</summary>
    public static void FsDropImage()
    {
        if (FsImageReady() != 0)
        {
            fsElfOwner = -1;
            ElfImage.Release();
        }
    }

    /// <summary>exec: 0 if path + argv are readable and fit (staged), else
    /// the errno (EFAULT / E2BIG) - before anything else, also before the
    /// server looks the file up.</summary>
    public static int ExecArgsError(int pathPtr, long argvPtr)
    {
        return StageArgv(pathPtr, argvPtr);
    }

    /// <summary>Loader: size of the staged image (ownership released - the
    /// load runs with interrupts off, nothing can stage another meanwhile),
    /// or -1.</summary>
    private static int fsElfInterp;

    /// <summary>Where the image FsTakeImage just took has its interpreter (0 = none).</summary>
    public static int FsTakenInterp()
    {
        return fsElfInterp;
    }

    public static int FsTakeImage()
    {
        if (FsImageReady() == 0)
            return -1;
        fsElfOwner = -1;
        return fsElfSize;
    }

    /// <summary>
    /// fork/spawn/exec: if a dead process's fds are still being closed by
    /// the server, wait (and re-issue the syscall) - the new process would
    /// otherwise get a pid the server still associates with the old owner.
    /// Returns 0 when nothing is pending (proceed).
    /// </summary>
    public static int FsBarrier(int number)
    {
        if (fsRing == null || fsServerPid < 0)
            return 0;
        if (FsExitsPending() == 0)
            return 0;
        int pid = GetCurrentId();
        if (pid < 0 || pid == fsServerPid)
            return 0;
        Table[pid].FsBarrierNum = number;
        BlockCurrent(WAITREASON_FSBARRIER, 0);
        FsKick();
        SwitchToNext();
        return 0; // unreachable
    }

    private static int FsExitsPending()
    {
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].FsExitPending != 0)
                return 1;
            p = p + 1;
        }
        return 0;
    }

    /// <summary>fork: the child inherits the stdio mask; if the server
    /// knows the parent, the child is held until the server has cloned the
    /// parent's fd table (VK_FORK). Returns 1 if the child is held (the
    /// caller must not enqueue it).</summary>
    public static int FsOnFork(int parent, int child)
    {
        FsEnsure();
        Table[child].FsStdio = Table[parent].FsStdio;
        Table[child].FsKnown = 0;
        Table[child].FsExitPending = 0;
        Table[child].FsState = SLOT_IDLE;
        if (fsServerPid < 0 || Table[parent].FsKnown == 0)
            return 0;
        FsNotice(child, VK_FORK, parent);
        FsHold(child);
        return 1;
    }

    /// <summary>A new thread of creator's group (Thread.cs): it shares the
    /// group's fd table - the server aliases it (VK_CLONE); until it has,
    /// the thread is held. Returns 1 if held (the caller must not enqueue).</summary>
    public static int FsOnClone(int creator, int thread)
    {
        FsEnsure();
        Table[thread].FsStdio = Table[creator].FsStdio;
        Table[thread].FsKnown = 0;
        Table[thread].FsExitPending = 0;
        Table[thread].FsState = SLOT_IDLE;
        if (fsServerPid < 0 || Table[creator].FsKnown == 0)
            return 0;
        FsNotice(thread, VK_CLONE, MmOf(creator));
        FsHold(thread);
        return 1;
    }

    /// <summary>A process created by exec/spawn (already enqueued): if the
    /// parent is known to the server, hold the child until the server has
    /// given it its fds (inherited fd, VK_SPAWN).</summary>
    public static void FsOnSpawn(int child)
    {
        FsEnsure();
        int parent = GetCurrentId();
        if (child < 0 || child >= SlotCap)
            return;
        Table[child].FsStdio = 0;
        Table[child].FsKnown = 0;
        Table[child].FsExitPending = 0;
        Table[child].FsState = SLOT_IDLE;
        if (fsServerPid < 0 || parent < 0 || Table[parent].FsKnown == 0)
            return;
        Scheduler.Remove(child);
        FsNotice(child, VK_SPAWN, parent);
        FsHold(child);
    }

    /// <summary>execve has committed (the new image is installed): if the
    /// server knows pid, it closes pid's FD_CLOEXEC fds (VK_EXECED) while
    /// pid is held. 1 = held: the caller switches away; the reply wakes pid
    /// straight into the new image.</summary>
    public static int FsOnExecve(int pid)
    {
        if (fsRing == null || pid < 0 || pid >= SlotCap)
            return 0;
        if (fsServerPid < 0 || Table[pid].FsKnown == 0 || pid == fsServerPid)
            return 0;
        FsNotice(pid, VK_EXECED, 0);
        FsHold(pid);
        return 1;
    }

    private static void FsNotice(int pid, int kind, int other)
    {
        Table[pid].FsKnown = 1;
        Table[pid].FsKind = kind;
        Table[pid].FsOther = other;
        Table[pid].FsNum = 0;
        Table[pid].FsA1 = 0;
        Table[pid].FsA2 = 0;
        Table[pid].FsA3 = 0;
        Table[pid].FsPathMask = 0;
        Table[pid].FsCancel = 0;
        FsQueue(pid);
        FsKick();
    }

    private static void FsHold(int pid)
    {
        EnsureWakeTables();
        Table[pid].RetSet = 0;
        Table[pid].WaitReason = WAITREASON_FSHOLD;
        Table[pid].WaitObject = 0;
        SetState(pid, STATE_BLOCKED);
        Scheduler.NoteBlocked(pid);
    }

    /// <summary>
    /// pid died (exit or kill; its waiter state is already torn down): if
    /// the server may hold fds for it, queue VK_EXIT (taking back any
    /// request still in the slot - its seq changes, so a late reply to it is
    /// refused). The pid is not reused before the server acknowledges.
    /// </summary>
    public static void FsOnDeath(int pid)
    {
        SvcOnDeath(pid);
        if (fsRing == null || pid < 0 || pid >= SlotCap)
            return;
        Table[pid].FsStdio = 0;
        Table[pid].FsCancel = 0;
        if (fsElfOwner == pid || fsElfStager == pid)
        {
            fsElfOwner = -1;
            fsElfStager = -1;
            ElfImage.Release();
        }
        if (pid == fsServerPid)
        {
            Terminal.WriteLine("kernel: the VFS server died - file system gone");
            fsServerPid = -1;
            return;
        }
        if (fsServerPid < 0 || Table[pid].FsKnown == 0)
        {
            if (Table[pid].FsState == SLOT_QUEUED)
                FsRingRemove(pid);
            Table[pid].FsState = SLOT_IDLE;
            return;
        }
        Table[pid].FsExitPending = 1;
        Table[pid].FsKind = VK_EXIT;
        Table[pid].FsOther = PidOfSlot(pid);    // its Pid: a session it led ends with it (TtyOnExit)
        Table[pid].FsNum = 0;
        Table[pid].FsPathMask = 0;
        if (Table[pid].FsState == SLOT_QUEUED)
        {
            fsSeq = fsSeq + 1;
            Table[pid].FsSeqOf = fsSeq;     // still queued: becomes the exit notice in place
        }
        else
            FsQueue(pid);
        FsKick();
    }

    /// <summary>
    /// InterruptWait for a client blocked in WAITREASON_FSCALL. Returns 1
    /// if the request was still only queued (taken back - the caller ends it
    /// with EINTR as for any wait), 0 if the server already holds it: then
    /// a VK_CANCEL goes to the server, which replies (normally EINTR) - the
    /// client stays blocked until then.
    /// </summary>
    public static int FsCancel(int pid)
    {
        if (fsRing == null || pid < 0 || pid >= SlotCap)
            return 1;
        if (Table[pid].FsState == SLOT_QUEUED)
        {
            FsRingRemove(pid);
            Table[pid].FsState = SLOT_IDLE;
            return 1;
        }
        if (Table[pid].FsState == SLOT_INSERVICE)
        {
            Table[pid].FsCancel = 1;
            FsKick();
            return 0;
        }
        return 1;
    }

    // ---- queue ----

    private static void FsQueue(int pid)
    {
        fsSeq = fsSeq + 1;
        Table[pid].FsSeqOf = fsSeq;
        if (Table[pid].FsState == SLOT_QUEUED)
            return;
        Table[pid].FsState = SLOT_QUEUED;
        int tail = fsRingHead + fsRingCount;
        if (tail >= SLOT_LIMIT)
            tail = tail - SLOT_LIMIT;
        fsRing[tail] = pid;
        fsRingCount = fsRingCount + 1;
    }

    private static int FsRingPop()
    {
        if (fsRingCount == 0)
            return -1;
        int pid = fsRing[fsRingHead];
        fsRingHead = fsRingHead + 1;
        if (fsRingHead >= SLOT_LIMIT)
            fsRingHead = 0;
        fsRingCount = fsRingCount - 1;
        return pid;
    }

    private static void FsRingRemove(int pid)
    {
        int n = fsRingCount;
        int i = 0;
        while (i < n)
        {
            int p = FsRingPop();
            if (p != pid)
            {
                int tail = fsRingHead + fsRingCount;
                if (tail >= SLOT_LIMIT)
                    tail = tail - SLOT_LIMIT;
                fsRing[tail] = p;
                fsRingCount = fsRingCount + 1;
            }
            i = i + 1;
        }
    }

    /// <summary>Wake the server if it waits in VOP_RECV (it re-polls).</summary>
    private static void FsKick()
    {
        int s = fsServerPid;
        if (s < 0)
            return;
        if (Table[s].State == STATE_BLOCKED && Table[s].WaitReason == WAITREASON_FSRECV)
        {
            SetSyscallReturn(s, 0);
            Wake(s);
        }
    }

    // ---- path / byte helpers ----

    private static void FsPokeU8(long addr, int b)
    {
        long al = addr & -4L;
        int sh = (int)(addr & 3) * 8;
        int w = Memory.ReadU32(al);
        w = (w & ~(255 << sh)) | ((b & 255) << sh);
        Memory.WriteU32(al, w);
    }

    // Copy a kernel path string (a dispatcher path buffer) into pid's slot:
    // an absolute path normalized, a relative one joined with the working
    // directory first (join, ProcessCwd.cs) or copied as it is (relative to
    // a directory fd: the server joins it). 0, or the errno.
    private static int FsCopyPath(int pid, int k, int src, int join)
    {
        long f = Table[pid].FsPathFrame[k];
        if (f == 0)
        {
            f = Memory.AllocFrame();
            if (f == 0)
                return Capability.ENOMEM;
            Table[pid].FsPathFrame[k] = f;
        }
        int c0 = Memory.ReadU8((long)src);
        if (c0 == 47 || join != 0)
        {
            int max = FS_PATH_MAX;
            if (Table[pid].FsNum == M12.Abi.SyscallABI.SYS_CHDIR)
                max = CWD_MAX;
            if (CwdNormalize(pid, f, src, join, max) != 0)
                return Capability.ENAMETOOLONG;
            return 0;
        }
        int n = 0;
        int b = Memory.ReadU8((long)src);
        while (b != 0 && n < FS_PATH_MAX - 1)
        {
            FsPokeU8(f + n, b);
            n = n + 1;
            b = Memory.ReadU8((long)src + n);
        }
        FsPokeU8(f + n, 0);
        return 0;
    }

    private static int FsPathLen(long f)
    {
        int n = 0;
        while (n < FS_PATH_MAX - 1 && Memory.ReadU8(f + n) != 0)
            n = n + 1;
        return n;
    }

    private static long FsScratch()
    {
        if (fsBounce == 0)
            fsBounce = Memory.AllocFrame();
        return fsBounce;
    }

    // Run kernel user-access code as `pid` (its address space, its user
    // windows), from the server's syscall. Interrupts stay off throughout.
    private static void EnterClient(int pid)
    {
        fsSavedFlags = X64.SaveFlagsAndCli();
        fsSavedPid = GetCurrentId();
        fsSavedCr3 = X64.ReadCR3();
        SetCurrentId(pid);
        X64.WriteCR3(Table[pid].Cr3);
    }

    private static void LeaveClient()
    {
        X64.WriteCR3(fsSavedCr3);
        SetCurrentId(fsSavedPid);
        X64.RestoreFlags(fsSavedFlags);
    }

    // VOP_PCWRITE / VOP_PCREAD: the page cache meets a read() / write() the
    // server is serving for pid (its current request only: FsValid) - the
    // bytes move between pid's buffer and the cached frames, in pid's
    // address space (EnterClient). 0, or -1 + EFAULT / ESRCH.
    private static int FsPageCacheIo(int op, int pid, int seq, int id, int off, int len, long buf)
    {
        if (FsValid(pid, seq) == 0)
            return Capability.Fail(Capability.ESRCH);
        if (off < 0 || len <= 0)
            return 0;
        EnterClient(pid);
        int r;
        if (op == M12.Abi.SyscallABI.VOP_PCWRITE)
            r = PageCache.WriteThrough(id, off, len, buf);
        else
            r = PageCache.ReadOverlay(id, off, len, buf);
        LeaveClient();
        if (r != 0)
            return Capability.Fail(Capability.EFAULT);
        return 0;
    }

    // VOP_PCMAP: pid's current request must be the SYS_PREAD that fills its
    // private file mapping (PREAD_MAPFILL), for exactly that mapping - the
    // server only names the file; the range is the one the kernel asked for.
    private static int FsPageCacheMap(int pid, int seq, int id, int off, int len, long buf)
    {
        if (FsValid(pid, seq) == 0)
            return Capability.Fail(Capability.ESRCH);
        if (Table[pid].FsNum != M12.Abi.SyscallABI.SYS_PREAD || Table[pid].FsX1 != M12.Abi.SyscallABI.PREAD_MAPFILL
            || buf != Table[pid].LalMapAt || off != Table[pid].LalMapOff || len <= 0
            || len > ((Table[pid].LalMapLen + 4095) & -4096))
            return 0;
        return PageCache.MapCached(Table[MemOf(pid)].Cr3, buf, off, len, id);
    }

    // 1 once the server handed pid's SYS_FCHDIR its directory (VOP_SETPATH)

    /// <summary>VOP_SETPATH(pid, seq, src): the absolute path at the server's
    /// src becomes pid's path frame for its SYS_FCHDIR, which the reply then
    /// makes the working directory (FsReply). ESRCH for another request,
    /// EFAULT / ENAMETOOLONG / EINVAL (not absolute) for the path.</summary>
    private static int FsSetPath(int pid, int seq, long src)
    {
        if (FsLiveClient(pid, seq) == 0 || Table[pid].FsNum != M12.Abi.SyscallABI.SYS_FCHDIR)
            return Capability.Fail(Capability.ESRCH);
        long f = Table[pid].FsPathFrame[0];
        if (f == 0)
        {
            f = Memory.AllocFrame();
            if (f == 0)
                return Capability.Fail(Capability.ENOMEM);
            Table[pid].FsPathFrame[0] = f;
        }
        int n = UserCopy.CopyStringFromUser(f, src, CWD_MAX);
        if (n == UserCopy.TOOLONG)
            return Capability.Fail(Capability.ENAMETOOLONG);
        if (n < 0)
            return Capability.Fail(Capability.EFAULT);
        if (Memory.ReadU8(f) != 47)
            return Capability.Fail(Capability.EINVAL);
        Table[pid].FsPathSet = 1;
        return 0;
    }

    private static int FsValid(int pid, int seq)
    {
        if (pid < 0 || pid >= SlotCap || fsRing == null)
            return 0;
        // (The process itself may already be gone - a reaped pid's VK_EXIT is
        // still acknowledged; liveness is checked where it matters.)
        if (Table[pid].FsState != SLOT_INSERVICE || Table[pid].FsSeqOf != seq)
        {
            fsRejects = fsRejects + 1;              // a reply the kernel refused (stale: diagnostics)
            return 0;
        }
        return 1;
    }

    // A request whose client is alive and blocked in it (data may move).
    private static int FsLiveClient(int pid, int seq)
    {
        if (FsValid(pid, seq) == 0)
            return 0;
        if (Table[pid].FsKind != VK_REQ && Table[pid].FsKind != VK_EXEC)
            return 0;
        if (Table[pid].State != STATE_BLOCKED || Table[pid].Cr3 == 0)
            return 0;
        return 1;
    }

    // ---- SYS_VFS (server side) ----

    /// <summary>SYS_VFS: the server's interface (VOP_*). arg = the server's
    /// record buffer (RECV) or its parameter block (VOP_BLOCK), its address
    /// whole (step 5: the server's memory is above 128 GB).</summary>
    public static int FsServe(int op, long arg)
    {
        FsEnsure();
        int self = GetCurrentId();
        // every VOP to the VFS server alone (VOP_INB / OUTB / INSW / OUTSW, the
        // IDE driver's port access, are retired with DRV/ATA.ELF: EINVAL below)
        if (self < 0 || self != fsServerPid)
            return Capability.Fail(Capability.EPERM);
        if (op == M12.Abi.SyscallABI.VOP_REGISTER)
            return self;
        if (op == M12.Abi.SyscallABI.VOP_RECV)
            return FsRecv(arg);
        if (UserAccess.IsValidUserBufferForWrite(arg, VOP_BLOCK) == 0)
            return Capability.Fail(Capability.EFAULT);
        int pid = FsArg(arg, 0);
        int seq = FsArg(arg, 4);
        // a..d are 8 bytes each (64-bit plan step 4.4): the client's address
        // is taken whole (VopWide); every other value must be an int - one
        // with an upper half is refused, never cut
        long wa = FsArg64(arg, 8);
        long wb = FsArg64(arg, 16);
        long wc = FsArg64(arg, 24);
        long wd = FsArg64(arg, 32);
        int vw = VopWide(op);
        if (((vw & 1) == 0 && wa != (int)wa) || ((vw & 2) == 0 && wb != (int)wb)
            || ((vw & 4) == 0 && wc != (int)wc) || ((vw & 8) == 0 && wd != (int)wd))
            return Capability.Fail(Capability.EINVAL);
        if (op == M12.Abi.SyscallABI.VOP_COPYIN)
            return FsCopyIn(pid, seq, wa, wb, (int)wc);
        if (op == M12.Abi.SyscallABI.VOP_COPYOUT)
            return FsCopyOut(pid, seq, wa, wb, (int)wc);
        if (op == M12.Abi.SyscallABI.VOP_STRIN)
            return FsStrIn(pid, seq, wa, wb, (int)wc);
        if (op == M12.Abi.SyscallABI.VOP_CHECK)
            return FsCheck(pid, seq, wa, (int)wb, (int)wc);
        int a = (int)wa;
        int b = (int)wb;
        int c = (int)wc;
        int d = (int)wd;
        if (op == M12.Abi.SyscallABI.VOP_REPLY)
            return FsReply(pid, seq, a, b, c, d);
        if (op == M12.Abi.SyscallABI.VOP_NETKICK)
        {
            // sockets: wake the network service - a bit, never a queue
            // that could fill (the server must never wait on it)
            if (pid < 0 || pid >= SlotCap)
                return Capability.Fail(Capability.ESRCH);
            Notify(pid, M12.Abi.SyscallABI.NOTIFY_NET);
            return 0;
        }
        if (op == M12.Abi.SyscallABI.VOP_WBNEXT)
            return PageCache.WbNext(a, wb);
        if (op == M12.Abi.SyscallABI.VOP_WBDONE)
            return PageCache.WbDone(a, b);
        if (op == M12.Abi.SyscallABI.VOP_PCFORGET)
            return PageCache.Forget(a);
        if (op == M12.Abi.SyscallABI.VOP_PCWRITE || op == M12.Abi.SyscallABI.VOP_PCREAD)
            return FsPageCacheIo(op, pid, seq, a, b, c, wd);
        if (op == M12.Abi.SyscallABI.VOP_PCMAP)
            return FsPageCacheMap(pid, seq, a, b, c, wd);
        if (op == M12.Abi.SyscallABI.VOP_SIGNAL)
        {
            if (FsLiveClient(pid, seq) == 0)
                return Capability.Fail(Capability.ESRCH);
            DeliverSignalInternal(pid, a);
            return 0;
        }
        // A terminal signal (TTY: Ctrl-C) to a whole foreground process group.
        if (op == M12.Abi.SyscallABI.VOP_KILLPG)
            return SignalGroup(a, b, 0);
        if (op == M12.Abi.SyscallABI.VOP_QUERY)
            return FsQuery(pid, a, b);
        if (op == M12.Abi.SyscallABI.VOP_IMAGE)
            return FsImage(pid, seq, wa, b, c, wd);
        if (op == M12.Abi.SyscallABI.VOP_IMAGEPART)
            return FsImagePart(pid, seq, wa, b, c);
        if (op == M12.Abi.SyscallABI.VOP_SETPATH)
            return FsSetPath(pid, seq, wa);
        if (op == M12.Abi.SyscallABI.VOP_SETSTDIO)
        {
            if (pid < 0 || pid >= SlotCap)
                return Capability.Fail(Capability.EINVAL);
            Table[pid].FsStdio = a & 3;
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    // One int of the server's parameter block (checked writable above, so
    // it cannot fault; -1 if it ever did).
    private static int FsArg(long blk, int off)
    {
        long v = UserCopy.ReadU32FromUserOrFault(blk + off);
        if (v < 0)
            return -1;
        return (int)v;
    }

    /// <summary>The VOP parameter block: pid, seq (4 bytes each), a, b, c, d
    /// (8 bytes each, step 4.4).</summary>
    private const int VOP_BLOCK = 40;

    /// <summary>Which of a..d (bit 0 = a) a VOP takes whole: the client's
    /// address (VOP_COPYIN's source, VOP_COPYOUT's destination, VOP_STRIN's
    /// string, VOP_CHECK's pointer, VOP_PCWRITE / PCREAD / PCMAP's buffer) and
    /// the server's own (step 5: the other side of the three copies,
    /// VOP_WBNEXT's buffer, VOP_IMAGE's image and script, VOP_IMAGEPART's part,
    /// VOP_SETPATH's path).</summary>
    private static int VopWide(int op)
    {
        if (op == M12.Abi.SyscallABI.VOP_COPYIN || op == M12.Abi.SyscallABI.VOP_STRIN
            || op == M12.Abi.SyscallABI.VOP_COPYOUT)
            return 1 | 2;
        if (op == M12.Abi.SyscallABI.VOP_CHECK || op == M12.Abi.SyscallABI.VOP_IMAGEPART
            || op == M12.Abi.SyscallABI.VOP_SETPATH)
            return 1;
        if (op == M12.Abi.SyscallABI.VOP_WBNEXT)
            return 2;
        if (op == M12.Abi.SyscallABI.VOP_IMAGE)
            return 1 | 8;
        if (op == M12.Abi.SyscallABI.VOP_PCWRITE || op == M12.Abi.SyscallABI.VOP_PCREAD
            || op == M12.Abi.SyscallABI.VOP_PCMAP)
            return 8;
        return 0;
    }

    // One 8-byte field of the block (checked writable above: two halves).
    private static long FsArg64(long blk, int off)
    {
        long lo = UserCopy.ReadU32FromUserOrFault(blk + off);
        long hi = UserCopy.ReadU32FromUserOrFault(blk + off + 4);
        if (lo < 0 || hi < 0)
            return -1;
        return (hi << 32) | lo;
    }

    /// <summary>VOP_RECV: the next record into the server's buffer (1), or
    /// block until there is one (woken with 0 - the server polls again).
    /// Cancels go first: a waiting client should not wait behind new work.</summary>
    private static int FsRecv(long buf)
    {
        if (UserAccess.IsValidUserBufferForWrite(buf, M12.Abi.SyscallABI.VR_SIZE) == 0)
            return Capability.Fail(Capability.EFAULT);
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].FsCancel == 1)
            {
                // 2 = sent: the reply still has to know it was cancelled
                // (its EINTR then marks the call for SA_RESTART)
                Table[p].FsCancel = 0;
                if (Table[p].FsState == SLOT_INSERVICE && Table[p].FsKind == VK_REQ)
                {
                    Table[p].FsCancel = 2;
                    return FsWriteRecord(buf, p, VK_CANCEL);
                }
            }
            p = p + 1;
        }
        if (fsWbPending != 0)
        {
            fsWbPending = 0;
            return FsWriteRecord(buf, 0, M12.Abi.SyscallABI.VK_WRITEBACK);
        }
        int pid = FsRingPop();
        while (pid >= 0)
        {
            if (Table[pid].FsState == SLOT_QUEUED)
            {
                Table[pid].FsState = SLOT_INSERVICE;
                return FsWriteRecord(buf, pid, Table[pid].FsKind);
            }
            pid = FsRingPop();
        }
        BlockCurrent(WAITREASON_FSRECV, 0);
        SwitchToNext();
        return 0; // unreachable
    }

    private static int FsWriteRecord(long buf, int pid, int kind)
    {
        long s = FsScratch();
        int i = 0;
        while (i < FS_HDR)
        {
            Memory.WriteU32(s + i, 0);
            i = i + 4;
        }
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_KIND, kind);
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_PID, pid);
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_SEQ, Table[pid].FsSeqOf);
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_NUM, Table[pid].FsNum);
        Memory.WriteU64(s + M12.Abi.SyscallABI.VR_A1, Table[pid].FsA1);
        Memory.WriteU64(s + M12.Abi.SyscallABI.VR_A2, Table[pid].FsA2);
        Memory.WriteU64(s + M12.Abi.SyscallABI.VR_A3, Table[pid].FsA3);
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_PATHS, Table[pid].FsPathMask);
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_UID, Capability.GetUid(pid));
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_EUID, Capability.GetEuid(pid));
        Memory.WriteU32(s + M12.Abi.SyscallABI.VR_CAPS, Capability.CapsOf(pid));
        Memory.WriteU64(s + M12.Abi.SyscallABI.VR_OTHER, Table[pid].FsOther);
        Memory.WriteU64(s + M12.Abi.SyscallABI.VR_X1, Table[pid].FsX1);
        Memory.WriteU64(s + M12.Abi.SyscallABI.VR_X2, Table[pid].FsX2);
        Memory.WriteU64(s + M12.Abi.SyscallABI.VR_X3, Table[pid].FsX3);
        if (UserCopy.CopyToUser(buf, s, FS_HDR) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        if (kind == VK_REQ || kind == VK_EXEC)
        {
            int k = 0;
            while (k < 2)
            {
                long f = Table[pid].FsPathFrame[k];
                int at = M12.Abi.SyscallABI.VR_PATH0;
                if (k == 1)
                    at = M12.Abi.SyscallABI.VR_PATH1;
                if (f != 0 && UserCopy.CopyToUser(buf + at, f, FsPathLen(f) + 1) != UserCopy.OK)
                    return Capability.Fail(Capability.EFAULT);
                k = k + 1;
            }
        }
        return 1;
    }

    /// <summary>VOP_REPLY(pid, seq, value, errnoSet, errno): finish a
    /// request (result + errno, wake) or acknowledge a notice (fork/spawn:
    /// release the held child; exit: the pid may be reused). A stale seq is
    /// refused (ESRCH) - the kernel already took that request back.</summary>
    private static int FsReply(int pid, int seq, int value, int errSet, int err, int aux)
    {
        if (FsValid(pid, seq) == 0)
            return Capability.Fail(Capability.ESRCH);
        Table[pid].FsAux = aux;
        int kind = Table[pid].FsKind;
        Table[pid].FsState = SLOT_IDLE;
        fsReplies = fsReplies + 1;
        // an exec the server answered (failed) after staging some parts
        if (fsElfStager == pid)
        {
            fsElfStager = -1;
            ElfImage.Release();
        }
        if (kind == VK_EXIT)
        {
            Table[pid].FsExitPending = 0;
            Table[pid].FsKnown = 0;
            if (FsExitsPending() == 0)
                FsReleaseBarrier();
            return 0;
        }
        if (kind == VK_FORK || kind == VK_SPAWN || kind == VK_EXECED || kind == VK_CLONE)
        {
            if (Table[pid].State == STATE_BLOCKED && Table[pid].WaitReason == WAITREASON_FSHOLD)
            {
                SetSyscallReturn(pid, 0);
                Wake(pid);
            }
            return 0;
        }
        if (Table[pid].State != STATE_BLOCKED || Table[pid].WaitReason != WAITREASON_FSCALL)
            return Capability.Fail(Capability.ESRCH);
        int cancelled = Table[pid].FsCancel;
        Table[pid].FsCancel = 0;
        if (errSet != 0)
            Capability.FailFor(pid, err);
        // chdir: the server found a directory - it becomes the working one;
        // fchdir: the path the server handed over with VOP_SETPATH
        if (Table[pid].FsNum == M12.Abi.SyscallABI.SYS_CHDIR && errSet == 0 && value == 0)
            CwdSet(pid, Table[pid].FsPathFrame[0]);
        if (Table[pid].FsNum == M12.Abi.SyscallABI.SYS_FCHDIR && errSet == 0 && value == 0 && fsRing != null && Table[pid].FsPathSet != 0)
            CwdSet(pid, Table[pid].FsPathFrame[0]);
        if (fsRing != null)
            Table[pid].FsPathSet = 0;
        // Interrupted by a caught signal (the server answered the cancel):
        // remembered so SA_RESTART can re-issue the call.
        if (cancelled != 0 && value == -1 && errSet != 0 && err == Capability.EINTR)
            NoteInterruptedAs(pid, Table[pid].FsNum);     // the forwarded syscall (CurrentSyscall is long reset)
        SetSyscallReturn(pid, value);
        Wake(pid);
        return 0;
    }

    // Every fork/exec that waited for a pending exit: re-issue it.
    private static void FsReleaseBarrier()
    {
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].State == STATE_BLOCKED && Table[p].WaitReason == WAITREASON_FSBARRIER)
                FsRestart(p, Table[p].FsBarrierNum);
            p = p + 1;
        }
    }

    // Wake blocked pid so that it executes syscall `number` again (RIP back
    // over int 0x80, RAX = number - the SA_RESTART mechanism).
    private static void FsRestart(int pid, int number)
    {
        long ctx = ContextAddr(pid);
        Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RIP, Memory.ReadU64(ctx + M12.Abi.ProcessContext.CTX_RIP) - 2);
        SetSyscallReturn(pid, RestartNumber(pid, number));   // LAL: its Linux number
        Wake(pid);
    }

    // VOP_COPYIN(pid, seq, clientSrc, localDst, len)
    private static int FsCopyIn(int pid, int seq, long src, long dst, int len)
    {
        if (FsLiveClient(pid, seq) == 0)
            return Capability.Fail(Capability.ESRCH);
        if (len < 0)
            return Capability.Fail(Capability.EINVAL);
        long s = FsScratch();
        int done = 0;
        while (done < len)
        {
            int n = len - done;
            if (n > 4096)
                n = 4096;
            EnterClient(pid);
            int r = UserCopy.CopyFromUser(s, src + done, n);
            LeaveClient();
            if (r != UserCopy.OK)
                return UserCopy.FAULT;
            if (UserCopy.CopyToUser(dst + done, s, n) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            done = done + n;
        }
        return UserCopy.OK;
    }

    // VOP_COPYOUT(pid, seq, localSrc, clientDst, len): COW in the client's
    // buffer is resolved first (in its own address space).
    private static int FsCopyOut(int pid, int seq, long src, long dst, int len)
    {
        if (FsLiveClient(pid, seq) == 0)
            return Capability.Fail(Capability.ESRCH);
        if (len < 0)
            return Capability.Fail(Capability.EINVAL);
        long s = FsScratch();
        int done = 0;
        while (done < len)
        {
            int n = len - done;
            if (n > 4096)
                n = 4096;
            if (UserCopy.CopyFromUser(s, src + done, n) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            EnterClient(pid);
            int r = UserCopy.FAULT;
            if (UserAccess.IsValidUserBufferForWrite(dst + done, n) != 0)
                r = UserCopy.CopyToUser(dst + done, s, n);
            LeaveClient();
            if (r != UserCopy.OK)
                return UserCopy.FAULT;
            done = done + n;
        }
        return UserCopy.OK;
    }

    // VOP_STRIN(pid, seq, clientStr, localDst, max): length (NUL copied
    // too), UserCopy.FAULT or UserCopy.TOOLONG.
    private static int FsStrIn(int pid, int seq, long src, long dst, int max)
    {
        if (FsLiveClient(pid, seq) == 0)
            return Capability.Fail(Capability.ESRCH);
        if (max <= 0 || max > 4096)
            max = 4096;
        long s = FsScratch();
        EnterClient(pid);
        int n = UserCopy.CopyStringFromUser(s, src, max);
        LeaveClient();
        if (n < 0)
            return n;
        if (UserCopy.CopyToUser(dst, s, n + 1) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return n;
    }

    // VOP_CHECK(pid, seq, ptr, len, kind): kind 0 readable buffer, 1
    // writable buffer (COW resolved), 2 C string. 1 = valid.
    private static int FsCheck(int pid, int seq, long ptr, int len, int kind)
    {
        if (FsLiveClient(pid, seq) == 0)
            return 0;
        EnterClient(pid);
        int r = 0;
        if (kind == 0)
            r = UserAccess.IsValidUserBuffer(ptr, len);
        else if (kind == 1)
            r = UserAccess.IsValidUserBufferForWrite(ptr, len);
        else
            r = UserAccess.IsValidUserCString(ptr);
        LeaveClient();
        return r;
    }

    private static int FsQuery(int pid, int what, int arg)
    {
        if (what == M12.Abi.SyscallABI.VQ_DEADLOCK)
            return FsWouldDeadlock();
        // Pids - a group, a session, a process user space named
        if (what == M12.Abi.SyscallABI.VQ_INSESSION)
            return GroupInSession(pid, arg);
        if (what == M12.Abi.SyscallABI.VQ_SLOT)
            return FindByPid(pid);
        if (pid < 0 || pid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        if (what == M12.Abi.SyscallABI.VQ_SIGTERM)
            return SignalTerminates(pid, arg);
        if (what == M12.Abi.SyscallABI.VQ_CAPS)
            return Capability.CapsOf(pid);
        if (what == M12.Abi.SyscallABI.VQ_EUID)
            return Capability.GetEuid(pid);
        if (what == M12.Abi.SyscallABI.VQ_UID)
            return Capability.GetUid(pid);
        if (what == M12.Abi.SyscallABI.VQ_PGID)
            return GroupOf(pid);
        if (what == M12.Abi.SyscallABI.VQ_SID)
            return SessionOf(pid);
        if (what == M12.Abi.SyscallABI.VQ_PID)
            return PidOfSlot(pid);
        return Capability.Fail(Capability.EINVAL);
    }

    // VQ_DEADLOCK: would a client the server parks now (pipe) wait forever?
    // Not while anything can still run: a ready or sleeping process, or any
    // work queued for the server (a request, a fork/spawn notice, an exit
    // a forker waits behind, a cancel) - those processes are blocked only
    // on the server, which serves them right after this request.
    private static int FsWouldDeadlock()
    {
        if (WouldDeadlockIfBlocked() == 0)
            return 0;
        if (fsRingCount > 0)
            return 0;
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].FsCancel == 1)
                return 0;
            if (fsWbPending != 0)
                return 0;
            p = p + 1;
        }
        return 1;
    }

    // the client whose image the server is staging (VOP_IMAGEPART), or -1
    private static int fsElfStager;

    /// <summary>
    /// VOP_IMAGEPART(pid, seq, src, len, off): len bytes of pid's exec image
    /// (file offset off) from the server's src into the staged image
    /// (ElfImage.cs - frames, no size-limited window). The first part
    /// (off 0) starts a new image. EBUSY while another client's image is
    /// staged (that client has not run yet) or being staged.
    /// </summary>
    private static int FsImagePart(int pid, int seq, long src, int len, int off)
    {
        if (FsLiveClient(pid, seq) == 0 || Table[pid].FsKind != VK_EXEC)
            return Capability.Fail(Capability.ESRCH);
        if (fsElfOwner >= 0 || (fsElfStager >= 0 && fsElfStager != pid))
            return Capability.Fail(Capability.EBUSY);
        if (off == 0)
        {
            ElfImage.Release();          // a restarted staging of the same client
            fsElfStager = pid;
        }
        if (fsElfStager != pid)
            return Capability.Fail(Capability.EINVAL);
        if (len <= 0 || len > 0x100000 || off < 0 || off > ElfImage.MaxBytes || len > ElfImage.MaxBytes - off)
            return Capability.Fail(Capability.EINVAL);
        if (ElfImage.Put(off, src, len) != 0)
        {
            ElfImage.Release();
            fsElfStager = -1;
            return Capability.Fail(Capability.ENOMEM);
        }
        return 0;
    }

    // a #! script's "interp\0arg\0" (VOP_IMAGE's script), with the staged
    // image - its interpreter; taken once by the loader (FsTakenScript)
    private static long fsElfScript;
    private static int fsElfScriptSet;

    /// <summary>The #! line of the image FsTakeImage just took ("interp\0arg\0",
    /// kernel memory), 0 = a plain program. One-shot.</summary>
    public static long FsTakenScript()
    {
        if (fsElfScriptSet == 0)
            return 0;
        fsElfScriptSet = 0;
        return fsElfScript;
    }

    /// <summary>
    /// VOP_IMAGE(pid, seq, src, size, interpOff, script): pid's exec image is
    /// complete (src = 0: staged by VOP_IMAGEPART; else size bytes at the
    /// server's src, staged now - a small image in one call); re-issue pid's
    /// exec syscall, which then loads it (FsTakeImage). script != 0: the file
    /// was a #! script and the image is its interpreter; script is the
    /// server's "interp\0arg\0" (each at most 255 bytes). EBUSY while another
    /// client's image is still staged (that client has not run yet).
    /// </summary>
    private static int FsImage(int pid, int seq, long src, int size, int interpOff, long script)
    {
        // interpOff: where the program's interpreter (PT_INTERP, staged
        // after it, page-aligned) starts in the image; 0 = none
        if (interpOff < 0 || (interpOff & 4095) != 0 || (interpOff != 0 && interpOff >= size))
            return Capability.Fail(Capability.EINVAL);
        if (FsLiveClient(pid, seq) == 0 || Table[pid].FsKind != VK_EXEC)
            return Capability.Fail(Capability.ESRCH);
        if (fsElfOwner >= 0 && fsElfOwner != pid)
            return Capability.Fail(Capability.EBUSY);
        if (size < 64 || size > ElfImage.MaxBytes)
            return Capability.Fail(Capability.EINVAL);
        if (src != 0)
        {
            int at = 0;
            while (at < size)
            {
                int n = size - at;
                if (n > 0x100000)
                    n = 0x100000;
                int r = FsImagePart(pid, seq, src + at, n, at);
                if (r != 0)
                    return r;
                at = at + n;
            }
        }
        if (fsElfStager != pid || ElfImage.StagedBytes() < ((size + 4095) & -4096))
            return Capability.Fail(Capability.EINVAL);
        fsElfScriptSet = 0;
        if (script != 0)
        {
            if (fsElfScript == 0)
                fsElfScript = Memory.AllocFrame();
            if (fsElfScript == 0)
                return Capability.Fail(Capability.ENOMEM);
            if (UserCopy.CopyStringFromUser(fsElfScript, script, 256) < 0)
                return Capability.Fail(Capability.EINVAL);   // too long, unreadable
            int n = 0;
            while (Memory.ReadU8(fsElfScript + n) != 0)
                n = n + 1;
            if (n == 0)
                return Capability.Fail(Capability.EINVAL);   // no interpreter
            int m = UserCopy.CopyStringFromUser(fsElfScript + n + 1, script + n + 1, 256);
            if (m < 0)
                return Capability.Fail(Capability.EINVAL);
            fsElfScriptSet = 1;
        }
        fsElfStager = -1;
        fsElfOwner = pid;
        fsElfSize = size;
        fsElfInterp = interpOff;
        Table[pid].FsState = SLOT_IDLE;
        FsRestart(pid, Table[pid].FsNum);
        return 0;
    }
}
