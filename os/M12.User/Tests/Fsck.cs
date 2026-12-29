namespace M12.User;

/// <summary>
/// test fsck - the kernel's FAT32 checker (FAT32.Verify, SYS_FAT_VERIFY).
///  1. the volume as built and used so far must check clean;
///  2. scratch objects made through M12's own FAT write path (FSCKA.TXT,
///     FSCKB.TXT: several clusters each; directory FSCKD) - still clean;
///  3. for every rule: the kernel corrupts a scratch object in exactly that
///     way (size, directory entry, cycle, missing EOC, bad cluster number,
///     cross-link, lost cluster, FAT copies), the checker must report that
///     category, and after the undo the volume must be clean again;
///  4. scratch objects removed, final report printed - clean.
/// </summary>
public static class Fsck
{
    private static int fails;

    /// <summary>
    /// Fault injection (and crashfs's power cut / remount) needs
    /// CAP_SYS_ADMIN, which the shell grants these tests. 1 = held, run the
    /// test. 0 = not held (started some other way): the gated op must then
    /// be refused with EPERM, and that refusal is the verdict.
    /// </summary>
    internal static int HaveAdmin(string test, int sysNo, int op)
    {
        if (Sys.AwaitCaps(Sys.CAP_SYS_ADMIN, 200) != 0)
            return 1;
        if (Sys.RawSyscall3(sysNo, op, 0, 0) == -1 && Sys.Errno() == 1)
        {
            Console.Write(test);
            TestVerdict.Pass(" (no CAP_SYS_ADMIN: fault injection refused with EPERM - not run)");
        }
        else
            TestVerdict.Fail(" fault injection NOT refused without CAP_SYS_ADMIN");
        return 0;
    }

    public static void Run()
    {
        if (HaveAdmin("fsck", M12.Abi.SyscallABI.SYS_FAT_VERIFY, 30) == 0)
            return;
        fails = 0;
        nint pa = Sys.StrPtr("FSCKA.TXT");
        nint pb = Sys.StrPtr("FSCKB.TXT");
        nint pd = Sys.StrPtr("FSCKD");

        int r = Sys.FatVerify(0, 0, 0);
        if (r != 0)
        {
            // say what is wrong with the volume before anything was injected
            Console.Write(" fsck: the volume is not clean before the test, verify = ");
            Console.Write(r);
            Console.WriteLine();
            if (r > 0)
                Sys.FatVerify(1, 0, 0);
            else
            {
                // -1: the checker did not run - or the FAT server died in it
                int fp = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAST_FAULT, 0, 0);
                if (fp >= 0)
                {
                    Console.Write(" fsck: last CPU-fault kill: pid ");
                    Console.Write(fp);
                    Console.Write(", rip ");
                    Console.Write(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAST_FAULT, 1, 0));
                    Console.Write(", address ");
                    Console.Write(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_LAST_FAULT, 2, 0));
                    Console.WriteLine();
                }
            }
            TestVerdict.Fail();
            return;
        }

        // fixtures: 9000 bytes = at least 3 clusters for any cluster size <= 4K
        Sys.FatDelete(pa);
        Sys.FatDelete(pb);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_RMDIR, pd, 0, 0);
        nint buf = Heap.Alloc(9000);
        int i = 0;
        while (i < 9000)
        {
            Sys.UserProbeWrite(buf + i, 0x4B435346);   // "FSCK"
            i = i + 4;
        }
        int wa = Sys.FatWriteFile(pa, buf, 9000);
        int wb = Sys.FatWriteFile(pb, buf, 9000);
        int md = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_MKDIR, pd, 0, 0);
        Heap.Free(buf);
        if (wa != 9000 || wb != 9000 || md != 0)
        {
            TestVerdict.Fail(); Console.Write(" fsck: fixture (write ");
            Console.Write(wa);
            Console.Write("/");
            Console.Write(wb);
            Console.Write(" mkdir ");
            Console.Write(md);
            Console.WriteLine(")");
            Cleanup(pa, pb, pd);
            return;
        }
        r = Sys.FatVerify(1, 0, 0);
        if (r != 0)
        {
            TestVerdict.Fail(); Console.Write(" fsck: M12's own writes left the volume inconsistent: ");
            Console.Write(r);
            Console.WriteLine(" problem(s)");
            Sys.FatVerify(0, 0, 0);
            Cleanup(pa, pb, pd);
            return;
        }

        Console.Write("  injected -> problems found (that category):");
        Case(Sys.FSCK_SIZE, pa, 0, "size");
        Case(Sys.FSCK_DIRENT, pd, 0, "dirent");
        Case(Sys.FSCK_CYCLE, pa, 0, "cycle");
        Case(Sys.FSCK_FREECHAIN, pa, 0, "no-EOC");
        Case(Sys.FSCK_BADCLUS, pa, 0, "badclus");
        Case(Sys.FSCK_CROSSLINK, pa, pb, "crosslink");
        Case(Sys.FSCK_LOST, pa, 0, "lost");
        Case(Sys.FSCK_FATCOPY, pa, 0, "fatcopy");
        Console.WriteLine();

        Cleanup(pa, pb, pd);
        r = Sys.FatVerify(0, 0, 0);
        if (r != 0)
            fails = fails + 1;

        if (fails == 0)
            TestVerdict.Pass();
        else
        {
            Console.Write(" fsck: ");
            Console.Write(fails);
            Console.WriteLine(" failing step(s)");
            TestVerdict.Fail();
        }
    }

    private static void Case(int kind, nint p, nint p2, string name)
    {
        Console.Write(" ");
        Console.Write(name);
        Console.Write("=");
        if (Sys.FatVerify(20 + kind, p, p2) != 0)
        {
            Console.Write("NOINJECT");
            fails = fails + 1;
            return;
        }
        int total = Sys.FatVerify(1, 0, 0);
        int mine = Sys.FatVerify(10 + kind, 0, 0);
        Sys.FatVerify(30, 0, 0);
        int after = Sys.FatVerify(1, 0, 0);
        Console.Write(total);
        Console.Write("(");
        Console.Write(mine);
        Console.Write(")");
        if (mine < 1 || after != 0)
        {
            Console.Write("!");
            if (after != 0)
            {
                Console.Write("undo:");
                Console.Write(after);
            }
            fails = fails + 1;
        }
    }

    private static void Cleanup(nint pa, nint pb, nint pd)
    {
        Sys.FatDelete(pa);
        Sys.FatDelete(pb);
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_RMDIR, pd, 0, 0);
    }

}
