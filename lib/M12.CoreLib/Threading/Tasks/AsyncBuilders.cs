// async / await for Magnos (C# roadmap 3.6, docs/Threads.md): the types the C#
// compiler's state machines call (System.Runtime.CompilerServices). An async
// method is a struct (a class in an unoptimized build) with MoveNext; it runs
// in its caller until the first await that has to wait, and only then moves to
// the heap - into its own task, StateMachineTask. Not here, a compile error
// when used: synchronization and execution contexts (AsyncLocal). ValueTask and
// async iterators are in ValueTask.cs.

using System;
using System.Runtime.CompilerServices;

namespace M12.CoreLib.Threading.Compiler;

using M12.CoreLib.Threading.Exceptions;
using M12.CoreLib.Threading.Tasks;

/// <summary>The task of an async method that had to wait, with the method's
/// state machine inside.</summary>
internal sealed class StateMachineTask<TStateMachine> : Task where TStateMachine : IAsyncStateMachine
{
    internal TStateMachine Machine;
    internal Action Next;

    internal void MoveNext()
    {
        Machine.MoveNext();
    }
}

internal sealed class StateMachineTask<TStateMachine, TResult> : Task<TResult> where TStateMachine : IAsyncStateMachine
{
    internal TStateMachine Machine;
    internal Action Next;

    internal void MoveNext()
    {
        Machine.MoveNext();
    }
}

public struct AsyncTaskMethodBuilder
{
    private Task _task;
    internal bool Made { get { return _task != null; } }

    public static AsyncTaskMethodBuilder Create()
    {
        return default(AsyncTaskMethodBuilder);
    }

    public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
    {
        stateMachine.MoveNext();
    }

    public void SetStateMachine(IAsyncStateMachine stateMachine) { }

    // The machine's copy on the heap. The task goes into this builder first:
    // the builder is a field of the machine, so the copy has it too.
    private Action NextOf<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
    {
        StateMachineTask<TStateMachine> t = _task as StateMachineTask<TStateMachine>;
        if (t == null)
        {
            t = new StateMachineTask<TStateMachine>();
            t.Next = t.MoveNext;
            _task = t;
            t.Machine = stateMachine;
        }
        return t.Next;
    }

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
    {
        awaiter.OnCompleted(NextOf(ref stateMachine));
    }

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
    {
        awaiter.UnsafeOnCompleted(NextOf(ref stateMachine));
    }

    public Task Task
    {
        get
        {
            if (_task == null)
                _task = new Task();
            return _task;
        }
    }

    public void SetResult()
    {
        if (_task == null)
            _task = M12.CoreLib.Threading.Tasks.Task.CompletedTask;
        else
            TaskCompletion.Require(_task.SetRan());
    }

    public void SetException(Exception exception)
    {
        AsyncOutcome.Fail(Task, exception);
    }
}

public struct AsyncTaskMethodBuilder<TResult>
{
    private Task<TResult> _task;
    internal bool Made { get { return _task != null; } }

    public static AsyncTaskMethodBuilder<TResult> Create()
    {
        return default(AsyncTaskMethodBuilder<TResult>);
    }

    public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
    {
        stateMachine.MoveNext();
    }

    public void SetStateMachine(IAsyncStateMachine stateMachine) { }

    private Action NextOf<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
    {
        StateMachineTask<TStateMachine, TResult> t = _task as StateMachineTask<TStateMachine, TResult>;
        if (t == null)
        {
            t = new StateMachineTask<TStateMachine, TResult>();
            t.Next = t.MoveNext;
            _task = t;
            t.Machine = stateMachine;
        }
        return t.Next;
    }

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
    {
        awaiter.OnCompleted(NextOf(ref stateMachine));
    }

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
    {
        awaiter.UnsafeOnCompleted(NextOf(ref stateMachine));
    }

    public Task<TResult> Task
    {
        get
        {
            if (_task == null)
                _task = new Task<TResult>();
            return _task;
        }
    }

    public void SetResult(TResult result)
    {
        TaskCompletion.Require(Task.SetResult(result));
    }

    public void SetException(Exception exception)
    {
        AsyncOutcome.Fail(Task, exception);
    }
}

/// <summary>async void: nobody waits for it. An exception that leaves it ends
/// the program, as one in a pool thread does.</summary>
public struct AsyncVoidMethodBuilder
{
    private AsyncTaskMethodBuilder _inner;

    public static AsyncVoidMethodBuilder Create()
    {
        return default(AsyncVoidMethodBuilder);
    }

    public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine
    {
        stateMachine.MoveNext();
    }

    public void SetStateMachine(IAsyncStateMachine stateMachine) { }

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
    {
        _inner.AwaitOnCompleted(ref awaiter, ref stateMachine);
    }

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
        where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
    {
        _inner.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);
    }

    public void SetResult()
    {
        _inner.SetResult();
    }

    public void SetException(Exception exception)
    {
        Pool.Queue(new ThrowWork(exception));
    }
}

