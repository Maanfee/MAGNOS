namespace M12.User;

/// <summary>
/// test crashfs - FAT32 crash consistency. For each operation (create,
/// write, rename, rename over an existing file, delete, truncate, and the
/// two that take a file's name while it is open - unlink and rename over it,
/// then the close that frees it):
///   1. a clean run counts W, the sector writes the operation makes;
///   2. for every N in 0..W-1: fresh fixture, power cut armed after N writes
///      (ATA drops every later write/flush), the operation runs, then the
///      volume is "rebooted" (FAT32.Remount: RAM state dropped, mounted from
///      disk, journal replayed) and must be recoverable:
///        * FAT32.Verify() finds nothing (lost clusters alone = recoverable
///          but reported: upper-case mark),
///        * no file without a name is left (/M12ORPH: FAT32Orphans.cs) - the
///          boot walk freed what the cut left there, and at least once it must
///          have had to;
///        * the operation is atomic - the file is in its OLD or NEW state
///          (write: or truncated to 0, the documented middle state),
///          content intact, never a mix, never corrupt.
/// A 2 MB write() through VFS (one client transaction over several chunks,
/// RunBig): cut points sampled over it and each of its last writes; it may
/// also leave a prefix of the new content (p). Run twice: as it is, and with
/// the transactions held to BigTxLimit slots (SYS_FAT_CRASH 9), so it commits
/// early between chunks as a ~16 MB write would - that run must reach p.
/// Marks per crash point: o old, n new, z write's size-0 middle state
/// (upper-case = plus leaked clusters), X invalid, M did not mount.
/// </summary>
public static class CrashFs
{
    private const int SizeA = 5000;   // old content: 'A' (several clusters)
    private const int SizeB = 7000;   // new content: 'B'
    private const int OpCreate = 0;
    private const int OpWrite = 1;
    private const int OpRename = 2;
    private const int OpDelete = 3;
    private const int OpTruncate = 4;
    private const int OpReplace = 5;   // rename CRA.TXT over an existing CRB.TXT
    private const int OpDeleteOpen = 6;   // delete CRA.TXT while open, then close it
    private const int OpReplaceOpen = 7;  // OpReplace with CRB.TXT open, then close it

    private static nint pa;   // CRA.TXT - the file every op works on
    private static nint pb;   // CRB.TXT - rename target
    private static nint pn;   // CRN.TXT - create target
    private static nint bufA;
    private static nint bufB;
    private static nint rbuf;
    private static int fails;
    private static int points;
    private static int leaks;
    private static int replays;

    public static void Run()
    {
        // op 1 = remount: refused before it touches the volume
        if (Fsck.HaveAdmin("crashfs", M12.Abi.SyscallABI.SYS_FAT_CRASH, 1) == 0)
            return;
        pa = Sys.StrPtr("CRA.TXT");
        pb = Sys.StrPtr("CRB.TXT");
        pn = Sys.StrPtr("CRN.TXT");
        bufA = Heap.Alloc(SizeA + 8);
        bufB = Heap.Alloc(SizeB + 8);
        rbuf = Heap.Alloc(8192);
        Fill(bufA, SizeA + 8, 0x41414141);
        Fill(bufB, SizeB + 8, 0x42424242);
        fails = 0;
        points = 0;
        leaks = 0;
        replays = 0;
        int orphansBefore = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 4, 0, 0);

        if (Sys.FatVerify(1, 0, 0) != 0)
        {
            TestVerdict.Fail();
            return;
        }

