namespace M12.User;

// FAT32.ELF: ops + VFS.ELF's client
// Protocol layer (docs/EN/UserLayout.md): the wire contract of one server -
// its RPC ops - and the client proxy everything else calls it through.
// Depends only on Servers/Common (RPC, the shims); never on a server.

/// <summary>FAT32.ELF's RPC ops (args in H_A..H_D, paths at PATH0/PATH1,
/// buffers in the data window).</summary>
public static class FatOps
{
    public const int NOP = 1;
    public const int LOOKUP = 2;
    public const int LOOKUP_ANY = 3;
    public const int RESOLVE_DIR = 4;
    public const int SET_TARGET = 5;      // A clus, B size lo, C size hi
    public const int SET_TARGET_DIR = 6;  // A lba, B off
    public const int READ_AT = 7;         // A off lo, B off hi, C len -> data
    public const int WRITE_AT = 8;        // data -> A off lo, B off hi, C len
    public const int READ_AT_KERNEL = 9;  // like READ_AT (exec images)
    public const int LIST_ROOT = 10;      // C maxLen -> data
    public const int LIST_DIR_CLUS = 11;  // A clus, C maxLen -> data
    public const int LIST_DIR = 12;       // path0, C maxLen -> data
    public const int READ_FILE = 13;      // path0, C maxLen -> data
    public const int WRITE_FILE = 14;     // path0, data, C len
    public const int TRUNCATE = 15;
    public const int CREATE = 16;
    public const int DELETE = 17;         // path0, A 1 = it is open: kept without a name (result 1) until ORPHAN_RELEASE
    public const int RENAME = 18;         // path0 -> path1, A 1 = a file it replaces is open: kept, as in DELETE
    public const int RMDIR = 19;
    public const int MKDIR = 20;
    public const int CLEAR_CORRUPT = 21;
    public const int VERIFY = 22;         // A print
    public const int FSCK_COUNT = 23;     // A kind
    public const int FSCK_INJECT = 24;    // A kind, B has path0, C has path1
    public const int FSCK_UNDO = 25;
    public const int REMOUNT = 26;
    public const int BLK_READ = 27;       // A lba -> data (512)
    public const int BLK_WRITE = 28;      // data (512) -> A lba
    public const int FAULT = 29;          // A: 1 crash / 2 hang at the next call
    public const int LOOKUP_FILE = 30;    // path0: a regular file only (a directory is not found)
    public const int SET_SIZE = 31;       // A size lo, B size hi: the target file grows (zeros) or is cut
    public const int SET_TIME = 32;       // A seconds since 1970 (-1 = now): the target's write time
    public const int STATFS = 33;         // -> data: total clusters, free clusters, cluster bytes
    public const int TX_BEGIN = 34;       // the WRITE_ATs up to TX_END are one journal transaction
    public const int TX_END = 35;         // its commit: 0, or EIO (discarded)
    public const int TX_LIMIT = 36;       // A slots (0 = Block.TxMax): crash test, Block.SetTxLimit
    public const int ERR_MARKS = 37;      // A 0: corruption marks so far, 1: read-failure marks (`test fserr`)
    public const int ORPHAN_AT = 38;      // A i: first cluster of the i-th kept file, 0 = no such (state words 9-11)
    public const int ORPHAN_RELEASE = 39; // A first cluster: the last fd of a kept file is closed
    public const int ORPHAN_COUNT = 40;   // kept files (tests)
    public const int ADOPT = 41;          // path0: a file with first cluster 0 (another system's empty file) gets one - its identity
    public const int TEST_ORPH_FAIL = 43; // A n, B forget: the n-th read of /M12ORPH fails (`test fserr` G, SYS_FAT_CRASH 25)
    public const int TEST_UNADOPT = 42;
    public const int TEST_CHANNEL = 45;   // RPCClient.ChannelRetryTest in FAT32.ELF (`test vfscontract`, SYS_FAT_CRASH 28)
    public const int DISK_DRIVER = 46;    // BLOCK.ELF's disk driver (its INFO state word 4, a service id), 0 = not known - VFS's DiskTestClient asks here: no channel of its own to BLOCK
    public const int BLOCK_TABLE = 47;    // BLOCK.ELF's partition table (its INFO state word 6: BlockDevice.TableKind | PartIndex << 8) - `test gpt`, SYS_FAT_CRASH 38
    public const int VOL_SERIAL = 48;     // A 0 / 1: the mounted volume's FAT serial, low / high 16 bits (FAT32.VolSerialHalf), -1 none - `test usbhub`, SYS_FAT_CRASH 39
    public const int WRITABLE = 49;       // a secondary volume mounted for writing (A 0: `mount`), or read-only as one without the journal (A 1: `test volfs`) - FAT32.SetWritable
    public const int TEST_FULL = 44;      // A 1: no free cluster; B 1: a stale read-failure mark (`test vfscontract`, SYS_FAT_CRASH 27)   // path0: an empty file loses its cluster (`test vfscontract`, SYS_FAT_CRASH 23)
}


