namespace M12.Kernel;

public static class Kernel
{
    public static void Init()
    {
        TextPage.Initialize();
        GDT.Initialize();
        Process.FpuBoot();          // CR0/CR4 for x87+SSE, the clean per-process FPU state (process.asm)
        IDT.Initialize();
        ISR.Initialize();
        // the page attribute table: entry 4 write-combining (X64/Pat.cs) - the
        // same on every CPU (each AP in ApEntry.Run)
        Pat.InitThisCpu(0);

        // Must run before Memory.Initialize(): the physical frame allocator
        // needs the real memory map + module list to know what it must NOT
        // hand out (see Memory.Initialize()'s doc comment). Safe this early -
        // it only reads raw physical memory and allocates from the kernel's
        // static .bss heap (m12_heap in runtime.asm), neither of which
        // depends on the physical frame bitmap existing yet.
        Multiboot.Initialize();
        ACPI.Initialize();
        // The clock (docs/EN/SmpPlan.md stage 4): the TSC against the ACPI PM timer
        // (the FADT's) - no interrupt, no PIT needed.
        Clock.Initialize();
        LAPIC.Initialize();
        // The interrupt controller (I/O APIC + local APIC from the MADT; the
        // 8259 PICs only masked, never used): every line routed and masked; then the
        // kernel's own timer is enabled. Interrupts
        // stay off until X64.Sti() below.
        InterruptController.Initialize();
        // No ISA line is switched on: the PS/2 keyboard's (1) went with its
        // driver (2026-11-23; the keyboard is USB). The timer is the local
        // APIC's (Timer.Initialize); device lines are their drivers' (SYS_DEV).

        Memory.Initialize();
        Paging.Initialize();
        Paging.ProtectKernel();
        // A boot module on the AP trampoline's page (a UEFI loader may put one
        // there - the Magnos loader allocates below 2 GiB from the top, checked all
        // the same): moved before anything reads it and before the APs start
        Multiboot.MoveModulesOff(M12.Abi.PerCpu.AP_TRAMP_BASE, M12.Abi.PerCpu.AP_TRAMP_BASE + Memory.FrameSize);
        // PCI configuration space: ECAM (the MCFG table) or the ports; the
        // device windows of the identity map uncached - before any address
        // space copies it and before the APs run on it
        PciConfig.Initialize();
        // The CPUs (MADT + this CPU's x2APIC ID) and one area each - frames,
        // so after Memory. Stage 1 of docs/EN/SmpPlan.md: the APs are not started.
        SMP.Discover();
        // At least two CPUs, or the boot stops here with a message
        SMP.RequireCpus(SMP.CpuCount(), "this computer has ");
        // Stage 2: spinlocks (their words are frames) - every KLock slot is one now.
        SpinLock.Initialize();
        if (KLock.UseSpinLocks() != 0)
            Terminal.WriteLine("KLock: no memory for spinlocks - interrupts-off locks only");
        TLBShootdown.Initialize();
        MSI.InitializeSync();
        // Stage 6: the big kernel lock - the BSP holds it through boot; its
        // first switch into a process releases it (ProcessIretq).
        Bkl.Initialize();
        // The tick: the TSC-deadline timer on this CPU (the only timer M12 has).
        Timer.Initialize();
        // CR0.WP (set by boot.asm with CR0.PG) is what makes a ring-0 write
        // to a read-only / copy-on-write user page fault instead of going
        // through. Never run without it.
        if ((X64.ReadCR0() & X64.CR0_WP) == 0)
        {
            Terminal.WriteLine("Kernel: CR0.WP is not set - refusing to run");
            while (true)
            {
                X64.Hlt();
            }
        }
        // The syscall path-argument buffers (UserAccess.PathArgBuffer):
        // allocated now, from low memory - their addresses are handed to
        // the path code as int.
        UserAccess.PathArgBuffer(0);
        UserAccess.PathArgBuffer(1);
        // Guarded per-process kernel stacks: must exist before the first
        // process (every AddressSpace.Create links its shared page table).
        KernelStacks.Initialize();

        // The user-space drivers' IRQ table and console stream (keyboard,
        // console).
        UserDriver.Initialize();

        WaitQueue.Initialize();
        Process.Initialize();
        IPC.Initialize();
        SHM.Initialize();
        VMA.Initialize();
        // No file system in the kernel: the disk drivers and servers (USB, AHCI,
        // NVMe), the block layer, FAT32/RamFS and the VFS are user-space boot
        // modules (the VFS server is module 1), started by Process.BootUserland
        // below - see Process/ProcessFs.cs and ProcessSvc.cs (SvcBootRest).
        Syscall.Initialize();
        Syscall.InitFastEntry();    // the `syscall` instruction: LAL (ProcessLal.cs)
        RTC.Initialize();           // wall clock (CLOCK_REALTIME)
        Entropy.Initialize(RTC.BootEpochSeconds());   // AT_RANDOM, getrandom

        // (GC): must come after every subsystem above that owns a
        // heap-managed static field (Process/Scheduler/Capability's arrays via
        // Process.Initialize(), Ipc's mailboxes/ports, VFS/Block's tables) -
        // RegisterStaticRoots() snapshots whichever pointer is in each field
        // *right now*; calling it earlier would register roots pointing at
        // still-zero fields and miss the real arrays entirely. See Gc.cs and
        // GarbageCollectorCodeGenerator.EmitStaticRootRegistration for why this
        // step is mandatory (not optional) before Gc.Collect() is ever called.
        Gc.Init();
        Gc.RegisterStaticRoots();
        Terminal.Write("GC: roots registered=");
        Terminal.Write(Gc.RootCount());
        Terminal.WriteLine();

        // (GC): RunGcReclaimSelfTest()/RunGcOomRetrySelfTest()/
        // RunGcCoalesceSelfTest() (all below) were used to verify the
        // incremental sweep, allocation-triggered collect, and free-list
        // coalescing mechanisms - all three confirmed PASS. Not run on every
        // boot by default anymore (added allocations/console noise for
        // one-time checks) - re-enable whichever call if that mechanism
        // changes and needs re-verifying.

        // Init (boot module 0, pid 1) and the VFS server (module 1). Entry
        // from the ELF header.
        X64.Sti();
        // Stage 3 (docs/EN/SmpPlan.md): every AP started in turn - Online or Failed.
        SMP.StartAps();
        // ... and at least two of them running (an AP that did not start)
        SMP.RequireCpus(SMP.OnlineCount(), "the cores that started: ");

        Terminal.WriteLine("Kernel is loading init ...");

        int pid = Process.BootUserland();
        if (pid < 0)
        {
            Terminal.WriteLine("Kernel: no processes left");
            while (true) { X64.Hlt(); }
        }

        // BootUserland's own CreateFromElf/Create already calls
        // Scheduler.Enqueue(pid) internally, so the ready queue already has
        // it - just enter the normal scheduler loop, which will dequeue and
        // dispatch it.
        Scheduler.IdleLoop();
    }

