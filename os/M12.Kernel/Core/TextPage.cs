// The console's text page: its Cols x Rows cells (the
// kernel side of the screen; Core/VGA.cs, class VGA, before 2026-12-10 - the
// name was left from VGA text mode).
//
// This is the LOWEST output layer: raw cell writes, scrolling, colour
// attribute and the cursor. It knows nothing about numbers,
// strings-with-formatting, debug gating or which colour means "kernel".
// Nothing in the kernel prints through TextPage directly any more - every
// print goes through Terminal (Core/Terminal.cs), which is an abstraction
// over this layer.
//
// None of these primitives lock: Terminal serializes every public call
// (cli/restore around the whole operation) and is the only caller.
//
// There is no VGA hardware behind it (no text mode since 2026-12-09, UEFI only
// since 2026-12-10), and the kernel draws no glyphs: the cells go to the text
// page (TextBase: Boot/multiboot_ptr.asm, in the kernel image), the cursor
// into its tail (CON_TEXT_CURSOR); DRV/FB.ELF maps that page (SYS_CONSOLE
// CON_TEXT_PAGE) and draws it into the graphics framebuffer (Multiboot2 tag
// 8) - the boot's text included. No graphics framebuffer: nobody draws them
// (the console on COM1). CON_PEEK reads them.
namespace M12.Kernel;

public unsafe static class TextPage
{
    /// <summary>The grid (2026-12-10, 1.2.0 - 80x25 constants before): set
    /// once by Initialize from the framebuffer (GridFor), never changed after
    /// - SYS_CONSOLE CONINFO_WIDTH / HEIGHT, TIOCGWINSZ.</summary>
    public static int Cols;
    public static int Rows;

    /// <summary>Where the cells are: the text page.</summary>
    public static long TextBase;
    /// <summary>1: the screen is a graphics framebuffer (Multiboot.Fb*).</summary>
    public static int Graphics;

    private static int cursorRow;
    private static int cursorCol;
    private static byte backgroundColor;
    private static byte foregroundColor;

    // intrinsics (Boot/multiboot_ptr.asm)
    public static int AsmTextPage() { return 0; }
    public static void AsmSetPanicText(long textBase) { }

    /// <summary>1 if phys is in the boot framebuffer (a graphics one) - a
    /// window SYS_MAP_DEVICE may hand to the console driver.</summary>
    public static int InFramebuffer(long phys, long length)
    {
        if (Graphics == 0 || length <= 0)
            return 0;
        long size = ((long)Multiboot.FbPitch * Multiboot.FbHeight + 4095) & -4096L;
        return phys >= Multiboot.FbAddr && phys + length <= Multiboot.FbAddr + size ? 1 : 0;
    }

    public static void Initialize()
    {
        Multiboot.ScanFramebuffer();
        Graphics = 0;
        TextBase = AsmTextPage();
        AsmSetPanicText(TextBase);
        // what the screen driver can draw on (Drivers/Framebuffer.cs GfxInit): direct
        // RGB at 16, 24 or 32 bits a pixel, its lines whole - indexed colour was taken
        // as graphics here before (2026-12-10 review) while the driver drew nothing,
        // and the framebuffer's pages were still made uncached and mappable for it
        int fbBpp = Multiboot.FbBpp;
        if (Multiboot.FbType == M12.Abi.SyscallABI.FB_TYPE_RGB && (fbBpp == 16 || fbBpp == 24 || fbBpp == 32)
            && Multiboot.FbAddr != 0 && Multiboot.FbWidth > 0 && Multiboot.FbHeight > 0
            && Multiboot.FbPitch >= Multiboot.FbWidth * (fbBpp / 8))
        {
            Graphics = 1;
        }
        GridFor(Multiboot.FbWidth, Multiboot.FbHeight);
        backgroundColor = (byte)SystemColor.Blue;
        foregroundColor = (byte)SystemColor.White;

        cursorRow = 0;
        cursorCol = 0;

        Clear();
        UpdateCursorPosition();
    }

    /// <summary>
    /// The grid for a width x height framebuffer (SyscallABI.inc, by
    /// CON_TEXT_PAGE): 8x16-pixel cells, as many as fit - columns even (two
    /// cells a dword: the screen driver's shadow) - scaled 2x, 3x, ... while
    /// that is more than CON_TEXT_MAX_CELLS; 80x25 with no graphics
    /// framebuffer or one smaller than 640x400.
    /// </summary>
    private static void GridFor(int width, int height)
    {
        Cols = M12.Abi.SyscallABI.CON_TEXT_MIN_COLS;
        Rows = M12.Abi.SyscallABI.CON_TEXT_MIN_ROWS;
        if (Graphics == 0 || width < Cols * 8 || height < Rows * 16)
            return;
        int s = 1;
        while (((width / (8 * s)) & -2) * (height / (16 * s)) > M12.Abi.SyscallABI.CON_TEXT_MAX_CELLS)
            s = s + 1;
        int c = (width / (8 * s)) & -2;
        int r = height / (16 * s);
        if (c < Cols || r < Rows)
            return;                       // past the cap only below 80x25: keep that
        Cols = c;
        Rows = r;
    }

