namespace M12.User;

/// <summary>
/// `test bigvol`: a FAT32 volume past 2^31 sectors (1 TiB) - up to
/// 2^32 - 1 (2 TiB), FAT32's own limit. Block (FAT32.ELF's cache and journal)
/// and FAT32 take a volume LBA as a long, BLOCK.ELF and the wire as 32 bits read
/// unsigned; before, the volume's LBAs were ints and BLOCK.ELF refused such a
/// partition (MaxVolumeSectors 2^31 - 1).
/// The harness's disk: `M12_BIGVOL=1` makes the /SATA disk (bigsata.img, sparse)
/// 1.25 TiB, one FAT32 partition over it (32 KiB clusters), with HIGH.BIN (two
/// clusters) and the directory HIGHDIR placed by the harness in the volume's last
/// clusters - past 2^31 sectors (m12vm.py make_big_vol_img). On another disk:
/// skipped (not in `test all`).
///   1. /SATA's disk is past 2^31 sectors, the volume is mounted (for writing).
///   2. HIGH.BIN read: the harness's pattern (its second cluster: also the one
///      an earlier run left).
///   3. its second cluster rewritten in place, HIGHDIR/NEW.TXT created (its
///      directory entry: a sector past 2^31, by the journal), written.
///   4. umount + mount (FAT32.ELF's cache dropped: read from the disk): both
///      read back; then HIGH.BIN back to the harness's pattern, NEW.TXT removed.
/// </summary>
public static partial class Test
{
    private const int BvLen = 65536;            // HIGH.BIN: 2 clusters of 32 KiB
    private const int BvHalf = 32768;
    private const int BvNewLen = 5000;

    private static int BvByte(int kind, int i)
    {
        if (kind == 0)
            return (i * 7 + (i >> 9)) & 255;        // the harness's (m12vm.py BIG_PATTERN)
        if (kind == 1)
            return (i * 13 + 91 + (i >> 9)) & 255;  // this test's
        return (i * 5 + 3) & 255;                   // NEW.TXT
    }

    // 1 iff [from, from + n) of buf is pattern kind at file offsets from..
    private static int BvIs(nint buf, int from, int n, int kind)
    {
        int i = 0;
        while (i < n)
        {
            if (PeekByte(buf + from + i) != BvByte(kind, from + i))
                return 0;
            i = i + 1;
        }
        return 1;
    }

    private static void BvFill(nint buf, int from, int n, int kind)
    {
        int i = 0;
        while (i < n)
        {
            PokeByte(buf + from + i, BvByte(kind, from + i));
            i = i + 1;
        }
    }

    private static int BvReadAll(nint path, nint buf, int len)
    {
        int fd = Sys.OpenPtr(path, 0);
        if (fd < 0)
            return -1;
        int got = 0;
        while (got < len)
        {
            int n = Sys.Read(fd, buf + got, len - got);
            if (n <= 0)
                break;
            got = got + n;
        }
        Sys.Close(fd);
        return got;
    }

    // the whole file written from buf at offset 0, no truncation: 1 iff all of it
    private static int BvWrite(nint path, nint buf, int len, int flags)
    {
        int fd = Sys.OpenPtr(path, flags);
        if (fd < 0)
            return 0;
        int w = Sys.FWrite(fd, buf, len);
        Sys.Close(fd);
        return w == len ? 1 : 0;
    }

