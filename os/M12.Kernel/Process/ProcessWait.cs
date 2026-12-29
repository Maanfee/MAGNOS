using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

public static partial class Process
{
    // Blocking and waking: Wait/Sleep/BlockCurrent/Wake, zombie lookup,
    // sleep deadlines, syscall return values for woken processes.
    // Invariant: a BLOCKED process always has a WaitReason; Wake is a no-op
    // for anything not BLOCKED, so a stale wakeup can never resurrect or
    // double-enqueue a process.

    // (WaitReason/WaitObject - unified blocking observability): each
    // subsystem already tracks WHY a process is blocked in its own state
    // (IPC.cs's MailboxRecord.WaitPort, VFS/PipeManager.cs's pendingPipe* arrays,
    // this file's own SleepUntil/WaitTarget) - these two PCB fields just
    // mirror that same information in one central place for debugging,
    // without changing any of the real blocking/waking logic those fields
    // still drive. Named WAITREASON_* rather than WAIT_* - IPC.cs already
    // has its own private WAIT_NONE/WAIT_SHM constants for the unrelated
    // WaitPort field; no compiler collision (different classes), but a
    // distinct prefix avoids two unrelated "WAIT_NONE"s in this codebase.
    public const int WAITREASON_NONE = 0;
    public const int WAITREASON_SLEEP = 1;
    public const int WAITREASON_CHILDEXIT = 2;
    public const int WAITREASON_PIPEREAD = 3;     // retired: pipes block in the VFS server (WAITREASON_FSCALL)
    public const int WAITREASON_PIPEWRITE = 4;    // retired, as PIPEREAD
    public const int WAITREASON_IPCRECEIVE = 5;
    public const int WAITREASON_SHMRECEIVE = 6;
    public const int WAITREASON_PORTRECEIVE = 7;
    public const int WAITREASON_DISK = 8;         // reserved, unused - no disk blocking exists in this kernel yet (see WaitQueue.RESERVED_BASE's own matching reservation)
    public const int WAITREASON_SIGSUSPEND = 10;  // in sigsuspend: no wait object - only a signal ends it
    public const int WAITREASON_NOTIFY = 9;       // user-space driver in SYS_NOTIFY_WAIT (ProcessNotify.cs)
    public const int WAITREASON_FUTEX = 16;       // futex wait (Thread.cs): FutexAddr = the word's address; with a timeout also in the sleep queue
    public const int WAITREASON_THREADGROUP = 17; // a leader that exited before its threads (Thread.cs): on no queue, only the last thread ends it
    public const int WAITREASON_STOPPED = 15;    // (11-14: ProcessFs.cs) job control: stopped (SIGSTOP/SIGTSTP) until SIGCONT - on no queue

    /// <summary>
    /// Wait for a child to become zombie, then reap it.
    /// targetPid: specific child (its slot), or -1 for any child.
    /// Returns the reaped child's Pid (for user space), or -1 on error.
    /// May block (never returns until child exits) via SwitchTo.
    /// </summary>
    public static int Wait(int targetPid)
    {
        return WaitEx(targetPid, 0);
    }

    /// <summary>
    /// waitpid(pid, options) (SYS_WAIT_EX): as Wait, plus WNOHANG (0 instead
    /// of blocking when no child has anything to report) and WUNTRACED (a
    /// stopped child is reported - once per stop - with status W_STOPPED |
    /// signal in SYS_WAIT_STATUS, and is NOT reaped). Plain Wait never sees
    /// a stop, so callers that only expect exits are unaffected.
    /// </summary>
    public static int WaitEx(int targetPid, int options)
    {
        int self = GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.ECHILD);

