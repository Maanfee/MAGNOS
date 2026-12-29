namespace M12.User;

/// <summary>
/// Real, standard FAT32 driver on Block (ATA-backed disk.img).
/// The volume is formatted host-side only (e.g. `mkfs.vfat -F 32
/// disk.img` or `mformat -F -i disk.img ::`) -- this driver never
/// writes a boot sector/FAT of its own. At Initialize() it just reads the
/// BPB that's already on disk (reserved sectors, FAT size, root cluster,
/// sectors/cluster, etc.) instead of assuming a fixed layout, so it works
/// with whatever a standard tool produced. It only requires 512-byte
/// sectors (checked below) -- everything else (disk size, cluster size,
/// FAT size, root cluster number) is read at runtime.
/// Directories are not limited to one cluster: entries are scanned and
/// appended across the directory's whole FAT chain (see DirScanStart/
/// DirScanNext), growing it with a fresh cluster when it fills up.
/// </summary>
public static partial class FAT32
{
    private static int rsvdSec;
    private static int fatSz;
    private static int numFats;
    private static int rootClus;
    private static int secPerClus;
    private static int volSerialLo, volSerialHi;   // the mounted volume's BS_VolID halves (-1: none)

    /// <summary>The mounted volume's FAT serial (BS_VolID, read from its own
    /// boot sector): half 0 the low 16 bits, 1 the high; -1 none. FatOps.VOL_SERIAL
    /// - `test usbhub`: the root is the volume the loader named (root=).</summary>
    public static int VolSerialHalf(int half)
    {
        return half == 0 ? volSerialLo : volSerialHi;
    }
    private static int clusBytes;  // secPerClus * 512, cluster size in bytes
    private static int dataStart;   // rsvdSec + numFats*fatSz
    private static int maxDataClus; // total addressable data clusters on this volume
    private const long MaxClusters = 0x0FFFFFF5;   // clusters 2..0x0FFFFFF6

    // FAT32's per-file ceiling: the directory entry's size field is 32 bits
    // (UpdateDirSize), so a file can never exceed 4 GiB - 1 no matter how
    // large the volume is. Writes are capped here, not at volume capacity.
    public const long MaxFileSize = 4294967295L;

    private static int ready;
    // 64-bit physical addressing: a real physical frame
    // address (FsMem.AllocFrame() result), can now exceed the old
    // 1GB/4GB ceiling - see FsMem.MaxPhysMemSize's own comment.
    private static long sectorBuf; // one kernel sector scratch (in a frame)

    // Integrity hardening: sticky "the operation just completed hit
    // structural corruption" flag - set by the checks this pass adds (an
    // out-of-range cluster read out of a directory entry, a detected FAT
    // chain loop/traversal-count overrun, a file size that claims more
    // bytes than its chain can actually back). Deliberately NOT threaded
    // through every internal function's own return value (ReadAt/WriteAt's
    // "bytes moved" return, FindInDir's found/not-found convention, etc. are
    // each already meaningful conventions in their own right, used by many
    // callers - overloading them with a THIRD "corrupt" meaning everywhere
    // would risk silently breaking one of those existing callers). Instead,
    // same "single last-operation module state" idiom this file already
    // uses for lastClus/lastSize/targetClus: callers that want to surface a
    // real EIO instead of a generic ENOENT/-1 bracket their FAT32 call with
    // ClearCorrupt() before and WasCorrupt() after (see VFS's Open/Stat/
    // Write for the three call sites that do this).
    //
    // A disk read that FAILED is not corruption: the sector's bytes were
    // never seen (Block.ReadFailures). It sets bit 2 instead (MarkIoError) -
    // the same EIO for the caller, but no "corrupt" mark or message, and no
    // decision taken on the missing bytes (CorruptOrIo picks which one).
    // WasCorrupt() is nonzero for either: 1 corrupt, 2 read failure.
    private static int corrupt;
    public static int CorruptMarks;      // structural corruption marks so far (`test fserr`)
    public static int IoErrorMarks;      // read-failure marks so far (`test fserr`)

    public static void ClearCorrupt() { corrupt = 0; }
    public static int WasCorrupt() { return corrupt; }
    private static void MarkCorrupt() { corrupt = corrupt | 1; CorruptMarks = CorruptMarks + 1; }
    private static void MarkIoError() { corrupt = corrupt | 2; IoErrorMarks = IoErrorMarks + 1; }

    /// <summary>A walk that started at Block.ReadFailures() == e0 found
    /// something wrong: a read failure since e0 explains it (EIO, nothing
    /// claimed about the volume), else it is corruption (msg, if any, printed).</summary>
    private static void CorruptOrIo(int e0, string msg)
    {
        if (Block.ReadFailures() != e0)
        {
            MarkIoError();
            return;
        }
        if (msg != null)
            Console.WriteLine(msg);
        MarkCorrupt();
    }

    /// <summary>1 (and the read-failure mark) when a read failed since e0.</summary>
    private static int ReadFailedSince(int e0)
    {
        if (Block.ReadFailures() == e0)
            return 0;
        MarkIoError();
        return 1;
    }

    /// <summary>True iff c is a real, addressable data cluster on this
    /// volume - the same "syntactically FAT32-shaped AND actually within
    /// THIS volume's real cluster range" check every chain-walking loop in
    /// this file already applied inline before this pass; factored out so
    /// every validation call site added here uses the exact same rule.</summary>
    private static int IsValidClus(int c)
    {
        return (c >= 2 && c < maxDataClus + 2) ? 1 : 0;
    }

    /// <summary>1 (a secondary volume): a volume without Magnos's journal file
    /// is someone else's - it is mounted read-only and nothing is written to
    /// it, until `mount` asks for it (SetWritable). A volume with the journal
    /// has been asked for before.</summary>
    public static int AskFirst;

    /// <summary>1: mounted read-only for AskFirst.</summary>
    public static int ReadOnly;

    /// <summary>`mount /SATA`: the volume mounted for writing - its journal file
    /// and orphan directory are made. asNew 1 (`test volfs`): read-only again,
    /// as a volume without the journal. 0, or -1 + EIO: not mounted.</summary>
    public static int SetWritable(int asNew)
    {
        AskFirst = asNew;
        asNewNow = asNew;
        int r = Remount();
        asNewNow = 0;
        AskFirst = 1;
        return r < 0 ? Capability.Fail(Capability.EIO) : 0;
    }

    private static int asNewNow;

    public static void Initialize()
    {
        ready = 0;
        ReadOnly = 0;
        if (Block.IsReady() == 0)
        {
            Console.WriteLine("Fat: block not ready");
            return;
        }
        if (sectorBuf == 0)
            sectorBuf = FsMem.AllocFrame();   // kept across Remount()
        if (sectorBuf == 0)
        {
            Console.WriteLine("Fat: buf alloc failed");
            return;
        }
        if (lfnBuf == null)
        {
            lfnBuf = new int[256];
            lfnEntryLba = new long[20];
            renEntry = new int[32];
            renLfnLba = new long[20];
            renLfnOff = new int[20];
            lfnEntryOff = new int[20];
            freeSlotLba = new long[21];
            freeSlotOff = new int[21];
            shortNameScratch = new int[11];
        }
        lfnLen = 0;
        lastLfnCount = 0;
        if (ParseBpb() == 0)
        {
            Console.WriteLine("Fat: no valid FAT32 volume on disk.img");
            Console.WriteLine("Fat: rm disk.img and re-run build.sh (GPT + FAT32 EFI System Partition)");
            return;
        }
        ready = 1;
        // Journal first: replay must finish before any metadata a crashed
        // transaction touched is trusted. Finding the journal file itself
        // is safe before replay - its directory entry is written once, at
        // creation, and never changed by a transaction.
        journalClus = 0;
        int found = 0;
        if (Block.IsATA() != 0)
        {
            // a read that failed is not "no journal" (a second one would be
            // created) nor "unusable" (no replay): a few tries, then no mount
            int tries = 0;
            int e0 = Block.ReadFailures();
            found = JournalFind();
            while (Block.ReadFailures() != e0 && tries < 3)
            {
                tries = tries + 1;
                e0 = Block.ReadFailures();
                found = JournalFind();
            }
            if (Block.ReadFailures() != e0)
            {
                ready = 0;
                Console.WriteLine("Fat: disk reads fail while looking for the journal - not mounted");
                return;
            }
        }
        if (AskFirst != 0 && (found <= 0 || asNewNow != 0))
        {
            ReadOnly = 1;
            Block.HoldReadOnly();
            Console.WriteLine("Fat: a volume without Magnos's journal - read-only, nothing written to it");
            return;
        }
        if (found > 0)
        {
            JournalAttach();
            FinishOrphan();
        }
        SeedIfEmpty(); // after replay, and before creating the journal (it keys on an empty root)
        if (Block.IsATA() != 0 && found == 0 && JournalCreate() > 0)
            JournalAttach();
        OrphMount();
        Console.WriteLine("Fat: FAT32 ready");
    }

    // ---- Journal file: M12JRNL.SYS ----
    // A preallocated, contiguous, hidden+system file in the root directory
    // holding Block's journal (Block.JournalSectors sectors). Living in an
    // ordinary file keeps the volume a valid FAT32 volume for host tools and
    // needs no reformat. User operations on it are refused (IsJournalClus).
    private static int journalClus; // first cluster, 0 = no journal

    private static int JournalClusters()
    {
        return (Block.JournalSectors * 512 + clusBytes - 1) / clusBytes;
    }

    private static int JournalNameByte(int i)
    {
        if (i == 0) return 77;  // M
        if (i == 1) return 49;  // 1
        if (i == 2) return 50;  // 2
        if (i == 3) return 74;  // J
        if (i == 4) return 82;  // R
        if (i == 5) return 78;  // N
        if (i == 6) return 76;  // L
        if (i == 7) return 32;
        if (i == 8) return 83;  // S
        if (i == 9) return 89;  // Y
        return 83;              // S
    }

    private static int IsJournalClus(int clus)
    {
        if (journalClus != 0 && clus == journalClus) return 1;
        return 0;
    }

    /// <summary>1 = found and usable (journalClus set), 0 = not present,
    /// -1 = present but unusable (the volume then runs unjournaled).</summary>
    private static int JournalFind()
    {
        DirScanStart(rootClus);
        int off = DirScanNext();
        while (off >= 0)
        {
            long lba = DirScanLba();
            int c0 = ClusPeek(lba, off);
            if (c0 == 0) return 0;
            int same = 0;
            if (c0 != 0xE5)
            {
                same = 1;
                int i = 0;
                while (i < 11 && same != 0)
                {
                    if (ClusPeek(lba, off + i) != JournalNameByte(i)) same = 0;
                    i = i + 1;
                }
            }
            if (same != 0)
            {
                int clus = (ClusPeek16(lba, off + 20) << 16) | ClusPeek16(lba, off + 26);
                int k = JournalClusters();
                int j = 0;
                while (j < k)
                {
                    if (IsValidClus(clus + j) == 0) return -1;
                    if (j < k - 1 && ReadFatEntry(clus + j) != clus + j + 1) return -1;
                    j = j + 1;
                }
                journalClus = clus;
                return 1;
            }
            off = DirScanNext();
        }
        return 0;
    }

    private static int lastReplayed;   // sectors the last mount replayed
    private static int quietMount;     // 1 during Remount(): no replay message

    private static void JournalAttach()
    {
        int r = Block.JournalAttach(ClusterToLba(journalClus), JournalClusters() * secPerClus);
        if (r < 0)
        {
            journalClus = 0;
            Console.WriteLine("Fat: journal unusable - running unjournaled");
            return;
        }
        lastReplayed = r;
        if (r > 0 && quietMount == 0)
        {
            Console.Write("Fat: journal replayed ");
            Console.Write(r);
            Console.WriteLine(" sectors after an unclean shutdown");
        }
    }

    /// <summary>Create M12JRNL.SYS: directory slot first, then a contiguous
    /// free run, chain, zeroed header sector, directory entry last - a
    /// crash before the entry only leaks the clusters. Returns 1 on success.</summary>
    private static int JournalCreate()
    {
        if (FindFreeDirRun(rootClus, 1) != 0) return -1;
        long dirLba = freeSlotLba[0];
        int dirOff = freeSlotOff[0];
        int k = JournalClusters();
        int start = -1;
        int run = 0;
        int c = 2;
        while (c < maxDataClus + 2 && start < 0)
        {
            if (ReadFatEntry(c) == 0)
            {
                run = run + 1;
                if (run == k) start = c - k + 1;
            }
            else
                run = 0;
            c = c + 1;
        }
        if (start < 0) return -1;
        int i = 0;
        while (i < k)
        {
            if (i == k - 1)
                WriteFatEntry(start + i, 0x0FFFFFFF);
            else
                WriteFatEntry(start + i, start + i + 1);
            i = i + 1;
        }
        long hdr = ClusterToLba(start);
        i = 0;
        while (i < 512)
        {
            Block.Poke(hdr, i, 0);
            i = i + 1;
        }
        Block.Sync();
        i = 0;
        while (i < 32)
        {
            ClusPoke(dirLba, dirOff + i, 0);
            i = i + 1;
        }
        i = 0;
        while (i < 11)
        {
            ClusPoke(dirLba, dirOff + i, JournalNameByte(i));
            i = i + 1;
        }
        ClusPoke(dirLba, dirOff + 11, 0x06); // hidden | system
        ClusPoke16(dirLba, dirOff + 20, (start >> 16) & 65535);
        ClusPoke16(dirLba, dirOff + 26, start & 65535);
        ClusPoke32(dirLba, dirOff + 28, k * clusBytes);
        Block.Sync();
        journalClus = start;
        return 1;
    }

    public static int IsReady() { return ready; }

