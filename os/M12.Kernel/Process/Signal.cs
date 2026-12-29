namespace M12.Kernel;

/// <summary>
/// POSIX signal state, per process. The delivery logic is in
/// Process/ProcessSignal.cs; this class only owns the tables.
///
/// Per process:
///   - per signal: the disposition (SIG_DFL, SIG_IGN or a handler address),
///     its sa_flags (SA_RESTART / SA_NODEFER / SA_RESETHAND) and its
///     sa_mask (extra signals blocked while the handler runs);
///   - Blocked: the signal mask (sigprocmask). A blocked signal stays
///     pending until it is unblocked. SIGKILL can never be blocked;
///   - Pending: raised but not yet delivered (one bit per signal - POSIX
///     standard signals do not queue).
///   - a sigsuspend in progress: the mask to restore when it ends.
/// Handler frames (the interrupted context, the mask to restore, the
/// signal number) live on the process's signal stack, one per active
/// handler - so handlers nest: a signal that is not blocked can interrupt
/// a running handler, and each sigreturn unwinds exactly one frame.
///
/// SIGSEGV/SIGILL/SIGFPE raised by a CPU fault cannot be caught: the
/// exception path does not save a resumable context (the process is
/// killed with 128+sig). SIGKILL can be neither caught, ignored nor
/// blocked.
///
/// fork: dispositions, flags, masks and the mask are inherited; pending
/// is cleared (POSIX). exec: caught signals reset to SIG_DFL, ignored stay
/// ignored, the mask and pending signals are kept (POSIX).
/// </summary>
public static class Signal
{
    public const int SIGILL = M12.Abi.SyscallABI.SIGILL;
    public const int SIGFPE = M12.Abi.SyscallABI.SIGFPE;
    public const int SIGKILL = M12.Abi.SyscallABI.SIGKILL;
    public const int SIGUSR1 = M12.Abi.SyscallABI.SIGUSR1;
    public const int SIGSEGV = M12.Abi.SyscallABI.SIGSEGV;
    public const int SIGUSR2 = M12.Abi.SyscallABI.SIGUSR2;
    public const int SIGPIPE = M12.Abi.SyscallABI.SIGPIPE;
    public const int SIGTERM = M12.Abi.SyscallABI.SIGTERM;
    public const int SIGCHLD = M12.Abi.SyscallABI.SIGCHLD;
    public const int SIGCONT = M12.Abi.SyscallABI.SIGCONT;
    public const int SIGSTOP = M12.Abi.SyscallABI.SIGSTOP;
    public const int SIGTSTP = M12.Abi.SyscallABI.SIGTSTP;
    public const int SIGINT = M12.Abi.SyscallABI.SIGINT;

    public const int MAX_SIGNALS = 24; // valid numbers 1..23; bit n of a mask = signal n

    public const int SIG_DFL = M12.Abi.SyscallABI.SIG_DFL;
    public const int SIG_IGN = M12.Abi.SyscallABI.SIG_IGN;

    public const int SA_RESTART = M12.Abi.SyscallABI.SA_RESTART;
    public const int SA_NODEFER = M12.Abi.SyscallABI.SA_NODEFER;
    public const int SA_RESETHAND = M12.Abi.SyscallABI.SA_RESETHAND;
    public const int SA_NOCLDSTOP = M12.Abi.SyscallABI.SA_NOCLDSTOP;
    public const int SA_ALL = SA_RESTART | SA_NODEFER | SA_RESETHAND | SA_NOCLDSTOP;

    /// <summary>Every valid signal bit (1..MAX_SIGNALS-1).</summary>
    public const int ALL_MASK = ((1 << MAX_SIGNALS) - 1) & ~1;
    /// <summary>Bits that can never be blocked.</summary>
    public const int UNBLOCKABLE = (1 << SIGKILL) | (1 << SIGSTOP);

    private static long[] Handler;    // [pid * MAX_SIGNALS + sig]; 64 bits: a LAL handler in mmapped code (step 4.10)
    private static int[] Flags;       // sa_flags
    private static int[] HandlerMask; // sa_mask
    // LAL (Linux) actions, ProcessLal.cs: LalSet = 1 marks a handler
    // installed through rt_sigaction - it is entered with the SysV argument
    // registers (rdi sig, rsi siginfo, rdx ucontext) instead of M12's rcx;
    // the Linux sa_flags and sa_restorer are kept for oldact.
    private static int[] LalSet;
    private static long[] LalFlags;
    private static long[] LalRestorer;
    private static int[] Blocked;     // [pid]
    private static int[] Pending;     // [pid]
    // [leader] process-directed signals no thread could take yet (all block
    // them - Linux's shared_pending): the first thread to unblock one takes it
    private static int[] Shared;
    private static int[] SharedCode, SharedPid, SharedUid, SharedStatus;   // [leader * MAX_SIGNALS + sig]
    private static int[] SuspendMask; // [pid] mask to restore after sigsuspend
    private static int[] Suspended;   // [pid] 1 while in sigsuspend

