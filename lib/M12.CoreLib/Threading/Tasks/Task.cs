// System.Threading.Tasks.Task and Task<T> for Magnos (C# roadmap 3.5,
// docs/Threads.md). Not here, a compile error when used: TaskScheduler,
// TaskFactory / Task.Factory, TimeSpan and TimeProvider overloads, attached
// child tasks, Task.WhenEach, AsyncState's WaitHandle (IAsyncResult).

using System;
using System.Collections.Generic;
using System.Threading;
using M12.CoreLib.Threading.Compiler;

namespace M12.CoreLib.Threading.Tasks;

using M12.CoreLib.Threading.Exceptions;

public enum TaskStatus
{
    Created = 0,
    WaitingForActivation = 1,
    WaitingToRun = 2,
    Running = 3,
    WaitingForChildrenToComplete = 4,
    RanToCompletion = 5,
    Canceled = 6,
    Faulted = 7,
}

[Flags]
public enum TaskCreationOptions
{
    None = 0,
    PreferFairness = 1,
    LongRunning = 2,
    AttachedToParent = 4,
    DenyChildAttach = 8,
    HideScheduler = 16,
    RunContinuationsAsynchronously = 64,
}

[Flags]
public enum TaskContinuationOptions
{
    None = 0,
    PreferFairness = 1,
    LongRunning = 2,
    AttachedToParent = 4,
    DenyChildAttach = 8,
    HideScheduler = 16,
    LazyCancellation = 32,
    RunContinuationsAsynchronously = 64,
    NotOnRanToCompletion = 0x10000,
    NotOnFaulted = 0x20000,
    NotOnCanceled = 0x40000,
    OnlyOnCanceled = 0x30000,
    OnlyOnFaulted = 0x50000,
    OnlyOnRanToCompletion = 0x60000,
    ExecuteSynchronously = 0x80000,
}

public unsafe class Task : IDisposable
{
    private int _status;                    // TaskStatus
    private int _launched;                  // 1: it was given to a thread (Start ..)
    private bool _queued;                   // it is in the pool's queue, or was
    private int _started;                   // 1: its code runs, or it was canceled before
    private int _claimed;                   // 1: someone gives it its outcome
    private int _done;                      // futex: 1 = it has its outcome
    private int _waiting;                   // threads that wait on _done
    private int _id;
    private TaskCreationOptions _options;
    private Continuation _continuations;    // the newest first; Continuation.Closed once it is done
    private Action _action;
    private Action<object> _actionWithState;
    private object _state;
    private List<Exception> _errors;
    private OperationCanceledException _cancellation;
    private CancellationTokenRegistration _registration;
    internal CancellationToken Token;

    private static int s_ids;
    private static Task s_completed;

    [ThreadStatic]
    private static Task t_current;

    // ----------------------------------------------------------- making one

    // a task without code: the library's promises
    internal Task()
    {
        _status = (int)TaskStatus.WaitingForActivation;
        _launched = 1;
        _started = 1;
    }

    // a task with code (Task<T>'s, a continuation's)
    internal Task(object state, CancellationToken token, TaskCreationOptions options)
    {
        Construct(state, token, options);
    }

    public Task(Action action) : this(action, default(CancellationToken), TaskCreationOptions.None) { }

    public Task(Action action, CancellationToken cancellationToken) : this(action, cancellationToken, TaskCreationOptions.None) { }

    public Task(Action action, TaskCreationOptions creationOptions) : this(action, default(CancellationToken), creationOptions) { }

    public Task(Action action, CancellationToken cancellationToken, TaskCreationOptions creationOptions)
    {
        if (action == null)
            throw new ArgumentNullException("action");
        _action = action;
        Construct(null, cancellationToken, creationOptions);
    }

    public Task(Action<object> action, object state) : this(action, state, default(CancellationToken), TaskCreationOptions.None) { }

    public Task(Action<object> action, object state, CancellationToken cancellationToken) : this(action, state, cancellationToken, TaskCreationOptions.None) { }

    public Task(Action<object> action, object state, CancellationToken cancellationToken, TaskCreationOptions creationOptions)
    {
        if (action == null)
            throw new ArgumentNullException("action");
        _actionWithState = action;
        Construct(state, cancellationToken, creationOptions);
    }

