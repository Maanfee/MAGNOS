// ValueTask, `await foreach` and `await using` (C# roadmap 4.1).

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;

namespace M12.CoreLib.Bcl.Threading.Tasks.Sources
{
    public enum ValueTaskSourceStatus { Pending = 0, Succeeded = 1, Faulted = 2, Canceled = 3 }

    [Flags]
    public enum ValueTaskSourceOnCompletedFlags { None = 0, UseSchedulingContext = 1, FlowExecutionContext = 2 }

    public interface IValueTaskSource
    {
        System.Threading.Tasks.Sources.ValueTaskSourceStatus GetStatus(short token);
        void OnCompleted(Action<object> continuation, object state, short token, System.Threading.Tasks.Sources.ValueTaskSourceOnCompletedFlags flags);
        void GetResult(short token);
    }

    public interface IValueTaskSource<out TResult>
    {
        System.Threading.Tasks.Sources.ValueTaskSourceStatus GetStatus(short token);
        void OnCompleted(Action<object> continuation, object state, short token, System.Threading.Tasks.Sources.ValueTaskSourceOnCompletedFlags flags);
        TResult GetResult(short token);
    }

    /// <summary>What an async iterator's MoveNextAsync hands out, again and again.</summary>
    public struct ManualResetValueTaskSourceCore<TResult>
    {
        private Action<object> _then;
        private object _state;
        private TResult _result;
        private Exception _error;
        private int _done;                  // 0 not, 1 being set, 2 done
        private short _version;

        public bool RunContinuationsAsynchronously { get; set; }
        public short Version { get { return _version; } }

        public void Reset()
        {
            _version++;
            _then = null;
            _state = null;
            _result = default(TResult);
            _error = null;
            _done = 0;
        }

        private void Check(short token)
        {
            if (token != _version)
                throw new InvalidOperationException("Operation is not valid due to the current state of the object.");
        }

        public void SetResult(TResult result)
        {
            _result = result;
            Finish();
        }

        public void SetException(Exception error)
        {
            _error = error;
            Finish();
        }

        private void Finish()
        {
            if (_done != 0)
                throw new InvalidOperationException("Operation is not valid due to the current state of the object.");
            System.Threading.Volatile.Write(ref _done, 2);
            Action<object> then = System.Threading.Interlocked.CompareExchange(ref _then, SourceEnd.Closed, null);
            if (then != null)
                SourceEnd.Run(then, _state, RunContinuationsAsynchronously);
        }

        public System.Threading.Tasks.Sources.ValueTaskSourceStatus GetStatus(short token)
        {
            Check(token);
            return System.Threading.Volatile.Read(ref _done) != 2 ? System.Threading.Tasks.Sources.ValueTaskSourceStatus.Pending
                : _error == null ? System.Threading.Tasks.Sources.ValueTaskSourceStatus.Succeeded
                : _error is OperationCanceledException ? System.Threading.Tasks.Sources.ValueTaskSourceStatus.Canceled : System.Threading.Tasks.Sources.ValueTaskSourceStatus.Faulted;
        }

        public void OnCompleted(Action<object> continuation, object state, short token, System.Threading.Tasks.Sources.ValueTaskSourceOnCompletedFlags flags)
        {
            if (continuation == null)
                throw new ArgumentNullException("continuation");
            Check(token);
            _state = state;
            Action<object> was = System.Threading.Interlocked.CompareExchange(ref _then, continuation, null);
            if (was == null)
                return;
            if (was != SourceEnd.Closed)
                throw new InvalidOperationException("Operation is not valid due to the current state of the object.");
            SourceEnd.Run(continuation, state, true);
        }

        public TResult GetResult(short token)
        {
            Check(token);
            if (System.Threading.Volatile.Read(ref _done) != 2)
                throw new InvalidOperationException("Operation is not valid due to the current state of the object.");
            if (_error != null)
                throw _error;
            return _result;
        }
    }

    internal static class SourceEnd
    {
        internal static readonly Action<object> Closed = Nothing;
        private static void Nothing(object o) { }

        internal static void Run(Action<object> then, object state, bool apart)
        {
            if (apart)
                System.Threading.ThreadPool.QueueUserWorkItem(o => then(o), state);
            else
                then(state);
        }
    }
}

