namespace M12.User;

/// <summary>test gcstress: a node of the object graphs the stress builds.</summary>
public class GcNode
{
    public int Id;
    public int Check;
    public GcNode Next;
    public GcNode Left;
    public GcNode Right;
    public int[] Data;
    public long[] Longs;
}

/// <summary>test gcstress: objects passed as constructor arguments.</summary>
public class GcPair
{
    public GcNode A;
    public GcNode B;
    public int Tag;

    public GcPair(GcNode a, GcNode b, int tag)
    {
        A = a;
        B = b;
        Tag = tag;
    }
}

/// <summary>
/// test gcstress - the userland GC under load. This process first turns its
/// collector on (Gc.Init + Gc.RegisterStaticRoots: no user program did,
/// so a user heap never reclaimed anything). Then Allocations successful
/// `new`s through the 64KB user heap - many collections - in blocks of
/// Block allocations alternating LIVE (results replace payloads in a
/// persistent live set, so the old ones become garbage) and DEAD (results
/// are checked and dropped), mixing: single nodes with int[]/long[]
/// payloads, nested allocation in recursive method calls (trees whose
/// partial subtrees are reachable only from stack frames while a
/// collection runs), linked chains and rings (cycles), and objects built
/// from allocations passed as constructor arguments.
/// Checked: every allocation succeeds (null = OOM), every fresh object and
/// array is all-zero (a reused heap block must not leak old contents),
/// every live object's contents stay intact (checksums over fields and
/// array elements, re-verified every VerifyEvery allocations), and the
/// heap itself stays consistent (Gc.Verify: block walk, alloc bitmap, free
/// list). Finally the live set is dropped, a collection must hand back
/// enough contiguous space for an 8KB array, and the heap still verifies.
/// </summary>
public static class GcStress
{
    private const int Allocations = 100000;
    private const int Block = 1000;
    private const int VerifyEvery = 2500;
    private const int Holders = 12;
    private static GcNode liveHead;   // Holders holder nodes; holder.Left = payload
    private static GcPair livePair;
    private static int allocs;
    private static int nulls;
    private static int nextId;
    private static int seed;
    private static int badCount;
    private static int firstBad;
    private static int heapBad;
    private static int verifies;
    private static long bytesRequested;

