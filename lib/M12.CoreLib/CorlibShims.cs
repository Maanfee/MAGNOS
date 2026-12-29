// M12's own implementations of the corlib generic VALUE types a unit may use.
//
// M12 has no System.Private.CoreLib: a program compiled by M12AOT runs on the
// object model the compiler itself provides (compiler/M12.AOT/Common/ObjectModel.cs).
// Corlib's generic value types are plain C# code in .NET too - here they are
// M12's: the instantiator (compiler/M12.AOT/Common/Generics/GenericInstantiator.cs)
// replaces every System.Nullable`1 / System.Span`1 / System.ReadOnlySpan`1 of
// a unit that links this file with the type of the same name below, binds
// each member reference by name + signature, and specializes them like any
// other generic type of the unit. A member corlib has and this file does not
// is a clear compile error ("M12.CoreLib does not implement ...").
//
// Linked into M12.User (os/M12.User/M12.User.csproj). Code here follows
// corlib's observable behaviour: the same exceptions, the same results.
//
// `where T : unmanaged` on the spans only lets C# compile the pointer
// arithmetic; the instantiator ignores the constraint for these types (an
// element of a reference type is a pointer-sized slot - sizeof(T) = 8 - and
// M12's collector never moves objects, so a span over an array stays valid).

#nullable enable

namespace M12.CoreLib;

public struct Nullable<T> where T : struct
{
    private bool hasValue;
    internal T value;

    public Nullable(T value)
    {
        this.value = value;
        hasValue = true;
    }

    public bool HasValue
    {
        get { return hasValue; }
    }

    public T Value
    {
        get
        {
            if (!hasValue)
                throw new System.InvalidOperationException();
            return value;
        }
    }

    public T GetValueOrDefault()
    {
        return value;
    }

    public T GetValueOrDefault(T defaultValue)
    {
        if (hasValue)
            return value;
        return defaultValue;
    }

    public override bool Equals(object? other)
    {
        if (!hasValue)
            return other == null;
        if (other == null)
            return false;
        return value.Equals(other);
    }

    public override int GetHashCode()
    {
        if (!hasValue)
            return 0;
        return value.GetHashCode();
    }

    public override string? ToString()
    {
        if (!hasValue)
            return "";
        return value.ToString();
    }

    public static implicit operator Nullable<T>(T value)
    {
        return new Nullable<T>(value);
    }

    public static explicit operator T(Nullable<T> value)
    {
        return value.Value;
    }

    // ECMA boxing of a Nullable: no value -> null, else the boxed T. The
    // instantiator turns `box Nullable<X>` into a call to this.
    public static object? M12Box(Nullable<T> v)
    {
        if (!v.hasValue)
            return null;
        return v.value;
    }

    // `unbox.any Nullable<X>`: null -> no value, else the unboxed T (an
    // InvalidCastException for any other box).
    public static Nullable<T> M12Unbox(object o)
    {
        if (o == null)
            return new Nullable<T>();
        return new Nullable<T>((T)o);
    }
}

// T may hold references: the collector follows an address inside a block, and
// these are only ever locals (C# keeps a span off the heap)
#pragma warning disable CS8500
public unsafe partial struct Span<T>
{
    internal T* _ptr;
    internal int _length;

    public Span(T[] array)
    {
        if (array == null)
        {
            _ptr = null;
            _length = 0;
            return;
        }
        fixed (T* p = array)
        {
            _ptr = p;
        }
        _length = array.Length;
    }

    public Span(T[] array, int start, int length)
    {
        if (array == null)
        {
            if (start != 0 || length != 0)
                throw new System.ArgumentOutOfRangeException();
            _ptr = null;
            _length = 0;
            return;
        }
        if ((uint)start > (uint)array.Length || (uint)length > (uint)(array.Length - start))
            throw new System.ArgumentOutOfRangeException();
        fixed (T* p = array)
        {
            _ptr = p + start;
        }
        _length = length;
    }

