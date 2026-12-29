// Shared Memory
namespace M12.Kernel;

/// <summary>
/// Real shared memory, Mach-style ("out-of-line memory") rather than
/// the SysV/POSIX shm model - a message carrying a shm id arrives already
/// mapped into the receiver's own address space (see Ipc.SendShm/RecvShm),
/// not requiring a second explicit attach syscall the way shmat()/mmap() do
/// on Linux. Chosen deliberately for M12 (a microkernel) over the Linux
/// model - see the design discussion this shipped with.
///
/// Ownership split, mirrors VFS's OfdRecord.ofdRefcount pattern exactly:
/// - ShmCreate() allocates the physical frames and hands back an id. The
///   creating process is the only one allowed to ShmDestroy() it.
/// - ShmDestroy() only marks the object "no new attaches" - the physical
///   frames are freed the moment AttachCount reaches 0, which may be
///   immediately (nobody ever attached) or later (DetachAllForProcess, once
///   every attacher has exited). This is the same "destroy != free" split
///   ReleaseOfd already uses for pipes, and for the same reason: freeing
///   frames while another live process still has them mapped would be a
///   real use-after-free, not just a leak.
/// - AddressSpace.Free(cr3) (called from Process.Reap) only ever tears down
///   PAGE-TABLE STRUCTURE frames, never the DATA frames a PTE points at -
///   that is exactly why a dying process's shm attaches must be released
///   here (DetachAllForProcess, called from Process.ExitCurrent/KillOne),
///   not left for Reap to somehow notice.
///
/// Capability-based handles (closing a gap the ShmDestroyed/
/// HasAccess fixes above didn't): every value handed to userspace or
/// crossing into another process (ShmCreate's return, SendShm's shmId,
/// ShmDestroy/Detach's argument) is now a HANDLE - a raw slot index
/// (0..MAX_SHM-1) packed together with that slot's current "generation" -
/// not a bare index. A slot's generation bumps every time ShmCreate
/// (re)assigns it. Every entry point that accepts a handle from outside
/// (ShmDestroy, GetSize, MapInto, Detach, HasAccess) decodes it and
/// rejects the call outright if the embedded generation doesn't match the
/// slot's CURRENT one - so a handle from an object that was since
/// destroyed and whose slot was reused for something new is provably
/// unusable, not just incidentally safe because nobody happened to guess
/// the still-live case. Internal-only state (AttachedId[], and every
/// function once it has already resolved a handle down to a raw id) keeps
/// using plain raw ids - the generation only needs to be checked at the
/// boundary where an untrusted value comes in from outside this class.
///
/// Whose is what (threads, vfork). An attach is a mapping in an ADDRESS
/// SPACE, so the attach table is keyed by the space's owner - Process.MemOf:
/// a thread's is its group leader's (the threads of a group share one set of
/// attaches; a thread's exit takes none of them), a vfork child's is the
/// space it borrows. An object is owned by a PROCESS - Process.MmOf of its
/// creator: a thread's object is its group's and outlives the thread. Keyed
/// by a thread's own slot (as before) its exit left the attach and the
/// ownership on a slot that a new process later got - HasAccess true for it,
/// the attach count never dropped. A vfork child's attach lands in the
/// owner's table and space, marked with the child (AttachBy): when it stops
/// borrowing (exec or exit: Process.VforkDetach -> EndBorrow) exactly those
/// are unmapped from the owner's space and released - never the owner's own.
/// (Its slot of its own table would also have picked a VA the owner may
/// already use there: the owner's PTEs overwritten.) A PTE holds no frame
/// reference (AddressSpace.Map), so a mapping left behind would outlive
/// the frames.
/// </summary>
public static class SHM
{
    public const int MAX_SHM = M12.Abi.KernelConstants.SHM_LIMIT;  // 64: every RPC channel is one
    public const int MAX_SHM_PAGES = 16; // 64KB cap per object (MAX_SHM_PAGES*FrameSize == AddressSpace.ShmSlotSize)

