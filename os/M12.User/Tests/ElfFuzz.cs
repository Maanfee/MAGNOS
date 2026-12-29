namespace M12.User;

/// <summary>
/// test elffuzz - ELF validation in the kernel's loader, inputs made here.
/// Starts from a minimal VALID image (one R+X PT_LOAD at the image base,
/// code = exit syscall) that must really run - otherwise every rejection
/// below would prove nothing. Then:
///   * named malformed images (magic, class, byte order, type, machine,
///     truncated header, phdr table outside the file / huge / high dword,
///     phnum 0 / &gt;16, phentsize &lt;56, segment offset/size outside the
///     file, filesz &gt; memsz, 32-bit overflows, vaddr below / beyond the
///     image window, non-power-of-two p_align, W+X segment, W and X
///     segments sharing a page, entry outside every segment, entry in a
///     non-executable segment, entry high dword, no PT_LOAD, oversized
///     image, an interpreter that is no shared object): each must be
///     refused with -1 / ENOEXEC or EINVAL, to a spawn and to an execve,
///     whose caller must run on in its own address space;
///   * tolerated shapes (odd e_phoff, two identical overlapping segments):
///     either run or be refused - never anything else;
///   * RandomCases random mutations of the header + program header (entry
///     kept): anything may happen to the child (refused, runs and exits,
///     or dies on garbage code - it is killed after a moment), but the
///     kernel must stay intact.
/// Afterwards: frames +-4, Memory.Verify, wait queues, fd accounting and
/// Scheduler.Verify all clean.
/// </summary>
public static class ElfFuzz
{
    private const int Base = M12.Abi.MemoryLayout.USER_IMAGE_BASE;          // AddressSpace.UserImageBase
    private const int ImageLimit = M12.Abi.MemoryLayout.USER_IMAGE_LIMIT;  // AddressSpace.UserImageLimit
    private const int FileSize = 256;
    private const int CodeOff = 192;
    private const int PathOff = 208;
    private const int RandomCases = 150;
    private static nint img;
    private static int seed;
    private static int fails;
    private static int firstFail;
    private static int firstFailPid;
    private static int firstFailErrno;
    private static int rejected;
    private static int tolRan;
    private static int tolRejected;
    private static int randRan;
    private static int randRejected;

    public static void Run()
    {
        img = Heap.Alloc(FileSize + 16);
        Heap.Free(Heap.Alloc(64));
        seed = (int)Sys.Uptime() | 1;
        fails = 0;
        firstFail = 0;
        rejected = 0;
        tolRan = 0;
        tolRejected = 0;
        randRan = 0;
        randRejected = 0;
        int freeBefore = Sys.MemFree();
        int schedBefore = Sys.SchedVerify(1);
        int fdBefore = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL);

        // Control: the unmodified image must load, run and exit.
        BuildValid();
        int pid = WriteAndExec(FileSize);
        if (pid < 0 || Sys.Wait(pid) != pid)
        {
            Console.Write(" elffuzz: the valid control image did not run (pid=");
            Console.Write(pid);
            Console.Write(" errno=");
            Console.Write(Sys.Errno());
            Console.WriteLine(") - nothing below would mean anything");
            Heap.Free(img);
            TestVerdict.Fail();
            return;
        }

        int freeAfterControl = Sys.MemFree();
        int c = 1;
        while (c <= 35)
        {
            BuildValid();
            int len = Mutate(c);
            if (len > 0)
                ExpectReject(c, len);
            c = c + 1;
        }

        int freeAfterNamed = Sys.MemFree();
        // Tolerated: run or refused, both fine.
        BuildValid();
        MoveProgramHeader(65);                    // odd e_phoff, phdr really there
        Tolerate(FileSize);
        BuildValid();
        CopyProgramHeader(64, 120);               // two identical R+X segments
        W16(56, 2);
        Tolerate(FileSize);

        int freeAfterTolerated = Sys.MemFree();
        int r = 0;
        while (r < RandomCases)
        {
            BuildValid();
            int n = 1 + Rand(4);
            int k = 0;
            while (k < n)
            {
                int off = Rand(120);
                if (off >= 24 && off < 32)
                    off = off + 8;                // keep e_entry: the stub stays the target
                if (Rand(3) == 0)
                    W32(off & -4, Rand(0x7FFF) * Rand(0x7FFF) + Rand(3) - 1);
                else
                    PokeB(img + off, Rand(256));
                k = k + 1;
            }
            int rp = WriteAndExec(FileSize);
            if (rp >= 0)
            {
                randRan = randRan + 1;
                Sys.Sleep(5);
                Sys.Kill(rp);                     // it may be running garbage
                Sys.Wait(rp);
            }
            else
                randRejected = randRejected + 1;
            r = r + 1;
        }

