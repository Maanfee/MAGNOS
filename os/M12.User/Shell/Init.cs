namespace M12.User;

/// <summary>
/// PID 1 from boot module 0 (user.elf). Real multi-ELF: every other program is
/// Sys.Exec from FAT BIN/*.ELF (POSIX-like /bin/* on 8.3 volume).
///
/// Light supervisor: FB (the screen)/Input/Keyboard/Shell are each tracked by
/// pid. If Sys.Wait(-1) reaps one of them, Init respawns it and re-wires
/// whatever depended on it - the same SpawnX() helper used at boot is
/// reused for the respawn, so there is only one wiring path to test.
///
/// The two device drivers live in DEV/: fb.elf (screen, console
/// stream; announces 0x430000FF) and keyboard.elf (IRQ1, keys; announces
/// 0x4B0000FF, then gets 0x4B000000 | inputPort from Init). Both get
/// CAP_SYS_RAWIO. Input hands Init a fresh port on every spawn;
/// Shell only ever learns a port once at its own startup and has
/// no live-update channel (its mailbox is busy reading keystrokes), so
/// whenever a port it depends on changes, the running shell is killed
/// and a fresh one is spawned with the current ports - never patched in
/// place. Keyboard has the same one-shot limitation for its input port,
/// so an Input Manager respawn takes Keyboard down and back up too.
/// Nothing depends on FB: it is just respawned.
/// </summary>
public static class Init
{
    private static int fbPid = -1;
    private static int keyboardPid = -1;
    private static int xhciPid = -1;       // DRV/XHCI.ELF: the USB host controller (the keyboard's)
    private static int inputPid = -1;
    private static int shellPid = -1;

    private static int consolePort = -1;
    private static int inputPort = -1;
    private static int ttyMaster = -1;

    private static nint sb; // shared 4-byte outSender buffer for Sys.Recv