/// <summary>
/// VFS.ELF's view of FAT32.ELF: the same static API the VFS called on the
/// in-process driver before the split (FAT32.Lookup, GetLastCluster, ...),
/// now one RPC per mutating/querying call. Getters (IsReady, GetLast*,
/// WasCorrupt) read the state words the server refreshes on every reply -
/// no call. Client buffers are copied by VFS through the kernel (UserCopy,
/// checked against the real client) to/from the channel's data window;
/// larger transfers go in DATA_MAX chunks.
/// A call lost to a crashed or hung server fails with EIO; the server is
/// restarted (RPCClient) and, before the next call, VFS reconnects and
/// drops its dentry cache - the new instance mounted the volume afresh
/// (journal replay included), exactly like the crash test's Remount.
/// </summary>
public static class FatClient
{
    public const int FSCK_KINDS = M12.Abi.SyscallABI.FSCK_KINDS;

    /// <summary>The volume changed under the caller (FAT32.ELF restarted or
    /// remounted): VFS drops its dentry cache - VFS.Initialize installs it.</summary>
    public static System.Action OnRemount;

    /// <summary>The volume is mounted again (a restarted FAT32.ELF answers,
    /// the crash test's remount is done): VFS says which nameless files are
    /// still open (VFS.ReconcileOrphans - VFS.Initialize installs it).</summary>
    public static System.Action OnMounted;

    private static void Remounted()
    {
        if (OnRemount != null)
            OnRemount();
    }

    private static void Mounted()
    {
        if (OnMounted != null)
            OnMounted();
    }
    // One channel per FAT volume: volume 0 is the root volume (SVC_FAT32),
    // volumes 1 / 2 the secondary ones (Volumes: the AHCI disks' at /SATA, the
    // NVMe disk's at /NVME). `ch` is the
    // current volume's: a call with a path picks the volume from the path's
    // mount (PathVol, VFS installs it), a call without one goes to the volume
    // the caller chose (Use) - VFS chooses volume 0 at every request's start.
    public const int VOLS = Volumes.Count;
    private static RPCClient[] chs;
    private static RPCClient ch;
    private static int cur;
    public static int Restarts;   // reconnects after a lost root server (SYS_FAT_CRASH 7)

    /// <summary>The volume of a path (VFS.FatVolOfPath): volume | prefix
    /// bytes to skip << 8 (the mount path, "SATA" of /SATA/A). A path under no
    /// FAT mount is volume 0 as it is - the root volume answers it, as before.</summary>
    public static System.Func<nint, int> PathVol;

    /// <summary>The volume calls go to; Use picks it.</summary>
    public static int Cur { get { return cur; } }

    public static int VolSvc(int vol)
    {
        if (vol < 0 || vol >= VOLS)
            return -1;
        return Volumes.FatSvc(vol);
    }