    /// <summary>
    /// Reads BPB fields from sector 0 instead of assuming a fixed layout, so
    /// this driver works against any real FAT32 volume a standard host tool
    /// created. Sector 0 of the VOLUME: Block addresses the FAT32 partition
    /// it found in the MBR (Block.FindVolume), so every LBA in this driver
    /// is partition-relative and the BPB's HiddSec field is not needed.
    /// Returns 1 if it looks like a volume this driver can safely
    /// use, 0 otherwise (ready stays 0 and Initialize() reports why).
    /// </summary>
    private static int ParseBpb()
    {
        volSerialLo = -1;
        volSerialHi = -1;
        if (Block.Peek(0, 510) != 0x55) return 0;
        if (Block.Peek(0, 511) != 0xAA) return 0;
        volSerialLo = Block.Peek16(0, 67);      // BS_VolID (FAT32: offset 67)
        volSerialHi = Block.Peek16(0, 69);

        int bytesPerSec = Block.Peek16(0, 11);
        if (bytesPerSec != 512)
        {
            Console.WriteLine("Fat: only 512-byte sectors supported");
            return 0;
        }
        secPerClus = Block.Peek(0, 13);
        // Real FAT32 volumes use a power-of-two sectors/cluster, spec max is
        // 128 (64KB clusters). 0 would divide-by-zero everywhere below.
        if (secPerClus < 1 || secPerClus > 128)
        {
            Console.WriteLine("Fat: unsupported sectors/cluster");
            return 0;
        }
        clusBytes = secPerClus * 512;
        allocHint = 2;                 // a (re)mounted volume: nothing known about it
        seekStart = 0;
        rsvdSec = Block.Peek16(0, 14);
        numFats = Block.Peek(0, 16);
        // BPB integrity: a real FAT32 volume always reports 1 or 2
        // here - anything else means either this isn't really FAT32 or the
        // BPB itself is corrupted. Previously silently clamped into [1,2],
        // which let a corrupted NumFATs byte through disguised as if it
        // were just a legitimate-but-unusual volume instead of the red flag
        // it actually is.
        if (numFats < 1 || numFats > 2)
        {
            Console.WriteLine("Fat: corrupt BPB (bad NumFATs)");
            return 0;
        }
        fatSz = Block.Peek32(0, 36);
        rootClus = Block.Peek32(0, 44);
        if (rsvdSec <= 0 || fatSz <= 0 || rootClus < 2)
            return 0;

        // BPB integrity: FAT32 version field (BPB offset 42-43) must
        // be 0.0 - this driver has no support for any other FAT32 revision,
        // and a nonzero value here is itself a strong corruption/wrong-
        // filesystem signal, not something to silently ignore.
        int fsVer = Block.Peek16(0, 42);
        if (fsVer != 0)
        {
            Console.WriteLine("Fat: unsupported FAT32 version");
            return 0;
        }

        // unsigned: up to 2^32 - 1 sectors (2 TiB)
        long totSec = (long)(uint)Block.Peek32(0, 32);
        if (totSec == 0) totSec = Block.Peek16(0, 19); // TotSec16 fallback
        // The volume must fit in what Block exposes (the partition): a BPB
        // claiming more would put clusters past the partition's end - on
        // the next partition, or outside the disk.
        if (totSec <= 0 || totSec > Block.GetSectorCount())
        {
            Console.WriteLine("Fat: corrupt BPB (volume larger than its partition)");
            return 0;
        }

        dataStart = rsvdSec + numFats * fatSz;
        // FAT32 numbers at most 0x0FFFFFF5 clusters (28-bit entries; 0x0FFFFFF7 is
        // the bad-cluster mark): a volume of more sectors leaves the rest unused
        long dataClus = (totSec - dataStart) / secPerClus;
        if (dataClus > MaxClusters)
            dataClus = MaxClusters;
        maxDataClus = (int)dataClus;
        if (maxDataClus < 65525)
        {
            Console.WriteLine("Fat: volume too small to be real FAT32 (need ~33MB+)");
            return 0;
        }

        // Root cluster validation: rootClus was only checked for a
        // LOWER bound (>=2) above - a corrupted/malicious BPB reporting some
        // huge root cluster that's still syntactically >=2 but doesn't
        // exist on this volume would otherwise sail straight through, and
        // the very first directory operation (ClusterToLba(rootClus)) would
        // compute an LBA far outside the volume's real data region.
        if (IsValidClus(rootClus) == 0)
        {
            Console.WriteLine("Fat: corrupt BPB (root cluster out of range)");
            return 0;
        }

        // FSInfo validation: this driver never reads FSInfo's free-
        // cluster-count/next-free hints (AllocCluster does its own linear
        // FAT scan instead), but a standard FAT32 volume always has one,
        // and its signature is one more cheap, well-known "is this really
        // an intact FAT32 filesystem" check - a missing/corrupted signature
        // here is exactly the class of corruption this whole pass exists to
        // catch before trusting the rest of the volume. BPB offset 48 (2
        // bytes) is FSInfo's own sector number; 0/0xFFFF means "none".
        int fsInfoSec = Block.Peek16(0, 48);
        if (fsInfoSec != 0 && fsInfoSec != 0xFFFF)
        {
            int sig1 = Block.Peek32(fsInfoSec, 0);
            int sig2 = Block.Peek32(fsInfoSec, 484);
            if (sig1 != 0x41615252 || sig2 != 0x61417272)
            {
                Console.WriteLine("Fat: corrupt FSInfo signature");
                return 0;
            }
        }

        return 1;
    }

    /// <summary>
    /// The host only creates an empty volume (mkfs.vfat doesn't know about
    /// README.TXT), so on first boot against a fresh volume we seed one file
    /// so there's something to see. This uses raw sector
    /// pokes (not Create()/Lookup()) deliberately: Initialize() runs before
    /// the first user process exists, and Create()/Lookup() validate the
    /// path pointer against the *current process's* page tables
    /// (UserAccess.IsValidUserCString), which don't exist yet this early.
    /// Geometry-aware (uses rootClus/dataStart from ParseBpb()), so it's
    /// correct for whatever size volume the host formatted.
    /// Idempotent: skipped whenever the root dir isn't empty -- i.e. every
    /// boot after the first, or if the host already dropped files in.
    /// NOTE: with build.sh's image this never fires (entry 0 is the
    /// mkfs volume label, and BIN/DEV/USR exist before first boot), so
    /// build.sh copies README.TXT itself; this only covers a bare volume
    /// formatted without a label by some other tool.
    /// </summary>
    /// <summary>1: an empty root gets no README (a secondary volume: someone's
    /// own disk - Fat32Server.Run).</summary>
    public static int NoSeed;

    private static void SeedIfEmpty()
    {
        if (NoSeed != 0)
            return;
        long dirLba = ClusterToLba(rootClus);
        if (Block.Peek(dirLba, 0) != 0) return; // already has entries

        int fileClus = AllocCluster();
        if (fileClus < 0) return;

        // name "README  TXT"
        Block.Poke(dirLba, 0, 82);  // R
        Block.Poke(dirLba, 1, 69);  // E
        Block.Poke(dirLba, 2, 65);  // A
        Block.Poke(dirLba, 3, 68);  // D
        Block.Poke(dirLba, 4, 77);  // M
        Block.Poke(dirLba, 5, 69);  // E
        Block.Poke(dirLba, 6, 32);
        Block.Poke(dirLba, 7, 32);
        Block.Poke(dirLba, 8, 84);  // T
        Block.Poke(dirLba, 9, 88);  // X
        Block.Poke(dirLba, 10, 84); // T
        Block.Poke(dirLba, 11, 0x20); // ATTR_ARCHIVE
        Block.Poke16(dirLba, 20, (fileClus >> 16) & 65535);
        Block.Poke16(dirLba, 26, fileClus & 65535);
        Block.Poke32(dirLba, 28, 71); // size (70 chars + '\n')

        // "M12 is an x64 microkernel-based POSIX compatible OS implemented
        // in C#.\n" - 71 bytes, all in the file's first sector (same text
        // build.sh mcopies onto its image).
        long fileLba = ClusterToLba(fileClus);
        Block.Poke(fileLba, 0, 77);   // M
        Block.Poke(fileLba, 1, 49);   // 1
        Block.Poke(fileLba, 2, 50);   // 2
        Block.Poke(fileLba, 3, 32);   // ' '
        Block.Poke(fileLba, 4, 105);  // i
        Block.Poke(fileLba, 5, 115);  // s
        Block.Poke(fileLba, 6, 32);   // ' '
        Block.Poke(fileLba, 7, 97);   // a
        Block.Poke(fileLba, 8, 110);  // n
        Block.Poke(fileLba, 9, 32);   // ' '
        Block.Poke(fileLba, 10, 120); // x
        Block.Poke(fileLba, 11, 54);  // 6
        Block.Poke(fileLba, 12, 52);  // 4
        Block.Poke(fileLba, 13, 32);  // ' '
        Block.Poke(fileLba, 14, 109); // m
        Block.Poke(fileLba, 15, 105); // i
        Block.Poke(fileLba, 16, 99);  // c
        Block.Poke(fileLba, 17, 114); // r
        Block.Poke(fileLba, 18, 111); // o
        Block.Poke(fileLba, 19, 107); // k
        Block.Poke(fileLba, 20, 101); // e
        Block.Poke(fileLba, 21, 114); // r
        Block.Poke(fileLba, 22, 110); // n
        Block.Poke(fileLba, 23, 101); // e
        Block.Poke(fileLba, 24, 108); // l
        Block.Poke(fileLba, 25, 45);  // -
        Block.Poke(fileLba, 26, 98);  // b
        Block.Poke(fileLba, 27, 97);  // a
        Block.Poke(fileLba, 28, 115); // s
        Block.Poke(fileLba, 29, 101); // e
        Block.Poke(fileLba, 30, 100); // d
        Block.Poke(fileLba, 31, 32);  // ' '
        Block.Poke(fileLba, 32, 80);  // P
        Block.Poke(fileLba, 33, 79);  // O
        Block.Poke(fileLba, 34, 83);  // S
        Block.Poke(fileLba, 35, 73);  // I
        Block.Poke(fileLba, 36, 88);  // X
        Block.Poke(fileLba, 37, 32);  // ' '
        Block.Poke(fileLba, 38, 99);  // c
        Block.Poke(fileLba, 39, 111); // o
        Block.Poke(fileLba, 40, 109); // m
        Block.Poke(fileLba, 41, 112); // p
        Block.Poke(fileLba, 42, 97);  // a
        Block.Poke(fileLba, 43, 116); // t
        Block.Poke(fileLba, 44, 105); // i
        Block.Poke(fileLba, 45, 98);  // b
        Block.Poke(fileLba, 46, 108); // l
        Block.Poke(fileLba, 47, 101); // e
        Block.Poke(fileLba, 48, 32);  // ' '
        Block.Poke(fileLba, 49, 79);  // O
        Block.Poke(fileLba, 50, 83);  // S
        Block.Poke(fileLba, 51, 32);  // ' '
        Block.Poke(fileLba, 52, 105); // i
        Block.Poke(fileLba, 53, 109); // m
        Block.Poke(fileLba, 54, 112); // p
        Block.Poke(fileLba, 55, 108); // l
        Block.Poke(fileLba, 56, 101); // e
        Block.Poke(fileLba, 57, 109); // m
        Block.Poke(fileLba, 58, 101); // e
        Block.Poke(fileLba, 59, 110); // n
        Block.Poke(fileLba, 60, 116); // t
        Block.Poke(fileLba, 61, 101); // e
        Block.Poke(fileLba, 62, 100); // d
        Block.Poke(fileLba, 63, 32);  // ' '
        Block.Poke(fileLba, 64, 105); // i
        Block.Poke(fileLba, 65, 110); // n
        Block.Poke(fileLba, 66, 32);  // ' '
        Block.Poke(fileLba, 67, 67);  // C
        Block.Poke(fileLba, 68, 35);  // #
        Block.Poke(fileLba, 69, 46);  // .
        Block.Poke(fileLba, 70, 10);  // \n
        Block.Sync();
    }

    // ReadAt's seek cache: cluster number seekIndex of the chain starting at
    // seekStart is seekClus - the next read of the same file resumes there
    // instead of walking the chain from its start again (a 30 MB file read
    // in parts was quadratic). Any FAT write forgets it (0 = none).
    private static int seekStart, seekIndex, seekClus;

    // first-fit allocation without rescanning the used start of the volume:
    // no cluster below allocHint is free (AllocCluster, FAT writes of 0)
    private static int allocHint;

    private static void WriteFatEntry(int index, int value)
    {
        seekStart = 0;
        if (value == 0 && index < allocHint)
            allocHint = index;
        // Cluster range validation: every caller is expected to
        // already only pass a validated cluster number, but this is the
        // ONE place that turns a cluster number into a raw disk sector
        // offset - a bounds check here is what actually stops a bad index
        // (however it got here) from computing a write far outside the
        // FAT's own on-disk region, instead of just hoping every current
        // and future caller gets its own check right.
        if (IsValidClus(index) == 0)
            return;
        // each FAT starts at rsvdSec, entry is 4 bytes
        int off = index * 4;
        int fat0 = rsvdSec + (off / 512);
        int o0 = off % 512;
        Block.Poke32(fat0, o0, value);
        if (numFats > 1)
        {
            int fat1 = rsvdSec + fatSz + (off / 512);
            Block.Poke32(fat1, o0, value);
        }
    }

    private static int ReadFatEntry(int index)
    {
        // Same reasoning as WriteFatEntry above. 0 is a safe sentinel
        // on an invalid index - every caller's own "clus >= 2" loop
        // condition already treats a 0 next-pointer as "free/chain end",
        // so this can never itself cause a loop to continue or point
        // anywhere.
        if (IsValidClus(index) == 0)
            return 0;
        int off = index * 4;
        int fat0 = rsvdSec + (off / 512);
        int o0 = off % 512;
        // A failed read is FatReadFail, never the 0 Peek32 returns then: 0
        // is "free" (AllocCluster would hand out a used cluster) or "end of
        // chain" (a size check would call the entry corrupt, a walker would
        // relink or cut a chain it never read). FatReadFail is < 2, so every
        // "clus >= 2" walk still stops on it; the walkers that decide or
        // change something check for it (or Block.ReadFailures) themselves.
        int e0 = Block.ReadFailures();
        int v = Block.Peek32(fat0, o0) & 0x0FFFFFFF;
        if (Block.ReadFailures() != e0)
            return FatReadFail;
        return v;
    }

    private const int FatReadFail = -1;   // ReadFatEntry: the FAT sector could not be read

    // long: a cluster past 2^31 sectors (1 TiB) - a volume is up to 2^32 - 1
    // sectors
    private static long ClusterToLba(int clus)
    {
        return dataStart + (long)(clus - 2) * secPerClus;
    }

    /// <summary>
    /// Byte-level read/write within a cluster that may span multiple 512-byte
    /// sectors (clusBytes > 512) - offInClus can be up to clusBytes-1, so it's
    /// translated to the right sector (Block.Peek/Poke only ever see an
    /// offset < 512, which is the only offset they accept).
    /// </summary>
    private static int ClusPeek(long lba, int offInClus)
    {
        return Block.Peek(lba + offInClus / 512, offInClus % 512);
    }

    private static void ClusPoke(long lba, int offInClus, int b)
    {
        Block.Poke(lba + offInClus / 512, offInClus % 512, b);
    }

    // 16/32-bit variants for the multi-byte directory-entry fields (cluster
    // hi/lo, size). Safe to use lba+off/512 with a single fixed sub-offset
    // here because every directory entry is 32 bytes and 512 is a multiple
    // of 32, so no entry field ever straddles a sector boundary - offInClus
    // and offInClus+3 always resolve to the same physical sector.
    private static int ClusPeek16(long lba, int offInClus)
    {
        return Block.Peek16(lba + offInClus / 512, offInClus % 512);
    }

    private static void ClusPoke16(long lba, int offInClus, int value)
    {
        Block.Poke16(lba + offInClus / 512, offInClus % 512, value);
    }

    private static int ClusPeek32(long lba, int offInClus)
    {
        return Block.Peek32(lba + offInClus / 512, offInClus % 512);
    }

    private static void ClusPoke32(long lba, int offInClus, int value)
    {
        Block.Poke32(lba + offInClus / 512, offInClus % 512, value);
    }

    // ---- directory scan cursor ----
    //
    // A directory is a FAT chain like any file's, so its 32-byte entries
    // are not confined to one cluster. These four functions are the single
    // place that walks a directory across cluster boundaries; every scan
    // site (ListCluster, FindInDir, and the free-slot search in Create/
    // MkDir) goes through DirScanStart/DirScanNext instead of indexing
    // ent*32 into one fixed cluster, so all of them see the whole chain.
    private static int scanClus;
    private static long scanLba;
    private static int scanEntInClus;
    private static int scanSteps;

