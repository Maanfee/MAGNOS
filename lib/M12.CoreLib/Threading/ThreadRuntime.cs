// What the threading library needs from the program's runtime (user_sys.asm,
// docs/Threads.md) - the M12.User unit only.

using M12.Abi;
using M12.Compiler.Core;

namespace M12.CoreLib.Threading;

/// <summary>Each call is a direct call of a runtime routine (user_sys.asm,
/// user_gc_runtime.asm).
/// Addresses are long (a program's are all below 2 GB).</summary>
internal static class ThreadRuntime
{
    /// <summary>The running thread's control block (abi/ThreadABI.inc).</summary>
    [Native(TargetArchitecture.X64, "m12_rt_tcb")]
    internal static extern long Tcb();
    /// <summary>Starts the thread whose filled-in TCB is at tcb; its id, or -1.</summary>
    [Native(TargetArchitecture.X64, "m12_rt_thread_create")]
    internal static extern int Create(long tcb);
    /// <summary>Takes a TCB off the program's list: its thread has ended.</summary>
    [Native(TargetArchitecture.X64, "m12_rt_thread_forget")]
    internal static extern void Forget(long tcb);
    /// <summary>The [ThreadStatic] fields (the main thread's copy) and their size.</summary>
    [Native(TargetArchitecture.X64, "m12_rt_tls_base")]
    internal static extern long TlsBase();
    [Native(TargetArchitecture.X64, "m12_rt_tls_size")]
    internal static extern long TlsSize();
    /// <summary>The address of the count of foreground threads.</summary>
    [Native(TargetArchitecture.X64, "m12_rt_foreground_word")]
    internal static extern long ForegroundWord();
    /// <summary>Blocks while the dword at a is value: 0 woken, -1 otherwise
    /// (changed already, ms passed - ms -1 = no limit -, a signal).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_futex_wait")]
    internal static extern int FutexWait(long a, int value, int ms);
    [Native(TargetArchitecture.X64, "m12_sys_futex_wake")]
    internal static extern int FutexWake(long a, int n);
    /// <summary>SYS_THREAD_CTL (abi/ThreadABI.inc, TC_*).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_thread_ctl")]
    internal static extern int Control(int op, int a);
    /// <summary>The same with a 64-bit result (TC_CLOCK).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_thread_ctl")]
    internal static extern long ControlLong(int op, int a);
    /// <summary>The lock of the program's heap (the collector's allocator and
    /// M12.User's Heap): not recursive, no allocation while it is held, free
    /// in a fork child.</summary>
    [Native(TargetArchitecture.X64, "m12_rt_gc_lock")]
    internal static extern void HeapLock();
    [Native(TargetArchitecture.X64, "m12_rt_gc_unlock")]
    internal static extern void HeapUnlock();
    /// <summary>A reference as an address and back (the collector never moves
    /// an object; the address alone keeps nothing alive).</summary>
    [Native(TargetArchitecture.X64, "m12_rt_identity")]
    internal static extern long AddressOf(object o);
    [Native(TargetArchitecture.X64, "m12_rt_identity")]
    internal static extern object ObjectAt(long a);
    /// <summary>The address of a heap object's GC_HDR_SYNC dword, 0 = o is not
    /// in the heap (a Type, one of the runtime's own exception objects).</summary>
    [Native(TargetArchitecture.X64, "m12_rt_sync_slot")]
    internal static extern long SyncSlot(object o);
    /// <summary>What a GC_HDR_SYNC offset is from (the heap's base, GcABI 3:
    /// the dword holds the lock's offset, the heap is above 4 GB).</summary>
    [Native(TargetArchitecture.X64, "m12_rt_sync_base")]
    internal static extern long SyncBase();
    // a thread's memory: the high window (64-bit plan step 4.5), the address whole
    [Native(TargetArchitecture.X64, "m12_sys_mmap")]
    internal static extern nint Map(int length, int prot, int flags);
    [Native(TargetArchitecture.X64, "m12_sys_munmap")]
    internal static extern int Unmap(nint addr, int length);
    [Native(TargetArchitecture.X64, "m12_sys_protect")]
    internal static extern int Protect(nint addr, int prot);
    [Native(TargetArchitecture.X64, "m12_sys_yield")]
    internal static extern void YieldCpu();
    /// <summary>Milliseconds since boot (the low 32 bits).</summary>
    [Native(TargetArchitecture.X64, "m12_sys_uptime")]
    internal static extern int Ticks();
}

/// <summary>Waiting on a word, with .NET's millisecond limits.</summary>
internal static unsafe class Parking
{
    internal const int Infinite = -1;

    /// <summary>The running thread waits while the dword at a is value; may
    /// return early for any reason - the caller looks at the word again.</summary>
    internal static void Wait(long a, int value, int ms)
    {
        int* waiting = (int*)(ThreadRuntime.Tcb() + ThreadABI.TCB_FLAGS);
        *waiting = 1;                           // Thread.ThreadState: WaitSleepJoin
        ThreadRuntime.FutexWait(a, value, ms);
        *waiting = 0;
    }

    /// <summary>What is left of ms since start (Ticks): -1 = no limit, 0 = over.</summary>
    internal static int Left(int start, int ms)
    {
        if (ms < 0)
            return Infinite;
        uint gone = (uint)(ThreadRuntime.Ticks() - start);
        if (gone >= (uint)ms)
            return 0;
        return ms - (int)gone;
    }

    internal static void CheckTimeout(int ms)
    {
        if (ms < Infinite)
            throw new System.ArgumentOutOfRangeException("millisecondsTimeout");
    }
}