    private void Construct(object state, CancellationToken token, TaskCreationOptions options)
    {
        if ((options & TaskCreationOptions.AttachedToParent) != 0)
            throw new NotSupportedException("Magnos has no attached child tasks");
        _state = state;
        _options = options;
        Token = token;
        if (token.CanBeCanceled)
            _registration = token.Register(CancelBeforeStart, this);
    }

    // its token was canceled: it never runs, if it has not begun
    private static void CancelBeforeStart(object task)
    {
        Task t = (Task)task;
        if (Interlocked.CompareExchange(ref t._started, 1, 0) == 0)
        {
            t._launched = 1;
            t.SetCanceled(null);
        }
    }

    internal void SetOptions(TaskCreationOptions options)
    {
        _options = options;
    }

    internal void SetState(object state)
    {
        _state = state;
    }

    // -------------------------------------------------------- running its code

    private sealed class Work : WorkItem
    {
        private readonly Task _task;

        internal Work(Task task)
        {
            _task = task;
        }

        internal override void Execute()
        {
            _task.RunCode();
        }
    }

    private static void RunInOwnThread(object task)
    {
        ((Task)task).RunCode();
    }

    public void Start()
    {
        if (Interlocked.CompareExchange(ref _launched, 1, 0) != 0)
            throw new InvalidOperationException(IsCompleted
                ? "Start may not be called on a task that has completed."
                : "Start may not be called on a task that was already started, or that has no code.");
        Schedule();
    }

    public void RunSynchronously()
    {
        if (Interlocked.CompareExchange(ref _launched, 1, 0) != 0)
            throw new InvalidOperationException("RunSynchronously may not be called on a task that was already started, or that has no code.");
        RunCode();
    }

    /// <summary>A pool thread runs it (LongRunning: a thread of its own).</summary>
    internal void Schedule()
    {
        _launched = 1;
        Interlocked.CompareExchange(ref _status, (int)TaskStatus.WaitingToRun, (int)TaskStatus.Created);
        Interlocked.CompareExchange(ref _status, (int)TaskStatus.WaitingToRun, (int)TaskStatus.WaitingForActivation);
        if ((_options & TaskCreationOptions.LongRunning) != 0)
        {
            Thread t = new Thread(RunInOwnThread);
            t.IsBackground = true;
            t.Start(this);
            return;
        }
        _queued = true;
        Pool.Queue(new Work(this));
    }

