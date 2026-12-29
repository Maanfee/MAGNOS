// System.Collections.Generic.Dictionary<TKey, TValue> and HashSet<T> (C#
// roadmap 4.1): buckets of chains through one array of entries, freed entries
// reused last freed first - as .NET, whose enumeration order (the entries'
// order) programs rely on although it is not promised. Removing during an
// enumeration is allowed, adding is not.

namespace M12.CoreLib.Bcl.Collections.Generic;

// inside the namespace: they go before M12.CoreLib's own List, KeyValuePair
using System.Collections;
using System.Collections.Generic;
using M12.CoreLib.Bcl.Collections.ObjectModel;

internal static class Primes
{
    private static readonly int[] table =
    {
        3, 7, 11, 17, 23, 29, 37, 47, 59, 71, 89, 107, 131, 163, 197, 239, 293, 353, 431, 521, 631, 761, 919,
        1103, 1327, 1597, 1931, 2333, 2801, 3371, 4049, 4861, 5839, 7013, 8419, 10103, 12143, 14591,
        17519, 21023, 25229, 30293, 36353, 43627, 52361, 62851, 75431, 90523, 108631, 130363, 156437,
        187751, 225307, 270371, 324449, 389357, 467237, 560689, 672827, 807403, 968897, 1162687, 1395263,
        1674319, 2009191, 2411033, 2893249, 3471899, 4166287, 4999559, 5999471, 7199369,
    };

    /// <summary>A prime that is at least min.</summary>
    internal static int AtLeast(int min)
    {
        if (min < 0)
            throw new ArgumentException("Hashtable's capacity overflowed and went negative. Check load factor, capacity and the current size of the table.");
        for (int i = 0; i < table.Length; i++)
            if (table[i] >= min)
                return table[i];
        for (int p = min | 1; p < int.MaxValue; p += 2)
        {
            bool prime = (p - 1) % 101 != 0;
            for (int d = 3; prime && (long)d * d <= p; d += 2)
                prime = p % d != 0;
            if (prime)
                return p;
        }
        return min;
    }

    internal static int Next(int old)
    {
        int n = 2 * old;
        if ((uint)n > 0x7FFFFFC3 && 0x7FFFFFC3 > old)
            return 0x7FFFFFC3;
        return AtLeast(n);
    }
}

internal static class Changed
{
    internal static InvalidOperationException During()
    {
        return new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
    }

    internal static InvalidOperationException Outside()
    {
        return new InvalidOperationException("Enumeration has either not started or has already finished.");
    }
}

public class Dictionary<TKey, TValue> : IDictionary<TKey, TValue>, IDictionary, IReadOnlyDictionary<TKey, TValue> where TKey : notnull
{
    private struct Entry
    {
        internal uint Hash;
        internal int Next;         // the chain: an index, -1 its end; free: -3 - the next free one
        internal TKey Key;
        internal TValue Value;
    }

    private const int FreeBase = -3;

    private int[]? buckets;        // 1 + the first entry
    private Entry[] entries = none;
    private int count;             // entries used, free ones too
    private int freeList = -1;
    private int freeCount;
    private int version;
    private readonly IEqualityComparer<TKey>? comparer;    // null: TKey's own equality
    private KeyCollection? keys;
    private ValueCollection? values;

    private static readonly Entry[] none = new Entry[0];

    public Dictionary() : this(0, null) { }
    public Dictionary(int capacity) : this(capacity, null) { }
    public Dictionary(IEqualityComparer<TKey>? comparer) : this(0, comparer) { }

