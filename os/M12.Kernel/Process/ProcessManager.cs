using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// Process management: create, address space, wait/reap, context switch.
/// Scheduling policy lives in Scheduler; privileges in Capability.
/// </summary>
public static partial class Process
{
    // Process is one static class split across Process/Process*.cs by
    // concern. This file: constants, the process table (Table, CurrentPid,
    // ProcessCount, KernelCr3), getters, the in-image entry whitelist, the
    // intrinsic entry stubs and the state machine. Invariant: every state
    // change goes through SetState, which rejects illegal transitions
    // (IsLegalTransition). Other files change Table rows only through the
    // helpers of the file that owns that concern - `partial` does not 
    // enforce this, the file headers state it.

    // Slots (docs/EN/ProcessList.md step 6): there is no process table size.
    // SLOTS_AT_BOOT slots are made at boot, more on demand (GrowSlots, by
    // doubling) up to SLOT_LIMIT; SlotCap is how many exist now.
    public const int SLOTS_AT_BOOT = M12.Abi.KernelConstants.SLOTS_AT_BOOT;
    public const int SLOT_LIMIT = M12.Abi.KernelConstants.SLOT_LIMIT;
    // Init. Every orphan is reparented here, so it must never become a
    // zombie itself: kill/signals targeting it are refused, and its own
    // exit or fatal fault halts the system (see InitDied).
    public const int INIT_PID = 1;
    public const int STATE_EMPTY = 0;
    public const int STATE_READY = 1;
    public const int STATE_RUNNING = 2;
    public const int STATE_DEAD = 3;      // zombie until Wait reaps
    public const int STATE_BLOCKED = 4;

    // ---- Process metadata (one slot per pid) ----
    //
    // explicit ownership: this used to be sixteen separate parallel
    // int[] arrays (Cr3[pid], State[pid], Parent[pid], ...), each one on its
    // own line with no grouping beyond a shared comment - a pattern repeated
    // (with its own array-per-field style) across IPC.cs/VFS/Capability.cs/
    // Scheduler.cs too. Nothing there was ever *wrong* - the table size was
    // fixed at boot then, so a parallel array is exactly as valid a representation
    // as an array of structs - but which fields belong to "one process" was
    // only implicit (the same index into N unrelated arrays), not something
    // the type system could ever check or a reader could see in one place.
    //
    // ProcessControlBlock makes that ownership explicit: everything that
    // describes one process now lives in one place, and Table[pid] IS a
    // process's control block, not "index pid into sixteen arrays and hope
    // they're all still in sync".
    //
    // The process model (the List migration, step 2 - docs/EN/ProcessList.md):
    // a class, one object per slot, so the same object is in Table[slot] and
    // - while the slot is in use - in the registry list (ProcessRegistry.cs),
    // and is reached by its Pid there. Slot = where it is stored (today the
    // number the rest of the kernel and user space still use); Pid = its
    // identity, from a counter of its own, never reused while the object is
    // registered (a zombie included). Table[slot].Field reads and writes as
    // before. The objects are made by NewBlock - SLOTS_AT_BOOT in
    // Initialize, more by GrowSlots when a creation finds no free slot (step
    // 6; syscall context, never in an interrupt). Step 4: the per-slot side tables of the Process files are fields
    // here (Signal, IPC, VMA, SHM and Capability keep their own tables).
    private sealed class ProcessControlBlock
    {
        public int Slot;             // its index in Table (fixed for the object's life)
        public int Pid;              // its identity while registered, 0 while the slot is free
        public int Birth;            // a serial of its own, never another's (Register): Pid + Birth is one process for good
        public int KillPending;      // a kill a CPU did not let happen yet: its status + 1, 0 = none (RetryKills)
        // 64-bit physical addressing: Cr3/KernelStackPhys
        // are real physical addresses (PML4 table location; kernel-stack
        // frame), and KernelStackTop is that frame's address used directly
        // as a ring-0 RSP through the identity map - all three can now
        // exceed the old 1GB/4GB ceiling (see Memory.MaxPhysMemSize),
        // exactly the same reasoning as SleepUntil below.
        public long Cr3;             // AddressSpace handle (PML4 phys)
        public long KernelStackTop;
        public long KernelStackPhys;
        public int UserStackTop;     // virtual top of user stack
        public int Argc;             // argv count (Execve)
        public int Envc;             // envp strings after argv in the arg slots (LAL execve)
        public int UserStackVirt;    // virtual base of user stack
        public int EntryPoint;
        public int State;
        public int Parent;
        public int ExitCode;
        public int LastWaitStatus;   // ExitCode of the last child this process reaped (SYS_WAIT_STATUS)
        public int WaitTarget;       // while BLOCKED in Wait: pid or -1 (any child)
        public int PendingReap;      // child to reap after parent is back in its own CR3
        public int ImageStart;       // private user image [start, end)
        public int ImageEnd;
        public long HeapStart;       // the sbrk heap (the high window)
        public long HeapEnd;
        // Real i64/u64 kernel migration: long, matching
        // Clock.NowMs (a 64-bit millisecond count; once PIT.Ticks, an int32
        // wraparound bug this fixes - a 24.8-day-uptime deadline
        // comparison silently breaking is exactly the class of bug a
        // sleeping process's own deadline must never hit).
        public long SleepUntil;      // deadline while sleeping (Clock.NowUs); 0 = not sleeping
        public int WaitReason;       // WAITREASON_* while BLOCKED; WAITREASON_NONE otherwise - see that const's own doc comment
        public int WaitObject;       // meaning depends on WaitReason (port id, pipe slot, child pid, ...); 0 when not meaningful
        public int Pgid;             // process group (ProcessGroup.cs)
        public int Sid;              // session
        public int StopSig;          // job control: the signal that stopped it
        public int StopUnreported;   // 1 = stopped, not yet reported to a waitpid(WUNTRACED)
        public int GroupStopSig;     // (a leader with threads) a group stop under way: its signal, 0 none (TryGroupStop)
        public int StopState;        // 0 running, 1 stopped while blocked (still in its wait), 2 stopped (WAITREASON_STOPPED)
        public int WaitOptions;      // while BLOCKED in waitpid: WNOHANG | WUNTRACED
        public int ExHandler;        // SYS_EX_HANDLER: user routine a #DE / null-page #PF resumes at (0 = kill)
        public long ExDepthAddr;        // ... only while the user word here (TCB_EX_SP) is non-zero

