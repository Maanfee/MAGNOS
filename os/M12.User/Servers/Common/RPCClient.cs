namespace M12.User;

/// <summary>A client's channel to one service.</summary>
public sealed class RPCClient
{
    public nint Base;           // the channel's shm, mapped here (0 = none) - high
    public int Connected;
    public int Errno;           // of the last call: the server's errno, or EIO
    public int Failures;        // calls lost to a dead / hung server
    public int Connects;        // connections made: more = another instance of the service
    public int Deadline;        // SVC.RunTime() the caller's work must end by, 0 none (Fits)
    private int id;
    private int timeoutMs;
    /// <summary>The next call's time limit (ms) instead of the client's own; 0
    /// after it. Only for a hang made on purpose (FatClient.Fault).</summary>
    public int NextMs;
    private int waitMs;                          // the call under way: its limit
    private int port;
    private int reply;
    private int shm;
    private int gen;
    private int seq;
    private nint sb;
    private int everConnected;  // Connect: the first one waits for the service by time
    private const int FirstWaitMs = 30000;
    // 1: the first Connect does not wait for the service by time either (the
    // short yield budget only) - a service that may never come, or that comes
    // by someone this client must not hold up: the USB disk's driver (SVC_USB)
    // is Init's child, which Init starts from the volume - a disk server that
    // waited for it inside a request held VFS, so Init's exec waited for it
    // (DiskServer.Run sets it)
    public int NoStartWait;

    public RPCClient(int serviceId, int timeout)
    {
        id = serviceId;
        timeoutMs = timeout;
        port = -1;
        reply = -1;
        shm = -1;
    }

    // 1 iff a call may start: all the time it may take (timeoutMs) still fits
    // before the deadline. Never a shortened wait - the service would be taken
    // for hung, and restarted, for the caller's lack of time.
    private static int Fits(RPCClient c)
    {
        if (c.Deadline == 0 || c.Deadline - SVC.RunTime() >= c.timeoutMs)
            return 1;
        return 0;
    }

