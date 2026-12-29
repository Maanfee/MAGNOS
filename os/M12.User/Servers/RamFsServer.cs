namespace M12.User;

/// <summary>
/// SRV/RAMFS.ELF: the in-memory fallback file system (FS/RamFS.cs) as a
/// server. Client: VFS.ELF. After every call it publishes its whole table
/// (MAX_FILES records + names - it is tiny) at Rpc.SNAP, so VFS answers
/// "is slot i used / how long / what is its name" without a call:
///   SNAP + i*12: used, len, link target;  SNAP + 128 + i*MAX_NAME: name.
/// </summary>
public static class RamFsServer
{
    public static void Main()
    {
        FsShim.InitLocal();
        RamFS.Initialize();
        RamFS backend = new RamFS();
        RPCServer.Start(M12.Abi.SyscallABI.SVC_VFS, 0);
        Console.WriteLine("ramfs: server up");
        while (true)
        {
            int op = RPCServer.Next();
            int r = Serve(op, backend);
            Snapshot();
            RPCServer.Reply(r);
        }
    }

    private static int Serve(int op, RamFS backend)
    {
        int a = RPCServer.Arg(RPC.H_A);
        int b = RPCServer.Arg(RPC.H_B);
        int c = RPCServer.Arg(RPC.H_C);
        nint p0 = RPCServer.Path0();
        if (op == RamOps.NOP)
            return 0;
        if (op == RamOps.FIND)
            return RamFS.FindByPath(p0);
        if (op == RamOps.LINK)
            return RamFS.LinkFrom(a, p0);
        if (op == RamOps.UNLINK)
            return RamFS.UnlinkName(p0, a);
        if (op == RamOps.CREATE)
            return RamFS.CreateFileFromUser(p0);
        if (op == RamOps.TRUNCATE)
            return RamFS.Truncate(a);
        if (op == RamOps.SET_LEN)
            return RamFS.SetLen(a, b);
        if (op == RamOps.RELEASE)
            return RamFS.Release(a);
        if (op == RamOps.FAULT)
        {
            RPCServer.Fault = a;
            return 0;
        }
        if (c > RamFS.MAX_SIZE)
            c = RamFS.MAX_SIZE;
        if (op == RamOps.READ_AT)
            return backend.ReadAt(a, 0, b, RPCServer.Data(), c);
        if (op == RamOps.WRITE_AT)
            return backend.WriteAt(a, 0, b, RPCServer.Data(), c);
        return Capability.Fail(Capability.EINVAL);
    }

    private static void Snapshot()
    {
        nint s = RPCServer.Base + RPC.SNAP;
        int i = 0;
        while (i < RamFS.MAX_FILES)
        {
            RPC.W(s + i * 12, RamFS.FileTable[i].fileUsed);
            RPC.W(s + i * 12 + 4, RamFS.FileTable[i].fileLen);
            RPC.W(s + i * 12 + 8, RamFS.FileTable[i].linkTarget);
            int n = 0;
            while (n < RamFS.MAX_NAME)
            {
                FsMem.WriteU8(s + 128 + i * RamFS.MAX_NAME + n, RamFS.ReadNameByte(i, n));
                n = n + 1;
            }
            i = i + 1;
        }
    }
}
