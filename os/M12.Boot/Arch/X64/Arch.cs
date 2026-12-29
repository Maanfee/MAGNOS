namespace M12.Boot.X64;

/// <summary>
/// What the loader asks of the CPU architecture (x64): the kernel ELF's
/// machine, the paging check before the jump, and the jump itself - the
/// kernel's entry contract (boot.asm _start: eax the Multiboot2 magic, rbx
/// the boot information, interrupts off, long mode, 4-level paging).
/// </summary>
public static class Arch
{
    /// <summary>ELF e_machine of the kernel: EM_X86_64.</summary>
    public const int ElfMachine = 62;

    /// <summary>The kernel's page tables are 4-level, and long mode cannot
    /// leave 5-level paging (CR4.LA57): 0 when it is on (the CR4 value in
    /// <paramref name="cr4"/>), else 1.</summary>
    public static unsafe int PagingUsable(ulong* cr4)
    {
        ulong v = (ulong)M12.Arch.Common.X64.ReadCR4();
        *cr4 = v;
        return (v & (1UL << 12)) != 0 ? 0 : 1;
    }

    /// <summary>After ExitBootServices: into the kernel, never back.</summary>
    public static void EnterKernel(ulong entry, ulong bootInfo) => Cpu.EnterKernel(entry, bootInfo);
}
