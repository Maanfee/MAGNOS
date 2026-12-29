// Searching and sorting of arrays (Array.Sort, List<T>.Sort, BinarySearch).
//
// The sort is .NET's introspective sort step by step - median of three,
// insertion sort up to 16, heap sort past 2 * (log2 n + 1) levels -, because it
// is not stable: items that compare equal must end up in the same order as
// there.

using System.Collections.Generic;

namespace M12.CoreLib.Bcl;

internal static class Search
{
    internal static int First<T>(T[] a, T value, int start, int count)
    {
        for (int i = start; i < start + count; i++)
            if (ByType.Equal<T>(a[i], value))
                return i;
        return -1;
    }

    // backwards from start
    internal static int Last<T>(T[] a, T value, int start, int count)
    {
        for (int i = start; i > start - count; i--)
            if (ByType.Equal<T>(a[i], value))
                return i;
        return -1;
    }

    internal static void Reverse<T>(T[] a, int index, int length)
    {
        int i = index;
        int j = index + length - 1;
        while (i < j)
        {
            T t = a[i];
            a[i] = a[j];
            a[j] = t;
            i++;
            j--;
        }
    }

    /// <summary>The index of value, or ~ the index of the first larger item.</summary>
    internal static int Binary<T>(T[] a, int index, int length, T value, IComparer<T>? comparer)
    {
        Sorter<T> order = new Sorter<T>(comparer, null);
        try
        {
            int lo = index;
            int hi = index + length - 1;
            while (lo <= hi)
            {
                int i = lo + ((hi - lo) >> 1);
                int c = order.Compare(a[i], value);
                if (c == 0)
                    return i;
                if (c < 0)
                    lo = i + 1;
                else
                    hi = i - 1;
            }
            return ~lo;
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("Failed to compare two elements in the array.", e);
        }
    }

    internal static int Log2(uint v)
    {
        int n = 0;
        while ((v >>= 1) != 0)
            n++;
        return n;
    }
}

/// <summary>An order - a comparer, a comparison, or T's own - and the sort by it.</summary>
internal readonly struct Sorter<T>
{
    private readonly IComparer<T>? comparer;
    private readonly Comparison<T>? comparison;

    internal Sorter(IComparer<T>? comparer, Comparison<T>? comparison)
    {
        this.comparer = comparer;
        this.comparison = comparison;
    }

    internal int Compare(T a, T b)
    {
        if (comparison != null)
            return comparison(a, b);
        if (comparer != null)
            return comparer.Compare(a, b);
        return ByType.Compare<T>(a, b);
    }

    internal void Sort(T[] a, int index, int length)
    {
        if (length < 2)
            return;
        try
        {
            Intro(a, index, length, 2 * (Search.Log2((uint)length) + 1));
        }
        catch (IndexOutOfRangeException)
        {
            throw new ArgumentException("Unable to sort because the IComparer.Compare() method returns inconsistent results.");
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("Failed to compare two elements in the array.", e);
        }
    }

    private static void Swap(T[] a, int i, int j)
    {
        T t = a[i];
        a[i] = a[j];
        a[j] = t;
    }

    private void SwapIfGreater(T[] a, int i, int j)
    {
        if (Compare(a[i], a[j]) > 0)
            Swap(a, i, j);
    }

    private void Intro(T[] a, int lo, int size, int depth)
    {
        while (size > 1)
        {
            if (size <= 16)
            {
                if (size == 2)
                {
                    SwapIfGreater(a, lo, lo + 1);
                    return;
                }
                if (size == 3)
                {
                    SwapIfGreater(a, lo, lo + 1);
                    SwapIfGreater(a, lo, lo + 2);
                    SwapIfGreater(a, lo + 1, lo + 2);
                    return;
                }
                Insertion(a, lo, size);
                return;
            }
            if (depth == 0)
            {
                Heap(a, lo, size);
                return;
            }
            depth--;
            int p = Partition(a, lo, size);
            Intro(a, lo + p + 1, size - (p + 1), depth);
            size = p;
        }
    }

    // the pivot's place, from lo
    private int Partition(T[] a, int lo, int size)
    {
        int hi = size - 1;
        int middle = hi >> 1;
        SwapIfGreater(a, lo, lo + middle);
        SwapIfGreater(a, lo, lo + hi);
        SwapIfGreater(a, lo + middle, lo + hi);
        T pivot = a[lo + middle];
        Swap(a, lo + middle, lo + hi - 1);
        int left = 0;
        int right = hi - 1;
        while (left < right)
        {
            // a comparer that contradicts itself runs past the part: an index error here too
            do
            {
                left++;
                if (left >= size)
                    throw new IndexOutOfRangeException();
            } while (Compare(a[lo + left], pivot) < 0);
            do
            {
                right--;
                if (right < 0)
                    throw new IndexOutOfRangeException();
            } while (Compare(pivot, a[lo + right]) < 0);
            if (left >= right)
                break;
            Swap(a, lo + left, lo + right);
        }
        if (left != hi - 1)
            Swap(a, lo + left, lo + hi - 1);
        return left;
    }

    private void Heap(T[] a, int lo, int n)
    {
        for (int i = n >> 1; i >= 1; i--)
            Down(a, i, n, lo);
        for (int i = n; i > 1; i--)
        {
            Swap(a, lo, lo + i - 1);
            Down(a, 1, i - 1, lo);
        }
    }

    private void Down(T[] a, int i, int n, int lo)
    {
        T d = a[lo + i - 1];
        while (i <= n >> 1)
        {
            int child = 2 * i;
            if (child < n && Compare(a[lo + child - 1], a[lo + child]) < 0)
                child++;
            if (!(Compare(d, a[lo + child - 1]) < 0))
                break;
            a[lo + i - 1] = a[lo + child - 1];
            i = child;
        }
        a[lo + i - 1] = d;
    }

    private void Insertion(T[] a, int lo, int size)
    {
        for (int i = 0; i < size - 1; i++)
        {
            T t = a[lo + i + 1];
            int j = i;
            while (j >= 0 && Compare(t, a[lo + j]) < 0)
            {
                a[lo + j + 1] = a[lo + j];
                j--;
            }
            a[lo + j + 1] = t;
        }
    }
}

