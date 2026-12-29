// System.Linq.Enumerable: Sum, Average, Min, Max (C# roadmap 4.1). Written out for
// each number type, as .NET's overloads are.

namespace M12.CoreLib.Bcl.Linq;

using System.Collections.Generic;

public static partial class Enumerable
{
    // ---- int

    public static int Sum(this IEnumerable<int> source)
    {
        Check(source);
        int s = 0;
        foreach (int x in source)
            s = checked(s + x);
        return (int)s;
    }

    public static int? Sum(this IEnumerable<int?> source)
    {
        Check(source);
        int s = 0;
        foreach (int? x in source)
            s = checked(s + x.GetValueOrDefault());
        return (int)s;
    }

    public static double Average(this IEnumerable<int> source)
    {
        Check(source);
        long s = 0;
        long n = 0;
        foreach (int x in source)
        {
            s = checked(s + x);
            n++;
        }
        return n == 0 ? throw NoElements() : (double)((double)s / n);
    }

    public static double? Average(this IEnumerable<int?> source)
    {
        Check(source);
        long s = 0;
        long n = 0;
        foreach (int? v in source)
            if (v.HasValue)
            {
                int x = v.GetValueOrDefault();
                s = checked(s + x);
                n++;
            }
        return n == 0 ? null : (double)((double)s / n);
    }

