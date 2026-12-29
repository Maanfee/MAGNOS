using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace M12.CompilerTests;

/// <summary>
/// ThreadingTest, the part with tasks:
///
///   46xx  3.5 Task, Task&lt;T&gt;, TaskCompletionSource, cancellation, Delay,
///         ContinueWith, WhenAll / WhenAny, ThreadPool
///   47xx  3.6 async / await: results, loops, nesting, exceptions, finally,
///         cancellation, generic and struct state, await in every position
/// </summary>
public static partial class ThreadingTest
{
    // which exception comes out: 1 InvalidOperationException, 2 an AggregateException of one of
    // those, 3 TaskCanceledException, 4 an AggregateException of that, 5 another
    // OperationCanceledException, 6 ArgumentNullException, 7 ArgumentOutOfRangeException,
    // 8 ArgumentException, 9 something else
    private static int Outcome(Action a)
    {
        try
        {
            a();
        }
        catch (AggregateException e)
        {
            if (e.InnerExceptions.Count == 1 && e.InnerExceptions[0] is TaskCanceledException)
                return 4;
            return e.InnerException is InvalidOperationException ? 2 : 9;
        }
        catch (TaskCanceledException) { return 3; }
        catch (OperationCanceledException) { return 5; }
        catch (InvalidOperationException) { return 1; }
        catch (ArgumentNullException) { return 6; }
        catch (ArgumentOutOfRangeException) { return 7; }
        catch (ArgumentException) { return 8; }
        catch (Exception) { return 9; }
        return 0;
    }

    private static int Fails(int x)
    {
        if (x > 0)
            throw new InvalidOperationException("failed");
        return x;
    }

    // --------------------------------------------------------- 46xx  3.5 Task

