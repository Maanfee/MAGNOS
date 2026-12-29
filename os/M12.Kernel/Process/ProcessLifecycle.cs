using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

public static partial class Process
{
    // Birth and death: Create/CreateFromElf/Spawn/Fork, boot of init, exit,
    // kill, reap. Invariant: ExitCurrent and KillOne are the only two paths
    // that make a process STATE_DEAD; children are reparented to INIT_PID,
    // which itself can never die (InitDied halts instead). Reap is the only
    // place a dead process's address space and kernel stack are released.

    public static int Spawn(int entryPoint)
    {
        if (IsAllowedEntry(entryPoint) == 0)
        {
            Terminal.WriteLine("Process.Spawn: entry not allowed");
            return Capability.Fail(Capability.EINVAL);
        }
        return Create(entryPoint);
    }

    /// <summary>Create process from in-memory ELF (kernel pointer).</summary>
    public static int CreateFromElf(int elfPtr, int elfSize, int entryPoint)
    {
        int interpOff = spawnInterpOff;          // the interpreter staged with it (SpawnFromPath)
        spawnInterpOff = 0;
        if (ProcessCount >= SLOT_LIMIT)
            return Capability.Fail(Capability.EAGAIN);
        int planErr = PlanProgram(elfPtr, elfSize, interpOff);   // ProgramLoad.cs
        if (planErr != 0)
        {
            Terminal.WriteLine("Process: bad ELF");
            return Capability.Fail(planErr);
        }
        int imageStart = plImageStart;
        int imageEnd = plImageEnd;
        int entry = entryPoint;
        if (entry == 0)
            entry = plEntry;
        if (imageEnd <= imageStart)
            return Capability.Fail(Capability.EINVAL);
        // SECURITY: imageStart/imageEnd come straight from the ELF's own
        // (untrusted) PT_LOAD vaddr/memsz - ELF.ReadImageBounds performs
        // no range check of its own. Without this, a crafted ELF could
        // target low memory (the kernel's own base) and get mapped
        // Present|Writable|User there; see AddressSpace.IsValidImageRegion
        // for the full attack this closes.
        if (AddressSpace.IsValidImageRegion(imageStart, imageEnd) == 0)
        {
            Terminal.WriteLine("Process: ELF image outside allowed user region");
            return Capability.Fail(Capability.EINVAL);
        }

        // PID 0 is reserved. The first real user process is init (PID 1).
        int pid = FreeSlot();
        if (pid < 0)
            return Capability.Fail(Capability.EAGAIN);

        int stackWindowEnd = AddressSpace.UserStackEnd;
        long newCr3 = AddressSpace.Create(KernelCr3, imageStart, imageEnd, stackWindowEnd);
        if (newCr3 == 0)
            return Capability.Fail(Capability.ENOMEM);
        // (VMA.ReserveSignalPages moved below, past every failure path: done
        // here it leaked its two frames - and left a VMA row under the unused
        // pid - on every refused ELF; found by `test elffuzz`.)

        int stackVirt = AddressSpace.UserStackBase;               // one address for every process (step 5)
        int stackTop = stackVirt + AddressSpace.UserStackSize;
        int stackFlags = Paging.Present | Paging.Writable | Paging.User | Paging.NoExecute; // W^X: data, never code
        if (AddressSpace.MapRange(newCr3, stackVirt, stackTop, stackFlags) != 0)
        {
            AddressSpace.Free(newCr3);
            return Capability.Fail(Capability.ENOMEM);
        }

        // (W^X): LoadElfIntoAs maps each PT_LOAD segment itself, with the
        // permissions of that segment's own p_flags (see that method's own
        // doc comment), copying from the staged image under KernelCr3.
        if (LoadPlanned(newCr3, elfPtr) != 0)
        {
            // LoadElfIntoAs's own Pass 1 already rejects entry outside an
            // executable PT_LOAD segment (stricter than the old separate
            // aggregate-window check this branch used to also need) -
            // no per-reason messages exist for any of its internal checks,
            // so one generic line covers the whole family here.
            Terminal.WriteLine("Process: ELF load/validate failed");
            AddressSpace.FreeMappedRange(newCr3, imageStart, imageEnd);
            AddressSpace.FreeMappedRange(newCr3, stackVirt, stackTop);
            AddressSpace.Free(newCr3);
            return Capability.Fail(Capability.EINVAL);
        }

        long kstackTop = KernelStacks.Map(pid);
        if (kstackTop == 0)
        {
            AddressSpace.FreeMappedRange(newCr3, imageStart, imageEnd);
            AddressSpace.FreeMappedRange(newCr3, stackVirt, stackTop);
            AddressSpace.Free(newCr3);
            return Capability.Fail(Capability.ENOMEM);
        }

        // Nothing below can fail: now the signal trampoline/stack pages.
        VMA.ReserveSignalPages(pid, newCr3);
        Table[pid].Cr3 = newCr3;
        Table[pid].KernelStackPhys = KernelStacks.Bottom(pid);
        Table[pid].KernelStackTop = kstackTop;
        Table[pid].UserStackVirt = stackVirt;
        Table[pid].UserStackTop = stackTop;
        Table[pid].ImageStart = imageStart;
        Table[pid].ImageEnd = imageEnd;
        Table[pid].HeapStart = AddressSpace.HeapBase;
        Table[pid].HeapEnd = AddressSpace.HeapBase;
        Table[pid].EntryPoint = entry;
        ArgClear(pid);
        CwdInherit(GetCurrentId(), pid);
        SyscallReset(pid);
        SetState(pid, STATE_READY);
        Table[pid].Parent = GetCurrentId();
        GroupOnCreate(pid, GetCurrentId());
        Table[pid].ExitCode = 0;
        Table[pid].WaitTarget = -2;
        Table[pid].PendingReap = -1;
        SetContextEntry(pid, entry, stackTop - 16);
        Scheduler.Enqueue(pid);
        // POSIX-like: first process / no parent -> privileged (uid 0); else user
        if (GetCurrentId() < 0)
            Capability.SetOnCreate(pid, 1);
        else
            Capability.SetOnCreate(pid, 0);
        ProcessCount = ProcessCount + 1;
        Terminal.Write("Process: exec pid=");
        Terminal.Write(pid);
        Terminal.WriteLine();
        // A new image in a new address space: same check as Execve.
        VMA.Check(pid, VMA.OP_EXEC);
        return pid;
    }

