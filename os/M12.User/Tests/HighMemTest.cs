namespace M12.User;

/// <summary>
/// `test himem` (64-bit plan step 4.3): the high mapping window -
/// [USER_HIGH_BASE, + USER_HIGH_SIZE), 64 GB from 128 GB, past the kernel's
/// identity map. Its page directories are each process's own, made on first
/// use (Paging.HighPd) and freed with the process (AddressSpace.Free walks
/// every PDPT entry).
///   1-4    MmapFixed of 3 pages there gives the whole address back (64-bit
///          result), fresh zero pages, our bytes stay, the VMA row is there
///   5-6    fork: the child sees our bytes (copy-on-write) and writes its
///          own; ours stay
///   7-9    mprotect read-only: a write kills (139), the bytes stay
///   10-12  munmap of the middle page: a read there kills, its neighbours stay
///   13-15  the kernel's own checks (page tables, frames, VMA rows) pass;
///          munmap of the rest
///   16-18  outside the window (at its end, across it, just below it):
///          ENOMEM, nothing made
///   19     past the window nothing is mapped and no table is made: a read
///          kills
///   20-21  16 children each map a page in 4 GBs of the window (a page
///          directory and a table each) and exit: their tables come back -
///          the free frames afterwards are those before (a little slack for
///          the servers)
///   22-33  (step 4.4) the file calls take a buffer in the window whole:
///          open by a path there, write 6000 bytes from there, lseek64 and
///          fstat64 through an 8-byte cell there, read them back there (the
///          VFS server's VOP_COPYIN / COPYOUT with the whole address), a
///          read-only page and an unmapped address there: EFAULT, a pipe's
///          fd pair there and its data, stat and unlink by that path; an int
///          argument (the fd) with an upper half is still refused
///   34-41  (step 4.4) the calls the kernel serves itself take a data
///          pointer there whole: SYS_GETARG's buffer (the same bytes as a
///          low one), a futex word (EAGAIN on the wrong value, ETIMEDOUT,
///          wake 0), SYS_RECV's and SYS_PORT_RECV's out-word (the sender),
///          SYS_WRITE's string through a redirected stdout (the VFS server
///          gets it whole); a futex word past the window: EFAULT
///   42-44  (step 4.5) the plain mmap: Sys.Mmap gives an address in the window
///          (its pages zero, ours kept, munmap 0); MAP_32BIT (Sys.MmapLow)
///          one in the low window
///   45-48  (step 4.6) exec takes argv and envp whole: 8-byte pointer
///          arrays, the path and every string in the window - execv with an
///          environment starts BIN/TEST.ELF `child --one hmargs <word>`,
///          which checks its argv (exit 42); execve in place, the same; an
///          argv string or an envp array past the window: EFAULT
///   49-51  (step 4.7) the GC heap is in the window (a new string's address);
///          an object reachable only through another object's field survives
///          a collection whole; a lock held over a collection is still ours
///          (the block's sync word: an offset from the heap's base)
///   52-55  kernel invariants
///   56-69  mprotect when the kernel cannot have one of its three scratch
///          arrays (PI_SMP 161): ENOMEM, the rows and the page as they were;
///          the next mprotect works
///   70-72  (step 5) init, every server and every driver (PI_SMP 162): their
///          GC heap and arenas are in the window, none has memory of its own
///          in the low one
///   73-85  the GC range (bitmap + heap up to its most)
///          is the runtime's alone: the plain mmap's search passes over it
///          (PI_SMP 163: room asked for across it or inside it comes after it,
///          a page just below it is given - 73-75); a program's SYS_MMAP_FIXED
///          there is ENOMEM (76). SYS_GC_MAP, the runtime's way in: a range
///          mapped already is no error and changes nothing (77); the program
///          maps the heap to 32 MB ahead of the runtime (78) - a page of it
///          cannot be unmapped (79) nor protected (80), both EPERM - and a
///          20 MB array still comes (81: the runtime grows over what is mapped
///          without EEXIST); outside the range, across bitmap and heap, past
///          the heap's most, leaving a gap: EINVAL (82-85). The LAL's MAP_FIXED
///          there is ENOMEM: `test lal`, LALT.ELF high 89
///   86-89  the same through the LAL's door, which any
///          program can use (the `syscall` instruction, Sys.LinuxSyscall3):
///          munmap, mprotect, madvise(DONTNEED) of a live heap page are
///          -EPERM (86-88), and the page still holds what was written (89)
///   90-92  SYS_READDIR and SYS_NETIO take their buffer whole:
///          BIN listed into a buffer above 128 GB (90), as long as
///          SYS_FAT_LIST_DIR lists it (91); SYS_NETIO from a
///          process that is not the network stack with a high buffer is EPERM,
///          not EFAULT (92: the address got through the door)
///   93-97  mapping lengths whole: the LAL's mmap of 3 GiB
///          anonymous memory (93), its first and last byte (94), mprotect of
///          all of it (95), munmap of all of it, the rows as before (96); the
///          native SYS_MMAP / SYS_MUNMAP of 3 GiB (97). Until then 2 GiB was
///          the most (ENOMEM / EINVAL)
///   98-101 (item 5d) the shm window is high: an attach's address
///          is in [SHM_BASE, + 8 slots) above 128 GB (98), written and read
///          (99), the kernel reads it whole (a pipe, 100); MAP_FIXED over the
///          window is ENOMEM (101)
///   102    the plain mmap's search in its worst case
///          (PI_SMP 163 k 3, VMA.FitWorst: made-up rows, one free, each row
///          and both reserved ranges passed alone) finds the room after the
///          heap + SHM range; its pass bound was one short ("no room")
///   103-105 SYS_GC_MAP with a length that carries the end
///          past 2^63: EINVAL from the bitmap's start (103: it answered the
///          address, nothing mapped), from the heap's (104), a negative
///          address (105)
///   106-108 an argument a call does not take whole: with
///          an upper half (a small number + 4 GB, 2 GB, an address of the
///          window) every system call answers EFAULT and does nothing - every
///          number, each such argument (106), and every sub-operation of the
///          calls whose sub-operation decides (107). Which are pointers is
///          written down here a second time (HmWide). That a pointer does get
///          through is every other test's: no program has low memory (70-72)
///   109-114 MAP_FIXED over an old mapping when the kernel
///          can have n frames only, for every n around its own estimate: it is
///          refused with the old bytes there, or it works whole - never the old
///          one gone and ENOMEM. One page, over a 2 MB and a 1 GB border with
///          no page table past it, 4 MB; private zero pages (109) and shared
///          memory (110); both ways seen for each (111). munmap of a range that
///          passes 2^63 or begins below 0: EINVAL (112). Reap's look for who
///          still has an address space finds this CPU (113) and, this CPU and
///          this process aside, nobody (114). A fork after 93-97's mappings of
///          3 GB came and went takes no longer for their empty page tables (115)
///   116-117 fork's comparison of parent and child on two
///          address spaces the kernel makes (PI_SMP 168): both sides of a 2 MB
///          and a 1 GB border, a page table one side only has, an empty one,
///          another frame, other bits (116); an address space a CPU has loaded for
///          a moment counts as in use (117, every waiting process's)
/// </summary>
public static partial class Test
{
    private static unsafe void RunHighMemTest()
    {
        PxBegin();
        long hb = M12.Abi.MemoryLayout.USER_HIGH_BASE;
        long he = hb + M12.Abi.MemoryLayout.USER_HIGH_SIZE;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        int fixedNr = M12.Abi.SyscallABI.SYS_MMAP_FIXED;
        int enomem = M12.Abi.SyscallABI.ENOMEM;
        long magic = 0x1122334455667788L;

        nint p = (nint)(hb + 0x200000);
        long r = Sys.RawSyscallWideL(fixedNr, p, 3 * 4096, rw);
        PxEq(1, r == (long)p ? 1 : 0, 1);
        if (r == (long)p)
        {
            PxEq(2, *(long*)p == 0 && *(long*)(p + 8192) == 0 ? 1 : 0, 1);
            *(long*)p = magic;
            *(long*)(p + 8192) = 7;
            PxEq(3, *(long*)p == magic && *(long*)(p + 8192) == 7 ? 1 : 0, 1);
            PxEq(4, HmRowAt(p, p + 3 * 4096), 1);

            int c = Sys.Fork();
            if (c == 0)
            {
                int saw = *(long*)p == magic ? 1 : 0;
                *(long*)p = 5;
                Sys.ExitStatus(saw == 1 && *(long*)p == 5 ? 0 : 1);
            }
            PxEq(5, PxWaitStatus(c), 0);
            PxEq(6, *(long*)p == magic ? 1 : 0, 1);

            PxEq(7, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_PROTECT, p + 8192, Sys.PROT_READ, 0), 0);
            c = Sys.Fork();
            if (c == 0)
            {
                *(long*)(p + 8192) = 1;
                Sys.ExitStatus(0);
            }
            PxEq(8, PxWaitStatus(c), 139);
            PxEq(9, *(long*)(p + 8192) == 7 ? 1 : 0, 1);

            PxEq(10, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, p + 4096, 4096, 0), 0);
            c = Sys.Fork();
            if (c == 0)
            {
                Sys.UserProbeRead(p + 4096);
                Sys.ExitStatus(0);
            }
            PxEq(11, PxWaitStatus(c), 139);
            PxEq(12, *(long*)p == magic && *(long*)(p + 8192) == 7 ? 1 : 0, 1);

