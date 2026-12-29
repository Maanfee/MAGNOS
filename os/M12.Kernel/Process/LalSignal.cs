namespace M12.Kernel;

/// <summary>
/// The Linux x86-64 signal ABI of the LAL (ProcessLal.cs): what
/// a handler installed with rt_sigaction sees and how it returns.
///
///   frame (struct rt_sigframe, on the interrupted stack below its 128-byte
///   red zone - or on the sigaltstack with SA_ONSTACK):
///       +0    pretcode: sa_restorer (SA_RESTORER, glibc's __restore_rt), else
///             the kernel's LAL trampoline (mov eax, 15; syscall)
///       +8    struct ucontext (304 bytes): uc_flags, uc_link, uc_stack (the
///             sigaltstack as it was), uc_mcontext (struct sigcontext: every
///             GPR, rip, eflags, cs/ss, oldmask, fpstate pointer), uc_sigmask
///       +312  siginfo_t (128 bytes): si_signo, si_errno, si_code (SI_USER,
///             SI_TKILL, SI_KERNEL, CLD_*), si_pid, si_uid, si_status
///   and below it, 64-byte aligned, the FXSAVE image fpstate points to. Entry:
///   rsp = frame (8 mod 16, as after a call), rdi = signal, rsi = &info,
///   rdx = &uc - glibc's ucontext_t has the same layout up to uc_sigmask.
///
///   rt_sigreturn: the handler's `ret` popped pretcode, so rsp = &uc. Every
///   register, the FPU state, the mask and the altstack come back FROM THE
///   FRAME - a handler that edits uc->uc_mcontext.gregs / uc_sigmask changes
///   what resumes (as on Linux). RIP/RSP outside the user windows: SIGSEGV.
///
/// Handlers installed natively (SYS_SIGACTION*) keep M12's own frame on the
/// kernel-reserved signal stack (ProcessSignal.cs).
/// </summary>
public static partial class Process
{
    private const int L_SS_ONSTACK = 1, L_SS_DISABLE = 2;
    private const int L_SS_AUTODISARM = -2147483647 - 1;   // 1u << 31
    private const int L_MINSIGSTKSZ = 2048;

    private const int RT_UC = 8;
    private const int RT_INFO = RT_UC + 304;
    private const int RT_SIZE = RT_INFO + 128;
    private const int UC_STACK = 16, UC_MCTX = 40, UC_SIGMASK = 296;
    private const int SC_CSGSFS = 144, SC_OLDMASK = 168, SC_FPSTATE = 184;

    // the sigaltstack of each process: size 0 = disabled
    // struct sigcontext slot i (0..17: r8..r15 rdi rsi rbp rbx rdx rax rcx rsp rip eflags) -> CTX offset
    private static int[] scToCtx;

    private static void LalSigEnsure()
    {
        if (scToCtx != null)
            return;
        scToCtx = new int[18];
        scToCtx[0] = M12.Abi.ProcessContext.CTX_R8;
        scToCtx[1] = M12.Abi.ProcessContext.CTX_R9;
        scToCtx[2] = M12.Abi.ProcessContext.CTX_R10;
        scToCtx[3] = M12.Abi.ProcessContext.CTX_R11;
        scToCtx[4] = M12.Abi.ProcessContext.CTX_R12;
        scToCtx[5] = M12.Abi.ProcessContext.CTX_R13;
        scToCtx[6] = M12.Abi.ProcessContext.CTX_R14;
        scToCtx[7] = M12.Abi.ProcessContext.CTX_R15;
        scToCtx[8] = M12.Abi.ProcessContext.CTX_RDI;
        scToCtx[9] = M12.Abi.ProcessContext.CTX_RSI;
        scToCtx[10] = M12.Abi.ProcessContext.CTX_RBP;
        scToCtx[11] = M12.Abi.ProcessContext.CTX_RBX;
        scToCtx[12] = M12.Abi.ProcessContext.CTX_RDX;
        scToCtx[13] = M12.Abi.ProcessContext.CTX_RAX;
        scToCtx[14] = M12.Abi.ProcessContext.CTX_RCX;
        scToCtx[15] = M12.Abi.ProcessContext.CTX_RSP;
        scToCtx[16] = M12.Abi.ProcessContext.CTX_RIP;
        scToCtx[17] = M12.Abi.ProcessContext.CTX_RFLAGS;
    }

