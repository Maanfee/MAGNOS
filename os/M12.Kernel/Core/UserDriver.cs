// Kernel side of user-space drivers (microkernel). The kernel keeps no
// device logic for these devices - only the minimum a ring-3 driver cannot
// do itself:
//   * interrupts      - none here: devices interrupt by message (MSI / MSI-X,
//                       Core/PCI.cs, X64/SMP/MSI.cs) - no line is bound by
//                       anyone.
//   * port I/O        - SYS_IOPORT, CAP_SYS_RAWIO, allow-listed ports only;
//                       no port is allow-listed any more.
//   * device memory   - SYS_MAP_DEVICE (VMA.MapDevice): the graphics
//                       framebuffer; the console's text page: SYS_CONSOLE
//                       CON_TEXT_PAGE.
//   * console stream  - SYS_WRITE / WRITECHAR / WRITEERR / CLEAR of a process
//                       whose stdout is not redirected no longer draw: the
//                       bytes go into this ring, and the console driver
//                       (fb.elf) drains it (SYS_CONSOLE read) and
//                       renders. Kernel text (Terminal, DebugMode) joins the
//                       same stream once a console is registered - one
//                       renderer, one cursor.
//   * console info    - a few ints the console driver publishes (cursor,
//                       size, rendered byte count; Caps/Num lock come from
//                       the keyboard driver, CAP_SYS_RAWIO) that any process can read
//                       (Console.GetCursorPosition etc.).
// Users: fb.elf (os/M12.User/Drivers/Framebuffer.cs: screen, console
// owner) and keyboard.elf (os/M12.User/Drivers/Keyboard.cs: the USB keyboard's
// class driver; the controller is xhci.elf, Drivers/xHCI.cs, through SYS_DEV).

namespace M12.Kernel;
using X64 = M12.Arch.Common.X64;

public static class UserDriver
{
    public const int NOTIFY_CONSOLE = M12.Abi.SyscallABI.NOTIFY_CONSOLE;     // console stream has bytes

    // SYS_CONSOLE ops
    public const int CON_REGISTER = M12.Abi.SyscallABI.CON_REGISTER;    // caller becomes the console driver
    public const int CON_READ = M12.Abi.SyscallABI.CON_READ;        // (buf, max) -> bytes drained
    public const int CON_INFO_GET = M12.Abi.SyscallABI.CON_INFO_GET;    // (key) -> value
    public const int CON_INFO_SET = M12.Abi.SyscallABI.CON_INFO_SET;    // (key, value) - console driver only (CAPS/NUM: the keyboard driver too, CAP_SYS_RAWIO)
    public const int CON_WRITTEN = M12.Abi.SyscallABI.CON_WRITTEN;     // total bytes ever accepted into the stream
    public const int CON_OWNER = M12.Abi.SyscallABI.CON_OWNER;       // pid of the console driver, -1 none
    public const int CON_PEEK = M12.Abi.SyscallABI.CON_PEEK;        // (cell) -> char | attr << 8 as rendered (diagnostic, read-only)
    public const int CON_FB = M12.Abi.SyscallABI.CON_FB;            // (FB_* field) -> the boot framebuffer's (Multiboot2 tag 8)
    public const int CON_FB_PEEK = M12.Abi.SyscallABI.CON_FB_PEEK;  // (byte offset) -> a dword of a graphics framebuffer (diagnostic, read-only)

