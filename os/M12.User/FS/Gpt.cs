namespace M12.User;

/// <summary>
/// The GUID Partition Table (UEFI 2.10 §5.3): the
/// checks SRV/BLOCK.ELF makes before it takes a FAT32 partition from a GPT
/// disk (BlockServer.FindGptVolume), and `test gpt` runs on headers it builds.
/// Pure: everything is read from memory at an address (a sector already read).
///   LBA 0     the protective MBR (one entry of type 0xEE)
///   LBA 1     the primary header: "EFI PART", revision, header size (92 ..
///             512), its CRC32 (computed with that field 0), MyLBA (1), the
///             backup's LBA, first / last usable LBA, the disk GUID, the
///             partition entries' LBA, their count, their size (128 x 2^k),
///             the entries' CRC32
///   LBA 2 ..  the entries: type GUID, unique GUID, first LBA, last LBA
///             (inclusive), attributes, name (UTF-16)
///   the end   the entries' copy, then the backup header (MyLBA = the last LBA)
/// All values little-endian; CRC32 as Ethernet / zip (reflected, 0xEDB88320).
/// </summary>
public static unsafe class Gpt
{
    public const int HeaderSize = 92;               // revision 1.0's header
    public const int Revision = 0x00010000;
    public const int MaxEntries = 1024;             // 128 KB of 128-byte entries at most

    // the header's fields (byte offsets)
    public const int HSignature = 0;
    public const int HRevision = 8;
    public const int HSize = 12;
    public const int HCrc = 16;
    public const int HMyLba = 24;
    public const int HAltLba = 32;
    public const int HFirstUsable = 40;
    public const int HLastUsable = 48;
    public const int HEntriesLba = 72;
    public const int HEntryCount = 80;
    public const int HEntrySize = 84;
    public const int HEntriesCrc = 88;

    // an entry's fields
    public const int ETypeGuid = 0;
    public const int EFirstLba = 32;
    public const int ELastLba = 40;

    public static int U8(long a) { return *(byte*)a; }

    public static int U32(long a)
    {
        return U8(a) | (U8(a + 1) << 8) | (U8(a + 2) << 16) | (U8(a + 3) << 24);
    }

    public static long U64(long a)
    {
        return (long)(uint)U32(a) | ((long)U32(a + 4) << 32);
    }

    public static void Put32(long a, int v)
    {
        *(byte*)a = (byte)v;
        *(byte*)(a + 1) = (byte)(v >> 8);
        *(byte*)(a + 2) = (byte)(v >> 16);
        *(byte*)(a + 3) = (byte)(v >> 24);
    }

    public static void Put64(long a, long v)
    {
        Put32(a, (int)v);
        Put32(a + 4, (int)(v >> 32));
    }

    /// <summary>CRC32 carried on over len bytes at a: start with
    /// CrcStart, finish with CrcEnd (the bits inverted).</summary>
    public static int Crc(int crc, long a, int len)
    {
        int i = 0;
        while (i < len)
        {
            crc = CrcByte(crc, U8(a + i));
            i = i + 1;
        }
        return crc;
    }

    public static int CrcByte(int crc, int b)
    {
        crc = crc ^ (b & 255);
        int k = 0;
        while (k < 8)
        {
            // logical shift right by one (the sign bit cleared)
            if ((crc & 1) != 0)
                crc = ((crc >> 1) & 0x7FFFFFFF) ^ unchecked((int)0xEDB88320);
            else
                crc = (crc >> 1) & 0x7FFFFFFF;
            k = k + 1;
        }
        return crc;
    }

    public const int CrcStart = -1;
    public static int CrcEnd(int crc) { return ~crc; }

    /// <summary>The header's own CRC32: over its size, the CRC field taken as 0.</summary>
    public static int HeaderCrc(long hdr, int size)
    {
        int c = Crc(CrcStart, hdr, HCrc);
        int z = 0;
        while (z < 4)
        {
            c = CrcByte(c, 0);
            z = z + 1;
        }
        c = Crc(c, hdr + HCrc + 4, size - HCrc - 4);
        return CrcEnd(c);
    }

