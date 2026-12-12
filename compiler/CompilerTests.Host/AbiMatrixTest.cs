namespace M12.CompilerTests;

// GENERATED - ABI matrix. Every call kind x every argument count x every
// argument type:
//   kinds:  static, instance (non-virtual method on an object), virtual
//           (override called through a base-class reference = vtable
//           dispatch), constructor (newobj), recursive (calls itself 3
//           levels deep, rotating its arguments one position per level)
//   counts: 0..8 explicit arguments - with `this`, 9 for instance/virtual/
//           constructor: 4 in registers (rcx rdx r8 r9; rcx = this for
//           instance calls), the rest on the stack
//   types:  int, long, uint, ulong, object, array, struct (16 bytes - copied
//           and passed by reference), plus a `mixed` signature per count
//           whose position k has type (k + n) % 7, so every type sits on
//           both sides of the register/stack boundary
// Every argument has a distinct per-position value with high bits set (sign
// bit, upper 32 bits), folded by the callee into sum(F(a_k) * (2k + 3)) - a
// wrong slot, a swapped pair, a truncated register or a lost upper half all
// change it. The caller computes the same fold inline (no call involved)
// AFTER the call: the callee zeroes its struct parameters after folding, so
// a struct passed by reference instead of by value shows up as a mismatch.
// Every call sits inside an expression (1000 + call) so stack balance is
// checked too. Check id = n * 10 + type (0 int 1 long 2 uint 3 ulong
// 4 object 5 array 6 struct 7 mixed).
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same source
// runs on the host CLR - the oracle, compiler/CompilerTests.Host - and, compiled
// by M12AOT, as ring-3 code inside M12 (BIN/CTEST.ELF, `test compiler`).
// Run() returns 1 if every check passed; each failure is reported via CT.
// Regenerate (from the repo root): dotnet run --project compiler/tools/AbiMatrixGen -- compiler/CompilerTests.Host/AbiMatrixTest.cs
// do not hand-edit.

public struct AmPair
{
    public long A;
    public long B;
}

public sealed class AmBox
{
    public int V;
}

public sealed class AmInst
{
    public int Seed;
    public int M_0()
    {
        int r = Seed + 0;
        return r;
    }
    public int M_int_1(int a0)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3;
        return r;
    }
    public int M_long_1(long a0)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3;
        return r;
    }
    public int M_uint_1(uint a0)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3;
        return r;
    }
    public int M_ulong_1(ulong a0)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3;
        return r;
    }
    public int M_object_1(AmBox a0)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3;
        return r;
    }
    public int M_array_1(int[] a0)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3;
        return r;
    }
    public int M_struct_1(AmPair a0)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3;
        a0.A = 0; a0.B = 0;
        return r;
    }
    public int M_mixed_1(long a0)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3;
        return r;
    }
    public int M_int_2(int a0, int a1)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
        return r;
    }
    public int M_long_2(long a0, long a1)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
        return r;
    }
    public int M_uint_2(uint a0, uint a1)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
        return r;
    }
    public int M_ulong_2(ulong a0, ulong a1)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
        return r;
    }
    public int M_object_2(AmBox a0, AmBox a1)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
        return r;
    }
    public int M_array_2(int[] a0, int[] a1)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
        return r;
    }
    public int M_struct_2(AmPair a0, AmPair a1)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        return r;
    }
    public int M_mixed_2(uint a0, ulong a1)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
        return r;
    }
    public int M_int_3(int a0, int a1, int a2)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
        return r;
    }
    public int M_long_3(long a0, long a1, long a2)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
        return r;
    }
    public int M_uint_3(uint a0, uint a1, uint a2)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
        return r;
    }
    public int M_ulong_3(ulong a0, ulong a1, ulong a2)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
        return r;
    }
    public int M_object_3(AmBox a0, AmBox a1, AmBox a2)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
        return r;
    }
    public int M_array_3(int[] a0, int[] a1, int[] a2)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
        return r;
    }
    public int M_struct_3(AmPair a0, AmPair a1, AmPair a2)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        return r;
    }
    public int M_mixed_3(ulong a0, AmBox a1, int[] a2)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
        return r;
    }
    public int M_int_4(int a0, int a1, int a2, int a3)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
        return r;
    }
    public int M_long_4(long a0, long a1, long a2, long a3)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
        return r;
    }
    public int M_uint_4(uint a0, uint a1, uint a2, uint a3)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
        return r;
    }
    public int M_ulong_4(ulong a0, ulong a1, ulong a2, ulong a3)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
        return r;
    }
    public int M_object_4(AmBox a0, AmBox a1, AmBox a2, AmBox a3)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
        return r;
    }
    public int M_array_4(int[] a0, int[] a1, int[] a2, int[] a3)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
        return r;
    }
    public int M_struct_4(AmPair a0, AmPair a1, AmPair a2, AmPair a3)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        return r;
    }
    public int M_mixed_4(AmBox a0, int[] a1, AmPair a2, int a3)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
        a2.A = 0; a2.B = 0;
        return r;
    }
    public int M_int_5(int a0, int a1, int a2, int a3, int a4)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
        return r;
    }
    public int M_long_5(long a0, long a1, long a2, long a3, long a4)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
        return r;
    }
    public int M_uint_5(uint a0, uint a1, uint a2, uint a3, uint a4)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
        return r;
    }
    public int M_ulong_5(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
        return r;
    }
    public int M_object_5(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
        return r;
    }
    public int M_array_5(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
        return r;
    }
    public int M_struct_5(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        return r;
    }
    public int M_mixed_5(int[] a0, AmPair a1, int a2, long a3, uint a4)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
        a1.A = 0; a1.B = 0;
        return r;
    }
    public int M_int_6(int a0, int a1, int a2, int a3, int a4, int a5)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
        return r;
    }
    public int M_long_6(long a0, long a1, long a2, long a3, long a4, long a5)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
        return r;
    }
    public int M_uint_6(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
        return r;
    }
    public int M_ulong_6(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
        return r;
    }
    public int M_object_6(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
        return r;
    }
    public int M_array_6(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
        return r;
    }
    public int M_struct_6(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        return r;
    }
    public int M_mixed_6(AmPair a0, int a1, long a2, uint a3, ulong a4, AmBox a5)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
        a0.A = 0; a0.B = 0;
        return r;
    }
    public int M_int_7(int a0, int a1, int a2, int a3, int a4, int a5, int a6)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
        return r;
    }
    public int M_long_7(long a0, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
        return r;
    }
    public int M_uint_7(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
        return r;
    }
    public int M_ulong_7(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
        return r;
    }
    public int M_object_7(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
        return r;
    }
    public int M_array_7(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
        return r;
    }
    public int M_struct_7(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
        return r;
    }
    public int M_mixed_7(int a0, long a1, uint a2, ulong a3, AmBox a4, int[] a5, AmPair a6)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a6.A = 0; a6.B = 0;
        return r;
    }
    public int M_int_8(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7)
    {
        int r = Seed + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
        return r;
    }
    public int M_long_8(long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
        return r;
    }
    public int M_uint_8(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6, uint a7)
    {
        int r = Seed + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
        return r;
    }
    public int M_ulong_8(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7)
    {
        int r = Seed + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
        return r;
    }
    public int M_object_8(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6, AmBox a7)
    {
        int r = Seed + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
        return r;
    }
    public int M_array_8(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6, int[] a7)
    {
        int r = Seed + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
        return r;
    }
    public int M_struct_8(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6, AmPair a7)
    {
        int r = Seed + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
        a7.A = 0; a7.B = 0;
        return r;
    }
    public int M_mixed_8(long a0, uint a1, ulong a2, AmBox a3, int[] a4, AmPair a5, int a6, long a7)
    {
        int r = Seed + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
        a5.A = 0; a5.B = 0;
        return r;
    }
}

public class AmVBase
{
    public virtual int V_0() { return -1; }
    public virtual int V_int_1(int a0) { return -1; }
    public virtual int V_long_1(long a0) { return -1; }
    public virtual int V_uint_1(uint a0) { return -1; }
    public virtual int V_ulong_1(ulong a0) { return -1; }
    public virtual int V_object_1(AmBox a0) { return -1; }
    public virtual int V_array_1(int[] a0) { return -1; }
    public virtual int V_struct_1(AmPair a0) { return -1; }
    public virtual int V_mixed_1(long a0) { return -1; }
    public virtual int V_int_2(int a0, int a1) { return -1; }
    public virtual int V_long_2(long a0, long a1) { return -1; }
    public virtual int V_uint_2(uint a0, uint a1) { return -1; }
    public virtual int V_ulong_2(ulong a0, ulong a1) { return -1; }
    public virtual int V_object_2(AmBox a0, AmBox a1) { return -1; }
    public virtual int V_array_2(int[] a0, int[] a1) { return -1; }
    public virtual int V_struct_2(AmPair a0, AmPair a1) { return -1; }
    public virtual int V_mixed_2(uint a0, ulong a1) { return -1; }
    public virtual int V_int_3(int a0, int a1, int a2) { return -1; }
    public virtual int V_long_3(long a0, long a1, long a2) { return -1; }
    public virtual int V_uint_3(uint a0, uint a1, uint a2) { return -1; }
    public virtual int V_ulong_3(ulong a0, ulong a1, ulong a2) { return -1; }
    public virtual int V_object_3(AmBox a0, AmBox a1, AmBox a2) { return -1; }
    public virtual int V_array_3(int[] a0, int[] a1, int[] a2) { return -1; }
    public virtual int V_struct_3(AmPair a0, AmPair a1, AmPair a2) { return -1; }
    public virtual int V_mixed_3(ulong a0, AmBox a1, int[] a2) { return -1; }
    public virtual int V_int_4(int a0, int a1, int a2, int a3) { return -1; }
    public virtual int V_long_4(long a0, long a1, long a2, long a3) { return -1; }
    public virtual int V_uint_4(uint a0, uint a1, uint a2, uint a3) { return -1; }
    public virtual int V_ulong_4(ulong a0, ulong a1, ulong a2, ulong a3) { return -1; }
    public virtual int V_object_4(AmBox a0, AmBox a1, AmBox a2, AmBox a3) { return -1; }
    public virtual int V_array_4(int[] a0, int[] a1, int[] a2, int[] a3) { return -1; }
    public virtual int V_struct_4(AmPair a0, AmPair a1, AmPair a2, AmPair a3) { return -1; }
    public virtual int V_mixed_4(AmBox a0, int[] a1, AmPair a2, int a3) { return -1; }
    public virtual int V_int_5(int a0, int a1, int a2, int a3, int a4) { return -1; }
    public virtual int V_long_5(long a0, long a1, long a2, long a3, long a4) { return -1; }
    public virtual int V_uint_5(uint a0, uint a1, uint a2, uint a3, uint a4) { return -1; }
    public virtual int V_ulong_5(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4) { return -1; }
    public virtual int V_object_5(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4) { return -1; }
    public virtual int V_array_5(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4) { return -1; }
    public virtual int V_struct_5(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4) { return -1; }
    public virtual int V_mixed_5(int[] a0, AmPair a1, int a2, long a3, uint a4) { return -1; }
    public virtual int V_int_6(int a0, int a1, int a2, int a3, int a4, int a5) { return -1; }
    public virtual int V_long_6(long a0, long a1, long a2, long a3, long a4, long a5) { return -1; }
    public virtual int V_uint_6(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5) { return -1; }
    public virtual int V_ulong_6(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5) { return -1; }
    public virtual int V_object_6(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5) { return -1; }
    public virtual int V_array_6(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5) { return -1; }
    public virtual int V_struct_6(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5) { return -1; }
    public virtual int V_mixed_6(AmPair a0, int a1, long a2, uint a3, ulong a4, AmBox a5) { return -1; }
    public virtual int V_int_7(int a0, int a1, int a2, int a3, int a4, int a5, int a6) { return -1; }
    public virtual int V_long_7(long a0, long a1, long a2, long a3, long a4, long a5, long a6) { return -1; }
    public virtual int V_uint_7(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6) { return -1; }
    public virtual int V_ulong_7(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6) { return -1; }
    public virtual int V_object_7(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6) { return -1; }
    public virtual int V_array_7(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6) { return -1; }
    public virtual int V_struct_7(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6) { return -1; }
    public virtual int V_mixed_7(int a0, long a1, uint a2, ulong a3, AmBox a4, int[] a5, AmPair a6) { return -1; }
    public virtual int V_int_8(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7) { return -1; }
    public virtual int V_long_8(long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7) { return -1; }
    public virtual int V_uint_8(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6, uint a7) { return -1; }
    public virtual int V_ulong_8(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7) { return -1; }
    public virtual int V_object_8(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6, AmBox a7) { return -1; }
    public virtual int V_array_8(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6, int[] a7) { return -1; }
    public virtual int V_struct_8(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6, AmPair a7) { return -1; }
    public virtual int V_mixed_8(long a0, uint a1, ulong a2, AmBox a3, int[] a4, AmPair a5, int a6, long a7) { return -1; }
}

