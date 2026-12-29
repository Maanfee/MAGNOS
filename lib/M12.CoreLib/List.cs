// System.Collections.Generic.List<T> for Magnos: programs and the kernel
// write List<T> (corlib's, imported implicitly); the instantiator
// (compiler/M12.AOT/Common/Generics/GenericInstantiator.cs, CollectShims) replaces every
// reference to corlib's List`1 - and its nested List`1+Enumerator - with this
// class and binds each member by name and signature. A member corlib has and
// this class does not is a clear compile error
// ("M12.CoreLib does not implement ..."), never a silent stub. On the host CLR
// the same source uses corlib's own List<T> (the test oracle).
//
// Never name this class directly (M12.CoreLib.List<T>): on the CLR that
// is a different type from corlib's.
//
// The generic interfaces corlib's List<T> has (IList<T>, IReadOnlyList<T> and
// their bases) are implemented too: C# lets a List<T> be passed as any of
// them, and Magnos dispatches the call through this class's slots.
//
// User programs get the rest from Bcl/Collections/Generic/ListMore.cs: what
// takes a delegate, a comparer or another collection, and the non-generic IList.
//
// Corlib's observable behaviour: capacity 0, then 4, doubling; the same
// exceptions (ArgumentOutOfRangeException for a bad index / count,
// ArgumentException for a bad range,
// InvalidOperationException when the list changes during foreach). Items
// compare as corlib's EqualityComparer<T>.Default does for them: strings by
// their text, other items by their Equals(object) (Equality.Same).
//
// Written in the subset the kernel compiles (no ternary, no delegates, no
// LINQ). It allocates (Add may grow the array), so the kernel never uses it
// in an interrupt, and a list shared by several paths is changed under the
// owner's lock (KLock) - the list itself has none.

using System.Collections;

namespace M12.CoreLib;

public sealed partial class List<T> : IList<T>, IReadOnlyList<T>
{
    private const int DefaultCapacity = 4;

    private T[] items;
    private int count;
    private int version;        // every change: an enumeration that sees it stops (corlib throws there)

    public List()
    {
        items = new T[0];
    }

    public List(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        items = new T[capacity];
    }

    public int Count
    {
        get { return count; }
    }

