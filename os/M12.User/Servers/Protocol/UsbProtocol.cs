namespace M12.User;

// DRV/XHCI.ELF and its class drivers: the message contract
// Protocol layer (docs/EN/UserLayout.md): the wire contract of one server.

/// <summary>
/// DRV/XHCI.ELF (Drivers/xHCI.cs: the host controller, the ports, the
/// devices' enumeration) and the USB class drivers (DRV/KEYBOARD.ELF today)
/// talk through their mailboxes (SYS_SEND / SYS_RECV, 32-bit messages, the
/// sender's pid with each). Init gives a class driver XHCI.ELF's pid
/// (DriverPid). A message's top byte is its tag.
///
/// Class driver -> XHCI.ELF:
///   SubscribeKeyboard       the HID boot keyboard's reports to me (the
///                           sender) from now on - only from the pid Init
///                           named (KeyboardPid), else Denied; one
///                           subscriber (a restarted driver subscribes again)
///   Leds | bits             the keyboard's LEDs (bit 0 Num, 1 Caps, 2 Scroll)
/// XHCI.ELF -> class driver:
///   Ready | port            a keyboard is there (on root port `port`)
///   NoDevice                none (no controller, or no keyboard on it)
///   Report0..2              one 8-byte boot report, in order: Report0 =
///                           modifiers, key 1, key 2; Report1 = keys 3, 4, 5;
///                           Report2 = key 6 - the report is whole at Report2
///   Denied                  the sender is not the keyboard driver Init named
/// Init -> class driver: DriverPid | pid (XHCI.ELF's pid).
/// Init -> XHCI.ELF: KeyboardPid | pid - the one process that may subscribe
/// to the keyboard (sent before the class driver learns XHCI.ELF's pid, so
/// it is in XHCI.ELF's mailbox first; only from XHCI.ELF's parent).
/// Anyone with CAP_SYS_ADMIN -> XHCI.ELF: Test | n (`test usb`: a request
/// that never completes, then the next one - xHCI.SelfTest); TestResult | r.
/// </summary>
public static class UsbMsg
{
    public const int SubscribeKeyboard = 0x55000001;     // 'U'
    public const int Leds = 0x55020000;
    public const int Ready = 0x55100000;
    public const int NoDevice = 0x55110000;
    public const int Denied = 0x55120000;
    public const int Test = 0x55300000;                 // | n: a self-test (`test usb`; the sender needs CAP_SYS_ADMIN)
    public const int TestResult = 0x55310000;           // | its result (0 = passed)
    public const int KeyboardPid = 0x59;                 // 'Y' | the keyboard driver's pid (Init -> XHCI.ELF)
    public const int Report0 = 0x50;                     // tags 'P', 'Q', 'R'
    public const int Report1 = 0x51;
    public const int Report2 = 0x52;
    public const int DriverPid = 0x58;                   // 'X' | XHCI.ELF's pid (Init)
    public const int Announce = 0x580000FF;              // XHCI.ELF -> Init: up

    public static int Tag(int m) { return (m >> 24) & 0xFF; }
}
