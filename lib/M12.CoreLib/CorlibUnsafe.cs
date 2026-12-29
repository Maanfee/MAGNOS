// Corlib's System.Runtime.CompilerServices.Unsafe and System.Runtime.
// InteropServices.MemoryMarshal members that Roslyn's own helpers call - what
// a `params ReadOnlySpan<T>` call needs (M12.CoreLib/InlineArrays.cs):
//   <PrivateImplementationDetails>.InlineArrayElementRef<TBuffer, TElement>
//       = Unsafe.Add(ref Unsafe.As<TBuffer, TElement>(ref buffer), index)
//   <PrivateImplementationDetails>.InlineArrayAsReadOnlySpan<TBuffer, TElement>
//       = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<TBuffer, TElement>(
//             ref Unsafe.AsRef(in buffer)), length)
// The instantiator (GenericInstantiator.StaticShim) binds each call to the
// method of the same name and signature here.
//
// `unmanaged` only lets C# compile the pointer arithmetic: the instantiator
// does not check it for these methods - an element that is a reference is an
// 8-byte slot (sizeof(T) = 8), and Magnos's collector never moves an object,
// so a pointer into a stack buffer or an array stays valid.

namespace M12.CoreLib;

public static unsafe class CorlibUnsafe
{
    /// <summary>The same location seen as a TTo.</summary>
    public static ref TTo As<TFrom, TTo>(ref TFrom source) where TFrom : unmanaged where TTo : unmanaged
    {
        fixed (TFrom* p = &source)
        {
            return ref *(TTo*)p;
        }
    }

    /// <summary>A read-only location as a writable one (the same address).</summary>
    public static ref T AsRef<T>(ref readonly T source) where T : unmanaged
    {
        fixed (T* p = &source)
        {
            return ref *p;
        }
    }

    /// <summary>The element `elementOffset` places after source (sizeof(T) each).</summary>
    public static ref T Add<T>(ref T source, int elementOffset) where T : unmanaged
    {
        fixed (T* p = &source)
        {
            return ref p[elementOffset];
        }
    }
}

public static unsafe class CorlibMemoryMarshal
{
    /// <summary>A span over `length` elements starting at reference.</summary>
    public static ReadOnlySpan<T> CreateReadOnlySpan<T>(ref readonly T reference, int length) where T : unmanaged
    {
        if (length < 0)
            throw new System.ArgumentOutOfRangeException();
        fixed (T* p = &reference)
        {
            return new ReadOnlySpan<T>(p, length);
        }
    }

    public static Span<T> CreateSpan<T>(ref T reference, int length) where T : unmanaged
    {
        if (length < 0)
            throw new System.ArgumentOutOfRangeException();
        fixed (T* p = &reference)
        {
            return new Span<T>(p, length);
        }
    }
}

/// <summary>R itself, for Magnos: the instantiator decodes Ref&lt;R&gt; as R
/// (GenericInstantiator.Instantiation), so ReadOnlySpan&lt;Ref&lt;string&gt;&gt; in a
/// CorlibX method is corlib's ReadOnlySpan&lt;string&gt; - which C# cannot write
/// with the spans' `unmanaged` constraint. The field only gives C# the size
/// of a reference (8 bytes); Magnos never sees it.</summary>
public struct Ref<R> where R : class
{
    public nint Slot;
}
