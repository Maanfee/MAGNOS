using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// Threads of a C# program (docs/Threads.md, abi/ThreadABI.inc): the same
/// kernel threads as the LAL's (Thread.cs: a slot of its own in the leader's
/// thread group), made and used through native system calls.
///
///   * SYS_THREAD_CREATE starts one at a given address with its thread
///     control block (TCB) as FS base; SYS_THREAD_EXIT ends the caller, the
///     dword TCB_TID becomes 0 and its futex is woken (clear_child_tid);
///   * SYS_FUTEX_WAIT / SYS_FUTEX_WAKE: the LAL's futex (one waiter list),
///     with the native result shape (-1 and errno) and a millisecond limit;
///   * SYS_THREAD_CTL TC_STOP / TC_RESUME: the whole program but the caller
///     held outside user code, for its garbage collector's mark phase.
///
/// The stop. Every other member is marked Held. A held thread that is about
/// to return to user mode blocks instead (HoldSelf: from DeliverPending, the
/// one point before every such return) until TC_RESUME; one that is
/// blocked or ready stays where it is - it would pass that point before it
/// runs; one that runs on another CPU is kicked (SMP.Kick) and passes it when
/// that CPU takes the kernel lock. So "stopped" is exactly: on no CPU
/// (its PCPU_CURRENT). TC_STOP does not wait: it returns how many are still on a
/// CPU and the caller calls again. At 0 every member's saved registers are
/// copied into its TCB (TCB_REGS), in the caller's - the same - address space.
/// A held thread can still be killed, and job control counts it as blocked.
/// </summary>
public static partial class Process
{
    public const int WAITREASON_HELD = 19;       // TC_STOP: on no queue, until TC_RESUME (ReleaseHeld)

    private static int nativeStops;              // complete stops (TC_STOPS)

