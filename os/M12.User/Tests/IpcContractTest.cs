namespace M12.User;

/// <summary>
/// `test ipccontract`: one scenario per rule of the IPC contract
/// (docs/EN/IPCContract.md). Each checks the syscall results a process sees
/// AND the kernel's own state: SYS_INVARIANTS PI_CHECK (IPC.Verify I1-I5 -
/// exactly-once delivery, queue shape, no lost wake, pending writes only
/// for woken receivers - plus the wait-state and scheduler invariants), no
/// double wake / undefined result, and the frame count at the end.
/// Children report through their exit status (0 = everything held).
///   A  sender before receiver: FIFO order, sender ids
///   B  receiver blocked before the sender (fast path, deferred sender id)
///   C  queue exactly full (32) then one more: EAGAIN at once, never a block
///      or a silent drop - mailbox, port and shm-message queue alike
///   D  blocked receiver + caught signal: EINTR; with SA_RESTART the receive
///      is re-issued and still gets the message
///   E  receiver killed while blocked / with queued mail: ESRCH afterwards,
///      queued mail discarded (accounting holds), nothing reaches the next
///      process on that pid
///   F  port owner dies, slot reused: the stale handle is ENOENT, never the
///      new port
///   G  shm message queued, object destroyed and recreated: delivery fails
///      with ENOENT (never the new object), the next one works
///   H  invalid out-pointer: EFAULT and the message stays queued
///   I  fork + exec with IPC resources: the child starts with an empty
///      mailbox, cannot receive on the parent's port, its own port dies
///      with it (after an execve)
/// </summary>
public static partial class Test
{
    private const int IcMark = 0x5A000000;

