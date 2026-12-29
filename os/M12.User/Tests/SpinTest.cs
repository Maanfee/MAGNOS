namespace M12.User;

/// <summary>
/// `test spin`: atomics, spinlocks and preemption (Core/SMP/*.cs,
/// docs/EN/SmpPlan.md stage 2) through PI_SPIN:
///   A  the kernel's self-test: every Interlocked intrinsic's result and the
///      word it leaves (32 and 64 bit, wrap), the lock API on one lock -
///      TryAcquire / IsHeld / HeldByMe, tickets one per acquisition, held =
///      preemption off, IrqSave = interrupts off inside, counts restored
///   B  the KLock slots are spinlocks; at a syscall this CPU's preemption
///      count is 0; no underflow, no long wait
///   C  stress: 8 processes and this one each make 100 x 400 locked
///      read-pause-write increments of one counter while the timer preempts
///      them between calls - the total is exact (no lost update). With one
///      CPU running this checks the lock's bookkeeping under switching; from
///      stage 5 on the same test runs with the CPUs really in parallel.
///   D  KLock never taken again by its holder (PI_IRQ 8); kernel invariants
///   E  stage 5: every idle Online CPU at once - locked and atomic increments of
///      one counter exact; unlocked ones reported (lost updates = overlap)
/// </summary>
public static partial class Test
{
    private const int SpinProcs = 8;
    private const int SpinCalls = 100;
    private const int SpinEach = 400;

    private static int SpinInfo(int what, int arg)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SPIN, what, arg);
    }

    private static void SpinWork()
    {
        int i = 0;
        while (i < SpinCalls)
        {
            SpinInfo(1, SpinEach);
            i = i + 1;
        }
    }

    private static void RunSpinTest()
    {
        PxBegin();
        // A
        PxEq(1, SpinInfo(0, 0), 0);
        PxEq(2, SpinInfo(0, 0), 0);                              // again: same lock, reset

        // B
        PxEq(10, SpinInfo(4, 0), 1);
        PxEq(11, SpinInfo(5, 0), 0);
        PxEq(12, SpinInfo(8, 0), 0);
        PxEq(13, SpinInfo(7, 0), 0);
        PxEq(14, SpinInfo(10, 0) >= 0 ? 1 : 0, 1);
        PxEq(15, SpinInfo(99, 0) < 0 ? 1 : 0, 1);
        PxEq(16, SpinInfo(1, -1) < 0 ? 1 : 0, 1);

        // C
        PxEq(20, SpinInfo(3, 0), 0);
        int[] kids = new int[SpinProcs];
        int k = 0;
        while (k < SpinProcs)
        {
            int c = Sys.Fork();
            if (c == 0)
            {
                SpinWork();
                Sys.ExitStatus(0);
            }
            kids[k] = c;
            k = k + 1;
        }
        SpinWork();
        int reaped = 0;
        k = 0;
        while (k < SpinProcs)
        {
            if (kids[k] > 0 && Sys.Wait(kids[k]) == kids[k])
                reaped = reaped + 1;
            k = k + 1;
        }
        PxEq(21, reaped, SpinProcs);
        int total = SpinInfo(2, 0);
        PxEq(22, total, (SpinProcs + 1) * SpinCalls * SpinEach);
        PxEq(23, SpinInfo(5, 0), 0);
        PxEq(24, SpinInfo(8, 0), 0);
        PxEq(25, SpinInfo(7, 0), 0);
        PxEq(26, SpinInfo(9, 0), 0);                             // the kernel is never preempted holding one

        // E - stage 5: every Online CPU at once, really in parallel (posted to
        // the APs, the BSP too): locked and atomic increments are exact; the
        // unlocked ones are reported (lost updates show the CPUs overlap)
        int cpus = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 0, 0);
        int n = 20000;
        int locked = SpinInfo(11, n);
        int ran = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 30, 0);
        // stage 6: the idle CPUs join (a busy one would need the lock this holds)
        PxEq(40, ran >= 1 && ran <= Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 1, 0) ? 1 : 0, 1);
        PxEq(41, locked, ran * n);
        int atomic = SpinInfo(12, n * 5);
        int ran2 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 30, 0);   // who joined this time
        PxEq(42, atomic, ran2 * n * 5);
        int racy = SpinInfo(13, n);
        int ran3 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 30, 0);
        PxEq(43, racy > 0 && racy <= ran3 * n ? 1 : 0, 1);
        int waits = SpinInfo(6, 0);
        PxEq(44, SpinInfo(7, 0), 0);
        if (cpus > 1)
        {
            Console.Write("spin: ");
            Console.Write(ran);
            Console.Write(" CPUs at once - lock waits ");
            Console.Write(waits);
            Console.Write(", unlocked increments kept ");
            Console.Write(racy);
            Console.Write(" of ");
            Console.WriteLine(ran * n);
        }

        // D
        PxEq(30, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_IRQ, 8, 0), 0);
        PxKernelClean(31);
        if (pxBad == 0)
            TestVerdict.Pass("spin (stages 2 + 5: atomics 32/64 bit, ticket spinlocks - tickets, holder, IrqSave, preemption off while held; KLock slots are spinlocks; {0} locked increments by 9 processes, exact; {1} checks)", total, pxChecks);
        else
            TestVerdict.Fail("spin: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
    }
}
