namespace M12.User;

/// <summary>
/// `test bkltop` (a measure, not in `test all`): where the big kernel lock's
/// time goes (Core/SMP/Bkl.cs HoldInfo, PI_SMP 131..137). Prints the causes
/// with the most hold time since the last `test bkltop` - a native syscall,
/// a LAL one, the tick, the idle loop, interrupts and faults - and how
/// much of the time the lock was held at all, then starts a new measure.
/// Run it, then a workload (`test all`), then it again.
/// </summary>
public static partial class Test
{
    private static void BklTopRun()
    {
        int held = SmpInfo(136, 0);
        if (held < 0)
        {
            SmpInfo(131, 0);
            TestVerdict.Pass("bkltop (measure started: run a workload, then `test bkltop` again)");
            return;
        }
        int span = SmpInfo(137, 0);
        long pct10 = span > 0 ? (long)held * 1000 / span : 0;
        Console.WriteLine($"bkltop: the lock was held {held / 1000} ms of {span / 1000} ms ({pct10 / 10}.{pct10 % 10}%)");
        // what holding it cost the others: CPUs waiting for it - a kernel
        // entry stalled (work to do, the lock not free) and the idle loop
        // (a process found, the lock not yet); in CPU time over all CPUs
        int ew = SmpInfo(149, 0);
        int iw = SmpInfo(151, 0);
        int cpus = SmpInfo(0, 0);
        long cap = (long)span * (cpus > 0 ? cpus : 1);
        long ew10 = cap > 0 ? (long)ew * 1000 / cap : 0;
        long iw10 = cap > 0 ? (long)iw * 1000 / cap : 0;
        Console.WriteLine($"bkltop: waiting for it: kernel entries {ew / 1000} ms in {SmpInfo(150, 0)} waits ({ew10 / 10}.{ew10 % 10}% of {cpus} CPUs' time), the idle loop {iw / 1000} ms in {SmpInfo(152, 0)} ({iw10 / 10}.{iw10 % 10}%)");
        int rank = 0;
        while (rank < 20)
        {
            int kind = SmpInfo(132, rank);
            if (kind < 0)
                break;
            int total = SmpInfo(133, rank);
            int runs = SmpInfo(134, rank);
            int max = SmpInfo(135, rank);
            int avg = runs > 0 ? total / runs : 0;
            long share10 = held > 0 ? (long)total * 1000 / held : 0;
            Console.WriteLine($"bkltop: {rank + 1}. {BklKindName(kind)}: {total / 1000} ms ({share10 / 10}.{share10 % 10}%), {runs} holds, {avg} us average, {max} us longest");
            rank = rank + 1;
        }
        // the IPC paths (since boot): what a lock-free send / receive could take
        Console.WriteLine($"bkltop: port sends: {SmpInfo(142, 0)} woke a waiting receiver, {SmpInfo(143, 0)} only queued; receives: {SmpInfo(144, 0)} found a message ready, {SmpInfo(145, 0)} blocked; {SmpInfo(146, 0)} of them combined calls (SYS_PORT_CALL / _REPLY_RECV) (since boot)");
        // the idle loop (since boot): wakeups that found nothing and halted
        // again without the lock (Scheduler.HasWork, under Sched) / that took it
        Console.WriteLine($"bkltop: idle wakeups: {SmpInfo(147, 0)} halted again without the lock, {SmpInfo(148, 0)} took it (since boot)");
        // the kernel's named sections (Core/Prof.cs) since boot: total, runs,
        // the longest - where a long hold of the tick, fork or exec goes
        int k = 0;
        while (k < 32)
        {
            int runs = SmpInfo(300 + k, 0);
            if (runs > 0)
                Console.WriteLine($"bkltop: section {k}: {SmpInfo(70 + k, 0) / 1000} ms in {runs} runs, longest {SmpInfo(400 + k, 0)} us");
            k = k + 1;
        }
        SmpInfo(131, 0);
        TestVerdict.Pass($"bkltop (the lock held {held / 1000} of {span / 1000} ms; the causes above; measure restarted)");
    }

    private static string BklKindName(int kind)
    {
        if (kind == 0)
            return "other kernel entries";
        if (kind == 1)
            return "the idle loop";
        if (kind == 2)
            return "timer ticks";
        if (kind == 3)
            return "page faults";
        if (kind == 4)
            return "other exceptions";
        if (kind == 5)
            return "device interrupts";
        if (kind == 6)
            return "kicks (reschedule IPIs)";
        if (kind >= 300)
            return $"LAL syscall {kind - 300}";
        return $"native syscall {kind - 10}";
    }
}
