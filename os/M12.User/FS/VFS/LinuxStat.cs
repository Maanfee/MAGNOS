namespace M12.User;

/// <summary>
/// SYS_FSTAT_LINUX / SYS_STAT_LINUX: fstat / stat in the Linux x86-64
/// `struct stat` layout (144 bytes), for the kernel's LAL
/// (fstat, stat, lstat, newfstatat) - glibc's stdio decides buffering from
/// st_mode and st_blksize, opendir/ftw need S_IFDIR. Built here, in one
/// request, because a VFS request is one round trip: the kernel cannot
/// combine two of them for one syscall.
///   0 st_dev  8 st_ino  16 st_nlink  24 st_mode(u32)  28 st_uid  32 st_gid
///   40 st_rdev  48 st_size  56 st_blksize  64 st_blocks  72.. times (0)
/// No symlinks exist, so lstat is stat.
/// </summary>
public static partial class VFS
{
    private const int S_IFIFO = 0x1000, S_IFCHR = 0x2000;   // S_IFREG / S_IFDIR: VfsCore.cs
    private static nint linuxStat;           // 144-byte local buffer

    private static void Put64(nint p, long v)
    {
        FsMem.WriteU32(p, (int)v);
        FsMem.WriteU32(p + 4, (int)(v >> 32));
    }

    // the 144 bytes into the client's userBuf: 0 / -1 EFAULT
    private static int PutLinuxStat(long userBuf, int mode, long size, long ino, int nlink)
    {
        return PutLinuxStatT(userBuf, mode, size, ino, nlink, 0);
    }

    // mtime: seconds since 1970 (unsigned), reported as st_atime, st_mtime
    // and st_ctime (FAT keeps one write time; 0 = unknown)
    private static int PutLinuxStatT(long userBuf, int mode, long size, long ino, int nlink, int mtime)
    {
        if (linuxStat == 0)
            linuxStat = FsMem.AllocBytes(144);
        int i = 0;
        while (i < 144)
        {
            FsMem.WriteU32(linuxStat + i, 0);
            i = i + 4;
        }
        Put64(linuxStat + 8, ino);
        Put64(linuxStat + 16, nlink);
        FsMem.WriteU32(linuxStat + 24, mode);
        FsMem.WriteU32(linuxStat + 28, Capability.GetEuid(Process.GetCurrentId()));
        Put64(linuxStat + 48, size);
        Put64(linuxStat + 56, 4096);          // st_blksize: stdio's buffer size
        Put64(linuxStat + 64, (size + 511) / 512);
        long t = (long)(uint)mtime;
        Put64(linuxStat + 72, t);               // st_atime
        Put64(linuxStat + 88, t);               // st_mtime
        Put64(linuxStat + 104, t);              // st_ctime
        if (UserCopy.CopyToUser(userBuf, linuxStat, 144) != 0)
            return Capability.Fail(Capability.EFAULT);
        return 0;
    }

    // a Linux st_ino: one per (backend, key) - FAT cluster, RamFS inode
    private static long InoNumberOf(int backend, int key)
    {
        return ((long)(backend + 1) << 32) | (long)(uint)key;
    }

