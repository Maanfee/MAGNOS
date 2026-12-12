namespace M12.Kernel;

/// <summary>
/// vfork and clone(CLONE_VM | CLONE_VFORK) - what glibc's vfork() and
/// posix_spawn issue. The child is a new process (own pid, fd
/// table copy, signal state, parent = the caller) that runs IN THE CALLER'S
/// ADDRESS SPACE - same CR3, same pages, no copy - on the stack it was given
/// (clone's newsp; vfork: the caller's own). The caller blocks
/// (WAITREASON_VFORK, on no queue) until the child execs (its new image gets
/// a new address space) or ends; then clone/vfork returns the child's pid.
/// So the child's writes - posix_spawn's error word, for one - are the
/// parent's memory, as on Linux.
///
/// While it borrows, memory operations of the child (page faults, mmap,
/// brk, the VMA rows, the user-window checks) act on the owner's address
/// space: MemOf(child) = the owner. Everything else about the child (pid,
/// signals, process group, fds) is its own. The borrowed address space is
/// never torn down by the child: exec installs a fresh one without freeing
/// the old, exit/kill gives it back (Cr3 = 0, nothing for Reap to free).
/// If the owner dies first, its borrowing children are killed with it
/// (their memory is going away).
/// </summary>
public static partial class Process
{
    public const int WAITREASON_VFORK = 18;   // clone(CLONE_VFORK): until the child execs or ends; WaitObject = the child

    private static int vforkCount;      // vforks done (diagnostic)

    /// <summary>The process whose address space pid runs in: its thread
    /// group's (MmOf), or - for a vfork child until it execs or ends - the
    /// owner it borrows from.</summary>
    public static int MemOf(int pid)
    {
        if (Table != null && pid >= 0 && pid < SlotCap && Table[pid].VforkMem != 0)
            return Table[pid].VforkMem - 1;
        return MmOf(pid);
    }

    public static int IsVforkChild(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap || Table[pid].VforkMem == 0)
            return 0;
        return 1;
    }

    public static int VforkCount()
    {
        return vforkCount;
    }

    /// <summary>vfork / clone(CLONE_VM | CLONE_VFORK): the child's pid once it
    /// has exec'd or ended (the caller blocks until then), or -1 + errno.
    /// newsp: the child's stack pointer (0 = the caller's).</summary>
    public static int VforkShared(long newsp)
    {
        int self = GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (newsp < 0 || newsp > UserAccess.UserPtrMax)
            return Capability.Fail(Capability.EINVAL);
        int lk = ElfLoadLock();
        int c = VforkLocked(self, newsp);
        if (c < 0)
        {
            ElfLoadUnlock(lk);
            return c;
        }
        // blocked before anything can run the child: it ends this wait
        BlockCurrent(WAITREASON_VFORK, c);
        ElfLoadUnlock(lk);
        SwitchToNext();
        return c;                                   // unreachable: VforkWake sets the result
    }

    private static int VforkLocked(int self, long newsp)
    {
        int mm = MemOf(self);
        if (ProcessCount >= SLOT_LIMIT)
            return Capability.Fail(Capability.EAGAIN);
        int pid = FreeSlot();
        if (pid < 0)
            return Capability.Fail(Capability.EAGAIN);
        long kstackTop = KernelStacks.Map(pid);
        if (kstackTop == 0)
            return Capability.Fail(Capability.ENOMEM);

        // the owner's address space itself - nothing copied, nothing mapped
        Table[pid].Cr3 = Table[mm].Cr3;
        Table[pid].KernelStackPhys = KernelStacks.Bottom(pid);
        Table[pid].KernelStackTop = kstackTop;
        Table[pid].UserStackVirt = Table[mm].UserStackVirt;
        Table[pid].UserStackTop = Table[mm].UserStackTop;
        Table[pid].ImageStart = Table[mm].ImageStart;
        Table[pid].ImageEnd = Table[mm].ImageEnd;
        Table[pid].HeapStart = Table[mm].HeapStart;
        Table[pid].HeapEnd = Table[mm].HeapEnd;
        Table[pid].EntryPoint = Table[mm].EntryPoint;
        Table[pid].Parent = self;
        GroupOnCreate(pid, self);
        Table[pid].ExHandler = Table[mm].ExHandler;
        Table[pid].ExDepthAddr = Table[mm].ExDepthAddr;
        Table[pid].ExitCode = 0;
        Table[pid].WaitTarget = -2;
        Table[pid].PendingReap = -1;
        Table[pid].SleepUntil = 0;
        Table[pid].LastWaitStatus = 0;
        Table[pid].WaitReason = WAITREASON_NONE;
        Table[pid].WaitObject = 0;
        Table[pid].VforkMem = mm + 1;
        Table[pid].VforkWaiter = self + 1;
        SetState(pid, STATE_READY);

        CopyContext(self, pid);                     // registers, FS base, FPU state
        ProcessSetReturnValue(pid, 0);
        if (newsp != 0)
            Memory.WriteU64(ContextAddr(pid) + CTX_RSP, newsp);
        CopyArgvForFork(mm, pid);
        Capability.CopyOnFork(self, pid);
        Signal.CopyForFork(self, pid);
        LalOnFork(self, pid);

        // fds: a copy, as for fork (the VFS server clones the table; the
        // child is held until it has)
        if (FsOnFork(self, pid) == 0)
            Scheduler.Enqueue(pid);
        ProcessCount = ProcessCount + 1;
        vforkCount = vforkCount + 1;
        Terminal.Write("Process: vfork parent=");
        Terminal.Write(self);
        Terminal.Write(" child=");
        Terminal.WriteLine(pid);
        return pid;
    }

    /// <summary>pid stops borrowing (exec: it has its own address space
    /// now). The caller that waits for it, or -1 (none / gone); -2 if pid
    /// was not a vfork child.</summary>
    private static int VforkDetach(int pid)
    {
        if (IsVforkChild(pid) == 0)
            return -2;
        int w = Table[pid].VforkWaiter - 1;
        SHM.EndBorrow(pid);                         // its shared-memory attaches in the borrowed space go, not the owner's
        Table[pid].VforkMem = 0;
        Table[pid].VforkWaiter = 0;
        return w;
    }

    /// <summary>The vfork caller w gets child c's pid and runs again.</summary>
    private static void VforkWake(int w, int c)
    {
        if (w < 0 || w >= SlotCap)
            return;
        if (Table[w].State != STATE_BLOCKED || Table[w].WaitReason != WAITREASON_VFORK || Table[w].WaitObject != c)
            return;
        SetSyscallReturn(w, PidOfSlot(c));    // the child's Pid (registered: it lives, or is a zombie)
        Wake(w);
    }

    /// <summary>Exit / kill of pid: a vfork child gives the address space
    /// back (nothing of it is pid's to free) and its caller runs again; an
    /// owner takes its borrowing children with it.</summary>
    private static void VforkOnDeath(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return;
        int w = VforkDetach(pid);
        if (w != -2)
        {
            Table[pid].Cr3 = 0;
            Table[pid].ImageStart = 0;
            Table[pid].ImageEnd = 0;
            Table[pid].HeapStart = 0;
            Table[pid].HeapEnd = 0;
            Table[pid].UserStackVirt = 0;
            Table[pid].UserStackTop = 0;
            VforkWake(w, pid);
        }
        int c = 1;
        while (c < SlotCap)
        {
            if (c != pid && Table[c].VforkMem == pid + 1)
                KillOneLocked(c, 128 + Signal.SIGKILL);
            c = c + 1;
        }
    }
}
