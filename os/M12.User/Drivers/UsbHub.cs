namespace M12.User;

/// <summary>
/// USB hubs in DRV/XHCI.ELF: a device of the hub class (9) is
/// set up as a hub and the devices on its ports are enumerated as those on
/// the controller's root ports are - the keyboard, the disks, more hubs (up to
/// 5 tiers, the route string's limit). On a real machine the front-panel
/// ports, a monitor's or a dock's ports and many laptops' internal ports are
/// behind a hub: without this, a stick or keyboard there is not found.
///
/// A hub (USB 2.0 ch. 11, USB 3.x ch. 10), on its control endpoint only (its
/// status-change endpoint is not used: the ports are looked at once, when the
/// hub is set up - no hot plug, as on the root ports):
///   SET_CONFIGURATION; a SuperSpeed hub: SET_HUB_DEPTH (its tier);
///   the hub descriptor (GET_DESCRIPTOR 0x29, SuperSpeed 0x2A): its ports,
///     its characteristics (TT think time), its power-on time;
///   on the controller's side the slot is made a hub's (Configure Endpoint,
///     the slot context only: Hub 1, its port count, TT think time) - the
///     controller then routes to the devices below it;
///   every port powered (SET_FEATURE PORT_POWER), then the power-on time
///     (at least 100 ms: a device's connect debounce);
///   each port: GET_STATUS - a device connected: SET_FEATURE PORT_RESET,
///     GET_STATUS until C_PORT_RESET (at most 500 ms), the change bits
///     cleared, 20 ms reset recovery; enabled: its speed from the status (low,
///     high, else full; on a SuperSpeed hub super) - and the device is
///     addressed below the hub: route string = the hub's | port << 4 x the
///     hub's tier, the same root port; a full / low speed device behind a
///     high-speed hub goes through that hub's transaction translator (its
///     slot and port in the device's slot context; behind a full-speed hub,
///     the one above it, if any).
/// </summary>
public static partial class xHCI
{
    private const int MaxTier = 5;               // route string: 5 nibbles
    private const int PortPower = 8;
    private const int PortReset = 4;
    private const int CPortConnection = 16;
    private const int CPortEnable = 17;
    private const int CPortReset = 20;
    private const int CPortLinkState = 25;
    private const int CBhPortReset = 29;

    public static int Hubs;                      // hubs set up (DrvOps.STATS 30)
    public static int HubDevices;                // devices set up behind a hub (31)
    private static int hubPortSt, hubPortChg;    // the last GET_STATUS of a hub port

    // record rec (Use: the current device) is a hub: set up, the devices on its
    // ports enumerated. 0, or -1 (not used).
    // hubEp: its status-change endpoint (interrupt IN; 0 none - then no hot
    // plug below it), its packet size and bInterval
    private static int HubSetUp(int rec, int configValue, int hubEp, int hubMps, int hubIval)
    {
        if (dTier[rec] >= MaxTier)
        {
            Console.WriteLine("usb: a hub below 5 tiers of hubs - not used");
            return -1;
        }
        int ss = dSpeed[rec] == 4 ? 1 : 0;
        if (Ok(Control(0x00, 9, configValue, 0, 0)) == 0)
        {
            Console.WriteLine("usb: the hub's SET_CONFIGURATION failed");
            return -1;
        }
        if (ss != 0 && Ok(Control(0x20, 12, dTier[rec], 0, 0)) == 0)   // SET_HUB_DEPTH
        {
            Console.WriteLine("usb: the hub's SET_HUB_DEPTH failed");
            return -1;
        }
        Zero(OffCtrlBuf, 512);
        if (Ok(Control(0xA0, 6, ss != 0 ? 0x2A00 : 0x2900, 0, ss != 0 ? 12 : 9)) == 0)
        {
            Console.WriteLine("usb: the hub descriptor cannot be read");
            return -1;
        }
        int n = Cb(2);
        int chars = Cb(3) | (Cb(4) << 8);
        int powerMs = Cb(5) * 2;
        if (Cb(0) < 7 || Cb(1) != (ss != 0 ? 0x2A : 0x29) || n < 1)
        {
            Console.WriteLine("usb: bad hub descriptor");
            return -1;
        }
        if (n > 15)
            n = 15;                              // a route string nibble names ports 1..15
        // the controller: this slot is a hub's (xHCI 4.6.6: Configure Endpoint
        // evaluates Hub, Number of Ports, TTT, MTT)
        dHubPorts[rec] = n;
        int hdci = (hubEp & 0xF) != 0 && hubMps >= 1 && hubMps <= 64 ? (hubEp & 0xF) * 2 + 1 : 0;
        Zero(OffInput, 33 * ctxSize);
        M32(In(0) + 4, 1 | (hdci != 0 ? 1 << hdci : 0));   // add: the slot context (and the status-change endpoint)
        SlotCtx(rec, hdci != 0 ? hdci : 1, dSpeed[rec] == 3 ? (chars >> 5) & 3 : 0);
        if (hdci != 0)
        {
            // the status-change endpoint on the record's bulk IN ring (a hub has
            // no bulk endpoints; Drivers/UsbHotPlug.cs)
            ClearRing(BulkInRing(rec));
            long hring = phys + ringOff[BulkInRing(rec)];
            long epc = In(hdci + 1);
            M32(epc, IntervalOf(dSpeed[rec], hubIval) << 16);
            M32(epc + 4, (3 << 1) | (7 << 3) | (hubMps << 16));      // CErr 3, interrupt IN
            M32(epc + 8, (int)hring | 1);
            M32(epc + 12, (int)(hring >> 32));
            M32(epc + 16, hubMps);
        }
        long inPhys = phys + OffInput;
        if (Command((int)inPhys, (int)(inPhys >> 32), (TrbConfigureEp << 10) | (slot << 24)) != CcSuccess)
        {
            Console.WriteLine("usb: the hub's slot cannot be made a hub's (Configure Endpoint)");
            dHubPorts[rec] = 0;
            return -1;
        }
        Hubs = Hubs + 1;
        Console.Write("usb: hub at tier ");
        Console.Write(dTier[rec] + 1);
        Console.Write(", root port ");
        Console.Write(dPort[rec]);
        Console.Write(", ");
        Console.Write(n);
        Console.WriteLine(ss != 0 ? " ports (super speed)" : (dSpeed[rec] == 3 ? " ports (high speed)" : " ports (full speed)"));
        int p = 1;
        while (p <= n)
        {
            Control(0x23, 3, PortPower, p, 0);
            p = p + 1;
        }
        Sys.Sleep(powerMs > 100 ? powerMs : 100);
        p = 1;
        while (p <= n)
        {
            HubPort(rec, p);
            p = p + 1;
        }
        Use(rec);
        dHubDci[rec] = hdci;
        dHubFails[rec] = 0;
        HubQueue(rec);                           // its ports' changes from now on (hot plug)
        return 0;
    }

