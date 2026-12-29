using M12.Compiler.Core;

namespace M12.User;

/// <summary>
/// User-mode syscall API (int 0x80, 0x81): routines of user_sys.asm
/// </summary>
public static class Sys
{
    // Raw output syscalls - the transport Console (Runtime/Console.cs) is
    // built on. Programs print through Console, never through these directly.
    // A string is UTF-16; what leaves the program is UTF-8 (M12.CoreLib's
    // Utf8). A text of up to 1023 bytes is one system call.
    public static void Write(string s) { WriteText(s, 0); }
    public static void WriteErr(string s) { WriteText(s, 1); }
    /// <summary>NUL-terminated UTF-8 bytes to stdout / stderr.</summary>
    [Native(TargetArchitecture.X64, "m12_sys_write")]
    public static extern void WritePtr(nint text);
    [Native(TargetArchitecture.X64, "m12_sys_writeerr")]
    public static extern void WriteErrPtr(nint text);

    private static unsafe void WriteText(string s, int err)
    {
        if (s == null)
            return;
        byte* buf = stackalloc byte[1024];
        int from = 0;
        while (from < s.Length)
        {
            int n = M12.CoreLib.Utf8.Encode(s, ref from, buf, 1023);
            WriteBytes(buf, n, err);
        }
    }

    /// <summary>count bytes at buf to stdout (err 1: stderr); buf[count] is
    /// written too. The system calls take NUL-terminated text: a NUL in it
    /// goes by itself.</summary>
    internal static unsafe void WriteBytes(byte* buf, int count, int err)
    {
        buf[count] = 0;
        int i = 0;
        while (true)
        {
            int start = i;
            while (buf[i] != 0)
                i = i + 1;
            if (i > start && err != 0)
                WriteErrPtr((nint)(buf + start));
            else if (i > start)
                WritePtr((nint)(buf + start));
            if (i >= count)
                return;
            if (err != 0)
                FWrite(2, (nint)(buf + i), 1);
            else
                WriteChar(0);
            i = i + 1;
        }
    }

    // the longest path (with its NUL) a program hands to the kernel
    // (Process.FS_PATH_MAX)
    private const int PathMax = 4096;

    // path as UTF-8 bytes at z; its address, or 0 - which every system call
    // refuses with EFAULT - for null, a path that is too long or one with a NUL
    // character in it (cut there it would name another file)
    private static unsafe nint PathZ(string path, byte* z)
    {
        if (path == null || M12.CoreLib.Utf8.CopyZ(path, z, PathMax) < 0)
            return 0;
        return (nint)z;
    }

