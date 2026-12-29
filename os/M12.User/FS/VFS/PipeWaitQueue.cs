namespace M12.User;

/// <summary>The pipe waiter lists, kept by the VFS server: FIFO per
/// pipe end, ids PIPE_READ_BASE + slot / PIPE_WRITE_BASE + slot.
/// Linked through the waiters (a client blocks on one pipe end at a time):
/// head / tail / count per queue, grown with the pipe table (Grow), and
/// per client the queue it is in and the next waiter after it - memory
/// grows with pipes + clients, not pipes x clients.</summary>
public static class WaitQueue
{
    public const int PIPE_READ_BASE = 0;
    public const int PIPE_WRITE_BASE = VFS.PIPE_LIMIT;
    private static int[] head;     // [index] first waiter, -1 = empty
    private static int[] tail;
    private static int[] counts;
    private static int[] next;     // [client slot] the waiter after it, -1 = last
    private static int[] inQueue;  // [client slot] its queue id, -1 = none
    private static int queues;     // index range made (2 per pipe)

    public static void Init()
    {
        next = new int[Process.SLOT_LIMIT];
        inQueue = new int[Process.SLOT_LIMIT];
        int i = 0;
        while (i < Process.SLOT_LIMIT)
        {
            next[i] = -1;
            inQueue[i] = -1;
            i = i + 1;
        }
        queues = 0;
        Grow(16);
    }

    /// <summary>Room for the queues of `pipes` pipes; 1 = done, 0 = no memory.</summary>
    public static int Grow(int pipes)
    {
        int n = pipes * 2;
        if (n <= queues)
            return 1;
        int[] h = new int[n];
        int[] t = new int[n];
        int[] c = new int[n];
        if (h == null || t == null || c == null)
            return 0;
        int i = 0;
        while (i < n)
        {
            h[i] = -1;
            t[i] = -1;
            if (i < queues)
            {
                h[i] = head[i];
                t[i] = tail[i];
                c[i] = counts[i];
            }
            i = i + 1;
        }
        head = h;
        tail = t;
        counts = c;
        queues = n;
        return 1;
    }

    // queue id -> its index: read end 2 * slot, write end 2 * slot + 1
    private static int Index(int q)
    {
        if (q >= PIPE_WRITE_BASE)
            return (q - PIPE_WRITE_BASE) * 2 + 1;
        return q * 2;
    }

    private static int Valid(int q)
    {
        if (q < 0)
            return 0;
        int x = Index(q);
        if (x < 0 || x >= queues)
            return 0;
        return 1;
    }

    public static int Count(int q)
    {
        if (Valid(q) == 0)
            return 0;
        return counts[Index(q)];
    }

    public static int MemberAt(int q, int i)
    {
        if (Valid(q) == 0 || i < 0)
            return -1;
        int m = head[Index(q)];
        int k = 0;
        while (m >= 0 && k < i)
        {
            m = next[m];
            k = k + 1;
        }
        return m;
    }

    // take pid out of the queue it is in
    private static void Unlink(int pid)
    {
        int q = inQueue[pid];
        if (q < 0)
            return;
        int x = Index(q);
        int prev = -1;
        int m = head[x];
        while (m >= 0 && m != pid)
        {
            prev = m;
            m = next[m];
        }
        if (m == pid)
        {
            if (prev < 0)
                head[x] = next[pid];
            else
                next[prev] = next[pid];
            if (tail[x] == pid)
                tail[x] = prev;
            counts[x] = counts[x] - 1;
        }
        next[pid] = -1;
        inQueue[pid] = -1;
    }

    public static void Enqueue(int q, int pid)
    {
        if (Valid(q) == 0 || pid < 0 || pid >= Process.SLOT_LIMIT || inQueue[pid] == q)
            return;
        Unlink(pid);                       // one pipe end at a time
        int x = Index(q);
        next[pid] = -1;
        if (tail[x] < 0)
            head[x] = pid;
        else
            next[tail[x]] = pid;
        tail[x] = pid;
        inQueue[pid] = q;
        counts[x] = counts[x] + 1;
    }

    /// <summary>1 if pid was on queue q.</summary>
    public static int Remove(int q, int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT || inQueue[pid] != q)
            return 0;
        Unlink(pid);
        return 1;
    }

    public static void Reset(int q)
    {
        if (Valid(q) == 0)
            return;
        int x = Index(q);
        while (head[x] >= 0)
            Unlink(head[x]);
    }

    /// <summary>1 if pid waited on any pipe end.</summary>
    public static int RemoveEverywhere(int pid)
    {
        if (pid < 0 || pid >= Process.SLOT_LIMIT || inQueue[pid] < 0)
            return 0;
        Unlink(pid);
        return 1;
    }
}