public sealed class AmVImpl : AmVBase
{
    public override int V_0()
    {
        int r = 13 + 0;
        return r;
    }
    public override int V_int_1(int a0)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3;
        return r;
    }
    public override int V_long_1(long a0)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3;
        return r;
    }
    public override int V_uint_1(uint a0)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3;
        return r;
    }
    public override int V_ulong_1(ulong a0)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3;
        return r;
    }
    public override int V_object_1(AmBox a0)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3;
        return r;
    }
    public override int V_array_1(int[] a0)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3;
        return r;
    }
    public override int V_struct_1(AmPair a0)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3;
        a0.A = 0; a0.B = 0;
        return r;
    }
    public override int V_mixed_1(long a0)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3;
        return r;
    }
    public override int V_int_2(int a0, int a1)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
        return r;
    }
    public override int V_long_2(long a0, long a1)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
        return r;
    }
    public override int V_uint_2(uint a0, uint a1)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
        return r;
    }
    public override int V_ulong_2(ulong a0, ulong a1)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
        return r;
    }
    public override int V_object_2(AmBox a0, AmBox a1)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
        return r;
    }
    public override int V_array_2(int[] a0, int[] a1)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
        return r;
    }
    public override int V_struct_2(AmPair a0, AmPair a1)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        return r;
    }
    public override int V_mixed_2(uint a0, ulong a1)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
        return r;
    }
    public override int V_int_3(int a0, int a1, int a2)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
        return r;
    }
    public override int V_long_3(long a0, long a1, long a2)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
        return r;
    }
    public override int V_uint_3(uint a0, uint a1, uint a2)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
        return r;
    }
    public override int V_ulong_3(ulong a0, ulong a1, ulong a2)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
        return r;
    }
    public override int V_object_3(AmBox a0, AmBox a1, AmBox a2)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
        return r;
    }
    public override int V_array_3(int[] a0, int[] a1, int[] a2)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
        return r;
    }
    public override int V_struct_3(AmPair a0, AmPair a1, AmPair a2)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        return r;
    }
    public override int V_mixed_3(ulong a0, AmBox a1, int[] a2)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
        return r;
    }
    public override int V_int_4(int a0, int a1, int a2, int a3)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
        return r;
    }
    public override int V_long_4(long a0, long a1, long a2, long a3)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
        return r;
    }
    public override int V_uint_4(uint a0, uint a1, uint a2, uint a3)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
        return r;
    }
    public override int V_ulong_4(ulong a0, ulong a1, ulong a2, ulong a3)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
        return r;
    }
    public override int V_object_4(AmBox a0, AmBox a1, AmBox a2, AmBox a3)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
        return r;
    }
    public override int V_array_4(int[] a0, int[] a1, int[] a2, int[] a3)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
        return r;
    }
    public override int V_struct_4(AmPair a0, AmPair a1, AmPair a2, AmPair a3)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        return r;
    }
    public override int V_mixed_4(AmBox a0, int[] a1, AmPair a2, int a3)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
        a2.A = 0; a2.B = 0;
        return r;
    }
    public override int V_int_5(int a0, int a1, int a2, int a3, int a4)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
        return r;
    }
    public override int V_long_5(long a0, long a1, long a2, long a3, long a4)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
        return r;
    }
    public override int V_uint_5(uint a0, uint a1, uint a2, uint a3, uint a4)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
        return r;
    }
    public override int V_ulong_5(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
        return r;
    }
    public override int V_object_5(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
        return r;
    }
    public override int V_array_5(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
        return r;
    }
    public override int V_struct_5(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        return r;
    }
    public override int V_mixed_5(int[] a0, AmPair a1, int a2, long a3, uint a4)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
        a1.A = 0; a1.B = 0;
        return r;
    }
    public override int V_int_6(int a0, int a1, int a2, int a3, int a4, int a5)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
        return r;
    }
    public override int V_long_6(long a0, long a1, long a2, long a3, long a4, long a5)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
        return r;
    }
    public override int V_uint_6(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
        return r;
    }
    public override int V_ulong_6(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
        return r;
    }
    public override int V_object_6(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
        return r;
    }
    public override int V_array_6(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
        return r;
    }
    public override int V_struct_6(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        return r;
    }
    public override int V_mixed_6(AmPair a0, int a1, long a2, uint a3, ulong a4, AmBox a5)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
        a0.A = 0; a0.B = 0;
        return r;
    }
    public override int V_int_7(int a0, int a1, int a2, int a3, int a4, int a5, int a6)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
        return r;
    }
    public override int V_long_7(long a0, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
        return r;
    }
    public override int V_uint_7(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
        return r;
    }
    public override int V_ulong_7(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
        return r;
    }
    public override int V_object_7(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
        return r;
    }
    public override int V_array_7(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
        return r;
    }
    public override int V_struct_7(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
        return r;
    }
    public override int V_mixed_7(int a0, long a1, uint a2, ulong a3, AmBox a4, int[] a5, AmPair a6)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a6.A = 0; a6.B = 0;
        return r;
    }
    public override int V_int_8(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7)
    {
        int r = 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
        return r;
    }
    public override int V_long_8(long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
        return r;
    }
    public override int V_uint_8(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6, uint a7)
    {
        int r = 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
        return r;
    }
    public override int V_ulong_8(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7)
    {
        int r = 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
        return r;
    }
    public override int V_object_8(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6, AmBox a7)
    {
        int r = 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
        return r;
    }
    public override int V_array_8(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6, int[] a7)
    {
        int r = 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
        return r;
    }
    public override int V_struct_8(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6, AmPair a7)
    {
        int r = 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
        a7.A = 0; a7.B = 0;
        return r;
    }
    public override int V_mixed_8(long a0, uint a1, ulong a2, AmBox a3, int[] a4, AmPair a5, int a6, long a7)
    {
        int r = 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
        a5.A = 0; a5.B = 0;
        return r;
    }
}

public sealed class AmC_0
{
    public int R;
    public AmC_0()
    {
        R = 17 + 0;
    }
}

public sealed class AmC_int_1
{
    public int R;
    public AmC_int_1(int a0)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3;
    }
}

public sealed class AmC_long_1
{
    public int R;
    public AmC_long_1(long a0)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3;
    }
}

public sealed class AmC_uint_1
{
    public int R;
    public AmC_uint_1(uint a0)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3;
    }
}

public sealed class AmC_ulong_1
{
    public int R;
    public AmC_ulong_1(ulong a0)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3;
    }
}

public sealed class AmC_object_1
{
    public int R;
    public AmC_object_1(AmBox a0)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3;
    }
}

public sealed class AmC_array_1
{
    public int R;
    public AmC_array_1(int[] a0)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3;
    }
}

public sealed class AmC_struct_1
{
    public int R;
    public AmC_struct_1(AmPair a0)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3;
        a0.A = 0; a0.B = 0;
    }
}

public sealed class AmC_mixed_1
{
    public int R;
    public AmC_mixed_1(long a0)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3;
    }
}

public sealed class AmC_int_2
{
    public int R;
    public AmC_int_2(int a0, int a1)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
    }
}

public sealed class AmC_long_2
{
    public int R;
    public AmC_long_2(long a0, long a1)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
    }
}

public sealed class AmC_uint_2
{
    public int R;
    public AmC_uint_2(uint a0, uint a1)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
    }
}

public sealed class AmC_ulong_2
{
    public int R;
    public AmC_ulong_2(ulong a0, ulong a1)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
    }
}

public sealed class AmC_object_2
{
    public int R;
    public AmC_object_2(AmBox a0, AmBox a1)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
    }
}

public sealed class AmC_array_2
{
    public int R;
    public AmC_array_2(int[] a0, int[] a1)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
    }
}

public sealed class AmC_struct_2
{
    public int R;
    public AmC_struct_2(AmPair a0, AmPair a1)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
    }
}

public sealed class AmC_mixed_2
{
    public int R;
    public AmC_mixed_2(uint a0, ulong a1)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
    }
}

public sealed class AmC_int_3
{
    public int R;
    public AmC_int_3(int a0, int a1, int a2)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
    }
}

public sealed class AmC_long_3
{
    public int R;
    public AmC_long_3(long a0, long a1, long a2)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
    }
}

public sealed class AmC_uint_3
{
    public int R;
    public AmC_uint_3(uint a0, uint a1, uint a2)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
    }
}

public sealed class AmC_ulong_3
{
    public int R;
    public AmC_ulong_3(ulong a0, ulong a1, ulong a2)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
    }
}

public sealed class AmC_object_3
{
    public int R;
    public AmC_object_3(AmBox a0, AmBox a1, AmBox a2)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
    }
}

public sealed class AmC_array_3
{
    public int R;
    public AmC_array_3(int[] a0, int[] a1, int[] a2)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
    }
}

public sealed class AmC_struct_3
{
    public int R;
    public AmC_struct_3(AmPair a0, AmPair a1, AmPair a2)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
    }
}

public sealed class AmC_mixed_3
{
    public int R;
    public AmC_mixed_3(ulong a0, AmBox a1, int[] a2)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
    }
}

public sealed class AmC_int_4
{
    public int R;
    public AmC_int_4(int a0, int a1, int a2, int a3)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
    }
}

public sealed class AmC_long_4
{
    public int R;
    public AmC_long_4(long a0, long a1, long a2, long a3)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
    }
}

public sealed class AmC_uint_4
{
    public int R;
    public AmC_uint_4(uint a0, uint a1, uint a2, uint a3)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
    }
}

public sealed class AmC_ulong_4
{
    public int R;
    public AmC_ulong_4(ulong a0, ulong a1, ulong a2, ulong a3)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
    }
}

public sealed class AmC_object_4
{
    public int R;
    public AmC_object_4(AmBox a0, AmBox a1, AmBox a2, AmBox a3)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
    }
}

public sealed class AmC_array_4
{
    public int R;
    public AmC_array_4(int[] a0, int[] a1, int[] a2, int[] a3)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
    }
}

public sealed class AmC_struct_4
{
    public int R;
    public AmC_struct_4(AmPair a0, AmPair a1, AmPair a2, AmPair a3)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
    }
}

public sealed class AmC_mixed_4
{
    public int R;
    public AmC_mixed_4(AmBox a0, int[] a1, AmPair a2, int a3)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
        a2.A = 0; a2.B = 0;
    }
}

public sealed class AmC_int_5
{
    public int R;
    public AmC_int_5(int a0, int a1, int a2, int a3, int a4)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
    }
}

public sealed class AmC_long_5
{
    public int R;
    public AmC_long_5(long a0, long a1, long a2, long a3, long a4)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
    }
}

public sealed class AmC_uint_5
{
    public int R;
    public AmC_uint_5(uint a0, uint a1, uint a2, uint a3, uint a4)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
    }
}

public sealed class AmC_ulong_5
{
    public int R;
    public AmC_ulong_5(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
    }
}

public sealed class AmC_object_5
{
    public int R;
    public AmC_object_5(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
    }
}

public sealed class AmC_array_5
{
    public int R;
    public AmC_array_5(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
    }
}

public sealed class AmC_struct_5
{
    public int R;
    public AmC_struct_5(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
    }
}

public sealed class AmC_mixed_5
{
    public int R;
    public AmC_mixed_5(int[] a0, AmPair a1, int a2, long a3, uint a4)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
        a1.A = 0; a1.B = 0;
    }
}

public sealed class AmC_int_6
{
    public int R;
    public AmC_int_6(int a0, int a1, int a2, int a3, int a4, int a5)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
    }
}

public sealed class AmC_long_6
{
    public int R;
    public AmC_long_6(long a0, long a1, long a2, long a3, long a4, long a5)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
    }
}

public sealed class AmC_uint_6
{
    public int R;
    public AmC_uint_6(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
    }
}

public sealed class AmC_ulong_6
{
    public int R;
    public AmC_ulong_6(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
    }
}

public sealed class AmC_object_6
{
    public int R;
    public AmC_object_6(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
    }
}

public sealed class AmC_array_6
{
    public int R;
    public AmC_array_6(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
    }
}

public sealed class AmC_struct_6
{
    public int R;
    public AmC_struct_6(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
    }
}

public sealed class AmC_mixed_6
{
    public int R;
    public AmC_mixed_6(AmPair a0, int a1, long a2, uint a3, ulong a4, AmBox a5)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
        a0.A = 0; a0.B = 0;
    }
}

public sealed class AmC_int_7
{
    public int R;
    public AmC_int_7(int a0, int a1, int a2, int a3, int a4, int a5, int a6)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
    }
}

public sealed class AmC_long_7
{
    public int R;
    public AmC_long_7(long a0, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
    }
}

public sealed class AmC_uint_7
{
    public int R;
    public AmC_uint_7(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
    }
}

public sealed class AmC_ulong_7
{
    public int R;
    public AmC_ulong_7(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
    }
}

public sealed class AmC_object_7
{
    public int R;
    public AmC_object_7(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
    }
}

public sealed class AmC_array_7
{
    public int R;
    public AmC_array_7(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
    }
}

public sealed class AmC_struct_7
{
    public int R;
    public AmC_struct_7(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
    }
}

public sealed class AmC_mixed_7
{
    public int R;
    public AmC_mixed_7(int a0, long a1, uint a2, ulong a3, AmBox a4, int[] a5, AmPair a6)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a6.A = 0; a6.B = 0;
    }
}

