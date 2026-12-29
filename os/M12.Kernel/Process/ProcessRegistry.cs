namespace M12.Kernel;

/// <summary>
/// The process registry - step 2 of moving from a fixed process table to a
/// list (docs/EN/ProcessList.md). Every slot in use (a process, a thread) has
/// its control block in `live`, a List (corlib's List<T>, which M12AOT maps to
/// lib/M12.CoreLib/List.cs), and a Pid there:
///   - Pids come from a counter of their own, not from the slot: the first
///     process (Init) gets 1, every later one the next number; after PidMax
///     the counter starts again at 2 and skips every Pid still registered -
///     a zombie's included, since its parent may still wait for it by Pid;
///   - registration follows SetState: EMPTY -> any registers, any -> EMPTY
///     (the reap) unregisters - the one transition every creation path and
///     the reap already go through;
///   - FindByPid looks the Pid up in an IntMap (M12.CoreLib, O(1) - it
///     was a walk of the list); hot paths keep the object and never search.
/// Step 3, the boundary: user space names processes by Pid only. A syscall
/// turns a Pid into the slot (SlotOfUserPid) and a slot it hands out into
/// the Pid (UserPidOfSlot); process groups and sessions are Pids, so a Pid
/// is not reused while a group or session of that number has a member.
/// Inside, the kernel still works by slot - and so does the VFS server's
/// protocol (a trusted internal one: VQ_PID / VQ_SLOT translate there).
/// Locking: KLock.Proc around every change and walk. The list never grows
/// while a process is made: its capacity is reserved at boot for every slot.
/// </summary>
public static partial class Process
{
    public const int PidMax = 32768;            // the counter wraps here (Linux's default pid_max)

    private static List<ProcessControlBlock> live;
    private static M12.CoreLib.IntMap<ProcessControlBlock> byPid;   // Pid -> its object (FindByPid, O(1))
    private static int nextPid;
    private static int registryBugs;            // a slot registered twice / unregistered unknown: never expected

    private static void RegistryInit()
    {
        live = new List<ProcessControlBlock>(SLOTS_AT_BOOT);
        byPid = new M12.CoreLib.IntMap<ProcessControlBlock>(SLOTS_AT_BOOT);
        nextPid = 1;
        registryBugs = 0;
    }

    // a Pid no registered object has: the counter, skipping live ones
    // (bounded: PidMax candidates at most; under KLock.Proc)
    private static int AllocPid()
    {
        int tries = 0;
        while (tries < PidMax)
        {
            int p = nextPid;
            nextPid = nextPid + 1;
            if (nextPid >= PidMax)
                nextPid = 2;                     // 1 is Init's for good
            if (byPid.ContainsKey(p) == false && GroupNamed(p) == 0)
                return p;
            tries = tries + 1;
        }
        return -1;
    }

    private static int FindIndexByPid(int pid)
    {
        int i = 0;
        while (i < live.Count)
        {
            if (live[i].Pid == pid)
                return i;
            i = i + 1;
        }
        return -1;
    }

    // 1 iff a registered object's group or session is numbered pid (POSIX:
    // such a number is not handed out again while the group lives)
    private static int GroupNamed(int pid)
    {
        int i = 0;
        while (i < live.Count)
        {
            if (live[i].Pgid == pid || live[i].Sid == pid)
                return 1;
            i = i + 1;
        }
        return 0;
    }

    // slot was taken: its object joins the list with a new Pid
    private static void Register(int slot)
    {
        int f = KLock.Acquire(KLock.Proc);
        ProcessControlBlock pcb = Table[slot];
        if (pcb.Pid != 0)
            registryBugs = registryBugs + 1;      // already registered
        else
        {
            pcb.Pid = AllocPid();
            birthNext = birthNext + 1;
            if (birthNext == 0)
                birthNext = 1;
            pcb.Birth = birthNext;
            IPC.PidTaken(pcb.Pid);               // a sender id not yet written that named the old one
            live.Add(pcb);
            byPid.Set(pcb.Pid, pcb);
        }
        KLock.Release(KLock.Proc, f);
    }

