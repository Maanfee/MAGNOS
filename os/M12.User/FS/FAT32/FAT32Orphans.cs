namespace M12.User;

/// <summary>
/// Files whose name is gone while they are open (unlink, rename over them).
/// POSIX keeps such a file until its last close; only the VFS knows the open
/// fds, so it asks (Delete / Rename with keep = 1) and later says "closed"
/// (OrphanRelease).
///
/// On disk: the unlink moves the file's directory entry - cluster, size,
/// times - into /M12ORPH, a hidden + system directory in the root, in the
/// same journal transaction that frees the old name. So
///   * any number of them, each crash-safe by the journal alone: a cut
///     leaves the old name or the entry here, never neither;
///   * the chain stays owned by an entry: a write through the fd updates the
///     size there, the volume is clean for fsck (here and on a host) at any
///     time, and no new file can get the file's clusters or its identity
///     (the first cluster);
///   * after a power cut nothing has them open: the VFS frees every entry at
///     boot. A restarted FAT32.ELF must keep them - the fds live on in the
///     VFS - so the mount itself frees nothing: the VFS walks the entries
///     (OrphanAt) after every mount and releases those no fd holds
///     (VFS.ReconcileOrphans).
/// (Block.SetOrphan is another thing: the one chain being freed right now.)
///
/// An entry's name is its first cluster in hex - a chain has one entry, so
/// the names are distinct. Paths do not reach the directory (FindInDirScan),
/// and its name cannot be taken (ReservedName).
/// </summary>
public static partial class FAT32
{
    private const int OrphAttr = 0x16;       // directory | system | hidden

    private static int orphDir;              // its first cluster, 0 = not found / not created yet
    private static long orphLba;             // its own entry in the root
    private static int orphOff;

    /// <summary>The kept file of the last Delete / Rename (result 1) or
    /// OrphanAt: its first cluster and where its entry is now.</summary>
    public static int KeptClus;
    public static long KeptLba;
    public static int KeptOff;

    // ---- the directory ----

    // "M12ORPH    "
    private static int OrphNameByte(int i)
    {
        if (i == 0) return 77;  // M
        if (i == 1) return 49;  // 1
        if (i == 2) return 50;  // 2
        if (i == 3) return 79;  // O
        if (i == 4) return 82;  // R
        if (i == 5) return 80;  // P
        if (i == 6) return 72;  // H
        return 32;
    }

    // At the end of the mount. A volume without it gets it here; one that has
    // no room now tries again when it is needed (OrphEnsure).
    private static void OrphMount()
    {
        orphDir = 0;
        if (OrphFind() != 0)
            return;                          // found, or the root could not be read
        Block.TxBegin();
        int r = OrphEnsure();
        if (Block.TxEnd() != 0 || r != 0)
            OrphResync();
    }

    // a transaction that may have created it did not commit: as the disk says
    private static void OrphResync()
    {
        orphDir = 0;
        OrphFind();
    }

    // `test fserr` G (SYS_FAT_CRASH 25): the n-th read step of the directory
    // from now fails, as a disk read does (0 = none)
    private static int orphFailLeft;

    /// <summary>SYS_FAT_CRASH 25: the n-th read step of /M12ORPH (finding it,
    /// one entry of a walk) from now fails as a disk read does; forget = 1:
    /// it is found again first, as after a mount.</summary>
    public static int TestOrphanFail(int n, int forget)
    {
        orphFailLeft = n;
        if (forget != 0)
            orphDir = 0;
        return 0;
    }

    private static int OrphReadFails()
    {
        if (orphFailLeft <= 0)
            return 0;
        orphFailLeft = orphFailLeft - 1;
        return orphFailLeft == 0 ? 1 : 0;
    }

