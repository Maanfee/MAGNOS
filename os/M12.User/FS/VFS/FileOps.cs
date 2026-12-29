namespace M12.User;

/// <summary>
/// SYS_FDOP / SYS_PATHOP: truncate, file times, chmod by fd, statfs - on an
/// open file (fd) or a path (absolute, normalized by the kernel). FAT files
/// go through the FAT server's target (SetTarget/SetTargetDir: the file's
/// first cluster, size and directory entry), RamFS files through RamClient;
/// the inode table (size, time) follows, so fstat and stat agree at once.
/// </summary>
public static partial class VFS
{
    // statfs magic numbers (Linux): MSDOS_SUPER_MAGIC, TMPFS_MAGIC
    private const int FS_MAGIC_FAT = 0x4D44;
    private const int FS_MAGIC_RAM = 0x01021994;

    private static nint foScratch;

    // poll() event bits (Linux)
    private const int POLLIN = 1, POLLOUT = 4, POLLERR = 8, POLLHUP = 16, POLLNVAL = 32;

    // the events fd is ready for right now (POLLNVAL: no such fd)
    private static int FdReady(int fd)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return POLLNVAL;
        int be = OfdTable[ofd].ofdBackend;
        int slot = OfdTable[ofd].ofdFile;
        if (be == BACKEND_PIPE_R)
        {
            int r = 0;
            if (PipeTable[slot].pipeCount > 0)
                r = POLLIN;
            if (PipeTable[slot].pipeWriters == 0)
                r = r | POLLIN | POLLHUP;
            return r;
        }
        if (be == BACKEND_PIPE_W)
        {
            if (PipeTable[slot].pipeReaders == 0)
                return POLLOUT | POLLERR;
            if (PipeTable[slot].pipeCount < PIPE_CAP)
                return POLLOUT;
            return 0;
        }
        if (be == BACKEND_TTY_S)
        {
            if (SlaveReadable(slot) != 0)
                return POLLIN | POLLOUT;
            return POLLOUT;
        }
        if (be == BACKEND_SOCK)
            return SockReady(slot);
        return POLLIN | POLLOUT;            // files, directories, devices, a PTY master: never block
    }

    /// <summary>FO_POLL: the n struct pollfd (fd int, events short, revents
    /// short) at the caller's pfds get their revents now; the number with
    /// any. EFAULT for a bad array.</summary>
    private static int PollNow(int n, long pfds)
    {
        if (n < 0 || n > FD_LIMIT)
            return Capability.Fail(Capability.EINVAL);
        if (n > 0 && UserAccess.IsValidUserBufferForWrite(pfds, n * 8) == 0)
            return Capability.Fail(Capability.EFAULT);
        int ready = 0;
        int i = 0;
        while (i < n)
        {
            long p = pfds + i * 8;
            int fd = U32At(p);
            int ev = U32At(p + 4) & 0xFFFF;
            int re = 0;
            if (fd >= 0)
            {
                re = FdReady(fd) & (ev | POLLERR | POLLHUP | POLLNVAL);
                if (re != 0)
                    ready = ready + 1;
            }
            UserCopy.WriteU32ToUser(p + 4, ev | (re << 16));
            i = i + 1;
        }
        return ready;
    }

    /// <summary>FO_SELECT: fd_sets of n bits - read at rd, write at the
    /// request's other argument (0 = none) - keep only the ready fds; the
    /// number of bits left. EBADF for a set fd that is not open.</summary>
    private static int SelectNow(int n, long rd, long wr)
    {
        if (n < 0 || n > 1024)
            return Capability.Fail(Capability.EINVAL);
        int bytes = ((n + 63) / 64) * 8;
        if ((rd != 0 && UserAccess.IsValidUserBufferForWrite(rd, bytes) == 0)
            || (wr != 0 && UserAccess.IsValidUserBufferForWrite(wr, bytes) == 0))
            return Capability.Fail(Capability.EFAULT);
        int fd = 0;
        while (fd < n)                      // a set fd that is not open: EBADF, sets unchanged
        {
            if ((SetBit(rd, fd) != 0 || SetBit(wr, fd) != 0) && CurOfd(fd) < 0)
                return Capability.Fail(Capability.EBADF);
            fd = fd + 1;
        }
        // Count first: with nothing ready the sets stay as they are - the
        // kernel asks again with them every 10 ms (and empties them itself
        // at a timeout); only a ready answer keeps just the ready bits.
        int count = 0;
        int pass = 0;
        while (pass < 2)
        {
            fd = 0;
            while (fd < n)
            {
                int ready = 0;
                if (SetBit(rd, fd) != 0 || SetBit(wr, fd) != 0)
                    ready = FdReady(fd);
                if (SetBit(rd, fd) != 0)
                {
                    if ((ready & (POLLIN | POLLHUP | POLLERR)) != 0)
                        count = count + (1 - pass);
                    else if (pass == 1)
                        ClearBit(rd, fd);
                }
                if (SetBit(wr, fd) != 0)
                {
                    if ((ready & (POLLOUT | POLLERR)) != 0)
                        count = count + (1 - pass);
                    else if (pass == 1)
                        ClearBit(wr, fd);
                }
                fd = fd + 1;
            }
            if (count == 0)
                break;
            pass = pass + 1;
        }
        return count;
    }

    private static int SetBit(long set, int fd)
    {
        if (set == 0)
            return 0;
        return (U32At(set + (fd / 32) * 4) >> (fd % 32)) & 1;
    }

    private static void ClearBit(long set, int fd)
    {
        long at = set + (fd / 32) * 4;
        int w = U32At(at);
        UserCopy.WriteU32ToUser(at, w & ~(1 << (fd % 32)));
    }

    // a 32-bit little-endian value of the caller's memory (byte reads: never
    // past the end of the caller's array)
    private static int U32At(long p)
    {
        return UserCopy.ReadU8FromUser(p) | (UserCopy.ReadU8FromUser(p + 1) << 8)
            | (UserCopy.ReadU8FromUser(p + 2) << 16) | (UserCopy.ReadU8FromUser(p + 3) << 24);
    }

    /// <summary>SYS_FDOP FO_POLL / FO_SELECT: the client's pollfd array or
    /// read set (arg) and write set (other, the request's VR_OTHER) whole -
    /// anywhere in its address space (64-bit plan step 4.9).</summary>
    public static int FdWait(int fd, int op, long arg, long other)
    {
        if (op == M12.Abi.SyscallABI.FO_POLL)
            return PollNow(fd, arg);
        return SelectNow(fd, arg, other);
    }

    /// <summary>SYS_FDOP; other = the request's 4th argument; arg whole
    /// (FO_STATFS: a buffer - step 4.10), an int for the rest.</summary>
    public static int FdOp(int fd, int op, long argW, int other)
    {
        int arg = (int)argW;
        if (op == M12.Abi.SyscallABI.FO_POLL || op == M12.Abi.SyscallABI.FO_SELECT)
            return FdWait(fd, op, arg, other);
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int be = OfdTable[ofd].ofdBackend;
        int ino = OfdTable[ofd].ofdFile;
        int isFile = 0;
        if ((IsFatBe(be) != 0 || be == BACKEND_RAM) && (OfdTable[ofd].ofdFlags & O_DIRECTORY) == 0
            && ino >= 0 && ino < InodeCap && InodeTable[ino].InoUsed != 0)
            isFile = 1;
        if (op == M12.Abi.SyscallABI.FO_STATFS)
        {
            if (be == BACKEND_RAM)
                return PutStatFs(argW, BACKEND_RAM);
            return PutStatFs(argW, IsFatBe(be) != 0 ? be : BACKEND_FAT);
        }
        if (isFile == 0)
            return Capability.Fail(Capability.EINVAL);
        if (op == M12.Abi.SyscallABI.FO_CHMOD)
        {
            int euid = Capability.GetEuid(Process.GetCurrentId());
            if (euid != 0 && euid != InodeTable[ino].InoUid)
                return Capability.Fail(Capability.EPERM);
            InodeTable[ino].InoMode = (InodeTable[ino].InoMode & (S_IFREG | S_IFDIR)) | (arg & 0xFFF);
            return 0;
        }
        if (op == M12.Abi.SyscallABI.FO_TRUNCATE
            && (OfdTable[ofd].ofdFlags & (O_WRONLY | O_RDWR)) == 0)
            return Capability.Fail(Capability.EINVAL);
        return InodeOp(ino, op, op == M12.Abi.SyscallABI.FO_TRUNCATE ? argW : arg);
    }

    public static int PathOp(nint pathPtr, int op, long argW)
    {
        int arg = (int)argW;                // FO_STATFS: argW a buffer, whole (step 4.10)
        if (UserAccess.IsValidUserCString(pathPtr) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (op == M12.Abi.SyscallABI.FO_STATFS)
        {
            if (ResolvePathIdentity(pathPtr) != 0 && IsRamRoot(pathPtr) == 0 && UserCopy.PathByte(pathPtr + 1) != 0)
                return Capability.Fail(Capability.ENOENT);
            if (IsRamRoot(pathPtr) != 0 || (lastInoBackend == BACKEND_RAM && UserCopy.PathByte(pathPtr + 1) != 0))
                return PutStatFs(argW, BACKEND_RAM);
            int mbe = GetMountBackend(FindMount(pathPtr));
            return PutStatFs(argW, IsFatBe(mbe) != 0 ? mbe : BACKEND_FAT);
        }
        if (op != M12.Abi.SyscallABI.FO_TRUNCATE && op != M12.Abi.SyscallABI.FO_UTIME)
            return Capability.Fail(Capability.EINVAL);
        int mode = StatMode(pathPtr);
        if (mode < 0)
            return mode;
        if ((mode & S_IFDIR) != 0)
        {
            if (op == M12.Abi.SyscallABI.FO_TRUNCATE)
                return Capability.Fail(Capability.EISDIR);
            return 0;                       // a directory: FAT keeps no time we set here
        }
        if (CheckAccess(pathPtr, 2) == 0)
            return Capability.Fail(Capability.EACCES);
        int backend = lastInoBackend;
        int key = lastInoKey;
        int mi = FindInode(backend, key);
        if (IsFatBe(backend) != 0)
        {
            // the entry (size, location) fresh from the disk
            if (FatClient.LookupAny(pathPtr) != 0)
                return Capability.Fail(Capability.ENOENT);
            long size = FatClient.GetLastSize();
            if (mi >= 0 && InodeTable[mi].InoRefcount > 0)
                size = InodeTable[mi].InoSize;          // an open file: the live size
            FatClient.SetTarget(FatClient.GetLastCluster(), size);
            return FatTargetOp(mi, key, op, op == M12.Abi.SyscallABI.FO_TRUNCATE ? argW : arg);
        }
        if (mi < 0)
            mi = MetaOfResolved(pathPtr);
        if (mi < 0)
            return Capability.Fail(Capability.ENOMEM);
        return InodeOp(mi, op, op == M12.Abi.SyscallABI.FO_TRUNCATE ? argW : arg);
    }

    // truncate / utime on inode ino (an open file or a resolved path)
    // (FO_TRUNCATE: arg the length, whole; else an int)
    private static int InodeOp(int ino, int op, long arg)
    {
        if (FatOn(InodeTable[ino].InoBackend) != 0)
        {
            FatClient.SetTarget(InodeTable[ino].InoKey, InodeTable[ino].InoSize);
            FatClient.SetTargetDir(InodeTable[ino].InoDirLba, InodeTable[ino].InoDirOff);
            return FatTargetOp(ino, InodeTable[ino].InoKey, op, arg);
        }
        if (op == M12.Abi.SyscallABI.FO_TRUNCATE)
        {
            if (arg < 0)
                return Capability.Fail(Capability.EINVAL);
            if (arg > 0x7FFFFFFFL)
                return Capability.Fail(M12.Abi.SyscallABI.EFBIG);   // a RAM file's length is an int
            int r = RamClient.SetLen(InodeTable[ino].InoKey, (int)arg);
            if (r != 0)
                return r;
            InodeTable[ino].InoSize = arg;
        }
        InodeTable[ino].InoMtime = TimeArg(op, (int)arg);
        return 0;
    }

    // the FAT server's current target (file key): truncate or set its time,
    // then the inode (if any) follows
    private static int FatTargetOp(int ino, int key, int op, long arg)
    {
        int r;
        if (op == M12.Abi.SyscallABI.FO_TRUNCATE)
        {
            if (arg < 0)
                return Capability.Fail(Capability.EINVAL);
            r = FatClient.SetSize(arg);              // past MaxFileSize: EFBIG (FAT32)
            if (r == 0)
            {
                ForgetCached(key);                       // mapped pages past the new end go
                if (ino >= 0)
                    InodeTable[ino].InoSize = arg;
            }
        }
        else
            r = FatClient.SetTime((int)arg);
        if (r == 0 && ino >= 0)
            InodeTable[ino].InoMtime = TimeArg(op, (int)arg);
        return r;
    }

    // the time an operation leaves: utime's own (-1 = now), else now
    private static int TimeArg(int op, int arg)
    {
        if (op == M12.Abi.SyscallABI.FO_UTIME && arg != -1)
            return arg;
        return NowEpoch();
    }

    // struct statfs (Linux x86-64, 120 bytes) of the FAT volume or the RamFS
    private static int PutStatFs(long userBuf, int backend)
    {
        if (UserAccess.IsValidUserBufferForWrite(userBuf, 120) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (foScratch == 0)
            foScratch = FsMem.AllocBytes(144);
        nint b = foScratch;
        int i = 0;
        while (i < 144)
        {
            FsMem.WriteU32(b + i, 0);
            i = i + 4;
        }
        if (FatOn(backend) != 0)
        {
            // the FAT server's three ints after the 120-byte struct
            if (FatClient.StatFs(b + 128) != 0)
                return Capability.Fail(Capability.EIO);
            long total = (long)(uint)FsMem.ReadU32(b + 128);
            long free = (long)(uint)FsMem.ReadU32(b + 132);
            long bsize = FsMem.ReadU32(b + 136);
            Put64(b, FS_MAGIC_FAT);
            Put64(b + 8, bsize);                          // f_bsize
            Put64(b + 16, total);                         // f_blocks
            Put64(b + 24, free);                          // f_bfree
            Put64(b + 32, free);                          // f_bavail
            Put64(b + 72, bsize);                         // f_frsize
        }
        else
        {
            Put64(b, FS_MAGIC_RAM);
            Put64(b + 8, RamClient.MAX_SIZE);
            Put64(b + 16, RamClient.MAX_FILES);
            Put64(b + 72, RamClient.MAX_SIZE);
        }
        Put64(b + 64, 255);                               // f_namelen
        if (UserCopy.CopyToUser(userBuf, b, 120) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return 0;
    }

}