        if (targetPid < -1 || targetPid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        if ((options & ~(M12.Abi.SyscallABI.WNOHANG | M12.Abi.SyscallABI.WUNTRACED)) != 0)
            return Capability.Fail(Capability.EINVAL);

        // First consume an already-zombie child. Reaping is deliberately
        // synchronous here: once wait() returns, the PID slot is reusable.
        int found = FindZombieChild(self, targetPid);
        if (found >= 0)
        {
            int foundPid = PidOfSlot(found);     // user space gets the Pid; the reap frees it
            Reap(found);
            Terminal.WriteLine("Process: wait ok (sync reap)");
            return foundPid;
        }

        if ((options & M12.Abi.SyscallABI.WUNTRACED) != 0)
        {
            int s = FindStoppedChild(self, targetPid);
            if (s >= 0)
            {
                Table[s].StopUnreported = 0;
                Table[self].LastWaitStatus = M12.Abi.SyscallABI.W_STOPPED | Table[s].StopSig;
                return PidOfSlot(s);
            }
        }

        // No matching child is a permanent error, not a scheduler condition.
        if (HasLivingChild(self, targetPid) == 0)
        {
            Terminal.WriteLine("Process.Wait: no matching child");
            return Capability.Fail(Capability.ECHILD);
        }
        if ((options & M12.Abi.SyscallABI.WNOHANG) != 0)
            return 0;
        Table[self].WaitOptions = options;

        // Never leave a parent blocked when nothing can make progress (the
        // child is alive but every process is blocked and none sleeps).
        if (WouldDeadlockIfBlocked() != 0)
            return Capability.Fail(Capability.EAGAIN);

        // Child exists but is still running/blocked: join ChildWaitQueue and
        // block until ExitCurrent does WakeAll on this parent's queue.
        Table[self].WaitTarget = targetPid;
        WaitQueue.Enqueue(WaitQueue.CHILD_WAIT_BASE + self, self);
        BlockCurrent(WAITREASON_CHILDEXIT, targetPid); // -1=any child, >=0=specific pid
        SwitchToNext();
        return Capability.Fail(Capability.EAGAIN); // unreachable
    }

    /// <summary>SYS_WAIT_STATUS: exit status of the child pid's last Wait
    /// reaped (set by Reap, which runs synchronously in Wait or deferred
    /// in ReapPending - either way before Wait's return reaches user mode).</summary>
    public static int LastWaitStatusOf(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        return Table[pid].LastWaitStatus;
    }

    private static void WakeWaitingParent(int deadPid)
    {
        int parent = Table[deadPid].Parent;
        if (parent < 0 || parent >= SlotCap)
            return;

        CompleteChildWait(parent, deadPid);

        // SIGCHLD after the Wait() completion above: a parent Wait()ing for
        // this child gets BOTH its normal Wait() result and the handler on
        // resume (a caught SIGCHLD doesn't suppress wait()'s own return,
        // matching POSIX); a parent blocked on anything else is interrupted
        // (EINTR) so the handler actually runs instead of pending forever.
        // Same rules as kill(): blocked -> pending, SIG_DFL -> ignored (POSIX).
        // siginfo: CLD_EXITED + the exit code, or CLD_KILLED + the signal.
        int ec = Table[deadPid].ExitCode;
        if (ec >= 128 && ec < 128 + Signal.MAX_SIGNALS)
            Signal.NextInfo(Signal.CLD_KILLED, deadPid, Capability.GetUid(deadPid), ec - 128);
        else
            Signal.NextInfo(Signal.CLD_EXITED, deadPid, Capability.GetUid(deadPid), ec & 255);
        DeliverProcessSignalInternal(parent, Signal.SIGCHLD);
        Signal.NextInfo(Signal.SI_KERNEL, 0, 0, 0);
    }

    // parent blocked in Wait() for deadPid (or for any child): give it deadPid.
    private static void CompleteChildWait(int parent, int deadPid)
    {
        if (Table[parent].State != STATE_BLOCKED)
            return;
        if (Table[parent].WaitReason != WAITREASON_CHILDEXIT)
            return;
        int t = Table[parent].WaitTarget;
        // -1 = any child; -2 = not waiting
        if (t == -2)
            return;
        if (t != -1 && t != deadPid)
            return;

        // Never free the address space currently loaded in CR3. The child
        // is still the running process here, so defer cleanup until the parent
        // is executing with its own CR3.
        Table[parent].PendingReap = deadPid;
        SetSyscallReturn(parent, PidOfSlot(deadPid));   // still registered (a zombie)
        Table[parent].WaitTarget = -2;
        // Same primitive as pipe/IPC: WakeAll drains ChildWaitQueue[parent]
        // and Process.Wake -> READY + Scheduler.Enqueue (clears WaitReason).
        WaitQueue.WakeAll(WaitQueue.CHILD_WAIT_BASE + parent);
        Terminal.WriteLine("Process: wait ok (parent resumed via ChildWaitQueue)");
    }

