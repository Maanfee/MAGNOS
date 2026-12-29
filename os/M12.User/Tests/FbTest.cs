using M12.CoreLib;

namespace M12.User;

/// <summary>
/// `test fb`: the boot framebuffer (Multiboot2 tag 8,
/// SYS_CONSOLE CON_FB) and the console on it.
///   A graphics mode on every boot (no VGA text
///     mode - EGA text in the tag fails): the UEFI GOP's (no BIOS VBE,
///     UEFI only) - RGB, 16/24/32 bits a pixel, at least
///     640x400. A line of known text in known colours is printed; once
///     DRV/FB.ELF has drawn it (GetCursorPosition waits for that), every
///     pixel of its cells, the cell before them and the cursor's cell is read
///     back (CON_FB_PEEK) and compared with what ConsoleFont, the VGA palette
///     (Framebuffer.Rgb), the scale and the centring (Framebuffer.ScaleFor) give: the glyph in
///     the cell's colours (CON_PEEK), the cursor's cell its two bottom rows in
///     the foreground colour; the framebuffer's corners (outside the grid)
///     black.
///   The framebuffer's pages: FbCache cases - the summary,
///     RAM pages by the memory map's regions, and (third review) a 2 MB page
///     half RAM half device memory: split, each page its own type; this boot's
///     figures (SVC_BOOTINFO 17, 20 - 23) agree, the split self-tests passed
///     (on this map, or not applicable with no mixed 2 MB page; on a made-up
///     map always),
///     and the driver's mapping has WC pages unless every page is RAM or there
///     is no PAT.
/// </summary>
public static partial class Test
{
    private static void RunFbTest()
    {
        int type = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_TYPE, 0);
        int lo = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_ADDR_LO, 0);
        int hi = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_ADDR_HI, 0);
        int pitch = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_PITCH, 0);
        int width = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_WIDTH, 0);
        int height = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_HEIGHT, 0);
        int bpp = Sys.ConsoleOp(Sys.CON_FB, M12.Abi.SyscallABI.FB_BPP, 0);
        Console.WriteLine("fb: type {0}, at 0x{1:X8}{2:X8}, {3}x{4}, {5} bits a pixel, {6} bytes a line", type, (uint)hi, (uint)lo, width, height, bpp, pitch);
        if (type != M12.Abi.SyscallABI.FB_TYPE_RGB)
        {
            TestVerdict.Fail("fb: framebuffer type {0} (expected RGB: a graphics mode - 2 is EGA text, which Magnos no longer uses)", type);
            return;
        }
        int bytes = bpp / 8;
        // the grid: as many 8x16 cells as the screen holds,
        // columns even, scaled up only past CON_TEXT_MAX_CELLS - worked out
        // here as SyscallABI.inc says, then compared with the kernel's
        // (CONINFO_WIDTH / HEIGHT)
        int cols = Console.WindowWidth;
        int rows = Console.WindowHeight;
        int wantScale = 1;
        while (((width / (8 * wantScale)) & -2) * (height / (16 * wantScale)) > M12.Abi.SyscallABI.CON_TEXT_MAX_CELLS)
            wantScale = wantScale + 1;
        int wantCols = (width / (8 * wantScale)) & -2;
        int wantRows = height / (16 * wantScale);
        Console.WriteLine("fb: console grid {0}x{1} (expected {2}x{3} at scale {4})", cols, rows, wantCols, wantRows, wantScale);
        if (cols != wantCols || rows != wantRows)
        {
            TestVerdict.Fail("fb: the console grid is {0}x{1}, not what the screen holds (above)", cols, rows);
            return;
        }
        int scale = Framebuffer.ScaleFor(width, height, cols, rows);
        if ((bpp != 16 && bpp != 24 && bpp != 32) || scale != wantScale || pitch < width * bytes)
        {
            TestVerdict.Fail("fb: a framebuffer the console cannot use (scale {0})", scale);
            return;
        }
        // colour channels of any width (a GOP's 10:10:10:2
        // gave channels over 8 bits 0 - a black palette): full, half and none
        // scaled to the channel; one past bit 31 refused
        int chBad = 0;
        if (Framebuffer.ChannelOf(255, 20, 10) != (1023 << 20)) chBad = chBad + 1;
        if (Framebuffer.ChannelOf(128, 10, 10) != (514 << 10)) chBad = chBad + 1;
        if (Framebuffer.ChannelOf(255, 0, 8) != 255) chBad = chBad + 1;
        if (Framebuffer.ChannelOf(128, 8, 8) != (128 << 8)) chBad = chBad + 1;
        if (Framebuffer.ChannelOf(255, 11, 5) != (31 << 11)) chBad = chBad + 1;
        if (Framebuffer.ChannelOf(0, 0, 10) != 0) chBad = chBad + 1;
        if (Framebuffer.ChannelOf(255, 24, 9) != 0 || Framebuffer.ChannelOk(24, 9) != 0) chBad = chBad + 1;
        if (chBad != 0)
        {
            TestVerdict.Fail("fb: {0} of 7 colour-channel cases wrong (Framebuffer.ChannelOf)", chBad);
            return;
        }
        // the framebuffer's pages (never WB beside the
        // driver's WC; since the third each 4 KB page its own type) - the
        // cases, then this boot's
        long G = 0x40000000L;
        long M2 = 0x200000L;
        int pBad = 0;
        // Summary(start, end, hole, hole end, identity end, RAM pages, pages)
        if (M12.CoreLib.FbCache.Summary(2 * G + G / 2, 3 * G, 2 * G, 4 * G, 64 * G, 0, 2048) != M12.CoreLib.FbCache.InHole) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.Summary(6 * G, 6 * G + 4 * M2, 2 * G, 4 * G, 64 * G, 0, 2048) != M12.CoreLib.FbCache.MadeUncached) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.Summary(G, G + 2 * M2, 2 * G, 4 * G, 64 * G, 1024, 1024) != M12.CoreLib.FbCache.InRam) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.Summary(128 * G, 128 * G + 4 * M2, 2 * G, 4 * G, 64 * G, 0, 2048) != M12.CoreLib.FbCache.PastIdentity) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.Summary(4 * G - M2, 4 * G + M2, 2 * G, 4 * G, 64 * G, 0, 1024) != M12.CoreLib.FbCache.MadeUncached) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.Summary(2 * G, 2 * G + 4 * M2, 2 * G, 4 * G, 64 * G, 256, 2048) != M12.CoreLib.FbCache.Mixed) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.Summary(2 * G, 2 * G, 2 * G, 4 * G, 64 * G, 0, 0) != M12.CoreLib.FbCache.None) pBad = pBad + 1;
        // RAM in the pages (second review): the memory map's available regions
        // themselves - not "below its highest end" (a reserved gap above 4 GB
        // is no RAM)
        long[] rb = new long[] { 0, 4 * G, 7 * G };
        long[] rl = new long[] { 2 * G, G, G };
        if (M12.CoreLib.FbCache.RamIn(6 * G, 6 * G + 4 * M2, rb, rl, 3) != 0) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.RamIn(5 * G - M2, 5 * G + M2, rb, rl, 3) != 1) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.RamIn(G, G + M2, rb, rl, 3) != 1) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.RamIn(3 * G, 3 * G + M2, rb, rl, 3) != 0) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.RamIn(8 * G, 8 * G + M2, rb, rl, 3) != 0) pBad = pBad + 1;
        // a framebuffer at 2 GiB in a 2 MB page that is RAM for its first 1 MB
        // (third review - the case asked for): RAM [0, 2 GiB + 1 MB) and
        // [4 GiB, 6 GiB). That 2 MB page is split, its pages each their own
        // type; the next one has no RAM (UC); the pages below are all RAM (WB)
        long[] mb = new long[] { 0, 4 * G };
        long[] ml = new long[] { 2 * G + 0x100000L, 2 * G };
        if (M12.CoreLib.FbCache.HugePlan(2 * G, mb, ml, 2) != M12.CoreLib.FbCache.PlanSplit) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.PageRam(2 * G + 0xFF000L, mb, ml, 2) != 1) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.PageRam(2 * G + 0x100000L, mb, ml, 2) != 0) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.HugePlan(2 * G + M2, mb, ml, 2) != M12.CoreLib.FbCache.PlanUc) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.HugePlan(2 * G - M2, mb, ml, 2) != M12.CoreLib.FbCache.PlanRam) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.HugePlan(6 * G - M2, mb, ml, 2) != M12.CoreLib.FbCache.PlanRam) pBad = pBad + 1;
        if (M12.CoreLib.FbCache.HugePlan(6 * G, mb, ml, 2) != M12.CoreLib.FbCache.PlanUc) pBad = pBad + 1;
        // this boot: the summary, the framebuffer's RAM pages, the 2 MB pages
        // split, and the split itself on a table of its own, every entry checked:
        // on a mixed 2 MB page of this machine's map (Paging.SplitIdentitySelfTest;
        // 0xFF not applicable - none in this map) and, on every machine, on a
        // made-up map (SplitSyntheticSelfTest)
        int fbCache = BootInfo(M12.Abi.SyscallABI.BOOTINFO_FB_CACHE);
        int fbRam = BootInfo(M12.Abi.SyscallABI.BOOTINFO_FB_RAM_PAGES);
        int fbSplits = BootInfo(M12.Abi.SyscallABI.BOOTINFO_FB_SPLITS);
        int splitTest = BootInfo(M12.Abi.SyscallABI.BOOTINFO_FB_SPLIT_TEST);
        int splitSynth = BootInfo(M12.Abi.SyscallABI.BOOTINFO_FB_SPLIT_SYNTH);
        long fbAddr = ((long)hi << 32) | (long)(uint)lo;
        int fbPages = (int)((((fbAddr & 4095) + (long)pitch * height) + 4095) >> 12);
        Console.WriteLine("fb: the framebuffer's pages: {0} (1 PCI hole, 2 made UC, 3 RAM, 4 past the identity map, 5 mixed), RAM pages {1} of {2}, 2 MB pages split {3}, split self-test on this map {4} (255 not applicable: no mixed 2 MB page), on a made-up map {5}", fbCache, fbRam, fbPages, fbSplits, splitTest, splitSynth);
        // the kernel's own screen for its last message (PanicScreen): it can draw,
        // and a framebuffer past its identity map would be mapped (the self-test)
        int panicScreen = BootInfo(M12.Abi.SyscallABI.BOOTINFO_PANIC_SCREEN);
        int panicMap = BootInfo(M12.Abi.SyscallABI.BOOTINFO_PANIC_MAP);
        if (panicScreen != 1 && panicScreen != 2 || panicMap != 0)
        {
            TestVerdict.Fail("fb: the kernel's own screen: state {0} (1 or 2), its mapping's self-test {1}", panicScreen, panicMap);
            return;
        }
        int sBad = 0;
        if (fbCache < M12.CoreLib.FbCache.InHole || fbCache > M12.CoreLib.FbCache.Mixed) sBad = 1;
        else if (fbCache == M12.CoreLib.FbCache.InRam && fbRam != fbPages) sBad = 2;
        else if (fbCache == M12.CoreLib.FbCache.Mixed && (fbRam <= 0 || fbRam >= fbPages)) sBad = 3;
        else if (fbCache != M12.CoreLib.FbCache.InRam && fbCache != M12.CoreLib.FbCache.Mixed
            && (fbRam != 0 || (fbSplits != 0 && fbCache != M12.CoreLib.FbCache.MadeUncached))) sBad = 4;   // (no page of it RAM, but beside RAM in its 2 MB page: split too)
        else if (splitTest != 0 && splitTest != 0xFF) sBad = 5;
        else if (splitSynth != 0) sBad = 6;
        else if (fbSplits > 0 && splitTest == 0xFF) sBad = 7;   // a page split for the framebuffer: the map HAS a mixed 2 MB page
        if (pBad != 0 || sBad != 0)
        {
            TestVerdict.Fail("fb: the framebuffer's pages: {0} case(s) wrong, this boot's figures check {1} (above)", pBad, sBad);
            return;
        }
        int ox = (width - cols * 8 * scale) / 2;
        int oy = (height - rows * 16 * scale) / 2;
        byte[] font = ConsoleFont.Make();

        // the text: every row of a cell is reached (descenders, box glyphs)
        Console.WriteLine();
        Console.ResetColor();
        Console.Write("fb:");
        int startCol;
        int startRow;
        Console.GetCursorPosition(out startCol, out startRow);
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.BackgroundColor = ConsoleColor.Blue;
        Console.Write(" Magnos gjpqy|@#{~} ");
        Console.ForegroundColor = ConsoleColor.Green;
        Console.BackgroundColor = ConsoleColor.Black;
        Console.Write("AZaz09");
        Console.ResetColor();
        int curCol;
        int curRow;
        Console.GetCursorPosition(out curCol, out curRow);     // drawn now
        if (curRow != startRow || curCol <= startCol)
        {
            Console.WriteLine("fb: cursor {0},{1} -> {2},{3}", startCol, startRow, curCol, curRow);
            TestVerdict.Fail("fb: the line wrapped or did not move the cursor");
            return;
        }

        int bad = 0;
        int pixels = 0;
        int cells = 0;
        int c = startCol - 1;
        while (c <= curCol && bad < 4)
        {
            int cell = Sys.ConsoleOp(Sys.CON_PEEK, curRow * cols + c, 0);
            int ch = cell & 255;
            int attr = (cell >> 8) & 255;
            int fgv = Framebuffer.PixelOf(Framebuffer.Rgb(attr & 15));
            int bgv = Framebuffer.PixelOf(Framebuffer.Rgb((attr >> 4) & 15));
            int isCursor = c == curCol ? 1 : 0;
            int gy = 0;
            while (gy < 16 && bad < 4)
            {
                int bits = font[ch * 16 + gy];
                if (isCursor != 0 && gy >= 14)
                    bits = 255;
                int gx = 0;
                while (gx < 8 && bad < 4)
                {
                    int want = (bits & (0x80 >> gx)) != 0 ? fgv : bgv;
                    if (isCursor != 0 && gy >= 14)
                        want = fgv;
                    int sy = 0;
                    while (sy < scale)
                    {
                        int sx = 0;
                        while (sx < scale)
                        {
                            int x = ox + (c * 8 + gx) * scale + sx;
                            int y = oy + (curRow * 16 + gy) * scale + sy;
                            int got = FbPixel(x, y, pitch, bytes);
                            pixels = pixels + 1;
                            if (got != (want & PixelMask(bytes)))
                            {
                                if (bad == 0)
                                    Console.WriteLine("fb: cell {0},{1} (char {2} attr {3:X2}, cursor {4}) glyph pixel {5},{6}: 0x{7:X8}, expected 0x{8:X8}",
                                        c, curRow, ch, attr, isCursor, gx, gy, (uint)got, (uint)wantScale);
                                bad = bad + 1;
                            }
                            sx = sx + 1;
                        }
                        sy = sy + 1;
                    }
                    gx = gx + 1;
                }
                gy = gy + 1;
            }
            cells = cells + 1;
            c = c + 1;
        }

        // outside the grid: black
        int black = Framebuffer.PixelOf(Framebuffer.Rgb(0)) & PixelMask(bytes);
        int corners = 0;
        if (ox > 0 || oy > 0)
        {
            if (FbPixel(0, 0, pitch, bytes) != black) corners = corners + 1;
            if (FbPixel(width - 1, 0, pitch, bytes) != black) corners = corners + 1;
            if (FbPixel(0, height - 1, pitch, bytes) != black) corners = corners + 1;
            if (FbPixel(width - 1, height - 1, pitch, bytes) != black) corners = corners + 1;
        }
        // write-combining (X64/Pat.cs; step 2): every CPU's PAT read
        // back with entry 4 WC, the screen driver's framebuffer mapped with it;
        // then full screens drawn and timed by the driver (CON_GFX_STATS)
        int pat = BootInfo(M12.Abi.SyscallABI.BOOTINFO_PAT);
        int wcMaps = BootInfo(M12.Abi.SyscallABI.BOOTINFO_FB_WC);
        int f0 = Sys.ConsoleOp(M12.Abi.SyscallABI.CON_GFX_STATS, 1, 0);
        int c0 = Sys.ConsoleOp(M12.Abi.SyscallABI.CON_GFX_STATS, 2, 0);
        int m0 = Sys.ConsoleOp(M12.Abi.SyscallABI.CON_GFX_STATS, 3, 0);
        FbDrawScreens(FbBenchScreens);
        int magic = Sys.ConsoleOp(M12.Abi.SyscallABI.CON_GFX_STATS, 0, 0);
        int flushes = Sys.ConsoleOp(M12.Abi.SyscallABI.CON_GFX_STATS, 1, 0) - f0;
        int drawn = Sys.ConsoleOp(M12.Abi.SyscallABI.CON_GFX_STATS, 2, 0) - c0;
        int ms = Sys.ConsoleOp(M12.Abi.SyscallABI.CON_GFX_STATS, 3, 0) - m0;
        Console.WriteLine("fb: PAT {0} (1 every CPU: entry 4 write-combining), framebuffer mappings write-combining {1}", pat, wcMaps);
        Console.WriteLine("fb: {0} full screens drawn: {1} flushes of 1000+ cells, {2} cells", FbBenchScreens, flushes, drawn);
        if (drawn > 0)
            Console.WriteLine("fb:   in {0} ms - {1} us a cell", ms, (int)((long)ms * 1000 / drawn), 0);
        // the type the driver's mapping must have (not
        // WC on every machine): no WC page when every page is RAM
        // (fbCache 3: WB) or with no PAT (-1: UC), else WC - with RAM and device
        // pages both (5) the device pages WC; PAT 0 - a CPU's PAT not as
        // written - is a fault
        int wantWc = 1;
        if (fbCache == M12.CoreLib.FbCache.InRam || pat == -1)
            wantWc = 0;
        Console.WriteLine("fb: the driver's mapping expected {0} (1 write-combining, 0 WB or UC)", wantWc);
        if (bad == 0 && corners == 0 && (pat == 0 || (wantWc != 0 && wcMaps < 1) || (wantWc == 0 && wcMaps != 0)))
            TestVerdict.Fail("fb: the framebuffer mapping's type: PAT {0}, write-combining mappings {1}, identity pages {2}", pat, wcMaps, fbCache);
        else if (bad == 0 && corners == 0 && (magic != M12.Abi.SyscallABI.CON_GFX_STATS_MAGIC || flushes < FbBenchScreens / 2))
            TestVerdict.Fail("fb: the screen driver's drawing figures: magic {0}, {1} full-screen flushes", magic, flushes);
        else         if (bad != 0)
            TestVerdict.Fail("fb: {0} pixel(s) not as the font draws them (of {1} looked at)", bad, pixels);
        else if (corners != 0)
            TestVerdict.Fail("fb: {0} corner(s) outside the text grid not black", corners);
        else
        {
            Console.WriteLine("fb: graphics mode {0}x{1}, {2} bits, scale {3}, the grid at {4},{5}", width, height, bpp, scale, ox, oy);
            TestVerdict.Pass("fb (a graphics framebuffer: {0} cells, {1} pixels as ConsoleFont draws them, the cursor; scale {2}, margins black)", cells, pixels, scale);
        }
    }

    // the pixel at x, y of the framebuffer (CON_FB_PEEK: whole dwords)
    private const int FbBenchScreens = 8;

    // until the screen driver rendered all written so far (the cursor read waits for it)
    private static int fbSyncSink;
    private static void FbSync()
    {
        fbSyncSink = fbSyncSink + Console.CursorTop;
    }

    // n screens, each 1920 cells from the top left (24 rows of an 80-column
    // grid, 12 of a 160-column one), the character and the colour different
    // from the screen before (every one of those cells changes), each in one
    // write - the driver draws one of them in one flush; then cleared.
    private static void FbDrawScreens(int n)
    {
        string[] FbLetters = new string[] { "A", "B", "C", "D", "E", "F", "G", "H" };
        string[] FbColours = new string[] { "1", "2", "3", "4", "5", "6" };
        int s = 0;
        while (s < n)
        {
            // string + string only (the compiler has no new string(char, n)
            // and no char concatenation), two at a time (string.Concat of 4
            // or more is not compiled either): 80 letters = 5 x 16
            string sixteen = FbLetters[s & 7];
            sixteen = sixteen + sixteen;
            sixteen = sixteen + sixteen;
            sixteen = sixteen + sixteen;
            sixteen = sixteen + sixteen;
            string row = sixteen + sixteen;
            row = row + row;
            row = row + sixteen;
            string screen = "\x1b[H\x1b[3" + FbColours[s % 6];
            screen = screen + "m";
            int r = 0;
            while (r < 24)
            {
                screen = screen + row;
                r = r + 1;
            }
            Console.Write(screen);
            FbSync();
            s = s + 1;
        }
        Console.Write("[0m[2J[H");
        FbSync();
    }

    private static int FbPixel(int x, int y, int pitch, int bytes)
    {
        int off = y * pitch + x * bytes;
        int at = off & -4;
        int shift = (off & 3) * 8;
        long d = (long)(uint)Sys.ConsoleOp(Sys.CON_FB_PEEK, at, 0);
        if ((off & 3) + bytes > 4)
            d = d | ((long)(uint)Sys.ConsoleOp(Sys.CON_FB_PEEK, at + 4, 0) << 32);
        return (int)(d >> shift) & PixelMask(bytes);
    }

    private static int PixelMask(int bytes)
    {
        if (bytes >= 4)
            return -1;
        return (1 << (bytes * 8)) - 1;
    }
}
