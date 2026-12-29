// System.MemoryExtensions: spans over arrays and strings, searching them
// (M12.CoreLib/CorlibString.cs has AsSpan(string)).

namespace M12.CoreLib.Bcl;

using System.Collections.Generic;

public static class CorlibMemoryExtensions
{
    public static System.ReadOnlySpan<char> AsSpan(this string? text, int start)
    {
        if (text == null)
            return start == 0 ? default : throw new ArgumentOutOfRangeException("start");
        return Whole(text).Slice(start);
    }

    public static System.ReadOnlySpan<char> AsSpan(this string? text, int start, int length)
    {
        if (text == null)
            return start == 0 && length == 0 ? default : throw new ArgumentOutOfRangeException("start");
        return Whole(text).Slice(start, length);
    }

    public static System.ReadOnlySpan<char> AsSpan(this string? text, Range range)
    {
        (int from, int n) = range.GetOffsetAndLength(text == null ? 0 : text.Length);
        return AsSpan(text, from, n);
    }

    private static System.ReadOnlySpan<char> Whole(string text) { return text; }

    public static System.Span<T> AsSpan<T>(this T[]? array) { return new System.Span<T>(array); }

    public static System.Span<T> AsSpan<T>(this T[]? array, int start)
    {
        if (array == null)
            return start == 0 ? default : throw new ArgumentOutOfRangeException();
        if ((uint)start > (uint)array.Length)
            throw new ArgumentOutOfRangeException();
        return new System.Span<T>(array, start, array.Length - start);
    }

    public static System.Span<T> AsSpan<T>(this T[]? array, int start, int length) { return new System.Span<T>(array, start, length); }

    public static System.Span<T> AsSpan<T>(this T[]? array, Range range)
    {
        (int from, int n) = range.GetOffsetAndLength(array == null ? 0 : array.Length);
        return new System.Span<T>(array, from, n);
    }

    public static void CopyTo<T>(this T[]? source, System.Span<T> destination) { new System.ReadOnlySpan<T>(source).CopyTo(destination); }

    public static bool SequenceEqual<T>(this System.ReadOnlySpan<T> span, System.ReadOnlySpan<T> other) where T : IEquatable<T>?
    {
        if (span.Length != other.Length)
            return false;
        for (int i = 0; i < span.Length; i++)
            if (!ByType.Equal<T>(span[i], other[i]))
                return false;
        return true;
    }

    public static bool SequenceEqual<T>(this System.Span<T> span, System.ReadOnlySpan<T> other) where T : IEquatable<T>? { return SequenceEqual((System.ReadOnlySpan<T>)span, other); }

    public static int SequenceCompareTo<T>(this System.ReadOnlySpan<T> span, System.ReadOnlySpan<T> other) where T : IComparable<T>?
    {
        for (int i = 0; i < span.Length && i < other.Length; i++)
        {
            int c = ByType.Compare<T>(span[i], other[i]);
            if (c != 0)
                return c;
        }
        return span.Length.CompareTo(other.Length);
    }

    public static int BinarySearch<T>(this System.ReadOnlySpan<T> span, IComparable<T> comparable) { return BinarySearch<T, IComparable<T>>(span, comparable); }
    public static int BinarySearch<T, TComparable>(this System.Span<T> span, TComparable comparable) where TComparable : IComparable<T> { return BinarySearch<T, TComparable>((System.ReadOnlySpan<T>)span, comparable); }

    public static int BinarySearch<T, TComparable>(this System.ReadOnlySpan<T> span, TComparable comparable) where TComparable : IComparable<T>
    {
        if (comparable == null)
            throw new ArgumentNullException("comparable");
        int lo = 0, hi = span.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            int c = comparable.CompareTo(span[mid]);
            if (c == 0)
                return mid;
            if (c > 0)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        return ~lo;
    }

    public static int BinarySearch<T>(this System.Span<T> span, IComparable<T> comparable) { return BinarySearch((System.ReadOnlySpan<T>)span, comparable); }