    public Dictionary(int capacity, IEqualityComparer<TKey>? comparer)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        if (capacity > 0)
            Allocate(Primes.AtLeast(capacity));
        if (comparer != null && comparer != EqualityComparer<TKey>.Default)
            this.comparer = comparer;
    }

    public Dictionary(IDictionary<TKey, TValue> dictionary) : this(dictionary, null) { }

    public Dictionary(IDictionary<TKey, TValue> dictionary, IEqualityComparer<TKey>? comparer) : this(dictionary != null ? dictionary.Count : 0, comparer)
    {
        if (dictionary == null)
            throw new ArgumentNullException("dictionary");
        foreach (KeyValuePair<TKey, TValue> p in dictionary)
            Add(p.Key, p.Value);
    }

    public Dictionary(IEnumerable<KeyValuePair<TKey, TValue>> collection) : this(collection, null) { }

    public Dictionary(IEnumerable<KeyValuePair<TKey, TValue>> collection, IEqualityComparer<TKey>? comparer) : this(0, comparer)
    {
        if (collection == null)
            throw new ArgumentNullException("collection");
        foreach (KeyValuePair<TKey, TValue> p in collection)
            Add(p.Key, p.Value);
    }

    private void Allocate(int size)
    {
        buckets = new int[size];
        entries = new Entry[size];
        freeList = -1;
    }

    private uint HashOf(TKey key)
    {
        return (uint)(comparer == null ? ByType.Hash<TKey>(key) : comparer.GetHashCode(key));
    }

    private bool Same(TKey a, TKey b)
    {
        return comparer == null ? ByType.Equal<TKey>(a, b) : comparer.Equals(a, b);
    }

    private int Find(TKey key)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        int[]? b = buckets;
        if (b == null)
            return -1;
        uint h = HashOf(key);
        Entry[] e = entries;
        int i = b[(int)(h % (uint)b.Length)] - 1;
        while (i >= 0)
        {
            if (e[i].Hash == h && Same(e[i].Key, key))
                return i;
            i = e[i].Next;
        }
        return -1;
    }

    // how: 0 keep the old value, 1 replace it, 2 throw
    private bool Insert(TKey key, TValue value, int how)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        if (buckets == null)
            Allocate(Primes.AtLeast(0));
        uint h = HashOf(key);
        int bucket = (int)(h % (uint)buckets!.Length);
        Entry[] e = entries;
        for (int i = buckets[bucket] - 1; i >= 0; i = e[i].Next)
        {
            if (e[i].Hash != h || !Same(e[i].Key, key))
                continue;
            if (how == 1)
            {
                e[i].Value = value;
                return true;
            }
            if (how == 2)
                throw new ArgumentException("An item with the same key has already been added. Key: " + key.ToString());
            return false;
        }
        int at;
        if (freeCount > 0)
        {
            at = freeList;
            freeList = FreeBase - e[at].Next;
            freeCount--;
        }
        else
        {
            if (count == e.Length)
            {
                Resize(Primes.Next(count));
                e = entries;
                bucket = (int)(h % (uint)buckets.Length);
            }
            at = count;
            count++;
        }
        e[at].Hash = h;
        e[at].Next = buckets[bucket] - 1;
        e[at].Key = key;
        e[at].Value = value;
        buckets[bucket] = at + 1;
        version++;
        return true;
    }

    private void Resize(int size)
    {
        Entry[] e = new Entry[size];
        CorlibArray.Copy(entries, 0, e, 0, count);
        int[] b = new int[size];
        for (int i = 0; i < count; i++)
        {
            if (e[i].Next < -1)
                continue;
            int k = (int)(e[i].Hash % (uint)size);
            e[i].Next = b[k] - 1;
            b[k] = i + 1;
        }
        buckets = b;
        entries = e;
    }

    public IEqualityComparer<TKey> Comparer { get { return comparer ?? EqualityComparer<TKey>.Default; } }
    public int Count { get { return count - freeCount; } }
    public int Capacity { get { return entries.Length; } }
    public KeyCollection Keys { get { return keys ??= new KeyCollection(this); } }
    public ValueCollection Values { get { return values ??= new ValueCollection(this); } }

    public TValue this[TKey key]
    {
        get
        {
            int i = Find(key);
            if (i < 0)
                throw new KeyNotFoundException("The given key '" + key.ToString() + "' was not present in the dictionary.");
            return entries[i].Value;
        }
        set { Insert(key, value, 1); }
    }

    public void Add(TKey key, TValue value) { Insert(key, value, 2); }
    public bool TryAdd(TKey key, TValue value) { return Insert(key, value, 0); }
    public bool ContainsKey(TKey key) { return Find(key) >= 0; }

    public bool ContainsValue(TValue value)
    {
        for (int i = 0; i < count; i++)
            if (entries[i].Next >= -1 && ByType.Equal<TValue>(entries[i].Value, value))
                return true;
        return false;
    }

    public bool TryGetValue(TKey key, out TValue value)
    {
        int i = Find(key);
        if (i < 0)
        {
            value = default!;
            return false;
        }
        value = entries[i].Value;
        return true;
    }

    public bool Remove(TKey key) { return Remove(key, out _); }

    public bool Remove(TKey key, out TValue value)
    {
        if (key == null)
            throw new ArgumentNullException("key");
        value = default!;
        if (buckets == null)
            return false;
        uint h = HashOf(key);
        int bucket = (int)(h % (uint)buckets.Length);
        Entry[] e = entries;
        int last = -1;
        for (int i = buckets[bucket] - 1; i >= 0; last = i, i = e[i].Next)
        {
            if (e[i].Hash != h || !Same(e[i].Key, key))
                continue;
            if (last < 0)
                buckets[bucket] = e[i].Next + 1;
            else
                e[last].Next = e[i].Next;
            value = e[i].Value;
            e[i].Next = FreeBase - freeList;
            e[i].Key = default!;                // nothing the collector would keep
            e[i].Value = default!;
            freeList = i;
            freeCount++;
            return true;
        }
        return false;
    }

    public void Clear()
    {
        if (count == 0)
            return;
        CorlibArray.Clear(buckets!);
        CorlibArray.Clear(entries, 0, count);
        count = 0;
        freeList = -1;
        freeCount = 0;
    }

    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        if (entries.Length >= capacity)
            return entries.Length;
        version++;
        int size = Primes.AtLeast(capacity);
        if (buckets == null)
            Allocate(size);
        else
            Resize(size);
        return size;
    }

    public void TrimExcess() { TrimExcess(Count); }

    public void TrimExcess(int capacity)
    {
        if (capacity < Count)
            throw new ArgumentOutOfRangeException("capacity");
        int size = Primes.AtLeast(capacity);
        if (size >= entries.Length)
            return;
        Entry[] old = entries;
        int n = count;
        version++;
        Allocate(size);
        count = 0;
        freeCount = 0;
        for (int i = 0; i < n; i++)
        {
            if (old[i].Next < -1)
                continue;
            int k = (int)(old[i].Hash % (uint)size);
            entries[count] = old[i];
            entries[count].Next = buckets![k] - 1;
            count++;
            buckets[k] = count;
        }
    }

    public Enumerator GetEnumerator() { return new Enumerator(this, false); }
    IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() { return new Enumerator(this, false); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this, false); }
    IDictionaryEnumerator IDictionary.GetEnumerator() { return new Enumerator(this, true); }

    private void CopyPairs(KeyValuePair<TKey, TValue>[] array, int index)
    {
        ListOps.CheckCopy(array, index, Count);
        for (int i = 0; i < count; i++)
            if (entries[i].Next >= -1)
                array[index++] = new KeyValuePair<TKey, TValue>(entries[i].Key, entries[i].Value);
    }

    bool ICollection<KeyValuePair<TKey, TValue>>.IsReadOnly { get { return false; } }
    void ICollection<KeyValuePair<TKey, TValue>>.Add(KeyValuePair<TKey, TValue> pair) { Add(pair.Key, pair.Value); }
    void ICollection<KeyValuePair<TKey, TValue>>.CopyTo(KeyValuePair<TKey, TValue>[] array, int index) { CopyPairs(array, index); }

    bool ICollection<KeyValuePair<TKey, TValue>>.Contains(KeyValuePair<TKey, TValue> pair)
    {
        int i = Find(pair.Key);
        return i >= 0 && ByType.Equal<TValue>(entries[i].Value, pair.Value);
    }

    bool ICollection<KeyValuePair<TKey, TValue>>.Remove(KeyValuePair<TKey, TValue> pair)
    {
        int i = Find(pair.Key);
        return i >= 0 && ByType.Equal<TValue>(entries[i].Value, pair.Value) && Remove(pair.Key);
    }

    ICollection<TKey> IDictionary<TKey, TValue>.Keys { get { return Keys; } }
    ICollection<TValue> IDictionary<TKey, TValue>.Values { get { return Values; } }
    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys { get { return Keys; } }
    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values { get { return Values; } }

    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { return this; } }

    void ICollection.CopyTo(Array array, int index)
    {
        if (array is KeyValuePair<TKey, TValue>[] pairs)
        {
            CopyPairs(pairs, index);
            return;
        }
        ListOps.CheckCopy(array, index, Count);
        for (int i = 0; i < count; i++)
            if (entries[i].Next >= -1)
                CorlibArray.SetValue(array, array is DictionaryEntry[] ? new DictionaryEntry(entries[i].Key, entries[i].Value)
                    : (object)new KeyValuePair<TKey, TValue>(entries[i].Key, entries[i].Value), index++);
    }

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
            if (key is TKey k)
            {
                int i = Find(k);
                if (i >= 0)
                    return entries[i].Value;
            }
            return null;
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
        private readonly Dictionary<TKey, TValue> d;
        private readonly int version;
        private readonly bool asEntries;
        private int index;
        private KeyValuePair<TKey, TValue> current;

        internal Enumerator(Dictionary<TKey, TValue> dictionary, bool asEntries)
        {
            d = dictionary;
            version = d.version;
            this.asEntries = asEntries;
            index = 0;
            current = default;
        }

        public bool MoveNext()
        {
            if (version != d.version)
                throw Changed.During();
            while ((uint)index < (uint)d.count)
            {
                ref Entry e = ref d.entries[index];
                index++;
                if (e.Next >= -1)
                {
                    current = new KeyValuePair<TKey, TValue>(e.Key, e.Value);
                    return true;
                }
            }
            index = d.count + 1;
            current = default;
            return false;
        }

        public KeyValuePair<TKey, TValue> Current { get { return current; } }

        public void Dispose()
        {
        }

        private void Check()
        {
            if (index == 0 || index == d.count + 1)
                throw Changed.Outside();
        }

        object? IEnumerator.Current
        {
            get
            {
                Check();
                if (asEntries)
                    return new DictionaryEntry(current.Key, current.Value);
                return current;
            }
        }

        void IEnumerator.Reset()
        {
            if (version != d.version)
                throw Changed.During();
            index = 0;
            current = default;
        }

        DictionaryEntry IDictionaryEnumerator.Entry
        {
            get
            {
                Check();
                return new DictionaryEntry(current.Key, current.Value);
            }
        }

        object IDictionaryEnumerator.Key
        {
            get
            {
                Check();
                return current.Key;
            }
        }

        object? IDictionaryEnumerator.Value
        {
            get
            {
                Check();
                return current.Value;
            }
        }
    }

    public sealed class KeyCollection : ICollection<TKey>, ICollection, IReadOnlyCollection<TKey>
    {
        private readonly Dictionary<TKey, TValue> d;

        public KeyCollection(Dictionary<TKey, TValue> dictionary)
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
            for (int i = 0; i < d.count; i++)
                if (d.entries[i].Next >= -1)
                    array[index++] = d.entries[i].Key;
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
            private Dictionary<TKey, TValue>.Enumerator e;

            internal Enumerator(Dictionary<TKey, TValue> d) { e = new Dictionary<TKey, TValue>.Enumerator(d, false); }

            public bool MoveNext() { return e.MoveNext(); }
            public TKey Current { get { return e.Current.Key; } }
            object? IEnumerator.Current { get { return ((IDictionaryEnumerator)e).Key; } }
            void IEnumerator.Reset() { Restart(ref e); }
            public void Dispose() { }
        }
    }

    private static void Restart(ref Enumerator e)
    {
        IEnumerator box = e;
        box.Reset();
        e = (Enumerator)box;
    }

    public sealed class ValueCollection : ICollection<TValue>, ICollection, IReadOnlyCollection<TValue>
    {
        private readonly Dictionary<TKey, TValue> d;

        public ValueCollection(Dictionary<TKey, TValue> dictionary)
        {
            if (dictionary == null)
                throw new ArgumentNullException("dictionary");
            d = dictionary;
        }

        public int Count { get { return d.Count; } }

        public void CopyTo(TValue[] array, int index)
        {
            ListOps.CheckCopy(array, index, Count);
            for (int i = 0; i < d.count; i++)
                if (d.entries[i].Next >= -1)
                    array[index++] = d.entries[i].Value;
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
            private Dictionary<TKey, TValue>.Enumerator e;

            internal Enumerator(Dictionary<TKey, TValue> d) { e = new Dictionary<TKey, TValue>.Enumerator(d, false); }

            public bool MoveNext() { return e.MoveNext(); }
            public TValue Current { get { return e.Current.Value; } }
            object? IEnumerator.Current { get { return ((IDictionaryEnumerator)e).Value; } }
            void IEnumerator.Reset() { Restart(ref e); }
            public void Dispose() { }
        }
    }
}

