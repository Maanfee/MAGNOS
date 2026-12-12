namespace M12.CompilerTests;
// Platform.CoreLib.IntMap<T> (lib/Platform.CoreLib/IntMap.cs) - M12's
// int-keyed map, the kernel's Pid -> process index. The same source runs on
// the host CLR (the oracle) and, compiled by M12AOT, in M12 (`test compiler`).
// Groups:
//   1xx  int values: Set / Get / ContainsKey / Count, replace, missing keys
//   2xx  growth: 5000 keys (rebuilds), all found, negative and zero keys
//   3xx  Remove: tombstones, re-adding, churn of add / remove keeps Count
//   4xx  reference values (GNode): null for a missing key, Clear
//   5xx  errors: a negative capacity
public static class IntMapTest
{
    private static int pass;

    public static int Run()
    {
        pass = 1;
        Basics();
        Growth();
        Removal();
        References();
        Errors();
        return pass;
    }

    private static void Check(int id, int expected, int actual)
    {
        if (expected != actual)
        {
            pass = 0;
            CT.FailValues("IntMapTest", "eq", id, expected, actual);
        }
    }

    private static int B(bool v)
    {
        if (v)
            return 1;
        return 0;
    }

    private static void Basics()
    {
        Platform.CoreLib.IntMap<int> m = new Platform.CoreLib.IntMap<int>();
        Check(100, 0, m.Count);
        Check(101, 0, m.Get(7));                          // missing: default
        Check(102, 0, B(m.ContainsKey(7)));
        m.Set(7, 70);
        m.Set(1, 10);
        m.Set(32768, 99);
        Check(103, 3, m.Count);
        Check(104, 70, m.Get(7));
        Check(105, 10, m.Get(1));
        Check(106, 99, m.Get(32768));
        Check(107, 1, B(m.ContainsKey(32768)));
        m.Set(7, 71);                                     // replace: no new key
        Check(108, 3, m.Count);
        Check(109, 71, m.Get(7));
        Check(110, 0, m.Get(8));
    }

    private static void Growth()
    {
        Platform.CoreLib.IntMap<int> m = new Platform.CoreLib.IntMap<int>(4);
        int i = 0;
        while (i < 5000)
        {
            m.Set(i * 7 + 1, i);
            i = i + 1;
        }
        Check(200, 5000, m.Count);
        int found = 0;
        i = 0;
        while (i < 5000)
        {
            if (m.ContainsKey(i * 7 + 1) && m.Get(i * 7 + 1) == i)
                found = found + 1;
            i = i + 1;
        }
        Check(201, 5000, found);
        Check(202, 0, B(m.ContainsKey(2)));               // between the keys
        m.Set(0, 5);
        m.Set(-3, 6);
        m.Set(int.MinValue, 7);
        Check(203, 5, m.Get(0));
        Check(204, 6, m.Get(-3));
        Check(205, 7, m.Get(int.MinValue));
        Check(206, 5003, m.Count);
    }

    private static void Removal()
    {
        Platform.CoreLib.IntMap<int> m = new Platform.CoreLib.IntMap<int>();
        int i = 0;
        while (i < 100)
        {
            m.Set(i, i + 1000);
            i = i + 1;
        }
        Check(300, 1, B(m.Remove(50)));
        Check(301, 0, B(m.Remove(50)));                   // already gone
        Check(302, 0, B(m.ContainsKey(50)));
        Check(303, 99, m.Count);
        Check(304, 1051, m.Get(51));                      // past the tombstone
        m.Set(50, 7);
        Check(305, 7, m.Get(50));
        Check(306, 100, m.Count);
        // churn: keys come and go far more often than the table is large
        int round = 0;
        while (round < 2000)
        {
            m.Set(1000 + round, round);
            m.Remove(1000 + round - 1);
            round = round + 1;
        }
        Check(307, 101, m.Count);
        Check(308, 1999, m.Get(2999));
        Check(309, 0, B(m.ContainsKey(2998)));
        Check(310, 1099, m.Get(99));                      // the old keys survive the rebuilds
    }

    private static void References()
    {
        Platform.CoreLib.IntMap<GNode> m = new Platform.CoreLib.IntMap<GNode>();
        GNode a = new GNode(11);
        GNode b = new GNode(22);
        m.Set(1, a);
        m.Set(2, b);
        Check(400, 1, B(m.Get(1) == a));
        Check(401, 22, m.Get(2).V);
        Check(402, 1, B(m.Get(3) == null));
        m.Clear();
        Check(403, 0, m.Count);
        Check(404, 1, B(m.Get(1) == null));
        m.Set(1, b);
        Check(405, 22, m.Get(1).V);
    }

    private static void Errors()
    {
        int threw = 0;
        try
        {
            Platform.CoreLib.IntMap<int> m = new Platform.CoreLib.IntMap<int>(-1);
            Check(500, 0, m.Count);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = 1;
        }
        Check(501, 1, threw);
    }
}
