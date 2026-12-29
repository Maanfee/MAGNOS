// What happens when a task is done: its continuations, and the tasks made of
// other tasks (C# roadmap 3.5, docs/Threads.md).

using System;
using System.Collections.Generic;
using System.Threading;

namespace M12.CoreLib.Threading.Tasks;

using M12.CoreLib.Threading.Exceptions;

/// <summary>One entry of a task's list, run once by the thread that gave the
/// task its outcome.</summary>
internal abstract class Continuation
{
    internal Continuation Next;

    /// <summary>The list of a task that is done.</summary>
    internal static readonly Continuation Closed = new ClosedList();

    /// <summary>apart: not in this thread (RunContinuationsAsynchronously).</summary>
    internal abstract void Run(Task done, bool apart);

    private sealed class ClosedList : Continuation
    {
        internal override void Run(Task done, bool apart) { }
    }
}

/// <summary>The rest of a method that awaits the task: in the thread that
/// finished the task, at once, as .NET does without a synchronization context;
/// a chain of them deeper than Deepest goes on in a pool thread.</summary>
internal sealed class AwaitContinuation : Continuation
{
    private const int Deepest = 16;

    [ThreadStatic]
    private static int t_depth;

    private readonly Action _action;

    internal AwaitContinuation(Action action)
    {
        _action = action;
    }

    internal override void Run(Task done, bool apart)
    {
        if (apart || t_depth >= Deepest)
        {
            Pool.Queue(new ActionWork(_action));
            return;
        }
        t_depth++;
        try
        {
            _action();
        }
        finally
        {
            t_depth--;
        }
    }
}

/// <summary>ContinueWith: starts the next task, or cancels it when the options
/// leave this outcome out.</summary>
internal sealed class StartContinuation : Continuation
{
    private readonly Task _next;
    private readonly TaskContinuationOptions _options;

    internal StartContinuation(Task next, TaskContinuationOptions options)
    {
        _next = next;
        _options = options;
    }

    internal override void Run(Task done, bool apart)
    {
        TaskContinuationOptions left = done.Status == TaskStatus.RanToCompletion ? TaskContinuationOptions.NotOnRanToCompletion
            : done.Status == TaskStatus.Faulted ? TaskContinuationOptions.NotOnFaulted : TaskContinuationOptions.NotOnCanceled;
        if ((_options & left) != 0)
            _next.SetCanceled(null);
        else if (!apart && (_options & TaskContinuationOptions.ExecuteSynchronously) != 0)
            _next.RunCode();
        else
            _next.Schedule();
    }
}

/// <summary>A thread waits until so many things have happened.</summary>
internal sealed unsafe class Signal : Continuation
{
    private int _left;                      // futex
    internal static readonly Action<object> SetIt = Set;

    internal Signal(int count)
    {
        _left = count;
    }

    private static void Set(object s)
    {
        ((Signal)s).Set();
    }

    internal void Set()
    {
        Interlocked.Decrement(ref _left);
        fixed (int* p = &_left)
            ThreadRuntime.FutexWake((long)p, int.MaxValue);
    }

    internal override void Run(Task done, bool apart)
    {
        Set();
    }

    internal bool Wait(int ms)
    {
        int start = ThreadRuntime.Ticks();
        bool worker = Pool.EnterWait();
        bool r = true;
        while (true)
        {
            int now = Volatile.Read(ref _left);
            if (now <= 0)
                break;
            int left = Parking.Left(start, ms);
            if (left == 0)
            {
                r = false;
                break;
            }
            fixed (int* p = &_left)
                Parking.Wait((long)p, now, left);
        }
        if (worker)
            Pool.LeaveWait();
        return r;
    }
}

// ------------------------------------------------ the tasks ContinueWith makes

internal sealed class ActionAfter : Task
{
    private readonly Task _done;
    private readonly Action<Task> _action;

    internal ActionAfter(Task done, Action<Task> action, CancellationToken token, TaskContinuationOptions options)
        : base((object)null, token, (TaskCreationOptions)((int)options & 0xFFFF))
    {
        _done = done;
        _action = action;
    }

    internal override void Invoke()
    {
        _action(_done);
    }
}

internal sealed class FuncAfter<TResult> : Task<TResult>
{
    private readonly Task _done;
    private readonly Func<Task, TResult> _function;

