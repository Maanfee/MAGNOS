namespace M12.CompilerTests;

// ABI regression suite: every explicit argument count 0..7 (the full range
// this compiler's calling convention supports - X64Abi.RegisterArgCount=4
// register-passed slots rcx/rdx/r8/r9, X64Abi.MaxArgCount=8 total including
// `this`), with a deliberate I32/I64/Object/Array type mix at each position
// (the shape `Foo(int, long, object, long, int, object, long)`, plus Array).
// Covers call, callvirt, newobj, and return-value handling for every count -
// the register/stack boundary where real bugs have occurred (a 5th+ argument
// scrambling every register arg by one slot in EmitCall, and a separate one
// in the constructor path, EmitNewObj's GC-visibility fix) - so this exercises both EmitCall's and EmitNewObj's
// own, independently-coded register/stack split logic across their real
// boundaries (EmitCall's is 4; EmitNewObj's is 3, since `this` occupies its
// first register slot, so a constructor's stack-passed region starts one
// param earlier than an ordinary call's).
//
// Fixed type sequence at positions 0..6: I32, I64, Object, Array, I32,
// Object, I64. Each ArgN variant (static/instance/ctor) takes the first N of
// these. Every callee folds whatever it actually received into one checksum
// (Fold/FoldL/FoldO/FoldA below, weighted by a distinct prime per position so
// a value landing in the WRONG slot - not just a wrong value - changes the
// result). The driver independently computes the SAME weighted-sum formula
// from the SAME literals/objects BEFORE making the call - if the ABI
// correctly transmits every argument unscrambled and unwidened, actual must
// equal expected trivially (identical formula over what should be identical
// inputs); a scrambled register, a wrong stack slot, or a silently truncated
// I64 changes what the callee actually received, and the checksums diverge.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same source
// runs on the host CLR - the oracle, compiler/CompilerTests.Host - and, compiled
// by M12AOT, as ring-3 code inside M12 (BIN/CTEST.ELF, `test compiler`).
// Run() returns 1 if every check passed; each failure is reported via CT.
public static class AbiRegressionTest
{
    public static int Run()
    {
        int pass = 1;
        pass = RunStatic(pass);
        pass = RunInstance(pass);
        pass = RunCtor(pass);
        pass = RunStackBalance(pass);
        return pass;
    }

    // ============================================================
    // stack balance around 5-7-arg calls: every check above
    // stores the result at once, which hid a codegen bug - EmitCall popped
    // only the stack-passed slots after the call, leaking the rest of the
    // arg region (3/2/1 slots for 5/6/7 args). Here a value already sits on
    // the eval stack under the call (x + F(...), F()+F()+F(), a call as a
    // later argument of another call), and a loop runs long enough that a
    // per-call leak would overflow the 64KB user stack.
    // ============================================================
    private static int RunStackBalance(int pass)
    {
        InitFixture();
        int e5 = SArg5(V0, V1, V2, V3, V4);
        int e6 = SArg6(V0, V1, V2, V3, V4, V5);
        int e7 = SArg7(V0, V1, V2, V3, V4, V5, V6);

        int b1 = 1000 + SArg5(V0, V1, V2, V3, V4);
        if (b1 != 1000 + e5) { ReportFail("balance", 1, 1000 + e5, b1); pass = 0; }

        int b2 = SArg6(V0, V1, V2, V3, V4, V5) + SArg6(V0, V1, V2, V3, V4, V5) + SArg6(V0, V1, V2, V3, V4, V5);
        if (b2 != 3 * e6) { ReportFail("balance", 2, 3 * e6, b2); pass = 0; }

        int b3 = 7 * SArg7(V0, V1, V2, V3, V4, V5, V6) - SArg5(V0, V1, V2, V3, V4);
        if (b3 != 7 * e7 - e5) { ReportFail("balance", 3, 7 * e7 - e5, b3); pass = 0; }

        // inner 5-arg call as the 5th argument of an outer 6-arg call: four
        // outer args are already on the stack under the inner call
        int b4 = SArg6(V0, V1, V2, V3, SArg5(V0, V1, V2, V3, V4), V5);
        int e4 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(e5) * 11 + FoldO(V5) * 13;
        if (b4 != e4) { ReportFail("balance", 4, e4, b4); pass = 0; }

        // 20000 calls: a 1-3 slot leak per call would need 160-480KB of stack
        int acc = 0;
        int i = 0;
        while (i < 20000)
        {
            acc = acc + (SArg7(V0, V1, V2, V3, V4, V5, V6) & 3) + (SArg5(V0, V1, V2, V3, V4) & 1);
            i = i + 1;
        }
        int ea = 20000 * ((e7 & 3) + (e5 & 1));
        if (acc != ea) { ReportFail("balance", 5, ea, acc); pass = 0; }

        return pass;
    }

