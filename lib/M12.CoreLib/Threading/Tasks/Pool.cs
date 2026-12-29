// The thread pool and the timer queue that Task, Task.Delay, CancelAfter and
// ThreadPool.QueueUserWorkItem use (C# roadmap 3.5, docs/Threads.md).

using System;
using System.Threading;

namespace M12.CoreLib.Threading;

using M12.CoreLib.Threading.Exceptions;

/// <summary>Something a pool thread runs once.</summary>
internal abstract class WorkItem
{
    internal WorkItem NextWork;

    internal abstract void Execute();
}

internal sealed class ActionWork : WorkItem
{
    private readonly Action _action;

    internal ActionWork(Action action)
    {
        _action = action;
    }

    internal override void Execute()
    {
        _action();
    }
}

internal sealed class CallbackWork : WorkItem
{
    private readonly WaitCallback _callback;
    private readonly object _state;

    internal CallbackWork(WaitCallback callback, object state)
    {
        _callback = callback;
        _state = state;
    }

    internal override void Execute()
    {
        _callback(_state);
    }
}

/// <summary>
/// Background threads that run work items in the order they came. There are up
/// to Limit of them, one a CPU; one that blocks in a wait for a task does not
/// count (another may take its place, so tasks that wait for tasks do not stop
/// each other), and when nothing left the queue for StallMs although work
/// waits - the threads sleep, or hold each other up in locks - one more is
/// made. A thread that found no work for IdleMs ends.
/// </summary>
internal static class Pool
{
    private const int IdleMs = 10000;
    private const int StallMs = 100;
    private const int Most = 256;

    private static readonly object s_lock = new object();
    private static WorkItem s_first;
    private static WorkItem s_last;
    private static int s_threads;
    private static int s_idle;              // wait for work, and no Pulse chose them yet
    private static int s_blocked;           // wait for a task
    private static int s_taken;             // work items taken so far
    private static int s_limit;
    private static readonly StallCheck s_check = new StallCheck();

    [ThreadStatic]
    private static bool t_worker;

    private static int Limit()
    {
        if (s_limit == 0)
        {
            int cpus = CorlibEnvironment.ProcessorCount;
            s_limit = cpus < 2 ? 2 : cpus;
        }
        return s_limit;
    }

    internal static void Queue(WorkItem w)
    {
        lock (s_lock)
        {
            if (s_last == null)
                s_first = w;
            else
                s_last.NextWork = w;
            s_last = w;
            if (s_idle > 0)
            {
                s_idle--;
                Monitor.Pulse(s_lock);
            }
            else
                Grow();
        }
    }

    // work waits and no thread is idle (under the lock)
    private static void Grow()
    {
        if (s_threads - s_blocked < Limit())
            AddThread();
        else if (!s_check.Queued)
        {
            s_check.Taken = s_taken;
            TimerQueue.Add(s_check, StallMs);
        }
    }

    private static void AddThread()
    {
        if (s_threads >= Most)
            return;
        Thread t = new Thread(Worker);
        t.IsBackground = true;
        t.Name = ".NET TP Worker";
        s_threads++;
        try
        {
            t.Start();
        }
        catch (OutOfMemoryException)
        {
            s_threads--;
            if (s_threads == 0)
                throw;                      // nobody would ever run it
        }
    }

    private static void Worker()
    {
        t_worker = true;
        while (true)
        {
            WorkItem w;
            lock (s_lock)
            {
                while (s_first == null)
                {
                    s_idle++;
                    if (!Monitor.Wait(s_lock, IdleMs))
                    {
                        s_idle--;           // (a Pulse would have done it)
                        if (s_first == null)
                        {
                            s_threads--;
                            return;
                        }
                    }
                }
                w = s_first;
                s_first = w.NextWork;
                if (s_first == null)
                    s_last = null;
                w.NextWork = null;
                s_taken++;
            }
            w.Execute();
        }
    }

    internal static bool OnWorker
    {
        get { return t_worker; }
    }

    /// <summary>Bytes of this thread's stack below here.</summary>
    internal static unsafe long StackLeft()
    {
        int here = 0;
        return (long)&here - *(long*)(ThreadRuntime.Tcb() + M12.Abi.ThreadABI.TCB_STACK_LOW);
    }

