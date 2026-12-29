// System.Collections.Generic: SortedSet<T>, SortedDictionary<TKey, TValue> (one
// balanced tree, AVL) and SortedList<TKey, TValue> (two arrays) - C# roadmap 4.1.

namespace M12.CoreLib.Bcl.Collections.Generic;

using System.Collections;
using System.Collections.Generic;
using M12.CoreLib.Bcl.Collections.ObjectModel;

internal sealed class TreeNode<T>
{
    internal T Item;
    internal TreeNode<T>? Left;
    internal TreeNode<T>? Right;
    internal int Height = 1;

    internal TreeNode(T item) { Item = item; }
}

/// <summary>The items of a sorted set and of every view of it.</summary>
internal sealed class Tree<T>
{
    internal TreeNode<T>? Root;
    internal int Count;
    internal int Version;
    internal readonly IComparer<T> Order;

    private bool changed;           // the last insert / remove did something

    internal Tree(IComparer<T> order) { Order = order; }

    private static int H(TreeNode<T>? n) { return n == null ? 0 : n.Height; }

    private static void Measure(TreeNode<T> n)
    {
        int l = H(n.Left);
        int r = H(n.Right);
        n.Height = (l > r ? l : r) + 1;
    }

    private static TreeNode<T> RotateRight(TreeNode<T> n)
    {
        TreeNode<T> l = n.Left!;
        n.Left = l.Right;
        l.Right = n;
        Measure(n);
        Measure(l);
        return l;
    }

    private static TreeNode<T> RotateLeft(TreeNode<T> n)
    {
        TreeNode<T> r = n.Right!;
        n.Right = r.Left;
        r.Left = n;
        Measure(n);
        Measure(r);
        return r;
    }

    private static TreeNode<T> Balance(TreeNode<T> n)
    {
        int d = H(n.Left) - H(n.Right);
        if (d > 1)
        {
            if (H(n.Left!.Left) < H(n.Left.Right))
                n.Left = RotateLeft(n.Left);
            return RotateRight(n);
        }
        if (d < -1)
        {
            if (H(n.Right!.Right) < H(n.Right.Left))
                n.Right = RotateRight(n.Right);
            return RotateLeft(n);
        }
        Measure(n);
        return n;
    }

    internal TreeNode<T>? Find(T item)
    {
        TreeNode<T>? n = Root;
        while (n != null)
        {
            int c = Order.Compare(item, n.Item);
            if (c == 0)
                return n;
            n = c < 0 ? n.Left : n.Right;
        }
        return null;
    }

    internal bool Add(T item)
    {
        changed = false;
        Root = Insert(Root, item);
        if (!changed)
            return false;
        Count++;
        Version++;
        return true;
    }

    private TreeNode<T> Insert(TreeNode<T>? n, T item)
    {
        if (n == null)
        {
            changed = true;
            return new TreeNode<T>(item);
        }
        int c = Order.Compare(item, n.Item);
        if (c == 0)
            return n;
        if (c < 0)
            n.Left = Insert(n.Left, item);
        else
            n.Right = Insert(n.Right, item);
        return changed ? Balance(n) : n;
    }

    internal bool Remove(T item)
    {
        changed = false;
        Root = Delete(Root, item);
        if (!changed)
            return false;
        Count--;
        Version++;
        return true;
    }

    private TreeNode<T>? Delete(TreeNode<T>? n, T item)
    {
        if (n == null)
            return null;
        int c = Order.Compare(item, n.Item);
        if (c < 0)
            n.Left = Delete(n.Left, item);
        else if (c > 0)
            n.Right = Delete(n.Right, item);
        else
        {
            changed = true;
            if (n.Left == null)
                return n.Right;
            if (n.Right == null)
                return n.Left;
            TreeNode<T>? rest = TakeFirst(n.Right, out TreeNode<T> next);
            next.Left = n.Left;
            next.Right = rest;
            return Balance(next);
        }
        return changed ? Balance(n) : n;
    }

    private static TreeNode<T>? TakeFirst(TreeNode<T> n, out TreeNode<T> first)
    {
        if (n.Left == null)
        {
            first = n;
            return n.Right;
        }
        n.Left = TakeFirst(n.Left, out first);
        return Balance(n);
    }

    internal void Clear()
    {
        Root = null;
        Count = 0;
        Version++;
    }

    /// <summary>A balanced tree of items already in order, without doubles.</summary>
    internal void Build(T[] items, int n)
    {
        Root = Build(items, 0, n);
        Count = n;
        Version++;
    }

