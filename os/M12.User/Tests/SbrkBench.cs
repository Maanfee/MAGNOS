namespace M12.User;

/// <summary>
/// `test sbrkbench` (a measure, not in `test all`): what growing the heap
/// costs, and where. For 1, 16 and 64 MB: sbrk(+size) (the kernel's time
/// in it: Prof section 14, PI_SMP 84 / 314), then a write to every page
/// (the first touch: a copy-on-write fault if the grow mapped the zero
/// frame), then sbrk(-size) (Prof 15). Nothing is allocated between the
/// grow and the shrink (the runtime's own heap may sit right below the
/// break). Each step in microseconds per page; the grow also as one call -
/// it holds the big kernel lock for all of it.
/// </summary>
public static class SbrkBench
{
    private const int Page = 4096;

    public static unsafe void Run()
    {
        int ok = 1;
        int mb = 1;
        while (mb <= 64)
        {
            int size = mb * 1024 * 1024;
            int pages = size / Page;
            int g0 = Prof(14);
            int s0 = Prof(15);
            nint baseAddr = Sys.Sbrk(size);
            int g1 = Prof(14);
            int touchMs = 0;
            int bad = 0;
            if (baseAddr == -1)
                ok = 0;
            else
            {
                // the grow's pages start page-aligned at the old break's next page
                nint first = (baseAddr + Page - 1) & -Page;
                long t = Sys.Uptime();
                nint p = first;
                while (p + 4 <= baseAddr + size)
                {
                    int* w = (int*)p;
                    if (*w != 0)
                        bad = bad + 1;          // fresh heap reads zero
                    *w = (int)p;
                    p = p + Page;
                }
                touchMs = (int)(Sys.Uptime() - t);
                p = first;
                while (p + 4 <= baseAddr + size)
                {
                    if (*(int*)p != (int)p)
                        bad = bad + 1;
                    p = p + Page;
                }
                if (Sys.Sbrk(-size) == -1)
                    ok = 0;
            }
            int s1 = Prof(15);
            if (bad != 0)
                ok = 0;
            int growUs = g1 - g0;
            int shrinkUs = s1 - s0;
            Console.WriteLine($"sbrkbench: {mb} MB ({pages} pages): grow {growUs} us ({growUs * 1000 / pages} ns/page), first touch {touchMs} ms ({(long)touchMs * 1000000 / pages} ns/page), shrink {shrinkUs} us ({shrinkUs * 1000 / pages} ns/page), bad pages {bad}");
            mb = mb * 4;
        }
        if (ok != 0)
            TestVerdict.Pass("sbrkbench (the grow, the first touch and the shrink per page above)");
        else
            TestVerdict.Fail("sbrkbench: a grow / shrink failed or a page did not read back");
    }

    // Prof section k's total (us)
    private static int Prof(int k)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 70 + k, 0);
    }
}
