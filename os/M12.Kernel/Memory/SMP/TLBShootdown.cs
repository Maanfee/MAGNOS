using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// TLB shootdown (docs/EN/SmpPlan.md stage 7): after a page-table change, every
/// other CPU that may hold the old translation drops it before the change
/// counts as done - and so before any frame the old mapping named is freed:
/// the page-table primitives call in right after their own invalidation
/// (Paging.MapPage / UnmapPage / MakeUserAccessible, AddressSpace's
/// protection change and fork's COW downgrade, PageCache's Dirty-bit
/// collection, the kernel-stack window), and their callers free frames
/// only after they return.
///
/// Who may hold a translation of address space cr3: a CPU that has it loaded
/// (PCPU_CR3 - set at every switch; no page is Global, so a CR3 write drops
/// every other space's); cr3 0 = the tables every address space shares
/// (the kernel-stack window): every CPU. With no such CPU nothing is sent;
/// Paging calls in only when the old entry was present (a new mapping was
/// never cached).
///
/// One shootdown at a time (a spinlock); the request (generation, page or
/// all) in shared words; each target gets an IPI on vector TlbShootdown,
/// invalidates, stores the generation in PCPU_TLB_ACK. The caller waits for
/// every target. A CPU waiting for the lock services a request aimed at it
/// meanwhile, so two CPUs shooting at each other with interrupts off do not
/// deadlock. A target that does not answer: a report after WarnUs; after
/// FinalUs it is a suspect - every frame freed from then on is held (Memory's
/// quarantine) until it has flushed its whole TLB (Poll). Freeing a frame a
/// CPU may still reach is never an option; stopping the kernel is no longer
/// the way to avoid it.
/// </summary>
public static class TLBShootdown
{
    // A target that does not answer: after WarnUs a report (and the wait
    // goes on - a vCPU the host did not run for a while answers late), after
    // FinalUs a safe stop. Never a frame freed under a CPU that may still
    // reach it: the caller frees only after this returns. (Was one second,
    // then the stop.)
    public const long WarnUs = 1000000;
    public const long FinalUs = 30000000;

    private static int lockWord;        // SpinLock: one shootdown at a time
    private static int request;         // +0 generation, +4 0 page / 1 all, +8 the page, +12 its cr3 low, +16 high (0 = shared)
    private static int shootdowns;
    private static int sent;            // IPIs sent

    /// <summary>Boot, after SpinLock / Atomic are usable.</summary>
    public static void Initialize()
    {
        lockWord = SpinLock.Create();
        request = Atomic.Words(24);
    }

    /// <summary>After invalidating page of address space cr3 locally (0 =
    /// the shared kernel tables): the same on every CPU that may hold it.
    /// 1 = every such CPU answered; 0 = one did not (it is a suspect now:
    /// every frame freed from now on is held in Memory's quarantine until it
    /// has flushed - the caller may free as usual).</summary>
    public static int Page(long cr3, long page)
    {
        return Remote(cr3, page, 0);
    }

    /// <summary>After flushing address space cr3 locally: every CPU that may
    /// hold any of its translations flushes too.</summary>
    public static int Space(long cr3)
    {
        return Remote(cr3, 0, 1);
    }

    // a CPU other than me that may hold translations of cr3 - or a suspect,
    // which gets every request until it has flushed (Poll)
    private static int IsTarget(int c, int me, long cr3)
    {
        if (c == me || CpuArea.State(c) != M12.Abi.PerCpu.CPU_ONLINE)
            return 0;
        if (IsSuspect(c) != 0)
            return 1;
        // no page is Global: a CPU holds translations of its loaded CR3 only
        // (every CR3 write flushes the rest) - kept current in PCPU_CR3
        if (cr3 == 0 || CpuArea.Get64(c, M12.Abi.PerCpu.PCPU_CR3) == cr3)
            return 1;
        return 0;
    }

    // the targets' count; with none, nothing is locked or sent
    private static int Targets(int me, long cr3)
    {
        int n = SMP.CpuCount();
        int t = 0;
        int c = 0;
        while (c < n)
        {
            t = t + IsTarget(c, me, cr3);
            c = c + 1;
        }
        return t;
    }

    // ---- a CPU that did not answer by FinalUs: a suspect ----
    // It may still hold the old translation, so no frame freed from then on
    // may be reused: Memory's quarantine holds them all. Every request from
    // then on is a full flush and goes to it too (IsTarget), without waiting
    // for it; once it has acknowledged a full flush sent after it became a
    // suspect (flushGen), it holds no translation older than that - with no
    // suspect left, the quarantine is released (Poll). Was: the kernel
    // stopped (a safe stop - but a stop).
    private static long suspects;            // bit c: CPU c is a suspect
    private static int[] flushGen;           // [c] the first full flush sent to it as a suspect
    private static int unanswered;           // shootdowns a CPU did not answer by FinalUs