    private static TreeNode<T>? Build(T[] items, int from, int to)
    {
        if (from >= to)
            return null;
        int m = from + ((to - from) >> 1);
        TreeNode<T> n = new TreeNode<T>(items[m]);
        n.Left = Build(items, from, m);
        n.Right = Build(items, m + 1, to);
        Measure(n);
        return n;
    }
}

/// <summary>A set in order; a view of one (GetViewBetween) shares its tree and
/// has bounds.</summary>
public class SortedSet<T> : ISet<T>, ICollection<T>, ICollection, IReadOnlyCollection<T>, IReadOnlySet<T>
{
    internal readonly Tree<T> tree;
    private readonly bool hasLow;
    private readonly bool hasHigh;
    private readonly T low = default!;
    private readonly T high = default!;

    public SortedSet() : this((IComparer<T>?)null) { }

    public SortedSet(IComparer<T>? comparer)
    {
        tree = new Tree<T>(comparer ?? Comparer<T>.Default);
    }

    public SortedSet(IEnumerable<T> collection) : this(collection, null) { }

    public SortedSet(IEnumerable<T> collection, IComparer<T>? comparer) : this(comparer)
    {
        if (collection == null)
            throw new ArgumentNullException("collection");
        T[] a = new List<T>(collection).ToArray();
        if (a.Length == 0)
            return;
        CorlibArray.Sort<T>(a, tree.Order);
        int n = 1;
        for (int i = 1; i < a.Length; i++)
            if (tree.Order.Compare(a[i], a[i - 1]) != 0)
                a[n++] = a[i];
        tree.Build(a, n);
    }

    private SortedSet(Tree<T> tree, bool hasLow, T low, bool hasHigh, T high)
    {
        this.tree = tree;
        this.hasLow = hasLow;
        this.low = low;
        this.hasHigh = hasHigh;
        this.high = high;
    }

    private bool View { get { return hasLow || hasHigh; } }
    private bool Below(T v) { return hasLow && tree.Order.Compare(v, low) < 0; }
    private bool Above(T v) { return hasHigh && tree.Order.Compare(v, high) > 0; }
    private bool Inside(T v) { return !Below(v) && !Above(v); }

