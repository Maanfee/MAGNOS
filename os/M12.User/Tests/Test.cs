namespace M12.User;

/// <summary>
/// Every userland test, as one standalone ELF: test.elf -> BIN/TEST.ELF.
/// Shell: `test` lists the tests, `test <name> [arg]` runs one - the shell
/// spawns BIN/TEST.ELF with its words as argv[1..] (Sys.ExecV) and waits
/// for it, exactly like `info`.
///
/// The same image is also the helper child the tests spawn (formerly the
/// separate TestChild / BIN/TESTCH.ELF): SpawnTestChild starts
/// `TEST.ELF child` and then tells it what to do over its mailbox -
/// Sys.Send(pid, SELECTOR) [, Sys.Send(pid, extra)] - see ChildMain.
/// </summary>
public static partial class Test
{
    private const int ArgMax = 32;
    private static nint argBuf;    // argv[1]: the test name, C string
    private static int argLen;
    private static bool inRun;     // this process is one test of `test all` / `test quick`
    private static nint childArgv; // { "child", 0 } for SpawnTestChild

    public static void Main()
    {
        argBuf = Heap.Alloc(ArgMax + 1);
        argLen = 0;
        if (argBuf != 0 && Sys.GetArgc() >= 2)
        {
            int got = Sys.GetArg(1, argBuf, ArgMax + 1);
            if (got > 0)
                argLen = got;
        }
        // `TEST.ELF child --one <name>`: this process is one test of a
        // `test all` run - run exactly that test and exit with its verdict
        // (TestVerdict.Finish) instead of printing a listing.
        nint oneName = OneArgName();
        if (oneName != 0)
        {
            // Dispatch() matches on argBuf/argLen - point them at the test
            // name, or every spawned test would dispatch "child" (the helper
            // protocol, which waits for orders forever).
            inRun = true;
            argBuf = oneName;
            argLen = PtLen(oneName);
            RunNamed();
            return;
        }
        if (argLen == 0)
        {
            Console.WriteLine("tests: proc fdsteal isofault sbrkstress sysfault ptr wp uaccess frames port");
            Console.WriteLine("       fsck crashfs fserr lba48 ahci nvme diskperf usbdisk usbperf usbhub usbctrl volfs gpt lseek waitq memv");
            Console.WriteLine("       cowstress arith opt lifecycle pidreuse sched ipcstress portstress pipestress");
            Console.WriteLine("       gcstress gcauto gcprecise kgc threads elffuzz elfmut kstack ustack terminal");
            Console.WriteLine("       console text fb bootinfo walltime shell sigs wake forkclone cowprot ipccontract caps inputauth vfscontract");
            Console.WriteLine("       tty notice fpu irq smp spin timer smpsched pci msi net sock proclist procmany");
            Console.WriteLine("       fdmany lal helloc cstress csig cthread cdyn gnu cmap glibcm cspawn cc bash mmapstress fdlife vma himem");
            Console.WriteLine("       not in all: compiler (opt runs it), spawnbench sbrkbench bkltop (measures), usbplug (the harness plugs), bigvol (a 1.25 TiB disk),");
            Console.WriteLine("       panicfault panicstop panicbusy lockup lockupstop (the kernel stops on purpose: what it draws)");
            Console.WriteLine("       all   (runs every test above and reports)");
            Console.WriteLine("       quick (all without its slowest: " + QuickLeavesOut + ")");
            Sys.Exit();
        }
        RunNamed();
    }

    // One test in this process, ending with its verdict as the exit code
    // (TestVerdict.Finish). A test that cannot report anything (a crash)
    // leaves a non-zero exit status behind for `test all` to see.
    private static void RunNamed()
    {
        TestVerdict.Begin();
        Dispatch();
        TestVerdict.Finish();
    }

    // Byte k of the test name.
    private static int Arg(int k)
    {
        return PeekByte(argBuf + k);
    }

    // Exact name match (a prefix match would make "iso"/"isofault" and
    // "fat"/"fatls" ambiguous).
    private static void Dispatch()
    {
        int n = argLen;
        if (RunPanicTest() != 0)                  // panicfault panicstop panicbusy lockup lockupstop
            return;
        if (n == 5 && Arg(0) == 99 && Arg(1) == 104 && Arg(2) == 105 && Arg(3) == 108 && Arg(4) == 100) // child
        {
            ChildMain();
            return;
        }
        if (n == 3 && Arg(0) == 97 && Arg(1) == 108 && Arg(2) == 108) // all - the whole suite
        {
            RunAll();
            return;
        }
        if (n == 5 && NameIs(argBuf, "quick") != 0)        // the suite without its slow tests
        {
            quick = true;
            RunAll();
            return;
        }
        if (n == 4 && Arg(0) == 112 && Arg(1) == 114 && Arg(2) == 111 && Arg(3) == 99) // proc
        {
            RunProcTest();
            return;
        }
        if (n == 7 && Arg(0) == 102 && Arg(1) == 100 && Arg(2) == 115 && Arg(3) == 116 && Arg(4) == 101 && Arg(5) == 97 && Arg(6) == 108) // fdsteal
        {
            RunFdStealTest();
            return;
        }
        if (n == 8 && Arg(0) == 105 && Arg(1) == 115 && Arg(2) == 111 && Arg(3) == 102 && Arg(4) == 97 && Arg(5) == 117 && Arg(6) == 108 && Arg(7) == 116) // isofault
        {
            RunIsolationFaultTest();
            return;
        }
        if (n == 8 && Arg(0) == 115 && Arg(1) == 121 && Arg(2) == 115 && Arg(3) == 102 && Arg(4) == 97 && Arg(5) == 117 && Arg(6) == 108 && Arg(7) == 116) // sysfault
        {
            RunSyscallFaultTest();
            return;
        }
        if (n == 4 && Arg(0) == 112 && Arg(1) == 111 && Arg(2) == 114 && Arg(3) == 116) // port
        {
            RunPortTest();
            return;
        }
        if (n == 5 && Arg(0) == 108 && Arg(1) == 115 && Arg(2) == 101 && Arg(3) == 101 && Arg(4) == 107) // lseek
        {
            RunLseekTest();
            return;
        }
        if (n == 5 && Arg(0) == 119 && Arg(1) == 97 && Arg(2) == 105 && Arg(3) == 116 && Arg(4) == 113) // waitq
        {
            RunWaitQTest();
            return;
        }
        if (n == 4 && Arg(0) == 109 && Arg(1) == 101 && Arg(2) == 109 && Arg(3) == 118) // memv
        {
            RunMemVerifyTest();
            return;
        }
        if (n == 9 && Arg(0) == 99 && Arg(1) == 111 && Arg(2) == 119 && Arg(3) == 115 && Arg(4) == 116
            && Arg(5) == 114 && Arg(6) == 101 && Arg(7) == 115 && Arg(8) == 115) // cowstress
        {
            RunCowStressTest();
            return;
        }
        if (n == 8 && Arg(0) == 99 && Arg(1) == 111 && Arg(2) == 109 && Arg(3) == 112 && Arg(4) == 105
            && Arg(5) == 108 && Arg(6) == 101 && Arg(7) == 114) // compiler
        {
            // Layer 3 of the compiler tests: the shared suites live in their
            // own ELF (compiler/CompilerTests.Host -> ctest.elf), not in this one.
            int pid = Sys.Exec("BIN/CTEST.ELF");
            if (pid < 0)
                WriteErrnoFail();
            else if (Sys.Wait(pid) == pid && Sys.WaitStatus() == TestVerdict.EXIT_PASSED)
                TestVerdict.Pass("compiler");   // CTEST.ELF printed the suites
            else
                TestVerdict.Fail(" compiler: CTEST.ELF failed or crashed");
            return;
        }
        if (n == 7 && Arg(0) == 116 && Arg(1) == 104 && Arg(2) == 114 && Arg(3) == 101 && Arg(4) == 97
            && Arg(5) == 100 && Arg(6) == 115) // threads
        {
            Sys.AwaitCaps(Sys.CAP_SYS_ADMIN, 200);        // the runner grants it after Exec: maybe not yet here
            int pid = Sys.Exec("BIN/THREADT.ELF");
            if (pid >= 0)
                Sys.CapGrant(pid, Sys.CAP_SYS_ADMIN);     // part H's fault injection (PI_SMP 161)
            if (pid < 0)
                WriteErrnoFail();
            else if (Sys.Wait(pid) == pid && Sys.WaitStatus() == TestVerdict.EXIT_PASSED)
                TestVerdict.Pass("threads");
            else
            {
                Console.Write(" threads: exit status ");
                Console.Write(Sys.WaitStatus());
                LalLastFault(" threads");
                TestVerdict.Fail(" threads: THREADT.ELF failed or crashed");
            }
            return;
        }
        if (n == 9 && Arg(0) == 108 && Arg(1) == 105 && Arg(2) == 102 && Arg(3) == 101 && Arg(4) == 99
            && Arg(5) == 121 && Arg(6) == 99 && Arg(7) == 108 && Arg(8) == 101) // lifecycle
        {
            RunLifecycleTest();
            return;
        }
        if (n == 8 && Arg(0) == 112 && Arg(1) == 105 && Arg(2) == 100 && Arg(3) == 114 && Arg(4) == 101
            && Arg(5) == 117 && Arg(6) == 115 && Arg(7) == 101) // pidreuse
        {
            RunPidReuseTest();
            return;
        }
        if (n == 5 && Arg(0) == 115 && Arg(1) == 99 && Arg(2) == 104 && Arg(3) == 101 && Arg(4) == 100) // sched
        {
            RunSchedTest();
            return;
        }
        if (n == 9 && Arg(0) == 105 && Arg(1) == 112 && Arg(2) == 99 && Arg(3) == 115 && Arg(4) == 116
            && Arg(5) == 114 && Arg(6) == 101 && Arg(7) == 115 && Arg(8) == 115) // ipcstress
        {
            RunIpcStress(0, "ipcstress");
            return;
        }
        if (n == 10 && Arg(0) == 112 && Arg(1) == 111 && Arg(2) == 114 && Arg(3) == 116 && Arg(4) == 115
            && Arg(5) == 116 && Arg(6) == 114 && Arg(7) == 101 && Arg(8) == 115 && Arg(9) == 115) // portstress
        {
            RunIpcStress(1, "portstress");
            return;
        }
        if (n == 10 && Arg(0) == 112 && Arg(1) == 105 && Arg(2) == 112 && Arg(3) == 101 && Arg(4) == 115
            && Arg(5) == 116 && Arg(6) == 114 && Arg(7) == 101 && Arg(8) == 115 && Arg(9) == 115) // pipestress
        {
            RunPipeStress();
            return;
        }
        if (n == 6 && Arg(0) == 102 && Arg(1) == 100 && Arg(2) == 108 && Arg(3) == 105 && Arg(4) == 102
            && Arg(5) == 101) // fdlife
        {
            RunFdLifeTest();
            return;
        }
        if (n == 8 && Arg(0) == 103 && Arg(1) == 99 && Arg(2) == 115 && Arg(3) == 116 && Arg(4) == 114
            && Arg(5) == 101 && Arg(6) == 115 && Arg(7) == 115) // gcstress
        {
            GcStress.Run();
            return;
        }
        if (n == 6 && Arg(0) == 103 && Arg(1) == 99 && Arg(2) == 97 && Arg(3) == 117 && Arg(4) == 116
            && Arg(5) == 111) // gcauto
        {
            GcAuto.Run();
            return;
        }
        if (n == 9 && Arg(0) == 103 && Arg(1) == 99 && Arg(2) == 112 && Arg(3) == 114 && Arg(4) == 101
            && Arg(5) == 99 && Arg(6) == 105 && Arg(7) == 115 && Arg(8) == 101) // gcprecise
        {
            GcPrecise.Run();
            return;
        }
        if (n == 5 && Arg(0) == 108 && Arg(1) == 98 && Arg(2) == 97 && Arg(3) == 52 && Arg(4) == 56) // lba48
        {
            RunLba48Test();
            return;
        }
        if (n == 6 && Arg(0) == 98 && Arg(1) == 105 && Arg(2) == 103 && Arg(3) == 118 && Arg(4) == 111 && Arg(5) == 108) // bigvol
        {
            RunBigVolTest();
            return;
        }
        if (n == 3 && Arg(0) == 109 && Arg(1) == 115 && Arg(2) == 105) // msi
        {
            RunMsiTest();
            return;
        }
        if (n == 4 && Arg(0) == 97 && Arg(1) == 104 && Arg(2) == 99 && Arg(3) == 105) // ahci
        {
            RunAhciTest();
            return;
        }
        if (n == 4 && Arg(0) == 110 && Arg(1) == 118 && Arg(2) == 109 && Arg(3) == 101) // nvme
        {
            RunNvmeTest();
            return;
        }
        if (n == 8 && Arg(0) == 100 && Arg(1) == 105 && Arg(2) == 115 && Arg(3) == 107 && Arg(4) == 112
            && Arg(5) == 101 && Arg(6) == 114 && Arg(7) == 102) // diskperf
        {
            RunDiskPerfTest();
            return;
        }
        if (n == 7 && Arg(0) == 117 && Arg(1) == 115 && Arg(2) == 98 && Arg(3) == 100 && Arg(4) == 105
            && Arg(5) == 115 && Arg(6) == 107) // usbdisk
        {
            RunUsbDiskTest();
            return;
        }
        if (n == 6 && Arg(0) == 117 && Arg(1) == 115 && Arg(2) == 98 && Arg(3) == 104 && Arg(4) == 117
            && Arg(5) == 98) // usbhub
        {
            RunUsbHubTest();
            return;
        }
        if (n == 9 && Arg(0) == 105 && Arg(1) == 110 && Arg(2) == 112 && Arg(3) == 117 && Arg(4) == 116
            && Arg(5) == 97 && Arg(6) == 117 && Arg(7) == 116 && Arg(8) == 104) // inputauth
        {
            RunInputAuthTest();
            return;
        }
        if (n == 7 && Arg(0) == 117 && Arg(1) == 115 && Arg(2) == 98 && Arg(3) == 99 && Arg(4) == 116
            && Arg(5) == 114 && Arg(6) == 108) // usbctrl
        {
            RunUsbCtrlTest();
            return;
        }
        if (n == 7 && Arg(0) == 117 && Arg(1) == 115 && Arg(2) == 98 && Arg(3) == 112 && Arg(4) == 108
            && Arg(5) == 117 && Arg(6) == 103) // usbplug
        {
            RunUsbPlugTest();
            return;
        }
        if (n == 7 && Arg(0) == 117 && Arg(1) == 115 && Arg(2) == 98 && Arg(3) == 112 && Arg(4) == 101
            && Arg(5) == 114 && Arg(6) == 102) // usbperf
        {
            RunUsbPerfTest();
            return;
        }
        if (n == 5 && Arg(0) == 118 && Arg(1) == 111 && Arg(2) == 108 && Arg(3) == 102 && Arg(4) == 115) // volfs
        {
            RunVolFsTest();
            return;
        }
        if (n == 3 && Arg(0) == 107 && Arg(1) == 103 && Arg(2) == 99) // kgc
        {
            KernelGcRun();
            return;
        }
        if (n == 6 && Arg(0) == 98 && Arg(1) == 107 && Arg(2) == 108 && Arg(3) == 116 && Arg(4) == 111 && Arg(5) == 112) // bkltop
        {
            BklTopRun();
            return;
        }
        if (n == 5 && Arg(0) == 115 && Arg(1) == 104 && Arg(2) == 101 && Arg(3) == 108 && Arg(4) == 108) // shell
        {
            ShellTest.Run();
            return;
        }
        if (n == 10 && Arg(0) == 115 && Arg(1) == 112 && Arg(2) == 97 && Arg(3) == 119 && Arg(4) == 110
            && Arg(5) == 98 && Arg(6) == 101 && Arg(7) == 110 && Arg(8) == 99 && Arg(9) == 104) // spawnbench
        {
            SpawnBench.Run();
            return;
        }
        if (n == 9 && Arg(0) == 115 && Arg(1) == 98 && Arg(2) == 114 && Arg(3) == 107 && Arg(4) == 98
            && Arg(5) == 101 && Arg(6) == 110 && Arg(7) == 99 && Arg(8) == 104) // sbrkbench (a measure, not in test all)
        {
            SbrkBench.Run();
            return;
        }
        if (n == 7 && Arg(0) == 101 && Arg(1) == 108 && Arg(2) == 102 && Arg(3) == 102 && Arg(4) == 117
            && Arg(5) == 122 && Arg(6) == 122) // elffuzz
        {
            ElfFuzz.Run();
            return;
        }
        if (n == 6 && Arg(0) == 101 && Arg(1) == 108 && Arg(2) == 102 && Arg(3) == 109 && Arg(4) == 117
            && Arg(5) == 116) // elfmut
        {
            ElfMut.Run();
            return;
        }
        if (n == 4 && Arg(0) == 102 && Arg(1) == 115 && Arg(2) == 99 && Arg(3) == 107) // fsck
        {
            Fsck.Run();
            return;
        }
        if (n == 7 && Arg(0) == 99 && Arg(1) == 111 && Arg(2) == 110 && Arg(3) == 115 && Arg(4) == 111
            && Arg(5) == 108 && Arg(6) == 101) // console
        {
            ConsoleTest.Run();
            return;
        }
        if (n == 7 && Arg(0) == 99 && Arg(1) == 114 && Arg(2) == 97 && Arg(3) == 115 && Arg(4) == 104
            && Arg(5) == 102 && Arg(6) == 115) // crashfs
        {
            CrashFs.Run();
            return;
        }
        if (n == 5 && Arg(0) == 102 && Arg(1) == 115 && Arg(2) == 101 && Arg(3) == 114 && Arg(4) == 114) // fserr
        {
            FsErr.Run();
            return;
        }
        if (n == 6 && Arg(0) == 107 && Arg(1) == 115 && Arg(2) == 116 && Arg(3) == 97 && Arg(4) == 99
            && Arg(5) == 107) // kstack
        {
            RunKStackTest();
            return;
        }
        if (n == 6 && Arg(0) == 117 && Arg(1) == 115 && Arg(2) == 116 && Arg(3) == 97 && Arg(4) == 99
            && Arg(5) == 107) // ustack
        {
            RunUStackTest();
            return;
        }
        if (n == 5 && Arg(0) == 97 && Arg(1) == 114 && Arg(2) == 105 && Arg(3) == 116 && Arg(4) == 104) // arith
        {
            RunArithTest();
            return;
        }
        if (n == 3 && Arg(0) == 111 && Arg(1) == 112 && Arg(2) == 116) // opt
        {
            RunOptTest();
            return;
        }
        if (n == 3 && Arg(0) == 112 && Arg(1) == 116 && Arg(2) == 114) // ptr
        {
            RunPtrTest();
            return;
        }
        if (n == 3 && Arg(0) == 103 && Arg(1) == 112 && Arg(2) == 116) // gpt
        {
            RunGptTest();
            return;
        }
        if (n == 2 && Arg(0) == 119 && Arg(1) == 112) // wp
        {
            RunWpTest();
            return;
        }
        if (NameIs(argBuf, "text") != 0)
        {
            RunTextTest();
            return;
        }
        if (n == 8 && Arg(0) == 119 && Arg(1) == 97 && Arg(2) == 108 && Arg(3) == 108 && Arg(4) == 116 && Arg(5) == 105
            && Arg(6) == 109 && Arg(7) == 101) // walltime
        {
            RunWallTimeTest();
            return;
        }
        if (n == 8 && Arg(0) == 98 && Arg(1) == 111 && Arg(2) == 111 && Arg(3) == 116 && Arg(4) == 105 && Arg(5) == 110
            && Arg(6) == 102 && Arg(7) == 111) // bootinfo
        {
            RunBootInfoTest();
            return;
        }
        if (n == 2 && Arg(0) == 102 && Arg(1) == 98) // fb
        {
            RunFbTest();
            return;
        }
        if (n == 7 && Arg(0) == 117 && Arg(1) == 97 && Arg(2) == 99 && Arg(3) == 99 && Arg(4) == 101 && Arg(5) == 115 && Arg(6) == 115) // uaccess
        {
            RunUaccessTest();
            return;
        }
        if (n == 6 && Arg(0) == 102 && Arg(1) == 114 && Arg(2) == 97 && Arg(3) == 109 && Arg(4) == 101 && Arg(5) == 115) // frames
        {
            RunFramesTest();
            return;
        }
        if (n == 4 && Arg(0) == 115 && Arg(1) == 105 && Arg(2) == 103 && Arg(3) == 115) // sigs
        {
            RunSigsTest();
            return;
        }
        if (n == 4 && Arg(0) == 119 && Arg(1) == 97 && Arg(2) == 107 && Arg(3) == 101) // wake
        {
            RunWakeTest();
            return;
        }
        if (n == 9 && Arg(0) == 102 && Arg(1) == 111 && Arg(2) == 114 && Arg(3) == 107 && Arg(4) == 99 && Arg(5) == 108 && Arg(6) == 111 && Arg(7) == 110 && Arg(8) == 101) // forkclone
        {
            RunForkCloneTest();
            return;
        }
        if (n == 7 && Arg(0) == 99 && Arg(1) == 111 && Arg(2) == 119 && Arg(3) == 112 && Arg(4) == 114 && Arg(5) == 111 && Arg(6) == 116) // cowprot
        {
            RunCowProtTest();
            return;
        }
        if (n == 11 && Arg(0) == 105 && Arg(1) == 112 && Arg(2) == 99 && Arg(3) == 99 && Arg(4) == 111 && Arg(5) == 110
            && Arg(6) == 116 && Arg(7) == 114 && Arg(8) == 97 && Arg(9) == 99 && Arg(10) == 116) // ipccontract
        {
            RunIpcContractTest();
            return;
        }
        if (n == 11 && Arg(0) == 118 && Arg(1) == 102 && Arg(2) == 115 && Arg(3) == 99 && Arg(4) == 111 && Arg(5) == 110
            && Arg(6) == 116 && Arg(7) == 114 && Arg(8) == 97 && Arg(9) == 99 && Arg(10) == 116) // vfscontract
        {
            RunVfsContractTest();
            return;
        }
        if (n == 6 && Arg(0) == 118 && Arg(1) == 99 && Arg(2) == 101 && Arg(3) == 120 && Arg(4) == 101
            && Arg(5) == 99) // vcexec - run by `test vfscontract`, not listed
        {
            RunVcExecTest();
            return;
        }
        if (n == 7 && Arg(0) == 118 && Arg(1) == 99 && Arg(2) == 115 && Arg(3) == 112 && Arg(4) == 97
            && Arg(5) == 119 && Arg(6) == 110) // vcspawn - run by `test vfscontract`, not listed
        {
            RunVcSpawnTest();
            return;
        }
        if (n == 3 && Arg(0) == 116 && Arg(1) == 116 && Arg(2) == 121) // tty
        {
            RunTtyTest();
            return;
        }
        if (n == 3 && Arg(0) == 108 && Arg(1) == 97 && Arg(2) == 108) // lal
        {
            RunLalTest();
            return;
        }
        if (n == 7 && Arg(0) == 99 && Arg(1) == 116 && Arg(2) == 104 && Arg(3) == 114 && Arg(4) == 101 && Arg(5) == 97 && Arg(6) == 100) // cthread
        {
            RunCThreadTest();
            return;
        }
        if (n == 4 && Arg(0) == 99 && Arg(1) == 100 && Arg(2) == 121 && Arg(3) == 110) // cdyn
        {
            RunCDynTest();
            return;
        }
        if (n == 3 && Arg(0) == 103 && Arg(1) == 110 && Arg(2) == 117) // gnu
        {
            RunCGnuTest();
            return;
        }
        if (n == 2 && Arg(0) == 99 && Arg(1) == 99) // cc
        {
            RunCcTest();
            return;
        }
        if (n == 4 && Arg(0) == 98 && Arg(1) == 97 && Arg(2) == 115 && Arg(3) == 104) // bash
        {
            RunBashTest();
            return;
        }
        if (n == 4 && Arg(0) == 99 && Arg(1) == 109 && Arg(2) == 97 && Arg(3) == 112) // cmap
        {
            RunCMapTest();
            return;
        }
        if (n == 6 && Arg(0) == 99 && Arg(1) == 115 && Arg(2) == 112 && Arg(3) == 97 && Arg(4) == 119 && Arg(5) == 110) // cspawn
        {
            RunCSpawnTest();
            return;
        }
        if (n == 6 && Arg(0) == 103 && Arg(1) == 108 && Arg(2) == 105 && Arg(3) == 98 && Arg(4) == 99 && Arg(5) == 109) // glibcm
        {
            RunGlibcMTest();
            return;
        }
        if (n == 4 && Arg(0) == 99 && Arg(1) == 115 && Arg(2) == 105 && Arg(3) == 103) // csig
        {
            RunCSigTest();
            return;
        }
        if (n == 7 && Arg(0) == 99 && Arg(1) == 115 && Arg(2) == 116 && Arg(3) == 114 && Arg(4) == 101 && Arg(5) == 115 && Arg(6) == 115) // cstress
        {
            RunCStressTest();
            return;
        }
        if (n == 6 && Arg(0) == 104 && Arg(1) == 101 && Arg(2) == 108 && Arg(3) == 108 && Arg(4) == 111 && Arg(5) == 99) // helloc
        {
            RunHelloCTest();
            return;
        }
        if (n == 3 && Arg(0) == 110 && Arg(1) == 101 && Arg(2) == 116) // net
        {
            RunNetTest();
            return;
        }
        if (n == 4 && Arg(0) == 115 && Arg(1) == 111 && Arg(2) == 99 && Arg(3) == 107) // sock
        {
            RunCSockTest();
            return;
        }
        if (n == 8 && Arg(0) == 112 && Arg(1) == 114 && Arg(2) == 111 && Arg(3) == 99 && Arg(4) == 108 && Arg(5) == 105 && Arg(6) == 115 && Arg(7) == 116) // proclist
        {
            RunProcListTest();
            return;
        }
        if (n == 8 && Arg(0) == 112 && Arg(1) == 114 && Arg(2) == 111 && Arg(3) == 99 && Arg(4) == 109 && Arg(5) == 97 && Arg(6) == 110 && Arg(7) == 121) // procmany
        {
            RunProcManyTest();
            return;
        }
        if (n == 8 && Arg(0) == 115 && Arg(1) == 109 && Arg(2) == 112 && Arg(3) == 115 && Arg(4) == 99 && Arg(5) == 104 && Arg(6) == 101 && Arg(7) == 100) // smpsched
        {
            RunSmpSchedTest();
            return;
        }
        if (n == 5 && Arg(0) == 116 && Arg(1) == 105 && Arg(2) == 109 && Arg(3) == 101 && Arg(4) == 114) // timer
        {
            RunTimerTest();
            return;
        }
        if (n == 4 && Arg(0) == 115 && Arg(1) == 112 && Arg(2) == 105 && Arg(3) == 110) // spin
        {
            RunSpinTest();
            return;
        }
        if (n == 3 && Arg(0) == 115 && Arg(1) == 109 && Arg(2) == 112) // smp
        {
            RunSmpTest();
            return;
        }
        if (n == 6 && Arg(0) == 102 && Arg(1) == 100 && Arg(2) == 109 && Arg(3) == 97 && Arg(4) == 110 && Arg(5) == 121) // fdmany
        {
            RunFdManyTest();
            return;
        }
        if (n == 3 && Arg(0) == 112 && Arg(1) == 99 && Arg(2) == 105) // pci
        {
            RunPciTest();
            return;
        }
        if (n == 3 && Arg(0) == 105 && Arg(1) == 114 && Arg(2) == 113) // irq
        {
            RunIrqTest();
            return;
        }
        if (n == 3 && Arg(0) == 102 && Arg(1) == 112 && Arg(2) == 117) // fpu
        {
            RunFpuTest();
            return;
        }
        if (n == 6 && Arg(0) == 110 && Arg(1) == 111 && Arg(2) == 116 && Arg(3) == 105 && Arg(4) == 99 && Arg(5) == 101) // notice
        {
            RunNoticeTest();
            return;
        }
        if (n == 7 && Arg(0) == 116 && Arg(1) == 116 && Arg(2) == 121 && Arg(3) == 115 && Arg(4) == 112
            && Arg(5) == 105 && Arg(6) == 110) // ttyspin - run by `test tty`, not listed
        {
            RunTtySpin();
            return;
        }
        if (n == 8 && Arg(0) == 116 && Arg(1) == 116 && Arg(2) == 121 && Arg(3) == 99 && Arg(4) == 114
            && Arg(5) == 97 && Arg(6) == 115 && Arg(7) == 104) // ttycrash - run by `test tty`, not listed
        {
            RunTtyCrash();
            return;
        }
        if (n == 4 && Arg(0) == 99 && Arg(1) == 97 && Arg(2) == 112 && Arg(3) == 115) // caps
        {
            RunCapsTest();
            return;
        }
        if (n == 7 && Arg(0) == 99 && Arg(1) == 97 && Arg(2) == 112 && Arg(3) == 101 && Arg(4) == 120
            && Arg(5) == 101 && Arg(6) == 99) // capexec - run by `test caps`, not listed
        {
            RunCapExecTest();
            return;
        }
        if (n == 8 && Arg(0) == 116 && Arg(1) == 101 && Arg(2) == 114 && Arg(3) == 109 && Arg(4) == 105
            && Arg(5) == 110 && Arg(6) == 97 && Arg(7) == 108) // terminal
        {
            RunTerminalTest();
            return;
        }
        if (n == 3 && Arg(0) == 118 && Arg(1) == 109 && Arg(2) == 97) // vma
        {
            RunVmaTest();
            return;
        }
        if (n == 10 && Arg(0) == 109 && Arg(1) == 109 && Arg(2) == 97 && Arg(3) == 112 && Arg(4) == 115
            && Arg(5) == 116 && Arg(6) == 114 && Arg(7) == 101 && Arg(8) == 115 && Arg(9) == 115) // mmapstress
        {
            RunMmapStressTest();
            return;
        }
        if (n == 6 && Arg(0) == 104 && Arg(1) == 109 && Arg(2) == 97 && Arg(3) == 114 && Arg(4) == 103 && Arg(5) == 115) // hmargs (himem's exec child)
        {
            RunHmArgs();
            return;
        }
        if (n == 5 && Arg(0) == 104 && Arg(1) == 105 && Arg(2) == 109 && Arg(3) == 101 && Arg(4) == 109) // himem
        {
            RunHighMemTest();
            return;
        }
        if (n == 10 && Arg(0) == 115 && Arg(1) == 98 && Arg(2) == 114 && Arg(3) == 107 && Arg(4) == 115
            && Arg(5) == 116 && Arg(6) == 114 && Arg(7) == 101 && Arg(8) == 115 && Arg(9) == 115) // sbrkstress
        {
            RunSbrkStressTest();
            return;
        }
        if (n == 11 && Arg(0) == 107 && Arg(1) == 115 && Arg(2) == 116 && Arg(3) == 97 && Arg(4) == 99
            && Arg(5) == 107 && Arg(6) == 103 && Arg(7) == 117 && Arg(8) == 97 && Arg(9) == 114
            && Arg(10) == 100) // kstackguard
        {
            // Only does something in a kernel built with
            // KernelStacks.OverflowSelfTest = 1: recurses in the kernel into
            // the guard page - the machine halts with KERNEL STACK OVERFLOW.
            Console.WriteLine("kstackguard: kernel recursion into the guard page (debug kernels halt here)");
            // CAP_SYS_ADMIN (the shell grants it for this test)
            Sys.AwaitCaps(Sys.CAP_SYS_ADMIN, 200);
            if (Sys.SchedVerify(99) == -1 && Sys.Errno() == 1)
                Console.WriteLine("kstackguard: refused - needs CAP_SYS_ADMIN");
            else
                Console.WriteLine("kstackguard: returned - this kernel has OverflowSelfTest = 0");
            return;
        }
        Console.WriteLine("unknown test (try: test)");
    }

    // ============================== test all ==============================
    // `test all` runs every test as its OWN process - so a crash or a hang
    // in one test can neither kill nor stall the run - while its output
    // stays live on the console (the runner never redirects stdout), and
    // reports each result on the coloured screen afterwards.
    //
    // The verdict travels as the child's exit code (TestVerdict.Finish ->
    // SYS_EXIT_STATUS), read here with Sys.WaitStatus() once Wait() reaps
    // it. That is the one channel a crashing test cannot fake, and it is
    // why the text on the console is never parsed.
    //
    // The list is the `test` listing in Main, minus its "not in all" line.
    // (25 tests that others cover were removed and 4 merged into
    // isofault, procmany, vfscontract and opt - docs/EN/RegressionTestTable.md.)
    private const string AllA =
        "proc fdsteal isofault sbrkstress sysfault";
    private const string AllB =
        "ptr wp uaccess frames port fsck crashfs fserr lba48 ahci nvme diskperf usbdisk usbperf usbhub usbctrl volfs gpt";
    private const string AllC =
        "lseek waitq memv cowstress vma mmapstress himem";
    private const string AllD =
        "arith opt lifecycle pidreuse sched ipcstress portstress pipestress fdlife gcstress gcauto gcprecise kgc threads elffuzz elfmut";
    private const string AllE = "kstack ustack terminal console text fb bootinfo walltime shell sigs wake forkclone cowprot ipccontract caps inputauth vfscontract tty notice fpu irq smp spin timer smpsched pci msi net sock proclist procmany fdmany lal helloc cstress csig cthread cdyn gnu cmap glibcm cspawn cc bash";

    // `test quick` (docs/MasterRoadmap.md 0.1.3): `test all` without these, about
    // two thirds of its time - for the day's work, with the tests of
    // what was changed named besides. Its verdict says what it left out: never
    // a replacement of `test all`.
    private const string QuickLeavesOut = "crashfs fserr ahci nvme vfscontract cmap glibcm cc";
    private static bool quick;

    // 1 = name is a word of list
    private static int InList(nint name, string list)
    {
        int i = 0;
        while (i < list.Length)
        {
            int k = 0;
            while (CharAt(list, i + k) != 0 && CharAt(list, i + k) != 32 && PeekByte(name + k) == CharAt(list, i + k))
                k = k + 1;
            if (PeekByte(name + k) == 0 && (CharAt(list, i + k) == 0 || CharAt(list, i + k) == 32))
                return 1;
            while (CharAt(list, i) != 0 && CharAt(list, i) != 32)
                i = i + 1;
            i = i + 1;
        }
        return 0;
    }

    // argv[3] as a sealed, NUL-terminated C string, or 0 when absent (or
    // empty). Used for the `--one` sub-mode; the copy also gives a stable
    // home for the name while the test runs. (execv puts the path in
    // argv[0]: the child sees "child" "--one" name as argv[1..3].)
    private static nint ChildNameArg()
    {
        if (Sys.GetArgc() < 4)
            return 0;
        nint scratch = Heap.Alloc(ArgMax + 1);
        if (scratch == 0)
            return 0;
        int n = Sys.GetArg(3, scratch, ArgMax + 1);
        if (n <= 0)
            return 0;
        PokeByte(scratch + (n > ArgMax ? ArgMax : n), 0);
        return scratch;
    }

    private static bool IsChildMode()
    {
        if (argLen != 5)
            return false;
        int i = 0;
        while (i < 5)
        {
            if (Arg(i) != CharAt("child", i))
                return false;
            i = i + 1;
        }
        return true;
    }

    // argv[3] when argv[1] is "child" and argv[2] is "--one", else 0.
    private static nint OneArgName()
    {
        if (!IsChildMode() || Sys.GetArgc() < 4)
            return 0;
        nint b = Heap.Alloc(8);
        if (b == 0 || Sys.GetArg(2, b, 8) != 5)
            return 0;
        int i = 0;
        while (i < 5)
        {
            if (PeekByte(b + i) != CharAt("--one", i))
                return 0;
            i = i + 1;
        }
        return ChildNameArg();
    }

    // character i of a test-name constant, 0 past its end
    private static int CharAt(string s, int i)
    {
        return i < s.Length ? s[i] : 0;
    }

    /// <summary>Start BIN/TEST.ELF with "child --one &lt;name&gt;" and return its
    /// pid, or -1. Same pattern as ExecChild/SpawnTestChild, one word longer:
    /// argv = { "child", "--one", name, 0 }.</summary>
    private static int SpawnOne(nint name)
    {
        nint word = Heap.Alloc(8);
        nint path = Heap.Alloc(16);
        childArgv = Heap.Alloc(32);
        if (word == 0 || path == 0 || childArgv == 0)
            return -1;
        PokeByte(word + 0, 99);  // c
        PokeByte(word + 1, 104); // h
        PokeByte(word + 2, 105); // i
        PokeByte(word + 3, 108); // l
        PokeByte(word + 4, 100); // d
        PokeByte(word + 5, 0);
        PokeByte(path + 0, 66);  // B
        PokeByte(path + 1, 73);  // I
        PokeByte(path + 2, 78);  // N
        PokeByte(path + 3, 47);  // /
        PokeByte(path + 4, 84);  // T
        PokeByte(path + 5, 69);  // E
        PokeByte(path + 6, 83);  // S
        PokeByte(path + 7, 84);  // T
        PokeByte(path + 8, 46);  // .
        PokeByte(path + 9, 69);  // E
        PokeByte(path + 10, 76); // L
        PokeByte(path + 11, 70); // F
        PokeByte(path + 12, 0);
        PokePtr(childArgv, word);
        PokePtr(childArgv + 8, Sys.StrPtr("--one"));
        PokePtr(childArgv + 16, name);
        PokePtr(childArgv + 24, 0);
        return Sys.ExecVPtr(path, childArgv);
    }

    // fsck / crashfs (on-disk fault injection, simulated power cut), caps.
    private static int OneNeedsAdmin(nint name)
    {
        if (NameIs(name, "fsck") != 0 || NameIs(name, "crashfs") != 0 || NameIs(name, "caps") != 0 || NameIs(name, "pci") != 0 || NameIs(name, "proclist") != 0 || NameIs(name, "ipccontract") != 0
            || NameIs(name, "vfscontract") != 0 || NameIs(name, "lba48") != 0 || NameIs(name, "bigvol") != 0 || NameIs(name, "fserr") != 0 || NameIs(name, "ahci") != 0 || NameIs(name, "nvme") != 0 || NameIs(name, "diskperf") != 0 || NameIs(name, "usbdisk") != 0 || NameIs(name, "usbperf") != 0 || NameIs(name, "usbhub") != 0 || NameIs(name, "usbctrl") != 0 || NameIs(name, "usbplug") != 0 || NameIs(name, "volfs") != 0 || NameIs(name, "gpt") != 0 || NameIs(name, "msi") != 0 || NameIs(name, "himem") != 0 || NameIs(name, "threads") != 0)
            return 1;
        return 0;
    }

    private static int NameIs(nint p, string s)
    {
        int i = 0;
        while (CharAt(s, i) != 0)
        {
            if (PeekByte(p + i) != CharAt(s, i))
                return 0;
            i = i + 1;
        }
        if (PeekByte(p + i) != 0)
            return 0;
        return 1;
    }

    /// <summary>Run one named test as its own process and return its exit
    /// code (TestVerdict.EXIT_PASSED = passed), or -1 when it could not be
    /// started at all.</summary>
    private static int RunOne(nint name)
    {
        int pid = SpawnOne(name);
        if (pid < 0)
            return -1;
        // The tests that need CAP_SYS_ADMIN get it from this runner (which
        // got it from the shell); the rest run with nothing, like any
        // exec'd program. Refused harmlessly when the runner holds none.
        if (OneNeedsAdmin(name) != 0)
            Sys.CapGrant(pid, Sys.CAP_SYS_ADMIN);
        int reaped = Sys.Wait(pid);
        if (reaped != pid)
            return -1;
        return Sys.WaitStatus();
    }

    /// <summary>
    /// `test all`: run every test as its own process, then report. With
    /// arg2 = "--summary" the screen is cleared first and only the report
    /// is printed - the form the shell's `test all` uses.
    /// </summary>
    private static void RunAll()
    {
        int summary = 0;
        nint b = Heap.Alloc(ArgMax + 1);
        if (b != 0 && Sys.GetArgc() >= 3)
        {
            int n = Sys.GetArg(2, b, ArgMax + 1);
            if (n == 9 && PeekByte(b + 0) == 45) // "--summary"
            {
                int i = 1;
                int ok = 1;
                while (i < 9)
                {
                    if (PeekByte(b + i) != CharAt("--summary", i))
                        ok = 0;
                    i = i + 1;
                }
                if (ok != 0)
                    summary = 1;
            }
        }

        // Live phase: announce each test by name, then let the test process
        // print its own verdict right behind it - so the console reads
        //   test isofault
        //   [Passed]
        //   test fsck
        //   [Failed]
        // ...for the whole run. The screen is cleared only once, at the end,
        // right before the report.
        int passed = 0;
        int failed = 0;
        int killed = 0;
        int skipped = 0;
        int ran = 0;
        int li = 0;
        nint listed = TotalTests();
        // (a word of QuickLeavesOut that is no test: ran != total, the run fails)
        nint total = quick ? listed - CountWords(QuickLeavesOut) : listed;
        nint names = Heap.Alloc(listed * 8);   // the names to report later (8-byte pointers: Heap.Alloc is high)
        nint statusOf = Heap.Alloc(listed * 4); // each test's status
        nint msOf = Heap.Alloc(listed * 4);    // each test's time, ms (docs/MasterRoadmap.md 0.1.1)
        if (names == 0 || statusOf == 0 || msOf == 0)
        {
            Console.WriteLine("[Failed] all: no memory for the report");
            return;
        }
        while (li < listed)
        {
            nint name = NamePtr(li);
            li = li + 1;
            if (name == 0)
                break;
            if (quick && InList(name, QuickLeavesOut) != 0)
                continue;
            PokePtr(names + ran * 8, name);
            Console.Write("[");
            Console.Write(ran + 1);
            Console.Write("/");
            Console.Write(total);
            Console.Write("] test ");
            Sys.WritePtr(name);
            Console.WriteLine();
            long started = Sys.Uptime();
            int status = RunOne(name);
            PokeLE32(statusOf + ran * 4, status);
            PokeLE32(msOf + ran * 4, (int)(Sys.Uptime() - started));
            ran = ran + 1;
            if (status == TestVerdict.EXIT_PASSED)
                passed = passed + 1;
            else if (status == TestVerdict.EXIT_SKIPPED)
                skipped = skipped + 1;
            else
            {
                failed = failed + 1;
                if (status >= 128)
                    killed = killed + 1;
            }
        }

        // After every test VFS.ELF still has room for one more RPC channel (a
        // new driver): a test or hook that left a client - and its shm attach -
        // behind fails the run (SYS_FAT_CRASH 29: free slots | 256 = exact).
        int vfsSlots = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 29, 0, 0);
        if (vfsSlots < 0 || (vfsSlots & 255) == 0)
            failed = failed + 1;

        // Report phase: the whole run is done - wipe the screen and print
        // only the verdicts, one per line, green for pass and red for fail.
        if (summary != 0)
            Console.Clear();
        else
            Console.WriteLine();
        if (vfsSlots < 0 || (vfsSlots & 255) == 0)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("[Fail] VFS.ELF has no free shm attach slot after the run (SYS_FAT_CRASH 29 = {0})", vfsSlots);
        }
        else
            Console.WriteLine("VFS.ELF shm attach slots free after the run: {0} of {1}", vfsSlots & 255, M12.Abi.MemoryLayout.SHM_MAX_ATTACH);
        Console.ForegroundColor = ConsoleColor.White;
        li = 0;
        while (li < ran)
        {
            nint name = PeekPtr(names + li * 8);
            int status = PeekLE32(statusOf + li * 4);
            if (status == TestVerdict.EXIT_PASSED)
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.Write("[Pass] test ");
                Sys.WritePtr(name);
                WriteMs(PeekLE32(msOf + li * 4));
            }
            else if (status == TestVerdict.EXIT_SKIPPED)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.Write("[Skip] test ");
                Sys.WritePtr(name);
                WriteMs(PeekLE32(msOf + li * 4));
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.Write("[Fail] test ");
                Sys.WritePtr(name);
                WriteMs(PeekLE32(msOf + li * 4));
            }
            Console.ForegroundColor = ConsoleColor.White;
            li = li + 1;
        }
        ReportSlowest(names, msOf, ran);

        Console.WriteLine();
        if (failed == 0 && ran == total)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write(quick ? "[Passed] quick (not `test all`; left out: " + QuickLeavesOut + "): " : "[Passed] all ");
            Console.Write(passed);
            Console.Write(" tests passed");
            if (skipped > 0)
            {
                Console.Write(", ");
                Console.Write(skipped);
                Console.Write(" skipped");
            }
            Console.WriteLine();
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Write(quick ? "[Failed] quick: " : "[Failed] all: ");
            Console.Write(failed);
            Console.Write(" of ");
            Console.Write(ran);
            Console.Write(" failed");
            if (killed > 0)
            {
                Console.Write(" (");
                Console.Write(killed);
                Console.Write(" killed by a signal)");
            }
            // the failed ones by name - the list above may have scrolled off
            Console.Write(":");
            int fi = 0;
            while (fi < ran)
            {
                int fst = PeekLE32(statusOf + fi * 4);
                if (fst != TestVerdict.EXIT_PASSED && fst != TestVerdict.EXIT_SKIPPED)
                {
                    Console.Write(" ");
                    Sys.WritePtr(PeekPtr(names + fi * 8));
                }
                fi = fi + 1;
            }
            Console.WriteLine();
        }
        Console.ForegroundColor = ConsoleColor.White;
    }

    // ----- the test list -----

    private static nint TotalTests()
    {
        return CountWords(AllA) + CountWords(AllB) + CountWords(AllC) + CountWords(AllD) + CountWords(AllE);
    }

    private static nint CountWords(string s)
    {
        int n = 0;
        int i = 0;
        int c = CharAt(s, 0);
        while (c != 0)
        {
            if (c != 32 && (i == 0 || CharAt(s, i - 1) == 32))
                n = n + 1;
            i = i + 1;
            c = CharAt(s, i);
        }
        return n;
    }

    private static string AllList(int group)
    {
        if (group == 0)
            return AllA;
        if (group == 1)
            return AllB;
        if (group == 2)
            return AllC;
        if (group == 3)
            return AllD;
        return AllE;
    }

    /// <summary>Word `index` of the whole list as a fresh NUL-terminated
    /// string, or 0 when out of range (or out of memory).</summary>
    private static nint NamePtr(int index)
    {
        nint idx = index;
        int ci = 0;
        while (ci < 5)
        {
            nint words = CountWords(AllList(ci));
            if (idx < words)
            {
                string p = AllList(ci);
                int i = 0;
                int at = 0;
                int w = 0;
                int c = CharAt(p, 0);
                while (c != 0)
                {
                    if (c != 32)
                    {
                        if (i == w)
                            w = i;
                    }
                    else if (i > w)
                    {
                        if (at == idx)
                            return SealName(p, w, i - w);
                        at = at + 1;
                        w = i + 1;
                    }
                    else
                        w = i + 1;
                    i = i + 1;
                    c = CharAt(p, i);
                }
                if (i > w && at == idx)
                    return SealName(p, w, i - w);
                return 0;
            }
            idx = idx - words;
            ci = ci + 1;
        }
        return 0;
    }

    private static nint SealName(string src, int from, int len)
    {
        nint p = Heap.Alloc(len + 1);
        if (p == 0)
            return 0;
        int i = 0;
        while (i < len)
        {
            PokeByte(p + i, src[from + i]);
            i = i + 1;
        }
        PokeByte(p + len, 0);
        return p;
    }

    // ================= helper child (formerly TestChild) =================

    public const int SEL_ISO_WRITE = 1;      // test isofault, part 1
    public const int SEL_PORT_CHILD = 5;     // test port
    public const int SEL_SYSCALL_FAULT = 9;  // spawn -> syscall fault
    public const int SEL_STACK_OVERFLOW = 10; // test ustack
    public const int SEL_OPEN_FD_REPORT = 17; // test fdsteal, victim: opens a file, reports its own fd
    public const int SEL_CHECK_NO_INHERIT = 18; // test fdsteal, spawned-after-the-attack witness

    // test waitq: pid-reuse black-box test of the kernel wait queues
    public const int SEL_WAITQ_READER = 27; // block reading an inherited pipe fd; extra = 1: also expect one mail
    public const int SEL_WAITQ_RECV = 28;   // block in Recv forever (killed by the test)
    public const int SEL_SIGPAGES = 29;     // started with no signal window: a catching handler must be refused (ENOMEM)

    private static void ChildMain()
    {
        // `--one <name>`: a `test all` run asks for one test in this child
        // instead of the mailbox selector protocol below. The verdict (and
        // the exit code) come from the test itself.
        if (OneArgName() != 0)
        {
            RunNamed();
            return;
        }
        nint sb = Heap.Alloc(4);
        int sel = Sys.Recv(sb);
        while (sel < 0)
        {
            Sys.Yield();
            sel = Sys.Recv(sb);
        }

        if (sel == SEL_ISO_WRITE)
        {
            // the parent's address in two parts of 30 bits and the rest (a
            // message is an int; the heap is in the high window)
            int lo = Sys.Recv(sb);
            while (lo < 0)
            {
                Sys.Yield();
                lo = Sys.Recv(sb);
            }
            int hi = Sys.Recv(sb);
            while (hi < 0)
            {
                Sys.Yield();
                hi = Sys.Recv(sb);
            }
            nint addr = (nint)(((long)hi << 30) | (long)lo);
            // Isolation check: writing here must never reach the
            // parent's physical memory, whether this lands on a mapped
            // page in our own private space or faults (killed cleanly
            // by the ring-3 handler either way).
            Sys.UserProbeWrite(addr, 0x12345678);
            Sys.Exit();
        }
        else if (sel == SEL_PORT_CHILD)
        {
            int port = Sys.Recv(sb);
            while (port < 0)
            {
                Sys.Yield();
                port = Sys.Recv(sb);
            }
            Sys.PortSend(port, 0xBEEF);
            Sys.Exit();
        }
        else if (sel == SEL_SYSCALL_FAULT)
        {
            int r = Sys.RawSyscall(9999, 0, 0);
            int e = Sys.Errno();
            if (r == -1 && e == 38) // ENOSYS
                Sys.Send(Sys.GetPpid(), 0x5CA11FA1);
            Sys.Exit();
        }
        else if (sel == SEL_STACK_OVERFLOW)
        {
            // Real (non-tail) recursion: the "+ 1" after the recursive
            // call forces a genuine return address + frame per level, so
            // this reliably outgrows the per-process stack window (1 MiB)
            // (AddressSpace.UserStackSize) and page-faults into unmapped
            // memory - caught by the SAME ring-3 fault path as a #DE (test arith),
            // just via vector 14 (page fault) instead of #DE.
            int r = Overflow(1);
            Console.Write((char)(48 + (r & 1))); // unreachable if the fault fires
            Sys.Exit();
        }
        else if (sel == SEL_OPEN_FD_REPORT)
        {
            // test fdsteal "victim": opens a real fd of its own, reports
            // the fd number to the reporter, then stays alive (silent,
            // bounded) so the fd is still valid while the test process attempts
            // to arm a share for it despite not owning it.
            int reporterPid = Sys.Recv(sb);
            while (reporterPid < 0)
            {
                Sys.Yield();
                reporterPid = Sys.Recv(sb);
            }
            int fd = Sys.Open("BIN/TEST.ELF", 0); // O_RDONLY - always exists
            int tries = 0;
            while (tries < 32)
            {
                if (Sys.Send(reporterPid, 0x66000000 | (fd & 255)) >= 0)
                    break;
                Sys.Yield();
                tries = tries + 1;
            }
            int n = 0;
            while (n < 40) // ~2s - comfortably outlives the attack attempt
            {
                Sys.Sleep(50);
                n = n + 1;
            }
            if (fd >= 0)
                Sys.Close(fd);
            Sys.Exit();
        }
        else if (sel == SEL_CHECK_NO_INHERIT)
        {
            // test fdsteal "witness": spawned AFTER the test process's attempted
            // theft. Reports whatever Sys.InheritedFd() sees - must be
            // -1 if the ownership check in VFS.SetPendingShare/
            // ApplyPendingShare actually held.
            int reporterPid = Sys.Recv(sb);
            while (reporterPid < 0)
            {
                Sys.Yield();
                reporterPid = Sys.Recv(sb);
            }
            int got = Sys.InheritedFd();
            int tag = 0x63000000; // 'c'
            int payload;
            if (got < 0)
                payload = tag | 1; // "got nothing" - the good outcome
            else
                payload = tag | 0; // "got something" - theft succeeded
            int tries = 0;
            while (tries < 32)
            {
                if (Sys.Send(reporterPid, payload) >= 0)
                    break;
                Sys.Yield();
                tries = tries + 1;
            }
            Sys.Exit();
        }
        else if (sel == SEL_WAITQ_READER)
        {
            // extra: 1 = the test will also mail us while we are blocked on
            // the pipe; that mail must still be waiting after the read.
            int expectMail = Sys.Recv(sb);
            while (expectMail < 0)
            {
                Sys.Yield();
                expectMail = Sys.Recv(sb);
            }
            int fd = Sys.InheritedFd();
            nint rb = Heap.Alloc(4);
            int n = Sys.Read(fd, rb, 1);           // blocks until the test writes
            int b = 0;
            if (n == 1)
                b = PeekByte(rb);
            int reporter = Sys.GetPpid();
            ReportTo(reporter, 0x57000000 | ((n & 255) << 8) | b);  // 'W' n byte
            if (expectMail == 1)
            {
                int m = Sys.Recv(sb);
                ReportTo(reporter, 0x58000000 | (m & 0xFFFF));      // 'X' mail
            }
            Sys.Exit();
        }
        else if (sel == SEL_SIGPAGES)
        {
            int bad = 0;
            if (VcErr(Sys.Signal(M12.Abi.SyscallABI.SIGUSR1, Sys.TestSigHandlerAddr()), 12) != 1)
                bad = bad + 1;
            if (Sys.Signal(M12.Abi.SyscallABI.SIGUSR1, 1) < 0)
                bad = bad + 2;                       // SIG_IGN still works
            if (Sys.Signal(M12.Abi.SyscallABI.SIGUSR1, 0) < 0)
                bad = bad + 4;                       // ...and SIG_DFL
            Sys.ExitStatus(bad);
        }
        else if (sel == SEL_WAITQ_RECV)
        {
            // Blocks in Recv until the test kills it: leaves a pid that died
            // blocked in an IPC receive, for the next process to reuse.
            while (true)
                Sys.Recv(sb);
        }
        else
        {
            Sys.Exit();
        }
    }

    // Send value to pid, retrying while its mailbox is full.
    private static void ReportTo(int pid, int value)
    {
        int tries = 0;
        while (tries < 32)
        {
            if (Sys.Send(pid, value) >= 0)
                return;
            Sys.Yield();
            tries = tries + 1;
        }
    }

    private static int Overflow(int n)
    {
        int localPad = n + 1;
        return Overflow(localPad) + 1;
    }

    // ============================== tests ==============================

    private static void RunProcTest()
    {
        // Deterministic failure contract checks. These must fail with the
        // documented errno rather than an arbitrary -1/0.
        if (Sys.Wait(999) != -1 || Sys.Errno() != 10)       // no such child (a Pid nobody has): ECHILD
        {
            ProcFail(1, Sys.Errno());
            return;
        }
        if (Sys.Spawn(0) != -1 || Sys.Errno() != 22)
        {
            ProcFail(2, Sys.Errno());
            return;
        }
        if (Sys.Exec("BIN/DOES_NOT_EXIST.ELF") != -1 || Sys.Errno() != 2)
        {
            ProcFail(3, Sys.Errno());
            return;
        }

        // Cycles 0 and 1 (one of each program) are a warm-up, not measured:
        // the first exec after boot makes things that stay - the servers'
        // buffers and caches (the VFS's staging buffer, block / dentry /
        // inode caches), the kernel's heap. `test proc` runs first in
        // `test all`, so measuring from cycle 0 counted them as a leak.
        int i = 0;
        int firstPid = -1;                     // the slot of the first child
        int lastPid = -1;
        int memFreeBefore = 0;
        while (i < 6)
        {
            if (i == 2)
                memFreeBefore = Sys.MemFree();
            int pid;
            if ((i & 1) == 0)
                pid = Sys.Exec("BIN/HELLO.ELF");
            else
                pid = Sys.Exec("BIN/ECHO.ELF");

            if (pid < 0)
            {
                WriteErrnoFail();
                return;
            }

            // Slot reuse: each cycle fully reaps before the next spawn,
            // so the allocator's lowest-free-slot scan must hand back
            // the exact same slot every time - with a new Pid each time
            // (Pids come from a counter: docs/EN/ProcessList.md).
            int slotNow = ProcInfo(2, pid);
            if (i == 0)
                firstPid = slotNow;
            else if (slotNow != firstPid || pid == lastPid)
            {
                ProcFail(4, pid);
                return;
            }
            lastPid = pid;

            int waited = Sys.Wait(pid);
            if (waited != pid)
            {
                WriteErrnoFail();
                return;
            }
            i = i + 1;
        }

        // Address-space cleanup / zombie leak: four full exec->exit->
        // reap cycles must leave exactly as many free physical frames
        // as before them. Any leftover from AddressSpace.Free or
        // CloseAllForProcess would show up here as a real, growing gap.
        int memFreeAfter = Sys.MemFree();
        if (memFreeAfter != memFreeBefore)
        {
            ProcFail(5, memFreeBefore - memFreeAfter);
            return;
        }

        // Multiple children held concurrently: spawn three before
        // waiting for any of them, confirm they're pairwise distinct
        // pids (nothing reused while all three are still alive), then
        // reap each one specifically by pid - not just via Wait(-1).
        int pidA = Sys.Exec("BIN/HELLO.ELF");
        int pidB = Sys.Exec("BIN/ECHO.ELF");
        int pidC = Sys.Exec("BIN/HELLO.ELF");
        if (pidA < 0 || pidB < 0 || pidC < 0)
        {
            WriteErrnoFail();
            return;
        }
        if (pidA == pidB || pidB == pidC || pidA == pidC)
        {
            ProcFail(6, pidA);
            return;
        }
        if (Sys.Wait(pidB) != pidB || Sys.Wait(pidA) != pidA || Sys.Wait(pidC) != pidC)
        {
            ProcFail(7, Sys.Errno());
            return;
        }

        if (Sys.Wait(-1) != -1 || Sys.Errno() != 10)
        {
            ProcFail(8, Sys.Errno());
            return;
        }
        TestVerdict.Pass("proc");
    }

    // which check of `test proc` failed, and the value it saw
    private static void ProcFail(int step, int v)
    {
        Console.Write(" proc: step ");
        Console.Write(step);
        Console.Write(" failed, value ");
        Console.Write(v);
        Console.WriteLine();
        TestVerdict.Fail();
    }

    private static void RunFdStealTest()
    {
        // P0 regression for the SetPendingShare confused-deputy: this
        // test process (the "attacker") learns a REAL fd number belonging to a
        // separate victim process, arms a share for it despite not
        // owning it, then Execs its own witness child. The witness must
        // see NOTHING inherited - VFS.SetPendingShare must have refused
        // to arm a foreign fd in the first place.
        int myPid = Sys.GetPid();
        int victimPid = SpawnTestChild(SEL_OPEN_FD_REPORT, myPid);
        if (victimPid < 0)
        {
            TestVerdict.Fail();
            return;
        }

        nint sb5 = Heap.Alloc(4);
        int victimFd = -2;
        int tries = 0;
        while (tries < 128)
        {
            int m = Sys.Recv(sb5);
            if (((m >> 24) & 255) == 0x66)
            {
                victimFd = m & 255;
                break;
            }
            Sys.Yield();
            tries = tries + 1;
        }

        int witnessPid = -1;
        int gotNothing = 0;
        if (victimFd >= 0)
        {
            Sys.SetPendingShare(victimFd); // NOT our fd - must be refused
            witnessPid = SpawnTestChild(SEL_CHECK_NO_INHERIT, myPid);
            if (witnessPid >= 0)
            {
                int wtries = 0;
                while (wtries < 128)
                {
                    int m = Sys.Recv(sb5);
                    if (((m >> 24) & 255) == 0x63)
                    {
                        gotNothing = m & 255;
                        break;
                    }
                    Sys.Yield();
                    wtries = wtries + 1;
                }
            }
        }

        // Cleanup: both are our own direct children.
        Sys.Kill(victimPid);
        int w1 = Sys.Wait(victimPid);
        int w2 = -2;
        if (witnessPid >= 0)
            w2 = Sys.Wait(witnessPid);

        if (victimFd >= 0 && witnessPid >= 0 && gotNothing == 1
            && w1 == victimPid && w2 == witnessPid)
            TestVerdict.Pass(); // foreign fd was never shared
        else
            TestVerdict.Fail();
    }

    /// <summary>Start a helper child: this same image as `TEST.ELF child`,
    /// which then waits for its selector (see ChildMain).</summary>
    private static int ExecChild()
    {
        if (childArgv == 0)
        {
            nint word = Heap.Alloc(8);
            childArgv = Heap.Alloc(16);
            if (word == 0 || childArgv == 0)
                return -1;
            PokeByte(word + 0, 99);  // c
            PokeByte(word + 1, 104); // h
            PokeByte(word + 2, 105); // i
            PokeByte(word + 3, 108); // l
            PokeByte(word + 4, 100); // d
            PokeByte(word + 5, 0);
            PokePtr(childArgv, word);
            PokePtr(childArgv + 8, 0);
        }
        return Sys.ExecV("BIN/TEST.ELF", childArgv);
    }

    /// <summary>
    /// Exec the consolidated test-child image and tell it what to run.
    /// selector is always sent; extra is sent too when >= 0 (port-based
    /// tests need a second word: the port id).
    /// </summary>
    private static int SpawnTestChild(int selector, int extra)
    {
        int pid = ExecChild();
        if (pid < 0)
            return -1;
        int tries = 0;
        while (tries < 32)
        {
            if (Sys.Send(pid, selector) >= 0)
                break;
            Sys.Yield();
            tries = tries + 1;
        }
        if (extra >= 0)
        {
            tries = 0;
            while (tries < 32)
            {
                if (Sys.Send(pid, extra) >= 0)
                    break;
                Sys.Yield();
                tries = tries + 1;
            }
        }
        return pid;
    }

    // ---- test isofault ----
    // A process's memory is its own, and the kernel's is out of its reach.
    //  1  this process owns a heap word; a child of another program image
    //     (Exec: its own address space) writes another value at the SAME
    //     address. Whether its write lands on a page of its own or faults,
    //     ours must be as it was.
    //  2  ring 3 reads and writes the kernel: its image, its heap, low memory
    //     (0xB8000, the old VGA text window), page 0. Each access in a forked child, which must die
    //     with status 139 (128 + SIGSEGV). A child that survives exits 0 - an
    //     access that worked is a failure. (It used to be one: the test only
    //     waited for the child and passed either way.)
    //  3  the same probes on the child's own memory work (status 0) - else 2
    //     would prove nothing.
    private static int IsoTouch(nint addr, int write)
    {
        int pid = Sys.Fork();
        if (pid == 0)
        {
            if (write != 0)
                Sys.UserProbeWrite(addr, 0x55AA55AA);
            else
                Sys.UserProbeRead(addr);
            Sys.ExitStatus(0);                    // it worked
        }
        if (pid < 0 || Sys.Wait(pid) != pid)
            return -1;
        return Sys.WaitStatus();
    }

    // A child reads (write 0) or writes the address high * 4 GB + low, which is
    // nobody's, while page low is the process's own: 139. (A
    // kernel that looks at the low 32 bits alone finds the page there and says "try
    // again": the child never ended - killed here after 3 s (137).
    private static unsafe int IsoTouchHigh(int high, nint low, int write)
    {
        int pid = Sys.Fork();
        if (pid == 0)
        {
            // (not a cast: the compiler's conv.u keeps 32 bits of it)
            long at = ((long)high << 32) | (uint)low;
            int* p = *(int**)&at;
            if (write != 0)
                *p = 1;
            else
                write = *p;
            Sys.ExitStatus(write == int.MinValue ? 1 : 0);
        }
        int t = 0;
        while (pid > 0 && t < 300)
        {
            if (Sys.WaitEx(pid, Sys.WNOHANG) == pid)
                return Sys.WaitStatus();
            Sys.Sleep(10);
            t = t + 1;
        }
        Sys.Kill(pid);
        if (pid < 0 || Sys.Wait(pid) != pid)
            return -1;
        return Sys.WaitStatus();
    }

    private static int IsoKernelAddr(int i)
    {
        if (i == 0) return 0x100000;                                 // the kernel image
        if (i == 1) return M12.Abi.MemoryLayout.KERNEL_HEAP_BASE;    // its heap
        if (i == 2) return 0xB8000;                                  // low memory (the old VGA text window): the kernel's
        return 16;                                                   // page 0
    }

    private static void RunIsolationFaultTest()
    {
        PxBegin();
        // 1
        nint slot = Heap.Alloc(4);
        int parentMark = -1431655766;             // 0xAAAAAAAA
        Sys.UserProbeWrite(slot, parentMark);
        int pid = SpawnTestChild(SEL_ISO_WRITE, (int)(slot & 0x3FFFFFFF));
        int sendTries = 0;
        while (pid > 0 && sendTries < 32 && Sys.Send(pid, (int)(slot >> 30)) < 0)   // the rest of the address
        {
            Sys.Yield();
            sendTries = sendTries + 1;
        }
        PxEq(1, pid > 0 ? 1 : 0, 1);
        if (pid > 0)
            PxEq(2, Sys.Wait(pid), pid);
        PxEq(3, Sys.UserProbeRead(slot), parentMark);
        // 2
        int i = 0;
        while (i < 4)
        {
            PxEq(10 + i, IsoTouch(IsoKernelAddr(i), 0), 139);
            PxEq(20 + i, IsoTouch(IsoKernelAddr(i), 1), 139);
            i = i + 1;
        }
        // 3
        PxEq(30, IsoTouch(slot, 0), 0);
        PxEq(31, IsoTouch(slot, 1), 0);
        PxEq(32, Sys.UserProbeRead(slot), parentMark);               // (the child's own copy)
        // 4: our page's address, plus 4 GB and plus 126 TB
        PxEq(40, IsoTouchHigh(1, slot, 0), 139);
        PxEq(41, IsoTouchHigh(1, slot, 1), 139);
        PxEq(42, IsoTouchHigh(0x7E00, slot, 0), 139);
        PxEq(43, IsoTouchHigh(0x7E00, slot, 1), 139);
        IsoWide();
        if (pxBad == 0)
            TestVerdict.Pass("isofault (another program's write at our address does not reach us; kernel image, kernel heap, low memory, page 0 and our own page's address plus 4 GB: every read and write from ring 3 is SIGSEGV; int 0x81, RawSyscall3, the futex stubs and the typed file, memory and IPC calls refuse an address above 4 GB or use it whole, never cut; the heap keeps 64-bit addresses; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("isofault: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
    }

    // 5: int 0x81, the native calls with 64-bit arguments
    // (NATIVE_WIDE). SYS_FSTAT64(fd, buf) writes the file's size at buf: our
    // buffer works; its address plus 4 GB - the same low half - is refused
    // (EFAULT) and nothing lands in our buffer, where a cut address would write
    // it; an int's sign extension (-1) passes (EBADF), its zero extension
    // (0xFFFFFFFF) is too wide; an unused third argument is checked as well.
    private static unsafe void IsoWide()
    {
        int fd = Sys.OpenPtr(Sys.StrPtr("BIN/HELLO.ELF"), 0);
        PxEq(50, fd >= 0 ? 1 : 0, 1);
        long* buf = (long*)Heap.Alloc(16);
        buf[0] = 0x5A5A5A5A5A5A5A5AL;
        int sz = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FSTAT64, fd, (nint)buf, 0);
        long size = buf[0];
        PxEq(51, sz == 0 && size > 0 ? 1 : 0, 1);
        buf[0] = 0;
        PxEq(52, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_FSTAT64, fd, (long)buf, 0), 0);
        PxEq(53, buf[0] == size ? 1 : 0, 1);
        buf[0] = 0x5A5A5A5A5A5A5A5AL;
        int r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_FSTAT64, fd, (long)buf + 0x100000000L, 0);
        PxEq(54, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        PxEq(55, buf[0] == 0x5A5A5A5A5A5A5A5AL ? 1 : 0, 1);    // nothing written at the cut address
        r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_FSTAT64, -1L, (long)buf, 0);
        PxEq(56, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EBADF ? 1 : 0, 1);
        r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_FSTAT64, 0xFFFFFFFFL, (long)buf, 0);
        PxEq(57, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_FSTAT64, fd, (long)buf, 0x100000000L);
        PxEq(58, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        PxEq(59, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_GETPID, 0, 0, 0), Sys.GetPid());
        // 60-66 (step 3): the typed file calls (Sys.cs, nint addresses, stubs
        // through int 0x81) - the same address plus 4 GB through Fstat64, Read,
        // OpenPtr and Stat is refused whole; through int 0x80 it was cut to our
        // own buffer / path and the call worked on it
        long up = 0x100000000L;
        buf[0] = 0x5A5A5A5A5A5A5A5AL;
        r = Sys.Fstat64(fd, (nint)buf + (nint)up);
        PxEq(60, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        PxEq(61, buf[0] == 0x5A5A5A5A5A5A5A5AL ? 1 : 0, 1);
        byte* b = (byte*)buf;
        r = Sys.Read(fd, (nint)b + (nint)up, 4);
        PxEq(62, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        PxEq(63, buf[0] == 0x5A5A5A5A5A5A5A5AL ? 1 : 0, 1);
        // the refused read moved nothing: the file still starts at offset 0
        r = Sys.Read(fd, (nint)b, 4);
        PxEq(64, r == 4 && b[0] == 0x7F && b[1] == (byte)'E' && b[2] == (byte)'L' && b[3] == (byte)'F' ? 1 : 0, 1);
        int fd2 = Sys.OpenPtr((nint)Sys.StrPtr("BIN/HELLO.ELF") + (nint)up, 0);
        PxEq(65, fd2 == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        if (fd2 >= 0)
            Sys.Close(fd2);
        r = Sys.Stat((nint)Sys.StrPtr("BIN/HELLO.ELF") + (nint)up);
        PxEq(66, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        // 73-76 (step 3, IPC group and the generic calls): RawSyscall3 with an
        // nint address, Recv, PortRecv and Signal - the address plus 4 GB is
        // refused; cut, each one worked on our buffer (or handler) instead
        buf[0] = 0x5A5A5A5A5A5A5A5AL;
        r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FSTAT64, fd, (nint)buf + (nint)up, 0);
        PxEq(73, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT && buf[0] == 0x5A5A5A5A5A5A5A5AL ? 1 : 0, 1);
        // a message of our own waits, so a cut Recv returns it instead of blocking
        Sys.Send(Sys.GetPid(), 0x5A17);
        r = Sys.Recv((nint)buf + (nint)up);
        // the refused Recv took nothing (never blocks: cut, the first took it)
        int kept = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV, (nint)buf, M12.Abi.SyscallABI.RECV_NOWAIT, 0);
        PxEq(74, r == -1 && kept == 0x5A17 ? 1 : 0, 1);
        int port = Sys.PortCreate();
        Sys.PortSend(port, 7);
        r = Sys.PortRecv(port, (nint)buf + (nint)up);
        PxEq(75, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        r = Sys.Signal(M12.Abi.SyscallABI.SIGUSR1, (nint)Sys.NoopSigHandlerAddr() + (nint)up);
        PxEq(76, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        Sys.Signal(M12.Abi.SyscallABI.SIGUSR1, Sys.SIG_DFL);
        // 77-79 (step 3, thread runtime): the futex stubs pass the word's
        // address whole - plus 4 GB is EFAULT; cut, the wake found our own word
        // (nobody waits: 0) and the wait compared it (EAGAIN: it is not 5)
        int* word = (int*)buf;
        word[0] = 7;
        // (plus 256 GB for the wake: it checks only the window, as Linux's
        // private futex - our buffer is in the sbrk heap, in the high window,
        // and plus 4 GB is still inside it)
        r = Sys.FutexWake((nint)word + unchecked((nint)0x4000000000L), 1);
        PxEq(77, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        r = Sys.FutexWait((nint)word + (nint)up, 5, 0);
        PxEq(78, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        PxEq(79, Sys.FutexWake((nint)word, 1), 0);           // the word itself: nobody waits
        // 80-83 (step 3, Heap): a block's header holds its size and the free
        // list's next address in 8 bytes each ([size:8][next:8], Heap.cs) - the
        // old one held them in 4 + 4, where a 64-bit address does not fit
        nint ha = Heap.Alloc(64);
        nint hb = Heap.Alloc(64);
        nint hc = Heap.Alloc(64);
        PxEq(80, *(long*)(ha - 16) == 80 ? 1 : 0, 1);         // 64 + the 16-byte header
        Heap.Free(ha);
        Heap.Free(hc);                                      // hb between them: not merged
        PxEq(81, *(long*)(ha - 8) == (long)(hc - 16) ? 1 : 0, 1);
        nint again = Heap.Alloc(64);
        PxEq(82, again == ha ? 1 : 0, 1);                   // first fit: the same block
        nint lit = Sys.StrPtr("isofault");
        PxEq(83, *(byte*)lit == (byte)'i' && *(byte*)(lit + 8) == 0 ? 1 : 0, 1);
        Heap.Free(again);
        Heap.Free(hb);
        // 84-85 (step 4.1): the kernel refuses an argument a call does not take
        // whole (Syscall.WideArgs) before it dispatches - even for a call that
        // reads no argument; the same call with an int answers
        r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_GETPID, up, 0, 0);
        PxEq(84, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        PxEq(85, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_GETPID, 7, 0, 0) == Sys.GetPid() ? 1 : 0, 1);
        Sys.Close(fd);
        Heap.Free((nint)buf);
        // 67-72 (step 3, memory group): a page of ours plus 4 GB through
        // Munmap and Protect does not reach our page (refused with EFAULT until
        // step 4.3; since then taken whole: outside every window - munmap 0,
        // mprotect EINVAL) - it stays mapped and writable; UserProbeRead / UserProbeWrite / MmioRead32 use the address
        // whole - nothing is mapped there: SIGSEGV (139). Cut to 32 bits each one
        // acted on our own page instead. Each in a child of its own.
        int m = Sys.MmapLow(4096, Sys.PROT_READ | Sys.PROT_WRITE, Sys.MAP_PRIVATE | Sys.MAP_ANONYMOUS);
        *(int*)m = 0x1234;
        PxEq(67, IsoWideChild(0, m), 0);
        PxEq(68, IsoWideChild(1, m), 0);
        PxEq(69, IsoWideChild(2, m), 139);
        PxEq(70, IsoWideChild(3, m), 139);
        PxEq(71, IsoWideChild(4, m), 139);
        // 86-87 (step 4.2): the page fault handler gets the whole address; our
        // page plus 512 GB (PML4 entry 1, nothing there) is past what the
        // kernel's page-table walks can name (AddressSpace.WalkLimit): SIGSEGV.
        // Walked through entry 0 it was our own page: "allowed, try again" -
        // the read and the write faulted for ever.
        PxEq(86, IsoWideChild(5, m), 139);
        PxEq(87, IsoWideChild(6, m), 139);
        PxEq(72, Sys.Munmap(m, 4096), 0);
    }

    private static unsafe int IsoWideChild(int what, nint at)
    {
        int pid = Sys.Fork();
        if (pid == 0)
        {
            long up = 0x100000000L;
            nint far = at + (nint)up;
            int bad = 0;
            // since step 4.3 munmap and mprotect take the address whole: page +
            // 4 GB is outside every window - nothing to unmap there (0, as on
            // Linux), mprotect EINVAL; our page untouched either way
            if (what == 0)
            {
                int r = Sys.Munmap(far, 4096);
                bad = r == 0 && *(int*)at == 0x1234 ? 0 : 1;
            }
            else if (what == 1)
            {
                int r = Sys.Protect(far, Sys.PROT_READ);
                *(int*)at = 5;                    // SIGSEGV if our page went read-only
                bad = r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EINVAL ? 0 : 1;
            }
            else if (what == 2)
                Sys.UserProbeRead(far);
            else if (what == 3)
                Sys.UserProbeWrite(far, 1);
            else if (what == 5)
                Sys.UserProbeRead(at + unchecked((nint)0x8000000000L));
            else if (what == 6)
                Sys.UserProbeWrite(at + unchecked((nint)0x8000000000L), 1);
            else
                Sys.MmioRead32(far);
            Sys.ExitStatus(bad);
        }
        if (pid < 0 || Sys.Wait(pid) != pid)
            return -1;
        return Sys.WaitStatus();
    }

    private static void RunSyscallFaultTest()
    {
        // "spawn -> syscall fault": an unknown syscall number must come
        // back as -1/ENOSYS and let the child continue running (proven
        // by the magic word it sends right before exiting normally).
        int pid = SpawnTestChild(SEL_SYSCALL_FAULT, -1);
        if (pid < 0)
        {
            TestVerdict.Fail();
            return;
        }
        nint sb = Heap.Alloc(4);
        int got = -1;
        int tries = 0;
        while (tries < 64)
        {
            int m = Sys.Recv(sb);
            if (m == 0x5CA11FA1)
            {
                got = m;
                break;
            }
            Sys.Yield();
            tries = tries + 1;
        }
        int waited = Sys.Wait(pid);
        if (got == 0x5CA11FA1 && waited == pid)
            TestVerdict.Pass(); //
        else
            TestVerdict.Fail();
    }

    private static void RunPortTest()
    {
        // Parent creates a port, passes id to child over its mailbox,
        // blocks on PortRecv; child PortSend(magic) then exits.
        int port = Sys.PortCreate();
        if (port < 0)
        {
            TestVerdict.Fail();
            return;
        }
        int pid = SpawnTestChild(SEL_PORT_CHILD, port);
        if (pid < 0)
        {
            TestVerdict.Fail();
            return;
        }
        int data = Sys.PortRecv(port, 0);
        int waited = Sys.Wait(pid);
        // SYS_PORT_CALL (the RPC halves in one syscall, IPC.PortCall): to its
        // own port it sends, then receives what it sent at once; a send to
        // no port fails with that error and receives nothing (no block)
        int own = port & 0xFFFF;
        int echo = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_PORT_CALL, (own << 16) | own, 0x4321, 0);
        int stale = own ^ (1 << 5);               // its own slot, another generation: no port
        int bogus = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_PORT_CALL, (stale << 16) | own, 0x5555, 0);
        int bogusErr = Sys.Errno();
        int replyRecv = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_PORT_REPLY_RECV, (own << 16) | own, 0x6789, 0);
        if (waited == pid && data == 0xBEEF && echo == 0x4321 && bogus == -1 && bogusErr != M12.Abi.SyscallABI.EINTR
            && replyRecv == 0x6789)
            TestVerdict.Pass();
        else
        {
            Console.WriteLine($"port: data {data} waited {waited}/{pid}; PORT_CALL to itself {echo}, to no port {bogus} (errno {bogusErr}), REPLY_RECV {replyRecv}");
            TestVerdict.Fail();
        }
    }

    // Little-endian 32-bit access built from bytes (addr need not be aligned).
    /// <summary>`test all`'s report: " (N ms)" and the end of the line.</summary>
    private static void WriteMs(int ms)
    {
        Console.Write(" (");
        Console.Write(ms);
        Console.WriteLine(" ms)");
    }

    /// <summary>`test all`'s time summary (docs/MasterRoadmap.md 0.1.1): the
    /// tests' total and the 10 slowest, each line "[time] ..." (the harness
    /// prints them; build/vmtest-wsl.sh). msOf is overwritten (-1 = taken).</summary>
    private static void ReportSlowest(nint names, nint msOf, int ran)
    {
        long sum = 0;
        int i = 0;
        while (i < ran)
        {
            sum = sum + PeekLE32(msOf + i * 4);
            i = i + 1;
        }
        Console.WriteLine();
        Console.Write(quick ? "[time] quick: " : "[time] all: ");
        Console.Write(ran);
        Console.Write(" tests, ");
        Console.Write(sum / 1000);
        Console.WriteLine(" s in all; the slowest:");
        int rank = 1;
        while (rank <= 10 && rank <= ran)
        {
            int best = -1;
            int bestMs = -1;
            i = 0;
            while (i < ran)
            {
                int ms = PeekLE32(msOf + i * 4);
                if (ms > bestMs)
                {
                    bestMs = ms;
                    best = i;
                }
                i = i + 1;
            }
            if (best < 0)
                break;
            Console.Write("[time] ");
            Console.Write(rank);
            Console.Write(". ");
            Sys.WritePtr(PeekPtr(names + best * 8));
            Console.Write(" ");
            Console.Write(bestMs);
            Console.Write(" ms (");
            Console.Write(sum > 0 ? (int)(bestMs * 100L / sum) : 0);
            Console.WriteLine("%)");
            PokeLE32(msOf + best * 4, -1);
            rank = rank + 1;
        }
    }

    private static void PokeLE32(nint addr, int val)
    {
        PokeByte(addr, val);
        PokeByte(addr + 1, val >> 8);
        PokeByte(addr + 2, val >> 16);
        PokeByte(addr + 3, val >> 24);
    }

    // One slot of an argv / envp array: an 8-byte pointer (64-bit plan step
    // 4.6 - the native exec ABI had 4-byte slots).
    private static unsafe void PokePtr(nint addr, nint val)
    {
        *(long*)addr = val;
    }

    private static unsafe nint PeekPtr(nint addr)
    {
        return (nint)(*(long*)addr);
    }

    private static int PeekLE32(nint addr)
    {
        return PeekByte(addr) | (PeekByte(addr + 1) << 8) | (PeekByte(addr + 2) << 16) | (PeekByte(addr + 3) << 24);
    }

    /// <summary>
    /// test waitq: black-box check of the kernel wait queues across pid reuse
    /// (a pid killed while blocked must leave nothing behind for the next
    /// process that gets the same pid), plus the kernel's own invariant
    /// checker (Sys.WaitQCheck, must report 0 violations).
    ///   A: reader blocks on a pipe -> killed + reaped -> new reader (same
    ///      pid) blocks on the same pipe -> one byte written -> it wakes
    ///      with exactly that byte.
    ///   B: a process dies blocked in Recv -> its pid's new occupant blocks
    ///      on the pipe -> the test mails it while blocked -> after the pipe
    ///      read the mail must still be in its mailbox (a blocked-elsewhere
    ///      target used to swallow Send).
    /// </summary>
    private static void RunWaitQTest()
    {
        nint pair = Heap.Alloc(8);
        nint buf = Heap.Alloc(4);
        if (pair == 0 || buf == 0 || Sys.Pipe(pair) != 0)
        {
            TestVerdict.Fail();
            return;
        }
        int rfd = PeekLE32(pair);
        int wfd = PeekLE32(pair + 4);

        // ---- A ----
        int p1 = SpawnWaitqReader(rfd, 0);
        Sys.Sleep(50);                         // let it block in Read
        int k1 = Sys.Kill(p1);
        int w1 = Sys.Wait(p1);
        int v1 = Sys.WaitQCheck();
        int p2 = SpawnWaitqReader(rfd, 0);
        Sys.Sleep(50);
        PokeByte(buf, 65);                     // 'A'
        int wr1 = Sys.FWrite(wfd, buf, 1);
        int r2 = WaitReport();
        int w2 = Sys.Wait(p2);
        int okA = 0;
        if (p1 > 0 && k1 >= 0 && w1 == p1 && v1 == 0 && p2 > 0 && wr1 == 1
            && r2 == (0x57000000 | (1 << 8) | 65) && w2 == p2)
            okA = 1;

        // ---- B ----
        int p3 = SpawnTestChild(SEL_WAITQ_RECV, -1);
        Sys.Sleep(50);                         // let it block in Recv
        int k3 = Sys.Kill(p3);
        int w3 = Sys.Wait(p3);
        int p4 = SpawnWaitqReader(rfd, 1);
        Sys.Sleep(50);                         // it now waits on the pipe
        int sent = Sys.Send(p4, 0x4D41);       // must be queued, not swallowed
        PokeByte(buf, 66);                     // 'B'
        int wr2 = Sys.FWrite(wfd, buf, 1);
        int r4 = WaitReport();
        int m4 = WaitReport();
        int w4 = Sys.Wait(p4);
        int v2 = Sys.WaitQCheck();
        int okB = 0;
        if (p3 > 0 && k3 >= 0 && w3 == p3 && p4 > 0 && sent >= 0 && wr2 == 1
            && r4 == (0x57000000 | (1 << 8) | 66) && m4 == (0x58000000 | 0x4D41)
            && w4 == p4 && v2 == 0)
            okB = 1;

        Sys.Close(rfd);
        Sys.Close(wfd);
        Heap.Free(pair);
        Heap.Free(buf);

        if (okA == 1 && okB == 1)
        {
            TestVerdict.Pass();
            Console.Write(" waitq (pid reused: A ");
            if (p2 == p1)
                Console.Write("yes");
            else
                Console.Write("no");
            Console.Write(", B ");
            if (p4 == p3)
                Console.Write("yes");
            else
                Console.Write("no");
            Console.WriteLine(")");
            return;
        }
        TestVerdict.Fail();
        Console.Write(" waitq A: p1=");
        Console.Write(p1);
        Console.Write(" p2=");
        Console.Write(p2);
        Console.Write(" check=");
        Console.Write(v1);
        Console.Write(" report=0x");
        Console.Write("{0:X8}", (uint)(r2));
        Console.WriteLine();
        Console.Write("        B: p3=");
        Console.Write(p3);
        Console.Write(" p4=");
        Console.Write(p4);
        Console.Write(" send=");
        Console.Write(sent);
        Console.Write(" report=0x");
        Console.Write("{0:X8}", (uint)(r4));
        Console.Write(" mail=0x");
        Console.Write("{0:X8}", (uint)(m4));
        Console.Write(" check=");
        Console.WriteLine(v2);
    }

    // ---- test kstack ----
    // Kernel stacks now live in a guarded window (KernelStacks: 16KB of
    // stack over a 16KB unmapped guard, canary at the bottom, fill pattern
    // for a high-water mark). This drives deep kernel paths - FAT create/
    // write/read/unlink, pipes, fork+wait, Exec of a real ELF - then asks the
    // kernel for the deepest stack use ever seen (SchedVerify(3)) and the
    // smashed canaries (SchedVerify(4)). Pass: no canary smashed and the
    // high-water mark below 75% of the stack.
    private const int KsStackBytes = 16384;

    private static void RunKStackTest()
    {
        nint buf = Heap.Alloc(512);
        int k = 0;
        while (k < 512)
        {
            PokeByte(buf + k, 65 + k % 26);
            k = k + 1;
        }
        int round = 0;
        int errs = 0;
        while (round < 5)
        {
            int fd = Sys.Open("KSTACK.TXT", 13);
            if (fd < 0)
                errs = errs + 1;
            else
            {
                if (PsWriteAll(fd, buf, 512) != 512)
                    errs = errs + 1;
                Sys.Close(fd);
            }
            fd = Sys.Open("KSTACK.TXT", 0);
            if (fd >= 0)
            {
                Sys.Read(fd, buf, 512);
                Sys.Close(fd);
            }
            if (Sys.Pipe(buf) == 0)
            {
                int r = PeekLE32(buf);
                int w = PeekLE32(buf + 4);
                PokeByte(buf + 8, 90);
                Sys.FWrite(w, buf + 8, 1);
                Sys.Read(r, buf + 16, 1);
                Sys.Close(r);
                Sys.Close(w);
            }
            int c = Sys.Fork();
            if (c == 0)
                Sys.Exit();
            if (c > 0)
                Sys.Wait(c);
            int h = Sys.Exec("BIN/HELLO.ELF");
            if (h > 0)
                Sys.Wait(h);
            round = round + 1;
        }
        Sys.Unlink(Sys.StrPtr("KSTACK.TXT"));   // its file is not left behind
        Console.WriteLine("  (kstack: the Hello lines above come from the Exec part of the load)");
        int hw = Sys.SchedVerify(3);
        int smashed = Sys.SchedVerify(4);
        if (errs == 0 && smashed == 0 && hw > 0 && hw < KsStackBytes * 3 / 4)
        {
            TestVerdict.Pass();
            Console.Write(" kstack (guarded 16KB kernel stacks; deepest use ");
            Console.Write(hw);
            Console.WriteLine(" bytes; canaries intact)");
        }
        else
        {
            TestVerdict.Fail();
            Console.Write(" kstack: deepest use=");
            Console.Write(hw);
            Console.Write(" of 16384, smashed canaries=");
            Console.Write(smashed);
            Console.Write(", file errors=");
            Console.WriteLine(errs);
        }
        Heap.Free(buf);
    }

    // ---- test ustack ----
    private static void RunUStackTest()
    {
        // Boundary test: a process that overflows its own (1 MiB) stack
        // window (AddressSpace.UserStackSize) must page-fault into
        // unmapped memory and be killed cleanly - never corrupt another
        // process's memory (each pid has its own CR3, so there is
        // nothing else mapped at that address in THIS process's page
        // tables) and never take the kernel down with it (that's the
        // ring-3 fault fix from the isr.asm audit).
        //
        // Each round proves the whole chain, not just "the child ended":
        //   stack overflow -> user fault : WaitStatus() == 139 (128+SIGSEGV,
        //                                  set only by OnUserFault/#GP path)
        //   -> process killed            : Wait(pid) == pid (reaped, gone)
        //   -> kernel alive              : we are still running, and the
        //                                  kernel checkers are clean:
        //                                  MemVerify, WaitQCheck,
        //                                  SchedVerify(0), FdInfo(FD_VERIFY)
        //   -> another process runs      : HELLO.ELF execs (usually into the
        //                                  same pid slot/stack window just
        //                                  freed), runs, exits with status 0.
        // Repeated so a leak or a stale-slot bug shows up as a MemFree drift.
        int step = 0;
        int bad = 0;
        int reused = 0;
        int schedBefore = Sys.SchedVerify(1);
        int fdBefore = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL);
        int freeBefore = Sys.MemFree();
        int round = 0;
        while (round < 3 && step == 0)
        {
            int pid = SpawnTestChild(SEL_STACK_OVERFLOW, -1);
            if (pid < 0)
            {
                step = 1;
                bad = pid;
                break;
            }
            int waited = Sys.Wait(pid);
            int status = Sys.WaitStatus();
            if (waited != pid)
            {
                step = 2;
                bad = waited;
            }
            else if (status != 139)
            {
                step = 3;
                bad = status;
            }
            if (step == 0)
            {
                bad = Sys.MemVerify();
                if (bad != 0)
                    step = 4;
            }
            if (step == 0)
            {
                bad = Sys.WaitQCheck();
                if (bad != 0)
                    step = 5;
            }
            if (step == 0)
            {
                bad = Sys.SchedVerify(0);
                if (bad != 0)
                    step = 6;
            }
            if (step == 0)
            {
                bad = Sys.FdInfo(0, Sys.FD_VERIFY);
                if (bad != 0)
                    step = 7;
            }
            int h = -1;
            int hStatus = -1;
            if (step == 0)
            {
                h = Sys.Exec("BIN/HELLO.ELF");
                if (h < 0)
                {
                    step = 8;
                    bad = h;
                }
            }
            if (step == 0)
            {
                int hw = Sys.Wait(h);
                hStatus = Sys.WaitStatus();
                if (hw != h)
                {
                    step = 9;
                    bad = hw;
                }
                else if (hStatus != 0)
                {
                    step = 10;
                    bad = hStatus;
                }
            }
            if (step == 0)
            {
                if (h == pid)
                    reused = reused + 1;
                Console.Write("  P round ");
                Console.Write(round + 1);
                Console.Write(": overflow pid=");
                Console.Write(pid);
                Console.Write(" status=");
                Console.Write(status);
                Console.Write(" (SIGSEGV), kernel checks clean, next pid=");
                Console.Write(h);
                Console.Write(" status=");
                Console.WriteLine(hStatus);
            }
            round = round + 1;
        }
        if (step == 0)
        {
            bad = Sys.SchedVerify(1) - schedBefore;
            if (bad != 0)
                step = 11;
        }
        if (step == 0)
        {
            bad = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL) - fdBefore;
            if (bad != 0)
                step = 12;
        }
        if (step == 0)
        {
            bad = freeBefore - Sys.MemFree();
            if (bad < -4 || bad > 4)
                step = 13;
        }
        if (step == 0)
        {
            Console.Write(" ustack: 3x overflow -> SIGSEGV kill -> kernel ok -> next process ran (slot reused ");
            Console.Write(reused);
            Console.WriteLine("/3)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" ustack: step=");
            Console.Write(step);
            Console.Write(" v=");
            Console.WriteLine(bad);
            TestVerdict.Fail();
        }
    }

    // ---- test vma ----
    // The kernel's VMA invariant checker (Memory/VmaVerify.cs) runs after
    // every mmap / munmap / mprotect / fork / exec / exit / COW fault. This
    // drives each of those and after each one requires:
    //   - the kernel ran the checker for that op (its per-op counter grew),
    //   - a full on-demand check of every process is clean (VMA_VERIFY 0),
    //   - our own rows, read back through SYS_VMA_INFO, are packed, sorted
    //     and non-overlapping (independent of the kernel's own verdict).
    // Plus: the checker self-test (it must flag 7 broken tables), a
    // first-fit hole reuse that only stays sorted because the kernel
    // re-sorts, 400 random mmap/munmap/mprotect/write steps, and no
    // violation anywhere since the test started.
    private static int vmStep;
    private static int vmBad;
    private static int vmSeed;

    private static void VmFail(int step, int v)
    {
        if (vmStep == 0)
        {
            vmStep = step;
            vmBad = v;
        }
    }

    private static int VmRand(int bound)
    {
        vmSeed = vmSeed * 1103515245 + 12345;
        return ((vmSeed >> 16) & 0x7FFF) % bound;
    }

    // Own rows as the kernel stores them: packed, ascending, disjoint.
    // Returns the row count, or -1 if the table breaks any of that.
    private static int VmUserRows()
    {
        int n = Sys.VmaInfo(Sys.VMA_ROWS);
        int prevEnd = -1;
        int i = 0;
        while (i < n)
        {
            int s = Sys.VmaInfo(Sys.VMA_ROW_START + i);
            int e = Sys.VmaInfo(Sys.VMA_ROW_END + i);
            if (s < 0 || e <= s || s < prevEnd)
            {
                return -1;
            }
            prevEnd = e;
            i = i + 1;
        }
        if (n < 8 && Sys.VmaInfo(Sys.VMA_ROW_START + n) != -1)
        {
            return -1;
        }
        return n;
    }

    // After an op: the checker ran for it, everything is clean, rows sorted.
    private static void VmAfter(int step, int op, int before)
    {
        int after = Sys.VmaInfo(Sys.VMA_CHECKS + op);
        if (after <= before)
            VmFail(step, after - before);
        int v = Sys.VmaInfo(Sys.VMA_VERIFY);
        if (v != 0)
            VmFail(step + 1, v);
        if (VmUserRows() < 0)
            VmFail(step + 2, Sys.VmaInfo(Sys.VMA_ROWS));
    }

    private static int VmCount(int op)
    {
        return Sys.VmaInfo(Sys.VMA_CHECKS + op);
    }

    // ---- test terminal ----
    // The kernel prints its whole Terminal API (decimal/hex/format strings/
    // char[]/bool/colour/cursor) in yellow and checks each case by reading the
    // VGA cells back (Drivers/TerminalSelfTest.cs); this side just reports.
    private static void RunTerminalTest()
    {
        // everything printed so far is on screen first: the kernel test then
        // draws from fb.elf's cursor on
        int left;
        int top;
        Console.GetCursorPosition(out left, out top);
        int fails = Sys.TermTest();
        if (fails == 0)
        {
            TestVerdict.Pass();
            return;
        }
        Console.Write(" terminal: failing cases=");
        Console.WriteLine(fails);
        TestVerdict.Fail();
    }

    private static void RunVmaTest()
    {
        vmStep = 0;
        vmBad = 0;
        vmSeed = 0x564D41;
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        int totalBefore = Sys.VmaInfo(Sys.VMA_TOTAL);
        // warm-up: the first exec after boot makes things that stay (the ELF
        // staging frames, the servers' caches - see `test proc`): not counted
        int warm = Sys.Exec("BIN/HELLO.ELF");
        if (warm > 0)
            Sys.Wait(warm);
        int freeBefore = Sys.MemFree();
        int rowsBase = VmUserRows();       // the signal row (1) - nothing else yet

        // 0: the checker itself must catch every broken table it is fed.
        int st = Sys.VmaInfo(Sys.VMA_SELFTEST);
        if (st != 0)
            VmFail(10, st);
        if (rowsBase < 0)
        {
            Console.Write("vma: VMA_ROWS = ");
            Console.Write(Sys.VmaInfo(Sys.VMA_ROWS));
            Console.Write(" errno ");
            Console.Write(Sys.Errno());
            Console.Write(" row0 ");
            Console.Write(Sys.VmaInfo(Sys.VMA_ROW_START));
            Console.Write(" pid ");
            Console.Write(Sys.GetPid());
            Console.WriteLine();
            VmFail(12, rowsBase);
        }
        if (vmStep == 0)
            Console.WriteLine("  P checker self-test: 8 broken tables flagged, good table clean");

        // 1: mmap x3
        int c = VmCount(Sys.VMA_OP_MMAP);
        int a = Sys.MmapLow(3 * f, rw, Sys.MAP_ANONYMOUS);
        int b = Sys.MmapLow(2 * f, Sys.PROT_READ, Sys.MAP_ANONYMOUS);
        int d = Sys.MmapLow(4 * f, rw, Sys.MAP_ANONYMOUS);
        if (a < 0 || b < 0 || d < 0)
            VmFail(20, a);
        VmAfter(21, Sys.VMA_OP_MMAP, c + 2);
        if (VmUserRows() != rowsBase + 3)
            VmFail(24, VmUserRows());

        // 2: COW fault: first write to each page of a
        c = VmCount(Sys.VMA_OP_COWFAULT);
        PokeByte(a, 1);
        PokeByte(a + f, 2);
        PokeByte(a + 2 * f, 3);
        VmAfter(30, Sys.VMA_OP_COWFAULT, c + 2);

        // 3: munmap the middle page of d -> split into two rows
        c = VmCount(Sys.VMA_OP_MUNMAP);
        if (Sys.Munmap(d + f, f) != 0)
            VmFail(40, 0);
        VmAfter(41, Sys.VMA_OP_MUNMAP, c);
        if (VmUserRows() != rowsBase + 4)
            VmFail(44, VmUserRows());

        // 4: free b, then a 1-page mmap first-fits into b's hole: it lands
        // in a HIGH slot at a LOW address - sorted only because the kernel
        // re-sorts after every change.
        Sys.Munmap(b, 2 * f);
        c = VmCount(Sys.VMA_OP_MMAP);
        int h = Sys.MmapLow(f, rw, Sys.MAP_ANONYMOUS);
        if (h != b)
            VmFail(50, h);
        VmAfter(51, Sys.VMA_OP_MMAP, c);
        if (vmStep == 0)
            Console.WriteLine("  P mmap/COW/munmap split/hole reuse: rows packed, sorted, disjoint");

        // 5: mprotect the middle page of a (read-only) -> 3 rows, then back
        int rowsBefore = VmUserRows();
        c = VmCount(Sys.VMA_OP_MPROTECT);
        if (Sys.Protect(a + f, Sys.PROT_READ) != 0)
            VmFail(60, 0);
        VmAfter(61, Sys.VMA_OP_MPROTECT, c);
        // a = [rw][R][rw]: the middle page is its own row; the right piece
        // may have merged with the rw row that touches it (h, step 4)
        if (VmUserRows() < rowsBefore + 1 || MsRowAt(a + f, 0) != a + f || MsRowAt(a + f, 1) != a + 2 * f
            || MsRowAt(a + f, 2) != Sys.PROT_READ || MsRowAt(a, 1) != a + f || MsRowAt(a, 2) != rw
            || MsRowAt(a + 2 * f, 2) != rw)
            VmFail(64, VmUserRows());
        c = VmCount(Sys.VMA_OP_MPROTECT);
        if (Sys.Protect(a + f, rw) != 0)
            VmFail(65, 0);
        VmAfter(66, Sys.VMA_OP_MPROTECT, c);
        if (PeekByte(a + f) != 2)
            VmFail(69, PeekByte(a + f));
        if (vmStep == 0)
            Console.WriteLine("  P mprotect split + restore: prot rows sorted, data kept");

        // 5b: regression - a PROT_READ mapping shares the system-wide zero
        // frame with no Cow bit; mprotect(PROT_WRITE) used to make THAT
        // frame writable (the checker caught it). Now it gets a private
        // copy: the write stays here, a fresh mapping still reads 0.
        Sys.Munmap(h, f);                  // rows: 8 per process, 2 needed here
        int ro = Sys.MmapLow(f, Sys.PROT_READ, Sys.MAP_ANONYMOUS);
        if (ro < 0)
            VmFail(67, ro);
        else
        {
            if (Sys.Protect(ro, rw) != 0)
                VmFail(68, 0);
            PokeByte(ro + 5, 0x5A);
            int fresh = Sys.MmapLow(f, Sys.PROT_READ, Sys.MAP_ANONYMOUS);
            if (fresh < 0)
                VmFail(170, fresh);
            else
            {
                if (PeekByte(fresh + 5) != 0)
                    VmFail(171, PeekByte(fresh + 5));
                Sys.Munmap(fresh, f);
            }
            if (PeekByte(ro + 5) != 0x5A)
                VmFail(172, PeekByte(ro + 5));
            int v5 = Sys.VmaInfo(Sys.VMA_VERIFY);
            if (v5 != 0)
                VmFail(173, v5);
            Sys.Munmap(ro, f);
        }
        if (vmStep == 0)
            Console.WriteLine("  P mmap(PROT_READ) + mprotect(RW) + write: private copy, zero frame intact");

        // 6: fork: child COW-writes, maps, unmaps, exits; parent COW-writes.
        int cf = VmCount(Sys.VMA_OP_FORK);
        int ce = VmCount(Sys.VMA_OP_EXIT);
        int cc = VmCount(Sys.VMA_OP_COWFAULT);
        int child = Sys.Fork();
        if (child == 0)
        {
            PokeByte(a, 7);
            int m = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
            if (m > 0)
            {
                PokeByte(m, 1);
                Sys.Munmap(m, f);
            }
            Sys.Exit();
        }
        if (child < 0)
            VmFail(70, child);
        PokeByte(a + 2 * f, 9);            // parent's own COW break
        int w = Sys.Wait(child);
        if (w != child)
            VmFail(71, w);
        if (VmCount(Sys.VMA_OP_FORK) < cf + 2)   // parent + child
            VmFail(72, VmCount(Sys.VMA_OP_FORK) - cf);
        if (VmCount(Sys.VMA_OP_EXIT) < ce + 2)   // before + after teardown
            VmFail(73, VmCount(Sys.VMA_OP_EXIT) - ce);
        if (VmCount(Sys.VMA_OP_COWFAULT) < cc + 2)
            VmFail(74, VmCount(Sys.VMA_OP_COWFAULT) - cc);
        VmAfter(75, Sys.VMA_OP_FORK, cf);
        if (PeekByte(a) != 1)                   // child's write stayed private
            VmFail(78, PeekByte(a));
        if (vmStep == 0)
            Console.WriteLine("  P fork + child COW/mmap/munmap/exit + parent COW: checked, isolated");

        // 7: exec, both kinds, and their exits. (a) Exec spawns a new
        // process from an ELF; (b) a forked child - which inherited our
        // mappings - calls Execve, which drops them and REPLACES its image.
        c = VmCount(Sys.VMA_OP_EXEC);
        ce = VmCount(Sys.VMA_OP_EXIT);
        int hp = Sys.Exec("BIN/HELLO.ELF");
        if (hp < 0)
            VmFail(80, hp);
        else
            Sys.Wait(hp);
        VmAfter(81, Sys.VMA_OP_EXEC, c);
        if (VmCount(Sys.VMA_OP_EXIT) < ce + 2)
            VmFail(84, VmCount(Sys.VMA_OP_EXIT) - ce);

        // "BIN/HELLO.ELF" as a C string + argv { path, 0 }
        nint path = Heap.Alloc(16);
        nint argv = Heap.Alloc(16);
        if (path == 0 || argv == 0)
            VmFail(85, 0);
        else
        {
            PokeByte(path + 0, 66); PokeByte(path + 1, 73); PokeByte(path + 2, 78);
            PokeByte(path + 3, 47); PokeByte(path + 4, 72); PokeByte(path + 5, 69);
            PokeByte(path + 6, 76); PokeByte(path + 7, 76); PokeByte(path + 8, 79);
            PokeByte(path + 9, 46); PokeByte(path + 10, 69); PokeByte(path + 11, 76);
            PokeByte(path + 12, 70); PokeByte(path + 13, 0);
            PokePtr(argv, path);
            PokePtr(argv + 8, 0);
            c = VmCount(Sys.VMA_OP_EXEC);
            int ex = Sys.Fork();
            if (ex == 0)
            {
                Sys.Execve(path, argv);
                Sys.Exit();                    // only if execve failed
            }
            if (ex < 0)
                VmFail(86, ex);
            else if (Sys.Wait(ex) != ex)
                VmFail(87, ex);
            VmAfter(88, Sys.VMA_OP_EXEC, c);
        }
        if (path != 0)
            Heap.Free(path);
        if (argv != 0)
            Heap.Free(argv);
        if (vmStep == 0)
            Console.WriteLine("  P exec (spawn) + execve (in place, after fork) + exits: checked");

        // 8: random churn over our own window
        int ops = 0;
        int iter = 0;
        while (iter < 400 && vmStep == 0)
        {
            int k = VmRand(4);
            int n = VmUserRows();
            if (n < 0)
            {
                VmFail(90, iter);
                break;
            }
            if (k == 0)
            {
                int pr = rw;
                if (VmRand(2) == 0)
                    pr = Sys.PROT_READ;
                if (Sys.MmapLow((1 + VmRand(4)) * f, pr, Sys.MAP_ANONYMOUS) > 0)
                    ops = ops + 1;
            }
            else if (n > 1)
            {
                int r = 1 + VmRand(n - 1);          // never row 0 (signal)
                int s = Sys.VmaInfo(Sys.VMA_ROW_START + r);
                int e = Sys.VmaInfo(Sys.VMA_ROW_END + r);
                int pages = (e - s) / f;
                int pg = s + VmRand(pages) * f;
                if (k == 1)
                {
                    if (Sys.Munmap(pg, (1 + VmRand(2)) * f) == 0)
                        ops = ops + 1;
                }
                else if (k == 2)
                {
                    int pr2 = rw;
                    if (VmRand(2) == 0)
                        pr2 = Sys.PROT_READ;
                    if (Sys.Protect(pg, pr2) == 0)
                        ops = ops + 1;
                }
                else if ((Sys.VmaInfo(Sys.VMA_ROW_PROT + r) & Sys.PROT_WRITE) != 0)
                {
                    PokeByte(pg + VmRand(f), iter);
                    ops = ops + 1;
                }
            }
            if ((iter % 20) == 0)
            {
                int v = Sys.VmaInfo(Sys.VMA_VERIFY);
                if (v != 0)
                    VmFail(91, v);
            }
            iter = iter + 1;
        }
        if (vmStep == 0)
        {
            Console.Write("  P random churn: 400 steps, ");
            Console.Write(ops);
            Console.WriteLine(" ops applied, rows sorted + disjoint throughout");
        }

        // 9: drop everything; back to just the signal row, no leak, no
        // violation reported anywhere since the start.
        int guard = 0;
        while (VmUserRows() > rowsBase && guard < 1024)     // up to VMA_LIMIT rows (they grow on demand)
        {
            int s2 = Sys.VmaInfo(Sys.VMA_ROW_START + 1);
            int e2 = Sys.VmaInfo(Sys.VMA_ROW_END + 1);
            Sys.Munmap(s2, e2 - s2);
            guard = guard + 1;
        }
        if (VmUserRows() != rowsBase)
            VmFail(100, VmUserRows());
        int total = Sys.VmaInfo(Sys.VMA_TOTAL) - totalBefore;
        if (total != 0)
            VmFail(101, total);
        int delta = freeBefore - Sys.MemFree();
        // page-table pages of the 16MB window (at most 8) may stay allocated
        if (delta < -2 || delta > 10)
            VmFail(102, delta);

        if (vmStep == 0)
        {
            Console.Write(" vma (checks: mmap ");
            Console.Write(VmCount(Sys.VMA_OP_MMAP));
            Console.Write(" munmap ");
            Console.Write(VmCount(Sys.VMA_OP_MUNMAP));
            Console.Write(" mprotect ");
            Console.Write(VmCount(Sys.VMA_OP_MPROTECT));
            Console.Write(" fork ");
            Console.Write(VmCount(Sys.VMA_OP_FORK));
            Console.Write(" exec ");
            Console.Write(VmCount(Sys.VMA_OP_EXEC));
            Console.Write(" exit ");
            Console.Write(VmCount(Sys.VMA_OP_EXIT));
            Console.Write(" cow ");
            Console.Write(VmCount(Sys.VMA_OP_COWFAULT));
            Console.WriteLine("; 0 violations)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" vma: step=");
            Console.Write(vmStep);
            Console.Write(" v=");
            Console.Write(vmBad);
            Console.WriteLine();
            TestVerdict.Fail();
        }
    }

    // ---- test mmapstress ----
    // A) 30 rounds of: map 1 page, map 2 pages, map 10 pages -> fill with
    //    a per-round pattern -> unmap the middle 4 pages of the 10 -> remap
    //    4 pages (must land exactly in that hole and read ZERO - no stale
    //    data) -> protect a page read-only and back -> fork: the child sees
    //    every parent byte, overwrites them all (COW), maps/unmaps its own,
    //    exits -> parent's data unchanged -> one munmap across all rows.
    //    "must not be accessible" is proven by a forked probe child that
    //    touches the address and must die with status 139 (SIGSEGV).
    // B) boundaries: lengths 4095/4096/4097 (+8191/8192/8193) round up to
    //    whole pages, the byte right after the last page faults, munmap
    //    rounds the same way, misaligned/zero/negative arguments are
    //    refused, a protect at +4095 hits page 0 and at +4096 page 1.
    // After every stage the kernel VMA checker must be clean; at the end
    // no violations, no rows left, no frames leaked across rounds.
    private static int msStep;
    private static int msBad;

    private static void MsFail(int step, int v)
    {
        if (msStep == 0)
        {
            msStep = step;
            msBad = v;
        }
    }

    // Byte value written at page `pg` of region `region` in round `round`.
    private static int MsTag(int round, int region, int pg)
    {
        return (round * 31 + region * 7 + pg * 3 + 1) & 255;
    }

    // Fill (check=0) or verify (check=1) first, middle and last byte of
    // `pages` pages at `a`; returns the number of mismatches.
    private static int MsFill(int a, int pages, int round, int region, int firstPg, int check)
    {
        int bad = 0;
        int i = 0;
        while (i < pages)
        {
            int t = MsTag(round, region, firstPg + i);
            int p = a + i * 4096;
            if (check == 0)
            {
                PokeByte(p, t);
                PokeByte(p + 2049, t ^ 0x55);
                PokeByte(p + 4095, t ^ 0xAA);
            }
            else if (PeekByte(p) != t || PeekByte(p + 2049) != (t ^ 0x55) || PeekByte(p + 4095) != (t ^ 0xAA))
                bad = bad + 1;
            i = i + 1;
        }
        return bad;
    }

    // Zero check of the same three bytes per page.
    private static int MsZero(int a, int pages)
    {
        int bad = 0;
        int i = 0;
        while (i < pages)
        {
            int p = a + i * 4096;
            if (PeekByte(p) != 0 || PeekByte(p + 2049) != 0 || PeekByte(p + 4095) != 0)
                bad = bad + 1;
            i = i + 1;
        }
        return bad;
    }

    // Touch addr in a forked child. 0 = the access worked, 139 = SIGSEGV.
    private static int MsProbe(nint addr, int write)
    {
        int pid = Sys.Fork();
        if (pid == 0)
        {
            if (write != 0)
                PokeByte(addr, 0x77);
            else if (PeekByte(addr) == 999)
                PokeByte(16, 1);
            Sys.Exit();
        }
        if (pid < 0)
            return -1;
        if (Sys.Wait(pid) != pid)
            return -2;
        return Sys.WaitStatus();
    }

    // the row CONTAINING addr: which 0 start, 1 end, 2 prot; -1 none. Rows
    // with equal protection that touch are merged (as on Linux), so a row
    // need not start where the mmap or mprotect that made it did.
    private static int MsRowAt(int addr, int which)
    {
        int n = Sys.VmaInfo(Sys.VMA_ROWS);
        int i = 0;
        while (i < n)
        {
            int s = Sys.VmaInfo(Sys.VMA_ROW_START + i);
            int e = Sys.VmaInfo(Sys.VMA_ROW_END + i);
            if (addr >= s && addr < e)
            {
                if (which == 0)
                    return s;
                if (which == 1)
                    return e;
                return Sys.VmaInfo(Sys.VMA_ROW_PROT + i);
            }
            i = i + 1;
        }
        return -1;
    }

    private static void MsClean(int step)
    {
        int v = Sys.VmaInfo(Sys.VMA_VERIFY);
        if (v != 0)
            MsFail(step, v);
    }

    private static void RunMmapStressTest()
    {
        msStep = 0;
        msBad = 0;
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        int totalBefore = Sys.VmaInfo(Sys.VMA_TOTAL);
        int rowsBase = Sys.VmaInfo(Sys.VMA_ROWS);
        int freeAfterFirst = 0;
        int faults = 0;

        // ---------------- A) scenario rounds ----------------
        int round = 0;
        while (round < 30 && msStep == 0)
        {
            int s = 1000 + round * 100;           // step base, shows the round

            // map 1 / 2 / 10 pages: aligned, disjoint, zero-filled
            int p1 = Sys.MmapLow(f, rw, Sys.MAP_ANONYMOUS);
            int p2 = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
            int p10 = Sys.MmapLow(10 * f, rw, Sys.MAP_ANONYMOUS);
            if (p1 < 0 || p2 < 0 || p10 < 0)
            {
                MsFail(s + 1, p1);
                break;
            }
            if ((p1 & 4095) != 0 || (p2 & 4095) != 0 || (p10 & 4095) != 0)
                MsFail(s + 2, p1);
            if (p1 + f > p2 || p2 + 2 * f > p10)
                MsFail(s + 3, p2 - p1);
            if (MsZero(p1, 1) + MsZero(p2, 2) + MsZero(p10, 10) != 0)
                MsFail(s + 4, 0);
            MsClean(s + 5);

            // write + verify
            MsFill(p1, 1, round, 1, 0, 0);
            MsFill(p2, 2, round, 2, 0, 0);
            MsFill(p10, 10, round, 3, 0, 0);
            int bad = MsFill(p1, 1, round, 1, 0, 1) + MsFill(p2, 2, round, 2, 0, 1) + MsFill(p10, 10, round, 3, 0, 1);
            if (bad != 0)
                MsFail(s + 10, bad);

            // unmap the middle 4 pages of the 10: neighbours keep their data
            if (Sys.Munmap(p10 + 3 * f, 4 * f) != 0)
                MsFail(s + 20, 0);
            if (MsFill(p10, 3, round, 3, 0, 1) + MsFill(p10 + 7 * f, 3, round, 3, 7, 1) != 0)
                MsFail(s + 21, 0);
            if (MsRowAt(p10, 1) != p10 + 3 * f || MsRowAt(p10 + 7 * f, 1) != p10 + 10 * f)
                MsFail(s + 22, MsRowAt(p10, 1));
            MsClean(s + 23);
            if (round < 2)
            {
                int st = MsProbe(p10 + 3 * f, 0);
                if (st != 139)
                    MsFail(s + 24, st);
                st = MsProbe(p10 + 7 * f - 1, 1);
                if (st != 139)
                    MsFail(s + 25, st);
                faults = faults + 2;
            }

            // remap 4 pages: exactly into the hole, zero-filled (no stale data)
            int q = Sys.MmapLow(4 * f, rw, Sys.MAP_ANONYMOUS);
            if (q != p10 + 3 * f)
                MsFail(s + 30, q - p10);
            else
            {
                if (MsZero(q, 4) != 0)
                    MsFail(s + 31, MsZero(q, 4));
                MsFill(q, 4, round, 4, 0, 0);
            }
            MsClean(s + 32);

            // protect: page 0 of p2 read-only, still readable, then back
            if (Sys.Protect(p2, Sys.PROT_READ) != 0)
                MsFail(s + 40, 0);
            if (MsFill(p2, 2, round, 2, 0, 1) != 0)
                MsFail(s + 41, 0);
            if (MsRowAt(p2, 2) != Sys.PROT_READ || MsRowAt(p2 + f, 2) != rw)
                MsFail(s + 42, MsRowAt(p2, 2));
            MsClean(s + 43);
            if (round < 2)
            {
                int st2 = MsProbe(p2 + 100, 1);
                if (st2 != 139)
                    MsFail(s + 44, st2);
                st2 = MsProbe(p2 + f + 100, 1);   // page 1 still writable
                if (st2 != 0)
                    MsFail(s + 45, st2);
                faults = faults + 1;
            }
            if (Sys.Protect(p2, rw) != 0)
                MsFail(s + 46, 0);
            PokeByte(p2 + 7, 0x42);
            if (PeekByte(p2 + 7) != 0x42)
                MsFail(s + 47, PeekByte(p2 + 7));
            PokeByte(p2 + 7, 0);                  // back to the pattern's value
            MsClean(s + 48);

            // fork: child verifies, overwrites everything, maps its own, exits
            int child = Sys.Fork();
            if (child == 0)
            {
                int cbad = MsFill(p1, 1, round, 1, 0, 1) + MsFill(p2, 2, round, 2, 0, 1)
                    + MsFill(p10, 3, round, 3, 0, 1) + MsFill(q, 4, round, 4, 0, 1)
                    + MsFill(p10 + 7 * f, 3, round, 3, 7, 1);
                MsFill(p1, 1, round + 100, 1, 0, 0);
                MsFill(p2, 2, round + 100, 2, 0, 0);
                MsFill(p10, 10, round + 100, 3, 0, 0);
                cbad = cbad + MsFill(p10, 10, round + 100, 3, 0, 1);
                int own = Sys.MmapLow(3 * f, rw, Sys.MAP_ANONYMOUS);
                if (own < 0)
                    cbad = cbad + 1;
                else
                {
                    MsFill(own, 3, round, 9, 0, 0);
                    // trim its last page (all 8 rows are in use here, so an
                    // interior split would be refused with ENOMEM)
                    if (Sys.Munmap(own + 2 * f, f) != 0)
                        cbad = cbad + 1;
                    cbad = cbad + MsFill(own, 2, round, 9, 0, 1);
                }
                if (cbad != 0)
                    PokeByte(16, 1);              // report failure: die with 139
                Sys.Exit();                       // exit reclaims all of it
            }
            if (child < 0)
                MsFail(s + 50, child);
            else
            {
                if (Sys.Wait(child) != child)
                    MsFail(s + 51, child);
                int cs = Sys.WaitStatus();
                if (cs != 0)
                    MsFail(s + 52, cs);           // 139: child saw wrong data
            }
            // the child's writes stayed in the child
            bad = MsFill(p1, 1, round, 1, 0, 1) + MsFill(p2, 2, round, 2, 0, 1)
                + MsFill(p10, 3, round, 3, 0, 1) + MsFill(q, 4, round, 4, 0, 1)
                + MsFill(p10 + 7 * f, 3, round, 3, 7, 1);
            if (bad != 0)
                MsFail(s + 53, bad);
            MsClean(s + 54);

            // tear down: one munmap across the 3 rows of the old 10-page area
            Sys.Munmap(p1, f);
            Sys.Munmap(p2, 2 * f);
            if (Sys.Munmap(p10, 10 * f) != 0)
                MsFail(s + 60, 0);
            if (Sys.VmaInfo(Sys.VMA_ROWS) != rowsBase)
                MsFail(s + 61, Sys.VmaInfo(Sys.VMA_ROWS));
            MsClean(s + 62);

            // frames: steady after the first round (page tables stay)
            if (round == 0)
                freeAfterFirst = Sys.MemFree();
            else
            {
                int d = freeAfterFirst - Sys.MemFree();
                if (d < -2 || d > 2)
                    MsFail(s + 63, d);
            }
            round = round + 1;
        }
        if (msStep == 0)
        {
            Console.WriteLine("  P 30 rounds: map 1/2/10, write, unmap middle, remap (same hole, zeroed), protect, fork+COW+exit, unmap");
        }

        // ---------------- B) boundaries ----------------
        int b = 0;
        if (msStep == 0)
        {
            if (Sys.MmapLow(0, rw, Sys.MAP_ANONYMOUS) >= 0)
                MsFail(2001, 0);
            if (Sys.MmapLow(-4096, rw, Sys.MAP_ANONYMOUS) >= 0)
                MsFail(2002, 0);
            if (Sys.VmaInfo(Sys.VMA_ROWS) != rowsBase)
                MsFail(2003, 0);
        }
        int li = 0;
        while (li < 6 && msStep == 0)
        {
            int len = 4095 + li;                  // 4095, 4096, 4097
            if (li >= 3)
                len = 8191 + li - 3;              // 8191, 8192, 8193
            int pages = (len + 4095) / 4096;
            int s = 2100 + li * 10;
            int a = Sys.MmapLow(len, rw, Sys.MAP_ANONYMOUS);
            if (a < 0)
            {
                MsFail(s, a);
                break;
            }
            if (MsRowAt(a, 1) != a + pages * f)
                MsFail(s + 1, MsRowAt(a, 1) - a);
            PokeByte(a + len - 1, 0x11);          // last requested byte
            PokeByte(a + pages * f - 1, 0x22);    // last byte of the last page
            if (PeekByte(a + len - 1) != 0x11 && len != pages * f)
                MsFail(s + 2, 0);
            if (PeekByte(a + pages * f - 1) != 0x22)
                MsFail(s + 3, 0);
            if (li < 3)
            {
                int st = MsProbe(a + pages * f, 1);   // first byte after it
                if (st != 139)
                    MsFail(s + 4, st);
                faults = faults + 1;
            }
            MsClean(s + 5);
            if (Sys.Munmap(a, len) != 0)          // same rounding on the way out
                MsFail(s + 6, 0);
            if (Sys.VmaInfo(Sys.VMA_ROWS) != rowsBase)
                MsFail(s + 7, Sys.VmaInfo(Sys.VMA_ROWS));
            li = li + 1;
        }
        if (msStep == 0)
            Console.WriteLine("  P mmap 4095/4096/4097 -> 1/1/2 pages (8191/8192/8193 -> 2/2/3), next byte faults, munmap(len) rounds alike");

        if (msStep == 0)
        {
            // munmap rounding inside a 3-page mapping, bad arguments
            b = Sys.MmapLow(3 * f, rw, Sys.MAP_ANONYMOUS);
            if (b < 0)
                MsFail(2200, b);
            else
            {
                if (Sys.Munmap(b + 1, f) >= 0)    // misaligned
                    MsFail(2201, 0);
                if (Sys.Munmap(b, 0) >= 0)        // zero length
                    MsFail(2202, 0);
                if (Sys.Munmap(b, -1) >= 0)       // negative length
                    MsFail(2203, 0);
                if (MsRowAt(b, 1) != b + 3 * f)     // untouched by the refusals
                    MsFail(2204, MsRowAt(b, 1) - b);
                if (Sys.Munmap(b, 4097) != 0)     // -> pages 0 and 1
                    MsFail(2205, 0);
                if (MsRowAt(b + 2 * f, 1) != b + 3 * f || MsRowAt(b, 1) != -1)
                    MsFail(2206, MsRowAt(b + 2 * f, 1));
                if (Sys.Munmap(b + 2 * f, 1) != 0) // 1 byte -> the whole page
                    MsFail(2207, 0);
                if (Sys.VmaInfo(Sys.VMA_ROWS) != rowsBase)
                    MsFail(2208, Sys.VmaInfo(Sys.VMA_ROWS));
                MsClean(2209);
            }
        }
        if (msStep == 0)
            Console.WriteLine("  P munmap: misaligned/0/-1 refused, 4097 -> 2 pages, 1 -> 1 page");

        if (msStep == 0)
        {
            // protect at +4095 hits page 0, at +4096 page 1
            b = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
            if (b < 0)
                MsFail(2300, b);
            else
            {
                if (Sys.Protect(b + 4095, Sys.PROT_READ) != 0)
                    MsFail(2301, 0);
                if (MsRowAt(b, 2) != Sys.PROT_READ || MsRowAt(b, 1) != b + f || MsRowAt(b + f, 2) != rw)
                    MsFail(2302, MsRowAt(b, 2));
                PokeByte(b + 4096, 0x33);         // page 1 still writable
                int st = MsProbe(b + 4095, 1);    // page 0 is not
                if (st != 139)
                    MsFail(2303, st);
                faults = faults + 1;
                if (Sys.Protect(b + 4096, Sys.PROT_READ) != 0)
                    MsFail(2304, 0);
                // both pages read-only now: one merged row
                if (MsRowAt(b + f, 2) != Sys.PROT_READ || MsRowAt(b, 1) != b + 2 * f)
                    MsFail(2305, MsRowAt(b + f, 2));
                if (PeekByte(b + 4096) != 0x33)
                    MsFail(2306, PeekByte(b + 4096));
                MsClean(2307);
                Sys.Munmap(b, 2 * f);
                if (Sys.VmaInfo(Sys.VMA_ROWS) != rowsBase)
                    MsFail(2308, Sys.VmaInfo(Sys.VMA_ROWS));
            }
        }
        if (msStep == 0)
            Console.WriteLine("  P protect at +4095 -> page 0 only, at +4096 -> page 1");

        int total = Sys.VmaInfo(Sys.VMA_TOTAL) - totalBefore;
        if (msStep == 0 && total != 0)
            MsFail(2400, total);

        if (msStep == 0)
        {
            Console.Write(" mmapstress (30 rounds + boundaries; ");
            Console.Write(faults);
            Console.WriteLine(" expected SIGSEGV probes; VMA checker: 0 violations; frames steady)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" mmapstress: step=");
            Console.Write(msStep);
            Console.Write(" v=");
            Console.Write(msBad);
            Console.WriteLine();
            TestVerdict.Fail();
        }
    }

    // ---- test sbrkstress ----
    // A) 20 rounds: grow / grow / grow (non-page sizes) -> write -> fork ->
    //    child: sees the data, grows its own break, writes, COW-overwrites
    //    the parent's bytes, shrinks, exits; parent (at the same time):
    //    grows its own break over the same addresses, writes -> child exits
    //    -> parent continues: its bytes untouched by the child, grow again,
    //    then shrink all the way back. Pages above the break must fault
    //    (probe child, status 139) and a regrown page must read zero.
    // B) edges: below the heap base (negative), INT_MIN, long.MinValue ->
    //    EINVAL; long.MaxValue (b + delta would wrap), the whole limit on
    //    top of what is used, twice the limit -> ENOMEM - all -1 with the
    //    break unchanged; growing exactly to the 8 GiB limit works (the heap
    //    in the high window),
    //    one byte more is ENOMEM.
    // No Heap.Alloc in here: the user allocator grows the same break, and
    // this test owns everything above it until it shrinks back.
    private const long SbHeapBase = M12.Abi.MemoryLayout.USER_HEAP_BASE;     // AddressSpace.HeapBase (the high window)
    private const long SbHeapMax = M12.Abi.MemoryLayout.USER_HEAP_MAX_SIZE;  // AddressSpace.HeapMaxSize (8 GiB; 384 MiB before)
    private static int sbStep;
    private static long sbBad;

    private static void SbFail(int step, long v)
    {
        if (sbStep == 0)
        {
            sbStep = step;
            sbBad = v;
        }
    }

    // Fill (check=0) or verify (check=1) every 509th byte of [a, a+len) and
    // its last byte with a seed-dependent pattern; returns mismatches.
    private static int SbFill(nint a, int len, int seed, int check)
    {
        int bad = 0;
        int off = 0;
        while (off <= len)
        {
            int o = off;
            if (o == len)
                o = len - 1;                      // last byte
            int v = (seed * 13 + o * 7 + 1) & 255;
            if (check == 0)
                PokeByte(a + o, v);
            else if (PeekByte(a + o) != v)
                bad = bad + 1;
            if (off == len)
                break;
            off = off + 509;
            if (off > len)
                off = len;
        }
        return bad;
    }

    // [a, a + keep) all `v`, [a + keep, a + len) all zero: the mismatches.
    private static int SbTail(nint a, int keep, int len, int v)
    {
        int bad = 0;
        int i = 0;
        while (i < len)
        {
            if (PeekByte(a + i) != (i < keep ? v : 0))
                bad = bad + 1;
            i = i + 1;
        }
        return bad;
    }

    private static void SbSet(nint a, int len, int v)
    {
        int i = 0;
        while (i < len)
        {
            PokeByte(a + i, v);
            i = i + 1;
        }
    }

    // C) the last kept page of a shrink to mid-page: its bytes past the new
    // break read zero after a regrow - whatever the page is. P = one whole
    // heap page, filled; each case shrinks to P + f - cut and grows back.
    //   C1 the page is this process's alone
    //   C2 COW-shared after fork, the child shrinks (its copy split first)
    //   C3 COW-shared, the parent shrinks while the child still holds it:
    //      the child's copy keeps every byte
    //   C4 as C3, but the copy's frame cannot be had (PI_SMP 153: the
    //      caller's next allocation fails) - ENOMEM, the break and every
    //      byte unchanged; the same shrink then succeeds
    //   C5 the page read-only (Sys.Protect): zeroed all the same
    //   C6 read-only and shared with a child that holds it: a private copy
    private static void RunSbrkTailTests(int f)
    {
        int cut = 1000;
        wpTmp0();                       // its buffer (Heap.Alloc) before the break is taken: the pipes below
        nint b = Sys.Sbrk(0);
        nint p = (b + f - 1) & -f;
        nint top = p + f;
        if (Sys.Sbrk(top - b) != b)
        {
            SbFail(3000, Sys.Errno());
            return;
        }

        // C1
        SbSet(p, f, 0xAB);
        if (Sys.Sbrk(0 - cut) != top || Sys.Sbrk(cut) != top - cut)
            SbFail(3001, Sys.Errno());
        else if (SbTail(p, f - cut, f, 0xAB) != 0)
            SbFail(3002, SbTail(p, f - cut, f, 0xAB));

        // C2
        SbSet(p, f, 0xCD);
        int c = Sys.Fork();
        if (c == 0)
        {
            int cf = 0;
            if (Sys.Sbrk(0 - cut) != top || Sys.Sbrk(cut) != top - cut)
                cf = 1;
            else if (SbTail(p, f - cut, f, 0xCD) != 0)
                cf = 2;
            if (cf != 0)
                PokeByte(16 * cf, 1);             // dies 139, fault addr = check
            Sys.Exit();
        }
        if (c < 0)
            SbFail(3010, c);
        else
        {
            Sys.Wait(c);
            if (Sys.WaitStatus() != 0)
                SbFail(3011, Sys.WaitStatus());
            if (SbTail(p, f, f, 0xCD) != 0)       // the parent's page: untouched
                SbFail(3012, SbTail(p, f, f, 0xCD));
        }

        // C3 + C4: the child holds the page until told to check it
        SbSet(p, f, 0x5E);
        if (Sys.Pipe(wpTmp0()) == 0)
        {
            int go0 = PeekLE32(wpTmp0());
            int go1 = PeekLE32(wpTmp0() + 4);
            Sys.Pipe(wpTmp0());
            int rep0 = PeekLE32(wpTmp0());
            int rep1 = PeekLE32(wpTmp0() + 4);
            c = Sys.Fork();
            if (c == 0)
            {
                Sys.Close(go1);
                Sys.Close(rep0);
                WpReadInt(go0);
                WpWriteInt(rep1, SbTail(p, f, f, 0x5E));
                Sys.Exit();
            }
            Sys.Close(go0);
            Sys.Close(rep1);
            if (c < 0)
                SbFail(3020, c);
            else
            {
                // C4: no frame for the split
                Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 153, 1);
                nint r = Sys.Sbrk(0 - cut);
                int e = Sys.Errno();
                Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 153, 0);
                if (r != -1 || e != 12)
                    SbFail(3021, r == -1 ? e : r);
                if (Sys.Sbrk(0) != top)
                    SbFail(3022, Sys.Sbrk(0) - top);
                if (SbTail(p, f, f, 0x5E) != 0)
                    SbFail(3023, SbTail(p, f, f, 0x5E));
                // C3: now it can split
                nint s1 = Sys.Sbrk(0 - cut);
                nint s2 = Sys.Sbrk(cut);
                if (s1 != top || s2 != top - cut)
                    SbFail(3024, Sys.Errno());
                else if (SbTail(p, f - cut, f, 0x5E) != 0)
                    SbFail(3025, SbTail(p, f - cut, f, 0x5E));
                WpWriteInt(go1, 1);
                int childBad = WpReadInt(rep0);
                if (childBad != 0)
                    SbFail(3026, childBad);       // the child's copy lost bytes
                Sys.Wait(c);
            }
            Sys.Close(go1);
            Sys.Close(rep0);
        }
        else
            SbFail(3027, -1);

        // C5: read-only
        SbSet(p, f, 0x77);
        if (Sys.Protect(p, Sys.PROT_READ) != 0)
            SbFail(3030, Sys.Errno());
        else
        {
            if (Sys.Sbrk(0 - cut) != top || Sys.Sbrk(cut) != top - cut)
                SbFail(3031, Sys.Errno());
            else if (SbTail(p, f - cut, f, 0x77) != 0)
                SbFail(3032, SbTail(p, f - cut, f, 0x77));
            Sys.Protect(p, Sys.PROT_READ | Sys.PROT_WRITE);
        }

        // C6: read-only AND shared with a child that holds it - a private
        // copy for the parent (still read-only), the child's keeps every byte
        SbSet(p, f, 0x3C);
        if (Sys.Protect(p, Sys.PROT_READ) != 0 || Sys.Pipe(wpTmp0()) != 0)
            SbFail(3050, Sys.Errno());
        else
        {
            int g0 = PeekLE32(wpTmp0());
            int g1 = PeekLE32(wpTmp0() + 4);
            Sys.Pipe(wpTmp0());
            int q0 = PeekLE32(wpTmp0());
            int q1 = PeekLE32(wpTmp0() + 4);
            c = Sys.Fork();
            if (c == 0)
            {
                Sys.Close(g1);
                Sys.Close(q0);
                WpReadInt(g0);
                WpWriteInt(q1, SbTail(p, f, f, 0x3C));
                Sys.Exit();
            }
            Sys.Close(g0);
            Sys.Close(q1);
            if (c < 0)
                SbFail(3051, c);
            else
            {
                nint s1 = Sys.Sbrk(0 - cut);
                nint s2 = Sys.Sbrk(cut);
                if (s1 != top || s2 != top - cut)
                    SbFail(3052, Sys.Errno());
                else if (SbTail(p, f - cut, f, 0x3C) != 0)
                    SbFail(3053, SbTail(p, f - cut, f, 0x3C));
                WpWriteInt(g1, 1);
                int cb = WpReadInt(q0);
                if (cb != 0)
                    SbFail(3054, cb);
                Sys.Wait(c);
            }
            Sys.Close(g1);
            Sys.Close(q0);
            Sys.Protect(p, Sys.PROT_READ | Sys.PROT_WRITE);
        }

        if (Sys.Sbrk(0 - (top - b)) != top || Sys.Sbrk(0) != b)
            SbFail(3040, 0);

        // D: a grow that fails half way - the 6th of its 10 frames cannot be
        // had (PI_SMP 154: 5 go through, 153: then one fails). Rolled back
        // (RollbackSbrkGrow: unmapped, every TLB flushed, then released):
        // ENOMEM, the break unchanged, the 5 frames back, the pages gone;
        // the same grow then works and reads zero
        int free0 = Sys.MemFree();
        nint bd = Sys.Sbrk(0);
        nint pd = (bd + f - 1) & -f;
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 153, 1);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 154, 5);
        nint rd = Sys.Sbrk(10 * f);
        int ed = Sys.Errno();
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 153, 0);
        if (rd != -1 || ed != 12)
            SbFail(3060, rd == -1 ? ed : rd);
        if (Sys.Sbrk(0) != bd)
            SbFail(3061, Sys.Sbrk(0) - bd);
        int dfree = free0 - Sys.MemFree();
        if (dfree < -2 || dfree > 2)
            SbFail(3062, dfree);                  // the rolled-back frames not given back
        int dst = MsProbe(pd + 2 * f, 0);
        if (dst != 139)
            SbFail(3063, dst);                    // a rolled-back page still mapped
        if (Sys.Sbrk(10 * f) != bd)
            SbFail(3064, Sys.Errno());
        else
        {
            if (PeekByte(pd + 2 * f) != 0 || PeekByte(pd + 9 * f - 1) != 0)
                SbFail(3065, 0);
            if (Sys.Sbrk(0 - 10 * f) != bd + 10 * f || Sys.Sbrk(0) != bd)
                SbFail(3066, 0);
        }
        if (sbStep == 0)
            Console.WriteLine("  P mid-page shrink + regrow reads zero past the break: own page, COW child, COW parent (child keeps its bytes), no frame for the split -> ENOMEM + nothing changed, read-only page, read-only page shared with a child (private copy); a grow failing at its 6th frame rolled back (ENOMEM, frames back, pages unmapped)");
    }

    // Expect a refused sbrk: -1, errno `err`, break unchanged.
    private static void SbRefused(int step, nint delta, int err)
    {
        nint b = Sys.Sbrk(0);
        nint r = Sys.Sbrk(delta);
        int e = Sys.Errno();
        if (r != -1)
            SbFail(step, r);
        else if (e != err)
            SbFail(step + 1, e);
        if (Sys.Sbrk(0) != b)
            SbFail(step + 2, Sys.Sbrk(0) - b);
    }

    private static void RunSbrkStressTest()
    {
        sbStep = 0;
        sbBad = 0;
        int f = 4096;
        int faults = 0;
        int freeAfterFirst = 0;

        // ---------------- A) grow / fork / grow in both / exit ----------------
        int round = 0;
        while (round < 20 && sbStep == 0)
        {
            int s = 1000 + round * 100;
            nint b0 = Sys.Sbrk(0);
            int g1 = 3 * f + 100;
            int g2 = f;
            int g3 = 5000;
            if (Sys.Sbrk(g1) != b0)
                SbFail(s + 1, 0);
            if (Sys.Sbrk(g2) != b0 + g1)
                SbFail(s + 2, 0);
            if (Sys.Sbrk(g3) != b0 + g1 + g2)
                SbFail(s + 3, 0);
            nint top = b0 + g1 + g2 + g3;
            if (Sys.Sbrk(0) != top)
                SbFail(s + 4, Sys.Sbrk(0) - top);
            if (sbStep != 0)
                break;

            // write + verify the whole grown range
            SbFill(b0, (int)(top - b0), round, 0);
            int bad = SbFill(b0, (int)(top - b0), round, 1);
            if (bad != 0)
                SbFail(s + 10, bad);

            int child = Sys.Fork();
            if (child == 0)
            {
                // child: inherited break and data. On failure it faults at
                // address 16 * <first failing check>, so the kernel's
                // "killed: page fault at 0x..." line names the check.
                int cfail = 0;
                if (SbFill(b0, (int)(top - b0), round, 1) != 0)
                    cfail = 1;
                if (cfail == 0 && Sys.Sbrk(0) != top)
                    cfail = 2;
                // child grow (starts mid-page: the inherited partial page
                // is COW-shared, the new pages are the child's own)
                int cg = 3 * f + 7;
                if (cfail == 0 && Sys.Sbrk(cg) != top)
                    cfail = 3;
                SbFill(top, cg, round + 50, 0);
                if (cfail == 0 && SbFill(top, cg, round + 50, 1) != 0)
                    cfail = 4;
                // overwrite the parent's bytes - must stay in the child
                SbFill(b0, (int)(top - b0), round + 100, 0);
                if (cfail == 0 && SbFill(b0, (int)(top - b0), round + 100, 1) != 0)
                    cfail = 5;
                // shrink part of it back
                if (cfail == 0 && Sys.Sbrk(0 - (f + 7)) != top + cg)
                    cfail = 6;
                if (cfail == 0 && Sys.Sbrk(0) != top + cg - f - 7)
                    cfail = 7;
                // what is left still holds its bytes; only the sampled
                // offsets were written, so verify a length whose last byte
                // (len - 1) is one of them: 509 * k + 1
                int keep = 509 * ((cg - f - 8) / 509) + 1;
                if (cfail == 0 && SbFill(top, keep, round + 50, 1) != 0)
                    cfail = 8;
                if (cfail != 0)
                    PokeByte(16 * cfail, 1);      // die with 139, fault addr = check
                Sys.Exit();                       // exit frees the child's heap
            }
            if (child < 0)
            {
                SbFail(s + 20, child);
                break;
            }

            // parent grow: same addresses as the child's growth, own frames
            int pg = 2 * f + 33;
            if (Sys.Sbrk(pg) != top)
                SbFail(s + 21, 0);
            SbFill(top, pg, round + 70, 0);
            if (SbFill(top, pg, round + 70, 1) != 0)
                SbFail(s + 22, 0);

            // child exit
            if (Sys.Wait(child) != child)
                SbFail(s + 23, child);
            int cs = Sys.WaitStatus();
            if (cs != 0)
                SbFail(s + 24, cs);               // 139: the child saw wrong data

            // parent continue: nothing the child did is visible here
            bad = SbFill(b0, (int)(top - b0), round, 1) + SbFill(top, pg, round + 70, 1);
            if (bad != 0)
                SbFail(s + 30, bad);
            int more = 6 * f;
            if (Sys.Sbrk(more) != top + pg)
                SbFail(s + 31, 0);
            SbFill(top + pg, more, round + 90, 0);
            if (SbFill(top + pg, more, round + 90, 1) != 0)
                SbFail(s + 32, 0);
            if (SbFill(b0, (int)(top - b0), round, 1) != 0)
                SbFail(s + 33, 0);

            // shrink all the way back to where this round started
            nint end = top + pg + more;
            if (Sys.Sbrk(0 - (end - b0)) != end)
                SbFail(s + 40, 0);
            if (Sys.Sbrk(0) != b0)
                SbFail(s + 41, Sys.Sbrk(0) - b0);

            // the first page wholly above the break is gone
            nint pa = (b0 + f - 1) & -f;
            if (round < 2)
            {
                int st = MsProbe(pa, 0);
                if (st != 139)
                    SbFail(s + 42, st);
                st = MsProbe(pa + 5 * f + 17, 1);
                if (st != 139)
                    SbFail(s + 43, st);
                faults = faults + 2;
            }
            // ... and comes back zeroed, not with this round's old bytes
            if (Sys.Sbrk(pa - b0 + 2 * f) != b0)
                SbFail(s + 44, 0);
            if (PeekByte(pa) != 0 || PeekByte(pa + f + 509) != 0 || PeekByte(pa + 2 * f - 1) != 0)
                SbFail(s + 45, PeekByte(pa));
            if (Sys.Sbrk(0 - (pa - b0 + 2 * f)) < 0 || Sys.Sbrk(0) != b0)
                SbFail(s + 46, 0);

            // frames: steady from the second round on
            if (round == 0)
                freeAfterFirst = Sys.MemFree();
            else
            {
                int d = freeAfterFirst - Sys.MemFree();
                if (d < -2 || d > 2)
                    SbFail(s + 47, d);
            }
            round = round + 1;
        }
        if (sbStep == 0)
            Console.WriteLine("  P 20 rounds: grow x3, write, fork, child grow+COW+shrink+exit, parent grow, continue, shrink back");

        // ---------------- B) edges ----------------
        nint b = Sys.Sbrk(0);
        int freeB = Sys.MemFree();
        if (sbStep == 0)
        {
            SbRefused(2000, unchecked((nint)SbHeapBase) - b - 1, 22);     // one byte below the heap base
            SbRefused(2010, -2147483647 - 1, 22);              // INT_MIN
            SbRefused(2020, unchecked((nint)long.MinValue), 22);          // long.MinValue (b + delta wraps)
            SbRefused(2030, unchecked((nint)long.MaxValue), 12);          // long.MaxValue (b + delta wraps)
            SbRefused(2040, unchecked((nint)SbHeapMax), 12);              // huge: the whole limit on top of what is used
            SbRefused(2050, unchecked((nint)(2 * SbHeapMax)), 12);        // huge: twice the limit
        }
        if (sbStep == 0)
            Console.WriteLine("  P below base / INT_MIN / long.MinValue -> EINVAL; long.MaxValue, 8GB on top, 16GB -> ENOMEM; break unchanged");

        // the heap in the high window, past 4 GB: the break is
        // there, and 1 GB more - the old limit was 384 MB - is a heap,
        // its last byte writable, then given back
        if (sbStep == 0)
        {
            if ((long)b < M12.Abi.MemoryLayout.USER_HIGH_BASE)
                SbFail(2108, (long)b);
            else if (Sys.Sbrk(0x40000000) != b)
                SbFail(2109, Sys.Errno());
            else
            {
                nint g = b + 0x40000000 - 1;
                PokeByte(g, 0x6B);
                if (PeekByte(g) != 0x6B)
                    SbFail(2110, PeekByte(g));
                if (Sys.Sbrk(-0x40000000) != b + 0x40000000 || Sys.Sbrk(0) != b)
                    SbFail(2111, 0);
            }
        }
        if (sbStep == 0)
            Console.WriteLine("  P the break past 4GB (the high window), +1GB grows (the old limit was 384MB), last byte writable, given back");

        if (sbStep == 0)
        {
            // exactly up to the 8 GiB limit, then one byte more (a heap past 4 GiB)
            nint limit = unchecked((nint)(SbHeapBase + SbHeapMax));
            nint rem = limit - b;
            if (Sys.Sbrk(rem) != b)
                SbFail(2100, Sys.Errno());
            else
            {
                PokeByte(limit - 1, 0x5A);
                if (PeekByte(limit - 1) != 0x5A)
                    SbFail(2101, PeekByte(limit - 1));
                SbRefused(2102, 1, 12);
                if (Sys.Sbrk(0) != limit)
                    SbFail(2105, 0);
                if (Sys.Sbrk(0 - rem) != limit || Sys.Sbrk(0) != b)
                    SbFail(2106, 0);
            }
            int d = freeB - Sys.MemFree();
            // page tables of the grown range (one per 2MB, a directory per
            // GB) may stay
            if (d < -2 || d > (int)(SbHeapMax >> 21) + (int)(SbHeapMax >> 30) + 4)
                SbFail(2107, d);
        }
        if (sbStep == 0)
            Console.WriteLine("  P grow to exactly the 8GB limit (last byte writable), +1 -> ENOMEM, shrink back, no frames lost");

        if (sbStep == 0)
            RunSbrkTailTests(f);

        if (sbStep == 0)
        {
            Console.Write(" sbrkstress (20 rounds + edges + mid-page shrink/regrow; ");
            Console.Write(faults);
            Console.WriteLine(" expected SIGSEGV probes)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" sbrkstress: step=");
            Console.Write(sbStep);
            Console.Write(" v=");
            Console.Write(sbBad);
            Console.WriteLine();
            TestVerdict.Fail();
        }
    }

    // ---- test ptr ----
    // User pointer boundary suite, for every syscall that takes a pointer.
    // ptP is a mapped page whose NEXT page is unmapped. A buffer whose last
    // byte is ptP+4095 must work; one byte more (crossing into the unmapped
    // page) must fail with -1 / EFAULT - and the kernel must not crash.
    // Strings: NUL at ptP+4095 is fine; last char at ptP+4095 with no NUL
    // is EFAULT. Every pointer argument also gets the generic bad set:
    // NULL (unless optional), 0xFFF, kernel memory 0x100000, the unmapped
    // page itself, 0x40000000 (end of the user window), 0xFFFFFFFF,
    // 0x7FFFFFFC - and, for buffers the kernel WRITES, a read-only page.
    // Before every bad call errno is set to EBADF (close(-7)), so a handler
    // returning -1 without setting errno cannot pass on a stale EFAULT.
    // Check ids: syscall number * 100 + case.
    private static int ptP;           // mapped page, ptP + 4096 unmapped
    private static int ptRO;          // read-only page
    private static nint ptG;           // ordinary scratch for the other arguments
    private static nint ptB;           // ordinary scratch for kernel output
    private static int ptChecks;
    private static int ptBadCount;
    private static int ptPrinted;
    private static int ptGoodCount;
    private static int ptFaultCount;

    private static void PtFail(int id, int r, int e)
    {
        // compact, so a whole failing run fits on one screen:
        // "<check id>:<return value>/<errno> "
        ptBadCount = ptBadCount + 1;
        if (ptPrinted < 160)
        {
            if (ptPrinted == 0)
                Console.Write("  F ptr (id:r/errno) ");
            ptPrinted = ptPrinted + 1;
            Console.Write(id);
            Console.Write(':');
            Console.Write(r);
            Console.Write('/');
            Console.Write(e);
            Console.WriteLine(' ');
        }
    }

    private static void PtArm()
    {
        Sys.Close(-7);                    // errno = EBADF
    }

    // A bad call: must be -1 with errno EFAULT.
    private static void PtFault(int id, int r)
    {
        int e = Sys.Errno();
        ptChecks = ptChecks + 1;
        if (r != -1 || e != 14)
            PtFail(id, r, e);
        else
            ptFaultCount = ptFaultCount + 1;
    }

    // A valid edge call: must succeed (>= 0).
    private static void PtOk(int id, int r)
    {
        ptChecks = ptChecks + 1;
        if (r < 0)
            PtFail(id, r, Sys.Errno());
        else
            ptGoodCount = ptGoodCount + 1;
    }

    private static void PtEq(int id, int r, int want)
    {
        ptChecks = ptChecks + 1;
        if (r != want)
            PtFail(id, r, Sys.Errno());
        else
            ptGoodCount = ptGoodCount + 1;
    }

    private static int PtLen(nint s)
    {
        int n = 0;
        while (PeekByte(s + n) != 0)
            n = n + 1;
        return n;
    }

    private static nint PtCopy(nint src, nint dst, int withNul)
    {
        int n = PtLen(src);
        int i = 0;
        while (i < n)
        {
            PokeByte(dst + i, PeekByte(src + i));
            i = i + 1;
        }
        if (withNul != 0)
            PokeByte(dst + n, 0);
        return dst;
    }

    // String whose NUL is the last byte of ptP.
    private static nint PtEdge(string lit)
    {
        nint s = Heap.Utf8(lit);
        nint r = PtCopy(s, ptP + 4095 - PtLen(s), 1);
        Heap.Free(s);
        return r;
    }

    // String whose last char is the last byte of ptP - no NUL before the
    // unmapped page.
    private static nint PtEdgeNoNul(string lit)
    {
        nint s = Heap.Utf8(lit);
        nint r = PtCopy(s, ptP + 4096 - PtLen(s), 0);
        Heap.Free(s);
        return r;
    }

    // String in ordinary scratch memory (slot = 64-byte slot of ptG).
    private static nint PtStr(string lit, int slot)
    {
        nint s = Heap.Utf8(lit);
        nint r = PtCopy(s, ptG + slot * 64, 1);
        Heap.Free(s);
        return r;
    }

    private static int PtBadPtr(int k, int n)
    {
        if (k == 0)
            return 0;
        if (k == 1)
            return ptP + 4096 - n + 1;    // last byte lands in the unmapped page
        if (k == 2)
            return 0xFFF;
        if (k == 3)
            return 0x100000;              // kernel image: present, supervisor-only
        if (k == 4)
            return ptP + 4096;            // the unmapped page
        if (k == 5)
            return 0x40000000;            // first address past the user window
        if (k == 6)
            return -1;                    // 0xFFFFFFFF
        return 0x7FFFFFFC;
    }

    // Every bad pointer in argument `arg` (1..3) of syscall `sys`, the other
    // arguments as given. kind 0 = C string, 1 = kernel reads n bytes,
    // 2 = kernel writes n bytes; mode = kind + 4 * optional (optional: NULL
    // is a valid "not wanted").
    private static void PtSweep(int id, int sys, nint a1, nint a2, int a3, int arg, int n, int mode)
    {
        int kind = mode & 3;
        int optional = mode >> 2;
        int k = 0;
        while (k < 9)
        {
            int run = 1;
            if (k == 0 && optional != 0)
                run = 0;
            if (k == 8 && kind != 2)
                run = 0;
            if (run != 0)
            {
                nint p = 0;
                if (k == 8)
                    p = ptRO + 4096 - n;      // read-only page: must not be written
                else if (k == 1 && kind == 0)
                    p = PtEdgeNoNul("ABCDEFGH");
                else
                    p = PtBadPtr(k, n);
                nint x1 = a1;
                nint x2 = a2;
                nint x3 = a3;
                if (arg == 1)
                    x1 = p;
                else if (arg == 2)
                    x2 = p;
                else
                    x3 = p;
                PtArm();
                PtFault(id + k, Sys.RawSyscall3(sys, x1, x2, x3));
            }
            k = k + 1;
        }
    }

    // Move fd to `target` if it landed on 0-2 (stdin/stdout/stderr slots).
    // Each caller passes its own target: two files that both came back as
    // fd 1 would otherwise be moved onto the SAME fd, the second dup2
    // silently replacing the first.
    private static int PtHighFd(int fd, int target)
    {
        if (fd < 0 || fd > 2)
            return fd;
        int nfd = Sys.Dup2(fd, target);
        Sys.Close(fd);
        return nfd;
    }

    private static int PtCall(int sys, nint a1, nint a2, nint a3)
    {
        return Sys.RawSyscall3(sys, a1, a2, a3);
    }

    private static void RunPtrTest()
    {
        ptChecks = 0;
        ptBadCount = 0;
        ptPrinted = 0;
        ptGoodCount = 0;
        ptFaultCount = 0;
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        int fdTotalBefore = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL);
        int vmaTotalBefore = Sys.VmaInfo(Sys.VMA_TOTAL);
        int argcBefore = Sys.GetArgc();

        // layout: [ptP mapped][unmapped]   ptRO read-only   ptG scratch
        int two = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
        ptRO = Sys.MmapLow(f, Sys.PROT_READ, Sys.MAP_ANONYMOUS);
        ptG = Heap.Alloc(1024);
        ptB = Heap.Alloc(1024);
        if (two < 0 || ptRO < 0 || ptG == 0 || ptB == 0 || Sys.Munmap(two + f, f) != 0)
        {
            TestVerdict.Fail();
            return;
        }
        ptP = two;
        PtArm();
        if (Sys.Errno() != 9)
        {
            TestVerdict.Fail();
            return;
        }

        // fixture files in RamFS: /TMP/PTR = "HELLO" (read side),
        // /TMP/PTW (write side)
        nint pr = PtStr("/TMP/PTR", 0);
        nint pw = PtStr("/TMP/PTW", 1);
        Sys.Unlink(pr);
        Sys.Unlink(pw);
        // A process started from the shell may have no fd 0-2: a file opened
        // here could become fd 1, and every Sys.Write would land in it.
        int fdR = PtHighFd(Sys.OpenPtr(pr, 6), 12);   // O_RDWR | O_CREAT
        PtCopy(Sys.StrPtr("HELLO"), ptG + 640, 0);
        if (fdR < 0 || Sys.FWrite(fdR, ptG + 640, 5) != 5)
        {
            TestVerdict.Fail();
            return;
        }
        int fdW = PtHighFd(Sys.OpenPtr(pw, 6), 13);
        int self = Sys.GetPid();

        // ---- 0 write / 46 writeerr: C string ----
        PtOk(1, PtCall(M12.Abi.SyscallABI.SYS_WRITE, PtEdge(""), 0, 0));
        PtSweep(10, M12.Abi.SyscallABI.SYS_WRITE, 0, 0, 0, 1, 1, 0 + 4 * 0);
        PtOk(4601, PtCall(M12.Abi.SyscallABI.SYS_WRITEERR, PtEdge(""), 0, 0));
        PtSweep(4610, M12.Abi.SyscallABI.SYS_WRITEERR, 0, 0, 0, 1, 1, 0 + 4 * 0);

        // ---- 4 recv / 8 port_recv: optional 4-byte out pointer ----
        // A message is queued before the bad calls, so a wrongly accepted
        // pointer returns (consuming it) instead of blocking forever; a
        // second one makes sure the good call below cannot block either.
        // The second is drained only if the first was still there.
        if (Sys.Send(self, 77) >= 0)
        {
            PtSweep(410, M12.Abi.SyscallABI.SYS_RECV, 0, 0, 0, 1, 4, 2 + 4 * 1);
            Sys.Send(self, 78);
            int got = PtCall(M12.Abi.SyscallABI.SYS_RECV, ptP + 4092, 0, 0);
            PtEq(401, got, 77);
            PtEq(402, PeekLE32(ptP + 4092), self);
            if (got == 77)
                Sys.Recv(0);
        }
        int port = Sys.PortCreate();
        if (port >= 0 && Sys.PortSend(port, 55) >= 0)
        {
            PtSweep(810, M12.Abi.SyscallABI.SYS_PORT_RECV, port, 0, 0, 2, 4, 2 + 4 * 1);
            Sys.PortSend(port, 56);
            int pgot = PtCall(M12.Abi.SyscallABI.SYS_PORT_RECV, port, ptP + 4092, 0);
            PtEq(801, pgot, 55);
            if (pgot == 55)
                Sys.PortRecv(port, 0);
        }

        // ---- 21 open: path ----
        int fdE = PtCall(M12.Abi.SyscallABI.SYS_OPEN, PtEdge("/TMP/PTR"), 0, 0);
        PtOk(2101, fdE);
        if (fdE >= 0)
            Sys.Close(fdE);
        PtSweep(2110, M12.Abi.SyscallABI.SYS_OPEN, 0, 0, 0, 1, 1, 0 + 4 * 0);

        // ---- 22 read: fd, buf, len - kernel writes len bytes ----
        PtEq(2200, Sys.Lseek(fdR, 0, 0), 0);
        PtEq(2205, PtCall(M12.Abi.SyscallABI.SYS_READ, fdR, ptB, 1), 1);           // sanity: same read, ordinary buffer
        PtEq(2206, Sys.Lseek(fdR, 0, 0), 0);
        PtEq(2201, PtCall(M12.Abi.SyscallABI.SYS_READ, fdR, ptP + 4095, 1), 1);       // ptr = page + 4095, len 1
        PtEq(2202, PeekByte(ptP + 4095), 72);                // 'H'
        PtArm();
        PtFault(2203, PtCall(M12.Abi.SyscallABI.SYS_READ, fdR, ptP + 4095, 2));       // len 2: crosses
        PtArm();
        PtFault(2204, PtCall(M12.Abi.SyscallABI.SYS_READ, fdR, ptP, 2147483647));     // len overflow
        PtSweep(2210, M12.Abi.SyscallABI.SYS_READ, fdR, 0, 4, 2, 4, 2 + 4 * 0);

        // ---- 23 fwrite: fd, buf, len - kernel reads len bytes ----
        PokeByte(ptP + 4095, 88);
        PtEq(2301, PtCall(M12.Abi.SyscallABI.SYS_FWRITE, fdW, ptP + 4095, 1), 1);
        PtArm();
        PtFault(2302, PtCall(M12.Abi.SyscallABI.SYS_FWRITE, fdW, ptP + 4095, 2));
        PtEq(2303, PtCall(M12.Abi.SyscallABI.SYS_FWRITE, fdW, ptRO + 4095, 1), 1);      // reading a read-only page is fine
        PtArm();
        PtFault(2304, PtCall(M12.Abi.SyscallABI.SYS_FWRITE, fdW, ptP, 2147483647));
        PtSweep(2310, M12.Abi.SyscallABI.SYS_FWRITE, fdW, 0, 4, 2, 4, 1 + 4 * 0);

        // ---- 49 stat / 53 chmod / 54 stat_mode: path ----
        PtEq(4901, PtCall(M12.Abi.SyscallABI.SYS_STAT, PtEdge("/TMP/PTR"), 0, 0), 5);
        PtSweep(4910, M12.Abi.SyscallABI.SYS_STAT, 0, 0, 0, 1, 1, 0 + 4 * 0);
        PtOk(5301, PtCall(M12.Abi.SyscallABI.SYS_CHMOD, PtEdge("/TMP/PTR"), 0x1A4, 0));
        PtSweep(5310, M12.Abi.SyscallABI.SYS_CHMOD, 0, 0x1A4, 0, 1, 1, 0 + 4 * 0);
        PtOk(5401, PtCall(M12.Abi.SyscallABI.SYS_STAT_MODE, PtEdge("/TMP/PTR"), 0, 0));
        PtSweep(5410, M12.Abi.SyscallABI.SYS_STAT_MODE, 0, 0, 0, 1, 1, 0 + 4 * 0);

        // ---- 80 stat64: path, 8-byte out ----
        PtEq(8001, PtCall(M12.Abi.SyscallABI.SYS_STAT64, pr, ptP + 4088, 0), 0);
        PtEq(8002, PeekLE32(ptP + 4088), 5);
        PtOk(8003, PtCall(M12.Abi.SyscallABI.SYS_STAT64, PtEdge("/TMP/PTR"), ptB + 512, 0));
        PtSweep(8010, M12.Abi.SyscallABI.SYS_STAT64, pr, 0, 0, 2, 8, 2 + 4 * 0);
        PtSweep(8020, M12.Abi.SyscallABI.SYS_STAT64, 0, ptB + 512, 0, 1, 1, 0 + 4 * 0);

        // ---- 79 fstat64: fd, 8-byte out ----
        PtEq(7901, PtCall(M12.Abi.SyscallABI.SYS_FSTAT64, fdR, ptP + 4088, 0), 0);
        PtSweep(7910, M12.Abi.SyscallABI.SYS_FSTAT64, fdR, 0, 0, 2, 8, 2 + 4 * 0);

        // ---- 78 lseek64: fd, 8-byte in/out offset, whence ----
        PokeLE32(ptP + 4088, 0);
        PokeLE32(ptP + 4092, 0);
        PtEq(7801, PtCall(M12.Abi.SyscallABI.SYS_LSEEK64, fdR, ptP + 4088, 0), 0);
        PtSweep(7810, M12.Abi.SyscallABI.SYS_LSEEK64, fdR, 0, 0, 2, 8, 2 + 4 * 0);

        // ---- 44 pipe: 8-byte out (two fds) ----
        PtEq(4401, PtCall(M12.Abi.SyscallABI.SYS_PIPE, ptP + 4088, 0, 0), 0);
        Sys.Close(PeekLE32(ptP + 4088));
        Sys.Close(PeekLE32(ptP + 4092));
        PtSweep(4410, M12.Abi.SyscallABI.SYS_PIPE, 0, 0, 0, 1, 8, 2 + 4 * 0);

        // ---- 35 mkdir / 40 rmdir / 39 unlink: path ----
        // directories: on the FAT volume (RamFS /TMP has none)
        PtEq(3501, PtCall(M12.Abi.SyscallABI.SYS_MKDIR, PtEdge("PTD"), 0, 0), 0);
        PtSweep(3510, M12.Abi.SyscallABI.SYS_MKDIR, 0, 0, 0, 1, 1, 0 + 4 * 0);
        PtEq(4001, PtCall(M12.Abi.SyscallABI.SYS_FAT_RMDIR, PtEdge("PTD"), 0, 0), 0);
        PtSweep(4010, M12.Abi.SyscallABI.SYS_FAT_RMDIR, 0, 0, 0, 1, 1, 0 + 4 * 0);
        nint px = PtStr("/TMP/PTX", 2);
        int fdX = Sys.OpenPtr(px, 6);
        if (fdX >= 0)
            Sys.Close(fdX);
        PtEq(3901, PtCall(M12.Abi.SyscallABI.SYS_FAT_DELETE, PtEdge("/TMP/PTX"), 0, 0), 0);
        PtSweep(3910, M12.Abi.SyscallABI.SYS_FAT_DELETE, 0, 0, 0, 1, 1, 0 + 4 * 0);

        // ---- 70 rename / 71 link: two paths ----
        nint py = PtStr("/TMP/PTY", 3);
        nint pl = PtStr("/TMP/PTL", 4);
        fdX = Sys.OpenPtr(px, 6);
        if (fdX >= 0)
            Sys.Close(fdX);
        // rename is FAT-only: a scratch FAT file, renamed with the old name
        // at the edge, then back with the new name at the edge, then removed
        nint pfa = PtStr("PTRA.TXT", 11);
        nint pfb = PtStr("PTRB.TXT", 12);
        PokeByte(ptB, 65);
        Sys.FatWriteFile(pfa, ptB, 1);
        PtEq(7001, PtCall(M12.Abi.SyscallABI.SYS_RENAME, PtEdge("PTRA.TXT"), pfb, 0), 0);  // old at the edge
        PtEq(7002, PtCall(M12.Abi.SyscallABI.SYS_RENAME, pfb, PtEdge("PTRA.TXT"), 0), 0);  // new at the edge
        Sys.FatDelete(pfa);
        PtSweep(7010, M12.Abi.SyscallABI.SYS_RENAME, 0, py, 0, 1, 1, 0 + 4 * 0);
        PtSweep(7020, M12.Abi.SyscallABI.SYS_RENAME, px, 0, 0, 2, 1, 0 + 4 * 0);
        PtEq(7101, PtCall(M12.Abi.SyscallABI.SYS_LINK, PtEdge("/TMP/PTR"), pl, 0), 0);
        Sys.Unlink(pl);
        PtSweep(7110, M12.Abi.SyscallABI.SYS_LINK, 0, pl, 0, 1, 1, 0 + 4 * 0);
        PtSweep(7120, M12.Abi.SyscallABI.SYS_LINK, pr, 0, 0, 2, 1, 0 + 4 * 0);
        Sys.Unlink(px);
        Sys.Unlink(py);

        // ---- 28 fat_list: buf, len ----
        PtOk(2801, PtCall(M12.Abi.SyscallABI.SYS_FAT_LIST, ptP + 4096 - 1024, 1024, 0));
        PtArm();
        PtFault(2802, PtCall(M12.Abi.SyscallABI.SYS_FAT_LIST, ptP + 4096 - 1023, 1024, 0));
        PtSweep(2810, M12.Abi.SyscallABI.SYS_FAT_LIST, 0, 1024, 0, 1, 1024, 2 + 4 * 0);

        // ---- 36 fat_list_dir: path, buf, len ----
        nint pbin = PtStr("BIN", 5);
        PtOk(3601, PtCall(M12.Abi.SyscallABI.SYS_FAT_LIST_DIR, PtEdge("BIN"), ptB, 512));
        PtOk(3602, PtCall(M12.Abi.SyscallABI.SYS_FAT_LIST_DIR, pbin, ptP + 4096 - 1024, 1024));
        PtSweep(3610, M12.Abi.SyscallABI.SYS_FAT_LIST_DIR, 0, ptB, 512, 1, 1, 0 + 4 * 1);   // NULL path = root
        pbin = PtStr("BIN", 5);
        PtSweep(3620, M12.Abi.SyscallABI.SYS_FAT_LIST_DIR, pbin, 0, 1024, 2, 1024, 2 + 4 * 0);

        // ---- 25 readdir: fd, buf, len - an fd open on a FAT directory, listed
        // as SYS_FAT_LIST_DIR lists it (VFS.ReadDir, the VFS server's); its
        // contract: never ENOSYS, a bad buffer EFAULT, a file ENOTDIR, a bad
        // fd EBADF ----
        int dirFd = Sys.OpenPtr(PtStr("BIN", 5), 0);
        PtOk(2501, dirFd);
        if (dirFd >= 0)
        {
            int byFd = PtCall(M12.Abi.SyscallABI.SYS_READDIR, dirFd, ptB, 512);
            PtOk(2502, byFd);
            PtEq(2503, PtCall(M12.Abi.SyscallABI.SYS_FAT_LIST_DIR, PtStr("BIN", 6), ptP, 512), byFd);
            PtArm();
            PtFault(2504, PtCall(M12.Abi.SyscallABI.SYS_READDIR, dirFd, ptP + 4096 - 1023, 1024));
            Sys.Close(dirFd);
        }
        int fileFd = Sys.OpenPtr(PtStr("README.TXT", 5), 0);
        if (fileFd >= 0)
        {
            PtEq(2505, PtCall(M12.Abi.SyscallABI.SYS_READDIR, fileFd, ptB, 512), -1);
            PtEq(2506, Sys.Errno(), 20);                    // ENOTDIR
            Sys.Close(fileFd);
        }
        PtEq(2507, PtCall(M12.Abi.SyscallABI.SYS_READDIR, 4000, ptB, 512), -1);
        PtEq(2508, Sys.Errno(), 9);                         // EBADF

        // ---- 29 fat_read: path, 256-byte buf ----
        nint preadme = PtStr("README.TXT", 6);
        PtOk(2901, PtCall(M12.Abi.SyscallABI.SYS_FAT_READ, preadme, ptP + 4096 - 256, 0));
        PtOk(2902, PtCall(M12.Abi.SyscallABI.SYS_FAT_READ, PtEdge("README.TXT"), ptB, 0));
        PtSweep(2910, M12.Abi.SyscallABI.SYS_FAT_READ, preadme, 0, 0, 2, 256, 2 + 4 * 0);
        PtSweep(2920, M12.Abi.SyscallABI.SYS_FAT_READ, 0, ptB, 0, 1, 1, 0 + 4 * 0);

        // ---- 37 fat_read_len: path, buf, len ----
        preadme = PtStr("README.TXT", 6);
        PtOk(3701, PtCall(M12.Abi.SyscallABI.SYS_FAT_READ_LEN, preadme, ptP + 4095, 1));
        PtArm();
        PtFault(3702, PtCall(M12.Abi.SyscallABI.SYS_FAT_READ_LEN, preadme, ptP + 4095, 2));
        PtSweep(3710, M12.Abi.SyscallABI.SYS_FAT_READ_LEN, preadme, 0, 4, 2, 4, 2 + 4 * 0);
        PtSweep(3720, M12.Abi.SyscallABI.SYS_FAT_READ_LEN, 0, ptB, 4, 1, 1, 0 + 4 * 0);

        // ---- 38 fat_write_file: path, buf, len - kernel reads len ----
        nint pft = PtStr("PTRT.TXT", 7);
        PokeByte(ptP + 4095, 90);
        PtEq(3801, PtCall(M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE, pft, ptP + 4095, 1), 1);
        PtArm();
        PtFault(3802, PtCall(M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE, pft, ptP + 4095, 2));
        PtSweep(3810, M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE, pft, 0, 4, 2, 4, 1 + 4 * 0);
        PtSweep(3820, M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE, 0, ptB + 512, 1, 1, 1, 0 + 4 * 0);
        PtOk(3803, PtCall(M12.Abi.SyscallABI.SYS_FAT_DELETE, pft, 0, 0));                   // remove it again

        // ---- 66 getarg: index, buf, len (>= 2) ----
        PtOk(6601, PtCall(M12.Abi.SyscallABI.SYS_GETARG, 0, ptP + 4094, 2));
        PtArm();
        PtFault(6602, PtCall(M12.Abi.SyscallABI.SYS_GETARG, 0, ptP + 4095, 2));
        PtSweep(6610, M12.Abi.SyscallABI.SYS_GETARG, 0, 0, 2, 2, 2, 2 + 4 * 0);

        // ---- 75 sigaction: sig, act (in, 4), oldact (out, 4); both optional ----
        PokeLE32(ptP + 4092, 0);                             // SIG_DFL
        PtOk(7501, PtCall(M12.Abi.SyscallABI.SYS_SIGACTION, 15, ptP + 4092, ptB + 512));
        PtOk(7502, PtCall(M12.Abi.SyscallABI.SYS_SIGACTION, 15, 0, ptP + 4092));
        PtSweep(7510, M12.Abi.SyscallABI.SYS_SIGACTION, 15, 0, 0, 2, 4, 1 + 4 * 1);
        PtSweep(7520, M12.Abi.SyscallABI.SYS_SIGACTION, 15, 0, 0, 3, 4, 2 + 4 * 1);

        // ---- 60 recv_shm: three optional 4-byte outs ----
        PtSweep(6010, M12.Abi.SyscallABI.SYS_RECV_SHM, 0, 0, 0, 1, 4, 2 + 4 * 1);
        PtSweep(6020, M12.Abi.SyscallABI.SYS_RECV_SHM, 0, 0, 0, 2, 4, 2 + 4 * 1);
        PtSweep(6030, M12.Abi.SyscallABI.SYS_RECV_SHM, 0, 0, 0, 3, 4, 2 + 4 * 1);

        // ---- 32 exec: path ----
        int hp = PtCall(M12.Abi.SyscallABI.SYS_EXEC, PtEdge("BIN/HELLO.ELF"), 0, 0);
        PtOk(3201, hp);
        if (hp >= 0)
            Sys.Wait(hp);
        PtSweep(3210, M12.Abi.SyscallABI.SYS_EXEC, 0, 0, 0, 1, 1, 0 + 4 * 0);

        // ---- 81 execv: path, argv (8-byte slots since step 4.6 + strings) ----
        nint phel = PtStr("BIN/HELLO.ELF", 8);
        nint pnope = PtStr("BIN/NOPE.ELF", 9);   // argv sweeps: EFAULT, not ENOENT
        nint sa = PtStr("x", 10);
        PokePtr(ptG + 704, sa);
        PokePtr(ptG + 712, 0);
        hp = PtCall(M12.Abi.SyscallABI.SYS_EXECV, PtEdge("BIN/HELLO.ELF"), ptG + 704, 0);
        PtOk(8101, hp);
        if (hp >= 0)
            Sys.Wait(hp);
        PokePtr(ptP + 4080, sa);                                    // argv array ends at the edge
        PokePtr(ptP + 4088, 0);
        hp = PtCall(M12.Abi.SyscallABI.SYS_EXECV, phel, ptP + 4080, 0);
        PtOk(8102, hp);
        if (hp >= 0)
            Sys.Wait(hp);
        PtSweep(8110, M12.Abi.SyscallABI.SYS_EXECV, 0, ptG + 704, 0, 1, 1, 0 + 4 * 0);
        PtSweep(8120, M12.Abi.SyscallABI.SYS_EXECV, pnope, 0, 0, 2, 8, 1 + 4 * 1);
        PokePtr(ptP + 4088, sa);                                    // NULL terminator would be in the unmapped page
        PtArm();
        PtFault(8131, PtCall(M12.Abi.SyscallABI.SYS_EXECV, pnope, ptP + 4088, 0));
        PokePtr(ptG + 720, PtEdgeNoNul("ABCDEFGH"));                // argv[0] -> string without NUL
        PokePtr(ptG + 728, 0);
        PtArm();
        PtFault(8132, PtCall(M12.Abi.SyscallABI.SYS_EXECV, pnope, ptG + 720, 0));
        PokePtr(ptG + 720, 0x100000);                        // argv[0] -> kernel memory
        PtArm();
        PtFault(8133, PtCall(M12.Abi.SyscallABI.SYS_EXECV, pnope, ptG + 720, 0));

        // ---- 67 execve: same argument checks, in place. Bad calls must
        // fail without touching this process (its argv included). ----
        PtSweep(6710, M12.Abi.SyscallABI.SYS_EXECVE, 0, ptG + 704, 0, 1, 1, 0 + 4 * 0);
        PtSweep(6720, M12.Abi.SyscallABI.SYS_EXECVE, pnope, 0, 0, 2, 8, 1 + 4 * 1);
        PokePtr(ptG + 720, PtEdgeNoNul("ABCDEFGH"));
        PtArm();
        PtFault(6731, PtCall(M12.Abi.SyscallABI.SYS_EXECVE, pnope, ptG + 720, 0));
        PtEq(6732, Sys.GetArgc(), argcBefore);
        int ex = Sys.Fork();
        if (ex == 0)
        {
            PokePtr(ptP + 4080, sa);
            PokePtr(ptP + 4088, 0);
            nint ep = phel;                                   // path in scratch: the argv array owns the edge here
            PtArm();                                         // errno = EBADF, not inherited
            PtCall(M12.Abi.SyscallABI.SYS_EXECVE, ep, ptP + 4080, 0);
            PokeByte(16 * (Sys.Errno() + 1), 1);             // execve returned: fault at 16*(errno+1)
        }
        if (ex > 0)
        {
            Sys.Wait(ex);
            PtEq(6701, Sys.WaitStatus(), 0);
        }

        // ---- privileged ones: never succeed with a bad pointer (EPERM
        // or EFAULT), never crash ----
        int priv = 0;
        int ps = 0;
        // (33/34, SYS_INSTALL/SYS_INSTALL_AT, are retired - ENOSYS - and gone
        // from this list.)
        while (ps < 4)
        {
            int sysno = 72;
            int parg = 1;
            if (ps == 1) sysno = 73;
            if (ps == 2) { sysno = 26; parg = 2; }
            if (ps == 3) { sysno = 27; parg = 2; }
            int k = 1;
            while (k < 8)
            {
                nint p = PtBadPtr(k, 512);
                if (k == 1 && parg == 1)
                    p = PtEdgeNoNul("ABCDEFGH");
                int r = 0;
                PtArm();
                if (parg == 1)
                    r = PtCall(sysno, p, 0, 0);
                else
                    r = PtCall(sysno, 0, p, 0);
                int e = Sys.Errno();
                ptChecks = ptChecks + 1;
                if (r != -1 || (e != 14 && e != 1))
                    PtFail(sysno * 100 + 90 + k, r, e);
                else
                    priv = priv + 1;
                k = k + 1;
            }
            ps = ps + 1;
        }

        // ---- cleanup + the kernel is intact ----
        Sys.Close(fdR);
        Sys.Close(fdW);
        Sys.Unlink(pr);
        Sys.Unlink(pw);
        Sys.Munmap(ptP, f);
        Sys.Munmap(ptRO, f);
        Heap.Free(ptG);
        Heap.Free(ptB);
        int intact = 1;
        if (Sys.MemVerify() != 0 || Sys.WaitQCheck() != 0 || Sys.SchedVerify(0) != 0)
            intact = 0;
        if (Sys.FdInfo(0, Sys.FD_VERIFY) != 0 || Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL) != fdTotalBefore)
            intact = 0;
        if (Sys.VmaInfo(Sys.VMA_VERIFY) != 0 || Sys.VmaInfo(Sys.VMA_TOTAL) != vmaTotalBefore)
            intact = 0;
        if (intact == 0)
            PtFail(9999, 0, 0);

        if (ptBadCount == 0)
        {
            Console.Write(" ptr (32 syscalls with pointers; ");
            Console.Write(ptChecks);
            Console.Write(" checks: ");
            Console.Write(ptGoodCount);
            Console.Write(" edge calls ok, ");
            Console.Write(ptFaultCount);
            Console.Write(" bad pointers -> EFAULT, ");
            Console.Write(priv);
            Console.WriteLine(" privileged refused; kernel intact)");
            TestVerdict.Pass();
        }
        else
        {
            Console.WriteLine();
            Console.Write(" ptr: ");
            Console.Write(ptBadCount);
            Console.Write(" of ");
            Console.Write(ptChecks);
            Console.WriteLine(" checks failed");
            TestVerdict.Fail();
        }
    }

    // ---- test wp ----
    // CR0.WP = 1: ring 0 obeys the Writable bit like ring 3 does.
    //  A  the CPU itself, through SYS_WP_TEST's one recoverable kernel
    //     store: it must go through on a writable page and fault on a
    //     PROT_READ mapping, an mprotect'ed page, this program's code, the
    //     shared zero frame and a page shared with a forked child - each
    //     left exactly as it was (and still copy-on-write).
    //  B  every syscall that writes into user memory, with its destination
    //     on the copy-on-write zero frame (an untouched mmap page);
    //  C  the same, on pages shared with the parent, run by the child;
    //  D  the same, run by the parent while the child still shares them.
    //     B-D: the result must be right, the page must have become private
    //     (no longer COW), and the other side - the zero frame, the other
    //     process's copy - must be unchanged.
    //  E  the same calls into read-only pages (a PROT_READ mapping, part 5;
    //     an mprotect'ed page with content, part 6): EFAULT, page unchanged.
    //  F  the zero frame is still all zeros; the kernel is intact (memory,
    //     VMA, fd checkers, free frames back to where they were).
    // Before WP a kernel write that skipped UserCopy could land silently in
    // a frame shared with another process; now it would fault (panic), so
    // B-D also prove every one of these paths resolves COW first. Blocking
    // calls (15 recv, 16 pipe read) are completed later from ANOTHER
    // process's context. Ids: part*100 + call; codes: 1 page not COW
    // before, 2 bad result, 3 bad content, 4 still COW after, 5 not
    // EFAULT, 6 read-only page changed, 7 the other side changed.
    private const int WpCalls = 17;
    private static int wpBad;
    private static int wpChecks;
    private static int wpPrinted;
    private static int wpFirst;
    private static int wpFdR;       // RamFS /TMP/WPR = "HELLO"
    private static int wpFdF;       // FAT README.TXT
    private static int wpPort;
    private static int wpPortPid;   // the process wpPort belongs to
    private static nint wpTmp;       // 64 bytes: pipe pairs, strings, ints
    private static nint wpPathR;
    private static nint wpPathF;
    private static nint wpPathB;
    private static int wpErr;
    private static int wpAux;

    private static void WpFail(int id, int code)
    {
        wpBad = wpBad + 1;
        if (wpFirst == 0)
            wpFirst = id * 10 + code;
        if (wpPrinted < 40)
        {
            if (wpPrinted == 0)
                Console.Write("  F wp (id:code) ");
            wpPrinted = wpPrinted + 1;
            Console.Write(id);
            Console.Write(':');
            Console.Write(code);
            Console.Write(' ');
        }
    }

    private static void WpEq(int id, int got, int want)
    {
        wpChecks = wpChecks + 1;
        if (got != want)
            WpFail(id, 2);
    }

    private static int WpOp(int op, int addr, int value)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_WP_TEST, op, addr, value);
    }

    private static int WpProbe(int addr, int value)
    {
        return WpOp(M12.Abi.SyscallABI.WP_PROBE, addr, value);
    }

    private static int WpIsCow(int addr)
    {
        return WpOp(M12.Abi.SyscallABI.WP_IS_COW, addr, 0);
    }

    // What the first 256 bytes of page k of a fork-shared region hold.
    // lseek64 (call 10) reads its in/out offset from there: keep it 0.
    private static int WpPattern(int k)
    {
        if (k == 10)
            return 0;
        return 0x3C3C3C3C;
    }

    private static void WpFill(int page, int v)
    {
        int i = 0;
        while (i < 256)
        {
            PokeLE32(page + i, v);
            i = i + 4;
        }
    }

    // 1 iff the first 256 bytes of page all hold v (reads only).
    private static int WpSame(int page, int v)
    {
        int i = 0;
        while (i < 256)
        {
            if (PeekLE32(page + i) != v)
                return 0;
            i = i + 4;
        }
        return 1;
    }

    private static void WpWriteInt(int fd, int v)
    {
        PokeLE32(wpTmp + 48, v);
        Sys.FWrite(fd, wpTmp + 48, 4);
    }

    private static int WpReadInt(int fd)
    {
        int got = 0;
        while (got < 4)
        {
            int r = Sys.Read(fd, wpTmp + 52 + got, 4 - got);
            if (r <= 0)
                return -1;
            got = got + r;
        }
        return PeekLE32(wpTmp + 52);
    }

    // Syscall k with dst as its output buffer. Returns its result; wpErr =
    // errno right after it.
    private static int WpCall(int k, int dst)
    {
        int r = -1;
        int self = Sys.GetPid();
        PtArm();
        if (k == 0)
        {
            Sys.Lseek(wpFdR, 0, 0);
            PtArm();
            r = Sys.Read(wpFdR, dst, 5);                          // RamFS read
        }
        else if (k == 1)
        {
            Sys.Lseek(wpFdF, 0, 0);
            PtArm();
            r = Sys.Read(wpFdF, dst, 3);                          // FAT32 read
        }
        else if (k == 2)
            r = Sys.Pipe(dst);                                    // fd pair out
        else if (k == 3)
        {
            if (Sys.Pipe(wpTmp) != 0)
                return -2;
            int pr = PtHighFd(PeekLE32(wpTmp), 8);
            int pw = PtHighFd(PeekLE32(wpTmp + 4), 9);
            PtCopy(Sys.StrPtr("PIPE"), wpTmp + 16, 0);
            Sys.FWrite(pw, wpTmp + 16, 4);
            PtArm();
            r = Sys.Read(pr, dst, 4);                             // pipe read, data ready
            wpErr = Sys.Errno();
            Sys.Close(pr);
            Sys.Close(pw);
            return r;
        }
        else if (k == 4)
            r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_READ, wpPathF, dst, 0);
        else if (k == 5)
            r = Sys.FatReadLen(wpPathF, dst, 3);
        else if (k == 6)
            r = Sys.FatList(dst, 1024);
        else if (k == 7)
            r = Sys.FatListDirPtr(wpPathB, dst, 1024);
        else if (k == 8)
            r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_STAT64, wpPathR, dst, 0);
        else if (k == 9)
            r = Sys.Fstat64(wpFdR, dst);
        else if (k == 10)
            r = Sys.Lseek64(wpFdR, dst, 2);                       // SEEK_END + the 0 at dst
        else if (k == 11)
        {
            Sys.Send(self, 4242);
            PtArm();
            r = Sys.Recv(dst);                                    // sender pid out
        }
        else if (k == 12)
        {
            if (wpPortPid != self)
            {
                wpPort = Sys.PortCreate();
                wpPortPid = self;
            }
            Sys.PortSend(wpPort, 4343);
            PtArm();
            r = Sys.PortRecv(wpPort, dst);
        }
        else if (k == 13)
            r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SIGACTION, 15, 0, dst);   // oldact out
        else if (k == 14)
            r = Sys.GetArg(0, dst, 64);
        else if (k == 15)
        {
            // recv blocks first; a helper's message completes it later
            int h = Sys.Fork();
            if (h == 0)
            {
                Sys.Sleep(30);
                Sys.Send(self, 4444);
                Sys.Exit();
            }
            if (h < 0)
                return -2;
            PtArm();
            r = Sys.Recv(dst);
            wpErr = Sys.Errno();
            Sys.Wait(h);
            wpAux = h;
            return r;
        }
        else if (k == 16)
        {
            // pipe read blocks first; the helper's write fills dst from the
            // helper's context (a store into another address space)
            if (Sys.Pipe(wpTmp) != 0)
                return -2;
            int qr = PtHighFd(PeekLE32(wpTmp), 8);
            int qw = PtHighFd(PeekLE32(wpTmp + 4), 9);
            int h2 = Sys.Fork();
            if (h2 == 0)
            {
                Sys.Close(qr);
                Sys.Sleep(30);
                PtCopy(Sys.StrPtr("WAKE"), wpTmp + 16, 0);
                Sys.FWrite(qw, wpTmp + 16, 4);
                Sys.Exit();
            }
            if (h2 < 0)
                return -2;
            Sys.Close(qw);
            PtArm();
            r = Sys.Read(qr, dst, 4);
            wpErr = Sys.Errno();
            Sys.Close(qr);
            Sys.Wait(h2);
            return r;
        }
        wpErr = Sys.Errno();
        return r;
    }

    // 0 = call k's result r and its output at dst are right, else a code.
    private static int WpVerify(int k, int dst, int r)
    {
        if (k == 0)
        {
            if (r != 5)
                return 2;
            if (PeekByte(dst) != 72 || PeekByte(dst + 4) != 79)     // "HELLO"
                return 3;
        }
        else if (k == 1 || k == 4 || k == 5)
        {
            if (r < 0 || (k != 4 && r != 3))
                return 2;
            if (PeekByte(dst) != 77 || PeekByte(dst + 1) != 49 || PeekByte(dst + 2) != 50)   // "M12"
                return 3;
        }
        else if (k == 2)
        {
            if (r != 0)
                return 2;
            int a = PeekLE32(dst);
            int b = PeekLE32(dst + 4);
            if (a < 0 || b < 0 || a == b)
                return 3;
            Sys.Close(a);
            Sys.Close(b);
        }
        else if (k == 3)
        {
            if (r != 4)
                return 2;
            if (PeekByte(dst) != 80 || PeekByte(dst + 3) != 69)     // "PIPE"
                return 3;
        }
        else if (k == 6 || k == 7 || k == 14)
        {
            if (r < 0)
                return 2;
            if (PeekByte(dst) == 0)
                return 3;
        }
        else if (k == 8 || k == 9 || k == 10)
        {
            if (r != 0)
                return 2;
            if (PeekLE32(dst) != 5 || PeekLE32(dst + 4) != 0)
                return 3;
        }
        else if (k == 11)
        {
            if (r != 4242)
                return 2;
            if (PeekLE32(dst) != Sys.GetPid())
                return 3;
        }
        else if (k == 12)
        {
            if (r != 4343)
                return 2;
        }
        else if (k == 13)
        {
            if (r != 0)
                return 2;
            if (PeekLE32(dst) != 0)                                 // SIG_DFL
                return 3;
        }
        else if (k == 15)
        {
            if (r != 4444)
                return 2;
            if (PeekLE32(dst) != wpAux)
                return 3;
        }
        else if (k == 16)
        {
            if (r != 4)
                return 2;
            if (PeekByte(dst) != 87 || PeekByte(dst + 3) != 69)     // "WAKE"
                return 3;
        }
        return 0;
    }

    // Every call k into page k of region. ro = 0: each page must be COW
    // before and private after. ro = 1: read-only pages holding roFill -
    // EFAULT and unchanged (the calls that consume a message or block are
    // skipped); ro = 2: the same, but every call uses region's one page,
    // refilled with roFill and mprotect'ed read-only before each call (one
    // page: protecting 17 pages one by one would exceed the VMA rows).
    private static void WpRunAll(int part, int region, int ro, int roFill)
    {
        int k = 0;
        while (k < WpCalls)
        {
            int run = 1;
            if (ro != 0 && (k == 11 || k == 12 || k == 15 || k == 16))
                run = 0;
            if (run != 0)
            {
                int dst = region + k * 4096;
                int id = part * 100 + k;
                wpChecks = wpChecks + 1;
                if (ro == 2)
                {
                    dst = region;
                    Sys.Protect(region, Sys.PROT_READ | Sys.PROT_WRITE);
                    WpFill(region, roFill);
                    if (Sys.Protect(region, Sys.PROT_READ) != 0)
                        WpFail(id, 2);
                }
                if (ro != 0)
                {
                    int r = WpCall(k, dst);
                    if (r != -1 || wpErr != 14)
                        WpFail(id, 5);
                    else if (WpSame(dst, roFill) == 0)
                        WpFail(id, 6);
                }
                else
                {
                    if (WpIsCow(dst) != 1)
                        WpFail(id, 1);
                    int r2 = WpCall(k, dst);
                    int c = WpVerify(k, dst, r2);
                    if (c != 0)
                        WpFail(id, c);
                    else if (WpIsCow(dst) != 0)
                        WpFail(id, 4);
                }
            }
            k = k + 1;
        }
    }

    private static void WpCheckPattern(int part, int region)
    {
        int k = 0;
        while (k < WpCalls)
        {
            wpChecks = wpChecks + 1;
            if (WpSame(region + k * 4096, WpPattern(k)) == 0)
                WpFail(part * 100 + 50 + k, 7);
            k = k + 1;
        }
    }

    // Parts C (childSide = 1) and D (0): region's pages hold WpPattern
    // (private frames) and are shared by a fork; one side runs every call
    // into them, the other side's copies must stay as they were.
    private static void WpForkRound(int part, int region, int childSide)
    {
        int k = 0;
        while (k < WpCalls)
        {
            WpFill(region + k * 4096, WpPattern(k));
            k = k + 1;
        }
        if (Sys.Pipe(wpTmp + 32) != 0 || Sys.Pipe(wpTmp + 40) != 0)
        {
            WpFail(part * 100 + 99, 2);
            return;
        }
        int repR = PtHighFd(PeekLE32(wpTmp + 32), 12);
        int repW = PtHighFd(PeekLE32(wpTmp + 36), 13);
        int goR = PtHighFd(PeekLE32(wpTmp + 40), 10);
        int goW = PtHighFd(PeekLE32(wpTmp + 44), 11);
        int pid = Sys.Fork();
        if (pid == 0)
        {
            Sys.Close(repR);
            Sys.Close(goW);
            wpBad = 0;
            wpFirst = 0;
            wpChecks = 0;
            if (childSide != 0)
                WpRunAll(part, region, 0, 0);
            else
            {
                WpReadInt(goR);              // the parent has written its copies
                WpCheckPattern(part, region);
            }
            WpWriteInt(repW, wpBad);
            WpWriteInt(repW, wpFirst);
            WpWriteInt(repW, wpChecks);
            Sys.Exit();
        }
        Sys.Close(repW);
        Sys.Close(goR);
        if (pid < 0)
        {
            WpFail(part * 100 + 98, 2);
            Sys.Close(repR);
            Sys.Close(goW);
            return;
        }
        if (childSide == 0)
        {
            WpRunAll(part, region, 0, 0);
            WpWriteInt(goW, 1);
        }
        int cb = WpReadInt(repR);
        int cf = WpReadInt(repR);
        int cc = WpReadInt(repR);
        Sys.Close(repR);
        Sys.Close(goW);
        Sys.Wait(pid);
        if (cc > 0)
            wpChecks = wpChecks + cc;
        if (cb != 0)
        {
            // the child printed its own; count them here
            if (cb < 0)
                cb = 1;
            wpBad = wpBad + cb;
            if (wpFirst == 0)
                wpFirst = cf;
            if (wpPrinted == 0)
                wpPrinted = 1;
        }
        if (childSide != 0)
            WpCheckPattern(part, region);
    }

    // Part A. Returns how many probes should have faulted.
    private static int WpPartA()
    {
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        int faults = 0;
        int a = Sys.MmapLow(f, rw, Sys.MAP_ANONYMOUS);
        int ro = Sys.MmapLow(f, Sys.PROT_READ, Sys.MAP_ANONYMOUS);
        int z = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
        if (a < 0 || ro < 0 || z < 0)
        {
            WpFail(100, 2);
            return 0;
        }

        // writable private page: the kernel store goes through
        PokeByte(a, 16);
        WpEq(101, WpProbe(a + 1, 0x22), 0);
        WpEq(102, PeekByte(a + 1), 0x22);
        WpEq(103, PeekByte(a), 16);

        // a PROT_READ mapping
        WpEq(111, WpProbe(ro + 8, 0x33), 1);
        WpEq(112, PeekByte(ro + 8), 0);
        faults = faults + 1;

        // mprotect'ed read-only, then writable again
        PokeByte(a + 100, 0x5A);
        WpEq(121, Sys.Protect(a, Sys.PROT_READ), 0);
        WpEq(122, WpProbe(a + 100, 0x66), 1);
        WpEq(123, PeekByte(a + 100), 0x5A);
        WpEq(124, Sys.Protect(a, rw), 0);
        WpEq(125, WpProbe(a + 100, 0x67), 0);
        WpEq(126, PeekByte(a + 100), 0x67);
        faults = faults + 1;

        // untouched anonymous pages: the shared zero frame, copy-on-write.
        // The store must fault - not write the frame every untouched page
        // of every process reads - and leave the page COW.
        WpEq(131, WpIsCow(z), 1);
        WpEq(132, WpProbe(z + 12, 0x44), 1);
        WpEq(133, WpIsCow(z), 1);
        WpEq(134, PeekByte(z + 12), 0);
        WpEq(135, PeekByte(z + f + 12), 0);
        faults = faults + 1;

        // this program's own code (the exit stub)
        int code = Sys.ExitAddr();
        int before = PeekByte(code);
        WpEq(141, WpProbe(code, before ^ 0xFF), 1);
        WpEq(142, PeekByte(code), before);
        faults = faults + 1;

        // a page shared with a forked child: COW on both sides
        PokeByte(a + 200, 0x11);
        if (Sys.Pipe(wpTmp + 32) != 0)
        {
            WpFail(150, 2);
            return faults;
        }
        int repR = PtHighFd(PeekLE32(wpTmp + 32), 12);
        int repW = PtHighFd(PeekLE32(wpTmp + 36), 13);
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(repR);
            int bad = 0;
            if (WpIsCow(a) != 1)
                bad = bad + 1;
            if (WpProbe(a + 200, 0x99) != 1)
                bad = bad + 2;
            if (PeekByte(a + 200) != 0x11)
                bad = bad + 4;
            PokeByte(a + 200, 0x77);          // ring 3 write: the child's own copy
            if (WpIsCow(a) != 0)
                bad = bad + 8;
            if (PeekByte(a + 200) != 0x77)
                bad = bad + 16;
            WpWriteInt(repW, bad);
            Sys.Exit();
        }
        Sys.Close(repW);
        WpEq(151, WpIsCow(a), 1);
        WpEq(152, WpProbe(a + 200, 0x98), 1);
        WpEq(153, PeekByte(a + 200), 0x11);
        WpEq(154, WpReadInt(repR), 0);      // the child's bit mask
        Sys.Close(repR);
        if (c > 0)
            Sys.Wait(c);
        WpEq(155, PeekByte(a + 200), 0x11);
        faults = faults + 2;

        // never kernel memory, never a page the caller does not have
        PtArm();
        WpEq(161, WpProbe(0x100000, 1), -1);
        WpEq(162, Sys.Errno(), 14);
        PtArm();
        WpEq(163, WpProbe(0, 1), -1);
        WpEq(164, Sys.Errno(), 14);
        Sys.Munmap(z, 2 * f);
        PtArm();
        WpEq(165, WpProbe(z, 1), -1);
        WpEq(166, Sys.Errno(), 14);
        PtArm();
        WpEq(167, WpOp(9, a, 0), -1);
        WpEq(168, Sys.Errno(), 22);

        Sys.Munmap(a, f);
        Sys.Munmap(ro, f);
        return faults;
    }

    private static int[]? wpPhase;                   // frames short after each phase (704's diagnosis)

    private static void RunWpTest()
    {
        wpPhase = new int[4];
        wpBad = 0;
        wpChecks = 0;
        wpPrinted = 0;
        wpFirst = 0;
        wpPortPid = -1;
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        if (WpOp(M12.Abi.SyscallABI.WP_STATUS, 0, 0) != 1)
        {
            TestVerdict.Fail();
            return;
        }
        wpTmp = Heap.Alloc(64);
        wpPathR = Heap.Alloc(32);
        wpPathF = Heap.Alloc(32);
        wpPathB = Heap.Alloc(32);
        if (wpTmp == 0 || wpPathR == 0 || wpPathF == 0 || wpPathB == 0)
        {
            TestVerdict.Fail();
            return;
        }
        PtCopy(Sys.StrPtr("/TMP/WPR"), wpPathR, 1);
        PtCopy(Sys.StrPtr("README.TXT"), wpPathF, 1);
        PtCopy(Sys.StrPtr("BIN"), wpPathB, 1);
        Sys.Unlink(wpPathR);
        wpFdR = PtHighFd(Sys.OpenPtr(wpPathR, 6), 14);       // O_RDWR | O_CREAT
        PtCopy(Sys.StrPtr("HELLO"), wpTmp + 16, 0);
        wpFdF = PtHighFd(Sys.OpenPtr(wpPathF, 0), 15);
        if (wpFdR < 0 || wpFdF < 0 || Sys.FWrite(wpFdR, wpTmp + 16, 5) != 5)
        {
            TestVerdict.Fail();
            return;
        }
        int fdTotalBefore = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL);
        int vmaTotalBefore = Sys.VmaInfo(Sys.VMA_TOTAL);
        int probeFaultsBefore = WpOp(M12.Abi.SyscallABI.WP_PROBE_FAULTS, 0, 0);

        // A
        int faults = WpPartA();
        WpEq(171, WpOp(M12.Abi.SyscallABI.WP_PROBE_FAULTS, 0, 0) - probeFaultsBefore, faults);

        int sentinel = Sys.MmapLow(f, rw, Sys.MAP_ANONYMOUS);  // never touched
        int region = Sys.MmapLow(WpCalls * f, rw, Sys.MAP_ANONYMOUS);
        if (sentinel < 0 || region < 0)
        {
            TestVerdict.Fail();
            return;
        }
        // a warm-up round first, not measured: what the kernel makes once on
        // first use and keeps (a grown table, a page-table frame) is not a
        // loss - run early in a boot the measured fork rounds saw 3 frames go
        // and failed 704 (a second `test wp` in the same boot passed); a
        // real leak grows with every round
        int warm = Sys.MmapLow(WpCalls * f, rw, Sys.MAP_ANONYMOUS);
        if (warm > 0)
        {
            int checks0 = wpChecks;
            int bad0 = wpBad;
            WpRunAll(2, warm, 0, 0);
            WpForkRound(3, warm, 1);                            // the first fork rounds of a boot grow tables once (3 frames)
            WpForkRound(4, warm, 0);
            Sys.Munmap(warm, WpCalls * f);
            wpChecks = checks0;                                 // the warm-up's results do not count
            wpBad = bad0;
        }
        int freeBefore = Sys.MemFree();
        int tablesBefore = WpOp(M12.Abi.SyscallABI.WP_TABLE_FRAMES, 0, 0);

        // B: destinations on the zero frame
        WpRunAll(2, region, 0, 0);
        Sys.Munmap(region, WpCalls * f);
        wpPhase[0] = freeBefore - Sys.MemFree();

        // C, D: destinations shared with a forked process
        region = Sys.MmapLow(WpCalls * f, rw, Sys.MAP_ANONYMOUS);
        WpForkRound(3, region, 1);
        wpPhase[1] = freeBefore - Sys.MemFree();
        WpForkRound(4, region, 0);
        Sys.Munmap(region, WpCalls * f);
        wpPhase[2] = freeBefore - Sys.MemFree();

        // E: read-only destinations - a PROT_READ mapping (the zero frame,
        // read-only) and an mprotect'ed page with content
        region = Sys.MmapLow(WpCalls * f, Sys.PROT_READ, Sys.MAP_ANONYMOUS);
        WpRunAll(5, region, 1, 0);
        Sys.Munmap(region, WpCalls * f);
        region = Sys.MmapLow(f, rw, Sys.MAP_ANONYMOUS);
        WpRunAll(6, region, 2, 0x77777777);
        Sys.Munmap(region, f);
        wpPhase[3] = freeBefore - Sys.MemFree();

        // F (ids 7xx): the zero frame is still zero, and still shared
        WpEq(701, WpIsCow(sentinel), 1);
        WpEq(702, WpSame(sentinel, 0), 1);
        WpEq(703, WpSame(sentinel + 2048, 0), 1);
        int freeNow = Sys.MemFree();
        Sys.Sleep(30);                                          // deferred frees (a kernel stack: the next tick)
        int freeAfter = Sys.MemFree();
        // page tables a new range needed stay until exit (munmap keeps them):
        // counted apart - every other frame must be back
        int tablesMade = WpOp(M12.Abi.SyscallABI.WP_TABLE_FRAMES, 0, 0) - tablesBefore;
        WpEq(704, freeAfter + tablesMade, freeBefore);
        if (freeAfter + tablesMade != freeBefore)
        {
            Console.Write(" wp: free frames before ");
            Console.Write(freeBefore);
            Console.Write(", right after ");
            Console.Write(freeNow);
            Console.Write(", a tick later ");
            Console.Write(freeAfter);
            Console.Write(", page tables made ");
            Console.Write(tablesMade);
            Console.Write(" - phases B ");
            Console.Write(wpPhase[0]);
            Console.Write(" C ");
            Console.Write(wpPhase[1]);
            Console.Write(" D ");
            Console.Write(wpPhase[2]);
            Console.Write(" E ");
            Console.WriteLine(wpPhase[3]);
        }
        Sys.Munmap(sentinel, f);

        Sys.Close(wpFdR);
        Sys.Close(wpFdF);
        Sys.Unlink(wpPathR);
        WpEq(705, Sys.MemVerify(), 0);
        WpEq(706, Sys.VmaInfo(Sys.VMA_VERIFY), 0);
        WpEq(707, Sys.VmaInfo(Sys.VMA_TOTAL), vmaTotalBefore);
        WpEq(708, Sys.FdInfo(0, Sys.FD_VERIFY), 0);
        WpEq(709, Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL), fdTotalBefore);

        if (wpBad == 0)
        {
            Console.Write(" wp (CR0.WP=1; ");
            Console.Write(faults);
            Console.Write(" kernel stores into read-only/COW/code pages faulted; ");
            Console.Write(WpCalls);
            Console.Write(" writing syscalls x zero-frame/child/parent COW + read-only: ");
            Console.Write(wpChecks);
            Console.WriteLine(" checks; zero frame + kernel intact)");
            TestVerdict.Pass();
        }
        else
        {
            Console.WriteLine();
            Console.Write(" wp: ");
            Console.Write(wpBad);
            Console.Write(" of ");
            Console.Write(wpChecks);
            Console.Write(" checks failed, first ");
            Console.Write(wpFirst);
            Console.WriteLine();
            TestVerdict.Fail();
        }
    }

    // ---- test uaccess ----
    // copy_from_user / copy_to_user semantics, with NO validation in front
    // (SYS_UACCESS_TEST calls UserCopy directly): exactly the state of a
    // syscall whose early checks went stale before it copied (TOCTOU - a
    // page unmapped, made read-only, still shared). The copy alone must be
    // right: data in/out, EFAULT, a COW split done by the fault handler -
    // never a kernel fault, never kernel memory.
    //  1xx copy_to_user   2xx copy_from_user   3xx strings
    //  4xx the fault handler's fixup count matches exactly the accesses
    //      that passed the range check and then faulted
    //  5xx path arguments copied in at the syscall boundary
    //  6xx the kernel is intact
    private static int uaBad;
    private static int uaChecks;
    private static int uaPrinted;

    private static void UaEq(int id, int got, int want)
    {
        uaChecks = uaChecks + 1;
        if (got != want)
        {
            uaBad = uaBad + 1;
            if (uaPrinted < 40)
            {
                if (uaPrinted == 0)
                    Console.Write("  F uaccess (id:got/want) ");
                uaPrinted = uaPrinted + 1;
                Console.Write(id);
                Console.Write(':');
                Console.Write(got);
                Console.Write('/');
                Console.Write(want);
                Console.Write(' ');
            }
        }
    }

    private static int UaOp(int op, nint addr, int len)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_UACCESS_TEST, op, addr, len);
    }

    // -1 with errno EFAULT -> 1, anything else -> 0.
    private static int UaIsFault(int r)
    {
        if (r == -1 && Sys.Errno() == 14)
            return 1;
        return 0;
    }

    // Sum of the n bytes at p (reads only).
    private static int UaSum(int p, int n)
    {
        int s = 0;
        int i = 0;
        while (i < n)
        {
            s = s + PeekByte(p + i);
            i = i + 1;
        }
        return s;
    }

    private static void RunUaccessTest()
    {
        uaBad = 0;
        uaChecks = 0;
        uaPrinted = 0;
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        nint buf = Heap.Alloc(64);
        nint pth = Heap.Alloc(32);
        nint po = Heap.Alloc(32);
        nint pn = Heap.Alloc(32);
        wpTmp0();
        int faultsBefore = UaOp(M12.Abi.SyscallABI.UA_FAULTS, 0, 0);   // first call: allocates the kernel test buffer
        TouchHeap();                                        // (see TouchHeap: its first touches are not the kernel's)
        // The file servers warmed up first: the 5xx section's file calls,
        // once, on names of their own. In a fresh boot their first ones take
        // ~40 frames for the servers' own caches and heaps - counted below as
        // the kernel's when `test uaccess` ran first (it passed when it ran
        // after other file tests: `test all`).
        {
            nint wa = Sys.StrPtr("UAW.TXT");
            nint wb = Sys.StrPtr("UAX.TXT");
            Sys.FatDelete(wa);
            Sys.FatDelete(wb);
            Sys.FatWriteFile(wa, buf, 3);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RENAME, wa, wb, 0);
            Sys.FatReadLen(wb, buf + 16, 3);
            Sys.StatMode(wb);
            Sys.FatDelete(wb);
            nint wt = Sys.StrPtr("/TMP/UAW");                // and RamFS's (/TMP: 5xx's file)
            Sys.Unlink(wt);
            int wfd = Sys.OpenPtr(wt, 6);
            if (wfd >= 0)
            {
                Sys.FWrite(wfd, buf, 3);
                Sys.Close(wfd);
            }
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_STAT, wt, 0, 0);
            Sys.Unlink(wt);
            // a pipe and a forked child (1xx): the servers' first ones took
            // 2 frames in a fresh boot (604 got/want 1605884/1605886)
            if (Sys.Pipe(wpTmp0()) == 0)
            {
                int wr = PeekLE32(wpTmp0());
                int ww = PeekLE32(wpTmp0() + 4);
                int wc = Sys.Fork();
                if (wc == 0)
                {
                    Sys.Close(wr);
                    WpWriteInt(ww, 0);
                    Sys.Exit();
                }
                Sys.Close(ww);
                WpReadInt(wr);
                Sys.Close(wr);
                if (wc > 0)
                    Sys.Wait(wc);
            }
        }
        int freeBefore = Sys.MemFree();                     // everything below is given back at the end
        int a = Sys.MmapLow(f, rw, Sys.MAP_ANONYMOUS);         // private, written
        int ro = Sys.MmapLow(f, Sys.PROT_READ, Sys.MAP_ANONYMOUS);
        int z = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);     // untouched: zero frame, COW
        int two = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);   // [page][hole]
        int gone = Sys.MmapLow(f, rw, Sys.MAP_ANONYMOUS);      // valid, then unmapped
        if (a < 0 || ro < 0 || z < 0 || two < 0 || gone < 0 || buf == 0 || pth == 0 || po == 0 || pn == 0)
        {
            TestVerdict.Fail();
            return;
        }
        PokeByte(a, 1);
        PokeByte(two, 1);
        PokeByte(gone, 1);
        Sys.Munmap(two + f, f);
        Sys.Munmap(gone, f);                                // a stale pointer now
        int code = Sys.ExitAddr();
        int codeSum = UaSum(code, 4);
        int kernel = 0x100000;                              // kernel image
        int aboveImage = 0x27F00000;                        // image window, above any image: kernel pages
        int expectFaults = 0;

        // ---- 1xx copy_to_user (0xA5 bytes) ----
        UaEq(101, UaOp(M12.Abi.SyscallABI.UA_COPY_TO, a, 64), 0);
        UaEq(102, UaSum(a, 64), 64 * 0xA5);
        PtArm();
        UaEq(103, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_TO, ro, 16)), 1);   // read-only: CR0.WP faults it
        UaEq(104, UaSum(ro, 16), 0);
        expectFaults = expectFaults + 1;
        // untouched page = the shared zero frame: no pre-resolve any more,
        // the fault handler splits it inside the copy
        UaEq(105, WpIsCow(z), 1);
        UaEq(106, UaOp(M12.Abi.SyscallABI.UA_COPY_TO, z, 32), 0);
        UaEq(107, UaSum(z, 32), 32 * 0xA5);
        UaEq(108, WpIsCow(z), 0);
        UaEq(109, WpIsCow(z + f), 1);                       // the next page: still shared
        UaEq(110, UaSum(z + f, 32), 0);                     // and the zero frame still zero
        PtArm();
        UaEq(111, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_TO, two + f - 8, 16)), 1);  // runs into the hole
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(112, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_TO, gone, 8)), 1);           // unmapped since
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(113, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_TO, kernel, 8)), 1);         // range check
        PtArm();
        UaEq(114, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_TO, aboveImage, 8)), 1);     // range check
        PtArm();
        UaEq(115, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_TO, code, 4)), 1);           // code: read-only
        UaEq(116, UaSum(code, 4), codeSum);
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(117, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_TO, 0, 4)), 1);
        // a page shared with a forked child: the child's copy splits, the
        // parent's stays as it was
        PokeByte(a + 1000, 0x11);
        if (Sys.Pipe(wpTmp0()) == 0)
        {
            int repR = PtHighFd(PeekLE32(wpTmp0()), 12);
            int repW = PtHighFd(PeekLE32(wpTmp0() + 4), 13);
            int c = Sys.Fork();
            if (c == 0)
            {
                Sys.Close(repR);
                int bad = 0;
                if (WpIsCow(a) != 1)
                    bad = bad + 1;
                if (UaOp(M12.Abi.SyscallABI.UA_COPY_TO, a + 1000, 4) != 0)
                    bad = bad + 2;
                if (PeekByte(a + 1000) != 0xA5)
                    bad = bad + 4;
                if (WpIsCow(a) != 0)
                    bad = bad + 8;
                WpWriteInt(repW, bad);
                Sys.Exit();
            }
            Sys.Close(repW);
            UaEq(118, WpReadInt(repR), 0);
            Sys.Close(repR);
            if (c > 0)
                Sys.Wait(c);
            UaEq(119, PeekByte(a + 1000), 0x11);
        }
        else
            UaEq(118, -1, 0);
        // ---- 2xx copy_from_user ----
        UaEq(201, UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, a, 64), 64 * 0xA5);
        UaEq(202, UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, ro, 16), 0);           // readable
        UaEq(203, UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, code, 4), codeSum);
        UaEq(204, UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, z + f, 16), 0);         // zero frame: read, no split
        UaEq(205, WpIsCow(z + f), 1);
        PtArm();
        UaEq(206, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, two + f - 8, 16)), 1);
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(207, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, gone, 8)), 1);
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(208, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, kernel, 8)), 1);
        PtArm();
        UaEq(209, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_COPY_FROM, aboveImage, 8)), 1);

        // ---- 3xx strings ----
        PtCopy(Sys.StrPtr("hello"), buf, 1);
        UaEq(301, UaOp(M12.Abi.SyscallABI.UA_STRLEN, buf, 0), 5);
        UaEq(302, UaOp(M12.Abi.SyscallABI.UA_STRCPY, buf, 0), 5);
        PtCopy(Sys.StrPtr("edge"), two + f - 5, 1);         // NUL = the page's last byte
        UaEq(303, UaOp(M12.Abi.SyscallABI.UA_STRLEN, two + f - 5, 0), 4);
        PtCopy(Sys.StrPtr("noend"), two + f - 5, 0);        // no NUL before the hole
        PtArm();
        UaEq(304, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_STRLEN, two + f - 5, 0)), 1);
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(305, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_STRCPY, two + f - 5, 0)), 1);
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(306, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_STRLEN, gone, 0)), 1);
        expectFaults = expectFaults + 1;
        PtArm();
        UaEq(307, UaIsFault(UaOp(M12.Abi.SyscallABI.UA_STRLEN, kernel, 0)), 1);
        int k = 0;
        while (k < 100)
        {
            PokeByte(two + k, 66);                          // 100 x 'B', then NUL
            k = k + 1;
        }
        PokeByte(two + 100, 0);
        UaEq(308, UaOp(M12.Abi.SyscallABI.UA_STRCPY, two, 0), -2);   // > 64: too long
        UaEq(309, UaOp(M12.Abi.SyscallABI.UA_STRLEN, two, 0), 100);
        // ---- 4xx exactly the expected accesses went through the fixup ----
        UaEq(401, UaOp(M12.Abi.SyscallABI.UA_FAULTS, 0, 0) - faultsBefore, expectFaults);

        // ---- 5xx path arguments: copied in once at the syscall boundary ----
        PtCopy(Sys.StrPtr("/TMP/UAP"), pth, 1);
        Sys.Unlink(pth);
        int fd = PtHighFd(Sys.OpenPtr(pth, 6), 12);
        PtCopy(Sys.StrPtr("abc"), buf, 0);
        UaEq(501, Sys.FWrite(fd, buf, 3), 3);
        Sys.Close(fd);
        PtCopy(Sys.StrPtr("/TMP/UAP"), two + f - 9, 1);     // path ends at the page's last byte
        UaEq(502, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_STAT, two + f - 9, 0, 0), 3);
        PtCopy(Sys.StrPtr("/TMP/UAPX"), two + f - 9, 0);    // no NUL before the hole
        PtArm();
        UaEq(503, UaIsFault(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_STAT, two + f - 9, 0, 0)), 1);
        PtArm();
        UaEq(504, UaIsFault(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_STAT, kernel, 0, 0)), 1);
        // longer than UserAccess.MaxStringLen (4096 incl. NUL): EFAULT
        int big = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
        if (big > 0)
        {
            k = 0;
            while (k < 4200)
            {
                PokeByte(big + k, 65);
                k = k + 1;
            }
            PokeByte(big + 4200, 0);
            PtArm();
            UaEq(505, UaIsFault(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_STAT, big, 0, 0)), 1);
            Sys.Munmap(big, 2 * f);
        }        // two path arguments in one call (two kernel buffers)
        PtCopy(Sys.StrPtr("UAR.TXT"), po, 1);
        PtCopy(Sys.StrPtr("UAS.TXT"), pn, 1);
        Sys.FatDelete(po);
        Sys.FatDelete(pn);
        Sys.FatWriteFile(po, buf, 3);
        UaEq(506, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RENAME, po, pn, 0), 0);
        UaEq(507, Sys.FatReadLen(pn, buf + 16, 3), 3);
        UaEq(508, Sys.FatDelete(pn), 0);
        Sys.Unlink(pth);
        // ---- 6xx the kernel is intact ----
        Sys.Munmap(a, f);
        Sys.Munmap(ro, f);
        Sys.Munmap(z, 2 * f);
        Sys.Munmap(two, f);
        UaEq(601, Sys.MemVerify(), 0);
        UaEq(602, Sys.VmaInfo(Sys.VMA_VERIFY), 0);
        UaEq(603, Sys.FdInfo(0, Sys.FD_VERIFY), 0);
        UaEq(604, Sys.MemFree(), freeBefore);
        Heap.Free(buf);
        Heap.Free(pth);
        Heap.Free(po);
        Heap.Free(pn);

        if (uaBad == 0)
        {
            Console.Write(" uaccess (copy_to/from_user + strings with no checks in front: COW split in the fault handler, ");
            Console.Write(expectFaults);
            Console.Write(" stale/read-only/hole accesses -> EFAULT via the fixup, kernel + above-image pointers refused by the window check; paths copied in once; ");
            Console.Write(uaChecks);
            Console.WriteLine(" checks; kernel intact)");
            TestVerdict.Pass();
        }
        else
        {
            Console.WriteLine();
            Console.Write(" uaccess: ");
            Console.Write(uaBad);
            Console.Write(" of ");
            Console.Write(uaChecks);
            Console.WriteLine(" checks failed");
            TestVerdict.Fail();
        }
    }

    // ---- test frames ----
    // The physical frame allocator's hard invariants (Memory.cs, ownership
    // contract I1-I7):
    //  1  the in-kernel self-test: every legal op, and every misuse - double
    //     release, double rollback free, retain of a free frame, rollback
    //     free of a shared frame, ops on a Reserved frame / bad address,
    //     refcount overflow, a write into a freed frame - refused, counted,
    //     nothing else changed (13 refused, allocator left as found);
    //  2  no REAL misuse since boot (FrameBugs == 0 - every test before this
    //     one included), and Memory.Verify clean;
    //  3  churn: 200 x mmap 8 pages, write, mprotect, fork, child writes
    //     half (COW split) + its own mmap/munmap, parent writes one, wait,
    //     munmap - Verify every 50 rounds (bitmap/refcount/poison, refcount
    //     == user PTEs, no writable mapping of a shared frame), and at the
    //     end the free-frame count back to the start, still no misuse.
    private static int frBad;
    private static int frChecks;

    private static void FrEq(int id, int got, int want)
    {
        frChecks = frChecks + 1;
        if (got != want)
        {
            frBad = frBad + 1;
            Console.Write("  F frames ");
            Console.Write(id);
            Console.Write(": got ");
            Console.Write(got);
            Console.Write(" want ");
            Console.Write(want);
            Console.WriteLine();
        }
    }

    private static int FrOp(int op)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FRAME_TEST, op, 0, 0);
    }

    private static void FrRound(int f, int rw, int round)
    {
        int m = Sys.MmapLow(8 * f, rw, Sys.MAP_ANONYMOUS);
        if (m < 0)
        {
            FrEq(300 + round, m, 0);
            return;
        }
        int p = 0;
        while (p < 8)
        {
            PokeLE32(m + p * f, 0x100 + p + round);
            p = p + 1;
        }
        if (round % 3 == 0)
        {
            Sys.Protect(m + f, Sys.PROT_READ);
            Sys.Protect(m + f, rw);
        }
        int c = Sys.Fork();
        if (c == 0)
        {
            p = 0;
            while (p < 4)
            {
                PokeLE32(m + p * f + 8, p);                 // COW split
                p = p + 1;
            }
            int sum = 0;
            p = 4;
            while (p < 8)
            {
                sum = sum + PeekLE32(m + p * f);           // still shared
                p = p + 1;
            }
            int own = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
            if (own > 0)
            {
                PokeLE32(own, sum);
                Sys.Munmap(own, 2 * f);
            }
            Sys.Exit();
        }
        if (c > 0)
        {
            PokeLE32(m + 5 * f + 16, round);                // the parent's own split
            Sys.Wait(c);
        }
        Sys.Munmap(m, 8 * f);
    }

    private static void RunFramesTest()
    {
        frBad = 0;
        frChecks = 0;
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;

        // 1
        FrEq(101, FrOp(M12.Abi.SyscallABI.FT_SELFTEST), 0);
        FrEq(102, FrOp(M12.Abi.SyscallABI.FT_REFUSED), 13);
        // 2
        FrEq(201, FrOp(M12.Abi.SyscallABI.FT_BUGS), 0);
        if (FrOp(M12.Abi.SyscallABI.FT_BUGS) != 0)
        {
            Console.Write(" last misuse: kind=");
            Console.Write(FrOp(M12.Abi.SyscallABI.FT_LAST));
            Console.WriteLine(" phys=0x{0:X}", (long)FrOp(M12.Abi.SyscallABI.FT_LAST_PHYS));
        }
        FrEq(202, Sys.MemVerify(), 0);
        // the allocator hands out RAM only: no free frame outside the memory
        // map's available regions (its gaps reserved - the PCI hole)
        FrEq(203, FrOp(M12.Abi.SyscallABI.FT_OUTSIDE_RAM), 0);

        // 3 (round 0 warms up this process's own stack/heap COW state)
        FrRound(f, rw, 0);
        int before = FrOp(M12.Abi.SyscallABI.FT_FREE);
        int round = 1;
        while (round <= 200)
        {
            FrRound(f, rw, round);
            if (round % 50 == 0)
                FrEq(400 + round / 50, Sys.MemVerify(), 0);
            round = round + 1;
        }
        int after = FrOp(M12.Abi.SyscallABI.FT_FREE);
        FrEq(501, after, before);
        FrEq(502, FrOp(M12.Abi.SyscallABI.FT_BUGS), 0);
        FrEq(503, Sys.MemVerify(), 0);

        if (frBad == 0)
        {
            Console.Write(" frames (self-test: 13 misuses refused - double free/release, retain-free, free-shared, reserved, bad address, overflow, use-after-free; 0 real misuse since boot; 200 fork/COW/munmap rounds, Verify clean, free frames ");
            Console.Write(before);
            Console.Write(" -> ");
            Console.Write(after);
            Console.WriteLine(")");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" frames: ");
            Console.Write(frBad);
            Console.Write(" of ");
            Console.Write(frChecks);
            Console.WriteLine(" checks failed");
            TestVerdict.Fail();
        }
    }

    // 64 bytes of scratch shared with test wp's helpers (pipe pairs, ints).
    private static nint wpTmp0()
    {
        if (wpTmp == 0)
            wpTmp = Heap.Alloc(64);
        return wpTmp;
    }

    // ---- test arith ----
    // The arithmetic cases the shared suite (ArithTest, `test compiler`)
    // cannot contain, because on x64 they raise #DE instead of producing a
    // value (the CLR turns them into OverflowException/DivideByZero-
    // Exception; M12 has no managed arithmetic exceptions, so the process
    // is killed with SIGFPE): MIN / -1, MIN % -1, x / 0, x % 0 for int and
    // long, and x / 0, x % 0 for uint and ulong. Each runs in a forked child
    // with runtime operands; the child must die with status 136 (128 +
    // SIGFPE) - never return a value, never take the kernel down - and the
    // parent then checks the kernel's own consistency checkers.
    private static long ArV(int k)
    {
        if (k == 0) return 0;
        if (k == 1) return -1;
        if (k == 2) return int.MinValue;
        if (k == 3) return long.MinValue;
        return 7;
    }

    // Case c: the trapping operation (0..15; 12..15 are exceptions, not traps). Returns its value - only
    // reached if the CPU did NOT trap.
    private static long ArOp(int c)
    {
        int i7 = (int)ArV(4);
        long l7 = ArV(4);
        if (c == 0) return (int)ArV(2) / (int)ArV(1);   // INT_MIN / -1
        if (c == 1) return (int)ArV(2) % (int)ArV(1);   // INT_MIN % -1
        if (c == 2) return i7 / (int)ArV(0);            // int / 0
        if (c == 3) return i7 % (int)ArV(0);            // int % 0
        if (c == 4) return ArV(3) / ArV(1);             // LONG_MIN / -1
        if (c == 5) return ArV(3) % ArV(1);             // LONG_MIN % -1
        if (c == 6) return l7 / ArV(0);                 // long / 0
        if (c == 7) return l7 % ArV(0);                 // long % 0
        if (c == 8) return (uint)i7 / (uint)ArV(0);     // uint / 0
        if (c == 9) return (uint)i7 % (uint)ArV(0);     // uint % 0
        if (c == 10) return (long)((ulong)l7 / (ulong)ArV(0));  // ulong / 0
        if (c == 11) return (long)((ulong)l7 % (ulong)ArV(0));  // ulong % 0
        // uncaught runtime exceptions: status 134, not 0
        if (c == 12) return ArArray(0)![0];             // null array load: a page fault (no try anywhere: SIGSEGV)
        if (c == 13) return ArArray(4)![(int)ArV(4)];   // index 7 of 4: IndexOutOfRangeException
        if (c == 14) return new int[(int)ArV(1)].Length;    // new int[-1]: OverflowException
        return ArBox(0)!.Get();                         // a call on null: NullReferenceException (explicit check)
    }

    private sealed class ArHolder
    {
        public long Value = 5;

        public long Get()
        {
            return Value;
        }
    }

    private static int[]? ArArray(int n)
    {
        if (n == 0)
            return null;
        return new int[n];
    }

    private static ArHolder? ArBox(int n)
    {
        if (n == 0)
            return null;
        return new ArHolder();
    }

    private static void RunArithTest()
    {
        int bad = 0;
        int firstBad = -1;
        int firstStatus = 0;
        int c = 0;
        while (c < 16)
        {
            int pid = Sys.Fork();
            if (pid == 0)
            {
                long v = ArOp(c);
                if (v == 123456789)
                    Console.Write("?");               // keeps v used
                Sys.Exit();                       // did not trap: status 0
            }
            int st = -1;
            if (pid > 0 && Sys.Wait(pid) == pid)
                st = Sys.WaitStatus();
            // MinValue / -1 and % -1 (cases 0, 1, 4, 5) throw OverflowException
            // as in .NET (the compiler checks a -1 divisor before idiv), which
            // is uncaught here: status 134. A zero divisor still traps: #DE,
            // 128 + SIGFPE = 136.
            int want = 136;
            if (c == 0 || c == 1 || c == 4 || c == 5)
                want = 134;
            // a call on null, an index out of range, a negative array
            // size: uncaught exceptions as well - 134. They used to exit 0
            // (= passed) through m12_rt_null_fail / bounds_fail / array_size_fail.
            if (c >= 13)
                want = 134;
            // a null array load is a hardware fault; with no try block in the
            // process there is no fault bridge: 128 + SIGSEGV = 139
            if (c == 12)
                want = 139;
            if (st != want)
            {
                bad = bad + 1;
                if (firstBad < 0)
                {
                    firstBad = c;
                    firstStatus = st;
                }
            }
            c = c + 1;
        }
        // the kernel survived the twelve #DE kills and four exception exits intact
        int k = Sys.MemVerify() + Sys.WaitQCheck() + Sys.SchedVerify(0)
            + Sys.FdInfo(0, Sys.FD_VERIFY) + Sys.VmaInfo(Sys.VMA_VERIFY);
        if (bad == 0 && k == 0)
            TestVerdict.Pass();
        else
        {
            Console.Write(" arith: case=");
            Console.Write(firstBad);
            Console.Write(" status=");
            Console.Write(firstStatus);
            Console.Write(" bad=");
            Console.Write(bad);
            Console.Write(" kernelchecks=");
            Console.Write(k);
            Console.WriteLine();
            TestVerdict.Fail();
        }
    }

    // ---- test opt ----
    // Optimizer ON/OFF equivalence. BIN/CTEST.ELF and BIN/CTEST0.ELF are the
    // SAME compiler suites (CT.RunAll: arithmetic, ABI matrix, exceptions,
    // the 60 random OptFuzzTest functions, ...) compiled by M12AOT with the
    // optimizer on (-O1: SSA, ConstProp, CopyProp, CSE, DceLocals,
    // StrengthReduction) and off (-O0). Each runs in a child whose stdout
    // is a pipe; the two outputs must be identical byte for byte and both
    // must exit with status 0. Any difference is an optimizer bug - the
    // first differing line of each is printed.
    private static int optStatus;

    // Run `path` with its stdout captured into buf (up to cap bytes);
    // returns the byte count (-1 if it could not be started).
    private static int OptRun(string path, nint buf, int cap)
    {
        optStatus = -1;
        nint pair = Heap.Alloc(8);
        if (pair == 0 || Sys.Pipe(pair) != 0)
            return -1;
        int r = PeekLE32(pair);
        int w = PeekLE32(pair + 4);
        Heap.Free(pair);
        int pid = Sys.Fork();
        if (pid == 0)
        {
            // stdout = the pipe's write end, then become the program
            if (w != 1)
            {
                Sys.Dup2(w, 1);
                Sys.Close(w);
            }
            if (r != 1)
                Sys.Close(r);
            Sys.Execve(Heap.Utf8(path), 0);
            Sys.Exit();                       // execve failed
        }
        Sys.Close(w);                         // so the read side sees EOF
        int n = 0;
        if (pid > 0)
        {
            while (n < cap)
            {
                int got = Sys.Read(r, buf + n, cap - n);
                if (got <= 0)
                    break;
                n = n + got;
            }
            if (Sys.Wait(pid) == pid)
                optStatus = Sys.WaitStatus();
        }
        Sys.Close(r);
        if (pid < 0)
            return -1;
        return n;
    }

    // Print the line of buf (length len) that contains offset off.
    private static void OptLine(nint buf, int len, int off)
    {
        int s = off;
        while (s > 0 && PeekByte(buf + s - 1) != 10)
            s = s - 1;
        int e = off;
        while (e < len && PeekByte(buf + e) != 10)
            e = e + 1;
        Console.Write("    | ");
        int i = s;
        while (i < e && i < s + 70)
        {
            Console.Write((char)(PeekByte(buf + i)));
            i = i + 1;
        }
        Console.WriteLine();
    }

    private static void RunOptTest()
    {
        // built without the -O0 copy (vmtest.sh --no-o0): nothing to compare with
        int there = Sys.Open("BIN/CTEST0.ELF", 0);
        if (there < 0)
        {
            TestVerdict.Skip("opt: no BIN/CTEST0.ELF on this disk (built without the -O0 copy: build/vmtest.sh --no-o0)");
            return;
        }
        Sys.Close(there);
        int cap = 16384;
        nint b1 = Heap.Alloc(cap);
        nint b0 = Heap.Alloc(cap);
        if (b1 == 0 || b0 == 0)
        {
            TestVerdict.Fail();
            return;
        }
        int n1 = OptRun("BIN/CTEST.ELF", b1, cap);
        int s1 = optStatus;
        int n0 = OptRun("BIN/CTEST0.ELF", b0, cap);
        int s0 = optStatus;

        int diff = -1;
        int i = 0;
        while (i < n1 && i < n0 && diff < 0)
        {
            if (PeekByte(b1 + i) != PeekByte(b0 + i))
                diff = i;
            i = i + 1;
        }
        if (diff < 0 && n1 != n0)
            diff = i;

        if (n1 > 0 && n0 > 0 && n1 < cap && diff < 0 && s1 == 0 && s0 == 0)
        {
            Console.Write(" opt (CTEST.ELF -O1 and CTEST0.ELF -O0: identical output, ");
            Console.Write(n1);
            Console.WriteLine(" bytes, both exit 0)");
            OptLine(b1, n1, n1 - 2);          // the summary line both printed
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" opt: -O1 ");
            Console.Write(n1);
            Console.Write(" bytes status ");
            Console.Write(s1);
            Console.Write(", -O0 ");
            Console.Write(n0);
            Console.Write(" bytes status ");
            Console.Write(s0);
            if (diff >= 0)
            {
                Console.Write(", first difference at byte ");
                Console.Write(diff);
                Console.WriteLine();
                Console.WriteLine("  -O1:");
                if (n1 > 0)
                    OptLine(b1, n1, diff);
                Console.WriteLine("  -O0:");
                if (n0 > 0)
                    OptLine(b0, n0, diff);
            }
            else
                Console.WriteLine();
            TestVerdict.Fail();
        }
        Heap.Free(b1);
        Heap.Free(b0);
    }

    // ---- test fdlife ----
    // Exact fd-lifetime accounting, step by step, via SYS_FD_INFO (the
    // kernel's own counters) and VFS.VerifyFds (recounts every reference
    // from scratch after each step - FD_VERIFY must stay 0):
    //   1xx file: open -> dup2 -> fork -> close parent -> close child ->
    //       exit -> wait. OFD refcount 1,2,4,3,2,1 - and the shared OFD is
    //       proven by the file offset: the child's write moves ours.
    //   2xx pipe: fork -> close read (parent) -> close read (child) ->
    //       write. Fork/dup do NOT change the pipe's reader/writer counts
    //       (they count OFDs); only the last read-OFD close does -> EPIPE.
    //   3xx EOF: write end dup2'd + forked; the reader gets EOF only when
    //       the LAST write reference goes away - here the child's exit,
    //       while we are blocked in read.
    //   4xx EPIPE on a writer BLOCKED on a full pipe when the last reader
    //       exits.
    // SIGPIPE is ignored for the test (so EPIPE is a return value) and
    // restored afterwards. Parent and child step in lockstep via mailbox.
    private static int flFailStep;
    private static int flGot;
    private static int flWant;
    private static nint flSb;

    private static void FlCheck(int step, int got, int want)
    {
        if (flFailStep != 0 || got == want)
            return;
        flFailStep = step;
        flGot = got;
        flWant = want;
    }

    private static void FlVerify(int step)
    {
        FlCheck(step, Sys.FdInfo(0, Sys.FD_VERIFY), 0);
    }

    // Child side: first failing child step, or 0.
    private static int FlChild(int step, int got, int want, int bad)
    {
        if (bad != 0 || got == want)
            return bad;
        return step;
    }

    private static int FlRecv()
    {
        int m = -1;
        while (m < 0)
        {
            m = Sys.Recv(flSb);
            if (m < 0)
                Sys.Yield();
        }
        return m;
    }

    private static void RunFdLifeTest()
    {
        flFailStep = 0;
        flSb = Heap.Alloc(4);
        nint buf = Heap.Alloc(128);
        int totalBefore = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL);
        int freeBefore = Sys.MemFree();
        int oldPipe = Sys.Signal(13, Sys.SIG_IGN);

        FlFile(buf);
        if (flFailStep == 0)
            Console.WriteLine("  P file: open/dup2/fork/close/close/exit/wait - OFD refs 1,2,4,3,2,1, shared offset");
        if (flFailStep == 0)
            FlPipeEpipe(buf);
        if (flFailStep == 0)
            Console.WriteLine("  P pipe: fork/close read x2/write - reader count by OFD, EPIPE after last read OFD");
        if (flFailStep == 0)
            FlPipeEof(buf);
        if (flFailStep == 0)
            Console.WriteLine("  P EOF: dup2+fork of the write end, EOF only on the last reference (child exit)");
        if (flFailStep == 0)
            FlBlockedEpipe(buf);
        if (flFailStep == 0)
            Console.WriteLine("  P blocked writer: EPIPE when the last reader exits");

        if (oldPipe >= 0)
            Sys.Signal(13, oldPipe);
        FlCheck(900, Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL), totalBefore);
        FlCheck(901, Sys.WaitQCheck(), 0);
        int delta = freeBefore - Sys.MemFree();
        if (delta < -2 || delta > 2)
            FlCheck(902, delta, 0);
        if (flFailStep == 0)
            TestVerdict.Pass();
        else
        {
            Console.Write(" fdlife: step=");
            Console.Write(flFailStep);
            Console.Write(" got=");
            Console.Write(flGot);
            Console.Write(" want=");
            Console.Write(flWant);
            Console.Write(" errno=");
            Console.Write(Sys.Errno());
            Console.WriteLine("\n  (steps: 1xx file, 2xx pipe/EPIPE, 3xx EOF, 4xx blocked writer, 900 FD INVARIANT since start,");
            Console.WriteLine("   901 waitq, 902 frames; a child failure is reported as got=<child step>; FD INVARIANT lines name the rule)");
            TestVerdict.Fail();
        }
        Heap.Free(buf);
        Heap.Free(flSb);
    }

    // 1xx: open, dup2, fork, close parent, close child, exit, wait.
    private static void FlFile(nint buf)
    {
        int fd = Sys.Open("FDLIFE.TXT", 14);      // O_RDWR|O_CREAT|O_TRUNC
        if (fd < 0)
        {
            FlCheck(100, fd, 0);
            return;
        }
        FlCheck(101, Sys.FdInfo(fd, Sys.FD_REFS), 1);
        FlVerify(102);
        FlCheck(103, Sys.Dup2(fd, 13), 13);
        FlCheck(104, Sys.FdInfo(fd, Sys.FD_REFS), 2);
        FlCheck(105, Sys.FdInfo(13, Sys.FD_OFD), Sys.FdInfo(fd, Sys.FD_OFD));
        FlVerify(106);
        PokeLE32(buf, 0x44434241);                // "ABCD"
        FlCheck(107, Sys.FWrite(fd, buf, 4), 4);
        int me = Sys.GetPid();
        int c = Sys.Fork();
        if (c == 0)
        {
            FlRecv();                             // parent has closed its 13
            int bad = 0;
            bad = FlChild(151, Sys.FdInfo(fd, Sys.FD_REFS), 3, bad);
            Sys.Close(fd);                        // close child
            bad = FlChild(152, Sys.FdInfo(13, Sys.FD_REFS), 2, bad);
            bad = FlChild(153, Sys.FdInfo(fd, Sys.FD_REFS), -1, bad);
            PokeLE32(buf, 0x4645);                // "EF" through the child's 13
            bad = FlChild(154, Sys.FWrite(13, buf, 2), 2, bad);
            bad = FlChild(155, Sys.FdInfo(0, Sys.FD_VERIFY), 0, bad);
            IsSendRetry(me, bad);
            FlRecv();
            Sys.Exit();                           // exit closes the child's 13
        }
        if (c < 0 || flFailStep != 0)
        {
            FlCheck(108, c, 1);
            Sys.Close(13);
            Sys.Close(fd);
            return;
        }
        FlCheck(109, Sys.FdInfo(fd, Sys.FD_REFS), 4);   // fd,13 here + fd,13 in the child
        FlVerify(110);
        Sys.Close(13);                            // close parent
        FlCheck(111, Sys.FdInfo(fd, Sys.FD_REFS), 3);
        FlVerify(112);
        IsSendRetry(c, 1);
        FlCheck(113, FlRecv(), 0);                // the child's own checks
        FlCheck(114, Sys.FdInfo(fd, Sys.FD_REFS), 2);
        FlCheck(115, Sys.Lseek(fd, 0, 1), 6);     // SEEK_CUR: the child's write moved OUR offset
        IsSendRetry(c, 2);
        FlCheck(116, Sys.Wait(c), c);
        FlCheck(117, Sys.FdInfo(fd, Sys.FD_REFS), 1);
        FlVerify(118);
        Sys.Close(fd);
        FlCheck(119, Sys.FdInfo(fd, Sys.FD_REFS), -1);
        FlVerify(120);
        Sys.Unlink(FlPathPtr(buf));
    }

    // "FDLIFE.TXT" as a heap C string (Unlink takes a pointer).
    private static nint FlPathPtr(nint buf)
    {
        PokeLE32(buf, 0x494C4446);                // F D L I
        PokeLE32(buf + 4, 0x542E4546);            // F E . T
        PokeLE32(buf + 8, 0x00005458);            // X T \0 \0
        return buf;
    }

    // 2xx: pipe, fork, close read (parent), close read (child), write.
    private static void FlPipeEpipe(nint buf)
    {
        if (Sys.Pipe(buf) != 0)
        {
            FlCheck(200, -1, 0);
            return;
        }
        int r = PeekLE32(buf);
        int w = PeekLE32(buf + 4);
        FlCheck(201, Sys.FdInfo(r, Sys.FD_REFS), 1);
        FlCheck(202, Sys.FdInfo(w, Sys.FD_PIPE_READERS), 1);
        FlCheck(203, Sys.FdInfo(w, Sys.FD_PIPE_WRITERS), 1);
        int me = Sys.GetPid();
        int c = Sys.Fork();
        if (c == 0)
        {
            FlRecv();                             // parent closed its read end
            int bad = 0;
            bad = FlChild(251, Sys.FdInfo(w, Sys.FD_PIPE_READERS), 1, bad);
            Sys.Close(r);                         // close read (child): the last read OFD ref
            bad = FlChild(252, Sys.FdInfo(w, Sys.FD_PIPE_READERS), 0, bad);
            PokeByte(buf + 64, 121);
            bad = FlChild(253, Sys.FWrite(w, buf + 64, 1), -1, bad);
            bad = FlChild(254, Sys.Errno(), 32, bad);
            IsSendRetry(me, bad);
            FlRecv();
            Sys.Exit();
        }
        FlCheck(204, Sys.FdInfo(r, Sys.FD_REFS), 2);
        FlCheck(205, Sys.FdInfo(w, Sys.FD_PIPE_READERS), 1);   // fork shares the OFD: still 1
        FlCheck(206, Sys.FdInfo(w, Sys.FD_PIPE_WRITERS), 1);
        FlVerify(207);
        Sys.Close(r);                             // close read (parent)
        FlCheck(208, Sys.FdInfo(w, Sys.FD_REFS), 2);
        FlCheck(209, Sys.FdInfo(w, Sys.FD_PIPE_READERS), 1);   // the child's reference keeps it
        PokeByte(buf + 64, 120);
        FlCheck(210, Sys.FWrite(w, buf + 64, 1), 1);           // a reader exists: write works
        FlVerify(211);
        IsSendRetry(c, 1);
        FlCheck(212, FlRecv(), 0);
        FlCheck(213, Sys.FdInfo(w, Sys.FD_PIPE_READERS), 0);
        FlCheck(214, Sys.FWrite(w, buf + 64, 1), -1);          // write: EPIPE, no block, no death
        FlCheck(215, Sys.Errno(), 32);
        IsSendRetry(c, 2);
        FlCheck(216, Sys.Wait(c), c);
        FlCheck(217, Sys.FdInfo(w, Sys.FD_REFS), 1);
        Sys.Close(w);
        FlVerify(218);
    }

    // 3xx: EOF only when the last write reference (dup2 + fork) is gone.
    private static void FlPipeEof(nint buf)
    {
        if (Sys.Pipe(buf) != 0)
        {
            FlCheck(300, -1, 0);
            return;
        }
        int r = PeekLE32(buf);
        int w = PeekLE32(buf + 4);
        FlCheck(301, Sys.Dup2(w, 12), 12);
        FlCheck(302, Sys.FdInfo(r, Sys.FD_PIPE_WRITERS), 1);   // dup2 shares the OFD
        FlCheck(303, Sys.FdInfo(w, Sys.FD_REFS), 2);
        int me = Sys.GetPid();
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(r);
            FlRecv();
            Sys.Sleep(5);
            Sys.Exit();                           // releases the last write references (w, 12)
        }
        FlCheck(304, Sys.FdInfo(w, Sys.FD_REFS), 4);
        Sys.Close(w);
        FlCheck(305, Sys.FdInfo(12, Sys.FD_REFS), 3);
        Sys.Close(12);
        FlCheck(306, Sys.FdInfo(r, Sys.FD_PIPE_WRITERS), 1);   // the child still holds it
        FlVerify(307);
        IsSendRetry(c, 1);
        FlCheck(308, Sys.Read(r, buf + 64, 4), 0);             // blocks until the child exits: EOF
        FlCheck(309, Sys.Wait(c), c);
        FlCheck(310, Sys.FdInfo(r, Sys.FD_PIPE_WRITERS), 0);
        FlCheck(311, Sys.Read(r, buf + 64, 4), 0);             // stays EOF
        Sys.Close(r);
        FlVerify(312);
    }

    // 4xx: a writer blocked on a full pipe gets EPIPE when the last reader exits.
    private static void FlBlockedEpipe(nint buf)
    {
        if (Sys.Pipe(buf) != 0)
        {
            FlCheck(400, -1, 0);
            return;
        }
        int r = PeekLE32(buf);
        int w = PeekLE32(buf + 4);
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(w);
            FlRecv();
            Sys.Sleep(5);
            Sys.Exit();                           // the last read reference goes away
        }
        Sys.Close(r);
        int k = 0;
        while (k < 128)
        {
            PokeByte(buf + k, 0x33);
            k = k + 1;
        }
        int filled = 0;
        while (filled < VFS.PIPE_CAP)                          // the pipe's whole capacity
        {
            int wrote = PsWriteAll(w, buf, 128);
            if (wrote <= 0)
                break;
            filled = filled + wrote;
        }
        FlCheck(401, filled, VFS.PIPE_CAP);                     // full
        IsSendRetry(c, 1);
        FlCheck(402, Sys.FWrite(w, buf, 16), -1);  // blocks (full) until the reader exits
        FlCheck(403, Sys.Errno(), 32);
        FlCheck(404, Sys.Wait(c), c);
        FlCheck(405, Sys.FdInfo(w, Sys.FD_PIPE_READERS), 0);
        Sys.Close(w);
        FlVerify(406);
    }

    // ---- test pipestress ----
    // Phase A (conservation): 3 writers + 1 helper forked by writer 0, 3
    //   readers, one pipe. Random write sizes (partial writes looped),
    //   random read sizes. Every byte is (writer id << 5) | (seq & 31), so
    //   per writer the bytes written (count + checksum) must equal what all
    //   readers together received. Writer 1 switches to a dup2'd fd mid-
    //   stream and closes the original; writer 2 stops at a random point.
    //   Readers must see EOF only after the LAST write end (incl. the dup
    //   and the forked helper's inherited one) is gone.
    // Phase B (ghost waiters - the WaitQueue fix):
    //   B1 reader blocked -> killed -> its pid reused -> writer writes: the
    //      data must stay in the pipe (not copied into the new process's
    //      memory, which also must not be woken);
    //   B2 writer blocked on a full pipe -> killed -> pid reused -> reader
    //      makes room: no bytes may be pulled out of the new process;
    //   B3 two readers blocked, the first killed: the next write goes to
    //      the second.
    // Phase C (random kill churn): 3 writers (some via dup2) + 3 readers;
    //   random victims killed and replaced by fresh forks. C1 ends by
    //   killing all writers -> readers must get EOF; C2 by killing all
    //   readers -> writers must get EPIPE (SIGPIPE ignored).
    // Every phase has a watchdog child (forked before the pipe, so it holds
    // no pipe end) that reports a timeout instead of letting a bug hang the
    // test. After all: pipe slots all free again, wait-queue invariants,
    // no Scheduler.Verify violations, frames +-2.
    private const int PsTimeout = 20000;
    private const int PsRCnt = 1;
    private const int PsRSum = 2;
    private const int PsWCnt = 3;
    private const int PsWSum = 4;
    private const int PsTimeoutMsg = 5;
    private const int PsDoneMsg = 6;
    private const int PsErrMsg = 7;
    private const int PsSentinel = 0x5AFE5AFE;
    // Phase A readers (psPid 0..2). With MAX_PROCESSES 16, 3 readers + 3
    // writers + helper + watchdog did not fit next to `test all`'s runner and
    // the VFS server; at 24 they do.
    private const int PsReadersA = 3;
    private static int psSeed;
    private static nint psBox;
    private static nint psSb;
    private static nint psPair;
    private static nint psBuf;
    private static int psFailCode;
    private static int psForkErr;     // errno of a failed setup fork (phase A)
    private static int psFailVal;
    private static int[] psW;
    private static int[] psWS;
    private static int[] psR;
    private static int[] psRS;
    private static int[] psPid;
    private static int[] psRole;

    private static int PsMsg(int t, int a, int b, int v)
    {
        return (t << 28) | ((a & 15) << 24) | ((b & 15) << 20) | (v & 0xFFFFF);
    }

    private static int PsRand(int bound)
    {
        psSeed = psSeed * 1103515245 + 12345;
        return ((psSeed >> 16) & 0x7FFF) % bound;
    }

    private static void PsFail(int code, int value)
    {
        if (psFailCode != 0)
            return;
        psFailCode = code;
        psFailVal = value;
    }

    private static void RunPipeStress()
    {
        psBox = Heap.Alloc(64);
        psSb = Heap.Alloc(4);
        psPair = Heap.Alloc(8);
        psBuf = Heap.Alloc(128);
        psW = new int[8];
        psWS = new int[8];
        psR = new int[8];
        psRS = new int[8];
        psPid = new int[6];
        psRole = new int[6];
        int k = 0;
        while (k < 16)
        {
            PokeLE32(psBox + k * 4, PsSentinel);
            k = k + 1;
        }
        psSeed = (int)Sys.Uptime() | 1;
        psFailCode = 0;
        Heap.Free(Heap.Alloc(64));
        int pipesBefore = PsFreePipes();
        int freeBefore = Sys.MemFree();
        int schedBefore = Sys.SchedVerify(1);

        PsPhaseA();
        if (psFailCode == 0)
            Console.WriteLine("  P A: 3 writers + forked helper + dup2, 3 readers, random sizes: every byte accounted, EOF after last write end");
        if (psFailCode == 0)
            PsPhaseB();
        if (psFailCode == 0)
            Console.WriteLine("  P B: killed blocked reader/writer, pid reused - no ghost copy, no spurious wake; queue order kept");
        if (psFailCode == 0)
            PsPhaseC(0);
        if (psFailCode == 0)
            PsPhaseC(1);
        if (psFailCode == 0)
            Console.WriteLine("  P C: random kill + refork churn; readers got EOF, writers got EPIPE");

        int pipesAfter = PsFreePipes();
        int q = Sys.WaitQCheck();
        int sched = Sys.SchedVerify(1) - schedBefore;
        int delta = freeBefore - Sys.MemFree();
        if (psFailCode == 0 && pipesAfter != pipesBefore)
            PsFail(90, pipesAfter);
        if (psFailCode == 0 && q != 0)
            PsFail(91, q);
        if (psFailCode == 0 && sched != 0)
            PsFail(92, sched);
        if (psFailCode == 0 && (delta < -2 || delta > 2))
            PsFail(93, delta);

        if (psFailCode == 0)
            TestVerdict.Pass();
        else
        {
            Console.Write(" pipestress: code=");
            Console.Write(psFailCode);
            Console.Write(" value=");
            Console.Write(psFailVal);
            Console.WriteLine();
            Console.WriteLine("  codes: 1x A (10 setup, 11 timeout, 12 child error, 13 wid count mismatch (value=wid), 14 checksum, 15 nothing moved)");
            Console.WriteLine("  2x B (20 setup, 21 slot not reused (or the old Pid), 22 ghost reader: data wrong/missing, 23 victim woken/memory written,");
            Console.WriteLine("  24 ghost writer bytes, 25 queue order (wrong reader), 26 timeout)");
            Console.WriteLine("  3x C (30 setup, 31 timeout, 32 child error, 33 missing EOF/EPIPE reports, 34 refork failed)");
            Console.WriteLine("  90 pipe slot leaked, 91 waitq invariants, 92 Scheduler.Verify, 93 frames lost");
            TestVerdict.Fail();
        }
        Heap.Free(psBuf);
        Heap.Free(psPair);
        Heap.Free(psSb);
        Heap.Free(psBox);
    }

    // How many pipes can be created right now (all closed again).
    private static int PsFreePipes()
    {
        int[] fds = new int[8];
        int n = 0;
        while (n < 4)
        {
            if (Sys.Pipe(psPair) != 0)
                break;
            fds[n * 2] = PeekLE32(psPair);
            fds[n * 2 + 1] = PeekLE32(psPair + 4);
            n = n + 1;
        }
        int i = 0;
        while (i < n * 2)
        {
            Sys.Close(fds[i]);
            i = i + 1;
        }
        return n;
    }

    // Forked BEFORE a phase's pipe exists, so it holds no pipe end.
    private static int PsWatchdog(int parent)
    {
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Sleep(PsTimeout);
            IsSendRetry(parent, PsMsg(PsTimeoutMsg, 0, 0, 0));
            Sys.Exit();
        }
        return c;
    }

    private static void PsStopWatchdog(int wd)
    {
        if (wd > 0)
        {
            Sys.Kill(wd);
            Sys.Wait(wd);
        }
    }

    // Writes all len bytes (partial writes looped); returns bytes written.
    private static int PsWriteAll(int fd, nint buf, int len)
    {
        int off = 0;
        int spins = 0;
        while (off < len && spins < 100000)
        {
            int r = Sys.FWrite(fd, buf + off, len - off);
            if (r > 0)
                off = off + r;
            else if (r < 0 && Sys.Errno() == 11)
                Sys.Yield();
            else
                break;
            spins = spins + 1;
        }
        return off;
    }

    // ---------- phase A ----------
    private static void PsPhaseA()
    {
        int me = Sys.GetPid();
        int wd = PsWatchdog(me);
        if (Sys.Pipe(psPair) != 0)
        {
            PsStopWatchdog(wd);
            PsFail(10, -1);
            return;
        }
        int rfd = PeekLE32(psPair);
        int wfd = PeekLE32(psPair + 4);
        int i = 0;
        int forked = 0;
        while (i < PsReadersA)
        {
            int c = Sys.Fork();
            if (c == 0)
                PsReaderA(me, i, rfd, wfd);
            if (c < 0)
                psForkErr = Sys.Errno();
            if (c > 0)
            {
                psPid[i] = c;
                forked = forked + 1;
            }
            i = i + 1;
        }
        i = 0;
        while (i < 3)
        {
            int c = Sys.Fork();
            if (c == 0)
                PsWriterA(me, i, rfd, wfd);
            if (c < 0)
                psForkErr = Sys.Errno();
            if (c > 0)
            {
                psPid[3 + i] = c;
                forked = forked + 1;
            }
            i = i + 1;
        }
        Sys.Close(rfd);
        Sys.Close(wfd);
        if (forked != PsReadersA + 3)
            PsFail(10, forked * 1000 + psForkErr);   // value: forks done * 1000 + errno of a failed one

        PsClearTotals();
        // PsReadersA readers + 3 writers + helper each end with a DONE.
        int dones = 0;
        int want = PsReadersA + 3 + 1;
        if (forked != PsReadersA + 3)
            want = 0;
        while (dones < want && psFailCode == 0)
        {
            int m = Sys.Recv(psSb);
            if (m < 0)
            {
                Sys.Yield();
                continue;
            }
            int t = (m >> 28) & 15;
            int b = (m >> 20) & 7;
            int v = m & 0xFFFFF;
            if (t == PsRCnt)
                psR[b] = psR[b] + v;
            else if (t == PsRSum)
                psRS[b] = psRS[b] + v;
            else if (t == PsWCnt)
                psW[b] = psW[b] + v;
            else if (t == PsWSum)
                psWS[b] = psWS[b] + v;
            else if (t == PsDoneMsg)
                dones = dones + 1;
            else if (t == PsTimeoutMsg)
                PsFail(11, dones);
            else
                PsFail(12, v);
        }
        // psPid: readers at 0..PsReadersA-1, writers at 3..5
        if (psFailCode != 0)
        {
            i = 0;
            while (i < 6)
            {
                if (i < PsReadersA || i >= 3)
                    Sys.Kill(psPid[i]);
                i = i + 1;
            }
        }
        i = 0;
        while (i < 6)
        {
            if (i < PsReadersA || i >= 3)
                Sys.Wait(psPid[i]);
            i = i + 1;
        }
        PsStopWatchdog(wd);
        if (psFailCode != 0)
            return;
        int total = 0;
        int w = 0;
        while (w < 8)
        {
            if (psW[w] != psR[w])
                PsFail(13, w);
            else if (psWS[w] != psRS[w])
                PsFail(14, w);
            total = total + psW[w];
            w = w + 1;
        }
        if (total == 0)
            PsFail(15, 0);
    }

    private static void PsClearTotals()
    {
        int w = 0;
        while (w < 8)
        {
            psW[w] = 0;
            psWS[w] = 0;
            psR[w] = 0;
            psRS[w] = 0;
            w = w + 1;
        }
    }

    private static void PsReaderA(int parent, int idx, int rfd, int wfd)
    {
        Sys.Close(wfd);
        psSeed = ((int)Sys.Uptime() + 1) * (idx + 11) | 1;
        int[] cnt = new int[8];
        int[] sum = new int[8];
        nint buf = Heap.Alloc(128);
        int err = 0;
        while (true)
        {
            int n = Sys.Read(rfd, buf, 1 + PsRand(64));
            if (n == 0)
                break;                            // EOF: every write end closed
            if (n < 0)
            {
                if (Sys.Errno() == 11)
                {
                    Sys.Yield();
                    continue;
                }
                err = Sys.Errno();
                break;
            }
            int i = 0;
            while (i < n)
            {
                int b = PeekByte(buf + i);
                cnt[(b >> 5) & 7] = cnt[(b >> 5) & 7] + 1;
                sum[(b >> 5) & 7] = sum[(b >> 5) & 7] + (b & 31);
                i = i + 1;
            }
        }
        if (err != 0)
            IsSendRetry(parent, PsMsg(PsErrMsg, 0, idx, err));
        int w = 0;
        while (w < 8)
        {
            if (cnt[w] != 0)
            {
                IsSendRetry(parent, PsMsg(PsRCnt, idx, w, cnt[w]));
                IsSendRetry(parent, PsMsg(PsRSum, idx, w, sum[w]));
            }
            w = w + 1;
        }
        IsSendRetry(parent, PsMsg(PsDoneMsg, 0, idx, 0));
        Sys.Exit();
    }

    // Writer wid: 0 forks the helper (wid 3), 1 switches to a dup2'd fd
    // mid-stream, 2 stops early. All loop over partial writes.
    private static void PsWriterA(int parent, int wid, int rfd, int wfd)
    {
        Sys.Close(rfd);
        Sys.Signal(13, Sys.SIG_IGN);
        psSeed = ((int)Sys.Uptime() + 7) * (wid + 23) | 1;
        int helper = -1;
        if (wid == 0)
        {
            helper = Sys.Fork();
            if (helper == 0)
            {
                wid = 3;                          // the helper writes as wid 3
                psSeed = psSeed * 31 + 5;
            }
        }
        int fd = wfd;
        int quota = 1500 + PsRand(1500);
        if (wid == 2)
            quota = 200 + PsRand(600);            // random early close
        int switchAt = -1;
        if (wid == 1)
            switchAt = PsRand(quota);
        nint buf = Heap.Alloc(128);
        int written = 0;
        int sum = 0;
        int seq = 0;
        int err = 0;
        while (written < quota && err == 0)
        {
            if (switchAt >= 0 && written >= switchAt)
            {
                if (Sys.Dup2(fd, 12) != 12)
                    err = 1000;
                Sys.Close(fd);                    // original closed: the dup keeps the end open
                fd = 12;
                switchAt = -1;
            }
            int len = 1 + PsRand(100);
            if (len > quota - written)
                len = quota - written;
            int i = 0;
            while (i < len)
            {
                PokeByte(buf + i, (wid << 5) | ((seq + i) & 31));
                i = i + 1;
            }
            int got = PsWriteAll(fd, buf, len);
            i = 0;
            while (i < got)
            {
                sum = sum + ((seq + i) & 31);
                i = i + 1;
            }
            seq = seq + got;
            written = written + got;
            if (got < len)
                err = Sys.Errno() + 2000;
        }
        Sys.Close(fd);
        if (err != 0)
            IsSendRetry(parent, PsMsg(PsErrMsg, 1, wid, err));
        IsSendRetry(parent, PsMsg(PsWCnt, 1, wid, written));
        IsSendRetry(parent, PsMsg(PsWSum, 1, wid, sum));
        if (helper > 0)
            Sys.Wait(helper);
        IsSendRetry(parent, PsMsg(PsDoneMsg, 1, wid, 0));
        Sys.Exit();
    }

    // ---------- phase B ----------
    private static void PsPhaseB()
    {
        int me = Sys.GetPid();
        int wd = PsWatchdog(me);
        if (Sys.Pipe(psPair) != 0)
        {
            PsStopWatchdog(wd);
            PsFail(20, -1);
            return;
        }
        int rfd = PeekLE32(psPair);
        int wfd = PeekLE32(psPair + 4);
        PsGhostReader(me, rfd, wfd);
        if (psFailCode == 0)
            PsGhostWriter(me, rfd, wfd);
        if (psFailCode == 0)
            PsQueueOrder(me, rfd, wfd);
        Sys.Close(rfd);
        Sys.Close(wfd);
        PsStopWatchdog(wd);
    }

    // The new occupant of a killed waiter's pid: blocks in Recv until our
    // marker. Reports 0, or bits: 1 woken by something else, 2 its copy of
    // psBox (the dead waiter's buffer address) was written.
    private static void PsVictim(int parent)
    {
        int m = Sys.Recv(psSb);
        int bad = 0;
        if (m != PsMsg(PsDoneMsg, 9, 9, 0x99) || Sys.UserProbeRead(psSb) != parent)
            bad = bad | 1;
        int k = 0;
        while (k < 16)
        {
            if (PeekLE32(psBox + k * 4) != PsSentinel)
                bad = bad | 2;
            k = k + 1;
        }
        IsSendRetry(parent, PsMsg(PsDoneMsg, 8, 0, bad));
        Sys.Exit();
    }

    // Marker to the victim, then its verdict (or 0x7FFFF on timeout).
    private static int PsVictimVerdict(int victim)
    {
        Sys.Sleep(3);
        IsSendRetry(victim, PsMsg(PsDoneMsg, 9, 9, 0x99));
        while (true)
        {
            int m = Sys.Recv(psSb);
            if (m < 0)
            {
                Sys.Yield();
                continue;
            }
            int t = (m >> 28) & 15;
            if (t == PsTimeoutMsg)
                return 0x7FFFF;
            if (t == PsDoneMsg && ((m >> 24) & 15) == 8)
                return m & 0xFFFFF;
        }
    }

    private static void PsGhostReader(int me, int rfd, int wfd)
    {
        int a = Sys.Fork();
        if (a == 0)
        {
            Sys.Close(wfd);
            Sys.Read(rfd, psBox, 1);              // blocks: the pipe is empty
            Sys.Exit();
        }
        if (a < 0)
        {
            PsFail(20, a);
            return;
        }
        Sys.Sleep(3);                             // a is blocked in the pipe's read queue
        int aSlot = ProcInfo(2, a);               // b must land in its slot (with a new Pid)
        Sys.Kill(a);
        Sys.Wait(a);
        int b = Sys.Fork();
        if (b == 0)
            PsVictim(me);
        if (ProcInfo(2, b) != aSlot || b == a)
            PsFail(21, b);
        // Writer writes: "abcde" + end marker 'Z'. A ghost reader entry for
        // pid a would copy a byte into b's memory and wake b.
        int k = 0;
        while (k < 5)
        {
            PokeByte(psBuf + k, 97 + k);
            k = k + 1;
        }
        PokeByte(psBuf + 5, 90);
        if (PsWriteAll(wfd, psBuf, 6) != 6)
            PsFail(22, -1);
        int verdict = PsVictimVerdict(b);
        Sys.Wait(b);
        if (verdict != 0)
            PsFail(23, verdict);
        // Everything must still be in the pipe, in order (read until 'Z').
        int got = 0;
        int ok = 1;
        while (got < 8)
        {
            if (Sys.Read(rfd, psBuf + 64, 1) != 1)
            {
                ok = 0;
                break;
            }
            int c = PeekByte(psBuf + 64);
            if (c == 90)
                break;
            if (c != 97 + got)
                ok = 0;
            got = got + 1;
        }
        if (ok == 0 || got != 5)
            PsFail(22, got);
    }

    private static void PsGhostWriter(int me, int rfd, int wfd)
    {
        int k = 0;
        while (k < 128)
        {
            PokeByte(psBuf + k, 0x11);
            k = k + 1;
        }
        int filled = 0;
        while (filled < VFS.PIPE_CAP)             // the pipe's whole capacity
        {
            if (PsWriteAll(wfd, psBuf, 128) != 128)
            {
                PsFail(20, -2);                   // could not fill the pipe
                return;
            }
            filled = filled + 128;
        }
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(rfd);
            Sys.Signal(13, Sys.SIG_IGN);
            int j = 0;
            while (j < 32)
            {
                PokeByte(psBox + j, 0xC3);        // private copy: the ghost's bytes
                j = j + 1;
            }
            Sys.FWrite(wfd, psBox, 32);           // blocks: the pipe is full
            Sys.Exit();
        }
        if (c < 0)
        {
            PsFail(20, c);
            return;
        }
        Sys.Sleep(3);
        int cSlot = ProcInfo(2, c);
        Sys.Kill(c);
        Sys.Wait(c);
        int d = Sys.Fork();
        if (d == 0)
            PsVictim(me);
        if (ProcInfo(2, d) != cSlot || d == c)
            PsFail(21, d);
        // Reader makes room: a ghost writer entry for pid c would now pull
        // 32 bytes out of d's memory into the pipe.
        int read = 0;
        int bad = 0;
        while (read < VFS.PIPE_CAP)
        {
            int n = Sys.Read(rfd, psBuf, 64);
            if (n <= 0)
                break;
            k = 0;
            while (k < n)
            {
                if (PeekByte(psBuf + k) != 0x11)
                    bad = bad + 1;
                k = k + 1;
            }
            read = read + n;
        }
        PokeByte(psBuf, 90);
        PsWriteAll(wfd, psBuf, 1);
        int end = -1;
        if (Sys.Read(rfd, psBuf + 64, 1) == 1)
            end = PeekByte(psBuf + 64);
        int verdict = PsVictimVerdict(d);
        Sys.Wait(d);
        if (read != VFS.PIPE_CAP || bad != 0 || end != 90)
            PsFail(24, end);
        else if (verdict != 0)
            PsFail(23, verdict);
    }

    private static void PsQueueOrder(int me, int rfd, int wfd)
    {
        int a1 = PsQueuedReader(me, rfd, wfd);
        Sys.Sleep(3);
        int a2 = PsQueuedReader(me, rfd, wfd);
        Sys.Sleep(3);
        if (a1 < 0 || a2 < 0)
        {
            PsFail(20, -3);
            return;
        }
        Sys.Kill(a1);                             // the head of the read queue
        Sys.Wait(a1);
        PokeByte(psBuf, 81);                      // 'Q'
        PsWriteAll(wfd, psBuf, 1);
        int m = -1;
        while (true)
        {
            m = Sys.Recv(psSb);
            if (m < 0)
            {
                Sys.Yield();
                continue;
            }
            int t = (m >> 28) & 15;
            if (t == PsTimeoutMsg)
            {
                PsFail(26, 0);
                Sys.Kill(a2);
                break;
            }
            if (t == PsDoneMsg && ((m >> 24) & 15) == 7)
                break;
        }
        int sender = Sys.UserProbeRead(psSb);
        Sys.Wait(a2);
        if (psFailCode == 0 && ((m & 0xFFFFF) != 0x100 + 81 || sender != a2))
            PsFail(25, m & 0xFFFFF);
    }

    private static int PsQueuedReader(int parent, int rfd, int wfd)
    {
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(wfd);
            nint b = Heap.Alloc(8);
            int n = Sys.Read(rfd, b, 1);
            IsSendRetry(parent, PsMsg(PsDoneMsg, 7, 0, (n << 8) | PeekByte(b)));
            Sys.Exit();
        }
        return c;
    }

    // ---------- phase C ----------
    private static void PsPhaseC(int endByKillingReaders)
    {
        int me = Sys.GetPid();
        int wd = PsWatchdog(me);
        if (Sys.Pipe(psPair) != 0)
        {
            PsStopWatchdog(wd);
            PsFail(30, -1);
            return;
        }
        int rfd = PeekLE32(psPair);
        int wfd = PeekLE32(psPair + 4);
        // idx 0..2 readers, 3..5 writers. We keep both ends open during
        // the churn so a momentary "no writer"/"no reader" never ends it.
        int i = 0;
        while (i < 6)
        {
            psRole[i] = 0;
            if (i >= 3)
                psRole[i] = 1;
            psPid[i] = PsChurnSpawn(me, i, rfd, wfd);
            if (psPid[i] < 0)
                PsFail(30, i);
            i = i + 1;
        }
        int step = 0;
        while (step < 24 && psFailCode == 0)
        {
            Sys.Sleep(1 + PsRand(4));
            int v = PsRand(6);
            Sys.Kill(psPid[v]);
            Sys.Wait(psPid[v]);
            psPid[v] = PsChurnSpawn(me, v, rfd, wfd);   // fresh fork, likely the same pid
            if (psPid[v] < 0)
                PsFail(34, v);
            step = step + 1;
        }

        // End: drop our ends, kill one whole side, the other side must
        // finish on its own - EOF for readers, EPIPE for writers.
        Sys.Close(rfd);
        Sys.Close(wfd);
        int killRole = 1;
        if (endByKillingReaders != 0)
            killRole = 0;
        i = 0;
        while (i < 6)
        {
            if (psRole[i] == killRole && psPid[i] > 0)
            {
                Sys.Kill(psPid[i]);
                Sys.Wait(psPid[i]);
                psPid[i] = -1;
            }
            i = i + 1;
        }
        int dones = 0;
        while (dones < 3 && psFailCode == 0)
        {
            int m = Sys.Recv(psSb);
            if (m < 0)
            {
                Sys.Yield();
                continue;
            }
            int t = (m >> 28) & 15;
            if (t == PsTimeoutMsg)
                PsFail(31, dones);
            else if (t == PsErrMsg)
                PsFail(32, m & 0xFFFFF);
            else if (t == PsDoneMsg && ((m >> 24) & 15) == 1 - killRole)
                dones = dones + 1;
        }
        i = 0;
        while (i < 6)
        {
            if (psPid[i] > 0)
            {
                if (psFailCode != 0)
                    Sys.Kill(psPid[i]);
                Sys.Wait(psPid[i]);
            }
            i = i + 1;
        }
        PsStopWatchdog(wd);
        if (psFailCode == 0 && dones != 3)
            PsFail(33, dones);
    }

    private static int PsChurnSpawn(int parent, int idx, int rfd, int wfd)
    {
        int c = Sys.Fork();
        if (c != 0)
            return c;
        psSeed = ((int)Sys.Uptime() + 3) * (idx + 41) | 1;
        nint buf = Heap.Alloc(128);
        if (psRole[idx] == 0)
        {
            Sys.Close(wfd);
            while (true)
            {
                int n = Sys.Read(rfd, buf, 1 + PsRand(64));
                if (n == 0)
                {
                    IsSendRetry(parent, PsMsg(PsDoneMsg, 0, idx, 1));   // EOF
                    Sys.Exit();
                }
                if (n < 0)
                {
                    if (Sys.Errno() == 11)
                        Sys.Yield();
                    else
                    {
                        IsSendRetry(parent, PsMsg(PsErrMsg, 0, idx, Sys.Errno()));
                        Sys.Exit();
                    }
                }
            }
        }
        Sys.Close(rfd);
        Sys.Signal(13, Sys.SIG_IGN);
        int fd = wfd;
        if (PsRand(2) == 0)
        {
            Sys.Dup2(wfd, 11);
            Sys.Close(wfd);
            fd = 11;
        }
        while (true)
        {
            int len = 1 + PsRand(100);
            int r = Sys.FWrite(fd, buf, len);
            if (r < 0)
            {
                int e = Sys.Errno();
                if (e == 32)
                {
                    IsSendRetry(parent, PsMsg(PsDoneMsg, 1, idx, 1));   // EPIPE
                    Sys.Exit();
                }
                if (e == 11)
                    Sys.Yield();
                else
                {
                    IsSendRetry(parent, PsMsg(PsErrMsg, 1, idx, e));
                    Sys.Exit();
                }
            }
        }
    }

    // ---- test ipcstress / test portstress ----
    // One engine, two transports (usePorts 0 = pid mailbox Send/Recv,
    // 1 = ports PortSend/PortRecv, each peer owning one port).
    // Phase A: up to IsMaxPeers peers (the process table permits fewer if
    //   it is full - reported), IsMessages messages total, each to a random
    //   other peer. A message carries (type, sender index, seq) where seq
    //   counts per sender->receiver pair, so the receiver checks, per
    //   sender, the kernel-reported sender pid and seq == expected (no
    //   loss, no duplicate, FIFO). A final DONE per pair carries the count
    //   sent; received must equal it. A full queue (EAGAIN) makes the sender
    //   drain its own queue first - the owner of a full queue is never
    //   blocked in receive, so this cannot deadlock.
    // Phase B (kill receiver, reuse pid/port): messages queued to R, R
    //   killed: sending to R fails at once (ESRCH / port ENOENT); the next
    //   process on R's pid (and, ports, on R's port SLOT) gets only its own
    //   messages, and the OLD port handle stays dead (ENOENT) even though
    //   the slot is live again - the generation in the handle.
    // Phase C (kill sender, reuse pid): S streams to us and is killed
    //   mid-stream: what S sent still arrives as an unbroken 0..k-1 prefix,
    //   from S's pid; the next process on S's pid adds only its own message.
    private const int IsMaxPeers = 10;
    private const int IsMessages = 1000;
    private const int IsCfg = 1;
    private const int IsPid = 2;
    private const int IsData = 3;
    private const int IsDone = 4;
    private const int IsMark = 5;
    private const int IsHnd = 6;
    private const int IsGo = 7;
    private static int[] isPids;
    private static int[] isHandles;
    private static int[] isSeqTo;
    private static int[] isNext;
    private static int isN;
    private static int isIndex;
    private static int isUsePorts;
    private static int isMyPort;
    private static nint isSb;
    private static int isErr;
    private static int isRecvd;
    private static int isDones;
    private static int isRng;
    private static int isFailCode;
    private static int isFailVal;

    private static int IsMsg(int type, int k, int v)
    {
        return (type << 28) | ((k & 15) << 24) | (v & 0xFFFFFF);
    }

    private static void IsFail(int code, int value)
    {
        if (isFailCode != 0)
            return;
        isFailCode = code;
        isFailVal = value;
    }

    private static void RunIpcStress(int usePorts, string name)
    {
        isPids = new int[16];
        isHandles = new int[16];
        isSeqTo = new int[16];
        isNext = new int[16];
        isUsePorts = usePorts;
        isSb = Heap.Alloc(4);
        isFailCode = 0;
        nint pair = Heap.Alloc(8);
        nint buf = Heap.Alloc(8);
        Heap.Free(Heap.Alloc(64));               // heap grown before measuring
        int freeBefore = Sys.MemFree();
        int schedBefore = Sys.SchedVerify(1);

        int peers = IsPhaseA(pair, buf);
        if (isFailCode == 0)
            IsPhaseB(pair, buf);
        if (isFailCode == 0)
            IsPhaseC();

        int q = Sys.WaitQCheck();
        int sched = Sys.SchedVerify(1) - schedBefore;
        int delta = freeBefore - Sys.MemFree();
        if (isFailCode == 0 && q != 0)
            IsFail(90, q);
        if (isFailCode == 0 && sched != 0)
            IsFail(91, sched);
        if (isFailCode == 0 && (delta < -2 || delta > 2))
            IsFail(92, delta);

        if (isFailCode == 0)
        {
            Console.Write(" ");
            Console.Write(name);
            Console.Write(" (");
            Console.Write(peers);
            Console.Write(" peers x ");
            Console.Write(IsMessages);
            Console.Write(" msgs random sender/receiver, order+sender+count checked; kill receiver, kill sender, pid reuse");
            if (usePorts != 0)
                Console.Write(", port slot reuse with stale handle refused");
            Console.WriteLine(")");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" ");
            Console.Write(name);
            Console.Write(": code=");
            Console.Write(isFailCode);
            Console.Write(" value=");
            Console.Write(isFailVal);
            Console.Write(" errno=");
            Console.Write(Sys.Errno());
            Console.WriteLine();
            Console.WriteLine("  codes: 1x phase A (10 fork, 11 peers<3, 12 setup, 13 peer errors, 14 received!=sent, 15 report missing, 16 wait, 17 a peer got no port)");
            Console.WriteLine("  2x phase B kill receiver (21 send before kill, 22 send to killed ok, 23 wait, 24 pid not reused,");
            Console.WriteLine("  25 new process got old/foreign msg, 26 port slot never reused, 27 stale handle accepted, 28 same handle)");
            Console.WriteLine("  3x phase C kill sender (31 nothing sent, 32 gap/dup/order or wrong sender, 33 wait, 34 pid not reused, 35 new msg wrong)");
            Console.WriteLine("  90 waitq invariants, 91 Scheduler.Verify violations, 92 frames lost");
            TestVerdict.Fail();
        }
        Heap.Free(buf);
        Heap.Free(pair);
        Heap.Free(isSb);
    }

    // ---------- phase A ----------
    private static int IsPhaseA(nint pair, nint buf)
    {
        if (Sys.Pipe(pair) != 0)
        {
            IsFail(12, Sys.Errno());
            return 0;
        }
        int rfd = PeekLE32(pair);
        int wfd = PeekLE32(pair + 4);
        int me = Sys.GetPid();
        int n = 0;
        while (n < IsMaxPeers)
        {
            int c = Sys.Fork();
            if (c == 0)
                IsPeer(me, wfd);                 // never returns
            if (c < 0)
                break;                           // table full: fewer peers
            isPids[n] = c;
            n = n + 1;
        }
        Sys.Close(wfd);
        isN = n;
        if (n < 3)
        {
            IsKillAll(n);
            Sys.Close(rfd);
            IsFail(11, n);
            return n;
        }

        // Config: index + count, (ports) collect handles, then every peer
        // gets the full pid (+handle) table - all before ANY GO, so no
        // peer's config can interleave with another peer's data.
        int i = 0;
        while (i < n)
        {
            if (IsSendRetry(isPids[i], IsMsg(IsCfg, i, n)) < 0)
                IsFail(12, i);
            i = i + 1;
        }
        if (isUsePorts != 0)
        {
            i = 0;
            while (i < n && isFailCode == 0)
            {
                int m = IsRecvSetup();
                if (((m >> 28) & 15) != IsHnd)
                    IsFail(12, m);
                else if ((m & 0xFFFFFF) > 0xFFFF)
                    IsFail(17, (m >> 24) & 15);   // that peer's PortCreate failed (port table full)
                else
                    isHandles[(m >> 24) & 15] = m & 0xFFFFFF;
                i = i + 1;
            }
            if (isFailCode != 0)
            {
                // the peers wait for tables that will never come: stop them
                // here, or the test (and `test all`) hangs
                IsKillAll(n);
                Sys.Close(rfd);
                return n;
            }
        }
        i = 0;
        while (i < n && isFailCode == 0)
        {
            int j = 0;
            while (j < n)
            {
                IsSendRetry(isPids[i], IsMsg(IsPid, j, isPids[j]));
                if (isUsePorts != 0)
                    IsSendRetry(isPids[i], IsMsg(IsHnd, j, isHandles[j]));
                j = j + 1;
            }
            i = i + 1;
        }
        // GO may meet a mailbox already full of data from peers that got
        // GO earlier: retry until the peer (draining while it waits) takes it.
        i = 0;
        while (i < n)
        {
            if (IsSendRetry(isPids[i], IsMsg(IsGo, i, 0)) < 0)
                IsFail(12, 100 + i);
            i = i + 1;
        }

        // Reports: 8 bytes each (errors, received); EOF = a peer died.
        int reports = 0;
        int errs = 0;
        int recvd = 0;
        while (reports < n)
        {
            int got = 0;
            while (got < 8)
            {
                int r = Sys.Read(rfd, buf + got, 8 - got);
                if (r <= 0)
                    break;
                got = got + r;
            }
            if (got < 8)
                break;
            errs = errs + PeekLE32(buf);
            recvd = recvd + PeekLE32(buf + 4);
            reports = reports + 1;
        }
        Sys.Close(rfd);
        i = 0;
        int waited = 0;
        while (i < n)
        {
            if (Sys.Wait(isPids[i]) == isPids[i])
                waited = waited + 1;
            i = i + 1;
        }
        if (reports != n)
            IsFail(15, reports);
        else if (errs != 0)
            IsFail(13, errs);
        else if (recvd != IsMessages)
            IsFail(14, recvd);
        else if (waited != n)
            IsFail(16, waited);
        return n;
    }

    // Mailbox send that waits out a full queue (EAGAIN); other errors return.
    private static int IsSendRetry(int pid, int data)
    {
        int tries = 0;
        while (tries < 2000)
        {
            int r = Sys.Send(pid, data);
            if (r >= 0)
                return r;
            if (Sys.Errno() != 11)
                return r;
            // Mailbox full: the receiver must run to drain it. A yield is
            // not enough - the scheduler keeps a yielding process at its
            // MLFQ level, so senders that only yield can starve a receiver
            // that sits a level lower (it used whole slices earlier) until
            // the next boost, and 2000 yields are over long before that:
            // the message was dropped (pipestress phase A "timeout"). After
            // a short burst, sleep instead - that takes this sender off
            // the ready queues and lets every level run.
            if (tries < 50)
                Sys.Yield();
            else
                Sys.Sleep(1);
            tries = tries + 1;
        }
        return -1;
    }

    private static void IsKillAll(int n)
    {
        int i = 0;
        while (i < n)
        {
            Sys.Kill(isPids[i]);
            Sys.Wait(isPids[i]);
            i = i + 1;
        }
    }

    private static void IsPeer(int parent, int wfd)
    {
        isErr = 0;
        isRecvd = 0;
        isDones = 0;
        int m = IsRecvSetup();
        isIndex = (m >> 24) & 15;
        isN = m & 0xFFFFFF;
        int setupErr = 0;
        if (((m >> 28) & 15) != IsCfg || isN < 1 || isN > 16)
            setupErr = 1000;
        if (isUsePorts != 0)
        {
            isMyPort = Sys.PortCreate();
            if (isMyPort < 0)
                setupErr = 1001;
            // nobody has the handle yet: a non-blocking receive is EAGAIN
            else if (Sys.PortRecv(isMyPort | M12.Abi.SyscallABI.PORT_RECV_NOWAIT, isSb) != -1 || Sys.Errno() != 11)
                setupErr = 1002;
            // Always answer: the parent blocks until every peer has.
            IsSendRetry(parent, IsMsg(IsHnd, isIndex, isMyPort));
        }
        if (setupErr != 0)
            IsPeerFinish(wfd, setupErr);
        int want = isN;
        if (isUsePorts != 0)
            want = isN * 2;
        int k = 0;
        while (k < want)
        {
            m = IsRecvSetup();
            int t = (m >> 28) & 15;
            int j = (m >> 24) & 15;
            if (t == IsPid)
                isPids[j] = m & 0xFFFFFF;
            else if (t == IsHnd)
                isHandles[j] = m & 0xFFFFFF;
            else
                isErr = isErr + 1;
            k = k + 1;
        }
        k = 0;
        while (k < 16)
        {
            isSeqTo[k] = 0;
            isNext[k] = 0;
            k = k + 1;
        }
        // Wait for GO; with mailboxes, data from peers already GO'd may
        // arrive first and is processed normally.
        while (true)
        {
            m = Sys.Recv(isSb);
            if (m < 0)
            {
                Sys.Yield();
                continue;
            }
            if (((m >> 28) & 15) == IsGo)
                break;
            IsHandle(m, Sys.UserProbeRead(isSb));
        }

        isRng = (isIndex + 1) * 7919 + (int)Sys.Uptime();
        int quota = IsMessages / isN;
        if (isIndex < IsMessages % isN)
            quota = quota + 1;
        int sent = 0;
        int doneTo = 0;
        while (true)
        {
            if (sent < quota)
            {
                isRng = isRng * 1103515245 + 12345;
                int j = ((isRng >> 16) & 0x7FFF) % (isN - 1);
                if (j >= isIndex)
                    j = j + 1;                    // any peer but ourselves
                int r = IsSend(j, IsMsg(IsData, isIndex, isSeqTo[j]));
                if (r >= 0)
                {
                    isSeqTo[j] = isSeqTo[j] + 1;
                    sent = sent + 1;
                }
                else if (Sys.Errno() == 11)
                    IsBackOff();                  // their queue is full: empty ours
                else
                {
                    isErr = isErr + 1;
                    sent = sent + 1;
                }
            }
            else if (doneTo < isN)
            {
                if (doneTo == isIndex)
                    doneTo = doneTo + 1;
                else
                {
                    int r2 = IsSend(doneTo, IsMsg(IsDone, isIndex, isSeqTo[doneTo]));
                    if (r2 >= 0)
                        doneTo = doneTo + 1;
                    else if (Sys.Errno() == 11)
                        IsBackOff();
                    else
                    {
                        isErr = isErr + 1;
                        doneTo = doneTo + 1;
                    }
                }
            }
            else if (isDones < isN - 1)
                IsDrainOne();
            else
                break;
        }
        IsPeerFinish(wfd, 0);
    }

    // A setup message (config, pid, handle): an EAGAIN (would deadlock) is
    // a retry, never a message - taking it as one lost a peer's pid.
    private static int IsRecvSetup()
    {
        while (true)
        {
            int m = Sys.Recv(isSb);
            if (m >= 0)
                return m;
            Sys.Yield();
        }
    }

    private static int IsSend(int j, int data)
    {
        if (isUsePorts != 0)
            return Sys.PortSend(isHandles[j], data);
        return Sys.Send(isPids[j], data);
    }

    // A send met a full queue. Ports: take what waits in our own queue
    // without blocking, and if nothing does, sleep and let the send retry -
    // blocking here deadlocked on 8 CPUs: every DONE owed to us had already
    // arrived, so nobody would ever send to us again while we waited, and
    // the peers waiting for our DONE waited forever (the kernel saw no
    // deadlock: the network driver waits for interrupts). Mailboxes the
    // same, with SYS_RECV's RECV_NOWAIT.
    private static void IsBackOff()
    {
        int took = 0;
        while (true)
        {
            int m;
            if (isUsePorts != 0)
                m = Sys.PortRecv(isMyPort | M12.Abi.SyscallABI.PORT_RECV_NOWAIT, isSb);
            else
                m = Sys.RawSyscall(M12.Abi.SyscallABI.SYS_RECV, isSb, M12.Abi.SyscallABI.RECV_NOWAIT);
            if (m < 0)
                break;
            IsHandle(m, Sys.UserProbeRead(isSb));
            took = took + 1;
        }
        if (took == 0)
            Sys.Sleep(1);
    }

    // Receive one message (blocking) and check it.
    private static void IsDrainOne()
    {
        int m;
        if (isUsePorts != 0)
            m = Sys.PortRecv(isMyPort, isSb);
        else
            m = Sys.Recv(isSb);
        if (m < 0)
        {
            Sys.Yield();                          // EAGAIN (would deadlock): retry later
            return;
        }
        IsHandle(m, Sys.UserProbeRead(isSb));
    }

    private static void IsHandle(int m, int sender)
    {
        int t = (m >> 28) & 15;
        int k = (m >> 24) & 15;
        int v = m & 0xFFFFFF;
        if (k >= isN || sender != isPids[k])
        {
            isErr = isErr + 1;                    // wrong kernel-reported sender
            return;
        }
        if (t == IsData)
        {
            if (v != isNext[k])
                isErr = isErr + 1;                // loss, duplicate or reorder
            isNext[k] = v + 1;
            isRecvd = isRecvd + 1;
        }
        else if (t == IsDone)
        {
            if (v != isNext[k])
                isErr = isErr + 1;                // count sent != count received
            isDones = isDones + 1;
        }
        else
            isErr = isErr + 1;
    }

    private static void IsPeerFinish(int wfd, int extraErr)
    {
        nint b = Heap.Alloc(8);
        PokeLE32(b, isErr + extraErr);
        PokeLE32(b + 4, isRecvd);
        Sys.FWrite(wfd, b, 8);
        Sys.Exit();
    }

    // ---------- phase B: kill receiver, reuse pid (and port slot) ----------
    private static void IsPhaseB(nint pair, nint buf)
    {
        int me = Sys.GetPid();
        int r = Sys.Fork();
        if (r == 0)
        {
            if (isUsePorts != 0)
            {
                int h = Sys.PortCreate();
                Sys.Send(me, IsMsg(IsHnd, 0, h));
            }
            while (true)
                Sys.Sleep(100000);
        }
        if (r < 0)
        {
            IsFail(21, r);
            return;
        }
        int hOld = -1;
        if (isUsePorts != 0)
            hOld = IsRecvSetup() & 0xFFFFFF;
        int k = 0;
        while (k < 3)
        {
            int s;
            if (isUsePorts != 0)
                s = Sys.PortSend(hOld, IsMsg(IsMark, 1, k));
            else
                s = Sys.Send(r, IsMsg(IsMark, 1, k));
            if (s < 0)
                IsFail(21, k);
            k = k + 1;
        }
        Sys.Kill(r);
        // Dead (zombie, not yet reaped): no delivery any more.
        int s2;
        int wantErr = 3;                          // ESRCH
        if (isUsePorts != 0)
        {
            s2 = Sys.PortSend(hOld, 1);
            wantErr = 2;                          // ENOENT: port released at death
        }
        else
            s2 = Sys.Send(r, 1);
        if (isFailCode == 0 && (s2 != -1 || Sys.Errno() != wantErr))
            IsFail(22, s2);
        int rSlot = ProcInfo(2, r);               // the next fork lands in its slot (with a new Pid)
        if (Sys.Wait(r) != r)
            IsFail(23, r);
        if (isFailCode != 0)
            return;

        if (Sys.Pipe(pair) != 0)
        {
            IsFail(25, -1);
            return;
        }
        int rfd = PeekLE32(pair);
        int wfd = PeekLE32(pair + 4);
        // New occupant(s). Mailbox: the first fork must get r's pid and its
        // first message must be ours. Ports: keep making short-lived port
        // owners until one gets hOld's SLOT again (round-robin allocation
        // brings it back within 32 creations), then the same checks - and
        // hOld itself must stay dead.
        int tries = 0;
        int found = 0;
        while (tries < 80 && found == 0 && isFailCode == 0)   // round-robin over IPC.MAX_PORTS = 64
        {
            int c = Sys.Fork();
            if (c == 0)
                IsNewOccupant(me, wfd);           // never returns
            if (c < 0)
            {
                IsFail(24, c);
                break;
            }
            if (tries == 0 && (ProcInfo(2, c) != rSlot || c == r))
                IsFail(24, c);                    // the killed receiver's slot not reused (or its Pid)
            int target = c;
            int hNew = -1;
            if (isUsePorts != 0)
            {
                hNew = IsRecvSetup() & 0xFFFFFF;
                if ((hNew & 63) == (hOld & 63))   // the slot: IPC.PORT_SLOT_BITS = 6
                {
                    found = 1;
                    if (hNew == hOld)
                        IsFail(28, hNew);
                    else if (Sys.PortSend(hOld, 1) != -1 || Sys.Errno() != 2)
                        IsFail(27, hOld);         // stale handle reached the new port
                }
            }
            else
                found = 1;
            if (found != 0)
            {
                if (isUsePorts != 0)
                    Sys.PortSend(hNew, IsMsg(IsMark, 2, 0x55));
                else
                    Sys.Send(target, IsMsg(IsMark, 2, 0x55));
                int got = 0;
                while (got < 8)
                {
                    int rr = Sys.Read(rfd, buf + got, 8 - got);
                    if (rr <= 0)
                        break;
                    got = got + rr;
                }
                if (got < 8 || PeekLE32(buf) != IsMsg(IsMark, 2, 0x55) || PeekLE32(buf + 4) != me)
                    IsFail(25, PeekLE32(buf));
                Sys.Wait(c);
            }
            else
            {
                Sys.Kill(c);                      // not hOld's slot: free it, try again
                Sys.Wait(c);
            }
            tries = tries + 1;
        }
        Sys.Close(wfd);
        Sys.Close(rfd);
        if (isFailCode == 0 && found == 0)
            IsFail(26, tries);
    }

    // Reports the first message it receives (data, sender) through wfd.
    private static void IsNewOccupant(int parent, int wfd)
    {
        int m;
        if (isUsePorts != 0)
        {
            int h = Sys.PortCreate();
            Sys.Send(parent, IsMsg(IsHnd, 0, h));
            m = Sys.PortRecv(h, isSb);
        }
        else
            m = Sys.Recv(isSb);
        nint b = Heap.Alloc(8);
        PokeLE32(b, m);
        PokeLE32(b + 4, Sys.UserProbeRead(isSb));
        Sys.FWrite(wfd, b, 8);
        Sys.Exit();
    }

    // ---------- phase C: kill sender mid-stream, reuse its pid ----------
    private static void IsPhaseC()
    {
        int me = Sys.GetPid();
        int tp = -1;
        if (isUsePorts != 0)
        {
            tp = Sys.PortCreate();
            if (tp < 0)
            {
                IsFail(31, tp);
                return;
            }
        }
        int s = Sys.Fork();
        if (s == 0)
        {
            int seq = 0;
            while (true)
            {
                int r;
                if (isUsePorts != 0)
                    r = Sys.PortSend(tp, IsMsg(IsData, 15, seq));
                else
                    r = Sys.Send(me, IsMsg(IsData, 15, seq));
                if (r >= 0)
                    seq = seq + 1;
                else
                    Sys.Yield();                  // our queue is full
            }
        }
        if (s < 0)
        {
            IsFail(31, s);
            return;
        }
        Sys.Sleep(30);                            // let S fill our queue
        Sys.Kill(s);
        int sSlot = ProcInfo(2, s);
        if (Sys.Wait(s) != s)
            IsFail(33, s);

        // Queue an END marker behind whatever S managed to send (making
        // room by receiving if full), then receive up to it.
        int expect = 0;
        int bad = 0;
        int endQueued = 0;
        int spins = 0;
        while (endQueued == 0 && spins < 64)
        {
            int e;
            if (isUsePorts != 0)
                e = Sys.PortSend(tp, IsMsg(IsMark, 3, 0));
            else
                e = Sys.Send(me, IsMsg(IsMark, 3, 0));
            if (e >= 0)
                endQueued = 1;
            else
            {
                int m0 = IsRecvSelf(tp);
                if (IsCheckStream(m0, Sys.UserProbeRead(isSb), s, expect) == 0)
                    bad = bad + 1;
                expect = expect + 1;
            }
            spins = spins + 1;
        }
        while (endQueued != 0)
        {
            int m = IsRecvSelf(tp);
            if (m == IsMsg(IsMark, 3, 0))
                break;
            if (IsCheckStream(m, Sys.UserProbeRead(isSb), s, expect) == 0)
                bad = bad + 1;
            expect = expect + 1;
        }
        if (expect == 0)
            IsFail(31, 0);
        if (bad != 0 || endQueued == 0)
            IsFail(32, bad);
        if (isFailCode != 0)
            return;

        // The next process on S's pid: only its own single message arrives.
        int s2 = Sys.Fork();
        if (s2 == 0)
        {
            if (isUsePorts != 0)
                Sys.PortSend(tp, IsMsg(IsMark, 4, 0x77));
            else
                Sys.Send(me, IsMsg(IsMark, 4, 0x77));
            Sys.Exit();
        }
        if (ProcInfo(2, s2) != sSlot || s2 == s)
            IsFail(34, s2);
        int m2 = IsRecvSelf(tp);
        if (m2 != IsMsg(IsMark, 4, 0x77) || Sys.UserProbeRead(isSb) != s2)
            IsFail(35, m2);
        Sys.Wait(s2);
    }

    private static int IsRecvSelf(int tp)
    {
        int m = -1;
        int tries = 0;
        while (m < 0 && tries < 100)
        {
            if (isUsePorts != 0)
                m = Sys.PortRecv(tp, isSb);
            else
                m = Sys.Recv(isSb);
            if (m < 0)
                Sys.Yield();
            tries = tries + 1;
        }
        return m;
    }

    // 1 if m is S's message number `expect` from pid s.
    private static int IsCheckStream(int m, int sender, int s, int expect)
    {
        if (m != IsMsg(IsData, 15, expect))
            return 0;
        if (sender != s)
            return 0;
        return 1;
    }

    // ---- test sched ----
    // Black-box load for the in-kernel checker (Scheduler.Verify, which also
    // runs on every timer tick): ScWorkers workers, each ScRounds rounds of
    // sleep / yield / CPU spin (uses whole slices -> MLFQ level drops) /
    // fork+exit+wait, calling SchedVerify(0) after every round. The process
    // table has 16 slots and the system already uses ~7, so the workers run
    // as a pool: fork returning EAGAIN (table full) is expected pressure -
    // the parent then reaps a worker before starting the next one, and a
    // worker's own fork+exit simply retries later. Every worker reports
    // (bad checks, other errors) through a pipe; EOF = a worker died.
    // Pass: all workers finished with 0, every on-demand check 0, the
    // since-boot violation total unchanged (so every tick-time check during
    // the run was clean too), wait-queue invariants and frames intact.
    private const int ScWorkers = 10;
    private const int ScRounds = 60;
    private static int scSink;

    private static void RunSchedTest()
    {
        nint pair = Heap.Alloc(8);
        nint buf = Heap.Alloc(8);
        if (pair == 0 || buf == 0 || Sys.Pipe(pair) != 0)
        {
            TestVerdict.Fail();
            return;
        }
        int rfd = PeekLE32(pair);
        int wfd = PeekLE32(pair + 4);
        int totalBefore = Sys.SchedVerify(1);
        int runsBefore = Sys.SchedVerify(2);
        int freeBefore = Sys.MemFree();
        int slotsBefore = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_PROC, 9, 0);
        int parentBad = 0;
        if (Sys.SchedVerify(0) != 0)
            parentBad = parentBad + 1;

        int started = 0;
        int alive = 0;
        int maxAlive = 0;
        int reaped = 0;
        int forkFull = 0;
        int forkErr = 0;
        while (started < ScWorkers)
        {
            int c = Sys.Fork();
            if (c == 0)
                ScWorker(started, wfd);          // never returns
            if (c > 0)
            {
                started = started + 1;
                alive = alive + 1;
                if (alive > maxAlive)
                    maxAlive = alive;
            }
            else if (Sys.Errno() == 11 && alive > 0) // EAGAIN: table full - free a slot
            {
                forkFull = forkFull + 1;
                if (Sys.Wait(-1) > 0)
                {
                    alive = alive - 1;
                    reaped = reaped + 1;
                }
            }
            else
            {
                forkErr = forkErr + 1;
                break;
            }
            if (Sys.SchedVerify(0) != 0)
                parentBad = parentBad + 1;
        }
        Sys.Close(wfd);                          // workers hold the only write ends now
        while (alive > 0)
        {
            int w = Sys.Wait(-1);
            if (w <= 0)
            {
                forkErr = forkErr + 1;
                break;
            }
            alive = alive - 1;
            reaped = reaped + 1;
            if (Sys.SchedVerify(0) != 0)
                parentBad = parentBad + 1;
        }

        // One report per worker: (bad checks << 16) | other errors.
        int reports = 0;
        int workerBad = 0;
        int workerErr = 0;
        int workerFull = 0;
        while (reports < ScWorkers)
        {
            int got = 0;
            while (got < 8)
            {
                int r = Sys.Read(rfd, buf + got, 8 - got);
                if (r <= 0)
                    break;
                got = got + r;
            }
            if (got < 8)
                break;
            int rep = PeekLE32(buf);
            workerBad = workerBad + ((rep >> 16) & 0xFFFF);
            workerErr = workerErr + (rep & 0xFFFF);
            workerFull = workerFull + PeekLE32(buf + 4);
            reports = reports + 1;
        }
        Sys.Close(rfd);

        int nowBad = Sys.SchedVerify(0);
        int totalAfter = Sys.SchedVerify(1);
        int runsAfter = Sys.SchedVerify(2);
        int q = Sys.WaitQCheck();
        int freeAfter = Sys.MemFree();
        // SMP: workers on several CPUs at once can need more process slots than
        // before - a slot made keeps its block for good (33 frames: the machine
        // area and the 128 KB args frames - `test procmany`), not a loss
        int slotsMade = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_PROC, 9, 0) - slotsBefore;
        int delta = freeBefore - freeAfter - slotsMade * (131072 / 4096 + 1);
        int ok = 1;
        if (started != ScWorkers || reaped != ScWorkers || reports != ScWorkers || forkErr != 0)
            ok = 0;
        if (parentBad != 0 || workerBad != 0 || workerErr != 0 || nowBad != 0)
            ok = 0;
        if (totalAfter != totalBefore || q != 0 || delta < -2 || delta > 2)
            ok = 0;
        if (ok != 0)
        {
            Console.Write(" sched (");
            Console.Write(ScWorkers);
            Console.Write(" workers x ");
            Console.Write(ScRounds);
            Console.Write(" rounds sleep/yield/spin/fork+exit, max ");
            Console.Write(maxAlive);
            Console.Write(" alive, table-full retries ");
            Console.Write(forkFull + workerFull);
            Console.Write("; Scheduler.Verify ran ");
            Console.Write(runsAfter - runsBefore);
            Console.WriteLine(" times in-kernel, 0 violations)");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" sched: started=");
            Console.Write(started);
            Console.Write(" reaped=");
            Console.Write(reaped);
            Console.Write(" reports=");
            Console.Write(reports);
            Console.Write(" forkErr=");
            Console.Write(forkErr);
            Console.Write(" parentBad=");
            Console.Write(parentBad);
            Console.Write(" workerBad=");
            Console.Write(workerBad);
            Console.Write(" workerErr=");
            Console.Write(workerErr);
            Console.Write(" verifyNow=");
            Console.Write(nowBad);
            Console.Write(" newViolations=");
            Console.Write(totalAfter - totalBefore);
            Console.Write(" waitq=");
            Console.Write(q);
            Console.Write(" framesLost=");
            Console.Write(delta);
            Console.WriteLine("\n  (SCHED INVARIANT lines on the console name the rule)");
            TestVerdict.Fail();
        }
        Heap.Free(buf);
        Heap.Free(pair);
    }

    private static void ScWorker(int id, int wfd)
    {
        int badChecks = 0;
        int errs = 0;
        int full = 0;
        int r = 0;
        while (r < ScRounds)
        {
            int kind = (r + id) % 4;
            if (kind == 0)
            {
                if (Sys.Sleep(1 + (id % 3)) != 0)
                    errs = errs + 1;
            }
            else if (kind == 1)
            {
                Sys.Yield();
            }
            else if (kind == 2)
            {
                ScSpin(20000 + id * 1000);
            }
            else
            {
                int c = Sys.Fork();
                if (c == 0)
                    Sys.Exit();
                if (c > 0)
                {
                    if (Sys.Wait(c) != c)
                        errs = errs + 1;
                }
                else if (Sys.Errno() == 11)
                    full = full + 1;             // table full: expected under the pool
                else
                    errs = errs + 1;
            }
            if (Sys.SchedVerify(0) != 0)
                badChecks = badChecks + 1;
            r = r + 1;
        }
        nint b = Heap.Alloc(8);
        int rep = ((badChecks & 0xFFFF) << 16) | (errs & 0xFFFF);
        PokeLE32(b, rep);
        PokeLE32(b + 4, full);
        Sys.FWrite(wfd, b, 8);
        Sys.Exit();
    }

    // Burns CPU (whole timeslices -> the MLFQ drops this worker a level).
    private static void ScSpin(int n)
    {
        int x = 0;
        int k = 0;
        while (k < n)
        {
            x = x + (k ^ (x >> 3));
            k = k + 1;
        }
        scSink = scSink + x;
    }

    // ---- test pidreuse ----
    // A slot is only a Table index, so every per-slot kernel table must be
    // clean before the slot is handed out again (B gets A's slot, with a
    // new Pid - docs/EN/ProcessList.md). Each iteration:
    //   A = fork (pid P); A loads per-pid state: signal handlers (a real
    //   handler, so signals can be PENDING), an SHM object it owns, extra
    //   fds 14/15, then blocks - mode 0 in a pipe read (pipe wait queue),
    //   mode 1 in Recv (then our Send leaves a DEFERRED sender write for
    //   P), mode 2 in Sleep (sleep queue). We queue mailbox messages to it,
    //   raise SIGTERM (pending), kill it, wait/reap it.
    //   B = fork -> must get A's slot again (a new Pid), and must see none of A's state:
    //   its first Recv returns OUR marker (no queued mail, no stale wake -
    //   we also write A's old pipe while B is blocked in Recv), prBox still
    //   holds our sentinel (no deferred sender write flushed into B), all
    //   handlers SIG_DFL, A's SHM handle ENOENT (not owned by B), fds 14/15
    //   EBADF, ppid = us, Sleep(1) returns 0 (no pending signal / EINTR).
    //   B reports a bitmask through a pipe - EOF means B died (e.g. killed
    //   by a leaked pending signal), never a hang.
    // Plus wait-queue invariants after every kill, and frames/memory
    // verifier over the whole run.
    private const int PrIters = 300;
    private const int PrSentinel = 0x5EED5EED;
    private const int PrMarker = 0x7E000000;
    private const int PrNoData = 0x7FFFFFF0;
    private static nint prBox;
    private static nint prSb;
    private static nint prBuf;
    private static nint prPair;
    private static int prFailIter;
    private static int prFailCode;
    private static int prFailVal;
    private static int prPid;           // the slot every round reuses (-1 before the first)

    private static void RunPidReuseTest()
    {
        prBox = Heap.Alloc(4);
        prSb = Heap.Alloc(4);
        prBuf = Heap.Alloc(8);
        prPair = Heap.Alloc(8);
        PokeLE32(prBox, PrSentinel);
        int me = Sys.GetPid();
        prFailCode = 0;
        int before = Sys.MemFree();
        prPid = -1;
        int i = PrRun(me, 0, PrIters);
        int after = PrSettledFree(before);
        int delta = before - after;
        if (prFailCode == 0 && (delta < -2 || delta > 2))
        {
            // the count is the whole system's: on 8 CPUs another process
            // may have grown meanwhile (seen once: 3 frames). A leak here
            // grows with the iterations - another round must not lose more.
            before = Sys.MemFree();
            i = PrRun(me, i, PrIters / 3);
            after = PrSettledFree(before);
            delta = before - after;
        }
        int pid = prPid;
        int v = Sys.MemVerify();
        if (prFailCode == 0 && (delta < -2 || delta > 2))
            PrFail(i, 20, delta);
        if (prFailCode == 0 && v != 0)
            PrFail(i, 21, v);

        if (prFailCode == 0)
        {
            Console.Write(" pidreuse (");
            Console.Write(PrIters);
            Console.Write(" x kill+reap+reuse of slot ");
            Console.Write(pid);
            Console.Write(": signals, pending signal, wait queues, mailbox, IPC deferred write, SHM, fds; frames before=");
            Console.Write(before);
            Console.Write(" after=");
            Console.Write(after);
            Console.WriteLine(")");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" pidreuse: iter=");
            Console.Write(prFailIter);
            Console.Write(" code=");
            Console.Write(prFailCode);
            Console.Write(" value=");
            Console.Write(prFailVal);
            Console.WriteLine();
            Console.WriteLine("  codes: 1-3 pipe/fork, 4 A setup (value<0: -1..-3 signal, -4 shm, -5/-6 dup2), 6 wait A,");
            Console.WriteLine("  7/12 waitq invariants, 8 fork B, 9 B got another slot (or A's Pid), 10 wait B, 11 B saw A's state");
            Console.WriteLine("  (value bits: 1 mail/wake, 2 deferred write, 4 handlers, 8 shm, 16 fds, 32 ppid, 64 sleep;");
            Console.WriteLine("  value 2147483632 = B died before reporting), 13 pid drift, 20 frames lost, 21 memverify");
            TestVerdict.Fail();
        }
        Heap.Free(prPair);
        Heap.Free(prBuf);
        Heap.Free(prSb);
        Heap.Free(prBox);
    }

    // count rounds from iteration `from`; the reused pid in prPid. Returns
    // the next iteration number.
    private static int PrRun(int me, int from, int count)
    {
        int i = from;
        while (i < from + count && prFailCode == 0)
        {
            int p = PrIteration(me, i);
            if (p >= 0)
            {
                if (prPid < 0)
                    prPid = p;
                else if (p != prPid)
                    PrFail(i, 13, p);          // the slot drifted: something leaked
            }
            i = i + 1;
        }
        return i;
    }

    // The free-frame count once it is back within 2 of `before` - frames a
    // reaped child or another process still held come back within a
    // moment - or after half a second.
    private static int PrSettledFree(int before)
    {
        int now = Sys.MemFree();
        int tries = 0;
        while (tries < 10 && (before - now < -2 || before - now > 2))
        {
            Sys.Sleep(50);
            now = Sys.MemFree();
            tries = tries + 1;
        }
        return now;
    }

    private static void PrFail(int iter, int code, int value)
    {
        if (prFailCode != 0)
            return;
        prFailIter = iter;
        prFailCode = code;
        prFailVal = value;
    }

    // One A/B round; returns the reused pid, or -1 (PrFail already set).
    private static int PrIteration(int me, int iter)
    {
        int mode = iter % 3;
        if (Sys.Pipe(prPair) != 0)
        {
            PrFail(iter, 1, Sys.Errno());
            return -1;
        }
        int cr = PeekLE32(prPair);
        int cw = PeekLE32(prPair + 4);
        if (Sys.Pipe(prPair) != 0)
        {
            Sys.Close(cr);
            Sys.Close(cw);
            PrFail(iter, 2, Sys.Errno());
            return -1;
        }
        int wr = PeekLE32(prPair);
        int ww = PeekLE32(prPair + 4);

        int a = Sys.Fork();
        if (a < 0)
        {
            PrCloseAll(cr, cw, wr, ww);
            PrFail(iter, 3, a);
            return -1;
        }
        if (a == 0)
            PrChildA(cw, wr, mode);             // never returns
        int aSlot = ProcInfo(2, a);             // its slot: B must land there (with a new Pid)
        // We keep wr open: writing ww later must never hit "no reader"
        // (that would SIGPIPE us, whose handler is SIG_DFL on purpose).
        int h = PrReadInt(cr);
        if (h < 0 || h == PrNoData)
        {
            Sys.Kill(a);
            Sys.Wait(a);
            PrCloseAll(cr, cw, wr, ww);
            PrFail(iter, 4, h);
            return -1;
        }
        Sys.Sleep(2);                           // let A reach its blocking call
        Sys.Send(a, 0x6A000001);                // mode 1: completes A's Recv -> deferred write
        Sys.Send(a, 0x6A000002);                // queued in A's mailbox
        Sys.KillSig(a, 15);                     // SIGTERM, real handler -> pending
        Sys.Kill(a);                            // may fail if A already exited via the handler
        int wa = Sys.Wait(a);
        if (wa != a)
        {
            PrCloseAll(cr, cw, wr, ww);
            PrFail(iter, 6, wa);
            return -1;
        }
        int q = Sys.WaitQCheck();
        if (q != 0)
        {
            PrCloseAll(cr, cw, wr, ww);
            PrFail(iter, 7, q);
            return -1;
        }

        int b = Sys.Fork();
        if (b < 0)
        {
            PrCloseAll(cr, cw, wr, ww);
            PrFail(iter, 8, b);
            return -1;
        }
        if (b == 0)
            PrChildB(me, h, cw, iter);          // never returns
        int bSlot = ProcInfo(2, b);
        Sys.Close(cw);                          // only B writes now: EOF = B died
        Sys.Sleep(2);                           // B is blocked in Recv
        PokeByte(prBuf, 0x21);
        Sys.FWrite(ww, prBuf, 1);               // would wake B if A's pipe wait leaked
        Sys.Sleep(2);
        Sys.Send(b, PrMarker | iter);
        int wb = Sys.Wait(b);
        int rep = PrReadInt(cr);
        Sys.Close(cr);
        Sys.Close(wr);
        Sys.Close(ww);
        if (bSlot != aSlot || b == a)
        {
            PrFail(iter, 9, b);
            return -1;
        }
        if (wb != b)
        {
            PrFail(iter, 10, wb);
            return -1;
        }
        if (rep != 0)
        {
            PrFail(iter, 11, rep);
            return -1;
        }
        q = Sys.WaitQCheck();
        if (q != 0)
        {
            PrFail(iter, 12, q);
            return -1;
        }
        return bSlot;
    }

    private static void PrChildA(int cw, int wr, int mode)
    {
        int err = 0;
        int ex = Sys.ExitAddr();
        if (Sys.Signal(15, ex) != Sys.SIG_DFL)
            err = -1;
        if (Sys.Signal(17, ex) != Sys.SIG_DFL)
            err = -2;
        if (Sys.Signal(13, Sys.SIG_IGN) != Sys.SIG_DFL)
            err = -3;
        int h = Sys.ShmCreate(4096);
        if (h < 0)
            err = -4;
        if (Sys.Dup2(cw, 14) != 14)
            err = -5;
        if (Sys.Dup2(cw, 15) != 15)
            err = -6;
        int v = h;
        if (err != 0)
            v = err;
        PrWriteInt(cw, v);
        if (mode == 0)
            Sys.Read(wr, prBuf, 4);             // blocks in the pipe's wait queue
        else if (mode == 1)
            Sys.Recv(prBox);                    // blocks in Recv, out-pointer prBox
        while (true)
            Sys.Sleep(100000);                  // mode 2: the sleep queue
    }

    private static void PrChildB(int me, int h, int cw, int iter)
    {
        int bad = 0;
        int m = Sys.Recv(prSb);
        if (m != (PrMarker | iter) || Sys.UserProbeRead(prSb) != me)
            bad = bad | 1;
        if (Sys.UserProbeRead(prBox) != PrSentinel)
            bad = bad | 2;
        if (Sys.Signal(15, Sys.SIG_DFL) != Sys.SIG_DFL)
            bad = bad | 4;
        if (Sys.Signal(17, Sys.SIG_DFL) != Sys.SIG_DFL)
            bad = bad | 4;
        if (Sys.Signal(13, Sys.SIG_DFL) != Sys.SIG_DFL)
            bad = bad | 4;
        if (Sys.ShmDestroy(h) != -1 || Sys.Errno() != 2) // ENOENT: destroyed with A
            bad = bad | 8;
        if (Sys.Close(14) != -1 || Sys.Close(15) != -1)
            bad = bad | 16;
        if (Sys.GetPpid() != me)
            bad = bad | 32;
        // The handler checks above can only see the TABLE, which fork
        // overwrites from our own anyway. A leaked PENDING SIGTERM/SIGCHLD
        // would sit unnoticed while B's handlers are SIG_DFL - so install
        // the exit handler and force a resume (Sleep): a leaked pending bit
        // is delivered right there, B exits without reporting, and the
        // parent sees EOF (value 2147483632) instead of a report.
        int ex = Sys.ExitAddr();
        Sys.Signal(15, ex);
        Sys.Signal(17, ex);
        if (Sys.Sleep(1) != 0)
            bad = bad | 64;
        Sys.Signal(15, Sys.SIG_DFL);
        Sys.Signal(17, Sys.SIG_DFL);
        PrWriteInt(cw, bad);
        Sys.Exit();
    }

    private static int PrReadInt(int fd)
    {
        int got = 0;
        while (got < 4)
        {
            int r = Sys.Read(fd, prBuf + got, 4 - got);
            if (r <= 0)
                return PrNoData;
            got = got + r;
        }
        return PeekLE32(prBuf);
    }

    private static void PrWriteInt(int fd, int v)
    {
        PokeLE32(prBuf, v);
        Sys.FWrite(fd, prBuf, 4);
    }

    private static void PrCloseAll(int a, int b, int c, int d)
    {
        Sys.Close(a);
        Sys.Close(b);
        Sys.Close(c);
        Sys.Close(d);
    }

    // ---- test lifecycle ----
    // Four scenarios, each observed only through behaviour the kernel
    // guarantees (there is no process-query syscall):
    //   reaped    = wait() returned the pid AND a second wait(pid) is ECHILD
    //               (neither a zombie nor a living child any more);
    //   PID reuse = pids are handed out lowest-free-slot first and a DEAD
    //               (unreaped) slot is never reused, so forking short-lived
    //               probes until one gets the old pid proves the slot is
    //               really EMPTY (LcForkLandsOn);
    //   init reaped = the same reuse proof for an orphan that is NOT our
    //               child, polled because init's reap is asynchronous.
    // Scenario 1 exit, 2 kill, 3 parent exits, 4 parent killed (the kill
    // path used to skip reparenting), 5 rapid fork/exit (LcRapidIters).
    private const int LcRapidIters = 1000;
    private const int LcTagOrphanPid = 0x4C;   // 'L': middle reports orphan pid
    private const int LcTagOrphanSaw = 0x4F;   // 'O': orphan reports ppid==1 seen
    private const int LcTagAlive = 0x41;       // 'A': killed child reports it runs
    private const int LcTagGo = 0x47;          // 'G': the orphan may exit now
    private static int[] lcProbes;
    private static nint lcSb;
    private static int lcFailCode;
    private static int lcFailValue;

    private static void RunLifecycleTest()
    {
        lcProbes = new int[16];
        lcSb = Heap.Alloc(4);
        int me = Sys.GetPid();
        int fails = 0;

        int pid1 = LcScenarioExit();
        fails = fails + LcReport("fork -> child exits -> wait -> reaped -> slot reused (new Pid)", pid1);
        int pid2 = LcScenarioKill(me);
        fails = fails + LcReport("fork -> child killed -> wait -> reaped -> slot reused (new Pid)", pid2);
        int pid3 = LcScenarioOrphan(me, 0);
        fails = fails + LcReport("parent exits -> child continues under init -> exits -> init reaped", pid3);
        int pid4 = LcScenarioOrphan(me, 1);
        fails = fails + LcReport("parent killed -> child continues under init -> exits -> init reaped", pid4);

        Heap.Free(Heap.Alloc(4));              // heap already grown: no frames move below
        int before = Sys.MemFree();
        int pid5 = LcScenarioRapid();
        int after = Sys.MemFree();
        int delta = before - after;
        if (pid5 >= 0 && (delta < -2 || delta > 2))
        {
            lcFailCode = 56;
            lcFailValue = delta;
            pid5 = -1;
        }
        fails = fails + LcReport("rapid fork/exit x1000, same slot every time, no frames lost", pid5);
        if (pid5 >= 0)
        {
            Console.Write("  frames before=");
            Console.Write(before);
            Console.Write(" after=");
            Console.Write(after);
            Console.WriteLine();
        }

        int v = Sys.MemVerify();
        if (fails == 0 && v == 0)
            TestVerdict.Pass();
        else
        {
            Console.Write(" lifecycle: failed=");
            Console.Write(fails);
            Console.Write(" memverify=");
            Console.Write(v);
            Console.WriteLine();
            TestVerdict.Fail();
        }
        Heap.Free(lcSb);
    }

    // One result line; returns 1 on failure. pid < 0 = failed (lcFailCode).
    private static int LcReport(string what, int pid)
    {
        if (pid >= 0)
        {
            Console.Write("  P ");
            Console.Write(what);
            Console.Write(" (pid=");
            Console.Write(pid);
            Console.WriteLine(")");
            return 0;
        }
        Console.Write("  F ");
        Console.Write(what);
        Console.Write(": code=");
        Console.Write(lcFailCode);
        Console.Write(" value=");
        Console.Write(lcFailValue);
        Console.Write(" errno=");
        Console.Write(Sys.Errno());
        Console.WriteLine();
        return 1;
    }

    private static int LcFail(int code, int value)
    {
        lcFailCode = code;
        lcFailValue = value;
        return -1;
    }

    // Scenario 1 (codes 1x).
    private static int LcScenarioExit()
    {
        int c = Sys.Fork();
        if (c < 0)
            return LcFail(11, c);
        if (c == 0)
            Sys.Exit();
        int cs = ProcInfo(2, c);                // its slot: the next fork lands there (a new Pid)
        int w = Sys.Wait(c);
        if (w != c)
            return LcFail(12, w);
        if (LcIsReaped(c) == 0)
            return LcFail(13, c);
        if (LcForkLandsOn(cs, 1) == 0)
            return LcFail(14, c);
        return c;
    }

    // Scenario 2 (codes 2x): the child proves it is running (message), then
    // sleeps - so the kill hits a BLOCKED process, not one that never ran.
    private static int LcScenarioKill(int me)
    {
        int c = Sys.Fork();
        if (c < 0)
            return LcFail(21, c);
        if (c == 0)
        {
            ReportTo(me, (LcTagAlive << 24) | 1);
            while (true)
                Sys.Sleep(1000);
        }
        if (LcWaitMsg(LcTagAlive) != 1)
        {
            Sys.Kill(c);
            Sys.Wait(c);
            return LcFail(22, c);
        }
        int cs = ProcInfo(2, c);
        int k = Sys.Kill(c); // SYS_KILL: parent-only, KillOne teardown
        if (k < 0)
            return LcFail(23, k);
        int w = Sys.Wait(c);
        if (w != c)
            return LcFail(24, w);
        if (LcIsReaped(c) == 0)
            return LcFail(25, c);
        if (LcForkLandsOn(cs, 1) == 0)
            return LcFail(26, c);
        return c;
    }

    // Scenarios 3 (killParent=0, codes 3x) and 4 (killParent=1, codes 4x):
    // we fork a middle process, which forks the orphan and reports its pid
    // to us. The middle then exits (3) or waits to be killed by us (4). The
    // orphan must observe getppid()==1 (reparented to init), report that it
    // is still running, and exit; init - not us - must reap it.
    private static int LcScenarioOrphan(int me, int killParent)
    {
        int b = 30 + killParent * 10;
        int p = Sys.Fork();
        if (p < 0)
            return LcFail(b + 1, p);
        if (p == 0)
            LcMiddle(me, killParent);           // never returns
        int orphan = LcWaitMsg(LcTagOrphanPid);
        int os = ProcInfo(2, orphan);           // its slot (it exits only after our go)
        if (orphan <= 1 || os <= 0)             // middle's fork failed (or garbage)
        {
            LcRelease(orphan);
            Sys.Kill(p);
            Sys.Wait(p);
            return LcFail(b + 2, orphan);
        }
        if (killParent != 0)
        {
            int k = Sys.Kill(p);
            if (k < 0)
            {
                LcRelease(orphan);
                return LcFail(b + 3, k);
            }
        }
        int w = Sys.Wait(p);                    // we reap the middle process
        if (w != p)
        {
            LcRelease(orphan);
            return LcFail(b + 4, w);
        }
        int saw = LcWaitMsg(LcTagOrphanSaw);    // orphan continued under init
        LcRelease(orphan);                      // now it may exit (and init reap it)
        if (saw != 1)
            return LcFail(b + 5, saw);
        if (Sys.Wait(orphan) != -1 || Sys.Errno() != 10) // never our child: ECHILD
            return LcFail(b + 6, orphan);
        if (LcForkLandsOn(os, 100) == 0)        // init reaped it (asynchronously)
            return LcFail(b + 7, orphan);
        return orphan;
    }

    private static void LcMiddle(int me, int waitForKill)
    {
        int c = Sys.Fork();
        if (c == 0)
            LcOrphan(me);                        // never returns
        ReportTo(me, (LcTagOrphanPid << 24) | (c & 0xFFFFFF));
        if (waitForKill != 0)
        {
            while (true)
                Sys.Sleep(1000);
        }
        Sys.Exit();
    }

    private static void LcOrphan(int me)
    {
        int tries = 0;
        while (Sys.GetPpid() != 1 && tries < 500)
        {
            Sys.Sleep(2);
            tries = tries + 1;
        }
        int ok = 0;
        if (Sys.GetPpid() == 1)
            ok = 1;
        ReportTo(me, (LcTagOrphanSaw << 24) | ok);
        // not before the test has read our slot: on 8 CPUs we exited and
        // init reaped us before it looked (lifecycle code 32)
        LcWaitMsg(LcTagGo);
        Sys.Exit();
    }

    // The orphan of scenarios 3/4 may exit (it waits for this).
    private static void LcRelease(int orphan)
    {
        if (orphan > 1)
            ReportTo(orphan, LcTagGo << 24);
    }

    // Scenario 5 (codes 5x): LcRapidIters x (fork, child exits, wait). With
    // synchronous reap and lowest-free-slot allocation every child lands in
    // the same slot (each with a new Pid) - a drifting slot means one leaked
    // (or was not reaped).
    private static int LcScenarioRapid()
    {
        int first = -1;                         // the slot every child lands in
        int firstPid = -1;
        int i = 0;
        while (i < LcRapidIters)
        {
            int c = Sys.Fork();
            if (c < 0)
                return LcFail(51, i);
            if (c == 0)
                Sys.Exit();
            int cs = ProcInfo(2, c);
            int w = Sys.Wait(c);
            if (w != c)
                return LcFail(52, i);
            if (first < 0)
            {
                first = cs;
                firstPid = c;
            }
            else if (cs != first || c == firstPid)
                return LcFail(53, i);
            i = i + 1;
        }
        if (LcIsReaped(firstPid) == 0)
            return LcFail(54, first);
        if (LcForkLandsOn(first, 1) == 0)
            return LcFail(55, first);
        return first;
    }

    // Reaped from the parent's view: wait(pid) is ECHILD - no zombie left,
    // no living child with that pid.
    private static int LcIsReaped(int pid)
    {
        if (Sys.Wait(pid) != -1)
            return 0;
        if (Sys.Errno() != 10)
            return 0;
        return 1;
    }

    // 1 if a fork lands in slot `target` within `rounds` attempts (slots, not
    // Pids: a Pid is never handed out again so soon - docs/EN/ProcessList.md). Each attempt
    // forks probes (which exit at once and stay zombies until we reap them,
    // so every fork takes the NEXT free slot) until one gets target, or a
    // pid above target shows target's slot is still taken; then reaps them.
    private static int LcForkLandsOn(int target, int rounds)
    {
        int r = 0;
        while (r < rounds)
        {
            int n = 0;
            int hit = 0;
            while (n < 16)
            {
                int p = Sys.Fork();
                if (p == 0)
                    Sys.Exit();
                if (p < 0)
                    break;
                lcProbes[n] = p;
                n = n + 1;
                int ps = ProcInfo(2, p);
                if (ps == target)
                {
                    hit = 1;
                    break;
                }
                if (ps > target)
                    break;
            }
            int k = 0;
            while (k < n)
            {
                Sys.Wait(lcProbes[k]);
                k = k + 1;
            }
            if (hit != 0)
                return 1;
            Sys.Sleep(10);
            r = r + 1;
        }
        return 0;
    }

    // Next message with this tag (others are dropped); low 24 bits, or -1.
    // Recv BLOCKS on an empty mailbox (it only returns <0 when blocking
    // would deadlock), so this is only used for messages that are always
    // sent - never to drain a mailbox that may be empty.
    private static int LcWaitMsg(int tag)
    {
        int tries = 0;
        while (tries < 300)
        {
            int m = Sys.Recv(lcSb);
            if (m >= 0 && ((m >> 24) & 255) == tag)
                return m & 0xFFFFFF;
            if (m < 0)
            {
                Sys.Sleep(10);
                tries = tries + 1;
            }
        }
        return -1;
    }

    // ---- test cowstress ----
    private const int CowPages = 20;
    private const int CowRounds = 100;
    private const int CowWritesPerProcess = 6;
    private static int cowRegion;   // CowPages anonymous pages
    private static int[] cowShadow; // what THIS process expects in each page
    private static int cowSeed;

    /// <summary>
    /// test cowstress: COW refcounting under a 3-level fork tree, repeated.
    /// The parent owns 20 private pages; every round it forks a child that
    /// forks a grandchild, and each of the three writes a pseudo-random set
    /// of pages (role-tagged values) and checks all 20 against its own
    /// expected copy - pages it did not write must still hold the pre-fork
    /// values, whatever the others wrote. The grandchild exits first, then
    /// the child (each re-checking after the one below it is gone), then the
    /// parent writes again and re-checks. After 100 rounds the free-frame
    /// count must be back where it started (every COW copy and every dead
    /// process's frames returned) and the kernel memory verifier must
    /// report no violation.
    /// </summary>
    private static void RunCowStressTest()
    {
        cowShadow = new int[CowPages];
        cowRegion = Sys.MmapLow(CowPages * 4096, Sys.PROT_READ | Sys.PROT_WRITE, Sys.MAP_PRIVATE | Sys.MAP_ANONYMOUS);
        if (cowRegion < 0)
        {
            TestVerdict.Fail();
            return;
        }
        int p = 0;
        while (p < CowPages)
        {
            CowWrite(p, 0x50000000 | p);  // private frame per page before any fork
            p = p + 1;
        }
        Heap.Free(Heap.Alloc(4));          // pre-grow the heap WaitReport uses
        cowSeed = (int)Sys.Uptime() | 1;
        int freeBefore = Sys.MemFree();

        int round = 0;
        int failRound = -1;
        int failCode = 0;
        while (round < CowRounds && failRound < 0)
        {
            int code = CowRound(round);
            if (code != 0)
            {
                failRound = round;
                failCode = code;
            }
            round = round + 1;
        }

        int freeAfter = Sys.MemFree();
        int v = Sys.MemVerify();
        int delta = freeBefore - freeAfter;
        if (failRound < 0 && v == 0 && delta >= -2 && delta <= 2)
        {
            Console.Write(" cowstress (");
            Console.Write(CowRounds);
            Console.Write(" rounds, free frames before=");
            Console.Write(freeBefore);
            Console.Write(" after=");
            Console.Write(freeAfter);
            Console.WriteLine(")");
            TestVerdict.Pass();
            return;
        }
        Console.Write(" cowstress: round=");
        Console.Write(failRound);
        Console.Write(" code=");
        Console.Write(failCode);
        Console.Write(" (1 fork, 2 parent check, 3 child report, 4 wait, 5 parent after exit, 6 parent rewrite)");
        Console.Write(" frames lost=");
        Console.Write(delta);
        Console.Write(" verify=");
        Console.Write(v);
        Console.WriteLine();
        TestVerdict.Fail();
    }

    // One fork-tree round, seen from the parent: 0 = ok, else a failure code.
    private static int CowRound(int round)
    {
        int child = Sys.Fork();
        if (child < 0)
            return 1;
        if (child == 0)
            CowChild(round);                // never returns
        CowRandomWrites(1, round);
        int ok = CowCheck();                 // our values while the children run
        int rep = WaitReport();              // child's verdict (includes grandchild's)
        int w = Sys.Wait(child);
        int ok2 = CowCheck();                // after both children are gone
        CowRandomWrites(1, round + 1000);    // write again once they exited
        int ok3 = CowCheck();
        if (ok != 1) return 2;
        if (rep != (0x43000000 | 1))
            return 3;
        if (w != child)
            return 4;
        if (ok2 != 1)
            return 5;
        if (ok3 != 1)
            return 6;
        return 0;
    }

    // Child of a round: forks the grandchild, writes, checks, reports, exits.
    private static void CowChild(int round)
    {
        int parent = Sys.GetPpid();
        int gc = Sys.Fork();
        if (gc == 0)
        {
            int gp = Sys.GetPpid();
            CowRandomWrites(3, round);
            ReportTo(gp, 0x47000000 | CowCheck());
            Sys.Exit();
        }
        CowRandomWrites(2, round);
        int cok = CowCheck();
        int grep = WaitReport();
        int gw = -1;
        if (gc > 0)
            gw = Sys.Wait(gc);
        int cok2 = CowCheck();               // grandchild's writes and exit must not show
        int all = 0;
        if (gc > 0 && gw == gc && cok == 1 && cok2 == 1 && grep == (0x47000000 | 1))
            all = 1;
        ReportTo(parent, 0x43000000 | all);
        Sys.Exit();
    }

    // role 1 = parent, 2 = child, 3 = grandchild: role-tagged values into
    // pseudo-random pages (the role is mixed into the generator, so the
    // three processes pick different pages from the same inherited seed).
    private static void CowRandomWrites(int role, int round)
    {
        int k = 0;
        while (k < CowWritesPerProcess)
        {
            cowSeed = cowSeed * 1103515245 + 12345 + role;
            int page = ((cowSeed >> 16) & 0x7FFF) % CowPages;
            CowWrite(page, (role << 28) | ((round & 0xFFFF) << 8) | page);
            k = k + 1;
        }
    }

    private static void CowWrite(int page, int value)
    {
        Sys.UserProbeWrite(cowRegion + page * 4096, value);
        cowShadow[page] = value;
    }

    // 1 if every page holds exactly what this process last wrote/expects.
    private static int CowCheck()
    {
        int p = 0;
        while (p < CowPages)
        {
            if (Sys.UserProbeRead(cowRegion + p * 4096) != cowShadow[p])
                return 0;
            p = p + 1;
        }
        return 1;
    }

    /// <summary>
    /// test memv: the kernel memory verifier (Sys.MemVerify - frame bitmap,
    /// refcounts, every process page table, W^X) must report 0 violations
    /// at rest and across the memory events that change refcounts: heap
    /// growth, fork (pages COW-shared, refcount 2), a COW break in the
    /// child (checked from inside the child) and the child's exit.
    /// </summary>
    private static void RunMemVerifyTest()
    {
        int v0 = Sys.MemVerify();
        nint big = Heap.Alloc(20000);            // grows the heap by several pages
        if (big != 0)
            PokeByte(big, 1);
        int v1 = Sys.MemVerify();
        int child = Sys.Fork();
        if (child == 0)
        {
            if (big != 0)
                PokeByte(big, 2);                  // COW break in the child
            ReportTo(Sys.GetPpid(), 0x4D000000 | (Sys.MemVerify() & 0xFFFF));
            Sys.Exit();
        }
        int v2 = Sys.MemVerify();               // pages shared while the child lives
        int rc = WaitReport();
        int w = Sys.Wait(child);
        int v3 = Sys.MemVerify();               // child gone, its references dropped
        if (big != 0)
            Heap.Free(big);

        int vc = -1;
        if ((rc & 0xFF000000) == 0x4D000000)
            vc = rc & 0xFFFF;
        if (big != 0 && child > 0 && w == child && v0 == 0 && v1 == 0 && v2 == 0 && vc == 0 && v3 == 0)
        {
            TestVerdict.Pass();
            return;
        }
        Console.Write(" memv: start=");
        Console.Write(v0);
        Console.Write(" heap=");
        Console.Write(v1);
        Console.Write(" fork=");
        Console.Write(v2);
        Console.Write(" child=");
        Console.Write(vc);
        Console.Write(" exit=");
        Console.Write(v3);
        Console.WriteLine(" (violations; see MEM VERIFY lines)");
        TestVerdict.Fail();
    }

    // A SEL_WAITQ_READER child that inherits readFd (expectMail: see there).
    private static int SpawnWaitqReader(int readFd, int expectMail)
    {
        Sys.SetPendingShare(readFd);
        return SpawnTestChild(SEL_WAITQ_READER, expectMail);
    }

    // Next report from a waitq child, or -1 if none arrives within ~1s.
    private static int WaitReport()
    {
        nint sb = Heap.Alloc(4);
        int m = -1;
        int tries = 0;
        while (tries < 100)
        {
            m = Sys.Recv(sb);
            if (m >= 0)
                break;
            Sys.Sleep(10);
            tries = tries + 1;
        }
        Heap.Free(sb);
        return m;
    }

    private static void RunLseekTest()
    {
        // write ABC then seek mid and read
        nint path = Heap.Alloc(12);
        if (path == 0)
        {
            TestVerdict.FailErrLine();
            return;
        }
        PokeByte(path, 76); 
        PokeByte(path + 1, 83);
        PokeByte(path + 2, 69); // LSE
        PokeByte(path + 3, 75);
        PokeByte(path + 4, 46); 
        PokeByte(path + 5, 84); // K.T
        PokeByte(path + 6, 88); 
        PokeByte(path + 7, 84); 
        PokeByte(path + 8, 0); // XT
        int fd = Sys.OpenPtr(path, 13);
        if (fd < 0)
        {
            Heap.Free(path); WriteErrnoFail();
            return;
        }
        nint buf = Heap.Alloc(8);
        PokeByte(buf, 65); PokeByte(buf + 1, 66); 
        PokeByte(buf + 2, 67); // ABC
        Sys.FWrite(fd, buf, 3);
        Sys.Close(fd);
        fd = Sys.OpenPtr(path, 0);
        Sys.Unlink(path);                // open: the data stays until the close (no LSEK.TXT left in the directory)
        Heap.Free(path);
        if (fd < 0)
        {
            Heap.Free(buf); WriteErrnoFail();
            return;
        }
        int pos = Sys.Lseek(fd, 1, 0); // SEEK_SET 1
        int n = Sys.Read(fd, buf, 2);
        int st = Sys.Fstat(fd);
        // 64-bit variants: Int64 through an 8-byte buffer. Expect
        // Lseek64(SEEK_SET 2) -> position 2, Fstat64 -> size 3.
        int ok64 = 0;
        nint b64 = Heap.Alloc(8);
        if (b64 != 0)
        {
            PokeLE32(b64, 2);
            PokeLE32(b64 + 4, 0);
            int r1 = Sys.Lseek64(fd, b64, 0);
            int p1 = PeekLE32(b64);
            int p1hi = PeekLE32(b64 + 4);
            int r2 = Sys.Fstat64(fd, b64);
            int s2 = PeekLE32(b64);
            int s2hi = PeekLE32(b64 + 4);
            if (r1 == 0 && p1 == 2 && p1hi == 0 && r2 == 0 && s2 == 3 && s2hi == 0)
                ok64 = 1;
            Heap.Free(b64);
        }
        Sys.Close(fd);
        // expect pos=1, read "BC", size=3
        if (pos == 1 && n == 2 && PeekByte(buf) == 66 && PeekByte(buf + 1) == 67 && st == 3 && ok64 == 1)
        {
            TestVerdict.Pass("lseek (seek/read/fstat + 64-bit variants)");
        }
        else
        {
            Console.Write("pos=");
            Console.Write(pos);
            Console.Write(" n=");
            Console.Write(n);
            Console.Write(" st=");
            Console.Write(st);
            Console.Write(" ok64=");
            Console.Write(ok64);
            Console.WriteLine();
            TestVerdict.FailErrLine();
        }
        Heap.Free(buf);
    }

    // ============================= helpers =============================

    /// <summary>Write one byte to a user address via the direct-mov probes
    /// (Ring-3, no syscall — same pattern Heap.cs already uses).</summary>
    // Every page of this process's heap (base .. the break) written once with
    // the byte it holds: a grown page maps the zero frame until its first
    // write (Process.Sbrk), so a leak check (MemFree before = after) would
    // otherwise count this process's own first touches - its runtime's
    // allocations during the test - as frames the kernel kept.
    private static void TouchHeap()
    {
        nint end = Sys.Sbrk(0);
        nint p = unchecked((nint)SbHeapBase);
        while (p < end)
        {
            PokeByte(p, PeekByte(p));
            p = p + 4096;
        }
    }

    private static void PokeByte(nint addr, int val)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        nint w = Sys.UserProbeRead(al);
        w = (w & ~(255 << sh)) | ((val & 255) << sh);
        Sys.UserProbeWrite(al, (int)(w));
    }

    private static int PeekByte(nint addr)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        return (Sys.UserProbeRead(al) >> sh) & 255;
    }

    private static void WriteErrnoFail()
    {
        TestVerdict.FailErr("errno=");
        Console.Error.Write(Sys.Errno());
        Console.Error.WriteLine();
    }
}
