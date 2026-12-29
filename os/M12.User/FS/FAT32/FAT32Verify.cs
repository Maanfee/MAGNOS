// FAT32 filesystem checker (fsck): FAT32.Verify().
//
// Read-only consistency check of the whole mounted volume:
//   * every FAT chain (root dir, every subdirectory, every file) is walked
//     once, with a 2-bit-per-cluster ownership map: a cluster seen twice in
//     the SAME chain is a CYCLE, one already owned by another chain is a
//     CROSS-LINK - both detected in a single pass, no step limit guessing;
//   * a chain must end in EOC (>= 0x0FFFFFF8): running into a FREE (0)
//     entry, a bad-cluster mark or an out-of-range/reserved value is an
//     error (BADCLUS / FREE-IN-CHAIN);
//   * directory entries: start cluster in range, file size matches the
//     chain length (ceil(size / cluster bytes); size 0 may keep one
//     cluster - Truncate does), directories have size 0, "." points to the
//     directory itself and ".." to its parent (0 or rootClus for the root);
//   * free-cluster accounting: every allocated FAT entry must belong to
//     some chain (else LOST), FAT[0] carries the media marker, and all FAT
//     copies agree entry for entry.
// Runs automatically at mount when FsShim.DebugMode is set, and on
// demand through SYS_FAT_VERIFY (`test fsck`), which also has a debug-only
// injection mode that corrupts scratch files FSCK* in each of these ways
// and undoes it again, so every rule is proven to fire.
namespace M12.User;

public static partial class FAT32
{
    // problem categories (fsckCount index)
    public const int FSCK_BADCLUS = M12.Abi.SyscallABI.FSCK_BADCLUS;     // cluster number out of range / reserved / bad mark in a chain
    public const int FSCK_FREECHAIN = M12.Abi.SyscallABI.FSCK_FREECHAIN;   // chain runs into a free entry (no EOC)
    public const int FSCK_CROSSLINK = M12.Abi.SyscallABI.FSCK_CROSSLINK;   // cluster owned by two chains
    public const int FSCK_CYCLE = M12.Abi.SyscallABI.FSCK_CYCLE;       // chain loops back into itself
    public const int FSCK_SIZE = M12.Abi.SyscallABI.FSCK_SIZE;        // file size vs chain length
    public const int FSCK_DIRENT = M12.Abi.SyscallABI.FSCK_DIRENT;      // bad directory entry (dir size, ".", "..", dir without cluster)
    public const int FSCK_LOST = M12.Abi.SyscallABI.FSCK_LOST;        // allocated but referenced by no chain
    public const int FSCK_FATCOPY = M12.Abi.SyscallABI.FSCK_FATCOPY;     // FAT copies differ
    public const int FSCK_RESERVED = M12.Abi.SyscallABI.FSCK_RESERVED;    // FAT[0] media marker
    public const int FSCK_LIMIT = M12.Abi.SyscallABI.FSCK_LIMIT;       // checker limit hit (too many directories) - not counted as corruption
    public const int FSCK_KINDS = M12.Abi.SyscallABI.FSCK_KINDS;

    private const int FsckMaxDirs = 512;
    private const int FsckMaxPrinted = 12;
    private const int Eoc = 0x0FFFFFF8;
    private const int BadMark = 0x0FFFFFF7;

    // 2 bits per cluster: 0 unseen, 1 owned, 2 in the chain being walked.
    // Page memory (FsMem), not a managed array: the server's managed heap is
    // 256 KB in all, and a 512 MB volume of 512-byte clusters needs 256 KB
    // of map (a byte[] that big could never be allocated: fsck answered -1).
    private static nint fsckMap;
    private static int fsckMapLen;
    private static int[] fsckCount;
    private static int[] fsckDirClus;
    private static int[] fsckDirParent;
    private static int[] fsckFatWords;      // one FAT sector (128 entries) for the sequential scans
    private static int fsckPrint;
    private static int fsckPrinted;
    private static int fsckChainBad;        // the last WalkChain hit a problem
    private static long fsckEntLba;         // directory entry being checked (for messages), -1 = none
    private static int fsckEntOff;
    public static int FsckFiles;
    public static int FsckDirs;
    public static int FsckUsed;
    public static int FsckFree;
    public static int FsckBadMarked;

