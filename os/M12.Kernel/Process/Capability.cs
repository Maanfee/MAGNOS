namespace M12.Kernel;

/// <summary>
/// Per-process privilege bits + last errno (POSIX-oriented).
/// Failed privileged ops: return -1 and set errno (e.g. EPERM=1).
/// </summary>
public static class Capability
{
    public const int CAP_KILL = M12.Abi.SyscallABI.CAP_KILL;
    public const int CAP_SYS_RAWIO = M12.Abi.SyscallABI.CAP_SYS_RAWIO;
    public const int CAP_SYS_ADMIN = M12.Abi.SyscallABI.CAP_SYS_ADMIN;
    public const int CAP_DAC_OVERRIDE = M12.Abi.SyscallABI.CAP_DAC_OVERRIDE;
    public const int CAP_IPC_OWNER = M12.Abi.SyscallABI.CAP_IPC_OWNER;
    public const int CAP_SETUID = M12.Abi.SyscallABI.CAP_SETUID;
    public const int CAP_ALL = M12.Abi.SyscallABI.CAP_ALL;
    // Ordinary users get NO elevated capabilities. In particular this must
    // NOT include CAP_KILL: Process.Kill()'s only remaining gate for a
    // specific (non-child) pid is "Parent[pid]==self OR Has(self,CAP_KILL)"
    // - granting CAP_KILL here would let any regular process kill any
    // other process on the system, not just its own children.
    public const int CAP_USER = 0;
    public const int CAP_ROOT = CAP_ALL;

    // POSIX errno values (Linux ABI subset)
    public const int EPERM = M12.Abi.SyscallABI.EPERM;
    public const int ENOENT = M12.Abi.SyscallABI.ENOENT;
    public const int ESRCH = M12.Abi.SyscallABI.ESRCH;
    public const int EINTR = M12.Abi.SyscallABI.EINTR;   // blocking syscall interrupted by a caught signal
    public const int EBADF = M12.Abi.SyscallABI.EBADF;
    public const int EIO = M12.Abi.SyscallABI.EIO;
    public const int E2BIG = M12.Abi.SyscallABI.E2BIG;
    public const int ENOEXEC = M12.Abi.SyscallABI.ENOEXEC;
    public const int ECHILD = M12.Abi.SyscallABI.ECHILD;
    public const int EAGAIN = M12.Abi.SyscallABI.EAGAIN;
    public const int ENOMEM = M12.Abi.SyscallABI.ENOMEM;
    public const int EFAULT = M12.Abi.SyscallABI.EFAULT;
    public const int EACCES = M12.Abi.SyscallABI.EACCES;
    public const int EBUSY = M12.Abi.SyscallABI.EBUSY;
    public const int EEXIST = M12.Abi.SyscallABI.EEXIST;
    public const int ENOTDIR = M12.Abi.SyscallABI.ENOTDIR;
    public const int EISDIR = M12.Abi.SyscallABI.EISDIR;
    public const int EINVAL = M12.Abi.SyscallABI.EINVAL;
    public const int EMFILE = M12.Abi.SyscallABI.EMFILE;
    public const int ENOTTY = M12.Abi.SyscallABI.ENOTTY;
    public const int ENODEV = M12.Abi.SyscallABI.ENODEV;
    public const int ERANGE = M12.Abi.SyscallABI.ERANGE;
    public const int ENAMETOOLONG = M12.Abi.SyscallABI.ENAMETOOLONG;
    public const int ENOLCK = M12.Abi.SyscallABI.ENOLCK;
    public const int ESPIPE = M12.Abi.SyscallABI.ESPIPE;
    public const int EPIPE = M12.Abi.SyscallABI.EPIPE;
    public const int ENOSYS = M12.Abi.SyscallABI.ENOSYS;
    public const int ENOTEMPTY = M12.Abi.SyscallABI.ENOTEMPTY;
    public const int ETIMEDOUT = M12.Abi.SyscallABI.ETIMEDOUT;
    public const int EOVERFLOW = M12.Abi.SyscallABI.EOVERFLOW;  // 64-bit result does not fit a 32-bit syscall return

