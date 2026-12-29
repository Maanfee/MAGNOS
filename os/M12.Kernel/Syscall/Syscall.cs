using X64 = M12.Arch.Common.X64;
using M12.Compiler.Core;

namespace M12.Kernel;

/// <summary>
/// System Call dispatcher (int 0x80).
/// eax = number, ecx = arg1, edx = arg2
///
/// metadata-driven permission + pointer validation: this used to be
/// two separate ~50-branch if-chains - Capability.CheckSyscall's permission
/// list, and this file's own dispatch chain, four of whose branches
/// additionally hand-wrote a pointer-buffer check (SYS_WRITE, SYS_RECV,
/// SYS_PORT_RECV, SYS_WRITEERR). Both were real parallel-list problems: a
/// new syscall not added to CheckSyscall's list silently got ENOSYS even
/// though Handle() would have served it (this already happened once for
/// SYS_READDIR - permitted, but for a while not wired to a handler,
/// and nothing caught that at the time; it is the VFS server's now), and a pointer check
/// pattern copied by hand into a new syscall is exactly the kind of thing
/// that gets forgotten (see docs/EN/RegressionTestTable.md's write-buffer P0
/// security section from earlier this project).
///
/// Meta[] is the single source of truth for both now: which capability (if
/// any) a syscall needs, and whether/how one of its arguments is a user
/// pointer that must be validated before the real handler ever sees it.
/// Capability.CheckSyscall was retired - it had exactly one caller (here).
///
/// File syscalls (SYS_OPEN, SYS_READ, SYS_MKDIR, SYS_FAT_*, ...) are not
/// handled in the kernel at all: after the capability check and the path
/// copy-in they are forwarded to the user-space VFS server
/// (Process.FsForward - see Process/ProcessFs.cs), which checks every
/// buffer pointer through the kernel when it touches it.
/// </summary>
public static class Syscall
{
    public const int SYS_WRITE = M12.Abi.SyscallABI.SYS_WRITE;
    public const int SYS_EXIT = M12.Abi.SyscallABI.SYS_EXIT;
    public const int SYS_YIELD = M12.Abi.SyscallABI.SYS_YIELD;
    public const int SYS_SEND = M12.Abi.SyscallABI.SYS_SEND;
    public const int SYS_RECV = M12.Abi.SyscallABI.SYS_RECV;
    public const int SYS_SPAWN = M12.Abi.SyscallABI.SYS_SPAWN;
    public const int SYS_PORT_CREATE = M12.Abi.SyscallABI.SYS_PORT_CREATE;
    public const int SYS_PORT_SEND = M12.Abi.SyscallABI.SYS_PORT_SEND;
    public const int SYS_PORT_RECV = M12.Abi.SyscallABI.SYS_PORT_RECV;
    public const int SYS_WAIT = M12.Abi.SyscallABI.SYS_WAIT;
    // 10 was SYS_KB_READ (the kernel keyboard driver) - retired: the
    // keyboard is driven by keyboard.elf in user space now (ENOSYS).
    public const int SYS_CLEAR = M12.Abi.SyscallABI.SYS_CLEAR;
    public const int SYS_GETPID = M12.Abi.SyscallABI.SYS_GETPID;
    public const int SYS_MEMFREE = M12.Abi.SyscallABI.SYS_MEMFREE;
    public const int SYS_UPTIME = M12.Abi.SyscallABI.SYS_UPTIME;
    public const int SYS_WRITECHAR = M12.Abi.SyscallABI.SYS_WRITECHAR;
    public const int SYS_SBRK = M12.Abi.SyscallABI.SYS_SBRK;
    public const int SYS_GETPPID = M12.Abi.SyscallABI.SYS_GETPPID;
    public const int SYS_SLEEP = M12.Abi.SyscallABI.SYS_SLEEP;
    public const int SYS_PROTECT = M12.Abi.SyscallABI.SYS_PROTECT;
    public const int SYS_KILL = M12.Abi.SyscallABI.SYS_KILL;
    public const int SYS_OPEN = M12.Abi.SyscallABI.SYS_OPEN;
    public const int SYS_READ = M12.Abi.SyscallABI.SYS_READ;
    public const int SYS_FWRITE = M12.Abi.SyscallABI.SYS_FWRITE;
    public const int SYS_CLOSE = M12.Abi.SyscallABI.SYS_CLOSE;
    public const int SYS_READDIR = M12.Abi.SyscallABI.SYS_READDIR;
    public const int SYS_BLK_READ = M12.Abi.SyscallABI.SYS_BLK_READ;
    public const int SYS_BLK_WRITE = M12.Abi.SyscallABI.SYS_BLK_WRITE;
    public const int SYS_FAT_LIST = M12.Abi.SyscallABI.SYS_FAT_LIST;
    public const int SYS_FAT_READ = M12.Abi.SyscallABI.SYS_FAT_READ;
    // 30/31 deliberately left alone - docs/EN/SyscallABI.md flags them reserved
    // for an unknown historical reason ("do not repurpose without checking
    // git history"), and this project has no git history to check.
    public const int SYS_EXEC = M12.Abi.SyscallABI.SYS_EXEC;
    // (SYS_INSTALL / SYS_INSTALL_AT - copy a boot module onto the disk - are
    // retired: the build puts every program on the disk; ENOSYS now.)
    public const int SYS_MKDIR = M12.Abi.SyscallABI.SYS_MKDIR;
    public const int SYS_FAT_LIST_DIR = M12.Abi.SyscallABI.SYS_FAT_LIST_DIR;
    public const int SYS_FAT_READ_LEN = M12.Abi.SyscallABI.SYS_FAT_READ_LEN;
    public const int SYS_FAT_WRITE_FILE = M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE;
    public const int SYS_FAT_DELETE = M12.Abi.SyscallABI.SYS_FAT_DELETE;
    public const int SYS_FAT_RMDIR = M12.Abi.SyscallABI.SYS_FAT_RMDIR;
    public const int SYS_GETUID = M12.Abi.SyscallABI.SYS_GETUID;
    public const int SYS_GETEUID = M12.Abi.SyscallABI.SYS_GETEUID;
    public const int SYS_ERRNO = M12.Abi.SyscallABI.SYS_ERRNO;
    public const int SYS_PIPE = M12.Abi.SyscallABI.SYS_PIPE;
    public const int SYS_DUP2 = M12.Abi.SyscallABI.SYS_DUP2;
    public const int SYS_WRITEERR = M12.Abi.SyscallABI.SYS_WRITEERR;
    public const int SYS_LSEEK = M12.Abi.SyscallABI.SYS_LSEEK;
    public const int SYS_FSTAT = M12.Abi.SyscallABI.SYS_FSTAT;
    public const int SYS_STAT = M12.Abi.SyscallABI.SYS_STAT;
    public const int SYS_INHERITED_FD = M12.Abi.SyscallABI.SYS_INHERITED_FD;
    public const int SYS_SET_PENDING_SHARE = M12.Abi.SyscallABI.SYS_SET_PENDING_SHARE;
    public const int SYS_REGISTER_ENTRY = M12.Abi.SyscallABI.SYS_REGISTER_ENTRY;
    public const int SYS_CHMOD = M12.Abi.SyscallABI.SYS_CHMOD;
    public const int SYS_STAT_MODE = M12.Abi.SyscallABI.SYS_STAT_MODE;
    public const int SYS_GET_STACK_TOP = M12.Abi.SyscallABI.SYS_GET_STACK_TOP; // (userland GC): see Process.GetUserStackTop()

