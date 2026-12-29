namespace M12.User;

public static partial class VFS
{
    // Owns PipeTable, the pipe data frames and the pendingPipe* arrays that
    // complete a blocked read/write at the waking event (the blocked call's
    // own stack never resumes). Invariant: pipeReaders/pipeWriters count the
    // OFDs on each end; EOF and EPIPE/SIGPIPE are decided only from them.

    private struct PipeRecord
    {
        public int pipeUsed;
        public int pipeHead;
        public int pipeTail;
        public int pipeCount;
        public int pipeReaders;
        public int pipeWriters;
        public long pipeBuf;      // its ring: a frame of PIPE_CAP bytes (FsMem.AllocFrame), kept for the slot's next pipe
    }
    private static PipeRecord[] PipeTable;

    // (real blocking-pipe fix,  continuation redesign): a blocked
    // PipeRead/PipeWrite's own C# call stack never resumes - Process.SwitchTo's
    // target is always entered via a fresh iretq into its saved trap frame,
    // never by returning into a suspended kernel call chain (see that
    // method's own doc comment on why deferred-reap runs where it does;
    // Ipc.cs's PendingWritePtr/FlushPendingSenderWrite is the exact same
    // problem, already solved there). So the actual byte copy + syscall
    // return value for a pipe op that had to block is completed directly
    // at the triggering event (a writer/reader/closer acting on this pipe
    // slot) instead of by re-entering the blocked call - these arrays are
    // recorded at block time so the completion routine, running in a
    // DIFFERENT process's context, knows what a queued waiter was trying to
    // do (slot/bufPtr/len, or the single char), and Process.GetCr3(pid) +
    // UserCopy.ReadByteFromProcess/WriteByteToProcess move the bytes into/out of
    // that waiter's own address space without ever switching CR3.
    // -1 = this pid has no pending pipe op; -1 clears it. Same idea as
    // Ipc's PendingWritePtr, just tracking a whole buffered copy instead of
    // one int.
    private static int[] pendingPipeReadSlot;
    private static long[] pendingPipeReadBuf;          // client addresses: 64 bits (step 4.4)
    private static int[] pendingPipeReadLen;
    private static int[] pendingPipeWriteSlot;
    private static long[] pendingPipeWriteBuf;
    // [pid] bytes of the blocked write already in the pipe: a blocking write
    // returns only once ALL of it is in (POSIX) - partial only on EPIPE / a
    // signal, which then report this count.
    private static int[] pendingPipeWriteDone;
    private static int[] pendingPipeWriteLen;
    // (WriteFdChar's own blocking-write bug - same class as
    // PipeRead/PipeWrite above, just for the single-byte stdout/stderr
    // char path): WriteFdChar's remaining code after SwitchToNext() never
    // runs for the process that actually blocked there either, for the
    // exact same reason. bufPtr/len don't apply (it's one char), so this
    // tracks just the char value instead of a buffer+length.
    private static int[] pendingPipeWriteCharSlot;
    private static int[] pendingPipeWriteCharVal;
    // discriminates a pending PIPE_WRITE_BASE+slot waiter: 1 = the pending
    // write is a single PipeWriteChar (use pendingPipeWriteCharVal), 0 = a
    // bulk PipeWrite (use pendingPipeWriteBuf/Len) - both share the same
    // write-waiter queue below, so completion needs this to know which.
    private static int[] pendingPipeWriteIsChar;
    // Pipes: no fixed pool - PipeCap records, doubled when all are in use
    // (GrowPipes), up to PIPE_LIMIT; each pipe has its own frame of PIPE_CAP
    // bytes (made with its record, kept for the record's next pipe).
    public const int PIPE_LIMIT = 4096;
    private static int PipeCap;
    public const int PIPE_CAP = 4096;

