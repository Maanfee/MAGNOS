namespace M12.User;

public static partial class VFS
{
    // Owns the fd tables (per-process fd -> OFD rows) and the fd-inheritance
    // state (pendingShare*, inheritFd). Handles dup2, fork copy, close-all on
    // exit. Invariant: every non-empty slot holds one ofdRefcount reference.
    //
    // The fd table (the same model as the kernel's process list,
    // docs/EN/ProcessList.md): no fixed size per process. Each fd-table owner
    // (a process; its threads share it - FilesOf) gets a row on its first fd,
    // FD_FIRST fds, doubled whenever a higher fd is needed, up to FD_LIMIT
    // (EMFILE beyond); the row goes with the last close at exit. A slot index
    // (FdSlotIndex) encodes (owner << FD_SHIFT) | fd; FdAt reads it.
    public const int FD_LIMIT = M12.Abi.KernelConstants.FD_LIMIT;
    private const int FD_SHIFT = 12;            // FD_LIMIT = 1 << FD_SHIFT
    private const int FD_FIRST = 16;

    private sealed class FdRow
    {
        public int[] Ofd;                       // [fd] the open file description, -1 none
        public int[] Cloexec;                   // [fd] FD_CLOEXEC (LinuxFile.cs)
    }
    private static FdRow[] fdRows;              // [owner slot]
    private static int fdRowFailures;           // a row could not grow (no memory): the fd was refused

    // the open file description in slot (FdSlotIndex), -1 none
    private static int FdAt(int slot)
    {
        FdRow r = fdRows[slot >> FD_SHIFT];
        int f = slot & (FD_LIMIT - 1);
        if (r == null || f >= r.Ofd.Length)
            return -1;
        return r.Ofd[f];
    }

    // how many fds pid's row has room for: every fd from there up is closed
    private static int FdCount(int pid)
    {
        FdRow r = fdRows[FilesOf(pid)];
        if (r == null)
            return 0;
        return r.Ofd.Length;
    }

    // owner's row with room for fd - made or doubled as needed; null when
    // fd is past FD_LIMIT or there is no memory
    private static FdRow FdRowFor(int owner, int fd)
    {
        if (fd < 0 || fd >= FD_LIMIT)
            return null;
        FdRow r = fdRows[owner];
        int old = 0;
        if (r != null)
        {
            old = r.Ofd.Length;
            if (fd < old)
                return r;
        }
        int n = FD_FIRST;
        while (n <= fd)
            n = n * 2;
        int[] o = new int[n];
        int[] c = new int[n];
        if (o == null || c == null)
        {
            fdRowFailures = fdRowFailures + 1;
            return null;
        }
        int i = 0;
        while (i < n)
        {
            o[i] = -1;
            if (i < old)
            {
                o[i] = r.Ofd[i];
                c[i] = r.Cloexec[i];
            }
            i = i + 1;
        }
        if (r == null)
        {
            r = new FdRow();
            if (r == null)
            {
                fdRowFailures = fdRowFailures + 1;
                return null;
            }
            fdRows[owner] = r;
        }
        r.Ofd = o;
        r.Cloexec = c;
        return r;
    }
    private static int pendingShareSrc;
    private static int pendingShareOwner;
    private static int[] inheritFd;

    /// <summary>
    /// Arm srcFd for inheritance by this process's NEXT Sys.Exec/Sys.Spawn.
    /// SECURITY: srcFd must belong to the CALLING process. : this is now
    /// structural, not a manual check - OfdOf(self, srcFd) can only ever
    /// resolve through the CALLER's own row of ProcessFd, so there is no
    /// global fd-number space left to guess into (see OfdRecord's doc
    /// comment). Before this fix, srcFd indexed one system-wide FdTable
    /// shared by every process, so any process could arm an arbitrary fd it
    /// didn't own just by guessing a small number (MAX_FD was 16) - and
    /// since the old global pendingShareSrc had no owner binding at all,
    /// literally the next Exec/Spawn ANYWHERE in the system, by any
    /// process, would hand that stolen descriptor to a brand new child. No
    /// race was even required: SetPendingShare(victim_fd) immediately
    /// followed by the attacker's own Exec() was enough.
    /// </summary>
    public static void SetPendingShare(int srcFd)
    {
        int self = Process.GetCurrentId();
        if (self < 0 || OfdOf(self, srcFd) < 0)
        {
            pendingShareSrc = -1;
            pendingShareOwner = -1;
            return;
        }
        pendingShareSrc = srcFd;
        pendingShareOwner = self;
    }