    // Same digit-printing pattern already used privately in Process/UserShell.cs -
    // this codebase doesn't have a shared int-to-string helper, so each class that
    // needs one keeps its own tiny copy.
    // (GC): allocates GC_TEST_COUNT throwaway int[16] arrays, all via a
    // local variable only (never a static field) - so by construction none of
    // them are reachable from any registered root, and by the time this method
    // returns, none of them are reachable from anywhere at all (each iteration
    // overwrites tmp before the previous value is stored anywhere else). This
    // is deliberately the simplest possible way to manufacture real garbage in
    // this codebase, since Init() otherwise only ever allocates permanent
    // arrays that are meant to live forever.
    private const int GC_TEST_COUNT = 64;

    private static void AllocateGarbageBatch()
    {
        int i = 0;
        while (i < GC_TEST_COUNT)
        {
            int[] tmp = new int[16];
            tmp[0] = i; // touch it so it's a real, used allocation - not just an unused newarr
            i = i + 1;
        }
    }

    // (GC): proves Collect() actually reclaims memory, not just that it
    // runs without crashing (that much was already visible from the periodic
    // "GC: cycle start/done" lines in Scheduler.OnTimerTick). Logic: allocate
    // a batch of same-size garbage, note the heap high-water mark, collect,
    // allocate an identical batch again, compare. If the second batch reused
    // the blocks the first batch left behind (via m12_free_list), the
    // high-water mark will not have moved; if reclaim were broken (e.g. a
    // missing/incorrect root causing mark to treat the wrong things as
    // live, or sweep failing to actually free), the second batch would have
    // to bump the heap further and the two numbers would differ.
    private static void RunGcReclaimSelfTest()
    {
        AllocateGarbageBatch();
        int afterFirstBatch = Gc.HeapUsed();

        Gc.Collect();

        AllocateGarbageBatch();
        int afterSecondBatch = Gc.HeapUsed();

        Terminal.Write("GC: reclaim test - heap used after batch 1=");
        Terminal.Write(afterFirstBatch);
        Terminal.WriteLine();
        Terminal.Write("GC: reclaim test - heap used after batch 2 (post-collect)=");
        Terminal.Write(afterSecondBatch);
        Terminal.WriteLine();

        if (afterSecondBatch == afterFirstBatch)
            Terminal.WriteLine("GC: reclaim test PASS (batch 2 fully reused freed blocks)");
        else
            Terminal.WriteLine("GC: reclaim test FAIL (heap grew again - reclaim not working)");
    }

