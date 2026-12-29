namespace M12.User;

/// <summary>test gcprecise: a struct with references between plain words.</summary>
public struct GcpPair
{
    public int X;
    public string S;
    public long Y;
    public int[] Arr;
}

/// <summary>test gcprecise: a local of 16 plain words (the stack part).</summary>
public struct GcpAddrs
{
    public long A0, A1, A2, A3, A4, A5, A6, A7, A8, A9, A10, A11, A12, A13, A14, A15;
}

/// <summary>test gcprecise: a base class with a reference among plain fields.</summary>
public class GcpBase
{
    public int A;
    public string Name;
    public long L;
}

/// <summary>test gcprecise: a node - inherited, own and struct-inline references.</summary>
public class GcpNode : GcpBase
{
    public int B;
    public GcpNode Next;
    public GcpPair Pair;
    public object Boxed;
    public int[] Ints;
    public string[] Strs;
    public GcpPair[] Pairs;
    public System.Func<int> Fn;
    public GcpCell<string> Cell;
    public byte Tail;
}

/// <summary>test gcprecise: a generic class (one instantiation per T).</summary>
public class GcpCell<T>
{
    public int Pad;
    public T Value;
}

/// <summary>
/// test gcprecise - the precise heap scan (docs/EN/GC.md §12): each block's
/// layout says which of its words may hold a reference.
///   1. strings whose addresses are kept only as numbers in an int[] and a
///      byte[] are freed (a conservative scan of those arrays kept them):
///      after a collection the same amount allocates again without growing
///      the heap, and one free run holds most of them;
///   2. a list of nodes rooted in a static keeps every reference intact
///      through collections and garbage - in a base class's field, between
///      plain fields, inside a struct field, in a boxed struct, an array of
///      references, an array of structs, a delegate's closure, a generic
///      class - while the plain words next to them stay unchanged;
///   3. the heap verifies;
///   4. the stack is read precisely in compiled frames (docs/EN/GC.md §15):
///      16 dead 4KB blocks whose addresses only a caller frame's local of
///      16 longs holds are freed; a block that frame references stays.
/// </summary>
public static class GcPrecise
{
    private const int Strings = 2000;
    private const int StringBlock = 88;      // "gcprecise string 1xxxxx padding": 12 + 32 characters, rounded up, + header
    private const int Nodes = 150;
    private static long[] numbers;           // phase 1: addresses as plain longs (step 4.7: 64-bit)
    private static byte[] bytes;             //          and as plain bytes
    private static GcpNode list;             // phase 2: the only root
    private static int fails;
    private static int firstFail;