    // Folds - see this file's own class doc comment. FoldL XORs the high and
    // low 32-bit halves together, so a silently-truncated I64 (register
    // width bug) almost always changes the result instead of accidentally
    // matching.
    private static int Fold(int v) { return v; }
    private static int FoldL(long v)
    {
        int lo = (int)v;
        int hi = (int)(v >> 32);
        return lo ^ hi;
    }
    private static int FoldO(Box b) { return b.V; }
    private static int FoldA(int[] a) { return a[0]; }

    // ============================================================
    // Shared fixture: one canonical value per position, reused identically
    // across the static/instance/ctor groups below - the SAME object
    // references each time, so an Object/Array argument's correctness
    // reduces to "is this still the exact same live reference" (verifiable
    // via its field/element value, mutated to a distinguishing marker below,
    // not left at a default that could accidentally match a null/garbage
    // bug).
    // ============================================================
    // No field initializers on purpose: a non-constant-foldable static
    // initializer becomes a real cctor, and user ELFs never run cctors (see
    // docs/EN/CompilerArchitecture.md, "compiler tests: 3 layers") - so every
    // value is assigned in InitFixture instead, identically on the CLR and
    // in ctest.elf.
    private static int V0;
    private static long V1;
    private static Box V2;
    private static int[] V3;
    private static int V4;
    private static Box V5;
    private static long V6;

    private static void InitFixture()
    {
        V0 = 101;
        V1 = 0x0000000700000009L; // hi=7 lo=9, fold = 9^7 = 14
        V4 = 404;
        V6 = 0x0000000B00000017L; // hi=11 lo=23, fold = 23^11 = 28
        V2 = new Box();
        V2.V = 202;
        V3 = new int[1];
        V3[0] = 303;
        V5 = new Box();
        V5.V = 505;
    }

    // ============================================================
    // call (static methods)
    // ============================================================
    private static int RunStatic(int pass)
    {
        InitFixture();

        int e0 = 777;
        int a0 = SArg0();
        if (a0 != e0) { ReportFail("call", 0, e0, a0); pass = 0; }

        int e1 = Fold(V0) * 2;
        int a1 = SArg1(V0);
        if (a1 != e1) { ReportFail("call", 1, e1, a1); pass = 0; }

        int e2 = Fold(V0) * 2 + FoldL(V1) * 3;
        int a2 = SArg2(V0, V1);
        if (a2 != e2) { ReportFail("call", 2, e2, a2); pass = 0; }

        int e3 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5;
        int a3 = SArg3(V0, V1, V2);
        if (a3 != e3) { ReportFail("call", 3, e3, a3); pass = 0; }

        int e4 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7;
        int a4 = SArg4(V0, V1, V2, V3);
        if (a4 != e4) { ReportFail("call", 4, e4, a4); pass = 0; }

        int e5 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11;
        int a5 = SArg5(V0, V1, V2, V3, V4);
        if (a5 != e5) { ReportFail("call", 5, e5, a5); pass = 0; }

        int e6 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11 + FoldO(V5) * 13;
        int a6 = SArg6(V0, V1, V2, V3, V4, V5);
        if (a6 != e6) { ReportFail("call", 6, e6, a6); pass = 0; }

        int e7 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11 + FoldO(V5) * 13 + FoldL(V6) * 17;
        int a7 = SArg7(V0, V1, V2, V3, V4, V5, V6);
        if (a7 != e7) { ReportFail("call", 7, e7, a7); pass = 0; }

        return pass;
    }

