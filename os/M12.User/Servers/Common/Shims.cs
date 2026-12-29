namespace M12.User;

// The kernel facilities the file-system code (moved here from the kernel:
// ATA, Block, FAT32, RamFS, the VFS) was written against, provided in user
// space on top of SYS_VFS (see Process/ProcessFs.cs in the kernel). The
// moved code keeps its shape: "the user" is now the client whose request
// is being served (RequestContext.Cur), "kernel memory" is this process's own
// memory, and every access to a client's memory goes through the kernel
// (VOP_COPYIN/COPYOUT/STRIN/CHECK), checked against that request.

/// <summary>Server-wide state and the SYS_VFS call itself.</summary>
public static unsafe class FsShim
{
    // 1 in the servers below VFS (FAT32, RAMFS, BLOCK, ATA): there is no
    // kernel-forwarded client - "user memory" is the current RPC caller's
    // data window in this process, errno goes into the RPC reply
    // (RpcServer), and pointers were checked by VFS against the real client.
    public static int Local;

    private static nint blk;         // VOP parameter block (one page)
    private static nint scratch;     // small transfers (u8/u32/u64, strlen)

    public static void Init()
    {
        blk = (nint)FsMem.AllocFrame();
        scratch = (nint)FsMem.AllocFrame();
        WaitQueue.Init();
        UserCopy.Init();
    }

    /// <summary>The servers below VFS: parameter block (ATA's port VOPs) and
    /// scratch only - no client, no pipe waiters.</summary>
    public static void InitLocal()
    {
        Local = 1;
        blk = (nint)FsMem.AllocFrame();
        scratch = (nint)FsMem.AllocFrame();
    }

    public static nint Scratch() { return scratch; }

    /// <summary>One VOP: pid, seq (4 bytes each), a, b, c, d (8 bytes each -
    /// a client address above 4 GB, 64-bit plan step 4.4; the block itself and
    /// this server's own buffers are above 128 GB since step 5).</summary>
    public static int Op(int op, int pid, int seq, long a, long b, long c, long d)
    {
        FsMem.WriteU32(blk, pid);
        FsMem.WriteU32(blk + 4, seq);
        FsMem.WriteU64(blk + 8, a);
        FsMem.WriteU64(blk + 16, b);
        FsMem.WriteU64(blk + 24, c);
        FsMem.WriteU64(blk + 32, d);
        return Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_VFS, op, blk, 0);
    }

    public static int Query(int what, int pid, int arg)
    {
        return Op(M12.Abi.SyscallABI.VOP_QUERY, pid, 0, what, arg, 0, 0);
    }
}

/// <summary>"Physical memory" of the moved code: this process's memory.
/// Frames are anonymous mmap pages (zero-filled), in the high window (above
/// 128 GB) since step 5 of the 64-bit plan: an address of it is a nint / long,
/// never an int.</summary>
public static unsafe class FsMem
{
    public static int ReadU32(long addr) { return *(int*)addr; }
    public static void WriteU32(long addr, int value) { *(int*)addr = value; }
    public static long ReadU64(long addr) { return *(long*)addr; }
    public static void WriteU64(long addr, long value) { *(long*)addr = value; }
    public static int ReadU8(long addr) { return *(byte*)addr; }
    public static void WriteU8(long addr, int value) { *(byte*)addr = (byte)value; }

    // Frames come from one big anonymous mapping at a time (every mmap is
    // a VMA row of this process, and those are few).
    private const int ARENA = 512 * 1024;
    private static nint arena;
    private static int arenaUsed;

    public static long AllocFrame()
    {
        if (arena == 0 || arenaUsed + 4096 > ARENA)
        {
            nint a = Sys.Mmap(ARENA, M12.Abi.SyscallABI.PROT_READ | M12.Abi.SyscallABI.PROT_WRITE, 0);
            if (a <= 0)
                return 0;
            arena = a;
            arenaUsed = 0;
        }
        nint p = arena + arenaUsed;
        arenaUsed = arenaUsed + 4096;
        return p;
    }

