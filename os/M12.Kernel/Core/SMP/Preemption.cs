namespace M12.Kernel;

/// <summary>
/// Preemption off / on (docs/EN/SmpPlan.md stage 2): a count per CPU (its
/// area's PCPU_PREEMPT word - only that CPU changes it). While it is above
/// 0 the timer does not switch this CPU to another process: it marks a
/// reschedule due (PCPU_RESCHED) instead, which the scheduler takes when
/// the count is back to 0 (stage 6). Spinlocks hold it up while held.
/// Today the kernel itself is never preempted (it runs with interrupts off
/// outside the idle loop), so a deferred tick only shows a bug - Deferred.
/// Before SMP.Discover (no areas) every call is a no-op.
/// </summary>
public static class Preemption
{
    private static int underflows;      // Enable without Disable (0 expected)
    private static int deferred;        // ticks that found preemption off

    public static void Disable()
    {
        int a = CpuArea.Area(SMP.CurrentCpu());
        if (a != 0)
            Atomic.Increment(a + M12.Abi.PerCpu.PCPU_PREEMPT);
    }

    public static void Enable()
    {
        int a = CpuArea.Area(SMP.CurrentCpu());
        if (a == 0)
            return;
        if (Atomic.Decrement(a + M12.Abi.PerCpu.PCPU_PREEMPT) < 0)
        {
            Atomic.Store(a + M12.Abi.PerCpu.PCPU_PREEMPT, 0);
            underflows = underflows + 1;
        }
    }

    /// <summary>This CPU's count (0 = it may be preempted).</summary>
    public static int Count()
    {
        return CpuArea.Get(SMP.CurrentCpu(), M12.Abi.PerCpu.PCPU_PREEMPT);
    }

    /// <summary>The timer: 1 = switch now, 0 = preemption is off - the
    /// reschedule is marked due on this CPU instead.</summary>
    public static int MayPreempt()
    {
        int c = SMP.CurrentCpu();
        if (CpuArea.Get(c, M12.Abi.PerCpu.PCPU_PREEMPT) <= 0)
            return 1;
        CpuArea.Set(c, M12.Abi.PerCpu.PCPU_RESCHED, 1);
        deferred = deferred + 1;
        return 0;
    }

    public static int Underflows()
    {
        return underflows;
    }

    public static int Deferred()
    {
        return deferred;
    }
}