    // A stopped child not yet reported to a waitpid(WUNTRACED).
    private static int FindStoppedChild(int parent, int targetPid)
    {
        int i = 0;
        while (i < SlotCap)
        {
            if (Table[i].Parent == parent && Table[i].StopState != 0 && Table[i].StopUnreported != 0
                && Table[i].State != STATE_DEAD && Table[i].State != STATE_EMPTY
                && (targetPid < 0 || targetPid == i))
                return i;
            i = i + 1;
        }
        return -1;
    }

    /// <summary>child just stopped (StopSelf): a parent blocked in
    /// waitpid(WUNTRACED) for it gets it now; SIGCHLD either way.</summary>
    // Stops reported while a thread of the group still ran user code (PI_PROC
    // 15, `test cthread` 19): must stay 0 - the report waits for every member
    // (TryGroupStop). Counted here, at the report itself: from outside the
    // window is too short to see (the last threads stop microseconds later).
    private static int earlyStopReports;

    public static int EarlyStopReports() { return earlyStopReports; }

    private static void ReportStop(int child)
    {
        if (Table != null && GroupSizeOf(child) > 1)
        {
            int m = 1;
            while (m < SlotCap)
            {
                if ((m == child || Table[m].ThreadLeader == child + 1)
                    && Table[m].State != STATE_EMPTY && Table[m].State != STATE_DEAD && Table[m].StopState == 0)
                {
                    earlyStopReports = earlyStopReports + 1;
                    break;
                }
                m = m + 1;
            }
        }
        int parent = Table[child].Parent;
        if (parent < 0 || parent >= SlotCap)
            return;
        if (Table[parent].State == STATE_BLOCKED && Table[parent].WaitReason == WAITREASON_CHILDEXIT
            && (Table[parent].WaitOptions & M12.Abi.SyscallABI.WUNTRACED) != 0)
        {
            int t = Table[parent].WaitTarget;
            if (t == -1 || t == child)
            {
                Table[child].StopUnreported = 0;
                Table[parent].LastWaitStatus = M12.Abi.SyscallABI.W_STOPPED | Table[child].StopSig;
                SetSyscallReturn(parent, PidOfSlot(child));
                Table[parent].WaitTarget = -2;
                WaitQueue.WakeAll(WaitQueue.CHILD_WAIT_BASE + parent);
            }
        }
        // The stop is recorded and a WUNTRACED waiter woken above either way;
        // only the signal is what SA_NOCLDSTOP (on the parent's SIGCHLD
        // action) suppresses.
        if ((Signal.GetFlags(parent, Signal.SIGCHLD) & Signal.SA_NOCLDSTOP) == 0)
        {
            Signal.NextInfo(Signal.CLD_STOPPED, child, Capability.GetUid(child), Table[child].StopSig);
            DeliverProcessSignalInternal(parent, Signal.SIGCHLD);
            Signal.NextInfo(Signal.SI_KERNEL, 0, 0, 0);
        }
    }

    private static int FindZombieChild(int parent, int targetPid)
    {
        int i = 0;
        while (i < SlotCap)
        {
            if (Table[i].State == STATE_DEAD && Table[i].Parent == parent)
            {
                if (targetPid < 0 || targetPid == i)
                    return i;
            }
            i = i + 1;
        }
        return -1;
    }

    private static int HasLivingChild(int parent, int targetPid)
    {
        int i = 0;
        while (i < SlotCap)
        {
            int st = Table[i].State;
            if (Table[i].Parent == parent && st != STATE_EMPTY && st != STATE_DEAD)
            {
                if (targetPid < 0 || targetPid == i)
                    return 1;
            }
            i = i + 1;
        }
        return 0;
    }

