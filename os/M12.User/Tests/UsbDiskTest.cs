namespace M12.User;

/// <summary>
/// `test usbdisk` (CAP_SYS_ADMIN from the runner): the USB disk - DRV/XHCI.ELF
/// (Drivers/UsbStorage.cs: SCSI over Bulk-Only) behind its server
/// SRV/USBDISK.ELF (SVC_USB_DISK) - on the harness's usb.img (32 MiB, a
/// usb-storage device on the xHCI controller; run.sh gives one too):
///   A the disk is there: ready, its size, 512-byte sectors (SYS_FAT_CRASH 11);
///     SVC_RESTART of SVC_USB refused to this process (EPERM: open to Init
///     only, besides the servers: the driver is a boot module);
///   B sectors at unaligned places written and read back, their neighbours
///     untouched, the area put back (32 -> DiskServer.RwTest);
///   C vectors (READV / WRITEV) written, read back, refused ones writing
///     nothing, one the disk fails (a range past its end) EIO and the disk
///     usable after it (34 -> DiskServer.VecTest, not queued);
///   D the driver's own recovery cases (17 -> xHCI.DiskRecoveryTest): a read
///     past the end - the device fails it (CHECK CONDITION, sense ILLEGAL
///     REQUEST), no reset; a CBW the device refuses (it halts its endpoints) -
///     one reset recovery; a transfer that never completes - its wait ends,
///     the endpoint stopped, one reset recovery; a read after each with the
///     disk's data;
///   E the keyboard in the same process still works: a control transfer that
///     times out, then the next one (UsbMsg.Test 1 - as `test pci`);
///   F the driver's process dies on a request (18 -> DiskServer.DriverCrash):
///     that request is EIO (a forged announce sent to Init first: Init's keyboard grant
///     must not come to the test); the kernel starts the driver (a boot module) again
///     - on its client's restart, or Init's when it reaped it; the wait is
///     here, between two requests: 18 mode 2 asked again until it is served, at
///     most 20 s - the next request is served by it with the same disk and
///     data; and the keyboard is back (E again);
///   G a transfer that never completes whose endpoint does not stop (17 mode 1
///     -> xHCI.DiskStopTest: Stop and Reset Endpoint taken as failed): when
///     its state read back says Stopped, the usual reset recovery; when it
///     says Running, the disk offline at once - no recovery, its rings and
///     buffers not used again, reads EIO; the keyboard still works;
///   H the offline disk back: its driver killed (18 mode 3: its read fails
///     first), started again, the same disk and data (as F).
/// B and C write raw sectors: on a test disk only (TestDisk: its serial number) -
/// on any other stick they are left out, said.
/// </summary>
public static partial class Test
{
    // 1 if Init's keyboard grant (UsbMsg.KeyboardPid, meant for XHCI.ELF)
    // reaches this process within 1.5 s
    private static int ForgedKeyboardGrant()
    {
        nint from = Heap.Alloc(4);
        long t0 = Sys.Uptime();
        while (Sys.Uptime() - t0 < 1500)
        {
            int m = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_RECV, from, M12.Abi.SyscallABI.RECV_NOWAIT, 0);
            if (m == -1)
                Sys.Sleep(10);
            else if (UsbMsg.Tag(m) == UsbMsg.KeyboardPid)
                return 1;
        }
        return 0;
    }

    private static void RunUsbDiskTest()
    {
        if (Fsck.HaveAdmin("usbdisk", M12.Abi.SyscallABI.SYS_FAT_CRASH, 17) == 0)
            return;
        int usb = M12.Abi.SyscallABI.SVC_USB_DISK << 16;
        int usbDev = DrivenOf(0x0C0330);
        // A: skipped only when the driver says there is no disk (ready 0) or
        // there is no xHCI controller; a driver that does not answer fails
        int ready0 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, usb, 0);
        if (ready0 == 0 || (ready0 == -1 && usbDev < 0))
        {
            TestVerdict.Skip("usbdisk: no USB disk (the harness and run.sh give one: usb.img on the xHCI controller)");
            return;
        }
        if (ready0 != 1)
        {
            TestVerdict.Fail("usbdisk: the USB disk's driver did not answer (ready {0})", ready0);
            return;
        }
        long sectors = (long)(uint)Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, usb | 1, 0)
            | ((long)Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, usb | 4, 0) << 32);
        int sector = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, usb | 2, 0);
        int restartUsb = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_RESTART, M12.Abi.SyscallABI.SVC_USB, 0) == -1 ? Sys.Errno() : 0;
        int pid0 = usbDev >= 0 ? Dev.Info(usbDev, 2, 0) : -1;
        // B, C, D
        int mark = IsTestDisk(usb);
        if (mark == 0)
            Console.WriteLine("usbdisk: not a test disk (serial number m12test...) - parts B and C left out, no raw sector is written on it");
        int hookBad = mark == 0 ? WriteHooksRefused(usb) : 0;
        int rw = mark == 0 ? 0 : Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 32, usb, 0);
        int vec = mark == 0 ? 0 : Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 34, usb | 0, 0);
        int rec = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 17, usb, 0);
        // E
        int kbd = UsbSelfTest(1);
        // F - first a forged announce in Init's mailbox (anyone may send Init a
        // message): Init must learn the new driver's pid from the kernel, not
        // from it - else it grants this process the keyboard (KeyboardPid)
        Sys.Send(1, UsbMsg.Announce);
        long t0 = Sys.Uptime();
        int crash = UsbCrash(usb, 0);
        int back = crash == 0 ? (int)(Sys.Uptime() - t0) : -1;
        int forged = ForgedKeyboardGrant();
        int pid1 = usbDev >= 0 ? Dev.Info(usbDev, 2, 0) : -1;
        int ready1 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, usb, 0);
        int kbd2 = UsbSelfTest(1);
        // G
        int stop = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 17, usb | 1, 0);
        int readyOff = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, usb, 0);
        int kbd3 = UsbSelfTest(1);
        // H
        int revive = UsbCrash(usb, 3);
        int pid2 = usbDev >= 0 ? Dev.Info(usbDev, 2, 0) : -1;
        int ready2 = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 11, usb, 0);
        Console.Write("usbdisk: ");
        Console.Write((int)(sectors / 2048));
        Console.Write(" MiB; rw {0}, vectors {1}, recovery {2}, keyboard {3}", rw, vec, rec, kbd);
        Console.WriteLine("; driver crash {0} (pid {1} -> {2}, served again after {4} ms), keyboard after it {3}", crash, pid0, pid1, kbd2, back);
        Console.WriteLine("usbdisk: endpoint not stopped {0} (then ready {1}, keyboard {2}); the offline disk back {3} (pid {4} -> {5}, ready {6})", stop, readyOff, kbd3, revive, pid1, pid2, ready2);
        if (hookBad != 0)
            TestVerdict.Fail("usbdisk: not a test disk: the writing hook {0} was not refused", hookBad);
        else if (sectors < 2048 || sector != 512)
            TestVerdict.Fail("usbdisk: the disk's size {0} sectors of {1} bytes", (int)sectors, sector);
        else if (restartUsb != M12.Abi.SyscallABI.EPERM)
            TestVerdict.Fail("usbdisk: SVC_RESTART of SVC_USB by the test: errno {0} (EPERM wanted: Init only)", restartUsb);
        else if (rw != 0)
            TestVerdict.Fail("usbdisk: sectors at unaligned places: step {0}", rw);
        else if (vec != 0)
            TestVerdict.Fail("usbdisk: vectors: step {0}", vec);
        else if (rec != 0)
            TestVerdict.Fail("usbdisk: the driver's recovery cases: step {0}", rec);
        else if (kbd != 0 && kbd != 0xFF)
            TestVerdict.Fail("usbdisk: the keyboard's control transfer after the disk's work: {0}", kbd);
        else if (crash != 0)
            TestVerdict.Fail("usbdisk: the driver killed on a request: step {0}", crash);
        else if (forged != 0)
            TestVerdict.Fail("usbdisk: Init took a forged XHCI.ELF announce - it granted the test the keyboard");
        else if (pid1 == pid0 || pid1 <= 0 || ready1 != 1)
            TestVerdict.Fail("usbdisk: after the crash: driver pid {0} -> {1}, ready {2}", pid0, pid1, ready1);
        else if (kbd2 != 0 && kbd2 != 0xFF)
            TestVerdict.Fail("usbdisk: the keyboard after the driver came back: {0}", kbd2);
        else if (stop != 0 || readyOff != 0)
            TestVerdict.Fail("usbdisk: an endpoint that does not stop: step {0}, then ready {1} (0 wanted: offline)", stop, readyOff);
        else if (kbd3 != 0 && kbd3 != 0xFF)
            TestVerdict.Fail("usbdisk: the keyboard beside the offline disk: {0}", kbd3);
        else if (revive != 0)
            TestVerdict.Fail("usbdisk: the offline disk's driver killed: step {0}", revive);
        else if (pid2 == pid1 || pid2 <= 0 || ready2 != 1)
            TestVerdict.Fail("usbdisk: after the offline disk's driver was killed: driver pid {0} -> {1}, ready {2}", pid1, pid2, ready2);
        else if (mark == 0)
            TestVerdict.Pass("usbdisk (not a test disk: no raw sector written - the unaligned sectors and the vectors need a test disk; the disk ready, 512-byte sectors; SVC_RESTART of the driver refused to the test (EPERM); the recovery cases, each followed by a read with the disk's data; the keyboard's control transfers work beside it; the driver killed on a request -> one EIO, started again, same disk and data, the keyboard back; an endpoint not confirmed stopped -> offline at once; that driver killed -> the disk back)");
        else
            TestVerdict.Pass("usbdisk (SCSI over Bulk-Only on the xHCI controller, the keyboard in the same driver: the disk ready, 512-byte sectors; SVC_RESTART of the driver refused to the test (EPERM); sectors at unaligned places read back, neighbours untouched; vectors written, read back, refused ones write nothing, one the disk fails is EIO and the disk goes on; a read past the end -> CHECK CONDITION, ILLEGAL REQUEST, no reset; a refused CBW -> one reset recovery; a transfer that never completes -> stopped, one reset recovery; each followed by a read with the disk's data; the keyboard's control transfers work beside it; the driver killed on a request -> one EIO, started again, same disk and data, the keyboard back; an endpoint not confirmed stopped -> offline at once, no recovery, its rings and buffers not used again, the keyboard on; that driver killed -> the disk back)");
    }

    // 18 (DiskServer.DriverCrash) mode 0 or 3 on the USB disk, then mode 2
    // asked every 100 ms while the new driver is not serving yet (4), at most
    // 20 s: 0, or the step that failed
    private static int UsbCrash(int usb, int mode)
    {
        int crash = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 18, usb | mode, 0);
        if (crash != 0)
            return crash;
        long t0 = Sys.Uptime();
        crash = 4;
        while (crash == 4 && Sys.Uptime() - t0 < 20000)
        {
            Sys.Sleep(100);
            crash = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_CRASH, 18, usb | 2, 0);
        }
        return crash;
    }
}
