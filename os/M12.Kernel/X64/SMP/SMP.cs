using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The CPUs (docs/EN/SmpPlan.md). Stage 1, discovery: the table of usable CPUs
/// comes from the MADT (ACPI.cs - enabled entries only; an online-capable
/// one is counted but not used yet), the BSP is the entry whose x2APIC ID is
/// the one this CPU reads (LAPIC.GetId), and every CPU gets its area
/// (CpuArea). The BSP is Online, the others Discovered: nothing starts them
/// yet (stage 3: INIT-SIPI-SIPI). Each CPU's state moves only through
/// CpuArea.CompareExchangeState, so the BSP and an AP never both win a step.
/// Without the MADT or x2APIC there is exactly one CPU, the BSP.
/// </summary>
public static class SMP
{
    private static int cpus;        // CPUs in the table (index 0 = the BSP)
    private static int[] apicIds;   // [cpu] x2APIC ID
    private static int bspIndex;    // the MADT entry the BSP was (before the reorder)
    private static int ready;
    private static int gsReady;     // GS.base holds this CPU's area in the kernel (stage 6)
    public const int MsrGsBase = -1073741567;          // 0xC0000101 IA32_GS_BASE
    public const int MsrKernelGsBase = -1073741566;    // 0xC0000102 IA32_KERNEL_GS_BASE

    /// <summary>1 once GS.base = the CPU's area (BSP: Discover; an AP: before
    /// its first C#).</summary>
    public static int GsReady()
    {
        return gsReady;
    }

    /// <summary>Build the CPU table and the per-CPU areas; report them.
    /// After Memory.Initialize (areas are frames).</summary>
    public static void Discover()
    {
        int bspId = LAPIC.GetId();
        int found = ACPI.GetCpuCount();
        apicIds = new int[found + 1];
        cpus = 0;
        bspIndex = -1;
        if (bspId < 0)
            bspId = 0;
        apicIds[0] = bspId;                       // the BSP first, always
        cpus = 1;
        int i = 0;
        while (i < found)
        {
            int id = ACPI.GetCpuApicId(i);
            if (id == bspId)
                bspIndex = i;
            else if (ACPI.GetCpuEnabled(i) == 1)
            {
                apicIds[cpus] = id;
                cpus = cpus + 1;
            }
            i = i + 1;
        }
        if (CpuArea.Allocate(cpus) != 0)
        {
            Terminal.WriteLine("SMP: no memory for the per-CPU areas - one CPU");
            cpus = 1;
            return;
        }
        i = 0;
        while (i < cpus)
        {
            CpuArea.Set(i, M12.Abi.PerCpu.PCPU_APIC_ID, apicIds[i]);
            i = i + 1;
        }
        CpuArea.CompareExchangeState(0, M12.Abi.PerCpu.CPU_DISCOVERED, M12.Abi.PerCpu.CPU_ONLINE);
        // the BSP runs the processes: it may hold any address space's translations
        CpuArea.Set64(0, M12.Abi.PerCpu.PCPU_CR3, X64.ReadCR3());
        CpuArea.Set(0, M12.Abi.PerCpu.PCPU_USERSPACES, 1);
        // stage 6: GS.base = the BSP's area in the kernel (swapgs on every ring
        // change; KERNEL_GS_BASE = the user's 0), and an idle stack of its own
        // (the scheduler idles there, ProcessIretq builds its frame there)
        X64.WriteMsr(MsrGsBase, CpuArea.Area(0));
        X64.WriteMsr(MsrKernelGsBase, 0);
        gsReady = 1;
        long idle = Memory.AllocContiguous(StackFrames, 1, 0x7FFFF000L);
        if (idle != 0)
            CpuArea.Set64(0, M12.Abi.PerCpu.PCPU_KSTACK, idle + StackFrames * 4096L);
        ready = 1;
        Report();
    }

    private static void Report()
    {
        Terminal.Write("SMP: ");
        Terminal.Write(cpus);
        Terminal.Write(" CPU(s), BSP x2APIC ID=");
        Terminal.Write(apicIds[0]);
        Terminal.Write(", I/O APICs=");
        Terminal.Write(ACPI.GetIoApicCount());
        Terminal.Write(", overrides=");
        Terminal.Write(ACPI.GetOverrideCount());
        if (ACPI.GetOnlineCapableCpus() > 0)
        {
            Terminal.Write(", online-capable (unused)=");
            Terminal.Write(ACPI.GetOnlineCapableCpus());
        }
        if (bspIndex < 0)
            Terminal.Write(" (BSP not in the MADT)");
        Terminal.WriteLine("");
    }

    public static int CpuCount()
    {
        return cpus;
    }

    /// <summary>Magnos needs at least MinCpus processors (SMP: its design -
    /// drivers, servers and programs on separate CPUs - and its tests assume
    /// it; a single-core PC is not a target). have: the CPUs the MADT lists
    /// (after Discover) or that came Online (after StartAps). Fewer: the boot
    /// stops here with a message on the screen (and the serial log), as
    /// Timer.Initialize does without a TSC-deadline timer.</summary>
    public const int MinCpus = 2;

    public static void RequireCpus(int have, string what)
    {
        if (have >= MinCpus)
            return;
        X64.Cli();
        Terminal.DebugMode = true;              // the message must be seen
        Terminal.WriteLine("");
        Terminal.WriteLine("Magnos cannot run on a single-core computer.");
        Terminal.Write("It needs at least 2 CPU cores; ");
        Terminal.Write(what);
        Terminal.Write(have);
        Terminal.WriteLine(".");
        Terminal.WriteLine("(QEMU: start it with -smp 2 or more.) The system is halted.");
        PanicScreen.Stop("Magnos cannot run on a single-core computer: it needs at least 2 CPU cores (QEMU: -smp 2 or more).");
    }

    /// <summary>1 iff cpu is running (online).</summary>
    public static int IsOnline(int cpu)
    {
        if (cpu < 0 || cpu >= cpus)
            return 0;
        if (CpuArea.State(cpu) == M12.Abi.PerCpu.CPU_ONLINE)
            return 1;
        return 0;
    }

    /// <summary>cpu's x2APIC ID, -1 if there is no such CPU.</summary>
    public static int ApicIdOf(int cpu)
    {
        if (cpu < 0 || cpu >= cpus)
            return -1;
        return apicIds[cpu];
    }

