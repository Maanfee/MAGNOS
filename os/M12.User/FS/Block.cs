namespace M12.User;
// Block Device Layer
public static class Block
{
    public const int SectorSize = 512;
    private const int SectorsPerFrame = 8;

    // 64-bit physical addressing: these are real physical
    // frame addresses (FsMem.AllocFrame() results), which can now exceed
    // the old 1GB/4GB ceiling. `frames` wraps each long in a 1-field
    // struct because this compiler's `ldelem.i8`/`stelem.i8` (direct
    // long[] element access) is unimplemented - the same struct-array
    // workaround already used by VFS's InodeRecord/OfdRecord.
    private struct FrameSlot { public long Value; }
    private static int ready;
    private static int useAta;
    private static long sectorCount;   // the volume's sectors, up to 2^32 - 1 (BlockDev.SectorCount)
    // The volume this layer exposes. disk.img is GPT + one FAT32
    // partition: Initialize (FindVolume) reads the table and every LBA this
    // class takes - FAT32, the journal, fsck, the crash test and the raw
    // SYS_BLK_READ/WRITE syscalls alike - is relative to that partition
    // (like /dev/sda1, not /dev/sda): lba 0 is the FAT32 boot sector and
    // sectorCount is the partition length. Only DiskRead/DiskWrite add
    // partStart, so the partition table is out of reach of
    // anything above this layer. 0 for a superfloppy (BPB at LBA 0) and
    // the ramdisk.
    private static long partStart;
    // Read-ahead cache: CacheWindows windows of up to CacheSectors
    // consecutive (aligned) sectors, one frame each, each loaded with ONE
    // multi-sector call to BLOCK.ELF; replaced least-recently-used, so the
    // FAT and the directory/data being walked keep a window each instead of
    // evicting one another. winDirty is a bitmask of modified sectors,
    // written back as contiguous runs. A window is invalidated whenever a
    // sector in it may have changed on disk behind it (taken over by the
    // journal, a committed transaction applied, a raw write, a replay).
    private const int CacheSectors = 8;
    // 4 MB: enough to keep a dynamic
    // program's libc.so.6 + ld.so (and the program) between two runs -
    // `test gnu` started one ~100 times, each re-reading 2.3 MB from disk
    private const int CacheWindows = 1024;
    private static FrameSlot[]? winBuf;
    private static long[]? winLba;
    private static int[]? winN;
    private static int[]? winValid;
    private static int[]? winDirty;
    private static int[]? winUse;
    private static int winClock;
    private static int curWin;            // the window LoadCache found / filled
    private static int prevWin;           // the one before it (FindWin's fast path)
    private static long rawBuf;           // raw writes' staging sector

    // ---- Metadata journal (redo log, ordered mode) ----
    // Between TxBegin/TxEnd every sector a caller POKES (outside data mode)
    // is buffered in txSlots instead of reaching the disk. TxCommit then
    // (two flushes):
    //   1. writes the file data (plain cache), FLUSH - data before the
    //      metadata that references it, and the previous commit's home
    //      sectors (2.) before its journal is overwritten
    //   2. writes the sector images to the journal area, then the commit
    //      header (lbas + a checksum over the sequence and every image),
    //      FLUSH  <- commit point
    //   3. writes every image to its home sector - no flush: the next
    //      commit's (or Sync's) first flush makes them durable, and until
    //      then the record stays committed: a crash replays it (idempotent)
    // A crash before 2's flush leaves the old metadata - a header the disk
    // kept without all its images fails the checksum and is ignored. After
    // it, JournalAttach at the next mount replays the images (the newest
    // record only). Data-mode pokes (new cluster zeroing,
    // file content) bypass the journal: they only ever target clusters the
    // on-disk metadata does not reference yet, or file content in place.
    // Without an attached journal (ramdisk, or no journal file) Tx* are
    // no-ops and every poke goes straight through the plain cache as before.
    public const int TxMax = 64;                 // sectors per transaction
    // the slots TxNearlyFull leaves a transaction (crash test: SetTxLimit -
    // `test crashfs` makes a 2 MB write commit early, mark p); 0 = TxMax
    private static int txLimit;
    public const int JournalSectors = TxMax + 1; // header + images
    private const int TxFrameCount = 8;          // TxMax * 512 / 4096
    private const int JMagic = 0x4A32314D;       // "M12J"
    private static FrameSlot[] txFrames;
    private static long[] txLba;
    private static int txCount;
    private static int txDepth;
    private static int txData;
    private static int txOverflow;
    private static int txLost;        // a Poke / ZeroSector of this transaction was lost (its sector could not be read): NoteLost
    private static int lostWrites;    // such losses since boot (SYS_FAT_CRASH 14, n 2)
    private static long hdrBuf;
    private static long jLba;     // journal header sector; 0 = no journal
    private static int jSeq;
    // Crash-injection test: set to 1, rebuild, then do any FAT write (e.g.
    // `rm` a file). The kernel halts right after the commit record, before
    // any home sector is written; the next boot must print "journal
    // replayed N sectors" and show the operation fully applied.
    private static int CrashTestAfterCommit = 0;

    // Orphan record (crash-safe chain freeing): the head of a FAT chain that
    // is unlinked but not yet (fully) freed. Kept in the journal HEADER
    // sector (bytes 496..503, past the lba list), so it is written by the
    // very commit record of the transaction that set it - atomic with it.
    // FAT32 sets it in the transaction that unlinks a chain, moves it along
    // while FreeChain commits chunk by chunk, clears it at the end; the next
    // mount finishes an interrupted free (FAT32.Initialize).
    private const int OrphanMagic = 0x4E414850;     // "PHAN"
    private static int orphanClus;
    private static int orphanDirty;

    public static void SetOrphan(int clus)
    {
        int lk = BlkLock();
        if (orphanClus != clus)
        {
            orphanClus = clus;
            orphanDirty = 1;
        }
        BlkUnlock(lk);
    }

    /// <summary>The orphan as persisted on disk (valid after JournalAttach).</summary>
    public static int GetOrphan() { return orphanClus; }

    private static int BlkLock()
    {
        return FsHw.SaveFlagsAndCli();
    }

    private static void BlkUnlock(int flags)
    {
        FsHw.RestoreFlags(flags);
    }

