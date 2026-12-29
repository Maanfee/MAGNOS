namespace M12.User;

/// <summary>
/// Light Input Manager: owns ONE shared Port that acts as the system input
/// queue. keyboard.elf, the keyboard driver (and any future producer - mouse, etc.) only ever
/// PortSend()s into this queue; it never learns, stores, or depends on a
/// consumer's pid. The current consumer (normally the shell) is wired in
/// -and can be re-wired later, e.g. after a shell restart- purely by
/// PortSend-ing a tagged control word into the SAME queue, so the whole
/// control-plane/data-plane split rides on one primitive with no extra
/// kernel syscalls.
///
/// Wire format on the shared port (all values from Sys.PortRecv):
///   0..255            -> raw key byte, buffered and forwarded to the
///                        current consumer's mailbox (Sys.Send).
///   0x53000000 | pid  -> control word ("SET_CONSUMER"): route future keys
///                        to this pid from now on. Sent by Init today; a
///                        future window manager/focus tracker could send
///                        the same word to move input focus.
///   0x4B000000 | pid  -> control word ("SET_PRODUCER", 'K'): the keyboard
///                        driver Init started - the only process whose key
///                        bytes are taken.
///
/// Who may send what: a port handle is no permission
/// (16 bits, guessable; this port is not a system server's, so any process
/// may PortSend to it) and the keys are typed into the console terminal,
/// whose shell has CAP_SYS_ADMIN. So the sender (PortRecv's) decides: control
/// words only from the parent (Init), key bytes only from the producer Init
/// named; anything else is dropped (counted, said once).
///
/// Announces its port to Init as 0x49000000|port ('I' = Input), same
/// convention as Console (0x43) and Keyboard (0x4B).
/// </summary>
public static class InputManager
{
    private const int Cap = 128;
    private const int CTRL_SET_CONSUMER = 0x53000000; // 'S'
    private const int CTRL_SET_PRODUCER = 0x4B000000; // 'K'

    public static void Main()
    {
        Console.WriteLine("input: service up");

        int port = Sys.PortCreate();
        if (port < 0)
        {
            Console.WriteLine("input: port fail");
            while (true)
                Sys.Yield();
        }
        Console.Write("input: port=");
        Console.Write(port);
        Console.WriteLine();

        Announce(0x49000000 | (port & 0xFFFF));

        nint ring = Heap.Alloc(Cap);
        if (ring == 0)
        {
            Console.WriteLine("input: no ring");
            while (true)
                Sys.Yield();
        }

        int head = 0;
        int tail = 0;
        int count = 0;
        int consumerPid = -1;
        // The console terminal's master side (Init opened /DEV/TTYM0 and
        // shared it): keys are typed into the terminal (docs/EN/TTY.md) - the
        // line discipline, echo and Ctrl-C live there, not in any consumer.
        // Without it, the old routing to a consumer's mailbox.
        int ttyM = Sys.InheritedFd();
        nint one = Heap.Alloc(4);
        nint fromBuf = Heap.Alloc(4);
        int parent = Sys.GetPpid();
        int producerPid = -1;
        int dropped = 0;

        while (true)
        {
            // Blocks until keyboard (or a future producer, or Init's
            // control word) pushes something into the shared queue.
            int data = Sys.PortRecv(port, fromBuf);
            if (data < 0)
            {
                Sys.Yield();
                continue;
            }
            int from = Sys.UserProbeRead(fromBuf);

            if (from == parent && ((data >> 24) & 255) == 0x53)
            {
                consumerPid = data & 0xFFFFFF;
            }
            else if (from == parent && ((data >> 24) & 255) == 0x4B)
            {
                producerPid = data & 0xFFFFFF;
            }
            else if (from != producerPid || producerPid <= 0 || (data & unchecked((int)0xFFFFFF00)) != 0)
            {
                // not Init's control word, not the keyboard's key byte
                dropped = dropped + 1;
                if (dropped == 1)
                {
                    Console.Write("input: a message from pid ");
                    Console.Write(from);
                    Console.WriteLine(" dropped (only Init and the keyboard driver it named may send here)");
                }
                continue;
            }
            else
            {
                int b = data & 255;
                if (count == Cap)
                {
                    // Drop oldest key, keep newest input.
                    head = head + 1;
                    if (head >= Cap)
                        head = 0;
                    count = count - 1;
                }
                Poke(ring + tail, b);
                tail = tail + 1;
                if (tail >= Cap)
                    tail = 0;
                count = count + 1;
            }

            // Drain buffered keys to whoever is currently the consumer.
            // If no consumer is wired yet (or it's momentarily busy), keys
            // simply stay queued here - the shared queue IS the buffer, so
            // nothing is lost and the keyboard never notices either way.
            if (ttyM >= 0)
            {
                // A full terminal input queue makes this write wait: keys
                // stay queued (here, then in the port), never dropped by it.
                while (count > 0)
                {
                    Poke(one, Peek(ring + head));
                    if (Sys.FWrite(ttyM, one, 1) != 1)
                        break;
                    head = head + 1;
                    if (head >= Cap)
                        head = 0;
                    count = count - 1;
                }
            }
            else if (consumerPid >= 0)
            {
                while (count > 0)
                {
                    int ch = Peek(ring + head);
                    int r = Sys.Send(consumerPid, ch);
                    if (r < 0)
                        break;
                    head = head + 1;
                    if (head >= Cap)
                        head = 0;
                    count = count - 1;
                }
            }
        }
    }

    private static void Poke(nint addr, int val)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        int w = Sys.UserProbeRead(al);
        int mask = 255 << sh;
        w = (w & (-1 - mask)) | ((val & 255) << sh);
        Sys.UserProbeWrite(al, w);
    }

    private static int Peek(nint addr)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        return (Sys.UserProbeRead(al) >> sh) & 255;
    }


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

}
