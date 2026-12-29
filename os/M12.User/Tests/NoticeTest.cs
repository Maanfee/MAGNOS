namespace M12.User;

/// <summary>
/// `test notice`: what the base services promise even under pressure.
///   A  a full port loses no kernel notice: with its queue filled by an
///      ordinary sender, the alarm (RPC timeout) and a service-death notice
///      still arrive - first, sender 0 - and a second death notice of the
///      same service replaces the first instead of adding; then all 32
///      queued messages, in order (IPC.PortNote). Notices only into the
///      caller's own port.
///   B  a port handle is a name, not a permission: knowing FAT32.ELF's
///      port, an ordinary process can neither send to it nor receive from
///      it, and the file system keeps serving; on an ordinary port one
///      sender gets at most half the queue (two senders: 16 + 16), the
///      owner the rest.
///   C  no signal window, no false promise: a fork whose window cannot be
///      mapped fails (ENOMEM); a process started without one refuses a
///      catching handler (ENOMEM) while SIG_IGN / SIG_DFL still work.
/// </summary>
public static partial class Test
{
    private static int NtInv(int op, int a, int b)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, op, a, b);
    }

    private static void NtSigFail(int on)
    {
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FRAME_TEST, M12.Abi.SyscallABI.FT_SIGFAIL, on, 0);
    }

    private static void RunNoticeTest()
    {
        PxBegin();
        nint sb = Heap.Alloc(16);

        // ---- A: kernel notices into a full port ----
        int p = Sys.PortCreate();
        int ok = 0;
        int i = 0;
        while (i < 32)
        {
            if (Sys.PortSend(p, 0x11000000 | i) == 0)
                ok = ok + 1;
            i = i + 1;
        }
        PxEq(100, ok, 32);
        PxEq(101, VcErr(Sys.PortSend(p, 1), 11), 1);                          // full
        PxEq(102, NtInv(M12.Abi.SyscallABI.PI_NOTE_ALARM, p, 0x77), 0);
        Sys.Sleep(40);                                                        // the alarm fires (1 ms)
        PxEq(103, NtInv(M12.Abi.SyscallABI.PI_NOTE_DEAD, p, M12.Abi.SyscallABI.SVC_RAMFS), 0);
        PxEq(104, NtInv(M12.Abi.SyscallABI.PI_NOTE_DEAD, p, M12.Abi.SyscallABI.SVC_RAMFS), 0);
        PxEq(105, VcErr(NtInv(M12.Abi.SyscallABI.PI_NOTE_ALARM, 12345, 1), 1), 1);  // not my port
        int alarms = 0;
        int deaths = 0;
        int regular = 0;
        int order = 0;
        int notesFirst = 1;
        int kernelSender = 1;
        int got = 0;
        while (regular < 32 && got < 40)
        {
            int m = Sys.PortRecv(p, sb);
            got = got + 1;
            int tag = (m >> 24) & 255;
            if (tag == 0x41 || tag == 0x44)
            {
                if (regular != 0)
                    notesFirst = 0;
                if (PeekLE32(sb) != 0)
                    kernelSender = 0;
                if (m == (M12.Abi.SyscallABI.SVC_MSG_ALARM | 0x77))
                    alarms = alarms + 1;
                if (tag == 0x44 && (m & 255) == M12.Abi.SyscallABI.SVC_RAMFS)
                    deaths = deaths + 1;
            }
            else
            {
                if (m != (0x11000000 | regular))
                    order = order + 1;
                regular = regular + 1;
            }
        }
        PxEq(106, alarms, 1);                  // the timeout was not lost
        PxEq(107, deaths, 1);                  // the death was not lost - and coalesced
        PxEq(108, notesFirst, 1);
        PxEq(109, kernelSender, 1);
        PxEq(110, regular, 32);
        PxEq(111, order, 0);
        PxKernelClean(112);                    // IPC accounting holds with notices

        // ---- B: a handle is not a permission ----
        int h = NtInv(M12.Abi.SyscallABI.PI_SVC_PORT, M12.Abi.SyscallABI.SVC_FAT32, 0);
        PxEq(200, h >= 0 ? 1 : 0, 1);
        int refused = 0;
        i = 0;
        while (i < 64)
        {
            if (VcErr(Sys.PortSend(h, 0x43000000 | i), 1) == 1)
                refused = refused + 1;
            i = i + 1;
        }
        PxEq(201, refused, 64);                                               // EPERM, nothing queued
        PxEq(202, VcErr(Sys.PortRecv(h, sb), 1), 1);
        nint buf = Heap.Alloc(256);
        PxEq(203, Sys.FatRead("README.TXT", buf), 71);                        // FAT32 still serves

        // the first sender stays alive while the second sends (a dead
        // sender's pid could be reused by the second one)
        int me = Sys.GetPid();
        int q = Sys.PortCreate();
        int c1 = Sys.Fork();
        if (c1 == 0)
        {
            int n = 0;
            int k = 0;
            while (k < 40)
            {
                if (Sys.PortSend(q, 1) == 0)
                    n = n + 1;
                k = k + 1;
            }
            Sys.Send(me, 0x5000 + n);
            while (Sys.Recv(sb) < 0)
                Sys.Yield();
            Sys.ExitStatus(0);
        }
        int s1 = Sys.Recv(sb) - 0x5000;
        PxEq(210, s1, 16);                                                    // half the queue
        int c = Sys.Fork();
        if (c == 0)
        {
            int n = 0;
            int k = 0;
            while (k < 40)
            {
                if (Sys.PortSend(q, 2) == 0)
                    n = n + 1;
                k = k + 1;
            }
            Sys.ExitStatus(n);
        }
        int s2 = PxWaitStatus(c);
        PxEq(211, s2, 16);                                                    // a second sender still got in
        Sys.Send(c1, 1);
        PxWaitStatus(c1);
        int queued = 0;
        if (s1 > 0)
            queued = queued + s1;
        if (s2 > 0)
            queued = queued + s2;
        if (queued == 32)
            PxEq(212, VcErr(Sys.PortSend(q, 3), 11), 1);                      // now really full
        else
            PxEq(212, queued, 32);
        i = 0;
        while (i < queued)                                                    // exactly what is there: never block
        {
            Sys.PortRecv(q, sb);
            i = i + 1;
        }
        PxEq(213, Sys.PortSend(q, 4), 0);                                     // the owner itself: no cap
        Sys.PortRecv(q, sb);

        // ---- C: signal window ----
        NtSigFail(1);
        int f = Sys.Fork();
        if (f == 0)
            Sys.ExitStatus(0);                                                // must not exist
        PxEq(300, f < 0 ? 1 : 0, 1);
        if (f < 0)
            PxEq(301, Sys.Errno(), 12);
        else
            PxWaitStatus(f);
        NtSigFail(0);
        f = Sys.Fork();
        if (f == 0)
            Sys.ExitStatus(Sys.Signal(M12.Abi.SyscallABI.SIGUSR1, Sys.TestSigHandlerAddr()) < 0 ? 1 : 0);
        PxEq(302, PxWaitStatus(f), 0);                                        // a normal fork: handlers work
        NtSigFail(1);
        c = SpawnTestChild(SEL_SIGPAGES, -1);
        NtSigFail(0);
        PxEq(303, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(304, PxWaitStatus(c), 0);                                    // refused ENOMEM; IGN/DFL fine
        PxKernelClean(310);

        if (pxBad == 0)
            TestVerdict.Pass("notice (a full port loses no alarm and no death notice - delivered first, coalesced per kind, accounting intact; a service port refuses ordinary senders and the FS keeps serving; one sender gets at most half a port's queue; no signal window: fork ENOMEM, catching handler ENOMEM, SIG_IGN/SIG_DFL fine; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("notice: {0} of {1} checks failed", pxBad, pxChecks);
    }
}