namespace M12.CoreLib.Threading.Tasks
{
    using M12.CoreLib.Threading.Compiler;
    using M12.CoreLib.Threading.Exceptions;

    /// <summary>A result that is there, or a task, or a source.</summary>
    public readonly struct ValueTask : IEquatable<ValueTask>
    {
        internal readonly object Obj;       // null: done
        internal readonly short Token;

        public ValueTask(Task task)
        {
            if (task == null)
                throw new ArgumentNullException("task");
            Obj = task;
            Token = 0;
        }

        public ValueTask(IValueTaskSource source, short token)
        {
            if (source == null)
                throw new ArgumentNullException("source");
            Obj = source;
            Token = token;
        }

        public static ValueTask CompletedTask { get { return default(ValueTask); } }
        public static ValueTask<TResult> FromResult<TResult>(TResult result) { return new ValueTask<TResult>(result); }
        public static ValueTask FromException(Exception exception) { return new ValueTask(Task.FromException(exception)); }
        public static ValueTask<TResult> FromException<TResult>(Exception exception) { return new ValueTask<TResult>(Task.FromException<TResult>(exception)); }
        public static ValueTask FromCanceled(CancellationToken cancellationToken) { return new ValueTask(Task.FromCanceled(cancellationToken)); }

        // 0 pending, 1 done, 2 failed, 3 canceled
        internal int State
        {
            get
            {
                if (Obj == null)
                    return 1;
                Task t = Obj as Task;
                if (t != null)
                    return !t.IsCompleted ? 0 : t.IsCanceled ? 3 : t.IsFaulted ? 2 : 1;
                return (int)((IValueTaskSource)Obj).GetStatus(Token);
            }
        }

        public bool IsCompleted { get { return State != 0; } }
        public bool IsCompletedSuccessfully { get { return State == 1; } }
        public bool IsFaulted { get { return State == 2; } }
        public bool IsCanceled { get { return State == 3; } }

        internal void End()
        {
            if (Obj == null)
                return;
            Task t = Obj as Task;
            if (t != null)
                t.GetAwaiter().GetResult();
            else
                ((IValueTaskSource)Obj).GetResult(Token);
        }

        internal void Then(Action continuation)
        {
            Task t = Obj as Task;
            if (t != null)
                t.OnCompleted(continuation);
            else if (Obj == null)
                Pool.Queue(new ActionWork(continuation));
            else
                ((IValueTaskSource)Obj).OnCompleted(ValueTaskEnd.Call, continuation, Token, ValueTaskSourceOnCompletedFlags.None);
        }

        public Task AsTask()
        {
            if (Obj == null)
                return Task.CompletedTask;
            Task t = Obj as Task;
            return t != null ? t : ValueTaskEnd.Wait(this);
        }

        public ValueTask Preserve() { return Obj == null ? this : new ValueTask(AsTask()); }
        public ValueTaskAwaiter GetAwaiter() { return new ValueTaskAwaiter(this); }
        public ConfiguredValueTaskAwaitable ConfigureAwait(bool continueOnCapturedContext) { return new ConfiguredValueTaskAwaitable(this); }
        public bool Equals(ValueTask other) { return Obj == other.Obj && Token == other.Token; }
        public override bool Equals(object obj) { return obj is ValueTask && Equals((ValueTask)obj); }
        public override int GetHashCode() { return Obj == null ? 0 : Obj.GetHashCode(); }
        public static bool operator ==(ValueTask left, ValueTask right) { return left.Equals(right); }
        public static bool operator !=(ValueTask left, ValueTask right) { return !left.Equals(right); }
    }

