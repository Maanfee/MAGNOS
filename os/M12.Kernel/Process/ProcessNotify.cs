namespace M12.Kernel;

/// <summary>
/// Notifications - the event primitive for user-space drivers (microkernel).
/// Each process has one word of pending event bits. The kernel sets bits
/// (an IRQ the process owns: bit = irq number; console output waiting:
/// UserDriver.NOTIFY_CONSOLE) and the driver blocks in SYS_NOTIFY_WAIT until
/// at least one is set; the call returns - and clears - every pending bit at
/// once, so no event is lost between two waits. Same blocking model as every
/// other wait here: the blocked call never resumes its own kernel stack; the
/// event completes it (SetSyscallReturn + Wake). Safe from IRQ context.
/// </summary>
public static partial class Process
{

    /// <summary>IPC.Send queued a message for pid: a NotifyWait(1) it is
    /// blocked in returns NOTIFY_MSG (the message stays for Recv).</summary>
    public static void NotifyMessage(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return;
        int flags = KLock.Acquire(KLock.Notify);
        // only a waiter in NotifyWait(1): the bit never lingers to mislead a later wait
        if ((Table[pid].NotifyOnMsg & 1) != 0 && Table[pid].State == STATE_BLOCKED && Table[pid].WaitReason == WAITREASON_NOTIFY)
            NotifyLocked(pid, M12.Abi.SyscallABI.NOTIFY_MSG);
        KLock.Release(KLock.Notify, flags);
    }

    /// <summary>IPC queued a message (or a kernel notice) in a port of pid's:
    /// a NotifyWait(2) it is blocked in returns NOTIFY_PORT (the message stays
    /// for PortRecv). As NotifyMessage, only a waiter that asked for it.</summary>
    public static void NotifyPort(int pid)
    {
        if (Table == null || pid < 0 || pid >= SlotCap)
            return;
        int flags = KLock.Acquire(KLock.Notify);
        if ((Table[pid].NotifyOnMsg & 2) != 0 && Table[pid].State == STATE_BLOCKED && Table[pid].WaitReason == WAITREASON_NOTIFY)
            NotifyLocked(pid, M12.Abi.SyscallABI.NOTIFY_PORT);
        KLock.Release(KLock.Notify, flags);
    }

    public static void Notify(int pid, int bits)
    {
        if (pid < 0 || pid >= SlotCap || bits == 0)
            return;
        int flags = KLock.Acquire(KLock.Notify);
        NotifyLocked(pid, bits);
        KLock.Release(KLock.Notify, flags);
    }

    // Notify's body, KLock.Notify held
    private static void NotifyLocked(int pid, int bits)
    {
        int st = Table[pid].State;
        if (st != STATE_EMPTY && st != STATE_DEAD)
        {
            Table[pid].NotifyBits = Table[pid].NotifyBits | bits;
            if (st == STATE_BLOCKED && Table[pid].WaitReason == WAITREASON_NOTIFY)
            {
                int got = Table[pid].NotifyBits;
                Table[pid].NotifyBits = 0;
                WaitQueue.Remove(WaitQueue.NOTIFY_BASE + pid, pid);
                SetSyscallReturn(pid, got);
                ClearSleepUntil(pid);
                Wake(pid);                       // (Scheduler.Enqueue also takes it off the sleep queue)
            }
        }
    }

    /// <summary>WakeExpiredSleepers: a timed NotifyWait whose time is up - off
    /// its wait queue, the result what is pending (0: nothing came).</summary>
    private static void NotifyTimedOut(int pid)
    {
        int flags = KLock.Acquire(KLock.Notify);
        int got = Table[pid].NotifyBits;
        Table[pid].NotifyBits = 0;
        WaitQueue.Remove(WaitQueue.NOTIFY_BASE + pid, pid);
        SetSyscallReturn(pid, got);
        KLock.Release(KLock.Notify, flags);
    }

    /// <summary>SYS_NOTIFY_WAIT(flags): the pending bits (and clears them); blocks
    /// while there are none - at most flags >> 8 ms when that is not 0 (then
    /// the result is 0). Flag 1: a mailbox message also ends the wait; flag 2:
    /// a message waiting in one of its own ports (NOTIFY_PORT).</summary>
    public static int NotifyWait(int waitFlags)
    {
        int self = GetCurrentId();
        if (self < 0)
            return -1;
        // check and go waiting under the lock Notify / NotifyMessage take: an
        // event (an IRQ, a Send, on SMP another CPU) either is seen here or
        // finds the process BLOCKED and wakes it - never in between. The
        // switch itself runs after the release (no KLock across SwitchToNext).
        int flags = KLock.Acquire(KLock.Notify);
        Table[self].NotifyOnMsg = waitFlags & 3;
        int got = Table[self].NotifyBits;
        if ((waitFlags & 1) != 0 && IPC.MailCount(self) > 0)
            got = got | M12.Abi.SyscallABI.NOTIFY_MSG;
        if ((waitFlags & 2) != 0 && IPC.PortsWaiting(self) != 0)
            got = got | M12.Abi.SyscallABI.NOTIFY_PORT;
        if (got != 0)
        {
            Table[self].NotifyBits = 0;
            KLock.Release(KLock.Notify, flags);
            return got;
        }
        WaitQueue.Enqueue(WaitQueue.NOTIFY_BASE + self, self);
        BlockCurrent(WAITREASON_NOTIFY, 0);
        int ms = (waitFlags >> 8) & 0x7FFFFF;
        if (ms > 0)
        {
            Table[self].SleepUntil = Clock.NowUs() + (long)ms * 1000;
            Scheduler.Sleep(self);               // KLock.Sched inside Notify: slot order
        }
        KLock.Release(KLock.Notify, flags);
        SwitchToNext();
        return 0; // unreachable - Notify sets the return value
    }

    public static void ForgetNotify(int pid)
    {
        if (Table != null && pid >= 0 && pid < SlotCap)
            Table[pid].NotifyBits = 0;
    }
}