    internal void RunCode()
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
            return;                         // canceled meanwhile
        _launched = 1;
        Volatile.Write(ref _status, (int)TaskStatus.Running);
        if (Token.CanBeCanceled)
            _registration.Dispose();
        Task outer = t_current;
        t_current = this;
        Exception error = null;
        try
        {
            Invoke();
        }
        catch (Exception e)
        {
            error = e;
        }
        t_current = outer;
        if (error == null)
        {
            SetRan();
            return;
        }
        OperationCanceledException canceled = error as OperationCanceledException;
        if (canceled != null && Token.IsCancellationRequested && canceled.CancellationToken == Token)
            SetCanceled(canceled);
        else
            SetFaulted(error);
    }

    internal virtual void Invoke()
    {
        if (_action != null)
            _action();
        else
            _actionWithState(_state);
    }

    // ------------------------------------------------------------ its outcome

    /// <summary>true: the caller gives this task its outcome (one Set.. call).</summary>
    internal bool Claim()
    {
        return Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;
    }

    internal bool SetRan()
    {
        if (!Claim())
            return false;
        Finish(TaskStatus.RanToCompletion);
        return true;
    }

    internal bool SetFaulted(Exception e)
    {
        List<Exception> l = new List<Exception>();
        l.Add(e);
        return SetFaulted(l);
    }

    internal bool SetFaulted(List<Exception> errors)
    {
        if (!Claim())
            return false;
        _errors = errors;
        Finish(TaskStatus.Faulted);
        return true;
    }

    /// <summary>e: what an await throws, null = a TaskCanceledException.</summary>
    internal bool SetCanceled(OperationCanceledException e)
    {
        if (!Claim())
            return false;
        _cancellation = e;
        Finish(TaskStatus.Canceled);
        return true;
    }

    /// <summary>The failure or cancellation of another task, not its success.</summary>
    internal bool SetLike(Task other)
    {
        if (other.Status == TaskStatus.Faulted)
            return SetFaulted(other._errors);
        Token = other.Token;
        return SetCanceled(other._cancellation);
    }

    /// <summary>... the function's of Task.Run(Func&lt;Task&gt;): one that threw an
    /// OperationCanceledException counts as canceled.</summary>
    internal bool SetLikeRun(Task other, bool run)
    {
        if (run && other.Status == TaskStatus.Faulted)
        {
            OperationCanceledException e = other._errors[0] as OperationCanceledException;
            if (e != null)
                return SetCanceled(e);
        }
        return SetLike(other);
    }

    internal void Finish(TaskStatus outcome)
    {
        Volatile.Write(ref _status, (int)outcome);
        Interlocked.Exchange(ref _done, 1);
        if (Volatile.Read(ref _waiting) != 0)
            fixed (int* p = &_done)
                ThreadRuntime.FutexWake((long)p, int.MaxValue);
        Continuation c = Interlocked.Exchange(ref _continuations, Continuation.Closed);
        Continuation first = null;
        while (c != null)                   // in the order they were added
        {
            Continuation next = c.Next;
            c.Next = first;
            first = c;
            c = next;
        }
        bool apart = (_options & TaskCreationOptions.RunContinuationsAsynchronously) != 0;
        while (first != null)
        {
            Continuation next = first.Next;
            first.Next = null;
            first.Run(this, apart);
            first = next;
        }
    }

    /// <summary>false: it is done already, c will not run.</summary>
    internal bool AddContinuation(Continuation c)
    {
        while (true)
        {
            Continuation head = Volatile.Read(ref _continuations);
            if (head == Continuation.Closed)
                return false;
            c.Next = head;
            if (Interlocked.CompareExchange(ref _continuations, c, head) == head)
                return true;
        }
    }

    internal void ContinueOrRun(Continuation c)
    {
        if (!AddContinuation(c))
        {
            c.Next = null;
            c.Run(this, false);
        }
    }

    /// <summary>An await's: the action runs when the task is done.</summary>
    internal void OnCompleted(Action action)
    {
        if (action == null)
            throw new ArgumentNullException("continuation");
        if (!AddContinuation(new AwaitContinuation(action)))
            Pool.Queue(new ActionWork(action));
    }

    // --------------------------------------------------------------- its state

    public TaskStatus Status
    {
        get { return (TaskStatus)Volatile.Read(ref _status); }
    }

    public bool IsCompleted
    {
        get { return Volatile.Read(ref _done) != 0; }
    }

    public bool IsCompletedSuccessfully
    {
        get { return IsCompleted && Status == TaskStatus.RanToCompletion; }
    }

    public bool IsFaulted
    {
        get { return IsCompleted && Status == TaskStatus.Faulted; }
    }

    public bool IsCanceled
    {
        get { return IsCompleted && Status == TaskStatus.Canceled; }
    }

    public AggregateException Exception
    {
        get { return IsFaulted ? new AggregateException(_errors) : null; }
    }

    public object AsyncState
    {
        get { return _state; }
    }

    public TaskCreationOptions CreationOptions
    {
        get { return _options; }
    }

    public int Id
    {
        get
        {
            if (_id == 0)
            {
                int id = Interlocked.Increment(ref s_ids);
                Interlocked.CompareExchange(ref _id, id, 0);
            }
            return _id;
        }
    }

    public static int? CurrentId
    {
        get
        {
            Task t = t_current;
            if (t == null)
                return null;
            return t.Id;
        }
    }

    public void Dispose()
    {
        if (!IsCompleted)
            throw new InvalidOperationException("A task may only be disposed if it is in a completion state (RanToCompletion, Faulted or Canceled).");
    }

    // ---------------------------------------------------------- waiting for it

    private const int InlineStack = 64 * 1024;

    /// <summary>false: the time passed first. Throws nothing of the task's.</summary>
    internal bool WaitDone(int ms)
    {
        if (IsCompleted)
            return true;
        if (ms == 0)
            return false;
        // a pool thread runs a task that has not begun itself instead of waiting
        // for another thread to (as .NET): tasks that wait for tasks need no
        // thread each. What the queue still holds of it does nothing (RunCode).
        if (ms < 0 && _queued && Pool.OnWorker && Volatile.Read(ref _started) == 0 && Pool.StackLeft() > InlineStack)
        {
            RunCode();
            if (IsCompleted)
                return true;
        }
        int start = ThreadRuntime.Ticks();
        bool worker = Pool.EnterWait();
        Interlocked.Increment(ref _waiting);
        bool done = true;
        while (Volatile.Read(ref _done) == 0)
        {
            int left = Parking.Left(start, ms);
            if (left == 0)
            {
                done = false;
                break;
            }
            fixed (int* p = &_done)
                Parking.Wait((long)p, 0, left);
        }
        Interlocked.Decrement(ref _waiting);
        if (worker)
            Pool.LeaveWait();
        return done;
    }

    public void Wait()
    {
        WaitDone(Parking.Infinite);
        ThrowAggregate();
    }

    public bool Wait(int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        if (!WaitDone(millisecondsTimeout))
            return false;
        ThrowAggregate();
        return true;
    }

    public bool Wait(TimeSpan timeout) { return Wait(Times.Ms(timeout, "timeout")); }

    public void Wait(CancellationToken cancellationToken)
    {
        Wait(Parking.Infinite, cancellationToken);
    }

    public bool Wait(int millisecondsTimeout, CancellationToken cancellationToken)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        cancellationToken.ThrowIfCancellationRequested();
        if (!cancellationToken.CanBeCanceled)
            return Wait(millisecondsTimeout);
        Signal s = new Signal(1);
        if (AddContinuation(s))
        {
            CancellationTokenRegistration r = cancellationToken.Register(Signal.SetIt, s);
            s.Wait(millisecondsTimeout);
            r.Dispose();
        }
        if (!IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        ThrowAggregate();
        return true;
    }

    // Wait and Result: the failure wrapped in an AggregateException
    internal void ThrowAggregate()
    {
        TaskStatus s = Status;
        if (s == TaskStatus.RanToCompletion)
            return;
        if (s == TaskStatus.Faulted)
            throw new AggregateException(_errors);
        throw new AggregateException(new TaskCanceledException(this));
    }

    // await and GetAwaiter().GetResult(): the first exception itself
    internal void ThrowDirect()
    {
        TaskStatus s = Status;
        if (s == TaskStatus.RanToCompletion)
            return;
        if (s == TaskStatus.Faulted)
            throw _errors[0];
        if (_cancellation != null)
            throw _cancellation;
        throw new TaskCanceledException(this);
    }

    internal void AddErrors(List<Exception> to)
    {
        if (Status == TaskStatus.Faulted)
            for (int i = 0; i < _errors.Count; i++)
                to.Add(_errors[i]);
        else if (Status == TaskStatus.Canceled)
            to.Add(new TaskCanceledException(this));
    }

    public static void WaitAll(params Task[] tasks)
    {
        WaitAll(tasks, Parking.Infinite);
    }

    public static void WaitAll(params System.ReadOnlySpan<Task> tasks)
    {
        WaitAll(Promises.Copy(tasks), Parking.Infinite);
    }

    public static bool WaitAll(Task[] tasks, int millisecondsTimeout)
    {
        Promises.Check(tasks);
        Parking.CheckTimeout(millisecondsTimeout);
        int start = ThreadRuntime.Ticks();
        for (int i = 0; i < tasks.Length; i++)
            if (!tasks[i].WaitDone(Parking.Left(start, millisecondsTimeout)))
                return false;
        List<Exception> errors = null;
        for (int i = 0; i < tasks.Length; i++)
            if (tasks[i].Status != TaskStatus.RanToCompletion)
            {
                if (errors == null)
                    errors = new List<Exception>();
                tasks[i].AddErrors(errors);
            }
        if (errors != null)
            throw new AggregateException(errors);
        return true;
    }

    /// <summary>The index of a task that is done.</summary>
    public static int WaitAny(params Task[] tasks)
    {
        return WaitAny(tasks, Parking.Infinite);
    }

    /// <summary>... -1: the time passed first.</summary>
    public static int WaitAny(Task[] tasks, int millisecondsTimeout)
    {
        Promises.Check(tasks);
        Parking.CheckTimeout(millisecondsTimeout);
        if (tasks.Length == 0)
            return -1;
        int at = FirstDone(tasks);
        if (at >= 0)
            return at;
        Task any = WhenAny(tasks);
        any.WaitDone(millisecondsTimeout);
        return FirstDone(tasks);
    }

    private static int FirstDone(Task[] tasks)
    {
        for (int i = 0; i < tasks.Length; i++)
            if (tasks[i].IsCompleted)
                return i;
        return -1;
    }

    // ----------------------------------------------------------- ready-made ones

    public static Task CompletedTask
    {
        get
        {
            Task t = Volatile.Read(ref s_completed);
            if (t == null)
            {
                t = new Task();
                t.SetRan();
                Volatile.Write(ref s_completed, t);
            }
            return t;
        }
    }

    public static Task<TResult> FromResult<TResult>(TResult result)
    {
        Task<TResult> t = new Task<TResult>();
        t.SetResult(result);
        return t;
    }

    public static Task FromException(Exception exception)
    {
        if (exception == null)
            throw new ArgumentNullException("exception");
        Task t = new Task();
        t.SetFaulted(exception);
        return t;
    }

    public static Task<TResult> FromException<TResult>(Exception exception)
    {
        if (exception == null)
            throw new ArgumentNullException("exception");
        Task<TResult> t = new Task<TResult>();
        t.SetFaulted(exception);
        return t;
    }

    public static Task FromCanceled(CancellationToken cancellationToken)
    {
        CheckCanceled(cancellationToken);
        Task t = new Task();
        t.Token = cancellationToken;
        t.SetCanceled(null);
        return t;
    }

    public static Task<TResult> FromCanceled<TResult>(CancellationToken cancellationToken)
    {
        CheckCanceled(cancellationToken);
        Task<TResult> t = new Task<TResult>();
        t.Token = cancellationToken;
        t.SetCanceled(null);
        return t;
    }

    private static void CheckCanceled(CancellationToken token)
    {
        if (!token.IsCancellationRequested)
            throw new ArgumentOutOfRangeException("cancellationToken");
    }

    public static Task Run(Action action)
    {
        return Run(action, default(CancellationToken));
    }

    public static Task Run(Action action, CancellationToken cancellationToken)
    {
        Task t = new Task(action, cancellationToken, TaskCreationOptions.DenyChildAttach);
        t.Schedule();
        return t;
    }

    public static Task<TResult> Run<TResult>(Func<TResult> function)
    {
        return Run(function, default(CancellationToken));
    }

    public static Task<TResult> Run<TResult>(Func<TResult> function, CancellationToken cancellationToken)
    {
        Task<TResult> t = new Task<TResult>(function, cancellationToken, TaskCreationOptions.DenyChildAttach);
        t.Schedule();
        return t;
    }

    public static Task Run(Func<Task> function)
    {
        return Run(function, default(CancellationToken));
    }

    public static Task Run(Func<Task> function, CancellationToken cancellationToken)
    {
        Task<Task> t = new Task<Task>(function, cancellationToken, TaskCreationOptions.DenyChildAttach);
        UnwrapPromise p = new UnwrapPromise(t, true);
        t.Schedule();
        return p;
    }

    public static Task<TResult> Run<TResult>(Func<Task<TResult>> function)
    {
        return Run(function, default(CancellationToken));
    }

    public static Task<TResult> Run<TResult>(Func<Task<TResult>> function, CancellationToken cancellationToken)
    {
        Task<Task<TResult>> t = new Task<Task<TResult>>(function, cancellationToken, TaskCreationOptions.DenyChildAttach);
        UnwrapPromise<TResult> p = new UnwrapPromise<TResult>(t, true);
        t.Schedule();
        return p;
    }

    public static Task Delay(int millisecondsDelay)
    {
        return Delay(millisecondsDelay, default(CancellationToken));
    }

    public static Task Delay(int millisecondsDelay, CancellationToken cancellationToken)
    {
        if (millisecondsDelay < -1)
            throw new ArgumentOutOfRangeException("millisecondsDelay");
        if (cancellationToken.IsCancellationRequested)
            return FromCanceled(cancellationToken);
        if (millisecondsDelay == 0)
            return CompletedTask;
        return new DelayPromise(millisecondsDelay, cancellationToken);
    }

    public static Task Delay(TimeSpan delay) { return Delay(Times.Ms(delay, "delay")); }
    public static Task Delay(TimeSpan delay, CancellationToken cancellationToken) { return Delay(Times.Ms(delay, "delay"), cancellationToken); }

    public static YieldAwaitable Yield()
    {
        return default(YieldAwaitable);
    }

    // ------------------------------------------------------------ await's side

    public TaskAwaiter GetAwaiter()
    {
        return new TaskAwaiter(this);
    }

    /// <summary>Magnos has no synchronization contexts: an await never comes
    /// back to one, with or without this.</summary>
    public ConfiguredTaskAwaitable ConfigureAwait(bool continueOnCapturedContext)
    {
        return new ConfiguredTaskAwaitable(this);
    }

    // ------------------------------------------------------------- continuations

    public Task ContinueWith(Action<Task> continuationAction)
    {
        return ContinueWith(continuationAction, default(CancellationToken), TaskContinuationOptions.None);
    }

    public Task ContinueWith(Action<Task> continuationAction, CancellationToken cancellationToken)
    {
        return ContinueWith(continuationAction, cancellationToken, TaskContinuationOptions.None);
    }

    public Task ContinueWith(Action<Task> continuationAction, TaskContinuationOptions continuationOptions)
    {
        return ContinueWith(continuationAction, default(CancellationToken), continuationOptions);
    }

    private Task ContinueWith(Action<Task> action, CancellationToken token, TaskContinuationOptions options)
    {
        if (action == null)
            throw new ArgumentNullException("continuationAction");
        ActionAfter t = new ActionAfter(this, action, token, options);
        ContinueOrRun(new StartContinuation(t, options));
        return t;
    }

    public Task<TResult> ContinueWith<TResult>(Func<Task, TResult> continuationFunction)
    {
        return ContinueWith(continuationFunction, default(CancellationToken), TaskContinuationOptions.None);
    }

    public Task<TResult> ContinueWith<TResult>(Func<Task, TResult> continuationFunction, CancellationToken cancellationToken)
    {
        return ContinueWith(continuationFunction, cancellationToken, TaskContinuationOptions.None);
    }

    public Task<TResult> ContinueWith<TResult>(Func<Task, TResult> continuationFunction, TaskContinuationOptions continuationOptions)
    {
        return ContinueWith(continuationFunction, default(CancellationToken), continuationOptions);
    }

    private Task<TResult> ContinueWith<TResult>(Func<Task, TResult> function, CancellationToken token, TaskContinuationOptions options)
    {
        if (function == null)
            throw new ArgumentNullException("continuationFunction");
        FuncAfter<TResult> t = new FuncAfter<TResult>(this, function, token, options);
        ContinueOrRun(new StartContinuation(t, options));
        return t;
    }

    // ------------------------------------------------------------ combinations

    public static Task WhenAll(params Task[] tasks)
    {
        Promises.Check(tasks);
        return new WhenAllPromise(Promises.Copy(tasks));
    }

    public static Task WhenAll(params System.ReadOnlySpan<Task> tasks)
    {
        return WhenAll(Promises.Copy(tasks));
    }

    public static Task WhenAll(IEnumerable<Task> tasks)
    {
        return WhenAll(Promises.Copy(tasks));
    }

    public static Task<TResult[]> WhenAll<TResult>(params Task<TResult>[] tasks)
    {
        Promises.Check(tasks);
        return new WhenAllPromise<TResult>(Promises.Copy(tasks));
    }

    public static Task<TResult[]> WhenAll<TResult>(params System.ReadOnlySpan<Task<TResult>> tasks)
    {
        return WhenAll(Promises.Copy(tasks));
    }

    public static Task<TResult[]> WhenAll<TResult>(IEnumerable<Task<TResult>> tasks)
    {
        return WhenAll(Promises.Copy(tasks));
    }

    public static Task<Task> WhenAny(params Task[] tasks)
    {
        Promises.Check(tasks);
        return new WhenAnyPromise<Task>(Promises.Copy(tasks));
    }

    public static Task<Task> WhenAny(params System.ReadOnlySpan<Task> tasks)
    {
        return WhenAny(Promises.Copy(tasks));
    }

    public static Task<Task> WhenAny(Task task1, Task task2)
    {
        Task[] both = new Task[2];
        both[0] = task1;
        both[1] = task2;
        return WhenAny(both);
    }

    public static Task<Task> WhenAny(IEnumerable<Task> tasks)
    {
        return WhenAny(Promises.Copy(tasks));
    }

    public static Task<Task<TResult>> WhenAny<TResult>(params Task<TResult>[] tasks)
    {
        Promises.Check(tasks);
        return new WhenAnyPromise<Task<TResult>>(Promises.Copy(tasks));
    }

    public static Task<Task<TResult>> WhenAny<TResult>(params System.ReadOnlySpan<Task<TResult>> tasks)
    {
        return WhenAny(Promises.Copy(tasks));
    }

    public static Task<Task<TResult>> WhenAny<TResult>(Task<TResult> task1, Task<TResult> task2)
    {
        Task<TResult>[] both = new Task<TResult>[2];
        both[0] = task1;
        both[1] = task2;
        return WhenAny(both);
    }

    public static Task<Task<TResult>> WhenAny<TResult>(IEnumerable<Task<TResult>> tasks)
    {
        return WhenAny(Promises.Copy(tasks));
    }
}

