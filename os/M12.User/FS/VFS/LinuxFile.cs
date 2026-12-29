namespace M12.User;

/// <summary>
/// What the LAL (glibc) needs from the fd layer beyond the
/// native calls: FD_CLOEXEC, O_EXCL, fcntl and getdents64.
///
/// FD_CLOEXEC is a property of one fd slot (not of the open file
/// description - a dup does not inherit it): FdRow.Cloexec, beside its
/// Ofd (FileDescriptorTable.cs). Every write of a slot goes through FdSet, which clears it;
/// fork copies it (FdFlagsCopy). The fds are closed when the kernel reports
/// a committed execve (VK_EXECED, CloseOnExec) - a failed exec keeps them.
/// </summary>
public static partial class VFS
{
    private const int DT_DIR = 4, DT_REG = 8;
    private const int DENT_MAX = 8192;          // getdents64: bytes built per call

    private static nint dentBuf;

    // slot (FdSlotIndex) now refers to ofd (-1: closed); FD_CLOEXEC cleared.
    // An open grows the row (callers made room first - AllocLocalFdFrom,
    // Dup2 - so a failure here is counted in fdRowFailures, never expected).
    private static void FdSet(int slot, int ofd)
    {
        int owner = slot >> FD_SHIFT;
        int f = slot & (FD_LIMIT - 1);
        FdRow r = fdRows[owner];
        if (ofd < 0)
        {
            if (r != null && f < r.Ofd.Length)
            {
                r.Ofd[f] = -1;
                r.Cloexec[f] = 0;
            }
            return;
        }
        r = FdRowFor(owner, f);
        if (r == null)
            return;
        r.Ofd[f] = ofd;
        r.Cloexec[f] = 0;
    }

    private static int CloexecAt(int slot)
    {
        FdRow r = fdRows[slot >> FD_SHIFT];
        int f = slot & (FD_LIMIT - 1);
        if (r == null || f >= r.Cloexec.Length)
            return 0;
        return r.Cloexec[f];
    }

    private static void FdFlagsCopy(int fromSlot, int toSlot)
    {
        SetCloexecSlot(toSlot, CloexecAt(fromSlot));
    }

    private static void SetCloexecSlot(int slot, int on)
    {
        FdRow r = fdRows[slot >> FD_SHIFT];
        int f = slot & (FD_LIMIT - 1);
        if (r == null || f >= r.Cloexec.Length)
            return;
        r.Cloexec[f] = 0;
        if (on != 0)
            r.Cloexec[f] = 1;
    }

    /// <summary>VK_EXECED: pid's execve committed - close its FD_CLOEXEC fds.</summary>
    public static void CloseOnExec(int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return;
        int f = 0;
        while (f < FdCount(pid))
        {
            int slot = FdSlotIndex(pid, f);
            int ofd = FdAt(slot);
            if (ofd >= 0 && CloexecAt(slot) != 0)
            {
                FdSet(slot, -1);
                ReleaseOfd(ofd);
            }
            f = f + 1;
        }
    }

    /// <summary>open() with the flags the plain Open does not know:
    /// O_EXCL (with O_CREAT: EEXIST if the path exists - the server serves one
    /// request at a time, so check + create cannot race) and O_CLOEXEC.</summary>
    public static int OpenEx(nint pathPtr, int flags)
    {
        if ((flags & M12.Abi.SyscallABI.O_EXCL) != 0 && (flags & O_CREAT) != 0)
        {
            if (StatMode(pathPtr) >= 0)
                return Capability.Fail(Capability.EEXIST);
        }
        int fd = OpenRamRoot(pathPtr, flags);       // /TMP itself: a directory
        if (fd == -2)
        {
            // O_DIRECTORY is not passed down: Open marks a directory's open
            // file description itself, and a file's must not carry the bit
            fd = Open(pathPtr, flags & ~(M12.Abi.SyscallABI.O_EXCL | M12.Abi.SyscallABI.O_CLOEXEC | O_DIRECTORY));
        }
        if (fd < 0)
            return fd;
        int ofd = CurOfd(fd);
        int isDir = 0;
        if (ofd >= 0 && (OfdTable[ofd].ofdFlags & O_DIRECTORY) != 0)
            isDir = 1;
        if ((flags & O_DIRECTORY) != 0 && isDir == 0)
        {
            Close(fd);
            return Capability.Fail(Capability.ENOTDIR);       // O_DIRECTORY on a file
        }
        if (isDir != 0 && RecordDirPath(ofd, pathPtr) != 0)
        {
            Close(fd);
            return Capability.Fail(Capability.ENAMETOOLONG);  // openat could not use it
        }
        if ((flags & M12.Abi.SyscallABI.O_CLOEXEC) != 0)
            SetCloexecSlot(FdSlotIndex(Process.GetCurrentId(), fd), 1);
        return fd;
    }

