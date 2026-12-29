using System;
using System.Threading;

namespace M12.CompilerTests;

/// <summary>
/// ThreadingTest, the part with more than one thread:
///
///   43xx  3.1 Thread: start, argument, Join, state, identity, exceptions
///   44xx  3.2 lock / Monitor: exclusion, recursion, release on a throw,
///         ownership, TryEnter, Wait / Pulse / PulseAll
///   45xx  3.3 [ThreadStatic], ThreadLocal&lt;T&gt;; static constructors with
///         several threads
/// </summary>
public static partial class ThreadingTest
{
    private sealed class TtBox
    {
        public int Value;
        public object Other;
        public volatile bool Go;
    }

    private static Thread StartThread(ThreadStart body)
    {
        var t = new Thread(body);
        t.Start();
        return t;
    }

    // ------------------------------------------------------- 43xx  3.1 Thread

    private static void StaticBody()
    {
        Interlocked.Add(ref shared, 100);
    }

    private static void WithArgument(object o)
    {
        ((TtBox)o).Value = 77;
    }

    private static int Deep(int n)
    {
        if (n == 0)
            return 0;
        long a = n, b = a * 3;              // some stack
        return Deep(n - 1) + (int)(b - a * 2 - n) + 1;
    }

    private static void Threads()
    {
        shared = 0;
        Thread t = StartThread(StaticBody);
        t.Join();
        Check(4301, 100, shared);

        // a closure, an instance, a lambda's captured local written by the thread
        int local = 5;
        t = StartThread(() => local = local * 2 + 1);
        t.Join();
        Check(4302, 11, local);

        var box = new TtBox();
        t = new Thread(WithArgument);
        t.Start(box);
        t.Join();
        Check(4303, 77, box.Value);
        t = new Thread((object o) => box.Other = o);
        t.Start(new int[] { 4, 5 });
        t.Join();
        Check(4304, ((int[])box.Other)[1] == 5);

        // several at once, each with its own locals and floating point state
        const int Count = 8;
        var all = new Thread[Count];
        var sums = new double[Count];
        for (int i = 0; i < Count; i++)
        {
            int me = i;
            all[i] = StartThread(() =>
            {
                double s = 0;
                for (int k = 1; k <= 20000; k++)
                    s += me + k * 0.5;
                sums[me] = s;
            });
        }
        bool right = true;
        for (int i = 0; i < Count; i++)
        {
            all[i].Join();
            right &= sums[i] == 20000.0 * i + 0.5 * 20000.0 * 20001.0 / 2;
        }
        Check(4305, right);

        // identity
        int main = Thread.CurrentThread.ManagedThreadId;
        Check(4306, main == Environment() && Thread.CurrentThread == Thread.CurrentThread);
        Thread inside = null;
        int insideId = 0;
        t = new Thread(() =>
        {
            inside = Thread.CurrentThread;
            insideId = Thread.CurrentThread.ManagedThreadId;
        });
        t.Name = "worker";
        Check(4307, !t.IsAlive && t.ThreadState == ThreadState.Unstarted && !t.IsBackground);
        t.Start();
        t.Join();
        Check(4308, inside == t && insideId == t.ManagedThreadId && insideId != main && insideId > 0);
        Check(4309, !t.IsAlive && t.ThreadState == ThreadState.Stopped && CT.Text(t.Name) == CT.Text("worker"));

        // alive, waiting, Join with a limit
        box.Go = false;
        var gate = new object();
        t = StartThread(() =>
        {
            lock (gate)
            {
                while (!box.Go)
                    Monitor.Wait(gate);
            }
        });
        Check(4310, t.IsAlive && !t.Join(0) && !t.Join(20) && t.IsAlive);
        int tries = 0;
        while ((t.ThreadState & ThreadState.WaitSleepJoin) == 0 && tries < 2000)
        {
            Thread.Sleep(1);
            tries++;
        }
        Check(4311, t.ThreadState == ThreadState.WaitSleepJoin);
        lock (gate)
        {
            box.Go = true;
            Monitor.Pulse(gate);
        }
        Check(4312, t.Join(10000) && !t.IsAlive && t.Join(0));
        t.Join();                               // again: at once

        // background
        t = new Thread(StaticBody);
        t.IsBackground = true;
        Check(4313, t.IsBackground && t.ThreadState == (ThreadState.Background | ThreadState.Unstarted));
        t.Start();
        t.Join();
        Check(4314, ThrownBy(() => { bool b = t.IsBackground; }), 1);

        // what is not allowed
        Check(4315, ThrownBy(() => t.Start()), 1);
        Check(4316, ThrownBy(() => new Thread(StaticBody).Join()), 1);
        Check(4317, ThrownBy(() => new Thread((ThreadStart)null)), 2);
        Check(4318, ThrownBy(() => new Thread(StaticBody).Start(box)), 3);
        Check(4319, ThrownBy(() => new Thread(StaticBody, -1)), 4);
        Check(4320, ThrownBy(() => Thread.Sleep(-2)), 4);

        // an exception is the thread's own
        int caught = 0;
        t = StartThread(() =>
        {
            try
            {
                try
                {
                    throw new InvalidOperationException("inner");
                }
                finally
                {
                    caught += 1;
                }
            }
            catch (InvalidOperationException e)
            {
                caught += CT.Text(e.Message) == CT.Text("inner") ? 10 : 0;
            }
        });
        try
        {
            t.Join();
            TtBox none = null;
            none.Value = 1;
        }
        catch (NullReferenceException)
        {
            caught += 100;
        }
        Check(4321, 111, caught);

        // threads that throw and catch at the same time, hardware faults too
        int good = 0;
        for (int i = 0; i < Count; i++)
        {
            int me = i;
            all[i] = StartThread(() =>
            {
                int sum = 0;
                int zero = me - me;
                for (int k = 0; k < 200; k++)
                {
                    try
                    {
                        if ((k & 1) == 0)
                            sum += me / zero;
                        else
                            throw new ArgumentException("x");
                    }
                    catch (DivideByZeroException)
                    {
                        sum += 1;
                    }
                    catch (ArgumentException)
                    {
                        sum += 1000;
                    }
                }
                if (sum == 100100)
                    Interlocked.Increment(ref good);
            });
        }
        for (int i = 0; i < Count; i++)
            all[i].Join();
        Check(4322, Count, good);

        // a thread starts a thread
        int chain = 0;
        t = StartThread(() =>
        {
            Thread u = StartThread(() =>
            {
                Thread v = StartThread(() => chain = 1);
                v.Join();
                chain = chain * 10 + 2;
            });
            u.Join();
            chain = chain * 10 + 3;
        });
        t.Join();
        Check(4323, 123, chain);

        // the stack it asked for
        int depth = 0;
        t = new Thread(() => depth = Deep(20000), 8 * 1024 * 1024);
        t.Start();
        t.Join();
        Check(4324, 20000, depth);

        // many, one after another
        shared = 0;
        for (int i = 0; i < 100; i++)
            StartThread(() => shared++).Join();
        Check(4325, 100, shared);

        Thread.Sleep(0);
        Thread.Yield();
        Thread.SpinWait(10);
    }

