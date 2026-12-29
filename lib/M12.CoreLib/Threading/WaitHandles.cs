// Events, semaphores and locks beyond Monitor (C# roadmap 4.1, docs/Threads.md).
// They work inside one program: Magnos has no named handles between programs.

using System;
using System.Collections.Generic;
using System.Threading;

namespace M12.CoreLib.Threading;

using M12.CoreLib.Threading.Exceptions;
using M12.CoreLib.Threading.Tasks;

public class LockRecursionException : Exception
{
    public LockRecursionException() : base("Recursive lock acquisitions not allowed.") { }
    public LockRecursionException(string message) : base(message) { }
    public LockRecursionException(string message, Exception innerException) : base(message, innerException) { }
}

public class SemaphoreFullException : SystemException
{
    public SemaphoreFullException() : base("Adding the specified count to the semaphore would cause it to exceed its maximum count.") { }
    public SemaphoreFullException(string message) : base(message) { }
    public SemaphoreFullException(string message, Exception innerException) : base(message, innerException) { }
}

public class BarrierPostPhaseException : Exception
{
    public BarrierPostPhaseException() : base("The postPhaseAction failed with an exception.") { }
    public BarrierPostPhaseException(string message) : base(message) { }
    public BarrierPostPhaseException(Exception innerException) : base("The postPhaseAction failed with an exception.", innerException) { }
}

internal static class Times
{
    internal static int Ms(TimeSpan t, string name)
    {
        long ms = t.Ticks / 10000;
        if (ms < -1 || ms > int.MaxValue)
            throw new ArgumentOutOfRangeException(name);
        return (int)ms;
    }
}

public enum EventResetMode { AutoReset = 0, ManualReset = 1 }

/// <summary>All handles share one lock: WaitAll takes several of them at once
/// or none.</summary>
public abstract class WaitHandle : IDisposable
{
    public const int WaitTimeout = 0x102;

    internal static readonly object Gate = new object();
    private static int s_waiting;
    private bool _disposed;

    internal WaitHandle() { }

    // under Gate
    internal abstract bool Ready { get; }
    internal abstract void Take();

    internal static void Woken()
    {
        if (s_waiting > 0)
            Monitor.PulseAll(Gate);
    }

    internal void CheckDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(null, "Safe handle has been closed.");
    }

    // the handle's number (all: 0), or -1
    private static int Wait(WaitHandle[] h, bool all, int ms)
    {
        Parking.CheckTimeout(ms);
        for (int i = 0; i < h.Length; i++)
        {
            if (h[i] == null)
                throw new ArgumentNullException("waitHandles[" + i + "]", "At least one element in the specified array was null.");
            h[i].CheckDisposed();
        }
        int start = ThreadRuntime.Ticks();
        lock (Gate)
        {
            while (true)
            {
                int ready = 0;
                for (int i = 0; i < h.Length; i++)
                    if (h[i].Ready)
                    {
                        ready++;
                        if (!all)
                        {
                            h[i].Take();
                            return i;
                        }
                    }
                if (all && ready == h.Length)
                {
                    for (int i = 0; i < h.Length; i++)
                        h[i].Take();
                    return 0;
                }
                int left = Parking.Left(start, ms);
                if (left == 0)
                    return -1;
                s_waiting++;
                try
                {
                    Monitor.Wait(Gate, left);
                }
                finally
                {
                    s_waiting--;
                }
            }
        }
    }

    public virtual bool WaitOne() { return WaitOne(-1); }
    public virtual bool WaitOne(int millisecondsTimeout) { return Wait(new WaitHandle[] { this }, false, millisecondsTimeout) >= 0; }
    public virtual bool WaitOne(TimeSpan timeout) { return WaitOne(Times.Ms(timeout, "timeout")); }

    private static WaitHandle[] Checked(System.Threading.WaitHandle[] h)
    {
        if (h == null)
            throw new ArgumentNullException("waitHandles", "The waitHandles parameter cannot be null.");
        if (h.Length == 0)
            throw new ArgumentException("Waithandle array may not be empty.", "waitHandles");
        return (WaitHandle[])(object)h;
    }

    public static bool WaitAll(System.Threading.WaitHandle[] waitHandles) { return Wait(Checked(waitHandles), true, -1) >= 0; }
    public static bool WaitAll(System.Threading.WaitHandle[] waitHandles, int millisecondsTimeout) { return Wait(Checked(waitHandles), true, millisecondsTimeout) >= 0; }
    public static int WaitAny(System.Threading.WaitHandle[] waitHandles) { return Wait(Checked(waitHandles), false, -1); }

    public static int WaitAny(System.Threading.WaitHandle[] waitHandles, int millisecondsTimeout)
    {
        int i = Wait(Checked(waitHandles), false, millisecondsTimeout);
        return i < 0 ? WaitTimeout : i;
    }

    public virtual void Close() { Dispose(true); }
    public void Dispose() { Dispose(true); }
    protected virtual void Dispose(bool explicitDisposing) { _disposed = true; }
}