    /// <summary>Volume vol's channel, connected, and its server asked once
    /// (NOP: a secondary volume's server looks for its disk then): 1 if the volume
    /// is mounted there, 0 if not (no server, no disk, no FAT32 on it). Calls
    /// without a path go to vol afterwards (Use). No wait by time for a server
    /// not there (VFS waits for nobody it does not need).</summary>
    public static int Probe(int vol)
    {
        if (chs == null || vol <= 0 || vol >= VOLS)
            return 0;
        if (chs[vol] == null)
        {
            chs[vol] = new RPCClient(VolSvc(vol), DiskTimes.FsMs);
            chs[vol].NoStartWait = 1;
        }
        Use(vol);
        if (Do(FatOps.NOP, 0, 0, 0) < 0)
            return 0;
        return St(0) != 0 ? 1 : 0;
    }

    /// <summary>1: secondary volume vol is mounted read-only - it has no
    /// journal of Magnos's and `mount` was not asked for (FAT32.AskFirst).</summary>
    public static int IsReadOnly(int vol)
    {
        if (Connected(vol) == 0)
            return 0;
        int c = cur;
        Use(vol);
        int r = St(12);
        Use(c);
        return r;
    }

    /// <summary>Secondary volume vol for writing (asNew 1: read-only as at the
    /// first look, a test): 0, or -1 + errno.</summary>
    public static int SetWritable(int vol, int asNew)
    {
        if (Connected(vol) == 0)
            return Capability.Fail(Capability.ENODEV);
        int c = cur;
        Use(vol);
        int r = Do(FatOps.WRITABLE, asNew, 0, 0);
        Use(c);
        Remounted();                       // no name or entry kept from before
        return r;
    }

    public static void Connect()
    {
        chs = new RPCClient[VOLS];
        ch = new RPCClient(M12.Abi.SyscallABI.SVC_FAT32, DiskTimes.FsMs);
        chs[0] = ch;
        cur = 0;
        if (ch.Connect() == 0)
            ch.Call(FatOps.NOP);
    }

    /// <summary>1 if volume vol's channel is connected (it holds an shm attach).</summary>
    public static int Connected(int vol)
    {
        if (chs == null || vol < 0 || vol >= VOLS || chs[vol] == null)
            return 0;
        return chs[vol].Connected != 0 ? 1 : 0;
    }

    /// <summary>Calls without a path go to volume vol from now on (a volume
    /// with no channel: they fail EIO).</summary>
    public static void Use(int vol)
    {
        if (chs == null || vol < 0 || vol >= VOLS)
            return;
        cur = vol;
        ch = chs[vol];
    }

    // the volume of path (Use), and where its path within the volume starts:
    // the prefix bytes to skip after the leading '/'s, 0 = the path as it is
    private static int Route(nint path)
    {
        if (PathVol == null || path == 0)
            return 0;
        int v = PathVol(path);
        Use(v & 255);
        return v >> 8;
    }

    // the second path of a call routed by its first: its prefix only (a
    // path of another volume - the server is told nothing of it: 0 = as it is)
    private static int Route2(nint path)
    {
        if (PathVol == null || path == 0)
            return 0;
        int v = PathVol(path);
        if ((v & 255) != cur)
            return 0;
        return v >> 8;
    }

    // path into the channel's path slot, without the mount prefix of its
    // volume (skip > 0): /SATA/A/B -> /A/B, /SATA -> /
    private static void PutRouted(nint dst, nint path, int skip)
    {
        if (skip <= 0)
        {
            RPC.PutPath(dst, path);
            return;
        }
        nint p = path;
        while (UserCopy.PathByte(p) == 47)
            p = p + 1;
        p = p + skip;
        while (UserCopy.PathByte(p) == 47)
            p = p + 1;
        FsMem.WriteU8(dst, 47);
        RPC.PutPath(dst + 1, p);
    }

    private static int St(int word)
    {
        if (ch == null || ch.Base == 0)
            return 0;
        return ch.Get(RPC.STATE + word * 4);
    }

    private static int Up()
    {
        if (ch == null)
            return -1;
        if (ch.Connected != 0)
            return 0;
        if (ch.Connect() != 0)
            return -1;
        if (cur == 0)
            Restarts = Restarts + 1;
        Remounted();
        ch.Call(FatOps.NOP);
        Mounted();
        return 0;
    }