    private static int Environment()
    {
        return Thread.CurrentThread.ManagedThreadId;
    }

    // which exception: 1 ThreadStateException, 2 ArgumentNullException, 3 InvalidOperationException,
    // 4 ArgumentOutOfRangeException, 5 SynchronizationLockException, 6 ArgumentException, 7 ObjectDisposedException
    private static int ThrownBy(Action a)
    {
        try
        {
            a();
        }
        catch (ThreadStateException) { return 1; }
        catch (ArgumentNullException) { return 2; }
        catch (ObjectDisposedException) { return 7; }
        catch (InvalidOperationException) { return 3; }
        catch (ArgumentOutOfRangeException) { return 4; }
        catch (SynchronizationLockException) { return 5; }
        catch (ArgumentException) { return 6; }
        return 0;
    }

    // ------------------------------------------------------ 44xx  3.2 Monitor

    private static readonly object staticGate = new object();
    private static long counter;
    private static int turns;

    private sealed class TtAccount
    {
        public int Balance;

        public void Add(int n)
        {
            lock (this)
            {
                int b = Balance;
                Thread.SpinWait(3);
                Balance = b + n;
            }
        }
    }

    // a bounded queue: the classic use of Wait / Pulse
    private sealed class TtQueue
    {
        private readonly int[] items = new int[4];
        private int count, head;
        private readonly object gate = new object();

        public void Put(int v)
        {
            lock (gate)
            {
                while (count == items.Length)
                    Monitor.Wait(gate);
                items[(head + count) % items.Length] = v;
                count++;
                Monitor.PulseAll(gate);
            }
        }

