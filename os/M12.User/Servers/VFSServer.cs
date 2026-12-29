namespace M12.User;

/// <summary>
/// The VFS server: M12's file system as a user process (microkernel). It
/// owns the ATA driver, the block cache + journal, FAT32 and RamFS, and the
/// whole VFS - per-process fd tables, open file descriptions, inodes,
/// dentries, mounts and pipes. The Magnos EFI loader loads it as boot module 1; the kernel starts
/// it right after init (Process.BootUserland) and forwards every file
/// syscall of every process to it (kernel: Process/ProcessFs.cs).
///
/// One loop: VOP_RECV a record, serve it, VOP_REPLY. A record is
///   VK_REQ    a forwarded syscall (number + args; path arguments already
///             copied into the record by the kernel),
///   VK_EXEC   exec/execv/execve: read the file, hand the image to the
///             kernel (VOP_IMAGE), which re-issues the client's syscall,
///   VK_FORK   clone the parent's fd table into the (held) child,
///   VK_SPAWN  a new process: empty fd table + the inherited fd,
///   VK_EXIT   close every fd of a dead process (pipe EOF/EPIPE),
///   VK_CANCEL a caught signal for a client waiting here (pipe): EINTR.
/// A pipe read/write that has to wait is not answered now (Deferred); the
/// writer/reader/closer that makes it possible answers it later. Client
/// memory is only reached through the kernel, checked per request.
/// </summary>
public static class VFSServer
{
    private static nint rec;         // the request record (VR_SIZE bytes)
    private static nint image;       // exec staging buffer (PART bytes)
    private static int[] stdioSent; // [pid] stdio mask last told to the kernel
    private static int served;
    private static int forkChecks;
    private static int forkBugs;

    // the user image window (the kernel's ElfImage.MaxBytes): program +
    // interpreter; read and staged PART bytes at a time
    private const int IMAGE_MAX = 32768 * 4096;
    private const int PART = 0x100000;