    /// <summary>The CPU whose answer a shootdown waits for now, -1 none (Lockup).</summary>
    public static int WaitsFor = -1;

    private static int IsSuspect(int c)
    {
        if (c < 0 || c >= 64)
            return 0;
        return (suspects & (1L << c)) != 0 ? 1 : 0;
    }

    // the shootdown proper; the CPUs that acknowledged (this one included),
    // or 0 if one did not (it is a suspect now)
    private static int Remote(long cr3, long page, int all)
    {
        if (lockWord == 0 || request == 0 || SMP.CpuCount() <= 1)
            return 1;
        int me = SMP.CurrentCpu();
        if (Targets(me, cr3) == 0)
            return 1;
        int f = X64.SaveFlagsAndCli();
        while (SpinLock.TryAcquire(lockWord) == 0)
        {
            ServicePending(me);                     // another CPU may be waiting on me
            X64.Pause();
        }
        if (suspects != 0)
            all = 1;                                // a suspect's flush must be a whole one
        int gen = Atomic.Load(request) + 1;
        Atomic.Store(request + 4, all);
        Memory.WriteU64(request + 8, page);        // the whole address (64-bit plan step 4.2)
        Memory.WriteU64(request + 16, cr3);
        Atomic.Store(request, gen);                 // last: a target that sees gen sees the rest
        int n = SMP.CpuCount();
        int c = 0;
        while (c < n)
        {
            if (IsTarget(c, me, cr3) != 0)
            {
                LAPIC.SendFixed(SMP.ApicIdOf(c), InterruptVectors.TlbShootdown);
                sent = sent + 1;
            }
            c = c + 1;
        }
        int acked = 1;
        int failed = 0;
        long start = Clock.NowUs();
        c = 0;
        while (c < n)
        {
            if (IsTarget(c, me, cr3) != 0 && IsSuspect(c) == 0)
            {
                int a = CpuArea.Area(c) + M12.Abi.PerCpu.PCPU_TLB_ACK;
                int warned = 0;
                long ticks = SMP.TicksOf(c);
                WaitsFor = c;
                while (Atomic.Load(a) != gen)
                {
                    long waited = Clock.NowUs() - start;
                    if (warned == 0 && waited > WarnUs)
                    {
                        warned = 1;
                        SMP.ReportSlowCpu("TLBShootdown: no acknowledgement", c, ticks);
                    }
                    if (waited > FinalUs)
                    {
                        MakeSuspect(c, gen, ticks, 1);
                        failed = 1;
                        break;
                    }
                    X64.Pause();
                }
                WaitsFor = -1;
                if (IsSuspect(c) == 0)
                {
                    if (warned != 0)
                        SMP.ReportLate("TLBShootdown", c, Clock.NowUs() - start);
                    acked = acked + 1;
                }
            }
            c = c + 1;
        }
        shootdowns = shootdowns + 1;
        SpinLock.Release(lockWord);
        X64.RestoreFlags(f);
        Poll();
        if (failed != 0)
            return 0;
        return acked;
    }

    // c did not answer request gen by FinalUs: from now on no frame is reused
    // (the caller frees right after this returns - into the quarantine)
    private static void MakeSuspect(int c, int gen, long ticks, int real)
    {
        if (flushGen == null)
            flushGen = new int[64];
        if (real != 0)
        {
            SMP.ReportSlowCpu("TLBShootdown: no acknowledgement after the final timeout", c, ticks);
            bool d = Terminal.DebugMode;
            Terminal.DebugMode = true;
            Terminal.WriteLine("TLBShootdown: that CPU is a suspect - freed frames are held (quarantine) until it has flushed");
            Terminal.DebugMode = d;
        }
        Memory.QuarantineBegin();
        suspects = suspects | (1L << c);
        flushGen[c] = gen + 1;                      // the next request: a full flush, sent to it too
        if (real != 0)
            unanswered = unanswered + 1;
    }

    /// <summary>The suspects (the BSP's tick, every shootdown): one that has
    /// acknowledged a full flush sent after it became a suspect is cleared;
    /// with none left, the quarantine goes. A suspect no full flush has been
    /// sent to yet gets one (Nudge), waited for by nobody.</summary>
    public static void Poll()
    {
        if (suspects == 0)
            return;
        int f = X64.SaveFlagsAndCli();
        int n = SMP.CpuCount();
        int gen = Atomic.Load(request);
        int nudge = 0;
        int c = 0;
        while (c < n && c < 64)
        {
            if (IsSuspect(c) != 0)
            {
                int ack = Atomic.Load(CpuArea.Area(c) + M12.Abi.PerCpu.PCPU_TLB_ACK);
                if (gen - flushGen[c] < 0)
                    nudge = 1;                      // no full flush sent to it yet
                else if (ack - flushGen[c] >= 0)
                {
                    suspects = suspects & ~(1L << c);
                    bool d = Terminal.DebugMode;
                    Terminal.DebugMode = true;
                    Terminal.Write("TLBShootdown: CPU ");
                    Terminal.Write(c);
                    Terminal.WriteLine(" flushed after all - no longer a suspect");
                    Terminal.DebugMode = d;
                }
            }
            c = c + 1;
        }
        if (suspects == 0)
        {
            int freed = Memory.QuarantineRelease();
            bool d2 = Terminal.DebugMode;
            Terminal.DebugMode = true;
            Terminal.Write("TLBShootdown: quarantine released, frames freed: ");
            Terminal.WriteLine(freed);
            Terminal.DebugMode = d2;
        }
        else if (nudge != 0)
            Nudge();
        X64.RestoreFlags(f);
    }

