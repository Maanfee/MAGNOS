// System.Collections.ObjectModel: ReadOnlyCollection<T>, a view of a list
// (AggregateException.InnerExceptions, List<T>.AsReadOnly), and Collection<T>.

using System.Collections;
using System.Collections.Generic;

namespace M12.CoreLib.Bcl.Collections.ObjectModel;

public class ReadOnlyCollection<T> : IList<T>, IList, IReadOnlyList<T>
{
    private readonly IList<T> list;

    public ReadOnlyCollection(IList<T> list)
    {
        if (list == null)
            throw new ArgumentNullException("list");
        this.list = list;
    }

    public static ReadOnlyCollection<T> Empty { get; } = new ReadOnlyCollection<T>(new T[0]);

    protected IList<T> Items { get { return list; } }
    public int Count { get { return list.Count; } }
    public T this[int index] { get { return list[index]; } }
    public bool Contains(T value) { return list.Contains(value); }
    public int IndexOf(T value) { return list.IndexOf(value); }
    public void CopyTo(T[] array, int index) { list.CopyTo(array, index); }
    public IEnumerator<T> GetEnumerator() { return list.GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return ((IEnumerable)list).GetEnumerator(); }

    private static NotSupportedException ReadOnly() { return new NotSupportedException("Collection is read-only."); }

    bool ICollection<T>.IsReadOnly { get { return true; } }
    T IList<T>.this[int index]
    {
        get { return list[index]; }
        set { throw ReadOnly(); }
    }
    void ICollection<T>.Add(T value) { throw ReadOnly(); }
    void ICollection<T>.Clear() { throw ReadOnly(); }
    bool ICollection<T>.Remove(T value) { throw ReadOnly(); }
    void IList<T>.Insert(int index, T value) { throw ReadOnly(); }
    void IList<T>.RemoveAt(int index) { throw ReadOnly(); }

    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }
    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<T>(this, array, index); }
    bool IList.IsFixedSize { get { return true; } }
    bool IList.IsReadOnly { get { return true; } }
    object? IList.this[int index]
    {
        get { return list[index]; }
        set { throw ReadOnly(); }
    }
    int IList.Add(object? value) { throw ReadOnly(); }
    void IList.Clear() { throw ReadOnly(); }
    bool IList.Contains(object? value) { return ListOps.Is<T>(value) && Contains((T)value!); }
    int IList.IndexOf(object? value) { return ListOps.Is<T>(value) ? IndexOf((T)value!) : -1; }
    void IList.Insert(int index, object? value) { throw ReadOnly(); }
    void IList.Remove(object? value) { throw ReadOnly(); }
    void IList.RemoveAt(int index) { throw ReadOnly(); }
}

/// <summary>What the non-generic faces of the collections share.</summary>
internal static class ListOps
{
    /// <summary>value can stand in a collection of T.</summary>
    internal static bool Is<T>(object? value)
    {
        return value is T || (value == null && default(T) == null);
    }

    internal static T Item<T>(object? value)
    {
        if (value == null && default(T) != null)
            throw new ArgumentNullException("value");
        if (!Is<T>(value))
            throw new ArgumentException("The value \"" + (value == null ? "" : value.ToString()) + "\" is not of type \"" + typeof(T).ToString() + "\" and cannot be used in this generic collection.", "value");
        return (T)value!;
    }

    internal static void CheckCopy(Array array, int index, int count)
    {
        if (array == null)
            throw new ArgumentNullException("array");
        if (index < 0 || index > array.Length)
            throw new ArgumentOutOfRangeException("index", "Non-negative number required.");
        if (array.Length - index < count)
            throw new ArgumentException("Destination array is not long enough to copy all the items in the collection. Check array index and length.");
    }

    internal static void CopyTo<T>(IReadOnlyCollection<T> from, Array array, int index)
    {
        CheckCopy(array, index, from.Count);
        if (array is T[] a)
        {
            foreach (T v in from)
                a[index++] = v;
            return;
        }
        foreach (T v in from)
            CorlibArray.SetValue(array, v, index++);
    }
}

/// <summary>A list a derived class watches: every change goes through the four
/// virtual methods.</summary>
public class Collection<T> : IList<T>, IList, IReadOnlyList<T>
{
    private readonly IList<T> items;

    public Collection()
    {
        items = new System.Collections.Generic.List<T>();
    }

    public Collection(IList<T> list)
    {
        if (list == null)
            throw new ArgumentNullException("list");
        items = list;
    }

    protected IList<T> Items { get { return items; } }
    public int Count { get { return items.Count; } }

    private void Fixed()
    {
        if (items.IsReadOnly)
            throw new NotSupportedException("Collection is read-only.");
    }

    public T this[int index]
    {
        get { return items[index]; }
        set
        {
            Fixed();
            if ((uint)index >= (uint)items.Count)
                throw new ArgumentOutOfRangeException("index");
            SetItem(index, value);
        }
    }

    public void Add(T item)
    {
        Fixed();
        InsertItem(items.Count, item);
    }

    public void Clear()
    {
        Fixed();
        ClearItems();
    }

    public void Insert(int index, T item)
    {
        Fixed();
        if ((uint)index > (uint)items.Count)
            throw new ArgumentOutOfRangeException("index");
        InsertItem(index, item);
    }

    public bool Remove(T item)
    {
        Fixed();
        int i = items.IndexOf(item);
        if (i < 0)
            return false;
        RemoveItem(i);
        return true;
    }

    public void RemoveAt(int index)
    {
        Fixed();
        if ((uint)index >= (uint)items.Count)
            throw new ArgumentOutOfRangeException("index");
        RemoveItem(index);
    }

    public bool Contains(T item) { return items.Contains(item); }
    public int IndexOf(T item) { return items.IndexOf(item); }
    public void CopyTo(T[] array, int index) { items.CopyTo(array, index); }
    public IEnumerator<T> GetEnumerator() { return items.GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return ((IEnumerable)items).GetEnumerator(); }

    protected virtual void ClearItems() { items.Clear(); }
    protected virtual void InsertItem(int index, T item) { items.Insert(index, item); }
    protected virtual void RemoveItem(int index) { items.RemoveAt(index); }
    protected virtual void SetItem(int index, T item) { items[index] = item; }

    bool ICollection<T>.IsReadOnly { get { return items.IsReadOnly; } }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }
    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<T>(this, array, index); }
    bool IList.IsFixedSize { get { return items.IsReadOnly; } }
    bool IList.IsReadOnly { get { return items.IsReadOnly; } }
    object? IList.this[int index]
    {
        get { return items[index]; }
        set { this[index] = ListOps.Item<T>(value); }
    }
    int IList.Add(object? value)
    {
        Add(ListOps.Item<T>(value));
        return Count - 1;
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