public class HashSet<T> : ISet<T>, IReadOnlySet<T>, ICollection<T>, IReadOnlyCollection<T>
{
    private struct Entry
    {
        internal int Hash;
        internal int Next;
        internal T Value;
    }

    private const int FreeBase = -3;

    private int[]? buckets;
    private Entry[] entries = none;
    private int count;
    private int freeList = -1;
    private int freeCount;
    private int version;
    private readonly IEqualityComparer<T>? comparer;

    private static readonly Entry[] none = new Entry[0];

    public HashSet() : this(0, null) { }
    public HashSet(int capacity) : this(capacity, null) { }
    public HashSet(IEqualityComparer<T>? comparer) : this(0, comparer) { }

    public HashSet(int capacity, IEqualityComparer<T>? comparer)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        if (capacity > 0)
            Allocate(Primes.AtLeast(capacity));
        if (comparer != null && comparer != EqualityComparer<T>.Default)
            this.comparer = comparer;
    }

    public HashSet(IEnumerable<T> collection) : this(collection, null) { }

    public HashSet(IEnumerable<T> collection, IEqualityComparer<T>? comparer) : this(0, comparer)
    {
        if (collection == null)
            throw new ArgumentNullException("collection");
        if (collection is ICollection<T> c && c.Count > 0)
            Allocate(Primes.AtLeast(c.Count));
        UnionWith(collection);
        if (count > 0 && entries.Length / count > 3)
            TrimExcess();
    }

    private void Allocate(int size)
    {
        buckets = new int[size];
        entries = new Entry[size];
        freeList = -1;
    }

    private int HashOf(T item)
    {
        if (item == null)
            return 0;
        return comparer == null ? ByType.Hash<T>(item) : comparer.GetHashCode(item);
    }

    private bool Same(T a, T b)
    {
        return comparer == null ? ByType.Equal<T>(a, b) : comparer.Equals(a, b);
    }

    private int Find(T item)
    {
        if (buckets == null)
            return -1;
        int h = HashOf(item);
        Entry[] e = entries;
        for (int i = buckets[(int)((uint)h % (uint)buckets.Length)] - 1; i >= 0; i = e[i].Next)
            if (e[i].Hash == h && Same(e[i].Value, item))
                return i;
        return -1;
    }

    /// <summary>false: it was there already.</summary>
    private bool Insert(T item, out int at)
    {
        if (buckets == null)
            Allocate(Primes.AtLeast(0));
        int h = HashOf(item);
        int bucket = (int)((uint)h % (uint)buckets!.Length);
        Entry[] e = entries;
        for (int i = buckets[bucket] - 1; i >= 0; i = e[i].Next)
            if (e[i].Hash == h && Same(e[i].Value, item))
            {
                at = i;
                return false;
            }
        if (freeCount > 0)
        {
            at = freeList;
            freeCount--;
            freeList = FreeBase - e[at].Next;
        }
        else
        {
            if (count == e.Length)
            {
                Resize(Primes.Next(count));
                e = entries;
                bucket = (int)((uint)h % (uint)buckets.Length);
            }
            at = count;
            count++;
        }
        e[at].Hash = h;
        e[at].Next = buckets[bucket] - 1;
        e[at].Value = item;
        buckets[bucket] = at + 1;
        version++;
        return true;
    }

    private void Resize(int size)
    {
        Entry[] e = new Entry[size];
        CorlibArray.Copy(entries, 0, e, 0, count);
        int[] b = new int[size];
        for (int i = 0; i < count; i++)
        {
            if (e[i].Next < -1)
                continue;
            int k = (int)((uint)e[i].Hash % (uint)size);
            e[i].Next = b[k] - 1;
            b[k] = i + 1;
        }
        buckets = b;
        entries = e;
    }

    public int Count { get { return count - freeCount; } }
    public int Capacity { get { return entries.Length; } }
    public IEqualityComparer<T> Comparer { get { return comparer ?? EqualityComparer<T>.Default; } }

    public bool Add(T item) { return Insert(item, out _); }
    void ICollection<T>.Add(T item) { Insert(item, out _); }
    bool ICollection<T>.IsReadOnly { get { return false; } }
    public bool Contains(T item) { return Find(item) >= 0; }

    public bool TryGetValue(T equalValue, out T actualValue)
    {
        int i = Find(equalValue);
        actualValue = i < 0 ? default! : entries[i].Value;
        return i >= 0;
    }

    public bool Remove(T item)
    {
        if (buckets == null)
            return false;
        int h = HashOf(item);
        int bucket = (int)((uint)h % (uint)buckets.Length);
        Entry[] e = entries;
        int last = -1;
        for (int i = buckets[bucket] - 1; i >= 0; last = i, i = e[i].Next)
        {
            if (e[i].Hash != h || !Same(e[i].Value, item))
                continue;
            if (last < 0)
                buckets[bucket] = e[i].Next + 1;
            else
                e[last].Next = e[i].Next;
            e[i].Next = FreeBase - freeList;
            e[i].Value = default!;
            freeList = i;
            freeCount++;
            return true;
        }
        return false;
    }

    public int RemoveWhere(Predicate<T> match)
    {
        if (match == null)
            throw new ArgumentNullException("match");
        int n = 0;
        for (int i = 0; i < count; i++)
            if (entries[i].Next >= -1)
            {
                T v = entries[i].Value;
                if (match(v) && Remove(v))
                    n++;
            }
        return n;
    }

    public void Clear()
    {
        if (count == 0)
            return;
        CorlibArray.Clear(buckets!);
        CorlibArray.Clear(entries, 0, count);
        count = 0;
        freeList = -1;
        freeCount = 0;
    }

    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        if (entries.Length >= capacity)
            return entries.Length;
        int size = Primes.AtLeast(capacity);
        if (buckets == null)
            Allocate(size);
        else
            Resize(size);
        return size;
    }

    public void TrimExcess() { TrimExcess(Count); }

    public void TrimExcess(int capacity)
    {
        if (capacity < Count)
            throw new ArgumentOutOfRangeException("capacity");
        int size = Primes.AtLeast(capacity);
        if (size >= entries.Length)
            return;
        Entry[] old = entries;
        int n = count;
        version++;
        Allocate(size);
        count = 0;
        freeCount = 0;
        for (int i = 0; i < n; i++)
        {
            if (old[i].Next < -1)
                continue;
            int k = (int)((uint)old[i].Hash % (uint)size);
            entries[count] = old[i];
            entries[count].Next = buckets![k] - 1;
            count++;
            buckets[k] = count;
        }
    }

    public void CopyTo(T[] array) { CopyTo(array, 0, Count); }
    public void CopyTo(T[] array, int arrayIndex) { CopyTo(array, arrayIndex, Count); }

    public void CopyTo(T[] array, int arrayIndex, int n)
    {
        if (array == null)
            throw new ArgumentNullException("array");
        if (arrayIndex < 0)
            throw new ArgumentOutOfRangeException("arrayIndex");
        if (n < 0)
            throw new ArgumentOutOfRangeException("count");
        if (arrayIndex > array.Length || n > array.Length - arrayIndex)
            throw new ArgumentException("Destination array is not long enough to copy all the items in the collection. Check array index and length.");
        for (int i = 0; i < count && n != 0; i++)
            if (entries[i].Next >= -1)
            {
                array[arrayIndex++] = entries[i].Value;
                n--;
            }
    }

    // ---- sets

    private static void NotNull(object? other)
    {
        if (other == null)
            throw new ArgumentNullException("other");
    }

    public void UnionWith(IEnumerable<T> other)
    {
        NotNull(other);
        foreach (T v in other)
            Insert(v, out _);
    }

    public void ExceptWith(IEnumerable<T> other)
    {
        NotNull(other);
        if (Count == 0)
            return;
        if (other == this)
        {
            Clear();
            return;
        }
        foreach (T v in other)
            Remove(v);
    }

    // which of the entries occur in other; and how many of other's items do not occur here
    private bool[] Marks(IEnumerable<T> other, out int found, out int foreign)
    {
        bool[] m = new bool[count];
        found = 0;
        foreign = 0;
        foreach (T v in other)
        {
            int i = Find(v);
            if (i < 0)
                foreign++;
            else if (!m[i])
            {
                m[i] = true;
                found++;
            }
        }
        return m;
    }

    public void IntersectWith(IEnumerable<T> other)
    {
        NotNull(other);
        if (Count == 0 || other == this)
            return;
        bool[] m = Marks(other, out _, out _);
        for (int i = 0; i < m.Length; i++)
            if (entries[i].Next >= -1 && !m[i])
                Remove(entries[i].Value);
    }

    public void SymmetricExceptWith(IEnumerable<T> other)
    {
        NotNull(other);
        if (Count == 0)
        {
            UnionWith(other);
            return;
        }
        if (other == this)
        {
            Clear();
            return;
        }
        if (other as HashSet<T> is { } o && o.Comparer.Equals(Comparer))
        {
            foreach (T v in o)
                if (!Remove(v))
                    Insert(v, out _);
            return;
        }
        // items may come twice: what `other` brought in stays, what was here
        // goes at the end (so the order is .NET's too)
        int before = count;
        bool[] added = new bool[before];
        bool[] gone = new bool[before];
        foreach (T v in other)
        {
            bool made = Insert(v, out int at);
            if (at >= before)
                continue;
            if (made)
                added[at] = true;
            else if (!added[at])
                gone[at] = true;
        }
        for (int i = 0; i < before; i++)
            if (gone[i])
                Remove(entries[i].Value);
    }

    public bool IsSubsetOf(IEnumerable<T> other)
    {
        NotNull(other);
        if (Count == 0 || other == this)
            return true;
        Marks(other, out int found, out _);
        return found == Count;
    }

    public bool IsProperSubsetOf(IEnumerable<T> other)
    {
        NotNull(other);
        if (other == this)
            return false;
        Marks(other, out int found, out int foreign);
        return found == Count && foreign > 0;
    }

    public bool IsSupersetOf(IEnumerable<T> other)
    {
        NotNull(other);
        foreach (T v in other)
            if (Find(v) < 0)
                return false;
        return true;
    }

    public bool IsProperSupersetOf(IEnumerable<T> other)
    {
        NotNull(other);
        if (Count == 0 || other == this)
            return false;
        Marks(other, out int found, out int foreign);
        return foreign == 0 && found < Count;
    }

    public bool Overlaps(IEnumerable<T> other)
    {
        NotNull(other);
        if (Count == 0)
            return false;
        foreach (T v in other)
            if (Find(v) >= 0)
                return true;
        return false;
    }

    public bool SetEquals(IEnumerable<T> other)
    {
        NotNull(other);
        if (other == this)
            return true;
        Marks(other, out int found, out int foreign);
        return foreign == 0 && found == Count;
    }

    public static IEqualityComparer<HashSet<T>> CreateSetComparer() { return new SetComparer<T>(); }

    public Enumerator GetEnumerator() { return new Enumerator(this); }
    IEnumerator<T> IEnumerable<T>.GetEnumerator() { return new Enumerator(this); }
    IEnumerator IEnumerable.GetEnumerator() { return new Enumerator(this); }

    public struct Enumerator : IEnumerator<T>
    {
        private readonly HashSet<T> set;
        private readonly int version;
        private int index;
        private T current;

        internal Enumerator(HashSet<T> set)
        {
            this.set = set;
            version = set.version;
            index = 0;
            current = default!;
        }

        public bool MoveNext()
        {
            if (version != set.version)
                throw Changed.During();
            while ((uint)index < (uint)set.count)
            {
                ref Entry e = ref set.entries[index];
                index++;
                if (e.Next >= -1)
                {
                    current = e.Value;
                    return true;
                }
            }
            index = set.count + 1;
            current = default!;
            return false;
        }

        public T Current { get { return current; } }

        public void Dispose()
        {
        }

        object? IEnumerator.Current
        {
            get
            {
                if (index == 0 || index == set.count + 1)
                    throw Changed.Outside();
                return current;
            }
        }

        void IEnumerator.Reset()
        {
            if (version != set.version)
                throw Changed.During();
            index = 0;
            current = default!;
        }
    }
}

internal sealed class SetComparer<T> : IEqualityComparer<HashSet<T>>
{
    public bool Equals(HashSet<T>? x, HashSet<T>? y)
    {
        if (x == null || y == null)
            return x == y;
        return x.SetEquals(y);
    }

    public int GetHashCode(HashSet<T> s)
    {
        int h = 0;
        if (s != null)
            foreach (T v in s)
                h ^= ByType.Hash<T>(v);
        return h;
    }
}
