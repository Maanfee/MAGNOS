// System.Threading.Thread for Magnos (C# roadmap 3.1, docs/Threads.md): the
// instantiator puts this type in the place of corlib's (GenericInstantiator.
// CollectShims). A thread is a kernel thread of the program (SYS_THREAD_CREATE):
// its own stack, thread control block and [ThreadStatic] fields, the program's
// memory, files and heap. Not here, a compile error when used: Abort,
// Suspend / Resume, Interrupt, Priority, apartment states, cultures.

using X64 = M12.Arch.Common.X64;
using M12.Abi;

namespace M12.CoreLib.Threading;

public sealed unsafe class Thread
{
    private const int NotStarted = 0, Alive = 1, Ended = 2;

    private ThreadStart _start;
    private ParameterizedThreadStart _parameterizedStart;
    private object _argument;
    private string _name;
    private int _id;
    private int _state;             // NotStarted .. Ended
    private int _done;              // futex: 1 once its code has returned
    private int _background;
    private int _counted;           // 1 = it is in the count of foreground threads
    private int _maxStackSize;
    internal bool Started;          // the kernel has made it: TCB_TID means something
    internal ThreadMemory Memory;

    private static int s_lastId = 1;                // 1: the main thread

    public Thread(ThreadStart start) : this(start, 0) { }

    public Thread(ThreadStart start, int maxStackSize)
    {
        if (start == null)
            throw new ArgumentNullException("start");
        _start = start;
        Construct(maxStackSize);
    }

    public Thread(ParameterizedThreadStart start) : this(start, 0) { }

    public Thread(ParameterizedThreadStart start, int maxStackSize)
    {
        if (start == null)
            throw new ArgumentNullException("start");
        _parameterizedStart = start;
        Construct(maxStackSize);
    }

    // the main thread's object, made when the program first asks for it
    private Thread(int id)
    {
        _id = id;
        _state = Alive;
        Started = true;
    }

    private void Construct(int maxStackSize)
    {
        if (maxStackSize < 0)
            throw new ArgumentOutOfRangeException("maxStackSize");
        _maxStackSize = maxStackSize;
        _id = Interlocked.Increment(ref s_lastId);
    }

    // ------------------------------------------------------------- its life

    public void Start()
    {
        Launch(null);
    }

    public void Start(object parameter)
    {
        if (_state == NotStarted && _start != null)
            throw new InvalidOperationException("The thread was created with a ThreadStart delegate that does not accept a parameter.");
        Launch(parameter);
    }

    private void Launch(object argument)
    {
        if (Interlocked.CompareExchange(ref _state, Alive, NotStarted) != NotStarted)
            throw new ThreadStateException("Thread is running or terminated; it cannot restart.");
        _argument = argument;
        ThreadMemory m = ThreadMemory.Take(_maxStackSize, this);
        if (m != null)
        {
            Memory = m;
            delegate*<Thread, void> entry = &Run;
            *(int*)(m.Tcb + ThreadABI.TCB_ID) = _id;
            *(long*)(m.Tcb + ThreadABI.TCB_THREAD) = ThreadRuntime.AddressOf(this);
            *(long*)(m.Tcb + ThreadABI.TCB_ENTRY) = (long)entry;
            if (_background == 0)
                Count();
            if (ThreadRuntime.Create(m.Tcb) > 0)
            {
                Started = true;
                return;
            }
            Uncount();
            m.GiveBack();
        }
        _state = NotStarted;
        throw new OutOfMemoryException("Insufficient resources to start a thread.");
    }

    // the new thread's first and last C# frame (m12_rt_thread_start, user_sys.asm).
    // An exception no one catches ends the program, status 134, as anywhere.
    private static void Run(Thread t)
    {
        if (t._start != null)
            t._start();
        else
            t._parameterizedStart(t._argument);
        t._start = null;
        t._parameterizedStart = null;
        t._argument = null;
        t._state = Ended;
        Interlocked.Exchange(ref t._done, 1);
        fixed (int* done = &t._done)
            ThreadRuntime.FutexWake((long)done, int.MaxValue);
        t.Uncount();
    }

