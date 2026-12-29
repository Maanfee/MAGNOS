namespace M12.Kernel;
using X64 = M12.Arch.Common.X64;

/// <summary>
/// The big kernel lock held without end. Every kernel entry takes
/// it (Bkl), so a holder that never lets go - a kernel loop that waits for
/// something that does not come, a CPU stopped inside one instruction - stops
/// every other CPU at its next entry, the console's driver too: a machine that
/// just hangs, with nothing said. Every CPU looks: at its tick (Timer.TickEntry)
/// and while it waits for the lock (Bkl.Enter, interrupts off). The same hold
/// seen for WarnMs: one CPU sends every other one an NMI, which makes it say where
/// it is, and draws that (PanicScreen) and sends it to COM1; the machine goes on
/// if the holder does. Still the same hold at StopMs - past every limit the kernel
/// waits for another CPU itself (30 s: TLBShootdown, SMP.StopRemote) - it is
/// drawn again and that CPU stops.
///
/// The time is counted in steps of at most StepMs of the CPU that looks: a
/// machine that stood still (a paused VM) is not a held lock.
/// </summary>
public static class Lockup
{
    public const int WarnMs = 10000;
    public const int StopMs = 40000;
    private const int StepMs = 2;
    private const int Callers = 5;
    private const int ProbeMs = 200;

    private static long[] hold;          // [cpu] the hold it saw last (its start, TSC)
    private static long[] last;          // [cpu] when it looked last (TSC)
    private static long[] seen;          // [cpu] for how long it has been this one (TSC counts)
    private static int owner;            // CPU + 1: the one that reports (an atomic word), 0 none
    private static int stage;            // 1 warned, 2 stopped
    private static long warned;          // the hold it warned about

    private static int probe;            // the NMI round, 0 none yet
    private static int probing;          // 1 while one is on
    private static int[] answered;       // [cpu] the round it answered
    private static long[] rip;           // [cpu] where the NMI found it
    private static long[] ring;          // [cpu] its CS
    private static long[] callers;       // [cpu * Callers + k] its callers, kernel code only
    /// <summary>NMIs that were not ours (nor QEMU's monitor's, which are few).</summary>
    public static int StrayNmis;

    /// <summary>Process.BootUserland is done: from here on no hold is long.</summary>
    public static void Initialize()
    {
        int n = SMP.CpuCount();
        int w = Atomic.Words(4);
        if (w == 0)
            return;
        last = new long[n];
        seen = new long[n];
        answered = new int[n];
        rip = new long[n];
        ring = new long[n];
        callers = new long[n * Callers];
        owner = w;
        hold = new long[n];                      // last: Look starts with it
    }

    /// <summary>CPU c looks at the lock (interrupts off, the lock not held by
    /// it). Cheap: it runs at every tick and in a spin loop.</summary>
    public static void Look(int c)
    {
        if (hold == null || c < 0 || c >= hold.Length || PanicScreen.Stopped != 0)
            return;
        int h = Bkl.Holder();
        long s = Bkl.HoldSince();
        long now = X64.ReadTsc();
        long d = now - last[c];
        last[c] = now;
        if (h == 0 || h == c + 1 || s != hold[c])
        {
            hold[c] = s;
            seen[c] = 0;
            if (stage != 0 && HoldEnded(h, s) != 0 && Atomic.Load(owner) == c + 1)
                WentOn(c);
            return;
        }
        long ms = Clock.TscPerMs();
        if (d > ms * StepMs)
            d = ms * StepMs;
        if (d > 0)
            seen[c] = seen[c] + d;
        if (seen[c] < ms * WarnMs)
            return;
        if (stage == 0 && Atomic.CompareExchange(owner, c + 1, 0) == 0)
        {
            stage = 1;
            warned = s;
            Report(c, h - 1, 0);
        }
        else if (stage == 1 && Atomic.Load(owner) == c + 1 && seen[c] >= ms * StopMs)
        {
            stage = 2;
            Report(c, h - 1, 1);
        }
    }