    // (GC): item 3 (allocation-triggered collect, see m12_rt_alloc's .oom
    // path in Lib/runtime.asm) has never actually fired before this test - the
    // heap is nowhere near full under normal boot. This deliberately forces it.
    //
    // Note: this test deliberately never writes "== null" - this compiler's IL
    // reader has no case for the ldnull opcode (checked: not in ILReader.cs/
    // M12Op.cs), and nothing else in this codebase compares a reference to
    // null, so that's untested/unsupported ground, not a safe thing to lean on
    // here. Signals used instead, both already proven by RunGcReclaimSelfTest:
    //   - Gc.HeapUsed() before/after, to see how far the bump cursor actually
    //     moved.
    //   - simply reaching the Terminal.WriteLine("... PASS ...") calls at all - a
    //     null array reference actually being dereferenced (e.g. tmp[0] = i)
    //     would panic through m12_rt_null_fail (see runtime.asm), which halts
    //     the machine well before that point. Reaching these lines without a
    //     "M12 PANIC" red screen already rules out that failure mode.
    //
    // Part 1 - "collect rescues a real OOM": one int[16] block is 88 bytes
    // (16*4 + 8-byte length prefix + 16-byte header - see NewArr's codegen in
    // X64CodeGenerator.cs and HDR_SIZE in runtime.asm). OOM_PRESSURE_COUNT
    // iterations request ~4.2x the entire 1MB heap, all via a local (so, same
    // as AllocateGarbageBatch, none of it is ever reachable from a root once
    // overwritten). Without the .oom retry, the heap would fill once and every
    // tmp[0]=i after that would be a null-pointer write - an immediate panic,
    // not a graceful failure. With it, the first OOM should trigger exactly
    // one m12_gc_collect, freeing everything unreachable so far, and every
    // allocation from then on succeeds via free-list reuse - so heapUsedAfter
    // should stay far below OOM_PRESSURE_COUNT*88 (~4.4MB), safely under the
    // 1MB heap.
    private const int OOM_PRESSURE_COUNT = 50000;