/// <summary>The same sort moving an item with each key.</summary>
internal readonly struct PairSorter<TKey, TValue>
{
    private readonly Sorter<TKey> order;
    private readonly TKey[] keys;
    private readonly TValue[] items;

    internal PairSorter(Sorter<TKey> order, TKey[] keys, TValue[] items)
    {
        this.order = order;
        this.keys = keys;
        this.items = items;
    }

    internal void Sort(int index, int length)
    {
        if (length < 2)
            return;
        try
        {
            Intro(index, length, 2 * (Search.Log2((uint)length) + 1));
        }
        catch (IndexOutOfRangeException)
        {
            throw new ArgumentException("Unable to sort because the IComparer.Compare() method returns inconsistent results.");
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("Failed to compare two elements in the array.", e);
        }
    }

    private void Swap(int i, int j)
    {
        TKey k = keys[i];
        keys[i] = keys[j];
        keys[j] = k;
        TValue v = items[i];
        items[i] = items[j];
        items[j] = v;
    }

    private void SwapIfGreater(int i, int j)
    {
        if (order.Compare(keys[i], keys[j]) > 0)
            Swap(i, j);
    }

    private void Intro(int lo, int size, int depth)
    {
        while (size > 1)
        {
            if (size <= 16)
            {
                if (size == 2)
                {
                    SwapIfGreater(lo, lo + 1);
                    return;
                }
                if (size == 3)
                {
                    SwapIfGreater(lo, lo + 1);
                    SwapIfGreater(lo, lo + 2);
                    SwapIfGreater(lo + 1, lo + 2);
                    return;
                }
                Insertion(lo, size);
                return;
            }
            if (depth == 0)
            {
                Heap(lo, size);
                return;
            }
            depth--;
            int p = Partition(lo, size);
            Intro(lo + p + 1, size - (p + 1), depth);
            size = p;
        }
    }

    private int Partition(int lo, int size)
    {
        int hi = size - 1;
        int middle = hi >> 1;
        SwapIfGreater(lo, lo + middle);
        SwapIfGreater(lo, lo + hi);
        SwapIfGreater(lo + middle, lo + hi);
        TKey pivot = keys[lo + middle];
        Swap(lo + middle, lo + hi - 1);
        int left = 0;
        int right = hi - 1;
        while (left < right)
        {
            do
            {
                left++;
                if (left >= size)
                    throw new IndexOutOfRangeException();
            } while (order.Compare(keys[lo + left], pivot) < 0);
            do
            {
                right--;
                if (right < 0)
                    throw new IndexOutOfRangeException();
            } while (order.Compare(pivot, keys[lo + right]) < 0);
            if (left >= right)
                break;
            Swap(lo + left, lo + right);
        }
        if (left != hi - 1)
            Swap(lo + left, lo + hi - 1);
        return left;
    }

    private void Heap(int lo, int n)
    {
        for (int i = n >> 1; i >= 1; i--)
            Down(i, n, lo);
        for (int i = n; i > 1; i--)
        {
            Swap(lo, lo + i - 1);
            Down(1, i - 1, lo);
        }
    }

    private void Down(int i, int n, int lo)
    {
        TKey d = keys[lo + i - 1];
        TValue v = items[lo + i - 1];
        while (i <= n >> 1)
        {
            int child = 2 * i;
            if (child < n && order.Compare(keys[lo + child - 1], keys[lo + child]) < 0)
                child++;
            if (!(order.Compare(d, keys[lo + child - 1]) < 0))
                break;
            keys[lo + i - 1] = keys[lo + child - 1];
            items[lo + i - 1] = items[lo + child - 1];
            i = child;
        }
        keys[lo + i - 1] = d;
        items[lo + i - 1] = v;
    }

    private void Insertion(int lo, int size)
    {
        for (int i = 0; i < size - 1; i++)
        {
            TKey t = keys[lo + i + 1];
            TValue v = items[lo + i + 1];
            int j = i;
            while (j >= 0 && order.Compare(t, keys[lo + j]) < 0)
            {
                keys[lo + j + 1] = keys[lo + j];
                items[lo + j + 1] = items[lo + j];
                j--;
            }
            keys[lo + j + 1] = t;
            items[lo + j + 1] = v;
        }
    }
}
