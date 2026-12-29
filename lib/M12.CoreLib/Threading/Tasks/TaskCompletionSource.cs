// System.Threading.Tasks.TaskCompletionSource(<T>) for Magnos (C# roadmap 3.5).

using System;
using System.Collections.Generic;

namespace M12.CoreLib.Threading.Tasks;

using M12.CoreLib.Threading.Exceptions;

public class TaskCompletionSource<TResult>
{
    private readonly Task<TResult> _task = new Task<TResult>();

    public TaskCompletionSource() { }

    public TaskCompletionSource(object state)
    {
        _task.SetState(state);
    }

    public TaskCompletionSource(TaskCreationOptions creationOptions)
    {
        TaskCompletion.Check(creationOptions);
        _task.SetOptions(creationOptions);
    }

    public Task<TResult> Task
    {
        get { return _task; }
    }

    public bool TrySetResult(TResult result)
    {
        return _task.SetResult(result);
    }

    public void SetResult(TResult result)
    {
        TaskCompletion.Require(_task.SetResult(result));
    }

    public bool TrySetException(Exception exception)
    {
        if (exception == null)
            throw new ArgumentNullException("exception");
        return _task.SetFaulted(exception);
    }

    public bool TrySetException(IEnumerable<Exception> exceptions)
    {
        return _task.SetFaulted(TaskCompletion.Copy(exceptions));
    }

    public void SetException(Exception exception)
    {
        TaskCompletion.Require(TrySetException(exception));
    }

    public void SetException(IEnumerable<Exception> exceptions)
    {
        TaskCompletion.Require(TrySetException(exceptions));
    }

    public bool TrySetCanceled()
    {
        return _task.SetCanceled(null);
    }

    public bool TrySetCanceled(CancellationToken cancellationToken)
    {
        return _task.SetCanceled(new TaskCanceledException("A task was canceled.", cancellationToken));
    }

    public void SetCanceled()
    {
        TaskCompletion.Require(TrySetCanceled());
    }

    public void SetCanceled(CancellationToken cancellationToken)
    {
        TaskCompletion.Require(TrySetCanceled(cancellationToken));
    }
}

public class TaskCompletionSource
{
    private readonly Task _task = new Task();

    public TaskCompletionSource() { }

    public TaskCompletionSource(object state)
    {
        _task.SetState(state);
    }

    public TaskCompletionSource(TaskCreationOptions creationOptions)
    {
        TaskCompletion.Check(creationOptions);
        _task.SetOptions(creationOptions);
    }

    public Task Task
    {
        get { return _task; }
    }

    public bool TrySetResult()
    {
        return _task.SetRan();
    }

    public void SetResult()
    {
        TaskCompletion.Require(_task.SetRan());
    }

    public bool TrySetException(Exception exception)
    {
        if (exception == null)
            throw new ArgumentNullException("exception");
        return _task.SetFaulted(exception);
    }

    public bool TrySetException(IEnumerable<Exception> exceptions)
    {
        return _task.SetFaulted(TaskCompletion.Copy(exceptions));
    }

    public void SetException(Exception exception)
    {
        TaskCompletion.Require(TrySetException(exception));
    }

    public void SetException(IEnumerable<Exception> exceptions)
    {
        TaskCompletion.Require(TrySetException(exceptions));
    }

    public bool TrySetCanceled()
    {
        return _task.SetCanceled(null);
    }

    public bool TrySetCanceled(CancellationToken cancellationToken)
    {
        return _task.SetCanceled(new TaskCanceledException("A task was canceled.", cancellationToken));
    }

    public void SetCanceled()
    {
        TaskCompletion.Require(TrySetCanceled());
    }

    public void SetCanceled(CancellationToken cancellationToken)
    {
        TaskCompletion.Require(TrySetCanceled(cancellationToken));
    }
}

internal static class TaskCompletion
{
    internal static void Check(TaskCreationOptions options)
    {
        if ((options & ~(TaskCreationOptions.RunContinuationsAsynchronously | TaskCreationOptions.AttachedToParent)) != 0)
            throw new ArgumentOutOfRangeException("creationOptions");
        if ((options & TaskCreationOptions.AttachedToParent) != 0)
            throw new NotSupportedException("Magnos has no attached child tasks");
    }

    internal static void Require(bool set)
    {
        if (!set)
            throw new InvalidOperationException("An attempt was made to transition a task to a final state when it had already completed.");
    }

    internal static List<Exception> Copy(IEnumerable<Exception> from)
    {
        if (from == null)
            throw new ArgumentNullException("exceptions");
        List<Exception> l = new List<Exception>();
        foreach (Exception e in from)
        {
            if (e == null)
                throw new ArgumentException("The exceptions collection included at least one null element.");
            l.Add(e);
        }
        if (l.Count == 0)
            throw new ArgumentException("The exceptions collection was empty.");
        return l;
    }
}