    [Native(TargetArchitecture.X64, "m12_sys_writechar")]
    public static extern void WriteChar(int c);
    [Native(TargetArchitecture.X64, "m12_sys_exit")]
    public static extern void Exit();
    /// <summary>SYS_EXIT with an explicit exit code (SYS_EXIT_STATUS), read
    /// back by the parent through WaitStatus() after Wait(). Never returns.
    /// `test all` uses it so each test process reports its verdict
    /// (EXIT_PASSED / EXIT_FAILED) to the runner.</summary>
    [Native(TargetArchitecture.X64, "m12_sys_exit_status")]
    public static extern void ExitStatus(int status);
    [Native(TargetArchitecture.X64, "m12_sys_yield")]
    public static extern void Yield();
    [Native(TargetArchitecture.X64, "m12_sys_fork")]
    public static extern int Fork();
    [Native(TargetArchitecture.X64, "m12_sys_send")]
    public static extern int Send(int pid, int data);
    [Native(TargetArchitecture.X64, "m12_sys_recv")]
    public static extern int Recv(nint outSenderPtr);
    [Native(TargetArchitecture.X64, "m12_sys_spawn")]
    public static extern int Spawn(int entry);
    [Native(TargetArchitecture.X64, "m12_sys_inherited_fd")]
    public static extern int InheritedFd();
    [Native(TargetArchitecture.X64, "m12_sys_set_pending_share")]
    public static extern void SetPendingShare(int fd);
    [Native(TargetArchitecture.X64, "m12_sys_port_create")]
    public static extern int PortCreate();
    [Native(TargetArchitecture.X64, "m12_sys_port_send")]
    public static extern int PortSend(int portId, int data);
    [Native(TargetArchitecture.X64, "m12_sys_port_recv")]
    public static extern int PortRecv(int portId, nint outSenderPtr);
    [Native(TargetArchitecture.X64, "m12_sys_wait")]
    public static extern int Wait(int pid);
    [Native(TargetArchitecture.X64, "m12_sys_getpid")]
    public static extern int GetPid();
    [Native(TargetArchitecture.X64, "m12_sys_memfree")]
    public static extern int MemFree();
    [Native(TargetArchitecture.X64, "m12_sys_memtotal")]
    public static extern int MemTotal();
    /// <summary>Milliseconds since boot, all 64 bits (as an int
    /// it would turn negative after 24.8 days, and every `now >= deadline`
    /// went wrong).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_uptime")]
    public static extern long Uptime();
    /// <summary>(userland GC): virtual top of THIS process's own user
    /// stack (SYS_GET_STACK_TOP) - used by user_sys.asm's m12_rt_stack_top
    /// for conservative GC stack scanning, since a ring-3 process has no
    /// other way to read Process.Table[pid].UserStackTop itself.</summary>
    [Native(TargetArchitecture.X64, "m12_sys_get_stack_top")]
    public static extern int GetStackTop();
    // a 32-bit read / write at address (user_sys.asm, no system call) - the
    // address used whole (nint, 64-bit plan step 3)
    [Native(TargetArchitecture.X64, "m12_user_probe_read")]
    public static extern int UserProbeRead(nint address);
    [Native(TargetArchitecture.X64, "m12_user_probe_write")]
    public static extern int UserProbeWrite(nint address, int value);
    /// <summary>The program break moved by delta: the old break, or -1. The
    /// heap is in the high window (USER_HEAP_BASE): the
    /// break is a whole nint.</summary>
    [Native(TargetArchitecture.X64, "m12_sys_sbrk")]
    public static extern nint Sbrk(nint delta);
    [Native(TargetArchitecture.X64, "m12_sys_getppid")]
    public static extern int GetPpid();
    [Native(TargetArchitecture.X64, "m12_sys_sleep")]
    public static extern int Sleep(int ms);
    // POSIX-familiar mprotect()-style bits (replaces the old plain
    // writable/non-writable boolean) - see Process.Protect's identical
    // constants/doc comment on the kernel side. PROT_READ has no
    // independent effect (every mapped page is implicitly readable
    // regardless), kept for API familiarity. Passing both PROT_WRITE and
    // PROT_EXEC is refused (EINVAL) - W^X policy.
    public const int PROT_READ = M12.Abi.SyscallABI.PROT_READ;
    public const int PROT_WRITE = M12.Abi.SyscallABI.PROT_WRITE;
    public const int PROT_EXEC = M12.Abi.SyscallABI.PROT_EXEC;
    [Native(TargetArchitecture.X64, "m12_sys_protect")]
    public static extern int Protect(nint virt, int prot);
    // mmap()/munmap(): MAP_ANONYMOUS with MAP_PRIVATE (COW zero pages) or
    // MAP_SHARED (real frames shared with fork children) - Memory/VMA.cs.
    // prot reuses the PROT_* constants above - same W^X rule as Protect().
    public const int MAP_PRIVATE = M12.Abi.SyscallABI.MAP_PRIVATE;
    public const int MAP_ANONYMOUS = M12.Abi.SyscallABI.MAP_ANONYMOUS;
    public const int MAP_SHARED = M12.Abi.SyscallABI.MAP_SHARED; // with MAP_ANONYMOUS: shared with fork children
    public const int MAP_32BIT = M12.Abi.SyscallABI.MAP_32BIT;   // the low window: an address that fits an int
    // The address whole (64-bit plan step 4.5): the high window at 128 GB
    // unless flags has MAP_32BIT.
    [Native(TargetArchitecture.X64, "m12_sys_mmap")]
    public static extern nint Mmap(int length, int prot, int flags);
    /// <summary>mmap in the low window (MAP_32BIT): the address fits an int,
    /// for code that keeps addresses in ints (the servers, the older tests).</summary>
    public static int MmapLow(int length, int prot, int flags) { return (int)Mmap(length, prot, flags | MAP_32BIT); }
    // addr page-aligned; length rounds up to pages; unmapping a range with no
    // mapping is a silent success (POSIX).
    [Native(TargetArchitecture.X64, "m12_sys_munmap")]
    public static extern int Munmap(nint addr, int length);
    [Native(TargetArchitecture.X64, "m12_sys_kill")]
    public static extern int Kill(int pid);
    [Native(TargetArchitecture.X64, "m12_sys_errno")]
    public static extern int Errno();

