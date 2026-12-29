// The memory of a program's threads (docs/Threads.md).

using System.Threading;
using M12.Abi;

namespace M12.CoreLib.Threading;

/// <summary>One thread's mapping: a page nothing may touch (a stack that grows
/// into it ends the program, SIGSEGV, instead of writing over other memory),
/// the stack, its [ThreadStatic] fields, its TCB. Kept for the next thread once
/// its thread has ended.</summary>
internal sealed unsafe class ThreadMemory
{
    internal const int Guard = 4096;
    internal const int DefaultStack = 256 * 1024;
    internal const int MinStack = 64 * 1024;
    internal const int MaxStack = 64 * 1024 * 1024;
    private const int KeepFree = 8;             // more of them go back to the kernel

    private nint _base;                          // the high window (step 4.5)
    private int _length, _stack;
    private ThreadMemory _next;
    private Thread _owner;
    internal long Tcb;

    // both lists under s_lock
    private static readonly object s_lock = new object();
    private static ThreadMemory s_used;
    private static ThreadMemory s_free;
    private static int s_freeCount;
    // mappings Map could not give back after a refused guard page (the kernel
    // keeps them until the program ends); `test threads` H looks at it
    private static int s_lostMaps;
    internal static int LostMaps => Volatile.Read(ref s_lostMaps);

    /// <summary>Memory for a thread with this much stack, its TCB filled in but
    /// for the entry; null = none left.</summary>
    internal static ThreadMemory Take(int stack, Thread owner)
    {
        if (stack <= 0)
            stack = DefaultStack;
        if (stack < MinStack)
            stack = MinStack;
        if (stack > MaxStack)
            stack = MaxStack;
        stack = (stack + 4095) & -4096;
        lock (s_lock)
        {
            Reclaim();
            ThreadMemory m = s_free;
            ThreadMemory prev = null;
            while (m != null && m._stack != stack)
            {
                prev = m;
                m = m._next;
            }
            if (m != null)
            {
                if (prev == null)
                    s_free = m._next;
                else
                    prev._next = m._next;
                s_freeCount--;
            }
            else
            {
                m = Map(stack);
                if (m == null)
                    return null;
            }
            m.Prepare();
            m._owner = owner;
            m._next = s_used;
            s_used = m;
            return m;
        }
    }

    private static ThreadMemory Map(int stack)
    {
        int tls = ((int)ThreadRuntime.TlsSize() + 15) & -16;
        int length = (Guard + stack + tls + ThreadABI.TCB_SIZE + 4095) & -4096;
        nint at = ThreadRuntime.Map(length, SyscallABI.PROT_READ | SyscallABI.PROT_WRITE, 0);
        if (at <= 0)
            return null;
        // the guard page, or no thread: one without it would grow its stack
        // over whatever lies below (the result was not
        // looked at; mprotect fails when the kernel cannot split the row)
        if (ThreadRuntime.Protect(at, 0) != 0)
        {
            if (ThreadRuntime.Unmap(at, length) != 0)
                Interlocked.Increment(ref s_lostMaps);   // kept by the kernel until the program ends
            return null;
        }
        ThreadMemory m = new ThreadMemory();
        m._base = at;
        m._length = length;
        m._stack = stack;
        m.Tcb = at + length - ((ThreadABI.TCB_SIZE + 15) & -16);
        return m;
    }

    // A thread's [ThreadStatic] fields start as zero. What an earlier thread
    // left on the stack stays: the collector reads it from the stack pointer up.
    private void Prepare()
    {
        long top = _base + Guard + _stack;
        Clear(top, ThreadRuntime.TlsSize());
        Clear(Tcb, ThreadABI.TCB_HEAD_SIZE);
        *(long*)(Tcb + ThreadABI.TCB_SELF) = Tcb;
        *(long*)(Tcb + ThreadABI.TCB_STACK_TOP) = top;
        *(long*)(Tcb + ThreadABI.TCB_STACK_LOW) = _base + Guard;
        *(long*)(Tcb + ThreadABI.TCB_TLS_DELTA) = top - ThreadRuntime.TlsBase();
    }

    private static void Clear(long a, long bytes)
    {
        long i = 0;
        while (i < bytes)
        {
            *(long*)(a + i) = 0;
            i += 8;
        }
    }

    /// <summary>The thread could not be started.</summary>
    internal void GiveBack()
    {
        lock (s_lock)
        {
            Unlink(this);
            Free();
        }
    }

    // the threads that have ended: the kernel zeroed their TCB_TID, nothing runs
    // on their stack any more
    private static void Reclaim()
    {
        ThreadMemory m = s_used;
        while (m != null)
        {
            ThreadMemory next = m._next;
            if (m._owner.Started && Volatile.Read(ref *(int*)(m.Tcb + ThreadABI.TCB_TID)) == 0)
            {
                Unlink(m);
                ThreadRuntime.Forget(m.Tcb);
                m.Free();
            }
            m = next;
        }
    }

    private static void Unlink(ThreadMemory m)
    {
        if (s_used == m)
        {
            s_used = m._next;
            return;
        }
        ThreadMemory p = s_used;
        while (p != null && p._next != m)
            p = p._next;
        if (p != null)
            p._next = m._next;
    }

    private void Free()
    {
        _owner.Memory = null;
        _owner = null;
        if (s_freeCount >= KeepFree)
        {
            ThreadRuntime.Unmap(_base, _length);
            return;
        }
        _next = s_free;
        s_free = this;
        s_freeCount++;
    }

    /// <summary>Is the thread blocked in a wait, a sleep or a lock?</summary>
    internal static bool IsWaiting(Thread t)
    {
        lock (s_lock)
        {
            ThreadMemory m = t.Memory;
            return m != null && *(int*)(m.Tcb + ThreadABI.TCB_FLAGS) != 0;
        }
    }

    /// <summary>How many mappings there are: in use, and kept for later (tests).</summary>
    internal static int Count()
    {
        lock (s_lock)
        {
            Reclaim();
            int n = s_freeCount;
            ThreadMemory m = s_used;
            while (m != null)
            {
                n++;
                m = m._next;
            }
            return n;
        }
    }
}
