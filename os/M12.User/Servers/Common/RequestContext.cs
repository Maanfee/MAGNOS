namespace M12.User;

/// <summary>
/// The request this server process is serving right now - who the shims
/// (Shims.cs: Process, Capability, UserCopy, ...) act for when FS code
/// asks for "the current process", its credentials, errno and memory.
///
/// VFS.ELF fills it per kernel-forwarded request (VfsServer.Serve); an RPC
/// server (FAT32.ELF, RAMFS.ELF, BLOCK.ELF) leaves Cur at -1 and the shims
/// take its caller from RPCServer instead (FsShim.Local). Kept here, below
/// both the shims and every server, so the layers point one way only:
/// FS / Drivers -> Protocol -> Common <- Servers (docs/EN/UserLayout.md).
/// The one thing only the server itself can do - send a deferred request's
/// reply - is the Reply hook VfsServer installs.
/// </summary>
public static class RequestContext
{
    public static int Cur;          // the client being served (-1: none)
    public static int CurUid;
    public static int CurEuid;
    public static int CurCaps;
    public static int Deferred;     // the current request waits - no reply now
    public static int ReplyAux;     // VOP_REPLY d: SYS_PREAD - the file's identity (PageCache, kernel)

    // VFS.ELF's per-pid bookkeeping of requests in service
    public static int[] Seq;        // [pid] seq of its request in service here
    public static int[] Result;     // [pid] result set by SetSyscallReturn
    public static int[] ErrSet;     // [pid] errno set while serving it
    public static int[] ErrVal;
    public static int[] Alive;      // [pid] fds may exist (until VK_EXIT)
    public static nint Record;      // the request record (VR_SIZE bytes)
    public static nint Strings;     // client strings (VOP_STRIN), 4KB

    /// <summary>Sends pid's reply (VfsServer.Reply) - set by the server.</summary>
    public static System.Action<int, int> Reply;

    public static void Init(nint record, nint strings)
    {
        Cur = -1;
        Seq = new int[Process.SLOT_LIMIT];
        Result = new int[Process.SLOT_LIMIT];
        ErrSet = new int[Process.SLOT_LIMIT];
        ErrVal = new int[Process.SLOT_LIMIT];
        Alive = new int[Process.SLOT_LIMIT];
        Record = record;
        Strings = strings;
    }

    public static int SeqOf(int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return 0;
        return Seq[pid];
    }

    public static int StateOf(int pid)
    {
        if (pid >= 0 && pid < Process.SLOT_LIMIT && Alive[pid] != 0)
            return Process.STATE_READY;
        return Process.STATE_EMPTY;
    }

    public static nint StrBuf() { return Strings; }

    public static void SetErrno(int pid, int code)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return;
        ErrSet[pid] = 1;
        ErrVal[pid] = code;
    }

    public static void SetResult(int pid, int value)
    {
        if (pid >= 0 && pid < Process.SLOT_LIMIT)
            Result[pid] = value;
    }

    /// <summary>A deferred request of pid completed (Process.Wake).</summary>
    public static void Answer(int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return;
        Reply(pid, Result[pid]);
    }

    /// <summary>1 iff ptr points into the record's path strings.</summary>
    public static int IsRecordPath(nint ptr)
    {
        if (ptr >= Record + M12.Abi.SyscallABI.VR_PATH0 && ptr < Record + M12.Abi.SyscallABI.VR_SIZE)
            return 1;
        return 0;
    }
}
