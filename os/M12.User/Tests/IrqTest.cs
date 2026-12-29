namespace M12.User;

/// <summary>
/// `test irq`: the interrupt lines (kernel X64/SMP/InterruptController.cs)
/// through PI_IRQ - the local APIC + I/O APIC are in use (the MADT has them),
/// each line has the route its ISA override / bus gives it, and EVERY line is
/// masked: devices interrupt by message only (MSI / MSI-X, `test msi`) - no
/// line (INTx) is given to anyone, the PIT's (the tick is the
/// local APIC's TSC-deadline timer) and the old PS/2 keyboard's neither. No
/// line ever delivered an interrupt, none comes while the test waits, and no
/// KLock slot was ever re-taken by its holder (KLock.Nested).
/// Line 11's trigger and polarity are what the firmware's MADT says: level
/// on QEMU (an override); most real computers have no override for it
/// (edge, active high - the ISA default).
/// </summary>
public static partial class Test
{
    private static int IrqInfo(int what, int line)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_IRQ, what, line);
    }

    private const int IoEntryLow = 1 << 13, IoEntryLevel = 1 << 15, IoEntryMasked = 1 << 16;

    /// <summary>1 on QEMU: one of its own PCI devices is listed (vendor 1b36,
    /// or 1234: its display) - the tests know that board's layout.</summary>
    private static int QemuBoard()
    {
        int n = Dev.Info(0, 9, 0);
        int d = 0;
        while (d < n)
        {
            int vendor = Dev.Info(d, 1, 0) & 0xFFFF;
            if (vendor == 0x1B36 || vendor == 0x1234)
                return 1;
            d = d + 1;
        }
        return 0;
    }

    private static void RunIrqTest()
    {
        PxBegin();
        PxEq(1, IrqInfo(0, 0), 1);                                   // APIC mode
        PxEq(20, IrqInfo(9, 0), 1);                                  // the local APIC in x2APIC mode
        PxEq(2, IrqInfo(6, 0) >= 1 ? 1 : 0, 1);                      // an I/O APIC
        PxEq(3, IrqInfo(7, 0) >= 1 ? 1 : 0, 1);                      // ISA overrides read

        // line 0, the ISA PIT's: routed (edge, vector 0x20) and masked
        int g0 = IrqInfo(3, 0);
        PxEq(4, g0 >= 0 ? 1 : 0, 1);
        int e0 = IrqInfo(5, 0);
        PxEq(6, e0 & 0xFF, 0x20);
        PxEq(7, e0 & (IoEntryMasked | IoEntryLevel), IoEntryMasked);
        // its override moved it off its own pin: ISA line 2 (the cascade) has none
        if (g0 != 0)
            PxEq(8, IrqInfo(3, 2), -1);

        // line 11, a PCI line on PCs: masked, trigger and polarity the MADT's
        // (QEMU has a level override for it)
        int e11 = IrqInfo(5, 11);
        int f11 = IrqInfo(4, 11);
        PxEq(12, e11 & 0xFF, 0x2B);
        PxEq(13, e11 & (IoEntryMasked | IoEntryLevel | IoEntryLow),
            IoEntryMasked | ((f11 & 1) != 0 ? IoEntryLevel : 0) | ((f11 & 2) != 0 ? IoEntryLow : 0));
        if (QemuBoard() != 0)
            PxEq(21, f11 & 1, 1);

        // every routable line: its vector, masked, nothing ever came on it
        int routed = 0;
        int masked = 0;
        int fired = 0;
        int l = 0;
        while (l < 24)
        {
            if (IrqInfo(3, l) >= 0)
            {
                routed = routed + 1;
                int e = IrqInfo(5, l);
                if ((e & IoEntryMasked) != 0 && (e & 0xFF) == 0x20 + l)
                    masked = masked + 1;
            }
            fired = fired + IrqInfo(1, l);
            l = l + 1;
        }
        PxEq(14, routed >= 16 ? 1 : 0, 1);
        PxEq(15, masked, routed);
        PxEq(16, fired, 0);

        // nothing comes on a line while the TSC-deadline timer ticks on
        int s0 = IrqInfo(2, 0);
        int k0 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 22, 0);
        Sys.Sleep(200);
        int k1 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 22, 0);
        PxEq(17, k1 - k0 >= 190 ? 1 : 0, 1);
        PxEq(18, IrqInfo(2, 0), s0);
        // no kernel lock was ever taken again by its holder (an SMP deadlock
        // in waiting - Core/KLock.cs), after a boot's worth of interrupts and notifications
        PxEq(19, IrqInfo(8, 0), 0);

        if (pxBad == 0)
            TestVerdict.Pass("irq (local APIC + I/O APIC: ISA overrides, PIT line GSI {0} at 0x20, every one of {1} lines masked - devices by message only, none ever fired, no strays; {2} checks)", g0, routed, pxChecks);
        else
            TestVerdict.Fail("irq: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
    }
}
