namespace M12.CompilerTests;

// Exception-handling matrix: every try/catch/finally shape C# allows that
// M12 supports, with the ORDER of every block that runs recorded in `log`
// (one digit per event) and the value each case returns. The host CLR is
// the oracle; M12 must produce the same digits and values at -O1
// (CTEST.ELF) and -O0 (CTEST0.ELF, `test opt` compares both outputs).
//
//   try              1  no throw: handlers never run
//   catch            2  throw in try is caught; code after the throw skipped
//   finally          3  normal path   4  exceptional path (to an outer catch)
//                    5  try/catch/finally: catch runs before finally
//   nested try       6  inner catch handles, outer never sees it
//                    7  inner try/finally only: inner finally, then outer catch
//   nested finally   8  three finallys, normal path: innermost first
//                    9  three finallys unwound by one throw, caller catches
//                   10  try/catch and try/finally inside a finally block
//   throw           11  across 3 frames, each with its own finally
//                   12  throw after (outside) the try region -> caller's catch
//   throw in catch  13  new exception from catch -> outer catch
//                   14  ...in try/catch/finally: the finally still runs first
//                   15  `throw;` rethrows the SAME object
//                   16  `throw;` after a nested throw/catch inside the catch:
//                       still the handler's own object, not the newer one
//                   17  `throw e;`
//   throw in finally 18 on the normal path
//                   19 while another exception is unwinding: replaces it
//   return in try   20  value fixed before the finally runs
//                   21  through two finallys (innermost first)
//                   22  return in catch, finally still runs
//                   23  break / continue out of try/finally in a loop
//   loop            24  throw/catch through a finally 300 times (rsp leak check)
//
// Not here because C# itself forbids it: `return` (or break/continue/goto)
// out of a finally block - CS0157 "Control cannot leave the body of a
// finally clause". Not supported by M12 (rejected at compile time, so not
// testable here): catch filters (`when`), several catch clauses on one try
// (M12 has no type info: every catch catches everything).
public static class EhMatrixTest
{
    private static long log;

    private static void L(int d)
    {
        log = log * 10 + d;
    }

    private static void Throw(int code)
    {
        throw new EhErr(code);
    }

    // ---- try / catch / finally ----

    private static int Case1(int x)
    {
        int r = 0;
        try
        {
            r = x + 1;
            L(1);
        }
        catch (EhErr)
        {
            r = -1;
            L(9);
        }
        try
        {
            r = r * 2;
            L(2);
        }
        finally
        {
            L(3);
        }
        return r;
    }

    private static int Case2(int code)
    {
        int r = 1;
        try
        {
            L(1);
            Throw(code);
            r = 99;
            L(9);
        }
        catch (EhErr e)
        {
            r = r + e.Code;
            L(2);
        }
        L(3);
        return r;
    }

    private static int Case3(int x)
    {
        int r = x;
        try
        {
            r = r + 1;
            L(1);
        }
        finally
        {
            r = r * 10;
            L(2);
        }
        L(3);
        return r;
    }

    private static int Case4(int code)
    {
        int r = 0;
        try
        {
            try
            {
                L(1);
                Throw(code);
                L(9);
            }
            finally
            {
                r = r + 100;
                L(2);
            }
            L(9);
        }
        catch (EhErr e)
        {
            r = r + e.Code;
            L(3);
        }
        return r;
    }

    private static int Case5(int code)
    {
        int r = 0;
        try
        {
            L(1);
            if (code != 0)
                Throw(code);
            r = 5;
        }
        catch (EhErr e)
        {
            r = e.Code;
            L(2);
        }
        finally
        {
            r = r * 3;
            L(3);
        }
        return r;
    }

    // ---- nested try ----

    private static int Case6(int code)
    {
        int r = 0;
        try
        {
            try
            {
                L(1);
                Throw(code);
            }
            catch (EhErr e)
            {
                r = e.Code;
                L(2);
            }
            r = r + 1;
            L(3);
        }
        catch (EhErr)
        {
            r = -1;
            L(9);
        }
        return r;
    }

    private static int Case7(int code)
    {
        int r = 0;
        try
        {
            try
            {
                L(1);
                Throw(code);
            }
            finally
            {
                L(2);
            }
        }
        catch (EhErr e)
        {
            r = e.Code;
            L(3);
        }
        return r;
    }

    // ---- nested finally ----

    private static int Case8(int x)
    {
        int r = x;
        try
        {
            try
            {
                try
                {
                    r = r + 1;
                    L(1);
                }
                finally
                {
                    r = r * 2;
                    L(2);
                }
            }
            finally
            {
                r = r + 3;
                L(3);
            }
        }
        finally
        {
            r = r * 5;
            L(4);
        }
        return r;
    }

