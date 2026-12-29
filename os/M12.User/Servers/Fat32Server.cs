namespace M12.User;

/// <summary>
/// SRV/FAT32.ELF: the FAT32 driver (FAT32*.cs) with its sector cache and
/// metadata journal (Block.cs), over BLOCK.ELF. Client: VFS.ELF only. The
/// driver code is unchanged: in this process (FsShim.Local) its "user
/// buffers" are the caller's data window and its errno goes into the reply.
/// State words, refreshed on every reply (FatClient reads them without a
/// call): 0 ready, 1 last cluster, 2/3 last size lo/hi, 4 last dir lba,
/// 5 last dir offset, 6 corrupt, 7 orphans finished, 8 last write time,
/// 9/10/11 the kept file of the last DELETE / RENAME / ORPHAN_AT: its first
/// cluster, its entry's lba and offset; 12 mounted read-only (FAT32.AskFirst).
/// </summary>
public static class Fat32Server
{
    public static void Main()
    {
        Run(0);
    }

    private static int lateMode;
    private static long lastTry;
    private const int RetryMs = 1000;
    public static int Mounts;            // a secondary volume: times it was mounted (a new disk, or the same again)

    /// <summary>vol 0: the root volume (SVC_FAT32 over SVC_BLOCK). vol 1 / 2: a
    /// secondary one (SVC_SATA_FAT / SVC_NVME_FAT over its block layer -
    /// Volumes). Its disk may be missing or have no FAT32 volume: not there at
    /// start is no error - looked for again at a request, at most once a
    /// RetryMs.</summary>
    public static void Run(int vol)
    {
        lateMode = vol;
        FsShim.InitLocal();
        if (vol != 0)
        {
            BlockDev.Svc = Volumes.BlockSvc(vol);
            FAT32.NoSeed = 1;
            FAT32.AskFirst = 1;
        }
        else
        {
            Block.Initialize();
            FAT32.Initialize();
        }
        RPCServer.Start(M12.Abi.SyscallABI.SVC_VFS, 0);
        Console.WriteLine(Volumes.FatUp(vol));
        if (vol != 0)
            lastTry = Sys.Uptime() - RetryMs;
        while (true)
        {
            int op = RPCServer.Next();
            if (lateMode != 0 && FAT32.IsReady() == 0 && Sys.Uptime() - lastTry >= RetryMs)
            {
                lastTry = Sys.Uptime();
                Block.Initialize();
                if (Block.IsReady() != 0)
                {
                    FAT32.Initialize();
                    if (FAT32.IsReady() != 0)
                        Mounts = Mounts + 1;
                }
            }
            int r = Serve(op);
            long s = FAT32.GetLastSize();
            RPCServer.State(0, FAT32.IsReady());
            RPCServer.State(1, FAT32.GetLastCluster());
            RPCServer.State(2, (int)s);
            RPCServer.State(3, (int)(s >> 32));
            RPCServer.State(4, (int)FAT32.GetLastDirLba());   // 4 bytes, unsigned at SET_TARGET_DIR (a volume up to 2^32 - 1 sectors)
            RPCServer.State(5, FAT32.GetLastDirOff());
            RPCServer.State(6, FAT32.WasCorrupt());
            RPCServer.State(7, FAT32.OrphansFinished);
            RPCServer.State(8, FAT32.GetLastMtime());
            RPCServer.State(9, FAT32.KeptClus);
            RPCServer.State(10, (int)FAT32.KeptLba);
            RPCServer.State(11, FAT32.KeptOff);
            RPCServer.State(12, FAT32.ReadOnly);
            RPCServer.Reply(r);
        }
    }

    private static long Off()
    {
        return (long)(uint)RPCServer.Arg(RPC.H_A) | ((long)RPCServer.Arg(RPC.H_B) << 32);
    }

    private static int Len()
    {
        int n = RPCServer.Arg(RPC.H_C);
        if (n > RPC.DATA_MAX)
            n = RPC.DATA_MAX;
        return n;
    }

