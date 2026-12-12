namespace M12.Kernel;

/// <summary>
/// argv + envp of every process: one packed block per pid - the strings,
/// each NUL-terminated, argv first, then envp (Table[pid].Argc / Envc
/// strings) - in physical frames, ArgPages per process, allocated with its control
/// block (NewBlock - so installing a block can never fail, and the frame
/// count never drifts with process creation). Limits as on Linux in spirit: ARG_MAX bytes of
/// strings and MAX_ARGS strings in all; nothing is ever truncated - a
/// larger argv/envp is E2BIG.
///
/// execv/execve stage the new block from the caller's memory first
/// (StageArgv, into the staging frames) and install it only when the exec
/// has succeeded (CommitArgv), so a bad pointer, an over-long argv or a
/// failing load leave the caller untouched, its own argv included. Single
/// core, interrupts off in the kernel: nothing runs between a stage and its
/// commit. Native programs read their argv with SYS_GETARG (GetArg); every
/// new image also gets the block on its initial stack (SetInitialStack).
/// </summary>
public static partial class Process
{
    public const int ARG_MAX = 131072;              // bytes of argv + envp strings, NULs included
    public const int ArgPages = ARG_MAX / 4096;
    public const int MAX_ARGS = 4096;               // argv + envp strings

    private static long[] stagedFrame;              // ArgPages
    private static int stagedBytes;
    private static int StagedArgc;
    private static int StagedEnvc;

    // the staging block (a process's own block comes with its control block: NewBlock)
    private static void ArgInit()
    {
        stagedFrame = new long[ArgPages];
        if (ArgFramesAlloc(stagedFrame) == 0)
        {
            Terminal.WriteLine("FATAL: no memory for the argument blocks");
            X64.Cli();
            while (true) { X64.Hlt(); }
        }
    }

    // gives back the frames ArgFramesAlloc filled
    private static void ArgFramesFree(long[] frames)
    {
        int i = 0;
        while (i < frames.Length)
        {
            if (frames[i] != 0)
                Memory.FreeFrame(frames[i]);
            frames[i] = 0;
            i = i + 1;
        }
    }

    // fills frames with zeroed pages: 1, or 0 with none kept (no memory)
    private static int ArgFramesAlloc(long[] frames)
    {
        int i = 0;
        while (i < frames.Length)
        {
            long f = Memory.AllocFrame();
            if (f == 0)
            {
                while (i > 0)
                {
                    i = i - 1;
                    Memory.FreeFrame(frames[i]);
                    frames[i] = 0;
                }
                return 0;
            }
            Memory.ZeroPage(f);
            frames[i] = f;
            i = i + 1;
        }
        return 1;
    }

    // byte off of pid's block (pid -1: the staging block)
    private static long ArgAddr(int pid, int off)
    {
        long f;
        if (pid < 0)
            f = stagedFrame[off >> 12];
        else
            f = Table[pid].ArgFrame[off >> 12];
        return f + (off & 4095);
    }

    private static int ArgByte(int pid, int off)
    {
        return Memory.ReadU8(ArgAddr(pid, off));
    }

    // one byte into the staging block
    private static void StagePutByte(int off, int b)
    {
        long a = ArgAddr(-1, off);
        long w = a & -4L;
        int sh = (int)(a & 3) * 8;
        Memory.WriteU32(w, (Memory.ReadU32(w) & ~(255 << sh)) | ((b & 255) << sh));
    }

    // Copy the first n bytes of block `from` to block `to` (-1 = staging).
    private static void ArgCopy(int from, int to, int n)
    {
        int off = 0;
        while (off < n)
        {
            int k = 4096;
            if (k > n - off)
                k = n - off;
            Memory.Copy(ArgAddr(to, off), ArgAddr(from, off), k);
            off = off + k;
        }
    }

    // argv layout (native ABI): a NULL-terminated array of 32-bit user
    // pointers. A fault reads as -1, which is never a valid user pointer.
    // The envp of the native exec in progress (Syscall.Exec sets it for
    // the whole call, both stagings): 0 = none, the default environment.
    // Keyed by the caller (pid + 1), like argvWide: a successful execve
    // does not come back to clear it.
    private static int nativeEnvp;
    private static int nativeEnvpOwner;