    private static void RunBigVolTest()
    {
        if (Fsck.HaveAdmin("bigvol", M12.Abi.SyscallABI.SYS_FAT_CRASH, 36) == 0)
            return;
        int t = M12.Abi.SyscallABI.SVC_DISK << 16;          // /SATA's disk: AHCI, unit 0
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, t, 0) != 1)
        {
            TestVerdict.Skip("bigvol: no AHCI disk ready for /SATA");
            return;
        }
        long count = (long)(uint)Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, t | 1, 0)
            | ((long)Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, t | 4, 0) << 32);
        if (count <= 0x80000000L)
        {
            TestVerdict.Skip($"bigvol: /SATA's disk is {(int)(count / 2048)} MiB, not past 2^31 sectors (1 TiB) - the harness gives one with M12_BIGVOL=1");
            return;
        }
        if (VolTestable(1) == 0)
        {
            TestVerdict.Skip("bigvol: /SATA's disk is not a test disk (serial number m12test... / m12slow...)");
            return;
        }
        PxBegin();
        nint root = Sys.StrPtr("/SATA");
        nint high = Sys.StrPtr("/SATA/HIGH.BIN");
        nint hdir = Sys.StrPtr("/SATA/HIGHDIR");
        nint newf = Sys.StrPtr("/SATA/HIGHDIR/NEW.TXT");
        nint buf = Heap.Alloc(BvLen);
        nint rb = Heap.Alloc(BvLen);

        // 1. mounted (the first look), then for writing
        long t0 = Sys.Uptime();
        int mode = Sys.StatMode(root);
        while ((mode < 0 || (mode & 0x4000) == 0) && Sys.Uptime() - t0 < 30000)
        {
            Sys.Sleep(200);
            mode = Sys.StatMode(root);
        }
        if (mode < 0 || (mode & 0x4000) == 0)
        {
            TestVerdict.Fail("bigvol: /SATA ({0} MiB) not mounted in 30 s - its partition is past 2^31 sectors", (int)(count / 2048));
            return;
        }
        int m = Sys.Mount(root);
        PxEq(1, m >= 0 || VcErr(m, 17) != 0 ? 1 : 0, 1);       // mounted for writing (EEXIST: already)
        PxEq(2, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, (1 << 8) | 6, 0), 0);   // not read-only

        // 2. the harness's file in the last clusters
        PxEq(3, Sys.Stat(high), BvLen);
        PxEq(4, BvReadAll(high, rb, BvLen), BvLen);
        PxEq(5, BvIs(rb, 0, BvHalf, 0), 1);
        int earlier = BvIs(rb, BvHalf, BvHalf, 1);            // an earlier run's second cluster
        PxEq(6, earlier != 0 || BvIs(rb, BvHalf, BvHalf, 0) != 0 ? 1 : 0, 1);
        PxEq(7, (Sys.StatMode(hdir) & 0x4000) != 0 ? 1 : 0, 1);

        // 3. rewritten in place; a file in the high directory
        BvFill(buf, 0, BvHalf, 0);
        BvFill(buf, BvHalf, BvHalf, 1);
        PxEq(10, BvWrite(high, buf, BvLen, 2), 1);              // O_RDWR: the same clusters
        if (Sys.Stat(newf) >= 0)
            Sys.Unlink(newf);
        BvFill(buf, 0, BvNewLen, 2);
        PxEq(11, BvWrite(newf, buf, BvNewLen, VcRdwrCreat), 1);
        PxEq(12, Sys.Stat(newf), BvNewLen);

        // 4. from the disk: umount + mount drop FAT32.ELF's cache
        PxEq(20, Sys.Unmount(root), 0);
        PxEq(21, Sys.Mount(root) >= 0 ? 1 : 0, 1);
        PxEq(22, BvReadAll(high, rb, BvLen), BvLen);
        PxEq(23, BvIs(rb, 0, BvHalf, 0), 1);
        PxEq(24, BvIs(rb, BvHalf, BvHalf, 1), 1);
        PxEq(25, Sys.Stat(newf), BvNewLen);
        PxEq(26, BvReadAll(newf, rb, BvNewLen), BvNewLen);
        PxEq(27, BvIs(rb, 0, BvNewLen, 2), 1);

        // put back: the harness's pattern, NEW.TXT gone - read back after a mount again
        BvFill(buf, 0, BvLen, 0);
        PxEq(30, BvWrite(high, buf, BvLen, 2), 1);
        PxEq(31, Sys.Unlink(newf), 0);
        PxEq(32, Sys.Unmount(root), 0);
        PxEq(33, Sys.Mount(root) >= 0 ? 1 : 0, 1);
        PxEq(34, BvReadAll(high, rb, BvLen), BvLen);
        PxEq(35, BvIs(rb, 0, BvLen, 0), 1);
        PxEq(36, Sys.Stat(newf) < 0 ? 1 : 0, 1);

        if (pxBad != 0)
            TestVerdict.Fail("bigvol: {0} of {1} checks failed (first {2})", pxBad, pxChecks, pxFirst);
        else
            TestVerdict.Pass($"bigvol (a FAT32 volume of {(int)(count / 2097152)} GiB, past 2^31 sectors: a file and a directory in its last clusters read, rewritten in place, a file made in that directory; after umount + mount read back from the disk, then put back; an earlier run's data found: {earlier}; {pxChecks} checks)");
    }
}