    /// <summary>
    /// Called right after a successful Exec/Spawn with the new child's
    /// pid. SECURITY: only consumes the pending share if the CURRENT
    /// process (i.e. whoever is actually inside this Exec/Spawn syscall
    /// right now) is the same process that armed it - never "whichever
    /// process happens to call Exec/Spawn next". Re-validates ownership
    /// of the fd itself too, in case it was closed and the slot reused
    /// while this process hadn't yet called Exec.
    /// The child's new local fd now points at the SAME OfdRecord as
    /// the parent's (refcount bumped, not copied) - a real POSIX
    /// fork/exec-style shared open file description, so e.g. a shared
    /// pipe-write fd inherited into a child correctly advances the same
    /// offset the parent sees too, not an independent snapshot.
    /// </summary>
    public static void ApplyPendingShare(int pid)
    {
        if (pendingShareSrc < 0)
            return;
        int owner = pendingShareOwner;
        int src = pendingShareSrc;
        pendingShareSrc = -1;
        pendingShareOwner = -1;
        if (pid < 0)
            return;
        if (owner < 0 || Process.GetCurrentId() != owner)
            return; // armed by someone else's process - not ours to consume
        int srcOfd = OfdOf(owner, src);
        if (srcOfd < 0)
            return;

        // fd 3 and up: 0-2 are stdin/stdout/stderr (a terminal inherited
        // by InheritStdioTty) - a shared pipe must never land on fd 1, where
        // the child's console output would then go.
        int nfd = AllocLocalFdFrom(pid, 3);
        if (nfd < 0)
            return;
        FdSet(FdSlotIndex(pid, nfd), srcOfd);
        OfdTable[srcOfd].ofdRefcount = OfdTable[srcOfd].ofdRefcount + 1;

        // (real bug fix - see Dup2's identical comment): inheriting a
        // fd across exec/spawn shares the SAME OfdRecord too, not a new
        // open file description - must not double-count pipeReaders/
        // pipeWriters here either, for exactly the same reason.

        inheritFd[pid] = nfd;
    }

    public static int GetInheritedFd()
    {
        int pid = Process.GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        int f = inheritFd[pid];
        inheritFd[pid] = -1;
        return f;
    }

    // ---- per-process fd table / OFD pool plumbing ----

    private static int FdSlotIndex(int pid, int localFd)
    {
        return (FilesOf(pid) << FD_SHIFT) | localFd;
    }

    // Threads (clone CLONE_FILES, VK_CLONE): a thread uses its process's fd
    // table - every fd-row lookup goes through FilesOf. [pid] = owner + 1,
    // 0 = its own row.
    private static int[] filesOwner;

    public static int FilesOf(int pid)
    {
        if (filesOwner == null || pid < 0 || pid >= Process.SLOT_LIMIT)
            return pid;
        int o = filesOwner[pid];
        if (o == 0)
            return pid;
        return o - 1;
    }

    /// <summary>VK_CLONE: thread shares owner's fd table from now on.</summary>
    public static void ShareFiles(int thread, int owner)
    {
        if (filesOwner == null)
            filesOwner = new int[Process.SLOT_LIMIT];
        filesOwner[thread] = FilesOf(owner) + 1;
    }

