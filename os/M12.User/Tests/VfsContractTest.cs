namespace M12.User;

/// <summary>
/// `test vfscontract`: one section per rule of docs/EN/VFSContract.md, each
/// checking what a process sees and, at the end, the VFS's own fd
/// accounting (SYS_FD_INFO 4: VFS.VerifyFds) and the kernel invariants.
///   A  open/close/read/write and their errors (ENOENT, EFAULT, EBADF -
///      also for the wrong direction, EINVAL, EOF); a hard link
///   B  fd rules across fork (shared offset), execve (kept) and spawn
///      (not inherited)
///   C  dup shares the offset, a second open does not
///   D  pipe EOF once the last writer is gone; EPIPE / SIGPIPE once the
///      last reader is
///   E  blocked reader / writer woken by the other side
///   F  a crashed process's fds are closed (pipe EOF, OFD refcount)
///   G  mount / unmount (busy, remount), and the file-system server
///      crashing or hanging: EIO, restart, data and open fds survive
///   H  concurrent clients, pointer and length validation
///   I  a file whose name goes while it is open (unlink, rename over it) on
///      /TMP and on FAT32: its data and identity stay until the last close,
///      which frees the space; the same over a server restart (with G)
/// Needs CAP_SYS_ADMIN for G and parts of I (the shell grants it).
/// </summary>
public static partial class Test
{
    private const int VcRdwrCreat = 14;   // O_CREAT | O_RDWR | O_TRUNC
    private const int VcLen = 5000;

    private static int VcPat(int i) { return (i * 7 + 3) & 255; }

    private static void VcFill(nint buf, int n, int salt)
    {
        int i = 0;
        while (i < n)
        {
            PokeByte(buf + i, (VcPat(i) + salt) & 255);
            i = i + 1;
        }
    }

    private static int VcSame(nint buf, int n, int salt, int from)
    {
        int i = 0;
        while (i < n)
        {
            if (PeekByte(buf + i) != ((VcPat(from + i) + salt) & 255))
                return 0;
            i = i + 1;
        }
        return 1;
    }

    // -1 with errno e -> 1, else 0
    private static int VcErr(int r, int e)
    {
        if (r == -1 && Sys.Errno() == e)
            return 1;
        return 0;
    }

