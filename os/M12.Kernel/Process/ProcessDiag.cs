using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// A state dump for a stuck system (stage 6 debugging): an NMI (QEMU monitor
/// `nmi`) makes the BSP write every process's scheduling state and every
/// CPU's current process straight to COM1 - no lock, no console server, so
/// it works when every process waits. Read-only; the other CPUs just return.
/// </summary>
public static partial class Process
{
    // (ASCII)
    private static void DiagPut(string s)
    {
        for (int i = 0; i < s.Length; i++)
            DiagChar(s[i]);
    }

    private static void DiagChar(int c)
    {
        int guard = 0;
        while ((X64.InB(0x3FD) & 0x20) == 0 && guard < 100000)
            guard = guard + 1;
        X64.OutB(0x3F8, c);
    }

    private static void DiagInt(long v)
    {
        if (v < 0)
        {
            DiagChar('-');
            v = -v;
        }
        if (v >= 10)
            DiagInt(v / 10);
        DiagChar((int)('0' + v % 10));
    }

    /// <summary>isr.asm vector 2: where it found this CPU (RIP, RBP, CS).
    /// Lockup's question, else the dump - an NMI nobody here sent is QEMU's
    /// monitor's, or on a real computer a hardware error (counted: PanicScreen
    /// says so).</summary>
    public static void DiagNmi(long rip, long rbp, long cs)
    {
        if (Lockup.OnNmi(rip, rbp, cs) != 0)
            return;
        Lockup.StrayNmis = Lockup.StrayNmis + 1;
        if (SMP.CurrentCpu() != 0)
            return;
        DiagPut("\n=== NMI dump: slot pid state where level runningOn waitReason waitObject waitTarget sleepUntil fs state/kind/num/cancel/exitPending/known\n");
        int s = 0;
        while (s < SlotCap)
        {
            if (Table[s].State != STATE_EMPTY)
            {
                DiagInt(s); DiagChar(' ');
                DiagInt(Table[s].Pid); DiagChar(' ');
                DiagInt(Table[s].State); DiagChar(' ');
                DiagInt(Scheduler.WhereIs(s)); DiagChar(' ');
                DiagInt(Scheduler.GetLevel(s)); DiagChar(' ');
                DiagInt(Scheduler.Info(4, s)); DiagChar(' ');
                DiagInt(Table[s].WaitReason); DiagChar(' ');
                DiagInt(Table[s].WaitObject); DiagChar(' ');
                DiagInt(Table[s].WaitTarget); DiagChar(' ');
                DiagInt(Table[s].SleepUntil); DiagPut(" fs ");
                DiagInt(Table[s].FsState); DiagChar('/');
                DiagInt(Table[s].FsKind); DiagChar('/');
                DiagInt(Table[s].FsNum); DiagChar('/');
                DiagInt(Table[s].FsCancel); DiagChar('/');
                DiagInt(Table[s].FsExitPending); DiagChar('/');
                DiagInt(Table[s].FsKnown); DiagPut(" sig ");
                DiagInt(Signal.GetPendingMask(s)); DiagChar('/');
                DiagInt(fsRejects);
                if (Table[s].WaitReason == WAITREASON_PORTRECEIVE)
                {
                    DiagPut(" portq ");
                    DiagInt(IPC.QueuedOn(Table[s].WaitObject));
                }
                DiagChar('\n');
            }
            s = s + 1;
        }
        DiagPut("cpus (current idle queue):");
        int c = 0;
        while (c < SMP.CpuCount())
        {
            DiagChar(' ');
            DiagInt(CpuArea.Get(c, M12.Abi.PerCpu.PCPU_CURRENT)); DiagChar('/');
            DiagInt(CpuArea.Get(c, M12.Abi.PerCpu.PCPU_IDLE)); DiagChar('/');
            DiagInt(Scheduler.Info(3, c));
            c = c + 1;
        }
        DiagPut("\nnow ");
        DiagInt(Clock.NowMs());
        DiagPut(" ready ");
        DiagInt(Scheduler.ReadyCount());
        DiagPut(" sleeping ");
        DiagInt(Scheduler.SleepingCount());
        DiagPut(" bkl waits ");
        DiagInt(Bkl.Waits());
        DiagPut(" fs: server ");
        DiagInt(fsServerPid);
        DiagPut(" ring ");
        DiagInt(fsRingCount);
        DiagPut(" wbPending ");
        DiagInt(fsWbPending);
        DiagPut(" exitsPending ");
        DiagInt(FsExitsPending());
        DiagPut(" ipc pendingOverwrites ");
        DiagInt(IPC.PendingOverwrites());
        DiagPut("\n=== end\n");
    }
}
