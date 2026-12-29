using System;
using System.Threading;
using System.Threading.Tasks;
using Thread = System.Threading.Thread;
using M12.Abi;
using M12.CoreLib.Threading;

namespace M12.User;

/// <summary>
/// threadt.elf -> BIN/THREADT.ELF, run by `test threads` (docs/Threads.md): the
/// side of C# threads that the shared suite (ThreadTest.cs, `test compiler`)
/// cannot show because the host has another runtime.
///
///   A  the collector with many threads: each builds, keeps and checks its own
///      object graphs while all of them allocate and some ask for collections
///   B  an object that only a running thread's registers and stack know
///      survives the collections of another thread
///   C  how a program ends (each case is a process of its own): Main returns
///      before a foreground thread, with a background thread; an exception no
///      one catches; a stack that overflows; SYS_EXIT in a thread; fork in a
///      thread; an exception that leaves an async void method; one nobody
///      looks at in a task
///   D  the memory of ended threads is used again
///   E  async methods while the collector runs: what they keep over an await is
///      only in their state machines on the heap
///   F  SYS_THREAD_CREATE refuses a stack that is not the program's to write
///      (EFAULT; 0 EINVAL): below the first page, past the user windows, on its code
///   G  a thread's stack is in the high window (64-bit plan step 4.5: its
///      memory comes from the plain mmap) - A to E ran on such stacks
///   H  no thread without its guard page: the kernel
///      refuses the guard's mprotect (PI_SMP 161, CAP_SYS_ADMIN - `test
///      threads` grants it): Start throws OutOfMemoryException, the thread
///      never ran, its mapping is gone (the caller's VMA rows as before);
///      started again it runs
///   I  a process that ends while its other threads run on other CPUs, 60 times:
///      by Main's exit, by another thread's, by a kill. Each time its page
///      tables are freed only when no CPU and no thread has them (Process.Reap
///      looks, PI_CHECK counts); then three processes do so at once, 12 times each
///   J  copy-on-write while the program's threads run on other CPUs:
///      four threads count in the same 32 pages, a fifth reads them, Main forks, gives the
///      pages mprotect(RW) while the child shares them and again when it is
///      gone, makes others read-only and writable, has the kernel write into a
///      shared one. A count published is in the page for every thread (no CPU
///      reads the old frame), the child's memory stands still
/// </summary>
public static class ThreadProgram
{
    private const int Workers = 8;
    private const int Rounds = 400;

    private static int bad;
    private static int first;

    private static void Check(int id, bool ok)
    {
        if (ok)
            return;
        Interlocked.Increment(ref bad);
        Interlocked.CompareExchange(ref first, id, 0);
        Console.WriteLine(" threads: check {0} failed", id);
    }

    public static void Main()
    {
        if (Sys.GetArgc() >= 2)
        {
            Ending();
            return;
        }
        int before = Sys.MemVerify() + Sys.SchedVerify(0) + Sys.VmaInfo(Sys.VMA_VERIFY);
        GcStorm();
        OnlyInRegisters();
        Endings();
        Reuse();
        AsyncStorm();
        BadStacks();
        HighStacks();
        NoGuardNoThread();
        EndWhileRunning();
        CowWhileRunning();
        Check(90, before == 0 && Sys.MemVerify() + Sys.SchedVerify(0) + Sys.VmaInfo(Sys.VMA_VERIFY) == 0);
        if (bad == 0)
        {
            Console.WriteLine(" threads ({0} stops of all threads for the collector)", ThreadRuntime.Control(ThreadABI.TC_STOPS, 0));
            TestVerdict.Pass();
        }
        else
            TestVerdict.Fail();
        TestVerdict.Finish();
    }

    // --------------------------------------------------------------------- I

    private static int s_spinning;

    private static void Spin(int k)
    {
        Interlocked.Increment(ref s_spinning);
        while (true)
        {
            if ((k & 1) != 0)
                Sys.Yield();                    // in and out of the kernel
            else
                Thread.SpinWait(200);
        }
    }

