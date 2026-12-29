// System.ValueTuple for Magnos (docs/CSharpCompatibility.md 1.7): the
// instantiator replaces corlib's System.ValueTuple`1 .. `8 with the structs
// below (GenericInstantiator, like Nullable`1) and binds the static
// ValueTuple.Create(...) to CorlibValueTuple (static shim). Tuple syntax
// `(1, "a")`, named elements (Item1.. in IL), deconstruction and `==` (which
// C# compiles element by element) need nothing more.
//
// As .NET: public mutable fields Item1..Item7 (+ Rest for 8 and more
// elements: (a, .., h) = ValueTuple`8<.., ValueTuple`1<h>>), Equals by the
// elements (EqualityComparer<T>.Default: Equality.Same here, text for a
// string), ToString "(1, a)" (a null element: empty; 8 and more elements
// flattened, "(1, 2, .., 8)"). GetHashCode combines the elements' hashes
// (.NET's HashCode.Combine is randomized per process: only equal tuples ->
// equal hashes is promised).
//
// Their interfaces (IComparable, IEquatable<T> ...) are in Bcl/Tuples.cs, for
// user programs only.
//
// Generated (Magnos session scratch gentuple.pl); kernel subset (no ternary).

#nullable enable

namespace M12.CoreLib;

/// <summary>The text of a tuple's elements without the parentheses: lets
/// ValueTuple`8 flatten its Rest.</summary>
public interface ITupleItems
{
    string ItemsText();
}

internal static class TupleText
{
    public static string Of<T>(T value)
    {
        string? s = null;
        try
        {
            s = value!.ToString();
        }
        catch (System.NullReferenceException)
        {
            s = null;          // a null element: empty, as corlib
        }
        if (s == null)
            return "";
        return s;
    }

    public static int Hash<T>(T value)
    {
        try
        {
            return value!.GetHashCode();
        }
        catch (System.NullReferenceException)
        {
            return 0;
        }
    }

    public static int Combine(int h, int item)
    {
        return h * 31 + item;
    }
}

public partial struct ValueTuple<T1> : ITupleItems
{
    public T1 Item1;

    public ValueTuple(T1 item1)
    {
        Item1 = item1;
    }

    public bool Equals(ValueTuple<T1> other)
    {
        return Equality.Same(Item1, other.Item1);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        return h;
    }