    // Explicit ownership (see Process.ProcessControlBlock's doc comment
    // for the same reasoning): one record per process instead of
    // four parallel int[] arrays.
    private struct CapabilityRecord
    {
        public int Caps;
        public int Uid;
        public int Euid;
        public int LastErrno;
    }

    private static CapabilityRecord[] Table;

    public static void Initialize()
    {
        Table = new CapabilityRecord[Process.SLOT_LIMIT];   // 16 bytes a slot: sized by the limit, never grown
        int i = 0;
        while (i < Process.SLOT_LIMIT)
        {
            Table[i].Caps = 0;
            Table[i].Uid = 0;
            Table[i].Euid = 0;
            Table[i].LastErrno = 0;
            i = i + 1;
        }
        Terminal.WriteLine("Capability: ready");
    }

    public static void SetOnCreate(int pid, int isPrivileged)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        Table[pid].LastErrno = 0;
        if (isPrivileged != 0)
        {
            Table[pid].Caps = CAP_ROOT;
            Table[pid].Uid = 0;
            Table[pid].Euid = 0;
        }
        else
        {
            Table[pid].Caps = CAP_USER;
            Table[pid].Uid = 1;
            Table[pid].Euid = 1;
        }
    }

    public static void Clear(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        Table[pid].Caps = 0;
        Table[pid].Uid = 0;
        Table[pid].Euid = 0;
        Table[pid].LastErrno = 0;
    }

    /// <summary>fork(): child inherits the parent's exact privileges
    /// (Caps/Uid/Euid) - unlike SetOnCreate, which only knows "privileged
    /// first process" vs "unprivileged user" and has no notion of
    /// inheriting an arbitrary existing process's own capability set.
    /// LastErrno always resets to 0 for the fresh child, matching
    /// SetOnCreate's own convention.</summary>
    /// <summary>1 iff child has parent's capabilities and uid/euid.</summary>
    public static int SameAfterFork(int parentPid, int childPid)
    {
        if (Table[childPid].Caps != Table[parentPid].Caps)
            return 0;
        if (Table[childPid].Uid != Table[parentPid].Uid || Table[childPid].Euid != Table[parentPid].Euid)
            return 0;
        return 1;
    }

    public static void CopyOnFork(int parentPid, int childPid)
    {
        if (parentPid < 0 || parentPid >= Process.SlotCap)
            return;
        if (childPid < 0 || childPid >= Process.SlotCap)
            return;
        Table[childPid].Caps = Table[parentPid].Caps;
        Table[childPid].Uid = Table[parentPid].Uid;
        Table[childPid].Euid = Table[parentPid].Euid;
        Table[childPid].LastErrno = 0;
    }

    /// <summary>
    /// SYS_CAP_GRANT: give the caller's own child capabilities the caller
    /// itself holds - how Init makes a user-space driver (fb.elf,
    /// keyboard.elf: CAP_SYS_RAWIO) privileged without making it, or anything it runs, root.
    /// Every other exec'd process still starts with CAP_USER.
    /// </summary>
    public static int Grant(int childPid, int caps)
    {
        int self = Process.GetCurrentId();
        if (childPid < 0 || childPid >= Process.SlotCap || caps <= 0 || (caps & ~CAP_ALL) != 0)
            return Fail(EINVAL);
        // Only a LIVE direct child: an empty slot or a zombie (exited, not
        // yet reaped - its Parent field still names the caller) is ESRCH,
        // checked explicitly rather than left to GetParentOf's own filter,
        // so the contract does not hang on a helper's internals.
        int st = Process.GetState(childPid);
        if (st == Process.STATE_EMPTY || st == Process.STATE_DEAD)
            return Fail(ESRCH);
        if (Process.GetParentOf(childPid) != self)
            return Fail(EPERM);
        int bit = 1;
        while (bit <= CAP_ALL)
        {
            if ((caps & bit) != 0 && Has(self, bit) == 0)
                return Fail(EPERM);
            bit = bit << 1;
        }
        Table[childPid].Caps = Table[childPid].Caps | caps;
        return 0;
    }

    public static int GetUid(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return -1;
        return Table[pid].Uid;
    }

    public static int GetEuid(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return -1;
        return Table[pid].Euid;
    }

    public static int GetErrno(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        return Table[pid].LastErrno;
    }

    public static void SetErrno(int code)
    {
        int pid = Process.GetCurrentId();
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        Table[pid].LastErrno = code;
    }

    /// <summary>Set errno and return -1 (POSIX failure).</summary>
    public static int Fail(int code)
    {
        SetErrno(code);
        return -1;
    }

    /// <summary>Set errno for an arbitrary pid (not necessarily the current
    /// process) and return -1. Needed by pipe-completion code that runs
    /// inside the event-causing process's context, not the waiter's - see
    /// VFS.CompletePipeWriteWaiters.</summary>
    public static int FailFor(int pid, int code)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return -1;
        Table[pid].LastErrno = code;
        return -1;
    }

    /// <summary>pid's capability bits (the VFS server's request record).</summary>
    public static int CapsOf(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        return Table[pid].Caps;
    }

    public static int Has(int pid, int cap)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        if (Table[pid].Uid == 0)
            return 1;
        if ((Table[pid].Caps & cap) != 0)
            return 1;
        return 0;
    }

    /// <summary>
    /// execve(): a non-root process loses every granted capability - the
    /// grant was made to the program its parent started, not to whatever
    /// image that program later replaces itself with (Linux drops a
    /// non-root process's capabilities on exec the same way, absent file
    /// capabilities, which M12 does not have). Root (uid 0) keeps CAP_ROOT:
    /// its privilege is its uid, not a grant. Uid/euid are unchanged - there
    /// are no set-uid images.
    /// </summary>
    public static void OnExec(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        if (Table[pid].Uid != 0)
            Table[pid].Caps = CAP_USER;
    }

    // Init's boot-time root probe (Init.RootProbe): -1 = never ran.
    private static int probeResult = -1;

    /// <summary>
    /// SYS_CAP_INFO. CI_CAPS/CI_UID/CI_EUID/CI_PARENT describe a live pid
    /// (ESRCH for an empty or dead slot, so a stale pid reads nothing of
    /// the process that used to hold it). Read-only: knowing a pid only
    /// ever tells you its privilege, never gives you any. CI_PROBE_SET is
    /// accepted from Init alone.
    /// </summary>
    public static int Info(int op, int pid, int value)
    {
        if (op == M12.Abi.SyscallABI.CI_PROBE_GET)
            return probeResult;
        if (op == M12.Abi.SyscallABI.CI_PROBE_SET)
        {
            if (Process.GetCurrentId() != Process.INIT_PID)
                return Fail(EPERM);
            probeResult = value;
            return 0;
        }
        if (pid < 0 || pid >= Process.SlotCap)
            return Fail(EINVAL);
        int st = Process.GetState(pid);
        if (st == Process.STATE_EMPTY || st == Process.STATE_DEAD)
            return Fail(ESRCH);
        int parent = Process.GetParentOf(pid);
        if (op == M12.Abi.SyscallABI.CI_CAPS)
            return Table[pid].Caps;
        if (op == M12.Abi.SyscallABI.CI_UID)
            return Table[pid].Uid;
        if (op == M12.Abi.SyscallABI.CI_EUID)
            return Table[pid].Euid;
        if (op == M12.Abi.SyscallABI.CI_PARENT)
            return Process.UserPidOfSlot(parent);
        return Fail(EINVAL);
    }

    // CheckSyscall (a ~50-branch permission if-chain, one caller) was
    // retired in favor of Syscall.Meta - a single table that now owns both
    // per-syscall capability requirements and pointer-validation metadata.
    // See Syscall.cs's class doc comment for the full reasoning.
}