        public int Take()
        {
            lock (gate)
            {
                while (count == 0)
                    Monitor.Wait(gate);
                int v = items[head];
                head = (head + 1) % items.Length;
                count--;
                Monitor.PulseAll(gate);
                return v;
            }
        }
    }

    private static int ReturnInside(object o)
    {
        lock (o)
        {
            lock (o)
                return Monitor.IsEntered(o) ? 8 : 0;
        }
    }

    private static void Monitors()
    {
        const int Count = 8, Rounds = 2000;
        var all = new Thread[Count];
        counter = 0;
        for (int i = 0; i < Count; i++)
            all[i] = StartThread(() =>
            {
                for (int k = 0; k < Rounds; k++)
                    lock (staticGate)
                    {
                        long c = counter;
                        counter = c + 1;
                    }
            });
        for (int i = 0; i < Count; i++)
            all[i].Join();
        Check(4401, Count * Rounds, (int)counter);

        var acc = new TtAccount();
        for (int i = 0; i < Count; i++)
        {
            int me = i + 1;
            all[i] = StartThread(() =>
            {
                for (int k = 0; k < 500; k++)
                    acc.Add(me);
            });
        }
        for (int i = 0; i < Count; i++)
            all[i].Join();
        Check(4402, 500 * 36, acc.Balance);

        // recursion: as many exits as enters
        var g = new object();
        Check(4403, !Monitor.IsEntered(g));
        Monitor.Enter(g);
        Monitor.Enter(g);
        Check(4404, Monitor.TryEnter(g) && Monitor.IsEntered(g));
        Monitor.Exit(g);
        Monitor.Exit(g);
        Check(4405, Monitor.IsEntered(g) && !OtherCanEnter(g, 0) && !OtherCanEnter(g, 10));
        Monitor.Exit(g);
        Check(4406, !Monitor.IsEntered(g) && OtherCanEnter(g, 0));
        Check(4407, ReturnInside(g) == 8 && OtherCanEnter(g, 0));

        // a throw lets it go
        int thrown = 0;
        try
        {
            lock (g)
            {
                lock (g)
                    throw new InvalidOperationException();
            }
        }
        catch (InvalidOperationException)
        {
            thrown = 1;
        }
        Check(4408, thrown == 1 && !Monitor.IsEntered(g) && OtherCanEnter(g, 0));

        // ownership, null, an already-true flag
        Check(4409, ThrownBy(() => Monitor.Exit(g)), 5);
        Check(4410, ThrownBy(() => Monitor.Exit(new object())), 5);
        Check(4411, ThrownBy(() => Monitor.Pulse(g)), 5);
        Check(4412, ThrownBy(() => Monitor.Wait(g, 0)), 5);
        Check(4413, ThrownBy(() => Monitor.Enter(null)), 2);
        Check(4414, ThrownBy(() => { object n = null; lock (n) { } }), 2);
        Check(4415, ThrownBy(() => { bool taken = true; Monitor.Enter(g, ref taken); }), 6);
        Check(4416, ThrownBy(() => Monitor.TryEnter(g, -2)), 4);
        lock (g)
            Check(4417, ExitElsewhere(g), 5);

        // TryEnter with a limit: taken as soon as it is free
        bool got = false;
        Monitor.Enter(g);
        Thread t = StartThread(() =>
        {
            bool taken = false;
            Monitor.TryEnter(g, 10000, ref taken);
            got = taken && Monitor.IsEntered(g);
            if (taken)
                Monitor.Exit(g);
        });
        Thread.Sleep(10);
        Monitor.Exit(g);
        t.Join();
        Check(4418, got);

        // every kind of object: an array, a string, a box, a Type, a delegate
        object[] kinds = { new int[3], "a string", 42, typeof(TtBox), new Action(StaticBody), new TtNode[0], new TtBox() };
        int locked = 0;
        for (int i = 0; i < kinds.Length; i++)
        {
            object k = kinds[i];
            lock (k)
            {
                if (Monitor.IsEntered(k) && !OtherCanEnter(k, 0))
                    locked++;
            }
            if (OtherCanEnter(k, 0))
                locked += 10;
        }
        Check(4419, 77, locked);
        lock (typeof(TtBox))
            Check(4420, Monitor.IsEntered(typeof(TtBox)) && !Monitor.IsEntered(typeof(TtNode)));

        // Wait / Pulse: nobody is lost, in both directions
        var q = new TtQueue();
        long sum = 0;
        for (int i = 0; i < 3; i++)
            all[i] = StartThread(() =>
            {
                for (int k = 1; k <= 300; k++)
                    q.Put(k);
            });
        for (int i = 3; i < 6; i++)
            all[i] = StartThread(() =>
            {
                long s = 0;
                for (int k = 0; k < 300; k++)
                    s += q.Take();
                Interlocked.Add(ref sum, s);
            });
        for (int i = 0; i < 6; i++)
            all[i].Join();
        Check(4421, 3 * 45150, (int)sum);

        // a wait's limit; it holds the lock again after it, as deep as before
        lock (g)
            lock (g)
            {
                Check(4422, !Monitor.Wait(g, 20) && Monitor.IsEntered(g) && !OtherCanEnter(g, 0));
                Monitor.Exit(g);
                Check(4423, Monitor.IsEntered(g));
                Monitor.Enter(g);
            }
        Check(4424, !Monitor.IsEntered(g) && OtherCanEnter(g, 0));

        // Pulse wakes one waiter - the first -, PulseAll all of them
        turns = 0;
        int ready = 0;
        var woken = new int[4];
        for (int i = 0; i < 4; i++)
        {
            int me = i;
            all[i] = StartThread(() =>
            {
                lock (g)
                {
                    ready++;
                    Monitor.Wait(g);
                    woken[turns] = me;
                    turns++;
                }
            });
            while (Volatile.Read(ref ready) != i + 1)
                Thread.Yield();
        }
        lock (g)
            Monitor.Pulse(g);
        Check(4425, Reaches(1));
        Thread.Sleep(20);
        Check(4426, turns == 1 && woken[0] == 0);
        lock (g)
            Monitor.PulseAll(g);
        Check(4427, Reaches(4));
        for (int i = 0; i < 4; i++)
            all[i].Join();
        Check(4428, 6, woken[0] + woken[1] + woken[2] + woken[3]);
        lock (g)
            Monitor.Pulse(g);                   // nobody waits: nothing is remembered
        lock (g)
            Check(4429, !Monitor.Wait(g, 10));
    }