    /// <summary>Checks the whole volume. print = 1 prints each problem (first
    /// few) and a summary. Returns the number of problems (0 = clean), or -1
    /// when no volume is mounted / the map cannot be allocated / a disk read
    /// failed during the check.</summary>
    public static int Verify(int print)
    {
        if (ready == 0)
            return -1;
        if (fsckCount == null)
        {
            fsckCount = new int[FSCK_KINDS];
            fsckDirClus = new int[FsckMaxDirs];
            fsckDirParent = new int[FsckMaxDirs];
            fsckFatWords = new int[128];
        }
        int mapBytes = (maxDataClus + 2 + 3) / 4;
        if (fsckMap == 0 || fsckMapLen < mapBytes)
        {
            if (mapBytes > 16 * 1024 * 1024)
                return -1;                  // > 64M clusters
            fsckMap = FsMem.AllocBytes(mapBytes);
            if (fsckMap == 0)
                return -1;
            fsckMapLen = mapBytes;
        }
        int i = 0;
        while (i + 4 <= mapBytes)
        {
            FsMem.WriteU32(fsckMap + i, 0);
            i = i + 4;
        }
        while (i < mapBytes)
        {
            FsMem.WriteU8(fsckMap + i, 0);
            i = i + 1;
        }
        i = 0;
        while (i < FSCK_KINDS)
        {
            fsckCount[i] = 0;
            i = i + 1;
        }
        fsckPrint = print;
        fsckPrinted = 0;
        fsckEntLba = -1;
        FsckFiles = 0;
        FsckDirs = 0;
        FsckUsed = 0;
        FsckFree = 0;
        FsckBadMarked = 0;

        // a read that failed reads as zeros: free chains, lost clusters, a
        // short directory - problems the volume does not have. No verdict.
        int e0 = Block.ReadFailures();
        CheckTree();
        ScanFat();
        if (Block.ReadFailures() != e0)
        {
            if (print != 0)
                Console.WriteLine("fsck: disk reads failed during the check - no result");
            return -1;
        }

        int total = 0;
        i = 0;
        while (i < FSCK_LIMIT)
        {
            total = total + fsckCount[i];
            i = i + 1;
        }
        if (print != 0)
            PrintSummary(total);
        return total;
    }

    public static int FsckCount(int kind)
    {
        if (fsckCount == null || kind < 0 || kind >= FSCK_KINDS)
            return 0;
        return fsckCount[kind];
    }

    // ---- ownership map ----

    private static int MapGet(int c)
    {
        return (FsMem.ReadU8(fsckMap + (c >> 2)) >> ((c & 3) * 2)) & 3;
    }

    private static void MapSet(int c, int v)
    {
        int sh = (c & 3) * 2;
        int b = FsMem.ReadU8(fsckMap + (c >> 2));
        FsMem.WriteU8(fsckMap + (c >> 2), (b & ~(3 << sh)) | (v << sh));
    }

    // ---- chains ----

    /// <summary>Walks the chain starting at start, claiming every cluster.
    /// Returns its length in clusters (up to the first problem);
    /// fsckChainBad = 1 if it did not end cleanly in EOC.</summary>
    private static int WalkChain(int start)
    {
        fsckChainBad = 0;
        int n = 0;
        int c = start;
        int go = 1;
        while (go != 0)
        {
            if (IsValidClus(c) == 0)
            {
                Problem(FSCK_BADCLUS, start, c);
                go = 0;
            }
            else if (MapGet(c) == 2)
            {
                Problem(FSCK_CYCLE, start, c);
                go = 0;
            }
            else if (MapGet(c) == 1)
            {
                Problem(FSCK_CROSSLINK, start, c);
                go = 0;
            }
            else
            {
                MapSet(c, 2);
                n = n + 1;
                int next = ReadFatEntry(c);
                if (next >= Eoc)
                    go = 0;
                else if (next == 0)
                {
                    Problem(FSCK_FREECHAIN, start, c);
                    go = 0;
                }
                else if (next == BadMark)
                {
                    Problem(FSCK_BADCLUS, start, next);
                    go = 0;
                }
                else
                    c = next;
            }
        }
        // 2 (this chain) -> 1 (owned): the first n clusters from start are
        // exactly the ones just marked.
        c = start;
        int left = n;
        while (left > 0)
        {
            MapSet(c, 1);
            c = ReadFatEntry(c);
            left = left - 1;
        }
        return n;
    }

    // ---- directory tree ----

    private static void CheckTree()
    {
        int sp = 0;
        WalkChain(rootClus);
        FsckDirs = 1;
        fsckDirClus[0] = rootClus;
        fsckDirParent[0] = 0;
        sp = 1;
        while (sp > 0)
        {
            sp = sp - 1;
            int dir = fsckDirClus[sp];
            int parent = fsckDirParent[sp];
            sp = CheckDir(dir, parent, sp);
        }
    }