    // every pipe record is in use: twice as many (at most PIPE_LIMIT), the
    // waiter queues with them; 1 = grown
    private static int GrowPipes()
    {
        if (PipeCap >= PIPE_LIMIT)
            return 0;
        int cap = PipeCap * 2;
        if (cap > PIPE_LIMIT)
            cap = PIPE_LIMIT;
        PipeRecord[] t = new PipeRecord[cap];
        if (t == null || WaitQueue.Grow(cap) == 0)
            return 0;
        int i = 0;
        while (i < PipeCap)
        {
            t[i].pipeUsed = PipeTable[i].pipeUsed;
            t[i].pipeHead = PipeTable[i].pipeHead;
            t[i].pipeTail = PipeTable[i].pipeTail;
            t[i].pipeCount = PipeTable[i].pipeCount;
            t[i].pipeReaders = PipeTable[i].pipeReaders;
            t[i].pipeWriters = PipeTable[i].pipeWriters;
            t[i].pipeBuf = PipeTable[i].pipeBuf;
            i = i + 1;
        }
        PipeTable = t;
        PipeCap = cap;
        return 1;
    }

    /// <summary>
    /// pipe(fd[2]): write two ints at userPtr (fd0=read, fd1=write). Returns 0 ok.
    /// </summary>
    public static int Pipe(long userFdPairPtr)
    {
        if (UserAccess.IsValidUserBufferForWrite(userFdPairPtr, 8) == 0)
            return Capability.Fail(Capability.EFAULT);
        int slot = -1;
        int i = 0;
        while (i < PipeCap)
        {
            if (PipeTable[i].pipeUsed == 0)
            {
                slot = i;
                break;
            }
            i = i + 1;
        }
        if (slot < 0 && GrowPipes() != 0)
            slot = i;                           // the first new one
        if (slot < 0)
            return Capability.Fail(Capability.ENFILE);
        if (PipeTable[slot].pipeBuf == 0)
            PipeTable[slot].pipeBuf = FsMem.AllocFrame();
        if (PipeTable[slot].pipeBuf == 0)
            return Capability.Fail(Capability.ENOMEM);

        int pid = Process.GetCurrentId();
        int fdR = AllocFdFor(pid);
        int err = allocFdErr;
        int fdW = AllocFdFor(pid);
        if (fdR >= 0)
            err = allocFdErr;
        if (fdR < 0 || fdW < 0)
        {
            if (fdR >= 0)
            {
                ReleaseOfd(FdAt(FdSlotIndex(pid, fdR)));
                FdSet(FdSlotIndex(pid, fdR), -1);
            }
            if (fdW >= 0)
            {
                ReleaseOfd(FdAt(FdSlotIndex(pid, fdW)));
                FdSet(FdSlotIndex(pid, fdW), -1);
            }
            return Capability.Fail(err);            // EMFILE / ENFILE / ENOMEM
        }

        PipeTable[slot].pipeUsed = 1;
        PipeTable[slot].pipeHead = 0;
        PipeTable[slot].pipeTail = 0;
        PipeTable[slot].pipeCount = 0;
        PipeTable[slot].pipeReaders = 1;
        PipeTable[slot].pipeWriters = 1;
        // slot is only ever handed out here once fully released (pipeUsed
        // reaches 0 only after both waiter queues were already drained by
        // ReleaseOfd's wake-on-last-close logic), but reset explicitly for
        // a fresh pipe rather than relying on that.
        WaitQueue.Reset(WaitQueue.PIPE_READ_BASE + slot);
        WaitQueue.Reset(WaitQueue.PIPE_WRITE_BASE + slot);

        int ofdR = OfdOf(pid, fdR);
        OfdTable[ofdR].ofdBackend = BACKEND_PIPE_R;
        OfdTable[ofdR].ofdFile = slot;
        OfdTable[ofdR].ofdPos = 0;
        OfdTable[ofdR].ofdFlags = O_RDONLY;

        int ofdW = OfdOf(pid, fdW);
        OfdTable[ofdW].ofdBackend = BACKEND_PIPE_W;
        OfdTable[ofdW].ofdFile = slot;
        OfdTable[ofdW].ofdPos = 0;
        OfdTable[ofdW].ofdFlags = O_WRONLY;

        // user: int fd[2] - two int32s; the 8 bytes were validated
        // (ForWrite) at the top, so neither write can fail here.
        UserCopy.WriteU32ToUser(userFdPairPtr, fdR);
        UserCopy.WriteU32ToUser(userFdPairPtr + 4, fdW);
        return 0;
    }


