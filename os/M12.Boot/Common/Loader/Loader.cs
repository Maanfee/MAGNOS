using System.Runtime.InteropServices;
using M12.Boot.Uefi;
using M12.Boot.X64;

namespace M12.Boot;

/// <summary>
/// The Magnos EFI loader - \EFI\BOOT\BOOTX64.EFI, the only boot path (no
/// BIOS, no GRUB). Compiled
/// by M12AOT --target magnos-efi, linked to PE32+ by
/// build.sh. Its entry, efi_main, is Main.
///
/// Loads Magnos on a UEFI computer and enters the kernel in 64-bit long mode
/// (its ELF entry, boot.asm _start) with its boot information in the
/// Multiboot2 tag format (eax the Multiboot2 magic, rbx the information):
///   1. the files from the volume it was started from (the EFI System
///      Partition = the Magnos volume): the list is \BOOT\MAGNOS.CFG
///      (BootConfig);
///   2. the kernel at its physical addresses (KernelImage);
///   3. the modules: each in pages below 2 GiB (BootLimit: the kernel keeps
///      module and boot information addresses in 32-bit signed integers -
///      Multiboot.cs; one page short of it, and each end checked -
///      ModuleFits), allocated from the top (never the AP trampoline's low
///      page); at most BootConfig.MaxModules;
///   4. root=: the volume's FAT serial for the command line's $bootvol - a
///      $bootvol whose serial cannot be read stops the boot;
///   5. the boot information (BootInfo);
///   6. ExitBootServices with the map's key (the map read again and the tag
///      rebuilt if the key went stale - no allocation in between), then
///      interrupts off and a jump to the kernel's entry - the firmware's long
///      mode, page tables and stack as they are. 5-level paging on is refused
///      before (Arch.PagingUsable).
/// Errors before ExitBootServices: a line on the screen, 10 s, back to the
/// firmware (EFI_LOAD_ERROR). After it nothing can fail.
/// </summary>
public static unsafe class Loader
{
    /// <summary>The highest address (last byte) of what the kernel is handed:
    /// modules and the boot information below 2 GiB (the kernel's int
    /// addresses). One page short of 2 GiB: a module's tag holds its END,
    /// exclusive - a file filling the page just under 2 GiB would end at
    /// 0x80000000, negative as the kernel's int. With this limit every end is
    /// at most 0x7FFFF000; ModuleFits checks it.</summary>
    public const ulong BootLimit = 0x7FFFEFFFUL;
    /// <summary>The largest end (exclusive) the kernel takes.</summary>
    const ulong BootEndMax = 0x7FFFFFFFUL;

    public static EfiSystemTable* ST;
    public static EfiBootServices* BS;

    /// <summary>1 iff [at, at + size) ends where the kernel's 32-bit signed int holds it.</summary>
    static int ModuleFits(ulong at, ulong size) => at <= BootEndMax && size <= BootEndMax - at ? 1 : 0;