    /// <summary>The Pid the next registration will get - for a creator that
    /// writes it to user memory before the new object exists (clone's tid
    /// words). Nothing registers in between (one CPU, the ELF load lock
    /// held); the creator checks it got this one (PidPeekCheck).</summary>
    private static int PeekNextPid()
    {
        int f = KLock.Acquire(KLock.Proc);
        int saved = nextPid;
        int p = AllocPid();
        nextPid = saved;
        KLock.Release(KLock.Proc, f);
        return p;
    }

    // the object in slot was registered with the Pid peeked for it - or a bug
    private static void PidPeekCheck(int slot, int peeked)
    {
        if (Table[slot].Pid != peeked)
            registryBugs = registryBugs + 1;
    }

    // slot was given back (the reap): its object leaves the list, the Pid is free
    private static void Unregister(int slot)
    {
        int f = KLock.Acquire(KLock.Proc);
        ProcessControlBlock pcb = Table[slot];
        int i = FindIndexByPid(pcb.Pid);
        if (pcb.Pid == 0 || i < 0)
            registryBugs = registryBugs + 1;
        else
        {
            live.RemoveAt(i);
            byPid.Remove(pcb.Pid);
        }
        pcb.Pid = 0;
        KLock.Release(KLock.Proc, f);
    }

    /// <summary>The slot of the process (or thread) with this Pid, -1 if none.</summary>
    public static int FindByPid(int pid)
    {
        if (pid <= 0 || live == null)
            return -1;
        int f = KLock.Acquire(KLock.Proc);
        ProcessControlBlock b = byPid.Get(pid);
        int slot = -1;
        if (b != null)
            slot = b.Slot;
        KLock.Release(KLock.Proc, f);
        return slot;
    }

    private static int birthNext;
    private static int pendingTestChild = -1;    // PI_PROC 14

    /// <summary>The birth serial of the object in slot (0: free). A Pid
    /// comes back after PidMax; Pid + Birth never does.</summary>
    public static int BirthOfSlot(int slot)
    {
        if (slot < 0 || slot >= SlotCap || Table == null || Table[slot].Pid == 0)
            return 0;
        return Table[slot].Birth;
    }

    /// <summary>The sender a queued message reports: the Pid it was sent
    /// with - unless that Pid now names ANOTHER process (born after the
    /// send: the counter wrapped while the message waited), then -1. Taken
    /// as its sender, the new process would have been answered as the old
    /// one (RPCServer: the client of a dead service instance). A sender that
    /// is gone and whose Pid is free still reports its Pid; 0 (the kernel)
    /// and birth 0 pass through.</summary>
    public static int SenderNow(int pid, int birth)
    {
        if (pid <= 0 || birth == 0)
            return pid;
        int s = FindByPid(pid);
        if (s < 0 || Table[s].Birth == birth)
            return pid;
        senderReused = senderReused + 1;
        return -1;
    }

    private static int senderReused;

    /// <summary>Queued messages whose sender's Pid named another process by
    /// the time they were taken (reported as -1) - `test ipccontract`.</summary>
    public static int SendersReused() { return senderReused; }

    /// <summary>The Pid of the object in slot, 0 if the slot is free.</summary>
    public static int PidOfSlot(int slot)
    {
        if (slot < 0 || slot >= SlotCap || Table == null)
            return 0;
        return Table[slot].Pid;
    }

    /// <summary>A Pid from user space -> the slot the kernel works with. A
    /// Pid &lt;= 0 passes through (each call's own meaning: 0 the caller or
    /// its group, -1 any child, -pgid a group); an unknown Pid becomes slot
    /// 0, which never holds a process, so the call answers it exactly as it
    /// answered a free slot.</summary>
    public static int SlotOfUserPid(int pid)
    {
        if (pid <= 0)
            return pid;
        int s = FindByPid(pid);
        if (s < 0)
            return 0;
        return s;
    }

    /// <summary>A slot on its way out to user space -> its Pid; 0 and
    /// errors (&lt; 0) pass through.</summary>
    public static int UserPidOfSlot(int slot)
    {
        if (slot <= 0)
            return slot;
        return PidOfSlot(slot);
    }