    public readonly struct ValueTask<TResult> : IEquatable<ValueTask<TResult>>
    {
        internal readonly object Obj;       // null: Value
        internal readonly TResult Value;
        internal readonly short Token;

        public ValueTask(TResult result)
        {
            Obj = null;
            Value = result;
            Token = 0;
        }

        public ValueTask(Task<TResult> task)
        {
            if (task == null)
                throw new ArgumentNullException("task");
            Obj = task;
            Value = default(TResult);
            Token = 0;
        }

        public ValueTask(IValueTaskSource<TResult> source, short token)
        {
            if (source == null)
                throw new ArgumentNullException("source");
            Obj = source;
            Value = default(TResult);
            Token = token;
        }

        internal int State
        {
            get
            {
                if (Obj == null)
                    return 1;
                Task<TResult> t = Obj as Task<TResult>;
                if (t != null)
                    return !t.IsCompleted ? 0 : t.IsCanceled ? 3 : t.IsFaulted ? 2 : 1;
                return (int)((IValueTaskSource<TResult>)Obj).GetStatus(Token);
            }
        }

        public bool IsCompleted { get { return State != 0; } }
        public bool IsCompletedSuccessfully { get { return State == 1; } }
        public bool IsFaulted { get { return State == 2; } }
        public bool IsCanceled { get { return State == 3; } }

        public TResult Result
        {
            get
            {
                if (Obj == null)
                    return Value;
                Task<TResult> t = Obj as Task<TResult>;
                return t != null ? t.GetAwaiter().GetResult() : ((IValueTaskSource<TResult>)Obj).GetResult(Token);
            }
        }

        internal void Then(Action continuation)
        {
            Task<TResult> t = Obj as Task<TResult>;
            if (t != null)
                t.OnCompleted(continuation);
            else if (Obj == null)
                Pool.Queue(new ActionWork(continuation));
            else
                ((IValueTaskSource<TResult>)Obj).OnCompleted(ValueTaskEnd.Call, continuation, Token, ValueTaskSourceOnCompletedFlags.None);
        }

        public Task<TResult> AsTask()
        {
            if (Obj == null)
                return Task.FromResult(Value);
            Task<TResult> t = Obj as Task<TResult>;
            return t != null ? t : ValueTaskEnd.Wait(this);
        }

        public ValueTask<TResult> Preserve() { return Obj == null ? this : new ValueTask<TResult>(AsTask()); }
        public ValueTaskAwaiter<TResult> GetAwaiter() { return new ValueTaskAwaiter<TResult>(this); }
        public ConfiguredValueTaskAwaitable<TResult> ConfigureAwait(bool continueOnCapturedContext) { return new ConfiguredValueTaskAwaitable<TResult>(this); }

        public bool Equals(ValueTask<TResult> other)
        {
            return Obj != null || other.Obj != null ? Obj == other.Obj && Token == other.Token : EqualityComparer<TResult>.Default.Equals(Value, other.Value);
        }

        public override bool Equals(object obj) { return obj is ValueTask<TResult> && Equals((ValueTask<TResult>)obj); }
        public override int GetHashCode() { return Obj != null ? Obj.GetHashCode() : Value == null ? 0 : Value.GetHashCode(); }
        public static bool operator ==(ValueTask<TResult> left, ValueTask<TResult> right) { return left.Equals(right); }
        public static bool operator !=(ValueTask<TResult> left, ValueTask<TResult> right) { return !left.Equals(right); }

        public override string ToString()
        {
            if (!IsCompletedSuccessfully)
                return "";
            TResult r = Result;
            return r == null ? "" : r.ToString();
        }
    }

    internal static class ValueTaskEnd
    {
        internal static readonly Action<object> Call = CallIt;
        private static void CallIt(object o) { ((Action)o)(); }

        // a source's outcome as a task
        internal static Task Wait(ValueTask v)
        {
            Task t = new Task();
            Action end = () =>
            {
                try
                {
                    v.End();
                    t.SetRan();
                }
                catch (Exception e)
                {
                    AsyncOutcome.Fail(t, e);
                }
            };
            if (v.IsCompleted)
                end();
            else
                v.Then(end);
            return t;
        }

        internal static Task<T> Wait<T>(ValueTask<T> v)
        {
            Task<T> t = new Task<T>();
            Action end = () =>
            {
                try
                {
                    t.SetResult(v.Result);
                }
                catch (Exception e)
                {
                    AsyncOutcome.Fail(t, e);
                }
            };
            if (v.IsCompleted)
                end();
            else
                v.Then(end);
            return t;
        }
    }

    public static class CorlibTaskAsyncEnumerableExtensions
    {
        public static ConfiguredAsyncDisposable ConfigureAwait(this System.IAsyncDisposable source, bool continueOnCapturedContext) { return new ConfiguredAsyncDisposable(source); }