    private static void Tasks()
    {
        // creation, completion, result
        int ran = 0;
        Task t = new Task(() => ran = 1);
        Check(4601, t.Status == TaskStatus.Created && !t.IsCompleted);
        t.Start();
        t.Wait();
        Check(4602, ran == 1 && t.IsCompleted && t.IsCompletedSuccessfully && !t.IsFaulted && !t.IsCanceled && t.Status == TaskStatus.RanToCompletion && t.Exception == null);
        Task<int> ti = Task.Run(() => 6 * 7);
        Check(4603, 42, ti.Result);
        Check(4604, (1L << 40) + 1, Task.Run(() => (1L << 40) + 1).Result);
        Check(4605, Task.Run(() => 2.5).Result == 2.5 && CT.Text(Task.Run(() => 12.ToString()).Result) == CT.Text("12"));
        TtPair pair = Task.Run(() => new TtPair { A = 5, N = new TtNode(6), B = 7 }).Result;
        Check(4606, pair.A == 5 && pair.N.Id == 6 && pair.B == 7);
        var box = new TtBox();
        t = new Task((object o) => ((TtBox)o).Value = 9, box);
        t.Start();
        t.Wait();
        Check(4607, box.Value == 9 && t.AsyncState == box);
        Check(4608, t.Wait(0) && t.Id == t.Id && t.Id != ti.Id);
        Check(4609, Outcome(() => t.Start()), 1);
        Check(4610, Outcome(() => new Task((Action)null)), 6);
        t = new Task(() => ran = Thread.CurrentThread.ManagedThreadId);
        t.RunSynchronously();
        Check(4611, ran == Thread.CurrentThread.ManagedThreadId && t.IsCompletedSuccessfully);
        Check(4612, Task.CompletedTask.IsCompletedSuccessfully && Task.FromResult(8).Result == 8 && Task.CurrentId == null);

        // many at once, and tasks that wait for tasks - more than the pool's threads
        var all = new Task[200];
        long total = 0;
        for (int i = 0; i < all.Length; i++)
        {
            int me = i;
            all[i] = Task.Run(() => { Interlocked.Add(ref total, me); });
        }
        Task.WaitAll(all);
        Check(4613, 19900, (int)total);
        Check(4614, 1 << 9, Tree(9));

        // failure
        ti = Task.Run(() => Fails(1));
        Check(4621, Outcome(() => ti.Wait()), 2);
        Check(4622, Outcome(() => { int r = ti.Result; }), 2);
        Check(4623, Outcome(() => ti.GetAwaiter().GetResult()), 1);
        Check(4624, ti.IsFaulted && ti.IsCompleted && !ti.IsCompletedSuccessfully && ti.Status == TaskStatus.Faulted
            && ti.Exception.InnerExceptions.Count == 1 && CT.Text(ti.Exception.InnerException.Message) == CT.Text("failed"));
        Check(4625, CT.Text("One or more errors occurred. (failed)"), CT.Text(ti.Exception.Message));
        TtBox none = null;
        Check(4626, Task.Run(() => none.Value).ContinueWith(x => x.Exception.InnerException is NullReferenceException ? 1 : 0).Result, 1);
        Check(4627, Outcome(() => Task.FromException(new InvalidOperationException()).Wait()), 2);

        // the outcome by hand
        var tcs = new TaskCompletionSource<int>();
        Check(4631, tcs.Task.Status == TaskStatus.WaitingForActivation && !tcs.Task.Wait(5));
        StartThread(() => tcs.SetResult(31));
        Check(4632, 31, tcs.Task.Result);
        Check(4633, !tcs.TrySetResult(1) && Outcome(() => tcs.SetResult(1)) == 1 && Outcome(() => tcs.SetException(new Exception())) == 1);
        tcs = new TaskCompletionSource<int>();
        tcs.SetCanceled();
        Check(4634, tcs.Task.IsCanceled && Outcome(() => tcs.Task.Wait()) == 4 && Outcome(() => tcs.Task.GetAwaiter().GetResult()) == 3);
        var plain = new TaskCompletionSource();
        Check(4635, plain.TrySetException(new InvalidOperationException()) && plain.Task.IsFaulted && !plain.TrySetResult());

        Cancellations();
        Combinations();

        // ThreadPool
        var done = new TaskCompletionSource<object>();
        ThreadPool.QueueUserWorkItem(s => done.SetResult(s), box);
        Check(4691, done.Task.Result == box);
        Check(4692, Outcome(() => ThreadPool.QueueUserWorkItem(null)), 6);
        // work that blocks without a task's wait: the pool grows
        int entered = 0;
        var gate = new object();
        bool open = false;
        int many = System.Environment.ProcessorCount + 3;
        var blocked = new Task[many];
        for (int i = 0; i < many; i++)
            blocked[i] = Task.Run(() =>
            {
                lock (gate)
                {
                    entered++;
                    while (!open)
                        Monitor.Wait(gate);
                }
            });
        for (int i = 0; i < 20000 && Volatile.Read(ref entered) < many; i++)
            Thread.Sleep(1);
        Check(4693, many, entered);
        lock (gate)
        {
            open = true;
            Monitor.PulseAll(gate);
        }
        Task.WaitAll(blocked);
    }

    private static void Check(int id, long expected, long actual)
    {
        Check(id, expected == actual);
    }

    private static int Tree(int depth)
    {
        if (depth == 0)
            return 1;
        Task<int> left = Task.Run(() => Tree(depth - 1));
        int right = depth > 6 ? Tree(depth - 1) : Task.Run(() => Tree(depth - 1)).Result;
        return left.Result + right;
    }