    private static void DirScanStart(int dirClus)
    {
        scanClus = dirClus;
        scanEntInClus = 0;
        scanSteps = 0;
        scanLba = (dirClus >= 2 && dirClus < maxDataClus + 2) ? ClusterToLba(dirClus) : -1;
    }

    /// <summary>
    /// Returns the byte offset (within DirScanLba()) of the next directory
    /// entry slot, advancing across a cluster boundary via the FAT chain as
    /// needed. Returns -1 once the chain ends - including a cyclic or
    /// out-of-volume-range chain, guarded the same way the file-data walkers
    /// in ReadAt/Truncate/Delete are (steps bounded by maxDataClus, cluster
    /// numbers checked against the real volume range, not just the generic
    /// FAT32 reserved/EOC threshold).
    /// </summary>
    private static int DirScanNext()
    {
        int entriesPerClus = clusBytes / 32;
        if (scanLba < 0) return -1;
        if (scanEntInClus >= entriesPerClus)
        {
            // scanClus keeps the last real cluster at the end of the chain:
            // FindFreeDirRun grows a full directory from it (it used to become
            // the EOC marker here, so a full directory could never grow).
            int next = ReadFatEntry(scanClus);
            scanSteps = scanSteps + 1;
            if (next < 2 || next >= maxDataClus + 2 || scanSteps > maxDataClus)
            {
                scanLba = -1;
                return -1;
            }
            scanClus = next;
            scanLba = ClusterToLba(scanClus);
            scanEntInClus = 0;
        }
        int baseOff = scanEntInClus * 32;
        scanEntInClus = scanEntInClus + 1;
        return baseOff;
    }

    private static long DirScanLba() { return scanLba; }

    /// <summary>Last cluster the cursor actually visited (for growing the chain).</summary>
    private static int DirScanLastClus() { return scanClus; }

    // Filled by FindFreeDirRun(): the (lba, baseOff) of each of the `count`
    // slots it found/created, in on-disk order - for an LFN-backed name that
    // means [0..count-2] are the long-name entries (highest sequence number
    // first) and [count-1] is the short-name entry; for a plain 8.3 name
    // count is 1 and only [0] is used. Allocated once in Initialize().
    private static long[] freeSlotLba;
    private static int[] freeSlotOff;
    private const int MaxLfnSlots = 21; // 20 LFN entries (255 chars) + 1 short entry

    /// <summary>
    /// Scan dirClus's whole chain for `count` CONSECUTIVE free (0x00 or 0xE5)
    /// entry slots - a name needing N long-name entries needs N+1 slots in a
    /// row, immediately adjacent, so a partial match (a shorter free gap)
    /// doesn't count and resets the run. Grows the chain with fresh clusters
    /// (each fully zeroed by AllocCluster, so entirely free) until enough
    /// slots exist if the current chain doesn't have them. Returns 0 on
    /// success (results in freeSlotLba/freeSlotOff), -1 on failure.
    /// </summary>
    private static int FindFreeDirRun(int dirClus, int count)
    {
        if (count > MaxLfnSlots) return -1;
        // a read that failed reads as a free slot (c0 0) or as the end of the
        // directory (DirScanNext): neither may be written over or grown from
        int e0 = Block.ReadFailures();
        DirScanStart(dirClus);
        int have = 0;
        int baseOff = DirScanNext();
        while (baseOff >= 0)
        {
            long lba = DirScanLba();
            int c0 = ClusPeek(lba, baseOff);
            if (c0 == 0 || c0 == 0xE5)
            {
                freeSlotLba[have] = lba;
                freeSlotOff[have] = baseOff;
                have = have + 1;
                if (have >= count)
                {
                    if (ReadFailedSince(e0) != 0) return Capability.Fail(Capability.EIO);
                    return 0;
                }
            }
            else
            {
                have = 0; // run broken by an occupied slot
            }
            baseOff = DirScanNext();
        }
        if (ReadFailedSince(e0) != 0) return Capability.Fail(Capability.EIO);
        int lastClusOfChain = DirScanLastClus();
        while (have < count)
        {
            if (lastClusOfChain < 2 || lastClusOfChain >= maxDataClus + 2) return -1;
            int newClus = AllocCluster();
            if (newClus < 0) return -1;
            WriteFatEntry(lastClusOfChain, newClus);
            lastClusOfChain = newClus;
            long newLba = ClusterToLba(newClus);
            int entriesPerClus = clusBytes / 32;
            int e = 0;
            while (e < entriesPerClus && have < count)
            {
                freeSlotLba[have] = newLba;
                freeSlotOff[have] = e * 32;
                have = have + 1;
                e = e + 1;
            }
        }
        return 0;
    }

    /// <summary>ASCII length of the path component at namePtr (up to '\0' or '/').</summary>
    private static int NameLen(nint namePtr)
    {
        nint p = namePtr;
        if ((UserCopy.PathByte(p)) == 47) p = p + 1;
        int n = 0;
        while (true)
        {
            int ch = UserCopy.PathByte(p);
            if (ch == 0 || ch == 47) break;
            n = n + 1;
            p = p + 1;
        }
        return n;
    }

    // 11-byte 8.3 alias scratch for GenerateShortAlias(), allocated once in
    // Initialize(). Only meaningful right after GenerateShortAlias() runs.
    private static int[] shortNameScratch;

    // A read that failed counts as a collision (the next ~n is tried): an
    // alias the unread slots may already hold is never handed out.
    private static int ShortAliasCollides(int dirClus)
    {
        int e0 = Block.ReadFailures();
        DirScanStart(dirClus);
        int baseOff = DirScanNext();
        while (baseOff >= 0)
        {
            long lba = DirScanLba();
            int c0 = ClusPeek(lba, baseOff);
            if (c0 != 0 && c0 != 0xE5)
            {
                int attr = ClusPeek(lba, baseOff + 11);
                if ((attr & 0x0F) != 0x0F)
                {
                    int match = 1;
                    int i = 0;
                    while (i < 11)
                    {
                        if (ClusPeek(lba, baseOff + i) != shortNameScratch[i]) { match = 0; break; }
                        i = i + 1;
                    }
                    if (match != 0) return 1;
                }
            }
            baseOff = DirScanNext();
        }
        if (Block.ReadFailures() != e0) return 1;
        return 0;
    }

    /// <summary>
    /// Builds an 8.3 alias for namePtr into shortNameScratch: first 6 chars
    /// of the base (uppercased, invalid-for-8.3 bytes replaced with '_') plus
    /// "~1", first 3 of the extension. Bumps the numeric tail (~1..~9) if it
    /// collides with an existing short name in dirClus - a simple, bounded
    /// scheme (real VFAT drivers do the same for the common case; this
    /// driver's directories are never large enough to need a wider tail).
    /// </summary>
    private static void GenerateShortAlias(int dirClus, nint namePtr)
    {
        nint p = namePtr;
        if ((UserCopy.PathByte(p)) == 47) p = p + 1;

        int i = 0;
        while (i < 11) { shortNameScratch[i] = 32; i = i + 1; }

        i = 0;
        while (i < 6)
        {
            int ch = UserCopy.PathByte(p);
            if (ch == 0 || ch == 46 || ch == 47) break;
            if (ch >= 97 && ch <= 122) ch = ch - 32;
            if (ch == 32) ch = 95;
            shortNameScratch[i] = ch;
            p = p + 1;
            i = i + 1;
        }
        while (true)
        {
            int ch = UserCopy.PathByte(p);
            if (ch == 0 || ch == 46 || ch == 47) break;
            p = p + 1;
        }
        shortNameScratch[6] = 126; // '~'
        shortNameScratch[7] = 49;  // '1'

        if ((UserCopy.PathByte(p)) == 46)
        {
            p = p + 1;
            i = 0;
            while (i < 3)
            {
                int ch = UserCopy.PathByte(p);
                if (ch == 0 || ch == 47) break;
                if (ch >= 97 && ch <= 122) ch = ch - 32;
                if (ch == 32) ch = 95;
                shortNameScratch[8 + i] = ch;
                p = p + 1;
                i = i + 1;
            }
        }

        int suffix = 1;
        while (suffix <= 9 && ShortAliasCollides(dirClus) != 0)
        {
            suffix = suffix + 1;
            shortNameScratch[7] = 48 + suffix;
        }
    }

    private static void PokeShortNameFromScratch(long lba, int baseOff)
    {
        int i = 0;
        while (i < 11)
        {
            ClusPoke(lba, baseOff + i, shortNameScratch[i]);
            i = i + 1;
        }
    }

    /// <summary>
    /// Writes one LFN (attr 0x0F) entry: sequence/last-entry byte, up to 13
    /// UTF-16LE (ASCII, zero high byte - see the LFN section comment above)
    /// characters of namePtr's name starting at (seq-1)*13, a NUL terminator
    /// once the name ends, 0xFFFF padding after that, and the short name's
    /// checksum every LFN entry carries redundantly.
    /// </summary>
    private static void WriteLfnEntry(long lba, int baseOff, int seq, int isLast, nint namePtr, int nameLen, int checksum)
    {
        int seqByte = seq | (isLast != 0 ? 0x40 : 0);
        ClusPoke(lba, baseOff, seqByte);
        nint p = namePtr;
        if ((UserCopy.PathByte(p)) == 47) p = p + 1;
        int pos = (seq - 1) * 13;
        int k = 0;
        int ended = 0;
        while (k < 13)
        {
            int off = LfnCharOffset(k);
            int idx = pos + k;
            int lo; int hi;
            if (ended != 0) { lo = 255; hi = 255; }
            else if (idx < nameLen) { lo = UserCopy.PathByte(p + idx); hi = 0; }
            else { lo = 0; hi = 0; ended = 1; }
            ClusPoke(lba, baseOff + off, lo);
            ClusPoke(lba, baseOff + off + 1, hi);
            k = k + 1;
        }
        ClusPoke(lba, baseOff + 11, 0x0F);
        ClusPoke(lba, baseOff + 12, 0);
        ClusPoke(lba, baseOff + 13, checksum);
        ClusPoke16(lba, baseOff + 26, 0);
    }

    // ---- VFAT long file names (LFN) ----
    //
    // A path reaches this server as UTF-8 bytes (Sys.cs PathZ), and a long
    // name stores them one byte per UTF-16LE code unit, the high byte 0;
    // reading keeps the low byte of each. So any name Magnos wrote reads back
    // the same (`test text`), but a non-ASCII one shows as garbage on another
    // system, and one another system wrote reads back mangled here - a known
    // limitation: LFN entries should hold the name's UTF-16.
    //
    // An LFN name is stored as a run of attr-0x0F entries immediately
    // before its 8.3 short-name entry, highest sequence number first (closest
    // to the top of the run), each holding up to 13 characters of the name
    // at position (seq-1)*13. lfnBuf/lfnLen/lfnChecksum accumulate one such
    // run while a directory scan passes over it; LfnTakePending() is called
    // once the short-name entry is reached, and validates the run against
    // that short name's checksum (VFAT spec: a short name's checksum is
    // stored redundantly in every one of its LFN entries specifically so a
    // reader can detect a mismatched/orphaned run like this).
    private static int[] lfnBuf;
    private static int lfnLen;       // 0 = no valid run pending
    private static int lfnChecksum;  // checksum byte from the run's 0x40 (last) entry
    private static long[] lfnEntryLba; // (lba,off) of each LFN entry accumulated so far
    private static int[] lfnEntryOff; // in the run currently being read
    private static int lfnEntryCount;
    private static int lastLfnCount;  // entries confirmed valid for the short entry LfnTakePending() was last called on - read by Delete()/RmDir() to erase them too

    private static void LfnClearPending() { lfnLen = 0; lfnEntryCount = 0; }

    private static int LfnCharOffset(int k)
    {
        if (k < 5) return 1 + k * 2;
        if (k < 11) return 14 + (k - 5) * 2;
        return 28 + (k - 11) * 2;
    }

    private static void LfnAccumulate(long lba, int baseOff)
    {
        int seqByte = ClusPeek(lba, baseOff);
        int seq = seqByte & 0x1F;
        if (seq < 1 || seq > 20) { lfnLen = 0; lfnEntryCount = 0; return; }
        if ((seqByte & 0x40) != 0)
        {
            lfnChecksum = ClusPeek(lba, baseOff + 13);
            lfnLen = seq * 13; // provisional; shrinks below if this entry's
                               // own text ends before its 13th char
            lfnEntryCount = 0;
            // Clear the whole provisional span up front: a corrupted stream
            // could have a middle entry end early (a bare terminator is only
            // ever valid on THIS - the 0x40/last - entry per spec), which
            // would otherwise leave a gap holding whatever an unrelated
            // earlier file's name left behind in this reused buffer.
            int z = 0;
            while (z < lfnLen) { lfnBuf[z] = 0; z = z + 1; }
        }
        if (lfnEntryCount < 20)
        {
            lfnEntryLba[lfnEntryCount] = lba;
            lfnEntryOff[lfnEntryCount] = baseOff;
            lfnEntryCount = lfnEntryCount + 1;
        }
        int pos = (seq - 1) * 13;
        int k = 0;
        while (k < 13)
        {
            int off = LfnCharOffset(k);
            int lo = ClusPeek(lba, baseOff + off);
            int hi = ClusPeek(lba, baseOff + off + 1);
            if (lo == 0 && hi == 0)
            {
                if ((seqByte & 0x40) != 0) lfnLen = pos + k;
                break;
            }
            if (pos + k < 255) lfnBuf[pos + k] = lo;
            k = k + 1;
        }
    }

    private static int ShortNameChecksum(long lba, int baseOff)
    {
        int sum = 0;
        int i = 0;
        while (i < 11)
        {
            int b = ClusPeek(lba, baseOff + i);
            sum = (((sum & 1) << 7) | ((sum >> 1) & 0x7F)) + b;
            sum = sum & 255;
            i = i + 1;
        }
        return sum;
    }

    /// <summary>
    /// Called once a short-name entry is reached. Returns the pending long
    /// name's length if it checksum-matches this short name (0 otherwise,
    /// meaning "no long name - use the 8.3 short name"). Always consumes the
    /// pending state either way, so a stale/orphaned run never leaks onto an
    /// unrelated later entry.
    /// </summary>
    private static int LfnTakePending(long lba, int baseOff)
    {
        int len = lfnLen;
        int count = lfnEntryCount;
        lfnLen = 0;
        lfnEntryCount = 0;
        if (len <= 0 || ShortNameChecksum(lba, baseOff) != lfnChecksum)
        {
            lastLfnCount = 0;
            return 0;
        }
        lastLfnCount = count;
        return len;
    }

    private static int LfnNameByte(int i) { return lfnBuf[i]; }

    /// <summary>Erases (marks 0xE5) the LFN run captured by the last successful LfnTakePending().</summary>
    private static void EraseLastLfnRun()
    {
        int i = 0;
        while (i < lastLfnCount)
        {
            ClusPoke(lfnEntryLba[i], lfnEntryOff[i], 0xE5);
            i = i + 1;
        }
        lastLfnCount = 0;
    }

