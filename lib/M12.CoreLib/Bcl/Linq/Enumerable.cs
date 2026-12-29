// System.Linq.Enumerable (C# roadmap 4.1): the operators over IEnumerable<T>.
// Lazy operators are iterators behind a method that checks its arguments at once,
// as .NET does. Grouping, joins, order: LinqGrouping.cs; sums: LinqNumbers.cs.

namespace M12.CoreLib.Bcl.Linq;

using System.Collections;
using System.Collections.Generic;

public static partial class Enumerable
{
    internal static void Check(object? source)
    {
        if (source == null)
            throw new ArgumentNullException("source");
    }

    internal static void Check(object? source, object? f, string name)
    {
        if (source == null)
            throw new ArgumentNullException("source");
        if (f == null)
            throw new ArgumentNullException(name);
    }

    internal static InvalidOperationException NoElements() { return new InvalidOperationException("Sequence contains no elements"); }
    internal static InvalidOperationException NoMatch() { return new InvalidOperationException("Sequence contains no matching element"); }
    internal static InvalidOperationException MoreThanOne() { return new InvalidOperationException("Sequence contains more than one element"); }
    internal static InvalidOperationException MoreThanOneMatch() { return new InvalidOperationException("Sequence contains more than one matching element"); }

    // ---- make

    public static IEnumerable<TResult> Empty<TResult>() { return Array.Empty<TResult>(); }

    public static IEnumerable<int> Range(int start, int count)
    {
        if (count < 0 || (long)start + count - 1 > int.MaxValue)
            throw new ArgumentOutOfRangeException("count");
        return RangeOf(start, count);
    }

    private static IEnumerable<int> RangeOf(int start, int count)
    {
        for (int i = 0; i < count; i++)
            yield return start + i;
    }

    public static IEnumerable<TResult> Repeat<TResult>(TResult element, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException("count");
        return RepeatOf(element, count);
    }

    private static IEnumerable<T> RepeatOf<T>(T element, int count)
    {
        for (int i = 0; i < count; i++)
            yield return element;
    }

    public static IEnumerable<TSource> AsEnumerable<TSource>(this IEnumerable<TSource> source) { return source; }

    // ---- filter and map

