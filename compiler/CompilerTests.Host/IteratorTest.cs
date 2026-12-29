using System.Collections;
using System.Collections.Generic;

namespace M12.CompilerTests;

// Iterators (`yield return`): Roslyn turns each one into a state-machine
// class implementing IEnumerable<T> / IEnumerator<T> / IDisposable, with a
// fault handler around MoveNext and a <>m__Finally method per `finally`.
// M12AOT compiles those classes like any other code - the generic
// interfaces through the instantiator (GenericInstantiator.cs) and per
// instantiation interface slots (docs/EN/CompilerFeatures.md). Groups:
//   1xx  foreach over iterators (static / instance / generic / nested)
//   2xx  try/finally inside iterators: full run, early break (Dispose),
//        nested finally blocks, exceptions out of the iterator body
//   3xx  the enumerator protocol by hand: MoveNext / Current / Dispose /
//        Reset / GetEnumerator twice, IEnumerator<T> iterators
//   4xx  a class's own member next to an explicit interface member of the
//        same name (`public int Current` + `object IEnumerator.Current`):
//        separate slots, reached through the class, IEnumerator<int> and
//        IEnumerator; a struct through `constrained.`; local interfaces;
//        an interface method implemented by a base class (overridden,
//        explicit, sealed)
// Shared compiler-correctness suite: the host CLR is the oracle.

public sealed class ItErr : System.Exception
{
}

public sealed class ItBag
{
    private readonly int[] _data;
    public int Scale;

    public ItBag(int[] data, int scale)
    {
        _data = data;
        Scale = scale;
    }

    public IEnumerable<int> Items()
    {
        foreach (int x in _data)
            yield return x * Scale;
    }
}

public sealed class ItTree<T>
{
    private readonly T[] _vals;

    public ItTree(T a, T b, T c)
    {
        _vals = new T[] { a, b, c };
    }

    public IEnumerable<T> Reverse()
    {
        for (int i = _vals.Length - 1; i >= 0; i--)
            yield return _vals[i];
    }
}

// Both a `public int Current` (the implicit IEnumerator<int>.Current: a
// sealed virtual) and an explicit `object IEnumerator.Current` - with a
// different value, so a call that reaches the wrong body is seen.
public sealed class ItDual : IEnumerator<int>
{
    private int _i;
    private readonly int _n;
    public int Disposed;

    public ItDual(int n)
    {
        _n = n;
    }

    public int Current => _i * 7;

    object IEnumerator.Current => -_i;

    public bool MoveNext()
    {
        if (_i >= _n)
            return false;
        _i++;
        return true;
    }

    public void Reset()
    {
        _i = 0;
    }

    public void Dispose()
    {
        Disposed++;
    }
}

public struct ItDualS : IEnumerator<int>
{
    private int _i;

    public int Current => _i * 3;

    object IEnumerator.Current => -_i - 1000;

    public bool MoveNext()
    {
        _i++;
        return true;
    }

    public void Reset()
    {
        _i = 0;
    }

    public void Dispose()
    {
    }
}

public interface IItTyped
{
    int Value { get; }
}

public interface IItBoxed
{
    object Value { get; }
}

public sealed class ItBoth : IItTyped, IItBoxed
{
    public int Value => 42;

    object IItBoxed.Value => -42;
}

public class ItDispBase : System.IDisposable
{
    public int Log;

    public virtual void Dispose()
    {
        Log += 1;
    }
}

public sealed class ItDispDerived : ItDispBase
{
    public override void Dispose()
    {
        Log += 10;
    }
}

public class ItExplBase : IItTyped
{
    int IItTyped.Value => 1;
}

// does not list IItTyped itself: the interface stays mapped to the base's
// explicit body, not to this unrelated property of the same name
public sealed class ItExplDerived : ItExplBase
{
    public int Value => 2;
}

public class ItSealedBase : IItTyped
{
    public int Value => 3;
}

// `new virtual`: hides the base's sealed implementation, implements nothing
public class ItSealedDerived : ItSealedBase
{
    public new virtual int Value => 4;
}

public static class IteratorTest
{
    private static int pass;
    public static int FinallyRuns;

    private static void Check(int id, int expected, int actual)
    {
        if (expected != actual)
        {
            CT.FailValues("IteratorTest", "check", id, expected, actual);
            pass = 0;
        }
    }

    public static int Run()
    {
        pass = 1;
        Basics();
        Finallies();
        Protocol();
        DualMembers();
        return pass;
    }

    private static IEnumerable<int> Range(int start, int count)
    {
        for (int i = 0; i < count; i++)
            yield return start + i;
    }

    private static IEnumerable<long> Powers(int n)
    {
        long v = 1;
        for (int i = 0; i < n; i++)
        {
            yield return v;
            v = v << 10;
        }
    }

