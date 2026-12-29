namespace M12.Kernel;

/// <summary>
/// The kernel's last message on the screen. DRV/FB.ELF, a program,
/// draws the console; a kernel that stopped runs no program, so its message went
/// to COM1 alone - on a real computer, which has none, a kernel error looked like
/// a machine that just hung. Here the kernel draws it itself: a red box from the
/// top of the boot framebuffer (the rest of the screen - what went before -
/// stays), each character 8x16 (M12.CoreLib.ConsoleFont), scaled up on
/// wide screens.
///
/// Who comes here: m12_rt_panic (runtime.asm: exceptions in ring 0, a kernel
/// stack overflow, the runtime's checks), Stop (the kernel's own "no way on") and
/// Lockup (the big kernel lock held without end).
///
/// Nothing here takes a lock or allocates (Initialize did): the other CPUs and
/// the lock are in an unknown state. The kernel's own page tables are loaded
/// first; a framebuffer past the identity map (a 64-bit BAR above 64 GB) is
/// mapped there at boot (MapHigh).
/// </summary>
public static unsafe class PanicScreen
{
    private static byte[] font;          // null: no framebuffer to draw on
    private static int scale;
    private static int cols;
    private static int rows;
    // where the next character goes, by kind of box ([WARNING], [LAST]): the CPU
    // that takes the screen for the last message has a cursor of its own
    private static int[] col;
    private static int[] row;
    private static int paper;            // the box's colour, as a pixel
    private static int ink;
    private static int mirror;           // 1: each character to COM1, too
    private const int WARNING = 1, LAST = 2;
    private static int drawing;          // whose box is being drawn: 0 nobody's, else Owner() << 2 | WARNING or LAST (atomic: Claim)
    private static int high;             // 1: MapHigh mapped it

    /// <summary>1: the kernel has stopped for good - Lockup says nothing more.</summary>
    public static int Stopped;
    /// <summary>MapHigh tried at boot (BOOTINFO 25): 0, or the step that failed.</summary>
    public static int MapSelfTest;

    /// <summary>TextPage.Initialize, the first thing at boot: the screen is
    /// known. (The font is the kernel heap's, which needs nothing else.)</summary>
    public static void Initialize()
    {
        if (TextPage.Graphics == 0 || Multiboot.FbBpp != 32)     // (a GOP has 32 bits a pixel)
            return;
        // about 100 - 200 columns: readable on a photo of the screen
        scale = Multiboot.FbWidth / 800;
        if (scale < 1)
            scale = 1;
        cols = Multiboot.FbWidth / (M12.CoreLib.ConsoleFont.Width * scale);
        rows = Multiboot.FbHeight / (M12.CoreLib.ConsoleFont.Height * scale);
        paper = Pixel(0xA0, 0, 0);
        ink = Pixel(0xFF, 0xFF, 0xFF);
        col = new int[LAST + 1];
        row = new int[LAST + 1];
        font = M12.CoreLib.ConsoleFont.Make();
    }

    /// <summary>Boot, with frames to be had and before any other address space:
    /// a framebuffer past the identity map gets a mapping of its own in the
    /// kernel's tables (no process has it); and MapHigh's self-test.</summary>
    public static void InitializeHigh()
    {
        MapSelfTest = SelfTest();
        if (font == null)
            return;
        long size = (long)Multiboot.FbPitch * Multiboot.FbHeight;
        if (Multiboot.FbAddr + size <= Memory.MaxPhysMemSize)
            return;
        high = MapHigh(Multiboot.FbAddr & -Huge, Multiboot.FbAddr & -Huge, size + (Multiboot.FbAddr & (Huge - 1)),
            Paging.CacheDisable | Paging.WriteThrough);
        M12.Arch.Common.X64.WriteCR3(M12.Arch.Common.X64.ReadCR3());
        if (high == 0)
            font = null;                         // nothing to draw on: COM1 alone, as before
    }

    /// <summary>BOOTINFO 24: 0 the kernel cannot draw, 1 in the identity map, 2 mapped by MapHigh.</summary>
    public static int State()
    {
        return font == null ? 0 : 1 + high;
    }

    private const long Huge = 2L * 1024 * 1024;

