// An object seen as the words it is made of, for the few members that work on a
// value whose type is only known at run time (Array.GetValue, a boxed copy).

namespace M12.CoreLib.Bcl;

/// <summary>Intrinsics (compiler/M12.AOT/Common/Intrinsics/Providers/CoreRuntimeIntrinsics.cs):
/// these bodies never run. The collector never moves an object; an address
/// alone keeps none alive.</summary>
internal static class RawObject
{
    internal static long AddressOf(object o) { return 0; }
    internal static long DescriptorOf(Type t) { return 0; }
    internal static Type TypeAt(long descriptor) { return typeof(object); }
    internal static object ObjectAt(long address) { return new object(); }
    internal static Array ArrayAt(long address) { return new int[0]; }
    /// <summary>The program's array types' descriptors, 13 words each: 0 the first, 1 past the last.</summary>
    internal static long ArrayTypes(int end) { return 0; }
    /// <summary>Object.GetHashCode of an object that does not override it.</summary>
    internal static int IdentityHash(object? o) { return 0; }
    /// <summary>A zeroed block of `size` bytes: descriptor, collector layout.</summary>
    internal static object NewRaw(long descriptor, int size, long layout) { return new object(); }
    /// <summary>o when it is an instance of the descriptor's type, else null.</summary>
    internal static object? IsInstance(object o, long descriptor) { return null; }
}
