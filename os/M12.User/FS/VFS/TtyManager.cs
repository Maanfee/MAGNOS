namespace M12.User;

/// <summary>
/// Terminals (docs/EN/TTY.md): the line discipline, as a VFS fd backend next
/// to pipes - it reuses their deferred replies, waiter completion, signal
/// cancel (VK_CANCEL -> EINTR) and fd lifecycle (fork / exec / close /
/// process death).
///
/// A terminal t has two sides:
///   * the slave (BACKEND_TTY_S, /DEV/TTY&lt;t&gt;) - what programs read and
///     write: stdin/stdout of a shell and its jobs;
///   * the master (BACKEND_TTY_M) - whoever plays the "keyboard and
///     screen": writes are typed input, reads are the terminal's output.
/// t = 0 is the console: its master (/DEV/TTYM0, root only) is held by
/// Init and handed to the input service (keys in); its output goes
/// straight to the console stream. t = 1..3 are PTYs: /DEV/PTMX allocates
/// one and returns its master; TC_PTSNUM names the slave.
///
/// Input (master write, byte by byte - TtyInput):
///   raw (no TTY_ICANON): bytes go to the input queue (TTY_IN_CAP);
///   canonical: an edit line (TTY_LINE_MAX) - Backspace/DEL erase, Ctrl-U
///     kills the line, Enter (CR -> LF) moves "line + \n" to the queue,
///     Ctrl-D moves the line without a newline, or on an empty line is EOF
///     (one read returns 0); a character past TTY_LINE_MAX is refused with
///     a bell (counted, TC_STAT 3) - never silently;
///   TTY_ISIG: Ctrl-C drops the edit line and signals SIGINT to the
///     foreground process group (VOP_KILLPG), echoing "^C".
/// A full input queue never drops: the master's write waits until a reader
/// makes room (like a pipe). Echo (TTY_ECHO) is separate from all of this:
/// it only writes what was accepted to the output side.
///
/// Reads (slave): canonical - up to and including one line; raw - what is
/// there (at least 1 byte). A reader waits while nothing is readable; also
/// while its process group is not the foreground group of the terminal
/// that is its session's (job control: a job started in the background,
/// or before the shell made it foreground, waits instead of stealing the
/// shell's input). Slave writes: the console - the console stream; a PTY -
/// the output queue (TTY_OUT_CAP), waiting while it is full.
/// Hangup: a PTY whose last master closed reads 0 and writes EIO; a master
/// whose last slave closed (after one was open) reads 0.
/// </summary>
public static partial class VFS
{
    public const int BACKEND_TTY_S = 4;
    public const int BACKEND_TTY_M = 5;
    public const int MAX_TTYS = 4;
    public const int TTY_IN_CAP = 512;
    public const int TTY_LINE_MAX = 255;
    public const int TTY_OUT_CAP = 1024;
    private const int TB_IN = 0;
    private const int TB_LINE = 512;
    private const int TB_OUT = 1024;
    private const int TW_SREAD = 1;
    private const int TW_SWRITE = 2;
    private const int TW_MREAD = 3;
    private const int TW_MWRITE = 4;
    private const int DELIM_EOF = 4;     // in the canonical queue: a Ctrl-D line end

    private static int[] ttyUsed;
    private static nint[] ttyBuf;
    private static int[] ttyMode;
    private static int[] ttyFg;
    private static int[] ttySid;
    private static int[] ttySRefs;
    private static int[] ttyMRefs;
    private static int[] ttySOpened;     // a slave was opened once (master EOF needs one)
    private static int[] ttyEof;         // pending empty-line EOFs
    private static int[] ttyInHead;
    private static int[] ttyInCount;
    private static int[] ttyDelims;      // line ends in the canonical queue
    private static int[] ttyLineLen;
    private static int[] ttyOutHead;
    private static int[] ttyOutCount;
    private static int[] ttyRefused;
    private static int[] ttyCur;         // edit cursor in the canonical line (0..ttyLineLen)
    private static int[] ttyEsc;         // escape-sequence parser state (EscByte)
    private static int[] ttyGrant;       // [pid] bit t: TC_GRANT let pid open PTY t by path

    private static int[] twKind;         // [pid] TW_*, 0 = not waiting
    private static int[] twTty;
    private static long[] twBuf;                  // client addresses: 64 bits (step 4.4)
    private static int[] twLen;
    private static int[] twDone;
    private static int[] twPgid;
    private static int[] twStamp;
    private static int twClock;
    private static int ttyKicking;

    private static void TtyInit()
    {
        int n = MAX_TTYS;
        int p = Process.SLOT_LIMIT;
        ttyUsed = new int[n]; ttyBuf = new nint[n]; ttyMode = new int[n]; ttyFg = new int[n];
        ttySid = new int[n]; ttySRefs = new int[n]; ttyMRefs = new int[n]; ttySOpened = new int[n];
        ttyEof = new int[n]; ttyInHead = new int[n]; ttyInCount = new int[n]; ttyDelims = new int[n];
        ttyLineLen = new int[n]; ttyOutHead = new int[n]; ttyOutCount = new int[n]; ttyRefused = new int[n];
        ttyCur = new int[n]; ttyEsc = new int[n];
        ttyGrant = new int[p];
        twKind = new int[p]; twTty = new int[p]; twBuf = new long[p]; twLen = new int[p];
        twDone = new int[p]; twPgid = new int[p]; twStamp = new int[p];
        TtyReset(0);
        ttyUsed[0] = 1;
    }