    private static int clientTx;          // a TX_BEGIN without its TX_END yet

    // 1 for an operation that changes the volume
    private static int Changes(int op)
    {
        if (op == FatOps.WRITE_AT || op == FatOps.WRITE_FILE || op == FatOps.TRUNCATE || op == FatOps.CREATE
            || op == FatOps.DELETE || op == FatOps.RENAME || op == FatOps.RMDIR || op == FatOps.MKDIR
            || op == FatOps.BLK_WRITE || op == FatOps.SET_SIZE || op == FatOps.SET_TIME || op == FatOps.TX_BEGIN
            || op == FatOps.FSCK_INJECT || op == FatOps.FSCK_UNDO || op == FatOps.ORPHAN_RELEASE
            || op == FatOps.ADOPT || op == FatOps.TEST_UNADOPT)
            return 1;
        return 0;
    }

    private static int Serve(int op)
    {
        int a = RPCServer.Arg(RPC.H_A);
        nint p0 = RPCServer.Path0();
        nint d = RPCServer.Data();
        if (op == FatOps.NOP)
            return 0;
        // A client transaction holds only WRITE_ATs (VFS is one thread: its
        // WriteAt sends nothing else between TX_BEGIN and TX_END). Any other
        // operation means its TX_END is not coming (the client failed or went
        // away): the transaction is committed here, so the operations after
        // it never nest inside one that never ends.
        if (clientTx != 0 && op != FatOps.WRITE_AT && op != FatOps.TX_END && op != FatOps.TX_BEGIN)
        {
            clientTx = 0;
            Block.TxEnd();
        }
        // A commit that failed (Block's failed state): the volume takes no
        // change until it is mounted again; reads go on
        if (Block.IsFailed() != 0 && Changes(op) != 0)
            return Capability.Fail(M12.Abi.SyscallABI.EROFS);
        if (op == FatOps.LOOKUP)
            return FAT32.Lookup(p0);
        if (op == FatOps.LOOKUP_ANY)
            return FAT32.LookupAny(p0);
        if (op == FatOps.LOOKUP_FILE)
            return FAT32.LookupFile(p0);
        if (op == FatOps.RESOLVE_DIR)
            return FAT32.ResolveDir(p0);
        if (op == FatOps.SET_TARGET)
        {
            long size = (long)(uint)RPCServer.Arg(RPC.H_B) | ((long)RPCServer.Arg(RPC.H_C) << 32);
            FAT32.SetTarget(a, size);
            return 0;
        }
        if (op == FatOps.SET_TARGET_DIR)
        {
            FAT32.SetTargetDir((long)(uint)a, RPCServer.Arg(RPC.H_B));
            return 0;
        }
        if (op == FatOps.READ_AT)
            return FAT32.ReadAt(Off(), d, Len());
        if (op == FatOps.WRITE_AT)
            return FAT32.WriteAt(Off(), d, Len());
        if (op == FatOps.READ_AT_KERNEL)
            return FAT32.ReadAtKernel(Off(), d, Len());
        if (op == FatOps.LIST_ROOT)
            return FAT32.ListRoot(d, Len());
        if (op == FatOps.LIST_DIR_CLUS)
            return FAT32.ListDirCluster(a, d, Len());
        if (op == FatOps.LIST_DIR)
            return FAT32.ListDir(p0, d, Len());
        if (op == FatOps.READ_FILE)
            return FAT32.ReadFile(p0, d, Len());
        if (op == FatOps.WRITE_FILE)
            return FAT32.WriteFile(p0, d, Len());
        if (op == FatOps.TRUNCATE)
            return FAT32.Truncate();
        if (op == FatOps.SET_SIZE)
            return FAT32.SetSize(Off());
        if (op == FatOps.TX_BEGIN)
        {
            // a client transaction left open (its client went away before
            // TX_END) is closed first: it never stays open for good
            if (clientTx != 0)
                Block.TxEnd();
            Block.TxBegin();
            clientTx = 1;
            return 0;
        }
        if (op == FatOps.TX_END)
        {
            if (clientTx == 0)
                return 0;
            clientTx = 0;
            if (Block.TxEnd() != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == FatOps.SET_TIME)
            return FAT32.SetTime(a);
        if (op == FatOps.STATFS)
            return FAT32.StatFs(d);
        if (op == FatOps.CREATE)
            return FAT32.Create(p0);
        if (op == FatOps.DELETE)
            return FAT32.Delete(p0, a);
        if (op == FatOps.RENAME)
            return FAT32.Rename(p0, RPCServer.Path1(), a);
        if (op == FatOps.RMDIR)
            return FAT32.RmDir(p0);
        if (op == FatOps.MKDIR)
            return FAT32.MkDir(p0);
        if (op == FatOps.ORPHAN_AT)
            return FAT32.OrphanAt(a);
        if (op == FatOps.ORPHAN_RELEASE)
            return FAT32.OrphanRelease(a);
        if (op == FatOps.ORPHAN_COUNT)
            return FAT32.OrphanCount();
        if (op == FatOps.ADOPT)
            return FAT32.Adopt(p0);
        if (op == FatOps.TEST_UNADOPT)
            return FAT32.TestUnadopt(p0);
        if (op == FatOps.TEST_CHANNEL)
            return RPCClient.ChannelRetryTest(M12.Abi.SyscallABI.SVC_BLOCK);
        if (op == FatOps.DISK_DRIVER)
            return BlockDev.DriverId();
        if (op == FatOps.BLOCK_TABLE)
            return BlockDev.TableInfo();
        if (op == FatOps.VOL_SERIAL)
            return FAT32.VolSerialHalf(a & 1);
        if (op == FatOps.TEST_FULL)
            return FAT32.TestFull(a, RPCServer.Arg(RPC.H_B));
        if (op == FatOps.TEST_ORPH_FAIL)
            return FAT32.TestOrphanFail(a, RPCServer.Arg(RPC.H_B));
        if (op == FatOps.CLEAR_CORRUPT)
        {
            FAT32.ClearCorrupt();
            return 0;
        }
        if (op == FatOps.VERIFY)
            return FAT32.Verify(a);
        if (op == FatOps.FSCK_COUNT)
            return FAT32.FsckCount(a);
        if (op == FatOps.FSCK_INJECT)
        {
            nint q0 = 0;
            nint q1 = 0;
            if (RPCServer.Arg(RPC.H_B) != 0)
                q0 = p0;
            if (RPCServer.Arg(RPC.H_C) != 0)
                q1 = RPCServer.Path1();
            return FAT32.FsckInject(a, q0, q1);
        }
        if (op == FatOps.FSCK_UNDO)
            return FAT32.FsckUndo();
        if (op == FatOps.REMOUNT)
        {
            clientTx = 0;                 // the "reboot" forgot every open transaction
            return FAT32.Remount();
        }
        if (op == FatOps.WRITABLE)
        {
            if (lateMode == 0)
                return Capability.Fail(Capability.EINVAL);
            clientTx = 0;
            return FAT32.SetWritable(a);
        }
        // (the LBA unsigned: a volume up to 2^32 - 1 sectors; -1 is past every one)
        if (op == FatOps.BLK_READ)
            return Block.Read((long)(uint)a, d);
        if (op == FatOps.BLK_WRITE)
            return Block.Write((long)(uint)a, d);
        if (op == FatOps.FAULT)
        {
            RPCServer.Fault = a;
            return 0;
        }
        if (op == FatOps.TX_LIMIT)
            return Block.SetTxLimit(a);
        if (op == FatOps.ERR_MARKS)
            return a == 0 ? FAT32.CorruptMarks : (a == 2 ? Block.LostWrites() : (a == 3 ? Block.VectorsSent : FAT32.IoErrorMarks));   // 2: Pokes / zeroed sectors lost (Block.NoteLost), 3: vectors written (Block.VecSend)
        return Capability.Fail(Capability.EINVAL);
    }
}
