namespace M12.User;

/// <summary>
/// `test usbperf` (CAP_SYS_ADMIN from the runner): the USB
/// disk path measured and checked, as `test diskperf` the AHCI one - the same
/// workloads in the USB disk server (SYS_FAT_CRASH 35 -> DiskServer.Perf,
/// SRV/USBDISK.ELF over DRV/XHCI.ELF), on a stick on a root port that does not
/// hold the volume and is a test disk (TestDisk: its serial number; the harness: the decoy, usbx.img - 64 MiB, its partition
/// ends 3 MiB before the disk: the 2 MiB written are saved first and put back):
///   1 random 4 KB reads, one a request    2 the same 512 ranges, vectors of 15
///   5 sequential reads of 60 KB (16 MiB)
///   6 random 4 KB writes, one a request   7 the same 512 ranges, vectors of 15
/// 1, 2, 6 and 7 run three rounds (the median and the spread printed). Passes
/// when no request failed, every write read back, the paths compared moved the
/// same data over the same ranges and the I/O time is inside the wall time.
/// (No queueing on the USB disk - Bulk-Only has one command at a time.)
/// </summary>
public static partial class Test
{
    private static void RunUsbPerfTest()
    {
        if (Fsck.HaveAdmin("usbperf", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        int vol = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 31, 0, 0);
        if (vol < 0)
        {
            TestVerdict.Fail("usbperf: which disk holds the volume is not known ({0})", vol);
            return;
        }
        int volUnit = vol > 0 && (vol & 255) == M12.Abi.SyscallABI.SVC_USB_DISK ? (vol >> 8) & 255 : -1;
        int disks = UsbStat(0, 32);
        int unit = -1;
        int u = 0;
        while (u < disks && u < 8 && unit < 0)
        {
            if (u != volUnit && UsbStat(u, 40) == 1 && UsbStat(u, 33) == 0 && IsTestDisk((M12.Abi.SyscallABI.SVC_USB_DISK << 16) | (u << 8)) != 0)
                unit = u;
            u = u + 1;
        }
        if (unit < 0)
        {
            TestVerdict.Skip("usbperf: no test disk (serial number m12test...) on a root port but the volume's (the harness gives the decoy, usbx.img)");
            return;
        }
        perfT = (M12.Abi.SyscallABI.SVC_USB_DISK << 16) | (unit << 8);
        int save = PerfCall(10);
        if (save != 0)
        {
            TestVerdict.Fail("usbperf: its write area not saved ({0})", save);
            return;
        }
        perfUs = new int[50 * PerfRounds];
        perfSec = new int[50];
        perfHash = new int[50];
        perfReqs = new int[50];
        Console.WriteLine("usbperf: USB unit {0} (controller {1}, root port), {2} commands before; I/O time = the requests' own time (us)", unit, UsbStat(unit, 36), UsbStat(unit, 20));
        int c0 = UsbStat(unit, 20);
        int badMode = 0;
        int badWhat = 0;
        int round = 0;
        while (round < PerfRounds && badWhat == 0)
        {
            int[] order = new int[] { 1, 2, 6, 7 };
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
        if (badWhat == 0)
        {
            badWhat = PerfOneRun(5, 0, 1);
            if (badWhat != 0)
                badMode = 5;
        }
        if (badWhat == 0 && (perfSec[1] != perfSec[2] || perfHash[1] != perfHash[2]))
        {
            badMode = 2;
            badWhat = 8;
        }
        else if (badWhat == 0 && (perfSec[6] != perfSec[7] || perfHash[6] != perfHash[7]))
        {
            badMode = 7;
            badWhat = 8;
        }
        if (badWhat == 0)
        {
            PerfCompare("4 KB random reads", 1, 2);
            PerfCompare("4 KB random writes", 6, 7);
        }
        int cmds = UsbStat(unit, 20) - c0;
        int fails = UsbStat(unit, 21);
        int resets = UsbStat(unit, 22);
        int timeouts = UsbStat(unit, 24);
        Console.WriteLine("usbperf: SCSI commands {0}; failed {1}, reset recoveries {2}, transfers timed out {3} (since start)", cmds, fails, resets, timeouts);
        int restore = PerfCall(11);
        if (restore != 0)
            TestVerdict.Fail("usbperf: CRITICAL - its write area not put back ({0})", restore);
        else if (badWhat != 0)
            TestVerdict.Fail("usbperf: workload {0}: {1} (1 failed/setup, 2 failed requests, 3 not read back as written, 6 the I/O time outside the wall time, 8 the paths compared moved different data)", badMode, badWhat);
        else
            TestVerdict.Pass("usbperf (unit {0}: the same ranges one a request and as vectors, {1} rounds; sequential reads; no request failed, every write read back)", unit, PerfRounds);
    }
}
