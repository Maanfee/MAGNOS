using M12.CoreLib;

namespace M12.User;

/// <summary>
/// fb.elf (DRV/FB.ELF) - the screen driver, in user space (microkernel).
/// The kernel keeps no text-rendering code; it only maps the console's text
/// page and the graphics framebuffer into this process and hands it the
/// console stream (kernel: Core/UserDriver.cs). The keyboard is a
/// separate driver: keyboard.elf (Drivers/Keyboard.cs).
///
/// Everything programs print (stdout that is not redirected) and, with
/// DebugMode on, the kernel's own text reaches this process through the
/// kernel's console stream (this process registers as the console owner);
/// it is rendered into the mapped text page and the framebuffer, white on black. The
/// stream understands the ANSI escapes the Console class emits
/// (Runtime/Console.cs):
///   ESC[...m  colours: 0 reset, 30-37/90-97 and 40-47/100-107,
///             38;5;n / 48;5;n = VGA colour n (= ConsoleColor), 39/49 default
///   ESC[2J clear  ESC[J / ESC[0J to end  ESC[K erase to end of line
///   ESC[r;cH cursor (1-based)  ESC[nA/B/C/D moves  ESC[s / ESC[u save/restore
///   ESC[fg;bgk ... ESC[k  kernel text (Terminal) in the kernel's colours,
///             then the program's own colours again.
/// After every batch it publishes the cursor and how many stream bytes it
/// has rendered (SYS_CONSOLE info), which is what Console.GetCursorPosition
/// reads (Caps/Num Lock are published by keyboard.elf).
///
/// Init protocol: announces 0x430000FF ('C') to Init once the screen is up;
/// needs nothing back.
/// The screen is a graphics framebuffer (the UEFI GOP's;
/// CON_FB says so): there is no VGA hardware (no text mode,
/// UEFI only).
/// The cells are kept as text mode kept them -
/// in the text page the kernel maps for SYS_CONSOLE CON_TEXT_PAGE (the boot's
/// text, CON_PEEK) - and every cell that changes is drawn into the
/// framebuffer with ConsoleFont (8x16, CP437): the kernel's grid (CONINFO_WIDTH
/// x HEIGHT; as many cells as the screen holds - 1280x800:
/// 160x50 at scale 1) at the largest
/// whole scale that fits, centred, the rest black. The cursor is
/// the cell's two bottom rows (scanlines 14-15, as the text-mode cursor) in
/// its colour; its position is kept in the text page's tail
/// (CON_TEXT_CURSOR). Colours: the 16-colour VGA palette as RGB (colour 9 the
/// logo's blue). No graphics framebuffer (none, EGA text, indexed colour):
/// the cells are kept and nothing is drawn - the console is on COM1 only.
/// </summary>
public static unsafe class Framebuffer
{
    // the grid: the kernel's (TextPage.GridFor - from the framebuffer),
    // read once at start (CON_INFO)
    private static int W;
    private static int H;
    private const int DefaultFg = 15;   // white
    private const int DefaultBg = 0;    // black
    private const int BatchSize = 512;

    private static nint page;           // user address of the mapped text page (CON_TEXT_PAGE; the high window: whole)
    private static nint obuf;           // stream batch buffer
    private static int col;
    private static int row;
    private static int fg;
    private static int bg;
    private static int userFg;         // program colours saved while kernel text renders
    private static int userBg;
    private static int inKernel;
    private static int savedCol;
    private static int savedRow;
    private static int rendered;       // stream bytes rendered (wraps)

    // escape parser
    private static int escState;       // 0 text, 1 after ESC, 2 inside CSI
    private static int pc;             // parameter count
    private static int p0, p1, p2, p3, p4, p5;
    private static int curParam;
    private static int haveDigit;