    /// <summary>Checks every entry of one directory; pushes its subdirectories
    /// on the work stack and returns the new stack depth.</summary>
    private static int CheckDir(int dir, int parent, int sp)
    {
        DirScanStart(dir);
        int off = DirScanNext();
        while (off >= 0)
        {
            long lba = DirScanLba();
            int b0 = ClusPeek(lba, off);
            if (b0 == 0)
                return sp;                          // end of directory
            int attr = ClusPeek(lba, off + 11);
            if (b0 != 0xE5 && attr != 0x0F && (attr & 0x08) == 0)
            {
                fsckEntLba = lba;
                fsckEntOff = off;
                int clus = (ClusPeek16(lba, off + 20) << 16) | ClusPeek16(lba, off + 26);
                long size = (long)(uint)ClusPeek32(lba, off + 28);
                int dot = DotKind(lba, off);
                if (dot == 1)
                {
                    if ((attr & 0x10) == 0 || clus != dir)
                        Problem(FSCK_DIRENT, dir, clus);
                }
                else if (dot == 2)
                {
                    int okParent = 0;
                    if (clus == parent) okParent = 1;
                    if (parent == rootClus && clus == 0) okParent = 1;
                    if ((attr & 0x10) == 0 || okParent == 0)
                        Problem(FSCK_DIRENT, parent, clus);
                }
                else if ((attr & 0x10) != 0)
                {
                    FsckDirs = FsckDirs + 1;
                    if (size != 0)
                        Problem(FSCK_DIRENT, clus, (int)size);
                    if (clus < 2)
                        Problem(FSCK_DIRENT, clus, 0);
                    else
                    {
                        int fresh = 0;
                        if (IsValidClus(clus) != 0 && MapGet(clus) == 0)
                            fresh = 1;
                        WalkChain(clus);
                        if (fresh != 0 && fsckChainBad == 0)
                        {
                            if (sp < FsckMaxDirs)
                            {
                                fsckDirClus[sp] = clus;
                                fsckDirParent[sp] = dir;
                                sp = sp + 1;
                            }
                            else
                                fsckCount[FSCK_LIMIT] = fsckCount[FSCK_LIMIT] + 1;
                        }
                    }
                }
                else
                {
                    FsckFiles = FsckFiles + 1;
                    if (clus == 0)
                    {
                        if (size != 0)
                            Problem(FSCK_SIZE, 0, (int)size);
                    }
                    else
                    {
                        int n = WalkChain(clus);
                        if (fsckChainBad == 0)
                        {
                            long need = (size + clusBytes - 1) / clusBytes;
                            int ok = 0;
                            if (n == need) ok = 1;
                            if (size == 0 && n == 1) ok = 1;
                            if (ok == 0)
                                Problem(FSCK_SIZE, n, (int)need);
                        }
                    }
                }
                fsckEntLba = -1;
            }
            off = DirScanNext();
        }
        return sp;
    }

    // 1 = ".", 2 = "..", 0 = anything else
    private static int DotKind(long lba, int off)
    {
        if (ClusPeek(lba, off) != 46)
            return 0;
        int second = ClusPeek(lba, off + 1);
        int k = 2;
        if (second == 46)
            k = 3;
        else if (second != 32)
            return 0;
        while (k < 11)
        {
            if (ClusPeek(lba, off + k) != 32)
                return 0;
            k = k + 1;
        }
        if (second == 46)
            return 2;
        return 1;
    }

    // ---- FAT scan: lost / free / bad marks, FAT copies, FAT[0] ----

    private static void ScanFat()
    {
        int entries = maxDataClus + 2;
        int sectors = (entries * 4 + 511) / 512;
        if (sectors > fatSz)
            sectors = fatSz;
        int s = 0;
        while (s < sectors)
        {
            int lba0 = rsvdSec + s;
            int k = 0;
            while (k < 128)
            {
                fsckFatWords[k] = Block.Peek32(lba0, k * 4);
                k = k + 1;
            }
            k = 0;
            while (k < 128)
            {
                int c = s * 128 + k;
                int v = fsckFatWords[k] & 0x0FFFFFFF;
                if (c == 0)
                {
                    if ((v & 0x0FFFFF00) != 0x0FFFFF00)
                        Problem(FSCK_RESERVED, 0, v);
                }
                else if (c >= 2 && c < entries)
                {
                    if (v == 0)
                        FsckFree = FsckFree + 1;
                    else if (MapGet(c) != 0)
                        FsckUsed = FsckUsed + 1;
                    else if (v == BadMark)
                        FsckBadMarked = FsckBadMarked + 1;
                    else
                        Problem(FSCK_LOST, c, v);
                }
                k = k + 1;
            }
            int f = 1;
            while (f < numFats)
            {
                int lbaF = rsvdSec + f * fatSz + s;
                k = 0;
                while (k < 128)
                {
                    int c2 = s * 128 + k;
                    if (c2 < entries)
                    {
                        int w = Block.Peek32(lbaF, k * 4);
                        if ((w & 0x0FFFFFFF) != (fsckFatWords[k] & 0x0FFFFFFF) && c2 != 1)
                            Problem(FSCK_FATCOPY, c2, w & 0x0FFFFFFF);
                    }
                    k = k + 1;
                }
                f = f + 1;
            }
            s = s + 1;
        }
    }