    // A handle is (generation << HandleIdBits) | id: 6 bits for id (up to
    // 64 objects - SHM_LIMIT may not grow past it without more bits), the
    // generation in the 25 bits below the sign bit (GenMask). It wraps
    // after ~33 million (re)creates of the very same slot, back to 1 - a
    // handle is never negative (a caller would take it for -1/errno) and
    // never 0; a stale handle could then only match a slot recreated
    // exactly 2^25 - 1 times since - a negligible window, and the access is
    // still checked by HasAccess. (With 4 id bits the generation ran into
    // the sign bit after 2^27 creates: a negative handle.)
    private const int HandleIdBits = 6;
    private const int HandleIdMask = 0x3F;
    private const int GenMask = 0x1FFFFFF;     // (1 << (31 - HandleIdBits)) - 1

    // the next generation of a slot: 1..GenMask, never 0
    private static int NextGeneration(int g)
    {
        g = (g + 1) & GenMask;
        if (g == 0)
            g = 1;
        return g;
    }

    private static int MakeHandle(int id, int generation)
    {
        return (generation << HandleIdBits) | (id & HandleIdMask);
    }

    private static int HandleId(int handle)
    {
        return handle & HandleIdMask;
    }
    // Unsigned shift: generation must never come back sign-extended/
    // negative just because a caller passed a handle with bit 31 set.
    private static int HandleGeneration(int handle)
    {
        return (int)((uint)handle >> HandleIdBits);
    }

    private struct ShmRecord
    {
        public int ShmUsed;
        public int ShmOwner;
        public int ShmPageCount;
        public int ShmSizeBytes;
        public int ShmDestroyed;
        public int ShmGeneration; // bumped by ShmCreate every time this slot is (re)assigned
    }

    // 64-bit physical addressing: each entry is a real
    // physical frame address (Memory.AllocFrame() result), which can now
    // exceed the old 1GB/4GB ceiling. Wrapped in a struct because this
    // compiler's `ldelem.i8`/`stelem.i8` (direct long[] element access) is
    // unimplemented - the same struct-array workaround VFS's
    // InodeRecord/OfdRecord already use.
    private struct ShmFrameSlot
    {
        public long Value;
    }

    private static ShmRecord[] ShmTable;
    private static ShmFrameSlot[] ShmFrames; // MAX_SHM * MAX_SHM_PAGES
    private static int[] ShmAttachCount;  // MAX_SHM

    // Per-process attach table - which shm id (or -1) occupies each of
    // this pid's ShmMaxAttachPerProc fixed VA slots. Flat, like every other
    // per-process table in this compiler (structs can't hold array fields).
    private static int[] AttachedId; // Process.SLOT_LIMIT * AddressSpace.ShmMaxAttachPerProc
    // the vfork child (+ 1) that made this attach in a space it borrows, 0 = the space's own
    private static int[] AttachBy;

    // the table an attach of pid's lives in: its address space's owner
    private static int SpaceOf(int pid) { return Process.MemOf(pid); }
    // who owns what pid creates: its process (a thread's group)
    private static int OwnerOf(int pid) { return Process.MmOf(pid); }

    public static void Initialize()
    {
        ShmTable = new ShmRecord[MAX_SHM];
        ShmFrames = new ShmFrameSlot[MAX_SHM * MAX_SHM_PAGES];
        ShmAttachCount = new int[MAX_SHM];
        AttachedId = new int[Process.SLOT_LIMIT * AddressSpace.ShmMaxAttachPerProc];
        AttachBy = new int[Process.SLOT_LIMIT * AddressSpace.ShmMaxAttachPerProc];

        int i = 0;
        while (i < MAX_SHM)
        {
            ShmTable[i].ShmUsed = 0;
            ShmTable[i].ShmOwner = -1;
            ShmTable[i].ShmPageCount = 0;
            ShmTable[i].ShmSizeBytes = 0;
            ShmTable[i].ShmDestroyed = 0;
            ShmTable[i].ShmGeneration = 0;
            ShmAttachCount[i] = 0;
            i = i + 1;
        }

        i = 0;
        while (i < Process.SLOT_LIMIT * AddressSpace.ShmMaxAttachPerProc)
        {
            AttachedId[i] = -1;
            AttachBy[i] = 0;
            i = i + 1;
        }

        Terminal.WriteLine("Shm: ready");
    }

