namespace M12.User;

/// <summary>
/// keyboard.elf (DRV/KEYBOARD.ELF) - the USB keyboard driver, in user space
/// (microkernel): an xHCI host controller and the first boot-protocol
/// keyboard on it - the controller is DRV/XHCI.ELF (Drivers/xHCI.cs), this
/// is the class driver: it subscribes to the reports there (UsbMsg). The
/// kernel keeps no keyboard code. The
/// PS/2 keyboard (IRQ1, ports 0x60/0x64) is not driven: a PC
/// keyboard today is USB, PS/2 only an emulation by the firmware. The
/// screen is a separate driver: fb.elf (Drivers/Framebuffer.cs).
///
/// Each 8-byte boot report (modifiers, up to 6 key usages) is compared with
/// the one before: what was pressed or released becomes PS/2 scancodes
/// (set 1, UsageToSet1) and goes through the same translation as before
/// (Shift, Ctrl, Caps Lock, Num Lock, keypad, the arrows as ANSI
/// sequences). A USB keyboard does not repeat a held key itself: Repeat
/// does, after 500 ms, every 33 ms. The LEDs: XHCI.ELF sends an output report.
/// Keys go to the Input Manager
/// (input.elf), which routes them to the focused program (normally the
/// shell). The Caps/Num Lock state is published as console info
/// (CONINFO_CAPS / CONINFO_NUM - the kernel lets the USB host's owner set
/// those two), which is what Console.CapsLock / NumberLock read.
///
/// Init protocol: announces 0x4B0000FF ('K') to Init at once, then waits for
/// Init's 0x4B000000 | inputPort with the Input Manager's port; then it
/// looks for the USB controller (the PCI manager, which Init starts next,
/// lists it). The port is learned once: if the Input Manager restarts, Init
/// kills this driver and respawns it.
/// </summary>
public static class Keyboard
{
    private const int RepeatDelayMs = 500;
    private const int RepeatEveryMs = 33;

    private static int inputPort = -1;
    private static int[] prevKeys;     // the last report's 6 key usages
    private static int prevMods;       // and its modifier bits
    private static int held;           // the usage repeating (0 none), its scancode, since when
    private static int heldCode;
    private static long heldSince;
    private static long lastRepeat;
    private static int ledsDirty;      // the LEDs to send (not from inside a report)
    private static int shift;
    private static int ctrl;           // either Ctrl key held: letters become control bytes (Ctrl-C = 3, Ctrl-Z = 26)
    private static int caps;
    private static int num;
    private static int e0;
    private static nint pend;           // keys the input port refused (ring)
    private static int pendHead;
    private static int pendCount;
    private static nint sb;
    private static int xhciPid = -1;   // DRV/XHCI.ELF (Init's DriverPid message)
    private static int[] rep;          // the report being received: modifiers, then the 6 keys

    public static void Main()
    {
        sb = Heap.Alloc(8);
        pend = Heap.Alloc(64);
        prevKeys = new int[6];
        rep = new int[7];
        if (pend == 0 || sb == 0)
            Sys.Exit();                        // Init sees the exit (reaps the pid) and reports it
        num = 1;

        // Init: our announce, then the Input Manager's port and XHCI.ELF's
        // pid - then the subscription to the keyboard's reports there
        // (Protocol/UsbProtocol.cs)
        Announce(0x4B0000FF);
        WaitForInputPort();
        Subscribe();
        Publish();

        while (true)
        {
            // a held key repeats: look every 10 ms; else wait for a message
            if (held != 0)
            {
                Sys.Sleep(10);
                Messages(0);
            }
            else
                Messages(1);
            Repeat();
            if (ledsDirty != 0 && xhciPid > 0)
            {
                ledsDirty = 0;
                int leds = 0;
                if (num != 0) leds = leds | 1;
                if (caps != 0) leds = leds | 2;
                Sys.Send(xhciPid, UsbMsg.Leds | leds);
            }
            FlushKeys();
            // The input queue was full: retry for a while instead of only on
            // the next key (no other event wakes this process).
            int spins = 0;
            while (pendCount > 0 && spins < 64)
            {
                Sys.Yield();
                FlushKeys();
                spins = spins + 1;
            }
        }
    }

    private static void Publish()
    {
        Sys.ConsoleOp(Sys.CON_INFO_SET, Sys.CONINFO_CAPS, caps);
        Sys.ConsoleOp(Sys.CON_INFO_SET, Sys.CONINFO_NUM, num);
    }

    // ---- XHCI.ELF's messages ----

