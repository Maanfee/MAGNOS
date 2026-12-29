namespace M12.User;

/// <summary>
/// `test smp`: the CPUs (X64/SMP/SMP.cs, docs/EN/SmpPlan.md) through PI_SMP.
/// Stage 1, discovery, and stage 3, the APs started (INIT-SIPI-SIPI):
///   A  the discovery ran; 1..CPU_LIMIT CPUs, no more than the MADT lists;
///      x2APIC up; at least one I/O APIC; the BSP is in the MADT
///   B  the BSP Online; every AP Online (parked idle - no process runs on
///      an AP yet) or Failed, none in between; in QEMU none fails
///   C  every CPU has its own area (its index word) and a distinct x2APIC ID
///   D  out of range: no APIC ID, no state; an unknown query is refused
///   E  an AP that never answers: a start of a CPU that does not exist ends
///      Failed after the timeout, the others unchanged
///   F  stage 5: each Online AP has a TSS of its own, takes a reschedule
///      IPI, runs posted work and reads the same clock (within 5 ms); with
///      the TSC-deadline timer each AP's timer ticks
///   G  stage 7: a TLB shootdown (a page, a full flush) is acknowledged by
///      every Online CPU in time
///   G2 the real paths: a child's exit (its kernel stack freed from the
///      shared window) sends shootdowns every Online AP acknowledges; this
///      process's own fresh pages need none (a new mapping was never cached)
///   H  a late AP (3+ CPUs): AP 1 given up at once arrives late and parks
///      (Failed), AP 2 started right after comes Online, AP 1 restarted
///      comes Online; none left Starting
///   H2 the same with AP 1 holding KLock.RunTime in its tick when it is
///      taken down: parked first (SMP.Stop), it comes back holding no lock,
///      nothing waits on it for good
/// The verdict names the CPU count (boot with -smp 1, 2, N).
/// </summary>
public static partial class Test
{
    private static int SmpInfo(int what, int cpu)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, what, cpu);
    }

    private static void RunSmpTest()
    {
        PxBegin();
        // A
        int cpus = SmpInfo(0, 0);
        PxEq(1, SmpInfo(11, 0), 1);
        PxEq(2, cpus >= 1 ? 1 : 0, 1);
        PxEq(3, cpus <= SmpInfo(12, 0) ? 1 : 0, 1);
        PxEq(4, cpus <= SmpInfo(5, 0) ? 1 : 0, 1);
        PxEq(5, SmpInfo(8, 0), 1);
        PxEq(6, SmpInfo(9, 0) >= 1 ? 1 : 0, 1);
        PxEq(7, SmpInfo(4, 0) >= 0 ? 1 : 0, 1);
        PxEq(8, SmpInfo(12, 0), M12.Abi.KernelConstants.CPU_LIMIT);

        // B - stage 3: every AP started, each Online (parked idle) or Failed
        int failed = SmpInfo(13, 0);
        PxEq(10, SmpInfo(1, 0), cpus - failed);
        PxEq(11, SmpInfo(3, 0), M12.Abi.PerCpu.CPU_ONLINE);
        int c = 1;
        int undecided = 0;
        int online = 0;
        while (c < cpus)
        {
            int st = SmpInfo(3, c);
            if (st == M12.Abi.PerCpu.CPU_ONLINE)
            {
                online = online + 1;
            }
            else if (st != M12.Abi.PerCpu.CPU_FAILED)
                undecided = undecided + 1;
            c = c + 1;
        }
        PxEq(12, undecided, 0);
        PxEq(14, failed, 0);                                     // QEMU: every listed CPU answers
        PxEq(15, online, cpus - 1);
        PxEq(16, SmpInfo(17, 0), cpus > 1 ? 1 : 0);
        PxEq(17, SmpInfo(18, 0) > 0 ? 1 : 0, 1);

        // C
        int badIndex = 0;
        int badId = 0;
        int dup = 0;
        c = 0;
        while (c < cpus)
        {
            if (SmpInfo(10, c) != c)
                badIndex = badIndex + 1;
            int id = SmpInfo(2, c);
            if (id < 0)
                badId = badId + 1;
            int d = c + 1;
            while (d < cpus)
            {
                if (SmpInfo(2, d) == id)
                    dup = dup + 1;
                d = d + 1;
            }
            c = c + 1;
        }
        PxEq(20, badIndex, 0);
        PxEq(21, badId, 0);
        PxEq(22, dup, 0);
        PxEq(23, SmpInfo(6, 0) >= 0 ? 1 : 0, 1);
        PxEq(24, SmpInfo(7, 0) >= 0 ? 1 : 0, 1);

        // D
        PxEq(30, SmpInfo(2, cpus), -1);
        PxEq(31, SmpInfo(2, -1), -1);
        PxEq(32, SmpInfo(3, cpus), -1);
        PxEq(33, SmpInfo(10, cpus), -1);
        PxEq(34, SmpInfo(299, 0) < 0 ? 1 : 0, 1);           // an unused number (Prof: 70..101, 300.., 400..)

        // E - an AP that never answers: a CPU that does not exist is started
        // through the same steps and ends Failed after the timeout; the real
        // CPUs are untouched
        // F - stage 5: every Online AP has its own TSS, takes a reschedule
        // IPI, runs posted work and reads the same clock (within 5 ms); in
        // TSC-deadline mode every CPU's timer ticks
        int noIpi = 0;
        int sharedTss = 0;
        int skewed = 0;
        int silent = 0;
        int deadline = SmpInfo(20, 0) == 1 ? 1 : 0;
        // stage 6: this process may move between CPUs from one call to the
        // next - "every other CPU" is decided inside one kernel call
        noIpi = SmpInfo(46, 0);
        skewed = SmpInfo(47, 0) > 5 ? 1 : 0;
        c = 1;
        while (c < cpus)
        {
            if (SmpInfo(3, c) == M12.Abi.PerCpu.CPU_ONLINE)
            {
                int tss = SmpInfo(29, c);
                if (tss == 0 || tss == SmpInfo(29, 0))
                    sharedTss = sharedTss + 1;
                int d = c + 1;
                while (d < cpus)
                {
                    if (SmpInfo(29, d) == tss)
                        sharedTss = sharedTss + 1;
                    d = d + 1;
                }
                if (deadline == 1)
                {
                    int k0 = SmpInfo(22, c);
                    Sys.Sleep(20);
                    if (SmpInfo(22, c) <= k0)
                        silent = silent + 1;
                }
            }
            c = c + 1;
        }
        PxEq(40, noIpi, 0);
        PxEq(41, sharedTss, 0);
        PxEq(42, skewed, 0);
        PxEq(43, silent, 0);
        // G - stage 7: a TLB shootdown (one page, then all) reaches every
        // Online CPU and each acknowledges it in time
        int onl = SmpInfo(1, 0);
        PxEq(46, SmpInfo(31, 0), onl);
        PxEq(47, SmpInfo(31, 1), onl);
        PxEq(48, SmpInfo(32, 0), 0);
        PxEq(49, SmpInfo(49, 0), 0);                             // every other CPU at the last generation

        // G2 - the real paths: a child's exit frees its kernel stack (the
        // shared kernel-stack window: every CPU may hold it) - shootdowns
        // go out and every Online AP acknowledged the last one before the
        // frames were freed; a change in this process's own address space
        // (its pages) concerns no AP - no IPI for it
        if (onl > 1)
        {
            int n0 = SmpInfo(36, 0);
            int kid = Sys.Fork();
            if (kid == 0)
                Sys.ExitStatus(0);
            Sys.Wait(kid);
            Sys.Sleep(30);                                       // a deferred stack free: the next tick
            Sys.MemFree();                                       // stacks wait for one shootdown a batch: a free-memory query sends it
            PxEq(65, SmpInfo(36, 0) > n0 ? 1 : 0, 1);
            PxEq(66, SmpInfo(32, 0), 0);                         // every target answered (a miss makes it a suspect - part I)
        }
        PxEq(45, SmpInfo(26, cpus), -1);

        if (cpus > 1)
        {
            PxEq(50, SmpInfo(14, 0), M12.Abi.PerCpu.CPU_FAILED);
            PxEq(51, SmpInfo(15, 0) >= 100000 ? 1 : 0, 1);
            PxEq(52, SmpInfo(1, 0), cpus - failed);
            PxEq(53, SmpInfo(13, 0), failed);
        }

        // H - an AP that answers late cannot keep the next one from starting
        // (each AP takes only its own start-table entry): with 3+ CPUs, AP 1
        // is given up at once and arrives late (parked, Failed), AP 2 starts
        // right after it - Online; then AP 1 again - Online; none Starting
        if (cpus >= 4 && failed == 0)
        {
            int late0 = SmpInfo(35, 0);
            int lr = SmpInfo(34, 0);                             // -1: fewer than two idle APs right now
            if (lr != -1)
            {
                PxEq(60, lr, 0);
                PxEq(61, SmpInfo(35, 0), late0 + 1);
            }
            PxEq(62, SmpInfo(1, 0), cpus);
            int starting = 0;
            c = 0;
            while (c < cpus)
            {
                if (SmpInfo(3, c) == M12.Abi.PerCpu.CPU_STARTING)
                    starting = starting + 1;
                c = c + 1;
            }
            PxEq(63, starting, 0);
            PxEq(64, SmpInfo(47, 0) <= 5 ? 1 : 0, 1);           // the restarted ones run posted work on one clock
        }

        // H2 - H again with AP 1 inside KLock.RunTime when it is taken down
        // (its tick takes the lock and holds it 20 ms - Clock.HoldRunTime):
        // SMP.Stop parks it first, outside the section - it comes back
        // holding nothing (step 9: KLock.Nested unchanged) and the machine
        // goes on. Before the park, the INIT left the lock held: every
        // CPU's next tick spun on it - this test never ended
        if (cpus >= 4 && failed == 0)
        {
            int lr2 = SmpInfo(34, 1);
            if (lr2 != -1)
                PxEq(67, lr2, 0);
            PxEq(68, SmpInfo(1, 0), cpus);
        }

        // I - a CPU that did not answer a shootdown by the final timeout is a
        // suspect, not a stop (TLBShootdown.MakeSuspect): every frame freed
        // from then on is held (Memory's quarantine); a full flush is sent to
        // it (Poll / Nudge) and, once it has acknowledged, it is cleared and
        // the quarantine released. PI_SMP 120 makes CPU 1 a suspect as the
        // timeout would (no 30 s wait) and frees a frame.
        if (SmpInfo(1, 0) > 1 && SmpInfo(3, 1) == M12.Abi.PerCpu.CPU_ONLINE)
        {
            int q0 = SmpInfo(123, 0);
            PxEq(70, SmpInfo(120, 1), 1);
            PxEq(71, SmpInfo(123, 0) > q0 ? 1 : 0, 1);          // the frame went to the quarantine
            int guard = 0;
            while ((SmpInfo(121, 0) != 0 || SmpInfo(122, 0) != 0) && guard < 200)
            {
                Sys.Sleep(5);
                guard = guard + 1;
            }
            PxEq(72, SmpInfo(121, 0), 0);                        // it flushed: no suspect
            PxEq(73, SmpInfo(122, 0), 0);                        // the quarantine released
            PxEq(74, SmpInfo(32, 0), 0);                         // not a real timeout
        }

        // J - the kernel's page tables are shared by every address space
        // (AddressSpace.SharedKernelPt): copies exist, and no user page was
        // ever put into one (Paging.MapPageIn refuses it)
        PxEq(75, SmpInfo(139, 0) > 0 ? 1 : 0, 1);
        PxEq(76, SmpInfo(138, 0), 0);

        PxKernelClean(40);
        if (pxBad == 0)
            TestVerdict.Pass("smp (stages 1, 3, 5, 7: {0} CPU(s) from the MADT, every AP started - Online with its own TSS, taking IPIs and posted work on one clock, acknowledging TLB shootdowns; an absent one Failed after the timeout; per-CPU areas, distinct x2APIC IDs, I/O APIC present; {1} checks)", cpus, pxChecks);
        else
            TestVerdict.Fail("smp: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
    }
}
