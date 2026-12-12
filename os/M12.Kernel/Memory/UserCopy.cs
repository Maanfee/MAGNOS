namespace M12.Kernel;

/// <summary>
/// The ONE place that dereferences user addresses on behalf of a syscall -
/// copy_from_user / copy_to_user with defined semantics.
///
/// Every other subsystem hands user pointers to these functions instead of
/// calling Memory.ReadU8/ReadU32/WriteU32 on them itself.
///
/// How an access works (no time-of-check-to-time-of-use window):
///   1. Range check only: the whole user range must lie inside ONE of the
///      current process's user windows (UserAccess.IsUserRange - pure
///      arithmetic). Those windows contain no kernel mappings at all, only
///      this process's own pages or holes, so a user pointer can never
///      reach kernel memory, whatever the page tables say right now.
///   2. The access itself runs in x64.asm's user-access routines, covered
///      by an exception table: a page fault there is handled, not fatal.
///      A write to a still copy-on-write page gets its private copy and is
///      retried; anything else (not present, read-only - CR0.WP=1 makes
///      ring 0 fault on those too - unmapped since some earlier check)
///      ends the copy with FAULT.
/// Nothing is ever "validated, then trusted": the mapping is checked by
/// the CPU at the moment of the access. Earlier UserAccess.IsValid* calls
/// in syscalls stay as cheap early checks (clean errno ordering, no side
/// effects before a bad buffer is noticed), but correctness no longer
/// depends on them still being true when the copy runs.
///
/// Semantics:
///   CopyFromUser(kdst, usrc, len) / CopyToUser(udst, ksrc, len):
///     OK (0): all len bytes copied.
///     FAULT (-1): the range is not inside one user window, the arguments
///       are bad, or a user page faulted. The destination may hold a PREFIX
///       of the bytes (for CopyToUser: a prefix of the user buffer was
///       written; for CopyFromUser: the kernel buffer content is
///       unspecified and must not be used). Callers fail the syscall with
///       EFAULT. Nothing outside [dst, dst+len) is ever touched.
///   CopyStringFromUser(kdst, usrc, maxLen): one pass - each user byte is
///     read exactly once (no validate-then-reread double fetch). Returns
///     the length (kdst NUL-terminated), TOOLONG (no NUL in maxLen bytes;
///     kdst = maxLen-1 byte prefix + NUL) or FAULT. The string must end
///     inside the user window it starts in.
///   The typed helpers below are 1/4/8-byte instances of the same copies.
///   len == 0 is OK and touches nothing.
/// They do NOT set errno - the caller decides, normally
/// `return Capability.Fail(Capability.EFAULT);`.
///
/// Address types: kernel buffers are physical/identity-mapped addresses
/// (long); user addresses are int (the user windows are below 1GB).
///
/// Separate, clearly named escape hatches:
///   - PathByte: in-place parsing of a path that is a kernel string (a path
///     argument the dispatcher copied in - the path copy-in in Syscall.Handle -, the VFS
///     path scratch, a boot-time path) or, for callers not yet behind the
///     copy-in, a user string (read fault-safe).
///   (Cross-process copies for the VFS server go through Process.EnterClient:
///   the client becomes the current process, so these same checks apply.)
/// </summary>
public static class UserCopy
{
    public const int OK = 0;
    public const int FAULT = -1;
    /// <summary>CopyStringFromUser: the string (valid) did not fit maxLen.</summary>
    public const int TOOLONG = -2;
    /// <summary>CopyIovecFromUser: an entry has a negative length, a base
    /// outside the user window, or the total length overflows.</summary>
    public const int INVALID = -3;

    // ---- iovec layout (user memory) ----
    // An iovec array is `count` consecutive 8-byte entries:
    //   +0  int32  base  (user pointer; ignored when len == 0)
    //   +4  int32  len   (bytes, >= 0)
    // 32-bit fields because every user pointer in this ABI is 32-bit (the
    // user window ends at 1GB) - the same width as an argv slot.
    public const int IOVEC_ENTRY_SIZE = 8;
    public const int IOVEC_MAX = 64;