    /// <summary>
    /// Sleep approximately ms milliseconds (Clock.NowMs; woken by the 1 ms tick).
    ///
    /// This is a real blocking syscall, not a busy-wait: we mark the process
    /// BLOCKED with a wake deadline and hand off to the next ready process via
    /// SwitchTo, exactly like Wait(). Scheduler.OnTimerTick() moves us back to
    /// READY (and sets the RAX return value) once Clock.NowMs() reaches the
    /// deadline; see the STATE_BLOCKED + SleepUntil check there.
    ///
    /// Why not STI + HLT-loop in the syscall body (the old approach): int 0x80
    /// is an interrupt gate, so a nested timer IRQ while looping here fires
    /// with CS still ring 0. timer_isr_stub only calls SaveFullContext when the
    /// interrupted CS is ring 3 (see irq.asm), so that nested tick never
    /// updates proc_contexts[pid] - it's still the ring-3 entry snapshot taken
    /// when this process trapped into the syscall via int 0x80. If the
    /// scheduler then preempts us mid-loop, this call frame (and the HLT loop)
    /// is simply abandoned on our kernel stack. The next time this pid runs,
    /// ProcessIretq restores that stale entry context - RIP right after the
    /// original int 0x80, RAX whatever was there at entry - so the process
    /// resumes in user code as if Sleep() had already returned, before the
    /// real deadline. Blocking through the scheduler avoids this because we
    /// never re-enter user mode until the wake path explicitly sets RAX and
    /// reschedules us.
    /// </summary>
    public static int Sleep(int ms)
    {
        if (GetCurrentId() < 0)
            return -1;
        if (ms <= 0)
            return 0;

        int self = GetCurrentId();
        Prof.NoteSleep(self);
        Table[self].SleepUntil = Clock.NowUs() + (long)ms * 1000;     // us: SysTimer arms it exactly
        // WaitObject stays 0: the deadline itself lives in SleepUntil.
        BlockCurrent(WAITREASON_SLEEP, 0);
        Scheduler.Sleep(self);
        // Always block, even when nothing else is ready: the old STI+HLT
        // busy-wait for that case was exactly the preemptible in-kernel loop
        // described above (another sleeper waking made it preemptible).
        // The scheduler's idle path owns "nothing to run" now.
        SwitchToNext();
        return 0; // unreachable - WakeExpiredSleepers sets the return value
    }

    /// <summary>
    /// The ONE place a dying process's waiter state is torn down; both paths
    /// to STATE_DEAD (ExitCurrent, KillOne) call it first, before closing
    /// fds or anything else that could wake a waiter. Afterwards pid is on
    /// no WaitQueue list (every queue id - pipe, mailbox, shm, port,
    /// child-wait) and no subsystem holds a pending completion, deferred
    /// write or receive state for it, so nothing can act on the dead pid or
    /// on a new process that later reuses the slot. Subsystems must not do
    /// their own ad-hoc lifecycle cleanup of wait state - extend this.
    /// </summary>
    public static void RemoveFromAllWaitQueues(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        WaitQueue.RemoveEverywhere(pid);
        IPC.ForgetProcess(pid);
        UserDriver.ForgetProcess(pid);   // IRQ binding, console ownership, pending notifications
        FpuForgetEverywhere(pid);        // its FPU/SSE registers belong to nobody now (on any CPU)
    }