    public static int FstatLinux(int fd, long userBuf)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int be = OfdTable[ofd].ofdBackend;
        int mode = S_IFREG | 0x1A4;          // 0644
        long size = 0;
        int ino = OfdTable[ofd].ofdFile;
        if (be == BACKEND_TTY_S || be == BACKEND_TTY_M)
            mode = S_IFCHR | 0x190;           // 0620
        else if (be == BACKEND_DEV)
            mode = S_IFCHR | 0x1B6;           // 0666, size 0
        else if (be == BACKEND_SOCK)
            mode = 0xC000 | 0x1FF;            // S_IFSOCK 0777, size 0
        else if ((OfdTable[ofd].ofdFlags & O_DIRECTORY) != 0)
        {
            mode = S_IFDIR | 0x1ED;           // 0755
            size = 4096;
        }
        else
        {
            size = Fstat(fd);
            if (size < 0)
                return (int)size;
            if (be == BACKEND_PIPE_R || be == BACKEND_PIPE_W)
                mode = S_IFIFO | 0x180;       // 0600
        }
        // st_ino: (backend, key) for a file - the same number stat(path)
        // gives; the open file description otherwise (unique while open)
        long sino = ofd + 1;
        int mt = 0;
        int links = 1;
        if ((IsFatBe(be) != 0 || be == BACKEND_RAM) && ino >= 0 && ino < InodeCap)
        {
            if (InodeTable[ino].InoOrphan != 0)
                links = 0;                    // unlinked while open
            sino = InoNumberOf(InodeTable[ino].InoBackend, InodeTable[ino].InoKey);
            mt = InodeTable[ino].InoMtime;
        }
        return PutLinuxStatT(userBuf, mode, size, sino, links, mt);
    }

    /// <summary>SYS_CHDIR: 0 if path (absolute and normalized by the
    /// kernel) is a directory - / itself, a RamFS mount point or a FAT
    /// directory - else -1 + ENOENT / ENOTDIR. The kernel then makes it the
    /// caller's working directory.</summary>
    public static int ChdirCheck(nint pathPtr)
    {
        nint q = pathPtr;
        while (UserCopy.PathByte(q) == 47)
            q = q + 1;
        if (UserCopy.PathByte(q) == 0 || IsRamRoot(pathPtr) != 0)
            return 0;
        if (DevIsPath(pathPtr) != 0)
            return Capability.Fail(Capability.ENOTDIR);
        int mode = StatMode(pathPtr);
        if (mode < 0)
            return mode;
        if ((mode & S_IFDIR) == 0)
            return Capability.Fail(Capability.ENOTDIR);
        return 0;
    }

    /// <summary>stat(path) (lstat too: no symlinks): -1 + ENOENT for a path
    /// that does not exist.</summary>
    public static int StatLinux(nint pathPtr, long userBuf)
    {
        // / itself and a RamFS mount point (/TMP): directories that have no
        // directory entry of their own to look up
        nint q = pathPtr;
        while (UserCopy.PathByte(q) == 47)
            q = q + 1;
        if (UserCopy.PathByte(q) == 0)
        {
            long rootIno = InoNumberOf(BACKEND_FAT, 0);
            if (FatClient.IsReady() != 0 && FatClient.ResolveDir(pathPtr) == 0)
                rootIno = InoNumberOf(BACKEND_FAT, FatClient.GetLastCluster());
            return PutLinuxStat(userBuf, S_IFDIR | 0x1ED, 4096, rootIno, 2);
        }
        if (IsRamRoot(pathPtr) != 0)
            return PutLinuxStat(userBuf, S_IFDIR | 0x1ED, 4096, InoNumberOf(BACKEND_RAM, RAM_ROOT_KEY), 2);
        if (DevIsPath(pathPtr) != 0)
            return PutLinuxStat(userBuf, S_IFCHR | 0x1B6, 0, 0x7FFF0000, 1);
        int mode = StatMode(pathPtr);
        if (mode < 0)
            return mode;
        // the identity StatMode resolved - before Stat, which may resolve again
        long sino = InoNumberOf(lastInoBackend, lastInoKey);
        long size = 4096;
        if ((mode & S_IFDIR) == 0)
        {
            size = Stat(pathPtr);
            if (size < 0)
                return (int)size;
        }
        int nlink = 1;
        if ((mode & S_IFDIR) != 0)
            nlink = 2;
        // the time: FAT - the entry's (a lookup; the FAT server stamps it on
        // every write), RamFS - the inode's
        int mt = 0;
        if (IsFatBe(lastInoBackend) != 0)
        {
            if (FatClient.LookupAny(pathPtr) == 0)
                mt = FatClient.GetLastMtime();
        }
        else
        {
            int mi = FindInode(lastInoBackend, lastInoKey);
            if (mi >= 0)
                mt = InodeTable[mi].InoMtime;
        }
        return PutLinuxStatT(userBuf, mode, size, sino, nlink, mt);
    }
}