    private static IEnumerable<T> Repeat<T>(T v, int n)
    {
        for (int i = 0; i < n; i++)
            yield return v;
    }

    private static IEnumerable<GNode> Nodes()
    {
        yield return new GNode(1);
        yield return new GNode(2);
        yield return new GNode(3);
    }

    private static IEnumerable<int> Squares(IEnumerable<int> src)
    {
        foreach (int v in src)
            yield return v * v;
    }

    private static IEnumerable<int> Breaker(int n)
    {
        for (int i = 0; i < n; i++)
        {
            if (i == 3)
                yield break;
            yield return i;
        }
    }

    private static IEnumerable<int> Empty()
    {
        yield break;
    }

    private static void Basics()
    {
        int sum = 0;
        foreach (int v in Range(3, 4))
            sum += v;
        Check(101, 18, sum);

        long ls = 0;
        foreach (long v in Powers(4))
            ls += v;
        Check(102, 1 + 1024 + 1048576 + 1073741824, (int)ls);
        Check(103, 1, (int)(ls >> 30));

        int n = 0;
        foreach (int v in Repeat(7, 3))
            n += v;
        Check(104, 21, n);
        var node = new GNode(9);
        int same = 0;
        foreach (GNode g in Repeat(node, 2))
        {
            if (g == node)
                same++;
        }
        Check(105, 2, same);

        int ns = 0;
        foreach (GNode g in Nodes())
            ns = ns * 10 + g.V;
        Check(106, 123, ns);

        int sq = 0;
        foreach (int v in Squares(Range(1, 3)))
            sq += v;
        Check(107, 14, sq);

        int br = 0;
        foreach (int v in Breaker(10))
            br = br * 10 + v + 1;
        Check(108, 123, br);

        int empty = 0;
        foreach (int v in Empty())
            empty++;
        Check(109, 0, empty);

        var bag = new ItBag(new int[] { 1, 2, 3 }, 5);
        int bs = 0;
        foreach (int v in bag.Items())
            bs += v;
        Check(110, 30, bs);

        var tree = new ItTree<long>(1, 2L << 33, 3);
        long first = 0;
        foreach (long v in tree.Reverse())
        {
            first = v;
            break;
        }
        Check(111, 3, (int)first);
        var tn = new ItTree<GNode>(new GNode(4), new GNode(5), new GNode(6));
        int tv = 0;
        foreach (GNode g in tn.Reverse())
            tv = tv * 10 + g.V;
        Check(112, 654, tv);
    }

    private static IEnumerable<int> WithFinally(int n)
    {
        try
        {
            for (int i = 0; i < n; i++)
                yield return i;
        }
        finally
        {
            FinallyRuns++;
        }
    }

    private static IEnumerable<int> Nested()
    {
        try
        {
            yield return 1;
            try
            {
                yield return 2;
                yield return 3;
            }
            finally
            {
                FinallyRuns += 10;
            }
            yield return 4;
        }
        finally
        {
            FinallyRuns += 100;
        }
    }

    private static IEnumerable<int> Thrower(bool early)
    {
        try
        {
            yield return 1;
            if (early)
                throw new ItErr();
            yield return 2;
        }
        finally
        {
            FinallyRuns += 1000;
        }
    }

    private static void Finallies()
    {
        FinallyRuns = 0;
        int s = 0;
        foreach (int v in WithFinally(4))
            s += v;
        Check(201, 6, s);
        Check(202, 1, FinallyRuns);

        foreach (int v in WithFinally(4))
        {
            if (v == 1)
                break;
        }
        Check(203, 2, FinallyRuns);

        // never started: Dispose before the first MoveNext runs no finally
        IEnumerator<int> unstarted = WithFinally(3).GetEnumerator();
        unstarted.Dispose();
        Check(204, 2, FinallyRuns);

        FinallyRuns = 0;
        int ns = 0;
        foreach (int v in Nested())
            ns = ns * 10 + v;
        Check(205, 1234, ns);
        Check(206, 110, FinallyRuns);

        FinallyRuns = 0;
        foreach (int v in Nested())
        {
            if (v == 2)
                break;
        }
        Check(207, 110, FinallyRuns);

        FinallyRuns = 0;
        foreach (int v in Nested())
        {
            if (v == 1)
                break;
        }
        Check(208, 100, FinallyRuns);

        FinallyRuns = 0;
        int got = 0;
        try
        {
            foreach (int v in Thrower(true))
                got += v;
        }
        catch (ItErr)
        {
            got += 50;
        }
        Check(209, 51, got);
        Check(210, 1000, FinallyRuns);

        FinallyRuns = 0;
        got = 0;
        foreach (int v in Thrower(false))
            got += v;
        Check(211, 3, got);
        Check(212, 1000, FinallyRuns);
    }

