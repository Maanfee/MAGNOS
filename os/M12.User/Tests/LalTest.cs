namespace M12.User;

/// <summary>
/// `test lal`: the kernel's LAL (docs/EN/AbiTarget.md) and the
/// process start a C runtime needs.
///   A  BIN/LALT.ELF (os/M12.User/Lal/laltest.asm, linked like a C
///      program): SysV initial stack + auxv, TLS (arch_prctl, survives
///      switches), brk, mmap, write, clocks + nanosleep, uname, EFAULT for a
///      pointer above 4 GB, ENOSYS, fstat, fork + execve (8-byte argv) +
///      wait4 - 33 checks inside, its exit status = the first that failed
///   B  argv limits: 32 entries of 127 bytes pass, so do 196 of 600 bytes
///      (~117 KB, LALT.ELF's quiet "child" mode); past ARG_MAX (128 KB of
///      strings) is E2BIG, never a truncated argv
///   C  TIOCGWINSZ: rows and columns are the console's grid
///      (CONINFO_HEIGHT / WIDTH - from the screen, not 25 x 80)
///   E  file offsets whole through the LAL's door (Sys.LinuxSyscall*,
///      a FAT file of 10 bytes): lseek to 3 GiB, to 2^31 and 2^32 - 1 (their
///      low 32 bits read as negative ints), past 4 GiB; pread64 at 3 GiB = 0
///      (past the end); pwrite64 at 5 GiB and ftruncate to 5 GiB = -EFBIG
///      (FAT32's 4 GiB - 1); until then 2 GiB was the end (EOVERFLOW / EFBIG)
///   F  a native program that has used the LAL's door once: its
///      forks that wait for the last child's exit are re-issued as forks (140)
/// `test helloc`: BIN/HELLOC.ELF (toolchain/hello.c, static glibc - its own
/// HELLO_GROUPS count of check groups, verified by the program) - only built when the host has gcc + libc6-dev;
/// without it the test is SKIPPED (never passed). A failure prints the
/// kernel's last CPU-fault kill (PI_LAST_FAULT).
/// </summary>
public static partial class Test
{
    private static nint LalArgv(int n, string word)
    {
        nint argv = Heap.Alloc((n + 1) * 8);
        int i = 0;
        while (i < n)
        {
            PokePtr(argv + i * 8, Heap.Utf8(word));
            i = i + 1;
        }
        PokePtr(argv + n * 8, 0);
        return argv;
    }

    // a NUL-terminated string of n 'm' bytes
    private static nint LalStr(int n)
    {
        nint s = Heap.Alloc(n + 4);
        int i = 0;
        while (i < n)
        {
            PokeByte(s + i, 109);
            i = i + 1;
        }
        PokeByte(s + n, 0);
        return s;
    }

    // argv of n entries: first, then n - 1 times str
    private static nint LalArgvOf(int n, nint str, nint first)
    {
        nint argv = Heap.Alloc((n + 1) * 8);
        PokePtr(argv, first);
        int i = 1;
        while (i < n)
        {
            PokePtr(argv + i * 8, str);
            i = i + 1;
        }
        PokePtr(argv + n * 8, 0);
        return argv;
    }

