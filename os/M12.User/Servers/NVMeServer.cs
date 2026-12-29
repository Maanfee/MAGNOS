namespace M12.User;

/// <summary>
/// SRV/NVME.ELF: the disk server of the NVMe disk (boot module 7 =
/// SVC_NVME_DISK) over DRV/NVME.ELF (SVC_NVME, Drivers/NVMeDriver.cs) -
/// Servers/DiskServer.cs.
/// </summary>
public static class NVMeServer
{
    public static void Main()
    {
        DiskServer.Run(M12.Abi.SyscallABI.SVC_NVME, "nvme");
    }
}
