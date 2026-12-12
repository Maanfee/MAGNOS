namespace M12.Kernel;

/// <summary>
/// Process groups and sessions (POSIX job control, for the terminal -
/// docs/EN/TTY.md). Every process has a Pgid and a Sid - both Pids (the leader's; they
/// outlive it: AllocPid skips a number still naming a group or session):
///   * a process the kernel starts with no parent (init, the system
///     servers) leads its own group and session;
///   * fork / exec / spawn: the child joins its parent's group and session
///     (execve keeps the pid, so it keeps both);
///   * setsid(): a new session + group led by the caller (refused for a
///     group leader, as POSIX has it - a shell spawned by init can do it);
///   * setpgid(pid, pgid): the caller or its child, inside the caller's
///     session, into a new group (pgid == pid) or an existing group of that
///     session; never a session leader.
/// kill(-pgid, sig) signals the group (each member under the normal kill
/// rule); the terminal's Ctrl-C uses VOP_KILLPG (kernel authority, from the
/// VFS server) for its foreground group.
/// </summary>
public static partial class Process
{
    private static void GroupOnCreate(int pid, int parent)
    {
        Table[pid].ExHandler = 0;      // fork copies the parent's (ProcessLifecycle)
        Table[pid].ExDepthAddr = 0;
        Table[pid].StopState = 0;
        Table[pid].StopUnreported = 0;
        if (parent < 0 || parent >= SlotCap)
        {
            Table[pid].Pgid = Table[pid].Pid;     // a Pid: the creator registered it (SetState) first
            Table[pid].Sid = Table[pid].Pid;
            return;
        }
        Table[pid].Pgid = Table[parent].Pgid;
        Table[pid].Sid = Table[parent].Sid;
    }

    private static int Live(int pid)
    {
        if (pid <= 0 || pid >= SlotCap)
            return 0;
        int st = Table[pid].State;
        if (st == STATE_EMPTY || st == STATE_DEAD)
            return 0;
        return 1;
    }

    public static int GroupOf(int pid)
    {
        if (Live(pid) == 0)
            return Capability.Fail(Capability.ESRCH);
        return Table[pid].Pgid;
    }

    public static int SessionOf(int pid)
    {
        if (Live(pid) == 0)
            return Capability.Fail(Capability.ESRCH);
        return Table[pid].Sid;
    }

    /// <summary>1 iff a live process of session sid is in group pgid.</summary>
    public static int GroupInSession(int pgid, int sid)
    {
        int p = 1;
        while (p < SlotCap)
        {
            if (Live(p) != 0 && Table[p].Pgid == pgid && Table[p].Sid == sid)
                return 1;
            p = p + 1;
        }
        return 0;
    }

    /// <summary>SYS_PROCGRP: PG_SETPGID(pid, pgid), PG_GETPGID(pid),
    /// PG_SETSID(), PG_GETSID(pid); pid 0 = the caller.</summary>
    public static int ProcGrp(int op, int pid, int pgid)
    {
        // process-level: a thread asks for / changes its process (every
        // thread carries the group's ids - SyncGroupIds keeps them equal)
        int self = MmOf(GetCurrentId());
        if (self < 0)
            return Capability.Fail(Capability.EINVAL);
        if (pid == 0)
            pid = self;
        else if (pid > 0)
            pid = FindByPid(pid);             // a Pid (unknown: -1, ESRCH below)
        if (pid > 0 && pid < SlotCap)
            pid = MmOf(pid);
        if (op == M12.Abi.SyscallABI.PG_GETPGID)
            return GroupOf(pid);
        if (op == M12.Abi.SyscallABI.PG_GETSID)
            return SessionOf(pid);
        if (op == M12.Abi.SyscallABI.PG_SETSID)
        {
            int me = Table[self].Pid;
            if (Table[self].Pgid == me)
                return Capability.Fail(Capability.EPERM);
            Table[self].Pgid = me;
            Table[self].Sid = me;
            SyncGroupIds(self);
            return me;
        }
        if (op == M12.Abi.SyscallABI.PG_SETPGID)
        {
            if (pgid < 0)
                return Capability.Fail(Capability.EINVAL);
            if (Live(pid) == 0 || (pid != self && Table[pid].Parent != self && MmOf(Table[pid].Parent) != self))
                return Capability.Fail(Capability.ESRCH);
            int its = Table[pid].Pid;
            if (Table[pid].Sid != Table[self].Sid || Table[pid].Sid == its)
                return Capability.Fail(Capability.EPERM);
            if (pgid == 0)
                pgid = its;
            if (pgid != its && GroupInSession(pgid, Table[self].Sid) == 0)
                return Capability.Fail(Capability.EPERM);
            Table[pid].Pgid = pgid;
            SyncGroupIds(pid);
            return 0;
        }
        return Capability.Fail(Capability.EINVAL);
    }

    // leader's pgid / sid onto each of its threads
    private static void SyncGroupIds(int leader)
    {
        int t = 1;
        while (t < SlotCap)
        {
            if (t != leader && IsThread(t) != 0 && MmOf(t) == leader)
            {
                Table[t].Pgid = Table[leader].Pgid;
                Table[t].Sid = Table[leader].Sid;
            }
            t = t + 1;
        }
    }

    /// <summary>
    /// Signal every live member of group pgid. checkPerm != 0 (kill(-pgid)):
    /// each member under SendSignal's rule (itself, its child, or
    /// CAP_KILL); ESRCH for an empty group, EPERM when no member could be
    /// signalled. checkPerm == 0: the terminal (VOP_KILLPG). Returns how
    /// many were signalled.
    /// </summary>
    public static int SignalGroup(int pgid, int sig, int checkPerm)
    {
        if (pgid <= 0 || Signal.IsValidSignal(sig) == 0)
            return Capability.Fail(Capability.EINVAL);
        int self = GetCurrentId();
        int members = 0;
        int sent = 0;
        int selfToo = 0;
        int p = 1;
        while (p < SlotCap)
        {
            // each process once: its threads carry its pgid but are not members
            // of their own (the signal is the process's - DeliverProcessSignal)
            if (Live(p) != 0 && IsThread(p) == 0 && Table[p].Pgid == pgid && IsSystemServer(p) == 0)
            {
                members = members + 1;
                int ok = 1;
                if (checkPerm != 0 && p != self && p != MmOf(self) && Table[p].Parent != self && Table[p].Parent != MmOf(self) && Capability.Has(self, Capability.CAP_KILL) == 0)
                    ok = 0;
                if (p == INIT_PID && SignalTerminates(p, sig) != 0)
                    ok = 0;
                if (ok != 0)
                {
                    sent = sent + 1;
                    if (p == MmOf(self))
                        selfToo = 1;          // last: a terminating signal never returns
                    else
                    {
                        Signal.NextInfo(Signal.SI_USER, self, Capability.GetUid(self), 0);
                        DeliverProcessSignal(p, sig);
                    }
                }
            }
            p = p + 1;
        }
        if (members == 0)
            return Capability.Fail(Capability.ESRCH);
        if (sent == 0)
            return Capability.Fail(Capability.EPERM);
        if (selfToo != 0)
        {
            Signal.NextInfo(Signal.SI_USER, self, Capability.GetUid(self), 0);
            DeliverProcessSignal(self, sig);
        }
        return sent;
    }
}
