namespace M12.User;

/// <summary>
/// `test usbctrl` (CAP_SYS_ADMIN from the runner): several
/// xHCI controllers - DRV/XHCI.ELF drives every one (CtrlSel; Drivers/xHCI.cs),
/// on the harness's layout (build/m12vm.py): a second controller with a stick
/// (usb2.img) on it - M12_XHCI2=boot: the boot disk there instead:
///   A at least two controllers running (DrvOps.STATS 35);
///   B a USB disk on each of two controllers (STATS 36 for each unit), every
///     unit's sectors written at unaligned places and read back - the disks of
///     both controllers, one after the other, so each request selects its
///     own controller (DiskServer.RwTest);
///   C the keyboard's control transfers and a command on its controller still
///     work after the other controller's requests (UsbMsg.Test 1 and 2);
///   D the root volume a USB disk's (SVC_USB_DISK), its controller printed
///     (M12_XHCI2=boot: 1).
/// Skipped with one controller (M12_XHCI2=0, or a machine with one).
/// </summary>
public static partial class Test
{
    private static void RunUsbCtrlTest()
    {
        if (Fsck.HaveAdmin("usbctrl", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        int ctls = UsbStat(0, 35);
        int units = UsbStat(0, 32);
        Console.WriteLine("usbctrl: controllers {0}, disks {1}, the keyboard's controller {2}", ctls, units, UsbStat(0, 37));
        if (ctls < 2)
        {
            TestVerdict.Skip("usbctrl: one xHCI controller (the harness gives two: M12_XHCI2)");
            return;
        }
        int seen = 0;                                // a bit a controller with a disk
        int bad = -1;
        int badRw = 0;
        int u = 0;
        while (u < units && u < 8)
        {
            if (UsbStat(u, 40) == 0)
            {
                Console.WriteLine("usbctrl: disk {0}: pulled out (a unit gone for good, passed over)", u);
                u = u + 1;
                continue;
            }
            int c = UsbStat(u, 36);
            int rw = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, (M12.Abi.SyscallABI.SVC_USB_DISK << 16) | (u << 8), 0);
            if (rw == TestDisk.REFUSED)
            {
                Console.WriteLine("usbctrl: disk {0} is not a test disk (serial number m12test...) - nothing is written on it", u);
                rw = 0;
            }
            Console.WriteLine("usbctrl: disk {0}: controller {1}, rw {2}", u, c, rw);
            if (c >= 0 && c < 4)
                seen = seen | (1 << c);
            if (rw != 0 && bad < 0)
            {
                bad = u;
                badRw = rw;
            }
            u = u + 1;
        }
        int kbd1 = UsbSelfTest(1);
        int kbd2 = UsbSelfTest(2);
        int root = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 31, 0, 0);
        int rootUnit = (root >> 8) & 255;
        int rootCtl = (root & 255) == M12.Abi.SyscallABI.SVC_USB_DISK ? UsbStat(rootUnit, 36) : -1;
        Console.WriteLine("usbctrl: keyboard {0} / {1}; the root volume's disk {2} unit {3}, controller {4}", kbd1, kbd2, root & 255, rootUnit, rootCtl);
        if (ctls < 2)
            TestVerdict.Fail("usbctrl: controllers {0}", ctls);
        else if ((seen & 1) == 0 || (seen & 2) == 0)
            TestVerdict.Fail("usbctrl: the controllers with a disk: mask {0} (0 and 1 wanted)", seen);
        else if (bad >= 0)
            TestVerdict.Fail("usbctrl: disk {0}'s sectors: step {1}", bad, badRw);
        else if ((kbd1 != 0 && kbd1 != 0xFF) || (kbd2 != 0 && kbd2 != 0xFF))
            TestVerdict.Fail("usbctrl: the keyboard's controller after the others' requests: {0} / {1}", kbd1, kbd2);
        else if ((root & 255) != M12.Abi.SyscallABI.SVC_USB_DISK || rootCtl < 0)
            TestVerdict.Fail("usbctrl: the root volume on disk server {0} unit {1}", root & 255, rootUnit);
        else
            TestVerdict.Pass("usbctrl ({0} xHCI controllers driven by one process, a disk on each, every disk's sectors written and read back in turn; the keyboard's controller unaffected; the root volume on controller {1})", ctls, rootCtl);
    }
}