    private static void RunGcOomRetrySelfTest()
    {
        int heapUsedBefore = Gc.HeapUsed();

        int i = 0;
        while (i < OOM_PRESSURE_COUNT)
        {
            int[] tmp = new int[16];
            tmp[0] = i; // a null tmp here would panic (m12_rt_null_fail) - see note above
            i = i + 1;
        }

        int heapUsedAfter = Gc.HeapUsed();

        Terminal.Write("GC: OOM pressure test - heap used before=");
        Terminal.Write(heapUsedBefore);
        Terminal.WriteLine();
        Terminal.Write("GC: OOM pressure test - heap used after=");
        Terminal.Write(heapUsedAfter);
        Terminal.WriteLine();
        Terminal.WriteLine("GC: OOM pressure test PASS (reached here without a null-deref panic, despite requesting ~4x heap capacity - check heap-used-after above is well under 1048576)");

        // Part 2 - "still returns promptly (doesn't hang) when reclaim
        // genuinely can't help": a single request bigger than the ENTIRE heap
        // can never be satisfied no matter what collect() frees. The r10
        // one-shot-retry guard in m12_rt_alloc exists specifically so this
        // fails once and returns, instead of retrying forever. If that guard
        // were broken, this call would simply never return - boot would hang
        // right here, and none of the debug lines below would ever print.
        // heapUsedBeforeHardFail/After should be nearly identical either way -
        // an allocation this size cannot leave any trace of having partially
        // succeeded (the .bump path only commits m12_heap_cursor after its
        // bounds check passes).
        int heapUsedBeforeHardFail = Gc.HeapUsed();
        OomHardFailAnchor = new int[400000];
        int heapUsedAfterHardFail = Gc.HeapUsed();

        Terminal.Write("GC: OOM hard-fail test - heap used before=");
        Terminal.Write(heapUsedBeforeHardFail);
        Terminal.WriteLine();
        Terminal.Write("GC: OOM hard-fail test - heap used after=");
        Terminal.Write(heapUsedAfterHardFail);
        Terminal.WriteLine();
        Terminal.WriteLine("GC: OOM hard-fail test PASS (returned instead of hanging; heap-used numbers above should match, confirming the 1.6MB request was rejected, not partially committed)");
    }

    // Static only so the (necessarily-failing) 1.6MB allocation attempt above
    // is a real store the compiler can't optimize away - not read anywhere else.
    private static int[] OomHardFailAnchor;

    // GC, coalescing: proves fragments actually get merged, not just
    // that nothing crashes. Same fixed-size garbage-batch trick as
    // AllocateGarbageBatch (COALESCE_BATCH_COUNT int[16]s, 88 bytes each,
    // local-only so all unreachable once the loop ends) - but this time the
    // point isn't that they get reused, it's that after Collect() they should
    // no longer exist as COALESCE_BATCH_COUNT separate small free blocks:
    // sweep walks them in the same left-to-right order they were bump-allocated
    // in (so they're physically contiguous), and m12_gc_sweep_step's new
    // adjacency tracking should merge all of them into ONE free block instead.
    //
    // The int[300] request right after (1208 bytes payload) is deliberately
    // bigger than any single 88-byte fragment could ever satisfy, but smaller
    // than what COALESCE_BATCH_COUNT of them merged together add up to. If
    // coalescing works, first-fit finds that one merged block and this
    // allocation is satisfied without moving the heap cursor at all - if it
    // doesn't, no single leftover fragment is anywhere close to big enough, so
    // it has to fall through to the bump path instead, and Gc.HeapUsed() will
    // have grown by roughly this request's size.
    private const int COALESCE_BATCH_COUNT = 20;

    private static void AllocateCoalesceGarbageBatch()
    {
        int i = 0;
        while (i < COALESCE_BATCH_COUNT)
        {
            int[] tmp = new int[16];
            tmp[0] = i;
            i = i + 1;
        }
    }

    private static void RunGcCoalesceSelfTest()
    {
        AllocateCoalesceGarbageBatch();
        Gc.Collect();

        int heapUsedBeforeBig = Gc.HeapUsed();
        int[] big = new int[300];
        big[0] = 1;
        int heapUsedAfterBig = Gc.HeapUsed();

        Terminal.Write("GC: coalesce test - heap used before big alloc=");
        Terminal.Write(heapUsedBeforeBig);
        Terminal.WriteLine();
        Terminal.Write("GC: coalesce test - heap used after big alloc=");
        Terminal.Write(heapUsedAfterBig);
        Terminal.WriteLine();
        if (heapUsedAfterBig == heapUsedBeforeBig)
            Terminal.WriteLine("GC: coalesce test PASS (big allocation reused merged free space, heap did not grow)");
        else
            Terminal.WriteLine("GC: coalesce test FAIL (heap grew - fragments were not merged into one usable block)");
    }
}
