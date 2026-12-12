namespace M12.Kernel;

public static partial class Process
{
    // Context switching and the scheduler-facing entry points (Yield,
    // OnTimerTick, SwitchTo) plus the process.asm context intrinsics.
    // Invariant: SwitchTo is the single resume point - it sets RSP0 and CR3
    // for the target and delivers pending signals (CheckPendingSignal) right
    // before the iretq.

    /// <summary>Run `next` (just taken from Scheduler.Dequeue). Never returns.</summary>
    private static void DispatchTo(int next)
    {
        Scheduler.Dispatch(next);
    }

    public static void Yield()
    {
        Scheduler.Yield();
    }

    public static void OnTimerTick()
    {
        Scheduler.OnTimerTick(SMP.CurrentCpu());
    }

    /// <summary>
    /// The current process has just blocked, slept or died: run the next
    /// ready process, or idle until one exists. Never returns - the caller's
    /// frame is abandoned (a blocked process resumes via a fresh iretq with
    /// its return value set by whoever wakes it). It used to return -1 when
    /// nothing was ready, and every pipe caller then fell through and kept
    /// running while marked BLOCKED.
    /// </summary>
    public static int SwitchToNext()
    {
        int next = Scheduler.Dequeue();
        if (next < 0)
            Scheduler.IdleUntilRunnable();
        DispatchTo(next);
        return 0; // unreachable
    }

    public static void SwitchToPublic(int pid)
    {
        SwitchTo(pid);
    }

    private static void SwitchTo(int pid)
    {
        // Defense in depth on top of the caller-side Cli() Scheduler.
        // Reschedule/IdleLoop already do before ever reaching here -
        // SwitchTo closes its own critical section itself instead of
        // trusting every future caller to remember to, so this invariant
        // holds even if a call site is ever added that forgets to.
        // Redundant with an already-cli'd caller (Cli() on an already-
        // disabled core is a no-op), never itself re-enables interrupts -
        // ProcessIretq's own iretq restores IF=1 from the dispatched
        // process's saved RFLAGS the instant it is genuinely running,
        // exactly once, with no gap.
        X64.Cli();
        ProcessSetRsp0(Table[pid].KernelStackTop);
        X64.WriteCR3(Table[pid].Cr3);
        // SMP: this CPU now holds pid's translations - TLB shootdowns of its
        // address space (and of any process: it runs processes) reach it
        int cpu = SMP.CurrentCpu();
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_CR3, Table[pid].Cr3);
        CpuArea.Set(cpu, M12.Abi.PerCpu.PCPU_USERSPACES, 1);

        // Ipc's Send()/PortSend() fast path may have recorded a sender-id
        // write meant for pid's own outSenderPtr while a *different*
        // process's CR3 was still active (see PendingWritePtr's doc comment
        // in IPC.cs) - now that CR3 is genuinely pid's own, it's safe to
        // actually perform that write.
        IPC.FlushPendingSenderWrite(pid);

        // (continuation redesign): a blocked PipeRead/PipeWrite/
        // PipeWriteChar is no longer completed here - VFS.
        // CompletePipeReadWaiters/CompletePipeWriteWaiters now complete it
        // directly at the triggering event (in the writer/reader/closer's
        // own context), so by the time this pid reaches SwitchTo its
        // syscall return value is already set and there is nothing left to
        // do for pipes.

        // A blocked wait is resumed directly with iretq, so there is no
        // subsequent kernel instruction in the parent's wait() frame where
        // the deferred child cleanup could safely run. At this point CR3 has
        // already switched to the parent, therefore reaping is safe and wait
        // now has a true lifecycle: zombie -> wait -> reap -> user return.
        ReapPending(pid);

        // Signals: must run after the CR3 switch above (writing the
        // synthetic handler-call stack frame is a plain virtual-address
        // write, valid only once pid's own address space is actually
        // loaded - same requirement IPC.FlushPendingSenderWrite already
        // has), and right before ProcessIretq so the redirect (if any)
        // is the very last thing decided before this pid actually resumes.
        // a blocked LAL syscall completed natively: give rax its LAL shape
        LalResume(pid);

        CheckPendingSignal(pid);

        ProcessIretq(pid);
    }

    private static void ProcessSetRsp0(long rsp0) { }
    private static void ProcessIretq(int pid) { }
    private static void SetContextEntry(int pid, int rip, int rsp) { }
    private static void ProcessSetReturnValue(int pid, int value) { }
    private static void CopyContext(int srcPid, int destPid) { }
    private static long ContextAddr(int pid)
    {
        return 0;
    }

    private static void SetContextForSignal(int pid, int rip, int rsp, int sigArg) { }

    // FPU/SSE state (process.asm proc_fpu - see its comment)
    public static void FpuBoot() { }
    private static void FpuSync(int pid) { }
    private static void FpuForget(int pid) { }      // this CPU's owner only: FpuForgetEverywhere
    /// <summary>This CPU goes idle: its owner's registers saved, no owner.</summary>
    public static void FpuFlush() { }
    private static void FpuDropThis() { }
    private static long FpuArea(int pid)
    {
        return 0;
    }
    private static int FpuMxcsrMask()
    {
        return 0;
    }
}
