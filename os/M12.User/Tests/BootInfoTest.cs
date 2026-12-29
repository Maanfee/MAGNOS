namespace M12.User;

/// `test bootinfo`: what the kernel made of the loader's
/// boot information (SYS_SERVICE SVC_BOOTINFO) - UEFI only:
///   the Magnos EFI loader started the kernel (tag 2 "Magnos ...": the only
///     loader - no BIOS, no GRUB; it enters the kernel in 64-bit mode);
///   every boot module still has the bytes it had when the boot info was
///     read (a checksum each) - after the APs started: under OVMF GRUB EFI
///     put one (init) across the AP trampoline's page; one there is moved off
///     first (Multiboot.MoveModulesOff - how many were moved is printed);
///   the RSDP came from the loader's copy (Multiboot2 tag 14/15 - the only
///     place it is taken from);
///   the frame table lies whole in RAM the memory map calls available, on no
///     module (OVMF keeps ACPI NVS ranges at 8 - 9 MB).
/// </summary>
public static partial class Test
{
    private static int BootInfo(int what)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_BOOTINFO, what, 0);
    }

    private static void RunBootInfoTest()
    {
        int mods = BootInfo(M12.Abi.SyscallABI.BOOTINFO_MODULES);
        int moved = BootInfo(M12.Abi.SyscallABI.BOOTINFO_MOVED);
        int changed = BootInfo(M12.Abi.SyscallABI.BOOTINFO_CHANGED);
        int rsdp = BootInfo(M12.Abi.SyscallABI.BOOTINFO_RSDP);
        int table = BootInfo(M12.Abi.SyscallABI.BOOTINFO_FRAMETABLE);
        int fb = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_TYPE, 0);
        int loader = BootInfo(M12.Abi.SyscallABI.BOOTINFO_LOADER);
        Console.WriteLine("bootinfo: loaded by {0} (2 the Magnos EFI loader)", loader);
        Console.WriteLine("bootinfo: {0} modules, {1} moved off a kernel page, {2} changed since boot; RSDP from {3} (1 the loader); frame table in RAM {4}; framebuffer type {5}",
            mods, moved, changed, rsdp, table, fb);
        if (loader != 2)
            TestVerdict.Fail("bootinfo: not the Magnos EFI loader's boot information (Multiboot2 tag 2): {0}", loader);
        else if (mods < 1)
            TestVerdict.Fail("bootinfo: no boot modules ({0})", mods);
        else if (changed != 0)
            TestVerdict.Fail("bootinfo: {0} module(s) changed since the boot info was read", changed);
        else if (rsdp != 1)
            TestVerdict.Fail("bootinfo: the RSDP not from the loader's copy ({0})", rsdp);
        else if (table != 1)
            TestVerdict.Fail("bootinfo: the frame table is not whole in available RAM, or lies on a module");
        else
            TestVerdict.Pass("bootinfo (loader {2}; {0} modules unchanged, {1} moved off the AP trampoline's page; RSDP from the loader's copy; frame table in RAM)", mods, moved, loader);
    }
}
