namespace M12.User;

/// <summary>
/// `test inputauth` (no capability - it is what an
/// ordinary process could do): the keyboard path takes its wiring and its keys
/// only from the processes meant to send them. The test starts its own copies
/// of DRV/KEYBOARD.ELF and SRV/INPUT.ELF - the test is their parent, so it
/// plays Init - and a forked child forges messages to them first:
///   A the keyboard driver: the forger's UsbMsg.DriverPid (its own pid as
///     XHCI.ELF) and 'K' (its own port as the input port) reach the driver
///     before the parent's: dropped - the driver subscribes at the parent's
///     XHCI.ELF (the test), not at the forger's; a report from the test
///     becomes the key 'a' on the test's port, nothing on the forger's;
///   B the Input Manager: the parent names a producer (another child) and
///     itself as the consumer; the forger then sends a key byte, a consumer
///     word with its own pid and a producer word with its own pid: dropped -
///     the producer's key reaches the test, nothing reaches the forger, the
///     forger's key never arrives.
/// Without the checks (Keyboard.WaitForInputPort, InputManager's sender test)
/// the forger got the subscription and the keys.
/// </summary>
public static partial class Test
{
    private const int IaDone = 0x46000001;     // 'F': the forger sent its messages
    private const int IaGo = 0x47000001;       // 'G': the producer may send