    // One call; the server's errno (or EIO for a lost call) becomes the
    // client's.
    private static int Do(int op, int a, int b, int c)
    {
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        ch.Set(RPC.H_A, a);
        ch.Set(RPC.H_B, b);
        ch.Set(RPC.H_C, c);
        int r = ch.Call(op);
        if (ch.Errno != 0)
            Capability.Fail(ch.Errno);
        return r;
    }

    private static int DoPath(int op, nint path, int a, int c)
    {
        int skip = Route(path);
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        PutRouted(ch.Base + RPC.PATH0, path, skip);
        return Do(op, a, 0, c);
    }

    public static int IsReady()
    {
        return St(0);
    }

    /// <summary>IsReady of path's volume - which calls without a path go to
    /// from now on (Use).</summary>
    public static int ReadyFor(nint path)
    {
        Route(path);
        return St(0);
    }

    public static int GetLastCluster()
    {
        return St(1);
    }

    /// <summary>The write time of the entry found last (seconds since
    /// 1970, unsigned; 0 = none recorded).</summary>
    public static int GetLastMtime()
    {
        return St(8);
    }

    public static long GetLastSize()
    {
        return (long)(uint)St(2) | ((long)St(3) << 32);
    }

    public static int GetLastDirLba()
    {
        return St(4);
    }

    public static int GetLastDirOff()
    {
        return St(5);
    }

    public static int WasCorrupt()
    {
        return St(6);
    }

    public static int OrphansFinished()
    {
        return St(7);
    }

    public static int Lookup(nint path)
    {
        return DoPath(FatOps.LOOKUP, path, 0, 0);
    }

    /// <summary>A regular file only - VFS.Open, so a directory reaches its own
    /// branch (Lookup is LookupAny: it matches directories too).</summary>
    public static int LookupFile(nint path)
    {
        return DoPath(FatOps.LOOKUP_FILE, path, 0, 0);
    }

    public static int LookupAny(nint path)
    {
        return DoPath(FatOps.LOOKUP_ANY, path, 0, 0);
    }

    public static int ResolveDir(nint path)
    {
        return DoPath(FatOps.RESOLVE_DIR, path, 0, 0);
    }

    public static int Create(nint path)
    {
        return DoPath(FatOps.CREATE, path, 0, 0);
    }

    /// <summary>keep 1 = the file is open: only its name goes, 1 = it is kept
    /// (KeptClus...) until ReleaseOrphan. Else 0, or -1 + errno.</summary>
    public static int Delete(nint path, int keep)
    {
        return DoPath(FatOps.DELETE, path, keep, 0);
    }

    // the kept file of the last Delete / Rename (result 1) or OrphanAt: its
    // first cluster, and where its directory entry is now
    public static int KeptClus() { return St(9); }
    public static int KeptLba() { return St(10); }
    public static int KeptOff() { return St(11); }

    /// <summary>The first cluster of kept file number i, 0 = no such, -1.</summary>
    public static int OrphanAt(int i) { return Do(FatOps.ORPHAN_AT, i, 0, 0); }
    /// <summary>The last fd of the kept file is closed. (The last lookup's
    /// state - GetLastCluster... - stays as it is.)</summary>
    public static int ReleaseOrphan(int clus) { return Do(FatOps.ORPHAN_RELEASE, clus, 0, 0); }
    public static int OrphanCount() { return Do(FatOps.ORPHAN_COUNT, 0, 0, 0); }
    /// <summary>The file at path gets a cluster if it has none (FAT32.Adopt):
    /// 0 (GetLastCluster = its identity), or -1 + errno.</summary>
    public static int Adopt(nint path) { return DoPath(FatOps.ADOPT, path, 0, 0); }
    public static int TestUnadopt(nint path) { return DoPath(FatOps.TEST_UNADOPT, path, 0, 0); }
    public static int TestOrphanFail(int n, int forget) { return Do(FatOps.TEST_ORPH_FAIL, n, forget, 0); }
    public static int TestFull(int full, int stale) { return Do(FatOps.TEST_FULL, full, stale, 0); }
    public static int TestChannel() { return Do(FatOps.TEST_CHANNEL, 0, 0, 0); }
    /// <summary>The disk driver BLOCK.ELF uses (its service id), asked through
    /// this channel and FAT32.ELF's own to BLOCK - VFS takes no shm attach
    /// for it. 0 or -1 = not known.</summary>
    public static int DiskDriver() { return Do(FatOps.DISK_DRIVER, 0, 0, 0); }
    /// <summary>BLOCK.ELF's partition table, asked the same way (FatOps.BLOCK_TABLE).</summary>
    public static int BlockTable() { return Do(FatOps.BLOCK_TABLE, 0, 0, 0); }
    /// <summary>The root volume's FAT serial, half 0 / 1 (FatOps.VOL_SERIAL).</summary>
    public static int VolSerial(int half) { return Do(FatOps.VOL_SERIAL, half, 0, 0); }