    /// <summary>
    /// A caught signal arrived for BLOCKED pid: abort its blocking syscall
    /// with -1/EINTR and make it runnable, so the handler runs on its next
    /// resume (SwitchTo -> CheckPendingSignal). Without this a process
    /// blocked with nothing to wake it (Recv with no sender) never ran its
    /// handler. The wait is torn down completely first, so no later event
    /// (a message, pipe data, child exit, deadline) can complete it too: off
    /// every wait list, pending pipe op and IPC receive state cleared, sleep
    /// deadline and Wait target dropped. The handler's context is saved
    /// with this -1 in RAX, so after sigreturn the syscall returns -1 with
    /// errno EINTR - or, with SA_RESTART, the call is issued again.
    /// </summary>
    public static void InterruptWait(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        int flags = X64.SaveFlagsAndCli();
        int reason = Table[pid].WaitReason;
        // A held new child has not started its first syscall: the signal
        // just stays pending. A request the VFS server already holds is
        // cancelled there - the server replies (EINTR), not the kernel.
        // A stopped process is woken by SIGCONT (or killed) only: anything
        // else just stays pending until it runs again.
        if (Table[pid].State == STATE_BLOCKED && (reason == WAITREASON_STOPPED || reason == WAITREASON_HELD))
        {
            X64.RestoreFlags(flags);
            return;
        }
        if (Table[pid].State == STATE_BLOCKED && reason == WAITREASON_THREADGROUP)
        {
            X64.RestoreFlags(flags);
            return;                    // an exited leader runs no handler again
        }
        if (Table[pid].State == STATE_BLOCKED && reason == WAITREASON_VFORK)
        {
            X64.RestoreFlags(flags);
            return;                    // vfork: pending until the child execs or ends
        }
        if (Table[pid].State == STATE_BLOCKED && reason == WAITREASON_FSHOLD)
        {
            X64.RestoreFlags(flags);
            return;
        }
        if (Table[pid].State == STATE_BLOCKED && reason == WAITREASON_FSCALL && FsCancel(pid) == 0)
        {
            X64.RestoreFlags(flags);
            return;
        }
        if (Table[pid].State == STATE_BLOCKED)
        {
            WaitQueue.RemoveEverywhere(pid);
            IPC.CancelReceive(pid);
            ClearSleepUntil(pid);
            Table[pid].WaitTarget = -2;
            NoteInterrupted(pid);   // for SA_RESTART
            SetSyscallReturn(pid, Capability.FailFor(pid, Capability.EINTR));
            Wake(pid); // READY; Scheduler.Enqueue also takes it off the sleep queue
        }
        X64.RestoreFlags(flags);
    }

    // ---- wait-state invariants ----
    // 1  a pid appears at most once in any WaitQueue
    // 2  a DEAD pid is in no WaitQueue
    // 3  an EMPTY pid is in no WaitQueue
    // 4  a BLOCKED pid is in exactly the queue its WaitReason names (pipe
    //    slot / port = WaitObject, mailbox / shm / child-wait = own pid) and
    //    in no other; SLEEP is in none (Scheduler's sleep queue instead); a
    //    pid that is not BLOCKED is in no WaitQueue
    // 5  BLOCKED => WaitReason != NONE
    // 6  READY / RUNNING => WaitReason == NONE
    // 7  Scheduler placement agrees: READY->READY, RUNNING->RUNNING,
    //    BLOCKED->BLOCKED (SLEEPING for WAITREASON_SLEEP), DEAD/EMPTY->NONE
    private static int invariantReports; // printed so far; capped so a persisting violation can't flood the screen

