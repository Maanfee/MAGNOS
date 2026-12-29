using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

public static partial class Process
{
    // ELF loading: the staged exec image (ElfImage.cs), Exec/Execve/
    // SpawnFromPath, LoadElfIntoAs (validation + W^X mapping); argv + envp:
    // ProcessArgs.cs. Invariant: Execve only commits the new image once it
    // has loaded completely - any failure rolls the new address space back
    // and the caller keeps running its old image.

    // An exec image is staged as a frame list (ElfImage.cs) and loaded
    // segment by segment - no contiguous kernel buffer holds it.
    // Upper bound on the pages all PT_LOAD segments of one image may map:
    // the whole user image window (128 MB - cc1 is ~30 MB) - see
    // LoadElfIntoAs pass 1.
    private const int MaxImagePages = ElfImage.MaxPages;

    // The staged image is ONE kernel-wide set - SpawnFromPath()/Execve()
    // hold this for their entire "stage this ELF's bytes in, then consume
    // them" sequence so nothing else (an IRQ handler, if one ever touched
    // this buffer) can interleave with it.
    private static int ElfLoadLock()
    {
        return X64.SaveFlagsAndCli();
    }

    private static void ElfLoadUnlock(int flags)
    {
        X64.RestoreFlags(flags);
    }

    /// <summary>
    /// Spawn a NEW process from a FAT ELF path (user C string). Returns the
    /// new pid. This is what Init/Shell historically called "Exec" - it does
    /// NOT replace the caller. For POSIX-style replace-in-place use
    /// <see cref="Execve"/>.
    /// </summary>
    public static int Exec(int pathPtr)
    {
        return SpawnFromPath(pathPtr, 0);
    }

    /// <summary>
    /// Load ELF from path into a brand-new process (spawn). pathPtr/argvPtr
    /// are user pointers; argv is installed into the NEW pid's arg table.
    /// </summary>
    public static int SpawnFromPath(int pathPtr, long argvPtr)
    {
        int argErr = StageArgv(pathPtr, argvPtr);
        if (argErr != 0)
            return Capability.Fail(argErr);
        int __elfLk = ElfLoadLock();

        // Save caller's CR3 before the loader switches to KernelCr3.
        long callerCr3 = X64.ReadCR3();
        long xt0 = Prof.Now();
        int size = LoadElfPathIntoBuf(pathPtr);
        xt0 = Prof.Add(16, xt0);
        if (size < 0)
        {
            ElfLoadUnlock(__elfLk);
            return -1; // errno already set; CR3 restored by loader on failure
        }

        // LoadElfPathIntoBuf leaves KernelCr3 active on success.
        spawnInterpOff = takenInterpOff;          // its interpreter, staged with it
        int pid = CreateFromElf(ElfImage.Base, size, 0);
        ElfImage.Release();
        X64.WriteCR3(callerCr3);
        if (pid < 0)
        {
            if (Capability.GetErrno(Process.GetCurrentId()) == 0)
                Capability.SetErrno(Capability.ENOMEM);
            ElfLoadUnlock(__elfLk);
            return -1;
        }
        ElfLoadUnlock(__elfLk);
        // argv was copied in (staged) before anything changed.
        CommitArgv(pid);
        SetInitialStack(pid, plPhdr, plPhnum, plProgEntry, plBase);
        return pid;
    }