    private static int SArg0() { return 777; }
    private static int SArg1(int p0) { return Fold(p0) * 2; }
    private static int SArg2(int p0, long p1) { return Fold(p0) * 2 + FoldL(p1) * 3; }
    private static int SArg3(int p0, long p1, Box p2) { return Fold(p0) * 2 + FoldL(p1) * 3 + FoldO(p2) * 5; }
    private static int SArg4(int p0, long p1, Box p2, int[] p3) { return Fold(p0) * 2 + FoldL(p1) * 3 + FoldO(p2) * 5 + FoldA(p3) * 7; }
    private static int SArg5(int p0, long p1, Box p2, int[] p3, int p4) { return Fold(p0) * 2 + FoldL(p1) * 3 + FoldO(p2) * 5 + FoldA(p3) * 7 + Fold(p4) * 11; }
    private static int SArg6(int p0, long p1, Box p2, int[] p3, int p4, Box p5) { return Fold(p0) * 2 + FoldL(p1) * 3 + FoldO(p2) * 5 + FoldA(p3) * 7 + Fold(p4) * 11 + FoldO(p5) * 13; }
    private static int SArg7(int p0, long p1, Box p2, int[] p3, int p4, Box p5, long p6) { return Fold(p0) * 2 + FoldL(p1) * 3 + FoldO(p2) * 5 + FoldA(p3) * 7 + Fold(p4) * 11 + FoldO(p5) * 13 + FoldL(p6) * 17; }

    // ============================================================
    // callvirt (instance methods) - same shapes/formulas as the static
    // group above, called through a real instance reference (`this` in rcx)
    // instead of a compile-time-resolved label, and through callvirt's own
    // free-null-check codegen.
    // ============================================================
    private static int RunInstance(int pass)
    {
        var c = new Callee();

        int e0 = 888;
        int a0 = c.IArg0();
        if (a0 != e0) { ReportFail("callvirt", 0, e0, a0); pass = 0; }

        int e1 = Fold(V0) * 2;
        int a1 = c.IArg1(V0);
        if (a1 != e1) { ReportFail("callvirt", 1, e1, a1); pass = 0; }

        int e2 = Fold(V0) * 2 + FoldL(V1) * 3;
        int a2 = c.IArg2(V0, V1);
        if (a2 != e2) { ReportFail("callvirt", 2, e2, a2); pass = 0; }

        int e3 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5;
        int a3 = c.IArg3(V0, V1, V2);
        if (a3 != e3) { ReportFail("callvirt", 3, e3, a3); pass = 0; }

        int e4 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7;
        int a4 = c.IArg4(V0, V1, V2, V3);
        if (a4 != e4) { ReportFail("callvirt", 4, e4, a4); pass = 0; }

        int e5 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11;
        int a5 = c.IArg5(V0, V1, V2, V3, V4);
        if (a5 != e5) { ReportFail("callvirt", 5, e5, a5); pass = 0; }

        int e6 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11 + FoldO(V5) * 13;
        int a6 = c.IArg6(V0, V1, V2, V3, V4, V5);
        if (a6 != e6) { ReportFail("callvirt", 6, e6, a6); pass = 0; }

        int e7 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11 + FoldO(V5) * 13 + FoldL(V6) * 17;
        int a7 = c.IArg7(V0, V1, V2, V3, V4, V5, V6);
        if (a7 != e7) { ReportFail("callvirt", 7, e7, a7); pass = 0; }

        return pass;
    }