    /// <summary>
    /// fork(): clones the calling process into a brand-new child sharing
    /// every private page COW (image/heap/stack/mmap), plus every open
    /// fd and the exact capability set. Unlike Create/CreateFromElf/Spawn
    /// (always exec-like - load a fresh ELF), the child resumes at
    /// EXACTLY the same point the parent trapped in via int 0x80
    /// (CopyContext), differing only in its own pid, kernel stack, and a
    /// return value of 0 (the parent's own return value - the child's
    /// pid - needs no special plumbing; it flows through the normal
    /// synchronous syscall-return path). Returns the child's pid to the
    /// parent, or a negative Capability.Fail code on failure - the child
    /// itself never sees this return path at all (its own "return value"
    /// is delivered via CopyContext+ProcessSetReturnValue instead).
    ///
    /// The child's user stack is mapped where the parent's is
    /// (Table[parentPid].UserStackVirt/Top) - since step 5 that is the one
    /// stack address every process has (AddressSpace.UserStackBase; each
    /// has its own address space), so the child's copied RSP is valid.
    /// </summary>
    // Same reentrancy protection as Create() above - Fork()'s own pid scan
    // (below) + Table[pid] writes + Enqueue must complete as one atomic
    // section. Reuses ElfLoadLock as the general "serialize process
    // creation" lock for the same reason given on Create().
    public static int Fork()
    {
        int __elfLk = ElfLoadLock();
        int __r = ForkLocked();
        ElfLoadUnlock(__elfLk);
        return __r;
    }

    private static int ForkLocked()
    {
        long pt0 = Prof.Now();
        long pt = pt0;
        int parentPid = GetCurrentId();
        // fork from a thread: the new process copies the group's address
        // space (from a vfork child: the one it borrows - MemOf)
        int mmParent = MemOf(parentPid);
        if (ProcessCount >= SLOT_LIMIT)
            return Capability.Fail(Capability.EAGAIN);

        int pid = FreeSlot();
        if (pid < 0)
            return Capability.Fail(Capability.EAGAIN);

        int stackWindowEnd = AddressSpace.UserStackEnd;
        long childCr3 = AddressSpace.Create(KernelCr3, Table[mmParent].ImageStart, Table[mmParent].ImageEnd, stackWindowEnd);
        if (childCr3 == 0)
            return Capability.Fail(Capability.ENOMEM);
        pt = Prof.Add(12, pt);

        long parentCr3 = Table[mmParent].Cr3;
        int ok = AddressSpace.CloneRange(parentCr3, childCr3, Table[mmParent].ImageStart, Table[mmParent].ImageEnd);
        if (ok == 0 && Table[mmParent].HeapEnd > Table[mmParent].HeapStart)
            ok = AddressSpace.CloneRange(parentCr3, childCr3, Table[mmParent].HeapStart, Table[mmParent].HeapEnd);
        if (ok == 0)
            ok = AddressSpace.CloneRange(parentCr3, childCr3, Table[mmParent].UserStackVirt, Table[mmParent].UserStackTop);
        pt = Prof.Add(1, pt);
        if (ok == 0)
            ok = VMA.CloneAllForFork(mmParent, pid, parentCr3, childCr3);
        pt = Prof.Add(2, pt);
        // Signals: the child gets its OWN trampoline/stack pages, never
        // cloned/COW-shared from the parent's (CloneAllForFork explicitly
        // skips this window - see its own doc comment).
        if (ok == 0)
            ok = VMA.ReserveSignalPages(pid, childCr3);   // no window: no fork (it inherits handlers)
        // The signal stack is user memory like any other: the child gets the
        // parent's content (a fork inside a handler keeps that handler's
        // frames). Its own frame, not a shared one - see ReserveSignalPages.
        if (ok == 0)
            CopySignalStack(parentCr3, childCr3);
        // Attached shared memory is inherited (POSIX).
        if (ok == 0)
            ok = SHM.CloneForFork(mmParent, pid, childCr3);

        long kstackTop = 0;
        if (ok == 0)
            kstackTop = KernelStacks.Map(pid);
        pt = Prof.Add(3, pt);
        if (ok != 0 || kstackTop == 0)
        {
            // Unconditional, idempotent cleanup - matches CreateFromElf's
            // own rollback style just below. FreeMappedRange/VMA teardown
            // are safe no-ops on whatever was never actually mapped.
            AddressSpace.FreeMappedRange(childCr3, Table[mmParent].ImageStart, Table[mmParent].ImageEnd);
            if (Table[mmParent].HeapEnd > Table[mmParent].HeapStart)
                AddressSpace.FreeMappedRange(childCr3, Table[mmParent].HeapStart, Table[mmParent].HeapEnd);
            AddressSpace.FreeMappedRange(childCr3, Table[mmParent].UserStackVirt, Table[mmParent].UserStackTop);
            SHM.DetachAllForProcess(pid);
            VMA.FreeAllForProcess(pid, childCr3);
            AddressSpace.Free(childCr3);
            return Capability.Fail(Capability.ENOMEM);
        }

        Table[pid].Cr3 = childCr3;
        Table[pid].KernelStackPhys = KernelStacks.Bottom(pid);
        Table[pid].KernelStackTop = kstackTop;
        Table[pid].UserStackVirt = Table[mmParent].UserStackVirt;
        Table[pid].UserStackTop = Table[mmParent].UserStackTop;
        Table[pid].ImageStart = Table[mmParent].ImageStart;
        Table[pid].ImageEnd = Table[mmParent].ImageEnd;
        Table[pid].HeapStart = Table[mmParent].HeapStart;
        Table[pid].HeapEnd = Table[mmParent].HeapEnd;
        Table[pid].EntryPoint = Table[mmParent].EntryPoint;
        Table[pid].Parent = parentPid;
        GroupOnCreate(pid, parentPid);
        Table[pid].ExHandler = Table[parentPid].ExHandler;       // same image, same runtime, the forking thread's TCB
        Table[pid].ExDepthAddr = Table[parentPid].ExDepthAddr;
        Table[pid].ExitCode = 0;
        Table[pid].WaitTarget = -2;
        Table[pid].PendingReap = -1;
        Table[pid].SleepUntil = 0;
        Table[pid].LastWaitStatus = 0;
        Table[pid].WaitReason = WAITREASON_NONE;
        Table[pid].WaitObject = 0;
        SetState(pid, STATE_READY);

        CopyContext(parentPid, pid);
        ProcessSetReturnValue(pid, 0);
        CopyArgvForFork(mmParent, pid);
        Capability.CopyOnFork(parentPid, pid);
        Signal.CopyForFork(parentPid, pid);
        LalOnFork(parentPid, pid);
        pt = Prof.Add(8, pt);

        // fds: the VFS server clones the parent's table; until it has, the
        // child is held (FsOnFork) - otherwise it is ready at once.
        if (FsOnFork(parentPid, pid) == 0)
            Scheduler.Enqueue(pid);
        pt = Prof.Add(9, pt);
        ProcessCount = ProcessCount + 1;
        Terminal.Write("Process: fork parent=");
        Terminal.Write(parentPid);
        Terminal.Write(" child=");
        Terminal.WriteLine(pid);
        // Fork turned the parent's writable mmap pages COW too: check both.
        // The central fork invariant, checked on every fork.
        forkChecks = forkChecks + 1;
        if (IsThread(parentPid) == 0)          // (a thread's own slot holds no address-space bounds)
            forkBugs = forkBugs + VerifyForkClone(parentPid, pid);
        pt = Prof.Add(10, pt);
        VMA.Check(mmParent, VMA.OP_FORK);
        VMA.Check(pid, VMA.OP_FORK);
        Prof.Add(4, pt);
        Prof.Add(0, pt0);
        return pid;
    }


