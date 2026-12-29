namespace M12.User;

/// <summary>
/// `test text`: a program's strings are UTF-16, what leaves it is
/// UTF-8 - the border, checked byte by byte on the other side.
///   A what Console writes, read from a pipe: a string, a char, a format, a
///     char[], both halves of a surrogate pair in two writes, half a pair alone
///     (U+FFFD), a NUL inside, a text longer than the 1 KB buffer whose cuts
///     fall inside characters; the same for stderr;
///   B paths: a file with a Persian name on the FAT32 volume and on the RamFS,
///     made by the string call, found again by the raw bytes of its name; a
///     path with a NUL character and one of 4096 bytes are refused - not cut
///     to another file's name - and nothing is made;
///   C an argument of a new program: the bytes given arrive.
/// </summary>
public static partial class Test
{
    private static int txChecks;
    private static int txBad;

    private static void Tx(int id, bool ok)
    {
        txChecks = txChecks + 1;
        if (ok)
            return;
        if (txBad < 8)
            Console.WriteLine("text: check {0} failed", id);
        txBad = txBad + 1;
    }

    private static void TxWrites(int part)
    {
        if (part == 0)
        {
            Console.Write("سلام ");
            Console.Write('€');
            Console.Write("{0}ب{1:X2}", 5, 10);
            char[] c = new char[] { 'a', 'ب' };
            Console.Write(c);
            Console.Write('\uD83D');
            Console.Write('\uDE00');
            Console.Write('\uD83D');
            Console.Write("x");
            Console.Write('\uDE00');
            Console.Write("n\0m");
            Console.WriteLine("\U0001F600");
            return;
        }
        if (part == 1)
        {
            string s = "-";
            for (int i = 0; i < 700; i++)
                s = s + "ب€";
            Console.Write(s);
            Console.WriteLine();
            return;
        }
        Console.Error.Write("خطا ");
        Console.Error.Write('€');
        Console.Error.Write("\0!");
    }

    // what TxWrites(part) puts into its descriptor, at buf; the byte count
    private static int TxCapture(int part, nint buf, int cap)
    {
        nint pair = Heap.Alloc(8);
        if (pair == 0 || Sys.Pipe(pair) != 0)
            return -1;
        int r = PeekLE32(pair);
        int w = PeekLE32(pair + 4);
        Heap.Free(pair);
        int pid = Sys.Fork();
        if (pid == 0)
        {
            Sys.Dup2(w, part == 2 ? 2 : 1);
            TxWrites(part);
            Sys.ExitStatus(0);
        }
        Sys.Close(w);
        int n = 0;
        while (n < cap)
        {
            int got = Sys.Read(r, buf + n, cap - n);
            if (got <= 0)
                break;
            n = n + got;
        }
        Sys.Close(r);
        if (pid < 0 || Sys.Wait(pid) != pid || Sys.WaitStatus() != 0)
            return -1;
        return n;
    }

    // the count bytes at p are those written in hexadecimal in want
    private static bool TxIs(nint p, int count, string want)
    {
        bool same = count == want.Length / 2;
        for (int i = 0; same && i < count; i++)
            if (PeekByte(p + i).ToString("X2")[0] != want[i * 2] || PeekByte(p + i).ToString("X2")[1] != want[i * 2 + 1])
                same = false;
        if (!same)
        {
            Console.Write("text: ");
            Console.Write(count);
            Console.Write(" bytes:");
            for (int i = 0; i < count && i < 64; i++)
                Console.Write(" {0:X2}", PeekByte(p + i));
            Console.WriteLine();
        }
        return same;
    }

    // a file by the string path, again by its raw UTF-8 bytes
    private static void TxFile(int id, string path, nint raw, nint buf)
    {
        Sys.Unlink(raw);
        Tx(id, Sys.OpenPtr(raw, 0) < 0);
        int fd = Sys.Open(path, M12.Abi.SyscallABI.O_CREAT | 1);
        Tx(id + 1, fd >= 0);
        if (fd < 0)
            return;
        Tx(id + 2, Sys.FWrite(fd, Sys.StrPtr("درون"), 8) == 8);
        Sys.Close(fd);
        fd = Sys.OpenPtr(raw, 0);
        Tx(id + 3, fd >= 0);
        if (fd >= 0)
        {
            int n = Sys.Read(fd, buf, 64);
            Tx(id + 4, TxIs(buf, n, "D8AFD8B1D988D986"));
            Sys.Close(fd);
        }
        Tx(id + 5, Sys.Unlink(raw) == 0);
        Tx(id + 6, Sys.Open(path, 0) < 0);
    }