    /// <summary>n bytes of zeroed memory (whole pages), or 0.</summary>
    public static nint AllocBytes(int n)
    {
        int len = (n + 4095) & -4096;
        if (len <= 64 * 1024)
        {
            if (arena == 0 || arenaUsed + len > ARENA)
            {
                arena = 0;                  // AllocFrame opens a fresh one
                if (AllocFrame() == 0)
                    return 0;
                arenaUsed = 0;
            }
            nint q = arena + arenaUsed;
            arenaUsed = arenaUsed + len;
            return q;
        }
        nint p = Sys.Mmap(len, M12.Abi.SyscallABI.PROT_READ | M12.Abi.SyscallABI.PROT_WRITE, 0);
        if (p <= 0)
            return 0;
        return p;
    }

    public static void Copy(long dst, long src, int len)
    {
        int i = 0;
        while (i + 4 <= len)
        {
            *(int*)(dst + i) = *(int*)(src + i);
            i = i + 4;
        }
        while (i < len)
        {
            *(byte*)(dst + i) = *(byte*)(src + i);
            i = i + 1;
        }
    }

    public static void ZeroPage(long addr)
    {
        int i = 0;
        while (i < 4096)
        {
            *(long*)(addr + i) = 0;
            i = i + 8;
        }
    }
}

/// <summary>The servers' interrupt masking (one thread each: nothing to mask).
/// The IDE ports it once also had went with DRV/ATA.ELF.</summary>
public static class FsHw
{
    // One thread: nothing to mask.
    public static int SaveFlagsAndCli() { return 0; }
    public static void RestoreFlags(int flags) { }
    public static void Cli() { }
    public static void Hlt() { Sys.Yield(); }
}

public static class Signal
{
    public const int SIGPIPE = M12.Abi.SyscallABI.SIGPIPE;
}

/// <summary>Process view of the moved code: the current client, results
/// and wake-ups as replies to the kernel.</summary>
public static class Process
{
    // The server names its clients by slot (the kernel's forwarding): its
    // per-client tables are sized by the slot limit (a few hundred KB in all;
    // docs/EN/ProcessList.md step 6).
    public const int SLOT_LIMIT = M12.Abi.KernelConstants.SLOT_LIMIT;
    public const int INIT_PID = 1;
    public const int STATE_EMPTY = 0;
    public const int STATE_READY = 1;
    public const int STATE_DEAD = 3;

    public static int GetCurrentId() { return RequestContext.Cur; }

    /// <summary>The server's view: a pid it holds fds for is alive until
    /// its VK_EXIT (FdInvariants: no fds for an exited pid).</summary>
    public static int GetState(int pid) { return RequestContext.StateOf(pid); }

    public static void SetSyscallReturn(int pid, int value) { RequestContext.SetResult(pid, value); }

    /// <summary>A deferred request of pid is complete: reply now.</summary>
    public static void Wake(int pid) { RequestContext.Answer(pid); }

    /// <summary>The current request waits (pipe): no reply now.</summary>
    public static int Defer() { RequestContext.Deferred = 1; return 0; }

    public static int WouldDeadlockIfBlocked()
    {
        return FsShim.Query(M12.Abi.SyscallABI.VQ_DEADLOCK, 0, 0);
    }

    public static int SignalTerminates(int pid, int sig)
    {
        return FsShim.Query(M12.Abi.SyscallABI.VQ_SIGTERM, pid, sig);
    }

    public static void DeliverSignalInternal(int pid, int sig)
    {
        UserCopy.Flush();
        FsShim.Op(M12.Abi.SyscallABI.VOP_SIGNAL, pid, RequestContext.SeqOf(pid), sig, 0, 0, 0);
    }
}