    // Create() is reachable both at boot (BootUserland, module 0
    // fallback) and at runtime via the public Sys.Spawn() syscall - its pid
    // scan + Table[pid]/SetContextEntry writes must complete as one atomic
    // section (the same "one shared pid-allocation scan" race that
    // SpawnFromPath guards against), in this separate creation path - CreateFromElf's own identical scan is
    // already covered indirectly (called only from inside SpawnFromPath/
    // Execve, both of which now hold SlotElfLoad for their whole body).
    // Reusing SlotElfLoad here rather than inventing a new lock: it's
    // already documented as the outermost "serialize process creation"
    // lock, and Create()'s own critical section never itself touches
    // ElfLoadBuf, so there's no ordering conflict with anything that does.
    public static int Create(int entryPoint)
    {
        int __elfLk = ElfLoadLock();
        int __r = CreateLocked(entryPoint);
        ElfLoadUnlock(__elfLk);
        return __r;
    }

    private static int CreateLocked(int entryPoint)
    {
        if (ProcessCount >= SLOT_LIMIT)
            return Capability.Fail(Capability.EAGAIN);

        // PID 0 is reserved. The first real user process is init (PID 1).
        int pid = FreeSlot();
        if (pid < 0)
            return Capability.Fail(Capability.EAGAIN);

        if (Multiboot.HasModule() == 0)
        {
            Terminal.WriteLine("Process: no user.elf module");
            return Capability.Fail(Capability.ENOENT);
        }
        int elfPtr = Multiboot.GetModulePtr();
        int elfSize = Multiboot.GetModuleSize();
        if (ELF.Probe(elfPtr, elfSize) != 0)
        {
            Terminal.WriteLine("Process: bad user.elf");
            return Capability.Fail(Capability.EINVAL);
        }
        int imageStart = ELF.GetLastImageStart();
        int imageEnd = ELF.GetLastImageEnd();
        if (imageEnd <= imageStart)
        {
            Terminal.WriteLine("Process: invalid user image bounds");
            return Capability.Fail(Capability.EINVAL);
        }
        // SECURITY: same policy as CreateFromElf - see
        // AddressSpace.IsValidImageRegion. This path currently only ever
        // loads the trusted, build-time multiboot module, so it isn't
        // reachable with attacker content today, but it's the same class
        // of bug if that ever changes - guard it uniformly, not just
        // where it's exploitable right now.
        if (AddressSpace.IsValidImageRegion(imageStart, imageEnd) == 0)
        {
            Terminal.WriteLine("Process: ELF image outside allowed user region");
            return Capability.Fail(Capability.EINVAL);
        }

        int stackWindowEnd = AddressSpace.UserStackEnd;
        long newCr3 = AddressSpace.Create(KernelCr3, imageStart, imageEnd, stackWindowEnd);
        if (newCr3 == 0)
        {
            Terminal.WriteLine("Process: failed to create address space");
            return Capability.Fail(Capability.ENOMEM);
        }
        // (VMA.ReserveSignalPages moved below every failure path - see
        // CreateFromElf: here it leaked two frames per refused ELF.)

        // Private user stack window (left unmapped by AddressSpace.Create)
        int stackVirt = AddressSpace.UserStackBase;               // one address for every process (step 5)
        int stackTop = stackVirt + AddressSpace.UserStackSize;
        int stackFlags = Paging.Present | Paging.Writable | Paging.User | Paging.NoExecute; // W^X: data, never code
        if (AddressSpace.MapRange(newCr3, stackVirt, stackTop, stackFlags) != 0)
        {
            AddressSpace.FreeMappedRange(newCr3, stackVirt, stackTop);
            AddressSpace.Free(newCr3);
            return Capability.Fail(Capability.ENOMEM);
        }

        // Entry = ELF e_entry only (kernel must not know C# labels). Must be
        // known before LoadElfIntoAs, which now validates entry lands
        // inside an executable PT_LOAD segment (see its own doc comment) -
        // previously this function had NO bounds check on entry at all,
        // only this null-check.
        int entry = ELF.GetLastEntry();
        if (entry == 0)
            entry = entryPoint;
        if (entry == 0)
        {
            Terminal.WriteLine("Process: ELF has no entry");
            AddressSpace.FreeMappedRange(newCr3, stackVirt, stackTop);
            AddressSpace.Free(newCr3);
            return Capability.Fail(Capability.EINVAL);
        }

        // (W^X): LoadElfIntoAs now maps each PT_LOAD segment itself
        // with permissions from p_flags - see its own doc comment and
        // CreateFromElf's identical comment above.
        if (LoadElfIntoAs(newCr3, elfPtr, elfSize, entry, ELF.GetLastBias()) != 0)
        {
            Terminal.WriteLine("Process: ELF load/validate failed");
            AddressSpace.FreeMappedRange(newCr3, imageStart, imageEnd);
            AddressSpace.FreeMappedRange(newCr3, stackVirt, stackTop);
            AddressSpace.Free(newCr3);
            return Capability.Fail(Capability.EINVAL);
        }

        long kstackTop = KernelStacks.Map(pid);
        if (kstackTop == 0)
        {
            AddressSpace.FreeMappedRange(newCr3, imageStart, imageEnd);
            AddressSpace.FreeMappedRange(newCr3, stackVirt, stackTop);
            AddressSpace.Free(newCr3);
            return Capability.Fail(Capability.ENOMEM);
        }

        // Nothing below can fail: now the signal trampoline/stack pages.
        VMA.ReserveSignalPages(pid, newCr3);
        // Record full process metadata
        Table[pid].Cr3 = newCr3;
        Table[pid].KernelStackPhys = KernelStacks.Bottom(pid);
        Table[pid].KernelStackTop = kstackTop;
        Table[pid].UserStackVirt = stackVirt;
        Table[pid].UserStackTop = stackTop;
        Table[pid].ImageStart = imageStart;
        Table[pid].ImageEnd = imageEnd;
        // Heap window reserved empty; grows via Sbrk
        Table[pid].HeapStart = AddressSpace.HeapBase;
        Table[pid].HeapEnd = AddressSpace.HeapBase;
        Table[pid].EntryPoint = entry;
        ArgClear(pid);
        CwdInherit(GetCurrentId(), pid);
        SyscallReset(pid);
        SetState(pid, STATE_READY);
        Table[pid].Parent = GetCurrentId();
        GroupOnCreate(pid, GetCurrentId());
        Table[pid].ExitCode = 0;
        Table[pid].WaitTarget = -2;
        Table[pid].PendingReap = -1;
        SetContextEntry(pid, entry, stackTop - 16);

        Scheduler.Enqueue(pid);
        // POSIX-like: first process / no parent -> privileged (uid 0); else user
        if (GetCurrentId() < 0)
            Capability.SetOnCreate(pid, 1);
        else
            Capability.SetOnCreate(pid, 0);
        ProcessCount = ProcessCount + 1;

        Terminal.Write("Process: created pid=");
        Terminal.Write(pid);
        Terminal.WriteLine();
        VMA.Check(pid, VMA.OP_EXEC);
        return pid;
    }