        public static ConfiguredCancelableAsyncEnumerable<T> ConfigureAwait<T>(this System.Collections.Generic.IAsyncEnumerable<T> source, bool continueOnCapturedContext)
        {
            return new ConfiguredCancelableAsyncEnumerable<T>(source, default(CancellationToken));
        }

        public static ConfiguredCancelableAsyncEnumerable<T> WithCancellation<T>(this System.Collections.Generic.IAsyncEnumerable<T> source, CancellationToken cancellationToken)
        {
            return new ConfiguredCancelableAsyncEnumerable<T>(source, cancellationToken);
        }
    }
}

namespace M12.CoreLib.Bcl
{
    public interface IAsyncDisposable
    {
        System.Threading.Tasks.ValueTask DisposeAsync();
    }
}

namespace M12.CoreLib.Bcl.Collections.Generic
{
    public interface IAsyncEnumerable<out T>
    {
        System.Collections.Generic.IAsyncEnumerator<T> GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken));
    }

    public interface IAsyncEnumerator<out T> : System.IAsyncDisposable
    {
        System.Threading.Tasks.ValueTask<bool> MoveNextAsync();
        T Current { get; }
    }
}

namespace M12.CoreLib.Threading.Compiler
{
    using M12.CoreLib.Threading.Tasks;

    public readonly struct ValueTaskAwaiter : ICriticalNotifyCompletion
    {
        private readonly ValueTask _v;
        internal ValueTaskAwaiter(ValueTask v) { _v = v; }
        public bool IsCompleted { get { return _v.IsCompleted; } }
        public void GetResult() { _v.End(); }
        public void OnCompleted(Action continuation) { _v.Then(continuation); }
        public void UnsafeOnCompleted(Action continuation) { _v.Then(continuation); }
    }

    public readonly struct ValueTaskAwaiter<TResult> : ICriticalNotifyCompletion
    {
        private readonly ValueTask<TResult> _v;
        internal ValueTaskAwaiter(ValueTask<TResult> v) { _v = v; }
        public bool IsCompleted { get { return _v.IsCompleted; } }
        public TResult GetResult() { return _v.Result; }
        public void OnCompleted(Action continuation) { _v.Then(continuation); }
        public void UnsafeOnCompleted(Action continuation) { _v.Then(continuation); }
    }

    public readonly struct ConfiguredValueTaskAwaitable
    {
        private readonly ValueTask _v;
        internal ConfiguredValueTaskAwaitable(ValueTask v) { _v = v; }
        public ConfiguredValueTaskAwaiter GetAwaiter() { return new ConfiguredValueTaskAwaiter(_v); }

        public readonly struct ConfiguredValueTaskAwaiter : ICriticalNotifyCompletion
        {
            private readonly ValueTask _v;
            internal ConfiguredValueTaskAwaiter(ValueTask v) { _v = v; }
            public bool IsCompleted { get { return _v.IsCompleted; } }
            public void GetResult() { _v.End(); }
            public void OnCompleted(Action continuation) { _v.Then(continuation); }
            public void UnsafeOnCompleted(Action continuation) { _v.Then(continuation); }
        }
    }

    public readonly struct ConfiguredValueTaskAwaitable<TResult>
    {
        private readonly ValueTask<TResult> _v;
        internal ConfiguredValueTaskAwaitable(ValueTask<TResult> v) { _v = v; }
        public ConfiguredValueTaskAwaiter GetAwaiter() { return new ConfiguredValueTaskAwaiter(_v); }

        public readonly struct ConfiguredValueTaskAwaiter : ICriticalNotifyCompletion
        {
            private readonly ValueTask<TResult> _v;
            internal ConfiguredValueTaskAwaiter(ValueTask<TResult> v) { _v = v; }
            public bool IsCompleted { get { return _v.IsCompleted; } }
            public TResult GetResult() { return _v.Result; }
            public void OnCompleted(Action continuation) { _v.Then(continuation); }
            public void UnsafeOnCompleted(Action continuation) { _v.Then(continuation); }
        }
    }

    public readonly struct ConfiguredAsyncDisposable
    {
        private readonly System.IAsyncDisposable _d;
        internal ConfiguredAsyncDisposable(System.IAsyncDisposable d) { _d = d; }
        public ConfiguredValueTaskAwaitable DisposeAsync() { return new ConfiguredValueTaskAwaitable((ValueTask)(object)_d.DisposeAsync()); }
    }