    private static void EndWhileRunning()
    {
        Check(130, EndRounds(60) == 0);
        Check(131, Sys.RawSyscall3(SyscallABI.SYS_INVARIANTS, SyscallABI.PI_CHECK, 0, 0) == 0);
        int[] at = new int[3];
        for (int i = 0; i < at.Length; i++)
        {
            at[i] = Sys.Fork();
            if (at[i] == 0)
                Sys.ExitStatus(EndRounds(12));
        }
        int bad = 0;
        for (int i = 0; i < at.Length; i++)
            if (at[i] < 0 || Sys.Wait(at[i]) != at[i] || Sys.WaitStatus() != 0)
                bad++;
        Check(132, bad == 0);
        Check(133, Sys.RawSyscall3(SyscallABI.SYS_INVARIANTS, SyscallABI.PI_CHECK, 0, 0) == 0);
    }

    // the rounds that did not end as they had to
    private static int EndRounds(int rounds)
    {
        int wrong = 0;
        for (int round = 0; round < rounds; round++)
        {
            int how = round % 3;
            int pid = Sys.Fork();
            if (pid == 0)
            {
                for (int i = 0; i < 6; i++)
                {
                    int k = i;
                    new Thread(() => Spin(k)).Start();
                }
                while (Volatile.Read(ref s_spinning) < 6)
                    Sys.Yield();
                if (how == 0)
                    Sys.ExitStatus(7);
                if (how == 1)
                    new Thread(() => Sys.ExitStatus(7)).Start();
                Spin(0);                        // how 1: its thread, 2: the kill
            }
            if (how == 2)
            {
                Sys.Sleep(5);
                Sys.KillSig(pid, 9);
            }
            if (pid < 0 || Sys.Wait(pid) != pid || Sys.WaitStatus() != (how == 2 ? 128 + 9 : 7))
                wrong++;
        }
        return wrong;
    }

    // --------------------------------------------------------------------- J

    private const int CowPages = 32, Counters = 4, Words = 1024;
    private static unsafe int* s_cow;           // CowPages pages: word i of each is thread i's; then Main's
    private static unsafe int* s_published;     // the counts, in a MAP_SHARED page: no fork makes it copy-on-write
    private static int s_cowStop, s_cowOld;

    // thread i: its word of every page goes up by one, then the count is
    // published; what another published is in the pages already
    private static unsafe void Count(object arg)
    {
        int i = (int)arg;
        int j = (i + 1) % Counters;
        int* w = s_cow;
        int* published = s_published;
        int n = 0, old = 0;
        while (Volatile.Read(ref s_cowStop) == 0)
        {
            n++;
            int theirs = Volatile.Read(ref published[j]);
            for (int p = 0; p < CowPages; p++)
            {
                if (Volatile.Read(ref w[p * Words + j]) < theirs || w[p * Words + i] != n - 1)
                    old++;
                w[p * Words + i] = n;
            }
            Volatile.Write(ref published[i], n);
        }
        for (int p = 0; p < CowPages; p++)
            if (w[p * Words + i] != n)
                old++;
        Interlocked.Add(ref s_cowOld, old);
    }

    // only reads, so it never faults on a page another thread's write replaced:
    // without the shootdown its CPU goes on reading the old frame
    private static unsafe void CowReader()
    {
        int* w = s_cow;
        int old = 0;
        while (Volatile.Read(ref s_cowStop) == 0)
            for (int i = 0; i < Counters; i++)
            {
                int theirs = Volatile.Read(ref s_published[i]);
                for (int p = 0; p < CowPages; p++)
                    if (Volatile.Read(ref w[p * Words + i]) < theirs)
                        old++;
            }
        Interlocked.Add(ref s_cowOld, old);
    }

    // the child: its pages as at the fork, whatever the parent's threads do
    private static unsafe int CowChild(int* mine, int v)
    {
        int* w = s_cow;
        int sum = 0, again = 0;
        for (int k = 0; k < CowPages * Words; k += k % Words == Counters - 1 ? Words - Counters + 1 : 1)
            sum = sum * 31 + w[k];
        Sys.Sleep(2);
        for (int k = 0; k < CowPages * Words; k += k % Words == Counters - 1 ? Words - Counters + 1 : 1)
            again = again * 31 + w[k];
        if (sum != again)
            return 1;
        for (int i = 0; i < Counters; i++)      // one pass of a thread: n in the pages it did, n - 1 in the rest
            for (int p = 1; p < CowPages; p++)
                if (w[p * Words + i] > w[(p - 1) * Words + i] || w[p * Words + i] < w[i] - 1)
                    return 2;
        if (mine[0] != v || mine[Words] != v || mine[2 * Words] != v)
            return 3;
        if (Sys.Protect((nint)w, Sys.PROT_READ | Sys.PROT_WRITE) != 0)
            return 4;
        w[0] = -5;
        return w[0] == -5 ? 0 : 5;
    }

