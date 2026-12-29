namespace M12.Kernel;

/// <summary>
/// The kernel's random numbers: AT_RANDOM (glibc's stack-protector canary
/// and pointer guard) and getrandom(). Replaces a timer-seeded xorshift,
/// which anyone who knew the boot time could predict.
///
/// STATUS: not a certified production RNG. The construction is standard
/// (ChaCha20 DRBG, fast key erasure, health-tested inputs), but the
/// min-entropy of the TSC-jitter source - the only source on a CPU without
/// RDRAND/RDSEED, e.g. QEMU's default CPU - has not been measured
/// statistically (SP 800-90B entropy assessment). The credit below is a
/// deliberately low guess, not a measurement. docs/EN/Toolchain.md.
///
/// Entropy in:
///   * RDSEED / RDRAND, but only after their OUTPUT is verified at boot
///     (64 draws: every draw succeeds, no value repeats, not constant) -
///     the CPUID bit alone proves nothing (a broken or emulated RDRAND can
///     return the same value or fail every time). Verified: Ready at once.
///   * TSC jitter: the TSC around a data-dependent memory walk, at boot,
///     and on every timer interrupt. Every delta goes through two SP
///     800-90B-style health tests on its low byte - the repetition count
///     test (the same value 32 times in a row = stuck) and the adaptive
///     proportion test (one value more than 410 times in a window of 512 =
///     biased). A failing window credits nothing. A passing sample whose
///     delta differs from the previous one is credited 1/8 bit; Ready needs
///     256 credited bits (2048 such samples). Every sample is mixed in,
///     credited or not.
///   * the RTC wall clock at boot (no credit).
///
/// Out: ChaCha20 (RFC 8439 block function) as a DRBG with "fast key
/// erasure": before each request the pool and a fresh TSC (+ the verified
/// hardware value) are folded into the key, the output blocks follow, and
/// then one more block replaces the key - so a key read from memory later
/// cannot reproduce earlier output.
///
/// Before Ready: getrandom without GRND_INSECURE waits (GRND_NONBLOCK:
/// EAGAIN); AT_RANDOM cannot wait (exec) and is counted (Status 4). The
/// boot collection normally makes Ready true before the first process.
/// PI_ENTROPY (Status) reports all of it.
/// </summary>
public static class Entropy
{
    private static int[] key;       // 8 words
    private static int[] st;        // 16 words: the ChaCha20 input
    private static int[] x;         // 16 words: the working state
    private static int[] outw;      // 16 words: one output block
    private static long pool0, pool1;
    private static long blockCounter;

    private static int hw;          // verified hardware source: 0 none, 1 RDRAND, 2 RDSEED
    private static int creditEighths;   // credited entropy, in 1/8 bits (capped)
    private static int healthFailures;  // windows / runs that failed a health test
    private static int unseededUses;    // AT_RANDOM produced before Ready

    // health tests (on the low byte of each TSC delta)
    private const int RCT_CUTOFF = 32;
    private const int APT_WINDOW = 512, APT_CUTOFF = 410;
    private static int[] aptCounts;      // 256 counters for the current window
    private static int aptSeen;          // samples in the window
    private static int aptPending;       // credit earned in this window, granted when it passes
    private static int rctLast, rctRun;
    private static long lastDelta;
    private static long lastTsc;
    private static int walk;             // the data-dependent walk's state

    private const int READY_EIGHTHS = 256 * 8;

    public static void Initialize(long wallClock)
    {
        key = new int[8];
        st = new int[16];
        x = new int[16];
        outw = new int[16];
        aptCounts = new int[256];
        rctLast = -1;
        Mix(wallClock);
        Mix(Clock.NowMs());
        hw = VerifyHardware(CpuFeatures());
        // boot collection: jitter samples until 256 bits are credited (or a
        // generous bound - a TSC with no jitter at all never gets there)
        int n = 0;
        while (creditEighths < READY_EIGHTHS && n < 200000)
        {
            JitterSample(1);
            n = n + 1;
        }
        Reseed();
        Terminal.Write("Entropy: hardware ");
        Terminal.Write(hw);
        Terminal.Write(", jitter bits ");
        Terminal.Write(creditEighths / 8);
        Terminal.Write(", ready ");
        Terminal.Write(Ready());
        Terminal.WriteLine();
    }

    // 64 draws from what CPUID claims: all succeed, no repeat of the
    // previous value, not all equal - else the source is not used. 2 RDSEED,
    // 1 RDRAND, 0 none.
    private static int VerifyHardware(int cpuid)
    {
        int src = 0;
        if ((cpuid & 2) != 0)
            src = 2;
        else if ((cpuid & 1) != 0)
            src = 1;
        while (src > 0)
        {
            long first = Draw(src);
            long prev = first;
            int ok = 1;
            int differs = 0;
            if (first == 0)
                ok = 0;
            int i = 1;
            while (i < 64 && ok != 0)
            {
                long v = Draw(src);
                if (v == 0 || v == prev)
                    ok = 0;
                if (v != first)
                    differs = 1;
                Mix(v);
                prev = v;
                i = i + 1;
            }
            if (ok != 0 && differs != 0)
                return src;
            healthFailures = healthFailures + 1;
            src = src - 1;                   // RDSEED failed: try RDRAND
            if (src == 1 && (cpuid & 1) == 0)
                src = 0;
        }
        return 0;
    }