/// <summary>Errno and credentials of the client being served.</summary>
public static class Capability
{
    public const int EPERM = M12.Abi.SyscallABI.EPERM;
    public const int ENOENT = M12.Abi.SyscallABI.ENOENT;
    public const int ESRCH = M12.Abi.SyscallABI.ESRCH;
    public const int EINTR = M12.Abi.SyscallABI.EINTR;
    public const int EBADF = M12.Abi.SyscallABI.EBADF;
    public const int EIO = M12.Abi.SyscallABI.EIO;
    public const int EAGAIN = M12.Abi.SyscallABI.EAGAIN;
    public const int ENOMEM = M12.Abi.SyscallABI.ENOMEM;
    public const int EFAULT = M12.Abi.SyscallABI.EFAULT;
    public const int EACCES = M12.Abi.SyscallABI.EACCES;
    public const int EBUSY = M12.Abi.SyscallABI.EBUSY;
    public const int ENODEV = M12.Abi.SyscallABI.ENODEV;
    public const int EEXIST = M12.Abi.SyscallABI.EEXIST;
    public const int ENOTDIR = M12.Abi.SyscallABI.ENOTDIR;
    public const int EISDIR = M12.Abi.SyscallABI.EISDIR;
    public const int EINVAL = M12.Abi.SyscallABI.EINVAL;
    public const int EMFILE = M12.Abi.SyscallABI.EMFILE;
    public const int EFBIG = M12.Abi.SyscallABI.EFBIG;
    public const int ENOSPC = M12.Abi.SyscallABI.ENOSPC;
    public const int ENFILE = M12.Abi.SyscallABI.ENFILE;
    public const int ENAMETOOLONG = M12.Abi.SyscallABI.ENAMETOOLONG;
    public const int ESPIPE = M12.Abi.SyscallABI.ESPIPE;
    public const int EPIPE = M12.Abi.SyscallABI.EPIPE;
    public const int ENOSYS = M12.Abi.SyscallABI.ENOSYS;
    public const int ENOTEMPTY = M12.Abi.SyscallABI.ENOTEMPTY;
    public const int EOVERFLOW = M12.Abi.SyscallABI.EOVERFLOW;
    public const int CAP_DAC_OVERRIDE = M12.Abi.SyscallABI.CAP_DAC_OVERRIDE;

    public static int Fail(int code)
    {
        if (FsShim.Local != 0)
        {
            RPCServer.Errno = code;
            return -1;
        }
        RequestContext.SetErrno(RequestContext.Cur, code);
        return -1;
    }

    public static int FailFor(int pid, int code)
    {
        if (FsShim.Local != 0)
        {
            RPCServer.Errno = code;
            return -1;
        }
        RequestContext.SetErrno(pid, code);
        return -1;
    }

    public static int GetEuid(int pid)
    {
        if (pid == RequestContext.Cur)
            return RequestContext.CurEuid;
        return FsShim.Query(M12.Abi.SyscallABI.VQ_EUID, pid, 0);
    }

    public static int Has(int pid, int cap)
    {
        int uid;
        int caps;
        if (pid == RequestContext.Cur)
        {
            uid = RequestContext.CurUid;
            caps = RequestContext.CurCaps;
        }
        else
        {
            uid = FsShim.Query(M12.Abi.SyscallABI.VQ_UID, pid, 0);
            caps = FsShim.Query(M12.Abi.SyscallABI.VQ_CAPS, pid, 0);
        }
        if (uid == 0)
            return 1;
        if ((caps & cap) != 0)
            return 1;
        return 0;
    }
}

/// <summary>
/// Client memory. Byte-at-a-time callers (directory listings, FAT reads
/// and writes) are batched: consecutive WriteU8ToUser bytes are combined
/// into one VOP_COPYOUT, ReadU8FromUser reads ahead to the end of the
/// page. Both are flushed / dropped before anything else touches a client
/// and before every reply - nothing is ever answered with data still here.
/// </summary>
public static class UserCopy
{
    public const int OK = 0;
    public const int FAULT = -1;
    public const int TOOLONG = -2;