    // ---- validation (early checks; see the class comment) ----

    /// <summary>1 iff [userPtr, userPtr+len) is readable user memory of the current process.</summary>
    public static int CanRead(int userPtr, int len)
    {
        return UserAccess.IsValidUserBuffer(userPtr, len);
    }

    /// <summary>1 iff [userPtr, userPtr+len) is writable user memory (resolves COW first).</summary>
    public static int CanWrite(int userPtr, int len)
    {
        return UserAccess.IsValidUserBufferForWrite(userPtr, len);
    }

    /// <summary>1 iff userPtr is a NUL-terminated user string (bounded by UserAccess.MaxStringLen).</summary>
    public static int IsValidString(int userPtr)
    {
        return UserAccess.IsValidUserCString(userPtr);
    }

    // ---- kernel-side helpers (never user addresses) ----

    private static void KernelPokeU8(long addr, int b)
    {
        long al = addr & -4L;
        int sh = (int)(addr & 3) * 8;
        int w = Memory.ReadU32(al);
        w = (w & ~(255 << sh)) | ((b & 255) << sh);
        Memory.WriteU32(al, w);
    }

    // 16 kernel bytes the typed helpers copy through (one frame, allocated
    // on first use). Single core, no preemption in the kernel: never used
    // by two copies at once.
    private static long scratch;

    private static long Scratch()
    {
        if (scratch == 0)
            scratch = Memory.AllocFrame();
        return scratch;
    }

    // ---- bulk copies ----

    /// <summary>copy_from_user: len bytes from user userSrc into kernel
    /// kernelDst. OK or FAULT (see the class comment).</summary>
    public static int CopyFromUser(long kernelDst, int userSrc, int len)
    {
        if (len == 0)
            return OK;
        if (len < 0 || kernelDst <= 0)
            return FAULT;
        if (UserAccess.IsUserRange(userSrc, len) == 0)
            return FAULT;
        UserAccess.BeginUaccess(userSrc, len);
        int cr = X64.UaccessCopy(kernelDst, (long)userSrc, len);
        UserAccess.EndUaccess();
        if (cr != 0)
            return FAULT;
        return OK;
    }

    /// <summary>copy_to_user: len bytes from kernel kernelSrc into user
    /// userDst. OK or FAULT (a prefix may have been written).</summary>
    public static int CopyToUser(int userDst, long kernelSrc, int len)
    {
        if (len == 0)
            return OK;
        if (len < 0 || kernelSrc <= 0)
            return FAULT;
        if (UserAccess.IsUserRange(userDst, len) == 0)
            return FAULT;
        UserAccess.BeginUaccess(userDst, len);
        int cw = X64.UaccessCopy((long)userDst, kernelSrc, len);
        UserAccess.EndUaccess();
        if (cw != 0)
            return FAULT;
        return OK;
    }

    /// <summary>
    /// Copy a NUL-terminated user string into kernelDst (at most maxLen
    /// bytes INCLUDING the NUL). Length, TOOLONG or FAULT - one pass, see
    /// the class comment. A copied-in path argument (kernel memory) is
    /// copied the same way.
    /// </summary>
    public static int CopyStringFromUser(long kernelDst, int userSrc, int maxLen)
    {
        if (maxLen <= 0 || kernelDst <= 0)
            return FAULT;
        int limit = UserStringLimit(userSrc, maxLen);
        if (limit <= 0)
            return FAULT;
        UserAccess.BeginUaccess(userSrc, limit);
        int r = X64.UaccessStrncpy(kernelDst, (long)userSrc, limit);
        UserAccess.EndUaccess();
        if (r == -1)
            return FAULT;
        if (r == -2)
        {
            // Stopped at the window end, not at maxLen: the string runs
            // out of user memory - FAULT, not TOOLONG.
            if (limit < maxLen)
                return FAULT;
            return TOOLONG;
        }
        return r;
    }

