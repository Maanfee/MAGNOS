namespace M12.User;

/// <summary>
/// Hot plug in DRV/XHCI.ELF: a device plugged in or pulled
/// out while Magnos runs - on a controller's root port or on a hub's port.
/// (Until then the ports were looked at once, at start: a keyboard plugged in
/// later was never used, a stick pulled out left its record and slot behind.)
///
/// Noticing a change:
///   a root port - the controller's Port Status Change event (type 34, its
///     port in bits 31:24) marks the port (cPortChg); every change bit of the
///     port is cleared when it is handled, so the next change raises a new
///     event (xHCI 4.19.2: an event only when the first change bit sets);
///   a hub's port - the hub's status-change endpoint (its interrupt IN
///     endpoint; USB 2.0 11.12.4): one transfer queued on it (the record's
///     bulk IN ring - a hub has no bulk endpoints); it completes when a port
///     changes (a bit a port) and marks the hub (hubChg); queued again once
///     its ports are handled.
/// Handling it (the main loop, never inside the event handling - it makes
/// commands and control transfers): a connection change only (the port's
/// connect status change; the other change bits are cleared and ignored):
///   nothing connected now: every device on that port detached - the
///     devices below it first (a hub's: their route strings start with its);
///   connected, no device on the port: after 100 ms (connect debounce,
///     USB 2.0 7.1.7.3) the port is reset and the device set up as at start
///     (the keyboard, a disk, a hub);
///   connected, the port's device known and the port still enabled: nothing
///     (a change of another kind); not enabled: it was pulled out and plugged
///     in again between two looks - detached, then set up again.
/// Detaching a device: its slot disabled (the controller stops its
/// endpoints); the keyboard: no reports (Ready 0; its subscriber gets
/// NoDevice, Ready again when a keyboard is set up); a disk: its unit gone for
/// good - requests get EIO, and a stick plugged in again is a NEW unit (a unit
/// number never names another disk: a server bound to the old one must not
/// reach a new disk); a hub: every device below it first.
/// </summary>
public static partial class xHCI
{
    private const int EvPortChange = 34;
    private const int PsChanges = 0x7F << 17;    // CSC PEC WRC OCC PRC PLC CEC (W1C)

    private static long[] cPortChg;              // root ports with a change: 4 words (ports 1 - 255) a controller
    private static int hubChg;                   // hub records with a status-change report (bit = record)
    private static int hubErr;                   // hub records whose status-change transfer failed (bit = record)
    private static int[] dHubDci;                // a hub's status-change endpoint (DCI, 0 none)
    private static long[] dHubTrb;               // the TRB queued on it (0: none) - its completion must name it
    private static int[] dHubFails;              // its transfers that failed in a row
    private static int[] uGone;                  // a unit's disk pulled out (for good)
    public static int Plugs;                     // devices set up after start (DrvOps.STATS 38)
    public static int Unplugs;                   // devices detached (39)
    public static int HubErrors;                 // hub status-change transfers that failed (41)
    public static int HubRecovers;               // ... and their endpoints recovered (42)
    public static int HubOff;                    // hubs whose hot plug was given up (43)
    private const int HubFailMax = 3;            // failures in a row before a hub's hot plug is given up
    private static int[] dQuar;                  // a record whose Disable Slot failed: never used again
    public static int Quarantined;               // such records (44)

    private static void HotPlugInit()
    {
        cPortChg = new long[MaxCtl * 4];
        dQuar = new int[Devs];
        dHubDci = new int[Devs];
        dHubTrb = new long[Devs];
        dHubFails = new int[Devs];
        uGone = new int[MaxDisks];
        hubChg = 0;
        hubErr = 0;
    }

    // Event: a Port Status Change on the current controller (any port 1 -
    // 255)
    private static void PortChangeEvent(int d0)
    {
        int pn = (d0 >> 24) & 0xFF;
        if (pn > 0)
            cPortChg[curCtl * 4 + (pn >> 6)] = cPortChg[curCtl * 4 + (pn >> 6)] | (1L << (pn & 63));
    }