        // ---- step 4: what were side tables indexed by slot (docs/EN/ProcessList.md),
        // grouped by the file that owns them; idle values set by NewBlock ----
        // ProcessArgs.cs / ProcessCwd.cs / ProcessSignal.cs / ProcessWait.cs
        public long[] ArgFrame;      // the argument block's frames (ArgPages, allocated with the object)
        public int ArgBytes;         // used bytes of the block
        public byte[] CwdBuf;        // the working directory (CWD_MAX bytes)
        public int CwdLen;
        public int CurrentSyscall;   // syscall being executed, -1 none
        public int InterruptedSyscall; // syscall a signal interrupted, -1 none
        public int RetSet;           // results set during the current block
        // ProcessAccounting.cs / ProcessTimer.cs / ProcessNotify.cs / ProcessVfork.cs / ProcessSvc.cs
        public long CpuTicks;        // ticks its process ran
        public long ChildTicks;      // ticks of its reaped children (and theirs)
        public long WaitedUs;        // the time it was READY and no CPU ran it
        public long ChildWaitedUs;   // the same of its reaped children (and theirs)
        public long LastWaitTicks;   // the total of the child its last wait reaped
        public long AlarmEnd;        // tick SIGALRM is due, 0 = disarmed
        public long AlarmInterval;   // re-arm interval in ms, 0 = one shot
        public int NotifyBits;
        public int NotifyOnMsg;      // NotifyWait's flags 1 (mailbox) | 2 (ports), while blocked in it
        public int VforkMem;         // (a vfork child) owner of the borrowed address space + 1, 0 = none
        public int VforkWaiter;      // (a vfork child) the blocked caller + 1
        public int SvcIsServer;
        public int SvcAlarmPort;     // -1 = none
        public int SvcAlarmMsg;
        public long SvcAlarmAt;
        // Thread.cs / LalSignal.cs
        public int ThreadLeader;     // leader + 1 of a thread, 0 = its own leader (a process)
        public int Held;             // 1 = TC_STOP holds it outside user code (NativeThread.cs)
        public int HoldOwner;        // (a leader) the thread that stopped the program + 1, 0 none
        public int GroupSize;        // (a leader) live members, the leader included (0 = 1)
        public int LeaderExited;     // (a leader) 1: exit() with threads left - waits for them
        public long RobustHead;      // set_robust_list
        public int FutexSeq;         // arrival order of a waiter (FIFO wakes)
        public int FutexMm;          // the address space it waits in
        public long FutexAddr;       // the futex word it waits on (64 bits, step 4.4)
        public int FutexBits;        // FUTEX_WAIT_BITSET mask
        public long AltSp;
        public long AltSize;
        public int AltFlags;         // SS_AUTODISARM (the only flag kept)
        // ProcessLal.cs
        public int LalPollPhase;    // poll/select: 0 a fresh call, 1 sleep next, 2 asking again
        public long LalPollEnd;     // its deadline (ticks), -1 none
        public int LalPollMasked;   // ppoll/pselect6 with a mask: 1 while it waits with it
        public int LalPollSaved;    // the mask to restore when the call ends
        public long LalSelRd;       // select: its read / write fd_sets and their bytes (0: poll) -
        public long LalSelWr;       // emptied when it times out
        public int LalSelBytes;
        public int LalPost;
        public long LalStatusPtr;   // wait4's int* status
        public long LalRusagePtr;   // wait4's struct rusage *
        public int LalNr;           // the Linux number of the LAL syscall in flight
        public long LalRemPtr;      // nanosleep's rem (LP_SLEEP)
        public long LalSleepEnd;    // its wake-up tick
        public long LalClearTid;    // set_tid_address: zeroed at exit (64 bits, step 4.5)
        public int LalLast;         // 1: its syscalls are LAL ones (`syscall`) - restarts re-issue LalNr
        public long LalMapAt;       // a file mapping being read in (LP_MMAP)
        public int LalMapLen;
        public int LalMapProt;
        public long LalMapOff;      // its file offset (LP_MMAPSH: the page cache needs it)
        // ProcessFs.cs (the VFS server's view of this client)
        public int FsState;
        public int FsKind;
        public int FsSeqOf;
        public int FsNum;
        public long FsA1;                        // 64 bits: a buffer above 4 GB (step 4.4)
        public long FsA2;
        public long FsA3;
        public int FsPathMask;
        public long FsOther;         // 64 bits (step 4.9): select's write set, a socket pointer
        public long FsX1;            // SYS_SOCKCALL arguments 4..6 (VR_X1..VR_X3), 64 bits
        public long FsX2;
        public long FsX3;
        public int FsCancel;
        public int FsKnown;          // the server may hold state for this slot
        public int FsExitPending;
        public int FsStdio;
        public int FsBarrierNum;
        public int FsAux;
        public int FsPathSet;
        public long[] FsPathFrame;   // 2 frames: copied path strings
        // step 5: the machine area (process.asm) - saved context, FS base, FPU image
        public long MachineArea;     // its frame (identity-mapped), also in the table at MACHINE_AREA_TABLE
    }