    /// <summary>Case-insensitive match of namePtr's path component against the len bytes in lfnBuf.</summary>
    private static int LfnNameMatch(int len, nint namePtr)
    {
        nint p = namePtr;
        if ((UserCopy.PathByte(p)) == 47) p = p + 1;
        int i = 0;
        while (i < len)
        {
            int ch = UserCopy.PathByte(p);
            if (ch == 0 || ch == 47) return 0;
            int a = ch; if (a >= 97 && a <= 122) a = a - 32;
            int b = lfnBuf[i]; if (b >= 97 && b <= 122) b = b - 32;
            if (a != b) return 0;
            p = p + 1;
            i = i + 1;
        }
        int trailing = UserCopy.PathByte(p);
        if (trailing != 0 && trailing != 47) return 0;
        return 1;
    }

    /// <summary>
    /// True (non-zero) iff name (ASCII, '\0' or '/'-terminated at namePtr)
    /// needs an LFN run to represent: doesn't fit the 8.3 shape (base >8,
    /// ext >3, more than one dot, empty base) or has a lowercase letter: the
    /// short name is stored uppercase (WriteName83), so without an LFN run
    /// "b.txt" would list back as "B.TXT" - names keep their case, as on
    /// Linux vfat.
    /// Lookup stays case-insensitive either way.
    /// </summary>
    private static int NeedsLfn(nint namePtr)
    {
        nint p = namePtr;
        if ((UserCopy.PathByte(p)) == 47) p = p + 1;
        int baseLen = 0;
        int dots = 0;
        int extLen = 0;
        while (true)
        {
            int ch = UserCopy.PathByte(p);
            if (ch == 0 || ch == 47) break;
            if (ch >= 97 && ch <= 122) return 1;            // lowercase: keep the case
            if (ch == 46)
            {
                dots = dots + 1;
                if (dots > 1) return 1;
                extLen = 0;
            }
            else if (dots == 0)
                baseLen = baseLen + 1;
            else
                extLen = extLen + 1;
            p = p + 1;
        }
        if (baseLen == 0 || baseLen > 8 || extLen > 3) return 1;
        return 0;
    }

    /// <summary>
    /// List root short names into user buffer as "NAME.EXT NAME2.EXT ..." (max ~200 chars).
    /// Returns length written (excluding NUL), or -1.
    /// </summary>

    private static int lastClus;
    // File offsets/sizes -> long: raw on-disk FAT32
    // DIR_FileSize is a 4-byte UNSIGNED field (spec max 4GiB-1), but this
    // driver reads it via ClusPeek32() -> Block.Peek32(), which reconstructs
    // the 4 bytes into a plain (signed) `int` - a size with the top bit set
    // (>=2GiB) used to read back as a NEGATIVE int, silently breaking every
    // size comparison downstream (offset >= fileSize, capacity >= size,
    // ...) for any such file. Fixed at the one place a directory entry's
    // size is ever extracted (FindInDir, below): zero-extend it into a
    // `long` there (`(long)(uint)raw`, not a plain `(long)raw` cast - that
    // would still sign-extend and reproduce the exact same bug one type
    // wider) so it's representable correctly for the whole 0..4GiB-1 range.
    // lastSize/targetSize and everything downstream (ReadAt/WriteAt/
    // ReadAtKernel/WriteAtKernel/EnsureClusterAt/ValidateChainCapacity/
    // UpdateDirSize, IFileSystem.ReadAt/WriteAt, VFS's InoSize/ofdPos) widen
    // to `long` to carry that value/byte-offset math correctly; only the
    // final ON-DISK write (UpdateDirSize) narrows back to the real 4-byte
    // field via a plain truncating `(int)` cast (correct there - it's
    // writing the same low 32 bits back, not reinterpreting them).
    private static long lastSize;
    private static long lastDirLba;
    private static int lastDirOff;

    public static int Lookup(nint pathPtr)
    {
        return LookupAny(pathPtr);
    }

    public static int GetLastCluster() { return lastClus; }
    public static long GetLastSize() { return lastSize; }
    public static int GetLastMtime() { return lastMtime; }

    // NOTE: ReadAt used to take 5 parameters (startClus, fileSize, offset,
    // userBuf, len), but the AOT compiler's call codegen only handles up to
    // 4 arguments correctly (see README "AOT notes" - "Max 4 arguments per
    // method"). A 5th argument silently scrambles register assignment for
    // EVERY argument (not just the extra one), which is why `fattest`
    // always failed with 'F': the real bug was garbage arguments reaching
    // Fat.ReadAt, not the FAT logic itself.
    //
    // Fix: startClus/fileSize move into a tiny "current target" state (same
    // pattern already used by Lookup's lastClus/lastSize), set once via
    // SetTarget(), so ReadAt itself only needs 3 parameters.
    private static int targetClus;
    private static long targetSize;

    // Directory entry whose size field a write updates. SetTarget defaults
    // it to the most recent lookup (right for kernel callers that look up
    // and write in one go); VFS overrides it with the location recorded in
    // the inode at open time via SetTargetDir, since other lookups can run
    // between an open() and its write()s.
    private static long targetDirLba;
    private static int targetDirOff;

    public static void SetTarget(int startClus, long fileSize)
    {
        targetClus = startClus;
        targetSize = fileSize;
        targetDirLba = lastDirLba;
        targetDirOff = lastDirOff;
    }

    public static void SetTargetDir(long dirLba, int dirOff)
    {
        targetDirLba = dirLba;
        targetDirOff = dirOff;
    }

    public static long GetLastDirLba() { return lastDirLba; }
    public static int GetLastDirOff() { return lastDirOff; }

    public static int ReadAt(long offset, nint userBuf, int len)
    {
        int startClus = targetClus;
        long fileSize = targetSize;
        if (ready == 0) return -1;
        if (startClus < 2) return -1;
        if (offset < 0 || len <= 0) return 0;
        if (offset >= fileSize) return 0;
        if (UserAccess.IsValidUserBufferForWrite(userBuf, len) == 0) return Capability.Fail(Capability.EFAULT);
        // a chain that "ends early" or data that could not be copied because
        // a read failed is an I/O error, not corruption (CorruptOrIo)
        int e0 = Block.ReadFailures();

        long remainL = fileSize - offset;
        if (remainL > len) remainL = len;
        int remain = (int)remainL; // safe: clamped to <= len (int) just above

        // maxDataClus is an upper bound on how many DISTINCT clusters a
        // legitimate (acyclic) chain can ever visit. clus is also checked
        // against the volume's own real cluster range, not just the generic
        // FAT32 reserved/EOC marker threshold (0x0FFFFFF8) - a corrupted FAT
        // can point to a cluster number that's a syntactically plausible
        // FAT32 value but doesn't exist on this particular volume. Together
        // these two checks are what keep a corrupted chain (including a
        // cycle like A -> B -> C -> B) from spinning forever: this is a
        // pure read of ReadFatEntry(), nothing here mutates the chain to
        // force termination on its own the way Truncate()/Delete() do.
        int steps = 0;
        int clus = startClus;
        long skip = offset;
        int idx = 0;
        long want = offset / clusBytes;
        if (seekStart == startClus && seekStart != 0 && seekIndex <= want && seekIndex > 0)
        {
            clus = seekClus;
            idx = seekIndex;
            steps = seekIndex;
            skip = offset - (long)seekIndex * clusBytes;
        }
        while (skip >= clusBytes && clus >= 2 && clus < maxDataClus + 2 && steps <= maxDataClus)
        {
            skip = skip - clusBytes;
            clus = ReadFatEntry(clus);
            steps = steps + 1;
            idx = idx + 1;
        }
        if (clus >= 2 && clus < maxDataClus + 2)
        {
            seekStart = startClus;
            seekIndex = idx;
            seekClus = clus;
        }
        if (clus < 2 || clus >= maxDataClus + 2)
        {
            // Offset was already checked < fileSize above, so failing
            // to even reach it here means the chain ran out (or looped)
            // sooner than the file's own claimed size promised - exactly
            // the size-vs-chain corruption class ValidateChainCapacity
            // guards at lookup time; this is the same signal surfacing mid-
            // read instead (e.g. the chain was corrupted after that check).
            CorruptOrIo(e0, null);
            return 0;
        }

        int written = 0;
        int posInClus = (int)skip; // safe: the loop above only exits this way once skip < clusBytes (int-sized)
        while (written < remain && clus >= 2 && clus < maxDataClus + 2 && steps <= maxDataClus)
        {
            long lba = ClusterToLba(clus);
            int chunk = clusBytes - posInClus;
            if (chunk > remain - written) chunk = remain - written;
            int i = 0;
            while (i < chunk)
            {
                int o = posInClus + i;
                if (FsShim.Local != 0)
                {
                    // the server's own RPC data window: a sector's run per
                    // cache lookup, recorded as written (the reply's output
                    // length) exactly as UserCopy.WriteU8ToUser does per byte
                    int run = 512 - (o % 512);
                    if (run > chunk - i)
                        run = chunk - i;
                    nint dst = userBuf + written + i;
                    if (RPCServer.InData(dst, run) == 0)
                        return written + i;
                    if (Block.CopyOut(lba + o / 512, o % 512, dst, run) != 0)
                    {
                        ReadFailedSince(e0);
                        return written + i;
                    }
                    RPCServer.Wrote(dst, run);
                    i = i + run;
                }
                else
                {
                    PutUser(userBuf, written + i, ClusPeek(lba, o));
                    i = i + 1;
                }
            }
            written = written + chunk;
            posInClus = 0;
            clus = ReadFatEntry(clus);
            steps = steps + 1;
        }
        // Stopped early (written < remain) because the chain ended/
        // looped before the claimed size said it would - see the identical
        // reasoning above. (A byte-wise copy, not FsShim.Local, sees a failed
        // read only as zeros: the count says it.)
        if (written < remain)
            CorruptOrIo(e0, null);
        else
            ReadFailedSince(e0);
        return written;
    }

    public static int ListRoot(nint userBuf, int maxLen)
    {
        return ListCluster(rootClus, userBuf, maxLen);
    }

    /// <summary>List a directory by cluster (for directory FDs).</summary>
    public static int ListDirCluster(int dirClus, nint userBuf, int maxLen)
    {
        return ListCluster(dirClus, userBuf, maxLen);
    }

    public static int ListDir(nint pathPtr, nint userBuf, int maxLen)
    {
        if (ready == 0) return Capability.Fail(Capability.EINVAL);
        if (maxLen < 2) return Capability.Fail(Capability.EINVAL);
        int dirClus = rootClus;
        if (pathPtr != 0)
        {
            if (UserAccess.IsValidUserCString(pathPtr) == 0)
                return Capability.Fail(Capability.EFAULT);
            int ch0 = UserCopy.PathByte(pathPtr);
            if (ch0 != 0)
            {
                ClearCorrupt();
                if (ResolveDir(pathPtr) != 0)
                {
                    if (WasCorrupt() != 0)
                        return Capability.Fail(Capability.EIO);
                    return Capability.Fail(Capability.ENOENT);
                }
                dirClus = lastClus;
            }
        }
        return ListCluster(dirClus, userBuf, maxLen);
    }

