using M12.Compiler.Core;

namespace M12.Kernel;

/// <summary>
/// The LAL (docs/EN/AbiTarget.md): the `syscall` instruction with
/// Linux x86-64 numbers and the SysV register convention - rax = number,
/// rdi, rsi, rdx, r10, r8, r9 = arguments, rax = result or -errno. What a
/// GCC + glibc program (sysdeps/unix/sysv/linux/x86_64) issues, mapped onto
/// M12's own operations. Entered from syscall.asm (m12_syscall_entry64),
/// which builds the same frame `int 0x80` does, so context saving, blocking
/// and resuming work unchanged.
///
/// Rules:
///   * pointers are 64-bit in this ABI; M12's user windows are below 4 GB,
///     so a pointer with any bit above 31 set is -EFAULT - never truncated;
///   * every argument is validated the way Linux does before anything
///     changes; a flag or mode M12 cannot honour is an error (EINVAL, or
///     ENOSYS for a whole feature that is missing) - never a success that
///     did not happen;
///   * an operation that M12 forwards to the VFS server (read, write, open,
///     fstat, ...) is ONE native operation: its reply resumes the process
///     straight into user mode, so the -1 + errno -> -errno conversion (and
///     a few result shapes: ioctl, wait4's status, fcntl's flags, the rest
///     of an interrupted nanosleep) happens then, in LalResume (SwitchTo),
///     from Table[pid].LalPost - or in AfterSyscall when a signal is delivered
///     on the way out;
///   * anything not listed answers -ENOSYS (glibc copes with that for
///     rseq, set_robust_list, ...).
/// The Linux signal ABI (rt_sigframe, ucontext, sigaltstack): LalSignal.cs.
/// </summary>
public static partial class Process
{
    // result post-processing at resume (Table[pid].LalPost)
    private const int LP_NONE = 0, LP_PLAIN = 1, LP_ZERO = 2, LP_WAIT4 = 3, LP_ENOTTY = 4,
        LP_FLAGS = 5, LP_SLEEP = 6, LP_RESTART = 7, LP_NOLINK = 8, LP_MMAP = 9, LP_MMAPSH = 10,
        LP_WAITID = 11, LP_TCGETS = 12, LP_INTOUT = 13, LP_WINSZ = 14, LP_POLL = 15, LP_SEEK64 = 16;

    // Linux x86-64 numbers (the subset served here)
    private const int NR_read = 0, NR_write = 1, NR_open = 2, NR_close = 3, NR_stat = 4, NR_fstat = 5,
        NR_lstat = 6, NR_lseek = 8, NR_mmap = 9, NR_mprotect = 10, NR_munmap = 11, NR_brk = 12,
        NR_rt_sigaction = 13, NR_rt_sigprocmask = 14, NR_rt_sigreturn = 15, NR_ioctl = 16, NR_rt_sigpending = 127,
        NR_writev = 20, NR_access = 21, NR_pipe = 22, NR_sched_yield = 24, NR_dup = 32, NR_dup2 = 33,
        NR_nanosleep = 35, NR_getpid = 39, NR_clone = 56, NR_fork = 57, NR_vfork = 58, NR_execve = 59, NR_exit = 60, NR_wait4 = 61, NR_getcwd = 79, NR_chdir = 80, NR_fchdir = 81,
        NR_kill = 62, NR_uname = 63, NR_fcntl = 72, NR_gettimeofday = 96, NR_getuid = 102,
        NR_getgid = 104, NR_getgroups = 115, NR_geteuid = 107, NR_getegid = 108, NR_getppid = 110, NR_arch_prctl = 158,
        NR_gettid = 186, NR_tkill = 200, NR_time = 201, NR_getdents64 = 217, NR_set_tid_address = 218,
        NR_clock_gettime = 228, NR_clock_getres = 229, NR_clock_nanosleep = 230, NR_exit_group = 231,
        NR_tgkill = 234, NR_openat = 257, NR_newfstatat = 262, NR_dup3 = 292, NR_pipe2 = 293, NR_prlimit64 = 302,
        NR_getrandom = 318, NR_futex = 202, NR_pread64 = 17, NR_readlink = 89, NR_readlinkat = 267, NR_set_robust_list = 273, NR_get_robust_list = 274, NR_pause = 34, NR_sysinfo = 99, NR_rt_sigsuspend = 130, NR_sigaltstack = 131,
        NR_rename = 82, NR_mkdir = 83, NR_rmdir = 84, NR_unlink = 87, NR_chmod = 90, NR_umask = 95,
        NR_mkdirat = 258, NR_unlinkat = 263, NR_renameat = 264, NR_fchmodat = 268, NR_faccessat = 269,
        NR_renameat2 = 316, NR_faccessat2 = 439,
        NR_msync = 26,
        NR_madvise = 28,
        NR_setpgid = 109, NR_getpgrp = 111, NR_setsid = 112, NR_getpgid = 121, NR_getsid = 124,
        NR_getrusage = 98, NR_waitid = 247, NR_pwrite64 = 18,
        NR_truncate = 76, NR_ftruncate = 77, NR_fsync = 74, NR_fdatasync = 75, NR_sync = 162,
        NR_syncfs = 306, NR_utimensat = 280, NR_fchmod = 91, NR_chown = 92, NR_fchown = 93,
        NR_lchown = 94, NR_fchownat = 260, NR_statfs = 137, NR_fstatfs = 138, NR_link = 86,
        NR_linkat = 265, NR_symlink = 88, NR_symlinkat = 266, NR_creat = 85,
        NR_getpeername = 52, NR_getsockname = 51, NR_fadvise64 = 221, NR_sched_getaffinity = 204,
        NR_poll = 7, NR_ppoll = 271, NR_select = 23, NR_pselect6 = 270,
        NR_alarm = 37, NR_setitimer = 38, NR_getitimer = 36,
        NR_socket = 41, NR_connect = 42, NR_accept = 43, NR_sendto = 44, NR_recvfrom = 45, NR_sendmsg = 46,
        NR_recvmsg = 47, NR_shutdown = 48, NR_bind = 49, NR_listen = 50, NR_socketpair = 53,
        NR_setsockopt = 54, NR_getsockopt = 55, NR_accept4 = 288;

    // 1 if the user path names a terminal (/dev/tty*, /dev/ptmx - any case)
    private static int TtyPath(long p)
    {
        if (LowerAt(p, 0) != 47 || LowerAt(p, 1) != 100 || LowerAt(p, 2) != 101
            || LowerAt(p, 3) != 118 || LowerAt(p, 4) != 47)
            return 0;                                   // "/dev/"
        if (LowerAt(p, 5) == 116 && LowerAt(p, 6) == 116 && LowerAt(p, 7) == 121)
            return 1;                                   // "tty"
        if (LowerAt(p, 5) == 112 && LowerAt(p, 6) == 116 && LowerAt(p, 7) == 109)
            return 1;                                   // "ptm"
        return 0;
    }

    private static int LowerAt(long p, int i)
    {
        int c = UserCopy.ReadU8FromUser(p + i);
        if (c >= 65 && c <= 90)
            c = c + 32;
        return c;
    }
    private const int UTIME_NOW = 0x3FFFFFFF, UTIME_OMIT = 0x3FFFFFFE;
    private const int L_AT_REMOVEDIR = 0x200, L_RENAME_NOREPLACE = 1;

    private const int ENOTTY = M12.Abi.SyscallABI.ENOTTY;
    private const int AT_FDCWD = -100;
    private const int AT_EMPTY_PATH = 0x1000, AT_SYMLINK_NOFOLLOW = 0x100, AT_NO_AUTOMOUNT = 0x800;

    // Linux open flags
    private const int L_O_CREAT = 0x40, L_O_EXCL = 0x80, L_O_NOCTTY = 0x100, L_O_TRUNC = 0x200,
        L_O_APPEND = 0x400, L_O_NONBLOCK = 0x800, L_O_LARGEFILE = 0x8000, L_O_DIRECTORY = 0x10000,
        L_O_NOFOLLOW = 0x20000, L_O_NOATIME = 0x40000, L_O_CLOEXEC = 0x80000, L_O_PATH = 0x200000;

    // Linux sa_flags
    private const long L_SA_NOCLDSTOP = 1, L_SA_SIGINFO = 4, L_SA_RESTORER = 0x04000000,
        L_SA_ONSTACK = 0x08000000, L_SA_RESTART = 0x10000000, L_SA_NODEFER = 0x40000000,
        L_SA_RESETHAND = 0x80000000L;

    // Linux clocks
    private const int CLOCK_REALTIME = 0, CLOCK_MONOTONIC = 1, CLOCK_MONOTONIC_RAW = 4,
        CLOCK_REALTIME_COARSE = 5, CLOCK_MONOTONIC_COARSE = 6, CLOCK_BOOTTIME = 7;

    // execve from a LAL caller: argv/envp are arrays of 8-byte pointers.
    // pid + 1 of that caller, 0 = none. Keyed by pid, because clearing it
    // after Native() is not enough: a forwarded execve (VFS reads the image)
    // never returns to that frame - the re-issue sets it again - so a plain
    // flag leaked and made later native execv of OTHER processes read 8-byte
    // argv (EFAULT; `test lal` 110/112). Not consumed by StageArgv either:
    // one exec stages twice (Syscall.Exec's ExecArgsError check, then
    // Execve) - consuming it made the second staging native (`test lal`
    // 32). The caller's next LAL syscall clears it (LalHandle).
    private static int argvWide;
    private static long argvEnvp;
    private static long takenEnvp;

    private static int TakeArgvWide(int pid)
    {
        takenEnvp = 0;
        if (argvWide == pid + 1)
        {
            takenEnvp = argvEnvp;
            return 1;
        }
        return 0;
    }

    // the envp of the execve TakeArgvWide just took (0 = none)
    private static long TakenEnvp()
    {
        return takenEnvp;
    }

    private static void LalEnsure()
    {
    }

    /// <summary>A fresh process slot (create / reap): no LAL state.</summary>
    // Every LAL call in flight is forgotten: a slot reused (Reap, a new
    // process or thread) or a new image (exec). A call killed half way (in
    // poll / select's sleep, an mmap being read in) left its state here; the
    // next occupant took it as its own - a stale poll phase skipped the
    // deadline (the dead call's: at once, or never), a stale select wrote
    // its result to the dead call's fd_set addresses.
    private static void LalReset(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return;
        Table[pid].LalPost = LP_NONE;
        Table[pid].LalClearTid = 0;
        Table[pid].LalLast = 0;
        Table[pid].LalPollPhase = 0;
        Table[pid].LalPollEnd = 0;
        Table[pid].LalPollMasked = 0;
        Table[pid].LalPollSaved = 0;
        Table[pid].LalSelRd = 0;
        Table[pid].LalSelWr = 0;
        Table[pid].LalSelBytes = 0;
        Table[pid].LalStatusPtr = 0;
        Table[pid].LalRusagePtr = 0;
        Table[pid].LalNr = 0;
        Table[pid].LalRemPtr = 0;
        Table[pid].LalSleepEnd = 0;
        Table[pid].LalMapAt = 0;
        Table[pid].LalMapLen = 0;
        Table[pid].LalMapProt = 0;
        Table[pid].LalMapOff = 0;
        LalSigReset(pid);
    }

    /// <summary>A slot that gets a new occupant (Reap; a new process, fork /
    /// vfork child or thread): no syscall of the old one is in flight or
    /// interrupted - a stale InterruptedSyscall made the next occupant's
    /// first SA_RESTART handler move its RIP back over a `syscall` it never
    /// made. Not for exec: that runs inside the caller's own syscall.</summary>
    private static void SyscallReset(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return;
        Table[pid].CurrentSyscall = -1;
        Table[pid].InterruptedSyscall = -1;
        Table[pid].GroupStopSig = 0;
        Table[pid].Held = 0;
        Table[pid].HoldOwner = 0;
        if (Table[pid].KillPending != 0)
        {
            Table[pid].KillPending = 0;      // a deferred kill of the slot's last occupant: never the next one's
            killsPending = killsPending - 1;
        }
        LalReset(pid);
    }

    /// <summary>PI_CHECK (VerifyPcbs): an empty slot has no syscall state.</summary>
    private static int SlotIdle(int pid)
    {
        if (Table[pid].CurrentSyscall != -1 || Table[pid].InterruptedSyscall != -1 || Table[pid].LalPost != LP_NONE || Table[pid].KillPending != 0
            || Table[pid].LalPollPhase != 0 || Table[pid].LalPollMasked != 0 || Table[pid].LalSelBytes != 0
            || Table[pid].LalSelRd != 0 || Table[pid].LalSelWr != 0 || Table[pid].LalMapAt != 0
            || Table[pid].Held != 0 || Table[pid].HoldOwner != 0)
            return 0;
        return 1;
    }

    /// <summary>execve committed: nothing of the old image's calls is
    /// converted any more, and clear_child_tid belongs to the old image.</summary>
    private static void LalOnExec(int pid)
    {
        LalReset(pid);
        if (argvWide == pid + 1)
            argvWide = 0;                // staged and committed: the new image may be native
    }

    // A directory fd as SYS_PATHAT's code byte: AT_FDCWD = 255; -1 = no fd.
    private static int DirByte(int fd)
    {
        if (fd == AT_FDCWD)
            return 255;
        if (fd < 0 || fd > 254)
            return -1;
        return fd;
    }

