namespace M12.User;

/// <summary>
/// `test caps`: the capability model end to end (docs/EN/Capabilities.md).
/// The shell holds CAP_SYS_ADMIN (granted by Init) and grants it to this
/// test - so this process is "a process that received a capability from
/// its parent". Root itself is exercised by Init's boot probe (Init.
/// RootProbe: Init and its fork child), whose result is read back here.
///   R  root: the boot probe held; pid 1 is uid 0 / CAP_ALL; exactly two
///      uid-0 processes (Init, the VFS server); every other process is
///      uid 1 and holds nothing beyond what root granted it
///   S  root's spawned child (the shell): uid 1, exactly the granted bit
///   G  received capability: exactly CAP_SYS_ADMIN - its op works, every
///      other privileged op (RAWIO: IRQ, port I/O, device memory, raw
///      block; CAP_KILL; granting to a non-child) is refused
///   F  fork: the child inherits the exact set; the parent can only grant
///      bits it holds, only to a live child
///   E  exec: a fresh spawn and an execve from a CAP_SYS_ADMIN holder both
///      start with nothing (`capexec` checks itself: every privileged
///      syscall refused by default)
///   P  pid reuse: a reaped pid reads as nothing, cannot be granted to or
///      killed, and the unprivileged process that takes the slot over
///      starts with nothing
///   I  a pid or a handle alone gives nothing: a sibling cannot receive on
///      the victim's port, destroy or forward its shm, kill or signal it,
///      grant to it or wait for it; the parent still can
/// </summary>
public static partial class Test
{
    private const int CiCaps = M12.Abi.SyscallABI.CI_CAPS;
    private const int CiUid = M12.Abi.SyscallABI.CI_UID;
    private const int CiEuid = M12.Abi.SyscallABI.CI_EUID;
    private const int CiParent = M12.Abi.SyscallABI.CI_PARENT;
    private const int CapMaxPid = M12.Abi.KernelConstants.SLOT_LIMIT;