    /// <summary>Length of a user C string (excluding NUL), or FAULT - no NUL
    /// within UserAccess.MaxStringLen bytes, or one not inside a user
    /// window, or a fault. A copied-in path argument works too.</summary>
    public static int StrLenUser(int userSrc)
    {
        int limit = UserStringLimit(userSrc, UserAccess.MaxStringLen);
        if (limit <= 0)
            return FAULT;
        UserAccess.BeginUaccess(userSrc, limit);
        int r = X64.UaccessStrnlen((long)userSrc, limit);
        UserAccess.EndUaccess();
        if (r < 0)
            return FAULT;
        return r;
    }

    /// <summary>Length of a user C string (excluding NUL) that must end
    /// within maxLen bytes (NUL included): the length, TOOLONG (no NUL in
    /// maxLen bytes) or FAULT (unreadable, or the string runs out of its
    /// user window first).</summary>
    public static int StrLenUserMax(int userSrc, int maxLen)
    {
        if (maxLen <= 0)
            return TOOLONG;
        int limit = UserStringLimit(userSrc, maxLen);
        if (limit <= 0)
            return FAULT;
        UserAccess.BeginUaccess(userSrc, limit);
        int r = X64.UaccessStrnlen((long)userSrc, limit);
        UserAccess.EndUaccess();
        if (r == -1)
            return FAULT;
        if (r == -2)
        {
            if (limit < maxLen)
                return FAULT;
            return TOOLONG;
        }
        return r;
    }

    // How many bytes from userSrc a string may span: maxLen, cut at the end
    // of the user window it starts in (so the scan can never walk past it
    // into the kernel mappings between windows). 0 = not a user address.
    private static int UserStringLimit(int userSrc, int maxLen)
    {
        int end = UserAccess.UserWindowEnd(userSrc);
        if (end == 0)
            return 0;
        int room = end - userSrc;
        if (room < maxLen)
            return room;
        return maxLen;
    }

    // ---- typed single values (1/4/8-byte copies through Scratch) ----

    /// <summary>One user byte (0..255), or FAULT. A copied-in path argument
    /// (kernel memory) reads directly.</summary>
    public static int ReadU8FromUser(int userPtr)
    {
        long s = Scratch();
        if (s == 0 || CopyFromUser(s, userPtr, 1) != OK)
            return FAULT;
        return Memory.ReadU8(s);
    }

    /// <summary>Write one user byte. OK or FAULT.</summary>
    public static int WriteU8ToUser(int userPtr, int b)
    {
        long s = Scratch();
        if (s == 0)
            return FAULT;
        KernelPokeU8(s, b);
        return CopyToUser(userPtr, s, 1);
    }

    /// <summary>
    /// A user int32 (any alignment), zero-extended: 0..0xFFFFFFFF, or -1 if
    /// the 4 bytes cannot be read - a fault can never pass for a real 0
    /// (the old ReadU32FromUser returned 0 for both). Callers check < 0.
    /// </summary>
    public static long ReadU32FromUserOrFault(int userPtr)
    {
        long s = Scratch();
        if (s == 0 || CopyFromUser(s, userPtr, 4) != OK)
            return -1;
        return (long)(uint)Memory.ReadU32(s);
    }

    /// <summary>A user int32 into the 4 kernel bytes at kernelDst: OK or
    /// FAULT (for a value that must not be confused with a real 0).</summary>
    public static int ReadU32FromUserTo(long kernelDst, int userPtr)
    {
        return CopyFromUser(kernelDst, userPtr, 4);
    }

    /// <summary>Write a user int32 (any alignment). OK or FAULT.</summary>
    public static int WriteU32ToUser(int userPtr, int value)
    {
        long s = Scratch();
        if (s == 0)
            return FAULT;
        Memory.WriteU32(s, value);
        return CopyToUser(userPtr, s, 4);
    }

