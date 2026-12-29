namespace M12.User;

/// <summary>
/// `test usbplug` (CAP_SYS_ADMIN from the runner; NOT in
/// `test all`: the harness pulls devices out and plugs them in while it runs -
/// build/vmtest.sh usbplug, m12vm.py plug - QEMU's device_del / device_add):
///   A pulled out (the harness, after ~5 s): the stick on the second
///     controller's root port 1 and the keyboard on the hub's port 1 - both
///     detached (DrvOps.STATS 39), the stick's unit gone (STATS 40: 0) and its
///     requests failing at once (EIO, not a hang), the keyboard gone (tier -1);
///   B plugged in (the harness, ~10 s later): the stick again on root port 1,
///     the keyboard again on the hub's port 1 and a new stick on the hub's port
///     3 - each set up (STATS 38): the keyboard's control transfers work, each
///     stick a NEW unit (the old one stays gone) whose sectors are written and
///     read back (DiskServer.RwTest) - the hub's status-change endpoint and
///     the root port's Port Status Change event both seen.
/// Skipped when nothing is pulled out within 40 s (run alone, not by the harness).
/// </summary>
public static partial class Test
{
    private static int UsbRw(int unit)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, (M12.Abi.SyscallABI.SVC_USB_DISK << 16) | (unit << 8), 0);
    }

    private static void RunUsbPlugTest()
    {
        if (Fsck.HaveAdmin("usbplug", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        int disks0 = UsbStat(0, 32);
        int plugs0 = UsbStat(0, 38);
        int unplugs0 = UsbStat(0, 39);
        int stick = -1;
        int u = 0;
        while (u < disks0 && u < 8)
        {
            if (UsbStat(u, 36) == 1 && UsbStat(u, 40) == 1 && stick < 0)
                stick = u;
            u = u + 1;
        }
        Console.WriteLine("usbplug: disks {0}, the second controller's stick: unit {1}, the keyboard's tier {2}; waiting for the harness", disks0, stick, UsbStat(0, 34));
        // A
        long t0 = Sys.Uptime();
        while (Sys.Uptime() - t0 < 40000 && (UsbStat(0, 39) - unplugs0 < 2 || UsbStat(0, 34) != -1 || (stick >= 0 && UsbStat(stick, 40) != 0)))
            Sys.Sleep(200);
        int unplugs = UsbStat(0, 39) - unplugs0;
        if (unplugs == 0)
        {
            TestVerdict.Skip("usbplug: nothing pulled out in 40 s (the harness does it: build/vmtest.sh usbplug)");
            return;
        }
        long t1 = Sys.Uptime();
        int rwGone = stick >= 0 ? UsbRw(stick) : -100;
        int goneMs = (int)(Sys.Uptime() - t1);
        int stGone = stick >= 0 ? UsbStat(stick, 40) : -100;
        int kbdGone = UsbStat(0, 34);
        Console.WriteLine("usbplug: A pulled out {0}; the stick's unit state {1}, its request {2} after {3} ms; the keyboard's tier {4}", unplugs, stGone, rwGone, goneMs, kbdGone);
        // B
        int newC1 = -1;
        int newHub = -1;
        t0 = Sys.Uptime();
        while (Sys.Uptime() - t0 < 60000)
        {
            int n = UsbStat(0, 32);
            newC1 = -1;
            newHub = -1;
            u = disks0;
            while (u < n && u < 8)
            {
                if (UsbStat(u, 40) == 1 && UsbStat(u, 36) == 1 && newC1 < 0)
                    newC1 = u;
                if (UsbStat(u, 40) == 1 && UsbStat(u, 36) == 0 && UsbStat(u, 33) == 1 && newHub < 0)
                    newHub = u;
                u = u + 1;
            }
            if (UsbStat(0, 38) - plugs0 >= 3 && UsbStat(0, 34) == 1 && newC1 >= 0 && newHub >= 0)
                break;
            Sys.Sleep(200);
        }
        int plugs = UsbStat(0, 38) - plugs0;
        int kbdTier = UsbStat(0, 34);
        int kbd = UsbSelfTest(1);
        int rw1 = newC1 >= 0 ? UsbRw(newC1) : -100;
        int rw2 = newHub >= 0 ? UsbRw(newHub) : -100;
        int oldStill = stick >= 0 ? UsbStat(stick, 40) : 0;
        Console.WriteLine("usbplug: B plugged in {0}; the keyboard's tier {1}, its control transfers {2}; the stick again: unit {3} rw {4}; the new stick behind the hub: unit {5} rw {6}; the old unit's state {7}",
            plugs, kbdTier, kbd, newC1, rw1, newHub, rw2, oldStill);
        if (stick < 0)
            TestVerdict.Fail("usbplug: no stick on the second controller at the start");
        else if (unplugs < 2 || stGone != 0 || kbdGone != -1)
            TestVerdict.Fail("usbplug: A pulled out {0}, the stick's unit state {1}, the keyboard's tier {2} (2, 0, -1 wanted)", unplugs, stGone, kbdGone);
        else if (rwGone == 0 || goneMs > 5000)
            TestVerdict.Fail("usbplug: A the gone stick's request: {0} after {1} ms (a failure at once wanted)", rwGone, goneMs);
        else if (plugs < 3 || kbdTier != 1 || kbd != 0)
            TestVerdict.Fail("usbplug: B plugged in {0}, the keyboard's tier {1}, its control transfers {2} (3, 1, 0 wanted)", plugs, kbdTier, kbd);
        else if (newC1 < 0 || newHub < 0 || rw1 != 0 || rw2 != 0)
            TestVerdict.Fail("usbplug: B the sticks: units {0} and {1}, rw {2} (two units, rw 0 wanted)", newC1, newHub, rw1 != 0 ? rw1 : rw2);
        else if (oldStill != 0)
            TestVerdict.Fail("usbplug: B the old unit is back ({0}) - a unit must never name another disk", oldStill);
        else
            TestVerdict.Pass("usbplug (a stick on a root port and the keyboard behind the hub pulled out: detached, the stick's requests fail at once; plugged in again and a new stick behind the hub: set up - the keyboard works, each stick a new unit, read and written)");
    }
}
