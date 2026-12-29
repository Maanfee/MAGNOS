namespace M12.User;

/// <summary>Console colours - same numbering as .NET's ConsoleColor and as the
/// VGA text palette fb.elf renders with.</summary>
public enum ConsoleColor
{
    Black = 0,
    DarkBlue = 1,
    DarkGreen = 2,
    DarkCyan = 3,
    DarkRed = 4,
    DarkMagenta = 5,
    DarkYellow = 6,
    Gray = 7,
    DarkGray = 8,
    Blue = 9,
    Green = 10,
    Cyan = 11,
    Red = 12,
    Magenta = 13,
    Yellow = 14,
    White = 15,
}

/// <summary>
/// The user-space console API (System.Console-like) for every M12 program.
/// Output goes to stdout like Sys.Write - so `>` / `|` redirection keeps
/// working - and, when stdout is the screen, through the kernel's console
/// stream to fb.elf (Drivers/Framebuffer.cs), which owns the VGA screen
/// (white on black). Colours, Clear and the cursor travel as ANSI escapes
/// in that stream; GetCursorPosition reads what fb.elf publishes
/// (after the program's own output has been rendered), CapsLock and
/// NumberLock what the keyboard driver (Drivers/Keyboard.cs) publishes. ReadLine reads the keys the Input Manager
/// delivers to this process's mailbox - the focused program (the shell, by
/// default) - with echo and Backspace.
///
/// Text is UTF-16 here and leaves as UTF-8 (M12.CoreLib's Utf8).
/// Write/WriteLine take bool, char, char[],
/// (char[], index, count), int, uint, long, ulong, string and composite
/// format strings with `long` arguments ({n}, {n:X8}, {n,5}, {n:D3}, ...;
/// no boxing, so no object/params object[]); float/double/decimal are not
/// supported by the compiler at all. GetCursorPosition returns through out
/// parameters (no tuples: no generics).
/// </summary>
public static class Console
{
    private const int BufSize = 128;
    // Each thread has its own staging buffer, so a call's text (up to BufSize)
    // is one system call and never mixes with another thread's. Its bytes are
    // the thread's static itself, not an array: a program that only prints maps
    // no GC heap (1 MB), and the buffer goes with its thread.
#pragma warning disable CS0649       // reached through a pointer only
    private struct Staging           // BufSize bytes
    {
        public long B0, B1, B2, B3, B4, B5, B6, B7, B8, B9, B10, B11, B12, B13, B14, B15;
    }
#pragma warning restore CS0649
    [System.ThreadStatic]
    private static Staging staging;  // output (NUL-terminated for Sys.Write)
    [System.ThreadStatic]
    private static int bl;
    private static int fgc;
    private static int bgc;
    private static int colorsSet;
    [System.ThreadStatic]
    private static int toErr;        // staging buffer goes to stderr (Console.Error)
    [System.ThreadStatic]
    private static int high;         // the first half of a surrogate pair, its second still to come
    private static nint sb;           // Sys.Recv sender out-buffer
    private static nint lineBuf;      // ReadLine's bytes
    private static ConsoleErrorWriter err;

    // ---- colours ----

    private static void EnsureColors()
    {
        if (colorsSet == 0)
        {
            fgc = (int)ConsoleColor.White;
            bgc = (int)ConsoleColor.Black;
            colorsSet = 1;
        }
    }

    public static ConsoleColor ForegroundColor
    {
        get { EnsureColors(); return (ConsoleColor)fgc; }
        set
        {
            EnsureColors();
            fgc = (int)value & 15;
            Esc();
            PutDec(38);
            Emit(59);
            PutDec(5);
            Emit(59);
            PutDec(fgc);
            Emit(109);                 // ESC[38;5;nm
            Flush();
        }
    }

    public static ConsoleColor BackgroundColor
    {
        get { EnsureColors(); return (ConsoleColor)bgc; }
        set
        {
            EnsureColors();
            bgc = (int)value & 15;
            Esc();
            PutDec(48);
            Emit(59);
            PutDec(5);
            Emit(59);
            PutDec(bgc);
            Emit(109);                 // ESC[48;5;nm
            Flush();
        }
    }