    /// <summary>
    /// (blocking-write fix,  continuation redesign - same class of bug
    /// as PipeRead/PipeWrite's own doc comment: SwitchToNext() below never
    /// returns to this call, so the actual byte write + wake-the-reader only
    /// happen for real later, directly from CompletePipeWriteWaiters once
    /// this pid is chosen there - not by re-invoking this function). Split
    /// out of WriteFdChar so both it and CompletePipeWriteWaiters can run
    /// the same single-byte write logic instead of duplicating it.
    /// </summary>
    private static int PipeWriteChar(int slot, int ch)
    {
        if (PipeTable[slot].pipeReaders == 0)
        {
            // SIGPIPE: default action terminates the writer immediately
            // (DeliverSignalInternal -> ExitCurrent, never returns here -
            // except for init, which is never killed and just gets EPIPE);
            // if a real handler is installed, it's marked pending instead
            // and this call still returns EPIPE - see
            // Process.DeliverSignal's own doc comment.
            Process.DeliverSignalInternal(Process.GetCurrentId(), Signal.SIGPIPE);
            return Capability.Fail(Capability.EPIPE);
        }
        if (PIPE_CAP - PipeTable[slot].pipeCount <= 0)
        {
            // Nobody ready or sleeping could ever drain the pipe.
            if (Process.WouldDeadlockIfBlocked() != 0)
                return Capability.Fail(Capability.EAGAIN);
            int self = Process.GetCurrentId();
            pendingPipeWriteCharSlot[self] = slot;
            pendingPipeWriteCharVal[self] = ch;
            pendingPipeWriteIsChar[self] = 1;
            WaitQueue.Enqueue(WaitQueue.PIPE_WRITE_BASE + slot, self);
            // The reply is deferred: CompletePipeWriteWaiters answers it.
            return Process.Defer();
        }
        int off = PipeTable[slot].pipeHead;
        long dest = PipeTable[slot].pipeBuf + off;
        long dal = dest & -4L;
        int dsh = (int)(dest & 3) * 8;
        int word = FsMem.ReadU32(dal);
        int mask = 255 << dsh;
        word = (word & ~mask) | ((ch & 255) << dsh);
        FsMem.WriteU32(dal, word);
        off = off + 1;
        if (off >= PIPE_CAP)
            off = 0;
        PipeTable[slot].pipeHead = off;
        PipeTable[slot].pipeCount = PipeTable[slot].pipeCount + 1;
        CompletePipeReadWaiters(slot, 0);
        return 1;
    }


    private static int PipeRead(int slot, long bufPtr, int len)
    {
        if (slot < 0 || slot >= PipeCap || PipeTable[slot].pipeUsed == 0)
            return Capability.Fail(Capability.EINVAL);
        if (len <= 0)
            return 0;
        // block until data or all writers closed (EOF)
        if (PipeTable[slot].pipeCount == 0 && PipeTable[slot].pipeWriters == 0)
            return 0;
        if (PipeTable[slot].pipeCount == 0)
        {
            // Nobody ready or sleeping could ever fill the pipe.
            if (Process.WouldDeadlockIfBlocked() != 0)
                return Capability.Fail(Capability.EAGAIN);
            int self = Process.GetCurrentId();
            // (continuation redesign): record what this call was trying to
            // do so CompletePipeReadWaiters can actually finish it later,
            // directly from the writer/closer's own context, once data
            // becomes available or EOF is reached - see the field's doc
            // comment above. SwitchToNext() below never returns to this
            // call site at all (see Process.SwitchTo's own doc comment), so
            // everything after this block - the byte copy, the `return n` -
            // is never reached by this exact call; it happens instead
            // inside CompletePipeReadWaiters.
            pendingPipeReadSlot[self] = slot;
            pendingPipeReadBuf[self] = bufPtr;
            pendingPipeReadLen[self] = len;
            WaitQueue.Enqueue(WaitQueue.PIPE_READ_BASE + slot, self);
            // The reply is deferred: CompletePipeReadWaiters answers it.
            return Process.Defer();
        }
        int n = PipeTable[slot].pipeCount;
        if (n > len)
            n = len;
        // Ring -> user in at most two contiguous runs (tail..end, then
        // 0..). bufPtr was validated ForWrite by VFS.Read; the ring state
        // only advances once the bytes are actually delivered.
        long ring = PipeTable[slot].pipeBuf;
        int tail = PipeTable[slot].pipeTail;
        int first = PIPE_CAP - tail;
        if (first > n)
            first = n;
        if (UserCopy.CopyToUser(bufPtr, ring + tail, first) != UserCopy.OK
            || UserCopy.CopyToUser(bufPtr + first, ring, n - first) != UserCopy.OK)
            return Capability.Fail(Capability.EFAULT);
        tail = tail + n;
        if (tail >= PIPE_CAP)
            tail = tail - PIPE_CAP;
        PipeTable[slot].pipeTail = tail;
        PipeTable[slot].pipeCount = PipeTable[slot].pipeCount - n;
        CompletePipeWriteWaiters(slot, 0);
        return n;
    }

