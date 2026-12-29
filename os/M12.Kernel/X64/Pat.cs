using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// The page attribute table (IA32_PAT, MSR 0x277): one
/// entry made write-combining, for the graphics framebuffer (the screen driver
/// writes it pixel by pixel - Drivers/Framebuffer.cs; UC makes every store its own bus
/// write, WC combines them into bursts).
///
/// A page's memory type is PAT entry PAT * 4 + PCD * 2 + PWT (PAT = bit 7 of a
/// 4 KB PTE). The power-on table is WB, WT, UC-, UC, WB, WT, UC-, UC; only
/// entry 4 (PAT 1, PCD 0, PWT 0) changes, to WC - no mapping used entry 4
/// before (no page table entry sets bit 7 of a 4 KB page), so nothing changes
/// type under a running mapping, and the kernel's own entries (0: WB, 3: UC,
/// PCD | PWT) mean what they did. Every CPU gets the same table (Intel SDM vol.
/// 3 12.12.4: the PAT must be the same on all processors): the BSP at boot
/// (Kernel.Init), each AP before it runs anything else (ApEntry.Run); each
/// reads its value back (State).
///
/// The framebuffer is mapped WC only into the screen driver (VMA.MapDevice);
/// the kernel's identity map keeps the PCI hole UC (PciConfig: Paging.SetUncached)
/// - two uncached types, never WC beside a cacheable alias (which the SDM
/// forbids: WC writes do not look into the caches). A framebuffer outside the
/// hole (a 64-bit BAR above 4 GiB) has its identity pages made UC too. Each
/// 4 KB page has its own type: a page that is RAM
/// (the memory map's available regions) is WB in the driver's mapping and in
/// the identity map; a 2 MB identity page holding RAM and device pages both is
/// split into 4 KB entries (Paging.SplitIdentity) - before, any RAM in those
/// 2 MB made the whole framebuffer WB (PciConfig, M12.CoreLib.FbCache).
/// Without PAT (CPUID.1:EDX bit 16 clear) the device pages are mapped UC
/// (PCD | PWT).
/// </summary>
public static class Pat
{
    public const int Msr = 0x277;
    // PA7..PA0 = UC(00) UC-(07) WT(04) WC(01) | UC(00) UC-(07) WT(04) WB(06)
    public const long Value = 0x0007040100070406L;
    public const int WriteCombining4K = 0x80;    // PTE bit 7 (4 KB page): entry 4

    public static int Supported;
    private static int[] readBack;               // per CPU: 1 = its PAT read back as Value
    public static int WcMappings;                // framebuffer mappings made WC (SVC_BOOTINFO 13)

    /// <summary>This CPU's PAT set to Value and read back (cpu: its index).
    /// The BSP first (it decides Supported).</summary>
    public static void InitThisCpu(int cpu)
    {
        if (cpu == 0)
        {
            Supported = (X64.Cpuid(1, 0, 3) >> 16) & 1;
            readBack = new int[256];
        }
        if (Supported == 0 || cpu < 0 || cpu >= 256)
            return;
        X64.WriteMsr(Msr, Value);
        if (X64.ReadMsr(Msr) == Value)
            readBack[cpu] = 1;
    }

    /// <summary>-1 no PAT; 1 every CPU (the BSP and each one online) read its
    /// PAT back as Value; 0 one did not.</summary>
    public static int State()
    {
        if (Supported == 0)
            return -1;
        int n = SMP.CpuCount();
        int i = 0;
        while (i < n && i < 256)
        {
            if ((i == 0 || SMP.IsOnline(i) != 0) && readBack[i] == 0)
                return 0;
            i = i + 1;
        }
        return 1;
    }

    /// <summary>The page flags for the graphics framebuffer's 4 KB page at
    /// page: WB (0) if it is RAM - as the identity map has it (PciConfig,
    /// Paging.SplitIdentity) -, else WC (entry 4), or UC without PAT. Per page
    /// (not one type for the whole
    /// framebuffer: WB as soon as any of its 2 MB identity pages holds RAM).</summary>
    public static int FramebufferPageFlags(long page)
    {
        if (PciConfig.PageIsRam(page) != 0)
            return 0;
        if (Supported != 0 && readBack[0] != 0)
            return WriteCombining4K;
        return Paging.CacheDisable | Paging.WriteThrough;
    }
}