    // ============================================================
    // newobj (constructors) - one class per arg count, each storing its
    // params into fields and folding them back via Get() - proves both the
    // constructor received every argument correctly AND that they were
    // stored/read back correctly. ctorParamCount 4..7 are exactly the
    // stack-passed region for EmitNewObj specifically (boundary is 3, not
    // 4, since `this` takes register slot 0) - Ctor7 (7 explicit params,
    // 8 total with `this`) is the maximum this ABI supports at all.
    // ============================================================
    private static int RunCtor(int pass)
    {
        // Each newobj is kept on its own line, assigned to a local, before
        // .Get() is called on it - chaining `new CtorN(...).Get()` directly
        // lets the C# compiler prove the receiver can't be null and emit a
        // plain `call` instead of `callvirt` (confirmed empirically: this
        // compiler's `call` path only supports static targets, and rejects
        // a direct instance-method call with "use callvirt instead"). Going
        // through a local forces the ordinary callvirt path, exactly like
        // RunInstance's `c.IArgN(...)` calls above.
        var o0 = new Ctor0();
        int e0 = 999;
        int a0 = o0.Get();
        if (a0 != e0) { ReportFail("newobj", 0, e0, a0); pass = 0; }

        var o1 = new Ctor1(V0);
        int e1 = Fold(V0) * 2;
        int a1 = o1.Get();
        if (a1 != e1) { ReportFail("newobj", 1, e1, a1); pass = 0; }

        var o2 = new Ctor2(V0, V1);
        int e2 = Fold(V0) * 2 + FoldL(V1) * 3;
        int a2 = o2.Get();
        if (a2 != e2) { ReportFail("newobj", 2, e2, a2); pass = 0; }

        var o3 = new Ctor3(V0, V1, V2);
        int e3 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5;
        int a3 = o3.Get();
        if (a3 != e3) { ReportFail("newobj", 3, e3, a3); pass = 0; }

        var o4 = new Ctor4(V0, V1, V2, V3);
        int e4 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7;
        int a4 = o4.Get();
        if (a4 != e4) { ReportFail("newobj", 4, e4, a4); pass = 0; }

        var o5 = new Ctor5(V0, V1, V2, V3, V4);
        int e5 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11;
        int a5 = o5.Get();
        if (a5 != e5) { ReportFail("newobj", 5, e5, a5); pass = 0; }

        var o6 = new Ctor6(V0, V1, V2, V3, V4, V5);
        int e6 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11 + FoldO(V5) * 13;
        int a6 = o6.Get();
        if (a6 != e6) { ReportFail("newobj", 6, e6, a6); pass = 0; }

        var o7 = new Ctor7(V0, V1, V2, V3, V4, V5, V6);
        int e7 = Fold(V0) * 2 + FoldL(V1) * 3 + FoldO(V2) * 5 + FoldA(V3) * 7 + Fold(V4) * 11 + FoldO(V5) * 13 + FoldL(V6) * 17;
        int a7 = o7.Get();
        if (a7 != e7) { ReportFail("newobj", 7, e7, a7); pass = 0; }

        return pass;
    }

    private static void ReportFail(string tag, int argCount, int expected, int actual)
    {
        CT.FailValues("AbiRegressionTest", tag, argCount, expected, actual);
    }
}

// Object-typed test value - a plain reference class with one field, used
// wherever the fixed type sequence calls for "Object".
public sealed class Box
{
    public int V;
}

// callvirt targets - same 8 shapes as the static group, as instance methods.
public sealed class Callee
{
    public int IArg0() { return 888; }
    public int IArg1(int p0) { return p0 * 2; }
    public int IArg2(int p0, long p1)
    {
        int lo = (int)p1;
        int hi = (int)(p1 >> 32);
        return p0 * 2 + (lo ^ hi) * 3;
    }
    public int IArg3(int p0, long p1, Box p2)
    {
        int lo = (int)p1;
        int hi = (int)(p1 >> 32);
        return p0 * 2 + (lo ^ hi) * 3 + p2.V * 5;
    }
    public int IArg4(int p0, long p1, Box p2, int[] p3)
    {
        int lo = (int)p1;
        int hi = (int)(p1 >> 32);
        return p0 * 2 + (lo ^ hi) * 3 + p2.V * 5 + p3[0] * 7;
    }
    public int IArg5(int p0, long p1, Box p2, int[] p3, int p4)
    {
        int lo = (int)p1;
        int hi = (int)(p1 >> 32);
        return p0 * 2 + (lo ^ hi) * 3 + p2.V * 5 + p3[0] * 7 + p4 * 11;
    }
    public int IArg6(int p0, long p1, Box p2, int[] p3, int p4, Box p5)
    {
        int lo = (int)p1;
        int hi = (int)(p1 >> 32);
        return p0 * 2 + (lo ^ hi) * 3 + p2.V * 5 + p3[0] * 7 + p4 * 11 + p5.V * 13;
    }
    public int IArg7(int p0, long p1, Box p2, int[] p3, int p4, Box p5, long p6)
    {
        int lo1 = (int)p1;
        int hi1 = (int)(p1 >> 32);
        int lo6 = (int)p6;
        int hi6 = (int)(p6 >> 32);
        return p0 * 2 + (lo1 ^ hi1) * 3 + p2.V * 5 + p3[0] * 7 + p4 * 11 + p5.V * 13 + (lo6 ^ hi6) * 17;
    }
}