    /// <summary>Allocate a new shm object of `sizeBytes` (rounded up to whole
    /// pages, capped at MAX_SHM_PAGES). Returns its id, or -1/errno.</summary>
    public static int ShmCreate(int sizeBytes)
    {
        int self = Process.GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (sizeBytes <= 0 || sizeBytes > MAX_SHM_PAGES * Memory.FrameSize)
            return Capability.Fail(Capability.EINVAL);

        int id = -1;
        int i = 0;
        while (i < MAX_SHM && i <= HandleIdMask)    // an id a handle can hold
        {
            if (ShmTable[i].ShmUsed == 0)
            {
                id = i;
                break;
            }
            i = i + 1;
        }
        if (id < 0)
            return Capability.Fail(Capability.ENOMEM);

        int pageCount = (sizeBytes + Memory.FrameSize - 1) / Memory.FrameSize;
        int baseIdx = id * MAX_SHM_PAGES;
        int j = 0;
        while (j < pageCount)
        {
            long f = Memory.AllocFrame();
            if (f == 0)
            {
                int k = 0;
                while (k < j)
                {
                    Memory.FreeFrame(ShmFrames[baseIdx + k].Value);
                    k = k + 1;
                }
                return Capability.Fail(Capability.ENOMEM);
            }
            Memory.ZeroPage(f);
            ShmFrames[baseIdx + j].Value = f;
            j = j + 1;
        }

        ShmTable[id].ShmUsed = 1;
        ShmTable[id].ShmOwner = OwnerOf(self);
        ShmTable[id].ShmPageCount = pageCount;
        ShmTable[id].ShmSizeBytes = sizeBytes;
        ShmTable[id].ShmDestroyed = 0;
        // Bump on every (re)assignment of this slot - see the class
        // doc comment. Handed back as part of the returned handle so a
        // caller holding an OLD handle for a slot that has since been
        // destroyed and reused can never be mistaken for holding this one.
        ShmTable[id].ShmGeneration = NextGeneration(ShmTable[id].ShmGeneration);
        ShmAttachCount[id] = 0;
        return MakeHandle(id, ShmTable[id].ShmGeneration);
    }

    /// <summary>Owner-only: refuse further attaches, and free the physical
    /// frames immediately if nobody currently has it attached. Idempotent.
    /// `handle` is what ShmCreate returned - see the class doc comment on
    /// why a stale handle (destroyed, slot since reused) is rejected here
    /// via the generation check, not just the plain bounds/ShmUsed one.</summary>
    public static int ShmDestroy(int handle)
    {
        int self = Process.GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        int id = HandleId(handle);
        if (id < 0 || id >= MAX_SHM || ShmTable[id].ShmUsed == 0)
            return Capability.Fail(Capability.ENOENT);
        if (HandleGeneration(handle) != ShmTable[id].ShmGeneration)
            return Capability.Fail(Capability.ENOENT);
        if (ShmTable[id].ShmOwner != OwnerOf(self))
            return Capability.Fail(Capability.EPERM);

        ShmTable[id].ShmDestroyed = 1;
        MaybeFree(id);
        return 0;
    }

    /// <summary>Exact byte length passed to ShmCreate, or -1 if handle is
    /// invalid or stale.</summary>
    public static int GetSize(int handle)
    {
        int id = HandleId(handle);
        if (id < 0 || id >= MAX_SHM || ShmTable[id].ShmUsed == 0)
            return -1;
        if (HandleGeneration(handle) != ShmTable[id].ShmGeneration)
            return -1;
        return ShmTable[id].ShmSizeBytes;
    }