    /// <summary>0: the header at hdr (read from myLba of a disk of
    /// diskSectors sectors) is a valid GPT header; else the first check that
    /// failed: 1 signature, 2 revision, 3 header size, 4 header CRC, 5 MyLBA,
    /// 6 entry size (128 x 2^k, at most 512), 7 entry count (1 .. 1024),
    /// 8 the entries not on the disk / over a header, 9 the usable range,
    /// 10 AlternateLBA (on the disk, not MyLBA; the backup's must be 1),
    /// 11 the entries inside the usable range (a partition could hold the
    /// table: FAT writes would destroy it), 12 a header inside the usable range.
    /// The entries' CRC is checked as they are read (EntriesCrc).</summary>
    public static int HeaderCheck(long hdr, long myLba, long diskSectors)
    {
        // "EFI PART"
        if (U32(hdr) != 0x20494645 || U32(hdr + 4) != 0x54524150)
            return 1;
        if (U32(hdr + HRevision) < Revision)
            return 2;
        int size = U32(hdr + HSize);
        if (size < HeaderSize || size > 512)
            return 3;
        if (HeaderCrc(hdr, size) != U32(hdr + HCrc))
            return 4;
        if (U64(hdr + HMyLba) != myLba)
            return 5;
        int esz = U32(hdr + HEntrySize);
        if (esz != 128 && esz != 256 && esz != 512)
            return 6;
        int n = U32(hdr + HEntryCount);
        if (n < 1 || n > MaxEntries)
            return 7;
        long at = U64(hdr + HEntriesLba);
        long sectors = EntrySectors(hdr);
        long alt = U64(hdr + HAltLba);
        // the entries: on the disk, past the protective MBR, not over either
        // header. Compared by subtraction (at near
        // 2^63 made at + sectors overflow negative and pass); after this
        // at + sectors <= diskSectors - no sum below overflows.
        if (diskSectors < 2 || sectors < 1 || sectors > diskSectors || at < 1 || at > diskSectors - sectors
            || (myLba >= at && myLba < at + sectors) || (alt >= at && alt < at + sectors))
            return 8;
        long first = U64(hdr + HFirstUsable);
        long last = U64(hdr + HLastUsable);
        if (first < 2 || last < first || last >= diskSectors)
            return 9;
        // the other header: on the disk and not this one; the backup names the
        // primary (LBA 1). The primary's may be short of the disk's end (a
        // disk image made larger keeps its backup where it was).
        if (alt < 1 || alt >= diskSectors || alt == myLba || (myLba != 1 && alt != 1))
            return 10;
        // the entries wholly outside [first, last]: no partition may cover them
        if (at <= last && at + sectors - 1 >= first)
            return 11;
        if ((myLba >= first && myLba <= last) || (alt >= first && alt <= last))
            return 12;
        return 0;
    }

    /// <summary>The entries' sectors (512 bytes each).</summary>
    public static long EntrySectors(long hdr)
    {
        return ((long)U32(hdr + HEntryCount) * U32(hdr + HEntrySize) + 511) / 512;
    }

    /// <summary>1: the entry's type is the EFI System Partition
    /// (C12A7328-F81F-11D2-BA4B-00A0C93EC93B) or Microsoft basic data
    /// (EBD0A0A2-B9E5-4433-87C0-68B6B72699C7) - the types a FAT32 volume
    /// has; 0 anything else (unused: all zero).</summary>
    public static int IsFatType(long e)
    {
        int a = U32(e);
        int b = U32(e + 4);
        int c = U32(e + 8);
        int d = U32(e + 12);
        if (IsEsp(e) != 0)
            return 1;
        if (a == unchecked((int)0xEBD0A0A2) && b == 0x4433B9E5 && c == unchecked((int)0xB668C087) && d == unchecked((int)0xC79926B7))
            return 1;
        return 0;
    }

    /// <summary>1: the entry's type is the EFI System Partition.</summary>
    public static int IsEsp(long e)
    {
        return U32(e) == unchecked((int)0xC12A7328) && U32(e + 4) == 0x11D2F81F
            && U32(e + 8) == unchecked((int)0xA0004BBA) && U32(e + 12) == 0x3BC93EC9 ? 1 : 0;
    }

    /// <summary>1: the entry's LBAs lie inside the header's usable range.</summary>
    public static int EntryInRange(long e, long hdr)
    {
        long first = U64(e + EFirstLba);
        long last = U64(e + ELastLba);
        if (first < U64(hdr + HFirstUsable) || last < first || last > U64(hdr + HLastUsable))
            return 0;
        return 1;
    }
}
