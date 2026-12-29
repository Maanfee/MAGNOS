namespace M12.Kernel;

/// <summary>
/// Shared words for atomics (docs/EN/SmpPlan.md stage 2). Over
/// X64 (lock cmpxchg / lock xadd / xchg, each a full barrier).
/// This class holds 32-bit addresses, so a word several CPUs change must
/// live in identity-mapped memory below 2 GB, not in a C# object: Words
/// hands them out, zeroed, from frames kept for good (lock words, counters).
/// A plain aligned 32/64-bit load or store is atomic on x64 and, under
/// its ordering (TSO), a store after the critical section is a release -
/// Load / Store are those.
/// </summary>
public static class Atomic
{
    private static long page;       // the frame words come from now
    private static int used;        // bytes of it handed out

    /// <summary>bytes (rounded up to 8) of zeroed words; 0 = no memory.
    /// After Memory.Initialize; under KLock-free boot code or a caller's lock.</summary>
    public static int Words(int bytes)
    {
        int n = (bytes + 7) & ~7;
        if (n <= 0 || n > 4096)
            return 0;
        int f = M12.Arch.Common.X64.SaveFlagsAndCli();
        if (page == 0 || used + n > 4096)
        {
            long p = Memory.AllocFrame();
            if (p == 0 || p >= 0x7FFFF000L)
            {
                M12.Arch.Common.X64.RestoreFlags(f);
                return 0;
            }
            Memory.ZeroPage(p);
            page = p;
            used = 0;
        }
        int a = (int)page + used;
        used = used + n;
        M12.Arch.Common.X64.RestoreFlags(f);
        return a;
    }

    public static int Load(int addr)
    {
        return Memory.ReadU32(addr);
    }

    public static void Store(int addr, int value)
    {
        Memory.WriteU32(addr, value);
    }

    public static long Load64(int addr)
    {
        return Memory.ReadU64(addr);
    }

    /// <summary>The old value; the word is value iff it was comparand.</summary>
    public static int CompareExchange(int addr, int value, int comparand)
    {
        return M12.Arch.Common.X64.CompareExchange32(addr, value, comparand);
    }

    /// <summary>The old value.</summary>
    public static int Exchange(int addr, int value)
    {
        return M12.Arch.Common.X64.Exchange32(addr, value);
    }

    /// <summary>The new value.</summary>
    public static int Add(int addr, int value)
    {
        return M12.Arch.Common.X64.Add32(addr, value);
    }

    public static int Increment(int addr)
    {
        return M12.Arch.Common.X64.Add32(addr, 1);
    }

    public static int Decrement(int addr)
    {
        return M12.Arch.Common.X64.Add32(addr, -1);
    }

    public static long CompareExchange64(int addr, long value, long comparand)
    {
        return M12.Arch.Common.X64.CompareExchange64(addr, value, comparand);
    }

    public static long Add64(int addr, long value)
    {
        return M12.Arch.Common.X64.Add64(addr, value);
    }

    /// <summary>PI_SPIN 0's first part: the intrinsics' results on one word
    /// (the value returned and the value left). 0 = all as documented,
    /// else the first wrong check's number.</summary>
    private static int testWords;

    public static int SelfTest()
    {
        if (testWords == 0)
            testWords = Words(16);
        int w = testWords;
        if (w == 0)
            return 1;
        Store(w, 5);
        if (CompareExchange(w, 9, 4) != 5 || Load(w) != 5)
            return 2;                                    // wrong comparand: unchanged
        if (CompareExchange(w, 9, 5) != 5 || Load(w) != 9)
            return 3;
        if (Exchange(w, -1) != 9 || Load(w) != -1)
            return 4;
        if (Increment(w) != 0 || Decrement(w) != -1)
            return 5;
        if (Add(w, 0x7FFFFFFF) != 0x7FFFFFFE)
            return 6;
        Store(w, 0x7FFFFFFF);
        if (Increment(w) != int.MinValue)
            return 7;                                    // wraps as two's complement
        int w8 = w + 8;
        Memory.WriteU64(w8, 0);                          // the last run left its value
        if (CompareExchange64(w8, 0x123456789L, 0) != 0 || Load64(w8) != 0x123456789L)
            return 8;
        if (Add64(w8, 0x100000000L) != 0x223456789L)
            return 9;
        if (Load(w) != int.MinValue)
            return 10;                                   // the 64-bit ops left the word before alone
        return 0;
    }
}