    /// <summary>A fresh slot / execve: no alternate stack.</summary>
    private static void LalSigReset(int pid)
    {
        LalSigEnsure();
        Table[pid].AltSp = 0;
        Table[pid].AltSize = 0;
        Table[pid].AltFlags = 0;
    }

    /// <summary>fork: the child has the parent's alternate stack (POSIX).</summary>
    public static void LalOnFork(int parent, int child)
    {
        LalSigEnsure();
        SyscallReset(child);                   // nothing of the slot's last occupant, nor of the parent's call
        Table[child].AltSp = Table[parent].AltSp;
        Table[child].AltSize = Table[parent].AltSize;
        Table[child].AltFlags = Table[parent].AltFlags;
        if (Table != null)
            Table[child].LalClearTid = 0;
    }

    // sp is on pid's alternate stack (Linux on_sig_stack; never with SS_AUTODISARM)
    private static int OnAltStack(int pid, long sp)
    {
        if (Table[pid].AltSize == 0 || (Table[pid].AltFlags & L_SS_AUTODISARM) != 0)
            return 0;
        if (sp > Table[pid].AltSp && sp - Table[pid].AltSp <= Table[pid].AltSize)
            return 1;
        return 0;
    }

    // ss_flags as sigaltstack(NULL, &old) reports them at sp
    private static int AltFlagsAt(int pid, long sp)
    {
        if (Table[pid].AltSize == 0)
            return L_SS_DISABLE;
        int f = Table[pid].AltFlags;
        if (OnAltStack(pid, sp) != 0)
            f = f | L_SS_ONSTACK;
        return f;
    }

    /// <summary>sigaltstack(ss, old_ss), Linux's checks and order: the new
    /// one validated (EPERM while running on the current one, EINVAL bad
    /// flags, ENOMEM below MINSIGSTKSZ) before anything changes; old_ss is
    /// the setting before the call.</summary>
    private static long SigAltStack(int pid, long ssL, long oldL)
    {
        LalSigEnsure();
        long ssp = Ptr(ssL);
        long op = Ptr(oldL);
        if ((ssL != 0 && ssp < 0) || (oldL != 0 && op < 0))
            return Err(Capability.EFAULT);
        long ursp = Memory.ReadU64(ContextAddr(pid) + CTX_RSP);
        long oSp = Table[pid].AltSp;
        long oSize = Table[pid].AltSize;
        int oFlags = AltFlagsAt(pid, ursp);
        if (ssL != 0)
        {
            if (UserCopy.CanRead(ssp, 24) == 0)
                return Err(Capability.EFAULT);
            long nsp = UserCopy.ReadU64FromUser(ssp);
            int nflags = (int)UserCopy.ReadU64FromUser(ssp + 8);
            long nsize = UserCopy.ReadU64FromUser(ssp + 16);
            if (OnAltStack(pid, ursp) != 0)
                return Err(Capability.EPERM);
            int mode = nflags & ~L_SS_AUTODISARM;
            if (mode != 0 && mode != L_SS_DISABLE && mode != L_SS_ONSTACK)
                return Err(Capability.EINVAL);
            if (mode == L_SS_DISABLE)
            {
                Table[pid].AltSp = 0;
                Table[pid].AltSize = 0;
                Table[pid].AltFlags = 0;
            }
            else
            {
                if (nsize < L_MINSIGSTKSZ)
                    return Err(Capability.ENOMEM);
                Table[pid].AltSp = nsp;
                Table[pid].AltSize = nsize;
                Table[pid].AltFlags = nflags & L_SS_AUTODISARM;
            }
        }
        if (oldL != 0)
        {
            if (UserCopy.WriteU64ToUser(op, oSp) != UserCopy.OK
                || UserCopy.WriteU64ToUser(op + 8, (long)(uint)oFlags) != UserCopy.OK
                || UserCopy.WriteU64ToUser(op + 16, oSize) != UserCopy.OK)
                return Err(Capability.EFAULT);
        }
        return 0;
    }

