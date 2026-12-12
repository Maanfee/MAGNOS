namespace M12.Kernel;

public static class ELF
{
    public const int Mag0 = 0x7F, Mag1 = 0x45, Mag2 = 0x4C, Mag3 = 0x46, Class64 = 2, Data2LSB = 1, TypeExec = 2, TypeDyn = 3, MachineX86_64 = 62, PtLoad = 1, PtInterp = 3;
    private static int lastEntry, lastImageStart, lastImageEnd;
    // ET_DYN (PIE, static-pie, ld.so): every vaddr + lastBias; lastInterp*:
    // the PT_INTERP path (offset, bytes incl. the NUL) in the file, 0 = none
    private static int lastType, lastBias, lastInterpOff, lastInterpLen;
    public static int GetLastType() { return lastType; }
    public static int GetLastBias() { return lastBias; }
    public static int GetLastInterpOff() { return lastInterpOff; }
    public static int GetLastInterpLen() { return lastInterpLen; }
    // where the loaded image holds its own program headers (auxv AT_PHDR -
    // glibc finds PT_TLS through it), 0 if no PT_LOAD covers them
    private static int lastPhdrVa, lastPhnum;
    public static int GetLastPhdrVa() { return lastPhdrVa; }
    public static int GetLastPhnum() { return lastPhnum; }
    public static int GetLastEntry()
    {
        return lastEntry;
    }

    public static int GetLastImageStart()
    {
        return lastImageStart;
    }

    public static int GetLastImageEnd()
    {
        return lastImageEnd;
    }

    public static int Validate(int filePtr, int fileSize)
    {
        if (filePtr == 0 || fileSize < 64)
            return -1;
        if ((ElfImage.U32(filePtr) & 255) != Mag0)
            return -1;
        if ((ElfImage.U32(filePtr + 1) & 255) != Mag1)
            return -1;
        if ((ElfImage.U32(filePtr + 2) & 255) != Mag2)
            return -1;
        if ((ElfImage.U32(filePtr + 3) & 255) != Mag3)
            return -1;
        if ((ElfImage.U32(filePtr + 4) & 255) != Class64)
            return -1;
        if ((ElfImage.U32(filePtr + 5) & 255) != Data2LSB)
            return -1;
        int type = ElfImage.U32(filePtr + 16) & 0xFFFF;
        if (type != TypeExec && type != TypeDyn)
            return -1;
        lastType = type;
        if ((ElfImage.U32(filePtr + 18) & 0xFFFF) != MachineX86_64)
            return -1;
        return 0;
    }
    public static int ReadEntry(int filePtr)
    {
        int lo = ElfImage.U32(filePtr + 24);
        int hi = ElfImage.U32(filePtr + 28);
        if (hi != 0)
            return -1;
        lastEntry = lo + lastBias;
        return 0;
    }

