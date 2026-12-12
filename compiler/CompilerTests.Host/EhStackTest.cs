namespace M12.CompilerTests;

// throw / leave / finally / catch - the stack-balance cases the rest of the
// code base never exercises (no try/catch in the kernel or user programs).
// X64CodeGenerator's StackBalance pass checks the generated code for each
// of these at compile time (catch entry, leave with an empty stack,
// endfinally = ret of the finally call, throw pops the exception object);
// this suite RUNS them:
//   1  throw from 3 frames down while the caller is half-way through building
//      a 6-argument call (5 args already on the machine stack) - the unwinder
//      must drop them
//   2  finally on the normal path (leave out of try -> call finally)
//   3  finally on the exceptional path, inside a try/catch (unwinder calls
//      the finally, then reaches the catch)
//   4  return from inside try (leave to the ret block) through a finally
//   5  try/catch inside a loop, throwing on every other iteration
//   6  try/finally nested inside a finally (two return addresses deep)
// Expected values follow C# semantics; the host CLR is the oracle. Cases 1-6
// run 100 times (they allocate; ctest.elf has no GC), and an allocation-free
// case 8 runs try/finally + try/catch 20000 times: an rsp leak of one slot per
// iteration would overflow the 64KB user stack in M12.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same source
// runs on the host CLR - the oracle, compiler/CompilerTests.Host - and, compiled
// by M12AOT, as ring-3 code inside M12 (BIN/CTEST.ELF, `test compiler`).
// Run() returns 1 if every check passed; each failure is reported via CT.

public sealed class EhErr : System.Exception
{
    public int Code;

    public EhErr(int code)
    {
        Code = code;
    }
}

public static class EhStackTest
{
    private static int trace;     // order of finally blocks: trace * 10 + case

    private static int Thrower(int depth, int code)
    {
        if (depth > 0)
            return Thrower(depth - 1, code) + 1;     // a pending "+ 1" per frame
        throw new EhErr(code);
    }

    private static int Add6(int a, int b, int c, int d, int e, int f)
    {
        return a + b + c + d + e + f;
    }

    private static int Case1(int code)
    {
        int r = 0;
        try
        {
            r = 100 + Add6(1, 2, 3, 4, 5, Thrower(3, code));
        }
        catch (EhErr e)
        {
            r = e.Code;
        }
        return r;
    }

    private static int Case2(int x)
    {
        int r = x;
        try
        {
            r = r + 1;
        }
        finally
        {
            r = r * 10;
            trace = trace * 10 + 2;
        }
        return r;
    }

    private static int Case3(int code)
    {
        int r = 0;
        try
        {
            try
            {
                r = 1;
                Thrower(2, code);
                r = 99;
            }
            finally
            {
                r = r + 10;
                trace = trace * 10 + 3;
            }
        }
        catch (EhErr e)
        {
            r = r + e.Code;
        }
        return r;
    }

    private static int Case4(int x)
    {
        try
        {
            if (x > 0)
                return x * 2;
            return -1;
        }
        finally
        {
            trace = trace * 10 + 4;
        }
    }

    private static int Case5(int n)
    {
        int sum = 0;
        int i = 0;
        while (i < n)
        {
            try
            {
                if ((i & 1) == 0)
                    Thrower(1, i);
                sum = sum + 1000;
            }
            catch (EhErr e)
            {
                sum = sum + e.Code;
            }
            i = i + 1;
        }
        return sum;
    }

    private static int Case6(int x)
    {
        int r = x;
        try
        {
            r = r + 1;
        }
        finally
        {
            try
            {
                r = r * 3;
            }
            finally
            {
                r = r + 7;
                trace = trace * 10 + 6;
            }
        }
        return r;
    }

    // 8: no allocation, so it can run long: try/finally and a try/catch that
    // does not throw, 20000 times - every leave, finally call and
    // endfinally on the normal path. A leak of one 8-byte slot per
    // iteration would need 160KB of the 64KB user stack.
    private static int Case8(int n)
    {
        int sum = 0;
        int i = 0;
        while (i < n)
        {
            try
            {
                sum = sum + 1;
            }
            finally
            {
                sum = sum + 2;
            }
            try
            {
                if (i < 0)
                    sum = sum - 100;
            }
            catch (EhErr e)
            {
                sum = sum + e.Code;
            }
            i = i + 1;
        }
        return sum;
    }

    private static int Check(int pass, int id, int expected, int actual)
    {
        if (expected != actual)
        {
            CT.FailValues("EhStackTest", "case", id, expected, actual);
            return 0;
        }
        return pass;
    }

    public static int Run()
    {
        int pass = 1;
        int round = 0;
        // 100 rounds, not more: each allocates 7 EhErr objects, and
        // ctest.elf runs no garbage collector (a small fixed user heap).
        // The long, allocation-free stack-leak run is Case8.
        while (round < 100 && pass != 0)
        {
            trace = 0;
            pass = Check(pass, 1, 42 + round, Case1(42 + round));
            pass = Check(pass, 2, 60, Case2(5));           // (5 + 1) * 10
            pass = Check(pass, 3, 18 + round, Case3(7 + round));   // 1 + 10 + code
            pass = Check(pass, 41, 10, Case4(5));
            pass = Check(pass, 42, -1, Case4(-1));
            pass = Check(pass, 5, 5020, Case5(10));        // 0+2+4+6+8 + 5 * 1000
            pass = Check(pass, 6, 22, Case6(4));           // (4 + 1) * 3 + 7
            pass = Check(pass, 7, 23446, trace);           // finally order: 2, 3, 4, 4, 6
            round = round + 1;
        }
        if (pass != 0)
            pass = Check(pass, 8, 60000, Case8(20000));    // 20000 * (1 + 2)
        return pass;
    }
}
