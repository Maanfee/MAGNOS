namespace M12.CompilerTests;

// Regression test for the sbyte/short/byte/ushort narrowing-cast codegen.
// Exercises four cases: a value whose
// narrowed bit pattern is negative for a SIGNED narrow type (sbyte/short,
// where ConvI1/ConvI2 must sign-extend via movsx) and a value whose
// narrowed bit pattern is all-ones for an UNSIGNED narrow type (byte/ushort,
// where ConvU1/ConvU2 must zero-extend via a plain mask) - the two cases
// that would silently differ if either codegen used the other's extension.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same source
// runs on the host CLR - the oracle, compiler/CompilerTests.Host - and, compiled
// by M12AOT, as ring-3 code inside M12 (BIN/CTEST.ELF, `test compiler`).
// Run() returns 1 if every check passed; each failure is reported via CT.
public static class NarrowCastTest
{
    public static int Run()
    {
        int pass = 1;

        pass = CheckSbyte(0, 200, -56, pass);    // (sbyte)200   == -56
        pass = CheckShort(1, 65535, -1, pass);   // (short)65535 == -1
        pass = CheckByte(2, -1, 255, pass);      // (byte)-1     == 255
        pass = CheckUshort(3, -1, 65535, pass);  // (ushort)-1   == 65535
        // long -> int must really drop the upper half (ConvI4 used to emit
        // nothing, and ConvU8 - (ulong)(uint) - is a no-op that relies on a
        // clean upper half - found by `test cstress`)
        pass = CheckIntOfLongU(4, 0x5a5a5a5a00000022L, 0x22L, pass);             // (long)(uint)(int)x
        pass = CheckIntOfLongU(5, 0x12345678FFFFFFFFL, 0xFFFFFFFFL, pass);       // upper bits gone, not sign
        pass = CheckIntOfLongS(6, 0x00000001FFFFFFFFL, -1L, pass);               // (long)(int)x sign-extends
        pass = CheckIntOfLongEq(7, 0x7700000000000005L, 5, pass);                // an int compare sees 5

        return pass;
    }

    private static int CheckSbyte(int idx, int input, int expected, int pass)
    {
        sbyte v = (sbyte)input;
        int actual = v;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckShort(int idx, int input, int expected, int pass)
    {
        short v = (short)input;
        int actual = v;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckByte(int idx, int input, int expected, int pass)
    {
        byte v = (byte)input;
        int actual = v;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckUshort(int idx, int input, int expected, int pass)
    {
        ushort v = (ushort)input;
        int actual = v;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckIntOfLongU(int idx, long input, long expected, int pass)
    {
        int i = (int)input;
        long u = (long)(uint)i;
        if (u != expected) { ReportFail(idx); return 0; }
        ulong v = (ulong)(uint)(int)input;
        if ((long)v != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckIntOfLongS(int idx, long input, long expected, int pass)
    {
        long s = (int)input;
        if (s != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckIntOfLongEq(int idx, long input, int expected, int pass)
    {
        int i = (int)input;
        long back = i;
        if (i != expected || back != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static void ReportFail(int idx)
    {
        CT.Fail("NarrowCastTest", idx);
    }
}