public class EventWaitHandle : WaitHandle
{
    private bool _set;
    private readonly bool _auto;

    public EventWaitHandle(bool initialState, System.Threading.EventResetMode mode)
    {
        if (mode != System.Threading.EventResetMode.AutoReset && mode != System.Threading.EventResetMode.ManualReset)
            throw new ArgumentException("Value of flags is invalid.", "mode");
        _set = initialState;
        _auto = mode == System.Threading.EventResetMode.AutoReset;
    }

    internal override bool Ready { get { return _set; } }

    internal override void Take()
    {
        if (_auto)
            _set = false;
    }

    public bool Set()
    {
        CheckDisposed();
        lock (Gate)
        {
            _set = true;
            Woken();
        }
        return true;
    }

    public bool Reset()
    {
        CheckDisposed();
        lock (Gate)
            _set = false;
        return true;
    }
}

public sealed class AutoResetEvent : EventWaitHandle
{
    public AutoResetEvent(bool initialState) : base(initialState, System.Threading.EventResetMode.AutoReset) { }
}

public sealed class ManualResetEvent : EventWaitHandle
{
    public ManualResetEvent(bool initialState) : base(initialState, System.Threading.EventResetMode.ManualReset) { }
}

public sealed class Mutex : WaitHandle
{
    private Thread _owner;
    private int _count;

    public Mutex() { }

    public Mutex(bool initiallyOwned)
    {
        if (initiallyOwned)
        {
            _owner = Thread.CurrentThread;
            _count = 1;
        }
    }

    internal override bool Ready { get { return _owner == null || _owner == Thread.CurrentThread; } }

    internal override void Take()
    {
        _owner = Thread.CurrentThread;
        _count++;
    }

    public void ReleaseMutex()
    {
        CheckDisposed();
        lock (Gate)
        {
            if (_owner != Thread.CurrentThread)
                throw new ApplicationException("Object synchronization method was called from an unsynchronized block of code.");
            if (--_count > 0)
                return;
            _owner = null;
            Woken();
        }
    }
}

public sealed class Semaphore : WaitHandle
{
    private int _count;
    private readonly int _most;

    public Semaphore(int initialCount, int maximumCount)
    {
        if (initialCount < 0)
            throw new ArgumentOutOfRangeException("initialCount", "Non-negative number required.");
        if (maximumCount < 1)
            throw new ArgumentOutOfRangeException("maximumCount", "Positive number required.");
        if (initialCount > maximumCount)
            throw new ArgumentException("The initial count for the semaphore must be greater than or equal to zero and less than the maximum count.");
        _count = initialCount;
        _most = maximumCount;
    }

    internal override bool Ready { get { return _count > 0; } }
    internal override void Take() { _count--; }
    public int Release() { return Release(1); }

    public int Release(int releaseCount)
    {
        if (releaseCount < 1)
            throw new ArgumentOutOfRangeException("releaseCount", "Non-negative number required.");
        CheckDisposed();
        lock (Gate)
        {
            if (releaseCount > _most - _count)
                throw new SemaphoreFullException();
            int before = _count;
            _count += releaseCount;
            Woken();
            return before;
        }
    }
}

public class ManualResetEventSlim : IDisposable
{
    private readonly object _lock = new object();
    private int _set;
    private int _waiting;
    private bool _disposed;

    public ManualResetEventSlim() { }
    public ManualResetEventSlim(bool initialState) { _set = initialState ? 1 : 0; }
    public ManualResetEventSlim(bool initialState, int spinCount) : this(initialState) { }

