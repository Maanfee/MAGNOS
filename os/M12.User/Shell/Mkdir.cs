namespace M12.User;

/// <summary>Standalone ELF: mkdir PATH (BIN/MKDIR.ELF).</summary>
public static class Mkdir
{

    private static void WriteFail()
    {
        int e = Sys.Errno();
        Console.Write("F: ");
        if (e == 1)
            Console.Write("EPERM");
        else if (e == 2)
            Console.Write("ENOENT");
        else if (e == 5)
            Console.Write("EIO");
        else if (e == 12)
            Console.Write("ENOMEM");
        else if (e == 13)
            Console.Write("EACCES");
        else if (e == 17)
            Console.Write("EEXIST");
        else if (e == 20)
            Console.Write("ENOTDIR");
        else if (e == 22)
            Console.Write("EINVAL");
        else if (e == 39)
            Console.Write("ENOTEMPTY");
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
        if (Sys.GetArgc() < 2)
        {
            Console.WriteLine("usage: mkdir <path>");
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
        int r = Sys.MkDirPtr(path);
        Heap.Free(path);
        if (r == 0)
            Console.WriteLine("OK");
        else
            WriteFail();
        Sys.Exit();
    }
}
