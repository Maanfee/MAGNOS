namespace M12.Kernel;

/// <summary>PI_KGC self-test: a struct with references between plain words.</summary>
public struct KgcPair
{
    public int X;
    public byte[] Bytes;
    public long Y;
    public int[] Arr;
}

/// <summary>PI_KGC self-test: a local of 16 plain words (the stack part).</summary>
public struct KgcAddrs
{
    public long A0, A1, A2, A3, A4, A5, A6, A7, A8, A9, A10, A11, A12, A13, A14, A15;
}

/// <summary>PI_KGC self-test: a base class with a reference among plain fields.</summary>
public class KgcBase
{
    public int A;
    public byte[] Name;
    public long L;
}

/// <summary>PI_KGC self-test: a node - inherited, own and struct-inline references.</summary>
public class KgcNode : KgcBase
{
    public int B;
    public KgcNode Next;
    public KgcPair Pair;
    public object Boxed;
    public long[] Longs;
    public int[][] Jag;
    public KgcPair[] Pairs;
    public byte Tail;
}

/// <summary>
/// PI_KGC (`test kgc`): the kernel's heap is scanned precisely (docs/EN/GC.md
/// §13) - each block's layout (M12AOT: GcLayouts.PreciseHeap, also for
/// M12_Kernel) says which of its words may hold a reference.
///   1. byte arrays whose addresses are kept only as numbers in a long[]
///      are freed by a collection (a conservative scan of the long[] kept
///      every one of them);
///   2. a list of nodes rooted in a static keeps every reference intact
///      through collections and garbage - in a base class's field, between
///      plain fields, inside a struct field, in a boxed struct, an array of
///      arrays, an array of structs - and the plain words next to them;
///   3. the heap verifies;
///   4. the stack is read precisely in compiled frames (docs/EN/GC.md §14):
///      16 dead 4KB blocks whose addresses only a caller frame's local of
///      16 longs holds are freed, while a block that frame holds through a
///      real reference stays, unchanged, and the scan read frames precisely;
///   5. a full heap: garbage for more than the whole heap, with no collection
///      asked for - the allocator collects by itself (m12_rt_heap_more,
///      runtime.asm) and every request succeeds; one bigger than the heap
///      gets null, at once; a live block stays unchanged and the heap verifies;
///   6. Gc.RegisterRoot: a block whose address only a plain static long holds
///      stays while that word is a registered root and is freed after
///      UnregisterRoot; a full table answers 0 and changes nothing; a
///      reference inside a struct-typed static is a root.
/// Runs inside one syscall, under the big kernel lock: the collection is the
/// kernel's own (its roots: the statics and this CPU's stack).
/// </summary>
public static class KernelGcTest
{
    private const int Blocks = 2000;
    private const int BlockBytes = 40;
    private const int Nodes = 150;
    private static long[] numbers;           // 1: addresses as plain longs
    private static KgcNode list;             // 2: the only root
    private static int fails;
    private static int firstFail;
    private static int keptLast;

    /// <summary>what 0: run - 0 = passed, else the first failed check;
    /// 1: the bytes of part 1 still taken after its collection (last run);
    /// 2: the checks failed (last run).</summary>
    public static int Run(int what)
    {
        if (what == 1)
            return keptLast;
        if (what == 2)
            return fails;
        if (what == 3)
            return stackKept;
        if (what == 4)
            return stackFrames;
        if (what == 5)
            return Gc.StackInfo(1);
        if (what != 0)
            return Capability.Fail(Capability.EINVAL);
        fails = 0;
        firstFail = 0;

        // 1. dead blocks referenced only by numbers
        numbers = new long[Blocks];
        Gc.Collect();
        int free0 = Gc.FreeBytes();
        int heap0 = Gc.HeapUsed();
        MakeNumbered();
        Scrub(40);
        int made = Blocks * BlockBytes;
        Check(1, numbers[Blocks - 1] != 0);
        Gc.Collect();
        int kept = free0 + (Gc.HeapUsed() - heap0) - Gc.FreeBytes();
        keptLast = kept;
        Check(2, kept < made / 4);
        numbers = null;

        // 2. live references in every shape
        list = null;
        int n = 0;
        while (n < Nodes)
        {
            KgcNode node = Build(n);
            node.Next = list;
            list = node;
            int[] junk = new int[300];
            if (junk == null)
                Check(4, false);
            n = n + 1;
        }
        Scrub(40);
        Check(5, CheckList() == Nodes);
        int round = 0;
        while (round < 3)
        {
            Churn();
            Gc.Collect();
            round = round + 1;
        }
        Check(6, CheckList() == Nodes);

        // 3. the heap's own checks
        Check(7, Gc.Verify() == 0);
        list = null;
        Gc.Collect();

        // 4. the stack
        stackKept = StackPart();
        Check(10, stackKept < StackBlocks * StackBlockBytes / 4);
        Check(11, stackFrames > 0);
        Check(12, Gc.Verify() == 0);

        // 5. a full heap
        byte[] live = Bytes(78, 6);
        Check(15, FillHeap() == 0);
        Check(16, TooBig());
        Check(17, BytesOk(live, 78, 6));
        Check(18, Gc.Verify() == 0);

        // 6. the roots
        RootPart();
        Check(25, Gc.Verify() == 0);
        Gc.Collect();                           // leave the garbage to no one
        return firstFail;
    }