    /// <summary>
    /// Check every wait-state invariant above; returns the number of
    /// violations (0 = all hold) and prints the first ones. Run periodically
    /// by the scheduler tick and on demand (SYS_WAITQ_CHECK, used by
    /// `test waitq`). Interrupts off: it inspects one consistent snapshot.
    /// </summary>
    public static int CheckWaitInvariants()
    {
        int flags = X64.SaveFlagsAndCli();
        int bad = 0;
        // each slot is in one queue at most (WaitQueue links it; rule 1, two
        // places in one queue, cannot happen there): one pass over the slots,
        // not queues x slots
        int p = 0;
        while (p < SlotCap)
        {
            int q = WaitQueue.QueueOf(p);
            if (q >= 0 && Table[p].State == STATE_DEAD)
                bad = bad + InvariantViolation(2, p, q);
            if (q >= 0 && Table[p].State == STATE_EMPTY)
                bad = bad + InvariantViolation(3, p, q);
            p = p + 1;
        }
        int pid = 0;
        while (pid < SlotCap)
        {
            int st = Table[pid].State;
            int reason = Table[pid].WaitReason;
            int where = Scheduler.WhereIs(pid);
            int total = WaitQueue.MembershipCount(pid);
            if (st == STATE_BLOCKED)
            {
                if (reason == WAITREASON_NONE)
                    bad = bad + InvariantViolation(5, pid, -1);
                if (reason == WAITREASON_FUTEX)
                {
                    // on no WaitQueue; in the sleep queue iff it has a deadline
                    if (total != 0)
                        bad = bad + InvariantViolation(4, pid, -1);
                    int want = Scheduler.WHERE_BLOCKED;
                    if (Table[pid].SleepUntil != 0)
                        want = Scheduler.WHERE_SLEEPING;
                    if (where != want)
                        bad = bad + InvariantViolation(7, pid, where);
                }
                else if (reason == WAITREASON_SIGSUSPEND || reason == WAITREASON_STOPPED || reason == WAITREASON_HELD || reason == WAITREASON_FSCALL || reason == WAITREASON_FSRECV
                    || reason == WAITREASON_FSHOLD || reason == WAITREASON_FSBARRIER || reason == WAITREASON_THREADGROUP
                    || reason == WAITREASON_VFORK)
                {
                    if (total != 0)
                        bad = bad + InvariantViolation(4, pid, -1);
                    if (where != Scheduler.WHERE_BLOCKED)
                        bad = bad + InvariantViolation(7, pid, where);
                }
                else if (reason == WAITREASON_SLEEP)
                {
                    if (total != 0)
                        bad = bad + InvariantViolation(4, pid, -1);
                    if (where != Scheduler.WHERE_SLEEPING)
                        bad = bad + InvariantViolation(7, pid, where);
                }
                else
                {
                    int expect = ExpectedWaitQueue(pid);
                    if (expect < 0 || total != 1 || WaitQueue.Occurrences(expect, pid) != 1)
                        bad = bad + InvariantViolation(4, pid, expect);
                    // a timed NotifyWait is in the sleep queue, too
                    int wantWhere = Scheduler.WHERE_BLOCKED;
                    if (reason == WAITREASON_NOTIFY && Table[pid].SleepUntil != 0)
                        wantWhere = Scheduler.WHERE_SLEEPING;
                    if (where != wantWhere)
                        bad = bad + InvariantViolation(7, pid, where);
                }
            }
            else
            {
                if (total != 0)
                    bad = bad + InvariantViolation(4, pid, -1);
                if ((st == STATE_READY || st == STATE_RUNNING) && reason != WAITREASON_NONE)
                    bad = bad + InvariantViolation(6, pid, -1);
                if (st == STATE_READY && where != Scheduler.WHERE_READY)
                    bad = bad + InvariantViolation(7, pid, where);
                if (st == STATE_RUNNING && where != Scheduler.WHERE_RUNNING)
                    bad = bad + InvariantViolation(7, pid, where);
                if ((st == STATE_DEAD || st == STATE_EMPTY) && where != Scheduler.WHERE_NONE)
                    bad = bad + InvariantViolation(7, pid, where);
            }
            pid = pid + 1;
        }
        // S5 + the wake, IPC and fork invariants (see each):
        bad = bad + VerifyPcbs();
        bad = bad + IPC.Verify();
        bad = bad + SHM.Verify();
        if (doubleWakes != 0)
            bad = bad + IpcViolation(10, -1, doubleWakes);
        if (retBugs != 0)
            bad = bad + IpcViolation(11, -1, retBugs);
        if (forkBugs != 0)
            bad = bad + IpcViolation(12, -1, forkBugs);
        X64.RestoreFlags(flags);
        return bad;
    }