    public bool IsSet { get { return Volatile.Read(ref _set) != 0; } }

    public void Set()
    {
        lock (_lock)
        {
            _set = 1;
            if (_waiting > 0)
                Monitor.PulseAll(_lock);
        }
    }

    private void CheckDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException("The event has been disposed.");
    }

    public void Reset()
    {
        CheckDisposed();
        Volatile.Write(ref _set, 0);
    }

    public void Wait() { Wait(-1, default(CancellationToken)); }
    public void Wait(CancellationToken cancellationToken) { Wait(-1, cancellationToken); }
    public bool Wait(int millisecondsTimeout) { return Wait(millisecondsTimeout, default(CancellationToken)); }
    public bool Wait(TimeSpan timeout) { return Wait(Times.Ms(timeout, "timeout"), default(CancellationToken)); }

    internal static void WakeAll(object gate)
    {
        lock (gate)
            Monitor.PulseAll(gate);
    }

    public bool Wait(int millisecondsTimeout, CancellationToken cancellationToken)
    {
        CheckDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        Parking.CheckTimeout(millisecondsTimeout);
        if (IsSet)
            return true;
        int start = ThreadRuntime.Ticks();
        CancellationTokenRegistration r = cancellationToken.CanBeCanceled ? cancellationToken.Register(WakeAll, _lock) : default(CancellationTokenRegistration);
        try
        {
            lock (_lock)
                while (_set == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int left = Parking.Left(start, millisecondsTimeout);
                    if (left == 0)
                        return false;
                    _waiting++;
                    Monitor.Wait(_lock, left);
                    _waiting--;
                }
            return true;
        }
        finally
        {
            r.Dispose();
        }
    }

    public void Dispose() { _disposed = true; }
}

public class SemaphoreSlim : IDisposable
{
    // a WaitAsync that has to wait, in the order they came
    private sealed class Waiter : Task<bool>
    {
        internal SemaphoreSlim Owner;
        internal Waiter NextWaiter;
        internal Alarm Timer;
        internal CancellationTokenRegistration Canceled;
        internal CancellationToken CancelToken;
    }

    private sealed class Alarm : TimerNode
    {
        internal Waiter Of;

        internal override void Execute()
        {
            if (Of.Owner.Forget(Of))
            {
                Of.Canceled.Unregister();
                Of.SetResult(false);
            }
        }
    }

    private readonly object _lock = new object();
    private readonly int _most;
    private int _count;
    private int _waiting;
    private Waiter _first;
    private bool _disposed;

    public SemaphoreSlim(int initialCount) : this(initialCount, int.MaxValue) { }

    public SemaphoreSlim(int initialCount, int maxCount)
    {
        if (initialCount < 0 || initialCount > maxCount)
            throw new ArgumentOutOfRangeException("initialCount", "The initialCount argument must be non-negative and less than or equal to the maximumCount.");
        if (maxCount <= 0)
            throw new ArgumentOutOfRangeException("maxCount", "The maximumCount argument must be a positive number. If a maximum is not required, use the constructor without a maxCount parameter.");
        _count = initialCount;
        _most = maxCount;
    }

    public int CurrentCount { get { return Volatile.Read(ref _count); } }

