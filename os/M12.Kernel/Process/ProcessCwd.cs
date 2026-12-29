namespace M12.Kernel;

/// <summary>
/// The working directory of every process (threads share their leader's,
/// as with CLONE_FS). A relative path a process passes to a file-system
/// syscall is joined with it where the kernel copies the path for the VFS
/// server (FsCopyPath), and every absolute path is normalized there: "."
/// and ".." are resolved and "//" collapsed (M12 has no symbolic links, so
/// the lexical result is the real one). Paths relative to a directory fd
/// (openat, fstatat, SYS_PATHAT with a real fd) are joined by the server.
/// chdir (SYS_CHDIR) is forwarded like any path call - the server checks the
/// path is a directory - and commits the normalized path on success
/// (FsReply). fork, spawn and exec inherit the directory; a native program
/// starts at "/", so its root-relative paths ("BIN/X.ELF") mean what they
/// always meant.
/// </summary>
public static partial class Process
{
    public const int CWD_MAX = 1024;            // bytes, the NUL included


    private static void CwdInit()
    {
        int p = 0;
        while (p < SlotCap)
        {
            CwdReset(p);
            p = p + 1;
        }
    }

    private static void CwdReset(int pid)
    {
        Table[pid].CwdBuf[0] = 47;
        Table[pid].CwdLen = 1;
    }

    /// <summary>child starts in parent's working directory (fork, spawn).</summary>
    private static void CwdInherit(int parent, int child)
    {
        if (parent < 0 || parent >= SlotCap || child < 0 || child >= SlotCap)
            return;
        int from = MmOf(parent);
        int n = Table[from].CwdLen;
        int i = 0;
        while (i < n)
        {
            Table[child].CwdBuf[i] = Table[from].CwdBuf[i];
            i = i + 1;
        }
        Table[child].CwdLen = n;
    }

    // a successful chdir: the normalized path in kernel memory at f
    private static void CwdSet(int pid, long f)
    {
        int owner = MmOf(pid);
        int n = 0;
        while (n < CWD_MAX - 1)
        {
            int b = Memory.ReadU8(f + n);
            if (b == 0)
                break;
            Table[owner].CwdBuf[n] = (byte)b;
            n = n + 1;
        }
        if (n > 1 && Table[owner].CwdBuf[n - 1] == 47)
            n = n - 1;                          // "/a/b/" is "/a/b"
        if (n == 0)
        {
            CwdReset(owner);
            return;
        }
        Table[owner].CwdLen = n;
    }

    /// <summary>LAL getcwd: the path + NUL into buf; its length with the
    /// NUL, or ERANGE (size too small) / EFAULT, as -errno.</summary>
    public static int GetCwd(int pid, long buf, long size)
    {
        int owner = MmOf(pid);
        int n = Table[owner].CwdLen;
        if (size < n + 1)
            return -Capability.ERANGE;
        int i = 0;
        while (i < n)
        {
            if (UserCopy.WriteU8ToUser(buf + i, Table[owner].CwdBuf[i]) != UserCopy.OK)
                return -Capability.EFAULT;
            i = i + 1;
        }
        if (UserCopy.WriteU8ToUser(buf + n, 0) != UserCopy.OK)
            return -Capability.EFAULT;
        return n + 1;
    }

    // byte i of "cwd/" followed by the path at src (join), or of src alone
    private static int CwdPathByte(int owner, int join, int src, int i)
    {
        if (join != 0)
        {
            int n = Table[owner].CwdLen;
            if (i < n)
                return Table[owner].CwdBuf[i];
            if (i == n)
                return 47;
            return Memory.ReadU8((long)src + (i - n - 1));
        }
        return Memory.ReadU8((long)src + i);
    }

    /// <summary>The path at kernel address src - joined with pid's working
    /// directory when join != 0 - normalized into f: "/" + components, "."
    /// dropped, ".." removing the previous component (never above "/"),
    /// repeated "/" collapsed, a trailing "/" kept. 0, or -1 when the result
    /// does not fit in max bytes.</summary>
    private static int CwdNormalize(int pid, long f, int src, int join, int max)
    {
        int owner = MmOf(pid);
        int srcLen = 0;
        while (Memory.ReadU8((long)src + srcLen) != 0)
        {
            srcLen = srcLen + 1;
            if (srcLen >= max)
                return -1;
        }
        int total = srcLen;
        if (join != 0)
            total = Table[owner].CwdLen + 1 + srcLen;
        FsPokeU8(f, 47);
        int len = 1;
        int i = 0;
        while (i < total)
        {
            while (i < total && CwdPathByte(owner, join, src, i) == 47)
                i = i + 1;
            if (i >= total)
                break;
            int s = i;
            while (i < total && CwdPathByte(owner, join, src, i) != 47)
                i = i + 1;
            int n = i - s;
            if (n == 1 && CwdPathByte(owner, join, src, s) == 46)
                continue;
            if (n == 2 && CwdPathByte(owner, join, src, s) == 46 && CwdPathByte(owner, join, src, s + 1) == 46)
            {
                while (len > 1 && Memory.ReadU8(f + len - 1) != 47)
                    len = len - 1;
                if (len > 1)
                    len = len - 1;
                continue;
            }
            if (len + n + 2 > max)
                return -1;
            if (len > 1)
            {
                FsPokeU8(f + len, 47);
                len = len + 1;
            }
            int k = 0;
            while (k < n)
            {
                FsPokeU8(f + len, CwdPathByte(owner, join, src, s + k));
                len = len + 1;
                k = k + 1;
            }
        }
        // the caller's own trailing "/" (never the one joining cwd and path)
        if (srcLen > 0 && Memory.ReadU8((long)src + srcLen - 1) == 47 && len > 1)
        {
            FsPokeU8(f + len, 47);
            len = len + 1;
        }
        FsPokeU8(f + len, 0);
        return 0;
    }

    // Whether path argument i (0..2) of a forwarded syscall is joined with
    // the working directory when relative: not when it is relative to a
    // directory fd - SYS_OPENAT (the kernel uses it only with a real fd),
    // SYS_FSTATAT with one, SYS_PATHAT's path with a real fd byte (255 =
    // AT_FDCWD). An empty path is never joined, except SYS_FSTATAT with
    // AT_FDCWD (AT_EMPTY_PATH: the working directory itself).
    private static int CwdJoins(int number, int i, int a1, int src)
    {
        if (number == M12.Abi.SyscallABI.SYS_OPENAT || Memory.ReadU8((long)src) == 47)
            return 0;
        if (number == M12.Abi.SyscallABI.SYS_FSTATAT)
        {
            if (a1 == -100)
                return 1;
            return 0;
        }
        if (Memory.ReadU8((long)src) == 0)
            return 0;
        if (number == M12.Abi.SyscallABI.SYS_PATHAT)
        {
            int fdByte = (a1 >> 8) & 255;
            if (i == 2)
                fdByte = (a1 >> 16) & 255;
            if (fdByte != 255)
                return 0;
        }
        return 1;
    }
}