    // a field of the boot framebuffer (CON_FB)
    private static int FbField(int f)
    {
        if (f == M12.Abi.SyscallABI.FB_TYPE) return Multiboot.FbType;
        if (f == M12.Abi.SyscallABI.FB_ADDR_LO) return (int)Multiboot.FbAddr;
        if (f == M12.Abi.SyscallABI.FB_ADDR_HI) return (int)(Multiboot.FbAddr >> 32);
        if (f == M12.Abi.SyscallABI.FB_PITCH) return Multiboot.FbPitch;
        if (f == M12.Abi.SyscallABI.FB_WIDTH) return Multiboot.FbWidth;
        if (f == M12.Abi.SyscallABI.FB_HEIGHT) return Multiboot.FbHeight;
        if (f == M12.Abi.SyscallABI.FB_BPP) return Multiboot.FbBpp;
        if (f == M12.Abi.SyscallABI.FB_RED_POS) return Multiboot.FbRedPos;
        if (f == M12.Abi.SyscallABI.FB_RED_SIZE) return Multiboot.FbRedSize;
        if (f == M12.Abi.SyscallABI.FB_GREEN_POS) return Multiboot.FbGreenPos;
        if (f == M12.Abi.SyscallABI.FB_GREEN_SIZE) return Multiboot.FbGreenSize;
        if (f == M12.Abi.SyscallABI.FB_BLUE_POS) return Multiboot.FbBluePos;
        if (f == M12.Abi.SyscallABI.FB_BLUE_SIZE) return Multiboot.FbBlueSize;
        return Capability.Fail(Capability.EINVAL);
    }

    public const int INFO_CURSOR_X = M12.Abi.SyscallABI.CONINFO_CURSOR_X;
    public const int INFO_CURSOR_Y = M12.Abi.SyscallABI.CONINFO_CURSOR_Y;
    public const int INFO_CAPS = M12.Abi.SyscallABI.CONINFO_CAPS;
    public const int INFO_NUM = M12.Abi.SyscallABI.CONINFO_NUM;
    public const int INFO_WIDTH = M12.Abi.SyscallABI.CONINFO_WIDTH;
    public const int INFO_HEIGHT = M12.Abi.SyscallABI.CONINFO_HEIGHT;
    public const int INFO_RENDERED = M12.Abi.SyscallABI.CONINFO_RENDERED;   // bytes of the stream rendered so far
    public const int INFO_COUNT = M12.Abi.SyscallABI.CONINFO_COUNT;

    private const int RingSize = 16384;

    // pid + 1 of the console driver; 0 = none. Stored +1 so the zero a static
    // field starts with means "no console" even before Initialize() - Terminal
    // asks ConsoleActive() from the very first boot message on.
    private static int consoleOwnerP1;
    private static byte[] ring;
    private static int ringHead;          // next write
    private static int ringTail;          // next read
    private static int ringCount;
    private static int written;           // bytes accepted (wraps; compared by difference)
    private static int[] info;

    public static void Initialize()
    {
        consoleOwnerP1 = 0;
        ring = new byte[RingSize];
        info = new int[INFO_COUNT];
        info[INFO_WIDTH] = TextPage.Cols;
        info[INFO_HEIGHT] = TextPage.Rows;
    }

    /// <summary>A value the user-space drivers published (INFO_*), for kernel diagnostics.</summary>
    public static int Info(int key)
    {
        if (info == null || key < 0 || key >= INFO_COUNT)
            return 0;
        return info[key];
    }

    public static int ConsoleActive()
    {
        if (consoleOwnerP1 != 0)
            return 1;
        return 0;
    }

    // ---- teardown (Process.RemoveFromAllWaitQueues) ----

    public static void ForgetProcess(int pid)
    {
        if (ring == null)
            return;
        // its devices: bus mastering off before its DMA memory is freed
        PCI.ForgetProcess(pid);
        if (consoleOwnerP1 == pid + 1)
            consoleOwnerP1 = 0;          // Terminal falls back to drawing itself
        Process.ForgetNotify(pid);
    }

    // ---- IRQs ----

    /// <summary>SYS_IRQ_BIND: no line is user-ownable. The ISA lines went with
    /// the PS/2 keyboard; the PCI lines (INTx, DEV_IRQ_BIND) are never used:
    /// devices interrupt by message only (MSI / MSI-X, Core/PCI.cs),
    /// else they are polled. EINVAL.</summary>
    public static int IrqBind(int irq)
    {
        return Capability.Fail(Capability.EINVAL);
    }

    // ---- port I/O ----

