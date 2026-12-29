using M12.Boot;

// The EFI loader's check of the kernel's ELF (os/M12.Boot/Common/Loader/ElfCheck.cs),
// on the host CLR: the same source the loader is built
// from. Host only (M12.User.csproj leaves this file out, as Program.cs).
//   ELF-00  a good kernel (segments as M12.bin's: code R E, data, bss with
//           offset 1 and no file bytes, the kernel heap) is taken: 4 ranges
//   ELF-01  PT_LOAD MemSize 0, FileSize 1 (copied before the fix): refused
//   ELF-02  FileSize > MemSize: refused
//   ELF-03  Offset past the file: refused
//   ELF-04  e_phentsize 64: refused
//   ELF-05  no PT_LOAD (all PT_NOTE): refused
//   ELF-06  the entry in a data segment only: refused
//   ELF-07  a segment past 4 GiB: refused
//   ELF-08  a PT_LOAD with neither bytes nor memory is passed over
//   ELF-11..15 the header (P3): big-endian, e_ident version 0, e_version 2,
//           e_ehsize 52, ET_DYN: refused
static unsafe class LoaderElfTest
{
    const ushort X64 = 62;

    static void Put(byte[] f, int at, ulong v, int bytes)
    {
        for (int i = 0; i < bytes; i++)
            f[at + i] = (byte)(v >> (8 * i));
    }

    // a kernel of `n` program headers at 64; seg(i) fills header i
    static byte[] Kernel(int n, ulong entry, ushort phent = 56)
    {
        var f = new byte[0x4000];
        f[0] = 0x7F; f[1] = (byte)'E'; f[2] = (byte)'L'; f[3] = (byte)'F'; f[4] = 2; f[5] = 1; f[6] = 1;
        Put(f, 16, 2, 2);          // ET_EXEC
        Put(f, 18, X64, 2);
        Put(f, 20, 1, 4);          // e_version
        Put(f, 52, 64, 2);         // e_ehsize
        Put(f, 24, entry, 8);
        Put(f, 32, 64, 8);         // e_phoff
        Put(f, 54, phent, 2);
        Put(f, 56, (ulong)n, 2);
        return f;
    }

    static void Seg(byte[] f, int i, uint type, uint flags, ulong off, ulong addr, ulong filesz, ulong memsz)
    {
        int h = 64 + i * 56;
        Put(f, h, type, 4); Put(f, h + 4, flags, 4); Put(f, h + 8, off, 8);
        Put(f, h + 16, addr, 8); Put(f, h + 24, addr, 8); Put(f, h + 32, filesz, 8); Put(f, h + 40, memsz, 8); Put(f, h + 48, 16, 8);
    }

    static byte[] Good()
    {
        byte[] f = Kernel(4, 0x101050);
        Seg(f, 0, 1, 5, 0x400, 0x100000, 0x2000, 0x2000);          // code, R E
        Seg(f, 1, 1, 6, 0x2400, 0x103000, 0x800, 0x900);           // data RW
        Seg(f, 2, 1, 6, 1, 0x110000, 0, 0x18e240);                 // bss: offset 1, no file bytes (as ld writes it)
        Seg(f, 3, 1, 6, 1, 0x8000000, 0, 0x4000000);               // the kernel heap
        return f;
    }

    static int Run(byte[] f, out int count, out ulong at)
    {
        ulong* lo = stackalloc ulong[ElfCheck.MaxRanges];
        ulong* hi = stackalloc ulong[ElfCheck.MaxRanges];
        int n;
        ulong a;
        int r;
        fixed (byte* p = f)
            r = ElfCheck.Check(p, (ulong)f.Length, X64, lo, hi, &n, &a);
        count = n;
        at = a;
        return r;
    }

    /// <summary>The number of cases that went wrong (0 = all right).</summary>
    public static int RunAll()
    {
        int bad = 0;
        void Want(string name, byte[] f, int code, int ranges = -1)
        {
            int r = Run(f, out int n, out ulong at);
            if (r != code || (ranges >= 0 && n != ranges))
            {
                Console.WriteLine($"FAIL {name}: ElfCheck {r} (want {code}), {n} ranges (want {ranges}), at 0x{at:X}");
                bad++;
            }
        }
        Want("ELF-00 good kernel", Good(), ElfCheck.Ok, 4);
        byte[] f = Good(); Seg(f, 1, 1, 6, 0x2400, 0x7000000, 1, 0); Want("ELF-01 MemSize 0, FileSize 1", f, ElfCheck.BadSegment);
        f = Good(); Seg(f, 1, 1, 6, 0x2400, 0x103000, 0x900, 0x800); Want("ELF-02 FileSize > MemSize", f, ElfCheck.BadSegment);
        f = Good(); Seg(f, 1, 1, 6, 0x10000, 0x103000, 0x800, 0x900); Want("ELF-03 Offset past the file", f, ElfCheck.BadSegment);
        f = Good(); Seg(f, 1, 1, 6, 0x3C00, 0x103000, 0x800, 0x900); Want("ELF-03b bytes past the file's end", f, ElfCheck.BadSegment);
        f = Good(); Put(f, 54, 64, 2); Want("ELF-04 e_phentsize 64", f, ElfCheck.PhEntSize);
        f = Kernel(2, 0x101050); Seg(f, 0, 4, 4, 0x400, 0x100000, 0x20, 0x20); Seg(f, 1, 4, 4, 0x420, 0x100100, 0x20, 0x20); Want("ELF-05 no PT_LOAD", f, ElfCheck.NoLoad);
        f = Good(); Put(f, 24, 0x103010, 8); Want("ELF-06 entry in a data segment", f, ElfCheck.EntryOutside);
        f = Good(); Put(f, 24, 0x200000, 8); Want("ELF-06b entry in no segment", f, ElfCheck.EntryOutside);
        f = Good(); Seg(f, 3, 1, 6, 1, 0xFFFFF000, 0, 0x2000); Want("ELF-07 past 4 GiB", f, ElfCheck.BadSegment);
        f = Good(); Seg(f, 1, 1, 6, 0x9999999, 0xDEAD0000, 0, 0); Want("ELF-08 empty PT_LOAD passed over", f, ElfCheck.Ok, 3);
        f = Good(); f[1] = (byte)'X'; Want("ELF-09 not an ELF", f, ElfCheck.NotElf);
        f = Good(); Put(f, 56, 300, 2); Want("ELF-10 headers past the file", f, ElfCheck.NotElf);
        f = Good(); f[5] = 2; Want("ELF-11 big-endian", f, ElfCheck.BadHeader);
        f = Good(); f[6] = 0; Want("ELF-12 e_ident version 0", f, ElfCheck.BadHeader);
        f = Good(); Put(f, 20, 2, 4); Want("ELF-13 e_version 2", f, ElfCheck.BadHeader);
        f = Good(); Put(f, 52, 52, 2); Want("ELF-14 e_ehsize 52", f, ElfCheck.BadHeader);
        f = Good(); Put(f, 16, 3, 2); Want("ELF-15 ET_DYN", f, ElfCheck.BadHeader);
        return bad;
    }
}
