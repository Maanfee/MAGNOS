// System.Tuple<...>: the reference tuples (C# roadmap 4.1).

namespace M12.CoreLib.Bcl;

using System.Collections;
using System.Runtime.CompilerServices;

public static class CorlibTuple
{
    public static Tuple<T1> Create<T1>(T1 item1) { return new Tuple<T1>(item1); }
    public static Tuple<T1, T2> Create<T1, T2>(T1 item1, T2 item2) { return new Tuple<T1, T2>(item1, item2); }
    public static Tuple<T1, T2, T3> Create<T1, T2, T3>(T1 item1, T2 item2, T3 item3) { return new Tuple<T1, T2, T3>(item1, item2, item3); }
    public static Tuple<T1, T2, T3, T4> Create<T1, T2, T3, T4>(T1 item1, T2 item2, T3 item3, T4 item4) { return new Tuple<T1, T2, T3, T4>(item1, item2, item3, item4); }
    public static Tuple<T1, T2, T3, T4, T5> Create<T1, T2, T3, T4, T5>(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5) { return new Tuple<T1, T2, T3, T4, T5>(item1, item2, item3, item4, item5); }
    public static Tuple<T1, T2, T3, T4, T5, T6> Create<T1, T2, T3, T4, T5, T6>(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6) { return new Tuple<T1, T2, T3, T4, T5, T6>(item1, item2, item3, item4, item5, item6); }
    public static Tuple<T1, T2, T3, T4, T5, T6, T7> Create<T1, T2, T3, T4, T5, T6, T7>(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6, T7 item7) { return new Tuple<T1, T2, T3, T4, T5, T6, T7>(item1, item2, item3, item4, item5, item6, item7); }
}

public class Tuple<T1> : IComparable, ITuple
{
    public T1 Item1 { get; }

    public Tuple(T1 item1)
    {
        Item1 = item1;
    }

    public override bool Equals(object? obj)
    {
        return obj is Tuple<T1> t && ByType.Equal<T1>(Item1, t.Item1);
    }

    public override int GetHashCode()
    {
        int h = ByType.Hash<T1>(Item1);

        return h;
    }

    public override string ToString() { return "(" + TupleText.Of(Item1) + ")"; }

    int IComparable.CompareTo(object? obj)
    {
        if (obj == null)
            return 1;
        if (obj is not Tuple<T1> t)
            throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
        int c = 0;
        if (c == 0)
            c = ByType.Compare<T1>(Item1, t.Item1);
        return c;
    }

    int ITuple.Length { get { return 1; } }

    object? ITuple.this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return Item1;
                default: throw new IndexOutOfRangeException();
            }
        }
    }
}

public class Tuple<T1, T2> : IComparable, ITuple
{
    public T1 Item1 { get; }
    public T2 Item2 { get; }

    public Tuple(T1 item1, T2 item2)
    {
        Item1 = item1;
        Item2 = item2;
    }

    public override bool Equals(object? obj)
    {
        return obj is Tuple<T1, T2> t && ByType.Equal<T1>(Item1, t.Item1) && ByType.Equal<T2>(Item2, t.Item2);
    }

    public override int GetHashCode()
    {
        int h = ByType.Hash<T1>(Item1);
        h = TupleText.Combine(h, ByType.Hash<T2>(Item2));
        return h;
    }

    public override string ToString() { return "(" + TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ")"; }

    int IComparable.CompareTo(object? obj)
    {
        if (obj == null)
            return 1;
        if (obj is not Tuple<T1, T2> t)
            throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
        int c = 0;
        if (c == 0)
            c = ByType.Compare<T1>(Item1, t.Item1);
        if (c == 0)
            c = ByType.Compare<T2>(Item2, t.Item2);
        return c;
    }

    int ITuple.Length { get { return 2; } }

    object? ITuple.this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return Item1;
                case 1: return Item2;
                default: throw new IndexOutOfRangeException();
            }
        }
    }
}

public class Tuple<T1, T2, T3> : IComparable, ITuple
{
    public T1 Item1 { get; }
    public T2 Item2 { get; }
    public T3 Item3 { get; }

    public Tuple(T1 item1, T2 item2, T3 item3)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
    }

    public override bool Equals(object? obj)
    {
        return obj is Tuple<T1, T2, T3> t && ByType.Equal<T1>(Item1, t.Item1) && ByType.Equal<T2>(Item2, t.Item2) && ByType.Equal<T3>(Item3, t.Item3);
    }

    public override int GetHashCode()
    {
        int h = ByType.Hash<T1>(Item1);
        h = TupleText.Combine(h, ByType.Hash<T2>(Item2));
        h = TupleText.Combine(h, ByType.Hash<T3>(Item3));
        return h;
    }

    public override string ToString() { return "(" + TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ")"; }

    int IComparable.CompareTo(object? obj)
    {
        if (obj == null)
            return 1;
        if (obj is not Tuple<T1, T2, T3> t)
            throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
        int c = 0;
        if (c == 0)
            c = ByType.Compare<T1>(Item1, t.Item1);
        if (c == 0)
            c = ByType.Compare<T2>(Item2, t.Item2);
        if (c == 0)
            c = ByType.Compare<T3>(Item3, t.Item3);
        return c;
    }

    int ITuple.Length { get { return 3; } }

    object? ITuple.this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return Item1;
                case 1: return Item2;
                case 2: return Item3;
                default: throw new IndexOutOfRangeException();
            }
        }
    }
}