// newobj targets - one class per explicit-param count (0..7), each storing
// its constructor arguments into fields and folding them back via Get().
public sealed class Ctor0
{
    public int Get() { return 999; }
}

public sealed class Ctor1
{
    private int _p0;
    public Ctor1(int p0) { _p0 = p0; }
    public int Get() { return _p0 * 2; }
}

public sealed class Ctor2
{
    private int _p0;
    private long _p1;
    public Ctor2(int p0, long p1) { _p0 = p0; _p1 = p1; }
    public int Get()
    {
        int lo = (int)_p1;
        int hi = (int)(_p1 >> 32);
        return _p0 * 2 + (lo ^ hi) * 3;
    }
}

public sealed class Ctor3
{
    private int _p0;
    private long _p1;
    private Box _p2;
    public Ctor3(int p0, long p1, Box p2) { _p0 = p0; _p1 = p1; _p2 = p2; }
    public int Get()
    {
        int lo = (int)_p1;
        int hi = (int)(_p1 >> 32);
        return _p0 * 2 + (lo ^ hi) * 3 + _p2.V * 5;
    }
}

public sealed class Ctor4
{
    private int _p0;
    private long _p1;
    private Box _p2;
    private int[] _p3;
    public Ctor4(int p0, long p1, Box p2, int[] p3) { _p0 = p0; _p1 = p1; _p2 = p2; _p3 = p3; }
    public int Get()
    {
        int lo = (int)_p1;
        int hi = (int)(_p1 >> 32);
        return _p0 * 2 + (lo ^ hi) * 3 + _p2.V * 5 + _p3[0] * 7;
    }
}

public sealed class Ctor5
{
    private int _p0;
    private long _p1;
    private Box _p2;
    private int[] _p3;
    private int _p4;
    public Ctor5(int p0, long p1, Box p2, int[] p3, int p4) { _p0 = p0; _p1 = p1; _p2 = p2; _p3 = p3; _p4 = p4; }
    public int Get()
    {
        int lo = (int)_p1;
        int hi = (int)(_p1 >> 32);
        return _p0 * 2 + (lo ^ hi) * 3 + _p2.V * 5 + _p3[0] * 7 + _p4 * 11;
    }
}

public sealed class Ctor6
{
    private int _p0;
    private long _p1;
    private Box _p2;
    private int[] _p3;
    private int _p4;
    private Box _p5;
    public Ctor6(int p0, long p1, Box p2, int[] p3, int p4, Box p5) { _p0 = p0; _p1 = p1; _p2 = p2; _p3 = p3; _p4 = p4; _p5 = p5; }
    public int Get()
    {
        int lo = (int)_p1;
        int hi = (int)(_p1 >> 32);
        return _p0 * 2 + (lo ^ hi) * 3 + _p2.V * 5 + _p3[0] * 7 + _p4 * 11 + _p5.V * 13;
    }
}

public sealed class Ctor7
{
    private int _p0;
    private long _p1;
    private Box _p2;
    private int[] _p3;
    private int _p4;
    private Box _p5;
    private long _p6;
    public Ctor7(int p0, long p1, Box p2, int[] p3, int p4, Box p5, long p6) { _p0 = p0; _p1 = p1; _p2 = p2; _p3 = p3; _p4 = p4; _p5 = p5; _p6 = p6; }
    public int Get()
    {
        int lo1 = (int)_p1;
        int hi1 = (int)(_p1 >> 32);
        int lo6 = (int)_p6;
        int hi6 = (int)(_p6 >> 32);
        return _p0 * 2 + (lo1 ^ hi1) * 3 + _p2.V * 5 + _p3[0] * 7 + _p4 * 11 + _p5.V * 13 + (lo6 ^ hi6) * 17;
    }
}