    internal FuncAfter(Task done, Func<Task, TResult> function, CancellationToken token, TaskContinuationOptions options)
        : base((object)null, token, (TaskCreationOptions)((int)options & 0xFFFF))
    {
        _done = done;
        _function = function;
    }

    internal override void Invoke()
    {
        KeepResult(_function(_done));
    }
}

internal sealed class ActionAfterResult<T> : Task
{
    private readonly Task<T> _done;
    private readonly Action<Task<T>> _action;

    internal ActionAfterResult(Task<T> done, Action<Task<T>> action, CancellationToken token, TaskContinuationOptions options)
        : base((object)null, token, (TaskCreationOptions)((int)options & 0xFFFF))
    {
        _done = done;
        _action = action;
    }

    internal override void Invoke()
    {
        _action(_done);
    }
}

internal sealed class FuncAfterResult<T, TResult> : Task<TResult>
{
    private readonly Task<T> _done;
    private readonly Func<Task<T>, TResult> _function;

    internal FuncAfterResult(Task<T> done, Func<Task<T>, TResult> function, CancellationToken token, TaskContinuationOptions options)
        : base((object)null, token, (TaskCreationOptions)((int)options & 0xFFFF))
    {
        _done = done;
        _function = function;
    }

    internal override void Invoke()
    {
        KeepResult(_function(_done));
    }
}

// ----------------------------------------------------- tasks made of other tasks

internal static class Promises
{
    internal static void Check(Task[] tasks)
    {
        if (tasks == null)
            throw new ArgumentNullException("tasks");
        for (int i = 0; i < tasks.Length; i++)
            if (tasks[i] == null)
                throw new ArgumentException("The tasks argument included a null value.");
    }

    internal static T[] Copy<T>(T[] from)
    {
        T[] r = new T[from.Length];
        for (int i = 0; i < from.Length; i++)
            r[i] = from[i];
        return r;
    }

    internal static T[] Copy<T>(System.ReadOnlySpan<T> from)
    {
        T[] r = new T[from.Length];
        for (int i = 0; i < from.Length; i++)
            r[i] = from[i];
        return r;
    }

    internal static T[] Copy<T>(IEnumerable<T> from)
    {
        if (from == null)
            throw new ArgumentNullException("tasks");
        List<T> l = new List<T>();
        foreach (T t in from)
            l.Add(t);
        return l.ToArray();
    }
}

internal interface IPart
{
    void PartDone(Task done);
}

/// <summary>Tells a promise that one of its tasks is done.</summary>
internal sealed class PartContinuation : Continuation
{
    private readonly IPart _whole;

    internal PartContinuation(IPart whole)
    {
        _whole = whole;
    }

    internal override void Run(Task done, bool apart)
    {
        _whole.PartDone(done);
    }
}

internal sealed class WhenAllPromise : Task, IPart
{
    private readonly Task[] _tasks;
    private int _left;

    internal WhenAllPromise(Task[] tasks)
    {
        _tasks = tasks;
        _left = tasks.Length;
        if (tasks.Length == 0)
            SetRan();
        for (int i = 0; i < tasks.Length; i++)
            tasks[i].ContinueOrRun(new PartContinuation(this));
    }

    public void PartDone(Task done)
    {
        if (Interlocked.Decrement(ref _left) == 0 && !Failed(this, _tasks))
            SetRan();
    }

    /// <summary>Every failure, in the order of the tasks; else a cancellation.</summary>
    internal static bool Failed(Task whole, Task[] tasks)
    {
        List<Exception> errors = null;
        Task canceled = null;
        for (int i = 0; i < tasks.Length; i++)
        {
            if (tasks[i].IsFaulted)
            {
                if (errors == null)
                    errors = new List<Exception>();
                tasks[i].AddErrors(errors);
            }
            else if (tasks[i].IsCanceled && canceled == null)
                canceled = tasks[i];
        }
        if (errors != null)
            whole.SetFaulted(errors);
        else if (canceled != null)
            whole.SetLike(canceled);
        else
            return false;
        return true;
    }
}

internal sealed class WhenAllPromise<T> : Task<T[]>, IPart
{
    private readonly Task<T>[] _tasks;
    private int _left;