    public static void Initialize()
    {
        Handler = null;
        Grow(Process.SLOTS_AT_BOOT);
    }

    /// <summary>The slots grew to cap (Process.GrowSlots; at boot: from none):
    /// every table follows, the new slots with nothing installed or pending.
    /// 1 = grown; 0 = no memory, nothing changed.</summary>
    public static int Grow(int cap)
    {
        int old = 0;
        if (Handler != null)
            old = Blocked.Length;
        int total = cap * MAX_SIGNALS;
        long[] nHandler = Process.GrowLongs(Handler, total);
        int[] nFlags = Process.GrowInts(Flags, total);
        int[] nHandlerMask = Process.GrowInts(HandlerMask, total);
        int[] nLalSet = Process.GrowInts(LalSet, total);
        long[] nLalFlags = Process.GrowLongs(LalFlags, total);
        long[] nLalRestorer = Process.GrowLongs(LalRestorer, total);
        int[] nInfoCode = Process.GrowInts(InfoCode, total);
        int[] nInfoPid = Process.GrowInts(InfoPid, total);
        int[] nInfoUid = Process.GrowInts(InfoUid, total);
        int[] nInfoStatus = Process.GrowInts(InfoStatus, total);
        int[] nBlocked = Process.GrowInts(Blocked, cap);
        int[] nPending = Process.GrowInts(Pending, cap);
        int[] nShared = Process.GrowInts(Shared, cap);
        int[] nSharedCode = Process.GrowInts(SharedCode, total);
        int[] nSharedPid = Process.GrowInts(SharedPid, total);
        int[] nSharedUid = Process.GrowInts(SharedUid, total);
        int[] nSharedStatus = Process.GrowInts(SharedStatus, total);
        int[] nSuspendMask = Process.GrowInts(SuspendMask, cap);
        int[] nSuspended = Process.GrowInts(Suspended, cap);
        if (nHandler == null || nFlags == null || nHandlerMask == null || nLalSet == null || nLalFlags == null || nLalRestorer == null || nInfoCode == null || nInfoPid == null || nInfoUid == null || nInfoStatus == null || nBlocked == null || nPending == null || nShared == null || nSharedCode == null || nSharedPid == null || nSharedUid == null || nSharedStatus == null || nSuspendMask == null || nSuspended == null)
            return 0;                       // no memory: every table as it was
        Handler = nHandler;
        Flags = nFlags;
        HandlerMask = nHandlerMask;
        LalSet = nLalSet;
        LalFlags = nLalFlags;
        LalRestorer = nLalRestorer;
        InfoCode = nInfoCode;
        InfoPid = nInfoPid;
        InfoUid = nInfoUid;
        InfoStatus = nInfoStatus;
        Blocked = nBlocked;
        Pending = nPending;
        Shared = nShared;
        SharedCode = nSharedCode;
        SharedPid = nSharedPid;
        SharedUid = nSharedUid;
        SharedStatus = nSharedStatus;
        SuspendMask = nSuspendMask;
        Suspended = nSuspended;
        int p = old;
        while (p < cap)
        {
            ResetAllForProcess(p);
            p = p + 1;
        }
        return 1;
    }

    // The actions (handler, flags, sa_mask, the LAL extras) belong to the
    // thread group (CLONE_SIGHAND: Process.MmOf = the leader); the mask, the
    // pending set and each pending signal's siginfo belong to the thread.
    private static int SlotIndex(int pid, int sig)
    {
        return Process.MmOf(pid) * MAX_SIGNALS + sig;
    }

    private static int InfoIndex(int pid, int sig)
    {
        return pid * MAX_SIGNALS + sig;
    }

    /// <summary>A new thread (Thread.cs): the creator's mask, nothing pending.</summary>
    public static void InitThread(int creator, int thread)
    {
        Blocked[thread] = Blocked[creator];
        Pending[thread] = 0;
        Suspended[thread] = 0;
        SuspendMask[thread] = 0;
    }