    // --- CHANGED: now takes rip too, and prints both in hex for nm/objdump lookup ---
    public static void OnUserFault(long cr2, int rip)
    {
        Bkl.HoldForEntry(4);
        Terminal.Write("VM: user PF kill pid=");
        Terminal.Write(GetCurrentId());
        Terminal.Write(" CR2=");
        Terminal.Write("0x{0:X}", (uint)cr2);
        Terminal.Write(" RIP=");
        Terminal.Write("0x{0:X}", (uint)rip);
        Terminal.WriteLine();
        KillNotice(-1, rip, cr2);
        // past the end of the file in a MAP_SHARED mapping: SIGBUS (Linux, 7)
        if (VMA.IsSharedHole(cr2) != 0)
            ExitCurrentWith(128 + 7);
        ExitCurrentWith(128 + Signal.SIGSEGV);
    }

    /// <summary>
    /// One always-visible line when a user process is killed by a CPU
    /// fault (the lines above are DebugMode-only, so a crashing program
    /// used to vanish without a trace - e.g. `test gcstress` dying on a
    /// privileged cli with no output at all). vector -1 = page fault.
    /// </summary>
    private static int lastFaultPid1, lastFaultRip, lastFaultWhere;   // pid + 1, 0 = none

    /// <summary>PI_LAST_FAULT: 0 pid, 1 rip, 2 fault address / -1 - vector.</summary>
    public static int LastFault(int what)
    {
        if (what == 0)
            return lastFaultPid1 - 1;
        if (what == 1)
            return lastFaultRip;
        return lastFaultWhere;
    }

    private static void KillNotice(int vector, int rip, long cr2)
    {
        lastFaultPid1 = PidOfSlot(GetCurrentId()) + 1;   // its Pid: read after the reap
        lastFaultRip = rip;
        lastFaultWhere = cr2 == (int)cr2 ? (int)cr2 : int.MinValue;   // PI_LAST_FAULT is an int: past 2 GB as before
        if (vector >= 0)
            lastFaultWhere = -1 - vector;
        Terminal.Write("kernel: pid ");
        Terminal.Write(GetCurrentId());
        if (vector < 0)
        {
            Terminal.Write(" killed: page fault at 0x");
            if (cr2 != (int)cr2)
                Terminal.WriteHex(cr2, 16);              // past 2 GB: all of it
            else
                Terminal.WriteHex(cr2, 8);
        }
        else
        {
            Terminal.Write(" killed: CPU exception ");
            Terminal.Write(vector);
            if (vector == 13)
                Terminal.Write(" (#GP)");
            else if (vector == 6)
                Terminal.Write(" (#UD)");
            else if (vector == 0)
                Terminal.Write(" (#DE)");
        }
        Terminal.Write(", rip=0x");
        Terminal.WriteHex(rip, 8);
        Terminal.WriteLine();
    }

    /// <summary>
    /// Any CPU exception OTHER than page fault (divide error, invalid
    /// opcode, general protection fault, ...) that traps while CS shows
    /// ring 3. Mirrors OnUserFault: kill only the faulting process, never
    /// the kernel. isr.asm only reaches this for a ring-3 CS; a ring-0
    /// fault on the same vector still goes to the real panic path,
    /// because that is a genuine kernel bug.
    /// </summary>
    public static void OnUserException(int vector, int rip)
    {
        Bkl.HoldForEntry(4);
        Terminal.Write("VM: user exception vector=");
        Terminal.Write(vector);
        Terminal.Write(" pid=");
        Terminal.Write(GetCurrentId());
        Terminal.Write(" RIP=");
        Terminal.Write("0x{0:X}", (uint)rip);
        Terminal.WriteLine();
        KillNotice(vector, rip, 0);
        // POSIX-style status: 128 + the signal the fault stands for.
        int sig = Signal.SIGSEGV;                 // #GP and everything else
        if (vector == 0 || vector == 16 || vector == 19)
            sig = Signal.SIGFPE;                  // #DE, x87 / SIMD FP
        else if (vector == 6)
            sig = Signal.SIGILL;                  // #UD
        ExitCurrentWith(128 + sig);
    }

    /// <summary>Normal exit (SYS_EXIT): status 0.</summary>
    public static void ExitCurrent()
    {
        ExitCurrentWith(0);
    }

    /// <summary>
    /// The current process exits with `status` (0 = normal exit, 128 + sig
    /// = killed by a fault or signal; read by the parent after Wait via
    /// SYS_WAIT_STATUS). Interrupts go off first and stay off: the
    /// teardown through STATE_DEAD is one section no tick can split, and
    /// this never returns - it ends in SwitchToNext, where the next
    /// process's own iretq restores IF from ITS saved RFLAGS.
    /// </summary>
    public static void ExitCurrentWith(int status)
    {
        int flags = X64.SaveFlagsAndCli();
        if (GetCurrentId() < 0)
        {
            X64.RestoreFlags(flags);
            return;
        }
        long pt0 = Prof.Now();
        int pid = GetCurrentId();
        if (pid == INIT_PID)
            InitDied();
        // A thread group ends as a whole: the other threads go now; a
        // non-leader caller has made the leader the zombie and ends itself.
        if (EndGroupForExit(pid, status) != 0)
        {
            EndThreadOfDeadGroup(pid);
            return;
        }
        ThreadUserExit(pid);           // robust list, clear_child_tid (Linux mm_release)
        VforkOnDeath(pid);             // a borrowed address space goes back (ProcessVfork.cs)
        ReapPending(pid);
        // Same single teardown as KillOne (a running process is on no wait
        // list, but it may still own ports or leftover IPC state).
        RemoveFromAllWaitQueues(pid);

        // A process owns its descriptors: the VFS server closes them (pipe
        // EOF / EPIPE for the other ends); no new process is created before
        // it has (FsBarrier), so the pid is not reused under its fds.
        FsOnDeath(pid);
        // Same reasoning for shared-memory attaches - detach (refcount
        // decrement, freeing the underlying frames once a destroyed object's
        // last attacher is gone) before this pid becomes a zombie, not at
        // eventual Reap() - AddressSpace.Free(cr3) only tears down page-table
        // STRUCTURE frames, never the shared DATA frames SHM owns, so this is
        // the only place that ever releases them for a dying process.
        SHM.DetachAllForProcess(pid);

        ReparentChildrenToInit(pid);

        SetState(pid, STATE_DEAD);
        Scheduler.Remove(pid);
        Table[pid].ExitCode = status;

        Terminal.Write("Process: pid=");
        Terminal.Write(pid);
        Terminal.WriteLine(" exited (zombie)");

        // Wake parent if blocked in Wait
        WakeWaitingParent(pid);
        Prof.Add(5, pt0);

        // Nothing ready is not the end: a sleeper may still wake up (this
        // used to halt the machine forever instead).
        SetCurrentId(-1);
        SwitchToNext();
    }

