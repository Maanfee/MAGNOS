// System.Collections.Generic.EqualityComparer<T> and Comparer<T> (C# roadmap
// 4.1.1). Default compares as ByType does for the T at hand: no box, no
// run-time test of the type.

using System.Collections;
using System.Collections.Generic;

namespace M12.CoreLib.Bcl.Collections.Generic;

public abstract class EqualityComparer<T> : IEqualityComparer, IEqualityComparer<T>
{
    private static readonly EqualityComparer<T> standard = new DefaultEqualityComparer<T>();

    public static EqualityComparer<T> Default
    {
        get { return standard; }
    }

    public static EqualityComparer<T> Create(Func<T?, T?, bool> equals, Func<T, int>? getHashCode = null)
    {
        if (equals == null)
            throw new ArgumentNullException("equals");
        return new DelegateEqualityComparer<T>(equals, getHashCode);
    }

    public abstract bool Equals(T? x, T? y);
    public abstract int GetHashCode(T obj);

    bool IEqualityComparer.Equals(object? x, object? y)
    {
        if (x == y)
            return true;
        if (x == null || y == null)
            return false;
        if (x is T tx && y is T ty)
            return Equals(tx, ty);
        throw new ArgumentException("Type of argument is not compatible with the generic comparer.");
    }

    int IEqualityComparer.GetHashCode(object? obj)
    {
        if (obj == null)
            return 0;
        if (obj is T t)
            return GetHashCode(t);
        throw new ArgumentException("Type of argument is not compatible with the generic comparer.");
    }
}

internal sealed class DefaultEqualityComparer<T> : EqualityComparer<T>
{
    public override bool Equals(T? x, T? y)
    {
        return ByType.Equal<T>(x!, y!);
    }

    public override int GetHashCode(T obj)
    {
        return ByType.Hash<T>(obj);
    }

    // two of them are the same comparer
    public override bool Equals(object? obj)
    {
        return obj is DefaultEqualityComparer<T>;
    }

    public override int GetHashCode()
    {
        return 17;
    }
}

internal sealed class DelegateEqualityComparer<T> : EqualityComparer<T>
{
    private readonly Func<T?, T?, bool> equals;
    private readonly Func<T, int>? hash;

    internal DelegateEqualityComparer(Func<T?, T?, bool> equals, Func<T, int>? hash)
    {
        this.equals = equals;
        this.hash = hash;
    }

    public override bool Equals(T? x, T? y)
    {
        return equals(x, y);
    }

    public override int GetHashCode(T obj)
    {
        if (hash == null)
            throw new NotSupportedException();
        return hash(obj);
    }
}

public abstract class Comparer<T> : IComparer, IComparer<T>
{
    private static readonly Comparer<T> standard = new DefaultComparer<T>();

    public static Comparer<T> Default
    {
        get { return standard; }
    }

    public static Comparer<T> Create(Comparison<T> comparison)
    {
        if (comparison == null)
            throw new ArgumentNullException("comparison");
        return new ComparisonComparer<T>(comparison);
    }

    public abstract int Compare(T? x, T? y);

    int IComparer.Compare(object? x, object? y)
    {
        if (x == null)
            return y == null ? 0 : -1;
        if (y == null)
            return 1;
        if (x is T tx && y is T ty)
            return Compare(tx, ty);
        throw new ArgumentException("Type of argument is not compatible with the generic comparer.");
    }
}

internal sealed class DefaultComparer<T> : Comparer<T>
{
    public override int Compare(T? x, T? y)
    {
        return ByType.Compare<T>(x!, y!);
    }

    public override bool Equals(object? obj)
    {
        return obj is DefaultComparer<T>;
    }

    public override int GetHashCode()
    {
        return 19;
    }
}

internal sealed class ComparisonComparer<T> : Comparer<T>
{
    private readonly Comparison<T> comparison;

    internal ComparisonComparer(Comparison<T> comparison)
    {
        this.comparison = comparison;
    }

    public override int Compare(T? x, T? y)
    {
        return comparison(x!, y!);
    }
}

public sealed class ReferenceEqualityComparer : IEqualityComparer<object?>, IEqualityComparer
{
    public static ReferenceEqualityComparer Instance { get; } = new ReferenceEqualityComparer();

    private ReferenceEqualityComparer()
    {
    }

    public new bool Equals(object? x, object? y)
    {
        return ReferenceEquals(x, y);
    }

    /// <summary>From the address (the collector never moves an object).</summary>
    public int GetHashCode(object? obj)
    {
        return obj == null ? 0 : (int)(RawObject.AddressOf(obj) >> 4);
    }
}
