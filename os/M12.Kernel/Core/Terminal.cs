// Kernel terminal - the ONE place the kernel prints from.
//
// Layering:
//   kernel code  ->  Terminal (formatting, numbers, hex, colours, locking)
//                ->  backend: VGA (the text-mode device itself) until a
//                    user-space console driver exists, then the console
//                    stream (UserDriver) that fb.elf renders.
//
// Visibility: the kernel prints ONLY when DebugMode is true - there is no
// separate "debug output", every Write/WriteLine/WriteHex is a no-op with
// DebugMode off and the screen belongs entirely to user space (fb.elf,
// white on black). With DebugMode on, kernel text is yellow on blue
// (ForegroundColor / BackgroundColor, ResetColor() restores them).
//
// Backends: before fb.elf registers, Terminal draws on the VGA itself
// (early boot). Afterwards kernel text joins the console stream wrapped in a
// private escape - ESC [ fg ; bg k ... ESC [ k - so fb.elf renders it
// in the kernel's colours and then restores the user's own: one renderer,
// one cursor, no overlapping text. (CPU-exception panics in isr.asm still
// write VGA memory directly - they must work when nothing else does.)
//
// Every public method is atomic with respect to interrupts (cli for the
// whole call, then the previous IF restored). Public methods never call
// other public methods - only the unlocked private core below - so the
// save/restore pairs never nest.
//
// Console-style API, within what the M12 compiler supports:
//   Write/WriteLine(bool|char|char[]|char[],int,int|int|uint|long|ulong|string)
//   Write/WriteLine(format, a0[,a1[,a2[,a3]]]) and (format, params long[])
//   WriteLine(), Clear(), ResetColor(), SetCursorPosition(),
//   ForegroundColor, BackgroundColor
//   WriteHex(value[, digits])            == value.ToString("X"/"X2"/"X4"/"X8")
//   Write("0x{0:X8}", v)                 == $"0x{v:X8}"
// Format items: {n}, {n:X}, {n:Xk}, {n:x}, {n:xk}, {n:D}, {n:Dk}, {n,width},
// {n,-width}, {n,width:Xk}; "{{" and "}}" print a literal brace.
// Format arguments are `long` instead of `object` (the compiler has no
// boxing), so hex of a NEGATIVE int prints all 64 bits - pass (uint)x to get
// the 32-bit form. float/double/decimal overloads are absent because the
// compiler has no floating-point support at all (ILReader rejects every
// r4/r8 opcode); object overloads are absent for the same no-boxing reason.

namespace M12.Kernel;
using X64 = M12.Arch.Common.X64;

public unsafe static partial class Terminal
{
    public static bool DebugMode = false;

    // Kernel colours (VGA palette indices). colorsSet = 0 means "defaults":
    // static field initializers are avoided in kernel code.
    private static int fgColor;
    private static int bgColor;
    private static int colorsSet;
    private static int toStream;      // this call writes to the console stream (set by Lock)
    private static int forceVga;      // SelfTest: draw on the VGA even with a console attached

    #region - Colours -

    private static void EnsureColors()
    {
        if (colorsSet == 0)
        {
            fgColor = (int)SystemColor.Yellow;
            bgColor = (int)SystemColor.Blue;
            colorsSet = 1;
        }
    }

    /// <summary>Kernel text colour (default yellow).</summary>
    public static SystemColor ForegroundColor
    {
        get { EnsureColors(); return (SystemColor)fgColor; }
        set { EnsureColors(); fgColor = (int)value & 15; }
    }

    /// <summary>Kernel background colour (default blue).</summary>
    public static SystemColor BackgroundColor
    {
        get { EnsureColors(); return (SystemColor)bgColor; }
        set { EnsureColors(); bgColor = (int)value & 15; }
    }

    /// <summary>Back to the kernel defaults (yellow on blue).</summary>
    public static void ResetColor()
    {
        colorsSet = 0;
        EnsureColors();
    }

    #endregion

    #region - Locking / backend -

    private static int Lock()
    {
        int flags = X64.SaveFlagsAndCli();
        EnsureColors();
        toStream = 0;
        if (UserDriver.ConsoleActive() != 0 && forceVga == 0)
            toStream = 1;
        if (toStream != 0)
        {
            Raw(27);
            Raw('[');
            RawDec(fgColor);
            Raw(';');
            RawDec(bgColor);
            Raw('k');
        }
        else
            TextPage.SetColor((byte)fgColor, (byte)bgColor);
        return flags;
    }