    public IComparer<T> Comparer { get { return tree.Order; } }
    bool ICollection<T>.IsReadOnly { get { return false; } }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }

    public int Count
    {
        get
        {
            if (!View)
                return tree.Count;
            int n = 0;
            Enumerator e = GetEnumerator();
            while (e.MoveNext())
                n++;
            return n;
        }
    }

    public T? Min
    {
        get
        {
            Enumerator e = GetEnumerator();
            return e.MoveNext() ? e.Current : default;
        }
    }

    public T? Max
    {
        get
        {
            Enumerator e = new Enumerator(this, true);
            return e.MoveNext() ? e.Current : default;
        }
    }

    public bool Add(T item)
    {
        if (!Inside(item))
            throw new ArgumentOutOfRangeException("item");
        return tree.Add(item);
    }

    void ICollection<T>.Add(T item) { Add(item); }
    public bool Remove(T item) { return Inside(item) && tree.Remove(item); }
    public bool Contains(T item) { return Inside(item) && tree.Find(item) != null; }

    public bool TryGetValue(T equalValue, out T actualValue)
    {
        TreeNode<T>? n = Inside(equalValue) ? tree.Find(equalValue) : null;
        actualValue = n == null ? default! : n.Item;
        return n != null;
    }

    public void Clear()
    {
        if (!View)
        {
            tree.Clear();
            return;
        }
        T[] a = ToArray();
        for (int i = 0; i < a.Length; i++)
            tree.Remove(a[i]);
    }

    public int RemoveWhere(Predicate<T> match)
    {
        if (match == null)
            throw new ArgumentNullException("match");
        T[] a = ToArray();
        int n = 0;
        for (int i = a.Length - 1; i >= 0; i--)
            if (match(a[i]) && tree.Remove(a[i]))
                n++;
        return n;
    }

    private T[] ToArray()
    {
        T[] a = new T[Count];
        int i = 0;
        foreach (T v in this)
            a[i++] = v;
        return a;
    }

    public void CopyTo(T[] array) { CopyTo(array, 0, Count); }
    public void CopyTo(T[] array, int index) { CopyTo(array, index, Count); }

    public void CopyTo(T[] array, int index, int count)
    {
        if (array == null)
            throw new ArgumentNullException("array");
        if (index < 0)
            throw new ArgumentOutOfRangeException("index", "Non-negative number required.");
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        if (count > array.Length - index)
            throw new ArgumentException("Destination array is not long enough to copy all the items in the collection. Check array index and length.");
        Enumerator e = GetEnumerator();
        while (count-- > 0 && e.MoveNext())
            array[index++] = e.Current;
    }

    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<T>(this, array, index); }

    public SortedSet<T> GetViewBetween(T? lowerValue, T? upperValue)
    {
        if (tree.Order.Compare(lowerValue!, upperValue!) > 0)
            throw new ArgumentException("Must be less than or equal to upperValue.", "lowerValue");
        if (Below(lowerValue!))
            throw new ArgumentOutOfRangeException("lowerValue");
        if (Above(upperValue!))
            throw new ArgumentOutOfRangeException("upperValue");
        return new SortedSet<T>(tree, true, lowerValue!, true, upperValue!);
    }

    public IEnumerable<T> Reverse()
    {
        Enumerator e = new Enumerator(this, true);
        while (e.MoveNext())
            yield return e.Current;
    }

    // ---- sets

    private static void NotNull(object? other)
    {
        if (other == null)
            throw new ArgumentNullException("other");
    }

    private SortedSet<T> Sorted(IEnumerable<T> other)
    {
        return other as SortedSet<T> is { } s && s.Comparer.Equals(Comparer) ? s : new SortedSet<T>(other, Comparer);
    }

    public void UnionWith(IEnumerable<T> other)
    {
        NotNull(other);
        if (other == this)
            return;
        foreach (T v in other)
            Add(v);
    }

    public void ExceptWith(IEnumerable<T> other)
    {
        NotNull(other);
        if (other == this)
        {
            Clear();
            return;
        }
        foreach (T v in other)
            Remove(v);
    }

    public void IntersectWith(IEnumerable<T> other)
    {
        NotNull(other);
        if (other == this)
            return;
        SortedSet<T> o = Sorted(other);
        T[] a = ToArray();
        for (int i = 0; i < a.Length; i++)
            if (!o.Contains(a[i]))
                tree.Remove(a[i]);
    }

    public void SymmetricExceptWith(IEnumerable<T> other)
    {
        NotNull(other);
        if (other == this)
        {
            Clear();
            return;
        }
        foreach (T v in Sorted(other).ToArray())
            if (!Remove(v))
                Add(v);
    }

    public bool IsSubsetOf(IEnumerable<T> other)
    {
        NotNull(other);
        SortedSet<T> o = Sorted(other);
        foreach (T v in this)
            if (!o.Contains(v))
                return false;
        return true;
    }

    public bool IsSupersetOf(IEnumerable<T> other)
    {
        NotNull(other);
        foreach (T v in other)
            if (!Contains(v))
                return false;
        return true;
    }

    public bool IsProperSubsetOf(IEnumerable<T> other)
    {
        NotNull(other);
        SortedSet<T> o = Sorted(other);
        return Count < o.Count && IsSubsetOf(o);
    }

    public bool IsProperSupersetOf(IEnumerable<T> other)
    {
        NotNull(other);
        SortedSet<T> o = Sorted(other);
        return Count > o.Count && IsSupersetOf(o);
    }

    public bool SetEquals(IEnumerable<T> other)
    {
        NotNull(other);
        SortedSet<T> o = Sorted(other);
        return Count == o.Count && IsSubsetOf(o);
    }

    public bool Overlaps(IEnumerable<T> other)
    {
        NotNull(other);
        foreach (T v in other)
            if (Contains(v))
                return true;
        return false;
    }

    public Enumerator GetEnumerator() { return new Enumerator(this, false); }
    IEnumerator<T> IEnumerable<T>.GetEnumerator() { return new Enumerator(this, false); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this, false); }

    public struct Enumerator : IEnumerator<T>
    {
        private readonly SortedSet<T> set;
        private readonly Tree<T> tree;
        private readonly int version;
        private readonly bool backwards;
        private readonly TreeNode<T>[] path;        // the nodes still to be visited, the next on top
        private int depth;
        private TreeNode<T>? current;

        internal Enumerator(SortedSet<T> set, bool backwards)
        {
            this.set = set;
            this.backwards = backwards;
            tree = set.tree;
            version = tree.Version;
            path = new TreeNode<T>[tree.Root == null ? 0 : tree.Root.Height];
            depth = 0;
            current = null;
            Push(tree.Root);
        }

        // down to the first item that follows
        private void Push(TreeNode<T>? n)
        {
            while (n != null)
            {
                TreeNode<T>? near = backwards ? n.Right : n.Left;
                TreeNode<T>? far = backwards ? n.Left : n.Right;
                if (set.Below(n.Item))
                    n = n.Right;
                else if (set.Above(n.Item))
                    n = n.Left;
                else
                {
                    path[depth++] = n;
                    n = near;
                }
            }
        }

        public bool MoveNext()
        {
            if (version != tree.Version)
                throw Changed.During();
            if (depth == 0)
            {
                current = null;
                return false;
            }
            depth--;
            current = path[depth];
            path[depth] = null!;
            Push(backwards ? current.Left : current.Right);
            return true;
        }

        public T Current { get { return current == null ? default! : current.Item; } }

        object? IEnumerator.Current
        {
            get
            {
                if (current == null)
                    throw Changed.Outside();
                return current.Item;
            }
        }

        void IEnumerator.Reset()
        {
            if (version != tree.Version)
                throw Changed.During();
            depth = 0;
            current = null;
            Push(tree.Root);
        }

        public void Dispose()
        {
        }
    }
}

