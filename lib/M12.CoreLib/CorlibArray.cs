// System.Array members for Magnos (docs/CSharpCompatibility.md 1.6): the
// instantiator binds Array.Empty<T>() to the method here
// (GenericInstantiator.StaticShim, class CorlibArray = System.Array).
//
// One empty array per element type, made on the first call and returned by
// every later one (as corlib's EmptyArray<T>.Value): no allocation after the
// first. Roslyn itself calls Array.Empty<T>() for a `params` call without
// arguments.

namespace M12.CoreLib;

public static class CorlibArray
{
    public static T[] Empty<T>()
    {
        return EmptyArrayOf<T>.Value;
    }
}

internal static class EmptyArrayOf<T>
{
    public static readonly T[] Value = new T[0];
}