    /// <summary>
    /// POSIX-style execve: replace the CURRENT process image with a new ELF.
    /// On success never returns to the old image (SwitchTo into the new
    /// entry). On failure rolls back any partial new address space and
    /// returns -1 with errno - caller's AS, FDs, and pid are unchanged.
    ///
    /// Kept:
    ///   - pid, parent, capabilities
    ///   - open FDs (VFS policy - not closed)
    /// Replaced:
    ///   - address space / CR3, user stack, image, heap, mmap VMAs, SHM attaches
    ///   - signal handlers -> SIG_DFL, pending mask cleared
    ///   - entry context / kernel stack frame for the new image
    /// </summary>
    public static int Execve(int pathPtr, long argvPtr)
    {
        int self = GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        // exec from a thread while its group lives on is not implemented
        // (Linux makes the caller the leader); from the leader the other
        // threads end at the point of no return below
        if (IsThread(self) != 0)
            return Capability.Fail(Capability.ENOSYS);
        // argv is copied out of the OLD address space now (after commit
        // those pages are gone) into the kernel's staging copy - our own
        // argv is only replaced at commit, so any failure below leaves the
        // caller exactly as it was (argv included).
        int argErr = StageArgv(pathPtr, argvPtr);
        if (argErr != 0)
            return Capability.Fail(argErr);

        int __elfLk = ElfLoadLock();

        // The caller's, before the loader leaves KernelCr3 loaded: every
        // refusal below goes back to it.
        long callerCr3 = X64.ReadCR3();
        long xt0 = Prof.Now();
        int size = LoadElfPathIntoBuf(pathPtr);         // (< 0: it restored the caller's itself)
        Prof.Add(16, xt0);
        if (size < 0)
        {
            ElfLoadUnlock(__elfLk);
            return -1;
        }

        // the program, and its interpreter if it has one (ProgramLoad.cs)
        int planErr = PlanProgram(ElfImage.Base, size, takenInterpOff);
        if (planErr != 0)
        {
            Terminal.WriteLine("Execve: bad ELF");
            ElfImage.Release();
            X64.WriteCR3(callerCr3);
            ElfLoadUnlock(__elfLk);
            return Capability.Fail(planErr);              // Linux: ENOEXEC - not a format it executes
        }
        int imageStart = plImageStart;
        int imageEnd = plImageEnd;
        int entry = plEntry;

        // ---- build NEW address space (fully rollback-able until commit) ----
        int stackWindowEnd = AddressSpace.UserStackEnd;
        long newCr3 = AddressSpace.Create(KernelCr3, imageStart, imageEnd, stackWindowEnd);
        if (newCr3 == 0)
        {
            ElfImage.Release();
            X64.WriteCR3(callerCr3);
            ElfLoadUnlock(__elfLk);
            return Capability.Fail(Capability.ENOMEM);
        }

        // Signal trampoline pages are reserved AFTER FreeAllForProcess on
        // commit (FreeAll clears this pid's VMA rows - must not run before).

        int stackVirt = AddressSpace.UserStackBase;               // one address for every process (step 5)
        int stackTop = stackVirt + AddressSpace.UserStackSize;
        int stackFlags = Paging.Present | Paging.Writable | Paging.User | Paging.NoExecute; // W^X: data, never code
        xt0 = Prof.Now();
        long stackErr = AddressSpace.MapRange(newCr3, stackVirt, stackTop, stackFlags);
        xt0 = Prof.Add(17, xt0);
        if (stackErr != 0)
        {
            ElfImage.Release();
            AddressSpace.Free(newCr3);
            X64.WriteCR3(callerCr3);
            ElfLoadUnlock(__elfLk);
            return Capability.Fail(Capability.ENOMEM);
        }

        int loadErr = LoadPlanned(newCr3, ElfImage.Base);
        Prof.Add(18, xt0);
        ElfImage.Release();
        if (loadErr != 0)
        {
            Terminal.WriteLine("Execve: ELF load/validate failed");
            AddressSpace.FreeMappedRange(newCr3, imageStart, imageEnd);
            AddressSpace.FreeMappedRange(newCr3, stackVirt, stackTop);
            AddressSpace.Free(newCr3);
            X64.WriteCR3(callerCr3);
            ElfLoadUnlock(__elfLk);
            return Capability.Fail(Capability.EINVAL);
        }

        // Every field this function still reads/writes from here on is
        // either newCr3's own (already-populated) address space or PCB
        // bookkeeping - the staged image is already released, so it's
        // safe to let another core start staging its own Exec/Execve here.
        ElfLoadUnlock(__elfLk);

        // The kernel stack stays: it belongs to the pid (KernelStacks slot),
        // not to the image - and we are running on it right now. (This used
        // to allocate a fresh frame and free the old one mid-call, while
        // still executing on the freed frame.)

        // ---- commit: tear down OLD resources, install NEW ----
        KillThreadsOf(self, self);       // the new image starts with one thread (Thread.cs)
        CommitArgv(self);
        // a vfork child: the old address space is its parent's - not torn
        // down; the parent runs again once the new image is in place
        int vforkWaiterPid = VforkDetach(self);
        long oldCr3 = Table[self].Cr3;
        if (vforkWaiterPid != -2)
            oldCr3 = 0;
        int oldImageStart = Table[self].ImageStart;
        int oldImageEnd = Table[self].ImageEnd;
        int oldStackVirt = Table[self].UserStackVirt;
        int oldStackTop = Table[self].UserStackTop;

        xt0 = Prof.Now();
        // Drop mmap VMAs + unmap their pages under the OLD cr3.
        if (oldCr3 != 0)
            VMA.FreeAllForProcess(self, oldCr3);
        // SHM attaches are per-process mappings into the old AS.
        SHM.DetachAllForProcess(self);

        if (oldCr3 != 0)
        {
            if (oldImageEnd > oldImageStart)
                AddressSpace.FreeMappedRange(oldCr3, oldImageStart, oldImageEnd);
            if (oldStackTop > oldStackVirt)
                AddressSpace.FreeMappedRange(oldCr3, oldStackVirt, oldStackTop);
            // Heap window may have grown past HeapBase.
            if (Table[self].HeapEnd > Table[self].HeapStart)
                AddressSpace.FreeMappedRange(oldCr3, Table[self].HeapStart, Table[self].HeapEnd);
            AddressSpace.Free(oldCr3);
        }
        Prof.Add(19, xt0);

        // Fresh signal trampoline in the NEW address space (VMA rows for
        // this pid are empty after FreeAll above).
        VMA.ReserveSignalPages(self, newCr3);

        // Install new PCB fields - same pid, parent, FDs (capabilities: OnExec below).
        Table[self].Cr3 = newCr3;
        Table[self].UserStackVirt = stackVirt;
        Table[self].UserStackTop = stackTop;
        Table[self].ImageStart = imageStart;
        Table[self].ImageEnd = imageEnd;
        Table[self].HeapStart = AddressSpace.HeapBase;
        Table[self].HeapEnd = AddressSpace.HeapBase;
        Table[self].EntryPoint = entry;
        Table[self].ExHandler = 0;     // the new image registers its own (SYS_EX_HANDLER)
        Table[self].ExDepthAddr = 0;
        // Argc already set by CommitArgv(self) above.
        Table[self].WaitTarget = -2;
        Table[self].PendingReap = -1;
        Table[self].SleepUntil = 0;
        Table[self].WaitReason = WAITREASON_NONE;
        Table[self].WaitObject = 0;

        // POSIX: caught signals back to SIG_DFL, ignored stay ignored, the
        // mask and pending signals are kept.
        Signal.ResetForExec(self);

        // A grant belongs to the image it was made for: a non-root process
        // starts the new image with no capabilities, and an IRQ binding or
        // console ownership (pid-keyed in UserDriver) is not handed to
        // whatever program replaces the driver - the new image binds again,
        // with its own rights.
        Capability.OnExec(self);
        UserDriver.ForgetProcess(self);

        SetContextEntry(self, entry, stackTop - 16);
        SetInitialStack(self, plPhdr, plPhnum, plProgEntry, plBase);
        SetState(self, STATE_RUNNING);
        // Old VMAs gone, fresh signal row in the new address space.
        VMA.Check(self, VMA.OP_EXEC);

        Terminal.Write("Process: execve pid=");
        Terminal.Write(self);
        Terminal.WriteLine();

        LalOnExec(self);
        if (vforkWaiterPid != -2)
            VforkWake(vforkWaiterPid, self);
        // FD_CLOEXEC: the VFS server closes them now, past the point of no
        // return (a failed exec keeps every fd); pid waits for that and is
        // then woken straight into the new image.
        if (FsOnExecve(self) != 0)
        {
            SwitchToNext();
            return Capability.Fail(Capability.EAGAIN); // unreachable
        }

        // Enter the new image - does not return to the old user code.
        SwitchTo(self);
        return Capability.Fail(Capability.EAGAIN); // unreachable
    }