    private static bool Reaches(int n)
    {
        for (int i = 0; i < 5000 && Volatile.Read(ref turns) < n; i++)
            Thread.Sleep(1);
        return Volatile.Read(ref turns) == n;
    }

    private static bool OtherCanEnter(object o, int ms)
    {
        bool r = false;
        StartThread(() =>
        {
            r = ms == 0 ? Monitor.TryEnter(o) : Monitor.TryEnter(o, ms);
            if (r)
                Monitor.Exit(o);
        }).Join();
        return r;
    }

    private static int ExitElsewhere(object o)
    {
        int r = 0;
        StartThread(() => r = ThrownBy(() => Monitor.Exit(o))).Join();
        return r;
    }

    // ------------------------------------------------- 45xx  3.3 [ThreadStatic]

    private struct TtPair
    {
        public long A;
        public TtNode N;
        public int B;
    }

    [ThreadStatic] private static int tInt;
    [ThreadStatic] private static byte tByte;
    [ThreadStatic] private static long tLong;
    [ThreadStatic] private static double tDouble;
    [ThreadStatic] private static TtNode tNode;
    [ThreadStatic] private static string tText;
    [ThreadStatic] private static TtPair tPair;
    private static int notPerThread;

    // an initial value is the one thread's that runs the static constructor
    private static class TtInitialized
    {
        [ThreadStatic] public static int Value = 41;
        public static int Common = 42;
    }

    private static class TtGeneric<T>
    {
        [ThreadStatic] public static T Value;
    }

    private static void Bump(ref int x)
    {
        x++;
    }