    public readonly struct ConfiguredCancelableAsyncEnumerable<T>
    {
        private readonly System.Collections.Generic.IAsyncEnumerable<T> _e;
        private readonly CancellationToken _token;

        internal ConfiguredCancelableAsyncEnumerable(System.Collections.Generic.IAsyncEnumerable<T> e, CancellationToken token)
        {
            _e = e;
            _token = token;
        }

        public ConfiguredCancelableAsyncEnumerable<T> ConfigureAwait(bool continueOnCapturedContext) { return this; }
        public ConfiguredCancelableAsyncEnumerable<T> WithCancellation(CancellationToken cancellationToken) { return new ConfiguredCancelableAsyncEnumerable<T>(_e, cancellationToken); }
        public Enumerator GetAsyncEnumerator() { return new Enumerator(_e.GetAsyncEnumerator((System.Threading.CancellationToken)(object)_token)); }

        public readonly struct Enumerator
        {
            private readonly System.Collections.Generic.IAsyncEnumerator<T> _e;
            internal Enumerator(System.Collections.Generic.IAsyncEnumerator<T> e) { _e = e; }
            public ConfiguredValueTaskAwaitable<bool> MoveNextAsync() { return new ConfiguredValueTaskAwaitable<bool>((ValueTask<bool>)(object)_e.MoveNextAsync()); }
            public T Current { get { return _e.Current; } }
            public ConfiguredValueTaskAwaitable DisposeAsync() { return new ConfiguredValueTaskAwaitable((ValueTask)(object)_e.DisposeAsync()); }
        }
    }

    /// <summary>`async ValueTask`: no task when the method never waited.</summary>
    public struct AsyncValueTaskMethodBuilder
    {
        private AsyncTaskMethodBuilder _b;
        private bool _ran;

        public static AsyncValueTaskMethodBuilder Create() { return default(AsyncValueTaskMethodBuilder); }
        public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine { stateMachine.MoveNext(); }
        public void SetStateMachine(IAsyncStateMachine stateMachine) { }

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _b.AwaitOnCompleted(ref awaiter, ref stateMachine);
        }

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _b.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);
        }

        public ValueTask Task { get { return _ran ? default(ValueTask) : new ValueTask(_b.Task); } }

        public void SetResult()
        {
            if (_b.Made)
                _b.SetResult();
            else
                _ran = true;
        }

        public void SetException(Exception exception) { _b.SetException(exception); }
    }

    public struct AsyncValueTaskMethodBuilder<TResult>
    {
        private AsyncTaskMethodBuilder<TResult> _b;
        private bool _ran;
        private TResult _result;

        public static AsyncValueTaskMethodBuilder<TResult> Create() { return default(AsyncValueTaskMethodBuilder<TResult>); }
        public void Start<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine { stateMachine.MoveNext(); }
        public void SetStateMachine(IAsyncStateMachine stateMachine) { }

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _b.AwaitOnCompleted(ref awaiter, ref stateMachine);
        }

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _b.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);
        }

        public ValueTask<TResult> Task { get { return _ran ? new ValueTask<TResult>(_result) : new ValueTask<TResult>(_b.Task); } }

        public void SetResult(TResult result)
        {
            if (_b.Made)
                _b.SetResult(result);
            else
            {
                _result = result;
                _ran = true;
            }
        }

        public void SetException(Exception exception) { _b.SetException(exception); }
    }

    /// <summary>`async IAsyncEnumerable`: the iterator is an object already.</summary>
    public struct AsyncIteratorMethodBuilder
    {
        private AsyncTaskMethodBuilder _b;

        public static AsyncIteratorMethodBuilder Create() { return default(AsyncIteratorMethodBuilder); }
        public void MoveNext<TStateMachine>(ref TStateMachine stateMachine) where TStateMachine : IAsyncStateMachine { stateMachine.MoveNext(); }

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _b.AwaitOnCompleted(ref awaiter, ref stateMachine);
        }

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion where TStateMachine : IAsyncStateMachine
        {
            _b.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);
        }

        public void Complete() { }
    }
}