    public static void Run()
    {
        Gc.Init();
        Gc.RegisterStaticRoots();
        allocs = 0;
        nulls = 0;
        nextId = 1;
        badCount = 0;
        firstBad = 0;
        heapBad = 0;
        verifies = 0;
        bytesRequested = 0;
        seed = (int)Sys.Uptime() | 1;

        // Declared here (not in the loops) so they can be cleared before the
        // final collection: the GC is conservative, and a stale local that
        // still points at the last holder keeps the whole live set alive.
        GcNode holder = null;
        GcNode made = null;
        int h = 0;
        while (h < Holders)
        {
            holder = NewNode();
            if (holder == null)
                break;
            holder.Next = liveHead;
            liveHead = holder;
            h = h + 1;
        }

        int lastVerify = 0;
        while (allocs < Allocations && nulls == 0)
        {
            int live = 0;
            if ((allocs / Block) % 2 == 0)
                live = 1;
            int op = Rand(5);
            made = null;
            if (op == 0)
                made = NewNode();
            else if (op == 1)
                made = MakeTree(1 + Rand(3));
            else if (op == 2)
                made = MakeChain(1 + Rand(8), Rand(2));
            else if (op == 3)
                made = MakePairHolder();
            else
                made = MakeWide();
            if (made != null)
            {
                CheckGraph(made, 64, 100);        // intact right after construction
                if (live != 0)
                    SetPayload(Rand(Holders), made);
            }
            if (allocs - lastVerify >= VerifyEvery)
            {
                VerifyAll();
                lastVerify = allocs;
            }
        }
        VerifyAll();
        int used = Gc.HeapUsed();

        // Drop everything; a collection must give the space back.
        liveHead = null;
        livePair = null;
        holder = null;
        made = null;
        Gc.Collect();
        if (Gc.Verify() != 0)
            heapBad = heapBad + 1;
        int largest = Gc.LargestFree();
        // A conservative GC may legitimately keep a few blocks alive through
        // stale stack words, so demand 8KB contiguous (without coalescing the
        // largest free block after this was 136 bytes) and report the real size.
        int[] big = new int[2000];                // 8KB contiguous
        int bigOk = 0;
        if (big != null)
        {
            bigOk = 1;
            int i = 0;
            while (i < big.Length)
            {
                if (big[i] != 0)
                    Bad(40);
                i = i + 1;
            }
        }
        if (Gc.Verify() != 0)
            heapBad = heapBad + 1;

        if (nulls == 0 && badCount == 0 && heapBad == 0 && bigOk != 0 && allocs >= Allocations)
        {
            Console.Write(" gcstress (");
            Console.Write(allocs);
            Console.Write(" allocations, ");
            Console.Write((int)(bytesRequested / 1024));
            Console.Write("KB requested through a 64KB heap; live/dead blocks; nested calls, trees, chains, rings, ctor args, int[]/long[]; ");
            Console.Write(verifies);
            Console.Write(" full content + heap checks, all clean; bump high-water ");
            Console.Write(used);
            Console.Write(" bytes; after dropping everything largest free block ");
            Console.Write(largest);
            Console.WriteLine(" bytes, 8KB array ok)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" gcstress: allocs=");
            Console.Write(allocs);
            Console.Write(" nulls(OOM)=");
            Console.Write(nulls);
            Console.Write(" contentBad=");
            Console.Write(badCount);
            Console.Write(" firstBad=");
            Console.Write(firstBad);
            Console.Write(" heapVerifyBad=");
            Console.Write(heapBad);
            Console.Write(" big8KB=");
            Console.Write(bigOk);
            Console.Write(" largestFree=");
            Console.Write(largest);
            Console.Write(" heapUsed=");
            Console.Write(used);
            Console.WriteLine("\n  (firstBad: 1 fresh object not zero, 2 fresh array not zero, 3 array length, 10 checksum,");
            Console.WriteLine("   11 int[] payload, 12 long[] payload, 13 tree shape, 14 chain, 20 pair, 40 big (8KB) array not zero)");
            TestVerdict.Fail();
        }
    }

    // ---------- allocation helpers (each counts its own `new`s) ----------

    private static GcNode NewNode()
    {
        GcNode n = new GcNode();
        if (n == null)
        {
            nulls = nulls + 1;
            return null;
        }
        allocs = allocs + 1;
        bytesRequested = bytesRequested + 64;
        if (n.Id != 0 || n.Check != 0 || n.Next != null || n.Left != null || n.Right != null
            || n.Data != null || n.Longs != null)
            Bad(1);                               // a reused block leaked old contents
        int id = nextId;
        nextId = nextId + 1;
        n.Id = id;
        n.Check = Hash(id);
        int len = 1 + (id % 13);
        int[] d = new int[len];
        if (d == null)
        {
            nulls = nulls + 1;
            return null;                          // OOM, reported as such - not as a bad node
        }
        allocs = allocs + 1;
        bytesRequested = bytesRequested + 8 + len * 4;
        if (d.Length != len)
            Bad(3);
        int j = 0;
        while (j < len)
        {
            if (d[j] != 0)
                Bad(2);
            d[j] = id * 31 + j;
            j = j + 1;
        }
        n.Data = d;
        if (id % 3 == 0)
        {
            int ll = 1 + (id % 5);
            long[] l = new long[ll];
            if (l == null)
            {
                nulls = nulls + 1;
                return null;
            }
            allocs = allocs + 1;
            bytesRequested = bytesRequested + 8 + ll * 8;
            j = 0;
            while (j < ll)
            {
                if (l[j] != 0)
                    Bad(2);
                l[j] = ((long)id << 32) | (long)(j + 7);
                j = j + 1;
            }
            n.Longs = l;
        }
        return n;
    }

    // Nested allocation through recursion: while one subtree is built, the
    // other and the parent are reachable only from this call chain's stack.
    private static GcNode MakeTree(int depth)
    {
        GcNode n = NewNode();
        if (n == null || depth == 0)
            return n;
        n.Left = MakeTree(depth - 1);
        n.Right = MakeTree(depth - 1);
        return n;
    }

    // A linked chain; ring = 1 closes it into a cycle.
    private static GcNode MakeChain(int len, int ring)
    {
        GcNode head = NewNode();
        if (head == null)
            return null;
        GcNode tail = head;
        int i = 1;
        while (i < len)
        {
            GcNode n = NewNode();
            if (n == null)
                return head;
            tail.Next = n;
            tail = n;
            i = i + 1;
        }
        if (ring != 0)
            tail.Next = head;
        return head;
    }

    // Objects allocated in method calls and passed straight into a
    // constructor (the ctor args must survive the allocation of the pair).
    private static GcNode MakePairHolder()
    {
        int tag = nextId;
        GcPair p = new GcPair(NewNode(), MakeTree(1), tag);
        if (p == null)
        {
            nulls = nulls + 1;
            return null;
        }
        allocs = allocs + 1;
        bytesRequested = bytesRequested + 32;
        CheckPair(p, tag);
        livePair = p;                             // also reachable from a static root
        GcNode holder = NewNode();
        if (holder == null)
            return null;
        holder.Left = p.A;
        holder.Right = p.B;
        return holder;
    }

    // A wide node: many children hung off Left/Right chains.
    private static GcNode MakeWide()
    {
        GcNode root = NewNode();
        if (root == null)
            return null;
        root.Left = MakeChain(1 + Rand(6), 0);
        root.Right = MakeChain(1 + Rand(6), Rand(2));
        return root;
    }

    private static void SetPayload(int slot, GcNode payload)
    {
        GcNode h = liveHead;
        int i = 0;
        while (h != null && i < slot)
        {
            h = h.Next;
            i = i + 1;
        }
        if (h != null)
            h.Left = payload;                     // the previous payload becomes garbage
    }

    // ---------- verification ----------

    private static void VerifyAll()
    {
        verifies = verifies + 1;
        GcNode h = liveHead;
        int i = 0;
        while (h != null && i < Holders)
        {
            CheckNode(h, 14);
            if (h.Left != null)
                CheckGraph(h.Left, 64, 14);
            h = h.Next;
            i = i + 1;
        }
        if (livePair != null)
            CheckPair(livePair, livePair.Tag);
        if (Gc.Verify() != 0)
            heapBad = heapBad + 1;
    }

    private static void CheckPair(GcPair p, int tag)
    {
        if (p.Tag != tag || p.A == null || p.B == null)
        {
            Bad(20);
            return;
        }
        CheckNode(p.A, 20);
        CheckGraph(p.B, 8, 20);
    }

    // Visits up to budget nodes through Left/Right/Next (rings are fine:
    // the budget bounds the walk) and checks each one's contents.
    private static int CheckGraph(GcNode n, int budget, int code)
    {
        if (n == null || budget <= 0)
            return budget;
        CheckNode(n, code);
        budget = budget - 1;
        budget = CheckGraph(n.Left, budget, code);
        budget = CheckGraph(n.Right, budget, code);
        budget = CheckGraph(n.Next, budget, code);
        return budget;
    }

    private static void CheckNode(GcNode n, int code)
    {
        int id = n.Id;
        if (id <= 0 || n.Check != Hash(id))
        {
            Bad(10);
            return;
        }
        int[] d = n.Data;
        if (d == null || d.Length != 1 + (id % 13))
            Bad(11);
        else
        {
            int j = 0;
            while (j < d.Length)
            {
                if (d[j] != id * 31 + j)
                    Bad(11);
                j = j + 1;
            }
        }
        if (id % 3 == 0)
        {
            long[] l = n.Longs;
            if (l == null || l.Length != 1 + (id % 5))
                Bad(12);
            else
            {
                int j = 0;
                while (j < l.Length)
                {
                    if (l[j] != (((long)id << 32) | (long)(j + 7)))
                        Bad(12);
                    j = j + 1;
                }
            }
        }
        else if (n.Longs != null)
            Bad(12);
    }

    private static void Bad(int code)
    {
        if (firstBad == 0)
            firstBad = code;
        badCount = badCount + 1;
    }

    private static int Hash(int id)
    {
        return (id * 73244475) ^ 0x5BD1E995;
    }

    private static int Rand(int bound)
    {
        seed = seed * 1103515245 + 12345;
        return ((seed >> 16) & 0x7FFF) % bound;
    }

}