    public static IEnumerable<TSource> Where<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        return WhereOf(source, predicate);
    }

    private static IEnumerable<T> WhereOf<T>(IEnumerable<T> source, Func<T, bool> predicate)
    {
        foreach (T x in source)
            if (predicate(x))
                yield return x;
    }

    public static IEnumerable<TSource> Where<TSource>(this IEnumerable<TSource> source, Func<TSource, int, bool> predicate)
    {
        Check(source, predicate, "predicate");
        return WhereOf(source, predicate);
    }

    private static IEnumerable<T> WhereOf<T>(IEnumerable<T> source, Func<T, int, bool> predicate)
    {
        int i = 0;
        foreach (T x in source)
            if (predicate(x, i++))
                yield return x;
    }

    public static IEnumerable<TResult> Select<TSource, TResult>(this IEnumerable<TSource> source, Func<TSource, TResult> selector)
    {
        Check(source, selector, "selector");
        return SelectOf(source, selector);
    }

    private static IEnumerable<R> SelectOf<T, R>(IEnumerable<T> source, Func<T, R> selector)
    {
        foreach (T x in source)
            yield return selector(x);
    }

    public static IEnumerable<TResult> Select<TSource, TResult>(this IEnumerable<TSource> source, Func<TSource, int, TResult> selector)
    {
        Check(source, selector, "selector");
        return SelectOf(source, selector);
    }

    private static IEnumerable<R> SelectOf<T, R>(IEnumerable<T> source, Func<T, int, R> selector)
    {
        int i = 0;
        foreach (T x in source)
            yield return selector(x, i++);
    }

    public static IEnumerable<TResult> SelectMany<TSource, TResult>(this IEnumerable<TSource> source, Func<TSource, IEnumerable<TResult>> selector)
    {
        Check(source, selector, "selector");
        return ManyOf(source, selector);
    }

    private static IEnumerable<R> ManyOf<T, R>(IEnumerable<T> source, Func<T, IEnumerable<R>> selector)
    {
        foreach (T x in source)
            foreach (R r in selector(x))
                yield return r;
    }

    public static IEnumerable<TResult> SelectMany<TSource, TResult>(this IEnumerable<TSource> source, Func<TSource, int, IEnumerable<TResult>> selector)
    {
        Check(source, selector, "selector");
        return ManyOf(source, selector);
    }

    private static IEnumerable<R> ManyOf<T, R>(IEnumerable<T> source, Func<T, int, IEnumerable<R>> selector)
    {
        int i = 0;
        foreach (T x in source)
            foreach (R r in selector(x, i++))
                yield return r;
    }

    public static IEnumerable<TResult> SelectMany<TSource, TCollection, TResult>(this IEnumerable<TSource> source, Func<TSource, IEnumerable<TCollection>> collectionSelector, Func<TSource, TCollection, TResult> resultSelector)
    {
        Check(source, collectionSelector, "collectionSelector");
        Check(source, resultSelector, "resultSelector");
        return ManyOf(source, collectionSelector, resultSelector);
    }

    private static IEnumerable<R> ManyOf<T, C, R>(IEnumerable<T> source, Func<T, IEnumerable<C>> collection, Func<T, C, R> result)
    {
        foreach (T x in source)
            foreach (C c in collection(x))
                yield return result(x, c);
    }

    public static IEnumerable<TResult> Cast<TResult>(this IEnumerable source)
    {
        Check(source);
        return source is IEnumerable<TResult> s ? s : CastOf<TResult>(source);
    }

    private static IEnumerable<T> CastOf<T>(IEnumerable source)
    {
        foreach (object? x in source)
            yield return (T)x!;
    }

    public static IEnumerable<TResult> OfType<TResult>(this IEnumerable source)
    {
        Check(source);
        return TypeOf<TResult>(source);
    }

    private static IEnumerable<T> TypeOf<T>(IEnumerable source)
    {
        foreach (object? x in source)
            if (x is T t)
                yield return t;
    }

    // ---- parts

    public static IEnumerable<TSource> Take<TSource>(this IEnumerable<TSource> source, int count)
    {
        Check(source);
        return count <= 0 ? Array.Empty<TSource>() : TakeOf(source, count);
    }

    private static IEnumerable<T> TakeOf<T>(IEnumerable<T> source, int count)
    {
        foreach (T x in source)
        {
            yield return x;
            if (--count == 0)
                break;
        }
    }

    public static IEnumerable<TSource> Take<TSource>(this IEnumerable<TSource> source, Range range)
    {
        Check(source);
        return PartOf(source, range);
    }

    private static IEnumerable<T> PartOf<T>(IEnumerable<T> source, Range range)
    {
        if (!range.Start.IsFromEnd && !range.End.IsFromEnd)
        {
            int i = 0;
            int end = range.End.Value;
            if (end > range.Start.Value)
                foreach (T x in source)
                {
                    if (i >= range.Start.Value)
                        yield return x;
                    if (++i >= end)
                        break;
                }
            yield break;
        }
        T[] a = ToArray(source);
        int from = Math.Max(0, range.Start.GetOffset(a.Length));
        int to = Math.Min(a.Length, range.End.GetOffset(a.Length));
        for (int i = from; i < to; i++)
            yield return a[i];
    }

    public static IEnumerable<TSource> Skip<TSource>(this IEnumerable<TSource> source, int count)
    {
        Check(source);
        return SkipOf(source, count);
    }

    private static IEnumerable<T> SkipOf<T>(IEnumerable<T> source, int count)
    {
        foreach (T x in source)
            if (count > 0)
                count--;
            else
                yield return x;
    }

    public static IEnumerable<TSource> TakeWhile<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        return TakeWhileOf(source, (x, i) => predicate(x));
    }

    public static IEnumerable<TSource> TakeWhile<TSource>(this IEnumerable<TSource> source, Func<TSource, int, bool> predicate)
    {
        Check(source, predicate, "predicate");
        return TakeWhileOf(source, predicate);
    }

    private static IEnumerable<T> TakeWhileOf<T>(IEnumerable<T> source, Func<T, int, bool> predicate)
    {
        int i = 0;
        foreach (T x in source)
        {
            if (!predicate(x, i++))
                break;
            yield return x;
        }
    }

    public static IEnumerable<TSource> SkipWhile<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        return SkipWhileOf(source, (x, i) => predicate(x));
    }

    public static IEnumerable<TSource> SkipWhile<TSource>(this IEnumerable<TSource> source, Func<TSource, int, bool> predicate)
    {
        Check(source, predicate, "predicate");
        return SkipWhileOf(source, predicate);
    }

    private static IEnumerable<T> SkipWhileOf<T>(IEnumerable<T> source, Func<T, int, bool> predicate)
    {
        int i = 0;
        bool on = false;
        foreach (T x in source)
        {
            if (!on && !predicate(x, i++))
                on = true;
            if (on)
                yield return x;
        }
    }

    public static IEnumerable<TSource> TakeLast<TSource>(this IEnumerable<TSource> source, int count)
    {
        Check(source);
        return count <= 0 ? Array.Empty<TSource>() : TakeLastOf(source, count);
    }

    private static IEnumerable<T> TakeLastOf<T>(IEnumerable<T> source, int count)
    {
        T[] a = ToArray(source);
        for (int i = Math.Max(0, a.Length - count); i < a.Length; i++)
            yield return a[i];
    }

    public static IEnumerable<TSource> SkipLast<TSource>(this IEnumerable<TSource> source, int count)
    {
        Check(source);
        return SkipLastOf(source, Math.Max(count, 0));
    }

    private static IEnumerable<T> SkipLastOf<T>(IEnumerable<T> source, int count)
    {
        Queue<T> held = new Queue<T>();
        foreach (T x in source)
        {
            held.Enqueue(x);
            if (held.Count > count)
                yield return held.Dequeue();
        }
    }

    public static IEnumerable<TSource[]> Chunk<TSource>(this IEnumerable<TSource> source, int size)
    {
        Check(source);
        if (size < 1)
            throw new ArgumentOutOfRangeException("size");
        return ChunkOf(source, size);
    }

    private static IEnumerable<T[]> ChunkOf<T>(IEnumerable<T> source, int size)
    {
        List<T> part = new List<T>();
        foreach (T x in source)
        {
            part.Add(x);
            if (part.Count == size)
            {
                yield return part.ToArray();
                part.Clear();
            }
        }
        if (part.Count > 0)
            yield return part.ToArray();
    }

    // ---- join sequences

    public static IEnumerable<TSource> Concat<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second)
    {
        Both(first, second);
        return ConcatOf(first, second);
    }

    private static void Both(object? first, object? second)
    {
        if (first == null)
            throw new ArgumentNullException("first");
        if (second == null)
            throw new ArgumentNullException("second");
    }

    private static IEnumerable<T> ConcatOf<T>(IEnumerable<T> first, IEnumerable<T> second)
    {
        foreach (T x in first)
            yield return x;
        foreach (T x in second)
            yield return x;
    }

    public static IEnumerable<TSource> Append<TSource>(this IEnumerable<TSource> source, TSource element)
    {
        Check(source);
        return AppendOf(source, element);
    }

    private static IEnumerable<T> AppendOf<T>(IEnumerable<T> source, T element)
    {
        foreach (T x in source)
            yield return x;
        yield return element;
    }

    public static IEnumerable<TSource> Prepend<TSource>(this IEnumerable<TSource> source, TSource element)
    {
        Check(source);
        return PrependOf(source, element);
    }

    private static IEnumerable<T> PrependOf<T>(IEnumerable<T> source, T element)
    {
        yield return element;
        foreach (T x in source)
            yield return x;
    }

    public static IEnumerable<TSource?> DefaultIfEmpty<TSource>(this IEnumerable<TSource> source) { return DefaultIfEmpty(source, default!)!; }

    public static IEnumerable<TSource> DefaultIfEmpty<TSource>(this IEnumerable<TSource> source, TSource defaultValue)
    {
        Check(source);
        return DefaultOf(source, defaultValue);
    }

    private static IEnumerable<T> DefaultOf<T>(IEnumerable<T> source, T value)
    {
        bool any = false;
        foreach (T x in source)
        {
            any = true;
            yield return x;
        }
        if (!any)
            yield return value;
    }

    public static IEnumerable<TResult> Zip<TFirst, TSecond, TResult>(this IEnumerable<TFirst> first, IEnumerable<TSecond> second, Func<TFirst, TSecond, TResult> resultSelector)
    {
        Both(first, second);
        if (resultSelector == null)
            throw new ArgumentNullException("resultSelector");
        return ZipOf(first, second, resultSelector);
    }

    public static IEnumerable<(TFirst First, TSecond Second)> Zip<TFirst, TSecond>(this IEnumerable<TFirst> first, IEnumerable<TSecond> second)
    {
        Both(first, second);
        return ZipOf(first, second, (a, b) => (a, b));
    }

    public static IEnumerable<(TFirst First, TSecond Second, TThird Third)> Zip<TFirst, TSecond, TThird>(this IEnumerable<TFirst> first, IEnumerable<TSecond> second, IEnumerable<TThird> third)
    {
        Both(first, second);
        if (third == null)
            throw new ArgumentNullException("third");
        return ZipThree(first, second, third);
    }

    private static IEnumerable<(A, B, C)> ZipThree<A, B, C>(IEnumerable<A> first, IEnumerable<B> second, IEnumerable<C> third)
    {
        using (IEnumerator<A> a = first.GetEnumerator())
            using (IEnumerator<B> b = second.GetEnumerator())
                using (IEnumerator<C> c = third.GetEnumerator())
                    while (a.MoveNext() && b.MoveNext() && c.MoveNext())
                        yield return (a.Current, b.Current, c.Current);
    }

    private static IEnumerable<R> ZipOf<A, B, R>(IEnumerable<A> first, IEnumerable<B> second, Func<A, B, R> f)
    {
        using (IEnumerator<A> a = first.GetEnumerator())
            using (IEnumerator<B> b = second.GetEnumerator())
                while (a.MoveNext() && b.MoveNext())
                    yield return f(a.Current, b.Current);
    }

    public static IEnumerable<(int Index, TSource Item)> Index<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        return SelectOf(source, (x, i) => (i, x));
    }

    public static IEnumerable<TSource> Reverse<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        return ReverseOf(source);
    }

    public static IEnumerable<TSource> Reverse<TSource>(this TSource[] source)
    {
        Check(source);
        return ReverseOf(source);
    }

    private static IEnumerable<T> ReverseOf<T>(IEnumerable<T> source)
    {
        T[] a = ToArray(source);
        for (int i = a.Length - 1; i >= 0; i--)
            yield return a[i];
    }

    // ---- sets

    public static IEnumerable<TSource> Distinct<TSource>(this IEnumerable<TSource> source) { return Distinct(source, null); }

    public static IEnumerable<TSource> Distinct<TSource>(this IEnumerable<TSource> source, IEqualityComparer<TSource>? comparer)
    {
        Check(source);
        return DistinctOf(source, comparer);
    }

    private static IEnumerable<T> DistinctOf<T>(IEnumerable<T> source, IEqualityComparer<T>? comparer)
    {
        HashSet<T> seen = new HashSet<T>(comparer);
        foreach (T x in source)
            if (seen.Add(x))
                yield return x;
    }

    public static IEnumerable<TSource> DistinctBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return DistinctBy(source, keySelector, null); }

    public static IEnumerable<TSource> DistinctBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        return DistinctByOf(source, keySelector, comparer);
    }

    private static IEnumerable<T> DistinctByOf<T, K>(IEnumerable<T> source, Func<T, K> key, IEqualityComparer<K>? comparer)
    {
        HashSet<K> seen = new HashSet<K>(comparer);
        foreach (T x in source)
            if (seen.Add(key(x)))
                yield return x;
    }

    public static IEnumerable<TSource> Union<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second) { return Union(first, second, null); }

    public static IEnumerable<TSource> Union<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second, IEqualityComparer<TSource>? comparer)
    {
        Both(first, second);
        return DistinctOf(ConcatOf(first, second), comparer);
    }

    public static IEnumerable<TSource> Except<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second) { return Except(first, second, null); }

    public static IEnumerable<TSource> Except<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second, IEqualityComparer<TSource>? comparer)
    {
        Both(first, second);
        return ExceptOf(first, second, comparer);
    }

    private static IEnumerable<T> ExceptOf<T>(IEnumerable<T> first, IEnumerable<T> second, IEqualityComparer<T>? comparer)
    {
        HashSet<T> not = new HashSet<T>(second, comparer);
        foreach (T x in first)
            if (not.Add(x))
                yield return x;
    }

    public static IEnumerable<TSource> Intersect<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second) { return Intersect(first, second, null); }

    public static IEnumerable<TSource> Intersect<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second, IEqualityComparer<TSource>? comparer)
    {
        Both(first, second);
        return IntersectOf(first, second, comparer);
    }

    private static IEnumerable<T> IntersectOf<T>(IEnumerable<T> first, IEnumerable<T> second, IEqualityComparer<T>? comparer)
    {
        HashSet<T> also = new HashSet<T>(second, comparer);
        foreach (T x in first)
            if (also.Remove(x))
                yield return x;
    }

    // ---- one element

    public static TSource First<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        foreach (TSource x in source)
            return x;
        throw NoElements();
    }

    public static TSource First<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        foreach (TSource x in source)
            if (predicate(x))
                return x;
        throw NoMatch();
    }

    public static TSource? FirstOrDefault<TSource>(this IEnumerable<TSource> source) { return FirstOrDefault(source, default(TSource)!); }

    public static TSource FirstOrDefault<TSource>(this IEnumerable<TSource> source, TSource defaultValue)
    {
        Check(source);
        foreach (TSource x in source)
            return x;
        return defaultValue;
    }

    public static TSource? FirstOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate) { return FirstOrDefault(source, predicate, default!); }

    public static TSource FirstOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate, TSource defaultValue)
    {
        Check(source, predicate, "predicate");
        foreach (TSource x in source)
            if (predicate(x))
                return x;
        return defaultValue;
    }

    private static bool LastOf<T>(IEnumerable<T> source, Func<T, bool>? predicate, ref T last)
    {
        if (source is IList<T> l)
        {
            for (int i = l.Count - 1; i >= 0; i--)
            {
                T x = l[i];
                if (predicate == null || predicate(x))
                {
                    last = x;
                    return true;
                }
            }
            return false;
        }
        bool any = false;
        foreach (T x in source)
            if (predicate == null || predicate(x))
            {
                last = x;
                any = true;
            }
        return any;
    }

    public static TSource Last<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        TSource r = default!;
        return LastOf(source, null, ref r) ? r : throw NoElements();
    }

    public static TSource Last<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        TSource r = default!;
        return LastOf(source, predicate, ref r) ? r : throw NoMatch();
    }

    public static TSource? LastOrDefault<TSource>(this IEnumerable<TSource> source) { return LastOrDefault(source, default(TSource)!); }

    public static TSource LastOrDefault<TSource>(this IEnumerable<TSource> source, TSource defaultValue)
    {
        Check(source);
        LastOf(source, null, ref defaultValue);
        return defaultValue;
    }

    public static TSource? LastOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate) { return LastOrDefault(source, predicate, default!); }

    public static TSource LastOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate, TSource defaultValue)
    {
        Check(source, predicate, "predicate");
        LastOf(source, predicate, ref defaultValue);
        return defaultValue;
    }

    private static bool SingleOf<T>(IEnumerable<T> source, Func<T, bool>? predicate, ref T one)
    {
        bool any = false;
        foreach (T x in source)
            if (predicate == null || predicate(x))
            {
                if (any)
                    throw predicate == null ? MoreThanOne() : MoreThanOneMatch();
                one = x;
                any = true;
            }
        return any;
    }

    public static TSource Single<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        TSource r = default!;
        return SingleOf(source, null, ref r) ? r : throw NoElements();
    }

    public static TSource Single<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        TSource r = default!;
        return SingleOf(source, predicate, ref r) ? r : throw NoMatch();
    }

    public static TSource? SingleOrDefault<TSource>(this IEnumerable<TSource> source) { return SingleOrDefault(source, default(TSource)!); }

    public static TSource SingleOrDefault<TSource>(this IEnumerable<TSource> source, TSource defaultValue)
    {
        Check(source);
        SingleOf(source, null, ref defaultValue);
        return defaultValue;
    }

    public static TSource? SingleOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate) { return SingleOrDefault(source, predicate, default!); }

    public static TSource SingleOrDefault<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate, TSource defaultValue)
    {
        Check(source, predicate, "predicate");
        SingleOf(source, predicate, ref defaultValue);
        return defaultValue;
    }

    private static bool At<T>(IEnumerable<T> source, Index index, ref T r)
    {
        if (index.IsFromEnd || source is IList<T>)
        {
            IList<T> l = source as IList<T> ?? ToArray(source);
            int i = index.GetOffset(l.Count);
            if (i < 0 || i >= l.Count)
                return false;
            r = l[i];
            return true;
        }
        int at = index.Value;
        foreach (T x in source)
            if (at-- == 0)
            {
                r = x;
                return true;
            }
        return false;
    }

    public static TSource ElementAt<TSource>(this IEnumerable<TSource> source, int index)
    {
        Check(source);
        TSource r = default!;
        return index >= 0 && At(source, new Index(index), ref r) ? r : throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
    }

    public static TSource ElementAt<TSource>(this IEnumerable<TSource> source, Index index)
    {
        Check(source);
        TSource r = default!;
        return At(source, index, ref r) ? r : throw new ArgumentOutOfRangeException("index", "Index was out of range. Must be non-negative and less than the size of the collection.");
    }

    public static TSource? ElementAtOrDefault<TSource>(this IEnumerable<TSource> source, int index)
    {
        Check(source);
        TSource r = default!;
        if (index >= 0)
            At(source, new Index(index), ref r);
        return r;
    }

    public static TSource? ElementAtOrDefault<TSource>(this IEnumerable<TSource> source, Index index)
    {
        Check(source);
        TSource r = default!;
        At(source, index, ref r);
        return r;
    }

    // ---- questions

    public static bool Any<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        foreach (TSource x in source)
            return true;
        return false;
    }

    public static bool Any<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        foreach (TSource x in source)
            if (predicate(x))
                return true;
        return false;
    }

    public static bool All<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        foreach (TSource x in source)
            if (!predicate(x))
                return false;
        return true;
    }

    public static bool Contains<TSource>(this IEnumerable<TSource> source, TSource value)
    {
        Check(source);
        if (source is ICollection<TSource> c)
            return c.Contains(value);
        return Contains(source, value, null);
    }

    public static bool Contains<TSource>(this IEnumerable<TSource> source, TSource value, IEqualityComparer<TSource>? comparer)
    {
        Check(source);
        foreach (TSource x in source)
            if (comparer == null ? ByType.Equal<TSource>(x, value) : comparer.Equals(x, value))
                return true;
        return false;
    }

    public static bool SequenceEqual<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second) { return SequenceEqual(first, second, null); }

    public static bool SequenceEqual<TSource>(this IEnumerable<TSource> first, IEnumerable<TSource> second, IEqualityComparer<TSource>? comparer)
    {
        Both(first, second);
        using (IEnumerator<TSource> a = first.GetEnumerator())
            using (IEnumerator<TSource> b = second.GetEnumerator())
            {
                while (a.MoveNext())
                {
                    if (!b.MoveNext())
                        return false;
                    if (!(comparer == null ? ByType.Equal<TSource>(a.Current, b.Current) : comparer.Equals(a.Current, b.Current)))
                        return false;
                }
                return !b.MoveNext();
            }
    }

    public static int Count<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        if (TryGetNonEnumeratedCount(source, out int n))
            return n;
        foreach (TSource x in source)
            n = checked(n + 1);
        return n;
    }

    public static bool TryGetNonEnumeratedCount<TSource>(this IEnumerable<TSource> source, out int count)
    {
        Check(source);
        if (source is ICollection<TSource> c)
        {
            count = c.Count;
            return true;
        }
        if (source is ICollection d)
        {
            count = d.Count;
            return true;
        }
        count = 0;
        return false;
    }

    public static int Count<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        int n = 0;
        foreach (TSource x in source)
            if (predicate(x))
                n = checked(n + 1);
        return n;
    }

    public static long LongCount<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        long n = 0;
        foreach (TSource x in source)
            n++;
        return n;
    }

    public static long LongCount<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        Check(source, predicate, "predicate");
        long n = 0;
        foreach (TSource x in source)
            if (predicate(x))
                n++;
        return n;
    }

    // ---- fold

    public static TSource Aggregate<TSource>(this IEnumerable<TSource> source, Func<TSource, TSource, TSource> func)
    {
        Check(source, func, "func");
        using (IEnumerator<TSource> e = source.GetEnumerator())
        {
            if (!e.MoveNext())
                throw NoElements();
            TSource r = e.Current;
            while (e.MoveNext())
                r = func(r, e.Current);
            return r;
        }
    }

    public static TAccumulate Aggregate<TSource, TAccumulate>(this IEnumerable<TSource> source, TAccumulate seed, Func<TAccumulate, TSource, TAccumulate> func)
    {
        Check(source, func, "func");
        foreach (TSource x in source)
            seed = func(seed, x);
        return seed;
    }

    public static TResult Aggregate<TSource, TAccumulate, TResult>(this IEnumerable<TSource> source, TAccumulate seed, Func<TAccumulate, TSource, TAccumulate> func, Func<TAccumulate, TResult> resultSelector)
    {
        Check(source, func, "func");
        Check(source, resultSelector, "resultSelector");
        return resultSelector(Aggregate(source, seed, func));
    }

    // ---- collections

    public static TSource[] ToArray<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        if (source is ICollection<TSource> c)
        {
            if (c.Count == 0)
                return Array.Empty<TSource>();
            TSource[] a = new TSource[c.Count];
            c.CopyTo(a, 0);
            return a;
        }
        return ToList(source).ToArray();
    }

    public static List<TSource> ToList<TSource>(this IEnumerable<TSource> source)
    {
        Check(source);
        return new List<TSource>(source);
    }

    public static HashSet<TSource> ToHashSet<TSource>(this IEnumerable<TSource> source) { return ToHashSet(source, null); }

    public static HashSet<TSource> ToHashSet<TSource>(this IEnumerable<TSource> source, IEqualityComparer<TSource>? comparer)
    {
        Check(source);
        return new HashSet<TSource>(source, comparer);
    }

    public static Dictionary<TKey, TValue> ToDictionary<TKey, TValue>(this IEnumerable<KeyValuePair<TKey, TValue>> source) where TKey : notnull
    {
        Check(source);
        return new Dictionary<TKey, TValue>(source);
    }

    public static Dictionary<TKey, TValue> ToDictionary<TKey, TValue>(this IEnumerable<(TKey Key, TValue Value)> source) where TKey : notnull
    {
        Check(source);
        Dictionary<TKey, TValue> d = new Dictionary<TKey, TValue>();
        foreach ((TKey k, TValue v) in source)
            d.Add(k, v);
        return d;
    }

    public static Dictionary<TKey, TSource> ToDictionary<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) where TKey : notnull { return ToDictionary(source, keySelector, (IEqualityComparer<TKey>?)null); }

    public static Dictionary<TKey, TSource> ToDictionary<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey>? comparer) where TKey : notnull
    {
        Check(source, keySelector, "keySelector");
        Dictionary<TKey, TSource> d = new Dictionary<TKey, TSource>(comparer);
        foreach (TSource x in source)
            d.Add(keySelector(x), x);
        return d;
    }

    public static Dictionary<TKey, TElement> ToDictionary<TSource, TKey, TElement>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector) where TKey : notnull { return ToDictionary(source, keySelector, elementSelector, null); }

    public static Dictionary<TKey, TElement> ToDictionary<TSource, TKey, TElement>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, Func<TSource, TElement> elementSelector, IEqualityComparer<TKey>? comparer) where TKey : notnull
    {
        Check(source, keySelector, "keySelector");
        Check(source, elementSelector, "elementSelector");
        Dictionary<TKey, TElement> d = new Dictionary<TKey, TElement>(comparer);
        foreach (TSource x in source)
            d.Add(keySelector(x), elementSelector(x));
        return d;
    }
}