    public static void Main()
    {
        Console.WriteLine("vfs: server up");
        stdioSent = new int[Process.SLOT_LIMIT];
        rec = FsMem.AllocBytes(M12.Abi.SyscallABI.VR_SIZE);
        RequestContext.Init(rec, FsMem.AllocBytes(4096));
        RequestContext.Reply = Reply;
        FsShim.Init();
        if (FsShim.Op(M12.Abi.SyscallABI.VOP_REGISTER, 0, 0, 0, 0, 0, 0) < 0 || rec == 0)
        {
            Console.WriteLine("vfs: not the kernel's file server - exiting");
            Sys.Exit();
        }

        // The file systems are separate servers now (SRV/FAT32.ELF over
        // BLOCK.ELF over SRV/AHCI.ELF and DRV/AHCI.ELF, SRV/RAMFS.ELF): wait for them to come up.
        FatClient.Connect();
        VFS.Initialize();
        Console.WriteLine("vfs: file system mounted");

        while (true)
        {
            int r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_VFS, M12.Abi.SyscallABI.VOP_RECV, rec, 0);
            if (r <= 0)
                continue;
            Serve();
            UserCopy.Flush();
            RequestContext.Cur = -1;
            served = served + 1;
            if ((served & 15) == 0)
                VFS.VerifyFds();
        }
    }

    private static int Field(int off) { return FsMem.ReadU32(rec + off); }
    private static long Field64(int off) { return FsMem.ReadU64(rec + off); }

    private static void Reply(int pid, int value)
    {
        UserCopy.Flush();
        SyncStdio(pid);
        FsShim.Op(M12.Abi.SyscallABI.VOP_REPLY, pid, RequestContext.Seq[pid], value, RequestContext.ErrSet[pid], RequestContext.ErrVal[pid], RequestContext.ReplyAux);
        RequestContext.ErrSet[pid] = 0;
        RequestContext.ReplyAux = 0;
    }

    // The kernel needs to know whether pid's console output is redirected.
    private static void SyncStdio(int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return;
        int m = 0;
        if (RequestContext.Alive[pid] != 0)
            m = VFS.StdioMask(pid);
        if (m != stdioSent[pid])
        {
            stdioSent[pid] = m;
            FsShim.Op(M12.Abi.SyscallABI.VOP_SETSTDIO, pid, 0, m, 0, 0, 0);
        }
    }

    // ---- one record ----

    private static void Serve()
    {
        int kind = Field(M12.Abi.SyscallABI.VR_KIND);
        int pid = Field(M12.Abi.SyscallABI.VR_PID);
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return;
        int seq = Field(M12.Abi.SyscallABI.VR_SEQ);
        // VR_OTHER and VR_X1..X3 are 8 bytes (step 4.9): whole where they
        // carry a client pointer (select's write set, a socket call's
        // arguments), the low half where they carry an int
        long otherW = Field64(M12.Abi.SyscallABI.VR_OTHER);
        int other = (int)otherW;
        RequestContext.CurUid = Field(M12.Abi.SyscallABI.VR_UID);
        RequestContext.CurEuid = Field(M12.Abi.SyscallABI.VR_EUID);
        RequestContext.CurCaps = Field(M12.Abi.SyscallABI.VR_CAPS);
        FatClient.Use(0);                       // the root volume unless a path / file says

        if (kind == M12.Abi.SyscallABI.VK_WRITEBACK)
        {
            VFS.WriteBack(0);                     // no client, no reply
            return;
        }
        if (kind == M12.Abi.SyscallABI.VK_CANCEL)
        {
            // Only a pipe wait is held here; anything else already replied.
            // A write that already put part of its data in the pipe answers
            // that count (POSIX), anything else EINTR.
            int partial = VFS.PipeWaitDone(pid);
            if (seq == RequestContext.Seq[pid] && VFS.DropPipeWait(pid) != 0)
            {
                if (partial > 0)
                    Reply(pid, partial);
                else
                {
                    Capability.FailFor(pid, Capability.EINTR);
                    Reply(pid, -1);
                }
            }
            return;
        }

        RequestContext.Seq[pid] = seq;
        RequestContext.ErrSet[pid] = 0;
        RequestContext.Deferred = 0;

        if (kind == M12.Abi.SyscallABI.VK_CLONE)
        {
            // a thread of `other`: it uses that process's fd table from now on
            RequestContext.Cur = pid;
            VFS.DropPipeWait(pid);
            VFS.DropShare(pid);
            VFS.CloseAllForProcess(pid);    // nothing should be there - a reused pid
            VFS.ShareFiles(pid, other);
            RequestContext.Alive[pid] = 1;
            stdioSent[pid] = -1;
            Reply(pid, 0);
            return;
        }
        if (kind == M12.Abi.SyscallABI.VK_EXIT && VFS.DropShare(pid) != 0)
        {
            // a thread ends: the fds are its process's - nothing is closed
            RequestContext.Cur = pid;
            VFS.DropPipeWait(pid);
            RequestContext.Alive[pid] = 0;
            Reply(pid, 0);
            stdioSent[pid] = 0;
            return;
        }
        if (kind == M12.Abi.SyscallABI.VK_EXIT)
        {
            RequestContext.Cur = pid;
            VFS.DropPipeWait(pid);
            VFS.NetGone(pid);                    // the network service: its sockets fail
            VFS.CloseAllForProcess(pid);
            VFS.TtyOnExit(pid, other);           // other: its Pid
            RequestContext.Alive[pid] = 0;
            Reply(pid, 0);
            stdioSent[pid] = 0;
            return;
        }
        if (kind == M12.Abi.SyscallABI.VK_FORK)
        {
            RequestContext.Cur = other;
            VFS.DropPipeWait(pid);
            VFS.CloseAllForProcess(pid);    // nothing should be there - a reused pid
            VFS.CopyAllFdsForFork(other, pid);
            forkChecks = forkChecks + 1;
            if (VFS.SameFdsAfterFork(other, pid) == 0)
                forkBugs = forkBugs + 1;
            RequestContext.Alive[pid] = 1;
            stdioSent[pid] = -1;            // always tell the kernel once
            Reply(pid, 0);
            return;
        }
        if (kind == M12.Abi.SyscallABI.VK_SPAWN)
        {
            VFS.DropPipeWait(pid);
            VFS.CloseAllForProcess(pid);
            // The pending share belongs to the parent (whoever armed it).
            RequestContext.Cur = other;
            VFS.InheritStdioTty(other, pid);
            VFS.ApplyPendingShare(pid);
            RequestContext.Alive[pid] = 1;
            stdioSent[pid] = -1;
            Reply(pid, 0);
            return;
        }

        if (kind == M12.Abi.SyscallABI.VK_EXECED)
        {
            // execve committed: its FD_CLOEXEC fds go now (LinuxFile.cs)
            RequestContext.Cur = pid;
            VFS.CloseOnExec(pid);
            Reply(pid, 0);
            return;
        }

        RequestContext.Cur = pid;
        RequestContext.Alive[pid] = 1;
        int num = Field(M12.Abi.SyscallABI.VR_NUM);
        // the arguments in 64 bits (step 4.4): a buffer the kernel forwards
        // whole (Syscall.FileBufferArgs) is used as w1..w3; every other
        // argument is an int's sign extension (the kernel refused anything
        // else), so a1..a3 lose nothing
        long w1 = Field64(M12.Abi.SyscallABI.VR_A1);
        long w2 = Field64(M12.Abi.SyscallABI.VR_A2);
        long w3 = Field64(M12.Abi.SyscallABI.VR_A3);
        int a1 = (int)w1;
        int a2 = (int)w2;
        int a3 = (int)w3;
        // Path arguments: the copies in the record, in argument order - their
        // addresses (above 128 GB, step 5) in p1..p3; 0 = that one is no path
        nint p1 = 0;
        nint p2 = 0;
        nint p3 = 0;
        int paths = Field(M12.Abi.SyscallABI.VR_PATHS);
        nint at = rec + M12.Abi.SyscallABI.VR_PATH0;
        if ((paths & 1) != 0)
        {
            p1 = at;
            at = rec + M12.Abi.SyscallABI.VR_PATH1;
        }
        if ((paths & 2) != 0)
        {
            p2 = at;
            at = rec + M12.Abi.SyscallABI.VR_PATH1;
        }
        if ((paths & 4) != 0)
            p3 = at;
        // a path under /SATA or /NVME: that volume is mounted first if it is not yet
        VFS.MaybeMountVol(p1);
        VFS.MaybeMountVol(p2);
        VFS.MaybeMountVol(p3);

        if (kind == M12.Abi.SyscallABI.VK_EXEC)
        {
            ServeExec(pid, p1);
            return;
        }

        int r;
        if (num == M12.Abi.SyscallABI.SYS_PREAD)
        {
            VFS.BeginRequest();
            // the offset travels in VR_OTHER; VR_X1 = PREAD_MAPFILL when the
            // read fills a private file mapping (the cache may serve it)
            VFS.PReadMapFill = Field(M12.Abi.SyscallABI.VR_X1) == M12.Abi.SyscallABI.PREAD_MAPFILL ? 1 : 0;
            r = VFS.PRead(a1, w2, a3, otherW);   // the offset whole
            VFS.PReadMapFill = 0;
        }
        else if (num == M12.Abi.SyscallABI.SYS_PWRITE)
        {
            VFS.BeginRequest();
            r = VFS.PWrite(a1, w2, a3, otherW);
        }
        else if (num == M12.Abi.SyscallABI.SYS_MSYNC)
        {
            VFS.BeginRequest();
            r = VFS.WriteBack(a1);                // msync(MS_SYNC): answered once written
            if (r > 0)
                r = 0;
        }
        else if (num == M12.Abi.SyscallABI.SYS_FDOP)
        {
            VFS.BeginRequest();
            if (a2 == M12.Abi.SyscallABI.FO_POLL || a2 == M12.Abi.SyscallABI.FO_SELECT)
                r = VFS.FdWait(a1, a2, w3, otherW);   // the pollfds / sets whole; FO_SELECT: the write set in VR_OTHER
            else
                r = VFS.FdOp(a1, a2, w3, other);      // FO_STATFS: the buffer whole
        }
        else if (num == M12.Abi.SyscallABI.SYS_PATHAT)
        {
            VFS.BeginRequest();
            r = VFS.PathAt(a1, p2, p3, other);    // mode / rename flags in VR_OTHER
        }
        else if (num == M12.Abi.SyscallABI.SYS_SOCKCALL)
        {
            // the Linux arguments: a2, a3, VR_OTHER, VR_X1..VR_X3 (a1 = the op)
            VFS.BeginRequest();
            r = VFS.SockCall(a1, a2, w3, otherW, Field64(M12.Abi.SyscallABI.VR_X1),
                Field64(M12.Abi.SyscallABI.VR_X2), Field64(M12.Abi.SyscallABI.VR_X3));
        }
        else if (num == M12.Abi.SyscallABI.SYS_NETIO)
            r = VFS.NetIo(a1, w2, a3);           // the buffer whole
        else
            r = Dispatch(num, a1, a2, a3, p1, p2, p3, w1, w2, w3);
        if (RequestContext.Deferred == 0)
            Reply(pid, r);
    }

    /// <summary>exec*: read the program, hand it to the kernel. On success
    /// the kernel re-issues the client's syscall (no reply from here).</summary>
    private static void ServeExec(int pid, nint path)
    {
        if (FatClient.Lookup(path) != 0)
        {
            Capability.Fail(Capability.ENOENT);
            Reply(pid, -1);
            return;
        }
        if (image == 0)
            image = FsMem.AllocBytes(PART);
        if (image == 0)
        {
            Capability.Fail(Capability.ENOMEM);
            Reply(pid, -1);
            return;
        }
        // A #! script: the program is its interpreter (an ELF - a script as
        // interpreter is ENOEXEC, one level as the kernel stages one program);
        // the kernel puts "interp [arg] path" in front of argv (VOP_IMAGE).
        long size64 = FatClient.GetLastSize();
        int mainClus = FatClient.GetLastCluster();
        nint script = ScriptLine(size64, mainClus);
        if (script < 0)
        {
            StageFailed(pid, M12.Abi.SyscallABI.ENOEXEC);
            return;
        }
        if (script > 0)
        {
            if (FatClient.Lookup(script) != 0)
            {
                StageFailed(pid, Capability.ENOENT);
                return;
            }
            size64 = FatClient.GetLastSize();
            mainClus = FatClient.GetLastCluster();
        }
        if (size64 < 64 || size64 > IMAGE_MAX)
        {
            // too short for an ELF header: not an executable (Linux ENOEXEC);
            // larger than the user image window: no room for it
            if (size64 < 64)
                Capability.Fail(M12.Abi.SyscallABI.ENOEXEC);
            else
                Capability.Fail(Capability.ENOMEM);
            Reply(pid, -1);
            return;
        }
        int size = (int)size64;
        int mainVol = FatClient.Cur;             // the program's volume (/SATA: 1, /NVME: 2) - its reads go there
        // The program goes to the kernel in parts (VOP_IMAGEPART - its
        // staged image has no size-limited window); the first part (the
        // ELF and program headers) also names the interpreter.
        nint interpPath = 0;
        int at = 0;
        while (at < size)
        {
            int n = size - at;
            if (n > PART)
                n = PART;
            FatClient.Use(mainVol);
            FatClient.SetTarget(mainClus, size);
            if (FatClient.ReadAtKernel(at, image, n) != n)
            {
                StageFailed(pid, Capability.EIO);
                return;
            }
            if (at == 0)
                interpPath = InterpPath(image, n);
            if (StagePart(pid, image, n, at) != 0)
                return;
            at = at + n;
        }
        // A dynamically linked program: its interpreter (PT_INTERP - the real
        // glibc ld.so) is staged right after it, page-aligned, in the same
        // image; the kernel loads both (Process/ProgramLoad.cs). A missing
        // interpreter is ENOENT, as on Linux.
        int interpOff = 0;
        if (interpPath != 0)
        {
            if (FatClient.Lookup(interpPath) != 0)
            {
                StageFailed(pid, Capability.ENOENT);
                return;
            }
            long isz = FatClient.GetLastSize();
            int iclus = FatClient.GetLastCluster();
            interpOff = (size + 4095) & -4096;
            if (isz < 64 || isz > IMAGE_MAX - interpOff)
            {
                StageFailed(pid, Capability.ENOMEM);
                return;
            }
            int ia = 0;
            while (ia < (int)isz)
            {
                int n = (int)isz - ia;
                if (n > PART)
                    n = PART;
                FatClient.SetTarget(iclus, (int)isz);
                if (FatClient.ReadAtKernel(ia, image, n) != n)
                {
                    StageFailed(pid, Capability.EIO);
                    return;
                }
                if (StagePart(pid, image, n, interpOff + ia) != 0)
                    return;
                ia = ia + n;
            }
            size = interpOff + (int)isz;
        }
        int r = FsShim.Op(M12.Abi.SyscallABI.VOP_IMAGE, pid, RequestContext.Seq[pid], 0, size, interpOff, script);
        if (r == 0)
            return;
        Console.Write("vfs: exec image refused, errno=");
        Console.Write(Sys.Errno());
        Console.WriteLine();
        StageFailed(pid, Capability.ENOMEM);
    }

    // One part of pid's exec image to the kernel: 0, or -1 (replied).
    // EBUSY: another client's image is still staged (it has not run yet) or
    // being staged - let it run, then try again.
    private static int StagePart(int pid, nint src, int len, int off)
    {
        int tries = 0;
        while (tries < 10000)
        {
            int r = FsShim.Op(M12.Abi.SyscallABI.VOP_IMAGEPART, pid, RequestContext.Seq[pid], src, len, off, 0);
            if (r == 0)
                return 0;
            if (Sys.Errno() != M12.Abi.SyscallABI.EBUSY)
            {
                Console.Write("vfs: exec image part refused, errno=");
                Console.Write(Sys.Errno());
                Console.WriteLine();
                break;
            }
            Sys.Yield();
            tries = tries + 1;
        }
        Capability.Fail(Capability.ENOMEM);
        Reply(pid, -1);
        return -1;
    }

    // exec failed after (maybe) staging parts: the kernel drops the image
    // when the client's syscall returns (FsDropImage) or it dies.
    private static void StageFailed(int pid, int errno)
    {
        Capability.Fail(errno);
        Reply(pid, -1);
    }

    private static nint interpBuf;
    private static nint scriptBuf;

    // The file (clus, size64) starts with "#!": its line as "interp\0arg\0"
    // in scriptBuf (Linux binfmt_script: the interpreter is the first word,
    // the rest of the line - trimmed - one argument). 0: not a script; -1: a
    // #! line with no interpreter, or longer than the first 256 bytes.
    private static nint ScriptLine(long size64, int clus)
    {
        if (size64 < 3 || size64 > IMAGE_MAX)
            return 0;
        int n = 256;
        if (size64 < n)
            n = (int)size64;
        FatClient.SetTarget(clus, size64);
        if (FatClient.ReadAtKernel(0, image, n) != n)
            return 0;                                     // the exec path reports the read
        if (FsMem.ReadU8(image) != 35 || FsMem.ReadU8(image + 1) != 33)
            return 0;                                     // not "#!"
        int end = 2;
        while (end < n && FsMem.ReadU8(image + end) != 10)
            end = end + 1;
        if (end == n && n < size64)
            return -1;                                    // no end of line in 256 bytes
        int i = 2;
        while (i < end && IsBlank(FsMem.ReadU8(image + i)) != 0)
            i = i + 1;
        int s = i;
        while (i < end && IsBlank(FsMem.ReadU8(image + i)) == 0)
            i = i + 1;
        if (i == s)
            return -1;                                    // no interpreter
        if (scriptBuf == 0)
            scriptBuf = FsMem.AllocBytes(260);
        int o = 0;
        while (s < i)
        {
            FsMem.WriteU8(scriptBuf + o, FsMem.ReadU8(image + s));
            o = o + 1;
            s = s + 1;
        }
        FsMem.WriteU8(scriptBuf + o, 0);
        o = o + 1;
        while (i < end && IsBlank(FsMem.ReadU8(image + i)) != 0)
            i = i + 1;
        int e = end;
        while (e > i && IsBlank(FsMem.ReadU8(image + e - 1)) != 0)
            e = e - 1;
        while (i < e)
        {
            FsMem.WriteU8(scriptBuf + o, FsMem.ReadU8(image + i));
            o = o + 1;
            i = i + 1;
        }
        FsMem.WriteU8(scriptBuf + o, 0);
        return scriptBuf;
    }

    // space, tab, carriage return
    private static int IsBlank(int c)
    {
        if (c == 32 || c == 9 || c == 13)
            return 1;
        return 0;
    }

    // The PT_INTERP path of an ELF64 image (a local NUL-terminated copy), 0
    // if it has none or is not an ELF the kernel would take (it decides).
    private static nint InterpPath(nint img, int size)
    {
        if (size < 64 || FsMem.ReadU32(img) != 0x464C457F || FsMem.ReadU8(img + 4) != 2)
            return 0;
        if (FsMem.ReadU32(img + 36) != 0)
            return 0;
        int phoff = FsMem.ReadU32(img + 32);
        int phent = FsMem.ReadU32(img + 54) & 0xFFFF;
        int phnum = FsMem.ReadU32(img + 56) & 0xFFFF;
        if (phent < 56 || phnum <= 0 || phnum > 16 || phoff < 0 || phoff > size || phnum * phent > size - phoff)
            return 0;
        int i = 0;
        while (i < phnum)
        {
            nint ph = img + phoff + i * phent;
            if (FsMem.ReadU32(ph) == 3)                       // PT_INTERP
            {
                int off = FsMem.ReadU32(ph + 8);
                int len = FsMem.ReadU32(ph + 32);
                if (FsMem.ReadU32(ph + 12) != 0 || off < 0 || len < 2 || len > 255 || off > size || len > size - off)
                    return 0;
                if (interpBuf == 0)
                    interpBuf = FsMem.AllocBytes(256);
                int k = 0;
                while (k < len)
                {
                    FsMem.WriteU8(interpBuf + k, FsMem.ReadU8(img + off + k));
                    k = k + 1;
                }
                FsMem.WriteU8(interpBuf + len, 0);
                return interpBuf;
            }
            i = i + 1;
        }
        return 0;
    }

    // ---- the file syscalls (formerly the kernel's dispatcher) ----

    // path1..3: the argument's path in the request record, 0 = not a path;
    // buf1 / buf2: arguments 1 and 2 whole - the buffers Syscall.FileBufferArgs
    // forwards in 64 bits (the calls below that use them)
    private static int Dispatch(int number, int arg1, int arg2, int arg3, nint path1, nint path2, nint path3, long buf1, long buf2, long buf3)
    {
        VFS.BeginRequest();
        if (number == M12.Abi.SyscallABI.SYS_OPEN)
            return VFS.OpenEx(path1, arg2);
        if (number == M12.Abi.SyscallABI.SYS_READ)
            return VFS.Read(arg1, buf2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_FWRITE)
            return VFS.Write(arg1, buf2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_CLOSE)
            return VFS.Close(arg1);
        if (number == M12.Abi.SyscallABI.SYS_READDIR)
            return VFS.ReadDir(arg1, buf2, arg3);   // the buffer whole
        if (number == M12.Abi.SyscallABI.SYS_BLK_READ)
            return FatClient.BlkRead(arg1, buf2);    // the buffer whole
        if (number == M12.Abi.SyscallABI.SYS_BLK_WRITE)
            return FatClient.BlkWrite(arg1, buf2);
        if (number == M12.Abi.SyscallABI.SYS_FAT_LIST)
            return VFS.ListDir(0, buf1, arg2);     // the buffers of the FAT test calls whole (step 4.7)
        if (number == M12.Abi.SyscallABI.SYS_FAT_READ)
        {
            // The ABI buffer is 256 bytes whatever the file's size: a buffer
            // that is not writable over all of it is EFAULT (only the bytes
            // read are copied, so a short file would otherwise "succeed").
            if (UserAccess.IsValidUserBufferForWrite(buf2, 256) == 0)
                return Capability.Fail(Capability.EFAULT);
            return FatClient.ReadFile(path1, buf2, 256);
        }
        if (number == M12.Abi.SyscallABI.SYS_FD_INFO)
            return FdInfo(arg1, arg2);
        if (number == M12.Abi.SyscallABI.SYS_MKDIR)
            return VFS.Mkdir(path1);
        if (number == M12.Abi.SyscallABI.SYS_FAT_LIST_DIR)
            return VFS.ListDir(path1, buf2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_FAT_READ_LEN)
            return FatClient.ReadFile(path1, buf2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE)
        {
            VFS.ForgetCachedPath(path1);              // the file is rewritten (truncate + write)
            return FatClient.WriteFile(path1, buf2, arg3);
        }
        if (number == M12.Abi.SyscallABI.SYS_FAT_DELETE)
            return VFS.Unlink(path1);
        if (number == M12.Abi.SyscallABI.SYS_FAT_RMDIR)
            return VFS.Rmdir(path1);
        if (number == M12.Abi.SyscallABI.SYS_RENAME)
            return VFS.Rename(path1, path2);
        if (number == M12.Abi.SyscallABI.SYS_LINK)
            return VFS.Link(path1, path2);
        if (number == M12.Abi.SyscallABI.SYS_MOUNT)
            return VFS.Mount(path1);
        if (number == M12.Abi.SyscallABI.SYS_UNMOUNT)
            return VFS.Unmount(path1);
        if (number == M12.Abi.SyscallABI.SYS_PIPE)
            return VFS.Pipe(buf1);
        if (number == M12.Abi.SyscallABI.SYS_DUP2)
            return VFS.Dup2(arg1, arg2);
        if (number == M12.Abi.SyscallABI.SYS_WRITE)
            return VFS.WriteStdoutCString(buf1);
        if (number == M12.Abi.SyscallABI.SYS_WRITECHAR)
        {
            int c = VFS.WriteStdoutChar(arg1 & 255);
            if (RequestContext.Deferred != 0)
                return 0;
            if (c <= 0)
                return c;              // 0: a full terminal - the stub retries
            return 1;
        }
        if (number == M12.Abi.SyscallABI.SYS_WRITEERR)
            return VFS.WriteStderrCString(buf1);
        // File offsets/sizes are `long` here (a FAT32 file spans
        // 0..4GiB-1). The 32-bit variants never truncate: a result that does
        // not fit eax fails with EOVERFLOW. The *64 variants move the full
        // value through the client's pointer (checked by the kernel).
        if (number == M12.Abi.SyscallABI.SYS_LSEEK)
        {
            // the LAL's lseek: the offset whole in VR_OTHER, the position
            // replied whole (low 32 bits the value, the rest the aux word)
            if (Field(M12.Abi.SyscallABI.VR_X1) == M12.Abi.SyscallABI.LSEEK_WIDE)
            {
                long wpos = VFS.Lseek(arg1, Field64(M12.Abi.SyscallABI.VR_OTHER), arg3, 9223372036854775807L);
                if (wpos < 0)
                    return (int)wpos;
                RequestContext.ReplyAux = (int)(wpos >> 32) | int.MinValue;
                return (int)wpos;
            }
            return (int)VFS.Lseek(arg1, arg2, arg3, 2147483647L);
        }
        if (number == M12.Abi.SyscallABI.SYS_FSTAT)
            return ToAbi32(VFS.Fstat(arg1));
        if (number == M12.Abi.SyscallABI.SYS_STAT)
            return ToAbi32(VFS.Stat(path1));
        if (number == M12.Abi.SyscallABI.SYS_LSEEK64)
        {
            long pos = VFS.Lseek(arg1, UserCopy.ReadU64FromUser(buf2), arg3, 9223372036854775807L);
            if (pos < 0)
                return (int)pos;
            if (UserCopy.WriteU64ToUser(buf2, pos) != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            return 0;
        }
        if (number == M12.Abi.SyscallABI.SYS_FSTAT64)
            return Out64(buf2, VFS.Fstat(arg1));
        if (number == M12.Abi.SyscallABI.SYS_STAT64)
            return Out64(buf2, VFS.Stat(path1));
        if (number == M12.Abi.SyscallABI.SYS_INHERITED_FD)
            return VFS.GetInheritedFd();
        if (number == M12.Abi.SyscallABI.SYS_SET_PENDING_SHARE)
        {
            VFS.SetPendingShare(arg1);
            return 0;
        }
        if (number == M12.Abi.SyscallABI.SYS_CHMOD)
            return VFS.Chmod(path1, arg2);
        if (number == M12.Abi.SyscallABI.SYS_STAT_MODE)
            return VFS.StatMode(path1);
        if (number == M12.Abi.SyscallABI.SYS_PATHOP)
            return VFS.PathOp(path1, arg2, buf3);          // FO_STATFS: the buffer whole (step 4.10)
        if (number == M12.Abi.SyscallABI.SYS_FCHDIR)
            return VFS.Fchdir(arg1);
        if (number == M12.Abi.SyscallABI.SYS_CHDIR)
            return VFS.ChdirCheck(path1);
        if (number == M12.Abi.SyscallABI.SYS_FAT_VERIFY)
            return FatVerify(arg1, path2, path3);
        if (number == M12.Abi.SyscallABI.SYS_FAT_CRASH)
            return FatCrash(arg1, arg2, buf2);
        if (number == M12.Abi.SyscallABI.SYS_TTY)
            return VFS.TtyCtl(arg1, arg2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_STAT_LINUX)
            return VFS.StatLinux(path1, buf2);
        if (number == M12.Abi.SyscallABI.SYS_OPENAT)
            return VFS.OpenAt(arg1, path2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_FSTATAT)
            return VFS.FstatAt(arg1, path2, buf3);         // the stat buffer whole (step 4.10)
        if (number == M12.Abi.SyscallABI.SYS_PIPE2)
            return VFS.Pipe2(buf1, arg2);
        if (number == M12.Abi.SyscallABI.SYS_GETDENTS64)
            return VFS.GetDents64(arg1, buf2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_FCNTL)
            return VFS.Fcntl(arg1, arg2, arg3);
        if (number == M12.Abi.SyscallABI.SYS_FSTAT_LINUX)
            return VFS.FstatLinux(arg1, buf2);
        return Capability.Fail(Capability.ENOSYS);
    }

    private static int ToAbi32(long v)
    {
        if (v > 2147483647L)
            return Capability.Fail(Capability.EOVERFLOW);
        return (int)v;
    }

    private static int Out64(long userPtr, long v)
    {
        if (v < 0)
            return (int)v;
        if (UserCopy.WriteU64ToUser(userPtr, v) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return 0;
    }

    // SYS_FD_INFO; what 6/7 = the server's own fork check (VK_FORK clones
    // checked against the parent / differences found).
    private static int FdInfo(int fd, int what)
    {
        if (what == 6)
            return forkChecks;
        if (what == 7)
            return forkBugs;
        return VFS.FdInfo(fd, what);
    }

    /// <summary>SYS_FAT_CRASH: crash-consistency test hooks.</summary>
    private static int FatCrash(int what, int n, long nw)
    {
        if (what == 0)
        {
            if (n < 0)
                return Capability.Fail(Capability.EINVAL);
            DiskTestClient.ArmPowerCut(n);
            return 0;
        }
        if (what == 1)
            return FatClient.Remount();
        if (what == 2)
            return DiskTestClient.CutWrites();
        if (what == 3)
            return DiskTestClient.PowerLost();
        if (what == 4)
            return FatClient.OrphansFinished();
        // 5 / 6: FAT32.ELF crashes / hangs at its next call (the call after
        // this one) - VFS must return EIO, restart it and carry on. 7: how
        // many times VFS re-established FAT32.ELF after a lost call.
        // (6 with n 1, `test all`: given up at a shorter limit.)
        if (what == 5 || what == 6)
        {
            int set = FatClient.Fault(what - 4);
            if (what == 6 && n == 1 && set == 0)
                FatClient.GiveUpSooner();
            return set;
        }
        if (what == 7)
            return FatClient.Restarts;
        if (what == 8)
            return SvcProbe();
        // 9: FAT32.ELF's transactions commit as if they held n slots (0 =
        // all): a 2 MB write commits early, as a ~16 MB one would (mark p)
        if (what == 9)
            return FatClient.TxLimit(n);
        // 10: the disk driver writes and reads back the sectors past LBA28
        // (`test lba48`; n: server << 16 | unit << 8, 0 = the volume's disk); 11:
        // its state word n (5: LBA48, 1 / 4: sector count)
        if (what == 10)
            return DiskTestClient.HighTest(n >> 16, (n >> 8) & 255);
        if (what == 11)
            return (n >> 16) != 0 ? DiskTestClient.StateOf(n >> 16, (n >> 8) & 255, n & 255) : DiskTestClient.State(n);
        // 12: the ATA driver fails the k-th read (n = k) or write / flush
        // (n = 1 << 24 | k) from now, once (`test fserr`); 13: how many it failed
        if (what == 12)
            return DiskTestClient.FailIo((n >> 24) & 255, n & 0xFFFFFF);
        if (what == 13)
            return DiskTestClient.Failures(n);
        // 14: FAT32.ELF's corruption marks (n 0) / read-failure marks (n 1) so
        // far - `test fserr` B: a read that fails is EIO, never "corrupt"
        if (what == 16)
            return VFS.DropCaches();              // `test fserr` F: unheld dentries + inode metadata (admin)
        if (what == 14)
            return FatClient.ErrMarks(n);
        // 17: the disk driver's recovery cases (`test ahci`, `test nvme`; n 1: the USB
        // disk's endpoint that does not stop); 18: its
        // process crashes and comes back (n 1: in a recovery); 19: a command that
        // hangs (n 1: the device stays down, 2: a reset frees it). Bits 16 and up of
        // n: the disk server (SVC_DISK, SVC_NVME_DISK) - 0 = the volume's; a disk
        // that does not hold the volume is tested too (11 likewise: its state)
        if (what == 17)
            return DiskTestClient.RecoveryTest(n >> 16, (n >> 8) & 255, n & 255);
        if (what == 18)
            return DiskTestClient.DriverCrash(n & 255, n >> 16, (n >> 8) & 255);
        if (what == 19)
            return DiskTestClient.DriverHang(n & 255, n >> 16, (n >> 8) & 255);
        // 20: RAMFS.ELF crashes at its next call (`test vfscontract`); 21: files
        // on the FAT volume kept only by their open fds
        if (what == 20)
            return RamClient.Fault();
        if (what == 21)
            return FatClient.OrphanCount();
        if (what == 22)
            return VFS.OrphansFreed;                  // such files freed by the walk after a mount
        // 23: the empty file /VCZE.TXT (n 0) or /VCZF.TXT (n 1) loses its cluster -
        // another system's empty file (`test vfscontract`; a name of its own: a
        // hook's argument is not a path the kernel copied in); 24: walks of those kept files a
        // read failure stopped (`test fserr` G)
        if (what == 23)
            return VFS.TestUnadopt(n == 0 ? Sys.StrPtr("/VCZE.TXT") : Sys.StrPtr("/VCZF.TXT"));
        if (what == 24)
            return VFS.OrphanWalkFailures;
        // 25: the n-th read of FAT32's directory of those files fails (n | 1 << 16:
        // found again first); 26: the walk now (VFS.ReconcileOrphans): freed
        if (what == 25)
            return FatClient.TestOrphanFail(n & 0xFFFF, (n >> 16) & 1);
        if (what == 26)
            return VFS.WalkOrphansNow();
        // 27: FAT32 finds no free cluster (n bit 0) and an earlier call's
        // read-failure mark is left (bit 1) - `test vfscontract`: ENOSPC stays ENOSPC
        if (what == 27)
            return FatClient.TestFull(n & 1, (n >> 1) & 1);
        // 28: an RPC channel's first step (RPCClient.Channel) fails - the server's
        // shm attaches all taken - and is retried, in FAT32.ELF (RPCClient.ChannelRetryTest;
        // run there, not here: this server's own channels are its clients) - `test vfscontract`
        if (what == 28)
            return FatClient.TestChannel();
        // 29: this server's free shm attach slots (RPCClient.AttachSlotsFree: | 256 =
        // exact) - a new channel (a new driver) needs one; `test vfscontract`, `test all`
        // 30: the socket table's own checks (VFS.SockSelfTest: a fetch that
        // fails keeps the commands; the service gone empties accept queues),
        // n = a buffer of the caller's for the good fetch - `test sock`
        if (what == 30)
            return VFS.SockSelfTest(nw);       // the buffer whole (Syscall.VfsWideArgs)
        if (what == 29)
            return RPCClient.AttachSlotsFree();
        // 31: the disk server BLOCK.ELF uses for the volume (SVC_DISK: the AHCI
        // disk, SVC_NVME_DISK: the NVMe one), 0 or less: none (a RAM disk) -
        // `test ahci` and `test nvme` run on their own disk only
        if (what == 31)
            return DiskTestClient.VolumeDisk();
        // 32: sectors at unaligned places written and read back, the disk's area put
        // back (DiskServer.RwTest: a 4 KB-block disk's 512e path); n >> 16 the disk server
        if (what == 32)
            return DiskTestClient.RwTest(n >> 16, (n >> 8) & 255);
        if (what == 33)
            return DiskTestClient.UnitTest(n >> 16, (n >> 8) & 255, n & 255);
        // 34: vectors (READV / WRITEV) on the disk server n >> 16, unit n >> 8 & 255;
        // n & 1: queued (NCQ) or not
        if (what == 34)
            return DiskTestClient.VecTest(n >> 16, (n >> 8) & 255, n & 255);
        // 35: `test diskperf` - workload n & 255 (64 + k: its figure k) on the disk
        // server n >> 16, unit n >> 8 & 255
        if (what == 35)
            return DiskTestClient.Perf(n >> 16, (n >> 8) & 255, n & 255);
        // 36: the secondary volumes (`test volfs`, `test vfscontract`; MountManager.VolState):
        // n = what | vol << 8 - 0 its channel connected (it holds one of this
        // process's shm attach slots), 1 times mounted, 2 mounted now, 3 / 4 its
        // servers' pids; what 5: how many secondary channels are connected
        if (what == 36)
            return VFS.VolState(n);
        // 37: the disk driver's number `what` (DrvOps.STATS) for disk `unit` of
        // disk server svc (n = svc << 16 | unit << 8 | what; `test usbhub`)
        if (what == 37)
            return DiskTestClient.DrvStats(n >> 16, (n >> 8) & 255, n & 255);
        // 38: the root volume's partition table (`test gpt`): BLOCK.ELF's
        // BlockDevice.TableKind | PartIndex << 8, asked through FAT32.ELF
        if (what == 38)
            return FatClient.BlockTable();
        // 39: the root volume's FAT serial, n 0 low / 1 high 16 bits, read by
        // FAT32.ELF from the volume it mounted (`test usbhub`: the loader's root=)
        if (what == 39)
            return FatClient.VolSerial(n & 1);
        return Capability.Fail(Capability.EINVAL);
    }

    private static int probePort = -1;

    /// <summary>SYS_FAT_CRASH 8 (`test caps`): the registry refuses a port that
    /// is not the caller's own - this server tries FAT32.ELF's port for an
    /// alarm, a death watch and a registration (each must be EPERM, or one
    /// server could have the kernel post forged notices into another's
    /// port), then an alarm on its own port (must work). Failures counted.</summary>
    private static int SvcProbe()
    {
        int bad = 0;
        int foreign = SVC.Lookup(M12.Abi.SyscallABI.SVC_FAT32);
        if (foreign < 0)
            return 100;
        if (SVC.Alarm(foreign, 5000, 1) != -1 || Sys.Errno() != M12.Abi.SyscallABI.EPERM)
            bad = bad + 1;
        if (SVC .Watch(M12.Abi.SyscallABI.SVC_RAMFS, foreign) != -1 || Sys.Errno() != M12.Abi.SyscallABI.EPERM)
            bad = bad + 1;
        if (SVC.Register(foreign) != -1 || Sys.Errno() != M12.Abi.SyscallABI.EPERM)
            bad = bad + 1;
        if (SVC.Alarm(12345, 5000, 1) != -1)                  // no such port
            bad = bad + 1;
        if (probePort < 0)
            probePort = Sys.PortCreate();
        if (SVC.Alarm(probePort, 5000, 1) != 0)
            bad = bad + 1;
        if (SVC.Alarm(probePort, 0, 0) != 0)
            bad = bad + 1;
        return bad;
    }

    /// <summary>SYS_FAT_VERIFY: fsck run / counts / fault injection.</summary>
    private static int FatVerify(int what, nint path1, nint path2)
    {
        if (what == 0)
            return FatClient.Verify(1);
        if (what == 1)
            return FatClient.Verify(0);
        if (what >= 10 && what < 10 + FAT32.FSCK_KINDS)
            return FatClient.FsckCount(what - 10);
        if (what >= 20 && what < 20 + FAT32.FSCK_KINDS)
            return FatClient.FsckInject(what - 20, path1, path2);
        if (what == 30)
            return FatClient.FsckUndo();
        return Capability.Fail(Capability.EINVAL);
    }
}
