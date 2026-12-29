namespace M12.User;

/// <summary>
/// `test gpt` (CAP_SYS_ADMIN from the runner): the
/// GUID Partition Table (FS/Gpt.cs, SRV/BLOCK.ELF).
///   A the checks on headers and entries built here: CRC32 of "123456789"
///     (0xCBF43926); a valid primary header (MyLBA 1) and a valid backup one
///     (MyLBA the last LBA); each check failing alone - signature, revision,
///     header size, a byte of the disk GUID changed (header CRC), MyLBA,
///     entry size, entry count 0 and 1025, the entries past the disk's end
///     and over the header, the last usable LBA past the disk;
///     also the entries over the other header, AlternateLBA
///     past the disk / = MyLBA / a backup not naming LBA 1, the entries inside
///     the usable range (first usable 2 - the review's case - and entries at
///     100), the backup header inside the usable range;
///     the entries at 2^63 - 16 (the sum overflows), one
///     sector past the end and a disk smaller than the table; entry types
///     (EFI System, basic data: FAT32; Linux, unused: not); entry ranges.
///   B this boot: the root volume came from a GPT disk through its primary
///     header (SYS_FAT_CRASH 38: BLOCK.ELF's TableKind 2), partition 1 (the
///     harness disk and build.sh's: the EFI System Partition with the FAT32
///     volume, the only one (UEFI only: no BIOS
///     boot partition)).
/// </summary>
public static partial class Test
{
    private static int gptCases;
    private static int gptBad;

    private static void GptCase(int got, int want)
    {
        gptCases = gptCases + 1;
        if (got != want)
        {
            gptBad = gptBad + 1;
            Console.WriteLine("gpt: case {0}: got {1}, wanted {2}", gptCases, got, want);
        }
    }

    // A header at h for a disk of DiskSectors sectors: its own LBA my, the
    // other copy's alt, the entries at ent; 128 entries of 128 bytes; CRC set.
    private const long GptDisk = 1000000;

    private static void GptHeader(long h, long my, long alt, long ent)
    {
        int i = 0;
        while (i < 512)
        {
            Gpt.Put32(h + i, 0);
            i = i + 4;
        }
        Gpt.Put32(h, 0x20494645);                       // "EFI "
        Gpt.Put32(h + 4, 0x54524150);                   // "PART"
        Gpt.Put32(h + Gpt.HRevision, Gpt.Revision);
        Gpt.Put32(h + Gpt.HSize, Gpt.HeaderSize);
        Gpt.Put64(h + Gpt.HMyLba, my);
        Gpt.Put64(h + Gpt.HAltLba, alt);
        Gpt.Put64(h + Gpt.HFirstUsable, 34);
        Gpt.Put64(h + Gpt.HLastUsable, GptDisk - 34);
        Gpt.Put32(h + 56, 0x12345678);                  // a disk GUID
        Gpt.Put64(h + Gpt.HEntriesLba, ent);
        Gpt.Put32(h + Gpt.HEntryCount, 128);
        Gpt.Put32(h + Gpt.HEntrySize, 128);
        GptRecrc(h);
    }

    private static void GptRecrc(long h)
    {
        int size = Gpt.U32(h + Gpt.HSize);
        if (size < Gpt.HeaderSize || size > 512)
            size = Gpt.HeaderSize;
        Gpt.Put32(h + Gpt.HCrc, Gpt.HeaderCrc(h, size));
    }

    private static void GptGuid(long e, int a, int b, int c, int d)
    {
        Gpt.Put32(e, a);
        Gpt.Put32(e + 4, b);
        Gpt.Put32(e + 8, c);
        Gpt.Put32(e + 12, d);
    }