    private static void Cancellations()
    {
        var cts = new CancellationTokenSource();
        CancellationToken token = cts.Token;
        int order = 0;
        token.Register(() => order = order * 10 + 1);
        CancellationTokenRegistration gone = token.Register(() => order = 999);
        token.Register(s => order = order * 10 + ((TtBox)s).Value, new TtBox { Value = 2 });
        Check(4641, !token.IsCancellationRequested && token.CanBeCanceled && !CancellationToken.None.CanBeCanceled && gone.Unregister() && !gone.Unregister());
        cts.Cancel();
        Check(4642, 21, order);                 // the last registered first
        cts.Cancel();
        Check(4643, order == 21 && token.IsCancellationRequested && cts.IsCancellationRequested);
        token.Register(() => order = 5);
        Check(4644, 5, order);                  // canceled already: at once
        Check(4645, Outcome(() => token.ThrowIfCancellationRequested()), 5);
        int ran = 0;
        Task t = Task.Run(() => ran = 1, token);
        Check(4646, Outcome(() => t.Wait()) == 4 && t.IsCanceled && ran == 0);

        // canceled while it runs: only the token's own exception counts as that
        cts = new CancellationTokenSource();
        CancellationToken second = cts.Token;
        int running = 0;
        t = Task.Run(() =>
        {
            Volatile.Write(ref running, 1);
            while (true)
            {
                second.ThrowIfCancellationRequested();
                Thread.Sleep(1);
            }
        }, second);
        while (Volatile.Read(ref running) == 0)
            Thread.Yield();
        cts.Cancel();
        Check(4647, Outcome(() => t.Wait()) == 4 && t.Status == TaskStatus.Canceled && t.Exception == null);
        t = Task.Run((Action)(() => throw new OperationCanceledException()));
        Check(4648, Outcome(() => t.Wait()) == 9 && t.IsFaulted);
        t = Task.Run((Func<Task>)(() => throw new OperationCanceledException()));
        Check(4659, Outcome(() => t.Wait()) == 4 && t.IsCanceled);      // (.NET: of a task of a task it does)

        // a task that waits to run is canceled without it
        cts = new CancellationTokenSource();
        var never = new TaskCompletionSource<int>();
        Task after = never.Task.ContinueWith(x => ran = 2, cts.Token);
        cts.Cancel();
        Check(4649, Outcome(() => after.Wait()) == 4 && ran == 0);
        never.SetResult(0);

        // waits with a token
        cts = new CancellationTokenSource();
        never = new TaskCompletionSource<int>();
        cts.CancelAfter(20);
        CancellationToken third = cts.Token;
        Check(4650, Outcome(() => never.Task.Wait(third)), 5);
        Check(4651, !never.Task.Wait(5, CancellationToken.None));

        // linked, by time, disposed
        var parent = new CancellationTokenSource();
        var other = new CancellationTokenSource();
        CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(parent.Token, other.Token);
        Check(4652, !linked.IsCancellationRequested);
        other.Cancel();
        Check(4653, linked.IsCancellationRequested && !parent.IsCancellationRequested);
        var timed = new CancellationTokenSource(10);
        for (int i = 0; i < 5000 && !timed.IsCancellationRequested; i++)
            Thread.Sleep(1);
        Check(4654, timed.IsCancellationRequested);
        timed.Dispose();
        int disposed = 0;
        try
        {
            timed.Cancel();
        }
        catch (ObjectDisposedException)
        {
            disposed = 1;
        }
        Check(4655, 1, disposed);
        // a callback that throws: the others run, then it comes out
        cts = new CancellationTokenSource();
        int calls = 0;
        cts.Token.Register(() => calls++);
        cts.Token.Register(() => Fails(1));
        cts.Token.Register(() => calls++);
        Check(4656, Outcome(() => cts.Cancel()) == 2 && calls == 2);
        Check(4657, new CancellationToken(true).IsCancellationRequested && !new CancellationToken(false).CanBeCanceled
            && token != second && token.Equals(token));
        // Dispose waits for a callback that runs in another thread
        cts = new CancellationTokenSource();
        int phase = 0;
        CancellationTokenRegistration slow = cts.Token.Register(() =>
        {
            Volatile.Write(ref phase, 1);
            Thread.Sleep(30);
            Volatile.Write(ref phase, 2);
        });
        Thread canceler = StartThread(() => cts.Cancel());
        while (Volatile.Read(ref phase) == 0)
            Thread.Yield();
        slow.Dispose();
        Check(4658, 2, Volatile.Read(ref phase));
        canceler.Join();

        // Delay
        int start = System.Environment.TickCount;
        Task.Delay(30).Wait();
        int took = System.Environment.TickCount - start;
        Check(4661, took >= 28 && took < 5000);             // (the host's clock has steps)
        cts = new CancellationTokenSource(20);
        CancellationToken fourth = cts.Token;
        Check(4662, Outcome(() => Task.Delay(-1, fourth).Wait()), 4);
        Check(4663, Task.Delay(0).IsCompletedSuccessfully && Task.Delay(1000, fourth).IsCanceled && Outcome(() => Task.Delay(-2)) == 7);
        // several timers, not in the order they end
        int ends = 0;
        var delays = new Task[4];
        int[] ms = { 60, 20, 80, 40 };
        for (int i = 0; i < 4; i++)
        {
            int me = i + 1;
            delays[i] = Task.Delay(ms[i]).ContinueWith(x => { lock (staticGate) ends = ends * 10 + me; });
        }
        Task.WaitAll(delays);
        Check(4664, ends > 1000 && ends % 10 != 2 && ends / 1000 != 3);     // 2413, or near it on a busy machine
    }

