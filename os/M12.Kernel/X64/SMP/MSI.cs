namespace M12.Kernel;

/// <summary>
/// Message-signaled interrupts (MSI / MSI-X): the vectors. A device writes a
/// (address, data) pair to raise one - the address names a CPU's local APIC,
/// the data an interrupt vector - so each device, and each queue of a
/// device, has an interrupt of its own: no line, no I/O APIC, no sharing, and
/// no acknowledge (a message is an edge; nothing stays asserted).
///
/// Here: 64 vectors (InterruptVectors.MsiBase .. + 63, irq.asm msi_stub_i ->
/// OnMsi(i)), each owned by at most one device's one message. Programming the
/// device (the capability, the MSI-X table) is Core/PCI.cs's, which is the
/// only caller of Alloc / FreeDevice: user space names a device's message
/// index, never an address or a vector.
///
/// Delivery: the owner process gets a notification bit (Process.Notify), one
/// of its own for each vector. CPUs: each vector goes to the next online CPU
/// in turn (its x2APIC ID must fit the message's 8 bits - with no interrupt
/// remapping that is all a message can name).
///
/// A vector with no owner that fires (a message still in flight when its
/// device was stopped) is counted as stray and acknowledged - nothing else.
///
/// Reuse. A message names its vector only, not who sent it, so a vector whose
/// old message may still arrive must not get a new owner. A freed vector is
/// RETIRED, in steps (Reclaim), and free again only after the last:
///   1 (PCI.MsiOff, before) the device was told to send no more, and that was
///     read back: the read's answer cannot overtake the device's own writes,
///     so a message it sent has left the bus. A device that does not confirm it:
///     the vector is LOST - never reused, like its DMA buffers;
///   2 RetireMs: from the bus to the target CPU's local APIC;
///   3 a sync IPI to that CPU, on a vector of a lower priority class than
///     every message: the CPU takes it only when no message is pending or in
///     service on it (a handler ends its message's service at its end), so its
///     answer says that CPU has handled them all. One sync at a time per CPU,
///     so an answer is always to the question asked last.
/// Nothing waits: the steps are taken by later calls (Alloc, Info). A CPU that
/// never answers keeps its vectors retired. With no free vector but retired
/// ones Alloc says so (-2, EAGAIN: try again), else -1 (ENOSPC).
/// Locking: KLock.Irq (then Notify inside), as the lines. The sync's two words
/// per CPU are atomic: its handler takes no lock.
/// </summary>
public static class MSI
{
    public const int Vectors = InterruptVectors.MsiCount;

    private static int[] device;         // [v] the device (Core/PCI.cs index), -1 no owner
    private static int[] state;          // [v] Free / Used / Retired / Syncing / Lost
    private static long[] since;         // [v] Retired: when (Clock.NowMs)
    private static int[] gen;            // [v] Syncing: the sync of its CPU that answers for it
    private static int[] syncWords;      // [cpu] its two atomic words: +0 syncs sent, +4 answered
    private const int Free = 0, Used = 1, Retired = 2, Syncing = 3, Lost = 4;
    public const int RetireMs = 10;
    private static int only = -1;        // `test msi`: the one vector Alloc may give, -1 any
    private static int[] message;        // [v] its message / MSI-X table index
    private static int[] owner;          // [v] the process slot notified
    private static int[] bit;            // [v] its notification bit (0..28)
    private static int[] cpu;            // [v] the CPU it goes to
    private static int[] count;          // [v] interrupts taken since it was bound
    private static int next;             // where the next search starts
    private static int nextCpu;
    private static int strays;
    private static int taken;

    /// <summary>InterruptController.Initialize, before interrupts are on.</summary>
    public static void Initialize()
    {
        device = new int[Vectors];
        message = new int[Vectors];
        owner = new int[Vectors];
        bit = new int[Vectors];
        cpu = new int[Vectors];
        count = new int[Vectors];
        state = new int[Vectors];
        since = new long[Vectors];
        gen = new int[Vectors];
        int v = 0;
        while (v < Vectors)
        {
            device[v] = -1;
            owner[v] = -1;
            v = v + 1;
        }
    }

    // the next online CPU a message can name, -1 none
    private static int PickCpu()
    {
        int n = SMP.CpuCount();
        int k = 0;
        while (k < n)
        {
            int c = nextCpu % n;
            nextCpu = c + 1;
            int id = SMP.ApicIdOf(c);
            if (SMP.IsOnline(c) != 0 && id >= 0 && id < 255)
                return c;
            k = k + 1;
        }
        return -1;
    }

