using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The interrupt lines - kept closed. Devices interrupt by message only (MSI /
/// MSI-X: X64/SMP/MSI.cs, Core/PCI.cs); no line is ever given to anyone
/// (the PCI lines - INTx, DEV_IRQ_BIND / DEV_IRQ_ACK - went the way
/// of the ISA ones, the PIT's and the PS/2 keyboard's, and of the 8259 PICs).
///
/// What is left is making sure a line can raise nothing: the 8259 pair is
/// masked (and LINT0, its virtual-wire input, at the local APIC - LAPIC.UseIoApic),
/// and every I/O APIC entry is routed masked (a firmware may leave one open).
/// The lines still have their vectors (VectorBase + L, irq.asm: irq_stub_L ->
/// OnLine): an interrupt that comes anyway - a masked entry cannot send one, so
/// it would be hardware not doing what it was told - is counted as a stray, its
/// entry masked again, and acknowledged.
///
/// Called with interrupts off (IRQ stubs) or before they are on (Initialize).
/// </summary>
public static class InterruptController
{
    public const int Lines = 24;
    public const int VectorBase = InterruptVectors.DeviceBase;
    public const int ModeNone = 0, ModeApic = 1;

    private static int mode;
    private static int[] lineGsi;        // [L] its GSI (APIC mode), -1 = not routable
    private static int[] lineLevel;      // [L] 1 = level-triggered (as routed - masked)
    private static int[] lineLow;        // [L] 1 = active low
    private static long[] lineCount;     // [L] interrupts that came on it anyway (strays)
    private static int strays;           // vectors / lines nobody handles

    public static int Mode()
    {
        return mode;
    }

    /// <summary>Close every line: the PICs masked, every I/O APIC entry routed
    /// masked. After ACPI and LAPIC; before interrupts are enabled.</summary>
    public static void Initialize()
    {
        lineGsi = new int[Lines];
        lineLevel = new int[Lines];
        lineLow = new int[Lines];
        lineCount = new long[Lines];
        MSI.Initialize();
        MaskLegacyPic();
        mode = ModeNone;
        if (LAPIC.IsReady() != 0 && IOAPIC.Initialize() > 0)
        {
            mode = ModeApic;
            LAPIC.UseIoApic();
            RouteApicLines();
            Terminal.Write("IRQ: local APIC + I/O APIC (");
            Terminal.Write(IOAPIC.Count());
            Terminal.WriteLine("), every line masked - devices by message (MSI / MSI-X)");
            return;
        }
        int l = 0;
        while (l < Lines)
        {
            lineGsi[l] = -1;
            l = l + 1;
        }
        Terminal.WriteLine("IRQ: no x2APIC + I/O APIC - no device interrupts (M12 needs both)");
    }

    // The 8259 pair is never used (docs/EN/SmpPlan.md stage 8): every input
    // masked - and its output, LINT0, is masked at the local APIC too
    // (LAPIC.UseIoApic) - so it can raise nothing, not even a spurious IRQ 7.
    private static void MaskLegacyPic()
    {
        X64.OutB(0x21, 0xFF);
        X64.OutB(0xA1, 0xFF);
    }

    // every line's entry: its ISA override's trigger / polarity (MADT), the PCI
    // ones level / active low - and masked, for good
    private static void RouteApicLines()
    {
        int bsp = LAPIC.GetId();
        int l = 0;
        while (l < Lines)
        {
            int gsi = l;
            if (l < 16)
            {
                gsi = ACPI.GetIsaGsi(l);
                int flags = ACPI.GetIsaFlags(l);
                // an ISA IRQ with no override of its own whose GSI another
                // IRQ was moved onto (GSI 2: the PIT's) has no pin left
                if (gsi == l && IsaGsiTaken(l) != 0)
                    gsi = -1;
                lineLow[l] = (flags & 3) == ACPI.IntiPolarityLow ? 1 : 0;
                lineLevel[l] = ((flags >> 2) & 3) == ACPI.IntiTriggerLevel ? 1 : 0;
            }
            else
            {
                lineLevel[l] = 1;
                lineLow[l] = 1;
            }
            if (gsi >= 0 && IOAPIC.HasGsi(gsi) == 0)
                gsi = -1;
            lineGsi[l] = gsi;
            if (gsi >= 0)
                IOAPIC.Route(gsi, VectorBase + l, EntryFlags(l) | IOAPIC.EntryMasked, bsp);
            l = l + 1;
        }
    }

    // 1 iff another ISA IRQ was overridden onto GSI g
    private static int IsaGsiTaken(int g)
    {
        int i = 0;
        while (i < 16)
        {
            if (i != g && ACPI.GetIsaGsi(i) == g)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    private static int EntryFlags(int l)
    {
        int f = 0;
        if (lineLevel[l] != 0)
            f = f | IOAPIC.EntryLevel;
        if (lineLow[l] != 0)
            f = f | IOAPIC.EntryActiveLow;
        return f;
    }

    private static int Valid(int l)
    {
        if (lineGsi == null || l < 0 || l >= Lines || lineGsi[l] < 0)
            return 0;
        return 1;
    }

    /// <summary>
    /// irq_stub_L (interrupts off): an interrupt on line l - which is masked and
    /// given to nobody. A stray: counted, the entry masked again, acknowledged.
    /// </summary>
    public static void OnLine(int l)
    {
        Bkl.HoldForEntry(5);                    // `test bkltop`: a device interrupt
        int flags = KLock.Acquire(KLock.Irq);
        strays = strays + 1;
        if (Valid(l) != 0)
        {
            lineCount[l] = lineCount[l] + 1;
            if (mode == ModeApic)
                IOAPIC.SetMasked(lineGsi[l], 1);
        }
        if (mode == ModeApic)
            LAPIC.SendEoi();
        KLock.Release(KLock.Irq, flags);
    }

    /// <summary>default_isr_stub (isr.asm): a vector nothing is installed
    /// for: a masked or spurious source - nothing to acknowledge.</summary>
    public static void OnStray()
    {
        strays = strays + 1;
    }

    /// <summary>PI_IRQ(what, line) - diagnostics for `test irq`: 0 the mode, 1
    /// interrupts on line l (strays), 2 strays in all, 3 l's GSI, 4 its entry's
    /// mode (bit 0 level, bit 1 active low; bit 2 on - never), 5 its I/O APIC
    /// entry (low word), 6 I/O APICs, 7 MADT overrides, 8 KLock nesting, 9 the
    /// local APIC ready, 13 - 17 messages (MSI.Info).</summary>
    public static int Info(int what, int l)
    {
        if (what == 0)
            return mode;
        if (what == 2)
            return strays;
        if (what == 6)
            return IOAPIC.Count();
        if (what == 7)
            return ACPI.GetOverrideCount();
        if (what == 8)
            return KLock.Nested();
        if (what == 9)
            return LAPIC.IsReady();
        if (what >= 13 && what <= 17)
            return MSI.Info(what - 13);         // message-signaled: vectors in use, strays, taken, retired, lost
        if (lineGsi == null || l < 0 || l >= Lines)
            return -1;
        if (what == 1)
            return (int)lineCount[l];
        if (what == 3)
            return lineGsi[l];
        if (what == 4)
            return lineLevel[l] | (lineLow[l] << 1);
        if (what == 5)
        {
            if (mode != ModeApic || lineGsi[l] < 0)
                return 0;
            return IOAPIC.EntryLow(lineGsi[l]);
        }
        return -1;
    }
}
