namespace M12.User;

/// <summary>
/// `test fdmany`: the VFS fd layer has no fixed pools - the fd rows, open
/// file descriptions, inodes and pipes grow on demand (the model of
/// docs/EN/ProcessList.md applied to files):
///   A  one file opened until EMFILE: FD_LIMIT fds a process, each its own
///      open file description, every one reading the file; all closed - the
///      next opens get the lowest fds again
///   B  300 files open at once, each its own inode (more than the 256 the
///      table starts with): created, then opened together and read back by
///      name, closed, removed
///   C  100 pipes at once (more than the 16 the table starts with): each
///      takes PIPE_CAP (4096) bytes without blocking and gives them back intact
///   D  1000 fds through fork: the child finds every one on the same open
///      file description; the parent's outlive the child
/// and VFS.VerifyFds clean after each part.
/// </summary>
public static partial class Test
{
    private const int FmLimit = M12.Abi.KernelConstants.FD_LIMIT;
    private static nint fmPath;

    // "/VAR/TMP/FDMnnn" into fmPath
    private static nint FmPathOf(int i)
    {
        nint pre = Sys.StrPtr("/VAR/TMP/FDM");
        int n = 0;
        while (PeekByte(pre + n) != 0)
        {
            PokeByte(fmPath + n, PeekByte(pre + n));
            n = n + 1;
        }
        PokeByte(fmPath + n, 48 + (i / 100) % 10);
        PokeByte(fmPath + n + 1, 48 + (i / 10) % 10);
        PokeByte(fmPath + n + 2, 48 + i % 10);
        PokeByte(fmPath + n + 3, 0);
        return fmPath;
    }

    private static void RunFdManyTest()
    {
        PxBegin();
        fmPath = Heap.Alloc(64);
        nint buf = Heap.Alloc(4096);
        nint pair = Heap.Alloc(8);
        int[] fds = new int[FmLimit + 8];
        int v0 = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL);

        // A - one process up to FD_LIMIT fds
        int n = 0;
        int err = 0;
        while (n < FmLimit + 4)
        {
            int f = Sys.Open("BIN/TEST.ELF", 0);
            if (f < 0)
            {
                err = Sys.Errno();
                break;
            }
            fds[n] = f;
            n = n + 1;
        }
        PxEq(1, err, 24);                                        // EMFILE
        PxEq(2, n > FmLimit - 8 ? 1 : 0, 1);                     // only the fds already open before
        PxEq(3, fds[n - 1], FmLimit - 1);                        // the last one there is
        PxEq(4, Sys.FdInfo(fds[0], Sys.FD_OFD) != Sys.FdInfo(fds[n - 1], Sys.FD_OFD) ? 1 : 0, 1);
        int okRead = 0;
        int k = 0;
        while (k < n)
        {
            if (Sys.Read(fds[k], buf, 4) == 4 && PeekByte(buf) == 0x7F && PeekByte(buf + 1) == 69)
                okRead = okRead + 1;
            k = k + 512;
        }
        PxEq(5, okRead, (n + 511) / 512);                        // "\x7FELF" through fds all over the range
        k = 0;
        int closed = 0;
        while (k < n)
        {
            if (Sys.Close(fds[k]) == 0)
                closed = closed + 1;
            k = k + 1;
        }
        PxEq(6, closed, n);
        int again = Sys.Open("BIN/TEST.ELF", 0);
        PxEq(7, again, fds[0]);                                  // the lowest free fd again
        Sys.Close(again);
        PxEq(8, Sys.FdInfo(0, Sys.FD_VERIFY), 0);

        // B - 300 inodes held at once
        int made = 0;
        int i = 0;
        while (i < 300)
        {
            int f = Sys.OpenPtr(FmPathOf(i), 13);                // O_WRONLY | O_CREAT | O_TRUNC
            if (f >= 0)
            {
                PokeLE32(buf, 0x46440000 + i);
                if (Sys.FWrite(f, buf, 4) == 4)
                    made = made + 1;
                Sys.Close(f);
            }
            i = i + 1;
        }
        PxEq(10, made, 300);
        int open = 0;
        i = 0;
        while (i < 300)
        {
            fds[i] = Sys.OpenPtr(FmPathOf(i), 0);
            if (fds[i] >= 0)
                open = open + 1;
            i = i + 1;
        }
        PxEq(11, open, 300);                                     // 300 inodes held together
        int right = 0;
        i = 0;
        while (i < 300)
        {
            PokeLE32(buf, 0);
            if (fds[i] >= 0 && Sys.Read(fds[i], buf, 4) == 4 && PeekLE32(buf) == 0x46440000 + i)
                right = right + 1;
            if (fds[i] >= 0)
                Sys.Close(fds[i]);
            i = i + 1;
        }
        PxEq(12, right, 300);
        int gone = 0;
        i = 0;
        while (i < 300)
        {
            if (Sys.Unlink(FmPathOf(i)) == 0)
                gone = gone + 1;
            i = i + 1;
        }
        PxEq(13, gone, 300);
        PxEq(14, Sys.FdInfo(0, Sys.FD_VERIFY), 0);

