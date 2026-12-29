namespace M12.User;

/// <summary>
/// The block-driver contract: what every disk server (SRV/AHCI.ELF today;
/// NVMe, virtio-blk, USB storage later) serves, and all BLOCK.ELF
/// ever asks of one. A disk server registers its service with kind
/// SVC_KIND_BLOCKDRV (SYS_SERVICE SVC_REGISTER); BLOCK.ELF finds every one
/// with SVC_FIND - nothing above it names a particular driver. SRV/AHCI.ELF
/// asks its controller's driver (DRV/AHCI.ELF, SVC_AHCI) in the same words.
///   INFO                 -> state words: 0 ready, 1 sector count (low 32
///                           bits), 2 sector size (512), 3 max sectors per
///                           call, 4 sector count (high 32 bits), 5 1 =
///                           LBA48, 10 1 = a test disk (TestDisk: the
///                           tests may write raw sectors on it)
///   READ  A lba, B count -> data window: count sectors
///   WRITE A lba, B count <- data window
/// (A the LBA's low 32 bits, C its high 32: the device may pass 2^32
/// sectors - ATA with LBA48 up to 2^48)
///   FLUSH                -> the device's write cache is on the medium
///   READV  B k, the list <- data window: k independent ranges (a vector),
///   WRITEV B k, the list -> data window  their sectors one after the other
/// The list (BlkVec: at PATH0 of the header, k entries of lba low, lba high,
/// count) - 1..MAX_SEGS ranges, MAX_SECTORS in all, none overlapping another
/// (EINVAL): a driver may run them at once and finish them in any order (AHCI:
/// one command slot each, NCQ). Done = every range done; one failed = EIO for
/// all (a write's ranges may then be written or not - written again, they are
/// the same). A FLUSH after it covers them all.
/// Every request names its disk: D the unit (0 the first; a controller with
/// several disks - DRV/AHCI.ELF, one per SATA port - numbers them in port
/// order). The state words of a reply are that unit's; word 9 the number of
/// units (0 / absent: 1). A unit that does not exist: INFO ready 0, every other
/// op ENODEV.
/// lba is the device's own (absolute) sector number; count is 1..max
/// (0 means 1). Result 0, or -1 with errno (EINVAL out of range, EIO).
/// Driver-specific ops start at 16 (DiskTestOps: the crash test's power cut;
/// DrvOps: DRV/AHCI.ELF's own).
/// </summary>
public static class BlkDrvOps
{
    public const int INFO = 1;
    public const int READ = 2;
    public const int WRITE = 3;
    public const int FLUSH = 4;
    public const int READV = 5;
    public const int WRITEV = 6;
    public const int FIRST_PRIVATE = 16;
    public const int SECTOR = 512;
    public const int MAX_SECTORS = RPC.DATA_MAX / SECTOR;   // 120

    /// <summary>The count of a READ/WRITE (0 = 1, clamped to MAX_SECTORS).</summary>
    public static int Count(int n)
    {
        if (n <= 0)
            return 1;
        if (n > MAX_SECTORS)
            return MAX_SECTORS;
        return n;
    }
}

/// <summary>A READV / WRITEV's list of ranges (BlkDrvOps): entry i at list + i *
/// 12 - the LBA's low and high 32 bits, the sector count.</summary>
public static class BlkVec
{
    public const int MAX_SEGS = 32;
    public const int ENTRY = 12;

    public static long Lba(long list, int i)
    {
        return (long)(uint)FsMem.ReadU32(list + i * ENTRY) | ((long)FsMem.ReadU32(list + i * ENTRY + 4) << 32);
    }

    public static int Count(long list, int i)
    {
        return FsMem.ReadU32(list + i * ENTRY + 8);
    }

    public static void Set(long list, int i, long lba, int n)
    {
        FsMem.WriteU32(list + i * ENTRY, (int)lba);
        FsMem.WriteU32(list + i * ENTRY + 4, (int)(lba >> 32));
        FsMem.WriteU32(list + i * ENTRY + 8, n);
    }

    /// <summary>The sectors of a list of k ranges on a disk of `sectors`: -1 when
    /// it is not one (k out of 1..MAX_SEGS, a range empty or past the end, more
    /// than MAX_SECTORS in all, two ranges overlapping).</summary>
    public static int Check(long list, int k, long sectors)
    {
        if (k < 1 || k > MAX_SEGS)
            return -1;
        int total = 0;
        int i = 0;
        while (i < k)
        {
            long a = Lba(list, i);
            int n = Count(list, i);
            if (n < 1 || n > BlkDrvOps.MAX_SECTORS || a < 0 || n > sectors || a > sectors - n)
                return -1;
            total = total + n;
            if (total > BlkDrvOps.MAX_SECTORS)
                return -1;
            int j = 0;
            while (j < i)
            {
                long b = Lba(list, j);
                if (a < b + Count(list, j) && b < a + n)
                    return -1;               // overlapping: in which order they land is not said
                j = j + 1;
            }
            i = i + 1;
        }
        return total;
    }
}

/// <summary>A client's channel to one block driver (by service id).</summary>
public sealed class BlkDrvClient
{
    private RPCClient ch;
    public int Id;
    public int Unit;                 // the disk every call names (H_D)

    /// <summary>timeoutMs: a call not answered by then is lost (EIO) and the
    /// service restarted.</summary>
    public BlkDrvClient(int serviceId, int timeoutMs)
    {
        Id = serviceId;
        ch = new RPCClient(serviceId, timeoutMs);
    }

    /// <summary>State word k as the last reply left it (0 before the first).</summary>
    public int StateWord(int k)
    {
        if (ch.Base == 0)
            return 0;
        return ch.Get(RPC.STATE + k * 4);
    }