    private static int PipeWrite(int slot, long bufPtr, int len)
    {
        if (slot < 0 || slot >= PipeCap || PipeTable[slot].pipeUsed == 0)
            return Capability.Fail(Capability.EINVAL);
        if (PipeTable[slot].pipeReaders == 0)
        {
            // SIGPIPE: see PipeWriteChar's identical hook for the full
            // reasoning.
            Process.DeliverSignalInternal(Process.GetCurrentId(), Signal.SIGPIPE);
            return Capability.Fail(Capability.EPIPE);
        }
        if (len <= 0)
            return 0;
        if (PIPE_CAP - PipeTable[slot].pipeCount <= 0)
        {
            // Nobody ready or sleeping could ever drain the pipe.
            if (Process.WouldDeadlockIfBlocked() != 0)
                return Capability.Fail(Capability.EAGAIN);
            int self = Process.GetCurrentId();
            // (continuation redesign): same reasoning as PipeRead's own
            // pending-state comment above - SwitchToNext() below never
            // returns to this call site, so the actual write (and its real
            // return value) happens later directly inside
            // CompletePipeWriteWaiters, once this pid is chosen there, not
            // by re-invoking this function.
            pendingPipeWriteSlot[self] = slot;
            pendingPipeWriteBuf[self] = bufPtr;
            pendingPipeWriteLen[self] = len;
            pendingPipeWriteDone[self] = 0;
            pendingPipeWriteIsChar[self] = 0;
            WaitQueue.Enqueue(WaitQueue.PIPE_WRITE_BASE + slot, self);
            // The reply is deferred: CompletePipeWriteWaiters answers it
            // (with the count, or EPIPE once the last reader is gone).
            return Process.Defer();
        }
        // Fill the ring, hand it to blocked readers, and repeat while they
        // made room: a reader that took the bytes is not blocked any more,
        // so nobody else would ever move the rest of this write.
        long ring = PipeTable[slot].pipeBuf;
        int n = 0;
        while (n < len && PIPE_CAP - PipeTable[slot].pipeCount > 0)
        {
            int m = len - n;
            int space = PIPE_CAP - PipeTable[slot].pipeCount;
            if (m > space)
                m = space;
            // User -> ring in at most two contiguous runs (head..end, then
            // 0..). bufPtr was validated readable by VFS.Write.
            int head = PipeTable[slot].pipeHead;
            int first = PIPE_CAP - head;
            if (first > m)
                first = m;
            if (UserCopy.CopyFromUser(ring + head, bufPtr + n, first) != UserCopy.OK
                || UserCopy.CopyFromUser(ring, bufPtr + n + first, m - first) != UserCopy.OK)
            {
                if (n > 0)
                    return n;
                return Capability.Fail(Capability.EFAULT);
            }
            head = head + m;
            if (head >= PIPE_CAP)
                head = head - PIPE_CAP;
            PipeTable[slot].pipeHead = head;
            PipeTable[slot].pipeCount = PipeTable[slot].pipeCount + m;
            n = n + m;
            CompletePipeReadWaiters(slot, 0);
        }
        if (n < len && Process.WouldDeadlockIfBlocked() == 0)
        {
            // The rest waits for a reader to make room (CompletePipeWriteWaiters).
            int me = Process.GetCurrentId();
            pendingPipeWriteSlot[me] = slot;
            pendingPipeWriteBuf[me] = bufPtr + n;
            pendingPipeWriteLen[me] = len - n;
            pendingPipeWriteDone[me] = n;
            pendingPipeWriteIsChar[me] = 0;
            WaitQueue.Enqueue(WaitQueue.PIPE_WRITE_BASE + slot, me);
            return Process.Defer();
        }
        return n;
    }

