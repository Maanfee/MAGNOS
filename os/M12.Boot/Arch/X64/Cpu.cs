namespace M12.Boot.X64;

/// <summary>The jump to the kernel.</summary>
public static class Cpu
{
    /// <summary>The Multiboot2 magic: the boot information's format (boot.asm _start).</summary>
    const int Multiboot2Magic = 0x36D76289;

    /// <summary>The kernel's entry contract: interrupts off, eax the magic, rbx
    /// the boot information; the firmware's long mode, page tables and stack as
    /// they are. Never returns.</summary>
    public static void EnterKernel(ulong entry, ulong bootInfo)
    {
        M12.Arch.Common.X64.Cli();
        M12.Arch.Common.X64.Jump((long)entry, Multiboot2Magic, (long)bootInfo);
    }
}