    private void CheckDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException("The semaphore has been disposed.");
    }

    public void Wait() { Wait(-1, default(CancellationToken)); }
    public void Wait(CancellationToken cancellationToken) { Wait(-1, cancellationToken); }
    public bool Wait(int millisecondsTimeout) { return Wait(millisecondsTimeout, default(CancellationToken)); }
    public bool Wait(TimeSpan timeout) { return Wait(Times.Ms(timeout, "timeout"), default(CancellationToken)); }

    public bool Wait(int millisecondsTimeout, CancellationToken cancellationToken)
    {
        CheckDisposed();
        Parking.CheckTimeout(millisecondsTimeout);
        cancellationToken.ThrowIfCancellationRequested();
        int start = ThreadRuntime.Ticks();
        CancellationTokenRegistration r = cancellationToken.CanBeCanceled ? cancellationToken.Register(ManualResetEventSlim.WakeAll, _lock) : default(CancellationTokenRegistration);
        try
        {
            lock (_lock)
            {
                while (_count == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int left = Parking.Left(start, millisecondsTimeout);
                    if (left == 0)
                        return false;
                    _waiting++;
                    Monitor.Wait(_lock, left);
                    _waiting--;
                }
                _count--;
                return true;
            }
        }
        finally
        {
            r.Dispose();
        }
    }

    // out of the list; false: it is not in it any more
    private bool Forget(Waiter w)
    {
        lock (_lock)
        {
            Waiter prev = null;
            for (Waiter c = _first; c != null; prev = c, c = c.NextWaiter)
                if (c == w)
                {
                    if (prev == null)
                        _first = w.NextWaiter;
                    else
                        prev.NextWaiter = w.NextWaiter;
                    return true;
                }
        }
        return false;
    }

    private static void CancelWaiter(object o)
    {
        Waiter w = (Waiter)o;
        if (!w.Owner.Forget(w))
            return;
        if (w.Timer != null)
            TimerQueue.Remove(w.Timer);
        w.SetCanceled(new OperationCanceledException(w.CancelToken));
    }

    public System.Threading.Tasks.Task WaitAsync() { return WaitAsync(-1, default(System.Threading.CancellationToken)); }
    public System.Threading.Tasks.Task WaitAsync(System.Threading.CancellationToken cancellationToken) { return WaitAsync(-1, cancellationToken); }
    public System.Threading.Tasks.Task<bool> WaitAsync(int millisecondsTimeout) { return WaitAsync(millisecondsTimeout, default(System.Threading.CancellationToken)); }
    public System.Threading.Tasks.Task<bool> WaitAsync(TimeSpan timeout) { return WaitAsync(Times.Ms(timeout, "timeout"), default(System.Threading.CancellationToken)); }

    public System.Threading.Tasks.Task<bool> WaitAsync(int millisecondsTimeout, System.Threading.CancellationToken cancellationToken)
    {
        return (System.Threading.Tasks.Task<bool>)(object)Queue(millisecondsTimeout, (CancellationToken)(object)cancellationToken);
    }

    private Task<bool> Queue(int ms, CancellationToken token)
    {
        CheckDisposed();
        Parking.CheckTimeout(ms);
        if (token.IsCancellationRequested)
            return Task.FromCanceled<bool>(token);
        Waiter w;
        lock (_lock)
        {
            if (_count > 0)
            {
                _count--;
                return Task.FromResult(true);
            }
            if (ms == 0)
                return Task.FromResult(false);
            w = new Waiter();
            w.Owner = this;
            w.CancelToken = token;
            Waiter last = _first;
            if (last == null)
                _first = w;
            else
            {
                while (last.NextWaiter != null)
                    last = last.NextWaiter;
                last.NextWaiter = w;
            }
            if (ms > 0)
            {
                w.Timer = new Alarm();
                w.Timer.Of = w;
                TimerQueue.Add(w.Timer, ms);
            }
        }
        if (token.CanBeCanceled)
            w.Canceled = token.Register(CancelWaiter, w);
        return w;
    }

    public int Release() { return Release(1); }

    public int Release(int releaseCount)
    {
        CheckDisposed();
        if (releaseCount < 1)
            throw new ArgumentOutOfRangeException("releaseCount", "The releaseCount argument must be greater than zero.");
        Waiter go = null;
        int before;
        lock (_lock)
        {
            before = _count;
            if (_most - _count < releaseCount)
                throw new SemaphoreFullException();
            _count += releaseCount;
            for (int i = Math.Min(releaseCount, _waiting); i > 0; i--)
                Monitor.Pulse(_lock);
            // what the threads that wait leave
            Waiter last = null;
            for (int spare = _count - _waiting; spare > 0 && _first != null; spare--)
            {
                Waiter w = _first;
                _first = w.NextWaiter;
                w.NextWaiter = null;
                if (last == null)
                    go = w;
                else
                    last.NextWaiter = w;
                last = w;
                _count--;
            }
        }
        // the rest of an async method does not run inside Release (as .NET)
        while (go != null)
        {
            Waiter w = go;
            go = w.NextWaiter;
            if (w.Timer != null)
                TimerQueue.Remove(w.Timer);
            w.Canceled.Unregister();
            Pool.Queue(new Give(w));
        }
        return before;
    }

    private sealed class Give : WorkItem
    {
        private readonly Waiter _w;
        internal Give(Waiter w) { _w = w; }
        internal override void Execute() { _w.SetResult(true); }
    }

    public void Dispose() { _disposed = true; }
}