    public static void SetNativeEnvp(int envp)
    {
        nativeEnvp = envp;
        nativeEnvpOwner = GetCurrentId() + 1;
    }

    private static int NativeEnvp()
    {
        if (nativeEnvpOwner != GetCurrentId() + 1)
            return 0;
        return nativeEnvp;
    }

    private static int ReadUserInt(int addr)
    {
        long v = UserCopy.ReadU32FromUserOrFault(addr);
        if (v < 0)
            return -1;
        return (int)v;
    }

    /// <summary>0, or the errno: EFAULT (unreadable argv slot or string),
    /// E2BIG (more than MAX_ARGS strings or ARG_MAX bytes).</summary>
    private static int StageArgv(int pathPtr, int argvPtr)
    {
        stagedBytes = 0;
        StagedArgc = 0;
        StagedEnvc = 0;
        int wide = TakeArgvWide(GetCurrentId());
        int envp = TakenEnvp();
        int e = StageKernelPath(pathPtr);
        if (e != 0)
            return e;
        StagedArgc = 1;
        if (argvPtr == 0)
            return StageEnvp(wide, envp);
        int i = 0;
        while (true)
        {
            int sp;
            if (wide != 0)
            {
                // LAL execve: 8-byte pointers (above 2 GB: not a user pointer here)
                if (UserCopy.CanRead(argvPtr + i * 8, 8) == 0)
                    return Capability.EFAULT;
                long w = UserCopy.ReadU64FromUser(argvPtr + i * 8);
                sp = -1;
                if (w >= 0 && w <= 0x7FFFFFFF)
                    sp = (int)w;
            }
            else
                sp = ReadUserInt(argvPtr + i * 4);
            if (sp == -1)
                return Capability.EFAULT;
            if (sp == 0)
                return StageEnvp(wide, envp);
            if (wide != 0 && i == 0)
            {
                // Linux execve: argv[0] is the caller's, not the path - it
                // replaces the path staged first
                stagedBytes = 0;
                e = StageUserString(sp);
                if (e != 0)
                    return e;
                i = 1;
                continue;
            }
            if (StagedArgc >= MAX_ARGS)
                return Capability.E2BIG;
            e = StageUserString(sp);
            if (e != 0)
                return e;
            StagedArgc = StagedArgc + 1;
            i = i + 1;
        }
    }

    // LAL execve: envp (8-byte pointers, NULL-terminated) after argv - both
    // share MAX_ARGS and ARG_MAX (E2BIG past them), like Linux's one ARG_MAX.
    private static int StageEnvp(int wide, int envp)
    {
        int nenv = NativeEnvp();
        if (wide == 0 && nenv == 0)
            return StageDefaultEnv();
        if (wide == 0)
        {
            // a native exec / execv / execve with an environment (the M12
            // shell's exported variables): 4-byte pointers, NULL-terminated
            int k = 0;
            while (true)
            {
                int sp = ReadUserInt(nenv + k * 4);
                if (sp == -1)
                    return Capability.EFAULT;
                if (sp == 0)
                    return 0;
                if (StagedArgc + StagedEnvc >= MAX_ARGS)
                    return Capability.E2BIG;
                int e = StageUserString(sp);
                if (e != 0)
                    return e;
                StagedEnvc = StagedEnvc + 1;
                k = k + 1;
            }
        }
        if (envp == 0)
            return 0;
        int i = 0;
        while (true)
        {
            if (UserCopy.CanRead(envp + i * 8, 8) == 0)
                return Capability.EFAULT;
            long w = UserCopy.ReadU64FromUser(envp + i * 8);
            if (w == 0)
                return 0;
            if (w < 0 || w > 0x7FFFFFFF)
                return Capability.EFAULT;
            if (StagedArgc + StagedEnvc >= MAX_ARGS)
                return Capability.E2BIG;
            int e = StageUserString((int)w);
            if (e != 0)
                return e;
            StagedEnvc = StagedEnvc + 1;
            i = i + 1;
        }
    }