    // ---- directory fds keep their absolute path: openat / fstatat ----

    private const int DIRPATH_MAX = 512;
    private static nint dirPathFree;             // free DIRPATH_MAX pieces, linked through their first word

    // ofd's path buffer (DIRPATH_MAX bytes) - taken on first use from a page
    // cut in pieces, given back when the ofd is released (DirPathFree); 0 = no memory
    private static nint DirPathOf(int ofd)
    {
        if (OfdTable[ofd].ofdDirPath != 0)
            return OfdTable[ofd].ofdDirPath;
        if (dirPathFree == 0)
        {
            nint page = FsMem.AllocBytes(4096);
            if (page == 0)
                return 0;
            int k = 0;
            while (k < 4096)
            {
                FsMem.WriteU64(page + k, dirPathFree);
                dirPathFree = page + k;
                k = k + DIRPATH_MAX;
            }
        }
        nint p = dirPathFree;
        dirPathFree = (nint)FsMem.ReadU64(p);
        FsMem.WriteU64(p, 0);
        OfdTable[ofd].ofdDirPath = p;
        return p;
    }

    private static void DirPathFree(int ofd)
    {
        nint p = OfdTable[ofd].ofdDirPath;
        if (p == 0)
            return;
        FsMem.WriteU64(p, dirPathFree);
        dirPathFree = p;
        OfdTable[ofd].ofdDirPath = 0;
    }

    // ofd (a directory just opened by path) remembers path, made absolute and
    // normalized - 0, or -1 if it does not fit
    private static int RecordDirPath(int ofd, nint pathPtr)
    {
        if (ofd < 0 || ofd >= OfdCap)
            return -1;
        nint dp = DirPathOf(ofd);
        if (dp == 0 || JoinPath(dp, DIRPATH_MAX, 0, pathPtr) < 0)
            return -1;
        return 0;
    }

    // dest = base (an absolute normalized path, 0 = "/") joined with rel,
    // normalized: "." dropped, ".." up one (never above /), repeated '/'
    // collapsed; an absolute rel ignores base. Length, or -1 if it does not
    // fit in max bytes (NUL included).
    private static int JoinPath(nint dest, int max, nint baseLocal, nint rel)
    {
        int n = 0;
        FsMem.WriteU8(dest, 47);
        n = 1;
        if (baseLocal != 0 && UserCopy.PathByte(rel) != 47)
        {
            int k = 0;
            while (FsMem.ReadU8(baseLocal + k) != 0)
            {
                if (n >= max - 1)
                    return -1;
                if (k > 0 || FsMem.ReadU8(baseLocal) != 47)
                {
                    FsMem.WriteU8(dest + n, FsMem.ReadU8(baseLocal + k));
                    n = n + 1;
                }
                k = k + 1;
            }
        }
        nint p = rel;
        while (true)
        {
            while (UserCopy.PathByte(p) == 47)
                p = p + 1;
            if (UserCopy.PathByte(p) == 0)
                break;
            nint s = p;
            while (UserCopy.PathByte(p) != 0 && UserCopy.PathByte(p) != 47)
                p = p + 1;
            int len = (int)(p - s);
            if (len == 1 && UserCopy.PathByte(s) == 46)
                continue;                                    // "."
            if (len == 2 && UserCopy.PathByte(s) == 46 && UserCopy.PathByte(s + 1) == 46)
            {
                while (n > 1 && FsMem.ReadU8(dest + n - 1) != 47)
                    n = n - 1;                               // ".." - up one
                if (n > 1)
                    n = n - 1;
                continue;
            }
            if (n > 1)
            {
                if (n >= max - 1)
                    return -1;
                FsMem.WriteU8(dest + n, 47);
                n = n + 1;
            }
            int i = 0;
            while (i < len)
            {
                if (n >= max - 1)
                    return -1;
                FsMem.WriteU8(dest + n, UserCopy.PathByte(s + i));
                n = n + 1;
                i = i + 1;
            }
        }
        FsMem.WriteU8(dest + n, 0);
        return n;
    }