    private static int TtyReset(int t)
    {
        if (ttyBuf[t] == 0)
            ttyBuf[t] = (nint)FsMem.AllocFrame();
        if (ttyBuf[t] == 0)
            return -1;
        ttyMode[t] = M12.Abi.SyscallABI.TTY_ICANON | M12.Abi.SyscallABI.TTY_ECHO | M12.Abi.SyscallABI.TTY_ISIG;
        ttyFg[t] = 0; ttySid[t] = 0; ttySRefs[t] = 0; ttyMRefs[t] = 0; ttySOpened[t] = 0;
        ttyEof[t] = 0; ttyInHead[t] = 0; ttyInCount[t] = 0; ttyDelims[t] = 0; ttyLineLen[t] = 0;
        ttyOutHead[t] = 0; ttyOutCount[t] = 0; ttyRefused[t] = 0;
        ttyCur[t] = 0; ttyEsc[t] = 0;
        return 0;
    }

    private static int TB(int t, int off, int i) { return FsMem.ReadU8(ttyBuf[t] + off + i); }
    private static void TBW(int t, int off, int i, int b) { FsMem.WriteU8(ttyBuf[t] + off + i, b); }

    private static int CanonOn(int t) { return ttyMode[t] & M12.Abi.SyscallABI.TTY_ICANON; }

    // ---- output side (echo and slave writes) ----

    // One byte to the terminal's output: the console stream (t 0), or the
    // PTY's output queue. 0 = full (only a PTY can be).
    private static int TtyOut(int t, int b)
    {
        if (t == 0)
        {
            Console.Write((char)b);
            return 1;
        }
        if (ttyOutCount[t] >= TTY_OUT_CAP)
            return 0;
        int at = ttyOutHead[t] + ttyOutCount[t];
        if (at >= TTY_OUT_CAP)
            at = at - TTY_OUT_CAP;
        TBW(t, TB_OUT, at, b);
        ttyOutCount[t] = ttyOutCount[t] + 1;
        return 1;
    }

    private static void Echo(int t, int b)
    {
        if ((ttyMode[t] & M12.Abi.SyscallABI.TTY_ECHO) != 0)
            TtyOut(t, b);
    }

    // ---- input side (master writes) ----

    private static int InFree(int t) { return TTY_IN_CAP - ttyInCount[t]; }

    private static void InPush(int t, int b)
    {
        int at = ttyInHead[t] + ttyInCount[t];
        if (at >= TTY_IN_CAP)
            at = at - TTY_IN_CAP;
        TBW(t, TB_IN, at, b);
        ttyInCount[t] = ttyInCount[t] + 1;
    }

    // Move the edit line (+ its end: '\n', or DELIM_EOF) to the queue.
    // 0 when it does not fit yet (the master's write waits).
    private static int PushLine(int t, int end)
    {
        if (InFree(t) < ttyLineLen[t] + 1)
            return 0;
        int i = 0;
        while (i < ttyLineLen[t])
        {
            InPush(t, TB(t, TB_LINE, i));
            i = i + 1;
        }
        InPush(t, end);
        ttyDelims[t] = ttyDelims[t] + 1;
        ttyLineLen[t] = 0;
        return 1;
    }

    /// <summary>One typed byte. 1 = taken (or deliberately refused with a
    /// bell), 0 = no room yet - the caller keeps it and waits.</summary>
    private static int TtyInput(int t, int b)
    {
        if ((ttyMode[t] & M12.Abi.SyscallABI.TTY_ISIG) != 0 && (b == 3 || b == 26))
        {
            // Ctrl-C: SIGINT, Ctrl-Z: SIGTSTP - to the foreground group only
            ttyLineLen[t] = 0;
            ttyCur[t] = 0;
            ttyEsc[t] = 0;
            Echo(t, 94);
            if (b == 3)
                Echo(t, 67);
            else
                Echo(t, 90);
            Echo(t, 10);
            int sig = M12.Abi.SyscallABI.SIGINT;
            if (b == 26)
                sig = M12.Abi.SyscallABI.SIGTSTP;
            if (ttyFg[t] > 0)
                FsShim.Op(M12.Abi.SyscallABI.VOP_KILLPG, 0, 0, ttyFg[t], sig, 0, 0);
            return 1;
        }
        if (CanonOn(t) == 0)
        {
            if (InFree(t) <= 0)
                return 0;
            InPush(t, b);
            Echo(t, b);
            return 1;
        }
        // Escape sequences (the keyboard's arrows / Home / End / Delete):
        // ESC [ C right, D left, H home, F end, 3 ~ delete; A/B (no history)
        // and anything else are swallowed - never typed into the line.
        if (ttyEsc[t] != 0)
            return EscByte(t, b);
        if (b == 27)
        {
            ttyEsc[t] = 1;
            return 1;
        }
        if (b == 13)
            b = 10;
        if (b == 10)
        {
            if (PushLine(t, 10) == 0)
                return 0;
            ttyCur[t] = 0;
            Echo(t, 10);
            return 1;
        }
        if (b == 4)
        {
            if (ttyLineLen[t] == 0)
            {
                ttyEof[t] = ttyEof[t] + 1;
                return 1;
            }
            if (PushLine(t, DELIM_EOF) == 0)
                return 0;
            ttyCur[t] = 0;
            return 1;
        }
        if (b == 8 || b == 127)
        {
            if (ttyCur[t] > 0)
            {
                CursorLeft(t);
                DeleteAt(t);
            }
            return 1;
        }
        if (b == 21)
        {
            // Ctrl-U: to the end, then erase all of it
            while (ttyCur[t] < ttyLineLen[t])
                CursorRight(t);
            while (ttyLineLen[t] > 0)
            {
                ttyLineLen[t] = ttyLineLen[t] - 1;
                Echo(t, 8);
                Echo(t, 32);
                Echo(t, 8);
            }
            ttyCur[t] = 0;
            return 1;
        }
        if (ttyLineLen[t] >= TTY_LINE_MAX)
        {
            ttyRefused[t] = ttyRefused[t] + 1;
            Echo(t, 7);
            return 1;
        }
        InsertAt(t, b);
        return 1;
    }