    /// <summary>No wait by time for the driver, the first time either
    /// (RPCClient.NoStartWait): a driver that is not there is EIO at once.</summary>
    public void NoStartWait()
    {
        ch.NoStartWait = 1;
    }

    /// <summary>The calls from now on end within ms (RPCClient.Deadline); 0 = no limit.</summary>
    public void SetBudget(int ms)
    {
        int d = 0;
        if (ms > 0)
        {
            d = SVC.RunTime() + ms;
            if (d == 0)
                d = 1;
        }
        ch.Deadline = d;
    }

    /// <summary>A driver's own op (FIRST_PRIVATE ..).</summary>
    public int Private(int op, int a)
    {
        if (Up(this) != 0)
            return -1;
        ch.Set(RPC.H_A, a);
        ch.Set(RPC.H_D, Unit);
        return ch.Call(op);
    }

    private static int Up(BlkDrvClient c)
    {
        if (c.ch.Connected != 0)
            return 0;
        if (c.ch.Connect() != 0)
            return -1;
        c.ch.Set(RPC.H_D, c.Unit);
        c.ch.Call(BlkDrvOps.INFO);
        // (a lost INFO: the channel is gone again - not one more wait below)
        return c.ch.Connected != 0 ? 0 : -1;
    }

    public int Ready()
    {
        if (Up(this) != 0)
            return 0;
        return ch.Get(RPC.STATE);
    }

    /// <summary>The device's sectors: state words 1 (low 32 bits) and 4 (high).</summary>
    public long SectorCount()
    {
        return (long)(uint)ch.Get(RPC.STATE + 4) | ((long)ch.Get(RPC.STATE + 16) << 32);
    }

    // a READ / WRITE's LBA: A its low 32 bits, C the high ones - always both
    // (the header is the channel's shared page: an old C would stay)
    private static void SetLba(BlkDrvClient c, long lba)
    {
        c.ch.Set(RPC.H_A, (int)lba);
        c.ch.Set(RPC.H_C, (int)(lba >> 32));
        c.ch.Set(RPC.H_D, c.Unit);
    }

    /// <summary>The units the server's disk controller has (state word 9; at least 1).</summary>
    public int Units()
    {
        int n = StateWord(9);
        return n > 0 ? n : 1;
    }

    // (static: no direct `call` of an instance method in this compiler)
    private static int MaxOf(BlkDrvClient c)
    {
        return c.MaxSectors();
    }

    public int MaxSectors()
    {
        int m = ch.Get(RPC.STATE + 12);
        if (m <= 0 || m > BlkDrvOps.MAX_SECTORS)
            return BlkDrvOps.MAX_SECTORS;
        return m;
    }

    /// <summary>Read n sectors from lba into buf (split by the driver's max).</summary>
    public int Read(long lba, int n, long buf)
    {
        int done = 0;
        while (done < n)
        {
            if (Up(this) != 0)
                return -1;
            int k = n - done;
            if (k > MaxOf(this))
                k = MaxOf(this);
            SetLba(this, lba + done);
            ch.Set(RPC.H_B, k);
            if (ch.Call(BlkDrvOps.READ) != 0)
                return -1;
            FsMem.Copy(buf + done * BlkDrvOps.SECTOR, ch.Data(), k * BlkDrvOps.SECTOR);
            done = done + k;
        }
        return 0;
    }

    public int Write(long lba, int n, long buf)
    {
        int done = 0;
        while (done < n)
        {
            if (Up(this) != 0)
                return -1;
            int k = n - done;
            if (k > MaxOf(this))
                k = MaxOf(this);
            FsMem.Copy(ch.Data(), buf + done * BlkDrvOps.SECTOR, k * BlkDrvOps.SECTOR);
            SetLba(this, lba + done);
            ch.Set(RPC.H_B, k);
            if (ch.Call(BlkDrvOps.WRITE) != 0)
                return -1;
            done = done + k;
        }
        return 0;
    }

    /// <summary>READV / WRITEV (BlkDrvOps): k ranges (the list, BlkVec) from / to buf,
    /// their sectors one after the other. 0 or -1.</summary>
    public int ReadV(int k, long list, long buf)
    {
        return Vector(this, BlkDrvOps.READV, k, list, buf);
    }

    public int WriteV(int k, long list, long buf)
    {
        return Vector(this, BlkDrvOps.WRITEV, k, list, buf);
    }

    private static int Vector(BlkDrvClient c, int op, int k, long list, long buf)
    {
        if (k < 1 || k > BlkVec.MAX_SEGS)
            return -1;
        if (Up(c) != 0)
            return -1;
        int total = 0;
        int i = 0;
        while (i < k * 3)
        {
            c.ch.Set(RPC.PATH0 + i * 4, FsMem.ReadU32(list + i * 4));
            if (i % 3 == 2)
                total = total + FsMem.ReadU32(list + i * 4);
            i = i + 1;
        }
        if (total < 1 || total > BlkDrvOps.MAX_SECTORS)
            return -1;
        if (op == BlkDrvOps.WRITEV)
            FsMem.Copy(c.ch.Data(), buf, total * BlkDrvOps.SECTOR);
        c.ch.Set(RPC.H_B, k);
        c.ch.Set(RPC.H_D, c.Unit);
        if (c.ch.Call(op) != 0)
            return -1;
        if (op == BlkDrvOps.READV)
            FsMem.Copy(buf, c.ch.Data(), total * BlkDrvOps.SECTOR);
        return 0;
    }

    public int Flush()
    {
        if (Up(this) != 0)
            return -1;
        ch.Set(RPC.H_D, Unit);
        return ch.Call(BlkDrvOps.FLUSH);
    }
}
