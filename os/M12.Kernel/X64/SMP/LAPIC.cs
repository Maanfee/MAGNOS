using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The local APIC, in x2APIC mode only (M12's platform: no xAPIC MMIO path).
/// Every register is an MSR: 0x800 + (xAPIC offset >> 4) - the ID is the
/// full 32-bit x2APIC ID, the ICR one 64-bit MSR (destination in the high
/// half, no delivery-status polling), EOI a write of 0 to its MSR. Enabled
/// through IA32_APIC_BASE: EN (bit 11) then EXTD (bit 10). A CPU without
/// x2APIC (CPUID.1:ECX bit 21) leaves the LAPIC not ready: there is no
/// fallback - the 8259 PICs are only masked (InterruptController), and the
/// boot stops at the timer (TSC-deadline only, Timer.cs).
///
/// Used now: enable + TPR + LINT0 mask (UseIoApic), EOI, the ID. Kept for
/// SMP (docs/EN/SmpPlan.md): INIT / SIPI / fixed IPIs and the timer
/// (the timer: TSC-deadline mode only - Timer.cs).
/// Vector numbers: InterruptVectors.
///
/// Note: with no interrupt remapping the I/O APIC's 8-bit destination
/// reaches x2APIC IDs 0-255 only.
/// </summary>
public static class LAPIC
{
    private const int MsrApicBase = 0x1B;
    private const long ApicBaseEnable = 1L << 11;
    private const long ApicBaseX2 = 1L << 10;

    private const int MsrId = 0x802;
    private const int MsrTpr = 0x808;
    private const int MsrEoi = 0x80B;
    private const int MsrSvr = 0x80F;
    private const int MsrIcr = 0x830;
    private const int MsrLvtTimer = 0x832;
    private const int MsrLvtLint0 = 0x835;
    private const int MsrTscDeadline = 0x6E0;           // IA32_TSC_DEADLINE

    private const int LvtTimerModeDeadline = 2 << 17;
    private const int LvtMasked = 1 << 16;

    private const int SvrApicEnable = 0x100;

    private const int IcrModeFixed = 0 << 8;
    private const int IcrModeNmi = 4 << 8;
    private const int IcrModeInit = 5 << 8;
    private const int IcrModeStartup = 6 << 8;
    private const int IcrLevelAssert = 1 << 14;
    private const int IcrTriggerLevel = 1 << 15;

    private static int ready;

    public static int IsReady()
    {
        return ready;
    }

    /// <summary>1 iff the CPU has an x2APIC (CPUID.1:ECX bit 21).</summary>
    public static int HasX2Apic()
    {
        if (((X64.Cpuid(1, 0, 2) >> 21) & 1) != 0)
            return 1;
        return 0;
    }

    /// <summary>Switch this CPU's local APIC to x2APIC mode and software-enable
    /// it (spurious vector InterruptVectors.Spurious). Not ready without x2APIC.</summary>
    public static void Initialize()
    {
        ready = 0;
        if (HasX2Apic() == 0)
        {
            Terminal.WriteLine("LAPIC: no x2APIC on this CPU - not used");
            return;
        }
        EnableOnThisCpu();
        ready = 1;
        Terminal.Write("LAPIC: x2APIC, BSP ID=");
        Terminal.Write(GetId());
        Terminal.WriteLine();
    }

    /// <summary>x2APIC mode + software enable on THIS CPU (each AP calls it too).</summary>
    public static void EnableOnThisCpu()
    {
        long b = X64.ReadMsr(MsrApicBase);
        if ((b & ApicBaseEnable) == 0)
        {
            b = b | ApicBaseEnable;
            X64.WriteMsr(MsrApicBase, b);
        }
        if ((b & ApicBaseX2) == 0)
            X64.WriteMsr(MsrApicBase, b | ApicBaseX2);
        long svr = X64.ReadMsr(MsrSvr);
        X64.WriteMsr(MsrSvr, (svr & ~0xFFL) | SvrApicEnable | InterruptVectors.Spurious);
    }

    /// <summary>This CPU's x2APIC ID, -1 when not ready.</summary>
    public static int GetId()
    {
        if (ready == 0)
            return -1;
        return (int)X64.ReadMsr(MsrId);
    }

    /// <summary>Device interrupts come from the I/O APIC from now on
    /// (InterruptController): accept every priority (TPR 0) and mask LINT0,
    /// the 8259 PICs' virtual-wire input. LINT1 (NMI) stays.</summary>
    public static void UseIoApic()
    {
        if (ready == 0)
            return;
        X64.WriteMsr(MsrTpr, 0);
        X64.WriteMsr(MsrLvtLint0, X64.ReadMsr(MsrLvtLint0) | LvtMasked);
    }

    /// <summary>End of interrupt for the vector in service.</summary>
    public static void SendEoi()
    {
        if (ready == 0)
            return;
        X64.WriteMsr(MsrEoi, 0);
    }

    // ---- IPIs (SMP) ----

    private static void SendIpi(int destApicId, int low)
    {
        if (ready == 0)
            return;
        // what the IPI announces is visible first: the write of the x2APIC ICR
        // is not serializing (was: none - the shootdown and the kicks relied on it)
        X64.StoreFence();
        X64.WriteMsr(MsrIcr, ((long)destApicId << 32) | (uint)low);
    }

    /// <summary>INIT IPI (level, assert): step 1 of starting an AP.</summary>
    public static void SendInit(int destApicId)
    {
        SendIpi(destApicId, IcrModeInit | IcrLevelAssert | IcrTriggerLevel);
    }

    /// <summary>INIT deassert (level, deassert): the MP start protocol's step
    /// after INIT. Current CPUs and KVM ignore it (the SDM: not used by
    /// Pentium 4 and later); sent for the CPUs that still need it.</summary>
    public static void SendInitDeassert(int destApicId)
    {
        SendIpi(destApicId, IcrModeInit | IcrTriggerLevel);
    }

    /// <summary>Startup IPI: the AP starts in real mode at startupPage * 4096
    /// (below 1 MB). Sent twice by the caller, per the MP spec.</summary>
    public static void SendStartup(int destApicId, int startupPage)
    {
        SendIpi(destApicId, IcrModeStartup | (startupPage & 0xFF));
    }

    /// <summary>An NMI: taken with interrupts off, too (Lockup).</summary>
    public static void SendNmi(int destApicId)
    {
        SendIpi(destApicId, IcrModeNmi);
    }

    /// <summary>A fixed IPI with vector (reschedule, TLB shootdown).</summary>
    public static void SendFixed(int destApicId, int vector)
    {
        SendIpi(destApicId, IcrModeFixed | (vector & 0xFF));
    }

    // ---- the timer: TSC-deadline mode only (docs/EN/SmpPlan.md stage 4) ----

    /// <summary>1 iff the CPU has the TSC-deadline timer (CPUID.1:ECX bit 24).</summary>
    public static int HasTscDeadline()
    {
        if (((X64.Cpuid(1, 0, 2) >> 24) & 1) != 0)
            return 1;
        return 0;
    }

    /// <summary>THIS CPU's timer in TSC-deadline mode, vector LocalTimer
    /// (not armed: ArmDeadline).</summary>
    public static void UseTscDeadline()
    {
        if (ready == 0)
            return;
        X64.WriteMsr(MsrLvtTimer, LvtTimerModeDeadline | InterruptVectors.LocalTimer);
    }

    /// <summary>One interrupt when the TSC reaches tsc (THIS CPU; a deadline
    /// already past fires at once).</summary>
    public static void ArmDeadline(long tsc)
    {
        X64.WriteMsr(MsrTscDeadline, tsc);
    }

    /// <summary>THIS CPU's timer off (masked, no deadline).</summary>
    public static void StopTimer()
    {
        if (ready == 0)
            return;
        X64.WriteMsr(MsrTscDeadline, 0);
        X64.WriteMsr(MsrLvtTimer, LvtMasked | InterruptVectors.LocalTimer);
    }
}
