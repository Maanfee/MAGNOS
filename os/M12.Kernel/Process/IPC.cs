using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// IPC: multi-slot mailbox per process + named Ports.
/// </summary>
public static class IPC
{
    public const int QUEUE_DEPTH = 32;
    public const int MAX_PORTS = 64;   // the FS-stack servers hold several; 16 left too few (test portstress deadlocked), 32 too few once the USB volume's servers came (portstress code 17)

    // Shm.cs integration: WaitPort used to only ever be -1 ("blocked
    // on my own scalar mailbox") or >=0 (a real port id). A third blocked
    // reason - "my own shm mailbox" - needs its own sentinel distinct from
    // both, named explicitly (rather than another bare -2 literal) because
    // Send()'s fast path below MUST check WaitPort == WAIT_NONE exactly,
    // not just "< 0", now that a second negative value exists.
    private const int WAIT_NONE = -1;
    private const int WAIT_SHM = -2;

    // Explicit ownership (see Process.ProcessControlBlock's doc
    // comment for the same reasoning): the per-process mailbox
    // metadata and per-port metadata each become one record type instead of
    // several parallel int[] arrays apiece. The actual queue backing storage
    // (MailSender/MailData/PortSender/PortData) stays as flat arrays indexed
    // by a computed slot (pid*QUEUE_DEPTH+offset, or portId*QUEUE_DEPTH+
    // offset) - a genuinely different index space from "one record per
    // process/port", and the compiler's struct support is primitive-fields-
    // only anyway (no array-typed field), so a per-slot queue couldn't live
    // inside the record even if the indexing matched.
    private struct MailboxRecord
    {
        public int MailHead;
        public int MailTail;
        public int MailCount;
        public long RecvOutPtr;                  // user addresses: 64 bits (step 4.4)
        public int WaitPort;           // which port a BLOCKED process waits on (-1 = pid mailbox)
        public long PendingWritePtr;   // see the deferred-write doc comment below
        public int PendingWriteVal;

        // Shm.cs integration: a shm message carries three values
        // (sender/type/length) instead of Send's one, each needing the same
        // deferred-until-my-own-CR3 write PendingWritePtr/Val already solves
        // for the sender id - see FlushPendingSenderWrite, extended to flush
        // all three together. The mapped buffer's own VA does NOT need this
        // treatment (see Shm.MapInto's doc comment: AddressSpace.Map is
        // cross-CR3-safe) - it goes out through SetSyscallReturn instead,
        // exactly like the existing scalar `data` return value.
        public long PendingWriteTypePtr;
        public int PendingWriteTypeVal;
        public long PendingWriteLenPtr;
        public int PendingWriteLenVal;

        // This pid's own separate shm-message queue (parallel to
        // MailHead/Tail/Count above, which is scalar-Send-only) plus the
        // out-pointers RecvShm recorded right before it had to block -
        // needed only by SendShm's fast path (a queued/dequeue-driven
        // delivery already has these as RecvShm's own live locals).
        public int MailShmHead;
        public int MailShmTail;
        public int MailShmCount;
        public long ShmRecvSenderPtr;
        public long ShmRecvTypePtr;
        public long ShmRecvLenPtr;
    }

    private struct PortRecord
    {
        public int PortUsed;
        public int PortOwner;
        public int PortHead;
        public int PortTail;
        public int PortCount;
        public long PortRecvOutPtr;
        // Bumped on every PortCreate of this slot, never reset: part of the
        // handle userland holds (see PortHandle), so a handle to a port
        // whose owner died is rejected even after the slot is reused.
        public int PortGeneration;
        public int PortNoteMask;       // pending kernel notices (bit = kind, see PortNote)
    }

    // Port handle = slot | (generation & 0x3FF) << 6: 16 bits (userland
    // carries a port in the low 16 bits of a tagged word - service announce
    // tag<<24|port, Init's 0x4D12<<16|port map). 6 bits of slot (MAX_PORTS
    // == 64) + 10 bits of generation, and PortCreate hands slots out
    // round-robin (portNext): a stale handle (owner dead, slot reused) can
    // only match a live port again after 64 * 1024 = 65536 port creations.
    private const int PORT_SLOT_BITS = 6;
    private const int PORT_SLOT_MASK = 63;
    private const int PORT_GEN_MASK = 0x3FF;
    private static int portNext;

    private static int PortHandle(int id)
    {
        return id | ((PortTable[id].PortGeneration & PORT_GEN_MASK) << PORT_SLOT_BITS);
    }

    // Slot for a live port handle; -EINVAL (-1) for a malformed handle,
    // -2 for a free slot or a stale generation (caller fails ENOENT).
    // Caller holds interrupts off.
    private static int PortSlot(int handle)
    {
        if (handle < 0 || handle > 0xFFFF)
            return -1;
        int id = handle & PORT_SLOT_MASK;
        if (PortTable[id].PortUsed == 0)
            return -2;
        if ((PortTable[id].PortGeneration & PORT_GEN_MASK) != ((handle >> PORT_SLOT_BITS) & PORT_GEN_MASK))
            return -2;
        return id;
    }

    // ---- per-process mailbox (sys_send / sys_recv to pid) ----
    // Every sender id kept here (and in PendingWriteVal) is the sender's Pid:
    // it only ever goes out to user space (docs/EN/ProcessList.md step 3).
    private static int[] MailSender;
    private static int[] MailBirth;        // the sender's birth serial (Process.SenderNow), as each *Birth below
    private static int[] MailData;
    private static MailboxRecord[] MailboxTable;

    // ---- per-process shm-message mailbox (SendShm / RecvShm) -  ----
    private static int[] MailShmSender;
    private static int[] MailShmBirth;
    private static int[] MailShmType;
    private static int[] MailShmId;

    // ---- ports ----
    private static int[] PortSender;
    private static int[] PortBirth;
    private static int[] PortData;
    private static PortRecord[] PortTable;

    // Kernel notices (PortPost) that found the port's queue full: one
    // reserved slot per notice kind per port, outside QUEUE_DEPTH - kind 0 =
    // the owner's SVC_ALARM, kind id = service id's death. A queue that
    // ordinary senders filled can never cost a timeout or a death notice
    // (an RPC client blocked on that port would wait forever). A newer
    // notice of the same kind replaces a pending one: the older is stale
    // (another call's seq / an older instance) and counts as discarded.
    // PortRecv hands pending notices out before the queue.
    public const int NOTE_KINDS = M12.Abi.SyscallABI.SVC_COUNT;
    private static int[] PortNote;

    // A sender other than the port's owner (and the kernel) may hold at most
    // half of a port's queue: one flooding sender - e.g. one that guessed
    // the handle - cannot shut every other sender out (docs/EN/IPCContract.md).
    public const int PORT_SENDER_MAX = QUEUE_DEPTH / 2;

    private static int Popcount(int v)
    {
        int n = 0;
        while (v != 0)
        {
            v = v & (v - 1);
            n = n + 1;
        }
        return n;
    }

