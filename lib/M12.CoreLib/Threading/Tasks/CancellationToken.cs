// System.Threading.CancellationToken, CancellationTokenSource and
// CancellationTokenRegistration for Magnos (C# roadmap 3.5, docs/Threads.md).
// Not here, a compile error when used: WaitHandle, TimeSpan overloads,
// TimeProvider, TryReset, CancelAsync.

using System;
using System.Threading;

namespace M12.CoreLib.Threading;

using M12.CoreLib.Threading.Exceptions;

/// <summary>One callback of a token, in its source's list.</summary>
internal sealed unsafe class CancellationCallback
{
    internal const int Waiting = 0, Running = 1, Over = 2;

    internal Action Plain;
    internal Action<object> WithState;
    internal object State;
    internal CancellationTokenSource Source;
    internal CancellationCallback Next;
    internal CancellationCallback Previous;
    internal int Phase;                     // futex: Waiting, Running, Over
    internal int Thread;                    // who runs it

    internal void Invoke()
    {
        if (Plain != null)
            Plain();
        else
            WithState(State);
    }

    internal void Finish()
    {
        fixed (int* p = &Phase)
        {
            Interlocked.Exchange(ref Phase, Over);
            ThreadRuntime.FutexWake((long)p, int.MaxValue);
        }
    }

    internal void WaitWhileRunning()
    {
        fixed (int* p = &Phase)
            while (Volatile.Read(ref Phase) == Running)
                Parking.Wait((long)p, Running, Parking.Infinite);
    }
}

public readonly struct CancellationTokenRegistration : IDisposable, IEquatable<CancellationTokenRegistration>
{
    private readonly CancellationCallback _callback;

    internal CancellationTokenRegistration(CancellationCallback callback)
    {
        _callback = callback;
    }

    /// <summary>The callback does not run after this, or it has run: waits for
    /// one that runs in another thread.</summary>
    public void Dispose()
    {
        if (_callback != null && !Unregister() && _callback.Thread != MonitorLock.Me())
            _callback.WaitWhileRunning();
    }

    public bool Unregister()
    {
        return _callback != null && _callback.Source.Remove(_callback);
    }

    public CancellationToken Token
    {
        get { return _callback == null ? default(CancellationToken) : _callback.Source.TokenUnchecked(); }
    }

    public bool Equals(CancellationTokenRegistration other)
    {
        return _callback == other._callback;
    }
}

