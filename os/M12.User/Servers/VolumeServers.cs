namespace M12.User;

/// <summary>
/// The volumes: 0 the root volume, on the USB disk (Magnos boots
/// from it); 1 the AHCI disks' first FAT32 volume, mounted at /SATA; 2 the NVMe
/// disk's, at /NVME. Each has its own block layer and FAT32 server - the same
/// code (Servers/BlockServer.cs, Servers/Fat32Server.cs) - and VFS one FAT
/// channel each (FatClient volume = this number).
/// </summary>
public static class Volumes
{
    public const int Count = 3;

    /// <summary>The disk server a volume's block layer looks at.</summary>
    public static int DiskSvc(int vol)
    {
        if (vol == 1)
            return M12.Abi.SyscallABI.SVC_DISK;
        if (vol == 2)
            return M12.Abi.SyscallABI.SVC_NVME_DISK;
        return M12.Abi.SyscallABI.SVC_USB_DISK;
    }

    public static int BlockSvc(int vol)
    {
        if (vol == 1)
            return M12.Abi.SyscallABI.SVC_SATA_BLOCK;
        if (vol == 2)
            return M12.Abi.SyscallABI.SVC_NVME_BLOCK;
        return M12.Abi.SyscallABI.SVC_BLOCK;
    }

    public static int FatSvc(int vol)
    {
        if (vol == 1)
            return M12.Abi.SyscallABI.SVC_SATA_FAT;
        if (vol == 2)
            return M12.Abi.SyscallABI.SVC_NVME_FAT;
        return M12.Abi.SyscallABI.SVC_FAT32;
    }

    /// <summary>The block layer a disk server serves (its driver's service id).</summary>
    public static int BlockOfDriver(int driverSvc)
    {
        if (driverSvc == M12.Abi.SyscallABI.SVC_AHCI)
            return M12.Abi.SyscallABI.SVC_SATA_BLOCK;
        if (driverSvc == M12.Abi.SyscallABI.SVC_NVME)
            return M12.Abi.SyscallABI.SVC_NVME_BLOCK;
        return M12.Abi.SyscallABI.SVC_BLOCK;
    }

    /// <summary>Its block layer's console line at start (one write: the
    /// servers start together, two writes interleave with the others').</summary>
    public static string BlockUp(int vol)
    {
        if (vol == 1)
            return "satablock: server up";
        if (vol == 2)
            return "nvmeblock: server up";
        return "block: server up";
    }

    public static string FatUp(int vol)
    {
        if (vol == 1)
            return "satafat: server up";
        if (vol == 2)
            return "nvmefat: server up";
        return "fat32: server up";
    }
}

/// <summary>SRV/SATABLK.ELF (boot module 11 = SVC_SATA_BLOCK): volume 1's block layer.</summary>
public static class SataBlockServer
{
    public static void Main()
    {
        BlockServer.Run(1);
    }
}

/// <summary>SRV/SATAFAT.ELF (module 12 = SVC_SATA_FAT): volume 1's FAT32 server - VFS mounts it at /SATA.</summary>
public static class SataFat32Server
{
    public static void Main()
    {
        Fat32Server.Run(1);
    }
}

/// <summary>SRV/NVMEBLK.ELF (module 13 = SVC_NVME_BLOCK): volume 2's block layer.</summary>
public static class NvmeBlockServer
{
    public static void Main()
    {
        BlockServer.Run(2);
    }
}

/// <summary>SRV/NVMEFAT.ELF (module 14 = SVC_NVME_FAT): volume 2's FAT32 server - VFS mounts it at /NVME.</summary>
public static class NvmeFat32Server
{
    public static void Main()
    {
        Fat32Server.Run(2);
    }
}