    public static int RmDir(nint path)
    {
        return DoPath(FatOps.RMDIR, path, 0, 0);
    }

    public static int MkDir(nint path)
    {
        return DoPath(FatOps.MKDIR, path, 0, 0);
    }

    public static int Truncate()
    {
        return Do(FatOps.TRUNCATE, 0, 0, 0);
    }

    public static void ClearCorrupt()
    {
        Do(FatOps.CLEAR_CORRUPT, 0, 0, 0);
    }

    public static int Verify(int print)
    {
        return Do(FatOps.VERIFY, print, 0, 0);
    }

    public static int FsckCount(int kind)
    {
        return Do(FatOps.FSCK_COUNT, kind, 0, 0);
    }

    public static int FsckUndo()
    {
        return Do(FatOps.FSCK_UNDO, 0, 0, 0);
    }

    public static int Fault(int mode)
    {
        return Do(FatOps.FAULT, mode, 0, 0);
    }

    /// <summary>`test all` (SYS_FAT_CRASH 6 with 1): the next call - the one
    /// that hangs - is given up HangDiv times sooner than FsMs.</summary>
    public static void GiveUpSooner()
    {
        if (ch != null)
            ch.NextMs = DiskTimes.FsMs / DiskTimes.HangDiv;
    }

    /// <summary>Crash test (SYS_FAT_CRASH 9): FAT32.ELF's transactions commit
    /// as if they held n slots (0 = all) - Block.SetTxLimit.</summary>
    public static int TxLimit(int n)
    {
        return Do(FatOps.TX_LIMIT, n, 0, 0);
    }

    /// <summary>`test fserr` (SYS_FAT_CRASH 14): how many times FAT32.ELF
    /// marked the volume corrupt (n 0) / an operation a read failure (n 1).</summary>
    public static int ErrMarks(int n)
    {
        return Do(FatOps.ERR_MARKS, n, 0, 0);
    }

    public static void SetTarget(int clus, long size)
    {
        Do(FatOps.SET_TARGET, clus, (int)size, (int)(size >> 32));
    }

    public static void SetTargetDir(int lba, int off) { Do(FatOps.SET_TARGET_DIR, lba, off, 0); }

    /// <summary>The target file (SetTarget/SetTargetDir) becomes size bytes
    /// long: grown with zeros or cut. 0 or -1 + errno.</summary>
    public static int SetSize(long size) { return Do(FatOps.SET_SIZE, (int)size, (int)(size >> 32), 0); }

    /// <summary>The target's write time: seconds since 1970, -1 = now.</summary>
    public static int SetTime(int secs) { return Do(FatOps.SET_TIME, secs, 0, 0); }

    /// <summary>The volume's clusters (total, free) and cluster size into
    /// out[0..2] (local memory). 0 or -1.</summary>
    public static int StatFs(nint outLocal)
    {
        int r = Do(FatOps.STATFS, 0, 0, 0);
        if (r != 0)
            return r;
        FsMem.Copy(outLocal, ch.Data(), 12);
        return 0;
    }

    /// <summary>keep 1 = a file it replaces is open, as in Delete. After it
    /// the last lookup's state is the renamed entry.</summary>
    public static int Rename(nint oldPath, nint newPath, int keep)
    {
        int skip1 = Route(newPath);
        int vol1 = cur;
        int skip0 = Route(oldPath);
        if (cur != vol1)
            return Capability.Fail(Capability.EINVAL);  // one volume's names only (VFS: EXDEV as EINVAL)
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        PutRouted(ch.Base + RPC.PATH0, oldPath, skip0);
        PutRouted(ch.Base + RPC.PATH1, newPath, skip1);
        return Do(FatOps.RENAME, keep, 0, 0);
    }