    private static IEnumerator<int> Countdown(int n)
    {
        while (n > 0)
        {
            yield return n;
            n--;
        }
    }

    private static void Protocol()
    {
        IEnumerable<int> seq = Range(10, 2);
        IEnumerator<int> e = seq.GetEnumerator();
        Check(301, 1, e.MoveNext() ? 1 : 0);
        Check(302, 10, e.Current);
        Check(303, 1, e.MoveNext() ? 1 : 0);
        Check(304, 11, e.Current);
        Check(305, 0, e.MoveNext() ? 1 : 0);
        Check(306, 0, e.MoveNext() ? 1 : 0);
        e.Dispose();

        // a second GetEnumerator on the same sequence starts over
        int again = 0;
        foreach (int v in seq)
            again += v;
        Check(307, 21, again);
        IEnumerator<int> e2 = seq.GetEnumerator();
        IEnumerator<int> e3 = seq.GetEnumerator();
        Check(308, 1, e2 == e3 ? 0 : 1);

        int cd = 0;
        IEnumerator<int> c = Countdown(3);
        while (c.MoveNext())
            cd = cd * 10 + c.Current;
        Check(309, 321, cd);

        IEnumerator boxed = Range(5, 1).GetEnumerator();
        Check(310, 1, boxed.MoveNext() ? 1 : 0);
        Check(311, 5, (int)boxed.Current);
        int reset = 0;
        try
        {
            boxed.Reset();
        }
        catch (System.NotSupportedException)
        {
            reset = 1;
        }
        Check(312, 1, reset);

        IEnumerable untyped = Nodes();
        int un = 0;
        foreach (object o in untyped)
            un += ((GNode)o).V;
        Check(313, 6, un);
    }

    private static int CurOf<T>(ref T e) where T : IEnumerator<int> => e.Current;

    private static object CurObj<T>(ref T e) where T : IEnumerator => e.Current;

    private static void DualMembers()
    {
        ItDual d = new ItDual(3);
        IEnumerator<int> g = d;
        IEnumerator u = d;
        Check(401, 1, d.MoveNext() ? 1 : 0);
        Check(402, 7, d.Current);                 // the class's own get_Current
        Check(403, 7, g.Current);                 // IEnumerator<int>.Current
        Check(404, -1, (int)u.Current);           // the explicit IEnumerator.Current
        Check(405, 1, u.MoveNext() ? 1 : 0);
        Check(406, 14, d.Current);
        Check(407, 14, g.Current);
        Check(408, -2, (int)u.Current);
        int sum = 0;
        foreach (int v in new ItDualEnumerable(4))
            sum = sum * 10 + v;
        Check(409, 1234, sum);
        g.Dispose();
        Check(410, 1, d.Disposed);
        u.Reset();
        Check(411, 0, d.Current);

        ItDualS s = new ItDualS();
        s.MoveNext();
        s.MoveNext();
        Check(412, 6, s.Current);
        Check(413, 6, CurOf(ref s));              // constrained. callvirt IEnumerator<int>::get_Current
        Check(414, -1002, (int)CurObj(ref s));    // constrained. callvirt IEnumerator::get_Current
        IEnumerator<int> sg = s;                  // boxed: the vtable's unboxing stubs
        IEnumerator su = s;
        Check(415, 6, sg.Current);
        Check(416, -1002, (int)su.Current);

        ItBoth b = new ItBoth();
        IItTyped bt = b;
        IItBoxed bb = b;
        Check(417, 42, b.Value);
        Check(418, 42, bt.Value);
        Check(419, -42, (int)bb.Value);

        ItDispBase db = new ItDispDerived();
        System.IDisposable di = db;
        di.Dispose();
        Check(420, 10, db.Log);                   // the derived override
        db.Dispose();
        Check(421, 20, db.Log);

        ItExplDerived ed = new ItExplDerived();
        IItTyped et = ed;
        Check(422, 2, ed.Value);
        Check(423, 1, et.Value);                  // the base's explicit body

        ItSealedDerived sd = new ItSealedDerived();
        IItTyped st = sd;
        Check(424, 4, sd.Value);
        Check(425, 3, st.Value);                  // the base's sealed implementation
    }
}

// foreach over a class whose enumerator has both Current members
public sealed class ItDualEnumerable
{
    private readonly int _n;

    public ItDualEnumerable(int n)
    {
        _n = n;
    }

    public ItDualCounting GetEnumerator() => new ItDualCounting(_n);
}

public sealed class ItDualCounting : IEnumerator<int>
{
    private int _i;
    private readonly int _n;

    public ItDualCounting(int n)
    {
        _n = n;
    }

    public int Current => _i;

    object IEnumerator.Current => -_i;

    public bool MoveNext() => ++_i <= _n;

    public void Reset()
    {
        _i = 0;
    }

    public void Dispose()
    {
    }
}
