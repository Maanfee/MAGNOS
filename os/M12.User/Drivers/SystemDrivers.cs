using M12.User.DDK;

namespace M12.User;

/// <summary>
/// Magnos's driver table: a new driver is a row here. DriverRulesTest checks it
/// (DriverTable.Check) on the build machine and in `test compiler`.
/// </summary>
public static class SystemDrivers
{
    public static DriverTable Table()
    {
        return new DriverTable(new DriverEntry[]
        {
            // boot services: the kernel starts them, each finds its controllers itself
            new DriverEntry("ahci", DriverMatch.Class(M12.Abi.SyscallABI.PCI_CLASS_AHCI), M12.Abi.SyscallABI.SVC_AHCI, DriverKind.Block),
            new DriverEntry("nvme", DriverMatch.Class(M12.Abi.SyscallABI.PCI_CLASS_NVME), M12.Abi.SyscallABI.SVC_NVME, DriverKind.Block),
            new DriverEntry("xhci", DriverMatch.Class(M12.Abi.SyscallABI.PCI_CLASS_XHCI), M12.Abi.SyscallABI.SVC_USB, DriverKind.Usb),
            // Intel 82574L, on MSI-X; one: the network stack serves one card
            new DriverEntry("e1000e", DriverMatch.Id(0x8086, 0x10D3), "DRV/E1000.ELF", DriverKind.Network),
        });
    }
}