    // [virt, virt + length) -> phys in 2 MB pages of the running tables (the
    // kernel's: boot only), both 2 MB aligned, virt past the identity map. 1, or
    // 0 (no frame, or something is mapped there).
    private static int MapHigh(long virt, long phys, long length, long flags)
    {
        long at = 0;
        while (at < length)
        {
            long t = M12.Arch.Common.X64.ReadCR3() & Paging.PhysMask;
            int level = 39;
            while (level > 21)
            {
                long e = t + (((virt + at) >> level) & 511) * 8;
                long v = Memory.ReadU64(e);
                if ((v & Paging.Present) == 0)
                {
                    long f = Memory.AllocFrame();
                    if (f == 0)
                        return 0;
                    Memory.ZeroPage(f);
                    v = f | Paging.Present | Paging.Writable;
                    Memory.WriteU64(e, v);
                }
                else if ((v & Paging.Huge) != 0)
                    return 0;
                t = v & Paging.PhysMask;
                level = level - 9;
            }
            long pde = t + (((virt + at) >> 21) & 511) * 8;
            if ((Memory.ReadU64(pde) & Paging.Present) != 0)
                return 0;
            Memory.WriteU64(pde, (phys + at) | flags | Paging.Huge | Paging.Writable | Paging.Present);
            at = at + Huge;
        }
        return 1;
    }

    // MapHigh on the text page's 2 MB page at 127 TB (nothing is there): the
    // first cells read and written through it; then all of it taken away again.
    private static int SelfTest()
    {
        const long at = 0x7F0000000000L;
        long cr3 = M12.Arch.Common.X64.ReadCR3();
        long top = (cr3 & Paging.PhysMask) + ((at >> 39) & 511) * 8;
        if (Memory.ReadU64(top) != 0)
            return 1;
        long page = TextPage.TextBase & -Huge;
        if (MapHigh(at, page, Huge, 0) == 0)
            return 2;
        M12.Arch.Common.X64.WriteCR3(cr3);
        int r = 0;
        int i = 0;
        while (i < 64)
        {
            long off = TextPage.TextBase - page + i * 4;
            if (Memory.ReadU32(at + off) != Memory.ReadU32(page + off))
                r = 3;
            int was = Memory.ReadU32(page + off);
            Memory.WriteU32(at + off, was ^ 0x5A5A5A5A);     // as Glyph does
            if (Memory.ReadU32(page + off) != (was ^ 0x5A5A5A5A))
                r = 5;
            Memory.WriteU32(page + off, was);
            i = i + 1;
        }
        if (MapHigh(at, page, Huge, 0) != 0)
            r = 4;                               // mapped already: refused
        long pdpt = Memory.ReadU64(top) & Paging.PhysMask;
        long pd = Memory.ReadU64(pdpt + ((at >> 30) & 511) * 8) & Paging.PhysMask;
        Memory.WriteU64(top, 0);
        M12.Arch.Common.X64.WriteCR3(cr3);
        Memory.ReleaseFrame(pd);
        Memory.ReleaseFrame(pdpt);
        return r;
    }

    // ---- who comes here ----

    /// <summary>m12_rt_panic (runtime.asm): msg, a 0-terminated ASCII text. Comes
    /// back: the caller sends msg to COM1 and halts.</summary>
    public static void OnPanic(long msg)
    {
        Stopped = 1;
        if (Begin() == 0)
            return;
        Put(Title);
        NewLine();
        int i = 0;
        while (i < 2000 && Memory.ReadU8(msg + i) != 0)
        {
            PutChar(Memory.ReadU8(msg + i));
            i = i + 1;
        }
        NewLine();
        M12.Arch.Common.X64.StoreFence();                        // (the message is complete, whatever Where meets)
        mirror = 1;
        Where();
        End();
    }

    /// <summary>The kernel's own "no way on": why on the screen and COM1, then
    /// this CPU halts for good - with whatever it holds.</summary>
    public static void Stop(string why)
    {
        M12.Arch.Common.X64.Cli();
        Stopped = 1;
        mirror = 1;
        Begin();
        NewLine();
        Put(Title);
        NewLine();
        Put(why);
        NewLine();
        Where();
        End();
        while (true)
        {
            M12.Arch.Common.X64.Cli();
            M12.Arch.Common.X64.Hlt();
        }
    }

    private const string Title = "MAGNOS STOPPED - a kernel error. Please take a photo of this screen.";

    // the CPU, what it ran, and the big kernel lock
    private static void Where()
    {
        int c = SMP.CurrentCpu();
        Put("CPU ");
        PutInt(c);
        PutProcess(c);
        Put(", up ");
        PutInt(Clock.NowMs());
        Put(" ms; kernel lock: ");
        PutLock();
        NewLine();
        if (Lockup.StrayNmis != 0)
        {
            Put("NMIs nobody here sent (the hardware reports an error): ");
            PutInt(Lockup.StrayNmis);
            NewLine();
        }
    }

