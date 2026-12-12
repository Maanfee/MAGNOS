namespace M12.Kernel;

/// <summary>
/// Thin control surface over the compiler-generated Mark &amp; Sweep collector
/// (see CodeGen/GarbageCollectorCodeGenerator.cs, emitted per-unit into
/// m12_gc_M12_Kernel.asm whenever this assembly has at least one newobj/newarr).
/// Every method here is an intrinsic (see the Gc entries in Program.cs's
/// intrinsics table) - the bodies below are never actually executed; they only
/// exist so this class type-checks as normal C#.
///
/// Call order contract (enforced by convention, not by the compiler):
///   1. Init()               - once, after Memory/Paging are up.
///   2. RegisterStaticRoots()- once, after every subsystem that owns a
///                             heap-managed static field (arrays, mostly) has
///                             already run its own Initialize(). Registers
///                             all of them as GC roots in one shot - see
///                             EmitStaticRootRegistration's doc comment for
///                             why this MUST happen before step 3 or the
///                             first cycle would free live kernel state.
///   3. Collect()             - any time after 1 and 2, as often as wanted.
///
/// See Kernel.Init() for the real call sites of 1/2, and Scheduler.OnTimerTick()
/// for the real (periodic) call site of 3.
/// </summary>
public static class Gc
{
    /// <summary>Must be called exactly once, before RegisterStaticRoots/Collect.</summary>
    public static void Init() { }

    /// <summary>
    /// Registers every static field of M12.Kernel that is actually a
    /// heap-managed reference (an array or an object, per GcRefKind in the
    /// compiler) as a GC root - auto-generated, see
    /// m12_gc_register_static_roots_M12_Kernel in m12_gc_M12_Kernel.asm.
    /// Must be called exactly once, after Init() and after every subsystem's
    /// own Initialize() (so the fields it registers already hold their
    /// allocated pointers, not stale zeros).
    /// </summary>
    public static void RegisterStaticRoots() { }

    /// <summary>
    /// Registers the address of a single memory slot (NOT the pointer stored
    /// in it - its address) as an additional GC root, beyond what
    /// RegisterStaticRoots already covers. addr is the value of an ecx-style
    /// slot address; see m12_gc_register_root's doc comment in
    /// GarbageCollectorCodeGenerator.cs. Not reachable from compiled M12 C#
    /// today (no address-of operator yet) - kept for hand-written asm / a
    /// future compiler feature. Returns 1 on success, 0 if the root table
    /// (M12_GC_MAX_ROOTS) is full.
    /// </summary>
    public static int RegisterRoot(int addr)
    {
        return 0;
    }

    /// <summary>Undoes a RegisterRoot(addr). Idempotent - see asm doc comment.</summary>
    public static void UnregisterRoot(int addr) { }

    /// <summary>
    /// Runs one full GC cycle (mark, then the entire sweep pass), blocking
    /// until completely finished. Safe to call repeatedly. Use this when you
    /// specifically want "one call, fully done" (e.g. the reclaim self-test
    /// below) - for anything running on the timer-IRQ path, use
    /// StartCycle() + SweepStep() instead so the sweep cost is spread across
    /// many ticks rather than blocking interrupts for one potentially-long call.
    /// </summary>
    public static void Collect() { }

    /// <summary>
    /// Runs mark, then starts (but does not finish) an incremental sweep.
    /// Pair with repeated SweepStep() calls (see Scheduler.OnTimerTick) to
    /// actually finish reclaiming - calling this again before a previous
    /// sweep has finished just restarts sweep progress from the top (mark is
    /// re-run too, which is always safe, just wasted work if the previous
    /// pass hadn't finished yet).
    /// </summary>
    public static void StartCycle() { }

    /// <summary>
    /// Advances an in-progress sweep (started by StartCycle()) by a small,
    /// fixed amount of work (M12_GC_SWEEP_CHUNK blocks - see
    /// GarbageCollectorCodeGenerator.cs). Safe and cheap to call even when no
    /// sweep is running (returns 0 immediately). Returns 1 exactly on the one
    /// call that finishes the pass (a transition, not a level) - useful for
    /// logging "cycle done" exactly once instead of every tick afterward.
    /// </summary>
    public static int SweepStep()
    {
        return 0;
    }

    /// <summary>
    /// Debug/observability only - returns how many roots are currently
    /// registered (m12_gc_roots_count). Not needed for correctness; exists so
    /// a caller (Kernel.Init, right after RegisterStaticRoots()) can print and
    /// sanity-check the number instead of just assuming registration worked.
    /// </summary>
    public static int RootCount()
    {
        return 0;
    }

    /// <summary>
    /// Debug/observability only - returns total bytes ever bumped past the
    /// base of the heap (see m12_gc_heap_used's doc comment - this does NOT
    /// go down when blocks are freed, only reuse of a freed block via the
    /// free-list avoids moving it further). Used by Kernel's reclaim self-test
    /// to prove Collect() actually returns blocks to the free list, not just
    /// that it runs without crashing.
    /// </summary>
    public static int HeapUsed()
    {
        return 0;
    }

    /// <summary>The bytes the last Collect left free (m12_gc_free_bytes) -
    /// KernelGcTest measures what a collection got back.</summary>
    public static int FreeBytes()
    {
        return 0;
    }

    /// <summary>The heap's integrity check (m12_gc_verify): 0 = consistent.</summary>
    public static int Verify()
    {
        return 0;
    }

    /// <summary>The stack scan (m12_gc_stack_info): 0 the frames the last
    /// collection read precisely (docs/EN/GC.md §14), 1 the stack words left
    /// out since boot.</summary>
    public static int StackInfo(int what)
    {
        return 0;
    }
}