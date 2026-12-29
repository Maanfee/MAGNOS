namespace M12.User;

/// <summary>
/// `test kgc`: the kernel's collector is precise in its heap (docs/EN/GC.md
/// §13) and in its compiled stack frames (§14) - the kernel's own self-test
/// (Core/KernelGcTest.cs, PI_KGC), run in one syscall:
///   1. 2000 kernel byte arrays whose addresses are kept only as numbers in
///      a long[] are freed by a collection;
///   2. 150 nodes rooted in a kernel static keep every reference (base
///      class, between plain fields, inline struct, boxed struct, array of
///      arrays, array of structs) through 3 rounds of garbage + collections;
///   3. the kernel heap verifies;
///   4. 16 dead 4KB blocks whose addresses only a caller frame's local of
///      16 longs holds are freed; a block that frame references stays;
///   5. 40MB of garbage in the 32MB heap: the allocator collects by itself;
///      a request bigger than the heap gets null;
///   6. Gc.RegisterRoot / UnregisterRoot: the one word that holds a block's
///      address is a root or is not; a reference in a struct-typed static is one.
/// </summary>
public static partial class Test
{
    private static void KernelGcRun()
    {
        int r = KgcInfo(0);
        int kept = KgcInfo(1);
        int failed = KgcInfo(2);
        int stackKept = KgcInfo(3);
        int frames = KgcInfo(4);
        int skipped = KgcInfo(5);
        if (r == 0)
            TestVerdict.Pass($"kgc (the kernel's collector is precise: heap - 78KB of kernel blocks held only as numbers in a long[] were freed ({kept} bytes still taken), 150 nodes with references in base, struct, box, array-of-arrays and struct-array fields intact, the heap verifies; stack - 64KB of blocks held only by a caller frame's longs were freed ({stackKept} bytes still taken), {frames} frames read precisely, {skipped} stack words left out so far; a full heap collects by itself; a registered word is a root until it is unregistered)");
        else
            TestVerdict.Fail($"kgc: {failed} checks failed (first #{r}); {kept} heap bytes, {stackKept} stack bytes still taken; {frames} frames read precisely");
    }

    private static int KgcInfo(int what)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_KGC, what, 0);
    }
}