    public static void Initialize()
    {
        ready = 0; useAta = 0; sectorCount = 0; partStart = 0;
        // The device - volume discovery (MBR), ATA or the ramdisk fallback -
        // is BLOCK.ELF's (Servers/BlockServer.cs): this layer keeps the cache and the
        // journal, which belong to the file system above it.
        if (BlockDev.Connect() != 0)
        {
            // (a secondary volume's - no disk, no FAT32 on it - is asked again at
            // its next request, at most once a second: said nothing each time)
            if (BlockDev.Svc == M12.Abi.SyscallABI.SVC_BLOCK)
                Console.WriteLine("Block: no block device service");
            return;
        }
        useAta = BlockDev.IsAta();
        sectorCount = BlockDev.SectorCount();
        partStart = BlockDev.PartStart();
        if (winBuf == null)
        {
            winBuf = new FrameSlot[CacheWindows];
            winLba = new long[CacheWindows];
            winN = new int[CacheWindows];
            winValid = new int[CacheWindows];
            winDirty = new int[CacheWindows];
            winUse = new int[CacheWindows];
            int w = 0;
            while (w < CacheWindows)
            {
                winBuf[w].Value = FsMem.AllocFrame();
                if (winBuf[w].Value == 0) { Console.WriteLine("Block: cache alloc failed"); return; }
                w = w + 1;
            }
            rawBuf = FsMem.AllocFrame();
            if (rawBuf == 0) { Console.WriteLine("Block: cache alloc failed"); return; }
        }
        InvalidateAll();
        txCount = 0; txDepth = 0; txData = 0; txOverflow = 0; txLost = 0; jLba = 0; jSeq = 0;
        if (useAta != 0 && (txFrames == null || hdrBuf == 0))
        {
            // (once: the USB volume's server initializes again until its disk mounts)
            // Journal buffers - only a real disk can crash mid-update.
            // Allocation failure just leaves jLba = 0 (journal disabled).
            txFrames = new FrameSlot[TxFrameCount];
            txLba = new long[TxMax];
            hdrBuf = FsMem.AllocFrame();
            int f = 0;
            while (f < TxFrameCount && hdrBuf != 0)
            {
                txFrames[f].Value = FsMem.AllocFrame();
                if (txFrames[f].Value == 0) hdrBuf = 0;
                f = f + 1;
            }
        }
        ready = 1;
    }

    // The only places that touch the disk (BLOCK.ELF adds the partition
    // start; lba is volume-relative).
    private static int DiskRead(long lba, long buf)
    {
        return BlockDev.Read(lba, buf);
    }

    private static int DiskWrite(long lba, long buf)
    {
        return BlockDev.Write(lba, buf);
    }

    /// <summary>Disk LBA of the volume's sector 0 (the FAT32 partition's
    /// start; 0 without a partition table or on the ramdisk).</summary>
    public static long GetPartitionStart() { return partStart; }

    public static int IsReady() { return ready; }
    public static long GetSectorCount() { return sectorCount; }
    public static int IsATA() { return useAta; }

    /// <summary>Flush dirty sector cache to disk.</summary>
    public static int Sync()
    {
        int __blkLk = BlkLock();

        if (ready == 0) { int __br = -1; BlkUnlock(__blkLk); return __br; }
        // a write-back or flush that failed is the caller's error (the dirty
        // sectors stay dirty: a later sync tries them again)
        int r = FlushCache();
        // Inside a transaction the buffered metadata is written by TxCommit;
        // outside one, make everything written so far durable.
        if (txDepth == 0 && useAta != 0 && BlockDev.Flush() != 0)
            r = -1;
        BlkUnlock(__blkLk);
        return r;
    }

    // Write back window w's dirty sectors (contiguous runs, one call each).
    // A run's dirty bits are cleared only once it was written: 0, or -1 when
    // a write failed (those sectors stay dirty).
    private static int FlushWin(int w)
    {
        if (winValid[w] == 0 || winDirty[w] == 0) return 0;
        if (failed != 0) return -1;      // read-only until the remount
        int r = 0;
        int i = 0;
        while (i < winN[w])
        {
            if ((winDirty[w] & (1 << i)) == 0)
            {
                i = i + 1;
                continue;
            }
            int run = 1;
            while (i + run < winN[w] && (winDirty[w] & (1 << (i + run))) != 0)
                run = run + 1;
            if (BlockDev.WriteN(winLba[w] + i, run, winBuf[w].Value + i * SectorSize) == 0)
                winDirty[w] = winDirty[w] & ~(((1 << run) - 1) << i);
            else
                r = -1;
            i = i + run;
        }
        return r;
    }

    // ---- vectors: several ranges in one request (BlockDev.WriteV, BLOCK's
    // WRITEV) - the disk may write them at once (AHCI: NCQ), in any order. Used
    // where the order among the writes does not matter: the file data before a
    // commit's first flush, a commit's home sectors (replayable), Sync. A range
    // is a run of adjacent sectors (VecBegin, VecPut each, VecEnd); the vector
    // goes out when it is full (BlkVec.MAX_SEGS ranges, MAX_SECTORS in all) and
    // at the end (VecSend). The cache windows a range came from are cleaned
    // only once their vector was written (pend*). ----
    private const int PendMax = 256;
    private static long vecList;
    private static long vecBuf;
    private static int vecK;
    private static int vecN;
    private static long vecStart;
    private static int vecRun;
    private static int[] pendWin;
    private static int[] pendMask;
    private static int pendN;
    public static int VectorsSent;   // since boot (SYS_FAT_CRASH 14, n 3)

    private static int VecInit()
    {
        if (vecList == 0)
            vecList = FsMem.AllocBytes(BlkVec.MAX_SEGS * BlkVec.ENTRY);
        if (vecBuf == 0)
            vecBuf = FsMem.AllocBytes(BlkDrvOps.MAX_SECTORS * SectorSize);
        if (pendWin == null)
        {
            pendWin = new int[PendMax];
            pendMask = new int[PendMax];
        }
        return vecList != 0 && vecBuf != 0 ? 0 : -1;
    }

    // room for a range of n sectors (from `wins` windows): else what is
    // collected goes out first - 0, or -1 when that write failed
    private static int VecRoom(int n, int wins)
    {
        if (vecK < BlkVec.MAX_SEGS && vecN + n <= BlkDrvOps.MAX_SECTORS && pendN + wins <= PendMax)
            return 0;
        return VecSend();
    }

    private static void VecBegin(long lba)
    {
        vecStart = lba;
        vecRun = 0;
    }

    private static void VecPut(long src, int sectors)
    {
        FsMem.Copy(vecBuf + (vecN + vecRun) * SectorSize, src, sectors * SectorSize);
        vecRun = vecRun + sectors;
    }