    private static void RunTextTest()
    {
        txChecks = 0;
        txBad = 0;
        nint buf = Heap.Alloc(8192);
        if (buf == 0)
        {
            TestVerdict.Fail();
            return;
        }
        // A
        int n = TxCapture(0, buf, 8192);
        Tx(1, TxIs(buf, n, "D8B3D984D8A7D98520" + "E282AC" + "35D8A83041" + "61D8A8" + "F09F9880" + "EFBFBD78" + "EFBFBD" + "6E006D" + "F09F98800A"));
        n = TxCapture(1, buf, 8192);
        Tx(2, n == 1 + 700 * 5 + 1 && PeekByte(buf) == 45 && PeekByte(buf + n - 1) == 10);
        bool ok = n == 3502;
        for (int i = 0; ok && i < 700; i++)
        {
            nint p = buf + 1 + i * 5;
            if (PeekByte(p) != 0xD8 || PeekByte(p + 1) != 0xA8 || PeekByte(p + 2) != 0xE2 || PeekByte(p + 3) != 0x82 || PeekByte(p + 4) != 0xAC)
                ok = false;
        }
        Tx(3, ok);
        n = TxCapture(2, buf, 8192);
        Tx(4, TxIs(buf, n, "D8AED8B7D8A720" + "E282AC" + "0021"));

        // B
        TxFile(20, "/VAR/TMP/نامه.TXT", Sys.StrPtr("/VAR/TMP/نامه.TXT"), buf);
        TxFile(30, "/TMP/نامه.TXT", Sys.StrPtr("/TMP/نامه.TXT"), buf);
        nint cut = Sys.StrPtr("/VAR/TMP/TXCUT");
        Sys.Unlink(cut);
        Tx(40, Sys.Open("/VAR/TMP/TXCUT\0.TXT", M12.Abi.SyscallABI.O_CREAT | 1) < 0);
        Tx(41, Sys.OpenPtr(cut, 0) < 0);
        Tx(42, Sys.MkDir("/VAR/TMP/TXCUT\0D") < 0 && Sys.OpenPtr(cut, 0) < 0);
        string deep = "/VAR/TMP/TXCUT";
        while (deep.Length < 4096)
            deep = deep + "/////////////////////////////////";
        Tx(43, Sys.Open(deep, 0) < 0 && Sys.Exec(deep) < 0);
        Tx(44, Sys.Exec("BIN/HELLO.ELF\0") < 0 && Sys.ExecV("BIN/HELLO.ELF\0", 0) < 0);

        // C
        Tx(60, TxArgument(buf));

        Heap.Free(buf);
        if (txBad == 0)
            TestVerdict.Pass("text ({0} checks: strings to stdout and stderr as UTF-8, byte by byte; Persian file names on FAT32 and RamFS; a path with a NUL or too long refused; an argument)", txChecks);
        else
            TestVerdict.Fail("text: {0} of {1} checks failed", txBad, txChecks);
    }

    // BIN/ECHO.ELF prints its argument: the same bytes
    private static bool TxArgument(nint buf)
    {
        nint pair = Heap.Alloc(8);
        nint argv = Heap.Alloc(24);
        if (pair == 0 || argv == 0 || Sys.Pipe(pair) != 0)
            return false;
        int r = PeekLE32(pair);
        int w = PeekLE32(pair + 4);
        PokePtr(argv, Sys.StrPtr("echo"));
        PokePtr(argv + 8, Heap.Utf8("پیام"));
        PokePtr(argv + 16, 0);
        int pid = Sys.Fork();
        if (pid == 0)
        {
            Sys.Dup2(w, 1);
            Sys.Execve(Sys.StrPtr("BIN/ECHO.ELF"), argv);
            Sys.ExitStatus(1);
        }
        Sys.Close(w);
        int n = 0;
        while (n < 4096)
        {
            int got = Sys.Read(r, buf + n, 4096 - n);
            if (got <= 0)
                break;
            n = n + got;
        }
        Sys.Close(r);
        if (pid < 0 || Sys.Wait(pid) != pid || Sys.WaitStatus() != 0)
            return false;
        nint want = Sys.StrPtr("]=پیام\n");
        for (int i = 0; i + 11 <= n; i++)
        {
            int k = 0;
            while (k < 11 && PeekByte(buf + i + k) == PeekByte(want + k))
                k = k + 1;
            if (k == 11)
                return true;
        }
        return false;
    }
}