    /// <summary>The slot, Pid and service (SVC_*) CPU c runs.</summary>
    public static void PutProcess(int c)
    {
        int s = c >= 0 ? CpuArea.Get(c, M12.Abi.PerCpu.PCPU_CURRENT) : -1;
        if (s < 0)
        {
            Put(" idle");
            return;
        }
        Put(" slot ");
        PutInt(s);
        Put(" pid ");
        PutInt(Process.PidOfSlot(s));
        int id = Process.ServiceOfSlot(s);
        if (id >= 0)
        {
            Put(" service ");
            PutInt(id);
        }
    }

    /// <summary>The big kernel lock's holder and what it does (Bkl.HoldFor).</summary>
    public static void PutLock()
    {
        int h = Bkl.Holder();
        if (h == 0)
        {
            Put("free");
            return;
        }
        Put("CPU ");
        PutInt(h - 1);
        int k = Bkl.HoldKind();
        if (k >= 300)
        {
            Put(", Linux system call ");
            PutInt(k - 300);
        }
        else if (k >= 10)
        {
            Put(", system call ");
            PutInt(k - 10);
        }
        else
        {
            Put(k == 1 ? ", idle loop" : k == 2 ? ", timer" : k == 3 ? ", page fault" : k == 4 ? ", exception"
                : k == 5 ? ", device interrupt" : k == 6 ? ", kick" : ", kernel entry");
        }
    }

    // ---- the box ----

    // This CPU as an owner of the box: its x2APIC ID + 1, not its index (GS may
    // be what is broken); 0 before the local APIC is on (the boot CPU, alone)
    private static int Owner()
    {
        return LAPIC.GetId() + 1;
    }

    private static int DrawWord()
    {
        fixed (int* p = &drawing)            // (the kernel's statics: below 2 GB, never moved)
            return (int)p;
    }

    // The box at word for CPU me (Owner), a kind: 1 = it is me's. A warning gets
    // a free one only, the last message also a warning's; after that it is
    // nobody else's. One atomic step: of two CPUs that come at once, one gets it
    // (a plain test and store let both draw).
    private static int Claim(int word, int me, int kind)
    {
        while (true)
        {
            int was = Atomic.Load(word);
            if ((was & LAST) != 0 || (kind == WARNING && was != 0))
                return 0;
            if (Atomic.CompareExchange(word, me << 2 | kind, was) == was)
                return 1;
        }
    }

    // The kind of box me draws, 0 if it is not me's (any more).
    private static int KindOf(int word, int me)
    {
        int now = Atomic.Load(word);
        return now >> 2 == me ? now & 3 : 0;
    }

    private static int testWord;

    /// <summary>Claim and KindOf on a word of their own (`test caps` 305): 0, or the step that failed.</summary>
    public static int ClaimTest()
    {
        int a;
        fixed (int* p = &testWord)
            a = (int)p;
        Atomic.Store(a, 0);
        if (Claim(a, 3, WARNING) != 1 || KindOf(a, 3) != WARNING)
            return 1;
        if (Claim(a, 4, WARNING) != 0 || KindOf(a, 4) != 0)
            return 2;                        // one warning at a time
        if (Claim(a, 4, LAST) != 1 || KindOf(a, 4) != LAST || KindOf(a, 3) != 0)
            return 3;                        // the last message takes it, CPU 3 draws no more
        if (Claim(a, 3, LAST) != 0 || Claim(a, 4, LAST) != 0 || Claim(a, 5, WARNING) != 0)
            return 4;                        // and keeps it
        Release(a, 3);
        Release(a, 4);
        if (KindOf(a, 4) != LAST)
            return 5;
        Atomic.Store(a, 0);
        if (Claim(a, 3, WARNING) != 1 || Claim(a, 3, LAST) != 1)
            return 6;                        // a kernel error of the CPU that warns
        Atomic.Store(a, 0);
        Claim(a, 3, WARNING);
        Release(a, 4);
        if (KindOf(a, 3) != WARNING)
            return 7;
        Release(a, 3);
        return Atomic.Load(a) == 0 ? 0 : 8;
    }

    // me's warning is complete; the last message stays.
    private static void Release(int word, int me)
    {
        Atomic.CompareExchange(word, 0, me << 2 | WARNING);
    }

    /// <summary>A box from the top of the screen; 0 = there is none to draw on
    /// (Put still goes to COM1 with Mirror). A fault while drawing it does not come
    /// here again. A warning another CPU draws just now does not keep it off the
    /// screen (it did, the message went to COM1 alone): it draws at
    /// most the character it is in; the rest goes to COM1.</summary>
    public static int Begin()
    {
        if (font == null || Claim(DrawWord(), Owner(), LAST) == 0)
            return 0;
        long k = Process.KernelTables();
        if (k != 0 && M12.Arch.Common.X64.ReadCR3() != k)
            M12.Arch.Common.X64.WriteCR3(k);                     // this CPU does not go back to its process
        col[LAST] = 0;
        row[LAST] = 0;
        return 1;
    }