    public static int FsckInject(int kind, nint path, nint path2)
    {
        int skip = Route(path);
        int skip2 = Route2(path2);
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        int h0 = 0;
        int h1 = 0;
        if (path != 0)
        {
            PutRouted(ch.Base + RPC.PATH0, path, skip);
            h0 = 1;
        }
        if (path2 != 0)
        {
            PutRouted(ch.Base + RPC.PATH1, path2, skip2);
            h1 = 1;
        }
        return Do(FatOps.FSCK_INJECT, kind, h0, h1);
    }

    /// <summary>The crash test's "reboot": the power cut is the disk driver's,
    /// the dentry cache this process's, the volume FAT32.ELF's.</summary>
    public static int Remount()
    {
        DiskTestClient.DisarmPowerCut();
        Remounted();
        int r = Do(FatOps.REMOUNT, 0, 0, 0);
        if (r >= 0)
            Mounted();
        return r;
    }

    // Copy the data window's first n bytes to the client's userBuf.
    private static int Out(long userBuf, int n)
    {
        if (n <= 0)
            return 0;
        if (UserCopy.CopyToUser(userBuf, ch.Data(), n) != UserCopy.OK)
            return -1;
        return 0;
    }

    private static int Clamp(int n)
    {
        if (n > RPC.DATA_MAX)
            return RPC.DATA_MAX;
        return n;
    }

    /// <summary>An op whose result lands in the client's buffer (listings,
    /// whole-file reads): exactly the bytes the server wrote are copied.</summary>
    private static int Listing(int op, nint path, int a, long userBuf, int maxLen)
    {
        int skip = Route(path);
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        if (path != 0)
            PutRouted(ch.Base + RPC.PATH0, path, skip);
        int r = Do(op, a, 0, Clamp(maxLen));
        if (Out(userBuf, ch.Get(RPC.H_OUT)) != 0)
            return Capability.Fail(Capability.EFAULT);
        return r;
    }

    public static int ListRoot(long userBuf, int maxLen)
    {
        return Listing(FatOps.LIST_ROOT, 0, 0, userBuf, maxLen);
    }

    public static int ListDirCluster(int clus, long userBuf, int maxLen)
    {
        return Listing(FatOps.LIST_DIR_CLUS, 0, clus, userBuf, maxLen);
    }

    /// <summary>The listing of directory cluster clus kept here, in the
    /// channel's data window (ListedData), not copied to a client: bytes, or
    /// -1 (getdents64 parses it, VFS LinuxFile.cs).</summary>
    public static int ListDirClusterLocal(int clus, int maxLen)
    {
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        int r = Do(FatOps.LIST_DIR_CLUS, clus, 0, Clamp(maxLen));
        if (r < 0)
            return r;
        return ch.Get(RPC.H_OUT);
    }

    public static nint ListedData()
    {
        return ch.Data();
    }

    public static int ListDir(nint path, long userBuf, int maxLen)
    {
        return Listing(FatOps.LIST_DIR, path, 0, userBuf, maxLen);
    }

    public static int ReadFile(nint path, long userBuf, int maxLen)
    {
        return Listing(FatOps.READ_FILE, path, 0, userBuf, maxLen);
    }

