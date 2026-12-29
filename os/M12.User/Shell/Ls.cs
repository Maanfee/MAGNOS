namespace M12.User;

/// <summary>
/// Standalone ELF: ls [path].
/// Built as ls.elf → BIN/LS.ELF; shell PATH: ls / ls BIN
/// </summary>
public static class Ls
{

    private static void WriteFail()
    {
        int e = Sys.Errno();
        Console.Write("F: ");
        if (e == 1) Console.Write("EPERM");
        else if (e == 2) Console.Write("ENOENT");
        else if (e == 5) Console.Write("EIO");
        else if (e == 12) Console.Write("ENOMEM");
        else if (e == 13) Console.Write("EACCES");
        else if (e == 17) Console.Write("EEXIST");
        else if (e == 20) Console.Write("ENOTDIR");
        else if (e == 22) Console.Write("EINVAL");
        else if (e == 39) Console.Write("ENOTEMPTY");
        else Console.Write("E?");
        Console.Write(" (");
        if (e >= 10)
        {
            Console.Write((char)(48 + (e / 10)));
            e = e - (e / 10) * 10;
        }
        Console.Write((char)(48 + e));
        Console.WriteLine(")");
    }

    public static void Main()
    {
        nint buf = Heap.Alloc(1024);
        if (buf == 0)
        {
            WriteFail();
            Sys.Exit();
        }

        int n = Sys.GetArgc();
        int got = 0;
        if (n >= 2)
        {
            nint path = Heap.Alloc(68);
            if (path == 0)
            {
                Heap.Free(buf);
                WriteFail();
                Sys.Exit();
            }
            if (Sys.GetArg(1, path, 68) < 0)
            {
                Heap.Free(path);
                Heap.Free(buf);
                WriteFail();
                Sys.Exit();
            }
            got = Sys.FatListDirPtr(path, buf, 1024);
            Heap.Free(path);
        }
        else
        {
            got = Sys.FatList(buf, 1024);
        }

        if (got < 0)
        {
            Heap.Free(buf);
            WriteFail();
            Sys.Exit();
        }

        // FatList returns length; buffer is a text listing
        int i = 0;
        while (i < got)
        {
            int b = PeekByte(buf + i);
            if (b == 0)
                break;
            Console.Write((char)(b));
            i = i + 1;
        }
        if (got > 0 && PeekByte(buf + got - 1) != 10)
            Console.WriteLine();

        Heap.Free(buf);
        Sys.Exit();
    }

    private static int PeekByte(nint addr)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        return (Sys.UserProbeRead(al) >> sh) & 255;
    }
}
