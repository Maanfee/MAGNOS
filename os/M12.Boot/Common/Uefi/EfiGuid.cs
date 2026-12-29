namespace M12.Boot.Uefi;

/// <summary>
/// The protocol / table GUIDs the loader uses, written into a 16-byte buffer
/// in EFI_GUID's layout (Data1 u32, Data2 u16, Data3 u16, Data4 8 bytes) -
/// built on the stack where needed, so the unit has no static constructor.
/// </summary>
public static unsafe class EfiGuid
{
    public static byte* Make(byte* g, uint d1, ushort d2, ushort d3,
        byte b0, byte b1, byte b2, byte b3, byte b4, byte b5, byte b6, byte b7)
    {
        *(uint*)g = d1;
        *(ushort*)(g + 4) = d2;
        *(ushort*)(g + 6) = d3;
        g[8] = b0; g[9] = b1; g[10] = b2; g[11] = b3;
        g[12] = b4; g[13] = b5; g[14] = b6; g[15] = b7;
        return g;
    }

    public static byte* LoadedImage(byte* g) => Make(g, 0x5B1B31A1, 0x9562, 0x11D2, 0x8E, 0x3F, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B);
    public static byte* SimpleFileSystem(byte* g) => Make(g, 0x964E5B22, 0x6459, 0x11D2, 0x8E, 0x39, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B);
    public static byte* FileInfo(byte* g) => Make(g, 0x09576E92, 0x6D3F, 0x11D2, 0x8E, 0x39, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B);
    public static byte* BlockIo(byte* g) => Make(g, 0x964E5B21, 0x6459, 0x11D2, 0x8E, 0x39, 0x00, 0xA0, 0xC9, 0x69, 0x72, 0x3B);
    public static byte* Gop(byte* g) => Make(g, 0x9042A9DE, 0x23DC, 0x4A38, 0x96, 0xFB, 0x7A, 0xDE, 0xD0, 0x80, 0x51, 0x6A);
    public static byte* Acpi20(byte* g) => Make(g, 0x8868E871, 0xE4F1, 0x11D3, 0xBC, 0x22, 0x00, 0x80, 0xC7, 0x3C, 0x88, 0x81);
    public static byte* Acpi10(byte* g) => Make(g, 0xEB9D2D30, 0x2D88, 0x11D3, 0x9A, 0x16, 0x00, 0x90, 0x27, 0x3F, 0xC1, 0x4D);

    /// <summary>1 iff the two GUIDs are equal (16 bytes).</summary>
    public static int Equal(byte* a, byte* b)
    {
        for (int i = 0; i < 16; i++)
            if (a[i] != b[i])
                return 0;
        return 1;
    }
}
