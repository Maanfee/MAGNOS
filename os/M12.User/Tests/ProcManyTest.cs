namespace M12.User;

/// <summary>
/// `test procmany` - step 7 of docs/EN/ProcessList.md: no process table size,
/// only the SLOT_LIMIT ceiling (the kernel-stack window).
///   A  300 processes one after another (fork, exit, wait): every Pid new
///      and rising, every one in the same slot - nothing leaks a slot
///   B  200 at once (each blocked in Recv until killed): more than the slots
///      made at boot, so the kernel grows its table (PI_PROC 8 / 9); every
///      Pid unique, every slot distinct; all killed and reaped. Done twice:
///      the second round leaves the free frames exactly where the first
///      did (the new slots' blocks stay, nothing else does)
///   C  fork until the kernel says EAGAIN: that happens only near
///      SLOT_LIMIT, the slots made are then SLOT_LIMIT, and Exec is EAGAIN,
///      too; all released. On a machine whose memory does not hold that
///      many (1 GB) it stops with PmReserve frames left, and says so: run
///      dry, the test itself was killed and its children kept the memory
///   D  another 200 at once after C: frames back where C left them, and C
///      kept exactly its new slots' blocks (33 frames each)
/// and the kernel's invariants (registry, wait queues, memory) clean.
/// </summary>
public static partial class Test
{
    private const int PmLimit = M12.Abi.KernelConstants.SLOT_LIMIT;
    private const int PmReserve = 16384;        // 64 MB
    private static int[] pmPid;

    // a child that waits in Recv until it is killed; its Pid (or < 0)
    private static int PmBlocked()
    {
        int c = Sys.Fork();
        if (c == 0)
        {
            while (true)
                Sys.Recv(0);
        }
        return c;
    }

    // kill and reap the first n of pmPid: how many were reaped by their Pid
    private static int PmRelease(int n)
    {
        int i = 0;
        while (i < n)
        {
            Sys.Kill(pmPid[i]);
            i = i + 1;
        }
        int ok = 0;
        i = 0;
        while (i < n)
        {
            if (Sys.Wait(pmPid[i]) == pmPid[i])
                ok = ok + 1;
            i = i + 1;
        }
        return ok;
    }

    // n blocked children at once, checked and released; the free frames after
    private static int PmRound(int id, int n)
    {
        int k = 0;
        int made = 0;
        while (k < n)
        {
            pmPid[k] = PmBlocked();
            if (pmPid[k] > 0)
                made = made + 1;
            k = k + 1;
        }
        PxEq(id, made, n);
        int dup = 0;
        int noSlot = 0;
        int a = 0;
        while (a < n)
        {
            int sa = ProcInfo(2, pmPid[a]);
            if (sa <= 0)
                noSlot = noSlot + 1;
            int b = a + 1;
            while (b < n)
            {
                if (pmPid[b] == pmPid[a] || ProcInfo(2, pmPid[b]) == sa)
                    dup = dup + 1;
                b = b + 1;
            }
            a = a + 1;
        }
        PxEq(id + 1, dup, 0);                                    // unique Pids, distinct slots
        PxEq(id + 2, noSlot, 0);
        PxEq(id + 3, ProcInfo(9, 0) >= n ? 1 : 0, 1);            // the table grew to hold them
        PxEq(id + 4, ProcInfo(1, 0), 0);
        PxEq(id + 5, PmRelease(made), made);
        PxEq(id + 6, ProcInfo(1, 0), 0);
        Sys.Sleep(50);                                           // the VFS server takes the exits
        return Sys.MemFree();
    }