    /// <summary>Violations of the registry's invariants (0 expected): every
    /// slot in use is in the list exactly once and every free one is not;
    /// every listed object has a Pid in 1..PidMax-1, unique, and sits in its
    /// own slot; plus the bugs counted on the way.</summary>
    public static int RegistryCheck()
    {
        if (live == null)
            return 0;
        int f = KLock.Acquire(KLock.Proc);
        int bad = registryBugs;
        int s = 0;
        while (s < SlotCap)
        {
            int n = 0;
            int i = 0;
            while (i < live.Count)
            {
                if (live[i] == Table[s])
                    n = n + 1;
                i = i + 1;
            }
            int want = 1;
            if (Table[s].State == STATE_EMPTY)
                want = 0;
            if (n != want)
                bad = bad + 1;
            s = s + 1;
        }
        if (byPid.Count != live.Count)
            bad = bad + 1;
        int a = 0;
        while (a < live.Count)
        {
            ProcessControlBlock x = live[a];
            if (x.Pid <= 0 || x.Pid >= PidMax || x.Slot < 0 || x.Slot >= SlotCap || Table[x.Slot] != x)
                bad = bad + 1;
            if (byPid.Get(x.Pid) != x)
                bad = bad + 1;                    // the Pid index must lead back to it
            int b = a + 1;
            while (b < live.Count)
            {
                if (live[b].Pid == x.Pid)
                    bad = bad + 1;
                b = b + 1;
            }
            a = a + 1;
        }
        KLock.Release(KLock.Proc, f);
        return bad;
    }

    /// <summary>PI_PROC(what, arg) - `test proclist`: 0 registered, 1
    /// RegistryCheck, 2 FindByPid(arg), 3 PidOfSlot(arg), 4 the next Pid
    /// the counter offers, 5 PidMax, 6 set the counter to arg (CAP_SYS_ADMIN:
    /// the wrap test) - a value in 2..PidMax-1, 7 the caller's slot, 8 how
    /// often the slots grew (GrowSlots), 9 the slots made (SlotCap), 10 / 11 /
    /// 12 the deferred kills (KillInfo: inject StopGroup failures - admin -,
    /// pending now, deferred since boot), 14 / 13 a pending sender write
    /// left in a blocked child of the caller (IPC.TestPendingSender - admin).</summary>
    public static int RegistryInfo(int what, long argW)
    {
        int arg = (int)argW;                     // (13: the address whole, argW)
        if (what == 0)
            return live.Count;
        if (what == 1)
            return RegistryCheck();
        if (what == 2)
            return FindByPid(arg);
        if (what == 3)
            return PidOfSlot(arg);
        if (what == 4)
            return nextPid;
        if (what == 5)
            return PidMax;
        if (what == 7)
            return GetCurrentId();
        if (what == 8)
            return slotGrowths;
        if (what == 9)
            return SlotCap;
        if (what >= 10 && what <= 12)
            return KillInfo(what, arg);
        if (what == 15)
            return EarlyStopReports();
        if (what == 16)
        {
            // the CPU time of Pid arg, ms (as getrusage counts it: ProcessAccounting) -
            // `test diskperf`: what a disk driver and its server cost
            int s16 = FindByPid(arg);
            if (s16 < 0)
                return -1;
            return (int)CpuMillis(s16, 0);
        }
        if (what == 13 || what == 14)
        {
            // CAP_SYS_ADMIN (`test ipccontract`): 14 names a child of the
            // caller (its Pid); 13 leaves a sender id waiting to be written
            // into it at arg - the Pid the counter offers next - as a direct
            // delivery to it, blocked, leaves it (IPC.TestPendingSender)
            int me = GetCurrentId();
            if (Capability.Has(MemOf(me), Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            if (what == 14)
            {
                int c = FindByPid(arg);
                if (c < 0 || Table[c].Parent != me)
                    return Capability.Fail(Capability.ESRCH);
                pendingTestChild = c;
                return 0;
            }
            int t = pendingTestChild;
            pendingTestChild = -1;
            if (t < 0 || Table[t].Parent != me || Table[t].State != STATE_BLOCKED)
                return Capability.Fail(Capability.ESRCH);
            return IPC.TestPendingSender(t, argW, nextPid);
        }
        if (what == 6)
        {
            if (Capability.Has(MemOf(GetCurrentId()), Capability.CAP_SYS_ADMIN) == 0)
                return Capability.Fail(Capability.EPERM);
            if (arg < 2 || arg >= PidMax)
                return Capability.Fail(Capability.EINVAL);
            int f = KLock.Acquire(KLock.Proc);
            nextPid = arg;
            KLock.Release(KLock.Proc, f);
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }
}
