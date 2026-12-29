namespace M12.User;

/// <summary>
/// `test tty`: the terminal contract (docs/EN/TTY.md), driven through PTYs so
/// every byte typed and every byte shown is checked.
///   A  open: PTMX + its slave, default mode, ESPIPE, console master root only
///   B  canonical: erase, kill line, one line per read, empty line, a line
///      longer than TTY_LINE_MAX (refused with a bell, counted), echo
///   C  EOF: Ctrl-D on an empty line (read 0, input continues), Ctrl-D
///      after text (the text, no newline)
///   D  raw mode: no Enter needed, echo independent of it
///   E  a full input queue loses nothing (1500 bytes through 512)
///   F  a blocked reader is woken by input / by a signal (EINTR)
///   G  job control: Ctrl-C hits only the foreground group, a background
///      reader waits, the session leader keeps working
///   H  output survives its writer's exit; hangup both ways; PTY freed
///   I  a spawned process inherits the terminal as fd 0
///   J  a real shell on a PTY: a crashing job, Ctrl-C on a job, exit
///   K  access (docs/EN/TTY.md §8): knowing a PTY's number opens nothing;
///      TC_GRANT hands it to a child that then attaches it after setsid;
///      another live session's terminal cannot be taken (TC_SETCTTY) or
///      disturbed (TC_SETMODE / TC_SETPGRP) - not even by its background
///      job; PTMX with a full fd table frees its PTY again; leaving
///      canonical mode moves the edit line whole or not at all
/// </summary>
public static partial class Test
{
    private const int TtyCanon = M12.Abi.SyscallABI.TTY_ICANON | M12.Abi.SyscallABI.TTY_ECHO | M12.Abi.SyscallABI.TTY_ISIG;
    private static nint ttyIo;     // 4 KB scratch

    private static nint TtyPathOf(int t)
    {
        if (t == 1) return Sys.StrPtr("/DEV/TTY1");
        if (t == 2) return Sys.StrPtr("/DEV/TTY2");
        return Sys.StrPtr("/DEV/TTY3");
    }

    private static int TtyW(int fd, string s)
    {
        nint p = Heap.Utf8(s);
        int r = Sys.FWrite(fd, p, M12.CoreLib.Utf8.Count(s));
        Heap.Free(p);
        return r;
    }

    private static void TtyB(int fd, int b)
    {
        PokeByte(ttyIo + 4000, b);
        Sys.FWrite(fd, ttyIo + 4000, 1);
    }