    // The hold warned about is over: the lock let go (h == 0) or taken anew
    // (another start). It used to look at the start alone, and Bkl.Exit leaves
    // HoldSince as it was: a lock let go that nobody took again kept the
    // warning on.
    private static int HoldEnded(int h, long s)
    {
        return h == 0 || s != warned ? 1 : 0;
    }

    // the holder let go after all: said (the box stays until something draws over it)
    private static void WentOn(int c)
    {
        PanicScreen.Mirror(1);
        PanicScreen.NewLine();
        PanicScreen.BeginHere();
        PanicScreen.Put("Magnos went on: the kernel lock was let go after all (below: where the CPUs were)");
        PanicScreen.NewLine();
        PanicScreen.End();
        PanicScreen.Mirror(0);
        stage = 0;
        Atomic.Store(owner, 0);
    }

    private static void Report(int me, int holder, int stop)
    {
        int n = hold.Length;
        probe = probe + 1;
        probing = 1;
        int c = 0;
        while (c < n)
        {
            if (c != me && SMP.IsOnline(c) != 0)
                LAPIC.SendNmi(SMP.ApicIdOf(c));
            c = c + 1;
        }
        long end = X64.ReadTsc() + Clock.TscPerMs() * ProbeMs;
        int left = 1;
        while (left != 0 && X64.ReadTsc() < end)
        {
            left = 0;
            c = 0;
            while (c < n)
            {
                if (c != me && SMP.IsOnline(c) != 0 && answered[c] != probe)
                    left = 1;
                c = c + 1;
            }
            X64.Pause();
        }
        probing = 0;
        if (stop != 0)
            PanicScreen.Stopped = 1;
        PanicScreen.Mirror(1);
        PanicScreen.NewLine();
        if (stop != 0)
            PanicScreen.Begin();
        else
            PanicScreen.BeginHere();
        PanicScreen.Put(stop != 0 ? "MAGNOS STOPPED" : "Magnos does not go on");
        PanicScreen.Put(" - the kernel lock is held for ");
        PanicScreen.PutInt(seen[me] / Clock.TscPerMs() / 1000);
        PanicScreen.Put(" s. Please take a photo of this screen.");
        PanicScreen.NewLine();
        PanicScreen.Put("Holder: ");
        PanicScreen.PutLock();
        PanicScreen.Put("; CPU ");
        PanicScreen.PutInt(me);
        PanicScreen.Put(" says this");
        int w = TLBShootdown.WaitsFor;
        if (w >= 0)
        {
            PanicScreen.Put("; a shootdown waits for CPU ");
            PanicScreen.PutInt(w);
        }
        w = SMP.StopWaitsFor;
        if (w >= 0)
        {
            PanicScreen.Put("; a stop waits for CPU ");
            PanicScreen.PutInt(w);
        }
        if (StrayNmis != 0)
        {
            PanicScreen.Put("; NMIs nobody here sent: ");
            PanicScreen.PutInt(StrayNmis);
        }
        PanicScreen.NewLine();
        Line(holder);
        c = 0;
        while (c < n)
        {
            if (c != holder && c != me && SMP.IsOnline(c) != 0)
                Line(c);
            c = c + 1;
        }
        if (stop == 0 && PanicScreen.Stopped != 0)
            return;                              // another CPU stopped the machine meanwhile: the screen is its
        PanicScreen.End();
        PanicScreen.Mirror(0);
        while (stop != 0)
        {
            X64.Cli();
            X64.Hlt();
        }
    }