    public static int Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, int> selector) { return Sum(Select(source, selector)); }
    public static int? Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, int?> selector) { return Sum(Select(source, selector)); }
    public static double Average<TSource>(this IEnumerable<TSource> source, Func<TSource, int> selector) { return Average(Select(source, selector)); }
    public static double? Average<TSource>(this IEnumerable<TSource> source, Func<TSource, int?> selector) { return Average(Select(source, selector)); }

    public static int Min(this IEnumerable<int> source) { return Min<int>(source)!; }
    public static int? Min(this IEnumerable<int?> source) { return Min<int?>(source); }
    public static int Min<TSource>(this IEnumerable<TSource> source, Func<TSource, int> selector) { return Min<int>(Select(source, selector))!; }
    public static int? Min<TSource>(this IEnumerable<TSource> source, Func<TSource, int?> selector) { return Min<int?>(Select(source, selector)); }
    public static int Max(this IEnumerable<int> source) { return Max<int>(source)!; }
    public static int? Max(this IEnumerable<int?> source) { return Max<int?>(source); }
    public static int Max<TSource>(this IEnumerable<TSource> source, Func<TSource, int> selector) { return Max<int>(Select(source, selector))!; }
    public static int? Max<TSource>(this IEnumerable<TSource> source, Func<TSource, int?> selector) { return Max<int?>(Select(source, selector)); }

    // ---- long

    public static long Sum(this IEnumerable<long> source)
    {
        Check(source);
        long s = 0;
        foreach (long x in source)
            s = checked(s + x);
        return (long)s;
    }

    public static long? Sum(this IEnumerable<long?> source)
    {
        Check(source);
        long s = 0;
        foreach (long? x in source)
            s = checked(s + x.GetValueOrDefault());
        return (long)s;
    }

    public static double Average(this IEnumerable<long> source)
    {
        Check(source);
        long s = 0;
        long n = 0;
        foreach (long x in source)
        {
            s = checked(s + x);
            n++;
        }
        return n == 0 ? throw NoElements() : (double)((double)s / n);
    }

    public static double? Average(this IEnumerable<long?> source)
    {
        Check(source);
        long s = 0;
        long n = 0;
        foreach (long? v in source)
            if (v.HasValue)
            {
                long x = v.GetValueOrDefault();
                s = checked(s + x);
                n++;
            }
        return n == 0 ? null : (double)((double)s / n);
    }

    public static long Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, long> selector) { return Sum(Select(source, selector)); }
    public static long? Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, long?> selector) { return Sum(Select(source, selector)); }
    public static double Average<TSource>(this IEnumerable<TSource> source, Func<TSource, long> selector) { return Average(Select(source, selector)); }
    public static double? Average<TSource>(this IEnumerable<TSource> source, Func<TSource, long?> selector) { return Average(Select(source, selector)); }

    public static long Min(this IEnumerable<long> source) { return Min<long>(source)!; }
    public static long? Min(this IEnumerable<long?> source) { return Min<long?>(source); }
    public static long Min<TSource>(this IEnumerable<TSource> source, Func<TSource, long> selector) { return Min<long>(Select(source, selector))!; }
    public static long? Min<TSource>(this IEnumerable<TSource> source, Func<TSource, long?> selector) { return Min<long?>(Select(source, selector)); }
    public static long Max(this IEnumerable<long> source) { return Max<long>(source)!; }
    public static long? Max(this IEnumerable<long?> source) { return Max<long?>(source); }
    public static long Max<TSource>(this IEnumerable<TSource> source, Func<TSource, long> selector) { return Max<long>(Select(source, selector))!; }
    public static long? Max<TSource>(this IEnumerable<TSource> source, Func<TSource, long?> selector) { return Max<long?>(Select(source, selector)); }

    // ---- float

    public static float Sum(this IEnumerable<float> source)
    {
        Check(source);
        double s = 0;
        foreach (float x in source)
            s = s + x;
        return (float)s;
    }

    public static float? Sum(this IEnumerable<float?> source)
    {
        Check(source);
        double s = 0;
        foreach (float? x in source)
            s = s + x.GetValueOrDefault();
        return (float)s;
    }

    public static float Average(this IEnumerable<float> source)
    {
        Check(source);
        double s = 0;
        long n = 0;
        foreach (float x in source)
        {
            s = s + x;
            n++;
        }
        return n == 0 ? throw NoElements() : (float)((double)s / n);
    }

    public static float? Average(this IEnumerable<float?> source)
    {
        Check(source);
        double s = 0;
        long n = 0;
        foreach (float? v in source)
            if (v.HasValue)
            {
                float x = v.GetValueOrDefault();
                s = s + x;
                n++;
            }
        return n == 0 ? null : (float)((double)s / n);
    }

    public static float Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, float> selector) { return Sum(Select(source, selector)); }
    public static float? Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, float?> selector) { return Sum(Select(source, selector)); }
    public static float Average<TSource>(this IEnumerable<TSource> source, Func<TSource, float> selector) { return Average(Select(source, selector)); }
    public static float? Average<TSource>(this IEnumerable<TSource> source, Func<TSource, float?> selector) { return Average(Select(source, selector)); }

    public static float Min(this IEnumerable<float> source) { return Min<float>(source)!; }
    public static float? Min(this IEnumerable<float?> source) { return Min<float?>(source); }
    public static float Min<TSource>(this IEnumerable<TSource> source, Func<TSource, float> selector) { return Min<float>(Select(source, selector))!; }
    public static float? Min<TSource>(this IEnumerable<TSource> source, Func<TSource, float?> selector) { return Min<float?>(Select(source, selector)); }
    public static float Max(this IEnumerable<float> source) { return Max<float>(source)!; }
    public static float? Max(this IEnumerable<float?> source) { return Max<float?>(source); }
    public static float Max<TSource>(this IEnumerable<TSource> source, Func<TSource, float> selector) { return Max<float>(Select(source, selector))!; }
    public static float? Max<TSource>(this IEnumerable<TSource> source, Func<TSource, float?> selector) { return Max<float?>(Select(source, selector)); }

    // ---- double

    public static double Sum(this IEnumerable<double> source)
    {
        Check(source);
        double s = 0;
        foreach (double x in source)
            s = s + x;
        return (double)s;
    }

    public static double? Sum(this IEnumerable<double?> source)
    {
        Check(source);
        double s = 0;
        foreach (double? x in source)
            s = s + x.GetValueOrDefault();
        return (double)s;
    }

    public static double Average(this IEnumerable<double> source)
    {
        Check(source);
        double s = 0;
        long n = 0;
        foreach (double x in source)
        {
            s = s + x;
            n++;
        }
        return n == 0 ? throw NoElements() : (double)((double)s / n);
    }

    public static double? Average(this IEnumerable<double?> source)
    {
        Check(source);
        double s = 0;
        long n = 0;
        foreach (double? v in source)
            if (v.HasValue)
            {
                double x = v.GetValueOrDefault();
                s = s + x;
                n++;
            }
        return n == 0 ? null : (double)((double)s / n);
    }

    public static double Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, double> selector) { return Sum(Select(source, selector)); }
    public static double? Sum<TSource>(this IEnumerable<TSource> source, Func<TSource, double?> selector) { return Sum(Select(source, selector)); }
    public static double Average<TSource>(this IEnumerable<TSource> source, Func<TSource, double> selector) { return Average(Select(source, selector)); }
    public static double? Average<TSource>(this IEnumerable<TSource> source, Func<TSource, double?> selector) { return Average(Select(source, selector)); }

    public static double Min(this IEnumerable<double> source) { return Min<double>(source)!; }
    public static double? Min(this IEnumerable<double?> source) { return Min<double?>(source); }
    public static double Min<TSource>(this IEnumerable<TSource> source, Func<TSource, double> selector) { return Min<double>(Select(source, selector))!; }
    public static double? Min<TSource>(this IEnumerable<TSource> source, Func<TSource, double?> selector) { return Min<double?>(Select(source, selector)); }
    public static double Max(this IEnumerable<double> source) { return Max<double>(source)!; }
    public static double? Max(this IEnumerable<double?> source) { return Max<double?>(source); }
    public static double Max<TSource>(this IEnumerable<TSource> source, Func<TSource, double> selector) { return Max<double>(Select(source, selector))!; }
    public static double? Max<TSource>(this IEnumerable<TSource> source, Func<TSource, double?> selector) { return Max<double?>(Select(source, selector)); }

    // ---- any order. A NaN is below every number: it is a Min, and a Max only
    // when nothing else is there; a null does not take part

    public static TSource? Min<TSource>(this IEnumerable<TSource> source) { return Min(source, (IComparer<TSource>?)null); }

    public static TSource? Min<TSource>(this IEnumerable<TSource> source, IComparer<TSource>? comparer)
    {
        Check(source);
        return MostBy(source, Itself, comparer, -1);
    }

    public static TResult? Min<TSource, TResult>(this IEnumerable<TSource> source, Func<TSource, TResult> selector) { return Min<TResult>(Select(source, selector)); }

    public static TSource? MinBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return MinBy(source, keySelector, null); }

    public static TSource? MinBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        return MostBy(source, keySelector, comparer, -1);
    }

    public static TSource? Max<TSource>(this IEnumerable<TSource> source) { return Max(source, (IComparer<TSource>?)null); }

    public static TSource? Max<TSource>(this IEnumerable<TSource> source, IComparer<TSource>? comparer)
    {
        Check(source);
        return MostBy(source, Itself, comparer, 1);
    }

    public static TResult? Max<TSource, TResult>(this IEnumerable<TSource> source, Func<TSource, TResult> selector) { return Max<TResult>(Select(source, selector)); }

    public static TSource? MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector) { return MaxBy(source, keySelector, null); }

    public static TSource? MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey>? comparer)
    {
        Check(source, keySelector, "keySelector");
        return MostBy(source, keySelector, comparer, 1);
    }

    private static T? MostBy<T, K>(IEnumerable<T> source, Func<T, K> key, IComparer<K>? comparer, int sign)
    {
        T best = default!;
        K bestKey = default!;
        bool any = false;
        foreach (T x in source)
        {
            K k = key(x);
            if (!any)
            {
                any = true;
                best = x;
                bestKey = k;
                continue;
            }
            if (k == null)
                continue;
            int c = bestKey == null ? sign : comparer == null ? ByType.Compare<K>(k, bestKey) : comparer.Compare(k, bestKey);
            if (sign < 0 ? c < 0 : c > 0)
            {
                best = x;
                bestKey = k;
            }
        }
        if (!any && default(T) != null)
            throw NoElements();
        return any ? best : default;
    }
}