    /// <summary>EFI_STATUS efi_main(EFI_HANDLE image, EFI_SYSTEM_TABLE *systemTable).</summary>
    [UnmanagedCallersOnly(EntryPoint = "efi_main")]
    public static ulong Main(ulong image, ulong systemTable)
    {
        ST = (EfiSystemTable*)systemTable;
        BS = (EfiBootServices*)ST->BootServices;
        Efi.Call(BS->SetWatchdogTimer, 0, 0, 0, 0, 0);
        Screen.Print("Magnos loader\n");

        // the configuration's text, on this frame for the whole run
        byte* cfgArea = stackalloc byte[BootConfig.PathMax + BootConfig.ArgsMax + BootConfig.MaxModules * BootConfig.PathMax];
        BootConfig.KernelPath = cfgArea;
        BootConfig.KernelArgs = cfgArea + BootConfig.PathMax;
        BootConfig.ModPaths = cfgArea + BootConfig.PathMax + BootConfig.ArgsMax;

        byte* guid = stackalloc byte[16];
        EfiLoadedImage* li = null;
        ulong s = Efi.Call(BS->HandleProtocol, image, (ulong)EfiGuid.LoadedImage(guid), (ulong)&li, 0, 0);
        if (s != EfiStatus.Success)
            return Screen.Fail("no loaded image protocol", s);
        EfiSimpleFileSystem* fs = null;
        s = Efi.Call(BS->HandleProtocol, li->DeviceHandle, (ulong)EfiGuid.SimpleFileSystem(guid), (ulong)&fs, 0, 0);
        if (s != EfiStatus.Success)
            return Screen.Fail("no file system on the boot volume", s);
        EfiFileProtocol* root = null;
        s = Efi.Call(fs->OpenVolume, (ulong)fs, (ulong)&root, 0, 0, 0);
        if (s != EfiStatus.Success)
            return Screen.Fail("cannot open the boot volume", s);
        Files.Root = root;
        BootConfig.ReadVolumeSerial(li->DeviceHandle);

        ulong cfgSize = 0;
        ulong cfg = Files.Load("/BOOT/MAGNOS.CFG", &cfgSize, Files.MaxConfig, 1, EfiAlloc.LoaderData);
        if (cfg == 0)
            return EfiStatus.LoadError;
        if (BootConfig.Parse((byte*)cfg, cfgSize) == 0)
        {
            if (BootConfig.BadLine != null)
            {
                byte* line = stackalloc byte[48];
                byte* bad = BootConfig.BadLine;
                byte* cfgEnd = (byte*)cfg + cfgSize;
                int n = 0;
                while (n < 47 && bad + n < cfgEnd && bad[n] != '\n' && bad[n] != '\r')
                    n++;
                Mem.Copy(line, bad, (ulong)n);
                line[n] = 0;
                if (BootConfig.TooLong != 0)
                    return Screen.Fail("/BOOT/MAGNOS.CFG: a path or the kernel's arguments too long:", line, 0);
                if (BootConfig.NoPath != 0)
                    return Screen.Fail("/BOOT/MAGNOS.CFG: a kernel or module line without a path:", line, 0);
                return Screen.Fail("/BOOT/MAGNOS.CFG: not a kernel / module line:", line, 0);
            }
            return Screen.Fail("/BOOT/MAGNOS.CFG: no kernel or no module line", 0);
        }
        if (BootConfig.NeedsBootVol() != 0 && BootConfig.VolSerialKnown == 0)
            return Screen.Fail("cannot read the boot volume's FAT serial for $bootvol (root=)", 0);

        ulong ksize = 0;
        ulong kfile = Files.Load(BootConfig.KernelPath, &ksize, Files.MaxKernel, 0, EfiAlloc.LoaderData);
        if (kfile == 0 || KernelImage.Place((byte*)kfile, ksize) == 0)
            return EfiStatus.LoadError;

        ulong* modAt = stackalloc ulong[BootConfig.MaxModules];
        ulong* modSize = stackalloc ulong[BootConfig.MaxModules];
        for (int i = 0; i < BootConfig.ModCount; i++)
        {
            modAt[i] = Files.Load(BootConfig.ModPath(i), &modSize[i], Files.MaxModule, 1, EfiAlloc.LoaderData);
            if (modAt[i] == 0)
                return EfiStatus.LoadError;
            if (ModuleFits(modAt[i], modSize[i]) == 0)
                return Screen.Fail("a module ends past 2 GiB (the kernel keeps its end as a 32-bit signed int):", BootConfig.ModPath(i), modAt[i] + modSize[i]);
        }

        // 5-level paging: the kernel's entry cannot leave it (see the top)
        ulong cr4 = 0;
        if (M12.Boot.X64.Arch.PagingUsable(&cr4) == 0)
            return Screen.Fail("5-level paging is on (CR4.LA57); Magnos uses 4-level page tables", cr4);

        // the boot information
        ulong mb = BootLimit;
        s = Efi.Call(BS->AllocatePages, EfiAlloc.MaxAddress, EfiAlloc.LoaderData, BootInfo.Pages, (ulong)&mb, 0);
        if (s != EfiStatus.Success)
            return Screen.Fail("no memory for the boot information", s);
        BootInfo.Mbi = (byte*)mb;
        Mem.Fill(BootInfo.Mbi, 0, BootInfo.Pages * 4096);
        BootInfo.Len = 8;
        byte* cmd = stackalloc byte[300];
        BootConfig.BuildCmdLine(cmd, 300);
        BootInfo.TagString(1, cmd);
        BootInfo.TagString(2, "Magnos EFI loader 1.2.0");
        for (int i = 0; i < BootConfig.ModCount; i++)
            BootInfo.TagModule(modAt[i], modSize[i], BootConfig.ModPath(i));
        BootInfo.TagFramebuffer();
        BootInfo.TagEfiSystemTable(systemTable);
        BootInfo.TagAcpi();

        // the memory map last: read, tag, ExitBootServices - read again if the
        // key went stale (the map buffer is big enough: no allocation between)
        ulong mapSize = 0, key = 0, descSize = 0;
        uint descVer = 0;
        Efi.Call(BS->GetMemoryMap, (ulong)&mapSize, 0, (ulong)&key, (ulong)&descSize, (ulong)&descVer);
        ulong mapCap = mapSize + 64 * 64;
        ulong mapBuf = BootLimit;
        s = Efi.Call(BS->AllocatePages, EfiAlloc.MaxAddress, EfiAlloc.LoaderData, (mapCap + 4095) / 4096, (ulong)&mapBuf, 0);
        if (s != EfiStatus.Success)
            return Screen.Fail("no memory for the memory map", s);
        uint mmapAt = BootInfo.Len;
        Screen.Print("Magnos loader: starting the kernel\n");
        for (int tries = 0; tries < 4; tries++)
        {
            mapSize = mapCap;
            s = Efi.Call(BS->GetMemoryMap, (ulong)&mapSize, mapBuf, (ulong)&key, (ulong)&descSize, (ulong)&descVer);
            if (s != EfiStatus.Success || descSize == 0)
                return Screen.Fail("cannot read the memory map", s);
            if (16 + (mapSize / descSize) * 24 + 8 > (ulong)BootInfo.Pages * 4096 - mmapAt)
                return Screen.Fail("the memory map does not fit the boot information", mapSize);
            BootInfo.Len = mmapAt + BootInfo.TagMemoryMap(mmapAt, (byte*)mapBuf, mapSize, descSize);
            BootInfo.Finish();
            s = Efi.Call(BS->ExitBootServices, image, key, 0, 0, 0);
            if (s == EfiStatus.Success)
                Cpu.EnterKernel(KernelImage.Entry, (ulong)BootInfo.Mbi);   // never returns
        }
        return Screen.Fail("ExitBootServices kept failing", s);
    }
}