    public static int IsValidSignal(int sig)
    {
        if (sig <= 0 || sig >= MAX_SIGNALS)
            return 0;
        return 1;
    }

    /// <summary>POSIX default actions: SIGCHLD is ignored, every other
    /// signal this kernel knows terminates.</summary>
    public static int DefaultActionIsTerminate(int sig)
    {
        if (sig == SIGCHLD || sig == SIGCONT || IsStopSignal(sig) != 0)
            return 0;
        return 1;
    }

    /// <summary>Default action "stop" (job control): SIGSTOP, SIGTSTP.</summary>
    public static int IsStopSignal(int sig)
    {
        if (sig == SIGSTOP || sig == SIGTSTP)
            return 1;
        return 0;
    }

    // SIGSEGV/SIGILL/SIGFPE can never be caught (see the class comment);
    // SIGKILL can never be caught, matching POSIX.
    public static int CanInstallHandler(int sig)
    {
        if (sig == SIGKILL || sig == SIGSTOP)
            return 0;
        if (sig == SIGSEGV || sig == SIGILL || sig == SIGFPE)
            return 0;
        return 1;
    }

    public static long GetHandler(int pid, int sig)
    {
        return Handler[SlotIndex(pid, sig)];
    }

    public static int GetFlags(int pid, int sig)
    {
        return Flags[SlotIndex(pid, sig)];
    }

    public static int GetHandlerMask(int pid, int sig)
    { return HandlerMask[SlotIndex(pid, sig)]; }


    /// <summary>signal()/sigaction(): disposition, flags and sa_mask
    /// together (signal() passes 0, 0).</summary>
    public static void SetAction(int pid, int sig, long handler, int flags, int mask)
    {
        int i = SlotIndex(pid, sig);
        Handler[i] = handler;
        Flags[i] = flags & SA_ALL;
        HandlerMask[i] = mask & ALL_MASK & ~UNBLOCKABLE;
        LalSet[i] = 0;
        LalFlags[i] = 0;
        LalRestorer[i] = 0;
    }

    /// <summary>Mark sig's action (just set with SetAction) as a LAL
    /// one: Linux sa_flags + sa_restorer, kept for oldact.</summary>
    public static void SetLal(int pid, int sig, long linuxFlags, long restorer)
    {
        int i = SlotIndex(pid, sig);
        LalSet[i] = 1;
        LalFlags[i] = linuxFlags;
        LalRestorer[i] = restorer;
    }

    public static int IsLal(int pid, int sig)
    {
        return LalSet[SlotIndex(pid, sig)];
    }

    public static long GetLalFlags(int pid, int sig)
    {
        return LalFlags[SlotIndex(pid, sig)];
    }

    public static long GetLalRestorer(int pid, int sig)
    {
        return LalRestorer[SlotIndex(pid, sig)];
    }

    public static void SetHandler(int pid, int sig, int handler)
    {
        Handler[SlotIndex(pid, sig)] = handler;
    }

    /// <summary>1 if pid's process has a real handler installed through the
    /// native API (SYS_SIGNAL / SIGACTION / SIGACTION_EX): its frames go to the
    /// one fixed signal stack page of the address space (PushFrame), so such a
    /// process has no second thread (Process.NativeRefused, CloneThread).</summary>
    public static int HasNativeHandler(int pid)
    {
        int sig = 1;
        while (sig < MAX_SIGNALS)
        {
            if (HasRealHandler(pid, sig) != 0 && IsLal(pid, sig) == 0)
                return 1;
            sig = sig + 1;
        }
        return 0;
    }

    public static int HasRealHandler(int pid, int sig)
    {
        long h = GetHandler(pid, sig);
        if (h == SIG_DFL || h == SIG_IGN)
            return 0;
        return 1;
    }

    public static int GetBlocked(int pid)
    {
        return Blocked[pid];
    }

    /// <summary>Set the mask; SIGKILL is silently kept unblocked (POSIX).</summary>
    public static void SetBlocked(int pid, int mask)
    {
        Blocked[pid] = mask & ALL_MASK & ~UNBLOCKABLE;
    }

    public static void MarkPending(int pid, int sig)
    {
        // the first sending stays (a standard signal does not queue - Linux)
        if ((Pending[pid] & (1 << sig)) == 0)
        {
            int i = InfoIndex(pid, sig);
            InfoCode[i] = nextCode;
            InfoPid[i] = nextPid;
            InfoUid[i] = nextUid;
            InfoStatus[i] = nextStatus;
        }
        Pending[pid] = Pending[pid] | (1 << sig);
        NextInfo(SI_KERNEL, 0, 0, 0);
        SMP.Kick(pid);                              // running on another CPU: it acts at once
    }

