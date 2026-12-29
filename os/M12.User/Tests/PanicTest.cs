namespace M12.User;

/// <summary>
/// The kernel's own screen (Core/PanicScreen.cs) and its lock watcher
/// (Core/SMP/Lockup.cs) - on purpose, so not in `test all`: the machine
/// stops (a reboot is needed), but for `test lockup`. CAP_SYS_ADMIN (PI_SMP 160).
///   test panicfault   a page fault in the kernel
///   test panicstop    the kernel's own "no way on"
///   test panicbusy    a page fault in the kernel while a warning's box is being drawn
///   test lockup       the big kernel lock held for 15 s: after 10 s a CPU that
///                     waits draws where every CPU is; then the machine goes on
///   test lockupstop   held for 60 s: after 40 s it stops
/// What is on the screen is checked from outside: build/check-panic.sh.
/// </summary>
public static partial class Test
{
    // 1 iff the test named is one of these (run)
    private static int RunPanicTest()
    {
        int how = ArgIs("panicfault") != 0 ? 1 : ArgIs("panicstop") != 0 ? 2 : ArgIs("panicbusy") != 0 ? 4
            : ArgIs("lockup") != 0 ? 15000 : ArgIs("lockupstop") != 0 ? 60000 : 0;
        if (how == 0)
            return 0;
        if (Fsck.HaveAdmin("panic", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return 1;
        Console.WriteLine(how == 15000 ? "lockup: the kernel lock is held for 15 s now" : "panic: the kernel stops now");
        Console.GetCursorPosition(out int x, out int y);         // (on the screen)
        int r = SmpInfo(160, how);
        Sys.Sleep(200);                           // (the CPU that warned says "went on" on COM1, too)
        if (how == 15000 && r == 1)
            TestVerdict.Pass("lockup (the kernel lock held 15 s: a waiting CPU drew where every CPU is, and the machine went on)");
        else if (how == 15000)
            TestVerdict.Fail("lockup: nobody reported the kernel lock held for 15 s ({0})", r);
        else
            TestVerdict.Fail("panic: the kernel went on ({0}, cursor {1},{2})", r, x, y);
        return 1;
    }

    // 1 iff the test's name is s
    private static int ArgIs(string s)
    {
        if (argLen != s.Length)
            return 0;
        int i = 0;
        while (i < s.Length)
        {
            if (Arg(i) != s[i])
                return 0;
            i = i + 1;
        }
        return 1;
    }
}