        RunOp(OpCreate, "create  ");
        RunOp(OpWrite, "write   ");
        RunOp(OpRename, "rename  ");
        RunOp(OpReplace, "replace ");
        RunOp(OpDelete, "delete  ");
        RunOp(OpTruncate, "truncate");
        int walked = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 22, 0, 0);
        RunOp(OpDeleteOpen, "delete of an open file  ");
        int walked2 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 22, 0, 0);
        RunOp(OpReplaceOpen, "replace of an open file ");
        int walked3 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 22, 0, 0);
        if (walked2 <= walked || walked3 <= walked2)
        {
            Console.WriteLine("  [no cut left a file without a name for the boot walk]");
            fails = fails + 1;
        }
        RunBig(0);
        RunBig(BigTxLimit);

        Cleanup();
        UsbNumbers();
        int final = Sys.FatVerify(1, 0, 0);
        Heap.Free(bufA);
        Heap.Free(bufB);
        Heap.Free(rbuf);
        if (fails == 0 && final == 0)
        {
            Console.Write(" crashfs (");
            Console.Write(points);
            Console.Write(" power-cut points over create/write/rename/replace/delete/truncate/delete and replace of an open file/a 2 MB write (plain and with early commits: prefixes seen too): all recovered atomic + fsck-clean; ");
            Console.Write(replays);
            Console.Write(" needed a journal replay, ");
            Console.Write(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 4, 0, 0) - orphansBefore);
            Console.Write(" an orphan-chain free at mount, ");
            Console.Write(walked3 - walked);
            Console.Write(" a nameless file freed at boot; ");
            Console.Write(leaks);
            Console.WriteLine(" leaked clusters only)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" crashfs: ");
            Console.Write(fails);
            Console.Write(" bad crash point(s) of ");
            Console.Write(points);
            Console.Write(", final fsck ");
            Console.Write(final);
            Console.WriteLine();
            TestVerdict.Fail();
        }
    }

    // What the USB disks' driver saw since boot (DrvOps.STATS through the disk
    // server: the driver's own counts, the same for every unit), also when the
    // test passes - QEMU's numbers to compare with (3 failed: the unit attentions
    // at the start, sense key 6 ASC 29). The volume is on a USB stick, and on a
    // real one crash points went wrong that never do on QEMU.
    private static void UsbNumbers()
    {
        if (UsbStat(0, 32) <= 0)
            return;
        Console.Write(" crashfs: the USB disks' driver: {0} SCSI commands, {1} failed, {2} timed out, {3} halts cleared, ",
            UsbStat(0, 20), UsbStat(0, 21), UsbStat(0, 24), UsbStat(0, 23));
        Console.Write("{0} resets, {1} late events; last sense key {2} ASC/ASCQ ",
            UsbStat(0, 22), UsbStat(0, 25), UsbStat(0, 26));
        Console.WriteLine(UsbStat(0, 27).ToString("X4"));
    }

    private static int UsbStat(int unit, int what)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 37, (M12.Abi.SyscallABI.SVC_USB_DISK << 16) | (unit << 8) | what, 0);
    }

    private static void RunOp(int op, string name)
    {
        Console.Write("  ");
        Console.Write(name);
        Console.Write(" W=");
        // clean run: count the writes, and a plain remount must give NEW
        Setup(op);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 0, 0x3FFFFFFF, 0);
        DoOp(op);
        int w = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 2, 0, 0);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 1, 0, 0);
        Console.Write(w);
        Console.Write(": ");
        int mark = Check(op);
        if (mark != 110)                  // 'n'
        {
            Console.Write("[clean run=");
            Console.Write((char)(mark));
            Console.Write("] ");
            fails = fails + 1;
        }
        int n = 0;
        while (n < w)
        {
            Setup(op);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 0, n, 0);
            DoOp(op);
            int lost = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 3, 0, 0);
            int rep = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 1, 0, 0);
            if (rep > 0)
                replays = replays + 1;
            if (rep < 0)
                mark = 77;                // M
            else
                mark = Check(op);
            if (lost == 0)
                mark = 88;                // the cut never happened: X
            if (mark == 88 || mark == 77)
                fails = fails + 1;
            Console.Write((char)(mark));
            points = points + 1;
            n = n + 1;
        }
        Console.WriteLine();
    }

    // ---- a large write: one 2 MB write() through VFS ----
    // VFS sends it to FAT32.ELF in chunks under one client transaction
    // (FatClient.WriteAt: TX_BEGIN, the WRITE_ATs, TX_END - each chunk's own
    // transaction nested in it; FAT32's WriteAtOp may commit early when the
    // transaction is nearly full). The operation: CRA.TXT (old: SizeA 'A')
    // opened with O_TRUNC, then the 2 MB. After a cut anywhere in it the
    // file is old, empty (the truncate committed), or a PREFIX of the new
    // content (an early commit) - never a mix, never stale bytes. Each point
    // writes its own letter, so a sector the metadata reached but the data
    // did not cannot pass for an earlier point's data.
    private const int BigSize = 2 * 1024 * 1024;
    private const int BigSamples = 20;    // cut points spread over the whole operation
    private const int BigTail = 24;       // + each of its last writes (the commit)
    private static byte[] big;
    private static byte[] bigIn;

    // RunBig's second run: FAT32.ELF's transactions commit as if they held
    // this many slots (SYS_FAT_CRASH 9, Block.SetTxLimit) - the 2 MB write
    // then commits between its chunks, as a ~16 MB one would with the full
    // transaction, so a cut can land after an early commit: mark p, a prefix
    // of the new content
    private const int BigTxLimit = 20;
    private static int prefixes;          // p / P marks of the last RunBig

    private static void RunBig(int txLimit)
    {
        big = new byte[BigSize];
        bigIn = new byte[65536];
        prefixes = 0;
        if (txLimit != 0)
        {
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 9, txLimit, 0) != 0)
            {
                Console.WriteLine("  write 2M (early commits): the transaction limit was refused");
                fails = fails + 1;
                return;
            }
            Console.Write("  write 2M, early commits W=");
        }
        else
            Console.Write("  write 2M W=");
        int letter = 0;
        Setup(OpWrite);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 0, 0x3FFFFFFF, 0);
        DoBig(letter);
        int w = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 2, 0, 0);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 1, 0, 0);
        Console.Write(w);
        Console.Write(": ");
        int mark = CheckBig(letter);
        if (mark != 110)                  // the clean run must give the whole new content
        {
            Console.Write("[clean run=");
            Console.Write((char)mark);
            Console.Write("] ");
            fails = fails + 1;
        }
        int k = 0;
        while (k < BigSamples + BigTail)
        {
            int n;
            if (k < BigSamples)
                n = (int)((long)w * k / BigSamples);
            else
                n = w - BigTail + (k - BigSamples);
            k = k + 1;
            if (n < 0 || n >= w)
                continue;
            letter = letter + 1;
            Setup(OpWrite);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 0, n, 0);
            DoBig(letter);
            int lost = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 3, 0, 0);
            int rep = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 1, 0, 0);
            if (rep > 0)
                replays = replays + 1;
            if (rep < 0)
                mark = 77;                // M
            else
                mark = CheckBig(letter);
            if (lost == 0)
                mark = 88;                // the cut never happened: X
            if (mark == 88 || mark == 77)
                fails = fails + 1;
            if (mark == 112 || mark == 80)
                prefixes = prefixes + 1;
            Console.Write((char)mark);
            points = points + 1;
        }
        if (txLimit != 0)
        {
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 9, 0, 0);   // the full transaction again
            // the run exists for this: a cut after an early commit, recovered
            // as a prefix - none seen means the case went untested
            if (prefixes == 0)
            {
                Console.Write(" [no prefix state reached]");
                fails = fails + 1;
            }
        }
        Console.WriteLine();
        big = null;
        bigIn = null;
    }

    // the letter of point `letter` (b, c, d ... - never A)
    private static int BigByte(int letter)
    {
        return 98 + letter % 24;
    }

    private static unsafe void DoBig(int letter)
    {
        int b = BigByte(letter);
        int i = 0;
        while (i < BigSize)
        {
            big[i] = (byte)b;
            i = i + 1;
        }
        int fd = Sys.OpenPtr(pa, 9);              // O_WRONLY | O_TRUNC
        if (fd < 0)
            return;
        fixed (byte* p = big)
        {
            Sys.FWrite(fd, (nint)p, BigSize);      // one call: the multi-chunk path
        }
        Sys.Close(fd);
    }

    /// <summary>After the "reboot": o old, z empty, p a prefix of the new
    /// content, n all of it (upper case: plus leaked clusters), X anything else.</summary>
    private static unsafe int CheckBig(int letter)
    {
        int problems = Sys.FatVerify(1, 0, 0);
        int lostOnly = 0;
        if (problems > 0 && problems == Sys.FatVerify(10 + Sys.FSCK_LOST, 0, 0))
            lostOnly = 1;
        if (problems != 0 && lostOnly == 0)
        {
            Sys.FatVerify(0, 0, 0);
            return 88;
        }
        int s = 0;
        if (FileState(pa, 65, SizeA) == 1)
            s = 111;                              // old
        else
        {
            int want = BigByte(letter);
            int fd = Sys.OpenPtr(pa, 0);
            if (fd < 0)
                return 88;
            long total = 0;
            int bad = 0;
            int r = 1;
            fixed (byte* q = bigIn)
            {
                while (r > 0 && bad == 0)
                {
                    r = Sys.Read(fd, (nint)q, 65536);
                    int i = 0;
                    while (i < r)
                    {
                        if (q[i] != want)
                            bad = 1;
                        i = i + 1;
                    }
                    if (r > 0)
                        total = total + r;
                }
            }
            Sys.Close(fd);
            if (bad != 0 || r < 0 || total > BigSize)
                return 88;
            if (total == 0)
                s = 122;                          // z: truncated, nothing written yet
            else if (total == BigSize)
                s = 110;                          // n
            else
                s = 112;                          // p: an early commit's prefix
        }
        if (lostOnly != 0)
        {
            leaks = leaks + 1;
            return s - 32;
        }
        return s;
    }

    private static void Setup(int op)
    {
        Cleanup();
        Sys.FatWriteFile(pa, bufA, SizeA);
        if (op == OpReplace || op == OpReplaceOpen)
            Sys.FatWriteFile(pb, bufB, SizeB);
    }

    private static void Cleanup()
    {
        Sys.FatDelete(pn);
        Sys.FatDelete(pb);
        Sys.FatDelete(pa);
    }

    private static void DoOp(int op)
    {
        if (op == OpCreate)
        {
            int fd = Sys.OpenPtr(pn, 5);          // O_WRONLY | O_CREAT
            if (fd >= 0)
                Sys.Close(fd);
        }
        else if (op == OpWrite)
            Sys.FatWriteFile(pa, bufB, SizeB);
        else if (op == OpRename || op == OpReplace)
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RENAME, pa, pb, 0);
        else if (op == OpDelete)
            Sys.FatDelete(pa);
        else if (op == OpDeleteOpen)
        {
            int fd = Sys.OpenPtr(pa, 0);
            Sys.FatDelete(pa);
            Sys.Close(fd);
        }
        else if (op == OpReplaceOpen)
        {
            int fd = Sys.OpenPtr(pb, 0);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RENAME, pa, pb, 0);
            Sys.Close(fd);
        }
        else
        {
            int fd = Sys.OpenPtr(pa, 9);          // O_WRONLY | O_TRUNC
            if (fd >= 0)
                Sys.Close(fd);
        }
    }

    /// <summary>After the "reboot": the mark for this crash point.</summary>
    private static int Check(int op)
    {
        int problems = Sys.FatVerify(1, 0, 0);
        int lostOnly = 0;
        if (problems > 0 && problems == Sys.FatVerify(10 + Sys.FSCK_LOST, 0, 0))
            lostOnly = 1;
        if (problems != 0 && lostOnly == 0)
        {
            Sys.FatVerify(0, 0, 0);               // print what is wrong
            return 88;
        }
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 21, 0, 0) != 0)
            return 88;                            // a file without a name, and nothing has it open
        int a = FileState(pa, 65, SizeA);         // 1 = intact old content, 0 = absent, -1 = other
        int s = 0;                                // 0 invalid, 'o', 'n', 'z'
        if (op == OpCreate)
        {
            int c = Sys.FatReadLen(pn, rbuf, 8192);
            if (a == 1 && c < 0) s = 111;
            if (a == 1 && c == 0) s = 110;
        }
        else if (op == OpWrite)
        {
            if (a == 1) s = 111;
            else if (FileState(pa, 66, SizeB) == 1) s = 110;
            else if (Sys.FatReadLen(pa, rbuf, 8192) == 0) s = 122;
        }
        else if (op == OpRename)
        {
            int b = FileState(pb, 65, SizeA);
            if (a == 1 && b == 0) s = 111;
            if (a == 0 && b == 1) s = 110;
        }
        else if (op == OpReplace || op == OpReplaceOpen)
        {
            // old: both files as they were; new: CRB.TXT holds CRA's content
            if (a == 1 && FileState(pb, 66, SizeB) == 1) s = 111;
            if (a == 0 && FileState(pb, 65, SizeA) == 1) s = 110;
        }
        else if (op == OpDelete || op == OpDeleteOpen)
        {
            if (a == 1) s = 111;
            if (a == 0) s = 110;
        }
        else
        {
            if (a == 1) s = 111;
            else if (Sys.FatReadLen(pa, rbuf, 8192) == 0) s = 110;
        }
        if (s == 0)
            return 88;
        if (lostOnly != 0)
        {
            leaks = leaks + 1;
            return s - 32;                        // upper case: recovered, clusters leaked
        }
        return s;
    }

    // 1 = exists with exactly `size` bytes of `ch`, 0 = absent, -1 = anything else
    private static int FileState(nint path, int ch, int size)
    {
        int r = Sys.FatReadLen(path, rbuf, 8192);
        if (r < 0)
            return 0;
        if (r != size)
            return -1;
        int i = 0;
        while (i < size)
        {
            if (((Sys.UserProbeRead(rbuf + (i & -4)) >> ((i & 3) * 8)) & 255) != ch)
                return -1;
            i = i + 1;
        }
        return 1;
    }

    private static void Fill(nint buf, int len, int word)
    {
        int i = 0;
        while (i < len)
        {
            Sys.UserProbeWrite(buf + i, word);
            i = i + 4;
        }
    }

}