    // 1 = found (orphDir set), 0 = the volume has none, -1 = a read failed
    private static int OrphFind()
    {
        if (OrphReadFails() != 0)
            return -1;
        int e0 = Block.ReadFailures();
        DirScanStart(rootClus);
        int off = DirScanNext();
        while (off >= 0)
        {
            long lba = DirScanLba();
            int c0 = ClusPeek(lba, off);
            if (c0 == 0)
                break;
            if (c0 == OrphNameByte(0) && ClusPeek(lba, off + 11) == OrphAttr)
            {
                int same = 1;
                int i = 1;
                while (i < 11 && same != 0)
                {
                    if (ClusPeek(lba, off + i) != OrphNameByte(i))
                        same = 0;
                    i = i + 1;
                }
                int clus = EntryClus(lba, off);
                if (same != 0 && IsValidClus(clus) != 0)
                {
                    orphDir = clus;
                    orphLba = lba;
                    orphOff = off;
                    return 1;
                }
            }
            off = DirScanNext();
        }
        if (Block.ReadFailures() != e0)
            return -1;
        return 0;
    }

    // It exists (created in the open transaction if not): 0, or -1 + EIO /
    // ENOSPC.
    private static int OrphEnsure()
    {
        if (orphDir != 0)
            return 0;
        int f = OrphFind();
        if (f < 0)
        {
            MarkIoError();
            return Capability.Fail(Capability.EIO);
        }
        if (f > 0)
            return 0;
        int e0 = Block.ReadFailures();
        if (FindFreeDirRun(rootClus, 1) != 0)
            return OrphNoRoom(e0);
        long lba = freeSlotLba[0];
        int off = freeSlotOff[0];
        int clus = AllocCluster();
        if (clus < 0)
            return OrphNoRoom(e0);
        int i = 0;
        while (i < 32)
        {
            ClusPoke(lba, off + i, 0);
            i = i + 1;
        }
        i = 0;
        while (i < 11)
        {
            ClusPoke(lba, off + i, OrphNameByte(i));
            i = i + 1;
        }
        ClusPoke(lba, off + 11, OrphAttr);
        ClusPoke16(lba, off + 20, (clus >> 16) & 65535);
        ClusPoke16(lba, off + 26, clus & 65535);
        StampEntry(lba, off, clus, 1);
        PokeDotEntries(clus, 0);             // ".." of a directory in the root is 0
        orphDir = clus;
        orphLba = lba;
        orphOff = off;
        return 0;
    }

    private static int OrphNoRoom(int e0)
    {
        if (Block.ReadFailures() != e0)
            return Capability.Fail(Capability.EIO);
        return Capability.Fail(Capability.ENOSPC);
    }

    // 1 = namePtr in directory parent is the directory's own name: not for
    // a user's file or directory
    private static int ReservedName(int parent, nint namePtr)
    {
        if (orphDir == 0 || parent != rootClus)
            return 0;
        return NameMatch83(orphLba, orphOff, namePtr);
    }

    // The directory, for a walk or a release: 1 = there (orphDir set), 0 = the
    // volume has none (so no kept file), -1 + EIO = it could not be read - never
    // taken for "none": the caller would report a list that ended, or a file
    // released, while it is still on the disk.
    private static int OrphReady()
    {
        if (ready == 0)
            return 0;
        if (orphDir != 0)
            return 1;
        int f = OrphFind();
        if (f < 0)
        {
            MarkIoError();
            return Capability.Fail(Capability.EIO);
        }
        return f;
    }

    // ---- its entries ----

    private static int EntryClus(long lba, int off)
    {
        return (ClusPeek16(lba, off + 20) << 16) | ClusPeek16(lba, off + 26);
    }

    // The file entry at (lba, off), first cluster clus (>= 2), gets a copy in
    // the directory - in the open transaction; the caller then erases the
    // old one. 0 (KeptClus / Lba / Off set), or -1 + errno and no entry
    // changed. Leaves the last lookup's state (lastClus, lastDirLba, the LFN
    // run) alone.
    private static int OrphKeep(long lba, int off, int clus)
    {
        int e0 = Block.ReadFailures();
        int i = 0;
        while (i < 32)
        {
            renEntry[i] = ClusPeek(lba, off + i);
            i = i + 1;
        }
        if (Block.ReadFailures() != e0)
        {
            MarkIoError();                   // zeros, not the entry
            return Capability.Fail(Capability.EIO);
        }
        if (OrphEnsure() != 0)
            return -1;
        if (FindFreeDirRun(orphDir, 1) != 0)
            return OrphNoRoom(e0);
        long to = freeSlotLba[0];
        int at = freeSlotOff[0];
        renEntry[12] = 0;                    // the case bits belonged to the old name
        i = 11;
        while (i < 32)
        {
            ClusPoke(to, at + i, renEntry[i]);
            i = i + 1;
        }
        i = 0;
        while (i < 8)
        {
            int d = (clus >> (28 - i * 4)) & 15;
            ClusPoke(to, at + i, d < 10 ? 48 + d : 55 + d);
            i = i + 1;
        }
        while (i < 11)
        {
            ClusPoke(to, at + i, 32);
            i = i + 1;
        }
        KeptClus = clus;
        KeptLba = to;
        KeptOff = at;
        return 0;
    }