public class CountdownEvent : IDisposable
{
    private readonly ManualResetEventSlim _done;
    private readonly object _lock = new object();
    private int _initial;
    private int _left;

    public CountdownEvent(int initialCount)
    {
        if (initialCount < 0)
            throw new ArgumentOutOfRangeException("initialCount", "Non-negative number required.");
        _initial = _left = initialCount;
        _done = new ManualResetEventSlim(initialCount == 0);
    }

    public int InitialCount { get { return _initial; } }
    public int CurrentCount { get { return Volatile.Read(ref _left); } }
    public bool IsSet { get { return CurrentCount == 0; } }
    public bool Signal() { return Signal(1); }

    public bool Signal(int signalCount)
    {
        if (signalCount <= 0)
            throw new ArgumentOutOfRangeException("signalCount", "Positive number required.");
        lock (_lock)
        {
            if (_left < signalCount)
                throw new InvalidOperationException("Invalid attempt made to decrement the event's count below zero.");
            _left -= signalCount;
            if (_left > 0)
                return false;
        }
        _done.Set();
        return true;
    }

    public void AddCount() { AddCount(1); }

    public void AddCount(int signalCount)
    {
        if (!TryAddCount(signalCount))
            throw new InvalidOperationException("The event is already signaled and cannot be incremented.");
    }

    public bool TryAddCount() { return TryAddCount(1); }

    public bool TryAddCount(int signalCount)
    {
        if (signalCount <= 0)
            throw new ArgumentOutOfRangeException("signalCount", "Positive number required.");
        lock (_lock)
        {
            if (_left == 0)
                return false;
            if (_left > int.MaxValue - signalCount)
                throw new InvalidOperationException("The increment operation would cause the CurrentCount to overflow.");
            _left += signalCount;
            return true;
        }
    }

    public void Reset() { Reset(_initial); }

    public void Reset(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException("count", "Non-negative number required.");
        lock (_lock)
        {
            _initial = _left = count;
            if (count == 0)
                _done.Set();
            else
                _done.Reset();
        }
    }

    public void Wait() { _done.Wait(); }
    public void Wait(CancellationToken cancellationToken) { _done.Wait(cancellationToken); }
    public bool Wait(int millisecondsTimeout) { return _done.Wait(millisecondsTimeout); }
    public bool Wait(TimeSpan timeout) { return _done.Wait(Times.Ms(timeout, "timeout")); }
    public bool Wait(int millisecondsTimeout, CancellationToken cancellationToken) { return _done.Wait(millisecondsTimeout, cancellationToken); }
    public void Dispose() { _done.Dispose(); }
}

public class Barrier : IDisposable
{
    private readonly object _lock = new object();
    private readonly Action<System.Threading.Barrier> _after;
    private int _all;
    private int _here;
    private long _phase;
    private Exception _failed;
    private bool _running;                  // the post-phase action

    public Barrier(int participantCount) : this(participantCount, null) { }

    public Barrier(int participantCount, Action<System.Threading.Barrier> postPhaseAction)
    {
        if (participantCount < 0 || participantCount > 32767)
            throw new ArgumentOutOfRangeException("participantCount", "The participantCount argument must be non-negative and less than or equal to 32767.");
        _all = participantCount;
        _after = postPhaseAction;
    }

    public int ParticipantCount { get { return _all; } }
    public int ParticipantsRemaining { get { return _all - _here; } }
    public long CurrentPhaseNumber { get { return Volatile.Read(ref _phase); } }

    // under _lock, everyone is here
    private void Finish()
    {
        _failed = null;
        if (_after != null)
        {
            _running = true;
            try
            {
                _after((System.Threading.Barrier)(object)this);
            }
            catch (Exception e)
            {
                _failed = e;
            }
            _running = false;
        }
        _here = 0;
        _phase++;
        Monitor.PulseAll(_lock);
    }

    public void SignalAndWait() { SignalAndWait(-1); }