    // ---- stage 3: starting the APs (INIT-SIPI-SIPI) ----

    private const int StackFrames = 16;         // a CPU's own (boot / idle) stack: 64 KB - Runtime/runtime.asm m12_rt_stack_top knows it
    private const int SipiWaitUs = 200;         // after the first SIPI (the MP protocol: 200 us)
    private const int StartTimeoutUs = 100000;  // after the second: then Failed
    private static int trampoline;              // 1 = installed
    private static int failed;                  // CPUs that did not answer
    private static int probeState;              // a state word for StartProbe
    private static int lastStartUs;             // the last start's time to Online / to giving up

    /// <summary>Boot, after X64.Sti and Clock.CalibrateTsc, before any
    /// process: each Discovered AP in turn Prepared (its stack) ->
    /// Starting (INIT, SIPI, SIPI) -> Online (the AP's own step) or, after
    /// the timeout, Failed (the BSP's step) - one compare-exchange decides
    /// which, so a late AP never runs as Online behind a CPU marked
    /// Failed. Nothing is scheduled on the APs (stage 3).</summary>
    public static void StartAps()
    {
        if (ready == 0 || cpus <= 1 || LAPIC.IsReady() == 0)
            return;
        if (ApEntry.InstallTrampoline() <= 0)
        {
            // (ApTrampoline.asm: a PML4 above 4 GB, or CR4.PCIDE) - one CPU
            Terminal.WriteLine("SMP: the APs cannot take the BSP's CR3 / CR4 - running on one CPU");
            return;
        }
        trampoline = 1;
        int i = 1;
        while (i < cpus)
        {
            StartOne(i);
            i = i + 1;
        }
        Terminal.Write("SMP: ");
        Terminal.Write(OnlineCount());
        Terminal.Write(" of ");
        Terminal.Write(cpus);
        Terminal.Write(" CPU(s) online");
        if (failed > 0)
        {
            Terminal.Write(", failed ");
            Terminal.Write(failed);
        }
        Terminal.WriteLine("");
    }