    /// <summary>VK_EXIT of a thread: 1 = it only shared a table (nothing of
    /// its own to close), the share is gone; 0 = a process.</summary>
    public static int DropShare(int pid)
    {
        if (filesOwner == null || pid < 0 || pid >= Process.SLOT_LIMIT || filesOwner[pid] == 0)
            return 0;
        filesOwner[pid] = 0;
        return 1;
    }

    /// <summary>Resolve (pid, local fd number) to its OfdTable index, or -1
    /// if that fd number is out of range or not currently open for pid.
    /// This IS the ownership check now - see OfdRecord's doc comment.</summary>
    private static int OfdOf(int pid, int localFd)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return -1;
        if (localFd < 0 || localFd >= FD_LIMIT)
            return -1;
        return FdAt(FdSlotIndex(pid, localFd));
    }

    private static int CurOfd(int localFd)
    {
        return OfdOf(Process.GetCurrentId(), localFd);
    }

    /// <summary>First free local fd number (from first up) in pid's own row,
    /// the row grown to hold it; -1 at FD_LIMIT (EMFILE) or with no memory -
    /// the POSIX lowest-free-number allocation.</summary>
    private static int AllocLocalFdFrom(int pid, int first)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT || first < 0)
            return -1;
        int i = first;
        int n = FdCount(pid);
        while (i < n)
        {
            if (FdAt(FdSlotIndex(pid, i)) < 0)
                return i;
            i = i + 1;
        }
        if (FdRowFor(FilesOf(pid), i) == null)
            return -1;
        return i;
    }

    private static int AllocLocalFd(int pid)
    {
        return AllocLocalFdFrom(pid, 0);
    }

    /// <summary>Allocate a brand-new OFD plus a local fd slot for pid,
    /// linking them 1:1 (refcount starts at 1). Rolls back the OFD if
    /// pid's own fd table is already full.</summary>
    // why the last AllocFdFor failed: ENFILE (no open file description left),
    // EMFILE (the process has FD_LIMIT fds), ENOMEM (no memory for its row)
    private static int allocFdErr;

    private static int AllocFdFor(int pid)
    {
        int ofd = AllocOfd();
        if (ofd < 0)
        {
            allocFdErr = Capability.ENFILE;
            return -1;
        }
        int localFd = AllocLocalFd(pid);
        if (localFd < 0)
        {
            OfdTable[ofd].ofdRefcount = 0;
            allocFdErr = Capability.EMFILE;
            if (FdCount(pid) < FD_LIMIT)
                allocFdErr = Capability.ENOMEM;
            return -1;
        }
        FdSet(FdSlotIndex(pid, localFd), ofd);
        return localFd;
    }

    private static int AllocFd()
    {
        return AllocFdFor(Process.GetCurrentId());
    }

    /// <summary>
    /// Close every descriptor owned by pid. Process exit uses this before the
    /// process enters ZOMBIE state so pipes reach EOF deterministically and no
    /// per-process descriptor remains pinned by a dead process.
    /// "owned by pid" is now just "in pid's own row of ProcessFd" -
    /// each slot drops one OFD reference (ReleaseOfd), so a dup'd or
    /// inherited fd shared with another still-live process is correctly
    /// kept alive for that process instead of being torn down here too.
    /// </summary>
    public static void CloseAllForProcess(int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return;

        int i = 0;
        while (i < FdCount(pid))
        {
            int ofd = FdAt(FdSlotIndex(pid, i));
            if (ofd >= 0)
            {
                FdSet(FdSlotIndex(pid, i), -1);
                ReleaseOfd(ofd);
            }
            i = i + 1;
        }
        if (FilesOf(pid) == pid)
            fdRows[pid] = null;             // its own table: the row goes with it

        inheritFd[pid] = -1;
        // (Pipe wait state is torn down earlier, by ForgetPipeWaits via
        // Process.RemoveFromAllWaitQueues - see there.)
        // Only clear a pending share this exiting process itself armed -
        // a different live process's still-pending share is not ours to
        // touch.
        if (pendingShareOwner == pid)
        {
            pendingShareSrc = -1;
            pendingShareOwner = -1;
        }
    }

    /// <summary>
    /// A process is dying (called only from Process.RemoveFromAllWaitQueues,
    /// BEFORE its fds are closed): forget any pipe read/write it is blocked
    /// in. Must precede CloseAllForProcess - closing a pipe end runs
    /// CompletePipe*Waiters, which acts on whoever is queued (foreign-CR3
    /// write + Wake); finding the dying pid there would put it back on the
    /// ready queue right before it is marked DEAD. The queue membership
    /// itself goes with WaitQueue.RemoveEverywhere.
    /// </summary>
    public static void ForgetPipeWaits(int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT)
            return;
        pendingPipeReadSlot[pid] = -1;
        pendingPipeWriteSlot[pid] = -1;
        pendingPipeWriteCharSlot[pid] = -1;
    }

    /// <summary>
    /// fork(): shares EVERY currently-open fd of parentPid with childPid,
    /// at the SAME fd number (unlike SetPendingShare/ApplyPendingShare,
    /// which is single-fd, opt-in, and renumbers via AllocLocalFd's
    /// first-free-slot - wrong for fork, which must preserve the parent's
    /// exact fd numbers in the child). Bumps each shared OFD's refcount
    /// exactly like Dup2/ApplyPendingShare already do inline -
    /// CloseAllForProcess needs no changes, its generic per-fd ReleaseOfd
    /// already unwinds this correctly without over-freeing a still-shared
    /// OFD the parent (or another sharer) still holds.
    /// </summary>
    /// <summary>Process.VerifyForkClone: 1 iff every fd of child refers to
    /// the same open file description as parent's (POSIX: shared offsets).</summary>
    public static int SameFdsAfterFork(int parentPid, int childPid)
    {
        int f = 0;
        while (f < FdCount(parentPid) || f < FdCount(childPid))
        {
            if (OfdOf(parentPid, f) != OfdOf(childPid, f))
                return 0;
            f = f + 1;
        }
        return 1;
    }

    public static void CopyAllFdsForFork(int parentPid, int childPid)
    {
        if (parentPid < 0 || parentPid >= Process.SLOT_LIMIT)
            return;
        if (childPid < 0 || childPid >= Process.SLOT_LIMIT)
            return;
        int f = 0;
        while (f < FdCount(parentPid))
        {
            int ofd = OfdOf(parentPid, f);
            if (ofd >= 0)
            {
                FdSet(FdSlotIndex(childPid, f), ofd);
                FdFlagsCopy(FdSlotIndex(parentPid, f), FdSlotIndex(childPid, f));   // fork keeps FD_CLOEXEC
                OfdTable[ofd].ofdRefcount = OfdTable[ofd].ofdRefcount + 1;
            }
            f = f + 1;
        }
    }


    /// <summary>
    /// POSIX dup2(oldfd, newfd): make oldfd and newfd refer to the SAME open
    /// file description (same process). newfd==1 is treated as process
    /// stdout for SYS_WRITE / WRITECHAR. newfd==0 is treated as process
    /// stdin for future use.
    /// real fix, not just documented: oldfd/newfd now both point at
    /// the same OfdTable slot (refcount bumped), so a read()/write() through
    /// either one advances the OTHER's position too - previously this was a
    /// one-time snapshot of fdPos into newfd, so the two positions diverged
    /// the instant either fd was used (see the removed KNOWN BUG comment
    /// this replaces, and docs/EN/RegressionTestTable.md's now-resolved entry).
    /// </summary>
    public static int Dup2(int oldfd, int newfd)
    {
        int pid = Process.GetCurrentId();
        if (newfd < 0 || newfd >= FD_LIMIT)
            return Capability.Fail(Capability.EBADF);
        int oldOfd = OfdOf(pid, oldfd);
        if (oldOfd < 0)
            return Capability.Fail(Capability.EBADF);

        if (oldfd == newfd)
            return newfd;
        if (FdRowFor(FilesOf(pid), newfd) == null)
            return Capability.Fail(Capability.EMFILE);

        // close whatever newfd currently points at (drops one OFD reference;
        // fully releases it only if nothing else still shares it)
        int existing = FdAt(FdSlotIndex(pid, newfd));
        if (existing >= 0)
        {
            FdSet(FdSlotIndex(pid, newfd), -1);
            ReleaseOfd(existing);
        }

        FdSet(FdSlotIndex(pid, newfd), oldOfd);
        OfdTable[oldOfd].ofdRefcount = OfdTable[oldOfd].ofdRefcount + 1;

        // (real bug fix - pipe lifecycle audit): this used to ALSO do
        // `PipeTable[id].pipeReaders++` (or Writers) here. That double-counts:
        // dup2 shares the SAME OfdRecord (just ofdRefcount+1, handled right
        // above) - it does NOT create a new open file description, so it
        // must NOT also bump the pipe-level reader/writer count.
        // ReleaseOfd already decrements that count exactly once, exactly
        // when ofdRefcount for THIS ofd reaches 0 - which is already the
        // correct "one fewer open file description" event on its own. With
        // the extra increment here, pipeReaders/pipeWriters permanently
        // gained +1 for every dup2 onto a pipe fd that was never matched by
        // a corresponding decrement (ReleaseOfd only fires once per OFD,
        // not once per dup) - meaning any pipe ever dup2'd (exactly what
        // shell pipeline redirection does via Sys.Dup2(fd, 1) for every
        // "cmd1 | cmd2") left pipeReaders/pipeWriters stuck above 0 forever,
        // even after every real fd referencing it closed. That's a silent,
        // permanent violation of "no readers -> writer gets EPIPE" / "no
        // writers -> reader gets EOF" for any pipe that ever went through
        // dup2 - not a rare edge case, the common one.
        return newfd;
    }

    /// <summary>VFS server: which of pid's fd 1 / fd 2 are open (the kernel
    /// sends console output through the server only for those).</summary>
    public static int StdioMask(int pid)
    {
        int m = 0;
        if (OfdOf(pid, 1) >= 0 && IsConsoleTty(OfdOf(pid, 1)) == 0)
            m = m | M12.Abi.SyscallABI.STDIO_OUT;
        if (OfdOf(pid, 2) >= 0 && IsConsoleTty(OfdOf(pid, 2)) == 0)
            m = m | M12.Abi.SyscallABI.STDIO_ERR;
        return m;
    }

    // fd 1/2 on the console terminal (tty0): its output IS the console
    // stream, so the kernel keeps writing stdout/stderr there directly - the
    // fds exist (POSIX numbering: a program's first open() is fd 3, never
    // its stdout), the round trip through this server does not.
    private static int IsConsoleTty(int ofd)
    {
        if (OfdTable[ofd].ofdBackend == BACKEND_TTY_S && OfdTable[ofd].ofdFile == 0)
            return 1;
        return 0;
    }

    /// <summary>VFS server (VK_CANCEL, VK_EXIT): drop the pipe read/write
    /// pid is waiting in; 1 if there was one (then its reply is the
    /// caller's - EINTR for a cancel, none for a dead pid).</summary>
    public static int DropPipeWait(int pid)
    {
        int had = WaitQueue.RemoveEverywhere(pid);
        ForgetPipeWaits(pid);
        if (TtyDropWait(pid) != 0)
            had = 1;
        if (SockDropWait(pid) != 0)
            had = 1;
        return had;
    }

    /// <summary>True if fd 1 is an open stdout for current process.</summary>
    public static int HasStdout()
    {
        if (CurOfd(1) < 0)
            return 0;
        return 1;
    }

    public static int HasStdin()
    {
        if (CurOfd(0) < 0)
            return 0;
        return 1;
    }

    public static int HasStderr()
    {
        if (CurOfd(2) < 0)
            return 0;
        return 1;
    }
}
