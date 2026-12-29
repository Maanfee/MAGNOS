namespace M12.Kernel;

/// <summary>
/// Device memory for user-space drivers (SYS_MAP_DEVICE): maps a physical
/// device window - the graphics framebuffer, for DRV/FB.ELF (the console's text
/// page: SYS_CONSOLE CON_TEXT_PAGE, MapDeviceRange) - into the caller's mmap
/// window - the high one - as an ordinary VMA row tagged
/// PROT_DEVICE. Such a row is NOT RAM the process owns:
///   * its pages are never refcounted, freed or COW-shared (exit unmaps
///     only - FreeAllForProcess; fork does not inherit it - CloneAllForFork);
///   * munmap / mprotect refuse it (EINVAL);
///   * the VMA checker's rules hold as for any RW row (Writable, NX, no Cow).
/// </summary>
public static partial class VMA
{
    public const int PROT_DEVICE = 0x100;

    public static long MapDevice(long phys, int length)
    {
        if (length <= 0 || (phys & (Memory.FrameSize - 1)) != 0)
            return Capability.Fail(Capability.EINVAL);
        int rounded = (length + Memory.FrameSize - 1) & -Memory.FrameSize;
        if (rounded < length)
            return Capability.Fail(Capability.EINVAL);
        // Only the graphics framebuffer (DRV/FB.ELF draws the console's cells
        // there). The text page is not a physical window (0xB8000, the old VGA
        // text memory's address, is none):
        // SYS_CONSOLE CON_TEXT_PAGE maps it, and
        // 0xB8000 is EINVAL like any other non-device memory.
        // Each page its own type (Pat.FramebufferPageFlags: WB on RAM, else WC -
        // as the identity map has it, PciConfig); not at all when an identity
        // page could not be split at boot (PciConfig.FbRefused: a mapping
        // would give a page two types).
        if (TextPage.InFramebuffer(phys, rounded) != 0 && PciConfig.FbRefused == 0)
        {
            long at = MapDeviceRange(phys, length, FramebufferTypes);
            if (at >= 0)
                CountWcPages(phys, rounded);
            return at;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    // extraFlags for MapDeviceRange: each page Pat.FramebufferPageFlags
    private const int FramebufferTypes = -1;

    // a framebuffer mapping counted (Pat.WcMappings, SVC_BOOTINFO 13) if any
    // of its pages is WC
    private static void CountWcPages(long phys, int rounded)
    {
        long p = phys;
        while (p < phys + rounded)
        {
            if (Pat.FramebufferPageFlags(p) == Pat.WriteCombining4K)
            {
                Pat.WcMappings = Pat.WcMappings + 1;
                return;
            }
            p = p + Memory.FrameSize;
        }
    }

    /// <summary>
    /// Kernel side (Core/PCI.cs - a device's BAR, a DMA buffer): map
    /// [phys, phys + length) into the caller's mmap window as a PROT_DEVICE
    /// row, with extraFlags (Paging.CacheDisable | WriteThrough for device
    /// registers). The caller validated the range. The user address, or -1.
    /// </summary>
    public static long MapDeviceRange(long phys, int length, int extraFlags)
    {
        int pid = Process.MemOf(Process.GetCurrentId());   // a thread: its group's rows
        if (pid < 0 || pid >= Process.SlotCap)
            return Capability.Fail(Capability.EINVAL);
        long cr3 = Process.GetCr3(pid);
        if (cr3 == 0)
            return Capability.Fail(Capability.EINVAL);
        if (length <= 0 || (phys & (Memory.FrameSize - 1)) != 0)
            return Capability.Fail(Capability.EINVAL);
        int rounded = (length + Memory.FrameSize - 1) & -Memory.FrameSize;
        if (rounded < length)
            return Capability.Fail(Capability.EINVAL);

        EnsureRows(pid, 1);
        int baseSlot = VmaSlotIndex(pid, 0);
        // In the high window (the low mmap window, ~256 MB shared
        // with every other low mapping, before): the address is a whole nint
        // in every driver (Dev.Addr). FirstFitIn passes over the GC and the
        // sbrk heap's ranges.
        long start = FirstFitIn(baseSlot, rounded, AddressSpace.HighBase, AddressSpace.HighEnd);
        if (start < 0)
            return Capability.Fail(Capability.ENOMEM);
        int slot = -1;
        int i = 0;
        while (i < RowsPerProc && slot < 0)
        {
            if (VmaStart[baseSlot + i] < 0)
                slot = i;
            i = i + 1;
        }
        if (slot < 0)
            return Capability.Fail(Capability.ENOMEM);

        int flags = Paging.Present | Paging.User | Paging.Writable | Paging.NoExecute;
        if (extraFlags != FramebufferTypes)
            flags = flags | extraFlags;
        long page = start;
        while (page < start + rounded)
        {
            int f = flags;
            if (extraFlags == FramebufferTypes)
                f = flags | Pat.FramebufferPageFlags(phys + (page - start));
            if (AddressSpace.Map(cr3, page, phys + (page - start), f) != 0)
            {
                AddressSpace.UnmapRange(cr3, start, page);   // never frees: device frames
                return Capability.Fail(Capability.ENOMEM);
            }
            page = page + Memory.FrameSize;
        }
        VmaStart[baseSlot + slot] = start;
        VmaEnd[baseSlot + slot] = start + rounded;
        VmaProt[baseSlot + slot] = Process.PROT_READ | Process.PROT_WRITE | PROT_DEVICE;
        Normalize(baseSlot);
        Check(pid, OP_MMAP);
        return start;
    }

    /// <summary>Revoke a MapDeviceRange of process pid (its leader): the row
    /// at start goes and its pages are unmapped - never freed (device
    /// registers, or DMA frames Core/PCI.cs owns). 0, or -1 if pid has
    /// no device row starting there.</summary>
    public static int UnmapDeviceRange(int pid, long start)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return -1;
        long cr3 = Process.GetCr3(pid);
        int baseSlot = VmaSlotIndex(pid, 0);
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] == start && IsDeviceRow(idx) != 0)
            {
                if (cr3 != 0)
                    AddressSpace.UnmapRange(cr3, VmaStart[idx], VmaEnd[idx]);
                VmaStart[idx] = -1;
                VmaEnd[idx] = 0;
                VmaProt[idx] = 0;
                Normalize(baseSlot);
                return 0;
            }
            i = i + 1;
        }
        return -1;
    }

    /// <summary>[from, from + length) of the device row at start of the calling
    /// process is not mapped (PCI.MapBar: an MSI-X table and its pending bits
    /// are the kernel alone's - an access there is a fault).</summary>
    public static void PunchDeviceRange(long start, long from, int length)
    {
        int pid = Process.MemOf(Process.GetCurrentId());
        long cr3 = Process.GetCr3(pid);
        long a = start + (from & -Memory.FrameSize);
        long e = start + ((from + length + Memory.FrameSize - 1) & -Memory.FrameSize);
        int baseSlot = VmaSlotIndex(pid, 0);
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] == start && IsDeviceRow(idx) != 0)
            {
                if (e > VmaEnd[idx])
                    e = VmaEnd[idx];
                if (cr3 != 0 && a >= start && a < e)
                    AddressSpace.UnmapRange(cr3, a, e);
                return;
            }
            i = i + 1;
        }
    }

    /// <summary>1 if phys lies in a device window MapDevice may hand out.</summary>
    public static int IsDevicePhys(long phys)
    {
        if (phys >= TextPage.TextBase && phys < TextPage.TextBase + (long)M12.Abi.SyscallABI.CON_TEXT_PAGES * Memory.FrameSize || TextPage.InFramebuffer(phys, 1) != 0)
            return 1;
        if (PCI.IsDevicePhys(phys) != 0)       // a granted BAR, a DMA buffer
            return 1;
        return 0;
    }

    private static int IsDeviceRow(int idx)
    {
        if ((VmaProt[idx] & PROT_DEVICE) != 0)
            return 1;
        return 0;
    }

    /// <summary>1 if [addr, end) touches a device row of baseSlot's process.</summary>
    private static int TouchesDevice(int baseSlot, long addr, long end)
    {
        int i = 0;
        while (i < RowsPerProc)
        {
            int idx = baseSlot + i;
            if (VmaStart[idx] >= 0 && IsDeviceRow(idx) != 0 && addr < VmaEnd[idx] && end > VmaStart[idx])
                return 1;
            i = i + 1;
        }
        return 0;
    }
}