    // Shm.cs - real shared memory, Mach-style IPC: see Ipc.SendShm/
    // RecvShm and Shm.cs's own doc comment for the full design.
    public const int SYS_SHM_CREATE = M12.Abi.SyscallABI.SYS_SHM_CREATE;
    public const int SYS_SHM_DESTROY = M12.Abi.SyscallABI.SYS_SHM_DESTROY;
    public const int SYS_SHM_DETACH = M12.Abi.SyscallABI.SYS_SHM_DETACH;
    public const int SYS_SEND_SHM = M12.Abi.SyscallABI.SYS_SEND_SHM;
    public const int SYS_RECV_SHM = M12.Abi.SyscallABI.SYS_RECV_SHM;
    public const int SYS_MEMTOTAL = M12.Abi.SyscallABI.SYS_MEMTOTAL; // Memory.InstalledFrames - real installed RAM, not the addressable ceiling
    public const int SYS_MMAP = M12.Abi.SyscallABI.SYS_MMAP;
    public const int SYS_MUNMAP = M12.Abi.SyscallABI.SYS_MUNMAP;
    public const int SYS_MMAP_FIXED = M12.Abi.SyscallABI.SYS_MMAP_FIXED;
    public const int SYS_PORT_CALL = M12.Abi.SyscallABI.SYS_PORT_CALL;
    public const int SYS_PORT_REPLY_RECV = M12.Abi.SyscallABI.SYS_PORT_REPLY_RECV;
    public const int SYS_RECV_SHM_FROM = M12.Abi.SyscallABI.SYS_RECV_SHM_FROM;
    public const int SYS_FORK = M12.Abi.SyscallABI.SYS_FORK;
    public const int SYS_GETARGC = M12.Abi.SyscallABI.SYS_GETARGC;
    public const int SYS_GETARG = M12.Abi.SyscallABI.SYS_GETARG;
    public const int SYS_EXECVE = M12.Abi.SyscallABI.SYS_EXECVE;
    public const int SYS_RENAME = M12.Abi.SyscallABI.SYS_RENAME;
    public const int SYS_LINK = M12.Abi.SyscallABI.SYS_LINK;
    public const int SYS_MOUNT = M12.Abi.SyscallABI.SYS_MOUNT;
    public const int SYS_UNMOUNT = M12.Abi.SyscallABI.SYS_UNMOUNT;
    // Signals - deliberately NOT reusing the existing single-arg SYS_KILL=20
    // (it stays exactly as-is; changing its arg count would break any
    // already-linked binary calling it with the old convention - see
    // docs/EN/SyscallABI.md's change policy) or the 68/69 gap between
    // SYS_EXECVE=67 and SYS_RENAME=70 (unconfirmed whether that gap was
    // ever previously used and freed - the policy says a new syscall
    // always gets the next free number after the highest, not a gap,
    // unless a gap is confirmed to have NEVER been used).
    public const int SYS_SIGNAL = M12.Abi.SyscallABI.SYS_SIGNAL;
    public const int SYS_SIGACTION = M12.Abi.SyscallABI.SYS_SIGACTION;
    public const int SYS_KILLSIG = M12.Abi.SyscallABI.SYS_KILLSIG;
    public const int SYS_SIGRETURN = M12.Abi.SyscallABI.SYS_SIGRETURN;
    // 64-bit file offsets/sizes: the value travels through an 8-byte user
    // buffer (arg2) because the return channel is 32-bit eax. New numbers,
    // not changes to SYS_LSEEK/SYS_FSTAT/SYS_STAT (docs/EN/SyscallABI.md).
    public const int SYS_LSEEK64 = M12.Abi.SyscallABI.SYS_LSEEK64;
    public const int SYS_FSTAT64 = M12.Abi.SyscallABI.SYS_FSTAT64;
    public const int SYS_FSTAT_LINUX = M12.Abi.SyscallABI.SYS_FSTAT_LINUX;
    public const int SYS_STAT_LINUX = M12.Abi.SyscallABI.SYS_STAT_LINUX;
    public const int SYS_GETDENTS64 = M12.Abi.SyscallABI.SYS_GETDENTS64;
    public const int SYS_FCNTL = M12.Abi.SyscallABI.SYS_FCNTL;
    public const int SYS_OPENAT = M12.Abi.SyscallABI.SYS_OPENAT;
    public const int SYS_FSTATAT = M12.Abi.SyscallABI.SYS_FSTATAT;
    public const int SYS_PIPE2 = M12.Abi.SyscallABI.SYS_PIPE2;
    public const int SYS_PREAD = M12.Abi.SyscallABI.SYS_PREAD;
    public const int SYS_PATHAT = M12.Abi.SyscallABI.SYS_PATHAT;
    public const int SYS_MSYNC = M12.Abi.SyscallABI.SYS_MSYNC;
    public const int SYS_PWRITE = M12.Abi.SyscallABI.SYS_PWRITE;
    public const int SYS_CHDIR = M12.Abi.SyscallABI.SYS_CHDIR;
    public const int SYS_FCHDIR = M12.Abi.SyscallABI.SYS_FCHDIR;
    public const int SYS_FDOP = M12.Abi.SyscallABI.SYS_FDOP;
    public const int SYS_PATHOP = M12.Abi.SyscallABI.SYS_PATHOP;
    public const int SYS_DEV = M12.Abi.SyscallABI.SYS_DEV;
    public const int SYS_STAT64 = M12.Abi.SyscallABI.SYS_STAT64;
    // Spawn a new process from an ELF path WITH arguments (argvPtr: array of
    // C-string pointers, 0-terminated; argv[0] is always the path). The
    // caller keeps running - like SYS_EXEC, whose argv is always empty and
    // stays frozen, and unlike SYS_EXECVE, which replaces the caller.
    public const int SYS_EXECV = M12.Abi.SyscallABI.SYS_EXECV;
    // Diagnostic: run the wait-state invariant checker now and return the
    // number of violations (0 = all hold). No arguments; read-only.
    public const int SYS_WAITQ_CHECK = M12.Abi.SyscallABI.SYS_WAITQ_CHECK;
    // Diagnostic: run Memory.Verify (frame bitmap, refcounts, every process
    // page table) now; returns the number of violations. Read-only.
    public const int SYS_MEM_VERIFY = M12.Abi.SyscallABI.SYS_MEM_VERIFY;
    // Diagnostic: Scheduler.Verify. arg1 0 = run it now, return violations;
    // 1 = violations found by every run since boot (it also runs each tick);
    // 2 = number of runs since boot. Read-only.
    public const int SYS_SCHED_VERIFY = M12.Abi.SyscallABI.SYS_SCHED_VERIFY;
    // Diagnostic (VFS server): VFS.FdInfo(fd, what) - 0 OFD refcount of fd, 1/2 readers/
    // writers of fd's pipe, 3 fd's OFD index, 4 run VFS.VerifyFds now,
    // 5 its violations since boot, 6/7 fork clones checked / wrong. Read-only.
    public const int SYS_FD_INFO = M12.Abi.SyscallABI.SYS_FD_INFO;
    // Exit status of the last child this process reaped with Wait: 0 normal
    // exit, 128+sig killed (139 SIGSEGV fault, 132 SIGILL, 136 SIGFPE, 137
    // SIGKILL/kill). Read-only, own process only.
    public const int SYS_WAIT_STATUS = M12.Abi.SyscallABI.SYS_WAIT_STATUS;
    // Diagnostic: VMA invariant checker (Memory/VmaVerify.cs). arg1 what: 0 =
    // check every process now (violations); 1 = violations since boot; 2 =
    // checker self-test (wrong verdicts, 0 = ok); 3 = own live row count;
    // 10+op = checks run after VMA.OP_* op; 20+i/30+i/40+i = own row i
    // start/end/prot (-1 free). Read-only.
    public const int SYS_VMA_INFO = M12.Abi.SyscallABI.SYS_VMA_INFO;
    // Diagnostic: Terminal (kernel print layer) self-test - prints every
    // Write/WriteLine/WriteHex/format/colour/cursor case and verifies it by
    // reading the VGA cells back. Returns the failing-case count. No args.
    public const int SYS_TERM_TEST = M12.Abi.SyscallABI.SYS_TERM_TEST;
    // FAT32 filesystem checker (VFS server: os/M12.User/FS/FAT32/FAT32Verify.cs). arg1 what: 0 = run
    // FAT32.Verify() and print the report, 1 = run it quietly; both return
    // the problem count (-1 no volume). 10+k = count of category k
    // (FAT32.FSCK_*) from the last run. 20+k = inject corruption k into
    // the root FSCK* file arg2 (arg3 = second file for cross-link); 30 =
    // undo it. Diagnostic.
    public const int SYS_FAT_VERIFY = M12.Abi.SyscallABI.SYS_FAT_VERIFY;
    // Crash-consistency test (VFS server: FAT32Crash.cs; the disk driver: Drivers/DiskFaults.cs). arg1 what:
    // 0 = arm a simulated power cut after arg2 more sector writes (every
    // later write/flush is silently dropped), 1 = remount the FAT volume
    // from what is on disk (disarms; returns journal sectors replayed, -1 if
    // it did not mount), 2 = writes that reached the disk since arming,
    // 3 = 1 if the power is "off", 4 = interrupted chain frees finished at
    // mount (orphan record, FAT32.FinishOrphan) since boot. Diagnostic.
    public const int SYS_FAT_CRASH = M12.Abi.SyscallABI.SYS_FAT_CRASH;

    // ---- user-space drivers (Core/UserDriver.cs, Process/ProcessNotify.cs) ----
    // Block until a notification bit is pending; returns and clears them all
    // (IRQ n = bit n, console stream = UserDriver.NOTIFY_CONSOLE).
    public const int SYS_NOTIFY_WAIT = M12.Abi.SyscallABI.SYS_NOTIFY_WAIT;
    // An interrupt line as a notification: none is user-ownable - the ISA ones
    // went with the PS/2 keyboard, the PCI ones (INTx) too (devices
    // interrupt by message, SYS_DEV DEV_MSI_BIND). EINVAL. CAP_SYS_RAWIO.
    public const int SYS_IRQ_BIND = M12.Abi.SyscallABI.SYS_IRQ_BIND;
    // Port I/O on an allow-listed port: arg1 op (0 in, 1 out), arg2 port,
    // arg3 value. CAP_SYS_RAWIO.
    public const int SYS_IOPORT = M12.Abi.SyscallABI.SYS_IOPORT;
    // Map device memory arg1 (physical), arg2 bytes into the mmap window
    // (the console's text page, the framebuffer). Returns the user address. CAP_SYS_RAWIO.
    public const int SYS_MAP_DEVICE = M12.Abi.SyscallABI.SYS_MAP_DEVICE;
    // Console stream: arg1 op (UserDriver.CON_*), arg2/arg3 per op.
    // INFO_GET / WRITTEN / OWNER / PEEK (a rendered cell) for everyone;
    // REGISTER / READ / INFO_SET
    // for the console driver (CAP_SYS_RAWIO).
    public const int SYS_CONSOLE = M12.Abi.SyscallABI.SYS_CONSOLE;
    // Grant arg2 capability bits (the caller must hold them) to arg1, which
    // must be the caller's own child (Init -> fb.elf / keyboard.elf: CAP_SYS_RAWIO).
    public const int SYS_CAP_GRANT = M12.Abi.SyscallABI.SYS_CAP_GRANT;
    // CR0.WP diagnostics (`test wp`): arg1 = op (WP_STATUS / WP_PROBE /
    // WP_IS_COW / WP_PROBE_FAULTS), arg2 = address in the caller's own pages,
    // arg3 = byte to store (WP_PROBE). See WpTest below.
    public const int SYS_WP_TEST = M12.Abi.SyscallABI.SYS_WP_TEST;
    // UserCopy primitives called directly, no early validation (`test uaccess`):
    // arg1 = op (UA_*), arg2 = user address, arg3 = length. See UaccessTest.
    public const int SYS_UACCESS_TEST = M12.Abi.SyscallABI.SYS_UACCESS_TEST;
    // Frame allocator diagnostics (`test frames`): arg1 = op (FT_*). See FrameTest.
    public const int SYS_FRAME_TEST = M12.Abi.SyscallABI.SYS_FRAME_TEST;
    // Exit the current process with arg1 as its exit code (SYS_EXIT is the
    // fixed status-0 form of this). The parent reads it back with
    // SYS_WAIT_STATUS after Wait. `test all` uses it so each test process can
    // report its own verdict to the runner.
    public const int SYS_EXIT_STATUS = M12.Abi.SyscallABI.SYS_EXIT_STATUS;
    public const int SYS_SIGACTION_EX = M12.Abi.SyscallABI.SYS_SIGACTION_EX;
    public const int SYS_SIGPROCMASK = M12.Abi.SyscallABI.SYS_SIGPROCMASK;
    public const int SYS_SIGPENDING = M12.Abi.SyscallABI.SYS_SIGPENDING;
    public const int SYS_SIGSUSPEND = M12.Abi.SyscallABI.SYS_SIGSUSPEND;
    public const int SYS_INVARIANTS = M12.Abi.SyscallABI.SYS_INVARIANTS;
    // The user-space VFS server's interface (Process/ProcessFs.cs: FsServe).
    public const int SYS_VFS = M12.Abi.SyscallABI.SYS_VFS;
    // Capability introspection (Capability.Info): arg1 = CI_*, arg2 = pid.
    public const int SYS_CAP_INFO = M12.Abi.SyscallABI.SYS_CAP_INFO;
    // The file-system stack's service registry (Process/ProcessSvc.cs).
    public const int SYS_SERVICE = M12.Abi.SyscallABI.SYS_SERVICE;
    public const int SYS_PROCGRP = M12.Abi.SyscallABI.SYS_PROCGRP;
    public const int SYS_TTY = M12.Abi.SyscallABI.SYS_TTY;
    public const int SYS_WAIT_EX = M12.Abi.SyscallABI.SYS_WAIT_EX;
    public const int SYS_EX_HANDLER = M12.Abi.SyscallABI.SYS_EX_HANDLER;

