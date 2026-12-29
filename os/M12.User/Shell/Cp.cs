namespace M12.User;

/// <summary>Standalone ELF: cp SRC DST (BIN/CP.ELF).</summary>
public static class Cp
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
        if (Sys.GetArgc() < 3)
        {
            Console.WriteLine("usage: cp <src> <dst>");
            Sys.Exit();
        }
        nint src = Heap.Alloc(68);
        nint dst = Heap.Alloc(68);
        if (src == 0 || dst == 0)
        {
            if (src != 0) Heap.Free(src);
            if (dst != 0) Heap.Free(dst);
            WriteFail();
            Sys.Exit();
        }
        if (Sys.GetArg(1, src, 68) < 0 || Sys.GetArg(2, dst, 68) < 0)
        {
            Heap.Free(src);
            Heap.Free(dst);
            WriteFail();
            Sys.Exit();
        }

        nint buf = Heap.Alloc(8192);
        if (buf == 0)
        {
            Heap.Free(src);
            Heap.Free(dst);
            WriteFail();
            Sys.Exit();
        }

        int n = Sys.FatReadLen(src, buf, 8192);
        if (n < 0)
        {
            Heap.Free(buf);
            Heap.Free(src);
            Heap.Free(dst);
            WriteFail();
            Sys.Exit();
        }

        int w = Sys.FatWriteFile(dst, buf, n);
        Heap.Free(buf);
        Heap.Free(src);
        Heap.Free(dst);
        if (w == n)
            Console.WriteLine("OK");
        else
            WriteFail();
        Sys.Exit();
    }
}
