namespace M12.User;

/// <summary>
/// test shell - the M12 shell (BIN/SHELL.ELF) on a PTY, driven like a user
/// at a terminal (docs/EN/TTY.md §4.2, §4.3): each command line is typed into
/// the master, the shell's prompt ("Magnos>") marks it done, and every check
/// reads back a FILE the line wrote - the terminal output also carries the
/// echo of the typed text, a file has only what the command wrote.
///   1-2   `>` and a pipeline of built-ins, quotes keeping spaces
///   3     NAME=value, $NAME and ${NAME}, `;`
///   4-7   $? (127: not found), `||`, `&&` (skips / runs), `>>`
///   8     cd, then a relative redirection
///   9     `<` into a built-in
///   10    a `*` pattern, sorted, through a pipeline
///   11    `&`: a background job
///   12    Up + Enter runs the last line again (the history)
///   13    export: an exported variable reaches a program, an unexported
///         one does not (needs /BIN/bash - else skipped)
///   14    syntax errors leave the shell answering; `exit` ends it
/// </summary>
public static class ShellTest
{
    private static int checks;
    private static int fails;
    private static int firstFail;
    private static nint io;              // scratch: output window (2 KB) + a file (512) + one byte
    private static int outLen;
    private static nint prompts;

    public static void Run()
    {
        checks = 0;
        fails = 0;
        firstFail = 0;
        io = Heap.Alloc(4096);
        outLen = 0;
        prompts = 0;
        Clean();
        Sys.MkDir("VAR/TMP/SHG");

        int m = Sys.Open("/DEV/PTMX", 2);
        Check(100, m >= 0);
        if (m < 0)
        {
            Finish();
            return;
        }
        int s = Sys.OpenPtr(PtsPath(Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_PTSNUM, 0)), 2);
        // the shell gets the PTY as its fd 0 (it makes it 1 and 2 too)
        Sys.Dup2(0, 12);
        Sys.Dup2(s, 0);
        int sh = Sys.Exec("BIN/SHELL.ELF");
        Sys.Dup2(12, 0);
        Sys.Close(12);
        Sys.Close(s);
        Check(101, sh > 0);
        Check(102, Until(m, 1));

        Line(m, "echo one two > /VAR/TMP/SHT1.TXT");
        Check(1, FileIs("/VAR/TMP/SHT1.TXT", "one two\n"));
        Line(m, "echo \"a  b\" | cat > /VAR/TMP/SHT2.TXT");
        Check(2, FileIs("/VAR/TMP/SHT2.TXT", "a  b\n"));
        Line(m, "X=val9 ; echo [$X] ${X}x > /VAR/TMP/SHT3.TXT");
        Check(3, FileIs("/VAR/TMP/SHT3.TXT", "[val9] val9x\n"));
        Line(m, "nosuchcmd ; echo s=$? > /VAR/TMP/SHT4.TXT");
        Check(4, FileIs("/VAR/TMP/SHT4.TXT", "s=127\n"));
        Line(m, "nosuchcmd || echo alt > /VAR/TMP/SHT5.TXT");
        Check(5, FileIs("/VAR/TMP/SHT5.TXT", "alt\n"));
        Line(m, "nosuchcmd && echo bad > /VAR/TMP/SHT6.TXT");
        Check(6, Sys.Open("/VAR/TMP/SHT6.TXT", 0) < 0);
        Line(m, "echo x > /VAR/TMP/SHT7.TXT && echo y >> /VAR/TMP/SHT7.TXT");
        Check(7, FileIs("/VAR/TMP/SHT7.TXT", "x\ny\n"));
        Line(m, "cd /VAR/TMP ; echo rel > SHT8.TXT ; cd /");
        Check(8, FileIs("/VAR/TMP/SHT8.TXT", "rel\n"));
        Line(m, "cat < /VAR/TMP/SHT1.TXT > /VAR/TMP/SHT9.TXT");
        Check(9, FileIs("/VAR/TMP/SHT9.TXT", "one two\n"));
        Line(m, "echo > /VAR/TMP/SHG/B1.TXT ; echo > /VAR/TMP/SHG/A2.TXT ; echo > /VAR/TMP/SHG/A1.TXT");
        Line(m, "echo /VAR/TMP/SHG/A*.TXT | cat > /VAR/TMP/SHTA.TXT");
        Check(10, FileIs("/VAR/TMP/SHTA.TXT", "/VAR/TMP/SHG/A1.TXT /VAR/TMP/SHG/A2.TXT\n"));
        Line(m, "echo bg > /VAR/TMP/SHTB.TXT &");
        int w = 0;
        while (w < 200 && !FileIs("/VAR/TMP/SHTB.TXT", "bg\n"))
        {
            Sys.Sleep(10);
            w = w + 1;
        }
        Check(11, FileIs("/VAR/TMP/SHTB.TXT", "bg\n"));
        Line(m, "echo h1 >> /VAR/TMP/SHTH.TXT");
        // Up (ESC [ A) brings the line back, Enter runs it
        Byte(m, 27);
        Byte(m, 91);
        Byte(m, 65);
        Byte(m, 13);
        Check(102, Until(m, prompts + 1));
        Check(12, FileIs("/VAR/TMP/SHTH.TXT", "h1\nh1\n"));
        int bash = Sys.Open("/BIN/bash", 0);
        if (bash >= 0)
        {
            Sys.Close(bash);
            Line(m, "export SHV=hello42 ; Y=no ; bash -c 'echo [$SHV][$Y]' > /VAR/TMP/SHTE.TXT");
            Check(13, FileIs("/VAR/TMP/SHTE.TXT", "[hello42][]\n"));
        }
        Line(m, "ls |");
        Line(m, "echo \"open");
        Line(m, "echo ok > /VAR/TMP/SHTZ.TXT");
        Check(14, FileIs("/VAR/TMP/SHTZ.TXT", "ok\n"));