            PxEq(13, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_MEM_VERIFY, 0, 0, 0), 0);
            PxEq(14, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_VMA_INFO, 0, 0, 0), 0);
            PxEq(15, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, p, 3 * 4096, 0), 0);
        }

        r = Sys.RawSyscallWideL(fixedNr, he, 4096, rw);
        PxEq(16, r == -1 && Sys.Errno() == enomem ? 1 : 0, 1);
        r = Sys.RawSyscallWideL(fixedNr, he - 4096, 8192, rw);
        PxEq(17, r == -1 && Sys.Errno() == enomem ? 1 : 0, 1);
        r = Sys.RawSyscallWideL(fixedNr, hb - 4096, 4096, rw);
        PxEq(18, r == -1 && Sys.Errno() == enomem ? 1 : 0, 1);

        int k = Sys.Fork();
        if (k == 0)
        {
            Sys.UserProbeRead((nint)(he + 0x1000));
            Sys.ExitStatus(0);
        }
        PxEq(19, PxWaitStatus(k), 139);

        int free0 = FrOp(M12.Abi.SyscallABI.FT_FREE);
        int okKids = 0;
        int i = 0;
        while (i < 16)
        {
            k = Sys.Fork();
            if (k == 0)
                Sys.ExitStatus(HmChild(hb));
            if (PxWaitStatus(k) == 0)
                okKids = okKids + 1;
            i = i + 1;
        }
        int free1 = FrOp(M12.Abi.SyscallABI.FT_FREE);
        PxEq(20, okKids, 16);
        PxEq(21, free1 >= free0 - 8 ? 1 : 0, 1);
        if (free1 < free0 - 8)
        {
            Console.Write(" [frames before ");
            Console.Write(free0);
            Console.Write(" after ");
            Console.Write(free1);
            Console.Write("]");
        }

        nint f = (nint)(hb + 0x800000);         // 6 pages: 0-1 source, 2-3 target, 4 cells, 5 read-only
        r = Sys.RawSyscallWideL(fixedNr, f, 6 * 4096, rw);
        PxEq(22, r == (long)f ? 1 : 0, 1);
        if (r == (long)f)
        {
            HmFiles(f);
            Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, f, 6 * 4096, 0);
        }
        nint g = (nint)(hb + 0xA00000);
        r = Sys.RawSyscallWideL(fixedNr, g, 4096, rw);
        if (r == (long)g)
        {
            HmKernelCalls(g, he);
            Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, g, 4096, 0);
        }
        else
            PxEq(34, 0, 1);
        nint m = Sys.Mmap(3 * 4096, rw, Sys.MAP_ANONYMOUS);
        int okm = 0;
        if ((long)m >= hb && (long)m + 3 * 4096 <= he && *(long*)(m + 4096) == 0)
        {
            *(long*)(m + 8192) = magic;
            okm = *(long*)(m + 8192) == magic ? 1 : 0;
        }
        PxEq(42, okm, 1);
        PxEq(43, (long)m > 0 ? Sys.Munmap(m, 3 * 4096) : -1, 0);
        int low = Sys.MmapLow(4096, rw, Sys.MAP_ANONYMOUS);
        PxEq(44, low >= M12.Abi.MemoryLayout.MMAP_BASE && low < M12.Abi.MemoryLayout.USER_IMAGE_BASE ? 1 : 0, 1);
        if (low > 0)
            Sys.Munmap(low, 4096);
        nint x = (nint)(hb + 0xC00000);
        r = Sys.RawSyscallWideL(fixedNr, x, 4096, rw);
        if (r == (long)x)
        {
            HmExec(x, he);
            Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, x, 4096, 0);
        }
        else
            PxEq(45, 0, 1);
        HmGcHeap();
        PxKernelClean(52);
        HmProtectNoMemory(hb + 0x1000000, rw);
        HmEveryProcess();
        HmGcReserve();
        HmRefused();
        long f0 = Sys.Uptime();
        int late = Sys.Fork();
        if (late == 0)
            Sys.ExitStatus(0);
        int took = (int)(Sys.Uptime() - f0);
        PxEq(115, PxWaitStatus(late) == 0 && took < 500 ? 1 : 0, 1);       // (it was 6500)
        Console.WriteLine("himem: a fork after 6 GB of mappings came and went: {0} ms", took);
        HmFixedFrames(hb + 0x400000000L);

        if (pxBad == 0)
            TestVerdict.Pass("himem (the window above 128 GB: MmapFixed gives the whole address, fork copies on write, mprotect and munmap act on it, the kernel's page-table and row checks pass, outside it ENOMEM and nothing mapped, the processes' own page directories there come back; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("himem: {0} of {1} checks failed", pxBad, pxChecks);
    }

    // checks 73-76: nothing but the runtime takes an address of the GC range
    private static unsafe void HmGcReserve()
    {
        int inv = M12.Abi.SyscallABI.SYS_INVARIANTS;
        int smp = M12.Abi.SyscallABI.PI_SMP;
        PxEq(73, Sys.RawSyscall3(inv, smp, 163, 0), 2);      // 2 pages across its start: after it
        PxEq(74, Sys.RawSyscall3(inv, smp, 163, 1), 3);      // 1 page just below it: that page
        PxEq(75, Sys.RawSyscall3(inv, smp, 163, 2), 2);      // from inside it: after it
        PxEq(102, Sys.RawSyscall3(inv, smp, 163, 3), 4);     // the worst case: every row and both ranges passed alone
        long heap = M12.Abi.MemoryLayout.USER_GC_HEAP_BASE;
        long top = heap + M12.Abi.MemoryLayout.USER_GC_HEAP_MAX - 4096;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        int einval = M12.Abi.SyscallABI.EINVAL;
        int gcMap = M12.Abi.SyscallABI.SYS_GC_MAP;
        long r = Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_MMAP_FIXED, (nint)top, 4096, rw);
        PxEq(76, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.ENOMEM ? 1 : 0, 1);
        if (r == top)
            Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, (nint)top, 4096, 0);
        int rows = Sys.VmaInfo(Sys.VMA_ROWS);
        PxEq(77, Sys.RawSyscallWideL(gcMap, (nint)heap, 4096, 0) == heap && Sys.VmaInfo(Sys.VMA_ROWS) == rows ? 1 : 0, 1);
        long ahead = 32L * 1024 * 1024;
        PxEq(78, Sys.RawSyscallWideL(gcMap, (nint)heap, (int)ahead, 0) == heap ? 1 : 0, 1);
        nint last = (nint)(heap + ahead - 4096);
        int u = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, last, 4096, 0);
        PxEq(79, u == -1 && Sys.Errno() == M12.Abi.SyscallABI.EPERM ? 1 : 0, 1);
        int pr = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_PROTECT, last, Sys.PROT_READ, 0);
        PxEq(80, pr == -1 && Sys.Errno() == M12.Abi.SyscallABI.EPERM ? 1 : 0, 1);
        byte[] big = new byte[20 * 1024 * 1024];
        big[big.Length - 1] = 7;
        PxEq(81, big[big.Length - 1] == 7 && big[0] == 0 ? 1 : 0, 1);
        big = null;
        PxEq(82, Sys.RawSyscallWideL(gcMap, unchecked((nint)(M12.Abi.MemoryLayout.USER_HIGH_BASE + 0x2000000)), 4096, 0) == -1 && Sys.Errno() == einval ? 1 : 0, 1);
        PxEq(83, Sys.RawSyscallWideL(gcMap, (nint)(heap - 4096), 8192, 0) == -1 && Sys.Errno() == einval ? 1 : 0, 1);
        PxEq(84, Sys.RawSyscallWideL(gcMap, (nint)top, 8192, 0) == -1 && Sys.Errno() == einval ? 1 : 0, 1);
        PxEq(85, Sys.RawSyscallWideL(gcMap, (nint)(heap + 100L * 1024 * 1024), 4096, 0) == -1 && Sys.Errno() == einval ? 1 : 0, 1);
        long huge = 0x7FFFFFFFFFFFF000L;
        PxEq(103, Sys.RawSyscallWideL(gcMap, M12.Abi.MemoryLayout.USER_GC_BITMAP_BASE, huge, 0) == -1 && Sys.Errno() == einval ? 1 : 0, 1);
        PxEq(104, Sys.RawSyscallWideL(gcMap, heap, huge, 0) == -1 && Sys.Errno() == einval ? 1 : 0, 1);
        PxEq(105, Sys.RawSyscallWideL(gcMap, -4096L, 4096, 0) == -1 && Sys.Errno() == einval ? 1 : 0, 1);
        // (each step undoes itself when it was let through, so a kernel that
        // lets them through fails these checks, not the program later)
        byte* page = (byte*)last;
        long eperm = -M12.Abi.SyscallABI.EPERM;
        page[0] = 0x5A;
        long a = Sys.LinuxSyscall3(LNX_MADVISE, (long)last, 4096, LNX_MADV_DONTNEED);
        PxEq(88, a == eperm && page[0] == 0x5A ? 1 : 0, 1);
        long m = Sys.LinuxSyscall3(LNX_MPROTECT, (long)last, 4096, Sys.PROT_READ);
        if (m == 0)
            Sys.LinuxSyscall3(LNX_MPROTECT, (long)last, 4096, rw);
        PxEq(87, m == eperm ? 1 : 0, 1);
        long u2 = Sys.LinuxSyscall3(LNX_MUNMAP, (long)last, 4096, 0);
        if (u2 == 0)
            Sys.RawSyscallWideL(gcMap, last, 4096, 0);
        PxEq(86, u2 == eperm ? 1 : 0, 1);
        page[0] = 0x5A;
        page[1] = 0xA5;                 // still mapped and writable
        PxEq(89, page[0] == 0x5A && page[1] == 0xA5 ? 1 : 0, 1);
        HmWideBuffers();
        HmBigMaps();
        HmShmHigh();
    }

    // checks 98-101: a shm attach in the high window (SHM_BASE, after the sbrk
    // heap), its address whole; no VMA row may take the window
    private static void HmShmHigh()
    {
        long lo = M12.Abi.MemoryLayout.SHM_BASE;
        long hi = lo + M12.Abi.MemoryLayout.SHM_MAX_ATTACH * M12.Abi.MemoryLayout.SHM_SLOT_SIZE;
        nint sb = Heap.Alloc(16);
        int h = Sys.ShmCreate(4096);
        nint va = 0;
        if (h >= 0 && Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SEND_SHM, Sys.GetPid(), 9, h) == 0)
            va = Sys.RecvShmFrom(Sys.GetPid(), sb, sb + 4);
        PxEq(98, (long)va >= lo && (long)va < hi && (long)va >= M12.Abi.MemoryLayout.USER_HIGH_BASE ? 1 : 0, 1);
        if (va > 0)
        {
            FsMem.WriteU32(va + 4092, 0x5D5D01);
            PxEq(99, FsMem.ReadU32(va + 4092), 0x5D5D01);
            // the kernel reads it whole: a write(2) of it into a pipe and back
            nint fds = Heap.Alloc(8);
            int ok = 0;
            if (Sys.Pipe(fds) == 0)
            {
                int r0 = FsMem.ReadU32(fds);
                int w1 = FsMem.ReadU32(fds + 4);
                nint rb = Heap.Alloc(8);
                if (Sys.FWrite(w1, va + 4092, 4) == 4 && Sys.Read(r0, rb, 4) == 4 && FsMem.ReadU32(rb) == 0x5D5D01)
                    ok = 1;
                Sys.Close(r0);
                Sys.Close(w1);
            }
            PxEq(100, ok, 1);
            Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_SHM_DETACH, h, 0, 0);
        }
        if (h >= 0)
            Sys.ShmDestroy(h);
        // MAP_FIXED over the window: ENOMEM, nothing mapped (the reserve with the heap)
        long f = Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_MMAP_FIXED, lo, 4096, Sys.PROT_READ | Sys.PROT_WRITE);
        PxEq(101, f == -1 && Sys.Errno() == M12.Abi.SyscallABI.ENOMEM ? 1 : 0, 1);
    }

    // checks 93-97: 3 GiB mappings
    private const long LNX_MMAP = 9;
    private static unsafe void HmBigMaps()
    {
        long len = 3L << 30;
        long high = M12.Abi.MemoryLayout.USER_HIGH_BASE;
        int rows = Sys.VmaInfo(Sys.VMA_ROWS);
        long at = Sys.LinuxSyscall6(LNX_MMAP, 0, len, 3, 0x22, -1, 0);          // RW, PRIVATE | ANONYMOUS
        PxEq(93, at >= high ? 1 : 0, 1);
        if (at < high)
        {
            Console.WriteLine("himem: mmap of 3 GiB: {0}", at);
            return;
        }
        byte* p = (byte*)at;
        p[0] = 1;
        p[len - 1] = 2;
        PxEq(94, p[0] == 1 && p[len - 1] == 2 && p[len / 2] == 0 ? 1 : 0, 1);
        long m1 = Sys.LinuxSyscall3(LNX_MPROTECT, at, len, Sys.PROT_READ);
        long m2 = Sys.LinuxSyscall3(LNX_MPROTECT, at, len, Sys.PROT_READ | Sys.PROT_WRITE);
        PxEq(95, m1 == 0 && m2 == 0 && p[len - 1] == 2 ? 1 : 0, 1);
        PxEq(96, Sys.LinuxSyscall3(LNX_MUNMAP, at, len, 0) == 0 && Sys.VmaInfo(Sys.VMA_ROWS) == rows ? 1 : 0, 1);
        long nat = Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_MMAP, len, Sys.PROT_READ | Sys.PROT_WRITE, 0);
        int un = nat >= high ? Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, (nint)nat, len, 0) : -9;
        PxEq(97, nat >= high && un == 0 && Sys.VmaInfo(Sys.VMA_ROWS) == rows ? 1 : 0, 1);
    }

    // checks 109-114
    private static unsafe void HmFixedFrames(long gb)
    {
        int both = 1;
        for (int shared = 0; shared < 2; shared++)
        {
            int lost = 0;
            for (int k = 0; k < 5; k++)
            {
                long at = gb + (k == 0 ? 4096 : k == 1 || k == 3 ? 0x200000 - 4096 : 0x40000000 - 4096);
                int pages = k == 0 ? 1 : k < 3 ? 2 : 1026;
                // the kernel's estimate is within these
                int most = (shared != 0 ? pages : 0) + pages / 512 + 8;
                int refused = 0, done = 0;
                for (int n = most - 14 > 0 ? most - 14 : 0; n <= most; n++)
                {
                    int c = Sys.Fork();
                    if (c == 0)
                        Sys.ExitStatus(HmFixedOnce(at, pages, shared, n));
                    int st = PxWaitStatus(c);
                    if (st == 1)
                        refused++;
                    else if (st == 2)
                        done++;
                    else
                    {
                        if (lost == 0)
                            Console.WriteLine("himem: MAP_FIXED layout {0}, shared {1}, {2} frames: {3}", k, shared, n, st);
                        lost++;
                    }
                }
                if (refused == 0 || done == 0)
                    both = 0;
            }
            PxEq(109 + shared, lost, 0);
        }
        PxEq(111, both, 1);
        int bad = 0;
        for (int k = 0; k < 3; k++)
        {
            int r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, k == 2 ? -8192 : gb, k == 0 ? long.MaxValue : k == 1 ? long.MaxValue - gb : 4096, 0);
            if (r != -1 || Sys.Errno() != M12.Abi.SyscallABI.EINVAL)
                bad++;
        }
        PxEq(112, bad, 0);
        PxEq(113, SmpInfo(166, 1) > 0 ? 1 : 0, 1);
        int c2 = Sys.Fork();                    // (one CPU has a child's space, no other slot does)
        if (c2 == 0)
            Sys.ExitStatus(SmpInfo(166, 0) > 0 ? 0 : 1);
        PxEq(114, PxWaitStatus(c2), 0);
        PxEq(116, SmpInfo(168, 0), 0);
        int seen = 0, blind = 0;
        for (int s = 1; s < 64; s++)
        {
            int u = SmpInfo(167, s);
            if (u == 1)
                seen++;
            else if (u == 0)
                blind++;
        }
        PxEq(117, seen > 0 && blind == 0 ? 1 : 0, 1);
    }

    // in a child: 1 refused and the old page is whole, 2 mapped whole, 3 neither
    private static unsafe int HmFixedOnce(long at, int pages, int shared, int frames)
    {
        const long magic = 0x5AFE5AFE5AFEL;
        int rw = Sys.PROT_READ | Sys.PROT_WRITE;
        if (Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_MMAP_FIXED, at, 4096, rw) != at)
            return 4;
        *(long*)at = magic;
        SmpInfo(154, frames);
        SmpInfo(153, 100000);
        // SHARED / PRIVATE | FIXED | ANONYMOUS (SYS_MMAP_FIXED never replaces)
        long r = Sys.LinuxSyscall6(LNX_MMAP, at, pages * 4096L, 3, shared != 0 ? 0x31 : 0x32, -1, 0);
        SmpInfo(153, 0);
        if (r != at)
            return *(long*)at == magic ? 1 : 3;
        long last = at + (pages - 1) * 4096L;
        if (*(long*)at != 0 || *(long*)last != 0)
            return 3;
        *(long*)last = 7;
        return *(long*)last == 7 ? 2 : 3;
    }

    // checks 106-108: what is not a pointer is refused with an upper half, never cut
    private static int hmTried;

    private static void HmRefused()
    {
        hmTried = 0;
        int bad = 0;
        for (int nr = 0; nr < M12.Abi.SyscallABI.SYS_COUNT; nr++)
            for (int arg = 0; arg < 3; arg++)
                if ((HmWide(nr) & (1 << arg)) == 0)
                    bad += HmRefuses(nr, 0, 0, arg);
        PxEq(106, bad, 0);
        bad = 0;
        for (int op = 0; op < 48; op++)
        {
            if (op != M12.Abi.SyscallABI.FO_TRUNCATE && op != M12.Abi.SyscallABI.FO_STATFS)
            {
                bad += HmRefuses(M12.Abi.SyscallABI.SYS_PATHOP, 0, op, 2);
                if (op != M12.Abi.SyscallABI.FO_POLL && op != M12.Abi.SyscallABI.FO_SELECT)
                    bad += HmRefuses(M12.Abi.SyscallABI.SYS_FDOP, 0, op, 2);
            }
            bool pointer = op is >= M12.Abi.SyscallABI.SK_ACCEPT and <= M12.Abi.SyscallABI.SK_RECVMSG
                or M12.Abi.SyscallABI.SK_BIND or M12.Abi.SyscallABI.SK_CONNECT
                or M12.Abi.SyscallABI.SK_GETSOCKNAME or M12.Abi.SyscallABI.SK_GETPEERNAME;
            if (!pointer)
                bad += HmRefuses(M12.Abi.SyscallABI.SYS_SOCKCALL, op, 0, 2);
            if (op != M12.Abi.ThreadABI.TC_SET_TCB && op != M12.Abi.ThreadABI.TC_CWD)
                bad += HmRefuses(M12.Abi.SyscallABI.SYS_THREAD_CTL, op, 0, 1);
            if (op != M12.Abi.SyscallABI.CON_READ)
                bad += HmRefuses(M12.Abi.SyscallABI.SYS_CONSOLE, op, 0, 1);
            if (op != 30)
                bad += HmRefuses(M12.Abi.SyscallABI.SYS_FAT_CRASH, op, 0, 1);
            if (op != M12.Abi.SyscallABI.PI_PROC)
                bad += HmRefuses(M12.Abi.SyscallABI.SYS_INVARIANTS, op, 0, 2);
        }
        PxEq(107, bad, 0);
        PxEq(108, hmTried > 1500 ? 1 : 0, 1);
    }

    // how many of three wide values in argument arg were not refused
    private static int HmRefuses(int nr, int op, int op2, int arg)
    {
        int bad = 0;
        for (int k = 0; k < 3; k++)
        {
            long v = k == 0 ? 0x100000001L : k == 1 ? 0x80000000L : M12.Abi.MemoryLayout.USER_HIGH_BASE + 0x200000;
            int r = Sys.RawSyscallWide(nr, arg == 0 ? v : op, arg == 1 ? v : op2, arg == 2 ? v : 0);
            hmTried++;
            if (r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT)
                continue;
            if (bad == 0)
                Console.WriteLine("himem: system call {0} ({1}, {2}) took argument {3} = {4:X}: {5}", nr, op, op2, arg + 1, v, r);
            bad++;
        }
        return bad;
    }

    // the arguments of call nr that are pointers, 64-bit lengths or cells
    // (bit 0 = the first; sub-operation 0)
    private static int HmWide(int nr)
    {
        switch (nr)
        {
            case M12.Abi.SyscallABI.SYS_WRITE:
            case M12.Abi.SyscallABI.SYS_WRITEERR:
            case M12.Abi.SyscallABI.SYS_RECV:
            case M12.Abi.SyscallABI.SYS_SBRK:
            case M12.Abi.SyscallABI.SYS_PROTECT:
            case M12.Abi.SyscallABI.SYS_MMAP:
            case M12.Abi.SyscallABI.SYS_OPEN:
            case M12.Abi.SyscallABI.SYS_STAT:
            case M12.Abi.SyscallABI.SYS_CHMOD:
            case M12.Abi.SyscallABI.SYS_STAT_MODE:
            case M12.Abi.SyscallABI.SYS_CHDIR:
            case M12.Abi.SyscallABI.SYS_PATHOP:
            case M12.Abi.SyscallABI.SYS_MKDIR:
            case M12.Abi.SyscallABI.SYS_FAT_RMDIR:
            case M12.Abi.SyscallABI.SYS_FAT_DELETE:
            case M12.Abi.SyscallABI.SYS_FAT_LIST:
            case M12.Abi.SyscallABI.SYS_EXEC:
            case M12.Abi.SyscallABI.SYS_MOUNT:
            case M12.Abi.SyscallABI.SYS_UNMOUNT:
            case M12.Abi.SyscallABI.SYS_PIPE:
            case M12.Abi.SyscallABI.SYS_PIPE2:
            case M12.Abi.SyscallABI.SYS_SIGPENDING:
            case M12.Abi.SyscallABI.SYS_SIGSUSPEND:
            case M12.Abi.SyscallABI.SYS_FUTEX_WAIT:
            case M12.Abi.SyscallABI.SYS_FUTEX_WAKE:
                return 1;
            case M12.Abi.SyscallABI.SYS_READ:
            case M12.Abi.SyscallABI.SYS_FWRITE:
            case M12.Abi.SyscallABI.SYS_PREAD:
            case M12.Abi.SyscallABI.SYS_PWRITE:
            case M12.Abi.SyscallABI.SYS_LSEEK64:
            case M12.Abi.SyscallABI.SYS_FSTAT64:
            case M12.Abi.SyscallABI.SYS_FSTAT_LINUX:
            case M12.Abi.SyscallABI.SYS_GETDENTS64:
            case M12.Abi.SyscallABI.SYS_READDIR:
            case M12.Abi.SyscallABI.SYS_NETIO:
            case M12.Abi.SyscallABI.SYS_BLK_READ:
            case M12.Abi.SyscallABI.SYS_BLK_WRITE:
            case M12.Abi.SyscallABI.SYS_OPENAT:
            case M12.Abi.SyscallABI.SYS_PORT_RECV:
            case M12.Abi.SyscallABI.SYS_GETARG:
            case M12.Abi.SyscallABI.SYS_EX_HANDLER:
            case M12.Abi.SyscallABI.SYS_VFS:
            case M12.Abi.SyscallABI.SYS_DEV:
            case M12.Abi.SyscallABI.SYS_UACCESS_TEST:
            case M12.Abi.SyscallABI.SYS_THREAD_CTL:
                return 2;
            case M12.Abi.SyscallABI.SYS_PORT_CALL:
            case M12.Abi.SyscallABI.SYS_PORT_REPLY_RECV:
                return 4;
            case M12.Abi.SyscallABI.SYS_MMAP_FIXED:
            case M12.Abi.SyscallABI.SYS_MUNMAP:
            case M12.Abi.SyscallABI.SYS_GC_MAP:
            case M12.Abi.SyscallABI.SYS_STAT64:
            case M12.Abi.SyscallABI.SYS_STAT_LINUX:
            case M12.Abi.SyscallABI.SYS_RENAME:
            case M12.Abi.SyscallABI.SYS_LINK:
            case M12.Abi.SyscallABI.SYS_FAT_READ:
            case M12.Abi.SyscallABI.SYS_FAT_READ_LEN:
            case M12.Abi.SyscallABI.SYS_FAT_WRITE_FILE:
            case M12.Abi.SyscallABI.SYS_FAT_LIST_DIR:
                return 1 | 2;
            case M12.Abi.SyscallABI.SYS_FSTATAT:
            case M12.Abi.SyscallABI.SYS_PATHAT:
            case M12.Abi.SyscallABI.SYS_SIGACTION:
            case M12.Abi.SyscallABI.SYS_SIGACTION_EX:
            case M12.Abi.SyscallABI.SYS_SIGPROCMASK:
            case M12.Abi.SyscallABI.SYS_RECV_SHM_FROM:
            case M12.Abi.SyscallABI.SYS_THREAD_CREATE:
                return 2 | 4;
            case M12.Abi.SyscallABI.SYS_EXECV:
            case M12.Abi.SyscallABI.SYS_EXECVE:
            case M12.Abi.SyscallABI.SYS_RECV_SHM:
                return 1 | 2 | 4;
            default:
                return 0;
        }
    }

    // checks 90-92: the buffers of SYS_READDIR and SYS_NETIO whole
    private static void HmWideBuffers()
    {
        // a page of the high window (the plain mmap): above 128 GB
        nint hb = (nint)Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_MMAP, 4096, Sys.PROT_READ | Sys.PROT_WRITE, 0);
        int dfd = Sys.OpenPtr(Sys.StrPtr("/BIN"), 0);
        int n = dfd >= 0 ? Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_READDIR, dfd, hb, 1024) : -9;
        PxEq(90, (long)hb >= M12.Abi.MemoryLayout.USER_HIGH_BASE && n > 0 ? 1 : 0, 1);
        int byPath = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_FAT_LIST_DIR, Sys.StrPtr("BIN"), hb, 1024);
        PxEq(91, n == byPath ? 1 : 0, 1);
        if (n <= 0 || n != byPath)
            Console.WriteLine("himem: readdir fd {0}: {1} (errno {2}), FAT_LIST_DIR {3}, buffer {4:X}", dfd, n, Sys.Errno(), byPath, (long)hb);
        if (dfd >= 0)
            Sys.Close(dfd);
        int r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_NETIO, 9999, hb, 16);
        PxEq(92, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EPERM ? 1 : 0, 1);
        if ((long)hb > 0)
            Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, hb, 4096, 0);
    }

    // Linux x86-64 numbers (not M12's: Check-Abi's SYS_* rule is for these
    // doors' own numbers); MADV_DONTNEED 4
    private const long LNX_MPROTECT = 10, LNX_MUNMAP = 11, LNX_MADVISE = 28;
    private const long LNX_MADV_DONTNEED = 4;

    // checks 70-72: no process of the system keeps its own memory low
    private static void HmEveryProcess()
    {
        int seen = 0;
        int withHeap = 0;
        int lowOnes = 0;
        int p = 0;
        while (p < M12.Abi.KernelConstants.SLOT_LIMIT)
        {
            int r = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_SMP, 162, p);
            if (r >= 0)
            {
                seen = seen + 1;
                if ((r & 0xFFFF) > 0)
                    withHeap = withHeap + 1;
                if ((r >> 16) > 0)
                {
                    lowOnes = lowOnes + 1;
                    Console.Write($" [slot {p}: {r >> 16} low]");
                }
            }
            p = p + 1;
        }
        PxEq(70, seen >= 8 ? 1 : 0, 1);         // init, the disk, block, FAT32, RAMFS, VFS, screen, shell, this one
        PxEq(71, withHeap >= 10 ? 1 : 0, 1);    // not all: a program maps its GC heap at its first `new`
        PxEq(72, lowOnes, 0);
    }

    // checks 56-69: mprotect of the middle page of three, each scratch array
    // refused in turn
    private static unsafe void HmProtectNoMemory(long at, int rw)
    {
        int f = 4096;
        nint p = (nint)at;
        int nomem = M12.Abi.SyscallABI.ENOMEM;
        int inv = M12.Abi.SyscallABI.SYS_INVARIANTS;
        int admin = Sys.AwaitCaps(Sys.CAP_SYS_ADMIN, 200);
        long r = Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_MMAP_FIXED, p, 3 * f, rw);
        PxEq(56, r == at && admin != 0 ? 1 : 0, 1);
        if (r != at || admin == 0)
            return;
        *(long*)(p + f) = 0x5AFE;
        int k = 1;
        while (k <= 3)
        {
            Sys.RawSyscall3(inv, M12.Abi.SyscallABI.PI_SMP, 161, k);
            int bad = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_PROTECT, p + f, Sys.PROT_READ, 0);
            PxEq(54 + k * 3, bad == -1 && Sys.Errno() == nomem ? 1 : 0, 1);
            PxEq(55 + k * 3, HmRowAt(p, p + 3 * f), 1);            // still one row
            *(long*)(p + f) = *(long*)(p + f) + 1;                 // still writable
            PxEq(56 + k * 3, *(long*)(p + f) == 0x5AFE + k ? 1 : 0, 1);
            k = k + 1;
        }
        PxEq(66, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_PROTECT, p + f, Sys.PROT_READ, 0), 0);
        PxEq(67, HmRowAt(p + f, p + 2 * f), 1);
        PxEq(68, Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_VMA_INFO, 0, 0, 0), 0);
        PxEq(69, Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_MUNMAP, p, 3 * f, 0), 0);
    }

    // checks 34-41: the kernel's own calls with a data pointer in the page at g
    private static unsafe void HmKernelCalls(nint g, long he)
    {
        byte* low = stackalloc byte[64];
        int n1 = Sys.GetArg(0, g, 64);
        int n2 = Sys.GetArg(0, (nint)low, 64);
        int same = n1 > 0 && n1 == n2 ? 1 : 0;
        int i = 0;
        while (same == 1 && i < n1)
        {
            if (*(byte*)(g + i) != low[i])
                same = 0;
            i = i + 1;
        }
        PxEq(34, same, 1);

        nint word = g + 256;
        *(int*)word = 5;
        int r = Sys.FutexWait(word, 6, 10);
        PxEq(35, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EAGAIN ? 1 : 0, 1);
        r = Sys.FutexWait(word, 5, 1);
        PxEq(36, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.ETIMEDOUT ? 1 : 0, 1);
        PxEq(37, Sys.FutexWake(word, 1), 0);

        nint outw = g + 512;
        *(int*)outw = -5;
        int me = Sys.GetPid();
        int c = Sys.Fork();
        if (c == 0)
        {
            Sys.Send(me, 777);
            Sys.Recv(0);                        // alive until we have read the sender
            Sys.ExitStatus(0);
        }
        r = Sys.Recv(outw);
        Sys.Send(c, 1);
        PxWaitStatus(c);
        PxEq(38, r == 777 && *(int*)outw == c ? 1 : 0, 1);

        int port = Sys.PortCreate();
        *(int*)outw = -5;
        r = -1;
        if (port >= 0 && Sys.PortSend(port, 4242) >= 0)
            r = Sys.PortRecv(port, outw);
        PxEq(39, r == 4242 && *(int*)outw != -5 ? 1 : 0, 1);

        // SYS_WRITE's string at g + 1024, through a stdout redirected to a pipe
        string text = "HIMEM-OUT";
        nint s = g + 1024;
        i = 0;
        while (i < text.Length)
        {
            *(byte*)(s + i) = (byte)text[i];
            i = i + 1;
        }
        *(byte*)(s + i) = 0;
        int* fds = stackalloc int[2];
        int ok = 0;
        if (Sys.Pipe((nint)fds) == 0)
        {
            c = Sys.Fork();
            if (c == 0)
            {
                Sys.Dup2(fds[1], 1);
                Sys.Close(fds[0]);
                int w = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_WRITE, (long)s, 0, 0);
                Sys.ExitStatus(w == text.Length ? 0 : 1);
            }
            Sys.Close(fds[1]);
            byte* got = stackalloc byte[32];
            int n = Sys.Read(fds[0], (nint)got, 32);
            int st = PxWaitStatus(c);
            Sys.Close(fds[0]);
            if (n == text.Length && st == 0)
            {
                ok = 1;
                i = 0;
                while (i < n)
                {
                    if (got[i] != (byte)text[i])
                        ok = 0;
                    i = i + 1;
                }
            }
        }
        PxEq(40, ok, 1);

        r = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_FUTEX_WAKE, he + 64, 1, 0);
        PxEq(41, r == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
    }

    // checks 23-33: the file calls with their buffers at f (6 pages, see above)
    private const string HmWord = "wide-argv-4.6";

    private sealed class HmBox
    {
        public HmBox Next;
        public long Value;
        public string Name;
    }

    // Step 4.7: the programs' GC heap above 128 GB.
    private static void HmGcHeap()
    {
        long gb = M12.Abi.MemoryLayout.USER_GC_HEAP_BASE;
        long ge = gb + M12.Abi.MemoryLayout.USER_GC_HEAP_MAX;
        string s = $"himem gc heap {Sys.Uptime()}";
        long a = GcPrecise.AddressOf(s);
        PxEq(49, a >= gb && a < ge ? 1 : 0, 1);
        HmBox head = new HmBox();
        head.Next = new HmBox();
        head.Next.Value = 0x0123456789ABCDEFL;
        head.Next.Name = $"inner {Sys.Uptime()}";
        int k = 0;
        while (k < 2000)
        {
            HmBox junk = new HmBox();     // garbage around it
            junk.Value = k;
            k = k + 1;
        }
        Gc.Collect();
        // the freed blocks used again: an object the collector missed (its
        // only reference a field - read cut to 32 bits, it is not found) is
        // now someone else's, zeroed and written over
        k = 0;
        while (k < 4000)
        {
            HmBox reuse = new HmBox();
            reuse.Value = -1;
            reuse.Name = "reused";
            k = k + 1;
        }
        PxEq(50, head.Next != null && head.Next.Value == 0x0123456789ABCDEFL
            && head.Next.Name.Length > 6 && head.Next.Name[0] == (char)105 && head.Next.Name[5] == (char)32 ? 1 : 0, 1);
        object o = new HmBox();
        int held = 0;
        lock (o)
        {
            Gc.Collect();
            held = System.Threading.Monitor.IsEntered(o) ? 1 : 0;
        }
        PxEq(51, held == 1 && !System.Threading.Monitor.IsEntered(o) ? 1 : 0, 1);
    }

    private static unsafe void HmPut(nint at, string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            *(byte*)(at + i) = (byte)s[i];
            i = i + 1;
        }
        *(byte*)(at + i) = 0;
    }

    // Step 4.6: everything exec reads, in the window at x.
    private static unsafe void HmExec(nint x, long he)
    {
        nint path = x;
        HmPut(path, "BIN/TEST.ELF");
        HmPut(x + 64, "child");
        HmPut(x + 80, "--one");
        HmPut(x + 96, "hmargs");
        HmPut(x + 112, HmWord);
        HmPut(x + 160, "HM=1");
        long* argv = (long*)(x + 256);
        argv[0] = x + 64;
        argv[1] = x + 80;
        argv[2] = x + 96;
        argv[3] = x + 112;
        argv[4] = 0;
        long* envp = (long*)(x + 320);
        envp[0] = x + 160;
        envp[1] = 0;
        int c = Sys.ExecVEnv(path, (nint)argv, (nint)envp);
        PxEq(45, c > 0 ? PxWaitStatus(c) : -Sys.Errno(), 42);
        int k = Sys.Fork();
        if (k == 0)
        {
            Sys.ExecveEnv(path, (nint)argv, (nint)envp);
            Sys.ExitStatus(100 + Sys.Errno());
        }
        PxEq(46, PxWaitStatus(k), 42);
        // a string past the window, an envp array past it: EFAULT, nothing started
        long* bad = (long*)(x + 384);
        bad[0] = he + 0x1000;
        bad[1] = 0;
        c = Sys.ExecVEnv(path, (nint)bad, 0);
        PxEq(47, c == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
        c = Sys.ExecVEnv(path, (nint)argv, (nint)(he + 0x1000));
        PxEq(48, c == -1 && Sys.Errno() == M12.Abi.SyscallABI.EFAULT ? 1 : 0, 1);
    }

    // `child --one hmargs <word>` (HmExec): argv[0] the path, then those
    // four; exit 42 when they came whole, 43 otherwise. No output.
    private static void RunHmArgs()
    {
        int ok = Sys.GetArgc() == 5 ? 1 : 0;
        nint b = Heap.Alloc(64);
        if (ok != 0 && Sys.GetArg(4, b, 64) == HmWord.Length)
        {
            int i = 0;
            while (i < HmWord.Length)
            {
                if (PeekByte(b + i) != HmWord[i])
                    ok = 0;
                i = i + 1;
            }
        }
        else
            ok = 0;
        Sys.ExitStatus(ok != 0 ? 42 : 43);
    }

    private static unsafe void HmFiles(nint f)
    {
        nint src = f;
        nint dst = f + 8192;
        nint cell = f + 4 * 4096;
        nint path = cell + 2048;
        nint ro = f + 5 * 4096;
        nint none = f + 6 * 4096;              // not mapped
        string name = "/VAR/TMP/HIMEM.TMP";
        int i = 0;
        while (i < name.Length)
        {
            *(byte*)(path + i) = (byte)name[i];
            i = i + 1;
        }
        *(byte*)(path + i) = 0;
        i = 0;
        while (i < 6000)
        {
            *(byte*)(src + i) = (byte)(i * 7 + 3);
            i = i + 1;
        }
        int efault = M12.Abi.SyscallABI.EFAULT;

        int fd = Sys.OpenPtr(path, M12.Abi.SyscallABI.O_RDWR | M12.Abi.SyscallABI.O_CREAT | M12.Abi.SyscallABI.O_TRUNC);
        PxEq(23, fd >= 0 ? 1 : 0, 1);
        if (fd < 0)
            return;
        PxEq(24, Sys.FWrite(fd, src, 6000), 6000);
        *(long*)cell = 100;
        int s = Sys.Lseek64(fd, cell, 0);
        PxEq(25, s == 0 && *(long*)cell == 100 ? 1 : 0, 1);
        Sys.Lseek(fd, 0, 0);
        int got = Sys.Read(fd, dst, 6000);
        int same = 1;
        i = 0;
        while (i < 6000)
        {
            if (*(byte*)(dst + i) != *(byte*)(src + i))
                same = 0;
            i = i + 1;
        }
        PxEq(26, got == 6000 && same == 1 ? 1 : 0, 1);
        *(long*)(cell + 8) = 0;
        PxEq(27, Sys.Fstat64(fd, cell + 8) == 0 && *(long*)(cell + 8) == 6000 ? 1 : 0, 1);

        Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_PROTECT, ro, Sys.PROT_READ, 0);
        Sys.Lseek(fd, 0, 0);
        int r1 = Sys.Read(fd, ro, 100);
        PxEq(28, r1 == -1 && Sys.Errno() == efault && *(long*)ro == 0 ? 1 : 0, 1);
        Sys.Lseek(fd, 0, 0);
        r1 = Sys.Read(fd, none, 100);
        PxEq(29, r1 == -1 && Sys.Errno() == efault ? 1 : 0, 1);

        // the fd with an upper half: refused (EFAULT) before the server
        r1 = Sys.RawSyscallWide(M12.Abi.SyscallABI.SYS_READ, (1L << 32) | (long)fd, dst, 10);
        PxEq(30, r1 == -1 && Sys.Errno() == efault ? 1 : 0, 1);

        nint pair = cell + 64;
        int pr = Sys.Pipe(pair);
        int ok = 0;
        if (pr == 0)
        {
            int rd = *(int*)pair;
            int wr = *(int*)(pair + 4);
            if (Sys.FWrite(wr, src + 1000, 100) == 100 && Sys.Read(rd, dst + 7000, 100) == 100
                && *(long*)(dst + 7000) == *(long*)(src + 1000) && *(long*)(dst + 7092) == *(long*)(src + 1092))
                ok = 1;
            Sys.Close(rd);
            Sys.Close(wr);
        }
        PxEq(31, ok, 1);
        PxEq(32, Sys.Close(fd), 0);
        int st = Sys.Stat(path);
        PxEq(33, st == 6000 && Sys.Unlink(path) == 0 && Sys.Stat(path) < 0 ? 1 : 0, 1);
    }

    // In a child: one page in each of 4 GBs of the window, written - a page
    // directory and a table each; 0 = all four mapped and written.
    private static unsafe int HmChild(long hb)
    {
        int g = 1;
        while (g <= 4)
        {
            nint q = (nint)(hb + g * 0x40000000L);
            if (Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_MMAP_FIXED, q, 4096, Sys.PROT_READ | Sys.PROT_WRITE) != (long)q)
                return 1;
            *(int*)q = g;
            g = g + 1;
        }
        return 0;
    }

    // 1 iff one of our VMA rows is exactly [s, e) (SYS_VMA_INFO, whole result)
    private static int HmRowAt(nint s, nint e)
    {
        int n = Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_VMA_INFO, 3, 0, 0);
        int i = 0;
        while (i < n)
        {
            long rs = Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_VMA_INFO, Sys.VMA_ROW_START + i, 0, 0);
            long re = Sys.RawSyscallWideL(M12.Abi.SyscallABI.SYS_VMA_INFO, M12.Abi.SyscallABI.VMA_ROW_END + i, 0, 0);
            if (rs == (long)s && re == (long)e)
                return 1;
            i = i + 1;
        }
        return 0;
    }
}