    // ---- siginfo of a pending signal (a LAL handler's siginfo_t) ----
    // Linux si_code values: SI_USER kill(), SI_TKILL tkill/tgkill, SI_KERNEL
    // raised by the kernel itself (SIGPIPE, job control), CLD_* for SIGCHLD.
    public const int SI_USER = 0, SI_KERNEL = 0x80, SI_TKILL = -6;
    public const int CLD_EXITED = 1, CLD_KILLED = 2, CLD_STOPPED = 5, CLD_CONTINUED = 6;
    private static int[] InfoCode;   // [pid * MAX_SIGNALS + sig]
    private static int[] InfoPid;
    private static int[] InfoUid;
    private static int[] InfoStatus;
    private static int nextCode = SI_KERNEL, nextPid, nextUid, nextStatus;

    /// <summary>Who sends the next signal (consumed by the next MarkPending;
    /// a send that does not go pending - default action, ignored - drops it).</summary>
    public static void NextInfo(int code, int senderPid, int uid, int status)
    {
        nextCode = code;
        nextPid = Process.UserPidOfSlot(senderPid);   // si_pid: the sender's Pid (callers pass its slot)
        nextUid = uid;
        nextStatus = status;
    }

    public static int GetInfoCode(int pid, int sig) { return InfoCode[InfoIndex(pid, sig)]; }
    public static int GetInfoPid(int pid, int sig) { return InfoPid[InfoIndex(pid, sig)]; }
    public static int GetInfoUid(int pid, int sig) { return InfoUid[InfoIndex(pid, sig)]; }
    public static int GetInfoStatus(int pid, int sig) { return InfoStatus[InfoIndex(pid, sig)]; }

    /// <summary>What pid sees pending: its own (thread-directed) signals and
    /// its process's shared ones (rt_sigpending reports both, as Linux).</summary>
    public static int GetPendingMask(int pid)
    {
        return Pending[pid] | Shared[Process.MmOf(pid)];
    }

    /// <summary>Cancel sig for pid: its own and its process's shared copy.</summary>
    public static void ClearPending(int pid, int sig)
    {
        Pending[pid] = Pending[pid] & (~(1 << sig));
        int l = Process.MmOf(pid);
        Shared[l] = Shared[l] & (~(1 << sig));
    }

    /// <summary>pid takes sig to deliver it: its own pending first, else the
    /// process's shared one, whose siginfo becomes pid's.</summary>
    public static void TakePending(int pid, int sig)
    {
        if ((Pending[pid] & (1 << sig)) != 0)
        {
            Pending[pid] = Pending[pid] & (~(1 << sig));
            return;
        }
        int l = Process.MmOf(pid);
        if ((Shared[l] & (1 << sig)) == 0)
            return;
        Shared[l] = Shared[l] & (~(1 << sig));
        int s = l * MAX_SIGNALS + sig;
        int i = InfoIndex(pid, sig);
        InfoCode[i] = SharedCode[s];
        InfoPid[i] = SharedPid[s];
        InfoUid[i] = SharedUid[s];
        InfoStatus[i] = SharedStatus[s];
    }

    /// <summary>A process-directed signal every thread of leader's group
    /// blocks: pending for the process (the first sending's siginfo stays).</summary>
    public static void MarkShared(int leader, int sig)
    {
        if ((Shared[leader] & (1 << sig)) == 0)
        {
            int s = leader * MAX_SIGNALS + sig;
            SharedCode[s] = nextCode;
            SharedPid[s] = nextPid;
            SharedUid[s] = nextUid;
            SharedStatus[s] = nextStatus;
        }
        Shared[leader] = Shared[leader] | (1 << sig);
        NextInfo(SI_KERNEL, 0, 0, 0);
    }

    /// <summary>A signal raised from the timer interrupt (SIGALRM): pending
    /// with SI_KERNEL info, own (thread 1) or shared (thread 0), without
    /// consuming the next-sender info a kill() it interrupted has set.</summary>
    public static void MarkPendingFromIrq(int pid, int sig, int own)
    {
        int code = nextCode, spid = nextPid, uid = nextUid, status = nextStatus;
        NextInfo(SI_KERNEL, 0, 0, 0);
        if (own != 0)
            MarkPending(pid, sig);
        else
            MarkShared(pid, sig);
        NextInfo(code, spid, uid, status);
    }