    private static void RunGptTest()
    {
        if (Fsck.HaveAdmin("gpt", M12.Abi.SyscallABI.SYS_FAT_CRASH, 38) == 0)
            return;
        gptCases = 0;
        gptBad = 0;
        nint hm = Heap.Alloc(1024);
        long h = hm;
        if (hm == 0)
        {
            TestVerdict.Fail("gpt: no memory");
            return;
        }

        // CRC32 check value
        Gpt.Put32(h, 0x34333231);                       // "123456789"
        Gpt.Put32(h + 4, 0x38373635);
        Gpt.Put32(h + 8, 0x39);
        GptCase(Gpt.CrcEnd(Gpt.Crc(Gpt.CrcStart, h, 9)), unchecked((int)0xCBF43926));

        // valid: the primary and the backup
        GptHeader(h, 1, GptDisk - 1, 2);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 0);
        GptHeader(h, GptDisk - 1, 1, GptDisk - 33);
        GptCase(Gpt.HeaderCheck(h, GptDisk - 1, GptDisk), 0);
        // each check alone
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put32(h, 0x20494646);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 1);    // signature
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put32(h + Gpt.HRevision, 0xFFFF);
        GptRecrc(h);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 2);    // revision
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put32(h + Gpt.HSize, 91);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 3);    // header size
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put32(h + 56, 0x12345679);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 4);    // a changed byte: CRC
        GptHeader(h, 1, GptDisk - 1, 2);
        GptCase(Gpt.HeaderCheck(h, GptDisk - 1, GptDisk), 5);   // not where it says it is
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put32(h + Gpt.HEntrySize, 100);
        GptRecrc(h);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 6);    // entry size
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put32(h + Gpt.HEntryCount, 0);
        GptRecrc(h);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 7);    // no entries
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put32(h + Gpt.HEntryCount, 1025);
        GptRecrc(h);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 7);    // too many
        GptHeader(h, 1, GptDisk - 1, GptDisk - 10);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 8);    // entries past the end
        GptHeader(h, 1, GptDisk - 1, 1);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 8);    // entries over the header
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put64(h + Gpt.HLastUsable, GptDisk);
        GptRecrc(h);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 9);    // usable range past the disk
        // the other header, the table inside the usable range
        GptHeader(h, 1, 20, 2);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 8);    // entries over the other header
        GptHeader(h, 1, GptDisk, 2);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 10);   // AlternateLBA past the disk
        GptHeader(h, 1, 1, 2);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 10);   // AlternateLBA = MyLBA
        GptHeader(h, GptDisk - 1, 5, GptDisk - 33);
        GptCase(Gpt.HeaderCheck(h, GptDisk - 1, GptDisk), 10);  // a backup not naming LBA 1
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put64(h + Gpt.HFirstUsable, 2);
        GptRecrc(h);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 11);   // first usable 2: a partition from LBA 2 would hold the table
        GptHeader(h, 1, GptDisk - 1, 100);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 11);   // the entries inside the usable range
        GptHeader(h, 1, GptDisk - 1, 2);
        Gpt.Put64(h + Gpt.HLastUsable, GptDisk - 1);
        GptRecrc(h);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 12);   // the backup header inside the usable range
        // entries near 2^63 - at + sectors overflows
        // negative and would pass the "on the disk" check (then 11 and 12 too)
        GptHeader(h, 1, GptDisk - 1, 0x7FFFFFFFFFFFFFF0L);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 8);    // entries at 2^63 - 16
        GptHeader(h, 1, GptDisk - 1, GptDisk - 31);
        GptCase(Gpt.HeaderCheck(h, 1, GptDisk), 8);    // the last entry sector one past the disk
        GptHeader(h, 1, GptDisk - 1, 2);
        GptCase(Gpt.HeaderCheck(h, 1, 20), 8);         // a disk smaller than the entries

        // entry types and ranges (an entry at h + 512, the header at h)
        GptHeader(h, 1, GptDisk - 1, 2);
        long e = h + 512;
        GptGuid(e, unchecked((int)0xC12A7328), 0x11D2F81F, unchecked((int)0xA0004BBA), 0x3BC93EC9);
        GptCase(Gpt.IsFatType(e), 1);                  // EFI System
        GptGuid(e, unchecked((int)0xEBD0A0A2), 0x4433B9E5, unchecked((int)0xB668C087), unchecked((int)0xC79926B7));
        GptCase(Gpt.IsFatType(e), 1);                  // basic data
        GptGuid(e, 0x0FC63DAF, 0x47728483, 0x693D798E, unchecked((int)0xE47D47D8));
        GptCase(Gpt.IsFatType(e), 0);                  // Linux file system
        GptGuid(e, 0, 0, 0, 0);
        GptCase(Gpt.IsFatType(e), 0);                  // unused
        Gpt.Put64(e + Gpt.EFirstLba, 2048);
        Gpt.Put64(e + Gpt.ELastLba, 4095);
        GptCase(Gpt.EntryInRange(e, h), 1);
        Gpt.Put64(e + Gpt.EFirstLba, 10);
        GptCase(Gpt.EntryInRange(e, h), 0);            // before the first usable
        Gpt.Put64(e + Gpt.EFirstLba, 2048);
        Gpt.Put64(e + Gpt.ELastLba, GptDisk - 33);
        GptCase(Gpt.EntryInRange(e, h), 0);            // past the last usable
        Gpt.Put64(e + Gpt.ELastLba, 2047);
        GptCase(Gpt.EntryInRange(e, h), 0);            // last before first
        Heap.Free(hm);

        // B: this boot's root volume
        int t = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 38, 0, 0);
        int kind = t & 255;
        int part = (t >> 8) & 255;
        Console.WriteLine("gpt: the root volume: partition table {0} (0 none, 1 MBR, 2 GPT, 3 GPT's backup header), partition {1}", kind, part);
        if (gptBad != 0)
            TestVerdict.Fail("gpt: {0} of {1} cases wrong", gptBad, gptCases);
        else if (t < 0 || kind != 2)
            TestVerdict.Fail("gpt: the root volume not from a GPT disk's primary header (table {0}, raw {1})", kind, t);
        else if (part != 1)
            TestVerdict.Fail("gpt: the root volume not partition 1 (the EFI System Partition): {0}", part);
        else
            TestVerdict.Pass("gpt ({0} cases: CRC32, primary and backup headers, every header check alone - the table and the headers outside the usable range -, entry types and ranges; the root volume from GPT partition 1 through the primary header)", gptCases);
    }
}