    /// <summary>Find the service (waiting while it starts), hand it this
    /// channel's shm, HELLO. 0 = connected.</summary>
    public int Connect()
    {
        Connected = 0;
        if (sb == 0)
            sb = Heap.Alloc(16);
        if (reply < 0)
            reply = Sys.PortCreate();
        if (sb == 0 || reply < 0)
            return -1;
        // Not connected yet ever: the service may still be starting (at
        // boot FAT32.ELF registers only once its volume is mounted) - wait
        // up to FirstWaitMs of real time. A yield count alone ran out first
        // on an idle 8-CPU machine (a yield is ~1 us there): VFS mounted
        // without FAT32 and init's DRV/VGA, INPUT, KEYBOARD.ELF failed to
        // exec (pid=-1, no shell input). Once connected, a reconnect to a
        // server that died keeps the short yield budget.
        int tries = 0;
        long start = Sys.Uptime();
        port = SVC.Lookup(id);
        while (port < 0 && Fits(this) != 0 && (tries < 200000 || (everConnected == 0 && NoStartWait == 0 && Sys.Uptime() - start < FirstWaitMs)))
        {
            Sys.Yield();
            port = SVC.Lookup(id);
            tries = tries + 1;
        }
        if (port < 0 || Fits(this) == 0)
            return -1;
        int pid = SVC.Pid(id);
        gen = SVC.Gen(id);
        if (Channel(this) != 0)
            return -1;
        RPC.W(Base + RPC.H_SHM, shm);
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, pid, 1, shm) != 0)
            return -1;
        SVC.Watch(id, reply);
        seq = (seq + 1) & 0xFFFF;
        if (Sys.PortSend(port, RPC.MSG_HELLO | (reply & 0xFFFF)) != 0)
            return -1;
        waitMs = timeoutMs;
        SVC.Alarm(reply, waitMs, seq);
        while (true)
        {
            int m = Sys.PortRecv(reply, sb);
            if (m == -1)
            {
                Sys.Yield();
                continue;
            }
            int t = RPC.Tag(m);
            if (m == RPC.MSG_WELCOME)
            {
                SVC.Alarm(reply, 0, 0);
                Connected = 1;
                Connects = Connects + 1;
                everConnected = 1;
                return 0;
            }
            if (Lost(this, m, t) != 0)
                return -1;
        }
    }

    // The channel's shm, made and mapped here once: 0, or -1 with nothing of
    // it left (shm -1, Base 0) - the next Connect makes one from the start. A
    // failure that kept the shm (as it did) made the next Connect skip the
    // making and write the header at Base 0: a page fault, the client gone.
    // (A send to itself that was taken but not mapped: RECV_SHM took the
    // message off the queue; the object is destroyed - no attach, freed.)
    private static int Channel(RPCClient c)
    {
        if (c.shm >= 0 && c.Base > 0)
            return 0;
        if (c.shm >= 0)
            Sys.ShmDestroy(c.shm);
        c.shm = -1;
        c.Base = 0;
        int h = Sys.ShmCreate(RPC.SHM_BYTES);
        if (h < 0)
            return -1;
        // mapped here by sending it to ourselves - and taking back exactly that
        // one (SYS_RECV_SHM_FROM ourselves): a server's clients send it their
        // shm too, and one queued first was taken as this channel's
        // (SYS_RECV_SHM) - the client's HELLO then found ours and was dropped
        nint b = 0;
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, Sys.GetPid(), 1, h) == 0)
            b = Sys.RecvShmFrom(Sys.GetPid(), c.sb + 4, c.sb + 8);
        if (b <= 0)
        {
            Sys.ShmDestroy(h);
            return -1;
        }
        c.shm = h;
        c.Base = b;
        return 0;
    }

    /// <summary>`test vfscontract` (SYS_FAT_CRASH 28, VFS.ELF): Connect's first
    /// step alone - the channel made and mapped, and its header written as
    /// Connect writes it - with no service: 0, -1 (nothing made), or 2: it
    /// said it has a channel at Base 0 (written there it would fault).</summary>
    public static int TestChannel(RPCClient c)
    {
        if (c.sb == 0)
            c.sb = Heap.Alloc(16);
        if (Channel(c) != 0)
            return -1;
        if (c.Base <= 0)
            return 2;
        RPC.W(c.Base + RPC.H_SHM, c.shm);
        if (RPC.R(c.Base + RPC.H_SHM) != c.shm)
            return 3;
        return 0;
    }

    /// <summary>The test's channel goes again (detached, destroyed).</summary>
    /// <summary>The channel given up: its shm detached and destroyed, not
    /// connected (the reply port stays for the next Connect, which makes a new
    /// shm). For a channel used now and then: it holds no attach slot between
    /// uses.</summary>
    public static void Release(RPCClient c)
    {
        TestRelease(c);
        c.Connected = 0;
    }

    public static void TestRelease(RPCClient c)
    {
        if (c.shm >= 0)
        {
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SHM_DETACH, c.shm, 0, 0);
            Sys.ShmDestroy(c.shm);
        }
        c.shm = -1;
        c.Base = 0;
    }

    /// <summary>`test vfscontract` (SYS_FAT_CRASH 28, run by FAT32.ELF): this
    /// server's shm attach window is filled, a channel to serviceId is made
    /// twice into it (both fail, nothing claimed at Base 0), the window freed,
    /// made again (works). No service is contacted. 0, or the step that
    /// failed; nothing of it is left - the free shm objects are counted before
    /// and after.</summary>
    public static int ChannelRetryTest(int serviceId)
    {
        int free0 = ShmObjectsFree();
        int[] held = new int[FillMax];
        int n = FillAttach(held);
        int full = fillFull;
        RPCClient c = new RPCClient(serviceId, 1000);
        int r1 = TestChannel(c);       // no room to map it
        int r2 = TestChannel(c);       // and again: no channel claimed at Base 0
        ReleaseAttach(held, n);
        int r3 = TestChannel(c);       // room again: a channel from the start
        nint b3 = c.Base;
        TestRelease(c);
        int free1 = ShmObjectsFree();
        if (full == 0)
            return 1;
        if (r1 != -1)
            return 10 + r1;
        if (r2 != -1)
            return 20 + r2;
        if (r3 != 0 || b3 <= 0)
            return 30 + r3;
        if (free1 != free0)
            return 40;
        return 0;
    }

    /// <summary>This process's free shm attach slots, counted by filling them
    /// (each one a 4 KB object sent to itself and mapped) and freeing them
    /// again: the count | 256 when the window filled (exact), the count alone
    /// when no shm object was left first (at least that many). VFS.ELF's
    /// SYS_FAT_CRASH 29: a new RPC channel there (a new driver) needs one.</summary>
    public static int AttachSlotsFree()
    {
        int[] held = new int[FillMax];
        int n = FillAttach(held);
        int full = fillFull;
        ReleaseAttach(held, n);
        return n | (full << 8);
    }

    // more than any process's whole window (AddressSpace.ShmMaxAttachPerProc, 8)
    private const int FillMax = 16;
    private static nint fillSb;
    private static int fillFull;    // FillAttach: 1 = an attach failed (the window is full)

    // This process's free attach slots taken, up to held.Length: how many.
    private static int FillAttach(int[] held)
    {
        if (fillSb == 0)
            fillSb = Heap.Alloc(16);
        nint sb = fillSb;
        int n = 0;
        fillFull = 0;
        while (sb != 0 && n < held.Length && fillFull == 0)
        {
            int h = Sys.ShmCreate(4096);
            if (h < 0)
                break;                           // no shm object left
            nint va = 0;
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, Sys.GetPid(), 1, h) == 0)
                va = Sys.RecvShmFrom(Sys.GetPid(), sb + 4, sb + 8);
            if (va <= 0)
            {
                Sys.ShmDestroy(h);
                fillFull = 1;                    // this process's attach window is full
            }
            else
            {
                held[n] = h;
                n = n + 1;
            }
        }
        return n;
    }

    private static void ReleaseAttach(int[] held, int n)
    {
        int k = 0;
        while (k < n)
        {
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SHM_DETACH, held[k], 0, 0);
            Sys.ShmDestroy(held[k]);
            k = k + 1;
        }
    }

    // shm objects that can still be made (each made and destroyed again)
    private static int ShmObjectsFree()
    {
        int[] h = new int[M12.Abi.KernelConstants.SHM_LIMIT];
        int n = 0;
        while (n < h.Length)
        {
            int x = Sys.ShmCreate(4096);
            if (x < 0)
                break;
            h[n] = x;
            n = n + 1;
        }
        int k = 0;
        while (k < n)
        {
            Sys.ShmDestroy(h[k]);
            k = k + 1;
        }
        return n;
    }

    // 1 if m says the current instance is gone (died) or did not answer
    // this call in time; that instance is then restarted.
    // (static: this compiler has no direct `call` of an instance method,
    // which is what C# emits for a call on `this`)
    private static int Lost(RPCClient c, int m, int t)
    {
        int dead = 0;
        if (t == 0x44 && (m & 255) == c.id && ((m >> 8) & 255) == (c.gen & 255))
            dead = 1;
        if (t == 0x41 && (m & 0xFFFF) == c.seq)
            dead = 1;
        if (dead == 0)
            return 0;
        if (t == 0x44)
            Console.WriteLine("rpc: service {0} (instance {1}) died - started again", c.id, c.gen);
        else
            Console.WriteLine("rpc: service {0} (instance {1}) did not answer in {2} ms - started again", c.id, c.gen, c.waitMs);
        SVC.Alarm(c.reply, 0, 0);
        c.Connected = 0;
        c.Failures = c.Failures + 1;
        SVC.Restart(c.id, c.gen);
        return 1;
    }

    private static int ConnectOf(RPCClient c)
    {
        return c.Connect();
    }

    public void Set(int off, int v)
    {
        RPC.W(Base + off, v);
    }

    public int Get(int off)
    {
        return RPC.R(Base + off);
    }

    public nint Data()
    {
        return Base + RPC.DATA;
    }

    /// <summary>Run op (arguments already in the header). The server's
    /// result; Errno = its errno, or EIO when the call was lost.</summary>
    public int Call(int op)
    {
        Errno = 0;
        // The registry, not the death notice, is the truth about the
        // instance: one that changed since we connected (its notice still
        // queued, or replaced by a newer one) means reconnect now - never a
        // call into a dead instance's port, never a wait for a reply that
        // cannot come.
        if (Connected != 0 && SVC.Gen(id) != gen)
            Connected = 0;
        if (Connected == 0 && ConnectOf(this) != 0)
        {
            Errno = M12.Abi.SyscallABI.EIO;
            return -1;
        }
        if (Fits(this) == 0)
        {
            Errno = M12.Abi.SyscallABI.EIO;      // no time left for it: not sent
            return -1;
        }
        seq = (seq + 1) & 0xFFFF;
        RPC.W(Base + RPC.H_OP, op);
        RPC.W(Base + RPC.H_SEQ, seq);
        RPC.W(Base + RPC.H_OUT, 0);
        // The call and the wait for its reply in one syscall (SYS_PORT_CALL:
        // IPC.PortCall - one kernel entry, one hold of the big kernel lock,
        // instead of PortSend + PortRecv). The alarm first: the call blocks.
        waitMs = NextMs != 0 ? NextMs : timeoutMs;
        NextMs = 0;
        SVC.Alarm(reply, waitMs, seq);
        int m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_PORT_CALL, ((port & 0xFFFF) << 16) | (reply & 0xFFFF), RPC.MSG_CALL | seq, 0);
        if (m == -1 && Sys.Errno() != M12.Abi.SyscallABI.EINTR)
        {
            SVC.Alarm(reply, 0, 0);             // the send failed: nothing to wait for
            Connected = 0;
            Errno = M12.Abi.SyscallABI.EIO;
            return -1;
        }
        while (true)
        {
            if (m == -1)
            {
                Sys.Yield();                     // (interrupted: the call was sent - receive on)
                m = Sys.PortRecv(reply, sb);
                continue;
            }
            int t = RPC.Tag(m);
            if (t == 0x52 && (m & 0xFFFF) == seq)
            {
                // The alarm stays armed: the next call's replaces it (the
                // kernel keeps one a process), and one that fires first is a
                // MSG_ALARM of this seq, seen by the next call after it has
                // moved seq on - Lost ignores it. One SYS_SERVICE (one hold
                // of the big kernel lock) less a call.
                Errno = RPC.R(Base + RPC.H_ERR);
                return RPC.R(Base + RPC.H_RES);
            }
            if (Lost(this, m, t) != 0)
            {
                Errno = M12.Abi.SyscallABI.EIO;
                return -1;
            }
            m = Sys.PortRecv(reply, sb);         // a stale message: the next one
        }
    }
}