    /// <summary>Bytes pid's blocked pipe write has already put in the pipe
    /// (VK_CANCEL: a signal then answers that count, not EINTR).</summary>
    public static int PipeWaitDone(int pid)
    {
        if (TtyWaitDone(pid) > 0)
            return TtyWaitDone(pid);
        if (SockWaitDone(pid) > 0)
            return SockWaitDone(pid);
        if (pid < 0 || pid >= Process.SLOT_LIMIT || pendingPipeWriteSlot[pid] < 0)
            return 0;
        return pendingPipeWriteDone[pid];
    }

    // (continuation redesign): the cross-address-space byte moves into/out
    // of a BLOCKED process's buffer (its own cr3 via Process.GetCr3(pid),
    // not the active one) are UserCopy.ReadByteFromProcess/
    // WriteByteToProcess - formerly ReadForeignByte/WriteForeignByte here.
    // They return -1 for an unmapped page (address space gone); callers
    // scrub dead pids out of the WaitQueue first (VFS.CloseAllForProcess),
    // so that is a defensive check, not a load-bearing one.

    /// <summary>
    /// (continuation redesign): runs at the event (data became available,
    /// or EOF), directly in the calling writer/closer's own context -
    /// replaces the old FlushPendingPipeOps re-invoke-from-SwitchTo design.
    /// Completes as many queued readers, in FIFO order, as the event
    /// allows - each one exactly once, via UserCopy.WriteByteToProcess against that
    /// reader's OWN cr3/bufPtr, so no CR3 switch is ever needed. A reader
    /// the event can't satisfy yet is left queued instead of being woken to
    /// re-race. isEof=1 (all writers closed, pipeCount permanently 0)
    /// completes every remaining waiter with 0 (EOF) instead of reading.
    ///
    /// (architecture note, deliberately not acted on now): this function,
    /// CompletePipeWriteWaiters, the UserCopy cross-process byte moves, and the
    /// pendingPipe* arrays are all Pipe-specific instances of a more
    /// general shape - WaitQueue + a "blocked operation" record (pid, fd,
    /// buffer, length, result) + a completion step that runs at the event
    /// in the triggering process's own context. Disk and Network I/O will
    /// eventually want the exact same shape once either becomes async
    /// (today neither blocks a process at all - Block.cs is purely
    /// synchronous, see WaitQueue.RESERVED_BASE's own comment reserving
    /// queue-ids for this). Generalizing now would mean designing that
    /// shared abstraction from a SINGLE real consumer (Pipe) with no
    /// second concrete case to validate it against - real risk of guessing
    /// the wrong shape - and would mean touching this exact completion
    /// logic, which was already carefully redesigned once (see this
    /// comment's own "replaces the old FlushPendingPipeOps" note above) to
    /// fix a recursive re-entry bug. Extract the shared framework when
    /// Disk or Network actually needs it, from two real cases, not one.
    /// </summary>
    private static void CompletePipeReadWaiters(int slot, int isEof)
    {
        while (WaitQueue.Count(WaitQueue.PIPE_READ_BASE + slot) > 0)
        {
            int pid = WaitQueue.MemberAt(WaitQueue.PIPE_READ_BASE + slot, 0);
            if (isEof == 0 && PipeTable[slot].pipeCount == 0)
                break;

            WaitQueue.Remove(WaitQueue.PIPE_READ_BASE + slot, pid);
            pendingPipeReadSlot[pid] = -1;

            if (isEof != 0 && PipeTable[slot].pipeCount == 0)
            {
                Process.SetSyscallReturn(pid, 0);
                Process.Wake(pid);
                continue;
            }

            long bufPtr = pendingPipeReadBuf[pid];
            int len = pendingPipeReadLen[pid];
            int n = PipeTable[slot].pipeCount;
            if (n > len)
                n = len;
            // Ring -> the waiter's buffer (its own address space, through
            // the kernel) in at most two runs, BEFORE the ring advances: a
            // copy that fails consumes nothing. It fails for a waiter the
            // kernel already took back (signal, death) - and for one still
            // waiting whose buffer is gone (another thread unmapped it):
            // that one is answered EFAULT, or it would wait for good, off
            // every queue. The answer is safe either way: the kernel refuses
            // it for a request it took back (FsReply: ESRCH).
            long ring = PipeTable[slot].pipeBuf;
            int tail = PipeTable[slot].pipeTail;
            int first = PIPE_CAP - tail;
            if (first > n)
                first = n;
            if (UserCopy.CopyToProcess(pid, bufPtr, ring + tail, first) != UserCopy.OK
                || UserCopy.CopyToProcess(pid, bufPtr + first, ring, n - first) != UserCopy.OK)
            {
                Process.SetSyscallReturn(pid, Capability.FailFor(pid, Capability.EFAULT));
                Process.Wake(pid);
                continue;
            }
            tail = tail + n;
            if (tail >= PIPE_CAP)
                tail = tail - PIPE_CAP;
            PipeTable[slot].pipeTail = tail;
            PipeTable[slot].pipeCount = PipeTable[slot].pipeCount - n;
            Process.SetSyscallReturn(pid, n);
            Process.Wake(pid);
        }
    }