    /// <summary>Begin for a CPU that goes on after it (Lockup's warning): its
    /// page tables stay, so only a framebuffer they map (the identity map).</summary>
    public static int BeginHere()
    {
        if (font == null || high != 0 || Claim(DrawWord(), Owner(), WARNING) == 0)
            return 0;
        col[WARNING] = 0;
        row[WARNING] = 0;
        return 1;
    }

    public static void Mirror(int on)
    {
        mirror = on;
    }

    /// <summary>The box is complete.</summary>
    public static void End()
    {
        M12.Arch.Common.X64.StoreFence();                        // (write-combined)
        Release(DrawWord(), Owner());
    }

    public static void Put(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            PutChar(s[i]);
            i = i + 1;
        }
    }

    public static void PutInt(long v)
    {
        if (v < 0)
        {
            PutChar('-');
            v = -v;
        }
        if (v >= 10)
            PutInt(v / 10);
        PutChar((int)('0' + v % 10));
    }

    public static void PutHex(long v)
    {
        int n = (v >> 32) != 0 ? 60 : 28;
        while (n >= 0)
        {
            int d = (int)((v >> n) & 15);
            PutChar(d < 10 ? '0' + d : 'A' + d - 10);
            n = n - 4;
        }
    }

    /// <summary>The rest of the line in the box's colour; the next one.</summary>
    public static void NewLine()
    {
        if (mirror != 0)
        {
            Serial(13);
            Serial(10);
        }
        int k = KindOf(DrawWord(), Owner());
        if (k == 0)
            return;
        while (col[k] < cols)
        {
            Glyph(' ', col[k], row[k]);
            col[k] = col[k] + 1;
        }
        col[k] = 0;
        row[k] = row[k] + 1;
    }

    private static void PutChar(int c)
    {
        if (c < 32 || c > 126)
            c = '?';
        if (mirror != 0)
            Serial(c);
        int k = KindOf(DrawWord(), Owner());
        if (k == 0)
            return;
        if (col[k] >= cols)
        {
            col[k] = 0;
            row[k] = row[k] + 1;
        }
        Glyph(c, col[k], row[k]);
        col[k] = col[k] + 1;
    }

    // COM1, waited for a short time only (a computer without one, or one whose
    // port never gets ready)
    private static void Serial(int c)
    {
        int guard = 0;
        while ((M12.Arch.Common.X64.InB(0x3FD) & 0x20) == 0 && guard < 10000)
            guard = guard + 1;
        M12.Arch.Common.X64.OutB(0x3F8, c);
    }

    private static void Glyph(int c, int x0, int y0)
    {
        if (y0 >= rows)
            return;
        long line = Multiboot.FbAddr + (long)y0 * M12.CoreLib.ConsoleFont.Height * scale * Multiboot.FbPitch
            + (long)x0 * M12.CoreLib.ConsoleFont.Width * scale * 4;
        int y = 0;
        while (y < M12.CoreLib.ConsoleFont.Height * scale)
        {
            int bits = font[c * M12.CoreLib.ConsoleFont.Height + y / scale];
            // (no pointer: the compiler's conv.u keeps 32 bits of an address, and
            // a framebuffer may be past 4 GB)
            long p = line;
            int x = 0;
            while (x < M12.CoreLib.ConsoleFont.Width * scale)
            {
                int v = (bits & (0x80 >> (x / scale))) != 0 ? ink : paper;
                Memory.WriteU32(p, v);
                p = p + 4;
                x = x + 1;
            }
            line = line + Multiboot.FbPitch;
            y = y + 1;
        }
    }

    private static int Pixel(int r, int g, int b)
    {
        return Channel(r, Multiboot.FbRedPos, Multiboot.FbRedSize)
            | Channel(g, Multiboot.FbGreenPos, Multiboot.FbGreenSize)
            | Channel(b, Multiboot.FbBluePos, Multiboot.FbBlueSize);
    }

    // 0..255 scaled to a channel of size bits at pos (0: not one of a pixel's 32)
    private static int Channel(int v, int pos, int size)
    {
        if (pos < 0 || size < 1 || pos + size > 32)
            return 0;
        long max = (1L << size) - 1;
        return (int)((v * max + 127) / 255 << pos);
    }
}