    // A native spawn / exec (the M12 shell, Sys.Spawn) has no environment
    // of its own: the program gets the system's default one - PATH (gcc
    // finds as and ld through it), HOME, and TMPDIR, the FAT temporary
    // directory (/TMP is the small RamFS; GCC and mkstemp users need room,
    // directories and rename - build.sh makes /VAR/TMP).
    // A LAL execve passes exactly the envp it was given (none = empty).
    private static int StageDefaultEnv()
    {
        StageDefaultVar("PATH=/usr/bin:/bin");
        StageDefaultVar("HOME=/HOME");
        StageDefaultVar("TMPDIR=/VAR/TMP");
        return 0;
    }

    private static unsafe void StageDefaultVar(string s)
    {
        int n = 0;
        // a kernel string literal is NUL-terminated bytes (Terminal.PutString)
        fixed (char* p = s)
        {
            byte* b = (byte*)p;
            while (b[n] != 0)
                n = n + 1;
            if (stagedBytes + n + 1 > ARG_MAX || StagedArgc + StagedEnvc >= MAX_ARGS)
                return;                         // no room: no default, not an error
            int i = 0;
            while (i <= n)
            {
                StagePutByte(stagedBytes + i, b[i]);
                i = i + 1;
            }
        }
        stagedBytes = stagedBytes + n + 1;
        StagedEnvc = StagedEnvc + 1;
    }

    // argv[0] = the path: the dispatcher's kernel copy (exact buffer, see
    // UserAccess.IsKernelPathArg), read as kernel memory.
    private static int StageKernelPath(int pathPtr)
    {
        if (UserAccess.IsKernelPathArg(pathPtr) == 0)
            return Capability.EFAULT;
        int n = 0;
        int b = Memory.ReadU8((long)pathPtr);
        while (true)
        {
            if (stagedBytes + n >= ARG_MAX)
                return Capability.E2BIG;
            StagePutByte(stagedBytes + n, b);
            if (b == 0)
                break;
            n = n + 1;
            b = Memory.ReadU8((long)pathPtr + n);
        }
        stagedBytes = stagedBytes + n + 1;
        return 0;
    }

    // One user string, NUL included, onto the end of the staging block:
    // EFAULT for a bad pointer, E2BIG when it does not fit in ARG_MAX.
    private static int StageUserString(int strPtr)
    {
        if (strPtr == 0)
            return Capability.EFAULT;
        int len = UserCopy.StrLenUserMax(strPtr, ARG_MAX - stagedBytes);
        if (len == UserCopy.TOOLONG)
            return Capability.E2BIG;
        if (len < 0)
            return Capability.EFAULT;
        int n = len + 1;
        int done = 0;
        while (done < n)
        {
            int at = stagedBytes + done;
            int k = 4096 - (at & 4095);
            if (k > n - done)
                k = n - done;
            if (UserCopy.CopyFromUser(ArgAddr(-1, at), strPtr + done, k) != UserCopy.OK)
                return Capability.EFAULT;
            done = done + k;
        }
        stagedBytes = stagedBytes + n;
        return 0;
    }

    private static int KStrLen(long p)
    {
        int n = 0;
        while (Memory.ReadU8(p + n) != 0)
            n = n + 1;
        return n;
    }

    // n bytes of kernel memory at p + a NUL into the staging block at `at`
    private static int StageKBytes(int at, long p, int n)
    {
        int i = 0;
        while (i < n)
        {
            StagePutByte(at + i, Memory.ReadU8(p + i));
            i = i + 1;
        }
        StagePutByte(at + n, 0);
        return at + n + 1;
    }