    private static void VecEnd()
    {
        BlkVec.Set(vecList, vecK, vecStart, vecRun);
        vecK = vecK + 1;
        vecN = vecN + vecRun;
    }

    private static void VecPend(int w, int mask)
    {
        pendWin[pendN] = w;
        pendMask[pendN] = mask;
        pendN = pendN + 1;
    }

    // what is collected, as one request; its windows cleaned once written
    private static int VecSend()
    {
        if (vecK == 0)
            return 0;
        int r = BlockDev.WriteV(vecK, vecList, vecBuf);
        VectorsSent = VectorsSent + 1;
        if (r == 0)
        {
            int i = 0;
            while (i < pendN)
            {
                winDirty[pendWin[i]] = winDirty[pendWin[i]] & ~pendMask[i];
                i = i + 1;
            }
        }
        vecK = 0;
        vecN = 0;
        pendN = 0;
        return r == 0 ? 0 : -1;
    }

    // Every dirty window to the disk, by disk address, as vectors: a run of
    // adjacent, wholly dirty windows (a file written in order) is one range of
    // up to FlushRun windows; a partly dirty window gives a range per run of its
    // dirty sectors. Up to 32 ranges a request (it was a request per range).
    private const int FlushRun = 8;
    private static int[] dirtyWins;

    // 0, or -1 when a write failed (those windows stay dirty).
    private static int FlushCache()
    {
        if (winValid == null) return 0;
        if (failed != 0) return -1;      // read-only until the remount
        int r = 0;
        if (dirtyWins == null)
            dirtyWins = new int[CacheWindows];
        if (VecInit() != 0)
            return -1;
        int d = 0;
        int w = 0;
        while (w < CacheWindows)
        {
            if (winValid[w] != 0 && winDirty[w] != 0)
            {
                int at = d;
                while (at > 0 && winLba[dirtyWins[at - 1]] > winLba[w])
                {
                    dirtyWins[at] = dirtyWins[at - 1];
                    at = at - 1;
                }
                dirtyWins[at] = w;
                d = d + 1;
            }
            w = w + 1;
        }
        int j = 0;
        while (j < d)
        {
            int k = j;
            while (k < d && k - j < FlushRun && WholeDirty(dirtyWins[k])
                && (k == j || winLba[dirtyWins[k]] == winLba[dirtyWins[k - 1]] + CacheSectors))
                k = k + 1;
            if (k - j >= 2)
            {
                // adjacent whole windows: one range
                if (VecRoom((k - j) * CacheSectors, k - j) != 0)
                    r = -1;
                VecBegin(winLba[dirtyWins[j]]);
                int m = j;
                while (m < k)
                {
                    VecPut(winBuf[dirtyWins[m]].Value, CacheSectors);
                    VecPend(dirtyWins[m], (1 << CacheSectors) - 1);
                    m = m + 1;
                }
                VecEnd();
                j = k;
                continue;
            }
            // one window: a range per run of its dirty sectors
            int dw = dirtyWins[j];
            int i = 0;
            while (i < winN[dw])
            {
                if ((winDirty[dw] & (1 << i)) == 0)
                {
                    i = i + 1;
                    continue;
                }
                int run = 1;
                while (i + run < winN[dw] && (winDirty[dw] & (1 << (i + run))) != 0)
                    run = run + 1;
                if (VecRoom(run, 1) != 0)
                    r = -1;
                VecBegin(winLba[dw] + i);
                VecPut(winBuf[dw].Value + i * SectorSize, run);
                VecPend(dw, ((1 << run) - 1) << i);
                VecEnd();
                i = i + run;
            }
            j = j + 1;
        }
        if (VecSend() != 0)
            r = -1;
        return r;
    }

    private static bool WholeDirty(int w)
    {
        return winN[w] == CacheSectors && winDirty[w] == (1 << CacheSectors) - 1;
    }

    // Forget every window without writing (a "reboot", or the disk below
    // changed: callers flush first when the dirty data must survive).
    private static void InvalidateAll()
    {
        if (winValid == null) return;
        int w = 0;
        while (w < CacheWindows)
        {
            winValid[w] = 0;
            winDirty[w] = 0;
            w = w + 1;
        }
    }

    private static int FindWin(long lba)
    {
        if (winValid == null) return -1;
        // the last two windows used first (FAT chain and file data alternate)
        if (InWin(curWin, lba) != 0) return curWin;
        if (InWin(prevWin, lba) != 0) return prevWin;
        int w = 0;
        while (w < CacheWindows)
        {
            if (winValid[w] != 0 && lba >= winLba[w] && lba < winLba[w] + winN[w])
                return w;
            w = w + 1;
        }
        return -1;
    }

    private static int InWin(int w, long lba)
    {
        if (w < 0 || w >= CacheWindows || winValid[w] == 0) return 0;
        if (lba >= winLba[w] && lba < winLba[w] + winN[w]) return 1;
        return 0;
    }

    // Write back and forget the window holding lba, if any: 0, or -1 when
    // its write-back failed (it then stays, dirty).
    private static int DropWindowOf(long lba)
    {
        int w = FindWin(lba);
        if (w < 0) return 0;
        if (FlushWin(w) != 0) return -1;
        winValid[w] = 0;
        return 0;
    }

    /// <summary>
    /// Address of the in-memory copy of `lba` that a read (write == 0) or a
    /// write (write == 1) must use, or 0 on failure. A sector already in the
    /// open transaction is always served from its slot, so reads see
    /// uncommitted metadata and data-mode writes never leave a stale slot.
    /// </summary>
    // Reads that could not be served (the sector's disk read failed, or the
    // write-back of the window it would replace): Peek / Peek16 / Peek32
    // then return 0, which looks like data (a free FAT entry, the end of a
    // directory). FAT32 compares this count around a walk to tell a read
    // error (EIO) from what the bytes would mean (ReadFatEntry, FindInDir).
    private static int readFails;

    public static int ReadFailures() { return readFails; }

    private static long SectorFor(long lba, int write)
    {
        if (write != 0 && failed != 0)
            return 0;                    // read-only until the remount (Fail)
        int s = TxFind(lba);
        if (s >= 0)
            return TxSlotAddr(s);
        if (write != 0 && txDepth > 0 && txData == 0 && jLba != 0)
        {
            s = TxAdd(lba);
            if (s < 0)
            {
                txOverflow = 1;
                return 0;
            }
            return TxSlotAddr(s);
        }
        if (LoadCache(lba) != 0)
        {
            if (write == 0)
                readFails = readFails + 1;
            return 0;
        }
        int cw = curWin;
        if (write != 0) winDirty[cw] = winDirty[cw] | (1 << (int)(lba - winLba[cw]));
        return winBuf[cw].Value + (lba - winLba[cw]) * SectorSize;
    }