    private static void RunIpcContractTest()
    {
        PxBegin();
        nint sb = Heap.Alloc(16);
        int sent0 = PxInv(M12.Abi.SyscallABI.PI_MSG_SENT);
        // Each round runs in its own child: it owns every port it creates
        // (ports die only with their owner), so its exit also exercises the
        // teardown of a process holding ports, queued mail and shm. Round 1
        // also warms every one-time lazy allocation (a pid's path-copy frame,
        // VFS caches); round 2 must give back every frame.
        int free0 = 0;
        int round = 0;
        while (round < 2)
        {
            int r = Sys.Fork();
            if (r == 0)
            {
                PxBegin();
                IcRound(sb);
                int bad = pxBad;
                if (bad > 100)
                    bad = 100;
                Sys.ExitStatus(bad);             // failures printed by the child
            }
            PxEq(10 + round, PxWaitStatus(r), 0);
            if (round == 0)
                free0 = CpSettledFree(0);
            round = round + 1;
        }
        // the shm table, in a child: its own heap growth goes with it, so 990
        // sees only whether the objects' frames came back
        int st = Sys.Fork();
        if (st == 0)
        {
            PxBegin();
            IcShmTable(sb);
            Sys.ExitStatus(pxBad > 100 ? 100 : pxBad);
        }
        PxEq(927, PxWaitStatus(st), 0);
        int free1 = CpSettledFree(free0);
        PxEq(990, free1 - free0, 0);                 // frames (incl. shm, ports' owner gone) all back
        PxEq(991, PxInv(M12.Abi.SyscallABI.PI_MSG_SENT) - sent0 > 0 ? 1 : 0, 1);
        PxKernelClean(992);
        if (pxBad == 0)
            TestVerdict.Pass("ipccontract (2 rounds x 118 checks, each in its own process: FIFO + sender ids, the shm of one sender (SYS_RECV_SHM_FROM; a gone sender's dropped), blocked-first receive, full queue = EAGAIN on mailbox/port/shm, EINTR + SA_RESTART, receiver killed, pid reuse, port slot reuse, stale shm, bad out-pointer, fork + execve with IPC state, the shm table (SHM_LIMIT objects, a high one mapped, none leaked); IPC.Verify + wake + frames clean; {0} parent checks)", pxChecks);
        else
            TestVerdict.Fail("ipccontract: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void IcRound(nint sb)
    {
        int me = Sys.GetPid();

        // a queued sender after a Pid wrap: in a process of its own, first -
        // ports die only with their owner, and the ones made below take the
        // table's room
        int w = Sys.Fork();
        if (w == 0)
        {
            PxBegin();
            IcWrap(sb);
            Sys.ExitStatus(pxBad > 100 ? 100 : pxBad);
        }
        PxEq(909, PxWaitStatus(w), 0);

        // ---- A: sender before receiver ----
        int i = 0;
        while (i < 5)
        {
            PxEq(100 + i, Sys.Send(me, 0x100 + i), 0);
            i = i + 1;
        }
        i = 0;
        while (i < 5)
        {
            PokeLE32(sb, -7);
            PxEq(110 + i, Sys.Recv(sb), 0x100 + i);
            PxEq(120 + i, PeekLE32(sb), me);
            i = i + 1;
        }

        // ---- B: receiver blocked before the sender ----
        int c = Sys.Fork();
        if (c == 0)
        {
            PokeLE32(sb, -7);
            int v = Sys.Recv(sb);                    // blocks: nothing queued yet
            int code = 0;
            if (v != 0x1234)
                code = 1;
            if (PeekLE32(sb) != Sys.GetPpid())
                code = code | 2;                     // deferred sender-id write
            Sys.ExitStatus(code);
        }
        Sys.Sleep(30);
        PxEq(200, Sys.Send(c, 0x1234), 0);
        PxEq(201, PxWaitStatus(c), 0);

        // ---- C: queue exactly full, then one more ----
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Sleep(100000);                       // never receives
            Sys.Exit();
        }
        Sys.Sleep(10);
        i = 0;
        int ok = 0;
        while (i < 32)
        {
            if (Sys.Send(c, i) == 0)
                ok = ok + 1;
            i = i + 1;
        }
        PxEq(300, ok, 32);
        PxEq(301, Sys.Send(c, 99), -1);              // full: fails at once
        PxEq(302, Sys.Errno(), 11);
        int port = Sys.PortCreate();
        i = 0;
        ok = 0;
        while (i < 32)
        {
            if (Sys.PortSend(port, i) == 0)
                ok = ok + 1;
            i = i + 1;
        }
        PxEq(303, ok, 32);
        PxEq(304, Sys.PortSend(port, 99), -1);
        PxEq(305, Sys.Errno(), 11);
        i = 0;
        while (i < 32)
        {
            PxEq(306, Sys.PortRecv(port, sb), i);    // FIFO, nothing lost
            i = i + 1;
        }
        int shm = Sys.ShmCreate(4096);
        i = 0;
        ok = 0;
        while (i < 32)
        {
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, c, i, shm) == 0)
                ok = ok + 1;
            i = i + 1;
        }
        PxEq(307, ok, 32);
        PxEq(308, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, c, 99, shm), -1);
        PxEq(309, Sys.Errno(), 11);

        // ---- E: the receiver dies with 32 + 32 queued messages ----
        Sys.Kill(c);
        PxEq(500, PxWaitStatus(c), 137);
        PxEq(501, Sys.Send(c, 1), -1);               // gone (pid not reused yet)
        PxEq(502, Sys.Errno(), 3);                   // ESRCH
        PxEq(503, PxInv(M12.Abi.SyscallABI.PI_CHECK), 0);   // discarded, accounting holds
        // the next process on (likely) the same pid sees none of it
        c = Sys.Fork();
        if (c == 0)
        {
            int v = Sys.Recv(sb);
            int code = 0;
            if (v != IcMark)
                code = 1;                            // an old message survived
            Sys.ExitStatus(code);
        }
        PxEq(504, Sys.Send(c, IcMark), 0);
        PxEq(505, PxWaitStatus(c), 0);
        // a receiver killed while blocked in Recv
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Recv(sb);
            Sys.ExitStatus(9);
        }
        Sys.Sleep(20);
        Sys.Kill(c);
        PxEq(506, PxWaitStatus(c), 137);
        PxEq(507, PxInv(M12.Abi.SyscallABI.PI_CHECK), 0);
        Sys.ShmDestroy(shm);

        // ---- D: blocked receiver + caught signal ----
        c = Sys.Fork();
        if (c == 0)
        {
            int h = Sys.TestSigHandlerAddr();
            SgAct(SIGUSR1, h, 0, 0);
            int r = Sys.Recv(sb);                    // interrupted: EINTR
            int code = 0;
            if (r != -1 || Sys.Errno() != 4)
                code = 1;
            SgAct(SIGUSR1, h, M12.Abi.SyscallABI.SA_RESTART, 0);
            r = Sys.Recv(sb);                        // re-issued after the handler
            if (r != 77)
                code = code | 2;
            Sys.ExitStatus(code);
        }
        Sys.Sleep(30);
        Sys.KillSig(c, SIGUSR1);
        Sys.Sleep(30);
        Sys.KillSig(c, SIGUSR1);
        Sys.Sleep(30);
        PxEq(400, Sys.Send(c, 77), 0);
        PxEq(401, PxWaitStatus(c), 0);

        // ---- F: port owner dies, slot reused ----
        c = Sys.Fork();
        if (c == 0)
        {
            int p = Sys.PortCreate();
            Sys.Send(Sys.GetPpid(), IcMark | (p & 0xFFFF));
            Sys.Sleep(100000);
            Sys.Exit();
        }
        int hOld = Sys.Recv(sb) & 0xFFFF;
        PxEq(600, Sys.PortSend(hOld, 5), 0);         // live port: accepted
        Sys.Kill(c);
        PxWaitStatus(c);
        PxEq(601, Sys.PortSend(hOld, 5), -1);        // owner gone
        PxEq(602, Sys.Errno(), 2);                   // ENOENT
        int hNew = -1;
        int tries = 0;
        while (tries < 80 && hNew < 0)                // round-robin over IPC.MAX_PORTS = 64
        {
            int h2 = Sys.PortCreate();
            if (h2 >= 0 && (h2 & 63) == (hOld & 63))   // the slot: IPC.PORT_SLOT_BITS = 6
                hNew = h2;
            tries = tries + 1;
        }
        PxEq(603, hNew >= 0 ? 1 : 0, 1);             // the slot came back
        PxEq(604, hNew == hOld ? 1 : 0, 0);          // with a different handle
        PxEq(605, Sys.PortSend(hOld, 6), -1);        // stale handle: never the new port
        PxEq(606, Sys.PortSend(hNew, 7), 0);
        PxEq(607, Sys.PortRecv(hNew, sb), 7);

        // ---- G: shm message to a destroyed + recreated object ----
        int s1 = Sys.ShmCreate(4096);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Sleep(60);                           // let the parent queue, destroy, recreate
            nint r = Sys.RecvShm(sb, sb + 4, sb + 8);   // the whole address (the shm window is high)
            int code = 0;
            if (r != -1 || Sys.Errno() != 2)
                code = 1;                            // the stale object must not arrive
            r = Sys.RecvShm(sb, sb + 4, sb + 8);
            if (r <= 0 || PeekLE32(sb + 4) != 42 || PeekLE32(sb + 8) != 4096)
                code = code | 2;
            Sys.ExitStatus(code);
        }
        PxEq(700, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, c, 41, s1), 0);
        PxEq(701, Sys.ShmDestroy(s1), 0);
        int s2 = Sys.ShmCreate(4096);
        PxEq(702, s2 == s1 ? 1 : 0, 0);              // new handle (generation)
        PxEq(703, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, c, 42, s2), 0);
        PxEq(704, PxWaitStatus(c), 0);
        Sys.ShmDestroy(s2);

        // ---- H: invalid out-pointer ----
        PxEq(800, Sys.Send(me, 0x55), 0);
        PxEq(801, Sys.Recv(0x10), -1);               // EFAULT, message kept
        PxEq(802, Sys.Errno(), 14);
        PxEq(803, Sys.Recv(sb), 0x55);
        PxEq(804, Sys.PortSend(hNew, 8), 0);
        PxEq(805, Sys.PortRecv(hNew, 0x10), -1);
        PxEq(806, Sys.Errno(), 14);
        PxEq(807, Sys.PortRecv(hNew, sb), 8);
        PxEq(808, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV_SHM, 0x10, 0, 0), -1);
        PxEq(809, Sys.Errno(), 14);

        // ---- I: fork + exec with IPC resources ----
        PxEq(900, Sys.Send(me, 0x66), 0);            // queued in the PARENT's mailbox
        c = Sys.Fork();
        if (c == 0)
        {
            int code = 0;
            Sys.Send(Sys.GetPid(), IcMark);
            if (Sys.Recv(sb) != IcMark)
                code = 1;                            // the parent's mail leaked in
            if (Sys.PortRecv(hNew, sb) != -1 || Sys.Errno() != 1)
                code = code | 2;                     // not the owner: EPERM
            int own = Sys.PortCreate();
            Sys.Send(Sys.GetPpid(), IcMark | (own & 0xFFFF));
            if (code != 0)
                Sys.ExitStatus(code);
            Sys.Execve(Sys.StrPtr("BIN/HELLO.ELF"), 0);
            Sys.ExitStatus(4);                       // execve failed
        }
        PxEq(901, Sys.Recv(sb), 0x66);               // ours is still ours
        int hChild = Sys.Recv(sb) & 0xFFFF;
        PxEq(902, PxWaitStatus(c), 0);               // hello ran (after execve) and exited
        PxEq(903, Sys.PortSend(hChild, 1), -1);      // its port died with it
        PxEq(904, Sys.Errno(), 2);

        // ---- J: SYS_RECV_SHM_FROM - the shm of one sender, the others kept ----
        // the queue: the child's first, our own (an RPC channel's, sent to
        // ourselves), the child's second. Ours is taken by its sender though the
        // child's is ahead of it (SYS_RECV_SHM took the child's: an RPC server
        // then used a client's shm as its own channel and dropped the client's
        // HELLO); the child's two stay, in their order; none left: EAGAIN at once.
        // first in the queue: the shm of a child that is gone (reaped) - nobody
        // takes it by sender any more: RECV_SHM_FROM drops it as it passes
        int jd = Sys.Fork();
        if (jd == 0)
        {
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, Sys.GetPpid(), 49, Sys.ShmCreate(4096));
            Sys.ExitStatus(0);
        }
        PxEq(965, PxWaitStatus(jd), 0);
        int jc = Sys.Fork();
        if (jc == 0)
        {
            int pp = Sys.GetPpid();
            int code = 0;
            int ha = Sys.ShmCreate(4096);
            int hb = Sys.ShmCreate(4096);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, Sys.GetPid(), 1, ha);
            nint va = Sys.RecvShmFrom(Sys.GetPid(), 0, 0);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, Sys.GetPid(), 1, hb);
            nint vb = Sys.RecvShmFrom(Sys.GetPid(), 0, 0);
            if (va <= 0 || vb <= 0)
                code = 1;
            else
            {
                FsMem.WriteU32(va, 0xC0DE01);
                FsMem.WriteU32(vb, 0xC0DE02);
            }
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, pp, 51, ha) != 0)
                code = code | 2;
            Sys.Send(pp, IcMark | 1);
            if (Sys.Recv(sb) != (IcMark | 2))
                code = code | 4;                     // the parent has queued its own
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, pp, 52, hb) != 0)
                code = code | 2;
            Sys.Send(pp, IcMark | 3);
            Sys.Recv(sb);                            // the parent is done with them
            Sys.ExitStatus(code);
        }
        PxEq(950, Sys.Recv(sb), IcMark | 1);
        int jown = Sys.ShmCreate(4096);
        PxEq(951, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, me, 50, jown), 0);
        Sys.Send(jc, IcMark | 2);
        PxEq(952, Sys.Recv(sb), IcMark | 3);
        nint vo = Sys.RecvShmFrom(me, sb + 4, sb + 8);
        PxEq(953, vo > 0 ? 1 : 0, 1);
        PxEq(954, PeekLE32(sb + 4), 50);             // our own message (its type)
        PxEq(955, vo > 0 ? PeekLE32(vo) : -1, 0);    // our fresh object - not the child's
        PxEq(956, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV_SHM_FROM, me, 0, 0), -1);
        PxEq(957, Sys.Errno(), 11);                  // none of ours left: EAGAIN, no wait
        nint v1 = Sys.RecvShm(sb, sb + 4, sb + 8);
        PxEq(958, v1 > 0 && PeekLE32(sb + 4) == 51 && PeekLE32(v1) == 0xC0DE01 ? 1 : 0, 1);
        nint v2 = Sys.RecvShmFrom(jc, sb + 4, sb + 8);
        PxEq(959, v2 > 0 && PeekLE32(sb + 4) == 52 && PeekLE32(v2) == 0xC0DE02 ? 1 : 0, 1);
        PxEq(960, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV_SHM_FROM, 0, 0, 0), -1);
        PxEq(961, Sys.Errno(), 22);                  // no sender: EINVAL
        PxEq(962, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV_SHM_FROM, me, 0x10, 0), -1);
        PxEq(963, Sys.Errno(), 14);                  // a bad out-pointer: EFAULT
        Sys.Send(jc, IcMark | 4);
        PxEq(964, PxWaitStatus(jc), 0);
        Sys.ShmDestroy(jown);

        PxEq(905, PxInv(M12.Abi.SyscallABI.PI_CHECK), 0);
    }

    // The shm table (SHM_LIMIT objects in the whole
    // system): this process makes objects until ENOMEM -
    // more than 16, never more than the limit, every handle positive
    // and its own; one made last (a high id) maps and works; all destroyed,
    // the same number again (none leaked).
    private static void IcShmTable(nint sb)
    {
        int[] h = new int[M12.Abi.KernelConstants.SHM_LIMIT + 1];
        int n1 = IcShmFill(h);
        int err = Sys.Errno();
        int bad = 0;
        int i = 0;
        while (i < n1)
        {
            if (h[i] <= 0)
                bad = bad + 1;
            int j = 0;
            while (j < i)
            {
                if (h[j] == h[i])
                    bad = bad + 1;
                j = j + 1;
            }
            i = i + 1;
        }
        Console.WriteLine("ipccontract: {0} of {1} shm objects made here", n1, M12.Abi.KernelConstants.SHM_LIMIT);
        PxEq(920, n1 > 16 ? 1 : 0, 1);                // more than the old whole table
        PxEq(921, n1 <= M12.Abi.KernelConstants.SHM_LIMIT ? 1 : 0, 1);
        PxEq(922, err, 12);                          // ENOMEM: the table is full
        PxEq(923, bad, 0);
        nint va = 0;
        if (n1 > 0 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, Sys.GetPid(), 77, h[n1 - 1]) == 0)
            va = Sys.RecvShm(sb, sb + 4, sb + 8);
        PxEq(924, va > 0 && PeekLE32(sb + 4) == 77 ? 1 : 0, 1);
        if (va > 0)
        {
            PokeLE32(va, 0x51A7E);
            PxEq(925, PeekLE32(va), 0x51A7E);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SHM_DETACH, h[n1 - 1], 0, 0);
        }
        IcShmFree(h, n1);
        int n2 = IcShmFill(h);
        IcShmFree(h, n2);
        PxEq(926, n2, n1);
    }

    private static int IcShmFill(int[] h)
    {
        int n = 0;
        while (n < h.Length)
        {
            int x = Sys.ShmCreate(4096);
            if (x < 0)
                break;
            h[n] = x;
            n = n + 1;
        }
        return n;
    }

    private static void IcShmFree(int[] h, int n)
    {
        int k = 0;
        while (k < n)
        {
            Sys.ShmDestroy(h[k]);
            k = k + 1;
        }
    }

    // A queued message's sender is the process that sent it: its Pid, also
    // once it is gone - but never the NEW process its Pid names after the
    // counter wrapped around to it: -1 (ProcInfo 6 sets the counter:
    // CAP_SYS_ADMIN, which the shell gives this test).
    private static void IcWrap(nint sb)
    {
        int pw = Sys.PortCreate();
        PxEq(908, pw >= 0 ? 1 : 0, 1);
        int a = Sys.Fork();
        if (a == 0)
        {
            int ok = Sys.PortSend(pw, 0x5101) == 0 && Sys.Send(Sys.GetPpid(), 0x5102) == 0 ? 0 : 1;
            Sys.ExitStatus(ok);
        }
        PxEq(910, PxWaitStatus(a), 0);               // gone and reaped; its messages wait
        int a2 = Sys.Fork();
        if (a2 == 0)
            Sys.ExitStatus(Sys.PortSend(pw, 0x5103) == 0 ? 0 : 1);
        PxEq(911, PxWaitStatus(a2), 0);
        PxEq(919, ProcInfo(6, a), 0);
        int b = Sys.Fork();
        if (b == 0)
        {
            Sys.Sleep(5000);
            Sys.ExitStatus(0);
        }
        PxEq(912, b, a);                              // the counter came round to a's Pid
        PxEq(913, Sys.PortRecv(pw, sb), 0x5101);
        PxEq(914, PeekLE32(sb), -1);                  // not b
        PxEq(915, Sys.Recv(sb), 0x5102);
        PxEq(916, PeekLE32(sb), -1);
        PxEq(917, Sys.PortRecv(pw, sb), 0x5103);
        PxEq(918, PeekLE32(sb), a2);                  // gone, its Pid free: still its Pid
        Sys.Kill(b);
        PxWaitStatus(b);


        // the same for a direct delivery to a receiver already blocked: the
        // sender's Pid waits in the kernel (PendingWriteVal) until the
        // receiver next runs (SwitchTo). PI_PROC 14 / 13 leave exactly that
        // state in a child asleep - a write of the Pid the counter offers
        // next, as a delivery from a3, gone, would - then the Pid goes to a
        // new process; the child wakes, the write happens: it must say -1.
        nint slotw = Heap.Alloc(4);
        PokeLE32(slotw, 0x777);
        int sleeper = Sys.Fork();
        if (sleeper == 0)
        {
            Sys.Sleep(1500);                          // not run before its wake-up: SwitchTo writes then
            Sys.Send(Sys.GetPpid(), PeekLE32(slotw));
            Sys.ExitStatus(0);
        }
        int a3 = Sys.Fork();
        if (a3 == 0)
            Sys.ExitStatus(0);
        PxWaitStatus(a3);
        PxEq(940, ProcInfo(6, a3), 0);
        PxEq(941, ProcInfo(14, sleeper), 0);         // the child to leave it in
        PxEq(944, ProcInfo(13, slotw), 0);           // pending: a3's Pid, into its slotw
        int b3 = Sys.Fork();
        if (b3 == 0)
        {
            Sys.Sleep(5000);
            Sys.ExitStatus(0);
        }
        PxEq(942, b3, a3);                            // the Pid is taken again before the write
        PxEq(943, Sys.Recv(sb), -1);                  // what the child was told
        PxWaitStatus(sleeper);
        Sys.Kill(b3);
        PxWaitStatus(b3);
    }
}
