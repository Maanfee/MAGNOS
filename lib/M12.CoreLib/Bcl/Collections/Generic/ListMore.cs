// The members of List<T> (M12.CoreLib/List.cs) only user programs have:
// those with a delegate, a comparer or a second collection, and the
// non-generic IList (C# roadmap 4.1).

namespace M12.CoreLib;

using System.Collections;
using System.Collections.Generic;
using M12.CoreLib.Bcl;
using M12.CoreLib.Bcl.Collections.ObjectModel;

public sealed partial class List<T> : IList
{
    public List(IEnumerable<T> collection)
    {
        if (collection == null)
            throw new ArgumentNullException("collection");
        if (collection is ICollection<T> c)
        {
            count = c.Count;
            items = new T[count];
            c.CopyTo(items, 0);
            return;
        }
        items = new T[0];
        foreach (T v in collection)
            Add(v);
        version = 0;
    }

    private void Range(int index, int n)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException("index", "Non-negative number required.");
        if (n < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        if (count - index < n)
            throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");
    }

    private static void NotNull(object? o, string name)
    {
        if (o == null)
            throw new ArgumentNullException(name);
    }

    public void AddRange(IEnumerable<T> collection)
    {
        NotNull(collection, "collection");
        if (collection is ICollection<T> c)
        {
            int n = c.Count;
            if (n == 0)
                return;
            if (items.Length - count < n)
                Grow(count + n);
            c.CopyTo(items, count);
            count = count + n;
            version = version + 1;
            return;
        }
        foreach (T v in collection)
            Add(v);
    }

    public void InsertRange(int index, IEnumerable<T> collection)
    {
        NotNull(collection, "collection");
        if ((uint)index > (uint)count)
            throw new ArgumentOutOfRangeException("index", "Index must be within the bounds of the List.");
        if (collection is not ICollection<T> c)
        {
            foreach (T v in collection)
                Insert(index++, v);
            return;
        }
        int n = c.Count;
        if (n == 0)
            return;
        if (items.Length - count < n)
            Grow(count + n);
        if (index < count)
            Bcl.CorlibArray.Copy(items, index, items, index + n, count - index);
        if (c == this)
        {
            Bcl.CorlibArray.Copy(items, 0, items, index, index);
            Bcl.CorlibArray.Copy(items, index + n, items, index * 2, count - index);
        }
        else
            c.CopyTo(items, index);
        count = count + n;
        version = version + 1;
    }

    public int RemoveAll(Predicate<T> match)
    {
        NotNull(match, "match");
        int to = 0;
        while (to < count && !match(items[to]))
            to++;
        if (to >= count)
            return 0;
        for (int from = to + 1; from < count; from++)
            if (!match(items[from]))
                items[to++] = items[from];
        int gone = count - to;
        Bcl.CorlibArray.Clear(items, to, gone);
        count = to;
        version = version + 1;
        return gone;
    }

    public List<T> GetRange(int index, int count)
    {
        Range(index, count);
        List<T> r = new List<T>(count);
        Bcl.CorlibArray.Copy(items, index, r.items, 0, count);
        r.count = count;
        return r;
    }

    public List<T> Slice(int start, int length) { return GetRange(start, length); }
    public ReadOnlyCollection<T> AsReadOnly() { return new ReadOnlyCollection<T>(this); }

    public void CopyTo(T[] array) { CopyTo(array, 0); }

    public void CopyTo(int index, T[] array, int arrayIndex, int count)
    {
        if (this.count - index < count)
            throw new ArgumentException("Offset and length were out of bounds for the array or count is greater than the number of elements from index to the end of the source collection.");
        Bcl.CorlibArray.Copy(items, index, array, arrayIndex, count);
    }

    public T? Find(Predicate<T> match)
    {
        int i = FindIndex(match);
        return i < 0 ? default(T) : items[i];
    }

    public T? FindLast(Predicate<T> match)
    {
        int i = FindLastIndex(match);
        return i < 0 ? default(T) : items[i];
    }

    public List<T> FindAll(Predicate<T> match)
    {
        NotNull(match, "match");
        List<T> r = new List<T>();
        for (int i = 0; i < count; i++)
            if (match(items[i]))
                r.Add(items[i]);
        return r;
    }

    public int FindIndex(Predicate<T> match) { return FindIndex(0, count, match); }
    public int FindIndex(int startIndex, Predicate<T> match) { return FindIndex(startIndex, count - startIndex, match); }

    public int FindIndex(int startIndex, int count, Predicate<T> match)
    {
        if ((uint)startIndex > (uint)this.count)
            throw new ArgumentOutOfRangeException("startIndex", "Index was out of range. Must be non-negative and less than or equal to the size of the collection.");
        if (count < 0 || startIndex > this.count - count)
            throw new ArgumentOutOfRangeException("count", "Count must be positive and count must refer to a location within the string/array/collection.");
        NotNull(match, "match");
        for (int i = startIndex; i < startIndex + count; i++)
            if (match(items[i]))
                return i;
        return -1;
    }

    public int FindLastIndex(Predicate<T> match) { return FindLastIndex(count - 1, count, match); }
    public int FindLastIndex(int startIndex, Predicate<T> match) { return FindLastIndex(startIndex, startIndex + 1, match); }

