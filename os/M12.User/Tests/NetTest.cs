namespace M12.User;

/// <summary>
/// `test net`: the network stack (SRV/NET.ELF - lwIP, toolchain/net) and the
/// e1000 driver (DRV/E1000.ELF) on QEMU's user network, through the stack's
/// control messages:
///   - the driver has the first e1000 (the PCI manager assigned it), the
///     stack the manager named (DEV_INFO 14) has the driver's rings, link up
///   - DHCP: 10.0.2.15/24, gateway 10.0.2.2, DNS server 10.0.2.3
///   - ICMP: an echo to the gateway is answered
///   - TCP: an HTTP/1.0 GET to the gateway's port 8099 (QEMU forwards it to
///     the host's 127.0.0.1, where the test harness serves a directory)
///     returns an "HTTP/1." reply
///   - frames went both ways and arrived by interrupt; no nested KLock
///   - a flood of 2000 frames fills the send ring again and again while the
///     driver empties it: every frame taken goes out, ping + HTTP right
///     after it answer promptly (no lost wake - netd.c linkoutput)
/// DNS (example.com, through the host's resolver) is reported, not required.
/// On a computer without that card: the stack runs all the same, for
/// 127.0.0.1 - it answers, has no address and no driver -, the rest is
/// skipped; the sockets themselves are `test sock`'s.
/// </summary>
public static partial class Test
{
    private const int NetStatus = 1, NetPing = 2, NetDns = 3, NetHttp = 4, NetStats = 5, NetResetDrv = 6, NetFlood = 7;
    private static int netPid;
    private static nint netSender;

    private static unsafe int NetPeek(nint addr) { return *(int*)addr; }

    private static int NetAsk(int op, int arg)
    {
        if (netSender == 0)
            netSender = Heap.Alloc(4);
        if (Sys.Send(netPid, (op << 24) | (arg & 0xFFFFFF)) != 0)
            return -1000;
        while (true)
        {
            int v = Sys.Recv(netSender);
            if (NetPeek(netSender) == netPid)
                return v;
        }
    }

    // the network card: the 82574 (e1000e) that has an owner - the driver the PCI
    // manager assigned it to
    private static int NetCard()
    {
        int n = Dev.Info(0, 9, 0);
        int k = 0;
        while (k < n)
        {
            int id = Dev.Info(k, 1, 0);
            if (id == E1000Id && Dev.Info(k, 2, 0) > 0 && Dev.Info(k, 2, 0) != Sys.GetPid())
                return k;
            k = k + 1;
        }
        return -1;
    }