    private const int CHUNK = 4096;
    private static nint wcBuf;
    private static int wcPid;
    private static long wcStart;            // client addresses: 64 bits (step 4.4)
    private static int wcLen;
    private static nint rcBuf;
    private static int rcPid;
    private static long rcStart;
    private static int rcLen;

    public static void Init()
    {
        wcBuf = (nint)FsMem.AllocFrame();
        rcBuf = (nint)FsMem.AllocFrame();
        wcLen = 0;
        rcLen = 0;
    }

    /// <summary>Push combined bytes out (and forget the read-ahead).</summary>
    public static void Flush()
    {
        if (FsShim.Local != 0)
            return;
        rcLen = 0;
        if (wcLen == 0)
            return;
        int n = wcLen;
        wcLen = 0;
        FsShim.Op(M12.Abi.SyscallABI.VOP_COPYOUT, wcPid, RequestContext.SeqOf(wcPid), wcBuf, wcStart, n, 0);
    }

    private static int Res(int r)
    {
        if (r == 0)
            return OK;
        return FAULT;
    }

    public static int CopyToProcess(int pid, long userDst, long localSrc, int len)
    {
        if (len == 0)
            return OK;
        Flush();
        return Res(FsShim.Op(M12.Abi.SyscallABI.VOP_COPYOUT, pid, RequestContext.SeqOf(pid), localSrc, userDst, len, 0));
    }

    public static int CopyFromProcess(int pid, long localDst, long userSrc, int len)
    {
        if (len == 0)
            return OK;
        Flush();
        return Res(FsShim.Op(M12.Abi.SyscallABI.VOP_COPYIN, pid, RequestContext.SeqOf(pid), userSrc, localDst, len, 0));
    }

    public static int CopyToUser(long userDst, long localSrc, int len)
    {
        if (FsShim.Local != 0)
            return LocalCopy(userDst, localSrc, len, 1);
        return CopyToProcess(RequestContext.Cur, userDst, localSrc, len);
    }

    public static int CopyFromUser(long localDst, long userSrc, int len)
    {
        if (FsShim.Local != 0)
            return LocalCopy(localDst, userSrc, len, 0);
        return CopyFromProcess(RequestContext.Cur, localDst, userSrc, len);
    }

    public static int WriteU8ToUser(long userPtr, int b)
    {
        if (FsShim.Local != 0)
        {
            if (RPCServer.InData((nint)userPtr, 1) == 0)
                return FAULT;
            FsMem.WriteU8(userPtr, b);
            RPCServer.Wrote((nint)userPtr, 1);
            return OK;
        }
        int pid = RequestContext.Cur;
        rcLen = 0;
        if (wcLen > 0 && (pid != wcPid || userPtr != wcStart + wcLen || wcLen >= CHUNK))
            Flush();
        if (wcLen == 0)
        {
            wcPid = pid;
            wcStart = userPtr;
        }
        FsMem.WriteU8(wcBuf + wcLen, b);
        wcLen = wcLen + 1;
        return OK;
    }

    public static int ReadU8FromUser(long userPtr)
    {
        if (FsShim.Local != 0)
        {
            if (RPCServer.InData((nint)userPtr, 1) == 0)
                return -1;
            return FsMem.ReadU8(userPtr);
        }
        int pid = RequestContext.Cur;
        if (rcLen > 0 && pid == rcPid && userPtr >= rcStart && userPtr < rcStart + rcLen)
            return FsMem.ReadU8(rcBuf + (userPtr - rcStart));
        Flush();
        // Read ahead to the end of the page (never into the next one: it
        // may not be mapped although this byte is).
        int n = 4096 - (int)(userPtr & 4095);
        if (n > 512)
            n = 512;
        if (FsShim.Op(M12.Abi.SyscallABI.VOP_COPYIN, pid, RequestContext.SeqOf(pid), userPtr, rcBuf, n, 0) != 0)
        {
            // The read-ahead may run past the end of the client's window (a
            // buffer that ends at its program break).
            // Shrink it (512 -> 64 -> 8 -> 1) rather than going byte by byte.
            int ok = 0;
            while (ok == 0 && n > 1)
            {
                n = n / 8;
                if (n < 1)
                    n = 1;
                if (FsShim.Op(M12.Abi.SyscallABI.VOP_COPYIN, pid, RequestContext.SeqOf(pid), userPtr, rcBuf, n, 0) == 0)
                    ok = 1;
            }
            if (ok == 0)
                return -1;
        }
        rcPid = pid;
        rcStart = userPtr;
        rcLen = n;
        return FsMem.ReadU8(rcBuf);
    }