    // one CPU: where its NMI found it
    private static void Line(int c)
    {
        if (stage == 1 && PanicScreen.Stopped != 0)
            return;
        PanicScreen.Put("CPU ");
        PanicScreen.PutInt(c);
        PanicScreen.Put(":");
        PanicScreen.PutProcess(c);
        if (answered[c] != probe)
            PanicScreen.Put(" - DOES NOT ANSWER AN NMI (stopped inside one instruction: a device that does not answer?)");
        else if ((ring[c] & 3) != 0)
        {
            PanicScreen.Put(", in user code at ");
            PanicScreen.PutHex(rip[c]);
        }
        else
        {
            PanicScreen.Put(", in the kernel at ");
            PanicScreen.PutHex(rip[c]);
            int k = 0;
            while (k < Callers && callers[c * Callers + k] != 0)
            {
                PanicScreen.Put(" < ");
                PanicScreen.PutHex(callers[c * Callers + k]);
                k = k + 1;
            }
        }
        PanicScreen.NewLine();
    }

    /// <summary>isr.asm vector 2 (Process.DiagNmi): where this CPU was. 1 = our
    /// NMI. The CPU by its x2APIC ID, not GS (an NMI may come between the kernel's
    /// entry and its swapgs). Nothing here faults: only frames on the kernel's
    /// stacks are followed, each above the one before and in the same stack.</summary>
    public static int OnNmi(long at, long rbp, long cs)
    {
        if (probing == 0)
            return 0;
        int id = LAPIC.GetId();
        int c = 0;
        while (c < answered.Length && SMP.ApicIdOf(c) != id)
            c = c + 1;
        if (c == answered.Length || answered[c] == probe)
            return 0;
        rip[c] = at;
        ring[c] = cs;
        int k = 0;
        while (k < Callers)
        {
            callers[c * Callers + k] = 0;
            k = k + 1;
        }
        if ((cs & 3) == 0)
        {
            k = 0;
            while (k < Callers && (rbp & 7) == 0 && KernelStacks.InStack(rbp) != 0)
            {
                callers[c * Callers + k] = Memory.ReadU64(rbp + 8);
                long up = Memory.ReadU64(rbp);
                if (up <= rbp || up - rbp > KernelStacks.StackPages * Memory.FrameSize)
                    break;
                rbp = up;
                k = k + 1;
            }
        }
        answered[c] = probe;                     // last: the reporter reads the rest after it
        return 1;
    }

    /// <summary>PI_SMP 160 (`test panic`..., CAP_SYS_ADMIN): the kernel stops on
    /// purpose. 1 a kernel page fault, 2 Stop, 4 a page fault while a warning is drawn; n >= 1000: the big kernel lock held
    /// for n ms (past StopMs the machine stops).</summary>
    public static int Test(int how)
    {
        if (Capability.Has(Process.GetCurrentId(), Capability.CAP_SYS_ADMIN) == 0)
            return Capability.Fail(Capability.EPERM);
        if (how == 4)
            PanicScreen.BeginHere();             // as the CPU that warns: its box is not complete
        if (how == 1 || how == 4)
            return Memory.ReadU32(0x7E0000001000L);             // nothing is mapped there
        if (how == 2)
            PanicScreen.Stop("test panicstop: the kernel stops on purpose");
        if (how == 3)
        {
            // HoldEnded on made-up values (`test caps` 304): the lock let go
            // with the start unchanged ends the hold; held on, it does not
            long w = warned;
            warned = 0x5A5A;
            int ok = HoldEnded(0, 0x5A5A) == 1 && HoldEnded(2, 0x5A5A) == 0 && HoldEnded(2, 0x5A5B) == 1 ? 1 : 0;
            warned = w;
            return ok;
        }
        if (how == 5)
            return PanicScreen.ClaimTest();      // who draws, of several CPUs
        if (how < 1000)
            return Capability.Fail(Capability.EINVAL);
        long end = Clock.NowUs() + (long)how * 1000;
        while (Clock.NowUs() < end)
        {
            TLBShootdown.ServicePending(SMP.CurrentCpu());
            X64.Pause();
        }
        return stage;                            // (the CPU that warned has not looked yet)
    }
}
