namespace M12.User;

/// <summary>
/// test console - the user-space console end to end: Console API (this
/// process) -> kernel console stream -> fb.elf -> the text page. Every
/// case writes through Console and then reads the rendered cells back from
/// the text page (SYS_CONSOLE CON_PEEK - this test is an ordinary,
/// unprivileged program: it cannot map device memory itself, only
/// fb.elf can): characters, colour attribute and the cursor
/// fb.elf publishes, plus the lock keys keyboard.elf publishes.
/// Prints one mark per case (. ok / X failed) and P/F.
/// </summary>
public static class ConsoleTest
{
    private static int fails;
    private static int cases;
    private static int startCol;
    private static int startRow;

    public static void Run()
    {
        // an unprivileged program must NOT be able to map the console's text page
        int mapFails = 0;
        if (Sys.ConsoleTextPage() >= 0 || Sys.Errno() != 1)
            mapFails = 1;
        Console.ResetColor();
        Console.WriteLine("console test (user space: Console -> fb.elf -> the text page):");
        RunCases();
        fails = fails + mapFails;
        cases = cases + 1;
        if (fails == 0)
        {
            TestVerdict.Pass("console ({0} cases: text, numbers, formats, colours, cursor, lock keys - checked in the text page)", cases);
        }
        else
            TestVerdict.Fail("console: {0} of {1} cases failed", fails, cases);
    }

    private static void RunCases()
    {
        fails = 0;
        cases = 0;
        Mark();
        Console.Write("abc"); Expect("abc", 0x0F);
        Mark(); 
        Console.Write(12345); Expect("12345", 0x0F);
        Mark();
        Console.Write(-42L); Expect("-42", 0x0F);
        Mark();
        Console.Write(4294967295u); Expect("4294967295", 0x0F);
        Mark(); 
        Console.Write(true); Console.Write(false); Expect("TrueFalse", 0x0F);
        Mark();
        Console.Write('Z'); Expect("Z", 0x0F);
        char[] chars = new char[3];
        chars[0] = 'x';
        chars[1] = 'y';
        chars[2] = 'z';
        Mark(); 
        Console.Write(chars); Console.Write(chars, 1, 2);
        Expect("xyzyz", 0x0F);
        Mark();
        Console.Write("0x{0:X8}", 48879); 
        Expect("0x0000BEEF", 0x0F);
        Mark();
        Console.Write("[{0,4}|{1,-3}|{2:D3}]", 42, 7, 5); 
        Expect("[  42|7  |005]", 0x0F);

        // ForegroundColor / BackgroundColor / ResetColor
        Mark();
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.BackgroundColor = ConsoleColor.Blue;
        Console.Write("YB");
        Expect("YB", 0x9E);           // Yellow 14 on Blue 9 (bright, like .NET: DarkBlue = 1)
        Mark();
        Console.ResetColor();
        Console.Write("wb");
        Expect("wb", 0x0F);
        Mark();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write("g");
        Console.ResetColor();
        Expect("g", 0x0A);
        if (Console.ForegroundColor != ConsoleColor.White || Console.BackgroundColor != ConsoleColor.Black)
            Fail();

        // SetCursorPosition / GetCursorPosition
        int l;
        int t;
        Console.GetCursorPosition(out l, out t);
        Console.SetCursorPosition(70, t);
        Console.Write('@');
        int l2;
        int t2;
        Console.GetCursorPosition(out l2, out t2);
        cases = cases + 1;
        if (l2 != 71 || t2 != t || (Cell(70, t) & 255) != '@')
            Fail();
        else
            Console.Write('.');
        Console.SetCursorPosition(l, t);
        cases = cases + 1;
        if (Console.CursorLeft != l || Console.CursorTop != t)
            Fail();
        else
            Console.Write('.');

        // lock keys: keyboard.elf boots with Num Lock on, Caps Lock off
        cases = cases + 1;
        if (Console.NumberLock && !Console.CapsLock)
            Console.Write('.');
        else
            Fail();

        Console.WriteLine();
    }

    // Remember where the next case's text starts (after a separator).
    private static void Mark()
    {
        int l;
        int t;
        Console.GetCursorPosition(out l, out t);
        if (l > 50)
            Console.WriteLine();     // a case never wraps or scrolls mid-check
        Console.Write(' ');
        Console.GetCursorPosition(out startCol, out startRow);
    }

    private static void Expect(string text, int attr)
    {
        cases = cases + 1;
        int bad = 0;
        // GetCursorPosition first: it waits until fb.elf has rendered
        // everything written so far - only then are the cells final.
        int l;
        int t;
        Console.GetCursorPosition(out l, out t);
        int col = startCol;
        int row = startRow;
        foreach (char c in text)
        {
            int cell = Cell(col, row);
            if ((cell & 255) != c || ((cell >> 8) & 255) != attr)
                bad = 1;
            col = col + 1;
            if (col >= Console.WindowWidth)
            {
                col = 0;
                row = row + 1;
            }
        }
        if (l != col || t != row)
            bad = 1;
        if (bad != 0)
        {
            Fail();
            // what the screen held instead (each cell attribute:char, hex)
            Console.WriteLine();
            Console.Write("console: case at {0},{1}: cursor {2},{3}, expected {4},{5}; cells", startCol, startRow, l, t, col, row);
            int k = -1;
            while (k < text.Length + 1)
            {
                Console.Write(" {0:X4}", Cell(startCol + k, startRow) & 0xFFFF);
                k = k + 1;
            }
            Console.Write(" (attr {0:X2})", attr);
            Console.WriteLine();
        }
    }

    private static void Fail()
    {
        fails = fails + 1;
        Console.Write('X');       // X
    }

    private static int Cell(int col, int row)
    {
        return Sys.ConsoleOp(Sys.CON_PEEK, row * Console.WindowWidth + col, 0);
    }

    private static int PeekByte(nint addr)
    {
        return (Sys.UserProbeRead(addr & -4) >> (int)((addr & 3) * 8)) & 255;
    }
}