    private static void Subscribe()
    {
        int tries = 0;
        while (xhciPid > 0 && tries < 1000 && Sys.Send(xhciPid, UsbMsg.SubscribeKeyboard) < 0)
        {
            Sys.Yield();
            tries = tries + 1;
        }
    }

    // the mailbox: XHCI.ELF's reports (three messages each), Init's
    // messages; block 1 = wait for the first one
    private static void Messages(int block)
    {
        int flags = block != 0 ? 0 : M12.Abi.SyscallABI.RECV_NOWAIT;
        while (true)
        {
            int m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV, sb, flags, 0);
            if (m == -1)
                return;                       // empty (or a signal)
            flags = M12.Abi.SyscallABI.RECV_NOWAIT;
            int from = PeekWord(sb);
            int tag = UsbMsg.Tag(m);
            if (from == xhciPid && tag == UsbMsg.Report0)
            {
                rep[0] = (m >> 16) & 255;
                rep[1] = (m >> 8) & 255;
                rep[2] = m & 255;
            }
            else if (from == xhciPid && tag == UsbMsg.Report1)
            {
                rep[3] = (m >> 16) & 255;
                rep[4] = (m >> 8) & 255;
                rep[5] = m & 255;
            }
            else if (from == xhciPid && tag == UsbMsg.Report2)
            {
                rep[6] = (m >> 16) & 255;
                OnReport();
            }
            else if (from == xhciPid && (m & unchecked((int)0xFFFF0000)) == UsbMsg.Ready)
                SetLeds();                    // the keyboard is there: its LEDs as the state is
            else if (tag == UsbMsg.DriverPid && from == Sys.GetPpid())
            {
                xhciPid = m & 0xFFFFFF;       // a new XHCI.ELF: subscribe there
                Subscribe();
            }
        }
    }

    private static int PeekWord(nint addr)
    {
        return Sys.UserProbeRead(addr);
    }

    // ---- USB boot reports -> PS/2 scancode set 1 ----

    /// <summary>One boot report (rep: the modifiers, then the 6 keys held).
    /// What changed since the last one becomes scancodes: modifiers first,
    /// then releases, then presses.</summary>
    private static void OnReport()
    {
        if (rep[1] == 1)
            return;                           // phantom state (too many keys): nothing reliable
        int mods = rep[0];
        int b = 0;
        while (b < 8)
        {
            int was = (prevMods >> b) & 1;
            int now = (mods >> b) & 1;
            if (was != now)
                Emit(ModCode(b), now);
            b = b + 1;
        }
        prevMods = mods;
        int i = 0;
        while (i < 6)
        {
            int k = prevKeys[i];
            if (k > 3 && InReport(k) == 0)
            {
                Emit(UsageToSet1(k), 0);
                if (k == held)
                    held = 0;
            }
            i = i + 1;
        }
        i = 0;
        while (i < 6)
        {
            int k = rep[1 + i];
            if (k > 3 && InPrev(k) == 0)
            {
                int code = UsageToSet1(k);
                Emit(code, 1);
                // a key that types repeats while held (not the lock keys)
                if (code != 0 && k != 0x39 && k != 0x53 && k != 0x47)
                {
                    held = k;
                    heldCode = code;
                    heldSince = Sys.Uptime();
                    lastRepeat = heldSince;
                }
            }
            i = i + 1;
        }
        i = 0;
        while (i < 6)
        {
            prevKeys[i] = rep[1 + i];
            i = i + 1;
        }
    }

    private static int InReport(int k)
    {
        int i = 0;
        while (i < 6)
        {
            if (rep[1 + i] == k)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    private static int InPrev(int k)
    {
        int i = 0;
        while (i < 6)
        {
            if (prevKeys[i] == k)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    // a scancode (0x100: E0-prefixed) as a make (down 1) or break
    private static void Emit(int code, int down)
    {
        if (code == 0)
            return;
        if ((code & 0x100) != 0)
            Scancode(0xE0);
        Scancode(down != 0 ? (code & 0x7F) : ((code & 0x7F) | 0x80));
    }

    // the held key again, as PS/2 typematic would: after RepeatDelayMs,
    // every RepeatEveryMs
    private static void Repeat()
    {
        if (held == 0)
            return;
        long now = Sys.Uptime();
        if (now - heldSince < RepeatDelayMs || now - lastRepeat < RepeatEveryMs)
            return;
        lastRepeat = now;
        Emit(heldCode, 1);
    }

    // modifier bit b: LCtrl, LShift, LAlt, LGUI, RCtrl, RShift, RAlt, RGUI
    private static int ModCode(int b)
    {
        if (b == 0) return 0x1D;
        if (b == 1) return 0x2A;
        if (b == 2) return 0x38;
        if (b == 3) return 0x15B;
        if (b == 4) return 0x11D;
        if (b == 5) return 0x36;
        if (b == 6) return 0x138;
        return 0x15C;
    }

    // HID keyboard usage (page 7) -> set 1 make code; 0x100 = E0 prefix; 0 = none
    private static int UsageToSet1(int u)
    {
        if (u >= 0x04 && u <= 0x1D)            // a .. z
            return Hex("1E302E2012212223172425263231181910131F14162F112D152C", u - 0x04);
        if (u >= 0x1E && u <= 0x27)            // 1 .. 9, 0
            return u - 0x1E + 0x02;
        if (u >= 0x28 && u <= 0x38)            // Enter Esc Backspace Tab Space - = [ ] \ # ; ' ` , . /
            return Hex("1C010E0F390C0D1A1B2B2B272829333435", u - 0x28);
        if (u == 0x39) return 0x3A;            // Caps Lock
        if (u >= 0x3A && u <= 0x43)            // F1 .. F10
            return u - 0x3A + 0x3B;
        if (u == 0x44) return 0x57;            // F11
        if (u == 0x45) return 0x58;            // F12
        if (u == 0x47) return 0x46;            // Scroll Lock
        if (u >= 0x49 && u <= 0x52)            // Insert Home PgUp Delete End PgDn Right Left Down Up
            return 0x100 | Pick("RGISOQMKPH", u - 0x49);
        if (u == 0x53) return 0x45;            // Num Lock
        if (u == 0x54) return 0x135;           // keypad /
        if (u == 0x55) return 0x37;            // keypad *
        if (u == 0x56) return 0x4A;            // keypad -
        if (u == 0x57) return 0x4E;            // keypad +
        if (u == 0x58) return 0x11C;           // keypad Enter
        if (u >= 0x59 && u <= 0x63)            // keypad 1 .. 9, 0, .
            return Pick("OPQKLMGHIRS", u - 0x59);
        if (u == 0x64) return 0x56;            // the key left of Z (ISO)
        return 0;
    }

    private static void Scancode(int sc)
    {
        if (sc == 0xE0)
        {
            e0 = 1;
            return;
        }
        if ((sc & 0x80) != 0)                 // release
        {
            int r = sc & 0x7F;
            if (r == 0x2A || r == 0x36)
                shift = 0;
            if (r == 0x1D)
                ctrl = 0;                     // left Ctrl, or right Ctrl (E0 1D)
            e0 = 0;
            return;
        }
        if (sc == 0x2A || sc == 0x36)
        {
            shift = 1;
            return;
        }
        if (sc == 0x1D)
        {
            ctrl = 1;
            e0 = 0;
            return;
        }
        if (sc == 0x3A && e0 == 0)            // Caps Lock
        {
            caps = 1 - caps;
            SetLeds();
            Publish();
            return;
        }
        if (sc == 0x45 && e0 == 0)            // Num Lock
        {
            num = 1 - num;
            SetLeds();
            Publish();
            return;
        }
        if (e0 != 0)
        {
            e0 = 0;
            if (sc == 0x1C)
                Key(10);                     // keypad Enter
            else if (sc == 0x35)
                Key(47);                     // keypad /
            else if (Nav(sc) == 0)
                return;
            return;
        }
        int kp = Keypad(sc);
        if (kp != 0)
        {
            Key(kp);
            return;
        }
        if (sc >= 0x47 && sc <= 0x53)
        {
            Nav(sc);                          // keypad navigation with Num Lock off
            return;
        }
        int k = Translate(sc, shift);
        if (k == 0)
            return;
        if (caps != 0 && ((k >= 97 && k <= 122) || (k >= 65 && k <= 90)))
            k = k ^ 32;                       // Caps Lock flips letter case (Shift+Caps = lower)
        if (ctrl != 0 && ((k >= 97 && k <= 122) || (k >= 65 && k <= 90)))
            k = k & 31;                       // Ctrl-letter: the control byte
        Key(k);
    }

    private static int Keypad(int sc)
    {
        if (sc == 0x4A) return 45;
        if (sc == 0x4E) return 43;
        if (sc == 0x37) return 42;
        if (num == 0) return 0;
        if (sc == 0x47) return 55;
        if (sc == 0x48) return 56;
        if (sc == 0x49) return 57;
        if (sc == 0x4B) return 52;
        if (sc == 0x4C) return 53;
        if (sc == 0x4D) return 54;
        if (sc == 0x4F) return 49;
        if (sc == 0x50) return 50;
        if (sc == 0x51) return 51;
        if (sc == 0x52) return 48;
        if (sc == 0x53) return 46;
        return 0;
    }

    private static int Translate(int sc, int sh)
    {
        if (sc == 0x01) return 27;
        if (sc == 0x0E) return 8;
        if (sc == 0x0F) return 9;
        if (sc == 0x1C) return 10;
        if (sc == 0x39) return 32;
        if (sc >= 0x02 && sc <= 0x0D)
        {
            if (sh != 0) return Pick("!@#$%^&*()_+", sc - 0x02);
            return Pick("1234567890-=", sc - 0x02);
        }
        if (sc >= 0x10 && sc <= 0x1B)
        {
            if (sh != 0) return Pick("QWERTYUIOP{}", sc - 0x10);
            return Pick("qwertyuiop[]", sc - 0x10);
        }
        if (sc >= 0x1E && sc <= 0x29)
        {
            if (sh != 0) return Pick("ASDFGHJKL:\"~", sc - 0x1E);
            return Pick("asdfghjkl;'`", sc - 0x1E);
        }
        if (sc == 0x2B)
        {
            if (sh != 0) return 124;
            return 92;
        }
        if (sc >= 0x2C && sc <= 0x35)
        {
            if (sh != 0) return Pick("ZXCVBNM<>?", sc - 0x2C);
            return Pick("zxcvbnm,./", sc - 0x2C);
        }
        return 0;
    }

    private static int Pick(string table, int i)
    {
        return table[i];
    }

    // entry i of a table of two-digit hex numbers
    private static int Hex(string table, int i)
    {
        return HexDigit(Pick(table, i * 2)) * 16 + HexDigit(Pick(table, i * 2 + 1));
    }

    private static int HexDigit(int c)
    {
        if (c >= 48 && c <= 57)
            return c - 48;
        return c - 55;                        // A .. F
    }

    // the LEDs follow Caps / Num Lock: sent from the main loop (to XHCI.ELF
    // is a control transfer - not from inside a report's handling)
    private static void SetLeds()
    {
        ledsDirty = 1;
    }

    // ---- keys -> Input Manager ----

    /// <summary>The navigation keys (E0-prefixed, or the keypad with Num
    /// Lock off) as the ANSI sequences a terminal sends: arrows ESC [ A-D,
    /// Home ESC [ H, End ESC [ F, Delete ESC [ 3 ~. The terminal's line
    /// discipline (VFS: TtyManager) moves the edit cursor with them. 1 =
    /// sent.</summary>
    private static int Nav(int sc)
    {
        int f = 0;
        if (sc == 0x48) f = 65;               // Up
        if (sc == 0x50) f = 66;               // Down
        if (sc == 0x4D) f = 67;               // Right
        if (sc == 0x4B) f = 68;               // Left
        if (sc == 0x47) f = 72;               // Home
        if (sc == 0x4F) f = 70;               // End
        if (sc == 0x53)
        {
            Key(27);
            Key(91);
            Key(51);
            Key(126);                         // Delete: ESC [ 3 ~
            return 1;
        }
        if (f == 0)
            return 0;
        Key(27);
        Key(91);
        Key(f);
        return 1;
    }

    private static void Key(int k)
    {
        if (pendCount >= 64)
            return;                            // 64 undelivered keys: drop the newest
        PokeByte(pend + ((pendHead + pendCount) & 63), k);
        pendCount = pendCount + 1;
        FlushKeys();
    }

    private static void FlushKeys()
    {
        while (pendCount > 0 && inputPort >= 0)
        {
            if (Sys.PortSend(inputPort, PeekByte(pend + pendHead)) < 0)
                return;                        // queue full: retried later
            pendHead = (pendHead + 1) & 63;
            pendCount = pendCount - 1;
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

    // Init sends 0x4B000000 | inputPort ('K') once the Input Manager is up.
    // and Init's UsbMsg.DriverPid | XHCI.ELF's pid (0: there is none).
    // Only the parent's (Init's) messages count, anyone else's are dropped
    // (any sender's were taken - a process that knew this
    // pid could send both first: the keys to its own port, its own pid as
    // XHCI.ELF, then forged reports as typed keys)
    private static void WaitForInputPort()
    {
        int parent = Sys.GetPpid();
        while (inputPort < 0 || xhciPid < 0)
        {
            int m = Sys.Recv(sb);
            if (m < 0)
                Sys.Yield();
            else if (PeekWord(sb) != parent)
                continue;                      // not Init's: dropped
            else if (((m >> 24) & 255) == 0x4B)
                inputPort = m & 0xFFFF;
            else if (UsbMsg.Tag(m) == UsbMsg.DriverPid)
                xhciPid = m & 0xFFFFFF;
        }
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
