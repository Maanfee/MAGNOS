using M12.Boot.Uefi;
using M12.Boot.X64;

namespace M12.Boot;

/// <summary>
/// The kernel: an ELF64 for this architecture whose PT_LOAD segments are
/// placed at their physical addresses (AllocatePages AllocateAddress - a
/// place the firmware uses is an error, said on the screen), the rest of each
/// segment zeroed; loader CODE memory (a firmware that marks data memory
/// no-execute still runs the entry).
/// </summary>
public static unsafe class KernelImage
{
    public static ulong Entry;

    /// <summary>1 = placed (Entry set); 0 = an error, said on the screen.
    /// Nothing is allocated or written before ElfCheck took the whole file.</summary>
    public static int Place(byte* file, ulong size)
    {
        ulong* lo = stackalloc ulong[ElfCheck.MaxRanges];
        ulong* hi = stackalloc ulong[ElfCheck.MaxRanges];
        int n = 0;
        ulong at = 0;
        int why = ElfCheck.Check(file, size, M12.Boot.X64.Arch.ElfMachine, lo, hi, &n, &at);
        if (why != ElfCheck.Ok)
        {
            if (why == ElfCheck.NotElf)
                Screen.Fail("the kernel is not an x64 ELF", BootConfig.KernelPath, 0);
            else if (why == ElfCheck.BadHeader)
                Screen.Fail("the kernel is not a little-endian ELF executable of version 1", BootConfig.KernelPath, 0);
            else if (why == ElfCheck.PhEntSize)
                Screen.Fail("the kernel's program headers are not 56 bytes", BootConfig.KernelPath, 0);
            else if (why == ElfCheck.BadSegment)
                Screen.Fail("a kernel segment is not valid", BootConfig.KernelPath, at);
            else if (why == ElfCheck.TooManyRanges)
                Screen.Fail("the kernel has more than 16 separate segment ranges", BootConfig.KernelPath, at);
            else if (why == ElfCheck.NoLoad)
                Screen.Fail("the kernel has no segment to load", BootConfig.KernelPath, 0);
            else
                Screen.Fail("the kernel's entry is in no executable segment", BootConfig.KernelPath, at);
            return 0;
        }
        Elf64Header* eh = (Elf64Header*)file;
        EfiBootServices* bs = Loader.BS;
        for (int k = 0; k < n; k++)
        {
            ulong place = lo[k];
            ulong st = Efi.Call(bs->AllocatePages, EfiAlloc.Address, EfiAlloc.LoaderCode, (hi[k] - lo[k]) / 4096, (ulong)&place, 0);
            if (st != EfiStatus.Success)
            {
                Screen.Print("Magnos loader: the kernel's place ");
                Screen.PrintHex(lo[k]);
                Screen.Print(" - ");
                Screen.PrintHex(hi[k]);
                Screen.Print("\n");                 // Fail starts its own line
                Screen.Fail("is not free", st);
                return 0;
            }
            Mem.Fill((byte*)lo[k], 0, hi[k] - lo[k]);
        }
        for (int i = 0; i < eh->PhNum; i++)
        {
            Elf64ProgramHeader* ph = ElfCheck.Ph(file, eh, i);
            if (ElfCheck.Loads(ph) != 0 && ph->FileSize > 0)        // the segments ElfCheck took, no other
                Mem.Copy((byte*)ph->PAddr, file + ph->Offset, ph->FileSize);
        }
        Entry = eh->Entry;
        return 1;
    }
}