    private static void Combinations()
    {
        // ContinueWith
        Task<int> t = Task.Run(() => 5);
        Task<string> s = t.ContinueWith(x => (x.Result + 1).ToString());
        Check(4671, CT.Text("6"), CT.Text(s.Result));
        int ran = 0;
        t.ContinueWith(x => { ran = x.Result; }).Wait();
        ((Task)t).ContinueWith(x => { ran += x.IsCompletedSuccessfully ? 100 : 0; }, TaskContinuationOptions.ExecuteSynchronously).Wait();
        Check(4672, 105, ran);
        Task skipped = t.ContinueWith(x => ran = 0, TaskContinuationOptions.OnlyOnFaulted);
        Check(4673, Outcome(() => skipped.Wait()) == 4 && ran == 105);
        Task<int> bad = Task.Run(() => Fails(1));
        Check(4674, bad.ContinueWith(x => x.IsFaulted ? 3 : 4, TaskContinuationOptions.OnlyOnFaulted).Result, 3);
        Task chained = bad.ContinueWith(x => x.Result);     // its own failure: the result's AggregateException
        Check(4675, Outcome(() => chained.Wait()) == 9 && ((AggregateException)chained.Exception.InnerException).InnerException is InvalidOperationException);
        Check(4676, chained.Exception.Flatten().InnerException is InvalidOperationException);

        // WhenAll / WhenAny
        int[] r = Task.WhenAll(Task.Run(() => 1), Task.Delay(10).ContinueWith(x => 2), Task.FromResult(3)).Result;
        Check(4681, r.Length == 3 && r[0] == 1 && r[1] == 2 && r[2] == 3);
        Task both = Task.WhenAll(Task.Run(() => Fails(1)), Task.Run(() => Fails(2)), Task.CompletedTask);
        Check(4682, Outcome(() => both.Wait()) == 2 && both.Exception.InnerExceptions.Count == 2);
        var list = new List<Task<int>>();
        for (int i = 0; i < 20; i++)
        {
            int me = i;
            list.Add(Task.Run(() => me * me));
        }
        int sum = 0;
        foreach (int v in Task.WhenAll(list).Result)
            sum += v;
        Check(4683, 2470, sum);
        var slow = new TaskCompletionSource<int>();
        Task<Task<int>> any = Task.WhenAny(slow.Task, Task.Run(() => 9));
        Check(4684, any.Result.Result == 9);
        Check(4685, Task.WaitAny(slow.Task, Task.CompletedTask), 1);
        Check(4686, Task.WaitAny(new Task[] { slow.Task }, 10), -1);
        Check(4687, !Task.WaitAll(new Task[] { slow.Task, Task.CompletedTask }, 10));
        slow.SetResult(1);
        Check(4688, Task.WhenAll(new Task<int>[0]).Result.Length == 0 && Task.WhenAll().IsCompletedSuccessfully);
        Check(4689, Outcome(() => Task.WaitAll(Task.Run(() => Fails(1)), Task.FromResult(1))) == 2);

        var agg = new AggregateException(new InvalidOperationException("a"), new AggregateException(new ArgumentException("b")));
        int handled = 0;
        Check(4690, agg.InnerExceptions.Count == 2 && agg.Flatten().InnerExceptions.Count == 2
            && Outcome(() => agg.Handle(e => { handled++; return e is AggregateException; })) == 2 && handled == 2);
    }

    // --------------------------------------------------- 47xx  3.6 async / await

    private static async Task<int> DelayedAnswer()
    {
        await Task.Delay(100);
        return 42;
    }

    private static async Task<int> NoWait(int x)
    {
        await Task.CompletedTask;
        return x * 2;
    }

    private static async Task Nothing()
    {
        await Task.Yield();
    }

    private static async Task<int> Nested(int depth)
    {
        if (depth == 0)
        {
            await Task.Yield();
            return 1;
        }
        int a = await Nested(depth - 1);
        int b = await NoWait(depth);
        return a + b;
    }