    // ---- signals / shm (used by test pidreuse) ----
    public const int SIG_DFL = M12.Abi.SyscallABI.SIG_DFL;
    public const int SIG_IGN = M12.Abi.SyscallABI.SIG_IGN;
    // Install handler (SIG_DFL, SIG_IGN or a code address) for sig; returns
    // the previous handler, or -1/errno.
    [Native(TargetArchitecture.X64, "m12_sys_signal")]
    public static extern int Signal(int sig, nint handler);
    // kill(pid, sig): parent (or CAP_KILL) only. 0 or -1/errno.
    [Native(TargetArchitecture.X64, "m12_sys_killsig")]
    public static extern int KillSig(int pid, int sig);
    // Address of the exit stub - a valid handler address that just exits.
    [Native(TargetArchitecture.X64, "m12_sys_exit_addr")]
    public static extern int ExitAddr();
    // The asm signal test handler (user_sys.asm) and its 64-dword log.
    [Native(TargetArchitecture.X64, "m12_test_sig_handler_addr")]
    public static extern int TestSigHandlerAddr();
    // `test fpu` (user_sys.asm): r12-r15 / xmm0-15 / MXCSR mismatches after `rounds` yields; a signal handler that clobbers all of them
    [Native(TargetArchitecture.X64, "m12_test_regkeep")]
    public static extern int TestRegKeep(int rounds, long seed);
    [Native(TargetArchitecture.X64, "m12_test_fpu_clobber_addr")]
    public static extern int TestFpuClobberAddr();
    [Native(TargetArchitecture.X64, "m12_test_fpu_clobbers")]
    public static extern int TestFpuClobbers();
    [Native(TargetArchitecture.X64, "m12_test_sig_log_addr")]
    public static extern int TestSigLogAddr();
    // A handler that does nothing (user_sys.asm) - catch a signal just to be
    // interrupted by it (the shell: SIGINT).
    [Native(TargetArchitecture.X64, "m12_noop_sig_handler_addr")]
    public static extern int NoopSigHandlerAddr();
    public const int SIGINT = M12.Abi.SyscallABI.SIGINT;
    // Process groups / sessions (SYS_PROCGRP) and terminals (SYS_TTY, docs/EN/TTY.md).
    public static int SetSid() { return RawSyscall3(M12.Abi.SyscallABI.SYS_PROCGRP, M12.Abi.SyscallABI.PG_SETSID, 0, 0); }
    public static int SetPgid(int pid, int pgid) { return RawSyscall3(M12.Abi.SyscallABI.SYS_PROCGRP, M12.Abi.SyscallABI.PG_SETPGID, pid, pgid); }
    public static int GetPgid(int pid) { return RawSyscall3(M12.Abi.SyscallABI.SYS_PROCGRP, M12.Abi.SyscallABI.PG_GETPGID, pid, 0); }
    public static int GetSid(int pid) { return RawSyscall3(M12.Abi.SyscallABI.SYS_PROCGRP, M12.Abi.SyscallABI.PG_GETSID, pid, 0); }
    public static int TtyCtl(int fd, int op, int arg) { return RawSyscall3(M12.Abi.SyscallABI.SYS_TTY, fd, op, arg); }
    // waitpid (SYS_WAIT_EX): WNOHANG / WUNTRACED; WaitStatus() then holds
    // the exit code, or W_STOPPED | signal for a stopped child.
    public static int WaitEx(int pid, int options) { return RawSyscall3(M12.Abi.SyscallABI.SYS_WAIT_EX, pid, options, 0); }
    public const int WNOHANG = M12.Abi.SyscallABI.WNOHANG;
    public const int WUNTRACED = M12.Abi.SyscallABI.WUNTRACED;
    public const int W_STOPPED = M12.Abi.SyscallABI.W_STOPPED;
    public const int SIGCONT = M12.Abi.SyscallABI.SIGCONT;
    public const int SIGSTOP = M12.Abi.SyscallABI.SIGSTOP;
    public const int SIGTSTP = M12.Abi.SyscallABI.SIGTSTP;
    [Native(TargetArchitecture.X64, "m12_sys_shm_create")]
    public static extern int ShmCreate(int sizeBytes);
    [Native(TargetArchitecture.X64, "m12_sys_shm_destroy")]
    public static extern int ShmDestroy(int handle);