    private static byte MakeAttr()
    {
        return (byte)((backgroundColor << 4) | (foregroundColor & 0x0F));
    }

    private static void ScrollUp()
    {
        ushort* vga = (ushort*)TextBase;

        int i = 0;

        while (i < (Rows - 1) * Cols)
        {
            vga[i] = vga[i + Cols];
            i = i + 1;
        }

        // A scrolled-in row is empty screen: black, whatever colour the text
        // being written has (kernel text is yellow on blue).
        ushort clearValue = (ushort)((byte)' ' | ((foregroundColor & 0x0F) << 8));

        int lastLineStart = (Rows - 1) * Cols;

        i = 0;

        while (i < Cols)
        {
            vga[lastLineStart + i] = clearValue;
            i = i + 1;
        }
    }

    private static void AdvanceRowIfNeeded()
    {
        if (cursorRow >= Rows)
        {
            ScrollUp();

            cursorRow = Rows - 1;
        }
    }

    #region - Screen -

    public static void Clear()
    {
        ushort clearValue = (ushort)((byte)' ' | (MakeAttr() << 8));

        ushort* vga = (ushort*)TextBase;

        int i = 0;

        while (i < Cols * Rows)
        {
            *vga = clearValue;

            vga++;

            i = i + 1;
        }

        cursorRow = 0;
        cursorCol = 0;

        UpdateCursorPosition();
    }

    public static void SetColor(byte fg, byte bg)
    {
        foregroundColor = (byte)(fg & 0x0F);
        backgroundColor = (byte)(bg & 0x0F);
    }

    public static void SetForeground(int fg)
    {
        foregroundColor = (byte)(fg & 0x0F);
    }

    #endregion

    #region - Character output -

    /// <summary>
    /// Puts one character at the cursor with the current colour. Control
    /// characters: 8 = backspace (cursor left, nothing drawn), 13 = carriage
    /// return, 10 = new line; every other code below 32 is ignored (no
    /// garbage glyphs).
    /// </summary>
    public static void PutChar(int c)
    {
        c = c & 255;
        X64.OutB(0x3F8, c);         // COM1 mirror (debug log), as the console stream

        if (c == 8)
        {
            if (cursorCol > 0)
                cursorCol = cursorCol - 1;
            else if (cursorRow > 0)
            {
                cursorRow = cursorRow - 1;
                cursorCol = Cols - 1;
            }
            UpdateCursorPosition();
            return;
        }

        if (c == 13)
        {
            cursorCol = 0;
            UpdateCursorPosition();
            return;
        }

        if (c == 10)
        {
            NewLine();
            return;
        }

        if (c < 32)
            return;

        ushort* vga = (ushort*)TextBase;

        int position = cursorRow * Cols + cursorCol;

        vga[position] = (ushort)((byte)c | (MakeAttr() << 8));

        cursorCol++;

        if (cursorCol >= Cols)
        {
            cursorCol = 0;
            cursorRow++;

            AdvanceRowIfNeeded();
        }

        UpdateCursorPosition();
    }

    public static void NewLine()
    {
        cursorRow++;
        cursorCol = 0;

        AdvanceRowIfNeeded();
        UpdateCursorPosition();
    }

    /// <summary>Moves the cursor; out-of-range values are clamped to the screen.</summary>
    public static void SetCursorPosition(int col, int row)
    {
        if (col < 0) col = 0;
        if (col >= Cols) col = Cols - 1;
        if (row < 0) row = 0;
        if (row >= Rows) row = Rows - 1;

        cursorCol = col;
        cursorRow = row;

        UpdateCursorPosition();
    }

    public static int CursorLeft() { return cursorCol; }
    public static int CursorTop() { return cursorRow; }

    /// <summary>Raw cell (char | attribute &lt;&lt; 8) - read back by Terminal's self-test.</summary>
    public static int ReadCell(int col, int row)
    {
        ushort* vga = (ushort*)TextBase;
        return vga[row * Cols + col];
    }

    #endregion

    #region - Cursor -

    private static void UpdateCursorColor()
    {
        ushort* vga = (ushort*)TextBase;

        int position = cursorRow * Cols + cursorCol;

        byte currentChar = (byte)(vga[position] & 0xFF);

        vga[position] = (ushort)(currentChar | (MakeAttr() << 8));
    }

    private static void UpdateCursorPosition()
    {
        UpdateCursorColor();

        int position = cursorRow * Cols + cursorCol;

        // the text page's tail: DRV/FB.ELF continues below it
        Memory.WriteU32(TextBase + M12.Abi.SyscallABI.CON_TEXT_CURSOR, M12.Abi.SyscallABI.CON_TEXT_CURSOR_MAGIC);
        Memory.WriteU32(TextBase + M12.Abi.SyscallABI.CON_TEXT_CURSOR + 4, position);
    }

    #endregion
}
