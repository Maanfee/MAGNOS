using M12.Boot.Uefi;

namespace M12.Boot;

/// <summary>Files of the boot volume (the EFI System Partition the loader was started from).</summary>
public static unsafe class Files
{
    /// <summary>The volume's root directory (EFI_FILE_PROTOCOL).</summary>
    public static EfiFileProtocol* Root;

    /// <summary>"/A/B.ELF" (as in MAGNOS.CFG) -> "\A\B.ELF" in CHAR16.</summary>
    static void ToEfiPath(byte* p, ushort* to, int max)
    {
        int n = 0;
        while (*p != 0 && n < max - 1)
        {
            byte c = *p++;
            to[n++] = c == '/' ? (ushort)'\\' : c;
        }
        to[n] = 0;
    }

    // The largest file of each kind (all of them end below Loader.BootLimit).
    // A size is what the volume or the firmware says it is: a damaged one must
    // not reach AllocatePages and Read.
    public const ulong MaxConfig = 64 * 1024;
    public const ulong MaxKernel = 256UL * 1024 * 1024;
    public const ulong MaxModule = 512UL * 1024 * 1024;

    /// <summary>The pages of a file of size bytes (an empty one: 1), or 0 when
    /// it is larger than max. Never size + 4095: that wraps round for a size
    /// near 2^64 - one page, and Read still got the whole size.</summary>
    public static ulong PagesFor(ulong size, ulong max)
    {
        if (size > max)
            return 0;
        ulong pages = size / 4096;
        if (size % 4096 != 0 || pages == 0)
            pages++;
        return pages;
    }

    /// <summary>The whole file, at most max bytes, into zeroed pages - below
    /// 2 GiB (Loader.BootLimit), from the top, when below2g is not 0: its
    /// address and size, or 0 (said on the screen).</summary>
    public static ulong Load(byte* path, ulong* size, ulong max, int below2g, uint memType)
    {
        ushort* name = stackalloc ushort[128];
        ToEfiPath(path, name, 128);
        EfiBootServices* bs = Loader.BS;
        EfiFileProtocol* f = null;
        ulong st = Efi.Call(Root->Open, (ulong)Root, (ulong)&f, (ulong)name, 1 /* read */, 0);
        if (st != EfiStatus.Success)
        {
            Screen.Fail("cannot open", path, st);
            return 0;
        }
        byte* info = stackalloc byte[512];
        byte* guid = stackalloc byte[16];
        ulong isz = 512;
        st = Efi.Call(f->GetInfo, (ulong)f, (ulong)EfiGuid.FileInfo(guid), (ulong)&isz, (ulong)info, 0);
        if (st != EfiStatus.Success)
        {
            Efi.Call(f->Close, (ulong)f, 0, 0, 0, 0);
            Screen.Fail("cannot stat", path, st);
            return 0;
        }
        ulong fsize = *(ulong*)(info + 8);          // EFI_FILE_INFO.FileSize
        ulong pages = PagesFor(fsize, max);
        if (pages == 0)
        {
            Efi.Call(f->Close, (ulong)f, 0, 0, 0, 0);
            Screen.Fail("file too large:", path, fsize);
            return 0;
        }
        // below 4 GB always: M12AOT keeps 32 bits of an integer made a pointer
        // ((byte*)at), and AnyPages may give a computer's memory above it
        ulong at = below2g != 0 ? Loader.BootLimit : 0xFFFFFFFF;
        st = Efi.Call(bs->AllocatePages, EfiAlloc.MaxAddress, memType, pages, (ulong)&at, 0);
        if (st != EfiStatus.Success)
        {
            Efi.Call(f->Close, (ulong)f, 0, 0, 0, 0);
            Screen.Fail("no memory for", path, st);
            return 0;
        }
        Mem.Fill((byte*)at, 0, pages * 4096);
        ulong rd = fsize;
        st = Efi.Call(f->Read, (ulong)f, (ulong)&rd, at, 0, 0);
        Efi.Call(f->Close, (ulong)f, 0, 0, 0, 0);
        if (st != EfiStatus.Success || rd != fsize)
        {
            Screen.Fail("cannot read", path, st);
            return 0;
        }
        *size = fsize;
        return at;
    }

    public static ulong Load(string path, ulong* size, ulong max, int below2g, uint memType)
    {
        byte* b = stackalloc byte[Text.Max];
        return Load(Text.Bytes(path, b), size, max, below2g, memType);
    }
}