    public static int BinarySearch<T, TComparer>(this System.ReadOnlySpan<T> span, T value, TComparer comparer) where TComparer : IComparer<T>
    {
        if (comparer == null)
            throw new ArgumentNullException("comparer");
        int lo = 0, hi = span.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            int c = comparer.Compare(value, span[mid]);
            if (c == 0)
                return mid;
            if (c > 0)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        return ~lo;
    }

    public static int BinarySearch<T, TComparer>(this System.Span<T> span, T value, TComparer comparer) where TComparer : IComparer<T> { return BinarySearch((System.ReadOnlySpan<T>)span, value, comparer); }

    public static T? Min<T>(this System.ReadOnlySpan<T> span) { return Best(span, null, -1); }
    public static T? Min<T>(this System.ReadOnlySpan<T> span, IComparer<T>? comparer) { return Best(span, comparer, -1); }
    public static T? Max<T>(this System.ReadOnlySpan<T> span) { return Best(span, null, 1); }
    public static T? Max<T>(this System.ReadOnlySpan<T> span, IComparer<T>? comparer) { return Best(span, comparer, 1); }

    // the smallest (-1) or largest (1) element; null ones do not count, as Enumerable.Min
    private static T? Best<T>(System.ReadOnlySpan<T> span, IComparer<T>? comparer, int sign)
    {
        bool any = false;
        T? best = default;
        for (int i = 0; i < span.Length; i++)
        {
            T x = span[i];
            if (x == null)
                continue;
            if (any)
            {
                int c = comparer == null ? ByType.Compare<T>(x, best!) : comparer.Compare(x, best!);
                if (c == 0 || c > 0 != sign > 0)
                    continue;
            }
            best = x;
            any = true;
        }
        if (!any && default(T) != null)
            throw new InvalidOperationException("Sequence contains no elements.");
        return best;
    }

    public static bool SequenceEqual<T>(this System.ReadOnlySpan<T> span, System.ReadOnlySpan<T> other, IEqualityComparer<T>? comparer = null)
    {
        if (span.Length != other.Length)
            return false;
        for (int i = 0; i < span.Length; i++)
            if (!Same(span[i], other[i], comparer))
                return false;
        return true;
    }

    public static bool SequenceEqual<T>(this System.Span<T> span, System.ReadOnlySpan<T> other, IEqualityComparer<T>? comparer = null) { return SequenceEqual((System.ReadOnlySpan<T>)span, other, comparer); }

    public static int IndexOf<T>(this System.ReadOnlySpan<T> span, T value, IEqualityComparer<T>? comparer = null)
    {
        for (int i = 0; i < span.Length; i++)
            if (Same(span[i], value, comparer))
                return i;
        return -1;
    }

    public static bool Contains<T>(this System.ReadOnlySpan<T> span, T value, IEqualityComparer<T>? comparer = null) { return IndexOf(span, value, comparer) >= 0; }

    public static int Count<T>(this System.ReadOnlySpan<T> span, T value, IEqualityComparer<T>? comparer = null)
    {
        int n = 0;
        for (int i = 0; i < span.Length; i++)
            if (Same(span[i], value, comparer))
                n++;
        return n;
    }

    private static bool Same<T>(T a, T b, IEqualityComparer<T>? comparer) { return comparer == null ? ByType.Equal<T>(a, b) : comparer.Equals(a, b); }

    public static int IndexOf<T>(this System.ReadOnlySpan<T> span, T value) where T : IEquatable<T>?
    {
        for (int i = 0; i < span.Length; i++)
            if (ByType.Equal<T>(span[i], value))
                return i;
        return -1;
    }

    public static int IndexOf<T>(this System.Span<T> span, T value) where T : IEquatable<T>? { return IndexOf((System.ReadOnlySpan<T>)span, value); }

