// System.Threading.ThreadLocal<T> for Magnos (C# roadmap 3.3): a value per
// thread and per instance, in a [ThreadStatic] array. Not here, a compile error
// when used: Values / trackAllValues.

using System;

namespace M12.CoreLib.Threading;

internal static class ThreadLocalSlots
{
    // [slot]: this thread's ThreadLocalCell<T> of the instance that has the slot
    [ThreadStatic]
    internal static object[] t_cells;

    private static readonly object s_lock = new object();
    private static int[] s_free = new int[8];
    private static int s_freeCount;
    private static int s_next;

    internal static int Take()
    {
        lock (s_lock)
        {
            if (s_freeCount > 0)
            {
                s_freeCount--;
                return s_free[s_freeCount];
            }
            int slot = s_next;
            s_next = slot + 1;
            return slot;
        }
    }

    internal static void Release(int slot)
    {
        lock (s_lock)
        {
            if (s_freeCount == s_free.Length)
            {
                int[] more = new int[s_freeCount * 2];
                for (int i = 0; i < s_freeCount; i++)
                    more[i] = s_free[i];
                s_free = more;
            }
            s_free[s_freeCount] = slot;
            s_freeCount++;
        }
    }

    internal static void Store(int slot, object cell)
    {
        object[] cells = t_cells;
        if (cells == null || cells.Length <= slot)
        {
            object[] more = new object[slot + 8];
            if (cells != null)
                for (int i = 0; i < cells.Length; i++)
                    more[i] = cells[i];
            t_cells = more;
            cells = more;
        }
        cells[slot] = cell;
    }
}

internal sealed class ThreadLocalCell<T>
{
    internal object Owner;          // the instance it belongs to: its slot is used again after Dispose
    internal T Value;
}

public class ThreadLocal<T> : IDisposable
{
    private readonly Func<T> _factory;
    private readonly int _slot;
    private bool _disposed;

    public ThreadLocal()
    {
        _slot = ThreadLocalSlots.Take();
    }

    public ThreadLocal(Func<T> valueFactory)
    {
        if (valueFactory == null)
            throw new ArgumentNullException("valueFactory");
        _factory = valueFactory;
        _slot = ThreadLocalSlots.Take();
    }

    private ThreadLocalCell<T> Cell()
    {
        if (_disposed)
            throw new ObjectDisposedException("ThreadLocal", "The ThreadLocal object has been disposed.");
        object[] cells = ThreadLocalSlots.t_cells;
        if (cells == null || cells.Length <= _slot)
            return null;
        ThreadLocalCell<T> c = cells[_slot] as ThreadLocalCell<T>;
        if (c == null || c.Owner != (object)this)
            return null;
        return c;
    }

    public bool IsValueCreated
    {
        get { return Cell() != null; }
    }

    public T Value
    {
        get
        {
            ThreadLocalCell<T> c = Cell();
            if (c != null)
                return c.Value;
            T v = default(T);
            if (_factory != null)
            {
                v = _factory();
                if (Cell() != null)
                    throw new InvalidOperationException("ValueFactory attempted to access the Value property of this instance.");
            }
            Put(v);
            return v;
        }
        set
        {
            ThreadLocalCell<T> c = Cell();
            if (c != null)
                c.Value = value;
            else
                Put(value);
        }
    }

    private void Put(T v)
    {
        ThreadLocalCell<T> c = new ThreadLocalCell<T>();
        c.Owner = this;
        c.Value = v;
        ThreadLocalSlots.Store(_slot, c);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ThreadLocalSlots.Release(_slot);
    }
}
