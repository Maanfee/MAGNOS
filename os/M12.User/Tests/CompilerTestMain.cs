using M12.User;

namespace M12.CompilerTests
{
    // M12-side output for the shared compiler suites (see compiler/CompilerTests.Host/CT.cs).
    public static partial class CT
    {
        static partial void Write(string s)
        {
            M12.User.Console.Write(s);
        }

        static partial void WriteNum(int n)
        {
            M12.User.Console.Write(n);
        }
    }
}

namespace M12.User
{
    /// <summary>
    /// Standalone ELF: layer 3 of the compiler tests - the shared suites in
    /// compiler/CompilerTests.Host/, compiled by M12AOT, executed in ring 3. Built as
    /// ctest.elf -> BIN/CTEST.ELF; run with `test compiler`. The same suites
    /// pass on the host CLR (compiler/CompilerTests.Host), so any FAIL here is a
    /// compiler bug.
    /// </summary>
    public static class CompilerTestMain
    {
        public static void Main()
        {
            int failed = M12.CompilerTests.CT.RunAll();
            failed = failed + NativeResult();
            if (failed == 0)
                TestVerdict.Pass();
            else
                TestVerdict.Fail();
            // Finish, not Exit: the verdict is this process's exit code,
            // which is how the runner tells `test compiler` apart from a
            // suites run that stopped early (`test all`).
            TestVerdict.Finish();
        }

        // An int from an assembly function (here only: the host has none) comes
        // with whatever is above its 32 bits - RawSyscall3's -1 with all ones
        // (from a call the kernel answers itself; the VFS server's are clean):
        // (long)(uint) of it is 0xFFFFFFFF, through a method and a local too
        // (`pci` listed 0xffffffff80200000).
        private static int NativeResult()
        {
            int kept = Minus1();
            bool ok = (long)(uint)Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, -1, 0, 0) == 0xFFFFFFFFL
                && (long)(uint)Minus1() == 0xFFFFFFFFL
                && (long)(uint)kept == 0xFFFFFFFFL
                && (((long)1 << 32) | (uint)Minus1()) == 0x1FFFFFFFFL
                && (long)Minus1() == -1L;
            Console.WriteLine(ok ? "NativeResult: pass" : "NativeResult: FAIL");
            return ok ? 0 : 1;
        }

        private static int Minus1()
        {
            return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, -1, 0, 0);
        }
    }
}