    // One byte of an escape sequence in canonical mode.
    private static int EscByte(int t, int b)
    {
        int st = ttyEsc[t];
        if (st == 1)
        {
            if (b == 91)               // '['
                ttyEsc[t] = 2;
            else
                ttyEsc[t] = 0;         // ESC x: dropped
            return 1;
        }
        if (st == 2)
        {
            ttyEsc[t] = 0;
            if (b == 67 && ttyCur[t] < ttyLineLen[t])
                CursorRight(t);
            else if (b == 68 && ttyCur[t] > 0)
                CursorLeft(t);
            else if (b == 72)
            {
                while (ttyCur[t] > 0)
                    CursorLeft(t);
            }
            else if (b == 70)
            {
                while (ttyCur[t] < ttyLineLen[t])
                    CursorRight(t);
            }
            else if (b == 51)          // '3' ... '~': Delete
                ttyEsc[t] = 3;
            return 1;
        }
        ttyEsc[t] = 0;                 // st 3: the '~' (or garbage)
        if (b == 126 && ttyCur[t] < ttyLineLen[t])
            DeleteAt(t);
        return 1;
    }

    // The screen cursor follows the edit cursor: '\b' moves left without
    // erasing; moving right re-prints the character passed over.
    private static void CursorLeft(int t)
    {
        ttyCur[t] = ttyCur[t] - 1;
        Echo(t, 8);
    }

    private static void CursorRight(int t)
    {
        Echo(t, TB(t, TB_LINE, ttyCur[t]));
        ttyCur[t] = ttyCur[t] + 1;
    }

    // Insert b at the cursor: shift the tail right, re-print it, come back.
    private static void InsertAt(int t, int b)
    {
        int cur = ttyCur[t];
        int i = ttyLineLen[t];
        while (i > cur)
        {
            TBW(t, TB_LINE, i, TB(t, TB_LINE, i - 1));
            i = i - 1;
        }
        TBW(t, TB_LINE, cur, b);
        ttyLineLen[t] = ttyLineLen[t] + 1;
        i = cur;
        while (i < ttyLineLen[t])
        {
            Echo(t, TB(t, TB_LINE, i));
            i = i + 1;
        }
        ttyCur[t] = cur + 1;
        i = ttyLineLen[t];
        while (i > ttyCur[t])
        {
            Echo(t, 8);
            i = i - 1;
        }
    }

    // Delete the character under the cursor: shift the tail left, re-print
    // it, blank the old last column, come back.
    private static void DeleteAt(int t)
    {
        int cur = ttyCur[t];
        int i = cur;
        while (i + 1 < ttyLineLen[t])
        {
            TBW(t, TB_LINE, i, TB(t, TB_LINE, i + 1));
            i = i + 1;
        }
        ttyLineLen[t] = ttyLineLen[t] - 1;
        i = cur;
        while (i < ttyLineLen[t])
        {
            Echo(t, TB(t, TB_LINE, i));
            i = i + 1;
        }
        Echo(t, 32);
        i = ttyLineLen[t] + 1;
        while (i > cur)
        {
            Echo(t, 8);
            i = i - 1;
        }
    }

    // ---- what a waiter could do now ----

    private static int Hungup(int t)
    {
        if (t != 0 && ttyMRefs[t] == 0)
            return 1;
        return 0;
    }

    private static int SlaveReadable(int t)
    {
        if (Hungup(t) != 0 || ttyEof[t] > 0)
            return 1;
        if (CanonOn(t) != 0)
        {
            if (ttyDelims[t] > 0)
                return 1;
            return 0;
        }
        if (ttyInCount[t] > 0)
            return 1;
        return 0;
    }

    // Job control: may a reader of group pgid read t now?
    private static int MayRead(int t, int pgid, int sid)
    {
        if (ttySid[t] == 0 || ttyFg[t] <= 0 || sid != ttySid[t])
            return 1;
        if (pgid == ttyFg[t])
            return 1;
        return 0;
    }