    // the kernel's record of the last process a CPU fault killed (its own
    // messages are DebugMode-only): printed when a check below fails
    private static void LalLastFault(string who)
    {
        int fp = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAST_FAULT, 0, 0);
        if (fp < 0)
            return;
        Console.Write(who);
        Console.Write(": last CPU-fault kill: pid ");
        Console.Write(fp);
        Console.Write(", rip ");
        Console.Write(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAST_FAULT, 1, 0));
        Console.Write(", address (or -1 - vector) ");
        Console.Write(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAST_FAULT, 2, 0));
        Console.WriteLine();
    }

    private static void RunLalTest()
    {
        PxBegin();

        // ---- A ----
        nint argv = Heap.Alloc(24);
        PokePtr(argv, Sys.StrPtr("lal"));
        PokePtr(argv + 8, Sys.StrPtr("x"));
        PokePtr(argv + 16, 0);
        int c = Sys.ExecV("BIN/LALT.ELF", argv);
        PxEq(100, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(101, PxWaitStatus(c), 0);          // the first failed check inside, 0 = none
        if (pxBad != 0)
            LalLastFault("lal");

        // ---- B: argv limits ----
        string long127 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        // LALT.ELF in its "child" mode (argv[1] = "child..."): exits 42 at
        // once whatever the argc - quiet, and the 32 strings land on a LAL
        // program's SysV stack
        nint big = LalArgv(31, long127);
        PokePtr(big, (Sys.StrPtr("childaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")));
        c = Sys.ExecV("BIN/LALT.ELF", big);   // + argv[0] = 32
        if (c <= 0)
            Console.WriteLine("lal: execv with 32 entries: errno {0}", Sys.Errno());
        PxEq(110, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(111, PxWaitStatus(c), 42);
        // 196 strings of 600 bytes + argv[0] + the default env: ~117 KB, fits
        nint s600 = LalStr(600);
        nint child = Sys.StrPtr("child");
        nint wide = LalArgvOf(196, s600, child);
        c = Sys.ExecV("BIN/LALT.ELF", wide);
        if (c <= 0)
            Console.WriteLine("lal: execv with 196 x 600 bytes: errno {0}", Sys.Errno());
        PxEq(113, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(114, PxWaitStatus(c), 42);
        // 220 x 600 = 132000 bytes > ARG_MAX: E2BIG (7)
        PxEq(112, VcErr(Sys.ExecV("BIN/LALT.ELF", LalArgvOf(220, s600, child)), 7), 1);

        // ---- C: TIOCGWINSZ: the console's grid, as CON_INFO
        // says (LALT.ELF exits with ws_row / ws_col, low 8 bits) ----
        int rows = Console.WindowHeight;
        int cols = Console.WindowWidth;
        c = Sys.ExecV("BIN/LALT.ELF", LalArgv(1, "winrows"));
        PxEq(115, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(116, PxWaitStatus(c), rows & 255);
        c = Sys.ExecV("BIN/LALT.ELF", LalArgv(1, "wincols"));
        PxEq(117, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(118, PxWaitStatus(c), cols & 255);
        Console.WriteLine("lal: TIOCGWINSZ checked against the console grid {0}x{1}", cols, rows);

        // ---- D (64-bit plan steps 4.8-4.10): LALT.ELF "high" - its buffers,
        // paths, structs, a signal frame on a stack and an alternate stack,
        // wait4's status and rusage, poll's pollfds, select's set, a UDP
        // socket's sockaddrs, buffers and msghdrs, all in a MAP_FIXED page
        // above 128 GB; mmap without an address there too (anonymous, a
        // file, a signal handler's code), MAP_32BIT below 2 GB, fstatat /
        // statfs buffers and their paths there, the GC range refused (exit = the first failed check of 40-90,
        // 0 = none) ----
        c = Sys.ExecV("BIN/LALT.ELF", LalArgv(1, "high"));
        PxEq(102, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(103, PxWaitStatus(c), 0);

        LalOffsets();
        LalThenNative();

        PxKernelClean(120);
        if (pxBad == 0)
            TestVerdict.Pass("lal (syscall instruction + Linux numbers: SysV stack/auxv, TLS across switches, brk, mmap, write, clocks, uname, EFAULT > 4GB, ENOSYS, fstat, fork + execve + wait4; argv 32 x 127 and 196 x 600 bytes, E2BIG past ARG_MAX; TIOCGWINSZ = the console grid; pointers above 128 GB, mmap there (a handler's code too), MAP_32BIT below; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("lal: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // `test cstress`: BIN/CSTRESS.ELF (toolchain/cstress.c) - invalid inputs,
    // memory edges, churn, fork + pending/masked signals, half-done syscalls,
    // real-program glibc paths. SKIPPED when the build host had no gcc.
    private static void RunCStressTest()
    {
        PxBegin();
        int fd = Sys.Open("BIN/CSTRESS.ELF", 0);
        if (fd < 0)
        {
            TestVerdict.Skip("cstress: BIN/CSTRESS.ELF not built - the build host has no gcc + static glibc (docs/EN/Toolchain.md)");
            return;
        }
        Sys.Close(fd);
        nint argv = Heap.Alloc(8);
        PokePtr(argv, 0);
        int c = Sys.ExecV("BIN/CSTRESS.ELF", argv);
        PxEq(100, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(101, PxWaitStatus(c), 0);
        if (pxBad != 0)
            LalLastFault("cstress");
        PxKernelClean(110);
        if (pxBad == 0)
            TestVerdict.Pass("cstress (static glibc, toolchain/cstress.c: every group ran and passed - the program counts them, CSTRESS_GROUPS; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("cstress: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // A toolchain/*.c program on static glibc, run with argv[0] = its own
    // path (it re-executes itself): exit 0 = every group it counts ran and
    // passed. 1 = ran (verdict by pxBad), 0 = not built (the caller SKIPs).
    private static int RunCProgram(string path, string fatPath)
    {
        PxBegin();
        int fd = Sys.Open(fatPath, 0);
        if (fd < 0)
            return 0;
        Sys.Close(fd);
        nint argv = Heap.Alloc(16);
        PokePtr(argv, Heap.Utf8(path));
        PokePtr(argv + 8, 0);
        int c = Sys.ExecV(fatPath, argv);
        PxEq(100, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(101, PxWaitStatus(c), 0);
        PxKernelClean(110);
        LalPrintMissing();
        return 1;
    }

    // The LAL calls answered ENOSYS since boot (PI_LAL_ENOSYS): what real
    // programs still miss - a futex op as 0x10000 + op.
    private static void LalPrintMissing()
    {
        int v = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAL_ENOSYS, 0, 0);
        if (v < 0)
            return;
        Console.Write("lal: answered ENOSYS so far:");
        int i = 0;
        while (v >= 0)
        {
            Console.Write(" ");
            Console.Write(v);
            i = i + 1;
            v = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAL_ENOSYS, i, 0);
        }
        Console.WriteLine();
    }

    private static void RunCSigTest()
    {
        if (RunCProgram("/BIN/CSIG.ELF", "BIN/CSIG.ELF") == 0)
        {
            TestVerdict.Skip("csig: BIN/CSIG.ELF not built - the build host has no gcc + static glibc (docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("csig");
        if (pxBad == 0)
            TestVerdict.Pass("csig (toolchain/csig.c: Linux signal ABI + process lifecycle - every group ran and passed; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("csig: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunCThreadTest()
    {
        if (RunCProgram("/BIN/CTHREAD.ELF", "BIN/CTHREAD.ELF") == 0)
        {
            TestVerdict.Skip("cthread: BIN/CTHREAD.ELF not built - the build host has no gcc + static glibc (docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("cthread");
        if (pxBad == 0)
            TestVerdict.Pass("cthread (toolchain/cthread.c: pthreads, futex, robust mutexes, TLS, thread exit - every group ran and passed; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("cthread: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunCDynTest()
    {
        if (RunCProgram("/BIN/CDYN.ELF", "BIN/CDYN.ELF") == 0)
        {
            TestVerdict.Skip("cdyn: BIN/CDYN.ELF not built - the build host has no gcc + glibc shared libraries (docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("cdyn");
        if (pxBad == 0)
            TestVerdict.Pass("cdyn (toolchain/cdyn.c: a PIE through the real ld.so - libc.so.6, libm, own DSOs, TLS, dlopen, static-pie - every group ran and passed; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("cdyn: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // `test glibcm`: cthread, csig and cmap built by the M12 toolchain against
    // M12's own glibc (dynamic, /lib64/ld-m12-x86-64.so.1) - libc, TLS,
    // pthread, signals, mappings on the standalone port, not the host's glibc.
    private static int gmBad, gmChecks, gmRan;

    private static void GlibcMOne(string argv0, string path)
    {
        if (RunCProgram(argv0, path) == 0)
            return;
        gmRan = gmRan + 1;
        gmBad = gmBad + pxBad;
        gmChecks = gmChecks + pxChecks;
        if (pxBad != 0)
            LalLastFault(path);
    }

    private static void RunGlibcMTest()
    {
        gmBad = 0;
        gmChecks = 0;
        gmRan = 0;
        GlibcMOne("/BIN/CTHREADM.ELF", "BIN/CTHREADM.ELF");
        GlibcMOne("/BIN/CSIGM.ELF", "BIN/CSIGM.ELF");
        GlibcMOne("/BIN/CMAPM.ELF", "BIN/CMAPM.ELF");
        int bad = gmBad;
        int checks = gmChecks;
        int ran = gmRan;
        if (ran == 0)
        {
            TestVerdict.Skip("glibcm: not built - no M12 toolchain on the build host (toolchain/gnu/build-gnu.sh)");
            return;
        }
        if (bad == 0 && ran == 3)
            TestVerdict.Pass("glibcm (cthread + csig + cmap built by x86_64-pc-linux-m12-gcc on M12's own glibc, dynamic - every group of all three passed; {0} checks)", checks);
        else
            TestVerdict.Fail("glibcm: {0} of {1} checks failed ({2} of 3 programs present)", bad, checks, ran);
    }

    private static void RunCMapTest()
    {
        if (RunCProgram("/BIN/CMAP.ELF", "BIN/CMAP.ELF") == 0)
        {
            TestVerdict.Skip("cmap: BIN/CMAP.ELF not built - the build host has no gcc + static glibc (docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("cmap");
        if (pxBad == 0)
            TestVerdict.Pass("cmap (toolchain/cmap.c: MAP_SHARED anonymous + file through the page cache, write-back, MAP_PRIVATE apart, SIGBUS past EOF, robust mutex across group exit - every group ran and passed; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("cmap: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunCSpawnTest()
    {
        if (RunCProgram("/BIN/CSPAWN.ELF", "BIN/CSPAWN.ELF") == 0)
        {
            TestVerdict.Skip("cspawn: BIN/CSPAWN.ELF not built - the build host has no gcc + static glibc (docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("cspawn");
        if (pxBad == 0)
            TestVerdict.Pass("cspawn (toolchain/cspawn.c: /dev/null /dev/zero /dev/full, vfork + posix_spawn sharing memory, wait4 rusage, 128MB brk + 200MB mmap, TMPDIR on FAT, a 4MB image - every group ran and passed; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("cspawn: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunBashTest()
    {
        if (RunCProgram("/BIN/CBM.ELF", "BIN/CBM.ELF") == 0)
        {
            TestVerdict.Skip("bash: BIN/CBM.ELF not built - no bash/make for M12 on the build host (build-gnu.sh stages bash, make; docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("bash");
        if (pxBad == 0)
            TestVerdict.Pass("bash (GNU bash 5.2 and make 4.4 on M12: toolchain/cbm.c - bash -c, a script, /bin/sh, make by file times, make + gcc, grep/sed/gawk, find/xargs/diff, tar + gzip, file syscalls, poll/select, alarm/setitimer, #! scripts, ppoll/pselect masks; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("bash: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunCcTest()
    {
        if (RunCProgram("/BIN/CCC.ELF", "BIN/CCC.ELF") == 0)
        {
            TestVerdict.Skip("cc: BIN/CCC.ELF not built - no native toolchain on the build host (build-gnu.sh stages binutils-native, gcc-native; docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("cc");
        if (pxBad == 0)
            TestVerdict.Pass("cc (native GCC 15.1.0 + binutils 2.44 on M12: toolchain/ccc.c compiles, assembles and links C programs on M12 - static, dynamic, three files + libm - and runs them; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("cc: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunCSockTest()
    {
        if (RunCProgram("/BIN/CSOCK.ELF", "BIN/CSOCK.ELF") == 0)
        {
            TestVerdict.Skip("sock: BIN/CSOCK.ELF not built - no M12 toolchain on the build host (toolchain/gnu/build-gnu.sh, docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("sock");
        if (pxBad == 0)
            TestVerdict.Pass("sock (Linux sockets on M12: toolchain/csock.c - TCP and UDP over 127.0.0.1 through netd, blocking and O_NONBLOCK, poll/select, accept, shutdown, fork, sendmsg/recvmsg, getaddrinfo, the host - every group ran and passed; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("sock: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunCGnuTest()
    {
        if (RunCProgram("/BIN/CGNU.ELF", "BIN/CGNU.ELF") == 0)
        {
            TestVerdict.Skip("gnu: BIN/CGNU.ELF not built - no M12 toolchain + coreutils on the build host (toolchain/gnu/build-gnu.sh, docs/EN/Toolchain.md)");
            return;
        }
        if (pxBad != 0)
            LalLastFault("gnu");
        if (pxBad == 0)
            TestVerdict.Pass("gnu (x86_64-pc-linux-m12 toolchain + M12's glibc: toolchain/cgnu.c runs GNU coreutils 9.7 dynamic (M12's ld.so) and static - every group ran and passed; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("gnu: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static void RunHelloCTest()
    {
        PxBegin();
        int fd = Sys.Open("BIN/HELLOC.ELF", 0);
        if (fd < 0)
        {
            TestVerdict.Skip("helloc: BIN/HELLOC.ELF not built - the build host has no gcc + static glibc (sudo apt install gcc libc6-dev; docs/EN/Toolchain.md)");
            return;
        }
        Sys.Close(fd);
        nint argv = Heap.Alloc(24);
        PokePtr(argv, Sys.StrPtr("one"));
        PokePtr(argv + 8, Sys.StrPtr("two"));
        PokePtr(argv + 16, 0);
        int c = Sys.ExecV("BIN/HELLOC.ELF", argv);
        PxEq(100, c > 0 ? 1 : 0, 1);
        if (c > 0)
            PxEq(101, PxWaitStatus(c), 0);
        if (pxBad != 0)
            LalLastFault("helloc");
        PxKernelClean(110);
        if (pxBad == 0)
            TestVerdict.Pass("helloc (static glibc, toolchain/hello.c: every group ran and passed - counted by the program, which reports checks of a working feature apart from LIMIT checks of an honest refusal; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("helloc: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // ---- F: a native call restarted after a LAL one (140) ----
    private static void LalThenNative()
    {
        int t = Sys.Fork();
        if (t == 0)
        {
            int me = Sys.GetPid();
            Sys.LinuxSyscall3(11, 0, 0, 0);     // munmap of nothing: -EINVAL. Native call 11 answers 0
            for (int i = 0; i < 300; i++)
            {
                int c = Sys.Fork();             // the last child's descriptors may still be closing: it waits
                if (c == 0)
                    Sys.ExitStatus(Sys.GetPid() == me ? 9 : 0);
                if (c < 0 || Sys.Wait(c) != c)
                    Sys.ExitStatus(8);
            }
            Sys.ExitStatus(0);
        }
        PxEq(140, PxWaitStatus(t), 0);          // 9: the parent was told it is the child
    }

    // ---- E: file offsets past 2 GiB through the LAL's door (130-139) ----
    private const long LNX_LSEEK = 8, LNX_PREAD64 = 17, LNX_PWRITE64 = 18, LNX_FTRUNCATE = 77;
    private static void LalOffsets()
    {
        nint path = Sys.StrPtr("/VAR/TMP/LALOFF.TMP");
        int fd = Sys.OpenPtr(path, M12.Abi.SyscallABI.O_RDWR | M12.Abi.SyscallABI.O_CREAT | M12.Abi.SyscallABI.O_TRUNC);
        PxEq(130, fd >= 0 ? 1 : 0, 1);
        if (fd < 0)
            return;
        nint b = Heap.Alloc(16);
        Sys.FWrite(fd, b, 10);
        long g3 = 3L << 30, g5 = 5L << 30;
        long efbig = -M12.Abi.SyscallABI.EFBIG;
        PxEq(131, Sys.LinuxSyscall3(LNX_LSEEK, fd, g3, 0) == g3 ? 1 : 0, 1);            // SEEK_SET 3 GiB
        PxEq(132, Sys.LinuxSyscall3(LNX_LSEEK, fd, 0, 1) == g3 ? 1 : 0, 1);             // SEEK_CUR: still there
        PxEq(133, Sys.LinuxSyscall3(LNX_LSEEK, fd, 0x80000000L, 0) == 0x80000000L ? 1 : 0, 1);   // low half int.MinValue
        PxEq(134, Sys.LinuxSyscall3(LNX_LSEEK, fd, 0xFFFFFFFFL, 0) == 0xFFFFFFFFL ? 1 : 0, 1);   // low half -1
        PxEq(135, Sys.LinuxSyscall3(LNX_LSEEK, fd, 0x100000005L, 0) == 0x100000005L ? 1 : 0, 1); // past 4 GiB
        PxEq(136, Sys.LinuxSyscall3(LNX_LSEEK, fd, 0, 2) == 10 ? 1 : 0, 1);             // SEEK_END: the 10 bytes
        PxEq(137, Sys.LinuxSyscall4(LNX_PREAD64, fd, (long)b, 4, g3) == 0 ? 1 : 0, 1);  // past the end: 0
        PxEq(138, Sys.LinuxSyscall4(LNX_PWRITE64, fd, (long)b, 4, g5) == efbig ? 1 : 0, 1);
        PxEq(139, Sys.LinuxSyscall3(LNX_FTRUNCATE, fd, g5, 0) == efbig ? 1 : 0, 1);
        Sys.Close(fd);
        Sys.Unlink(path);
    }
}