    private const int MAX_SYSCALL = M12.Abi.SyscallABI.SYS_COUNT; // one past the highest SYS_* above

    // ptrKind values - what kind of check Meta[n].ptrArgIndex's argument needs.
    private const int PTR_NONE = 0;
    private const int PTR_CSTRING = 1;      // UserAccess.IsValidUserCString
    private const int PTR_BUF_WRITE = 2;    // UserAccess.IsValidUserBufferForWrite, ptrSize bytes

    private struct SyscallMeta
    {
        public int valid;         // 0 = no such syscall (ENOSYS), regardless of what Handle() below does
        public int requiredCap;   // 0 = no capability required; else a Capability.CAP_* bit
        public int ptrKind;       // PTR_* above
        public int ptrArgIndex;   // 1/2/3 = which argN is the pointer to check; 0 = ptrKind is irrelevant
        public int ptrOptional;   // 1 = a NULL (0) pointer is allowed and skips the check entirely
        public int ptrSize;       // PTR_BUF_WRITE only: fixed byte count to validate
    }

    private static SyscallMeta[] Meta;

    private static void SetMeta(int number, int requiredCap, int ptrKind, int ptrArgIndex, int ptrOptional, int ptrSize)
    {
        Meta[number].valid = 1;
        Meta[number].requiredCap = requiredCap;
        Meta[number].ptrKind = ptrKind;
        Meta[number].ptrArgIndex = ptrArgIndex;
        Meta[number].ptrOptional = ptrOptional;
        Meta[number].ptrSize = ptrSize;
    }

    /// <summary>syscall.asm m12_syscall_init_fast_entry: EFER.SCE + STAR/LSTAR/FMASK.</summary>
    [Native(TargetArchitecture.X64, "m12_syscall_init_fast_entry")]
    public static extern void InitFastEntry();