    public static int IndexOf<T>(this System.ReadOnlySpan<T> span, System.ReadOnlySpan<T> value) where T : IEquatable<T>?
    {
        for (int i = 0; i <= span.Length - value.Length; i++)
            if (SequenceEqual(span.Slice(i, value.Length), value))
                return i;
        return -1;
    }

    public static int LastIndexOf<T>(this System.ReadOnlySpan<T> span, T value) where T : IEquatable<T>?
    {
        for (int i = span.Length - 1; i >= 0; i--)
            if (ByType.Equal<T>(span[i], value))
                return i;
        return -1;
    }

    public static int LastIndexOf<T>(this System.Span<T> span, T value) where T : IEquatable<T>? { return LastIndexOf((System.ReadOnlySpan<T>)span, value); }

    public static int IndexOfAny<T>(this System.ReadOnlySpan<T> span, T value0, T value1) where T : IEquatable<T>?
    {
        for (int i = 0; i < span.Length; i++)
            if (ByType.Equal<T>(span[i], value0) || ByType.Equal<T>(span[i], value1))
                return i;
        return -1;
    }

    public static int IndexOfAny<T>(this System.ReadOnlySpan<T> span, System.ReadOnlySpan<T> values) where T : IEquatable<T>?
    {
        for (int i = 0; i < span.Length; i++)
            if (IndexOf(values, span[i]) >= 0)
                return i;
        return -1;
    }

    public static bool Contains<T>(this System.ReadOnlySpan<T> span, T value) where T : IEquatable<T>? { return IndexOf(span, value) >= 0; }
    public static bool Contains<T>(this System.Span<T> span, T value) where T : IEquatable<T>? { return IndexOf((System.ReadOnlySpan<T>)span, value) >= 0; }

    public static int Count<T>(this System.ReadOnlySpan<T> span, T value) where T : IEquatable<T>?
    {
        int n = 0;
        for (int i = 0; i < span.Length; i++)
            if (ByType.Equal<T>(span[i], value))
                n++;
        return n;
    }

    public static bool StartsWith<T>(this System.ReadOnlySpan<T> span, System.ReadOnlySpan<T> value) where T : IEquatable<T>?
    {
        return value.Length <= span.Length && SequenceEqual(span.Slice(0, value.Length), value);
    }

    public static bool EndsWith<T>(this System.ReadOnlySpan<T> span, System.ReadOnlySpan<T> value) where T : IEquatable<T>?
    {
        return value.Length <= span.Length && SequenceEqual(span.Slice(span.Length - value.Length), value);
    }

    public static bool Equals(this System.ReadOnlySpan<char> span, System.ReadOnlySpan<char> other, System.StringComparison comparisonType)
    {
        return string.Equals(new string(span), new string(other), comparisonType);
    }

    public static System.ReadOnlySpan<char> Trim(this System.ReadOnlySpan<char> span) { return TrimEnd(TrimStart(span)); }

    public static System.ReadOnlySpan<char> TrimStart(this System.ReadOnlySpan<char> span)
    {
        int i = 0;
        while (i < span.Length && char.IsWhiteSpace(span[i]))
            i++;
        return span.Slice(i);
    }

    public static System.ReadOnlySpan<char> TrimEnd(this System.ReadOnlySpan<char> span)
    {
        int n = span.Length;
        while (n > 0 && char.IsWhiteSpace(span[n - 1]))
            n--;
        return span.Slice(0, n);
    }

    public static void Reverse<T>(this System.Span<T> span)
    {
        for (int i = 0, j = span.Length - 1; i < j; i++, j--)
        {
            T t = span[i];
            span[i] = span[j];
            span[j] = t;
        }
    }

    public static void Sort<T>(this System.Span<T> span)
    {
        T[] a = span.ToArray();
        Array.Sort(a);
        CopyTo(a, span);
    }

    public static void Sort<T>(this System.Span<T> span, Comparison<T> comparison)
    {
        T[] a = span.ToArray();
        Array.Sort(a, comparison);
        CopyTo(a, span);
    }
}