public sealed class AmC_int_8
{
    public int R;
    public AmC_int_8(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7)
    {
        R = 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
    }
}

public sealed class AmC_long_8
{
    public int R;
    public AmC_long_8(long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
    }
}

public sealed class AmC_uint_8
{
    public int R;
    public AmC_uint_8(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6, uint a7)
    {
        R = 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
    }
}

public sealed class AmC_ulong_8
{
    public int R;
    public AmC_ulong_8(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7)
    {
        R = 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
    }
}

public sealed class AmC_object_8
{
    public int R;
    public AmC_object_8(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6, AmBox a7)
    {
        R = 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
    }
}

public sealed class AmC_array_8
{
    public int R;
    public AmC_array_8(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6, int[] a7)
    {
        R = 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
    }
}

public sealed class AmC_struct_8
{
    public int R;
    public AmC_struct_8(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6, AmPair a7)
    {
        R = 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
        a7.A = 0; a7.B = 0;
    }
}

public sealed class AmC_mixed_8
{
    public int R;
    public AmC_mixed_8(long a0, uint a1, ulong a2, AmBox a3, int[] a4, AmPair a5, int a6, long a7)
    {
        R = 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
        a5.A = 0; a5.B = 0;
    }
}

public static class AbiMatrixTest
{
    // Fixture objects - assigned in Init (no static initializers: user ELFs
    // never run cctors).
    private static AmBox B0, B1, B2, B3, B4, B5, B6, B7, B8;
    private static int[] R0, R1, R2, R3, R4, R5, R6, R7, R8;
    private static int recLeft;
    private static int checks;

    private static void Init()
    {
        B0 = MkBox(0); B1 = MkBox(1); B2 = MkBox(2); B3 = MkBox(3); B4 = MkBox(4);
        B5 = MkBox(5); B6 = MkBox(6); B7 = MkBox(7); B8 = MkBox(8);
        R0 = MkArr(0); R1 = MkArr(1); R2 = MkArr(2); R3 = MkArr(3); R4 = MkArr(4);
        R5 = MkArr(5); R6 = MkArr(6); R7 = MkArr(7); R8 = MkArr(8);
    }

    private static AmBox MkBox(int k)
    {
        AmBox b = new AmBox();
        b.V = 1000 + k * 37;
        return b;
    }

    private static int[] MkArr(int k)
    {
        int[] a = new int[k + 1];
        a[0] = 3000 + k * 7;
        return a;
    }

    // per-position values, high bits set
    private static int VI(int k) { return (k * 0x1234567) ^ unchecked((int)0x80000001); }
    private static long VL(int k) { return (((long)(k + 1)) << 40) ^ unchecked((long)0x8000000000000123UL) ^ (long)k; }
    private static uint VU(int k) { return 0x80000000u | (uint)(k * 0x10203); }
    private static ulong VQ(int k) { return 0xF000000000000000UL | (((ulong)(k + 1)) << 33) | (ulong)(uint)k; }
    private static AmBox VO(int k)
    {
        if (k == 0) return B0;
        if (k == 1) return B1;
        if (k == 2) return B2;
        if (k == 3) return B3;
        if (k == 4) return B4;
        if (k == 5) return B5;
        if (k == 6) return B6;
        if (k == 7) return B7;
        return B8;
    }
    private static int[] VA(int k)
    {
        if (k == 0) return R0;
        if (k == 1) return R1;
        if (k == 2) return R2;
        if (k == 3) return R3;
        if (k == 4) return R4;
        if (k == 5) return R5;
        if (k == 6) return R6;
        if (k == 7) return R7;
        return R8;
    }

    // folds
    public static int FI(int v) { return v; }
    public static int FL(long v) { return (int)v ^ (int)(v >> 32); }
    public static int FU(uint v) { return (int)v ^ (int)(v >> 16); }
    public static int FQ(ulong v) { return (int)v ^ (int)(v >> 32) ^ (int)(v >> 48); }
    public static int FO(AmBox b) { return b.V; }
    public static int FA(int[] a) { return a[0] * 3 + a.Length; }
    public static int FS(AmPair p) { return FL(p.A) * 5 ^ FL(p.B); }

    private static int pass;

    private static void Check(string kind, int id, int expected, int actual)
    {
        checks = checks + 1;
        if (expected != actual)
        {
            CT.FailValues("AbiMatrixTest", kind, id, expected, actual);
            pass = 0;
        }
    }

    public static int Run()
    {
        pass = 1;
        checks = 0;
        Init();
        RunStatic();
        RunInstance();
        RunVirtual();
        RunCtor();
        RunRecursive();
        return pass;
    }