    public bool SignalAndWait(int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        int start = ThreadRuntime.Ticks();
        Exception failed;
        lock (_lock)
        {
            if (_running)
                throw new InvalidOperationException("This method may not be called from within the postPhaseAction.");
            if (_all == 0)
                throw new InvalidOperationException("The barrier has no registered participants.");
            long mine = _phase;
            if (++_here == _all)
                Finish();
            while (_phase == mine)
            {
                int left = Parking.Left(start, millisecondsTimeout);
                if (left == 0)
                {
                    _here--;
                    return false;
                }
                Monitor.Wait(_lock, left);
            }
            failed = _failed;
        }
        if (failed != null)
            throw new BarrierPostPhaseException(failed);
        return true;
    }

    public long AddParticipant() { return AddParticipants(1); }

    public long AddParticipants(int participantCount)
    {
        if (participantCount < 1)
            throw new ArgumentOutOfRangeException("participantCount", "The participantCount argument must be a positive value.");
        lock (_lock)
        {
            if (_running)
                throw new InvalidOperationException("This method may not be called from within the postPhaseAction.");
            _all += participantCount;
            return _phase;
        }
    }

    public void RemoveParticipant() { RemoveParticipants(1); }

    public void RemoveParticipants(int participantCount)
    {
        if (participantCount < 1)
            throw new ArgumentOutOfRangeException("participantCount", "The participantCount argument must be a positive value.");
        lock (_lock)
        {
            if (_running)
                throw new InvalidOperationException("This method may not be called from within the postPhaseAction.");
            if (_all < participantCount)
                throw new ArgumentOutOfRangeException("participantCount", "The participantCount argument must be less than or equal the number of participants.");
            if (_all - participantCount < _here)
                throw new InvalidOperationException("The participantCount argument is greater than the number of participants that haven't yet arrived at the barrier in this phase.");
            _all -= participantCount;
            if (_here > 0 && _here == _all)
                Finish();
        }
    }

    public void Dispose() { }
}

/// <summary>What `lock` uses when the object is a Lock (C# 13).</summary>
public sealed class Lock
{
    private readonly object _gate = new object();

    public void Enter() { Monitor.Enter(_gate); }
    public bool TryEnter() { return Monitor.TryEnter(_gate); }
    public bool TryEnter(int millisecondsTimeout) { return Monitor.TryEnter(_gate, millisecondsTimeout); }
    public bool TryEnter(TimeSpan timeout) { return Monitor.TryEnter(_gate, Times.Ms(timeout, "timeout")); }
    public void Exit() { Monitor.Exit(_gate); }
    public bool IsHeldByCurrentThread { get { return Monitor.IsEntered(_gate); } }

    public Scope EnterScope()
    {
        Enter();
        return new Scope(this);
    }

    public ref struct Scope
    {
        private Lock _of;
        internal Scope(Lock of) { _of = of; }

        public void Dispose()
        {
            Lock l = _of;
            _of = null;
            if (l != null)
                l.Exit();
        }
    }
}

public enum LockRecursionPolicy { NoRecursion = 0, SupportsRecursion = 1 }

public class ReaderWriterLockSlim : IDisposable
{
    // one thread's holds
    private sealed class Mine
    {
        internal int Reads;
        internal int Writes;
        internal int Upgrades;
    }

    private readonly object _lock = new object();
    private readonly bool _again;
    private readonly Dictionary<int, Mine> _mine = new Dictionary<int, Mine>();
    private int _readers;                   // threads that read
    private Mine _writer;
    private Mine _upgrader;
    private int _writersWaiting;
    private int _readersWaiting;
    private int _upgradersWaiting;

    public ReaderWriterLockSlim() { }
    public ReaderWriterLockSlim(System.Threading.LockRecursionPolicy recursionPolicy) { _again = recursionPolicy == System.Threading.LockRecursionPolicy.SupportsRecursion; }

    public System.Threading.LockRecursionPolicy RecursionPolicy { get { return _again ? System.Threading.LockRecursionPolicy.SupportsRecursion : System.Threading.LockRecursionPolicy.NoRecursion; } }

    private Mine Me(bool make)
    {
        int id = Environment.CurrentManagedThreadId;
        Mine m;
        if (_mine.TryGetValue(id, out m) || !make)
            return m;
        m = new Mine();
        _mine[id] = m;
        return m;
    }

