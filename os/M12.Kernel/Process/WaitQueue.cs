using X64 = M12.Arch.Common.X64;
namespace M12.Kernel;

/// <summary>
/// Generic blocking-process wait queue - one reusable primitive behind
/// every "block a process until something else wakes it" mechanism in the
/// kernel, replacing the hand-rolled per-subsystem bookkeeping that used to
/// exist separately for Pipe (fixed waiter arrays in VFS/PipeManager.cs), IPC mailbox/
/// shm-message/port receive (a WaitPort sentinel field in Ipc.cs), and
/// Wait/child-exit (one queue per parent pid = CHILD_WAIT_BASE + parent).
/// These are the BLOCKED side's per-object lists. Sleeping is not here: it
/// is time-ordered, so Scheduler keeps its own deadline-sorted sleep queue.
///
/// Storage (docs/EN/ProcessList.md step 6): a linked FIFO per queue - head,
/// tail and count per queue, and per slot the queue it is in and the next
/// member after it. A slot waits in at most ONE queue (a blocked process
/// waits for one thing): an Enqueue into another queue first takes it out
/// of the old one (counted in Moves - never expected). Memory grows with
/// queues + slots, not queues x slots as the old flat `queue * MAX_MEMBERS`
/// array did, so the queue ranges can be sized by SLOT_LIMIT.
///
/// Each subsystem owns a fixed, non-overlapping range of queue-ids it
/// computes itself (e.g. "port 2's receivers" = PORT_RECV_BASE + 2).
///
/// Every mutating operation is guarded by a plain cli/sti section (single-
/// core kernel - no cross-core contention is possible, only reentrancy
/// against an IRQ handler touching the same queue).
/// </summary>
public static class WaitQueue
{
    // Any slot can wait in a queue: one link per slot, up to the limit.
    public const int MAX_MEMBERS = Process.SLOT_LIMIT;

    // ---- queue-id space - each subsystem's own range, never overlapping ----
    // (Pipe queues are gone: pipes live in the user-space VFS server,
    // which keeps its own waiter lists - see Process/ProcessFs.cs.)
    public const int MAILBOX_RECV_BASE = 0;
    public const int MAILBOX_RECV_COUNT = Process.SLOT_LIMIT; // one per slot's own mailbox

    public const int SHM_RECV_BASE = MAILBOX_RECV_BASE + MAILBOX_RECV_COUNT;
    public const int SHM_RECV_COUNT = Process.SLOT_LIMIT; // one per slot's own shm mailbox

    public const int PORT_RECV_BASE = SHM_RECV_BASE + SHM_RECV_COUNT;
    public const int PORT_RECV_COUNT = IPC.MAX_PORTS; // one per port

    // One wait queue per parent: Wait() blocks the parent on
    // CHILD_WAIT_BASE+parent; ExitCurrent wakes via WakeAll on that queue.
    public const int CHILD_WAIT_BASE = PORT_RECV_BASE + PORT_RECV_COUNT;
    public const int CHILD_WAIT_COUNT = Process.SLOT_LIMIT;

    // One notification queue per slot: a user-space driver blocked in
    // SYS_NOTIFY_WAIT (Process.NotifyWait) waits on NOTIFY_BASE+slot until an
    // IRQ or event it owns sets a bit (Process.Notify).
    public const int NOTIFY_BASE = CHILD_WAIT_BASE + CHILD_WAIT_COUNT;
    public const int NOTIFY_COUNT = Process.SLOT_LIMIT;

    // Spare range for future Disk/Network queue-ids, so those can be handed
    // out later without renumbering anything above.
    public const int RESERVED_BASE = NOTIFY_BASE + NOTIFY_COUNT;
    public const int RESERVED_COUNT = 8;

    public const int TOTAL_QUEUES = RESERVED_BASE + RESERVED_COUNT;

    private static int[] head;    // [queue] first member, -1 = empty
    private static int[] tail;    // [queue] last member
    private static int[] counts;  // [queue]
    private static int[] next;    // [slot] the member after it, -1 = last
    private static int[] inQueue; // [slot] the queue it waits in, -1 = none
    private static int moves;     // Enqueues that took a slot out of another queue

    public static void Initialize()
    {
        head = new int[TOTAL_QUEUES];
        tail = new int[TOTAL_QUEUES];
        counts = new int[TOTAL_QUEUES];
        next = new int[MAX_MEMBERS];
        inQueue = new int[MAX_MEMBERS];
        int i = 0;
        while (i < TOTAL_QUEUES)
        {
            head[i] = -1;
            tail[i] = -1;
            counts[i] = 0;
            i = i + 1;
        }
        i = 0;
        while (i < MAX_MEMBERS)
        {
            next[i] = -1;
            inQueue[i] = -1;
            i = i + 1;
        }
        moves = 0;
    }