    private static unsafe void CowWhileRunning()
    {
        const int F = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        nint at = Sys.Mmap((CowPages + 3) * F, rw, Sys.MAP_ANONYMOUS);
        long counts = Sys.LinuxSyscall6(9, 0, F, 3, 0x21, -1, 0);      // mmap, SHARED | ANONYMOUS
        nint fds = Heap.Alloc(8);
        Check(140, at > 0 && counts > 0 && Sys.Pipe(fds) == 0);
        if (at <= 0 || counts <= 0)
            return;
        s_cow = (int*)at;
        s_published = (int*)counts;
        int* mine = s_cow + CowPages * Words;
        var all = new Thread[Counters];
        for (int i = 0; i < Counters; i++)
        {
            all[i] = new Thread(Count);
            all[i].Start(i);
        }
        var reader = new Thread(CowReader);
        reader.Start();
        int wrong = 0;
        for (int round = 1; round <= 100; round++)
        {
            mine[0] = mine[Words] = mine[2 * Words] = round;
            int pid = Sys.Fork();
            if (pid == 0)
                Sys.ExitStatus(CowChild(mine, round));
            // the child shares every page: writable again, but a copy each (every
            // other round: mprotect flushes the other CPUs, too)
            for (int p = 0; p < CowPages && (round & 1) != 0; p++)
                if (Sys.Protect(at + p * F, rw) != 0)
                    wrong++;
            if (Sys.Protect((nint)mine, Sys.PROT_READ) != 0 || Sys.Protect((nint)mine, rw) != 0)
                wrong++;
            mine[0] = -round;
            // the kernel writes into a page the child shares
            int v = -7 * round;
            if (Sys.FWrite(((int*)fds)[1], (nint)(&v), 4) != 4 || Sys.Read(((int*)fds)[0], (nint)(mine + Words), 4) != 4)
                wrong++;
            int st = pid > 0 && Sys.Wait(pid) == pid ? Sys.WaitStatus() : -1;
            if (st != 0)
            {
                if (wrong == 0)
                    Console.WriteLine(" threads: J round {0}: the child says {1}", round, st);
                wrong++;
            }
            if (mine[0] != -round || mine[Words] != -7 * round || mine[2 * Words] != round)
                wrong++;
            for (int p = 0; p < CowPages; p += 3)       // the child is gone: writable in place
                if (Sys.Protect(at + p * F, rw) != 0)
                    wrong++;
        }
        Volatile.Write(ref s_cowStop, 1);
        for (int i = 0; i < Counters; i++)
            all[i].Join();
        reader.Join();
        Check(141, wrong == 0);
        Check(142, s_cowOld == 0);
        Sys.Close(((int*)fds)[0]);
        Sys.Close(((int*)fds)[1]);
        Heap.Free(fds);
        Check(143, Sys.Munmap(at, (CowPages + 3) * F) == 0 && Sys.LinuxSyscall3(11, counts, F, 0) == 0);
    }

    // --------------------------------------------------------------------- H

    private static int s_guardRan;

    private static void GuardProbe()
    {
        Interlocked.Increment(ref s_guardRan);
    }