    private static void RunNetTest()
    {
        PxBegin();
        if (Dev.Find(E1000Id) < 0)
        {
            netPid = Dev.Info(0, 14, 0);
            PxEq(40, netPid > 0 ? 1 : 0, 1);
            if (netPid > 0)
            {
                PxEq(41, NetAsk(NetStatus, 0), 0);                 // no address
                PxEq(42, NetAsk(NetStats, 8), -1);                 // no driver
            }
            if (pxBad != 0)
                TestVerdict.Fail("net: no network card with a driver, and the stack for 127.0.0.1 does not answer ({0})", netPid);
            else
                TestVerdict.Skip("net: no network card with a driver here (an 82574, 8086:10d3) - the stack runs for 127.0.0.1 only (`test sock`)");
            return;
        }
        int e = NetCard();
        PxEq(1, e >= 0 ? 1 : 0, 1);
        netPid = -1;
        int drv = -1;
        if (e >= 0)
        {
            drv = Dev.Info(e, 2, 0);
            netPid = Dev.Info(e, 14, 0);
        }
        PxEq(2, netPid > 0 && drv > 0 && drv != netPid ? 1 : 0, 1);
        if (netPid <= 0 || drv <= 0)
        {
            TestVerdict.Fail("net: no e1000 driver ({0}) or no network stack ({1}) - DRV/E1000.ELF, SRV/NET.ELF not built?", drv, netPid);
            return;
        }
        int ip = 0;
        int t = 0;
        while (ip == 0 && t < 150)                                // DHCP: up to 15 s
        {
            ip = NetAsk(NetStatus, 0);
            if (ip == 0)
                Sys.Sleep(100);
            t = t + 1;
        }
        PxEq(3, ip, 0x0A00020F);                                   // 10.0.2.15
        PxEq(4, NetAsk(NetStats, 5), 0x0A000202);                  // gateway 10.0.2.2
        PxEq(5, NetAsk(NetStats, 6), unchecked((int)0xFFFFFF00));  // /24
        PxEq(6, NetAsk(NetStats, 7), 0x0A000203);                  // DNS 10.0.2.3
        PxEq(7, NetAsk(NetStats, 4), 1);                           // link up
        int rtt = NetAsk(NetPing, 2);
        PxEq(8, rtt >= 0 ? 1 : 0, 1);
        PxEq(21, NetAsk(NetPing, 2) >= 0 ? 1 : 0, 1);                // and again (a second echo, same boot)
        if (rtt < 0)
            Console.WriteLine("net: ping failed - send result {0}, ICMP seen {1}, last {2:X8}, sequence {3}",
                NetAsk(NetStats, 9), NetAsk(NetStats, 10), NetAsk(NetStats, 11), NetAsk(NetStats, 12));
        int got = NetAsk(NetHttp, 8099);
        PxEq(9, got > 0 ? 1 : 0, 1);
        int dns = NetAsk(NetDns, 0);
        PxEq(10, NetAsk(NetStats, 0) > 0 ? 1 : 0, 1);              // frames received
        PxEq(11, NetAsk(NetStats, 1) > 0 ? 1 : 0, 1);              // and sent
        PxEq(12, NetAsk(NetStats, 2) > 0 ? 1 : 0, 1);              // by interrupt
        PxEq(13, IrqInfo(8, 0), 0);
        PxEq(14, NetAsk(NetStats, 8), drv);                          // the stack's driver is the e1000's owner
        // the card is on MSI-X (DEV_INFO 23: 2) and its messages came in; no line
        // (INTx) is used
        int msix = Dev.Info(e, 23, 0) == 2 ? 1 : 0;
        PxEq(27, Dev.Info(e, 23, 0), 2);
        PxEq(28, Dev.Info(e, 27, 0) > 0 ? 1 : 0, 1);
        // the send ring full, again and again, while the driver empties it
        // on another CPU (netd.c linkoutput: `full`, a fence, the count
        // again): 2000 frames at once, the ring fills; the frames go out,
        // and traffic right after it is not held up (a lost wake would
        // leave it to a retransmission)
        int sent0 = NetAsk(NetStats, 1);
        int refused = NetAsk(NetFlood, 2000);
        PxEq(22, refused > 0 ? 1 : 0, 1);                            // the ring did fill
        long tf = Sys.Uptime();
        int sent1 = sent0;
        while (Sys.Uptime() - tf < 3000 && sent1 - sent0 < 2000 - refused)
        {
            sent1 = NetAsk(NetStats, 1);
            Sys.Sleep(10);
        }
        PxEq(23, sent1 - sent0 >= 2000 - refused ? 1 : 0, 1);         // every frame taken went out
        long t0 = Sys.Uptime();
        int rx0 = NetAsk(NetStats, 0), tx0 = NetAsk(NetStats, 1), irq0 = NetAsk(NetStats, 2), drop0 = NetAsk(NetStats, 3);
        PxEq(24, NetAsk(NetPing, 2) >= 0 ? 1 : 0, 1);
        int pingMs = (int)(Sys.Uptime() - t0);
        PxEq(25, NetAsk(NetHttp, 8099) > 0 ? 1 : 0, 1);
        int after = (int)(Sys.Uptime() - t0);
        Console.WriteLine("net: after the flood: ping {0} ms, http {1} ms", pingMs, after - pingMs);
        // what the driver did meanwhile: frames in / out, its interrupts, drops
        Console.WriteLine("net: after the flood: {0} frames in, {1} out, {2} interrupts", NetAsk(NetStats, 0) - rx0, NetAsk(NetStats, 1) - tx0, NetAsk(NetStats, 2) - irq0);
        Console.WriteLine("net: after the flood: {0} frames dropped", NetAsk(NetStats, 3) - drop0);
        // promptly. The ping is M12's own path (QEMU's user network answers an echo at
        // once): under 400 ms - a lost wake in the driver or the stack leaves it to
        // the next event. The HTTP also waits for the host side: QEMU's user network
        // (slirp) answered a SYN and a request 500 ms late at times with the card on
        // MSI-X (seen in a capture - M12_NETDUMP: M12 answered each frame
        // within 0.3 ms) - it keeps the bound of before, 2000 ms.
        PxEq(26, pingMs < 400 && after < 2000 ? 1 : 0, 1);
        Console.WriteLine("net: flood of 2000 frames - {0} refused by the full send ring, {1} sent; ping + http after it {2} ms",
            refused, sent1 - sent0, after);
        // the driver is restarted (NetResetDrv: it exits, the PCI manager
        // starts a new one, the stack hands it its rings): the stack is the
        // same process, keeps its address (no new DHCP) and talks again
        PxEq(15, NetAsk(NetResetDrv, 0), 0);
        int drv2 = -1;
        int w = 0;
        while (w < 100)                                               // up to 10 s
        {
            drv2 = NetAsk(NetStats, 8);
            if (drv2 > 0 && drv2 != drv && NetAsk(NetStats, 4) == 1)
                break;
            Sys.Sleep(100);
            w = w + 1;
        }
        PxEq(16, drv2 != drv && drv2 > 0 ? 1 : 0, 1);                 // a new driver
        PxEq(17, Dev.Info(e, 2, 0), drv2);                            // it owns the card
        PxEq(18, Dev.Info(e, 14, 0), netPid);                         // the stack did not change
        PxEq(19, NetAsk(NetStatus, 0), 0x0A00020F);                   // and kept 10.0.2.15
        PxEq(20, NetAsk(NetHttp, 8099) > 0 ? 1 : 0, 1);               // traffic through the new driver
        Console.Write("net: ping rtt ");
        Console.Write(rtt);
        Console.Write(" ms, http ");
        Console.Write(got);
        Console.Write(" bytes, dns example.com ");
        if (dns == -1)
            Console.WriteLine("not resolved (host offline?)");
        else
            Console.WriteLine("{0:x8}", dns);
        if (pxBad == 0)
        {
            Console.WriteLine(msix != 0 ? "net: the card is an 82574 (e1000e) on MSI-X" : "net: the card is an 82574 (e1000e), polled");
            TestVerdict.Pass("net (DRV/E1000.ELF driver + SRV/NET.ELF stack, lwIP; a driver restart kept the stack and its address; DHCP 10.0.2.15/24 gw 10.0.2.2 dns 10.0.2.3, ping {0} ms, TCP HTTP GET {1} bytes from the host; {2} checks)", rtt, got, pxChecks);
        }
        else
            TestVerdict.Fail("net: {0} of {1} checks failed (first #{2})", pxBad, pxChecks, pxFirst);
    }
}