    // Event: a transfer on a hub's status-change endpoint - 1 (a hub's: taken
    // here), or 0 (not a hub's). The completion
    // must name the TRB queued (dHubTrb) - another one (a transfer of a slot
    // since disabled and given again, a stale event) is counted (LateEvents)
    // and ignored; and a failed one is not dropped: the hub is marked for
    // recovery (hubErr, HotPlug) - before, its endpoint was never queued
    // again and hot plug on the hub stopped for good.
    // A record given again (its ring starts over,
    // the new TRB may sit where the old one did - the address alone cannot
    // tell them apart): no completion of the old device can reach it. The
    // event ring is one ring, in order (one interrupter); Disable Slot's
    // completion comes after every event the controller made for the slot
    // before stopping it, and Command waits for that completion (Poll hands
    // every earlier event out first - to the old record, whose bits Detach
    // then clears). A Disable Slot that fails proves nothing of the kind:
    // the record is never used again (FreeRecord - quarantined).
    private static int HubEvent(int evSlot, int ep, int code, long evTrb)
    {
        int r = 0;
        while (r < Devs)
        {
            if (dSlot[r] == evSlot && dCtrl[r] == curCtl && dHubPorts[r] > 0 && dHubDci[r] == ep && ep != 0)
            {
                if (evTrb == 0 || evTrb != dHubTrb[r])
                {
                    LateEvents = LateEvents + 1;
                    return 1;
                }
                dHubTrb[r] = 0;
                if (code == CcSuccess || code == CcShort)
                {
                    hubChg = hubChg | (1 << r);
                    dHubFails[r] = 0;
                }
                else
                {
                    hubErr = hubErr | (1 << r);
                    HubErrors = HubErrors + 1;
                }
                return 1;
            }
            r = r + 1;
        }
        return 0;
    }

    // the main loop: every change noticed, handled
    private static void HotPlug()
    {
        int c = 0;
        while (c < nCtl)
        {
            int w = 0;
            while (w < 4)
            {
                long m = cPortChg[c * 4 + w];
                if (cOk[c] != 0 && m != 0)
                {
                    CtrlSel(c);
                    cPortChg[c * 4 + w] = 0;
                    int b = 0;
                    while (b < 64)
                    {
                        int p = w * 64 + b;
                        if (((m >> b) & 1) != 0 && p >= 1 && p <= maxPorts)
                            RootChange(p);
                        b = b + 1;
                    }
                }
                w = w + 1;
            }
            c = c + 1;
        }
        int h = hubChg;
        hubChg = 0;
        int e = hubErr;
        hubErr = 0;
        int r = 0;
        while (r < Devs)
        {
            if (((h >> r) & 1) != 0 && dSlot[r] != 0 && dHubPorts[r] > 0)
                HubChange(r);
            else if (((e >> r) & 1) != 0 && dSlot[r] != 0 && dHubPorts[r] > 0 && dHubDci[r] != 0)
                HubFailed(r);
            r = r + 1;
        }
    }

    // hub record r's status-change transfer failed: its endpoint recovered
    // (HubRecover) and every port looked at (a change may have been missed),
    // which queues the transfer again; HubFailMax failures in a row (or a
    // recovery that fails): hot plug on the hub given up, said once - its
    // devices stay as they are.
    private static void HubFailed(int r)
    {
        dHubFails[r] = dHubFails[r] + 1;
        if (dHubFails[r] < HubFailMax && HubRecover(r) == 0)
        {
            HubRecovers = HubRecovers + 1;
            HubChange(r);
            return;
        }
        Console.Write("usb: a hub's status-change endpoint failed (controller ");
        Console.Write(dCtrl[r]);
        Console.Write(", root port ");
        Console.Write(dPort[r]);
        Console.Write(", tier ");
        Console.Write(dTier[r]);
        Console.WriteLine(") - hot plug on its ports off");
        dHubDci[r] = 0;
        dHubTrb[r] = 0;
        HubOff = HubOff + 1;
    }

