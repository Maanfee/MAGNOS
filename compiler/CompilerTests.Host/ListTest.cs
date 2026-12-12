namespace M12.CompilerTests;
// Platform.CoreLib.List<T> (lib/Platform.CoreLib/List.cs) - M12's growable
// list, an ordinary generic class shared by the kernel and user programs.
// The same source runs on the host CLR (the oracle) and, compiled by M12AOT,
// in M12 (`test compiler`). Groups:
//   1xx  int: Add + growth (capacity 0, 4, 8, 16), indexer, Count
//   2xx  Insert / RemoveAt / RemoveRange / Clear, the order kept
//   3xx  reference items (GNode), long items, ToArray, Reverse
//   4xx  foreach (the struct enumerator), EnsureCapacity, Capacity
//   5xx  errors: a bad index, a bad range, a list changed during foreach
public static class ListTest
{
    private static int pass;

    public static int Run()
    {
        pass = 1;
        Grow();
        Edit();
        Items();
        Enumerate();
        Errors();
        return pass;
    }

    private static void Check(int id, int expected, int actual)
    {
        if (expected != actual)
        {
            pass = 0;
            CT.FailValues("ListTest", "eq", id, expected, actual);
        }
    }

    // the items, in order, as one number: a*1 + b*31 + ...
    private static int Sum(Platform.CoreLib.List<int> l)
    {
        int h = 0;
        int i = 0;
        while (i < l.Count)
        {
            h = h * 31 + l[i];
            i = i + 1;
        }
        return h;
    }

    // ------------------------------------------------------------ 1xx

    private static void Grow()
    {
        var l = new Platform.CoreLib.List<int>();
        Check(101, 0, l.Count);
        Check(102, 0, l.Capacity);
        l.Add(10);
        Check(103, 4, l.Capacity);
        l.Add(11);
        l.Add(12);
        l.Add(13);
        Check(104, 4, l.Capacity);
        l.Add(14);
        Check(105, 8, l.Capacity);
        int i = 15;
        while (i < 19)
        {
            l.Add(i);
            i = i + 1;
        }
        Check(106, 9, l.Count);
        Check(107, 16, l.Capacity);
        Check(108, 14, l[4]);
        l[4] = 99;
        Check(109, 99, l[4]);
        Check(110, 18, l[8]);
        var big = new Platform.CoreLib.List<int>(100);
        Check(111, 100, big.Capacity);
        Check(112, 0, big.Count);
    }

    // ------------------------------------------------------------ 2xx

    private static void Edit()
    {
        var l = new Platform.CoreLib.List<int>();
        l.Add(1);
        l.Add(2);
        l.Add(3);
        l.Insert(0, 0);                 // front
        l.Insert(2, 7);                 // middle
        l.Insert(5, 9);                 // end
        Check(201, 6, l.Count);
        Check(202, Hash(0, 1, 7, 2, 3, 9), Sum(l));
        l.RemoveAt(0);
        l.RemoveAt(4);                  // the last
        Check(203, Hash(1, 7, 2, 3), Sum(l));
        l.RemoveRange(1, 2);
        Check(204, Hash(1, 3), Sum(l));
        l.RemoveRange(0, 0);
        Check(205, 2, l.Count);
        int cap = l.Capacity;
        l.Clear();
        Check(206, 0, l.Count);
        Check(207, cap, l.Capacity);    // Clear keeps the array
        l.Add(5);
        Check(208, 5, l[0]);
    }

    private static int Hash(int a, int b, int c, int d, int e, int f)
    {
        return ((((a * 31 + b) * 31 + c) * 31 + d) * 31 + e) * 31 + f;
    }

    private static int Hash(int a, int b, int c, int d)
    {
        return ((a * 31 + b) * 31 + c) * 31 + d;
    }

    private static int Hash(int a, int b)
    {
        return a * 31 + b;
    }

    // ------------------------------------------------------------ 3xx

    private static void Items()
    {
        var nodes = new Platform.CoreLib.List<GNode>();
        int i = 0;
        while (i < 20)
        {
            nodes.Add(new GNode(i * 3));
            i = i + 1;
        }
        Check(301, 20, nodes.Count);
        Check(302, 57, nodes[19].V);
        nodes.RemoveAt(0);
        Check(303, 3, nodes[0].V);
        GNode[] a = nodes.ToArray();
        Check(304, 19, a.Length);
        Check(305, 57, a[18].V);
        nodes.Reverse();
        Check(306, 57, nodes[0].V);
        Check(307, 3, nodes[18].V);

        var longs = new Platform.CoreLib.List<long>();
        longs.Add(1L << 40);
        longs.Add(-5L);
        longs.Insert(1, 1L << 62);
        Check(308, 3, longs.Count);
        Check(309, 1, longs[1] == (1L << 62) ? 1 : 0);
        Check(310, 1, longs[0] == (1L << 40) && longs[2] == -5L ? 1 : 0);
    }

    // ------------------------------------------------------------ 4xx

    private static void Enumerate()
    {
        var l = new Platform.CoreLib.List<int>();
        int i = 1;
        while (i <= 10)
        {
            l.Add(i);
            i = i + 1;
        }
        int sum = 0;
        int n = 0;
        foreach (int x in l)
        {
            sum = sum + x;
            n = n + 1;
        }
        Check(401, 55, sum);
        Check(402, 10, n);
        var empty = new Platform.CoreLib.List<GNode>();
        n = 0;
        foreach (GNode g in empty)
            n = n + 1;
        Check(403, 0, n);
        Check(404, 32, l.EnsureCapacity(20));      // 16 doubles to 32
        Check(405, 32, l.EnsureCapacity(5));       // never shrinks
        l.Capacity = 10;
        Check(406, 10, l.Capacity);
        Check(407, 55, SumAll(l));
    }

    private static int SumAll(Platform.CoreLib.List<int> l)
    {
        int s = 0;
        foreach (int x in l)
            s = s + x;
        return s;
    }

    // ------------------------------------------------------------ 5xx

    private static void Errors()
    {
        var l = new Platform.CoreLib.List<int>();
        l.Add(1);
        int caught = 0;
        try
        {
            int v = l[1];
            Check(501, -1, v);
        }
        catch (ArgumentOutOfRangeException)
        {
            caught = caught + 1;
        }
        try
        {
            l.RemoveAt(-1);
        }
        catch (ArgumentOutOfRangeException)
        {
            caught = caught + 1;
        }
        try
        {
            l.Insert(3, 0);
        }
        catch (ArgumentOutOfRangeException)
        {
            caught = caught + 1;
        }
        try
        {
            l.RemoveRange(0, 2);
        }
        catch (ArgumentException)
        {
            caught = caught + 1;
        }
        try
        {
            l.Capacity = 0;                 // below Count
        }
        catch (ArgumentOutOfRangeException)
        {
            caught = caught + 1;
        }
        Check(502, 5, caught);
        l.Add(2);
        caught = 0;
        try
        {
            foreach (int x in l)
                l.Add(x);                   // changed during foreach
        }
        catch (InvalidOperationException)
        {
            caught = 1;
        }
        Check(503, 1, caught);
        Check(504, 3, l.Count);             // the one Add before the check
    }
}