    public static void Run()
    {
        fails = 0;
        firstFail = 0;

        // 1. dead strings referenced only by numbers: a collection gets
        // their bytes back (a conservative scan of numbers / bytes would
        // keep every one of them)
        numbers = new long[Strings];
        bytes = new byte[Strings * 8];
        Gc.Collect();
        int free0 = Gc.FreeBytes();
        int heap0 = Gc.HeapUsed();
        MakeNumberedStrings();
        Scrub(40);
        int made = Strings * StringBlock;
        Check(1, numbers[Strings - 1] != 0 && bytes[Strings * 8 - 4] != 0);
        Gc.Collect();
        int free1 = Gc.FreeBytes();
        int grew = Gc.HeapUsed() - heap0;      // a bigger heap is more free bytes too
        int kept = free0 + grew - free1;
        Check(2, kept < made / 4);
        MakeNumberedStrings();
        Scrub(40);
        Gc.Collect();
        int kept2 = free0 + (Gc.HeapUsed() - heap0) - Gc.FreeBytes();
        Check(3, kept2 < made / 4);
        numbers = null;
        bytes = null;

        // 2. live references in every shape
        list = null;
        int n = 0;
        while (n < Nodes)
        {
            GcpNode node = Build(n);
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

        // 4. the stack (docs/EN/GC.md §15): blocks whose addresses only a
        // caller frame's longs hold are freed; a block it references stays
        int stackKept = StackPart();
        Check(10, stackKept < StackBlocks * StackBlockBytes / 4);
        Check(11, stackFrames > 0);
        Check(12, Gc.Verify() == 0);

        if (fails == 0)
            TestVerdict.Pass($"gcprecise ({made / 1024}KB of strings held only as numbers in an int[] and a byte[] were freed ({kept} bytes still taken); {Nodes} nodes with references in base, struct, box, arrays, delegate and generic fields intact through collections; heap verifies; stack: 64KB held only by a caller frame's longs freed ({stackKept} bytes still taken), {stackFrames} frames read precisely)");
        else
            TestVerdict.Fail($"gcprecise: {fails} checks failed (first #{firstFail}); {kept} string bytes, {stackKept} stack bytes still taken; {stackFrames} frames read precisely");
    }

    private const int StackBlocks = 16;
    private const int StackBlockBytes = 4096;
    private static int stackFrames;

    // The dead blocks' addresses live only in addrs (16 longs: words the
    // frame map leaves out); live is a real reference in the same frame.
    // The collections run in a callee (CollectHere): this frame is then a
    // caller's, found by its return address.
    private static int StackPart()
    {
        GcpAddrs addrs = new GcpAddrs();
        int[] live = new int[] { 7, 8, 9 };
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
        Check(13, live.Length == 3 && live[0] == 7 && live[2] == 9);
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

    /// <summary>A string object's address.</summary>
    internal static unsafe long AddressOf(string s)
    {
        fixed (char* c = s)
            return (long)c - 12;             // descriptor, length (the whole address: the heap is above 128 GB)
    }

    // Strings of one length; their addresses go only into numbers / bytes.
    private static void MakeNumberedStrings()
    {
        int i = 0;
        while (i < Strings)
        {
            string s = $"gcprecise string {i + 100000} padding";
            long p = AddressOf(s);
            numbers[i] = p;
            int b = 0;
            while (b < 8)
            {
                bytes[i * 8 + b] = (byte)(p >> (8 * b));
                b = b + 1;
            }
            i = i + 1;
        }
    }

    private static GcpNode Build(int n)
    {
        GcpNode node = new GcpNode();
        node.A = n * 3 + 1;
        node.Name = $"name {n} of the list";
        node.L = 0x1800000000L + n;
        node.B = n * 5 + 2;
        node.Pair.X = n + 11;
        node.Pair.S = $"pair {n}";
        node.Pair.Y = n * 1000L;
        node.Pair.Arr = new int[] { n, n + 1, n + 2 };
        GcpPair boxed = new GcpPair();
        boxed.X = n + 22;
        boxed.S = $"boxed {n}";
        boxed.Arr = new int[] { n * 2 };
        node.Boxed = boxed;
        node.Ints = new int[] { n, n * n };
        node.Strs = new string[3];
        node.Strs[0] = $"s0 {n}";
        node.Strs[2] = $"s2 {n}";
        node.Pairs = new GcpPair[2];
        node.Pairs[1].X = n + 33;
        node.Pairs[1].S = $"arr pair {n}";
        node.Pairs[1].Arr = new int[] { n + 44 };
        string captured = $"closure {n}";
        node.Fn = () => Sum(captured);
        node.Cell = new GcpCell<string>();
        node.Cell.Pad = n + 55;
        node.Cell.Value = $"cell {n}";
        node.Tail = (byte)(n & 0x7F);
        return node;
    }

    // Number of list nodes whose every field still holds what Build put there.
    private static int CheckList()
    {
        int good = 0;
        GcpNode node = list;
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

    private static bool NodeOk(GcpNode node, int n)
    {
        if (node.A != n * 3 + 1 || node.L != 0x1800000000L + n || node.B != n * 5 + 2 || node.Tail != (byte)(n & 0x7F))
            return false;
        if (Sum(node.Name) != Sum($"name {n} of the list"))
            return false;
        if (node.Pair.X != n + 11 || node.Pair.Y != n * 1000L || Sum(node.Pair.S) != Sum($"pair {n}"))
            return false;
        if (node.Pair.Arr == null || node.Pair.Arr.Length != 3 || node.Pair.Arr[2] != n + 2)
            return false;
        GcpPair boxed = (GcpPair)node.Boxed;
        if (boxed.X != n + 22 || Sum(boxed.S) != Sum($"boxed {n}") || boxed.Arr[0] != n * 2)
            return false;
        if (node.Ints[1] != n * n || node.Strs[1] != null)
            return false;
        if (Sum(node.Strs[0]) != Sum($"s0 {n}") || Sum(node.Strs[2]) != Sum($"s2 {n}"))
            return false;
        if (node.Pairs[1].X != n + 33 || Sum(node.Pairs[1].S) != Sum($"arr pair {n}") || node.Pairs[1].Arr[0] != n + 44)
            return false;
        if (node.Fn() != Sum($"closure {n}"))
            return false;
        if (node.Cell.Pad != n + 55 || Sum(node.Cell.Value) != Sum($"cell {n}"))
            return false;
        return true;
    }

    // Garbage of every kind the list holds, enough for several collections.
    private static void Churn()
    {
        int i = 0;
        while (i < 400)
        {
            GcpNode g = Build(i + 7000);
            int[] big = new int[2000];
            if (g == null || big == null)
                Check(8, false);
            i = i + 1;
        }
    }

    // A string's characters, weighted by position (0 for null).
    private static int Sum(string s)
    {
        if (s == null)
            return 0;
        int sum = 0;
        for (int k = 0; k < s.Length; k++)
            sum = sum + s[k] * (k + 1);
        return sum;
    }

    // Deep calls with zeroed locals: no stale copy of a string's address
    // stays in the dead frames below the caller (the stack is still
    // scanned conservatively).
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
