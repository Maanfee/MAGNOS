namespace M12.User;

/// <summary>The server side: one service, its allowed clients (by
/// service id - checked against the registry, so only the real VFS / FAT32
/// / BLOCK instance gets in), one call at a time.</summary>
public static class RPCServer
{
    public static nint Base;     // the current caller's channel (high: the shm window)
    public static int Caller;
    public static int Errno;     // set by Capability.Fail while serving (FsShim.Local)
    public static int OutEnd;    // data-window bytes written (UserCopy, FsShim.Local)
    public static int Fault;     // 1 = crash at the next call, 2 = hang (restart tests)
    private static int port;
    private static nint sb;
    private static int[] okId;
    private static int[] cPid;
    private static long[] cBase;
    private static int[] cReply;
    private static int[] cShm;
    private static int cur;
    private static int curSeq;
    // the reply Reply left for Next to send (SYS_PORT_REPLY_RECV)
    private static int pending;              // 1 = there is one
    private static int pendingPort;
    private static int pendingMsg;

    public static void Start(int idA, int idB)
    {
        okId = new int[2];
        cPid = new int[2];
        cBase = new long[2];
        cReply = new int[2];
        cShm = new int[2];
        okId[0] = idA;
        okId[1] = idB;
        cPid[0] = -1;
        cPid[1] = -1;
        sb = Heap.Alloc(16);
        port = Sys.PortCreate();
        if (SVC.Register(port) < 0)
            Console.WriteLine("rpc: not a registered service");
    }

    // The client slot whose service currently runs as pid, or -1.
    private static int Slot(int pid)
    {
        int k = 0;
        while (k < 2)
        {
            if (okId[k] != 0 && pid > 0 && SVC.Pid(okId[k]) == pid)
                return k;
            k = k + 1;
        }
        return -1;
    }

    /// <summary>Block for the next call; returns its op. HELLOs and
    /// messages from anyone but an allowed client are handled / dropped
    /// here.</summary>
    public static int Next()
    {
        // Reply's reply and the wait for the next call in one syscall
        // (SYS_PORT_REPLY_RECV: IPC.PortCall, the send best effort - as the
        // unchecked PortSend before): one kernel entry and one hold of the
        // big kernel lock instead of two. Every server calls Next right
        // after Reply, so the reply leaves no later than it did.
        int m;
        if (pending != 0)
        {
            pending = 0;
            m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_PORT_REPLY_RECV, ((pendingPort & 0xFFFF) << 16) | (port & 0xFFFF), pendingMsg, sb);
        }
        else
            m = Sys.PortRecv(port, sb);
        while (true)
        {
            if (m == -1)
            {
                Sys.Yield();
                m = Sys.PortRecv(port, sb);
                continue;
            }
            int op = Take(m);
            if (op < 0)
            {
                m = Sys.PortRecv(port, sb);      // handled or dropped: the next message
                continue;
            }
            return op;
        }
    }

    /// <summary>Next without the wait, for a driver whose one wait is for its
    /// interrupt, its mailbox and this port at once (SYS_NOTIFY_WAIT flag 2,
    /// NOTIFY_PORT: DRV/XHCI.ELF). The reply Reply left goes out first; then
    /// the next call's op, or -1 when none is queued (HELLOs and others'
    /// messages handled / dropped as by Next).</summary>
    public static int TryNext()
    {
        if (pending != 0)
        {
            pending = 0;
            Sys.PortSend(pendingPort, pendingMsg);
        }
        while (true)
        {
            int m = Sys.PortRecv(port | M12.Abi.SyscallABI.PORT_RECV_NOWAIT, sb);
            if (m == -1)
                return -1;
            int op = Take(m);
            if (op >= 0)
                return op;
        }
    }

    // One message received: a call (its op - it is the current one now), or
    // -1 when it was a HELLO (handled) or anything else (dropped).
    private static int Take(int m)
    {
        int sender = FsMem.ReadU32(sb);
        int k = Slot(sender);
        int t = RPC.Tag(m);
        if (k >= 0 && t == 0x48)
            Hello(k, sender, m & 0xFFFF);
        if (k < 0 || t != 0x43 || cPid[k] != sender || cBase[k] == 0)
            return -1;
        if (Fault == 1)
            FsMem.WriteU32(16, 0);           // injected crash: #PF, the kernel kills us
        if (Fault == 2)
        {
            while (true)                     // injected hang: never answer
            {
                Sys.Recv(sb);
                Sys.Yield();
            }
        }
        cur = k;
        curSeq = m & 0xFFFF;
        Caller = sender;
        Base = (nint)cBase[k];
        Errno = 0;
        OutEnd = 0;
        return RPC.R(Base + RPC.H_OP);
    }

    private static void Hello(int k, int sender, int replyPort)
    {
        // the client sent its shm before the HELLO: that one, by its sender
        // (SYS_RECV_SHM_FROM) - another client's queued ahead of it (two
        // connecting at once), or our own channel's, is not taken for it (it was:
        // the sender check then dropped the HELLO, the client waited its whole
        // timeout and had this server restarted)
        nint addr = Sys.RecvShmFrom(sender, sb + 8, sb + 12);
        if (addr <= 0)
            return;
        if (cBase[k] != 0 && cShm[k] != RPC.R(addr + RPC.H_SHM))
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SHM_DETACH, cShm[k], 0, 0);   // the previous instance's
        cPid[k] = sender;
        cBase[k] = addr;
        cReply[k] = replyPort;
        cShm[k] = RPC.R(addr + RPC.H_SHM);
        Sys.PortSend(replyPort, RPC.MSG_WELCOME);
    }

    public static int Arg(int off)
    {
        return RPC.R(Base + off);
    }

    public static nint Data()
    {
        return Base + RPC.DATA;
    }

    public static nint Path0()
    {
        return Base + RPC.PATH0;
    }

    public static nint Path1()
    {
        return Base + RPC.PATH1;
    }

    public static void State(int word, int v)
    {
        RPC.W(Base + RPC.STATE + word * 4, v);
    }

    /// <summary>1 iff [addr, addr+len) lies in the current data window.</summary>
    public static int InData(nint addr, int len)
    {
        nint d = Base + RPC.DATA;
        if (Base == 0 || len < 0 || addr < d || addr + len > d + RPC.DATA_MAX)
            return 0;
        return 1;
    }

    /// <summary>A UserCopy write landed at [addr, addr+len): track how much
    /// of the data window the reply carries.</summary>
    public static void Wrote(nint addr, int len)
    {
        int end = (int)(addr + len - (Base + RPC.DATA));
        if (end > OutEnd)
            OutEnd = end;
    }

    public static void Reply(int result)
    {
        RPC.W(Base + RPC.H_RES, result);
        RPC.W(Base + RPC.H_ERR, Errno);
        RPC.W(Base + RPC.H_OUT, OutEnd);
        // sent by the next Next, together with its receive (SYS_PORT_REPLY_RECV)
        pendingPort = cReply[cur];
        pendingMsg = RPC.MSG_REPLY | curSeq;
        pending = 1;
    }
}