namespace M12.User;

/// <summary>
/// `test sigs`, `test wake`, `test forkclone` - the POSIX signal model,
/// the wake / IPC invariants (double wake hammered from every direction)
/// and the fork clone invariant. Every test ends by asking the kernel for
/// its own invariant counters (SYS_INVARIANTS): checks that held inside
/// the kernel, not just what this process could observe.
/// </summary>
public static partial class Test
{
    private const int SIGUSR1 = M12.Abi.SyscallABI.SIGUSR1;
    private const int SIGUSR2 = M12.Abi.SyscallABI.SIGUSR2;
    private const int SIGCHLD = M12.Abi.SyscallABI.SIGCHLD;
    private const int SIGKILL = M12.Abi.SyscallABI.SIGKILL;

    private static int pxBad;
    private static int pxChecks;
    private static int pxFirst;
    private static nint pxBuf;   // 64 bytes: sigaction structs, masks
    private static int sgLog;

    private static void PxEq(int id, int got, int want)
    {
        pxChecks = pxChecks + 1;
        if (got != want)
        {
            pxBad = pxBad + 1;
            if (pxFirst == 0)
                pxFirst = id;
            Console.Write(" [");
            Console.Write(id);
            Console.Write(": ");
            Console.Write(got);
            Console.Write(" != ");
            Console.Write(want);
            Console.Write("]");
        }
    }

    private static void PxBegin()
    {
        pxBad = 0;
        pxChecks = 0;
        pxFirst = 0;
        if (pxBuf == 0)
            pxBuf = Heap.Alloc(64);
        sgLog = Sys.TestSigLogAddr();
    }