    private static void Unlock(int flags)
    {
        if (toStream != 0)
        {
            Raw(27);
            Raw('[');
            Raw('k');
            UserDriver.KernelFlush();
        }
        X64.RestoreFlags(flags);
    }

    // One output byte to the current backend.
    private static void Out(int c)
    {
        if (toStream != 0)
            UserDriver.WriteKernelByte(c);
        else
            TextPage.PutChar(c);
    }

    private static void Raw(int c)
    {
        UserDriver.WriteKernelByte(c);
    }

    private static void RawDec(int v)
    {
        if (v >= 10)
            Raw(48 + v / 10);
        Raw(48 + v % 10);
    }

    #endregion

    #region - Unlocked core -

    // Text is UTF-16 in memory and UTF-8 on its way out (M12.CoreLib's
    // Utf8), as a program's.
    private static void PutString(string s)
    {
        if (s == null)
            return;
        byte* buf = stackalloc byte[64];
        int from = 0;
        while (from < s.Length)
        {
            int n = M12.CoreLib.Utf8.Encode(s, ref from, buf, 64);
            for (int i = 0; i < n; i++)
                Out(buf[i]);
        }
    }

    // one UTF-16 character (half a surrogate pair by itself: U+FFFD)
    private static void PutChar(int c)
    {
        if (c >= 0xD800 && c <= 0xDFFF)
            c = 0xFFFD;
        byte* buf = stackalloc byte[4];
        int n = M12.CoreLib.Utf8.Put(c, buf);
        for (int i = 0; i < n; i++)
            Out(buf[i]);
    }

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
            PutString("True");
        else
            PutString("False");
    }

    private static void PutSpaces(int n)
    {
        while (n > 0)
        {
            Out(32);
            n = n - 1;
        }
    }

    private static void PutZeros(int n)
    {
        while (n > 0)
        {
            Out(48);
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
        Out(48 + (int)(v % 10));
    }

    private static ulong Magnitude(long v)
    {
        if (v < 0)
            return (ulong)(0 - v);   // long.MinValue wraps to 2^63 - still correct as ulong
        return (ulong)v;
    }

    private static void PutDec(long v)
    {
        if (v < 0)
            Out(45);
        PutUDec(Magnitude(v));
    }

    private static int HexLen(ulong v)
    {
        int n = 1;
        while (n < 16 && (v >> (n * 4)) != 0)
            n = n + 1;
        return n;
    }

    /// <summary>At least `digits` hex digits (zero-padded), never truncated -
    /// the same rule as .NET's "X{digits}".</summary>
    private static void PutHex(ulong v, int digits, int upper)
    {
        int n = HexLen(v);
        PutZeros(digits - n);
        int k = n - 1;
        while (k >= 0)
        {
            int d = (int)((v >> (k * 4)) & 15);
            if (d < 10)
                Out(48 + d);
            else if (upper != 0)
                Out(55 + d);
            else
                Out(87 + d);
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

    /// <summary>One format item: spec 0 = general, 'X'/'x' = hex, 'D'/'d' =
    /// decimal; width = precision digits; align/alignLeft = ",width" padding.</summary>
    private static void PutItem(long v, int spec, int width, int align, int alignLeft)
    {
        int len;
        if (spec == 'X' || spec == 'x')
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
            PutSpaces(align - len);

        if (spec == 'X')
            PutHex((ulong)v, width, 1);
        else if (spec == 'x')
            PutHex((ulong)v, width, 0);
        else
        {
            if (v < 0)
                Out(45);
            PutZeros(width - DecLen(Magnitude(v)));
            PutUDec(Magnitude(v));
        }

        if (alignLeft != 0)
            PutSpaces(align - len);
    }

    private static void PutFormat(string format, long a0, long a1, long a2, long a3, int argc, long[] args)
    {
        if (args != null)
            argc = args.Length;
        if (format == null)
            return;
        int length = format.Length;
        fixed (char* f = format)        // f[length] is a NUL
        {
            int i = 0;
            while (i < length)
            {
                int c = f[i];
                if (c == '{')
                {
                    if (f[i + 1] == '{')
                    {
                        Out('{');
                        i = i + 2;
                        continue;
                    }
                    i = i + 1;
                    int index = 0;
                    int haveIndex = 0;
                    while (f[i] >= '0' && f[i] <= '9')
                    {
                        index = index * 10 + (f[i] - '0');
                        haveIndex = 1;
                        i = i + 1;
                    }
                    int align = 0;
                    int alignLeft = 0;
                    if (f[i] == ',')
                    {
                        i = i + 1;
                        if (f[i] == '-')
                        {
                            alignLeft = 1;
                            i = i + 1;
                        }
                        while (f[i] >= '0' && f[i] <= '9')
                        {
                            align = align * 10 + (f[i] - '0');
                            i = i + 1;
                        }
                    }
                    int spec = 0;
                    int width = 0;
                    if (f[i] == ':')
                    {
                        i = i + 1;
                        if (f[i] != '}' && f[i] != 0)
                        {
                            spec = f[i];
                            i = i + 1;
                        }
                        while (f[i] >= '0' && f[i] <= '9')
                        {
                            width = width * 10 + (f[i] - '0');
                            i = i + 1;
                        }
                    }
                    while (i < length && f[i] != '}')
                        i = i + 1;
                    if (f[i] == '}')
                        i = i + 1;

                    if (haveIndex == 0 || index >= argc)
                    {
                        PutString("{?}");   // .NET would throw FormatException
                        continue;
                    }
                    if (spec == 'd') spec = 'D';
                    PutItem(FormatArg(index, a0, a1, a2, a3, args), spec, width, align, alignLeft);
                    continue;
                }
                if (c == '}')
                {
                    if (f[i + 1] == '}')
                        i = i + 1;
                    Out('}');
                    i = i + 1;
                    continue;
                }
                PutChar(c);
                i = i + 1;
            }
        }
    }

    #endregion

    #region - Screen -

    public static void Clear()
    {
        if (!DebugMode) return;
        int lk = Lock();
        if (toStream != 0)
        {
            Out(27); Out('['); Out('2'); Out('J');
            Out(27); Out('['); Out('H');
        }
        else
            TextPage.Clear();
        Unlock(lk);
    }

    public static void SetCursorPosition(int left, int top)
    {
        if (!DebugMode) return;
        int lk = Lock();
        if (toStream != 0)
        {
            Out(27); Out('[');
            PutDec(top + 1);
            Out(';');
            PutDec(left + 1);
            Out('H');
        }
        else
            TextPage.SetCursorPosition(left, top);
        Unlock(lk);
    }

    #endregion

    #region - Write -

    public static void Write(string value) { if (!DebugMode) return; int lk = Lock(); PutString(value); Unlock(lk); }
    public static void Write(char value) { if (!DebugMode) return; int lk = Lock(); Out(value); Unlock(lk); }
    public static void Write(bool value) { if (!DebugMode) return; int lk = Lock(); PutBool(value); Unlock(lk); }
    public static void Write(int value) { if (!DebugMode) return; int lk = Lock(); PutDec(value); Unlock(lk); }
    public static void Write(uint value) { if (!DebugMode) return; int lk = Lock(); PutUDec(value); Unlock(lk); }
    public static void Write(long value) { if (!DebugMode) return; int lk = Lock(); PutDec(value); Unlock(lk); }
    public static void Write(ulong value) { if (!DebugMode) return; int lk = Lock(); PutUDec(value); Unlock(lk); }

    public static void Write(char[] buffer)
    {
        if (!DebugMode) return;
        int lk = Lock();
        if (buffer != null)
            PutChars(buffer, 0, buffer.Length);
        Unlock(lk);
    }

    public static void Write(char[] buffer, int index, int count)
    {
        if (!DebugMode) return;
        int lk = Lock();
        PutChars(buffer, index, count);
        Unlock(lk);
    }

    public static void Write(string format, long arg0) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, 0, 0, 0, 1, null); Unlock(lk); }
    public static void Write(string format, long arg0, long arg1) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, arg1, 0, 0, 2, null); Unlock(lk); }
    public static void Write(string format, long arg0, long arg1, long arg2) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, arg1, arg2, 0, 3, null); Unlock(lk); }
    public static void Write(string format, long arg0, long arg1, long arg2, long arg3) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, arg1, arg2, arg3, 4, null); Unlock(lk); }
    public static void Write(string format, params long[] args) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, 0, 0, 0, 0, 0, args); Unlock(lk); }

    #endregion

    #region - WriteLine -

    public static void WriteLine() { if (!DebugMode) return; int lk = Lock(); Out(10); Unlock(lk); }
    public static void WriteLine(string value) { if (!DebugMode) return; int lk = Lock(); PutString(value); Out(10); Unlock(lk); }
    public static void WriteLine(char value) { if (!DebugMode) return; int lk = Lock(); Out(value); Out(10); Unlock(lk); }
    public static void WriteLine(bool value) { if (!DebugMode) return; int lk = Lock(); PutBool(value); Out(10); Unlock(lk); }
    public static void WriteLine(int value) { if (!DebugMode) return; int lk = Lock(); PutDec(value); Out(10); Unlock(lk); }
    public static void WriteLine(uint value) { if (!DebugMode) return; int lk = Lock(); PutUDec(value); Out(10); Unlock(lk); }
    public static void WriteLine(long value) { if (!DebugMode) return; int lk = Lock(); PutDec(value); Out(10); Unlock(lk); }
    public static void WriteLine(ulong value) { if (!DebugMode) return; int lk = Lock(); PutUDec(value); Out(10); Unlock(lk); }

    public static void WriteLine(char[] buffer)
    {
        if (!DebugMode) return;
        int lk = Lock();
        if (buffer != null)
            PutChars(buffer, 0, buffer.Length);
        Out(10);
        Unlock(lk);
    }

    public static void WriteLine(char[] buffer, int index, int count)
    {
        if (!DebugMode) return;
        int lk = Lock();
        PutChars(buffer, index, count);
        Out(10);
        Unlock(lk);
    }

    public static void WriteLine(string format, long arg0) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, 0, 0, 0, 1, null); Out(10); Unlock(lk); }
    public static void WriteLine(string format, long arg0, long arg1) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, arg1, 0, 0, 2, null); Out(10); Unlock(lk); }
    public static void WriteLine(string format, long arg0, long arg1, long arg2) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, arg1, arg2, 0, 3, null); Out(10); Unlock(lk); }
    public static void WriteLine(string format, long arg0, long arg1, long arg2, long arg3) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, arg0, arg1, arg2, arg3, 4, null); Out(10); Unlock(lk); }
    public static void WriteLine(string format, params long[] args) { if (!DebugMode) return; int lk = Lock(); PutFormat(format, 0, 0, 0, 0, 0, args); Out(10); Unlock(lk); }

    #endregion

    #region - Hex (value.ToString("X") / "X2" / "X4" / "X8") -

    // int/uint use their 32-bit two's-complement form (like int.ToString("X")),
    // long/ulong the 64-bit one. digits = minimum digit count, zero-padded.
    public static void WriteHex(int value) { if (!DebugMode) return; int lk = Lock(); PutHex((uint)value, 1, 1); Unlock(lk); }
    public static void WriteHex(int value, int digits) { if (!DebugMode) return; int lk = Lock(); PutHex((uint)value, digits, 1); Unlock(lk); }
    public static void WriteHex(uint value) { if (!DebugMode) return; int lk = Lock(); PutHex(value, 1, 1); Unlock(lk); }
    public static void WriteHex(uint value, int digits) { if (!DebugMode) return; int lk = Lock(); PutHex(value, digits, 1); Unlock(lk); }
    public static void WriteHex(long value) { if (!DebugMode) return; int lk = Lock(); PutHex((ulong)value, 1, 1); Unlock(lk); }
    public static void WriteHex(long value, int digits) { if (!DebugMode) return; int lk = Lock(); PutHex((ulong)value, digits, 1); Unlock(lk); }
    public static void WriteHex(ulong value) { if (!DebugMode) return; int lk = Lock(); PutHex(value, 1, 1); Unlock(lk); }
    public static void WriteHex(ulong value, int digits) { if (!DebugMode) return; int lk = Lock(); PutHex(value, digits, 1); Unlock(lk); }

    #endregion
}