    // a full-flush request to the suspects only, waited for by nobody
    private static void Nudge()
    {
        if (SpinLock.TryAcquire(lockWord) == 0)
            return;                                 // a shootdown is on: it reaches them
        int gen = Atomic.Load(request) + 1;
        Atomic.Store(request + 4, 1);
        Memory.WriteU64(request + 8, 0);
        Memory.WriteU64(request + 16, 0);
        Atomic.Store(request, gen);
        int me = SMP.CurrentCpu();
        int n = SMP.CpuCount();
        int c = 0;
        while (c < n && c < 64)
        {
            if (c != me && IsSuspect(c) != 0)
            {
                LAPIC.SendFixed(SMP.ApicIdOf(c), InterruptVectors.TlbShootdown);
                sent = sent + 1;
            }
            c = c + 1;
        }
        SpinLock.Release(lockWord);
    }

    /// <summary>`test smp` (PI_SMP 120): make CPU c a suspect as a final timeout
    /// would, without waiting 30 s, and free one frame - the quarantine and the
    /// recovery (Poll, Nudge) run for real. Not counted in Timeouts. 1 = made,
    /// 0 = not (no such online CPU, or a suspect already).</summary>
    public static int SuspectTest(int c)
    {
        if (c <= 0 || c >= SMP.CpuCount() || c >= 64 || CpuArea.State(c) != M12.Abi.PerCpu.CPU_ONLINE || suspects != 0)
            return 0;
        int f = X64.SaveFlagsAndCli();
        MakeSuspect(c, Atomic.Load(request), SMP.TicksOf(c), 0);
        long p = Memory.AllocFrame();               // a frame freed now goes to the quarantine
        if (p != 0)
            Memory.FreeFrame(p);
        X64.RestoreFlags(f);
        return 1;
    }

    /// <summary>A request aimed at this CPU while it waits (for the shootdown
    /// lock, the big kernel lock, a remote stop): carried out.</summary>
    public static void ServicePending(int me)
    {
        int gen = Atomic.Load(request);
        int a = CpuArea.Area(me) + M12.Abi.PerCpu.PCPU_TLB_ACK;
        if (gen != 0 && Atomic.Load(a) != gen)
            Invalidate(a, gen);
    }

    private static void Invalidate(int ackAddr, int gen)
    {
        if (Atomic.Load(request + 4) != 0)
            X64.WriteCR3(X64.ReadCR3());
        else
            Memory.Invlpg(Memory.ReadU64(request + 8));
        Atomic.Store(ackAddr, gen);
    }

    /// <summary>Vector TlbShootdown (tlb_shootdown_stub), on the target CPU.</summary>
    public static void OnIpi()
    {
        int a = CpuArea.Area(SMP.CurrentCpu());
        int gen = Atomic.Load(request);
        if (a != 0)
            Invalidate(a + M12.Abi.PerCpu.PCPU_TLB_ACK, gen);
        LAPIC.SendEoi();
    }

    /// <summary>`test smp`: a shootdown to every Online CPU (as for the shared
    /// tables): one page, or all; the CPUs that acknowledged.</summary>
    public static int Shootdown(int page, int all)
    {
        if (all != 0)
            X64.WriteCR3(X64.ReadCR3());
        else
            Memory.Invlpg(page);
        return Remote(0, page, all);
    }

    public static int Count()
    {
        return shootdowns;
    }

    /// <summary>IPIs sent (a change no other CPU may hold sends none).</summary>
    public static int Sent()
    {
        return sent;
    }

    /// <summary>The last shootdown's generation.</summary>
    public static int Generation()
    {
        if (request == 0)
            return 0;
        return Atomic.Load(request);
    }

    /// <summary>Shootdowns a CPU did not answer by FinalUs (each made it a
    /// suspect - Poll).</summary>
    public static int Timeouts()
    {
        return unanswered;
    }

    /// <summary>The CPUs that are suspects now (a bit each).</summary>
    public static int Suspects()
    {
        return (int)suspects;
    }
}