    // No port is user-accessible any more: the last ones, the VGA CRTC
    // (0x3D4 / 0x3D5, the text-mode cursor) and DAC (0x3C8 / 0x3C9, the
    // text-mode palette), went with VGA text mode;
    // the keyboard's with PS/2, the disk's with ATA.
    // SYS_IOPORT stays: EPERM for every port.
    private static int PortAllowed(int port)
    {
        return 0;
    }

    /// <summary>SYS_IOPORT: op 0 = in byte, 1 = out byte.</summary>
    public static int PortIo(int op, int port, int value)
    {
        if (PortAllowed(port) == 0)
            return Capability.Fail(Capability.EPERM);
        if (op == 0)
            return X64.InB(port) & 255;
        if (op == 1)
        {
            X64.OutB(port, value & 255);
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    // ---- console stream ----

    private static void Put(int b)
    {
        X64.OutB(0x3F8, b);         // COM1 mirror of the whole console stream (debug log)
        ring[ringHead] = (byte)b;
        ringHead = ringHead + 1;
        if (ringHead >= RingSize)
            ringHead = 0;
        ringCount = ringCount + 1;
        written = written + 1;
    }

    private static void Kick()
    {
        if (consoleOwnerP1 != 0 && ringCount > 0)
            Process.Notify(consoleOwnerP1 - 1, NOTIFY_CONSOLE);
    }

    /// <summary>
    /// Bytes of a user NUL-terminated string (already validated) into the
    /// stream. Returns how many were taken: with a console attached a full
    /// ring takes fewer (the user stub yields and retries the rest -
    /// backpressure); with no console yet (early boot) excess bytes are
    /// dropped instead, so nothing can wait forever on a missing reader.
    /// </summary>
    public static int WriteUserString(long ptr)
    {
        int flags = X64.SaveFlagsAndCli();
        int n = 0;
        // ptr was validated as a C string by the dispatcher (PTR_CSTRING);
        // UserCopy re-checks each byte's page, a failed read (-1) ends it.
        int c = UserCopy.ReadU8FromUser(ptr);
        while (c > 0)
        {
            if (ringCount < RingSize)
            {
                Put(c);
                n = n + 1;
                c = UserCopy.ReadU8FromUser(ptr + n);
            }
            else if (consoleOwnerP1 != 0)
                c = 0;                      // full: stop here, the caller retries the rest
            else
            {
                while (UserCopy.ReadU8FromUser(ptr + n) > 0)
                    n = n + 1;              // no console yet: drop the rest, report it consumed
                c = 0;
            }
        }
        Kick();
        X64.RestoreFlags(flags);
        return n;
    }

    /// <summary>One byte; returns 1 if taken, 0 if the ring is full (retry).</summary>
    public static int WriteByte(int b)
    {
        int flags = X64.SaveFlagsAndCli();
        int r = 1;
        if (ringCount < RingSize)
            Put(b & 255);
        else if (consoleOwnerP1 != 0)
            r = 0;
        Kick();
        X64.RestoreFlags(flags);
        return r;
    }

    /// <summary>Kernel text (Terminal): never blocks - dropped when full.</summary>
    public static void WriteKernelByte(int b)
    {
        int flags = X64.SaveFlagsAndCli();
        if (ringCount < RingSize)
            Put(b & 255);
        X64.RestoreFlags(flags);
    }

    public static void KernelFlush()
    {
        int flags = X64.SaveFlagsAndCli();
        Kick();
        X64.RestoreFlags(flags);
    }

    public static long Console(int op, int a2, int a3, long a2w)
    {
        int self = Process.GetCurrentId();
        if (op == CON_INFO_GET)
        {
            if (a2 < 0 || a2 >= INFO_COUNT)
                return Capability.Fail(Capability.EINVAL);
            return info[a2];
        }
        if (op == CON_WRITTEN)
            return written;
        if (op == CON_OWNER)
            return consoleOwnerP1 - 1;
        if (op == CON_PEEK)
        {
            if (a2 < 0 || a2 >= TextPage.Cols * TextPage.Rows)
                return Capability.Fail(Capability.EINVAL);
            long addr = TextPage.TextBase + (long)a2 * 2;
            return (Memory.ReadU32(addr & -4L) >> (int)((addr & 2) * 8)) & 65535;
        }
        if (op == CON_FB)
            return FbField(a2);
        if (op == M12.Abi.SyscallABI.CON_GFX_STATS)
        {
            // the screen driver's drawing figures (the text page's tail, as the cursor)
            if (TextPage.Graphics == 0 || a2 < 0 || a2 > 3)
                return Capability.Fail(Capability.EINVAL);
            return Memory.ReadU32(TextPage.TextBase + M12.Abi.SyscallABI.CON_GFX_STATS_AT + a2 * 4);
        }
        if (op == CON_FB_PEEK)
        {
            // a dword of a graphics framebuffer (read-only, as CON_PEEK)
            long size = (long)Multiboot.FbPitch * Multiboot.FbHeight;
            if (TextPage.Graphics == 0 || a2 < 0 || (a2 & 3) != 0 || a2 + 4L > size)
                return Capability.Fail(Capability.EINVAL);
            // through the kernel's own page tables: a framebuffer below 1 GB
            // lies inside the caller's user windows (`test fb`
            // on one at 0x3E7DD000 stopped the kernel)
            long was = Process.EnterKernelTables();
            int px = Memory.ReadU32(Multiboot.FbAddr + a2);
            Process.LeaveKernelTables(was);
            return px;
        }
        // everything else is the console driver's own business
        if (Capability.Has(self, Capability.CAP_SYS_RAWIO) == 0)
            return Capability.Fail(Capability.EPERM);
        // The text page into the caller (the screen driver maps it
        // before it registers): a PROT_DEVICE row - never freed, not inherited
        // by fork (VmaDevice.cs). Its user address.
        if (op == M12.Abi.SyscallABI.CON_TEXT_PAGE)
            return VMA.MapDeviceRange(TextPage.TextBase, M12.Abi.SyscallABI.CON_TEXT_PAGES * Memory.FrameSize, 0);
        if (op == CON_REGISTER)
        {
            if (consoleOwnerP1 != 0 && consoleOwnerP1 != self + 1)
                return Capability.Fail(Capability.EBUSY);
            consoleOwnerP1 = self + 1;
            int flags = X64.SaveFlagsAndCli();
            Kick();
            X64.RestoreFlags(flags);
            return 0;
        }
        // The keyboard driver (keyboard.elf, CAP_SYS_RAWIO from Init - a USB
        // class driver: the controller is XHCI.ELF's) is not the console
        // owner but publishes the lock-key state: Caps/Num only.
        if (op == CON_INFO_SET && (a2 == INFO_CAPS || a2 == INFO_NUM) && Capability.Has(self, Capability.CAP_SYS_RAWIO) != 0)
        {
            info[a2] = a3;
            return 0;
        }
        if (self + 1 != consoleOwnerP1)
            return Capability.Fail(Capability.EPERM);
        if (op == CON_READ)
            return Drain(a2w, a3);                // the buffer whole (Heap.Alloc: the high window)
        if (op == CON_INFO_SET)
        {
            if (a2 < 0 || a2 >= INFO_COUNT)
                return Capability.Fail(Capability.EINVAL);
            info[a2] = a3;
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    private static int Drain(long buf, int max)
    {
        if (max <= 0)
            return 0;
        if (UserAccess.IsValidUserBufferForWrite(buf, max) == 0)
            return Capability.Fail(Capability.EFAULT);
        int flags = X64.SaveFlagsAndCli();
        int n = 0;
        while (n < max && ringCount > 0)
        {
            // Range validated (ForWrite) above; stop rather than drop a byte
            // if a page somehow became unwritable.
            if (UserCopy.WriteU8ToUser(buf + n, ring[ringTail]) != UserCopy.OK)
                break;
            ringTail = ringTail + 1;
            if (ringTail >= RingSize)
                ringTail = 0;
            ringCount = ringCount - 1;
            n = n + 1;
        }
        X64.RestoreFlags(flags);
        return n;
    }
}