    // the request record's second path slot (a trusted local path for the
    // VFS functions), where a joined path is built
    private static nint JoinedPathSlot()
    {
        return RequestContext.Record + M12.Abi.SyscallABI.VR_PATH1;
    }

    private const int JOINED_MAX = M12.Abi.SyscallABI.VR_SIZE - M12.Abi.SyscallABI.VR_PATH1;

    // the directory dirfd names: its stored path (local), or -1 + EBADF /
    // ENOTDIR
    private static nint DirBase(int dirfd)
    {
        int ofd = CurOfd(dirfd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        if ((OfdTable[ofd].ofdFlags & O_DIRECTORY) == 0)
            return Capability.Fail(Capability.ENOTDIR);
        nint p = DirPathOf(ofd);
        if (p == 0)
            return Capability.Fail(Capability.ENOMEM);
        return p;
    }

    /// <summary>SYS_FCHDIR: the directory open on fd (its stored absolute
    /// path, handed to the kernel with VOP_SETPATH) becomes the caller's
    /// working directory once this answers 0. EBADF / ENOTDIR.</summary>
    public static int Fchdir(int fd)
    {
        nint b = DirBase(fd);
        if (b == -1)
            return -1;
        int r = FsShim.Op(M12.Abi.SyscallABI.VOP_SETPATH, RequestContext.Cur,
            RequestContext.SeqOf(RequestContext.Cur), b, 0, 0, 0);
        if (r < 0)
            return Capability.Fail(Capability.ENAMETOOLONG);
        return 0;
    }

    /// <summary>SYS_OPENAT: path relative to the directory open on dirfd
    /// (an absolute path ignores it).</summary>
    public static int OpenAt(int dirfd, nint pathPtr, int flags)
    {
        if (UserCopy.PathByte(pathPtr) == 47)
            return OpenEx(pathPtr, flags);
        nint b = DirBase(dirfd);
        if (b == -1)
            return -1;
        nint joined = JoinedPathSlot();
        if (JoinPath(joined, JOINED_MAX, b, pathPtr) < 0)
            return Capability.Fail(Capability.ENAMETOOLONG);
        return OpenEx(joined, flags);
    }

    /// <summary>SYS_FSTATAT: stat relative to dirfd; an empty path is dirfd
    /// itself (with AT_FDCWD (-100) the kernel has already put the working
    /// directory into the path).</summary>
    public static int FstatAt(int dirfd, nint pathPtr, long userBuf)
    {
        nint joined = JoinedPathSlot();
        if (UserCopy.PathByte(pathPtr) == 0)
        {
            if (dirfd != -100)
                return FstatLinux(dirfd, userBuf);
            FsMem.WriteU8(joined, 47);
            FsMem.WriteU8(joined + 1, 0);
            return StatLinux(joined, userBuf);
        }
        nint b = 0;                                  // AT_FDCWD: from /
        if (dirfd != -100 && UserCopy.PathByte(pathPtr) != 47)
        {
            b = DirBase(dirfd);
            if (b == -1)
                return -1;
        }
        if (JoinPath(joined, JOINED_MAX, b, pathPtr) < 0)
            return Capability.Fail(Capability.ENAMETOOLONG);
        return StatLinux(joined, userBuf);
    }

    // two joined paths (rename needs both at once): local, DIRPATH_MAX each
    private static nint atPaths;

    // path made absolute against the directory fd byte (255 = AT_FDCWD = /)
    // into joined slot `slot`: its local address, or -1 + errno
    private static nint AtPath(nint path, int dirByte, int slot)
    {
        if (atPaths == 0)
            atPaths = FsMem.AllocBytes(2 * DIRPATH_MAX);
        if (UserCopy.PathByte(path) == 0)
            return Capability.Fail(Capability.ENOENT);
        nint b = 0;
        if (dirByte != 255 && UserCopy.PathByte(path) != 47)
        {
            b = DirBase(dirByte);
            if (b == -1)
                return -1;
        }
        nint dest = atPaths + slot * DIRPATH_MAX;
        if (JoinPath(dest, DIRPATH_MAX, b, path) < 0)
            return Capability.Fail(Capability.ENAMETOOLONG);
        return dest;
    }

    // a joined path back into the request record's path slot `slot` (the
    // only local paths the VFS functions trust: RequestContext.IsRecordPath)
    private static nint ToRecordSlot(nint joined, int slot)
    {
        nint at = RequestContext.Record + M12.Abi.SyscallABI.VR_PATH0;
        int max = M12.Abi.SyscallABI.VR_PATH1 - M12.Abi.SyscallABI.VR_PATH0;
        if (slot != 0)
        {
            at = RequestContext.Record + M12.Abi.SyscallABI.VR_PATH1;
            max = JOINED_MAX;
        }
        int i = 0;
        while (true)
        {
            if (i >= max)
                return Capability.Fail(Capability.ENAMETOOLONG);
            int c = FsMem.ReadU8(joined + i);
            FsMem.WriteU8(at + i, c);
            if (c == 0)
                return at;
            i = i + 1;
        }
    }

    /// <summary>SYS_PATHAT: mkdir / unlink / rmdir / rename / chmod with
    /// each path relative to its directory fd (code = op | dirfd1 << 8 |
    /// dirfd2 << 16); other = chmod's mode or rename's flags.</summary>
    public static int PathAt(int code, nint path1, nint path2, int other)
    {
        int op = code & 255;
        nint a = AtPath(path1, (code >> 8) & 255, 0);
        if (a == -1)
            return -1;
        nint b = 0;
        if (op == M12.Abi.SyscallABI.PATHAT_RENAME)
        {
            b = AtPath(path2, (code >> 16) & 255, 1);
            if (b == -1)
                return -1;
            b = ToRecordSlot(b, 1);              // both joined before either slot is overwritten
            if (b == -1)
                return -1;
        }
        a = ToRecordSlot(a, 0);
        if (a == -1)
            return -1;
        if (op == M12.Abi.SyscallABI.PATHAT_MKDIR)
            return Mkdir(a);
        if (op == M12.Abi.SyscallABI.PATHAT_UNLINK)
            return Unlink(a);
        if (op == M12.Abi.SyscallABI.PATHAT_RMDIR)
            return Rmdir(a);
        if (op == M12.Abi.SyscallABI.PATHAT_CHMOD)
            return Chmod(a, other);
        if (op != M12.Abi.SyscallABI.PATHAT_RENAME)
            return Capability.Fail(Capability.EINVAL);
        if ((other & M12.Abi.SyscallABI.PATHAT_NOREPLACE) != 0)
        {
            int lk = VfsLock();
            int exists = ResolvePathIdentity(b);
            VfsUnlock(lk);
            if (exists == 0)
                return Capability.Fail(Capability.EEXIST);
        }
        return Rename(a, b);
    }

    /// <summary>SYS_PIPE2: a pipe, FD_CLOEXEC on both ends if asked.</summary>
    public static int Pipe2(long userFdPairPtr, int flags)
    {
        int r = Pipe(userFdPairPtr);
        if (r != 0 || (flags & M12.Abi.SyscallABI.O_CLOEXEC) == 0)
            return r;
        int pid = Process.GetCurrentId();
        int e = 0;
        while (e < 2)
        {
            int fd = 0;
            int k = 3;
            while (k >= 0)
            {
                fd = (fd << 8) | (UserCopy.ReadU8FromUser(userFdPairPtr + e * 4 + k) & 0xFF);
                k = k - 1;
            }
            if (fd >= 0 && fd < FD_LIMIT)
                SetCloexecSlot(FdSlotIndex(pid, fd), 1);
            e = e + 1;
        }
        return 0;
    }

    // ---- a RamFS mount point itself (/TMP) as a directory ----

    private const int RAM_ROOT_KEY = -2;        // the inode identity of a RamFS root

    // 1 if path names a RamFS mount point itself (/TMP, /TMP/), else 0
    private static int IsRamRoot(nint pathPtr)
    {
        int mnt = FindMount(pathPtr);
        if (mnt == RootMount || GetMountBackend(mnt) != BACKEND_RAM)
            return 0;
        nint p = pathPtr;
        while (UserCopy.PathByte(p) == 47)
            p = p + 1;
        p = p + MountTable[mnt].MntPathLen;
        while (UserCopy.PathByte(p) == 47)
            p = p + 1;
        if (UserCopy.PathByte(p) != 0)
            return 0;                                 // a file under the mount
        return 1;
    }

    // -2: path is not a RamFS mount root; else an fd or -1 + errno
    private static int OpenRamRoot(nint pathPtr, int flags)
    {
        if (IsRamRoot(pathPtr) == 0)
            return -2;
        if ((flags & (O_WRONLY | O_RDWR | O_TRUNC | O_CREAT)) != 0)
            return Capability.Fail(Capability.EISDIR);
        int fd = AllocFd();
        if (fd < 0)
            return Capability.Fail(Capability.EMFILE);
        int ofd = CurOfd(fd);
        int callerUid = Capability.GetEuid(Process.GetCurrentId());
        if (callerUid < 0)
            callerUid = 0;
        int ino = AcquireInode(BACKEND_RAM, RAM_ROOT_KEY, 0, MODE_DIR, callerUid);
        if (ino < 0)
        {
            Close(fd);
            return Capability.Fail(Capability.ENOMEM);
        }
        OfdTable[ofd].ofdBackend = BACKEND_RAM;
        OfdTable[ofd].ofdFile = ino;
        OfdTable[ofd].ofdPos = 0;
        OfdTable[ofd].ofdFlags = (flags & ~(M12.Abi.SyscallABI.O_EXCL | M12.Abi.SyscallABI.O_CLOEXEC)) | O_DIRECTORY;
        BindOfdMount(ofd, pathPtr);
        return fd;
    }

    /// <summary>
    /// fcntl (Linux command numbers): F_DUPFD / F_DUPFD_CLOEXEC (lowest free
    /// fd &gt;= arg, sharing the open file description), F_GETFD / F_SETFD
    /// (FD_CLOEXEC), F_GETFL (access mode | O_APPEND, native bits - the
    /// kernel's LAL layer converts), F_SETFL (O_APPEND only; the kernel
    /// refuses anything else before it gets here). Other commands: EINVAL.
    /// </summary>
    public static int Fcntl(int fd, int cmd, int arg)
    {
        int pid = Process.GetCurrentId();
        int ofd = OfdOf(pid, fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int slot = FdSlotIndex(pid, fd);
        if (cmd == M12.Abi.SyscallABI.F_M12_DUP3)
        {
            // kernel-internal (LAL dup3): dup2 + FD_CLOEXEC on newfd, one step
            int nfd = arg & 0xFFFF;
            int r = Dup2(fd, nfd);
            if (r < 0)
                return r;
            SetCloexecSlot(FdSlotIndex(pid, nfd), (arg >> 16) & 1);
            return nfd;
        }
        if (cmd == M12.Abi.SyscallABI.F_DUPFD || cmd == M12.Abi.SyscallABI.F_DUPFD_CLOEXEC)
        {
            if (arg < 0 || arg >= FD_LIMIT)
                return Capability.Fail(Capability.EINVAL);
            int nfd = AllocLocalFdFrom(pid, arg);
            if (nfd < 0)
                return Capability.Fail(Capability.EMFILE);
            FdSet(FdSlotIndex(pid, nfd), ofd);
            OfdTable[ofd].ofdRefcount = OfdTable[ofd].ofdRefcount + 1;
            if (cmd == M12.Abi.SyscallABI.F_DUPFD_CLOEXEC)
                SetCloexecSlot(FdSlotIndex(pid, nfd), 1);
            return nfd;
        }
        if (cmd == M12.Abi.SyscallABI.F_GETFD)
        {
            if (CloexecAt(slot) != 0)
                return M12.Abi.SyscallABI.FD_CLOEXEC;
            return 0;
        }
        if (cmd == M12.Abi.SyscallABI.F_SETFD)
        {
            SetCloexecSlot(slot, arg & M12.Abi.SyscallABI.FD_CLOEXEC);
            return 0;
        }
        if (cmd == M12.Abi.SyscallABI.F_GETFL)
            return OfdTable[ofd].ofdFlags & (O_WRONLY | O_RDWR | O_APPEND | M12.Abi.SyscallABI.O_NONBLOCK);
        if (cmd == M12.Abi.SyscallABI.F_SETFL)
        {
            // O_NONBLOCK: sockets only - every other fd here would still wait
            int nb = M12.Abi.SyscallABI.O_NONBLOCK;
            if ((arg & nb) != 0 && OfdTable[ofd].ofdBackend != BACKEND_SOCK)
                return Capability.Fail(Capability.EINVAL);
            OfdTable[ofd].ofdFlags = (OfdTable[ofd].ofdFlags & ~(O_APPEND | nb)) | (arg & (O_APPEND | nb));
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    private static nint ramList;

    // the RamFS name table as "NAME NAME ": bytes (a fresh snapshot first)
    private static int RamListing()
    {
        if (ramList == 0)
            ramList = FsMem.AllocBytes(RamClient.MAX_FILES * (RamClient.MAX_NAME + 1) + 1);
        RamClient.Refresh();
        int n = 0;
        int i = 0;
        while (i < RamClient.MAX_FILES)
        {
            if (RamClient.FileUsed(i) != 0)
            {
                int k = 0;
                while (k < RamClient.MAX_NAME && RamClient.ReadNameByte(i, k) != 0)
                {
                    FsMem.WriteU8(ramList + n, RamClient.ReadNameByte(i, k));
                    n = n + 1;
                    k = k + 1;
                }
                if (k > 0)
                {
                    FsMem.WriteU8(ramList + n, 32);
                    n = n + 1;
                }
            }
            i = i + 1;
        }
        FsMem.WriteU8(ramList + n, 0);
        return n;
    }

    // one linux_dirent64 at dentBuf + at: d_ino(8) d_off(8) d_reclen(2)
    // d_type(1) d_name + NUL, padded to 8. Returns its length.
    private static int PutDirent(int at, long ino, long next, int type, nint name, int nameLen, int dotName)
    {
        int reclen = (19 + nameLen + 1 + 7) & -8;
        nint b = dentBuf + at;
        int i = 0;
        while (i < reclen)
        {
            FsMem.WriteU8(b + i, 0);
            i = i + 1;
        }
        Put64(b, ino);
        Put64(b + 8, next);
        FsMem.WriteU8(b + 16, reclen & 0xFF);
        FsMem.WriteU8(b + 17, (reclen >> 8) & 0xFF);
        FsMem.WriteU8(b + 18, type);
        i = 0;
        while (i < nameLen)
        {
            if (dotName != 0)
                FsMem.WriteU8(b + 19 + i, 46);                 // "." / ".."
            else
                FsMem.WriteU8(b + 19 + i, FsMem.ReadU8(name + i));
            i = i + 1;
        }
        return reclen;
    }

    /// <summary>
    /// getdents64(fd, buf, len): the directory open on fd from its position
    /// (an entry index kept in the open file description) on: ".", "..",
    /// then the entries of the FAT listing (names separated by spaces, a
    /// directory ends with '/'). Bytes written, 0 at the end, EINVAL if buf
    /// cannot hold the next record. A RamFS mount (/TMP) lists its flat
    /// name table the same way.
    /// </summary>
    public static int GetDents64(int fd, long userBuf, int len)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int ino = OfdTable[ofd].ofdFile;
        if ((OfdTable[ofd].ofdFlags & O_DIRECTORY) == 0 || ino < 0 || ino >= InodeCap
            || (InodeTable[ino].InoMode & S_IFDIR) == 0)
            return Capability.Fail(Capability.ENOTDIR);
        int be = OfdTable[ofd].ofdBackend;
        if (IsFatBe(be) == 0 && be != BACKEND_RAM)
            return Capability.Fail(Capability.ENOSYS);
        if (len <= 0)
            return Capability.Fail(Capability.EINVAL);
        // Only the bytes really written are checked (after the records are
        // built), not the whole count: count is just an upper bound, and a
        // buffer larger than its mapping still works when the entries fit
        // (Linux: access_ok over the range, then a fault only where written).
        int cap = len;
        if (cap > DENT_MAX)
            cap = DENT_MAX;
        if (dentBuf == 0)
            dentBuf = FsMem.AllocBytes(DENT_MAX);
        if (dentBuf == 0)
            return Capability.Fail(Capability.ENOMEM);

        int n;
        nint data;
        if (be == BACKEND_RAM)
        {
            // a RamFS mount (/TMP): one flat directory - its name table,
            // in the same "NAME NAME " form as the FAT listing
            n = RamListing();
            data = ramList;
        }
        else
        {
            if (InodeTable[ino].InoKey < 0)
                return 0;                     // removed while open: no entries, not even dots
            FatOn(be);
            n = FatClient.ListDirClusterLocal(InodeTable[ino].InoKey, RPC.DATA_MAX);
            if (n < 0)
                return n;
            data = FatClient.ListedData();
        }
        long dirIno = InoNumberOf(be, InodeTable[ino].InoKey);

        long pos = OfdTable[ofd].ofdPos;     // the next entry index
        long newPos = pos;                    // committed only once the copy succeeded
        int used = 0;
        int k = 0;                            // entry index
        int p = 0;                            // offset in the listing
        while (true)
        {
            nint name = 0;
            int nameLen = 0;
            int type = DT_DIR;
            int dot = 0;
            if (k < 2)
            {
                dot = 1;
                nameLen = k + 1;
            }
            else
            {
                while (p < n && FsMem.ReadU8(data + p) == 32)
                    p = p + 1;
                if (p >= n || FsMem.ReadU8(data + p) == 0)
                    break;
                name = data + p;
                while (p < n && FsMem.ReadU8(data + p) != 32 && FsMem.ReadU8(data + p) != 0)
                    p = p + 1;
                nameLen = (int)((data + p) - name);
                type = DT_REG;
                if (nameLen > 0 && FsMem.ReadU8(name + nameLen - 1) == 47)
                {
                    nameLen = nameLen - 1;
                    type = DT_DIR;
                }
                if (nameLen <= 0)
                {
                    k = k + 1;
                    continue;
                }
            }
            if (k >= pos)
            {
                int reclen = (19 + nameLen + 1 + 7) & -8;
                if (used + reclen > cap)
                {
                    if (used == 0)
                        return Capability.Fail(Capability.EINVAL);
                    break;
                }
                long eino = dirIno + 0x100000000L * 16 + k;    // a name's own number: distinct per entry
                if (k == 0)
                    eino = dirIno;
                used = used + PutDirent(used, eino, k + 1, type, name, nameLen, dot);
                newPos = k + 1;
            }
            k = k + 1;
        }
        // a fault leaves the position where it was: the same entries again next time
        if (used > 0 && (UserAccess.IsValidUserBufferForWrite(userBuf, used) == 0 || UserCopy.CopyToUser(userBuf, dentBuf, used) != 0))
            return Capability.Fail(Capability.EFAULT);
        OfdTable[ofd].ofdPos = newPos;
        return used;
    }
}