    private static void RunProcManyTest()
    {
        PxBegin();
        pmPid = new int[PmLimit + 8];
        int n0 = ProcInfo(0, 0);

        // A - one after another
        int firstSlot = -1;
        int last = 0;
        int bad = 0;
        int i = 0;
        while (i < 300)
        {
            int c = Sys.Fork();
            if (c == 0)
                Sys.ExitStatus(0);
            int s = ProcInfo(2, c);
            if (firstSlot < 0)
                firstSlot = s;
            if (c <= last || s != firstSlot || s <= 0)
                bad = bad + 1;
            last = c;
            if (PxWaitStatus(c) != 0)
                bad = bad + 1;
            i = i + 1;
        }
        PxEq(1, bad, 0);
        PxEq(2, ProcInfo(0, 0), n0);

        // B - 200 at once, twice
        int grew0 = ProcInfo(8, 0);
        int f1 = PmRound(10, 200);
        PxEq(20, ProcInfo(8, 0) >= grew0 ? 1 : 0, 1);
        PxEq(21, ProcInfo(9, 0) >= 200 ? 1 : 0, 1);
        int f2 = PmRound(30, 200);
        int slotsB = ProcInfo(9, 0);
        PxEq(40, f2 - f1 >= -8 && f2 - f1 <= 8 ? 1 : 0, 1);      // the same frames free again

        // C - to the ceiling
        int made = 0;
        int err = 0;
        int dry = 0;
        while (made < PmLimit + 8)
        {
            if (Sys.MemFree() < PmReserve)
            {
                dry = 1;
                break;
            }
            int c = PmBlocked();
            if (c < 0)
            {
                err = Sys.Errno();
                break;
            }
            pmPid[made] = c;
            made = made + 1;
        }
        if (dry != 0)
            PxEq(50, made >= 200 ? 1 : 0, 1);                    // memory's end, not the table's
        else
        {
            PxEq(50, err, 11);                                   // EAGAIN at the ceiling
            // ... and so for a new program (was `test table`)
            int ex = ExecChild();
            int exErr = Sys.Errno();
            PxEq(57, ex < 0 && exErr == 11 ? 1 : 0, 1);
            if (ex > 0)
            {
                Sys.Kill(ex);
                Sys.Wait(ex);
            }
            PxEq(51, made >= PmLimit - 64 && made < PmLimit ? 1 : 0, 1);
            PxEq(52, ProcInfo(9, 0), PmLimit);                   // every slot made
        }
        PxEq(53, ProcInfo(0, 0), n0 + made);
        PxEq(54, ProcInfo(1, 0), 0);
        PxEq(55, PmRelease(made), made);
        PxEq(56, ProcInfo(0, 0), n0);
        Sys.Sleep(50);
        int fc = Sys.MemFree();

        // D - after C the frames are where C left them; what C kept is exactly
        // the new slots' blocks (each: its argument block, ARG_MAX / 4096
        // frames, and its machine area, one frame - made once, kept for the
        // slot's next process)
        int f3 = PmRound(60, 200);
        PxEq(70, f3 - fc >= -8 && f3 - fc <= 8 ? 1 : 0, 1);
        int kept = (ProcInfo(9, 0) - slotsB) * (131072 / 4096 + 1);
        PxEq(72, f1 - fc - kept >= -8 && f1 - fc - kept <= 8 ? 1 : 0, 1);
        PxEq(71, Sys.MemVerify(), 0);

        PxKernelClean(80);
        if (pxBad == 0 && dry != 0)
            TestVerdict.Pass("procmany (no process table size: 300 in sequence, 200 at once twice; {0} at once until 64 MB of memory were left - the ceiling was not reached on this machine; {1} checks)", made, pxChecks);
        else if (pxBad == 0)
            TestVerdict.Pass("procmany (no process table size: 300 in sequence - new Pid, same slot; 200 at once twice - the table grows, the frames come back; {0} at once up to the ceiling, then EAGAIN; {1} checks)", made, pxChecks);
        else
        {
            Console.Write(" procmany: C made ");
            Console.Write(made);
            Console.Write(", slots ");
            Console.Write(ProcInfo(9, 0));
            Console.Write(", frames ");
            Console.Write(f1);
            Console.Write(" ");
            Console.Write(f2);
            Console.Write(" ");
            Console.Write(fc);
            Console.Write(" ");
            Console.Write(f3);
            Console.WriteLine();
            TestVerdict.Fail("procmany: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
        }
    }
}