    public static int WriteFile(nint path, long userBuf, int len)
    {
        int skip = Route(path);
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        if (len > RPC.DATA_MAX)
            return Capability.Fail(Capability.EINVAL);
        if (len > 0 && UserCopy.CopyFromUser(ch.Data(), userBuf, len) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        PutRouted(ch.Base + RPC.PATH0, path, skip);
        return Do(FatOps.WRITE_FILE, 0, 0, len);
    }

    /// <summary>Read at offset into the client's buffer, in chunks.</summary>
    public static int ReadAt(long offset, long userBuf, int len)
    {
        int done = 0;
        while (done < len)
        {
            int n = Clamp(len - done);
            long o = offset + done;
            int r = Do(FatOps.READ_AT, (int)o, (int)(o >> 32), n);
            if (r < 0)
            {
                if (done > 0)
                    return done;
                return r;
            }
            if (r > 0 && Out(userBuf + done, r) != 0)
                return Capability.Fail(Capability.EFAULT);
            done = done + r;
            if (r < n)
                break;
        }
        return done;
    }

    /// <summary>Write the client's buffer at offset, in chunks. A write of
    /// several chunks is ONE journal transaction (TX_BEGIN .. TX_END): each
    /// chunk was a commit of its own, with its four flushes.</summary>
    public static int WriteAt(long offset, long userBuf, int len)
    {
        if (len <= RPC.DATA_MAX)
            return WriteChunks(offset, userBuf, len);
        // the transaction first, or nothing is written (EROFS: the volume is
        // read-only after a failed commit; EIO: no server)
        int b = Do(FatOps.TX_BEGIN, 0, 0, 0);
        if (b != 0)
            return b < 0 ? b : Capability.Fail(Capability.EIO);
        int r = WriteChunks(offset, userBuf, len);
        // TX_END always: on any failure of it the write is not durable - EIO.
        // (A TX_END that never arrives - no server - is committed by the
        // server at the next operation, Fat32Server.Serve.)
        if (Do(FatOps.TX_END, 0, 0, 0) != 0)
            return Capability.Fail(Capability.EIO);
        return r;
    }

    private static int WriteChunks(long offset, long userBuf, int len)
    {
        int done = 0;
        while (done < len)
        {
            if (Up() != 0)
                return Capability.Fail(Capability.EIO);
            int n = Clamp(len - done);
            if (UserCopy.CopyFromUser(ch.Data(), userBuf + done, n) != UserCopy.OK)
            {
                if (done > 0)
                    return done;
                return Capability.Fail(Capability.EFAULT);
            }
            long o = offset + done;
            int r = Do(FatOps.WRITE_AT, (int)o, (int)(o >> 32), n);
            if (r < 0)
            {
                if (done > 0)
                    return done;
                return r;
            }
            done = done + r;
            if (r < n)
                break;
        }
        return done;
    }

    /// <summary>Write from this process's own memory (MAP_SHARED write-back).</summary>
    public static int WriteAtLocal(long offset, nint localBuf, int len)
    {
        int done = 0;
        while (done < len)
        {
            if (Up() != 0)
                return Capability.Fail(Capability.EIO);
            int n = Clamp(len - done);
            FsMem.Copy(ch.Data(), localBuf + done, n);
            long o = offset + done;
            int r = Do(FatOps.WRITE_AT, (int)o, (int)(o >> 32), n);
            if (r <= 0)
                break;
            done = done + r;
            if (r < n)
                break;
        }
        return done;
    }

    /// <summary>Read into this process's own memory (exec images).</summary>
    public static int ReadAtKernel(long offset, nint localBuf, int len)
    {
        int done = 0;
        while (done < len)
        {
            int n = Clamp(len - done);
            long o = offset + done;
            int r = Do(FatOps.READ_AT_KERNEL, (int)o, (int)(o >> 32), n);
            if (r <= 0)
                break;
            FsMem.Copy(localBuf + done, ch.Data(), r);
            done = done + r;
            if (r < n)
                break;
        }
        return done;
    }

    /// <summary>SYS_BLK_READ / SYS_BLK_WRITE (through FAT32.ELF's cache, so
    /// a raw access sees and invalidates exactly what the file system sees).</summary>
    public static int BlkRead(int lba, long userBuf)
    {
        int r = Do(FatOps.BLK_READ, lba, 0, 0);
        if (r != 0)
            return r;
        if (Out(userBuf, 512) != 0)
            return Capability.Fail(Capability.EFAULT);
        return 0;
    }

    public static int BlkWrite(int lba, long userBuf)
    {
        if (Up() != 0)
            return Capability.Fail(Capability.EIO);
        if (UserCopy.CopyFromUser(ch.Data(), userBuf, 512) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return Do(FatOps.BLK_WRITE, lba, 0, 0);
    }
}