    // a hub's status-change endpoint after a failed transfer: Reset Endpoint
    // (it halted: a STALL, a transaction error, babble) - or found stopped -,
    // its dequeue pointer at the ring's next TRB, and, if it had halted, the
    // hub's CLEAR_FEATURE(ENDPOINT_HALT). Still running (a failure that did
    // not halt it): nothing to do. 0, or -1 - then the endpoint is not
    // usable: the caller gives hot plug on the hub up (HubFailed).
    // An endpoint still Halted after Reset Endpoint
    // (the command failed) is not recoverable (the halt never
    // cleared), and a refused CLEAR_FEATURE is a failure: RecoverPlan decides.
    private static int hubForceReset;            // UsbMsg.Test 3: the next Reset Endpoint taken as done (the halted path)
    private static int HubRecover(int r)
    {
        Use(r);
        int dci = dHubDci[r];
        int ring = BulkInRing(r);
        int reset = Command(0, 0, (TrbResetEp << 10) | (dci << 16) | (dSlot[r] << 24)) == CcSuccess ? 1 : 0;
        if (hubForceReset != 0)
        {
            hubForceReset = 0;
            reset = 1;
        }
        int plan = RecoverPlan(reset, M32r(OutOff(r) + dci * ctxSize) & 7);
        if (plan <= 0)
            return plan;
        long deq = phys + ringOff[ring] + ringIdx[ring] * 16;
        if (Command((int)deq | ringPcs[ring], (int)(deq >> 32), (TrbSetDequeue << 10) | (dci << 16) | (dSlot[r] << 24)) != CcSuccess)
            return -1;
        if (plan == 2 && Ok(Control(0x02, 1, 0, 0x80 | (dci >> 1), 0)) == 0)
            return -1;                           // CLEAR_FEATURE(ENDPOINT_HALT) on its IN endpoint refused
        return 0;
    }

    // what HubRecover does, from Reset Endpoint's outcome (reset 1: it
    // completed Success - the endpoint had halted) and the endpoint's state
    // read after it (xHCI 6.2.3: 1 Running, 2 Halted, 3 Stopped, 4 Error,
    // 0 Disabled): 0 nothing (running), 1 the dequeue pointer moved (it was
    // stopped), 2 moved and the hub's halt cleared (it had halted, now
    // stopped), -1 not recoverable (still halted: Reset Endpoint failed;
    // Error; Disabled).
    private static int RecoverPlan(int reset, int state)
    {
        if (state == 1)
            return 0;
        if (state == 3)
            return reset != 0 ? 2 : 1;
        return -1;
    }

    // root port p of the current controller: what its device does now
    private static void RootChange(int p)
    {
        nint a = op + PortBase + (p - 1) * 16;
        int ps = R(a);
        W(a, (ps & PsKeep) | (ps & PsChanges));  // every change bit it has, cleared
        if ((ps & PsCsc) == 0)
            return;                              // not a connection change
        int has = RootHas(p);
        if ((ps & PsCcs) == 0)
        {
            if (has != 0)
                DetachRootPort(p);
            return;
        }
        if (has != 0 && (ps & PsPed) != 0)
            return;
        if (has != 0)
            DetachRootPort(p);
        Sys.Sleep(100);                          // connect debounce
        if (RootPort(p) == 0)
            Plugs = Plugs + 1;
    }

    // 1 if a device record sits on root port p of the current controller
    private static int RootHas(int p)
    {
        int r = 0;
        while (r < Devs)
        {
            if (dSlot[r] != 0 && dCtrl[r] == curCtl && dTier[r] == 0 && dPort[r] == p)
                return 1;
            r = r + 1;
        }
        return 0;
    }

    private static void DetachRootPort(int p)
    {
        int c = curCtl;
        int r = 0;
        while (r < Devs)
        {
            if (dSlot[r] != 0 && dCtrl[r] == c && dTier[r] == 0 && dPort[r] == p)
                Detach(r);
            r = r + 1;
        }
        CtrlSel(c);
    }

    // 1 if record r is below hub record hub (its route string starts with the hub's)
    private static int Below(int r, int hub)
    {
        if (r == hub || dSlot[r] == 0 || dCtrl[r] != dCtrl[hub] || dPort[r] != dPort[hub] || dTier[r] <= dTier[hub])
            return 0;
        int mask = (1 << (4 * dTier[hub])) - 1;
        return (dRoute[r] & mask) == dRoute[hub] ? 1 : 0;
    }

    // 1 if record r is on hub port p (or below the device there)
    private static int OnHubPort(int r, int hub, int p)
    {
        if (Below(r, hub) == 0)
            return 0;
        return ((dRoute[r] >> (4 * dTier[hub])) & 15) == p ? 1 : 0;
    }

