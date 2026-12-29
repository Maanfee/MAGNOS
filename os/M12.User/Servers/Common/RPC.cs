namespace M12.User;

/// <summary>
/// RPC between the file-system stack's servers (SRV/VFS.ELF -> FAT32.ELF /
/// RAMFS.ELF, FAT32.ELF -> BLOCK.ELF, BLOCK.ELF / VFS.ELF -> SRV/AHCI.ELF
/// -> DRV/AHCI.ELF).
///
/// A channel = one 64 KB shm object created by the client and attached in
/// both processes, the service's port, and the client's own reply port.
///   page 0   header: op, seq, args (H_*), result + errno, the server's
///            state words (STATE..: refreshed on every reply), two path
///            strings (PATH0 / PATH1);
///   page 1.. data window (DATA, DATA_MAX bytes): buffers in either
///            direction - the server's "user memory" (FsShim.Local).
/// A call: client fills the header, PortSend(MSG_CALL | seq), arms an
/// alarm (SVC_ALARM) and blocks on its reply port for MSG_REPLY | seq.
/// MSG_ALARM | seq = the server did not answer in time, SVC_MSG_DEAD = it
/// died: both are a failed call (EIO) and SVC_RESTART of that instance;
/// the next call reconnects to the fresh one. Stale replies, alarms and
/// death notices (another seq / instance) are ignored. One call at a time
/// per channel; every server is single-threaded.
/// Neither notice can be lost: the kernel keeps them in reserved per-port
/// slots when the reply port's queue is full (IPC.PortNote), so a waiting
/// call always ends - with the reply, the death or the timeout. Each call
/// also checks the registry's generation first (SVC.Gen) and reconnects
/// if the instance changed; a lost notice is never the only way to learn
/// of a death.
/// </summary>
public static class RPC
{
    public const int SHM_BYTES = 65536;
    public const int DATA = 4096;
    public const int DATA_MAX = SHM_BYTES - DATA;
    public const int STATE = 256;      // 64 state words
    public const int SNAP = 512;       // RAMFS table snapshot
    public const int PATH0 = 1024;
    public const int PATH1 = 2560;
    public const int PATH_MAX = 1536;

    public const int H_OP = 0;
    public const int H_SEQ = 4;
    public const int H_A = 8;
    public const int H_B = 12;
    public const int H_C = 16;
    public const int H_D = 20;
    public const int H_RES = 32;
    public const int H_ERR = 36;
    public const int H_OUT = 40;       // bytes of the data window the server wrote
    public const int H_SHM = 44;       // the channel's shm handle (HELLO)

    public const int MSG_HELLO = 0x48000000;    // | reply port
    public const int MSG_WELCOME = 0x57000000;
    public const int MSG_CALL = 0x43000000;     // | seq
    public const int MSG_REPLY = 0x52000000;    // | seq

    public static int Tag(int m) { return (m >> 24) & 255; }

    // (nint: a channel's shm is in the high window)
    public static void W(nint addr, int v) { FsMem.WriteU32(addr, v); }
    public static int R(nint addr) { return FsMem.ReadU32(addr); }

    /// <summary>Copy a local C string (at most PATH_MAX-1 bytes) to dst.</summary>
    public static void PutPath(nint dst, nint src)
    {
        int i = 0;
        if (src != 0)
        {
            while (i < PATH_MAX - 1)
            {
                int c = UserCopy.PathByte(src + i);
                FsMem.WriteU8(dst + i, c);
                if (c == 0)
                    return;
                i = i + 1;
            }
        }
        FsMem.WriteU8(dst + i, 0);
    }
}

/// <summary>SYS_SERVICE (kernel: Process/ProcessSvc.cs).</summary>
public static class SVC
{
    private static int Call(int op, int a, int b)
    {
        return Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SERVICE, op, a, b);
    }
    public static int Register(int port)
    {
        return Call(M12.Abi.SyscallABI.SVC_REGISTER, port, 0);
    }

    public static int Lookup(int id)
    {
        return Call(M12.Abi.SyscallABI.SVC_LOOKUP, id, 0);
    }

    public static int Pid(int id)
    {
        return Call(M12.Abi.SyscallABI.SVC_PID, id, 0);
    }

    public static int Gen(int id)
    {
        return Call(M12.Abi.SyscallABI.SVC_GEN, id, 0);
    }

    public static int Watch(int id, int port)
    {
        return Call(M12.Abi.SyscallABI.SVC_WATCH, id, port);
    }

    public static int Alarm(int port, int ms, int token)
    {
        return Call(M12.Abi.SyscallABI.SVC_ALARM, port, (token << 16) | (ms & 0xFFFF));
    }

    public static int Restart(int id, int gen)
    {
        return Call(M12.Abi.SyscallABI.SVC_RESTART, id, gen);
    }

    /// <summary>Running time (ms), compared by difference: Sys.Uptime() without
    /// the time the whole machine stood still (a paused VM, a host that slept) -
    /// what time limits between the servers are in (DiskTimes, the alarms).</summary>
    public static int RunTime()
    {
        return Call(M12.Abi.SyscallABI.SVC_RUNTIME, 0, 0);
    }

    /// <summary>The clock in microseconds (low 32 bits: a difference of two
    /// readings is right for intervals under 35 min) - for measuring, never a
    /// time limit (RunTime is that).</summary>
    public static int RunTimeUs()
    {
        return Call(M12.Abi.SyscallABI.SVC_RUNTIME, 1, 0);
    }

    public static int SetKind(int kind)
    {
        return Call(M12.Abi.SyscallABI.SVC_SETKIND, kind, 0);
    }

    public static int Find(int kind, int n)
    {
        return Call(M12.Abi.SyscallABI.SVC_FIND, kind, n);
    }
}