internal sealed class KeyOrder<TKey, TValue> : IComparer<KeyValuePair<TKey, TValue>>
{
    internal readonly IComparer<TKey> Keys;

    internal KeyOrder(IComparer<TKey>? keys) { Keys = keys ?? Comparer<TKey>.Default; }

    public int Compare(KeyValuePair<TKey, TValue> x, KeyValuePair<TKey, TValue> y) { return Keys.Compare(x.Key, y.Key); }
}

public class SortedDictionary<TKey, TValue> : IDictionary<TKey, TValue>, IDictionary, IReadOnlyDictionary<TKey, TValue> where TKey : notnull
{
    private readonly SortedSet<KeyValuePair<TKey, TValue>> set;
    private KeyCollection? keys;
    private ValueCollection? values;

    public SortedDictionary() : this((IComparer<TKey>?)null) { }

    public SortedDictionary(IComparer<TKey>? comparer)
    {
        set = new SortedSet<KeyValuePair<TKey, TValue>>(new KeyOrder<TKey, TValue>(comparer));
    }

    public SortedDictionary(IDictionary<TKey, TValue> dictionary) : this(dictionary, null) { }

    public SortedDictionary(IDictionary<TKey, TValue> dictionary, IComparer<TKey>? comparer) : this(comparer)
    {
        if (dictionary == null)
            throw new ArgumentNullException("dictionary");
        foreach (KeyValuePair<TKey, TValue> p in dictionary)
            Add(p.Key, p.Value);
    }

    private TreeNode<KeyValuePair<TKey, TValue>>? Find(TKey key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        return set.tree.Find(new KeyValuePair<TKey, TValue>(key, default!));
    }

    public int Count { get { return set.tree.Count; } }
    public IComparer<TKey> Comparer { get { return ((KeyOrder<TKey, TValue>)set.Comparer).Keys; } }
    public KeyCollection Keys { get { return keys ??= new KeyCollection(this); } }
    public ValueCollection Values { get { return values ??= new ValueCollection(this); } }

    public TValue this[TKey key]
    {
        get
        {
            TreeNode<KeyValuePair<TKey, TValue>>? n = Find(key);
            if (n == null)
                throw new KeyNotFoundException("The given key '" + key.ToString() + "' was not present in the dictionary.");
            return n.Item.Value;
        }
        set
        {
            TreeNode<KeyValuePair<TKey, TValue>>? n = Find(key);
            if (n == null)
                set.Add(new KeyValuePair<TKey, TValue>(key, value));
            else
            {
                n.Item = new KeyValuePair<TKey, TValue>(n.Item.Key, value);
                set.tree.Version++;
            }
        }
    }

