namespace M12.User;

/// <summary>
/// Standalone ELF: print argv from Exec/Execve.
///   run BIN/ECHO.ELF
///   run BIN/ECHO.ELF hello world
/// </summary>
public static class Echo
{
    public static void Main()
    {
        int n = Sys.GetArgc();
        Console.Write("ECHO argc=");
        Console.Write(n);
        Console.WriteLine();

        int i = 0;
        while (i < n)
        {
            nint buf = Heap.Alloc(68);
            if (buf == 0)
            {
                Console.WriteLine("ECHO: oom");
                Sys.Exit();
            }
            int got = Sys.GetArg(i, buf, 68);
            Console.Write("  argv[");
            Console.Write(i);
            Console.Write("]=");
            if (got < 0)
                Console.Write("?");
            else
                Sys.WritePtr(buf);
            Console.WriteLine();
            Heap.Free(buf);
            i = i + 1;
        }
        Sys.Exit();
    }

    private static int PeekByte(nint addr)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        return (Sys.UserProbeRead(al) >> sh) & 255;
    }

}
