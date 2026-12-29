// System.Collections.Concurrent (C# roadmap 4.1): one lock each. An
// enumeration sees what was there when it began.

namespace M12.CoreLib.Bcl.Collections.Concurrent;

using System.Collections;
using System.Collections.Generic;
using System.Threading;

public interface IProducerConsumerCollection<T> : IEnumerable<T>, ICollection
{
    void CopyTo(T[] array, int index);
    bool TryAdd(T item);
    bool TryTake([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T item);
    T[] ToArray();
}

public class ConcurrentQueue<T> : System.Collections.Concurrent.IProducerConsumerCollection<T>, IReadOnlyCollection<T>
{
    private readonly Queue<T> q;
    public ConcurrentQueue() { q = new Queue<T>(); }
    public ConcurrentQueue(IEnumerable<T> collection) { q = new Queue<T>(collection); }
    public int Count { get { lock (q) return q.Count; } }
    public bool IsEmpty { get { return Count == 0; } }
    public void Enqueue(T item) { lock (q) q.Enqueue(item); }
    public bool TryDequeue([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result) { lock (q) return q.TryDequeue(out result); }
    public bool TryPeek([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result) { lock (q) return q.TryPeek(out result); }
    public void Clear() { lock (q) q.Clear(); }
    public T[] ToArray() { lock (q) return q.ToArray(); }
    public void CopyTo(T[] array, int index) { ToArray().CopyTo(array, index); }
    public IEnumerator<T> GetEnumerator() { return ((IEnumerable<T>)ToArray()).GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    void ICollection.CopyTo(Array array, int index) { Array.Copy(ToArray(), 0, array, index, Count); }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { throw new NotSupportedException("The SyncRoot property may not be used for the synchronization of concurrent collections."); } }
    bool System.Collections.Concurrent.IProducerConsumerCollection<T>.TryAdd(T item) { Enqueue(item); return true; }
    bool System.Collections.Concurrent.IProducerConsumerCollection<T>.TryTake([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T item) { return TryDequeue(out item); }
}

public class ConcurrentStack<T> : System.Collections.Concurrent.IProducerConsumerCollection<T>, IReadOnlyCollection<T>
{
    private readonly Stack<T> s;
    public ConcurrentStack() { s = new Stack<T>(); }
    public ConcurrentStack(IEnumerable<T> collection) { s = new Stack<T>(collection); }
    public int Count { get { lock (s) return s.Count; } }
    public bool IsEmpty { get { return Count == 0; } }
    public void Push(T item) { lock (s) s.Push(item); }

    public void PushRange(T[] items)
    {
        if (items == null)
            throw new ArgumentNullException("items");
        lock (s)
            for (int i = 0; i < items.Length; i++)
                s.Push(items[i]);
    }

    public int TryPopRange(T[] items)
    {
        if (items == null)
            throw new ArgumentNullException("items");
        lock (s)
        {
            int n = 0;
            while (n < items.Length && s.Count > 0)
                items[n++] = s.Pop();
            return n;
        }
    }

    public bool TryPop([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result) { lock (s) return s.TryPop(out result); }
    public bool TryPeek([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result) { lock (s) return s.TryPeek(out result); }
    public void Clear() { lock (s) s.Clear(); }
    public T[] ToArray() { lock (s) return s.ToArray(); }
    public void CopyTo(T[] array, int index) { ToArray().CopyTo(array, index); }
    public IEnumerator<T> GetEnumerator() { return ((IEnumerable<T>)ToArray()).GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    void ICollection.CopyTo(Array array, int index) { Array.Copy(ToArray(), 0, array, index, Count); }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { throw new NotSupportedException("The SyncRoot property may not be used for the synchronization of concurrent collections."); } }
    bool System.Collections.Concurrent.IProducerConsumerCollection<T>.TryAdd(T item) { Push(item); return true; }
    bool System.Collections.Concurrent.IProducerConsumerCollection<T>.TryTake([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T item) { return TryPop(out item); }
}

/// <summary>The newest item first, as one thread sees .NET's.</summary>
public class ConcurrentBag<T> : System.Collections.Concurrent.IProducerConsumerCollection<T>, IReadOnlyCollection<T>
{
    private readonly Stack<T> s;
    public ConcurrentBag() { s = new Stack<T>(); }
    public ConcurrentBag(IEnumerable<T> collection) { s = new Stack<T>(collection); }
    public int Count { get { lock (s) return s.Count; } }
    public bool IsEmpty { get { return Count == 0; } }
    public void Add(T item) { lock (s) s.Push(item); }
    public bool TryTake([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result) { lock (s) return s.TryPop(out result); }
    public bool TryPeek([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result) { lock (s) return s.TryPeek(out result); }
    public void Clear() { lock (s) s.Clear(); }
    public T[] ToArray() { lock (s) return s.ToArray(); }
    public void CopyTo(T[] array, int index) { ToArray().CopyTo(array, index); }
    public IEnumerator<T> GetEnumerator() { return ((IEnumerable<T>)ToArray()).GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    void ICollection.CopyTo(Array array, int index) { Array.Copy(ToArray(), 0, array, index, Count); }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { throw new NotSupportedException("The SyncRoot property may not be used for the synchronization of concurrent collections."); } }
    bool System.Collections.Concurrent.IProducerConsumerCollection<T>.TryAdd(T item) { Add(item); return true; }
}

public class ConcurrentDictionary<TKey, TValue> : IDictionary<TKey, TValue>, IReadOnlyDictionary<TKey, TValue> where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> d;

    public ConcurrentDictionary() { d = new Dictionary<TKey, TValue>(); }
    public ConcurrentDictionary(IEqualityComparer<TKey>? comparer) { d = new Dictionary<TKey, TValue>(comparer); }
    public ConcurrentDictionary(int concurrencyLevel, int capacity) { d = new Dictionary<TKey, TValue>(capacity); }

    public ConcurrentDictionary(IEnumerable<KeyValuePair<TKey, TValue>> collection)
    {
        d = new Dictionary<TKey, TValue>();
        foreach (KeyValuePair<TKey, TValue> p in collection)
            d.Add(p.Key, p.Value);
    }

    public int Count { get { lock (d) return d.Count; } }
    public bool IsEmpty { get { return Count == 0; } }
    public IEqualityComparer<TKey> Comparer { get { return d.Comparer; } }

    public TValue this[TKey key]
    {
        get
        {
            TValue? v;
            if (!TryGetValue(key, out v))
                throw new KeyNotFoundException("The given key '" + key + "' was not present in the dictionary.");
            return v;
        }
        set { lock (d) d[key] = value; }
    }

    public bool ContainsKey(TKey key) { lock (d) return d.ContainsKey(key); }
    public bool TryGetValue(TKey key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TValue value) { lock (d) return d.TryGetValue(key, out value); }
    public bool TryAdd(TKey key, TValue value) { lock (d) return d.TryAdd(key, value); }
    public bool TryRemove(TKey key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TValue value) { lock (d) return d.Remove(key, out value); }

    public bool TryRemove(KeyValuePair<TKey, TValue> item)
    {
        lock (d)
        {
            TValue? v;
            return d.TryGetValue(item.Key, out v) && System.Collections.Generic.EqualityComparer<TValue>.Default.Equals(v, item.Value) && d.Remove(item.Key);
        }
    }

    public bool TryUpdate(TKey key, TValue newValue, TValue comparisonValue)
    {
        lock (d)
        {
            TValue? v;
            if (!d.TryGetValue(key, out v) || !System.Collections.Generic.EqualityComparer<TValue>.Default.Equals(v, comparisonValue))
                return false;
            d[key] = newValue;
            return true;
        }
    }

    public TValue GetOrAdd(TKey key, TValue value)
    {
        lock (d)
        {
            TValue? v;
            if (d.TryGetValue(key, out v))
                return v;
            d.Add(key, value);
            return value;
        }
    }

    // the factories run outside the lock, as in .NET: one may be called for nothing
    public TValue GetOrAdd(TKey key, Func<TKey, TValue> valueFactory)
    {
        if (valueFactory == null)
            throw new ArgumentNullException("valueFactory");
        TValue? v;
        return TryGetValue(key, out v) ? v : GetOrAdd(key, valueFactory(key));
    }

    public TValue GetOrAdd<TArg>(TKey key, Func<TKey, TArg, TValue> valueFactory, TArg factoryArgument)
    {
        if (valueFactory == null)
            throw new ArgumentNullException("valueFactory");
        TValue? v;
        return TryGetValue(key, out v) ? v : GetOrAdd(key, valueFactory(key, factoryArgument));
    }

    public TValue AddOrUpdate(TKey key, TValue addValue, Func<TKey, TValue, TValue> updateValueFactory) { return AddOrUpdate(key, k => addValue, updateValueFactory); }

    public TValue AddOrUpdate(TKey key, Func<TKey, TValue> addValueFactory, Func<TKey, TValue, TValue> updateValueFactory)
    {
        if (addValueFactory == null)
            throw new ArgumentNullException("addValueFactory");
        if (updateValueFactory == null)
            throw new ArgumentNullException("updateValueFactory");
        while (true)
        {
            TValue? old;
            TValue v;
            if (TryGetValue(key, out old))
            {
                v = updateValueFactory(key, old);
                if (TryUpdate(key, v, old))
                    return v;
            }
            else
            {
                v = addValueFactory(key);
                if (TryAdd(key, v))
                    return v;
            }
        }
    }

    public void Clear() { lock (d) d.Clear(); }

    public KeyValuePair<TKey, TValue>[] ToArray()
    {
        lock (d)
        {
            KeyValuePair<TKey, TValue>[] a = new KeyValuePair<TKey, TValue>[d.Count];
            ((ICollection<KeyValuePair<TKey, TValue>>)d).CopyTo(a, 0);
            return a;
        }
    }

    public ICollection<TKey> Keys { get { lock (d) return new List<TKey>(d.Keys); } }
    public ICollection<TValue> Values { get { lock (d) return new List<TValue>(d.Values); } }
    IEnumerable<TKey> IReadOnlyDictionary<TKey, TValue>.Keys { get { return Keys; } }
    IEnumerable<TValue> IReadOnlyDictionary<TKey, TValue>.Values { get { return Values; } }
    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() { return ((IEnumerable<KeyValuePair<TKey, TValue>>)ToArray()).GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    bool ICollection<KeyValuePair<TKey, TValue>>.IsReadOnly { get { return false; } }
    void IDictionary<TKey, TValue>.Add(TKey key, TValue value) { if (!TryAdd(key, value)) throw new ArgumentException("The key already existed in the dictionary."); }
    bool IDictionary<TKey, TValue>.Remove(TKey key) { TValue? v; return TryRemove(key, out v); }
    void ICollection<KeyValuePair<TKey, TValue>>.Add(KeyValuePair<TKey, TValue> p) { ((IDictionary<TKey, TValue>)this).Add(p.Key, p.Value); }
    bool ICollection<KeyValuePair<TKey, TValue>>.Remove(KeyValuePair<TKey, TValue> p) { return TryRemove(p); }
    void ICollection<KeyValuePair<TKey, TValue>>.CopyTo(KeyValuePair<TKey, TValue>[] array, int index) { ToArray().CopyTo(array, index); }

    bool ICollection<KeyValuePair<TKey, TValue>>.Contains(KeyValuePair<TKey, TValue> p)
    {
        TValue? v;
        return TryGetValue(p.Key, out v) && System.Collections.Generic.EqualityComparer<TValue>.Default.Equals(v, p.Value);
    }
}

public class BlockingCollection<T> : IEnumerable<T>, ICollection, IDisposable
{
    private readonly System.Collections.Concurrent.IProducerConsumerCollection<T> c;
    private readonly object gate = new object();
    private readonly int most;
    private bool closed;

    public BlockingCollection() : this(new System.Collections.Concurrent.ConcurrentQueue<T>()) { }
    public BlockingCollection(int boundedCapacity) : this(new System.Collections.Concurrent.ConcurrentQueue<T>(), boundedCapacity) { }

    public BlockingCollection(System.Collections.Concurrent.IProducerConsumerCollection<T> collection)
    {
        c = collection ?? throw new ArgumentNullException("collection");
        most = -1;
    }

    public BlockingCollection(System.Collections.Concurrent.IProducerConsumerCollection<T> collection, int boundedCapacity)
    {
        if (boundedCapacity < 1)
            throw new ArgumentOutOfRangeException("boundedCapacity", "The boundedCapacity argument must be positive.");
        c = collection ?? throw new ArgumentNullException("collection");
        if (c.Count > boundedCapacity)
            throw new ArgumentException("The collection argument contains more items than are allowed by the boundedCapacity.");
        most = boundedCapacity;
    }

    public int BoundedCapacity { get { return most; } }
    public int Count { get { lock (gate) return c.Count; } }
    public bool IsAddingCompleted { get { lock (gate) return closed; } }
    public bool IsCompleted { get { lock (gate) return closed && c.Count == 0; } }

    // the time left of ms since start; -1 for ever
    private static int Left(int start, int ms) { return ms < 0 ? -1 : Math.Max(0, ms - (System.Environment.TickCount - start)); }

    private void Wake()
    {
        lock (gate)
            Monitor.PulseAll(gate);
    }

    public void Add(T item) { TryAdd(item, -1, CancellationToken.None); }
    public void Add(T item, CancellationToken cancellationToken) { TryAdd(item, -1, cancellationToken); }
    public bool TryAdd(T item) { return TryAdd(item, 0, CancellationToken.None); }
    public bool TryAdd(T item, int millisecondsTimeout) { return TryAdd(item, millisecondsTimeout, CancellationToken.None); }

    public bool TryAdd(T item, int millisecondsTimeout, CancellationToken cancellationToken)
    {
        int start = System.Environment.TickCount;
        using (cancellationToken.Register(Wake))
            lock (gate)
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (closed)
                        throw new InvalidOperationException("The collection has been marked as complete with regards to additions.");
                    if (most < 0 || c.Count < most)
                    {
                        if (!c.TryAdd(item))
                            throw new InvalidOperationException("The underlying collection didn't accept the item.");
                        Monitor.PulseAll(gate);
                        return true;
                    }
                    int left = Left(start, millisecondsTimeout);
                    if (left == 0)
                        return false;
                    Monitor.Wait(gate, left);
                }
    }

    public T Take() { return Take(CancellationToken.None); }

    public T Take(CancellationToken cancellationToken)
    {
        T? item;
        if (!TryTake(out item, -1, cancellationToken))
            throw new InvalidOperationException("The collection argument is empty and has been marked as complete with regards to additions.");
        return item;
    }

    public bool TryTake([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T item) { return TryTake(out item, 0, CancellationToken.None); }
    public bool TryTake([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T item, int millisecondsTimeout) { return TryTake(out item, millisecondsTimeout, CancellationToken.None); }

    public bool TryTake([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T item, int millisecondsTimeout, CancellationToken cancellationToken)
    {
        int start = System.Environment.TickCount;
        using (cancellationToken.Register(Wake))
            lock (gate)
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (c.TryTake(out item))
                    {
                        Monitor.PulseAll(gate);
                        return true;
                    }
                    int left = Left(start, millisecondsTimeout);
                    if (closed || left == 0)
                        return false;
                    Monitor.Wait(gate, left);
                }
    }

    public void CompleteAdding()
    {
        lock (gate)
        {
            closed = true;
            Monitor.PulseAll(gate);
        }
    }

    public IEnumerable<T> GetConsumingEnumerable() { return GetConsumingEnumerable(CancellationToken.None); }

    public IEnumerable<T> GetConsumingEnumerable(CancellationToken cancellationToken)
    {
        while (true)
        {
            T? item;
            if (!TryTake(out item, -1, cancellationToken))
                yield break;
            yield return item;
        }
    }

    public T[] ToArray() { lock (gate) return c.ToArray(); }
    public void CopyTo(T[] array, int index) { ToArray().CopyTo(array, index); }
    IEnumerator<T> IEnumerable<T>.GetEnumerator() { return ((IEnumerable<T>)ToArray()).GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return ((IEnumerable<T>)ToArray()).GetEnumerator(); }
    void ICollection.CopyTo(Array array, int index) { T[] a = ToArray(); Array.Copy(a, 0, array, index, a.Length); }
    bool ICollection.IsSynchronized { get { return false; } }
    object ICollection.SyncRoot { get { throw new NotSupportedException("The SyncRoot property may not be used for the synchronization of concurrent collections."); } }
    public void Dispose() { }
}
