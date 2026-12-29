namespace M12.User;

/// <summary>
/// `test diskperf` (CAP_SYS_ADMIN from the runner): the AHCI disk path measured
/// and checked under load, on the controller's last test disk (TestDisk: its
/// serial number; the harness and run.sh give disk3.img; never the volume's, never
/// a disk of a real computer). Each workload runs in
/// the disk server (SYS_FAT_CRASH 35 -> DiskServer.Perf): its ranges planned
/// first (setup, not timed with the I/O), then every request timed on its own in
/// microseconds - the I/O time is their sum:
///   1 random 4 KB reads, one a request    2 the same 512 ranges, vectors of 15, not queued
///   3 the same, vectors, queued (NCQ)     4 random 512 B reads, vectors of 32, queued
///   5 sequential reads of 60 KB (16 MiB)
///   6 random 4 KB writes, one a request   7 the same 512 ranges, vectors, not queued
///   8 the same, vectors, queued
///   9 one read whose interrupt never comes (DrvOps.LOSE_IRQ)
///   41, 43: workloads 1 and 3 polled (DrvOps.POLL: the driver looks, no interrupt)
/// 1 - 3 and 6 - 8 run three rounds each (the median and the spread printed);
/// the paths compared move the same bytes over the same ranges in the same order
/// (checked: sectors and a hash of the ranges). Writes go to the disk's last
/// 2 MiB only (saved first, put back at the end), read back against the
/// workload's pattern. A rate is printed only for an I/O time of 1 ms or more,
/// and "faster" only when every round of one path beat every round of the other.
/// Passes when: the range picker's cases hold (SYS_FAT_CRASH 35 mode 30: no
/// overlap, adjacent ranges accepted, collision after collision, no room -> -1,
/// inside the disk), the rate arithmetic is right, no request failed, every write
/// read back, the paths compared moved the same data, the I/O time is inside the
/// wall time, no sleep for an interrupt in workloads 1 - 8 ended by time (every
/// interrupt came), and the read in 9 is done after one slice, well before its
/// command's limit (1 s; DiskTimes.CommandMs is 3 s).
/// </summary>
public static partial class Test
{
    private static int perfT;
    private const int PerfRounds = 3;