    public void Add(TKey key, TValue value)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        if (!set.Add(new KeyValuePair<TKey, TValue>(key, value)))
            throw new ArgumentException("An item with the same key has already been added. Key: [" + key.ToString() + ", " + TupleText.Of(value) + "]");
    }

    public bool ContainsKey(TKey key) { return Find(key) != null; }

    public bool ContainsValue(TValue value)
    {
        foreach (KeyValuePair<TKey, TValue> p in set)
            if (ByType.Equal<TValue>(p.Value, value))
                return true;
        return false;
    }

    public bool TryGetValue(TKey key, out TValue value)
    {
        TreeNode<KeyValuePair<TKey, TValue>>? n = Find(key);
        value = n == null ? default! : n.Item.Value;
        return n != null;
    }

    public bool Remove(TKey key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        return set.Remove(new KeyValuePair<TKey, TValue>(key, default!));
    }

    public void Clear() { set.Clear(); }
    public void CopyTo(KeyValuePair<TKey, TValue>[] array, int index) { set.CopyTo(array, index); }

    public Enumerator GetEnumerator() { return new Enumerator(this, false); }
    IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() { return new Enumerator(this, false); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this, false); }
    IDictionaryEnumerator IDictionary.GetEnumerator() { return new Enumerator(this, true); }

    bool ICollection<KeyValuePair<TKey, TValue>>.IsReadOnly { get { return false; } }
    void ICollection<KeyValuePair<TKey, TValue>>.Add(KeyValuePair<TKey, TValue> pair) { Add(pair.Key, pair.Value); }
    bool ICollection<KeyValuePair<TKey, TValue>>.Contains(KeyValuePair<TKey, TValue> pair) { return TryGetValue(pair.Key, out TValue v) && ByType.Equal<TValue>(v, pair.Value); }
    bool ICollection<KeyValuePair<TKey, TValue>>.Remove(KeyValuePair<TKey, TValue> pair)
    {
        return TryGetValue(pair.Key, out TValue v) && ByType.Equal<TValue>(v, pair.Value) && Remove(pair.Key);
    }

    ICollection<TKey> IDictionary<TKey, TValue>.Keys { get { return Keys; } }
    ICollection<TValue> IDictionary<TKey, TValue>.Values { get { return Values; } }
    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys { get { return Keys; } }
    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values { get { return Values; } }

    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }
    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<KeyValuePair<TKey, TValue>>(set, array, index); }
    bool IDictionary.IsFixedSize { get { return false; } }
    bool IDictionary.IsReadOnly { get { return false; } }
    ICollection IDictionary.Keys { get { return Keys; } }
    ICollection IDictionary.Values { get { return Values; } }

    private static TKey KeyOf(object key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        return ListOps.Item<TKey>(key);
    }

    object? IDictionary.this[object key]
    {
        get
        {
            if (key == null)
                throw new ArgumentNullException("key");
            return key is TKey k && TryGetValue(k, out TValue v) ? v : null;
        }
        set { this[KeyOf(key)] = ListOps.Item<TValue>(value); }
    }

    void IDictionary.Add(object key, object? value) { Add(KeyOf(key), ListOps.Item<TValue>(value)); }

    bool IDictionary.Contains(object key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        return key is TKey k && ContainsKey(k);
    }

    void IDictionary.Remove(object key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        if (key is TKey k)
            Remove(k);
    }

    public struct Enumerator : IEnumerator<KeyValuePair<TKey, TValue>>, IDictionaryEnumerator
    {
        private SortedSet<KeyValuePair<TKey, TValue>>.Enumerator e;
        private readonly SortedDictionary<TKey, TValue> d;
        private readonly bool asEntries;
        private bool on;

        internal Enumerator(SortedDictionary<TKey, TValue> dictionary, bool asEntries)
        {
            d = dictionary;
            e = d.set.GetEnumerator();
            this.asEntries = asEntries;
            on = false;
        }

        public bool MoveNext()
        {
            on = e.MoveNext();
            return on;
        }

        public KeyValuePair<TKey, TValue> Current { get { return e.Current; } }

        public void Dispose()
        {
        }

        private KeyValuePair<TKey, TValue> Checked()
        {
            if (!on)
                throw Changed.Outside();
            return e.Current;
        }

        object? IEnumerator.Current
        {
            get
            {
                KeyValuePair<TKey, TValue> p = Checked();
                if (asEntries)
                    return new DictionaryEntry(p.Key, p.Value);
                return p;
            }
        }

        void IEnumerator.Reset()
        {
            e = d.set.GetEnumerator();
            on = false;
        }

        DictionaryEntry IDictionaryEnumerator.Entry { get { return new DictionaryEntry(Checked().Key, Checked().Value); } }
        object IDictionaryEnumerator.Key { get { return Checked().Key; } }
        object? IDictionaryEnumerator.Value { get { return Checked().Value; } }
    }

    public sealed class KeyCollection : ICollection<TKey>, ICollection, IReadOnlyCollection<TKey>
    {
        private readonly SortedDictionary<TKey, TValue> d;

        public KeyCollection(SortedDictionary<TKey, TValue> dictionary)
        {
            if (dictionary == null)
                throw new ArgumentNullException("dictionary");
            d = dictionary;
        }

        public int Count { get { return d.Count; } }
        public bool Contains(TKey item) { return d.ContainsKey(item); }

        public void CopyTo(TKey[] array, int index)
        {
            ListOps.CheckCopy(array, index, Count);
            foreach (KeyValuePair<TKey, TValue> p in d.set)
                array[index++] = p.Key;
        }

        public Enumerator GetEnumerator() { return new Enumerator(d); }
        IEnumerator<TKey> IEnumerable<TKey>.GetEnumerator() { return new Enumerator(d); }
        IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(d); }

        private static NotSupportedException Fixed() { return new NotSupportedException("Mutating a key collection derived from a dictionary is not allowed."); }

        bool ICollection<TKey>.IsReadOnly { get { return true; } }
        void ICollection<TKey>.Add(TKey item) { throw Fixed(); }
        void ICollection<TKey>.Clear() { throw Fixed(); }
        bool ICollection<TKey>.Remove(TKey item) { throw Fixed(); }
        bool ICollection.IsSynchronized { get { return false; } }
        object ICollection.SyncRoot { get { return d; } }
        void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<TKey>(this, array, index); }

        public struct Enumerator : IEnumerator<TKey>
        {
            private SortedDictionary<TKey, TValue>.Enumerator e;

            internal Enumerator(SortedDictionary<TKey, TValue> d) { e = d.GetEnumerator(); }

            public bool MoveNext() { return e.MoveNext(); }
            public TKey Current { get { return e.Current.Key; } }
            object? IEnumerator.Current { get { return ((IDictionaryEnumerator)e).Key; } }
            void IEnumerator.Reset() { ((IEnumerator)e).Reset(); }
            public void Dispose() { }
        }
    }

    public sealed class ValueCollection : ICollection<TValue>, ICollection, IReadOnlyCollection<TValue>
    {
        private readonly SortedDictionary<TKey, TValue> d;

        public ValueCollection(SortedDictionary<TKey, TValue> dictionary)
        {
            if (dictionary == null)
                throw new ArgumentNullException("dictionary");
            d = dictionary;
        }

        public int Count { get { return d.Count; } }

        public void CopyTo(TValue[] array, int index)
        {
            ListOps.CheckCopy(array, index, Count);
            foreach (KeyValuePair<TKey, TValue> p in d.set)
                array[index++] = p.Value;
        }

        public Enumerator GetEnumerator() { return new Enumerator(d); }
        IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() { return new Enumerator(d); }
        IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(d); }

        private static NotSupportedException Fixed() { return new NotSupportedException("Mutating a value collection derived from a dictionary is not allowed."); }

        bool ICollection<TValue>.IsReadOnly { get { return true; } }
        bool ICollection<TValue>.Contains(TValue item) { return d.ContainsValue(item); }
        void ICollection<TValue>.Add(TValue item) { throw Fixed(); }
        void ICollection<TValue>.Clear() { throw Fixed(); }
        bool ICollection<TValue>.Remove(TValue item) { throw Fixed(); }
        bool ICollection.IsSynchronized { get { return false; } }
        object ICollection.SyncRoot { get { return d; } }
        void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<TValue>(this, array, index); }

        public struct Enumerator : IEnumerator<TValue>
        {
            private SortedDictionary<TKey, TValue>.Enumerator e;

            internal Enumerator(SortedDictionary<TKey, TValue> d) { e = d.GetEnumerator(); }

            public bool MoveNext() { return e.MoveNext(); }
            public TValue Current { get { return e.Current.Value; } }
            object? IEnumerator.Current { get { return ((IDictionaryEnumerator)e).Value; } }
            void IEnumerator.Reset() { ((IEnumerator)e).Reset(); }
            public void Dispose() { }
        }
    }
}

