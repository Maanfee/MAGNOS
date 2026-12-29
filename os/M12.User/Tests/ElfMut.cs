namespace M12.User;

/// <summary>
/// test elfmut - host-side ELF fuzzer, M12 side. build.sh takes the REAL
/// toolchain output hello.elf and writes 64 randomly mutated copies to
/// FUZZ/M00.ELF .. FUZZ/M63.ELF (header bytes, program header bytes, any
/// byte, 32-bit boundary values, code bytes around the entry point,
/// truncation - deterministic, every change
/// logged in build/elfmut/manifest.txt). Unlike test elffuzz (hand-made
/// 256-byte image, mutated in M12), the input here is a real linked
/// program with real segments, code and data.
///
/// Each mutant is Exec'd: the kernel may refuse it, or load it - and then
/// it may exit, die on garbage (SIGSEGV/SIGILL/SIGFPE), or still be
/// running when it is killed after a moment. All of those are fine. What
/// must hold: the kernel never goes down, the unmodified hello.elf runs
/// before AND after, and afterwards frames (+-4), Memory.Verify, wait
/// queues, fd accounting, Scheduler.Verify and the VMA checker are clean.
///
/// Prints one character per mutant (index = Mnn): r refused, 0 exited 0,
/// x exited non-zero, K still running (killed), S SIGSEGV, I SIGILL,
/// F SIGFPE, ? other status, - not on disk.
/// </summary>
public static class ElfMut
{
    private const int Count = 64;
    private static nint path;
    private static nint marks;             // one result char per mutant, printed at the end

    public static void Run()
    {
        path = Heap.Alloc(32);
        marks = Heap.Alloc(Count + 8);
        CopyStr(Sys.StrPtr("FUZZ/M00.ELF"), path);
        WarmUp();
        int freeBefore = Sys.MemFree();
        int schedBefore = Sys.SchedVerify(1);
        int fdBefore = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL);
        int vmaBefore = Sys.VmaInfo(Sys.VMA_TOTAL);

        if (Control() != 0)
        {
            TestVerdict.Fail();
            Heap.Free(path);
            Heap.Free(marks);
            return;
        }

        int refused = 0;
        int ran = 0;
        int missing = 0;
        int exited = 0;
        int killed = 0;
        int died = 0;
        int i = 0;
        while (i < Count)
        {
            PokeB(path + 6, 48 + i / 10);
            PokeB(path + 7, 48 + i % 10);
            int pid = Sys.ExecPtr(path);
            if (pid < 0)
            {
                if (Sys.Errno() == 2)
                {
                    missing = missing + 1;
                    PokeB(marks + i, 45);          // -
                }
                else
                {
                    refused = refused + 1;
                    PokeB(marks + i, 114);         // r
                }
            }
            else
            {
                ran = ran + 1;
                Sys.Sleep(10);
                Sys.Kill(pid);                    // it may be running garbage
                Sys.Wait(pid);
                int st = Sys.WaitStatus();
                int ch = 63;                      // ?
                if (st == 0) { ch = 48; exited = exited + 1; }
                else if (st == 137) { ch = 75; killed = killed + 1; }
                else if (st == 139) { ch = 83; died = died + 1; }
                else if (st == 132) { ch = 73; died = died + 1; }
                else if (st == 136) { ch = 70; died = died + 1; }
                else if (st > 0 && st < 128) { ch = 120; exited = exited + 1; }
                PokeB(marks + i, ch);
            }
            i = i + 1;
        }
        Console.Write("  M00..M63: ");
        int m = 0;
        while (m < Count)
        {
            Console.Write((char)(PeekB(marks + m)));
            m = m + 1;
        }
        Console.WriteLine();

        int controlAfter = Control();
        int delta = freeBefore - Sys.MemFree();
        int mv = Sys.MemVerify();
        int wq = Sys.WaitQCheck();
        int fdv = Sys.FdInfo(0, Sys.FD_VERIFY_TOTAL) - fdBefore;
        int sv = Sys.SchedVerify(1) - schedBefore;
        int vv = Sys.VmaInfo(Sys.VMA_VERIFY);
        int vt = Sys.VmaInfo(Sys.VMA_TOTAL) - vmaBefore;

        if (missing == Count)
            TestVerdict.Fail();
        else if (controlAfter != 0 || delta < -4 || delta > 4 || mv != 0 || wq != 0 || fdv != 0 || sv != 0 || vv != 0 || vt != 0)
        {
            Console.Write(" elfmut: kernel not intact | control after=");
            Console.Write(controlAfter);
            Console.Write(" frames delta=");
            Console.Write(delta);
            Console.Write(" memverify=");
            Console.Write(mv);
            Console.Write(" waitq=");
            Console.Write(wq);
            Console.Write(" fd=");
            Console.Write(fdv);
            Console.Write(" sched=");
            Console.Write(sv);
            Console.Write(" vma=");
            Console.Write(vv);
            Console.Write("/");
            Console.Write(vt);
            Console.WriteLine();
            TestVerdict.Fail();
        }
        else
        {
            Console.Write(" elfmut (");
            Console.Write(Count - missing);
            Console.Write(" host-mutated hello.elf: refused ");
            Console.Write(refused);
            Console.Write(", loaded ");
            Console.Write(ran);
            Console.Write(" [exited ");
            Console.Write(exited);
            Console.Write(", died ");
            Console.Write(died);
            Console.Write(", killed ");
            Console.Write(killed);
            Console.Write("]; control ran before+after; kernel intact, frames delta ");
            Console.Write(delta);
            Console.WriteLine(")");
            TestVerdict.Pass();
        }
        Heap.Free(path);
        Heap.Free(marks);
    }

    // Read every mutant once before the "before" measurement: the first read
    // of ~7 MB of files grows the FAT server's block cache (up to 1024
    // windows) - memory that stays, counted as lost frames when `elfmut`
    // ran early after boot or after a FAT server restart (frames delta 81).
    private static void WarmUp()
    {
        nint buf = Heap.Alloc(4096);
        int i = 0;
        while (i < Count)
        {
            PokeB(path + 6, 48 + i / 10);
            PokeB(path + 7, 48 + i % 10);
            int fd = Sys.OpenPtr(path, 0);
            if (fd >= 0)
            {
                while (Sys.Read(fd, buf, 4096) > 0)
                {
                }
                Sys.Close(fd);
            }
            i = i + 1;
        }
        PokeB(path + 6, 48);
        PokeB(path + 7, 48);
        Heap.Free(buf);
    }

    // The unmodified program: must load, run and exit 0. Returns 0 if so.
    private static int Control()
    {
        int pid = Sys.Exec("BIN/HELLO.ELF");
        if (pid < 0)
            return -1;
        if (Sys.Wait(pid) != pid)
            return -2;
        return Sys.WaitStatus();
    }

    private static void CopyStr(nint src, nint dst)
    {
        int i = 0;
        int c = PeekB(src);
        while (c != 0)
        {
            PokeB(dst + i, c);
            i = i + 1;
            c = PeekB(src + i);
        }
        PokeB(dst + i, 0);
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

}