    // device record rec gone: the devices below it first, then its own slot
    private static void Detach(int rec)
    {
        if (dHubPorts[rec] > 0)
        {
            int r = 0;
            while (r < Devs)
            {
                if (Below(r, rec) != 0)
                    Detach(r);
                r = r + 1;
            }
        }
        Use(rec);
        int what = 0;                            // 0 a device, 1 the keyboard, 2 a hub, 3 a disk
        if (rec == kbdRec)
        {
            what = 1;
            Ready = 0;
            kbdRec = -1;
            kbdSlot = 0;
            if (subscriber > 0)
                Sys.Send(subscriber, UsbMsg.NoDevice);
        }
        else if (dHubPorts[rec] > 0)
            what = 2;
        int u = 0;
        while (u < disks)
        {
            if (uRec[u] == rec && uGone[u] == 0)
            {
                what = 3;
                DiskGone(u);
                Use(rec);
            }
            u = u + 1;
        }
        Console.Write("usb: ");
        Console.Write(what == 1 ? "the keyboard" : (what == 2 ? "a hub" : (what == 3 ? "a disk" : "a device")));
        Console.Write(" pulled out (controller ");
        Console.Write(dCtrl[rec]);
        Console.Write(", root port ");
        Console.Write(dPort[rec]);
        Console.Write(", tier ");
        Console.Write(dTier[rec]);
        Console.WriteLine(")");
        FreeRecord(rec);
        dHubPorts[rec] = 0;
        dHubDci[rec] = 0;
        dHubTrb[rec] = 0;
        dHubFails[rec] = 0;
        hubChg = hubChg & ~(1 << rec);
        hubErr = hubErr & ~(1 << rec);
        Unplugs = Unplugs + 1;
    }

    // unit u's disk pulled out: requests EIO from now on, the unit never used again
    private static void DiskGone(int u)
    {
        DiskSel(u);
        dReady = 0;
        dDead = 1;
        recoverLater = 0;
        diskSlot = 0;
        diskRec = -1;
        DiskSave();
        uGone[u] = 1;
        Console.Write("usb: disk ");
        Console.Write(u);
        Console.WriteLine(" gone (its unit is not used again)");
    }

    // hub record hub reported a change: each port with a connection change handled,
    // then its status-change endpoint queued again
    private static void HubChange(int hub)
    {
        int n = dHubPorts[hub];
        int ss = dSpeed[hub] == 4 ? 1 : 0;
        int p = 1;
        while (p <= n && dSlot[hub] != 0)
        {
            Use(hub);
            if (HubStatus(p) == 0 && hubPortChg != 0)
            {
                int chg = hubPortChg;
                int st = hubPortSt;
                if ((chg & 1) != 0) Control(0x23, 1, CPortConnection, p, 0);
                if ((chg & 2) != 0 && ss == 0) Control(0x23, 1, CPortEnable, p, 0);
                if ((chg & 4) != 0 && ss == 0) Control(0x23, 1, 18, p, 0);       // C_PORT_SUSPEND
                if ((chg & 8) != 0) Control(0x23, 1, 19, p, 0);                  // C_PORT_OVER_CURRENT
                if ((chg & 0x10) != 0) Control(0x23, 1, CPortReset, p, 0);
                if ((chg & 0x20) != 0 && ss != 0) Control(0x23, 1, CBhPortReset, p, 0);
                if ((chg & 0x40) != 0 && ss != 0) Control(0x23, 1, CPortLinkState, p, 0);
                if ((chg & 0x80) != 0 && ss != 0) Control(0x23, 1, 26, p, 0);    // C_PORT_CONFIG_ERROR
                if ((chg & 1) != 0)
                    HubPortChange(hub, p, st);
            }
            p = p + 1;
        }
        if (dSlot[hub] != 0)
            HubQueue(hub);
    }

    private static void HubPortChange(int hub, int p, int st)
    {
        int has = 0;
        int r = 0;
        while (r < Devs)
        {
            if (OnHubPort(r, hub, p) != 0)
                has = 1;
            r = r + 1;
        }
        if ((st & 1) != 0 && has != 0 && (st & 2) != 0)
            return;                              // still there
        if (has != 0)
        {
            r = 0;
            while (r < Devs)
            {
                if (OnHubPort(r, hub, p) != 0 && dTier[r] == dTier[hub] + 1)
                    Detach(r);
                r = r + 1;
            }
        }
        if ((st & 1) == 0)
            return;
        Sys.Sleep(100);                          // connect debounce
        int before = HubDevices;
        HubPort(hub, p);
        if (HubDevices > before)
            Plugs = Plugs + 1;
    }

