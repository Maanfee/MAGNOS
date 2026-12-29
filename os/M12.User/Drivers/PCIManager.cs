namespace M12.User;

/// <summary>
/// /DRV/PCI.ELF - the PCI manager (Init starts it with CAP_SYS_RAWIO). The
/// PCI logic of M12 lives here, in user space: it becomes the kernel's one
/// manager (SYS_DEV MANAGER), walks every bus / device / function through
/// configuration reads, has the kernel list each function it finds (the
/// kernel probes and sizes its BARs itself - DEV_ADD), prints the table,
/// and starts the driver for each device it knows, assigning the device
/// to that driver's process (DEV_ASSIGN; the driver finds it by owner).
/// For the network card - an e1000e (82574, MSI-X) - it starts the driver (DRV/E1000.ELF) and the network stack
/// (SRV/NET.ELF), names the stack (DEV_NETSTACK) and tells it the
/// driver's pid - the two share frame rings (toolchain/net/netdrv.h).
/// With no card it knows, or no driver that works, the stack is started
/// all the same and told there is none (pid 0): sockets over 127.0.0.1 are
/// the system's own and need no card.
/// A driver or stack that dies is started again on its own (at most
/// RestartLimit times each); the kernel quiesced the device already (bus
/// mastering off) when a driver went.
/// </summary>
public static class PCIManager
{
    private const int RestartLimit = 3;

    // the drivers it knows: vendor | device << 16 -> program
    private const int IdE1000e = 0x10D38086;          // Intel 82574L (QEMU's e1000e): MSI-X (not the 82540EM: INTx only)
    private const string DriverProgram = "DRV/E1000.ELF";
    // the network stack (lwIP + the sockets), over the card's driver through
    // the rings of toolchain/net/netdrv.h; it is told the driver's pid
    private const string StackProgram = "SRV/NET.ELF";
    private const int NdMsgDriver = 0x60 << 24;       // netdrv.h ND_MSG_DRIVER | the driver's pid
    private const int NdExitReset = 3;                // netdrv.h ND_EXIT_RESET: the driver's exit after a reset

    private static int netDev = -1;
    private static int drvPid = -1;
    private static int drvStarts;
    private static int netPid = -1;                   // the stack
    private static int unlisted;                      // functions that answer, and the kernel did not list
    private static int netStarts;

    public static void Main()
    {
        // Init grants CAP_SYS_RAWIO right after starting us: until then EPERM
        int tries = 0;
        while (Dev.Call(M12.Abi.SyscallABI.DEV_MANAGER, 0, 0, 0, 0) != 0 && Sys.Errno() == 1 && tries < 100)
        {
            Sys.Sleep(10);
            tries = tries + 1;
        }
        if (Dev.Info(0, 11, 0) != Sys.GetPid())
        {
            Console.Write("pci: cannot become the PCI manager, errno=");
            Console.WriteLine(Sys.Errno());
            Announce(InitTagPci);                 // Init waits for it before the shell - every path
            return;
        }
        int n = Scan();
        Console.Write("pci: ");
        Console.Write(n);
        Console.Write(" functions listed, ");
        if (Dev.Info(0, 21, 0) == 4096)
            Console.WriteLine("ECAM 0x{0:x} (buses {1}-{2}), 4096 bytes a function",
                ((long)Dev.Info(0, 22, 1) << 32) | (uint)Dev.Info(0, 22, 0), Dev.Info(0, 22, 2), Dev.Info(0, 22, 3));
        else
            Console.WriteLine("configuration space by the ports 0xCF8/0xCFC, 256 bytes a function");
        if (unlisted > 0)
            Console.WriteLine("pci: {0} functions could not be listed, no driver can have them", unlisted);
        // the network card: an 82574 (e1000e, MSI-X) - DRV/E1000.ELF
        netDev = Dev.Find(IdE1000e);
        StartDriver();
        DriverStarted();
        // Init starts the shell only after this: the drivers are up first,
        // and the address is there - the stack's "net: ... (DHCP)" line
        // comes before the shell's prompt. A network that is not up costs
        // the boot at most NetUpMs + AddrWaitMs, never more.
        WaitAddress();
        Announce(InitTagPci);
        while (true)
        {
            int w = Sys.Wait(-1);
            if (w < 0)
            {
                Sys.Sleep(1000);
                continue;
            }
            // a wait status: the exit code, or 128 + the signal that ended it.
            // Each is started again on its own: the other keeps running (a
            // new driver gets the stack's rings; a new stack makes new ones)
            if (w == drvPid)
            {
                int st = Sys.WaitStatus();
                Console.Write("pci: the network driver is gone, status ");
                Console.WriteLine(st);
                // a reset the stack asked for (exit code ND_EXIT_RESET) is
                // recovery, not a crash: it does not count against the limit
                if (st == NdExitReset && drvStarts > 0)
                    drvStarts = drvStarts - 1;
                drvPid = -1;
                StartDriver();
                DriverStarted();
            }
            else if (w == netPid)
            {
                Console.Write("pci: the network stack is gone, status ");
                Console.WriteLine(Sys.WaitStatus());
                netPid = -1;
                StartStack();
            }
        }
    }