    public string ItemsText()
    {
        return TupleText.Of(Item1);
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

public partial struct ValueTuple<T1, T2> : ITupleItems
{
    public T1 Item1;
    public T2 Item2;

    public ValueTuple(T1 item1, T2 item2)
    {
        Item1 = item1;
        Item2 = item2;
    }

    public bool Equals(ValueTuple<T1, T2> other)
    {
        return Equality.Same(Item1, other.Item1)
            && Equality.Same(Item2, other.Item2);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1, T2> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        h = TupleText.Combine(h, TupleText.Hash(Item2));
        return h;
    }

    public string ItemsText()
    {
        return TupleText.Of(Item1) + ", " + TupleText.Of(Item2);
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

public partial struct ValueTuple<T1, T2, T3> : ITupleItems
{
    public T1 Item1;
    public T2 Item2;
    public T3 Item3;

    public ValueTuple(T1 item1, T2 item2, T3 item3)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
    }

    public bool Equals(ValueTuple<T1, T2, T3> other)
    {
        return Equality.Same(Item1, other.Item1)
            && Equality.Same(Item2, other.Item2)
            && Equality.Same(Item3, other.Item3);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1, T2, T3> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        h = TupleText.Combine(h, TupleText.Hash(Item2));
        h = TupleText.Combine(h, TupleText.Hash(Item3));
        return h;
    }

    public string ItemsText()
    {
        return TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3);
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

public partial struct ValueTuple<T1, T2, T3, T4> : ITupleItems
{
    public T1 Item1;
    public T2 Item2;
    public T3 Item3;
    public T4 Item4;

    public ValueTuple(T1 item1, T2 item2, T3 item3, T4 item4)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
    }

    public bool Equals(ValueTuple<T1, T2, T3, T4> other)
    {
        return Equality.Same(Item1, other.Item1)
            && Equality.Same(Item2, other.Item2)
            && Equality.Same(Item3, other.Item3)
            && Equality.Same(Item4, other.Item4);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1, T2, T3, T4> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        h = TupleText.Combine(h, TupleText.Hash(Item2));
        h = TupleText.Combine(h, TupleText.Hash(Item3));
        h = TupleText.Combine(h, TupleText.Hash(Item4));
        return h;
    }

    public string ItemsText()
    {
        return TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4);
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

public partial struct ValueTuple<T1, T2, T3, T4, T5> : ITupleItems
{
    public T1 Item1;
    public T2 Item2;
    public T3 Item3;
    public T4 Item4;
    public T5 Item5;

    public ValueTuple(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
        Item5 = item5;
    }

    public bool Equals(ValueTuple<T1, T2, T3, T4, T5> other)
    {
        return Equality.Same(Item1, other.Item1)
            && Equality.Same(Item2, other.Item2)
            && Equality.Same(Item3, other.Item3)
            && Equality.Same(Item4, other.Item4)
            && Equality.Same(Item5, other.Item5);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1, T2, T3, T4, T5> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        h = TupleText.Combine(h, TupleText.Hash(Item2));
        h = TupleText.Combine(h, TupleText.Hash(Item3));
        h = TupleText.Combine(h, TupleText.Hash(Item4));
        h = TupleText.Combine(h, TupleText.Hash(Item5));
        return h;
    }

    public string ItemsText()
    {
        return TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ", " + TupleText.Of(Item5);
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

public partial struct ValueTuple<T1, T2, T3, T4, T5, T6> : ITupleItems
{
    public T1 Item1;
    public T2 Item2;
    public T3 Item3;
    public T4 Item4;
    public T5 Item5;
    public T6 Item6;

    public ValueTuple(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
        Item5 = item5;
        Item6 = item6;
    }

    public bool Equals(ValueTuple<T1, T2, T3, T4, T5, T6> other)
    {
        return Equality.Same(Item1, other.Item1)
            && Equality.Same(Item2, other.Item2)
            && Equality.Same(Item3, other.Item3)
            && Equality.Same(Item4, other.Item4)
            && Equality.Same(Item5, other.Item5)
            && Equality.Same(Item6, other.Item6);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1, T2, T3, T4, T5, T6> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        h = TupleText.Combine(h, TupleText.Hash(Item2));
        h = TupleText.Combine(h, TupleText.Hash(Item3));
        h = TupleText.Combine(h, TupleText.Hash(Item4));
        h = TupleText.Combine(h, TupleText.Hash(Item5));
        h = TupleText.Combine(h, TupleText.Hash(Item6));
        return h;
    }

    public string ItemsText()
    {
        return TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ", " + TupleText.Of(Item5) + ", " + TupleText.Of(Item6);
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

public partial struct ValueTuple<T1, T2, T3, T4, T5, T6, T7> : ITupleItems
{
    public T1 Item1;
    public T2 Item2;
    public T3 Item3;
    public T4 Item4;
    public T5 Item5;
    public T6 Item6;
    public T7 Item7;

    public ValueTuple(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6, T7 item7)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
        Item5 = item5;
        Item6 = item6;
        Item7 = item7;
    }

    public bool Equals(ValueTuple<T1, T2, T3, T4, T5, T6, T7> other)
    {
        return Equality.Same(Item1, other.Item1)
            && Equality.Same(Item2, other.Item2)
            && Equality.Same(Item3, other.Item3)
            && Equality.Same(Item4, other.Item4)
            && Equality.Same(Item5, other.Item5)
            && Equality.Same(Item6, other.Item6)
            && Equality.Same(Item7, other.Item7);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1, T2, T3, T4, T5, T6, T7> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        h = TupleText.Combine(h, TupleText.Hash(Item2));
        h = TupleText.Combine(h, TupleText.Hash(Item3));
        h = TupleText.Combine(h, TupleText.Hash(Item4));
        h = TupleText.Combine(h, TupleText.Hash(Item5));
        h = TupleText.Combine(h, TupleText.Hash(Item6));
        h = TupleText.Combine(h, TupleText.Hash(Item7));
        return h;
    }

    public string ItemsText()
    {
        return TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ", " + TupleText.Of(Item5) + ", " + TupleText.Of(Item6) + ", " + TupleText.Of(Item7);
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

public partial struct ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest> : ITupleItems where TRest : struct
{
    public T1 Item1;
    public T2 Item2;
    public T3 Item3;
    public T4 Item4;
    public T5 Item5;
    public T6 Item6;
    public T7 Item7;
    public TRest Rest;

    public ValueTuple(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6, T7 item7, TRest rest)
    {
        Item1 = item1;
        Item2 = item2;
        Item3 = item3;
        Item4 = item4;
        Item5 = item5;
        Item6 = item6;
        Item7 = item7;
        Rest = rest;
    }

    public bool Equals(ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest> other)
    {
        return Equality.Same(Item1, other.Item1)
            && Equality.Same(Item2, other.Item2)
            && Equality.Same(Item3, other.Item3)
            && Equality.Same(Item4, other.Item4)
            && Equality.Same(Item5, other.Item5)
            && Equality.Same(Item6, other.Item6)
            && Equality.Same(Item7, other.Item7)
            && Equality.Same(Rest, other.Rest);
    }

    public override bool Equals(object? obj)
    {
        if (obj is ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest> other)
            return Equals(other);
        return false;
    }

    public override int GetHashCode()
    {
        int h = 17;
        h = TupleText.Combine(h, TupleText.Hash(Item1));
        h = TupleText.Combine(h, TupleText.Hash(Item2));
        h = TupleText.Combine(h, TupleText.Hash(Item3));
        h = TupleText.Combine(h, TupleText.Hash(Item4));
        h = TupleText.Combine(h, TupleText.Hash(Item5));
        h = TupleText.Combine(h, TupleText.Hash(Item6));
        h = TupleText.Combine(h, TupleText.Hash(Item7));
        h = TupleText.Combine(h, TupleText.Hash(Rest));
        return h;
    }

    public string ItemsText()
    {
        string rest;
        object boxed = Rest;
        if (boxed is ITupleItems items)
            rest = items.ItemsText();
        else
            rest = TupleText.Of(Rest);
        return TupleText.Of(Item1) + ", " + TupleText.Of(Item2) + ", " + TupleText.Of(Item3) + ", " + TupleText.Of(Item4) + ", " + TupleText.Of(Item5) + ", " + TupleText.Of(Item6) + ", " + TupleText.Of(Item7) + ", " + rest;
    }

    public override string ToString()
    {
        return "(" + ItemsText() + ")";
    }
}

/// <summary>ValueTuple.Create(...) (static shim of the non-generic System.ValueTuple).</summary>
public static class CorlibValueTuple
{
    public static ValueTuple<T1> Create<T1>(T1 item1)
    {
        return new ValueTuple<T1>(item1);
    }

    public static ValueTuple<T1, T2> Create<T1, T2>(T1 item1, T2 item2)
    {
        return new ValueTuple<T1, T2>(item1, item2);
    }

    public static ValueTuple<T1, T2, T3> Create<T1, T2, T3>(T1 item1, T2 item2, T3 item3)
    {
        return new ValueTuple<T1, T2, T3>(item1, item2, item3);
    }

    public static ValueTuple<T1, T2, T3, T4> Create<T1, T2, T3, T4>(T1 item1, T2 item2, T3 item3, T4 item4)
    {
        return new ValueTuple<T1, T2, T3, T4>(item1, item2, item3, item4);
    }

    public static ValueTuple<T1, T2, T3, T4, T5> Create<T1, T2, T3, T4, T5>(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5)
    {
        return new ValueTuple<T1, T2, T3, T4, T5>(item1, item2, item3, item4, item5);
    }

    public static ValueTuple<T1, T2, T3, T4, T5, T6> Create<T1, T2, T3, T4, T5, T6>(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6)
    {
        return new ValueTuple<T1, T2, T3, T4, T5, T6>(item1, item2, item3, item4, item5, item6);
    }

    public static ValueTuple<T1, T2, T3, T4, T5, T6, T7> Create<T1, T2, T3, T4, T5, T6, T7>(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6, T7 item7)
    {
        return new ValueTuple<T1, T2, T3, T4, T5, T6, T7>(item1, item2, item3, item4, item5, item6, item7);
    }

    public static ValueTuple<T1, T2, T3, T4, T5, T6, T7, ValueTuple<T8>> Create<T1, T2, T3, T4, T5, T6, T7, T8>(T1 item1, T2 item2, T3 item3, T4 item4, T5 item5, T6 item6, T7 item7, T8 item8)
    {
        return new ValueTuple<T1, T2, T3, T4, T5, T6, T7, ValueTuple<T8>>(item1, item2, item3, item4, item5, item6, item7, new ValueTuple<T8>(item8));
    }
}
