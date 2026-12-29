namespace M12.User;

/// <summary>
/// SRV/BLOCK.ELF: the block layer - of the root volume (vol 0, SVC_BLOCK) and,
/// the same code, of a secondary one (SRV/SATABLK.ELF vol 1, SRV/NVMEBLK.ELF
/// vol 2: Volumes). Each looks at one disk server only (Volumes.DiskSvc): the
/// root volume is on the USB disk (Magnos boots from it - with
/// none, a RAM disk), the secondary ones on the AHCI disks and the NVMe disk.
/// Its volume: the first disk (unit) of that server whose MBR - or GPT
/// (a protective MBR) - has a FAT32 partition, or that is a FAT32
/// superfloppy - no disk is taken whole. It
/// serves volume-relative sectors - the partition start is added here, so
/// nothing above can reach the partition table. Multi-sector requests
/// go to the driver as one call (split by its max). The sector cache and the
/// metadata journal stay with the file system (FS/Block.cs in FAT32.ELF).
/// Clients: its FAT32 server; VFS.ELF for INFO only.
/// State words: 0 ready, 1 sector count, 2 is a real disk, 3 partition
/// start, 4 the disk: its server's service id | its unit << 8, 5 the
/// partition start's high half, 6 the partition table | its entry << 8
/// (BlockDevice.TableKind: none, MBR, GPT, GPT's backup header).
/// </summary>
public static class BlockServer
{
    public static void Main()
    {
        Run(0);
    }

    /// <summary>vol 0: the root volume's block layer (SVC_BLOCK): the USB
    /// disk, waited for at start (BlockDevice.Initialize). vol 1 / 2: a
    /// secondary volume's (SVC_SATA_BLOCK, SVC_NVME_BLOCK): its disk looked for
    /// again at each request until found - no wait at start, no RAM disk.</summary>
    public static void Run(int vol)
    {
        FsShim.InitLocal();
        if (vol != 0)
            BlockDevice.InitializeLate(Volumes.DiskSvc(vol));
        else
            BlockDevice.Initialize();
        // clients: its FAT32 server (sectors), VFS.ELF (INFO only: which disk driver
        // holds the volume - state word 4 - for the test hooks, DiskTestClient)
        RPCServer.Start(Volumes.FatSvc(vol), M12.Abi.SyscallABI.SVC_VFS);
        Console.WriteLine(Volumes.BlockUp(vol));
        while (true)
        {
            int op = RPCServer.Next();
            if (vol != 0 && BlockDevice.Ready == 0)
                BlockDevice.PickOn();
            BlockDevice.Budget(DiskTimes.BlockMs);
            int r = Serve(op);
            RPCServer.State(0, BlockDevice.Ready);
            RPCServer.State(1, (int)BlockDevice.SectorCount);     // unsigned: up to 2^32 - 1 (BlockDev.SectorCount)
            RPCServer.State(2, BlockDevice.UseDisk);
            RPCServer.State(3, (int)BlockDevice.PartStart);
            RPCServer.State(4, BlockDevice.DiskId | (BlockDevice.DiskUnit << 8));
            RPCServer.State(5, (int)(BlockDevice.PartStart >> 32));
            RPCServer.State(6, BlockDevice.TableKind | (BlockDevice.PartIndex << 8));
            RPCServer.Reply(r);
        }
    }