    /// <summary>
    /// Children must never be orphaned onto a dead PID: once the dead
    /// parent is reaped its slot is reused, and the orphan's Parent would
    /// then name an unrelated process (which could Wait()/Kill() it, or
    /// never reap it). Reparent them to init, which can never die (see
    /// INIT_PID) and reaps everything in its Wait(-1) loop. Called by BOTH
    /// ways a process dies - its own exit (ExitCurrent) and being killed
    /// (KillOneLocked); the kill path used to skip it.
    /// </summary>
    private static void ReparentChildrenToInit(int pid)
    {
        int ci = 1;
        while (ci < SlotCap)
        {
            if (ci != pid && Table[ci].Parent == pid && Table[ci].State != STATE_EMPTY)
            {
                Table[ci].Parent = INIT_PID;
                // An already-dead child is a zombie init must collect: wake
                // init if it is blocked in Wait(-1) right now.
                if (Table[ci].State == STATE_DEAD)
                    CompleteChildWait(INIT_PID, ci);
            }
            ci = ci + 1;
        }
    }

    /// <summary>
    /// Init exited (SYS_EXIT) or took a fatal user fault/exception. Every
    /// orphan is reparented to PID 1, so continuing would leave zombies no
    /// one can ever Wait() on - halt with a clear message instead (same
    /// policy as Linux's "Attempted to kill init").
    /// </summary>
    private static void InitDied()
    {
        PanicScreen.Stop("FATAL: init (pid 1) exited");
    }

    private static int reapsInUse;           // Reap found the address space in use (PI_CHECK: must stay 0)

    public static int ReapsInUse()
    {
        return reapsInUse;
    }

    /// <summary>Who still uses address space cr3 besides the dead process pid
    /// (-1: anyone counts): CPU c that has it loaded (c + 1), or slot s, a
    /// thread or a vfork child living in it (-s); 0 nobody. A CPU's word is
    /// its own, but every switch is made under the big kernel lock, which the
    /// caller holds. The tables a CPU loads for a moment (EnterClient ...) are not in
    /// its word; only the lock's holder can be in such a moment, so this CPU's
    /// CR3 itself is looked at, too (Bkl.CheckCr3 proves the rest).</summary>
    public static int AddressSpaceUser(long cr3, int pid)
    {
        if (X64.ReadCR3() == cr3)
            return SMP.CurrentCpu() + 1;
        int c = SMP.CpuCount() - 1;
        while (c >= 0)
        {
            if (SMP.IsOnline(c) != 0 && CpuArea.Get64(c, M12.Abi.PerCpu.PCPU_CR3) == cr3)
                return c + 1;
            c = c - 1;
        }
        int s = 1;
        while (s < SlotCap)
        {
            if (s != pid && Table[s].Cr3 == cr3 && Table[s].State != STATE_EMPTY)
                return -s;
            s = s + 1;
        }
        return 0;
    }

    /// <summary>PI_SMP 167: slot s's address space (a process that waits, no
    /// CPU on it) loaded here for a moment, as EnterClient does: AddressSpaceUser
    /// says this CPU then and nobody before and after. 1, 0 it does not, -1 no
    /// such process.</summary>
    public static int AddressSpaceUserTest(int s)
    {
        if (s < 1 || s >= SlotCap || Table[s].State != STATE_BLOCKED || Table[s].Cr3 == 0
            || AddressSpaceUser(Table[s].Cr3, s) != 0)
            return -1;
        long was = X64.ReadCR3();
        X64.WriteCR3(Table[s].Cr3);
        int during = AddressSpaceUser(Table[s].Cr3, s);
        X64.WriteCR3(was);
        return during == SMP.CurrentCpu() + 1 && AddressSpaceUser(Table[s].Cr3, s) == 0 ? 1 : 0;
    }

    /// <summary>
    /// Free stacks + page tables and mark slot EMPTY. The process is dead, its
    /// threads are gone (EndGroupForExit / KillOne) and no CPU has its tables
    /// loaded (UseKernelAddressSpace before a CPU idles): checked first.
    /// </summary>
    private static void Reap(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        long pt0 = Prof.Now();
        if (Table[pid].State != STATE_DEAD)
            return;

        long cr3 = Table[pid].Cr3;
        int user = cr3 != 0 ? AddressSpaceUser(cr3, pid) : 0;
        if (user != 0)
        {
            // Never seen; if it is, the space stays (lost memory) - freed, it
            // would be a CPU walking page tables that are someone else's data
            reapsInUse = reapsInUse + IpcViolation(60, pid, user);
            VMA.ForgetRows(pid);
            cr3 = 0;
        }
        if (cr3 != 0)
        {
            // Free private image, heap, and stack using the recorded bounds
            if (Table[pid].ImageEnd > Table[pid].ImageStart)
                AddressSpace.FreeMappedRange(cr3, Table[pid].ImageStart, Table[pid].ImageEnd);
            if (Table[pid].HeapEnd > Table[pid].HeapStart)
                AddressSpace.FreeMappedRange(cr3, Table[pid].HeapStart, Table[pid].HeapEnd);
            // Exit/kill: the dying address space must still be consistent,
            // and afterwards the pid must own no VMA rows at all.
            VMA.Check(pid, VMA.OP_EXIT);
            VMA.FreeAllForProcess(pid, cr3);
            VMA.CheckReleased(pid);
            if (Table[pid].UserStackVirt != 0)
                AddressSpace.FreeMappedRange(cr3, Table[pid].UserStackVirt,
                    Table[pid].UserStackVirt + AddressSpace.UserStackSize);
            AddressSpace.Free(cr3);
        }
        long pt1 = Prof.Add(6, pt0);

        // Deferred by KernelStacks when this is the stack we are running on
        // (Reap runs inside SwitchTo, on the dying child's own stack).
        if (Table[pid].KernelStackTop != 0)
            KernelStacks.Release(pid);
        pt1 = Prof.Add(13, pt1);

        Table[pid].Cr3 = 0;
        Table[pid].KernelStackTop = 0;
        Table[pid].KernelStackPhys = 0;
        Table[pid].UserStackTop = 0;
        Table[pid].UserStackVirt = 0;
        Table[pid].ImageStart = 0;
        Table[pid].ImageEnd = 0;
        Table[pid].HeapStart = 0;
        Table[pid].HeapEnd = 0;
        Table[pid].SleepUntil = 0;
        Table[pid].EntryPoint = 0;
        ArgClear(pid);
        CwdReset(pid);
        SyscallReset(pid);                  // an emptied slot: no call of it in flight or interrupted
        // Hand the exit status to whoever reaps it (Wait's caller, read back
        // through SYS_WAIT_STATUS) before the slot is wiped for reuse.
        int reaper = Table[pid].Parent;
        if (reaper >= 0 && reaper < SlotCap)
            Table[reaper].LastWaitStatus = Table[pid].ExitCode;
        AccountReap(pid, reaper);      // its CPU time goes to the reaper (rusage)
        TimerReset(pid);               // its ITIMER_REAL
        Table[pid].Parent = -1;
        Table[pid].ExitCode = 0;
        Table[pid].PendingReap = -1;
        Table[pid].LastWaitStatus = 0;
        // Signals: a reused pid slot must not inherit whichever handler
        // table/pending mask the PREVIOUS occupant left behind - real
        // hygiene, not defensive-only, since SignalHandler/PendingSignalMask
        // are otherwise never touched by anything else at process death.
        Signal.ResetAllForProcess(pid);
        // Defensive only - by the time Reap runs these should already be
        // WAITREASON_NONE/0 via Wake/KillOne/WakeWaitingParent, never
        // load-bearing here, just hygiene for pid-slot reuse.
        Table[pid].WaitReason = WAITREASON_NONE;
        Table[pid].WaitObject = 0;
        SetState(pid, STATE_EMPTY);
        Capability.Clear(pid);

        if (ProcessCount > 0)
            ProcessCount = ProcessCount - 1;
        Prof.Add(7, pt1);

        Terminal.Write("Process: reaped pid=");
        Terminal.Write(pid);
        Terminal.WriteLine();
    }