    // ---- deferred cross-address-space sender-id write ----
    // Send()/PortSend()'s fast path wakes an already-blocked target directly
    // instead of queueing, which is why it's fast - but that means it runs
    // with the SENDER's CR3 still loaded (a syscall only ever touches
    // whichever CR3 the calling process had; nothing switches it mid-syscall).
    // outSenderPtr/PortRecvOutPtr are pointers into the RECEIVER's own private
    // heap, not the sender's, so writing them here (Memory.WriteU32 is a raw
    // `mov [ptr], val` - correct only for identity-mapped/
    // kernel memory, not a specific process's user VA) would land in whatever
    // the sender happens to have mapped at that same virtual address - garbage
    // if it's mapped to something else, or an unmapped-page fault (e.g. a
    // service like ConsoleService that never touches its own heap at all,
    // producing exactly cr2==<receiver's first heap pointer>, HeapBase+8) if
    // it isn't mapped there yet. So the sender pid is only *recorded* here;
    // the actual write is flushed from Process.SwitchTo() once CR3 has
    // genuinely switched to the receiver - the same deferred-until-correct-
    // CR3 pattern already used for ReapPending() there.

    public static void Initialize()
    {
        MailboxTable = null;
        Grow(Process.SLOTS_AT_BOOT);
        int i = 0;

        PortTable = new PortRecord[MAX_PORTS];
        PortSender = new int[MAX_PORTS * QUEUE_DEPTH];
        PortBirth = new int[MAX_PORTS * QUEUE_DEPTH];
        PortData = new int[MAX_PORTS * QUEUE_DEPTH];
        PortNote = new int[MAX_PORTS * NOTE_KINDS];
        portNext = 0;

        i = 0;
        while (i < MAX_PORTS)
        {
            PortTable[i].PortGeneration = 0;
            PortTable[i].PortUsed = 0;
            PortTable[i].PortOwner = -1;
            PortTable[i].PortHead = 0;
            PortTable[i].PortTail = 0;
            PortTable[i].PortCount = 0;
            PortTable[i].PortRecvOutPtr = 0;
            PortTable[i].PortNoteMask = 0;
            i = i + 1;
        }

        Terminal.WriteLine("Ipc: multi-slot + ports ready");
    }

    /// <summary>The slots grew to n (Process.GrowSlots; at boot: from none): the
    /// mailboxes follow, the new ones empty. 1 = grown; 0 = no memory,
    /// nothing changed.</summary>
    public static int Grow(int n)
    {
        int old = 0;
        if (MailboxTable != null)
            old = MailboxTable.Length;
        int m = n * QUEUE_DEPTH;
        int[] nMailSender = Process.GrowInts(MailSender, m);
        int[] nMailBirth = Process.GrowInts(MailBirth, m);
        int[] nMailData = Process.GrowInts(MailData, m);
        int[] nMailShmSender = Process.GrowInts(MailShmSender, m);
        int[] nMailShmBirth = Process.GrowInts(MailShmBirth, m);
        int[] nMailShmType = Process.GrowInts(MailShmType, m);
        int[] nMailShmId = Process.GrowInts(MailShmId, m);
        MailboxRecord[] t = new MailboxRecord[n];
        if (t == null || nMailSender == null || nMailBirth == null || nMailData == null || nMailShmSender == null || nMailShmBirth == null || nMailShmType == null || nMailShmId == null)
            return 0;                       // no memory: every table as it was
        MailSender = nMailSender;
        MailBirth = nMailBirth;
        MailData = nMailData;
        MailShmSender = nMailShmSender;
        MailShmBirth = nMailShmBirth;
        MailShmType = nMailShmType;
        MailShmId = nMailShmId;
        int i = 0;
        while (i < n)
        {
            if (i < old)
            {
                t[i].MailHead = MailboxTable[i].MailHead;
                t[i].MailTail = MailboxTable[i].MailTail;
                t[i].MailCount = MailboxTable[i].MailCount;
                t[i].RecvOutPtr = MailboxTable[i].RecvOutPtr;
                t[i].WaitPort = MailboxTable[i].WaitPort;
                t[i].PendingWritePtr = MailboxTable[i].PendingWritePtr;
                t[i].PendingWriteVal = MailboxTable[i].PendingWriteVal;
                t[i].PendingWriteTypePtr = MailboxTable[i].PendingWriteTypePtr;
                t[i].PendingWriteTypeVal = MailboxTable[i].PendingWriteTypeVal;
                t[i].PendingWriteLenPtr = MailboxTable[i].PendingWriteLenPtr;
                t[i].PendingWriteLenVal = MailboxTable[i].PendingWriteLenVal;
                t[i].MailShmHead = MailboxTable[i].MailShmHead;
                t[i].MailShmTail = MailboxTable[i].MailShmTail;
                t[i].MailShmCount = MailboxTable[i].MailShmCount;
                t[i].ShmRecvSenderPtr = MailboxTable[i].ShmRecvSenderPtr;
                t[i].ShmRecvTypePtr = MailboxTable[i].ShmRecvTypePtr;
                t[i].ShmRecvLenPtr = MailboxTable[i].ShmRecvLenPtr;
            }
            else
                t[i].WaitPort = WAIT_NONE;       // the rest 0: an empty mailbox
            i = i + 1;
        }
        MailboxTable = t;
        return 1;
    }

    /// <summary>
    /// pid's blocked Recv/RecvShm/PortRecv is being aborted (Process.
    /// InterruptWait - a caught signal arrived). Clears only the receive
    /// wait itself; queued mail, owned ports and pending writes stay, the
    /// process lives on. A blocked receiver never has pending writes: those
    /// are only recorded when a delivery also wakes it.
    /// </summary>
    public static void CancelReceive(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        int flags = X64.SaveFlagsAndCli();
        MailboxTable[pid].WaitPort = WAIT_NONE;
        MailboxTable[pid].RecvOutPtr = 0;
        MailboxTable[pid].ShmRecvSenderPtr = 0;
        MailboxTable[pid].ShmRecvTypePtr = 0;
        MailboxTable[pid].ShmRecvLenPtr = 0;
        X64.RestoreFlags(flags);
    }

    /// <summary>
    /// A process is dying (called only from Process.RemoveFromAllWaitQueues).
    /// Drops everything IPC keeps per pid - receive wait state, deferred
    /// sender/type/len writes, queued mail - and releases the ports it owns,
    /// so none of it can reach a new process that later reuses this pid
    /// (a stale WaitPort let PortSend treat the new occupant as a blocked
    /// receiver: wrong wake-up, wrong return value, and a write to the old
    /// process's out-pointer inside the new process's memory).
    /// </summary>
    private static int pendingOverwrites;

    /// <summary>Sender writes replaced before they were flushed (NMI dump).</summary>
    public static int PendingOverwrites()
    {
        return pendingOverwrites;
    }

    /// <summary>Messages queued on port (the NMI dump - ProcessDiag), -1 none.</summary>
    public static int QueuedOn(int port)
    {
        if (PortTable == null || port < 0 || port >= PortTable.Length)
            return -1;
        return PortTable[port].PortCount;
    }