    /// <summary>
    /// Trap directly into the syscall dispatcher with an arbitrary
    /// (possibly nonexistent) syscall number. Used only by the process
    /// regression suite to prove the kernel returns -1/ENOSYS for an
    /// unknown syscall instead of crashing.
    /// </summary>
    /// The arguments are nint and the
    /// call goes through int 0x81: an int argument arrives sign-extended (as
    /// the handlers have always read it), an address whole - one the kernel
    /// cannot take is EFAULT, never cut to 32 bits.
    [Native(TargetArchitecture.X64, "m12_sys_raw_syscall")]
    public static extern int RawSyscall(int number, nint arg1, nint arg2);
    /// <summary>Same, with a third argument (test ptr).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_raw_syscall3")]
    public static extern int RawSyscall3(int number, nint arg1, nint arg2, nint arg3);
    // int 0x81 (NATIVE_WIDE, SyscallABI.inc): the three arguments in 64 bits;
    // one that is not an int's sign extension fails the call with EFAULT
    [Native(TargetArchitecture.X64, "m12_sys_raw_syscall_wide")]
    public static extern int RawSyscallWide(int number, long arg1, long arg2, long arg3);
    /// <summary>RawSyscallWide with the whole 64-bit result (an address in the
    /// high window - step 4.3).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_raw_syscall_wide")]
    public static extern long RawSyscallWideL(int number, long arg1, long arg2, long arg3);
    /// <summary>The LAL's door - the `syscall` instruction with a Linux
    /// x86-64 number - from a native program: the result or -errno. Tests
    /// only (`test himem` 86-89: what it lets through).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_linux_syscall3")]
    public static extern long LinuxSyscall3(long nr, long a1, long a2, long a3);
    [Native(TargetArchitecture.X64, "m12_sys_linux_syscall4")]
    public static extern long LinuxSyscall4(long nr, long a1, long a2, long a3, long a4);
    [Native(TargetArchitecture.X64, "m12_sys_linux_syscall6")]
    public static extern long LinuxSyscall6(long nr, long a1, long a2, long a3, long a4, long a5, long a6);
    // the thread runtime's futex stubs (ThreadRuntime.FutexWait / FutexWake in
    // M12.CoreLib), here for test isofault: wait while the int at addr
    // is value (ms, -1 = no limit), wake n waiters on addr
    [Native(TargetArchitecture.X64, "m12_sys_futex_wait")]
    public static extern int FutexWait(nint addr, int value, int ms);
    [Native(TargetArchitecture.X64, "m12_sys_futex_wake")]
    public static extern int FutexWake(nint addr, int n);