    private static void ThreeFinallys(int code)
    {
        try
        {
            try
            {
                try
                {
                    L(1);
                    Throw(code);
                }
                finally
                {
                    L(2);
                }
            }
            finally
            {
                L(3);
            }
        }
        finally
        {
            L(4);
        }
    }

    private static int Case9(int code)
    {
        int r = 0;
        try
        {
            ThreeFinallys(code);
            L(9);
        }
        catch (EhErr e)
        {
            r = e.Code;
            L(5);
        }
        return r;
    }

    private static int Case10(int code)
    {
        int r = 0;
        try
        {
            r = 1;
            L(1);
        }
        finally
        {
            try
            {
                L(2);
                Throw(code);
            }
            catch (EhErr e)
            {
                r = r + e.Code;
                L(3);
            }
            try
            {
                r = r * 2;
                L(4);
            }
            finally
            {
                L(5);
            }
        }
        return r;
    }

    // ---- throw ----

    private static int Frame3(int code)
    {
        try
        {
            L(1);
            Throw(code);
            return 0;
        }
        finally
        {
            L(2);
        }
    }

    private static int Frame2(int code)
    {
        try
        {
            return Frame3(code) + 1;
        }
        finally
        {
            L(3);
        }
    }

    private static int Frame1(int code)
    {
        try
        {
            return Frame2(code) + 1;
        }
        finally
        {
            L(4);
        }
    }

    private static int Case11(int code)
    {
        int r = 0;
        try
        {
            r = Frame1(code);
            L(9);
        }
        catch (EhErr e)
        {
            r = e.Code;
            L(5);
        }
        return r;
    }

    private static int ThrowAfterTry(int code)
    {
        int r = 0;
        try
        {
            r = 1;
            L(1);
        }
        catch (EhErr)
        {
            L(9);
        }
        L(2);
        Throw(code + r);
        return r;
    }

    private static int Case12(int code)
    {
        try
        {
            return ThrowAfterTry(code);
        }
        catch (EhErr e)
        {
            L(3);
            return e.Code;
        }
    }

    // ---- throw in catch ----

    private static int Case13(int code)
    {
        int r = 0;
        try
        {
            try
            {
                L(1);
                Throw(code);
            }
            catch (EhErr e)
            {
                L(2);
                Throw(e.Code + 1000);
            }
        }
        catch (EhErr e2)
        {
            r = e2.Code;
            L(3);
        }
        return r;
    }

    private static int Case14(int code)
    {
        int r = 0;
        try
        {
            try
            {
                L(1);
                Throw(code);
            }
            catch (EhErr e)
            {
                L(2);
                Throw(e.Code + 2000);
            }
            finally
            {
                L(3);
            }
        }
        catch (EhErr e2)
        {
            r = e2.Code;
            L(4);
        }
        return r;
    }

    private static EhErr caught;

    private static int Case15(int code)
    {
        EhErr original = new EhErr(code);
        int r = 0;
        try
        {
            try
            {
                L(1);
                throw original;
            }
            catch (EhErr)
            {
                L(2);
                throw;
            }
        }
        catch (EhErr e)
        {
            caught = e;
            r = e.Code;
            L(3);
        }
        if (caught != original)
            r = -1;
        return r;
    }

    private static int Case16(int code)
    {
        int r = 0;
        try
        {
            try
            {
                L(1);
                Throw(code);
            }
            catch (EhErr)
            {
                try
                {
                    L(2);
                    Throw(code + 500);
                }
                catch (EhErr inner)
                {
                    r = inner.Code;
                    L(3);
                }
                throw;
            }
        }
        catch (EhErr e)
        {
            r = r * 10000 + e.Code;     // inner code, then the ORIGINAL code
            L(4);
        }
        return r;
    }

    private static int Case17(int code)
    {
        int r = 0;
        try
        {
            try
            {
                L(1);
                Throw(code);
            }
            catch (EhErr e)
            {
                L(2);
                e.Code = e.Code + 7;
#pragma warning disable CA2200 // deliberate: case 17 tests `throw e;`
                throw e;
#pragma warning restore CA2200
            }
        }
        catch (EhErr e)
        {
            r = e.Code;
            L(3);
        }
        return r;
    }

    // ---- throw in finally ----

    private static int Case18(int code)
    {
        int r = 0;
        try
        {
            try
            {
                r = 1;
                L(1);
            }
            finally
            {
                L(2);
                Throw(code);
            }
            L(9);
        }
        catch (EhErr e)
        {
            r = r + e.Code;
            L(3);
        }
        return r;
    }

    private static int Case19(int code)
    {
        int r = 0;
        try
        {
            try
            {
                try
                {
                    L(1);
                    Throw(code);           // A: replaced below, never caught
                }
                finally
                {
                    L(2);
                    Throw(code + 3000);    // C replaces A
                }
            }
            finally
            {
                L(3);                      // still runs while C unwinds
            }
        }
        catch (EhErr e)
        {
            r = e.Code;
            L(4);
        }
        return r;
    }

