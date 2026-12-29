namespace M12.Kernel;

/// <summary>
/// User pointer checks against the current process.
///   - UserWindowEnd / IsUserRange: the range check UserCopy's fault-safe
///     accesses rely on (arithmetic over the process's user windows, which
///     hold no kernel mappings). This is what makes an access safe.
///   - IsValidUserPtr / IsValidUserBuffer / IsValidUserBufferForWrite:
///     page-table walks (Present + User [+ Writable] on every level) that
///     syscalls use as EARLY checks - a clean EFAULT before any side
///     effect. They can go stale before the copy (TOCTOU), and that is
///     fine: the copy itself (UserCopy) re-checks at the moment of access.
///   - path-argument buffers: kernel copies of a syscall's paths
///     (the path copy-in in Syscall.Handle).
/// </summary>
public static class UserAccess
{
    public const int UserPtrMin = 0x1000;
    public const int UserPtrMax = 0x40000000; // 1GB identity window
    public const int MaxStringLen = 4096;

    /// <summary>
    /// True only if ptr is in the user window AND the current process
    /// address space has a Present+User mapping for that page.
    /// </summary>
    /// <summary>The end of the user area ptr lies in: UserPtrMax below it,
    /// AddressSpace.HighEnd in the high window (64-bit plan step 4.3); 0 =
    /// in neither. A buffer must end within the area it starts in.</summary>
    public static long AreaEnd(long ptr)
    {
        if (ptr >= UserPtrMin && ptr < UserPtrMax)
            return UserPtrMax;
        if (ptr >= AddressSpace.HighBase && ptr < AddressSpace.HighEnd)
            return AddressSpace.HighEnd;
        return 0;
    }

    public static int IsValidUserPtr(long ptr)
    {
        if (AreaEnd(ptr) == 0)
            return 0;

        long cr3 = Process.GetCurrentCr3();
        if (cr3 == 0)
            return 0;

        return AddressSpace.IsUserMapped(cr3, ptr);
    }

    /// <summary>
    /// A user CODE pointer (e.g. a signal handler): inside the user window
    /// (so non-zero and canonical - the window is below 1GB) and on a page
    /// that is Present + User + executable (NX clear) in cr3. The buffer
    /// checks are not enough: a RW+User data page is valid memory but not
    /// code.
    /// </summary>
    public static int IsValidUserCodePtrIn(long cr3, long ptr)
    {
        if (AreaEnd(ptr) == 0)
            return 0;
        if (cr3 == 0)
            return 0;
        return AddressSpace.IsUserExecutable(cr3, ptr);
    }

    /// <summary>
    /// 1 iff ptr is a NUL-terminated string the kernel may read: a user C
    /// string (NUL within MaxStringLen, inside one user window) or a
    /// copied-in path argument. An early check only - whoever reads the
    /// string afterwards still goes through UserCopy (fault-safe), so a
    /// string unmapped in between gives EFAULT, not a kernel fault.
    /// </summary>
    public static int IsValidUserCString(long ptr)
    {
        // One fault-safe pass (UserCopy.StrLenUser): a NUL within
        // MaxStringLen bytes, all inside one user window.
        if (UserCopy.StrLenUser(ptr) < 0)
            return 0;
        return 1;
    }

    /// <summary>
    /// Validate a writable user buffer of known length.
    /// </summary>
    public static int IsValidUserBuffer(long ptr, int len)
    {
        long areaEnd = AreaEnd(ptr);
        if (areaEnd == 0)
            return 0;
        if (len <= 0)
            return 0;
        // (integer-overflow fix): `ptr + len > UserPtrMax` can wrap a
        // large ptr (e.g. near int.MaxValue) into a small/negative sum that
        // passes this check with a completely bogus range - subtracting
        // instead can't overflow, since ptr is already known non-negative
        // and bounded below UserPtrMax's own fixed, safely-small value.
        if (len > areaEnd - ptr)
            return 0;

        long cr3 = Process.GetCurrentCr3();
        if (cr3 == 0)
            return 0;

        return AddressSpace.IsUserRangeMapped(cr3, ptr, len);
    }