    /// <summary>Boot, after SMP.Discover and Memory: the sync words, one pair
    /// per CPU (frames). Without them (no memory) no vector is ever reused.</summary>
    public static void InitializeSync()
    {
        int[] w = new int[SMP.CpuCount()];
        int c = 0;
        while (c < w.Length)
        {
            w[c] = Atomic.Words(8);
            if (w[c] == 0)
                return;
            c = c + 1;
        }
        syncWords = w;
    }

    // The steps of the retired vectors that are due (see the class). Under
    // KLock.Irq. A sync goes out only when the CPU's last one is answered.
    private static void Reclaim()
    {
        if (syncWords == null)
            return;
        long now = Clock.NowMs();
        int v = 0;
        while (v < Vectors)
        {
            if (state[v] == Syncing && Atomic.Load(syncWords[cpu[v]] + 4) - gen[v] >= 0)
                state[v] = Free;
            v = v + 1;
        }
        int c = 0;
        while (c < syncWords.Length)
        {
            int w = syncWords[c];
            int sent = Atomic.Load(w);
            if (sent == Atomic.Load(w + 4) && SMP.IsOnline(c) != 0)
            {
                int due = 0;
                v = 0;
                while (v < Vectors)
                {
                    if (state[v] == Retired && cpu[v] == c && now - since[v] >= RetireMs)
                    {
                        state[v] = Syncing;
                        gen[v] = sent + 1;
                        due = due + 1;
                    }
                    v = v + 1;
                }
                if (due != 0)
                {
                    Atomic.Store(w, sent + 1);
                    LAPIC.SendFixed(SMP.ApicIdOf(c), InterruptVectors.MsiSync);
                }
            }
            c = c + 1;
        }
    }

    /// <summary>msi_sync_stub (no lock): this CPU has no message left that was
    /// sent before the last sync to it.</summary>
    public static void OnSync()
    {
        int c = SMP.CurrentCpu();
        int[] w = syncWords;
        if (w != null && c >= 0 && c < w.Length)
            Atomic.Store(w[c] + 4, Atomic.Load(w[c]));
        LAPIC.SendEoi();
    }

    // v has no owner any more. Under KLock.Irq.
    private static void Retire(int v, int confirmed)
    {
        device[v] = -1;
        owner[v] = -1;
        state[v] = confirmed != 0 ? Retired : Lost;
        since[v] = Clock.NowMs();
    }

    /// <summary>A vector for message `msg` of device d, delivered to process
    /// slot `pid` as notification bit `b`. The vector index; -1 none left, -2
    /// none now, but retired ones will be.</summary>
    public static int Alloc(int d, int msg, int pid, int b)
    {
        if (device == null)
            return -1;
        int f = KLock.Acquire(KLock.Irq);
        Reclaim();
        int found = -1;
        int retired = 0;
        int k = 0;
        while (k < Vectors && found < 0)
        {
            int v = (next + k) % Vectors;
            if (only < 0 || v == only)
            {
                if (state[v] == Free)
                    found = v;
                else if (state[v] == Retired || state[v] == Syncing)
                    retired = retired + 1;
            }
            k = k + 1;
        }
        int c = -1;
        if (found >= 0)
            c = PickCpu();
        if (c < 0)
            found = -1;
        if (found >= 0)
        {
            next = (found + 1) % Vectors;
            message[found] = msg;
            bit[found] = b;
            cpu[found] = c;
            count[found] = 0;
            owner[found] = pid;
            device[found] = d;
            state[found] = Used;
        }
        else if (retired != 0)
            found = -2;
        KLock.Release(KLock.Irq, f);
        return found;
    }

    /// <summary>Every vector of device d is retired (its messages were turned
    /// off first: confirmed 1), or lost (the device did not confirm it). How
    /// many there were.</summary>
    public static int FreeDevice(int d, int confirmed)
    {
        if (device == null)
            return 0;
        int f = KLock.Acquire(KLock.Irq);
        int n = 0;
        int v = 0;
        while (v < Vectors)
        {
            if (device[v] == d)
            {
                Retire(v, confirmed);
                n = n + 1;
            }
            v = v + 1;
        }
        KLock.Release(KLock.Irq, f);
        return n;
    }

    /// <summary>One vector, as FreeDevice (a message that could not be programmed).</summary>
    public static void FreeVector(int v, int confirmed)
    {
        int f = KLock.Acquire(KLock.Irq);
        Retire(v, confirmed);
        KLock.Release(KLock.Irq, f);
    }

    /// <summary>`test msi` (PCI.Info 30): the vector's message arrives at its
    /// CPU now, as if its device had sent it (the same interrupt: a fixed one on
    /// that vector).</summary>
    public static void TestRaise(int v)
    {
        LAPIC.SendFixed(SMP.ApicIdOf(cpu[v]), InterruptVectors.MsiBase + v);
    }