    // ---- reporting ----

    private static void Problem(int kind, int a, int b)
    {
        fsckCount[kind] = fsckCount[kind] + 1;
        fsckChainBad = 1;
        if (fsckPrint == 0 || fsckPrinted >= FsckMaxPrinted)
            return;
        fsckPrinted = fsckPrinted + 1;
        Console.Write("FSCK: ");
        Console.Write(KindName(kind));
        if (fsckEntLba >= 0)
        {
            Console.Write(" '");
            int k = 0;
            while (k < 11)
            {
                int ch = ClusPeek(fsckEntLba, fsckEntOff + k);
                if (ch > 32 && ch < 127)
                    Console.Write((char)ch);
                k = k + 1;
            }
            Console.Write("'");
        }
        Console.WriteLine(" ({0}, 0x{1:X})", a, (uint)b);
    }

    private static string KindName(int kind)
    {
        if (kind == FSCK_BADCLUS) return "bad cluster number in chain";
        if (kind == FSCK_FREECHAIN) return "chain runs into a free cluster (no EOC)";
        if (kind == FSCK_CROSSLINK) return "cross-linked cluster";
        if (kind == FSCK_CYCLE) return "cycle in chain";
        if (kind == FSCK_SIZE) return "size/chain mismatch (clusters, needed)";
        if (kind == FSCK_DIRENT) return "bad directory entry";
        if (kind == FSCK_LOST) return "lost cluster";
        if (kind == FSCK_FATCOPY) return "FAT copies differ";
        if (kind == FSCK_RESERVED) return "bad FAT[0] media marker";
        return "checker limit";
    }

    private static void PrintSummary(int total)
    {
        Console.Write("FSCK: {0} problem(s); ", total);
        Console.Write("{0} files, {1} dirs, ", FsckFiles, FsckDirs);
        Console.WriteLine("clusters used {0} free {1} bad {2}", FsckUsed, FsckFree, FsckBadMarked);
        if (total != 0)
        {
            Console.Write("FSCK: badclus {0} freechain {1} crosslink {2} cycle {3} ",
                fsckCount[FSCK_BADCLUS], fsckCount[FSCK_FREECHAIN], fsckCount[FSCK_CROSSLINK], fsckCount[FSCK_CYCLE]);
            Console.WriteLine("size {0} dirent {1} lost {2} fatcopy {3}",
                fsckCount[FSCK_SIZE], fsckCount[FSCK_DIRENT], fsckCount[FSCK_LOST], fsckCount[FSCK_FATCOPY]);
        }
    }

    // ---- injection (checker self-test, `test fsck`) ----
    //
    // Corrupts a scratch object in exactly one way so the test can prove the
    // matching rule fires, then FsckUndo puts back the exact old value.
    // Only root entries whose name starts with "FSCK" can be targeted, and
    // only one injection is active at a time. Every write is one journal
    // transaction, like any other FAT32 operation.
    private static int injActive;   // 1 while an injection is in place
    private static int injKind;
    private static long injA;     // cluster / dir lba that was changed
    private static int injB;      // dir offset (size/dirent kinds)
    private static int injOld;    // value to restore

