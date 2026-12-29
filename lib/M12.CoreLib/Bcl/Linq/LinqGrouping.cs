// System.Linq: grouping, joins, order (C# roadmap 4.1).

namespace M12.CoreLib.Bcl.Linq;

using System.Collections;
using System.Collections.Generic;
using System.Linq;

public interface IGrouping<out TKey, out TElement> : IEnumerable<TElement>
{
    TKey Key { get; }
}

public interface ILookup<TKey, TElement> : IEnumerable<System.Linq.IGrouping<TKey, TElement>>
{
    int Count { get; }
    IEnumerable<TElement> this[TKey key] { get; }
    bool Contains(TKey key);
}

public interface IOrderedEnumerable<out TElement> : IEnumerable<TElement>
{
    System.Linq.IOrderedEnumerable<TElement> CreateOrderedEnumerable<TKey>(Func<TElement, TKey> keySelector, IComparer<TKey>? comparer, bool descending);
}

internal sealed class Group<K, E> : System.Linq.IGrouping<K, E>, IList<E>
{
    internal readonly K key;
    internal readonly List<E> items = new List<E>();

    internal Group(K key) { this.key = key; }
    public K Key { get { return key; } }
    public IEnumerator<E> GetEnumerator() { return ((IEnumerable<E>)items).GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
    int ICollection<E>.Count { get { return items.Count; } }
    bool ICollection<E>.IsReadOnly { get { return true; } }
    bool ICollection<E>.Contains(E item) { return items.Contains(item); }
    void ICollection<E>.CopyTo(E[] array, int index) { items.CopyTo(array, index); }
    int IList<E>.IndexOf(E item) { return items.IndexOf(item); }
    E IList<E>.this[int index] { get { return items[index]; } set { throw No(); } }
    void ICollection<E>.Add(E item) { throw No(); }
    void ICollection<E>.Clear() { throw No(); }
    bool ICollection<E>.Remove(E item) { throw No(); }
    void IList<E>.Insert(int index, E item) { throw No(); }
    void IList<E>.RemoveAt(int index) { throw No(); }
    private static NotSupportedException No() { return new NotSupportedException("Collection is read-only."); }
}

/// <summary>The groups in the order their keys came first; a null key is one.</summary>
public class Lookup<TKey, TElement> : System.Linq.ILookup<TKey, TElement>
{
    private readonly Dictionary<int, List<int>> byHash = new Dictionary<int, List<int>>();
    private readonly List<Group<TKey, TElement>> groups = new List<Group<TKey, TElement>>();
    private readonly IEqualityComparer<TKey>? comparer;

    internal Lookup(IEqualityComparer<TKey>? comparer) { this.comparer = comparer; }

    internal List<Group<TKey, TElement>> Groups { get { return groups; } }

    internal Group<TKey, TElement>? Find(TKey key, bool make)
    {
        int h = key == null ? 0 : comparer == null ? ByType.Hash<TKey>(key) : comparer.GetHashCode(key);
        if (!byHash.TryGetValue(h, out List<int>? l))
        {
            if (!make)
                return null;
            byHash.Add(h, l = new List<int>());
        }
        for (int i = 0; i < l.Count; i++)
        {
            Group<TKey, TElement> g = groups[l[i]];
            if (comparer == null ? ByType.Equal<TKey>(g.key, key) : comparer.Equals(g.key, key))
                return g;
        }
        if (!make)
            return null;
        Group<TKey, TElement> n = new Group<TKey, TElement>(key);
        l.Add(groups.Count);
        groups.Add(n);
        return n;
    }

    public int Count { get { return groups.Count; } }
    public IEnumerable<TElement> this[TKey key] { get { return Find(key, false) ?? (IEnumerable<TElement>)Array.Empty<TElement>(); } }
    public bool Contains(TKey key) { return Find(key, false) != null; }

    public IEnumerator<System.Linq.IGrouping<TKey, TElement>> GetEnumerator()
    {
        for (int i = 0; i < groups.Count; i++)
            yield return groups[i];
    }

    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
}

internal abstract class Ordered<T> : System.Linq.IOrderedEnumerable<T>
{
    internal readonly IEnumerable<T> source;
    internal readonly Ordered<T>? parent;

    internal Ordered(IEnumerable<T> source, Ordered<T>? parent)
    {
        this.source = source;
        this.parent = parent;
    }

    /// <summary>The keys of a, once.</summary>
    internal abstract void Keys(T[] a);
    /// <summary>The order of items i and j by this key alone.</summary>
    internal abstract int Order(int i, int j);
    internal abstract void Drop();

    public System.Linq.IOrderedEnumerable<T> CreateOrderedEnumerable<K>(Func<T, K> keySelector, IComparer<K>? comparer, bool descending)
    {
        return new Ordered<T, K>(source, keySelector, comparer, descending, this);
    }