    private static void StartOne(int cpu)
    {
        long stack = Memory.AllocContiguous(StackFrames, 1, 0x7FFFF000L);
        if (stack == 0)
        {
            GiveUp(cpu);
            return;
        }
        // its TSS (loaded by the AP itself, ApEntry.LoadGdtTss): RSP0 = this
        // stack, IST1 = a #DF stack of its own, no I/O bitmap
        long ist = Memory.AllocFrame();
        if (ist == 0 || ist >= 0x7FFFF000L)
        {
            // nothing of this CPU may stay allocated: the stack's frames and
            // an IST frame out of reach go back
            int k = 0;
            while (k < StackFrames)
            {
                Memory.ReleaseFrame(stack + k * 4096L);
                k = k + 1;
            }
            if (ist != 0)
                Memory.ReleaseFrame(ist);
            GiveUp(cpu);
            return;
        }
        long top = stack + StackFrames * 4096L;
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_KSTACK, top);
        int tss = CpuArea.Area(cpu) + M12.Abi.PerCpu.PCPU_TSSAREA;
        Memory.WriteU64(tss + 4, top);
        Memory.WriteU64(tss + 36, ist + 4096);
        Memory.WriteU32(tss + 100, 104 << 16);
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_TSS, tss);
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_ISTACK, ist + 4096);
        AddStartEntry(cpu, top);
        CpuArea.CompareExchangeState(cpu, M12.Abi.PerCpu.CPU_DISCOVERED, M12.Abi.PerCpu.CPU_PREPARED);
        int st = CpuArea.Area(cpu) + M12.Abi.PerCpu.PCPU_STATE;
        if (Start(st, apicIds[cpu], StartTimeoutUs) != M12.Abi.PerCpu.CPU_ONLINE)
            failed = failed + 1;
    }

    // cpu cannot be started (no memory): Discovered -> Failed
    private static void GiveUp(int cpu)
    {
        CpuArea.CompareExchangeState(cpu, M12.Abi.PerCpu.CPU_DISCOVERED, M12.Abi.PerCpu.CPU_FAILED);
        failed = failed + 1;
    }

    // cpu's entry in the trampoline's start table (ApTrampoline.asm): its
    // x2APIC ID, index and stack - the AP takes only its own. Written once
    // per CPU (a restart reuses it), the count after the entry (TSO: an AP
    // that sees the count sees the entry).
    private static void AddStartEntry(int cpu, long stackTop)
    {
        int b = M12.Abi.PerCpu.AP_TRAMP_BASE;
        int n = Memory.ReadU32(b + M12.Abi.PerCpu.TRAMP_COUNT);
        int i = 0;
        while (i < n)
        {
            int ent = b + M12.Abi.PerCpu.TRAMP_TABLE + i * M12.Abi.PerCpu.TRAMP_ENTRY_SIZE;
            if (Memory.ReadU32(ent + 4) == cpu)
            {
                Memory.WriteU64(ent + 8, stackTop);
                return;
            }
            i = i + 1;
        }
        if (n >= M12.Abi.KernelConstants.CPU_LIMIT)
            return;
        int e = b + M12.Abi.PerCpu.TRAMP_TABLE + n * M12.Abi.PerCpu.TRAMP_ENTRY_SIZE;
        Memory.WriteU32(e, apicIds[cpu]);
        Memory.WriteU32(e + 4, cpu);
        Memory.WriteU64(e + 8, stackTop);
        Atomic.Store(b + M12.Abi.PerCpu.TRAMP_COUNT, n + 1);
    }

    // Prepared -> Starting at stateAddr, then the start protocol to apicId:
    // INIT assert, 10 ms, INIT deassert (the MP protocol's step; KVM and
    // current CPUs ignore it, older ones need it), SIPI, up to SipiWaitUs for
    // the AP's step to Online, a second SIPI if it has not, then up to
    // timeoutUs. On the timeout Starting -> Failed - one compare-exchange
    // against the AP's Starting -> Online, so never both. The final state.
    private static int Start(int stateAddr, int apicId, int timeoutUs)
    {
        int b = M12.Abi.PerCpu.AP_TRAMP_BASE;
        Atomic.CompareExchange(stateAddr, M12.Abi.PerCpu.CPU_STARTING, M12.Abi.PerCpu.CPU_PREPARED);
        long t0 = Clock.NowUs();
        LAPIC.SendInit(apicId);
        Clock.DelayUs(10000);
        LAPIC.SendInitDeassert(apicId);
        LAPIC.SendStartup(apicId, b >> 12);
        if (timeoutUs >= 0 && WaitOnline(stateAddr, SipiWaitUs) == 0 && timeoutUs > 0)
        {
            LAPIC.SendStartup(apicId, b >> 12);
            WaitOnline(stateAddr, timeoutUs);
        }
        Atomic.CompareExchange(stateAddr, M12.Abi.PerCpu.CPU_FAILED, M12.Abi.PerCpu.CPU_STARTING);
        lastStartUs = (int)(Clock.NowUs() - t0);
        return Atomic.Load(stateAddr);
    }

    // ---- taking an AP down and starting it again (`test smp`: a late AP) ----

    private static int lateWord;        // APs that reached ApEntry after their start was given up

    /// <summary>ApEntry: this AP arrived after the BSP had given its start up
    /// (its state was no longer Starting) - counted; it parks.</summary>
    public static void NoteLate()
    {
        if (lateWord != 0)
            Atomic.Increment(lateWord);
    }

    /// <summary>An idle Online AP -> Offline: parked first (WorkPark: it
    /// holds no lock and waits for none), then INIT puts it back in
    /// wait-for-SIPI. 1 = done.
    /// An INIT resets the CPU wherever it is. "Idle" (PCPU_IDLE) is not
    /// enough: an idle AP takes its timer interrupt, and the tick takes
    /// KLock.RunTime (Clock.NoteAlive) without the big kernel lock; an INIT
    /// inside that section left the lock held for good - and one landing
    /// while the AP waited for it, a ticket never served - so every CPU's
    /// next tick spun on it with interrupts off: the whole machine stood
    /// (`test smp` H2 shows it; docs/EN/SmpPlan.md). Holding
    /// Sched across the INIT (until then) kept the AP out of
    /// Scheduler.HasWork only. Parked, the AP runs nothing but its own
    /// lock-free loop, interrupts off.</summary>
    public static int Stop(int cpu)
    {
        if (cpu <= 0 || cpu >= cpus || cpu == CurrentCpu())
            return 0;                       // never the BSP, never itself
        int a = CpuArea.Area(cpu);
        long end = Clock.NowUs() + 2000000;        // a process on it: until it idles
        while (Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_SEQ) != Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_DONE)
            || Atomic.Load(a + M12.Abi.PerCpu.PCPU_IDLE) == 0)
        {
            if (Clock.NowUs() > end)
                return 0;                       // busy: not taken down under its work
            X64.Pause();
        }
        if (Post(cpu, WorkPark, 0) == 0)
            return 0;
        // it parks in its idle loop, after whatever it is in (a tick: at most
        // that tick's section). Not parked within the limit: it is not taken
        // down (no INIT) - the park stays posted, it parks when it gets
        // there - Online but running nothing: the others take its queue
        // (stealing), it still serves TLB requests
        end = Clock.NowUs() + 2000000;
        while (Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_ARG) != -1)
        {
            if (Clock.NowUs() > end)
                return 0;
            X64.Pause();
        }
        if (CpuArea.CompareExchangeState(cpu, M12.Abi.PerCpu.CPU_ONLINE, M12.Abi.PerCpu.CPU_OFFLINE) == 0)
            return 0;
        LAPIC.SendInit(apicIds[cpu]);
        Clock.DelayUs(10000);
        LAPIC.SendInitDeassert(apicIds[cpu]);
        return 1;
    }

    // WorkPark (Stop, on the AP; interrupts off - the idle loop runs posted
    // work so): its claim on the big kernel lock dropped, then "parked" said
    // (WORK_ARG -1), then only TLB requests served until the INIT. Never
    // returns.
    private static void ParkForInit(int cpu, int a)
    {
        X64.Cli();
        Bkl.DropClaimHere();
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_WORK_ARG, -1);
        while (true)
        {
            TLBShootdown.ServicePending(cpu);
            X64.Pause();
        }
    }

    /// <summary>An Offline or Failed AP started again on its own stack (its
    /// start-table entry stays). timeoutUs &lt; 0: given up right after the
    /// first SIPI (the test's late AP). Its final state.</summary>
    public static int Restart(int cpu, int timeoutUs)
    {
        if (cpu <= 0 || cpu >= cpus || CpuArea.Get64(cpu, M12.Abi.PerCpu.PCPU_KSTACK) == 0)
            return -1;
        if (CpuArea.CompareExchangeState(cpu, M12.Abi.PerCpu.CPU_OFFLINE, M12.Abi.PerCpu.CPU_PREPARED) == 0
            && CpuArea.CompareExchangeState(cpu, M12.Abi.PerCpu.CPU_FAILED, M12.Abi.PerCpu.CPU_PREPARED) == 0)
            return -1;
        int a = CpuArea.Area(cpu);
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_IDLE, 0);
        // the park (Stop) never completed: the posted-work slot free again
        // (nobody posts to a CPU that is not Online)
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_WORK_DONE, Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_SEQ));
        return Start(a + M12.Abi.PerCpu.PCPU_STATE, apicIds[cpu], timeoutUs);
    }

    /// <summary>PI_SMP 34 - an AP that answers late must not keep the next
    /// AP from starting: APs 1 and 2 are taken down; 1 is started and given
    /// up at once (it arrives after the BSP marked it Failed), 2 is started
    /// right after - it must come Online; 1 must arrive late (counted),
    /// park, and stay Failed; then 1 is started properly - Online; both take
    /// IPIs. 0 = all held, else the failed step; -1 = fewer than 3 CPUs.
    /// hold 1 (`test smp` H2): AP 1 holds KLock.RunTime 20 ms in every tick
    /// (Clock.HoldRunTime) when it is taken down - Stop must park it outside
    /// that section: then no CPU finds its own lock held when it comes back
    /// (KLock.Nested unchanged: 9) and no tick spins on it for good (the
    /// machine stood - the test never ended).</summary>
    public static int LateStartTest(int hold)
    {
        // two Online APs other than the one this runs on (stage 6: the test may
        // run on an AP)
        int me = CurrentCpu();
        int a1 = -1;
        int a2 = -1;
        int k = 1;
        while (k < cpus)
        {
            if (k != me && CpuArea.State(k) == M12.Abi.PerCpu.CPU_ONLINE && CpuArea.Get(k, M12.Abi.PerCpu.PCPU_IDLE) != 0
                && CpuArea.Get(k, M12.Abi.PerCpu.PCPU_CURRENT) < 0)
            {
                if (a1 < 0)
                    a1 = k;
                else if (a2 < 0)
                    a2 = k;
            }
            k = k + 1;
        }
        if (a2 < 0)
            return -1;
        if (lateWord == 0)
            lateWord = Atomic.Words(8);
        int nested0 = KLock.Nested();
        if (hold != 0)
        {
            Clock.HoldRunTime = a1 + 1;
            Clock.DelayUs(30000);               // a1 in one of its holds by now
        }
        int s1 = Stop(a1);
        Clock.HoldRunTime = 0;
        if (s1 == 0 || Stop(a2) == 0)
            return 1;
        int late0 = Atomic.Load(lateWord);
        int tries = 0;
        int r1 = Restart(a1, -1);
        while (r1 == M12.Abi.PerCpu.CPU_ONLINE && tries < 5)
        {
            // it beat the give-up: down again and once more
            if (Stop(a1) == 0)
                return 2;
            late0 = Atomic.Load(lateWord);
            r1 = Restart(a1, -1);
            tries = tries + 1;
        }
        if (r1 != M12.Abi.PerCpu.CPU_FAILED)
            return 3;
        if (Restart(a2, StartTimeoutUs) != M12.Abi.PerCpu.CPU_ONLINE)
            return 4;                           // the next AP starts despite the late one
        long end = Clock.NowUs() + 200000;
        while (Atomic.Load(lateWord) == late0 && Clock.NowUs() < end)
            X64.Pause();
        if (Atomic.Load(lateWord) != late0 + 1)
            return 5;                           // AP 1 did arrive - late - and parked
        if (CpuArea.State(a1) != M12.Abi.PerCpu.CPU_FAILED)
            return 6;
        if (Restart(a1, StartTimeoutUs) != M12.Abi.PerCpu.CPU_ONLINE)
            return 7;
        if (IpiProbe(a1) <= 0 || IpiProbe(a2) <= 0)
            return 8;
        if (KLock.Nested() != nested0)
            return 9;                           // a1 came back holding a lock (the INIT was inside its section)
        return 0;
    }

    private static int WaitOnline(int stateAddr, int us)
    {
        int waited = 0;
        while (waited < us)
        {
            if (Atomic.Load(stateAddr) == M12.Abi.PerCpu.CPU_ONLINE)
                return 1;
            Clock.DelayUs(10);
            waited = waited + 10;
        }
        return 0;
    }

    // ---- stage 5: work posted to an idle AP, the reschedule IPI ----

    public const int WorkSpin = 1;      // SpinLock.Work: locked read-pause-write increments
    public const int WorkAtomic = 2;    // lock xadd increments
    public const int WorkRacy = 3;      // unlocked read-write increments (shows parallelism)
    public const int WorkClock = 4;     // the AP's Clock.NowMs into its WORK_ARG
    public const int WorkDeaf = 5;      // `test msi`: the AP takes no interrupt for WORK_ARG ms (Deaf)
    public const int WorkPark = 6;      // Stop: no lock held or waited for, interrupts off, until the INIT (ParkForInit)

    // the CPU + 1 that is deaf right now (WorkDeaf), 0 none
    private static int deafCpu;
    public static int DeafCpu() { return deafCpu; }

    // interrupts off (the idle loop runs posted work so), no lock held; a TLB
    // request aimed at it is served, as anywhere a CPU waits with them off
    private static void Deaf(int cpu, int ms)
    {
        long end = Clock.NowUs() + (long)ms * 1000;
        deafCpu = cpu + 1;
        while (Clock.NowUs() < end)
        {
            TLBShootdown.ServicePending(cpu);
            X64.Pause();
        }
        deafCpu = 0;
    }

    /// <summary>Post work to an Online AP and wake it with a reschedule
    /// IPI: 1 = posted, 0 = not an Online AP or its last work is not done.
    /// The AP runs it in its idle loop (RunPostedWork); WaitDone waits.
    /// Safe with any number of posters at once, with or without the big
    /// kernel lock: the slot is RESERVED by a compare-exchange of the
    /// sequence word (even = free or published, odd = being written by its
    /// one owner) - two posters that both saw it free used to both write
    /// it, one overwriting the other's work.</summary>
    public static int Post(int cpu, int work, int arg)
    {
        if (cpu < 0 || cpu >= cpus || cpu == CurrentCpu() || CpuArea.State(cpu) != M12.Abi.PerCpu.CPU_ONLINE)
            return 0;
        int a = CpuArea.Area(cpu);
        int s = Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_SEQ);
        if ((s & 1) != 0 || s != Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_DONE))
            return 0;                                           // busy (or another poster has it)
        if (Atomic.CompareExchange(a + M12.Abi.PerCpu.PCPU_WORK_SEQ, s + 1, s) != s)
            return 0;                                           // another poster reserved it first
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_WORK, work);
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_WORK_ARG, arg);
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_WORK_SEQ, s + 2);  // publishes the two above (even: ready)
        LAPIC.SendFixed(apicIds[cpu], InterruptVectors.Reschedule);
        return 1;
    }

    /// <summary>An AP's idle loop, interrupts off: 1 = it ran posted work.</summary>
    public static int RunPostedWork(int cpu)
    {
        int a = CpuArea.Area(cpu);
        int seq = Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_SEQ);
        // nothing new, or a poster is still writing it (odd: reserved)
        if (seq == Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_DONE) || (seq & 1) != 0)
            return 0;
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_IDLE, 0);
        int w = Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK);
        int arg = Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_ARG);
        if (w == WorkClock)
            Atomic.Store(a + M12.Abi.PerCpu.PCPU_WORK_ARG, (int)Clock.NowMs());
        else if (w == WorkPark)
            ParkForInit(cpu, a);
        else if (w == WorkDeaf)
            Deaf(cpu, arg);
        else
            SpinLock.Work(w, arg);
        Atomic.Store(a + M12.Abi.PerCpu.PCPU_WORK_DONE, seq);
        return 1;
    }

    /// <summary>1 once cpu finished its posted work, 0 after us microseconds.</summary>
    public static int WaitDone(int cpu, int us)
    {
        int a = CpuArea.Area(cpu);
        long end = Clock.NowUs() + us;
        while (Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_SEQ) != Atomic.Load(a + M12.Abi.PerCpu.PCPU_WORK_DONE))
        {
            if (Clock.NowUs() > end)
                return 0;
            X64.Pause();
        }
        return 1;
    }

    /// <summary>Vector Reschedule (reschedule_ipi_stub): counted on this CPU,
    /// acknowledged. The idle loop finds the work after its hlt.</summary>
    public static void OnRescheduleIpi(int fromUser)
    {
        int a = CpuArea.Area(CurrentCpu());
        if (a != 0)
            Atomic.Increment(a + M12.Abi.PerCpu.PCPU_IPIS);
        LAPIC.SendEoi();
        // from a process (stage 6): its CPU was kicked - a signal for it, a
        // stop request (Bkl.Enter parks), its state changed, or a reschedule
        // is due. From the idle loop nothing more: it looks after the hlt.
        // Never the lock in the idle case - the sender may hold it.
        if (fromUser == 0)
            return;
        Bkl.Enter();
        Bkl.HoldForEntry(6);                    // `test bkltop`: a kick
        Scheduler.OnKick();
        Bkl.Exit();
    }

    /// <summary>Stage 6: pid (a process or thread) is about to be killed by
    /// this CPU, the big kernel lock's holder. If another CPU runs it right
    /// now, that CPU is asked to drop it (PCPU_STOP_REQ + a reschedule IPI:
    /// at its kernel entry, waiting for the lock, it parks - off pid's
    /// address space and kernel stack) and this waits until it did: 1, and
    /// no CPU but this one is on pid's memory, stack or slot. 0 = that CPU
    /// did not answer by TLBShootdown.FinalUs: the caller frees nothing of
    /// pid and tries again later (Process.RetryKills).</summary>
    public static int StopWaitsFor = -1;         // the CPU it waits for now, -1 none (Lockup)

    public static int StopRemote(int pid)
    {
        if (pid < 0 || cpus <= 1)
            return 1;
        int me = CurrentCpu();
        int c = 0;
        while (c < cpus)
        {
            if (c != me && CpuArea.Get(c, M12.Abi.PerCpu.PCPU_CURRENT) == pid)
            {
                CpuArea.Set(c, M12.Abi.PerCpu.PCPU_STOP_REQ, pid + 1);
                LAPIC.SendFixed(apicIds[c], InterruptVectors.Reschedule);
                // WarnUs: a report, the wait goes on; FinalUs: a safe stop -
                // the process's memory, stack and slot are never freed under
                // a CPU that may still run on them (TLBShootdown's limits)
                long start = Clock.NowUs();
                long ticks = TicksOf(c);
                int warned = 0;
                StopWaitsFor = c;
                while (CpuArea.Get(c, M12.Abi.PerCpu.PCPU_CURRENT) == pid)
                {
                    TLBShootdown.ServicePending(me);
                    long waited = Clock.NowUs() - start;
                    if (warned == 0 && waited > TLBShootdown.WarnUs)
                    {
                        warned = 1;
                        ReportSlowCpu("SMP: a process being killed is still on", c, ticks);
                    }
                    if (waited > TLBShootdown.FinalUs)
                    {
                        // not stopped: the caller frees nothing of the process
                        // (its memory, stack, slot) and tries again later - the
                        // request stays: that CPU parks it when it answers
                        ReportSlowCpu("SMP: a process being killed is still on, after the final timeout", c, ticks);
                        stopFailures = stopFailures + 1;
                        StopWaitsFor = -1;
                        return 0;
                    }
                    X64.Pause();
                }
                StopWaitsFor = -1;
                if (warned != 0)
                    ReportLate("SMP: stop", c, Clock.NowUs() - start);
                stops = stops + 1;
            }
            c = c + 1;
        }
        return 1;
    }

    /// <summary>No way on without freeing what a CPU may still use: halt,
    /// the message seen.</summary>
    public static void SafeStop(string why)
    {
        PanicScreen.Stop(why);                   // (its memory and stack are never freed under it)
    }

    /// <summary>1 if a CPU other than this one runs pid right now.</summary>
    public static int RunsAnywhere(int pid)
    {
        int me = CurrentCpu();
        int c = 0;
        while (c < cpus)
        {
            if (c != me && CpuArea.Get(c, M12.Abi.PerCpu.PCPU_CURRENT) == pid)
                return 1;
            c = c + 1;
        }
        return 0;
    }

    private static int stops;
    private static int stopFailures;          // StopRemote calls that gave up (FinalUs)

    public static int StopFailures()
    {
        return stopFailures;
    }

    /// <summary>A CPU that has not answered for a while (TLBShootdown,
    /// StopRemote): what it is doing - its state, the slot it runs, whether
    /// it waits for the big kernel lock, and whether its ticks moved since
    /// the wait began (they did: it runs but does not answer - interrupts
    /// off; they did not: it is not running at all - halted, or a vCPU the
    /// host does not run).</summary>
    public static void ReportSlowCpu(string what, int c, long ticksAtStart)
    {
        bool d = Terminal.DebugMode;
        Terminal.DebugMode = true;
        Terminal.Write(what);
        Terminal.Write(" CPU ");
        Terminal.Write(c);
        Terminal.Write(": state ");
        Terminal.Write(CpuArea.State(c));
        Terminal.Write(", running slot ");
        Terminal.Write(CpuArea.Get(c, M12.Abi.PerCpu.PCPU_CURRENT));
        Terminal.Write(", waiting for the kernel lock ");
        Terminal.Write(CpuArea.Get(c, M12.Abi.PerCpu.PCPU_BKL_WAIT));
        Terminal.Write(", ticks since the wait began ");
        Terminal.Write(TicksOf(c) - ticksAtStart);
        Terminal.WriteLine(" - still waiting");
        Terminal.DebugMode = d;
    }

    /// <summary>It answered after all, late.</summary>
    public static void ReportLate(string what, int c, long us)
    {
        bool d = Terminal.DebugMode;
        Terminal.DebugMode = true;
        Terminal.Write(what);
        Terminal.Write(": CPU ");
        Terminal.Write(c);
        Terminal.Write(" answered after ");
        Terminal.Write(us / 1000);
        Terminal.WriteLine(" ms");
        Terminal.DebugMode = d;
    }

    /// <summary>The ticks cpu took (its timer).</summary>
    public static long TicksOf(int cpu)
    {
        return CpuArea.Get64(cpu, M12.Abi.PerCpu.PCPU_TICKS);
    }

    /// <summary>Remote stops done (StopRemote found pid on another CPU).</summary>
    public static int Stops()
    {
        return stops;
    }

    /// <summary>Stage 6: pid has news (a signal, a state change) - if another
    /// CPU runs it, that CPU gets a reschedule IPI and acts at once.</summary>
    public static void Kick(int pid)
    {
        if (pid < 0 || cpus <= 1)
            return;
        int me = CurrentCpu();
        int c = 0;
        while (c < cpus)
        {
            if (c != me && CpuArea.Get(c, M12.Abi.PerCpu.PCPU_CURRENT) == pid)
            {
                CpuArea.Set(c, M12.Abi.PerCpu.PCPU_RESCHED, 1);
                LAPIC.SendFixed(apicIds[c], InterruptVectors.Reschedule);
            }
            c = c + 1;
        }
    }

    /// <summary>Stage 6: cpu has new work in its run queue - woken if it idles.</summary>
    public static void Wake(int cpu)
    {
        if (cpu < 0 || cpu >= cpus || cpu == CurrentCpu())
            return;
        if (CpuArea.State(cpu) == M12.Abi.PerCpu.CPU_ONLINE && CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_IDLE) != 0)
            LAPIC.SendFixed(apicIds[cpu], InterruptVectors.Reschedule);
    }

    // `test smp`: a reschedule IPI to cpu is taken there within 50 ms: 1
    // taken, 0 not, 2 it waits for the kernel lock (cannot take it now)
    private static int IpiProbe(int cpu)
    {
        if (cpu < 0 || cpu >= cpus || cpu == CurrentCpu() || CpuArea.State(cpu) != M12.Abi.PerCpu.CPU_ONLINE)
            return -1;
        int a = CpuArea.Area(cpu);
        int before = Atomic.Load(a + M12.Abi.PerCpu.PCPU_IPIS);
        LAPIC.SendFixed(apicIds[cpu], InterruptVectors.Reschedule);
        long end = Clock.NowUs() + 50000;
        while (Clock.NowUs() < end)
        {
            if (Atomic.Load(a + M12.Abi.PerCpu.PCPU_IPIS) != before)
                return 1;
            // it entered the kernel and spins for the lock this CPU holds,
            // interrupts off: the IPI waits in its LAPIC until it gets the
            // lock - not a CPU that ignores IPIs (`test all` on 8 CPUs: the
            // network driver's and stack's kernel entries hit this)
            if (Atomic.Load(a + M12.Abi.PerCpu.PCPU_BKL_WAIT) != 0)
                return 2;
            X64.Pause();
        }
        return 0;
    }

    // stage 6: a test process may move between CPUs from one syscall to the
    // next - "every other CPU" is decided inside one call

    // Online CPUs other than this one that did not take a reschedule IPI
    private static int OthersIpiFailing()
    {
        int me = CurrentCpu();
        int bad = 0;
        int c = 0;
        while (c < cpus)
        {
            if (c != me && CpuArea.State(c) == M12.Abi.PerCpu.CPU_ONLINE && IpiProbe(c) == 0)
                bad = bad + 1;
            c = c + 1;
        }
        return bad;
    }

    // the largest clock difference (ms) to an idle Online CPU (a busy one
    // cannot run posted work while this holds the kernel lock)
    private static int OthersClockSkew()
    {
        int me = CurrentCpu();
        int worst = 0;
        int c = 0;
        while (c < cpus)
        {
            if (c != me && CpuArea.State(c) == M12.Abi.PerCpu.CPU_ONLINE && CpuArea.Get(c, M12.Abi.PerCpu.PCPU_IDLE) != 0)
            {
                int s = ClockSkew(c);
                if (s < 0)
                    s = -s;
                if (s > worst)
                    worst = s;
            }
            c = c + 1;
        }
        return worst;
    }

    // a shootdown of the shared tables (every CPU), then the Online CPUs
    // other than this one whose acknowledgement is not its generation
    private static int OthersBehindShootdown()
    {
        TLBShootdown.Shootdown(0x2000000, 0);
        int gen = TLBShootdown.Generation();
        int me = CurrentCpu();
        int bad = 0;
        int c = 0;
        while (c < cpus)
        {
            if (c != me && CpuArea.State(c) == M12.Abi.PerCpu.CPU_ONLINE && CpuArea.Get(c, M12.Abi.PerCpu.PCPU_TLB_ACK) != gen)
                bad = bad + 1;
            c = c + 1;
        }
        return bad;
    }

    // `test smp`: cpu's clock minus this CPU's, in ms (-1000 = no answer)
    private static int ClockSkew(int cpu)
    {
        if (Post(cpu, WorkClock, 0) == 0 || WaitDone(cpu, 100000) == 0)
            return -1000;
        long mine = Clock.NowMs();
        int theirs = CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_WORK_ARG);
        return (int)(theirs - mine);
    }

    /// <summary>`test spin`: work of kind for n rounds on every Online CPU at
    /// once (posted to the APs, done by this one too), then the shared test
    /// counter; -2 if an AP did not finish within 10 s. Participants: the
    /// CPUs that took part (Info 30).</summary>
    public static int Parallel(int kind, int n)
    {
        if (SpinLock.ResetTestCounter() != 0)
            return -1;
        // every other Online CPU (the BSP too - this may run on an AP): an
        // idle one runs it at once, a busy one when its process yields
        int me = CurrentCpu();
        int posted = 0;
        int i = 0;
        while (i < cpus)
        {
            if (CpuArea.Get(i, M12.Abi.PerCpu.PCPU_IDLE) != 0 && Post(i, kind, n) != 0)
                posted = posted + 1;            // idle CPUs only: a busy one needs the lock this holds
            i = i + 1;
        }
        participants = posted + 1;
        SpinLock.Work(kind, n);
        int late = 0;
        i = 0;
        while (i < cpus)
        {
            if (i != me && CpuArea.State(i) == M12.Abi.PerCpu.CPU_ONLINE && WaitDone(i, 10000000) == 0)
                late = late + 1;
            i = i + 1;
        }
        if (late != 0)
            return -2;
        return SpinLock.TestCounter();
    }

    private static int participants;

    /// <summary>`test smp`: start a CPU that does not exist (an x2APIC ID
    /// above every listed one) through the same steps - it must end Failed
    /// after the timeout, and nothing may answer. The final state.</summary>
    public static int StartProbe()
    {
        if (trampoline == 0)
            return -1;
        if (probeState == 0)
            probeState = Atomic.Words(8);
        if (probeState == 0)
            return -1;
        int id = 0;
        int i = 0;
        while (i < cpus)
        {
            if (apicIds[i] >= id)
                id = apicIds[i] + 1;
            i = i + 1;
        }
        Atomic.Store(probeState, M12.Abi.PerCpu.CPU_PREPARED);
        return Start(probeState, id, StartTimeoutUs);      // no table entry: whatever answered would park
    }

    /// <summary>The index of the CPU running this (0 = the BSP; 0 before
    /// Discover): its x2APIC ID looked up in the table. (Stage 5 reads it
    /// from the CPU's own area through GS instead.)</summary>
    public static int CurrentCpu()
    {
        if (gsReady != 0)
            return X64.GsRead32(M12.Abi.PerCpu.PCPU_INDEX);   // this CPU's area through GS
        if (cpus <= 1)
            return 0;
        int id = LAPIC.GetId();
        int i = 0;
        while (i < cpus)
        {
            if (apicIds[i] == id)
                return i;
            i = i + 1;
        }
        return 0;
    }

    /// <summary>CPUs in state Online.</summary>
    public static int OnlineCount()
    {
        int n = 0;
        int i = 0;
        while (i < cpus)
        {
            if (CpuArea.State(i) == M12.Abi.PerCpu.CPU_ONLINE)
                n = n + 1;
            i = i + 1;
        }
        return n;
    }

    /// <summary>PI_SMP(what, cpu) - `test smp`: 0 CPUs in the table, 1
    /// Online, 2 cpu's x2APIC ID (-1 none), 3 cpu's state (CPU_*), 4 the
    /// CPU index of the BSP's entry in the MADT (-1 absent), 5 MADT CPU
    /// entries, 6 duplicate APIC IDs dropped, 7 online-capable entries, 8
    /// the x2APIC is up (1), 9 I/O APICs, 10 cpu's area index word (== cpu),
    /// 11 the discovery ran (1), 12 CPU_LIMIT; stage 3: 13 CPUs that did not
    /// answer, 14 start a CPU that does not exist (StartProbe: its final
    /// state), 15 the last start's microseconds, 16 cpu parked idle (1), 17
    /// the trampoline installed (1), 18 TSC counts per ms; stage 4: 19 the
    /// clock's reference (Clock.Source*), 20 the timer (Timer.Mode*), 21 now
    /// (ms since boot), 22 cpu's timer ticks, 23 the ACPI PM timer port, 25
    /// CMOS seconds; stage 5: 26 a reschedule
    /// IPI to cpu taken (1), 27 cpu's clock minus this one's (ms), 28 IPIs cpu
    /// took, 29 cpu's TSS, 30 CPUs in the last Parallel run; stage 7: 31 a
    /// TLB shootdown (cpu = 1: full flush, else one page) - the CPUs that
    /// acknowledged, 32 shootdown timeouts, 33 cpu's last acknowledged generation;
    /// 34 the late-AP test (LateStartTest), 35 late APs counted, 36 shootdowns
    /// done, 37 shootdown IPIs sent, 38 the last shootdown's generation;
    /// the BSP's ticks: 50 skipped (lock busy), 51 processed (periodic work
    /// runs); the timed work (SysTimer): 52 its runs, 53 the longest a
    /// deadline waited for its run (us, then reset);
    /// 54 hold the big kernel lock cpu ms (1..20); 55 the longest a sleeper
    /// was woken after its deadline (ms), then reset; 125 the same in us;
    /// 126..129 SysTimer.Info; 130 timers armed for a system deadline;
    /// 131..137 the lock's hold time by cause (Bkl.HoldInfo; cpu = rank); 138 user
    /// pages refused in a shared kernel table (0), 139 those tables made;
    /// 140 COW breaks made writable in place (the last sharer), 141 copied;
    /// 142..145 port sends that woke a receiver / queued, receives ready / blocked.</summary>
    public static int Info(int what, int cpu)
    {
        if (what == 0)
            return cpus;
        if (what == 1)
            return OnlineCount();
        if (what == 2)
        {
            if (cpu < 0 || cpu >= cpus)
                return -1;
            return apicIds[cpu];
        }
        if (what == 3)
            return CpuArea.State(cpu);
        if (what == 4)
            return bspIndex;
        if (what == 5)
            return ACPI.GetCpuCount();
        if (what == 6)
            return ACPI.GetDuplicateCpus();
        if (what == 7)
            return ACPI.GetOnlineCapableCpus();
        if (what == 8)
            return LAPIC.IsReady();
        if (what == 9)
            return ACPI.GetIoApicCount();
        if (what == 10)
            return CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_INDEX);
        if (what == 11)
            return ready;
        if (what == 12)
            return M12.Abi.KernelConstants.CPU_LIMIT;
        if (what == 13)
            return failed;
        if (what == 14)
            return StartProbe();
        if (what == 15)
            return lastStartUs;
        if (what == 16)
            return CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_IDLE);
        if (what == 17)
            return trampoline;
        if (what == 18)
            return (int)Clock.TscPerMs();
        if (what == 19)
            return Clock.Source();
        if (what == 20)
            return Timer.Mode();
        if (what == 21)
            return (int)Clock.NowMs();
        if (what == 22)
            return (int)Timer.CpuTicks(cpu);
        if (what == 23)
            return ACPI.GetPmTimerPort();
        if (what == 25)
            return (int)(RTC.ReadNowSeconds() % 1000000);
        if (what == 26)
            return IpiProbe(cpu);
        if (what == 27)
            return ClockSkew(cpu);
        if (what == 28)
            return CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_IPIS);
        if (what == 29)
            return CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_TSS);
        if (what == 30)
            return participants;
        if (what == 31)
            return TLBShootdown.Shootdown(0x2000000, cpu);
        if (what == 32)
            return TLBShootdown.Timeouts();
        if (what == 33)
            return CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_TLB_ACK);
        if (what == 34)
            return LateStartTest(cpu == 1 ? 1 : 0);
        if (what == 36)
            return TLBShootdown.Count();
        if (what == 37)
            return TLBShootdown.Sent();
        if (what == 38)
            return TLBShootdown.Generation();
        if (what == 39)
            return Scheduler.Info(0, 0);          // steals
        if (what == 40)
            return Scheduler.Info(1, 0);          // queued on another CPU
        if (what == 41)
            return Bkl.Waits();
        if (what == 42)
            return stops;
        if (what == 43)
            return Scheduler.Info(3, cpu);        // cpu's run queue
        if (what == 44)
            return Scheduler.Info(4, cpu);        // the CPU running slot cpu
        if (what == 45)
            return CpuArea.Get(cpu, M12.Abi.PerCpu.PCPU_CURRENT);
        if (what == 48)                           // 48 reserved (former LocklessTicks; always 0)
            return 0;
        if (what == 46)
            return OthersIpiFailing();
        if (what == 47)
            return OthersClockSkew();
        if (what == 49)
            return OthersBehindShootdown();
        if (what == 35)
            return lateWord == 0 ? 0 : Atomic.Load(lateWord);
        if (what == 50)
            return Timer.SkippedTicks();
        if (what == 51)
            return (int)Timer.Ticks();
        if (what == 52)
            return SysTimer.Info(126);              // the timed work's runs (SysTimer; once Timer.RunOwed)
        if (what == 53)
            return SysTimer.Info(128);
        if (what == 54)
            return HoldLock(cpu);
        if (what >= 56 && what <= 62)
            return Bkl.Measure(what);
        if ((what >= 63 && what <= 67) || (what >= 69 && what < 70 + Prof.Count) || (what >= 300 && what < 300 + Prof.Count) || (what >= 400 && what < 400 + Prof.Count) || (what >= 1000 && what < 2000 + Prof.LpMax))
            return Prof.Info(what);
        if (what == 68)
            return Timer.PushedDeadlines();
        if (what == 124)
            return Bkl.Claims();
        if (what >= 142 && what <= 145)
            return IPC.PathInfo(what);            // port sends woke / queued, receives ready / blocked
        if (what == 147 || what == 148)
            return Scheduler.IdleInfo(what);      // idle wakeups: halted again without the lock / took it
        if (what == 146)
            return IPC.PortCalls();               // combined RPC halves (SYS_PORT_CALL / _REPLY_RECV)
        if (what == 140 || what == 141)
            return Paging.CowBreaks(what - 140);   // COW breaks: in place / copied
        if (what == 138)
            return Paging.SharedPtRefusals();      // must stay 0
        if (what == 139)
            return AddressSpace.SharedKernelPts();
        if (what == 157 || what == 158)
            return Clock.StallInfo(what - 157);                     // the machine stood still: how often, ms
        if (what == 154)
            return Memory.FailAllocsAfter(cpu);                     // ... after the first n go through
        if (what == 153)
            return Memory.FailAllocs(Process.GetCurrentId(), cpu);   // the caller's next n frame allocations fail (a test)
        if (what == 161)
            return VMA.FailScratch(cpu);                            // mprotect's scratch rows cannot be had (`test himem`)
        if (what == 162)
            return VMA.WindowRows(cpu);
        if (what == 164)
            return Syscall.ShiftUptime(cpu);                        // SYS_UPTIME past 24.8 days (`test timer` G)
        if (what == 166)
            return Process.AddressSpaceUser(Process.GetCr3(Process.GetCurrentId()), cpu == 0 ? Process.GetCurrentId() : -1);   // who has the caller's space (`test threads`, `himem`)
        if (what == 167)
            return Process.AddressSpaceUserTest(cpu);               // this CPU's page tables loaded for a moment count (`test himem`)
        if (what == 169)
            return Process.ChildrenWaitedMs();                      // in the ready queues by the caller's reaped children, ms (`test smpsched`)
        if (what == 168)
            return Process.CompareTest();                           // fork's check of the child's memory, on two made-up spaces (`test himem`)
        if (what == 165)
            return Clock.IsInvariant();
        if (what == 163)
            return VMA.FitTest(cpu);                                // the plain mmap passes over the GC range (`test himem`)                             // where process slot cpu's memory is (`test himem`)
        if (what == 160)
            return Lockup.Test(cpu);                                // the kernel stops on purpose (`test panicfault` ...)
        if ((what >= 131 && what <= 137) || (what >= 149 && what <= 152))
            return Bkl.HoldInfo(what, cpu);       // `test bkltop`: hold time by cause
        if (what >= 126 && what <= 129)
            return SysTimer.Info(what);
        if (what == 130)
            return Timer.SysArms();
        if (what == 125)
        {
            int lateUs = Process.MaxWakeLateUs;
            Process.MaxWakeLateUs = 0;
            return lateUs;
        }
        if (what == 120)
            return TLBShootdown.SuspectTest(cpu);
        if (what == 121)
            return TLBShootdown.Suspects();
        if (what == 122)
            return Memory.Quarantined();
        if (what == 123)
            return Memory.QuarantinedTotal();
        if (what == 55)
        {
            int late = Process.MaxWakeLateMs;
            Process.MaxWakeLateMs = 0;
            return late;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    /// <summary>PI_SMP 54 (`test timer` E): keep the big kernel lock (this
    /// syscall holds it) for ms milliseconds, 1..20 - the contention under
    /// which the BSP's idle ticks find it busy.</summary>
    private static int HoldLock(int ms)
    {
        if (ms < 1 || ms > 20)
            return Capability.Fail(Capability.EINVAL);
        long end = Clock.NowUs() + (long)ms * 1000;
        while (Clock.NowUs() < end)
            X64.Pause();
        return ms;
    }
}