    private static async Task<long> Loop(int n)
    {
        long sum = 0;
        double half = 0.5;
        var kept = new TtNode(n);
        TtPair pair = new TtPair { A = 3, N = new TtNode(4), B = 5 };
        for (int i = 0; i < n; i++)
        {
            string text = i.ToString();
            sum += await Task.Run(() => i);
            if (i % 10 == 0)
                await Task.Yield();
            half += 0.5;
            if (CT.Text(text) != CT.Text(i.ToString()) || kept.Id != n || pair.N.Id != 4)
                return -1;
            pair.A++;
        }
        return half == 0.5 + n * 0.5 && pair.A == 3 + n ? sum : -2;
    }

    private static int trace;

    private static void Trace(int digit)
    {
        trace = trace * 10 + digit;
    }

    private static async Task<int> Throws(bool late)
    {
        if (late)
            await Task.Delay(5);
        throw new InvalidOperationException("async");
    }

    private static async Task<int> Catches(bool late)
    {
        int r = 0;
        try
        {
            Trace(1);
            r = await Throws(late);
            Trace(9);
        }
        catch (InvalidOperationException e) when (CT.Text(e.Message) == CT.Text("async"))
        {
            Trace(2);
            await Task.Yield();                 // await in a catch
            Trace(3);
            r = 7;
        }
        finally
        {
            await Task.Yield();                 // and in a finally
            Trace(4);
        }
        return r;
    }

    private static async Task<int> ThroughFinally()
    {
        try
        {
            await Throws(true);
        }
        finally
        {
            Trace(5);
        }
        return 1;
    }

    private static async Task<T> Pass<T>(T value)
    {
        await Task.Yield();
        T copy = value;
        await Task.Yield();
        return copy;
    }

    private sealed class TtWorker
    {
        private int state;

        public async Task<TtWorker> Add(int n)
        {
            await Task.Yield();
            state += n;
            return this;
        }

        public int State
        {
            get { return state; }
        }
    }

    private static async Task CancelMe(CancellationToken token)
    {
        while (true)
            await Task.Delay(10, token);
    }

    private static async Task<int> CancelCaught(CancellationToken token)
    {
        try
        {
            await CancelMe(token);
        }
        catch (OperationCanceledException)
        {
            return token.IsCancellationRequested ? 5 : 6;
        }
        return 0;
    }

    private static int fired;

    private static async void FireAndForget(TaskCompletionSource<int> done)
    {
        await Task.Delay(5);
        fired++;
        done.SetResult(fired);
    }

    // an awaitable of one's own
    private sealed class TtAwaitable
    {
        public int Value;

        public TtAwaiter GetAwaiter()
        {
            return new TtAwaiter { Owner = this };
        }
    }

    private struct TtAwaiter : System.Runtime.CompilerServices.INotifyCompletion
    {
        public TtAwaitable Owner;

        public bool IsCompleted
        {
            get { return false; }
        }

        public void OnCompleted(Action continuation)
        {
            TtAwaitable o = Owner;
            StartThread(() =>
            {
                o.Value *= 2;
                continuation();
            });
        }

        public int GetResult()
        {
            return Owner.Value;
        }
    }

    private static async Task<int> AwaitOwn()
    {
        return await new TtAwaitable { Value = 21 } + await new TtAwaitable { Value = 50 };
    }

    private static async Task<int> ManyLocals(int a, long b, string c, object d)
    {
        int e = await NoWait(a);
        long f = b + await NoWait(e);
        string g = c + (await Pass(c));
        int[] h = { e, (int)f, await NoWait(3) };
        using (var r = new CancellationTokenSource())
        {
            await Task.Yield();
            h[0] += r.IsCancellationRequested ? 1000 : 1;
        }
        return h[0] + h[1] + h[2] + (d is TtNode ? ((TtNode)d).Id : 0) + g.Length;
    }

    private static async Task<int> Chain(int n)
    {
        return n == 0 ? 0 : 1 + await Chain(n - 1).ConfigureAwait(false);
    }

    private static async Task<int> Awaits(int n)
    {
        int sum = 0;
        for (int i = 0; i < n; i++)
            sum += await Task.FromResult(i & 1);
        return sum;
    }