    private static int PxInv(int op)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, op, 0, 0);
    }

    // The kernel's own view: every invariant holds, no double wake and no
    // undefined / doubly-defined syscall result has ever happened.
    private static void PxKernelClean(int id)
    {
        PxEq(id, PxInv(M12.Abi.SyscallABI.PI_CHECK), 0);
        PxEq(id + 1, PxInv(M12.Abi.SyscallABI.PI_DOUBLE_WAKES), 0);
        PxEq(id + 2, PxInv(M12.Abi.SyscallABI.PI_RET_BUGS), 0);
        PxEq(id + 3, PxInv(M12.Abi.SyscallABI.PI_FORK_BUGS), 0);
    }

    // ---- signal helpers ----

    private static void SgReset(int raiseSig, int times)
    {
        int i = 0;
        while (i < 64)
        {
            PokeLE32(sgLog + i * 4, 0);
            i = i + 1;
        }
        PokeLE32(sgLog + 62 * 4, raiseSig);
        PokeLE32(sgLog + 63 * 4, times);
    }

    private static int SgCount() { return PeekLE32(sgLog); }
    private static int SgAt(int i) { return PeekLE32(sgLog + 4 + i * 4); }

    // The log as one number, 3 digits per entry (up to 3 entries; the
    // count is checked separately): 10,12,112 -> 10012112.
    private static int SgSeq3()
    {
        int s = 0;
        int i = 0;
        while (i < 3 && i < SgCount())
        {
            s = s * 1000 + SgAt(i);
            i = i + 1;
        }
        return s;
    }

    private static int SgAct(int sig, int handler, int flags, int mask)
    {
        PokeLE32(pxBuf, handler);
        PokeLE32(pxBuf + 4, flags);
        PokeLE32(pxBuf + 8, mask);
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGACTION_EX, sig, pxBuf, 0);
    }

    // The current action's handler / flags / mask (index 0/1/2).
    private static int SgActQuery(int sig, int which)
    {
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGACTION_EX, sig, 0, pxBuf + 16);
        return PeekLE32(pxBuf + 16 + which * 4);
    }

    // sigprocmask(how, set) -> the old mask.
    private static int SgMask(int how, int set)
    {
        PokeLE32(pxBuf + 32, set);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGPROCMASK, how, pxBuf + 32, pxBuf + 36);
        return PeekLE32(pxBuf + 36);
    }

    private static int SgGetMask()
    {
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGPROCMASK, 0, 0, pxBuf + 36);
        return PeekLE32(pxBuf + 36);
    }

    private static int SgPending()
    {
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGPENDING, pxBuf + 40, 0, 0);
        return PeekLE32(pxBuf + 40);
    }

    private static int SgSuspend(int mask)
    {
        PokeLE32(pxBuf + 44, mask);
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGSUSPEND, pxBuf + 44, 0, 0);
    }

    private static void SgDefaults()
    {
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, 0);
        SgAct(SIGUSR1, 0, 0, 0);
        SgAct(SIGUSR2, 0, 0, 0);
    }

    // Run one child; return its exit status (or -1).
    private static int PxWaitStatus(int c)
    {
        if (c <= 0)
            return -1;
        if (Sys.Wait(c) != c)
            return -2;
        return Sys.WaitStatus();
    }

    // ============================== test sigs ==============================
    private static void RunSigsTest()
    {
        PxBegin();
        int h = Sys.TestSigHandlerAddr();
        int self = Sys.GetPid();
        int u1 = 1 << SIGUSR1;
        int u2 = 1 << SIGUSR2;
        int rejects0 = PxInv(M12.Abi.SyscallABI.PI_SIG_REJECTS);

        // 1 a blocked signal stays pending; unblocking delivers it before
        //   sigprocmask returns
        SgReset(0, 0);
        PxEq(101, SgAct(SIGUSR1, h, 0, 0), 0);
        SgMask(M12.Abi.SyscallABI.SIG_BLOCK, u1);
        PxEq(102, Sys.KillSig(self, SIGUSR1), 0);
        PxEq(103, SgCount(), 0);
        PxEq(104, SgPending(), u1);
        SgMask(M12.Abi.SyscallABI.SIG_UNBLOCK, u1);
        PxEq(105, SgSeq3(), 10110);
        PxEq(106, SgPending(), 0);

        // 2 SA_RESETHAND: one delivery, then SIG_DFL again
        SgReset(0, 0);
        SgAct(SIGUSR2, h, M12.Abi.SyscallABI.SA_RESETHAND, 0);
        Sys.KillSig(self, SIGUSR2);
        PxEq(201, SgSeq3(), 12112);
        PxEq(202, SgActQuery(SIGUSR2, 0), 0);

        // 3 nesting: USR2 raised inside the USR1 handler runs inside it
        SgAct(SIGUSR1, h, 0, 0);
        SgAct(SIGUSR2, h, 0, 0);
        SgReset(SIGUSR2, 1);
        Sys.KillSig(self, SIGUSR1);
        PxEq(301, SgCount(), 4);
        PxEq(302, SgSeq3(), 10012112);
        PxEq(303, SgAt(3), 110);

        // 4 the signal itself is blocked while its handler runs: raised
        //   again inside, it is delivered after the handler returns
        SgReset(SIGUSR1, 1);
        Sys.KillSig(self, SIGUSR1);
        PxEq(401, SgCount(), 4);
        PxEq(402, SgSeq3(), 10110010);
        PxEq(403, SgAt(3), 110);

        // 5 ... unless SA_NODEFER: then it nests
        SgAct(SIGUSR1, h, M12.Abi.SyscallABI.SA_NODEFER, 0);
        SgReset(SIGUSR1, 1);
        Sys.KillSig(self, SIGUSR1);
        PxEq(501, SgSeq3(), 10010110);
        PxEq(502, SgAt(3), 110);

        // 6 sa_mask: USR2 blocked while the USR1 handler runs
        SgAct(SIGUSR1, h, 0, u2);
        SgReset(SIGUSR2, 1);
        Sys.KillSig(self, SIGUSR1);
        PxEq(601, SgSeq3(), 10110012);
        PxEq(602, SgAt(3), 112);
        PxEq(603, SgActQuery(SIGUSR1, 2), u2);

        // 7 sigsuspend with the signal already pending: EINTR at once, the
        //   handler ran, the old mask is back
        SgAct(SIGUSR1, h, 0, 0);
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, u1);
        Sys.KillSig(self, SIGUSR1);
        SgReset(0, 0);
        PtArm();
        PxEq(701, SgSuspend(0), -1);
        PxEq(702, Sys.Errno(), 4);
        PxEq(703, SgSeq3(), 10110);
        PxEq(704, SgGetMask(), u1);
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, 0);

        // 8 sigsuspend blocking until another process signals it
        int c = Sys.Fork();
        if (c == 0)
        {
            SgAct(SIGUSR1, h, 0, 0);
            SgMask(M12.Abi.SyscallABI.SIG_SETMASK, u1);
            SgReset(0, 0);
            int r = SgSuspend(0);
            int e = Sys.Errno();
            int bad = 0;
            if (r != -1 || e != 4) bad = bad + 1;
            if (SgSeq3() != 10110) bad = bad + 2;
            if (SgGetMask() != u1) bad = bad + 4;
            Sys.ExitStatus(bad);
        }
        Sys.Sleep(60);
        Sys.KillSig(c, SIGUSR1);
        PxEq(801, PxWaitStatus(c), 0);

        // 9 SA_RESTART: a blocked recv interrupted by the signal is re-issued
        c = Sys.Fork();
        if (c == 0)
        {
            SgAct(SIGUSR1, h, M12.Abi.SyscallABI.SA_RESTART, 0);
            SgReset(0, 0);
            PtArm();
            int r = Sys.Recv(0);
            int bad = 0;
            if (r != 777) bad = bad + 1;
            if (SgSeq3() != 10110) bad = bad + 2;
            Sys.ExitStatus(bad);
        }
        Sys.Sleep(60);
        Sys.KillSig(c, SIGUSR1);
        Sys.Sleep(30);
        IsSendRetry(c, 777);
        PxEq(901, PxWaitStatus(c), 0);

        // 10 without SA_RESTART: EINTR, the message is still there after
        c = Sys.Fork();
        if (c == 0)
        {
            SgAct(SIGUSR1, h, 0, 0);
            SgReset(0, 0);
            PtArm();
            int r = Sys.Recv(0);
            int e = Sys.Errno();
            int r2 = Sys.Recv(0);
            int bad = 0;
            if (r != -1 || e != 4) bad = bad + 1;
            if (r2 != 778) bad = bad + 2;
            if (SgSeq3() != 10110) bad = bad + 4;
            Sys.ExitStatus(bad);
        }
        Sys.Sleep(60);
        Sys.KillSig(c, SIGUSR1);
        Sys.Sleep(30);
        IsSendRetry(c, 778);
        PxEq(1001, PxWaitStatus(c), 0);

        // 11 SIGCHLD's default action is to ignore it (POSIX)
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Sleep(80);
            Sys.ExitStatus(0);
        }
        Sys.Sleep(20);
        PxEq(1101, Sys.KillSig(c, SIGCHLD), 0);
        PxEq(1102, PxWaitStatus(c), 0);

        // 12 fork: the mask and actions are inherited, pending is not
        SgAct(SIGUSR2, h, 0, 0);
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, u2);
        Sys.KillSig(self, SIGUSR2);
        c = Sys.Fork();
        if (c == 0)
        {
            int bad = 0;
            if (SgPending() != 0) bad = bad + 1;
            if (SgGetMask() != u2) bad = bad + 2;
            if (SgActQuery(SIGUSR2, 0) != h) bad = bad + 4;
            Sys.ExitStatus(bad);
        }
        PxEq(1201, PxWaitStatus(c), 0);
        PxEq(1202, SgPending(), u2);
        SgReset(0, 0);
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, 0);
        PxEq(1203, SgSeq3(), 12112);

        // 13 sigreturn without a frame: SIGSEGV (139), counted
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGRETURN, 0, 0, 0);
            Sys.ExitStatus(5);
        }
        PxEq(1301, PxWaitStatus(c), 139);
        PxEq(1302, PxInv(M12.Abi.SyscallABI.PI_SIG_REJECTS) - rejects0, 1);

        // 14 SIGKILL can be neither blocked nor caught nor ignored
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, -1);
        PxEq(1401, SgGetMask() & (1 << SIGKILL), 0);
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, 0);
        PtArm();
        PxEq(1402, SgAct(SIGKILL, h, 0, 0), -1);
        PtArm();
        PxEq(1403, SgAct(SIGKILL, 1, 0, 0), -1);

        SgDefaults();
        PxKernelClean(1500);
        if (pxBad == 0)
            TestVerdict.Pass("sigs (mask/pending, unblock delivers at once, SA_RESETHAND, nested handlers, deferred vs SA_NODEFER, sa_mask, sigsuspend x2, SA_RESTART vs EINTR, SIGCHLD ignored, fork mask/pending, forged sigreturn -> SIGSEGV, SIGKILL unblockable: {0} checks; kernel invariants clean)", pxChecks);
        else
            TestVerdict.Fail("sigs: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // ============================== test wake ==============================
    // Wakes from every direction at once - message, signal, port, pipe,
    // child exit, kill - so a process could be woken twice or have its
    // result defined twice / not at all. The kernel counts both (W1, W2)
    // and checks the IPC exactly-once accounting (I1-I5); this process
    // checks exactly-once from the outside.
    private static void RunWakeTest()
    {
        PxBegin();
        int h = Sys.TestSigHandlerAddr();
        int self = Sys.GetPid();

        // 1 storm: 4 senders x 300 messages into one mailbox - each one
        //   arrives exactly once (count and sum per sender)
        int[] kids = new int[4];
        int k = 0;
        while (k < 4)
        {
            int c = Sys.Fork();
            if (c == 0)
            {
                int i = 0;
                while (i < 300)
                {
                    IsSendRetry(self, (k << 16) | (i + 1));
                    i = i + 1;
                }
                Sys.ExitStatus(0);
            }
            kids[k] = c;
            k = k + 1;
        }
        int[] cnt = new int[4];
        int[] sum = new int[4];
        int got = 0;
        while (got < 1200)
        {
            int m = Sys.Recv(0);
            if (m <= 0)
                continue;
            int s = (m >> 16) & 3;
            cnt[s] = cnt[s] + 1;
            sum[s] = sum[s] + (m & 0xFFFF);
            got = got + 1;
        }
        k = 0;
        while (k < 4)
        {
            PxEq(100 + k, cnt[k], 300);
            PxEq(110 + k, sum[k], 45150);
            PxEq(120 + k, PxWaitStatus(kids[k]), 0);
            k = k + 1;
        }

        // 2/3 a receiver hit by signals and messages interleaved both ways:
        //   without SA_RESTART some receives end with EINTR, with it none -
        //   in both cases every message arrives exactly once
        int mode = 0;
        while (mode < 2)
        {
            int c = Sys.Fork();
            if (c == 0)
            {
                int fl = 0;
                if (mode == 1)
                    fl = M12.Abi.SyscallABI.SA_RESTART;
                SgAct(SIGUSR1, h, fl, 0);
                int n = 0;
                int total = 0;
                int eintr = 0;
                while (n < 100)
                {
                    PtArm();
                    int r = Sys.Recv(0);
                    if (r == -1 && Sys.Errno() == 4)
                        eintr = eintr + 1;
                    else if (r > 0)
                    {
                        n = n + 1;
                        total = total + r;
                    }
                }
                int bad = 0;
                if (total != 5050) bad = bad + 1;
                if (mode == 1 && eintr != 0) bad = bad + 2;
                Sys.ExitStatus(bad);
            }
            Sys.Sleep(60);
            int i = 1;
            while (i <= 100)
            {
                if ((i & 1) == 0)
                {
                    Sys.KillSig(c, SIGUSR1);
                    IsSendRetry(c, i);
                }
                else
                {
                    IsSendRetry(c, i);
                    Sys.KillSig(c, SIGUSR1);
                }
                if (i % 7 == 0)
                    Sys.Yield();
                i = i + 1;
            }
            PxEq(200 + mode, PxWaitStatus(c), 0);
            mode = mode + 1;
        }

        // 4 a pipe reader hit by signals between writes (SA_RESTART):
        //   every byte arrives once, in order
        nint pair = pxBuf + 48;
        if (Sys.Pipe(pair) == 0)
        {
            int rfd = PtHighFd(PeekLE32(pair), 10);
            int wfd = PtHighFd(PeekLE32(pair + 4), 11);
            int c = Sys.Fork();
            if (c == 0)
            {
                Sys.Close(wfd);
                SgAct(SIGUSR1, h, M12.Abi.SyscallABI.SA_RESTART, 0);
                nint b = Heap.Alloc(16);
                int n = 0;
                int ord = 1;
                while (true)
                {
                    int r = Sys.Read(rfd, b, 1);
                    if (r == 0)
                        break;
                    if (r == 1)
                    {
                        if (PeekByte(b) != (n % 250) + 1)
                            ord = 0;
                        n = n + 1;
                    }
                }
                int bad = 0;
                if (n != 300) bad = bad + 1;
                if (ord == 0) bad = bad + 2;
                Sys.ExitStatus(bad);
            }
            Sys.Close(rfd);
            Sys.Sleep(60);
            nint wb = Heap.Alloc(16);
            int i = 0;
            while (i < 300)
            {
                PokeByte(wb, (i % 250) + 1);
                Sys.FWrite(wfd, wb, 1);
                if (i % 5 == 0)
                    Sys.KillSig(c, SIGUSR1);
                if (i % 11 == 0)
                    Sys.Yield();
                i = i + 1;
            }
            Sys.Close(wfd);
            PxEq(400, PxWaitStatus(c), 0);
        }
        else
            PxEq(400, -1, 0);

        // 5 wait() hit by signals while the child it waits for exits
        int cw = Sys.Fork();
        if (cw == 0)
        {
            SgAct(SIGUSR1, h, 0, 0);
            int g = Sys.Fork();
            if (g == 0)
            {
                Sys.Sleep(40);
                Sys.ExitStatus(7);
            }
            int r = -1;
            int tries = 0;
            while (r != g && tries < 1000)
            {
                r = Sys.Wait(g);
                tries = tries + 1;
            }
            int bad = 0;
            if (r != g) bad = bad + 1;
            if (Sys.WaitStatus() != 7) bad = bad + 2;
            Sys.ExitStatus(bad);
        }
        int j = 0;
        while (j < 8)
        {
            Sys.Sleep(10);
            Sys.KillSig(cw, SIGUSR1);
            j = j + 1;
        }
        PxEq(500, PxWaitStatus(cw), 0);

        // 6 receivers killed while messages and signals are in flight:
        //   mailbox and port receivers, killed mid-stream
        int[] rc = new int[6];
        k = 0;
        while (k < 6)
        {
            int c = Sys.Fork();
            if (c == 0)
            {
                SgAct(SIGUSR1, h, M12.Abi.SyscallABI.SA_RESTART, 0);
                if ((k & 1) == 0)
                {
                    while (true)
                        Sys.Recv(0);
                }
                int port = Sys.PortCreate();
                IsSendRetry(self, 0x50000000 | (k << 20) | (port & 0xFFFFF));
                while (true)
                    Sys.PortRecv(port, 0);
            }
            rc[k] = c;
            k = k + 1;
        }
        int[] ports = new int[6];
        int pc = 0;
        while (pc < 3)
        {
            int m = Sys.Recv(0);
            if ((m >> 28) == 5)
            {
                ports[(m >> 20) & 7] = m & 0xFFFFF;
                pc = pc + 1;
            }
        }
        Sys.Sleep(60);                              // every receiver has its handler
        int round = 0;
        while (round < 40)
        {
            k = 0;
            while (k < 6)
            {
                if ((k & 1) == 0)
                    Sys.Send(rc[k], round + 1);
                else
                    Sys.PortSend(ports[k], round + 1);
                if (round % 3 == 0)
                    Sys.KillSig(rc[k], SIGUSR1);
                k = k + 1;
            }
            if (round == 30)
            {
                Sys.Kill(rc[0]);
                Sys.Kill(rc[1]);
            }
            round = round + 1;
        }
        k = 0;
        while (k < 6)
        {
            Sys.Kill(rc[k]);
            Sys.Wait(rc[k]);
            k = k + 1;
        }

        PxKernelClean(900);
        if (pxBad == 0)
            TestVerdict.Pass("wake (mailbox storm 4x300 exactly once; signal+recv interleaved with/without SA_RESTART; pipe reader under signals; wait() under signals; receivers killed mid-stream; kernel: 0 double wakes, every result defined once, IPC accounting holds: {0} checks)", pxChecks);
        else
            TestVerdict.Fail("wake: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // ============================ test forkclone ===========================
    // The fork invariant from the outside (the kernel checks it on every
    // fork - VerifyForkClone - and its counters are checked at the end):
    // a child forked from a process with open files, a pipe, mappings of
    // every kind, a grown heap, shared memory, a signal mask and actions
    // sees exactly the parent's state, except pid / parent / fork's result
    // / pending signals - and shares what POSIX says is shared.
    private static void RunForkCloneTest()
    {
        PxBegin();
        int h = Sys.TestSigHandlerAddr();
        int self = Sys.GetPid();
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        int forks0 = PxInv(M12.Abi.SyscallABI.PI_FORKS);

        // the state to clone
        nint path = Heap.Alloc(32);
        PtCopy(Sys.StrPtr("/TMP/FCL"), path, 1);
        Sys.Unlink(path);
        int fd = PtHighFd(Sys.OpenPtr(path, 6), 12);
        PtCopy(Sys.StrPtr("ABCD"), pxBuf, 0);
        Sys.FWrite(fd, pxBuf, 4);
        int m = Sys.MmapLow(3 * f, rw, Sys.MAP_ANONYMOUS);
        PokeLE32(m, 0x11);
        PokeLE32(m + f, 0x22);                      // m + 2f stays untouched (zero frame)
        Sys.Protect(m + f, Sys.PROT_READ);
        nint heap = Heap.Alloc(8192);
        PokeLE32(heap, 0x33);
        PokeLE32(heap + 8000, 0x44);
        int shm = Sys.ShmCreate(f);
        nint sv = 0;
        if (shm >= 0 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, self, 1, shm) >= 0)
            sv = Sys.RecvShm(0, 0, 0);
        if (sv > 0)
            PokeLE32(sv, 0x55);
        SgAct(SIGUSR1, h, M12.Abi.SyscallABI.SA_RESTART, 1 << SIGUSR2);
        SgAct(SIGUSR2, 1, 0, 0);                    // SIG_IGN
        SgMask(M12.Abi.SyscallABI.SIG_SETMASK, 1 << SIGUSR2);
        int argc = Sys.GetArgc();

        int round = 0;
        while (round < 20)
        {
            Sys.Lseek(fd, 0, 0);
            int c = Sys.Fork();
            if (c == 0)
            {
                int bad = 0;
                if (Sys.GetPpid() != self || Sys.GetPid() == self) bad = bad | 1;
                if (PeekLE32(m) != 0x11 || PeekLE32(m + f) != 0x22 || PeekLE32(m + 2 * f) != 0) bad = bad | 2;
                if (PeekLE32(heap) != 0x33 || PeekLE32(heap + 8000) != 0x44) bad = bad | 4;
                if (SgGetMask() != (1 << SIGUSR2) || SgPending() != 0) bad = bad | 8;
                if (SgActQuery(SIGUSR1, 0) != h || SgActQuery(SIGUSR1, 1) != M12.Abi.SyscallABI.SA_RESTART
                    || SgActQuery(SIGUSR1, 2) != (1 << SIGUSR2) || SgActQuery(SIGUSR2, 0) != 1) bad = bad | 16;
                if (Sys.GetArgc() != argc) bad = bad | 32;
                // the open file description is shared: reading moves the
                // parent's offset too
                if (Sys.Read(fd, pxBuf + 8, 2) != 2 || PeekByte(pxBuf + 8) != 65) bad = bad | 64;
                // shared memory is shared: the parent sees this write
                if (sv > 0)
                {
                    if (PeekLE32(sv) != 0x55) bad = bad | 128;
                    PokeLE32(sv, 0x66 + round);
                }
                // private memory is private: the parent does not see this
                PokeLE32(m, 0x99);
                PokeLE32(heap, 0x99);
                Sys.ExitStatus(bad);
            }
            PxEq(100 + round, PxWaitStatus(c), 0);
            PxEq(200 + round, Sys.Read(fd, pxBuf + 8, 2), 2);
            PxEq(300 + round, PeekByte(pxBuf + 8), 67);   // "CD": the child read "AB"
            if (sv > 0)
            {
                PxEq(400 + round, PeekLE32(sv), 0x66 + round);
                PokeLE32(sv, 0x55);
            }
            PxEq(500 + round, PeekLE32(m) + PeekLE32(heap), 0x11 + 0x33);
            round = round + 1;
        }
        if (sv <= 0)
            PxEq(600, (int)sv, 1);
        int forks = PxInv(M12.Abi.SyscallABI.PI_FORKS) - forks0;
        if (forks < 20)
            PxEq(601, forks, 20);

        Sys.Close(fd);
        Sys.Unlink(path);
        Sys.Munmap(m, 3 * f);
        SgDefaults();
        PxKernelClean(900);
        if (pxBad == 0)
            TestVerdict.Pass("forkclone (20 forks: files with shared offset, mmap private/RO/zero-frame, grown heap, shared memory shared, mask + actions inherited, pending empty, argv; kernel VerifyForkClone on every fork: 0 differences: {0} checks)", pxChecks);
        else
            TestVerdict.Fail("forkclone: {0} of {1} checks failed", pxBad, pxChecks);
    }
}