public class Task<TResult> : Task
{
    private TResult _result;
    private readonly Func<TResult> _function;
    private readonly Func<object, TResult> _functionWithState;

    internal Task() { }

    internal Task(object state, CancellationToken token, TaskCreationOptions options) : base(state, token, options) { }

    public Task(Func<TResult> function) : this(function, default(CancellationToken), TaskCreationOptions.None) { }

    public Task(Func<TResult> function, CancellationToken cancellationToken) : this(function, cancellationToken, TaskCreationOptions.None) { }

    public Task(Func<TResult> function, TaskCreationOptions creationOptions) : this(function, default(CancellationToken), creationOptions) { }

    public Task(Func<TResult> function, CancellationToken cancellationToken, TaskCreationOptions creationOptions)
        : base((object)null, cancellationToken, creationOptions)
    {
        if (function == null)
            throw new ArgumentNullException("function");
        _function = function;
    }

    public Task(Func<object, TResult> function, object state) : base(state, default(CancellationToken), TaskCreationOptions.None)
    {
        if (function == null)
            throw new ArgumentNullException("function");
        _functionWithState = function;
    }

    internal override void Invoke()
    {
        if (_function != null)
            _result = _function();
        else
            _result = _functionWithState(AsyncState);
    }

    // for a class whose Invoke makes the result itself
    internal void KeepResult(TResult result)
    {
        _result = result;
    }