    private static long TxSlotAddr(int s)
    {
        return txFrames[s / SectorsPerFrame].Value + (s % SectorsPerFrame) * SectorSize;
    }

    private static int TxFind(long lba)
    {
        int i = 0;
        while (i < txCount)
        {
            if (txLba[i] == lba) return i;
            i = i + 1;
        }
        return -1;
    }

    // New slot holding lba's current content: taken over from the plain
    // cache when it holds lba (which is then dropped, so it can never flush
    // a stale copy later), else read from disk. -1 when the tx is full.
    private static int TxAdd(long lba)
    {
        if (txCount >= TxMax) return -1;
        int s = txCount;
        long dst = TxSlotAddr(s);
        int tw = FindWin(lba);
        if (tw >= 0)
        {
            // lba's current content (with any data-mode change) moves into
            // the slot; the rest of the window is written back and the
            // window dropped, so no copy of lba can be served or flushed
            // later.
            CopySector(winBuf[tw].Value + (lba - winLba[tw]) * SectorSize, dst);
            int bit = 1 << (int)(lba - winLba[tw]);
            int wasDirty = winDirty[tw] & bit;
            winDirty[tw] = winDirty[tw] & ~bit;
            if (FlushWin(tw) != 0)
            {
                // the rest could not be written: nothing taken over, the
                // window stays as it was (the transaction fails)
                winDirty[tw] = winDirty[tw] | wasDirty;
                return -1;
            }
            winValid[tw] = 0;
        }
        else if (DiskRead(lba, dst) != 0)
            return -1;
        txLba[s] = lba;
        txCount = txCount + 1;
        return s;
    }

    private static void CopySector(long src, long dst)
    {
        int i = 0;
        while (i < SectorSize)
        {
            FsMem.WriteU32(dst + i, FsMem.ReadU32(src + i));
            i = i + 4;
        }
    }

    private static void SetCur(int w)
    {
        if (w != curWin)
        {
            prevWin = curWin;
            curWin = w;
        }
    }

    private static int LoadCache(long lba)
    {
        winClock = winClock + 1;
        int w = FindWin(lba);
        if (w >= 0)
        {
            winUse[w] = winClock;
            SetCur(w);
            return 0;
        }
        // victim: an empty window, else the least recently used one
        int v = 0;
        int i = 0;
        while (i < CacheWindows)
        {
            if (winValid[i] == 0)
            {
                v = i;
                break;
            }
            if (winUse[i] < winUse[v])
                v = i;
            i = i + 1;
        }
        long start = lba & ~(long)(CacheSectors - 1);
        int ra = ReadAheadCount(start);
        if (ra > 1)
            return LoadAhead(start, ra);
        // a victim whose dirty sectors cannot be written is not given up
        if (FlushWin(v) != 0) return -1;
        winValid[v] = 0;
        int n = CacheSectors;
        if (start + n > sectorCount)
            n = (int)(sectorCount - start);
        if (BlockDev.ReadN(start, n, winBuf[v].Value) != 0) return -1;
        winLba[v] = start; winN[v] = n; winValid[v] = 1; winDirty[v] = 0; winUse[v] = winClock;
        lastMiss = start;
        SetCur(v);
        return 0;
    }

    // ---- read-ahead: a sequential reader gets RaWindows windows per request ----
    // One window per request was one trip through BLOCK.ELF and the disk driver and
    // one ATA command per 4 KB (cold file reads ~4 MB/s, test spawnbench).
    // A miss right after the window of the previous miss loads up to
    // RaWindows windows with one ReadN; each becomes an ordinary window.
    private const int RaWindows = 8;
    private static long lastMiss = -1;    // the start of the window the last miss loaded
    private static long raBuf;

    // windows to load for a miss at start: 1, or (a sequential reader) the
    // full uncached windows from start on, at most RaWindows
    private static int ReadAheadCount(long start)
    {
        if (lastMiss < 0 || start != lastMiss + CacheSectors)
            return 1;
        if (raBuf == 0)
            raBuf = FsMem.AllocBytes(RaWindows * CacheSectors * SectorSize);
        if (raBuf == 0)
            return 1;
        int k = 0;
        while (k < RaWindows)
        {
            long s = start + k * CacheSectors;
            if (s + CacheSectors > sectorCount || (k > 0 && FindWin(s) >= 0))
                break;
            k = k + 1;
        }
        return k;
    }

    private static int LoadAhead(long start, int k)
    {
        if (BlockDev.ReadN(start, k * CacheSectors, raBuf) != 0) return -1;
        int first = -1;
        int j = 0;
        while (j < k)
        {
            winClock = winClock + 1;
            // victim: an empty window, else the least recently used one
            int v = 0;
            int i = 0;
            while (i < CacheWindows)
            {
                if (winValid[i] == 0)
                {
                    v = i;
                    break;
                }
                if (winUse[i] < winUse[v])
                    v = i;
                i = i + 1;
            }
            if (FlushWin(v) != 0)
            {
                // its dirty sectors could not be written: it stays; the
                // read-ahead stops (the window asked for, j == 0, fails)
                if (j == 0)
                    return -1;
                break;
            }
            FsMem.Copy(winBuf[v].Value, raBuf + j * CacheSectors * SectorSize, CacheSectors * SectorSize);
            winLba[v] = start + j * CacheSectors; winN[v] = CacheSectors; winValid[v] = 1; winDirty[v] = 0; winUse[v] = winClock;
            if (j == 0)
                first = v;
            j = j + 1;
        }
        lastMiss = start + (j - 1) * CacheSectors;
        // the window asked for is the newest: the read-ahead ones are not
        // evicted before it
        winUse[first] = winClock;
        SetCur(first);
        return 0;
    }

    public static int Read(long lba, nint userBuf)
    {
        int __blkLk = BlkLock();

        if (ready == 0 || lba < 0 || lba >= sectorCount) { int __br = -1; BlkUnlock(__blkLk); return __br; }
        // SECURITY: writes the sector INTO userBuf - requires Writable.
        if (UserAccess.IsValidUserBufferForWrite(userBuf, SectorSize) == 0) { int __br = Capability.Fail(Capability.EFAULT); BlkUnlock(__blkLk); return __br; }
        long src = SectorFor(lba, 0);
        if (src == 0) { int __br = -1; BlkUnlock(__blkLk); return __br; }
        CopyToUser(src, userBuf, SectorSize);
        { int __br = 0; BlkUnlock(__blkLk); return __br; }
    }