    /// <summary>
    /// Validate a user buffer the kernel is about to WRITE into (e.g.
    /// copying file/disk data in). Requires the Writable bit, unlike
    /// IsValidUserBuffer - a page the process made read-only via
    /// Sys.Protect(ptr, 0) must fail this.
    ///
    /// (COW): this has a mutating side effect, not just a check - it
    /// resolves any still-COW page in range before validating Writable.
    /// This kernel's syscalls write into user buffers from RING 0 under the
    /// user's OWN CR3 (no CR3 switch on syscall entry), and CR0.WP is 1
    /// (boot.asm): a ring-0 write to a Present-but-not-Writable page - a
    /// COW page included - faults, and a ring-0 fault is a kernel panic
    /// ("WRITE-PROTECT VIOLATION"). So a still-COW destination (e.g.
    /// VMA.Mmap's canonical zero frame, or any page after fork) must get
    /// its private copy HERE, before the write; a genuinely read-only page
    /// fails the Writable check and the syscall returns EFAULT. The CPU is
    /// the backstop: a write path that skips this check can no longer
    /// silently corrupt a frame shared with another process (that was the
    /// risk while WP was 0). Read-only paths (IsValidUserBuffer/
    /// IsValidUserPtr/IsValidUserCString) need no resolve - reading a
    /// still-shared frame is always safe.
    /// </summary>
    public static int IsValidUserBufferForWrite(long ptr, int len)
    {
        long areaEnd = AreaEnd(ptr);
        if (areaEnd == 0)
            return 0;
        if (len <= 0)
            return 0;
        // (integer-overflow fix): see IsValidUserBuffer's identical
        // comment above - same bug, same fix.
        if (len > areaEnd - ptr)
            return 0;

        long cr3 = Process.GetCurrentCr3();
        if (cr3 == 0)
            return 0;

        if (Paging.ResolveCowRange(ptr, len) == 0)
            return 0;

        return AddressSpace.IsUserRangeWritable(cr3, ptr, len);
    }

    // ---- user windows (the range check the fault-safe accesses rely on) ----

    /// <summary>
    /// End of the current process's user window that contains ptr, or 0 if
    /// ptr is in none. The windows are exactly the address ranges
    /// AddressSpace.Create carves out of the kernel's identity map (whole
    /// 2MB pages - see its imageOverlap/stackOverlap/... tests): the ELF
    /// image [ImageStart, ImageEnd), the heap, the stack window, SHM and
    /// mmap. Nothing in them is a kernel (supervisor) mapping - only this
    /// process's own pages or nothing - so a kernel access there can reach
    /// user memory or fault, never kernel memory. That is what lets
    /// UserCopy use this pure arithmetic as its whole pre-check and leave
    /// the mapping question to the access itself (fault-safe, x64.asm):
    /// no page-table state is trusted across time, so there is no
    /// check-then-use window. NOT just "below UserPtrMax": the identity
    /// map's supervisor pages lie between the windows (e.g. above a
    /// program's image) and must stay unreachable from a user pointer.
    /// </summary>
    public static long UserWindowEnd(long ptr)
    {
        if (AreaEnd(ptr) == 0)
            return 0;
        if (Process.GetCurrentId() < 0)
            return 0;
        if (ptr >= AddressSpace.HighBase && ptr < AddressSpace.HighEnd)
            return AddressSpace.HighEnd;       // the high window (step 4.3)
        int imageStart = Process.CurrentImageStart();
        int imageEnd = Process.CurrentImageEnd();
        if (ptr >= imageStart && ptr < imageEnd)
            return imageEnd;
        // The heap window ends at the program break, not at the end of the
        // 4MB reservation: after sbrk shrinks, the bytes past the break in a
        // still-mapped last page are no longer heap for the kernel either.
        long heapStart = Process.CurrentHeapStart();
        long heapEnd = Process.CurrentHeapEnd();
        if (ptr >= heapStart && ptr < heapEnd)
            return heapEnd;
        int stackEnd = AddressSpace.UserStackEnd;
        if (ptr >= AddressSpace.UserStackBase && ptr < stackEnd)
            return stackEnd;
        if (ptr >= AddressSpace.ShmBase && ptr < AddressSpace.ShmWindowEnd)
            return AddressSpace.ShmWindowEnd;
        if (ptr >= AddressSpace.MmapBase && ptr < AddressSpace.MmapWindowEnd)
            return AddressSpace.MmapWindowEnd;
        return 0;
    }

