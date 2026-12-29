namespace M12.User;

/// <summary>
/// Sockets (docs/EN/Sockets.md): an fd backend of the VFS server, like a pipe.
/// The VFS keeps what a process sees - the socket's state, its addresses,
/// a receive and a send buffer, the accept queue, the waiting callers and
/// poll readiness; the network service (SRV/NET.ELF: lwIP) keeps the
/// protocol. They meet through SYS_NETIO, the service's own forwarded
/// calls: NIO_FETCH (the commands waiting for it - NC_* bits per socket),
/// NIO_TXPULL / NIO_RXPUSH (bytes or datagrams out of / into the buffers),
/// NIO_EVENT (connected, an error, the peer's EOF, the interface address),
/// NIO_NEWCONN (an accepted connection gets an id) and NIO_CLOSED (the
/// service is done with an id: its slot is free). The VFS wakes the
/// service with a notification bit (VOP_NETKICK), never a message: the
/// server never waits for it.
///
/// A call that cannot finish now waits like a pipe call - deferred, retried
/// at every change of its socket (SockRetry) - unless the socket is
/// O_NONBLOCK or the call says MSG_DONTWAIT (EAGAIN / EINPROGRESS).
/// IPv4 only (AF_INET), SOCK_STREAM (TCP) and SOCK_DGRAM (UDP).
/// </summary>
public static partial class VFS
{
    public const int BACKEND_SOCK = 7;

    public const int SOCK_LIMIT = 128;
    private const int SOCK_BUF = 16384;           // each of a socket's two buffers
    private const int ACCEPT_MAX = 16;            // the accept queue (listen's backlog is capped to it)
    private const int BLOCK = -1000000;           // an operation's "wait" result (never an errno)

    // Linux constants
    private const int AF_INET = 2, AF_INET6 = 10;
    private const int SOCK_STREAM = 1, SOCK_DGRAM = 2;
    private const int SOCK_NONBLOCK = 0x800, SOCK_CLOEXEC = 0x80000;
    private const int IPPROTO_TCP = 6, IPPROTO_UDP = 17;
    private const int MSG_PEEK = 2, MSG_TRUNC = 0x20, MSG_DONTWAIT = 0x40, MSG_WAITALL = 0x100,
        MSG_NOSIGNAL = 0x4000;
    private const int SOL_SOCKET = 1;
    private const int SO_REUSEADDR = 2, SO_TYPE = 3, SO_ERROR = 4, SO_BROADCAST = 6, SO_SNDBUF = 7,
        SO_RCVBUF = 8, SO_KEEPALIVE = 9, SO_LINGER = 13, SO_REUSEPORT = 15, SO_RCVTIMEO = 20,
        SO_SNDTIMEO = 21, SO_ACCEPTCONN = 30, SO_PROTOCOL = 38, SO_DOMAIN = 39;
    private const int TCP_NODELAY = 1;
    private const int SHUT_RD = 0, SHUT_WR = 1, SHUT_RDWR = 2;

    // state
    private const int SS_NEW = 0, SS_CONNECTING = 1, SS_CONNECTED = 2, SS_LISTEN = 3, SS_DEAD = 4;
    // slot use: free, open (fds point at it), an accepted connection still in
    // its listener's queue, closed by the process (the service finishes it)
    private const int SU_FREE = 0, SU_OPEN = 1, SU_QUEUED = 2, SU_CLOSING = 3;

    private struct SockRecord
    {
        public int Use;
        public int Type;
        public int State;
        public int Err;          // pending error (SO_ERROR; a call reports it once)
        public int PeerEof;      // the peer sends no more
        public int ShutRd;
        public int ShutWr;
        public int Bound;
        public int LocalIp;      // network order, as in sockaddr_in
        public int LocalPort;    // host order
        public int HasPeer;
        public int PeerIp;
        public int PeerPort;
        public int Cmd;          // NC_* bits not yet fetched by the service
        public int Opts;         // NO_* bits
        public int Backlog;
        public int Known;        // the service has heard of it (NC_OPEN sent, or it made it)
        public int RxFull;       // a push did not fit: tell the service when there is room
        public int Waiters;      // callers waiting on it (SockRetry scans only then)
        public long Rx;          // the buffers (SOCK_BUF each; made once per slot, reused)
        public int RxHead;
        public int RxCount;
        public long Tx;
        public int TxHead;
        public int TxCount;
        public int[] Acq;        // the accept queue (listener): socket ids
        public int AcqHead;
        public int AcqCount;
        public int RcvTimeo;     // SO_RCVTIMEO / SO_SNDTIMEO: kept, not enforced yet
        public int SndTimeo;
        public int Linger;
    }

    private static SockRecord[] SockTable;
    private static int SockCap;
    private static int netPid = -1;               // the network service (NIO_REGISTER), -1 none
    private static int netKicked;                 // a NOTIFY_NET is out and not fetched yet
    private static int ifAddr;                    // the interface's address (NE_IFADDR), network order
    private static int nextEphemeral = 49152;
    private static long sockScratch;              // 64 KB: headers, datagrams, records

    // a waiting caller: [pid] socket + 1 (0 none), what, its arguments
    private const int W_RECV = 1, W_SEND = 2, W_ACCEPT = 3, W_CONNECT = 4, W_RECVMSG = 5;
    private static int[] swSock;
    private static int[] swOp;
    private static long[] swBuf;                  // client addresses: 64 bits (step 4.4)
    private static int[] swLen;
    private static int[] swFlags;
    private static long[] swAddr;                 // client addresses: 64 bits (step 4.9)
    private static long[] swAddrLen;
    private static int[] swDone;                  // a send's bytes already queued

    // All or nothing: every table and the scratch buffer are made first,
    // and only then published - SockTable last, the mark of a subsystem that
    // is up. (SockTable was set first: when the scratch buffer could not be
    // had, the next call found SockTable and took the subsystem for ready,
    // with sockScratch 0.) A failure leaves nothing set: the next call tries
    // again from scratch.
    private static int SockInit()
    {
        if (SockTable != null)
            return 1;
        SockRecord[] table = new SockRecord[16];
        int[] a = new int[Process.SLOT_LIMIT];
        int[] b = new int[Process.SLOT_LIMIT];
        long[] c = new long[Process.SLOT_LIMIT];
        int[] d = new int[Process.SLOT_LIMIT];
        int[] e = new int[Process.SLOT_LIMIT];
        long[] g = new long[Process.SLOT_LIMIT];
        long[] h = new long[Process.SLOT_LIMIT];
        int[] k = new int[Process.SLOT_LIMIT];
        if (table == null || a == null || b == null || c == null || d == null || e == null || g == null || h == null || k == null)
            return 0;
        if (sockScratch == 0)
            sockScratch = FsMem.AllocBytes(65536);   // (kept if made: it is a buffer, not the mark)
        if (sockScratch == 0)
            return 0;
        swSock = a;
        swOp = b;
        swBuf = c;
        swLen = d;
        swFlags = e;
        swAddr = g;
        swAddrLen = h;
        swDone = k;
        SockCap = 16;
        SockTable = table;
        return 1;
    }

    private static int SockAlloc()
    {
        int i = 0;
        while (i < SockCap)
        {
            if (SockTable[i].Use == SU_FREE)
                break;
            i = i + 1;
        }
        if (i == SockCap)
        {
            if (SockCap >= SOCK_LIMIT)
                return -1;
            int n = SockCap * 2;
            SockRecord[] t = new SockRecord[n];
            if (t == null)
                return -1;
            int k = 0;
            while (k < SockCap)
            {
                t[k] = SockTable[k];
                k = k + 1;
            }
            SockTable = t;
            SockCap = n;
        }
        if (SockTable[i].Rx == 0)
            SockTable[i].Rx = FsMem.AllocBytes(SOCK_BUF);
        if (SockTable[i].Tx == 0)
            SockTable[i].Tx = FsMem.AllocBytes(SOCK_BUF);
        if (SockTable[i].Rx == 0 || SockTable[i].Tx == 0)
            return -1;
        long rx = SockTable[i].Rx;
        long tx = SockTable[i].Tx;
        int[] acq = SockTable[i].Acq;
        SockTable[i] = new SockRecord();
        SockTable[i].Rx = rx;
        SockTable[i].Tx = tx;
        SockTable[i].Acq = acq;
        return i;
    }

    private static int SockValid(int id)
    {
        if (SockTable == null || id < 0 || id >= SockCap || SockTable[id].Use == SU_FREE)
            return 0;
        return 1;
    }

    // ---- the service ----

    // NC_* bits for the service; one notification until it fetches
    private static void SockKick(int id, int bits)
    {
        SockTable[id].Cmd = SockTable[id].Cmd | bits;
        if (netPid >= 0 && netKicked == 0)
        {
            netKicked = 1;
            FsShim.Op(M12.Abi.SyscallABI.VOP_NETKICK, netPid, 0, 0, 0, 0, 0);
        }
    }

