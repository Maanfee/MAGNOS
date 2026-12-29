namespace M12.CompilerTests;

// Native int and pointers are 64-bit values. M12AOT used to keep
// them 8 bytes wide in memory but do 32-bit arithmetic on them: conv.u of a
// long kept its low 32 bits, so `(byte*)someLong` lost the address (the
// kernel's panic screen and the EFI loader had to work around it), and
// pointer compares, nint sums and `p + n` were cut to 32 bits too.
//
// Every address here lies above 4 GB, so a 32-bit result differs; none is
// dereferenced. The inputs come in as parameters, so Roslyn folds nothing.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same
// source runs on the host CLR - the oracle - and, compiled by M12AOT, inside
// Magnos (BIN/CTEST.ELF, `test compiler`). Run() returns 1 if every check
// passed; each failure is reported via CT.
public static unsafe class NativeIntTest
{
    private static byte* s_ptr;
    private static nint s_nint;

    private struct Holder
    {
        public int Before;
        public byte* Ptr;
        public nint Word;
    }

    public static int Run()
    {
        return Checks(0x0000001234567890L, -3, -7, 0xFFFFFFF0u, 0x40000000);
    }

    private static int Checks(long a, int minus3, int minus7, uint high32, int quarter)
    {
        int pass = 1;
        byte* p = (byte*)a;                                       // conv.u of a long
        if ((long)p != a) pass = Fail(0);
        if ((long)(p + 5) != a + 5) pass = Fail(1);               // + an int32 constant
        if ((long)(p + minus3) != a - 3) pass = Fail(2);          // + a negative int: sign-extended
        int* q = (int*)a;
        if ((long)(q + 2) != a + 8 || (long)(q - 1) != a - 4) pass = Fail(3);
        if ((p + 100) - p != 100) pass = Fail(4);                 // pointer difference
        byte* lo = (byte*)0xFFFFFFFFL;
        byte* hi = lo + 1;                                        // 0x1_0000_0000: low half 0
        if (!(hi > lo) || hi == lo || hi == (byte*)null) pass = Fail(5);
        if ((byte*)(a + 0x100000000L) == p) pass = Fail(6);       // only the upper halves differ

        nint n = (nint)a;
        if (n + 1 != (nint)(a + 1) || (n >> 4) != (nint)(a >> 4) || n * 2 != (nint)(a * 2) || n / 3 != (nint)(a / 3))
            pass = Fail(7);
        nint neg = minus7;                                        // conv.i: sign-extends
        if ((long)neg != -7L) pass = Fail(8);
        nuint u = high32;                                         // conv.u: zero-extends
        if ((ulong)u != 0xFFFFFFF0UL || (ulong)(u + 0x20) != 0x100000010UL) pass = Fail(9);
        long back = n;                                            // conv.i8 of a native int: no truncation
        if (back != a) pass = Fail(10);

        if (hi == null) pass = Fail(11);                          // a null test sees all 64 bits
        bool nonNull = hi != null;
        if (!nonNull) pass = Fail(11);

        s_ptr = p;                                                // static fields
        s_nint = n;
        if ((long)s_ptr != a || (long)s_nint != a) pass = Fail(12);
        Holder h;                                                 // struct fields
        h.Before = 1;
        h.Ptr = p;
        h.Word = n - 1;
        if ((long)h.Ptr != a || (long)h.Word != a - 1 || h.Before != 1) pass = Fail(13);

        nint acc = 0;
        for (int i = 0; i < 5; i++)
            acc += quarter;                                       // grows past 4 GB
        if ((long)acc != 0x140000000L) pass = Fail(14);
        if ((long)(p + 0x100000000L) != a + 0x100000000L) pass = Fail(15);   // + a long offset

        if (Echo(p) != p || (long)Echo(p) != a) pass = Fail(16);  // through a parameter and a return
        return pass;
    }

    private static byte* Echo(byte* p)
    {
        return p;
    }

    private static int Fail(int idx)
    {
        CT.Fail("NativeIntTest", idx);
        return 0;
    }
}