internal sealed class ThrowWork : WorkItem
{
    private readonly Exception _exception;

    internal ThrowWork(Exception exception)
    {
        _exception = exception;
    }

    internal override void Execute()
    {
        throw _exception;
    }
}

internal static class AsyncOutcome
{
    internal static void Fail(Task t, Exception e)
    {
        if (e == null)
            throw new ArgumentNullException("exception");
        OperationCanceledException canceled = e as OperationCanceledException;
        TaskCompletion.Require(canceled != null ? t.SetCanceled(canceled) : t.SetFaulted(e));
    }
}

// --------------------------------------------------------------------- awaiters

public readonly struct TaskAwaiter : ICriticalNotifyCompletion
{
    private readonly Task _task;

    internal TaskAwaiter(Task task)
    {
        _task = task;
    }

    public bool IsCompleted
    {
        get { return _task.IsCompleted; }
    }

    public void OnCompleted(Action continuation)
    {
        _task.OnCompleted(continuation);
    }

    public void UnsafeOnCompleted(Action continuation)
    {
        _task.OnCompleted(continuation);
    }

    public void GetResult()
    {
        _task.WaitDone(Parking.Infinite);
        _task.ThrowDirect();
    }
}

public readonly struct TaskAwaiter<TResult> : ICriticalNotifyCompletion
{
    private readonly Task<TResult> _task;

    internal TaskAwaiter(Task<TResult> task)
    {
        _task = task;
    }

    public bool IsCompleted
    {
        get { return _task.IsCompleted; }
    }

    public void OnCompleted(Action continuation)
    {
        _task.OnCompleted(continuation);
    }

    public void UnsafeOnCompleted(Action continuation)
    {
        _task.OnCompleted(continuation);
    }

    public TResult GetResult()
    {
        _task.WaitDone(Parking.Infinite);
        _task.ThrowDirect();
        return _task.ResultUnchecked;
    }
}

public readonly struct ConfiguredTaskAwaitable
{
    private readonly Task _task;

    internal ConfiguredTaskAwaitable(Task task)
    {
        _task = task;
    }

    public ConfiguredTaskAwaiter GetAwaiter()
    {
        return new ConfiguredTaskAwaiter(_task);
    }

    public readonly struct ConfiguredTaskAwaiter : ICriticalNotifyCompletion
    {
        private readonly Task _task;

        internal ConfiguredTaskAwaiter(Task task)
        {
            _task = task;
        }

        public bool IsCompleted
        {
            get { return _task.IsCompleted; }
        }

        public void OnCompleted(Action continuation)
        {
            _task.OnCompleted(continuation);
        }

        public void UnsafeOnCompleted(Action continuation)
        {
            _task.OnCompleted(continuation);
        }

        public void GetResult()
        {
            _task.WaitDone(Parking.Infinite);
            _task.ThrowDirect();
        }
    }
}

public readonly struct ConfiguredTaskAwaitable<TResult>
{
    private readonly Task<TResult> _task;

    internal ConfiguredTaskAwaitable(Task<TResult> task)
    {
        _task = task;
    }

    public ConfiguredTaskAwaiter GetAwaiter()
    {
        return new ConfiguredTaskAwaiter(_task);
    }

    public readonly struct ConfiguredTaskAwaiter : ICriticalNotifyCompletion
    {
        private readonly Task<TResult> _task;

        internal ConfiguredTaskAwaiter(Task<TResult> task)
        {
            _task = task;
        }

        public bool IsCompleted
        {
            get { return _task.IsCompleted; }
        }

        public void OnCompleted(Action continuation)
        {
            _task.OnCompleted(continuation);
        }

        public void UnsafeOnCompleted(Action continuation)
        {
            _task.OnCompleted(continuation);
        }

        public TResult GetResult()
        {
            _task.WaitDone(Parking.Infinite);
            _task.ThrowDirect();
            return _task.ResultUnchecked;
        }
    }
}

/// <summary>Task.Yield(): the method goes on in a pool thread.</summary>
public readonly struct YieldAwaitable
{
    public YieldAwaiter GetAwaiter()
    {
        return default(YieldAwaiter);
    }

    public readonly struct YieldAwaiter : ICriticalNotifyCompletion
    {
        public bool IsCompleted
        {
            get { return false; }
        }

        public void OnCompleted(Action continuation)
        {
            UnsafeOnCompleted(continuation);
        }

        public void UnsafeOnCompleted(Action continuation)
        {
            if (continuation == null)
                throw new ArgumentNullException("continuation");
            Pool.Queue(new ActionWork(continuation));
        }

        public void GetResult() { }
    }
}
