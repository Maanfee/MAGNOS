namespace M12.User;

/// <summary>
/// `test fserr` - FAT32 under disk requests that fail (an error, not a power
/// cut: the request returns -1, the ones after it succeed). The driver fails
/// the k-th read or write/flush from the arming on purpose (DiskFaults.ArmFailure in the disk driver,
/// SYS_FAT_CRASH 12; 13 = how many fired, how many are left).
///   A. A 2 MB write() through VFS with the transactions held to 20 slots
///      (SYS_FAT_CRASH 9: it commits early between chunks, through
///      Block.TxCheckpoint - the checkpoint whose failure FAT32's write path
///      must not ignore). The number of write requests R is counted, then for
///      sampled k of 1..R the k-th write fails. After the remount the volume
///      must be fsck-clean (leaked clusters allowed) and the file old, empty,
///      a prefix of the new content or all of it - and a write() that
///      reported n bytes must have left at least n of them.
///   B. 100 bytes written at offset 600 of a 64 KB file with a cold cache
///      (just mounted): the sector is read before the bytes go in
///      (Block.CopyIn of a partial sector). The k-th read fails, k = 1..20 -
///      among them that read. A write() that reports 100 must have written
///      them; one that fails must have changed nothing (the size, the other
///      bytes) - CopyIn's failure may not be ignored (an unchanged sector
///      stamped as written, a size past what was copied).
///   C. A 64 KB file in a subdirectory, its chain past a 6 MB filler, opened
///      and read with a cold cache; the k-th read fails, k = 1..8. The
///      lookup's own reads (directory, size-vs-chain FAT walk) come first: a
///      failed one must give EIO from a read-failure mark (or, retried by
///      VFS's LookupPath, the right bytes with that mark) - never ENOENT,
///      never "corrupt directory entry" (SYS_FAT_CRASH 14 counts both marks).
/// Marks: A o old, z empty, p prefix, n all (upper case: plus leaked
/// clusters), . the failure did not fire; B w written, e EIO (unchanged),
/// f open failed (its lookup read: EIO from a read-failure mark), . did not
/// fire; N an open that failed otherwise (ENOENT, or EIO from a corrupt mark),
/// C FAT32 marked the volume corrupt over a failed read (any k - e.g. the
/// size-vs-chain check of the lookup, SYS_FAT_CRASH 14); X / M / R wrong, did not mount, reported
/// more than it wrote.
/// </summary>
public static class FsErr
{
    private const int BigSize = 2 * 1024 * 1024;
    private const int SizeA = 5000;
    private const int TxLimit = 20;
    private const int Samples = 24;
    private const int Tail = 6;            // + the last few write requests
    private const int SmallSize = 65536;
    private const int SmallOff = 600;
    private const int SmallLen = 100;
    private const int Reads = 20;
    private const int Never = 0xFFFFFF;    // armed this far: counts, never fires

    private static nint pa;
    private static nint pb;
    private static int lookupEio;          // lookups whose read failed: EIO or retried right, a read-failure mark, never corrupt
    private static nint pc;
    private static nint pcDir;
    private static nint pFill;
    private const int FillSize = 6 * 1024 * 1024;   // > one FAT window (8 sectors = 1024 clusters of 4K)
    private const int ReadsC = 8;
    private static int fails;
    private static int points;
    private static int fired;
    private static byte[] big;
    private static byte[] inBuf;

