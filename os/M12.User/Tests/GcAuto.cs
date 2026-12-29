namespace M12.User;

/// <summary>test gcauto: a node of the live set (a payload and its checksum).</summary>
public class GcAutoNode
{
    public int Id;
    public int Sum;
    public int[] Data;
    public GcAutoNode Next;
}

/// <summary>
/// test gcauto - the collector of an ordinary C# program (docs/EN/GC.md): no
/// Gc.Init / Gc.RegisterStaticRoots here, the runtime turns it on and
/// finds the roots itself (data, bss, the sbrk heap, the stack), and the
/// heap grows past its first 1MB piece.
///   1. garbage: ~5MB of dropped int[] through the heap - every `new`
///      succeeds and the heap does not grow past 2MB (collections reclaim)
///   2. a live set of ~3MB reachable only from a static field, built while
///      garbage keeps flowing: the heap grows (it holds more than its first
///      piece), every node's contents stay intact
///   3. a string reachable only through Heap.Alloc (sbrk) memory survives
///      the collections of phase 2 (its bytes unchanged)
///   4. one 16MB array (bigger than the heap's step): the heap grows by it
///      Dropped, it is collected although it is the heap's last block (its end
///      is the bump pointer): the full heap collects, one more takes its place
///      and the heap does not grow (check 15); then by Gc.Collect too (14)
///   5. the heap verifies (Gc.Verify: block walk, bitmap, free list)
/// </summary>
public static class GcAuto
{
    private const int GarbageArrays = 20000;
    private const int LiveNodes = 3000;
    private const int PayloadInts = 256;
    private static GcAutoNode live;          // the only root of phase 2's set
    private static int fails;
    private static int firstFail;

    public static void Run()
    {
        fails = 0;
        firstFail = 0;

        // 1. garbage only
        int i = 0;
        int nulls = 0;
        while (i < GarbageArrays)
        {
            int[] g = new int[64];
            if (g == null)
                nulls = nulls + 1;
            else
            {
                g[0] = i;
                g[63] = i;
            }
            i = i + 1;
        }
        Check(1, nulls == 0);
        int afterGarbage = Gc.HeapUsed();
        Check(2, afterGarbage > 0 && afterGarbage <= 2 * 1024 * 1024);

        // 3 (set up first): a string only Heap.Alloc memory points at
        nint hidden = Heap.Alloc(64);
        long masked = HideString(hidden);
        int[] snap = new int[8];
        Snapshot(masked, snap);
        Scrub(40);                        // overwrite the dead frames that saw it
        int k = 0;

        // 2. a live set rooted in a static, with garbage in between
        live = null;
        int n = 0;
        while (n < LiveNodes)
        {
            GcAutoNode node = new GcAutoNode();
            int[] data = new int[PayloadInts];
            if (node == null || data == null)
            {
                Check(3, false);
                break;
            }
            node.Id = n;
            node.Data = data;
            int s = 0;
            int j = 0;
            while (j < PayloadInts)
            {
                data[j] = n * 7 + j;
                s = s + data[j];
                j = j + 1;
            }
            node.Sum = s;
            node.Next = live;
            live = node;
            int[] junk = new int[100];    // garbage: collections run meanwhile
            if (junk == null)
                Check(4, false);
            n = n + 1;
        }
        Check(5, VerifyLive() == LiveNodes);
        int grown = Gc.HeapUsed();
        Check(6, grown > 3 * 1024 * 1024);

        // 3. the hidden string is still there, byte for byte
        long p = HmReadLong(hidden);
        Check(7, p == (masked ^ HideMask));
        k = 0;
        while (k < 8)
        {
            if (Sys.UserProbeRead((nint)(p + k * 4)) != snap[k])
                Check(8, false);
            k = k + 1;
        }

        // 4. one array bigger than the heap's step
        int sum = BigArray(1);
        Check(9, sum != 0);
        Check(10, sum == 3);
        int withBig = Gc.HeapUsed();
        Check(11, withBig > grown + 16 * 1024 * 1024 - 4096);
        BigArray(0);
        Check(16, BigArray(2) == 4);
        int again = Gc.HeapUsed();
        Check(15, again == withBig);
        BigArray(0);
        Gc.Collect();
        int largest = Gc.LargestFree();
        Check(14, largest >= 16 * 1024 * 1024);

        // the live set again after all that, then the heap's own checks
        Check(12, VerifyLive() == LiveNodes);
        Check(13, Gc.Verify() == 0);
        Heap.Free(hidden);

        if (fails == 0)
            TestVerdict.Pass("gcauto (collector on without Gc.Init: 5MB of garbage in a heap that stayed {0}KB; a 3MB live set rooted in a static, intact, heap grew to {1}KB; a string held only in sbrk memory survived; a 16MB array grew it to {2}KB; heap verifies)",
                afterGarbage / 1024, grown / 1024, withBig / 1024);
        else
        {
            Console.WriteLine("gcauto: 16 MB dropped: largest free {0}, heap used {1} -> {2}", largest, withBig, again);
            TestVerdict.Fail("gcauto: {0} checks failed (first #{1}); heap used {2} bytes", fails, firstFail, Gc.HeapUsed());
        }
    }

    // a 16MB array only this frame sees: first + last element, 0 = no memory.
    // first = 0: no array, only null in the frame's slot for it - a local is
    // not zeroed when a method starts, and the next call's stack scan would
    // find the last call's array there.
    private static int BigArray(int first)
    {
        int[] a = first == 0 ? null : new int[4 * 1024 * 1024];
        if (a == null)
            return 0;
        int i = 0;
        while (i < a.Length)
        {
            a[i] = 0;
            i = i + 4096;
        }
        a[0] = first;
        a[a.Length - 1] = 2;
        return a[0] + a[a.Length - 1];
    }

    // A fresh string whose address goes only into Heap.Alloc memory at slot;
    // the caller gets it masked, so no stack slot of its own holds it.
    // (64-bit plan step 4.7: an address is a whole qword; the mask flips its
    // upper half too, so the masked value is no address in the heap)
    private const long HideMask = 0x5A5A5A5A5A5A5A58L;

    private static unsafe long HmReadLong(nint at) { return *(long*)at; }

    private static unsafe long HideString(nint slot)
    {
        long t = Sys.Uptime();
        string s = $"gcauto hidden root {t} {t * 3} {t * 7} end";
        long p = GcPrecise.AddressOf(s);
        *(long*)slot = p;
        return p ^ HideMask;
    }

    // The string's first 32 bytes; the unmasked address lives only in this
    // frame (gone before the collections that must keep the string).
    private static void Snapshot(long masked, int[] snap)
    {
        long p = masked ^ HideMask;
        int k = 0;
        while (k < 8)
        {
            snap[k] = Sys.UserProbeRead((nint)(p + k * 4));
            k = k + 1;
        }
    }

    // Deep calls with zeroed locals: the stack below the caller holds no
    // stale copy of the hidden address (the stack scan would keep the
    // string alive and the sbrk scan would go untested).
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

    // Nodes in the static list whose contents still match their checksum.
    private static int VerifyLive()
    {
        int good = 0;
        GcAutoNode node = live;
        while (node != null)
        {
            int s = 0;
            int j = 0;
            int[] data = node.Data;
            if (data != null && data.Length == PayloadInts)
            {
                while (j < PayloadInts)
                {
                    s = s + data[j];
                    j = j + 1;
                }
                if (s == node.Sum && data[0] == node.Id * 7)
                    good = good + 1;
            }
            node = node.Next;
        }
        return good;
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
