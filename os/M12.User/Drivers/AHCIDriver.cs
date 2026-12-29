namespace M12.User;

/// <summary>
/// DRV/AHCI.ELF: the AHCI controller's driver process (boot module 6 =
/// SVC_AHCI) - the hardware alone (Drivers/AHCI.cs: the controller, its ports
/// - one disk each, a unit - the commands, the recovery, the interrupt). One client, SRV/AHCI.ELF
/// (SVC_DISK, Servers/AHCIServer.cs), which holds everything that is not
/// hardware: the block-driver contract to BLOCK.ELF and the test hooks. It is
/// asked in the same words (BlkDrvOps) plus its own (DrvOps); it registers no
/// kind, so BLOCK.ELF never takes it for a disk of its own. Every request
/// names its unit (H_D, BlkDrvOps); the state words of the reply are that
/// unit's, word 9 the number of units.
/// Every request ends within DiskTimes.RequestMs (AHCI.Begin), recovery
/// included. A driver that dies costs its server one EIO: the kernel quiesces
/// the controller, the server has a new driver started (SVC_RESTART) and goes
/// on - BLOCK.ELF keeps the same disk server.
/// </summary>
public static class AHCIDriver
{
    private static long workBuf;

    public static void Main()
    {
        FsShim.InitLocal();
        // registered first (answered once the controller is set up)
        RPCServer.Start(M12.Abi.SyscallABI.SVC_DISK, 0);
        AHCI.Initialize();
        Console.WriteLine("ahci: driver up");
        while (true)
        {
            int op = RPCServer.Next();
            int unit = RPCServer.Arg(RPC.H_D);
            int r;
            if (AHCI.Select(unit) != 0)
                r = op == BlkDrvOps.INFO ? 0 : Capability.Fail(M12.Abi.SyscallABI.ENODEV);   // no such disk
            else
                r = Serve(op);
            int here = AHCI.Select(unit) == 0 ? 1 : 0;
            long count = here != 0 ? AHCI.GetSectorCount() : 0;
            RPCServer.State(0, here != 0 ? AHCI.IsReady() : 0);
            RPCServer.State(1, (int)count);
            RPCServer.State(2, BlkDrvOps.SECTOR);
            RPCServer.State(3, BlkDrvOps.MAX_SECTORS);
            RPCServer.State(4, (int)(count >> 32));
            RPCServer.State(5, here != 0 ? AHCI.HasLba48() : 0);
            RPCServer.State(9, AHCI.Units());
            RPCServer.State(TestDisk.MARK, here != 0 ? AHCI.IsTestDisk() : 0);
            RPCServer.Reply(r);
        }
    }

    private static int Serve(int op)
    {
        // the LBA: A its low 32 bits, C its high ones (BlkDrvOps)
        long a = (long)(uint)RPCServer.Arg(RPC.H_A) | ((long)RPCServer.Arg(RPC.H_C) << 32);
        int n = BlkDrvOps.Count(RPCServer.Arg(RPC.H_B));
        if (op == BlkDrvOps.INFO)
            return 0;
        AHCI.Begin();                            // everything below: within DiskTimes.RequestMs
        if (op == BlkDrvOps.READ || op == BlkDrvOps.WRITE)
        {
            if (a < 0 || n > AHCI.GetSectorCount() || a > AHCI.GetSectorCount() - n)
                return Capability.Fail(Capability.EINVAL);
            if (op == BlkDrvOps.READ)
            {
                if (AHCI.ReadSectors(a, n, RPCServer.Data()) != 0)
                    return Capability.Fail(Capability.EIO);
                RPCServer.Wrote(RPCServer.Data(), n * BlkDrvOps.SECTOR);
                return 0;
            }
            if (AHCI.WriteSectors(a, n, RPCServer.Data()) != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == BlkDrvOps.READV || op == BlkDrvOps.WRITEV)
        {
            int k = RPCServer.Arg(RPC.H_B);
            long list = RPCServer.Path0();
            int total = BlkVec.Check(list, k, AHCI.GetSectorCount());
            if (total < 0)
                return Capability.Fail(Capability.EINVAL);
            if (AHCI.Vector(op == BlkDrvOps.WRITEV ? 1 : 0, k, list, RPCServer.Data()) != 0)
                return Capability.Fail(Capability.EIO);
            if (op == BlkDrvOps.READV)
                RPCServer.Wrote(RPCServer.Data(), total * BlkDrvOps.SECTOR);
            return 0;
        }
        if (op == BlkDrvOps.FLUSH)
        {
            if (AHCI.Flush() != 0)
                return Capability.Fail(Capability.EIO);
            return 0;
        }
        if (op == DrvOps.RECOVERY_TEST)
        {
            if (workBuf == 0)
                workBuf = FsMem.AllocFrame();
            if (workBuf == 0)
                return 100;
            return AHCI.RecoveryTest(workBuf);
        }
        if (op == DrvOps.CRASH)
        {
            RPCServer.Fault = 1;                 // the next call is a write to address 16: the kernel kills us
            return 0;
        }
        if (op == DrvOps.HANG)
            return AHCI.SetHang((int)a);
        if (op == DrvOps.BAD_READ)
            return AHCI.BadRead((int)a);
        if (op == DrvOps.OFFLINE)
            return AHCI.SetOffline((int)a);
        if (op == DrvOps.NCQ)
            return AHCI.SetNcq((int)a);
        if (op == DrvOps.STATS)
            return AHCI.Stats((int)a);
        if (op == DrvOps.POLL)
            return AHCI.SetPolled((int)a);
        if (op == DrvOps.LOSE_IRQ)
            return AHCI.LoseIrq((int)a);
        if (op == DrvOps.BAD_VEC)
        {
            if (workBuf == 0)
                workBuf = FsMem.AllocFrame();
            if (workBuf == 0)
                return 100;
            return AHCI.BadVector(workBuf);
        }
        return Capability.Fail(Capability.EINVAL);
    }
}