    public static int Moves() { return moves; }

    // unlink pid from the queue it is in (interrupts off)
    private static void Unlink(int pid)
    {
        int q = inQueue[pid];
        if (q < 0)
            return;
        int prev = -1;
        int m = head[q];
        while (m >= 0 && m != pid)
        {
            prev = m;
            m = next[m];
        }
        if (m == pid)
        {
            if (prev < 0)
                head[q] = next[pid];
            else
                next[prev] = next[pid];
            if (tail[q] == pid)
                tail[q] = prev;
            counts[q] = counts[q] - 1;
        }
        next[pid] = -1;
        inQueue[pid] = -1;
    }

    /// <summary>Adds pid to queue if not already in it. A duplicate Enqueue
    /// (e.g. a caller re-blocking without having been removed first) is a
    /// silent no-op, not a second entry; a slot still in another queue is
    /// moved here (it waits for one thing).</summary>
    public static void Enqueue(int queue, int pid)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES)
            return;
        if (pid < 0 || pid >= MAX_MEMBERS)
            return;
        int saved = X64.SaveFlagsAndCli();
        if (inQueue[pid] != queue)
        {
            if (inQueue[pid] >= 0)
            {
                moves = moves + 1;
                Unlink(pid);
            }
            next[pid] = -1;
            if (tail[queue] < 0)
                head[queue] = pid;
            else
                next[tail[queue]] = pid;
            tail[queue] = pid;
            inQueue[pid] = queue;
            counts[queue] = counts[queue] + 1;
        }
        X64.RestoreFlags(saved);
    }

    /// <summary>Wakes and removes exactly the earliest-enqueued member
    /// (FIFO pop) - a no-op if the queue is empty.</summary>
    // (architecture note, deliberately not acted on now): this critical
    // section covers more than the queue mutation - Process.Wake(pid)
    // internally calls Scheduler.Enqueue(pid) too. Acceptable on this
    // kernel's single-core model; a future one would separate "remove
    // waiter + mark READY" (under CLI) from "scheduler enqueue" (after).
    // Same shape applies to WakeAll below.
    public static void WakeOne(int queue)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES)
            return;
        int saved = X64.SaveFlagsAndCli();
        int pid = head[queue];
        if (pid < 0)
        {
            X64.RestoreFlags(saved);
            return;
        }
        Unlink(pid);
        Process.Wake(pid);
        X64.RestoreFlags(saved);
    }

    public static void WakeAll(int queue)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES)
            return;
        int saved = X64.SaveFlagsAndCli();
        while (head[queue] >= 0)
        {
            int pid = head[queue];
            Unlink(pid);
            Process.Wake(pid);
        }
        X64.RestoreFlags(saved);
    }

    public static void RemoveEverywhere(int pid)
    {
        if (pid < 0 || pid >= MAX_MEMBERS)
            return;
        int saved = X64.SaveFlagsAndCli();
        Unlink(pid);
        X64.RestoreFlags(saved);
    }

    public static void Remove(int queue, int pid)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES || pid < 0 || pid >= MAX_MEMBERS)
            return;
        int saved = X64.SaveFlagsAndCli();
        if (inQueue[pid] == queue)
            Unlink(pid);
        X64.RestoreFlags(saved);
    }

    public static void Reset(int queue)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES)
            return;
        int saved = X64.SaveFlagsAndCli();
        while (head[queue] >= 0)
            Unlink(head[queue]);
        X64.RestoreFlags(saved);
    }

    public static int Count(int queue)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES)
            return 0;
        return counts[queue];
    }

    public static int Occurrences(int queue, int pid)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES || pid < 0 || pid >= MAX_MEMBERS)
            return 0;
        if (inQueue[pid] == queue)
            return 1;
        return 0;
    }

    /// <summary>The queue pid waits in, -1 none.</summary>
    public static int QueueOf(int pid)
    {
        if (pid < 0 || pid >= MAX_MEMBERS)
            return -1;
        return inQueue[pid];
    }

    public static int MembershipCount(int pid)
    {
        if (pid < 0 || pid >= MAX_MEMBERS || inQueue[pid] < 0)
            return 0;
        return 1;
    }

    public static int MemberAt(int queue, int index)
    {
        if (queue < 0 || queue >= TOTAL_QUEUES || index < 0)
            return -1;
        int saved = X64.SaveFlagsAndCli();
        int m = head[queue];
        int i = 0;
        while (m >= 0 && i < index)
        {
            m = next[m];
            i = i + 1;
        }
        X64.RestoreFlags(saved);
        return m;
    }
}