    /// <summary>
    /// Reap a child deferred while the parent was blocked in Wait.
    /// Must execute while the parent owns the active CR3.
    /// </summary>
    public static void ReapPending(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return;

        int child = Table[pid].PendingReap;
        if (child < 0)
            return;

        Table[pid].PendingReap = -1;
        if (Table[child].State == STATE_DEAD && Table[child].Parent == pid)
            Reap(child);
    }

    /// <summary>
    /// Kill child process(es). pid==-1 kills all children of caller.
    /// Only the parent (or a CAP_KILL holder) may kill; init never. Marks
    /// DEAD; the parent must Wait to reap.
    /// </summary>
    public static int Kill(int pid)
    {
        int self = GetCurrentId();
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (pid == INIT_PID)
            return Capability.Fail(Capability.EPERM);
        // POSIX: signal own process group/children freely; others need privilege
        if (pid != -1 && pid != self)
        {
            if (pid < 0 || pid >= SlotCap)
                return Capability.Fail(Capability.EINVAL);
            if (Table[pid].Parent != self && Capability.Has(self, Capability.CAP_KILL) == 0)
                return Capability.Fail(Capability.EPERM);
        }
        if (pid == -1)
        {
            int n = 0;
            int i = 0;
            while (i < SlotCap)
            {
                if (i != self && Table[i].Parent == self)
                {
                    int st = Table[i].State;
                    if (st == STATE_READY || st == STATE_RUNNING || st == STATE_BLOCKED)
                    {
                        if (KillOne(i) == 0)
                            n = n + 1;
                    }
                }
                i = i + 1;
            }
            return n;
        }
        if (pid < 0 || pid >= SlotCap)
            return Capability.Fail(Capability.EINVAL);
        if (pid == self)
        {
            ExitCurrentWith(128 + Signal.SIGKILL);
            return 0;
        }
        // Same rule as the check above (it used to be parent-only here,
        // which silently voided CAP_KILL). Parent is -1 once a slot is
        // reaped and orphans move to init (ReparentChildrenToInit), so a
        // reused pid never makes its new holder the "parent" of anything.
        if (Table[pid].Parent != self && Capability.Has(self, Capability.CAP_KILL) == 0)
            return Capability.Fail(Capability.EPERM);
        if (KillOne(pid) != 0)
            return -1;
        return 1;
    }

    /// <summary>
    /// Kill another process. The whole teardown - state check through
    /// STATE_DEAD and the parent wake-up - is one interrupts-off section, so
    /// no tick can dispatch pid half torn down. Today every caller already
    /// runs with IF=0 (syscalls enter through an interrupt gate), but that
    /// is a property of the callers; this makes it a property of KillOne.
    /// No DYING state is needed: nothing can observe the intermediate steps.
    /// </summary>
    private static int KillOne(int pid)
    {
        return KillOneWith(pid, 128 + Signal.SIGKILL);
    }

    /// <summary>KillOne with the exit status the parent's Wait will see
    /// (128 + the signal that killed it).</summary>
    private static int KillOneWith(int pid, int status)
    {
        int flags = X64.SaveFlagsAndCli();
        int r = KillOneLocked(pid, status);
        X64.RestoreFlags(flags);
        return r;
    }

    private static int KillOneLocked(int pid, int status)
    {
        if (IsThread(pid) != 0)
            pid = MmOf(pid);   // a thread's death sentence is its process's (Thread.cs)
        if (pid == INIT_PID || pid == fsServerPid || (IsSystemServer(pid) != 0 && svcForceKill == 0))
            return -1;   // init and the system servers are never killed (SVC_RESTART aside)
        int st = Table[pid].State;
        if (st == STATE_EMPTY || st == STATE_DEAD)
            return -1;
        // SMP: off any other CPU first - nothing below may run under a CPU
        // still executing pid or one of its threads (its memory, stacks and
        // slots go). A CPU that does not answer (StopRemote 0): nothing is
        // torn down now - the kill is retried (RetryKills, the BSP's tick)
        if (StopGroup(pid) == 0)
        {
            DeferKill(pid, status);
            return 0;                    // recorded in pid's own block: it cannot be lost
        }
        if (Table[pid].KillPending != 0)
        {
            Table[pid].KillPending = 0;
            killsPending = killsPending - 1;
        }
        // its own exit work first (robust list, clear_child_tid), in its
        // address space; then its threads go with it - never the caller
        ThreadUserExitAs(pid);
        KillThreadsOf(pid, GetCurrentId());
        VforkOnDeath(pid);             // a borrowed address space goes back (ProcessVfork.cs)
        if (Table != null)
            Table[pid].LeaderExited = 0;
        // Waiter state first: nothing closed below may find and wake pid.
        RemoveFromAllWaitQueues(pid);
        // Out of the ready or sleep queue, whichever holds it.
        Scheduler.Remove(pid);
        FsOnDeath(pid);
        SHM.DetachAllForProcess(pid);
        ReparentChildrenToInit(pid);
        SetState(pid, STATE_DEAD);
        Table[pid].ExitCode = status;
        Table[pid].SleepUntil = 0;
        Table[pid].WaitTarget = -2;
        Table[pid].WaitReason = WAITREASON_NONE;
        Table[pid].WaitObject = 0;
        Terminal.Write("Process: killed pid=");
        Terminal.Write(pid);
        Terminal.WriteLine();
        WakeWaitingParent(pid);
        return 0;
    }

    // ---- kills a CPU did not let happen yet (SMP.StopRemote gave up) ----
    // Kept in the process's own block (KillPending): one per process, so
    // never full - the 16-entry table of before dropped a kill when it was
    // full while KillOneLocked still reported it done (64 CPUs, thread groups).
    // The slot is not reused meanwhile: the process is not dead yet.
    private static int killsPending;            // blocks with KillPending set
    private static int killRetries;             // deferred kills since boot
    private static int stopFailLeft;            // PI_PROC 10: StopGroup fails this many more times (test)