    public static void Initialize()
    {
        Meta = new SyscallMeta[MAX_SYSCALL];

        // Plain syscalls: no capability, no dispatcher-level pointer check
        // (either no pointer argument at all, or - for path/buffer syscalls
        // like SYS_OPEN/SYS_MKDIR/SYS_FAT_* - the handler they call
        // validates its own pointer argument; see this class's doc comment).
        SetMeta(SYS_EXIT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_YIELD, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SEND, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SPAWN, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_PORT_CREATE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_PORT_SEND, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_WAIT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_CLEAR, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_GETPID, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MEMFREE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MEMTOTAL, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_UPTIME, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_GET_STACK_TOP, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_WRITECHAR, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SBRK, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_GETPPID, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SLEEP, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_PROTECT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MMAP, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MUNMAP, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MMAP_FIXED, 0, PTR_NONE, 0, 0, 0);
        SetMeta(M12.Abi.SyscallABI.SYS_GC_MAP, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FORK, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_GETARGC, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_GETARG, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_LINK, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_RENAME, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_EXECVE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_KILL, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SIGNAL, 0, PTR_NONE, 0, 0, 0);
        // SYS_SIGACTION validates its own two pointers (act/oldact) inside
        // Process.SysSigAction - same established pattern as SYS_RECV_SHM's
        // three pointers, since the dispatcher-level PTR_* check only
        // covers a single argument.
        SetMeta(SYS_SIGACTION, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_KILLSIG, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SIGRETURN, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_OPEN, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_READ, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FWRITE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_CLOSE, 0, PTR_NONE, 0, 0, 0);
        // SYS_READDIR(fd, buf, len): a file syscall - Handle() forwards it to
        // the VFS server (Process.FsIsFileSyscall), which lists the FAT
        // directory open on fd (VFS.ReadDir; ENOTDIR for any other fd).
        // Contract: `test ptr` 2501..2508.
        SetMeta(SYS_READDIR, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_LIST, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_READ, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_EXEC, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MKDIR, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_LIST_DIR, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_READ_LEN, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_WRITE_FILE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_DELETE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_RMDIR, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_GETUID, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_GETEUID, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_ERRNO, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_PIPE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_DUP2, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_LSEEK, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FSTAT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_STAT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_LSEEK64, 0, PTR_BUF_WRITE, 2, 0, 8);
        SetMeta(SYS_FSTAT64, 0, PTR_BUF_WRITE, 2, 0, 8);
        SetMeta(SYS_FSTAT_LINUX, 0, PTR_BUF_WRITE, 2, 0, 144);
        SetMeta(SYS_STAT_LINUX, 0, PTR_BUF_WRITE, 2, 0, 144);   // path: PathArgMask
        SetMeta(SYS_GETDENTS64, 0, PTR_NONE, 0, 0, 0);           // buf + len: checked by the VFS server
        SetMeta(SYS_FCNTL, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_OPENAT, 0, PTR_NONE, 0, 0, 0);               // path (arg2): PathArgMask
        SetMeta(SYS_FSTATAT, 0, PTR_BUF_WRITE, 3, 0, 144);       // path (arg2): PathArgMask
        SetMeta(SYS_PIPE2, 0, PTR_NONE, 0, 0, 0);                // fd pair: checked by the VFS server
        SetMeta(SYS_PREAD, 0, PTR_NONE, 0, 0, 0);                // buf + len: checked by the VFS server
        SetMeta(SYS_PATHAT, 0, PTR_NONE, 0, 0, 0);               // paths (arg2, arg3 optional): PathArgMask
        SetMeta(SYS_MSYNC, 0, PTR_NONE, 0, 0, 0);                // no pointer: the VFS server pulls the pages
        SetMeta(SYS_PWRITE, 0, PTR_NONE, 0, 0, 0);               // buf + len: checked by the VFS server
        SetMeta(SYS_CHDIR, 0, PTR_NONE, 0, 0, 0);                // the path: PathArgMask
        SetMeta(SYS_FCHDIR, 0, PTR_NONE, 0, 0, 0);               // an fd: checked by the VFS server
        SetMeta(SYS_FDOP, 0, PTR_NONE, 0, 0, 0);                 // a buffer arg: checked by the VFS server
        SetMeta(SYS_PATHOP, 0, PTR_NONE, 0, 0, 0);               // the path: PathArgMask
        SetMeta(SYS_DEV, 0, PTR_NONE, 0, 0, 0);                  // the block: copied by PCI.Op; each op checks who may
        SetMeta(M12.Abi.SyscallABI.SYS_SOCKCALL, 0, PTR_NONE, 0, 0, 0);   // pointers: the VFS server's checked copies
        SetMeta(M12.Abi.SyscallABI.SYS_NETIO, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_STAT64, 0, PTR_BUF_WRITE, 2, 0, 8); // path (arg1) is validated by VFS.Stat itself
        // path validated here; each argv slot and string by InstallArgv
        SetMeta(SYS_EXECV, 0, PTR_CSTRING, 1, 0, 0);
        SetMeta(SYS_WAITQ_CHECK, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MEM_VERIFY, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SCHED_VERIFY, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FD_INFO, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_WAIT_STATUS, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_VMA_INFO, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_TERM_TEST, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_VERIFY, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FAT_CRASH, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_NOTIFY_WAIT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_IRQ_BIND, Capability.CAP_SYS_RAWIO, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_IOPORT, Capability.CAP_SYS_RAWIO, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MAP_DEVICE, Capability.CAP_SYS_RAWIO, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_CONSOLE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_CAP_GRANT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_WP_TEST, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_UACCESS_TEST, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_FRAME_TEST, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_EXIT_STATUS, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SIGACTION_EX, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SIGPROCMASK, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SIGPENDING, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SIGSUSPEND, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_INVARIANTS, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_VFS, 0, PTR_NONE, 0, 0, 0);   // the VFS server only (Process.FsServe checks the caller)
        SetMeta(SYS_INHERITED_FD, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SET_PENDING_SHARE, 0, PTR_NONE, 0, 0, 0);
        // Adds an address SYS_SPAWN will accept, for every process: global
        // state, so CAP_SYS_ADMIN (no program uses it today).
        SetMeta(SYS_REGISTER_ENTRY, Capability.CAP_SYS_ADMIN, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_CAP_INFO, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SERVICE, 0, PTR_NONE, 0, 0, 0);   // system servers only (Process.Svc)
        SetMeta(SYS_PROCGRP, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_TTY, 0, PTR_NONE, 0, 0, 0);       // forwarded to the VFS server (docs/EN/TTY.md)
        SetMeta(SYS_WAIT_EX, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_EX_HANDLER, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_CHMOD, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_STAT_MODE, 0, PTR_NONE, 0, 0, 0);

        // Shm.cs: SYS_RECV_SHM has three independent pointer args
        // (sender/type/length out-pointers) - the table-driven check above
        // only ever covers one argument per syscall, so (like SYS_OPEN,
        // SYS_MKDIR, and every other multi/handler-specific pointer
        // syscall - see this class's own doc comment) Ipc.RecvShm validates
        // all three itself instead.
        SetMeta(SYS_SHM_CREATE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SHM_DESTROY, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SHM_DETACH, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_SEND_SHM, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_RECV_SHM, 0, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_RECV_SHM_FROM, 0, PTR_NONE, 0, 0, 0);   // its two out-pointers: IPC.RecvShmFrom

        // Privileged syscalls (used to be CheckSyscall's two special-cased ifs).
        SetMeta(SYS_BLK_READ, Capability.CAP_SYS_RAWIO, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_BLK_WRITE, Capability.CAP_SYS_RAWIO, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_MOUNT, Capability.CAP_SYS_ADMIN, PTR_NONE, 0, 0, 0);
        SetMeta(SYS_UNMOUNT, Capability.CAP_SYS_ADMIN, PTR_NONE, 0, 0, 0);

        // The four syscalls that used to hand-check a pointer directly in
        // Handle()'s dispatch chain - now table-driven instead.
        SetMeta(SYS_WRITE, 0, PTR_CSTRING, 1, 0, 0);
        SetMeta(SYS_WRITEERR, 0, PTR_CSTRING, 1, 0, 0);
        // SYS_RECV/SYS_PORT_RECV: the out-sender-pid pointer is optional (0 =
        // caller doesn't want it) - see Ipc.Recv/PortRecv's own callers.
        SetMeta(SYS_RECV, 0, PTR_BUF_WRITE, 1, 1, 4);
        SetMeta(SYS_PORT_RECV, 0, PTR_BUF_WRITE, 2, 1, 4);
        // the combined RPC halves: their out-sender pointer is arg3, optional (IPC.PortCall)
        SetMeta(SYS_PORT_CALL, 0, PTR_BUF_WRITE, 3, 1, 4);
        SetMeta(SYS_PORT_REPLY_RECV, 0, PTR_BUF_WRITE, 3, 1, 4);
        // threads of a C# program: their pointers are checked in NativeThread.cs
        SetMeta(M12.Abi.SyscallABI.SYS_THREAD_CREATE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(M12.Abi.SyscallABI.SYS_THREAD_EXIT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(M12.Abi.SyscallABI.SYS_FUTEX_WAIT, 0, PTR_NONE, 0, 0, 0);
        SetMeta(M12.Abi.SyscallABI.SYS_FUTEX_WAKE, 0, PTR_NONE, 0, 0, 0);
        SetMeta(M12.Abi.SyscallABI.SYS_THREAD_CTL, 0, PTR_NONE, 0, 0, 0);

        Terminal.WriteLine("Syscall: dispatch table ready");
    }

    /// <summary>
    /// Every syscall from ring 3 (syscall.asm). Records which syscall the
    /// process is in (SA_RESTART re-issues an interrupted one), runs it, and
    /// on the way out delivers any signal that became deliverable meanwhile
    /// (Process.AfterSyscall - the result is saved in the context first).
    /// </summary>
    public static int Handle(int number, int arg1, int arg2, int arg3)
    {
        return (int)HandleEntry(number, arg1, arg2, arg3);
    }

    /// <summary>The trap's entry (syscall.asm SYSCALL_BODY, 64-bit plan step
    /// 4.1): the arguments in 64 bits - int 0x80 sign-extends its ints, int
    /// 0x81 passes rcx rdx rbx whole - and the result in 64 bits (rax).</summary>
    public static long HandleEntry(int number, long arg1, long arg2, long arg3)
    {
        if (number >= 0 && number < 290)
            Bkl.HoldFor(10 + number);
        Process.NoteSyscall(Process.GetCurrentId(), number);
        Memory.NoteSyscall(Process.GetCurrentId(), number);
        long r = Dispatch(number, arg1, arg2, arg3);
        Memory.CheckWatch(1);
        return Process.AfterSyscall(r);
    }

    /// <summary>The arguments of call number (sub-operation op = arg1 where it
    /// matters) its handler takes in 64 bits: bit 0 = arg1, 1 = arg2, 2 =
    /// arg3. Any other argument must be an int's sign extension - the handlers
    /// that take ints never see an address cut to its low half. The groups
    /// move here as their handlers take long: step 4.3 the memory calls on an
    /// address (the high window is theirs); step 4.4 the file calls' paths
    /// (copied in here) and the buffers of the calls the VFS server takes
    /// whole (FileBufferArgs).</summary>
    // `test timer` G (PI_SMP 164): SYS_UPTIME of one process as if the machine
    // had been up that much longer - the 24.8-day mark without waiting for it
    private static int uptimeShiftPid = -1;
    private static long uptimeShiftMs;

    /// <summary>PI_SMP 164: the calling process's SYS_UPTIME `seconds` later
    /// from now on (0: as it is). 0.</summary>
    public static int ShiftUptime(int seconds)
    {
        uptimeShiftMs = (long)seconds * 1000;
        uptimeShiftPid = seconds > 0 ? Process.GetCurrentId() : -1;
        return 0;
    }

    public static int WideArgs(int number, long op, long op2)
    {
        // step 4.9: poll's pollfd array / select's read set (SYS_FDOP's
        // sub-operation is arg2), and the Linux socket calls whose second
        // argument is a pointer (SYS_SOCKCALL's arg3; arguments 3-6 travel
        // in the record's 8-byte VR_OTHER / VR_X1..X3). And their path, as for
        // every file call below: statfs and fstatat take both (with
        // only the buffer named, a path above 2 GB would be EFAULT)
        int vw = VfsWideArgs(number, op, op2);
        if (vw != 0)
            return vw | (PathArgMask(number, (int)op) & 7);
        // the address whole; the length too (SYS_PROTECT
        // has none: one page)
        if (number == SYS_MMAP_FIXED || number == SYS_MUNMAP || number == M12.Abi.SyscallABI.SYS_GC_MAP)
            return 1 | 2;
        if (number == SYS_PROTECT || number == SYS_MMAP || number == SYS_SBRK)
            return 1;                    // (SYS_MMAP: the length, arg1; SYS_SBRK: the delta)
        // step 4.6: execv / execve's argv and envp (8-byte pointer arrays,
        // the strings anywhere in the user windows)
        if (number == SYS_EXECV || number == SYS_EXECVE)
            return 1 | 2 | 4;
        if (number == SYS_EXEC)
            return 1;                    // (the path: a Heap.Alloc string is high)
        if (Process.FsIsFileSyscall(number) != 0)
            return (PathArgMask(number, (int)op) & 7) | FileBufferArgs(number);
        return DataPointerArgs(number, op);
    }

    /// <summary>Step 4.9: the arguments of the multi-purpose VFS calls that go
    /// whole into the request record (bit 2 = arg3) - WideArgs lets them
    /// through, the forward (Dispatch) keeps them whole.</summary>
    private static int VfsWideArgs(int number, long op, long op2)
    {
        if (number == SYS_FDOP && (op2 == M12.Abi.SyscallABI.FO_POLL || op2 == M12.Abi.SyscallABI.FO_SELECT
                || op2 == M12.Abi.SyscallABI.FO_STATFS || op2 == M12.Abi.SyscallABI.FO_TRUNCATE))
            return 4;                    // (FO_TRUNCATE: the length whole)
        if (number == M12.Abi.SyscallABI.SYS_SOCKCALL && SockPointerArg(op) != 0)
            return 4;
        // step 4.10 (a Linux program's memory is above 128 GB): statfs's
        // buffer (SYS_PATHOP's sub-operation is arg2 too), fstatat's stat
        // buffer (arg3; the path, arg2, is copied in)
        if (number == M12.Abi.SyscallABI.SYS_PATHOP && (op2 == M12.Abi.SyscallABI.FO_STATFS || op2 == M12.Abi.SyscallABI.FO_TRUNCATE))
            return 4;
        if (number == M12.Abi.SyscallABI.SYS_FSTATAT)
            return 4;
        // `test vfscontract` / `test sock`: SYS_FAT_CRASH 30's buffer (a
        // Heap.Alloc one, in the high window)
        if (number == M12.Abi.SyscallABI.SYS_FAT_CRASH && op == 30)
            return 2;
        return 0;
    }

    /// <summary>1 iff SYS_SOCKCALL's sub-operation op takes a pointer as the
    /// Linux call's second argument (SYS_SOCKCALL's arg3).</summary>
    private static int SockPointerArg(long op)
    {
        if (op == M12.Abi.SyscallABI.SK_BIND || op == M12.Abi.SyscallABI.SK_CONNECT
            || op == M12.Abi.SyscallABI.SK_ACCEPT || op == M12.Abi.SyscallABI.SK_SENDTO
            || op == M12.Abi.SyscallABI.SK_RECVFROM || op == M12.Abi.SyscallABI.SK_SENDMSG
            || op == M12.Abi.SyscallABI.SK_RECVMSG || op == M12.Abi.SyscallABI.SK_GETSOCKNAME
            || op == M12.Abi.SyscallABI.SK_GETPEERNAME)
            return 1;
        return 0;
    }

    /// <summary>Step 4.4: the data pointers of the calls the kernel serves
    /// itself - a string to write, the out-words of a receive, a futex word,
    /// an argv copy's buffer, a thread's stack and TCB, the exception-depth
    /// word. Code addresses (a signal or exception handler, a thread's entry)
    /// stay ints: they are checked against the program's image, below 1 GB.</summary>
    private static int DataPointerArgs(int number, long op)
    {
        if (number == SYS_WRITE || number == SYS_WRITEERR || number == SYS_RECV
            || number == M12.Abi.SyscallABI.SYS_FUTEX_WAIT || number == M12.Abi.SyscallABI.SYS_FUTEX_WAKE)
            return 1;
        if (number == SYS_PORT_RECV || number == SYS_GETARG || number == SYS_EX_HANDLER)
            return 2;
        // the VFS server's record buffer / parameter block (step 5: its memory
        // is above 128 GB too)
        if (number == SYS_VFS)
            return 2;
        if (number == SYS_PORT_CALL || number == SYS_PORT_REPLY_RECV)
            return 4;
        if (number == SYS_RECV_SHM)
            return 7;
        if (number == SYS_RECV_SHM_FROM || number == M12.Abi.SyscallABI.SYS_THREAD_CREATE)
            return 6;
        if (number == M12.Abi.SyscallABI.SYS_THREAD_CTL && (op == M12.Abi.ThreadABI.TC_SET_TCB || op == M12.Abi.ThreadABI.TC_CWD))
            return 2;
        // The sbrk heap is in the high window: the buffers a
        // program takes from Heap.Alloc - SYS_DEV's parameter block, the
        // console's read buffer, the signal calls' sets and actions, the
        // uaccess test's buffer. They were below 1 GB (the heap was), and an
        // int; now one above 128 GB was EFAULT ("no PCI config access").
        if (number == SYS_DEV || number == SYS_UACCESS_TEST
            || (number == SYS_CONSOLE && op == M12.Abi.SyscallABI.CON_READ))
            return 2;
        if (number == SYS_SIGACTION || number == SYS_SIGACTION_EX || number == SYS_SIGPROCMASK)
            return 2 | 4;
        if (number == SYS_SIGPENDING || number == SYS_SIGSUSPEND)
            return 1;
        // `test ipccontract`: PI_PROC 13's address in the child
        if (number == SYS_INVARIANTS && op == M12.Abi.SyscallABI.PI_PROC)
            return 4;
        return 0;
    }

    /// <summary>Step 4.4: the buffer arguments of the file calls the VFS
    /// server takes in 64 bits (the record's VR_A1..A3 are 8 bytes, VOP_COPYIN
    /// / COPYOUT / CHECK take the client address whole). Bit 0 = arg1. Every
    /// other argument stays an int (refused above if it is not one); the
    /// multi-purpose calls (SYS_FDOP, SYS_PATHAT, SYS_SOCKCALL, SYS_TTY ...)
    /// follow with their sub-operations.</summary>
    private static int FileBufferArgs(int number)
    {
        if (number == SYS_READ || number == SYS_FWRITE || number == M12.Abi.SyscallABI.SYS_PREAD
            || number == M12.Abi.SyscallABI.SYS_PWRITE || number == SYS_FSTAT64 || number == SYS_STAT64
            || number == SYS_LSEEK64 || number == M12.Abi.SyscallABI.SYS_STAT_LINUX
            || number == M12.Abi.SyscallABI.SYS_FSTAT_LINUX || number == M12.Abi.SyscallABI.SYS_GETDENTS64
            || number == SYS_READDIR || number == M12.Abi.SyscallABI.SYS_NETIO
            || number == SYS_BLK_READ || number == SYS_BLK_WRITE)
            return 2;                    // (READDIR / NETIO / BLK_*: they were ints, a wide buffer EFAULT)
        if (number == SYS_PIPE || number == M12.Abi.SyscallABI.SYS_PIPE2)
            return 1;
        // the FAT test calls' buffers (step 4.7: a C# program's arrays are
        // above 128 GB) - the path is arg1, copied in
        if (number == SYS_FAT_READ || number == SYS_FAT_LIST_DIR || number == SYS_FAT_READ_LEN
            || number == SYS_FAT_WRITE_FILE)
            return 2;
        if (number == SYS_FAT_LIST)
            return 1;
        return 0;
    }

    private static long Dispatch(int number, long wide1, long wide2, long wide3)
    {
        // 64-bit plan step 4.1: an argument the call does not take whole and
        // that is not an int's sign extension (an address above 2 GB, any
        // upper half - int 0x81 only) is refused, never cut. Step 2 refused it
        // in syscall.asm before the kernel (SYS_WIDE_REFUSED, no longer made).
        int wa = WideArgs(number, wide1, wide2);
        if (((wa & 1) == 0 && wide1 != (int)wide1) || ((wa & 2) == 0 && wide2 != (int)wide2)
            || ((wa & 4) == 0 && wide3 != (int)wide3))
            return Capability.Fail(Capability.EFAULT);
        int arg1 = (int)wide1;
        int arg2 = (int)wide2;
        int arg3 = (int)wide3;
        if (number < 0 || number >= MAX_SYSCALL || Meta[number].valid == 0)
        {
            Terminal.WriteLine("[syscall] unknown");
            return Capability.Fail(Capability.ENOSYS);
        }

        int pid = Process.GetCurrentId();
        UserAccess.EndPathArgs();

        // POSIX: deny → errno set, return -1. pid<0 (boot-time/kernel-only
        // calls, no process yet) always passes, matching the old
        // Capability.CheckSyscall's "if (pid < 0) return 0;" exactly.
        int reqCap = Meta[number].requiredCap;
        if (reqCap != 0 && pid >= 0 && Capability.Has(pid, reqCap) == 0)
            return Capability.Fail(Capability.EPERM);
        // Multi-purpose syscalls whose destructive sub-operations need a
        // capability the read-only ones do not (OpCap).
        int opCap = OpCap(number, arg1);
        if (opCap != 0 && pid >= 0 && Capability.Has(pid, opCap) == 0)
            return Capability.Fail(Capability.EPERM);

        // Path arguments: copied into kernel buffers here, ONCE (one fault-
        // safe pass, UserCopy.CopyStringFromUser), and the handler gets the
        // kernel copy's address instead of the user pointer. The path code
        // then parses memory the process cannot change under it - no
        // validate-then-reread (double fetch) of user memory. A bad pointer,
        // or no NUL within UserAccess.MaxStringLen, is EFAULT before the
        // handler runs. See PathArgMask for which arguments are paths.
        int pm = PathArgMask(number, arg1);
        if (pm != 0 && pid >= 0)
        {
            int slot = 0;
            if ((pm & 1) != 0)
            {
                arg1 = CopyInPath(wide1, slot, pm & 16);
                if (arg1 == -1)
                    return Capability.Fail(Capability.EFAULT);
                slot = slot + 1;
            }
            if ((pm & 2) != 0)
            {
                arg2 = CopyInPath(wide2, slot, pm & 32);
                if (arg2 == -1)
                    return Capability.Fail(Capability.EFAULT);
                slot = slot + 1;
            }
            if ((pm & 4) != 0)
            {
                arg3 = CopyInPath(wide3, slot, pm & 64);
                if (arg3 == -1)
                    return Capability.Fail(Capability.EFAULT);
            }
        }

        int ptrArgIndex = Meta[number].ptrArgIndex;
        if (ptrArgIndex != 0)
        {
            long ptrVal = ptrArgIndex == 1 ? wide1 : (ptrArgIndex == 2 ? wide2 : wide3);
            int mustCheck = 1;
            if (Meta[number].ptrOptional != 0 && ptrVal == 0)
                mustCheck = 0;
            // A path argument was already copied in (and validated) above:
            // the value is now the kernel copy, not a user pointer.
            if ((pm & (1 << (ptrArgIndex - 1))) != 0)
                mustCheck = 0;
            if (mustCheck != 0)
            {
                if (Meta[number].ptrKind == PTR_CSTRING)
                {
                    if (UserAccess.IsValidUserCString(ptrVal) == 0)
                        return Capability.Fail(Capability.EFAULT);
                }
                else if (Meta[number].ptrKind == PTR_BUF_WRITE)
                {
                    // SECURITY: these two (SYS_RECV/SYS_PORT_RECV's out-sender
                    // pointer) write INTO user memory - requires Writable, not
                    // just Present+User. See docs/EN/RegressionTestTable.md's P0
                    // security section on this exact class of bug.
                    if (UserAccess.IsValidUserBufferForWrite(ptrVal, Meta[number].ptrSize) == 0)
                        return Capability.Fail(Capability.EFAULT);
                }
            }
        }

        // Deferred child cleanup is performed only after the parent is back
        // in its own address space.
        Process.ReapPending(pid);

        // File syscalls belong to the user-space VFS server: forwarded, the
        // caller blocks until it replies (Process/ProcessFs.cs).
        // the network service's side of the sockets: the stack the PCI manager named
        if (number == M12.Abi.SyscallABI.SYS_NETIO && PCI.IsNetStack(pid) == 0)
            return Capability.Fail(Capability.EPERM);
        if (Process.FsIsFileSyscall(number) != 0)
        {
            // a buffer the server takes whole goes whole (step 4.4); a path is
            // the kernel copy's address now, every other argument an int
            int fb = (FileBufferArgs(number) | VfsWideArgs(number, wide1, wide2)) & ~pm;
            return Process.FsForward(number, (fb & 1) != 0 ? wide1 : arg1, (fb & 2) != 0 ? wide2 : arg2,
                (fb & 4) != 0 ? wide3 : arg3, pm, M12.Abi.SyscallABI.VK_REQ);
        }

        if (number == SYS_WRITE)
        {
            // Returns the bytes taken; the user stub (m12_sys_write) yields
            // and resubmits the rest - console stream backpressure. A
            // redirected stdout (fd 1 open in the VFS server) goes there.
            if (Process.FsStdioRedirected(1) != 0)
                return Process.FsForward(number, wide1, arg2, arg3, 0, M12.Abi.SyscallABI.VK_REQ);
            return UserDriver.WriteUserString(wide1);
        }

        if (number == SYS_EXIT)
        {
            Process.ExitCurrent();
            return 0;
        }

        // Same teardown as SYS_EXIT, but the process's exit code is the
        // caller's arg1 instead of 0 (the parent reads it through
        // SYS_WAIT_STATUS after Wait). Never returns.
        if (number == SYS_EXIT_STATUS)
        {
            Process.ExitCurrentWith(arg1);
            return 0;
        }

        if (number == SYS_YIELD)
        {
            Process.Yield();
            return 0;
        }

        if (number == SYS_SEND)
            return IPC.Send(Process.SlotOfUserPid(arg1), arg2);

        if (number == SYS_RECV)
            return IPC.Recv(wide1, arg2);

        if (number == SYS_SPAWN)
        {
            Process.FsBarrier(number);
            int spid = Process.Spawn(arg1);
            if (spid >= 0)
                Process.FsOnSpawn(spid);
            return Process.UserPidOfSlot(spid);
        }
        if (number == SYS_PORT_CREATE)
            return IPC.PortCreate();

        if (number == SYS_PORT_SEND)
            return IPC.PortSend(arg1, arg2);

        if (number == SYS_PORT_RECV)
            return IPC.PortRecv(arg1, wide2);

        // arg1 = the send port << 16 + the receive port (16 bits each)
        if (number == SYS_PORT_CALL)
            return IPC.PortCall((arg1 >> 16) & 0xFFFF, arg2, arg1 & 0xFFFF, wide3, 0);
        if (number == SYS_PORT_REPLY_RECV)
            return IPC.PortCall((arg1 >> 16) & 0xFFFF, arg2, arg1 & 0xFFFF, wide3, 1);

        if (number == SYS_WAIT)
            return Process.Wait(Process.SlotOfUserPid(arg1));
        if (number == SYS_WAIT_EX)
            return Process.WaitEx(Process.SlotOfUserPid(arg1), arg2);
        if (number == SYS_EX_HANDLER)
            return Process.SetExHandler(arg1, wide2);


        if (number == SYS_CLEAR)
        {
            // ESC[2J ESC[H for the console driver (it renders, not the kernel)
            UserDriver.WriteByte(27);
            UserDriver.WriteByte(91);
            UserDriver.WriteByte(50);
            UserDriver.WriteByte(74);
            UserDriver.WriteByte(27);
            UserDriver.WriteByte(91);
            UserDriver.WriteByte(72);
            return 0;
        }

        if (number == SYS_GETPID)
            return Process.PidOfSlot(Process.GetCurrentId());

        if (number == SYS_MEMFREE)
        {
            KernelStacks.FreeAllReleased();      // a just-reaped child's stack (and those waiting for their shootdown): free memory is exact
            return Memory.FreeFrameCount();
        }
        if (number == SYS_MEMTOTAL)
            return Memory.InstalledFrames;

        // all 64 bits (both doors give the program the whole rax): it was
        // cut to an int, negative after 24.8 days
        if (number == SYS_UPTIME)
            return Clock.NowMs() + (Process.GetCurrentId() == uptimeShiftPid ? uptimeShiftMs : 0);

        if (number == SYS_GET_STACK_TOP)
            return Process.GetUserStackTop();

        if (number == SYS_WRITECHAR)
        {
            if (Process.FsStdioRedirected(1) != 0)
                return Process.FsForward(number, arg1, arg2, arg3, 0, M12.Abi.SyscallABI.VK_REQ);
            return UserDriver.WriteByte(arg1 & 255);   // 0 = stream full, the stub retries
        }

        if (number == SYS_SBRK)
            return Process.Sbrk(wide1);                  // the delta and the break whole

        if (number == SYS_GETPPID)
            return Process.UserPidOfSlot(Process.GetPpid());

        if (number == SYS_SLEEP)
            return Process.Sleep(arg1);

        // (the GC range: Process.ProtectRange and VMA.Munmap refuse it, EPERM,
        // for this door and the LAL's alike)
        if (number == SYS_PROTECT)
            return Process.Protect(wide1, arg2);         // the address whole (WideArgs)

        // the lengths whole (they were ints, at most 2 GiB)
        if (number == SYS_MMAP)
            return VMA.Mmap(wide1, arg2, arg3);

        if (number == SYS_MUNMAP)
            return VMA.Munmap(wide1, wide2);

        // MAP_FIXED_NOREPLACE, the address whole, and so the result (the high
        // window - step 4.3); not in the GC range: SYS_GC_MAP is the runtime's
        if (number == SYS_MMAP_FIXED)
            return VMA.MmapFixed(wide1, wide2, arg3, 1);
        if (number == M12.Abi.SyscallABI.SYS_GC_MAP)
            return VMA.GcMap(wide1, wide2);
        if (number == M12.Abi.SyscallABI.SYS_FUTEX_WAIT)
            return Process.NativeFutexWait(wide1, arg2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_FUTEX_WAKE)
            return Process.NativeFutexWake(wide1, arg2);
        if (number == M12.Abi.SyscallABI.SYS_THREAD_CTL)
            return Process.ThreadControl(arg1, wide2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_THREAD_CREATE)
            return Process.CreateNativeThread(arg1, wide2, wide3);
        if (number == M12.Abi.SyscallABI.SYS_THREAD_EXIT)
            return Process.ExitNativeThread();

        if (number == SYS_FORK)
        {
            Process.FsBarrier(number);
            return Process.UserPidOfSlot(Process.Fork());
        }

        if (number == SYS_KILL)
            return Process.Kill(Process.SlotOfUserPid(arg1));

        if (number == SYS_SIGNAL)
            return Process.SysSignal(arg1, arg2);
        if (number == SYS_SIGACTION)
            return Process.SysSigAction(arg1, wide2, wide3);
        if (number == SYS_KILLSIG)
            return Process.SendSignal(Process.SlotOfUserPid(arg1), arg2);
        if (number == SYS_SIGRETURN)
            return Process.SigReturn();

        if (number == SYS_EXEC || number == SYS_EXECV || number == SYS_EXECVE)
            return Exec(number, arg1, wide2, wide3, pm);

        if (number == SYS_MEM_VERIFY)
            return Memory.Verify();

        if (number == SYS_WAITQ_CHECK)
            return Process.CheckWaitInvariants();

        if (number == SYS_VFS)
            return Process.FsServe(arg1, wide2);

        if (number == SYS_NOTIFY_WAIT)
            return Process.NotifyWait(arg1);
        if (number == SYS_DEV)
            return PCI.Op(arg1, wide2);
        if (number == SYS_IRQ_BIND)
            return UserDriver.IrqBind(arg1);
        if (number == SYS_IOPORT)
            return UserDriver.PortIo(arg1, arg2, arg3);
        if (number == SYS_MAP_DEVICE)
            return VMA.MapDevice((long)(uint)arg1 | ((long)(uint)arg3 << 32), arg2);   // arg3: the address's high half (a framebuffer above 4 GB)
        if (number == SYS_CONSOLE)
            return UserDriver.Console(arg1, arg2, arg3, wide2);
        if (number == SYS_CAP_GRANT)
            return Capability.Grant(Process.SlotOfUserPid(arg1), arg2);
        if (number == SYS_CAP_INFO)
            return Capability.Info(arg1, Process.SlotOfUserPid(arg2), arg3);
        if (number == SYS_SERVICE)
            return Process.Svc(arg1, arg2, arg3);
        if (number == SYS_PROCGRP)
            return Process.ProcGrp(arg1, arg2, arg3);

        if (number == SYS_WP_TEST)
            return WpTest(arg1, arg2, arg3);
        if (number == SYS_UACCESS_TEST)
            return UaccessTest(arg1, wide2, arg3);
        if (number == SYS_FRAME_TEST)
            return FrameTest(arg1, arg2);
        if (number == SYS_SIGACTION_EX)
            return Process.SysSigActionEx(arg1, wide2, wide3);
        if (number == SYS_SIGPROCMASK)
            return Process.SysSigProcMask(arg1, wide2, wide3);
        if (number == SYS_SIGPENDING)
            return Process.SysSigPending(wide1);
        if (number == SYS_SIGSUSPEND)
            return Process.SysSigSuspend(wide1);
        if (number == SYS_INVARIANTS)
            return Invariants(arg1, arg2, arg3, wide3);

        if (number == SYS_TERM_TEST)
            return Terminal.SelfTest();

        if (number == SYS_VMA_INFO)
            return VmaInfo(arg1);

        if (number == SYS_WAIT_STATUS)
            return Process.LastWaitStatusOf(Process.GetCurrentId());

        if (number == SYS_SCHED_VERIFY)
        {
            if (arg1 == 1)
                return Scheduler.VerifyViolationTotal();
            if (arg1 == 2)
                return Scheduler.VerifyRunCount();
            if (arg1 == 3)
                return KernelStacks.HighWater();      // deepest kernel stack use, bytes
            if (arg1 == 4)
                return KernelStacks.CheckCanaries();  // smashed canaries right now
            if (arg1 == 99 && KernelStacks.OverflowSelfTest != 0)
                return KernelStacks.Burn(0);          // debug build only - see there
            return Scheduler.Verify();
        }

        if (number == SYS_GETARGC)
            return Process.GetArgc();

        if (number == SYS_GETARG)
            return Process.GetArg(arg1, wide2, arg3);

        if (number == SYS_GETUID)
            return Capability.GetUid(Process.GetCurrentId());

        if (number == SYS_GETEUID)
            return Capability.GetEuid(Process.GetCurrentId());

        if (number == SYS_ERRNO)
            return Capability.GetErrno(Process.GetCurrentId());

        if (number == SYS_WRITEERR)
        {
            if (Process.FsStdioRedirected(2) != 0)
                return Process.FsForward(number, wide1, arg2, arg3, 0, M12.Abi.SyscallABI.VK_REQ);
            return UserDriver.WriteUserString(wide1);
        }

        if (number == SYS_REGISTER_ENTRY)
        {
            Process.RegisterEntry(arg1);
            return 0;
        }

        if (number == SYS_SHM_CREATE)
            return SHM.ShmCreate(arg1);

        if (number == SYS_SHM_DESTROY)
            return SHM.ShmDestroy(arg1);

        if (number == SYS_SHM_DETACH)
            return SHM.Detach(arg1);

        if (number == SYS_SEND_SHM)
            return IPC.SendShm(Process.SlotOfUserPid(arg1), arg2, arg3);

        if (number == SYS_RECV_SHM)
            return IPC.RecvShm(wide1, wide2, wide3);

        if (number == SYS_RECV_SHM_FROM)
            return IPC.RecvShmFrom(arg1, wide2, wide3);

        Terminal.WriteLine("[syscall] Unknown");
        return Capability.Fail(Capability.ENOSYS);
    }

    /// <summary>
    /// exec (spawn by path), execv (spawn with argv) and execve (replace in
    /// place). The file is read by the VFS server: the first pass forwards
    /// the call (VK_EXEC), the server stages the image in the ELF load
    /// window and re-issues this syscall, and the second pass loads it here
    /// exactly as before. A spawned child gets its fds from the server
    /// (FsOnSpawn - inherited fd).
    /// </summary>
    private static int Exec(int number, int arg1, long arg2, long arg3, int pm)
    {
        if (number != SYS_EXECVE)
            Process.FsBarrier(number);
        long argv = 0;
        if (number != SYS_EXEC)
            argv = arg2;
        // execv / execve: arg3 = envp (8-byte pointers since step 4.6; 0 =
        // the default environment) - for both stagings of this call
        Process.SetNativeEnvp(number != SYS_EXEC ? arg3 : 0);
        int argErr = Process.ExecArgsError(arg1, argv);
        if (argErr != 0)
        {
            Process.SetNativeEnvp(0);
            return Capability.Fail(argErr);
        }
        if (Process.FsImageReady() == 0)
        {
            Process.SetNativeEnvp(0);
            return Process.FsForward(number, arg1, arg2, arg3, pm, M12.Abi.SyscallABI.VK_EXEC);
        }
        int r;
        if (number == SYS_EXECVE)
            r = Process.Execve(arg1, argv);
        else
            r = Process.SpawnFromPath(arg1, argv);
        Process.SetNativeEnvp(0);
        Process.FsDropImage();
        if (r >= 0 && number != SYS_EXECVE)
        {
            Process.FsOnSpawn(r);
            r = Process.UserPidOfSlot(r);
        }
        return r;
    }

    /// <summary>
    /// Which arguments of syscall `number` are path strings the dispatcher
    /// copies in (Handle): bit 0/1/2 = arg1/arg2/arg3, bit 4/5/6 = that
    /// argument may be NULL (passed through as 0). At most
    /// UserAccess.PATH_ARGS paths per call. execv/execve's argv strings are
    /// not here: InstallArgv copies them into the kernel's own argv store.
    /// </summary>
    private static int PathArgMask(int number, int arg1)
    {
        if (number == SYS_OPEN || number == SYS_STAT || number == SYS_STAT64 || number == SYS_STAT_LINUX
            || number == SYS_CHMOD || number == SYS_STAT_MODE || number == SYS_CHDIR || number == SYS_PATHOP
            || number == SYS_MKDIR || number == SYS_FAT_RMDIR || number == SYS_FAT_DELETE
            || number == SYS_FAT_READ || number == SYS_FAT_READ_LEN || number == SYS_FAT_WRITE_FILE
            || number == SYS_EXEC || number == SYS_EXECV || number == SYS_EXECVE
            || number == SYS_MOUNT || number == SYS_UNMOUNT)
            return 1;
        if (number == SYS_OPENAT || number == SYS_FSTATAT)
            return 2;                            // the path is arg2 (arg1: the directory fd)
        if (number == SYS_FAT_LIST_DIR)
            return 1 | 16;                       // NULL = the root directory
        if (number == SYS_PATHAT)
            return 2 | 4 | 64;                  // path1, path2 (rename only; NULL otherwise)
        if (number == SYS_RENAME || number == SYS_LINK)
            return 1 | 2;
        // fsck fault injection (FatVerify what 20..): two optional paths
        if (number == SYS_FAT_VERIFY && arg1 >= 20 && arg1 < 20 + M12.Abi.SyscallABI.FSCK_KINDS)
            return 2 | 4 | 32 | 64;
        return 0;
    }

    /// <summary>
    /// The capability a sub-operation of a multi-purpose syscall needs on
    /// top of Meta's per-syscall requirement (0 = none). Only the ops that
    /// change state another process depends on are gated; their read-only
    /// siblings (counters, a quiet fsck run) stay open to everyone:
    ///   SYS_FAT_CRASH 0/1 - arm a simulated power cut / remount the volume;
    ///   SYS_FAT_CRASH 5/6 - make the FAT32 server crash / hang (restart test);
    ///   SYS_FAT_CRASH 9/10 - hold FAT32's transactions short (crashfs' early
    ///   commits) / write and read back the disk past LBA28 (`test lba48`);
    ///   SYS_FAT_CRASH 12 - make the disk driver fail a read / write (`test fserr`);
    ///   SYS_FAT_CRASH 16 - VFS drops its unheld dentries and inode metadata (`test fserr` F);
    ///   SYS_FAT_CRASH 17 - the disk driver runs its port recovery cases (`test ahci`);
    ///   SYS_FAT_CRASH 18 - the disk driver's process crashes and comes back (`test ahci`);
    ///   SYS_FAT_CRASH 19 - a disk command hangs (`test ahci`);
    ///   SYS_FAT_CRASH 20 - the RamFS server crashes (restart test);
    ///   SYS_FAT_CRASH 23 - an empty file loses its cluster (`test vfscontract`);
    ///   SYS_FAT_CRASH 25 / 26 - a read of the kept files' directory fails / their walk now (`test fserr` G);
    ///   SYS_FAT_CRASH 27 - no free cluster + a stale error mark (`test vfscontract`);
    ///   SYS_FAT_CRASH 28 - an RPC channel's first step fails and is retried (`test vfscontract`);
    ///   SYS_FAT_CRASH 29 - VFS counts its free shm attach slots by filling them (takes shm objects for a moment);
    ///   (13 / 14 - the failures fired, FAT32's corrupt / read-error marks; 21 / 22 / 24 - the kept files, freed, walks a failure stopped: open);
    ///   SYS_FAT_VERIFY 20+ - inject on-disk corruption (30 = undo it);
    ///   SYS_SCHED_VERIFY 99 - deliberate kernel-stack overflow (debug).
    /// </summary>
    private static int OpCap(int number, int arg1)
    {
        if (number == SYS_FAT_CRASH && (arg1 == 0 || arg1 == 1 || arg1 == 5 || arg1 == 6 || arg1 == 9 || arg1 == 10 || arg1 == 12 || arg1 == 16 || arg1 == 17 || arg1 == 18 || arg1 == 19 || arg1 == 20
            || arg1 == 23 || arg1 == 25 || arg1 == 26 || arg1 == 27 || arg1 == 28 || arg1 == 29 || arg1 == 30))
            return Capability.CAP_SYS_ADMIN;
        if (number == SYS_FAT_VERIFY && arg1 >= 20)
            return Capability.CAP_SYS_ADMIN;
        if (number == SYS_SCHED_VERIFY && arg1 == 99)
            return Capability.CAP_SYS_ADMIN;
        return 0;
    }

    /// <summary>Copy one user path into kernel path buffer `slot`: the
    /// buffer's address, 0 for an allowed NULL, or -1 (EFAULT: unreadable,
    /// or no NUL within UserAccess.MaxStringLen bytes).</summary>
    private static int CopyInPath(long userPath, int slot, int nullAllowed)
    {
        if (userPath == 0 && nullAllowed != 0)
            return 0;
        long buf = UserAccess.PathArgBuffer(slot);
        if (buf == 0)
            return -1;
        if (UserCopy.CopyStringFromUser(buf, userPath, UserAccess.PATH_ARG_SIZE) < 0)
            return -1;
        UserAccess.MarkPathArg(buf);
        return (int)buf;
    }

    /// <summary>SYS_INVARIANTS - see its constant above. Read-only.</summary>
    private static int Invariants(int op, int a, int b, long bw)
    {
        if (op == M12.Abi.SyscallABI.PI_CHECK)
            return Process.CheckWaitInvariants() + Scheduler.Verify() + Process.ReapsInUse() + Bkl.Cr3Wrong();
        if (op == M12.Abi.SyscallABI.PI_FORKS)
            return Process.ForkChecks();
        if (op == M12.Abi.SyscallABI.PI_FORK_BUGS)
            return Process.ForkBugs();
        if (op == M12.Abi.SyscallABI.PI_DOUBLE_WAKES)
            return Process.DoubleWakes();
        if (op == M12.Abi.SyscallABI.PI_RET_BUGS)
            return Process.WakeReturnBugs();
        if (op == M12.Abi.SyscallABI.PI_MSG_SENT)
            return IPC.MessagesSent();
        if (op == M12.Abi.SyscallABI.PI_MSG_DELIVERED)
            return IPC.MessagesDelivered();
        if (op == M12.Abi.SyscallABI.PI_SIG_REJECTS)
            return Process.SignalFrameRejects();
        if (op == M12.Abi.SyscallABI.PI_NOTE_ALARM)
            return Process.SvcTestNotice(0, a, b);
        if (op == M12.Abi.SyscallABI.PI_NOTE_DEAD)
            return Process.SvcTestNotice(1, a, b);
        if (op == M12.Abi.SyscallABI.PI_SVC_PORT)
            return Process.SvcPortOf(a);
        if (op == M12.Abi.SyscallABI.PI_LAST_FAULT)
            return Process.LastFault(a);
        if (op == M12.Abi.SyscallABI.PI_ENTROPY)
            return Entropy.Status(a);
        if (op == M12.Abi.SyscallABI.PI_LAL_ENOSYS)
            return Process.LalMissing(a);
        if (op == M12.Abi.SyscallABI.PI_PC_FAULT)
            return PageCache.InjectFailures(a);
        if (op == M12.Abi.SyscallABI.PI_REALTIME)
            return (int)(RTC.NowMs() / 1000);
        if (op == M12.Abi.SyscallABI.PI_IRQ)
            return InterruptController.Info(a, b);
        if (op == M12.Abi.SyscallABI.PI_PROC)
            return Process.RegistryInfo(a, bw);       // (13: an address, whole)
        if (op == M12.Abi.SyscallABI.PI_SMP)
            return SMP.Info(a, b);
        if (op == M12.Abi.SyscallABI.PI_PC_WRAP)
            return PageCache.WrapSelfTest(a);
        if (op == M12.Abi.SyscallABI.PI_SPIN)
            return SpinLock.Info(a, b);
        if (op == M12.Abi.SyscallABI.PI_PC_SLOW)
            return PageCache.InjectDelays(a);
        if (op == M12.Abi.SyscallABI.PI_PC_COPYFAIL)
            return PageCache.InjectCopyFailures(a);
        if (op == M12.Abi.SyscallABI.PI_KGC)
            return KernelGcTest.Run(a);
        return Capability.Fail(Capability.EINVAL);
    }

    /// <summary>SYS_FRAME_TEST - see its constant above. Not privileged:
    /// the self-test leaves the allocator exactly as it found it.</summary>
    private static int FrameTest(int op, int arg)
    {
        if (op == M12.Abi.SyscallABI.FT_SELFTEST)
            return Memory.SelfTest();
        if (op == M12.Abi.SyscallABI.FT_REFUSED)
            return Memory.SelfTestRefused();
        if (op == M12.Abi.SyscallABI.FT_BUGS)
            return Memory.FrameBugCount();
        if (op == M12.Abi.SyscallABI.FT_LAST)
            return Memory.FrameBugLast();
        if (op == M12.Abi.SyscallABI.FT_FREE)
        {
            KernelStacks.FreeAllReleased();
            return Memory.FreeFrameCount();
        }
        if (op == M12.Abi.SyscallABI.FT_LAST_PHYS)
            return (int)Memory.FrameBugLastPhysical();
        if (op == M12.Abi.SyscallABI.FT_OUTSIDE_RAM)
            return Memory.FreeOutsideRam(arg);
        if (op == M12.Abi.SyscallABI.FT_SIGFAIL)
        {
            VMA.FailNextSignalPages(arg);
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    private static long uaTestBuf;   // one kernel frame for SYS_UACCESS_TEST

    /// <summary>
    /// SYS_UACCESS_TEST - see its constant above. Calls UserCopy's
    /// primitives with nothing in front of them: no IsValidUser* check, no
    /// COW pre-resolve. That is exactly where a syscall stands when the
    /// mapping changed after its early checks (the TOCTOU case): the copy
    /// alone must give the right answer - data, EFAULT, COW split - and
    /// never a kernel fault. Not privileged: it touches only the caller's
    /// own user windows (UserCopy's range check) and a kernel buffer.
    /// </summary>
    private static int UaccessTest(int op, long addr, int len)
    {
        if (uaTestBuf == 0)
            uaTestBuf = Memory.AllocFrame();
        if (uaTestBuf == 0)
            return Capability.Fail(Capability.ENOMEM);
        if (op == M12.Abi.SyscallABI.UA_FAULTS)
            return UserAccess.UaccessFaults();
        if (op == M12.Abi.SyscallABI.UA_STRLEN)
        {
            int n = UserCopy.StrLenUser(addr);
            if (n < 0)
                return Capability.Fail(Capability.EFAULT);
            return n;
        }
        if (op == M12.Abi.SyscallABI.UA_STRCPY)
        {
            int s = UserCopy.CopyStringFromUser(uaTestBuf, addr, 64);
            if (s == UserCopy.FAULT)
                return Capability.Fail(Capability.EFAULT);
            return s;
        }
        if (len < 0 || len > Memory.FrameSize)
            return Capability.Fail(Capability.EINVAL);
        if (op == M12.Abi.SyscallABI.UA_COPY_TO)
        {
            int i = 0;
            while (i < len)
            {
                Memory.WriteU32(uaTestBuf + i, -1515870811);   // 0xA5A5A5A5
                i = i + 4;
            }
            if (UserCopy.CopyToUser(addr, uaTestBuf, len) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            return 0;
        }
        if (op == M12.Abi.SyscallABI.UA_COPY_FROM)
        {
            if (UserCopy.CopyFromUser(uaTestBuf, addr, len) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            int sum = 0;
            int j = 0;
            while (j < len)
            {
                sum = sum + Memory.ReadU8(uaTestBuf + j);
                j = j + 1;
            }
            return sum;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    private static int wpProbeFaults;

    /// <summary>One ring-0 byte store to addr whose page fault is recovered
    /// (x64.asm + isr.asm's one-entry exception table): 0 = written,
    /// 1 = faulted. Proves that CR0.WP stops the
    /// kernel at a read-only page. Any other faulting kernel store panics.</summary>
    [Native(TargetArchitecture.X64, "m12_x64_wp_probe_write")]
    private static extern int WpProbeWrite(int addr, int value);

    /// <summary>
    /// SYS_WP_TEST - see its constant above. WP_PROBE does ONE ring-0 byte
    /// store into the caller's own page, the way a buggy kernel path that
    /// bypassed UserCopy would: with CR0.WP=1 it must fault on a read-only,
    /// copy-on-write or code page (recovered by isr.asm's one-entry
    /// exception table, returns 1) and go through on a writable one
    /// (returns 0). Refused (EPERM) while WP is off - there the store would
    /// land in a shared COW frame - and EFAULT unless addr is a Present
    /// user page of the caller (never kernel memory). Not privileged: it
    /// can write nothing the caller could not write itself.
    /// </summary>
    private static int WpTest(int op, int addr, int value)
    {
        int wp = 0;
        if ((X64.ReadCR0() & Paging.CR0_WP) != 0)
            wp = 1;
        if (op == M12.Abi.SyscallABI.WP_STATUS)
            return wp;
        if (op == M12.Abi.SyscallABI.WP_PROBE_FAULTS)
            return wpProbeFaults;
        if (op == M12.Abi.SyscallABI.WP_TABLE_FRAMES)
            return AddressSpace.TableFrames(X64.ReadCR3());
        if (op != M12.Abi.SyscallABI.WP_PROBE && op != M12.Abi.SyscallABI.WP_IS_COW)
            return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserBuffer(addr, 1) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (op == M12.Abi.SyscallABI.WP_IS_COW)
            return Paging.IsCowPage(addr);
        if (wp == 0)
            return Capability.Fail(Capability.EPERM);
        int faulted = WpProbeWrite(addr, value & 255);
        if (faulted != 0)
            wpProbeFaults = wpProbeFaults + 1;
        return faulted;
    }

    /// <summary>SYS_VMA_INFO - see its constant above.</summary>
    private static long VmaInfo(int what)
    {
        int self = Process.GetCurrentId();
        if (what == 0)
            return VMA.VerifyAll(VMA.OP_QUERY);
        if (what == 1)
            return VMA.ViolationTotal();
        if (what == 2)
            return VMA.SelfTest();
        if (what == 3)
            return VMA.RowCount(self);
        if (what >= 10 && what < 10 + VMA.OP_COUNT)
            return VMA.CheckCount(what - 10);
        // row i: base + i, one range of 0x10000 per field (rows grow on demand,
        // up to VMA.VMA_LIMIT)
        int rs = M12.Abi.SyscallABI.VMA_ROW_START, re = M12.Abi.SyscallABI.VMA_ROW_END, rp = M12.Abi.SyscallABI.VMA_ROW_PROT;
        if (what >= rs && what < rs + VMA.RowsPerProc)
            return VMA.RowField(self, what - rs, 0);
        if (what >= re && what < re + VMA.RowsPerProc)
            return VMA.RowField(self, what - re, 1);
        if (what >= rp && what < rp + VMA.RowsPerProc)
            return VMA.RowField(self, what - rp, 2);
        return Capability.Fail(Capability.EINVAL);
    }
}