    private static int PerfCall(int mode)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 35, perfT | mode, 0);
    }

    // KB/s for `bytes` in `us` microseconds; -1 when the time is under 1 ms (too
    // short for the clock to say)
    private static long PerfRate(long bytes, long us)
    {
        if (us < 1000)
            return -1;
        return bytes * 1000000 / us / 1024;
    }

    // per second, -1 under 1 ms
    private static long PerfPerSec(long n, long us)
    {
        if (us < 1000)
            return -1;
        return n * 1000000 / us;
    }

    // the arithmetic: 0 or the case that failed
    private static int PerfRateTest()
    {
        if (PerfRate(2097152, 1000000) != 2048)
            return 1;
        if (PerfRate(4096, 0) != -1 || PerfRate(4096, 999) != -1 || PerfPerSec(10, 999) != -1)
            return 2;
        if (PerfRate(16777216, 108000) != 151703 || PerfPerSec(512, 20000) != 25600)
            return 3;
        if (PerfRate(2147483647L * 4, 1000) != 8388607996L)      // no overflow
            return 4;
        return 0;
    }

    // The AHCI disk (unit) diskperf measures: the last ready one (ready: a bit
    // per unit) that does not hold the volume (volUnit; -1: it is not on the
    // AHCI controller) - the test writes past the file system's cache and
    // journal: ready is of test disks only (TestDisk) - and is not the slow test disk (slow: a bit per unit;
    // QEMU-throttled: its own pace, not the driver's, would be measured).
    // Whichever unit the volume is on. -1: none.
    private static int PerfUnit(int units, int volUnit, int slow, int ready)
    {
        int unit = (units > 8 ? 8 : units) - 1;
        while (unit >= 0 && (unit == volUnit || (slow & (1 << unit)) != 0 || (ready & (1 << unit)) == 0))
            unit = unit - 1;
        return unit;
    }

    // PerfUnit's cases: 0, or the one that failed
    private static int PerfUnitTest()
    {
        if (PerfUnit(3, 0, 0, 7) != 2)                       // the harness: the volume on 0
            return 1;
        if (PerfUnit(3, 1, 4, 7) != 0)                       // 0 empty, 1 the volume, 2 the slow disk
            return 2;
        if (PerfUnit(3, 2, 0, 7) != 1)                       // the volume on the last one
            return 3;
        if (PerfUnit(2, -1, 0, 3) != 1 || PerfUnit(1, -1, 0, 1) != 0)   // the volume elsewhere (NVMe): unit 0 too
            return 4;
        if (PerfUnit(1, 0, 0, 1) != -1 || PerfUnit(2, 0, 2, 3) != -1 || PerfUnit(0, -1, 0, 0) != -1)
            return 5;                                        // nothing but the volume and the slow disk
        if (PerfUnit(3, 0, 0, 3) != 1)                       // one not ready: passed over
            return 6;
        return 0;
    }

    private static int[] perfUs;                 // [mode * PerfRounds + round]: the I/O time
    private static int[] perfSec;                // [mode]: sectors
    private static int[] perfHash;               // [mode]: the ranges' hash
    private static int[] perfReqs;               // [mode]: requests

    private static void RunDiskPerfTest()
    {
        if (Fsck.HaveAdmin("diskperf", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        int ahci = M12.Abi.SyscallABI.SVC_DISK << 16;
        // the volume's disk (its server | unit << 8; 0: a RAM disk) - never
        // measured: the test writes past the file system's cache and journal
        int vol = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 31, 0, 0);
        if (vol < 0)
        {
            TestVerdict.Fail("diskperf: which disk holds the volume is not known ({0})", vol);
            return;
        }
        int units = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, ahci | 9, 0);
        int volUnit = vol > 0 && (vol & 255) == M12.Abi.SyscallABI.SVC_DISK ? (vol >> 8) & 255 : -1;
        int slow = 0;
        int ready = 0;
        int u = 0;
        while (u < units && u < 8)
        {
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 35, ahci | (u << 8) | 31, 0) == 1)
                slow = slow | (1 << u);
            if (Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, ahci | (u << 8), 0) == 1 && IsTestDisk(ahci | (u << 8)) != 0)
                ready = ready | (1 << u);
            u = u + 1;
        }
        int choice = PerfUnitTest();
        if (choice != 0)
        {
            TestVerdict.Fail("diskperf: the disk choice case {0}", choice);
            return;
        }
        int unit = PerfUnit(units, volUnit, slow, ready);
        if (unit < 0)
        {
            TestVerdict.Skip("diskperf: no test disk (serial number m12test...) on the AHCI controller but the volume's and the slow one (the harness and run.sh give disk3.img) - nothing written");
            return;
        }
        perfT = ahci | (unit << 8);
        int pick = PerfCall(30);
        int rate = PerfRateTest();
        if (pick != 0 || rate != 0)
        {
            TestVerdict.Fail("diskperf: the range picker case {0}, the rate arithmetic case {1} (0 = held)", pick, rate);
            return;
        }
        int save = PerfCall(10);
        if (save != 0)
        {
            TestVerdict.Fail("diskperf: its write area not saved ({0})", save);
            return;
        }
        perfUs = new int[50 * PerfRounds];
        perfSec = new int[50];
        perfHash = new int[50];
        perfReqs = new int[50];
        Console.Write("diskperf: AHCI unit ");
        Console.Write(unit);
        Console.Write(", ");
        Console.Write(Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 0, 0));
        Console.WriteLine(" CPUs; I/O time = the requests' own time (us), setup not in it");
        int badMode = 0;
        int badWhat = 0;
        int round = 0;
        while (round < PerfRounds && badWhat == 0)
        {
            int[] order = new int[] { 1, 2, 3, 6, 7, 8 };
            int o = 0;
            while (o < order.Length && badWhat == 0)
            {
                badWhat = PerfOneRun(order[o], round, round == PerfRounds - 1 ? 1 : 0);
                if (badWhat != 0)
                    badMode = order[o];
                o = o + 1;
            }
            round = round + 1;
        }
        int[] once = new int[] { 4, 5, 41, 43, 9 };
        int q = 0;
        while (q < once.Length && badWhat == 0)
        {
            badWhat = PerfOneRun(once[q], 0, 1);
            if (badWhat != 0)
                badMode = once[q];
            q = q + 1;
        }
        // the paths compared moved the same data over the same ranges
        if (badWhat == 0)
        {
            if (perfSec[1] != perfSec[2] || perfSec[1] != perfSec[3] || perfHash[1] != perfHash[2] || perfHash[1] != perfHash[3])
            {
                badMode = 2;
                badWhat = 8;
            }
            else if (perfSec[6] != perfSec[7] || perfSec[6] != perfSec[8] || perfHash[6] != perfHash[7] || perfHash[6] != perfHash[8])
            {
                badMode = 7;
                badWhat = 8;
            }
        }
        if (badWhat == 0)
        {
            PerfCompare("4 KB random reads", 1, 3);
            PerfCompare("4 KB random reads", 1, 2);
            PerfCompare("4 KB random writes", 6, 8);
            PerfCompare("4 KB random writes", 6, 7);
        }
        int restore = PerfCall(11);
        if (restore != 0)
            TestVerdict.Fail("diskperf: CRITICAL - its write area not put back ({0})", restore);
        else if (badWhat != 0)
            TestVerdict.Fail("diskperf: workload {0}: {1} (1 failed/setup, 2 failed requests, 3 not read back as written, 4 a sleep for an interrupt ended by time - one lost, 5 the lost interrupt not survived within 1 s, 6 the I/O time outside the wall time, 7 an interrupt while polled, 8 the paths compared moved different data)", badMode, badWhat);
        else
            TestVerdict.Pass("diskperf (unit {0}: the same ranges one a request and as vectors, queued (NCQ) and not, interrupt-driven and polled, {1} rounds; sequential reads; no request failed, every write read back, every interrupt came; one whose interrupt was lost done after its slice)", unit, PerfRounds);
    }

    // one run of a workload (and its read-back): 0, or what went wrong
    private static int PerfOneRun(int mode, int round, int print)
    {
        int us = PerfCall(mode);
        int reqs = PerfCall(64);
        int drvMs = PerfCall(65);
        int srvMs = PerfCall(66);
        int worst = PerfCall(67);
        int errs = PerfCall(68);
        int slices = PerfCall(69);
        int sectors = PerfCall(70);
        int setupUs = PerfCall(72);
        int hash = PerfCall(73);
        int wallUs = PerfCall(74);
        int maxOut = PerfCall(75);
        int w = mode % 40;
        int verify = w >= 6 && w <= 8 ? PerfCall(12 + w) : 0;
        if (us >= 0)
        {
            perfUs[mode * PerfRounds + round] = us;
            perfSec[mode] = sectors;
            perfHash[mode] = hash;
            perfReqs[mode] = reqs;
        }
        if (print != 0 || us < 0 || errs != 0 || verify != 0)
            PerfLine(mode, round, us, reqs, sectors, worst, drvMs, srvMs, slices, setupUs, wallUs, maxOut);
        if (verify != 0)
            Console.WriteLine("      read back: block {0} not as written ({1})", verify - 1, verify);
        if (us < 0)
            return 1;
        if (errs != 0)
            return 2;
        if (verify != 0)
            return 3;
        if (us > wallUs)
            return 6;
        if (mode >= 40 && slices != 0)
            return 7;
        if (w != 9 && slices != 0)
            return 4;
        if (w == 9 && (slices < 1 || us >= 1000000))
            return 5;
        return 0;
    }

    private static string PerfName(int mode)
    {
        string[] names = new string[] { "", "random 4 KB read, 1 a request", "random 4 KB read, vectors of 15", "random 4 KB read, vectors of 15, NCQ",
            "random 512 B read, vectors of 32, NCQ", "sequential 60 KB read, 1 a request", "random 4 KB write, 1 a request", "random 4 KB write, vectors of 15",
            "random 4 KB write, vectors of 15, NCQ", "lost interrupt, 1 read" };
        if (mode >= 40)
            return mode == 41 ? "random 4 KB read, 1 a request, POLLED" : "random 4 KB read, vectors of 15, NCQ, POLLED";
        return names[mode];
    }

    private static void PerfLine(int mode, int round, int us, int reqs, int sectors, int worst, int drvMs, int srvMs, int slices, int setupUs, int wallUs, int maxOut)
    {
        Console.Write("  ");
        Console.Write(mode);
        Console.Write(" ");
        Console.Write(PerfName(mode));
        int w = mode % 40;
        if (w == 1 || w == 2 || w == 3 || w == 6 || w == 7 || w == 8)
        {
            if (mode < 40 && round == PerfRounds - 1)
            {
                // the median of the rounds and the spread
                int a = perfUs[mode * PerfRounds];
                int b = perfUs[mode * PerfRounds + 1];
                int c = perfUs[mode * PerfRounds + 2];
                Console.WriteLine(": {0} rounds, I/O us median {1}, min {2}, max {3}", PerfRounds, Med3(a, b, c), Min3(a, b, c), Max3(a, b, c));
                us = Med3(a, b, c);
            }
            else
                Console.WriteLine(": I/O {0} us", us);
        }
        else
            Console.WriteLine(": I/O {0} us", us);
        long bytes = (long)sectors * 512;
        int ios = w == 4 ? sectors : (w == 5 ? reqs : sectors / 8);
        Console.WriteLine("      {0} bytes in {1} requests ({2} I/Os)", bytes, reqs, ios);
        long kbs = PerfRate(bytes, us);
        if (kbs < 0)
            Console.WriteLine("      too short to rate (I/O {0} us < 1 ms); worst request {1} us, setup {2} us", us, worst, setupUs);
        else
        {
            Console.WriteLine("      {0} KB/s, {1} IOPS, mean {2} us a request", kbs, PerfPerSec(ios, us), reqs > 0 ? us / reqs : 0);
            Console.WriteLine("      worst request {0} us; setup {1} us; wall {2} us", worst, setupUs, wallUs);
        }
        Console.WriteLine("      CPU ms: driver {0}, server {1}; sleeps ended by time {2}", drvMs, srvMs, slices);
        if (w == 3 || w == 4 || w == 8)
        {
            Console.Write("      queued commands the disk held at once (most seen): ");
            Console.Write(maxOut);
            if (maxOut >= 2)
                Console.WriteLine(" - several at once observed");
            else
                Console.WriteLine(" - several at once NOT observed (limitation: completed before the driver looked)");
        }
    }

    // "faster" only when every round of one beat every round of the other
    private static void PerfCompare(string what, int single, int vec)
    {
        int s0 = Min3(perfUs[single * PerfRounds], perfUs[single * PerfRounds + 1], perfUs[single * PerfRounds + 2]);
        int s1 = Max3(perfUs[single * PerfRounds], perfUs[single * PerfRounds + 1], perfUs[single * PerfRounds + 2]);
        int v0 = Min3(perfUs[vec * PerfRounds], perfUs[vec * PerfRounds + 1], perfUs[vec * PerfRounds + 2]);
        int v1 = Max3(perfUs[vec * PerfRounds], perfUs[vec * PerfRounds + 1], perfUs[vec * PerfRounds + 2]);
        int sm = Med3(perfUs[single * PerfRounds], perfUs[single * PerfRounds + 1], perfUs[single * PerfRounds + 2]);
        int vm = Med3(perfUs[vec * PerfRounds], perfUs[vec * PerfRounds + 1], perfUs[vec * PerfRounds + 2]);
        Console.Write("  ");
        Console.Write(what);
        Console.Write(", workload ");
        Console.Write(vec);
        Console.Write(" vs ");
        Console.Write(single);
        if (vm < 1000 || sm < 1000)
            Console.WriteLine(": too short to compare");
        else if (v1 < s0)
            Console.WriteLine(": faster in every round, median x{0}.{1} (same {2} bytes)", sm / vm, (sm * 10 / vm) % 10, (long)perfSec[single] * 512);
        else if (s1 < v0)
            Console.WriteLine(": SLOWER in every round, median x{0}.{1} (same {2} bytes)", vm / sm, (vm * 10 / sm) % 10, (long)perfSec[single] * 512);
        else
            Console.WriteLine(": the rounds overlap - no difference shown");
    }

    private static int Min3(int a, int b, int c)
    {
        int m = a < b ? a : b;
        return m < c ? m : c;
    }

    private static int Max3(int a, int b, int c)
    {
        int m = a > b ? a : b;
        return m > c ? m : c;
    }

    private static int Med3(int a, int b, int c)
    {
        return a + b + c - Min3(a, b, c) - Max3(a, b, c);
    }
}