    private static int Serve(int op)
    {
        if (op != BlockOps.INFO && RPCServer.Caller == SVC.Pid(M12.Abi.SyscallABI.SVC_VFS))
            return Capability.Fail(Capability.EPERM);   // VFS: INFO only
        // the volume-relative LBA, unsigned: a FAT32 volume is up to 2^32 - 1
        // sectors (2^31 - 1, signed, before)
        long a = (long)(uint)RPCServer.Arg(RPC.H_A);
        int n = BlkDrvOps.Count(RPCServer.Arg(RPC.H_B));
        if (op == BlockOps.INFO)
            return 0;
        if (op == BlockOps.READ)
        {
            int r = BlockDevice.Read(a, n, RPCServer.Data());
            if (r == 0)
                RPCServer.Wrote(RPCServer.Data(), n * BlkDrvOps.SECTOR);
            return r;
        }
        if (op == BlockOps.WRITE)
            return BlockDevice.Write(a, n, RPCServer.Data());
        if (op == BlockOps.FLUSH)
            return BlockDevice.Flush();
        if (op == BlockOps.READV || op == BlockOps.WRITEV)
        {
            int total = BlockDevice.Vector(op == BlockOps.WRITEV ? 1 : 0, RPCServer.Arg(RPC.H_B), RPCServer.Path0(), RPCServer.Data());
            if (total < 0)
                return total;
            if (op == BlockOps.READV)
                RPCServer.Wrote(RPCServer.Data(), total * BlkDrvOps.SECTOR);
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }
}

/// <summary>The volume (formerly the bottom half of FS/Block.cs).</summary>
public static class BlockDevice
{
    private const int SectorSize = 512;
    private const int RamSectorCount = 256;
    private const int SectorsPerFrame = 8;
    private const int FrameCount = 32;

    private struct FrameSlot { public long Value; }
    private static FrameSlot[] frames;
    private static long scratch;
    private static BlkDrvClient disk;
    public static int Ready;
    public static int UseDisk;
    public static long SectorCount;          // the volume's, up to 2^32 - 1 (MaxVolumeSectors)
    public static long PartStart;            // absolute: the disk's own LBA (an LBA48 disk: past 2^32)
    // the partition table the volume came from (state word 6: TableKind | PartIndex << 8;
    // FatOps.BLOCK_TABLE, SYS_FAT_CRASH 38): 0 none (a superfloppy), 1 MBR, 2 GPT,
    // 3 GPT through its backup header; PartIndex its entry, from 1
    public const int TableNone = 0;
    public const int TableMbr = 1;
    public const int TableGpt = 2;
    public const int TableGptBackup = 3;
    public static int TableKind;
    public static int PartIndex;
    public static int DiskId;
    public static int DiskUnit;              // the volume's disk among its server's (BlkDrvOps unit)

    // The root volume's disk: its server registers at boot, its driver
    // (DRV/XHCI.ELF) enumerates the USB devices after the controller's reset -
    // asked again until it serves a FAT32 volume, at most this long. Bounded:
    // FAT32.ELF (and VFS.ELF through it) wait up to RPCClient.FirstWaitMs (30 s)
    // for this server to register, which it does after the search.
    private const int StartWaitMs = 20000;

