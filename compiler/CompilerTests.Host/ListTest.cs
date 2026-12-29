namespace M12.CompilerTests;
// List<T> - corlib's, compiled by M12AOT as lib/M12.CoreLib/List.cs (the
// instantiator maps it; on the CLR the real one: the oracle) - M12's growable
// list, an ordinary generic class shared by the kernel and user programs.
// The same source runs on the host CLR (the oracle) and, compiled by M12AOT,
// in M12 (`test compiler`). Groups:
//   1xx  int: Add + growth (capacity 0, 4, 8, 16), indexer, Count
//   2xx  Insert / RemoveAt / RemoveRange / Clear, the order kept
//   3xx  reference items (GNode), long items, ToArray, Reverse
//   4xx  foreach (the struct enumerator), EnsureCapacity, Capacity
//   5xx  errors: a bad index, a bad range, a list changed during foreach
//   6xx  corlib List<T> (M12.CoreLib.List mapped by the instantiator):
//        Contains / IndexOf / Remove (int, string by text, a class by
//        reference, an Equals override), CopyTo, the list as IList<T> /
//        ICollection<T> / IReadOnlyList<T> / IEnumerable<T>, its struct
//        enumerator as IEnumerator<T>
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
        Corlib();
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
    private static int Sum(List<int> l)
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
        var l = new List<int>();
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
        var big = new List<int>(100);
        Check(111, 100, big.Capacity);
        Check(112, 0, big.Count);
    }

    // ------------------------------------------------------------ 2xx

    private static void Edit()
    {
        var l = new List<int>();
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
        var nodes = new List<GNode>();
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

        var longs = new List<long>();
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
        var l = new List<int>();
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
        var empty = new List<GNode>();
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

    private static int SumAll(List<int> l)
    {
        int s = 0;
        foreach (int x in l)
            s = s + x;
        return s;
    }

    // ------------------------------------------------------------ 5xx

    private static void Errors()
    {
        var l = new List<int>();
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

    // ------------------------------------------------------------ 6xx

    private static int SumOf(IEnumerable<int> seq)
    {
        int h = 0;
        foreach (int x in seq)
            h = h * 31 + x;
        return h;
    }

    private static int Total(IReadOnlyList<int> r)
    {
        int h = 0;
        for (int i = 0; i < r.Count; i++)
            h = h * 31 + r[i];
        return h;
    }

    private static void Corlib()
    {
        var l = new List<int>();
        l.Add(5);
        l.Add(7);
        l.Add(5);
        l.Add(9);
        Check(601, 0, l.IndexOf(5));
        Check(602, 3, l.IndexOf(9));
        Check(603, -1, l.IndexOf(8));
        Check(604, 1, l.Contains(7) ? 1 : 0);
        Check(605, 0, l.Contains(6) ? 1 : 0);
        Check(606, 1, l.Remove(5) ? 1 : 0);           // the first 5 only
        Check(607, 3, l.Count);
        Check(608, (7 * 31 + 5) * 31 + 9, Sum(l));
        Check(609, 0, l.Remove(42) ? 1 : 0);

        var s = new List<string>();
        s.Add("alpha");
        s.Add("beta");
        s.Add(null!);
        string b = "be";
        b = b + "ta";                                 // another string, the same text
        Check(610, 1, s.IndexOf(b));
        Check(611, 2, s.IndexOf(null!));
        Check(612, 1, s.Contains("alpha") ? 1 : 0);
        Check(613, 0, s.Contains("alph") ? 1 : 0);
        Check(614, 1, s.Remove("beta") ? 1 : 0);
        Check(615, 2, s.Count);

        var nodes = new List<GNode>();
        var n1 = new GNode(1);
        nodes.Add(n1);
        nodes.Add(new GNode(2));
        Check(616, 0, nodes.IndexOf(n1));
        Check(617, -1, nodes.IndexOf(new GNode(1)));  // no Equals override: by reference
        var keys = new List<LKey>();
        keys.Add(new LKey(10));
        keys.Add(new LKey(20));
        Check(618, 1, keys.IndexOf(new LKey(20)));    // its Equals override

        int[] arr = new int[5];
        l.CopyTo(arr, 1);
        Check(619, (((0 * 31 + 7) * 31 + 5) * 31 + 9) * 31 + 0, ((((arr[0] * 31 + arr[1]) * 31 + arr[2]) * 31 + arr[3]) * 31 + arr[4]));
        int caught = 0;
        try
        {
            l.CopyTo(arr, 3);                         // 3 items do not fit in 2
        }
        catch (ArgumentException)
        {
            caught = 1;
        }
        Check(620, 1, caught);

        IList<int> il = l;
        il.Add(11);
        il.Insert(0, 3);
        Check(621, 5, il.Count);
        Check(622, 3, il[0]);
        Check(623, 2, il.IndexOf(5));
        il[0] = 4;
        Check(624, 4, l[0]);
        ICollection<int> ic = l;
        Check(625, 0, ic.IsReadOnly ? 1 : 0);
        Check(626, 1, ic.Remove(11) ? 1 : 0);
        Check(627, 1, ic.Contains(9) ? 1 : 0);
        Check(628, Sum(l), SumOf(l));                 // foreach through IEnumerable<int>
        Check(629, Sum(l), Total(l));                 // IReadOnlyList<int>
        IEnumerator<int> e = l.GetEnumerator();       // the struct, boxed
        int k = 0;
        while (e.MoveNext())
            k = k * 31 + e.Current;
        e.Dispose();
        Check(630, Sum(l), k);
    }
}

public sealed class LKey
{
    public readonly int K;

    public LKey(int k)
    {
        K = k;
    }

    public override bool Equals(object? o)
    {
        return o is LKey other && other.K == K;
    }

    public override int GetHashCode()
    {
        return K;
    }
}