    // Every bus, device, function: config reads (vendor 0xFFFF = nothing
    // there; a multi-function device has header type bit 7). Each function
    // found is listed by the kernel. Returns how many.
    private static int Scan()
    {
        int found = 0;
        int bus = 0;
        while (bus < 256)
        {
            int dev = 0;
            while (dev < 32)
            {
                int v0 = Dev.CfgRead(Dev.Bdf(bus, dev, 0), 0, 2);
                if (v0 != 0xFFFF && v0 >= 0)
                {
                    int fns = 1;
                    if ((Dev.CfgRead(Dev.Bdf(bus, dev, 0), 0x0E, 1) & 0x80) != 0)
                        fns = 8;
                    int fn = 0;
                    while (fn < fns)
                    {
                        int bdf = Dev.Bdf(bus, dev, fn);
                        if (Dev.CfgRead(bdf, 0, 2) != 0xFFFF)
                        {
                            int d = Dev.Call(M12.Abi.SyscallABI.DEV_ADD, bdf, 0, 0, 0);
                            if (d >= 0)
                            {
                                Print(d, bus, dev, fn);
                                found = found + 1;
                            }
                            else
                                unlisted = unlisted + 1;
                        }
                        fn = fn + 1;
                    }
                }
                dev = dev + 1;
            }
            bus = bus + 1;
        }
        return found;
    }

    // pci: 00:03.0 8086:100e class 020000 irq 11  bar0 mem 0xfebc0000 128K  bar1 io 0xc000 64
    private static void Print(int d, int bus, int dev, int fn)
    {
        int id = Dev.Info(d, 1, 0);
        Console.Write("pci: {0:x2}:{1:x2}.{2:x1} ", bus, dev, fn);
        Console.Write("{0:x4}:{1:x4} class {2:x6}", id & 0xFFFF, (id >> 16) & 0xFFFF, Dev.Info(d, 10, 0));
        int line = Dev.Info(d, 3, 0);
        if (line >= 0)
        {
            Console.Write(" irq ");
            Console.Write(line);
        }
        int kind = Dev.Info(d, 23, 0);
        if (kind == 2)
        {
            Console.Write(" msi-x ");
            Console.Write(Dev.Info(d, 24, 0));
        }
        else if (kind == 1)
            Console.Write(" msi");
        int i = 0;
        while (i < 6)
        {
            int k = Dev.Info(d, 8, i);
            if (k == 1 || k == 2 || k == 3)
            {
                Console.Write("  bar");
                Console.Write(i);
                if (k == 3)
                    Console.Write(" io");
                else if (k == 2)
                    Console.Write(" mem64");
                else
                    Console.Write(" mem");
                long b = ((long)Dev.Info(d, 5, i) << 32) | (uint)Dev.Info(d, 4, i);
                long s = ((long)Dev.Info(d, 7, i) << 32) | (uint)Dev.Info(d, 6, i);
                Console.Write(" 0x{0:x}", b);
                if (s >= 1024)
                {
                    Console.Write(" ");
                    Console.Write(s / 1024);
                    Console.Write("K");
                }
                else
                {
                    Console.Write(" ");
                    Console.Write(s);
                }
            }
            i = i + 1;
        }
        Console.WriteLine();
    }

    // 'P' to Init: the bus is listed and its drivers started
    private const int InitTagPci = 0x500000FF;
    private const int NetUpMs = 2000;
    private const int AddrWaitMs = 5000;
    private const int NetCmdStatus = 1;               // netd.c CMD_STATUS: the address, 0 none yet
    private static nint sender;                        // Recv's sender out-buffer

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

    // A driver was just started: once it is up, the stack gets it (started
    // now, or told the new driver's pid). One that does not come up is
    // stopped - its exit brings the next start (at most RestartLimit) -
    // and no stack is started over a driver without its interrupt: the
    // network stays unavailable, the boot goes on.
    private static void DriverStarted()
    {
        if (drvPid < 0)
        {
            if (netDev >= 0)
                Console.WriteLine("pci: the network is unavailable (no working driver)");
            else
                Console.WriteLine("pci: no network card with a driver here - sockets over 127.0.0.1 only");
            if (netPid < 0)
                StartStack();
            return;
        }
        if (WaitDriverUp() == 0)
        {
            Console.WriteLine("pci: the network driver did not come up in time - stopped, started again");
            Sys.Kill(drvPid);
            return;
        }
        if (netPid < 0)
            StartStack();
        else
            TellStack();
    }

