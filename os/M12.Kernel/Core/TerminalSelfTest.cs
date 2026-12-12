// Terminal self-test (SYS_TERM_TEST, user command "test terminal").
//
// Prints one case per Terminal API form on screen (kernel colours: yellow on
// blue) and checks each by reading the VGA cells back: exact characters, the
// colour attribute (fore- and background) and that the cursor ended right
// after the text. The test draws on the VGA itself (forceVga) with DebugMode
// forced on, whatever the current settings, and restores both afterwards. A failing case is followed
// by a red " FAIL". Returns the number of failing cases (0 = pass).
// Clear() is the one API not exercised - it would wipe the screen.
namespace M12.Kernel;

public unsafe static partial class Terminal
{
    private static int markCol;
    private static int markRow;
    private static int expectColor;
    private static int expectBg;

    /// <summary>Prints a short label, then remembers where the case's own output starts.</summary>
    private static void Label(string label)
    {
        int lk = Lock();
        if (TextPage.CursorLeft() > 50)
            TextPage.NewLine();   // keep every case on one row - no wrap, no scroll mid-case
        PutString(label);
        markCol = TextPage.CursorLeft();
        markRow = TextPage.CursorTop();
        Unlock(lk);
    }

    private static int Expect(string expected)
    {
        int bad = 0;
        int col = markCol;
        int row = markRow;
        fixed (char* pe = expected)
        {
            byte* e = (byte*)pe;
            int i = 0;
            while (e[i] != 0)
            {
                int cell = TextPage.ReadCell(col, row);
                if ((cell & 255) != e[i])
                    bad = 1;
                if (((cell >> 8) & 15) != expectColor || ((cell >> 12) & 15) != expectBg)
                    bad = 1;
                col = col + 1;
                i = i + 1;
            }
        }
        if (TextPage.CursorLeft() != col || TextPage.CursorTop() != row)
            bad = 1;

        int lk = Lock();
        if (bad != 0)
        {
            TextPage.SetForeground((int)SystemColor.LightRed);
            PutString(" FAIL");
        }
        TextPage.PutChar(32);
        TextPage.PutChar(32);
        Unlock(lk);
        return bad;
    }

    public static int SelfTest()
    {
        int savedMode = 0;
        if (DebugMode)
            savedMode = 1;
        int savedFg = (int)ForegroundColor;
        int savedBg = (int)BackgroundColor;
        DebugMode = true;
        forceVga = 1;
        // start where fb.elf's cursor is, not over what it rendered
        if (UserDriver.ConsoleActive() != 0)
            TextPage.SetCursorPosition(UserDriver.Info(UserDriver.INFO_CURSOR_X), UserDriver.Info(UserDriver.INFO_CURSOR_Y));
        int fails = RunSelfTest();
        forceVga = 0;
        if (savedMode != 0)
            DebugMode = true;
        else
            DebugMode = false;
        ForegroundColor = (SystemColor)savedFg;
        BackgroundColor = (SystemColor)savedBg;
        // fb.elf continues below what was drawn here, not over it
        if (UserDriver.ConsoleActive() != 0)
        {
            int flags = X64.SaveFlagsAndCli();
            Raw(27);
            Raw('[');
            RawDec(TextPage.CursorTop() + 1);
            Raw(';');
            Raw('1');
            Raw('H');
            UserDriver.KernelFlush();
            X64.RestoreFlags(flags);
        }
        return fails;
    }