    public Span(void* pointer, int length)
    {
        if (length < 0)
            throw new System.ArgumentOutOfRangeException();
        _ptr = (T*)pointer;
        _length = length;
    }

    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_length)
                throw new System.IndexOutOfRangeException();
            return ref _ptr[index];
        }
    }

    public int Length
    {
        get { return _length; }
    }

    public bool IsEmpty
    {
        get { return _length == 0; }
    }

    public static Span<T> Empty
    {
        get { return new Span<T>(); }
    }

    public Span<T> Slice(int start)
    {
        if ((uint)start > (uint)_length)
            throw new System.ArgumentOutOfRangeException();
        return new Span<T>(_ptr + start, _length - start);
    }

    public Span<T> Slice(int start, int length)
    {
        if ((uint)start > (uint)_length || (uint)length > (uint)(_length - start))
            throw new System.ArgumentOutOfRangeException();
        return new Span<T>(_ptr + start, length);
    }

    public void Clear()
    {
        for (int i = 0; i < _length; i++)
            _ptr[i] = default;
    }

    public void Fill(T value)
    {
        for (int i = 0; i < _length; i++)
            _ptr[i] = value;
    }

    public void CopyTo(Span<T> destination)
    {
        if ((uint)_length > (uint)destination._length)
            throw new System.ArgumentException();
        Copy(_ptr, destination._ptr, _length);
    }

    public T[] ToArray()
    {
        var a = new T[_length];
        for (int i = 0; i < _length; i++)
            a[i] = _ptr[i];
        return a;
    }

    public static implicit operator Span<T>(T[] array)
    {
        return new Span<T>(array);
    }

    public static implicit operator ReadOnlySpan<T>(Span<T> span)
    {
        return new ReadOnlySpan<T>(span._ptr, span._length);
    }

    // overlapping ranges copy like memmove (corlib's CopyTo does)
    internal static void Copy(T* from, T* to, int count)
    {
        if (to > from && to < from + count)
        {
            for (int i = count - 1; i >= 0; i--)
                to[i] = from[i];
        }
        else
        {
            for (int i = 0; i < count; i++)
                to[i] = from[i];
        }
    }

    private Span(T* ptr, int length)
    {
        _ptr = ptr;
        _length = length;
    }
}

public unsafe partial struct ReadOnlySpan<T>
{
    internal T* _ptr;
    internal int _length;

    public ReadOnlySpan(T[] array)
    {
        if (array == null)
        {
            _ptr = null;
            _length = 0;
            return;
        }
        fixed (T* p = array)
        {
            _ptr = p;
        }
        _length = array.Length;
    }

    public ReadOnlySpan(T[] array, int start, int length)
    {
        if (array == null)
        {
            if (start != 0 || length != 0)
                throw new System.ArgumentOutOfRangeException();
            _ptr = null;
            _length = 0;
            return;
        }
        if ((uint)start > (uint)array.Length || (uint)length > (uint)(array.Length - start))
            throw new System.ArgumentOutOfRangeException();
        fixed (T* p = array)
        {
            _ptr = p + start;
        }
        _length = length;
    }

    public ReadOnlySpan(void* pointer, int length)
    {
        if (length < 0)
            throw new System.ArgumentOutOfRangeException();
        _ptr = (T*)pointer;
        _length = length;
    }

    /// <summary>One element, where it is (`s + c`: Roslyn passes the character's
    /// address). The collector follows an address inside a block.</summary>
    public ReadOnlySpan(ref readonly T reference)
    {
        fixed (T* p = &reference)
        {
            _ptr = p;
        }
        _length = 1;
    }

    internal ReadOnlySpan(T* ptr, int length)
    {
        _ptr = ptr;
        _length = length;
    }

    public ref readonly T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_length)
                throw new System.IndexOutOfRangeException();
            return ref _ptr[index];
        }
    }

    public int Length
    {
        get { return _length; }
    }

    public bool IsEmpty
    {
        get { return _length == 0; }
    }

    public static ReadOnlySpan<T> Empty
    {
        get { return new ReadOnlySpan<T>(); }
    }

    public ReadOnlySpan<T> Slice(int start)
    {
        if ((uint)start > (uint)_length)
            throw new System.ArgumentOutOfRangeException();
        return new ReadOnlySpan<T>(_ptr + start, _length - start);
    }

    public ReadOnlySpan<T> Slice(int start, int length)
    {
        if ((uint)start > (uint)_length || (uint)length > (uint)(_length - start))
            throw new System.ArgumentOutOfRangeException();
        return new ReadOnlySpan<T>(_ptr + start, length);
    }

    public void CopyTo(Span<T> destination)
    {
        if ((uint)_length > (uint)destination._length)
            throw new System.ArgumentException();
        Span<T>.Copy(_ptr, destination._ptr, _length);
    }

    public T[] ToArray()
    {
        var a = new T[_length];
        for (int i = 0; i < _length; i++)
            a[i] = _ptr[i];
        return a;
    }

    public static implicit operator ReadOnlySpan<T>(T[] array)
    {
        return new ReadOnlySpan<T>(array);
    }
}
