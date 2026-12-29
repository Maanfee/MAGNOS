namespace M12.Boot;

/// <summary>ELF64 file header.</summary>
public struct Elf64Header
{
    public ulong Ident0;            // e_ident[0..7]: 7F 'E' 'L' 'F', class, data, version, ABI
    public ulong Ident1;
    public ushort Type;
    public ushort Machine;
    public uint Version;
    public ulong Entry;
    public ulong PhOff;
    public ulong ShOff;
    public uint Flags;
    public ushort EhSize, PhEntSize, PhNum, ShEntSize, ShNum, ShStrNdx;
}

/// <summary>ELF64 program header.</summary>
public struct Elf64ProgramHeader
{
    public uint Type;
    public uint Flags;
    public ulong Offset;
    public ulong VAddr;
    public ulong PAddr;
    public ulong FileSize;
    public ulong MemSize;
    public ulong Align;
}

/// <summary>
/// What the loader takes from the kernel's ELF before it writes one byte
/// (KernelImage.Place): every PT_LOAD segment whole inside the file and below
/// 4 GiB, its file bytes no more than its memory, program headers of 56
/// bytes, at least one segment with memory, the entry inside an executable
/// one; a little-endian ET_EXEC of ELF version 1 with a 64-byte header. No firmware call and no screen: the same code runs in the loader and
/// in LoaderElfTest (compiler/CompilerTests.Host, on the host CLR).
/// A PT_LOAD with MemSize 0 was passed over by the checks
/// but its FileSize bytes were still copied - from any offset to any address.
/// </summary>
public static unsafe class ElfCheck
{
    public const int Ok = 0;
    public const int NotElf = 1;            // no ELF64 header for this machine, or the headers past the file
    public const int PhEntSize = 2;         // e_phentsize is not 56
    public const int BadSegment = 3;        // a PT_LOAD segment out of the file, past 4 GiB, or FileSize > MemSize
    public const int TooManyRanges = 4;     // more than MaxRanges separate page ranges
    public const int NoLoad = 5;            // no PT_LOAD segment with memory
    public const int EntryOutside = 6;      // the entry is in no executable PT_LOAD segment
    public const int BadHeader = 7;         // not little-endian, not ELF version 1, e_ehsize not 64, not ET_EXEC

    public const int HeaderSize = 64;       // sizeof(Elf64Header)
    public const int PhSize = 56;           // sizeof(Elf64ProgramHeader)
    public const int MaxRanges = 16;
    public const ulong Limit = 0x100000000UL;   // segments below 4 GiB
    public const uint PtLoad = 1;
    public const ushort EtExec = 2;
    public const uint PfX = 1;

    public static Elf64ProgramHeader* Ph(byte* file, Elf64Header* eh, int i) => (Elf64ProgramHeader*)(file + eh->PhOff + (ulong)i * PhSize);

    /// <summary>The page range [a, b) added to the n ranges in lo / hi: merged
    /// with every range it touches, also with ranges it joins - A 0x1000-0x3000,
    /// B 0x5000-0x7000, then C 0x2000-0x6000 gives one range 0x1000-0x7000
    /// (C grew A and B each and left them overlapping, so
    /// the second AllocatePages found its pages taken and the boot stopped; the
    /// C loader did the same). The new count, or -1: more than max separate
    /// ranges.</summary>
    public static int AddRange(ulong* lo, ulong* hi, int n, int max, ulong a, ulong b)
    {
        int k = 0;
        while (k < n)
        {
            if (a <= hi[k] && b >= lo[k])
            {
                if (lo[k] < a) a = lo[k];
                if (hi[k] > b) b = hi[k];
                n = n - 1;                       // range k joins [a, b), which goes in at the end
                lo[k] = lo[n];
                hi[k] = hi[n];
                k = 0;                           // the grown range may touch one looked at already
            }
            else
                k = k + 1;
        }
        if (n >= max)
            return -1;
        lo[n] = a;
        hi[n] = b;
        return n + 1;
    }

    /// <summary>Check the ELF in [file, file + size) for `machine` and fill
    /// lo / hi (MaxRanges each) with the merged page ranges of its PT_LOAD
    /// segments, *count of them. Ok, or one of the codes above; *at = the
    /// segment's PAddr (BadSegment, TooManyRanges) or the entry (EntryOutside).
    /// A PT_LOAD with neither file bytes nor memory is passed over; every other
    /// one is placed, so only those go through Check (KernelImage copies the
    /// same ones: Loads).</summary>
    public static int Check(byte* file, ulong size, ushort machine, ulong* lo, ulong* hi, int* count, ulong* at)
    {
        *count = 0;
        *at = 0;
        Elf64Header* eh = (Elf64Header*)file;
        if (size < HeaderSize || file[0] != 0x7F || file[1] != 'E' || file[2] != 'L' || file[3] != 'F' || file[4] != 2
            || eh->Machine != machine
            || eh->PhOff > size || (ulong)eh->PhNum * PhSize > size - eh->PhOff)
            return NotElf;
        // the rest of the header: little-endian
        // (EI_DATA 1), ELF version 1 in e_ident and e_version, a 64-byte
        // header, an executable (ET_EXEC: the kernel is linked to fixed addresses)
        if (file[5] != 1 || file[6] != 1 || eh->Version != 1 || eh->EhSize != HeaderSize || eh->Type != EtExec)
            return BadHeader;
        if (eh->PhEntSize != PhSize)
            return PhEntSize;
        int n = 0;
        int entryIn = 0;
        for (int i = 0; i < eh->PhNum; i++)
        {
            Elf64ProgramHeader* ph = Ph(file, eh, i);
            if (Loads(ph) == 0)
                continue;
            if (ph->FileSize > ph->MemSize || ph->Offset > size || ph->FileSize > size - ph->Offset
                || ph->PAddr > Limit || ph->MemSize > Limit - ph->PAddr)
            {
                *at = ph->PAddr;
                return BadSegment;
            }
            if ((ph->Flags & PfX) != 0 && eh->Entry >= ph->PAddr && eh->Entry < ph->PAddr + ph->MemSize)
                entryIn = 1;
            ulong a = ph->PAddr & ~4095UL, b = (ph->PAddr + ph->MemSize + 4095) & ~4095UL;
            n = AddRange(lo, hi, n, MaxRanges, a, b);
            if (n < 0)
            {
                *at = ph->PAddr;
                return TooManyRanges;
            }
        }
        *count = n;
        if (n == 0)
            return NoLoad;
        if (entryIn == 0)
        {
            *at = eh->Entry;
            return EntryOutside;
        }
        return Ok;
    }

    /// <summary>1 iff ph is a PT_LOAD the loader places: one with memory or
    /// with file bytes (that one is refused: FileSize > MemSize).</summary>
    public static int Loads(Elf64ProgramHeader* ph)
    {
        return ph->Type == PtLoad && (ph->MemSize != 0 || ph->FileSize != 0) ? 1 : 0;
    }
}