    /// <summary>1 iff [ptr, ptr+len) lies inside ONE user window (len >= 1).</summary>
    public static int IsUserRange(long ptr, int len)
    {
        if (len <= 0)
            return 0;
        long end = UserWindowEnd(ptr);
        if (end == 0)
            return 0;
        if (len > end - ptr)
            return 0;
        return 1;
    }

    private static int uaccessFaults;

    /// <summary>Paging.HandleFault: a user access hit an unusable page and
    /// was turned into EFAULT by the fixup (counted for `test uaccess`).</summary>
    // The user operand of the uaccess copy in progress: [uaLo, uaHi). A fault
    // inside the uaccess routines is the user's (EFAULT) only if CR2 lies in
    // it - a fault on the KERNEL operand stays a kernel bug (panic) even when
    // that address happens to fall inside a user window.
    private static long uaLo;
    private static long uaHi;

    public static void BeginUaccess(long userPtr, int len)
    {
        uaLo = userPtr;
        uaHi = userPtr + len;
    }

    public static void EndUaccess()
    {
        uaLo = 0;
        uaHi = 0;
    }

    /// <summary>1 iff cr2 is in the user operand of the copy in progress.</summary>
    public static int IsUaccessUserFault(long cr2)
    {
        if (uaHi > uaLo && cr2 >= uaLo && cr2 < uaHi)
            return 1;
        return 0;
    }

    public static void NoteUaccessFault()
    {
        uaccessFaults = uaccessFaults + 1;
    }

    public static int UaccessFaults()
    {
        return uaccessFaults;
    }

    // ---- path arguments, copied in at the syscall boundary ----

    /// <summary>
    /// Kernel buffers the dispatcher copies a syscall's path arguments into
    /// (the path copy-in in Syscall.Handle) before the handler runs, replacing the user
    /// pointer with the buffer's address. A handler then parses a kernel
    /// copy that cannot change under it: reading the user string twice
    /// (validate, then parse in place) let another thread of control - an
    /// SHM peer, another CPU - change it in between (double fetch). One
    /// frame per path argument; a syscall has at most PATH_ARGS. Single
    /// core, no preemption inside the kernel: one set is enough (per-CPU
    /// on SMP). The buffers are NUL-terminated by the copy.
    /// </summary>
    public const int PATH_ARGS = 2;
    public const int PATH_ARG_SIZE = MaxStringLen;
    private static long pathArg0;
    private static long pathArg1;

    /// <summary>Kernel buffer for path argument i (0 or 1); allocated on
    /// first use. 0 if out of memory.</summary>
    public static long PathArgBuffer(int i)
    {
        // Each buffer on its own: a failed allocation (memory pressure) is
        // retried by the next call instead of leaving one buffer at 0 for good.
        if (i == 0)
        {
            if (pathArg0 == 0)
                pathArg0 = Memory.AllocFrame();
            return pathArg0;
        }
        if (pathArg1 == 0)
            pathArg1 = Memory.AllocFrame();
        return pathArg1;
    }

    // Which buffer holds a path copied in for THIS syscall (set by the
    // dispatcher per argument, cleared at every syscall entry). Without it a
    // process could hand a buffer's (kernel) address to any syscall and read
    // the last path some other process passed.
    private static int pathLive0;
    private static int pathLive1;

    /// <summary>Syscall entry: no path argument is live.</summary>
    public static void EndPathArgs()
    {
        pathLive0 = 0;
        pathLive1 = 0;
    }

    /// <summary>The dispatcher copied a path argument into buffer buf.</summary>
    public static void MarkPathArg(long buf)
    {
        if (buf != 0 && buf == pathArg0)
            pathLive0 = 1;
        if (buf != 0 && buf == pathArg1)
            pathLive1 = 1;
    }

    /// <summary>1 iff ptr IS a path argument the dispatcher copied in for
    /// the current syscall (the exact buffer address it passed on, not just
    /// any address in it). The generic user-access routines never accept
    /// such a pointer - only the few kernel consumers of a path argument
    /// (exec, forwarding to the VFS server) check for it and read it as
    /// kernel memory.</summary>
    public static int IsKernelPathArg(long ptr)
    {
        long p = (long)ptr;
        if (pathLive0 != 0 && p == pathArg0)
            return 1;
        if (pathLive1 != 0 && p == pathArg1)
            return 1;
        return 0;
    }
}