    /// <summary>A control block for slot with every field at its idle value
    /// and the memory it owns (the argument block's frames, the working
    /// directory, the path frames' slots, its machine area; null when there is no memory.
    /// Never called in an interrupt.</summary>
    private static ProcessControlBlock NewBlock(int slot)
    {
        ProcessControlBlock b = new ProcessControlBlock();
        b.Slot = slot;
        b.ArgFrame = new long[ArgPages];
        if (ArgFramesAlloc(b.ArgFrame) == 0)
            return null;
        b.MachineArea = Memory.AllocFrame();
        if (b.MachineArea == 0)
        {
            ArgFramesFree(b.ArgFrame);
            return null;
        }
        Memory.ZeroPage(b.MachineArea);
        Memory.WriteU64(M12.Abi.KernelConstants.MACHINE_AREA_TABLE + (long)slot * 8, b.MachineArea);
        b.CwdBuf = new byte[CWD_MAX];
        b.FsPathFrame = new long[2];
        b.Parent = -1;
        b.WaitTarget = -2;
        b.PendingReap = -1;
        b.CurrentSyscall = -1;
        b.InterruptedSyscall = -1;
        b.SvcAlarmPort = -1;
        return b;
    }

    private static ProcessControlBlock[] Table;

    /// <summary>Slots made so far (Table.Length): every slot-indexed loop runs
    /// to here. Grows on demand up to SLOT_LIMIT (GrowSlots).</summary>
    public static int SlotCap = SLOTS_AT_BOOT;
    private static int slotGrowths;          // times GrowSlots made more (PI_PROC 8)

