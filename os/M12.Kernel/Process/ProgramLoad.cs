namespace M12.Kernel;

/// <summary>
/// A program image as the loader places it (spawn and execve alike):
///
///   * ET_EXEC: at its own addresses (the user image window);
///   * ET_DYN without PT_INTERP (a static-pie): at the start of the image
///     window - glibc relocates itself from AT_PHDR / _DYNAMIC;
///   * PT_INTERP (a dynamically linked program, PIE or not): the VFS server
///     stages the program AND its interpreter (the real glibc ld.so) in one
///     image (VOP_IMAGE's third argument = where the interpreter starts);
///     the interpreter (ET_DYN) goes at the next 2 MB boundary after the
///     program, inside the same image window - one window, so fork, exec and
///     exit treat both as the image. The CPU enters the interpreter; the
///     auxiliary vector tells it the program: AT_PHDR / AT_PHNUM / AT_ENTRY
///     of the program, AT_BASE = the interpreter's load address. ld.so then
///     does what a dynamic linker does on Linux - maps libc.so.6 & co.
///     (file mmap, MAP_FIXED), relocates, sets up TLS, runs constructors.
/// </summary>
public static partial class Process
{
    private static int plImageStart, plImageEnd;
    private static int plEntry;            // where the CPU starts (the interpreter's entry, if any)
    private static int plProgEntry;        // AT_ENTRY: the program's own entry
    private static int plPhdr, plPhnum;    // AT_PHDR / AT_PHNUM of the program
    private static int plBase;             // AT_BASE: the interpreter's load address, 0 = none
    private static int plMainSize, plMainBias;
    private static int plInterpPtr, plInterpSize, plInterpBias;

    private const int INTERP_ALIGN = 0x200000;

    /// <summary>Plan the staged image at buf (size bytes; the interpreter at
    /// buf + interpOff, 0 = none). 0, or the errno to fail with.</summary>
    private static int PlanProgram(int buf, int size, int interpOff)
    {
        plMainSize = size;
        if (interpOff > 0)
            plMainSize = interpOff;
        if (ELF.Probe(buf, plMainSize) != 0)
            return Capability.ENOEXEC;
        plMainBias = ELF.GetLastBias();
        plImageStart = ELF.GetLastImageStart();
        plImageEnd = ELF.GetLastImageEnd();
        plProgEntry = ELF.GetLastEntry();
        plEntry = plProgEntry;
        plPhdr = ELF.GetLastPhdrVa();
        plPhnum = ELF.GetLastPhnum();
        plBase = 0;
        plInterpPtr = 0;
        plInterpSize = 0;
        plInterpBias = 0;
        int wantsInterp = ELF.GetLastInterpLen();
        if (wantsInterp != 0 && interpOff <= 0)
            return Capability.ENOEXEC;              // nobody staged its interpreter
        if (interpOff > 0)
        {
            if (wantsInterp == 0 || (interpOff & 4095) != 0 || interpOff >= size)
                return Capability.ENOEXEC;
            plInterpPtr = buf + interpOff;
            plInterpSize = size - interpOff;
            plInterpBias = (plImageEnd + INTERP_ALIGN - 1) & -INTERP_ALIGN;
            if (ELF.ProbeAt(plInterpPtr, plInterpSize, plInterpBias) != 0 || ELF.GetLastType() != ELF.TypeDyn
                || ELF.GetLastInterpLen() != 0)
                return Capability.ENOEXEC;
            plEntry = ELF.GetLastEntry();
            plBase = plInterpBias;
            plImageEnd = ELF.GetLastImageEnd();
        }
        if (plImageEnd <= plImageStart || AddressSpace.IsValidImageRegion(plImageStart, plImageEnd) == 0)
            return Capability.ENOEXEC;
        return 0;
    }

    /// <summary>Map + copy the planned image(s) into destCr3: 0 or -1.</summary>
    private static int LoadPlanned(long destCr3, int buf)
    {
        int progEntryInImage = plEntry;
        if (plBase != 0)
            progEntryInImage = plProgEntry;
        if (LoadElfIntoAs(destCr3, buf, plMainSize, progEntryInImage, plMainBias) != 0)
            return -1;
        if (plBase != 0 && LoadElfIntoAs(destCr3, plInterpPtr, plInterpSize, plEntry, plInterpBias) != 0)
            return -1;
        return 0;
    }
}
