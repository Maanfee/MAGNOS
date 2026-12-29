// Equality, hashing and order of two values of a type parameter, as corlib's
// EqualityComparer<T>.Default and Comparer<T>.Default do it (C# roadmap 4.1.1).
//
// ByType.M<T> is never one method: the instantiator picks the form for the T at
// hand when it compiles the call (GenericInstantiator.Bcl.cs, SelectByType) -
// M_String, M_Nullable, M_Generic (T : IEquatable<T> / IComparable<T>), an
// enum's underlying type - and M<T> below is what is left: a class or struct
// with neither, compared through Object. So nothing is boxed and no type is
// tested at run time. The C# here is what each form does; it never runs on the
// host CLR (the tests use corlib's comparers there: the oracle).

namespace M12.CoreLib.Bcl;

public static class ByType
{
    /// <summary>new T() of a class without a parameterless constructor
    /// (compiler: GenericInstantiator.NoConstructor).</summary>
    public static object NoConstructor()
    {
        throw new MissingMethodException("Cannot dynamically create an instance of the type: no parameterless constructor defined.");
    }

    public static bool Equal<T>(T a, T b)
    {
        if (a == null)
            return b == null;
        if (b == null)
            return false;
        return a.Equals(b);
    }

    public static bool Equal_Generic<T>(T a, T b) where T : IEquatable<T>
    {
        if (a == null)
            return b == null;
        if (b == null)
            return false;
        return a.Equals(b);
    }

    public static bool Equal_String(string a, string b)
    {
        return M12.CoreLib.CorlibString.SameText(a, b);
    }

    public static bool Equal_Nullable<T>(T? a, T? b) where T : struct
    {
        if (!a.HasValue)
            return !b.HasValue;
        if (!b.HasValue)
            return false;
        return Equal<T>(a.GetValueOrDefault(), b.GetValueOrDefault());
    }

    public static int Hash<T>(T a)
    {
        if (a == null)
            return 0;
        return a.GetHashCode();
    }

    public static int Hash_Nullable<T>(T? a) where T : struct
    {
        if (!a.HasValue)
            return 0;
        return Hash<T>(a.GetValueOrDefault());
    }

    /// <summary>Below 0, 0, above 0; null is before everything. Neither value
    /// an IComparable: ArgumentException, as corlib's comparer.</summary>
    public static int Compare<T>(T a, T b)
    {
        return M12.CoreLib.Bcl.Collections.Comparer.Default.Compare(a, b);
    }

    public static int Compare_Generic<T>(T a, T b) where T : IComparable<T>
    {
        if (a == null)
            return b == null ? 0 : -1;
        if (b == null)
            return 1;
        return a.CompareTo(b);
    }

    public static int Compare_String(string a, string b)
    {
        return CorlibString.CompareOrdinal(a, b);
    }

    public static int Compare_Nullable<T>(T? a, T? b) where T : struct
    {
        if (!a.HasValue)
            return b.HasValue ? -1 : 0;
        if (!b.HasValue)
            return 1;
        return Compare<T>(a.GetValueOrDefault(), b.GetValueOrDefault());
    }
}