    // pid and every thread of its group off every other CPU: 1, or 0 if a
    // CPU did not answer (then nothing of the group may be freed yet)
    private static int StopGroup(int pid)
    {
        if (stopFailLeft > 0)
        {
            stopFailLeft = stopFailLeft - 1;
            return 0;                           // injected: a CPU that does not answer (`test proclist`)
        }
        int ok = SMP.StopRemote(pid);
        if (Table == null || GroupSizeOf(pid) <= 1)
            return ok;
        int self = GetCurrentId();
        int t = 1;
        while (t < SlotCap)
        {
            if (t != pid && t != self && Table[t].ThreadLeader == pid + 1
                && Table[t].State != STATE_EMPTY && Table[t].State != STATE_DEAD
                && SMP.StopRemote(t) == 0)
                ok = 0;
            t = t + 1;
        }
        return ok;
    }

    private static void DeferKill(int pid, int status)
    {
        killRetries = killRetries + 1;
        if (Table[pid].KillPending != 0)
            return;                             // deferred already (the first status stands)
        Table[pid].KillPending = status + 1;
        killsPending = killsPending + 1;
        Terminal.Write("Process: kill of pid=");
        Terminal.Write(pid);
        Terminal.WriteLine(" deferred (a CPU did not let it go)");
    }

    /// <summary>The BSP's tick: the deferred kills, tried again (StopRemote
    /// asks again; it waits up to its limits - in practice the CPU has
    /// answered by now, or the process is gone already). A kill that is
    /// deferred again stays recorded.</summary>
    public static void RetryKills()
    {
        if (killsPending <= 0 || Table == null)
            return;
        int p = 1;
        while (p < SlotCap)
        {
            int k = Table[p].KillPending;
            if (k != 0 && GroupRuns(p) == 0)
            {
                int st = Table[p].State;
                if (st != STATE_EMPTY && st != STATE_DEAD)
                    KillOneLocked(p, k - 1);   // clears it, or defers it again
                else
                {
                    Table[p].KillPending = 0;   // it ended meanwhile
                    killsPending = killsPending - 1;
                }
            }
            p = p + 1;
        }
    }

