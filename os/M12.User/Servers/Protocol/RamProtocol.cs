namespace M12.User;

// RAMFS.ELF: ops, table layout + VFS.ELF's client
// Protocol layer (docs/EN/UserLayout.md): the wire contract of one server -
// its RPC ops - and the client proxy everything else calls it through.
// Depends only on Servers/Common (RPC, the shims); never on a server.

/// <summary>RAMFS.ELF's RPC ops.</summary>
public static class RamOps
{
    // the table RAMFS.ELF publishes at Rpc.SNAP after every call is part of
    // the wire format: its sizes live here (RamFS.cs uses them)
    public const int MAX_FILES = 8;
    public const int MAX_NAME = 16;
    public const int MAX_SIZE = 256;
    public const int NOP = 1;
    public const int FIND = 2;        // path0
    public const int LINK = 3;        // A src ino, path0 = new name
    public const int UNLINK = 4;      // path0, A 1 = the file is open: 1 = its last name is gone, its slot kept until RELEASE
    public const int CREATE = 5;      // path0
    public const int READ_AT = 6;     // A ino, B pos, C len -> data
    public const int WRITE_AT = 7;    // data -> A ino, B pos, C len
    public const int TRUNCATE = 8;    // A ino: its data to length 0 (open with O_TRUNC)
    public const int SET_LEN = 9;     // A ino, B length: grown with zeros or cut (truncate)
    public const int RELEASE = 10;    // A ino: the last fd of a file whose last name was UNLINKed (result 1) is closed
    public const int FAULT = 11;      // A 1: crash at the next call (`test vfscontract`)
}

/// <summary>VFS.ELF's view of RAMFS.ELF (same names as RamFS's static API).</summary>
public static class RamClient
{
    public const int MAX_FILES = RamOps.MAX_FILES;
    public const int MAX_NAME = RamOps.MAX_NAME;
    public const int MAX_SIZE = RamOps.MAX_SIZE;
    private static RPCClient ch;
    private static int instance;      // ch.Connects of the instance whose table VFS knows

    /// <summary>RAMFS.ELF was restarted: its files are gone (VFS.Initialize
    /// installs it - the inodes of that backend name nothing any more).</summary>
    public static System.Action OnRestart;

    public static void Initialize()
    {
        ch = new RPCClient(M12.Abi.SyscallABI.SVC_RAMFS, 3000);
        if (ch.Connect() == 0)
        {
            instance = ch.Connects;
            ch.Call(RamOps.NOP);
        }
    }

    // 1 = another instance than the one before (an empty table)
    private static int Restarted()
    {
        if (ch.Connects == instance)
            return 0;
        int first = instance == 0 ? 1 : 0;
        instance = ch.Connects;
        if (first != 0)
            return 0;
        if (OnRestart != null)
            OnRestart();
        return 1;
    }

    // Connected, and to the instance the call's slot numbers are of: 0, else
    // -1 + EIO. byIno: the call names a file by its slot - one of before the
    // restart is no file of the new instance.
    private static int Up(int byIno)
    {
        if (ch == null || (ch.Connected == 0 && ch.Connect() != 0))
            return Capability.Fail(Capability.EIO);
        if (Restarted() != 0 && byIno != 0)
            return Capability.Fail(Capability.EIO);
        return 0;
    }

    private static int Snap(int off)
    {
        if (ch == null || ch.Base == 0)
            return 0;
        return ch.Get(RPC.SNAP + off);
    }

    public static int FileUsed(int i)
    {
        if (i < 0 || i >= MAX_FILES)
            return 0;
        return Snap(i * 12);
    }

    public static int FileLen(int i)
    {
        if (i < 0 || i >= MAX_FILES)
            return 0;
        return Snap(i * 12 + 4);
    }

    public static int DataIno(int ino)
    {
        if (ino < 0 || ino >= MAX_FILES)
            return ino;
        int t = Snap(ino * 12 + 8);
        if (t >= 0 && t < MAX_FILES)
            return t;
        return ino;
    }

    public static int ReadNameByte(int ino, int index)
    {
        if (ch == null || ch.Base == 0 || ino < 0 || ino >= MAX_FILES || index < 0 || index >= MAX_NAME)
            return 0;
        return FsMem.ReadU8(ch.Base + RPC.SNAP + 128 + ino * MAX_NAME + index);
    }

    private static int Do(int op, nint path, int a, int b, int c)
    {
        int byIno = 0;
        if (op == RamOps.READ_AT || op == RamOps.WRITE_AT || op == RamOps.TRUNCATE || op == RamOps.SET_LEN
            || op == RamOps.LINK || op == RamOps.RELEASE)
            byIno = 1;                                   // A is a slot of the instance it came from
        // (UNLINK goes by its path: its A is the keep flag - a new instance
        // answers it for the name it has, ENOENT when it has none)
        if (Up(byIno) != 0)
            return -1;
        if (byIno != 0 && (a < 0 || a >= MAX_FILES))
            return Capability.Fail(Capability.EIO);      // a file lost with its instance
        if (path != 0)
            RPC.PutPath(ch.Base + RPC.PATH0, path);
        ch.Set(RPC.H_A, a);
        ch.Set(RPC.H_B, b);
        ch.Set(RPC.H_C, c);
        int r = ch.Call(op);
        if (Restarted() != 0)
            return Capability.Fail(Capability.EIO);      // reconnected inside the call
        if (ch.Errno != 0)
            Capability.Fail(ch.Errno);
        return r;
    }

    public static int FindByPath(nint path) { return Do(RamOps.FIND, path, 0, 0, 0); }
    public static int LinkFrom(int srcIno, nint path) { return Do(RamOps.LINK, path, srcIno, 0, 0); }
    /// <summary>keep 1 = VFS has the file open: 1 = its last name is gone and
    /// its slot stays until Release; else 0, or -1.</summary>
    public static int UnlinkName(nint path, int keep) { return Do(RamOps.UNLINK, path, keep, 0, 0); }
    public static int Release(int ino) { return Do(RamOps.RELEASE, 0, ino, 0, 0); }
    /// <summary>`test vfscontract`: RAMFS.ELF crashes at its next call.</summary>
    public static int Fault() { return Do(RamOps.FAULT, 0, 1, 0, 0); }
    public static int CreateFileFromUser(nint path) { return Do(RamOps.CREATE, path, 0, 0, 0); }
    public static int Truncate(int ino) { return Do(RamOps.TRUNCATE, 0, ino, 0, 0); }
    public static int SetLen(int ino, int len) { return Do(RamOps.SET_LEN, 0, ino, len, 0); }
    /// <summary>A round trip only: the snapshot (FileUsed, names) is fresh after it.</summary>
    public static int Refresh() { return Do(RamOps.NOP, 0, 0, 0, 0); }

    public static int ReadAt(int ino, long pos, long userBuf, int len)
    {
        if (len > MAX_SIZE)
            len = MAX_SIZE;
        int r = Do(RamOps.READ_AT, 0, ino, (int)pos, len);
        if (r > 0 && UserCopy.CopyToUser(userBuf, ch.Data(), r) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return r;
    }

    public static int WriteAt(int ino, long pos, long userBuf, int len)
    {
        if (Up(1) != 0)
            return -1;
        if (len > MAX_SIZE)
            len = MAX_SIZE;
        if (len > 0 && UserCopy.CopyFromUser(ch.Data(), userBuf, len) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        return Do(RamOps.WRITE_AT, 0, ino, (int)pos, len);
    }
}
