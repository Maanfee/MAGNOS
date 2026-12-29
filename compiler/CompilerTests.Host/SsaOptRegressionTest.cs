namespace M12.CompilerTests;

// Regression test for the SSA local-optimization pipeline (Dominators ->
// SSA.PlacePhis/Rename -> ConstProp -> CopyProp -> ConstProp ->
// StrengthReduction -> Cse -> DceLocals -> phi-strip, wired via
// compiler/M12.AOT/Common/IR/SsaOptPipeline.cs).
// Exercises the shapes an audit of that pipeline found were load-bearing
// before it was wired in: dead-store elimination staying correct, an
// if/else reassignment forcing a real IRLocalPhi (and the phi-strip step
// that removes it before lowering), a trivial same-constant phi collapsing
// via ConstProp, CopyProp's own soundness specifically - CopyProp's first
// version rewrote a copy's use unconditionally (like textbook copy
// propagation), which is unsound under this compiler's shared-physical-slot
// local model (every SSA version of a local reads/writes the SAME stack
// slot, keyed by raw index - see CopyProp.cs's own header comment). The
// shipped version only propagates when it can prove, via a dominator-tree
// walk, that the source's value hasn't been overwritten between the copy
// and the use. CheckCopyPropDanger below is the actual regression test for
// that fix (uses a runtime, non-constant value so ConstProp can't paper
// over a broken CopyProp); CheckCopyPropSentinel is a softer, constant-
// valued version of the same shape kept for continuity with the original
// audit. CheckCseArgEpoch exercises Cse.cs's one genuinely new mechanism -
// a per-block "epoch" counter that tracks `starg` reassignment for
// argument-operand CSE keys (arguments aren't SSA-versioned at all, so this
// needed its own bookkeeping) - three occurrences of the same expression,
// with a reassignment between the first and second but not the second and
// third, must merge only the second and third.
//
// CheckStrengthReduceLoop specifically targets the exact bug CLASS that a
// real, shipped Cse.cs bug turned out to be (see Cse.cs's own header
// comment and docs/EN/RegressionTestTable.md - a real boot crash, found only
// via an actual QEMU boot, not any synthetic test): eliminating/replacing
// an IR node without exactly matching the ORIGINAL node's stack push/pop
// arity leaves garbage on the stack that a straight-line method's own
// epilogue silently wipes out, but that accumulates without bound inside a
// LOOP until the stack overflows. StrengthReduction.cs's design is safe by
// construction (a same-arity, 1-for-1 node swap - see its own header
// comment), but this loop-shaped check exists as the exact forcing
// function that would have caught the Cse.cs bug on day one, applied
// proactively here rather than after a crash.
//
// IMPORTANT CAVEAT (found the hard way while verifying CopyProp): this
// project builds with <Optimize>True</Optimize> even in "Debug" config
// (see M12.User.csproj and the host project), so Roslyn itself already folds away many of
// these simple straight-line patterns before this compiler ever sees them -
// these checks are real correctness sanity checks, but NOT necessarily real
// discriminators for whether CopyProp/Cse's own logic is exercised in this
// exact build. The actual discriminating verification for both was done via
// a separate Optimize=false scratch probe (see docs/EN/RegressionTestTable.md
// for that writeup) - these checks exist for continuity/defense in depth,
// not as the primary evidence either fix works.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same source
// runs on the host CLR - the oracle, compiler/CompilerTests.Host - and, compiled
// by M12AOT, as ring-3 code inside M12 (BIN/CTEST.ELF, `test compiler`).
// Run() returns 1 if every check passed; each failure is reported via CT.
public static class SsaOptRegressionTest
{
    public static int Run()
    {
        int pass = 1;

        pass = CheckDeadStore(0, 41, pass);
        pass = CheckPhiMerge(1, 1, 10, pass);
        pass = CheckPhiMerge(2, 0, 20, pass);
        pass = CheckTrivialPhiConst(3, 1, pass);
        pass = CheckTrivialPhiConst(4, 0, pass);
        pass = CheckCopyPropSentinel(5, pass);
        pass = CheckCopyPropDanger(6, 17, pass);
        pass = CheckCopyPropSafe(7, 9, pass);
        pass = CheckCseArgEpoch(8, 3, 4, 8004003, pass);
        pass = CheckMulShl(9, 5, 40, pass);
        pass = CheckMulNotPow2Untouched(10, 5, 30, pass);
        pass = CheckStrengthReduceLoop(11, 1, 5, 28087, pass);

        return pass;
    }

