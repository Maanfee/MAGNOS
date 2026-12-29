namespace M12.User;

/// <summary>
/// test spawnbench - where the time of starting a program goes (a
/// measurement, not in `test all`): each step alone, repeated, the average
/// in microseconds (Sys.Uptime is in ms, so every step runs long enough):
///   syscall    getpid
///   stat       one path lookup in the VFS server (/usr/bin/false)
///   open       open + close of that file
///   read       /lib64/libc.so.6 (2.2 MB) read whole in 64 KB pieces, twice
///   fork       fork + the child's exit + wait (this process: TEST.ELF)
///   spawn C#   BIN/ECHO.ELF (a C# program, 180 KB)
///   static     /usr/static/false (glibc, static, 690 KB)
///   dynamic    /usr/bin/false (glibc, dynamic: ld.so + libc.so.6)
///   fork+exec  fork, then execve /usr/bin/false in the child (the shell's
///              pipeline path)
/// </summary>
public static class SpawnBench
{
    private static nint buf;

    public static void Run()
    {
        buf = Heap.Alloc(65536);
        nint p = Sys.StrPtr("/usr/bin/false");

        long t = Sys.Uptime();
        for (int i = 0; i < 20000; i++)
            Sys.GetPid();
        Report("syscall (getpid)", (int)(Sys.Uptime() - t), 20000);

        t = Sys.Uptime();
        for (int i = 0; i < 300; i++)
            Sys.StatMode(p);
        Report("stat /usr/bin/false", (int)(Sys.Uptime() - t), 300);

        t = Sys.Uptime();
        for (int i = 0; i < 300; i++)
            Sys.Close(Sys.OpenPtr(p, 0));
        Report("open + close", (int)(Sys.Uptime() - t), 300);

        for (int round = 0; round < 2; round++)
        {
            t = Sys.Uptime();
            int fd = Sys.Open("/lib64/libc.so.6", 0);
            int total = 0;
            int n = 1;
            while (fd >= 0 && n > 0)
            {
                n = Sys.Read(fd, buf, 65536);
                if (n > 0)
                    total = total + n;
            }
            if (fd >= 0)
                Sys.Close(fd);
            int ms = (int)(Sys.Uptime() - t);
            Console.WriteLine("  read libc.so.6 ({0} bytes): {1} ms = {2} KB/s", total, ms, ms > 0 ? total / ms : 0);
        }

        // writing: 2 MB to a new FAT file, then closed and removed
        t = Sys.Uptime();
        int wfd = Sys.Open("/VAR/TMP/SPAWNB.BIN", 13);       // O_WRONLY | O_CREAT | O_TRUNC
        int wrote = 0;
        for (int i = 0; wfd >= 0 && i < 32; i++)
        {
            int w = Sys.FWrite(wfd, buf, 65536);
            if (w > 0)
                wrote = wrote + w;
        }
        if (wfd >= 0)
            Sys.Close(wfd);
        int wms = (int)(Sys.Uptime() - t);
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SPAWNB.BIN"));
        Console.WriteLine("  write a file ({0} bytes) + close: {1} ms = {2} KB/s", wrote, wms, wms > 0 ? wrote / wms : 0);

        Prof(69);
        t = Sys.Uptime();
        int done = 0;
        for (int i = 0; i < 30; i++)
        {
            int c = Sys.Fork();
            if (c == 0)
                Sys.ExitStatus(0);
            if (c > 0 && Sys.Wait(c) == c)
                done++;
        }
        Report("fork + exit + wait", (int)(Sys.Uptime() - t), done);
        // the kernel's share of it (Core/Prof.cs), per run
        if (done > 0)
            Console.WriteLine($"    kernel: fork {Prof(70) / done} us (create {Prof(82) / done}, clone {Prof(71) / done}, vma {Prof(72) / done}, kstack/sig {Prof(73) / done}, copies {Prof(78) / done}, fds {Prof(79) / done}, verify {Prof(80) / done}, vma check {Prof(74) / done}); exit {Prof(75) / done} us; reap {Prof(76) / done} us + {Prof(77) / done} us (kernel stack {Prof(83) / done})");

        Spawns("spawn C# BIN/ECHO.ELF", "BIN/ECHO.ELF", 10);
        Spawns("spawn static /usr/static/false", "/usr/static/false", 10);
        Spawns("spawn dynamic /usr/bin/false", "/usr/bin/false", 10);
        DynamicProfile("/usr/bin/false", 10);

        // the screen: 100 lines of 70 characters, until fb.elf has drawn
        // them all (CursorTop waits for its RENDERED count) - every line
        // scrolls the 80x25 text screen
        int top0 = Console.CursorTop;
        t = Sys.Uptime();
        for (int i = 0; i < 100; i++)
            Console.WriteLine("  fb line {0}: ..........................................................", i);
        int top1 = Console.CursorTop;
        int vms = (int)(Sys.Uptime() - t);
        Console.WriteLine("  console: 100 lines drawn in {0} ms = {1} us a line (rows {2} -> {3})", vms, vms * 10, top0, top1);

        Heap.Free(buf);
        TestVerdict.Pass("spawnbench (timings above)");
    }

