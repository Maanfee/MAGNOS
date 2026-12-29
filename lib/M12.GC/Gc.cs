// Seen by every file of the units that compile this one (the kernel and the
// programs: <Compile Include> in both projects, as M12.CoreLib), so a
// call is just Gc.Collect().
global using M12.Runtime;

namespace M12.Runtime;

/// <summary>
/// The control surface of the garbage collector library (docs/GC.md,
/// X64/gc_core.asm), the same class in the kernel and in every C# program.
/// Every method is an intrinsic: the compiler turns a call into a direct call
/// of the library's routine (compiler/M12.AOT, CoreRuntimeIntrinsics.cs), so the
/// bodies below never run - they only give the class its C# shape.
///
/// The kernel: Init() once after Memory/Paging are up, RegisterStaticRoots()
/// once after every subsystem that owns a static reference has initialized
/// (Kernel.Init()) - a collection before that would free live kernel state -
/// then Collect(), or StartCycle() + SweepStep() on the timer
/// (Scheduler.OnTimerTick).
///
/// A C# program needs neither (docs/GC.md §11): its first `new` maps the heap
/// and turns the collector on, and its runtime finds the roots itself
/// (m12_rt_gc_extra_roots: data, bss, the sbrk heap; and the stack). A full
/// heap is collected, and grown when a collection frees less than half of it.
/// </summary>
public static class Gc
{
    /// <summary>No roots. Once, before RegisterStaticRoots/RegisterRoot/Collect.</summary>
    public static void Init() { }

    /// <summary>
    /// From here on every static field of the unit that holds a heap reference
    /// is a root (the unit's table m12_gc_static_roots, GcMetadataGenerator.cs).
    /// Once, after Init() and after the fields' own initialization.
    /// </summary>
    public static void RegisterStaticRoots() { }

    /// <summary>
    /// Registers the ADDRESS of one memory slot (not the reference in it) as a
    /// root. 1, or 0: GC_MAX_ROOTS are registered already.
    /// </summary>
    public static int RegisterRoot(nint addr) { return 0; }

    /// <summary>Undoes RegisterRoot(addr); nothing when it is not registered.</summary>
    public static void UnregisterRoot(nint addr) { }

    /// <summary>
    /// One full cycle, finished on return: mark, sweep, coalesce. On the
    /// timer use StartCycle() + SweepStep(), which spread the sweep.
    /// </summary>
    public static void Collect() { }

    /// <summary>
    /// Mark, then start an incremental sweep that SweepStep() calls finish.
    /// Called again before that, it starts over (safe, only wasted work).
    /// </summary>
    public static void StartCycle() { }

    /// <summary>
    /// Advances a running sweep by a small, fixed amount of work. 1 exactly on
    /// the call that finishes it, else 0 (also when none is running).
    /// </summary>
    public static int SweepStep() { return 0; }

    /// <summary>The roots now: the static ones and those of RegisterRoot.</summary>
    public static int RootCount() { return 0; }

    /// <summary>
    /// The heap's high-water mark in bytes: never goes back, so a second
    /// batch that does not raise it was served from collected blocks.
    /// </summary>
    public static int HeapUsed() { return 0; }

    /// <summary>The bytes the last Collect left free.</summary>
    public static int FreeBytes() { return 0; }

    /// <summary>The largest free block in bytes (fragmentation).</summary>
    public static int LargestFree() { return 0; }

    /// <summary>The heap's integrity check (blocks, allocation bitmap, free
    /// list): the problems found, 0 = consistent.</summary>
    public static int Verify() { return 0; }

    /// <summary>The stack scan: 0 the frames the last collection read
    /// precisely (docs/GC.md §14-15), 1 the stack words left out since the
    /// start.</summary>
    public static int StackInfo(int what) { return 0; }
}