    private void Left(Mine m)
    {
        if (m.Reads == 0 && m.Writes == 0 && m.Upgrades == 0)
            _mine.Remove(Environment.CurrentManagedThreadId);
        Monitor.PulseAll(_lock);
    }

    private static LockRecursionException No(string s) { return new LockRecursionException(s); }

    public bool TryEnterReadLock(int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        int start = ThreadRuntime.Ticks();
        lock (_lock)
        {
            Mine m = Me(false);
            if (m != null && !_again)
            {
                if (m.Writes > 0)
                    throw No("A read lock may not be acquired with the write lock held in this mode.");
                if (m.Reads > 0)
                    throw No("Recursive read lock acquisitions not allowed in this mode.");
            }
            if (m == null)
                while (_writer != null || _writersWaiting > 0)
                {
                    int left = Parking.Left(start, millisecondsTimeout);
                    if (left == 0)
                        return false;
                    _readersWaiting++;
                    Monitor.Wait(_lock, left);
                    _readersWaiting--;
                }
            m = Me(true);
            if (m.Reads++ == 0)
                _readers++;
            return true;
        }
    }

    public bool TryEnterWriteLock(int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        int start = ThreadRuntime.Ticks();
        lock (_lock)
        {
            Mine m = Me(false);
            if (m != null)
            {
                if (m.Writes > 0 && !_again)
                    throw No("Recursive write lock acquisitions not allowed in this mode.");
                if (m.Writes == 0 && m.Reads > 0 && (!_again || m.Upgrades == 0))
                    throw No("Write lock may not be acquired with read lock held. This pattern is prone to deadlocks. Please ensure that read locks are released before taking a write lock. If an upgrade is necessary, use an upgrade lock in place of the read lock.");
            }
            if (m == null || m.Writes == 0)
            {
                int own = m != null && m.Reads > 0 ? 1 : 0;
                while (_writer != null || _readers > own || (_upgrader != null && _upgrader != m))
                {
                    int left = Parking.Left(start, millisecondsTimeout);
                    if (left == 0)
                    {
                        Monitor.PulseAll(_lock);    // readers this one kept out
                        return false;
                    }
                    _writersWaiting++;
                    Monitor.Wait(_lock, left);
                    _writersWaiting--;
                }
            }
            m = Me(true);
            m.Writes++;
            _writer = m;
            return true;
        }
    }

    public bool TryEnterUpgradeableReadLock(int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        int start = ThreadRuntime.Ticks();
        lock (_lock)
        {
            Mine m = Me(false);
            if (m != null)
            {
                if (!_again && m.Upgrades > 0)
                    throw No("Recursive upgradeable lock acquisitions not allowed in this mode.");
                if (!_again && m.Writes > 0)
                    throw No("Upgradeable lock may not be acquired with write lock held in this mode. Acquiring Upgradeable lock gives the ability to read along with an option to upgrade to a writer.");
                if (m.Reads > 0 && m.Upgrades == 0 && m.Writes == 0)
                    throw No("Upgradeable lock may not be acquired with read lock held.");
            }
            if (m == null)
                while (_writer != null || _upgrader != null || _writersWaiting > 0)
                {
                    int left = Parking.Left(start, millisecondsTimeout);
                    if (left == 0)
                        return false;
                    _upgradersWaiting++;
                    Monitor.Wait(_lock, left);
                    _upgradersWaiting--;
                }
            m = Me(true);
            m.Upgrades++;
            _upgrader = m;
            return true;
        }
    }

    public void EnterReadLock() { TryEnterReadLock(-1); }
    public void EnterWriteLock() { TryEnterWriteLock(-1); }
    public void EnterUpgradeableReadLock() { TryEnterUpgradeableReadLock(-1); }
    public bool TryEnterReadLock(TimeSpan timeout) { return TryEnterReadLock(Times.Ms(timeout, "timeout")); }
    public bool TryEnterWriteLock(TimeSpan timeout) { return TryEnterWriteLock(Times.Ms(timeout, "timeout")); }
    public bool TryEnterUpgradeableReadLock(TimeSpan timeout) { return TryEnterUpgradeableReadLock(Times.Ms(timeout, "timeout")); }