    /// <summary>`test msi` (PCI.FirmwareTest): a vector no device has, the last
    /// one Alloc would give; -1 none.</summary>
    public static int TestFree()
    {
        int f = KLock.Acquire(KLock.Irq);
        int found = -1;
        int k = 1;
        while (k <= Vectors && found < 0)
        {
            int v = (next + Vectors - k) % Vectors;
            if (state[v] == Free)
                found = v;
            k = k + 1;
        }
        KLock.Release(KLock.Irq, f);
        return found;
    }

    /// <summary>`test msi`, after it made a device not confirm: the lost vectors
    /// are retired (the test knows its device is off). How many.</summary>
    public static int TestUnlose()
    {
        int f = KLock.Acquire(KLock.Irq);
        int n = 0;
        int v = 0;
        while (v < Vectors)
        {
            if (state[v] == Lost)
            {
                state[v] = Retired;
                since[v] = Clock.NowMs();
                n = n + 1;
            }
            v = v + 1;
        }
        KLock.Release(KLock.Irq, f);
        return n;
    }

    /// <summary>`test msi`: Alloc gives vector v only; -1 any again.</summary>
    public static void TestOnly(int v)
    {
        only = v;
    }

    /// <summary>The vector index bound to message `msg` of device d, -1 none.</summary>
    public static int Find(int d, int msg)
    {
        if (device == null)
            return -1;
        int v = 0;
        while (v < Vectors)
        {
            if (device[v] == d && message[v] == msg)
                return v;
            v = v + 1;
        }
        return -1;
    }

    /// <summary>Vectors bound to device d.</summary>
    public static int CountOf(int d)
    {
        if (device == null)
            return 0;
        int n = 0;
        int v = 0;
        while (v < Vectors)
        {
            if (device[v] == d)
                n = n + 1;
            v = v + 1;
        }
        return n;
    }

    /// <summary>The notification bits process slot pid's vectors use.</summary>
    public static int BitsOf(int pid)
    {
        if (device == null)
            return 0;
        int bits = 0;
        int v = 0;
        while (v < Vectors)
        {
            if (device[v] >= 0 && owner[v] == pid)
                bits = bits | (1 << bit[v]);
            v = v + 1;
        }
        return bits;
    }

    public static int Bit(int v)
    {
        return 1 << bit[v];
    }

    /// <summary>The message's address (low half; the high one is 0): the local
    /// APIC of the vector's CPU, physical destination.</summary>
    public static int Address(int v)
    {
        return unchecked((int)0xFEE00000) | (SMP.ApicIdOf(cpu[v]) << 12);
    }

    /// <summary>The message's data: the vector, fixed delivery, edge.</summary>
    public static int Data(int v)
    {
        return InterruptVectors.MsiBase + v;
    }

    /// <summary>msi_stub_v (irq.asm; interrupts off, the big kernel lock held).</summary>
    public static void OnMsi(int v)
    {
        Bkl.HoldForEntry(5);                    // `test bkltop`: a device interrupt
        int f = KLock.Acquire(KLock.Irq);       // then Notify inside: slot order
        taken = taken + 1;
        if (device != null && v >= 0 && v < Vectors && device[v] >= 0)
        {
            count[v] = count[v] + 1;
            Process.Notify(owner[v], 1 << bit[v]);
        }
        else
            strays = strays + 1;
        KLock.Release(KLock.Irq, f);
        LAPIC.SendEoi();
    }

    /// <summary>DEV_INFO 25-27 (message msg of device d): 0 its interrupt
    /// vector, 1 its CPU, 2 the interrupts taken; -1 not bound.</summary>
    public static int DeviceInfo(int d, int msg, int what)
    {
        int v = Find(d, msg);
        if (v < 0)
            return -1;
        if (what == 0)
            return InterruptVectors.MsiBase + v;
        if (what == 1)
            return cpu[v];
        return count[v];
    }

    /// <summary>PI_IRQ 13-17: vectors in use, strays, interrupts taken; retired
    /// (their due steps taken first), lost.</summary>
    public static int Info(int what)
    {
        if (what == 1)
            return strays;
        if (what == 2)
            return taken;
        if (device == null)
            return 0;
        int n = 0;
        int f = KLock.Acquire(KLock.Irq);
        if (what == 3)
            Reclaim();
        int v = 0;
        while (v < Vectors)
        {
            if (what == 0 && state[v] == Used)
                n = n + 1;
            if (what == 3 && (state[v] == Retired || state[v] == Syncing))
                n = n + 1;
            if (what == 4 && state[v] == Lost)
                n = n + 1;
            v = v + 1;
        }
        KLock.Release(KLock.Irq, f);
        return n;
    }
}
