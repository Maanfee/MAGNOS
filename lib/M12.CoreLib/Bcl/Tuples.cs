// The interfaces of the value tuples (M12.CoreLib/CorlibTuples.cs):
// equality and order by the elements, the first that differs decides.

using System.Runtime.CompilerServices;

namespace M12.CoreLib;

public partial struct ValueTuple<T1> : IEquatable<ValueTuple<T1>>, ITuple, IComparable, IComparable<ValueTuple<T1>>
{
    public int CompareTo(ValueTuple<T1> other)
    {
        return Bcl.ByType.Compare<T1>(Item1, other.Item1);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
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

public partial struct ValueTuple<T1, T2> : IEquatable<ValueTuple<T1, T2>>, ITuple, IComparable, IComparable<ValueTuple<T1, T2>>
{
    public int CompareTo(ValueTuple<T1, T2> other)
    {
        int c = Bcl.ByType.Compare<T1>(Item1, other.Item1);
        if (c != 0)
            return c;
        return Bcl.ByType.Compare<T2>(Item2, other.Item2);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1, T2> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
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

public partial struct ValueTuple<T1, T2, T3> : IEquatable<ValueTuple<T1, T2, T3>>, ITuple, IComparable, IComparable<ValueTuple<T1, T2, T3>>
{
    public int CompareTo(ValueTuple<T1, T2, T3> other)
    {
        int c = Bcl.ByType.Compare<T1>(Item1, other.Item1);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T2>(Item2, other.Item2);
        if (c != 0)
            return c;
        return Bcl.ByType.Compare<T3>(Item3, other.Item3);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1, T2, T3> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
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

public partial struct ValueTuple<T1, T2, T3, T4> : IEquatable<ValueTuple<T1, T2, T3, T4>>, ITuple, IComparable, IComparable<ValueTuple<T1, T2, T3, T4>>
{
    public int CompareTo(ValueTuple<T1, T2, T3, T4> other)
    {
        int c = Bcl.ByType.Compare<T1>(Item1, other.Item1);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T2>(Item2, other.Item2);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T3>(Item3, other.Item3);
        if (c != 0)
            return c;
        return Bcl.ByType.Compare<T4>(Item4, other.Item4);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1, T2, T3, T4> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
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

public partial struct ValueTuple<T1, T2, T3, T4, T5> : IEquatable<ValueTuple<T1, T2, T3, T4, T5>>, ITuple, IComparable, IComparable<ValueTuple<T1, T2, T3, T4, T5>>
{
    public int CompareTo(ValueTuple<T1, T2, T3, T4, T5> other)
    {
        int c = Bcl.ByType.Compare<T1>(Item1, other.Item1);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T2>(Item2, other.Item2);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T3>(Item3, other.Item3);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T4>(Item4, other.Item4);
        if (c != 0)
            return c;
        return Bcl.ByType.Compare<T5>(Item5, other.Item5);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1, T2, T3, T4, T5> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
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

public partial struct ValueTuple<T1, T2, T3, T4, T5, T6> : IEquatable<ValueTuple<T1, T2, T3, T4, T5, T6>>, ITuple, IComparable, IComparable<ValueTuple<T1, T2, T3, T4, T5, T6>>
{
    public int CompareTo(ValueTuple<T1, T2, T3, T4, T5, T6> other)
    {
        int c = Bcl.ByType.Compare<T1>(Item1, other.Item1);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T2>(Item2, other.Item2);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T3>(Item3, other.Item3);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T4>(Item4, other.Item4);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T5>(Item5, other.Item5);
        if (c != 0)
            return c;
        return Bcl.ByType.Compare<T6>(Item6, other.Item6);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1, T2, T3, T4, T5, T6> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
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

public partial struct ValueTuple<T1, T2, T3, T4, T5, T6, T7> : IEquatable<ValueTuple<T1, T2, T3, T4, T5, T6, T7>>, ITuple, IComparable, IComparable<ValueTuple<T1, T2, T3, T4, T5, T6, T7>>
{
    public int CompareTo(ValueTuple<T1, T2, T3, T4, T5, T6, T7> other)
    {
        int c = Bcl.ByType.Compare<T1>(Item1, other.Item1);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T2>(Item2, other.Item2);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T3>(Item3, other.Item3);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T4>(Item4, other.Item4);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T5>(Item5, other.Item5);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T6>(Item6, other.Item6);
        if (c != 0)
            return c;
        return Bcl.ByType.Compare<T7>(Item7, other.Item7);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1, T2, T3, T4, T5, T6, T7> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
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

public partial struct ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest> : IEquatable<ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest>>, ITuple, IComparable, IComparable<ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest>>
{
    public int CompareTo(ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest> other)
    {
        int c = Bcl.ByType.Compare<T1>(Item1, other.Item1);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T2>(Item2, other.Item2);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T3>(Item3, other.Item3);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T4>(Item4, other.Item4);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T5>(Item5, other.Item5);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T6>(Item6, other.Item6);
        if (c != 0)
            return c;
        c = Bcl.ByType.Compare<T7>(Item7, other.Item7);
        if (c != 0)
            return c;
        return Bcl.ByType.Compare<TRest>(Rest, other.Rest);
    }

    int IComparable.CompareTo(object? other)
    {
        if (other == null)
            return 1;
        if (other is ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest> t)
            return CompareTo(t);
        throw new ArgumentException("Argument must be of type " + GetType().ToString() + ".", "other");
    }

    int ITuple.Length { get { return Rest is ITuple t ? 7 + t.Length : 8; } }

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
            }
            if (Rest is ITuple t)
                return t[index - 7];
            if (index == 7)
                return Rest;
            throw new IndexOutOfRangeException();
        }
    }
}