    // SA_RESTART: the blocking syscall the signal interrupted is re-issued
    // when the handler returns (RIP back over the 2-byte instruction, RAX =
    // its number) instead of returning EINTR - never sleep / sigsuspend.
    private static void PrepareRestart(int pid, int flags)
    {
        int restart = Table[pid].InterruptedSyscall;
        if ((flags & Signal.SA_RESTART) != 0 && restart >= 0 && NoRestart(pid, restart) == 0)
        {
            long ctx = ContextAddr(pid);
            Memory.WriteU64(ctx + CTX_RIP, Memory.ReadU64(ctx + CTX_RIP) - 2);
            Memory.WriteU64(ctx + CTX_RAX, (long)RestartNumber(pid, restart));
        }
    }

    /// <summary>1 if an interrupted call is not re-issued even with
    /// SA_RESTART: sleep / sigsuspend, the combined RPC calls (their send
    /// already happened), and - a LAL call - poll, ppoll, select, pselect6
    /// (Linux: EINTR always). Those wait in a SYS_SLEEP, excluded already,
    /// but a signal during their readiness query (a forwarded SYS_FDOP)
    /// re-issued the whole call.</summary>
    private static int NoRestart(int pid, int restart)
    {
        if (restart == M12.Abi.SyscallABI.SYS_SLEEP || restart == M12.Abi.SyscallABI.SYS_SIGSUSPEND
            || restart == M12.Abi.SyscallABI.SYS_PORT_CALL || restart == M12.Abi.SyscallABI.SYS_PORT_REPLY_RECV)
            return 1;
        if (Table[pid].LalLast != 0)
        {
            int nr = Table[pid].LalNr;
            if (nr == NR_poll || nr == NR_ppoll || nr == NR_select || nr == NR_pselect6)
                return 1;
        }
        return 0;
    }