    /// <summary>
    /// S5: every process that is not EMPTY has a valid PCB:
    ///   - a known state;
    ///   - live (READY/RUNNING/BLOCKED): an address space and a kernel
    ///     stack, sane image/heap/stack ranges, a parent that exists (init
    ///     is the root; orphans are re-parented to it);
    ///   - a sleep deadline only while blocked in sleep.
    /// </summary>
    private static int VerifyPcbs()
    {
        int bad = 0;
        int pid = 0;
        while (pid < SlotCap)
        {
            int st = Table[pid].State;
            if (st != STATE_EMPTY && st != STATE_READY && st != STATE_RUNNING && st != STATE_BLOCKED && st != STATE_DEAD)
                bad = bad + IpcViolation(20, pid, st);
            if (st == STATE_READY || st == STATE_RUNNING || st == STATE_BLOCKED)
            {
                if (Table[pid].Cr3 == 0 || Table[pid].KernelStackTop == 0)
                    bad = bad + IpcViolation(21, pid, 0);
                if (Table[pid].ImageStart > Table[pid].ImageEnd || Table[pid].HeapStart > Table[pid].HeapEnd
                    || Table[pid].HeapEnd > AddressSpace.HeapBase + AddressSpace.HeapMaxSize
                    || Table[pid].UserStackVirt > Table[pid].UserStackTop)
                    bad = bad + IpcViolation(22, pid, 0);
                int par = Table[pid].Parent;
                if (pid != INIT_PID && IsThread(pid) == 0 && (par < 0 || par >= SlotCap || Table[par].State == STATE_EMPTY))
                    bad = bad + IpcViolation(23, pid, par);
            }
            if (Table[pid].SleepUntil != 0 && (st != STATE_BLOCKED
                || (Table[pid].WaitReason != WAITREASON_SLEEP && Table[pid].WaitReason != WAITREASON_FUTEX
                    && Table[pid].WaitReason != WAITREASON_NOTIFY)))
                bad = bad + IpcViolation(24, pid, st);
            if (st == STATE_EMPTY && pid != 0 && SlotIdle(pid) == 0)
                bad = bad + IpcViolation(54, pid, Table[pid].InterruptedSyscall);
            pid = pid + 1;
        }
        return bad;
    }

    private static int ipcReports;

    /// <summary>One violation of a process / wake / IPC / fork invariant
    /// (rule numbers: IPC.Verify 1-5, wake 10-11, fork 12, PCB 20-24, SHM.Verify
    /// 50-53 - an attach in the table of a live address-space owner, a marked
    /// one made by a vfork child of that space, an owner that lives, the counts
    /// - and 54: an empty slot with syscall state or a pending kill).
    /// Always returns 1; printed (capped) in DebugMode.</summary>
    public static int IpcViolation(int rule, int pid, int detail)
    {
        if (ipcReports < 16)
        {
            ipcReports = ipcReports + 1;
            Terminal.Write("PROCESS INVARIANT ");
            Terminal.Write(rule);
            Terminal.Write(" broken: pid=");
            Terminal.Write(pid);
            Terminal.Write(" detail=");
            Terminal.WriteLine(detail);
        }
        return 1;
    }

    // The one WaitQueue a pid blocked for its WaitReason must be on, or -1.
    private static int ExpectedWaitQueue(int pid)
    {
        int reason = Table[pid].WaitReason;
        int obj = Table[pid].WaitObject;
        if (reason == WAITREASON_IPCRECEIVE)
            return WaitQueue.MAILBOX_RECV_BASE + pid;
        if (reason == WAITREASON_SHMRECEIVE)
            return WaitQueue.SHM_RECV_BASE + pid;
        if (reason == WAITREASON_PORTRECEIVE)
            return WaitQueue.PORT_RECV_BASE + obj;
        if (reason == WAITREASON_NOTIFY)
            return WaitQueue.NOTIFY_BASE + pid;
        if (reason == WAITREASON_CHILDEXIT)
            return WaitQueue.CHILD_WAIT_BASE + pid;
        return -1;
    }

    // Always returns 1 (one violation); prints it while under the cap.
    private static int InvariantViolation(int rule, int pid, int detail)
    {
        if (invariantReports < 16)
        {
            invariantReports = invariantReports + 1;
            Terminal.Write("WAITQ INVARIANT ");
            Terminal.Write(rule);
            Terminal.Write(" broken: pid=");
            Terminal.Write(pid);
            Terminal.Write(" state=");
            Terminal.Write(Table[pid].State);
            Terminal.Write(" reason=");
            Terminal.Write(Table[pid].WaitReason);
            Terminal.Write(" detail=");
            Terminal.WriteLine(detail);
        }
        return 1;
    }

    /// <summary>Why pid is blocked (WAITREASON_*); NONE if it is not.</summary>
    public static int GetWaitReason(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return WAITREASON_NONE;
        if (Table[pid].State != STATE_BLOCKED)
            return WAITREASON_NONE;
        return Table[pid].WaitReason;
    }