    // Take up to len readable bytes into local buffer dst. Returns the count.
    private static int SlaveTake(int t, nint dst, int len)
    {
        if (ttyInCount[t] == 0 || CanonOn(t) != 0 && ttyDelims[t] == 0)
        {
            if (ttyEof[t] > 0)
                ttyEof[t] = ttyEof[t] - 1;
            return 0;                       // EOF or hangup
        }
        int n = 0;
        while (n < len && ttyInCount[t] > 0)
        {
            int b = TB(t, TB_IN, ttyInHead[t]);
            ttyInHead[t] = ttyInHead[t] + 1;
            if (ttyInHead[t] >= TTY_IN_CAP)
                ttyInHead[t] = 0;
            ttyInCount[t] = ttyInCount[t] - 1;
            if (CanonOn(t) != 0 && (b == 10 || b == DELIM_EOF))
            {
                ttyDelims[t] = ttyDelims[t] - 1;
                if (b == 10)
                {
                    FsMem.WriteU8(dst + n, 10);
                    n = n + 1;
                }
                return n;
            }
            FsMem.WriteU8(dst + n, b);
            n = n + 1;
        }
        return n;
    }

    private static int MasterTake(int t, nint dst, int len)
    {
        int n = 0;
        while (n < len && ttyOutCount[t] > 0)
        {
            FsMem.WriteU8(dst + n, TB(t, TB_OUT, ttyOutHead[t]));
            ttyOutHead[t] = ttyOutHead[t] + 1;
            if (ttyOutHead[t] >= TTY_OUT_CAP)
                ttyOutHead[t] = 0;
            ttyOutCount[t] = ttyOutCount[t] - 1;
            n = n + 1;
        }
        return n;
    }

    private static nint TtyScratch()
    {
        return ttyBuf[0] + 2048;   // 2 KB of the console frame, unused by its rings
    }

    // ---- the operations (immediate path, as the client being served) ----

    private static int TtyIndexOf(int ofd)
    {
        int t = OfdTable[ofd].ofdFile;
        if (t < 0 || t >= MAX_TTYS || ttyUsed[t] == 0)
            return -1;
        return t;
    }

    private static int TtyRead(int ofd, long buf, int len)
    {
        int t = TtyIndexOf(ofd);
        if (t < 0)
            return Capability.Fail(Capability.EBADF);
        int pid = Process.GetCurrentId();
        if (OfdTable[ofd].ofdBackend == BACKEND_TTY_S)
        {
            int pgid = FsShim.Query(M12.Abi.SyscallABI.VQ_PGID, pid, 0);
            int sid = FsShim.Query(M12.Abi.SyscallABI.VQ_SID, pid, 0);
            if (MayRead(t, pgid, sid) != 0 && SlaveReadable(t) != 0)
                return TtyDeliver(pid, t, TW_SREAD, buf, len, 1);
            return TtyWait(pid, t, TW_SREAD, buf, len, 0, pgid);
        }
        if (ttyOutCount[t] > 0 || (ttySOpened[t] != 0 && ttySRefs[t] == 0))
            return TtyDeliver(pid, t, TW_MREAD, buf, len, 1);
        return TtyWait(pid, t, TW_MREAD, buf, len, 0, 0);
    }

    private static int TtyWrite(int ofd, long buf, int len)
    {
        int t = TtyIndexOf(ofd);
        if (t < 0)
            return Capability.Fail(Capability.EBADF);
        int pid = Process.GetCurrentId();
        int kind = TW_SWRITE;
        if (OfdTable[ofd].ofdBackend == BACKEND_TTY_M)
            kind = TW_MWRITE;
        if (kind == TW_SWRITE && Hungup(t) != 0)
            return Capability.Fail(Capability.EIO);
        int r = TtyPush(pid, t, kind, buf, len, 0, 1);
        if (r == -2)
            return TtyWait(pid, t, kind, buf, len, TtyPushed, 0);
        return r;
    }

    private static int TtyPushed;

