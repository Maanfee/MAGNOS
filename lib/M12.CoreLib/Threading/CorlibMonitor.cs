// System.Threading.Monitor for Magnos (C# roadmap 3.2, docs/Threads.md): the
// `lock` statement's Enter / Exit and the rest. An object's lock is a
// MonitorLock, made when it is first locked; the dword GC_HDR_SYNC of the
// object's heap block refers to it, so it lives as long as the object does. An
// object outside the heap (typeof(T), the runtime's own exception objects) has
// its lock in a list.

using X64 = M12.Arch.Common.X64;
using M12.Abi;

namespace M12.CoreLib.Threading;

/// <summary>A recursive lock with .NET's monitor semantics: a futex mutex, the
/// owner, the waiters of Monitor.Wait in the order they came.</summary>
internal sealed unsafe class MonitorLock
{
    private int _word;              // futex: 0 free, 1 held, 2 held and someone may wait
    private int _owner;             // the managed id of the thread that holds it, 0 none
    private int _depth;             // how many Exit calls it owes
    private WaitNode _first;        // the waiters, under the lock
    private WaitNode _last;

    private sealed class WaitNode
    {
        internal int Pulsed;        // futex: 1 = a Pulse chose it
        internal WaitNode Next;
    }

    private const int Spins = 100;

    internal static int Me()
    {
        return *(int*)(ThreadRuntime.Tcb() + ThreadABI.TCB_ID);
    }

    internal bool Mine()
    {
        return Volatile.Read(ref _owner) == Me();
    }

    /// <summary>false: ms milliseconds passed first.</summary>
    internal bool Enter(int ms)
    {
        int me = Me();
        if (Volatile.Read(ref _owner) == me)
        {
            _depth++;
            return true;
        }
        if (!Take(ms))
            return false;
        _owner = me;
        _depth = 1;
        return true;
    }

    private bool Take(int ms)
    {
        if (Interlocked.CompareExchange(ref _word, 1, 0) == 0)
            return true;
        if (ms == 0)
            return false;
        int i = 0;
        while (i < Spins)
        {
            if (Volatile.Read(ref _word) == 0 && Interlocked.CompareExchange(ref _word, 1, 0) == 0)
                return true;
            i++;
        }
        int start = ms > 0 ? ThreadRuntime.Ticks() : 0;
        // from here on the word is 2 while this thread holds it or waits:
        // whoever lets it go wakes one
        while (Interlocked.Exchange(ref _word, 2) != 0)
        {
            int left = Parking.Left(start, ms);
            if (left == 0)
                return false;
            fixed (int* w = &_word)
                Parking.Wait((long)w, 2, left);
        }
        return true;
    }

    private void Release()
    {
        _owner = 0;
        if (Interlocked.Exchange(ref _word, 0) == 2)
            fixed (int* w = &_word)
                ThreadRuntime.FutexWake((long)w, 1);
    }

    internal void Exit()
    {
        CheckMine();
        _depth--;
        if (_depth == 0)
            Release();
    }

    internal void CheckMine()
    {
        if (!Mine())
            CorlibMonitor.NotOwner();
    }

    /// <summary>Lets the lock go whatever its depth, waits for a pulse, takes
    /// it again - always, also when the time is over. true = pulsed.</summary>
    internal bool Wait(int ms)
    {
        CheckMine();
        WaitNode n = new WaitNode();
        if (_last == null)
            _first = n;
        else
            _last.Next = n;
        _last = n;
        int depth = _depth;
        int me = _owner;
        Release();
        int start = ThreadRuntime.Ticks();
        while (Volatile.Read(ref n.Pulsed) == 0)
        {
            int left = Parking.Left(start, ms);
            if (left == 0)
                break;
            fixed (int* p = &n.Pulsed)
                Parking.Wait((long)p, 0, left);
        }
        Take(Parking.Infinite);
        _owner = me;
        _depth = depth;
        // a pulse is given under the lock: from here on the answer is final
        if (n.Pulsed != 0)
            return true;
        Remove(n);
        return false;
    }

    private void Remove(WaitNode n)
    {
        WaitNode prev = null;
        WaitNode c = _first;
        while (c != n)
        {
            prev = c;
            c = c.Next;
        }
        if (prev == null)
            _first = n.Next;
        else
            prev.Next = n.Next;
        if (_last == n)
            _last = prev;
    }