    private static int UseThreadStatics(int seed)
    {
        if (tInt != 0 || tByte != 0 || tLong != 0 || tDouble != 0 || tNode != null || tText != null || tPair.A != 0 || tPair.N != null || tPair.B != 0)
            return 1;                           // a new thread's start as zero
        tInt = seed;
        tByte = (byte)(seed + 1);
        tLong = (1L << 40) + seed;
        tDouble = seed * 0.5;
        tNode = new TtNode(seed);
        tText = seed.ToString();
        tPair = new TtPair { A = seed * 2, N = new TtNode(seed * 3), B = seed * 4 };
        notPerThread = seed;
        for (int i = 0; i < 2000; i++)
        {
            Bump(ref tInt);
            tPair.B++;
            tByte++;
            if ((i & 255) == 0)
                Thread.Yield();
            tText = (tInt + 1).ToString();      // garbage: only the last one lives
        }
        TtPair copy = tPair;
        bool ok = tInt == seed + 2000 && tByte == (byte)(seed + 1 + 2000) && tLong == (1L << 40) + seed && tDouble == seed * 0.5
            && tNode.Id == seed && CT.Text(tText) == CT.Text((seed + 2001).ToString())
            && copy.A == seed * 2 && copy.N.Id == seed * 3 && copy.B == seed * 4 + 2000;
        return ok ? 0 : 2;
    }

    private static int lateRuns;

    private static class TtLate
    {
        public static readonly int Value = Make();

        private static int Make()
        {
            Interlocked.Increment(ref lateRuns);
            Thread.Sleep(30);                   // the others arrive meanwhile
            return 1234;
        }
    }

    private static class TtThrows
    {
        public static readonly int Value = Make();

        private static int Make()
        {
            throw new InvalidOperationException("static constructor");
        }

        public static void Touch() { }
    }

    private static void ThreadStatics()
    {
        const int Count = 6;
        var all = new Thread[Count];
        int bad = 0;
        for (int i = 0; i < Count; i++)
        {
            int me = i + 1;
            all[i] = StartThread(() => Interlocked.Add(ref bad, UseThreadStatics(me * 100)));
        }
        for (int i = 0; i < Count; i++)
            all[i].Join();
        Check(4501, 0, bad);
        Check(4502, tInt == 0 && tNode == null && tText == null && tPair.N == null && notPerThread != 0);
        tInt = 7;
        int seen = -1;
        StartThread(() => seen = tInt).Join();
        Check(4503, seen == 0 && tInt == 7);
        tInt = 0;

        Check(4504, TtInitialized.Common == 42 && TtInitialized.Value == 41);
        StartThread(() => seen = TtInitialized.Value * 1000 + TtInitialized.Common).Join();
        Check(4505, 42, seen);

        // one per closed type and per thread
        TtGeneric<int>.Value = 3;
        TtGeneric<string>.Value = "main";
        StartThread(() =>
        {
            seen = TtGeneric<int>.Value + (TtGeneric<string>.Value == null ? 10 : 0);
            TtGeneric<string>.Value = "other";
        }).Join();
        Check(4506, seen == 10 && TtGeneric<int>.Value == 3 && CT.Text(TtGeneric<string>.Value) == CT.Text("main"));

        // ThreadLocal<T>
        int made = 0;
        var tl = new ThreadLocal<TtNode>(() => new TtNode(Interlocked.Increment(ref made)));
        Check(4511, !tl.IsValueCreated && tl.Value.Id == 1 && tl.Value.Id == 1 && tl.IsValueCreated);
        int[] ids = new int[Count];
        for (int i = 0; i < Count; i++)
        {
            int me = i;
            all[i] = StartThread(() =>
            {
                TtNode first = tl.Value;
                Thread.Yield();
                ids[me] = first == tl.Value ? first.Id : -1;
            });
        }
        int mask = 0;
        for (int i = 0; i < Count; i++)
        {
            all[i].Join();
            mask |= 1 << ids[i];
        }
        Check(4512, 0xFC, mask);                // 2 .. 7, each once
        Check(4513, made == 7 && tl.Value.Id == 1);
        tl.Value = null;
        Check(4514, tl.Value == null && tl.IsValueCreated);
        tl.Dispose();
        Check(4515, ThrownBy(() => { TtNode n = tl.Value; }), 7);
        var plain = new ThreadLocal<int>();
        Check(4516, !plain.IsValueCreated && plain.Value == 0);
        plain.Value = 5;
        StartThread(() => seen = plain.Value).Join();
        Check(4517, seen == 0 && plain.Value == 5);

        // a static constructor runs once, the other threads wait for it
        lateRuns = 0;
        int rightValues = 0;
        for (int i = 0; i < Count; i++)
            all[i] = StartThread(() =>
            {
                if (TtLate.Value == 1234)
                    Interlocked.Increment(ref rightValues);
            });
        for (int i = 0; i < Count; i++)
            all[i].Join();
        Check(4521, rightValues == Count && lateRuns == 1);
    }
}
