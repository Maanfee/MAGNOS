namespace M12.User;

// BLOCK.ELF: volume-relative sectors + FAT32.ELF's client
// Protocol layer (docs/EN/UserLayout.md): the wire contract of one server -
// its RPC ops - and the client proxy everything else calls it through.
// Depends only on Servers/Common (RPC, the shims); never on a server.

/// <summary>BLOCK.ELF's RPC ops (for FAT32.ELF): volume-relative sectors,
/// same shape as the block-driver contract - READ/WRITE A lba, B count;
/// READV/WRITEV B k, the list (BlkVec, volume-relative LBAs) at PATH0.</summary>
public static class BlockOps
{
    public const int INFO = 1;
    public const int READ = 2;
    public const int WRITE = 3;
    public const int FLUSH = 4;
    public const int READV = 5;
    public const int WRITEV = 6;
}

/// <summary>FAT32.ELF's view of BLOCK.ELF (used by FS/Block.cs).</summary>
public static class BlockDev
{
    private static RPCClient ch;
    /// <summary>The block layer this FAT32 server is over: SVC_BLOCK, or
    /// a secondary volume's block layer for its FAT32 server (Fat32Server.Run, Volumes).</summary>
    public static int Svc = M12.Abi.SyscallABI.SVC_BLOCK;

    public static int Connect()
    {
        if (ch == null)
            ch = new RPCClient(Svc, DiskTimes.BlockClientMs);
        if (ch.Connected == 0 && ch.Connect() != 0)
            return -1;
        ch.Call(BlockOps.INFO);
        if (ch.Get(RPC.STATE) == 0)
            return -1;
        return 0;
    }

    /// <summary>The volume's sectors: state word 1, unsigned (up to 2^32 - 1).</summary>
    public static long SectorCount()
    {
        return (long)(uint)ch.Get(RPC.STATE + 4);
    }

    public static int IsAta()
    {
        return ch.Get(RPC.STATE + 8);
    }

    /// <summary>The volume's first sector on its disk: state words 3 (low 32
    /// bits) and 5 (high) - an LBA48 disk may put it past 2^32.</summary>
    public static long PartStart()
    {
        return (long)(uint)ch.Get(RPC.STATE + 12) | ((long)ch.Get(RPC.STATE + 20) << 32);
    }

    private static int Up()
    {
        if (ch.Connected == 0 && ch.Connect() != 0)
            return -1;
        return 0;
    }

    /// <summary>The disk driver BLOCK.ELF uses: INFO's state word 4 (its
    /// service id), 0 = not known (FatOps.DISK_DRIVER).</summary>
    public static int DriverId()
    {
        if (ch == null || Up() != 0 || ch.Call(BlockOps.INFO) != 0)
            return 0;
        return ch.Get(RPC.STATE + 16);
    }

    /// <summary>The partition table BLOCK.ELF took its volume from: INFO's
    /// state word 6 (BlockDevice.TableKind | PartIndex << 8), -1 = not known
    /// (FatOps.BLOCK_TABLE).</summary>
    public static int TableInfo()
    {
        if (ch == null || Up() != 0 || ch.Call(BlockOps.INFO) != 0)
            return -1;
        return ch.Get(RPC.STATE + 24);
    }

    /// <summary>n sectors from lba into buf (BlkDrvOps.MAX_SECTORS per call).</summary>
    public static int ReadN(long lba, int n, long buf)
    {
        int done = 0;
        while (done < n)
        {
            if (Up() != 0)
                return -1;
            int k = BlkDrvOps.Count(n - done);
            ch.Set(RPC.H_A, (int)(lba + done));     // 32 bits, unsigned at the server (BlockServer.Serve)
            ch.Set(RPC.H_B, k);
            if (ch.Call(BlockOps.READ) != 0)
                return -1;
            FsMem.Copy(buf + done * BlkDrvOps.SECTOR, ch.Data(), k * BlkDrvOps.SECTOR);
            done = done + k;
        }
        return 0;
    }

    public static int WriteN(long lba, int n, long buf)
    {
        int done = 0;
        while (done < n)
        {
            if (Up() != 0)
                return -1;
            int k = BlkDrvOps.Count(n - done);
            FsMem.Copy(ch.Data(), buf + done * BlkDrvOps.SECTOR, k * BlkDrvOps.SECTOR);
            ch.Set(RPC.H_A, (int)(lba + done));
            ch.Set(RPC.H_B, k);
            if (ch.Call(BlockOps.WRITE) != 0)
                return -1;
            done = done + k;
        }
        return 0;
    }

    /// <summary>k ranges (the list, BlkVec: volume-relative) written from buf, their
    /// sectors one after the other - one request (BlockOps.WRITEV): the disk may
    /// write them at once, in any order; 0 or -1 (all, or none known written).</summary>
    public static int WriteV(int k, long list, long buf)
    {
        if (k < 1 || k > BlkVec.MAX_SEGS || Up() != 0)
            return -1;
        int total = 0;
        int i = 0;
        while (i < k * 3)
        {
            ch.Set(RPC.PATH0 + i * 4, FsMem.ReadU32(list + i * 4));
            if (i % 3 == 2)
                total = total + FsMem.ReadU32(list + i * 4);
            i = i + 1;
        }
        if (total < 1 || total > BlkDrvOps.MAX_SECTORS)
            return -1;
        FsMem.Copy(ch.Data(), buf, total * BlkDrvOps.SECTOR);
        ch.Set(RPC.H_B, k);
        if (ch.Call(BlockOps.WRITEV) != 0)
            return -1;
        return 0;
    }

    public static int Read(long lba, long buf)
    {
        return ReadN(lba, 1, buf);
    }

    public static int Write(long lba, long buf)
    {
        return WriteN(lba, 1, buf);
    }

    public static int Flush()
    {
        if (Up() != 0)
            return -1;
        if (ch.Call(BlockOps.FLUSH) != 0)
            return -1;
        return 0;
    }
}
