namespace M12.Kernel;

/// <summary>
/// Named kernel locks - the SMP-ready way to protect shared kernel state.
/// A slot is a spinlock taken with interrupts off (SpinLock.AcquireIrqSave,
/// docs/EN/SmpPlan.md stage 2) from UseSpinLocks on (boot, after Memory: the
/// lock words are frames); before that only the BSP runs, with interrupts
/// off, and a slot is interrupts off alone. Code written against KLock
/// needed no second pass.
///
/// Rules, valid on one CPU already and checked here where they can be:
///   * short, leaf sections: never block, sleep or switch away holding one
///     (the abandoned-frame paths - SwitchToNext - must not hold a KLock);
///   * a slot is never taken again by its holder: on one CPU that is a
///     harmless nested cli, on SMP a spinlock that spins forever (the hang
///     the first SMP attempt hit). Acquire counts it (Nested() must stay 0;
///     `test irq` checks it);
///   * more than one slot: in increasing slot order (deadlock-free on SMP).
///
/// Users: PCI (Dev: the PCI device table, Core/PCI.cs), InterruptController + UserDriver's line owners
/// (Irq), Process.Notify (Notify), PciConfig (Pci), ProcessRegistry (Proc),
/// Scheduler (Sched: taken with or without the big kernel lock - the idle
/// loop looks at its queue under Sched alone).
/// </summary>
public static class KLock
{
    // slot numbers are the nesting order (rule 3): Dev may take Irq / Pci
    // inside, Irq (OnLine) takes Notify inside
    public const int Dev = 0;           // the device table, grants, DMA regions (Core/PCI.cs)
    public const int Irq = 1;           // InterruptController lines + the I/O APIC's two-step registers
    public const int Notify = 2;        // notification bits + the NOTIFY wait
    public const int Pci = 3;           // PCI configuration space: the 0xCF8 / 0xCFC pair
    public const int Proc = 4;          // the process registry: its list and the Pid counter (ProcessRegistry.cs)
    public const int Sched = 5;         // the scheduler's tables: ready rings, sleep queue, Where/Level/RunningOn (Scheduler.cs)
    public const int RunTime = 6;        // the running time's two words (Clock.NoteAlive: the timer interrupt, a leaf)
    public const int Slots = 8;

    private static int[]? held;          // [slot] depth, changed only by the CPU holding it
    private static int[]? word;          // [slot] its spinlock (SpinLock.Create), null before UseSpinLocks
    private static int nested;          // acquisitions of a slot already held - must stay 0
    private static int lastNested;      // its slot + 1

    /// <summary>Boot, after Memory: every slot becomes a spinlock. 0 = done,
    /// -1 = no memory (the slots stay interrupts-off only: one CPU).</summary>
    public static int UseSpinLocks()
    {
        if (held == null)
            held = new int[Slots];          // made here, under the boot's lock: Acquire may run without the big kernel lock (Sched in the idle loop)
        int[] w = new int[Slots];
        int i = 0;
        while (i < Slots)
        {
            w[i] = SpinLock.Create();
            if (w[i] == 0)
                return -1;
            i = i + 1;
        }
        word = w;
        return 0;
    }

    /// <summary>1 iff the slots are spinlocks.</summary>
    public static int OnSpinLocks()
    {
        if (word == null)
            return 0;
        return 1;
    }

    /// <summary>Take slot; returns what Release needs (the saved flags).
    /// Taken again by its holder it is counted (Nested) and not taken
    /// twice - on SMP that would spin forever.</summary>
    public static int Acquire(int slot)
    {
        int flags = M12.Arch.Common.X64.SaveFlagsAndCli();
        if (held == null)
            held = new int[Slots];
        if (slot >= 0 && slot < Slots)
        {
            int mine = 1;
            if (word != null)
                mine = SpinLock.HeldByMe(word[slot]);
            if (held[slot] != 0 && mine != 0)
            {
                nested = nested + 1;
                lastNested = slot + 1;
            }
            else if (word != null)
                SpinLock.Acquire(word[slot]);
            held[slot] = held[slot] + 1;
        }
        return flags;
    }

    public static void Release(int slot, int flags)
    {
        if (held != null && slot >= 0 && slot < Slots && held[slot] > 0)
        {
            held[slot] = held[slot] - 1;
            if (held[slot] == 0 && word != null)
                SpinLock.Release(word[slot]);
        }
        M12.Arch.Common.X64.RestoreFlags(flags);
    }

    /// <summary>How often a held slot was taken again (a would-be SMP
    /// deadlock); 0 = none.</summary>
    public static int Nested()
    {
        return nested;
    }

    /// <summary>The slot (+1) of the last nested acquisition, 0 = none.</summary>
    public static int LastNested()
    {
        return lastNested;
    }
}