    /// <summary>White on black again.</summary>
    public static void ResetColor()
    {
        colorsSet = 0;
        EnsureColors();
        Esc();
        PutDec(0);
        Emit(109);                     // ESC[0m
        Flush();
    }

    // ---- screen / cursor ----

    public static void Clear()
    {
        Esc();
        Emit(50);
        Emit(74);                      // ESC[2J
        Esc();
        Emit(72);                      // ESC[H
        Flush();
    }

    public static void SetCursorPosition(int left, int top)
    {
        if (left < 0 || top < 0)
            return;                    // .NET: ArgumentOutOfRangeException
        Esc();
        PutDec(top + 1);
        Emit(59);
        PutDec(left + 1);
        Emit(72);                      // ESC[row;colH
        Flush();
    }

    public static void GetCursorPosition(out int left, out int top)
    {
        Sync();
        left = Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_CURSOR_X, 0);
        top = Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_CURSOR_Y, 0);
    }

    public static int CursorLeft
    {
        get { Sync(); return Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_CURSOR_X, 0); }
    }

    public static int CursorTop
    {
        get { Sync(); return Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_CURSOR_Y, 0); }
    }

    public static int WindowWidth
    {
        get { return Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_WIDTH, 0); }
    }

    public static int WindowHeight
    {
        get { return Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_HEIGHT, 0); }
    }

    public static bool CapsLock
    {
        get { return Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_CAPS, 0) != 0; }
    }

    public static bool NumberLock
    {
        get { return Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_NUM, 0) != 0; }
    }

    // Wait until fb.elf has rendered everything written so far, so the
    // cursor it publishes includes this program's own output.
    private static void Sync()
    {
        if (Sys.ConsoleOp(Sys.CON_OWNER, 0, 0) < 0)
            return;
        int target = Sys.ConsoleOp(Sys.CON_WRITTEN, 0, 0);
        // A deadline in time, not a number of yields: on 8 CPUs a yield
        // returns at once, and 10000 of them were over in milliseconds
        // while fb.elf was still seconds behind (`test all`: a lot of
        // output, mirrored to the serial port) - the cursor read was stale.
        long start = Sys.Uptime();
        int spins = 0;
        while (Sys.Uptime() - start < SyncMs)
        {
            int done = Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_RENDERED, 0);
            if (done - target >= 0)
                return;
            if (spins < 100)
                Sys.Yield();
            else
                Sys.Sleep(1);
            spins = spins + 1;
        }
    }

    private const int SyncMs = 5000;   // fb.elf never takes this long unless it is gone

    // ---- input ----

    /// <summary>One line from the keyboard (echoed, Backspace edits), without
    /// the newline. Keys reach the focused program - the shell by default.</summary>
    public static unsafe string ReadLine()
    {
        if (sb == 0)
            sb = Heap.Alloc(4);
        if (lineBuf == 0)
            lineBuf = Heap.Alloc(256);
        nint line = lineBuf;
        int len = 0;
        while (true)
        {
            int ch = Sys.Recv(sb);
            if (ch < 0 || ch > 255)
            {
                if (ch < 0)
                    Sys.Yield();
                continue;               // not a key (a tagged service message)
            }
            if (ch == 10 || ch == 13)
            {
                Sys.WriteChar(10);
                return M12.CoreLib.Utf8.Decode((byte*)line, len);
            }
            if (ch == 8 || ch == 127)
            {
                if (len > 0)
                {
                    len = len - 1;
                    Sys.WriteChar(8);
                    Sys.WriteChar(32);
                    Sys.WriteChar(8);
                }
                continue;
            }
            if (ch >= 32 && ch < 127 && len < 255)
            {
                PokeByte(line + len, ch);
                len = len + 1;
                Sys.WriteChar(ch);
            }
        }
    }

    // ---- stderr (Console.Error) ----

    /// <summary>Standard error, like .NET's Console.Error: Write/WriteLine to
    /// stderr (the screen too, unless redirected).</summary>
    public static ConsoleErrorWriter Error
    {
        get
        {
            if (err == null)
                err = new ConsoleErrorWriter();
            return err;
        }
    }

    internal static void ErrString(string value, int newline)
    {
        toErr = 1;
        PutStr(value);
        if (newline != 0)
            Emit(10);
        Flush();
        toErr = 0;
    }

    internal static void ErrNumber(long value, int newline)
    {
        toErr = 1;
        PutDec(value);
        if (newline != 0)
            Emit(10);
        Flush();
        toErr = 0;
    }

    internal static void ErrChar(int c)
    {
        toErr = 1;
        PutChar(c);
        Flush();
        toErr = 0;
    }

    // ---- Write ----

    public static void Write(string value)
    {
        if (high != 0)               // a Write(char) left half a pair
        {
            Orphan();
            Flush();
        }
        if (value != null)
            Sys.Write(value);
    }
    public static void Write(char value) { PutChar(value); Flush(); }
    public static void Write(bool value) { PutBool(value); Flush(); }
    public static void Write(int value) { PutDec(value); Flush(); }
    public static void Write(uint value) { PutUDec(value); Flush(); }
    public static void Write(long value) { PutDec(value); Flush(); }
    public static void Write(ulong value) { PutUDec(value); Flush(); }
    public static void Write(char[] buffer) { if (buffer != null) PutChars(buffer, 0, buffer.Length); Flush(); }
    public static void Write(char[] buffer, int index, int count) { PutChars(buffer, index, count); Flush(); }
    public static void Write(string format, long arg0) { PutFormat(format, arg0, 0, 0, 0, 1, null); Flush(); }
    public static void Write(string format, long arg0, long arg1) { PutFormat(format, arg0, arg1, 0, 0, 2, null); Flush(); }
    public static void Write(string format, long arg0, long arg1, long arg2) { PutFormat(format, arg0, arg1, arg2, 0, 3, null); Flush(); }
    public static void Write(string format, long arg0, long arg1, long arg2, long arg3) { PutFormat(format, arg0, arg1, arg2, arg3, 4, null); Flush(); }
    public static void Write(string format, params long[] args) { PutFormat(format, 0, 0, 0, 0, 0, args); Flush(); }

    // ---- WriteLine ----

    public static void WriteLine() { Emit(10); Flush(); }
    public static void WriteLine(string value) { PutStr(value); Emit(10); Flush(); }
    public static void WriteLine(char value) { PutChar(value); Emit(10); Flush(); }
    public static void WriteLine(bool value) { PutBool(value); Emit(10); Flush(); }
    public static void WriteLine(int value) { PutDec(value); Emit(10); Flush(); }
    public static void WriteLine(uint value) { PutUDec(value); Emit(10); Flush(); }
    public static void WriteLine(long value) { PutDec(value); Emit(10); Flush(); }
    public static void WriteLine(ulong value) { PutUDec(value); Emit(10); Flush(); }
    public static void WriteLine(char[] buffer) { if (buffer != null) PutChars(buffer, 0, buffer.Length); Emit(10); Flush(); }
    public static void WriteLine(char[] buffer, int index, int count) { PutChars(buffer, index, count); Emit(10); Flush(); }
    public static void WriteLine(string format, long arg0) { PutFormat(format, arg0, 0, 0, 0, 1, null); Emit(10); Flush(); }
    public static void WriteLine(string format, long arg0, long arg1) { PutFormat(format, arg0, arg1, 0, 0, 2, null); Emit(10); Flush(); }
    public static void WriteLine(string format, long arg0, long arg1, long arg2) { PutFormat(format, arg0, arg1, arg2, 0, 3, null); Emit(10); Flush(); }
    public static void WriteLine(string format, long arg0, long arg1, long arg2, long arg3) { PutFormat(format, arg0, arg1, arg2, arg3, 4, null); Emit(10); Flush(); }
    public static void WriteLine(string format, params long[] args) { PutFormat(format, 0, 0, 0, 0, 0, args); Emit(10); Flush(); }

    // ---- staging buffer ----

    // one byte (ASCII)
    private static unsafe void Emit(int c)
    {
        if (high != 0)
            Orphan();
        if (bl >= BufSize - 1)
            Flush();
        fixed (long* p = &staging.B0)
            ((byte*)p)[bl] = (byte)c;
        bl = bl + 1;
    }

    private static unsafe void Flush()
    {
        if (bl == 0)
            return;
        fixed (long* p = &staging.B0)
            Sys.WriteBytes((byte*)p, bl, toErr);
        bl = 0;
    }

    // one UTF-16 character: its UTF-8 bytes. The two halves of a surrogate pair
    // may come in two calls, as in .NET; a half alone is U+FFFD.
    private static void PutChar(int c)
    {
        if (high != 0 && c >= 0xDC00 && c <= 0xDFFF)
        {
            int v = 0x10000 + ((high - 0xD800) << 10) + (c - 0xDC00);
            high = 0;
            PutCode(v);
            return;
        }
        if (high != 0)
            Orphan();
        if (c >= 0xD800 && c <= 0xDBFF)
            high = c;
        else if (c >= 0xDC00 && c <= 0xDFFF)
            PutCode(0xFFFD);
        else
            PutCode(c);
    }

    // the first half of a pair that no second half followed
    private static void Orphan()
    {
        high = 0;
        PutCode(0xFFFD);
    }

    private static unsafe void PutCode(int v)
    {
        if (bl + 4 > BufSize - 1)
            Flush();
        fixed (long* p = &staging.B0)
            bl = bl + M12.CoreLib.Utf8.Put(v, (byte*)p + bl);
    }

    private static void Esc()
    {
        Emit(27);
        Emit(91);                      // ESC[
    }

    // ---- formatting (same rules as the kernel's Terminal) ----

    private static void PutChars(char[] buffer, int index, int count)
    {
        if (buffer == null)
            return;
        int len = buffer.Length;
        if (index < 0) index = 0;
        int end = index + count;
        if (end > len) end = len;
        int i = index;
        while (i < end)
        {
            PutChar(buffer[i]);
            i = i + 1;
        }
    }

    private static void PutBool(bool value)
    {
        if (value)
            PutStr("True");
        else
            PutStr("False");
    }

    private static unsafe void PutStr(string s)
    {
        if (s == null)
            return;
        if (high != 0)
            Orphan();
        int from = 0;
        while (from < s.Length)
        {
            fixed (long* p = &staging.B0)
                bl = bl + M12.CoreLib.Utf8.Encode(s, ref from, (byte*)p + bl, BufSize - 1 - bl);
            if (from < s.Length)
                Flush();
        }
    }

    private static void PutRep(int c, int n)
    {
        while (n > 0)
        {
            Emit(c);
            n = n - 1;
        }
    }

    private static int DecLen(ulong v)
    {
        int n = 1;
        while (v >= 10)
        {
            v = v / 10;
            n = n + 1;
        }
        return n;
    }

    private static void PutUDec(ulong v)
    {
        if (v >= 10)
            PutUDec(v / 10);
        Emit(48 + (int)(v % 10));
    }

    private static ulong Magnitude(long v)
    {
        if (v < 0)
            return (ulong)(0 - v);
        return (ulong)v;
    }

    private static void PutDec(long v)
    {
        if (v < 0)
            Emit(45);
        PutUDec(Magnitude(v));
    }

    private static int HexLen(ulong v)
    {
        int n = 1;
        while (n < 16 && (v >> (n * 4)) != 0)
            n = n + 1;
        return n;
    }

    private static void PutHex(ulong v, int digits, int upper)
    {
        int n = HexLen(v);
        PutRep(48, digits - n);
        int k = n - 1;
        while (k >= 0)
        {
            int d = (int)((v >> (k * 4)) & 15);
            if (d < 10)
                Emit(48 + d);
            else if (upper != 0)
                Emit(55 + d);
            else
                Emit(87 + d);
            k = k - 1;
        }
    }

    private static long FormatArg(int index, long a0, long a1, long a2, long a3, long[] args)
    {
        if (args != null)
            return args[index];
        if (index == 0) return a0;
        if (index == 1) return a1;
        if (index == 2) return a2;
        return a3;
    }

    private static void PutItem(long v, int spec, int width, int align, int alignLeft)
    {
        int len;
        if (spec == 88 || spec == 120)
        {
            len = HexLen((ulong)v);
            if (width > len) len = width;
        }
        else
        {
            len = DecLen(Magnitude(v));
            if (width > len) len = width;
            if (v < 0) len = len + 1;
        }
        if (alignLeft == 0)
            PutRep(32, align - len);
        if (spec == 88)
            PutHex((ulong)v, width, 1);
        else if (spec == 120)
            PutHex((ulong)v, width, 0);
        else
        {
            if (v < 0)
                Emit(45);
            PutRep(48, width - DecLen(Magnitude(v)));
            PutUDec(Magnitude(v));
        }
        if (alignLeft != 0)
            PutRep(32, align - len);
    }

    private static int IsDigit(int c)
    {
        if (c >= 48 && c <= 57)
            return 1;
        return 0;
    }

    private static void PutFormat(string format, long a0, long a1, long a2, long a3, int argc, long[] args)
    {
        if (format == null)
            return;
        if (args != null)
            argc = args.Length;
        int i = 0;
        int c = At(format, 0);
        while (i < format.Length)
        {
            if (c == 123)                                    // '{'
            {
                if (At(format, i + 1) == 123)
                {
                    Emit(123);
                    i = i + 2;
                    c = At(format, i);
                    continue;
                }
                i = i + 1;
                int index = 0;
                int haveIndex = 0;
                while (IsDigit(At(format, i)) != 0)
                {
                    index = index * 10 + (At(format, i) - 48);
                    haveIndex = 1;
                    i = i + 1;
                }
                int align = 0;
                int alignLeft = 0;
                if (At(format, i) == 44)                   // ','
                {
                    i = i + 1;
                    if (At(format, i) == 45)
                    {
                        alignLeft = 1;
                        i = i + 1;
                    }
                    while (IsDigit(At(format, i)) != 0)
                    {
                        align = align * 10 + (At(format, i) - 48);
                        i = i + 1;
                    }
                }
                int spec = 0;
                int width = 0;
                if (At(format, i) == 58)                   // ':'
                {
                    i = i + 1;
                    int s = At(format, i);
                    if (s != 125 && s != 0)
                    {
                        spec = s;
                        i = i + 1;
                    }
                    while (IsDigit(At(format, i)) != 0)
                    {
                        width = width * 10 + (At(format, i) - 48);
                        i = i + 1;
                    }
                }
                while (At(format, i) != 0 && At(format, i) != 125)
                    i = i + 1;
                if (At(format, i) == 125)
                    i = i + 1;
                if (haveIndex == 0 || index >= argc)
                    PutStr("{?}");                            // .NET: FormatException
                else
                    PutItem(FormatArg(index, a0, a1, a2, a3, args), spec, width, align, alignLeft);
                c = At(format, i);
                continue;
            }
            if (c == 125)                                    // '}'
            {
                if (At(format, i + 1) == 125)
                    i = i + 1;
                Emit(125);
                i = i + 1;
                c = At(format, i);
                continue;
            }
            PutChar(c);
            i = i + 1;
            c = At(format, i);
        }
    }

    // character i, 0 past the end
    private static int At(string s, int i)
    {
        if (i >= s.Length)
            return 0;
        return s[i];
    }

    // ---- bytes in this process's own memory ----

    private static int PeekByte(nint addr)
    {
        return (Sys.UserProbeRead(addr & -4) >> (int)((addr & 3) * 8)) & 255;
    }

    private static void PokeByte(nint addr, int v)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        int w = Sys.UserProbeRead(al);
        w = (w & ~(255 << sh)) | ((v & 255) << sh);
        Sys.UserProbeWrite(al, w);
    }
}

/// <summary>Console.Error: the same Write/WriteLine shape, to stderr.</summary>
public sealed class ConsoleErrorWriter
{
    public void Write(string value) { Console.ErrString(value, 0); }
    public void Write(char value) { Console.ErrChar(value); }
    public void Write(int value) { Console.ErrNumber(value, 0); }
    public void Write(long value) { Console.ErrNumber(value, 0); }
    public void WriteLine() { Console.ErrChar(10); }
    public void WriteLine(string value) { Console.ErrString(value, 1); }
    public void WriteLine(int value) { Console.ErrNumber(value, 1); }
    public void WriteLine(long value) { Console.ErrNumber(value, 1); }
}
