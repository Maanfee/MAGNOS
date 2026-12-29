// What an array does as a collection (C# roadmap 4.1.2). An array has no table
// of virtual methods: a call through an interface that arrays have looks for an
// array first and then calls the method here (X64CodeGenerator.EmitVirtualTarget,
// BclInterfaces.cs) - `this` is the first parameter. SzArray<T> stands for the
// generic interfaces of any array that is a T[] (string[] is an object[]),
// SzArrayObject for the non-generic ones of every array.

using System.Collections;
using System.Collections.Generic;

namespace M12.CoreLib.Bcl;

internal static class SzArray<T>
{
    internal static IEnumerator<T> IEnumerable1_GetEnumerator(T[] self)
    {
        return new SzArrayEnumerator<T>(self);
    }

    internal static int get_Count(T[] self)
    {
        return self.Length;
    }

    internal static bool get_IsReadOnly(T[] self)
    {
        return true;
    }

    internal static T get_Item(T[] self, int index)
    {
        if ((uint)index >= (uint)self.Length)
            throw new ArgumentOutOfRangeException("index");
        return self[index];
    }

    internal static void set_Item(T[] self, int index, T value)
    {
        if ((uint)index >= (uint)self.Length)
            throw new ArgumentOutOfRangeException("index");
        self[index] = value;
    }

    internal static int IndexOf(T[] self, T item)
    {
        for (int i = 0; i < self.Length; i++)
            if (ByType.Equal<T>(self[i], item))
                return i;
        return -1;
    }

    internal static bool Contains(T[] self, T item)
    {
        return IndexOf(self, item) >= 0;
    }

    internal static void CopyTo(T[] self, T[] array, int arrayIndex)
    {
        if (array == null)
            throw new ArgumentNullException("destinationArray");
        if (arrayIndex < 0)
            throw new ArgumentOutOfRangeException("destinationIndex");
        if (self.Length > array.Length - arrayIndex)
            throw new ArgumentException("Destination array was not long enough.");
        for (int i = 0; i < self.Length; i++)
            array[arrayIndex + i] = self[i];
    }

    internal static void Add(T[] self, T item)
    {
        throw FixedSize();
    }

    internal static void Insert(T[] self, int index, T item)
    {
        throw FixedSize();
    }

    internal static bool Remove(T[] self, T item)
    {
        throw FixedSize();
    }

    internal static void RemoveAt(T[] self, int index)
    {
        throw FixedSize();
    }

    internal static void Clear(T[] self)
    {
        throw new NotSupportedException("Collection is read-only.");
    }

    private static NotSupportedException FixedSize()
    {
        return new NotSupportedException("Collection was of a fixed size.");
    }
}

internal sealed class SzArrayEnumerator<T> : IEnumerator<T>
{
    private readonly T[] array;
    private int index = -1;

    internal SzArrayEnumerator(T[] array)
    {
        this.array = array;
    }

    public bool MoveNext()
    {
        int next = index + 1;
        if ((uint)next >= (uint)array.Length)
        {
            index = array.Length;
            return false;
        }
        index = next;
        return true;
    }

    public T Current
    {
        get
        {
            if ((uint)index >= (uint)array.Length)
                throw new InvalidOperationException(index < 0 ? "Enumeration has not started. Call MoveNext." : "Enumeration already finished.");
            return array[index];
        }
    }

    object? IEnumerator.Current
    {
        get { return Current; }
    }

    public void Reset()
    {
        index = -1;
    }

    public void Dispose()
    {
    }
}

internal static class SzArrayObject
{
    internal static IEnumerator IEnumerable_GetEnumerator(Array self)
    {
        return new ArrayEnumerator(self);
    }

    internal static int get_Count(Array self)
    {
        return self.Length;
    }

    internal static bool get_IsSynchronized(Array self)
    {
        return false;
    }

    internal static object get_SyncRoot(Array self)
    {
        return self;
    }

    internal static void CopyTo(Array self, Array array, int index)
    {
        if (array == null)
            throw new ArgumentNullException("destinationArray");
        CorlibArray.Copy(self, 0, array, index, self.Length);
    }

    internal static bool get_IsReadOnly(Array self)
    {
        return false;
    }

    internal static bool get_IsFixedSize(Array self)
    {
        return true;
    }

    internal static object? get_Item(Array self, int index)
    {
        return CorlibArray.GetValue(self, index);
    }

    internal static void set_Item(Array self, int index, object? value)
    {
        CorlibArray.SetValue(self, value, index);
    }

    internal static int IndexOf(Array self, object? value)
    {
        for (int i = 0; i < self.Length; i++)
            if (object.Equals(CorlibArray.ValueAt(self, i), value))
                return i;
        return -1;
    }

    internal static bool Contains(Array self, object? value)
    {
        return IndexOf(self, value) >= 0;
    }

    internal static int Add(Array self, object? value)
    {
        throw new NotSupportedException("Collection was of a fixed size.");
    }

    internal static void Insert(Array self, int index, object? value)
    {
        throw new NotSupportedException("Collection was of a fixed size.");
    }

    internal static void Remove(Array self, object? value)
    {
        throw new NotSupportedException("Collection was of a fixed size.");
    }

    internal static void RemoveAt(Array self, int index)
    {
        throw new NotSupportedException("Collection was of a fixed size.");
    }

    internal static void Clear(Array self)
    {
        CorlibArray.Clear(self);
    }
}

internal sealed class ArrayEnumerator : IEnumerator
{
    private readonly Array array;
    private int index = -1;

    internal ArrayEnumerator(Array array)
    {
        this.array = array;
    }

    public bool MoveNext()
    {
        if (index >= array.Length)
            return false;
        index = index + 1;
        return index < array.Length;
    }

    public object? Current
    {
        get
        {
            if ((uint)index >= (uint)array.Length)
                throw new InvalidOperationException(index < 0 ? "Enumeration has not started. Call MoveNext." : "Enumeration already finished.");
            return CorlibArray.ValueAt(array, index);
        }
    }

    public void Reset()
    {
        index = -1;
    }
}