    /// <summary>Pending signals not blocked right now (own or shared).</summary>
    public static int Deliverable(int pid)
    {
        return GetPendingMask(pid) & ~Blocked[pid];
    }

    public static int IsBlocked(int pid, int sig)
    {
        if (sig == SIGKILL || sig == SIGSTOP)
            return 0;
        return (Blocked[pid] >> sig) & 1;
    }

    public static int IsSuspended(int pid)
    {
        return Suspended[pid];
    }

    public static int GetSuspendMask(int pid)
    {
        return SuspendMask[pid];
    }

    public static void BeginSuspend(int pid, int oldMask)
    {
        SuspendMask[pid] = oldMask;
        Suspended[pid] = 1;
    }

    public static void EndSuspend(int pid)
    {
        Suspended[pid] = 0;
    }

    /// <summary>fork(): the child inherits dispositions, flags, sa_masks and
    /// the signal mask; its pending set starts empty (POSIX).</summary>
    public static void CopyForFork(int parentPid, int childPid)
    {
        int i = 0;
        while (i < MAX_SIGNALS)
        {
            Handler[SlotIndex(childPid, i)] = Handler[SlotIndex(parentPid, i)];
            Flags[SlotIndex(childPid, i)] = Flags[SlotIndex(parentPid, i)];
            HandlerMask[SlotIndex(childPid, i)] = HandlerMask[SlotIndex(parentPid, i)];
            LalSet[SlotIndex(childPid, i)] = LalSet[SlotIndex(parentPid, i)];
            LalFlags[SlotIndex(childPid, i)] = LalFlags[SlotIndex(parentPid, i)];
            LalRestorer[SlotIndex(childPid, i)] = LalRestorer[SlotIndex(parentPid, i)];
            i = i + 1;
        }
        Blocked[childPid] = Blocked[parentPid];
        Shared[childPid] = 0;
        Pending[childPid] = 0;
        Suspended[childPid] = 0;
        SuspendMask[childPid] = 0;
    }

    /// <summary>1 iff child's signal state is parent's as fork defines it
    /// (Process.VerifyForkClone).</summary>
    public static int SameAfterFork(int parentPid, int childPid)
    {
        int i = 0;
        while (i < MAX_SIGNALS)
        {
            if (Handler[SlotIndex(childPid, i)] != Handler[SlotIndex(parentPid, i)])
                return 0;
            if (Flags[SlotIndex(childPid, i)] != Flags[SlotIndex(parentPid, i)])
                return 0;
            if (HandlerMask[SlotIndex(childPid, i)] != HandlerMask[SlotIndex(parentPid, i)])
                return 0;
            if (LalSet[SlotIndex(childPid, i)] != LalSet[SlotIndex(parentPid, i)])
                return 0;
            i = i + 1;
        }
        if (Blocked[childPid] != Blocked[parentPid])
            return 0;
        if (Pending[childPid] != 0 || Suspended[childPid] != 0 || Shared[childPid] != 0)
            return 0;
        return 1;
    }

    /// <summary>exec(): caught signals back to SIG_DFL, ignored stay
    /// ignored; mask and pending are kept (POSIX).</summary>
    public static void ResetForExec(int pid)
    {
        int i = 0;
        while (i < MAX_SIGNALS)
        {
            int s = SlotIndex(pid, i);
            if (Handler[s] != SIG_IGN)
                Handler[s] = SIG_DFL;
            Flags[s] = 0;
            HandlerMask[s] = 0;
            LalSet[s] = 0;
            LalFlags[s] = 0;
            LalRestorer[s] = 0;
            i = i + 1;
        }
        Suspended[pid] = 0;
    }

    /// <summary>A fresh process slot (create / reap): everything default.</summary>
    public static void ResetAllForProcess(int pid)
    {
        Blocked[pid] = 0;
        Pending[pid] = 0;
        Shared[pid] = 0;
        Suspended[pid] = 0;
        SuspendMask[pid] = 0;
        int i = 0;
        while (i < MAX_SIGNALS)
        {
            int s = SlotIndex(pid, i);
            Handler[s] = SIG_DFL;
            Flags[s] = 0;
            HandlerMask[s] = 0;
            LalSet[s] = 0;
            LalFlags[s] = 0;
            LalRestorer[s] = 0;
            i = i + 1;
        }
    }
}