    /// <summary>The slots allocated; setting it below Count is an error.</summary>
    public int Capacity
    {
        get { return items.Length; }
        set
        {
            if (value < count)
                throw new ArgumentOutOfRangeException("value");
            if (value != items.Length)
                Resize(value);
        }
    }

    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)count)
                throw new ArgumentOutOfRangeException("index");
            return items[index];
        }
        set
        {
            if ((uint)index >= (uint)count)
                throw new ArgumentOutOfRangeException("index");
            items[index] = value;
            version = version + 1;
        }
    }

    private void Resize(int capacity)
    {
        T[] n = new T[capacity];
        int i = 0;
        while (i < count)
        {
            n[i] = items[i];
            i = i + 1;
        }
        items = n;
    }

    // room for `min` items: the array doubles (4 at first)
    private void Grow(int min)
    {
        int c = items.Length * 2;
        if (c < DefaultCapacity)
            c = DefaultCapacity;
        if (c < min)
            c = min;
        Resize(c);
    }

    /// <summary>At least capacity slots (no shrinking); the new capacity.</summary>
    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        if (items.Length < capacity)
            Grow(capacity);
        return items.Length;
    }

    public void Add(T item)
    {
        if (count == items.Length)
            Grow(count + 1);
        items[count] = item;
        count = count + 1;
        version = version + 1;
    }

    public void Insert(int index, T item)
    {
        if ((uint)index > (uint)count)
            throw new ArgumentOutOfRangeException("index");
        if (count == items.Length)
            Grow(count + 1);
        int i = count;
        while (i > index)
        {
            items[i] = items[i - 1];
            i = i - 1;
        }
        items[index] = item;
        count = count + 1;
        version = version + 1;
    }

    public void RemoveAt(int index)
    {
        if ((uint)index >= (uint)count)
            throw new ArgumentOutOfRangeException("index");
        int i = index;
        while (i < count - 1)
        {
            items[i] = items[i + 1];
            i = i + 1;
        }
        count = count - 1;
        items[count] = default(T)!;      // no stale reference keeps an object alive (the GC)
        version = version + 1;
    }

    public void RemoveRange(int index, int n)
    {
        if (index < 0 || n < 0)
            throw new ArgumentOutOfRangeException("index");
        if (count - index < n)
            throw new ArgumentException("index and count do not denote a valid range");
        if (n == 0)
            return;
        int i = index;
        while (i + n < count)
        {
            items[i] = items[i + n];
            i = i + 1;
        }
        while (i < count)
        {
            items[i] = default(T)!;
            i = i + 1;
        }
        count = count - n;
        version = version + 1;
    }

    public void Clear()
    {
        int i = 0;
        while (i < count)
        {
            items[i] = default(T)!;
            i = i + 1;
        }
        count = 0;
        version = version + 1;
    }

    /// <summary>The first index of an item equal to `item`, or -1.</summary>
    public int IndexOf(T item)
    {
        int i = 0;
        while (i < count)
        {
            if (Equality.Same(items[i], item))
                return i;
            i = i + 1;
        }
        return -1;
    }

    public bool Contains(T item)
    {
        return IndexOf(item) >= 0;
    }

    /// <summary>Removes the first item equal to `item`; false: none.</summary>
    public bool Remove(T item)
    {
        int i = IndexOf(item);
        if (i < 0)
            return false;
        RemoveAt(i);
        return true;
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        if (array == null)
            throw new ArgumentNullException("array");
        if (arrayIndex < 0)
            throw new ArgumentOutOfRangeException("arrayIndex");
        if (array.Length - arrayIndex < count)
            throw new ArgumentException("Destination array was not long enough.");
        int i = 0;
        while (i < count)
        {
            array[arrayIndex + i] = items[i];
            i = i + 1;
        }
    }

    public T[] ToArray()
    {
        T[] a = new T[count];
        int i = 0;
        while (i < count)
        {
            a[i] = items[i];
            i = i + 1;
        }
        return a;
    }

    /// <summary>Reverses the order of the items in place.</summary>
    public void Reverse()
    {
        int i = 0;
        int j = count - 1;
        while (i < j)
        {
            T t = items[i];
            items[i] = items[j];
            items[j] = t;
            i = i + 1;
            j = j - 1;
        }
        version = version + 1;
    }

    /// <summary>foreach over the list (the struct: no allocation). A list
    /// changed during the enumeration throws, as corlib's does.</summary>
    public Enumerator GetEnumerator()
    {
        return new Enumerator(this);
    }

    // ---- the interfaces (corlib's List<T> has them all) ----

    bool ICollection<T>.IsReadOnly
    {
        get { return false; }
    }

    // through an interface: a class enumerator (no boxed struct to dispatch)
    IEnumerator<T> IEnumerable<T>.GetEnumerator()
    {
        return new BoxEnumerator(this);
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return new BoxEnumerator(this);
    }

    public struct Enumerator : IEnumerator<T>
    {
        private readonly List<T> list;
        private readonly int version;
        private int index;
        private T current;

        internal Enumerator(List<T> l)
        {
            list = l;
            version = l.version;
            index = 0;
            current = default(T)!;
        }

        public bool MoveNext()
        {
            if (version != list.version)
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
            if (index < list.count)
            {
                current = list.items[index];
                index = index + 1;
                return true;
            }
            current = default(T)!;
            return false;
        }

        public T Current
        {
            get { return current; }
        }

        object? IEnumerator.Current
        {
            get { return current; }
        }

        void IEnumerator.Reset()
        {
            Restart();
        }

        internal void Restart()
        {
            if (version != list.version)
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
            index = 0;
            current = default(T)!;
        }

        public void Dispose()
        {
        }
    }

    // the enumerator handed out through IEnumerable<T> / IEnumerable
    private sealed class BoxEnumerator : IEnumerator<T>
    {
        private Enumerator e;

        internal BoxEnumerator(List<T> l)
        {
            e = new Enumerator(l);
        }

        public bool MoveNext()
        {
            return e.MoveNext();
        }

        public T Current
        {
            get { return e.Current; }
        }

        object? IEnumerator.Current
        {
            get { return e.Current; }
        }

        public void Reset()
        {
            e.Restart();
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Item equality as corlib's EqualityComparer&lt;T&gt;.Default:
/// null equals only null, otherwise a.Equals(b).</summary>
public static class Equality
{
    public static bool Same<T>(T a, T b)
    {
        if (a == null)
            return b == null;
        if (b == null)
            return false;
        return a.Equals(b);
    }
}
