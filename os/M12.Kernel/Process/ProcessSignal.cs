using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

public static partial class Process
{
    // ---- POSIX signals: sending, masking, delivery, return ----
    //
    // Life of a signal (state in Signal.cs):
    //   send (kill / SIGPIPE / SIGCHLD): SIGKILL kills now. Ignored (SIG_IGN,
    //     or SIG_DFL with an "ignore" default like SIGCHLD) is discarded.
    //     Blocked: pending, nothing else. Otherwise SIG_DFL (terminate)
    //     kills now; a handler makes it pending and interrupts a blocking
    //     syscall (EINTR, or restarted later - SA_RESTART).
    //   delivery (DeliverPending): when the process is about to return to
    //     user mode - at SwitchTo, at the end of every syscall, after
    //     sigreturn. The lowest pending unblocked signal is taken: SIG_DFL
    //     terminate kills, ignore discards, a handler gets a FRAME on the
    //     signal stack and the context is redirected into it.
    //   handler frame (FRAME_SIZE bytes, 16-byte aligned as after a call):
    //       +0    return address = the sigreturn trampoline
    //       +8    the interrupted context (CTX_SIZE bytes, CTX_* layout)
    //       +152  the signal mask to restore
    //       +156  the signal number
    //       +160  FRAME_MAGIC (8 bytes)
    //       +168  the interrupted FPU/SSE state (FXSAVE64 image, FPU_AREA bytes):
    //             a handler that uses float / double cannot corrupt the code
    //             it interrupted; sigreturn restores it (MXCSR masked to what
    //             the CPU accepts - FXRSTOR would #GP in the kernel otherwise)
    //     A handler running on the signal stack that is interrupted again
    //     gets the next frame below its own stack pointer: handlers nest,
    //     each sigreturn unwinds exactly one frame. No room left: SIGSEGV.
    //   while the handler runs, blocked = old | sa_mask | the signal itself
    //     (unless SA_NODEFER); SA_RESETHAND resets the disposition first.
    //   sigreturn: the frame is read back from user memory, checked
    //     (magic, RIP/RSP in the user windows) and sanitised (RFLAGS keeps
    //     only the arithmetic flags + DF - also enforced by ProcessIretq),
    //     the context and mask are restored, and the next pending signal
    //     (if now unblocked) is delivered before returning.
    //   SA_RESTART: a blocking syscall interrupted by the signal is
    //     re-issued after the handler (RIP back over `int 0x80`, RAX = its
    //     number) instead of returning EINTR. sleep and sigsuspend always
    //     return EINTR, as in POSIX.

    private const int FRAME_CTX = 8;
    private const int FRAME_MASK = FRAME_CTX + M12.Abi.ProcessContext.CTX_SIZE;
    private const int FRAME_SIG = FRAME_MASK + 4;
    private const int FRAME_MAGIC_OFF = FRAME_SIG + 4;
    private const int FRAME_FPU = FRAME_MAGIC_OFF + 8;
    private const int FPU_AREA = M12.Abi.ProcessContext.FPU_AREA;
    // siginfo_t (128 bytes; Linux layout: si_signo, si_errno, si_code) for
    // a LAL handler's second argument (SA_SIGINFO)
    private const int FRAME_SIGINFO = FRAME_FPU + FPU_AREA;
    private const int SIGINFO_SIZE = 128;
    private const int FRAME_SIZE = FRAME_SIGINFO + SIGINFO_SIZE;
    private const int FRAME_MAGIC = 0x51F4A3E7;
    private const int CTX_RIP = M12.Abi.ProcessContext.CTX_RIP;
    private const int CTX_RSP = M12.Abi.ProcessContext.CTX_RSP;
    private const int CTX_RFLAGS = M12.Abi.ProcessContext.CTX_RFLAGS;
    private const int CTX_RAX = M12.Abi.ProcessContext.CTX_RAX;
    private const int CTX_SIZE = M12.Abi.ProcessContext.CTX_SIZE;
    private const int USER_FLAGS = 0x0CD5;   // CF PF AF ZF SF DF OF

    private static long sigScratch;          // one kernel frame for building / reading frames
    private static int signalBugs;           // refused malformed sigreturn frames etc. (diagnostic)

    private static long SigScratch()
    {
        if (sigScratch == 0)
            sigScratch = Memory.AllocFrame();
        return sigScratch;
    }

    // (the tables are fields of the control block now: -1 is set in NewBlock)
    private static void EnsureSyscallTables()
    {
    }

