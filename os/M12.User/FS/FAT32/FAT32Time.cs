namespace M12.User;

/// <summary>
/// FAT32 file times: every create, write and truncate stamps the directory
/// entry's write date/time (bytes 22-25; a create also its creation time,
/// bytes 13-17, and the access date, bytes 18-19) from the kernel's wall
/// clock (PI_REALTIME, UTC). A lookup reports the entry's write time as
/// seconds since 1970 (GetLastMtime), which stat() returns - make decides
/// what to rebuild by it. FAT keeps 2-second resolution and dates
/// 1980..2107; a time outside that is clamped.
/// </summary>
public static partial class FAT32
{
    // the write time of the entry found last (seconds since 1970,
    // unsigned; 0 = none recorded)
    private static int lastMtime;

    // the write time of the entry at (dirLba, dirOff), seconds since 1970,
    // or 0 when the entry carries no date
    private static int EntryMtime(long dirLba, int dirOff)
    {
        int time = ClusPeek16(dirLba, dirOff + 22);
        int date = ClusPeek16(dirLba, dirOff + 24);
        if (date == 0)
            return 0;
        int y = 1980 + ((date >> 9) & 127);
        int m = (date >> 5) & 15;
        int d = date & 31;
        if (m < 1 || m > 12 || d < 1)
            return 0;
        long days = DaysFromCivil(y, m, d);
        long s = days * 86400 + ((time >> 11) & 31) * 3600 + ((time >> 5) & 63) * 60 + (time & 31) * 2;
        return (int)s;
    }

    // Stamps the entry at (dirLba, dirOff) - only while it is still the
    // entry of cluster clus (a stale target never stamps another file) -
    // with the time now; create != 0 also sets its creation time.
    private static void StampEntry(long dirLba, int dirOff, int clus, int create)
    {
        if (dirLba <= 0 || dirOff < 0 || dirOff > clusBytes - 32 || (dirOff & 31) != 0)
            return;
        int c0 = ClusPeek(dirLba, dirOff);
        if (c0 == 0 || c0 == 0xE5)
            return;
        int attr = ClusPeek(dirLba, dirOff + 11);
        if ((attr & 0x0F) == 0x0F || (attr & 0x08) != 0)
            return;
        int hi = ClusPeek16(dirLba, dirOff + 20);
        int lo = ClusPeek16(dirLba, dirOff + 26);
        if (((hi << 16) | lo) != clus)
            return;
        StampEntryAt(dirLba, dirOff, create, (long)(uint)InodeNow());
    }

    // StampEntry with an explicit time t (seconds since 1970); the entry is
    // already checked
    private static void StampEntryAt(long dirLba, int dirOff, int create, long now)
    {
        long days = now / 86400;
        int secs = (int)(now % 86400);
        CivilFromDays(days);
        int y = civilY;
        int m = civilM;
        int d = civilD;
        int date = 0;
        int time = 0;
        if (y >= 1980 && y <= 2107)
        {
            date = ((y - 1980) << 9) | (m << 5) | d;
            time = ((secs / 3600) << 11) | (((secs / 60) % 60) << 5) | ((secs % 60) / 2);
        }
        else if (y > 2107)
        {
            date = (127 << 9) | (12 << 5) | 31;
            time = (23 << 11) | (59 << 5) | 29;
        }
        else
            date = (1 << 5) | 1;                      // 1980-01-01 00:00
        ClusPoke16(dirLba, dirOff + 22, time);
        ClusPoke16(dirLba, dirOff + 24, date);
        ClusPoke16(dirLba, dirOff + 18, date);
        if (create != 0)
        {
            ClusPoke(dirLba, dirOff + 13, 0);
            ClusPoke16(dirLba, dirOff + 14, time);
            ClusPoke16(dirLba, dirOff + 16, date);
        }
        lastMtime = EntryMtime(dirLba, dirOff);
    }

    /// <summary>The target file's write time (utimensat): secs since 1970,
    /// -1 = now. 0, or -1 when the target is no file entry.</summary>
    public static int SetTime(int secs)
    {
        Block.TxBegin();
        int r = -1;
        if (TargetEntryOk() != 0)
        {
            long t = (long)(uint)secs;
            if (secs == -1)
                t = (long)(uint)InodeNow();
            StampEntryAt(targetDirLba, targetDirOff, 0, t);
            r = 0;
        }
        return TxFinish(r);
    }

    // the target's directory entry still is the entry of targetClus
    private static int TargetEntryOk()
    {
        if (targetDirLba <= 0 || targetDirOff < 0 || targetDirOff > clusBytes - 32 || (targetDirOff & 31) != 0)
            return 0;
        int c0 = ClusPeek(targetDirLba, targetDirOff);
        if (c0 == 0 || c0 == 0xE5)
            return 0;
        int hi = ClusPeek16(targetDirLba, targetDirOff + 20);
        int lo = ClusPeek16(targetDirLba, targetDirOff + 26);
        if (((hi << 16) | lo) != targetClus)
            return 0;
        return 1;
    }

    /// <summary>The target file (SetTarget/SetTargetDir) becomes newSize
    /// bytes long (truncate, ftruncate): grown, the new bytes read as zeros
    /// (clusters are zeroed when allocated, a cut zeroes its kept tail); cut,
    /// the clusters past the end are freed as truncate frees them (orphan
    /// record first: a crash before the free completes is finished at
    /// mount). 0 or -1 + errno.</summary>
    public static int SetSize(long newSize)
    {
        Block.TxBegin();
        return TxFinish(SetSizeOp(newSize));
    }