    private static void NoGuardNoThread()
    {
        if (Sys.AwaitCaps(Sys.CAP_SYS_ADMIN, 200) == 0)
        {
            Check(120, false);                  // `test threads` grants it
            return;
        }
        // a stack size no ended thread had: its memory is mapped anew (ThreadMemory.Map)
        var t = new Thread(GuardProbe, 77 * 4096);
        int rows = Sys.VmaInfo(Sys.VMA_ROWS);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 161, 1);   // the next mprotect: ENOMEM
        bool refused = false;
        try
        {
            t.Start();
        }
        catch (OutOfMemoryException)
        {
            refused = true;
        }
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 161, 0);   // nothing left armed
        if (!refused)
            t.Join();
        Check(121, refused);
        Check(122, Volatile.Read(ref s_guardRan) == 0);
        Check(123, Sys.VmaInfo(Sys.VMA_ROWS) == rows);
        if (refused)
        {
            t.Start();
            t.Join();
        }
        Check(124, refused && Volatile.Read(ref s_guardRan) == 1);
    }

    // --------------------------------------------------------------------- G

    private static long s_stackAt;

    private static void HighStacks()
    {
        var t = new Thread(StackProbe);
        t.Start();
        t.Join();
        long hb = M12.Abi.MemoryLayout.USER_HIGH_BASE;
        Check(110, s_stackAt >= hb && s_stackAt < hb + M12.Abi.MemoryLayout.USER_HIGH_SIZE);
    }

    private static unsafe void StackProbe()
    {
        byte* here = stackalloc byte[16];
        here[0] = 1;
        s_stackAt = (long)here;
    }

    // --------------------------------------------------------------------- F

    // never runs: the entry of a thread that must not be made
    private static void NotMade()
    {
        Sys.ExitStatus(99);
    }

    // SYS_THREAD_CREATE with a good entry and TCB and a bad stack top: -1 and no
    // thread (Process.CloneThread checks the word below it, not
    // only the alignment - without the check the thread is
    // made and its first push faults, the program dies).
    private static unsafe void BadStacks()
    {
        delegate*<void> f = &NotMade;
        int entry = (int)(long)f;
        nint raw = Heap.Alloc(M12.Abi.ThreadABI.TCB_HEAD_SIZE + 16);
        nint tcb = (raw + 15) & -16;
        int code = (entry & -4096) + 2048;                     // read-only: the program's code
        int[] tops = { 0, 16, 0x7FFFFFF0, code };
        int live = ThreadRuntime.Control(ThreadABI.TC_LIVE, 0);
        int i = 0;
        while (i < tops.Length)
        {
            int r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_THREAD_CREATE, entry, tops[i], tcb);
            Check(100 + i, r == -1 && Sys.Errno() == (i == 0 ? 22 : 14));
            i = i + 1;
        }
        Check(104, ThreadRuntime.Control(ThreadABI.TC_LIVE, 0) == live);
    }

    // --------------------------------------------------------------------- A

    private sealed class Node
    {
        public Node Left, Right;
        public int[] Data;
        public string Text;
        public long Key;
    }

    private static Node Build(int depth, long key)
    {
        var n = new Node();
        if (n.Left != null || n.Data != null || n.Key != 0)
            Check(1, false);                    // not zeroed
        n.Key = key;
        n.Data = new int[5 + depth];
        for (int i = 0; i < n.Data.Length; i++)
            n.Data[i] = (int)key + i;
        n.Text = key.ToString();
        if (depth > 0)
        {
            n.Left = Build(depth - 1, key * 2);
            n.Right = Build(depth - 1, key * 2 + 1);
        }
        return n;
    }

    private static int Sum(Node n, int depth, long key)
    {
        if (n == null || n.Key != key || n.Data.Length != 5 + depth || !Same(n.Text, key))
            return -1000000;
        for (int i = 0; i < n.Data.Length; i++)
            if (n.Data[i] != (int)key + i)
                return -1000000;
        if (depth == 0)
            return 1;
        return 1 + Sum(n.Left, depth - 1, key * 2) + Sum(n.Right, depth - 1, key * 2 + 1);
    }

    private static bool Same(string s, long v)
    {
        return s == v.ToString();
    }

    [ThreadStatic] private static Node t_kept;

    private static int finished;

    private static void Worker(object o)
    {
        int me = (int)o;
        var keep = new Node[4];
        for (int r = 0; r < Rounds; r++)
        {
            long key = me * 1000 + r % 100 + 1;
            int at = r & 3;
            if (keep[at] != null)
                Check(2, Sum(keep[at], 3, keep[at].Key) == 15);
            keep[at] = Build(3, key);
            t_kept = Build(1, key + 7);         // only the thread's own static knows it
            if (r % 50 == me)
                Gc.Collect();
            if (r % 100 == 99)
                Check(3, Gc.Verify() == 0);
            if (r % 64 == 0)
                Thread.Sleep(1);                // stopped in a system call, too
            Check(4, Sum(t_kept, 1, key + 7) == 3);
        }
        for (int i = 0; i < 4; i++)
            Check(5, Sum(keep[i], 3, keep[i].Key) == 15);
        Interlocked.Increment(ref finished);
    }

    private static void GcStorm()
    {
        Node mine = Build(5, 9);
        int stops = ThreadRuntime.Control(ThreadABI.TC_STOPS, 0);
        var all = new Thread[Workers];
        for (int i = 0; i < Workers; i++)
        {
            all[i] = new Thread(Worker);
            all[i].Start(i + 1);
        }
        for (int i = 0; i < Workers; i++)
        {
            while (!all[i].Join(5))
                Check(6, Sum(mine, 5, 9) == 63);
        }
        Check(7, finished == Workers);
        Check(8, ThreadRuntime.Control(ThreadABI.TC_STOPS, 0) - stops > Workers);
        Check(9, Gc.Verify() == 0);
    }

    // --------------------------------------------------------------------- B

    private static int spinning;
    private static volatile bool enough;

    // no call and no allocation in the loop: the object is in a register or a
    // stack slot when the kernel stops the thread, wherever that is
    private static void Holder()
    {
        Node n = new Node();
        n.Key = 12345;
        n.Data = new int[64];
        for (int i = 0; i < 64; i++)
            n.Data[i] = i * 3;
        Interlocked.Increment(ref spinning);
        long laps = 0;
        bool ok = true;
        while (!enough)
        {
            int[] d = n.Data;
            for (int i = 0; i < 64; i++)
                ok &= d[i] == i * 3;
            laps++;
        }
        Check(20, ok && n.Key == 12345 && laps > 0);
    }

    private static void OnlyInRegisters()
    {
        var all = new Thread[3];
        for (int i = 0; i < 3; i++)
        {
            all[i] = new Thread(Holder);
            all[i].Start();
        }
        while (Volatile.Read(ref spinning) != 3)
            Thread.Yield();
        for (int k = 0; k < 60; k++)
        {
            Gc.Collect();
            // what was freed is written over
            for (int j = 0; j < 40; j++)
            {
                var junk = new int[64];
                for (int i = 0; i < 64; i++)
                    junk[i] = -1;
                var node = new Node();
                node.Key = -1;
            }
        }
        enough = true;
        for (int i = 0; i < 3; i++)
            all[i].Join();
    }

    // --------------------------------------------------------------------- C

    private static int Recurse(int n)
    {
        return n == int.MinValue ? 0 : Recurse(n + 1) + n;
    }

    private static int forkStatus = -1;

    private static void ForkInThread()
    {
        int pid = Sys.Fork();
        if (pid == 0)
        {
            // the child has this one thread: the heap, new threads and Main's
            // end (nobody is left to wait for) all work
            int n = 0;
            for (int i = 0; i < 2000; i++)
                n += Build(1, i + 1).Data.Length;
            Gc.Collect();
            var t = new Thread(() => n++);
            t.Start();
            t.Join();
            Sys.ExitStatus(n == 2000 * 6 + 1 ? 7 : 8);
        }
        forkStatus = pid > 0 && Sys.Wait(pid) == pid ? Sys.WaitStatus() : -2;
    }

    // the process of one case: argv[1] = its letter
    private static void Ending()
    {
        nint buf = Heap.Alloc(16);
        Sys.GetArg(1, buf, 16);
        int c;
        unsafe
        {
            c = *(byte*)buf;
        }
        if (c == 'a')                           // Main returns first: the program goes on
        {
            new Thread(() =>
            {
                Thread.Sleep(60);
                Sys.ExitStatus(42);
            }).Start();
            return;
        }
        if (c == 'b')                           // a background thread ends with it
        {
            var t = new Thread(() =>
            {
                while (true)
                    Thread.SpinWait(1000);
            });
            t.IsBackground = true;
            t.Start();
            Thread.Sleep(10);
            return;
        }
        if (c == 'c')                           // caught nowhere: the whole program, 134
        {
            var t = new Thread(() => throw new InvalidOperationException("in a thread"));
            t.Start();
            try
            {
                t.Join();
                Thread.Sleep(5000);
            }
            catch (InvalidOperationException)
            {
                Sys.ExitStatus(1);              // another thread's exception is not ours
            }
            return;
        }
        if (c == 'd')                           // the page below the stack
        {
            var t = new Thread(() => Recurse(1));
            t.Start();
            t.Join();
            return;
        }
        if (c == 'e')                           // the program's exit, from a thread
        {
            new Thread(() => Sys.ExitStatus(9)).Start();
            while (true)
                Thread.Sleep(1000);
        }
        if (c == 'g')                           // nobody can catch it: 134
        {
            Lost();
            Thread.Sleep(5000);
            return;
        }
        if (c == 'h')                           // a task keeps its exception: no end
        {
            Task t = Task.Run(() => throw new InvalidOperationException("kept"));
            while (!t.IsCompleted)
                Thread.Sleep(1);
            Sys.ExitStatus(t.IsFaulted ? 12 : 13);
        }
        if (c == 'f')
        {
            var busy = new Thread(() =>
            {
                for (int i = 0; i < 3000; i++)
                    Build(2, i + 1);
            });
            busy.Start();
            var t = new Thread(ForkInThread);
            t.Start();
            t.Join();
            busy.Join();
            Sys.ExitStatus(forkStatus);
        }
    }

    private static async void Lost()
    {
        await Task.Yield();
        throw new InvalidOperationException("async void");
    }

    private static int RunCase(char letter)
    {
        // argv = { letter, 0 }: the kernel puts the path first
        nint argv = Heap.Alloc(16);
        nint arg = Heap.Alloc(4);
        unsafe
        {
            *(int*)arg = letter;
            ((long*)argv)[0] = arg;               // argv: 8-byte pointers (SYS_EXECV, step 4.6)
            ((long*)argv)[1] = 0;
        }
        int pid = Sys.ExecV("BIN/THREADT.ELF", argv);
        int st = pid > 0 && Sys.Wait(pid) == pid ? Sys.WaitStatus() : -1;
        Heap.Free(arg);
        Heap.Free(argv);
        return st;
    }

    private static void Endings()
    {
        CheckEnd(30, 'a', 42);
        CheckEnd(31, 'b', 0);
        CheckEnd(32, 'c', 134);
        CheckEnd(33, 'd', 139);
        CheckEnd(34, 'e', 9);
        CheckEnd(35, 'f', 7);
        CheckEnd(36, 'g', 134);
        CheckEnd(37, 'h', 12);
    }

    private static void CheckEnd(int id, char letter, int want)
    {
        int st = RunCase(letter);
        if (st != want)
            Console.WriteLine(" threads: case {0} (an ASCII code) ended with {1}, not {2}", letter, st, want);
        Check(id, st == want);
    }

    // --------------------------------------------------------------------- D

    private static int ran;

    private static void Reuse()
    {
        int most = 0;
        for (int i = 0; i < 300; i++)
        {
            var t = new Thread(() => Interlocked.Increment(ref ran));
            t.Start();
            t.Join();
            int n = ThreadMemory.Count();
            if (n > most)
                most = n;
        }
        Check(40, ran == 300);
        Check(41, most <= Workers + 4);
        for (int i = 0; i < 1000 && ThreadRuntime.Control(ThreadABI.TC_LIVE, 0) != 1; i++)
            Thread.Sleep(1);                    // the last one may still be on its way out
        Check(42, ThreadRuntime.Control(ThreadABI.TC_LIVE, 0) == 1);
    }

    // --------------------------------------------------------------------- E

    private static async Task<int> Grow(int me)
    {
        Node kept = Build(3, me);
        int sum = 0;
        for (int r = 0; r < 60; r++)
        {
            string text = (me * 100 + r).ToString();
            Node now = Build(1, me * 100 + r);
            if (r % 8 == 0)
                await Task.Delay(1);
            else
                await Task.Yield();
            if (r % 20 == me % 20)
                Gc.Collect();
            Check(50, Sum(now, 1, me * 100 + r) == 3 && text == (me * 100 + r).ToString());
            sum += await Leaf(now, r % 3 == 0);
        }
        Check(51, Sum(kept, 3, me) == 15);
        return sum;
    }

    private static async Task<int> Leaf(Node n, bool late)
    {
        if (late)
            await Task.Yield();
        return n.Left.Data.Length - 4;
    }

    private static void AsyncStorm()
    {
        var all = new Task<int>[24];
        for (int i = 0; i < all.Length; i++)
            all[i] = Grow(i + 1);
        Task.WaitAll(all);
        int total = 0;
        for (int i = 0; i < all.Length; i++)
            total += all[i].Result;
        Check(52, total == 24 * 60);
        Check(53, Gc.Verify() == 0);
    }
}
