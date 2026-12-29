namespace M12.User;

/// <summary>
/// `test cowprot`: the COW + mprotect + munmap + fork + exit orderings that
/// can separate the page tables from the VMA rows and the frame refcounts.
/// Each round maps 4 pages (3 written, 1 left on the shared zero frame), then
///   parent: forks A, then mprotect RO->RW + write page 1, munmap page 3;
///   A:      forks G, then mprotect RO->RW + write page 0, mprotect page 1
///           RO, munmap page 2, exits (G is reparented to init);
///   G:      waits until A is gone, checks it still sees the pre-fork values
///           (A's and the parent's writes are invisible), writes pages 0, 1
///           and the zero-frame page 3 (COW from the zero frame), reads page
///           2 (A's munmap must not reach it), reports through a pipe.
/// The parent checks its own pages, unmaps the rest. At the end the kernel
/// must hold: MemVerify (frames, refcounts vs PTEs, address spaces) clean,
/// no VMA invariant violation, no frame lost, every wake/fork invariant.
/// </summary>
public static partial class Test
{
    private static void RunCowProtTest()
    {
        PxBegin();
        int f = 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        nint pr = Heap.Alloc(8);
        nint rd = Heap.Alloc(8);
        int vma0 = Sys.VmaInfo(Sys.VMA_TOTAL);
        int free0 = 0;
        int rounds = 30;
        int again = 0;
        int round = 0;
        while (round < rounds)
        {
            if (round == 1)
                free0 = CpSettledFree(0);          // after a warm-up round
            int v = 0x1000 + round * 16;
            int m = Sys.MmapLow(4 * f, rw, Sys.MAP_ANONYMOUS);
            if (m < 0)
            {
                PxEq(10, m, 0);
                break;
            }
            PokeLE32(m, v);
            PokeLE32(m + f, v + 1);
            PokeLE32(m + 2 * f, v + 2);            // m + 3f: zero frame
            if (Sys.Pipe(pr) != 0)
            {
                PxEq(11, -1, 0);
                Sys.Munmap(m, 4 * f);
                break;
            }
            int r = PeekLE32(pr);
            int w = PeekLE32(pr + 4);
            int a = Sys.Fork();
            if (a == 0)
            {
                int g = Sys.Fork();
                if (g == 0)
                {
                    int spins = 0;
                    while (Sys.GetPpid() != 1 && spins < 3000)
                    {
                        Sys.Sleep(1);
                        spins = spins + 1;
                    }
                    int bad = 0;
                    if (spins >= 3000)
                        bad = bad | 32;
                    if (PeekLE32(m) != v)
                        bad = bad | 1;
                    if (PeekLE32(m + f) != v + 1)
                        bad = bad | 2;
                    PokeLE32(m, 0x7777);
                    PokeLE32(m + f, 0x8888);
                    PokeLE32(m + 3 * f, 0x9999);
                    if (PeekLE32(m) != 0x7777 || PeekLE32(m + f) != 0x8888 || PeekLE32(m + 3 * f) != 0x9999)
                        bad = bad | 4;
                    if (PeekLE32(m + 2 * f) != v + 2)
                        bad = bad | 8;
                    if (Sys.Munmap(m, 4 * f) != 0)
                        bad = bad | 16;
                    PokeLE32(rd, bad);
                    Sys.FWrite(w, rd, 4);
                    Sys.Exit();
                }
                Sys.Protect(m, Sys.PROT_READ);
                Sys.Protect(m, rw);
                PokeLE32(m, 0x5555);
                Sys.Protect(m + f, Sys.PROT_READ);
                Sys.Munmap(m + 2 * f, f);
                Sys.Exit();
            }
            Sys.Close(w);
            Sys.Protect(m + f, Sys.PROT_READ);
            Sys.Protect(m + f, rw);
            PokeLE32(m + f, 0x6666);
            Sys.Munmap(m + 3 * f, f);
            Sys.Wait(a);
            PokeLE32(rd, -1);
            PxEq(100 + round, Sys.Read(r, rd, 4), 4);
            PxEq(200 + round, PeekLE32(rd), 0);    // G's bits (see above), 0 = all held
            Sys.Close(r);
            PxEq(300 + round, PeekLE32(m), v);
            PxEq(400 + round, PeekLE32(m + f), 0x6666);
            PxEq(500 + round, PeekLE32(m + 2 * f), v + 2);
            PxEq(600 + round, Sys.Munmap(m, 3 * f), 0);
            round = round + 1;
            // Frames short after the last round: measured again. The VFS server
            // (it serves the pipes) takes a page of its own heap when it first
            // needs it, once a boot, and that may be now: seen with
            // the taker of every frame recorded. What the rounds lose is short
            // every time.
            if (round == rounds && again < 2 && CpSettledFree(free0) < free0)
            {
                again = again + 1;
                round = 0;
            }
        }
        // The last sharer (Paging.ResolveCowPage): once the child that shared
        // a page is gone, the parent's write breaks COW in place - no new
        // frame, no copy - and keeps its data; while a child still shares
        // it, the write copies and the child keeps the old value.
        int lm = Sys.MmapLow(2 * f, rw, Sys.MAP_ANONYMOUS);
        if (lm >= 0)
        {
            PokeLE32(lm, 0x7171);
            PokeLE32(lm + f, 0x7272);
            int c1 = Sys.Fork();
            if (c1 == 0)
                Sys.ExitStatus(PeekLE32(lm) == 0x7171 ? 0 : 1);
            PxEq(950, PxWaitStatus(c1), 0);
            int reuse0 = SmpInfo(140, 0);
            PokeLE32(lm, 0x7373);                    // the child is gone: the frame is ours alone
            PxEq(951, SmpInfo(140, 0) - reuse0 >= 1 ? 1 : 0, 1);
            PxEq(952, PeekLE32(lm), 0x7373);
            if (Sys.Pipe(pr) == 0)
            {
                int r2 = PeekLE32(pr);
                int w2 = PeekLE32(pr + 4);
                int c2 = Sys.Fork();
                if (c2 == 0)
                {
                    Sys.Close(w2);
                    Sys.Read(r2, rd, 4);              // until the parent has written
                    Sys.ExitStatus(PeekLE32(lm + f) == 0x7272 ? 0 : 1);
                }
                Sys.Close(r2);
                int copy0 = SmpInfo(141, 0);
                PokeLE32(lm + f, 0x7474);            // the child still shares it: copied
                PxEq(953, SmpInfo(141, 0) - copy0 >= 1 ? 1 : 0, 1);
                PokeLE32(rd, 1);
                Sys.FWrite(w2, rd, 4);
                Sys.Close(w2);
                PxEq(954, PxWaitStatus(c2), 0);      // it kept the old value
                PxEq(955, PeekLE32(lm + f), 0x7474);
            }
            Sys.Munmap(lm, 2 * f);
        }

        // The grandchildren are init's to reap: their frames come back then.
        int free1 = CpSettledFree(free0);
        PxEq(900, Sys.MemVerify(), 0);
        PxEq(901, Sys.VmaInfo(Sys.VMA_TOTAL) - vma0, 0);
        PxEq(902, free1 - free0, 0);
        PxKernelClean(910);
        if (pxBad == 0)
            TestVerdict.Pass("cowprot ({0} rounds fork -> mprotect RO/RW -> write -> munmap -> parent exit -> orphan COW writes incl. zero frame; MemVerify clean, no VMA violation, no frame lost: {1} checks)", rounds, pxChecks);
        else
            TestVerdict.Fail("cowprot: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // Free frames once nothing is still being torn down (init reaps the
    // orphaned grandchildren asynchronously): wait until the count reaches
    // `want` (or stops moving), at most ~2s.
    private static int CpSettledFree(int want)
    {
        int last = Sys.MemFree();
        int same = 0;
        int i = 0;
        while (i < 200 && same < 20)
        {
            Sys.Sleep(10);
            int now = Sys.MemFree();
            if (want != 0 && now >= want)
                return now;
            if (now == last)
                same = same + 1;
            else
                same = 0;
            last = now;
            i = i + 1;
        }
        return last;
    }
}