    // 1 when the driver took its device's interrupt (the last step of its
    // start - DEV_INFO 13), 0 after NetUpMs. Polled, never a blocking
    // receive.
    private static int WaitDriverUp()
    {
        int waited = 0;
        while (waited < NetUpMs)
        {
            if (Dev.Info(netDev, 13, 0) == 1)
            {
                Console.WriteLine("pci: network driver up");
                return 1;
            }
            Sys.Sleep(10);
            waited = waited + 10;
        }
        return 0;
    }

    // Until the stack has its DHCP address (at most AddrWaitMs): its status
    // (netd.c CMD_STATUS) prints the "net: ... (DHCP)" line before it
    // answers. Non-blocking receives: a stack that died costs the timeout.
    private static void WaitAddress()
    {
        if (netPid < 0 || drvPid < 0)
            return;                                    // no card: no address will come
        if (sender == 0)
            sender = Heap.Alloc(4);
        int waited = 0;
        while (waited < AddrWaitMs)
        {
            if (Sys.Send(netPid, NetCmdStatus << 24) >= 0)
            {
                int t = 0;
                while (t < 100)
                {
                    Sys.UserProbeWrite(sender, 0);
                    int v = Sys.RawSyscall(M12.Abi.SyscallABI.SYS_RECV, sender, M12.Abi.SyscallABI.RECV_NOWAIT);
                    if (v == -1 && Sys.UserProbeRead(sender) == 0)
                    {
                        // nothing queued (EAGAIN) or the receive failed: wait a little
                        Sys.Sleep(1);
                        t = t + 1;
                        continue;
                    }
                    if (Sys.UserProbeRead(sender) != netPid)
                        continue;                // not the stack's: not ours to wait for
                    // an address, not 0 (none yet) or a small -errno (-11:
                    // asked before the stack was up); 192.168.x.x is negative
                    if (v > 0 || v < -4096)
                    {
                        Console.WriteLine("pci: network address ready");
                        return;
                    }
                    break;                       // no address yet: ask again
                }
            }
            Sys.Sleep(50);
            waited = waited + 50 + 1;
        }
        Console.WriteLine("pci: no network address yet (DHCP) - the boot goes on");
    }

    // The e1000's driver (it finds its device by owner).
    private static void StartDriver()
    {
        if (netDev < 0 || drvStarts >= RestartLimit)
            return;
        drvStarts = drvStarts + 1;
        int p = Sys.Exec(DriverProgram);
        if (p < 0)
        {
            Console.WriteLine("pci: a network card found, no driver (DRV/E1000.ELF) for it");
            drvStarts = RestartLimit;
            return;
        }
        if (Dev.Call(M12.Abi.SyscallABI.DEV_ASSIGN, netDev, p, 0, 0) != 0)
        {
            Console.Write("pci: assigning the e1000 failed, errno=");
            Console.WriteLine(Sys.Errno());
        }
        drvPid = p;
        Console.Write("pci: e1000 -> driver pid ");
        Console.WriteLine(p);
    }

    // The network stack: named (SYS_NETIO is its alone), then told the driver.
    private static void StartStack()
    {
        if (netStarts >= RestartLimit)
            return;
        netStarts = netStarts + 1;
        int p = Sys.Exec(StackProgram);
        if (p < 0)
        {
            Console.WriteLine("pci: no network stack (SRV/NET.ELF)");
            netStarts = RestartLimit;
            return;
        }
        if (Dev.Call(M12.Abi.SyscallABI.DEV_NETSTACK, p, 0, 0, 0) != 0)
        {
            Console.Write("pci: naming the network stack failed, errno=");
            Console.WriteLine(Sys.Errno());
        }
        netPid = p;
        Console.Write("pci: network stack pid ");
        Console.WriteLine(p);
        TellStack();
    }

    // The stack learns its driver's pid (it sends the driver its rings), or
    // 0: there is none, 127.0.0.1 only.
    private static void TellStack()
    {
        if (netPid < 0)
            return;
        int drv = drvPid < 0 ? 0 : drvPid;
        int tries = 0;
        while (Sys.Send(netPid, NdMsgDriver | (drv & 0xFFFFFF)) < 0 && tries < 100)
        {
            Sys.Sleep(10);
            tries = tries + 1;
        }
    }
}