    /// <summary>A pool thread starts / ends waiting for a task.</summary>
    internal static bool EnterWait()
    {
        if (!t_worker)
            return false;
        lock (s_lock)
        {
            s_blocked++;
            if (s_first != null && s_idle == 0)
                Grow();
        }
        return true;
    }

    internal static void LeaveWait()
    {
        lock (s_lock)
            s_blocked--;
    }

    private sealed class StallCheck : TimerNode
    {
        internal int Taken;

        internal override bool Direct
        {
            get { return true; }
        }

        internal override void Execute()
        {
            lock (s_lock)
            {
                if (s_first == null)
                    return;
                if (s_taken == Taken && s_idle == 0)
                    AddThread();
                Taken = s_taken;
                if (!Queued)
                    TimerQueue.Add(this, StallMs);
            }
        }
    }
}

/// <summary>Something to do at a time: a pool thread runs it (Direct: the
/// timer thread itself, it must be short).</summary>
internal abstract class TimerNode : WorkItem
{
    internal int Due;                       // ThreadRuntime.Ticks
    internal TimerNode NextTimer;
    internal bool Queued;                   // it is in the list (under the list's lock)

    internal virtual bool Direct
    {
        get { return false; }
    }
}

/// <summary>The timers, the earliest first, and the background thread that
/// waits for the first one; it ends when there was none for a while.</summary>
internal static class TimerQueue
{
    private const int IdleMs = 10000;

    private static readonly object s_lock = new object();
    private static TimerNode s_first;
    private static bool s_running;

    internal static void Add(TimerNode n, int ms)
    {
        lock (s_lock)
        {
            int now = ThreadRuntime.Ticks();
            n.Due = now + ms;
            n.Queued = true;
            TimerNode prev = null;
            TimerNode c = s_first;
            while (c != null && c.Due - now <= ms)
            {
                prev = c;
                c = c.NextTimer;
            }
            n.NextTimer = c;
            if (prev != null)
            {
                prev.NextTimer = n;
                return;                     // not the first: the thread's wait is still right
            }
            s_first = n;
            if (s_running)
            {
                Monitor.Pulse(s_lock);
                return;
            }
            Thread t = new Thread(Run);
            t.IsBackground = true;
            t.Name = ".NET Timer";
            t.Start();
            s_running = true;
        }
    }

    /// <summary>true: it was waiting and will not run; false: it has run or is
    /// about to.</summary>
    internal static bool Remove(TimerNode n)
    {
        lock (s_lock)
        {
            if (!n.Queued)
                return false;
            TimerNode prev = null;
            TimerNode c = s_first;
            while (c != n)
            {
                prev = c;
                c = c.NextTimer;
            }
            if (prev == null)
                s_first = n.NextTimer;
            else
                prev.NextTimer = n.NextTimer;
            n.NextTimer = null;
            n.Queued = false;
            return true;
        }
    }

    private static void Run()
    {
        while (true)
        {
            TimerNode n;
            lock (s_lock)
            {
                while (true)
                {
                    n = s_first;
                    if (n == null)
                    {
                        if (!Monitor.Wait(s_lock, IdleMs) && s_first == null)
                        {
                            s_running = false;
                            return;
                        }
                        continue;
                    }
                    int left = n.Due - ThreadRuntime.Ticks();
                    if (left <= 0)
                        break;
                    Monitor.Wait(s_lock, left);
                }
                s_first = n.NextTimer;
                n.NextTimer = null;
                n.Queued = false;
            }
            if (n.Direct)
                n.Execute();
            else
                Pool.Queue(n);
        }
    }
}

/// <summary>System.Threading.ThreadPool: QueueUserWorkItem. An exception no
/// one catches in a work item ends the program, as in .NET.</summary>
public static class CorlibThreadPool
{
    public static bool QueueUserWorkItem(WaitCallback callBack)
    {
        return QueueUserWorkItem(callBack, null);
    }

    public static bool QueueUserWorkItem(WaitCallback callBack, object state)
    {
        if (callBack == null)
            throw new ArgumentNullException("callBack");
        Pool.Queue(new CallbackWork(callBack, state));
        return true;
    }
}