    public int FindLastIndex(int startIndex, int count, Predicate<T> match)
    {
        NotNull(match, "match");
        if (this.count == 0 ? startIndex != -1 : (uint)startIndex >= (uint)this.count)
            throw new ArgumentOutOfRangeException("startIndex", "Index was out of range. Must be non-negative and less than or equal to the size of the collection.");
        if (count < 0 || startIndex - count + 1 < 0)
            throw new ArgumentOutOfRangeException("count", "Count must be positive and count must refer to a location within the string/array/collection.");
        for (int i = startIndex; i > startIndex - count; i--)
            if (match(items[i]))
                return i;
        return -1;
    }

    public bool Exists(Predicate<T> match) { return FindIndex(match) >= 0; }

    public bool TrueForAll(Predicate<T> match)
    {
        NotNull(match, "match");
        for (int i = 0; i < count; i++)
            if (!match(items[i]))
                return false;
        return true;
    }

    public void ForEach(Action<T> action)
    {
        NotNull(action, "action");
        int v = version;
        for (int i = 0; i < count; i++)
        {
            action(items[i]);
            if (v != version)
                throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
        }
    }

    public List<TOutput> ConvertAll<TOutput>(Converter<T, TOutput> converter)
    {
        NotNull(converter, "converter");
        List<TOutput> r = new List<TOutput>(count);
        for (int i = 0; i < count; i++)
            r.Add(converter(items[i]));
        return r;
    }

    public int IndexOf(T item, int index)
    {
        if (index > count)
            throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than or equal to the size of the collection.");
        return Bcl.CorlibArray.IndexOf<T>(items, item, index, count - index);
    }

    public int IndexOf(T item, int index, int count)
    {
        if (index > this.count)
            throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than or equal to the size of the collection.");
        if (count < 0 || index > this.count - count)
            throw new ArgumentOutOfRangeException("count", "Count must be positive and count must refer to a location within the string/array/collection.");
        return Bcl.CorlibArray.IndexOf<T>(items, item, index, count);
    }

    public int LastIndexOf(T item) { return count == 0 ? -1 : LastIndexOf(item, count - 1, count); }

    public int LastIndexOf(T item, int index)
    {
        if (index >= count)
            throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
        return LastIndexOf(item, index, index + 1);
    }

    public int LastIndexOf(T item, int index, int count)
    {
        if (this.count != 0 && index < 0)
            throw new ArgumentOutOfRangeException("index", "Non-negative number required.");
        if (this.count != 0 && count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        if (this.count == 0)
            return -1;
        if (index >= this.count)
            throw new ArgumentOutOfRangeException("index", "Larger than collection size.");
        if (count > index + 1)
            throw new ArgumentOutOfRangeException("count", "Larger than collection size.");
        return Search.Last<T>(items, item, index, count);
    }

    public int BinarySearch(T item) { return Search.Binary<T>(items, 0, count, item, null); }
    public int BinarySearch(T item, IComparer<T>? comparer) { return Search.Binary<T>(items, 0, count, item, comparer); }

    public int BinarySearch(int index, int count, T item, IComparer<T>? comparer)
    {
        Range(index, count);
        return Search.Binary<T>(items, index, count, item, comparer);
    }

    public void Reverse(int index, int count)
    {
        Range(index, count);
        Search.Reverse<T>(items, index, count);
        version = version + 1;
    }

    public void Sort() { Sort(0, count, null); }
    public void Sort(IComparer<T>? comparer) { Sort(0, count, comparer); }

    public void Sort(int index, int count, IComparer<T>? comparer)
    {
        Range(index, count);
        new Sorter<T>(comparer, null).Sort(items, index, count);
        version = version + 1;
    }

    public void Sort(Comparison<T> comparison)
    {
        NotNull(comparison, "comparison");
        new Sorter<T>(null, comparison).Sort(items, 0, count);
        version = version + 1;
    }

    public void TrimExcess()
    {
        if (count < (int)(items.Length * 0.9))
            Resize(count);
    }

    // ---- the non-generic face

    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }

    void ICollection.CopyTo(Array array, int index)
    {
        if (array == null)
            throw new ArgumentNullException("array");
        Bcl.CorlibArray.Copy(items, 0, array, index, count);
    }

    bool IList.IsFixedSize { get { return false; } }
    bool IList.IsReadOnly { get { return false; } }

    object? IList.this[int index]
    {
        get { return this[index]; }
        set { this[index] = ListOps.Item<T>(value); }
    }

    int IList.Add(object? value)
    {
        Add(ListOps.Item<T>(value));
        return count - 1;
    }

    bool IList.Contains(object? value) { return ListOps.Is<T>(value) && Contains((T)value!); }
    int IList.IndexOf(object? value) { return ListOps.Is<T>(value) ? IndexOf((T)value!) : -1; }
    void IList.Insert(int index, object? value) { Insert(index, ListOps.Item<T>(value)); }

    void IList.Remove(object? value)
    {
        if (ListOps.Is<T>(value))
            Remove((T)value!);
    }
}
