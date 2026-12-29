namespace M12.User;

/// <summary>
/// DRV/NVME.ELF: the NVMe controller's driver process (boot module 8 =
/// SVC_NVME) - the hardware alone (Drivers/NVMe.cs: the controller, its queues,
/// the commands, the recovery, the interrupt). One client, SRV/NVME.ELF
/// (SVC_NVME_DISK, Servers/NVMeServer.cs -> DiskServer.cs), which holds
/// everything that is not hardware: the block-driver contract to BLOCK.ELF and
/// the test hooks. It is asked in the same words (BlkDrvOps) plus the drivers'
/// test ops (DrvOps); it registers no kind, so BLOCK.ELF never takes it for a
/// disk of its own. As DRV/AHCI.ELF: every request ends within
/// DiskTimes.RequestMs (NVMe.Begin), recovery included; a driver that dies costs
/// its server one EIO (the kernel quiesces the controller, a new driver is
/// started - it disables the controller before it lets it master again).
/// Without an NVMe controller (or namespace) it stays up, not ready.
/// </summary>
public static class NVMeDriver
{
    private static long workBuf;

    public static void Main()
    {
        FsShim.InitLocal();
        // registered first (answered once the controller is set up)
        RPCServer.Start(M12.Abi.SyscallABI.SVC_NVME_DISK, 0);
        NVMe.Initialize();
        Console.WriteLine("nvme: driver up");
        while (true)
        {
            int op = RPCServer.Next();
            // one disk (its namespace): unit 0 only (BlkDrvOps)
            int here = RPCServer.Arg(RPC.H_D) == 0 ? 1 : 0;
            int r;
            if (here != 0)
                r = Serve(op);
            else
                r = op == BlkDrvOps.INFO ? 0 : Capability.Fail(M12.Abi.SyscallABI.ENODEV);
            long count = here != 0 ? NVMe.GetSectorCount() : 0;
            RPCServer.State(0, here != 0 ? NVMe.IsReady() : 0);
            RPCServer.State(1, (int)count);
            RPCServer.State(2, BlkDrvOps.SECTOR);
            RPCServer.State(3, NVMe.MaxSectors());
            RPCServer.State(4, (int)(count >> 32));
            RPCServer.State(5, 1);               // 64-bit block numbers: every sector reachable (`test lba48`)
            RPCServer.State(6, NVMe.IsStarting());   // 1: still starting (CAP.TO not past) - not ready yet, not failed
            RPCServer.State(7, NVMe.BlockBytes());
            RPCServer.State(8, NVMe.StartedMs());   // a bring-up that was put off: how long it took (ms)
            RPCServer.State(9, 1);               // units: one
            RPCServer.State(TestDisk.MARK, here != 0 ? NVMe.IsTestDisk() : 0);
            RPCServer.Reply(r);
        }
    }

    private static int Serve(int op)
    {
        // the LBA: A its low 32 bits, C its high ones (BlkDrvOps)
        long a = (long)(uint)RPCServer.Arg(RPC.H_A) | ((long)RPCServer.Arg(RPC.H_C) << 32);
        int n = BlkDrvOps.Count(RPCServer.Arg(RPC.H_B));
        NVMe.ContinueStart();                    // a controller still starting: on with its bring-up
        if (op == BlkDrvOps.INFO)
            return 0;
        NVMe.Begin();                            // everything below: within DiskTimes.RequestMs
        if (op == BlkDrvOps.READ || op == BlkDrvOps.WRITE)
        {
            if (a < 0 || n > NVMe.GetSectorCount() || a > NVMe.GetSectorCount() - n || n > NVMe.MaxSectors())
                return Capability.Fail(Capability.EINVAL);
            if (op == BlkDrvOps.READ)
            {
                if (NVMe.ReadSectors(a, n, RPCServer.Data()) != 0)
                    return Capability.Fail(Capability.EIO);
                RPCServer.Wrote(RPCServer.Data(), n * BlkDrvOps.SECTOR);
                return 0;
            }
            if (NVMe.WriteSectors(a, n, RPCServer.Data()) != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == BlkDrvOps.READV || op == BlkDrvOps.WRITEV)
        {
            // one range after the other (a queue of its own each: not yet)
            int k = RPCServer.Arg(RPC.H_B);
            long list = RPCServer.Path0();
            int total = BlkVec.Check(list, k, NVMe.GetSectorCount());
            if (total < 0)
                return Capability.Fail(Capability.EINVAL);
            int off = 0;
            int i = 0;
            while (i < k)
            {
                long lba = BlkVec.Lba(list, i);
                int cnt = BlkVec.Count(list, i);
                int done = 0;
                while (done < cnt)
                {
                    int c = cnt - done;
                    if (c > NVMe.MaxSectors())
                        c = NVMe.MaxSectors();
                    long at = RPCServer.Data() + (long)(off + done) * BlkDrvOps.SECTOR;
                    int rr = op == BlkDrvOps.READV ? NVMe.ReadSectors(lba + done, c, at) : NVMe.WriteSectors(lba + done, c, at);
                    if (rr != 0)
                        return Capability.Fail(Capability.EIO);
                    done = done + c;
                }
                off = off + cnt;
                i = i + 1;
            }
            if (op == BlkDrvOps.READV)
                RPCServer.Wrote(RPCServer.Data(), total * BlkDrvOps.SECTOR);
            return 0;
        }
        if (op == BlkDrvOps.FLUSH)
        {
            if (NVMe.Flush() != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == DrvOps.RECOVERY_TEST)
        {
            if (workBuf == 0)
                workBuf = FsMem.AllocFrame();
            if (workBuf == 0)
                return 100;
            return NVMe.RecoveryTest(workBuf);
        }
        if (op == DrvOps.CRASH)
        {
            RPCServer.Fault = 1;                 // the next call is a write to address 16: the kernel kills us
            return 0;
        }
        if (op == DrvOps.HANG)
            return NVMe.SetHang((int)a);
        if (op == DrvOps.BAD_READ)
            return NVMe.BadRead((int)a);
        return Capability.Fail(Capability.EINVAL);
    }
}