    private static long rootWord;            // 6: an address as a number
    private static KgcPair rootPair;         // 6: references inside a struct

    private static unsafe void RootPart()
    {
        rootPair.Bytes = Bytes(79, 7);
        rootPair.Arr = new int[1];
        rootPair.Arr[0] = 4242;
        rootWord = MakeDead();
        int count = Gc.RootCount();
        fixed (long* slot = &rootWord)
        {
            Check(19, Gc.RegisterRoot((nint)slot) == 1 && Gc.RootCount() == count + 1);
            Scrub(40);
            Churn();
            CollectHere();
            Churn();
            int free0 = Gc.FreeBytes();
            Check(20, *(byte*)rootWord == 1);
            Check(21, BytesOk(rootPair.Bytes, 79, 7) && rootPair.Arr[0] == 4242);
            CollectHere();
            free0 = Gc.FreeBytes();
            int heap0 = Gc.HeapUsed();
            Gc.UnregisterRoot((nint)slot);
            Check(22, Gc.RootCount() == count);
            Scrub(40);
            CollectHere();
            Check(23, Gc.FreeBytes() - free0 - (Gc.HeapUsed() - heap0) >= StackBlockBytes);

            // full: every free place, then one more
            int n = 0;
            while (n <= M12.Abi.GcABI.GC_MAX_ROOTS && Gc.RegisterRoot((nint)slot) == 1)
                n = n + 1;
            Check(24, n == M12.Abi.GcABI.GC_MAX_ROOTS && Gc.RootCount() == count + n);
            rootWord = 0;
            while (n > 0)
            {
                Gc.UnregisterRoot((nint)slot);
                n = n - 1;
            }
            Check(26, Gc.RootCount() == count);
        }
        rootPair.Bytes = null;
        rootPair.Arr = null;
    }

    private const int FillBlockBytes = 65536;

    // 1.25 heaps of garbage: the requests that got null. The timer cannot
    // collect in between (one syscall, interrupts off, under the big lock).
    private static int FillHeap()
    {
        int failed = 0;
        int n = M12.Abi.MemoryLayout.KERNEL_HEAP_SIZE / FillBlockBytes * 5 / 4;
        while (n > 0)
        {
            byte[] junk = new byte[FillBlockBytes - 24];
            if (junk == null)
                failed = failed + 1;
            else
                junk[0] = 1;
            n = n - 1;
        }
        return failed;
    }

    private static bool TooBig()
    {
        byte[] big = new byte[M12.Abi.MemoryLayout.KERNEL_HEAP_SIZE];
        return big == null;
    }

    private const int StackBlocks = 16;
    private const int StackBlockBytes = 4096;
    private static int stackKept;
    private static int stackFrames;

    // The dead blocks' addresses live only in addrs (16 longs: words the
    // frame map leaves out); live is a real reference in the same frame.
    // The collections run in a callee (CollectHere): this frame is then a
    // caller's, found by its return address - the innermost frame stays
    // conservative.
    private static int StackPart()
    {
        KgcAddrs addrs = new KgcAddrs();
        byte[] live = Bytes(77, 5);
        CollectHere();
        int free0 = Gc.FreeBytes();
        int heap0 = Gc.HeapUsed();
        addrs.A0 = MakeDead();
        addrs.A1 = MakeDead();
        addrs.A2 = MakeDead();
        addrs.A3 = MakeDead();
        addrs.A4 = MakeDead();
        addrs.A5 = MakeDead();
        addrs.A6 = MakeDead();
        addrs.A7 = MakeDead();
        addrs.A8 = MakeDead();
        addrs.A9 = MakeDead();
        addrs.A10 = MakeDead();
        addrs.A11 = MakeDead();
        addrs.A12 = MakeDead();
        addrs.A13 = MakeDead();
        addrs.A14 = MakeDead();
        addrs.A15 = MakeDead();
        Scrub(40);
        CollectHere();
        stackFrames = Gc.StackInfo(0);
        int kept = free0 + (Gc.HeapUsed() - heap0) - Gc.FreeBytes();
        Churn();                                // reuse what was freed: live must not be among it
        Check(13, BytesOk(live, 77, 5));
        Check(14, addrs.A0 != 0 && addrs.A15 != 0 && addrs.A7 != addrs.A8);
        return kept;
    }

    private static void CollectHere()
    {
        Gc.Collect();
    }