    /// <summary>
    /// Symmetric with CompletePipeReadWaiters, for the write side - handles
    /// both bulk PipeWrite and single-byte PipeWriteChar waiters via
    /// pendingPipeWriteIsChar[pid]. isEpipe=1 (last reader closed) completes
    /// every remaining waiter with EPIPE via Capability.FailFor - NOT
    /// Capability.Fail, since Process.GetCurrentId() here is the closer/
    /// reader that triggered this, not the waiting pid.
    /// </summary>
    private static void CompletePipeWriteWaiters(int slot, int isEpipe)
    {
        while (WaitQueue.Count(WaitQueue.PIPE_WRITE_BASE + slot) > 0)
        {
            int pid = WaitQueue.MemberAt(WaitQueue.PIPE_WRITE_BASE + slot, 0);
            if (isEpipe == 0 && PIPE_CAP - PipeTable[slot].pipeCount <= 0)
                break;

            WaitQueue.Remove(WaitQueue.PIPE_WRITE_BASE + slot, pid);
            int isChar = pendingPipeWriteIsChar[pid];
            int wdone = pendingPipeWriteDone[pid];
            pendingPipeWriteSlot[pid] = -1;
            pendingPipeWriteCharSlot[pid] = -1;
            pendingPipeWriteDone[pid] = 0;

            if (isEpipe != 0 && isChar == 0 && wdone > 0)
            {
                // Part of this write is already in the pipe: that count is
                // the answer (POSIX), no EPIPE / SIGPIPE for it.
                Process.SetSyscallReturn(pid, wdone);
                Process.Wake(pid);
                continue;
            }

            if (isEpipe != 0)
            {
                // SIGPIPE: `pid` here is the BLOCKED WRITER (see this
                // function's own doc comment - GetCurrentId() is the
                // closer, not pid), so a default action goes through
                // DeliverSignalInternal's pid!=self branch (KillOne),
                // NOT self-ExitCurrent. Checked BEFORE delivering: only
                // the true SIG_DFL case actually terminates the writer -
                // SIG_IGN and a real handler both leave it alive and
                // still needing its normal EPIPE-returning wakeup below
                // (a real handler's own invocation delivers lazily later,
                // at its own resume choke point; SIG_IGN just means the
                // signal itself is a no-op, matching real POSIX). Only
                // skip the wakeup for true SIG_DFL, since SetSyscallReturn/
                // Wake on an already-STATE_DEAD pid would wrongly
                // re-enqueue a dead process into the scheduler.
                // Init is never killed (DeliverSignalInternal drops the
                // signal), so it must still get the EPIPE wakeup below.
                int wasDefault = 0;
                if (pid != Process.INIT_PID && Process.SignalTerminates(pid, Signal.SIGPIPE) != 0)
                    wasDefault = 1;
                Process.DeliverSignalInternal(pid, Signal.SIGPIPE);
                if (wasDefault != 0)
                    continue;
                int rc = Capability.FailFor(pid, Capability.EPIPE);
                Process.SetSyscallReturn(pid, rc);
                Process.Wake(pid);
                continue;
            }

            if (isChar != 0)
            {
                int ch = pendingPipeWriteCharVal[pid];
                int off = PipeTable[slot].pipeHead;
                long dest = PipeTable[slot].pipeBuf + off;
                long dal = dest & -4L;
                int dsh = (int)(dest & 3) * 8;
                int word = FsMem.ReadU32(dal);
                int mask = 255 << dsh;
                word = (word & ~mask) | ((ch & 255) << dsh);
                FsMem.WriteU32(dal, word);
                off = off + 1;
                if (off >= PIPE_CAP)
                    off = 0;
                PipeTable[slot].pipeHead = off;
                PipeTable[slot].pipeCount = PipeTable[slot].pipeCount + 1;
                Process.SetSyscallReturn(pid, 1);
                Process.Wake(pid);
                CompletePipeReadWaiters(slot, 0);
                continue;
            }

            long bufPtr = pendingPipeWriteBuf[pid];
            int len = pendingPipeWriteLen[pid];
            int space = PIPE_CAP - PipeTable[slot].pipeCount;
            int n = len;
            if (n > space)
                n = space;
            // The waiter's buffer -> ring in at most two runs; the ring only
            // advances once both copies succeeded (see the read side).
            long wring = PipeTable[slot].pipeBuf;
            int head = PipeTable[slot].pipeHead;
            int wfirst = PIPE_CAP - head;
            if (wfirst > n)
                wfirst = n;
            if (UserCopy.CopyFromProcess(pid, wring + head, bufPtr, wfirst) != UserCopy.OK
                || UserCopy.CopyFromProcess(pid, wring, bufPtr + wfirst, n - wfirst) != UserCopy.OK)
            {
                // as on the read side: answered, never left waiting - with
                // what it has written so far, or EFAULT if nothing (POSIX)
                if (wdone > 0)
                    Process.SetSyscallReturn(pid, wdone);
                else
                    Process.SetSyscallReturn(pid, Capability.FailFor(pid, Capability.EFAULT));
                Process.Wake(pid);
                continue;
            }
            head = head + n;
            if (head >= PIPE_CAP)
                head = head - PIPE_CAP;
            PipeTable[slot].pipeHead = head;
            PipeTable[slot].pipeCount = PipeTable[slot].pipeCount + n;
            if (n < len)
            {
                // Still more than fits: keep waiting with the rest (the pipe
                // is full now - nobody behind it can go either).
                pendingPipeWriteSlot[pid] = slot;
                pendingPipeWriteBuf[pid] = bufPtr + n;
                pendingPipeWriteLen[pid] = len - n;
                pendingPipeWriteDone[pid] = wdone + n;
                pendingPipeWriteIsChar[pid] = 0;
                WaitQueue.Enqueue(WaitQueue.PIPE_WRITE_BASE + slot, pid);
                CompletePipeReadWaiters(slot, 0);
                break;
            }
            Process.SetSyscallReturn(pid, wdone + n);
            Process.Wake(pid);
            CompletePipeReadWaiters(slot, 0);
        }
    }
}