    /// <summary>
    /// Shared path loader: validate user path, take the staged image under
    /// KernelCr3. Returns byte size, or -1 with errno set. Leaves KernelCr3
    /// loaded on success - a caller that comes back to its process must have
    /// read CR3 before this call; restores the caller's on failure.
    /// </summary>
    // where the staged image's interpreter starts (0 = none) - FsTakenInterp
    // at LoadElfPathIntoBuf; spawnInterpOff hands it to CreateFromElf
    private static int takenInterpOff;
    private static int spawnInterpOff;

    private static int LoadElfPathIntoBuf(int pathPtr)
    {
        // pathPtr is the dispatcher's kernel copy of the path (SYS_EXEC*
        // have a path argument) - never a raw user pointer.
        if (UserAccess.IsKernelPathArg(pathPtr) == 0)
        {
            Terminal.WriteLine("Exec: bad user path");
            return Capability.Fail(Capability.EFAULT);
        }
        // The VFS server has already staged the file (VOP_IMAGEPART +
        // VOP_IMAGE, ElfImage.cs) and this is the re-issued syscall - see
        // Process/ProcessFs.cs. The caller releases the image when done.
        int size = FsTakeImage();
        takenInterpOff = FsTakenInterp();
        long script = FsTakenScript();
        if (size < 64)
        {
            Terminal.WriteLine("Exec: no staged image");
            ElfImage.Release();
            return Capability.Fail(Capability.ENOENT);
        }
        // a #! script: the image is its interpreter; argv becomes
        // "interp [arg] path argv[1..]" (argv was staged before the load)
        if (script != 0)
        {
            int se = StageScript(pathPtr, script);
            if (se != 0)
            {
                ElfImage.Release();
                return Capability.Fail(se);
            }
        }
        ElfImage.Begin();

        long savedCr3 = X64.ReadCR3();
        X64.WriteCR3(KernelCr3);

        int mainSize = size;
        if (takenInterpOff > 0)
            mainSize = takenInterpOff;
        if (ELF.Probe(ElfImage.Base, mainSize) != 0)
        {
            Terminal.WriteLine("Exec: bad ELF");
            ElfImage.Release();
            X64.WriteCR3(savedCr3);
            return Capability.Fail(Capability.ENOEXEC);
        }
        // Success: KernelCr3 stays loaded, both callers build the new address
        // space under it. Each has kept its caller's CR3 from before this call.
        return size;
    }