public class Tuple<T1, T2, T3, T4> : IComparable, ITuple
{
    public T1 Item1 { get; }
    public T2 Item2 { get; }
    public T3 Item3 { get; }
    public T4 Item4 { get; }

    public Tuple(T1 item1, T2 item2, T3 item3, T4 item4)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
    }

    public override bool Equals(object? obj)
    {
        return obj is Tuple<T1, T2, T3, T4> t && ByType.Equal<T1>(Item1, t.Item1) && ByType.Equal<T2>(Item2, t.Item2) && ByType.Equal<T3>(Item3, t.Item3) && ByType.Equal<T4>(Item4, t.Item4);
    }

    public override int GetHashCode()
    {
        int h = ByType.Hash<T1>(Item1);
        h = TupleText.Combine(h, ByType.Hash<T2>(Item2));
        h = TupleText.Combine(h, ByType.Hash<T3>(Item3));
        h = TupleText.Combine(h, ByType.Hash<T4>(Item4));
        return h;
    }

    public override string ToString() { return "(" + TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ")"; }

    int IComparable.CompareTo(object? obj)
    {
        if (obj == null)
            return 1;
        if (obj is not Tuple<T1, T2, T3, T4> t)
            throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
        int c = 0;
        if (c == 0)
            c = ByType.Compare<T1>(Item1, t.Item1);
        if (c == 0)
            c = ByType.Compare<T2>(Item2, t.Item2);
        if (c == 0)
            c = ByType.Compare<T3>(Item3, t.Item3);
        if (c == 0)
            c = ByType.Compare<T4>(Item4, t.Item4);
        return c;
    }

    int ITuple.Length { get { return 4; } }

    object? ITuple.this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return Item1;
                case 1: return Item2;
                case 2: return Item3;
                case 3: return Item4;
                default: throw new IndexOutOfRangeException();
            }
        }
    }
}

public class Tuple<T1, T2, T3, T4, T5> : IComparable, ITuple
{
    public T1 Item1 { get; }
    public T2 Item2 { get; }
    public T3 Item3 { get; }
    public T4 Item4 { get; }
    public T5 Item5 { get; }

    public Tuple(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
        Item5 = item5;
    }

    public override bool Equals(object? obj)
    {
        return obj is Tuple<T1, T2, T3, T4, T5> t && ByType.Equal<T1>(Item1, t.Item1) && ByType.Equal<T2>(Item2, t.Item2) && ByType.Equal<T3>(Item3, t.Item3) && ByType.Equal<T4>(Item4, t.Item4) && ByType.Equal<T5>(Item5, t.Item5);
    }

    public override int GetHashCode()
    {
        int h = ByType.Hash<T1>(Item1);
        h = TupleText.Combine(h, ByType.Hash<T2>(Item2));
        h = TupleText.Combine(h, ByType.Hash<T3>(Item3));
        h = TupleText.Combine(h, ByType.Hash<T4>(Item4));
        h = TupleText.Combine(h, ByType.Hash<T5>(Item5));
        return h;
    }

    public override string ToString() { return "(" + TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ", " + TupleText.Of(Item5) + ")"; }

    int IComparable.CompareTo(object? obj)
    {
        if (obj == null)
            return 1;
        if (obj is not Tuple<T1, T2, T3, T4, T5> t)
            throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
        int c = 0;
        if (c == 0)
            c = ByType.Compare<T1>(Item1, t.Item1);
        if (c == 0)
            c = ByType.Compare<T2>(Item2, t.Item2);
        if (c == 0)
            c = ByType.Compare<T3>(Item3, t.Item3);
        if (c == 0)
            c = ByType.Compare<T4>(Item4, t.Item4);
        if (c == 0)
            c = ByType.Compare<T5>(Item5, t.Item5);
        return c;
    }

    int ITuple.Length { get { return 5; } }

    object? ITuple.this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return Item1;
                case 1: return Item2;
                case 2: return Item3;
                case 3: return Item4;
                case 4: return Item5;
                default: throw new IndexOutOfRangeException();
            }
        }
    }
}

public class Tuple<T1, T2, T3, T4, T5, T6> : IComparable, ITuple
{
    public T1 Item1 { get; }
    public T2 Item2 { get; }
    public T3 Item3 { get; }
    public T4 Item4 { get; }
    public T5 Item5 { get; }
    public T6 Item6 { get; }

    public Tuple(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
        Item5 = item5;
        Item6 = item6;
    }