    internal void Pulse(bool all)
    {
        CheckMine();
        while (_first != null)
        {
            WaitNode n = _first;
            _first = n.Next;
            if (_first == null)
                _last = null;
            Volatile.Write(ref n.Pulsed, 1);
            fixed (int* p = &n.Pulsed)
                ThreadRuntime.FutexWake((long)p, 1);
            if (!all)
                return;
        }
    }
}

public static unsafe class CorlibMonitor
{
    // the locks of objects outside the heap
    private sealed class Outside
    {
        internal object Key;
        internal MonitorLock Lock;
        internal Outside Next;
    }

    private static Outside s_outside;

    internal static void NotOwner()
    {
        throw new SynchronizationLockException("Object synchronization method was called from an unsynchronized block of code.");
    }

    private static MonitorLock Find(object o, bool make)
    {
        if (o == null)
            throw new ArgumentNullException("obj");
        long slot = ThreadRuntime.SyncSlot(o);
        if (slot == 0)
            return FindOutside(o, make);
        // the dword holds the lock's offset from the heap's base (GcABI 3:
        // the heap is above 4 GB, smaller than 4 GB), 0 = none yet
        long hb = ThreadRuntime.SyncBase();
        int at = Volatile.Read(ref *(int*)slot);
        if (at != 0)
            return (MonitorLock)ThreadRuntime.ObjectAt(hb + (uint)at);
        if (!make)
            return null;
        MonitorLock l = new MonitorLock();
        int other = X64.CompareExchange32(slot, (int)(ThreadRuntime.AddressOf(l) - hb), 0);
        if (other != 0)
            return (MonitorLock)ThreadRuntime.ObjectAt(hb + (uint)other);     // another thread was first
        return l;
    }

    private static MonitorLock FindOutside(object o, bool make)
    {
        Outside made = null;
        while (true)
        {
            Outside head = Volatile.Read(ref s_outside);
            Outside e = head;
            while (e != null)
            {
                if (e.Key == o)
                    return e.Lock;
                e = e.Next;
            }
            if (!make)
                return null;
            if (made == null)
            {
                made = new Outside();
                made.Key = o;
                made.Lock = new MonitorLock();
            }
            made.Next = head;
            if (Interlocked.CompareExchange(ref s_outside, made, head) == head)
                return made.Lock;
        }
    }

    private static MonitorLock Held(object o)
    {
        MonitorLock l = Find(o, false);
        if (l == null)
            NotOwner();
        return l;
    }

    private static void CheckTaken(bool lockTaken)
    {
        if (lockTaken)
            throw new ArgumentException("Argument must be initialized to false", "lockTaken");
    }

    public static void Enter(object obj)
    {
        Find(obj, true).Enter(Parking.Infinite);
    }

    public static void Enter(object obj, ref bool lockTaken)
    {
        CheckTaken(lockTaken);
        Find(obj, true).Enter(Parking.Infinite);
        lockTaken = true;
    }

    public static void Exit(object obj)
    {
        Held(obj).Exit();
    }

    public static bool TryEnter(object obj)
    {
        return Find(obj, true).Enter(0);
    }

    public static void TryEnter(object obj, ref bool lockTaken)
    {
        CheckTaken(lockTaken);
        lockTaken = Find(obj, true).Enter(0);
    }

    public static bool TryEnter(object obj, int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        return Find(obj, true).Enter(millisecondsTimeout);
    }

    public static void TryEnter(object obj, int millisecondsTimeout, ref bool lockTaken)
    {
        CheckTaken(lockTaken);
        Parking.CheckTimeout(millisecondsTimeout);
        lockTaken = Find(obj, true).Enter(millisecondsTimeout);
    }

    public static bool TryEnter(object obj, TimeSpan timeout) { return TryEnter(obj, Times.Ms(timeout, "timeout")); }
    public static bool Wait(object obj, TimeSpan timeout) { return Wait(obj, Times.Ms(timeout, "timeout")); }

    public static bool IsEntered(object obj)
    {
        MonitorLock l = Find(obj, false);
        return l != null && l.Mine();
    }

    public static bool Wait(object obj)
    {
        return Held(obj).Wait(Parking.Infinite);
    }

    public static bool Wait(object obj, int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        return Held(obj).Wait(millisecondsTimeout);
    }

    public static void Pulse(object obj)
    {
        Held(obj).Pulse(false);
    }

    public static void PulseAll(object obj)
    {
        Held(obj).Pulse(true);
    }
}