    /// <summary>Syscall entry (Syscall.Handle): remember which syscall pid
    /// is in, for SA_RESTART.</summary>
    public static void NoteSyscall(int pid, int number)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        EnsureSyscallTables();
        Table[pid].CurrentSyscall = number;
        // Not one of the LAL's own (Native sets LalPost first): this call came
        // through int 0x80 / 0x81. A restart of it re-issues its own number:
        // LalLast stayed 1 after a native program's first `syscall`, and its
        // fork that had to wait for a pending exit ran the native call with
        // the last Linux number instead - the parent got that call's result,
        // 0 for example, and went on as the child (`test lal` 140)
        if (Table[pid].LalPost == LP_NONE)
            Table[pid].LalLast = 0;
    }

    /// <summary>
    /// Syscall exit (Syscall.Handle): a signal that became deliverable
    /// during the syscall (kill of self, sigprocmask unblocking a pending
    /// one, sigsuspend ...) is delivered before the process sees the
    /// result - the result goes into the saved context, the frame is built
    /// over it, and the process resumes in the handler. Otherwise returns r.
    /// </summary>
    public static long AfterSyscall(long r)
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return r;
        EnsureSyscallTables();
        Table[pid].CurrentSyscall = -1;
        if (Signal.Deliverable(pid) == 0 && Signal.IsSuspended(pid) == 0 && Table[pid].Held == 0)
            return r;
        if (r != (int)r && Table[pid].LalPost == LP_NONE)
            Memory.WriteU64(ContextAddr(pid) + M12.Abi.ProcessContext.CTX_RAX, r);   // a 64-bit result (step 4.1)
        else
            LalSetReturn(pid, (int)r);     // a LAL call: its Linux result shape
        DeliverPending(pid);
        ProcessIretq(pid);
        return r; // unreachable
    }

    /// <summary>InterruptWait: pid's blocking syscall ends with EINTR
    /// because of a signal - remembered so SA_RESTART can re-issue it.</summary>
    private static void NoteInterrupted(int pid)
    {
        EnsureSyscallTables();
        Table[pid].InterruptedSyscall = Table[pid].CurrentSyscall;
    }

    // A forwarded (VFS) syscall: the dispatcher has returned from it long
    // before the server answers, so its number comes from the forward.
    private static void NoteInterruptedAs(int pid, int number)
    {
        EnsureSyscallTables();
        Table[pid].InterruptedSyscall = number;
    }

    private static int DeliverSignal(int pid, int sig)
    {
        int self = GetCurrentId();
        if (sig == Signal.SIGKILL)
            return KillWithSignal(pid, self, sig);
        long handler = Signal.GetHandler(pid, sig);
        // Job control. SIGCONT always resumes a stopped process (even when
        // caught or ignored) and cancels a pending stop; a stop signal
        // cancels a pending SIGCONT and stops the process the next time it
        // would return to user mode (DeliverPending -> StopSelf).
        if (sig == Signal.SIGCONT)
        {
            Signal.ClearPending(pid, Signal.SIGSTOP);
            Signal.ClearPending(pid, Signal.SIGTSTP);
            ContinueProcess(pid);
            if (Signal.HasRealHandler(pid, sig) == 0)
                return 0;
        }
        if (Signal.IsStopSignal(sig) != 0 && (sig == Signal.SIGSTOP || handler == Signal.SIG_DFL))
        {
            Signal.ClearPending(pid, Signal.SIGCONT);
            Signal.MarkPending(pid, sig);
            if (Signal.IsBlocked(pid, sig) != 0)
                return 0;                       // thread-directed and blocked: stays pending
            StopMember(pid, sig);
            return 0;
        }
        if (handler == Signal.SIG_IGN)
            return 0;
        if (handler == Signal.SIG_DFL && Signal.DefaultActionIsTerminate(sig) == 0)
            return 0;
        if (Signal.IsBlocked(pid, sig) != 0)
        {
            Signal.MarkPending(pid, sig);
            return 0;
        }
        if (handler == Signal.SIG_DFL)
            return KillWithSignal(pid, self, sig);
        RaiseSignal(pid, sig);
        return 0;
    }

    /// <summary>pid is to stop for sig (a stop it accepted, or its part of a
    /// group stop): an unblockable stop pending (SIGSTOP, so its own mask
    /// cannot hold it back - a group stop's carrier; sig itself when it took
    /// sig); blocked in a wait: stopped there now.</summary>
    private static void StopMember(int pid, int sig)
    {
        Signal.ClearPending(pid, Signal.SIGCONT);
        if (Signal.IsBlocked(pid, sig) != 0 || (Signal.GetPendingMask(pid) & (1 << sig)) == 0)
            Signal.MarkPending(pid, Signal.SIGSTOP);
        // Blocked in a wait (a terminal read at the VFS server, a pipe, a
        // sleep): it is stopped from now on (NoteStopped: reported - alone,
        // or once its whole group is stopped) but stays in that wait;
        // nothing is interrupted, so nothing has to be restarted. If the
        // wait ends while it is still stopped, it stops there (StopSelf);
        // SIGCONT first, and it simply goes on waiting. Running / ready: it
        // stops the next time it would return to user mode.
        if (Table[pid].State == STATE_BLOCKED && Table[pid].WaitReason != WAITREASON_STOPPED
            && Table[pid].StopState == 0)
        {
            Table[pid].StopState = 1;
            Table[pid].StopSig = sig;
            NoteStopped(pid, sig);
        }
    }

    private static int KillWithSignal(int pid, int self, int sig)
    {
        // a fatal signal ends the whole thread group - the caller's own
        // group included the caller (Thread.cs)
        if (pid == self || (self >= 0 && MmOf(pid) == MmOf(self)))
        {
            ExitCurrentWith(128 + sig);
            return 0; // unreachable - ExitCurrentWith never returns
        }
        if (KillOneWith(pid, 128 + sig) != 0)
            return -1;
        return 0;
    }

    private static void RaiseSignal(int pid, int sig)
    {
        Signal.MarkPending(pid, sig);
        if (Table[pid].State == STATE_BLOCKED)
            InterruptWait(pid);
    }

    public static int SendSignal(int pid, int sig)
    {
        int self = GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        // kill(-pgid, sig): the whole group (ProcessGroup.cs).
        if (pid < -1)
            return SignalGroup(-pid, sig, 1);
        if (pid < 0 || pid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        if (Signal.IsValidSignal(sig) == 0)
            return Capability.Fail(Capability.EINVAL);
        if (pid != self && MmOf(pid) != MmOf(self) && Table[pid].Parent != self && Capability.Has(self, Capability.CAP_KILL) == 0)
            return Capability.Fail(Capability.EPERM);

        int st = Table[pid].State;
        if (st == STATE_EMPTY || st == STATE_DEAD)
            return Capability.Fail(Capability.EINVAL);
        if (pid == INIT_PID && SignalTerminates(pid, sig) != 0)
            return Capability.Fail(Capability.EPERM);

        // siginfo for a LAL handler: who sent it, by kill() (SI_USER) or
        // tkill/tgkill (SI_TKILL - LinuxKill sets sendCode around the call)
        // tkill / tgkill: that very thread; kill(): the process the pid is in,
        // delivered to a thread that does not block it (Thread.cs)
        int threadDirected = 0;
        if (sendCode == Signal.SI_TKILL)
            threadDirected = 1;
        Signal.NextInfo(sendCode, self, Capability.GetUid(self), 0);
        sendCode = Signal.SI_USER;
        int r;
        if (threadDirected != 0)
            r = DeliverSignal(pid, sig);
        else
            r = DeliverProcessSignal(pid, sig);
        Signal.NextInfo(Signal.SI_KERNEL, 0, 0, 0);
        return r;
    }

    private static int sendCode = Signal.SI_USER;

    /// <summary>1 iff delivering sig to pid now would end the process (its
    /// action is terminate and it is not blocked).</summary>
    public static int SignalTerminates(int pid, int sig)
    {
        if (sig == Signal.SIGKILL)
            return 1;
        if (Signal.GetHandler(pid, sig) != Signal.SIG_DFL)
            return 0;
        if (Signal.DefaultActionIsTerminate(sig) == 0)
            return 0;
        if (Signal.IsBlocked(pid, sig) != 0)
            return 0;
        return 1;
    }

    // Kernel-internal raise (SIGPIPE, SIGCHLD) - same rules as kill(),
    // no permission check; init is never killed this way.
    public static void DeliverSignalInternal(int pid, int sig)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        int st = Table[pid].State;
        if (st == STATE_EMPTY || st == STATE_DEAD)
            return;
        if (pid == INIT_PID && SignalTerminates(pid, sig) != 0)
            return;
        DeliverSignal(pid, sig);
    }

    // ---- signal() / sigaction() ----

    public static int SysSignal(int sig, int handler)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        if (Signal.IsValidSignal(sig) == 0)
            return Capability.Fail(Capability.EINVAL);
        int bad = CheckHandler(pid, sig, handler);
        if (bad == 0)
            bad = NativeRefused(pid, handler);
        if (bad != 0)
            return Capability.Fail(bad);
        int old = (int)Signal.GetHandler(pid, sig);   // a native handler: in the image, below 1 GB
        Signal.SetAction(pid, sig, handler, 0, 0);
        DiscardIfIgnored(pid, sig);
        return old;
    }

    // A native handler's frame goes to the address space's one signal stack
    // page (PushFrame, VMA.SignalStackPage) - threads share it: two threads
    // in handlers would write their frames over each other. So a native
    // handler is refused while the process has more than one thread, and a
    // thread while it has one (CloneThread). LAL handlers (rt_sigaction)
    // use each thread's own stack or sigaltstack: not limited.
    private static int NativeRefused(int pid, int handler)
    {
        if (handler == Signal.SIG_DFL || handler == Signal.SIG_IGN)
            return 0;
        if (GroupSizeOf(MmOf(pid)) > 1)
            return M12.Abi.SyscallABI.EOPNOTSUPP;
        return 0;
    }

    private static int CheckHandler(int pid, int sig, long handler)
    {
        if (handler == Signal.SIG_DFL || handler == Signal.SIG_IGN)
        {
            if ((sig == Signal.SIGKILL || sig == Signal.SIGSTOP) && handler == Signal.SIG_IGN)
                return Capability.EINVAL;
            return 0;
        }
        if (Signal.CanInstallHandler(sig) == 0)
            return Capability.EINVAL;
        if (VMA.SignalPagesReady(MemOf(pid)) == 0)
            return Capability.ENOMEM;      // no trampoline / signal stack (VMA.ReserveSignalPages)
        if (UserAccess.IsValidUserCodePtrIn(Table[pid].Cr3, handler) == 0)
            return Capability.EFAULT;
        return 0;
    }

    // POSIX: setting a pending signal's action to ignore discards it.
    private static void DiscardIfIgnored(int pid, int sig)
    {
        long h = Signal.GetHandler(pid, sig);
        if (h == Signal.SIG_IGN || (h == Signal.SIG_DFL && Signal.DefaultActionIsTerminate(sig) == 0))
            Signal.ClearPending(pid, sig);
    }

    /// <summary>Old sigaction: act/oldact are a 4-byte handler only.</summary>
    public static int SysSigAction(int sig, long actPtr, long oldActPtr)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        if (Signal.IsValidSignal(sig) == 0)
            return Capability.Fail(Capability.EINVAL);
        if (actPtr != 0 && UserAccess.IsValidUserBuffer(actPtr, 4) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (oldActPtr != 0 && UserAccess.IsValidUserBufferForWrite(oldActPtr, 4) == 0)
            return Capability.Fail(Capability.EFAULT);

        int handler = 0;
        if (actPtr != 0)
        {
            long hv = UserCopy.ReadU32FromUserOrFault(actPtr);
            if (hv < 0)
                return Capability.Fail(Capability.EFAULT);
            handler = (int)hv;
            int bad = CheckHandler(pid, sig, handler);
            if (bad == 0)
                bad = NativeRefused(pid, handler);
            if (bad != 0)
                return Capability.Fail(bad);
        }

        int old = (int)Signal.GetHandler(pid, sig);   // the old 4-byte call: a native handler
        if (oldActPtr != 0 && UserCopy.WriteU32ToUser(oldActPtr, old) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        if (actPtr != 0)
        {
            Signal.SetAction(pid, sig, handler, 0, 0);
            DiscardIfIgnored(pid, sig);
        }
        return 0;
    }

    /// <summary>
    /// SYS_SIGACTION_EX: act/oldact are { int handler; int flags; int mask }
    /// (12 bytes): flags = SA_RESTART | SA_NODEFER | SA_RESETHAND, mask =
    /// sa_mask. Either pointer may be NULL.
    /// </summary>
    public static int SysSigActionEx(int sig, long actPtr, long oldActPtr)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        if (Signal.IsValidSignal(sig) == 0)
            return Capability.Fail(Capability.EINVAL);
        long s = SigScratch();
        if (s == 0)
            return Capability.Fail(Capability.ENOMEM);
        if (actPtr != 0 && UserCopy.CopyFromUser(s, actPtr, 12) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        int handler = Memory.ReadU32(s);
        int flags = Memory.ReadU32(s + 4);
        int mask = Memory.ReadU32(s + 8);
        if (actPtr != 0)
        {
            if ((flags & ~Signal.SA_ALL) != 0)
                return Capability.Fail(Capability.EINVAL);
            int bad = CheckHandler(pid, sig, handler);
            if (bad == 0)
                bad = NativeRefused(pid, handler);
            if (bad != 0)
                return Capability.Fail(bad);
        }
        if (oldActPtr != 0)
        {
            Memory.WriteU32(s + 16, (int)Signal.GetHandler(pid, sig));
            Memory.WriteU32(s + 20, Signal.GetFlags(pid, sig));
            Memory.WriteU32(s + 24, Signal.GetHandlerMask(pid, sig));
            if (UserCopy.CopyToUser(oldActPtr, s + 16, 12) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
        }
        if (actPtr != 0)
        {
            Signal.SetAction(pid, sig, handler, flags, mask);
            DiscardIfIgnored(pid, sig);
        }
        return 0;
    }

    // ---- the signal mask ----

    /// <summary>sigprocmask(how, set, oldset): SIG_BLOCK / SIG_UNBLOCK /
    /// SIG_SETMASK with *set; set NULL = only read. SIGKILL stays
    /// unblockable. A pending signal that becomes unblocked is delivered
    /// before this call returns (Syscall.Handle -> AfterSyscall).</summary>
    public static int SysSigProcMask(int how, long setPtr, long oldPtr)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        long s = SigScratch();
        if (s == 0)
            return Capability.Fail(Capability.ENOMEM);
        int set = 0;
        if (setPtr != 0)
        {
            if (how != M12.Abi.SyscallABI.SIG_BLOCK && how != M12.Abi.SyscallABI.SIG_UNBLOCK
                && how != M12.Abi.SyscallABI.SIG_SETMASK)
                return Capability.Fail(Capability.EINVAL);
            if (UserCopy.CopyFromUser(s, setPtr, 4) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            set = Memory.ReadU32(s);
        }
        int old = Signal.GetBlocked(pid);
        if (oldPtr != 0 && UserCopy.WriteU32ToUser(oldPtr, old) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        if (setPtr != 0)
        {
            if (how == M12.Abi.SyscallABI.SIG_BLOCK)
                Signal.SetBlocked(pid, old | set);
            else if (how == M12.Abi.SyscallABI.SIG_UNBLOCK)
                Signal.SetBlocked(pid, old & ~set);
            else
                Signal.SetBlocked(pid, set);
        }
        return 0;
    }

    /// <summary>sigpending(set): the signals pending while blocked.</summary>
    public static int SysSigPending(long setPtr)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        int p = Signal.GetPendingMask(pid) & Signal.GetBlocked(pid);
        if (UserCopy.WriteU32ToUser(setPtr, p) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return 0;
    }

    /// <summary>
    /// sigsuspend(mask): atomically replace the mask with *mask and wait
    /// until a signal is delivered (a handler runs or the process dies);
    /// then the old mask is back and the call returns -1 / EINTR - always,
    /// as in POSIX. The old mask is what the handler frame restores.
    /// </summary>
    public static int SysSigSuspend(long maskPtr)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        long s = SigScratch();
        if (s == 0)
            return Capability.Fail(Capability.ENOMEM);
        if (UserCopy.CopyFromUser(s, maskPtr, 4) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        int old = Signal.GetBlocked(pid);
        Signal.BeginSuspend(pid, old);
        Signal.SetBlocked(pid, Memory.ReadU32(s));
        if (Signal.Deliverable(pid) != 0)
            return Capability.Fail(Capability.EINTR);   // delivered on the way out (AfterSyscall)
        BlockCurrent(WAITREASON_SIGSUSPEND, 0);   // InterruptWait sets the EINTR result
        SwitchToNext();
        return -1; // unreachable - resumed through SwitchTo
    }

    // ---- delivery ----

    /// <summary>
    /// Deliver what is deliverable to pid, about to return to user mode
    /// (pid's CR3 loaded, pid current): terminate / ignore / redirect into
    /// a handler. At most one handler frame per call. Returns 1 if the
    /// context was redirected into a handler. Ends a sigsuspend: if no
    /// handler ran, its old mask comes back here.
    /// </summary>
    private static int DeliverPending(int pid)
    {
        EnsureSyscallTables();
        if (Table[pid].Held != 0)
            HoldSelf(pid);                                // its program's GC marks (NativeThread.cs): not now
        int redirected = 0;
        while (redirected == 0)
        {
            int d = Signal.Deliverable(pid);
            if (d == 0)
                break;
            int sig = 1;
            while (sig < Signal.MAX_SIGNALS && ((d >> sig) & 1) == 0)
                sig = sig + 1;
            if (sig >= Signal.MAX_SIGNALS)
                break;
            Signal.TakePending(pid, sig);                 // its own, else its process's shared one
            long handler = Signal.GetHandler(pid, sig);
            if (Signal.IsStopSignal(sig) != 0 && (sig == Signal.SIGSTOP || handler == Signal.SIG_DFL))
                StopSelf(pid, sig);                       // returns only via SIGCONT's resume
            if (sig == Signal.SIGKILL || (handler == Signal.SIG_DFL && Signal.DefaultActionIsTerminate(sig) != 0))
                ExitCurrentWith(128 + sig);
            if (handler == Signal.SIG_DFL || handler == Signal.SIG_IGN)
                continue;
            if (UserAccess.IsValidUserCodePtrIn(Table[pid].Cr3, handler) == 0)
            {
                Signal.SetAction(pid, sig, Signal.SIG_DFL, 0, 0);
                ExitCurrentWith(128 + sig);
            }
            int pushed;
            if (Signal.IsLal(pid, sig) != 0)
                pushed = PushFrameLal(pid, sig, handler);    // Linux rt_sigframe (LalSignal.cs)
            else
                pushed = PushFrame(pid, sig, (int)handler);   // native: checked code in the image
            if (pushed == 0)
                ExitCurrentWith(128 + Signal.SIGSEGV);    // no room / unwritable signal stack
            redirected = 1;
        }
        Table[pid].InterruptedSyscall = -1;
        if (Signal.IsSuspended(pid) != 0)
        {
            if (redirected == 0)
                Signal.SetBlocked(pid, Signal.GetSuspendMask(pid));
            Signal.EndSuspend(pid);
        }
        return redirected;
    }

    // Build sig's frame on pid's signal stack and redirect the context.
    // 1 = done, 0 = no room / the stack cannot be written.
    private static int PushFrame(int pid, int sig, int handler)
    {
        long s = SigScratch();
        if (s == 0)
            return 0;
        long ctx = ContextAddr(pid);
        long rsp = Memory.ReadU64(ctx + CTX_RSP);   // whole: a stack above 4 GB never aliases the signal page
        int top = VMA.SignalStackTop;
        if (rsp > VMA.SignalStackPage && rsp <= VMA.SignalStackTop)
            top = (int)rsp;                         // nested: below the running handler
        int frame = ((top - FRAME_SIZE) & -16) - 8; // entry rsp: 8 mod 16, as after a call
        if (frame < VMA.SignalStackPage)
            return 0;

        // SA_RESTART: the blocking syscall the signal interrupted is
        // re-issued when the handler returns (RIP back over `int 0x80`,
        // RAX = the syscall number again) instead of returning EINTR.
        int flags = Signal.GetFlags(pid, sig);
        int restart = Table[pid].InterruptedSyscall;
        // (Never the combined RPC calls: their send already happened - a
        // restart would send it again. EINTR; the caller receives on.)
        if ((flags & Signal.SA_RESTART) != 0 && restart >= 0 && NoRestart(pid, restart) == 0)
        {
            Memory.WriteU64(ctx + CTX_RIP, Memory.ReadU64(ctx + CTX_RIP) - 2);
            Memory.WriteU64(ctx + CTX_RAX, (long)RestartNumber(pid, restart));
        }

        int lal = Signal.IsLal(pid, sig);        // before SA_RESETHAND clears it
        int oldMask = Signal.GetBlocked(pid);
        if (Signal.IsSuspended(pid) != 0)
            oldMask = Signal.GetSuspendMask(pid);

        Memory.WriteU64(s, (long)VMA.SignalTrampolineBase);
        int i = 0;
        while (i < CTX_SIZE)
        {
            Memory.WriteU64(s + FRAME_CTX + i, Memory.ReadU64(ctx + i));
            i = i + 8;
        }
        Memory.WriteU32(s + FRAME_MASK, oldMask);
        Memory.WriteU32(s + FRAME_SIG, sig);
        Memory.WriteU32(s + FRAME_MAGIC_OFF, FRAME_MAGIC);
        Memory.WriteU32(s + FRAME_MAGIC_OFF + 4, 0);
        FpuSync(pid);
        long fpu = FpuArea(pid);
        int f = 0;
        while (f < FPU_AREA)
        {
            Memory.WriteU64(s + FRAME_FPU + f, Memory.ReadU64(fpu + f));
            f = f + 8;
        }
        int si = 0;
        while (si < SIGINFO_SIZE)
        {
            Memory.WriteU64(s + FRAME_SIGINFO + si, 0);
            si = si + 8;
        }
        Memory.WriteU32(s + FRAME_SIGINFO, sig);          // si_signo (si_errno, si_code = SI_USER: 0)
        if (UserCopy.CopyToUser(frame, s, FRAME_SIZE) != UserCopy.OK)
            return 0;

        // while it runs: the current mask (in sigsuspend: its temporary one)
        // + sa_mask + the signal itself unless SA_NODEFER
        int newMask = Signal.GetBlocked(pid) | Signal.GetHandlerMask(pid, sig);
        if ((flags & Signal.SA_NODEFER) == 0)
            newMask = newMask | (1 << sig);
        Signal.SetBlocked(pid, newMask);
        if ((flags & Signal.SA_RESETHAND) != 0)
            Signal.SetAction(pid, sig, Signal.SIG_DFL, 0, 0);

        SetContextForSignal(pid, handler, frame, sig);
        if (lal != 0)
        {
            // a LAL handler (rt_sigaction): SysV arguments - handler(sig,
            // siginfo_t *, void *ucontext). No ucontext yet: NULL.
            Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RDI, sig);
            Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RSI, (long)(frame + FRAME_SIGINFO));
            Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RDX, 0);
            Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RAX, 0);
        }
        // The handler starts with DF clear (the calling convention).
        Memory.WriteU64(ctx + CTX_RFLAGS, Memory.ReadU64(ctx + CTX_RFLAGS) & ~0x400L);
        return 1;
    }

    /// <summary>
    /// sigreturn (the trampoline, right after a handler returned): the
    /// frame is at the user RSP (the handler's `ret` popped the return
    /// address). Restore its context and mask, deliver what that unblocks,
    /// resume. A frame that is not one (bad magic, RIP/RSP outside the user
    /// windows, unreadable) kills the process with SIGSEGV - it can only
    /// come from a corrupted stack or a forged sigreturn.
    /// </summary>
    public static int SigReturn()
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        EnsureSyscallTables();
        Table[pid].CurrentSyscall = -1;
        long s = SigScratch();
        long ctx = ContextAddr(pid);
        long rsp = Memory.ReadU64(ctx + CTX_RSP);
        if (s == 0 || UserCopy.CopyFromUser(s, rsp, FRAME_SIZE - FRAME_CTX) != UserCopy.OK)
            return BadFrame();
        if (Memory.ReadU32(s + FRAME_MAGIC_OFF - FRAME_CTX) != FRAME_MAGIC)
            return BadFrame();
        long rip = Memory.ReadU64(s + CTX_RIP);
        long ursp = Memory.ReadU64(s + CTX_RSP);
        // inside a user window (the high one too, step 4.5) - the windows, not 1 GB
        if (rip <= 0 || UserAccess.UserWindowEnd(rip) == 0)
            return BadFrame();
        if (ursp <= 0 || UserAccess.UserWindowEnd(ursp - 1) == 0)
            return BadFrame();
        int i = 0;
        while (i < CTX_SIZE)
        {
            Memory.WriteU64(ctx + i, Memory.ReadU64(s + i));
            i = i + 8;
        }
        long fl = Memory.ReadU64(ctx + CTX_RFLAGS);
        Memory.WriteU64(ctx + CTX_RFLAGS, (fl & USER_FLAGS) | 0x202);
        long fpu = FpuArea(pid);
        long fs = s + FRAME_FPU - FRAME_CTX;
        Memory.WriteU32(fs + 24, Memory.ReadU32(fs + 24) & FpuMxcsrMask());   // MXCSR
        int f = 0;
        while (f < FPU_AREA)
        {
            Memory.WriteU64(fpu + f, Memory.ReadU64(fs + f));
            f = f + 8;
        }
        FpuForget(pid);                   // reload the restored image at ProcessIretq
        Signal.SetBlocked(pid, Memory.ReadU32(s + FRAME_MASK - FRAME_CTX));
        DeliverPending(pid);
        ProcessIretq(pid);
        return 0; // unreachable - ProcessIretq never returns
    }

    private static int BadFrame()
    {
        signalBugs = signalBugs + 1;
        ExitCurrentWith(128 + Signal.SIGSEGV);
        return -1; // unreachable
    }

    /// <summary>Malformed sigreturn frames seen (each killed its process).</summary>
    public static int SignalFrameRejects()
    {
        return signalBugs;
    }

    /// <summary>
    /// Stop pid (current, about to return to user mode) for sig: a blocking
    /// syscall the stop interrupted is set up to be re-issued when it
    /// continues (as SA_RESTART does - a job stopped in a terminal read
    /// reads again after `fg`), the parent hears of it (waitpid WUNTRACED,
    /// SIGCHLD), and pid waits - BLOCKED, WAITREASON_STOPPED, on no queue -
    /// until SIGCONT (ContinueProcess) or SIGKILL. Never returns: resumed
    /// through SwitchTo, which delivers whatever is still pending.
    /// </summary>
    private static void StopSelf(int pid, int sig)
    {
        int restart = Table[pid].InterruptedSyscall;
        if (restart >= 0 && restart != M12.Abi.SyscallABI.SYS_SLEEP && restart != M12.Abi.SyscallABI.SYS_SIGSUSPEND)
        {
            long ctx = ContextAddr(pid);
            Memory.WriteU64(ctx + CTX_RIP, Memory.ReadU64(ctx + CTX_RIP) - 2);
            Memory.WriteU64(ctx + CTX_RAX, (long)RestartNumber(pid, restart));
        }
        Table[pid].InterruptedSyscall = -1;
        if (Signal.IsSuspended(pid) != 0)
        {
            Signal.SetBlocked(pid, Signal.GetSuspendMask(pid));
            Signal.EndSuspend(pid);
        }
        X64.Cli();
        int reported = Table[pid].StopState;      // 1: already reported while it was blocked
        Table[pid].StopState = 2;
        Table[pid].StopSig = sig;
        BlockCurrent(WAITREASON_STOPPED, sig);
        if (reported == 0)
            NoteStopped(pid, sig);
        SwitchToNext();
    }

    /// <summary>pid runs no user code any more - stopped where it was blocked,
    /// or in StopSelf. A process alone: reported to its parent now. A thread
    /// group: the stop is the group's, reported once - when EVERY live
    /// member is stopped (TryGroupStop). It was reported when the leader
    /// stopped: a parent woken by waitpid(WUNTRACED) could see the process
    /// stopped while other threads still ran user code. A stop that reaches
    /// one thread directly starts the group's.</summary>
    private static void NoteStopped(int pid, int sig)
    {
        int leader = MmOf(pid);
        if (GroupSizeOf(leader) <= 1 && IsThread(pid) == 0)
        {
            Table[pid].StopUnreported = 1;
            ReportStop(pid);
            return;
        }
        if (Table[leader].GroupStopSig == 0)
            BeginGroupStop(leader, sig);         // every member stops, its mask or not; then the count below
        TryGroupStop(leader);
    }

    /// <summary>The group stop of leader's process completes once every live
    /// member is stopped: StopState 1 (blocked, stopped in its wait) or 2
    /// (in StopSelf). Then, and only then, one report: the leader's
    /// StopUnreported (what a later waitpid finds) and ReportStop (a waiting
    /// parent, SIGCHLD). Called whenever a member stops, exits or is made.</summary>
    private static void TryGroupStop(int leader)
    {
        if (Table == null || leader < 0 || leader >= SlotCap)
            return;
        int sig = Table[leader].GroupStopSig;
        if (sig == 0)
            return;
        int t = 1;
        while (t < SlotCap)
        {
            if ((t == leader || Table[t].ThreadLeader == leader + 1)
                && Table[t].State != STATE_EMPTY && Table[t].State != STATE_DEAD && Table[t].StopState == 0)
                return;                          // one still runs: not yet
            t = t + 1;
        }
        Table[leader].GroupStopSig = 0;
        groupStops = groupStops + 1;
        Table[leader].StopSig = sig;
        Table[leader].StopUnreported = 1;
        ReportStop(leader);
    }

    private static int groupStops;               // group stops completed (diagnostics)

    /// <summary>SIGCONT: a stopped pid runs (or goes on waiting) again.</summary>
    private static void ContinueProcess(int pid)
    {
        int flags = X64.SaveFlagsAndCli();
        int was = Table[pid].StopState;
        Table[pid].StopState = 0;
        Table[pid].StopUnreported = 0;
        if (was == 2 && Table[pid].State == STATE_BLOCKED && Table[pid].WaitReason == WAITREASON_STOPPED)
        {
            EnsureWakeTables();
            Table[pid].RetSet = 1;           // its result is already in its context (or rewound)
            Wake(pid);
        }
        X64.RestoreFlags(flags);
    }

    /// <summary>SwitchTo: deliver before resuming pid.</summary>
    private static void CheckPendingSignal(int pid)
    {
        DeliverPending(pid);
    }
}
