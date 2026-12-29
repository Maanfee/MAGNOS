// System.Threading.Tasks.Parallel (C# roadmap 4.1): the caller and pool
// threads take the next index until there is none.

using System;
using System.Collections.Generic;
using System.Threading;

namespace M12.CoreLib.Threading.Tasks;

using M12.CoreLib.Threading.Exceptions;

public class ParallelOptions
{
    private int _most = -1;
    public CancellationToken CancellationToken { get; set; }

    public int MaxDegreeOfParallelism
    {
        get { return _most; }
        set
        {
            if (value == 0 || value < -1)
                throw new ArgumentOutOfRangeException("MaxDegreeOfParallelism");
            _most = value;
        }
    }
}

public struct ParallelLoopResult
{
    internal bool Done;
    internal long Lowest;
    public bool IsCompleted { get { return Done; } }
    public long? LowestBreakIteration { get { return Lowest < 0 ? null : (long?)Lowest; } }
}

public class ParallelLoopState
{
    internal readonly ParallelRun Run;
    internal long Index;
    internal ParallelLoopState(ParallelRun run) { Run = run; }
    public bool IsStopped { get { return Volatile.Read(ref Run.Stopped) != 0; } }
    public bool IsExceptional { get { return Volatile.Read(ref Run.Failed) != 0; } }
    public long? LowestBreakIteration { get { long l = Interlocked.Read(ref Run.Lowest); return l < 0 ? null : (long?)l; } }

    public bool ShouldExitCurrentIteration
    {
        get
        {
            long l = Interlocked.Read(ref Run.Lowest);
            return IsStopped || IsExceptional || (l >= 0 && l < Index);
        }
    }

    public void Stop()
    {
        if (Interlocked.Read(ref Run.Lowest) >= 0)
            throw new InvalidOperationException("Stop was called after Break was called.");
        Volatile.Write(ref Run.Stopped, 1);
    }

    public void Break()
    {
        if (IsStopped)
            throw new InvalidOperationException("Break was called after Stop was called.");
        while (true)
        {
            long l = Interlocked.Read(ref Run.Lowest);
            if ((l >= 0 && l <= Index) || Interlocked.CompareExchange(ref Run.Lowest, Index, l) == l)
                return;
        }
    }
}

internal sealed class ParallelRun
{
    internal long Next;
    internal long To;
    internal long Lowest = -1;
    internal int Stopped;
    internal int Failed;
    internal readonly List<Exception> Errors = new List<Exception>();
    internal CancellationToken Token;

    internal ParallelLoopResult Loop(long from, long to, System.Threading.Tasks.ParallelOptions o, Action<long, System.Threading.Tasks.ParallelLoopState> body)
    {
        ParallelOptions options = (ParallelOptions)(object)o;
        Next = from;
        To = to;
        int n = Environment.ProcessorCount;
        if (options != null)
        {
            Token = options.CancellationToken;
            if (options.MaxDegreeOfParallelism > 0)
                n = options.MaxDegreeOfParallelism;
        }
        Token.ThrowIfCancellationRequested();
        if (n > to - from)
            n = (int)(to - from);
        Action work = () => Work(body);
        Task[] helpers = new Task[n > 1 ? n - 1 : 0];
        for (int i = 0; i < helpers.Length; i++)
            helpers[i] = Task.Run(work);
        work();
        // one that has not begun finds nothing to do
        for (int i = 0; i < helpers.Length; i++)
            helpers[i].Wait();
        if (Errors.Count > 0)
            throw new AggregateException(Errors);
        ParallelLoopResult r;
        r.Lowest = Lowest;
        r.Done = Stopped == 0 && Lowest < 0;
        if (r.Done && Next < To)
            Token.ThrowIfCancellationRequested();
        return r;
    }

    private void Work(Action<long, System.Threading.Tasks.ParallelLoopState> body)
    {
        ParallelLoopState state = new ParallelLoopState(this);
        while (Volatile.Read(ref Stopped) == 0 && Volatile.Read(ref Failed) == 0 && !Token.IsCancellationRequested)
        {
            long i = Interlocked.Increment(ref Next) - 1;
            long lowest = Interlocked.Read(ref Lowest);
            if (i >= To || (lowest >= 0 && i > lowest))
                return;
            state.Index = i;
            try
            {
                body(i, (System.Threading.Tasks.ParallelLoopState)(object)state);
            }
            catch (Exception e)
            {
                lock (Errors)
                    Errors.Add(e);
                Volatile.Write(ref Failed, 1);
            }
        }
    }
}

public static class CorlibParallel
{
    private static void Need(object body, string name)
    {
        if (body == null)
            throw new ArgumentNullException(name);
    }

    private static ParallelLoopResult Go(long from, long to, System.Threading.Tasks.ParallelOptions options, Action<long, System.Threading.Tasks.ParallelLoopState> body)
    {
        if (to > from)
            return new ParallelRun().Loop(from, to, options, body);
        ParallelLoopResult r;
        r.Done = true;
        r.Lowest = -1;
        return r;
    }

    public static ParallelLoopResult For(int fromInclusive, int toExclusive, Action<int> body) { return For(fromInclusive, toExclusive, new System.Threading.Tasks.ParallelOptions(), body); }

    public static ParallelLoopResult For(int fromInclusive, int toExclusive, System.Threading.Tasks.ParallelOptions parallelOptions, Action<int> body)
    {
        Need(body, "body");
        Need(parallelOptions, "parallelOptions");
        return Go(fromInclusive, toExclusive, parallelOptions, (i, s) => body((int)i));
    }

    public static ParallelLoopResult For(long fromInclusive, long toExclusive, Action<long> body)
    {
        Need(body, "body");
        return Go(fromInclusive, toExclusive, null, (i, s) => body(i));
    }

    public static ParallelLoopResult For(int fromInclusive, int toExclusive, Action<int, System.Threading.Tasks.ParallelLoopState> body)
    {
        Need(body, "body");
        return Go(fromInclusive, toExclusive, null, (i, s) => body((int)i, s));
    }

    public static ParallelLoopResult ForEach<TSource>(IEnumerable<TSource> source, Action<TSource> body) { return ForEach(source, new System.Threading.Tasks.ParallelOptions(), body); }

    public static ParallelLoopResult ForEach<TSource>(IEnumerable<TSource> source, System.Threading.Tasks.ParallelOptions parallelOptions, Action<TSource> body)
    {
        Need(source, "source");
        Need(body, "body");
        Need(parallelOptions, "parallelOptions");
        List<TSource> all = new List<TSource>(source);
        return Go(0, all.Count, parallelOptions, (i, s) => body(all[(int)i]));
    }

    public static ParallelLoopResult ForEach<TSource>(IEnumerable<TSource> source, Action<TSource, System.Threading.Tasks.ParallelLoopState> body)
    {
        Need(source, "source");
        Need(body, "body");
        List<TSource> all = new List<TSource>(source);
        return Go(0, all.Count, null, (i, s) => body(all[(int)i], s));
    }

    /// <summary>All of them run, also after one failed.</summary>
    public static void Invoke(params Action[] actions)
    {
        Need(actions, "actions");
        for (int i = 0; i < actions.Length; i++)
            if (actions[i] == null)
                throw new ArgumentException("One of the actions was null.");
        List<Exception> errors = new List<Exception>();
        Go(0, actions.Length, null, (i, s) =>
        {
            try
            {
                actions[(int)i]();
            }
            catch (Exception e)
            {
                lock (errors)
                    errors.Add(e);
            }
        });
        if (errors.Count > 0)
            throw new AggregateException(errors);
    }
}