    /// <summary>Copy ELF PT_LOAD bytes into target CR3 using Translate (no CR3 switch).</summary>
    /// <summary>Map ELF file pages into dest CR3 (shared phys with current mapping).</summary>

    /// <summary>
    /// Parse ELF program headers at elfPtr (kernel VA) and copy each PT_LOAD
    /// into destCr3 image pages. Stays on KernelCr3 - no shared mapping of the file buffer.
    /// (W^X + bounds hardening): this is the ONLY segment-loading path in
    /// the kernel for Sys.Exec/Sys.Spawn - FS/ELF.cs's own former
    /// LoadSegments duplicate (unused, and buggy - fixed-4-byte BSS-zero
    /// writes that overran a memsz not itself a multiple of 4) was deleted
    /// rather than kept in sync, so there is exactly one ELF loader now,
    /// not two divergent ones. FS/ELF.cs keeps only Probe/ReadImageBounds,
    /// for the aggregate image-bounds check - every hardening applied there
    /// (overflow-safe
    /// bounds checks, Elf64 high-dword checks, p_filesz&lt;=p_memsz) belongs
    /// here too, since this is the code that actually runs against
    /// untrusted ELF bytes. This method now ALSO maps each segment itself,
    /// with permissions derived from its own p_flags, instead of the
    /// caller mapping the whole aggregate image range once as
    /// Present|Writable|User (see CreateFromElf/Create, which no longer do
    /// that).
    ///
    /// Three passes, deliberately kept separate rather than one combined
    /// loop ( hardening):
    /// 1) validate every PT_LOAD header (existing bounds checks, plus
    ///    p_align and confirming `entry` lands inside an executable
    ///    segment) - nothing is mapped or copied until every header has
    ///    passed.
    /// 2) map every page exactly once, using the UNION of every PT_LOAD
    ///    segment that covers it. AddressSpace.MapRange has no "already
    ///    mapped" guard (every call unconditionally allocates a fresh
    ///    frame and Paging.MapPage's PTE write fully replaces whatever was
    ///    there) - so two segments whose page-aligned ranges legitimately
    ///    share a page (tightly packed under a small p_align) used to have
    ///    the second segment's MapRange call leak the first segment's
    ///    frame, discard its already-copied bytes, and clobber its
    ///    permissions. Deciding each page's final flags before any page is
    ///    mapped, and mapping each page exactly once, removes all three. A
    ///    page that would need to be simultaneously Writable and
    ///    executable (an overlap between a PF_W segment and a PF_X
    ///    segment) is refused outright rather than silently violating W^X.
    /// 3) copy file bytes + zero BSS - unchanged from before, just its own
    ///    pass now. Every page it touches was already mapped in pass 2, so
    ///    AddressSpace.Translate here only ever reads an existing PTE and
    ///    two segments sharing a page both land their bytes in the SAME
    ///    frame.
    /// </summary>
    private static int LoadElfIntoAs(long destCr3, int elfPtr, int elfSize, int entry, int bias)
    {
        if (elfSize < 64)
            return -1;
        // ELF64: e_phoff@32, e_phentsize@54, e_phnum@56
        int phOff = ElfImage.U32(elfPtr + 32);
        int phEnt = ElfImage.U32(elfPtr + 54) & 0xFFFF;
        int phNum = ElfImage.U32(elfPtr + 56) & 0xFFFF;
        if (phEnt < 56 || phNum <= 0 || phNum > 16)
            return -1;
        // (high-dword check): e_phoff is Elf64_Off (8 bytes) - see
        // FS/ELF.cs's identical check/comment for the full reasoning.
        if (ElfImage.U32(elfPtr + 36) != 0)
            return -1;
        // (integer-overflow fix): phOff<=elfSize first makes
        // elfSize-phOff itself safe, same reasoning as every other range
        // check hardened this pass (UserAccess.cs/AddressSpace.cs/FS/ELF.cs).
        if (phOff < 0 || phOff > elfSize || phNum * phEnt > elfSize - phOff)
            return -1;

        // ---- Pass 1: validate every PT_LOAD header, and confirm `entry`
        // lands inside one of them with PF_X set - not merely somewhere in
        // the aggregate [imageStart,imageEnd) window, which a .rodata/.data
        // -only segment could also occupy.
        int entryOk = 0;
        int imagePages = 0;
        int pi = 0;
        while (pi < phNum)
        {
            int ph = elfPtr + phOff + pi * phEnt;
            int pType = ElfImage.U32(ph + 0);
            if (pType == 1) // PT_LOAD
            {
                // (high-dword check): p_offset/p_vaddr/p_filesz/p_memsz/
                // p_align are all Elf64_* (8-byte) fields - see FS/ELF.cs's
                // identical check.
                if (ElfImage.U32(ph + 12) != 0 || ElfImage.U32(ph + 20) != 0 ||
                    ElfImage.U32(ph + 36) != 0 || ElfImage.U32(ph + 44) != 0 ||
                    ElfImage.U32(ph + 52) != 0)
                    return -1;

                int pFlags = ElfImage.U32(ph + 4);
                int pOff = ElfImage.U32(ph + 8);
                int pVaddr = ElfImage.U32(ph + 16) + bias;
                int pFilesz = ElfImage.U32(ph + 32);
                int pMemsz = ElfImage.U32(ph + 40);
                int pAlign = ElfImage.U32(ph + 48);
                if (pOff < 0 || pFilesz < 0 || pMemsz < 0)
                    return -1;
                if (pOff > elfSize || pFilesz > elfSize - pOff)
                    return -1;
                // (bounds hardening): ELF spec invariant - see
                // FS/ELF.cs's identical check/comment.
                if (pFilesz > pMemsz)
                    return -1;
                // (bounds hardening, defense in depth): CreateFromElf/
                // Create already checked the AGGREGATE [imageStart,imageEnd)
                // via AddressSpace.IsValidImageRegion before calling here -
                // this re-checks the same real bound per-segment, the same
                // "don't rely on an aggregate having caught a per-item
                // problem" reasoning as FS/ELF.cs's identical check.
                if (pVaddr < AddressSpace.UserImageBase || pMemsz > AddressSpace.UserImageLimit - pVaddr)
                    return -1;
                // (hardening: p_align) must be 0 or a power of two - this
                // bit trick accepts 0 for free (0 & -1 == 0), which is
                // exactly the ELF spec's "0 or 1 means no alignment
                // constraint" case.
                if ((pAlign & (pAlign - 1)) != 0)
                    return -1;
                // (hardening: image size cap) a well-formed header may still
                // ask for up to the whole 128MB image window per segment -
                // pass 2 would allocate and map every page of it, on any
                // user's Exec. Real programs here are well under 1MB.
                imagePages = imagePages + ((pVaddr + pMemsz + Memory.FrameSize - 1) >> 12) - (pVaddr >> 12);
                if (imagePages > MaxImagePages)
                    return -1;
                // NOTE: no p_offset/p_vaddr page-congruence check here -
                // every user program in this OS is linked with `ld -n`
                // (build/build.sh's link_user_program), which deliberately
                // disables page alignment between sections (no ALIGN()
                // between .text/.rodata/.data/.bss in the scripts that
                // make_ld writes). Enforcing
                // congruence modulo the PAGE size against an intentionally
                // non-page-aligned NMAGIC layout rejects every real ELF
                // this kernel loads. This loader's own copy logic doesn't
                // actually need the congruence to be correct anyway (it
                // reads from p_offset and writes to p_vaddr as independent
                // bases; pageOff below is derived from p_vaddr purely for
                // chunk sizing) - dropped rather than reworked to check
                // modulo p_align instead, since p_align's own value under
                // `-n` linking isn't a reliable stand-in for a real
                // constraint either.

                // (hardening: entry-in-PT_LOAD) PF_X is bit 0 of p_flags -
                // same convention already used below for segFlags.
                if (entry >= pVaddr && entry < pVaddr + pMemsz && (pFlags & 1) != 0)
                    entryOk = 1;
            }
            pi = pi + 1;
        }
        if (entryOk == 0)
            return -1;

        // ---- Pass 2: map every page exactly once, with the union of
        // every PT_LOAD segment that covers it - see this method's own doc
        // comment for why (AddressSpace.MapRange has no "already mapped"
        // guard). Safe to use Translate(destCr3,page)==0 as "not yet
        // handled" here specifically because the image region is entirely
        // unmapped when LoadElfIntoAs runs (both callers: AddressSpace.Create
        // -> map user stack, a disjoint region -> LoadElfIntoAs).
        //
        // (architecture note, deliberately not acted on now - user's own
        // framing: "not a performance issue, only do this when the ELF
        // loader is next refactored for some other reason"): the inner
        // pj-loop below re-scans ALL phNum headers for EVERY page, an
        // O(pages * phNum) shape - fine at phNum<=16 (enforced above), but
        // a cleaner architecture would separate concerns into their own
        // passes: parse segments -> build a page->permission map ->
        // allocate pages -> copy bytes, instead of computing the
        // union-of-overlapping-flags freshly per page inline here. Not
        // implemented - noted for whenever this method's own structure is
        // revisited for an unrelated reason, not as a standalone task.
        pi = 0;
        while (pi < phNum)
        {
            int ph = elfPtr + phOff + pi * phEnt;
            if (ElfImage.U32(ph + 0) == 1) // PT_LOAD
            {
                int pVaddr = ElfImage.U32(ph + 16) + bias;
                int pMemsz = ElfImage.U32(ph + 40);
                int segStart = pVaddr & -Memory.FrameSize;
                int segEnd = (pVaddr + pMemsz + Memory.FrameSize - 1) & -Memory.FrameSize;
                int page = segStart;
                while (page < segEnd)
                {
                    if (AddressSpace.Translate(destCr3, page) == 0)
                    {
                        int anyWritable = 0;
                        int anyExecutable = 0;
                        int pj = 0;
                        while (pj < phNum)
                        {
                            int ph2 = elfPtr + phOff + pj * phEnt;
                            if (ElfImage.U32(ph2 + 0) == 1) // PT_LOAD
                            {
                                int pVaddr2 = ElfImage.U32(ph2 + 16) + bias;
                                int pMemsz2 = ElfImage.U32(ph2 + 40);
                                int segStart2 = pVaddr2 & -Memory.FrameSize;
                                int segEnd2 = (pVaddr2 + pMemsz2 + Memory.FrameSize - 1) & -Memory.FrameSize;
                                if (page >= segStart2 && page < segEnd2)
                                {
                                    int pFlags2 = ElfImage.U32(ph2 + 4);
                                    if ((pFlags2 & 2) != 0)
                                        anyWritable = 1;
                                    if ((pFlags2 & 1) != 0)
                                        anyExecutable = 1;
                                }
                            }
                            pj = pj + 1;
                        }
                        // W^X: reject any page that would end up both
                        // writable and executable - whether from a single
                        // PF_W|PF_X segment or from a W segment and an X
                        // segment sharing a page. User programs are linked
                        // (build/build.sh's make_ld) into separate text/
                        // rodata/data PT_LOADs, each starting on its own
                        // page, so a well-formed image never hits this.
                        // Previously this was deliberately allowed because
                        // every program was one combined RWX segment.
                        if (anyWritable != 0 && anyExecutable != 0)
                        {
                            Terminal.WriteLine("ELF: rejected W+X page");
                            return -1;
                        }
                        int pageFlags = Paging.Present | Paging.User;
                        if (anyWritable != 0)
                            pageFlags = pageFlags | Paging.Writable;
                        if (anyExecutable == 0)
                            pageFlags = pageFlags | Paging.NoExecute;
                        long given = TakeImagePage(elfPtr, elfSize, phOff, phEnt, phNum, pi, page, bias);
                        if (given != 0)
                        {
                            if (AddressSpace.Map(destCr3, page, given, pageFlags) != 0)
                            {
                                Memory.FreeFrame(given);
                                return -1;
                            }
                        }
                        else if (AddressSpace.MapRange(destCr3, page, page + Memory.FrameSize, pageFlags) != 0)
                            return -1;
                    }
                    page = page + Memory.FrameSize;
                }
            }
            pi = pi + 1;
        }

        // ---- Pass 3: copy file bytes + zero BSS. Every page here is
        // already mapped by pass 2, so Translate below only ever reads an
        // existing PTE - it never allocates.
        pi = 0;
        while (pi < phNum)
        {
            int ph = elfPtr + phOff + pi * phEnt;
            if (ElfImage.U32(ph + 0) == 1) // PT_LOAD
            {
                int pOff = ElfImage.U32(ph + 8);
                int pVaddr = ElfImage.U32(ph + 16) + bias;
                int pFilesz = ElfImage.U32(ph + 32);
                int pMemsz = ElfImage.U32(ph + 40);

                // Copy file bytes page-by-page into child frames (via phys)
                int copied = 0;
                while (copied < pFilesz)
                {
                    int destVirt = pVaddr + copied;
                    int srcVirt = elfPtr + pOff + copied;
                    int pageOff = destVirt & (Memory.FrameSize - 1);
                    int chunk = Memory.FrameSize - pageOff;
                    if (chunk > pFilesz - copied)
                        chunk = pFilesz - copied;
                    // a page whose staged frame is mapped already (TakeImagePage)
                    if (chunk == Memory.FrameSize && ElfImage.IsTaken(srcVirt) != 0)
                    {
                        copied = copied + chunk;
                        continue;
                    }

                    long destPhys = AddressSpace.Translate(destCr3, destVirt & -Memory.FrameSize);
                    if (destPhys == 0)
                        return -1;

                    // the file bytes (staged frames or a module image) into
                    // the identity-mapped destination frame
                    ElfImage.CopyOut(destPhys + pageOff, srcVirt, chunk);
                    copied = copied + chunk;
                }
                // BSS: zero [pFilesz, pMemsz)
                int z = pFilesz;
                while (z < pMemsz)
                {
                    int destVirt = pVaddr + z;
                    int pageOff = destVirt & (Memory.FrameSize - 1);
                    int chunk = Memory.FrameSize - pageOff;
                    if (chunk > pMemsz - z)
                        chunk = pMemsz - z;
                    long destPhys = AddressSpace.Translate(destCr3, destVirt & -Memory.FrameSize);
                    if (destPhys == 0)
                        return -1;
                    ElfImage.ZeroPhys(destPhys + pageOff, chunk);
                    z = z + chunk;
                }
            }
            pi = pi + 1;
        }
        return 0;
    }