    // the same program by fork + execve (the shell's pipeline path)
    private static void ForkExec(string path, int n)
    {
        nint argv = Heap.Alloc(8);               // { 0 }: one 8-byte slot (step 4.6)
        Sys.UserProbeWrite(argv, 0);
        Sys.UserProbeWrite(argv + 4, 0);
        nint p = Heap.Utf8(path);
        long t = Sys.Uptime();
        int done = 0;
        for (int i = 0; i < n; i++)
        {
            int c = Sys.Fork();
            if (c == 0)
            {
                Sys.Execve(p, argv);
                Sys.ExitStatus(126);
            }
            if (c > 0 && Sys.Wait(c) == c && Sys.WaitStatus() != 126)
                done++;
        }
        Report("  by fork + execve instead", (int)(Sys.Uptime() - t), done);
        Heap.Free(argv);
    }

    private static void Spawns(string what, string path, int n)
    {
        nint argv = Heap.Alloc(8);               // { 0 }: one 8-byte slot (step 4.6)
        Sys.UserProbeWrite(argv, 0);
        Sys.UserProbeWrite(argv + 4, 0);
        nint p = Heap.Utf8(path);
        long t = Sys.Uptime();
        int done = 0;
        int inCall = 0;
        for (int i = 0; i < n; i++)
        {
            long t0 = Sys.Uptime();
            int pid = Sys.ExecVPtr(p, argv);
            inCall = inCall + (int)(Sys.Uptime() - t0);
            if (pid > 0 && Sys.Wait(pid) == pid)
                done++;
        }
        Report(what, (int)(Sys.Uptime() - t), done);
        Report("  of it in the spawn call", inCall, done);
        ForkExec(path, n);
        Heap.Free(argv);
    }

    // where a dynamic program's time goes, per run: its Linux syscalls by
    // number (calls, time until the result was in the process) and the
    // copy-on-write faults (Core/Prof.cs)
    private static void DynamicProfile(string path, int n)
    {
        nint argv = Heap.Alloc(8);               // { 0 }: one 8-byte slot (step 4.6)
        Sys.UserProbeWrite(argv, 0);
        Sys.UserProbeWrite(argv + 4, 0);
        nint p = Heap.Utf8(path);
        Prof(69);
        long t = Sys.Uptime();
        int done = 0;
        for (int i = 0; i < n; i++)
        {
            int pid = Sys.ExecVPtr(p, argv);
            if (pid > 0 && Sys.Wait(pid) == pid)
                done++;
        }
        int ms = (int)(Sys.Uptime() - t);
        Heap.Free(argv);
        if (done == 0)
            return;
        int sysUs = 0;
        for (int nr = 0; nr < 512; nr++)
            sysUs = sysUs + Prof(2000 + nr);
        Console.Write("  profile of ");
        Console.Write(path);
        Console.WriteLine(": {0} us a run; Linux syscalls {1} us; COW faults {2} ({3} us); exit {4} us; reap {5} us",
            ms * 1000 / done, sysUs / done, Prof(311) / done, Prof(81) / done, Prof(75) / done, (Prof(76) + Prof(77)) / done);
        for (int nr = 0; nr < 512; nr++)
        {
            int c = Prof(1000 + nr);
            if (c > 0)
                Console.WriteLine("    syscall {0}: {1} calls, {2} us a run", nr, c / done, Prof(2000 + nr) / done);
        }
    }

    private static int Prof(int what)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, what, 0);
    }

    // the average of `count` runs taking `ms` together, in microseconds
    private static void Report(string what, int ms, int count)
    {
        if (count <= 0)
        {
            Console.WriteLine("  {0}: failed", 0);
            Console.WriteLine(what);
            return;
        }
        Console.Write("  ");
        Console.Write(what);
        Console.WriteLine(": {0} us each ({1} runs, {2} ms)", (long)ms * 1000 / count, count, ms);
    }
}