    public static void ForgetProcess(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        int flags = X64.SaveFlagsAndCli();
        msgDiscarded = msgDiscarded + MailboxTable[pid].MailCount + MailboxTable[pid].MailShmCount;
        MailboxTable[pid].MailHead = 0;
        MailboxTable[pid].MailTail = 0;
        MailboxTable[pid].MailCount = 0;
        MailboxTable[pid].RecvOutPtr = 0;
        MailboxTable[pid].WaitPort = WAIT_NONE;
        MailboxTable[pid].PendingWritePtr = 0;
        MailboxTable[pid].PendingWriteVal = 0;
        MailboxTable[pid].PendingWriteTypePtr = 0;
        MailboxTable[pid].PendingWriteTypeVal = 0;
        MailboxTable[pid].PendingWriteLenPtr = 0;
        MailboxTable[pid].PendingWriteLenVal = 0;
        MailboxTable[pid].MailShmHead = 0;
        MailboxTable[pid].MailShmTail = 0;
        MailboxTable[pid].MailShmCount = 0;
        MailboxTable[pid].ShmRecvSenderPtr = 0;
        MailboxTable[pid].ShmRecvTypePtr = 0;
        MailboxTable[pid].ShmRecvLenPtr = 0;
        int p = 0;
        while (p < MAX_PORTS)
        {
            if (PortTable[p].PortUsed != 0 && PortTable[p].PortOwner == pid)
            {
                msgDiscarded = msgDiscarded + PortTable[p].PortCount + Popcount(PortTable[p].PortNoteMask);
                PortTable[p].PortNoteMask = 0;
                PortTable[p].PortUsed = 0;
                PortTable[p].PortOwner = -1;
                PortTable[p].PortHead = 0;
                PortTable[p].PortTail = 0;
                PortTable[p].PortCount = 0;
                PortTable[p].PortRecvOutPtr = 0;
            }
            p = p + 1;
        }
        X64.RestoreFlags(flags);
    }

    // ========== process mailbox ==========