    /// <summary>The root volume: the USB disk's FAT32 volume
    /// (Magnos boots from the USB disk; the AHCI and NVMe disks are secondary
    /// volumes, never the root). None within StartWaitMs: a RAM disk.</summary>
    public static void Initialize()
    {
        Ready = 0; UseDisk = 0; SectorCount = 0; PartStart = 0; DiskId = 0; TableKind = 0; PartIndex = 0;
        scratch = FsMem.AllocFrame();
        if (scratch == 0)
            return;
        diskSvc = M12.Abi.SyscallABI.SVC_USB_DISK;
        int lo = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_BOOTVOL, 0, 0);
        int hi = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, M12.Abi.SyscallABI.SVC_BOOTVOL, 1, 0);
        wantSerial = lo < 0 || hi < 0 ? -1 : ((long)hi << 16) | (long)lo;
        if (wantSerial < 0)
            Console.WriteLine("Block: the loader named no boot volume - the first USB disk with FAT32 is the root");
        long start = Sys.Uptime();
        while (UseDisk == 0 && Sys.Uptime() - start < StartWaitMs)
        {
            PickOn();
            if (UseDisk == 0)
                Sys.Sleep(50);
        }
        if (UseDisk == 0)
        {
            SectorCount = RamSectorCount;
            frames = new FrameSlot[FrameCount];
            int i = 0;
            while (i < FrameCount)
            {
                long p = FsMem.AllocFrame();
                if (p == 0) { Console.WriteLine("Block: alloc failed"); return; }
                FsMem.ZeroPage(p);
                frames[i].Value = p;
                i = i + 1;
            }
            Console.WriteLine(wantSerial < 0 ? "Block: no USB disk with a FAT32 volume - ramdisk ready (128K)"
                : "Block: no USB disk with the boot volume - ramdisk ready (128K)");
        }
        Ready = 1;
    }

    private static BlkDrvClient volDisk;
    private static int diskSvc;

    // The root volume: the FAT volume serial the loader started from (SVC_BOOTVOL;
    // -1: none named - any). Only the volume with it is taken: another USB
    // disk with FAT32 - a second stick, enumerated first - is not the root.
    // Secondary volumes: -1.
    private static long wantSerial;
    private const int BsVolId = 67;
    private static int otherSaid;          // FAT32 boot sector: the volume serial (BS_VolID)

    // 1 if the FAT32 boot sector at bs (in the scratch frame) is the volume
    // this layer wants
    private static int SerialOk(long bs)
    {
        if (wantSerial < 0)
            return 1;
        long v = (long)(uint)(FsMem.ReadU8(bs + BsVolId) | (FsMem.ReadU8(bs + BsVolId + 1) << 8)
            | (FsMem.ReadU8(bs + BsVolId + 2) << 16) | (FsMem.ReadU8(bs + BsVolId + 3) << 24));
        if (v == wantSerial)
            return 1;
        if (otherSaid == 0)
            Console.WriteLine("Block: a FAT32 volume that is not the boot volume (another serial) - not the root");
        otherSaid = 1;                           // once: the search asks again every 50 ms
        return 0;
    }

    /// <summary>A secondary volume's block layer: nothing yet (PickOn at a
    /// request). svc: its disk server.</summary>
    public static void InitializeLate(int svc)
    {
        Ready = 0; UseDisk = 0; SectorCount = 0; PartStart = 0; DiskId = 0; TableKind = 0; PartIndex = 0;
        diskSvc = svc;
        wantSerial = -1;
        scratch = FsMem.AllocFrame();
    }

    /// <summary>The first disk (unit) of this volume's disk server that holds
    /// a FAT32 volume (partition, or the disk as a superfloppy) - selected,
    /// Ready 1. INFO is asked each time: the server answers what its disks are
    /// now (a disk server whose driver is not up: not ready).</summary>
    public static void PickOn()
    {
        if (scratch == 0)
            return;
        if (volDisk == null)
            volDisk = new BlkDrvClient(diskSvc, DiskTimes.BlockDrvMs);
        volDisk.SetBudget(DiskTimes.BlockMs);
        int units = 1;
        int u = 0;
        while (u < units)
        {
            volDisk.Unit = u;
            volDisk.Private(BlkDrvOps.INFO, 0);
            if (u == 0)
                units = volDisk.Units();
            long count = volDisk.StateWord(0) == 1 ? volDisk.SectorCount() : 0;
            if (count >= RamSectorCount && FindVolume(volDisk, count) != 0)
            {
                Ready = 1;
                return;
            }
            u = u + 1;
        }
        volDisk.Unit = 0;
    }

    // MBR layout: 4 partition entries of 16 bytes from offset 446 (type at
    // +4, start LBA at +8, sector count at +12), signature 55AA at 510.
    private const int MbrPartTable = 446;
    private const int MbrPartEntrySize = 16;
    private const int PartTypeFat32Chs = 0x0B;
    private const int PartTypeFat32Lba = 0x0C;
    private const int BpbFsTypeOffset = 82;  // FAT32 BPB: "FAT32   "

    private static int ScratchU32(int off)
    {
        return FsMem.ReadU8(scratch + off) | (FsMem.ReadU8(scratch + off + 1) << 8)
            | (FsMem.ReadU8(scratch + off + 2) << 16) | (FsMem.ReadU8(scratch + off + 3) << 24);
    }

    /// <summary>1 and the volume selected when disk c carries FAT32: the
    /// first FAT32 partition (0x0B/0x0C) of its MBR, or the whole disk when
    /// sector 0 is itself a FAT32 boot sector (superfloppy).</summary>
    private static int FindVolume(BlkDrvClient c, long count)
    {
        if (c.Read(0, 1, scratch) != 0)
            return 0;
        if (FsMem.ReadU8(scratch + 510) != 0x55 || FsMem.ReadU8(scratch + 511) != 0xAA)
            return 0;
        if (FsMem.ReadU8(scratch + BpbFsTypeOffset) == 'F' && FsMem.ReadU8(scratch + BpbFsTypeOffset + 1) == 'A'
            && FsMem.ReadU8(scratch + BpbFsTypeOffset + 2) == 'T' && FsMem.ReadU8(scratch + BpbFsTypeOffset + 3) == '3'
            && FsMem.ReadU8(scratch + BpbFsTypeOffset + 4) == '2')
        {
            Console.WriteLine("Block: FAT32 at LBA 0 (no partition table)");
            if (SerialOk(scratch) == 0)
                return 0;
            Select(c, 0, count > MaxVolumeSectors ? MaxVolumeSectors : count);
            TableKind = TableNone;
            PartIndex = 0;
            return 1;
        }
        // a protective MBR (an entry of type 0xEE): the disk is GPT
        int p = 0;
        while (p < 4)
        {
            if (FsMem.ReadU8(scratch + MbrPartTable + p * MbrPartEntrySize + 4) == PartTypeGptProtective)
                return FindGptVolume(c, count);
            p = p + 1;
        }
        int i = 0;
        while (i < 4)
        {
            int e = MbrPartTable + i * MbrPartEntrySize;
            int type = FsMem.ReadU8(scratch + e + 4);
            long start = (long)(uint)ScratchU32(e + 8);   // unsigned: the MBR's 32 bits
            long size = (long)(uint)ScratchU32(e + 12);
            if ((type == PartTypeFat32Chs || type == PartTypeFat32Lba) && start > 0 && size > 0
                && start < count && size <= count - start)
            {
                Console.Write("Block: FAT32 partition ");
                Console.Write(i + 1);
                Console.Write(" at LBA ");
                Console.Write((int)start);
                Console.Write(", ");
                Console.Write((int)(size / 2048));
                Console.WriteLine(" MiB");
                if (size > MaxVolumeSectors)
                {
                    Console.WriteLine("Block: the partition is past 2^32 sectors (2 TiB) - more than a FAT32 volume counts; not used");
                    return 0;
                }
                // its boot sector after the MBR in the scratch frame (the
                // table is still read from the first 512 bytes)
                if (wantSerial < 0 || (c.Read(start, 1, scratch + 512) == 0 && SerialOk(scratch + 512) != 0))
                {
                    Select(c, start, size);
                    TableKind = TableMbr;
                    PartIndex = i + 1;
                    return 1;
                }
            }
            i = i + 1;
        }
        return 0;
    }


    // GPT (FS/Gpt.cs): the scratch frame holds the
    // MBR at +0, the header at +512, a sector of entries at +1024, a
    // candidate's boot sector at +1536.
    private const int PartTypeGptProtective = 0xEE;

    /// <summary>1 and the volume selected when the GPT of disk c (count
    /// sectors) has a FAT32 partition (EFI System or basic data type, its
    /// first sector a FAT32 boot sector; the boot volume's serial when one is
    /// wanted): the primary header (LBA 1), or the backup (the last LBA)
    /// when the primary or its entries fail their checks.</summary>
    private static int FindGptVolume(BlkDrvClient c, long count)
    {
        int r = GptFrom(c, count, 1, TableGpt);
        if (r >= 0)
            return r;
        Console.WriteLine("Block: GPT - trying the backup header at the disk's last LBA");
        r = GptFrom(c, count, count - 1, TableGptBackup);
        if (r >= 0)
            return r;
        Console.WriteLine("Block: GPT - the backup header is not valid either: no volume on this disk");
        return 0;
    }

    private static int espSaid;

    // -1: this header (or its entries) not valid; 0: valid, no FAT32 partition
    // (the boot volume's serial wanted: none with it); 1: selected
    private static int GptFrom(BlkDrvClient c, long count, long lba, int kind)
    {
        long hdr = scratch + 512;
        long ent = scratch + 1024;
        long bs = scratch + 1536;
        if (c.Read(lba, 1, hdr) != 0)
            return -1;
        int bad = Gpt.HeaderCheck(hdr, lba, count);
        if (bad != 0)
        {
            Console.Write("Block: GPT header at LBA ");
            Console.Write((int)lba);
            Console.Write(" not valid (check ");
            Console.Write(bad);
            Console.WriteLine(")");
            return -1;
        }
        long at = Gpt.U64(hdr + Gpt.HEntriesLba);
        int n = Gpt.U32(hdr + Gpt.HEntryCount);
        int esz = Gpt.U32(hdr + Gpt.HEntrySize);
        int perSector = 512 / esz;
        int total = n * esz;
        int crc = Gpt.CrcStart;
        long start = 0;
        long size = 0;
        int index = 0;
        int s = 0;
        while (s * 512 < total)
        {
            if (c.Read(at + s, 1, ent) != 0)
                return -1;
            int bytes = total - s * 512;
            if (bytes > 512)
                bytes = 512;
            crc = Gpt.Crc(crc, ent, bytes);
            int k = 0;
            while (index == 0 && k < perSector && s * perSector + k < n)
            {
                long e = ent + k * esz;
                // a secondary volume (/SATA, /NVME) is never an EFI System
                // Partition: on a real computer it holds the installed
                // system's boot loader
                if (diskSvc != M12.Abi.SyscallABI.SVC_USB_DISK && Gpt.IsEsp(e) != 0)
                {
                    if (espSaid == 0)
                        Console.WriteLine("Block: an EFI System Partition on an internal disk - left alone");
                    espSaid = 1;
                }
                else if (Gpt.IsFatType(e) != 0 && Gpt.EntryInRange(e, hdr) != 0)
                {
                    long first = Gpt.U64(e + Gpt.EFirstLba);
                    long len = Gpt.U64(e + Gpt.ELastLba) - first + 1;
                    if (c.Read(first, 1, bs) == 0 && IsFat32Bs(bs) != 0 && SerialOk(bs) != 0)
                    {
                        start = first;
                        size = len;
                        index = s * perSector + k + 1;
                    }
                }
                k = k + 1;
            }
            s = s + 1;
        }
        if (Gpt.CrcEnd(crc) != Gpt.U32(hdr + Gpt.HEntriesCrc))
        {
            Console.Write("Block: GPT entries at LBA ");
            Console.Write((int)at);
            Console.WriteLine(" fail their CRC32");
            return -1;
        }
        if (index == 0)
            return 0;
        Console.Write("Block: FAT32 partition ");
        Console.Write(index);
        Console.Write(kind == TableGptBackup ? " (GPT, backup header) at LBA " : " (GPT) at LBA ");
        Console.Write((int)start);
        Console.Write(", ");
        Console.Write((int)(size / 2048));
        Console.WriteLine(" MiB");
        if (size > MaxVolumeSectors)
        {
            Console.WriteLine("Block: the partition is past 2^32 sectors (2 TiB) - more than a FAT32 volume counts; not used");
            return 0;
        }
        Select(c, start, size);
        TableKind = kind;
        PartIndex = index;
        return 1;
    }

    private static int IsFat32Bs(long bs)
    {
        if (FsMem.ReadU8(bs + 510) != 0x55 || FsMem.ReadU8(bs + 511) != 0xAA)
            return 0;
        return FsMem.ReadU8(bs + BpbFsTypeOffset) == 'F' && FsMem.ReadU8(bs + BpbFsTypeOffset + 1) == 'A'
            && FsMem.ReadU8(bs + BpbFsTypeOffset + 2) == 'T' && FsMem.ReadU8(bs + BpbFsTypeOffset + 3) == '3'
            && FsMem.ReadU8(bs + BpbFsTypeOffset + 4) == '2' ? 1 : 0;
    }

    // A volume's sectors: up to 2^32 - 1 (2 TiB), FAT32's own limit (its
    // BPB counts them in 32 bits). Block and FAT32 take a volume LBA as a
    // long, the wire and the journal as 4 bytes read unsigned
    // (as ints they would end at 2^31 - 1, 1 TiB).
    private const long MaxVolumeSectors = 0xFFFFFFFFL;

    private static void Select(BlkDrvClient c, long start, long size)
    {
        disk = c;
        UseDisk = 1;
        DiskId = c.Id;
        DiskUnit = c.Unit;
        PartStart = start;
        SectorCount = size;
    }

    /// <summary>This request's disk calls end within ms (DiskTimes).</summary>
    public static void Budget(int ms)
    {
        if (UseDisk != 0)
            disk.SetBudget(ms);
    }

    private static long RamAddr(long lba)
    {
        return frames[(int)(lba / SectorsPerFrame)].Value + (lba % SectorsPerFrame) * SectorSize;
    }

    private static int InRange(long lba, int n)
    {
        if (Ready == 0 || lba < 0 || n <= 0 || n > SectorCount || lba > SectorCount - n)
            return 0;
        return 1;
    }

    public static int Read(long lba, int n, long buf)
    {
        if (InRange(lba, n) == 0)
            return Capability.Fail(Capability.EINVAL);
        if (UseDisk != 0)
        {
            if (disk.Read(PartStart + lba, n, buf) != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        int i = 0;
        while (i < n)
        {
            FsMem.Copy(buf + i * SectorSize, RamAddr(lba + i), SectorSize);
            i = i + 1;
        }
        return 0;
    }

    public static int Write(long lba, int n, long buf)
    {
        if (InRange(lba, n) == 0)
            return Capability.Fail(Capability.EINVAL);
        if (UseDisk != 0)
        {
            if (disk.Write(PartStart + lba, n, buf) != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        int i = 0;
        while (i < n)
        {
            FsMem.Copy(RamAddr(lba + i), buf + i * SectorSize, SectorSize);
            i = i + 1;
        }
        return 0;
    }

    public static int Flush()
    {
        if (UseDisk != 0)
            return disk.Flush();
        return 0;
    }

    private static long vecAbs;              // a vector's list with the disk's own LBAs

    /// <summary>READV / WRITEV: k ranges (the list, BlkVec, volume-relative) from /
    /// to buf, as one request to the disk (its LBAs + the partition start). The
    /// sectors, or -1 (EINVAL a bad list, EIO).</summary>
    public static int Vector(int write, int k, long list, long buf)
    {
        int total = BlkVec.Check(list, k, SectorCount);
        if (Ready == 0 || total < 0)
            return Capability.Fail(Capability.EINVAL);
        if (UseDisk != 0)
        {
            if (vecAbs == 0)
                vecAbs = FsMem.AllocBytes(BlkVec.MAX_SEGS * BlkVec.ENTRY);
            if (vecAbs == 0)
                return Capability.Fail(Capability.EIO);
            int i = 0;
            while (i < k)
            {
                BlkVec.Set(vecAbs, i, PartStart + BlkVec.Lba(list, i), BlkVec.Count(list, i));
                i = i + 1;
            }
            int r = write != 0 ? disk.WriteV(k, vecAbs, buf) : disk.ReadV(k, vecAbs, buf);
            if (r != 0)
                return Capability.Fail(Capability.EIO);
            return total;
        }
        int off = 0;
        int s = 0;
        while (s < k)
        {
            long lba = BlkVec.Lba(list, s);
            int n = BlkVec.Count(list, s);
            int j = 0;
            while (j < n)
            {
                if (write != 0)
                    FsMem.Copy(RamAddr(lba + j), buf + (off + j) * SectorSize, SectorSize);
                else
                    FsMem.Copy(buf + (off + j) * SectorSize, RamAddr(lba + j), SectorSize);
                j = j + 1;
            }
            off = off + n;
            s = s + 1;
        }
        return total;
    }
}
