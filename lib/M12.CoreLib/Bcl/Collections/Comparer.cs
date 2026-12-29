// System.Collections.Comparer: order of two objects through IComparable.

using System.Collections;

namespace M12.CoreLib.Bcl.Collections;

public sealed class Comparer : IComparer
{
    /// <summary>Strings compare by their characters: Magnos has the invariant
    /// culture only, and it orders as .NET's invariant globalization mode.</summary>
    public static readonly Comparer Default = new Comparer();
    public static readonly Comparer DefaultInvariant = Default;

    private Comparer()
    {
    }

    public int Compare(object? a, object? b)
    {
        if (a == b)
            return 0;
        if (a == null)
            return -1;
        if (b == null)
            return 1;
        if (a is IComparable ca)
            return ca.CompareTo(b);
        if (b is IComparable cb)
            return -cb.CompareTo(a);
        throw new ArgumentException("At least one object must implement IComparable.");
    }
}