    /// <summary>A user int64; 0 if unreadable (see ReadU32FromUser).</summary>
    public static long ReadU64FromUser(int userPtr)
    {
        long s = Scratch();
        if (s == 0 || CopyFromUser(s, userPtr, 8) != OK)
            return 0;
        return Memory.ReadU64(s);
    }

    /// <summary>Write a user int64. OK or FAULT.</summary>
    public static int WriteU64ToUser(int userPtr, long value)
    {
        long s = Scratch();
        if (s == 0)
            return FAULT;
        Memory.WriteU64(s, value);
        return CopyToUser(userPtr, s, 8);
    }

    // ---- iovec ----

    /// <summary>
    /// Copy a user iovec array (layout above) of `count` entries into
    /// kernelDst (count * IOVEC_ENTRY_SIZE bytes, same layout) and check
    /// every entry: len >= 0, a non-empty entry's [base, base+len) lies in
    /// one user window, and the total length fits an int. The array is
    /// read once (copy-in) and only the kernel copy is checked and used, so
    /// a process changing its iovec after the check changes nothing. The
    /// individual buffers are accessed later, fault-safe, by CopyToUser /
    /// CopyFromUser. Returns count, FAULT (array itself unreadable / bad
    /// args) or INVALID (bad entry).
    /// </summary>
    public static int CopyIovecFromUser(long kernelDst, int userIov, int count)
    {
        if (count < 0 || count > IOVEC_MAX || kernelDst <= 0)
            return FAULT;
        if (count == 0)
            return 0;
        if (CopyFromUser(kernelDst, userIov, count * IOVEC_ENTRY_SIZE) != OK)
            return FAULT;
        int total = 0;
        int i = 0;
        while (i < count)
        {
            int b = IovecBase(kernelDst, i);
            int l = IovecLen(kernelDst, i);
            if (l < 0)
                return INVALID;
            if (l > 0 && UserAccess.IsUserRange(b, l) == 0)
                return INVALID;
            if (l > 0x7FFFFFFF - total)
                return INVALID;
            total = total + l;
            i = i + 1;
        }
        return count;
    }

    /// <summary>Entry i's base pointer from a kernel copy made by CopyIovecFromUser.</summary>
    public static int IovecBase(long kernelIov, int i)
    {
        return Memory.ReadU32(kernelIov + (long)i * IOVEC_ENTRY_SIZE);
    }

    /// <summary>Entry i's length from a kernel copy made by CopyIovecFromUser.</summary>
    public static int IovecLen(long kernelIov, int i)
    {
        return Memory.ReadU32(kernelIov + (long)i * IOVEC_ENTRY_SIZE + 4);
    }

    // ---- in-place path parsing ----

    /// <summary>
    /// One byte of a path string being parsed in place. Path arguments of
    /// syscalls arrive here as KERNEL strings - the dispatcher copied them
    /// in (the path copy-in in Syscall.Handle), so the parser reads a copy nobody can
    /// change under it - as do the VFS path scratch and boot-time paths.
    /// An address inside a user window (a caller not behind the copy-in) is
    /// read fault-safe; any byte that can't be read is 0 - the parser sees
    /// end-of-string - never a kernel page fault. A kernel address whose
    /// page is not present also reads as 0.
    /// </summary>
    public static int PathByte(int addr)
    {
        if (addr <= 0)
            return 0;
        if (UserAccess.UserWindowEnd(addr) != 0)
        {
            int b = ReadU8FromUser(addr);
            if (b < 0)
                return 0;
            return b;
        }
        long cr3 = Process.GetCurrentCr3();
        if (cr3 != 0 && AddressSpace.Translate(cr3, addr & -4096) == 0)
            return 0;
        return Memory.ReadU8((long)addr);
    }

}