    private static void Asyncs()
    {
        int start = System.Environment.TickCount;
        Task<int> t = DelayedAnswer();
        Check(4701, !t.IsCompleted);
        Check(4702, 42, t.Result);
        Check(4703, System.Environment.TickCount - start >= 90);
        Check(4704, NoWait(4).IsCompletedSuccessfully && NoWait(4).Result == 8);
        Task plain = Nothing();
        plain.Wait();
        Check(4705, plain.IsCompletedSuccessfully);
        Check(4706, 1 + 2 * 55, Nested(10).Result);
        Check(4707, 4950, (int)Loop(100).Result);

        // exceptions
        trace = 0;
        Check(4711, Catches(true).Result == 7 && trace == 1234);
        trace = 0;
        Check(4712, Catches(false).Result == 7 && trace == 1234);
        trace = 0;
        Task<int> f = ThroughFinally();
        Check(4713, Outcome(() => f.Wait()) == 2 && trace == 5 && f.IsFaulted);
        Check(4714, Outcome(() => Throws(true).GetAwaiter().GetResult()), 1);
        Check(4715, Outcome(() => Throws(false).GetAwaiter().GetResult()), 1);       // not thrown by the call

        // generic methods, value types, instances
        Check(4721, Pass(5).Result == 5 && Pass(1L << 41).Result == 1L << 41 && Pass(0.25).Result == 0.25 && CT.Text(Pass("abc").Result) == CT.Text("abc"));
        TtPair p = Pass(new TtPair { A = 1L << 33, N = new TtNode(2), B = 3 }).Result;
        Check(4722, p.A == 1L << 33 && p.N.Id == 2 && p.B == 3);
        Check(4723, new TtWorker().Add(3).Result.Add(4).Result.State, 7);
        Check(4724, AwaitOwn().Result, 142);
        Check(4725, ManyLocals(2, 1000, "xyz", new TtNode(100000)).Result, 4 + 1 + 1008 + 6 + 100000 + 6);

        // cancellation
        var cts = new CancellationTokenSource();
        Task c = CancelMe(cts.Token);
        Task<int> caught = CancelCaught(cts.Token);
        Check(4731, !c.Wait(25));
        cts.Cancel();
        Check(4732, Outcome(() => c.Wait()) == 4 && c.IsCanceled && caught.Result == 5);
        Check(4733, Outcome(() => c.GetAwaiter().GetResult()), 3);

        // async lambdas, Task.Run of them, async void
        int n = 0;
        Func<int, Task<int>> twice = async x => { await Task.Yield(); n++; return x * 2; };
        Check(4741, twice(21).Result == 42 && n == 1);
        Check(4742, Task.Run(async () => { await Task.Delay(1); return 11; }).Result, 11);
        Task run = Task.Run(async () => { await Task.Yield(); Fails(1); });
        Check(4743, Outcome(() => run.Wait()), 2);
        var done = new TaskCompletionSource<int>();
        fired = 0;
        FireAndForget(done);
        Check(4744, done.Task.Result == 1 && fired == 1);

        // long chains, many awaits, many methods at once
        Check(4751, Chain(500).Result, 500);
        Check(4752, Awaits(10000).Result, 5000);
        var many = new Task<int>[300];
        for (int i = 0; i < many.Length; i++)
            many[i] = Nested(i % 5);
        long sum = 0;
        foreach (int v in Task.WhenAll(many).Result)
            sum += v;
        Check(4753, sum == 60 * (1 + 3 + 7 + 13 + 21));
        // a chain of continuations that ends all at once does not eat the stack
        var first = new TaskCompletionSource<int>();
        Task<int> last = first.Task;
        for (int i = 0; i < 3000; i++)
            last = AddOne(last);
        first.SetResult(0);
        Check(4754, 3000, last.Result);
        // methods that wait in an await hold no thread: more of them than the
        // pool may have threads, and other work still runs
        var gate = new TaskCompletionSource<int>();
        var waiting = new Task<int>[400];
        for (int i = 0; i < waiting.Length; i++)
            waiting[i] = AddOne(gate.Task);
        Check(4755, Task.Run(() => 1).Wait(10000) && !waiting[399].IsCompleted);
        gate.SetResult(1);
        int total = 0;
        foreach (int v in Task.WhenAll(waiting).Result)
            total += v;
        Check(4756, 800, total);
    }

    private static async Task<int> AddOne(Task<int> before)
    {
        return await before + 1;
    }
}