    public static int Write(long lba, nint userBuf)
    {
        int __blkLk = BlkLock();

        if (ready == 0 || failed != 0 || lba < 0 || lba >= sectorCount) { int __br = -1; BlkUnlock(__blkLk); return __br; }
        if (UserAccess.IsValidUserBuffer(userBuf, SectorSize) == 0) { int __br = Capability.Fail(Capability.EFAULT); BlkUnlock(__blkLk); return __br; }
        int ts = TxFind(lba);
        if (ts >= 0)
        {
            CopyFromUser(userBuf, TxSlotAddr(ts), SectorSize);
            int __tr = 0; BlkUnlock(__blkLk); return __tr;
        }
        if (DropWindowOf(lba) != 0) { int __dr = -1; BlkUnlock(__blkLk); return __dr; }
        CopyFromUser(userBuf, rawBuf, SectorSize);
        int __wr = DiskWrite(lba, rawBuf) != 0 ? -1 : 0;
        BlkUnlock(__blkLk);
        return __wr;
    }

    public static int ReadKernel(long lba, nint kernBuf)
    {
        int __blkLk = BlkLock();

        if (ready == 0 || lba < 0 || lba >= sectorCount) { int __br = -1; BlkUnlock(__blkLk); return __br; }
        long src = SectorFor(lba, 0);
        if (src == 0) { int __br = -1; BlkUnlock(__blkLk); return __br; }
        CopySector(src, kernBuf);
        { int __br = 0; BlkUnlock(__blkLk); return __br; }
    }

    public static int WriteKernel(long lba, nint kernBuf)
    {
        int __blkLk = BlkLock();

        if (ready == 0 || failed != 0 || lba < 0 || lba >= sectorCount) { int __br = -1; BlkUnlock(__blkLk); return __br; }
        int ts = TxFind(lba);
        if (ts >= 0)
        {
            CopySector(kernBuf, TxSlotAddr(ts));
            int __tr = 0; BlkUnlock(__blkLk); return __tr;
        }
        if (DropWindowOf(lba) != 0) { int __dr = -1; BlkUnlock(__blkLk); return __dr; }
        int __wr = DiskWrite(lba, kernBuf) != 0 ? -1 : 0;
        BlkUnlock(__blkLk);
        return __wr;
    }

    public static void Poke(long lba, int offset, int b)
    {
        int __blkLk = BlkLock();
        PokeLocked(lba, offset, b);
        BlkUnlock(__blkLk);
    }

    // Caller must already be inside a BlkLock() section - see Peek16/Peek32/
    // Poke16/Poke32 below, which used to each acquire BlkLock() themselves
    // and then ALSO call the (also BlkLock()-wrapped) Peek/Poke per byte -
    // a nested cli/RestoreFlags pair whose inner RestoreFlags would
    // incorrectly re-enable interrupts before the outer section finishes.
    // These *Locked helpers are the actual byte-level work, callable from
    // inside an already-held critical section instead of re-entering one.
    // A Poke / ZeroSector found no sector to write into (its read failed,
    // the volume is read-only, the transaction full): the write is lost. In
    // a transaction that is now not the operation it claims - a fresh
    // cluster left unzeroed would show a deleted file's bytes, a cut's tail
    // its old ones - so its commit is discarded (TxCommitLocked: the
    // operation fails with EIO). With none open (nothing writes outside one
    // today) it is only counted. Poke has no result: its callers are the
    // many FAT/dirent writers.
    private static void NoteLost()
    {
        lostWrites = lostWrites + 1;
        if (txDepth > 0)
            txLost = 1;
    }

    /// <summary>Pokes / zeroed sectors lost since boot (NoteLost; `test fserr`).</summary>
    public static int LostWrites() { return lostWrites; }

    private static void PokeLocked(long lba, int offset, int b)
    {
        if (ready == 0 || lba < 0 || lba >= sectorCount) return;
        if (offset < 0 || offset >= SectorSize) return;
        long sec = SectorFor(lba, 1);
        if (sec == 0)
        {
            NoteLost();
            return;
        }
        long addr = sec + offset;
        long al = addr & -4L;
        int sh = (int)(addr & 3) * 8;
        int w = FsMem.ReadU32(al);
        w = (w & ~(255 << sh)) | ((b & 255) << sh);
        FsMem.WriteU32(al, w);
    }

    public static int Peek(long lba, int offset)
    {
        int __blkLk = BlkLock();
        int __br = PeekLocked(lba, offset);
        BlkUnlock(__blkLk);
        return __br;
    }

    /// <summary>n bytes of sector lba from offset (offset + n &lt;= 512) to
    /// local memory dst: one cache lookup for the run instead of one per
    /// byte (Peek) - bulk file reads. 0, or -1 on failure.</summary>
    public static int CopyOut(long lba, int offset, long dst, int n)
    {
        int __blkLk = BlkLock();
        int r = -1;
        if (ready != 0 && lba >= 0 && lba < sectorCount && offset >= 0 && n >= 0 && offset + n <= SectorSize)
        {
            long sec = SectorFor(lba, 0);
            if (sec != 0)
            {
                FsMem.Copy(dst, sec + offset, n);
                r = 0;
            }
        }
        BlkUnlock(__blkLk);
        return r;
    }

    /// <summary>n bytes of local memory src into sector lba from offset
    /// (offset + n &lt;= 512): one cache lookup for the run instead of one per
    /// byte (Poke) - bulk file writes. Same transaction / dirty semantics as
    /// Poke. 0, or -1 on failure.</summary>
    public static int CopyIn(long lba, int offset, long src, int n)
    {
        int __blkLk = BlkLock();
        int r = -1;
        if (ready != 0 && lba >= 0 && lba < sectorCount && offset >= 0 && n >= 0 && offset + n <= SectorSize)
        {
            long sec = SectorFor(lba, 1);
            if (sec != 0)
            {
                FsMem.Copy(sec + offset, src, n);
                r = 0;
            }
        }
        BlkUnlock(__blkLk);
        return r;
    }

    private static long zeroSector;

