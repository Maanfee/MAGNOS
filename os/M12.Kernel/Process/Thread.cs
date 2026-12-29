using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// Threads of the LAL (clone with CLONE_VM | CLONE_FS |
/// CLONE_FILES | CLONE_SIGHAND | CLONE_THREAD - what glibc's pthread_create
/// issues). The contract:
///
///   * a thread is a process-table slot of its own - own tid (its Pid),
///     kernel stack, saved registers, FS base (TLS), FPU state, signal mask,
///     pending set, sigaltstack, clear_child_tid and robust list - that
///     shares with its thread group (whose id, the tgid, is the leader's pid):
///       - the address space: the leader's CR3, VMA rows, heap break, image
///         window (MmOf(pid) is the owner every memory operation uses);
///       - the fd table: the VFS server aliases the thread to the leader's
///         row (VK_CLONE); a thread's exit closes nothing;
///       - the signal actions (CLONE_SIGHAND): Signal.cs indexes them by MmOf;
///   * getpid() is the tgid, gettid() the tid; a thread is nobody's child
///     (Parent -1): wait4 never sees it, it is reaped the moment it exits;
///   * exit (one thread): clear_child_tid is zeroed and FUTEX_WAKEd (what
///     pthread_join waits on), the robust list is walked (owner-died),
///     the slot is freed - the group lives on. The leader exiting first
///     waits, invisible, for the others; the last one out ends the process
///     with the leader's status;
///   * job control is the group's: SIGSTOP (or a stop signal not caught)
///     stops every thread, SIGCONT resumes every one (JobControlGroup); the
///     leader reports the stop to the parent;
///   * a native signal handler (M12's SYS_SIGNAL / SIGACTION / SIGACTION_EX)
///     and a second thread never meet: its frame goes to the address space's
///     one signal stack page - refused (EOPNOTSUPP) both ways
///     (ProcessSignal.NativeRefused, CloneThread); rt_sigaction handlers use
///     each thread's own stack or sigaltstack;
///   * exit_group, a fatal signal or fault in any thread, SIGKILL / kill of
///     the process: every thread goes, the leader becomes the zombie its
///     parent reaps (Reap frees the address space then - never earlier);
///   * futex: FUTEX_WAIT(_BITSET) / WAKE(_BITSET) / REQUEUE / CMP_REQUEUE on
///     a 32-bit word of the group's address space, with relative (WAIT) or
///     absolute (WAIT_BITSET, MONOTONIC or REALTIME) timeouts - ETIMEDOUT,
///     EAGAIN, EINTR as on Linux; waiters are woken in the order they came.
///
/// Not yet: execve from a thread while others run (ENOSYS - glibc's exec
/// from a non-main thread is rare), PI futexes, FUTEX_WAKE_OP, clone3
/// (ENOSYS: glibc falls back to clone).
/// </summary>
public static partial class Process
{
    private const long CLONE_VM = 0x100, CLONE_FS = 0x200, CLONE_FILES = 0x400, CLONE_SIGHAND = 0x800,
        CLONE_THREAD = 0x10000, CLONE_SYSVSEM = 0x40000;
    private const long THREAD_FLAGS = CLONE_VM | CLONE_FS | CLONE_FILES | CLONE_SIGHAND | CLONE_THREAD;

    private static int threadsCreated, threadsExited;

    private static void ThreadEnsure()
    {
        if (Table != null)
            return;
    }

    /// <summary>The owner of pid's address space, fd table and signal
    /// actions: its thread group's leader (pid itself for a process).</summary>
    public static int MmOf(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return pid;
        int l = Table[pid].ThreadLeader;
        if (l == 0)
            return pid;
        return l - 1;
    }