    private static void RunVfsContractTest()
    {
        PxBegin();
        nint buf = Heap.Alloc(8192);
        nint rb = Heap.Alloc(8192);
        nint pp = Heap.Alloc(16);
        nint sb = Heap.Alloc(16);
        VcFill(buf, VcLen, 0);

        // ---- A: open / read / write / close ----
        PxEq(100, VcErr(Sys.Open("VCMISS.TXT", 0), 2), 1);
        PxEq(101, VcErr(Sys.OpenPtr(0x10, 0), 14), 1);
        PxEq(102, VcErr(Sys.Read(99, rb, 4), 9), 1);
        PxEq(103, VcErr(Sys.FWrite(-1, buf, 4), 9), 1);
        PxEq(104, VcErr(Sys.Close(99), 9), 1);
        int fd = Sys.Open("VC1.TXT", VcRdwrCreat);
        PxEq(105, fd >= 0 ? 1 : 0, 1);
        PxEq(106, Sys.FWrite(fd, buf, VcLen), VcLen);
        PxEq(107, Sys.Lseek(fd, 0, 0), 0);
        PxEq(108, Sys.Read(fd, rb, VcLen), VcLen);
        PxEq(109, VcSame(rb, VcLen, 0, 0), 1);
        PxEq(110, Sys.Read(fd, rb, 16), 0);                    // EOF
        Sys.Lseek(fd, 0, 0);
        PxEq(111, VcErr(Sys.Read(fd, 0x10, 4), 14), 1);
        PxEq(112, VcErr(Sys.FWrite(fd, 0x10, 4), 14), 1);
        PxEq(113, VcErr(Sys.Read(fd, rb, -1), 22), 1);
        PxEq(114, Sys.Read(fd, rb, 0), 0);
        PxEq(115, Sys.Lseek(fd, 0, 1), 0);                      // failed calls moved nothing
        PxEq(116, Sys.Close(fd), 0);
        PxEq(117, VcErr(Sys.Close(fd), 9), 1);
        int fr = Sys.Open("VC1.TXT", 0);
        int fw = Sys.Open("VC1.TXT", 1);
        PxEq(118, VcErr(Sys.FWrite(fr, buf, 1), 9), 1);         // not open for writing
        PxEq(119, VcErr(Sys.Read(fw, rb, 1), 9), 1);            // not open for reading
        Sys.Close(fr);
        Sys.Close(fw);
        PxEq(120, Sys.Pipe(pp), 0);
        int pr = PeekLE32(pp);
        int pw = PeekLE32(pp + 4);
        PxEq(121, VcErr(Sys.Read(pw, rb, 1), 9), 1);            // the write end
        PxEq(122, VcErr(Sys.FWrite(pr, buf, 1), 9), 1);         // the read end
        Sys.Close(pr);
        Sys.Close(pw);

        // a hard link on /TMP: the same file by another name, also after the
        // first name is gone (was `test vfs`)
        nint la = Sys.StrPtr("/TMP/VCLA");
        nint lb = Sys.StrPtr("/TMP/VCLB");
        Sys.Unlink(la);
        Sys.Unlink(lb);
        int lf = Sys.OpenPtr(la, VcRdwrCreat);
        PxEq(130, Sys.FWrite(lf, buf, 64), 64);
        Sys.Close(lf);
        PxEq(131, Sys.Link(la, lb), 0);
        lf = Sys.OpenPtr(lb, 0);
        PxEq(132, Sys.Read(lf, rb, 100), 64);
        PxEq(133, VcSame(rb, 64, 0, 0), 1);
        Sys.Close(lf);
        PxEq(134, Sys.Unlink(la), 0);
        PxEq(135, VcErr(Sys.OpenPtr(la, 0), 2), 1);
        lf = Sys.OpenPtr(lb, 0);
        PxEq(136, Sys.Read(lf, rb, 100), 64);
        Sys.Close(lf);
        // a new file does not get the bytes of the name that is left, and
        // that name is still a whole file (written and cut through it)
        nint lc = Sys.StrPtr("/TMP/VCLC");
        Sys.Unlink(lc);
        lf = Sys.OpenPtr(lc, VcRdwrCreat);
        PxEq(137, Sys.FWrite(lf, buf + 64, 64), 64);
        Sys.Close(lf);
        lf = Sys.OpenPtr(lb, 0);
        PxEq(138, Sys.Read(lf, rb, 100), 64);
        PxEq(139, VcSame(rb, 64, 0, 0), 1);
        Sys.Close(lf);
        lf = Sys.OpenPtr(lb, 10);          // O_RDWR | O_TRUNC, no O_CREAT
        PxEq(140, Sys.FWrite(lf, buf, 8), 8);
        Sys.Close(lf);
        lf = Sys.OpenPtr(lb, 0);
        PxEq(141, Sys.Read(lf, rb, 100), 8);
        Sys.Close(lf);
        lf = Sys.OpenPtr(lc, 0);
        PxEq(142, Sys.Read(lf, rb, 100), 64);
        PxEq(143, VcSame(rb, 64, 0, 64), 1);
        Sys.Close(lf);
        PxEq(144, Sys.Unlink(lb), 0);
        PxEq(145, Sys.Unlink(lc), 0);

        // ---- B: fork shares, execve keeps, spawn does not inherit ----
        fd = Sys.Open("VC1.TXT", 0);
        Sys.Read(fd, rb, 10);
        int c = Sys.Fork();
        if (c == 0)
        {
            int bad = 0;
            if (Sys.Read(fd, rb, 4) != 4 || VcSame(rb, 4, 0, 10) == 0)
                bad = 1;
            Sys.ExitStatus(bad);
        }
        PxEq(200, PxWaitStatus(c), 0);
        PxEq(201, Sys.Lseek(fd, 0, 1), 14);                    // the child moved the shared offset
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(fd);
            Sys.ExitStatus(0);
        }
        PxEq(202, PxWaitStatus(c), 0);
        PxEq(203, Sys.Read(fd, rb, 1), 1);                      // the child's close was its own
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Dup2(fd, 9);
            Sys.Lseek(9, 20, 0);
            nint argv = Heap.Alloc(32);
            PokePtr(argv, Sys.StrPtr("child"));
            PokePtr(argv + 8, Sys.StrPtr("--one"));
            PokePtr(argv + 16, Sys.StrPtr("vcexec"));
            PokePtr(argv + 24, 0);
            Sys.Execve(Sys.StrPtr("BIN/TEST.ELF"), argv);
            Sys.ExitStatus(99);
        }
        PxEq(204, PxWaitStatus(c), TestVerdict.EXIT_PASSED);   // fd 9 survived execve, offset 20
        Sys.Dup2(fd, 9);
        PxEq(205, CapRunChild(SpawnOne(Sys.StrPtr("vcspawn"))), TestVerdict.EXIT_PASSED);
        Sys.Close(9);

        // ---- C: dup shares the offset; a second open has its own ----
        PxEq(300, Sys.Dup2(fd, 10), 10);
        Sys.Lseek(fd, 0, 0);
        Sys.Read(fd, rb, 3);
        PxEq(301, Sys.Lseek(10, 0, 1), 3);
        int fd3 = Sys.Open("VC1.TXT", 0);
        PxEq(302, Sys.Lseek(fd3, 0, 1), 0);
        Sys.Close(fd3);
        Sys.Close(fd);
        PxEq(303, Sys.Read(10, rb, 2), 2);                      // the dup outlives the original
        PxEq(304, VcSame(rb, 2, 0, 3), 1);
        Sys.Close(10);

        // ---- D: EOF after the last writer, EPIPE / SIGPIPE after the last reader ----
        Sys.Pipe(pp);
        pr = PeekLE32(pp);
        pw = PeekLE32(pp + 4);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(pr);
            Sys.FWrite(pw, buf, 3);
            Sys.ExitStatus(0);
        }
        Sys.Close(pw);
        PxEq(400, Sys.Read(pr, rb, 16), 3);
        PxEq(401, Sys.Read(pr, rb, 16), 0);                     // every writer gone: EOF
        PxEq(402, PxWaitStatus(c), 0);
        Sys.Close(pr);
        Sys.Pipe(pp);
        pr = PeekLE32(pp);
        pw = PeekLE32(pp + 4);
        Sys.Close(pr);
        Sys.Signal(M12.Abi.SyscallABI.SIGPIPE, Sys.SIG_IGN);
        PxEq(403, VcErr(Sys.FWrite(pw, buf, 1), 32), 1);        // no reader: EPIPE
        Sys.Signal(M12.Abi.SyscallABI.SIGPIPE, 0);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.FWrite(pw, buf, 1);                              // SIGPIPE, default: dies
            Sys.ExitStatus(0);
        }
        PxEq(404, PxWaitStatus(c), 128 + 13);
        Sys.Close(pw);

        // ---- E: a blocked reader / writer is woken by the other side ----
        Sys.Pipe(pp);
        pr = PeekLE32(pp);
        pw = PeekLE32(pp + 4);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(pw);
            int bad = 0;
            if (Sys.Read(pr, rb, 4) != 4 || VcSame(rb, 4, 0, 0) == 0)   // blocks
                bad = 1;
            if (Sys.Read(pr, rb, 4) != 0)                         // blocks, then EOF
                bad = bad + 2;
            Sys.ExitStatus(bad);
        }
        Sys.Close(pr);
        Sys.Sleep(60);
        PxEq(500, Sys.FWrite(pw, buf, 4), 4);
        Sys.Sleep(30);
        Sys.Close(pw);
        PxEq(501, PxWaitStatus(c), 0);
        Sys.Pipe(pp);
        pr = PeekLE32(pp);
        pw = PeekLE32(pp + 4);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(pr);
            int w = Sys.FWrite(pw, buf, 700);                    // > PIPE_CAP: blocks until drained
            Sys.ExitStatus(w == 700 ? 0 : 1);
        }
        Sys.Close(pw);
        Sys.Sleep(60);
        int got = 0;
        int ok = 1;
        while (got < 700)
        {
            int n = Sys.Read(pr, rb + got, 700 - got);
            if (n <= 0)
                break;
            got = got + n;
        }
        if (VcSame(rb, 700, 0, 0) == 0)
            ok = 0;
        PxEq(502, got, 700);
        PxEq(503, ok, 1);
        PxEq(504, PxWaitStatus(c), 0);
        Sys.Close(pr);

        // ---- F: a crashed process's fds are closed ----
        Sys.Pipe(pp);
        pr = PeekLE32(pp);
        pw = PeekLE32(pp + 4);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(pr);
            Sys.FWrite(pw, buf, 1);
            Sys.UserProbeWrite(0x100000, 1);                     // #PF: killed
            Sys.ExitStatus(0);
        }
        Sys.Close(pw);
        PxEq(600, Sys.Read(pr, rb, 4), 1);
        PxEq(601, Sys.Read(pr, rb, 4), 0);                       // its write end died with it
        PxEq(602, PxWaitStatus(c) != 0 ? 1 : 0, 1);
        Sys.Close(pr);
        fd = Sys.Open("VC1.TXT", 0);
        int ref0 = Sys.FdInfo(fd, 0);
        c = Sys.Fork();
        if (c == 0)
        {
            while (true)
                Sys.Recv(sb);
        }
        Sys.Sleep(20);
        PxEq(603, Sys.FdInfo(fd, 0), ref0 + 1);                  // the child's copy
        Sys.Kill(c);
        PxWaitStatus(c);
        PxEq(604, Sys.FdInfo(fd, 0), ref0);                      // gone with it
        Sys.Close(fd);

        // ---- H: concurrent clients; pointer / length validation ----
        int k = 0;
        nint kids = Heap.Alloc(16);
        while (k < 4)
        {
            int ck = Sys.Fork();
            if (ck == 0)
                Sys.ExitStatus(VcClient(k, buf, rb));
            PokeLE32(kids + k * 4, ck);
            k = k + 1;
        }
        k = 0;
        while (k < 4)
        {
            PxEq(800 + k, PxWaitStatus(PeekLE32(kids + k * 4)), 0);
            k = k + 1;
        }
        fd = Sys.Open("VC1.TXT", 0);
        PxEq(810, VcErr(Sys.Read(fd, rb, 0x7FFFFFF0), 14), 1);  // far past the buffer
        PxEq(811, VcErr(Sys.Read(fd, 0x100000, 16), 14), 1);     // kernel memory
        PxEq(812, VcErr(Sys.OpenPtr(0x100000, 0), 14), 1);
        PxEq(813, VcErr(Sys.Pipe(0x10), 14), 1);
        PxEq(814, VcErr(Sys.Stat(0x10), 14), 1);
        PxEq(815, VcErr(Sys.Dup2(999, 5), 9), 1);
        PxEq(816, VcErr(Sys.Dup2(fd, M12.Abi.KernelConstants.FD_LIMIT), 9), 1);   // past the fd ceiling (RLIMIT_NOFILE)
        PxEq(819, Sys.Dup2(fd, 999), 999);                        // a high fd below it: the table grows
        Sys.Close(999);
        PxEq(817, VcErr(Sys.Lseek(fd, -5, 0), 22), 1);
        PxEq(818, Sys.Lseek(fd, 0, 1), 0);
        Sys.Close(fd);

        // ---- I: the name goes while the file is open ----
        int haveAdmin = Sys.AwaitCaps(Sys.CAP_SYS_ADMIN, 200);
        VcUnlinkedOpen(1000, 0, buf, rb);
        VcUnlinkedOpen(1100, 1, buf, rb);
        VcUnlinkedFat(buf, rb, haveAdmin);

        // ---- G: mount / unmount, the file-system server failing ----
        VcFill(buf, VcLen, 0);
        if (haveAdmin != 0)
        {
            VcServerSection(buf, rb);
            VcUnlinkedRestart(buf, rb);
        }
        else
            Console.Write(" [G skipped: no CAP_SYS_ADMIN]");

        Sys.FatDelete(Sys.StrPtr("VC1.TXT"));
        PxEq(900, Sys.FdInfo(0, 4), 0);                          // VFS.VerifyFds: no violation
        PxKernelClean(901);
        if (pxBad == 0)
            TestVerdict.Pass("vfscontract (open/read/write errors incl. wrong direction, fork shares + execve keeps + spawn drops fds, dup offset, pipe EOF/EPIPE/SIGPIPE, blocked reader/writer woken, crashed process's fds closed, busy unmount + remount, FAT32.ELF crash + hang -> EIO, restart, data and open fds intact, 4 concurrent clients, pointer/length checks, a file unlinked or renamed over while open keeps its data to the last close on both backends and over server restarts; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("vfscontract: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // One concurrent client: its own file, written and read back twice.
    private static int VcClient(int k, nint buf, nint rb)
    {
        nint name = Heap.Alloc(16);
        PokeByte(name, 86); PokeByte(name + 1, 67); PokeByte(name + 2, 80);   // VCP
        PokeByte(name + 3, 48 + k);
        PokeByte(name + 4, 46); PokeByte(name + 5, 84); PokeByte(name + 6, 88); PokeByte(name + 7, 84);
        PokeByte(name + 8, 0);
        VcFill(buf, 3000, k * 31);
        int bad = 0;
        int round = 0;
        while (round < 2)
        {
            int fd = Sys.OpenPtr(name, VcRdwrCreat);
            if (fd < 0)
                return 10 + round;
            if (Sys.FWrite(fd, buf, 3000) != 3000)
                bad = bad + 1;
            Sys.Lseek(fd, 0, 0);
            if (Sys.Read(fd, rb, 3000) != 3000 || VcSame(rb, 3000, k * 31, 0) == 0)
                bad = bad + 1;
            Sys.Close(fd);
            round = round + 1;
        }
        Sys.FatDelete(name);
        return bad;
    }

    private static void VcServerSection(nint buf, nint rb)
    {
        nint tmp = Sys.StrPtr("/TMP");
        int tf = Sys.Open("/TMP/VC.TXT", VcRdwrCreat);
        PxEq(700, tf >= 0 ? 1 : 0, 1);
        PxEq(701, Sys.FWrite(tf, buf, 100), 100);
        PxEq(702, VcErr(Sys.Unmount(tmp), 16), 1);               // busy: EBUSY
        Sys.Close(tf);
        PxEq(703, Sys.Unmount(tmp), 0);
        PxEq(704, Sys.Open("/TMP/VC.TXT", 0) < 0 ? 1 : 0, 1);    // not reachable unmounted
        PxEq(705, Sys.Mount(tmp) >= 0 ? 1 : 0, 1);
        tf = Sys.Open("/TMP/VC.TXT", 0);
        PxEq(706, Sys.Read(tf, rb, 200), 100);                    // RAMFS.ELF kept it
        PxEq(707, VcSame(rb, 100, 0, 0), 1);
        Sys.Close(tf);
        // a mount hides what was there: a file of the volume under /TMP,
        // known to the cache (stat) before the mount, is gone after it
        PxEq(730, Sys.Unmount(tmp), 0);
        nint ftmp = Sys.StrPtr("/TMP");
        int madeDir = Sys.MkDirPtr(ftmp) == 0 ? 1 : 0;           // the volume's own /TMP (if it has none)
        nint hid = Sys.StrPtr("/TMP/VCMN.TXT");
        tf = Sys.OpenPtr(hid, VcRdwrCreat);
        PxEq(731, Sys.FWrite(tf, buf, 33), 33);
        Sys.Close(tf);
        tf = Sys.OpenPtr(hid, 0);                                 // (an open without O_CREAT fills the name cache)
        PxEq(732, Sys.Stat(hid), 33);                             // the FAT file, cached - held open: its name stays bound
        PxEq(733, Sys.Mount(tmp) >= 0 ? 1 : 0, 1);
        PxEq(734, VcErr(Sys.Stat(hid), 2), 1);                    // under the mount: ENOENT
        PxEq(735, VcErr(Sys.OpenPtr(hid, 0), 2), 1);
        PxEq(736, Sys.Stat(Sys.StrPtr("/TMP/VC.TXT")), 100);     // the mount's own file
        Sys.Close(tf);
        PxEq(737, Sys.Unmount(tmp), 0);                           // clean up below it
        PxEq(738, Sys.Stat(hid), 33);
        PxEq(739, Sys.Unlink(hid), 0);
        if (madeDir != 0)
            Sys.FatRmDir(ftmp);
        PxEq(740, Sys.Mount(tmp) >= 0 ? 1 : 0, 1);
        // the socket table's own checks (SYS_FAT_CRASH 30): a fetch whose
        // copy fails keeps the service's commands; the service gone empties
        // accept queues (no freed id left to close a later socket)
        PxEq(745, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 30, Heap.Alloc(256), 0), 0);

        // FAT32.ELF crashes at its next call: that call fails (EIO), the
        // server is restarted, the volume is intact, an fd opened before
        // still reads, and RAMFS never noticed.
        int pre = Sys.Open("VC1.TXT", 0);
        int restarts = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 7, 0, 0);
        PxEq(710, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 5, 0, 0), 0);
        PxEq(711, VcErr(Sys.FatVerify(1, 0, 0), 5), 1);           // that call: EIO
        int fd = Sys.Open("VC1.TXT", 0);
        PxEq(712, fd >= 0 ? 1 : 0, 1);
        PxEq(713, Sys.Read(fd, rb, VcLen), VcLen);
        PxEq(714, VcSame(rb, VcLen, 0, 0), 1);
        Sys.Close(fd);
        PxEq(715, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 7, 0, 0), restarts + 1);
        PxEq(716, Sys.Read(pre, rb, 8), 8);
        PxEq(717, VcSame(rb, 8, 0, 0), 1);
        tf = Sys.Open("/TMP/VC.TXT", 0);
        PxEq(718, Sys.Read(tf, rb, 200), 100);
        Sys.Close(tf);

        // ...and hangs: the call times out (EIO, not a hang of every
        // client), the hung instance is killed and replaced. After FsMs - in
        // `test all` a quarter of it (DiskTimes.HangDiv).
        int limit = inRun ? DiskTimes.FsMs / DiskTimes.HangDiv : DiskTimes.FsMs;
        long t0 = Sys.Uptime();
        PxEq(720, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 6, inRun ? 1 : 0, 0), 0);
        PxEq(721, VcErr(Sys.FatVerify(1, 0, 0), 5), 1);
        long dt = Sys.Uptime() - t0;
        PxEq(722, dt >= limit - 50 && dt < (inRun ? DiskTimes.FsMs : 60000) ? 1 : 0, 1);
        fd = Sys.Open("VC1.TXT", 0);
        PxEq(723, fd >= 0 ? 1 : 0, 1);
        PxEq(724, Sys.Read(fd, rb, VcLen), VcLen);
        PxEq(725, VcSame(rb, VcLen, 0, 0), 1);
        Sys.Close(fd);
        PxEq(726, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 7, 0, 0), restarts + 2);
        PxEq(727, Sys.Read(pre, rb, 8), 8);
        PxEq(728, VcSame(rb, 8, 0, 8), 1);
        Sys.Close(pre);
        Sys.Unlink(Sys.StrPtr("/TMP/VC.TXT"));
        PxEq(729, Sys.FatVerify(1, 0, 0), 0);                     // fsck-clean after both
    }

    // ---- section I: unlinked while open ----
    // Salts: what VcFill wrote. n: bytes a file gets (the RamFS limit is 256).

    // a new file at path with n bytes of salt: the open fd
    private static int VcMake(nint path, nint buf, int n, int salt)
    {
        int fd = Sys.OpenPtr(path, VcRdwrCreat);
        if (fd < 0)
            return fd;
        VcFill(buf, n, salt);
        if (Sys.FWrite(fd, buf, n) != n)
            return -2;
        return fd;
    }

    // 1 if fd, read from its start, gives exactly the n bytes of salt
    private static int VcHolds(int fd, nint rb, int n, int salt)
    {
        if (Sys.Lseek(fd, 0, 0) != 0 || Sys.Read(fd, rb, 8192) != n)
            return 0;
        return VcSame(rb, n, salt, 0);
    }

    // the same by name
    private static int VcPathHolds(nint path, nint rb, int n, int salt)
    {
        int fd = Sys.OpenPtr(path, 0);
        if (fd < 0)
            return 0;
        int r = VcHolds(fd, rb, n, salt);
        Sys.Close(fd);
        return r;
    }

    // free clusters of the FAT volume (statfs)
    private static int VcFatFree(nint rb)
    {
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_PATHOP, Sys.StrPtr("/"), M12.Abi.SyscallABI.FO_STATFS, rb) != 0)
            return -1;
        return PeekLE32(rb + 24);
    }

    // free /TMP slots: files that can be created until its table is full
    private static int VcRamFree()
    {
        nint name = Heap.Alloc(16);
        int n = 0;
        while (n < 9)
        {
            VcSlotName(name, n);
            int fd = Sys.OpenPtr(name, VcRdwrCreat);
            if (fd < 0)
                break;
            Sys.Close(fd);
            n = n + 1;
        }
        int i = 0;
        while (i < n)
        {
            VcSlotName(name, i);
            Sys.Unlink(name);
            i = i + 1;
        }
        Heap.Free(name);
        return n;
    }

    // "/TMP/VCS" + k
    private static void VcSlotName(nint name, int k)
    {
        PokeLE32(name, 0x504D542F);           // "/TMP"
        PokeLE32(name + 4, 0x5343562F);       // "/VCS"
        PokeByte(name + 8, 48 + k);
        PokeByte(name + 9, 0);
    }

    // files on the FAT volume only their open fds keep (SYS_FAT_CRASH 21)
    private static int VcKept()
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 21, 0, 0);
    }

    // st_nlink
    private static int VcLinks(int fd, nint st)
    {
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FSTAT_LINUX, fd, st, 0) != 0)
            return -1;
        return PeekLE32(st + 16);
    }

    // the rules both backends share; fat = 0: /TMP, 1: the FAT volume
    private static void VcUnlinkedOpen(int id, int fat, nint buf, nint rb)
    {
        nint a = Sys.StrPtr("/TMP/VCUA");
        nint b = Sys.StrPtr("/TMP/VCUB");
        int n = 64;
        int grown = 200;
        if (fat != 0)
        {
            a = Sys.StrPtr("/VCUA.TXT");
            b = Sys.StrPtr("/VCUB.TXT");
            n = 5000;                        // two clusters
            grown = 8000;
        }
        Sys.Unlink(a);
        Sys.Unlink(b);
        int free0 = fat != 0 ? VcFatFree(rb) : VcRamFree();
        int fd = VcMake(a, buf, n, 0);
        PxEq(id, fd >= 0 ? 1 : 0, 1);
        PxEq(id + 1, Sys.Unlink(a), 0);
        PxEq(id + 2, VcErr(Sys.OpenPtr(a, 0), 2), 1);               // the name goes at once
        PxEq(id + 3, VcErr(Sys.Stat(a), 2), 1);
        PxEq(id + 4, VcErr(Sys.Unlink(a), 2), 1);
        int fb = VcMake(b, buf, n, 1);
        PxEq(id + 5, fb >= 0 ? 1 : 0, 1);
        PxEq(id + 6, VcHolds(fd, rb, n, 0), 1);                     // its own bytes, not B's
        Sys.Lseek(fd, 0, 0);
        VcFill(buf, n, 2);
        PxEq(id + 7, Sys.FWrite(fd, buf, n), n);
        PxEq(id + 8, VcHolds(fd, rb, n, 2), 1);
        PxEq(id + 9, VcPathHolds(b, rb, n, 1), 1);                  // B did not change
        VcFill(buf, grown, 3);
        Sys.Lseek(fd, 0, 0);
        PxEq(id + 10, Sys.FWrite(fd, buf, grown), grown);           // it still grows
        PxEq(id + 11, VcHolds(fd, rb, grown, 3), 1);
        PxEq(id + 12, VcPathHolds(b, rb, n, 1), 1);
        PxEq(id + 13, VcLinks(fd, rb), 0);
        PxEq(id + 14, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FDOP, fd, M12.Abi.SyscallABI.FO_TRUNCATE, 10), 0);
        PxEq(id + 15, VcHolds(fd, rb, 10, 3), 1);
        // another file under the old name, unlinked while open in turn: two
        // nameless files and a named one, each its own
        int fd2 = VcMake(a, buf, n, 4);
        PxEq(id + 16, fd2 >= 0 ? 1 : 0, 1);
        PxEq(id + 17, VcHolds(fd, rb, 10, 3), 1);
        PxEq(id + 18, VcPathHolds(a, rb, n, 4), 1);
        PxEq(id + 19, Sys.Unlink(a), 0);
        PxEq(id + 20, VcHolds(fd2, rb, n, 4), 1);
        PxEq(id + 21, VcHolds(fd, rb, 10, 3), 1);
        Sys.Close(fb);
        PxEq(id + 22, VcPathHolds(b, rb, n, 1), 1);
        if (fat != 0)
        {
            PxEq(id + 23, VcKept(), 2);
            PxEq(id + 24, Sys.FatVerify(1, 0, 0), 0);               // a sound volume meanwhile
        }
        // the last close counts: a dup and a fork child hold it
        PxEq(id + 25, Sys.Dup2(fd, 20), 20);
        Sys.Close(fd);
        PxEq(id + 26, VcHolds(20, rb, 10, 3), 1);
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(20);
            Sys.Sleep(50);
            Sys.ExitStatus(VcHolds(fd2, rb, n, 4));
        }
        Sys.Close(fd2);
        PxEq(id + 27, PxWaitStatus(c), 1);                          // the child's fd kept it; its exit closed it
        PxEq(id + 28, VcHolds(20, rb, 10, 3), 1);
        if (fat != 0)
            PxEq(id + 29, VcKept(), 1);
        Sys.Close(20);
        PxEq(id + 30, Sys.Unlink(b), 0);
        PxEq(id + 31, fat != 0 ? VcFatFree(rb) : VcRamFree(), free0);   // the last close freed the space
        if (fat != 0)
        {
            PxEq(id + 32, VcKept(), 0);
            PxEq(id + 33, Sys.FatVerify(1, 0, 0), 0);
        }
        else
        {
            // two names, both unlinked while open: kept only once the last goes
            fd = VcMake(a, buf, n, 5);
            PxEq(id + 34, Sys.Link(a, b), 0);
            PxEq(id + 35, Sys.Unlink(a), 0);
            PxEq(id + 36, VcHolds(fd, rb, n, 5), 1);
            PxEq(id + 37, VcPathHolds(b, rb, n, 5), 1);
            PxEq(id + 38, Sys.Unlink(b), 0);
            fb = VcMake(a, buf, n, 6);
            PxEq(id + 39, VcHolds(fd, rb, n, 5), 1);
            PxEq(id + 40, VcHolds(fb, rb, n, 6), 1);
            Sys.Close(fd);
            PxEq(id + 41, VcHolds(fb, rb, n, 6), 1);
            Sys.Close(fb);
            PxEq(id + 42, Sys.Unlink(a), 0);
            PxEq(id + 43, VcRamFree(), free0);
        }
    }

    private const int VcMany = 140;          // more than one cluster of directory entries

    // FAT32 only: a chain reused inside another file, rename, a directory,
    // many at once
    private static void VcUnlinkedFat(nint buf, nint rb, int haveAdmin)
    {
        nint a = Sys.StrPtr("/VCUA.TXT");
        nint b = Sys.StrPtr("/VCUB.TXT");
        nint d = Sys.StrPtr("/VCUD");
        nint x = Sys.StrPtr("/VCUD/X.TXT");
        // its first cluster reused as a LATER cluster of another file (which
        // was there before: its identity is its own first cluster)
        int fb = VcMake(b, buf, 4096, 7);
        int fd = VcMake(a, buf, 5000, 8);
        PxEq(1200, fd >= 0 && fb >= 0 ? 1 : 0, 1);
        PxEq(1201, Sys.Unlink(a), 0);
        VcFill(buf, 4096, 7);
        int k = 0;
        while (k < 8)
        {
            PxEq(1202, Sys.FWrite(fb, buf, 4096), 4096);            // B grows into the first free clusters
            k = k + 1;
        }
        PxEq(1203, VcHolds(fd, rb, 5000, 8), 1);
        VcFill(buf, 4096, 9);
        Sys.Lseek(fd, 0, 0);
        Sys.FWrite(fd, buf, 4096);
        Sys.Lseek(fb, 0, 0);
        int same = 1;
        k = 0;
        while (k < 9)
        {
            if (Sys.Read(fb, rb, 4096) != 4096 || VcSame(rb, 4096, 7, 0) == 0)
                same = 0;
            k = k + 1;
        }
        PxEq(1204, same, 1);                                        // a write through A's fd is not in B
        Sys.Close(fd);
        Sys.Close(fb);
        PxEq(1205, Sys.FatVerify(1, 0, 0), 0);
        PxEq(1206, Sys.Unlink(b), 0);

        // rename over an open file; the renamed file open too
        int free0 = VcFatFree(rb);
        fd = VcMake(a, buf, 100, 10);
        fb = VcMake(b, buf, 5000, 11);
        PxEq(1210, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RENAME, a, b, 0), 0);
        PxEq(1211, VcHolds(fb, rb, 5000, 11), 1);                   // the replaced file, through its fd
        PxEq(1212, VcHolds(fd, rb, 100, 10), 1);
        PxEq(1213, VcErr(Sys.OpenPtr(a, 0), 2), 1);
        // (nothing opens it by the new name before this write: an open would
        // tell the inode where its directory entry is now)
        VcFill(buf, 5000, 10);
        Sys.Lseek(fd, 0, 0);
        PxEq(1214, Sys.FWrite(fd, buf, 5000), 5000);                // grown through the fd opened by the old name
        Sys.Lseek(fb, 0, 0);
        VcFill(buf, 7000, 12);
        PxEq(1215, Sys.FWrite(fb, buf, 7000), 7000);
        PxEq(1216, VcHolds(fb, rb, 7000, 12), 1);
        PxEq(1217, VcKept(), 1);
        Sys.Close(fd);
        if (haveAdmin != 0)
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 16, 0, 0);   // the size from the disk
        PxEq(1218, Sys.Stat(b), 5000);
        PxEq(1219, VcPathHolds(b, rb, 5000, 10), 1);
        PxEq(1220, Sys.FatVerify(1, 0, 0), 0);
        Sys.Close(fb);
        PxEq(1221, VcKept(), 0);
        PxEq(1222, Sys.Unlink(b), 0);
        PxEq(1223, VcFatFree(rb), free0);

        // a removed directory that is open reads as empty - also once its
        // cluster is the middle of a file (its bytes are no entries) or
        // another directory's
        fb = VcMake(a, buf, 4096, 0);
        PxEq(1230, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_MKDIR, d, 0, 0), 0);
        fd = Sys.OpenPtr(d, Sys.O_DIRECTORY);
        PxEq(1231, fd >= 0 ? 1 : 0, 1);
        PxEq(1232, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_RMDIR, d, 0, 0), 0);
        k = 0;
        while (k < 4096)
        {
            PokeByte(buf + k, 65);                                  // taken for a directory: names AAAAAAAA.AAA
            k = k + 1;
        }
        k = 0;
        while (k < 8)
        {
            Sys.FWrite(fb, buf, 4096);
            k = k + 1;
        }
        PxEq(1233, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_READDIR, fd, rb, 512), 0);
        Sys.Close(fb);
        PxEq(1234, Sys.Unlink(a), 0);
        PxEq(1235, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_MKDIR, d, 0, 0), 0);
        fb = VcMake(x, buf, 10, 0);
        Sys.Close(fb);
        PxEq(1236, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_READDIR, fd, rb, 512), 0);
        Sys.Close(fd);
        PxEq(1237, Sys.Unlink(x), 0);
        PxEq(1238, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_RMDIR, d, 0, 0), 0);

        // the directory that keeps them is not the user's
        nint od = Sys.StrPtr("/M12ORPH");
        PxEq(1240, VcErr(Sys.OpenPtr(od, Sys.O_DIRECTORY), 2), 1);
        PxEq(1241, VcErr(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_MKDIR, od, 0, 0), 1), 1);
        PxEq(1242, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_RMDIR, od, 0, 0), -1);
        PxEq(1243, Sys.OpenPtr(od, VcRdwrCreat), -1);

        // another system's empty files (first cluster 0)
        if (haveAdmin != 0)
            VcForeignEmpty(buf, rb);
        // an RPC channel whose shm cannot be mapped is made again from the
        // start (RPCClient.Channel, SYS_FAT_CRASH 28)
        if (haveAdmin != 0)
            PxEq(1279, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 28, 0, 0), 0);
        // VFS.ELF has room for one more channel (a new driver): its own are
        // FAT32, RAMFS and the disk server - the disk test hooks (SYS_FAT_CRASH
        // 13 here) ask BLOCK's driver through FAT32 and keep no client of
        // their own to BLOCK (it would hold one of VFS's slots)
        if (haveAdmin != 0)
            VcAttachRoom();

        // many at once (the first round may grow that directory)
        VcManyRound(1250, rb);
        free0 = VcFatFree(rb);
        VcManyRound(1260, rb);
        PxEq(1270, VcFatFree(rb), free0);
        PxEq(1271, VcKept(), 0);
        PxEq(1272, Sys.FatVerify(1, 0, 0), 0);
    }

    // VFS.ELF's free shm attach slots (SYS_FAT_CRASH 29: count | 256 = exact):
    // the window less its 3 channels (one more for each secondary volume mounted - /SATA, /NVME:
    // SYS_FAT_CRASH 36), and a disk test hook takes none
    private static void VcAttachRoom()
    {
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 13, 0, 0);   // the disk server's channel made
        int f0 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 29, 0, 0);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 13, 0, 0);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, 1, 0);
        int f1 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 29, 0, 0);
        Console.WriteLine("vfscontract: VFS.ELF shm attach slots free {0} of {1}", f0 & 255, M12.Abi.MemoryLayout.SHM_MAX_ATTACH);
        PxEq(1350, f0 & 256, 256);
        int volCh = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 36, 5, 0);
        PxEq(1351, f0 & 255, M12.Abi.MemoryLayout.SHM_MAX_ATTACH - 3 - volCh);
        PxEq(1352, f1, f0);
    }

    // an empty file at path as another system writes one - no cluster
    // (SYS_FAT_CRASH 23: which 0 = /VCZE.TXT, 1 = /VCZF.TXT): 0, else the step
    // that failed
    private static int VcForeign(nint path, int which)
    {
        Sys.Unlink(path);
        int fd = Sys.OpenPtr(path, VcRdwrCreat);
        if (fd < 0)
            return 1;
        Sys.Close(fd);
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 23, which, 0) != 0)
            return 2;
        return 0;
    }

    // Two of them are two files: each gets its own cluster - its identity -
    // when it is first used, also when one is unlinked or renamed over while
    // open (with cluster 0 as the identity of both they were one inode).
    private static void VcForeignEmpty(nint buf, nint rb)
    {
        nint e = Sys.StrPtr("/VCZE.TXT");
        nint f = Sys.StrPtr("/VCZF.TXT");
        nint g = Sys.StrPtr("/VCZG.TXT");
        Sys.Unlink(e);
        Sys.Unlink(f);
        Sys.Unlink(g);
        int free0 = VcFatFree(rb);
        PxEq(1280, VcForeign(e, 0), 0);
        PxEq(1281, VcForeign(f, 1), 0);
        PxEq(1282, VcFatFree(rb), free0);                           // no cluster: 0 on the disk
        PxEq(1283, Sys.FatVerify(1, 0, 0), 0);
        int fe = Sys.OpenPtr(e, 2);                                 // O_RDWR
        int ff = Sys.OpenPtr(f, 2);
        PxEq(1284, fe >= 0 && ff >= 0 ? 1 : 0, 1);
        VcFill(buf, 300, 15);
        PxEq(1285, Sys.FWrite(fe, buf, 300), 300);
        PxEq(1286, VcHolds(ff, rb, 0, 0) + VcPathHolds(f, rb, 0, 0), 2);   // the other is still empty
        // unlinked while open, a new file under its name
        PxEq(1287, Sys.Unlink(e), 0);
        int fn = VcMake(e, buf, 500, 16);
        PxEq(1288, fn >= 0 ? 1 : 0, 1);
        VcFill(buf, 400, 17);
        Sys.Lseek(fe, 0, 0);
        PxEq(1289, Sys.FWrite(fe, buf, 400), 400);
        PxEq(1290, VcHolds(fe, rb, 400, 17), 1);
        PxEq(1291, VcPathHolds(e, rb, 500, 16), 1);                 // the new file did not change
        PxEq(1292, VcKept(), 1);
        Sys.Close(fe);
        Sys.Close(fn);
        // renamed over while open
        fn = VcMake(g, buf, 200, 18);
        Sys.Close(fn);
        PxEq(1293, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RENAME, g, f, 0), 0);
        VcFill(buf, 100, 19);
        Sys.Lseek(ff, 0, 0);
        PxEq(1294, Sys.FWrite(ff, buf, 100), 100);
        PxEq(1295, VcHolds(ff, rb, 100, 19), 1);
        PxEq(1296, VcPathHolds(f, rb, 200, 18), 1);
        PxEq(1297, VcKept(), 1);
        Sys.Close(ff);
        PxEq(1298, VcKept(), 0);
        Sys.Unlink(e);
        Sys.Unlink(f);
        PxEq(1299, VcFatFree(rb) == free0 && Sys.FatVerify(1, 0, 0) == 0 ? 1 : 0, 1);

        // a full volume is ENOSPC, also when an earlier call left an error
        // mark (SYS_FAT_CRASH 27): giving such a file its cluster, and
        // growing a file by ftruncate
        PxEq(1273, VcForeign(e, 0), 0);
        fn = VcMake(f, buf, 10, 20);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 27, 3, 0);
        int ro = Sys.OpenPtr(e, 2);
        int roErr = Sys.Errno();
        int tr = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FDOP, fn, M12.Abi.SyscallABI.FO_TRUNCATE, 1 << 20);
        int trErr = Sys.Errno();
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 27, 0, 0);
        PxEq(1274, ro == -1 ? roErr : 0, 28);                       // ENOSPC
        PxEq(1275, tr == -1 ? trErr : 0, 28);
        ro = Sys.OpenPtr(e, 2);
        PxEq(1276, ro >= 0 ? 1 : 0, 1);                             // room again: it gets its cluster
        Sys.Close(ro);
        PxEq(1277, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FDOP, fn, M12.Abi.SyscallABI.FO_TRUNCATE, 1 << 20), 0);
        Sys.Close(fn);
        Sys.Unlink(e);
        Sys.Unlink(f);
        PxEq(1278, VcFatFree(rb) == free0 && Sys.FatVerify(1, 0, 0) == 0 ? 1 : 0, 1);
    }

    private static void VcManyRound(int id, nint rb)
    {
        nint name = Sys.StrPtr("/VCUM.TXT");
        nint fds = Heap.Alloc(VcMany * 4);
        nint w = Heap.Alloc(16);
        int ok = 1;
        int k = 0;
        while (k < VcMany)
        {
            int fd = Sys.OpenPtr(name, VcRdwrCreat);
            PokeLE32(fds + k * 4, fd);
            PokeLE32(w, k * 1000003 + 5);
            if (fd < 0 || Sys.FWrite(fd, w, 4) != 4 || Sys.Unlink(name) != 0)
                ok = 0;
            k = k + 1;
        }
        PxEq(id, ok, 1);
        PxEq(id + 1, VcKept(), VcMany);
        PxEq(id + 2, Sys.FatVerify(1, 0, 0), 0);
        k = 0;
        while (k < VcMany)
        {
            int fd = PeekLE32(fds + k * 4);
            Sys.Lseek(fd, 0, 0);
            if (Sys.Read(fd, rb, 64) != 4 || PeekLE32(rb) != k * 1000003 + 5)
                ok = 0;
            Sys.Close(fd);
            k = k + 1;
        }
        PxEq(id + 3, ok, 1);
        Heap.Free(fds);
        Heap.Free(w);
    }

    // the servers restarting under a nameless open file
    private static void VcUnlinkedRestart(nint buf, nint rb)
    {
        nint a = Sys.StrPtr("/VCUA.TXT");
        nint b = Sys.StrPtr("/VCUB.TXT");
        int free0 = VcFatFree(rb);
        int fd = VcMake(a, buf, 5000, 13);
        int fd2 = VcMake(b, buf, 100, 14);
        PxEq(1300, Sys.Unlink(a), 0);
        PxEq(1301, Sys.Unlink(b), 0);
        // FAT32.ELF dies: the new instance must keep both (they are open)
        PxEq(1302, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 5, 0, 0), 0);
        PxEq(1303, VcErr(Sys.FatVerify(1, 0, 0), 5), 1);
        PxEq(1304, VcKept(), 2);
        int fb = VcMake(b, buf, 5000, 15);
        PxEq(1305, fb >= 0 ? 1 : 0, 1);
        PxEq(1306, VcHolds(fd, rb, 5000, 13), 1);
        PxEq(1307, VcHolds(fd2, rb, 100, 14), 1);
        Sys.Lseek(fd, 0, 0);
        VcFill(buf, 8000, 16);
        PxEq(1308, Sys.FWrite(fd, buf, 8000), 8000);
        PxEq(1309, VcHolds(fd, rb, 8000, 16), 1);
        PxEq(1310, VcPathHolds(b, rb, 5000, 15), 1);
        PxEq(1311, Sys.FatVerify(1, 0, 0), 0);
        // it dies on the call that frees one: the first contact with the
        // next instance frees what no fd holds any more
        PxEq(1312, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 5, 0, 0), 0);
        PxEq(1313, Sys.Close(fd), 0);
        PxEq(1314, VcKept(), 1);
        PxEq(1315, VcHolds(fd2, rb, 100, 14), 1);
        PxEq(1316, Sys.Close(fd2), 0);
        Sys.Close(fb);
        PxEq(1317, Sys.Unlink(b), 0);
        PxEq(1318, VcKept(), 0);
        PxEq(1319, VcFatFree(rb), free0);
        PxEq(1320, Sys.FatVerify(1, 0, 0), 0);

        // RAMFS.ELF dies: /TMP is empty again, and an fd of before is no
        // file's - never the file that takes its slot
        nint ra = Sys.StrPtr("/TMP/VCUA");
        nint rn = Sys.StrPtr("/TMP/VCUB");
        fd = VcMake(ra, buf, 64, 17);
        fd2 = VcMake(rn, buf, 64, 18);
        PxEq(1330, Sys.Unlink(ra), 0);
        PxEq(1331, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 20, 0, 0), 0);
        Sys.OpenPtr(ra, 0);                                         // the call that is lost
        PxEq(1332, VcErr(Sys.OpenPtr(rn, 0), 2), 1);
        int f1 = VcMake(ra, buf, 64, 19);
        int f2 = VcMake(rn, buf, 64, 20);
        PxEq(1333, f1 >= 0 && f2 >= 0 ? 1 : 0, 1);
        Sys.Lseek(fd, 0, 0);
        Sys.Lseek(fd2, 0, 0);
        PxEq(1334, VcErr(Sys.Read(fd, rb, 64), 5), 1);
        PxEq(1335, VcErr(Sys.Read(fd2, rb, 64), 5), 1);
        VcFill(buf, 64, 21);
        PxEq(1336, VcErr(Sys.FWrite(fd, buf, 64), 5), 1);
        PxEq(1337, VcErr(Sys.FWrite(fd2, buf, 64), 5), 1);
        Sys.Close(fd);
        Sys.Close(fd2);
        PxEq(1338, VcHolds(f1, rb, 64, 19), 1);
        PxEq(1339, VcHolds(f2, rb, 64, 20), 1);
        Sys.Close(f1);
        Sys.Close(f2);
        PxEq(1340, Sys.Unlink(ra), 0);
        PxEq(1341, Sys.Unlink(rn), 0);
    }

    /// <summary>`vcexec`: exec'd by `test vfscontract` from a child whose fd 9
    /// is VC1.TXT at offset 20 - the fd and its offset must survive execve.</summary>
    private static void RunVcExecTest()
    {
        nint b = Heap.Alloc(16);
        if (Sys.Lseek(9, 0, 1) == 20 && Sys.Read(9, b, 1) == 1 && PeekByte(b) == VcPat(20))
            TestVerdict.Pass("vcexec (fd 9 and its offset kept across execve)");
        else
            TestVerdict.Fail("vcexec: fd 9 not kept across execve");
    }

    /// <summary>`vcspawn`: spawned while its parent holds fd 9 - a new
    /// process inherits no fd.</summary>
    private static void RunVcSpawnTest()
    {
        nint b = Heap.Alloc(16);
        int fd = 3;
        int leaked = 0;
        while (fd < 16)
        {
            if (Sys.Read(fd, b, 1) != -1 || Sys.Errno() != 9)
                leaked = leaked + 1;
            fd = fd + 1;
        }
        if (leaked == 0)
            TestVerdict.Pass("vcspawn (no fd inherited by a spawned process)");
        else
            TestVerdict.Fail("vcspawn: {0} fds leaked into a spawned process", leaked);
    }
}