    // a hub's status-change endpoint: one transfer queued (2 bytes: ports 1..15)
    private static void HubQueue(int hub)
    {
        if (dHubDci[hub] == 0)
            return;
        Use(hub);
        long buf = phys + DevOff(hub) + DevCbw;
        dHubTrb[hub] = Enqueue(BulkInRing(hub), (int)buf, (int)(buf >> 32), 2, (TrbNormal << 10) | (1 << 5) | (1 << 2));  // IOC, ISP
        RingSlot(dSlot[hub], dHubDci[hub]);
    }

    // the xHCI interval of an interrupt endpoint (2^n x 125 us): high / super
    // speed give it as 2^(b-1) microframes, full / low speed in frames (ms)
    private static int IntervalOf(int speed, int bInterval)
    {
        if (speed >= 3)
            return bInterval > 0 ? bInterval - 1 : 0;
        int frames = bInterval > 0 ? bInterval * 8 : 8;
        int ival = 0;
        while ((1 << (ival + 1)) <= frames && ival < 10)
            ival = ival + 1;
        if (ival < 3)
            ival = 3;
        return ival;
    }
    // UsbMsg.Test 3 (`test usbhub`): the first hub's
    // status-change endpoint. 0, 0xFF (no hub with one), or the step that failed:
    //   1 - 3: a completion that names another TRB (a stale one): taken as a
    //          hub's, counted late, the hub NOT marked, its TRB still awaited;
    //   11 - 15: the endpoint stopped under its TRB (Stop Endpoint: the
    //          controller completes the transfer Stopped - a failed transfer):
    //          counted (HubErrors), then HotPlug recovers the endpoint
    //          (HubRecovers), queues its TRB again and the endpoint runs;
    //   21 - 25: HubFailMax failures in a row: hot plug on the hub given up
    //          (HubOff, no endpoint) - then put back as it was (the test's
    //          own repair: the endpoint recovered, queued again, running).
    private static int HubSelfTest()
    {
        int hub = -1;
        int r = 0;
        while (r < Devs && hub < 0)
        {
            if (dSlot[r] != 0 && dHubPorts[r] > 0 && dHubDci[r] != 0 && dHubTrb[r] != 0)
                hub = r;
            r = r + 1;
        }
        if (hub < 0)
            return 0xFF;
        Use(hub);
        int dci = dHubDci[hub];
        int bit = 1 << hub;
        long trb = dHubTrb[hub];
        // 1: stale
        int late = LateEvents;
        if (HubEvent(dSlot[hub], dci, CcSuccess, trb + 16) != 1)
            return 1;
        if (LateEvents != late + 1 || (hubChg & bit) != 0)
            return 2;
        if (dHubTrb[hub] != trb)
            return 3;
        // 2: a failed transfer, recovered
        int errors = HubErrors;
        int recovers = HubRecovers;
        if (StopEp(dSlot[hub], OutOff(hub), dci) != 0)
            return 11;
        if (HubErrors != errors + 1 || (hubErr & bit) == 0)
            return 12;
        HotPlug();
        if (HubRecovers != recovers + 1)
            return 13;
        if (dHubTrb[hub] == 0 || dHubDci[hub] != dci)
            return 14;
        if (HubEpRuns(hub, dci) == 0)
            return 15;
        // 3: HubFailMax in a row
        int off = HubOff;
        int k = 0;
        while (k < HubFailMax && dHubDci[hub] != 0)
        {
            if (StopEp(dSlot[hub], OutOff(hub), dci) != 0)
                return 21;
            HotPlug();
            k = k + 1;
        }
        if (HubOff != off + 1 || dHubDci[hub] != 0)
            return 22;
        // put back: the endpoint as after a recovery, its transfer queued again
        dHubDci[hub] = dci;
        dHubFails[hub] = 0;
        if (HubRecover(hub) != 0)
            return 23;
        HubQueue(hub);
        if (dHubTrb[hub] == 0)
            return 24;
        if (HubEpRuns(hub, dci) == 0)
            return 25;
        // 4: RecoverPlan's cases - still halted
        // after Reset Endpoint is no recovery
        int planBad = 0;
        if (RecoverPlan(0, 2) != -1) planBad = planBad + 1;
        if (RecoverPlan(1, 2) != -1) planBad = planBad + 1;
        if (RecoverPlan(1, 3) != 2) planBad = planBad + 1;
        if (RecoverPlan(0, 3) != 1) planBad = planBad + 1;
        if (RecoverPlan(0, 1) != 0) planBad = planBad + 1;
        if (RecoverPlan(1, 4) != -1) planBad = planBad + 1;
        if (RecoverPlan(0, 0) != -1) planBad = planBad + 1;
        if (planBad != 0)
            return 31;
        //   the halted path with CLEAR_FEATURE(ENDPOINT_HALT) never answered
        //   (its doorbell dropped): the recovery fails
        if (StopEp(dSlot[hub], OutOff(hub), dci) != 0)
            return 32;
        hubErr = hubErr & ~bit;                  // recovered here, not by HotPlug
        hubForceReset = 1;
        dropCtrlBell = 1;
        int rec1 = HubRecover(hub);
        int bellLeft = dropCtrlBell;
        hubForceReset = 0;
        dropCtrlBell = 0;
        if (rec1 != -1)
            return 33;
        if (bellLeft != 0)
            return 34;                           // CLEAR_FEATURE not sent
        //   put back
        if (HubRecover(hub) != 0)
            return 35;
        HubQueue(hub);
        dHubFails[hub] = 0;
        if (dHubTrb[hub] == 0 || HubEpRuns(hub, dci) == 0)
            return 36;
        return 0;
    }