    // the next mailbox message from pid `from` equal to `want` (mask: the
    // bits compared), within ms; the whole message, or -1
    private static int IaWaitFrom(nint sb, int from, int want, int mask, int ms)
    {
        long t0 = Sys.Uptime();
        while (Sys.Uptime() - t0 < ms)
        {
            int m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV, sb, M12.Abi.SyscallABI.RECV_NOWAIT, 0);
            if (m == -1)
                Sys.Sleep(5);
            else if (Sys.UserProbeRead(sb) == from && (m & mask) == want)
                return m;
        }
        return -1;
    }

    // the first message on my port `port` within ms, -1 none
    private static int IaPortWait(int port, nint sb, int ms)
    {
        long t0 = Sys.Uptime();
        while (Sys.Uptime() - t0 < ms)
        {
            int d = Sys.PortRecv(port | M12.Abi.SyscallABI.PORT_RECV_NOWAIT, sb);
            if (d != -1)
                return d;
            Sys.Sleep(5);
        }
        return -1;
    }

    private static void IaReport(int k, int key)
    {
        Sys.Send(k, (UsbMsg.Report0 << 24) | (key << 8));    // modifiers 0, key 1, key 2 0
        Sys.Send(k, UsbMsg.Report1 << 24);
        Sys.Send(k, UsbMsg.Report2 << 24);                   // the report is whole
    }

    // A: 0 passed, else the step that failed
    private static int IaKeyboard(nint sb)
    {
        int me = Sys.GetPid();
        int real = Sys.PortCreate();
        if (real < 0)
            return 1;
        int k = Sys.Exec("DRV/KEYBOARD.ELF");
        if (k < 0)
            return 2;
        int step = 0;
        if (IaWaitFrom(sb, k, 0x4B0000FF, -1, 5000) == -1)
            step = 3;                                        // its announce to its parent
        int f = step == 0 ? Sys.Fork() : -1;
        if (f == 0)
        {
            // the forger: its pid as XHCI.ELF, its port as the input port
            nint fsb = Heap.Alloc(8);
            int fp = Sys.PortCreate();
            Sys.Send(k, (UsbMsg.DriverPid << 24) | Sys.GetPid());
            Sys.Send(k, 0x4B000000 | (fp & 0xFFFF));
            Sys.Send(me, IaDone);
            int got = 0;
            if (IaWaitFrom(fsb, k, UsbMsg.SubscribeKeyboard, -1, 2500) != -1)
                got = got | 1;                               // subscribed at the forger
            if (fp >= 0 && IaPortWait(fp, fsb, 500) != -1)
                got = got | 2;                               // keys on the forger's port
            Sys.ExitStatus(got);
        }
        if (step == 0 && f < 0)
            step = 4;
        if (step == 0 && IaWaitFrom(sb, f, IaDone, -1, 5000) == -1)
            step = 5;
        if (step == 0)
        {
            // the parent's (Init's) wiring, after the forger's
            Sys.Send(k, (UsbMsg.DriverPid << 24) | me);
            Sys.Send(k, 0x4B000000 | (real & 0xFFFF));
            if (IaWaitFrom(sb, k, UsbMsg.SubscribeKeyboard, -1, 3000) == -1)
                step = 6;                                    // not subscribed at the parent's XHCI.ELF
        }
        if (step == 0)
        {
            IaReport(k, 4);                                  // usage 4: 'a' pressed
            IaReport(k, 0);                                  // released
            int key = IaPortWait(real, sb, 3000);
            Console.WriteLine("inputauth: A the key on the parent's port {0}", key);
            if (key != 97)
                step = 7;
        }
        if (f > 0)
        {
            int st = PxWaitStatus(f);
            Console.WriteLine("inputauth: A the forger: subscribed {0}, keys {1}", st & 1, (st >> 1) & 1);
            if (step == 0 && st != 0)
                step = st == 2 ? 9 : 8;                      // 8: subscribed at the forger, 9: keys to it
        }
        Sys.Kill(k);
        Sys.Wait(k);
        return step;
    }

    // B: 0 passed, else the step that failed
    private static int IaInput(nint sb)
    {
        int me = Sys.GetPid();
        int im = Sys.Exec("SRV/INPUT.ELF");
        if (im < 0)
            return 21;
        int step = 0;
        int ann = IaWaitFrom(sb, im, 0x49000000, unchecked((int)0xFF000000), 5000);
        int port = ann & 0xFFFF;
        if (ann == -1)
            step = 22;
        int prod = step == 0 ? Sys.Fork() : -1;
        if (prod == 0)
        {
            // the producer Init named: one key when told
            nint psb = Heap.Alloc(8);
            if (IaWaitFrom(psb, me, IaGo, -1, 10000) != -1)
                Sys.PortSend(port, 121);                     // 'y'
            Sys.ExitStatus(0);
        }
        if (step == 0 && prod < 0)
            step = 23;
        if (step == 0)
        {
            Sys.PortSend(port, 0x4B000000 | prod);           // the producer (from the parent)
            Sys.PortSend(port, 0x53000000 | me);             // the consumer
        }
        int f = step == 0 ? Sys.Fork() : -1;
        if (f == 0)
        {
            // the forger: a key, then itself as consumer and producer, a key
            nint fsb = Heap.Alloc(8);
            int self = Sys.GetPid();
            Sys.PortSend(port, 120);                         // 'x'
            Sys.PortSend(port, 0x53000000 | self);
            Sys.PortSend(port, 0x4B000000 | self);
            Sys.PortSend(port, 120);
            Sys.Send(me, IaDone);
            int got = IaWaitFrom(fsb, im, 0, 0, 2500) != -1 ? 1 : 0;   // any key routed to the forger
            Sys.ExitStatus(got);
        }
        if (step == 0 && f < 0)
            step = 24;
        if (step == 0 && IaWaitFrom(sb, f, IaDone, -1, 5000) == -1)
            step = 25;
        if (step == 0)
        {
            Sys.Send(prod, IaGo);
            int key = IaWaitFrom(sb, im, 0, 0, 3000);
            int more = IaWaitFrom(sb, im, 0, 0, 500);
            Console.WriteLine("inputauth: B the keys at the consumer: {0}, then {1}", key, more);
            if (key != 121)
                step = key == 120 ? 26 : 27;                 // 26: the forger's key arrived first
            else if (more != -1)
                step = 28;                                   // a key more: the forger's
        }
        if (f > 0)
        {
            int st = PxWaitStatus(f);
            Console.WriteLine("inputauth: B keys routed to the forger {0}", st);
            if (step == 0 && st != 0)
                step = 29;
        }
        if (prod > 0)
            PxWaitStatus(prod);
        Sys.Kill(im);
        Sys.Wait(im);
        return step;
    }

    private static void RunInputAuthTest()
    {
        nint sb = Heap.Alloc(8);
        int a = IaKeyboard(sb);
        int b = IaInput(sb);
        if (a != 0)
            TestVerdict.Fail("inputauth: A the keyboard driver took a forger's wiring or lost the parent's: step {0}", a);
        else if (b != 0)
            TestVerdict.Fail("inputauth: B the Input Manager took a forger's key or control word: step {0}", b);
        else
            TestVerdict.Pass("inputauth (the keyboard driver and the Input Manager take wiring only from their parent and keys only from the producer it named: a forger's messages sent first were dropped)");
    }
}