    // ---- user-space drivers (kernel: Core/UserDriver.cs) ----
    // Block until a notification bit is pending; returns (and clears) all of
    // them: IRQ n = bit n, console stream = NOTIFY_CONSOLE.
    public const int NOTIFY_CONSOLE = M12.Abi.SyscallABI.NOTIFY_CONSOLE;
    public static int NotifyWait() { return RawSyscall3(M12.Abi.SyscallABI.SYS_NOTIFY_WAIT, 0, 0, 0); }
    // Receive IRQ irq as a notification (CAP_SYS_RAWIO; only IRQ1).
    public static int IrqBind(int irq) { return RawSyscall3(M12.Abi.SyscallABI.SYS_IRQ_BIND, irq, 0, 0); }
    // Port I/O (CAP_SYS_RAWIO): no port is allow-listed any more (the VGA ones
    // went with text mode) - EPERM.
    public static int InB(int port) { return RawSyscall3(M12.Abi.SyscallABI.SYS_IOPORT, 0, port, 0); }
    public static int OutB(int port, int value) { return RawSyscall3(M12.Abi.SyscallABI.SYS_IOPORT, 1, port, value); }
    // Map device memory (the boot framebuffer; the console's text page is
    // CON_TEXT_PAGE, not 0xB8000) - returns the user address,
    // whole: device windows are in the high window.
    public static nint MapDevice(int phys, int length) { return (nint)RawSyscallWideL(M12.Abi.SyscallABI.SYS_MAP_DEVICE, phys, length, 0); }
    public static nint MapDevice(int physLo, int length, int physHi) { return (nint)RawSyscallWideL(M12.Abi.SyscallABI.SYS_MAP_DEVICE, physLo, length, physHi); }
    // A shm message received: its address in this process, whole (the shm window
    // is in the high window), or -1. RecvShm: the next one
    // (sender / type / length out, each 0 to skip); RecvShmFrom: the next of pid
    // `from` (type / length out).
    [Native(TargetArchitecture.X64, "m12_sys_recv_shm")]
    public static extern nint RecvShm(nint senderOut, nint typeOut, nint lenOut);   // intrinsic: m12_sys_recv_shm (user_sys.asm)
    public static nint RecvShmFrom(int from, nint typeOut, nint lenOut) { return (nint)RawSyscallWideL(M12.Abi.SyscallABI.SYS_RECV_SHM_FROM, from, typeOut, lenOut); }
    // Console stream (SYS_CONSOLE = 95).
    public const int CON_REGISTER = M12.Abi.SyscallABI.CON_REGISTER;
    public const int CON_READ = M12.Abi.SyscallABI.CON_READ;
    public const int CON_INFO_GET = M12.Abi.SyscallABI.CON_INFO_GET;
    public const int CON_INFO_SET = M12.Abi.SyscallABI.CON_INFO_SET;
    public const int CON_WRITTEN = M12.Abi.SyscallABI.CON_WRITTEN;
    public const int CON_OWNER = M12.Abi.SyscallABI.CON_OWNER;
    public const int CON_PEEK = M12.Abi.SyscallABI.CON_PEEK;        // (cell) -> rendered char | attr << 8 (read-only diagnostic)
    public const int CON_FB = M12.Abi.SyscallABI.CON_FB;            // (FB_* field) -> the boot framebuffer's
    public const int CON_FB_PEEK = M12.Abi.SyscallABI.CON_FB_PEEK;  // (byte offset) -> a dword of a graphics framebuffer
    public const int CON_TEXT_PAGE = M12.Abi.SyscallABI.CON_TEXT_PAGE;  // () -> the console's text page mapped here (CAP_SYS_RAWIO: the screen driver)
    public const int CONINFO_CURSOR_X = M12.Abi.SyscallABI.CONINFO_CURSOR_X;
    public const int CONINFO_CURSOR_Y = M12.Abi.SyscallABI.CONINFO_CURSOR_Y;
    public const int CONINFO_CAPS = M12.Abi.SyscallABI.CONINFO_CAPS;
    public const int CONINFO_NUM = M12.Abi.SyscallABI.CONINFO_NUM;
    public const int CONINFO_WIDTH = M12.Abi.SyscallABI.CONINFO_WIDTH;
    public const int CONINFO_HEIGHT = M12.Abi.SyscallABI.CONINFO_HEIGHT;
    public const int CONINFO_RENDERED = M12.Abi.SyscallABI.CONINFO_RENDERED;
    public static int ConsoleOp(int op, nint a2, int a3) { return RawSyscall3(M12.Abi.SyscallABI.SYS_CONSOLE, op, a2, a3); }
    /// <summary>CON_TEXT_PAGE: the console's text page mapped here - its
    /// address whole (the high window), or -1.</summary>
    public static nint ConsoleTextPage() { return (nint)RawSyscallWideL(M12.Abi.SyscallABI.SYS_CONSOLE, M12.Abi.SyscallABI.CON_TEXT_PAGE, 0, 0); }
    // Give the caller's own child capability bits the caller holds (SYS_CAP_GRANT).
    public const int CAP_SYS_RAWIO = M12.Abi.SyscallABI.CAP_SYS_RAWIO;
    public static int CapGrant(int childPid, int caps) { return RawSyscall3(M12.Abi.SyscallABI.SYS_CAP_GRANT, childPid, caps, 0); }
    public const int CAP_KILL = M12.Abi.SyscallABI.CAP_KILL;
    public const int CAP_SYS_ADMIN = M12.Abi.SyscallABI.CAP_SYS_ADMIN;
    public const int CAP_ALL = M12.Abi.SyscallABI.CAP_ALL;
    // SYS_CAP_INFO: op = CI_CAPS / CI_UID / CI_EUID / CI_PARENT of a live pid
    // (-1, ESRCH otherwise), or CI_PROBE_GET (Init's boot root probe result).
    public static int CapInfo(int op, int pid) { return RawSyscall3(M12.Abi.SyscallABI.SYS_CAP_INFO, op, pid, 0); }
    public static int CapProbeSet(int result) { return RawSyscall3(M12.Abi.SyscallABI.SYS_CAP_INFO, M12.Abi.SyscallABI.CI_PROBE_SET, 0, result); }
    /// <summary>Wait (yielding, at most `tries` times) until the caller holds
    /// every bit of `caps` - a parent grants right after Exec returns, and
    /// the child may already be running by then. 1 = held, 0 = never came.</summary>
    public static int AwaitCaps(int caps, int tries)
    {
        int self = GetPid();
        int t = 0;
        while (t < tries)
        {
            int c = CapInfo(M12.Abi.SyscallABI.CI_CAPS, self);
            if (c >= 0 && (c & caps) == caps)
                return 1;
            Yield();
            t = t + 1;
        }
        return 0;
    }
    /// <summary>Address of a string LITERAL's NUL-terminated UTF-8 bytes, in
    /// read-only data (the compiler makes them; any other argument is a compile
    /// error). For the bytes of a string made at run time: Heap.Utf8.</summary>
    [Native(TargetArchitecture.X64, "m12_sys_str_ptr")]
    public static extern nint StrPtr(string s);

    // ---- VFS / RamFS ----
    public const int O_DIRECTORY = M12.Abi.SyscallABI.O_DIRECTORY;