    public static int ReadImageBounds(int filePtr, int fileSize)
    {
        // (high-dword check): e_phoff is Elf64_Off - a real 8-byte
        // field, even though this architecture only ever tracks/validates
        // 32-bit addresses (Memory.cs's own sub-4GB assumption - same one
        // Multiboot.cs's memory-map scan already checks explicitly).
        // Reading only the low dword (as every field access
        // below still does) silently truncates a real phoff >= 4GB into
        // whatever small value happens to sit in the low 32 bits - so a
        // crafted high dword can make every bounds check downstream pass
        // while `ph` actually points somewhere completely different. Reject
        // outright rather than operate on a truncated value.
        if (ElfImage.U32(filePtr + 36) != 0)
            return -1;
        int phoff = ElfImage.U32(filePtr + 32);
        int phentsize = ElfImage.U32(filePtr + 54) & 0xFFFF;
        int phnum = ElfImage.U32(filePtr + 56) & 0xFFFF;
        if (phentsize < 56 || phnum == 0 || phnum > 16)
            return -1;
        // (bounds hardening): validate the WHOLE program-header table
        // sits inside the loaded file BEFORE reading a single entry from it.
        // phnum*phentsize can't itself overflow (phnum<=16, phentsize<=0xFFFF
        // just above), but phoff is a raw, unbounded header field - without
        // this, a crafted phoff could point the `ph` reads below at
        // whatever memory happens to sit past the real end of the file
        // buffer, not at real program headers at all.
        int phTableSize = phnum * phentsize;
        if (phoff < 0 || phoff > fileSize || phTableSize > fileSize - phoff)
            return -1;
        lastPhdrVa = 0;
        lastPhnum = phnum;
        lastInterpOff = 0;
        lastInterpLen = 0;
        int minVa = 0, maxVa = 0, found = 0, i = 0;
        while (i < phnum)
        {
            int ph = filePtr + phoff + i * phentsize;
            if (ElfImage.U32(ph) == PtInterp)
            {
                int ioff = ElfImage.U32(ph + 8);
                int isz = ElfImage.U32(ph + 32);
                if (ElfImage.U32(ph + 12) != 0 || ElfImage.U32(ph + 36) != 0 || ioff < 0 || isz < 2 || isz > 256
                    || ioff > fileSize || isz > fileSize - ioff)
                    return -1;
                lastInterpOff = ioff;
                lastInterpLen = isz;
            }
            if (ElfImage.U32(ph) == PtLoad)
            {
                // (high-dword check): p_vaddr/p_memsz are also Elf64_*
                // fields - same reasoning as e_phoff's check above.
                if (ElfImage.U32(ph + 20) != 0 || ElfImage.U32(ph + 44) != 0)
                    return -1;
                int vaddr = ElfImage.U32(ph + 16) + lastBias; int memsz = ElfImage.U32(ph + 40);
                // (bounds hardening): check against the REAL allowed
                // image window (AddressSpace.UserImageBase/UserImageLimit -
                // the exact bound IsValidImageRegion enforces on the
                // aggregate range later) instead of merely "doesn't overflow
                // int32". Rejecting a single out-of-window segment here,
                // before any arithmetic on it, is strictly tighter than
                // catching it only after minVa/maxVa are aggregated across
                // every segment - and since UserImageBase is a small fixed
                // positive constant, this subtraction can't overflow either
                // (vaddr is already known >= UserImageBase > 0 at this point).
                if (vaddr < AddressSpace.UserImageBase || memsz < 0 || memsz > AddressSpace.UserImageLimit - vaddr)
                    return -1;
                int poff = ElfImage.U32(ph + 8);
                int pfilesz = ElfImage.U32(ph + 32);
                if (ElfImage.U32(ph + 12) == 0 && phoff >= poff && phTableSize <= pfilesz && phoff - poff <= pfilesz - phTableSize)
                    lastPhdrVa = vaddr + (phoff - poff);
                int end = vaddr + memsz;
                if (found == 0)
                {
                    minVa = vaddr;
                    maxVa = end;
                    found = 1;
                }
                else
                {
                    if (vaddr < minVa) minVa = vaddr;
                    if (end > maxVa)
                        maxVa = end;
                }
            }
            i = i + 1;
        }
        if (found == 0)
            return -1;
        lastImageStart = minVa & -4096; lastImageEnd = (maxVa + 4095) & -4096;
        return 0;
    }

    /// <summary>Validate + bounds + entry of an image; an ET_DYN one (a
    /// PIE, a static-pie) loads at the start of the user image window.</summary>
    public static int Probe(int filePtr, int fileSize)
    {
        return ProbeAt(filePtr, fileSize, AddressSpace.UserImageBase);
    }

    /// <summary>Probe with an ET_DYN image loaded at `dynBias` (an ET_EXEC
    /// keeps its own addresses). Every Get* afterwards is the biased value.</summary>
    public static int ProbeAt(int filePtr, int fileSize, int dynBias)
    {
        lastBias = 0;
        if (Validate(filePtr, fileSize) != 0)
            return -1;
        if (lastType == TypeDyn)
        {
            if ((dynBias & 4095) != 0)
                return -1;
            lastBias = dynBias;
        }
        if (ReadEntry(filePtr) != 0)
            return -1;
        if (ReadImageBounds(filePtr, fileSize) != 0) 
            return -1;
        return 0;
    }
}
