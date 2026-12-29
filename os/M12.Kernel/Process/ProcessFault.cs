namespace M12.Kernel;

/// <summary>
/// Hardware faults -> exceptions (docs/EN/CompilerFeatures.md). A user program
/// compiled by M12AOT registers its runtime's fault routine with
/// SYS_EX_HANDLER the first time it enters a try block. When that process
/// later hits a divide error (#DE) or a page fault on the null page while
/// a try frame is active (the user word ExDepthAddr - TCB_EX_SP of the thread
/// that registered, ThreadABI.inc - is non-zero), isr.asm resumes it at the routine instead of
/// killing it: rcx = vector, rdx = fault address. The routine throws
/// DivideByZeroException / NullReferenceException, which the program's own
/// catch then handles. With no frame active, or for any other fault, the
/// process dies exactly as before (128 + signal).
/// </summary>
public static partial class Process
{
    /// <summary>A fault this close to the routine's entry is the routine
    /// itself faulting - never redirect into a loop.</summary>
    private const int EX_HANDLER_SPAN = 256;

    /// <summary>Faults below this address count as a null dereference.</summary>
    private const int NULL_PAGE_LIMIT = 0x10000;

    /// <summary>SYS_EX_HANDLER(handler, depthAddr), of the calling thread:
    /// the routine inside the program's own image, the word in user memory (a
    /// TCB); handler 0 unregisters. 0 or -EINVAL.</summary>
    public static int SetExHandler(int handler, long depthAddr)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        if (handler == 0)
        {
            Table[pid].ExHandler = 0;
            Table[pid].ExDepthAddr = 0;
            return 0;
        }
        int lo = Table[pid].ImageStart;
        int hi = Table[pid].ImageEnd;
        if (handler < lo || handler >= hi || UserAccess.IsUserRange(depthAddr, 8) == 0)
            return Capability.Fail(Capability.EINVAL);
        Table[pid].ExHandler = handler;
        Table[pid].ExDepthAddr = depthAddr;
        return 0;
    }

    /// <summary>
    /// isr.asm, before killing a ring-3 process for a CPU fault: the user
    /// address to resume at instead, or 0 (kill as before). vector 0 = #DE,
    /// 14 = #PF (cr2 = the faulting address); rip = the faulting instruction.
    /// </summary>
    public static int UserFaultRedirect(int vector, long cr2, int rip)
    {
        int pid = GetCurrentId();
        if (pid < 0)
            return 0;
        int handler = Table[pid].ExHandler;
        if (handler == 0)
            return 0;
        if (vector != 0 && vector != 14)
            return 0;
        if (vector == 14 && (cr2 < 0 || cr2 >= NULL_PAGE_LIMIT))
            return 0;
        if (rip >= handler && rip < handler + EX_HANDLER_SPAN)
            return 0;
        if (UserCopy.ReadU64FromUser(Table[pid].ExDepthAddr) <= 0)
            return 0;   // no try frame active: the fault stays fatal
        return handler;
    }
}