    public static void Main()
    {
        W = Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_WIDTH, 0);
        H = Sys.ConsoleOp(Sys.CON_INFO_GET, Sys.CONINFO_HEIGHT, 0);
        if (W < M12.Abi.SyscallABI.CON_TEXT_MIN_COLS || H < M12.Abi.SyscallABI.CON_TEXT_MIN_ROWS
            || (W & 1) != 0 || W * H > M12.Abi.SyscallABI.CON_TEXT_MAX_CELLS)
            Sys.Exit();                    // not a grid the text page holds
        Words = W * H / 2;
        dirtyLo = Words;
        obuf = Heap.Alloc(BatchSize + 4);
        shadow = Heap.Alloc(Words * 4);
        shown = Heap.Alloc(Words * 4);
        // Init grants CAP_SYS_RAWIO right after Exec - this process may run
        // before that lands, so the privileged setup retries for a while.
        page = -1;
        int tries = 0;
        while (page < 0 && tries < 2000)
        {
            page = Sys.ConsoleTextPage();
            if (page < 0)
                Sys.Yield();
            tries = tries + 1;
        }
        if (page < 0 || obuf == 0 || shadow == 0 || shown == 0 || GfxInit() < 0)
        {
            // Without the screen there is nobody to tell: exit, Init reports it.
            Sys.Exit();
        }
        InitShadow();
        fg = DefaultFg;
        bg = DefaultBg;
        ReadCursor();                  // continue below whatever boot printed
        if (gfx != 0)
        {
            GfxClear();
            int c = 0;
            while (c < W * H)
            {
                DrawCell(c);
                c = c + 1;
            }
        }
        MoveCursor();
        Publish();
        Sys.ConsoleOp(Sys.CON_REGISTER, 0, 0);

        // Init: our announce (no IPC port to offer: output arrives through
        // the kernel's console stream).
        Announce(0x430000FF);