    /// <summary>Sector lba becomes all zeros (CopyIn of a zero sector).</summary>
    public static int ZeroSector(long lba)
    {
        if (zeroSector == 0)
        {
            zeroSector = FsMem.AllocFrame();
            if (zeroSector != 0)
                FsMem.ZeroPage(zeroSector);
        }
        int r = -1;
        if (zeroSector != 0)
            r = CopyIn(lba, 0, zeroSector, SectorSize);
        if (r != 0)
        {
            // its callers (a fresh cluster, a cut's tail) do not look: the
            // transaction does (NoteLost)
            int lk = BlkLock();
            NoteLost();
            BlkUnlock(lk);
        }
        return r;
    }

    private static int PeekLocked(long lba, int offset)
    {
        if (ready == 0 || lba < 0 || lba >= sectorCount) return 0;
        if (offset < 0 || offset >= SectorSize) return 0;
        long sec = SectorFor(lba, 0);
        if (sec == 0) return 0;
        long addr = sec + offset;
        long al = addr & -4L;
        int sh = (int)(addr & 3) * 8;
        return (FsMem.ReadU32(al) >> sh) & 255;
    }

    public static void Poke32(long lba, int offset, int value)
    {
        int __blkLk = BlkLock();

        // an aligned word (every FAT entry): one cache lookup, one store
        if ((offset & 3) == 0 && offset >= 0 && offset <= SectorSize - 4 && ready != 0 && lba >= 0 && lba < sectorCount)
        {
            long sec = SectorFor(lba, 1);
            if (sec != 0)
                FsMem.WriteU32(sec + offset, value);
            else
                NoteLost();
            BlkUnlock(__blkLk);
            return;
        }
        PokeLocked(lba, offset, value & 255);
        PokeLocked(lba, offset + 1, (value >> 8) & 255);
        PokeLocked(lba, offset + 2, (value >> 16) & 255);
        PokeLocked(lba, offset + 3, (value >> 24) & 255);

        BlkUnlock(__blkLk);
    }

    public static int Peek32(long lba, int offset)
    {
        int __blkLk = BlkLock();

        // an aligned word (every FAT entry): one cache lookup, one load
        if ((offset & 3) == 0 && offset >= 0 && offset <= SectorSize - 4 && ready != 0 && lba >= 0 && lba < sectorCount)
        {
            long sec = SectorFor(lba, 0);
            int v = 0;
            if (sec != 0)
                v = FsMem.ReadU32(sec + offset);
            BlkUnlock(__blkLk);
            return v;
        }

        {
            int __br = PeekLocked(lba, offset) | (PeekLocked(lba, offset + 1) << 8)
            | (PeekLocked(lba, offset + 2) << 16) | (PeekLocked(lba, offset + 3) << 24); BlkUnlock(__blkLk); return __br;
        }
    }

    public static void Poke16(long lba, int offset, int value)
    {
        int __blkLk = BlkLock();

        PokeLocked(lba, offset, value & 255);
        PokeLocked(lba, offset + 1, (value >> 8) & 255);

        BlkUnlock(__blkLk);
    }

    public static int Peek16(long lba, int offset)
    {
        int __blkLk = BlkLock();

        { int __br = PeekLocked(lba, offset) | (PeekLocked(lba, offset + 1) << 8); BlkUnlock(__blkLk); return __br; }
    }

    /// <summary>
    /// Simulated power loss (crash-consistency test): forget everything that
    /// only lived in RAM - the sector cache (dirty or not, NOT flushed) and
    /// any open transaction - as a reboot would. The disk keeps exactly what
    /// already reached it. FAT32.Remount() calls this, then mounts again
    /// (JournalAttach replays a committed-but-unapplied transaction).
    /// </summary>
    public static void DropVolatileState()
    {
        int lk = BlkLock();
        InvalidateAll();
        txCount = 0;
        txDepth = 0;
        txData = 0;
        txOverflow = 0;
        txLost = 0;
        jLba = 0;
        failed = 0;
        orphanClus = 0;
        orphanDirty = 0;
        BlkUnlock(lk);
    }

    // ---- Transaction API (see the journal comment at the top) ----

    public static void TxBegin()
    {
        int lk = BlkLock();
        txDepth = txDepth + 1;
        BlkUnlock(lk);
    }

    /// <summary>End one nesting level; the outermost level commits. Returns
    /// 0, or -1 when the transaction could not be committed (it was
    /// discarded before its commit point, so none of it is on disk).</summary>
    public static int TxEnd()
    {
        int lk = BlkLock();
        int r = 0;
        if (txDepth > 0)
        {
            txDepth = txDepth - 1;
            if (txDepth == 0)
                r = TxCommitLocked();
        }
        BlkUnlock(lk);
        return r;
    }

    /// <summary>Commit what is buffered so far and stay in the transaction.
    /// Callers use it only where the on-disk state is consistent on its own
    /// (at worst leaked clusters): between chunks of a long chain free, and
    /// after a free so a cluster freed here is never reallocated (and
    /// written in data mode) before the free is durable.
    /// A checkpoint sits in the middle of an operation: what follows it
    /// (the rest of a chain free, the next chunk of a write) depends on it
    /// being durable. One that fails - discarded (a data or journal write
    /// failed) or of unknown outcome - puts the volume in the failed state
    /// (read-only until it is mounted again): nothing after it is committed,
    /// and the operation's TxEnd fails too, so it cannot be reported done
    /// (FAT32.TxFinish: EIO). The on-disk state stays the last committed one;
    /// the mount (JournalAttach, the replay) settles it. Callers stop at a
    /// -1 as well (FAT32: FreeChain, the write paths, SetSize).</summary>
    public static int TxCheckpoint()
    {
        int lk = BlkLock();
        int r = 0;
        if (txDepth > 0)
        {
            r = TxCommitLocked();
            if (r != 0 && failed == 0)
                Fail("a transaction checkpoint could not be committed (an operation stopped half way)");
        }
        BlkUnlock(lk);
        return r;
    }

    /// <summary>1 when fewer than 16 slots are free. Every single FAT32 step
    /// (one cluster alloc/link/free, one directory entry run) touches fewer
    /// than 16 sectors, so checking this before each step means a
    /// transaction never overflows.</summary>
    public static int TxNearlyFull()
    {
        int limit = txLimit > 0 ? txLimit : TxMax;
        if (txCount > limit - 16) return 1;
        return 0;
    }

