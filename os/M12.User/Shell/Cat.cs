namespace M12.User;

/// <summary>
/// Standalone ELF: cat FILE (argv[1]).
/// Built as cat.elf → BIN/CAT.ELF; shell PATH: cat NOTE.TXT
/// </summary>
public static class Cat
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
        int n = Sys.GetArgc();
        if (n < 2)
        {
            Console.WriteLine("usage: cat <path>");
            Sys.Exit();
        }

        nint path = Heap.Alloc(68);
        if (path == 0)
        {
            WriteFail();
            Sys.Exit();
        }
        if (Sys.GetArg(1, path, 68) < 0)
        {
            Heap.Free(path);
            WriteFail();
            Sys.Exit();
        }

        int fd = Sys.OpenPtr(path, 0);
        Heap.Free(path);
        if (fd < 0)
        {
            WriteFail();
            Sys.Exit();
        }

        nint buf = Heap.Alloc(256);
        if (buf == 0)
        {
            Sys.Close(fd);
            WriteFail();
            Sys.Exit();
        }

        while (true)
        {
            int r = Sys.Read(fd, buf, 256);
            if (r <= 0)
                break;
            int i = 0;
            while (i < r)
            {
                Console.Write((char)(PeekByte(buf + i)));
                i = i + 1;
            }
        }

        Heap.Free(buf);
        Sys.Close(fd);
        Sys.Exit();
    }

    private static int PeekByte(nint addr)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        return (Sys.UserProbeRead(al) >> sh) & 255;
    }
}