public readonly struct CancellationToken : IEquatable<CancellationToken>
{
    private readonly CancellationTokenSource _source;

    internal CancellationToken(CancellationTokenSource source)
    {
        _source = source;
    }

    public CancellationToken(bool canceled)
    {
        _source = canceled ? CancellationTokenSource.AlreadyCanceled() : null;
    }

    public static CancellationToken None
    {
        get { return default(CancellationToken); }
    }

    public bool IsCancellationRequested
    {
        get { return _source != null && _source.IsCancellationRequested; }
    }

    public bool CanBeCanceled
    {
        get { return _source != null; }
    }

    public void ThrowIfCancellationRequested()
    {
        if (IsCancellationRequested)
            throw new OperationCanceledException("The operation was canceled.", this);
    }

    public CancellationTokenRegistration Register(Action callback)
    {
        if (callback == null)
            throw new ArgumentNullException("callback");
        if (_source == null)
            return default(CancellationTokenRegistration);
        return _source.Add(callback, null, null);
    }

    public CancellationTokenRegistration Register(Action<object> callback, object state)
    {
        if (callback == null)
            throw new ArgumentNullException("callback");
        if (_source == null)
            return default(CancellationTokenRegistration);
        return _source.Add(null, callback, state);
    }

    public bool Equals(CancellationToken other)
    {
        return _source == other._source;
    }

    public override bool Equals(object other)
    {
        return other is CancellationToken && Equals((CancellationToken)other);
    }

    public override int GetHashCode()
    {
        return _source == null ? 0 : _source.GetHashCode();
    }

    public static bool operator ==(CancellationToken left, CancellationToken right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(CancellationToken left, CancellationToken right)
    {
        return !left.Equals(right);
    }
}

public class CancellationTokenSource : IDisposable
{
    private sealed class Deadline : TimerNode
    {
        internal CancellationTokenSource Source;

        internal override void Execute()
        {
            Source.CancelIfNotDisposed();
        }
    }

    private static CancellationTokenSource s_canceled;

    private readonly object _lock = new object();
    private int _requested;
    private bool _disposed;
    private CancellationCallback _last;                 // the callbacks, the newest first to run
    private Deadline _deadline;
    private CancellationTokenRegistration[] _links;     // a linked source's, with its parents

    public CancellationTokenSource() { }

    public CancellationTokenSource(int millisecondsDelay)
    {
        if (millisecondsDelay < -1)
            throw new ArgumentOutOfRangeException("millisecondsDelay");
        CancelAfter(millisecondsDelay);
    }

    public CancellationTokenSource(TimeSpan delay) : this(Times.Ms(delay, "delay")) { }

    public void CancelAfter(TimeSpan delay) { CancelAfter(Times.Ms(delay, "delay")); }

    internal static CancellationTokenSource AlreadyCanceled()
    {
        CancellationTokenSource s = Volatile.Read(ref s_canceled);
        if (s == null)
        {
            s = new CancellationTokenSource();
            s._requested = 1;
            Volatile.Write(ref s_canceled, s);
        }
        return s;
    }

    public bool IsCancellationRequested
    {
        get { return Volatile.Read(ref _requested) != 0; }
    }

    public CancellationToken Token
    {
        get
        {
            CheckDisposed();
            return new CancellationToken(this);
        }
    }

    internal CancellationToken TokenUnchecked()
    {
        return new CancellationToken(this);
    }

    private void CheckDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException("CancellationTokenSource", "The CancellationTokenSource has been disposed.");
    }

    internal CancellationTokenRegistration Add(Action plain, Action<object> withState, object state)
    {
        CancellationCallback c = new CancellationCallback();
        c.Plain = plain;
        c.WithState = withState;
        c.State = state;
        c.Source = this;
        lock (_lock)
        {
            if (_requested == 0)
            {
                if (_disposed)
                    return default(CancellationTokenRegistration);      // as .NET: never called
                c.Previous = _last;
                if (_last != null)
                    _last.Next = c;
                _last = c;
                return new CancellationTokenRegistration(c);
            }
        }
        c.Invoke();                                     // canceled already: at once, here
        return default(CancellationTokenRegistration);
    }

    internal bool Remove(CancellationCallback c)
    {
        lock (_lock)
        {
            if (c.Phase != CancellationCallback.Waiting)
                return false;
            Unlink(c);
            c.Phase = CancellationCallback.Over;
            return true;
        }
    }

    private void Unlink(CancellationCallback c)
    {
        if (c.Next != null)
            c.Next.Previous = c.Previous;
        else
            _last = c.Previous;
        if (c.Previous != null)
            c.Previous.Next = c.Next;
    }

    public void Cancel()
    {
        Cancel(false);
    }

    /// <summary>The callbacks run in this thread, the last registered first;
    /// what they throw comes out as one AggregateException at the end, or at
    /// once (throwOnFirstException).</summary>
    public void Cancel(bool throwOnFirstException)
    {
        CheckDisposed();
        if (Interlocked.Exchange(ref _requested, 1) != 0)
            return;
        StopDeadline();
        System.Collections.Generic.List<Exception> errors = null;
        while (true)
        {
            CancellationCallback c;
            lock (_lock)
            {
                c = _last;
                if (c == null)
                    break;
                Unlink(c);
                c.Thread = MonitorLock.Me();
                c.Phase = CancellationCallback.Running;
            }
            try
            {
                c.Invoke();
            }
            catch (Exception e)
            {
                if (throwOnFirstException)
                    throw;
                if (errors == null)
                    errors = new System.Collections.Generic.List<Exception>();
                errors.Add(e);
            }
            finally
            {
                c.Finish();
            }
        }
        if (errors != null)
            throw new AggregateException(errors);
    }

    private void CancelIfNotDisposed()
    {
        if (_disposed)
            return;
        try
        {
            Cancel(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Cancel in so many milliseconds (-1: not by time); a later call
    /// replaces an earlier one's time.</summary>
    public void CancelAfter(int millisecondsDelay)
    {
        CheckDisposed();
        if (millisecondsDelay < -1)
            throw new ArgumentOutOfRangeException("millisecondsDelay");
        if (IsCancellationRequested)
            return;
        lock (_lock)
        {
            StopDeadline();
            if (millisecondsDelay == -1)
                return;
            Deadline d = new Deadline();
            d.Source = this;
            _deadline = d;
            TimerQueue.Add(d, millisecondsDelay);
        }
    }

    private void StopDeadline()
    {
        Deadline d = _deadline;
        if (d != null)
            TimerQueue.Remove(d);
        _deadline = null;
    }

    private static void CancelLinked(object source)
    {
        ((CancellationTokenSource)source).CancelIfNotDisposed();
    }

    private void Link(CancellationToken token, int at)
    {
        _links[at] = token.Register(CancelLinked, this);
    }

    public static CancellationTokenSource CreateLinkedTokenSource(CancellationToken token)
    {
        CancellationTokenSource s = new CancellationTokenSource();
        s._links = new CancellationTokenRegistration[1];
        s.Link(token, 0);
        return s;
    }

    public static CancellationTokenSource CreateLinkedTokenSource(CancellationToken token1, CancellationToken token2)
    {
        CancellationTokenSource s = new CancellationTokenSource();
        s._links = new CancellationTokenRegistration[2];
        s.Link(token1, 0);
        s.Link(token2, 1);
        return s;
    }

    public static CancellationTokenSource CreateLinkedTokenSource(params CancellationToken[] tokens)
    {
        if (tokens == null)
            throw new ArgumentNullException("tokens");
        if (tokens.Length == 0)
            throw new ArgumentException("No tokens were supplied.");
        CancellationTokenSource s = new CancellationTokenSource();
        s._links = new CancellationTokenRegistration[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
            s.Link(tokens[i], i);
        return s;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopDeadline();
        if (_links != null)
            for (int i = 0; i < _links.Length; i++)
                _links[i].Unregister();
    }
}