    // The program ends when Main has returned and no foreground thread is left
    // (m12_user_start waits for the count to reach 0).
    private void Count()
    {
        if (Interlocked.Exchange(ref _counted, 1) == 0)
            X64.Add32(ThreadRuntime.ForegroundWord(), 1);
    }

    private void Uncount()
    {
        if (Interlocked.Exchange(ref _counted, 0) == 1
            && X64.Add32(ThreadRuntime.ForegroundWord(), -1) == 0)
            ThreadRuntime.FutexWake(ThreadRuntime.ForegroundWord(), 1);
    }

    public void Join()
    {
        Join(Parking.Infinite);
    }

    /// <summary>true: the thread has ended; false: the time passed first.</summary>
    public bool Join(int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        if (Volatile.Read(ref _state) == NotStarted)
            throw new ThreadStateException("Thread has not been started.");
        int start = ThreadRuntime.Ticks();
        while (Volatile.Read(ref _done) == 0)
        {
            int left = Parking.Left(start, millisecondsTimeout);
            if (left == 0)
                return false;
            fixed (int* done = &_done)
                Parking.Wait((long)done, 0, left);
        }
        return true;
    }

    // ------------------------------------------------------------ its state

    public bool IsAlive
    {
        get { return Volatile.Read(ref _state) == Alive; }
    }

    public bool IsBackground
    {
        get
        {
            CheckNotEnded();
            return _background != 0;
        }
        set
        {
            CheckNotEnded();
            _background = value ? 1 : 0;
            if (_state != Alive || _id == 1)
                return;
            if (value)
                Uncount();
            else
            {
                Count();
                if (Volatile.Read(ref _state) == Ended)     // it ended meanwhile: nobody else takes it back
                    Uncount();
            }
        }
    }

    private void CheckNotEnded()
    {
        if (Volatile.Read(ref _state) == Ended)
            throw new ThreadStateException("Thread is dead; state cannot be accessed.");
    }

    public ThreadState ThreadState
    {
        get
        {
            int s = Volatile.Read(ref _state);
            if (s == Ended)
                return ThreadState.Stopped;
            ThreadState r = _background != 0 ? ThreadState.Background : ThreadState.Running;
            if (s == NotStarted)
                return r | ThreadState.Unstarted;
            if (ThreadMemory.IsWaiting(this))
                r |= ThreadState.WaitSleepJoin;
            return r;
        }
    }

    public string Name
    {
        get { return _name; }
        set { _name = value; }
    }

    public int ManagedThreadId
    {
        get { return _id; }
    }

    // ---------------------------------------------------- the running thread

    public static Thread CurrentThread
    {
        get
        {
            long slot = ThreadRuntime.Tcb() + ThreadABI.TCB_THREAD;
            long at = *(long*)slot;
            if (at != 0)
                return (Thread)ThreadRuntime.ObjectAt(at);
            Thread main = new Thread(1);
            *(long*)slot = ThreadRuntime.AddressOf(main);
            return main;
        }
    }

    public static void Sleep(int millisecondsTimeout)
    {
        Parking.CheckTimeout(millisecondsTimeout);
        if (millisecondsTimeout == 0)
        {
            ThreadRuntime.YieldCpu();
            return;
        }
        int start = ThreadRuntime.Ticks();
        int never = 0;                          // nobody wakes it
        while (true)
        {
            int left = Parking.Left(start, millisecondsTimeout);
            if (left == 0)
                return;
            Parking.Wait((long)&never, 0, left);
        }
    }

    public static void Sleep(TimeSpan timeout) { Sleep(Times.Ms(timeout, "timeout")); }
    public bool Join(TimeSpan timeout) { return Join(Times.Ms(timeout, "timeout")); }

    public static bool Yield()
    {
        ThreadRuntime.YieldCpu();
        return true;
    }

    public static void SpinWait(int iterations)
    {
        int spin = 0;
        while (iterations > 0)
        {
            Volatile.Read(ref spin);
            iterations--;
        }
    }

    public static void MemoryBarrier()
    {
        X64.FullFence();
    }
}