    public static void BlockCurrent(int reason, int obj)
    {
        if (GetCurrentId() < 0)
            return;
        EnsureWakeTables();
        Table[GetCurrentId()].RetSet = 0;
        Table[GetCurrentId()].WaitReason = reason;
        Table[GetCurrentId()].WaitObject = obj;
        SetState(GetCurrentId(), STATE_BLOCKED);
        Scheduler.NoteBlocked(GetCurrentId());
    }

    public static void Wake(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        EnsureWakeTables();
        if (Table[pid].State != STATE_BLOCKED)
        {
            // W1: a wake of a process that is not blocked (any more) is a
            // double wake - refused, counted.
            doubleWakes = doubleWakes + 1;
            return;
        }
        // W2: the blocked syscall's result is defined exactly once.
        if (Table[pid].RetSet != 1)
            retBugs = retBugs + 1;
        Table[pid].WaitReason = WAITREASON_NONE;
        Table[pid].WaitObject = 0;
        SetState(pid, STATE_READY);
        Scheduler.Enqueue(pid);
    }

    public static void SetSyscallReturn(int pid, long value)   // the whole rax (a high shm address)
    {
        if (pid >= 0 && pid < SlotCap && Table[pid].State == STATE_BLOCKED)
        {
            EnsureWakeTables();
            Table[pid].RetSet = Table[pid].RetSet + 1;
            if (Table[pid].RetSet > 1)
                retBugs = retBugs + 1;   // W2: a defined result overwritten
        }
        ProcessSetReturnValue(pid, value);
    }

    // ---- wake bookkeeping (W1, W2; reported by CheckWaitInvariants) ----
    private static int doubleWakes;   // wakes of a process that was not blocked
    private static int retBugs;       // wakes with no result / a result set twice

    private static void EnsureWakeTables()
    {
    }

    public static int DoubleWakes() { return doubleWakes; }
    public static int WakeReturnBugs() { return retBugs; }

    public static long GetSleepUntil(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return 0;
        return Table[pid].SleepUntil;
    }

    /// <summary>The longest a sleeper was woken after its deadline (ms, by
    /// Clock) - the system work's delay (SysTimer), not the run queue's
    /// or the lock's after it; PI_SMP 55 reads and resets it, PI_SMP 125
    /// the same in us (MaxWakeLateUs).</summary>
    public static int MaxWakeLateMs;
    public static int MaxWakeLateUs;

    public static void ClearSleepUntil(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        Table[pid].SleepUntil = 0;
    }

    /// <summary>
    /// Wake every sleeper whose deadline (us, Clock.NowUs) has passed -
    /// SysTimer.RunDue, at the earliest deadline. Scheduler owns the
    /// deadline-ordered sleep queue (and hands back expired sleepers
    /// head-first, so a run with nothing due costs one comparison); Process
    /// owns HOW a sleeper wakes: clear the deadline, set the syscall's
    /// return value, READY.
    /// </summary>
    public static void WakeExpiredSleepers()
    {
        long now = Clock.NowUs();
        int pid = Scheduler.PopExpiredSleeper(now);
        while (pid >= 0)
        {
            long lateUs = now - GetSleepUntil(pid);
            if (lateUs > MaxWakeLateUs)
                MaxWakeLateUs = (int)lateUs;
            if (lateUs / 1000 > MaxWakeLateMs)
                MaxWakeLateMs = (int)(lateUs / 1000);
            Prof.NoteWake(pid);
            ClearSleepUntil(pid);
            if (Table[pid].WaitReason == WAITREASON_FUTEX)
                FutexTimedOut(pid);      // -ETIMEDOUT
            else if (Table[pid].WaitReason == WAITREASON_NOTIFY)
                NotifyTimedOut(pid);     // 0 (or what came just now)
            else
                SetSyscallReturn(pid, 0);
            Wake(pid); // == SetState(READY) + Scheduler.Enqueue
            pid = Scheduler.PopExpiredSleeper(now);
        }
    }
}
