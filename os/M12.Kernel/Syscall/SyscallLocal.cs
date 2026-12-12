namespace M12.Kernel;

/// <summary>
/// The syscall path in parts (docs/EN/SmpPlan.md "Finer locking"):
///   Entry   syscall.asm: the registers on this CPU's kernel stack;
///           syscall_class[nr] (the table at the top of syscall.asm, from
///           SyscallABI.inc) says LOCAL or SHARED.
///   Local   Dispatch below: no big kernel lock, interrupts off, this CPU
///           only, no context save.
///   Shared  Syscall.Handle under the big kernel lock: the context saved
///           (SaveFullContext - the call may block and resume elsewhere),
///           the entry bookkeeping (CurrentSyscall for SA_RESTART, the
///           use-after-free tag), Dispatch, then the exit (the free watch,
///           AfterSyscall: a signal the call made deliverable is delivered
///           before the result). SHARED is the lock on the calling CPU,
///           whichever it is - there is no manager CPU to forward to.
///   Exit    the stub: rax = the result, iretq.
///
/// A LOCAL syscall must
///   - answer from registers alone: no user memory (another CPU may change
///     the address space meanwhile - its other threads, the page cache's
///     Trim; a user copy needs the lock);
///   - read no table the lock (or a KLock) protects, except through a
///     snapshot published for it: a sequence count over fixed fields
///     (as the retired SYS_PORT_IO's port grant was), or one aligned word that is only ever written
///     whole, in an array made once (Process.SvcGenLocal: svcGen);
///   - write nothing shared - not even errno (the process table);
///   - allocate nothing (the collector runs under the lock and does not
///     scan this CPU's stack);
///   - never block, sleep or switch.
/// What the shared path does around the handler, and why a LOCAL call
/// needs none of it:
///   - AfterSyscall's signal check: a LOCAL call changes no signal state, so
///     it makes none deliverable. One posted meanwhile from another CPU
///     kicks this one (Signal.MarkPending -> SMP.Kick: a reschedule IPI to
///     the CPU whose PCPU_CURRENT the target is). It stays pending while
///     interrupts are off and is taken right after the iretq
///     (OnRescheduleIpi -> Scheduler.OnKick delivers it); a stop request
///     (SMP.StopRemote) the same.
///   - CurrentSyscall: only a blocking call is interrupted and restarted.
///   - the use-after-free tag and watch: diagnostics of frees; a LOCAL call
///     frees nothing.
///   - SaveFullContext: it never blocks or switches, and is not preempted
///     (interrupts off).
///   - CPU time: the tick counts it as any user time (this CPU's PCPU_ACCT).
///   - the lock's hold measure (Bkl.HoldFor): no lock is held.
/// LOCAL today: none (SYS_PORT_IO, the IDE driver's, is retired). TRY (syscall_class 2: local
/// when it can be, else NotLocal and the shared path as usual):
/// SYS_SERVICE SVC_GEN (Process.SvcGenLocal - every RPC call checks the
/// server's instance with it, RPCClient.Call) and SVC_RUNTIME (the disk path's
/// time limits).
/// </summary>
public static class SyscallLocal
{
    /// <summary>A TRY call left to the shared path (syscall.asm's
    /// SYSCALL_NOT_LOCAL): no result of a LOCAL call is ever this.</summary>
    public const int NotLocal = unchecked((int)0x80000000);

    /// <summary>syscall.asm, for a number syscall_class marks LOCAL or TRY.</summary>
    public static int Dispatch(int number, int arg1, int arg2, int arg3)
    {
        if (number == M12.Abi.SyscallABI.SYS_SERVICE && arg1 == M12.Abi.SyscallABI.SVC_GEN)
            return Process.SvcGenLocal(arg2);
        if (number == M12.Abi.SyscallABI.SYS_SERVICE && arg1 == M12.Abi.SyscallABI.SVC_RUNTIME)
            return Process.SvcRunTimeLocal(arg2);
        return NotLocal;    // anything else: the shared path, nothing touched here
    }
}
