namespace M12.Kernel;

/// <summary>
/// The one table of interrupt vectors - no subsystem picks a number of its
/// own (docs/EN/Interrupts.md, docs/EN/SmpPlan.md).
///   0x00-0x1F  CPU exceptions (isr.asm)
///   0x20-0x37  device lines: line L = DeviceBase + L (InterruptController,
///              lines 0-23: irq.asm, idt.asm)
///   0x38       MSI sync IPI (X64/SMP/MSI.cs) - of a LOWER priority class (0x3)
///              than every message (0x4-0x7), which is what it is for
///   0x39-0x3F  reserved
///   0x40-0x7F  message-signaled interrupts: 64 vectors (X64/SMP/MSI.cs)
///   0x80       the native syscall gate (int 0x80, DPL 3)
///   0x81-0xFA  reserved for the kernel
///   0xFB       TLB shootdown IPI   (SMP)
///   0xFC       local APIC timer    (SMP: per-CPU tick / TSC deadline)
///   0xFD       reschedule IPI      (SMP)
///   0xFE       reserved
///   0xFF       local APIC spurious (no EOI - spurious_isr_stub)
/// The constants are mirrored in irq.asm / idt.asm where those install stubs.
/// </summary>
public static class InterruptVectors
{
    public const int DeviceBase = 0x20;
    public const int MsiSync = 0x38;
    public const int MsiBase = 0x40;
    public const int MsiCount = 64;
    public const int Syscall = 0x80;
    public const int TlbShootdown = 0xFB;
    public const int LocalTimer = 0xFC;
    public const int Reschedule = 0xFD;
    public const int Spurious = 0xFF;
}
