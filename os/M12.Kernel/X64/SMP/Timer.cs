using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The timer interrupt (docs/EN/SmpPlan.md stage 4): the local APIC in
/// TSC-deadline mode, on every CPU - no other local timer mode. Each CPU
/// arms its own next deadline (its area's PCPU_DEADLINE) one period ahead
/// of the last, so the ticks do not drift; Clock is the time, the timer only
/// the wake-up. A CPU without TSC-deadline (QEMU without KVM) cannot run
/// M12: boot stops with a message (the PIT is gone - stage 8). Every tick
/// ends in Tick: the CPU's own count and, on the BSP, the scheduler's
/// periodic work (Process.OnTimerTick; stage 6 spreads it). The timed work
/// (sleeps, alarms) is not the tick's: SysTimer, at its own deadline - the
/// CPU that owns it arms the earlier of its tick and that (Arm).
/// </summary>
public static class Timer
{
    public const int ModeNone = 0, ModeDeadline = 1;
    public const int PeriodMs = 1;

    private static int mode;
    private static long ticks;          // the BSP's ticks (the scheduler's)

    /// <summary>Boot (BSP), after Clock, LAPIC and InterruptController.</summary>
    public static void Initialize()
    {
        notTick = new int[M12.Abi.KernelConstants.CPU_LIMIT];
        if (LAPIC.IsReady() != 0 && LAPIC.HasTscDeadline() != 0 && Clock.TscPerMs() > 0)
        {
            mode = ModeDeadline;
            StartOnThisCpu();
            Terminal.WriteLine("Timer: TSC deadline, 1 ms");
            return;
        }
        // M12's platform has it (docs/EN/SmpPlan.md: TSC deadline only); without
        // it there is no tick - no preemption, no sleep ends. QEMU: -accel kvm
        // -cpu ...,+tsc-deadline (TCG does not offer it).
        PanicScreen.Stop("Timer: this CPU has no TSC-deadline timer (or no x2APIC / calibrated TSC) - M12 cannot run; QEMU needs -accel kvm -cpu ...,+tsc-deadline");
    }