    /// <summary>A #! script (FsTakenScript: "interp\0arg\0"): the staged argv
    /// [argv0, argv1..] becomes [interp, arg (if any), path, argv1..] - the
    /// interpreter runs the script with its arguments (Linux binfmt_script);
    /// envp is kept. pathPtr is the dispatcher's kernel copy of the path.
    /// 0, or E2BIG when the longer block does not fit.</summary>
    private static int StageScript(int pathPtr, long script)
    {
        int ilen = KStrLen(script);
        int alen = KStrLen(script + ilen + 1);
        int plen = KStrLen((long)pathPtr);
        int old0 = 0;
        while (ArgByte(-1, old0) != 0)
            old0 = old0 + 1;
        old0 = old0 + 1;                                  // argv[0] with its NUL
        int head = ilen + 1 + plen + 1;
        int add = 2;
        if (alen > 0)
        {
            head = head + alen + 1;
            add = 3;
        }
        int delta = head - old0;
        if (stagedBytes + delta > ARG_MAX || StagedArgc - 1 + add + StagedEnvc > MAX_ARGS)
            return Capability.E2BIG;
        // the rest (argv[1..], envp) moves by delta
        int tail = stagedBytes - old0;
        if (delta > 0)
        {
            int i = tail - 1;
            while (i >= 0)
            {
                StagePutByte(head + i, ArgByte(-1, old0 + i));
                i = i - 1;
            }
        }
        else if (delta < 0)
        {
            int j = 0;
            while (j < tail)
            {
                StagePutByte(head + j, ArgByte(-1, old0 + j));
                j = j + 1;
            }
        }
        int at = StageKBytes(0, script, ilen);
        if (alen > 0)
            at = StageKBytes(at, script + ilen + 1, alen);
        StageKBytes(at, (long)pathPtr, plen);
        stagedBytes = stagedBytes + delta;
        StagedArgc = StagedArgc - 1 + add;
        return 0;
    }

    /// <summary>The staged block becomes pid's argv + envp (cannot fail).</summary>
    private static void CommitArgv(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        ArgCopy(-1, pid, stagedBytes);
        Table[pid].ArgBytes = stagedBytes;
        Table[pid].Argc = StagedArgc;
        Table[pid].Envc = StagedEnvc;
    }

    /// <summary>fork / vfork / a new thread: the child's argv (and working
    /// directory) is the parent's (POSIX - argv is part of the copied process image; here it
    /// lives kernel-side, so the address-space clone does not carry it).</summary>
    private static void CopyArgvForFork(int fromPid, int toPid)
    {
        ArgCopy(fromPid, toPid, Table[fromPid].ArgBytes);
        Table[toPid].ArgBytes = Table[fromPid].ArgBytes;
        Table[toPid].Argc = Table[fromPid].Argc;
        Table[toPid].Envc = Table[fromPid].Envc;
        CwdInherit(fromPid, toPid);
    }

    /// <summary>1 iff b's argv + envp is a's (fork verification).</summary>
    private static int SameArgv(int a, int b)
    {
        if (Table[a].Argc != Table[b].Argc || Table[a].Envc != Table[b].Envc || Table[a].ArgBytes != Table[b].ArgBytes)
            return 0;
        int i = 0;
        while (i < Table[a].ArgBytes)
        {
            if (ArgByte(a, i) != ArgByte(b, i))
                return 0;
            i = i + 1;
        }
        return 1;
    }

    // a reaped or fresh pid slot holds no arguments
    private static void ArgClear(int pid)
    {
        Table[pid].ArgBytes = 0;
        Table[pid].Argc = 0;
        Table[pid].Envc = 0;
    }

    // Offset of string `index` in pid's block (index <= Argc + Envc).
    private static int ArgOffset(int pid, int index)
    {
        int off = 0;
        int s = 0;
        while (s < index && off < Table[pid].ArgBytes)
        {
            if (ArgByte(pid, off) == 0)
                s = s + 1;
            off = off + 1;
        }
        return off;
    }

    public static int GetArgc()
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return 0;
        return Table[pid].Argc;
    }

    public static int GetArg(int index, int userBuf, int maxLen)
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        if (index < 0 || index >= Table[pid].Argc)
            return Capability.Fail(Capability.EINVAL);
        if (maxLen < 2)
            return Capability.Fail(Capability.EINVAL);
        if (UserAccess.IsValidUserBufferForWrite(userBuf, maxLen) == 0)
            return Capability.Fail(Capability.EFAULT);

        int off = ArgOffset(pid, index);
        int copy = 0;
        // [userBuf, userBuf+maxLen) validated (ForWrite) above; copy+1 <= maxLen.
        while (copy < maxLen - 1 && off + copy < Table[pid].ArgBytes)
        {
            int b = ArgByte(pid, off + copy);
            if (b == 0)
                break;
            UserCopy.WriteU8ToUser(userBuf + copy, b);
            copy = copy + 1;
        }
        UserCopy.WriteU8ToUser(userBuf + copy, 0);
        return copy;
    }
}
