using M12.Boot.Uefi;

namespace M12.Boot;

/// <summary>
/// The boot information in the Multiboot2 tag format (the kernel's
/// Multiboot.cs reads it): command line (1), loader name (2), modules (3),
/// memory map (6, from the EFI map: conventional, boot services and loader
/// memory available; ACPI reclaimable 3; ACPI NVS 4; unusable 5; the rest
/// reserved - runtime services, MMIO ...), framebuffer (8, the GOP's current
/// mode, its pixel format as RGB field positions; none if pitch x height is
/// more than the GOP's FrameBufferSize, the masks overlap or are not
/// contiguous), EFI system table (12), ACPI RSDP copy (15, else 14), end.
/// Each tag starts 8-aligned.
/// </summary>
public static unsafe class BootInfo
{
    /// <summary>Pages of the boot information (below 2 GiB, Loader.BootLimit).</summary>
    public const int Pages = 32;

    public static byte* Mbi;
    public static uint Len;

    public static byte* TagBegin(uint type)
    {
        byte* t = Mbi + Len;
        *(uint*)t = type;
        *(uint*)(t + 4) = 8;
        return t;
    }

    public static void TagEnd(byte* t, uint size)
    {
        *(uint*)(t + 4) = size;
        Len += (size + 7) & ~7U;
    }

    public static void TagString(uint type, byte* s)
    {
        byte* t = TagBegin(type);
        uint n = 0;
        while (s[n] != 0)
        {
            t[8 + n] = s[n];
            n++;
        }
        t[8 + n] = 0;
        TagEnd(t, 8 + n + 1);
    }

    public static void TagString(uint type, string s)
    {
        byte* b = stackalloc byte[Text.Max];
        TagString(type, Text.Bytes(s, b));
    }

    /// <summary>Tag 3: [at, at + size) and the module's path.</summary>
    public static void TagModule(ulong at, ulong size, byte* path)
    {
        byte* t = TagBegin(3);
        *(uint*)(t + 8) = (uint)at;
        *(uint*)(t + 12) = (uint)(at + size);
        uint n = 0;
        while (path[n] != 0)
        {
            t[16 + n] = path[n];
            n++;
        }
        t[16 + n] = 0;
        TagEnd(t, 16 + n + 1);
    }

    /// <summary>Field position (lowest set bit) and size of a GOP bit mask:
    /// 1, or 0 for a mask that is empty or not one run of bits.</summary>
    static int MaskField(uint m, byte* pos, byte* size)
    {
        byte p = 0, s = 0;
        if (m == 0)
            return 0;
        while ((m & 1) == 0) { m >>= 1; p++; }
        while ((m & 1) != 0) { m >>= 1; s++; }
        *pos = p;
        *size = s;
        return m == 0 ? 1 : 0;
    }

    public static void TagFramebuffer()
    {
        EfiBootServices* bs = Loader.BS;
        byte* guid = stackalloc byte[16];
        EfiGop* gop = null;
        if (Efi.Call(bs->LocateProtocol, (ulong)EfiGuid.Gop(guid), 0, (ulong)&gop, 0, 0) != EfiStatus.Success || gop->Mode == 0)
            return;
        EfiGopMode* mode = (EfiGopMode*)gop->Mode;
        if (mode->Info == 0)
            return;
        EfiGopModeInfo* mi = (EfiGopModeInfo*)mode->Info;
        // rp rs gp gs bp bs: field positions and sizes
        byte* f = stackalloc byte[6];
        uint bpp = 32;
        if (mi->PixelFormat == 0)               // PixelRedGreenBlueReserved8BitPerColor
        {
            f[0] = 0; f[2] = 8; f[4] = 16; f[1] = f[3] = f[5] = 8;
        }
        else if (mi->PixelFormat == 1)          // PixelBlueGreenRedReserved8BitPerColor
        {
            f[4] = 0; f[2] = 8; f[0] = 16; f[1] = f[3] = f[5] = 8;
        }
        else if (mi->PixelFormat == 2)          // PixelBitMask: channels of any width (10:10:10:2 ...)
        {
            uint r = mi->RedMask, g = mi->GreenMask, b = mi->BlueMask, x = mi->ReservedMask;
            if (MaskField(r, f, f + 1) == 0 || MaskField(g, f + 2, f + 3) == 0 || MaskField(b, f + 4, f + 5) == 0
                || (r & g) != 0 || (r & b) != 0 || (g & b) != 0 || (x & (r | g | b)) != 0)
                return;                         // masks the console cannot draw with: no framebuffer
            uint all = r | g | b | x;
            bpp = (all >> 24) != 0 ? 32U : (all >> 16) != 0 ? 24U : 16U;   // the pixel: up to the highest mask bit
        }
        else
            return;                             // PixelBltOnly: no framebuffer
        uint pitch = mi->PixelsPerScanLine * (bpp / 8);
        if (mi->HorizontalResolution > mi->PixelsPerScanLine
            || (ulong)pitch * mi->VerticalResolution > mode->FrameBufferSize)
            return;                             // more than the framebuffer the GOP reports
        byte* t = TagBegin(8);
        *(ulong*)(t + 8) = mode->FrameBufferBase;
        *(uint*)(t + 16) = pitch;
        *(uint*)(t + 20) = mi->HorizontalResolution;
        *(uint*)(t + 24) = mi->VerticalResolution;
        t[28] = (byte)bpp;                      // bits a pixel
        t[29] = 1;                              // RGB
        *(ushort*)(t + 30) = 0;
        for (int i = 0; i < 6; i++)
            t[32 + i] = f[i];
        TagEnd(t, 38);
    }