    // Read n bytes of the master's output (the echo) into ttyIo - only what
    // is queued (TC_STAT 1), so a wrong count fails a check instead of
    // blocking the test forever (2 s budget).
    private static int TtyDrain(int m, int n)
    {
        int got = 0;
        int idle = 0;
        while (got < n && idle < 200)
        {
            int avail = Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 1);
            if (avail <= 0)
            {
                Sys.Sleep(10);
                idle = idle + 1;
                continue;
            }
            int k = n - got;
            if (k > avail)
                k = avail;
            if (k > 1024)
                k = 1024;
            int r = Sys.Read(m, ttyIo + (got % 3072), k);
            if (r <= 0)
                return got;
            got = got + r;
        }
        return got;
    }

    private static int TtyEq(nint p, string s)
    {
        for (int i = 0; i < s.Length; i++)
            if (PeekByte(p + i) != s[i])
                return 0;
        return 1;
    }

    private static void RunTtyTest()
    {
        PxBegin();
        if (ttyIo == 0)
            ttyIo = Heap.Alloc(4096);
        nint b = Heap.Alloc(2048);
        nint sb = Heap.Alloc(16);
        int me = Sys.GetPid();

        // ---- A ----
        int m = Sys.Open("/DEV/PTMX", 2);
        PxEq(100, m >= 0 ? 1 : 0, 1);
        int t = Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_PTSNUM, 0);
        PxEq(101, t >= 1 && t <= 3 ? 1 : 0, 1);
        int s = Sys.OpenPtr(TtyPathOf(t), 2);
        PxEq(102, s >= 0 ? 1 : 0, 1);
        PxEq(103, Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_GETMODE, 0), TtyCanon);
        PxEq(104, VcErr(Sys.Lseek(s, 0, 0), 29), 1);                 // ESPIPE
        PxEq(105, VcErr(Sys.Open("/DEV/TTYM0", 2), 13), 1);          // the console's master: root only
        PxEq(106, VcErr(Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_SETPGRP, me), 1), 1);   // not our terminal

        // ---- B: canonical ----
        TtyW(m, "ab\bc\n");
        PxEq(110, Sys.Read(s, b, 64), 3);
        PxEq(111, TtyEq(b, "ac\n"), 1);
        PxEq(112, TtyDrain(m, 7), 7);                                // a b \b ' ' \b c \n
        PxEq(113, TtyEq(ttyIo, "ab\b \bc\n"), 1);
        TtyW(m, "\n");
        PxEq(114, Sys.Read(s, b, 64), 1);                            // an empty line is a line
        TtyDrain(m, 1);
        TtyW(m, "l1\nl2\n");
        PxEq(115, Sys.Read(s, b, 64), 3);                            // one line per read
        PxEq(116, Sys.Read(s, b, 64), 3);
        PxEq(117, TtyEq(b, "l2\n"), 1);
        TtyDrain(m, 6);
        TtyW(m, "abc");
        TtyB(m, 21);                                                  // Ctrl-U
        TtyW(m, "d\n");
        PxEq(118, Sys.Read(s, b, 64), 2);
        PxEq(119, TtyEq(b, "d\n"), 1);
        TtyDrain(m, 3 + 9 + 2);
        // the edit cursor (the keyboard's arrows / Home / End / Delete as ANSI)
        TtyW(m, "ac\x1b[Db\n");                                        // insert in the middle
        PxEq(124, Sys.Read(s, b, 64), 4);
        PxEq(125, TtyEq(b, "abc\n"), 1);
        PxEq(126, TtyDrain(m, 7), 7);                                 // a c \b b c \b \n
        PxEq(127, TtyEq(ttyIo, "ac\bbc\b\n"), 1);
        TtyW(m, "abXc\x1b[D\x1b[D\x1b[3~\n");                          // Delete under the cursor
        PxEq(128, Sys.Read(s, b, 64), 4);
        PxEq(129, TtyEq(b, "abc\n"), 1);
        PxEq(130, TtyDrain(m, 11), 11);
        TtyW(m, "bc\x1b[Ha\x1b[Fd\n");                                // Home, insert, End, append
        PxEq(131, Sys.Read(s, b, 64), 5);
        PxEq(132, TtyEq(b, "abcd\n"), 1);
        PxEq(133, TtyDrain(m, 13), 13);
        TtyW(m, "abxc\x1b[D\b\n");                                      // Backspace before the cursor
        PxEq(134, Sys.Read(s, b, 64), 4);
        PxEq(135, TtyEq(b, "abc\n"), 1);
        PxEq(136, TtyDrain(m, 11), 11);
        TtyW(m, "q\x1b[A\x1b[B\x1b[Dz\n");                             // Up/Down swallowed, never typed
        PxEq(137, Sys.Read(s, b, 64), 3);
        PxEq(138, TtyEq(b, "zq\n"), 1);
        PxEq(139, TtyDrain(m, 6), 6);                                 // q, left, z q, back, newline

        int refused0 = Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_STAT, 3);
        int i = 0;
        while (i < 300)
        {
            PokeByte(b + i, 120);
            i = i + 1;
        }
        PokeByte(b + 300, 10);
        PxEq(120, Sys.FWrite(m, b, 301), 301);
        PxEq(121, Sys.Read(s, b, 1024), TtyMaxLine() + 1);         // 255 x + \n: never more
        PxEq(122, Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_STAT, 3) - refused0, 300 - TtyMaxLine());
        PxEq(123, TtyDrain(m, 301), 301);                            // 255 echoed, 45 bells, \n

        // ---- C: EOF ----
        TtyB(m, 4);
        PxEq(130, Sys.Read(s, b, 64), 0);                            // Ctrl-D on an empty line
        TtyW(m, "z\n");
        PxEq(131, Sys.Read(s, b, 64), 2);                            // input goes on after it
        TtyW(m, "ab");
        TtyB(m, 4);
        PxEq(132, Sys.Read(s, b, 64), 2);                            // the text, no newline
        PxEq(133, TtyEq(b, "ab"), 1);
        TtyDrain(m, 2 + 2);

        // ---- D: raw ----
        PxEq(140, Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, 0), 0);
        TtyW(m, "q");
        PxEq(141, Sys.Read(s, b, 8), 1);                              // no Enter needed
        PxEq(142, PeekByte(b), 113);
        PxEq(143, Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 1), 0);  // and no echo
        Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, M12.Abi.SyscallABI.TTY_ECHO);
        TtyW(m, "r");
        PxEq(144, Sys.Read(s, b, 8), 1);
        PxEq(145, TtyDrain(m, 1), 1);                                 // echo without canonical

        // ---- E: 1500 bytes through a 512-byte queue, nothing lost ----
        Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, 0);
        int c = Sys.Fork();
        if (c == 0)
        {
            int j = 0;
            while (j < 1500)
            {
                PokeByte(b + j, (j * 13 + 1) & 255);
                j = j + 1;
            }
            Sys.ExitStatus(Sys.FWrite(m, b, 1500) == 1500 ? 0 : 1);   // waits while full
        }
        int got = 0;
        int bad = 0;
        while (got < 1500)
        {
            int r = Sys.Read(s, b + got, 1500 - got);
            if (r <= 0)
                break;
            got = got + r;
        }
        i = 0;
        while (i < got)
        {
            if (PeekByte(b + i) != ((i * 13 + 1) & 255))
                bad = bad + 1;
            i = i + 1;
        }
        PxEq(150, got, 1500);
        PxEq(151, bad, 0);
        PxEq(152, PxWaitStatus(c), 0);
        Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, TtyCanon);

        // ---- F: a blocked reader, woken by input / by a signal ----
        c = Sys.Fork();
        if (c == 0)
            Sys.ExitStatus(Sys.Read(s, b, 64) == 3 ? 0 : 1);
        Sys.Sleep(50);
        TtyW(m, "hi\n");
        PxEq(160, PxWaitStatus(c), 0);
        TtyDrain(m, 3);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Signal(M12.Abi.SyscallABI.SIGUSR1, Sys.TestSigHandlerAddr());
            int r = Sys.Read(s, b, 64);
            Sys.ExitStatus(r == -1 && Sys.Errno() == 4 ? 0 : 1);
        }
        Sys.Sleep(50);
        Sys.KillSig(c, M12.Abi.SyscallABI.SIGUSR1);
        PxEq(161, PxWaitStatus(c), 0);                                 // EINTR

        // ---- G: job control ----
        int leader = Sys.Fork();
        if (leader == 0)
            Sys.ExitStatus(TtyLeader(t, me, b));
        int ready = Sys.Recv(sb);
        PxEq(170, ready, 0x55);
        if (ready == 0x55)
        {
            Sys.Sleep(80);
            TtyB(m, 3);                                                 // Ctrl-C: the job only
            Sys.Sleep(80);
            TtyW(m, "ok\n");
        }
        int lw = 0;
        while (lw < 500 && Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, leader) != -1)
        {
            Sys.Sleep(10);
            lw = lw + 1;
        }
        if (lw >= 500)
            Sys.Kill(leader);                                           // stuck: fail, never hang
        PxEq(171, PxWaitStatus(leader), 0);
        TtyDrain(m, 3 + 3);

        // ---- G2: Ctrl-Z stops the job; bg lets it run (its read waits in
        // the background); fg gives it the terminal and its read, restarted,
        // gets the line ----
        leader = Sys.Fork();
        if (leader == 0)
            Sys.ExitStatus(TtyJobLeader(t, me, b));
        ready = Sys.Recv(sb);
        PxEq(175, ready, 0x55);
        if (ready == 0x55)
        {
            Sys.Sleep(80);
            TtyB(m, 26);                                                // Ctrl-Z
            int go = Sys.Recv(sb);
            PxEq(176, go, 0x56);                                        // stopped, bg'd, fg'd
            Sys.Sleep(50);
            TtyW(m, "go\n");
        }
        lw = 0;
        while (lw < 500 && Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, leader) != -1)
        {
            Sys.Sleep(10);
            lw = lw + 1;
        }
        if (lw >= 500)
            Sys.Kill(leader);
        PxEq(177, PxWaitStatus(leader), 0);
        TtyDrain(m, 3 + 3);

        // ---- H: output outlives its writer; hangup ----
        c = Sys.Fork();
        if (c == 0)
        {
            TtyW(s, "bye");
            Sys.ExitStatus(0);
        }
        PxEq(180, PxWaitStatus(c), 0);
        PxEq(181, Sys.Read(m, b, 64), 3);                               // after it exited
        PxEq(182, TtyEq(b, "bye"), 1);
        Sys.Close(m);
        PxEq(183, Sys.Read(s, b, 64), 0);                              // master gone: hangup
        PxEq(184, VcErr(TtyW(s, "x"), 5), 1);                           // EIO
        Sys.Close(s);
        PxEq(185, Sys.OpenPtr(TtyPathOf(t), 2) < 0 ? 1 : 0, 1);         // the PTY is free again
        int m2 = Sys.Open("/DEV/PTMX", 2);
        int s2 = Sys.OpenPtr(TtyPathOf(Sys.TtyCtl(m2, M12.Abi.SyscallABI.TC_PTSNUM, 0)), 2);
        Sys.Close(s2);
        PxEq(186, Sys.Read(m2, b, 64), 0);                             // every slave gone: EOF
        Sys.Close(m2);

        // ---- I: the terminal is fd 0 of what the shell started (us) ----
        PxEq(190, Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_GETMODE, 0) >= 0 ? 1 : 0, 1);
        PxEq(191, Sys.TtyCtl(0, M12.Abi.SyscallABI.TC_STAT, 2), Sys.GetSid(0));

        // ---- J: a shell on a PTY ----
        TtyShellSection(b);

        // ---- K: access control, PTMX with no fd left, atomic mode switch ----
        TtyAccessSection(b, sb, me);

        PxEq(900, Sys.FdInfo(0, 4), 0);
        PxKernelClean(901);
        if (pxBad == 0)
            TestVerdict.Pass("tty (canonical: erase/kill/one line per read/long line refused with a bell; cursor editing - arrows, Home/End, Delete, insert in the middle; Ctrl-Z stops the job, bg/fg resume it (waitpid WUNTRACED); EOF; raw + echo apart; 1500 bytes through a 512 queue; reader woken by input and by a signal; Ctrl-C only the foreground job; output outlives its writer; hangup both ways; PTY access by fd/grant only, no takeover or disturbance from another session or a background job; PTMX on a full fd table leaks no PTY; leaving canonical mode moves the line whole or not at all; a shell on a PTY survives a crashing job, Ctrl-C, Ctrl-Z + jobs + fg, and exits cleanly; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("tty: {0} of {1} checks failed", pxBad, pxChecks);
    }

    private static int TtyMaxLine() { return 255; }

    // G's session leader: its own session on PTY t; a job in its own group
    // in the foreground; Ctrl-C must kill the job, not the leader, which
    // then takes the terminal back and reads a line.
    private static int TtyLeader(int t, int tester, nint b)
    {
        // every early failure still tells the tester (it waits for a word)
        if (Sys.SetSid() < 0)
        {
            Sys.Send(tester, 0x66);
            return 1;
        }
        int s = Sys.OpenPtr(TtyPathOf(t), 2);
        if (s < 0 || Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETCTTY, 0) != 0)
        {
            Sys.Send(tester, 0x66);
            return 2;
        }
        int job = Sys.Fork();
        if (job == 0)
        {
            Sys.SetPgid(0, 0);
            Sys.Read(s, b, 64);                  // background until made foreground, then Ctrl-C
            Sys.ExitStatus(0);
        }
        Sys.SetPgid(job, job);
        if (Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETPGRP, job) != 0)
        {
            Sys.Send(tester, 0x66);
            Sys.Kill(job);
            return 3;
        }
        Sys.Send(tester, 0x55);
        int st = PxWaitStatus(job);
        if (st != 128 + 2)
            return 4;                                                 // killed by SIGINT
        if (Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETPGRP, Sys.GetPgid(0)) != 0)
            return 5;
        if (Sys.Read(s, b, 64) != 3 || TtyEq(b, "ok\n") == 0)
            return 6;                                                 // the leader still reads
        return 0;
    }

    // G2's session leader: a job reading the terminal in the foreground;
    // Ctrl-Z must stop it (waitpid WUNTRACED: W_STOPPED | SIGTSTP); SIGCONT
    // without the terminal (bg) must leave its read waiting; then fg - and
    // its read (re-issued after the stop) gets the tester's line.
    private static int TtyJobLeader(int t, int tester, nint b)
    {
        if (Sys.SetSid() < 0)
        {
            Sys.Send(tester, 0x66);
            return 1;
        }
        int s = Sys.OpenPtr(TtyPathOf(t), 2);
        if (s < 0 || Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETCTTY, 0) != 0)
        {
            Sys.Send(tester, 0x66);
            return 2;
        }
        int job = Sys.Fork();
        if (job == 0)
        {
            Sys.SetPgid(0, 0);
            int r = Sys.Read(s, b, 64);
            if (r == 3 && TtyEq(b, "go\n") != 0)
                Sys.ExitStatus(0);
            if (r < 0)
                Sys.ExitStatus(100 + Sys.Errno());
            Sys.ExitStatus(10 + r);
        }
        Sys.SetPgid(job, job);
        Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETPGRP, job);
        Sys.Send(tester, 0x55);
        int w = Sys.WaitEx(job, Sys.WUNTRACED);
        int st = Sys.WaitStatus();
        if (w != job || st != (Sys.W_STOPPED | Sys.SIGTSTP))
        {
            Sys.Send(tester, 0x66);
            Sys.Kill(job);
            return 3;
        }
        Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETPGRP, Sys.GetPgid(0));   // the shell would take it back
        Sys.KillSig(-job, Sys.SIGCONT);                                 // bg
        Sys.Sleep(100);
        int nh = Sys.WaitEx(job, Sys.WNOHANG);
        if (nh != 0)
        {
            Sys.Send(tester, 0x66);
            if (nh == job)
                return 50 + Sys.WaitStatus();                           // it ended: its exit code
            return 30 + Sys.Errno();                                    // must still be waiting
        }
        Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETPGRP, job);              // fg
        Sys.Send(tester, 0x56);
        w = Sys.WaitEx(job, Sys.WUNTRACED);
        if (w != job || Sys.WaitStatus() != 0)
            return 5;
        return 0;
    }

    // K's session leader: takes PTY s (inherited fd), puts a job of its own
    // in a background group - which must not change the mode or take the
    // foreground - then holds the session until the tester says go.
    private static int TtyGuardLeader(int s, int tester, nint sb)
    {
        if (Sys.SetSid() < 0 || Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETCTTY, 0) != 0)
        {
            Sys.Send(tester, 0x66);
            return 1;
        }
        int job = Sys.Fork();
        if (job == 0)
        {
            Sys.SetPgid(0, 0);
            int bad = 0;
            if (VcErr(Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, 0), 1) != 1)
                bad = bad + 1;
            if (VcErr(Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETPGRP, Sys.GetPgid(0)), 1) != 1)
                bad = bad + 2;
            Sys.ExitStatus(bad);
        }
        int st = PxWaitStatus(job);
        if (st != 0)
        {
            Sys.Send(tester, 0x66);
            return 10 + st;
        }
        if (Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, TtyCanon) != 0)
        {
            Sys.Send(tester, 0x66);
            return 3;                                                 // the leader itself may
        }
        Sys.Send(tester, 0x55);
        while (Sys.Recv(sb) < 0)
            Sys.Yield();
        return 0;
    }

    private static void TtyAccessSection(nint b, nint sb, int me)
    {
        int m = Sys.Open("/DEV/PTMX", 2);
        int t = Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_PTSNUM, 0);
        int s = Sys.OpenPtr(TtyPathOf(t), 2);
        PxEq(220, m >= 0 && s >= 0 ? 1 : 0, 1);

        // no fd of the PTY, no grant: its number opens nothing (any PTY)
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(m);
            Sys.Close(s);
            Sys.SetSid();
            int bad = 0;
            if (VcErr(Sys.OpenPtr(TtyPathOf(t), 2), 13) != 1)
                bad = bad + 1;
            int k = 1;
            while (k <= 3)
            {
                if (Sys.OpenPtr(TtyPathOf(k), 2) >= 0)
                    bad = bad + 2;
                k = k + 1;
            }
            Sys.ExitStatus(bad);
        }
        PxEq(221, PxWaitStatus(c), 0);

        // TC_GRANT: the master holder hands the PTY to a child that kept no
        // fd of it; the child opens it by path and attaches it after setsid
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.Close(m);
            Sys.Close(s);
            Sys.SetSid();
            Sys.Send(me, 0x57);
            while (Sys.Recv(sb) < 0)
                Sys.Yield();
            int s2 = Sys.OpenPtr(TtyPathOf(t), 2);
            if (s2 < 0)
                Sys.ExitStatus(1);
            if (Sys.TtyCtl(s2, M12.Abi.SyscallABI.TC_SETCTTY, 0) != 0)
                Sys.ExitStatus(2);
            if (Sys.TtyCtl(s2, M12.Abi.SyscallABI.TC_SETMODE, TtyCanon) != 0)
                Sys.ExitStatus(3);
            Sys.ExitStatus(0);
        }
        PxEq(222, Sys.Recv(sb), 0x57);
        PxEq(223, VcErr(Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_GRANT, c), 1), 1);   // a slave grants nothing
        PxEq(224, Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_GRANT, c), 0);
        Sys.Send(c, 1);
        PxEq(225, PxWaitStatus(c), 0);
        int sw = 0;
        while (sw < 100 && Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 2) != 0)
        {
            Sys.Sleep(10);                                            // VK_EXIT reaches the server after the wait
            sw = sw + 1;
        }
        PxEq(226, Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 2), 0);   // its session ended with it

        // a live session's terminal: no takeover, no disturbance from outside
        // or from its own background job (checked inside the leader)
        int ld = Sys.Fork();
        if (ld == 0)
            Sys.ExitStatus(TtyGuardLeader(s, me, sb));
        PxEq(230, Sys.Recv(sb), 0x55);
        c = Sys.Fork();
        if (c == 0)
        {
            Sys.SetSid();                                             // has the fd, not the terminal
            Sys.ExitStatus(VcErr(Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETCTTY, 0), 1) == 1 ? 0 : 1);
        }
        PxEq(231, PxWaitStatus(c), 0);
        PxEq(232, VcErr(Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, 0), 1), 1);
        PxEq(233, VcErr(Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETPGRP, me), 1), 1);
        PxEq(234, Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_GETMODE, 0), TtyCanon);
        PxEq(235, Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 2), ld);  // still the leader's
        Sys.Send(ld, 1);
        PxEq(236, PxWaitStatus(ld), 0);

        // PTMX with no fd left: fails, and the PTY it took is free again
        c = Sys.Fork();
        if (c == 0)
        {
            // every fd up to the ceiling (FD_LIMIT): one open, then dup2 onto the rest
            int last = Sys.OpenPtr(TtyPathOf(t), 2);
            int n = 0;
            int fdk = 0;
            while (fdk < M12.Abi.KernelConstants.FD_LIMIT && last >= 0)
            {
                if (fdk != last && Sys.Dup2(last, fdk) == fdk)
                    n = n + 1;
                fdk = fdk + 1;
            }
            int bad = 0;
            if (n != M12.Abi.KernelConstants.FD_LIMIT - 1 || last < 0)
                bad = bad + 1;
            int k = 0;
            while (k < 4)
            {
                if (Sys.Open("/DEV/PTMX", 2) >= 0)
                    bad = bad + 2;
                k = k + 1;
            }
            Sys.Close(last);
            if (Sys.Open("/DEV/PTMX", 2) < 0)
                bad = bad + 4;                                        // a slot leaked
            Sys.ExitStatus(bad);
        }
        PxEq(240, PxWaitStatus(c), 0);

        // leaving canonical mode with no room for the edit line: refused,
        // nothing moved; once there is room, the whole line moves
        PxEq(250, Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, M12.Abi.SyscallABI.TTY_ICANON), 0);
        int i = 0;
        while (i < 99)
        {
            PokeByte(b + i, 120);
            i = i + 1;
        }
        PokeByte(b + 99, 10);
        int w = 0;
        i = 0;
        while (i < 5)
        {
            w = w + Sys.FWrite(m, b, 100);
            i = i + 1;
        }
        PxEq(251, w, 500);
        PxEq(252, TtyW(m, "abcdefghijklmnopqrst"), 20);              // the edit line: 20 > 12 free
        PxEq(253, VcErr(Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, 0), 11), 1);   // EAGAIN
        PxEq(254, Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_GETMODE, 0), M12.Abi.SyscallABI.TTY_ICANON);
        PxEq(255, Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 0), 500);
        int lines = 0;
        i = 0;
        while (i < 5)
        {
            if (Sys.Read(s, b, 1024) == 100)
                lines = lines + 1;
            i = i + 1;
        }
        PxEq(256, lines, 5);
        PxEq(257, Sys.TtyCtl(s, M12.Abi.SyscallABI.TC_SETMODE, 0), 0);
        PxEq(258, Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 0), 20);  // the whole line
        PxEq(259, Sys.Read(s, b, 64), 20);
        PxEq(260, TtyEq(b, "abcdefghijklmnopqrst"), 1);
        Sys.Close(s);
        Sys.Close(m);
        int m3 = Sys.Open("/DEV/PTMX", 2);
        PxEq(261, m3 >= 0 ? 1 : 0, 1);
        Sys.Close(m3);
    }

    // Count "Magnos>" (the shell's prompt at the root) in [p, p+n).
    private static int Prompts(nint p, int n)
    {
        int k = 0;
        int i = 0;
        nint pr = Sys.StrPtr("Magnos>");
        while (i + 7 <= n)
        {
            int j = 0;
            while (j < 7 && PeekByte(p + i + j) == PeekByte(pr + j))
                j = j + 1;
            if (j == 7)
                k = k + 1;
            i = i + 1;
        }
        return k;
    }

    // Read the PTY's output until `want` prompts have been seen in total
    // (the output is kept in a rolling 2 KB window - enough to count them).
    private static nint shOut;
    private static int shLen;
    private static int shPrompts;

    private static int ShellUntil(int m, int want)
    {
        int idle = 0;
        while (shPrompts < want)
        {
            int avail = Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 1);
            if (avail <= 0)
            {
                if (idle >= 1500)
                    return 0;                  // 15 s with no output
                Sys.Sleep(10);
                idle = idle + 1;
                continue;
            }
            idle = 0;
            if (shLen > 1500)
            {
                // keep the last 3 bytes (a prompt split across reads)
                int k = 0;
                while (k < 3)
                {
                    PokeByte(shOut + k, PeekByte(shOut + shLen - 3 + k));
                    k = k + 1;
                }
                shLen = 3;
            }
            int r = Sys.Read(m, shOut + shLen, 512);
            if (r <= 0)
                return 0;
            int before = Prompts(shOut, shLen);
            shLen = shLen + r;
            shPrompts = shPrompts + Prompts(shOut, shLen) - before;
        }
        return 1;
    }

    // Until the shell's job is the terminal's foreground group (5 s).
    private static int ShellWaitFg(int m, int sh)
    {
        int w = 0;
        while (w < 500 && Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_GETPGRP, 0) == sh)
        {
            Sys.Sleep(10);
            w = w + 1;
        }
        if (Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_GETPGRP, 0) != sh)
            return 1;
        return 0;
    }

    // 1 if s occurs in the output window (shOut, shLen).
    private static int ShellSaw(string s)
    {
        int n = s.Length;
        int i = 0;
        while (i + n <= shLen)
        {
            int k = 0;
            while (k < n && PeekByte(shOut + i + k) == s[k])
                k = k + 1;
            if (k == n)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    private static void TtyShellSection(nint b)
    {
        shOut = Heap.Alloc(2048);
        shLen = 0;
        shPrompts = 0;
        int m = Sys.Open("/DEV/PTMX", 2);
        int s = Sys.OpenPtr(TtyPathOf(Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_PTSNUM, 0)), 2);
        // the shell gets the PTY as its fd 0 (spawned children inherit 0-2)
        Sys.Dup2(0, 12);
        Sys.Dup2(s, 0);
        int sh = Sys.Exec("BIN/SHELL.ELF");
        Sys.Dup2(12, 0);
        Sys.Close(12);
        Sys.Close(s);
        PxEq(200, sh > 0 ? 1 : 0, 1);
        PxEq(201, ShellUntil(m, 1), 1);                                // its prompt
        TtyW(m, "test ttycrash\n");
        PxEq(202, ShellUntil(m, 2), 1);                                // the job crashed: prompt again
        TtyW(m, "test ttyspin\n");
        // Ctrl-C only once the job really is the foreground group (loading
        // TEST.ELF takes a while; before that the shell itself is, and it
        // rightly catches the SIGINT)
        int fgw = 0;
        while (fgw < 1000 && Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_GETPGRP, 0) == sh)
        {
            Sys.Sleep(10);
            fgw = fgw + 1;
        }
        PxEq(208, Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_GETPGRP, 0) != sh ? 1 : 0, 1);
        Sys.Sleep(100);
        TtyB(m, 3);
        PxEq(203, ShellUntil(m, 3), 1);                                // Ctrl-C: the job, not the shell
        // Ctrl-Z, jobs, fg: the job stops, the shell lists it, fg resumes
        // it in the foreground, Ctrl-C then ends it
        TtyW(m, "test ttyspin\n");
        PxEq(210, ShellWaitFg(m, sh), 1);
        Sys.Sleep(100);
        TtyB(m, 26);
        PxEq(211, ShellUntil(m, 4), 1);                                // stopped: prompt
        TtyW(m, "jobs\n");
        PxEq(212, ShellUntil(m, 5), 1);
        PxEq(213, ShellSaw("Stopped"), 1);
        TtyW(m, "fg\n");
        PxEq(214, ShellWaitFg(m, sh), 1);                              // the job has the terminal again
        Sys.Sleep(100);
        TtyB(m, 3);
        PxEq(215, ShellUntil(m, 6), 1);
        TtyW(m, "pid\n");
        PxEq(204, ShellUntil(m, 7), 1);                                // still answering
        TtyW(m, "exit\n");
        int w = 0;
        while (w < 1000 && Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, sh) != -1)
        {
            while (Sys.TtyCtl(m, M12.Abi.SyscallABI.TC_STAT, 1) > 0)
                Sys.Read(m, b, 512);
            Sys.Sleep(10);
            w = w + 1;
        }
        PxEq(205, Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, sh), -1);     // the shell exited
        if (w >= 1000)
            Sys.Kill(sh);
        int r = 1;
        while (r > 0)
            r = Sys.Read(m, b, 512);                                    // drained, then hung up
        PxEq(206, r, 0);
        PxEq(207, Sys.Wait(sh), sh);
        Sys.Close(m);
    }

    /// <summary>`ttycrash` (run by `test tty` in a PTY shell): dies of SIGSEGV.</summary>
    private static void RunTtyCrash()
    {
        Sys.UserProbeWrite(0x100000, 1);
        TestVerdict.Fail("ttycrash: still alive");
    }

    /// <summary>`ttyspin` (run by `test tty`): blocks reading its terminal
    /// until Ctrl-C kills it.</summary>
    private static void RunTtySpin()
    {
        nint b = Heap.Alloc(64);
        Sys.Read(0, b, 64);
        TestVerdict.Fail("ttyspin: read returned");
    }
}