    public static void Run()
    {
        // 12 arms a failure: CAP_SYS_ADMIN
        if (Fsck.HaveAdmin("fserr", M12.Abi.SyscallABI.SYS_FAT_CRASH, 12) == 0)
            return;
        pa = Sys.StrPtr("FEA.TXT");
        pb = Sys.StrPtr("FEB.TXT");
        pcDir = Sys.StrPtr("FED");
        pc = Sys.StrPtr("FED/FEC.TXT");
        pFill = Sys.StrPtr("FEP.TXT");
        fails = 0;
        lookupEio = 0;
        points = 0;
        fired = 0;
        big = new byte[BigSize];
        inBuf = new byte[SmallSize];
        if (Sys.FatVerify(1, 0, 0) != 0)
        {
            Console.WriteLine(" fserr: the volume was not clean to begin with");
            TestVerdict.Fail();
            return;
        }
        int before = Crash(13, 0);
        int eio = PartB();
        PartC();
        int sawP = PartA();
        int truncFails = PartD();
        int lostZero = PartE();
        int dirFired = PartF();
        int walkSaid = PartG();
        Disarm();
        Sys.FatDelete(pa);
        Sys.FatDelete(pb);
        CleanC();
        int final = Sys.FatVerify(1, 0, 0);
        int total = Crash(13, 0) - before;
        big = null;
        inBuf = null;
        if (fails == 0 && final == 0 && eio > 0 && lookupEio > 0 && truncFails > 0 && lostZero > 0 && dirFired > 0 && walkSaid > 0 && total >= points / 2)
        {
            Console.Write(" fserr (");
            Console.Write(points);
            Console.Write(" points, ");
            Console.Write(total);
            Console.Write(" disk requests failed on purpose: a 2 MB write with early commits under a failing write/flush (");
            Console.Write(sawP);
            Console.Write(" left a prefix), a partial-sector write under a failing read (");
            Console.Write(eio);
            Console.Write(" EIO, nothing changed; ");
            Console.Write(lookupEio);
            Console.Write(" lookups under a failing read: EIO or retried, never corrupt; ");
            Console.Write(truncFails);
            Console.Write(" open(O_TRUNC) failed with its truncate; ");
            Console.Write(lostZero);
            Console.Write(" lost zeroings failed their write; ");
            Console.Write(dirFired);
            Console.Write(" stats of a directory under a failing read, its type never guessed; ");
            Console.Write(walkSaid);
            Console.WriteLine(" walks of the files deleted while open stopped by a failing read and said so, none lost) - all fsck-clean, nothing reported that was not written)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" fserr: ");
            Console.Write(fails);
            Console.Write(" bad point(s) of ");
            Console.Write(points);
            Console.Write(", failures fired ");
            Console.Write(total);
            Console.Write(", EIO writes ");
            Console.Write(eio);
            Console.Write(", walks said ");
            Console.Write(walkSaid);
            Console.Write(", dir stats fired ");
            Console.Write(dirFired);
            Console.Write(", lost zeroings ");
            Console.Write(lostZero);
            Console.Write(", O_TRUNC opens failed ");
            Console.Write(truncFails);
            Console.Write(", lookup read failures ");
            Console.Write(lookupEio);
            Console.Write(", final fsck ");
            Console.Write(final);
            Console.WriteLine();
            TestVerdict.Fail();
        }
    }

    private static int Crash(int what, int n)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, what, n, 0);
    }

    private static void Disarm()
    {
        Crash(12, 0);                       // reads
        Crash(12, 1 << 24);                 // writes / flushes
    }

    // the "reboot": RAM state dropped, mounted from disk (journal replayed)
    private static int Remount()
    {
        return Crash(1, 0);
    }

    // ---- A: failing writes / flushes over a write with early commits ----

    private static int PartA()
    {
        if (Crash(9, TxLimit) != 0)
        {
            Console.WriteLine("  A: the transaction limit was refused");
            fails = fails + 1;
            return 0;
        }
        Console.Write("  A  write 2M, early commits, R=");
        int letter = 0;
        SetupA();
        Crash(12, (1 << 24) | Never);
        int ret = DoBig(letter);
        int r = Never - Crash(13, 1);
        Disarm();
        Remount();
        Console.Write(r);
        Console.Write(": ");
        int mark = CheckA(letter, ret);
        if (mark != 110 || ret != BigSize)
        {
            Console.Write("[clean run=");
            Console.Write((char)mark);
            // what it was: the write's result, fsck, the file as read back
            int lost = LostOnly();
            int st = ReadAll(pa, BigByte(letter));
            Console.Write(" write {0} fsck {1} read {2}/{3}", ret, lost, st, (int)readTotal);
            Console.Write("] ");
            fails = fails + 1;
        }
        int prefixes = 0;
        int k = 0;
        while (k < Samples + Tail)
        {
            int at;
            if (k < Samples)
                at = 1 + (int)((long)r * k / Samples);
            else
                at = r - Tail + 1 + (k - Samples);
            k = k + 1;
            if (at < 1 || at > r)
                continue;
            letter = letter + 1;
            SetupA();
            int f0 = Crash(13, 0);
            Crash(12, (1 << 24) | at);
            ret = DoBig(letter);
            int did = Crash(13, 0) - f0;
            Disarm();
            if (Remount() < 0)
                mark = 77;                  // M
            else
                mark = CheckA(letter, ret);
            if (mark == 88 || mark == 77 || mark == 82)
                fails = fails + 1;
            if (mark == 112 || mark == 80)
                prefixes = prefixes + 1;
            if (did == 0 && mark != 88 && mark != 77 && mark != 82)
                mark = 46;                  // '.': it never fired (fewer requests this run)
            else
                fired = fired + did;
            Console.Write((char)mark);
            points = points + 1;
        }
        Crash(9, 0);                        // the full transaction again
        Console.WriteLine();
        return prefixes;
    }

    private static unsafe void SetupA()
    {
        Sys.FatDelete(pa);
        int i = 0;
        while (i < SizeA)
        {
            big[i] = 65;
            i = i + 1;
        }
        fixed (byte* p = big)
        {
            Sys.FatWriteFile(pa, (nint)p, SizeA);
        }
    }

    private static int BigByte(int letter)
    {
        return 98 + letter % 24;            // b, c, d ... - never A
    }

    private static unsafe int DoBig(int letter)
    {
        int b = BigByte(letter);
        int i = 0;
        while (i < BigSize)
        {
            big[i] = (byte)b;
            i = i + 1;
        }
        int fd = Sys.OpenPtr(pa, 9);        // O_WRONLY | O_TRUNC
        if (fd < 0)
            return fd;
        int r;
        fixed (byte* p = big)
        {
            r = Sys.FWrite(fd, (nint)p, BigSize);
        }
        Sys.Close(fd);
        return r;
    }

    // fsck clean (or lost clusters only), then the file: o old, z empty,
    // p a prefix of the new content, n all of it; R a write() that reported
    // more bytes than are there; X anything else
    private static unsafe int CheckA(int letter, int ret)
    {
        int lostOnly = LostOnly();
        if (lostOnly < 0)
            return 88;
        int s;
        long total = 0;
        int st = ReadAll(pa, 65);
        total = readTotal;
        if (st == 1 && total == SizeA)
            s = 111;                        // old
        else
        {
            st = ReadAll(pa, BigByte(letter));
            total = readTotal;
            if (st != 1 || total > BigSize)
                return 88;
            if (total == 0)
                s = 122;
            else if (total == BigSize)
                s = 110;
            else
                s = 112;
            if (ret > 0 && total < ret)
                return 82;                  // R
        }
        if (s == 111 && ret > 0)
            return 82;
        if (lostOnly != 0)
            return s - 32;
        return s;
    }

    // ---- B: a failing read under a partial-sector write ----

    private static int PartB()
    {
        Console.Write("  B  100 bytes at 600 of 64K, read k=1..");
        Console.Write(Reads);
        Console.Write(": ");
        int eio = 0;
        int k = 1;
        while (k <= Reads)
        {
            SetupB();
            Remount();                       // the cache cold: the sector must be read
            int f0 = Crash(13, 0);
            int c0 = Crash(14, 0);           // FAT32's corruption marks
            int i0 = Crash(14, 1);           // its read-failure marks
            Crash(12, k);
            int ret = -1;
            int opened = 0;
            int openErr = 0;
            int fd = Sys.OpenPtr(pb, 1);     // O_WRONLY
            if (fd >= 0)
            {
                opened = 1;
                ret = SmallWrite(fd);
                Sys.Close(fd);
            }
            else
                openErr = Sys.Errno();
            int did = Crash(13, 0) - f0;
            int corrupted = Crash(14, 0) - c0;
            int ioMarked = Crash(14, 1) - i0;
            Disarm();
            int mark;
            if (Remount() < 0)
                mark = 77;
            else
                mark = CheckB(ret);
            if (mark == 101 && opened == 0)
            {
                // f: the open itself failed - the lookup's read (directory
                // sector, or the FAT sectors of the size-vs-chain check): EIO
                // from a read-failure mark, never ENOENT
                mark = 102;
                if (did > 0 && (openErr != M12.Abi.SyscallABI.EIO || ioMarked == 0))
                    mark = 78;               // N: the wrong error for a failed read
                else if (did > 0)
                    lookupEio = lookupEio + 1;
            }
            // a read that failed is never corruption: no "corrupt" mark (nor
            // its message) for any k
            if (corrupted != 0)
                mark = 67;                   // C
            if (mark == 88 || mark == 77 || mark == 82 || mark == 78 || mark == 67)
                fails = fails + 1;
            if (did == 0 && mark != 88 && mark != 77 && mark != 82 && mark != 78 && mark != 67)
                mark = 46;
            else
                fired = fired + did;
            if (mark == 101 || mark == 69)
                eio = eio + 1;               // the write itself saw the failure
            Console.Write((char)mark);
            points = points + 1;
            k = k + 1;
        }
        Console.WriteLine();
        return eio;
    }

    private static unsafe void SetupB()
    {
        Sys.FatDelete(pb);
        int i = 0;
        while (i < SmallSize)
        {
            inBuf[i] = 65;
            i = i + 1;
        }
        fixed (byte* p = inBuf)
        {
            int fd = Sys.OpenPtr(pb, 13);    // O_WRONLY | O_CREAT | O_TRUNC
            if (fd >= 0)
            {
                Sys.FWrite(fd, (nint)p, SmallSize);
                Sys.Close(fd);
            }
        }
    }

    private static unsafe int SmallWrite(int fd)
    {
        if (Sys.Lseek(fd, SmallOff, 0) != SmallOff)
            return -1;
        int i = 0;
        while (i < SmallLen)
        {
            inBuf[i] = 90;                   // 'Z'
            i = i + 1;
        }
        fixed (byte* p = inBuf)
        {
            return Sys.FWrite(fd, (nint)p, SmallLen);
        }
    }

    // w the 100 bytes there (the write reported 100), e unchanged (it
    // failed), upper case plus leaked clusters; R / X anything else
    private static unsafe int CheckB(int ret)
    {
        int lostOnly = LostOnly();
        if (lostOnly < 0)
            return 88;
        int fd = Sys.OpenPtr(pb, 0);
        if (fd < 0)
            return 88;
        int got = 0;
        fixed (byte* q = inBuf)
        {
            int r = 1;
            while (r > 0 && got < SmallSize)
            {
                r = Sys.Read(fd, (nint)q + got, SmallSize - got);
                if (r > 0)
                    got = got + r;
            }
            Sys.Close(fd);
            if (r < 0 || got != SmallSize)
                return 88;
            int zs = 0;
            int as_ = 0;
            int i = 0;
            while (i < SmallSize)
            {
                int c = q[i];
                if (i >= SmallOff && i < SmallOff + SmallLen)
                {
                    if (c == 90) zs = zs + 1;
                    else if (c == 65) as_ = as_ + 1;
                    else return 88;
                }
                else if (c != 65)
                    return 88;
                i = i + 1;
            }
            int s;
            if (ret == SmallLen && zs == SmallLen)
                s = 119;                     // w
            else if (ret < 0 && as_ == SmallLen)
                s = 101;                     // e
            else if (ret >= 0 && ret != SmallLen)
                return 88;                   // a short write of a 100-byte run: wrong
            else
                return 82;                   // reported one thing, did another
            if (lostOnly != 0)
                return s - 32;
            return s;
        }
    }

    // ---- C: a failing read under a lookup ----
    // B's file is looked up from the cache (the mount's JournalFind has read
    // its directory and FAT window), so no failure lands in its lookup. C's
    // file sits in a subdirectory, its chain past a 6 MB filler: after the
    // remount both its directory cluster and its FAT window are cold, so the
    // first reads of the open are the lookup's (the directory scan, the
    // size-vs-chain check). The k-th read fails, k = 1..ReadsC. Marks: r read
    // back right, f open failed with EIO and a read-failure mark, e the read
    // failed with EIO, N an open / read that failed otherwise (ENOENT, no
    // read-failure mark), C a corruption mark, X wrong bytes, . did not fire.

    private static unsafe void PartC()
    {
        Console.Write("  C  open+read FED/FEC.TXT (cold dir + FAT window), read k=1..");
        Console.Write(ReadsC);
        Console.Write(": ");
        CleanC();
        int ok = 1;
        if (Sys.MkDirPtr(pcDir) != 0)
            ok = 0;
        int i = 0;
        while (i < BigSize)
        {
            big[i] = 98;
            i = i + 1;
        }
        fixed (byte* p = big)
        {
            int fd = Sys.OpenPtr(pFill, 13);  // O_WRONLY | O_CREAT | O_TRUNC
            if (fd < 0)
                ok = 0;
            else
            {
                int done = 0;
                while (done < FillSize && ok != 0)
                {
                    if (Sys.FWrite(fd, (nint)p, BigSize) != BigSize)
                        ok = 0;
                    done = done + BigSize;
                }
                Sys.Close(fd);
            }
        }
        i = 0;
        while (i < SmallSize)
        {
            inBuf[i] = 65;
            i = i + 1;
        }
        fixed (byte* p = inBuf)
        {
            int fd = Sys.OpenPtr(pc, 13);
            if (fd < 0 || Sys.FWrite(fd, (nint)p, SmallSize) != SmallSize)
                ok = 0;
            if (fd >= 0)
                Sys.Close(fd);
        }
        if (ok == 0)
        {
            Console.WriteLine("setup failed");
            fails = fails + 1;
            return;
        }
        int k = 1;
        while (k <= ReadsC)
        {
            Remount();                       // cold cache
            int f0 = Crash(13, 0);
            int c0 = Crash(14, 0);
            int i0 = Crash(14, 1);
            Crash(12, k);
            int mark = ReadC();
            int did = Crash(13, 0) - f0;
            int corrupted = Crash(14, 0) - c0;
            int ioMarked = Crash(14, 1) - i0;
            Disarm();
            if ((mark == 102 || mark == 101) && ioMarked == 0)
                mark = 78;                   // EIO, but not from a read-failure mark
            // a lookup read that failed: EIO (f), or - VFS's LookupPath walks
            // the path before Open's own lookup and asks FAT32 again on a
            // failure (Lookup, LookupAny, ResolveDir) - read back right (r)
            // while FAT32 marked a read failure, not corruption
            if (did > 0 && ioMarked > 0 && (mark == 102 || mark == 114))
                lookupEio = lookupEio + 1;
            if (corrupted != 0)
                mark = 67;
            if (did == 0 && mark == 114)
                mark = 46;
            else if (did == 0 && mark != 67 && mark != 88)
                mark = 78;                   // failed with nothing failing
            if (mark == 78 || mark == 67 || mark == 88)
                fails = fails + 1;
            else
                fired = fired + did;
            Console.Write((char)mark);
            points = points + 1;
            k = k + 1;
        }
        Console.WriteLine();
        Remount();
    }

    // open + read the whole file: r right, f open EIO, e read EIO, N another
    // error, X wrong bytes
    private static unsafe int ReadC()
    {
        int fd = Sys.OpenPtr(pc, 0);
        if (fd < 0)
            return Sys.Errno() == M12.Abi.SyscallABI.EIO ? 102 : 78;
        int got = 0;
        int r = 1;
        fixed (byte* q = inBuf)
        {
            while (r > 0 && got < SmallSize)
            {
                r = Sys.Read(fd, (nint)q + got, SmallSize - got);
                if (r > 0)
                    got = got + r;
            }
            int err = r < 0 ? Sys.Errno() : 0;
            Sys.Close(fd);
            if (r < 0)
                return err == M12.Abi.SyscallABI.EIO ? 101 : 78;
            if (got != SmallSize)
                return 88;
            int i = 0;
            while (i < SmallSize)
            {
                if (q[i] != 65)
                    return 88;
                i = i + 1;
            }
        }
        return 114;
    }

    private static void CleanC()
    {
        Sys.FatDelete(pc);
        Sys.FatRmDir(pcDir);
        Sys.FatDelete(pFill);
    }

    // ---- D: open(O_TRUNC) under a failing write ----
    // FEA.TXT (SizeA 'A'); the k-th write / flush from the open on fails
    // (k = 1..Trunc), the open is O_WRONLY | O_TRUNC, nothing written. After
    // the remount: an open that succeeded must have emptied the file (it
    // promised size 0); one that failed may leave it old or empty (a commit
    // record whose write failed is of unknown outcome). Marks: t truncated,
    // f failed (old), F failed (empty), T the open succeeded but the file
    // kept its bytes (the truncate's failure ignored), X anything else.
    private const int Trunc = 6;

    private static int PartD()
    {
        Console.Write("  D  open(O_TRUNC) of FEA.TXT, write/flush k=1..");
        Console.Write(Trunc);
        Console.Write(": ");
        int failedOpens = 0;
        int k = 1;
        while (k <= Trunc)
        {
            SetupA();
            Remount();
            int f0 = Crash(13, 0);
            Crash(12, (1 << 24) | k);
            int fd = Sys.OpenPtr(pa, 9);     // O_WRONLY | O_TRUNC
            if (fd >= 0)
                Sys.Close(fd);
            int did = Crash(13, 0) - f0;
            Disarm();
            int mark;
            if (Remount() < 0)
                mark = 77;
            else
            {
                int lostOnly = LostOnly();
                int st = ReadAll(pa, 65);
                long size = readTotal;
                if (lostOnly < 0 || st != 1)
                    mark = 88;
                else if (fd >= 0)
                    mark = size == 0 ? 116 : (size == SizeA ? 84 : 88);
                else if (size == SizeA)
                    mark = 102;
                else if (size == 0)
                    mark = 70;
                else
                    mark = 88;
            }
            if (mark == 102 || mark == 70)
                failedOpens = failedOpens + 1;
            if (mark == 88 || mark == 77 || mark == 84)
                fails = fails + 1;
            if (did == 0 && mark == 116)
                mark = 46;
            else
                fired = fired + did;
            Console.Write((char)mark);
            points = points + 1;
            k = k + 1;
        }
        Console.WriteLine();
        return failedOpens;
    }

    // ---- E: a write past the end (fresh clusters zeroed) under a failing read ----
    // FEA.TXT = 100 bytes 'A'; cold cache; the k-th read fails (k = 1.. until a
    // write needed fewer reads than k: every read of it has failed once. Finding
    // a free cluster reads the FAT up to it, so how many there are grows with
    // what is on the disk; HoleK only bounds the loop);
    // then 10 bytes 'Z' at 8192 - the clusters for 4096.. are allocated and
    // zeroed in data mode (Block.ZeroSector) before the bytes go in. A
    // zeroing that found no sector (NoteLost, SYS_FAT_CRASH 14 n 2) must
    // fail the write: committed, the hole would show the cluster's old bytes.
    // After the remount: w written (100 'A', zeros, 10 'Z'), e failed and
    // unchanged; L the write succeeded though a zeroing was lost, X anything
    // else. Returns the points where a zeroing / poke was lost.
    private const int HoleK = 64;
    private const int HoleOff = 8192;
    private const int HoleLen = 10;

    private static unsafe int PartE()
    {
        Console.Write("  E  10 bytes at 8192 of a 100-byte file (fresh clusters zeroed), read k=1..: ");
        int lostPoints = 0;
        int k = 1;
        while (k <= HoleK)
        {
            Sys.FatDelete(pa);
            int i = 0;
            while (i < 100)
            {
                inBuf[i] = 65;
                i = i + 1;
            }
            fixed (byte* p = inBuf)
            {
                Sys.FatWriteFile(pa, (nint)p, 100);
            }
            Remount();
            int f0 = Crash(13, 0);
            int l0 = Crash(14, 2);
            Crash(12, k);
            int ret = -1;
            int fd = Sys.OpenPtr(pa, 1);     // O_WRONLY
            if (fd >= 0)
            {
                if (Sys.Lseek(fd, HoleOff, 0) == HoleOff)
                {
                    i = 0;
                    while (i < HoleLen)
                    {
                        inBuf[i] = 90;
                        i = i + 1;
                    }
                    fixed (byte* p = inBuf)
                    {
                        ret = Sys.FWrite(fd, (nint)p, HoleLen);
                    }
                }
                if (Sys.Close(fd) != 0 && ret > 0)
                    ret = -1;                 // (a close that failed: the write is not known done)
            }
            int did = Crash(13, 0) - f0;
            int lost = Crash(14, 2) - l0;
            Disarm();
            int mark;
            if (Remount() < 0)
                mark = 77;
            else
                mark = CheckE(ret);
            if (lost > 0)
            {
                lostPoints = lostPoints + 1;
                if (ret == HoleLen)
                    mark = 76;                // L
            }
            if (mark == 88 || mark == 77 || mark == 76)
                fails = fails + 1;
            if (did == 0 && mark == 119)
                mark = 46;
            else
                fired = fired + did;
            Console.Write((char)mark);
            points = points + 1;
            if (did == 0)
                break;                        // (the failure did not fire: no read is left)
            k = k + 1;
        }
        Console.WriteLine();
        return lostPoints;
    }

    private static unsafe int CheckE(int ret)
    {
        if (LostOnly() < 0)
            return 88;
        int fd = Sys.OpenPtr(pa, 0);
        if (fd < 0)
            return 88;
        int got = 0;
        int r = 1;
        fixed (byte* q = inBuf)
        {
            while (r > 0 && got < SmallSize)
            {
                r = Sys.Read(fd, (nint)q + got, SmallSize - got);
                if (r > 0)
                    got = got + r;
            }
            Sys.Close(fd);
            if (r < 0)
                return 88;
            if (got == 100)
            {
                int i = 0;
                while (i < 100)
                {
                    if (q[i] != 65)
                        return 88;
                    i = i + 1;
                }
                return ret < 0 ? 101 : 88;    // e: unchanged (a write that reported success must be there)
            }
            if (got != HoleOff + HoleLen || ret != HoleLen)
                return 88;
            int j = 0;
            while (j < got)
            {
                int want = j < 100 ? 65 : (j < HoleOff ? 0 : 90);
                if (q[j] != want)
                    return 88;
                j = j + 1;
            }
        }
        return 119;                           // w
    }

    // ---- F: stat of a directory under a failing read: its type is not guessed ----
    // FEG/FEF (a directory); cold cache, the k-th read fails (k = 1..DirK), a
    // stat; then, the failure off and nothing remounted (the dentry cache and
    // the inode metadata stay), a second stat must say S_IFDIR. A first stat
    // whose type probe (ResolveDir) failed used to cache the directory as a
    // regular file. Marks: d both right, e the first stat failed / was not
    // a directory and the second right, D the second said "not a
    // directory", X it failed. Returns the points whose failure fired.
    private const int DirK = 10;

    private static int PartF()
    {
        Console.Write("  F  stat of directory FEG/FEF, read k=1..");
        Console.Write(DirK);
        Console.Write(": ");
        nint pg = Sys.StrPtr("FEG");          // FEG/FEF: FEG's directory cluster is cold after a remount (the root's is read at mount)
        nint pf = Sys.StrPtr("FEG/FEF");
        Sys.FatRmDir(pf);
        Sys.FatRmDir(pg);
        if (Sys.MkDirPtr(pg) != 0 || Sys.MkDirPtr(pf) != 0)
        {
            Console.WriteLine("setup failed");
            fails = fails + 1;
            return 0;
        }
        int firedPoints = 0;
        int k = 1;
        while (k <= DirK)
        {
            Remount();                       // cold: no cached sector ...
            Crash(16, 0);                    // ... no dentry inode, no inode metadata (VFS.DropCaches)
            int f0 = Crash(13, 0);
            Crash(12, k);
            int m1 = Sys.StatMode(pf);
            int did = Crash(13, 0) - f0;
            Disarm();
            int m2 = Sys.StatMode(pf);
            int mark;
            if (m2 < 0)
                mark = 88;
            else if ((m2 & 0xF000) != 0x4000)
                mark = 68;                   // D: cached as something else
            else if (m1 >= 0 && (m1 & 0xF000) == 0x4000)
                mark = 100;                  // d
            else
                mark = 101;                  // e
            if (mark == 88 || mark == 68)
                fails = fails + 1;
            if (did == 0 && mark == 100)
                mark = 46;
            else
            {
                fired = fired + did;
                firedPoints = firedPoints + 1;
            }
            Console.Write((char)mark);
            points = points + 1;
            k = k + 1;
        }
        Console.WriteLine();
        Sys.FatRmDir(pf);
        Sys.FatRmDir(pg);
        Remount();
        return firedPoints;
    }

    // ---- G: a failing read in the walk of the files kept without a name ----
    // Two files deleted while open: one still open (the walk keeps it), one
    // whose release failed at its close (left on the disk, no fd: the walk
    // frees it). The k-th read step of their directory fails (SYS_FAT_CRASH
    // 25; with 1 << 16 it is found again first, as after a mount): the walk
    // must stop and say so (SYS_FAT_CRASH 24) - not end as if the list had,
    // free nothing it should keep - and the next walk finish the job.
    private const int WalkK = 4;

    private static int PartG()
    {
        Console.Write("  G  walk of the files deleted while open, read k=1..");
        Console.Write(WalkK);
        Console.Write(" (twice): ");
        nint ph = Sys.StrPtr("FEH.TXT");
        nint pr = Sys.StrPtr("FER.TXT");
        Sys.Unlink(ph);
        Sys.Unlink(pr);
        nint b = Heap.Alloc(SizeA);
        int i = 0;
        while (i < SizeA)
        {
            PokeB(b + i, 75);
            i = i + 1;
        }
        int fh = Sys.OpenPtr(ph, 14);
        int fr = Sys.OpenPtr(pr, 14);
        if (fh < 0 || fr < 0 || Sys.FWrite(fh, b, SizeA) != SizeA || Sys.FWrite(fr, b, SizeA) != SizeA
            || Sys.Unlink(ph) != 0 || Sys.Unlink(pr) != 0 || Crash(21, 0) != 2)
        {
            Console.WriteLine("setup failed");
            fails = fails + 1;
            return 0;
        }
        // FER's release at its close fails: it stays, with no fd
        Crash(25, 1);
        Sys.Close(fr);
        int left = Crash(21, 0);
        int said = 0;
        int round = 0;
        while (round < 2)
        {
            int k = 1;
            while (k <= WalkK)
            {
                int before = Crash(21, 0);       // FEH and FER
                int s0 = Crash(24, 0);
                Crash(25, k | (round << 16));
                int freed = Crash(26, 0);
                Crash(25, 0);
                int s1 = Crash(24, 0);
                int now = Crash(21, 0);
                int mark;
                if (s1 > s0)
                    mark = 119;              // w: a failure, said so (FER left for the next walk)
                else
                    mark = 102;              // f: FER freed (the failure came after, or not at all)
                // a walk that neither freed FER nor said why is the fault; FEH
                // (open) never goes; freed means gone from the disk
                if (before != 2 || (s1 == s0 && freed != 1) || (freed > 0 && now != 1) || (freed == 0 && now != 2)
                    || ReadAllFd(fh, b) != 1)
                {
                    mark = 88;
                    fails = fails + 1;
                }
                if (mark == 119)
                    said = said + 1;
                Console.Write((char)mark);
                points = points + 1;
                // FER back for the next point: delete-while-open again, release failed
                if (now == 1)
                {
                    fr = Sys.OpenPtr(pr, 14);
                    Sys.FWrite(fr, b, SizeA);
                    Sys.Unlink(pr);
                    Crash(25, 1);
                    Sys.Close(fr);
                    Crash(25, 0);
                }
                k = k + 1;
            }
            round = round + 1;
        }
        // the walk without a failure: FER freed, FEH kept; its close frees it
        Crash(26, 0);
        int keptOpen = Crash(21, 0);
        Sys.Close(fh);
        int after = Crash(21, 0);
        Console.Write(" (left at a failed release ");
        Console.Write(left);
        Console.Write(", then ");
        Console.Write(keptOpen);
        Console.Write(", after the close ");
        Console.Write(after);
        Console.WriteLine(")");
        if (left != 2 || keptOpen != 1 || after != 0 || Sys.FatVerify(1, 0, 0) != 0)
            fails = fails + 1;
        Heap.Free(b);
        return said;
    }

    private static int PeekB(nint addr)
    {
        return (Sys.UserProbeRead(addr & -4) >> (int)((addr & 3) * 8)) & 255;
    }

    private static void PokeB(nint addr, int val)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        int w = Sys.UserProbeRead(al);
        w = (w & ~(255 << sh)) | ((val & 255) << sh);
        Sys.UserProbeWrite(al, w);
    }

    // 1 = fd holds SizeA bytes of 'K' from its start
    private static int ReadAllFd(int fd, nint b)
    {
        if (Sys.Lseek(fd, 0, 0) != 0)
            return 0;
        nint rb = Heap.Alloc(SizeA + 16);
        int n = Sys.Read(fd, rb, SizeA + 16);
        int ok = n == SizeA ? 1 : 0;
        int i = 0;
        while (ok != 0 && i < SizeA)
        {
            if (PeekB(rb + i) != 75)
                ok = 0;
            i = i + 1;
        }
        Heap.Free(rb);
        return ok;
    }

    // ---- shared ----

    // 0 clean, 1 lost clusters only, -1 anything else (printed)
    private static int LostOnly()
    {
        int problems = Sys.FatVerify(1, 0, 0);
        if (problems == 0)
            return 0;
        if (problems > 0 && problems == Sys.FatVerify(10 + Sys.FSCK_LOST, 0, 0))
            return 1;
        Sys.FatVerify(0, 0, 0);
        return -1;
    }

    // reads the whole file at path: 1 = every byte is ch (total = its
    // size), 0 = something else, -1 = absent / unreadable
    private static long readTotal;

    private static unsafe int ReadAll(nint path, int ch)
    {
        long total = 0;
        int fd = Sys.OpenPtr(path, 0);
        if (fd < 0)
            return -1;
        int ok = 1;
        int r = 1;
        fixed (byte* q = inBuf)
        {
            while (r > 0)
            {
                r = Sys.Read(fd, (nint)q, SmallSize);
                int i = 0;
                while (i < r)
                {
                    if (q[i] != ch)
                        ok = 0;
                    i = i + 1;
                }
                if (r > 0)
                    total = total + r;
            }
        }
        Sys.Close(fd);
        readTotal = total;
        if (r < 0)
            return -1;
        return ok;
    }
}