    public static void TagEfiSystemTable(ulong st)
    {
        byte* t = TagBegin(12);
        *(ulong*)(t + 8) = st;
        TagEnd(t, 16);
    }

    public static void TagAcpi()
    {
        EfiSystemTable* st = Loader.ST;
        byte* g2 = stackalloc byte[16];
        byte* g1 = stackalloc byte[16];
        EfiGuid.Acpi20(g2);
        EfiGuid.Acpi10(g1);
        byte* v2 = null;
        byte* v1 = null;
        EfiConfigurationTable* ct = (EfiConfigurationTable*)st->ConfigurationTable;
        for (ulong i = 0; i < st->NumberOfTableEntries; i++)
        {
            if (EfiGuid.Equal((byte*)&ct[i], g2) != 0)
                v2 = (byte*)ct[i].VendorTable;
            else if (EfiGuid.Equal((byte*)&ct[i], g1) != 0)
                v1 = (byte*)ct[i].VendorTable;
        }
        if (v2 != null)
        {
            uint len = *(uint*)(v2 + 20);
            if (len < 36 || len > 256)
                len = 36;
            byte* t = TagBegin(15);
            Mem.Copy(t + 8, v2, len);
            TagEnd(t, 8 + len);
        }
        else if (v1 != null)
        {
            byte* t = TagBegin(14);
            Mem.Copy(t + 8, v1, 20);
            TagEnd(t, 8 + 20);
        }
    }

    /// <summary>EFI memory type -> Multiboot2 memory type.</summary>
    static uint Mb2Type(uint efiType)
    {
        switch (efiType)
        {
            case 1: case 2: case 3: case 4: case 7:
                return 1;                       // loader, boot services, conventional: available
            case 9:
                return 3;                       // ACPI reclaimable
            case 10:
                return 4;                       // ACPI NVS
            case 8:
                return 5;                       // unusable
            default:
                return 2;                       // runtime services, MMIO, reserved ...
        }
    }

    /// <summary>The memory map tag at Mbi + at from the EFI map (rebuilt in
    /// place): its 8-aligned size.</summary>
    public static uint TagMemoryMap(uint at, byte* map, ulong mapSize, ulong descSize)
    {
        byte* t = Mbi + at;
        *(uint*)t = 6;
        *(uint*)(t + 8) = 24;                   // entry size
        *(uint*)(t + 12) = 0;                   // entry version
        uint n = 0;
        byte* e = t + 16;
        for (ulong off = 0; off + descSize <= mapSize; off += descSize)
        {
            EfiMemoryDescriptor* d = (EfiMemoryDescriptor*)(map + off);
            uint type = Mb2Type(d->Type);
            ulong bas = d->PhysicalStart, len = d->NumberOfPages * 4096;
            // one entry for neighbours of the same type
            if (n > 0)
            {
                byte* p = e - 24;
                if (*(uint*)(p + 16) == type && *(ulong*)p + *(ulong*)(p + 8) == bas)
                {
                    *(ulong*)(p + 8) += len;
                    continue;
                }
            }
            *(ulong*)e = bas;
            *(ulong*)(e + 8) = len;
            *(uint*)(e + 16) = type;
            *(uint*)(e + 20) = 0;
            e += 24;
            n++;
        }
        uint size = 16 + n * 24;
        *(uint*)(t + 4) = size;
        return (size + 7) & ~7U;
    }

    /// <summary>The end tag after Len, and the header (total size).</summary>
    public static void Finish()
    {
        byte* end = Mbi + Len;
        *(uint*)end = 0;
        *(uint*)(end + 4) = 8;
        Len += 8;
        *(uint*)Mbi = Len;
        *(uint*)(Mbi + 4) = 0;
    }
}
