namespace M12.User;

/// <summary>
/// `test fpu`: the CPU state each process owns beyond the 10 registers the
/// kernel always saved - r12-r15, x87, XMM0-15 and MXCSR (process.asm
/// proc_fpu: FXSAVE per process, switched only when another process runs).
///   A  three processes at once, each with its own pattern in r12-r15,
///      xmm0-15 (both halves) and MXCSR, yielding 300 times: none sees
///      another's (m12_test_regkeep, user_sys.asm)
///   B  compiled float / double code (M12AOT's SSE2 path) gives the same
///      bits in two processes running side by side as alone
///   C  a signal handler that destroys r12-r15, xmm, the x87 stack and
///      MXCSR: after each sigreturn the interrupted code has all of it back
///      (the signal frame carries the FXSAVE image)
///   D  fork copies the FPU state: a child computing on continues bit-exact
/// </summary>
public static partial class Test
{
    private static unsafe long FpBits(double d) { return *(long*)&d; }

    // A float / double series that yields now and then, so it is preempted
    // and switched in the middle of its loop.
    private static double FpuSeries(int n)
    {
        double s = 0;
        float f = 1.0f;
        int i = 1;
        while (i <= n)
        {
            s = s + 1.0 / ((double)i * i);
            f = f * 1.0001f + 0.5f / i;
            if (i % 64 == 0)
                Sys.Yield();
            i = i + 1;
        }
        return s + f;
    }

    private static void RunFpuTest()
    {
        PxBegin();
        nint sb = Heap.Alloc(16);
        int me = Sys.GetPid();

        // ---- A: three processes, three register patterns ----
        int c1 = Sys.Fork();
        if (c1 == 0)
            Sys.ExitStatus(Sys.TestRegKeep(300, 0x1122334455667788));
        int c2 = Sys.Fork();
        if (c2 == 0)
            Sys.ExitStatus(Sys.TestRegKeep(300, unchecked((long)0x8877665544332211)));
        PxEq(100, Sys.TestRegKeep(300, 0x0F0E0D0C0B0A0908), 0);
        PxEq(101, PxWaitStatus(c1), 0);
        PxEq(102, PxWaitStatus(c2), 0);

        // ---- B: compiled float code, side by side ----
        long alone = FpBits(FpuSeries(3000));
        c1 = Sys.Fork();
        if (c1 == 0)
            Sys.ExitStatus(FpBits(FpuSeries(3000)) == alone ? 0 : 1);
        c2 = Sys.Fork();
        if (c2 == 0)
            Sys.ExitStatus(FpBits(FpuSeries(3000)) == alone ? 0 : 1);
        PxEq(110, FpBits(FpuSeries(3000)) == alone ? 1 : 0, 1);
        PxEq(111, PxWaitStatus(c1), 0);
        PxEq(112, PxWaitStatus(c2), 0);

        // ---- C: a handler that clobbers everything ----
        int c = Sys.Fork();
        if (c == 0)
        {
            SgAct(M12.Abi.SyscallABI.SIGUSR1, Sys.TestFpuClobberAddr(), 0, 0);
            Sys.Send(me, 0x51);
            // keep computing until the handler really ran in the middle of it
            // (however late the parent gets the CPU), then two rounds more
            int bad = 0;
            int rounds = 0;
            int after = 0;
            while (after < 2 && rounds < 400)
            {
                bad = bad + Sys.TestRegKeep(2000, 0x5A5A5A5A12345678);
                if (Sys.TestFpuClobbers() != 0)
                    after = after + 1;
                rounds = rounds + 1;
            }
            if (Sys.TestFpuClobbers() == 0)
                bad = bad + 100;                  // the handler never ran: proves nothing
            Sys.ExitStatus(bad);
        }
        PxEq(120, Sys.Recv(sb), 0x51);
        int k = 0;
        while (k < 2000 && Sys.KillSig(c, M12.Abi.SyscallABI.SIGUSR1) == 0)   // until it is gone
        {
            Sys.Sleep(3);
            k = k + 1;
        }
        PxEq(121, PxWaitStatus(c), 0);

        // ---- D: fork in the middle of a computation ----
        double half = FpuSeries(1500);
        c = Sys.Fork();
        double rest = half * 1.5 + FpuSeries(700);
        if (c == 0)
            Sys.ExitStatus(FpBits(rest) == FpBits(half * 1.5 + FpuSeries(700)) ? 0 : 1);
        PxEq(130, PxWaitStatus(c), 0);

        PxKernelClean(140);
        if (pxBad == 0)
            TestVerdict.Pass("fpu (r12-r15 + xmm0-15 + MXCSR kept per process across 3x300 switches; compiled float/double code bit-identical side by side; a handler clobbering r12-r15/xmm/x87/MXCSR undone by sigreturn; fork copies the FPU state; {0} checks)", pxChecks);
        else
            TestVerdict.Fail("fpu: {0} of {1} checks failed", pxBad, pxChecks);
    }
}
