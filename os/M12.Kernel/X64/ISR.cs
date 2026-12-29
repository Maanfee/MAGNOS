namespace M12.Kernel;

/// <summary>
/// Software layer for CPU Exceptions (vectors 0-31).
/// The actual stubs and error-code handling are in idt.asm.
/// This class is currently only initialization and documentation;
/// later, Handle can be called from asm (like Timer.Tick).
/// </summary>
public static class ISR
{
    // Exception names for reference (currently just documentation;
    // the actual vector number printing is done in idt.asm because
    // we don't have string.Format / runtime string construction yet).
    //  0: Division By Zero
    //  1: Debug
    //  2: NMI
    //  3: Breakpoint
    //  4: Overflow
    //  5: Bound Range
    //  6: Invalid Opcode
    //  7: Device Not Available
    //  8: Double Fault          (+ error code)
    //  9: Coprocessor Segment
    // 10: Invalid TSS           (+ error code)
    // 11: Segment Not Present   (+ error code)
    // 12: Stack Fault           (+ error code)
    // 13: General Protection    (+ error code)
    // 14: Page Fault            (+ error code)
    // 15: Reserved
    // 16: x87 FPU
    // 17: Alignment Check       (+ error code)
    // 18: Machine Check
    // 19: SIMD Floating-Point
    // 20-31: Reserved / others

    public static void Initialize()
    {
        // The actual installation of handlers is done in idt_init (NASM).
        // Here we just announce that the ISR layer is ready.
        // In the future: register callbacks for Page Fault etc. from here.
        Terminal.WriteLine("ISR initialized (exception vectors 0-31).");
    }

    /// <summary>
    /// Possible future entry point from asm (m12_ISR_Handle).
    /// Not used yet because printing the vector in NASM is easier
    /// (runtime string construction limitation).
    /// </summary>
    public static void Handle(int vector, int errorCode)
    {
        // Later: for Page Fault (14), CR2 can be read and
        // delegated to Memory/Paging instead of panicking.
        Terminal.WriteLine("Unhandled CPU exception");
    }
}