    public override bool Equals(object? obj)
    {
        return obj is Tuple<T1, T2, T3, T4, T5, T6> t && ByType.Equal<T1>(Item1, t.Item1) && ByType.Equal<T2>(Item2, t.Item2) && ByType.Equal<T3>(Item3, t.Item3) && ByType.Equal<T4>(Item4, t.Item4) && ByType.Equal<T5>(Item5, t.Item5) && ByType.Equal<T6>(Item6, t.Item6);
    }

    public override int GetHashCode()
    {
        int h = ByType.Hash<T1>(Item1);
        h = TupleText.Combine(h, ByType.Hash<T2>(Item2));
        h = TupleText.Combine(h, ByType.Hash<T3>(Item3));
        h = TupleText.Combine(h, ByType.Hash<T4>(Item4));
        h = TupleText.Combine(h, ByType.Hash<T5>(Item5));
        h = TupleText.Combine(h, ByType.Hash<T6>(Item6));
        return h;
    }

    public override string ToString() { return "(" + TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ", " + TupleText.Of(Item5) + ", " + TupleText.Of(Item6) + ")"; }

    int IComparable.CompareTo(object? obj)
    {
        if (obj == null)
            return 1;
        if (obj is not Tuple<T1, T2, T3, T4, T5, T6> t)
            throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
        int c = 0;
        if (c == 0)
            c = ByType.Compare<T1>(Item1, t.Item1);
        if (c == 0)
            c = ByType.Compare<T2>(Item2, t.Item2);
        if (c == 0)
            c = ByType.Compare<T3>(Item3, t.Item3);
        if (c == 0)
            c = ByType.Compare<T4>(Item4, t.Item4);
        if (c == 0)
            c = ByType.Compare<T5>(Item5, t.Item5);
        if (c == 0)
            c = ByType.Compare<T6>(Item6, t.Item6);
        return c;
    }

    int ITuple.Length { get { return 6; } }

    object? ITuple.this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return Item1;
                case 1: return Item2;
                case 2: return Item3;
                case 3: return Item4;
                case 4: return Item5;
                case 5: return Item6;
                default: throw new IndexOutOfRangeException();
            }
        }
    }
}

public class Tuple<T1, T2, T3, T4, T5, T6, T7> : IComparable, ITuple
{
    public T1 Item1 { get; }
    public T2 Item2 { get; }
    public T3 Item3 { get; }
    public T4 Item4 { get; }
    public T5 Item5 { get; }
    public T6 Item6 { get; }
    public T7 Item7 { get; }

    public Tuple(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6, T7 item7)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
        Item5 = item5;
        Item6 = item6;
        Item7 = item7;
    }

    public override bool Equals(object? obj)
    {
        return obj is Tuple<T1, T2, T3, T4, T5, T6, T7> t && ByType.Equal<T1>(Item1, t.Item1) && ByType.Equal<T2>(Item2, t.Item2) && ByType.Equal<T3>(Item3, t.Item3) && ByType.Equal<T4>(Item4, t.Item4) && ByType.Equal<T5>(Item5, t.Item5) && ByType.Equal<T6>(Item6, t.Item6) && ByType.Equal<T7>(Item7, t.Item7);
    }

    public override int GetHashCode()
    {
        int h = ByType.Hash<T1>(Item1);
        h = TupleText.Combine(h, ByType.Hash<T2>(Item2));
        h = TupleText.Combine(h, ByType.Hash<T3>(Item3));
        h = TupleText.Combine(h, ByType.Hash<T4>(Item4));
        h = TupleText.Combine(h, ByType.Hash<T5>(Item5));
        h = TupleText.Combine(h, ByType.Hash<T6>(Item6));
        h = TupleText.Combine(h, ByType.Hash<T7>(Item7));
        return h;
    }

    public override string ToString() { return "(" + TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ", " + TupleText.Of(Item5) + ", " + TupleText.Of(Item6) + ", " + TupleText.Of(Item7) + ")"; }

    int IComparable.CompareTo(object? obj)
    {
        if (obj == null)
            return 1;
        if (obj is not Tuple<T1, T2, T3, T4, T5, T6, T7> t)
            throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
        int c = 0;
        if (c == 0)
            c = ByType.Compare<T1>(Item1, t.Item1);
        if (c == 0)
            c = ByType.Compare<T2>(Item2, t.Item2);
        if (c == 0)
            c = ByType.Compare<T3>(Item3, t.Item3);
        if (c == 0)
            c = ByType.Compare<T4>(Item4, t.Item4);
        if (c == 0)
            c = ByType.Compare<T5>(Item5, t.Item5);
        if (c == 0)
            c = ByType.Compare<T6>(Item6, t.Item6);
        if (c == 0)
            c = ByType.Compare<T7>(Item7, t.Item7);
        return c;
    }

    int ITuple.Length { get { return 7; } }

    object? ITuple.this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return Item1;
                case 1: return Item2;
                case 2: return Item3;
                case 3: return Item4;
                case 4: return Item5;
                case 5: return Item6;
                case 6: return Item7;
                default: throw new IndexOutOfRangeException();
            }
        }
    }
}