        int delta = freeBefore - Sys.MemFree();
        int mv = Sys.MemVerify();
        int wq = Sys.WaitQCheck();
        int fdv = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL) - fdBefore;
        int sv = Sys.SchedVerify(1) - schedBefore + Sys.RawSyscall3(M12.Abi.SyscallABI.SYS_INVARIANTS, M12.Abi.SyscallABI.PI_CHECK, 0, 0);
        if (fails == 0 && (delta < -4 || delta > 4 || mv != 0 || wq != 0 || fdv != 0 || sv != 0))
        {
            fails = 1;
            firstFail = 900;
        }
        if (fails == 0)
        {
            Console.Write(" elffuzz (valid control ran; ");
            Console.Write(rejected);
            Console.Write(" malformed images refused with ENOEXEC/EINVAL; tolerated ran/refused ");
            Console.Write(tolRan);
            Console.Write('/');
            Console.Write(tolRejected);
            Console.Write("; ");
            Console.Write(RandomCases);
            Console.Write(" random mutations ran/refused ");
            Console.Write(randRan);
            Console.Write('/');
            Console.Write(randRejected);
            Console.Write("; kernel intact, frames delta ");
            Console.Write(delta);
            Console.WriteLine(")");
            TestVerdict.Pass();
        }
        else
        {
            Console.Write(" elffuzz: failures=");
            Console.Write(fails);
            Console.Write(" first case=");
            Console.Write(firstFail);
            Console.Write(" pid=");
            Console.Write(firstFailPid);
            Console.Write(" errno=");
            Console.Write(firstFailErrno);
            Console.Write(" | frames delta=");
            Console.Write(delta);
            Console.Write(" memverify=");
            Console.Write(mv);
            Console.Write(" waitq=");
            Console.Write(wq);
            Console.Write(" fd=");
            Console.Write(fdv);
            Console.Write(" sched=");
            Console.Write(sv);
            Console.Write("\n  frames lost per phase: control ");
            Console.Write(freeBefore - freeAfterControl);
            Console.Write(", named ");
            Console.Write(freeAfterControl - freeAfterNamed);
            Console.Write(", tolerated ");
            Console.Write(freeAfterNamed - freeAfterTolerated);
            Console.Write(", random ");
            Console.Write(freeAfterTolerated - (freeBefore - delta));
            Console.WriteLine("\n  (case = number in ElfFuzz.Mutate; pid>=0 means a malformed image was LOADED; 1000 + case = after a refused execve the caller ended with status `pid`, not 77; 900 = kernel checks)");
            TestVerdict.Fail();
        }
        Heap.Free(img);
    }

    // One malformed image per case; returns the file length to write (0 = skip).
    private static int Mutate(int c)
    {
        if (c == 1) { PokeB(img + 0, 0x7E); return FileSize; }            // bad magic
        if (c == 2) { PokeB(img + 3, 0x47); return FileSize; }            // bad magic (last byte)
        if (c == 3) { PokeB(img + 4, 1); return FileSize; }               // ELFCLASS32
        if (c == 4) { PokeB(img + 5, 2); return FileSize; }               // big endian
        if (c == 5) { W16(16, 3); return FileSize; }                      // ET_DYN
        if (c == 6) { W16(18, 3); return FileSize; }                      // EM_386: wrong machine
        if (c == 7) { return 40; }                                        // header truncated
        if (c == 8) { return 64; }                                        // header only, phdr past EOF
        if (c == 9) { W32(32, 200); W16(56, 2); return FileSize; }        // phdr table runs past EOF
        if (c == 10) { W32(32, 0x7FFFFFF0); return FileSize; }            // phoff far outside
        if (c == 11) { W32(36, 1); return FileSize; }                     // phoff high dword
        if (c == 12) { W16(56, 0); return FileSize; }                     // phnum 0
        if (c == 13) { W16(56, 17); return FileSize; }                    // phnum > 16
        if (c == 14) { W16(54, 32); return FileSize; }                    // phentsize < 56
        if (c == 15) { W32(72, 0x1000); return FileSize; }                // p_offset past EOF
        if (c == 16) { W32(96, 0x1000); W32(104, 0x2000); return FileSize; } // p_filesz past EOF
        if (c == 17) { W32(104, 128); return FileSize; }                  // filesz > memsz
        if (c == 18) { W32(72, 0x7FFFFFFF); W32(96, 0x7FFFFFFF); W32(104, 0x7FFFFFFF); return FileSize; } // offset+size overflow
        if (c == 19) { W32(104, 0x7FFFFFFF); return FileSize; }           // vaddr+memsz overflow
        if (c == 20) { W32(80, 0x100000); W32(24, 0x100000 + CodeOff); return FileSize; } // below the image window (kernel)
        if (c == 21) { W32(80, ImageLimit - 0x1000); W32(104, 0x2000); W32(24, ImageLimit - 0x1000 + CodeOff); return FileSize; } // runs past the window
        if (c == 22) { W32(80, -4096); W32(24, -4096 + CodeOff); return FileSize; } // "negative" (kernel half)
        if (c == 23) { W32(84, 1); return FileSize; }                     // p_vaddr high dword
        if (c == 24) { W32(108, 1); return FileSize; }                    // p_memsz high dword
        if (c == 25) { W32(112, 0x1001); return FileSize; }               // unaligned: p_align not a power of two
        if (c == 26) { W32(68, 7); return FileSize; }                     // W+X segment
        if (c == 27)                                                      // W segment sharing the X page
        {
            CopyProgramHeader(64, 120);
            W16(56, 2);
            W32(124, 6);                          // RW
            W32(128, 0);                          // p_offset
            W32(136, Base + 0x800);               // same page as the code
            W32(152, 0);                          // filesz
            W32(160, 0x100);                      // memsz
            return FileSize;
        }
        if (c == 28)
        {
            W32(24, Base + 0x5000);
            return FileSize;
        }         // entry outside every segment
        if (c == 29)
        {
            W32(68, 4);
            return FileSize;
        }                     // NX entry: R-only segment
        if (c == 30)
        {
            W32(28, 1);
            return FileSize;
        }                     // entry high dword
        if (c == 31)
        {
            W32(64, 6);
            return FileSize;
        }                     // no PT_LOAD (PT_PHDR)
        if (c == 32)
        {
            W32(104, 0x08001000);
            return FileSize;
        }           // 128MB + 4KB: over the image window
        if (c == 33)
        {
            W32(104, 0); W32(96, 0);
            return FileSize;
        }        // empty segment: entry in nothing
        if (c == 34)
        {
            PokeB(img + 0, 0); PokeB(img + 1, 0);
            return FileSize;
        } // not an ELF at all
        if (c == 35)                                                      // its interpreter (PT_INTERP) is itself: no shared object
        {
            CopyProgramHeader(64, 120);
            W16(56, 2);
            W32(120, 3);
            W32(128, PathOff);                    // p_offset: the path
            W32(152, 14);                         // p_filesz: with its NUL
            W32(160, 14);
            string path = "/BIN/FUZZ.ELF";
            for (int i = 0; i < path.Length; i++)
                PokeB(img + PathOff + i, path[i]);
            return FileSize;
        }
        return 0;
    }

    private static void ExpectReject(int c, int len)
    {
        int pid = WriteAndExec(len);
        int e = Sys.Errno();
        if (pid >= 0)
        {
            Sys.Kill(pid);
            Sys.Wait(pid);
            Fail(c, pid, e);
            return;
        }
        // refused: ENOEXEC (the loader's ELF.Probe / program plan - Linux's
        // answer for an image it does not execute) or EINVAL (the checks
        // after probing: image window, segment validation)
        if (e != 8 && e != 22)
        {
            Fail(c, pid, e);
            return;
        }
        rejected = rejected + 1;
        // the same file with execve: refused, the caller runs on as it was -
        // its memory, its file descriptors
        int kid = Sys.Fork();
        if (kid == 0)
        {
            int r = Sys.Execve(Sys.StrPtr("BIN/FUZZ.ELF"), 0);
            int why = Sys.Errno();
            Sys.ExitStatus(r == -1 && (why == 8 || why == 22) && Sys.FdInfo(0, Sys.FD_VERIFY) == 0 ? 77 : 1);
        }
        int st = kid > 0 && Sys.Wait(kid) == kid ? Sys.WaitStatus() : -1;
        if (st != 77)
            Fail(1000 + c, st, 0);
    }

    private static void Tolerate(int len)
    {
        int pid = WriteAndExec(len);
        if (pid >= 0)
        {
            tolRan = tolRan + 1;
            Sys.Sleep(5);
            Sys.Kill(pid);
            Sys.Wait(pid);
        }
        else
            tolRejected = tolRejected + 1;
    }

    private static void Fail(int c, int pid, int e)
    {
        if (fails == 0)
        {
            firstFail = c;
            firstFailPid = pid;
            firstFailErrno = e;
        }
        fails = fails + 1;
    }

    // BIN/FUZZ.ELF := the first len bytes of img (O_WRONLY|O_CREAT|O_TRUNC), then Exec it.
    private static int WriteAndExec(int len)
    {
        int fd = Sys.Open("BIN/FUZZ.ELF", 13);
        if (fd < 0)
            return -1000;
        int done = 0;
        while (done < len)
        {
            int w = Sys.FWrite(fd, img + done, len - done);
            if (w <= 0)
                break;
            done = done + w;
        }
        Sys.Close(fd);
        return Sys.Exec("BIN/FUZZ.ELF");
    }

    // A minimal valid ELF64 x86-64 executable: one R+X PT_LOAD mapping the
    // whole file at Base, entry = the exit stub at CodeOff.
    private static void BuildValid()
    {
        int i = 0;
        while (i < FileSize)
        {
            W32(i, 0);
            i = i + 4;
        }
        W32(0, 0x464C457F);                       // \x7F E L F
        W32(4, 0x00010102);                       // ELFCLASS64, LSB, EV_CURRENT
        W16(16, 2);                               // ET_EXEC
        W16(18, 62);                              // EM_X86_64
        W32(20, 1);                               // e_version
        W32(24, Base + CodeOff);                  // e_entry
        W32(32, 64);                              // e_phoff
        W16(52, 64);                              // e_ehsize
        W16(54, 56);                              // e_phentsize
        W16(56, 1);                               // e_phnum
        W32(64, 1);                               // PT_LOAD
        W32(68, 5);                               // PF_R | PF_X
        W32(72, 0);                               // p_offset
        W32(80, Base);                            // p_vaddr
        W32(88, Base);                            // p_paddr
        W32(96, FileSize);                        // p_filesz
        W32(104, 0x1000);                         // p_memsz
        W32(112, 0x1000);                         // p_align
        // exit stub: mov eax,1 ; xor ecx,ecx ; xor edx,edx ; int 0x80 ; jmp $
        PokeB(img + CodeOff + 0, 0xB8);
        PokeB(img + CodeOff + 1, 1);
        PokeB(img + CodeOff + 2, 0);
        PokeB(img + CodeOff + 3, 0);
        PokeB(img + CodeOff + 4, 0);
        PokeB(img + CodeOff + 5, 0x31);
        PokeB(img + CodeOff + 6, 0xC9);
        PokeB(img + CodeOff + 7, 0x31);
        PokeB(img + CodeOff + 8, 0xD2);
        PokeB(img + CodeOff + 9, 0xCD);
        PokeB(img + CodeOff + 10, 0x80);
        PokeB(img + CodeOff + 11, 0xEB);
        PokeB(img + CodeOff + 12, 0xFE);
    }

    // Program header at 64 moved to `to` (e_phoff updated).
    private static void MoveProgramHeader(int to)
    {
        CopyProgramHeader(64, to);
        int i = 64;
        while (i < to && i < 64 + 56)
        {
            PokeB(img + i, 0);
            i = i + 1;
        }
        W32(32, to);
    }

    private static void CopyProgramHeader(int from, int to)
    {
        int i = 55;
        while (i >= 0)
        {
            PokeB(img + to + i, PeekB(img + from + i));
            i = i - 1;
        }
    }

    private static void W16(int off, int v)
    {
        PokeB(img + off, v);
        PokeB(img + off + 1, v >> 8);
    }

    private static void W32(int off, int v)
    {
        PokeB(img + off, v);
        PokeB(img + off + 1, v >> 8);
        PokeB(img + off + 2, v >> 16);
        PokeB(img + off + 3, v >> 24);
    }

    private static void PokeB(nint addr, int v)
    {
        nint al = addr & -4;
        int sh = (int)((addr & 3) * 8);
        int w = Sys.UserProbeRead(al);
        w = (w & ~(255 << sh)) | ((v & 255) << sh);
        Sys.UserProbeWrite(al, w);
    }

    private static int PeekB(nint addr)
    {
        return (Sys.UserProbeRead(addr & -4) >> (int)((addr & 3) * 8)) & 255;
    }

    private static int Rand(int bound)
    {
        seed = seed * 1103515245 + 12345;
        return ((seed >> 16) & 0x7FFF) % bound;
    }

}