    private static int S_0()
    {
        int r = 7 + 0;
        return r;
    }
    private static int S_int_1(int a0)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3;
        return r;
    }
    private static int S_long_1(long a0)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3;
        return r;
    }
    private static int S_uint_1(uint a0)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3;
        return r;
    }
    private static int S_ulong_1(ulong a0)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3;
        return r;
    }
    private static int S_object_1(AmBox a0)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3;
        return r;
    }
    private static int S_array_1(int[] a0)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3;
        return r;
    }
    private static int S_struct_1(AmPair a0)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3;
        a0.A = 0; a0.B = 0;
        return r;
    }
    private static int S_mixed_1(long a0)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3;
        return r;
    }
    private static int S_int_2(int a0, int a1)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
        return r;
    }
    private static int S_long_2(long a0, long a1)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
        return r;
    }
    private static int S_uint_2(uint a0, uint a1)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
        return r;
    }
    private static int S_ulong_2(ulong a0, ulong a1)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
        return r;
    }
    private static int S_object_2(AmBox a0, AmBox a1)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
        return r;
    }
    private static int S_array_2(int[] a0, int[] a1)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
        return r;
    }
    private static int S_struct_2(AmPair a0, AmPair a1)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        return r;
    }
    private static int S_mixed_2(uint a0, ulong a1)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
        return r;
    }
    private static int S_int_3(int a0, int a1, int a2)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
        return r;
    }
    private static int S_long_3(long a0, long a1, long a2)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
        return r;
    }
    private static int S_uint_3(uint a0, uint a1, uint a2)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
        return r;
    }
    private static int S_ulong_3(ulong a0, ulong a1, ulong a2)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
        return r;
    }
    private static int S_object_3(AmBox a0, AmBox a1, AmBox a2)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
        return r;
    }
    private static int S_array_3(int[] a0, int[] a1, int[] a2)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
        return r;
    }
    private static int S_struct_3(AmPair a0, AmPair a1, AmPair a2)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        return r;
    }
    private static int S_mixed_3(ulong a0, AmBox a1, int[] a2)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
        return r;
    }
    private static int S_int_4(int a0, int a1, int a2, int a3)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
        return r;
    }
    private static int S_long_4(long a0, long a1, long a2, long a3)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
        return r;
    }
    private static int S_uint_4(uint a0, uint a1, uint a2, uint a3)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
        return r;
    }
    private static int S_ulong_4(ulong a0, ulong a1, ulong a2, ulong a3)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
        return r;
    }
    private static int S_object_4(AmBox a0, AmBox a1, AmBox a2, AmBox a3)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
        return r;
    }
    private static int S_array_4(int[] a0, int[] a1, int[] a2, int[] a3)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
        return r;
    }
    private static int S_struct_4(AmPair a0, AmPair a1, AmPair a2, AmPair a3)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        return r;
    }
    private static int S_mixed_4(AmBox a0, int[] a1, AmPair a2, int a3)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
        a2.A = 0; a2.B = 0;
        return r;
    }
    private static int S_int_5(int a0, int a1, int a2, int a3, int a4)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
        return r;
    }
    private static int S_long_5(long a0, long a1, long a2, long a3, long a4)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
        return r;
    }
    private static int S_uint_5(uint a0, uint a1, uint a2, uint a3, uint a4)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
        return r;
    }
    private static int S_ulong_5(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
        return r;
    }
    private static int S_object_5(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
        return r;
    }
    private static int S_array_5(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
        return r;
    }
    private static int S_struct_5(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        return r;
    }
    private static int S_mixed_5(int[] a0, AmPair a1, int a2, long a3, uint a4)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
        a1.A = 0; a1.B = 0;
        return r;
    }
    private static int S_int_6(int a0, int a1, int a2, int a3, int a4, int a5)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
        return r;
    }
    private static int S_long_6(long a0, long a1, long a2, long a3, long a4, long a5)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
        return r;
    }
    private static int S_uint_6(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
        return r;
    }
    private static int S_ulong_6(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
        return r;
    }
    private static int S_object_6(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
        return r;
    }
    private static int S_array_6(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
        return r;
    }
    private static int S_struct_6(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        return r;
    }
    private static int S_mixed_6(AmPair a0, int a1, long a2, uint a3, ulong a4, AmBox a5)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
        a0.A = 0; a0.B = 0;
        return r;
    }
    private static int S_int_7(int a0, int a1, int a2, int a3, int a4, int a5, int a6)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
        return r;
    }
    private static int S_long_7(long a0, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
        return r;
    }
    private static int S_uint_7(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
        return r;
    }
    private static int S_ulong_7(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
        return r;
    }
    private static int S_object_7(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
        return r;
    }
    private static int S_array_7(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
        return r;
    }
    private static int S_struct_7(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
        return r;
    }
    private static int S_mixed_7(int a0, long a1, uint a2, ulong a3, AmBox a4, int[] a5, AmPair a6)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
        a6.A = 0; a6.B = 0;
        return r;
    }
    private static int S_int_8(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7)
    {
        int r = 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
        return r;
    }
    private static int S_long_8(long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
        return r;
    }
    private static int S_uint_8(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6, uint a7)
    {
        int r = 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
        return r;
    }
    private static int S_ulong_8(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7)
    {
        int r = 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
        return r;
    }
    private static int S_object_8(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6, AmBox a7)
    {
        int r = 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
        return r;
    }
    private static int S_array_8(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6, int[] a7)
    {
        int r = 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
        return r;
    }
    private static int S_struct_8(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6, AmPair a7)
    {
        int r = 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
        a0.A = 0; a0.B = 0;
        a1.A = 0; a1.B = 0;
        a2.A = 0; a2.B = 0;
        a3.A = 0; a3.B = 0;
        a4.A = 0; a4.B = 0;
        a5.A = 0; a5.B = 0;
        a6.A = 0; a6.B = 0;
        a7.A = 0; a7.B = 0;
        return r;
    }
    private static int S_mixed_8(long a0, uint a1, ulong a2, AmBox a3, int[] a4, AmPair a5, int a6, long a7)
    {
        int r = 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
        a5.A = 0; a5.B = 0;
        return r;
    }
    private static int Rc_0()
    {
        if (recLeft <= 0)
        {
            int r = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_0() + 1;
    }
    private static int Rc_int_1(int a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_1(a0) + 1;
    }
    private static int Rc_long_1(long a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_1(a0) + 1;
    }
    private static int Rc_uint_1(uint a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_1(a0) + 1;
    }
    private static int Rc_ulong_1(ulong a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_1(a0) + 1;
    }
    private static int Rc_object_1(AmBox a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_1(a0) + 1;
    }
    private static int Rc_array_1(int[] a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_1(a0) + 1;
    }
    private static int Rc_struct_1(AmPair a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3;
            a0.A = 0; a0.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_1(a0) + 1;
    }
    private static int Rc_mixed_1(long a0)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_1(a0) + 1;
    }
    private static int Rc_int_2(int a0, int a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_2(a1, a0) + 1;
    }
    private static int Rc_long_2(long a0, long a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_2(a1, a0) + 1;
    }
    private static int Rc_uint_2(uint a0, uint a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_2(a1, a0) + 1;
    }
    private static int Rc_ulong_2(ulong a0, ulong a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_2(a1, a0) + 1;
    }
    private static int Rc_object_2(AmBox a0, AmBox a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_2(a1, a0) + 1;
    }
    private static int Rc_array_2(int[] a0, int[] a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_2(a1, a0) + 1;
    }
    private static int Rc_struct_2(AmPair a0, AmPair a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
            a0.A = 0; a0.B = 0;
            a1.A = 0; a1.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_2(a1, a0) + 1;
    }
    private static int Rc_mixed_2(uint a0, ulong a1)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_2(a0, a1) + 1;
    }
    private static int Rc_int_3(int a0, int a1, int a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_3(a1, a2, a0) + 1;
    }
    private static int Rc_long_3(long a0, long a1, long a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_3(a1, a2, a0) + 1;
    }
    private static int Rc_uint_3(uint a0, uint a1, uint a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_3(a1, a2, a0) + 1;
    }
    private static int Rc_ulong_3(ulong a0, ulong a1, ulong a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_3(a1, a2, a0) + 1;
    }
    private static int Rc_object_3(AmBox a0, AmBox a1, AmBox a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_3(a1, a2, a0) + 1;
    }
    private static int Rc_array_3(int[] a0, int[] a1, int[] a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_3(a1, a2, a0) + 1;
    }
    private static int Rc_struct_3(AmPair a0, AmPair a1, AmPair a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
            a0.A = 0; a0.B = 0;
            a1.A = 0; a1.B = 0;
            a2.A = 0; a2.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_3(a1, a2, a0) + 1;
    }
    private static int Rc_mixed_3(ulong a0, AmBox a1, int[] a2)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_3(a0, a1, a2) + 1;
    }
    private static int Rc_int_4(int a0, int a1, int a2, int a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_4(a1, a2, a3, a0) + 1;
    }
    private static int Rc_long_4(long a0, long a1, long a2, long a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_4(a1, a2, a3, a0) + 1;
    }
    private static int Rc_uint_4(uint a0, uint a1, uint a2, uint a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_4(a1, a2, a3, a0) + 1;
    }
    private static int Rc_ulong_4(ulong a0, ulong a1, ulong a2, ulong a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_4(a1, a2, a3, a0) + 1;
    }
    private static int Rc_object_4(AmBox a0, AmBox a1, AmBox a2, AmBox a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_4(a1, a2, a3, a0) + 1;
    }
    private static int Rc_array_4(int[] a0, int[] a1, int[] a2, int[] a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_4(a1, a2, a3, a0) + 1;
    }
    private static int Rc_struct_4(AmPair a0, AmPair a1, AmPair a2, AmPair a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
            a0.A = 0; a0.B = 0;
            a1.A = 0; a1.B = 0;
            a2.A = 0; a2.B = 0;
            a3.A = 0; a3.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_4(a1, a2, a3, a0) + 1;
    }
    private static int Rc_mixed_4(AmBox a0, int[] a1, AmPair a2, int a3)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            a2.A = 0; a2.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_4(a0, a1, a2, a3) + 1;
    }
    private static int Rc_int_5(int a0, int a1, int a2, int a3, int a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_5(a1, a2, a3, a4, a0) + 1;
    }
    private static int Rc_long_5(long a0, long a1, long a2, long a3, long a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_5(a1, a2, a3, a4, a0) + 1;
    }
    private static int Rc_uint_5(uint a0, uint a1, uint a2, uint a3, uint a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_5(a1, a2, a3, a4, a0) + 1;
    }
    private static int Rc_ulong_5(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_5(a1, a2, a3, a4, a0) + 1;
    }
    private static int Rc_object_5(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_5(a1, a2, a3, a4, a0) + 1;
    }
    private static int Rc_array_5(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_5(a1, a2, a3, a4, a0) + 1;
    }
    private static int Rc_struct_5(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
            a0.A = 0; a0.B = 0;
            a1.A = 0; a1.B = 0;
            a2.A = 0; a2.B = 0;
            a3.A = 0; a3.B = 0;
            a4.A = 0; a4.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_5(a1, a2, a3, a4, a0) + 1;
    }
    private static int Rc_mixed_5(int[] a0, AmPair a1, int a2, long a3, uint a4)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            a1.A = 0; a1.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_5(a0, a1, a2, a3, a4) + 1;
    }
    private static int Rc_int_6(int a0, int a1, int a2, int a3, int a4, int a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_6(a1, a2, a3, a4, a5, a0) + 1;
    }
    private static int Rc_long_6(long a0, long a1, long a2, long a3, long a4, long a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_6(a1, a2, a3, a4, a5, a0) + 1;
    }
    private static int Rc_uint_6(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_6(a1, a2, a3, a4, a5, a0) + 1;
    }
    private static int Rc_ulong_6(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_6(a1, a2, a3, a4, a5, a0) + 1;
    }
    private static int Rc_object_6(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_6(a1, a2, a3, a4, a5, a0) + 1;
    }
    private static int Rc_array_6(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_6(a1, a2, a3, a4, a5, a0) + 1;
    }
    private static int Rc_struct_6(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
            a0.A = 0; a0.B = 0;
            a1.A = 0; a1.B = 0;
            a2.A = 0; a2.B = 0;
            a3.A = 0; a3.B = 0;
            a4.A = 0; a4.B = 0;
            a5.A = 0; a5.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_6(a1, a2, a3, a4, a5, a0) + 1;
    }
    private static int Rc_mixed_6(AmPair a0, int a1, long a2, uint a3, ulong a4, AmBox a5)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            a0.A = 0; a0.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_6(a0, a1, a2, a3, a4, a5) + 1;
    }
    private static int Rc_int_7(int a0, int a1, int a2, int a3, int a4, int a5, int a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_7(a1, a2, a3, a4, a5, a6, a0) + 1;
    }
    private static int Rc_long_7(long a0, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_7(a1, a2, a3, a4, a5, a6, a0) + 1;
    }
    private static int Rc_uint_7(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_7(a1, a2, a3, a4, a5, a6, a0) + 1;
    }
    private static int Rc_ulong_7(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_7(a1, a2, a3, a4, a5, a6, a0) + 1;
    }
    private static int Rc_object_7(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_7(a1, a2, a3, a4, a5, a6, a0) + 1;
    }
    private static int Rc_array_7(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_7(a1, a2, a3, a4, a5, a6, a0) + 1;
    }
    private static int Rc_struct_7(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            a0.A = 0; a0.B = 0;
            a1.A = 0; a1.B = 0;
            a2.A = 0; a2.B = 0;
            a3.A = 0; a3.B = 0;
            a4.A = 0; a4.B = 0;
            a5.A = 0; a5.B = 0;
            a6.A = 0; a6.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_7(a1, a2, a3, a4, a5, a6, a0) + 1;
    }
    private static int Rc_mixed_7(int a0, long a1, uint a2, ulong a3, AmBox a4, int[] a5, AmPair a6)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            a6.A = 0; a6.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_7(a0, a1, a2, a3, a4, a5, a6) + 1;
    }
    private static int Rc_int_8(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_int_8(a1, a2, a3, a4, a5, a6, a7, a0) + 1;
    }
    private static int Rc_long_8(long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_long_8(a1, a2, a3, a4, a5, a6, a7, a0) + 1;
    }
    private static int Rc_uint_8(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6, uint a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_uint_8(a1, a2, a3, a4, a5, a6, a7, a0) + 1;
    }
    private static int Rc_ulong_8(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_ulong_8(a1, a2, a3, a4, a5, a6, a7, a0) + 1;
    }
    private static int Rc_object_8(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6, AmBox a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_object_8(a1, a2, a3, a4, a5, a6, a7, a0) + 1;
    }
    private static int Rc_array_8(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6, int[] a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_array_8(a1, a2, a3, a4, a5, a6, a7, a0) + 1;
    }
    private static int Rc_struct_8(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6, AmPair a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
            a0.A = 0; a0.B = 0;
            a1.A = 0; a1.B = 0;
            a2.A = 0; a2.B = 0;
            a3.A = 0; a3.B = 0;
            a4.A = 0; a4.B = 0;
            a5.A = 0; a5.B = 0;
            a6.A = 0; a6.B = 0;
            a7.A = 0; a7.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_struct_8(a1, a2, a3, a4, a5, a6, a7, a0) + 1;
    }
    private static int Rc_mixed_8(long a0, uint a1, ulong a2, AmBox a3, int[] a4, AmPair a5, int a6, long a7)
    {
        if (recLeft <= 0)
        {
            int r = AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            a5.A = 0; a5.B = 0;
            return r;
        }
        recLeft = recLeft - 1;
        return Rc_mixed_8(a0, a1, a2, a3, a4, a5, a6, a7) + 1;
    }
    private static void RunStatic()
    {
        {
            int got = 1000 + S_0();
            int exp = 1000 + 7 + 0;
            Check("static", 0, exp, got);
        }
        {
            int a0 = VI(0);
            int got = 1000 + S_int_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3;
            Check("static", 10, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + S_long_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3;
            Check("static", 11, exp, got);
        }
        {
            uint a0 = VU(0);
            int got = 1000 + S_uint_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3;
            Check("static", 12, exp, got);
        }
        {
            ulong a0 = VQ(0);
            int got = 1000 + S_ulong_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3;
            Check("static", 13, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int got = 1000 + S_object_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3;
            Check("static", 14, exp, got);
        }
        {
            int[] a0 = VA(0);
            int got = 1000 + S_array_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3;
            Check("static", 15, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int got = 1000 + S_struct_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3;
            Check("static", 16, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + S_mixed_1(a0);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3;
            Check("static", 17, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int got = 1000 + S_int_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
            Check("static", 20, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            int got = 1000 + S_long_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
            Check("static", 21, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            int got = 1000 + S_uint_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
            Check("static", 22, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            int got = 1000 + S_ulong_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("static", 23, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            int got = 1000 + S_object_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
            Check("static", 24, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int got = 1000 + S_array_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
            Check("static", 25, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int got = 1000 + S_struct_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
            Check("static", 26, exp, got);
        }
        {
            uint a0 = VU(0);
            ulong a1 = VQ(1);
            int got = 1000 + S_mixed_2(a0, a1);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("static", 27, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int got = 1000 + S_int_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
            Check("static", 30, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            int got = 1000 + S_long_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
            Check("static", 31, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            int got = 1000 + S_uint_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
            Check("static", 32, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            int got = 1000 + S_ulong_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
            Check("static", 33, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            int got = 1000 + S_object_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
            Check("static", 34, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int got = 1000 + S_array_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("static", 35, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int got = 1000 + S_struct_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
            Check("static", 36, exp, got);
        }
        {
            ulong a0 = VQ(0);
            AmBox a1 = VO(1);
            int[] a2 = VA(2);
            int got = 1000 + S_mixed_3(a0, a1, a2);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("static", 37, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int got = 1000 + S_int_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("static", 40, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            int got = 1000 + S_long_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
            Check("static", 41, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            int got = 1000 + S_uint_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
            Check("static", 42, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            int got = 1000 + S_ulong_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
            Check("static", 43, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            int got = 1000 + S_object_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
            Check("static", 44, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int got = 1000 + S_array_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
            Check("static", 45, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            int got = 1000 + S_struct_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
            Check("static", 46, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int[] a1 = VA(1);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int a3 = VI(3);
            int got = 1000 + S_mixed_4(a0, a1, a2, a3);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("static", 47, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int got = 1000 + S_int_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
            Check("static", 50, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            int got = 1000 + S_long_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
            Check("static", 51, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            int got = 1000 + S_uint_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("static", 52, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            int got = 1000 + S_ulong_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
            Check("static", 53, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            int got = 1000 + S_object_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
            Check("static", 54, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int got = 1000 + S_array_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
            Check("static", 55, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            int got = 1000 + S_struct_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
            Check("static", 56, exp, got);
        }
        {
            int[] a0 = VA(0);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int a2 = VI(2);
            long a3 = VL(3);
            uint a4 = VU(4);
            int got = 1000 + S_mixed_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("static", 57, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int got = 1000 + S_int_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
            Check("static", 60, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            int got = 1000 + S_long_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
            Check("static", 61, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            int got = 1000 + S_uint_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
            Check("static", 62, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            int got = 1000 + S_ulong_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
            Check("static", 63, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            int got = 1000 + S_object_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("static", 64, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int got = 1000 + S_array_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
            Check("static", 65, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int got = 1000 + S_struct_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
            Check("static", 66, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int a1 = VI(1);
            long a2 = VL(2);
            uint a3 = VU(3);
            ulong a4 = VQ(4);
            AmBox a5 = VO(5);
            int got = 1000 + S_mixed_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("static", 67, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int got = 1000 + S_int_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
            Check("static", 70, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            int got = 1000 + S_long_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
            Check("static", 71, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            int got = 1000 + S_uint_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
            Check("static", 72, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            int got = 1000 + S_ulong_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
            Check("static", 73, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            int got = 1000 + S_object_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
            Check("static", 74, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int got = 1000 + S_array_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
            Check("static", 75, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + S_struct_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("static", 76, exp, got);
        }
        {
            int a0 = VI(0);
            long a1 = VL(1);
            uint a2 = VU(2);
            ulong a3 = VQ(3);
            AmBox a4 = VO(4);
            int[] a5 = VA(5);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + S_mixed_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("static", 77, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int a7 = VI(7);
            int got = 1000 + S_int_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
            Check("static", 80, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            long a7 = VL(7);
            int got = 1000 + S_long_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("static", 81, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            uint a7 = VU(7);
            int got = 1000 + S_uint_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
            Check("static", 82, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            ulong a7 = VQ(7);
            int got = 1000 + S_ulong_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
            Check("static", 83, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            AmBox a7 = VO(7);
            int got = 1000 + S_object_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
            Check("static", 84, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int[] a7 = VA(7);
            int got = 1000 + S_array_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
            Check("static", 85, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            AmPair a7;
            a7.A = VL(7);
            a7.B = ~VL(16);
            int got = 1000 + S_struct_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
            Check("static", 86, exp, got);
        }
        {
            long a0 = VL(0);
            uint a1 = VU(1);
            ulong a2 = VQ(2);
            AmBox a3 = VO(3);
            int[] a4 = VA(4);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int a6 = VI(6);
            long a7 = VL(7);
            int got = 1000 + S_mixed_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 7 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("static", 87, exp, got);
        }
    }

    private static void RunInstance()
    {
        AmInst inst = new AmInst();
        inst.Seed = 11;
        {
            int got = 1000 + inst.M_0();
            int exp = 1000 + 11 + 0;
            Check("instance", 0, exp, got);
        }
        {
            int a0 = VI(0);
            int got = 1000 + inst.M_int_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3;
            Check("instance", 10, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + inst.M_long_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3;
            Check("instance", 11, exp, got);
        }
        {
            uint a0 = VU(0);
            int got = 1000 + inst.M_uint_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3;
            Check("instance", 12, exp, got);
        }
        {
            ulong a0 = VQ(0);
            int got = 1000 + inst.M_ulong_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3;
            Check("instance", 13, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int got = 1000 + inst.M_object_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3;
            Check("instance", 14, exp, got);
        }
        {
            int[] a0 = VA(0);
            int got = 1000 + inst.M_array_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3;
            Check("instance", 15, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int got = 1000 + inst.M_struct_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3;
            Check("instance", 16, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + inst.M_mixed_1(a0);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3;
            Check("instance", 17, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int got = 1000 + inst.M_int_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
            Check("instance", 20, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            int got = 1000 + inst.M_long_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
            Check("instance", 21, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            int got = 1000 + inst.M_uint_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
            Check("instance", 22, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            int got = 1000 + inst.M_ulong_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("instance", 23, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            int got = 1000 + inst.M_object_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
            Check("instance", 24, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int got = 1000 + inst.M_array_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
            Check("instance", 25, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int got = 1000 + inst.M_struct_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
            Check("instance", 26, exp, got);
        }
        {
            uint a0 = VU(0);
            ulong a1 = VQ(1);
            int got = 1000 + inst.M_mixed_2(a0, a1);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("instance", 27, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int got = 1000 + inst.M_int_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
            Check("instance", 30, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            int got = 1000 + inst.M_long_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
            Check("instance", 31, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            int got = 1000 + inst.M_uint_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
            Check("instance", 32, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            int got = 1000 + inst.M_ulong_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
            Check("instance", 33, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            int got = 1000 + inst.M_object_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
            Check("instance", 34, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int got = 1000 + inst.M_array_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("instance", 35, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int got = 1000 + inst.M_struct_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
            Check("instance", 36, exp, got);
        }
        {
            ulong a0 = VQ(0);
            AmBox a1 = VO(1);
            int[] a2 = VA(2);
            int got = 1000 + inst.M_mixed_3(a0, a1, a2);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("instance", 37, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int got = 1000 + inst.M_int_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("instance", 40, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            int got = 1000 + inst.M_long_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
            Check("instance", 41, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            int got = 1000 + inst.M_uint_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
            Check("instance", 42, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            int got = 1000 + inst.M_ulong_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
            Check("instance", 43, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            int got = 1000 + inst.M_object_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
            Check("instance", 44, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int got = 1000 + inst.M_array_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
            Check("instance", 45, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            int got = 1000 + inst.M_struct_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
            Check("instance", 46, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int[] a1 = VA(1);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int a3 = VI(3);
            int got = 1000 + inst.M_mixed_4(a0, a1, a2, a3);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("instance", 47, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int got = 1000 + inst.M_int_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
            Check("instance", 50, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            int got = 1000 + inst.M_long_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
            Check("instance", 51, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            int got = 1000 + inst.M_uint_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("instance", 52, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            int got = 1000 + inst.M_ulong_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
            Check("instance", 53, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            int got = 1000 + inst.M_object_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
            Check("instance", 54, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int got = 1000 + inst.M_array_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
            Check("instance", 55, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            int got = 1000 + inst.M_struct_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
            Check("instance", 56, exp, got);
        }
        {
            int[] a0 = VA(0);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int a2 = VI(2);
            long a3 = VL(3);
            uint a4 = VU(4);
            int got = 1000 + inst.M_mixed_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("instance", 57, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int got = 1000 + inst.M_int_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
            Check("instance", 60, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            int got = 1000 + inst.M_long_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
            Check("instance", 61, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            int got = 1000 + inst.M_uint_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
            Check("instance", 62, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            int got = 1000 + inst.M_ulong_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
            Check("instance", 63, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            int got = 1000 + inst.M_object_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("instance", 64, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int got = 1000 + inst.M_array_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
            Check("instance", 65, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int got = 1000 + inst.M_struct_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
            Check("instance", 66, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int a1 = VI(1);
            long a2 = VL(2);
            uint a3 = VU(3);
            ulong a4 = VQ(4);
            AmBox a5 = VO(5);
            int got = 1000 + inst.M_mixed_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("instance", 67, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int got = 1000 + inst.M_int_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
            Check("instance", 70, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            int got = 1000 + inst.M_long_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
            Check("instance", 71, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            int got = 1000 + inst.M_uint_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
            Check("instance", 72, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            int got = 1000 + inst.M_ulong_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
            Check("instance", 73, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            int got = 1000 + inst.M_object_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
            Check("instance", 74, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int got = 1000 + inst.M_array_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
            Check("instance", 75, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + inst.M_struct_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("instance", 76, exp, got);
        }
        {
            int a0 = VI(0);
            long a1 = VL(1);
            uint a2 = VU(2);
            ulong a3 = VQ(3);
            AmBox a4 = VO(4);
            int[] a5 = VA(5);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + inst.M_mixed_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("instance", 77, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int a7 = VI(7);
            int got = 1000 + inst.M_int_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
            Check("instance", 80, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            long a7 = VL(7);
            int got = 1000 + inst.M_long_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("instance", 81, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            uint a7 = VU(7);
            int got = 1000 + inst.M_uint_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
            Check("instance", 82, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            ulong a7 = VQ(7);
            int got = 1000 + inst.M_ulong_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
            Check("instance", 83, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            AmBox a7 = VO(7);
            int got = 1000 + inst.M_object_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
            Check("instance", 84, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int[] a7 = VA(7);
            int got = 1000 + inst.M_array_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
            Check("instance", 85, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            AmPair a7;
            a7.A = VL(7);
            a7.B = ~VL(16);
            int got = 1000 + inst.M_struct_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
            Check("instance", 86, exp, got);
        }
        {
            long a0 = VL(0);
            uint a1 = VU(1);
            ulong a2 = VQ(2);
            AmBox a3 = VO(3);
            int[] a4 = VA(4);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int a6 = VI(6);
            long a7 = VL(7);
            int got = 1000 + inst.M_mixed_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 11 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("instance", 87, exp, got);
        }
    }

    private static AmVBase MakeV()
    {
        return new AmVImpl();
    }

    private static void RunVirtual()
    {
        AmVBase vb = MakeV();
        {
            int got = 1000 + vb.V_0();
            int exp = 1000 + 13 + 0;
            Check("virtual", 0, exp, got);
        }
        {
            int a0 = VI(0);
            int got = 1000 + vb.V_int_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3;
            Check("virtual", 10, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + vb.V_long_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3;
            Check("virtual", 11, exp, got);
        }
        {
            uint a0 = VU(0);
            int got = 1000 + vb.V_uint_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3;
            Check("virtual", 12, exp, got);
        }
        {
            ulong a0 = VQ(0);
            int got = 1000 + vb.V_ulong_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3;
            Check("virtual", 13, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int got = 1000 + vb.V_object_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3;
            Check("virtual", 14, exp, got);
        }
        {
            int[] a0 = VA(0);
            int got = 1000 + vb.V_array_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3;
            Check("virtual", 15, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int got = 1000 + vb.V_struct_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3;
            Check("virtual", 16, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + vb.V_mixed_1(a0);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3;
            Check("virtual", 17, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int got = 1000 + vb.V_int_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
            Check("virtual", 20, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            int got = 1000 + vb.V_long_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
            Check("virtual", 21, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            int got = 1000 + vb.V_uint_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
            Check("virtual", 22, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            int got = 1000 + vb.V_ulong_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("virtual", 23, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            int got = 1000 + vb.V_object_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
            Check("virtual", 24, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int got = 1000 + vb.V_array_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
            Check("virtual", 25, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int got = 1000 + vb.V_struct_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
            Check("virtual", 26, exp, got);
        }
        {
            uint a0 = VU(0);
            ulong a1 = VQ(1);
            int got = 1000 + vb.V_mixed_2(a0, a1);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("virtual", 27, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int got = 1000 + vb.V_int_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
            Check("virtual", 30, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            int got = 1000 + vb.V_long_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
            Check("virtual", 31, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            int got = 1000 + vb.V_uint_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
            Check("virtual", 32, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            int got = 1000 + vb.V_ulong_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
            Check("virtual", 33, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            int got = 1000 + vb.V_object_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
            Check("virtual", 34, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int got = 1000 + vb.V_array_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("virtual", 35, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int got = 1000 + vb.V_struct_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
            Check("virtual", 36, exp, got);
        }
        {
            ulong a0 = VQ(0);
            AmBox a1 = VO(1);
            int[] a2 = VA(2);
            int got = 1000 + vb.V_mixed_3(a0, a1, a2);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("virtual", 37, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int got = 1000 + vb.V_int_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("virtual", 40, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            int got = 1000 + vb.V_long_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
            Check("virtual", 41, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            int got = 1000 + vb.V_uint_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
            Check("virtual", 42, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            int got = 1000 + vb.V_ulong_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
            Check("virtual", 43, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            int got = 1000 + vb.V_object_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
            Check("virtual", 44, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int got = 1000 + vb.V_array_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
            Check("virtual", 45, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            int got = 1000 + vb.V_struct_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
            Check("virtual", 46, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int[] a1 = VA(1);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int a3 = VI(3);
            int got = 1000 + vb.V_mixed_4(a0, a1, a2, a3);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("virtual", 47, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int got = 1000 + vb.V_int_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
            Check("virtual", 50, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            int got = 1000 + vb.V_long_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
            Check("virtual", 51, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            int got = 1000 + vb.V_uint_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("virtual", 52, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            int got = 1000 + vb.V_ulong_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
            Check("virtual", 53, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            int got = 1000 + vb.V_object_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
            Check("virtual", 54, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int got = 1000 + vb.V_array_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
            Check("virtual", 55, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            int got = 1000 + vb.V_struct_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
            Check("virtual", 56, exp, got);
        }
        {
            int[] a0 = VA(0);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int a2 = VI(2);
            long a3 = VL(3);
            uint a4 = VU(4);
            int got = 1000 + vb.V_mixed_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("virtual", 57, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int got = 1000 + vb.V_int_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
            Check("virtual", 60, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            int got = 1000 + vb.V_long_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
            Check("virtual", 61, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            int got = 1000 + vb.V_uint_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
            Check("virtual", 62, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            int got = 1000 + vb.V_ulong_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
            Check("virtual", 63, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            int got = 1000 + vb.V_object_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("virtual", 64, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int got = 1000 + vb.V_array_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
            Check("virtual", 65, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int got = 1000 + vb.V_struct_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
            Check("virtual", 66, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int a1 = VI(1);
            long a2 = VL(2);
            uint a3 = VU(3);
            ulong a4 = VQ(4);
            AmBox a5 = VO(5);
            int got = 1000 + vb.V_mixed_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("virtual", 67, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int got = 1000 + vb.V_int_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
            Check("virtual", 70, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            int got = 1000 + vb.V_long_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
            Check("virtual", 71, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            int got = 1000 + vb.V_uint_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
            Check("virtual", 72, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            int got = 1000 + vb.V_ulong_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
            Check("virtual", 73, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            int got = 1000 + vb.V_object_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
            Check("virtual", 74, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int got = 1000 + vb.V_array_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
            Check("virtual", 75, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + vb.V_struct_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("virtual", 76, exp, got);
        }
        {
            int a0 = VI(0);
            long a1 = VL(1);
            uint a2 = VU(2);
            ulong a3 = VQ(3);
            AmBox a4 = VO(4);
            int[] a5 = VA(5);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + vb.V_mixed_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("virtual", 77, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int a7 = VI(7);
            int got = 1000 + vb.V_int_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
            Check("virtual", 80, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            long a7 = VL(7);
            int got = 1000 + vb.V_long_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("virtual", 81, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            uint a7 = VU(7);
            int got = 1000 + vb.V_uint_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
            Check("virtual", 82, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            ulong a7 = VQ(7);
            int got = 1000 + vb.V_ulong_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
            Check("virtual", 83, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            AmBox a7 = VO(7);
            int got = 1000 + vb.V_object_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
            Check("virtual", 84, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int[] a7 = VA(7);
            int got = 1000 + vb.V_array_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
            Check("virtual", 85, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            AmPair a7;
            a7.A = VL(7);
            a7.B = ~VL(16);
            int got = 1000 + vb.V_struct_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
            Check("virtual", 86, exp, got);
        }
        {
            long a0 = VL(0);
            uint a1 = VU(1);
            ulong a2 = VQ(2);
            AmBox a3 = VO(3);
            int[] a4 = VA(4);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int a6 = VI(6);
            long a7 = VL(7);
            int got = 1000 + vb.V_mixed_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 13 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("virtual", 87, exp, got);
        }
    }

    private static void RunCtor()
    {
        {
            int got = 1000 + Ctor_0();
            int exp = 1000 + 17 + 0;
            Check("constructor", 0, exp, got);
        }
        {
            int a0 = VI(0);
            int got = 1000 + Ctor_int_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3;
            Check("constructor", 10, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + Ctor_long_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3;
            Check("constructor", 11, exp, got);
        }
        {
            uint a0 = VU(0);
            int got = 1000 + Ctor_uint_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3;
            Check("constructor", 12, exp, got);
        }
        {
            ulong a0 = VQ(0);
            int got = 1000 + Ctor_ulong_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3;
            Check("constructor", 13, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int got = 1000 + Ctor_object_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3;
            Check("constructor", 14, exp, got);
        }
        {
            int[] a0 = VA(0);
            int got = 1000 + Ctor_array_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3;
            Check("constructor", 15, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int got = 1000 + Ctor_struct_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3;
            Check("constructor", 16, exp, got);
        }
        {
            long a0 = VL(0);
            int got = 1000 + Ctor_mixed_1(a0);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3;
            Check("constructor", 17, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int got = 1000 + Ctor_int_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5;
            Check("constructor", 20, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            int got = 1000 + Ctor_long_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5;
            Check("constructor", 21, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            int got = 1000 + Ctor_uint_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5;
            Check("constructor", 22, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            int got = 1000 + Ctor_ulong_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("constructor", 23, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            int got = 1000 + Ctor_object_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5;
            Check("constructor", 24, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int got = 1000 + Ctor_array_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5;
            Check("constructor", 25, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int got = 1000 + Ctor_struct_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5;
            Check("constructor", 26, exp, got);
        }
        {
            uint a0 = VU(0);
            ulong a1 = VQ(1);
            int got = 1000 + Ctor_mixed_2(a0, a1);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("constructor", 27, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int got = 1000 + Ctor_int_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
            Check("constructor", 30, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            int got = 1000 + Ctor_long_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
            Check("constructor", 31, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            int got = 1000 + Ctor_uint_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
            Check("constructor", 32, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            int got = 1000 + Ctor_ulong_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
            Check("constructor", 33, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            int got = 1000 + Ctor_object_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
            Check("constructor", 34, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int got = 1000 + Ctor_array_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("constructor", 35, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int got = 1000 + Ctor_struct_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
            Check("constructor", 36, exp, got);
        }
        {
            ulong a0 = VQ(0);
            AmBox a1 = VO(1);
            int[] a2 = VA(2);
            int got = 1000 + Ctor_mixed_3(a0, a1, a2);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("constructor", 37, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int got = 1000 + Ctor_int_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("constructor", 40, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            int got = 1000 + Ctor_long_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9;
            Check("constructor", 41, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            int got = 1000 + Ctor_uint_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9;
            Check("constructor", 42, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            int got = 1000 + Ctor_ulong_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9;
            Check("constructor", 43, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            int got = 1000 + Ctor_object_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9;
            Check("constructor", 44, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int got = 1000 + Ctor_array_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9;
            Check("constructor", 45, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            int got = 1000 + Ctor_struct_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9;
            Check("constructor", 46, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int[] a1 = VA(1);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int a3 = VI(3);
            int got = 1000 + Ctor_mixed_4(a0, a1, a2, a3);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("constructor", 47, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int got = 1000 + Ctor_int_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11;
            Check("constructor", 50, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            int got = 1000 + Ctor_long_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11;
            Check("constructor", 51, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            int got = 1000 + Ctor_uint_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("constructor", 52, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            int got = 1000 + Ctor_ulong_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11;
            Check("constructor", 53, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            int got = 1000 + Ctor_object_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11;
            Check("constructor", 54, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int got = 1000 + Ctor_array_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11;
            Check("constructor", 55, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            int got = 1000 + Ctor_struct_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11;
            Check("constructor", 56, exp, got);
        }
        {
            int[] a0 = VA(0);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int a2 = VI(2);
            long a3 = VL(3);
            uint a4 = VU(4);
            int got = 1000 + Ctor_mixed_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("constructor", 57, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int got = 1000 + Ctor_int_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13;
            Check("constructor", 60, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            int got = 1000 + Ctor_long_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13;
            Check("constructor", 61, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            int got = 1000 + Ctor_uint_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13;
            Check("constructor", 62, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            int got = 1000 + Ctor_ulong_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13;
            Check("constructor", 63, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            int got = 1000 + Ctor_object_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("constructor", 64, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int got = 1000 + Ctor_array_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13;
            Check("constructor", 65, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int got = 1000 + Ctor_struct_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13;
            Check("constructor", 66, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int a1 = VI(1);
            long a2 = VL(2);
            uint a3 = VU(3);
            ulong a4 = VQ(4);
            AmBox a5 = VO(5);
            int got = 1000 + Ctor_mixed_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("constructor", 67, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int got = 1000 + Ctor_int_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15;
            Check("constructor", 70, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            int got = 1000 + Ctor_long_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15;
            Check("constructor", 71, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            int got = 1000 + Ctor_uint_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15;
            Check("constructor", 72, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            int got = 1000 + Ctor_ulong_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15;
            Check("constructor", 73, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            int got = 1000 + Ctor_object_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15;
            Check("constructor", 74, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int got = 1000 + Ctor_array_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15;
            Check("constructor", 75, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + Ctor_struct_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("constructor", 76, exp, got);
        }
        {
            int a0 = VI(0);
            long a1 = VL(1);
            uint a2 = VU(2);
            ulong a3 = VQ(3);
            AmBox a4 = VO(4);
            int[] a5 = VA(5);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            int got = 1000 + Ctor_mixed_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("constructor", 77, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int a7 = VI(7);
            int got = 1000 + Ctor_int_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FI(a3) * 9 + AbiMatrixTest.FI(a4) * 11 + AbiMatrixTest.FI(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FI(a7) * 17;
            Check("constructor", 80, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            long a7 = VL(7);
            int got = 1000 + Ctor_long_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FL(a4) * 11 + AbiMatrixTest.FL(a5) * 13 + AbiMatrixTest.FL(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("constructor", 81, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            uint a7 = VU(7);
            int got = 1000 + Ctor_uint_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FU(a4) * 11 + AbiMatrixTest.FU(a5) * 13 + AbiMatrixTest.FU(a6) * 15 + AbiMatrixTest.FU(a7) * 17;
            Check("constructor", 82, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            ulong a7 = VQ(7);
            int got = 1000 + Ctor_ulong_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FQ(a5) * 13 + AbiMatrixTest.FQ(a6) * 15 + AbiMatrixTest.FQ(a7) * 17;
            Check("constructor", 83, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            AmBox a7 = VO(7);
            int got = 1000 + Ctor_object_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FO(a5) * 13 + AbiMatrixTest.FO(a6) * 15 + AbiMatrixTest.FO(a7) * 17;
            Check("constructor", 84, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int[] a7 = VA(7);
            int got = 1000 + Ctor_array_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7 + AbiMatrixTest.FA(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FA(a6) * 15 + AbiMatrixTest.FA(a7) * 17;
            Check("constructor", 85, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            AmPair a7;
            a7.A = VL(7);
            a7.B = ~VL(16);
            int got = 1000 + Ctor_struct_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FS(a3) * 9 + AbiMatrixTest.FS(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FS(a6) * 15 + AbiMatrixTest.FS(a7) * 17;
            Check("constructor", 86, exp, got);
        }
        {
            long a0 = VL(0);
            uint a1 = VU(1);
            ulong a2 = VQ(2);
            AmBox a3 = VO(3);
            int[] a4 = VA(4);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int a6 = VI(6);
            long a7 = VL(7);
            int got = 1000 + Ctor_mixed_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 17 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("constructor", 87, exp, got);
        }
    }

    private static int Ctor_0()
    {
        AmC_0 c = new AmC_0();
        return c.R;
    }
    private static int Ctor_int_1(int a0)
    {
        AmC_int_1 c = new AmC_int_1(a0);
        return c.R;
    }
    private static int Ctor_long_1(long a0)
    {
        AmC_long_1 c = new AmC_long_1(a0);
        return c.R;
    }
    private static int Ctor_uint_1(uint a0)
    {
        AmC_uint_1 c = new AmC_uint_1(a0);
        return c.R;
    }
    private static int Ctor_ulong_1(ulong a0)
    {
        AmC_ulong_1 c = new AmC_ulong_1(a0);
        return c.R;
    }
    private static int Ctor_object_1(AmBox a0)
    {
        AmC_object_1 c = new AmC_object_1(a0);
        return c.R;
    }
    private static int Ctor_array_1(int[] a0)
    {
        AmC_array_1 c = new AmC_array_1(a0);
        return c.R;
    }
    private static int Ctor_struct_1(AmPair a0)
    {
        AmC_struct_1 c = new AmC_struct_1(a0);
        return c.R;
    }
    private static int Ctor_mixed_1(long a0)
    {
        AmC_mixed_1 c = new AmC_mixed_1(a0);
        return c.R;
    }
    private static int Ctor_int_2(int a0, int a1)
    {
        AmC_int_2 c = new AmC_int_2(a0, a1);
        return c.R;
    }
    private static int Ctor_long_2(long a0, long a1)
    {
        AmC_long_2 c = new AmC_long_2(a0, a1);
        return c.R;
    }
    private static int Ctor_uint_2(uint a0, uint a1)
    {
        AmC_uint_2 c = new AmC_uint_2(a0, a1);
        return c.R;
    }
    private static int Ctor_ulong_2(ulong a0, ulong a1)
    {
        AmC_ulong_2 c = new AmC_ulong_2(a0, a1);
        return c.R;
    }
    private static int Ctor_object_2(AmBox a0, AmBox a1)
    {
        AmC_object_2 c = new AmC_object_2(a0, a1);
        return c.R;
    }
    private static int Ctor_array_2(int[] a0, int[] a1)
    {
        AmC_array_2 c = new AmC_array_2(a0, a1);
        return c.R;
    }
    private static int Ctor_struct_2(AmPair a0, AmPair a1)
    {
        AmC_struct_2 c = new AmC_struct_2(a0, a1);
        return c.R;
    }
    private static int Ctor_mixed_2(uint a0, ulong a1)
    {
        AmC_mixed_2 c = new AmC_mixed_2(a0, a1);
        return c.R;
    }
    private static int Ctor_int_3(int a0, int a1, int a2)
    {
        AmC_int_3 c = new AmC_int_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_long_3(long a0, long a1, long a2)
    {
        AmC_long_3 c = new AmC_long_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_uint_3(uint a0, uint a1, uint a2)
    {
        AmC_uint_3 c = new AmC_uint_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_ulong_3(ulong a0, ulong a1, ulong a2)
    {
        AmC_ulong_3 c = new AmC_ulong_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_object_3(AmBox a0, AmBox a1, AmBox a2)
    {
        AmC_object_3 c = new AmC_object_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_array_3(int[] a0, int[] a1, int[] a2)
    {
        AmC_array_3 c = new AmC_array_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_struct_3(AmPair a0, AmPair a1, AmPair a2)
    {
        AmC_struct_3 c = new AmC_struct_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_mixed_3(ulong a0, AmBox a1, int[] a2)
    {
        AmC_mixed_3 c = new AmC_mixed_3(a0, a1, a2);
        return c.R;
    }
    private static int Ctor_int_4(int a0, int a1, int a2, int a3)
    {
        AmC_int_4 c = new AmC_int_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_long_4(long a0, long a1, long a2, long a3)
    {
        AmC_long_4 c = new AmC_long_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_uint_4(uint a0, uint a1, uint a2, uint a3)
    {
        AmC_uint_4 c = new AmC_uint_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_ulong_4(ulong a0, ulong a1, ulong a2, ulong a3)
    {
        AmC_ulong_4 c = new AmC_ulong_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_object_4(AmBox a0, AmBox a1, AmBox a2, AmBox a3)
    {
        AmC_object_4 c = new AmC_object_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_array_4(int[] a0, int[] a1, int[] a2, int[] a3)
    {
        AmC_array_4 c = new AmC_array_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_struct_4(AmPair a0, AmPair a1, AmPair a2, AmPair a3)
    {
        AmC_struct_4 c = new AmC_struct_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_mixed_4(AmBox a0, int[] a1, AmPair a2, int a3)
    {
        AmC_mixed_4 c = new AmC_mixed_4(a0, a1, a2, a3);
        return c.R;
    }
    private static int Ctor_int_5(int a0, int a1, int a2, int a3, int a4)
    {
        AmC_int_5 c = new AmC_int_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_long_5(long a0, long a1, long a2, long a3, long a4)
    {
        AmC_long_5 c = new AmC_long_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_uint_5(uint a0, uint a1, uint a2, uint a3, uint a4)
    {
        AmC_uint_5 c = new AmC_uint_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_ulong_5(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4)
    {
        AmC_ulong_5 c = new AmC_ulong_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_object_5(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4)
    {
        AmC_object_5 c = new AmC_object_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_array_5(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4)
    {
        AmC_array_5 c = new AmC_array_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_struct_5(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4)
    {
        AmC_struct_5 c = new AmC_struct_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_mixed_5(int[] a0, AmPair a1, int a2, long a3, uint a4)
    {
        AmC_mixed_5 c = new AmC_mixed_5(a0, a1, a2, a3, a4);
        return c.R;
    }
    private static int Ctor_int_6(int a0, int a1, int a2, int a3, int a4, int a5)
    {
        AmC_int_6 c = new AmC_int_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_long_6(long a0, long a1, long a2, long a3, long a4, long a5)
    {
        AmC_long_6 c = new AmC_long_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_uint_6(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5)
    {
        AmC_uint_6 c = new AmC_uint_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_ulong_6(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5)
    {
        AmC_ulong_6 c = new AmC_ulong_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_object_6(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5)
    {
        AmC_object_6 c = new AmC_object_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_array_6(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5)
    {
        AmC_array_6 c = new AmC_array_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_struct_6(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5)
    {
        AmC_struct_6 c = new AmC_struct_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_mixed_6(AmPair a0, int a1, long a2, uint a3, ulong a4, AmBox a5)
    {
        AmC_mixed_6 c = new AmC_mixed_6(a0, a1, a2, a3, a4, a5);
        return c.R;
    }
    private static int Ctor_int_7(int a0, int a1, int a2, int a3, int a4, int a5, int a6)
    {
        AmC_int_7 c = new AmC_int_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_long_7(long a0, long a1, long a2, long a3, long a4, long a5, long a6)
    {
        AmC_long_7 c = new AmC_long_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_uint_7(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6)
    {
        AmC_uint_7 c = new AmC_uint_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_ulong_7(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6)
    {
        AmC_ulong_7 c = new AmC_ulong_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_object_7(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6)
    {
        AmC_object_7 c = new AmC_object_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_array_7(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6)
    {
        AmC_array_7 c = new AmC_array_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_struct_7(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6)
    {
        AmC_struct_7 c = new AmC_struct_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_mixed_7(int a0, long a1, uint a2, ulong a3, AmBox a4, int[] a5, AmPair a6)
    {
        AmC_mixed_7 c = new AmC_mixed_7(a0, a1, a2, a3, a4, a5, a6);
        return c.R;
    }
    private static int Ctor_int_8(int a0, int a1, int a2, int a3, int a4, int a5, int a6, int a7)
    {
        AmC_int_8 c = new AmC_int_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }
    private static int Ctor_long_8(long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7)
    {
        AmC_long_8 c = new AmC_long_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }
    private static int Ctor_uint_8(uint a0, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6, uint a7)
    {
        AmC_uint_8 c = new AmC_uint_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }
    private static int Ctor_ulong_8(ulong a0, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5, ulong a6, ulong a7)
    {
        AmC_ulong_8 c = new AmC_ulong_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }
    private static int Ctor_object_8(AmBox a0, AmBox a1, AmBox a2, AmBox a3, AmBox a4, AmBox a5, AmBox a6, AmBox a7)
    {
        AmC_object_8 c = new AmC_object_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }
    private static int Ctor_array_8(int[] a0, int[] a1, int[] a2, int[] a3, int[] a4, int[] a5, int[] a6, int[] a7)
    {
        AmC_array_8 c = new AmC_array_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }
    private static int Ctor_struct_8(AmPair a0, AmPair a1, AmPair a2, AmPair a3, AmPair a4, AmPair a5, AmPair a6, AmPair a7)
    {
        AmC_struct_8 c = new AmC_struct_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }
    private static int Ctor_mixed_8(long a0, uint a1, ulong a2, AmBox a3, int[] a4, AmPair a5, int a6, long a7)
    {
        AmC_mixed_8 c = new AmC_mixed_8(a0, a1, a2, a3, a4, a5, a6, a7);
        return c.R;
    }

    private static void RunRecursive()
    {
        {
            recLeft = 3;
            int got = 1000 + Rc_0();
            int exp = 1000 + 3 + 0;
            Check("recursive", 0, exp, got);
        }
        {
            int a0 = VI(0);
            recLeft = 3;
            int got = 1000 + Rc_int_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a0) * 3;
            Check("recursive", 10, exp, got);
        }
        {
            long a0 = VL(0);
            recLeft = 3;
            int got = 1000 + Rc_long_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a0) * 3;
            Check("recursive", 11, exp, got);
        }
        {
            uint a0 = VU(0);
            recLeft = 3;
            int got = 1000 + Rc_uint_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a0) * 3;
            Check("recursive", 12, exp, got);
        }
        {
            ulong a0 = VQ(0);
            recLeft = 3;
            int got = 1000 + Rc_ulong_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a0) * 3;
            Check("recursive", 13, exp, got);
        }
        {
            AmBox a0 = VO(0);
            recLeft = 3;
            int got = 1000 + Rc_object_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a0) * 3;
            Check("recursive", 14, exp, got);
        }
        {
            int[] a0 = VA(0);
            recLeft = 3;
            int got = 1000 + Rc_array_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a0) * 3;
            Check("recursive", 15, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            recLeft = 3;
            int got = 1000 + Rc_struct_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a0) * 3;
            Check("recursive", 16, exp, got);
        }
        {
            long a0 = VL(0);
            recLeft = 3;
            int got = 1000 + Rc_mixed_1(a0);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a0) * 3;
            Check("recursive", 17, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            recLeft = 3;
            int got = 1000 + Rc_int_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a1) * 3 + AbiMatrixTest.FI(a0) * 5;
            Check("recursive", 20, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            recLeft = 3;
            int got = 1000 + Rc_long_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a1) * 3 + AbiMatrixTest.FL(a0) * 5;
            Check("recursive", 21, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            recLeft = 3;
            int got = 1000 + Rc_uint_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a1) * 3 + AbiMatrixTest.FU(a0) * 5;
            Check("recursive", 22, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            recLeft = 3;
            int got = 1000 + Rc_ulong_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a1) * 3 + AbiMatrixTest.FQ(a0) * 5;
            Check("recursive", 23, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            recLeft = 3;
            int got = 1000 + Rc_object_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a1) * 3 + AbiMatrixTest.FO(a0) * 5;
            Check("recursive", 24, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            recLeft = 3;
            int got = 1000 + Rc_array_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a1) * 3 + AbiMatrixTest.FA(a0) * 5;
            Check("recursive", 25, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            recLeft = 3;
            int got = 1000 + Rc_struct_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a1) * 3 + AbiMatrixTest.FS(a0) * 5;
            Check("recursive", 26, exp, got);
        }
        {
            uint a0 = VU(0);
            ulong a1 = VQ(1);
            recLeft = 3;
            int got = 1000 + Rc_mixed_2(a0, a1);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FQ(a1) * 5;
            Check("recursive", 27, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            recLeft = 3;
            int got = 1000 + Rc_int_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FI(a2) * 7;
            Check("recursive", 30, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            recLeft = 3;
            int got = 1000 + Rc_long_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FL(a2) * 7;
            Check("recursive", 31, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            recLeft = 3;
            int got = 1000 + Rc_uint_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FU(a2) * 7;
            Check("recursive", 32, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            recLeft = 3;
            int got = 1000 + Rc_ulong_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FQ(a1) * 5 + AbiMatrixTest.FQ(a2) * 7;
            Check("recursive", 33, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            recLeft = 3;
            int got = 1000 + Rc_object_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FO(a2) * 7;
            Check("recursive", 34, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            recLeft = 3;
            int got = 1000 + Rc_array_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("recursive", 35, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            recLeft = 3;
            int got = 1000 + Rc_struct_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FS(a2) * 7;
            Check("recursive", 36, exp, got);
        }
        {
            ulong a0 = VQ(0);
            AmBox a1 = VO(1);
            int[] a2 = VA(2);
            recLeft = 3;
            int got = 1000 + Rc_mixed_3(a0, a1, a2);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a0) * 3 + AbiMatrixTest.FO(a1) * 5 + AbiMatrixTest.FA(a2) * 7;
            Check("recursive", 37, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            recLeft = 3;
            int got = 1000 + Rc_int_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a3) * 3 + AbiMatrixTest.FI(a0) * 5 + AbiMatrixTest.FI(a1) * 7 + AbiMatrixTest.FI(a2) * 9;
            Check("recursive", 40, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            recLeft = 3;
            int got = 1000 + Rc_long_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a3) * 3 + AbiMatrixTest.FL(a0) * 5 + AbiMatrixTest.FL(a1) * 7 + AbiMatrixTest.FL(a2) * 9;
            Check("recursive", 41, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            recLeft = 3;
            int got = 1000 + Rc_uint_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a3) * 3 + AbiMatrixTest.FU(a0) * 5 + AbiMatrixTest.FU(a1) * 7 + AbiMatrixTest.FU(a2) * 9;
            Check("recursive", 42, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            recLeft = 3;
            int got = 1000 + Rc_ulong_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a3) * 3 + AbiMatrixTest.FQ(a0) * 5 + AbiMatrixTest.FQ(a1) * 7 + AbiMatrixTest.FQ(a2) * 9;
            Check("recursive", 43, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            recLeft = 3;
            int got = 1000 + Rc_object_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a3) * 3 + AbiMatrixTest.FO(a0) * 5 + AbiMatrixTest.FO(a1) * 7 + AbiMatrixTest.FO(a2) * 9;
            Check("recursive", 44, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            recLeft = 3;
            int got = 1000 + Rc_array_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a3) * 3 + AbiMatrixTest.FA(a0) * 5 + AbiMatrixTest.FA(a1) * 7 + AbiMatrixTest.FA(a2) * 9;
            Check("recursive", 45, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            recLeft = 3;
            int got = 1000 + Rc_struct_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a3) * 3 + AbiMatrixTest.FS(a0) * 5 + AbiMatrixTest.FS(a1) * 7 + AbiMatrixTest.FS(a2) * 9;
            Check("recursive", 46, exp, got);
        }
        {
            AmBox a0 = VO(0);
            int[] a1 = VA(1);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            int a3 = VI(3);
            recLeft = 3;
            int got = 1000 + Rc_mixed_4(a0, a1, a2, a3);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a0) * 3 + AbiMatrixTest.FA(a1) * 5 + AbiMatrixTest.FS(a2) * 7 + AbiMatrixTest.FI(a3) * 9;
            Check("recursive", 47, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            recLeft = 3;
            int got = 1000 + Rc_int_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a3) * 3 + AbiMatrixTest.FI(a4) * 5 + AbiMatrixTest.FI(a0) * 7 + AbiMatrixTest.FI(a1) * 9 + AbiMatrixTest.FI(a2) * 11;
            Check("recursive", 50, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            recLeft = 3;
            int got = 1000 + Rc_long_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a3) * 3 + AbiMatrixTest.FL(a4) * 5 + AbiMatrixTest.FL(a0) * 7 + AbiMatrixTest.FL(a1) * 9 + AbiMatrixTest.FL(a2) * 11;
            Check("recursive", 51, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            recLeft = 3;
            int got = 1000 + Rc_uint_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a3) * 3 + AbiMatrixTest.FU(a4) * 5 + AbiMatrixTest.FU(a0) * 7 + AbiMatrixTest.FU(a1) * 9 + AbiMatrixTest.FU(a2) * 11;
            Check("recursive", 52, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            recLeft = 3;
            int got = 1000 + Rc_ulong_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a3) * 3 + AbiMatrixTest.FQ(a4) * 5 + AbiMatrixTest.FQ(a0) * 7 + AbiMatrixTest.FQ(a1) * 9 + AbiMatrixTest.FQ(a2) * 11;
            Check("recursive", 53, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            recLeft = 3;
            int got = 1000 + Rc_object_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a3) * 3 + AbiMatrixTest.FO(a4) * 5 + AbiMatrixTest.FO(a0) * 7 + AbiMatrixTest.FO(a1) * 9 + AbiMatrixTest.FO(a2) * 11;
            Check("recursive", 54, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            recLeft = 3;
            int got = 1000 + Rc_array_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a3) * 3 + AbiMatrixTest.FA(a4) * 5 + AbiMatrixTest.FA(a0) * 7 + AbiMatrixTest.FA(a1) * 9 + AbiMatrixTest.FA(a2) * 11;
            Check("recursive", 55, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            recLeft = 3;
            int got = 1000 + Rc_struct_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a3) * 3 + AbiMatrixTest.FS(a4) * 5 + AbiMatrixTest.FS(a0) * 7 + AbiMatrixTest.FS(a1) * 9 + AbiMatrixTest.FS(a2) * 11;
            Check("recursive", 56, exp, got);
        }
        {
            int[] a0 = VA(0);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            int a2 = VI(2);
            long a3 = VL(3);
            uint a4 = VU(4);
            recLeft = 3;
            int got = 1000 + Rc_mixed_5(a0, a1, a2, a3, a4);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a0) * 3 + AbiMatrixTest.FS(a1) * 5 + AbiMatrixTest.FI(a2) * 7 + AbiMatrixTest.FL(a3) * 9 + AbiMatrixTest.FU(a4) * 11;
            Check("recursive", 57, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            recLeft = 3;
            int got = 1000 + Rc_int_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a3) * 3 + AbiMatrixTest.FI(a4) * 5 + AbiMatrixTest.FI(a5) * 7 + AbiMatrixTest.FI(a0) * 9 + AbiMatrixTest.FI(a1) * 11 + AbiMatrixTest.FI(a2) * 13;
            Check("recursive", 60, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            recLeft = 3;
            int got = 1000 + Rc_long_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a3) * 3 + AbiMatrixTest.FL(a4) * 5 + AbiMatrixTest.FL(a5) * 7 + AbiMatrixTest.FL(a0) * 9 + AbiMatrixTest.FL(a1) * 11 + AbiMatrixTest.FL(a2) * 13;
            Check("recursive", 61, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            recLeft = 3;
            int got = 1000 + Rc_uint_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a3) * 3 + AbiMatrixTest.FU(a4) * 5 + AbiMatrixTest.FU(a5) * 7 + AbiMatrixTest.FU(a0) * 9 + AbiMatrixTest.FU(a1) * 11 + AbiMatrixTest.FU(a2) * 13;
            Check("recursive", 62, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            recLeft = 3;
            int got = 1000 + Rc_ulong_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a3) * 3 + AbiMatrixTest.FQ(a4) * 5 + AbiMatrixTest.FQ(a5) * 7 + AbiMatrixTest.FQ(a0) * 9 + AbiMatrixTest.FQ(a1) * 11 + AbiMatrixTest.FQ(a2) * 13;
            Check("recursive", 63, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            recLeft = 3;
            int got = 1000 + Rc_object_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a3) * 3 + AbiMatrixTest.FO(a4) * 5 + AbiMatrixTest.FO(a5) * 7 + AbiMatrixTest.FO(a0) * 9 + AbiMatrixTest.FO(a1) * 11 + AbiMatrixTest.FO(a2) * 13;
            Check("recursive", 64, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            recLeft = 3;
            int got = 1000 + Rc_array_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a3) * 3 + AbiMatrixTest.FA(a4) * 5 + AbiMatrixTest.FA(a5) * 7 + AbiMatrixTest.FA(a0) * 9 + AbiMatrixTest.FA(a1) * 11 + AbiMatrixTest.FA(a2) * 13;
            Check("recursive", 65, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            recLeft = 3;
            int got = 1000 + Rc_struct_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a3) * 3 + AbiMatrixTest.FS(a4) * 5 + AbiMatrixTest.FS(a5) * 7 + AbiMatrixTest.FS(a0) * 9 + AbiMatrixTest.FS(a1) * 11 + AbiMatrixTest.FS(a2) * 13;
            Check("recursive", 66, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            int a1 = VI(1);
            long a2 = VL(2);
            uint a3 = VU(3);
            ulong a4 = VQ(4);
            AmBox a5 = VO(5);
            recLeft = 3;
            int got = 1000 + Rc_mixed_6(a0, a1, a2, a3, a4, a5);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a0) * 3 + AbiMatrixTest.FI(a1) * 5 + AbiMatrixTest.FL(a2) * 7 + AbiMatrixTest.FU(a3) * 9 + AbiMatrixTest.FQ(a4) * 11 + AbiMatrixTest.FO(a5) * 13;
            Check("recursive", 67, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            recLeft = 3;
            int got = 1000 + Rc_int_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a3) * 3 + AbiMatrixTest.FI(a4) * 5 + AbiMatrixTest.FI(a5) * 7 + AbiMatrixTest.FI(a6) * 9 + AbiMatrixTest.FI(a0) * 11 + AbiMatrixTest.FI(a1) * 13 + AbiMatrixTest.FI(a2) * 15;
            Check("recursive", 70, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            recLeft = 3;
            int got = 1000 + Rc_long_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a3) * 3 + AbiMatrixTest.FL(a4) * 5 + AbiMatrixTest.FL(a5) * 7 + AbiMatrixTest.FL(a6) * 9 + AbiMatrixTest.FL(a0) * 11 + AbiMatrixTest.FL(a1) * 13 + AbiMatrixTest.FL(a2) * 15;
            Check("recursive", 71, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            recLeft = 3;
            int got = 1000 + Rc_uint_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a3) * 3 + AbiMatrixTest.FU(a4) * 5 + AbiMatrixTest.FU(a5) * 7 + AbiMatrixTest.FU(a6) * 9 + AbiMatrixTest.FU(a0) * 11 + AbiMatrixTest.FU(a1) * 13 + AbiMatrixTest.FU(a2) * 15;
            Check("recursive", 72, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            recLeft = 3;
            int got = 1000 + Rc_ulong_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a3) * 3 + AbiMatrixTest.FQ(a4) * 5 + AbiMatrixTest.FQ(a5) * 7 + AbiMatrixTest.FQ(a6) * 9 + AbiMatrixTest.FQ(a0) * 11 + AbiMatrixTest.FQ(a1) * 13 + AbiMatrixTest.FQ(a2) * 15;
            Check("recursive", 73, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            recLeft = 3;
            int got = 1000 + Rc_object_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a3) * 3 + AbiMatrixTest.FO(a4) * 5 + AbiMatrixTest.FO(a5) * 7 + AbiMatrixTest.FO(a6) * 9 + AbiMatrixTest.FO(a0) * 11 + AbiMatrixTest.FO(a1) * 13 + AbiMatrixTest.FO(a2) * 15;
            Check("recursive", 74, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            recLeft = 3;
            int got = 1000 + Rc_array_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a3) * 3 + AbiMatrixTest.FA(a4) * 5 + AbiMatrixTest.FA(a5) * 7 + AbiMatrixTest.FA(a6) * 9 + AbiMatrixTest.FA(a0) * 11 + AbiMatrixTest.FA(a1) * 13 + AbiMatrixTest.FA(a2) * 15;
            Check("recursive", 75, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            recLeft = 3;
            int got = 1000 + Rc_struct_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a3) * 3 + AbiMatrixTest.FS(a4) * 5 + AbiMatrixTest.FS(a5) * 7 + AbiMatrixTest.FS(a6) * 9 + AbiMatrixTest.FS(a0) * 11 + AbiMatrixTest.FS(a1) * 13 + AbiMatrixTest.FS(a2) * 15;
            Check("recursive", 76, exp, got);
        }
        {
            int a0 = VI(0);
            long a1 = VL(1);
            uint a2 = VU(2);
            ulong a3 = VQ(3);
            AmBox a4 = VO(4);
            int[] a5 = VA(5);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            recLeft = 3;
            int got = 1000 + Rc_mixed_7(a0, a1, a2, a3, a4, a5, a6);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a0) * 3 + AbiMatrixTest.FL(a1) * 5 + AbiMatrixTest.FU(a2) * 7 + AbiMatrixTest.FQ(a3) * 9 + AbiMatrixTest.FO(a4) * 11 + AbiMatrixTest.FA(a5) * 13 + AbiMatrixTest.FS(a6) * 15;
            Check("recursive", 77, exp, got);
        }
        {
            int a0 = VI(0);
            int a1 = VI(1);
            int a2 = VI(2);
            int a3 = VI(3);
            int a4 = VI(4);
            int a5 = VI(5);
            int a6 = VI(6);
            int a7 = VI(7);
            recLeft = 3;
            int got = 1000 + Rc_int_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FI(a3) * 3 + AbiMatrixTest.FI(a4) * 5 + AbiMatrixTest.FI(a5) * 7 + AbiMatrixTest.FI(a6) * 9 + AbiMatrixTest.FI(a7) * 11 + AbiMatrixTest.FI(a0) * 13 + AbiMatrixTest.FI(a1) * 15 + AbiMatrixTest.FI(a2) * 17;
            Check("recursive", 80, exp, got);
        }
        {
            long a0 = VL(0);
            long a1 = VL(1);
            long a2 = VL(2);
            long a3 = VL(3);
            long a4 = VL(4);
            long a5 = VL(5);
            long a6 = VL(6);
            long a7 = VL(7);
            recLeft = 3;
            int got = 1000 + Rc_long_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a3) * 3 + AbiMatrixTest.FL(a4) * 5 + AbiMatrixTest.FL(a5) * 7 + AbiMatrixTest.FL(a6) * 9 + AbiMatrixTest.FL(a7) * 11 + AbiMatrixTest.FL(a0) * 13 + AbiMatrixTest.FL(a1) * 15 + AbiMatrixTest.FL(a2) * 17;
            Check("recursive", 81, exp, got);
        }
        {
            uint a0 = VU(0);
            uint a1 = VU(1);
            uint a2 = VU(2);
            uint a3 = VU(3);
            uint a4 = VU(4);
            uint a5 = VU(5);
            uint a6 = VU(6);
            uint a7 = VU(7);
            recLeft = 3;
            int got = 1000 + Rc_uint_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FU(a3) * 3 + AbiMatrixTest.FU(a4) * 5 + AbiMatrixTest.FU(a5) * 7 + AbiMatrixTest.FU(a6) * 9 + AbiMatrixTest.FU(a7) * 11 + AbiMatrixTest.FU(a0) * 13 + AbiMatrixTest.FU(a1) * 15 + AbiMatrixTest.FU(a2) * 17;
            Check("recursive", 82, exp, got);
        }
        {
            ulong a0 = VQ(0);
            ulong a1 = VQ(1);
            ulong a2 = VQ(2);
            ulong a3 = VQ(3);
            ulong a4 = VQ(4);
            ulong a5 = VQ(5);
            ulong a6 = VQ(6);
            ulong a7 = VQ(7);
            recLeft = 3;
            int got = 1000 + Rc_ulong_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FQ(a3) * 3 + AbiMatrixTest.FQ(a4) * 5 + AbiMatrixTest.FQ(a5) * 7 + AbiMatrixTest.FQ(a6) * 9 + AbiMatrixTest.FQ(a7) * 11 + AbiMatrixTest.FQ(a0) * 13 + AbiMatrixTest.FQ(a1) * 15 + AbiMatrixTest.FQ(a2) * 17;
            Check("recursive", 83, exp, got);
        }
        {
            AmBox a0 = VO(0);
            AmBox a1 = VO(1);
            AmBox a2 = VO(2);
            AmBox a3 = VO(3);
            AmBox a4 = VO(4);
            AmBox a5 = VO(5);
            AmBox a6 = VO(6);
            AmBox a7 = VO(7);
            recLeft = 3;
            int got = 1000 + Rc_object_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FO(a3) * 3 + AbiMatrixTest.FO(a4) * 5 + AbiMatrixTest.FO(a5) * 7 + AbiMatrixTest.FO(a6) * 9 + AbiMatrixTest.FO(a7) * 11 + AbiMatrixTest.FO(a0) * 13 + AbiMatrixTest.FO(a1) * 15 + AbiMatrixTest.FO(a2) * 17;
            Check("recursive", 84, exp, got);
        }
        {
            int[] a0 = VA(0);
            int[] a1 = VA(1);
            int[] a2 = VA(2);
            int[] a3 = VA(3);
            int[] a4 = VA(4);
            int[] a5 = VA(5);
            int[] a6 = VA(6);
            int[] a7 = VA(7);
            recLeft = 3;
            int got = 1000 + Rc_array_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FA(a3) * 3 + AbiMatrixTest.FA(a4) * 5 + AbiMatrixTest.FA(a5) * 7 + AbiMatrixTest.FA(a6) * 9 + AbiMatrixTest.FA(a7) * 11 + AbiMatrixTest.FA(a0) * 13 + AbiMatrixTest.FA(a1) * 15 + AbiMatrixTest.FA(a2) * 17;
            Check("recursive", 85, exp, got);
        }
        {
            AmPair a0;
            a0.A = VL(0);
            a0.B = ~VL(9);
            AmPair a1;
            a1.A = VL(1);
            a1.B = ~VL(10);
            AmPair a2;
            a2.A = VL(2);
            a2.B = ~VL(11);
            AmPair a3;
            a3.A = VL(3);
            a3.B = ~VL(12);
            AmPair a4;
            a4.A = VL(4);
            a4.B = ~VL(13);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            AmPair a6;
            a6.A = VL(6);
            a6.B = ~VL(15);
            AmPair a7;
            a7.A = VL(7);
            a7.B = ~VL(16);
            recLeft = 3;
            int got = 1000 + Rc_struct_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FS(a3) * 3 + AbiMatrixTest.FS(a4) * 5 + AbiMatrixTest.FS(a5) * 7 + AbiMatrixTest.FS(a6) * 9 + AbiMatrixTest.FS(a7) * 11 + AbiMatrixTest.FS(a0) * 13 + AbiMatrixTest.FS(a1) * 15 + AbiMatrixTest.FS(a2) * 17;
            Check("recursive", 86, exp, got);
        }
        {
            long a0 = VL(0);
            uint a1 = VU(1);
            ulong a2 = VQ(2);
            AmBox a3 = VO(3);
            int[] a4 = VA(4);
            AmPair a5;
            a5.A = VL(5);
            a5.B = ~VL(14);
            int a6 = VI(6);
            long a7 = VL(7);
            recLeft = 3;
            int got = 1000 + Rc_mixed_8(a0, a1, a2, a3, a4, a5, a6, a7);
            int exp = 1000 + 3 + AbiMatrixTest.FL(a0) * 3 + AbiMatrixTest.FU(a1) * 5 + AbiMatrixTest.FQ(a2) * 7 + AbiMatrixTest.FO(a3) * 9 + AbiMatrixTest.FA(a4) * 11 + AbiMatrixTest.FS(a5) * 13 + AbiMatrixTest.FI(a6) * 15 + AbiMatrixTest.FL(a7) * 17;
            Check("recursive", 87, exp, got);
        }
    }
}