    /// <summary>kind = an FSCK_* category. path = FSCK* file (FSCK_DIRENT: an
    /// FSCK* directory); path2 = second file (FSCK_CROSSLINK only). 0 = done,
    /// -1 = refused (bad name/shape, or another injection active).</summary>
    public static int FsckInject(int kind, nint path, nint path2)
    {
        if (ready == 0 || injActive != 0)
            return -1;
        int first = FsckTarget(path);
        if (first < 0)
            return -1;
        long dirLba = lastDirLba;
        int dirOff = lastDirOff;
        int len = ChainLen(first);
        int last = ChainAt(first, len - 1);
        int r = -1;
        Block.TxBegin();
        if (kind == FSCK_SIZE && len >= 1)
        {
            injA = dirLba; injB = dirOff;
            injOld = ClusPeek32(dirLba, dirOff + 28);
            ClusPoke32(dirLba, dirOff + 28, injOld + 3 * clusBytes);
            r = 0;
        }
        else if (kind == FSCK_DIRENT)
        {
            injA = dirLba; injB = dirOff;
            injOld = ClusPeek32(dirLba, dirOff + 28);
            ClusPoke32(dirLba, dirOff + 28, 512);   // a directory must have size 0
            r = 0;
        }
        else if (kind == FSCK_CYCLE && len >= 2)
        {
            injA = last; injOld = ReadFatEntry(last);
            WriteFatEntry(last, first);
            r = 0;
        }
        else if (kind == FSCK_FREECHAIN && len >= 2)
        {
            injA = last; injOld = ReadFatEntry(last);
            WriteFatEntry(last, 0);
            r = 0;
        }
        else if (kind == FSCK_BADCLUS && len >= 2)
        {
            injA = first; injOld = ReadFatEntry(first);
            WriteFatEntry(first, 0x0FFFFFF5);       // reserved value inside a chain
            r = 0;
        }
        else if (kind == FSCK_CROSSLINK && len >= 2)
        {
            int g = FsckTarget(path2);
            if (g >= 0 && g != first)
            {
                int gLast = ChainAt(g, ChainLen(g) - 1);
                injA = gLast; injOld = ReadFatEntry(gLast);
                WriteFatEntry(gLast, ChainAt(first, 1));   // G's tail -> F's 2nd cluster
                r = 0;
            }
        }
        else if (kind == FSCK_LOST)
        {
            int c = maxDataClus + 1;
            while (c >= 2 && ReadFatEntry(c) != 0)
                c = c - 1;
            if (c >= 2)
            {
                injA = c; injOld = 0;
                WriteFatEntry(c, 0x0FFFFFFF);         // allocated, owned by nobody
                r = 0;
            }
        }
        else if (kind == FSCK_FATCOPY && numFats > 1)
        {
            int off = first * 4;
            injA = rsvdSec + fatSz + off / 512;
            injB = off % 512;
            injOld = Block.Peek32(injA, injB);
            Block.Poke32(injA, injB, (injOld & ~0x0FFFFFFF) | ((injOld + 1) & 0x0FFFFFFF)); // FAT #2 only
            r = 0;
        }
        Block.TxEnd();
        if (r == 0)
        {
            injKind = kind;
            injActive = 1;
        }
        return r;
    }

    public static int FsckUndo()
    {
        if (injActive == 0)
            return -1;
        Block.TxBegin();
        if (injKind == FSCK_SIZE || injKind == FSCK_DIRENT)
            ClusPoke32(injA, injB + 28, injOld);
        else if (injKind == FSCK_FATCOPY)
            Block.Poke32(injA, injB, injOld);
        else
            WriteFatEntry((int)injA, injOld);   // a cluster here
        Block.TxEnd();
        injActive = 0;
        return 0;
    }

    // First cluster of an FSCK* entry in the root (file or directory), or -1.
    // The name may come as "/FSCK..." (the kernel makes a relative path
    // absolute against the caller's working directory).
    private static int FsckTarget(nint path)
    {
        if (UserAccess.IsValidUserCString(path) == 0)
            return -1;
        nint b = path;
        if (UserCopy.PathByte(b) == 47)
            b = b + 1;
        if (UserCopy.PathByte(b) != 70 || UserCopy.PathByte(b + 1) != 83
            || UserCopy.PathByte(b + 2) != 67 || UserCopy.PathByte(b + 3) != 75)
            return -1;                              // "FSCK"
        int k = 4;
        while (UserCopy.PathByte(b + k) != 0)
        {
            if (UserCopy.PathByte(b + k) == 47)
                return -1;                          // root entries only
            k = k + 1;
        }
        if (LookupAny(path) != 0 || IsValidClus(lastClus) == 0)
            return -1;
        return lastClus;
    }

    private static int ChainLen(int first)
    {
        int n = 0;
        int c = first;
        while (IsValidClus(c) != 0 && n <= maxDataClus)
        {
            n = n + 1;
            c = ReadFatEntry(c);
        }
        return n;
    }

    private static int ChainAt(int first, int index)
    {
        int c = first;
        while (index > 0)
        {
            c = ReadFatEntry(c);
            index = index - 1;
        }
        return c;
    }
}