    /// <summary>Write a single byte at an arbitrary kernel address (same
    /// read-modify-write-U32 idiom FAT32.cs's own ReadAtKernel/WriteAtKernel
    /// use internally) - Memory only exposes 32-bit ops. Kernel-side only:
    /// no UserAccess check, caller must already know the address is safe.</summary>
    /// <summary>
    /// Load: the staged frame that can be page `page` of segment `seg` as it
    /// is (ElfImage.Take), or 0 - then the page is allocated, zeroed and the
    /// file bytes copied as before. Copying every page of a big image held
    /// the big kernel lock up to 23 ms (GCC's cc1, `test bkltop` section 18).
    /// Only a page that ends up exactly the staged one, and that nothing
    /// reads from the image again:
    ///   - wholly file data of this segment (offset = address mod 4096, the
    ///     page inside [vaddr, vaddr + filesz)), no other segment mapping it;
    ///   - not the ELF header or the program headers (read until the end);
    ///   - no other segment reading that file page (a shared boundary page
    ///     is copied for each);
    ///   - inside this ELF's part of the image (the interpreter's is its own,
    ///     page-aligned after the program's).
    /// </summary>
    private static long TakeImagePage(int elfPtr, int elfSize, int phOff, int phEnt, int phNum, int seg, int page, int bias)
    {
        if (elfPtr < ElfImage.Base)
            return 0;                                   // a module image: kernel memory
        int ph = elfPtr + phOff + seg * phEnt;
        int pOff = ElfImage.U32(ph + 8);
        int pVaddr = ElfImage.U32(ph + 16) + bias;
        int pFilesz = ElfImage.U32(ph + 32);
        if ((pOff & 4095) != (pVaddr & 4095))
            return 0;
        if (page < pVaddr || pFilesz < Memory.FrameSize || page > pVaddr + pFilesz - Memory.FrameSize)
            return 0;
        int fileOff = pOff + (page - pVaddr);           // page-aligned (congruent)
        int headEnd = phOff + phNum * phEnt;
        if (headEnd < 64)
            headEnd = 64;
        if (fileOff < headEnd || fileOff > elfSize - Memory.FrameSize)
            return 0;
        int pj = 0;
        while (pj < phNum)
        {
            int ph2 = elfPtr + phOff + pj * phEnt;
            if (pj != seg && ElfImage.U32(ph2 + 0) == 1)
            {
                int o2 = ElfImage.U32(ph2 + 8);
                int f2 = ElfImage.U32(ph2 + 32);
                int v2 = ElfImage.U32(ph2 + 16) + bias;
                int m2 = ElfImage.U32(ph2 + 40);
                if (f2 > 0 && o2 < fileOff + Memory.FrameSize && o2 + f2 > fileOff)
                    return 0;                           // its file bytes share the page
                if (m2 > 0 && v2 < page + Memory.FrameSize && v2 + m2 > page)
                    return 0;                           // it maps the same page
            }
            pj = pj + 1;
        }
        int imageOff = elfPtr - ElfImage.Base + fileOff;
        return ElfImage.Take(imageOff >> 12);
    }
}