    // A block nothing refers to; its address as a number.
    private static unsafe long MakeDead()
    {
        byte[] d = new byte[StackBlockBytes - 24];
        d[0] = 1;
        fixed (byte* p = d)
            return (long)p;
    }

    // Byte arrays of one size; their addresses go only into numbers.
    private static unsafe void MakeNumbered()
    {
        int i = 0;
        while (i < Blocks)
        {
            byte[] b = new byte[BlockBytes - 24];
            b[0] = (byte)i;
            fixed (byte* p = b)
                numbers[i] = (long)p;
            i = i + 1;
        }
    }

    private static byte[] Bytes(int n, int salt)
    {
        byte[] b = new byte[24];
        int k = 0;
        while (k < 24)
        {
            b[k] = (byte)(n * 7 + salt + k);
            k = k + 1;
        }
        return b;
    }

    private static bool BytesOk(byte[] b, int n, int salt)
    {
        if (b == null || b.Length != 24)
            return false;
        int k = 0;
        while (k < 24)
        {
            if (b[k] != (byte)(n * 7 + salt + k))
                return false;
            k = k + 1;
        }
        return true;
    }

    private static KgcNode Build(int n)
    {
        KgcNode node = new KgcNode();
        node.A = n * 3 + 1;
        node.Name = Bytes(n, 1);
        node.L = 0x1800000000L + n;
        node.B = n * 5 + 2;
        node.Pair.X = n + 11;
        node.Pair.Bytes = Bytes(n, 2);
        node.Pair.Y = n * 1000L;
        node.Pair.Arr = new int[3];
        node.Pair.Arr[2] = n + 2;
        KgcPair boxed = new KgcPair();
        boxed.X = n + 22;
        boxed.Bytes = Bytes(n, 3);
        boxed.Arr = new int[1];
        boxed.Arr[0] = n * 2;
        node.Boxed = boxed;
        node.Longs = new long[2];
        node.Longs[1] = (long)n * n;
        node.Jag = new int[3][];
        node.Jag[0] = new int[1];
        node.Jag[0][0] = n + 5;
        node.Jag[2] = new int[2];
        node.Jag[2][1] = n + 6;
        node.Pairs = new KgcPair[2];
        node.Pairs[1].X = n + 33;
        node.Pairs[1].Bytes = Bytes(n, 4);
        node.Pairs[1].Arr = new int[1];
        node.Pairs[1].Arr[0] = n + 44;
        node.Tail = (byte)(n & 0x7F);
        return node;
    }

    // List nodes whose every field still holds what Build put there.
    private static int CheckList()
    {
        int good = 0;
        KgcNode node = list;
        int n = Nodes - 1;
        while (node != null)
        {
            if (NodeOk(node, n))
                good = good + 1;
            node = node.Next;
            n = n - 1;
        }
        return good;
    }

    private static bool NodeOk(KgcNode node, int n)
    {
        if (node.A != n * 3 + 1 || node.L != 0x1800000000L + n || node.B != n * 5 + 2 || node.Tail != (byte)(n & 0x7F))
            return false;
        if (!BytesOk(node.Name, n, 1) || !BytesOk(node.Pair.Bytes, n, 2))
            return false;
        if (node.Pair.X != n + 11 || node.Pair.Y != n * 1000L)
            return false;
        if (node.Pair.Arr == null || node.Pair.Arr.Length != 3 || node.Pair.Arr[2] != n + 2)
            return false;
        KgcPair boxed = (KgcPair)node.Boxed;
        if (boxed.X != n + 22 || !BytesOk(boxed.Bytes, n, 3) || boxed.Arr[0] != n * 2)
            return false;
        if (node.Longs[1] != (long)n * n)
            return false;
        if (node.Jag[1] != null || node.Jag[0][0] != n + 5 || node.Jag[2][1] != n + 6)
            return false;
        if (node.Pairs[1].X != n + 33 || !BytesOk(node.Pairs[1].Bytes, n, 4) || node.Pairs[1].Arr[0] != n + 44)
            return false;
        return true;
    }

    // Garbage of every kind the list holds, enough for several collections.
    private static void Churn()
    {
        int i = 0;
        while (i < 200)
        {
            KgcNode g = Build(i + 7000);
            long[] big = new long[500];
            if (g == null || big == null)
                Check(8, false);
            i = i + 1;
        }
    }

    // Deep calls with zeroed locals: no stale copy of an address stays in
    // the dead frames below the caller (the stack is scanned conservatively).
    private static int Scrub(int depth)
    {
        int a = 0;
        int b = 0;
        int c = 0;
        int d = 0;
        if (depth > 0)
            a = Scrub(depth - 1);
        return a + b + c + d;
    }

    private static void Check(int id, bool ok)
    {
        if (ok)
            return;
        if (fails == 0)
            firstFail = id;
        fails = fails + 1;
    }
}