    /// <summary>A free slot for a new process or thread - slot 0 never is one
    /// (no process ever has it) - growing the table when none is left; -1
    /// when SLOT_LIMIT slots are in use or there is no memory (EAGAIN).</summary>
    private static int FreeSlot()
    {
        while (true)
        {
            int s = 1;
            while (s < SlotCap)
            {
                if (Table[s].State == STATE_EMPTY)
                    return s;
                s = s + 1;
            }
            if (GrowSlots() == 0)
                return -1;
        }
    }

    /// <summary>a, made n long: its entries kept, the new ones 0 (a null: all new).
    /// The tables that grow with the slots use it (GrowSlots).</summary>
    /// <summary>A copy of a, n long (the rest zero); null when the kernel
    /// heap cannot give it - the caller keeps a (every Grow is all or
    /// nothing: no table is published before all of them are had).</summary>
    public static int[] GrowInts(int[] a, int n)
    {
        int[] b = new int[n];
        if (b == null)
            return null;
        if (a != null)
        {
            int m = a.Length;
            if (m > n)
                m = n;
            int i = 0;
            while (i < m)
            {
                b[i] = a[i];
                i = i + 1;
            }
        }
        return b;
    }

    public static long[] GrowLongs(long[] a, int n)
    {
        long[] b = new long[n];
        if (b == null)
            return null;
        if (a != null)
        {
            int m = a.Length;
            if (m > n)
                m = n;
            int i = 0;
            while (i < m)
            {
                b[i] = a[i];
                i = i + 1;
            }
        }
        return b;
    }

    /// <summary>No slot left: twice as many (at most SLOT_LIMIT) - new control
    /// blocks, and every table that is indexed by slot and not sized by
    /// SLOT_LIMIT grows with them (Signal, IPC, VMA). Syscall context,
    /// interrupts off: nothing sees a half-grown state. 1 = grown, 0 = at the
    /// limit or no memory for even one more block.</summary>
    private static int GrowSlots()
    {
        int old = SlotCap;
        if (old >= SLOT_LIMIT)
            return 0;
        int cap = old * 2;
        if (cap > SLOT_LIMIT)
            cap = SLOT_LIMIT;
        ProcessControlBlock[] t = new ProcessControlBlock[cap];
        int i = 0;
        while (i < old)
        {
            t[i] = Table[i];
            i = i + 1;
        }
        while (i < cap)
        {
            t[i] = NewBlock(i);
            if (t[i] == null)
                break;                       // no memory: as many as were made
            i = i + 1;
        }
        if (i == old)
            return 0;
        cap = i;
        Table = t;                           // first: the tables below look slots up (MmOf)
        // each table grows all or nothing; one that cannot (the kernel heap
        // is full) leaves SlotCap as it was - the tables that did grow are
        // only longer, and a later try grows the rest (EAGAIN meanwhile)
        if (Signal.Grow(cap) == 0 || IPC.Grow(cap) == 0 || VMA.Grow(cap) == 0)
            return 0;
        int s = old;
        while (s < cap)
        {
            CwdReset(s);
            s = s + 1;
        }
        SlotCap = cap;
        slotGrowths = slotGrowths + 1;
        return 1;
    }

    private static int CurrentPid;
    private static int ProcessCount;
    private static long KernelCr3;

    private static int[] AllowedEntries;
    private static int AllowedCount;
    private const int MAX_ENTRIES = 16;

    public static void Initialize()
    {
        Table = new ProcessControlBlock[SLOTS_AT_BOOT];
        int z = 0;
        while (z < M12.Abi.KernelConstants.SLOT_LIMIT)
        {
            Memory.WriteU64(M12.Abi.KernelConstants.MACHINE_AREA_TABLE + (long)z * 8, 0);   // no machine areas yet
            z = z + 1;
        }
        RegistryInit();

        int i = 0;
        while (i < SLOTS_AT_BOOT)
        {
            Table[i] = NewBlock(i);
            if (Table[i] == null)
            {
                PanicScreen.Stop("FATAL: no memory for the process table");
            }
            SetState(i, STATE_EMPTY);
            Table[i].Parent = -1;
            Table[i].WaitTarget = -2;
            Table[i].PendingReap = -1;
            Table[i].ImageStart = 0;
            Table[i].ImageEnd = 0;
            Table[i].HeapStart = 0;
            Table[i].HeapEnd = 0;
            Table[i].SleepUntil = 0;
            Table[i].UserStackVirt = 0;
            i = i + 1;
        }

        CurrentPid = -1;
        ProcessCount = 0;
        ArgInit();                          // argv + envp blocks (ProcessArgs.cs)
        CwdInit();                          // working directories (ProcessCwd.cs)
        KernelCr3 = X64.ReadCR3();
        AllowedEntries = new int[MAX_ENTRIES];
        AllowedCount = 0;
        Scheduler.Initialize();
        Capability.Initialize();
        Signal.Initialize();
        Terminal.WriteLine("Process: manager ready (AddressSpace model)");
    }