    /// <summary>bit 0 = RDRAND (CPUID 1, ECX[30]), bit 1 = RDSEED (CPUID 7, EBX[18]).</summary>
    private static int CpuFeatures()
    {
        int f = (M12.Arch.Common.X64.Cpuid(1, 0, 2) >> 30) & 1;
        if (M12.Arch.Common.X64.Cpuid(0, 0, 0) >= 7)
            f |= ((M12.Arch.Common.X64.Cpuid(7, 0, 1) >> 18) & 1) << 1;
        return f;
    }

    /// <summary>A random 64-bit value, or 0: the CPU had none ready in 10 tries.</summary>
    private static long RdRand()
    {
        for (int i = 0; i < 10; i++)
        {
            long v = M12.Arch.Common.X64.RdRand();
            if (v != 0)
                return v;
        }
        return 0;
    }

    private static long RdSeed()
    {
        for (int i = 0; i < 10; i++)
        {
            long v = M12.Arch.Common.X64.RdSeed();
            if (v != 0)
                return v;
            M12.Arch.Common.X64.Pause();
        }
        return 0;
    }

    private static long Draw(int src)
    {
        if (src == 2)
            return RdSeed();
        if (src == 1)
            return RdRand();
        return 0;
    }

    private static long Hardware()
    {
        return Draw(hw);
    }

    private static void Mix(long v)
    {
        pool0 = (pool0 ^ v) * -7046029254386353131L;        // 0x9E3779B97F4A7C15
        pool0 = pool0 ^ (long)((ulong)pool0 >> 29);
        pool1 = ((pool1 << 23) | (long)((ulong)pool1 >> 41)) ^ pool0;
    }

    // One TSC-jitter sample: work = 1 adds a data-dependent memory walk
    // between the reads (boot); the timer interrupt samples the TSC as it
    // finds it.
    private static void JitterSample(int work)
    {
        long t0 = M12.Arch.Common.X64.ReadTsc();
        if (work != 0)
        {
            int steps = 16 + (walk & 63);
            int i = 0;
            while (i < steps)
            {
                walk = walk * 1103515245 + 12345 + aptCounts[(walk >>> 16) & 255];
                i = i + 1;
            }
        }
        long t1 = M12.Arch.Common.X64.ReadTsc();
        long delta = t1 - t0;
        if (work == 0)
        {
            delta = t1 - lastTsc;
            lastTsc = t1;
        }
        Mix(delta);
        int changed = 0;
        if (delta != lastDelta)
            changed = 1;
        Health((int)(delta & 255), changed);
        lastDelta = delta;
    }

    // RCT + APT on one sample's low byte; credit after a whole passing window
    private static void Health(int b, int changed)
    {
        if (b == rctLast)
        {
            rctRun = rctRun + 1;
            if (rctRun == RCT_CUTOFF)
            {
                healthFailures = healthFailures + 1;
                aptPending = 0;                  // this window credits nothing
            }
        }
        else
        {
            rctLast = b;
            rctRun = 1;
        }
        aptCounts[b] = aptCounts[b] + 1;
        aptSeen = aptSeen + 1;
        if (changed != 0 && rctRun < RCT_CUTOFF)
            aptPending = aptPending + 1;         // 1/8 bit, if the window passes
        if (aptSeen < APT_WINDOW)
            return;
        int max = 0;
        int i = 0;
        while (i < 256)
        {
            if (aptCounts[i] > max)
                max = aptCounts[i];
            aptCounts[i] = 0;
            i = i + 1;
        }
        if (max > APT_CUTOFF)
            healthFailures = healthFailures + 1;
        else if (creditEighths < 1 << 20)
            creditEighths = creditEighths + aptPending;
        aptSeen = 0;
        aptPending = 0;
    }

    /// <summary>The timer interrupt (Timer.Tick, the BSP): one TSC sample.</summary>
    public static void OnTick()
    {
        if (key == null)
            return;
        JitterSample(0);
    }

    public static int Ready()
    {
        if (key == null)
            return 0;
        if (hw != 0 || creditEighths >= READY_EIGHTHS)
            return 1;
        return 0;
    }

    /// <summary>PI_ENTROPY: 0 ready, 1 verified hardware source (0 none, 1
    /// RDRAND, 2 RDSEED), 2 credited jitter bits, 3 health-test failures, 4
    /// AT_RANDOM values produced before Ready.</summary>
    public static int Status(int what)
    {
        if (what == 0)
            return Ready();
        if (what == 1)
            return hw;
        if (what == 2)
            return creditEighths / 8;
        if (what == 3)
            return healthFailures;
        return unseededUses;
    }

    private static int Rotl(int v, int n)
    {
        return (v << n) | (v >>> (32 - n));
    }