    public void ExitReadLock()
    {
        lock (_lock)
        {
            Mine m = Me(false);
            if (m == null || m.Reads == 0)
                throw new SynchronizationLockException("The read lock is being released without being held.");
            if (--m.Reads == 0)
                _readers--;
            Left(m);
        }
    }

    public void ExitWriteLock()
    {
        lock (_lock)
        {
            Mine m = Me(false);
            if (m == null || m.Writes == 0)
                throw new SynchronizationLockException("The write lock is being released without being held.");
            if (--m.Writes == 0)
                _writer = null;
            Left(m);
        }
    }

    public void ExitUpgradeableReadLock()
    {
        lock (_lock)
        {
            Mine m = Me(false);
            if (m == null || m.Upgrades == 0)
                throw new SynchronizationLockException("The upgradeable lock is being released without being held.");
            if (--m.Upgrades == 0)
                _upgrader = null;
            Left(m);
        }
    }

    private int Count(int what)
    {
        lock (_lock)
        {
            Mine m = Me(false);
            return m == null ? 0 : what == 0 ? m.Reads : what == 1 ? m.Writes : m.Upgrades;
        }
    }

    public int CurrentReadCount { get { return _readers; } }
    public int RecursiveReadCount { get { return Count(0); } }
    public int RecursiveWriteCount { get { return Count(1); } }
    public int RecursiveUpgradeCount { get { return Count(2); } }
    public bool IsReadLockHeld { get { return Count(0) > 0; } }
    public bool IsWriteLockHeld { get { return Count(1) > 0; } }
    public bool IsUpgradeableReadLockHeld { get { return Count(2) > 0; } }
    public int WaitingReadCount { get { return _readersWaiting; } }
    public int WaitingWriteCount { get { return _writersWaiting; } }
    public int WaitingUpgradeCount { get { return _upgradersWaiting; } }

    public void Dispose()
    {
        if (_mine.Count > 0 || _readersWaiting + _writersWaiting + _upgradersWaiting > 0)
            throw new SynchronizationLockException("The lock is being disposed while still being used. It either is being held by a thread and/or has active waiters waiting to acquire the lock.");
    }
}

/// <summary>A callback again and again, on a pool thread.</summary>
public sealed class Timer : IDisposable
{
    private sealed class Node : TimerNode
    {
        internal Timer Of;
        internal override void Execute() { Of.Fire(this); }
    }

    private readonly object _lock = new object();
    private readonly TimerCallback _callback;
    private readonly object _state;
    private int _period;
    private Node _node;                     // null: stopped
    private bool _disposed;

    public Timer(TimerCallback callback)
    {
        if (callback == null)
            throw new ArgumentNullException("callback");
        _callback = callback;
        _state = this;
    }

    public Timer(TimerCallback callback, object state, int dueTime, int period)
    {
        if (callback == null)
            throw new ArgumentNullException("callback");
        _callback = callback;
        _state = state;
        Change(dueTime, period);
    }

    public Timer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period)
        : this(callback, state, Times.Ms(dueTime, "dueTime"), Times.Ms(period, "period")) { }

    public bool Change(int dueTime, int period)
    {
        if (dueTime < -1)
            throw new ArgumentOutOfRangeException("dueTime", "Number must be either non-negative and less than or equal to Int32.MaxValue or -1.");
        if (period < -1)
            throw new ArgumentOutOfRangeException("period", "Number must be either non-negative and less than or equal to Int32.MaxValue or -1.");
        lock (_lock)
        {
            if (_disposed)
                return false;
            Stop();
            _period = period;
            if (dueTime >= 0)
                Start(dueTime);
            return true;
        }
    }

    public bool Change(TimeSpan dueTime, TimeSpan period) { return Change(Times.Ms(dueTime, "dueTime"), Times.Ms(period, "period")); }

    private void Start(int ms)
    {
        Node n = new Node();
        n.Of = this;
        _node = n;
        TimerQueue.Add(n, ms);
    }

    private void Stop()
    {
        if (_node != null)
            TimerQueue.Remove(_node);
        _node = null;
    }

    private void Fire(Node n)
    {
        lock (_lock)
        {
            if (_node != n)
                return;                     // stopped or changed meanwhile
            _node = null;
            if (_period > 0)
                Start(_period);
        }
        _callback(_state);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            Stop();
        }
    }
}