    // Write as much of [buf+done, buf+len) as fits. Returns the total
    // written (all of it), -2 with TtyPushed = progress when it has to
    // wait, or -1 on a fault. now != 0: pid is the client being served.
    private static int TtyPush(int pid, int t, int kind, long buf, int len, int done, int now)
    {
        nint s = TtyScratch();
        while (done < len)
        {
            int n = len - done;
            if (n > 256)
                n = 256;
            int c;
            if (now != 0)
                c = UserCopy.CopyFromUser(s, buf + done, n);
            else
                c = UserCopy.CopyFromProcess(pid, s, buf + done, n);
            if (c != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
            int i = 0;
            while (i < n)
            {
                int took;
                if (kind == TW_MWRITE)
                    took = TtyInput(t, FsMem.ReadU8(s + i));
                else
                    took = TtyOut(t, FsMem.ReadU8(s + i));
                if (took == 0)
                {
                    // Full: let a waiting reader drain it - and then try
                    // again before waiting, or that reader (now empty-
                    // handed and waiting itself) and this writer would
                    // each wait for the other (lost wakeup).
                    TtyKickOthers(t, pid);
                    if (kind == TW_MWRITE)
                        took = TtyInput(t, FsMem.ReadU8(s + i));
                    else
                        took = TtyOut(t, FsMem.ReadU8(s + i));
                }
                if (took == 0)
                {
                    TtyPushed = done + i;
                    return -2;
                }
                i = i + 1;
            }
            done = done + n;
        }
        TtyKickOthers(t, pid);
        return done;
    }

    // Copy what is readable to the reader (now: as the client; else into
    // a waiting pid). Returns the count.
    private static int TtyDeliver(int pid, int t, int kind, long buf, int len, int now)
    {
        nint s = TtyScratch();
        if (len > 1024)
            len = 1024;
        int n;
        if (kind == TW_SREAD)
            n = SlaveTake(t, s, len);
        else
            n = MasterTake(t, s, len);
        if (n > 0)
        {
            int c;
            if (now != 0)
                c = UserCopy.CopyToUser(buf, s, n);
            else
                c = UserCopy.CopyToProcess(pid, buf, s, n);
            if (c != UserCopy.OK)
                return Capability.Fail(Capability.EFAULT);
        }
        TtyKickOthers(t, pid);
        return n;
    }

    private static int TtyWait(int pid, int t, int kind, long buf, int len, int done, int pgid)
    {
        if (Process.WouldDeadlockIfBlocked() != 0)
        {
            if (done > 0)
                return done;
            return Capability.Fail(Capability.EAGAIN);
        }
        twKind[pid] = kind;
        twTty[pid] = t;
        twBuf[pid] = buf;
        twLen[pid] = len;
        twDone[pid] = done;
        twPgid[pid] = pgid;
        twClock = twClock + 1;
        twStamp[pid] = twClock;
        return Process.Defer();
    }

    // ---- completing waiters ----

    private static void TtyKickOthers(int t, int self)
    {
        if (ttyKicking != 0)
            return;
        ttyKicking = 1;
        int progress = 1;
        while (progress != 0)
        {
            progress = 0;
            int pid = NextWaiter(t, self);
            while (pid >= 0)
            {
                if (TryComplete(pid) != 0)
                    progress = 1;
                pid = NextWaiterAfter(t, self, twStamp[pid]);
            }
        }
        ttyKicking = 0;
    }

    private static int NextWaiter(int t, int self) { return NextWaiterAfter(t, self, 0); }

    private static int NextWaiterAfter(int t, int self, int stamp)
    {
        int best = -1;
        int p = 0;
        while (p < Process.SLOT_LIMIT)
        {
            if (twKind[p] != 0 && twTty[p] == t && p != self && twStamp[p] > stamp
                && (best < 0 || twStamp[p] < twStamp[best]))
                best = p;
            p = p + 1;
        }
        return best;
    }

    // 1 if pid's wait finished now (answered).
    private static int TryComplete(int pid)
    {
        int t = twTty[pid];
        int kind = twKind[pid];
        if (kind == TW_SREAD)
        {
            int sid = FsShim.Query(M12.Abi.SyscallABI.VQ_SID, pid, 0);
            // its group now (the shell may have moved it since it began waiting)
            twPgid[pid] = FsShim.Query(M12.Abi.SyscallABI.VQ_PGID, pid, 0);
            if (MayRead(t, twPgid[pid], sid) == 0 || SlaveReadable(t) == 0)
                return 0;
            twKind[pid] = 0;
            Finish(pid, TtyDeliverQuiet(pid, t, TW_SREAD));
            return 1;
        }
        if (kind == TW_MREAD)
        {
            if (ttyOutCount[t] == 0 && (ttySOpened[t] == 0 || ttySRefs[t] > 0))
                return 0;
            twKind[pid] = 0;
            Finish(pid, TtyDeliverQuiet(pid, t, TW_MREAD));
            return 1;
        }
        // writers: hangup ends a slave write; otherwise push more
        if (kind == TW_SWRITE && Hungup(t) != 0)
        {
            twKind[pid] = 0;
            int d = twDone[pid];
            if (d > 0)
                Finish(pid, d);
            else
                Finish(pid, Capability.FailFor(pid, Capability.EIO));
            return 1;
        }
        int before = twDone[pid];
        int r = TtyPushQuiet(pid, t, kind);
        if (r == -2)
        {
            twDone[pid] = TtyPushed;
            return TtyPushed > before ? 1 : 0;
        }
        twKind[pid] = 0;
        Finish(pid, r);
        return 1;
    }

    private static int TtyDeliverQuiet(int pid, int t, int kind)
    {
        nint s = TtyScratch();
        int len = twLen[pid];
        if (len > 1024)
            len = 1024;
        int n;
        if (kind == TW_SREAD)
            n = SlaveTake(t, s, len);
        else
            n = MasterTake(t, s, len);
        if (n > 0 && UserCopy.CopyToProcess(pid, twBuf[pid], s, n) != UserCopy.OK)
            return Capability.FailFor(pid, Capability.EFAULT);
        return n;
    }

    private static int TtyPushQuiet(int pid, int t, int kind)
    {
        nint s = TtyScratch();
        int done = twDone[pid];
        int len = twLen[pid];
        while (done < len)
        {
            int n = len - done;
            if (n > 256)
                n = 256;
            if (UserCopy.CopyFromProcess(pid, s, twBuf[pid] + done, n) != UserCopy.OK)
                return Capability.FailFor(pid, Capability.EFAULT);
            int i = 0;
            while (i < n)
            {
                int took;
                if (kind == TW_MWRITE)
                    took = TtyInput(t, FsMem.ReadU8(s + i));
                else
                    took = TtyOut(t, FsMem.ReadU8(s + i));
                if (took == 0)
                {
                    TtyPushed = done + i;
                    return -2;
                }
                i = i + 1;
            }
            done = done + n;
        }
        return done;
    }

    private static void Finish(int pid, int value)
    {
        Process.SetSyscallReturn(pid, value);
        Process.Wake(pid);
    }

    /// <summary>VK_CANCEL / VK_EXIT: drop pid's terminal wait. Returns 1 if
    /// it had one; partial = bytes a write already moved (a signal then
    /// answers that count, not EINTR).</summary>
    public static int TtyDropWait(int pid)
    {
        if (twKind == null || pid < 0 || pid >= Process.SLOT_LIMIT || twKind[pid] == 0)
            return 0;
        twKind[pid] = 0;
        return 1;
    }

    public static int TtyWaitDone(int pid)
    {
        if (twKind == null || pid < 0 || pid >= Process.SLOT_LIMIT || twKind[pid] == 0)
            return 0;
        if (twKind[pid] == TW_SWRITE || twKind[pid] == TW_MWRITE)
            return twDone[pid];
        return 0;
    }

    /// <summary>VK_EXIT: a dying session leader gives its terminal up. pid:
    /// its slot (this server's tables), id: its Pid (what a session is named
    /// by - the process may be reaped already).</summary>
    public static void TtyOnExit(int pid, int id)
    {
        if (ttyUsed == null)
            return;
        if (pid > 0 && pid < Process.SLOT_LIMIT)
            ttyGrant[pid] = 0;                 // a grant names a process, never its recycled pid
        int t = 0;
        while (t < MAX_TTYS)
        {
            if (ttyUsed[t] != 0 && ttySid[t] != 0 && ttySid[t] == id)
            {
                ttySid[t] = 0;
                ttyFg[t] = 0;
                TtyKickOthers(t, -1);
            }
            t = t + 1;
        }
    }

    // ---- open / close ----

    private static int PathIs(nint path, string s)
    {
        nint p = path;
        if (UserCopy.PathByte(p) == 47)
            p = p + 1;
        int i = 0;
        while (true)
        {
            int a = UserCopy.PathByte(p + i);
            int b = 0;
            if (i < s.Length)
                b = s[i];
            if (a >= 97 && a <= 122)
                a = a - 32;
            if (a != b)
                return 0;
            if (a == 0)
                return 1;
            i = i + 1;
        }
    }

    /// <summary>Open() of a terminal path, or -2 if path is not one:
    /// /DEV/TTY0..3 (slaves), /DEV/TTY (the caller's controlling terminal),
    /// /DEV/PTMX (a new PTY, master side), /DEV/TTYM0 (the console's master:
    /// root only - Init, which hands it to the input service).</summary>
    public static int TtyOpenPath(nint path, int flags)
    {
        int pid = Process.GetCurrentId();
        if (PathIs(path, "DEV/PTMX") != 0)
        {
            int t = 1;
            while (t < MAX_TTYS && ttyUsed[t] != 0)
                t = t + 1;
            if (t >= MAX_TTYS)
                return Capability.Fail(Capability.EAGAIN);
            if (TtyReset(t) != 0)
                return Capability.Fail(Capability.ENOMEM);
            TtyClearGrants(t);
            ttyUsed[t] = 1;
            int mfd = TtyNewFd(pid, t, BACKEND_TTY_M, flags);
            if (mfd < 0)
                ttyUsed[t] = 0;   // no master fd was made (fd table full): the slot is free again
            return mfd;
        }
        if (PathIs(path, "DEV/TTYM0") != 0)
        {
            if (Capability.GetEuid(pid) != 0)
                return Capability.Fail(Capability.EACCES);
            return TtyNewFd(pid, 0, BACKEND_TTY_M, flags);
        }
        if (PathIs(path, "DEV/TTY") != 0)
        {
            int sid = FsShim.Query(M12.Abi.SyscallABI.VQ_SID, pid, 0);
            int c = 0;
            while (c < MAX_TTYS)
            {
                if (ttyUsed[c] != 0 && ttySid[c] != 0 && ttySid[c] == sid)
                    return TtyNewFd(pid, c, BACKEND_TTY_S, flags);
                c = c + 1;
            }
            return Capability.Fail(Capability.ENOENT);
        }
        int k = 0;
        while (k < MAX_TTYS)
        {
            if (PathIs(path, TtyName(k)) != 0)
            {
                if (ttyUsed[k] == 0)
                    return Capability.Fail(Capability.ENOENT);
                // A PTY's slave is not open to whoever knows its number:
                // root, a holder of one of its fds, or a TC_GRANT grantee.
                if (k != 0 && TtyMayAccess(pid, k) == 0)
                    return Capability.Fail(Capability.EACCES);
                if (Hungup(k) != 0)
                    return Capability.Fail(Capability.EIO);
                return TtyNewFd(pid, k, BACKEND_TTY_S, flags);
            }
            k = k + 1;
        }
        return -2;
    }

    private static string TtyName(int k)
    {
        if (k == 0) return "DEV/TTY0";
        if (k == 1) return "DEV/TTY1";
        if (k == 2) return "DEV/TTY2";
        return "DEV/TTY3";
    }

    private static int TtyNewFd(int pid, int t, int backend, int flags)
    {
        int fd = AllocFdFor(pid);
        if (fd < 0)
            return Capability.Fail(Capability.ENOMEM);
        int ofd = OfdOf(pid, fd);
        OfdTable[ofd].ofdBackend = backend;
        OfdTable[ofd].ofdFile = t;
        OfdTable[ofd].ofdPos = 0;
        OfdTable[ofd].ofdFlags = flags & (O_WRONLY | O_RDWR);
        if (backend == BACKEND_TTY_S)
        {
            ttySRefs[t] = ttySRefs[t] + 1;
            ttySOpened[t] = 1;
        }
        else
            ttyMRefs[t] = ttyMRefs[t] + 1;
        return fd;
    }

    /// <summary>ReleaseOfd: the last reference to a terminal side.</summary>
    private static void TtyRelease(int backend, int t)
    {
        if (t < 0 || t >= MAX_TTYS || ttyUsed[t] == 0)
            return;
        if (backend == BACKEND_TTY_S && ttySRefs[t] > 0)
            ttySRefs[t] = ttySRefs[t] - 1;
        if (backend == BACKEND_TTY_M && ttyMRefs[t] > 0)
            ttyMRefs[t] = ttyMRefs[t] - 1;
        TtyKickOthers(t, -1);                       // hangup / EOF for the other side
        if (t != 0 && ttySRefs[t] == 0 && ttyMRefs[t] == 0)
        {
            ttyUsed[t] = 0;
            TtyClearGrants(t);                      // a grant was for THIS PTY, not the next one in the slot
        }
    }

    // ---- permissions (docs/EN/TTY.md §8) ----
    // Authority over PTY t = holding one of its fds (an fd is only obtained
    // by an authorized open or handed on explicitly: inherited, shared,
    // forked), root, or an explicit TC_GRANT from a master holder. Knowing
    // the number of the PTY is never enough.

    private static int HoldsTty(int pid, int t, int backend)
    {
        int f = 0;
        while (f < FdCount(pid))
        {
            int ofd = OfdOf(pid, f);
            if (ofd >= 0 && OfdTable[ofd].ofdFile == t
                && (OfdTable[ofd].ofdBackend == backend
                    || (backend == 0 && (OfdTable[ofd].ofdBackend == BACKEND_TTY_S || OfdTable[ofd].ofdBackend == BACKEND_TTY_M))))
                return 1;
            f = f + 1;
        }
        return 0;
    }

    private static int TtyMayAccess(int pid, int t)
    {
        if (Capability.GetEuid(pid) == 0)
            return 1;
        if (pid >= 0 && pid < Process.SLOT_LIMIT && ((ttyGrant[pid] >> t) & 1) != 0)
            return 1;
        return HoldsTty(pid, t, 0);
    }

    private static void TtyClearGrants(int t)
    {
        int p = 0;
        while (p < Process.SLOT_LIMIT)
        {
            ttyGrant[p] = ttyGrant[p] & ~(1 << t);
            p = p + 1;
        }
    }

    // 1 iff the leader of session sid (a Pid) lives and still leads it
    private static int LeaderLive(int sid)
    {
        if (sid <= 0)
            return 0;
        int s = FsShim.Query(M12.Abi.SyscallABI.VQ_SLOT, sid, 0);
        if (s <= 0)
            return 0;
        if (FsShim.Query(M12.Abi.SyscallABI.VQ_SID, s, 0) == sid)
            return 1;
        return 0;
    }

    // TC_SETMODE / TC_SETPGRP through a slave: only the controlling
    // session's leader or its foreground group (before any session took
    // the terminal: anyone with access). A master holder - the terminal
    // emulator - always may.
    private static int TtyMayControl(int pid, int t, int be, int sid)
    {
        if (be == BACKEND_TTY_M)
            return 1;
        // a leader already gone (its VK_EXIT not handled yet) holds nothing
        if (LeaderLive(ttySid[t]) == 0)
            return TtyMayAccess(pid, t) | (t == 0 ? 1 : 0);
        if (sid != ttySid[t])
            return 0;
        if (FsShim.Query(M12.Abi.SyscallABI.VQ_PID, pid, 0) == sid)
            return 1;                                    // the leader itself
        if (FsShim.Query(M12.Abi.SyscallABI.VQ_PGID, pid, 0) == ttyFg[t])
            return 1;
        return 0;
    }

    /// <summary>VK_SPAWN: a spawned process gets its parent's terminal fds
    /// 0-2 (stdin/stdout/stderr - same numbers, same OFDs). Slave sides only:
    /// a master (Init's console master) is handed on explicitly or not at all. Nothing else is
    /// inherited (pipes and files only through SetPendingShare).</summary>
    public static void InheritStdioTty(int parent, int child)
    {
        int fd = 0;
        while (fd < 3)
        {
            int ofd = OfdOf(parent, fd);
            if (ofd >= 0 && OfdOf(child, fd) < 0 && OfdTable[ofd].ofdBackend == BACKEND_TTY_S)
            {
                FdSet(FdSlotIndex(child, fd), ofd);
                OfdTable[ofd].ofdRefcount = OfdTable[ofd].ofdRefcount + 1;
            }
            fd = fd + 1;
        }
    }

    // ---- SYS_TTY ----

    public static int TtyCtl(int fd, int op, int arg)
    {
        int ofd = CurOfd(fd);
        if (ofd < 0)
            return Capability.Fail(Capability.EBADF);
        int be = OfdTable[ofd].ofdBackend;
        if (be != BACKEND_TTY_S && be != BACKEND_TTY_M)
            return Capability.Fail(Capability.EINVAL);        // not a terminal
        int t = TtyIndexOf(ofd);
        if (t < 0)
            return Capability.Fail(Capability.EBADF);
        int pid = Process.GetCurrentId();
        if (op == M12.Abi.SyscallABI.TC_GETMODE)
            return ttyMode[t];
        if (op == M12.Abi.SyscallABI.TC_SETMODE)
        {
            int all = M12.Abi.SyscallABI.TTY_ICANON | M12.Abi.SyscallABI.TTY_ECHO | M12.Abi.SyscallABI.TTY_ISIG;
            if ((arg & ~all) != 0)
                return Capability.Fail(Capability.EINVAL);
            if (TtyMayControl(pid, t, be, FsShim.Query(M12.Abi.SyscallABI.VQ_SID, pid, 0)) == 0)
                return Capability.Fail(Capability.EPERM);     // not the controlling session's foreground
            if ((ttyMode[t] & M12.Abi.SyscallABI.TTY_ICANON) != 0 && (arg & M12.Abi.SyscallABI.TTY_ICANON) == 0)
            {
                // leaving canonical mode: the edit line becomes input as is -
                // all of it or nothing: without room for the whole line the
                // mode stays canonical and the line stays (EAGAIN: a reader
                // must drain the queue first). Never a silently cut line.
                if (InFree(t) < ttyLineLen[t])
                    return Capability.Fail(Capability.EAGAIN);
                int i = 0;
                while (i < ttyLineLen[t])
                {
                    InPush(t, TB(t, TB_LINE, i));
                    i = i + 1;
                }
                ttyLineLen[t] = 0;
                ttyCur[t] = 0;
                ttyEsc[t] = 0;
            }
            ttyMode[t] = arg;
            TtyKickOthers(t, pid);
            return 0;
        }
        if (op == M12.Abi.SyscallABI.TC_GRANT)
        {
            // the explicit path for a process that has no fd of this PTY
            // (e.g. one started with nothing inherited): only a master
            // holder grants, only for a PTY, only to a live process
            if (be != BACKEND_TTY_M || t == 0)
                return Capability.Fail(Capability.EPERM);
            int gs = -1;                                 // arg: a Pid; the grant is kept by slot
            if (arg > 0)
                gs = FsShim.Query(M12.Abi.SyscallABI.VQ_SLOT, arg, 0);
            if (gs <= 0 || gs >= Process.SLOT_LIMIT || FsShim.Query(M12.Abi.SyscallABI.VQ_SID, gs, 0) <= 0)
                return Capability.Fail(Capability.ESRCH);
            ttyGrant[gs] = ttyGrant[gs] | (1 << t);
            return 0;
        }
        if (op == M12.Abi.SyscallABI.TC_PTSNUM)
        {
            if (be != BACKEND_TTY_M)
                return Capability.Fail(Capability.EINVAL);
            return t;
        }
        if (op == M12.Abi.SyscallABI.TC_STAT)
        {
            if (arg == 0)
                return ttyInCount[t];
            if (arg == 1)
                return ttyOutCount[t];
            if (arg == 2)
                return ttySid[t];
            if (arg == 3)
                return ttyRefused[t];
            return Capability.Fail(Capability.EINVAL);
        }
        int sid = FsShim.Query(M12.Abi.SyscallABI.VQ_SID, pid, 0);
        if (op == M12.Abi.SyscallABI.TC_SETCTTY)
        {
            int me = FsShim.Query(M12.Abi.SyscallABI.VQ_PID, pid, 0);
            if (be != BACKEND_TTY_S || sid != me)
                return Capability.Fail(Capability.EPERM);     // session leaders only
            if (t != 0 && TtyMayAccess(pid, t) == 0)
                return Capability.Fail(Capability.EPERM);     // the same authority as opening the slave
            if (ttySid[t] != 0 && ttySid[t] != me && LeaderLive(ttySid[t]) != 0)
                return Capability.Fail(Capability.EPERM);     // another live session's
            ttySid[t] = me;
            ttyFg[t] = FsShim.Query(M12.Abi.SyscallABI.VQ_PGID, pid, 0);
            return 0;
        }
        if (op == M12.Abi.SyscallABI.TC_GETPGRP)
            return ttyFg[t];
        if (op == M12.Abi.SyscallABI.TC_SETPGRP)
        {
            if (ttySid[t] == 0 || sid != ttySid[t])
                return Capability.Fail(Capability.EPERM);     // not our controlling terminal
            if (TtyMayControl(pid, t, be, sid) == 0)
                return Capability.Fail(Capability.EPERM);     // a background job may not take the terminal
            if (arg <= 0 || FsShim.Query(M12.Abi.SyscallABI.VQ_INSESSION, arg, sid) != 1)
                return Capability.Fail(Capability.EPERM);
            ttyFg[t] = arg;
            TtyKickOthers(t, pid);
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    /// <summary>SYS_WRITECHAR redirected to a terminal fd: 1 taken, 0 full
    /// (the stub retries).</summary>
    private static int TtyPutChar(int ofd, int ch)
    {
        int t = TtyIndexOf(ofd);
        if (t < 0)
            return Capability.Fail(Capability.EBADF);
        int took;
        if (OfdTable[ofd].ofdBackend == BACKEND_TTY_M)
            took = TtyInput(t, ch & 255);
        else
        {
            if (Hungup(t) != 0)
                return Capability.Fail(Capability.EIO);
            took = TtyOut(t, ch & 255);
        }
        TtyKickOthers(t, Process.GetCurrentId());
        return took;
    }

    // FdInvariants: references per terminal side, recounted.
    private static int TtyRefsOk(int t, int s, int m)
    {
        if (ttyUsed[t] == 0)
            return 1;
        if (ttySRefs[t] != s || ttyMRefs[t] != m)
            return 0;
        return 1;
    }
}