    // GET_STATUS of port p of the current hub: hubPortSt, hubPortChg. 0 or -1.
    private static int HubStatus(int p)
    {
        Zero(OffCtrlBuf, 8);
        if (Ok(Control(0xA3, 0, 0, p, 4)) == 0)
            return -1;
        hubPortSt = Cb(0) | (Cb(1) << 8);
        hubPortChg = Cb(2) | (Cb(3) << 8);
        return 0;
    }

    // port p of hub rec: a device connected there reset, addressed below the
    // hub and set up (Device)
    private static void HubPort(int rec, int p)
    {
        Use(rec);
        if (HubStatus(p) != 0 || (hubPortSt & 1) == 0)
            return;                              // nothing connected
        int ss = dSpeed[rec] == 4 ? 1 : 0;
        Control(0x23, 3, PortReset, p, 0);
        int t = 0;
        while (t < 50)
        {
            Sys.Sleep(10);
            if (HubStatus(p) != 0)
                return;
            if ((hubPortChg & 0x10) != 0 && (hubPortSt & 0x10) == 0)
                break;                           // C_PORT_RESET, the reset over
            t = t + 1;
        }
        Control(0x23, 1, CPortReset, p, 0);
        Control(0x23, 1, CPortConnection, p, 0);
        if (ss != 0)
        {
            Control(0x23, 1, CBhPortReset, p, 0);
            Control(0x23, 1, CPortLinkState, p, 0);
        }
        else
            Control(0x23, 1, CPortEnable, p, 0);
        Sys.Sleep(20);                           // reset recovery (USB 2.0 7.1.7.5: 10 ms)
        if (HubStatus(p) != 0 || (hubPortSt & 3) != 3)
        {
            Console.WriteLine("usb: a hub port with a device did not become enabled");
            return;
        }
        int speed;
        if (ss != 0)
            speed = 4;
        else if ((hubPortSt & 0x200) != 0)
            speed = 2;                           // low
        else if ((hubPortSt & 0x400) != 0)
            speed = 3;                           // high
        else
            speed = 1;                           // full
        int ttSlot = dTtSlot[rec];
        int ttPort = dTtPort[rec];
        if (speed < 3 && dSpeed[rec] == 3)
        {
            ttSlot = dSlot[rec];                 // this hub's transaction translator
            ttPort = p;
        }
        else if (speed >= 3)
        {
            ttSlot = 0;
            ttPort = 0;
        }
        int route = dRoute[rec] | (p << (4 * dTier[rec]));
        if (Device(dPort[rec], route, dTier[rec] + 1, speed, ttSlot, ttPort) == 0)
            HubDevices = HubDevices + 1;
        Use(rec);
    }
}