    /// <summary>PI_PROC 10 (CAP_SYS_ADMIN): StopGroup fails the next n times,
    /// as when a CPU does not answer; 11: kills deferred now; 12: deferred
    /// since boot.</summary>
    public static int KillInfo(int what, int arg)
    {
        if (what == 10)
        {
            if (Capability.Has(MemOf(GetCurrentId()), Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            stopFailLeft = arg < 0 ? 0 : arg;
            return 0;
        }
        if (what == 11)
            return killsPending;
        return killRetries;
    }

    // 1 if another CPU runs pid or one of its threads now
    private static int GroupRuns(int pid)
    {
        if (SMP.RunsAnywhere(pid) != 0)
            return 1;
        int t = 1;
        while (Table != null && t < SlotCap)
        {
            if (t != pid && Table[t].ThreadLeader == pid + 1 && Table[t].State != STATE_EMPTY
                && SMP.RunsAnywhere(t) != 0)
                return 1;
            t = t + 1;
        }
        return 0;
    }

    public static int DeferredKills() { return killRetries; }

    // ---- the fork invariant ----
    // After fork the child is a logical clone of the parent - everything a
    // program can observe is equal - except what POSIX makes different:
    // its pid, its parent, fork's return value (0), an empty pending-signal
    // set, no reaped-child status, and its own signal-stack / trampoline
    // frames (same content, own copy). VerifyForkClone checks exactly that
    // on EVERY fork; a difference is a kernel bug, counted in forkBugs and
    // reported by every CheckWaitInvariants (SYS_WAITQ_CHECK).
    private static int forkChecks;
    private static int forkBugs;

    public static int ForkChecks()
    {
        return forkChecks;
    }

    public static int ForkBugs()
    {
        return forkBugs;
    }

    private static void CopySignalStack(long parentCr3, long childCr3)
    {
        long src = AddressSpace.Translate(parentCr3, VMA.SignalStackPage);
        long dst = AddressSpace.Translate(childCr3, VMA.SignalStackPage);
        if (src != 0 && dst != 0)
            Memory.CopyPage(src, dst);
    }

    private const long PTE_COMPARE = Paging.Present | Paging.User | Paging.Writable | Paging.Cow | Paging.NxBit;

    private static int VerifyForkClone(int parent, int child)
    {
        int bad = 0;
        // 1 the process image and its windows
        if (Table[child].ImageStart != Table[parent].ImageStart || Table[child].ImageEnd != Table[parent].ImageEnd
            || Table[child].HeapStart != Table[parent].HeapStart || Table[child].HeapEnd != Table[parent].HeapEnd
            || Table[child].UserStackVirt != Table[parent].UserStackVirt || Table[child].UserStackTop != Table[parent].UserStackTop
            || Table[child].EntryPoint != Table[parent].EntryPoint)
            bad = bad + IpcViolation(31, child, parent);
        // 2 what POSIX says is fresh in the child
        // (a child the VFS server still has to give its fds is held: BLOCKED
        // in WAITREASON_FSHOLD instead of READY)
        int fresh = 0;
        if (Table[child].State == STATE_READY && Table[child].WaitReason == WAITREASON_NONE)
            fresh = 1;
        if (Table[child].State == STATE_BLOCKED && Table[child].WaitReason == WAITREASON_FSHOLD)
            fresh = 1;
        if (Table[child].Parent != parent || fresh == 0
            || Table[child].SleepUntil != 0 || Table[child].PendingReap != -1 || Table[child].ExitCode != 0
            || Table[child].LastWaitStatus != 0)
            bad = bad + IpcViolation(32, child, parent);
        // 3-8 argv, signals, credentials, fds, mappings, shared memory
        if (SameArgv(parent, child) == 0)
            bad = bad + IpcViolation(33, child, parent);
        if (Signal.SameAfterFork(parent, child) == 0)
            bad = bad + IpcViolation(34, child, parent);
        if (Capability.SameAfterFork(parent, child) == 0)
            bad = bad + IpcViolation(35, child, parent);
        if (FsSameStdio(parent, child) == 0)   // the fd tables themselves: checked by the VFS server
            bad = bad + IpcViolation(36, child, parent);
        if (VMA.SameRowsAfterFork(parent, child) == 0)
            bad = bad + IpcViolation(37, child, parent);
        if (SHM.SameAfterFork(parent, child) == 0)
            bad = bad + IpcViolation(38, child, parent);
        // 9 registers: equal, except fork's return value
        long pc = ContextAddr(parent);
        long cc = ContextAddr(child);
        int i = 0;
        while (i < M12.Abi.ProcessContext.CTX_SIZE)
        {
            long cv = Memory.ReadU64(cc + i);
            if (i == M12.Abi.ProcessContext.CTX_RAX)
            {
                if (cv != 0)
                    bad = bad + IpcViolation(39, child, i);
            }
            else if (cv != Memory.ReadU64(pc + i))
                bad = bad + IpcViolation(39, child, i);
            i = i + 8;
        }
        // 10 user memory: the same pages, with the same frames and
        // permission bits (COW-shared by now on both sides)
        long pcr3 = Table[parent].Cr3;
        long ccr3 = Table[child].Cr3;
        bad = bad + CompareMappings(pcr3, ccr3, Table[parent].ImageStart, Table[parent].ImageEnd, child);
        bad = bad + CompareMappings(pcr3, ccr3, Table[parent].HeapStart, Table[parent].HeapEnd, child);
        bad = bad + CompareMappings(pcr3, ccr3, Table[parent].UserStackVirt, Table[parent].UserStackTop, child);
        bad = bad + CompareMappings(pcr3, ccr3, AddressSpace.ShmBase, AddressSpace.ShmWindowEnd, child);
        bad = bad + CompareMappings(pcr3, ccr3, VMA.SignalWindowEnd, AddressSpace.MmapWindowEnd, child);
        bad = bad + CompareMappings(pcr3, ccr3, AddressSpace.HighBase, AddressSpace.HighEnd, child);
        // the signal window: present on both sides, own frames, same bits
        int sw = VMA.SignalTrampolineBase;
        while (sw < VMA.SignalWindowEnd)
        {
            long pp = AddressSpace.ReadPte(pcr3, sw);
            long cp = AddressSpace.ReadPte(ccr3, sw);
            if (pp != 0 && (cp == 0 || (cp & PTE_COMPARE) != (pp & PTE_COMPARE)
                || (cp & Paging.PhysMask) == (pp & Paging.PhysMask)))
                bad = bad + IpcViolation(40, child, sw);
            sw = sw + Memory.FrameSize;
        }
        return bad;
    }

    /// <summary>PI_SMP 168: CompareMappings on two address spaces made here -
    /// pages on both sides of a 2 MB and a 1 GB border, a page table on one side
    /// only, an empty one, another frame, other permission bits. 0, the first
    /// step that counted wrong, or -1 (no memory).</summary>
    public static int CompareTest()
    {
        const int F = Memory.FrameSize;
        long g = AddressSpace.HighBase + 0x40000000;     // a 1 GB border
        long m = g + 0x40000000 + 0x200000;              // a 2 MB one
        long p = AddressSpace.Create(KernelCr3, 0, 0, AddressSpace.UserStackEnd);
        long c = AddressSpace.Create(KernelCr3, 0, 0, AddressSpace.UserStackEnd);
        long f = Memory.AllocFrame();
        long f2 = Memory.AllocFrame();
        int r = p == 0 || c == 0 || f == 0 || f2 == 0 ? -1 : 0;
        int rw = Paging.Present | Paging.User | Paging.Writable;
        int i = 0;
        while (i < 4 && r == 0)
        {
            long at = (i < 2 ? g : m) - ((i & 1) == 0 ? F : 0);      // the page before each border, the page after
            if (AddressSpace.Map(p, at, f, rw) != 0 || AddressSpace.Map(c, at, f, rw) != 0)
                r = -1;
            i = i + 1;
        }
        if (r == 0 && Differ(p, c) != 0)
            r = 1;
        // both have a table: a page only one of them maps
        i = 0;
        while (i < 4 && r == 0)
        {
            long at = (i < 2 ? g : m) - ((i & 1) == 0 ? F : 0);
            AddressSpace.Unmap(c, at);
            if (Differ(p, c) != 1 || Differ(c, p) != 1)
                r = 2 + i;
            if (AddressSpace.Map(c, at, f, rw) != 0)
                r = -1;
            i = i + 1;
        }
        // the end of the range: the page after the 1 GB border is not in it
        if (r == 0)
        {
            AddressSpace.Unmap(c, g);
            if (CompareMappings(p, c, AddressSpace.HighBase, g, -1) != 0 || CompareMappings(p, c, AddressSpace.HighBase, g + F, -1) != 1)
                r = 6;
            if (AddressSpace.Map(c, g, f, rw) != 0)
                r = -1;
        }
        // one has a table (and a directory) the other has not
        long far = g + 5L * 0x40000000;
        if (r == 0 && AddressSpace.Map(p, far, f, rw) != 0)
            r = -1;
        if (r == 0 && (AddressSpace.SourcePt(p, far) == 0 || AddressSpace.SourcePt(c, far) != 0 || Differ(p, c) != 1 || Differ(c, p) != 1))
            r = 7;
        // ... an empty one: the same memory
        if (r == 0)
        {
            AddressSpace.Unmap(p, far);
            if (AddressSpace.SourcePt(p, far) == 0 || Differ(p, c) != 0 || Differ(c, p) != 0)
                r = 8;
        }
        if (r == 0 && (AddressSpace.Map(c, m, f2, rw) != 0 || Differ(p, c) != 1))
            r = 9;
        if (r == 0 && (AddressSpace.Map(c, m, f, rw & ~Paging.Writable) != 0 || Differ(p, c) != 1))
            r = 10;
        if (p != 0)
            AddressSpace.Free(p);
        if (c != 0)
            AddressSpace.Free(c);
        if (f != 0)
            Memory.ReleaseFrame(f);
        if (f2 != 0)
            Memory.ReleaseFrame(f2);
        return r;
    }

    private static int Differ(long a, long b)
    {
        return CompareMappings(a, b, AddressSpace.HighBase, AddressSpace.HighEnd, -1);
    }

    private static int CompareMappings(long pcr3, long ccr3, long start, long end, int child)
    {
        int bad = 0;
        long page = start & -Memory.FrameSize;
        while (page < end)
        {
            // past the holes of both (a page either side maps is compared)
            long np = AddressSpace.NextTablePage(pcr3, page, end);
            long nc = AddressSpace.NextTablePage(ccr3, page, end);
            page = np < nc ? np : nc;
            if (page >= end)
                break;
            // a page table at a time (as CloneRange). munmap leaves its page
            // tables, empty, until the process ends: with six walks a page, a
            // process that had mapped and unmapped 6 GB held the big kernel
            // lock 6.5 s in every fork (`test himem` 115)
            long pieceEnd = AddressSpace.PieceEnd(page, end);
            long ppt = AddressSpace.SourcePt(pcr3, page);
            long cpt = AddressSpace.SourcePt(ccr3, page);
            while (page < pieceEnd)
            {
                long at = ((page >> 12) & 511) * 8;
                long pp = ppt != 0 ? Memory.ReadU64(ppt + at) : 0;
                long cp = cpt != 0 ? Memory.ReadU64(cpt + at) : 0;
                if ((pp & Paging.Present) == 0)
                    pp = 0;
                if ((cp & Paging.Present) == 0)
                    cp = 0;
                int rule = 0;
                if ((pp == 0 && cp != 0) || (pp != 0 && cp == 0))
                    rule = 41;
                else if (pp != 0 && ((pp & Paging.PhysMask) != (cp & Paging.PhysMask)
                         || (pp & PTE_COMPARE) != (cp & PTE_COMPARE)))
                    rule = 42;
                if (rule != 0)
                    bad = bad + (child < 0 ? 1 : IpcViolation(rule, child, (int)page));   // the low half (a report); child -1: CompareTest
                page = page + Memory.FrameSize;
            }
        }
        return bad;
    }
}