    /// <summary>True iff `pid` currently has real standing to use/forward
    /// `handle` - either as its creator (ShmOwner) or because it currently
    /// holds a live attach to it (received via a prior SendShm/RecvShm, or
    /// its own earlier MapInto). Used by Ipc.SendShm to stop a process that
    /// merely knows/guesses a handle from forwarding an object it was never
    /// actually handed a reference to - Mach-style capability passing
    /// requires HOLDING the capability to pass it along, not just knowing
    /// its numeric name. The generation check additionally stops a process
    /// from forwarding a STALE handle for an object that was destroyed and
    /// whose slot has since been reused for something else entirely.</summary>
    public static int HasAccess(int pid, int handle)
    {
        int id = HandleId(handle);
        if (id < 0 || id >= MAX_SHM || ShmTable[id].ShmUsed == 0)
            return 0;
        if (HandleGeneration(handle) != ShmTable[id].ShmGeneration)
            return 0;
        if (pid < 0 || pid >= Process.SlotCap)
            return 0;
        if (ShmTable[id].ShmOwner == OwnerOf(pid))
            return 1;
        int baseAttach = SpaceOf(pid) * AddressSpace.ShmMaxAttachPerProc;
        int i = 0;
        while (i < AddressSpace.ShmMaxAttachPerProc)
        {
            if (AttachedId[baseAttach + i] == id)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    /// <summary>
    /// Map every page of `handle`'s object into `targetPid`'s own fixed shm
    /// window (AddressSpace.ShmBase + freeSlot*ShmSlotSize), using
    /// targetCr3 - which does NOT need to be the currently-active CR3
    /// (AddressSpace.Map switches to it and back itself), so this is safe
    /// to call for a target process that is not currently scheduled at
    /// all. Returns the mapped VA in targetPid's own address space, or -1
    /// on any failure (bad/destroyed/stale handle, or targetPid's attach
    /// table already full).
    /// </summary>
    public static long MapInto(int handle, int targetPid, long targetCr3)   // the address whole: the window is high
    {
        int id = HandleId(handle);
        if (id < 0 || id >= MAX_SHM || ShmTable[id].ShmUsed == 0)
            return -1;
        // Real bug fix: ShmDestroy() only marks "no new attaches" (see this
        // class's own doc comment) and defers the actual free to MaybeFree,
        // which only fires once ShmAttachCount reaches 0 - so ShmUsed can
        // stay 1 for a long time after Destroy if another process is still
        // attached. Without this check, that window let ANY process that
        // knows/guesses a handle attach to an object its own owner already
        // destroyed.
        if (ShmTable[id].ShmDestroyed != 0)
            return -1;
        // Reject a handle whose generation doesn't match this slot's
        // current one - the slot may have been freed and reused for an
        // unrelated object since this handle was issued.
        if (HandleGeneration(handle) != ShmTable[id].ShmGeneration)
            return -1;
        if (targetPid < 0 || targetPid >= Process.SlotCap)
            return -1;

        int space = SpaceOf(targetPid);
        int baseAttach = space * AddressSpace.ShmMaxAttachPerProc;
        int slot = -1;
        int i = 0;
        while (i < AddressSpace.ShmMaxAttachPerProc)
        {
            if (AttachedId[baseAttach + i] < 0)
            {
                slot = i;
                break;
            }
            i = i + 1;
        }
        if (slot < 0)
            return -1;

        long vaddr = AddressSpace.ShmBase + slot * AddressSpace.ShmSlotSize;
        int pageCount = ShmTable[id].ShmPageCount;
        int flags = Paging.Present | Paging.User | Paging.Writable | Paging.NoExecute;
        int frameBase = id * MAX_SHM_PAGES;

        int j = 0;
        while (j < pageCount)
        {
            long frame = ShmFrames[frameBase + j].Value;
            if (AddressSpace.Map(targetCr3, vaddr + j * Memory.FrameSize, frame, flags) != 0)
            {
                int k = 0;
                while (k < j)
                {
                    AddressSpace.Unmap(targetCr3, vaddr + k * Memory.FrameSize);
                    k = k + 1;
                }
                return -1;
            }
            j = j + 1;
        }

        AttachedId[baseAttach + slot] = id;
        AttachBy[baseAttach + slot] = space != OwnerOf(targetPid) ? targetPid + 1 : 0;   // a vfork child's, in the owner's space
        ShmAttachCount[id] = ShmAttachCount[id] + 1;
        return vaddr;
    }

    /// <summary>Explicit early detach (SYS_SHM_DETACH), for a live process
    /// that no longer needs an attach it holds. Unmaps only - never frees
    /// the shared frames itself (see MaybeFree).</summary>
    public static int Detach(int handle)
    {
        int pid = Process.GetCurrentId();
        if (pid < 0)
            return Capability.Fail(Capability.EINVAL);
        int id = HandleId(handle);
        if (id < 0 || id >= MAX_SHM)
            return Capability.Fail(Capability.EINVAL);
        // A stale handle (right id, wrong/old generation) must not
        // match even if the process happens to hold a live attach under
        // that same raw slot for a NEWER object - see the class doc
        // comment. In practice AttachedId[] can't actually reach that
        // state (a slot's generation only advances once every previous
        // attacher has already detached, per MaybeFree's own gate), but
        // this keeps Detach consistent with every other entry point rather
        // than relying on that invariant holding forever.
        if (HandleGeneration(handle) != ShmTable[id].ShmGeneration)
            return Capability.Fail(Capability.EINVAL);
        int space = SpaceOf(pid);
        int baseAttach = space * AddressSpace.ShmMaxAttachPerProc;
        int i = 0;
        while (i < AddressSpace.ShmMaxAttachPerProc)
        {
            if (AttachedId[baseAttach + i] == id)
            {
                long vaddr = AddressSpace.ShmBase + i * AddressSpace.ShmSlotSize;
                AddressSpace.UnmapRange(Process.GetCr3(space), vaddr, vaddr + AddressSpace.ShmSlotSize);
                AttachedId[baseAttach + i] = -1;
                AttachBy[baseAttach + i] = 0;
                if (ShmAttachCount[id] > 0)
                    ShmAttachCount[id] = ShmAttachCount[id] - 1;
                MaybeFree(id);
                return 0;
            }
            i = i + 1;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    /// <summary>Called on process exit/kill - release (unmap not required,
    /// AddressSpace.Free(cr3) is about to tear down this pid's page tables
    /// entirely; only the refcount/frame-lifetime bookkeeping matters here)
    /// every shm attach this pid still held.</summary>
    /// <summary>
    /// fork(): the child inherits every attachment of the parent at the
    /// same address (POSIX: attached shared memory is inherited) - same
    /// frames, writable, an extra attach count. 0, or -1 if a page could
    /// not be mapped (the caller tears the child down; DetachAllForProcess
    /// undoes the bookkeeping done so far).
    /// </summary>
    public static int CloneForFork(int parentPid, int childPid, long childCr3)
    {
        int pb = SpaceOf(parentPid) * AddressSpace.ShmMaxAttachPerProc;
        int cb = childPid * AddressSpace.ShmMaxAttachPerProc;
        int flags = Paging.Present | Paging.User | Paging.Writable | Paging.NoExecute;
        int i = 0;
        while (i < AddressSpace.ShmMaxAttachPerProc)
        {
            int id = AttachedId[pb + i];
            if (id >= 0 && ShmTable[id].ShmUsed != 0)
            {
                long vaddr = AddressSpace.ShmBase + i * AddressSpace.ShmSlotSize;
                int frameBase = id * MAX_SHM_PAGES;
                int j = 0;
                while (j < ShmTable[id].ShmPageCount)
                {
                    if (AddressSpace.Map(childCr3, vaddr + j * Memory.FrameSize, ShmFrames[frameBase + j].Value, flags) != 0)
                        return -1;
                    j = j + 1;
                }
                AttachedId[cb + i] = id;
                AttachBy[cb + i] = 0;
                ShmAttachCount[id] = ShmAttachCount[id] + 1;
            }
            i = i + 1;
        }
        return 0;
    }

    /// <summary>Process.VerifyForkClone: 1 iff child has parent's attachments, slot for slot.</summary>
    public static int SameAfterFork(int parentPid, int childPid)
    {
        int pb = SpaceOf(parentPid) * AddressSpace.ShmMaxAttachPerProc;
        int cb = childPid * AddressSpace.ShmMaxAttachPerProc;
        int i = 0;
        while (i < AddressSpace.ShmMaxAttachPerProc)
        {
            if (AttachedId[pb + i] != AttachedId[cb + i])
                return 0;
            i = i + 1;
        }
        return 1;
    }

    /// <summary>pid stops borrowing an address space (a vfork child execs or
    /// ends: Process.VforkDetach): the attaches it made there are unmapped
    /// from that space and released - the owner's own stay. Found by their
    /// mark, whatever pid's borrow state is now.</summary>
    public static void EndBorrow(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap || AttachBy == null)
            return;
        int n = Process.SlotCap * AddressSpace.ShmMaxAttachPerProc;
        int k = 0;
        while (k < n)
        {
            if (AttachBy[k] == pid + 1)
            {
                int space = k / AddressSpace.ShmMaxAttachPerProc;
                int i = k - space * AddressSpace.ShmMaxAttachPerProc;
                int id = AttachedId[k];
                long vaddr = AddressSpace.ShmBase + i * AddressSpace.ShmSlotSize;
                long cr3 = Process.GetCr3(space);
                if (cr3 != 0)
                    AddressSpace.UnmapRange(cr3, vaddr, vaddr + AddressSpace.ShmSlotSize);
                AttachedId[k] = -1;
                AttachBy[k] = 0;
                if (id >= 0)
                {
                    if (ShmAttachCount[id] > 0)
                        ShmAttachCount[id] = ShmAttachCount[id] - 1;
                    MaybeFree(id);
                }
            }
            k = k + 1;
        }
    }

    /// <summary>pid exits, is killed or execs. Its borrowed-space attaches
    /// go (EndBorrow); the attaches of its own address space only when it is
    /// that space's owner - a thread's are its group's, a vfork child's are
    /// in the space it borrows (no unmap: the space is torn down or replaced
    /// by the caller); then the objects it owns are destroyed.</summary>
    public static void DetachAllForProcess(int pid)
    {
        if (pid < 0 || pid >= Process.SlotCap)
            return;
        EndBorrow(pid);
        int baseAttach = pid * AddressSpace.ShmMaxAttachPerProc;
        int i = 0;
        while (SpaceOf(pid) == pid && Process.IsThread(pid) == 0 && i < AddressSpace.ShmMaxAttachPerProc)
        {
            int id = AttachedId[baseAttach + i];
            if (id >= 0)
            {
                AttachedId[baseAttach + i] = -1;
                AttachBy[baseAttach + i] = 0;
                if (ShmAttachCount[id] > 0)
                    ShmAttachCount[id] = ShmAttachCount[id] - 1;
                MaybeFree(id);
            }
            i = i + 1;
        }

        // Objects this process CREATED: ownership is keyed by pid, and pids
        // are reused. Left as is, the next process given this pid would be
        // the owner of the dead one's objects - HasAccess() true, so it could
        // map/forward them and ShmDestroy them - and until then the frames
        // leaked (nobody else can destroy). Same policy as IPC ports
        // (IPC.ForgetProcess): a dying owner destroys its objects; existing
        // attachers keep their mapping until they detach, then MaybeFree
        // releases the frames.
        int id2 = 0;
        while (id2 < MAX_SHM)
        {
            if (ShmTable[id2].ShmUsed != 0 && ShmTable[id2].ShmOwner == pid)
            {
                ShmTable[id2].ShmOwner = -1;
                ShmTable[id2].ShmDestroyed = 1;
                MaybeFree(id2);
            }
            id2 = id2 + 1;
        }
    }

    /// <summary>PI_CHECK (Process.CheckWaitInvariants): every attach is in the
    /// table of a live address-space owner, made by a vfork child that still
    /// borrows that space if it is marked; every object's owner is a live
    /// process; each attach count is its attaches. The violations.</summary>
    public static int Verify()
    {
        if (AttachedId == null)
            return 0;
        int bad = 0;
        int s = 0;
        while (s < Process.SlotCap)
        {
            int st = Process.GetState(s);
            int alive = st != Process.STATE_EMPTY && st != Process.STATE_DEAD ? 1 : 0;
            int i = 0;
            while (i < AddressSpace.ShmMaxAttachPerProc)
            {
                int k = s * AddressSpace.ShmMaxAttachPerProc + i;
                int id = AttachedId[k];
                if (id >= 0)
                {
                    if (id >= MAX_SHM || ShmTable[id].ShmUsed == 0 || alive == 0 || Process.MemOf(s) != s || Process.IsThread(s) != 0)
                        bad = bad + Process.IpcViolation(50, s, id);
                    int b = AttachBy[k] - 1;
                    if (b >= 0 && (b >= Process.SlotCap || Process.MemOf(b) != s || b == s))
                        bad = bad + Process.IpcViolation(51, s, b);
                }
                else if (AttachBy[k] != 0)
                    bad = bad + Process.IpcViolation(51, s, AttachBy[k]);
                i = i + 1;
            }
            s = s + 1;
        }
        int id2 = 0;
        while (id2 < MAX_SHM)
        {
            if (ShmTable[id2].ShmUsed != 0)
            {
                int o = ShmTable[id2].ShmOwner;
                if (o >= 0 && (o >= Process.SlotCap || Process.GetState(o) == Process.STATE_EMPTY || Process.GetState(o) == Process.STATE_DEAD
                    || Process.MmOf(o) != o))
                    bad = bad + Process.IpcViolation(52, o, id2);
                int n = 0;
                int k = 0;
                while (k < Process.SlotCap * AddressSpace.ShmMaxAttachPerProc)
                {
                    if (AttachedId[k] == id2)
                        n = n + 1;
                    k = k + 1;
                }
                if (n != ShmAttachCount[id2])
                    bad = bad + Process.IpcViolation(53, id2, n);
            }
            id2 = id2 + 1;
        }
        return bad;
    }

    /// <summary>Free id's physical frames iff it has been destroyed AND
    /// nobody currently has it attached - the same "destroy != free" gate
    /// ReleaseOfd already uses for pipes/OFDs, applied here.</summary>
    private static void MaybeFree(int id)
    {
        if (id < 0 || id >= MAX_SHM)
            return;
        if (ShmTable[id].ShmUsed == 0)
            return;
        if (ShmTable[id].ShmDestroyed == 0)
            return;
        if (ShmAttachCount[id] > 0)
            return;

        int baseIdx = id * MAX_SHM_PAGES;
        int i = 0;
        while (i < ShmTable[id].ShmPageCount)
        {
            long f = ShmFrames[baseIdx + i].Value;
            if (f != 0)
                Memory.ReleaseFrame(f); // the SHM object's own reference
            ShmFrames[baseIdx + i].Value = 0;
            i = i + 1;
        }

        ShmTable[id].ShmUsed = 0;
        ShmTable[id].ShmOwner = -1;
        ShmTable[id].ShmPageCount = 0;
        ShmTable[id].ShmSizeBytes = 0;
        ShmTable[id].ShmDestroyed = 0;
        // ShmGeneration is deliberately NOT reset here - it must keep
        // counting across the whole lifetime of this slot so ShmCreate's
        // next bump produces a value no outstanding old handle can match.
    }
}
