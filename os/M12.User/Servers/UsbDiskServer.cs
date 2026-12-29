namespace M12.User;

/// <summary>
/// SRV/USBDISK.ELF: the disk server of the USB disk (boot module 9 =
/// SVC_USB_DISK) over DRV/XHCI.ELF (SVC_USB: the USB host controller's driver,
/// which claims that service - Drivers/UsbStorage.cs) - Servers/DiskServer.cs.
/// A second disk only: not a block driver BLOCK.ELF looks at (DiskServer.Run).
/// </summary>
public static class UsbDiskServer
{
    public static void Main()
    {
        DiskServer.Run(M12.Abi.SyscallABI.SVC_USB, "usbdisk");
    }
}