    private int Compare(Ordered<T>[] by, int i, int j)
    {
        for (int k = 0; k < by.Length; k++)
        {
            int c = by[k].Order(i, j);
            if (c != 0)
                return c;
        }
        return i - j;                       // stable
    }

    internal T[] Sorted()
    {
        T[] a = System.Linq.Enumerable.ToArray(source);
        if (a.Length < 1)
            return a;
        int n = 0;
        for (Ordered<T>? o = this; o != null; o = o.parent)
            n++;
        Ordered<T>[] by = new Ordered<T>[n];
        for (Ordered<T>? o = this; o != null; o = o.parent)
        {
            by[--n] = o;
            o.Keys(a);
        }
        int[] at = new int[a.Length];
        int[] tmp = new int[a.Length];
        for (int i = 0; i < at.Length; i++)
            at[i] = i;
        Merge(by, at, tmp, 0, at.Length);
        T[] r = new T[a.Length];
        for (int i = 0; i < r.Length; i++)
            r[i] = a[at[i]];
        for (int k = 0; k < by.Length; k++)
            by[k].Drop();
        return r;
    }

    private void Merge(Ordered<T>[] by, int[] at, int[] tmp, int from, int to)
    {
        if (to - from < 2)
            return;
        int mid = from + (to - from) / 2;
        Merge(by, at, tmp, from, mid);
        Merge(by, at, tmp, mid, to);
        if (Compare(by, at[mid - 1], at[mid]) <= 0)
            return;
        int i = from, j = mid;
        for (int k = from; k < to; k++)
            tmp[k] = j >= to || (i < mid && Compare(by, at[i], at[j]) <= 0) ? at[i++] : at[j++];
        for (int k = from; k < to; k++)
            at[k] = tmp[k];
    }

    public IEnumerator<T> GetEnumerator()
    {
        T[] a = Sorted();
        for (int i = 0; i < a.Length; i++)
            yield return a[i];
    }

    IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
}

internal sealed class Ordered<T, K> : Ordered<T>
{
    private readonly Func<T, K> key;
    private readonly IComparer<K>? comparer;
    private readonly bool down;
    private K[]? keys;

    internal Ordered(IEnumerable<T> source, Func<T, K> key, IComparer<K>? comparer, bool down, Ordered<T>? parent) : base(source, parent)
    {
        this.key = key;
        this.comparer = comparer;
        this.down = down;
    }

    internal override void Keys(T[] a)
    {
        keys = new K[a.Length];
        for (int i = 0; i < a.Length; i++)
            keys[i] = key(a[i]);
    }

    internal override void Drop() { keys = null; }

    internal override int Order(int i, int j)
    {
        int c = comparer == null ? ByType.Compare<K>(keys![i], keys[j]) : comparer.Compare(keys![i], keys[j]);
        return c == 0 ? 0 : (c < 0) != down ? -1 : 1;
    }
}

public static partial class Enumerable
{
    private static T Itself<T>(T x) { return x; }

    private static System.Linq.IOrderedEnumerable<T> OrderOf<T, K>(IEnumerable<T> source, Func<T, K> key, IComparer<K>? comparer, bool down)
    {
        Check(source, key, "keySelector");
        return new Ordered<T, K>(source, key, comparer, down, null);
    }

    private static System.Linq.IOrderedEnumerable<T> ThenOf<T, K>(System.Linq.IOrderedEnumerable<T> source, Func<T, K> key, IComparer<K>? comparer, bool down)
    {
        Check(source, key, "keySelector");
        return source.CreateOrderedEnumerable(key, comparer, down);
    }