    // ---- return in try / catch ----

    private static int Case20(int x)
    {
        int r = x;
        try
        {
            L(1);
            return r;                      // the value is fixed here
        }
        finally
        {
            r = r + 1000;                  // does not change the return value
            L(2);
        }
    }

    private static int Case21(int x)
    {
        try
        {
            try
            {
                L(1);
                if (x > 0)
                    return x * 3;
                L(9);
            }
            finally
            {
                L(2);
            }
            return -1;
        }
        finally
        {
            L(3);
        }
    }

    private static int Case22(int code)
    {
        try
        {
            L(1);
            Throw(code);
            return 0;
        }
        catch (EhErr e)
        {
            L(2);
            return e.Code + 1;
        }
        finally
        {
            L(3);
        }
    }

    private static int Case23(int n)
    {
        int sum = 0;
        int i = 0;
        while (i < n)
        {
            i = i + 1;
            try
            {
                if (i == 2)
                    continue;              // leave through the finally
                if (i == 4)
                    break;                 // leave through the finally
                sum = sum + 10;
            }
            finally
            {
                sum = sum + 1;
            }
        }
        return sum * 100 + i;
    }

    // 300 throws, each through a finally in a callee and caught in the loop:
    // a stack (rsp) or EH-frame leak per iteration would show as a crash or
    // a wrong sum (a thread's TCB holds 1024 frames).
    private static int Case24(int n)
    {
        int sum = 0;
        int i = 0;
        while (i < n)
        {
            try
            {
                sum = sum + Frame3(i);
            }
            catch (EhErr e)
            {
                sum = sum + e.Code;
            }
            i = i + 1;
        }
        return sum;
    }

    private static int Check(int pass, int id, long expected, long actual)
    {
        if (expected != actual)
        {
            CT.FailValues("EhMatrixTest", "case", id, (int)expected, (int)actual);
            return 0;
        }
        return pass;
    }

    // value check, then the block order recorded in `log`
    private static int Run1(int pass, int id, int expected, int actual, long order)
    {
        pass = Check(pass, id, expected, actual);
        pass = Check(pass, id * 100 + 99, order, log);
        log = 0;
        return pass;
    }

    public static int Run()
    {
        int pass = 1;
        int round = 0;
        // 20 rounds: each throws ~20 EhErr objects and ctest.elf has no GC.
        while (round < 20 && pass != 0)
        {
            int c = 40 + round;
            log = 0;
            pass = Run1(pass, 1, (c + 1) * 2, Case1(c), 123);
            pass = Run1(pass, 2, 1 + c, Case2(c), 123);
            pass = Run1(pass, 3, (c + 1) * 10, Case3(c), 123);
            pass = Run1(pass, 4, 100 + c, Case4(c), 123);
            pass = Run1(pass, 51, c * 3, Case5(c), 123);
            pass = Run1(pass, 52, 15, Case5(0), 13);
            pass = Run1(pass, 6, c + 1, Case6(c), 123);
            pass = Run1(pass, 7, c, Case7(c), 123);
            pass = Run1(pass, 8, ((c + 1) * 2 + 3) * 5, Case8(c), 1234);
            pass = Run1(pass, 9, c, Case9(c), 12345);
            pass = Run1(pass, 10, (1 + c) * 2, Case10(c), 12345);
            pass = Run1(pass, 11, c, Case11(c), 12345);
            pass = Run1(pass, 12, c + 1, Case12(c), 123);
            pass = Run1(pass, 13, c + 1000, Case13(c), 123);
            pass = Run1(pass, 14, c + 2000, Case14(c), 1234);
            pass = Run1(pass, 15, c, Case15(c), 123);
            pass = Run1(pass, 16, (c + 500) * 10000 + c, Case16(c), 1234);
            pass = Run1(pass, 17, c + 7, Case17(c), 123);
            pass = Run1(pass, 18, 1 + c, Case18(c), 123);
            pass = Run1(pass, 19, c + 3000, Case19(c), 1234);
            pass = Run1(pass, 20, c, Case20(c), 12);
            pass = Run1(pass, 211, c * 3, Case21(c), 123);
            pass = Run1(pass, 212, -1, Case21(-c), 1923);
            pass = Run1(pass, 22, c + 1, Case22(c), 123);
            pass = Run1(pass, 23, 2404, Case23(10), 0);   // (10 + 1 + 1 + 10 + 1 + 1) * 100 + i=4
            round = round + 1;
        }
        if (pass != 0)
        {
            log = 0;
            pass = Check(pass, 24, 44850, Case24(300));     // 0 + 1 + ... + 299 (Frame3 throws i)
        }
        return pass;
    }
}