    public static int Send(int targetPid, int data)
    {
        int self = Process.GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (targetPid < 0 || targetPid >= Process.SlotCap)
            return Capability.Fail(Capability.EINVAL);

        int flags = X64.SaveFlagsAndCli();

        int st = Process.GetState(targetPid);
        if (st == Process.STATE_EMPTY || st == Process.STATE_DEAD)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.ESRCH);
        }

        // Fast path: target blocked on its pid-mailbox. : this must be an
        // exact match on WAIT_NONE now, not "< 0" - WAIT_SHM is also
        // negative (a process blocked in RecvShm), and delivering a plain
        // scalar Send() to a process actually waiting for a mapped shm
        // message would hand it a bogus `data` int instead of a real vaddr.
        // The target must be blocked IN Recv - WAIT_NONE alone is also the
        // default for a process blocked in Sleep/Wait/a pipe, which used to
        // swallow the message, overwrite that syscall's return value and
        // queue a sender write to a stale RecvOutPtr.
        if (st == Process.STATE_BLOCKED && MailboxTable[targetPid].WaitPort == WAIT_NONE
            && Process.GetWaitReason(targetPid) == Process.WAITREASON_IPCRECEIVE)
        {
            long outPtr = MailboxTable[targetPid].RecvOutPtr;
            if (outPtr != 0)
            {
                if (MailboxTable[targetPid].PendingWritePtr != 0)
                    pendingOverwrites = pendingOverwrites + 1;     // an unflushed sender write replaced (diagnostics)
                MailboxTable[targetPid].PendingWritePtr = outPtr;
                MailboxTable[targetPid].PendingWriteVal = Process.PidOfSlot(self);
            }
            Process.SetSyscallReturn(targetPid, data);
            // WaitQueue refactor: the WaitPort==WAIT_NONE check
            // above is still the real gate (unchanged) - WaitQueue is only
            // the wake mechanism now, not the condition.
            WaitQueue.WakeOne(WaitQueue.MAILBOX_RECV_BASE + targetPid);
            msgSent = msgSent + 1;
            msgDelivered = msgDelivered + 1;
            X64.RestoreFlags(flags);
            return 0;
        }

        if (MailboxTable[targetPid].MailCount >= QUEUE_DEPTH)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EAGAIN);
        }

        int slot = targetPid * QUEUE_DEPTH + MailboxTable[targetPid].MailTail;
        MailSender[slot] = Process.PidOfSlot(self);
        MailBirth[slot] = Process.BirthOfSlot(self);
        MailData[slot] = data;
        MailboxTable[targetPid].MailTail = (MailboxTable[targetPid].MailTail + 1) % QUEUE_DEPTH;
        MailboxTable[targetPid].MailCount = MailboxTable[targetPid].MailCount + 1;
        msgSent = msgSent + 1;
        X64.RestoreFlags(flags);
        Process.NotifyMessage(targetPid);   // a target waiting in NotifyWait(1)
        return 0;
    }

    /// <summary>Messages waiting in pid's mailbox (NotifyWait(1)).</summary>
    public static int MailCount(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        return MailboxTable[pid].MailCount;
    }

    /// <summary>flags RECV_NOWAIT: an empty mailbox is EAGAIN, never a block.</summary>
    public static int Recv(long outSenderPtr, int recvFlags)
    {
        int pid = Process.GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);

        int flags = X64.SaveFlagsAndCli();

        if (MailboxTable[pid].MailCount > 0)
        {
            int slot = pid * QUEUE_DEPTH + MailboxTable[pid].MailHead;
            int sender = MailSender[slot];
            int birth = MailBirth[slot];
            int data = MailData[slot];
            MailboxTable[pid].MailHead = (MailboxTable[pid].MailHead + 1) % QUEUE_DEPTH;
            MailboxTable[pid].MailCount = MailboxTable[pid].MailCount - 1;
            msgDelivered = msgDelivered + 1;
            X64.RestoreFlags(flags);
            sender = Process.SenderNow(sender, birth);
            if (outSenderPtr != 0)
                UserCopy.WriteU32ToUser(outSenderPtr, sender); // validated (ForWrite) at syscall entry
            return data;
        }

        if ((recvFlags & M12.Abi.SyscallABI.RECV_NOWAIT) != 0)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EAGAIN);
        }

        if (Process.WouldDeadlockIfBlocked() != 0)
        {
            X64.RestoreFlags(flags);
            Terminal.WriteLine("Ipc.Recv: would deadlock");
            return Capability.Fail(Capability.EAGAIN);
        }

        // Registration (RecvOutPtr/WaitPort/WaitQueue membership/BLOCKED
        // state) must all complete before releasing SlotIpc - otherwise a
        // concurrent Send() on another core could observe a half-blocked
        // receiver and wrongly take the slow/queued path (see SlotIpc's own
        // doc comment: that would hang this receiver forever). The lock is
        // only ever released right before SwitchToNext(), which does not
        // return until this process is rescheduled.
        MailboxTable[pid].RecvOutPtr = outSenderPtr;
        MailboxTable[pid].WaitPort = WAIT_NONE;
        WaitQueue.Enqueue(WaitQueue.MAILBOX_RECV_BASE + pid, pid);
        Process.BlockCurrent(Process.WAITREASON_IPCRECEIVE, 0);
        X64.RestoreFlags(flags);
        Process.SwitchToNext();
        return -1;
    }

    // ========== shm-message mailbox () ==========

    /// <summary>
    /// Send a message carrying a mapped shared-memory buffer, Mach-style:
    /// unlike SendShm's payload being a plain scalar, `shmId` (created via
    /// Shm.ShmCreate) is mapped directly into the target's own address
    /// space as part of delivery - the target's eventual RecvShm() gets
    /// back a usable pointer with no separate attach step.
    /// </summary>
    public static int SendShm(int targetPid, int type, int shmId)
    {
        int self = Process.GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (targetPid < 0 || targetPid >= Process.SlotCap)
            return Capability.Fail(Capability.EINVAL);

        // Real bug fix: shmId was never checked against the caller at all -
        // any process that knows/guesses a shmId (ids are just 0..MAX_SHM-1)
        // could make an arbitrary target attach an object it neither owns
        // nor was ever handed a reference to. Mach-style capability passing
        // requires HOLDING the capability (owner, or a live attach from a
        // prior SendShm/RecvShm) to forward it - just knowing its numeric
        // name isn't standing to use it. Checked before acquiring SlotIpc -
        // SHM.HasAccess is keyed by (self, shmId), unrelated to any state
        // this lock protects.
        if (SHM.HasAccess(self, shmId) == 0)
            return Capability.Fail(Capability.EPERM);

        int flags = X64.SaveFlagsAndCli();

        // Read under the lock, not before it - a stale unlocked read here
        // would reopen exactly the TOCTOU race this lock exists to close
        // (see SlotIpc's own doc comment).
        int st = Process.GetState(targetPid);
        if (st == Process.STATE_EMPTY || st == Process.STATE_DEAD)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.ESRCH);
        }

        // Fast path: target already blocked in its own RecvShm(). Mapping
        // happens right here, synchronously, regardless of whether
        // targetPid is scheduled at all - see SHM.MapInto's doc comment on
        // why AddressSpace.Map is safe to call against a foreign CR3. The
        // three scalar out-values (sender/type/length) still need the
        // deferred-until-real-CR3-switch write PendingWrite*/Val already
        // exists for - only the mapped buffer's own VA is safe to hand back
        // immediately, via SetSyscallReturn. SHM.cs itself still has no
        // locking of its own (a separate, still-open gap, out of scope
        // here) - calling SHM.MapInto/GetSize under SlotIpc introduces no
        // new deadlock risk since SHM never acquires any lock.
        if (st == Process.STATE_BLOCKED && MailboxTable[targetPid].WaitPort == WAIT_SHM
            && Process.GetWaitReason(targetPid) == Process.WAITREASON_SHMRECEIVE)
        {
            long targetCr3 = Process.GetCr3(targetPid);
            long vaddr = SHM.MapInto(shmId, targetPid, targetCr3);
            if (vaddr < 0)
            {
                X64.RestoreFlags(flags);
                return Capability.Fail(Capability.ENOMEM);
            }

            long senderPtr = MailboxTable[targetPid].ShmRecvSenderPtr;
            if (senderPtr != 0)
            {
                if (MailboxTable[targetPid].PendingWritePtr != 0)
                    pendingOverwrites = pendingOverwrites + 1;     // an unflushed sender write replaced (diagnostics)
                MailboxTable[targetPid].PendingWritePtr = senderPtr;
                MailboxTable[targetPid].PendingWriteVal = Process.PidOfSlot(self);
            }
            long typePtr = MailboxTable[targetPid].ShmRecvTypePtr;
            if (typePtr != 0)
            {
                MailboxTable[targetPid].PendingWriteTypePtr = typePtr;
                MailboxTable[targetPid].PendingWriteTypeVal = type;
            }
            long lenPtr = MailboxTable[targetPid].ShmRecvLenPtr;
            if (lenPtr != 0)
            {
                MailboxTable[targetPid].PendingWriteLenPtr = lenPtr;
                MailboxTable[targetPid].PendingWriteLenVal = SHM.GetSize(shmId);
            }

            Process.SetSyscallReturn(targetPid, vaddr);
            MailboxTable[targetPid].WaitPort = WAIT_NONE;
            // WaitQueue refactor: WaitPort==WAIT_SHM above is still
            // the real gate (unchanged) - WaitQueue is only the wake
            // mechanism now, not the condition.
            WaitQueue.WakeOne(WaitQueue.SHM_RECV_BASE + targetPid);
            msgSent = msgSent + 1;
            msgDelivered = msgDelivered + 1;
            X64.RestoreFlags(flags);
            return 0;
        }

        if (MailboxTable[targetPid].MailShmCount >= QUEUE_DEPTH)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EAGAIN);
        }

        int slot = targetPid * QUEUE_DEPTH + MailboxTable[targetPid].MailShmTail;
        MailShmSender[slot] = Process.PidOfSlot(self);
        MailShmBirth[slot] = Process.BirthOfSlot(self);
        MailShmType[slot] = type;
        MailShmId[slot] = shmId;
        MailboxTable[targetPid].MailShmTail = (MailboxTable[targetPid].MailShmTail + 1) % QUEUE_DEPTH;
        MailboxTable[targetPid].MailShmCount = MailboxTable[targetPid].MailShmCount + 1;
        msgSent = msgSent + 1;
        X64.RestoreFlags(flags);
        return 0;
    }

    /// <summary>
    /// SYS_RECV_SHM_FROM: the oldest pending shm-message sent by Pid `from`
    /// (still the same process: SenderNow), mapped as SYS_RECV_SHM maps it;
    /// the caller's other pending shm-messages stay queued, in their order.
    /// Never blocks: EAGAIN when `from` has none pending. What an RPC client
    /// (its own channel, sent to itself: RPCClient.Channel) and a server (the
    /// shm a client sent before its HELLO: RPCServer.Hello) need - SYS_RECV_SHM
    /// takes whichever came first, and with another sender's queued ahead of
    /// it took THAT one: the server then served on a client's shm as its own
    /// channel and dropped the client's HELLO (BLOCK.ELF waited 11 s for the
    /// AHCI server at boot on 2 CPUs).
    /// </summary>
    public static long RecvShmFrom(int from, long outTypePtr, long outLenPtr)
    {
        int pid = Process.GetCurrentId();
        if (pid < 0 || from <= 0)
            return Capability.Fail(Capability.EINVAL);
        if (outTypePtr != 0 && UserAccess.IsValidUserBufferForWrite(outTypePtr, 4) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (outLenPtr != 0 && UserAccess.IsValidUserBufferForWrite(outLenPtr, 4) == 0)
            return Capability.Fail(Capability.EFAULT);

        // One pass over the queue, compacting it: the first message of `from`
        // is taken; one whose sender is gone (exited, or its Pid reused) is
        // dropped - nobody takes it by sender any more (a client killed between
        // its shm and its HELLO), and left there such messages would fill the
        // queue for good (SYS_SEND_SHM EAGAIN: no client could connect); every
        // other message stays, in its order.
        int flags = X64.SaveFlagsAndCli();
        int n = MailboxTable[pid].MailShmCount;
        int head = MailboxTable[pid].MailShmHead;
        int found = 0;
        int type = 0;
        int shmId = 0;
        int kept = 0;
        int k = 0;
        while (k < n)
        {
            int src = pid * QUEUE_DEPTH + (head + k) % QUEUE_DEPTH;
            int sender = Process.SenderNow(MailShmSender[src], MailShmBirth[src]);
            if (sender <= 0 || Process.FindByPid(sender) < 0)
                msgDiscarded = msgDiscarded + 1;       // (IPC.Verify: sent = delivered + queued + discarded)
            else if (found == 0 && sender == from)
            {
                found = 1;
                type = MailShmType[src];
                shmId = MailShmId[src];
            }
            else
            {
                int dst = pid * QUEUE_DEPTH + (head + kept) % QUEUE_DEPTH;
                MailShmSender[dst] = MailShmSender[src];
                MailShmBirth[dst] = MailShmBirth[src];
                MailShmType[dst] = MailShmType[src];
                MailShmId[dst] = MailShmId[src];
                kept = kept + 1;
            }
            k = k + 1;
        }
        MailboxTable[pid].MailShmTail = (head + kept) % QUEUE_DEPTH;
        MailboxTable[pid].MailShmCount = kept;
        if (found == 0)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EAGAIN);
        }
        msgDelivered = msgDelivered + 1;
        X64.RestoreFlags(flags);

        long vaddr = SHM.MapInto(shmId, pid, Process.GetCurrentCr3());
        if (vaddr < 0)
            return Capability.Fail(Capability.ENOENT);
        if (outTypePtr != 0)
            UserCopy.WriteU32ToUser(outTypePtr, type);
        if (outLenPtr != 0)
            UserCopy.WriteU32ToUser(outLenPtr, SHM.GetSize(shmId));
        return vaddr;
    }

    /// <summary>
    /// Receive a shm-message: writes sender/type/length through the given
    /// (optional - 0 skips) out-pointers, returns the already-mapped buffer
    /// VA (or -1/errno). No separate "map" syscall needed - see SendShm.
    /// </summary>
    public static long RecvShm(long outSenderPtr, long outTypePtr, long outLenPtr)
    {
        int pid = Process.GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);

        // SYS_RECV_SHM has three independent pointer args, and
        // Syscall.cs's dispatcher-level check only ever covers one - so,
        // like every other multi/handler-specific pointer syscall in this
        // codebase (SYS_OPEN, SYS_MKDIR, ...), this validates its own.
        if (outSenderPtr != 0 && UserAccess.IsValidUserBufferForWrite(outSenderPtr, 4) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (outTypePtr != 0 && UserAccess.IsValidUserBufferForWrite(outTypePtr, 4) == 0)
            return Capability.Fail(Capability.EFAULT);
        if (outLenPtr != 0 && UserAccess.IsValidUserBufferForWrite(outLenPtr, 4) == 0)
            return Capability.Fail(Capability.EFAULT);

        int flags = X64.SaveFlagsAndCli();

        if (MailboxTable[pid].MailShmCount > 0)
        {
            int slot = pid * QUEUE_DEPTH + MailboxTable[pid].MailShmHead;
            int sender = Process.SenderNow(MailShmSender[slot], MailShmBirth[slot]);
            int type = MailShmType[slot];
            int shmId = MailShmId[slot];
            MailboxTable[pid].MailShmHead = (MailboxTable[pid].MailShmHead + 1) % QUEUE_DEPTH;
            MailboxTable[pid].MailShmCount = MailboxTable[pid].MailShmCount - 1;
            msgDelivered = msgDelivered + 1;
            X64.RestoreFlags(flags);

            // Running as pid itself, under pid's own CR3 already - safe to
            // map and write out-pointers directly, no deferral needed. Slot
            // already drained above, so this doesn't need to stay under
            // SlotIpc (SHM.cs has no lock of its own to conflict with).
            long vaddr = SHM.MapInto(shmId, pid, Process.GetCurrentCr3());
            if (vaddr < 0)
                return Capability.Fail(Capability.ENOENT);
            if (outSenderPtr != 0)
                UserCopy.WriteU32ToUser(outSenderPtr, sender); // validated (ForWrite) at syscall entry
            if (outTypePtr != 0)
                UserCopy.WriteU32ToUser(outTypePtr, type);
            if (outLenPtr != 0)
                UserCopy.WriteU32ToUser(outLenPtr, SHM.GetSize(shmId));
            return vaddr;
        }

        if (Process.WouldDeadlockIfBlocked() != 0)
        {
            X64.RestoreFlags(flags);
            Terminal.WriteLine("Ipc.RecvShm: would deadlock");
            return Capability.Fail(Capability.EAGAIN);
        }

        MailboxTable[pid].ShmRecvSenderPtr = outSenderPtr;
        MailboxTable[pid].ShmRecvTypePtr = outTypePtr;
        MailboxTable[pid].ShmRecvLenPtr = outLenPtr;
        MailboxTable[pid].WaitPort = WAIT_SHM;
        WaitQueue.Enqueue(WaitQueue.SHM_RECV_BASE + pid, pid);
        Process.BlockCurrent(Process.WAITREASON_SHMRECEIVE, 0);
        X64.RestoreFlags(flags);
        Process.SwitchToNext();
        return -1;
    }

    // ========== ports ==========

    /// <summary>
    /// Create a port owned by the current process. Returns port id or -1.
    /// </summary>
    public static int PortCreate()
    {
        int self = Process.GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);

        int flags = X64.SaveFlagsAndCli();
        // Round-robin from portNext (not lowest-free): see PortHandle.
        int k = 0;
        while (k < MAX_PORTS)
        {
            int id = (portNext + k) % MAX_PORTS;
            if (PortTable[id].PortUsed == 0)
            {
                PortTable[id].PortUsed = 1;
                PortTable[id].PortOwner = self;
                PortTable[id].PortHead = 0;
                PortTable[id].PortTail = 0;
                PortTable[id].PortCount = 0;
                PortTable[id].PortRecvOutPtr = 0;
                PortTable[id].PortNoteMask = 0;
                PortTable[id].PortGeneration = PortTable[id].PortGeneration + 1;
                portNext = (id + 1) % MAX_PORTS;
                int h = PortHandle(id);
                X64.RestoreFlags(flags);
                return h;
            }
            k = k + 1;
        }
        X64.RestoreFlags(flags);
        return Capability.Fail(Capability.ENOMEM);
    }

    /// <summary>
    /// Send data to a port (any process may send).
    /// </summary>
    public static int PortSend(int handle, int data)
    {
        int self = Process.GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);

        int flags = X64.SaveFlagsAndCli();

        // Handle -> slot: a free slot or a stale generation (the port's
        // owner died, maybe the slot is someone else's port now) is ENOENT
        // - never delivery to whoever owns the slot today.
        int portId = PortSlot(handle);
        if (portId < 0)
        {
            X64.RestoreFlags(flags);
            if (portId == -1)
                return Capability.Fail(Capability.EINVAL);
            return Capability.Fail(Capability.ENOENT);
        }

        // A handle names a port, it is not a permission (16 bits: it can be
        // guessed). The ports of system servers - the FS stack's service
        // and RPC reply ports - only ever talk to each other, so only a
        // system server may send to one: no ordinary process can flood a
        // service's queue (or a client's reply port, which would cost a
        // reply and an RPC timeout) by knowing or guessing its handle.
        int owner = PortTable[portId].PortOwner;
        if (owner >= 0 && owner != self && Process.IsSystemServer(owner) != 0 && Process.IsSystemServer(self) == 0)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EPERM);
        }

        // Wake owner if blocked on this port
        if (owner >= 0)
        {
            int st = Process.GetState(owner);
            if (st == Process.STATE_BLOCKED && MailboxTable[owner].WaitPort == portId
                && Process.GetWaitReason(owner) == Process.WAITREASON_PORTRECEIVE)
            {
                long outPtr = PortTable[portId].PortRecvOutPtr;
                if (outPtr != 0)
                {
                    if (MailboxTable[owner].PendingWritePtr != 0)
                        pendingOverwrites = pendingOverwrites + 1;     // an unflushed sender write replaced (diagnostics)
                    MailboxTable[owner].PendingWritePtr = outPtr;
                    MailboxTable[owner].PendingWriteVal = Process.PidOfSlot(self);
                }
                Process.SetSyscallReturn(owner, data);
                MailboxTable[owner].WaitPort = WAIT_NONE;
                // WaitQueue refactor: WaitPort==portId above is
                // still the real gate (unchanged) - WaitQueue is only the
                // wake mechanism now, not the condition. Keyed by port id,
                // not pid - future-proofs a multi-listener port with no
                // storage change if "only PortOwner may PortRecv" is ever
                // relaxed.
                sendWoke = sendWoke + 1;
                WaitQueue.WakeOne(WaitQueue.PORT_RECV_BASE + portId);
                msgSent = msgSent + 1;
                msgDelivered = msgDelivered + 1;
                X64.RestoreFlags(flags);
                return 0;
            }
        }

        if (PortTable[portId].PortCount >= QUEUE_DEPTH)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EAGAIN);
        }
        // fair share: another sender keeps room for everyone else
        if (self != owner && PortTable[portId].PortCount >= PORT_SENDER_MAX && QueuedFrom(portId, Process.PidOfSlot(self)) >= PORT_SENDER_MAX)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EAGAIN);
        }

        int slot = portId * QUEUE_DEPTH + PortTable[portId].PortTail;
        PortSender[slot] = Process.PidOfSlot(self);
        PortBirth[slot] = Process.BirthOfSlot(self);
        PortData[slot] = data;
        PortTable[portId].PortTail = (PortTable[portId].PortTail + 1) % QUEUE_DEPTH;
        sendQueued = sendQueued + 1;
        PortTable[portId].PortCount = PortTable[portId].PortCount + 1;
        msgSent = msgSent + 1;
        X64.RestoreFlags(flags);
        Process.NotifyPort(owner);              // an owner waiting in NotifyWait(2)
        return 0;
    }

    /// <summary>1 iff a message or a kernel notice waits in one of pid's
    /// ports (NotifyWait(2)).</summary>
    public static int PortsWaiting(int pid)
    {
        if (PortTable == null)
            return 0;
        int flags = X64.SaveFlagsAndCli();
        int r = 0;
        int p = 0;
        while (p < MAX_PORTS && r == 0)
        {
            if (PortTable[p].PortOwner == pid && (PortTable[p].PortCount > 0 || PortTable[p].PortNoteMask != 0))
                r = 1;
            p = p + 1;
        }
        X64.RestoreFlags(flags);
        return r;
    }

    // Messages from `sender` queued in port portId (interrupts off).
    private static int QueuedFrom(int portId, int sender)
    {
        int n = 0;
        int i = 0;
        int at = PortTable[portId].PortHead;
        while (i < PortTable[portId].PortCount)
        {
            if (PortSender[portId * QUEUE_DEPTH + at] == sender)
                n = n + 1;
            at = (at + 1) % QUEUE_DEPTH;
            i = i + 1;
        }
        return n;
    }

    /// <summary>Owner pid of a live port handle (stale/free/invalid: -1).
    /// SYS_SERVICE uses it: a port handed to the registry must be the
    /// caller's own - otherwise SVC_WATCH/SVC_ALARM would let one process
    /// make the kernel post forged notices into another's port.</summary>
    public static int PortOwnerOf(int handle)
    {
        int flags = X64.SaveFlagsAndCli();
        int portId = PortSlot(handle);
        int owner = -1;
        if (portId >= 0)
            owner = PortTable[portId].PortOwner;
        X64.RestoreFlags(flags);
        return owner;
    }

    /// <summary>
    /// A message from the kernel itself (sender 0 - pid 0 is never a
    /// process): SYS_SERVICE's death notices and alarms. Same delivery as
    /// PortSend, but safe from the timer IRQ and from another process's
    /// teardown: it never touches the current process (no errno). `kind`
    /// (0 = alarm, a service id = that service's death) names the reserved
    /// notice slot used when the queue is full (see PortNote): a notice to a
    /// live port is never lost. 0, or -1 only when the port is gone (its
    /// owner died / it was never valid - nobody is left to tell).
    /// </summary>
    public static int PortPost(int handle, int data, int kind)
    {
        int flags = X64.SaveFlagsAndCli();
        int portId = PortSlot(handle);
        if (portId < 0)
        {
            X64.RestoreFlags(flags);
            return -1;
        }
        int owner = PortTable[portId].PortOwner;
        if (owner >= 0)
        {
            int st = Process.GetState(owner);
            if (st == Process.STATE_BLOCKED && MailboxTable[owner].WaitPort == portId
                && Process.GetWaitReason(owner) == Process.WAITREASON_PORTRECEIVE)
            {
                long outPtr = PortTable[portId].PortRecvOutPtr;
                if (outPtr != 0)
                {
                    if (MailboxTable[owner].PendingWritePtr != 0)
                        pendingOverwrites = pendingOverwrites + 1;     // an unflushed sender write replaced (diagnostics)
                    MailboxTable[owner].PendingWritePtr = outPtr;
                    MailboxTable[owner].PendingWriteVal = 0;
                }
                Process.SetSyscallReturn(owner, data);
                MailboxTable[owner].WaitPort = WAIT_NONE;
                WaitQueue.WakeOne(WaitQueue.PORT_RECV_BASE + portId);
                msgSent = msgSent + 1;
                msgDelivered = msgDelivered + 1;
                X64.RestoreFlags(flags);
                return 0;
            }
        }
        if (PortTable[portId].PortCount >= QUEUE_DEPTH)
        {
            if (kind < 0 || kind >= NOTE_KINDS)
            {
                X64.RestoreFlags(flags);
                return -1;
            }
            int bit = 1 << kind;
            if ((PortTable[portId].PortNoteMask & bit) != 0)
                msgDiscarded = msgDiscarded + 1;      // the stale notice it replaces
            PortNote[portId * NOTE_KINDS + kind] = data;
            PortTable[portId].PortNoteMask = PortTable[portId].PortNoteMask | bit;
            msgSent = msgSent + 1;
            X64.RestoreFlags(flags);
            Process.NotifyPort(owner);
            return 0;
        }
        int slot = portId * QUEUE_DEPTH + PortTable[portId].PortTail;
        PortSender[slot] = 0;
        PortBirth[slot] = 0;
        PortData[slot] = data;
        PortTable[portId].PortTail = (PortTable[portId].PortTail + 1) % QUEUE_DEPTH;
        PortTable[portId].PortCount = PortTable[portId].PortCount + 1;
        msgSent = msgSent + 1;
        X64.RestoreFlags(flags);
        Process.NotifyPort(owner);
        return 0;
    }

    /// <summary>
    /// SYS_PORT_CALL / SYS_PORT_REPLY_RECV: one half of an RPC in one kernel
    /// entry - PortSend(sendHandle, data), then PortRecv(recvHandle,
    /// outSenderPtr) (it may block: SwitchToNext, the result set by the
    /// waker as for PortRecv). A synchronous RPC almost always finds its
    /// receiver waiting and then waits itself (`test bkltop`: 99.8% of
    /// sends woke one, 99.8% of receives blocked), so the two halves are
    /// one syscall and one hold of the big kernel lock instead of two.
    /// bestEffort 0 (a client's call): a failed send is the result, nothing
    /// is received. 1 (a server's reply, then its next request): the reply
    /// is sent if it can be, the receive happens anyway.
    /// </summary>
    public static int PortCall(int sendHandle, int data, int recvHandle, long outSenderPtr, int bestEffort)
    {
        int r = PortSend(sendHandle, data);
        if (r != 0 && bestEffort == 0)
            return r;                           // (errno: PortSend's)
        portCalls = portCalls + 1;
        return PortRecv(recvHandle, outSenderPtr);
    }

    private static int portCalls;               // combined calls (PI_SMP 146)

    public static int PortCalls()
    {
        return portCalls;
    }

    /// <summary>
    /// Receive from a port (only owner). Blocks if empty - unless the handle
    /// carries PORT_RECV_NOWAIT: then an empty port is EAGAIN.
    /// </summary>
    public static int PortRecv(int handle, long outSenderPtr)
    {
        int pid = Process.GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        int noWait = handle & M12.Abi.SyscallABI.PORT_RECV_NOWAIT;
        if (handle > 0)
            handle = handle & ~M12.Abi.SyscallABI.PORT_RECV_NOWAIT;

        int flags = X64.SaveFlagsAndCli();

        int portId = PortSlot(handle);
        if (portId < 0)
        {
            X64.RestoreFlags(flags);
            if (portId == -1)
                return Capability.Fail(Capability.EINVAL);
            return Capability.Fail(Capability.ENOENT);
        }
        if (PortTable[portId].PortOwner != pid)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EPERM);
        }

        int notes = PortTable[portId].PortNoteMask;
        if (notes != 0)
        {
            int k = 0;
            while ((notes & (1 << k)) == 0)
                k = k + 1;
            int note = PortNote[portId * NOTE_KINDS + k];
            PortTable[portId].PortNoteMask = notes & ~(1 << k);
            msgDelivered = msgDelivered + 1;
            X64.RestoreFlags(flags);
            if (outSenderPtr != 0)
                UserCopy.WriteU32ToUser(outSenderPtr, 0);     // the kernel
            return note;
        }

        if (PortTable[portId].PortCount > 0)
        {
            int slot = portId * QUEUE_DEPTH + PortTable[portId].PortHead;
            int sender = PortSender[slot];
            int birth = PortBirth[slot];
            int data = PortData[slot];
            PortTable[portId].PortHead = (PortTable[portId].PortHead + 1) % QUEUE_DEPTH;
            recvReady = recvReady + 1;
            PortTable[portId].PortCount = PortTable[portId].PortCount - 1;
            msgDelivered = msgDelivered + 1;
            X64.RestoreFlags(flags);
            sender = Process.SenderNow(sender, birth);
            if (outSenderPtr != 0)
                UserCopy.WriteU32ToUser(outSenderPtr, sender); // validated (ForWrite) at syscall entry
            return data;
        }

        if (noWait != 0)
        {
            X64.RestoreFlags(flags);
            return Capability.Fail(Capability.EAGAIN);
        }

        if (Process.WouldDeadlockIfBlocked() != 0)
        {
            X64.RestoreFlags(flags);
            Terminal.WriteLine("Ipc.PortRecv: would deadlock");
            return Capability.Fail(Capability.EAGAIN);
        }

        // Same atomicity requirement as Recv() above - registration must
        // fully complete before releasing SlotIpc, or a concurrent
        // PortSend() could observe a half-blocked owner and wrongly queue
        // instead of fast-path-waking (see SlotIpc's own doc comment).
        recvBlocked = recvBlocked + 1;
        PortTable[portId].PortRecvOutPtr = outSenderPtr;
        MailboxTable[pid].WaitPort = portId;
        WaitQueue.Enqueue(WaitQueue.PORT_RECV_BASE + portId, pid);
        Process.BlockCurrent(Process.WAITREASON_PORTRECEIVE, portId);
        X64.RestoreFlags(flags);
        Process.SwitchToNext();
        return -1;
    }

    /// <summary>
    /// Called from Process.SwitchTo() right after CR3 has switched to `pid`,
    /// i.e. the only point where a write to pid's own outSenderPtr is
    /// actually valid. No-op if nothing is pending (the common case).
    /// </summary>
    // ---- invariants (IPC.Verify, run by Process.CheckWaitInvariants) ----
    // Every accepted message (Send / SendShm / PortSend returning 0) is
    // counted once in msgSent, and ends exactly once in msgDelivered (a
    // receiver got it - directly through a fast-path wake, or dequeued),
    // still queued, or msgDiscarded (its receiver died / its port went away).
    // `test bkltop`'s follow-up (PI_SMP 142..145): how many port sends
    // woke a waiting receiver / only queued, how many receives found a
    // message ready / blocked - the share a lock-free path could take
    private static int sendWoke, sendQueued, recvReady, recvBlocked;

    public static int PathInfo(int what)
    {
        if (what == 142) return sendWoke;
        if (what == 143) return sendQueued;
        if (what == 144) return recvReady;
        return recvBlocked;
    }

    private static int msgSent;
    private static int msgDelivered;
    private static int msgDiscarded;

    public static int MessagesSent()
    {
        return msgSent;
    }

    public static int MessagesDelivered()
    {
        return msgDelivered;
    }

    /// <summary>
    /// IPC invariants, against the PCB states; returns violations:
    ///   I1 sent == delivered + queued + discarded (exactly-once delivery)
    ///   I2 every queue: 0 <= count <= depth, tail - head == count (mod depth)
    ///   I3 a receiver blocked in Recv/RecvShm/PortRecv has nothing queued
    ///      for it (a queued message plus a waiting receiver is a lost wake)
    ///      and waits on exactly its own object (WaitPort matches)
    ///   I4 a pending sender write (the sender pid for a woken receiver's
    ///      out-pointer) only exists for a receiver that is no longer blocked
    ///   I5 WaitPort set => the process is blocked in a receive
    /// </summary>
    public static int Verify()
    {
        int flags = X64.SaveFlagsAndCli();
        int bad = 0;
        int queued = 0;
        int pid = 0;
        while (pid < Process.SlotCap)
        {
            int c = MailboxTable[pid].MailCount;
            int cs = MailboxTable[pid].MailShmCount;
            queued = queued + c + cs;
            if (c < 0 || c > QUEUE_DEPTH || (MailboxTable[pid].MailTail - MailboxTable[pid].MailHead - c) % QUEUE_DEPTH != 0)
                bad = bad + Process.IpcViolation(2, pid, c);
            if (cs < 0 || cs > QUEUE_DEPTH || (MailboxTable[pid].MailShmTail - MailboxTable[pid].MailShmHead - cs) % QUEUE_DEPTH != 0)
                bad = bad + Process.IpcViolation(2, pid, cs);
            int reason = Process.GetWaitReason(pid);
            int wp = MailboxTable[pid].WaitPort;
            if (reason == Process.WAITREASON_IPCRECEIVE && (c != 0 || wp != WAIT_NONE))
                bad = bad + Process.IpcViolation(3, pid, c);
            if (reason == Process.WAITREASON_SHMRECEIVE && (cs != 0 || wp != WAIT_SHM))
                bad = bad + Process.IpcViolation(3, pid, cs);
            if (reason == Process.WAITREASON_PORTRECEIVE)
            {
                if (wp < 0 || wp >= MAX_PORTS || PortTable[wp].PortUsed == 0 || PortTable[wp].PortOwner != pid
                    || PortTable[wp].PortCount != 0 || PortTable[wp].PortNoteMask != 0)
                    bad = bad + Process.IpcViolation(3, pid, wp);
            }
            if (MailboxTable[pid].PendingWritePtr != 0 && Process.GetState(pid) == Process.STATE_BLOCKED)
                bad = bad + Process.IpcViolation(4, pid, 0);
            if (wp != WAIT_NONE && reason != Process.WAITREASON_PORTRECEIVE && reason != Process.WAITREASON_SHMRECEIVE)
                bad = bad + Process.IpcViolation(5, pid, wp);
            pid = pid + 1;
        }
        int p = 0;
        while (p < MAX_PORTS)
        {
            if (PortTable[p].PortUsed != 0)
            {
                int pc = PortTable[p].PortCount;
                queued = queued + pc + Popcount(PortTable[p].PortNoteMask);
                if (pc < 0 || pc > QUEUE_DEPTH || (PortTable[p].PortTail - PortTable[p].PortHead - pc) % QUEUE_DEPTH != 0)
                    bad = bad + Process.IpcViolation(2, -1, p);
            }
            p = p + 1;
        }
        if (msgSent != msgDelivered + queued + msgDiscarded)
            bad = bad + Process.IpcViolation(1, -1, msgSent - msgDelivered - queued - msgDiscarded);
        X64.RestoreFlags(flags);
        return bad;
    }

    /// <summary>Process.Register gave Pid pid to a new process: a sender id
    /// still waiting to be written to a receiver (a direct delivery to one
    /// that has not run since - PendingWriteVal) that is this Pid named the
    /// old process; it becomes -1, as Process.SenderNow does for a queued
    /// message. Done here, when the Pid is taken, so the write itself (in
    /// SwitchTo) needs no lookup and no lock. 0 (the kernel) is no Pid.</summary>
    public static void PidTaken(int pid)
    {
        if (MailboxTable == null || pid <= 0)
            return;
        int flags = X64.SaveFlagsAndCli();
        int s = 0;
        while (s < Process.SlotCap && s < MailboxTable.Length)
        {
            if (MailboxTable[s].PendingWritePtr != 0 && MailboxTable[s].PendingWriteVal == pid)
            {
                MailboxTable[s].PendingWriteVal = -1;
                pendingReused = pendingReused + 1;
            }
            s = s + 1;
        }
        X64.RestoreFlags(flags);
    }

    private static int pendingReused;

    /// <summary>PI_PROC 13 (`test ipccontract`): the state a direct delivery
    /// from senderPid leaves in pid's mailbox (pid blocked, not run since) -
    /// the sender id waiting for SwitchTo to write it at ptr, in pid's own
    /// address space (checked there, at the write). 0, or EFAULT.</summary>
    public static int TestPendingSender(int pid, long ptr, int senderPid)
    {
        if (pid < 0 || pid >= Process.SlotCap || ptr == 0)
            return Capability.Fail(Capability.EFAULT);
        int flags = X64.SaveFlagsAndCli();
        MailboxTable[pid].PendingWritePtr = ptr;
        MailboxTable[pid].PendingWriteVal = senderPid;
        X64.RestoreFlags(flags);
        return 0;
    }

    /// <summary>Sender ids of direct deliveries turned -1 by PidTaken (diagnostics).</summary>
    public static int PendingSendersReused() { return pendingReused; }

    public static void FlushPendingSenderWrite(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        long ptr = MailboxTable[pid].PendingWritePtr;
        if (ptr != 0)
        {
            // SwitchTo has set pid current and loaded its CR3, so the
            // current-process UserCopy check walks pid's own tables.
            UserCopy.WriteU32ToUser(ptr, MailboxTable[pid].PendingWriteVal);
            MailboxTable[pid].PendingWritePtr = 0;
        }

        // SendShm's fast path may also have queued a type/length write
        // for this same pid alongside (or instead of) the sender write above
        // - same reasoning, same CR3 requirement, just two more scalars.
        long typePtr = MailboxTable[pid].PendingWriteTypePtr;
        if (typePtr != 0)
        {
            UserCopy.WriteU32ToUser(typePtr, MailboxTable[pid].PendingWriteTypeVal);
            MailboxTable[pid].PendingWriteTypePtr = 0;
        }
        long lenPtr = MailboxTable[pid].PendingWriteLenPtr;
        if (lenPtr != 0)
        {
            UserCopy.WriteU32ToUser(lenPtr, MailboxTable[pid].PendingWriteLenVal);
            MailboxTable[pid].PendingWriteLenPtr = 0;
        }
    }
}