    public static unsafe int Open(string path, int flags)
    {
        byte* z = stackalloc byte[PathMax];
        return OpenPtr(PathZ(path, z), flags);
    }
    // Every address (64-bit plan step 3, docs/SyscallABI.md)
    // a file call takes is an nint and its stub goes through int 0x81
    // (NATIVE_WIDE): the address arrives whole - one the kernel cannot take
    // is EFAULT, never cut to its low 32 bits (which may name other memory).
    [Native(TargetArchitecture.X64, "m12_sys_open")]
    public static extern int OpenPtr(nint pathPtr, int flags);
    [Native(TargetArchitecture.X64, "m12_sys_read")]
    public static extern int Read(int fd, nint buf, int len);
    [Native(TargetArchitecture.X64, "m12_sys_fwrite")]
    public static extern int FWrite(int fd, nint buf, int len);
    [Native(TargetArchitecture.X64, "m12_sys_close")]
    public static extern int Close(int fd);
    [Native(TargetArchitecture.X64, "m12_sys_pipe")]
    public static extern int Pipe(nint fdPairPtr);
    [Native(TargetArchitecture.X64, "m12_sys_dup2")]
    public static extern int Dup2(int oldfd, int newfd);
    [Native(TargetArchitecture.X64, "m12_sys_lseek")]
    public static extern int Lseek(int fd, int offset, int whence);
    [Native(TargetArchitecture.X64, "m12_sys_fstat")]
    public static extern int Fstat(int fd);
    [Native(TargetArchitecture.X64, "m12_sys_stat")]
    public static extern int Stat(nint pathPtr);
    // 64-bit variants (files >= 2GiB): the offset/size is an Int64 in an
    // 8-byte buffer - Lseek64 reads the offset from offPtr and writes the
    // new position back; Fstat64 writes the size. Return 0 / -1.
    // Lseek/Fstat/Stat fail with EOVERFLOW (75) instead of truncating.
    [Native(TargetArchitecture.X64, "m12_sys_lseek64")]
    public static extern int Lseek64(int fd, nint offPtr, int whence);
    [Native(TargetArchitecture.X64, "m12_sys_fstat64")]
    public static extern int Fstat64(int fd, nint sizeOutPtr);
    [Native(TargetArchitecture.X64, "m12_sys_blk_read")]
    public static extern int BlkRead(int lba, nint buf);
    [Native(TargetArchitecture.X64, "m12_sys_fat_list")]
    public static extern int FatList(nint buf, int maxLen);
    public static unsafe int FatListDir(string path, nint buf, int maxLen)
    {
        byte* z = stackalloc byte[PathMax];
        return FatListDirPtr(PathZ(path, z), buf, maxLen);
    }
    public static unsafe int FatRead(string path, nint buf)
    {
        byte* z = stackalloc byte[PathMax];
        return FatReadPtr(PathZ(path, z), buf);
    }
    [Native(TargetArchitecture.X64, "m12_sys_fat_read")]
    public static extern int FatReadPtr(nint pathPtr, nint buf);
    public static unsafe int Exec(string path)
    {
        byte* z = stackalloc byte[PathMax];
        return ExecPtr(PathZ(path, z));
    }
    [Native(TargetArchitecture.X64, "m12_sys_exec")]
    public static extern int ExecPtr(nint pathPtr);
    // Spawn with arguments (SYS_EXECV): argvPtr = array of 8-byte C-string
    // pointers (64-bit plan step 4.6; anywhere in the user windows, the high
    // one too), 0-terminated; they become argv[1..] (argv[0] is the path).
    // Caller continues.
    public static unsafe int ExecV(string path, nint argvPtr)
    {
        byte* z = stackalloc byte[PathMax];
        return ExecVPtr(PathZ(path, z), argvPtr);
    }
    // ExecV with the path as a C-string pointer (a path built at run time).
    [Native(TargetArchitecture.X64, "m12_sys_execv")]
    public static extern int ExecVPtr(nint pathPtr, nint argvPtr);
    // one 32-bit device-register access (user_sys.asm): never cached or reordered by the compiler
    [Native(TargetArchitecture.X64, "m12_sys_mmio_read32")]
    public static extern int MmioRead32(nint addr);
    [Native(TargetArchitecture.X64, "m12_sys_mmio_write32")]
    public static extern void MmioWrite32(nint addr, int value);
    // SYS_CHDIR: the caller's working directory (inherited by the processes
    // it starts). 0, or -1 + errno (ENOENT, ENOTDIR).
    public static int Chdir(nint pathPtr) { return RawSyscallWide(M12.Abi.SyscallABI.SYS_CHDIR, pathPtr, 0, 0); }
    // SYS_STAT_MODE: the mode bits of path (S_IFDIR 0x4000 / S_IFREG
    // 0x8000 + permissions), or -1 + errno.
    public static int StatMode(nint pathPtr) { return RawSyscallWide(M12.Abi.SyscallABI.SYS_STAT_MODE, pathPtr, 0, 0); }
    // execve: REPLACES the calling process's image (same pid); path is a
    // C-string pointer, argvPtr a NULL-terminated pointer array (or 0).
    // Returns only on failure.
    [Native(TargetArchitecture.X64, "m12_sys_execve")]
    public static extern int Execve(nint pathPtr, nint argvPtr);
    // ExecVPtr / Execve with an environment: envpPtr a NULL-terminated array
    // of 8-byte pointers (step 4.6) to "NAME=value" C strings (0 = the default one:
    // PATH, HOME, TMPDIR).
    [Native(TargetArchitecture.X64, "m12_sys_execv_env")]
    public static extern int ExecVEnv(nint pathPtr, nint argvPtr, nint envpPtr);
    [Native(TargetArchitecture.X64, "m12_sys_execve_env")]
    public static extern int ExecveEnv(nint pathPtr, nint argvPtr, nint envpPtr);
    // Kernel self-check (SYS_WAITQ_CHECK): number of wait-state invariant
    // violations right now; 0 = all hold. Used by `test waitq`.
    [Native(TargetArchitecture.X64, "m12_sys_waitq_check")]
    public static extern int WaitQCheck();
    // Kernel memory verifier (SYS_MEM_VERIFY): frame bitmap, refcounts and
    // every process page table; returns the violation count, 0 = consistent.
    [Native(TargetArchitecture.X64, "m12_sys_mem_verify")]
    public static extern int MemVerify();
    // Kernel scheduler checker (SYS_SCHED_VERIFY): what 0 = run
    // Scheduler.Verify now, return violations; 1 = violations found by every
    // run since boot (it also runs on each tick); 2 = runs since boot.
    [Native(TargetArchitecture.X64, "m12_sys_sched_verify")]
    public static extern int SchedVerify(int what);
    // Kernel fd-lifetime introspection (SYS_FD_INFO): what = FD_REFS (OFD
    // refcount of fd), FD_PIPE_READERS / FD_PIPE_WRITERS (of fd's pipe),
    // FD_OFD (OFD index - equal for fds sharing one OFD), FD_VERIFY (run
    // VFS.VerifyFds now: violations), FD_VERIFY_TOTAL (since boot).
    public const int FD_REFS = M12.Abi.SyscallABI.FD_REFS;
    public const int FD_PIPE_READERS = M12.Abi.SyscallABI.FD_PIPE_READERS;
    public const int FD_PIPE_WRITERS = M12.Abi.SyscallABI.FD_PIPE_WRITERS;
    public const int FD_OFD = M12.Abi.SyscallABI.FD_OFD;
    public const int FD_VERIFY = M12.Abi.SyscallABI.FD_VERIFY;
    public const int FD_VERIFY_TOTAL = M12.Abi.SyscallABI.FD_VERIFY_TOTAL;
    [Native(TargetArchitecture.X64, "m12_sys_fd_info")]
    public static extern int FdInfo(int fd, int what);
    // Exit status of the child the last Wait() reaped (SYS_WAIT_STATUS): 0 =
    // normal exit, 128+sig = killed (139 = SIGSEGV fault, 137 = SIGKILL).
    [Native(TargetArchitecture.X64, "m12_sys_wait_status")]
    public static extern int WaitStatus();
    // Kernel VMA invariant checker (SYS_VMA_INFO): VMA_VERIFY runs it on
    // every process now (violations), VMA_TOTAL = violations since boot,
    // VMA_SELFTEST = checker self-test (wrong verdicts), VMA_ROWS = own row
    // count, VMA_CHECKS + op = checks run after that op (VMA_OP_*),
    // VMA_ROW_START/END/PROT + i = own row i (-1 if free).
    public const int VMA_VERIFY = M12.Abi.SyscallABI.VMA_VERIFY;
    public const int VMA_TOTAL = M12.Abi.SyscallABI.VMA_TOTAL;
    public const int VMA_SELFTEST = M12.Abi.SyscallABI.VMA_SELFTEST;
    public const int VMA_ROWS = M12.Abi.SyscallABI.VMA_ROWS;
    public const int VMA_CHECKS = M12.Abi.SyscallABI.VMA_CHECKS;
    public const int VMA_ROW_START = M12.Abi.SyscallABI.VMA_ROW_START;
    public const int VMA_ROW_END = M12.Abi.SyscallABI.VMA_ROW_END;
    public const int VMA_ROW_PROT = M12.Abi.SyscallABI.VMA_ROW_PROT;
    public const int VMA_OP_MMAP = M12.Abi.SyscallABI.VMA_OP_MMAP;
    public const int VMA_OP_MUNMAP = M12.Abi.SyscallABI.VMA_OP_MUNMAP;
    public const int VMA_OP_MPROTECT = M12.Abi.SyscallABI.VMA_OP_MPROTECT;
    public const int VMA_OP_FORK = M12.Abi.SyscallABI.VMA_OP_FORK;
    public const int VMA_OP_EXEC = M12.Abi.SyscallABI.VMA_OP_EXEC;
    public const int VMA_OP_EXIT = M12.Abi.SyscallABI.VMA_OP_EXIT;
    public const int VMA_OP_COWFAULT = M12.Abi.SyscallABI.VMA_OP_COWFAULT;
    [Native(TargetArchitecture.X64, "m12_sys_vma_info")]
    public static extern int VmaInfo(int what);
    // Kernel Terminal self-test (SYS_TERM_TEST = 88): prints every kernel
    // print-API case in yellow and verifies it from VGA memory; returns the
    // failing-case count (0 = pass).
    public static int TermTest() { return RawSyscall3(M12.Abi.SyscallABI.SYS_TERM_TEST, 0, 0, 0); }
    // FAT32 filesystem checker (SYS_FAT_VERIFY = 89): what 0 = check + print
    // report, 1 = check quietly (both return the problem count), 10+k =
    // count of category k from the last check, 20+k = inject corruption k
    // into root file FSCK* a2 (a3 = 2nd file), 30 = undo. Categories:
    public static int FatVerify(int what, nint a2, nint a3) { return RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_VERIFY, what, a2, a3); }
    public const int FSCK_BADCLUS = M12.Abi.SyscallABI.FSCK_BADCLUS;
    public const int FSCK_FREECHAIN = M12.Abi.SyscallABI.FSCK_FREECHAIN;
    public const int FSCK_CROSSLINK = M12.Abi.SyscallABI.FSCK_CROSSLINK;
    public const int FSCK_CYCLE = M12.Abi.SyscallABI.FSCK_CYCLE;
    public const int FSCK_SIZE = M12.Abi.SyscallABI.FSCK_SIZE;
    public const int FSCK_DIRENT = M12.Abi.SyscallABI.FSCK_DIRENT;
    public const int FSCK_LOST = M12.Abi.SyscallABI.FSCK_LOST;
    public const int FSCK_FATCOPY = M12.Abi.SyscallABI.FSCK_FATCOPY;
    [Native(TargetArchitecture.X64, "m12_sys_getargc")]
    public static extern int GetArgc();
    [Native(TargetArchitecture.X64, "m12_sys_getarg")]
    public static extern int GetArg(int index, nint buf, int maxLen);
    public static unsafe int MkDir(string path)
    {
        byte* z = stackalloc byte[PathMax];
        return MkDirPtr(PathZ(path, z));
    }

    // ---- generic path-pointer variants (path built at runtime in a Heap
    // buffer via PokeUser-style writes, for commands like ls/mkdir/cp/mv/rm
    // where the path comes from user input, not a compile-time literal) ----
    [Native(TargetArchitecture.X64, "m12_sys_mkdir")]
    public static extern int MkDirPtr(nint pathPtr);
    [Native(TargetArchitecture.X64, "m12_sys_fat_list_dir")]
    public static extern int FatListDirPtr(nint pathPtr, nint buf, int maxLen);
    [Native(TargetArchitecture.X64, "m12_sys_fat_read_len")]
    public static extern int FatReadLen(nint pathPtr, nint buf, int maxLen);
    [Native(TargetArchitecture.X64, "m12_sys_fat_write_file")]
    public static extern int FatWriteFile(nint pathPtr, nint buf, int len);
    [Native(TargetArchitecture.X64, "m12_sys_fat_delete")]
    public static extern int FatDelete(nint pathPtr);
    [Native(TargetArchitecture.X64, "m12_sys_fat_rmdir")]
    public static extern int FatRmDir(nint pathPtr);

    [Native(TargetArchitecture.X64, "m12_sys_unlink")]
    public static extern int Unlink(nint pathPtr);

    [Native(TargetArchitecture.X64, "m12_sys_link")]
    public static extern int Link(nint oldPtr, nint newPtr);

    [Native(TargetArchitecture.X64, "m12_sys_mount")]
    public static extern int Mount(nint pathPtr);
    [Native(TargetArchitecture.X64, "m12_sys_unmount")]
    public static extern int Unmount(nint pathPtr);
}