    // mkdir / unlink / rmdir / rename / chmod (and their *at forms) through
    // the VFS server's SYS_PATHAT: path1 relative to dirfd1, path2 (rename's
    // new name; 0 otherwise) relative to dirfd2, other = mode / rename flags.
    private static long LpPathAt(int pid, int op, int dirfd1, long path1, int dirfd2, long path2, int other)
    {
        long q1 = Ptr(path1);
        if (q1 < 0 || UserCopy.ReadU8FromUser(q1) < 0)
            return Err(Capability.EFAULT);
        long q2 = 0;
        if (op == M12.Abi.SyscallABI.PATHAT_RENAME)
        {
            q2 = Ptr(path2);
            if (q2 < 0 || UserCopy.ReadU8FromUser(q2) < 0)
                return Err(Capability.EFAULT);
        }
        int d1 = DirByte(dirfd1);
        int d2 = DirByte(dirfd2);
        if (d1 < 0 || d2 < 0)
            return Err(Capability.EBADF);
        fsNextOther = other;
        return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_PATHAT, op | (d1 << 8) | (d2 << 16), q1, q2);
    }

    // A 64-bit user pointer, whole (64-bit plan step 4.8): -1 = not inside
    // the user's address space (negative, or past the high window). Whether
    // it is mapped, the copy that uses it decides (EFAULT). Until step 4.8
    // it was cut to M12's 32-bit one and anything above 2 GB was EFAULT.
    private static long Ptr(long p)
    {
        if (p < 0 || p >= AddressSpace.HighEnd)
            return -1;
        return p;
    }

    private static int Int(long v)
    {
        if (v > 2147483647L)
            return 2147483647;
        if (v < -2147483648L)
            return -2147483647 - 1;
        return (int)v;
    }

    private static long Err(int errno) { return -(long)errno; }

    // A native operation with LAL result handling. If it blocks, the reply
    // resumes the process later and LalResume converts then; if it returns
    // here, it is converted now.
    // The arguments go whole (step 4.8): an address the native call does not
    // take in 64 bits is refused there (Syscall.Dispatch: EFAULT), never cut.
    private static long Native(int pid, int post, int number, long a1, long a2, long a3)
    {
        Table[pid].LalPost = post;
        int r = (int)Syscall.HandleEntry(number, a1, a2, a3);
        Table[pid].LalPost = LP_NONE;
        long res = LalResult(pid, post, r);
        PollMaskSettle(pid);
        return res;
    }

    // A kernel function called directly (not through Syscall.Handle):
    // -1 + errno -> -errno.
    private static long Direct(int pid, long r)
    {
        if (r == -1)
        {
            int e = Capability.GetErrno(pid);
            if (e <= 0)
                e = Capability.EIO;
            return Err(e);
        }
        return r;
    }

    // native open-file flags (F_GETFL) -> Linux's
    private static int LinuxFlags(int m)
    {
        int f = m & 3;
        if ((m & M12.Abi.SyscallABI.O_APPEND) != 0)
            f = f | L_O_APPEND;
        if ((m & M12.Abi.SyscallABI.O_NONBLOCK) != 0)
            f = f | L_O_NONBLOCK;
        return f;
    }

    // utimensat(dirfd, path, times, flags) / futimens (path NULL): M12 keeps
    // one time per file (FAT's write time), set from times[1] (the
    // modification time); NULL times or UTIME_NOW = now, UTIME_OMIT = keep.
    // A path relative to a directory fd: ENOSYS (not yet).
    private static long LalUtimensat(int pid, int dirfd, long path, long times, int flags)
    {
        if ((flags & ~(AT_SYMLINK_NOFOLLOW | AT_EMPTY_PATH)) != 0)
            return Err(Capability.EINVAL);
        int secs = -1;
        if (times != 0)
        {
            long tp = Ptr(times);
            if (tp < 0 || UserCopy.CanRead(tp, 32) == 0)
                return Err(Capability.EFAULT);
            long asec = UserCopy.ReadU64FromUser(tp);
            long ansec = UserCopy.ReadU64FromUser(tp + 8);
            long msec = UserCopy.ReadU64FromUser(tp + 16);
            long mnsec = UserCopy.ReadU64FromUser(tp + 24);
            if ((ansec < 0 || ansec >= 1000000000L) && ansec != UTIME_NOW && ansec != UTIME_OMIT)
                return Err(Capability.EINVAL);
            if ((mnsec < 0 || mnsec >= 1000000000L) && mnsec != UTIME_NOW && mnsec != UTIME_OMIT)
                return Err(Capability.EINVAL);
            if (mnsec == UTIME_OMIT)
                secs = -2;                               // nothing to set (the path is still checked)
            else if (mnsec != UTIME_NOW)
            {
                if (msec < 0)
                    msec = 0;
                if (msec > 0xFFFFFFFEL)
                    msec = 0xFFFFFFFEL;
                secs = (int)msec;
            }
        }
        if (path == 0)
        {
            if (secs == -2)
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FCNTL, dirfd, M12.Abi.SyscallABI.F_GETFL, 0);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FDOP, dirfd, M12.Abi.SyscallABI.FO_UTIME, secs);
        }
        long pp = Ptr(path);
        if (pp < 0)
            return Err(Capability.EFAULT);
        int c0 = UserCopy.ReadU8FromUser(pp);
        if (c0 < 0)
            return Err(Capability.EFAULT);
        if (c0 == 0)
        {
            if ((flags & AT_EMPTY_PATH) == 0)
                return Err(Capability.ENOENT);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FDOP, dirfd, M12.Abi.SyscallABI.FO_UTIME, secs);
        }
        if (dirfd != AT_FDCWD && c0 != 47)
            return Err(Capability.ENOSYS);
        if (secs == -2)
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_STAT_MODE, pp, 0, 0);
        return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_PATHOP, pp, M12.Abi.SyscallABI.FO_UTIME, secs);
    }

    // chown family: FAT stores no owner - as on vfat, only "no change" (-1)
    // or the caller's own ids succeed (after the file is checked), anything
    // else is EPERM.
    private static long LalChown(int pid, int n, long a1, long a2, int i1, int i2, int i3, int i4)
    {
        int uid = i2, gid = i3;
        if (n == NR_fchownat)
        {
            uid = i3;
            gid = i4;
        }
        int me = Capability.GetUid(pid);
        int same = 0;
        if ((uid == -1 || uid == me) && (gid == -1 || gid == me))
            same = 1;
        long r;
        if (n == NR_fchown)
            r = Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FCNTL, i1, M12.Abi.SyscallABI.F_GETFL, 0);
        else
        {
            long path = a1;
            if (n == NR_fchownat)
                path = a2;
            long pp = Ptr(path);
            if (pp < 0)
                return Err(Capability.EFAULT);
            if (n == NR_fchownat && i1 != AT_FDCWD && UserCopy.ReadU8FromUser(pp) != 47)
                return Err(Capability.ENOSYS);
            r = Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_STAT_MODE, pp, 0, 0);
        }
        if (r != 0)
            return r;
        if (same == 0)
            return Err(Capability.EPERM);
        return 0;
    }

    // Linux termios ioctls on an M12 terminal (TtyManager): the native
    // modes are TTY_ICANON, TTY_ECHO and TTY_ISIG - c_lflag's ICANON (2),
    // ECHO (8) and ISIG (1); the rest of a struct termios is fixed (an 8-bit
    // terminal translating CR/NL, the usual control characters). VMIN/VTIME
    // are not kept: a non-canonical read returns what is queued, at least 1
    // byte (VMIN 1, VTIME 0 - what readline sets). Anything not a terminal
    // is ENOTTY, any other request ENOTTY (Linux: not a terminal ioctl).
    private const int L_ISIG = 1, L_ICANON = 2, L_ECHO = 8, L_ECHOE = 0x10, L_ECHOK = 0x20, L_IEXTEN = 0x8000;

    private static long LalIoctl(int pid, int fd, int req, long arg)
    {
        int tty = M12.Abi.SyscallABI.SYS_TTY;
        if (req == 0x5401)                                  // TCGETS
        {
            if (arg < 0)
                return Err(Capability.EFAULT);
            Table[pid].LalStatusPtr = arg;
            return Native(pid, LP_TCGETS, tty, fd, M12.Abi.SyscallABI.TC_GETMODE, 0);
        }
        if (req == 0x5402 || req == 0x5403 || req == 0x5404) // TCSETS, TCSETSW, TCSETSF
        {
            if (arg < 0 || UserCopy.CanRead(arg, 16) == 0)
                return Err(Capability.EFAULT);
            int lflag = (int)UserCopy.ReadU32FromUserOrFault(arg + 12);
            int mode = 0;
            if ((lflag & L_ICANON) != 0)
                mode = mode | M12.Abi.SyscallABI.TTY_ICANON;
            if ((lflag & L_ECHO) != 0)
                mode = mode | M12.Abi.SyscallABI.TTY_ECHO;
            if ((lflag & L_ISIG) != 0)
                mode = mode | M12.Abi.SyscallABI.TTY_ISIG;
            return Native(pid, LP_ENOTTY, tty, fd, M12.Abi.SyscallABI.TC_SETMODE, mode);
        }
        if (req == 0x540F || req == 0x541B)                 // TIOCGPGRP, FIONREAD
        {
            if (arg < 0 || UserAccess.IsValidUserBufferForWrite(arg, 4) == 0)
                return Err(Capability.EFAULT);
            Table[pid].LalStatusPtr = arg;
            if (req == 0x540F)
                return Native(pid, LP_INTOUT, tty, fd, M12.Abi.SyscallABI.TC_GETPGRP, 0);
            return Native(pid, LP_INTOUT, tty, fd, M12.Abi.SyscallABI.TC_STAT, 0);
        }
        if (req == 0x5410)                                  // TIOCSPGRP
        {
            if (arg < 0 || UserCopy.CanRead(arg, 4) == 0)
                return Err(Capability.EFAULT);
            return Native(pid, LP_PLAIN, tty, fd, M12.Abi.SyscallABI.TC_SETPGRP, (int)UserCopy.ReadU32FromUserOrFault(arg));
        }
        if (req == 0x5413)                                  // TIOCGWINSZ
        {
            if (arg < 0 || UserAccess.IsValidUserBufferForWrite(arg, 8) == 0)
                return Err(Capability.EFAULT);
            Table[pid].LalStatusPtr = arg;
            return Native(pid, LP_WINSZ, tty, fd, M12.Abi.SyscallABI.TC_GETMODE, 0);
        }
        if (req == 0x540E)                                  // TIOCSCTTY
            return Native(pid, LP_PLAIN, tty, fd, M12.Abi.SyscallABI.TC_SETCTTY, 0);
        return Err(ENOTTY);
    }

    // TCGETS: the struct termios (36 bytes) of a terminal in native mode m
    private static long PutTermios(long p, int m)
    {
        int lflag = 0;
        if ((m & M12.Abi.SyscallABI.TTY_ICANON) != 0)
            lflag = lflag | L_ICANON | L_IEXTEN;
        if ((m & M12.Abi.SyscallABI.TTY_ECHO) != 0)
            lflag = lflag | L_ECHO | L_ECHOE | L_ECHOK;
        if ((m & M12.Abi.SyscallABI.TTY_ISIG) != 0)
            lflag = lflag | L_ISIG;
        if (UserAccess.IsValidUserBufferForWrite(p, 36) == 0)
            return Err(Capability.EFAULT);
        UserCopy.WriteU32ToUser(p, 0x100);                 // c_iflag: ICRNL
        UserCopy.WriteU32ToUser(p + 4, 0x5);               // c_oflag: OPOST | ONLCR
        UserCopy.WriteU32ToUser(p + 8, 0xBF);              // c_cflag: B38400 | CS8 | CREAD
        UserCopy.WriteU32ToUser(p + 12, lflag);
        // c_line 0, then c_cc[]: VINTR ^C, VQUIT ^\, VERASE DEL, VKILL ^U,
        // VEOF ^D, VTIME 0, VMIN 1, VSWTC 0, VSTART ^Q, VSTOP ^S, VSUSP ^Z,
        // VEOL 0, VREPRINT ^R, VDISCARD ^O, VWERASE ^W, VLNEXT ^V, VEOL2 0
        UserCopy.WriteU32ToUser(p + 16, 0x7F1C0300);       // c_line, VINTR, VQUIT, VERASE
        UserCopy.WriteU32ToUser(p + 20, 0x01000415);       // VKILL, VEOF, VTIME, VMIN
        UserCopy.WriteU32ToUser(p + 24, 0x1A131100);       // VSWTC, VSTART, VSTOP, VSUSP
        UserCopy.WriteU32ToUser(p + 28, 0x170F1200);       // VEOL, VREPRINT, VDISCARD, VWERASE
        UserCopy.WriteU32ToUser(p + 32, 0x00000016);       // VLNEXT, VEOL2, c_cc[17..18]
        return 0;
    }

    // setitimer(which, new, old) / getitimer(which, cur): struct itimerval
    // = { it_interval, it_value } of timevals (16 bytes each)
    private static long LalItimer(int pid, int n, int which, long a2, long a3)
    {
        if (which == 1 || which == 2)
            return Err(Capability.ENOSYS);               // ITIMER_VIRTUAL / ITIMER_PROF
        if (which != 0)
            return Err(Capability.EINVAL);
        long outp = a2;                                  // getitimer: the result
        if (n == NR_setitimer)
            outp = a3;
        long op = 0;
        if (outp != 0)
        {
            op = Ptr(outp);
            if (op < 0 || UserAccess.IsValidUserBufferForWrite(op, 32) == 0)
                return Err(Capability.EFAULT);
        }
        long newMs = -1, newIv = 0;
        if (n == NR_setitimer && a2 != 0)
        {
            long np = Ptr(a2);
            if (np < 0 || UserCopy.CanRead(np, 32) == 0)
                return Err(Capability.EFAULT);
            long isec = UserCopy.ReadU64FromUser(np), iusec = UserCopy.ReadU64FromUser(np + 8);
            long vsec = UserCopy.ReadU64FromUser(np + 16), vusec = UserCopy.ReadU64FromUser(np + 24);
            if (isec < 0 || vsec < 0 || iusec < 0 || iusec >= 1000000 || vusec < 0 || vusec >= 1000000)
                return Err(Capability.EINVAL);
            if (isec > 100000000L)
                isec = 100000000L;
            if (vsec > 100000000L)
                vsec = 100000000L;
            newIv = isec * 1000 + (iusec + 999) / 1000;
            newMs = vsec * 1000 + (vusec + 999) / 1000;
        }
        if (op != 0)
        {
            long left = TimerLeft(pid);
            long iv = TimerInterval(pid);
            UserCopy.WriteU64ToUser(op, iv / 1000);
            UserCopy.WriteU64ToUser(op + 8, (iv % 1000) * 1000);
            UserCopy.WriteU64ToUser(op + 16, left / 1000);
            UserCopy.WriteU64ToUser(op + 24, (left % 1000) * 1000);
        }
        if (newMs >= 0)
            TimerSet(pid, newMs, newIv);
        return 0;
    }

    // poll/select: one readiness query of the VFS server (FO_POLL /
    // FO_SELECT); nothing ready and time left - a 10 ms sleep (a caught
    // signal ends it: EINTR), then the call runs again. ms < 0: no timeout.
    private static long LalWait(int pid, int op, int nfds, long a, long other, long ms)
    {
        int ph = Table[pid].LalPollPhase;
        if (ph == 1)
        {
            Table[pid].LalPollPhase = 2;
            return Native(pid, LP_RESTART, M12.Abi.SyscallABI.SYS_SLEEP, 10, 0, 0);
        }
        if (ph == 0)
        {
            if (ms < 0)
                Table[pid].LalPollEnd = -1;
            else
                Table[pid].LalPollEnd = Clock.NowMs() + ms;
        }
        Table[pid].LalPollPhase = 0;
        fsNextOther = other;
        return Native(pid, LP_POLL, M12.Abi.SyscallABI.SYS_FDOP, nfds, op, a);
    }

    // ppoll / pselect6 with a signal mask: it replaces the caller's mask
    // for the whole call - a fresh call (phase 0) saves the caller's; the
    // re-issues of the same call keep it
    private static long PollMaskBegin(int pid, long linuxSet)
    {
        if (Table[pid].LalPollPhase == 0)
        {
            Table[pid].LalPollMasked = 0;                     // never a stale one of a killed call
            if (linuxSet == -1)
                return 0;
            Table[pid].LalPollSaved = Signal.GetBlocked(pid);
            Table[pid].LalPollMasked = 1;
        }
        if (linuxSet != -1 && Table[pid].LalPollMasked != 0)
            Signal.SetBlocked(pid, MaskFromLinux(linuxSet));
        return 0;
    }

    // The call is over: the saved mask comes back the way sigsuspend's does
    // (BeginSuspend) - the DeliverPending that follows restores it, or, when
    // a handler runs for a signal the call's mask let through, saves it in
    // the frame so sigreturn restores it (Linux: restore_sigmask).
    private static void PollMaskEnd(int pid)
    {
        if (Table == null || Table[pid].LalPollMasked != 1)
            return;
        Table[pid].LalPollMasked = 2;                         // handed over
        Signal.BeginSuspend(pid, Table[pid].LalPollSaved);
    }

    // Native()'s direct return: no DeliverPending follows (its AfterSyscall
    // ran inside Syscall.Handle) - a mask PollMaskEnd handed over comes back
    // here. A signal it unblocks is delivered at the next kernel exit.
    private static void PollMaskSettle(int pid)
    {
        if (Table == null || Table[pid].LalPollMasked != 2)
            return;
        Table[pid].LalPollMasked = 0;
        if (Signal.IsSuspended(pid) == 0)
            return;                                      // DeliverPending restored it already
        Signal.SetBlocked(pid, Signal.GetSuspendMask(pid));
        Signal.EndSuspend(pid);
    }

    // poll/select would go on waiting (nothing ready, or its 10 ms sleep
    // over) but a signal is about to run its handler: the call ends with
    // EINTR instead (Linux: a handler during poll/select is always EINTR -
    // with ppoll/pselect's mask the very signal it let through)
    private static int PollSignalled(int pid, int post, int r)
    {
        if (Signal.Deliverable(pid) == 0)
            return 0;
        if (post == LP_POLL && r == 0)
            return 1;
        if (post == LP_RESTART && r != -1 && Table[pid].LalPollPhase == 2)
            return 1;                                    // the loop's sleep
        return 0;
    }

    // 1 (and the next issue sleeps first) while the deadline is ahead
    private static int PollKeepWaiting(int pid)
    {
        long end = Table[pid].LalPollEnd;
        if (end != -1 && Clock.NowMs() >= end)
            return 0;
        Table[pid].LalPollPhase = 1;
        return 1;
    }

    // a timeout in ms from a struct timespec (sec, nsec) or timeval (sec,
    // usec) at p; -1 = none (NULL), -2 = invalid, -3 = unreadable
    private static long TimeoutMs(long p, int micro)
    {
        if (p == 0)
            return -1;
        long tp = Ptr(p);
        if (tp < 0 || UserCopy.CanRead(tp, 16) == 0)
            return -3;
        long s = UserCopy.ReadU64FromUser(tp);
        long f = UserCopy.ReadU64FromUser(tp + 8);
        long lim = 1000000000L;
        if (micro != 0)
            lim = 1000000L;
        if (s < 0 || f < 0 || f >= lim)
            return -2;
        if (s > 100000000L)
            s = 100000000L;                              // ~3 years: "forever" enough
        long ms = s * 1000;
        if (micro != 0)
            return ms + (f + 999) / 1000;
        return ms + (f + 999999) / 1000000;
    }

    private static long LalPoll(int pid, int n, long fds, long nfds, long tmo, long sigmask, int isPpoll)
    {
        if (nfds < 0 || nfds > M12.Abi.KernelConstants.FD_LIMIT)    // poll: any fd (select: FD_SETSIZE 1024, below)
            return Err(Capability.EINVAL);
        long fp = 0;
        if (nfds > 0)
        {
            fp = Ptr(fds);
            if (fp < 0 || UserAccess.IsValidUserBufferForWrite(fp, (int)nfds * 8) == 0)
                return Err(Capability.EFAULT);
        }
        long ms = tmo;
        long set = -1;                                   // -1: no mask for the wait
        if (isPpoll != 0)
        {
            if (sigmask != 0)
            {
                long sp = Ptr(sigmask);
                if (sp < 0 || UserCopy.CanRead(sp, 8) == 0)
                    return Err(Capability.EFAULT);
                set = UserCopy.ReadU64FromUser(sp);
            }
            ms = TimeoutMs(tmo, 0);
            if (ms == -2)
                return Err(Capability.EINVAL);
            if (ms == -3)
                return Err(Capability.EFAULT);
        }
        else if ((int)tmo < 0)
            ms = -1;
        else
            ms = (int)tmo;
        PollMaskBegin(pid, set);
        Table[pid].LalSelBytes = 0;
        return LalWait(pid, M12.Abi.SyscallABI.FO_POLL, (int)nfds, fp, 0, ms);
    }

    private static long LalSelect(int pid, int nfds, long rd, long wr, long ex, long tmo, long sigdata, int isPselect)
    {
        if (nfds < 0 || nfds > 1024)
            return Err(Capability.EINVAL);
        int bytes = ((nfds + 63) / 64) * 8;
        long r = 0, w = 0, e = 0;
        if (rd != 0)
        {
            r = Ptr(rd);
            if (r < 0 || UserAccess.IsValidUserBufferForWrite(r, bytes) == 0)
                return Err(Capability.EFAULT);
        }
        if (wr != 0)
        {
            w = Ptr(wr);
            if (w < 0 || UserAccess.IsValidUserBufferForWrite(w, bytes) == 0)
                return Err(Capability.EFAULT);
        }
        if (ex != 0)
        {
            e = Ptr(ex);
            if (e < 0 || UserAccess.IsValidUserBufferForWrite(e, bytes) == 0)
                return Err(Capability.EFAULT);
        }
        long set = -1;                                   // -1: no mask for the wait
        if (isPselect != 0 && sigdata != 0)
        {
            // { const sigset_t *ss; size_t ss_len; }
            long sd = Ptr(sigdata);
            if (sd < 0 || UserCopy.CanRead(sd, 16) == 0)
                return Err(Capability.EFAULT);
            long ssp = UserCopy.ReadU64FromUser(sd);
            if (ssp != 0)
            {
                if (UserCopy.ReadU64FromUser(sd + 8) != 8)
                    return Err(Capability.EINVAL);
                long sp = Ptr(ssp);
                if (sp < 0 || UserCopy.CanRead(sp, 8) == 0)
                    return Err(Capability.EFAULT);
                set = UserCopy.ReadU64FromUser(sp);
            }
        }
        int micro = 1;                                   // select: a timeval; pselect6: a timespec
        if (isPselect != 0)
            micro = 0;
        long ms = TimeoutMs(tmo, micro);
        if (ms == -2)
            return Err(Capability.EINVAL);
        if (ms == -3)
            return Err(Capability.EFAULT);
        // no exceptional conditions on M12: that set comes back empty
        int i = 0;
        while (e != 0 && i < bytes)
        {
            UserCopy.WriteU32ToUser(e + i, 0);
            i = i + 4;
        }
        // the server leaves the sets alone while nothing is ready (each 10 ms
        // re-issue asks with them); a timeout empties them here, as on Linux
        // the write set goes to the VFS server in VR_OTHER, 8 bytes (step 4.9)
        Table[pid].LalSelRd = r;
        Table[pid].LalSelWr = w;
        Table[pid].LalSelBytes = bytes;
        PollMaskBegin(pid, set);
        return LalWait(pid, M12.Abi.SyscallABI.FO_SELECT, nfds, r, w, ms);
    }

    // select timed out: its read and write sets come back empty (written in
    // pid's own context, like the rest of the result - LalResult)
    private static void SelectEmpty(int pid)
    {
        int i = 0;
        while (i < Table[pid].LalSelBytes)
        {
            if (Table[pid].LalSelRd != 0)
                UserCopy.WriteU32ToUser(Table[pid].LalSelRd + i, 0);
            if (Table[pid].LalSelWr != 0)
                UserCopy.WriteU32ToUser(Table[pid].LalSelWr + i, 0);
            i = i + 4;
        }
        Table[pid].LalSelBytes = 0;
    }

    private static long LalResult(int pid, int post, int r)
    {
        if (post == LP_POLL || (post == LP_RESTART && r == -1))
        {
            Table[pid].LalPollPhase = 0;
            PollMaskEnd(pid);
        }
        if (post == LP_POLL && r == 0 && Table[pid].LalSelBytes > 0)
            SelectEmpty(pid);
        if (post == LP_MMAP)
            return MmapFileDone(pid, r);
        if (post == LP_MMAPSH)
            return MmapSharedDone(pid, r);
        // lseek's position whole (LSEEK_WIDE): low 32 bits the value, the
        // high ones in the aux word, bit 31 set; no bit 31: an error
        if (post == LP_SEEK64)
        {
            int aux = Table[pid].FsAux;
            if ((aux & int.MinValue) != 0)
                return ((long)(aux & 0x7FFFFFFF) << 32) | (uint)r;
            if (r != -1)
                return Err(Capability.EIO);
        }
        if (r == -1)
        {
            int e = Capability.GetErrno(pid);
            if (post == LP_ENOTTY)
                return Err(ENOTTY);
            if (e <= 0)
                e = Capability.EIO;
            if (post == LP_SLEEP && e == Capability.EINTR && Table[pid].LalRemPtr != 0)
            {
                long left = Table[pid].LalSleepEnd - Clock.NowMs();
                if (left < 0)
                    left = 0;
                Timespec(Table[pid].LalRemPtr, left);
            }
            return Err(e);
        }
        if (post == LP_TCGETS)
            return PutTermios(Table[pid].LalStatusPtr, r);
        if (post == LP_INTOUT)
        {
            if (UserCopy.WriteU32ToUser(Table[pid].LalStatusPtr, r) != UserCopy.OK)
                return Err(Capability.EFAULT);
            return 0;
        }
        if (post == LP_WINSZ)
        {
            // M12's one screen: its grid (TextPage.Cols x Rows - from the
            // framebuffer, 80x25 before; no pixel size)
            if (UserCopy.WriteU32ToUser(Table[pid].LalStatusPtr, TextPage.Rows | (TextPage.Cols << 16)) != UserCopy.OK
                || UserCopy.WriteU32ToUser(Table[pid].LalStatusPtr + 4, 0) != UserCopy.OK)
                return Err(Capability.EFAULT);
            return 0;
        }
        if (post == LP_ZERO || post == LP_ENOTTY || post == LP_SLEEP)
            return 0;
        if (post == LP_NOLINK)
            return Err(Capability.EINVAL);               // readlink: it exists and is no symlink
        if (post == LP_FLAGS)
            return LinuxFlags(r);
        if (post == LP_RESTART)
            return Err(Capability.EINTR);                // (a re-issue is done in LalResume)
        // wait4's status: an unwritable pointer is EFAULT, as on Linux (the
        // child is reaped all the same)
        if (post == LP_WAIT4 && r > 0 && Table[pid].LalStatusPtr != 0
            && UserCopy.WriteU32ToUser(Table[pid].LalStatusPtr, LinuxWaitStatus(Table[pid].LastWaitStatus)) != UserCopy.OK)
            return Err(Capability.EFAULT);
        // the reaped child's CPU time (a stopped child reported by WUNTRACED: 0)
        if ((post == LP_WAIT4 || post == LP_WAITID) && r > 0 && Table[pid].LalRusagePtr != 0)
        {
            long ms = 0;
            if ((Table[pid].LastWaitStatus & M12.Abi.SyscallABI.W_STOPPED) == 0)
                ms = CpuMillis(pid, 2);
            if (PutRusage(Table[pid].LalRusagePtr, ms) != 0)
                return Err(Capability.EFAULT);
        }
        if (post == LP_WAITID)
            return WaitidDone(pid, r);
        return r;
    }

    // waitid's siginfo (Linux, 128 bytes): si_signo SIGCHLD, si_code
    // CLD_EXITED / CLD_KILLED / CLD_STOPPED, si_pid, si_uid, si_status; all
    // zero when WNOHANG found nobody (r == 0). waitid itself returns 0.
    private static long WaitidDone(int pid, int r)
    {
        long info = Table[pid].LalStatusPtr;
        if (info == 0)
            return 0;
        int i = 0;
        while (i < 128)
        {
            if (UserCopy.WriteU64ToUser(info + i, 0) != UserCopy.OK)
                return Err(Capability.EFAULT);
            i = i + 8;
        }
        if (r <= 0)
            return 0;
        int st = Table[pid].LastWaitStatus;
        int code = 1;                                    // CLD_EXITED
        int status = st & 0xFF;
        if ((st & M12.Abi.SyscallABI.W_STOPPED) != 0)
            code = 5;                                    // CLD_STOPPED
        else if (st >= 128 && st < 128 + 64)
        {
            code = 2;                                    // CLD_KILLED
            status = st - 128;
        }
        if (UserCopy.WriteU32ToUser(info, Signal.SIGCHLD) != UserCopy.OK
            || UserCopy.WriteU32ToUser(info + 8, code) != UserCopy.OK
            || UserCopy.WriteU32ToUser(info + 16, r) != UserCopy.OK
            || UserCopy.WriteU32ToUser(info + 24, status) != UserCopy.OK)
            return Err(Capability.EFAULT);
        return 0;
    }

    // M12 status (exit code / 128 + signal / W_STOPPED | signal) -> Linux's
    // wait status word.
    private static int LinuxWaitStatus(int st)
    {
        if ((st & M12.Abi.SyscallABI.W_STOPPED) != 0)
            return ((st & 0xFF) << 8) | 0x7F;
        if (st >= 128 && st < 128 + 64)
            return st - 128;
        return (st & 0xFF) << 8;
    }

    /// <summary>A syscall about to be re-issued (RIP back over the 2-byte
    /// instruction: an exec whose image the VFS server staged, fork/exec after
    /// a pending exit, SA_RESTART, a stopped job continued): the number rax
    /// must hold. `syscall` (LAL) re-enters LalHandle, so it is the Linux
    /// number of the call in flight - and the native result conversion for
    /// it is off (the re-issued call does its own).</summary>
    private static int RestartNumber(int pid, int native)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return native;
        if (Table[pid].LalPost != LP_NONE)
        {
            Table[pid].LalPost = LP_NONE;
            return Table[pid].LalNr;
        }
        // a blocked LAL call already converted at resume (LalResume runs
        // before the handler frame is built): still the Linux number
        if (Table[pid].LalLast != 0)
            return Table[pid].LalNr;
        return native;
    }

    /// <summary>SwitchTo, right before pid resumes: a blocked LAL syscall
    /// was completed natively (-1 + errno, 32-bit) - give it the LAL shape.</summary>
    private static void LalResume(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap || Table[pid].LalPost == LP_NONE)
            return;
        int post = Table[pid].LalPost;
        Table[pid].LalPost = LP_NONE;
        long ctx = ContextAddr(pid);
        int r = (int)Memory.ReadU64(ctx + M12.Abi.ProcessContext.CTX_RAX);
        if (PollSignalled(pid, post, r) != 0)
            r = Capability.FailFor(pid, Capability.EINTR);
        if (post == LP_RESTART && r != -1)
        {
            LalRewind(pid);                       // the wait is over: issue the call again
            return;
        }
        if (post == LP_POLL && r == 0 && PollKeepWaiting(pid) != 0)
        {
            LalRewind(pid);                       // nothing ready yet: sleep, then ask again
            return;
        }
        Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RAX, LalResult(pid, post, r));
        Prof.LpEnd(pid, Table[pid].LalNr);
    }

    // LP_RESTART: back over the 2-byte `syscall`, rax = the Linux number -
    // the call runs again when pid resumes (getrandom waiting for the RNG)
    private static void LalRewind(int pid)
    {
        long ctx = ContextAddr(pid);
        Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RIP, Memory.ReadU64(ctx + M12.Abi.ProcessContext.CTX_RIP) - 2);
        Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RAX, Table[pid].LalNr);
    }

    /// <summary>AfterSyscall, a signal to deliver on the way out: the result
    /// goes into the saved context - in its LAL shape if pid is in a LAL
    /// call (the conversion in Native() never runs: delivery does not
    /// return there).</summary>
    private static void LalSetReturn(int pid, int r)
    {
        if (Table == null || pid < 0 || pid >= SlotCap || Table[pid].LalPost == LP_NONE)
        {
            ProcessSetReturnValue(pid, r);
            return;
        }
        int post = Table[pid].LalPost;
        Table[pid].LalPost = LP_NONE;
        if (PollSignalled(pid, post, r) != 0)
            r = Capability.FailFor(pid, Capability.EINTR);
        if (post == LP_RESTART && r != -1)
        {
            LalRewind(pid);
            return;
        }
        if (post == LP_POLL && r == 0 && PollKeepWaiting(pid) != 0)
        {
            LalRewind(pid);
            return;
        }
        Memory.WriteU64(ContextAddr(pid) + M12.Abi.ProcessContext.CTX_RAX, LalResult(pid, post, r));
        Prof.LpEnd(pid, Table[pid].LalNr);
    }

    // Linux open flags -> M12's (O_RDONLY/WRONLY/RDWR are the same values);
    // -1 = a flag M12 cannot honour. Every accepted flag has a decision:
    //   real:  O_CREAT O_TRUNC O_APPEND (every write) O_DIRECTORY (ENOTDIR on a
    //          file) O_CLOEXEC O_EXCL - mapped to the native bits below;
    //   exact no-ops on M12 (the guarantee holds by construction):
    //     O_NOFOLLOW  - fail if the last component is a symlink: M12 has none;
    //     O_NOATIME   - do not update the access time: FAT32 never writes one
    //                   (reads change no metadata), st_atime is always 0;
    //     O_NOCTTY    - do not make a terminal the controlling one: open never
    //                   does on M12 (only TC_SETCTTY);
    //     O_LARGEFILE - 64-bit offsets: always so in LAL (Linux ignores it on
    //                   x86-64 too; offsets and positions are whole:
    //                   files end at the file system's limit);
    //     O_NONBLOCK  - only together with O_DIRECTORY (opendir): a directory
    //                   never blocks. On a file / pipe / terminal it is refused
    //                   (M12 has no non-blocking I/O).
    //   refused (EINVAL): O_SYNC, O_DSYNC, O_DIRECT, O_ASYNC, O_PATH, O_TMPFILE
    //   and anything unknown. `test helloc` group 36.
    private static int OpenFlags(long f)
    {
        // O_PATH: an fd that only names the file (fstat, *at, a directory
        // operand - cp/mv/ls open their target this way). Linux takes only
        // O_DIRECTORY / O_NOFOLLOW / O_CLOEXEC with it and ignores the rest;
        // M12 opens it read-only (read on it is not refused with EBADF).
        if ((f & L_O_PATH) != 0)
        {
            int pm = M12.Abi.SyscallABI.O_RDONLY;
            if ((f & L_O_DIRECTORY) != 0) pm = pm | M12.Abi.SyscallABI.O_DIRECTORY;
            if ((f & L_O_CLOEXEC) != 0) pm = pm | M12.Abi.SyscallABI.O_CLOEXEC;
            return pm;
        }
        long known = 3 | L_O_CREAT | L_O_EXCL | L_O_NOCTTY | L_O_TRUNC | L_O_APPEND | L_O_NONBLOCK
            | L_O_LARGEFILE | L_O_DIRECTORY | L_O_NOFOLLOW | L_O_NOATIME | L_O_CLOEXEC;
        if ((f & ~known) != 0 || (f & 3) == 3)
            return -1;                              // O_SYNC, O_DIRECT, O_PATH, O_TMPFILE, ...
        // O_NONBLOCK: a regular file or a directory never blocks - nothing
        // to change (Linux ignores it there too); a terminal would need
        // non-blocking reads, which M12 has not: the open refuses it for a
        // terminal path (TtyPath)
        int m = (int)(f & 3);
        if ((f & L_O_CREAT) != 0) m = m | M12.Abi.SyscallABI.O_CREAT;
        if ((f & L_O_TRUNC) != 0) m = m | M12.Abi.SyscallABI.O_TRUNC;
        if ((f & L_O_APPEND) != 0) m = m | M12.Abi.SyscallABI.O_APPEND;
        if ((f & L_O_DIRECTORY) != 0) m = m | M12.Abi.SyscallABI.O_DIRECTORY;
        if ((f & L_O_CLOEXEC) != 0) m = m | M12.Abi.SyscallABI.O_CLOEXEC;
        if ((f & L_O_EXCL) != 0) m = m | M12.Abi.SyscallABI.O_EXCL;
        return m;
    }

    // s (ASCII, shorter than the field) into a zero-padded field
    private static int PutBytes(long dst, string s, int field)
    {
        for (int i = 0; i < field; i++)
        {
            int b = 0;
            if (i < s.Length)
                b = s[i];
            if (UserCopy.WriteU8ToUser(dst + i, b) != UserCopy.OK)
                return -1;
        }
        return 0;
    }

    private static long Timespec(long p, long ms)
    {
        if (UserCopy.WriteU64ToUser(p, ms / 1000) != UserCopy.OK
            || UserCopy.WriteU64ToUser(p + 8, (ms % 1000) * 1000000) != UserCopy.OK)
            return Err(Capability.EFAULT);
        return 0;
    }

    // Time precision (honest limits): every clock counts milliseconds (Clock)
    // (clock_getres says so); CLOCK_REALTIME = the RTC at boot + ticks,
    // CLOCK_MONOTONIC/BOOTTIME = ticks since boot - two clocks, never mixed.
    // A timespec read in is converted to ms rounded UP (a sleep is never
    // shorter than asked); one written out has tv_nsec a multiple of 1e6.
    // No sub-millisecond timing until a finer clock (TSC / HPET) is wired.
    private const long MS_SATURATED = 0x3FFFFFFFFFFFFFFFL;

    // a struct timespec in user memory -> milliseconds (rounded up), -1 bad
    // value (tv_nsec outside [0, 1e9), tv_sec < 0), -2 unreadable. A valid
    // but huge tv_sec saturates (no overflow, no false EINVAL): Linux takes
    // any non-negative tv_sec.
    private static long TimespecMs(long p)
    {
        if (p < 0 || UserCopy.CanRead(p, 16) == 0)
            return -2;
        long sec = UserCopy.ReadU64FromUser(p);
        long ns = UserCopy.ReadU64FromUser(p + 8);
        if (sec < 0 || ns < 0 || ns >= 1000000000)
            return -1;
        if (sec > (MS_SATURATED - 1000) / 1000)
            return MS_SATURATED;
        return sec * 1000 + (ns + 999999) / 1000000;
    }

    // a clock's current time in ms; -1 = a clock M12 does not have (the
    // per-process / per-thread CPU-time clocks: no CPU accounting yet)
    private static long ClockMs(long id)
    {
        if (id == CLOCK_REALTIME || id == CLOCK_REALTIME_COARSE)
            return RTC.NowMs();
        if (id == CLOCK_MONOTONIC || id == CLOCK_MONOTONIC_RAW || id == CLOCK_MONOTONIC_COARSE
            || id == CLOCK_BOOTTIME)
            return Clock.NowMs();
        return -1;
    }

    // a Linux sigset (bit n-1 = signal n) -> M12's mask (bit n = signal n);
    // signals above M12's 23 can never be generated here, so they drop out
    private static int MaskFromLinux(long set)
    {
        return (int)(set << 1) & Signal.ALL_MASK;
    }

    private static long MaskToLinux(int m)
    {
        return (long)(uint)m >> 1;
    }

    // Linux sa_flags of sig's current action (oldact)
    private static long ActionFlags(int pid, int sig)
    {
        if (Signal.IsLal(pid, sig) != 0)
            return Signal.GetLalFlags(pid, sig);
        int f = Signal.GetFlags(pid, sig);
        long l = 0;
        if ((f & Signal.SA_RESTART) != 0) l = l | L_SA_RESTART;
        if ((f & Signal.SA_NODEFER) != 0) l = l | L_SA_NODEFER;
        if ((f & Signal.SA_RESETHAND) != 0) l = l | L_SA_RESETHAND;
        if ((f & Signal.SA_NOCLDSTOP) != 0) l = l | L_SA_NOCLDSTOP;
        return l;
    }

    // rt_sigaction(sig, act, oldact, sigsetsize): Linux's checks in Linux's
    // order, then oldact = the action before, then the new one.
    private static long SigAction(int pid, long sigL, long actL, long oldL, long setsize)
    {
        if (setsize != 8)
            return Err(Capability.EINVAL);
        if (sigL < 1 || sigL > 64)
            return Err(Capability.EINVAL);
        int sig = (int)sigL;
        // 24..64 are Linux signals M12 has no number for: refused, not
        // accepted and silently never delivered
        if (Signal.IsValidSignal(sig) == 0)
            return Err(Capability.EINVAL);
        long act = Ptr(actL);
        long old = Ptr(oldL);
        if ((actL != 0 && act < 0) || (oldL != 0 && old < 0))
            return Err(Capability.EFAULT);
        long handler = 0, flags = 0, restorer = 0, set = 0;
        if (actL != 0)
        {
            if (sig == Signal.SIGKILL || sig == Signal.SIGSTOP)
                return Err(Capability.EINVAL);
            if (UserCopy.CanRead(act, 32) == 0)
                return Err(Capability.EFAULT);
            handler = UserCopy.ReadU64FromUser(act);
            flags = UserCopy.ReadU64FromUser(act + 8);
            restorer = UserCopy.ReadU64FromUser(act + 16);
            set = UserCopy.ReadU64FromUser(act + 24);
            long known = L_SA_NOCLDSTOP | L_SA_SIGINFO | L_SA_RESTORER | L_SA_ONSTACK
                | L_SA_RESTART | L_SA_NODEFER | L_SA_RESETHAND;
            // SA_NOCLDWAIT and anything else: not implemented - refused.
            // (SA_NOCLDSTOP: Signal.SA_NOCLDSTOP, honoured by ReportStop.
            // SA_ONSTACK: the sigaltstack, if one is set. SA_RESTORER: the
            // frame returns to sa_restorer - LalSignal.cs.)
            if ((flags & ~known) != 0)
                return Err(Capability.EINVAL);
            if (handler != Signal.SIG_DFL && handler != Signal.SIG_IGN)
            {
                if (Ptr(handler) < 0)
                    return Err(Capability.EFAULT);
                // the CPU faults (SIGSEGV/SIGILL/SIGFPE) cannot be caught on
                // M12 - a missing feature, not a bad argument
                if (Signal.CanInstallHandler(sig) == 0)
                    return Err(Capability.ENOSYS);
                int ce = CheckHandler(pid, sig, handler);   // whole: libc's code is mmapped high (step 4.10)
                if (ce != 0)
                    return Err(ce);
            }
        }
        // the old action, before it changes
        long oHandler = Signal.GetHandler(pid, sig);
        long oFlags = ActionFlags(pid, sig);
        long oRestorer = 0;
        if (Signal.IsLal(pid, sig) != 0)
            oRestorer = Signal.GetLalRestorer(pid, sig);
        long oSet = MaskToLinux(Signal.GetHandlerMask(pid, sig));
        if (actL != 0)
        {
            int mf = 0;
            if ((flags & L_SA_RESTART) != 0) mf = mf | Signal.SA_RESTART;
            if ((flags & L_SA_NODEFER) != 0) mf = mf | Signal.SA_NODEFER;
            if ((flags & L_SA_RESETHAND) != 0) mf = mf | Signal.SA_RESETHAND;
            if ((flags & L_SA_NOCLDSTOP) != 0 && sig == Signal.SIGCHLD) mf = mf | Signal.SA_NOCLDSTOP;
            Signal.SetAction(pid, sig, handler, mf, MaskFromLinux(set));
            // the Linux sa_flags + sa_restorer for oldact, whatever the handler
            // (PushFrame enters only real handlers, so DFL/IGN never run)
            Signal.SetLal(pid, sig, flags, restorer);
            DiscardIfIgnored(pid, sig);
        }
        if (oldL != 0)
        {
            if (UserCopy.WriteU64ToUser(old, oHandler) != UserCopy.OK
                || UserCopy.WriteU64ToUser(old + 8, oFlags) != UserCopy.OK
                || UserCopy.WriteU64ToUser(old + 16, oRestorer) != UserCopy.OK
                || UserCopy.WriteU64ToUser(old + 24, oSet) != UserCopy.OK)
                return Err(Capability.EFAULT);
        }
        return 0;
    }

    // rt_sigprocmask(how, set, oldset, sigsetsize): a pending signal that
    // becomes unblocked is delivered before the call returns (AfterSyscall).
    private static long SigProcMask(int pid, long how, long setL, long oldL, long setsize)
    {
        if (setsize != 8)
            return Err(Capability.EINVAL);
        long setp = Ptr(setL);
        long oldp = Ptr(oldL);
        if ((setL != 0 && setp < 0) || (oldL != 0 && oldp < 0))
            return Err(Capability.EFAULT);
        int m = 0;
        if (setL != 0)
        {
            if (how != M12.Abi.SyscallABI.SIG_BLOCK && how != M12.Abi.SyscallABI.SIG_UNBLOCK
                && how != M12.Abi.SyscallABI.SIG_SETMASK)
                return Err(Capability.EINVAL);
            if (UserCopy.CanRead(setp, 8) == 0)
                return Err(Capability.EFAULT);
            m = MaskFromLinux(UserCopy.ReadU64FromUser(setp));
        }
        int old = Signal.GetBlocked(pid);
        if (oldL != 0 && UserCopy.WriteU64ToUser(oldp, MaskToLinux(old)) != UserCopy.OK)
            return Err(Capability.EFAULT);
        if (setL != 0)
        {
            if (how == M12.Abi.SyscallABI.SIG_BLOCK)
                Signal.SetBlocked(pid, old | m);
            else if (how == M12.Abi.SyscallABI.SIG_UNBLOCK)
                Signal.SetBlocked(pid, old & ~m);
            else
                Signal.SetBlocked(pid, m);
        }
        return (int)AfterSyscall(0);
    }

    // nanosleep / clock_nanosleep: sleep ms (relative), rem gets the rest if
    // a signal interrupts it
    private static long SleepMs(int pid, long ms, long rem)
    {
        if (ms <= 0)
            return 0;
        if (ms > 0x7FFFFFFF)
            ms = 0x7FFFFFFF;
        Table[pid].LalRemPtr = rem;
        Table[pid].LalSleepEnd = Clock.NowMs() + ms;
        return Native(pid, LP_SLEEP, M12.Abi.SyscallABI.SYS_SLEEP, (int)ms, 0, 0);
    }

    // clone flags this personality honours: a fork (new address space,
    // own fd table, own signal actions) that may also set / clear the tid
    // words and the TLS base - what glibc's fork() issues
    private const long CLONE_SETTLS = 0x00080000, CLONE_PARENT_SETTID = 0x00100000,
        CLONE_CHILD_CLEARTID = 0x00200000, CLONE_CHILD_SETTID = 0x01000000;

    // clone(flags, newsp, parent_tid, child_tid, tls) as a fork. Anything
    // sharing (CLONE_VM, _FILES, _SIGHAND, _THREAD, ...), a new stack or an
    // exit signal other than SIGCHLD is a thread or a variant M12 has not
    // got: ENOSYS - never a copy pretending to share.
    private static long CloneFork(int pid, long flags, long newsp, long ptid, long ctid, long tls)
    {
        long known = 0xFF | CLONE_SETTLS | CLONE_PARENT_SETTID | CLONE_CHILD_CLEARTID | CLONE_CHILD_SETTID;
        if ((flags & ~known) != 0 || newsp != 0 || (flags & 0xFF) != Signal.SIGCHLD)
            return Err(Capability.ENOSYS);
        long pt = Ptr(ptid);
        long ct = Ptr(ctid);
        if (((flags & CLONE_PARENT_SETTID) != 0 && pt < 0)
            || ((flags & (CLONE_CHILD_SETTID | CLONE_CHILD_CLEARTID)) != 0 && ct < 0))
            return Err(Capability.EFAULT);
        if ((flags & CLONE_SETTLS) != 0 && (tls < 0 || tls > 0x00007FFFFFFFFFFFL))
            return Err(Capability.EPERM);
        // Every tid word must be writable BEFORE the child exists: the child is
        // a copy of this address space, so what is writable here is writable
        // there (copy-on-write included). A bad pointer creates nothing.
        if ((flags & CLONE_PARENT_SETTID) != 0 && UserAccess.IsValidUserBufferForWrite(pt, 4) == 0)
            return Err(Capability.EFAULT);
        if ((flags & (CLONE_CHILD_SETTID | CLONE_CHILD_CLEARTID)) != 0 && UserAccess.IsValidUserBufferForWrite(ct, 4) == 0)
            return Err(Capability.EFAULT);
        long r = Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_FORK, 0, 0, 0);
        if (r <= 0)
            return r;
        // Only the parent gets here: the child never runs this code. It starts
        // at the instruction after its `syscall`, with rax = 0 and the
        // context fork copied - and it cannot run before this returns (single
        // core, no preemption in the kernel; it is held by the VFS server or
        // queued behind us). So everything the child must see is set here,
        // in its own slots: the tid words in its memory, clear_child_tid, and
        // its FS base (proc_fsbase, loaded by ProcessIretq when it first runs).
        int cpid = (int)r;                           // the child's Pid (the tid words hold it)
        int c = FindByPid(cpid);                     // its slot: it cannot have ended yet
        int bad = 0;
        if ((flags & CLONE_PARENT_SETTID) != 0 && UserCopy.WriteU32ToUser(pt, cpid) != UserCopy.OK)
            bad = 1;
        if ((flags & CLONE_CHILD_SETTID) != 0 && VMA.WriteU32Into(Table[c].Cr3, ct, cpid) != 0)
            bad = 1;                                 // the child's copy of the word
        if ((flags & CLONE_SETTLS) != 0)
        {
            SetFsBase(c, tls);
            if (GetFsBase(c) != tls)
                bad = 1;
        }
        if (bad != 0)
        {
            // Not reachable after the checks above (nothing runs in between),
            // but never a success with a tid or TLS that is not in place: the
            // child, which has not run, is killed and reaped here.
            cloneRollbacks = cloneRollbacks + 1;
            KillOne(c);
            Reap(c);
            return Err(Capability.EFAULT);
        }
        if ((flags & CLONE_CHILD_CLEARTID) != 0)
            Table[c].LalClearTid = ct;
        return r;
    }

    private static int cloneRollbacks;      // clone writes that failed after the fork (diagnostic)

    private const long L_CLONE_VM = 0x100, L_CLONE_VFORK = 0x4000;

    // clone(CLONE_VM | CLONE_VFORK [| exit signal SIGCHLD], newsp) - glibc's
    // posix_spawn: the child shares this address space until it execs or
    // exits (ProcessVfork.cs). Any other sharing or tid / TLS flag: ENOSYS.
    private static long CloneVfork(int pid, long flags, long newsp)
    {
        long known = 0xFF | L_CLONE_VM | L_CLONE_VFORK;
        if ((flags & ~known) != 0 || ((flags & 0xFF) != Signal.SIGCHLD && (flags & 0xFF) != 0))
            return Err(Capability.ENOSYS);
        if (newsp < 0 || newsp >= AddressSpace.HighEnd)
            return Err(Capability.EINVAL);               // a stack anywhere in the user windows (step 4.8)
        return Direct(pid, VforkShared(newsp));
    }

    // getrusage(who, usage): RUSAGE_SELF / RUSAGE_THREAD - this process's CPU
    // time, RUSAGE_CHILDREN - its reaped children's (ProcessAccounting.cs)
    private static long GetRusage(int pid, int who, long buf)
    {
        if (who != 0 && who != -1 && who != 1)
            return Err(Capability.EINVAL);
        if (buf < 0)
            return Err(Capability.EFAULT);
        long ms = CpuMillis(pid, 0);
        if (who == -1)
            ms = CpuMillis(pid, 1);
        if (PutRusage(buf, ms) != 0)
            return Err(Capability.EFAULT);
        return 0;
    }

    // kill / tkill / tgkill with Linux's answers where M12's native call
    // differs: signal 0 checks that the target exists and may be signalled
    // (0 / EPERM) without sending anything; a target that does not exist is
    // ESRCH (native: EINVAL); a Linux signal M12 has no number for (24..64)
    // is EINVAL, as rt_sigaction refuses it. The rest is M12's kill.
    private static long LinuxKill(int self, int target, int sig, int post)
    {
        if (sig < 0 || sig > 64 || (sig != 0 && Signal.IsValidSignal(sig) == 0))
            return Err(Capability.EINVAL);
        if (target == 0 && post != LP_ZERO)
            target = -Table[MmOf(self)].Pgid;        // kill(0, sig): the caller's process group
        if (target == -1 && post != LP_ZERO)
            return Err(Capability.ENOSYS);           // kill(-1, sig): every process - not on M12
        if (target > 0)
        {
            int ts = FindByPid(target);              // a Pid (the native call below converts it again)
            if (ts <= 0 || Table[ts].State == STATE_EMPTY || Table[ts].State == STATE_DEAD)
                return Err(Capability.ESRCH);
            if (sig == 0)
            {
                if (ts != self && MmOf(ts) != MmOf(self) && Table[ts].Parent != self && Capability.Has(self, Capability.CAP_KILL) == 0)
                    return Err(Capability.EPERM);
                return 0;
            }
        }
        else if (sig == 0 && target < -1)
        {
            // kill(-pgid, 0): does the group have a (process) member
            int p = 1;
            while (p < SlotCap)
            {
                if (Table[p].State != STATE_EMPTY && Table[p].State != STATE_DEAD && IsThread(p) == 0 && Table[p].Pgid == -target)
                    return 0;
                p = p + 1;
            }
            return Err(Capability.ESRCH);
        }
        else if (sig == 0)
            return Err(Capability.ENOSYS);           // kill(-1, 0) / kill(0, 0): not yet
        if (post == LP_ZERO)
            sendCode = Signal.SI_TKILL;              // tkill / tgkill (SendSignal resets it)
        long kr = Native(self, post, M12.Abi.SyscallABI.SYS_KILLSIG, target, sig, 0);
        sendCode = Signal.SI_USER;
        if (kr > 0)
            return 0;                                // kill(-pgid): the native call counts the processes; Linux returns 0
        return kr;
    }

    // a file mapping's read has finished (r = bytes read, or -1): the pages
    // get their real protection and mmap returns the address; a failed read
    // takes the mapping back (Linux: the error, nothing mapped)
    private static long MmapFileDone(int pid, int r)
    {
        long at = Table[pid].LalMapAt;
        int len = Table[pid].LalMapLen;
        if (r == -1)
        {
            int e = Capability.GetErrno(pid);
            if (e <= 0)
                e = Capability.EIO;
            if (e == Capability.ESPIPE || e == Capability.EISDIR)
                e = Capability.ENODEV;           // a pipe, terminal or directory: not mappable (Linux)
            VMA.Munmap(at, len);
            return Err(e);
        }
        // the pages read are the file's: cached (copy-on-write here) for the
        // next mapping of it (a FAT file: aux = its identity; 0 = not cacheable)
        int pcId = FsReplyAux(pid) & ~PageCache.WRITABLE;
        if (pcId != 0 && r > 0)
            PageCache.AdoptPrivate(Table[MemOf(pid)].Cr3, at, len, Table[pid].LalMapOff, pcId, r);
        int prot = Table[pid].LalMapProt;
        if (prot != (PROT_READ | PROT_WRITE))
        {
            int noAccess = 0;
            if (prot == VMA.PROT_NONE_K)
                noAccess = 1;
            if (ProtectRange(at, (len + 4095) & -4096, prot & 7, noAccess) != 0)
            {
                VMA.Munmap(at, len);
                return Err(Capability.ENOMEM);
            }
        }
        return at;
    }

    // A MAP_SHARED file mapping's read has finished: its pages become the
    // page cache's frames for (file, page) - shared with every other mapping
    // of that file - with their final protection (PageCache.Adopt). The file
    // must have a VFS identity (FAT: the reply aux); one without (a pipe, a
    // terminal, RamFS /TMP) is ENODEV, as an unmappable file on Linux.
    private static long MmapSharedDone(int pid, int r)
    {
        long at = Table[pid].LalMapAt;
        int len = Table[pid].LalMapLen;
        if (r == -1)
            return MmapFileDone(pid, r);            // the error, nothing mapped
        // aux = backend << 28 | key, bit 27 = the fd was opened for writing
        int aux = FsReplyAux(pid);
        int id = aux & ~PageCache.WRITABLE;
        if (id == 0)
        {
            VMA.Munmap(at, len);
            return Err(Capability.ENODEV);
        }
        // a shared writable mapping writes the file: its fd must allow that
        // (Linux EACCES); a read-only one is kept from mprotect(PROT_WRITE)
        int canWrite = 0;
        if ((aux & PageCache.WRITABLE) != 0)
            canWrite = 1;
        if ((Table[pid].LalMapProt & PROT_WRITE) != 0 && canWrite == 0)
        {
            VMA.Munmap(at, len);
            return Err(Capability.EACCES);
        }
        if (PageCache.Adopt(Table[MemOf(pid)].Cr3, at, (len + 4095) & -4096, Table[pid].LalMapOff, id, r,
                VMA.SharedPteFlags(PROT_READ | PROT_WRITE)) != 0)
        {
            VMA.Munmap(at, len);
            return Err(Capability.ENOMEM);          // the page cache is full
        }
        int prot = Table[pid].LalMapProt;
        if (prot != (PROT_READ | PROT_WRITE))
        {
            int noAccess = 0;
            if (prot == VMA.PROT_NONE_K)
                noAccess = 1;
            if (ProtectRange(at, (len + 4095) & -4096, prot & 7, noAccess) != 0)
            {
                VMA.Munmap(at, len);
                return Err(Capability.ENOMEM);
            }
        }
        if (canWrite == 0)
            VMA.MarkNoWrite(at, at + ((len + 4095) & -4096));
        return at;
    }

    /// <summary>The `syscall` instruction (syscall.asm). Returns rax.</summary>
    // ---- sockets (docs/EN/Sockets.md) ----

    // socket(2) and the rest: one SYS_SOCKCALL to the VFS server's socket
    // backend carrying every argument (VR_A1 = the SK_* op, VR_A2.. = the
    // Linux arguments in order). A pointer must fit the user window here;
    // what it points at is checked there, by its copies.
    private static long LalSock(int pid, int n, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        if (n == NR_socketpair)
        {
            // no AF_UNIX on M12 yet; an AF_INET pair does not exist on Linux either
            if ((int)a1 == 1)
                return Err(M12.Abi.SyscallABI.EAFNOSUPPORT);
            return Err(M12.Abi.SyscallABI.EOPNOTSUPP);
        }
        int op = M12.Abi.SyscallABI.SK_SOCKET;
        int args = 3;
        int ptrs = 0;                                    // bit k: argument k + 1 is a pointer
        if (n == NR_bind || n == NR_connect)
        {
            op = n == NR_bind ? M12.Abi.SyscallABI.SK_BIND : M12.Abi.SyscallABI.SK_CONNECT;
            ptrs = 2;
        }
        else if (n == NR_listen)
        {
            op = M12.Abi.SyscallABI.SK_LISTEN;
            args = 2;
        }
        else if (n == NR_accept || n == NR_accept4)
        {
            op = M12.Abi.SyscallABI.SK_ACCEPT;
            ptrs = 2 | 4;
            if (n == NR_accept4)
                args = 4;
        }
        else if (n == NR_sendto || n == NR_recvfrom)
        {
            op = n == NR_sendto ? M12.Abi.SyscallABI.SK_SENDTO : M12.Abi.SyscallABI.SK_RECVFROM;
            args = 6;
            ptrs = n == NR_sendto ? 2 | 16 : 2 | 16 | 32;
        }
        else if (n == NR_sendmsg || n == NR_recvmsg)
        {
            op = n == NR_sendmsg ? M12.Abi.SyscallABI.SK_SENDMSG : M12.Abi.SyscallABI.SK_RECVMSG;
            ptrs = 2;
        }
        else if (n == NR_shutdown)
        {
            op = M12.Abi.SyscallABI.SK_SHUTDOWN;
            args = 2;
        }
        else if (n == NR_getsockname || n == NR_getpeername)
        {
            op = n == NR_getsockname ? M12.Abi.SyscallABI.SK_GETSOCKNAME : M12.Abi.SyscallABI.SK_GETPEERNAME;
            ptrs = 2 | 4;
        }
        else if (n == NR_setsockopt || n == NR_getsockopt)
        {
            op = n == NR_setsockopt ? M12.Abi.SyscallABI.SK_SETSOCKOPT : M12.Abi.SyscallABI.SK_GETSOCKOPT;
            args = 5;
            ptrs = n == NR_setsockopt ? 8 : 8 | 16;
        }
        if (((ptrs & 2) != 0 && BadPtr(a2) != 0) || ((ptrs & 4) != 0 && BadPtr(a3) != 0)
            || ((ptrs & 8) != 0 && BadPtr(a4) != 0) || ((ptrs & 16) != 0 && BadPtr(a5) != 0)
            || ((ptrs & 32) != 0 && BadPtr(a6) != 0))
            return Err(Capability.EFAULT);
        // arguments 3..6 reach the VFS server whole in VR_OTHER / VR_X1..X3
        // (8 bytes each since step 4.9) - a pointer as it is, an int argument
        // as its low 32 bits (Linux reads an int that way; the server takes
        // the low half too); argument 2 is SYS_SOCKCALL's arg3, whole for the
        // calls that take a pointer there (Syscall.WideArgs)
        long x3 = (int)a3;
        if ((ptrs & 4) != 0)
            x3 = a3;
        // sendto / recvfrom's length is a size_t
        if (op == M12.Abi.SyscallABI.SK_SENDTO || op == M12.Abi.SyscallABI.SK_RECVFROM)
            x3 = Int(a3);
        if (args < 3)
            x3 = 0;
        fsNextOther = x3;
        fsNextX1 = args >= 4 ? ((ptrs & 8) != 0 ? a4 : (int)a4) : 0;
        fsNextX2 = args >= 5 ? ((ptrs & 16) != 0 ? a5 : (int)a5) : 0;
        fsNextX3 = args >= 6 ? ((ptrs & 32) != 0 ? a6 : (int)a6) : 0;
        return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_SOCKCALL, op, (int)a1, a2);
    }

    // 1 iff a non-NULL pointer argument does not fit the user window
    private static int BadPtr(long p)
    {
        if (p != 0 && Ptr(p) < 0)
            return 1;
        return 0;
    }

    // (Prof: a Linux syscall timed from here until its result is in the
    // process - returned now, or later by a server through LalDone)
    public static long LalHandle(long nr, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        if (nr >= 0 && nr < Bkl.HoldKinds - 300)
            Bkl.HoldFor(300 + (int)nr);
        int me = GetCurrentId();
        Prof.LpBegin(me);
        long r = LalHandleNow(nr, a1, a2, a3, a4, a5, a6);
        Prof.LpEnd(me, (int)nr);
        return r;
    }

    private static long LalHandleNow(long nr, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return Err(Capability.EINVAL);
        LalEnsure();
        int n = Int(nr);
        if (argvWide == pid + 1)
            argvWide = 0;                                // an earlier execve of ours is over
        Table[pid].LalNr = n;
        Table[pid].LalLast = 1;
        long p1 = Ptr(a1), p2 = Ptr(a2), p3 = Ptr(a3);
        // Linux reads an int-typed argument (fd, pid, signal, flags, prot,
        // mode, options, clock id, how, cmd) as the LOW 32 BITS of its
        // register: a C caller passing an int through syscall()'s varargs
        // leaves the upper half undefined. Sizes, offsets and pointers are
        // 64-bit. (Saturating an int argument made pid -1 into INT_MAX:
        // `test cstress`, wait4.)
        int i1 = (int)a1, i2 = (int)a2, i3 = (int)a3, i4 = (int)a4, i5 = (int)a5;

        if (n == NR_read || n == NR_write)
        {
            if (p2 < 0)
                return Err(Capability.EFAULT);
            int native = M12.Abi.SyscallABI.SYS_READ;
            if (n == NR_write)
                native = M12.Abi.SyscallABI.SYS_FWRITE;
            return Native(pid, LP_PLAIN, native, i1, p2, Int(a3));
        }
        if (n == NR_writev)
        {
            // one forwarded write: the first non-empty iovec (a short count,
            // which POSIX allows - callers loop)
            if (i3 < 0 || i3 > 1024)
                return Err(Capability.EINVAL);           // IOV_MAX
            if (i3 > 0 && p2 < 0)
                return Err(Capability.EFAULT);
            int i = 0;
            while (i < i3)
            {
                long iov = p2 + i * 16;
                if (UserCopy.CanRead(iov, 16) == 0)
                    return Err(Capability.EFAULT);
                long b = UserCopy.ReadU64FromUser(iov);
                long len = UserCopy.ReadU64FromUser(iov + 8);
                if (len > 0)
                {
                    if (Ptr(b) < 0)
                        return Err(Capability.EFAULT);
                    return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_FWRITE, i1, Ptr(b), Int(len));
                }
                i = i + 1;
            }
            return 0;
        }
        if (n == NR_open || n == NR_openat)
        {
            long path = a1, flags = i2;
            if (n == NR_openat)
            {
                path = a2;
                flags = i3;
            }
            long pp = Ptr(path);
            if (pp < 0)
                return Err(Capability.EFAULT);
            // Linux's order: the flags, then the path, then the directory fd
            int of = OpenFlags(flags);
            if (of < 0)
                return Err(Capability.EINVAL);
            int c0 = UserCopy.ReadU8FromUser(pp);
            if (c0 < 0)
                return Err(Capability.EFAULT);
            // relative to an open directory: the VFS server joins it with that
            // directory's path (SYS_OPENAT); AT_FDCWD / absolute: SYS_OPEN, the
            // kernel joins a relative path with the working directory
            if ((flags & L_O_NONBLOCK) != 0 && TtyPath(pp) != 0)
                return Err(Capability.EINVAL);
            if (n == NR_openat && i1 != AT_FDCWD && c0 != 47)
                return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_OPENAT, i1, pp, of);
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_OPEN, pp, of, 0);
        }
        if (n == NR_close)
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_CLOSE, i1, 0, 0);
        if (n == NR_lseek)
        {
            // the offset and the position whole (LSEEK_WIDE; with
            // 32 bits each, past 2 GiB EOVERFLOW)
            fsNextOther = a2;
            fsNextX1 = M12.Abi.SyscallABI.LSEEK_WIDE;
            return Native(pid, LP_SEEK64, M12.Abi.SyscallABI.SYS_LSEEK, i1, 0, i3);
        }
        if (n == NR_fstat)
        {
            if (p2 < 0)
                return Err(Capability.EFAULT);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FSTAT_LINUX, i1, p2, 0);
        }
        if (n == NR_stat || n == NR_lstat)
        {
            // no symlinks on M12: lstat is stat
            if (p1 < 0 || p2 < 0)
                return Err(Capability.EFAULT);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_STAT_LINUX, p1, p2, 0);
        }
        if (n == NR_newfstatat)
        {
            if (p2 < 0 || p3 < 0)
                return Err(Capability.EFAULT);
            if ((i4 & ~(AT_EMPTY_PATH | AT_SYMLINK_NOFOLLOW | AT_NO_AUTOMOUNT)) != 0)
                return Err(Capability.EINVAL);
            int s0 = UserCopy.ReadU8FromUser(p2);
            if (s0 < 0)
                return Err(Capability.EFAULT);
            if (s0 == 0)
            {
                if ((i4 & AT_EMPTY_PATH) == 0)
                    return Err(Capability.ENOENT);
                // AT_EMPTY_PATH: dirfd itself - with AT_FDCWD the working
                // directory (the kernel passes it as the path to SYS_FSTATAT)
                if (i1 == AT_FDCWD)
                    return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FSTATAT, i1, p2, p3);
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FSTAT_LINUX, i1, p3, 0);
            }
            if (i1 != AT_FDCWD && s0 != 47)
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FSTATAT, i1, p2, p3);   // relative to a directory fd
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_STAT_LINUX, p2, p3, 0);
        }
        if (n == NR_getdents64)
        {
            if (p2 < 0)
                return Err(Capability.EFAULT);
            // count is `unsigned int` in getdents64 (Linux): its low 32 bits,
            // unsigned (above INT_MAX: clamped - it is only an upper bound;
            // the VFS builds at most 8 KB per call and checks just the bytes
            // it really writes). 0 or less than one record: EINVAL
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_GETDENTS64, i1, p2, Int((long)(uint)i3));
        }
        if (n == NR_fcntl)
        {
            long cmd = i2;
            if (cmd == M12.Abi.SyscallABI.F_DUPFD || cmd == M12.Abi.SyscallABI.F_DUPFD_CLOEXEC
                || cmd == M12.Abi.SyscallABI.F_GETFD)
                return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_FCNTL, i1, (int)cmd, Int(a3));
            if (cmd == M12.Abi.SyscallABI.F_SETFD)
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FCNTL, i1, (int)cmd, i3 & M12.Abi.SyscallABI.FD_CLOEXEC);
            if (cmd == M12.Abi.SyscallABI.F_GETFL)
                return Native(pid, LP_FLAGS, M12.Abi.SyscallABI.SYS_FCNTL, i1, (int)cmd, 0);
            if (cmd == M12.Abi.SyscallABI.F_SETFL)
            {
                // Linux ignores the access mode and creation flags here; of
                // the rest M12 has O_APPEND and O_NONBLOCK (sockets only: the
                // VFS server refuses it for any other fd)
                long ignored = 3 | L_O_CREAT | L_O_EXCL | L_O_NOCTTY | L_O_TRUNC | L_O_LARGEFILE
                    | L_O_DIRECTORY | L_O_NOFOLLOW | L_O_CLOEXEC;
                long rest = (long)(uint)i3 & ~ignored;
                if ((rest & ~(long)(L_O_APPEND | L_O_NONBLOCK)) != 0)
                    return Err(Capability.EINVAL);       // O_ASYNC, O_DIRECT, ...
                int nf = 0;
                if ((rest & L_O_APPEND) != 0)
                    nf = M12.Abi.SyscallABI.O_APPEND;
                if ((rest & L_O_NONBLOCK) != 0)
                    nf = nf | M12.Abi.SyscallABI.O_NONBLOCK;
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FCNTL, i1, (int)cmd, nf);
            }
            // record locks (F_GETLK 5, F_SETLK 6, F_SETLKW 7, the OFD ones 36-38):
            // valid commands M12 has no locks for - ENOLCK, not "bad command"
            if ((cmd >= 5 && cmd <= 7) || (cmd >= 36 && cmd <= 38))
                return Err(Capability.ENOLCK);
            return Err(Capability.EINVAL);               // owners, leases, seals, pipe size, ...
        }
        // the working directory (ProcessCwd.cs); fchdir is not implemented
        if (n == NR_getcwd)
        {
            if (p1 < 0)
                return Err(Capability.EFAULT);
            int gr = GetCwd(pid, p1, a2);
            if (gr < 0)
                return Err(-gr);
            return gr;
        }
        if (n == NR_chdir)
        {
            if (p1 < 0)
                return Err(Capability.EFAULT);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_CHDIR, p1, 0, 0);
        }
        // creat(path, mode) = open(path, O_CREAT | O_WRONLY | O_TRUNC, mode)
        // the real-time timer (ProcessTimer.cs): alarm, ITIMER_REAL; the
        // CPU-time timers (ITIMER_VIRTUAL / ITIMER_PROF) are not there
        if (n == NR_alarm)
        {
            long left = TimerLeft(pid);
            long secs = (long)(uint)i1;
            TimerSet(pid, secs * 1000, 0);
            return (left + 999) / 1000;
        }
        if (n == NR_setitimer || n == NR_getitimer)
            return LalItimer(pid, n, i1, a2, a3);
        if (n == NR_poll)
            return LalPoll(pid, n, a1, a2, i3, 0, 0);
        if (n == NR_ppoll)
        {
            if (a4 != 0 && a5 != 8)
                return Err(Capability.EINVAL);           // sigsetsize
            return LalPoll(pid, n, a1, a2, a3, a4, 1);
        }
        if (n == NR_select)
            return LalSelect(pid, i1, a2, a3, a4, a5, 0, 0);
        if (n == NR_pselect6)
            return LalSelect(pid, i1, a2, a3, a4, a5, a6, 1);
        if (n == NR_creat)
        {
            if (p1 < 0)
                return Err(Capability.EFAULT);
            if (UserCopy.ReadU8FromUser(p1) < 0)
                return Err(Capability.EFAULT);
            int cf = OpenFlags(L_O_CREAT | 1 | L_O_TRUNC);
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_OPEN, p1, cf, 0);
        }
        if ((n >= NR_socket && n <= NR_getsockopt) || n == NR_accept4)
            return LalSock(pid, n, a1, a2, a3, a4, a5, a6);
        // posix_fadvise: advice only - checked fd, nothing to change
        if (n == NR_fadvise64)
        {
            if (i4 < 0 || i4 > 5)
                return Err(Capability.EINVAL);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FCNTL, i1, M12.Abi.SyscallABI.F_GETFL, 0);
        }
        // M12 runs on one CPU: the affinity mask is CPU 0 (8 bytes, the size
        // Linux reports for its smallest cpumask)
        if (n == NR_sched_getaffinity)
        {
            if (a2 < 8)
                return Err(Capability.EINVAL);
            if (p3 < 0 || UserAccess.IsValidUserBufferForWrite(p3, 8) == 0)
                return Err(Capability.EFAULT);
            UserCopy.WriteU32ToUser(p3, 1);
            UserCopy.WriteU32ToUser(p3 + 4, 0);
            return 8;
        }
        if (n == NR_truncate || n == NR_ftruncate)
        {
            // the length whole (it was 32 bits, past 2 GiB EFBIG):
            // past the file system's limit EFBIG (FAT32 4 GiB - 1)
            if (a2 < 0)
                return Err(Capability.EINVAL);
            if (n == NR_ftruncate)
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FDOP, i1, M12.Abi.SyscallABI.FO_TRUNCATE, a2);
            if (p1 < 0)
                return Err(Capability.EFAULT);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_PATHOP, p1, M12.Abi.SyscallABI.FO_TRUNCATE, a2);
        }
        // every FAT write is committed (journal) before it returns: the data
        // is on the disk already - fsync only checks the fd
        if (n == NR_fsync || n == NR_fdatasync || n == NR_syncfs)
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FCNTL, i1, M12.Abi.SyscallABI.F_GETFL, 0);
        if (n == NR_sync)
            return 0;
        if (n == NR_utimensat)
            return LalUtimensat(pid, i1, a2, a3, i4);
        if (n == NR_fchmod)
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FDOP, i1, M12.Abi.SyscallABI.FO_CHMOD, i2 & 0xFFF);
        if (n == NR_statfs || n == NR_fstatfs)
        {
            if (p2 < 0)
                return Err(Capability.EFAULT);
            if (n == NR_fstatfs)
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FDOP, i1, M12.Abi.SyscallABI.FO_STATFS, p2);
            if (p1 < 0)
                return Err(Capability.EFAULT);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_PATHOP, p1, M12.Abi.SyscallABI.FO_STATFS, p2);
        }
        if (n == NR_chown || n == NR_fchown || n == NR_lchown || n == NR_fchownat)
            return LalChown(pid, n, a1, a2, i1, i2, i3, i4);
        // hard links: RamFS has them, FAT has none (EPERM, as vfat)
        if (n == NR_link || n == NR_linkat)
        {
            long op = a1, np = a2;
            if (n == NR_linkat)
            {
                op = a2;
                np = a4;
            }
            long po = Ptr(op), pn = Ptr(np);
            if (po < 0 || pn < 0)
                return Err(Capability.EFAULT);
            if (n == NR_linkat && ((i1 != AT_FDCWD && UserCopy.ReadU8FromUser(po) != 47)
                || (i3 != AT_FDCWD && UserCopy.ReadU8FromUser(pn) != 47)))
                return Err(Capability.ENOSYS);           // relative to a directory fd: not yet
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_LINK, po, pn, 0);
        }
        // symbolic links: no file system of M12 has them (FAT cannot store
        // one) - EPERM, what Linux answers on vfat
        if (n == NR_symlink || n == NR_symlinkat)
        {
            long tp = a1, lp = a2;
            if (n == NR_symlinkat)
                lp = a3;
            if (Ptr(tp) < 0 || Ptr(lp) < 0 || UserCopy.ReadU8FromUser(Ptr(tp)) < 0 || UserCopy.ReadU8FromUser(Ptr(lp)) < 0)
                return Err(Capability.EFAULT);
            return Err(Capability.EPERM);
        }
        if (n == NR_fchdir)
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_FCHDIR, i1, 0, 0);
        if (n == NR_dup)
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_FCNTL, i1, M12.Abi.SyscallABI.F_DUPFD, 0);
        if (n == NR_ioctl)
            return LalIoctl(pid, i1, i2, p3);
        if (n == NR_readlink || n == NR_readlinkat)
        {
            // M12 has no symbolic links: an existing path is "not a link"
            // (EINVAL), a missing one ENOENT - what realpath() relies on
            long path = a1;
            long size = a3;
            if (n == NR_readlinkat)
            {
                path = a2;
                size = a4;
            }
            long rp = Ptr(path);
            if (rp < 0)
                return Err(Capability.EFAULT);
            if (size <= 0)
                return Err(Capability.EINVAL);
            int r0 = UserCopy.ReadU8FromUser(rp);
            if (r0 < 0)
                return Err(Capability.EFAULT);
            if (n == NR_readlinkat && i1 != AT_FDCWD && r0 != 47)
                return Err(Capability.ENOSYS);           // relative to a directory fd: not yet
            return Native(pid, LP_NOLINK, M12.Abi.SyscallABI.SYS_STAT, rp, 0, 0);
        }
        // process groups and sessions (ProcessGroup.cs, process-level for threads)
        if (n == NR_setpgid)
            return Direct(pid, ProcGrp(M12.Abi.SyscallABI.PG_SETPGID, i1, i2));
        if (n == NR_getpgid)
            return Direct(pid, ProcGrp(M12.Abi.SyscallABI.PG_GETPGID, i1, 0));
        if (n == NR_getpgrp)
            return Direct(pid, ProcGrp(M12.Abi.SyscallABI.PG_GETPGID, 0, 0));
        if (n == NR_setsid)
            return Direct(pid, ProcGrp(M12.Abi.SyscallABI.PG_SETSID, 0, 0));
        if (n == NR_getsid)
            return Direct(pid, ProcGrp(M12.Abi.SyscallABI.PG_GETSID, i1, 0));
        if (n == NR_mkdir)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_MKDIR, AT_FDCWD, a1, AT_FDCWD, 0, 0);
        if (n == NR_mkdirat)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_MKDIR, i1, a2, AT_FDCWD, 0, 0);
        if (n == NR_rmdir)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_RMDIR, AT_FDCWD, a1, AT_FDCWD, 0, 0);
        if (n == NR_unlink)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_UNLINK, AT_FDCWD, a1, AT_FDCWD, 0, 0);
        if (n == NR_unlinkat)
        {
            if ((i3 & ~L_AT_REMOVEDIR) != 0)
                return Err(Capability.EINVAL);
            if ((i3 & L_AT_REMOVEDIR) != 0)
                return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_RMDIR, i1, a2, AT_FDCWD, 0, 0);
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_UNLINK, i1, a2, AT_FDCWD, 0, 0);
        }
        if (n == NR_rename)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_RENAME, AT_FDCWD, a1, AT_FDCWD, a2, 0);
        if (n == NR_renameat)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_RENAME, i1, a2, i3, a4, 0);
        if (n == NR_renameat2)
        {
            // RENAME_NOREPLACE is real; RENAME_EXCHANGE / RENAME_WHITEOUT not
            if ((i5 & ~L_RENAME_NOREPLACE) != 0)
                return Err(Capability.EINVAL);
            int rf = 0;
            if ((i5 & L_RENAME_NOREPLACE) != 0)
                rf = M12.Abi.SyscallABI.PATHAT_NOREPLACE;
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_RENAME, i1, a2, i3, a4, rf);
        }
        if (n == NR_chmod)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_CHMOD, AT_FDCWD, a1, AT_FDCWD, 0, i2 & 4095);
        if (n == NR_fchmodat)
            return LpPathAt(pid, M12.Abi.SyscallABI.PATHAT_CHMOD, i1, a2, AT_FDCWD, 0, i3 & 4095);
        // M12 keeps no per-process creation mask (the VFS applies none):
        // umask reports the usual 022 and changes nothing
        if (n == NR_umask)
            return 18;
        if (n == NR_faccessat || n == NR_faccessat2)
        {
            if (p2 < 0)
                return Err(Capability.EFAULT);
            if ((i3 & ~7) != 0)
                return Err(Capability.EINVAL);
            int f0 = UserCopy.ReadU8FromUser(p2);
            if (f0 < 0)
                return Err(Capability.EFAULT);
            if (i1 != AT_FDCWD && f0 != 47)
                return Err(Capability.ENOSYS);           // relative to a directory fd: not yet
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_STAT, p2, 0, 0);
        }
        if (n == NR_access)
        {
            if (p1 < 0)
                return Err(Capability.EFAULT);
            if ((i2 & ~7) != 0)
                return Err(Capability.EINVAL);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_STAT, p1, 0, 0);
        }
        if (n == NR_pipe || n == NR_pipe2)
        {
            // pipe2 flags: O_CLOEXEC is real (both ends, SYS_PIPE2); O_NONBLOCK
            // and O_DIRECT are not on M12 (pipes block): EINVAL, never ignored
            int pf = 0;
            if (n == NR_pipe2)
                pf = i2;
            if ((pf & ~L_O_CLOEXEC) != 0)
                return Err(Capability.EINVAL);
            if (p1 < 0)
                return Err(Capability.EFAULT);
            if (pf != 0)
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_PIPE2, p1, M12.Abi.SyscallABI.O_CLOEXEC, 0);
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_PIPE, p1, 0, 0);
        }
        if (n == NR_dup3)
        {
            // dup2 that may set FD_CLOEXEC on newfd, in one step (the VFS server)
            if (i1 == i2 || (i3 & ~L_O_CLOEXEC) != 0)
                return Err(Capability.EINVAL);
            if (i2 < 0 || i2 > 0xFFFF)
                return Err(Capability.EBADF);
            int d3 = i2;
            if (i3 != 0)
                d3 = d3 | 0x10000;
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_FCNTL, i1, M12.Abi.SyscallABI.F_M12_DUP3, d3);
        }
        if (n == NR_dup2)
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_DUP2, i1, i2, 0);

        // ---- memory ----
        if (n == NR_brk)
        {
            int mm = MemOf(pid);                         // the group's break (threads; a vfork child: its owner's)
            long cur = Table[mm].HeapEnd;
            if (a1 == 0 || a1 < Table[mm].HeapStart || p1 < 0)
                return cur;
            long grow = p1 - cur;                        // whole: the heap is in the high window
            if (Sbrk(grow) < 0)
                return Table[mm].HeapEnd;                // Linux: the unchanged break
            return Table[mm].HeapEnd;
        }
        if (n == NR_mmap)
        {
            // Private mappings: anonymous (malloc, stacks, guard pages) and of
            // a file (ld.so mapping libc.so.6 - read into fresh pages through
            // the VFS server, SYS_PREAD, then given their protection). Every
            // flag accepted here has a decided meaning on M12:
            //   MAP_NORESERVE 0x4000 - holds already: M12 never reserves memory
            //     for a mapping (frames come at the first write, no commit
            //     accounting / swap to reserve) - no-op is exact.
            //   MAP_POPULATE 0x8000 - real: every page is faulted in now.
            //   MAP_STACK 0x20000 - a hint (Linux: "no huge pages"); M12 has no
            //     huge user pages, so no-op is exact.
            //   MAP_DENYWRITE 0x800, MAP_EXECUTABLE 0x1000 - ignored by Linux
            //     itself for years: no-op.
            //   MAP_FIXED 0x10 - real: exactly addr, replacing what was there;
            //     MAP_FIXED_NOREPLACE 0x100000 - real: EEXIST if anything is.
            //     Both only inside the mmap window (else ENOMEM); without them
            //     addr is a hint and is not used.
            //   MAP_SHARED, MAP_SHARED_VALIDATE (3) - real: anonymous
            //     shared memory (VMA shared rows), files through the page cache
            //     (PageCache.cs - one frame per file page for every mapper,
            //     write-back on msync / munmap / exit). `test cmap`.
            // Anything else (MAP_GROWSDOWN, MAP_HUGETLB, MAP_LOCKED, MAP_SYNC,
            // MAP_UNINITIALIZED ...): EINVAL. `test helloc` group 31.
            long prot = i3, flags = (long)(uint)i4;
            if (a2 <= 0 || (prot & ~7L) != 0 || (a6 & 4095) != 0 || a6 < 0)
                return Err(Capability.EINVAL);
            // the length whole (it was at most 0x7FFFF000): an
            // anonymous mapping up to the high window's size, a file mapping
            // within the first 2 GiB of the file (the page cache's), below
            if (a2 > AddressSpace.HighEnd - AddressSpace.HighBase)
                return Err(Capability.ENOMEM);
            // 0x40 MAP_32BIT: the low window (below 1 GB here - Linux's first
            // 2 GB); without it the high window (step 4.10)
            long known = 0x03 | 0x10 | 0x20 | 0x40 | 0x800 | 0x1000 | 0x4000 | 0x8000 | 0x20000 | 0x100000;
            if ((flags & ~known) != 0)
                return Err(Capability.EINVAL);
            long type = flags & 3;
            if (type == 0)
                return Err(Capability.EINVAL);           // neither MAP_PRIVATE nor MAP_SHARED
            int sharedMap = 0;
            // MAP_SHARED, or MAP_SHARED_VALIDATE (3: shared, unknown flags
            // refused - which the check above already does for every type)
            if (type == 1 || type == 3)
                sharedMap = 1;                           // PageCache.cs / VMA shared rows
            int anon = 0;
            if ((flags & 0x20) != 0)
                anon = 1;
            if (anon == 0 && (a6 > 0x7FFFF000L || a2 > 0x7FFFF000L || a6 + a2 > 0x80000000L))
                return Err(Capability.EOVERFLOW);
            int fixedMap = 0;
            if ((flags & 0x100010) != 0)
            {
                fixedMap = 1;
                if (p1 < 0 || (p1 & 4095) != 0)
                    return Err(Capability.EINVAL);
            }
            int vprot = (int)prot;
            if (prot == 0)
                vprot = VMA.PROT_NONE_K;                 // Linux PROT_NONE: no access at all
            int mapProt = vprot;
            if (anon == 0)
                mapProt = PROT_READ | PROT_WRITE;        // filled first, protected after (LP_MMAP)
            // 0 private; 1 anonymous shared (real frames, shared with fork
            // children); 2 a shared file row (filled, then adopted by the page cache)
            int rowKind = 0;
            if (sharedMap != 0 && anon != 0)
                rowKind = 1;
            if (sharedMap != 0 && anon == 0)
                rowKind = 2;
            long at;
            if (fixedMap != 0)
            {
                int noReplace = 0;
                if ((flags & 0x100000) != 0 && (flags & 0x10) == 0)
                    noReplace = 1;
                at = VMA.MmapFixedEx(p1, a2, mapProt, noReplace, rowKind);
            }
            else
                at = VMA.MmapEx(a2, mapProt, rowKind, (flags & 0x40) != 0 ? 1 : 0);
            if (at == -1)
                return Direct(pid, at);
            if (anon == 0)
            {
                // the file's bytes into the new pages: the VFS server reads
                // at the offset (the fd's own offset does not move)
                Table[pid].LalMapAt = at;
                Table[pid].LalMapLen = (int)a2;
                Table[pid].LalMapProt = vprot;
                Table[pid].LalMapOff = a6;
                fsNextOther = (int)a6;
                // whole pages: the rest of the last page holds the file's bytes
                // up to its end (zeros after), whatever len asked for - a
                // 1-byte mapping still sees the page; the page cache never
                // gets a page filled only partly (a2 <= 0x7FFFF000: no overflow)
                int fill = (int)((a2 + 4095) & ~4095L);
                if (rowKind == 2)
                    return Native(pid, LP_MMAPSH, M12.Abi.SyscallABI.SYS_PREAD, i5, at, fill);   // the buffer whole (SYS_PREAD: FileBufferArgs)
                // private: the server may map the cached pages instead of
                // reading (VOP_PCMAP - it knows the file, the kernel does not)
                fsNextX1 = M12.Abi.SyscallABI.PREAD_MAPFILL;
                return Native(pid, LP_MMAP, M12.Abi.SyscallABI.SYS_PREAD, i5, at, fill);
            }
            if ((flags & 0x8000) != 0)
                VMA.Populate(MemOf(pid), at, a2);         // best effort, as on Linux
            return at;
        }
        if (n == NR_pread64)
        {
            if (p2 < 0)
                return Err(Capability.EFAULT);
            if (a4 < 0)
                return Err(Capability.EINVAL);
            fsNextOther = a4;                    // whole (past 2 GiB was EOVERFLOW)
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_PREAD, i1, p2, Int(a3));
        }
        if (n == NR_pwrite64)
        {
            if (p2 < 0)
                return Err(Capability.EFAULT);
            if (a4 < 0)
                return Err(Capability.EINVAL);
            fsNextOther = a4;                    // whole: past the file system's limit EFBIG (FAT32 4 GiB - 1)
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_PWRITE, i1, p2, Int(a3));
        }
        if (n == NR_madvise)
        {
            // hints (NORMAL 0, RANDOM 1, SEQUENTIAL 2, WILLNEED 3, HUGEPAGE 14,
            // NOHUGEPAGE 15, ...) change nothing on M12: 0. DONTNEED 4 and FREE 8
            // are real: private pages read as zeros after (VMA.MadviseDontNeed).
            // Unaligned EINVAL, unmapped ENOMEM, an unknown advice EINVAL (Linux).
            if ((a1 & 4095) != 0 || a1 < 0 || a2 < 0)
                return Err(Capability.EINVAL);
            int adv = i3;
            if (adv != 0 && adv != 1 && adv != 2 && adv != 3 && adv != 4 && adv != 8 && adv != 14 && adv != 15 && adv != 16 && adv != 17)
                return Err(Capability.EINVAL);
            // rounding up to whole pages must not wrap: a length that near
            // long.MaxValue made a2 + 4095 negative and every check below
            // pass. Linux refuses such a range as invalid: EINVAL (checked
            // against Linux by `test cmap`'s oracle run)
            if (a2 > long.MaxValue - 4095)
                return Err(Capability.EINVAL);
            long advLen = (a2 + 4095) & ~4095L;
            if (advLen == 0)
                return 0;
            // inside the user's address space (the high window's end its top,
            // step 4.8 - it was 1 GB), every page mapped
            if (a1 >= AddressSpace.HighEnd || advLen > AddressSpace.HighEnd - a1
                || VMA.RangeMapped(a1, a1 + advLen) == 0)
                return Err(Capability.ENOMEM);
            if (adv == 4 || adv == 8)
                return Direct(pid, VMA.MadviseDontNeed(a1, a1 + advLen));
            return 0;
        }
        if (n == NR_msync)
        {
            // MS_ASYNC 1, MS_INVALIDATE 2, MS_SYNC 4. The mappings are coherent
            // (one frame per file page), so MS_INVALIDATE has nothing to do;
            // dirty file pages of the range go to the page cache's write-back -
            // MS_SYNC waits until the VFS server has written them (SYS_MSYNC).
            if ((a1 & 4095) != 0 || (i3 & ~7) != 0 || (i3 & 5) == 5)
                return Err(Capability.EINVAL);
            // the range: whole pages, no wrap, inside M12's user addresses
            // (below the high window's end, step 4.8 - it was 1 GB), every
            // byte mapped - else ENOMEM (Linux). Checked in 64 bits, before
            // anything is collected.
            if (a2 < 0 || a1 < 0 || a1 >= AddressSpace.HighEnd)
                return Err(Capability.ENOMEM);
            // a length that near long.MaxValue would wrap the rounding below
            // (negative, past every check, "synced" nothing): ENOMEM, as Linux
            if (a2 > long.MaxValue - 4095)
                return Err(Capability.ENOMEM);
            long syncLen = (a2 + 4095) & ~4095L;
            if (syncLen > AddressSpace.HighEnd - a1)
                return Err(Capability.ENOMEM);
            if (syncLen == 0)
                return 0;
            if (VMA.RangeMapped(a1, a1 + syncLen) == 0)
                return Err(Capability.ENOMEM);
            int dirtyNow = PageCache.CollectDirty(Table[MemOf(pid)].Cr3, a1, a1 + syncLen);
            if (dirtyNow == 0)
                return 0;
            if ((i3 & 4) != 0)
                return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_MSYNC, 0, 0, 0);
            FsKickWriteback();
            return 0;
        }
        if (n == NR_munmap)
        {
            // the length whole (past 2 GiB was EINVAL)
            if ((a1 & 4095) != 0 || a2 <= 0 || p1 < 0 || a2 > AddressSpace.HighEnd)
                return Err(Capability.EINVAL);
            return Direct(pid, VMA.Munmap(p1, a2));
        }
        if (n == NR_mprotect)
        {
            if ((a1 & 4095) != 0 || p1 < 0)
                return Err(Capability.EINVAL);
            if ((i3 & ~7) != 0)
                return Err(Capability.EINVAL);           // PROT_GROWSDOWN/UP, PROT_SEM, ...
            if (a2 < 0)
                return Err(Capability.EINVAL);
            if (a2 == 0)
                return 0;                                // Linux: an empty range is a no-op
            if (a2 > AddressSpace.HighEnd - a1)
                return Err(Capability.ENOMEM);           // past the user address space (the high window's end)
            int noAccess = 0;
            if (i3 == 0)
                noAccess = 1;
            return Direct(pid, ProtectRange(p1, a2, i3, noAccess));   // the length whole
        }

        // ---- process ----
        if (n == NR_getpid)
            return PidOfSlot(MmOf(pid));                 // the thread group (Thread.cs) - its Pid
        if (n == NR_gettid)
            return PidOfSlot(pid);
        if (n == NR_futex)
            return Futex(pid, a1, i2, i3, a4, a5, (int)a6);
        if (n == NR_set_robust_list)
        {
            if (a2 != 24)
                return Err(Capability.EINVAL);           // sizeof(struct robust_list_head)
            ThreadEnsure();
            Table[pid].RobustHead = 0;
            if (a1 != 0)
            {
                if (p1 < 0)
                    return Err(Capability.EFAULT);
                Table[pid].RobustHead = p1;
            }
            return 0;
        }
        if (n == NR_get_robust_list)
        {
            ThreadEnsure();
            int who = pid;
            if (i1 != 0)
                who = FindByPid(i1);
            if (who <= 0 || who >= SlotCap || Table[who].State == STATE_EMPTY || MmOf(who) != MmOf(pid))
                return Err(Capability.ESRCH);
            if (p2 < 0 || p3 < 0 || UserCopy.WriteU64ToUser(p2, Table[who].RobustHead) != UserCopy.OK
                || UserCopy.WriteU64ToUser(p3, 24) != UserCopy.OK)
                return Err(Capability.EFAULT);
            return 0;
        }
        if (n == NR_set_tid_address)
        {
            // clear_child_tid: zeroed when the process exits (the futex wake
            // that goes with it comes with threads - one thread per process now)
            if (a1 != 0 && p1 < 0)
                return Err(Capability.EFAULT);
            Table[pid].LalClearTid = p1;
            if (a1 == 0)
                Table[pid].LalClearTid = 0;
            return PidOfSlot(pid);
        }
        if (n == NR_getppid && IsThread(pid) != 0)
            return UserPidOfSlot(Table[MmOf(pid)].Parent);   // the process's parent
        if (n == NR_getppid)
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_GETPPID, 0, 0, 0);
        // no supplementary groups on M12: an empty list (size 0 only asks
        // for the count)
        if (n == NR_getgroups)
        {
            if (i1 < 0)
                return Err(Capability.EINVAL);
            return 0;
        }
        if (n == NR_getuid || n == NR_getgid)
            return Capability.GetUid(pid);
        if (n == NR_geteuid || n == NR_getegid)
            return Capability.GetEuid(pid);
        if (n == NR_exit)
        {
            // one thread of several: only it ends (Thread.cs); a lone one is the process
            ThreadEnsure();
            if (GroupSizeOf(MmOf(pid)) > 1)
            {
                ExitThread((int)(a1 & 255));
                return 0;                                // not reached
            }
        }
        if (n == NR_exit || n == NR_exit_group)
        {
            if (Table[pid].LalClearTid != 0)
                UserCopy.WriteU32ToUser(Table[pid].LalClearTid, 0);
            Syscall.Handle(M12.Abi.SyscallABI.SYS_EXIT_STATUS, (int)(a1 & 255), 0, 0);
            return 0;                                    // not reached
        }
        if (n == NR_fork)
            return Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_FORK, 0, 0, 0);
        // a real vfork: the child runs in this address space, on this stack,
        // until it execs or exits; the caller waits (ProcessVfork.cs)
        if (n == NR_vfork)
            return Direct(pid, VforkShared(0));
        if (n == NR_clone && (a1 & CLONE_THREAD) != 0)
            return CloneThread(pid, a1, a2, a3, a4, a5, 0);
        if (n == NR_clone && (a1 & L_CLONE_VM) != 0 && (a1 & L_CLONE_VFORK) != 0)
            return CloneVfork(pid, a1, a2);
        if (n == NR_clone)
            return CloneFork(pid, a1, a2, a3, a4, a5);
        if (n == NR_execve)
        {
            if (p1 < 0 || p2 < 0 || (a3 != 0 && p3 < 0))
                return Err(Capability.EFAULT);
            argvWide = pid + 1;
            argvEnvp = p3;
            if (a3 == 0)
                argvEnvp = 0;
            long r = Native(pid, LP_PLAIN, M12.Abi.SyscallABI.SYS_EXECVE, p1, p2, 0);
            argvWide = 0;
            return r;                                    // only on failure
        }
        if (n == NR_wait4)
        {
            if (a2 != 0 && p2 < 0)
                return Err(Capability.EFAULT);
            if ((i3 & ~3) != 0)
                return Err(Capability.EINVAL);           // WNOHANG | WUNTRACED only
            if (a4 != 0 && (Ptr(a4) < 0 || UserAccess.IsValidUserBufferForWrite(Ptr(a4), 144) == 0))
                return Err(Capability.EFAULT);
            Table[pid].LalStatusPtr = p2;
            if (p2 < 0)
                Table[pid].LalStatusPtr = 0;
            Table[pid].LalRusagePtr = 0;
            if (a4 != 0)
                Table[pid].LalRusagePtr = Ptr(a4);                // the reaped child's CPU time (ProcessAccounting.cs)
            return Native(pid, LP_WAIT4, M12.Abi.SyscallABI.SYS_WAIT_EX, i1, i3 & 3, 0);
        }
        if (n == NR_kill)
            return LinuxKill(pid, i1, i2, LP_PLAIN);
        if (n == NR_tkill || n == NR_tgkill)
        {
            // a thread of this process (raise, pthread_kill) or any target tid
            long tid = i1, sg = i2;
            if (n == NR_tgkill)
            {
                if (i1 > 0 && (i2 <= 0 || FindByPid(i2) <= 0 || PidOfSlot(MmOf(FindByPid(i2))) != i1))
                    return Err(Capability.ESRCH);        // tid not in thread group tgid
                tid = i2;
                sg = i3;
            }
            if (tid <= 0)
                return Err(Capability.EINVAL);
            return LinuxKill(pid, (int)tid, (int)sg, LP_ZERO);
        }
        if (n == NR_getrusage)
            return GetRusage(pid, i1, p2);
        if (n == NR_waitid)
        {
            // waitid(idtype, id, infop, options, rusage): P_ALL / P_PID /
            // P_PGID; WEXITED (required: M12 reports no continued children),
            // WSTOPPED, WNOHANG. WNOWAIT (peek without reaping) and P_PIDFD
            // are not available: EINVAL.
            int opt = (int)a4;
            if ((opt & ~(1 | 2 | 4)) != 0 || (opt & 4) == 0 || i1 < 0 || i1 > 2 || (i1 == 1 && i2 <= 0))
                return Err(Capability.EINVAL);
            if ((a3 != 0 && (p3 < 0 || UserAccess.IsValidUserBufferForWrite(p3, 128) == 0))
                || (a5 != 0 && (Ptr(a5) < 0 || UserAccess.IsValidUserBufferForWrite(Ptr(a5), 144) == 0)))
                return Err(Capability.EFAULT);
            int target = -1;                             // P_ALL
            if (i1 == 1)
                target = i2;                             // P_PID
            if (i1 == 2)
                target = -i2;                            // P_PGID (0: the caller's group)
            Table[pid].LalStatusPtr = 0;
            if (a3 != 0)
                Table[pid].LalStatusPtr = p3;                 // the siginfo (WaitidDone)
            Table[pid].LalRusagePtr = 0;
            if (a5 != 0)
                Table[pid].LalRusagePtr = Ptr(a5);
            return Native(pid, LP_WAITID, M12.Abi.SyscallABI.SYS_WAIT_EX, target, opt & 3, 0);
        }
        if (n == NR_sched_yield)
            return Native(pid, LP_ZERO, M12.Abi.SyscallABI.SYS_YIELD, 0, 0, 0);

        // ---- TLS ----
        if (n == NR_arch_prctl)
        {
            if (i1 == 0x1002)                            // ARCH_SET_FS
            {
                if (a2 < 0 || a2 > 0x00007FFFFFFFFFFFL)
                    return Err(Capability.EPERM);
                SetFsBase(pid, a2);
                LoadFsBase(pid);                         // this return is an iretq, not ProcessIretq
                return 0;
            }
            if (i1 == 0x1003)                            // ARCH_GET_FS
            {
                if (p2 < 0 || UserCopy.WriteU64ToUser(p2, GetFsBase(pid)) != UserCopy.OK)
                    return Err(Capability.EFAULT);
                return 0;
            }
            return Err(Capability.EINVAL);
        }

        // ---- signals ----
        if (n == NR_rt_sigaction)
            return SigAction(pid, i1, a2, a3, a4);
        if (n == NR_rt_sigprocmask)
            return SigProcMask(pid, i1, a2, a3, a4);
        if (n == NR_rt_sigpending)
        {
            // the pending signals that are blocked (POSIX sigpending)
            if (a2 != 8)
                return Err(Capability.EINVAL);
            if (p1 < 0 || UserCopy.WriteU64ToUser(p1, MaskToLinux(Signal.GetPendingMask(pid) & Signal.GetBlocked(pid))) != UserCopy.OK)
                return Err(Capability.EFAULT);
            return 0;
        }
        if (n == NR_rt_sigreturn)
            return LalSigReturn(pid);                   // the ucontext at rsp (LalSignal.cs)
        if (n == NR_rt_sigsuspend)
        {
            if (a2 != 8)
                return Err(Capability.EINVAL);
            if (p1 < 0 || UserCopy.CanRead(p1, 8) == 0)
                return Err(Capability.EFAULT);
            return LalSuspend(pid, MaskFromLinux(UserCopy.ReadU64FromUser(p1)));
        }
        if (n == NR_pause)
            return LalSuspend(pid, Signal.GetBlocked(pid));
        if (n == NR_sigaltstack)
            return SigAltStack(pid, a1, a2);
        if (n == NR_sysinfo)
            return SysInfo(p1);

        // ---- time (CLOCK_REALTIME from the RTC read at boot) ----
        if (n == NR_clock_gettime)
        {
            long ms = ClockMs(i1);
            if (ms < 0)
                return Err(Capability.EINVAL);
            if (p2 < 0)
                return Err(Capability.EFAULT);
            return Timespec(p2, ms);
        }
        if (n == NR_clock_getres)
        {
            if (ClockMs(i1) < 0)
                return Err(Capability.EINVAL);
            if (a2 == 0)
                return 0;
            if (p2 < 0)
                return Err(Capability.EFAULT);
            return Timespec(p2, 1);                      // Clock.NowMs: 1 ms
        }
        if (n == NR_gettimeofday)
        {
            if (a1 != 0)
            {
                if (p1 < 0)
                    return Err(Capability.EFAULT);
                long ms = RTC.NowMs();
                if (UserCopy.WriteU64ToUser(p1, ms / 1000) != UserCopy.OK || UserCopy.WriteU64ToUser(p1 + 8, (ms % 1000) * 1000) != UserCopy.OK)
                    return Err(Capability.EFAULT);
            }
            if (a2 != 0)
            {
                // struct timezone: UTC, no DST
                if (p2 < 0 || UserCopy.WriteU64ToUser(p2, 0) != UserCopy.OK)
                    return Err(Capability.EFAULT);
            }
            return 0;
        }
        if (n == NR_time)
        {
            long s = RTC.NowMs() / 1000;
            if (a1 != 0 && (p1 < 0 || UserCopy.WriteU64ToUser(p1, s) != UserCopy.OK))
                return Err(Capability.EFAULT);
            return s;
        }
        if (n == NR_nanosleep)
        {
            long ms = TimespecMs(p1);
            if (ms == -2)
                return Err(Capability.EFAULT);
            if (ms < 0)
                return Err(Capability.EINVAL);
            if (a2 != 0 && p2 < 0)
                return Err(Capability.EFAULT);
            return SleepMs(pid, ms, p2);
        }
        if (n == NR_clock_nanosleep)
        {
            long now = ClockMs(i1);
            if (now < 0)
                return Err(Capability.EINVAL);
            if ((i2 & ~1) != 0)
                return Err(Capability.EINVAL);
            long ms = TimespecMs(p3);
            if (ms == -2)
                return Err(Capability.EFAULT);
            if (ms < 0)
                return Err(Capability.EINVAL);
            if ((i2 & 1) != 0)                           // TIMER_ABSTIME: until that time
                return SleepMs(pid, ms - now, 0);        // (no rem for an absolute sleep)
            if (a4 != 0 && Ptr(a4) < 0)
                return Err(Capability.EFAULT);
            return SleepMs(pid, ms, Ptr(a4));
        }

        // ---- system information ----
        if (n == NR_uname)
        {
            // struct utsname: 6 fields of 65 bytes. The release states the
            // Linux syscall ABI level this personality follows (glibc's
            // minimum, 3.2) and then M12's own version.
            if (p1 < 0 || PutBytes(p1, "M12", 65) != 0 || PutBytes(p1 + 65, "m12", 65) != 0
                || PutBytes(p1 + 130, "3.2.0-m12-0.92", 65) != 0 || PutBytes(p1 + 195, "M12 microkernel", 65) != 0
                || PutBytes(p1 + 260, "x86_64", 65) != 0 || PutBytes(p1 + 325, "", 65) != 0)
                return Err(Capability.EFAULT);
            return 0;
        }
        if (n == NR_prlimit64)
        {
            // only reads: the stack is UserStackSize, everything else unlimited
            if (i1 != 0 && i1 != PidOfSlot(pid) && i1 != PidOfSlot(MmOf(pid)))
                return Err(Capability.ESRCH);
            if (a3 != 0)
                return Err(Capability.EPERM);
            if (i2 < 0 || i2 > 15)
                return Err(Capability.EINVAL);
            if (a4 != 0)
            {
                long o = Ptr(a4);
                long lim = -1;                           // RLIM_INFINITY: no limit M12 enforces
                if (i2 == 3)                             // RLIMIT_STACK
                    lim = AddressSpace.UserStackSize;
                if (i2 == 7)                             // RLIMIT_NOFILE: the VFS fd table
                    lim = M12.Abi.KernelConstants.FD_LIMIT;
                if (i2 == 6)                             // RLIMIT_NPROC: the process table
                    lim = SLOT_LIMIT;
                if (o < 0 || UserCopy.WriteU64ToUser(o, lim) != UserCopy.OK || UserCopy.WriteU64ToUser(o + 8, lim) != UserCopy.OK)
                    return Err(Capability.EFAULT);
            }
            return 0;
        }
        if (n == NR_getrandom)
        {
            // GRND_NONBLOCK 1, GRND_RANDOM 2, GRND_INSECURE 4 (not with RANDOM)
            if ((i3 & ~7) != 0 || (i3 & 6) == 6)
                return Err(Capability.EINVAL);
            if (a2 < 0)
                return Err(Capability.EINVAL);
            if (a2 == 0)
                return 0;
            if (p1 < 0)
                return Err(Capability.EFAULT);
            if (Entropy.Ready() == 0 && (i3 & 4) == 0)
            {
                // not seeded yet (the boot collection normally prevents it):
                // GRND_NONBLOCK says EAGAIN; otherwise sleep 10 ms and re-issue
                // (a caught signal ends the wait with EINTR)
                if ((i3 & 1) != 0)
                    return Err(Capability.EAGAIN);
                return Native(pid, LP_RESTART, M12.Abi.SyscallABI.SYS_SLEEP, 10, 0, 0);
            }
            int len = Entropy.MAX_PER_CALL;              // a short count above it (Linux allows; <= 256 is always whole)
            if (a2 < len)
                len = (int)a2;
            int got = Entropy.FillUser(p1, len);
            if (got < 0)
                return Err(Capability.EFAULT);        // not one byte writable
            return got;                                  // short on a fault part way (Linux)
        }
        NoteMissing((int)n);
        return Err(Capability.ENOSYS);
    }

    // ---- which LAL calls programs still miss (PI_LAL_ENOSYS) ----
    private static int[] lalMissing;
    private static int lalMissingCount;

    /// <summary>A call answered ENOSYS: remembered once (64 distinct).</summary>
    public static void NoteMissing(int what)
    {
        if (lalMissing == null)
            lalMissing = new int[64];
        int i = 0;
        while (i < lalMissingCount)
        {
            if (lalMissing[i] == what)
                return;
            i = i + 1;
        }
        if (lalMissingCount < 64)
        {
            lalMissing[lalMissingCount] = what;
            lalMissingCount = lalMissingCount + 1;
        }
    }

    public static int LalMissing(int i)
    {
        if (lalMissing == null || i < 0 || i >= lalMissingCount)
            return -1;
        return lalMissing[i];
    }

    // FS base: [Native] methods bound to
    // process.asm m12_Process_SetFsBase / GetFsBase / LoadFsBase (proc_fsbase,
    // the MSR 0xC0000100) - these C# bodies are never compiled. If they ever
    // were (a lost intrinsic entry), they must not quietly return 0: they
    // throw (a kernel panic), and build.sh refuses a kernel whose symbols do
    // not come from process.o. At run time: `test helloc` group 33.
    [Native(TargetArchitecture.X64, "m12_Process_SetFsBase")]
    private static extern void SetFsBase(int pid, long fsBase);
    [Native(TargetArchitecture.X64, "m12_Process_GetFsBase")]
    private static extern long GetFsBase(int pid);
    [Native(TargetArchitecture.X64, "m12_Process_LoadFsBase")]
    private static extern void LoadFsBase(int pid);
}