        // C - 100 pipes at once
        int pipes = 0;
        i = 0;
        while (i < 100)
        {
            if (Sys.Pipe(pair) == 0)
            {
                fds[i * 2] = PeekLE32(pair);
                fds[i * 2 + 1] = PeekLE32(pair + 4);
                pipes = pipes + 1;
            }
            else
            {
                fds[i * 2] = -1;
                fds[i * 2 + 1] = -1;
            }
            i = i + 1;
        }
        PxEq(20, pipes, 100);
        int full = 0;
        i = 0;
        while (i < 100)
        {
            int b = 0;
            while (b < 4096)
            {
                PokeByte(buf + b, (i * 7 + b) & 255);
                b = b + 1;
            }
            if (fds[i * 2 + 1] >= 0 && Sys.FWrite(fds[i * 2 + 1], buf, 4096) == 4096)
                full = full + 1;                                 // PIPE_CAP: never blocks
            i = i + 1;
        }
        PxEq(21, full, 100);
        int intact = 0;
        i = 0;
        while (i < 100)
        {
            int got = 0;
            if (fds[i * 2] >= 0)
                got = Sys.Read(fds[i * 2], buf, 4096);
            int b = 0;
            int same = 1;
            while (b < 4096)
            {
                if (PeekByte(buf + b) != ((i * 7 + b) & 255))
                    same = 0;
                b = b + 1;
            }
            if (got == 4096 && same != 0)
                intact = intact + 1;
            Sys.Close(fds[i * 2]);
            Sys.Close(fds[i * 2 + 1]);
            i = i + 1;
        }
        PxEq(22, intact, 100);
        PxEq(23, Sys.FdInfo(0, Sys.FD_VERIFY), 0);

        // D - 1000 fds through fork
        int base0 = Sys.Open("BIN/TEST.ELF", 0);
        int ofd0 = Sys.FdInfo(base0, Sys.FD_OFD);
        int dup = 0;
        i = 0;
        while (i < 1000)
        {
            if (Sys.Dup2(base0, 100 + i) == 100 + i)
                dup = dup + 1;
            i = i + 1;
        }
        PxEq(30, dup, 1000);
        int c = Sys.Fork();
        if (c == 0)
        {
            int seen = 0;
            int j = 0;
            while (j < 1000)
            {
                if (Sys.FdInfo(100 + j, Sys.FD_OFD) == ofd0)
                    seen = seen + 1;
                j = j + 1;
            }
            if (seen == 1000)
                Sys.ExitStatus(0);
            Sys.ExitStatus(1);
        }
        PxEq(31, PxWaitStatus(c), 0);
        PxEq(32, Sys.FdInfo(1099, Sys.FD_OFD), ofd0);            // the parent's survive the child
        PxEq(33, Sys.FdInfo(base0, Sys.FD_REFS), 1001);
        i = 0;
        while (i < 1000)
        {
            Sys.Close(100 + i);
            i = i + 1;
        }
        PxEq(34, Sys.FdInfo(base0, Sys.FD_REFS), 1);
        Sys.Close(base0);
        PxEq(35, Sys.FdInfo(0, Sys.FD_VERIFY), 0);
        PxEq(36, Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL), v0);

        PxKernelClean(40);
        if (pxBad == 0)
            TestVerdict.Pass("fdmany (no fixed fd pools: {0} fds in one process then EMFILE, 300 inodes held at once, 100 pipes of 4096 bytes, 1000 fds through fork; VFS invariants clean; {1} checks)", n, pxChecks);
        else
        {
            Console.Write(" fdmany: A opened ");
            Console.Write(n);
            Console.Write(", errno ");
            Console.Write(err);
            Console.WriteLine();
            TestVerdict.Fail("fdmany: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
        }
    }
}