    // int a = 999; a = 41; return a; - the a=999 store is dead (no read of
    // that SSA version survives ConstProp/DceLocals) and should be turned
    // into a stack-balance-preserving Pop, not affect the real value.
    private static int DeadStore()
    {
        int a = 999;
        a = 41;
        return a;
    }

    private static int CheckDeadStore(int idx, int expected, int pass)
    {
        int actual = DeadStore();
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    // if (takeTrue != 0) r = 10; else r = 20; return r; - both branches
    // define r before the shared use after the join, forcing a real
    // IRLocalPhi at the merge block. Since the two branches assign
    // DIFFERENT constants, ConstProp must NOT fold this to a single value
    // (IncomingVersions genuinely disagree) - exercises
    // PlacePhis+Rename+the phi-strip step together, and confirms the strip
    // didn't drop a real store along with the phi it also removed.
    private static int PhiMerge(int takeTrue)
    {
        int r;
        if (takeTrue != 0)
            r = 10;
        else
            r = 20;
        return r;
    }

    private static int CheckPhiMerge(int idx, int takeTrue, int expected, int pass)
    {
        int actual = PhiMerge(takeTrue);
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    // if (takeTrue != 0) r = 7; else r = 7; return r; - both branches
    // assign the SAME constant, so ConstProp's phi-const-fold path (every
    // incoming version resolves to the same immediate) should fire,
    // folding the phi itself to a constant regardless of which branch
    // actually executed.
    private static int TrivialPhiConst(int takeTrue)
    {
        int r;
        if (takeTrue != 0)
            r = 7;
        else
            r = 7;
        return r;
    }

    private static int CheckTrivialPhiConst(int idx, int takeTrue, int pass)
    {
        int actual = TrivialPhiConst(takeTrue);
        if (actual != 7) { ReportFail(idx); return 0; }
        return pass;
    }

    // int p = 5; int q = p; p = 10; return q; - must stay 5. Note this
    // specific shape is ALSO safe purely via ConstProp (p=5 is a compile-
    // time constant, so q folds to the immediate 5 regardless of whether
    // CopyProp runs or is even sound) - kept as a simple sanity check, but
    // CheckCopyPropDanger below is the real discriminating test, since here
    // ConstProp alone would mask a broken CopyProp.
    private static int CopyPropSentinel()
    {
        int p = 5;
        int q = p;
        p = 10;
        return q;
    }

    private static int CheckCopyPropSentinel(int idx, int pass)
    {
        int actual = CopyPropSentinel();
        if (actual != 5) { ReportFail(idx); return 0; }
        return pass;
    }

    // int p = input; int q = p; p = input + 100; return q; - q and p are
    // DIFFERENT local indices (different physical slots) so this is
    // correct by construction even with no CopyProp at all; it only
    // becomes a real test once CopyProp actually rewrites q's load to
    // read p's slot instead. Since `input` is a runtime argument (not a
    // compile-time constant), ConstProp cannot fold this away - it isolates
    // CopyProp's own soundness: if CopyProp fails to detect the
    // intervening reassignment of p and wrongly propagates anyway, this
    // returns input+100 instead of the correct input.
    private static int CopyPropDanger(int input)
    {
        int p = input;
        int q = p;
        p = input + 100;
        return q;
    }

    private static int CheckCopyPropDanger(int idx, int input, int pass)
    {
        int actual = CopyPropDanger(input);
        if (actual != input) { ReportFail(idx); return 0; }
        return pass;
    }

    // int a = input + 1; int b = a; return b; - a is never reassigned
    // before b's use, so propagating b's load to read a directly is safe.
    // Confirms CopyProp actually does something when it's safe to, not
    // just that it correctly refuses when it isn't (CheckCopyPropDanger
    // above). Correct regardless of whether propagation fires (the value
    // is the same either way) - the .asm was hand-verified separately to
    // confirm the fold actually happens.
    private static int CopyPropSafe(int input)
    {
        int a = input + 1;
        int b = a;
        return b;
    }

    private static int CheckCopyPropSafe(int idx, int input, int pass)
    {
        int actual = CopyPropSafe(input);
        if (actual != input + 1) { ReportFail(idx); return 0; }
        return pass;
    }

    // int t1 = a+b; a = 999; int t2 = a+b; int t3 = a+b; - three occurrences
    // of the same expression shape, but `a` is reassigned between the 1st
    // and 2nd. Cse.cs's per-block argEpoch counter must treat t1 as a
    // DIFFERENT expression from t2/t3 (different epoch for `a`), while
    // correctly merging t2 and t3 (same epoch, no starg between them) into
    // one shared temp. A bug here would either wrongly merge t1 with t2/t3
    // (using a's post-reassignment value where the original was expected)
    // or fail to merge t2 with t3 (missed optimization, not unsound, but
    // still a sign the epoch bookkeeping is wrong).
    private static int CseArgEpoch(int a, int b)
    {
        int t1 = a + b;
        a = 999;
        int t2 = a + b;
        int t3 = a + b;
        return t1 * 1000000 + t2 * 1000 + t3;
    }

    private static int CheckCseArgEpoch(int idx, int a, int b, int expected, int pass)
    {
        int actual = CseArgEpoch(a, b);
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    // x * 8 (a power of two) - StrengthReduction.Run should rewrite this to
    // x << 3. Value-correctness only - the real discriminator (confirming
    // the actual instruction became shl, and that push/pop arity matches
    // exactly) was verified separately via a scratch Optimize=false probe
    // and hand-read .asm, per this file's own header comment on that
    // methodology gap.
    private static int MulShl(int x)
    {
        return x * 8;
    }

    private static int CheckMulShl(int idx, int x, int expected, int pass)
    {
        int actual = MulShl(x);
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    // x * 6 - NOT a power of two, must stay a real Mul. Confirms
    // StrengthReduction.Run's power-of-two guard correctly declines here
    // rather than firing on the nearest power of two by accident.
    private static int MulNotPow2(int x)
    {
        return x * 6;
    }

    private static int CheckMulNotPow2Untouched(int idx, int x, int expected, int pass)
    {
        int actual = MulNotPow2(x);
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    // A loop doing x = x*8 - 1 every iteration. This is the exact forcing
    // function for the bug CLASS a real, shipped Cse.cs bug turned out to
    // be (see this file's own header comment and Cse.cs's) - a stack-arity
    // mismatch is invisible in straight-line code (the method epilogue's
    // `mov rsp,rbp` wipes it out) but accumulates every iteration inside a
    // loop until it corrupts the stack. StrengthReduction.cs's same-arity
    // 1-for-1 node-swap design is safe by construction (confirmed via
    // direct codegen reads before any code was written, unlike Cse.cs's
    // original design), but this check exists so any FUTURE change to
    // StrengthReduction.cs that breaks that invariant has a real chance of
    // being caught here, not just in a synthetic probe nobody re-runs.
    private static int StrengthReduceLoop(int start, int iterations)
    {
        int x = start;
        int i = 0;
        while (i < iterations)
        {
            x = x * 8;
            x = x - 1;
            i = i + 1;
        }
        return x;
    }

    private static int CheckStrengthReduceLoop(int idx, int start, int iterations, int expected, int pass)
    {
        int actual = StrengthReduceLoop(start, iterations);
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static void ReportFail(int idx)
    {
        CT.Fail("SsaOptRegressionTest", idx);
    }
}
