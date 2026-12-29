// Multi-dimensional arrays, T[,] to T[,,,] (C# roadmap 4.4, ECMA-335 II.14.2):
// the runtime's methods of the array type - its constructor, Get, Set, Address -
// that newobj and call name. The instantiator binds them to the methods here
// (GenericInstantiator.ArrayMethod); a unit without this class (the kernel) has
// no such arrays.
//
// An array of rank n is an ordinary array block of all its elements, row by row
// - so Length, the collector, Clone, Copy and InitializeArray need nothing new -
// with its n lengths after the last element (int each, from the next multiple of
// 8). Its type's descriptor has the rank (TypeDescriptorWriter.EmitArrayTypes). Lower
// bounds are 0: C# has no other.

using static M12.Abi.ObjectABI;

namespace M12.CoreLib.Bcl;

#pragma warning disable CS8500        // a pointer to a managed type: the collector never moves an object

public static unsafe class MdArray
{
    /// <summary>The lengths of an array of rank 2 or more.</summary>
    internal static int* Lengths(Array a, int elementSize)
    {
        return (int*)(RawObject.AddressOf(a) + (((long)a.Length * elementSize + 7) & ~7L));
    }

    /// <summary>A zeroed array of the array type `kind`, its lengths not set yet.</summary>
    internal static long Make(long kind, long count, int elementSize, int rank)
    {
        if (count > 0x7FFFFFC7 || count * elementSize > 0x7FFFFF00)
            throw new OutOfMemoryException("Array dimensions exceeded supported range.");
        long bytes = (count * elementSize + 7) & ~7L;
        object block = RawObject.NewRaw(count | kind << 32, (int)bytes + ARR_HEADER + rank * 4, 0);
        return RawObject.AddressOf(block) + ARR_HEADER;
    }

    // n lengths' product; a negative one is newarr's error
    internal static long Count(long a, long b)
    {
        if (a < 0 || b < 0)
            throw new OverflowException();
        long n = a * b;
        return n > 0x7FFFFFC7 ? 0x7FFFFFC8 : n;
    }

    private static void Store<T>(Array a, T* p, int at, T value)
    {
        if (!typeof(T).IsValueType && value != null)
        {
            long want = *(long*)*(uint*)(RawObject.AddressOf(a) + ARR_TYPE);
            if (want != RawObject.DescriptorOf(typeof(T)) && RawObject.IsInstance(value, want) == null)
                throw new ArrayTypeMismatchException("Attempted to access an element as a type incompatible with the array.");
        }
        p[at] = value;
    }

    private static void Exact<T>(Array a)
    {
        if (!typeof(T).IsValueType && *(long*)*(uint*)(RawObject.AddressOf(a) + ARR_TYPE) != RawObject.DescriptorOf(typeof(T)))
            throw new ArrayTypeMismatchException("Attempted to access an element as a type incompatible with the array.");
    }

    // ---- rank 2

    public static T[,] New2<T>(int a, int b)
    {
        long p = Make(RawObject.DescriptorOf(typeof(T[,])), Count(a, b), sizeof(T), 2);
        T[,] made = (T[,])RawObject.ObjectAt(p);
        int* n = Lengths(made, sizeof(T));
        n[0] = a;
        n[1] = b;
        return made;
    }

    private static int Index2<T>(T[,] a, int i, int j)
    {
        int* n = Lengths(a, sizeof(T));
        if ((uint)i >= (uint)n[0] || (uint)j >= (uint)n[1])
            throw new IndexOutOfRangeException();
        return i * n[1] + j;
    }

    public static T Get2<T>(T[,] a, int i, int j) { return ((T*)RawObject.AddressOf(a))[Index2(a, i, j)]; }
    public static void Set2<T>(T[,] a, int i, int j, T value) { Store<T>(a, (T*)RawObject.AddressOf(a), Index2(a, i, j), value); }

    public static ref T Address2<T>(T[,] a, int i, int j)
    {
        Exact<T>(a);
        return ref ((T*)RawObject.AddressOf(a))[Index2(a, i, j)];
    }

    // ---- rank 3

    public static T[,,] New3<T>(int a, int b, int c)
    {
        long p = Make(RawObject.DescriptorOf(typeof(T[,,])), Count(Count(a, b), c), sizeof(T), 3);
        T[,,] made = (T[,,])RawObject.ObjectAt(p);
        int* n = Lengths(made, sizeof(T));
        n[0] = a;
        n[1] = b;
        n[2] = c;
        return made;
    }

    private static int Index3<T>(T[,,] a, int i, int j, int k)
    {
        int* n = Lengths(a, sizeof(T));
        if ((uint)i >= (uint)n[0] || (uint)j >= (uint)n[1] || (uint)k >= (uint)n[2])
            throw new IndexOutOfRangeException();
        return (i * n[1] + j) * n[2] + k;
    }

    public static T Get3<T>(T[,,] a, int i, int j, int k) { return ((T*)RawObject.AddressOf(a))[Index3(a, i, j, k)]; }
    public static void Set3<T>(T[,,] a, int i, int j, int k, T value) { Store<T>(a, (T*)RawObject.AddressOf(a), Index3(a, i, j, k), value); }

    public static ref T Address3<T>(T[,,] a, int i, int j, int k)
    {
        Exact<T>(a);
        return ref ((T*)RawObject.AddressOf(a))[Index3(a, i, j, k)];
    }

    // ---- rank 4

    public static T[,,,] New4<T>(int a, int b, int c, int d)
    {
        long p = Make(RawObject.DescriptorOf(typeof(T[,,,])), Count(Count(Count(a, b), c), d), sizeof(T), 4);
        T[,,,] made = (T[,,,])RawObject.ObjectAt(p);
        int* n = Lengths(made, sizeof(T));
        n[0] = a;
        n[1] = b;
        n[2] = c;
        n[3] = d;
        return made;
    }

    private static int Index4<T>(T[,,,] a, int i, int j, int k, int l)
    {
        int* n = Lengths(a, sizeof(T));
        if ((uint)i >= (uint)n[0] || (uint)j >= (uint)n[1] || (uint)k >= (uint)n[2] || (uint)l >= (uint)n[3])
            throw new IndexOutOfRangeException();
        return ((i * n[1] + j) * n[2] + k) * n[3] + l;
    }

    public static T Get4<T>(T[,,,] a, int i, int j, int k, int l) { return ((T*)RawObject.AddressOf(a))[Index4(a, i, j, k, l)]; }
    public static void Set4<T>(T[,,,] a, int i, int j, int k, int l, T value) { Store<T>(a, (T*)RawObject.AddressOf(a), Index4(a, i, j, k, l), value); }

    public static ref T Address4<T>(T[,,,] a, int i, int j, int k, int l)
    {
        Exact<T>(a);
        return ref ((T*)RawObject.AddressOf(a))[Index4(a, i, j, k, l)];
    }
}
