namespace M12.User;

/// <summary>
/// `test usbhub` (CAP_SYS_ADMIN from the runner): USB hubs and
/// several USB disks - DRV/XHCI.ELF (Drivers/UsbHub.cs, Drivers/UsbStorage.cs)
/// on the harness's layout (build/m12vm.py): a decoy stick on root port 1, a
/// hub on root port 2 with the keyboard and a third stick behind it, the boot
/// disk on root port 3:
///   A a hub set up, at least two devices behind it (the keyboard, the stick);
///   B the keyboard behind the hub (its tier 1) and its control transfers work
///     through it (UsbMsg.Test 1: one that times out, then the next one);
///   C every USB disk a unit of its own (at least 3), one of them behind the
///     hub (tier 1);
///   D that disk's sectors written at unaligned places and read back through
///     the hub, its neighbours untouched, the area put back (DiskServer.RwTest;
///     a test disk only - TestDisk -, on any other stick left out, said);
///   E the root volume on the USB disk - not the decoy (unit 0): only the
///     volume the loader started from (root=, its FAT serial) is the root;
///     exactly: the serial FAT32.ELF read
///     from the volume it mounted (SYS_FAT_CRASH 39) is the loader's root= (BOOTINFO 18 / 19), and its
///     disk is on a root port - neither the decoy nor the stick behind the hub;
///   F the hub's status-change endpoint (UsbMsg.Test 3, xHCI.HubSelfTest):
///     a completion naming another TRB is ignored; a
///     transfer that fails (Stop Endpoint under it) is recovered and queued
///     again; 3 failures in a row give hot plug on the hub up (then repaired);
///     an endpoint still halted after Reset Endpoint, or a CLEAR_FEATURE that
///     is not answered, is no recovery (second review, steps 31 - 36);
///   G a device record whose Disable Slot fails is quarantined - never given
///     to a new device (UsbMsg.Test 4, xHCI.QuarantineSelfTest).
/// Skipped with no hub (M12_USBHUB=0). On a real computer (no QEMU device on
/// the bus: QemuBoard) the layout is whatever is plugged in: one hub is
/// enough; the keyboard (on any port) must work, a disk behind the hub is
/// optional, and the root volume may be on any USB disk.
/// </summary>
public static partial class Test
{
    private static int UsbStat(int unit, int what)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 37, (M12.Abi.SyscallABI.SVC_USB_DISK << 16) | (unit << 8) | what, 0);
    }

    private static void RunUsbHubTest()
    {
        if (Fsck.HaveAdmin("usbhub", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        int hubs = UsbStat(0, 30);
        int behind = UsbStat(0, 31);
        int units = UsbStat(0, 32);
        int kbdTier = UsbStat(0, 34);
        Console.WriteLine("usbhub: hubs {0}, devices behind them {1}, disks {2}, the keyboard's tier {3}", hubs, behind, units, kbdTier);
        if (hubs == 0 && behind == 0)
        {
            TestVerdict.Skip("usbhub: no USB hub (the harness gives one: M12_USBHUB)");
            return;
        }
        int hubUnit = -1;
        int u = 0;
        while (u < units && u < 8)
        {
            int tier = UsbStat(u, 33);
            Console.WriteLine("usbhub: disk {0}: tier {1}", u, tier);
            if (tier >= 1 && hubUnit < 0)
                hubUnit = u;
            u = u + 1;
        }
        int kbd = UsbSelfTest(1);
        int rw = hubUnit >= 0 ? Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, (M12.Abi.SyscallABI.SVC_USB_DISK << 16) | (hubUnit << 8), 0) : -100;
        if (rw == TestDisk.REFUSED)
        {
            Console.WriteLine("usbhub: the disk behind the hub is not a test disk (serial number m12test...) - nothing is written on it");
            rw = 0;
        }
        int root = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 31, 0, 0);
        // E exactly ("not unit 0" let the stick
        // behind the hub, unit 1, pass too): the root volume's own serial,
        // read by FAT32.ELF from the volume it mounted, is the loader's
        // root= (BOOTINFO_BOOTVOL_LO / HI); and its disk on a root port (tier 0)
        int wantLo = BootInfo(M12.Abi.SyscallABI.BOOTINFO_BOOTVOL_LO);
        int wantHi = BootInfo(M12.Abi.SyscallABI.BOOTINFO_BOOTVOL_HI);
        int gotLo = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 39, 0, 0);
        int gotHi = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 39, 1, 0);
        int rootUnit = (root >> 8) & 255;
        int rootTier = rootUnit < 8 ? UsbStat(rootUnit, 33) : -1;
        Console.WriteLine("usbhub: root volume serial {0:X4}-{1:X4} (root= {2:X4}-{3:X4}), its disk's tier {4}", gotHi, gotLo, wantHi, wantLo, rootTier);
        // G: a device record whose Disable Slot
        // fails is never given again (xHCI.QuarantineSelfTest)
        int quar = UsbSelfTest(4);
        Console.WriteLine("usbhub: record quarantine self-test {0}; records quarantined {1}", quar, UsbStat(0, 44), 0);
        // the hub's status-change endpoint: a stale
        // completion ignored, a failed transfer recovered, hot plug given up
        // after HubFailMax in a row (xHCI.HubSelfTest)
        int hubEp = UsbSelfTest(3);
        Console.WriteLine("usbhub: status-change endpoint self-test {0}; failed transfers {1}, recovered {2}, hubs given up {3}", hubEp, UsbStat(0, 41), UsbStat(0, 42), UsbStat(0, 43));
        Console.WriteLine("usbhub: the disk behind the hub: unit {0}, rw {1}; keyboard {2}; the root volume's disk {3} unit {4}", hubUnit, rw, kbd, root & 255, (root >> 8) & 255);
        int lab = QemuBoard();
        if (hubs < 1 || (lab != 0 && behind < 2))
            TestVerdict.Fail("usbhub: hubs {0}, devices behind them {1} (1 and 2 wanted)", hubs, behind);
        else if (lab != 0 && kbdTier != 1)
            TestVerdict.Fail("usbhub: the keyboard's tier {0} (1 wanted: behind the hub)", kbdTier);
        else if (kbd != 0)
            TestVerdict.Fail("usbhub: the keyboard's control transfers through the hub: {0}", kbd);
        else if (lab != 0 && (units < 3 || hubUnit < 0))
            TestVerdict.Fail("usbhub: {0} USB disks, the one behind the hub: unit {1} (3 disks wanted, one behind the hub)", units, hubUnit);
        else if (hubEp != 0)
            TestVerdict.Fail("usbhub: the hub's status-change endpoint: step {0} (xHCI.HubSelfTest)", hubEp);
        else if (rw != 0 && (lab != 0 || hubUnit >= 0))
            TestVerdict.Fail("usbhub: sectors of the disk behind the hub: step {0}", rw);
        else if ((root & 255) != M12.Abi.SyscallABI.SVC_USB_DISK || (lab != 0 && (rootUnit == 0 || rootUnit == hubUnit || rootTier != 0)))
            TestVerdict.Fail("usbhub: the root volume on disk server {0} unit {1}, tier {2} (the boot disk on a root port wanted - not the decoy, unit 0, nor the stick behind the hub)", root & 255, rootUnit, rootTier);
        else if (wantLo < 0 || wantHi < 0 || gotLo != wantLo || gotHi != wantHi)
            TestVerdict.Fail("usbhub: the root volume's FAT serial {0:X4}-{1:X4} is not the loader's root= (above)", gotHi, gotLo);
        else if (quar != 0)
            TestVerdict.Fail("usbhub: device record quarantine: step {0} (xHCI.QuarantineSelfTest)", quar);
        else if (lab == 0)
            TestVerdict.Pass("usbhub (a real computer: {0} hubs, {1} devices behind them; the keyboard's control transfers, the hub's status-change endpoint, the root volume's serial the loader's root=, the record quarantine)", hubs, behind);
        else
            TestVerdict.Pass("usbhub (a hub set up, the devices behind it: the keyboard - its control transfers work through the hub - and a stick, a unit of its own beside the others, its sectors written and read back through the hub; the hub's status-change endpoint: a stale completion ignored, a failed transfer recovered, a halt not cleared is no recovery, hot plug given up after 3 in a row; the root volume the boot disk's - its serial the loader's root=, on a root port; a record whose Disable Slot failed never given again)");
    }
}