    private static int ListCluster(int dirClus, nint userBuf, int maxLen)
    {
        if (maxLen < 2) return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserBufferForWrite(userBuf, maxLen) == 0)
            return Capability.Fail(Capability.EFAULT);
        int outPos = 0;
        int rf0 = Block.ReadFailures();  // a failed read ends the listing early: EIO, not a short directory
        DirScanStart(dirClus);
        int baseOff = DirScanNext();
        while (baseOff >= 0)
        {
            long dirLba = DirScanLba();
            int c0 = ClusPeek(dirLba, baseOff);
            if (c0 == 0) break;
            if (c0 == 0xE5) { LfnClearPending(); baseOff = DirScanNext(); continue; }
            int attr = ClusPeek(dirLba, baseOff + 11);
            if ((attr & 0x0F) == 0x0F)
            {
                LfnAccumulate(dirLba, baseOff);
                baseOff = DirScanNext();
                continue;
            }
            if ((attr & 0x08) != 0) { LfnClearPending(); baseOff = DirScanNext(); continue; }
            // hidden + system (e.g. the M12JRNL.SYS journal): not listed
            if ((attr & 0x06) == 0x06) { LfnClearPending(); baseOff = DirScanNext(); continue; }
            if (c0 == 46) { LfnClearPending(); baseOff = DirScanNext(); continue; }

            int nameLen = LfnTakePending(dirLba, baseOff);
            // the whole entry (name, '/' of a directory, the space) or none,
            // with the NUL still fitting: the name loops below used to stop
            // at the end but the dot, extension, '/' and space went on past
            // it - cut names, and a listing longer than maxLen that the
            // client copy then wrote past its buffer (`ls /BIN`)
            int need = nameLen;
            if (nameLen <= 0)
            {
                need = 0;
                while (need < 8 && ClusPeek(dirLba, baseOff + need) != 32)
                    need = need + 1;
                if (ClusPeek(dirLba, baseOff + 8) != 32)
                {
                    int el = 0;
                    while (el < 3 && ClusPeek(dirLba, baseOff + 8 + el) != 32)
                        el = el + 1;
                    need = need + 1 + el;
                }
            }
            if ((attr & 0x10) != 0)
                need = need + 1;
            if (outPos + need + 1 > maxLen - 1)
                break;
            int i = 0;
            if (nameLen > 0)
            {
                while (i < nameLen)
                {
                    if (outPos >= maxLen - 2) break;
                    PutUser(userBuf, outPos, LfnNameByte(i));
                    outPos = outPos + 1;
                    i = i + 1;
                }
            }
            else
            {
                // byte 12 (Windows NT, mtools): 0x08 = the base name is
                // lowercase, 0x10 = the extension is (a name like "hello.c"
                // stored without an LFN run)
                int ntCase = ClusPeek(dirLba, baseOff + 12);
                while (i < 8)
                {
                    int ch = ClusPeek(dirLba, baseOff + i);
                    if (ch == 32) break;
                    if (outPos >= maxLen - 3) break;
                    if ((ntCase & 0x08) != 0 && ch >= 65 && ch <= 90)
                        ch = ch + 32;
                    PutUser(userBuf, outPos, ch);
                    outPos = outPos + 1;
                    i = i + 1;
                }
                int e0 = ClusPeek(dirLba, baseOff + 8);
                if (e0 != 32)
                {
                    PutUser(userBuf, outPos, 46);
                    outPos = outPos + 1;
                    i = 0;
                    while (i < 3)
                    {
                        int ch = ClusPeek(dirLba, baseOff + 8 + i);
                        if (ch == 32) break;
                        if ((ntCase & 0x10) != 0 && ch >= 65 && ch <= 90)
                            ch = ch + 32;
                        PutUser(userBuf, outPos, ch);
                        outPos = outPos + 1;
                        i = i + 1;
                    }
                }
            }
            if ((attr & 0x10) != 0)
            {
                PutUser(userBuf, outPos, 47);
                outPos = outPos + 1;
            }
            PutUser(userBuf, outPos, 32);
            outPos = outPos + 1;
            baseOff = DirScanNext();
        }
        if (ReadFailedSince(rf0) != 0)
            return Capability.Fail(Capability.EIO);
        PutUser(userBuf, outPos, 0);
        return outPos;
    }

    /// <summary>
    /// Read file by 8.3 path (user C string, e.g. "README.TXT") into user buffer.
    /// Returns bytes read, or -1.
    /// </summary>
    public static int ReadFile(nint pathPtr, nint userBuf, int maxLen)
    {
        // A bad path is EFAULT, not "not found" (Lookup's failure below is
        // reported as ENOENT).
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (Lookup(pathPtr) != 0)
            return Capability.Fail(Capability.ENOENT);
        SetTarget(lastClus, lastSize);
        return ReadAt(0, userBuf, maxLen);
    }


    private static int targetPosInClus;

    private static int AllocCluster()
    {
        if (testFull != 0)
            return -1;
        int c = allocHint;
        if (c < 2)
            c = 2;
        while (c < maxDataClus + 2)
        {
            if (ReadFatEntry(c) == 0)
            {
                WriteFatEntry(c, 0x0FFFFFFF);
                allocHint = c + 1;
                long lba = ClusterToLba(c);
                // Data mode: the cluster is unreferenced on disk until the
                // transaction allocating it commits.
                Block.TxDataBegin();
                int s = 0;
                while (s < secPerClus)
                {
                    Block.ZeroSector(lba + s);
                    s = s + 1;
                }
                Block.TxDataEnd();
                return c;
            }
            c = c + 1;
        }
        // (a discarded transaction can free clusters below the hint without
        // a FAT write here: one full scan before giving up)
        if (allocHint > 2)
        {
            allocHint = 2;
            return AllocCluster();
        }
        return -1;
    }

    /// <summary>
    /// Write `size` into the directory entry at (dirLba, dirOff) - dirOff
    /// is an offset within the directory CLUSTER (entry index * 32, up to
    /// clusBytes - 32), so it must go through ClusPoke32, never a raw
    /// Block.Poke32 (which silently drops any offset >= 512: the size of
    /// every file past the 16th entry of its directory was never written).
    /// The entry must still be a live file entry owning `clus`; otherwise
    /// (file deleted while open, slot reused, or a stale location) nothing
    /// is written - never another file's entry.
    /// </summary>
    private static void UpdateDirSize(long dirLba, int dirOff, int clus, long size)
    {
        if (DirEntryOwns(dirLba, dirOff, clus) == 0)
            return;
        // Truncating cast is correct here (unlike a read): this writes the
        // real on-disk 4-byte field back, the same low 32 bits regardless
        // of signed/unsigned interpretation - it's the READ side (FindInDir)
        // that must zero- rather than sign-extend those bits back out.
        ClusPoke32(dirLba, dirOff + 28, (int)size);
    }

    private static int DirEntryOwns(long dirLba, int dirOff, int clus)
    {
        if (dirLba <= 0 || clus < 2) return 0;
        if (dirOff < 0 || dirOff > clusBytes - 32 || (dirOff & 31) != 0) return 0;
        int c0 = ClusPeek(dirLba, dirOff);
        if (c0 == 0 || c0 == 0xE5) return 0;
        int attr = ClusPeek(dirLba, dirOff + 11);
        if ((attr & 0x0F) == 0x0F || (attr & 0x18) != 0) return 0; // LFN, volume label, directory
        int hi = ClusPeek16(dirLba, dirOff + 20);
        int lo = ClusPeek16(dirLba, dirOff + 26);
        if (((hi << 16) | lo) != clus) return 0;
        return 1;
    }

    private static int EnsureClusterAt(int startClus, long offset)
    {
        int clus = startClus;
        long off = offset;
        // FAT chain loop detection / maximum traversal count: unlike
        // Truncate/Delete/RmDir's free-chain loops (which zero each FAT
        // entry as they go, so a cycle like A -> B -> C -> B self-
        // terminates the moment it revisits an already-zeroed entry), this
        // loop only ever READS ReadFatEntry() while advancing - nothing
        // here mutates the chain, so a corrupted cycle entirely within
        // valid cluster numbers would otherwise spin forever. A legitimate
        // acyclic chain can visit at most maxDataClus distinct clusters
        // (there are only that many on the whole volume), so exceeding that
        // step count while still "in range" proves a cycle.
        int steps = 0;
        // resume from the seek cache (see ReadAt) - this runs once per
        // cluster of a ReadAtKernel/WriteAtKernel, so walking from the
        // chain's start every time was quadratic in the file size
        int idx = 0;
        if (seekStart == startClus && seekStart != 0 && seekIndex > 0 && seekIndex <= offset / clusBytes)
        {
            clus = seekClus;
            idx = seekIndex;
            steps = seekIndex;
            off = offset - (long)seekIndex * clusBytes;
        }
        while (off >= clusBytes)
        {
            if (steps > maxDataClus)
            {
                MarkCorrupt();
                return -1;
            }
            steps = steps + 1;
            int next = ReadFatEntry(clus);
            if (next == FatReadFail)
            {
                // the link was not read: appending here would cut the rest
                // of the chain off (WriteFatEntry over a live link)
                MarkIoError();
                return -1;
            }
            if (next < 2 || next >= maxDataClus + 2)
            {
                next = AllocCluster();
                if (next < 0)
                    return -1;
                WriteFatEntry(clus, next);
            }
            clus = next;
            off = off - clusBytes;
            idx = idx + 1;
        }
        seekStart = startClus;
        seekIndex = idx;
        seekClus = clus;
        targetPosInClus = (int)off; // safe: loop exits only once off < clusBytes (int-sized)
        return clus;
    }

    /// <summary>
    /// Frees a chain that no directory entry references any more (its
    /// owner's commit set the orphan record to clus - see Block.SetOrphan).
    /// A long chain is freed in several commits; each one carries the
    /// orphan = the first cluster NOT yet freed, and the last one clears
    /// it, so a crash anywhere leaves a record the next mount uses to finish
    /// the job (no leaked clusters, never a live entry pointing at free
    /// clusters). Each entry is zeroed as it goes, so a revisited cluster
    /// reads back 0 and ends the walk; the step bound makes termination
    /// explicit. 0, or -1 when a checkpoint failed: the free stops there
    /// (the volume is read-only until mounted again - Block.TxCheckpoint),
    /// the rest of the chain is left to the orphan record last committed,
    /// which the mount finishes.
    /// </summary>
    private static int FreeChain(int clus)
    {
        int steps = 0;
        int go = 1;
        while (go != 0 && IsValidClus(clus) != 0 && steps <= maxDataClus)
        {
            if (Block.TxNearlyFull() != 0)
            {
                Block.SetOrphan(clus);
                if (Block.TxCheckpoint() != 0)
                    return -1;
            }
            int next = ReadFatEntry(clus);
            if (next == FatReadFail)
            {
                // the rest of the chain is unknown: it stays the orphan
                // record (committed with what was freed), the next mount
                // finishes it - zeroing clus here would leak the rest
                MarkIoError();
                Block.SetOrphan(clus);
                return -1;
            }
            if (next == 0)
                go = 0;
            else
            {
                WriteFatEntry(clus, 0);
                clus = next;
                steps = steps + 1;
            }
        }
        Block.SetOrphan(0);
        return Block.TxCheckpoint();
    }

    // A checkpoint before FreeChain (the unlink, the cut) and the free
    // itself: 0, or EIO when either failed - the operation stops there,
    // the volume read-only until it is mounted again (Block.TxCheckpoint).
    private static int CheckpointAndFree(int clus)
    {
        if (Block.TxCheckpoint() != 0 || FreeChain(clus) != 0)
            return Capability.Fail(Capability.EIO);
        return 0;
    }

    public static int Truncate()
    {
        Block.TxBegin();
        return TxFinish(TruncateOp());
    }

    private static int TruncateOp()
    {
        if (lastClus < 2) return -1;
        if (IsJournalClus(lastClus) != 0) return Capability.Fail(Capability.EPERM);
        // Cut the chain after its first cluster and set size 0 in one
        // commit; only then free the (now unreferenced) tail.
        int clus = ReadFatEntry(lastClus);
        if (clus == FatReadFail)
        {
            MarkIoError();               // the tail is unknown: cut nothing
            return Capability.Fail(Capability.EIO);
        }
        WriteFatEntry(lastClus, 0x0FFFFFFF);
        lastSize = 0;
        targetSize = 0;
        UpdateDirSize(lastDirLba, lastDirOff, lastClus, 0);
        StampEntry(lastDirLba, lastDirOff, lastClus, 0);
        Block.SetOrphan(clus);           // committed WITH the unlink: a crash before the free completes is finished at mount
        if (CheckpointAndFree(clus) != 0)
            return -1;
        long lba = ClusterToLba(lastClus);
        Block.TxDataBegin();
        int s = 0;
        while (s < secPerClus)
        {
            Block.ZeroSector(lba + s);
            s = s + 1;
        }
        Block.TxDataEnd();
        return 0;
    }

    // Close the operation's transaction; a failed commit turns success into
    // EIO (a discarded transaction never reached its commit point).
    private static int TxFinish(int r)
    {
        seekStart = 0;                 // a discarded transaction may have restored chains
        if (Block.TxEnd() != 0 && r >= 0)
            return Capability.Fail(Capability.EIO);
        return r;
    }

    // Every public mutating operation below is one journal transaction:
    // Public(args) { TxBegin; return TxFinish(PublicOp(args)); }. Nested
    // calls (WriteFile -> Truncate/Create/WriteAt) just nest the depth.
    public static int Create(nint pathPtr)
    {
        Block.TxBegin();
        return TxFinish(CreateOp(pathPtr));
    }

    private static int CreateOp(nint pathPtr)
    {
        if (ready == 0) return -1;
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return Capability.Fail(Capability.EFAULT);
        int lookupResult = Lookup(pathPtr);
        if (lookupResult == -2)
            return Capability.Fail(Capability.EIO);
        if (lookupResult == 0)
            return 0;

        // ResolveParent's own internal FindInDir calls (walking each
        // intermediate directory component) already MarkCorrupt() on a bad
        // entry - bracketing here is what turns that into a real EIO
        // instead of ResolveParent's generic "0 = not found" for this call.
        ClearCorrupt();
        nint namePtr = ResolveParent(pathPtr);
        if (namePtr == 0)
        {
            if (WasCorrupt() != 0)
                return Capability.Fail(Capability.EIO);
            return Capability.Fail(Capability.ENOENT);
        }
        int dirClus = lastClus;
        if (ReservedName(dirClus, namePtr) != 0)
            return Capability.Fail(Capability.EPERM);

        int needsLfn = NeedsLfn(namePtr);
        int nameLen = 0;
        int lfnCount = 0;
        if (needsLfn != 0)
        {
            nameLen = NameLen(namePtr);
            if (nameLen > 255) return -1;
            lfnCount = (nameLen + 12) / 13;
            GenerateShortAlias(dirClus, namePtr);
        }
        int slotCount = lfnCount + 1;
        if (FindFreeDirRun(dirClus, slotCount) != 0)
            return -1;

        int shortIdx = slotCount - 1;
        long dirLba = freeSlotLba[shortIdx];
        int baseOff2 = freeSlotOff[shortIdx];

        int clus = AllocCluster();
        if (clus < 0) return -1;

        int i = 0;
        while (i < 32)
        {
            ClusPoke(dirLba, baseOff2 + i, 0);
            i = i + 1;
        }

        if (needsLfn != 0)
            PokeShortNameFromScratch(dirLba, baseOff2);
        else
            WriteName83(dirLba, baseOff2, namePtr);
        ClusPoke(dirLba, baseOff2 + 11, 0x20);
        ClusPoke16(dirLba, baseOff2 + 20, (clus >> 16) & 65535);
        ClusPoke16(dirLba, baseOff2 + 26, clus & 65535);
        ClusPoke32(dirLba, baseOff2 + 28, 0);
        StampEntry(dirLba, baseOff2, clus, 1);

        if (needsLfn != 0)
        {
            int checksum = ShortNameChecksum(dirLba, baseOff2);
            i = 0;
            while (i < lfnCount)
            {
                int seq = lfnCount - i;
                int isLast = (i == 0) ? 1 : 0;
                WriteLfnEntry(freeSlotLba[i], freeSlotOff[i], seq, isLast, namePtr, nameLen, checksum);
                i = i + 1;
            }
        }

        lastClus = clus;
        lastSize = 0;
        lastDirLba = dirLba;
        lastDirOff = baseOff2;
        return 0;
    }

    /// <summary>
    /// The file at pathPtr has no cluster - an empty file another system made
    /// (first cluster 0; Magnos gives every file one: Create, a truncate to
    /// 0 keeps one). It gets one now; its size and times stay. A file's
    /// identity is its first cluster (the VFS inode key, its /M12ORPH name),
    /// and 0 would be the identity of every such file. 0 (lastClus = its
    /// cluster; also when there was nothing to do - a file with a cluster, a
    /// directory: ".." of the root is 0), or -1 + errno (ENOENT, ENOSPC, EIO,
    /// EROFS) with the entry unchanged.
    /// </summary>
    public static int Adopt(nint pathPtr)
    {
        Block.TxBegin();
        int r = TxFinish(AdoptOp(pathPtr));
        if (r < 0)
            lastClus = 0;                    // not on the disk: no identity from it
        return r;
    }

    private static int AdoptOp(nint pathPtr)
    {
        if (ready == 0) return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return Capability.Fail(Capability.EFAULT);
        // this operation's marks only: NoClusterError reads them (a mark an
        // earlier call left would turn a full volume into EIO)
        ClearCorrupt();
        int f = LookupAny(pathPtr);
        if (f == -2)
            return Capability.Fail(Capability.EIO);
        if (f != 0)
            return Capability.Fail(Capability.ENOENT);
        if (lastClus != 0 || lastSize != 0)
            return 0;                        // (size > 0 without a chain: the lookup calls it corrupt)
        long lba = lastDirLba;
        int off = lastDirOff;
        if ((ClusPeek(lba, off + 11) & 0x18) != 0)
            return 0;                        // a directory or a label: not a file's identity
        int clus = AllocCluster();
        if (clus < 0)
            return NoClusterError();
        ClusPoke16(lba, off + 20, (clus >> 16) & 65535);
        ClusPoke16(lba, off + 26, clus & 65535);
        lastClus = clus;
        return 0;
    }

    /// <summary>`test vfscontract` (SYS_FAT_CRASH 23): the empty file at
    /// pathPtr loses its cluster - as another system writes an empty file
    /// (first cluster 0). 0, or -1 + errno (EINVAL: not an empty file with a
    /// cluster).</summary>
    public static int TestUnadopt(nint pathPtr)
    {
        Block.TxBegin();
        return TxFinish(TestUnadoptOp(pathPtr));
    }

    private static int TestUnadoptOp(nint pathPtr)
    {
        if (ready == 0) return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return Capability.Fail(Capability.EFAULT);
        if (LookupFile(pathPtr) != 0)
            return Capability.Fail(Capability.ENOENT);
        int clus = lastClus;
        if (clus < 2 || lastSize != 0 || IsJournalClus(clus) != 0)
            return Capability.Fail(Capability.EINVAL);
        ClusPoke16(lastDirLba, lastDirOff + 20, 0);
        ClusPoke16(lastDirLba, lastDirOff + 26, 0);
        Block.SetOrphan(clus);               // freed as an unlink frees: the entry first, then the chain
        if (CheckpointAndFree(clus) != 0)
            return -1;
        Block.Sync();
        lastClus = 0;
        return 0;
    }

    /// <summary>
    /// Create-or-truncate pathPtr, then write len bytes from a user buffer.
    /// Used by the shell's cp/mv commands (read one file fully into a Heap
    /// buffer via ReadFile, then WriteFile it to the new path). Returns
    /// bytes written, or -1.
    /// </summary>
    public static int WriteFile(nint pathPtr, nint userBuf, int len)
    {
        Block.TxBegin();
        return TxFinish(WriteFileOp(pathPtr, userBuf, len));
    }

    private static int WriteFileOp(nint pathPtr, nint userBuf, int len)
    {
        if (ready == 0) return -1;
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return Capability.Fail(Capability.EFAULT);

        if (Lookup(pathPtr) == 0)
        {
            SetTarget(lastClus, lastSize);
            Truncate();
        }
        else
        {
            if (Create(pathPtr) != 0) return -1;
        }
        SetTarget(lastClus, lastSize);
        int n = WriteAt(0, userBuf, len);
        Block.Sync();
        return n;
    }

    /// <summary>
    /// Removes a file: frees its whole cluster chain and marks its
    /// directory entry free (0xE5). Files only (matches Lookup/LookupAny,
    /// which resolve the final path segment as a file, not a directory).
    /// keep = 1: the VFS has it open - only the name goes; the entry moves to
    /// /M12ORPH until OrphanRelease (FAT32Orphans.cs). 0, 1 = kept
    /// (KeptClus...), or -1 + errno.
    /// </summary>
    public static int Delete(nint pathPtr, int keep)
    {
        Block.TxBegin();
        int r = TxFinish(DeleteOp(pathPtr, keep));
        if (r < 0)
            OrphResync();
        return r;
    }

    private static int DeleteOp(nint pathPtr, int keep)
    {
        if (ready == 0) return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            return Capability.Fail(Capability.EFAULT);
        int found = Lookup(pathPtr);
        if (found == -2)
            return Capability.Fail(Capability.EIO);
        if (found != 0)
            return Capability.Fail(Capability.ENOENT);

        int clus = lastClus;
        if (IsJournalClus(clus) != 0)
            return Capability.Fail(Capability.EPERM);
        if (keep != 0 && clus >= 2)
        {
            if (OrphKeep(lastDirLba, lastDirOff, clus) != 0)
                return -1;
            ClusPoke(lastDirLba, lastDirOff, 0xE5);
            EraseLastLfnRun();
            return 1;
        }
        // Unlink first and commit, then free: the old order (free the chain,
        // then mark the entry) could crash with a live entry pointing at
        // free clusters, which the allocator then hands to another file.
        ClusPoke(lastDirLba, lastDirOff, 0xE5);
        EraseLastLfnRun();
        Block.SetOrphan(clus);           // committed WITH the unlink: a crash before the free completes is finished at mount
        if (CheckpointAndFree(clus) != 0)
            return -1;
        Block.Sync();
        return 0;
    }

    /// <summary>
    /// Rename a file or directory - also into another directory (mv, GCC's
    /// temporary files, mkstemp + rename). A directory
    /// moved to another parent gets its ".." entry rewritten; moving one
    /// into its own subtree is EINVAL (POSIX). keep = 1: a file it replaces
    /// is open - that file is kept, as in Delete. 0, 1 = one was kept, or
    /// -1 + errno. lastClus / lastDirLba / lastDirOff are the renamed entry.
    /// </summary>
    public static int Rename(nint oldPtr, nint newPtr, int keep)
    {
        Block.TxBegin();
        int r = TxFinish(RenameOp(oldPtr, newPtr, keep));
        if (r < 0)
            OrphResync();
        return r;
    }

    private static int RenameOp(nint oldPtr, nint newPtr, int keep)
    {
        if (ready == 0) return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserCString(oldPtr) == 0) return Capability.Fail(Capability.EFAULT);
        if (UserAccess.IsValidUserCString(newPtr) == 0) return Capability.Fail(Capability.EFAULT);

        ClearCorrupt();
        int found = Lookup(oldPtr);
        if (found == -2) return Capability.Fail(Capability.EIO);
        if (found != 0) return Capability.Fail(Capability.ENOENT);
        int oldClus = lastClus;
        if (IsJournalClus(oldClus) != 0) return Capability.Fail(Capability.EPERM);
        long oldLba = lastDirLba;
        int oldOff = lastDirOff;
        int oldIsDir = ClusPeek(oldLba, oldOff + 11) & 0x10;

        // Re-resolve parent of old for parent cluster
        nint oldName = ResolveParent(oldPtr);
        if (oldName == 0) return Capability.Fail(Capability.ENOENT);
        int parentClus = lastClus;

        nint newName = ResolveParent(newPtr);
        if (newName == 0) return Capability.Fail(Capability.ENOENT);
        int newParent = lastClus;
        if (ReservedName(newParent, newName) != 0)
            return Capability.Fail(Capability.EPERM);

        // An existing target file is replaced (POSIX rename): its entry and
        // LFN run are freed in this same transaction, with the orphan record
        // naming its chain, which is freed after the commit (as DeleteOp
        // does) - a power cut leaves the old target or the renamed file
        // under the new name, never neither. A directory target is not
        // replaced: EISDIR for a file, EEXIST for a directory.
        int found2 = FindInDir(newParent, newName, 1);
        if (found2 == -2)
            return Capability.Fail(Capability.EIO);
        if (found2 == 0)
        {
            if (oldIsDir == 0)
                return Capability.Fail(Capability.EISDIR);
            return Capability.Fail(Capability.EEXIST);
        }
        int replaceClus = 0;
        int kept = 0;
        found2 = FindInDir(newParent, newName, 0);
        if (found2 == -2)
            return Capability.Fail(Capability.EIO);
        if (found2 == 0)
        {
            if (lastDirLba == oldLba && lastDirOff == oldOff)
                return 0;                        // both names are this entry: nothing to do
            if (oldIsDir != 0)
                return Capability.Fail(Capability.ENOTDIR);
            replaceClus = lastClus;
            if (IsJournalClus(replaceClus) != 0)
                return Capability.Fail(Capability.EPERM);
            if (keep != 0 && replaceClus >= 2)
            {
                if (OrphKeep(lastDirLba, lastDirOff, replaceClus) != 0)
                    return -1;
                kept = 1;
                replaceClus = 0;
            }
            ClusPoke(lastDirLba, lastDirOff, 0xE5);
            EraseLastLfnRun();
            if (replaceClus >= 2)
                Block.SetOrphan(replaceClus);
        }

        // Rebuild Lookup on old to restore lastDirLba/Off (and its LFN run)
        if (Lookup(oldPtr) != 0)
            return Capability.Fail(Capability.ENOENT);
        oldLba = lastDirLba;
        oldOff = lastDirOff;
        int movedDir = 0;
        if ((ClusPeek(oldLba, oldOff + 11) & 0x10) != 0 && newParent != parentClus)
        {
            // a directory to another parent: never into itself / below itself
            if (IsInSubtree(newParent, oldClus) != 0)
                return Capability.Fail(Capability.EINVAL);
            movedDir = 1;
        }
        // (the lookups above reset the LFN capture: take it again)
        if (Lookup(oldPtr) != 0)
            return Capability.Fail(Capability.ENOENT);

        // The new name gets a fresh entry - an LFN run when it needs one
        // (long, or lowercase: NeedsLfn), as Create writes it - carrying the
        // old entry's attributes, times, cluster and size; then the old entry
        // and its LFN run are freed (rewriting the 8.3 field in place would
        // cut a long name to 8.3, lose its case and leave the old LFN run
        // behind). One transaction: a power
        // cut leaves either name, never both or none.
        int oldLfnCount = lastLfnCount;
        if (oldLfnCount > renLfnLba.Length)
            return Capability.Fail(Capability.EIO);
        int k = 0;
        while (k < oldLfnCount)
        {
            renLfnLba[k] = lfnEntryLba[k];
            renLfnOff[k] = lfnEntryOff[k];
            k = k + 1;
        }
        k = 0;
        while (k < 32)
        {
            renEntry[k] = ClusPeek(oldLba, oldOff + k);
            k = k + 1;
        }

        int needsLfn = NeedsLfn(newName);
        int nameLen = 0;
        int lfnCount = 0;
        if (needsLfn != 0)
        {
            nameLen = NameLen(newName);
            if (nameLen > 255)
                return Capability.Fail(Capability.ENAMETOOLONG);
            lfnCount = (nameLen + 12) / 13;
            GenerateShortAlias(newParent, newName);
        }
        int slotCount = lfnCount + 1;
        if (FindFreeDirRun(newParent, slotCount) != 0)
            return Capability.Fail(Capability.ENOMEM);
        long newLba = freeSlotLba[slotCount - 1];
        int newOff = freeSlotOff[slotCount - 1];
        k = 0;
        while (k < 32)
        {
            ClusPoke(newLba, newOff + k, renEntry[k]);
            k = k + 1;
        }
        if (needsLfn != 0)
            PokeShortNameFromScratch(newLba, newOff);
        else
            WriteName83(newLba, newOff, newName);
        if (needsLfn != 0)
        {
            int checksum = ShortNameChecksum(newLba, newOff);
            k = 0;
            while (k < lfnCount)
            {
                int isLast = 0;
                if (k == 0)
                    isLast = 1;
                WriteLfnEntry(freeSlotLba[k], freeSlotOff[k], lfnCount - k, isLast, newName, nameLen, checksum);
                k = k + 1;
            }
        }

        ClusPoke(oldLba, oldOff, 0xE5);
        k = 0;
        while (k < oldLfnCount)
        {
            ClusPoke(renLfnLba[k], renLfnOff[k], 0xE5);
            k = k + 1;
        }
        if (movedDir != 0)
        {
            // its ".." (the second entry of its first cluster) names the new
            // parent; the root is 0 there
            int dotdot = newParent;
            if (newParent == rootClus)
                dotdot = 0;
            long dl = ClusterToLba(oldClus);
            ClusPoke16(dl, 32 + 20, (dotdot >> 16) & 0xFFFF);
            ClusPoke16(dl, 32 + 26, dotdot & 0xFFFF);
        }
        if (replaceClus >= 2)
        {
            if (CheckpointAndFree(replaceClus) != 0)
                return -1;
        }
        Block.Sync();
        // where the renamed file's size is written from now on (an fd opened
        // by the old name: VFS.Rename)
        lastClus = oldClus;
        lastDirLba = newLba;
        lastDirOff = newOff;
        return kept;
    }

    // 1 if directory cluster `dir` is `top` or lies below it (".." chain up
    // to the root, bounded - a corrupted chain ends the walk, not the system)
    private static int IsInSubtree(int dir, int top)
    {
        int c = dir;
        int steps = 0;
        while (steps < 4096)
        {
            if (c == top)
                return 1;
            if (c == rootClus || c < 2 || IsValidClus(c) == 0)
                return 0;
            long l = ClusterToLba(c);
            int up = (ClusPeek16(l, 32 + 20) << 16) | ClusPeek16(l, 32 + 26);
            if (up == 0)
                up = rootClus;
            c = up;
            steps = steps + 1;
        }
        return 1;                       // no end found: refuse rather than risk a loop
    }

    // RenameOp's copies: the old entry's 32 bytes and LFN run (FindFreeDirRun
    // and GenerateShortAlias scan the directory and reset the LFN capture)
    private static int[] renEntry;
    private static long[] renLfnLba;
    private static int[] renLfnOff;

    /// <summary>
    /// Removes an empty directory at any depth. "Empty" means no entries
    /// besides "." and ".." (LFN slots and volume labels are not children).
    /// </summary>
    public static int RmDir(nint pathPtr)
    {
        Block.TxBegin();
        return TxFinish(RmDirOp(pathPtr));
    }

    private static int RmDirOp(nint pathPtr)
    {
        if (ready == 0)
            return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            return Capability.Fail(Capability.EFAULT);
        ClearCorrupt();
        nint namePtr = ResolveParent(pathPtr);
        if (namePtr == 0)
        {
            if (WasCorrupt() != 0)
                return Capability.Fail(Capability.EIO);
            return Capability.Fail(Capability.ENOENT);
        }
        int parentClus = lastClus;
        int found = FindInDir(parentClus, namePtr, 1);
        if (found == -2)
            return Capability.Fail(Capability.EIO);
        if (found != 0)
            return Capability.Fail(Capability.ENOENT);

        int clus = lastClus;
        DirScanStart(clus);
        int baseOff = DirScanNext();
        while (baseOff >= 0)
        {
            long lba = DirScanLba();
            int c0 = ClusPeek(lba, baseOff);
            if (c0 == 0) break;
            if (c0 == 0xE5)
            {
                baseOff = DirScanNext();
                continue;
            }
            int attr = ClusPeek(lba, baseOff + 11);
            // LFN and volume-label slots are not real children
            if ((attr & 0x0F) == 0x0F)
            {
                baseOff = DirScanNext();
                continue;
            }
            if ((attr & 0x08) != 0)
            {
                baseOff = DirScanNext();
                continue;
            }
            // "." / ".." only
            if (c0 == 46)
            {
                baseOff = DirScanNext();
                continue;
            }
            return Capability.Fail(Capability.ENOTEMPTY);
        }

        // Unlink first and commit (same crash-order reason as Delete), then
        // free the directory's whole chain - it may have grown past its
        // first cluster if files were ever created in it, even if every one
        // was later deleted (Delete() frees a file's own chain but never
        // shrinks the directory chain that held its entry).
        ClusPoke(lastDirLba, lastDirOff, 0xE5);
        EraseLastLfnRun();
        Block.SetOrphan(clus);           // committed WITH the unlink: a crash before the free completes is finished at mount
        if (CheckpointAndFree(clus) != 0)
            return -1;
        Block.Sync();
        return 0;
    }


    /// <summary>Write from a local buffer (no UserAccess) at offset of the
    /// target file; capped at the volume capacity and MaxFileSize.</summary>
    public static int WriteAtKernel(long offset, nint kernBuf, int len)
    {
        Block.TxBegin();
        return TxFinish(WriteAtKernelOp(offset, kernBuf, len));
    }

    private static int WriteAtKernelOp(long offset, nint kernBuf, int len)
    {
        int startClus = targetClus;
        long fileSize = targetSize;
        if (ready == 0) return -1;
        if (startClus < 2) return -1;
        if (IsJournalClus(startClus) != 0) return Capability.Fail(Capability.EPERM);
        if (offset < 0 || len <= 0) return 0;
        int lim = WriteLimit(offset, len);
        if (lim < 0) return lim;
        len = lim;
        ClearCorrupt();
        int written = 0;
        int ioError = 0;                 // a sector could not be written to (Block.CopyIn)
        while (written < len)
        {
            // A long write may commit its allocations in pieces - with the
            // size up to here first (EarlyCommitSize): a chain grown past
            // the size it commits with is a size/chain mismatch to fsck
            // (`test crashfs`, its early-commit run: mark X before). A
            // checkpoint that fails ends the write (CheckpointFailed): the
            // volume is read-only now, nothing after it may go on.
            if (Block.TxNearlyFull() != 0)
            {
                long before = fileSize;
                fileSize = EarlyCommitSize(startClus, offset, written, fileSize);
                if (Block.TxCheckpoint() != 0)
                    return CheckpointFailed(before);
            }
            int clus = EnsureClusterAt(startClus, offset + written);
            if (clus < 0)
            {
                if (written == 0)
                    return NoClusterError();
                break;
            }
            int pos = targetPosInClus;
            long lba = ClusterToLba(clus);
            int chunk = clusBytes - pos;
            if (chunk > len - written)
                chunk = len - written;
            Block.TxDataBegin();
            int i = 0;
            while (i < chunk)
            {
                // a sector's run per cache lookup
                int o = pos + i;
                int run = 512 - (o % 512);
                if (run > chunk - i)
                    run = chunk - i;
                // a sector that could not be had (its read failed, the
                // volume read-only) ends the write: only what was copied
                // counts, the size below covers no more
                if (Block.CopyIn(lba + o / 512, o % 512, kernBuf + written + i, run) != 0)
                {
                    ioError = 1;
                    break;
                }
                i = i + run;
            }
            Block.TxDataEnd();
            if (i < chunk)
            {
                written = written + i;
                break;
            }
            written = written + chunk;
        }
        if (written == 0 && ioError != 0)
            return Capability.Fail(Capability.EIO);
        long newSize = offset + written;
        if (newSize > fileSize)
        {
            targetSize = newSize;
            lastSize = newSize;
            UpdateDirSize(targetDirLba, targetDirOff, startClus, newSize);
        }
        if (written > 0)
            StampEntry(targetDirLba, targetDirOff, startClus, 0);
        return written;
    }

    /// <summary>Read into kernel buffer.</summary>
    public static int ReadAtKernel(long offset, nint kernBuf, int len)
    {
        int startClus = targetClus;
        long fileSize = targetSize;
        if (ready == 0) return -1;
        if (startClus < 2) return -1;
        if (offset < 0 || len <= 0) return 0;
        if (offset >= fileSize) return 0;
        if (offset + len > fileSize)
            len = (int)(fileSize - offset); // safe: strictly less than the original int len
        int read = 0;
        while (read < len)
        {
            int clus = EnsureClusterAt(startClus, offset + read);
            if (clus < 0) break;
            int pos = targetPosInClus;
            long lba = ClusterToLba(clus);
            int chunk = clusBytes - pos;
            if (chunk > len - read)
                chunk = len - read;
            // a sector's run at a time out of the block cache (it was one
            // Peek - lock, transaction and cache lookup - per byte: 5 s to
            // stage a 1 MB program)
            int i = 0;
            while (i < chunk)
            {
                int o = pos + i;
                int run = 512 - (o % 512);
                if (run > chunk - i)
                    run = chunk - i;
                if (Block.CopyOut(lba + o / 512, o % 512, kernBuf + read + i, run) != 0)
                    return read + i;
                i = i + run;
            }
            read = read + chunk;
        }
        return read;
    }

    /// <summary>Create directory at multi-level path. Returns 0 ok, -1 fail.</summary>
    public static int MkDir(nint pathPtr)
    {
        Block.TxBegin();
        return TxFinish(MkDirOp(pathPtr));
    }

    private static int MkDirOp(nint pathPtr)
    {
        if (ready == 0) return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            return Capability.Fail(Capability.EFAULT);

        ClearCorrupt();
        nint namePtr = ResolveParent(pathPtr);
        if (namePtr == 0)
        {
            if (WasCorrupt() != 0)
                return Capability.Fail(Capability.EIO);
            return Capability.Fail(Capability.ENOENT);
        }
        int parentClus = lastClus;

        // already exists as file or dir?
        int existCheck = FindInDir(parentClus, namePtr, 2);
        if (existCheck == 0)
            return Capability.Fail(Capability.EEXIST);
        // -2 means FindInDir hit a corrupt entry while scanning this
        // directory (not "genuinely doesn't exist yet") - refuse to create
        // into a directory whose contents we just proved we can't trust,
        // rather than silently proceeding as if it were merely absent.
        if (existCheck == -2)
            return Capability.Fail(Capability.EIO);

        if (ReservedName(parentClus, namePtr) != 0)
            return Capability.Fail(Capability.EPERM);

        int needsLfn = NeedsLfn(namePtr);
        int nameLen = 0;
        int lfnCount = 0;
        if (needsLfn != 0)
        {
            nameLen = NameLen(namePtr);
            if (nameLen > 255)
                return Capability.Fail(Capability.EINVAL);
            lfnCount = (nameLen + 12) / 13;
            GenerateShortAlias(parentClus, namePtr);
        }
        int slotCount = lfnCount + 1;
        if (FindFreeDirRun(parentClus, slotCount) != 0)
            return Capability.Fail(Capability.ENOMEM);

        int shortIdx = slotCount - 1;
        long dirLba = freeSlotLba[shortIdx];
        int baseOff2 = freeSlotOff[shortIdx];

        int clus = AllocCluster();
        if (clus < 0)
            return Capability.Fail(Capability.ENOMEM);
        WriteFatEntry(clus, 0x0FFFFFFF);

        int i = 0;
        while (i < 32)
        {
            ClusPoke(dirLba, baseOff2 + i, 0);
            i = i + 1;
        }
        if (needsLfn != 0)
            PokeShortNameFromScratch(dirLba, baseOff2);
        else
            WriteName83(dirLba, baseOff2, namePtr);
        ClusPoke(dirLba, baseOff2 + 11, 0x10);
        ClusPoke16(dirLba, baseOff2 + 20, (clus >> 16) & 65535);
        ClusPoke16(dirLba, baseOff2 + 26, clus & 65535);
        ClusPoke32(dirLba, baseOff2 + 28, 0);
        StampEntry(dirLba, baseOff2, clus, 1);

        if (needsLfn != 0)
        {
            int checksum = ShortNameChecksum(dirLba, baseOff2);
            i = 0;
            while (i < lfnCount)
            {
                int seq = lfnCount - i;
                int isLast = (i == 0) ? 1 : 0;
                WriteLfnEntry(freeSlotLba[i], freeSlotOff[i], seq, isLast, namePtr, nameLen, checksum);
                i = i + 1;
            }
        }

        PokeDotEntries(clus, parentClus);     // the parent - not always the root
        Block.Sync();
        return 0;
    }

    // "." and ".." of the new directory clus. AllocCluster() already zeroed
    // the whole cluster, so only the two entries themselves need writing -
    // always within its first sector (offsets 0-63) regardless of cluster
    // size.
    private static void PokeDotEntries(int clus, int parentClus)
    {
        long clba = ClusterToLba(clus);
        // .
        Block.Poke(clba, 0, 46);
        int i = 1;
        while (i < 11)
        {
            Block.Poke(clba, i, 32);
            i = i + 1;
        }
        Block.Poke(clba, 11, 0x10);
        Block.Poke16(clba, 20, (clus >> 16) & 65535);
        Block.Poke16(clba, 26, clus & 65535);
        // .. -> parent
        Block.Poke(clba, 32, 46);
        Block.Poke(clba, 33, 46);
        i = 34;
        while (i < 43)
        {
            Block.Poke(clba, i, 32);
            i = i + 1;
        }
        Block.Poke(clba, 43, 0x10);
        Block.Poke16(clba, 32 + 20, (parentClus >> 16) & 65535);
        Block.Poke16(clba, 32 + 26, parentClus & 65535);
    }

    private static void WriteName83(long dirLba, int baseOff, nint pathPtr)
    {
        nint p = pathPtr;
        if ((UserCopy.PathByte(p)) == 47) p = p + 1;
        int i = 0;
        while (i < 8)
        {
            int ch = UserCopy.PathByte(p);
            if (ch == 0 || ch == 46 || ch == 47) break;
            // upper
            if (ch >= 97 && ch <= 122) ch = ch - 32;
            ClusPoke(dirLba, baseOff + i, ch);
            p = p + 1;
            i = i + 1;
        }
        while (i < 8)
        {
            ClusPoke(dirLba, baseOff + i, 32);
            i = i + 1;
        }
        i = 0;
        int ch2 = UserCopy.PathByte(p);
        if (ch2 == 46)
        {
            p = p + 1;
            while (i < 3)
            {
                int ch = UserCopy.PathByte(p);
                if (ch == 0 || ch == 47) break;
                if (ch >= 97 && ch <= 122) ch = ch - 32;
                ClusPoke(dirLba, baseOff + 8 + i, ch);
                p = p + 1;
                i = i + 1;
            }
        }
        while (i < 3)
        {
            ClusPoke(dirLba, baseOff + 8 + i, 32);
            i = i + 1;
        }
    }

    /// <summary>
    /// Advance namePtr past one path component; returns pointer to following slash or 0-byte.
    /// </summary>
    private static nint ComponentEnd(nint namePtr)
    {
        nint q = namePtr;
        while (true)
        {
            int ch = UserCopy.PathByte(q);
            if (ch == 0 || ch == 47)
                return q;
            q = q + 1;
        }
    }

    /// <summary>
    /// Resolve path as a directory (all components are dirs). Sets lastClus.
    /// Empty / or "" → root. Returns 0 ok, -1 fail.
    /// </summary>
    public static int ResolveDir(nint pathPtr)
    {
        lastClus = rootClus;
        lastSize = 0;
        if (ready == 0) return -1;
        if (pathPtr == 0) return 0;
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return Capability.Fail(Capability.EFAULT);

        nint namePtr = pathPtr;
        if ((UserCopy.PathByte(namePtr)) == 47)
            namePtr = namePtr + 1;
        if ((UserCopy.PathByte(namePtr)) == 0)
            return 0;

        int dirClus = rootClus;
        while (true)
        {
            // -2: a read failed (or a corrupt entry) - not "no such
            // directory": VFS must not cache the path as a file on it
            int f = FindInDir(dirClus, namePtr, 1);
            if (f != 0)
                return f == -2 ? -2 : -1;
            dirClus = lastClus;
            nint end = ComponentEnd(namePtr);
            int ch = UserCopy.PathByte(end);
            if (ch == 0)
                return 0;
            // skip '/' and empty // 
            namePtr = end + 1;
            while ((UserCopy.PathByte(namePtr)) == 47)
                namePtr = namePtr + 1;
            if ((UserCopy.PathByte(namePtr)) == 0)
                return 0;
        }
    }

    /// <summary>
    /// Split path into parent directory cluster + final component pointer.
    /// parentClus in lastClus before final match; returns final namePtr or 0 on fail.
    /// For "A/B/C.TXT": walks A,B as dirs, returns ptr to C.TXT, lastClus=B's cluster.
    /// </summary>
    private static nint ResolveParent(nint pathPtr)
    {
        if (ready == 0) return 0;
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return 0;

        nint namePtr = pathPtr;
        if ((UserCopy.PathByte(namePtr)) == 47)
            namePtr = namePtr + 1;
        if ((UserCopy.PathByte(namePtr)) == 0)
            return 0;

        int dirClus = rootClus;
        while (true)
        {
            nint end = ComponentEnd(namePtr);
            int ch = UserCopy.PathByte(end);
            if (ch == 0)
            {
                lastClus = dirClus;
                return namePtr;
            }
            // intermediate directory
            if (FindInDir(dirClus, namePtr, 1) != 0)
                return 0;
            dirClus = lastClus;
            namePtr = end + 1;
            while ((UserCopy.PathByte(namePtr)) == 47)
                namePtr = namePtr + 1;
            if ((UserCopy.PathByte(namePtr)) == 0)
            {
                lastClus = dirClus;
                return 0; // trailing slash without name
            }
        }
    }

    /// <summary>
    /// Kernel-trusted counterpart to ResolveParent() for boot-time use,
    /// before any process (and therefore no CR3) exists to validate a "user"
    /// pointer against - same reasoning SeedIfEmpty's doc comment gives for
    /// why raw sector pokes are used that early instead of Create()/Lookup().
    /// Identical walk to ResolveParent(), minus the
    /// UserAccess.IsValidUserCString() gate. Only ever called (via
    /// LookupKernelBoot) with a pathPtr the kernel itself built - see that
    /// method's doc comment.
    /// </summary>
    private static nint ResolveParentTrusted(nint pathPtr)
    {
        if (ready == 0) return 0;

        nint namePtr = pathPtr;
        if ((UserCopy.PathByte(namePtr)) == 47)
            namePtr = namePtr + 1;
        if ((UserCopy.PathByte(namePtr)) == 0)
            return 0;

        int dirClus = rootClus;
        while (true)
        {
            nint end = ComponentEnd(namePtr);
            int ch = UserCopy.PathByte(end);
            if (ch == 0)
            {
                lastClus = dirClus;
                return namePtr;
            }
            if (FindInDir(dirClus, namePtr, 1) != 0)
                return 0;
            dirClus = lastClus;
            namePtr = end + 1;
            while ((UserCopy.PathByte(namePtr)) == 47)
                namePtr = namePtr + 1;
            if ((UserCopy.PathByte(namePtr)) == 0)
            {
                lastClus = dirClus;
                return 0;
            }
        }
    }

    /// <summary>A regular file only, by multi-level path: 0, -1 (not found or
    /// a directory), -2 (corrupt).</summary>
    public static int LookupFile(nint pathPtr)
    {
        lastClus = 0;
        lastSize = 0;
        if (ready == 0) return -1;
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return Capability.Fail(Capability.EFAULT);
        int e0 = Block.ReadFailures();
        nint finalName = ResolveParent(pathPtr);
        if (finalName == 0)
            return Block.ReadFailures() != e0 ? -2 : -1;   // a parent unread: EIO, not "absent" (O_CREAT)
        return FindInDir(lastClus, finalName, 0);
    }

    /// <summary>Lookup file by multi-level path (DIR/.../FILE).</summary>
    public static int LookupAny(nint pathPtr)
    {
        lastClus = 0;
        lastSize = 0;
        if (ready == 0) return -1;
        if (UserAccess.IsValidUserCString(pathPtr) == 0) return Capability.Fail(Capability.EFAULT);

        int e0 = Block.ReadFailures();
        nint finalName = ResolveParent(pathPtr);
        if (finalName == 0)
            return Block.ReadFailures() != e0 ? -2 : -1;   // see LookupFile
        int dirClus = lastClus;
        int f = FindInDir(dirClus, finalName, 0); // file
        if (f == 0)
            return 0;
        if (f == -2)
            return -2;
        return FindInDir(dirClus, finalName, 1); // directory
    }

    /// <summary>
    /// Boot-time-only counterpart to Lookup()/LookupAny(). Same walk as
    /// ResolveParentTrusted() below - see that method's doc comment for why
    /// this exists as a separate path instead of just calling LookupAny().
    /// NEVER call with anything but a kernel-built pathPtr (currently only
    /// Process.BootInitFromRootFs()'s fixed "/BIN/INIT") - this is exactly
    /// the pointer-validation UserAccess.IsValidUserCString normally
    /// provides for every other Lookup-family call, skipped here on purpose
    /// because no process/CR3 exists yet to validate against.
    /// </summary>
    public static int LookupKernelBoot(nint pathPtr)
    {
        lastClus = 0;
        lastSize = 0;
        if (ready == 0) return -1;
        nint finalName = ResolveParentTrusted(pathPtr);
        if (finalName == 0)
            return -1;
        int dirClus = lastClus;
        return FindInDir(dirClus, finalName, 0);
    }

    /// <summary>0 found (lastClus/lastSize/lastDir* set), -1 not found, -2 EIO:
    /// a corrupt entry (MarkCorrupt) or a disk read that failed during the
    /// scan (MarkIoError - a failed read looks like the end of the
    /// directory, a short chain or a bad cluster, none of which it is).</summary>
    private static int FindInDir(int dirClus, nint namePtr, int mode)
    {
        int e0 = Block.ReadFailures();
        int r = FindInDirScan(dirClus, namePtr, mode, e0);
        if (r != -2 && ReadFailedSince(e0) != 0)
            return -2;
        return r;
    }

    private static int FindInDirScan(int dirClus, nint namePtr, int mode, int e0)
    {
        DirScanStart(dirClus);
        int baseOff = DirScanNext();
        while (baseOff >= 0)
        {
            long dirLba = DirScanLba();
            int c0 = ClusPeek(dirLba, baseOff);
            if (c0 == 0) break;
            if (c0 == 0xE5) { LfnClearPending(); baseOff = DirScanNext(); continue; }
            int attr = ClusPeek(dirLba, baseOff + 11);
            if ((attr & 0x0F) == 0x0F)
            {
                LfnAccumulate(dirLba, baseOff);
                baseOff = DirScanNext();
                continue;
            }
            int lfnMatchLen = LfnTakePending(dirLba, baseOff);
            if ((attr & 0x08) != 0 || c0 == 46) { baseOff = DirScanNext(); continue; }
            int isDir = 0;
            if ((attr & 0x10) != 0) isDir = 1;
            if (mode == 0 && isDir != 0) { baseOff = DirScanNext(); continue; }
            if (mode == 1 && isDir == 0) { baseOff = DirScanNext(); continue; }
            // /M12ORPH is no path's (FAT32Orphans.cs)
            if (orphDir != 0 && dirLba == orphLba && baseOff == orphOff) { baseOff = DirScanNext(); continue; }
            int matched = 0;
            if (lfnMatchLen > 0 && LfnNameMatch(lfnMatchLen, namePtr) != 0) matched = 1;
            if (matched == 0 && NameMatch83(dirLba, baseOff, namePtr) != 0) matched = 1;
            if (matched != 0)
            {
                int hi = ClusPeek16(dirLba, baseOff + 20);
                int lo = ClusPeek16(dirLba, baseOff + 26);
                int childClus = (hi << 16) | lo;
                // Zero-extend, not sign-extend - see lastSize's field
                // comment above for why a plain `(long)` cast here would
                // reproduce the exact same >=2GiB corruption one type wider.
                long childSize = (long)(uint)ClusPeek32(dirLba, baseOff + 28);
                // Directory boundary / cluster range / file-size-vs-chain
                // validation: a directory entry's start-cluster and
                // size fields are raw on-disk data - validating them HERE,
                // the one place a child's identity is ever extracted from a
                // directory entry, is what keeps every downstream consumer
                // (ReadAt/EnsureClusterAt/Truncate/Delete/AcquireInode/...)
                // from ever having to trust them blindly. childClus == 0 is
                // legitimate (an empty file with no clusters allocated
                // yet) - only a nonzero-but-out-of-range value is corrupt.
                if (childClus != 0 && IsValidClus(childClus) == 0)
                {
                    CorruptOrIo(e0, "Fat: corrupt directory entry (cluster out of range)");
                    return -2;
                }
                int cap = ValidateChainCapacity(childClus, childSize);
                if (cap == -2)
                {
                    MarkIoError();       // the chain could not be read: EIO, the entry is not corrupt
                    return -2;
                }
                if (cap != 0)
                {
                    CorruptOrIo(e0, "Fat: corrupt directory entry (size exceeds chain capacity)");
                    return -2;
                }
                lastClus = childClus;
                lastSize = childSize;
                lastDirLba = dirLba;
                lastDirOff = baseOff;
                lastMtime = EntryMtime(dirLba, baseOff);
                return 0;
            }
            baseOff = DirScanNext();
        }
        return -1;
    }

    /// <summary>
    /// File size vs cluster chain validation: walks startClus's
    /// whole chain (bounded/loop-safe, same pattern as every other chain
    /// walk in this file) and checks that the on-disk `size` a directory
    /// entry claims doesn't exceed what its actual chain can hold. A size
    /// bigger than the chain's real capacity means either the entry's size
    /// field or its cluster chain is corrupt - ReadAt/WriteAt are already
    /// bounded/safe against this on their own (they simply stop once the
    /// chain runs out), but that's silent: nothing previously distinguished
    /// "the file just legitimately ends" from "the size field is lying".
    /// Returns 0 ok, -1 if size exceeds the chain's real byte capacity (or
    /// the chain itself is invalid), -2 if a FAT sector of the chain could
    /// not be read (an I/O error - nothing is known about the entry).
    /// </summary>
    private static int ValidateChainCapacity(int startClus, long size)
    {
        if (size <= 0)
            return 0;
        if (startClus == 0)
            return -1; // no clusters at all, but a nonzero size claimed
        if (IsValidClus(startClus) == 0)
            return -1;
        long capacity = 0;
        int clus = startClus;
        int steps = 0;
        while (clus >= 2 && clus < maxDataClus + 2 && steps <= maxDataClus)
        {
            capacity = capacity + clusBytes;
            if (capacity >= size)
                return 0;
            clus = ReadFatEntry(clus);
            if (clus == FatReadFail)
                return -2;
            steps = steps + 1;
        }
        return -1;
    }

    public static int WriteAt(long offset, nint userBuf, int len)
    {
        Block.TxBegin();
        return TxFinish(WriteAtOp(offset, userBuf, len));
    }

    private static int WriteAtOp(long offset, nint userBuf, int len)
    {
        int startClus = targetClus;
        long fileSize = targetSize;
        if (ready == 0) return -1;
        if (startClus < 2) return -1;
        if (IsJournalClus(startClus) != 0) return Capability.Fail(Capability.EPERM);
        if (offset < 0 || len <= 0) return 0;
        if (UserAccess.IsValidUserBuffer(userBuf, len) == 0) return Capability.Fail(Capability.EFAULT);

        int lim = WriteLimit(offset, len);
        if (lim < 0) return lim;
        len = lim;
        ClearCorrupt();

        // The bounce sector before anything changes: without it the write
        // fails ENOMEM with no cluster allocated. (Breaking out of the loop
        // with no error made a write of 0 bytes - glibc retries that one
        // forever: WriteLimit.)
        long bounce = WriteBounce();
        if (bounce == 0)
            return Capability.Fail(Capability.ENOMEM);
        int written = 0;
        int err = 0;                     // why the loop stopped: EIO (Block.CopyIn), EFAULT (the copy)
        while (written < len)
        {
            // See WriteAtKernelOp: allocations may commit in pieces (the size
            // up to here first - EarlyCommitSize).
            if (Block.TxNearlyFull() != 0)
            {
                long before = fileSize;
                fileSize = EarlyCommitSize(startClus, offset, written, fileSize);
                if (Block.TxCheckpoint() != 0)
                    return CheckpointFailed(before);
            }
            int clus = EnsureClusterAt(startClus, offset + written);
            if (clus < 0)
            {
                if (written == 0)
                    return NoClusterError();
                break;
            }
            int pos = targetPosInClus;
            long lba = ClusterToLba(clus);
            int chunk = clusBytes - pos;
            if (chunk > len - written)
                chunk = len - written;
            Block.TxDataBegin();
            int i = 0;
            while (i < chunk)
            {
                // a sector's run per cache lookup: straight from the server's
                // RPC data window, else through a local bounce sector
                // ([userBuf, userBuf+len) was validated readable at the top)
                int o = pos + i;
                int run = 512 - (o % 512);
                if (run > chunk - i)
                    run = chunk - i;
                nint src = userBuf + written + i;
                int copied;
                if (FsShim.Local != 0 && RPCServer.InData(src, run) != 0)
                    copied = Block.CopyIn(lba + o / 512, o % 512, src, run);
                else
                {
                    // validated readable at the top: a fault here is another
                    // thread's munmap meanwhile. A cluster this call linked
                    // stays at the chain's end past the size (as for EIO:
                    // freed with the file, the state consistent)
                    if (UserCopy.CopyFromUser(bounce, src, run) != UserCopy.OK)
                    {
                        err = Capability.EFAULT;
                        break;
                    }
                    copied = Block.CopyIn(lba + o / 512, o % 512, bounce, run);
                }
                // the sector could not be had (its read failed, the volume
                // is read-only): this run is not written - only what was
                // copied counts, and the size below covers no more
                if (copied != 0)
                {
                    err = Capability.EIO;
                    break;
                }
                i = i + run;
            }
            Block.TxDataEnd();
            if (i < chunk)
            {
                written = written + i;
                break;
            }
            written = written + chunk;
        }
        // nothing written: the error; some written: that many (a short write)
        if (written == 0 && err != 0)
            return Capability.Fail(err);

        long newSize = offset + written;
        if (newSize > fileSize)
        {
            targetSize = newSize;
            lastSize = newSize;
            UpdateDirSize(targetDirLba, targetDirOff, startClus, newSize);
        }
        if (written > 0)
            StampEntry(targetDirLba, targetDirOff, startClus, 0);
        return written;
    }

    // A write commits early (Block.TxNearlyFull): what it wrote past the
    // file's end so far becomes its size first, so the committed state is
    // the file with those bytes - their data is on disk before the commit
    // (ordered mode: TxDataBegin/End) - and its chain is exactly as long as
    // that size needs. Committing the grown chain with the old size left a
    // size/chain mismatch after a crash (fsck; a write of ~16 MB, or the
    // crash test's early-commit run). The file's size from here on.
    // A write's checkpoint failed (Block.TxCheckpoint: discarded, the volume
    // read-only until mounted again): the size EarlyCommitSize just gave the
    // file never reached the disk - the file is as of the last commit, so
    // the size in memory goes back to `before`, and the write is EIO (its
    // TxEnd fails too: TxFinish). What earlier checkpoints of it committed
    // stays on disk - a write that fails with EIO may have written part.
    private static int CheckpointFailed(long before)
    {
        targetSize = before;
        lastSize = before;
        return Capability.Fail(Capability.EIO);
    }

    private static long EarlyCommitSize(int startClus, long offset, int written, long fileSize)
    {
        long sofar = offset + written;
        if (written <= 0 || sofar <= fileSize)
            return fileSize;
        targetSize = sofar;
        lastSize = sofar;
        UpdateDirSize(targetDirLba, targetDirOff, startClus, sofar);
        return sofar;
    }

    private static long writeBounce;

    // The bytes of a len-byte write at offset that may be written: cut at
    // the 4 GiB - 1 file limit (EFBIG when nothing fits) and at the volume's
    // data capacity (ENOSPC). Never 0 for len > 0 - a write that returns 0
    // is retried forever by glibc.
    private static int WriteLimit(long offset, int len)
    {
        if (offset >= MaxFileSize)
            return Capability.Fail(Capability.EFBIG);
        long maxBytes = (long)maxDataClus * secPerClus * 512;
        if (offset >= maxBytes)
            return Capability.Fail(Capability.ENOSPC);
        if (maxBytes > MaxFileSize)
            maxBytes = MaxFileSize;
        if (offset + len > maxBytes)
            len = (int)(maxBytes - offset);  // safe: strictly less than len
        return len;
    }

    // A write that got no cluster for its first byte: a corrupt chain (EIO)
    // or a full volume (ENOSPC).
    // `test vfscontract` (SYS_FAT_CRASH 27): AllocCluster finds no free
    // cluster, as on a full volume
    private static int testFull;

    /// <summary>SYS_FAT_CRASH 27: full = 1: no cluster can be allocated from
    /// now (0 = as the volume is); stale = 1: a read-failure mark is left as
    /// an earlier failed call leaves one (an operation must not take it for
    /// its own). 0.</summary>
    public static int TestFull(int full, int stale)
    {
        testFull = full;
        if (stale != 0)
            corrupt = corrupt | 2;           // not counted: no read failed
        return 0;
    }

    // ENOSPC, or EIO when this operation met corruption or a failed read
    // (its marks: each caller clears them when it starts)
    private static int NoClusterError()
    {
        if (WasCorrupt() != 0)
            return Capability.Fail(Capability.EIO);
        return Capability.Fail(Capability.ENOSPC);
    }

    // one sector of local memory for WriteAt's copies from a client buffer
    private static long WriteBounce()
    {
        if (writeBounce == 0)
            writeBounce = FsMem.AllocFrame();
        return writeBounce;
    }

    private static int NameMatch83(long dirLba, int baseOff, nint pathPtr)
    {
        nint p = pathPtr;
        int c0 = UserCopy.PathByte(p);
        if (c0 == 47)
            p = p + 1;

        // Match 8-char name
        int i = 0;
        while (i < 8)
        {
            int disk = ClusPeek(dirLba, baseOff + i);
            int ch = UserCopy.PathByte(p);
            if (ch == 46 || ch == 0 || ch == 47)
            {
                // remainder of name field must be spaces
                while (i < 8)
                {
                    if (ClusPeek(dirLba, baseOff + i) != 32)
                        return 0;
                    i = i + 1;
                }
                break;
            }
            if (ch >= 97 && ch <= 122)
                ch = ch - 32;
            if (disk >= 97 && disk <= 122)
                disk = disk - 32;
            if (disk != ch)
                return 0;
            p = p + 1;
            i = i + 1;
        }

        // optional dot
        int c = UserCopy.PathByte(p);
        if (c == 46)
            p = p + 1;

        // Match 3-char ext
        i = 0;
        while (i < 3)
        {
            int disk = ClusPeek(dirLba, baseOff + 8 + i);
            c = UserCopy.PathByte(p);
            if (c == 0 || c == 47)
            {
                while (i < 3)
                {
                    if (ClusPeek(dirLba, baseOff + 8 + i) != 32)
                        return 0;
                    i = i + 1;
                }
                return 1;
            }
            if (c >= 97 && c <= 122)
                c = c - 32;
            if (disk >= 97 && disk <= 122)
                disk = disk - 32;
            if (disk != c)
                return 0;
            p = p + 1;
            i = i + 1;
        }
        c = UserCopy.PathByte(p);
        if (c != 0 && c != 32 && c != 47)
            return 0;
        return 1;
    }

    // One byte into a user buffer its caller (ReadAt/ListCluster) already
    // validated ForWrite; UserCopy re-checks the page and skips the byte
    // rather than faulting if it isn't writable.
    private static void PutUser(nint buf, int index, int b)
    {
        UserCopy.WriteU8ToUser(buf + index, b);
    }
}
