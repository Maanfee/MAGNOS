namespace M12.User;

/// <summary>
/// SRV/AHCI.ELF: the disk server of the SATA disk (boot module 2 = SVC_DISK)
/// over DRV/AHCI.ELF (SVC_AHCI, Drivers/AHCIDriver.cs) - Servers/DiskServer.cs.
/// </summary>
public static class AHCIServer
{
    public static void Main()
    {
        DiskServer.Run(M12.Abi.SyscallABI.SVC_AHCI, "ahci");
    }
}