    public static void Main()
    {
        Console.Clear();
        Console.WriteLine("init: multi-elf rootfs");
        // every "now" of the kernel is the TSC (Core/SMP/Clock.cs)
        if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 165, 0) == 0)
            Console.WriteLine("init: this CPU does not promise a constant TSC rate (CPUID 80000007h) - times may drift");
        sb = Heap.Alloc(4);

        RootProbe();
        SpawnFb();
        SpawnInput();
        LearnXhci();
        SpawnKeyboard();
        WireKeyboardInput();
        SpawnPci();
        shellPid = SpawnShell();

        while (true)
        {
            int w = Sys.Wait(-1);
            if (w < 0)
            {
                Sys.Yield();
                continue;
            }

            Console.Write("init: reaped pid=");
            Console.WriteLine(w);

            if (w == shellPid)
            {
                Console.WriteLine("init: shell gone, respawning");
                shellPid = SpawnShell();
            }
            else if (w == inputPid)
            {
                Console.WriteLine("init: input gone, respawning");
                SpawnInput();
                // keyboard.elf and the shell each learned the old input
                // port once and never re-check - both must come back fresh:
                // the keyboard through its own reap/respawn just below (or
                // right here if there is none to kill).
                if (keyboardPid >= 0)
                    Sys.Kill(keyboardPid);
                else
                {
                    SpawnKeyboard();
                    WireKeyboardInput();
                }
                if (shellPid >= 0)
                    Sys.Kill(shellPid);
                shellPid = SpawnShell();
            }
            else if (w == xhciPid)
            {
                // the keyboard learns the new controller driver and
                // subscribes to it again (Protocol/UsbProtocol.cs)
                Console.WriteLine("init: xhci gone, respawning");
                RestartXhci();
                AuthorizeKeyboard();
                if (keyboardPid >= 0)
                    Sys.Send(keyboardPid, (UsbMsg.DriverPid << 24) | (xhciPid > 0 ? xhciPid : 0));
            }
            else if (w == keyboardPid)
            {
                // Only the keyboard needs the input port.
                Console.WriteLine("init: keyboard gone, respawning");
                SpawnKeyboard();
                WireKeyboardInput();
            }
            else if (w == fbPid)
            {
                // Nothing depends on the screen driver (programs print
                // through stdout and the kernel's console stream).
                Console.WriteLine("init: fb gone, respawning");
                SpawnFb();
            }
        }
    }

    private static void SpawnFb()
    {
        int c = Sys.Exec("DRV/FB.ELF");
        // A hardware driver (the text page, the framebuffer, the console stream): one
        // of the two programs Init makes privileged - CAP_SYS_RAWIO only,
        // not root.
        if (c >= 0)
            Sys.CapGrant(c, Sys.CAP_SYS_RAWIO);
        Console.Write("init: fb pid=");
        Console.WriteLine(c);
        fbPid = c;
        if (c < 0)
            return;
        // no announce in time: no console port (-1), never a made-up one
        consolePort = WaitForTag(0x43, AnnounceMs, c);
        if (consolePort < 0)
            Console.WriteLine("init: fb did not announce - no console port");
        else
        {
            Console.Write("init: fb port=");
            Console.WriteLine(consolePort);
        }
    }

    // DRV/XHCI.ELF: the USB host controller driver - a boot module (SVC_USB)
    // the kernel starts at boot, Init's child (the USB disk
    // can hold the volume, so the driver cannot be a file on it). It announces
    // itself (UsbMsg.Announce - not needed: the kernel started it before Init
    // ran, or SVC_RESTART just did). Its pid comes from the kernel (SVC_PID of
    // SVC_USB, open to Init), never from a message: anyone may send Init one,
    // and Init tells the keyboard whom to subscribe to (the
    // announce's sender was taken - a forged announce won the keyboard).
    private static void LearnXhci()
    {
        int tries = 0;
        xhciPid = -1;
        while (xhciPid < 0 && tries < 64)
        {
            int p = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_PID, M12.Abi.SyscallABI.SVC_USB, 0);
            if (p > 0)
                xhciPid = p;
            else
                Sys.Yield();
            tries = tries + 1;
        }
        Console.Write("init: xhci pid=");
        Console.WriteLine(xhciPid);
        if (xhciPid < 0)
            Console.WriteLine("init: no xhci driver");
    }

    // reaped: started again (SVC_RESTART of SVC_USB is open to Init only while
    // no instance lives - when a client restarted it already, nothing), then
    // its announce
    private static void RestartXhci()
    {
        Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_RESTART, M12.Abi.SyscallABI.SVC_USB, 0);
        LearnXhci();
    }

    private static void SpawnKeyboard()
    {
        int k = Sys.Exec("DRV/KEYBOARD.ELF");
        // A hardware driver (keyboard ports, IRQ1): CAP_SYS_RAWIO only.
        if (k >= 0)
            Sys.CapGrant(k, Sys.CAP_SYS_RAWIO);
        Console.Write("init: keyboard pid=");
        Console.WriteLine(k);
        keyboardPid = k;
        if (k < 0)
            return;
        if (WaitForTag(0x4B, AnnounceMs, k) >= 0)
            Console.WriteLine("init: keyboard up");
        else
            Console.WriteLine("init: keyboard did not announce");
    }

    // The PCI manager (Drivers/PCIManager.cs): lists the PCI devices with
    // the kernel and starts their drivers (the network service) - before
    // the shell. CAP_SYS_RAWIO only, like the other hardware programs.
    private static void SpawnPci()
    {
        int p = Sys.Exec("DRV/PCI.ELF");
        if (p >= 0)
            Sys.CapGrant(p, Sys.CAP_SYS_RAWIO);
        Console.Write("init: pci pid=");
        Console.WriteLine(p);
        if (p < 0)
            return;
        // the devices' drivers (the network service) are up before the
        // shell: the manager announces 'P' once it started them
        if (WaitForTag(0x50, PciAnnounceMs, p) >= 0)
            Console.WriteLine("init: pci up");
        else
            Console.WriteLine("init: pci did not announce");
    }

    private static void SpawnInput()
    {
        // The console terminal's master side (docs/EN/TTY.md): Init holds it
        // for good (fd 10 - the console never hangs up when the input service
        // is respawned) and hands a share to the input service, which types
        // the keys into it.
        if (ttyMaster < 0)
        {
            int m = Sys.Open("/DEV/TTYM0", 2);
            if (m >= 0)
            {
                Sys.Dup2(m, 10);
                Sys.Close(m);
                ttyMaster = 10;
            }
        }
        if (ttyMaster >= 0)
            Sys.SetPendingShare(ttyMaster);
        int im = Sys.Exec("SRV/INPUT.ELF");
        if (im < 0 && ttyMaster >= 0)
            Sys.SetPendingShare(-1);
        Console.Write("init: input pid=");
        Console.WriteLine(im);
        inputPid = im;
        if (im < 0)
            return;
        // no announce in time: no input port (-1) - the keyboard and the
        // shell are not wired to a made-up one (it was 2)
        inputPort = WaitForTag(0x49, AnnounceMs, im);
        if (inputPort < 0)
            Console.WriteLine("init: input did not announce - no input port, keys not wired");
        else
        {
            Console.Write("init: input port=");
            Console.WriteLine(inputPort);
        }
    }

    /// <summary>
    /// keyboard.elf drives the keyboard (the kernel does not) and feeds
    /// keys into the Input Manager's queue: hand it that port once it exists
    /// (0x4B000000 | port, 'K').
    /// </summary>
    // XHCI.ELF learns which process may subscribe to the keyboard - before
    // that process learns XHCI.ELF's pid, so this is first in its mailbox
    private static void AuthorizeKeyboard()
    {
        int tries = 0;
        while (xhciPid > 0 && keyboardPid > 0 && tries < 64 && Sys.Send(xhciPid, (UsbMsg.KeyboardPid << 24) | keyboardPid) < 0)
        {
            Sys.Yield();
            tries = tries + 1;
        }
    }

    private static void WireKeyboardInput()
    {
        if (keyboardPid < 0 || inputPort < 0)
            return;
        AuthorizeKeyboard();
        // the Input Manager takes key bytes only from the producer Init names
        // (InputManager: SET_PRODUCER) - named before the keyboard learns the
        // port, so its first key is not dropped
        int tries = 0;
        while (tries < 64 && Sys.PortSend(inputPort, 0x4B000000 | (keyboardPid & 0xFFFFFF)) < 0)
        {
            Sys.Yield();
            tries = tries + 1;
        }
        tries = 0;
        while (tries < 64 && Sys.Send(keyboardPid, (UsbMsg.DriverPid << 24) | (xhciPid > 0 ? xhciPid : 0)) < 0)
        {
            Sys.Yield();
            tries = tries + 1;
        }
        tries = 0;
        while (tries < 64)
        {
            if (Sys.Send(keyboardPid, 0x4B000000 | (inputPort & 0xFFFF)) >= 0)
                break;
            Sys.Yield();
            tries = tries + 1;
        }
        Console.WriteLine("init: keyboard->input wired");
    }

    /// <summary>
    /// Exec a fresh shell and wire it up with the CURRENT console/input
    /// ports: console port map over its mailbox, then register it as
    /// the Input Manager's consumer via a control word on the shared
    /// input port. Called at boot and again any time Init reaps a dead
    /// shell, or has to retire a shell whose console/input dependency
    /// just changed underneath it.
    /// </summary>
    private static int SpawnShell()
    {
        int s = Sys.Exec("BIN/SHELL.ELF");
        // The console session is the system administrator: CAP_SYS_ADMIN
        // (mount, fsck/crash fault injection), not root. The shell passes
        // it on only to the test runner, and only for the tests that need it.
        if (s >= 0)
            Sys.CapGrant(s, Sys.CAP_SYS_ADMIN);
        Console.Write("init: shell pid=");
        Console.WriteLine(s);

        if (s >= 0)
        {
            int map = 0x4D120000 | (consolePort & 0xFFFF);
            int tries = 0;
            while (tries < 64)
            {
                if (Sys.Send(s, map) >= 0)
                    break;
                Sys.Yield();
                tries = tries + 1;
            }
            Console.WriteLine("init: ports wired");
        }

        if (s >= 0 && inputPort < 0)
            Console.WriteLine("init: no input port - the shell gets no keys");
        if (s >= 0 && inputPort >= 0)
        {
            int ctrl = 0x53000000 | (s & 0xFFFFFF);     // the whole pid (it was cut to 8 bits)
            int tries = 0;
            while (tries < 64)
            {
                if (Sys.PortSend(inputPort, ctrl) >= 0)
                    break;
                Sys.Yield();
                tries = tries + 1;
            }
            Console.WriteLine("init: input->sh wired");
        }

        return s;
    }

    /// <summary>
    /// Wait - at most ms milliseconds, never forever - for a mailbox message
    /// tagged with the given byte from the given sender; returns its low 16
    /// bits (a port handle: 6 bits of slot, 10 of generation - IPC.PortHandle),
    /// -1 when none came in time. Used right after Exec-ing a service that
    /// announces itself (its port).
    /// </summary>
    // from: the only sender whose message counts - the service just started
    // (anyone may send Init a message: a forged console or input port
    // would be wired to the next shell). What went wrong here once: (1) only
    // the low 8 bits were returned - a port handle past 255 (generation 4 and up: after some 256
    // port creations, e.g. an Input Manager respawned after `test all`) was
    // cut and the keys went nowhere; (2) Sys.Recv blocks on an empty mailbox,
    // so the spin limit counted nothing: a service that died or hung before
    // its announce stopped Init for good (no shell). Now: never blocking
    // (RECV_NOWAIT), a deadline in time, and every look counted - messages
    // from others too.
    private const int AnnounceMs = 10000;      // FB, the Input Manager, the keyboard
    private const int PciAnnounceMs = 30000;   // the PCI manager starts the devices' drivers first
    private const int MaxLooks = 100000;

    private static int WaitForTag(int tag, int ms, int from)
    {
        long start = Sys.Uptime();
        int looks = 0;
        while (looks < MaxLooks && Sys.Uptime() - start < ms)
        {
            looks = looks + 1;
            int m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV, sb, M12.Abi.SyscallABI.RECV_NOWAIT, 0);
            if (m == -1)
            {
                Sys.Sleep(1);                  // empty
                continue;
            }
            int t = (m >> 24) & 255;
            if (t == tag && Sys.UserProbeRead(sb) == from)
                return m & 0xFFFF;
            // Any other tag or sender here is a stray/late message from a
            // previous incarnation, or not the service's - dropped.
        }
        return -1;
    }


    /// <summary>
    /// Boot-time check of root's privilege path. Init and the VFS server are
    /// the only uid-0 processes and neither runs test code, so this is the
    /// one place root (Init itself) and a child of root (Init's fork - it
    /// inherits uid 0 / CAP_ALL exactly) can be exercised. The result goes
    /// to the kernel (CI_PROBE_SET) for `test caps` to read back: 0 = every
    /// check held, n = n failed.
    /// </summary>
    private static void RootProbe()
    {
        int bad = RootChecks(0);
        int c = Sys.Fork();
        if (c == 0)
            Sys.ExitStatus(RootChecks(1));
        if (c < 0)
            bad = bad + 1;
        else
        {
            if (Sys.Wait(c) != c || Sys.WaitStatus() != 0)
                bad = bad + 1;
            // reaped: the pid now reads as nothing at all
            if (Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, c) != -1)
                bad = bad + 1;
        }
        Sys.CapProbeSet(bad);
        Console.Write("init: root caps probe ");
        if (bad == 0)
            Console.WriteLine("ok");
        else
        {
            Console.Write("FAILED checks=");
            Console.WriteLine(bad);
        }
    }

    // One root's checks. mapDevice != 0 only in the fork child: a device
    // row cannot be munmapped (VMA.MapDevice), and Init lives forever.
    private static int RootChecks(int mapDevice)
    {
        int bad = 0;
        int self = Sys.GetPid();
        if (Sys.CapInfo(M12.Abi.SyscallABI.CI_UID, self) != 0)
            bad = bad + 1;
        if (Sys.CapInfo(M12.Abi.SyscallABI.CI_EUID, self) != 0)
            bad = bad + 1;
        if (Sys.CapInfo(M12.Abi.SyscallABI.CI_CAPS, self) != Sys.CAP_ALL)
            bad = bad + 1;
        // CAP_SYS_RAWIO ops work for root: the console's text page (no port
        // is allow-listed any more - the VGA CRTC 0x3D4, the last one, went
        // with text mode: refused for root too)...
        if (Sys.InB(0x3D4) != -1 || Sys.Errno() != 1)
            bad = bad + 1;
        if (mapDevice != 0 && Sys.ConsoleTextPage() <= 0)
            bad = bad + 1;
        // ...and 0xB8000 - the old VGA text memory's address, is no
        // device window (EINVAL)
        if (Sys.MapDevice(0xB8000, 4096) != -1 || Sys.Errno() != 22)
            bad = bad + 1;
        // but root is not above the device allow-lists: an IDE port (no
        // driver has them since the AHCI one), RAM is not a device
        if (Sys.InB(0x1F7) != -1 || Sys.Errno() != 1)
            bad = bad + 1;
        if (Sys.MapDevice(0x100000, 4096) != -1 || Sys.Errno() != 22)
            bad = bad + 1;
        // no ISA IRQ can be bound by anyone (the PS/2 keyboard's was the last)
        if (Sys.IrqBind(14) != -1 || Sys.Errno() != 22)
            bad = bad + 1;
        return bad;
    }
}