    /// <summary>
    /// CR3 of the currently running process (0 if none).
    /// Used by UserAccess for strict page-table walks.
    /// </summary>
    public static long GetCurrentCr3()
    {
        if (GetCurrentId() < 0 || GetCurrentId() >= SlotCap)
            return 0;
        return Table[GetCurrentId()].Cr3;
    }

    /// <summary>The current process's ELF image [start, end) - its user
    /// image window (UserAccess.UserWindowEnd); 0, 0 if no process.</summary>
    public static int CurrentImageStart()
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return 0;
        return Table[MemOf(pid)].ImageStart;
    }

    public static int CurrentImageEnd()
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return 0;
        return Table[MemOf(pid)].ImageEnd;
    }

    /// <summary>The current process's heap [start, program break) - its user
    /// heap window: the kernel never touches memory past the break.</summary>
    public static long CurrentHeapStart()
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return 0;
        return Table[MemOf(pid)].HeapStart;
    }

    public static long CurrentHeapEnd()
    {
        int pid = GetCurrentId();
        if (pid < 0 || pid >= SlotCap)
            return 0;
        return Table[MemOf(pid)].HeapEnd;
    }

    /// <summary>Parent pid of any live pid (-1 if none / invalid).</summary>
    public static int GetParentOf(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return -1;
        int st = Table[pid].State;
        if (st == STATE_EMPTY || st == STATE_DEAD)
            return -1;
        return Table[pid].Parent;
    }

    public static int GetPpid()
    {
        if (GetCurrentId() < 0 || GetCurrentId() >= SlotCap)
            return -1;
        return Table[GetCurrentId()].Parent;
    }

    /// <summary>
    /// Shm.cs: CR3 of an ARBITRARY pid, not just the current one -
    /// GetCurrentCr3() above only covers the running process, but
    /// Ipc.SendShm's fast path needs to map pages into a *different*,
    /// currently-blocked target process's own page tables (safe to do at
    /// any time - AddressSpace.Map/Unmap switch CR3 themselves - unlike a
    /// raw Memory.WriteU32, which is why this differs from the deferred-
    /// until-my-own-CR3 pattern used for the sender-id/type/length values).
    /// </summary>
    public static long GetCr3(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return 0;
        return Table[pid].Cr3;
    }

    /// <summary>
    /// (userland GC): the virtual top of the CURRENT process's own user
    /// stack - conservative stack scanning in userland (see user_sys.asm's
    /// m12_rt_stack_top) can't read this itself the way the kernel reads
    /// tss64 directly, because UserStackTop lives in this kernel-side Table,
    /// not anywhere a ring-3 process can address - hence SYS_GET_STACK_TOP.
    /// </summary>
    public static int GetUserStackTop()
    {
        if (GetCurrentId() < 0 || GetCurrentId() >= SlotCap)
            return -1;
        return Table[GetCurrentId()].UserStackTop;
    }

    /// <summary>The slot this CPU runs (-1 none): per CPU (its area's
    /// PCPU_CURRENT through GS) once SMP.Discover set GS up; before that the
    /// one boot value.</summary>
    public static int GetCurrentId()
    {
        if (SMP.GsReady() != 0)
            return X64.GsRead32(M12.Abi.PerCpu.PCPU_CURRENT);
        return CurrentPid;
    }

    public static int GetState(int pid)
    {
        if (pid < 0 || pid >= SlotCap)
            return STATE_EMPTY;
        return Table[pid].State;
    }

    public static int GetReadyCount()
    {
        return Scheduler.ReadyCount();
    }

    /// <summary>
    /// Every blocking call (IPC receive, Wait, pipe read/write) checks this
    /// before blocking: with no process ready AND none sleeping, nothing can
    /// ever run again to wake the caller, so it fails with EAGAIN instead of
    /// hanging. A sleeper counts as future progress - it will wake on its
    /// own (this used to look at the ready queue only, so a receiver whose
    /// only peer was sleeping failed spuriously).
    /// </summary>
    public static int WouldDeadlockIfBlocked()
    {
        if (Scheduler.ReadyCount() != 0 || Scheduler.SleepingCount() != 0)
            return 0;
        // A user-space driver waiting for a notification (IRQ, console
        // stream) can still be woken by hardware or the kernel - that is
        // future progress too. Counting it avoids spurious EAGAIN from a
        // receive whose sender is, e.g., the keyboard driver.
        // SMP: a process running on another CPU is in no queue but will make
        // progress too (it may be the very sender) - without this a receive
        // got a spurious EAGAIN while its peers ran elsewhere (ipcstress).
        int self = GetCurrentId();
        int p = 0;
        while (p < SlotCap)
        {
            if (Table[p].State == STATE_BLOCKED && Table[p].WaitReason == WAITREASON_NOTIFY)
                return 0;
            if (p != self && Table[p].State == STATE_RUNNING)
                return 0;
            p = p + 1;
        }
        return 1;
    }

    public static void RegisterEntry(int entry)
    {
        if (entry == 0)
            return;
        if (AllowedCount >= MAX_ENTRIES)
            return;
        int i = 0;
        while (i < AllowedCount)
        {
            if (AllowedEntries[i] == entry)
                return;
            i = i + 1;
        }
        AllowedEntries[AllowedCount] = entry;
        AllowedCount = AllowedCount + 1;
    }

    private static int IsAllowedEntry(int entry)
    {
        int i = 0;
        while (i < AllowedCount)
        {
            if (AllowedEntries[i] == entry)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    // --- NEW: hex printer, same style as PrintNum below ---


    /// <summary>
    /// (centralized, validated state transitions): the ONE place
    /// Table[pid].State is ever written, including Initialize()'s own bulk
    /// reset (SetState(i, STATE_EMPTY) there is a harmless same-state no-op -
    /// a freshly newarr'd struct array starts zeroed, so every slot's State
    /// already reads STATE_EMPTY before that loop even runs). Every other
    /// site that used to write `Table[x].State = STATE_Y` directly - inside this file
    /// (BlockCurrent/Wake/ExitCurrent/Reap/Sleep/Wait/KillOne/SwitchTo/...)
    /// and externally from Scheduler.cs (Yield/OnTimerTick's preempt and
    /// sleep-expiry paths) - now calls this instead. An illegal transition
    /// (see IsLegalTransition) is logged and refused rather than applied -
    /// the state simply doesn't change, which is always safer than letting
    /// something like DEAD -> RUNNING silently corrupt the scheduler's
    /// invariants.
    ///
    /// Deliberately NOT renamed/split into per-transition wrapper functions
    /// (ProcessBlock/ProcessWake/ProcessMakeReady/...) - BlockCurrent(),
    /// Wake(pid), ExitCurrent(), and Reap(pid) already ARE that API and are
    /// already used everywhere; making them all funnel through this one
    /// validated primitive gets the same guarantee without a second,
    /// parallel naming scheme or touching every external caller in
    /// Scheduler.cs/Ipc.cs/VFS that already calls Process.SetState/
    /// BlockCurrent/Wake by their current names.
    /// </summary>
    public static void SetState(int pid, int st)
    {
        if (pid < 0 || pid >= SlotCap)
            return;
        int oldState = Table[pid].State;
        if (oldState != st && IsLegalTransition(oldState, st) == 0)
        {
            Terminal.Write("Process: rejected illegal state transition pid=");
            Terminal.Write(pid);
            Terminal.Write(" ");
            Terminal.Write(oldState);
            Terminal.Write("->");
            Terminal.Write(st);
            Terminal.WriteLine();
            return;
        }
        // the registry follows the one transition every creation path and
        // the reap go through: a slot taken (EMPTY -> any) gets a Pid and
        // joins the list, a slot given back (any -> EMPTY) leaves it
        if (oldState == STATE_EMPTY && st != STATE_EMPTY)
            Register(pid);
        else if (oldState != STATE_EMPTY && st == STATE_EMPTY)
            Unregister(pid);
        Table[pid].State = st;
    }

    /// <summary>
    /// The real state graph this kernel actually exercises today (verified
    /// against every call site, not guessed) - same-state "transitions"
    /// (e.g. READY->READY) are always allowed as a no-op by SetState above,
    /// checked separately from this table.
    ///
    ///   EMPTY   -> READY                 (Create/CreateFromElf: new process)
    ///   READY   -> RUNNING               (Start/SwitchTo: scheduled to run)
    ///   READY   -> DEAD                  (KillOne: killed before it ever ran)
    ///   READY   -> BLOCKED               (FsHold: a new child waits for the VFS
    ///                                     server to set up its fds)
    ///   RUNNING -> READY                 (Yield/preemption: still alive, not running right now)
    ///   RUNNING -> BLOCKED               (Wait/Sleep/BlockCurrent: voluntarily blocking)
    ///   RUNNING -> DEAD                  (ExitCurrent)
    ///   BLOCKED -> READY                 (Wake: an event it was waiting for happened)
    ///   BLOCKED -> RUNNING               (Wait/Sleep's own "nothing else is
    ///                                     ready to run" safety valve - the
    ///                                     SAME process backs its own
    ///                                     just-made BLOCKED transition out
    ///                                     again rather than actually
    ///                                     switching away to nothing)
    ///   BLOCKED -> DEAD                  (KillOne: killed while blocked)
    ///   DEAD    -> EMPTY                 (Reap: fully reclaimed)
    ///
    /// Everything else - most importantly DEAD -> RUNNING/READY/BLOCKED (a
    /// reaped-or-reaping process must never be scheduled again) and
    /// EMPTY -> anything but READY (an unused slot has no business blocking,
    /// running, or dying) - is illegal.
    /// </summary>
    private static int IsLegalTransition(int from, int to)
    {
        if (from == STATE_EMPTY)
            return to == STATE_READY ? 1 : 0;
        if (from == STATE_READY)
            return (to == STATE_RUNNING || to == STATE_DEAD || to == STATE_BLOCKED) ? 1 : 0;
        if (from == STATE_RUNNING)
            return (to == STATE_READY || to == STATE_BLOCKED || to == STATE_DEAD) ? 1 : 0;
        if (from == STATE_BLOCKED)
            return (to == STATE_READY || to == STATE_RUNNING || to == STATE_DEAD) ? 1 : 0;
        if (from == STATE_DEAD)
            return to == STATE_EMPTY ? 1 : 0;
        return 0;
    }

    private static int CheckTransition(int from, int to, int expected, int pass)
    {
        int actual = IsLegalTransition(from, to);
        if (actual != expected)
        {
            Terminal.Write("Process: state self-test FAIL from=");
            Terminal.Write(from);
            Terminal.Write(" to=");
            Terminal.Write(to);
            Terminal.Write(" expected=");
            Terminal.Write(expected);
            Terminal.Write(" actual=");
            Terminal.WriteLine(actual);
            return 0;
        }
        return pass;
    }

    /// <summary>
    /// Pure self-test of IsLegalTransition's 25-pair graph (does not touch
    /// Table[] or any real pid). Same-state pairs are expected to return 0
    /// here (IsLegalTransition never sees same-state - SetState legalizes
    /// that case one level up, before ever calling this). Dormant: not run
    /// on every boot, call manually from Kernel.Init() when this graph
    /// changes and needs re-verifying (same convention as Kernel.cs's
    /// RunGcReclaimSelfTest/RunGcOomRetrySelfTest/RunGcCoalesceSelfTest).
    /// </summary>
    private static void RunStateMachineSelfTest()
    {
        int pass = 1;

        // from EMPTY
        pass = CheckTransition(STATE_EMPTY, STATE_EMPTY, 0, pass);
        pass = CheckTransition(STATE_EMPTY, STATE_READY, 1, pass);
        pass = CheckTransition(STATE_EMPTY, STATE_RUNNING, 0, pass);
        pass = CheckTransition(STATE_EMPTY, STATE_BLOCKED, 0, pass);
        pass = CheckTransition(STATE_EMPTY, STATE_DEAD, 0, pass);

        // from READY
        pass = CheckTransition(STATE_READY, STATE_EMPTY, 0, pass);
        pass = CheckTransition(STATE_READY, STATE_READY, 0, pass);
        pass = CheckTransition(STATE_READY, STATE_RUNNING, 1, pass);
        pass = CheckTransition(STATE_READY, STATE_BLOCKED, 0, pass);
        pass = CheckTransition(STATE_READY, STATE_DEAD, 1, pass);

        // from RUNNING
        pass = CheckTransition(STATE_RUNNING, STATE_EMPTY, 0, pass);
        pass = CheckTransition(STATE_RUNNING, STATE_READY, 1, pass);
        pass = CheckTransition(STATE_RUNNING, STATE_RUNNING, 0, pass);
        pass = CheckTransition(STATE_RUNNING, STATE_BLOCKED, 1, pass);
        pass = CheckTransition(STATE_RUNNING, STATE_DEAD, 1, pass);

        // from BLOCKED
        pass = CheckTransition(STATE_BLOCKED, STATE_EMPTY, 0, pass);
        pass = CheckTransition(STATE_BLOCKED, STATE_READY, 1, pass);
        pass = CheckTransition(STATE_BLOCKED, STATE_RUNNING, 1, pass);
        pass = CheckTransition(STATE_BLOCKED, STATE_BLOCKED, 0, pass);
        pass = CheckTransition(STATE_BLOCKED, STATE_DEAD, 1, pass);

        // from DEAD
        pass = CheckTransition(STATE_DEAD, STATE_EMPTY, 1, pass);
        pass = CheckTransition(STATE_DEAD, STATE_READY, 0, pass);
        pass = CheckTransition(STATE_DEAD, STATE_RUNNING, 0, pass);
        pass = CheckTransition(STATE_DEAD, STATE_BLOCKED, 0, pass);
        pass = CheckTransition(STATE_DEAD, STATE_DEAD, 0, pass);

        if (pass != 0)
            Terminal.WriteLine("Process: state machine self-test PASS (25/25 transitions match)");
        else
            Terminal.WriteLine("Process: state machine self-test FAIL (see mismatches above)");
    }

    public static void SetCurrentId(int pid)
    {
        if (SMP.GsReady() != 0)
            X64.GsWrite32(M12.Abi.PerCpu.PCPU_CURRENT, pid);
        CurrentPid = pid;
    }

    /// <summary>pid's FPU registers are stale on every CPU that holds them
    /// (it died, or its image was rewritten): nobody saves them over its
    /// image any more. Under the big kernel lock; another CPU holding them
    /// is parked or runs something else.</summary>
    public static void FpuForgetEverywhere(int pid)
    {
        FpuForget(pid);
        int n = SMP.CpuCount();
        int c = 0;
        while (c < n)
        {
            if (CpuArea.Get(c, M12.Abi.PerCpu.PCPU_FPU_OWNER) == pid + 1)
                CpuArea.Set(c, M12.Abi.PerCpu.PCPU_FPU_OWNER, 0);
            c = c + 1;
        }
    }

    /// <summary>Bkl: this CPU drops the process it ran (being killed by
    /// the lock's holder, or found dead): onto the kernel's address space
    /// (its own may be freed), its FPU registers given up, no current -
    /// last, the value SMP.StopRemote waits for.</summary>
    public static void ParkThisCpu()
    {
        X64.GsWrite32(M12.Abi.PerCpu.PCPU_ACCT, 0);       // its process is gone
        UseKernelAddressSpace();
        FpuDropThis();
        SetCurrentId(-1);
    }

    /// <summary>The kernel's own page tables (0 before Initialize).</summary>
    public static long KernelTables()
    {
        return KernelCr3;
    }

    /// <summary>Before the kernel reads what the loader put in memory (a boot
    /// module) by its physical address in a system call: the kernel's own page
    /// tables loaded, the caller's returned for LeaveKernelTables. The loader
    /// may put it anywhere below 2 GB - also inside the user windows, which a
    /// process's tables do not map to it. Under the big kernel lock; no user
    /// pointer may be used in between.</summary>
    public static long EnterKernelTables()
    {
        long was = X64.ReadCR3();
        if (KernelCr3 != 0 && was != KernelCr3)
            X64.WriteCR3(KernelCr3);
        return was;
    }

    public static void LeaveKernelTables(long was)
    {
        if (X64.ReadCR3() != was)
            X64.WriteCR3(was);
    }

    /// <summary>This CPU on the kernel's own address space (idle, parked):
    /// it holds no process's page tables - another CPU may reap that
    /// process and free them (AddressSpace.Free) while this one idles; a
    /// CPU still on them would walk freed frames at its next interrupt.</summary>
    public static void UseKernelAddressSpace()
    {
        if (KernelCr3 == 0)
            return;
        if (X64.ReadCR3() != KernelCr3)
            X64.WriteCR3(KernelCr3);
        CpuArea.Set64(SMP.CurrentCpu(), M12.Abi.PerCpu.PCPU_CR3, KernelCr3);
    }
}