    private static int SetSizeOp(long newSize)
    {
        ClearCorrupt();                      // this operation's marks only (NoClusterError)
        int start = targetClus;
        if (ready == 0 || start < 2 || TargetEntryOk() == 0)
            return Capability.Fail(Capability.EINVAL);
        if (IsJournalClus(start) != 0)
            return Capability.Fail(Capability.EPERM);
        if (newSize < 0)
            return Capability.Fail(Capability.EINVAL);
        if (newSize > MaxFileSize)
            return Capability.Fail(Capability.EFBIG);
        long old = targetSize;
        if (newSize > old)
        {
            long pos = (old / clusBytes) * clusBytes;
            while (pos < newSize)
            {
                // a failed checkpoint (the volume read-only now: Block.
                // TxCheckpoint) ends the grow - the size stays the old one
                if (Block.TxNearlyFull() != 0 && Block.TxCheckpoint() != 0)
                    return Capability.Fail(Capability.EIO);
                if (EnsureClusterAt(start, pos) < 0)
                    return NoClusterError();
                pos = pos + clusBytes;
            }
        }
        else if (newSize < old)
        {
            long keep = (newSize + clusBytes - 1) / clusBytes;
            if (keep < 1)
                keep = 1;
            int last = EnsureClusterAt(start, (keep - 1) * clusBytes);
            if (last < 0)
                return Capability.Fail(Capability.EIO);
            // the tail's link first: one that cannot be read (FatReadFail)
            // stops the cut before anything changed (the zeroing below is
            // not journaled - zeroed bytes of a file left at its old size)
            int rest = ReadFatEntry(last);
            if (rest == FatReadFail)
            {
                MarkIoError();
                return Capability.Fail(Capability.EIO);
            }
            // the kept cluster's bytes past the new end read as zeros later
            int from = (int)(newSize - (keep - 1) * clusBytes);
            long lba = ClusterToLba(last);
            Block.TxDataBegin();
            while (from < clusBytes && (from & 511) != 0)
            {
                ClusPoke(lba, from, 0);
                from = from + 1;
            }
            while (from < clusBytes)
            {
                Block.ZeroSector(lba + from / 512);
                from = from + 512;
            }
            Block.TxDataEnd();
            if (rest >= 2 && rest < maxDataClus + 2)
            {
                WriteFatEntry(last, 0x0FFFFFFF);
                UpdateDirSize(targetDirLba, targetDirOff, start, newSize);
                StampEntry(targetDirLba, targetDirOff, start, 0);
                Block.SetOrphan(rest);
                // the cut (size, end of chain, orphan record) is durable
                // before the free; a checkpoint that fails leaves the file
                // as it was (the volume read-only now), a free that fails
                // after it leaves the file cut (the mount finishes the
                // orphan) - either way SetSize reports EIO
                if (Block.TxCheckpoint() != 0)
                    return Capability.Fail(Capability.EIO);
                targetSize = newSize;
                lastSize = newSize;
                if (FreeChain(rest) != 0)
                    return Capability.Fail(Capability.EIO);
                return 0;
            }
        }
        targetSize = newSize;
        lastSize = newSize;
        UpdateDirSize(targetDirLba, targetDirOff, start, newSize);
        StampEntry(targetDirLba, targetDirOff, start, 0);
        return 0;
    }

    /// <summary>statfs: the data clusters (total, free) and the cluster
    /// size, three ints at out (the RPC data window).</summary>
    public static int StatFs(nint outLocal)
    {
        if (ready == 0)
            return Capability.Fail(Capability.EIO);
        int free = 0;
        int c = 2;
        int e0 = Block.ReadFailures();
        while (c < maxDataClus + 2)
        {
            if (ReadFatEntry(c) == 0)
                free = free + 1;
            c = c + 1;
        }
        if (Block.ReadFailures() != e0)
            return Capability.Fail(Capability.EIO);   // a count with unread entries in it
        FsMem.WriteU32(outLocal, maxDataClus);
        FsMem.WriteU32(outLocal + 4, free);
        FsMem.WriteU32(outLocal + 8, clusBytes);
        return 0;
    }

    // the wall clock from the kernel (PI_REALTIME), seconds since 1970
    private static int InodeNow()
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_REALTIME, 0, 0);
    }

    // days since 1970-01-01 of a civil date (proleptic Gregorian)
    private static long DaysFromCivil(int y, int m, int d)
    {
        if (m <= 2)
            y = y - 1;
        int era = y / 400;
        int yoe = y - era * 400;
        int mp = m + 9;
        if (m > 2)
            mp = m - 3;
        int doy = (153 * mp + 2) / 5 + d - 1;
        int doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return (long)era * 146097 + doe - 719468;
    }

    private static int civilY;
    private static int civilM;
    private static int civilD;

    // the civil date of days since 1970-01-01 (days >= 0) into civilY/M/D
    private static void CivilFromDays(long days)
    {
        long z = days + 719468;
        long era = z / 146097;
        long doe = z - era * 146097;
        long yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        long doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        long mp = (5 * doy + 2) / 153;
        civilD = (int)(doy - (153 * mp + 2) / 5 + 1);
        if (mp < 10)
            civilM = (int)(mp + 3);
        else
            civilM = (int)(mp - 9);
        civilY = (int)(yoe + era * 400);
        if (civilM <= 2)
            civilY = civilY + 1;
    }
}