/// <summary>Keys and values in two sorted arrays; also by index.</summary>
public class SortedList<TKey, TValue> : IDictionary<TKey, TValue>, IReadOnlyDictionary<TKey, TValue>, IDictionary where TKey : notnull
{
    private TKey[] keys = new TKey[0];
    private TValue[] values = new TValue[0];
    private int size;
    private int version;
    private readonly IComparer<TKey> order;

    public SortedList() : this(0, null) { }
    public SortedList(int capacity) : this(capacity, null) { }
    public SortedList(IComparer<TKey>? comparer) : this(0, comparer) { }

    public SortedList(int capacity, IComparer<TKey>? comparer)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity", "Non-negative number required.");
        order = comparer ?? Comparer<TKey>.Default;
        if (capacity > 0)
            Capacity = capacity;
    }

    public SortedList(IDictionary<TKey, TValue> dictionary) : this(dictionary, null) { }

    public SortedList(IDictionary<TKey, TValue> dictionary, IComparer<TKey>? comparer) : this(dictionary == null ? 0 : dictionary.Count, comparer)
    {
        if (dictionary == null)
            throw new ArgumentNullException("dictionary");
        foreach (KeyValuePair<TKey, TValue> p in dictionary)
            Add(p.Key, p.Value);
    }

    public int Count { get { return size; } }
    public IComparer<TKey> Comparer { get { return order; } }

    public int Capacity
    {
        get { return keys.Length; }
        set
        {
            if (value < size)
                throw new ArgumentOutOfRangeException("value", "capacity was less than the current size.");
            CorlibArray.Resize<TKey>(ref keys!, value);
            CorlibArray.Resize<TValue>(ref values!, value);
        }
    }

    public IList<TKey> Keys { get { return new Side<TKey>(this, keys, 0); } }
    public IList<TValue> Values { get { return new Side<TValue>(this, values, 1); } }

    private void Insert(int index, TKey key, TValue value)
    {
        if (size == keys.Length)
            Capacity = size == 0 ? 4 : size * 2;
        if (index < size)
        {
            CorlibArray.Copy(keys, index, keys, index + 1, size - index);
            CorlibArray.Copy(values, index, values, index + 1, size - index);
        }
        keys[index] = key;
        values[index] = value;
        size++;
        version++;
    }

    private int Slot(TKey key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        return Search.Binary<TKey>(keys, 0, size, key, order);
    }

    public void Add(TKey key, TValue value)
    {
        int i = Slot(key);
        if (i >= 0)
            throw new ArgumentException("An item with the same key has already been added. Key: " + key.ToString(), "key");
        Insert(~i, key, value);
    }

    public int IndexOfKey(TKey key)
    {
        int i = Slot(key);
        return i < 0 ? -1 : i;
    }

    public int IndexOfValue(TValue value) { return Search.First<TValue>(values, value, 0, size); }
    public bool ContainsKey(TKey key) { return Slot(key) >= 0; }
    public bool ContainsValue(TValue value) { return IndexOfValue(value) >= 0; }

    public bool TryGetValue(TKey key, out TValue value)
    {
        int i = Slot(key);
        value = i < 0 ? default! : values[i];
        return i >= 0;
    }

    public TValue this[TKey key]
    {
        get
        {
            int i = Slot(key);
            if (i < 0)
                throw new KeyNotFoundException("The given key '" + key.ToString() + "' was not present in the dictionary.");
            return values[i];
        }
        set
        {
            int i = Slot(key);
            if (i < 0)
                Insert(~i, key, value);
            else
            {
                values[i] = value;
                version++;
            }
        }
    }

    private void Index(int index)
    {
        if ((uint)index >= (uint)size)
            throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
    }

    public TKey GetKeyAtIndex(int index)
    {
        Index(index);
        return keys[index];
    }

    public TValue GetValueAtIndex(int index)
    {
        Index(index);
        return values[index];
    }

    public void SetValueAtIndex(int index, TValue value)
    {
        Index(index);
        values[index] = value;
        version++;
    }

    public void RemoveAt(int index)
    {
        Index(index);
        size--;
        CorlibArray.Copy(keys, index + 1, keys, index, size - index);
        CorlibArray.Copy(values, index + 1, values, index, size - index);
        keys[size] = default!;
        values[size] = default!;
        version++;
    }

    public bool Remove(TKey key)
    {
        int i = Slot(key);
        if (i >= 0)
            RemoveAt(i);
        return i >= 0;
    }

    public void Clear()
    {
        CorlibArray.Clear(keys, 0, size);
        CorlibArray.Clear(values, 0, size);
        size = 0;
        version++;
    }

    public void TrimExcess()
    {
        if (size < (int)(keys.Length * 0.9))
            Capacity = size;
    }

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() { return new Enumerator(this, false); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this, false); }
    IDictionaryEnumerator IDictionary.GetEnumerator() { return new Enumerator(this, true); }

    bool ICollection<KeyValuePair<TKey, TValue>>.IsReadOnly { get { return false; } }
    void ICollection<KeyValuePair<TKey, TValue>>.Add(KeyValuePair<TKey, TValue> pair) { Add(pair.Key, pair.Value); }
    bool ICollection<KeyValuePair<TKey, TValue>>.Contains(KeyValuePair<TKey, TValue> pair) { return TryGetValue(pair.Key, out TValue v) && ByType.Equal<TValue>(v, pair.Value); }
    bool ICollection<KeyValuePair<TKey, TValue>>.Remove(KeyValuePair<TKey, TValue> pair)
    {
        return TryGetValue(pair.Key, out TValue v) && ByType.Equal<TValue>(v, pair.Value) && Remove(pair.Key);
    }
    void ICollection<KeyValuePair<TKey, TValue>>.CopyTo(KeyValuePair<TKey, TValue>[] array, int index)
    {
        ListOps.CheckCopy(array, index, size);
        for (int i = 0; i < size; i++)
            array[index + i] = new KeyValuePair<TKey, TValue>(keys[i], values[i]);
    }

    ICollection<TKey> IDictionary<TKey, TValue>.Keys { get { return Keys; } }
    ICollection<TValue> IDictionary<TKey, TValue>.Values { get { return Values; } }
    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys { get { return Keys; } }
    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values { get { return Values; } }

    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }
    void ICollection.CopyTo(Array array, int index) { ListOps.CopyTo<KeyValuePair<TKey, TValue>>(this, array, index); }
    bool IDictionary.IsFixedSize { get { return false; } }
    bool IDictionary.IsReadOnly { get { return false; } }
    ICollection IDictionary.Keys { get { return new Side<TKey>(this, keys, 0); } }
    ICollection IDictionary.Values { get { return new Side<TValue>(this, values, 1); } }

    private static TKey KeyOf(object key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        return ListOps.Item<TKey>(key);
    }

    object? IDictionary.this[object key]
    {
        get
        {
            if (key == null)
                throw new ArgumentNullException("key");
            return key is TKey k && TryGetValue(k, out TValue v) ? v : null;
        }
        set { this[KeyOf(key)] = ListOps.Item<TValue>(value); }
    }

    void IDictionary.Add(object key, object? value) { Add(KeyOf(key), ListOps.Item<TValue>(value)); }

    bool IDictionary.Contains(object key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        return key is TKey k && ContainsKey(k);
    }

    void IDictionary.Remove(object key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        if (key is TKey k)
            Remove(k);
    }

    private sealed class Enumerator : IEnumerator<KeyValuePair<TKey, TValue>>, IDictionaryEnumerator
    {
        private readonly SortedList<TKey, TValue> l;
        private readonly int version;
        private readonly bool asEntries;
        private int index;          // 1 + the current one

        internal Enumerator(SortedList<TKey, TValue> l, bool asEntries)
        {
            this.l = l;
            version = l.version;
            this.asEntries = asEntries;
        }

        public bool MoveNext()
        {
            if (version != l.version)
                throw Changed.During();
            if (index <= l.size)
                index++;
            return index <= l.size;
        }

        private bool On { get { return index > 0 && index <= l.size; } }

        public KeyValuePair<TKey, TValue> Current
        {
            get { return On ? new KeyValuePair<TKey, TValue>(l.keys[index - 1], l.values[index - 1]) : default; }
        }

        private void Check()
        {
            if (!On)
                throw Changed.Outside();
        }

        public DictionaryEntry Entry
        {
            get
            {
                Check();
                return new DictionaryEntry(l.keys[index - 1], l.values[index - 1]);
            }
        }

        public object Key { get { return Entry.Key; } }
        public object? Value { get { return Entry.Value; } }

        object? IEnumerator.Current
        {
            get
            {
                Check();
                if (asEntries)
                    return Entry;
                return Current;
            }
        }

        public void Reset()
        {
            if (version != l.version)
                throw Changed.During();
            index = 0;
        }

        public void Dispose()
        {
        }
    }

    // Keys / Values: a read-only list over one of the arrays
    private sealed class Side<T> : IList<T>, ICollection, IReadOnlyList<T>
    {
        private readonly SortedList<TKey, TValue> l;
        private readonly int which;

        internal Side(SortedList<TKey, TValue> l, T[] items, int which)
        {
            this.l = l;
            this.which = which;
        }

        private T[] Items { get { return which == 0 ? (T[])(object)l.keys : (T[])(object)l.values; } }

        private static NotSupportedException Fixed() { return new NotSupportedException("This operation is not supported on SortedList nested types because they require modifying the original SortedList."); }

        public int Count { get { return l.size; } }
        public bool IsReadOnly { get { return true; } }

        public T this[int index]
        {
            get
            {
                l.Index(index);
                return Items[index];
            }
            set { throw Fixed(); }
        }

        public int IndexOf(T item)
        {
            if (which == 1)
                return Search.First<T>(Items, item, 0, l.size);
            return l.IndexOfKey((TKey)(object)item!);
        }

        public bool Contains(T item) { return IndexOf(item) >= 0; }
        public void CopyTo(T[] array, int index) { CorlibArray.Copy(Items, 0, array, index, l.size); }
        void ICollection.CopyTo(Array array, int index) { CorlibArray.Copy(Items, 0, array, index, l.size); }
        bool ICollection.IsSynchronized { get { return false; } }
        object ICollection.SyncRoot { get { return l; } }
        public void Add(T item) { throw Fixed(); }
        public void Clear() { throw Fixed(); }
        public void Insert(int index, T item) { throw Fixed(); }
        public bool Remove(T item) { throw Fixed(); }
        public void RemoveAt(int index) { throw Fixed(); }

        public IEnumerator<T> GetEnumerator()
        {
            int v = l.version;
            for (int i = 0; ; i++)
            {
                if (v != l.version)
                    throw Changed.During();
                if (i >= l.size)
                    yield break;
                yield return Items[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }
}