    // HubSelfTest: 1 iff the hub's status-change endpoint runs (its TRB
    // queued, its doorbell rung). The state in the output context does not
    // say it: QEMU writes Running there, a real controller need not when a
    // doorbell starts the endpoint (a PC: step 15 read 3 -
    // Stopped). The controller is asked: a running endpoint with its TRB
    // queued, stopped, completes that TRB Stopped (a failed transfer,
    // HubErrors) and Stop Endpoint Success; a stopped one has no transfer to
    // complete, and its Stop Endpoint is Context State Error (xHCI - QEMU
    // answers Success: the transfer is what tells there). Stopped so, the
    // endpoint is recovered as after any failed transfer (HotPlug) and runs
    // again; its failures in a row put back. Not running: its state, the
    // command's code and the transfers said.
    private static int HubEpRuns(int hub, int dci)
    {
        int errors = HubErrors;
        int code = Command(0, 0, (TrbStopEp << 10) | (dci << 16) | (dSlot[hub] << 24));
        if (code != CcSuccess || HubErrors != errors + 1)
        {
            Console.WriteLine("usb: hub self-test: its status-change endpoint does not run (Stop Endpoint code {0}, transfers stopped {1}, state {2})",
                code, HubErrors - errors, M32r(OutOff(hub) + dci * ctxSize) & 7);
            return 0;
        }
        int fails = dHubFails[hub];
        HotPlug();
        dHubFails[hub] = fails;
        return dHubTrb[hub] != 0 && dHubDci[hub] == dci ? 1 : 0;
    }

    // UsbMsg.Test 4 (`test usbhub`): a device record
    // whose Disable Slot fails is never given again. A slot enabled into a
    // free record, its Disable Slot made to time out (the doorbell dropped):
    // FreeRecord -1, the record quarantined, FreeRec passes it by; then put
    // back (the slot really disabled, the record free). 0, 0xFF (no record
    // free), or the step that failed.
    private static int QuarantineSelfTest()
    {
        CtrlSel(kbdRec >= 0 ? dCtrl[kbdRec] : FirstOk());
        int rec = FreeRec();
        if (rec < 0)
            return 0xFF;
        if (Command(0, 0, TrbEnableSlot << 10) != CcSuccess)
            return 1;
        int s = cmdSlot;
        dCtrl[rec] = curCtl;
        dSlot[rec] = s;
        dPort[rec] = 0;                          // on no port: HotPlug never takes it for a device
        dTier[rec] = 0;
        dHubPorts[rec] = 0;
        dHubDci[rec] = 0;
        int q = Quarantined;
        dropCmdBell = 1;
        int r = FreeRecord(rec);
        dropCmdBell = 0;
        if (r != -1)
            return 2;
        if (dSlot[rec] != 0 || dQuar[rec] != 1 || Quarantined != q + 1)
            return 3;
        if (FreeRec() == rec)
            return 4;
        // put back
        if (cmdBroken != 0 || Command(0, 0, (TrbDisableSlot << 10) | (s << 24)) != CcSuccess)
            return 5;
        dQuar[rec] = 0;
        if (FreeRec() != rec)
            return 6;
        return 0;
    }
}