    // The next file entry of the scan: its cluster (KeptLba / Off: where), 0
    // at the end, -1 when a read failed.
    private static int OrphNext(int e0)
    {
        if (OrphReadFails() != 0)
            return -1;
        int off = DirScanNext();
        while (off >= 0)
        {
            long lba = DirScanLba();
            int c0 = ClusPeek(lba, off);
            if (c0 == 0)
                break;
            int attr = ClusPeek(lba, off + 11);
            if (c0 != 0xE5 && (attr & 0x18) == 0)      // not free, an LFN slot, a label, "." / ".."
            {
                int clus = EntryClus(lba, off);
                if (IsValidClus(clus) != 0 && Block.ReadFailures() == e0)
                {
                    KeptClus = clus;
                    KeptLba = lba;
                    KeptOff = off;
                    return clus;
                }
            }
            off = DirScanNext();
        }
        if (Block.ReadFailures() != e0)
            return -1;
        return 0;
    }

    /// <summary>The first cluster of kept file number i (from 0; KeptLba /
    /// KeptOff: its entry), 0 = no such, -1 + EIO = a read failed (the list
    /// did not end: VFS.ReconcileOrphans stops and says so).</summary>
    public static int OrphanAt(int i)
    {
        int d = OrphReady();
        if (d <= 0)
            return d;
        int e0 = Block.ReadFailures();
        DirScanStart(orphDir);
        while (true)
        {
            int c = OrphNext(e0);
            if (c < 0)
            {
                MarkIoError();
                return Capability.Fail(Capability.EIO);
            }
            if (c == 0 || i == 0)
                return c;
            i = i - 1;
        }
    }

    /// <summary>How many files are kept, -1 = a read failed (`test
    /// vfscontract`, `test crashfs`).</summary>
    public static int OrphanCount()
    {
        int d = OrphReady();
        if (d <= 0)
            return d;
        int e0 = Block.ReadFailures();
        int n = 0;
        DirScanStart(orphDir);
        while (true)
        {
            int c = OrphNext(e0);
            if (c < 0)
            {
                MarkIoError();
                return Capability.Fail(Capability.EIO);
            }
            if (c == 0)
                return n;
            n = n + 1;
        }
    }

    /// <summary>The kept file with first cluster clus is closed: its entry
    /// goes and its chain is freed (the unlink's order: the entry and the
    /// orphan-chain record in one commit, then the free). 0 also when there
    /// is none; -1 + errno leaves it for the next mount's walk.</summary>
    public static int OrphanRelease(int clus)
    {
        Block.TxBegin();
        return TxFinish(OrphanReleaseOp(clus));
    }

    private static int OrphanReleaseOp(int clus)
    {
        if (IsValidClus(clus) == 0)
            return 0;
        int d = OrphReady();
        if (d <= 0)
            return d;                        // EIO: the file stays kept (the walk after the next mount)
        int e0 = Block.ReadFailures();
        DirScanStart(orphDir);
        int c = OrphNext(e0);
        while (c > 0 && c != clus)
            c = OrphNext(e0);
        if (c < 0)
        {
            MarkIoError();
            return Capability.Fail(Capability.EIO);
        }
        if (c == 0)
            return 0;
        ClusPoke(KeptLba, KeptOff, 0xE5);
        Block.SetOrphan(clus);
        return CheckpointAndFree(clus) != 0 ? -1 : 0;
    }
}