    internal bool SetResult(TResult result)
    {
        if (!Claim())
            return false;
        _result = result;
        Finish(TaskStatus.RanToCompletion);
        return true;
    }

    internal TResult ResultUnchecked
    {
        get { return _result; }
    }

    public TResult Result
    {
        get
        {
            WaitDone(Parking.Infinite);
            ThrowAggregate();
            return _result;
        }
    }

    public new TaskAwaiter<TResult> GetAwaiter()
    {
        return new TaskAwaiter<TResult>(this);
    }

    public new ConfiguredTaskAwaitable<TResult> ConfigureAwait(bool continueOnCapturedContext)
    {
        return new ConfiguredTaskAwaitable<TResult>(this);
    }

    public Task ContinueWith(Action<Task<TResult>> continuationAction)
    {
        return After(continuationAction, default(CancellationToken), TaskContinuationOptions.None);
    }

    public Task ContinueWith(Action<Task<TResult>> continuationAction, CancellationToken cancellationToken)
    {
        return After(continuationAction, cancellationToken, TaskContinuationOptions.None);
    }

    public Task ContinueWith(Action<Task<TResult>> continuationAction, TaskContinuationOptions continuationOptions)
    {
        return After(continuationAction, default(CancellationToken), continuationOptions);
    }

    private Task After(Action<Task<TResult>> action, CancellationToken token, TaskContinuationOptions options)
    {
        if (action == null)
            throw new ArgumentNullException("continuationAction");
        ActionAfterResult<TResult> t = new ActionAfterResult<TResult>(this, action, token, options);
        ContinueOrRun(new StartContinuation(t, options));
        return t;
    }

    public Task<TNewResult> ContinueWith<TNewResult>(Func<Task<TResult>, TNewResult> continuationFunction)
    {
        return After(continuationFunction, default(CancellationToken), TaskContinuationOptions.None);
    }

    public Task<TNewResult> ContinueWith<TNewResult>(Func<Task<TResult>, TNewResult> continuationFunction, CancellationToken cancellationToken)
    {
        return After(continuationFunction, cancellationToken, TaskContinuationOptions.None);
    }

    public Task<TNewResult> ContinueWith<TNewResult>(Func<Task<TResult>, TNewResult> continuationFunction, TaskContinuationOptions continuationOptions)
    {
        return After(continuationFunction, default(CancellationToken), continuationOptions);
    }

    private Task<TNewResult> After<TNewResult>(Func<Task<TResult>, TNewResult> function, CancellationToken token, TaskContinuationOptions options)
    {
        if (function == null)
            throw new ArgumentNullException("continuationFunction");
        FuncAfterResult<TResult, TNewResult> t = new FuncAfterResult<TResult, TNewResult>(this, function, token, options);
        ContinueOrRun(new StartContinuation(t, options));
        return t;
    }
}