    // a fresh socket: the service makes its protocol control block
    private static void SockAnnounce(int id)
    {
        if (netPid < 0)
            return;
        SockTable[id].Known = 1;
        SockKick(id, M12.Abi.SyscallABI.NC_OPEN);
    }

    /// <summary>SYS_NETIO(op | id &lt;&lt; 8, buf, len) from the network service.</summary>
    public static int NetIo(int a1, long buf, int len)
    {
        if (SockInit() == 0)
            return Capability.Fail(Capability.ENOMEM);
        int pid = Process.GetCurrentId();
        int op = a1 & 255;
        int id = (a1 >> 8) & 0xFFFFFF;
        if (op == M12.Abi.SyscallABI.NIO_REGISTER)
        {
            if (netPid >= 0 && netPid != pid && RequestContext.Alive[netPid] != 0)
                return Capability.Fail(Capability.EBUSY);
            NetGone(netPid);
            netPid = pid;
            netKicked = 0;
            // sockets made before it: the service learns of them now
            int s = 0;
            while (s < SockCap)
            {
                if (SockTable[s].Use == SU_OPEN && SockTable[s].Known == 0)
                    SockAnnounce(s);
                s = s + 1;
            }
            return 0;
        }
        if (pid != netPid)
            return Capability.Fail(Capability.EPERM);
        if (op == M12.Abi.SyscallABI.NIO_FETCH)
            return NetFetch(buf, len);
        if (op == M12.Abi.SyscallABI.NIO_NEWCONN)
            return NetNewConn(id, buf);
        if (SockValid(id) == 0)
            return Capability.Fail(Capability.EBADF);
        if (op == M12.Abi.SyscallABI.NIO_TXPULL)
            return NetTxPull(id, buf, len);
        if (op == M12.Abi.SyscallABI.NIO_RXPUSH)
            return NetRxPush(id, buf, len);
        if (op == M12.Abi.SyscallABI.NIO_EVENT)
            return NetEvent(id, buf);
        if (op == M12.Abi.SyscallABI.NIO_CLOSED)
        {
            if (SockTable[id].Use == SU_CLOSING)
                SockTable[id].Use = SU_FREE;
            else
                SockTable[id].Known = 0;
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    /// <summary>The network service is gone (exit, or a new instance):
    /// every socket it served fails (ENETDOWN) and the closing ones are free.</summary>
    public static void NetGone(int pid)
    {
        if (pid < 0 || pid != netPid || SockTable == null)
            return;
        netPid = -1;
        netKicked = 0;
        int s = 0;
        while (s < SockCap)
        {
            NetGoneSocket(s);
            s = s + 1;
        }
    }

    // One socket of a service that is gone. Queued connections (never
    // accepted) are freed - and a listener's accept queue, which holds only
    // those, is emptied: its ids stayed in it, and once a new socket got one
    // of the freed slots, closing the old listener (SockRelease) dropped
    // that new socket.
    private static void NetGoneSocket(int s)
    {
        if (SockTable[s].Use == SU_CLOSING || SockTable[s].Use == SU_QUEUED)
            SockTable[s].Use = SU_FREE;
        else if (SockTable[s].Use == SU_OPEN)
        {
            SockTable[s].Known = 0;
            SockTable[s].Cmd = 0;
            SockTable[s].AcqCount = 0;
            SockTable[s].AcqHead = 0;
            if (SockTable[s].State != SS_NEW)
            {
                SockTable[s].State = SS_DEAD;
                SockTable[s].Err = M12.Abi.SyscallABI.ENETDOWN;
            }
            SockRetry(s);
        }
    }

    // NIO_FETCH: one NIO_CMD_BYTES record per socket with commands
    private static int NetFetch(long buf, int len)
    {
        netKicked = 0;
        int max = len / M12.Abi.SyscallABI.NIO_CMD_BYTES;
        if (max > 64)
            max = 64;
        int n = 0;
        int s = 0;
        while (s < SockCap && n < max)
        {
            int cmd = SockTable[s].Cmd;
            if (SockTable[s].Use != SU_FREE && cmd != 0)
            {
                long r = sockScratch + n * M12.Abi.SyscallABI.NIO_CMD_BYTES;
                FsMem.WriteU32(r, s);
                FsMem.WriteU32(r + 4, cmd);
                FsMem.WriteU32(r + 8, SockTable[s].Type);
                FsMem.WriteU32(r + 12, SockTable[s].LocalIp);
                FsMem.WriteU32(r + 16, SockTable[s].LocalPort);
                FsMem.WriteU32(r + 20, SockTable[s].PeerIp);
                FsMem.WriteU32(r + 24, SockTable[s].PeerPort);
                FsMem.WriteU32(r + 28, SockTable[s].Backlog | (SockTable[s].Opts << 16));
                n = n + 1;
            }
            s = s + 1;
        }
        // The commands are the service's only once they reached it: a copy
        // that fails leaves every one where it was (they were cleared first:
        // lost, the two sides apart for good). Then exactly what was handed
        // over is cleared.
        if (n > 0 && UserCopy.CopyToUser(buf, sockScratch, n * M12.Abi.SyscallABI.NIO_CMD_BYTES) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        int i = 0;
        while (i < n)
        {
            long r2 = sockScratch + i * M12.Abi.SyscallABI.NIO_CMD_BYTES;
            int id = FsMem.ReadU32(r2);
            SockTable[id].Cmd = SockTable[id].Cmd & ~FsMem.ReadU32(r2 + 4);
            i = i + 1;
        }
        return n;
    }

    /// <summary>`test sock` (SYS_FAT_CRASH 30, CAP_SYS_ADMIN): on records of
    /// its own (real sockets untouched; their commands set aside and put
    /// back): 1 - a fetch whose copy fails (buffer 0x10) keeps the commands,
    /// the next fetch (into ubuf, the caller's) takes exactly them; 2 - the
    /// service gone with a listener's connections still queued: the queue is
    /// emptied, and closing the listener leaves alone a new socket that got
    /// one of their slots. 0, or the step that failed.</summary>
    public static int SockSelfTest(long ubuf)
    {
        int lk = VfsLock();
        int r = SockSelfTestLocked(ubuf);
        VfsUnlock(lk);
        return r;
    }

    private static int SockSelfTestLocked(long ubuf)
    {
        if (SockInit() == 0)
            return 1;
        int[] saved = new int[SockCap];
        int s = 0;
        while (s < SockCap)
        {
            saved[s] = SockTable[s].Cmd;
            SockTable[s].Cmd = 0;
            s = s + 1;
        }
        int bad = 0;
        int d = SockAlloc();
        if (d < 0)
            bad = 2;
        else
        {
            SockTable[d].Use = SU_OPEN;
            SockTable[d].Cmd = M12.Abi.SyscallABI.NC_OPEN;
            if (NetFetch(0x10, 4 * M12.Abi.SyscallABI.NIO_CMD_BYTES) != -1)
                bad = 3;                         // the copy cannot succeed
            else if (SockTable[d].Cmd != M12.Abi.SyscallABI.NC_OPEN)
                bad = 4;                         // its command lost
            else if (NetFetch(ubuf, 4 * M12.Abi.SyscallABI.NIO_CMD_BYTES) != 1 || SockTable[d].Cmd != 0)
                bad = 5;                         // not handed over (or not cleared then)
            SockTable[d].Cmd = 0;
            SockTable[d].Use = SU_FREE;
        }
        // the real sockets' commands back, and the service told again
        int any = 0;
        s = 0;
        while (s < saved.Length && s < SockCap)
        {
            if (s != d)
                SockTable[s].Cmd = SockTable[s].Cmd | saved[s];
            if (s != d && saved[s] != 0)
                any = 1;
            s = s + 1;
        }
        netKicked = 0;
        if (any != 0 && netPid >= 0)
        {
            netKicked = 1;
            FsShim.Op(M12.Abi.SyscallABI.VOP_NETKICK, netPid, 0, 0, 0, 0, 0);
        }
        if (bad != 0)
            return bad;

        // 2: a listener with two connections queued; the service gone
        int l = SockAlloc();
        if (l < 0)
            return 10;
        SockTable[l].Use = SU_OPEN;
        SockTable[l].State = SS_LISTEN;
        SockTable[l].Backlog = 4;
        if (SockTable[l].Acq == null)
            SockTable[l].Acq = new int[ACCEPT_MAX];
        int q1 = SockAlloc();
        if (q1 >= 0)
            SockTable[q1].Use = SU_QUEUED;
        int q2 = SockAlloc();
        if (q2 >= 0)
            SockTable[q2].Use = SU_QUEUED;
        if (q1 < 0 || q2 < 0)
        {
            SockTable[l].Use = SU_FREE;
            if (q1 >= 0) SockTable[q1].Use = SU_FREE;
            return 11;
        }
        SockTable[l].AcqHead = 0;
        SockTable[l].Acq[0] = q1;
        SockTable[l].Acq[1] = q2;
        SockTable[l].AcqCount = 2;
        NetGoneSocket(l);
        NetGoneSocket(q1);
        NetGoneSocket(q2);
        if (SockTable[l].AcqCount != 0)
            bad = 12;
        int fresh = SockAlloc();                 // a new socket: one of the freed slots
        if (fresh < 0)
            bad = 13;
        else
        {
            SockTable[fresh].Use = SU_OPEN;
            SockRelease(l);                      // the old listener closed
            if (SockTable[fresh].Use != SU_OPEN)
                bad = 14;                        // it took the new socket with it
            SockTable[fresh].Use = SU_FREE;
        }
        SockTable[l].Use = SU_FREE;
        return bad;
    }

    // NIO_TXPULL: bytes (a stream) or one datagram (header + bytes) to send
    private static int NetTxPull(int id, long buf, int len)
    {
        int count = SockTable[id].TxCount;
        if (count == 0 || len <= 0)
            return 0;
        int n = count;
        if (SockTable[id].Type == SOCK_DGRAM)
        {
            n = M12.Abi.SyscallABI.NIO_DGRAM_HDR + RingU32(SockTable[id].Tx, SockTable[id].TxHead + 8);
            if (n > len)
                return Capability.Fail(M12.Abi.SyscallABI.EMSGSIZE);
        }
        else if (n > len)
            n = len;
        if (RingToProcess(Process.GetCurrentId(), SockTable[id].Tx, SockTable[id].TxHead, buf, n) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        SockTable[id].TxHead = RingAt(SockTable[id].TxHead + n);
        SockTable[id].TxCount = count - n;
        SockRetry(id);                               // room for waiting senders
        return n;
    }

    // NIO_RXPUSH: received bytes into the buffer (as many as fit), or one
    // datagram (whole, else dropped); the count taken
    private static int NetRxPush(int id, long buf, int len)
    {
        if (len <= 0)
            return 0;
        if (SockTable[id].Use != SU_OPEN && SockTable[id].Use != SU_QUEUED)
            return len;                               // nobody will read it: gone
        if (SockTable[id].ShutRd != 0)
            return len;
        int room = SOCK_BUF - SockTable[id].RxCount;
        int n = len;
        if (SockTable[id].Type == SOCK_DGRAM)
        {
            if (len > room)
                return 0;                             // UDP: dropped
        }
        else if (n > room)
        {
            n = room;
            SockTable[id].RxFull = 1;
        }
        if (n == 0)
            return 0;
        int at = RingAt(SockTable[id].RxHead + SockTable[id].RxCount);
        if (RingFromProcess(Process.GetCurrentId(), SockTable[id].Rx, at, buf, n) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        SockTable[id].RxCount = SockTable[id].RxCount + n;
        SockRetry(id);
        return n;
    }

    // NIO_EVENT: one NE_* record (kind, a, b, c)
    private static int NetEvent(int id, long buf)
    {
        if (UserCopy.CopyFromUser(sockScratch, buf, 16) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        int kind = FsMem.ReadU32(sockScratch);
        int a = FsMem.ReadU32(sockScratch + 4);
        int b = FsMem.ReadU32(sockScratch + 8);
        if (kind == M12.Abi.SyscallABI.NE_IFADDR)
        {
            ifAddr = a;
            return 0;
        }
        if (kind == M12.Abi.SyscallABI.NE_CONNECTED)
        {
            if (SockTable[id].State == SS_CONNECTING || SockTable[id].Type == SOCK_DGRAM)
            {
                if (SockTable[id].Type == SOCK_STREAM)
                    SockTable[id].State = SS_CONNECTED;
                SockTable[id].LocalIp = a;
                SockTable[id].LocalPort = b;
                SockTable[id].Bound = 1;
            }
        }
        else if (kind == M12.Abi.SyscallABI.NE_ERROR)
        {
            SockTable[id].Err = a;
            if (SockTable[id].Type == SOCK_STREAM && SockTable[id].State != SS_NEW)
                SockTable[id].State = SS_DEAD;
        }
        else if (kind == M12.Abi.SyscallABI.NE_EOF)
            SockTable[id].PeerEof = 1;
        else
            return Capability.Fail(Capability.EINVAL);
        SockRetry(id);
        return 0;
    }

    // NIO_NEWCONN: an accepted connection on listener id -> its new id (-1: no room)
    private static int NetNewConn(int id, long buf)
    {
        if (SockValid(id) == 0 || SockTable[id].Use != SU_OPEN || SockTable[id].State != SS_LISTEN)
            return Capability.Fail(Capability.EINVAL);
        if (SockTable[id].AcqCount >= SockTable[id].Backlog)
            return Capability.Fail(Capability.EAGAIN);
        if (UserCopy.CopyFromUser(sockScratch, buf, 16) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        int c = SockAlloc();
        if (c < 0)
            return Capability.Fail(Capability.ENFILE);
        SockTable[c].Use = SU_QUEUED;
        SockTable[c].Type = SOCK_STREAM;
        SockTable[c].State = SS_CONNECTED;
        SockTable[c].Known = 1;
        SockTable[c].HasPeer = 1;
        SockTable[c].PeerIp = FsMem.ReadU32(sockScratch);
        SockTable[c].PeerPort = FsMem.ReadU32(sockScratch + 4);
        SockTable[c].LocalIp = FsMem.ReadU32(sockScratch + 8);
        SockTable[c].LocalPort = FsMem.ReadU32(sockScratch + 12);
        SockTable[c].Bound = 1;
        SockTable[c].Opts = SockTable[id].Opts;
        if (SockTable[id].Acq == null)
            SockTable[id].Acq = new int[ACCEPT_MAX];
        int at = (SockTable[id].AcqHead + SockTable[id].AcqCount) % ACCEPT_MAX;
        SockTable[id].Acq[at] = c;
        SockTable[id].AcqCount = SockTable[id].AcqCount + 1;
        SockRetry(id);
        return c;
    }

    // ---- the buffers (rings of SOCK_BUF bytes) ----

    private static int RingAt(int pos)
    {
        return pos & (SOCK_BUF - 1);
    }

    // ring bytes [at, at + n) <-> process pid's memory, in at most two runs
    private static int RingToProcess(int pid, long ring, int at, long dst, int n)
    {
        int first = SOCK_BUF - at;
        if (first > n)
            first = n;
        if (UserCopy.CopyToProcess(pid, dst, ring + at, first) != UserCopy.OK)
            return UserCopy.FAULT;
        if (n > first && UserCopy.CopyToProcess(pid, dst + first, ring, n - first) != UserCopy.OK)
            return UserCopy.FAULT;
        return UserCopy.OK;
    }

    private static int RingFromProcess(int pid, long ring, int at, long src, int n)
    {
        int first = SOCK_BUF - at;
        if (first > n)
            first = n;
        if (UserCopy.CopyFromProcess(pid, ring + at, src, first) != UserCopy.OK)
            return UserCopy.FAULT;
        if (n > first && UserCopy.CopyFromProcess(pid, ring, src + first, n - first) != UserCopy.OK)
            return UserCopy.FAULT;
        return UserCopy.OK;
    }

    private static int RingU32(long ring, int at)
    {
        int v = 0;
        int i = 0;
        while (i < 4)
        {
            v = v | (FsMem.ReadU8(ring + RingAt(at + i)) << (i * 8));
            i = i + 1;
        }
        return v;
    }

    private static void RingPutU32(long ring, int at, int v)
    {
        int i = 0;
        while (i < 4)
        {
            FsMem.WriteU8(ring + RingAt(at + i), (v >> (i * 8)) & 255);
            i = i + 1;
        }
    }

    // ---- requests (SYS_SOCKCALL) ----

    private static int SockOf(int fd)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return -Capability.EBADF;
        if (OfdTable[ofd].ofdBackend != BACKEND_SOCK)
            return -M12.Abi.SyscallABI.ENOTSOCK;
        return OfdTable[ofd].ofdFile;
    }

    private static int NonBlocking(int fd, int flags)
    {
        if ((flags & MSG_DONTWAIT) != 0)
            return 1;
        int ofd = CurOfd(fd);
        if (ofd >= 0 && (OfdTable[ofd].ofdFlags & M12.Abi.SyscallABI.O_NONBLOCK) != 0)
            return 1;
        return 0;
    }

    /// <summary>SYS_SOCKCALL(op, a, b, c, d, e, f): the Linux call's
    /// arguments in order (a = the fd, or socket's domain).</summary>
    // b..f whole (step 4.9): the Linux call's arguments 2..6 - a pointer as
    // it is, an int argument read as its low half
    public static int SockCall(int op, int a, long b, long c, long d, long e, long f)
    {
        if (SockInit() == 0)
            return Capability.Fail(Capability.ENOMEM);
        int r;
        if (op == M12.Abi.SyscallABI.SK_SOCKET)
            r = SockCreate(a, (int)b, (int)c);
        else
        {
            int id = SockOf(a);
            if (id < 0)
                return Capability.Fail(-id);
            if (op == M12.Abi.SyscallABI.SK_BIND)
                r = SockBind(id, b, (int)c);
            else if (op == M12.Abi.SyscallABI.SK_CONNECT)
                r = SockConnect(a, id, b, (int)c);
            else if (op == M12.Abi.SyscallABI.SK_LISTEN)
                r = SockListen(id, (int)b);
            else if (op == M12.Abi.SyscallABI.SK_ACCEPT)
                r = SockAccept(a, id, b, c, (int)d);
            else if (op == M12.Abi.SyscallABI.SK_SENDTO)
                r = SockSendTo(a, id, b, (int)c, (int)d, e, (int)f);
            else if (op == M12.Abi.SyscallABI.SK_RECVFROM)
                r = SockRecvFrom(a, id, b, (int)c, (int)d, e, f);
            else if (op == M12.Abi.SyscallABI.SK_SENDMSG)
                r = SockSendMsg(a, id, b, (int)c);
            else if (op == M12.Abi.SyscallABI.SK_RECVMSG)
                r = SockRecvMsg(a, id, b, (int)c);
            else if (op == M12.Abi.SyscallABI.SK_SHUTDOWN)
                r = SockShutdown(id, (int)b);
            else if (op == M12.Abi.SyscallABI.SK_GETSOCKNAME || op == M12.Abi.SyscallABI.SK_GETPEERNAME)
                r = SockName(id, op == M12.Abi.SyscallABI.SK_GETPEERNAME ? 1 : 0, b, c);
            else if (op == M12.Abi.SyscallABI.SK_SETSOCKOPT)
                r = SockSetOpt(id, (int)b, (int)c, d, (int)e);
            else if (op == M12.Abi.SyscallABI.SK_GETSOCKOPT)
                r = SockGetOpt(id, (int)b, (int)c, d, e);
            else
                r = -Capability.EINVAL;
        }
        if (r < 0)
            return Capability.Fail(-r);
        return r;
    }

    private static int SockCreate(int domain, int type, int proto)
    {
        if (domain != AF_INET)
            return -M12.Abi.SyscallABI.EAFNOSUPPORT;   // AF_UNIX, AF_INET6, AF_NETLINK, ...
        int flags = type & (SOCK_NONBLOCK | SOCK_CLOEXEC);
        type = type & ~(SOCK_NONBLOCK | SOCK_CLOEXEC);
        if (type != SOCK_STREAM && type != SOCK_DGRAM)
            return -M12.Abi.SyscallABI.EPROTONOSUPPORT;
        if (proto != 0 && !(type == SOCK_STREAM && proto == IPPROTO_TCP) && !(type == SOCK_DGRAM && proto == IPPROTO_UDP))
            return -M12.Abi.SyscallABI.EPROTONOSUPPORT;
        int id = SockAlloc();
        if (id < 0)
            return -Capability.ENFILE;
        int fd = SockFd(id, flags);
        if (fd < 0)
            return fd;
        SockTable[id].Use = SU_OPEN;
        SockTable[id].Type = type;
        SockAnnounce(id);
        return fd;
    }

    // an fd (a new OFD) for socket id; -errno on failure (the slot stays free)
    private static int SockFd(int id, int flags)
    {
        int pid = Process.GetCurrentId();
        int fd = AllocFdFor(pid);
        if (fd < 0)
            return -allocFdErr;
        int ofd = OfdOf(pid, fd);
        OfdTable[ofd].ofdBackend = BACKEND_SOCK;
        OfdTable[ofd].ofdFile = id;
        OfdTable[ofd].ofdPos = 0;
        OfdTable[ofd].ofdFlags = O_RDWR;
        if ((flags & SOCK_NONBLOCK) != 0)
            OfdTable[ofd].ofdFlags = O_RDWR | M12.Abi.SyscallABI.O_NONBLOCK;
        if ((flags & SOCK_CLOEXEC) != 0)
            SetCloexecSlot(FdSlotIndex(pid, fd), 1);
        return fd;
    }

    /// <summary>The last fd of socket id closed (ReleaseOfd).</summary>
    private static void SockRelease(int id)
    {
        if (SockValid(id) == 0)
            return;
        // a listener's queued connections were never accepted: reset them
        while (SockTable[id].AcqCount > 0)
        {
            int c = SockTable[id].Acq[SockTable[id].AcqHead];
            SockTable[id].AcqHead = (SockTable[id].AcqHead + 1) % ACCEPT_MAX;
            SockTable[id].AcqCount = SockTable[id].AcqCount - 1;
            SockDrop(c, M12.Abi.SyscallABI.NC_ABORT);
        }
        int bits = M12.Abi.SyscallABI.NC_CLOSE;
        if (SockTable[id].Linger == 2)
            bits = M12.Abi.SyscallABI.NC_ABORT;      // SO_LINGER with 0 s: a reset
        SockDrop(id, bits);
        SockRetry(id);                               // a thread still waiting on it: EBADF
    }

    private static void SockDrop(int id, int bits)
    {
        SockTable[id].RxCount = 0;
        if (SockTable[id].Known == 0 || netPid < 0)
        {
            SockTable[id].Use = SU_FREE;
            return;
        }
        SockTable[id].Use = SU_CLOSING;
        SockKick(id, bits);
    }

    // sockaddr_in at ptr (len bytes) of the current client -> ip / port
    private static int ReadAddr(long ptr, int len, int dgramUnspec)
    {
        if (len < 2)
            return -Capability.EINVAL;
        int n = len;
        if (n > 16)
            n = 16;
        FsMem.WriteU32(sockScratch, 0);
        if (UserCopy.CopyFromUser(sockScratch, ptr, n) != UserCopy.OK)
            return -Capability.EFAULT;
        int family = FsMem.ReadU8(sockScratch) | (FsMem.ReadU8(sockScratch + 1) << 8);
        if (family == 0 && dgramUnspec != 0)
            return 1;                                  // AF_UNSPEC: dissolve a UDP association
        if (family != AF_INET)
            return -M12.Abi.SyscallABI.EAFNOSUPPORT;
        if (len < 16)
            return -Capability.EINVAL;
        return 0;
    }

    private static int AddrPort() { return (FsMem.ReadU8(sockScratch + 2) << 8) | FsMem.ReadU8(sockScratch + 3); }
    private static int AddrIp() { return FsMem.ReadU32(sockScratch + 4); }

    // sockaddr_in {ip, port} to pid's addr / *addrlen (value-result); NULL addr: nothing
    private static int WriteAddr(int pid, long addr, long addrLen, int ip, int port)
    {
        if (addr == 0)
            return 0;
        if (addrLen == 0)
            return -Capability.EFAULT;
        if (UserCopy.CopyFromProcess(pid, sockScratch + 32, addrLen, 4) != UserCopy.OK)
            return -Capability.EFAULT;
        int have = FsMem.ReadU32(sockScratch + 32);
        if (have < 0)
            return -Capability.EINVAL;
        long s = sockScratch + 40;
        FsMem.WriteU32(s, AF_INET | ((port >> 8) & 255) << 16 | (port & 255) << 24);
        FsMem.WriteU32(s + 4, ip);
        FsMem.WriteU32(s + 8, 0);
        FsMem.WriteU32(s + 12, 0);
        int n = have;
        if (n > 16)
            n = 16;
        if (n > 0 && UserCopy.CopyToProcess(pid, addr, s, n) != UserCopy.OK)
            return -Capability.EFAULT;
        FsMem.WriteU32(sockScratch + 32, 16);
        if (UserCopy.CopyToProcess(pid, addrLen, sockScratch + 32, 4) != UserCopy.OK)
            return -Capability.EFAULT;
        return 0;
    }

    // a local port nobody of this type holds (ephemeral range 49152-65535)
    private static int EphemeralPort(int type)
    {
        int tries = 0;
        while (tries < 16384)
        {
            int p = nextEphemeral;
            nextEphemeral = nextEphemeral + 1;
            if (nextEphemeral > 65535)
                nextEphemeral = 49152;
            if (PortTaken(-1, type, 0, p, 0) == 0)
                return p;
            tries = tries + 1;
        }
        return 0;
    }

    // another socket of this type holds ip:port (reuse: SO_REUSEADDR asked
    // and that one is not listening)
    private static int PortTaken(int self, int type, int ip, int port, int reuse)
    {
        int s = 0;
        while (s < SockCap)
        {
            if (s != self && SockTable[s].Use != SU_FREE && SockTable[s].Type == type
                && SockTable[s].Bound != 0 && SockTable[s].LocalPort == port
                && (ip == 0 || SockTable[s].LocalIp == 0 || SockTable[s].LocalIp == ip))
            {
                if (reuse == 0 || SockTable[s].State == SS_LISTEN || SockTable[s].Use == SU_OPEN && (SockTable[s].Opts & M12.Abi.SyscallABI.NO_REUSEADDR) == 0)
                    return 1;
            }
            s = s + 1;
        }
        return 0;
    }

    // 127.x.x.x, the interface's address or any
    private static int LocalAddrOk(int ip)
    {
        if (ip == 0 || (ip & 255) == 127 || ip == ifAddr)
            return 1;
        return 0;
    }

    private static int SockBind(int id, long addr, int len)
    {
        int r = ReadAddr(addr, len, 0);
        if (r < 0)
            return r;
        if (SockTable[id].Bound != 0)
            return -Capability.EINVAL;
        int ip = AddrIp();
        int port = AddrPort();
        if (LocalAddrOk(ip) == 0)
            return -M12.Abi.SyscallABI.EADDRNOTAVAIL;
        if (port != 0 && port < 1024 && RequestContext.CurUid != 0)
            return -Capability.EACCES;                 // privileged ports: root
        int reuse = (SockTable[id].Opts & M12.Abi.SyscallABI.NO_REUSEADDR) != 0 ? 1 : 0;
        if (port == 0)
            port = EphemeralPort(SockTable[id].Type);
        else if (PortTaken(id, SockTable[id].Type, ip, port, reuse) != 0)
            return -M12.Abi.SyscallABI.EADDRINUSE;
        if (port == 0)
            return -M12.Abi.SyscallABI.EADDRINUSE;
        SockTable[id].LocalIp = ip;
        SockTable[id].LocalPort = port;
        SockTable[id].Bound = 1;
        if (netPid >= 0)
            SockKick(id, M12.Abi.SyscallABI.NC_BIND);
        return 0;
    }

    // an unbound socket gets an ephemeral port before it talks (Linux's autobind)
    private static int AutoBind(int id)
    {
        if (SockTable[id].Bound != 0)
            return 0;
        int port = EphemeralPort(SockTable[id].Type);
        if (port == 0)
            return -M12.Abi.SyscallABI.EADDRINUSE;
        SockTable[id].LocalIp = 0;
        SockTable[id].LocalPort = port;
        SockTable[id].Bound = 1;
        SockKick(id, M12.Abi.SyscallABI.NC_BIND);
        return 0;
    }

    private static int SockConnect(int fd, int id, long addr, int len)
    {
        int r = ReadAddr(addr, len, SockTable[id].Type == SOCK_DGRAM ? 1 : 0);
        if (r < 0)
            return r;
        if (netPid < 0)
            return -M12.Abi.SyscallABI.ENETDOWN;
        if (SockTable[id].Type == SOCK_DGRAM)
        {
            if (r == 1)
            {
                SockTable[id].HasPeer = 0;             // AF_UNSPEC
                SockTable[id].PeerIp = 0;
                SockTable[id].PeerPort = 0;
                return 0;
            }
            int ab = AutoBind(id);
            if (ab < 0)
                return ab;
            SockTable[id].HasPeer = 1;
            SockTable[id].PeerIp = AddrIp();
            SockTable[id].PeerPort = AddrPort();
            // The stack confirms the local address later (NE_CONNECTED);
            // getsockname right after connect must already see it - on 8
            // CPUs it came first (test sock 4.13: 0.0.0.0). The stack picks
            // it the same way (sock.c local_for): the peer itself toward
            // loopback, else the interface's.
            if (SockTable[id].LocalIp == 0)
            {
                if ((SockTable[id].PeerIp & 255) == 127)
                    SockTable[id].LocalIp = SockTable[id].PeerIp;
                else
                    SockTable[id].LocalIp = ifAddr;
            }
            SockKick(id, M12.Abi.SyscallABI.NC_CONNECT);
            return 0;
        }
        int st = SockTable[id].State;
        if (st == SS_CONNECTED)
            return -M12.Abi.SyscallABI.EISCONN;
        if (st == SS_CONNECTING)
            return -M12.Abi.SyscallABI.EALREADY;
        if (st == SS_LISTEN)
            return -M12.Abi.SyscallABI.EISCONN;
        if (st == SS_DEAD)
        {
            // a failed attempt: report it once, then the socket may try again
            if (SockTable[id].Err != 0)
            {
                int e = SockTable[id].Err;
                SockTable[id].Err = 0;
                return -e;
            }
            return -Capability.EINVAL;
        }
        if (AddrPort() == 0 && AddrIp() != 0)
            return -M12.Abi.SyscallABI.ECONNREFUSED;
        int ab2 = AutoBind(id);
        if (ab2 < 0)
            return ab2;
        SockTable[id].HasPeer = 1;
        SockTable[id].PeerIp = AddrIp();
        SockTable[id].PeerPort = AddrPort();
        SockTable[id].State = SS_CONNECTING;
        SockTable[id].Err = 0;
        SockKick(id, M12.Abi.SyscallABI.NC_CONNECT);
        if (NonBlocking(fd, 0) != 0)
            return -M12.Abi.SyscallABI.EINPROGRESS;
        return SockWait(id, W_CONNECT, 0, 0, 0, 0, 0);
    }

    // a connect waiting: done (0), failed (-errno) or still going (BLOCK)
    private static int ConnectDone(int id)
    {
        int st = SockTable[id].State;
        if (st == SS_CONNECTED)
            return 0;
        if (st == SS_CONNECTING)
            return BLOCK;
        int e = SockTable[id].Err;
        SockTable[id].Err = 0;
        if (e == 0)
            e = M12.Abi.SyscallABI.ECONNREFUSED;
        return -e;
    }

    private static int SockListen(int id, int backlog)
    {
        if (SockTable[id].Type != SOCK_STREAM)
            return -M12.Abi.SyscallABI.EOPNOTSUPP;
        int st = SockTable[id].State;
        if (st != SS_NEW && st != SS_LISTEN)
            return -Capability.EINVAL;
        if (netPid < 0)
            return -M12.Abi.SyscallABI.ENETDOWN;
        int ab = AutoBind(id);
        if (ab < 0)
            return ab;
        if (backlog <= 0)
            backlog = 1;
        if (backlog > ACCEPT_MAX)
            backlog = ACCEPT_MAX;
        SockTable[id].Backlog = backlog;
        if (st == SS_LISTEN)
            return 0;
        SockTable[id].State = SS_LISTEN;
        SockKick(id, M12.Abi.SyscallABI.NC_LISTEN);
        return 0;
    }

    private static int SockAccept(int fd, int id, long addr, long addrLen, int flags)
    {
        if ((flags & ~(SOCK_NONBLOCK | SOCK_CLOEXEC)) != 0)
            return -Capability.EINVAL;
        if (SockTable[id].State != SS_LISTEN)
            return -Capability.EINVAL;
        if (SockTable[id].AcqCount == 0)
        {
            if (NonBlocking(fd, 0) != 0)
                return -Capability.EAGAIN;
            // the peer's address pointers where the retry reads them
            // (swAddr / swAddrLen - they went into swBuf / swLen, and a
            // blocking accept never wrote the peer's address)
            return SockWait(id, W_ACCEPT, 0, 0, flags, addr, addrLen);
        }
        return AcceptNow(Process.GetCurrentId(), id, addr, addrLen, flags);
    }

    // the first queued connection becomes an fd of pid (the current client)
    private static int AcceptNow(int pid, int id, long addr, long addrLen, int flags)
    {
        int c = SockTable[id].Acq[SockTable[id].AcqHead];
        int fd = SockFd(c, flags);
        if (fd < 0)
            return fd;
        SockTable[id].AcqHead = (SockTable[id].AcqHead + 1) % ACCEPT_MAX;
        SockTable[id].AcqCount = SockTable[id].AcqCount - 1;
        SockTable[c].Use = SU_OPEN;
        int w = WriteAddr(pid, addr, addrLen, SockTable[c].PeerIp, SockTable[c].PeerPort);
        if (w < 0)
            return w;                                  // the fd stays (Linux: the connection is accepted)
        return fd;
    }

    private static int SockSendTo(int fd, int id, long buf, int len, int flags, long addr, int addrLen)
    {
        if (len < 0)
            return -Capability.EINVAL;
        int pid = Process.GetCurrentId();
        if (SockTable[id].Type == SOCK_DGRAM)
        {
            int ip = SockTable[id].PeerIp;
            int port = SockTable[id].PeerPort;
            if (addr != 0)
            {
                int r = ReadAddr(addr, addrLen, 0);
                if (r < 0)
                    return r;
                ip = AddrIp();
                port = AddrPort();
            }
            else if (SockTable[id].HasPeer == 0)
                return -M12.Abi.SyscallABI.EDESTADDRREQ;
            return DgramSend(pid, fd, id, buf, len, flags, ip, port);
        }
        // a stream: the destination is the connection (EISCONN for another, as Linux)
        swDone[pid] = 0;
        return StreamSend(pid, fd, id, buf, len, flags, 0);
    }

    private static int DgramSend(int pid, int fd, int id, long buf, int len, int flags, int ip, int port)
    {
        if (netPid < 0)
            return -M12.Abi.SyscallABI.ENETDOWN;
        if (len > SOCK_BUF - M12.Abi.SyscallABI.NIO_DGRAM_HDR)
            return -M12.Abi.SyscallABI.EMSGSIZE;
        int ab = AutoBind(id);
        if (ab < 0)
            return ab;
        int need = M12.Abi.SyscallABI.NIO_DGRAM_HDR + len;
        if (SOCK_BUF - SockTable[id].TxCount < need)
        {
            if (NonBlocking(fd, flags) != 0)
                return -Capability.EAGAIN;
            return -M12.Abi.SyscallABI.ENOBUFS;     // UDP does not wait for room
        }
        long tx = SockTable[id].Tx;
        int at = RingAt(SockTable[id].TxHead + SockTable[id].TxCount);
        RingPutU32(tx, at, ip);
        RingPutU32(tx, at + 4, port);
        RingPutU32(tx, at + 8, len);
        if (len > 0 && RingFromProcess(pid, tx, RingAt(at + M12.Abi.SyscallABI.NIO_DGRAM_HDR), buf, len) != UserCopy.OK)
            return -Capability.EFAULT;
        SockTable[id].TxCount = SockTable[id].TxCount + need;
        SockKick(id, M12.Abi.SyscallABI.NC_TX);
        return len;
    }

    // a stream send of pid: what fits now; the rest waits (blocking) -
    // swDone[pid] counts what earlier rounds queued
    private static int StreamSend(int pid, int fd, int id, long buf, int len, int flags, int retry)
    {
        int st = SockTable[id].State;
        if (SockTable[id].Err != 0 && st == SS_DEAD)
        {
            int e = SockTable[id].Err;
            SockTable[id].Err = 0;
            if (swDone[pid] > 0)
                return swDone[pid];
            return -e;
        }
        if (st == SS_CONNECTING)
        {
            // Linux: a send waits for the connection (EAGAIN when it may not wait)
            if (retry != 0)
                return BLOCK;
            if (NonBlocking(fd, flags) != 0)
                return -Capability.EAGAIN;
            return SockWait(id, W_SEND, buf, len, flags, 0, 0);
        }
        if (st != SS_CONNECTED || SockTable[id].ShutWr != 0)
        {
            // never connected, a listener, shut down or gone: EPIPE (+ SIGPIPE), as Linux
            if (swDone[pid] > 0)
                return swDone[pid];
            if ((flags & MSG_NOSIGNAL) == 0)
                Process.DeliverSignalInternal(pid, Signal.SIGPIPE);
            return -Capability.EPIPE;
        }
        int left = len - swDone[pid];
        int room = SOCK_BUF - SockTable[id].TxCount;
        int n = left;
        if (n > room)
            n = room;
        if (n > 0)
        {
            int at = RingAt(SockTable[id].TxHead + SockTable[id].TxCount);
            if (RingFromProcess(pid, SockTable[id].Tx, at, buf + swDone[pid], n) != UserCopy.OK)
            {
                if (swDone[pid] > 0)
                    return swDone[pid];
                return -Capability.EFAULT;
            }
            SockTable[id].TxCount = SockTable[id].TxCount + n;
            swDone[pid] = swDone[pid] + n;
            SockKick(id, M12.Abi.SyscallABI.NC_TX);
        }
        if (swDone[pid] == len)
            return len;
        if (NonBlocking(fd, flags) != 0)
        {
            if (swDone[pid] > 0)
                return swDone[pid];
            return -Capability.EAGAIN;
        }
        if (retry != 0)
            return BLOCK;
        return SockWait(id, W_SEND, buf, len, flags, 0, 0);
    }

    private static int SockRecvFrom(int fd, int id, long buf, int len, int flags, long addr, long addrLen)
    {
        if (len < 0)
            return -Capability.EINVAL;
        int pid = Process.GetCurrentId();
        int r = RecvNow(pid, id, buf, len, flags, addr, addrLen);
        if (r != BLOCK)
            return r;
        if (NonBlocking(fd, flags) != 0)
            return -Capability.EAGAIN;
        return SockWait(id, W_RECV, buf, len, flags, addr, addrLen);
    }

    // a receive of pid now: bytes (0 = EOF), -errno, or BLOCK
    private static int RecvNow(int pid, int id, long buf, int len, int flags, long addr, long addrLen)
    {
        int count = SockTable[id].RxCount;
        if (SockTable[id].Type == SOCK_DGRAM)
        {
            if (count == 0)
            {
                if (SockTable[id].Err != 0)
                {
                    int e = SockTable[id].Err;
                    SockTable[id].Err = 0;
                    return -e;
                }
                if (SockTable[id].ShutRd != 0)
                    return 0;
                return BLOCK;
            }
            long rx = SockTable[id].Rx;
            int head = SockTable[id].RxHead;
            int ip = RingU32(rx, head);
            int port = RingU32(rx, head + 4);
            int dlen = RingU32(rx, head + 8);
            int n = dlen;
            if (n > len)
                n = len;
            if (n > 0 && RingToProcess(pid, rx, RingAt(head + M12.Abi.SyscallABI.NIO_DGRAM_HDR), buf, n) != UserCopy.OK)
                return -Capability.EFAULT;
            int w = WriteAddr(pid, addr, addrLen, ip, port);
            if (w < 0)
                return w;
            if ((flags & MSG_PEEK) == 0)
            {
                int all = M12.Abi.SyscallABI.NIO_DGRAM_HDR + dlen;
                SockTable[id].RxHead = RingAt(head + all);
                SockTable[id].RxCount = count - all;
            }
            if ((flags & MSG_TRUNC) != 0)
                return dlen;                           // the real length
            return n;
        }
        if (SockTable[id].State == SS_LISTEN || SockTable[id].State == SS_NEW)
            return -M12.Abi.SyscallABI.ENOTCONN;
        int open = SockTable[id].PeerEof == 0 && SockTable[id].ShutRd == 0 && SockTable[id].State != SS_DEAD ? 1 : 0;
        if (count == 0)
        {
            if (SockTable[id].Err != 0)
            {
                int e = SockTable[id].Err;
                SockTable[id].Err = 0;
                return -e;
            }
            if (open == 0)
                return 0;                              // EOF
            return BLOCK;
        }
        // MSG_WAITALL: the whole length, unless the stream ends (or the
        // buffer is full - then this part goes, the rest follows)
        if ((flags & MSG_WAITALL) != 0 && (flags & MSG_PEEK) == 0 && count < len && count < SOCK_BUF && open != 0)
            return BLOCK;
        if (len == 0)
            return 0;
        int m = count;
        if (m > len)
            m = len;
        if (RingToProcess(pid, SockTable[id].Rx, SockTable[id].RxHead, buf, m) != UserCopy.OK)
            return -Capability.EFAULT;
        if (SockTable[id].HasPeer != 0)
        {
            int w2 = WriteAddr(pid, addr, addrLen, SockTable[id].PeerIp, SockTable[id].PeerPort);
            if (w2 < 0)
                return w2;
        }
        if ((flags & MSG_PEEK) == 0)
        {
            SockTable[id].RxHead = RingAt(SockTable[id].RxHead + m);
            SockTable[id].RxCount = count - m;
            if (SockTable[id].RxFull != 0)
            {
                SockTable[id].RxFull = 0;
                SockKick(id, M12.Abi.SyscallABI.NC_RXSPACE);
            }
        }
        return m;
    }

    // ---- sendmsg / recvmsg (struct msghdr, 56 bytes; struct iovec, 16) ----

    // msghdr at msg -> name, namelen, the first non-empty iovec (base, len),
    // the total length; -errno for a bad header. Several non-empty iovecs:
    // a datagram is gathered (scratch), a stream sends the first (a short count).
    private static long msgName, msgIov, msgBase;      // client addresses: 64 bits (step 4.9)
    private static int msgNameLen, msgIovLen, msgLen, msgTotal;

    private static int ReadMsg(int pid, long msg)
    {
        if (UserCopy.CopyFromProcess(pid, sockScratch, msg, 56) != UserCopy.OK)
            return -Capability.EFAULT;
        long nameP = (long)(uint)FsMem.ReadU32(sockScratch) | ((long)FsMem.ReadU32(sockScratch + 4) << 32);
        long iovP = (long)(uint)FsMem.ReadU32(sockScratch + 16) | ((long)FsMem.ReadU32(sockScratch + 20) << 32);
        long iovN = (long)(uint)FsMem.ReadU32(sockScratch + 24) | ((long)FsMem.ReadU32(sockScratch + 28) << 32);
        if (nameP < 0 || iovP < 0)
            return -Capability.EFAULT;               // anywhere else: the copies decide
        if (iovN < 0 || iovN > 1024)
            return -M12.Abi.SyscallABI.EMSGSIZE;
        msgName = nameP;
        msgNameLen = FsMem.ReadU32(sockScratch + 8);
        msgIov = iovP;
        msgIovLen = (int)iovN;
        msgBase = 0;
        msgLen = 0;
        msgTotal = 0;
        int i = 0;
        while (i < msgIovLen)
        {
            if (UserCopy.CopyFromProcess(pid, sockScratch, msgIov + i * 16, 16) != UserCopy.OK)
                return -Capability.EFAULT;
            long b = (long)(uint)FsMem.ReadU32(sockScratch) | ((long)FsMem.ReadU32(sockScratch + 4) << 32);
            long l = (long)(uint)FsMem.ReadU32(sockScratch + 8) | ((long)FsMem.ReadU32(sockScratch + 12) << 32);
            if (l < 0 || l > 0x7FFFFFFF || msgTotal + l > 0x7FFFFFFF)
                return -Capability.EINVAL;
            if (l > 0 && b <= 0)
                return -Capability.EFAULT;
            if (l > 0 && msgLen == 0)
            {
                msgBase = b;
                msgLen = (int)l;
            }
            msgTotal = msgTotal + (int)l;
            i = i + 1;
        }
        return 0;
    }

    private static int SockSendMsg(int fd, int id, long msg, int flags)
    {
        int pid = Process.GetCurrentId();
        int r = ReadMsg(pid, msg);
        if (r < 0)
            return r;
        if (SockTable[id].Type == SOCK_STREAM)
        {
            swDone[pid] = 0;
            return StreamSend(pid, fd, id, msgBase, msgLen, flags, 0);
        }
        int ip = SockTable[id].PeerIp;
        int port = SockTable[id].PeerPort;
        if (msgName != 0)
        {
            int ar = ReadAddr(msgName, msgNameLen, 0);
            if (ar < 0)
                return ar;
            ip = AddrIp();
            port = AddrPort();
        }
        else if (SockTable[id].HasPeer == 0)
            return -M12.Abi.SyscallABI.EDESTADDRREQ;
        if (msgTotal == msgLen)
            return DgramSend(pid, fd, id, msgBase, msgLen, flags, ip, port);
        return -M12.Abi.SyscallABI.EMSGSIZE;         // a gathered datagram: not yet
    }

    private static int SockRecvMsg(int fd, int id, long msg, int flags)
    {
        int pid = Process.GetCurrentId();
        int r = RecvMsgNow(pid, id, msg, flags);
        if (r != BLOCK)
            return r;
        if (NonBlocking(fd, flags) != 0)
            return -Capability.EAGAIN;
        return SockWait(id, W_RECVMSG, msg, 0, flags, 0, 0);
    }

    // recvmsg into the first non-empty iovec; msg_namelen, msg_controllen and
    // msg_flags written back
    // The header is written back (msg_namelen, msg_controllen, msg_flags):
    // a header the caller cannot write is EFAULT BEFORE anything is taken
    // off the socket - it was found only after, the data gone and the call
    // reported done. Checked by writing the header back as it is (its own
    // bytes: nothing changes for a writable one).
    private static int RecvMsgNow(int pid, int id, long msg, int flags)
    {
        long hdr = sockScratch + 1024;           // past what ReadMsg's iovec reads use
        if (UserCopy.CopyFromProcess(pid, hdr, msg, 56) != UserCopy.OK
            || UserCopy.CopyToProcess(pid, msg, hdr, 56) != UserCopy.OK)
            return -Capability.EFAULT;
        int r = ReadMsg(pid, msg);
        if (r < 0)
            return r;
        long nameLenAt = msg + 8;
        int n = RecvNow(pid, id, msgBase, msgLen, flags, msgName, msgName != 0 ? nameLenAt : 0);
        if (n == BLOCK || n < 0)
            return n;
        FsMem.WriteU32(sockScratch, 0);
        FsMem.WriteU32(sockScratch + 4, 0);
        if (UserCopy.CopyToProcess(pid, msg + 40, sockScratch, 8) != UserCopy.OK      // msg_controllen = 0
            || UserCopy.CopyToProcess(pid, msg + 48, sockScratch, 4) != UserCopy.OK)  // msg_flags
            return -Capability.EFAULT;           // (unmapped since the check: by another thread)
        return n;
    }

    private static int SockShutdown(int id, int how)
    {
        if (how != SHUT_RD && how != SHUT_WR && how != SHUT_RDWR)
            return -Capability.EINVAL;
        if (SockTable[id].Type == SOCK_STREAM && SockTable[id].State != SS_CONNECTED)
            return -M12.Abi.SyscallABI.ENOTCONN;
        if (how != SHUT_WR)
        {
            SockTable[id].ShutRd = 1;
            SockTable[id].RxCount = 0;
        }
        if (how != SHUT_RD && SockTable[id].ShutWr == 0)
        {
            SockTable[id].ShutWr = 1;
            if (SockTable[id].Type == SOCK_STREAM)
                SockKick(id, M12.Abi.SyscallABI.NC_SHUTWR);
        }
        SockRetry(id);
        return 0;
    }

    private static int SockName(int id, int peer, long addr, long addrLen)
    {
        if (addr == 0)
            return -Capability.EFAULT;
        int pid = Process.GetCurrentId();
        if (peer != 0)
        {
            if (SockTable[id].HasPeer == 0 || (SockTable[id].Type == SOCK_STREAM && SockTable[id].State != SS_CONNECTED))
                return -M12.Abi.SyscallABI.ENOTCONN;
            return WriteAddr(pid, addr, addrLen, SockTable[id].PeerIp, SockTable[id].PeerPort);
        }
        return WriteAddr(pid, addr, addrLen, SockTable[id].LocalIp, SockTable[id].LocalPort);
    }

    private static int OptInt(long val, int len)
    {
        if (val == 0 || len < 4)
            return -Capability.EINVAL;
        if (UserCopy.CopyFromUser(sockScratch, val, 4) != UserCopy.OK)
            return -Capability.EFAULT;
        return 0;
    }

    private static void SetOpt(int id, int bit, int on)
    {
        if (on != 0)
            SockTable[id].Opts = SockTable[id].Opts | bit;
        else
            SockTable[id].Opts = SockTable[id].Opts & ~bit;
        if (SockTable[id].Known != 0)
            SockKick(id, M12.Abi.SyscallABI.NC_OPTS);
    }

    private static int SockSetOpt(int id, int level, int name, long val, int len)
    {
        if (len < 0)
            return -Capability.EINVAL;
        if (level == SOL_SOCKET)
        {
            if (name == SO_LINGER)
            {
                if (val == 0 || len < 8)
                    return -Capability.EINVAL;
                if (UserCopy.CopyFromUser(sockScratch, val, 8) != UserCopy.OK)
                    return -Capability.EFAULT;
                SockTable[id].Linger = 0;
                if (FsMem.ReadU32(sockScratch) != 0)
                    SockTable[id].Linger = FsMem.ReadU32(sockScratch + 4) == 0 ? 2 : 1;
                return 0;
            }
            if (name == SO_RCVTIMEO || name == SO_SNDTIMEO)
            {
                if (val == 0 || len < 16)
                    return -Capability.EINVAL;
                if (UserCopy.CopyFromUser(sockScratch, val, 16) != UserCopy.OK)
                    return -Capability.EFAULT;
                int ms = FsMem.ReadU32(sockScratch) * 1000 + FsMem.ReadU32(sockScratch + 8) / 1000;
                if (name == SO_RCVTIMEO)
                    SockTable[id].RcvTimeo = ms;
                else
                    SockTable[id].SndTimeo = ms;
                return 0;
            }
            int r = OptInt(val, len);
            if (r < 0)
                return r;
            int v = FsMem.ReadU32(sockScratch);
            if (name == SO_REUSEADDR || name == SO_REUSEPORT)
            {
                SetOpt(id, M12.Abi.SyscallABI.NO_REUSEADDR, v);
                return 0;
            }
            if (name == SO_KEEPALIVE)
            {
                SetOpt(id, M12.Abi.SyscallABI.NO_KEEPALIVE, v);
                return 0;
            }
            if (name == SO_BROADCAST || name == SO_SNDBUF || name == SO_RCVBUF)
                return 0;                              // accepted: the buffers are fixed
            return -M12.Abi.SyscallABI.ENOPROTOOPT;
        }
        if (level == IPPROTO_TCP && SockTable[id].Type == SOCK_STREAM)
        {
            int r = OptInt(val, len);
            if (r < 0)
                return r;
            if (name == TCP_NODELAY)
            {
                SetOpt(id, M12.Abi.SyscallABI.NO_NODELAY, FsMem.ReadU32(sockScratch));
                return 0;
            }
            if (name >= 4 && name <= 6)
                return 0;                              // TCP_KEEPIDLE / KEEPINTVL / KEEPCNT
            return -M12.Abi.SyscallABI.ENOPROTOOPT;
        }
        if (level == 0)                                // IPPROTO_IP: TOS, TTL, ... accepted
            return 0;
        return -M12.Abi.SyscallABI.ENOPROTOOPT;
    }

    private static int SockGetOpt(int id, int level, int name, long val, long lenPtr)
    {
        if (val == 0 || lenPtr == 0)
            return -Capability.EFAULT;
        if (UserCopy.CopyFromUser(sockScratch + 64, lenPtr, 4) != UserCopy.OK)
            return -Capability.EFAULT;
        int have = FsMem.ReadU32(sockScratch + 64);
        if (have < 0)
            return -Capability.EINVAL;
        int v;
        if (level == SOL_SOCKET)
        {
            if (name == SO_ERROR)
            {
                v = SockTable[id].Err;
                SockTable[id].Err = 0;
            }
            else if (name == SO_TYPE)
                v = SockTable[id].Type;
            else if (name == SO_REUSEADDR || name == SO_REUSEPORT)
                v = (SockTable[id].Opts & M12.Abi.SyscallABI.NO_REUSEADDR) != 0 ? 1 : 0;
            else if (name == SO_KEEPALIVE)
                v = (SockTable[id].Opts & M12.Abi.SyscallABI.NO_KEEPALIVE) != 0 ? 1 : 0;
            else if (name == SO_SNDBUF || name == SO_RCVBUF)
                v = SOCK_BUF;
            else if (name == SO_ACCEPTCONN)
                v = SockTable[id].State == SS_LISTEN ? 1 : 0;
            else if (name == SO_DOMAIN)
                v = AF_INET;
            else if (name == SO_PROTOCOL)
                v = SockTable[id].Type == SOCK_STREAM ? IPPROTO_TCP : IPPROTO_UDP;
            else
                return -M12.Abi.SyscallABI.ENOPROTOOPT;
        }
        else if (level == IPPROTO_TCP && SockTable[id].Type == SOCK_STREAM && name == TCP_NODELAY)
            v = (SockTable[id].Opts & M12.Abi.SyscallABI.NO_NODELAY) != 0 ? 1 : 0;
        else
            return -M12.Abi.SyscallABI.ENOPROTOOPT;
        FsMem.WriteU32(sockScratch, v);
        int n = have;
        if (n > 4)
            n = 4;
        if (n > 0 && UserCopy.CopyToUser(val, sockScratch, n) != UserCopy.OK)
            return -Capability.EFAULT;
        FsMem.WriteU32(sockScratch + 64, n);
        if (UserCopy.CopyToUser(lenPtr, sockScratch + 64, 4) != UserCopy.OK)
            return -Capability.EFAULT;
        return 0;
    }

    // ---- read / write / poll / close on a socket fd ----

    private static int SockReadFd(int fd, int id, long buf, int len)
    {
        int r = SockRecvFrom(fd, id, buf, len, 0, 0, 0);
        if (r < 0)
            return Capability.Fail(-r);
        return r;
    }

    private static int SockWriteFd(int fd, int id, long buf, int len)
    {
        int r = SockSendTo(fd, id, buf, len, 0, 0, 0);
        if (r < 0)
            return Capability.Fail(-r);
        return r;
    }

    // poll() events of socket id now
    private static int SockReady(int id)
    {
        if (SockValid(id) == 0)
            return POLLNVAL;
        int r = 0;
        int st = SockTable[id].State;
        if (SockTable[id].Err != 0)
            r = r | POLLERR;
        if (st == SS_LISTEN)
        {
            if (SockTable[id].AcqCount > 0)
                r = r | POLLIN;
            return r;
        }
        if (SockTable[id].RxCount > 0 || SockTable[id].ShutRd != 0)
            r = r | POLLIN;
        if (SockTable[id].Type == SOCK_DGRAM)
        {
            if (SOCK_BUF - SockTable[id].TxCount > M12.Abi.SyscallABI.NIO_DGRAM_HDR + 512)
                r = r | POLLOUT;
            return r;
        }
        if (SockTable[id].PeerEof != 0)
            r = r | POLLIN;                            // EOF reads at once (POLLRDHUP not modelled)
        if (st == SS_DEAD)
            r = r | POLLIN | POLLHUP;
        if (st == SS_CONNECTED && SockTable[id].ShutWr == 0 && SockTable[id].TxCount < SOCK_BUF)
            r = r | POLLOUT;
        if (st == SS_DEAD || (SockTable[id].PeerEof != 0 && SockTable[id].ShutWr != 0))
            r = r | POLLHUP;
        return r;
    }

    // ---- waiting ----

    // the current request waits on socket id for `op` (its arguments kept)
    private static int SockWait(int id, int op, long buf, int len, int flags, long addr, long addrLen)
    {
        if (Process.WouldDeadlockIfBlocked() != 0 && netPid < 0)
            return -Capability.EAGAIN;
        int pid = Process.GetCurrentId();
        if (op != W_SEND)
            swDone[pid] = 0;
        swSock[pid] = id + 1;
        swOp[pid] = op;
        swBuf[pid] = buf;
        swLen[pid] = len;
        swFlags[pid] = flags;
        swAddr[pid] = addr;
        swAddrLen[pid] = addrLen;
        SockTable[id].Waiters = SockTable[id].Waiters + 1;
        return Process.Defer();
    }

    private static void SockUnwait(int pid)
    {
        int id = swSock[pid] - 1;
        swSock[pid] = 0;
        if (id >= 0 && id < SockCap && SockTable[id].Waiters > 0)
            SockTable[id].Waiters = SockTable[id].Waiters - 1;
    }

    /// <summary>Socket id changed: every caller waiting on it tries again.</summary>
    private static void SockRetry(int id)
    {
        if (SockTable[id].Waiters == 0)
            return;
        int pid = 0;
        while (pid < Process.SLOT_LIMIT && SockTable[id].Waiters > 0)
        {
            if (swSock[pid] == id + 1)
            {
                int r = SockRetryOne(pid, id);
                if (r != BLOCK)
                {
                    SockUnwait(pid);
                    if (r < 0)
                    {
                        Capability.FailFor(pid, -r);
                        Process.SetSyscallReturn(pid, -1);
                    }
                    else
                        Process.SetSyscallReturn(pid, r);
                    Process.Wake(pid);
                }
            }
            pid = pid + 1;
        }
    }

    private static int SockRetryOne(int pid, int id)
    {
        int op = swOp[pid];
        if (SockTable[id].Use != SU_OPEN)
            return -Capability.EBADF;                  // closed under it (another thread)
        if (op == W_CONNECT)
            return ConnectDone(id);
        if (op == W_RECV)
            return RecvNow(pid, id, swBuf[pid], swLen[pid], swFlags[pid], swAddr[pid], swAddrLen[pid]);
        if (op == W_RECVMSG)
            return RecvMsgNow(pid, id, swBuf[pid], swFlags[pid]);   // the msghdr whole (step 4.9)
        if (op == W_SEND)
            return StreamSend(pid, -1, id, swBuf[pid], swLen[pid], swFlags[pid], 1);
        if (op == W_ACCEPT)
        {
            if (SockTable[id].State != SS_LISTEN)
                return -Capability.EINVAL;
            if (SockTable[id].AcqCount == 0)
                return BLOCK;
            int saved = RequestContext.Cur;
            RequestContext.Cur = pid;                  // the fd is the waiter's
            int r = AcceptNow(pid, id, swAddr[pid], swAddrLen[pid], swFlags[pid]);
            RequestContext.Cur = saved;
            return r;
        }
        return -Capability.EINVAL;
    }

    /// <summary>pid's socket wait ends (signal, exit): 1 if it had one.</summary>
    public static int SockDropWait(int pid)
    {
        if (swSock == null || pid < 0 || pid >= Process.SLOT_LIMIT || swSock[pid] == 0)
            return 0;
        SockUnwait(pid);
        return 1;
    }

    /// <summary>A waiting send's bytes already queued (a signal then answers that count).</summary>
    public static int SockWaitDone(int pid)
    {
        if (swSock == null || pid < 0 || pid >= Process.SLOT_LIMIT || swSock[pid] == 0 || swOp[pid] != W_SEND)
            return 0;
        return swDone[pid];
    }
}
