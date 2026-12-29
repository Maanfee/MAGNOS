using X64 = M12.Arch.Common.X64;
using M12.Compiler.Core;

namespace M12.Kernel;

/// <summary>
/// An AP's first C# (docs/EN/SmpPlan.md stages 3 and 5), called by the
/// trampoline (ApTrampoline.asm) on the stack the BSP gave it, the kernel's
/// GDT and IDT loaded, interrupts off. It allocates nothing and prints
/// nothing (the heap and the console are the BSP's). Its local APIC goes to
/// x2APIC mode; the CPU checks it is the one the BSP is starting (its APIC
/// ID - a late answer to an earlier start is not) and moves its state
/// Starting -> Online with a compare-exchange: if the BSP already gave up on
/// it (Failed), the step fails and the CPU parks for good, interrupts off.
/// Online (stage 5): its own GDT and TSS (LoadGdtTss - RSP0 and the #DF
/// stack are its own), its timer, then the idle loop: work posted by
/// another CPU (SMP.Post, announced by a reschedule IPI) is run, else
/// sti + hlt. No process runs on an AP yet (stage 6).
/// </summary>
public static class ApEntry
{
    /// <summary>Copy the trampoline to AP_TRAMP_BASE (ApTrampoline.asm);
    /// its length.</summary>
    [Native(TargetArchitecture.X64, "m12_ap_trampoline_install")]
    public static extern int InstallTrampoline();

    /// <summary>This CPU's own GDT + TSS from its area (ApTrampoline.asm
    /// m12_cpu_load_gdt_tss).</summary>
    [Native(TargetArchitecture.X64, "m12_cpu_load_gdt_tss")]
    public static extern void LoadGdtTss(int area);

    public static void Run(int cpu)
    {
        if (cpu <= 0 || CpuArea.Area(cpu) == 0)
            Park();
        int area = CpuArea.Area(cpu);
        // GS.base = this CPU's area before any other C# (SMP.CurrentCpu,
        // the lock, the scheduler read it); KERNEL_GS_BASE = the user's 0
        X64.WriteMsr(SMP.MsrGsBase, area);
        X64.WriteMsr(SMP.MsrKernelGsBase, 0);
        LAPIC.EnableOnThisCpu();
        if (LAPIC.GetId() != SMP.ApicIdOf(cpu))
            Park();
        LoadGdtTss(area);
        Pat.InitThisCpu(cpu);               // the same page attribute table as the BSP's (X64/Pat.cs)
        Syscall.InitFastEntry();            // this CPU's `syscall` MSRs (EFER.SCE, STAR, LSTAR, FMASK)
        CpuArea.Set64(cpu, M12.Abi.PerCpu.PCPU_CR3, X64.ReadCR3());   // the kernel's: no process runs here (yet)
        CpuArea.Set(cpu, M12.Abi.PerCpu.PCPU_USERSPACES, 0);
        if (CpuArea.CompareExchangeState(cpu, M12.Abi.PerCpu.CPU_STARTING, M12.Abi.PerCpu.CPU_ONLINE) == 0)
        {
            SMP.NoteLate();                     // given up already: Failed stays
            Park();
        }
        Timer.StartOnThisCpu();
        // stage 6: a CPU of the scheduler - its idle loop takes processes
        // from its run queue (or steals), runs posted work, halts between
        Scheduler.IdleOnOwnStack();
    }

    private static void Park()
    {
        while (true)
        {
            X64.Cli();
            X64.Hlt();
        }
    }
}