    public static int WriteU32ToUser(long userPtr, int value)
    {
        nint s = FsShim.Scratch();
        FsMem.WriteU32(s, value);
        return CopyToUser(userPtr, s, 4);
    }

    public static int WriteU64ToUser(long userPtr, long value)
    {
        nint s = FsShim.Scratch();
        FsMem.WriteU32(s, (int)value);
        FsMem.WriteU32(s + 4, (int)(value >> 32));
        return CopyToUser(userPtr, s, 8);
    }

    public static long ReadU64FromUser(long userPtr)
    {
        nint s = FsShim.Scratch();
        if (CopyFromUser(s, userPtr, 8) != OK)
            return 0;
        long lo = (long)(uint)FsMem.ReadU32(s);
        long hi = (long)FsMem.ReadU32(s + 4);
        return lo | (hi << 32);
    }

    // FsShim.Local: one side is the RPC data window (toUser: the
    // destination), the other this process's own memory. The window is in
    // the high window (the shm window): the address whole.
    private static int LocalCopy(long dst, long src, int len, int toUser)
    {
        if (len <= 0)
            return OK;
        if (toUser != 0)
        {
            if (RPCServer.InData((nint)dst, len) == 0)
                return FAULT;
            FsMem.Copy(dst, src, len);
            RPCServer.Wrote((nint)dst, len);
            return OK;
        }
        if (RPCServer.InData((nint)src, len) == 0)
            return FAULT;
        FsMem.Copy(dst, src, len);
        return OK;
    }

    /// <summary>Length of the client's C string at userSrc (<= 4095), or FAULT.</summary>
    public static int StrLenUser(long userSrc)
    {
        if (FsShim.Local != 0)
        {
            int k = 0;
            while (k < 4095 && FsMem.ReadU8(userSrc + k) != 0)
                k = k + 1;
            return k;
        }
        Flush();
        nint s = RequestContext.StrBuf();
        int n = FsShim.Op(M12.Abi.SyscallABI.VOP_STRIN, RequestContext.Cur, RequestContext.SeqOf(RequestContext.Cur), userSrc, s, 4096, 0);
        if (n < 0)
            return FAULT;
        return n;
    }

    /// <summary>A path byte: paths always arrive copied into this
    /// process (the request record) - never read from the client.</summary>
    public static int PathByte(nint addr)
    {
        if (addr <= 0)
            return 0;
        return FsMem.ReadU8(addr);
    }
}

/// <summary>Client pointer checks (the kernel resolves COW for a writable
/// buffer, in the client's own address space).</summary>
public static class UserAccess
{
    private static int Check(long ptr, int len, int kind)
    {
        if (FsShim.Local != 0)
            return 1;
        UserCopy.Flush();
        return FsShim.Op(M12.Abi.SyscallABI.VOP_CHECK, RequestContext.Cur, RequestContext.SeqOf(RequestContext.Cur), ptr, len, kind, 0);
    }

    public static int IsValidUserCString(nint ptr)
    {
        if (FsShim.Local != 0)
            return 1;
        if (RequestContext.IsRecordPath(ptr) != 0)
            return 1;
        return Check(ptr, 0, 2);
    }

    public static int IsValidUserBuffer(long ptr, int len)
    {
        return Check(ptr, len, 0);
    }

    public static int IsValidUserBufferForWrite(long ptr, int len)
    {
        return Check(ptr, len, 1);
    }
}