    /// <summary>This CPU's timer: TSC-deadline mode, the first deadline one
    /// period from now (each AP calls it when it goes Online).</summary>
    public static void StartOnThisCpu()
    {
        if (mode != ModeDeadline)
            return;
        int cpu = SMP.CurrentCpu();
        LAPIC.UseTscDeadline();
        long d = Clock.TscAfterMs(PeriodMs);
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_DEADLINE, d);
        LAPIC.ArmDeadline(d);
    }

    /// <summary>Vector LocalTimer, first (local_timer_stub - before the tick
    /// may switch away for good): the EOI and the next deadline.</summary>
    public static void OnLocalTimer()
    {
        int cpu = SMP.CurrentCpu();
        LAPIC.SendEoi();
        Clock.NoteAlive();
        long per = Clock.TscPerMs() * PeriodMs;
        long fired = CpuArea.Get64(cpu, M12.Abi.PerCpu.PCPU_DEADLINE);
        long now = X64.ReadTsc();
        if (now < fired && notTick != null && cpu >= 0 && cpu < notTick.Length)
        {
            // early - not a tick: the system deadline this CPU armed
            // (SysTimer, Arm), or the deadline PushPastWait moved had fired
            // already (the interrupt was pending); the tick stays armed
            notTick[cpu] = 1;
            Arm(cpu);
            return;
        }
        long next = fired + per;
        if (next <= now && per > 0)
        {
            // Fell behind: interrupts were off past whole periods - a long
            // kernel path, a wait for the big kernel lock (it spins with
            // interrupts off), or the host not running this vCPU. No burst
            // of interrupts, but the periods that passed are counted, so
            // this CPU's ticks keep matching the clock (test timer #12 saw
            // them fall behind under load), and the next deadline stays on
            // the period grid.
            long missed = (now - fired) / per;
            int a = CpuArea.Area(cpu);
            if (a != 0)
                Memory.WriteU64(a + M12.Abi.PerCpu.PCPU_TICKS, Memory.ReadU64(a + M12.Abi.PerCpu.PCPU_TICKS) + missed);
            next = fired + (missed + 1) * per;
        }
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_DEADLINE, next);
        Arm(cpu);
    }

    /// <summary>THIS CPU's timer: its next tick (PCPU_DEADLINE), or the
    /// system deadline if this CPU owns it (SysTimer.ArmTsc) and it comes
    /// first - still ahead (one already past waits for the lock, not for a
    /// storm of interrupts: a tick or the idle loop runs it).</summary>
    public static void Arm(int cpu)
    {
        if (mode != ModeDeadline)
            return;
        long d = CpuArea.Get64(cpu, M12.Abi.PerCpu.PCPU_DEADLINE);
        long s = SysTimer.ArmTsc(cpu);
        if (s != 0 && s < d && s > X64.ReadTsc())
        {
            d = s;
            sysArms = sysArms + 1;
        }
        LAPIC.ArmDeadline(d);
    }

    private static int sysArms;        // timers armed for a system deadline (SysTimer) before the tick

    /// <summary>local_timer_stub, after the EOI: an idle AP only counts it (no
    /// process, nothing to preempt; no lock - the holder may be waiting for
    /// this CPU's posted work); otherwise the big kernel lock, then Tick.
    /// An interrupt that is not a tick (a system deadline: SysTimer) runs
    /// the due system work only - an idle CPU in its idle loop, right after.
    /// May not return (a preemptive switch).</summary>
    public static void TickEntry()
    {
        int cpu = SMP.CurrentCpu();
        Lockup.Look(cpu);
        if (notTick != null && cpu >= 0 && cpu < notTick.Length && notTick[cpu] != 0)
        {
            notTick[cpu] = 0;                     // OnLocalTimer: not a tick
            if (Process.GetCurrentId() >= 0 && SysTimer.Due() != 0)
            {
                Bkl.Enter();
                Bkl.HoldFor(2);
                SysTimer.RunDue();
                Bkl.Exit();
            }
            return;
        }
        if (cpu != 0)
        {
            if (Process.GetCurrentId() < 0)
            {
                CountTick(cpu);
                return;
            }
            // (A lock-free path for a busy AP's tick - its slice and CPU time
            // per CPU, the lock only at the slice's end - was tried and taken
            // out again: `test cthread` lost a futex wakeup with it. The
            // PCPU_ACCT flush in Bkl.Enter stays, idle.)
        }
        else if (Process.GetCurrentId() < 0 && Bkl.TryEnter() == 0)
        {
            // the BSP idles and another CPU holds the lock: never wait for the
            // lock here (its holder may be waiting for this CPU: posted work).
            // The periodic work waits for a tick that finds the lock free;
            // the timed work is not the tick's (SysTimer: any CPU with the
            // lock runs it - the idle loop does, right after this)
            CountTick(cpu);
            skipped = skipped + 1;
            return;
        }
        else if (Process.GetCurrentId() < 0)
        {
            Tick();                               // TryEnter took it
            Bkl.Exit();
            return;
        }
        Bkl.Enter();
        PushPastWait(cpu);
        Bkl.HoldFor(2);
        Tick();
        Bkl.Exit();
    }

    /// <summary>A busy CPU's tick waited for the big kernel lock: if its next
    /// deadline (armed in OnLocalTimer, one period after this tick) passed
    /// meanwhile, it is armed a period from now - the periods in between
    /// counted as ticks, as OnLocalTimer does. Else every tick waited ~a
    /// lock hold, the next fired at once on the iretq and waited again: the
    /// process ran nothing in between (`test timer` E: 75 ms between two of
    /// its syscalls, not preempted once, under two 3 ms lock holders).</summary>
    private static void PushPastWait(int cpu)
    {
        long per = Clock.TscPerMs() * PeriodMs;
        long next = CpuArea.Get64(cpu, M12.Abi.PerCpu.PCPU_DEADLINE);
        long now = X64.ReadTsc();
        if (per <= 0 || next > now)
            return;
        long missed = (now - next) / per + 1;
        int a = CpuArea.Area(cpu);
        if (a != 0)
            Memory.WriteU64(a + M12.Abi.PerCpu.PCPU_TICKS, Memory.ReadU64(a + M12.Abi.PerCpu.PCPU_TICKS) + missed);
        next = next + missed * per;
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_DEADLINE, next);
        Arm(cpu);
        pushed = pushed + 1;
    }

    private static int pushed;         // deadlines pushed past a lock wait (PushPastWait)
    // [cpu] 1 = its last timer interrupt was not a tick (a system deadline,
    // or the stale one of a pushed deadline)
    private static int[] notTick;      // made in Initialize (kernel arrays are made at run time)

    public static int PushedDeadlines()
    {
        return pushed;
    }

    /// <summary>Timers armed for a system deadline ahead of the tick (SysTimer).</summary>
    public static int SysArms()
    {
        return sysArms;
    }

    private static int skipped;        // idle BSP ticks whose periodic work waited (lock busy)

    /// <summary>Idle BSP ticks whose periodic system work found the lock busy.</summary>
    public static int SkippedTicks()
    {
        return skipped;
    }

    private static void CountTick(int cpu)
    {
        int a = CpuArea.Area(cpu);
        if (a != 0)
            Memory.WriteU64(a + M12.Abi.PerCpu.PCPU_TICKS, Memory.ReadU64(a + M12.Abi.PerCpu.PCPU_TICKS) + 1);
    }

    /// <summary>Every tick, on the CPU that took it, under the big kernel lock:
    /// its count; on the BSP the system's work (entropy, GC, sleepers ...);
    /// on every CPU its process's time and preemption (Scheduler.OnTimerTick).</summary>
    public static void Tick()
    {
        int cpu = SMP.CurrentCpu();
        CountTick(cpu);
        if (cpu == 0)
        {
            ticks = ticks + 1;
            Entropy.OnTick();
        }
        Scheduler.OnTimerTick(cpu);
    }

    public static int Mode()
    {
        return mode;
    }

    /// <summary>The BSP's processed ticks: the periodic system work's runs
    /// (Tick on the BSP) - fewer than its timer ticks (CpuTicks(0)) by the
    /// missed periods and the skipped ticks.</summary>
    public static long Ticks()
    {
        return ticks;
    }

    /// <summary>cpu's ticks.</summary>
    public static long CpuTicks(int cpu)
    {
        return CpuArea.Get64(cpu, M12.Abi.PerCpu.PCPU_TICKS);
    }
}
