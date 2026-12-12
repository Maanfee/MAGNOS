// M12's int-keyed map - Platform.CoreLib.IntMap<T>, an ordinary generic class
// like List<T> (compiled by M12AOT's instantiator: no corlib mapping, no
// compiler change). The kernel finds a process by its Pid through one
// (Process/ProcessRegistry.cs); user programs may use it too.
//
// Keys are ints, so no GetHashCode / Equals of a generic type is needed: open
// addressing, linear probing, a multiplicative hash; a removed key leaves a
// tombstone, and the table is rebuilt (twice the live keys, at least 16)
// when keys + tombstones pass three quarters of it. Get of a missing key is
// default(T).
//
// Written in the subset the kernel compiles (no ternary, no delegates, no
// out parameters). It allocates (Set may grow the table), so the kernel never
// uses it in an interrupt, and a map shared by several paths is changed under
// the owner's lock (KLock) - the map itself has none.

namespace Platform.CoreLib;

public sealed class IntMap<T>
{
    private const int Empty = 0, Used = 1, Removed = 2;

    private int[] keys = null!;
    private T[] values = null!;
    private int[] state = null!;
    private int count;          // Used
    private int filled;         // Used + Removed

    public IntMap()
    {
        Init(16);
    }

    /// <summary>Room for capacity keys before the first rebuild.</summary>
    public IntMap(int capacity)
    {
        if (capacity < 0)
            throw new ArgumentOutOfRangeException("capacity");
        int n = 16;
        while (n * 3 < capacity * 4 + 4)
            n = n * 2;
        Init(n);
    }

    private void Init(int n)
    {
        keys = new int[n];
        values = new T[n];
        state = new int[n];
        count = 0;
        filled = 0;
    }

    public int Count
    {
        get { return count; }
    }

    // the first slot to probe for key (n: the table size, a power of two)
    private static int Home(int key, int n)
    {
        int h = key * -1640531535;              // 0x9E3779B1, Fibonacci hashing
        h = h ^ (h >> 15);
        return h & (n - 1);
    }

    // key's slot, -1 if it is not in the map
    private int Find(int key)
    {
        int n = state.Length;
        int i = Home(key, n);
        int probes = 0;
        while (probes < n)
        {
            int s = state[i];
            if (s == Empty)
                return -1;
            if (s == Used && keys[i] == key)
                return i;
            i = (i + 1) & (n - 1);
            probes = probes + 1;
        }
        return -1;
    }

    public bool ContainsKey(int key)
    {
        return Find(key) >= 0;
    }

    /// <summary>The value of key, default(T) if it is not in the map.</summary>
    public T Get(int key)
    {
        int i = Find(key);
        if (i < 0)
            return default(T)!;
        return values[i];
    }

    /// <summary>key -> value, replacing what key had.</summary>
    public void Set(int key, T value)
    {
        int i = Find(key);
        if (i >= 0)
        {
            values[i] = value;
            return;
        }
        if ((filled + 1) * 4 > state.Length * 3)
            Rebuild();
        int n = state.Length;
        i = Home(key, n);
        while (state[i] == Used)
            i = (i + 1) & (n - 1);
        if (state[i] == Empty)
            filled = filled + 1;
        state[i] = Used;
        keys[i] = key;
        values[i] = value;
        count = count + 1;
    }

    /// <summary>true if key was in the map (it is not now).</summary>
    public bool Remove(int key)
    {
        int i = Find(key);
        if (i < 0)
            return false;
        state[i] = Removed;
        values[i] = default(T)!;
        count = count - 1;
        return true;
    }

    public void Clear()
    {
        int i = 0;
        while (i < state.Length)
        {
            state[i] = Empty;
            values[i] = default(T)!;
            i = i + 1;
        }
        count = 0;
        filled = 0;
    }

    // a table for twice the live keys (at least 16): the tombstones go
    private void Rebuild()
    {
        int n = 16;
        while (n < count * 4)
            n = n * 2;
        int[] oldKeys = keys;
        T[] oldValues = values;
        int[] oldState = state;
        Init(n);
        int i = 0;
        while (i < oldState.Length)
        {
            if (oldState[i] == Used)
                Set(oldKeys[i], oldValues[i]);
            i = i + 1;
        }
    }
}