    // Build sig's Linux rt_sigframe and redirect pid into handler. 1 = done,
    // 0 = the stack cannot hold it (the caller kills with SIGSEGV, as Linux).
    private static int PushFrameLal(int pid, int sig, long handler)
    {
        long s = SigScratch();
        if (s == 0)
            return 0;
        LalSigEnsure();
        long ctx = ContextAddr(pid);
        int flags = Signal.GetFlags(pid, sig);
        long lflags = Signal.GetLalFlags(pid, sig);
        long restorer = Signal.GetLalRestorer(pid, sig);
        PrepareRestart(pid, flags);               // before the registers are saved

        long ursp = Memory.ReadU64(ctx + CTX_RSP);
        long ussp = Table[pid].AltSp;
        long ussize = Table[pid].AltSize;
        int usflags = AltFlagsAt(pid, ursp);
        long sp = ursp - 128;                     // the red zone stays untouched
        if ((lflags & L_SA_ONSTACK) != 0 && Table[pid].AltSize != 0 && OnAltStack(pid, ursp) == 0)
        {
            sp = Table[pid].AltSp + Table[pid].AltSize;
            if ((Table[pid].AltFlags & L_SS_AUTODISARM) != 0)
            {
                Table[pid].AltSp = 0;                   // until sigreturn restores it from uc_stack
                Table[pid].AltSize = 0;
                Table[pid].AltFlags = 0;
            }
        }
        long fpAt = (sp - FPU_AREA) & ~63L;
        long frame = ((fpAt - RT_SIZE) & ~15L) - 8;
        if (frame <= 0 || fpAt + FPU_AREA > AddressSpace.HighEnd)
            return 0;                             // a stack anywhere in the user windows (step 4.8)

        int oldMask = Signal.GetBlocked(pid);
        if (Signal.IsSuspended(pid) != 0)
            oldMask = Signal.GetSuspendMask(pid);

        int i = 0;
        while (i < RT_SIZE)
        {
            Memory.WriteU64(s + i, 0);
            i = i + 8;
        }
        long pret = (long)(VMA.SignalTrampolineBase + VMA.LalTrampolineOffset);
        if ((lflags & L_SA_RESTORER) != 0 && restorer != 0)
            pret = restorer;
        Memory.WriteU64(s, pret);
        long uc = s + RT_UC;
        Memory.WriteU64(uc + UC_STACK, ussp);
        Memory.WriteU32(uc + UC_STACK + 8, usflags);
        Memory.WriteU64(uc + UC_STACK + 16, ussize);
        long mc = uc + UC_MCTX;
        i = 0;
        while (i < 18)
        {
            Memory.WriteU64(mc + i * 8, Memory.ReadU64(ctx + scToCtx[i]));
            i = i + 1;
        }
        long cs = M12.Abi.ProcessContext.SEL_USER_CODE | 3;
        long ss = M12.Abi.ProcessContext.SEL_USER_DATA | 3;
        Memory.WriteU64(mc + SC_CSGSFS, cs | (ss << 48));
        Memory.WriteU64(mc + SC_OLDMASK, MaskToLinux(oldMask));
        Memory.WriteU64(mc + SC_FPSTATE, fpAt);
        Memory.WriteU64(uc + UC_SIGMASK, MaskToLinux(oldMask));
        long si = s + RT_INFO;
        Memory.WriteU32(si, sig);                                  // si_signo (si_errno 0)
        Memory.WriteU32(si + 8, Signal.GetInfoCode(pid, sig));     // si_code
        Memory.WriteU32(si + 16, Signal.GetInfoPid(pid, sig));     // si_pid
        Memory.WriteU32(si + 20, Signal.GetInfoUid(pid, sig));     // si_uid
        Memory.WriteU32(si + 24, Signal.GetInfoStatus(pid, sig));  // si_status (SIGCHLD)

        FpuSync(pid);
        if (UserCopy.CopyToUser(fpAt, FpuArea(pid), FPU_AREA) != UserCopy.OK)
            return 0;
        if (UserCopy.CopyToUser(frame, s, RT_SIZE) != UserCopy.OK)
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
        Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RDI, sig);
        Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RSI, frame + RT_INFO);
        Memory.WriteU64(ctx + M12.Abi.ProcessContext.CTX_RDX, frame + RT_UC);
        Memory.WriteU64(ctx + CTX_RAX, 0);
        Memory.WriteU64(ctx + CTX_RFLAGS, Memory.ReadU64(ctx + CTX_RFLAGS) & ~0x400L);   // DF clear
        return 1;
    }

    /// <summary>rt_sigreturn: restore the interrupted context from the
    /// ucontext at the user RSP (see the class comment), then deliver what
    /// that unblocks and resume. Never returns.</summary>
    private static long LalSigReturn(int pid)
    {
        LalSigEnsure();
        EnsureSyscallTables();
        Table[pid].CurrentSyscall = -1;
        long s = SigScratch();
        long ctx = ContextAddr(pid);
        long ucp = (long)Memory.ReadU64(ctx + CTX_RSP);
        // the frame, the RIP and RSP it restores and its FPU state anywhere in
        // the user windows (step 4.8: UserWindowEnd decides; they were bounded
        // by 2 GB / 1 GB)
        if (s == 0 || ucp <= 0 || ucp >= AddressSpace.HighEnd || UserCopy.CopyFromUser(s, ucp, 304) != UserCopy.OK)
            return BadFrame();
        long mc = s + UC_MCTX;
        long rip = Memory.ReadU64(mc + 16 * 8);
        long ursp = Memory.ReadU64(mc + 15 * 8);
        if (rip <= 0 || UserAccess.UserWindowEnd(rip) == 0)
            return BadFrame();
        if (ursp <= 0 || UserAccess.UserWindowEnd(ursp - 1) == 0)
            return BadFrame();
        long fp = Memory.ReadU64(mc + SC_FPSTATE);
        long fs = s + 1024;
        if (fp != 0 && (fp < 0 || fp >= AddressSpace.HighEnd || (fp & 15) != 0 || UserCopy.CopyFromUser(fs, fp, FPU_AREA) != UserCopy.OK))
            return BadFrame();
        int i = 0;
        while (i < 18)
        {
            Memory.WriteU64(ctx + scToCtx[i], Memory.ReadU64(mc + i * 8));
            i = i + 1;
        }
        long fl = Memory.ReadU64(ctx + CTX_RFLAGS);
        Memory.WriteU64(ctx + CTX_RFLAGS, (fl & USER_FLAGS) | 0x202);
        if (fp != 0)
        {
            Memory.WriteU32(fs + 24, Memory.ReadU32(fs + 24) & FpuMxcsrMask());   // MXCSR
            long fpu = FpuArea(pid);
            int f = 0;
            while (f < FPU_AREA)
            {
                Memory.WriteU64(fpu + f, Memory.ReadU64(fs + f));
                f = f + 8;
            }
            FpuForget(pid);
        }
        Signal.SetBlocked(pid, MaskFromLinux(Memory.ReadU64(s + UC_SIGMASK)));
        // the alternate stack as uc_stack says (Linux restore_altstack:
        // refused - silently - while the resumed code runs on the current one)
        long nsp = Memory.ReadU64(s + UC_STACK);
        int nfl = Memory.ReadU32(s + UC_STACK + 8);
        long nsz = Memory.ReadU64(s + UC_STACK + 16);
        if (OnAltStack(pid, ursp) == 0)
        {
            int mode = nfl & ~(L_SS_AUTODISARM | L_SS_ONSTACK);
            if (mode == L_SS_DISABLE)
            {
                Table[pid].AltSp = 0;
                Table[pid].AltSize = 0;
                Table[pid].AltFlags = 0;
            }
            else if (mode == 0 && nsz >= L_MINSIGSTKSZ)
            {
                Table[pid].AltSp = nsp;
                Table[pid].AltSize = nsz;
                Table[pid].AltFlags = nfl & L_SS_AUTODISARM;
            }
        }
        DeliverPending(pid);
        ProcessIretq(pid);
        return 0;   // unreachable
    }

    /// <summary>rt_sigsuspend / pause: wait with `mask` until a handler runs
    /// (or the process dies); always -EINTR, the old mask back after.</summary>
    private static long LalSuspend(int pid, int mask)
    {
        NoteSyscall(pid, M12.Abi.SyscallABI.SYS_SIGSUSPEND);
        Table[pid].LalPost = LP_PLAIN;                 // the wake's -1/EINTR, converted at resume
        int old = Signal.GetBlocked(pid);
        Signal.BeginSuspend(pid, old);
        Signal.SetBlocked(pid, mask);
        if (Signal.Deliverable(pid) == 0)
        {
            BlockCurrent(WAITREASON_SIGSUSPEND, 0);
            SwitchToNext();                       // resumed through SwitchTo
        }
        AfterSyscall(Capability.Fail(Capability.EINTR));   // deliverable now: delivers, never returns
        Table[pid].LalPost = LP_NONE;
        return Err(Capability.EINTR);
    }

    /// <summary>sysinfo: memory in bytes (mem_unit 1), uptime in s, the
    /// number of processes - real numbers, no swap, no load average.</summary>
    private static long SysInfo(long p)
    {
        KernelStacks.FreeAllReleased();          // a just-exited thread's stack (and those waiting): free memory is exact
        if (p < 0 || UserAccess.IsValidUserBufferForWrite(p, 112) == 0)
            return Err(Capability.EFAULT);
        int i = 0;
        while (i < 112)
        {
            UserCopy.WriteU64ToUser(p + i, 0);
            i = i + 8;
        }
        UserCopy.WriteU64ToUser(p, Clock.NowMs() / 1000);
        UserCopy.WriteU64ToUser(p + 32, (long)Memory.TotalFrames * Memory.FrameSize);
        UserCopy.WriteU64ToUser(p + 40, (long)Memory.FreeFrameCount() * Memory.FrameSize);
        UserCopy.WriteU64ToUser(p + 80, ProcessCount);
        UserCopy.WriteU32ToUser(p + 104, 1);
        return 0;
    }
}