    private static void RunCapsTest()
    {
        PxBegin();
        int me = Sys.GetPid();
        nint sb = Heap.Alloc(16);
        if (Sys.AwaitCaps(Sys.CAP_SYS_ADMIN, 200) == 0)
        {
            TestVerdict.Fail("caps: no CAP_SYS_ADMIN from the shell (run it as `test caps` or `test all`)");
            return;
        }

        // ---- R: root ----
        PxEq(100, Sys.CapInfo(M12.Abi.SyscallABI.CI_PROBE_GET, 0), 0);
        PxEq(101, Sys.CapInfo(CiUid, 1), 0);
        PxEq(102, Sys.CapInfo(CiCaps, 1), Sys.CAP_ALL);
        int roots = 0;
        int oddUid = 0;
        int overGranted = 0;
        int rawio = 0;
        int rawioNotFromRoot = 0;
        int cs = 0;
        while (cs < CapMaxPid)
        {
            int p = ProcInfo(3, cs);           // the Pid in each slot (0: free) - syscalls take Pids
            if (p <= 0)
                p = -1;                        // CapInfo(-1): EINVAL, counted nowhere
            int uid = Sys.CapInfo(CiUid, p);
            if (uid == 0)
                roots = roots + 1;
            else if (uid > 0 && uid != 1)
                oddUid = oddUid + 1;
            int caps = Sys.CapInfo(CiCaps, p);
            if (uid == 1 && caps > 0)
            {
                if ((caps & ~(Sys.CAP_SYS_RAWIO | Sys.CAP_SYS_ADMIN)) != 0)
                    overGranted = overGranted + 1;
                if ((caps & Sys.CAP_SYS_RAWIO) != 0)
                {
                    rawio = rawio + 1;
                    if (Sys.CapInfo(CiParent, p) != 1)
                        rawioNotFromRoot = rawioNotFromRoot + 1;
                }
            }
            cs = cs + 1;
        }
        PxEq(103, roots, 2);                  // Init + the VFS server
        PxEq(104, oddUid, 0);
        PxEq(105, overGranted, 0);            // nobody non-root holds KILL/DAC/IPC/SETUID
        PxEq(106, rawio >= 2 ? 1 : 0, 1);     // fb.elf, keyboard.elf
        PxEq(107, rawioNotFromRoot, 0);       // ...each granted by Init itself

        // ---- S: root's spawned child (the shell) ----
        // the shell: my ancestor whose parent is Init (under `test all` my
        // parent is the runner, itself the shell's child)
        int sh = me;
        int hops = 0;
        while (hops < 8 && Sys.CapInfo(CiParent, sh) > 1)
        {
            sh = Sys.CapInfo(CiParent, sh);
            hops = hops + 1;
        }
        PxEq(200, Sys.CapInfo(CiParent, sh), 1);
        PxEq(201, Sys.CapInfo(CiUid, sh), 1);
        PxEq(202, Sys.CapInfo(CiCaps, sh), Sys.CAP_SYS_ADMIN);

        // ---- G: this process - CAP_SYS_ADMIN received from the shell ----
        PxEq(300, Sys.CapInfo(CiUid, me), 1);
        PxEq(301, Sys.CapInfo(CiEuid, me), 1);
        PxEq(302, Sys.CapInfo(CiCaps, me), Sys.CAP_SYS_ADMIN);
        PxEq(303, CapAdminOpRefused(), 0);    // the granted bit works
        PxEq(304, SmpInfo(160, 3), 1);        // the lock watcher: a lock let go ends a warned hold (Lockup.Test 3)
        PxEq(305, SmpInfo(160, 5), 0);        // the kernel's box on the screen is one CPU's at a time (PanicScreen.ClaimTest)
        CapRawioRefused(310);                 // ...and only that bit
        PxEq(320, Sys.KillSig(sh, M12.Abi.SyscallABI.SIGCHLD), -1); // no CAP_KILL
        PxEq(321, Sys.Errno(), 1);
        PxEq(322, Sys.CapGrant(sh, Sys.CAP_SYS_ADMIN), -1);        // not my child
        PxEq(323, Sys.Errno(), 1);
        PxEq(324, Sys.CapProbeSet(0), -1);                          // Init's alone
        PxEq(325, Sys.Errno(), 1);

        // ---- F: fork inherits exactly; grants need held bits + a live child ----
        int c = Sys.Fork();
        if (c == 0)
        {
            int bad = 0;
            int self = Sys.GetPid();
            if (Sys.CapInfo(CiCaps, self) != Sys.CAP_SYS_ADMIN)
                bad = bad + 1;
            if (Sys.CapInfo(CiUid, self) != 1)
                bad = bad + 1;
            if (Sys.CapInfo(CiParent, self) != me)
                bad = bad + 1;
            if (CapAdminOpRefused() != 0)
                bad = bad + 1;
            while (Sys.Recv(sb) < 0)          // stay alive for the grant checks
                Sys.Yield();
            Sys.ExitStatus(bad);
        }
        PxEq(400, Sys.CapGrant(c, Sys.CAP_SYS_RAWIO), -1);   // not held
        PxEq(401, Sys.Errno(), 1);
        PxEq(402, Sys.CapGrant(c, Sys.CAP_SYS_ADMIN | Sys.CAP_KILL), -1); // one bit not held
        PxEq(403, Sys.Errno(), 1);
        PxEq(404, Sys.CapGrant(c, 0), -1);
        PxEq(405, Sys.Errno(), 22);
        PxEq(406, Sys.CapGrant(c, 64), -1);                   // no such bit
        PxEq(407, Sys.Errno(), 22);
        PxEq(408, Sys.CapGrant(c, Sys.CAP_SYS_ADMIN), 0);     // held + my child
        PxEq(409, Sys.CapInfo(CiCaps, c), Sys.CAP_SYS_ADMIN); // nothing more
        Sys.Send(c, 1);
        PxEq(410, PxWaitStatus(c), 0);

        // ---- Z: a zombie (exited, not yet reaped) gets nothing ----
        int zb = Sys.Fork();
        if (zb == 0)
            Sys.ExitStatus(0);
        int zw = 0;
        while (zw < 200 && Sys.CapInfo(CiUid, zb) != -1)    // until it is DEAD
        {
            Sys.Sleep(5);
            zw = zw + 1;
        }
        PxEq(450, Sys.CapGrant(zb, Sys.CAP_SYS_ADMIN), -1);
        PxEq(451, Sys.Errno(), 3);                              // ESRCH, not "your child"
        PxEq(452, Sys.CapGrant(Sys.GetPid() + 100, Sys.CAP_SYS_ADMIN), -1);
        PxEq(453, Sys.Errno(), 3);                              // a Pid nobody has: ESRCH
        PxEq(454, PxWaitStatus(zb), 0);
        // The service registry: closed to ordinary processes; and a server
        // cannot hand the kernel another process's port (VFS.ELF probes
        // its own registry calls with FAT32.ELF's port: SYS_FAT_CRASH 8).
        PxEq(455, VcErr(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_LOOKUP, 4, 0), 1), 1);
        PxEq(456, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 8, 0, 0), 0);
        // SVC_GEN takes the lock-free path for a system server (a TRY call,
        // SyscallLocal): an ordinary process is refused all the same, as on
        // the shared path - EPERM, errno set, no generation leaked
        PxEq(457, VcErr(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_GEN, M12.Abi.SyscallABI.SVC_FAT32, 0), 1), 1);
        PxEq(458, VcErr(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_GEN, 999, 0), 1), 1);

        // ---- E: exec starts from nothing ----
        nint name = Sys.StrPtr("capexec");
        PxEq(500, CapRunChild(SpawnOne(name)), TestVerdict.EXIT_PASSED);   // fresh spawn
        c = Sys.Fork();
        if (c == 0)
        {
            // a CAP_SYS_ADMIN holder replaces its image: the grant must not
            // reach the new program
            nint argv = Heap.Alloc(32);
            PokePtr(argv, Sys.StrPtr("child"));
            PokePtr(argv + 8, Sys.StrPtr("--one"));
            PokePtr(argv + 16, name);
            PokePtr(argv + 24, 0);
            Sys.Execve(Sys.StrPtr("BIN/TEST.ELF"), argv);
            Sys.ExitStatus(99);               // execve failed
        }
        PxEq(501, PxWaitStatus(c), TestVerdict.EXIT_PASSED);

        // ---- P: pid reuse ----
        int reused = 0;
        int attempt = 0;
        while (attempt < 4 && reused == 0)
        {
            int x = Sys.Fork();
            if (x == 0)
                Sys.ExitStatus(0);            // inherited CAP_SYS_ADMIN, then gone
            int xSlot = ProcInfo(2, x);       // the slot: a new child lands there with a new Pid
            PxEq(600, PxWaitStatus(x), 0);
            PxEq(601, Sys.CapInfo(CiCaps, x), -1);
            PxEq(602, Sys.Errno(), 3);                         // ESRCH: nothing to read
            PxEq(603, Sys.CapGrant(x, Sys.CAP_SYS_ADMIN), -1);  // not a live child
            PxEq(604, Sys.Errno(), 3);                         // ESRCH: no such live process
            PxEq(605, Sys.Kill(x), -1);
            Sys.Sleep(20);                    // let the VFS server release the slot
            int z = SpawnOne(name);           // unprivileged: should land in x's slot
            if (ProcInfo(2, z) == xSlot && z != x)
                reused = 1;
            PxEq(606, CapRunChild(z), TestVerdict.EXIT_PASSED);
            attempt = attempt + 1;
        }
        PxEq(607, reused, 1);

        // ---- I: a pid / handle alone gives nothing ----
        int victim = Sys.Fork();
        if (victim == 0)
        {
            int port = Sys.PortCreate();
            int shm = Sys.ShmCreate(4096);
            Sys.Send(me, port);
            Sys.Send(me, shm);
            while (Sys.Recv(sb) < 0)
                Sys.Yield();
            Sys.ExitStatus(0);
        }
        int vPort = CapRecvWord(sb);
        int vShm = CapRecvWord(sb);
        PxEq(700, vPort >= 0 ? 1 : 0, 1);
        PxEq(701, vShm >= 0 ? 1 : 0, 1);
        int thief = Sys.Fork();
        if (thief == 0)
        {
            // a sibling holding CAP_SYS_ADMIN, knowing the victim's pid,
            // port handle and shm handle
            int bad = 0;
            bad = bad + CapRefused(Sys.PortRecv(vPort, 0), 1);
            bad = bad + CapRefused(Sys.ShmDestroy(vShm), 1);
            bad = bad + CapRefused(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, me, 7, vShm), 1);
            bad = bad + CapRefused(Sys.KillSig(victim, M12.Abi.SyscallABI.SIGTERM), 1);
            bad = bad + CapRefused(Sys.Kill(victim), 1);
            bad = bad + CapRefused(Sys.CapGrant(victim, Sys.CAP_SYS_ADMIN), 1);
            bad = bad + CapRefused(Sys.Wait(victim), 10);
            bad = bad + CapRefused(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_VFS, M12.Abi.SyscallABI.VOP_RECV, 0, 0), 1);
            Sys.ExitStatus(bad);
        }
        PxEq(702, PxWaitStatus(thief), 0);
        PxEq(703, Sys.CapInfo(CiUid, victim), 1);           // untouched
        PxEq(704, Sys.PortSend(vPort, 5), 0);               // its port still works
        PxEq(705, Sys.Kill(victim), 1);                     // the parent may
        PxEq(706, PxWaitStatus(victim), 137);

        PxKernelClean(900);
        if (pxBad == 0)
            TestVerdict.Pass("caps (root + root's fork child via the boot probe, root's spawned child, granted CAP_SYS_ADMIN: works and only it; fork inherits, exec and pid reuse start from nothing, a pid or handle alone gives nothing; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("caps: {0} of {1} checks failed", pxBad, pxChecks);
    }

    /// <summary>
    /// `capexec` (run by `test caps` as a fresh spawn and through execve
    /// from a CAP_SYS_ADMIN holder): this process must hold nothing, and
    /// every privileged syscall must be refused with EPERM. No call here
    /// can do damage if its gate were broken: no raw block write, no port
    /// output, a power-cut "remount" rather than arming one, a kill-free
    /// signal (SIGCHLD).
    /// </summary>
    private static void RunCapExecTest()
    {
        PxBegin();
        int self = Sys.GetPid();
        PxEq(1, Sys.CapInfo(CiCaps, self), 0);
        PxEq(2, Sys.CapInfo(CiUid, self), 1);
        PxEq(3, Sys.CapInfo(CiEuid, self), 1);
        PxEq(4, CapAdminOpRefused(), 1);
        CapRawioRefused(10);
        nint t = Sys.StrPtr("/TMP");
        PxEq(20, CapRefused(Sys.Unmount(t), 1), 0);
        PxEq(21, CapRefused(Sys.Mount(t), 1), 0);
        PxEq(22, CapRefused(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 1, 0, 0), 1), 0);
        PxEq(23, CapRefused(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_REGISTER_ENTRY, 0, 0, 0), 1), 0);
        PxEq(24, CapRefused(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SCHED_VERIFY, 99, 0, 0), 1), 0);
        PxEq(25, CapRefused(Sys.ConsoleOp(M12.Abi.SyscallABI.CON_REGISTER, 0, 0), 1), 0);
        PxEq(26, CapRefused(Sys.CapGrant(Sys.GetPpid(), Sys.CAP_SYS_ADMIN), 1), 0);
        PxEq(27, CapRefused(Sys.KillSig(Sys.GetPpid(), M12.Abi.SyscallABI.SIGCHLD), 1), 0);
        PxEq(28, CapRefused(Sys.KillSig(1, M12.Abi.SyscallABI.SIGCHLD), 1), 0);
        PxEq(29, CapRefused(Sys.CapProbeSet(0), 1), 0);
        PxEq(30, CapRefused(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_VFS, M12.Abi.SyscallABI.VOP_RECV, 0, 0), 1), 0);
        PxEq(31, CapRefused(SmpInfo(160, 0), 1), 0);        // the kernel stopped on purpose (0: no such way - nothing happens if the gate is broken)
        // the read-only siblings of the gated ops stay open
        PxEq(40, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 3, 0, 0) >= 0 ? 1 : 0, 1);
        PxEq(41, Sys.FatVerify(1, 0, 0) >= 0 ? 1 : 0, 1);
        if (pxBad == 0)
            TestVerdict.Pass("capexec (no capabilities; {0} privileged calls refused by default)", pxChecks);
        else
            TestVerdict.Fail("capexec: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // 1 if the CAP_SYS_ADMIN-only FAT_VERIFY undo was refused (EPERM).
    // errno is primed with EINVAL first: the server's own -1 for "nothing
    // to undo" does not set it, so a stale EPERM must not count.
    private static int CapAdminOpRefused()
    {
        Sys.CapInfo(CiCaps, -1);
        int r = Sys.FatVerify(30, 0, 0);
        if (r == -1 && Sys.Errno() == 1)
            return 1;
        return 0;
    }

    // Every CAP_SYS_RAWIO op refused (EPERM): IRQ, port read, device
    // memory, raw block read. Only reads - see RunBlkTest's own reasoning.
    private static void CapRawioRefused(int id)
    {
        nint buf = Heap.Alloc(512);
        PxEq(id, CapRefused(Sys.IrqBind(1), 1), 0);
        PxEq(id + 1, CapRefused(Sys.InB(0x3D4), 1), 0);
        PxEq(id + 2, CapRefused((int)Sys.MapDevice(0xB8000, 4096), 1), 0);     // (-1: an nint)
        PxEq(id + 3, CapRefused(Sys.BlkRead(0, buf), 1), 0);
        Heap.Free(buf);
    }

    // 0 if r is -1 with errno `want`, else 1 (and the values are shown).
    private static int CapRefused(int r, int want)
    {
        int e = Sys.Errno();
        if (r == -1 && e == want)
            return 0;
        Console.Write(" [refused? r=");
        Console.Write(r);
        Console.Write(" errno=");
        Console.Write(e);
        Console.Write(" want ");
        Console.Write(want);
        Console.Write("]");
        return 1;
    }

    private static int CapRunChild(int pid)
    {
        if (pid < 0)
            return -1;
        return PxWaitStatus(pid);
    }

    private static int CapRecvWord(nint sb)
    {
        int tries = 0;
        while (tries < 2000)
        {
            int m = Sys.Recv(sb);
            if (m != -1)
                return m;
            Sys.Yield();
            tries = tries + 1;
        }
        return -1;
    }
}