    private static int RunSelfTest()
    {
        int fails = 0;
        ResetColor();
        expectColor = (int)SystemColor.Yellow;
        expectBg = (int)SystemColor.Blue;
        WriteLine();
        WriteLine("Terminal self-test (kernel output, yellow on blue):");

        // Write(int/uint/long/ulong/bool/char/string)
        Label("int:"); Write(12345); fails = fails + Expect("12345");
        Label("neg:"); Write(-42); fails = fails + Expect("-42");
        Label("uint:"); Write(uint.MaxValue); fails = fails + Expect("4294967295");
        Label("lmin:"); Write(long.MinValue); fails = fails + Expect("-9223372036854775808");
        Label("ulmax:"); Write(ulong.MaxValue); fails = fails + Expect("18446744073709551615");
        Label("bool:"); Write(true); Write(false); fails = fails + Expect("TrueFalse");
        Label("char:"); Write('Z'); fails = fails + Expect("Z");
        Label("str:"); Write("abc"); fails = fails + Expect("abc");

        // char[] and char[],index,count
        char[] chars = new char[3];
        chars[0] = 'x';
        chars[1] = 'y';
        chars[2] = 'z';
        Label("ch[]:"); Write(chars); fails = fails + Expect("xyz");
        Label("ch[1,2]:"); Write(chars, 1, 2); fails = fails + Expect("yz");

        // ToString("X") / "X2" / "X4" / "X8" equivalents
        Label("X:"); WriteHex(255); fails = fails + Expect("FF");
        Label("X4:"); WriteHex(255, 4); fails = fails + Expect("00FF");
        Label("X2:"); WriteHex(0x1234, 2); fails = fails + Expect("1234");
        Label("X8:"); WriteHex(48879, 8); fails = fails + Expect("0000BEEF");
        Label("i-1:"); WriteHex(-1); fails = fails + Expect("FFFFFFFF");
        Label("l-1:"); WriteHex(-1L); fails = fails + Expect("FFFFFFFFFFFFFFFF");
        Label("0:"); WriteHex(0); fails = fails + Expect("0");

        // $"0x{v:X8}" and "{0:X}" / "{0:X2}" format strings
        Label("0x:"); Write("0x{0:X8}", 48879); fails = fails + Expect("0x0000BEEF");
        Label("{X}:"); Write("{0:X}", 3054); fails = fails + Expect("BEE");
        Label("{X2}:"); Write("{0:X2}", 10); fails = fails + Expect("0A");
        Label("{x2}:"); Write("{0:x2}", 171); fails = fails + Expect("ab");
        Label("{D5}:"); Write("{0:D5}", -42); fails = fails + Expect("-00042");
        Label("align:"); Write("[{0,5}|{1,-3}]", 42, 7); fails = fails + Expect("[   42|7  ]");
        Label("esc:"); Write("{{{0}}}", 5); fails = fails + Expect("{5}");
        Label("ord:"); Write("{2:X2}{1:X2}{0:X2}", 1, 2, 3); fails = fails + Expect("030201");
        Label("4arg:"); Write("{0}{1}{2}{3}", 1, 2, 3, 4); fails = fails + Expect("1234");
        // params long[]: filled element by element - an all-constant array
        // initializer (Write(f, 9, 8, 7, 6, 5)) compiles to ldtoken +
        // RuntimeHelpers.InitializeArray, which M12 does not support.
        long[] five = new long[5];
        five[0] = 9;
        five[1] = 8;
        five[2] = 7;
        five[3] = 6;
        five[4] = 5;
        Label("params:"); Write("{4}{0}", five); fails = fails + Expect("59");
        Label("noarg:"); Write("{3}", 1); fails = fails + Expect("{?}");

        // DebugMode off: the kernel prints nothing at all
        Label("silent:");
        DebugMode = false;
        Write("hidden");
        WriteLine("hidden");
        Write('A');
        WriteHex(255, 4);
        DebugMode = true;
        fails = fails + Expect("");

        // ForegroundColor / BackgroundColor / ResetColor
        expectColor = (int)SystemColor.LightCyan;
        expectBg = (int)SystemColor.Red;
        ForegroundColor = SystemColor.LightCyan;
        BackgroundColor = SystemColor.Red;
        Label("color:"); Write("cyan"); fails = fails + Expect("cyan");
        ResetColor();
        expectColor = (int)SystemColor.Yellow;
        expectBg = (int)SystemColor.Blue;
        Label("reset:"); Write("yellow"); fails = fails + Expect("yellow");

        // SetCursorPosition: jump to column 70 on this row, then back
        int row = TextPage.CursorTop();
        int col = TextPage.CursorLeft();
        SetCursorPosition(70, row);
        Write('@');
        if ((TextPage.ReadCell(70, row) & 255) != '@' || TextPage.CursorLeft() != 71 || TextPage.CursorTop() != row)
            fails = fails + 1;
        SetCursorPosition(col, row);
        if (TextPage.CursorLeft() != col || TextPage.CursorTop() != row)
            fails = fails + 1;
        Label("cursor@70"); fails = fails + Expect("");

        WriteLine();
        WriteLine("Terminal self-test: {0} failing case(s)", fails);
        return fails;
    }
}