    /// <summary>Crash test (SYS_FAT_CRASH 9, FatOps.TX_LIMIT): a transaction
    /// commits as if it held only n slots - n of 20..TxMax, 0 = TxMax. A 2 MB
    /// write then commits in pieces as a ~16 MB one would, so a cut can land
    /// after an early commit (a prefix of the new content). Kept over a
    /// remount (the test sets it around a whole run).</summary>
    public static int SetTxLimit(int n)
    {
        if (n != 0 && (n < 20 || n > TxMax))
            return -1;
        txLimit = n;
        return 0;
    }

    /// <summary>Pokes between TxDataBegin/TxDataEnd are file content or the
    /// zeroing of a fresh cluster: written directly (ordered mode), flushed
    /// before the metadata transaction that references them commits.</summary>
    public static void TxDataBegin() { txData = txData + 1; }
    public static void TxDataEnd() { if (txData > 0) txData = txData - 1; }

    private static int TxCommitLocked()
    {
        int lost = txLost;
        txLost = 0;
        if (failed != 0)
        {
            // read-only until the remount: nothing of it is written
            txCount = 0;
            txOverflow = 0;
            return -1;
        }
        if (lost != 0)
        {
            // a Poke / ZeroSector of it was lost (NoteLost): committed, the
            // operation would be half done - a fresh cluster unzeroed, an
            // entry or FAT word not written
            txCount = 0;
            txOverflow = 0;
            Console.WriteLine("Block: a sector of the transaction could not be written to (its read failed) - transaction discarded");
            return -1;
        }
        // ordered mode: the file data first. Not written = not committed:
        // the transaction would reference clusters without their content
        if (FlushCache() != 0)
        {
            txCount = 0;
            txOverflow = 0;
            Console.WriteLine("Block: file data could not be written - transaction discarded");
            return -1;
        }
        if (txOverflow != 0)
        {
            txCount = 0;
            txOverflow = 0;
            Console.WriteLine("Block: journal transaction overflow - discarded");
            return -1;
        }
        if (txCount == 0 && jLba != 0 && orphanDirty != 0)
        {
            // nothing else changed, but the orphan record did: persist it.
            // This header replaces the last commit record, so that commit's
            // home sectors (written without a flush) are made durable first.
            if (BlockDev.Flush() != 0)
                return -1;                       // the old record still stands
            BuildHeader(0, 0);
            if (DiskWrite(jLba, hdrBuf) != 0 || BlockDev.Flush() != 0)
                return Fail("the journal header could not be written");
            orphanDirty = 0;
            return 0;
        }
        if (txCount == 0 || jLba == 0)
        {
            txCount = 0;
            return 0;
        }
        int n = txCount;
        // Flush 1 of 2: the file data (ordered mode: before the metadata
        // that references it) and the previous commit's home sectors (they
        // were not flushed - the journal they were replayable from is about
        // to be overwritten).
        int ok = BlockDev.Flush() == 0 ? 1 : 0;
        // the images: consecutive journal sectors - one command (they were a
        // frame's slots, 8, per command)
        int i = 0;
        if (ok != 0 && VecInit() == 0)
        {
            while (i < n)
            {
                FsMem.Copy(vecBuf + i * SectorSize, TxSlotAddr(i), SectorSize);
                i = i + 1;
            }
            if (BlockDev.WriteN(jLba + 1, n, vecBuf) != 0)
                ok = 0;
        }
        else
            ok = 0;
        if (ok == 0)
        {
            // before the commit record: the previous record is intact (flush
            // 1 failed, nothing overwritten) or its home sectors are durable
            // (flush 1 done) - the disk is consistent without this one
            txCount = 0;
            Console.WriteLine("Block: journal write failed - transaction discarded");
            return -1;
        }
        // The commit record right after the images, before one flush (2 of
        // 2): if the disk keeps the header but not every image, the checksum
        // (sequence + every image) rejects the record at mount - the
        // transaction did not happen, and nothing of it reached a home sector.
        jSeq = jSeq + 1;
        BuildHeader(1, n);
        if (DiskWrite(jLba, hdrBuf) != 0 || BlockDev.Flush() != 0)
        {
            // the record may or may not be on the disk: committed or not is
            // unknown until the next mount's replay decides it
            txCount = 0;
            return Fail("the commit record's write failed - committed or not is unknown");
        }
        orphanDirty = 0;   // the commit record carries the orphan
        // Committed. From here a crash is repaired by replay at next mount.
        if (CrashTestAfterCommit != 0)
        {
            Console.WriteLine("Block: CRASH TEST - halted after commit record, reboot to replay");
            FsHw.Cli();
            while (true)
            {
                FsHw.Hlt();
            }
        }
        // The home sectors, without a flush: until the next commit's first
        // flush (or Sync) the record stays committed, and a mount replays it
        // (idempotent - only the newest record is ever replayed).
        int homes = WriteHomes(n);
        // a window holding a home sector may have an old copy of it (loaded
        // while the sector lived in a slot): it gets the committed content.
        // (The whole cache was dropped after every commit - so every ~60 KB
        // written read the FAT and the directory again.)
        i = 0;
        while (i < n)
        {
            int hw = FindWin(txLba[i]);
            if (hw >= 0)
                CopySector(TxSlotAddr(i), winBuf[hw].Value + (txLba[i] - winLba[hw]) * SectorSize);
            i = i + 1;
        }
        txCount = 0;
        if (homes != 0)
        {
            // the record stays committed for the next mount's replay; this
            // boot changes nothing more (jLba = 0 used to let it go on
            // without the journal - metadata written straight to the disk)
            return Fail("journal apply failed - replay at next mount");
        }
        // No clean mark: the record stays committed until the next one
        // replaces it (replaying it again is harmless).
        return 0;
    }

    // ---- the failed state ----
    // A commit whose outcome is unknown, or whose home sectors could not be
    // written: the volume takes no change any more - no transaction, no
    // write to a cached sector, no raw write - until it is mounted again
    // (JournalAttach: the replay settles it). Reads go on.
    private static int failed;

    public static int IsFailed() { return failed; }

    /// <summary>The volume takes no change from now on, as after a failed
    /// commit, until it is mounted again (FAT32.AskFirst).</summary>
    public static void HoldReadOnly() { failed = 1; }

    private static int Fail(string why)
    {
        failed = 1;
        Console.Write("Block: ");
        Console.Write(why);
        Console.WriteLine(" - the volume is read-only until it is mounted again");
        return -1;
    }

    // The committed images to their home sectors (after the commit point -
    // the order among them does not matter): by disk address, adjacent ones
    // one range, the ranges as vectors (a request of up to 32 ranges; it was a
    // request per range). 0, or -1 when a write failed.
    private static int[] homeOrder;