    public static int IsThread(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap || Table[pid].ThreadLeader == 0)
            return 0;
        return 1;
    }

    private static int GroupSizeOf(int leader)
    {
        if (Table == null || Table[leader].GroupSize < 1)
            return 1;
        return Table[leader].GroupSize;
    }

    /// <summary>Threads created / exited since boot (`test cthread`, diagnostics).</summary>
    public static int ThreadsCreated() { return threadsCreated; }
    public static int ThreadsExited() { return threadsExited; }

    // ---------------------------------------------------------------- clone

    /// <summary>clone(CLONE_THREAD ...): a new thread of the caller's group,
    /// starting at the instruction after the caller's `syscall` with rax = 0,
    /// rsp = newsp and FS base = tls (CLONE_SETTLS). Returns its tid.</summary>
    /// <summary>entry != 0: a C# program's thread (NativeThread.cs) - it
    /// starts there, and has no fault routine of its own yet.</summary>
    private static long CloneThread(int self, long flags, long newsp, long ptid, long ctid, long tls, int entry)
    {
        ThreadEnsure();
        long known = THREAD_FLAGS | CLONE_SYSVSEM | CLONE_SETTLS | CLONE_PARENT_SETTID | CLONE_CHILD_CLEARTID | CLONE_CHILD_SETTID;
        if ((flags & THREAD_FLAGS) != THREAD_FLAGS || (flags & ~known) != 0)
            return Err(Capability.EINVAL);           // a thread shares everything, or it is not one here
        // the tid words and the stack whole (64-bit plan step 4.5: a native
        // thread's stack and TCB come from the high window)
        long pt = ptid < 0 ? -1 : ptid;
        long ct = ctid < 0 ? -1 : ctid;
        if (((flags & CLONE_PARENT_SETTID) != 0 && (pt < 0 || UserAccess.IsValidUserBufferForWrite(pt, 4) == 0))
            || ((flags & (CLONE_CHILD_SETTID | CLONE_CHILD_CLEARTID)) != 0 && (ct < 0 || UserAccess.IsValidUserBufferForWrite(ct, 4) == 0)))
            return Err(Capability.EFAULT);
        if ((flags & CLONE_SETTLS) != 0 && (tls < 0 || tls > 0x00007FFFFFFFFFFFL))
            return Err(Capability.EPERM);
        // The new thread's stack must be its own, in writable user memory.
        // newsp == 0 would start it on the caller's stack (the shared address
        // space: both threads corrupt each other) - refused, EINVAL. A stack
        // that is unmapped, read-only or outside the user windows is EFAULT
        // here: the word below newsp (its first push) must be writable. Linux
        // checks neither and the thread dies of SIGSEGV on first use, killing
        // the process; M12 refuses before anything is created.
        if (newsp == 0)
            return Err(Capability.EINVAL);
        // a native signal handler's frames use the one signal stack page of
        // the address space: no second thread for it (ProcessSignal.NativeRefused)
        if (Signal.HasNativeHandler(MmOf(self)) != 0)
            return Err(M12.Abi.SyscallABI.EOPNOTSUPP);
        if (newsp < 8 || UserAccess.IsValidUserBufferForWrite(newsp - 8, 8) == 0)
            return Err(Capability.EFAULT);

        // pending exits at the VFS server first (a slot is not reused before
        // its exit is acknowledged): blocks and re-issues this clone
        if (entry == 0)
        {
            Table[self].LalPost = LP_PLAIN;
            FsBarrier(M12.Abi.SyscallABI.SYS_FORK);
            Table[self].LalPost = LP_NONE;
        }
        else
        {
            FsBarrier(M12.Abi.SyscallABI.SYS_THREAD_CREATE);
        }

        int lk = ElfLoadLock();
        int leader = MmOf(self);
        int t = -1;
        if (ProcessCount < SLOT_LIMIT)
            t = FreeSlot();
        // The only allocation is the slot's kernel stack (a failed Map took
        // nothing); the one step after it that can fail - the tid writes - gives
        // it back. Past them nothing fails, so the thread is published whole.
        long kstackTop = 0;
        if (t > 0)
            kstackTop = KernelStacks.Map(t);
        if (t <= 0 || kstackTop == 0)
        {
            ElfLoadUnlock(lk);
            return Err(Capability.EAGAIN);
        }
        // The tid goes to user memory BEFORE anything else exists (only the
        // kernel stack is taken by now): a write that fails - the page was
        // unmapped or made read-only since the check above - gives the stack
        // back and fails the clone with EFAULT; nothing was created, nothing
        // ran. (Linux ignores a failed put_user here; M12 does not report a
        // success it could not complete.) Same address space for the child,
        // so CHILD_SETTID is written now as well.
        // The tid is its Pid - the one SetState below registers it with.
        int tid = PeekNextPid();
        if (((flags & CLONE_PARENT_SETTID) != 0 && UserCopy.WriteU32ToUser(pt, tid) != UserCopy.OK)
            || ((flags & CLONE_CHILD_SETTID) != 0 && UserCopy.WriteU32ToUser(ct, tid) != UserCopy.OK))
        {
            KernelStacks.Release(t);
            ElfLoadUnlock(lk);
            return Err(Capability.EFAULT);
        }

        Table[t].Cr3 = Table[leader].Cr3;
        Table[t].KernelStackPhys = KernelStacks.Bottom(t);
        Table[t].KernelStackTop = kstackTop;
        Table[t].UserStackVirt = 0;                 // its stack is the caller's memory (newsp)
        Table[t].UserStackTop = 0;
        Table[t].ImageStart = Table[leader].ImageStart;
        Table[t].ImageEnd = Table[leader].ImageEnd;
        Table[t].HeapStart = Table[leader].HeapStart;
        Table[t].HeapEnd = Table[leader].HeapEnd;
        Table[t].EntryPoint = Table[leader].EntryPoint;
        Table[t].Parent = -1;                       // nobody's child: never a zombie, never waited for
        GroupOnCreate(t, leader);
        Table[t].ExHandler = Table[leader].ExHandler;
        Table[t].ExDepthAddr = Table[leader].ExDepthAddr;
        if (entry != 0)
        {
            Table[t].ExHandler = 0;                 // SYS_EX_HANDLER names this thread's own try-frame count
            Table[t].ExDepthAddr = 0;
        }
        Table[t].ExitCode = 0;
        Table[t].WaitTarget = -2;
        Table[t].PendingReap = -1;
        Table[t].SleepUntil = 0;
        Table[t].LastWaitStatus = 0;
        Table[t].WaitReason = WAITREASON_NONE;
        Table[t].WaitObject = 0;
        CopyArgvForFork(leader, t);
        Table[t].ThreadLeader = leader + 1;
        Table[leader].GroupSize = GroupSizeOf(leader) + 1;
        Table[t].RobustHead = 0;
        SetState(t, STATE_READY);
        PidPeekCheck(t, tid);

        CopyContext(self, t);                       // registers, FS base, FPU state
        ProcessSetReturnValue(t, 0);
        if (newsp != 0)
            Memory.WriteU64(ContextAddr(t) + CTX_RSP, newsp);
        if ((flags & CLONE_SETTLS) != 0)
            SetFsBase(t, tls);
        if (entry != 0)
        {
            Memory.WriteU64(ContextAddr(t) + CTX_RIP, entry);
            Memory.WriteU64(ContextAddr(t) + M12.Abi.ProcessContext.CTX_RBP, 0);      // the end of its frame chain
        }
        Capability.CopyOnFork(self, t);
        Signal.InitThread(self, t);                 // the creator's mask, nothing pending
        if (Table[leader].GroupStopSig != 0)
            Signal.MarkPending(t, Signal.SIGSTOP);   // made during a group stop: it stops too (unblockable: its mask may block the signal)
        SyscallReset(t);                            // no call of the slot's last occupant
        LalSigReset(t);                            // no sigaltstack (Linux: CLONE_VM)
        if ((flags & CLONE_CHILD_CLEARTID) != 0)
            Table[t].LalClearTid = ct;

        ProcessCount = ProcessCount + 1;
        threadsCreated = threadsCreated + 1;
        // its fds: the VFS server aliases it to the leader's table; until it
        // has, the thread is held - otherwise it is ready at once
        if (FsOnClone(self, t) == 0)
            Scheduler.Enqueue(t);
        ElfLoadUnlock(lk);
        return tid;
    }

    // ----------------------------------------------------------------- exit

    // What a thread leaves in user memory when it ends (Linux mm_release):
    // the robust futexes it holds get FUTEX_OWNER_DIED (and a waiter is
    // woken), clear_child_tid is zeroed and woken - pthread_join waits there.
    // Done once per thread (both fields are cleared), on every way out: its
    // own exit, exit_group, a fatal signal, a kill from outside.
    private static void ThreadUserExit(int pid)
    {
        if (Table != null && Table[pid].RobustHead != 0)
        {
            long head = Table[pid].RobustHead;      // whole (step 4.8)
            Table[pid].RobustHead = 0;
            WalkRobustList(pid, head);
        }
        if (Table != null && Table[pid].LalClearTid != 0)
        {
            long a = Table[pid].LalClearTid;
            Table[pid].LalClearTid = 0;
            if (UserCopy.WriteU32ToUser(a, 0) == UserCopy.OK)
                FutexWake(MmOf(pid), a, 1, -1);
        }
    }

    // ThreadUserExit for a thread that is not the running one (a group
    // ending, a kill from another process): in t's address space and user
    // windows, as EnterClient does - still mapped, the leader holds it until
    // it is reaped.
    private static void ThreadUserExitAs(int t)
    {
        if (Table[t].Cr3 == 0)
            return;
        int cur = GetCurrentId();
        if (cur >= 0 && Table[cur].Cr3 == Table[t].Cr3 && MmOf(cur) == MmOf(t))
        {
            ThreadUserExit(t);
            return;
        }
        int fl = X64.SaveFlagsAndCli();
        long cr3 = X64.ReadCR3();
        SetCurrentId(t);
        X64.WriteCR3(Table[t].Cr3);
        ThreadUserExit(t);
        X64.WriteCR3(cr3);
        SetCurrentId(cur);
        X64.RestoreFlags(fl);
    }

    private const int FUTEX_WAITERS = -2147483647 - 1, FUTEX_OWNER_DIED = 0x40000000, FUTEX_TID_MASK = 0x3FFFFFFF;

    // struct robust_list_head { next; futex_offset; list_op_pending } - each
    // entry's lock word is at entry + futex_offset (bounded walk, as Linux)
    private static void WalkRobustList(int pid, long head)
    {
        if (UserCopy.CanRead(head, 24) == 0)
            return;
        long next = UserCopy.ReadU64FromUser(head);
        long off = UserCopy.ReadU64FromUser(head + 8);
        long pending = UserCopy.ReadU64FromUser(head + 16);
        int n = 0;
        while (next != head && next != 0 && n < 2048)
        {
            if (next != pending)
                RobustOwnerDied(pid, next + off);
            if (Ptr(next) < 0 || UserCopy.CanRead(next, 8) == 0)
                break;
            next = UserCopy.ReadU64FromUser(next);
            n = n + 1;
        }
        if (pending != 0)
            RobustOwnerDied(pid, pending + off);
    }

    private static void RobustOwnerDied(int pid, long word)
    {
        long w = Ptr(word);
        if (w < 0 || (w & 3) != 0 || UserCopy.CanRead(w, 4) == 0)
            return;
        int v = (int)UserCopy.ReadU32FromUserOrFault(w);
        if ((v & FUTEX_TID_MASK) != PidOfSlot(pid))      // the owner word holds a tid: a Pid
            return;
        if (UserCopy.WriteU32ToUser(w, (v & FUTEX_WAITERS) | FUTEX_OWNER_DIED) != UserCopy.OK)
            return;
        if ((v & FUTEX_WAITERS) != 0)
            FutexWake(MmOf(pid), w, 1, -1);
    }

    // A dead thread's slot goes now - nothing of the group's (address space,
    // fds, signal actions) is touched: the alias is cut first, so Reap and
    // Signal.ResetAllForProcess see a slot that owns only itself.
    private static void FreeThreadSlot(int t)
    {
        int leader = MmOf(t);
        Table[t].ThreadLeader = 0;
        Table[t].RobustHead = 0;
        Table[t].FutexSeq = 0;
        Table[leader].GroupSize = GroupSizeOf(leader) - 1;
        Table[t].Cr3 = 0;
        Table[t].ImageStart = 0;
        Table[t].ImageEnd = 0;
        Table[t].HeapStart = 0;
        Table[t].HeapEnd = 0;
        Table[t].UserStackVirt = 0;
        Table[t].Parent = -1;
        Reap(t);                                    // kernel stack: deferred if it is ours
        threadsExited = threadsExited + 1;
    }

    // t (a thread, not running) dies: off every queue, its user-visible exit
    // work (robust list, clear_child_tid), its VFS alias, then its slot.
    private static void KillThreadLocked(int t)
    {
        // SMP: off any other CPU before its slot goes. A kill of the whole
        // process stopped its threads first (StopGroup - or deferred); a CPU
        // that does not let a thread go here (the group's own exit) leaves no
        // way to free the slot safely: the safe stop of before
        if (SMP.StopRemote(t) == 0)
            SMP.SafeStop("SMP: a thread of an exiting group is still on another CPU");
        RemoveFromAllWaitQueues(t);
        ThreadUserExitAs(t);                        // robust list, clear_child_tid - as its own exit would
        Scheduler.Remove(t);
        FsOnDeath(t);
        ReparentChildren(t, MmOf(t));
        SetState(t, STATE_DEAD);
        int leaderK = MmOf(t);
        FreeThreadSlot(t);
        TryGroupStop(leaderK);               // the stop waited for this one
    }

    /// <summary>Every thread of leader's group except the leader and
    /// `except` (the caller, which ends itself).</summary>
    private static void KillThreadsOf(int leader, int except)
    {
        if (Table == null || GroupSizeOf(leader) <= 1)
            return;
        int t = 1;
        while (t < SlotCap)
        {
            if (t != except && t != leader && Table[t].ThreadLeader == leader + 1
                && Table[t].State != STATE_EMPTY && Table[t].State != STATE_DEAD)
                KillThreadLocked(t);
            t = t + 1;
        }
    }

    private static void ReparentChildren(int pid, int to)
    {
        int c = 1;
        while (c < SlotCap)
        {
            if (c != pid && Table[c].Parent == pid && Table[c].State != STATE_EMPTY)
                Table[c].Parent = to;
            c = c + 1;
        }
    }

    /// <summary>exit() of one thread (Linux SYS_exit). The last one out of
    /// a group whose leader already exited ends the process with the
    /// leader's status. Never returns.</summary>
    private static void ExitThread(int status)
    {
        ThreadEnsure();
        int flags = X64.SaveFlagsAndCli();
        int pid = GetCurrentId();
        int leader = MmOf(pid);
        if (pid == leader)
        {
            if (GroupSizeOf(leader) <= 1)
            {
                X64.RestoreFlags(flags);
                ExitCurrentWith(status);            // a lone thread: the process ends
                return;
            }
            // The leader goes first: the group lives on; the leader stays
            // (it owns the address space and is what the parent waits for),
            // blocked invisibly, until the last thread exits.
            ThreadUserExit(pid);
            Table[leader].LeaderExited = 1;
            Table[leader].ExitCode = status;
            BlockCurrent(WAITREASON_THREADGROUP, 0);
            SwitchToNext();
            return;                                 // unreachable: killed by the last thread
        }
        ThreadUserExit(pid);
        RemoveFromAllWaitQueues(pid);
        FsOnDeath(pid);
        ReparentChildren(pid, leader);
        SetState(pid, STATE_DEAD);
        Scheduler.Remove(pid);
        FreeThreadSlot(pid);
        TryGroupStop(leader);                // the stop waited for this one
        if (GroupSizeOf(leader) <= 1 && Table[leader].LeaderExited != 0)
        {
            Table[leader].LeaderExited = 0;
            KillOneLocked(leader, Table[leader].ExitCode);
        }
        SetCurrentId(-1);
        SwitchToNext();
    }

    /// <summary>The whole group of the current thread is ending (exit_group,
    /// a fatal signal or fault, kill of the process): the other threads go
    /// now. Returns 1 if the caller is a non-leader thread - it has made the
    /// leader the zombie and must end itself (EndThreadOfDeadGroup).</summary>
    private static int EndGroupForExit(int pid, int status)
    {
        if (Table == null)
            return 0;
        int leader = MmOf(pid);
        if (GroupSizeOf(leader) <= 1)
            return 0;
        KillThreadsOf(leader, pid);
        if (pid == leader)
            return 0;
        Table[leader].LeaderExited = 0;
        KillOneLocked(leader, status);              // the zombie the parent reaps
        return 1;
    }

    // the calling thread of a dead group ends (interrupts are off)
    private static void EndThreadOfDeadGroup(int pid)
    {
        ThreadUserExit(pid);
        RemoveFromAllWaitQueues(pid);
        FsOnDeath(pid);
        SetState(pid, STATE_DEAD);
        Scheduler.Remove(pid);
        FreeThreadSlot(pid);
        SetCurrentId(-1);
        SwitchToNext();
    }

    // ------------------------------------------------- process-directed signals

    /// <summary>The thread of pid's process that takes a process-directed
    /// signal now (Linux complete_signal): the leader if it has not exited
    /// and does not block sig, else the first live thread that does not;
    /// -1 if every thread blocks it.</summary>
    private static int ProcessTarget(int pid, int sig)
    {
        int leader = MmOf(pid);
        if ((Table == null || Table[leader].LeaderExited == 0) && Signal.IsBlocked(leader, sig) == 0)
            return leader;
        int t = 1;
        while (t < SlotCap)
        {
            if (Table[t].ThreadLeader == leader + 1 && Table[t].State != STATE_EMPTY && Table[t].State != STATE_DEAD
                && Signal.IsBlocked(t, sig) == 0)
                return t;
            t = t + 1;
        }
        return -1;
    }

    /// <summary>kill(pid), kill(-pgid), SIGCHLD: a signal for the whole
    /// process pid is in. Delivered once - to one thread that does not block
    /// it - or, when all block it, left pending for the process (the first
    /// thread to unblock it takes it). Job control, SIGKILL and ignored
    /// signals act on the process as before.</summary>
    private static int DeliverProcessSignal(int pid, int sig)
    {
        int leader = MmOf(pid);
        if (Table == null || GroupSizeOf(leader) <= 1)
            return DeliverSignal(leader, sig);
        if (sig == Signal.SIGKILL)
            return DeliverSignal(leader, sig);
        if (sig == Signal.SIGCONT || Signal.IsStopSignal(sig) != 0)
            return JobControlGroup(leader, sig);
        long h = Signal.GetHandler(leader, sig);
        if (h == Signal.SIG_IGN || (h == Signal.SIG_DFL && Signal.DefaultActionIsTerminate(sig) == 0))
            return 0;
        int t = ProcessTarget(leader, sig);
        if (t >= 0)
            return DeliverSignal(t, sig);
        Signal.MarkShared(leader, sig);
        return 0;
    }

    /// <summary>SIGSTOP / a stop signal not caught, and SIGCONT, for a
    /// process with threads: job control is the whole group's. A stop is
    /// taken by one thread that does not block it (else it stays pending
    /// for the process); then EVERY thread stops, whatever its mask - at
    /// once if blocked (it stays in its wait), else the next time it
    /// returns to user mode - and the leader reports it to the parent once
    /// all are stopped (BeginGroupStop, TryGroupStop). SIGCONT resumes every thread and cancels their
    /// pending stops; a real SIGCONT handler runs once, in one thread. (It
    /// went to the leader only: the other threads kept running while the
    /// parent saw the process stopped.) A caught stop signal is an ordinary
    /// one: one thread.</summary>
    private static int JobControlGroup(int leader, int sig)
    {
        long h = Signal.GetHandler(leader, sig);
        if (sig != Signal.SIGCONT && sig != Signal.SIGSTOP && h != Signal.SIG_DFL)
        {
            int ht = ProcessTarget(leader, sig);
            if (ht >= 0)
                return DeliverSignal(ht, sig);
            Signal.MarkShared(leader, sig);
            return 0;
        }
        if (sig == Signal.SIGCONT)
        {
            Table[leader].GroupStopSig = 0;     // a stop not complete yet is never reported now
            int target = ProcessTarget(leader, sig);
            int t = 1;
            while (t < SlotCap)
            {
                if ((t == leader || Table[t].ThreadLeader == leader + 1) && t != target
                    && Table[t].State != STATE_EMPTY && Table[t].State != STATE_DEAD)
                {
                    Signal.ClearPending(t, Signal.SIGSTOP);
                    Signal.ClearPending(t, Signal.SIGTSTP);
                    ContinueProcess(t);
                }
                t = t + 1;
            }
            if (target < 0)
                target = leader;
            return DeliverSignal(target, sig);   // resumes it, and its handler if any
        }
        // the stop. It is ACCEPTED by one thread that does not block it
        // (SIGSTOP: never blocked); if every thread blocks it, it stays
        // pending for the process and nothing stops - the first thread to
        // unblock it takes it (DeliverPending -> StopSelf -> NoteStopped),
        // and the group stop begins then.
        ClearContinue(leader);
        if (ProcessTarget(leader, sig) < 0)
        {
            Signal.MarkShared(leader, sig);
            return 0;
        }
        BeginGroupStop(leader, sig);
        return 0;
    }

    /// <summary>A stop accepted for leader's process: EVERY live thread
    /// stops, whatever its own mask (a thread that blocks SIGTSTP stops all
    /// the same - Linux's group stop is not a signal each thread takes). Each
    /// gets an unblockable stop (SIGSTOP pending, its own) - none is left
    /// running with an unresolved SIGTSTP - and one blocked in a wait is
    /// stopped there at once. Reported once all are stopped (TryGroupStop,
    /// from NoteStopped as each one stops), with the accepted signal.</summary>
    private static void BeginGroupStop(int leader, int sig)
    {
        if (Table[leader].GroupStopSig == 0)
            Table[leader].GroupStopSig = sig;
        int s = 1;
        while (s < SlotCap)
        {
            if ((s == leader || Table[s].ThreadLeader == leader + 1)
                && Table[s].State != STATE_EMPTY && Table[s].State != STATE_DEAD)
            {
                Signal.ClearPending(s, Signal.SIGTSTP);   // taken: the group stop is its effect
                StopMember(s, sig);
            }
            s = s + 1;
        }
    }

    /// <summary>A stop signal cancels a pending SIGCONT, in every thread.</summary>
    private static void ClearContinue(int leader)
    {
        int s = 1;
        while (s < SlotCap)
        {
            if ((s == leader || Table[s].ThreadLeader == leader + 1)
                && Table[s].State != STATE_EMPTY && Table[s].State != STATE_DEAD)
                Signal.ClearPending(s, Signal.SIGCONT);
            s = s + 1;
        }
    }

    /// <summary>A kernel-raised process-directed signal (SIGCHLD).</summary>
    public static void DeliverProcessSignalInternal(int pid, int sig)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        int st = Table[pid].State;
        if (st == STATE_EMPTY || st == STATE_DEAD)
            return;
        if (pid == INIT_PID && SignalTerminates(pid, sig) != 0)
            return;
        DeliverProcessSignal(pid, sig);
    }

    // ---------------------------------------------------------------- futex

    private const int FUTEX_WAIT = 0, FUTEX_WAKE = 1, FUTEX_REQUEUE = 3, FUTEX_CMP_REQUEUE = 4,
        FUTEX_WAIT_BITSET = 9, FUTEX_WAKE_BITSET = 10, FUTEX_PRIVATE = 128, FUTEX_CLOCK_REALTIME = 256;

    private static int futexArrivals;
    private static int futexWaits, futexWakes, futexTimeouts;

    public static int FutexWaits() { return futexWaits; }
    public static int FutexWakes() { return futexWakes; }

    private static long Futex(int pid, long uaddrL, int op, int val, long arg4, long uaddr2L, int val3)
    {
        ThreadEnsure();
        int cmd = op & ~(FUTEX_PRIVATE | FUTEX_CLOCK_REALTIME);
        long ua = Ptr(uaddrL);
        if (ua < 0)
            return Err(Capability.EFAULT);
        if ((ua & 3) != 0)
            return Err(Capability.EINVAL);
        if (FutexAddrOk(ua, op) == 0)
            return Err(Capability.EFAULT);
        if ((op & FUTEX_CLOCK_REALTIME) != 0 && cmd != FUTEX_WAIT_BITSET && cmd != FUTEX_WAIT)
            return Err(Capability.ENOSYS);
        int mm = MmOf(pid);
        if (cmd == FUTEX_WAIT || cmd == FUTEX_WAIT_BITSET)
        {
            int bits = -1;
            if (cmd == FUTEX_WAIT_BITSET)
            {
                bits = val3;
                if (bits == 0)
                    return Err(Capability.EINVAL);
            }
            long deadline = 0;
            if (arg4 != 0)
            {
                long tp = Ptr(arg4);
                if (tp < 0)
                    return Err(Capability.EFAULT);
                long ms = TimespecMs(tp);
                if (ms == -2)
                    return Err(Capability.EFAULT);
                if (ms < 0)
                    return Err(Capability.EINVAL);
                long now = Clock.NowMs();
                if (cmd == FUTEX_WAIT_BITSET)
                {
                    // absolute, on CLOCK_MONOTONIC (ticks) or REALTIME
                    long clockNow = now;
                    if ((op & FUTEX_CLOCK_REALTIME) != 0)
                        clockNow = RTC.NowMs();
                    ms = ms - clockNow;
                }
                if (ms <= 0)
                {
                    // the value test comes first (Linux), then the expired time
                    long v0 = UserCopy.ReadU32FromUserOrFault(ua);
                    if (v0 < 0)
                        return Err(Capability.EFAULT);
                    if ((int)v0 != val)
                        return Err(Capability.EAGAIN);
                    return Err(Capability.ETIMEDOUT);
                }
                if (ms > MS_SATURATED / 1000)
                    ms = MS_SATURATED / 1000;
                deadline = Clock.NowUs() + ms * 1000;      // us (SleepUntil)
            }
            long v = UserCopy.ReadU32FromUserOrFault(ua);
            if (v < 0)
                return Err(Capability.EFAULT);
            if ((int)v != val)
                return Err(Capability.EAGAIN);
            // block: woken by FUTEX_WAKE (0), the deadline (-ETIMEDOUT) or a
            // caught signal (-EINTR) - converted at resume (LalResume)
            Table[pid].LalPost = LP_PLAIN;
            FutexBlock(pid, mm, ua, bits, deadline);
            return 0;                               // unreachable
        }
        if (cmd == FUTEX_WAKE || cmd == FUTEX_WAKE_BITSET)
        {
            int wbits = -1;
            if (cmd == FUTEX_WAKE_BITSET)
            {
                wbits = val3;
                if (wbits == 0)
                    return Err(Capability.EINVAL);
            }
            if (val <= 0)
                return 0;
            return FutexWake(mm, ua, val, wbits);
        }
        if (cmd == FUTEX_REQUEUE || cmd == FUTEX_CMP_REQUEUE)
        {
            long ua2 = Ptr(uaddr2L);
            if (ua2 < 0)
                return Err(Capability.EFAULT);
            if ((ua2 & 3) != 0)
                return Err(Capability.EINVAL);
            if (FutexAddrOk(ua2, op) == 0)
                return Err(Capability.EFAULT);
            int nrRequeue = Int(arg4);              // val2 travels in the timeout argument
            if (val < 0 || nrRequeue < 0)
                return Err(Capability.EINVAL);
            if (cmd == FUTEX_CMP_REQUEUE)
            {
                long cv = UserCopy.ReadU32FromUserOrFault(ua);
                if (cv < 0)
                    return Err(Capability.EFAULT);
                if ((int)cv != val3)
                    return Err(Capability.EAGAIN);
            }
            int woken = FutexWake(mm, ua, val, -1);
            int moved = 0;
            while (moved < nrRequeue)
            {
                int w = FutexFirstWaiter(mm, ua, -1);
                if (w < 0)
                    break;
                Table[w].FutexAddr = ua2;
                futexArrivals = futexArrivals + 1;
                Table[w].FutexSeq = futexArrivals;
                moved = moved + 1;
            }
            // both forms: woken + requeued (Linux futex_requeue's task_count;
            // CMP_REQUEUE only gets here when the compare held)
            return woken + moved;
        }
        NoteMissing(0x10000 | cmd);
        return Err(Capability.ENOSYS);              // PI futexes, FUTEX_WAKE_OP
    }

    // pid (current) waits on (mm, ua); deadline in us, 0 none. Never returns:
    // the waker, the deadline or a signal sets its result.
    private static void FutexBlock(int pid, int mm, long ua, int bits, long deadline)
    {
        futexWaits = futexWaits + 1;
        futexArrivals = futexArrivals + 1;
        Table[pid].FutexSeq = futexArrivals;
        Table[pid].FutexMm = mm;
        Table[pid].FutexBits = bits;
        Table[pid].FutexAddr = ua;                // the word, 64 bits (step 4.4)
        BlockCurrent(WAITREASON_FUTEX, 0);
        if (deadline != 0)
        {
            Table[pid].SleepUntil = deadline;
            Scheduler.Sleep(pid);
        }
        SwitchToNext();
    }

    // Linux get_futex_key: an address outside user space is EFAULT for
    // every op; a shared (not FUTEX_PRIVATE) futex is keyed by its page, so
    // that page must be mapped and, being anonymous memory here, writable
    // (Linux refuses a read-only anonymous page: PageAnon && ro). A
    // private one is only an address - FUTEX_WAKE on an unmapped private
    // word finds no waiter and returns 0, as on Linux (WAIT reads the word
    // and faults there).
    private static int FutexAddrOk(long ua, int op)
    {
        if (UserAccess.IsUserRange(ua, 4) == 0)
            return 0;
        if ((op & FUTEX_PRIVATE) == 0 && UserCopy.CanWrite(ua, 4) == 0)
            return 0;
        return 1;
    }

    // the waiter on (mm, uaddr) that came first, -1 if none
    private static int FutexFirstWaiter(int mm, long ua, int bits)
    {
        int best = -1;
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].State == STATE_BLOCKED && Table[p].WaitReason == WAITREASON_FUTEX
                && Table[p].FutexAddr == ua && Table[p].FutexMm == mm && (Table[p].FutexBits & bits) != 0
                && (best < 0 || Table[p].FutexSeq < Table[best].FutexSeq))
                best = p;
            p = p + 1;
        }
        return best;
    }

    /// <summary>Wake up to n waiters of (mm, uaddr) whose bitset meets bits,
    /// first come first; returns how many.</summary>
    private static int FutexWake(int mm, long ua, int n, int bits)
    {
        if (Table == null)
            return 0;
        int woken = 0;
        while (woken < n)
        {
            int w = FutexFirstWaiter(mm, ua, bits);
            if (w < 0)
                break;
            ClearSleepUntil(w);
            SetSyscallReturn(w, 0);
            Wake(w);
            woken = woken + 1;
        }
        futexWakes = futexWakes + woken;
        return woken;
    }

    /// <summary>WakeExpiredSleepers: a futex wait whose deadline passed.</summary>
    private static void FutexTimedOut(int pid)
    {
        futexTimeouts = futexTimeouts + 1;
        SetSyscallReturn(pid, Capability.FailFor(pid, Capability.ETIMEDOUT));
    }
}