    public static System.Linq.IOrderedEnumerable<T> Order<T>(this IEnumerable<T> source) { return OrderOf<T, T>(source, Itself, null, false); }
    public static System.Linq.IOrderedEnumerable<T> Order<T>(this IEnumerable<T> source, IComparer<T>? comparer) { return OrderOf<T, T>(source, Itself, comparer, false); }
    public static System.Linq.IOrderedEnumerable<T> OrderDescending<T>(this IEnumerable<T> source) { return OrderOf<T, T>(source, Itself, null, true); }
    public static System.Linq.IOrderedEnumerable<T> OrderDescending<T>(this IEnumerable<T> source, IComparer<T>? comparer) { return OrderOf<T, T>(source, Itself, comparer, true); }
    public static System.Linq.IOrderedEnumerable<TSource> OrderBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return OrderOf(source, keySelector, null, false); }
    public static System.Linq.IOrderedEnumerable<TSource> OrderBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey>? comparer) { return OrderOf(source, keySelector, comparer, false); }
    public static System.Linq.IOrderedEnumerable<TSource> OrderByDescending<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return OrderOf(source, keySelector, null, true); }
    public static System.Linq.IOrderedEnumerable<TSource> OrderByDescending<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey>? comparer) { return OrderOf(source, keySelector, comparer, true); }
    public static System.Linq.IOrderedEnumerable<TSource> ThenBy<TSource, TKey>(this System.Linq.IOrderedEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return ThenOf(source, keySelector, null, false); }
    public static System.Linq.IOrderedEnumerable<TSource> ThenBy<TSource, TKey>(this System.Linq.IOrderedEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey>? comparer) { return ThenOf(source, keySelector, comparer, false); }
    public static System.Linq.IOrderedEnumerable<TSource> ThenByDescending<TSource, TKey>(this System.Linq.IOrderedEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return ThenOf(source, keySelector, null, true); }
    public static System.Linq.IOrderedEnumerable<TSource> ThenByDescending<TSource, TKey>(this System.Linq.IOrderedEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey>? comparer) { return ThenOf(source, keySelector, comparer, true); }

    // ---- groups

    private static Lookup<K, E> LookupOf<T, K, E>(IEnumerable<T> source, Func<T, K> key, Func<T, E> element, IEqualityComparer<K>? comparer)
    {
        Lookup<K, E> l = new Lookup<K, E>(comparer);
        foreach (T x in source)
            l.Find(key(x), true)!.items.Add(element(x));
        return l;
    }

    public static System.Linq.ILookup<TKey, TSource> ToLookup<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return ToLookup(source, keySelector, (IEqualityComparer<TKey>?)null); }

    public static System.Linq.ILookup<TKey, TSource> ToLookup<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        return LookupOf(source, keySelector, Itself, comparer);
    }

    public static System.Linq.ILookup<TKey, TElement> ToLookup<TSource, TKey, TElement>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector) { return ToLookup(source, keySelector, elementSelector, null); }

    public static System.Linq.ILookup<TKey, TElement> ToLookup<TSource, TKey, TElement>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector, IEqualityComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        Check(source, elementSelector, "elementSelector");
        return LookupOf(source, keySelector, elementSelector, comparer);
    }

    private static IEnumerable<System.Linq.IGrouping<K, E>> GroupOf<T, K, E>(IEnumerable<T> source, Func<T, K> key, Func<T, E> element, IEqualityComparer<K>? comparer)
    {
        List<Group<K, E>> l = LookupOf(source, key, element, comparer).Groups;
        for (int i = 0; i < l.Count; i++)
            yield return l[i];
    }

    private static IEnumerable<R> GroupOf<T, K, E, R>(IEnumerable<T> source, Func<T, K> key, Func<T, E> element, Func<K, IEnumerable<E>, R> result, IEqualityComparer<K>? comparer)
    {
        List<Group<K, E>> l = LookupOf(source, key, element, comparer).Groups;
        for (int i = 0; i < l.Count; i++)
            yield return result(l[i].key, l[i]);
    }

    public static IEnumerable<System.Linq.IGrouping<TKey, TSource>> GroupBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return GroupBy(source, keySelector, (IEqualityComparer<TKey>?)null); }

    public static IEnumerable<System.Linq.IGrouping<TKey, TSource>> GroupBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        return GroupOf<TSource, TKey, TSource>(source, keySelector, Itself, comparer);
    }

    public static IEnumerable<System.Linq.IGrouping<TKey, TElement>> GroupBy<TSource, TKey, TElement>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector) { return GroupBy(source, keySelector, elementSelector, (IEqualityComparer<TKey>?)null); }

    public static IEnumerable<System.Linq.IGrouping<TKey, TElement>> GroupBy<TSource, TKey, TElement>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector, IEqualityComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        Check(source, elementSelector, "elementSelector");
        return GroupOf(source, keySelector, elementSelector, comparer);
    }

    public static IEnumerable<TResult> GroupBy<TSource, TKey, TResult>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TKey, IEnumerable<TSource>, TResult> resultSelector) { return GroupBy(source, keySelector, resultSelector, null); }

    public static IEnumerable<TResult> GroupBy<TSource, TKey, TResult>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TKey, IEnumerable<TSource>, TResult> resultSelector, IEqualityComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        Check(source, resultSelector, "resultSelector");
        return GroupOf<TSource, TKey, TSource, TResult>(source, keySelector, Itself, resultSelector, comparer);
    }

    public static IEnumerable<TResult> GroupBy<TSource, TKey, TElement, TResult>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector, Func<TKey, IEnumerable<TElement>, TResult> resultSelector) { return GroupBy(source, keySelector, elementSelector, resultSelector, null); }

    public static IEnumerable<TResult> GroupBy<TSource, TKey, TElement, TResult>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector, Func<TKey, IEnumerable<TElement>, TResult> resultSelector, IEqualityComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        Check(source, elementSelector, "elementSelector");
        Check(source, resultSelector, "resultSelector");
        return GroupOf(source, keySelector, elementSelector, resultSelector, comparer);
    }

    public static IEnumerable<KeyValuePair<TKey, int>> CountBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey>? keyComparer = null) where TKey : notnull
    {
        Check(source, keySelector, "keySelector");
        return CountOf(source, keySelector, keyComparer);
    }

    private static IEnumerable<KeyValuePair<K, int>> CountOf<T, K>(IEnumerable<T> source, Func<T, K> key, IEqualityComparer<K>? comparer) where K : notnull
    {
        List<Group<K, T>> l = LookupOf<T, K, T>(source, key, Itself, comparer).Groups;
        for (int i = 0; i < l.Count; i++)
            yield return new KeyValuePair<K, int>(l[i].key, l[i].items.Count);
    }

    // ---- joins (a null key joins nothing)

    private static void Four(object? outer, object? inner, object? ok, object? ik, object? r)
    {
        if (outer == null)
            throw new ArgumentNullException("outer");
        if (inner == null)
            throw new ArgumentNullException("inner");
        if (ok == null)
            throw new ArgumentNullException("outerKeySelector");
        if (ik == null)
            throw new ArgumentNullException("innerKeySelector");
        if (r == null)
            throw new ArgumentNullException("resultSelector");
    }

    public static IEnumerable<TResult> Join<TOuter, TInner, TKey, TResult>(this IEnumerable<TOuter> outer, IEnumerable<TInner> inner, Func<TOuter, TKey> outerKeySelector, Func<TInner, TKey> innerKeySelector, Func<TOuter, TInner, TResult> resultSelector) { return Join(outer, inner, outerKeySelector, innerKeySelector, resultSelector, null); }

    public static IEnumerable<TResult> Join<TOuter, TInner, TKey, TResult>(this IEnumerable<TOuter> outer, IEnumerable<TInner> inner, Func<TOuter, TKey> outerKeySelector, Func<TInner, TKey> innerKeySelector, Func<TOuter, TInner, TResult> resultSelector, IEqualityComparer<TKey>? comparer)
    {
        Four(outer, inner, outerKeySelector, innerKeySelector, resultSelector);
        return JoinOf(outer, inner, outerKeySelector, innerKeySelector, resultSelector, comparer);
    }

    private static IEnumerable<R> JoinOf<O, I, K, R>(IEnumerable<O> outer, IEnumerable<I> inner, Func<O, K> ok, Func<I, K> ik, Func<O, I, R> result, IEqualityComparer<K>? comparer)
    {
        Lookup<K, I> l = LookupOf<I, K, I>(inner, ik, Itself, comparer);
        foreach (O o in outer)
        {
            K k = ok(o);
            Group<K, I>? g = k == null ? null : l.Find(k, false);
            if (g != null)
                for (int i = 0; i < g.items.Count; i++)
                    yield return result(o, g.items[i]);
        }
    }

    public static IEnumerable<TResult> GroupJoin<TOuter, TInner, TKey, TResult>(this IEnumerable<TOuter> outer, IEnumerable<TInner> inner, Func<TOuter, TKey> outerKeySelector, Func<TInner, TKey> innerKeySelector, Func<TOuter, IEnumerable<TInner>, TResult> resultSelector) { return GroupJoin(outer, inner, outerKeySelector, innerKeySelector, resultSelector, null); }

    public static IEnumerable<TResult> GroupJoin<TOuter, TInner, TKey, TResult>(this IEnumerable<TOuter> outer, IEnumerable<TInner> inner, Func<TOuter, TKey> outerKeySelector, Func<TInner, TKey> innerKeySelector, Func<TOuter, IEnumerable<TInner>, TResult> resultSelector, IEqualityComparer<TKey>? comparer)
    {
        Four(outer, inner, outerKeySelector, innerKeySelector, resultSelector);
        return GroupJoinOf(outer, inner, outerKeySelector, innerKeySelector, resultSelector, comparer);
    }

    private static IEnumerable<R> GroupJoinOf<O, I, K, R>(IEnumerable<O> outer, IEnumerable<I> inner, Func<O, K> ok, Func<I, K> ik, Func<O, IEnumerable<I>, R> result, IEqualityComparer<K>? comparer)
    {
        Lookup<K, I> l = LookupOf<I, K, I>(inner, ik, Itself, comparer);
        foreach (O o in outer)
        {
            K k = ok(o);
            Group<K, I>? g = k == null ? null : l.Find(k, false);
            yield return result(o, g == null ? Array.Empty<I>() : g);
        }
    }
}