    internal WhenAllPromise(Task<T>[] tasks)
    {
        _tasks = tasks;
        _left = tasks.Length;
        if (tasks.Length == 0)
            SetResult(new T[0]);
        for (int i = 0; i < tasks.Length; i++)
            tasks[i].ContinueOrRun(new PartContinuation(this));
    }

    public void PartDone(Task done)
    {
        if (Interlocked.Decrement(ref _left) != 0 || WhenAllPromise.Failed(this, _tasks))
            return;
        T[] results = new T[_tasks.Length];
        for (int i = 0; i < results.Length; i++)
            results[i] = _tasks[i].ResultUnchecked;
        SetResult(results);
    }
}

internal sealed class WhenAnyPromise<TTask> : Task<TTask>, IPart where TTask : Task
{
    internal WhenAnyPromise(TTask[] tasks)
    {
        if (tasks.Length == 0)
            throw new ArgumentException("The tasks argument contains no tasks.");
        PartContinuation part;
        for (int i = 0; i < tasks.Length && !IsCompleted; i++)
        {
            part = new PartContinuation(this);
            tasks[i].ContinueOrRun(part);
        }
    }

    public void PartDone(Task done)
    {
        SetResult((TTask)done);
    }
}

/// <summary>A task of a task as one: Task.Run(async ..), Unwrap.</summary>
internal sealed class UnwrapPromise : Task, IPart
{
    private readonly Task<Task> _outer;
    private readonly bool _run;             // Task.Run: an OperationCanceledException of the function cancels

    internal UnwrapPromise(Task<Task> outer, bool run)
    {
        _outer = outer;
        _run = run;
        outer.ContinueOrRun(new PartContinuation(this));
    }

    public void PartDone(Task done)
    {
        if (done.Status != TaskStatus.RanToCompletion)
            SetLikeRun(done, _run && done == _outer);
        else if (done != _outer)
            SetRan();
        else if (_outer.ResultUnchecked == null)
            SetCanceled(null);
        else
            _outer.ResultUnchecked.ContinueOrRun(new PartContinuation(this));
    }
}

internal sealed class UnwrapPromise<T> : Task<T>, IPart
{
    private readonly Task<Task<T>> _outer;
    private readonly bool _run;

    internal UnwrapPromise(Task<Task<T>> outer, bool run)
    {
        _outer = outer;
        _run = run;
        outer.ContinueOrRun(new PartContinuation(this));
    }

    public void PartDone(Task done)
    {
        if (done.Status != TaskStatus.RanToCompletion)
            SetLikeRun(done, _run && done == _outer);
        else if (done != _outer)
            SetResult(((Task<T>)done).ResultUnchecked);
        else if (_outer.ResultUnchecked == null)
            SetCanceled(null);
        else
            _outer.ResultUnchecked.ContinueOrRun(new PartContinuation(this));
    }
}

/// <summary>Task.Delay.</summary>
internal sealed class DelayPromise : Task
{
    private sealed class Alarm : TimerNode
    {
        internal DelayPromise Delay;

        internal override void Execute()
        {
            Delay.TimeOver();
        }
    }

    private readonly Alarm _alarm;
    private readonly CancellationTokenRegistration _canceled;

    internal DelayPromise(int ms, CancellationToken token)
    {
        Token = token;
        _alarm = new Alarm();
        _alarm.Delay = this;
        if (token.CanBeCanceled)
            _canceled = token.Register(Cancel, this);
        if (ms >= 0 && !IsCompleted)
            TimerQueue.Add(_alarm, ms);
        if (IsCompleted)
            TimerQueue.Remove(_alarm);      // canceled while it was made
    }

    private void TimeOver()
    {
        if (SetRan())
            _canceled.Unregister();
    }

    private static void Cancel(object delay)
    {
        DelayPromise d = (DelayPromise)delay;
        TimerQueue.Remove(d._alarm);
        d.SetCanceled(null);
    }
}

/// <summary>System.Threading.Tasks.TaskExtensions.</summary>
public static class CorlibTaskExtensions
{
    public static Task Unwrap(this Task<Task> task)
    {
        if (task == null)
            throw new ArgumentNullException("task");
        return new UnwrapPromise(task, false);
    }

    public static Task<TResult> Unwrap<TResult>(this Task<Task<TResult>> task)
    {
        if (task == null)
            throw new ArgumentNullException("task");
        return new UnwrapPromise<TResult>(task, false);
    }
}