    /// <summary>SYS_THREAD_CREATE.</summary>
    public static int CreateNativeThread(int entry, long stackTop, long tcb)
    {
        int self = GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if ((stackTop & 15) != 0 || (tcb & 15) != 0)
            return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserCodePtrIn(Table[self].Cr3, entry) == 0
            || UserAccess.IsValidUserBufferForWrite(tcb, M12.Abi.ThreadABI.TCB_HEAD_SIZE) == 0)
            return Capability.Fail(Capability.EFAULT);
        // the stack: CloneThread refuses one whose word below stackTop is not the
        // process's to write (EFAULT; 0 EINVAL) - `test threads` F
        long tid = tcb + M12.Abi.ThreadABI.TCB_TID;
        long r = CloneThread(self, THREAD_FLAGS | CLONE_SETTLS | CLONE_PARENT_SETTID | CLONE_CHILD_CLEARTID,
            stackTop, tid, tid, tcb, entry);
        if (r < 0)
            return Capability.Fail((int)(0 - r));
        return (int)r;
    }

    /// <summary>SYS_THREAD_EXIT. Never returns.</summary>
    public static int ExitNativeThread()
    {
        ExitThread(0);
        return 0;                                // unreachable
    }

    /// <summary>SYS_FUTEX_WAIT.</summary>
    public static int NativeFutexWait(long ua, int value, int ms)
    {
        int pid = GetCurrentId();
        if (pid < 0 || (ua & 3) != 0)
            return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsUserRange(ua, 4) == 0)
            return Capability.Fail(Capability.EFAULT);
        long v = UserCopy.ReadU32FromUserOrFault(ua);
        if (v < 0)
            return Capability.Fail(Capability.EFAULT);
        if ((int)v != value)
            return Capability.Fail(Capability.EAGAIN);
        if (ms == 0)
            return Capability.Fail(Capability.ETIMEDOUT);
        long deadline = 0;
        if (ms > 0)
            deadline = Clock.NowUs() + (long)ms * 1000;
        FutexBlock(pid, MmOf(pid), ua, -1, deadline);
        return 0;                                // unreachable
    }

    /// <summary>SYS_FUTEX_WAKE.</summary>
    public static int NativeFutexWake(long ua, int n)
    {
        int pid = GetCurrentId();
        if (pid < 0 || (ua & 3) != 0)
            return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsUserRange(ua, 4) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (n <= 0)
            return 0;
        return FutexWake(MmOf(pid), ua, n, -1);
    }

    /// <summary>SYS_THREAD_CTL.</summary>
    public static long ThreadControl(int op, long a, int b)
    {
        int self = GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (op == M12.Abi.ThreadABI.TC_SET_TCB)
        {
            if ((a & 15) != 0 || UserAccess.IsValidUserBufferForWrite(a, M12.Abi.ThreadABI.TCB_HEAD_SIZE) == 0)
                return Capability.Fail(Capability.EFAULT);
            if (UserCopy.WriteU32ToUser(a + M12.Abi.ThreadABI.TCB_TID, PidOfSlot(self)) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            SetFsBase(self, a);
            LoadFsBase(self);                    // this return is an iretq, not ProcessIretq
            return Table[MmOf(self)].UserStackTop;
        }
        if (op == M12.Abi.ThreadABI.TC_STOP)
            return HoldOthers(self);
        if (op == M12.Abi.ThreadABI.TC_RESUME)
            return ReleaseHeld(self);
        if (op == M12.Abi.ThreadABI.TC_TID)
            return PidOfSlot(self);
        if (op == M12.Abi.ThreadABI.TC_LIVE)
            return GroupSizeOf(MmOf(self));
        if (op == M12.Abi.ThreadABI.TC_STOPS)
            return nativeStops;
        if (op == M12.Abi.ThreadABI.TC_CPUS)
            return SMP.Info(1, 0);
        if (op == M12.Abi.ThreadABI.TC_CLOCK && a == 0)
            return Clock.NowUs();
        if (op == M12.Abi.ThreadABI.TC_CLOCK && a == 1)
            return RTC.NowUs();
        if (op == M12.Abi.ThreadABI.TC_CWD)
        {
            int n = GetCwd(self, a, b);
            if (n < 0)
                return Capability.Fail(-n);
            return n;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    private static int InGroup(int t, int leader)
    {
        if (t != leader && Table[t].ThreadLeader != leader + 1)
            return 0;
        if (Table[t].State == STATE_EMPTY || Table[t].State == STATE_DEAD)
            return 0;
        return 1;
    }

    private static int HoldOthers(int self)
    {
        int leader = MmOf(self);
        if (GroupSizeOf(leader) <= 1)
            return 0;
        if (Table[leader].HoldOwner != 0 && Table[leader].HoldOwner != self + 1)
            return Capability.Fail(Capability.EBUSY);
        Table[leader].HoldOwner = self + 1;
        int running = 0;
        int t = 1;
        while (t < SlotCap)
        {
            if (t != self && InGroup(t, leader) != 0)
            {
                Table[t].Held = 1;
                if (SMP.RunsAnywhere(t) != 0)
                {
                    SMP.Kick(t);
                    running = running + 1;
                }
            }
            t = t + 1;
        }
        if (running != 0)
            return running;
        t = 1;
        while (t < SlotCap)
        {
            if (t != self && InGroup(t, leader) != 0 && StoreRegisters(t) != 0)
            {
                // a TCB that went away: nothing can be said about this thread
                ReleaseHeld(self);
                return Capability.Fail(Capability.EFAULT);
            }
            t = t + 1;
        }
        nativeStops = nativeStops + 1;
        return 0;
    }

    // t's saved registers into its TCB, in the order of TCB_REGS. 0 ok.
    private static int StoreRegisters(int t)
    {
        long fs = GetFsBase(t);
        // the TCB is in the high window since step 4.5 (ThreadMemory): its
        // address whole, the user windows are the only bound
        if (fs <= 0 || UserAccess.IsUserRange(fs, M12.Abi.ThreadABI.TCB_HEAD_SIZE) == 0)
            return 1;
        long at = fs + M12.Abi.ThreadABI.TCB_REGS;
        long ctx = ContextAddr(t);
        int bad = 0;
        int i = 0;
        while (i < M12.Abi.ThreadABI.TCB_REG_COUNT)
        {
            int from = M12.Abi.ProcessContext.CTX_RAX + i * 8;               // rax rbx rcx rdx rsi rdi r8 - r11
            if (i >= 10 && i < 14)
                from = M12.Abi.ProcessContext.CTX_R12 + (i - 10) * 8;
            if (i == 14)
                from = M12.Abi.ProcessContext.CTX_RBP;
            if (i == 15)
                from = M12.Abi.ProcessContext.CTX_RSP;
            if (UserCopy.WriteU64ToUser(at + i * 8, Memory.ReadU64(ctx + from)) != UserCopy.OK)
                bad = 1;
            i = i + 1;
        }
        return bad;
    }

    private static int ReleaseHeld(int self)
    {
        int leader = MmOf(self);
        if (Table[leader].HoldOwner != self + 1)
            return 0;                            // it stopped nobody
        Table[leader].HoldOwner = 0;
        int t = 1;
        while (t < SlotCap)
        {
            if (Table[t].Held != 0 && InGroup(t, leader) != 0)
            {
                Table[t].Held = 0;
                if (Table[t].State == STATE_BLOCKED && Table[t].WaitReason == WAITREASON_HELD)
                {
                    EnsureWakeTables();
                    Table[t].RetSet = 1;         // its result is already in its context
                    Wake(t);
                }
            }
            t = t + 1;
        }
        return 0;
    }

    /// <summary>pid, current and held, would return to user mode now: it waits
    /// for TC_RESUME instead. Never returns (resumed through SwitchTo, which
    /// comes here again, not held any more).</summary>
    private static void HoldSelf(int pid)
    {
        X64.Cli();
        BlockCurrent(WAITREASON_HELD, 0);
        SwitchToNext();
    }
}