        while (true)
        {
            int ev = Sys.NotifyWait();
            if ((ev & Sys.NOTIFY_CONSOLE) != 0)
                Drain();
        }
    }

    // ---- stream ----

    private static void Drain()
    {
        int n = Sys.ConsoleOp(Sys.CON_READ, obuf, BatchSize);
        int batches = 0;
        while (n > 0)
        {
            int i = 0;
            while (i < n)
            {
                Feed(PeekByte(obuf + i));
                i = i + 1;
            }
            rendered = rendered + n;
            // a long stream: the screen follows every 8 batches (4 KB)
            batches = batches + 1;
            if ((batches & 7) == 0)
            {
                Flush();
                Publish();
            }
            n = Sys.ConsoleOp(Sys.CON_READ, obuf, BatchSize);
        }
        Flush();
        MoveCursor();
        Publish();
    }

    private static void Publish()
    {
        Sys.ConsoleOp(Sys.CON_INFO_SET, Sys.CONINFO_CURSOR_X, col);
        Sys.ConsoleOp(Sys.CON_INFO_SET, Sys.CONINFO_CURSOR_Y, row);
        Sys.ConsoleOp(Sys.CON_INFO_SET, Sys.CONINFO_RENDERED, rendered);
    }

    private static void Feed(int b)
    {
        if (escState == 1)
        {
            if (b == 91)                 // '['
            {
                escState = 2;
                pc = 0;
                curParam = 0;
                haveDigit = 0;
            }
            else
                escState = 0;            // unsupported ESC x: dropped
            return;
        }
        if (escState == 2)
        {
            if (b >= 48 && b <= 57)
            {
                curParam = curParam * 10 + (b - 48);
                haveDigit = 1;
                return;
            }
            if (b == 59)                 // ';'
            {
                PushParam();
                return;
            }
            if (b == 63)                 // '?' (private marker): ignored
                return;
            if (haveDigit != 0 || pc > 0)
                PushParam();
            escState = 0;
            Csi(b);
            return;
        }
        if (b == 27)
        {
            escState = 1;
            return;
        }
        Text(b);
    }

    private static void PushParam()
    {
        if (pc == 0) p0 = curParam;
        else if (pc == 1) p1 = curParam;
        else if (pc == 2) p2 = curParam;
        else if (pc == 3) p3 = curParam;
        else if (pc == 4) p4 = curParam;
        else if (pc == 5) p5 = curParam;
        if (pc < 6)
            pc = pc + 1;
        curParam = 0;
        haveDigit = 0;
    }

    private static int Param(int i, int dflt)
    {
        if (i >= pc)
            return dflt;
        int v = p5;
        if (i == 0) v = p0;
        else if (i == 1) v = p1;
        else if (i == 2) v = p2;
        else if (i == 3) v = p3;
        else if (i == 4) v = p4;
        return v;
    }

    private static void Csi(int final)
    {
        if (final == 109)                                      // 'm'
            Sgr();
        else if (final == 72 || final == 102)                  // 'H' 'f'
        {
            row = Clamp(Param(0, 1) - 1, H - 1);
            col = Clamp(Param(1, 1) - 1, W - 1);
        }
        else if (final == 74)                                  // 'J'
        {
            int mode = Param(0, 0);
            if (mode == 2)
                ClearRange(0, W * H);
            else if (mode == 1)
                ClearRange(0, row * W + col + 1);
            else
                ClearRange(row * W + col, W * H);
        }
        else if (final == 75)                                  // 'K'
            ClearRange(row * W + col, row * W + W);
        else if (final == 65)                                  // 'A'
            row = Clamp(row - Param(0, 1), H - 1);
        else if (final == 66)                                  // 'B'
            row = Clamp(row + Param(0, 1), H - 1);
        else if (final == 67)                                  // 'C'
            col = Clamp(col + Param(0, 1), W - 1);
        else if (final == 68)                                  // 'D'
            col = Clamp(col - Param(0, 1), W - 1);
        else if (final == 115)                                 // 's'
        {
            savedCol = col;
            savedRow = row;
        }
        else if (final == 117)                                 // 'u'
        {
            col = savedCol;
            row = savedRow;
        }
        else if (final == 107)                                 // 'k': kernel text
        {
            if (pc >= 2)
            {
                if (inKernel == 0)
                {
                    userFg = fg;
                    userBg = bg;
                }
                inKernel = 1;
                fg = p0 & 15;
                bg = p1 & 15;
            }
            else if (inKernel != 0)
            {
                fg = userFg;
                bg = userBg;
                inKernel = 0;
            }
        }
    }

    private static void Sgr()
    {
        if (pc == 0)
        {
            fg = DefaultFg;
            bg = DefaultBg;
            return;
        }
        int i = 0;
        while (i < pc)
        {
            int v = Param(i, 0);
            if (v == 0)
            {
                fg = DefaultFg;
                bg = DefaultBg;
            }
            else if (v == 1)
                fg = fg | 8;
            else if (v >= 30 && v <= 37)
                fg = AnsiToVga(v - 30);
            else if (v >= 90 && v <= 97)
                fg = AnsiToVga(v - 90) | 8;
            else if (v >= 40 && v <= 47)
                bg = AnsiToVga(v - 40);
            else if (v >= 100 && v <= 107)
                bg = AnsiToVga(v - 100) | 8;
            else if (v == 39)
                fg = DefaultFg;
            else if (v == 49)
                bg = DefaultBg;
            else if ((v == 38 || v == 48) && Param(i + 1, 0) == 5)
            {
                int c = Param(i + 2, 0) & 15;     // VGA palette index = ConsoleColor
                if (v == 38)
                    fg = c;
                else
                    bg = c;
                i = i + 2;
            }
            i = i + 1;
        }
    }

    // ANSI colour order (black red green yellow blue magenta cyan white) -> VGA palette
    private static int AnsiToVga(int a)
    {
        if (a == 1) return 4;
        if (a == 3) return 6;
        if (a == 4) return 1;
        if (a == 6) return 3;
        return a;                  // 0 black, 2 green, 5 magenta, 7 gray
    }

    private static int Clamp(int v, int max)
    {
        if (v < 0) return 0;
        if (v > max) return max;
        return v;
    }

    private static void Text(int b)
    {
        if (b == 10)
        {
            col = 0;
            NextRow();
            return;
        }
        if (b == 13)
        {
            col = 0;
            return;
        }
        if (b == 8)
        {
            if (col > 0)
                col = col - 1;
            else if (row > 0)
            {
                row = row - 1;
                col = W - 1;
            }
            return;
        }
        if (b == 9)
        {
            int next = (col + 8) & -8;
            while (col < next && col < W)
                PutGlyph(32);
            return;
        }
        if (b < 32)
            return;
        PutGlyph(b);
    }

    private static void PutGlyph(int b)
    {
        PutCell(row * W + col, b, (bg << 4) | fg);
        col = col + 1;
        if (col >= W)
        {
            col = 0;
            NextRow();
        }
    }

    private static void NextRow()
    {
        row = row + 1;
        if (row >= H)
        {
            ScrollUp();
            row = H - 1;
        }
    }

    // ---- the screen: a copy in RAM, the text page written from it ----
    // (Written when the screen was VGA text memory: that was not RAM under
    // QEMU - every access an exit to the emulator, a scroll ~2000 exits, 13 ms
    // a line in `test spawnbench`. The text page is RAM - no
    // text mode - and the shadow still saves the framebuffer drawing: only the
    // cells that changed are drawn.) Everything is drawn in shadow; Flush
    // writes to the text page only the dwords that differ from shown (what the
    // page holds), and the page is read once, at the start.

    private static int Words;                 // W * H / 2: two cells per dword (W even)
    private static nint shadow;                // the screen as it should be
    private static nint shown;                 // the screen as the text page has it
    private static int dirtyLo;               // dwords [dirtyLo, dirtyHi) may differ (Words: none)
    private static int dirtyHi;

    private static void InitShadow()
    {
        int i = 0;
        while (i < Words)
        {
            int v = Sys.UserProbeRead(page + i * 4);
            Sys.UserProbeWrite(shadow + i * 4, v);
            Sys.UserProbeWrite(shown + i * 4, v);
            i = i + 1;
        }
    }

    private static void Dirty(int lo, int hi)
    {
        if (lo < dirtyLo)
            dirtyLo = lo;
        if (hi > dirtyHi)
            dirtyHi = hi;
    }

    // Graphics: what drawing the screen costs (step 2 - the
    // framebuffer write-combining, X64/Pat.cs): every flush that drew at
    // least BigFlush cells is timed (SYS_UPTIME, ms) and counted; published
    // in the text page's tail after the cursor (CON_GFX_STATS_AT: magic,
    // big flushes, their cells, their ms) for `test fb` (SYS_CONSOLE
    // CON_GFX_STATS).
    private const int BigFlush = 1000;
    private static int bigFlushes;
    private static int bigCells;
    private static int bigMs;

    private static void Flush()
    {
        long t0 = 0;
        int drawn = 0;
        if (gfx != 0)
            t0 = Sys.Uptime();
        int i = dirtyLo;
        while (i < dirtyHi)
        {
            int v = Sys.UserProbeRead(shadow + i * 4);
            int was = Sys.UserProbeRead(shown + i * 4);
            if (v != was)
            {
                Sys.UserProbeWrite(page + i * 4, v);
                Sys.UserProbeWrite(shown + i * 4, v);
                if (gfx != 0)
                {
                    // the cells of this dword that changed, drawn
                    if ((v & 65535) != (was & 65535))
                    {
                        DrawCell(i * 2);
                        drawn = drawn + 1;
                    }
                    if ((v >> 16) != (was >> 16))
                    {
                        DrawCell(i * 2 + 1);
                        drawn = drawn + 1;
                    }
                }
            }
            i = i + 1;
        }
        dirtyLo = Words;
        dirtyHi = 0;
        if (drawn >= BigFlush)
        {
            bigFlushes = bigFlushes + 1;
            bigCells = bigCells + drawn;
            bigMs = bigMs + (int)(Sys.Uptime() - t0);
            nint at = page + M12.Abi.SyscallABI.CON_GFX_STATS_AT;
            Sys.UserProbeWrite(at, M12.Abi.SyscallABI.CON_GFX_STATS_MAGIC);
            Sys.UserProbeWrite(at + 4, bigFlushes);
            Sys.UserProbeWrite(at + 8, bigCells);
            Sys.UserProbeWrite(at + 12, bigMs);
        }
    }

    private static void PutCell(int cell, int ch, int attr)
    {
        nint addr = shadow + cell * 2;
        nint al = addr & -4;
        int w = Sys.UserProbeRead(al);
        int val = (ch & 255) | ((attr & 255) << 8);
        if ((addr & 2) == 0)
            w = (w & -65536) | val;
        else
            w = (w & 65535) | (val << 16);
        Sys.UserProbeWrite(al, w);
        Dirty(cell >> 1, (cell >> 1) + 1);
    }

    private static void ClearRange(int from, int to)
    {
        int attr = (bg << 4) | fg;
        int c = from;
        while (c < to)
        {
            PutCell(c, 32, attr);
            c = c + 1;
        }
    }

    private static void ScrollUp()
    {
        int words = (H - 1) * W / 2;          // two cells per dword
        int rowWords = W / 2;
        int i = 0;
        while (i < words)
        {
            Sys.UserProbeWrite(shadow + i * 4, Sys.UserProbeRead(shadow + (i + rowWords) * 4));
            i = i + 1;
        }
        // the program's own colours, even if kernel text is what scrolled
        int attr = (bg << 4) | fg;
        if (inKernel != 0)
            attr = (userBg << 4) | userFg;
        int blank = 32 | (attr << 8);
        int pair = blank | (blank << 16);
        while (i < words + rowWords)
        {
            Sys.UserProbeWrite(shadow + i * 4, pair);
            i = i + 1;
        }
        Dirty(0, Words);
    }

    private static void ReadCursor()
    {
        int pos = 0;
        // the text page's tail (the kernel's TextPage.cs, or this driver before a restart)
        if (Sys.UserProbeRead(page + M12.Abi.SyscallABI.CON_TEXT_CURSOR) == M12.Abi.SyscallABI.CON_TEXT_CURSOR_MAGIC)
            pos = Sys.UserProbeRead(page + M12.Abi.SyscallABI.CON_TEXT_CURSOR + 4);
        if (pos < 0 || pos >= W * H)
            pos = 0;
        row = pos / W;
        col = pos % W;
    }

    private static void MoveCursor()
    {
        int pos = row * W + col;
        if (gfx != 0)
        {
            // the old cursor's cell drawn plain again (unless Flush did), the new one marked
            if (cursorAt >= 0 && cursorAt != pos)
                DrawCell(cursorAt);
            DrawCursor(pos);
            cursorAt = pos;
        }
        Sys.UserProbeWrite(page + M12.Abi.SyscallABI.CON_TEXT_CURSOR, M12.Abi.SyscallABI.CON_TEXT_CURSOR_MAGIC);
        Sys.UserProbeWrite(page + M12.Abi.SyscallABI.CON_TEXT_CURSOR + 4, pos);
    }

    // ---- a graphics framebuffer (UEFI GOP) ----

    private static int gfx;            // 1: cells are drawn into the framebuffer
    private static nint fb;            // its user address (the high window: whole)
    private static int fbPitch;        // bytes a line
    private static int fbBytes;        // bytes a pixel (2, 3 or 4)
    private static int fbHeight;
    private static int scale;          // a font pixel is scale x scale pixels
    private static int ox;             // the grid's top-left pixel
    private static int oy;
    private static int[] pal;          // the 16 colours as pixel values
    private static byte[] font;
    private static int cursorAt = -1;  // the cell the cursor is drawn in

    /// <summary>The 16 VGA colours as 0xRRGGBB (text mode's palette; 9 = the
    /// Magnos logo's blue #4AA8FF instead of #5555FF, which reads violet).</summary>
    public static int Rgb(int c)
    {
        c = c & 15;
        if (c == 9)
            return 0x4AA8FF;
        if (c == 6)
            return 0xAA5500;               // brown, not dark yellow
        int lo = (c & 8) != 0 ? 0x55 : 0;
        int hi = lo + 0xAA;
        int r = (c & 4) != 0 ? hi : lo;
        int g = (c & 2) != 0 ? hi : lo;
        int b = (c & 1) != 0 ? hi : lo;
        return (r << 16) | (g << 8) | b;
    }

    /// <summary>0xRRGGBB as a pixel of the boot framebuffer (CON_FB's colour
    /// positions and sizes).</summary>
    public static int PixelOf(int rgb)
    {
        return Channel(rgb >> 16, M12.Abi.SyscallABI.FB_RED_POS, M12.Abi.SyscallABI.FB_RED_SIZE)
            | Channel(rgb >> 8, M12.Abi.SyscallABI.FB_GREEN_POS, M12.Abi.SyscallABI.FB_GREEN_SIZE)
            | Channel(rgb, M12.Abi.SyscallABI.FB_BLUE_POS, M12.Abi.SyscallABI.FB_BLUE_SIZE);
    }

    private static int Channel(int v, int posField, int sizeField)
    {
        return ChannelOf(v, Sys.ConsoleOp(Sys.CON_FB, posField, 0), Sys.ConsoleOp(Sys.CON_FB, sizeField, 0));
    }

    /// <summary>An 8-bit colour value v as a size-bit channel at bit `at`:
    /// scaled to the channel's range (0..2^size-1, rounded), so channels wider
    /// than 8 bits (a GOP's 10:10:10:2) are as bright as 8-bit ones
    /// (were a channel over 8 bits 0: a black palette, no text
    /// on the screen). 0 for a channel that does not fit a 32-bit pixel
    /// (ChannelOk).</summary>
    public static int ChannelOf(int v, int at, int size)
    {
        if (ChannelOk(at, size) == 0)
            return 0;
        int max = (1 << size) - 1;
        return (((v & 255) * max + 127) / 255) << at;
    }

    /// <summary>1 if a channel of `size` bits at bit `at` fits a 32-bit pixel
    /// (1 - 16 bits).</summary>
    public static int ChannelOk(int at, int size)
    {
        if (size <= 0 || size > 16 || at < 0 || at + size > 32)
            return 0;
        return 1;
    }

    /// <summary>The font scale for a width x height framebuffer: the largest
    /// whole factor at which cols x rows cells of 8x16 fit (0: they do not).
    /// For the kernel's grid that is the scale it was sized for (1 below
    /// CON_TEXT_MAX_CELLS).</summary>
    public static int ScaleFor(int width, int height, int cols, int rows)
    {
        if (cols <= 0 || rows <= 0)
            return 0;
        int sx = width / (cols * ConsoleFont.Width);
        int sy = height / (rows * ConsoleFont.Height);
        return sx < sy ? sx : sy;
    }

    // 1: a graphics framebuffer set up; 0: none to draw on (no tag, EGA text -
    // a loader that left text mode - or indexed colour): the cells are kept,
    // nothing drawn (COM1 only); -1: a framebuffer that could not be mapped
    private static int GfxInit()
    {
        int type = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_TYPE, 0);
        if (type != M12.Abi.SyscallABI.FB_TYPE_RGB)
            return 0;
        int lo = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_ADDR_LO, 0);
        int hi = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_ADDR_HI, 0);
        fbPitch = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_PITCH, 0);
        int width = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_WIDTH, 0);
        fbHeight = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_HEIGHT, 0);
        int bpp = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_BPP, 0);
        fbBytes = bpp / 8;
        scale = ScaleFor(width, fbHeight, W, H);
        if ((bpp != 16 && bpp != 24 && bpp != 32) || scale < 1 || fbPitch < width * fbBytes)
            return 0;                     // one it cannot draw on: no screen, as none
        if (ChannelOk(Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_RED_POS, 0), Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_RED_SIZE, 0)) == 0
            || ChannelOk(Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_GREEN_POS, 0), Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_GREEN_SIZE, 0)) == 0
            || ChannelOk(Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_BLUE_POS, 0), Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_BLUE_SIZE, 0)) == 0)
            return 0;                     // colours it cannot make (a black palette): COM1 only
        ox = (width - W * ConsoleFont.Width * scale) / 2;
        oy = (fbHeight - H * ConsoleFont.Height * scale) / 2;
        fb = Sys.MapDevice(lo, fbPitch * fbHeight, hi);
        if (fb < 0)
            return -1;
        pal = new int[16];
        int c = 0;
        while (c < 16)
        {
            pal[c] = PixelOf(Rgb(c));
            c = c + 1;
        }
        font = ConsoleFont.Make();
        gfx = 1;
        return 1;
    }

    // the whole framebuffer black (the margins round the grid stay so)
    private static void GfxClear()
    {
        int y = 0;
        while (y < fbHeight)
        {
            FillRow(fb + y * fbPitch, fbPitch / fbBytes, pal[0]);
            y = y + 1;
        }
    }

    // n pixels of value v from address a
    private static void FillRow(nint a, int n, int v)
    {
        if (fbBytes == 4)
        {
            int* p = (int*)a;
            int i = 0;
            while (i < n)
            {
                p[i] = v;
                i = i + 1;
            }
            return;
        }
        byte* b = (byte*)a;
        int k = 0;
        while (k < n)
        {
            b[0] = (byte)v;
            b[1] = (byte)(v >> 8);
            if (fbBytes == 3)
                b[2] = (byte)(v >> 16);
            b = b + fbBytes;
            k = k + 1;
        }
    }

    // cell c from the shadow: its glyph in its colours
    private static void DrawCell(int c)
    {
        int w = Sys.UserProbeRead(shadow + (c & -2) * 2);
        if ((c & 1) != 0)
            w = w >> 16;
        int ch = w & 255;
        int attr = (w >> 8) & 255;
        DrawGlyph(c, ch, pal[attr & 15], pal[(attr >> 4) & 15], 0);
    }

    // the cursor: the two bottom rows of cell c in its foreground colour
    private static void DrawCursor(int c)
    {
        int w = Sys.UserProbeRead(shadow + (c & -2) * 2);
        if ((c & 1) != 0)
            w = w >> 16;
        int attr = (w >> 8) & 255;
        DrawGlyph(c, 0, pal[attr & 15], pal[attr & 15], 14);
    }

    // glyph ch at cell c from font row `from` (0: all of it; 14: the cursor's
    // rows, every pixel fgv); scale x scale pixels a font pixel
    private static void DrawGlyph(int c, int ch, int fgv, int bgv, int from)
    {
        int x0 = ox + (c % W) * ConsoleFont.Width * scale;
        int y0 = oy + (c / W) * ConsoleFont.Height * scale;
        int r = from;
        while (r < ConsoleFont.Height)
        {
            int bits = from != 0 ? 255 : font[ch * ConsoleFont.Height + r];
            int sy = 0;
            while (sy < scale)
            {
                nint line = fb + (y0 + r * scale + sy) * fbPitch + x0 * fbBytes;
                if (fbBytes == 4)
                {
                    int* p = (int*)line;
                    int b = 0;
                    while (b < ConsoleFont.Width)
                    {
                        int v = (bits & (0x80 >> b)) != 0 ? fgv : bgv;
                        int sx = 0;
                        while (sx < scale)
                        {
                            *p = v;
                            p = p + 1;
                            sx = sx + 1;
                        }
                        b = b + 1;
                    }
                }
                else
                {
                    int b = 0;
                    while (b < ConsoleFont.Width)
                    {
                        FillRow(line + b * scale * fbBytes, scale, (bits & (0x80 >> b)) != 0 ? fgv : bgv);
                        b = b + 1;
                    }
                }
                sy = sy + 1;
            }
            r = r + 1;
        }
    }

    // ---- Init protocol ----

    private static void Announce(int msg)
    {
        int ppid = Sys.GetPpid();
        if (ppid <= 0)
            return;
        int tries = 0;
        while (tries < 64)
        {
            if (Sys.Send(ppid, msg) >= 0)
                return;
            Sys.Yield();
            tries = tries + 1;
        }
    }

    // ---- bytes in this process's own memory ----

    private static int PeekByte(nint addr)
    {
        return (Sys.UserProbeRead(addr & -4) >> (int)((addr & 3) * 8)) & 255;
    }
}
