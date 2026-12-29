namespace M12.User;

/// <summary>
/// `test proclist` (CAP_SYS_ADMIN from the runner): the kernel's process
/// registry (Process/ProcessRegistry.cs, docs/EN/ProcessList.md) through
/// PI_PROC, and - step 3 - syscalls that name processes by Pid:
///   A  the invariants hold (every slot in use listed once, Pids unique);
///      Init is Pid 1; getpid() is this process's Pid, which leads back to
///      its slot
///   B  create: with the counter moved far past every slot number (a Pid
///      taken for a slot - or the other way round - shows), eight children
///      get eight new Pids, each higher than every Pid before; fork returns
///      the Pid; the count follows
///   C  a zombie keeps its Pid: a child that exited and was not reaped is
///      still found by Pid, and a new child does not get that Pid
///   D  reap: wait returns the Pid, the Pids go, the slots come back - and a
///      child in a reused slot gets a new Pid, not its slot's old one
///   E  the wrap: with the counter set just below PidMax, the next Pids
///      wrap to 2 and skip every Pid still registered
///   F  the boundary: in a child getpid / getppid / setsid / getpgid speak
///      Pids; kill and wait of an unknown Pid fail as for a free slot
/// </summary>
public static partial class Test
{
    private static int ProcInfo(int what, nint arg)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_PROC, what, arg);
    }

    // a child that exits at once (status 0); its Pid
    private static int ProcChild()
    {
        int c = Sys.Fork();
        if (c == 0)
            Sys.ExitStatus(0);
        return c;
    }

    // F: a child that checks the Pid calls from inside (status = the first
    // failed check, 0 = all held)
    private static int ProcBoundaryChild(int parentPid)
    {
        int c = Sys.Fork();
        if (c != 0)
            return c;
        int mine = Sys.GetPid();
        int st = 0;
        if (ProcInfo(3, ProcInfo(7, 0)) != mine)
            st = 1;                                              // getpid: the Pid of my slot
        else if (Sys.GetPpid() != parentPid)
            st = 2;
        else if (Sys.SetSid() != mine)
            st = 3;                                              // a new session, named by my Pid
        else if (Sys.GetSid(0) != mine || Sys.GetPgid(0) != mine || Sys.GetPgid(mine) != mine)
            st = 4;
        Sys.ExitStatus(st);
        return 0;
    }

    private static void RunProcListTest()
    {
        PxBegin();
        // A
        PxEq(1, ProcInfo(1, 0), 0);
        PxEq(2, ProcInfo(3, 1), 1);                              // Init: Pid 1
        int myPid = Sys.GetPid();                                // syscalls name processes by Pid
        int me = ProcInfo(7, 0);                                 // my slot
        PxEq(3, myPid > 1 ? 1 : 0, 1);
        PxEq(4, ProcInfo(2, myPid), me);
        PxEq(5, ProcInfo(2, 0), -1);
        PxEq(6, ProcInfo(2, ProcInfo(5, 0) + 5), -1);
        PxEq(7, ProcInfo(3, me), myPid);

        // B - eight children, Pids from the counter (moved past every slot)
        PxEq(9, ProcInfo(6, 1000), 0);
        int n0 = ProcInfo(0, 0);
        int[] slot = new int[8];
        int[] pid = new int[8];
        int k = 0;
        int last = ProcInfo(4, 0) - 1;
        int rising = 1;
        while (k < 8)
        {
            pid[k] = ProcChild();                                // fork returns the Pid
            slot[k] = ProcInfo(2, pid[k]);
            if (pid[k] <= last || pid[k] < 1000 || slot[k] <= 0)
                rising = 0;
            last = pid[k];
            k = k + 1;
        }
        PxEq(10, rising, 1);                                     // each higher than every Pid before
        PxEq(11, ProcInfo(0, 0), n0 + 8);                        // zombies are still registered
        PxEq(12, ProcInfo(1, 0), 0);
        k = 0;
        int found = 0;
        while (k < 8)
        {
            if (ProcInfo(3, slot[k]) == pid[k])
                found = found + 1;
            k = k + 1;
        }
        PxEq(13, found, 8);

        // C - a zombie keeps its Pid
        int zPid = pid[0];
        int fPid = ProcChild();
        PxEq(20, fPid != zPid && fPid > last ? 1 : 0, 1);
        PxEq(21, ProcInfo(2, zPid), slot[0]);                    // the unreaped one, still by Pid
        PxEq(22, PxWaitStatus(fPid), 0);

        // D - reap: wait returns the Pid (PxWaitStatus checks), Pids go, slots come back with new Pids
        k = 0;
        while (k < 8)
        {
            PxEq(30 + k, PxWaitStatus(pid[k]), 0);
            k = k + 1;
        }
        PxEq(40, ProcInfo(0, 0), n0);
        PxEq(41, ProcInfo(2, zPid), -1);                         // gone with its process
        PxEq(42, ProcInfo(1, 0), 0);
        int aPid = ProcChild();                                  // most likely in a slot used above
        PxEq(43, aPid > fPid ? 1 : 0, 1);                        // a new Pid, not the slot's old one
        PxEq(44, PxWaitStatus(aPid), 0);

        // E - the wrap skips every Pid still registered
        PxEq(50, ProcInfo(6, ProcInfo(5, 0) - 2), 0);           // counter: PidMax - 2
        int p1 = ProcChild();
        int p2 = ProcChild();
        int p3 = ProcChild();
        int w2 = ProcInfo(2, p2);
        int w3 = ProcInfo(2, p3);
        PxEq(51, p1, ProcInfo(5, 0) - 2);
        PxEq(52, p2, ProcInfo(5, 0) - 1);                        // the last Pid there is
        PxEq(53, p3 >= 2 && p3 < p1 ? 1 : 0, 1);                 // then wrapped to the low end
        PxEq(54, w3 > 0 && p3 != 1 && p3 != myPid ? 1 : 0, 1);   // never a registered Pid
        int clash = 0;
        int s = 0;
        while (s < 24)
        {
            int ps = ProcInfo(3, s);
            if (s != w2 && ps == p2)
                clash = clash + 1;
            if (s != w3 && ps == p3)
                clash = clash + 1;
            s = s + 1;
        }
        PxEq(55, clash, 0);
        PxEq(56, PxWaitStatus(p1), 0);
        PxEq(57, PxWaitStatus(p2), 0);
        PxEq(58, PxWaitStatus(p3), 0);
        PxEq(59, ProcInfo(1, 0), 0);
        PxEq(60, ProcInfo(6, 1), -1);                            // 1 is Init's: refused

        // F - the boundary, from a child; unknown Pids
        PxEq(61, ProcInfo(6, 2000), 0);
        int bc = ProcBoundaryChild(myPid);
        PxEq(62, bc >= 2000 ? 1 : 0, 1);
        PxEq(63, PxWaitStatus(bc), 0);
        PxEq(64, Sys.Wait(bc), -1);                              // reaped: no such child any more
        PxEq(65, Sys.KillSig(bc, 15), -1);                       // gone: as a free slot
        PxEq(66, Sys.GetPgid(bc), -1);
        PxEq(67, ProcInfo(1, 0), 0);

        // G - kills a CPU does not let happen at once (SMP.StopRemote gave up;
        // injected, PI_PROC 10) are deferred, more of them than the 16 the old
        // table held: each is reported done because each is kept, and each
        // child dies of it once the CPU answers (RetryKills)
        int nk = 20;
        int[] kc = new int[nk];
        int k2 = 0;
        while (k2 < nk)
        {
            kc[k2] = Sys.Fork();
            if (kc[k2] == 0)
            {
                Sys.Sleep(4000);
                Sys.ExitStatus(0);                               // never reached when killed
            }
            k2 = k2 + 1;
        }
        int def0 = ProcInfo(12, 0);
        PxEq(80, ProcInfo(10, nk), 0);                           // the next nk StopGroups fail
        int killed = 0;
        k2 = 0;
        while (k2 < nk)
        {
            if (Sys.Kill(kc[k2]) == 1)                           // 1 = done (SYS_KILL)
                killed = killed + 1;
            k2 = k2 + 1;
        }
        PxEq(81, killed, nk);
        PxEq(82, ProcInfo(12, 0) - def0, nk);                    // every one deferred
        // still pending now: at most nk. Not exactly nk - the BSP's tick retries
        // them at any moment (RetryKills), and on a slower machine (each deferral
        // also writes a console line) most were carried out already when this
        // looked (1 != 20). That none is lost is 84: a dropped kill
        // lets its child exit 0 after its sleep, not die of SIGKILL.
        int pendingNow = ProcInfo(11, 0);
        PxEq(83, pendingNow >= 0 && pendingNow <= nk ? 1 : 0, 1);
        int byKill = 0;
        k2 = 0;
        while (k2 < nk)
        {
            if (PxWaitStatus(kc[k2]) == 128 + 9)
                byKill = byKill + 1;                             // SIGKILL, not its own exit
            k2 = k2 + 1;
        }
        PxEq(84, byKill, nk);
        PxEq(85, ProcInfo(11, 0), 0);
        ProcInfo(10, 0);

        PxKernelClean(70);
        if (pxBad == 0)
            TestVerdict.Pass("proclist (the process registry: a List of control blocks, Pids from a counter - Init 1, rising, a zombie keeps its Pid, a reused slot gets a new one, the wrap skips registered Pids; syscalls take and return Pids - fork, wait, getpid, getppid, setsid, getpgid; invariants clean; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("proclist: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
    }
}