        TtyWrite(m, "exit\n");
        w = 0;
        while (w < 1000 && Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, sh) != -1)
        {
            while (Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 1) > 0)
                Sys.Read(m, io, 512);
            Sys.Sleep(10);
            w = w + 1;
        }
        Check(103, Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, sh) == -1);
        if (w >= 1000)
            Sys.Kill(sh);
        Sys.Wait(sh);
        Sys.Close(m);
        Clean();
        Finish();
    }

    private static void Finish()
    {
        if (fails == 0)
            TestVerdict.Pass("shell (on a PTY: > >> < and pipelines of built-ins, quotes, $NAME (also braced) and $?, ; && ||, cd + relative path, a * pattern, & background, Up + Enter history, export to a program, syntax errors, exit; {0} checks)", checks);
        else
            TestVerdict.Fail("shell: {0} of {1} checks failed (first #{2})", fails, checks, firstFail);
        Heap.Free(io);
    }

    // One command line typed in, then its prompt back (15 s).
    private static void Line(int m, string s)
    {
        TtyWrite(m, s);
        TtyWrite(m, "\n");
        Check(102, Until(m, prompts + 1));
    }

    private static void TtyWrite(int fd, string s)
    {
        nint p = Heap.Utf8(s);
        Sys.FWrite(fd, p, M12.CoreLib.Utf8.Count(s));
        Heap.Free(p);
    }

    private static void Byte(int fd, int b)
    {
        PokeByte(io + 4000, b);
        Sys.FWrite(fd, io + 4000, 1);
    }

    // Read the master until `want` prompts in all (a rolling 2 KB window
    // at io); false after 15 s without output.
    private static bool Until(int m, nint want)
    {
        int idle = 0;
        while (prompts < want)
        {
            if (Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 1) <= 0)
            {
                if (idle >= 1500)
                    return false;
                Sys.Sleep(10);
                idle = idle + 1;
                continue;
            }
            idle = 0;
            if (outLen > 1500)
            {
                // keep the last 3 bytes (a prompt split across reads)
                int k = 0;
                while (k < 3)
                {
                    PokeByte(io + k, PeekByte(io + outLen - 3 + k));
                    k = k + 1;
                }
                outLen = 3;
            }
            int r = Sys.Read(m, io + outLen, 512);
            if (r <= 0)
                return false;
            nint before = Prompts(outLen);
            outLen = outLen + r;
            prompts = prompts + Prompts(outLen) - before;
        }
        return true;
    }

    // "Magnos>" (the shell's prompt at the root) in the first n bytes of the window
    private static nint Prompts(int n)
    {
        int k = 0;
        int i = 0;
        nint pr = Sys.StrPtr("Magnos>");
        while (i + 7 <= n)
        {
            int j = 0;
            while (j < 7 && PeekByte(io + i + j) == PeekByte(pr + j))
                j = j + 1;
            if (j == 7)
                k = k + 1;
            i = i + 1;
        }
        return k;
    }

    // The file holds exactly `want`.
    private static bool FileIs(string path, string want)
    {
        int fd = Sys.Open(path, 0);
        if (fd < 0)
            return false;
        int n = Sys.Read(fd, io + 2048, 512);
        Sys.Close(fd);
        if (n != want.Length)
            return false;
        for (int i = 0; i < n; i++)
            if (PeekByte(io + 2048 + i) != want[i])
                return false;
        return true;
    }

    private static void Clean()
    {
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT1.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT2.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT3.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT4.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT5.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT6.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT7.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT8.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHT9.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHTA.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHTB.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHTE.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHTH.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHTZ.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHG/A1.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHG/A2.TXT"));
        Sys.Unlink(Sys.StrPtr("/VAR/TMP/SHG/B1.TXT"));
    }

    private static nint PtsPath(int t)
    {
        if (t == 1) return Sys.StrPtr("/DEV/TTY1");
        if (t == 2) return Sys.StrPtr("/DEV/TTY2");
        return Sys.StrPtr("/DEV/TTY3");
    }

    private static void Check(int id, bool ok)
    {
        checks = checks + 1;
        if (ok)
            return;
        if (fails == 0)
            firstFail = id;
        fails = fails + 1;
    }

    private static int PeekByte(nint addr)
    {
        return (Sys.UserProbeRead(addr & -4) >> (int)((addr & 3) * 8)) & 255;
    }

    private static void PokeByte(nint addr, int val)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        int w = Sys.UserProbeRead(al);
        w = (w & ~(255 << sh)) | ((val & 255) << sh);
        Sys.UserProbeWrite(al, w);
    }
}
