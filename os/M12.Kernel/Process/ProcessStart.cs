namespace M12.Kernel;

/// <summary>
/// The x86-64 System V initial process stack (docs/EN/AbiTarget.md §4) - what
/// a C runtime's _start (glibc's, any static GCC program's) expects at rsp:
///
///   rsp ->  argc
///           argv[0] .. argv[argc-1], NULL
///           envp: NULL (no environment yet)
///           auxv: (tag, value) pairs, AT_NULL last
///   above:  the argv strings, AT_RANDOM's 16 bytes
///
/// rsp is 16-byte aligned at argc (the ABI's process-entry rule). Every
/// new image gets it - spawn and execve - also M12AOT-built programs,
/// which simply never look (they read argv through SYS_GETARG; their entry
/// alignment is the same as before: rsp = 0 mod 16).
/// </summary>
public static partial class Process
{
    private const int AT_NULL = 0, AT_PHDR = 3, AT_PHENT = 4, AT_PHNUM = 5, AT_PAGESZ = 6, AT_BASE = 7,
        AT_FLAGS = 8, AT_ENTRY = 9, AT_UID = 11, AT_EUID = 12, AT_GID = 13, AT_EGID = 14, AT_HWCAP = 16,
        AT_CLKTCK = 17, AT_SECURE = 23, AT_RANDOM = 25, AT_EXECFN = 31;
    private const int AUX_PAIRS = 17;          // pairs written below, AT_NULL included

    // One 8-byte store into pid's (not current) address space; va is
    // 8-aligned, so it never crosses a page.
    private static void StackPut(long cr3, long va, long value)
    {
        long frame = AddressSpace.Translate(cr3, va);
        if (frame != 0)
            Memory.WriteU64(frame + (va & 0xFFF), value);
    }

    // AT_RANDOM: glibc's stack-protector canary and pointer guard come
    // from these 16 bytes - the kernel CSPRNG (Core/Entropy.cs)
    private static long NextRandom()
    {
        return Entropy.Next64();
    }

    /// <summary>Build pid's initial stack from its committed argv and point
    /// its entry context's rsp at argc. phdrVa / phnum: where the image
    /// holds its program headers; entry = AT_ENTRY (the program's, also
    /// when an interpreter runs first); interpBase = AT_BASE.</summary>
    private static void SetInitialStack(int pid, int phdrVa, int phnum, int entry, int interpBase)
    {
        long cr3 = Table[pid].Cr3;
        int sp = Table[pid].UserStackTop;
        int argc = Table[pid].Argc;
        int envc = Table[pid].Envc;
        int bytes = Table[pid].ArgBytes;

        // the strings: the packed block (argv, then envp) as one run of
        // words; the bytes past its end within the last word are zero
        int words = (bytes + 7) / 8;
        sp = sp - words * 8;
        int strBase = sp;
        int w = 0;
        while (w < words)
        {
            long v = Memory.ReadU64(ArgAddr(pid, w * 8));
            int valid = bytes - w * 8;
            if (valid < 8)
                v = v & ((1L << (valid * 8)) - 1);
            StackPut(cr3, sp + w * 8, v);
            w = w + 1;
        }
        sp = sp - 16;                                   // AT_RANDOM
        int rnd = sp;
        StackPut(cr3, rnd, NextRandom());
        StackPut(cr3, rnd + 8, NextRandom());

        int count = 1 + argc + 1 + envc + 1 + 2 * AUX_PAIRS;   // argc, argv + NULL, envp + NULL, auxv
        sp = (sp - count * 8) & -16;
        int p = sp;
        StackPut(cr3, p, argc); p = p + 8;
        // argv[] then envp[]: the address of each string of the block
        int off = 0;
        int a = 0;
        while (a < argc + envc)
        {
            if (a == argc)
            {
                StackPut(cr3, p, 0);                     // argv NULL
                p = p + 8;
            }
            StackPut(cr3, p, strBase + off);
            p = p + 8;
            while (off < bytes && ArgByte(pid, off) != 0)
                off = off + 1;
            off = off + 1;
            a = a + 1;
        }
        if (envc == 0)
        {
            StackPut(cr3, p, 0);                         // argv NULL
            p = p + 8;
        }
        StackPut(cr3, p, 0); p = p + 8;                  // envp NULL
        int uid = Capability.GetUid(pid);
        int euid = Capability.GetEuid(pid);
        p = AuxPut(cr3, p, AT_PHDR, phdrVa);
        p = AuxPut(cr3, p, AT_PHENT, 56);
        p = AuxPut(cr3, p, AT_PHNUM, phnum);
        p = AuxPut(cr3, p, AT_PAGESZ, 4096);
        p = AuxPut(cr3, p, AT_BASE, interpBase);         // the interpreter (ld.so), 0 = none
        p = AuxPut(cr3, p, AT_FLAGS, 0);
        p = AuxPut(cr3, p, AT_ENTRY, entry);
        p = AuxPut(cr3, p, AT_UID, uid);
        p = AuxPut(cr3, p, AT_EUID, euid);
        p = AuxPut(cr3, p, AT_GID, uid);                 // no groups yet: gid = uid
        p = AuxPut(cr3, p, AT_EGID, euid);
        p = AuxPut(cr3, p, AT_HWCAP, 0);
        p = AuxPut(cr3, p, AT_CLKTCK, 100);
        p = AuxPut(cr3, p, AT_SECURE, 0);
        p = AuxPut(cr3, p, AT_RANDOM, rnd);
        if (argc > 0)
            p = AuxPut(cr3, p, AT_EXECFN, strBase);
        else
            p = AuxPut(cr3, p, AT_FLAGS, 0);             // keeps AUX_PAIRS exact
        AuxPut(cr3, p, AT_NULL, 0);

        Memory.WriteU64(ContextAddr(pid) + M12.Abi.ProcessContext.CTX_RSP, (long)sp);
    }

    private static int AuxPut(long cr3, int p, int tag, int value)
    {
        StackPut(cr3, p, tag);
        StackPut(cr3, p + 8, (long)(uint)value);
        return p + 16;
    }
}