    private static int WriteHomes(int n)
    {
        if (homeOrder == null)
            homeOrder = new int[TxMax];
        if (VecInit() != 0)
            return -1;
        int i = 0;
        while (i < n)
        {
            // insertion sort of the slots by home lba
            int at = i;
            while (at > 0 && txLba[homeOrder[at - 1]] > txLba[i])
            {
                homeOrder[at] = homeOrder[at - 1];
                at = at - 1;
            }
            homeOrder[at] = i;
            i = i + 1;
        }
        int r = 0;
        i = 0;
        while (i < n)
        {
            int run = 1;
            while (i + run < n && txLba[homeOrder[i + run]] == txLba[homeOrder[i]] + run)
                run = run + 1;
            if (VecRoom(run, 0) != 0)
                r = -1;
            VecBegin(txLba[homeOrder[i]]);
            int k = 0;
            while (k < run)
            {
                VecPut(TxSlotAddr(homeOrder[i + k]), 1);
                k = k + 1;
            }
            VecEnd();
            i = i + run;
        }
        if (VecSend() != 0)
            r = -1;
        return r;
    }

    // Header sector: magic, state (1 = committed), seq, count, checksum, lbas[].
    private static void BuildHeader(int state, int n)
    {
        int i = 0;
        while (i < SectorSize)
        {
            FsMem.WriteU32(hdrBuf + i, 0);
            i = i + 4;
        }
        FsMem.WriteU32(hdrBuf, JMagic);
        FsMem.WriteU32(hdrBuf + 4, state);
        FsMem.WriteU32(hdrBuf + 8, jSeq);
        FsMem.WriteU32(hdrBuf + 12, n);
        FsMem.WriteU32(hdrBuf + 16, TxChecksum(n));
        FsMem.WriteU32(hdrBuf + 496, OrphanMagic);
        FsMem.WriteU32(hdrBuf + 500, orphanClus);
        i = 0;
        while (i < n)
        {
            FsMem.WriteU32(hdrBuf + 20 + i * 4, (int)txLba[i]);   // 4 bytes, read back unsigned (JournalAttachLocked)
            i = i + 1;
        }
    }

    // Over seq, count, every home lba and every image dword in slots [0, n).
    private static int TxChecksum(int n)
    {
        int sum = jSeq * 31 + n;
        int s = 0;
        while (s < n)
        {
            sum = sum * 31 + (int)txLba[s];   // the on-disk 4 bytes
            long a = TxSlotAddr(s);
            int i = 0;
            while (i < SectorSize)
            {
                sum = sum * 31 + FsMem.ReadU32(a + i);
                i = i + 4;
            }
            s = s + 1;
        }
        return sum;
    }

    /// <summary>
    /// Enable the journal at [lba, lba + sectors) and replay a transaction a
    /// crash left committed but not fully applied. Must run at mount, before
    /// any metadata the journal may cover is trusted. Returns the number of
    /// sectors replayed (0 = journal was clean), or -1 if the journal cannot
    /// be used - the volume then runs unjournaled, exactly as before.
    /// </summary>
    public static int JournalAttach(long lba, int sectors)
    {
        int lk = BlkLock();
        int r = JournalAttachLocked(lba, sectors);
        BlkUnlock(lk);
        return r;
    }

    private static int JournalAttachLocked(long lba, int sectors)
    {
        jLba = 0;
        txCount = 0;
        failed = 0;                      // a mount: the replay below settles a failed commit
        if (useAta == 0 || hdrBuf == 0) return -1;
        if (sectors < JournalSectors || lba <= 0 || lba > sectorCount - JournalSectors) return -1;
        if (FlushCache() != 0) return -1;
        InvalidateAll(); // replay may rewrite any sector the mount already read
        if (DiskRead(lba, hdrBuf) != 0) return -1;
        int magic = FsMem.ReadU32(hdrBuf);
        int state = FsMem.ReadU32(hdrBuf + 4);
        int seq = FsMem.ReadU32(hdrBuf + 8);
        int n = FsMem.ReadU32(hdrBuf + 12);
        int sum = FsMem.ReadU32(hdrBuf + 16);
        orphanClus = 0;
        orphanDirty = 0;
        if (magic == JMagic && FsMem.ReadU32(hdrBuf + 496) == OrphanMagic)
            orphanClus = FsMem.ReadU32(hdrBuf + 500);
        int replayed = 0;
        if (magic == JMagic)
            jSeq = seq;
        if (magic == JMagic && state == 1 && n > 0 && n <= TxMax)
        {
            int valid = 1;
            int i = 0;
            while (i < n && valid != 0)
            {
                long home = (long)(uint)FsMem.ReadU32(hdrBuf + 20 + i * 4);   // unsigned: a volume up to 2^32 - 1 sectors
                if (home <= 0 || home >= sectorCount || (home >= lba && home < lba + JournalSectors))
                    valid = 0;
                txLba[i] = home;
                if (valid != 0 && DiskRead(lba + 1 + i, TxSlotAddr(i)) != 0)
                    return -1;
                i = i + 1;
            }
            if (valid != 0 && TxChecksum(n) == sum)
            {
                i = 0;
                while (i < n)
                {
                    if (DiskWrite(txLba[i], TxSlotAddr(i)) != 0) return -1;
                    i = i + 1;
                }
                if (BlockDev.Flush() != 0) return -1;
                replayed = n;
            }
            else
            {
                // Either a later commit had already started overwriting the
                // images of this (applied) transaction, or real corruption.
                // Replaying mismatched images would be worse than skipping.
                Console.WriteLine("Block: stale journal record ignored");
            }
        }
        jLba = lba;
        BuildHeader(0, 0);
        DiskWrite(lba, hdrBuf);
        BlockDev.Flush();
        return replayed;
    }

    // Src is the physical (cacheBuf-derived) side - long; dst is the
    // user virtual pointer - stays int.
    // Both helpers delegate to UserCopy (the one user-memory primitive);
    // Read()/Write() keep their own up-front EFAULT checks for errno order.
    private static void CopyToUser(long src, nint dst, int n)
    {
        UserCopy.CopyToUser(dst, src, n);
    }

    // Src is the user virtual pointer - stays int; dst is the
    // physical (cacheBuf-derived) side - long.
    private static void CopyFromUser(nint src, long dst, int n)
    {
        UserCopy.CopyFromUser(dst, src, n);
    }
}
