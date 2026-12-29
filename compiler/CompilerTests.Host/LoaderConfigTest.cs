using M12.Boot;
using System.Text;

// The EFI loader's own checks of \BOOT\MAGNOS.CFG (BootConfig.Parse) and of a
// file's size (Files.PagesFor), on the host CLR. Host only,
// as LoaderElfTest.
//   CFG-01.. a good file, comments, tabs; a kernel or module line without a path
//            (also before a good kernel line: both were taken); a second kernel
//            line, a word that is neither, no module, a path too long
//   SIZE-..  the pages of a size; more than the most, and sizes whose + 4095
//            wraps round: 0
static unsafe class LoaderConfigTest
{
    public static int Cases;

    // what: 1 taken, 0 refused with no line, 2 a bad line, 3 too long, 4 no path
    static int Parse(string text, out string kernel, out string args, out int mods)
    {
        byte* area = stackalloc byte[BootConfig.PathMax + BootConfig.ArgsMax + BootConfig.MaxModules * BootConfig.PathMax];
        new Span<byte>(area, BootConfig.PathMax + BootConfig.ArgsMax + BootConfig.MaxModules * BootConfig.PathMax).Clear();
        BootConfig.KernelPath = area;
        BootConfig.KernelArgs = area + BootConfig.PathMax;
        BootConfig.ModPaths = area + BootConfig.PathMax + BootConfig.ArgsMax;
        BootConfig.ModCount = 0;
        BootConfig.BadLine = null;
        BootConfig.TooLong = 0;
        BootConfig.NoPath = 0;
        byte[] b = Encoding.ASCII.GetBytes(text + new string('\0', 16));     // (the loader: zeroed pages)
        int r;
        fixed (byte* p = b)
            r = BootConfig.Parse(p, (ulong)text.Length);
        kernel = Encoding.ASCII.GetString(new ReadOnlySpan<byte>(area, BootConfig.PathMax)).TrimEnd('\0');
        args = Encoding.ASCII.GetString(new ReadOnlySpan<byte>(BootConfig.KernelArgs, BootConfig.ArgsMax)).TrimEnd('\0');
        mods = BootConfig.ModCount;
        if (r != 0)
            return 1;
        if (BootConfig.BadLine == null)
            return 0;
        return BootConfig.TooLong != 0 ? 3 : BootConfig.NoPath != 0 ? 4 : 2;
    }

    /// <summary>The number of cases that went wrong (0 = all right).</summary>
    public static int RunAll()
    {
        int bad = 0;
        Cases = 0;
        void Want(string name, string text, int what, int mods = -1, string kernel = null, string args = null)
        {
            Cases++;
            int r = Parse(text, out string k, out string a, out int m);
            if (r != what || (mods >= 0 && m != mods) || (kernel != null && k != kernel) || (args != null && a != args))
            {
                Console.WriteLine($"FAIL {name}: {r} (want {what}), {m} modules, kernel '{k}', arguments '{a}'");
                bad++;
            }
        }
        Want("CFG-01 good", "# list\r\n\r\nkernel /BOOT/M12.BIN root=$bootvol a\r\n  module /A.ELF\n\tmodule\t/B.ELF\nmodule /C.ELF", 2);   // "module<tab>" is not a module line
        Want("CFG-02 good", "# list\r\n\r\nkernel /BOOT/M12.BIN root=$bootvol a\r\n  module /A.ELF\n\tmodule \t/B.ELF", 1, 2, "/BOOT/M12.BIN", "root=$bootvol a");
        Want("CFG-03 kernel without a path", "kernel \nmodule /A.ELF\n", 4);
        Want("CFG-04 kernel without a path, then a good one", "kernel \nkernel /K x\nmodule /A.ELF\n", 4);
        Want("CFG-05 blanks only", "kernel  \t \nkernel /K x\nmodule /A.ELF\n", 4);
        Want("CFG-06 module without a path", "kernel /K x\nmodule \nmodule /A.ELF\n", 4);
        Want("CFG-07 module without a path at the end", "kernel /K x\nmodule /A.ELF\nmodule ", 4);
        Want("CFG-08 a zero byte for a path", "kernel \0\nkernel /K x\nmodule /A.ELF\n", 4);
        Want("CFG-09 two kernels", "kernel /K x\nkernel /L\nmodule /A.ELF\n", 2);
        Want("CFG-10 neither", "kernel /K x\nmodul /A.ELF\n", 2);
        Want("CFG-11 no module", "kernel /K x\n", 0);
        Want("CFG-12 no kernel", "module /A.ELF\n", 0);
        Want("CFG-13 a path too long", "kernel /" + new string('a', 127) + "\nmodule /A.ELF\n", 3);
        Want("CFG-14 the longest path", "kernel /" + new string('a', 126) + "\nmodule /A.ELF\n", 1, 1);

        void Pages(string name, ulong size, ulong max, ulong want)
        {
            Cases++;
            ulong r = Files.PagesFor(size, max);
            if (r != want)
            {
                Console.WriteLine($"FAIL {name}: {r} pages for {size} bytes (want {want})");
                bad++;
            }
        }
        Pages("SIZE-01 empty", 0, Files.MaxConfig, 1);
        Pages("SIZE-02 one byte", 1, Files.MaxConfig, 1);
        Pages("SIZE-03 a page", 4096, Files.MaxConfig, 1);
        Pages("SIZE-04 a page and a byte", 4097, Files.MaxConfig, 2);
        Pages("SIZE-05 the most", Files.MaxModule, Files.MaxModule, Files.MaxModule / 4096);
        Pages("SIZE-06 past the most", Files.MaxModule + 1, Files.MaxModule, 0);
        Pages("SIZE-07 wraps round to one page", ulong.MaxValue - 4095 + 2, Files.MaxModule, 0);
        Pages("SIZE-08 2^64 - 1", ulong.MaxValue, Files.MaxKernel, 0);
        Pages("SIZE-09 no wrap at the top", ulong.MaxValue, ulong.MaxValue, 1UL << 52);
        // each kind's most is below the address limit of what is loaded
        Pages("SIZE-10 the largest kernel fits", Files.MaxKernel, Loader.BootLimit, Files.MaxKernel / 4096);
        Pages("SIZE-11 the largest module fits", Files.MaxModule, Loader.BootLimit, Files.MaxModule / 4096);
        return bad;
    }
}