    private static void Quarter(int a, int b, int c, int d)
    {
        x[a] = x[a] + x[b]; x[d] = Rotl(x[d] ^ x[a], 16);
        x[c] = x[c] + x[d]; x[b] = Rotl(x[b] ^ x[c], 12);
        x[a] = x[a] + x[b]; x[d] = Rotl(x[d] ^ x[a], 8);
        x[c] = x[c] + x[d]; x[b] = Rotl(x[b] ^ x[c], 7);
    }

    // one ChaCha20 block of (key, blockCounter) into outw
    private static void Block()
    {
        st[0] = 0x61707865;
        st[1] = 0x3320646e;
        st[2] = 0x79622d32;
        st[3] = 0x6b206574;
        int i = 0;
        while (i < 8)
        {
            st[4 + i] = key[i];
            i = i + 1;
        }
        st[12] = (int)blockCounter;
        st[13] = (int)(blockCounter >> 32);
        st[14] = 0;
        st[15] = 0;
        blockCounter = blockCounter + 1;
        i = 0;
        while (i < 16)
        {
            x[i] = st[i];
            i = i + 1;
        }
        int r = 0;
        while (r < 10)
        {
            Quarter(0, 4, 8, 12);
            Quarter(1, 5, 9, 13);
            Quarter(2, 6, 10, 14);
            Quarter(3, 7, 11, 15);
            Quarter(0, 5, 10, 15);
            Quarter(1, 6, 11, 12);
            Quarter(2, 7, 8, 13);
            Quarter(3, 4, 9, 14);
            r = r + 1;
        }
        i = 0;
        while (i < 16)
        {
            outw[i] = x[i] + st[i];
            i = i + 1;
        }
    }

    // the pool (+ a fresh TSC and hardware value) into the key, then one
    // block replaces it
    private static void Reseed()
    {
        Mix(M12.Arch.Common.X64.ReadTsc());
        Mix(Hardware());
        key[0] = key[0] ^ (int)pool0;
        key[1] = key[1] ^ (int)(pool0 >> 32);
        key[2] = key[2] ^ (int)pool1;
        key[3] = key[3] ^ (int)(pool1 >> 32);
        key[4] = key[4] ^ creditEighths;
        Rekey();
    }

    private static void Rekey()
    {
        Block();
        int i = 0;
        while (i < 8)
        {
            key[i] = outw[i];
            i = i + 1;
        }
        Wipe();
    }

    // Fast key erasure holds only if nothing else keeps what the old key
    // made: the ChaCha input (st: a copy of the OLD key), the working state
    // and the output block (x, outw: keystream) and the copy-out buffer are
    // cleared after every rekey.
    private static void Wipe()
    {
        int i = 0;
        while (i < 16)
        {
            st[i] = 0;
            x[i] = 0;
            outw[i] = 0;
            i = i + 1;
        }
        if (blockBuf != 0)
        {
            i = 0;
            while (i < 64)
            {
                Memory.WriteU32(blockBuf + i, 0);
                i = i + 4;
            }
        }
    }

    private static long blockBuf;               // one 64-byte block, copied out at once

    /// <summary>getrandom: at most this many bytes per call. Linux allows a
    /// short count (up to 256 bytes it always returns the full request, and
    /// this keeps that). The syscall runs with interrupts off on one core:
    /// 32 MB in one call held the timer and the scheduler off for seconds.</summary>
    public const int MAX_PER_CALL = 4096;

    /// <summary>len random bytes to the current process's user memory at
    /// userPtr: the bytes written. A fault part way stops there and returns
    /// what was written (Linux getrandom: a short count, the caller loops);
    /// -1 only if not even the first byte could be written (EFAULT).</summary>
    public static int FillUser(long userPtr, int len)
    {
        if (len > MAX_PER_CALL)
            len = MAX_PER_CALL;
        if (blockBuf == 0)
            blockBuf = Memory.AllocFrame();
        if (blockBuf == 0)
            return -1;
        Reseed();
        int done = 0;
        while (done < len)
        {
            Block();
            int i = 0;
            while (i < 16)
            {
                Memory.WriteU32(blockBuf + i * 4, outw[i]);
                i = i + 1;
            }
            // a block at a time, never across a page boundary: a fault stops
            // exactly at the first page that cannot be written (short count)
            int chunk = 64;
            if (chunk > len - done)
                chunk = len - done;
            int toPage = 4096 - (int)((userPtr + done) & 4095);
            if (chunk > toPage)
                chunk = toPage;
            if (UserCopy.CopyToUser(userPtr + done, blockBuf, chunk) != UserCopy.OK)
            {
                Rekey();
                if (done == 0)
                    return -1;
                return done;
            }
            done = done + chunk;
        }
        Rekey();
        return len;
    }

    /// <summary>8 random bytes (kernel use: AT_RANDOM).</summary>
    public static long Next64()
    {
        if (Ready() == 0)
            unseededUses = unseededUses + 1;     // exec cannot wait: counted (Status 4)
        Reseed();
        Block();
        long v = ((long)outw[1] << 32) | (long)(uint)outw[0];
        Rekey();
        return v;
    }
}
