// M12's growable list - Platform.CoreLib.List<T>, an ordinary generic class
// (compiled by M12AOT's instantiator like any other: no corlib mapping), in
// the kernel (Process: the process list) and in user programs alike.
//
// Use it by its full name, or with an alias: the projects import
// System.Collections.Generic implicitly, and .NET's List<T> is not compiled
// by M12 (`using PList = Platform.CoreLib.List<int>;`).
//
// Written in the subset the kernel compiles (no ternary, no delegates, no
// LINQ) and with corlib's observable behaviour where it has the member: the
// same results, ArgumentOutOfRangeException for a bad index or count,
// ArgumentException for a negative capacity. It allocates (Add may grow the
// array), so the kernel never uses it in an interrupt, and a list shared by
// several paths is changed under the owner's lock (KLock) - the list itself
// has none.

namespace Platform.CoreLib;

public sealed class List<T>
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

    /// <summary>foreach over the list (pattern-based: no interface involved).
    /// A list changed during the enumeration throws, as corlib's does.</summary>
    public Enumerator GetEnumerator()
    {
        return new Enumerator(this);
    }

    public struct Enumerator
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
    }
}
