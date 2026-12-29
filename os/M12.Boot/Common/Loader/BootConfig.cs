using M12.Boot.Uefi;

namespace M12.Boot;

/// <summary>
/// \BOOT\MAGNOS.CFG, one item a line (spaces and tabs before it skipped):
///   kernel &lt;path&gt; &lt;command line&gt;   once (the command line: the rest of the line)
///   module &lt;path&gt;                  each module in order (index = service id)
///   # ...                          a comment; an empty line
/// Anything else, a line without its path, a second kernel line or more than MaxModules modules: an
/// error (said with the line's start) - a mistyped line never boots silently
/// without its module. And the boot volume's FAT serial for the command
/// line's $bootvol (root=).
/// </summary>
public static unsafe class BootConfig
{
    /// <summary>= the kernel's Multiboot.MaxModules (it keeps no more).</summary>
    public const int MaxModules = 16;
    public const int PathMax = 128;
    public const int ArgsMax = 256;

    // Loader.Main's stack: PathMax, ArgsMax, MaxModules * PathMax bytes, zeroed
    public static byte* KernelPath;
    public static byte* KernelArgs;
    public static byte* ModPaths;
    public static int ModCount;
    /// <summary>The line ParseConfig refused, or null.</summary>
    public static byte* BadLine;
    /// <summary>1: BadLine has a path or kernel arguments longer than the room for them.</summary>
    public static int TooLong;
    /// <summary>1: BadLine is a kernel or module line without a path. (A kernel
    /// line without one was taken, and the next kernel line too: the check for
    /// a second line is KernelPath[0].)</summary>
    public static int NoPath;

    public static uint VolSerial;
    public static int VolSerialKnown;

    public static byte* ModPath(int i) => ModPaths + i * PathMax;

    /// <summary>The word at s into to (spaces end it): the rest of the line
    /// after it - or null when the word does not fit in max - 1 bytes (it used
    /// to be cut short there, and the shorter path reached Files.Load: a
    /// "cannot open" instead of the config's own error).</summary>
    public static byte* Word(byte* s, byte* end, byte* to, int max)
    {
        while (s < end && Text.IsBlank(*s) != 0)
            s++;
        int n = 0;
        while (s < end && Text.IsBlank(*s) == 0 && n < max - 1)
            to[n++] = *s++;
        to[n] = 0;
        if (s < end && Text.IsBlank(*s) == 0)
            return null;
        return s;
    }

    /// <summary>1 = a kernel and at least one module.</summary>
    public static int Parse(byte* cfg, ulong size)
    {
        byte* p = cfg;
        byte* end = cfg + size;
        while (p < end)
        {
            byte* eol = p;
            while (eol < end && *eol != '\n' && *eol != '\r')
                eol++;
            byte* s = p;
            while (s < eol && Text.IsBlank(*s) != 0)
                s++;
            if (s == eol || *s == '#')
            {
                // empty or a comment
            }
            else if (Text.StartsWith(s, "kernel ") != 0 && KernelPath[0] == 0)
            {
                byte* r = Word(s + 6, eol, KernelPath, PathMax);
                if (r == null)
                {
                    BadLine = s;
                    TooLong = 1;
                    return 0;
                }
                if (KernelPath[0] == 0)
                {
                    BadLine = s;
                    NoPath = 1;
                    return 0;
                }
                while (r < eol && Text.IsBlank(*r) != 0)
                    r++;
                int n = 0;
                while (r < eol && n < ArgsMax - 1)
                    KernelArgs[n++] = *r++;
                KernelArgs[n] = 0;
                while (r < eol && Text.IsBlank(*r) != 0)
                    r++;
                if (r < eol)
                {
                    BadLine = s;                 // the kernel's arguments do not fit
                    TooLong = 1;
                    return 0;
                }
            }
            else if (Text.StartsWith(s, "module ") != 0 && ModCount < MaxModules)
            {
                if (Word(s + 6, eol, ModPath(ModCount), PathMax) == null)
                {
                    BadLine = s;
                    TooLong = 1;
                    return 0;
                }
                if (ModPath(ModCount)[0] == 0)
                {
                    BadLine = s;
                    NoPath = 1;
                    return 0;
                }
                ModCount++;
            }
            else
            {
                BadLine = s;
                return 0;
            }
            p = eol;
            while (p < end && (*p == '\n' || *p == '\r'))
                p++;
        }
        return KernelPath[0] != 0 && ModCount > 0 ? 1 : 0;
    }

    /// <summary>The FAT serial of the volume on device dev (its boot sector
    /// through Block I/O) into VolSerial / VolSerialKnown; nothing when it
    /// cannot be read.</summary>
    public static void ReadVolumeSerial(ulong dev)
    {
        EfiBootServices* bs = Loader.BS;
        byte* guid = stackalloc byte[16];
        EfiBlockIo* bio = null;
        if (Efi.Call(bs->HandleProtocol, dev, (ulong)EfiGuid.BlockIo(guid), (ulong)&bio, 0, 0) != EfiStatus.Success)
            return;
        EfiBlockIoMedia* media = (EfiBlockIoMedia*)bio->Media;
        uint bsz = media->BlockSize;
        if (bsz < 512 || bsz > 4096)
            return;
        ulong at = 0xFFFFFFFFUL;
        if (Efi.Call(bs->AllocatePages, EfiAlloc.MaxAddress, EfiAlloc.LoaderData, 1, (ulong)&at, 0) != EfiStatus.Success)
            return;
        byte* b = (byte*)at;
        if (Efi.Call(bio->ReadBlocks, (ulong)bio, media->MediaId, 0, bsz, (ulong)b) == EfiStatus.Success && b[510] == 0x55 && b[511] == 0xAA)
        {
            if (Text.StartsWith(b + 82, "FAT32   ") != 0)
            {
                VolSerial = b[67] | ((uint)b[68] << 8) | ((uint)b[69] << 16) | ((uint)b[70] << 24);
                VolSerialKnown = 1;
            }
            else if (Text.StartsWith(b + 54, "FAT") != 0)
            {
                VolSerial = b[39] | ((uint)b[40] << 8) | ((uint)b[41] << 16) | ((uint)b[42] << 24);
                VolSerialKnown = 1;
            }
        }
        Efi.Call(bs->FreePages, at, 1, 0, 0, 0);
    }

    /// <summary>The kernel's arguments with $bootvol replaced by XXXX-XXXX (the FAT serial).</summary>
    public static void BuildCmdLine(byte* to, int max)
    {
        byte* s = KernelArgs;
        int n = 0;
        while (*s != 0 && n < max - 10)
        {
            if (Text.StartsWith(s, "$bootvol") != 0)
            {
                s += 8;
                if (VolSerialKnown != 0)
                {
                    for (int i = 7; i >= 0; i--)
                    {
                        to[n++] = Screen.HexDigit(VolSerial >> (4 * i));
                        if (i == 4)
                            to[n++] = (byte)'-';
                    }
                }
            }
            else
                to[n++] = *s++;
        }
        to[n] = 0;
    }

    /// <summary>1 iff the kernel's arguments name $bootvol.</summary>
    public static int NeedsBootVol()
    {
        for (byte* a = KernelArgs; *a != 0; a++)
            if (Text.StartsWith(a, "$bootvol") != 0)
                return 1;
        return 0;
    }
}
