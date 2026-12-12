namespace M12.CompilerTests;

// A comprehensive, self-checking I64 (long)/U64 (ulong) boundary-value test
// matrix for arithmetic/bitwise/shift/comparison codegen - requested
// directly ("this test is worth more than dozens of manual checks"). Every
// expected value below was computed by a real .NET reference program (NOT
// this compiler - see the generator script, not checked into this repo) and
// embedded as a literal constant; this file performs the SAME computation
// through M12-compiled code and compares. 257 checks total: for each of 9
// I64 boundary values (0, 1, -1, 0x7fffffff, 0x80000000, 0xffffffff,
// 0x100000000, long.MaxValue, long.MinValue) and 5 U64 boundary values (0,
// 1, 0xffffffff, 0x100000000, ulong.MaxValue) - Neg/Not (I64 only for Neg),
// +-*/ % against {1, itself}, == != > >= < <= against {1, itself}, and <<
// >> >>> at shift amounts {0,1,31,32,63}.
//
// Deliberately NOT a full N×N cross product between all 9 (or 5) boundary
// values - partners are limited to {1, itself} for two safety reasons, not
// just to keep this file a reasonable size: (1) real x86 hardware raises a
// #DE (divide error) FAULT, not just a wrong answer, for a divisor of zero
// AND for long.MinValue/-1 specifically (the true quotient, 2^63, doesn't
// fit in a signed 64-bit register) - a full cross product would need to
// carefully exclude both, and (2) {1, itself} already exercises the highest-
// value cases (exact self-division, increment/decrement-adjacent boundary
// crossing like MaxValue+1 wrapping to MinValue) without the combinatorial
// explosion of testing e.g. MaxValue against MinValue against UMax32 etc.
//
// Shared compiler-correctness suite (compiler/CompilerTests.Host/): the same source
// runs on the host CLR - the oracle, compiler/CompilerTests.Host - and, compiled
// by M12AOT, as ring-3 code inside M12 (BIN/CTEST.ELF, `test compiler`).
// Run() returns 1 if every check passed; each failure is reported via CT.
public static class I64Test
{
    public static int Run()
    {
        int pass = 1;

        pass = CheckNegI64(0, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // -(Zero)
        pass = CheckNotI64(1, unchecked((long)0x0000000000000000UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), pass); // ~(Zero)
        pass = CheckAddI64(2, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // Zero + One
        pass = CheckSubI64(3, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), pass); // Zero - One
        pass = CheckMulI64(4, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // Zero * One
        pass = CheckDivI64(5, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // Zero / One
        pass = CheckRemI64(6, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // Zero % One
        pass = CheckCmpI64(7, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000001UL), 50, pass); // Zero vs One
        pass = CheckAddI64(8, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero + ZeroSelf
        pass = CheckSubI64(9, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero - ZeroSelf
        pass = CheckMulI64(10, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero * ZeroSelf
        pass = CheckCmpI64(11, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), 41, pass); // Zero vs ZeroSelf
        pass = CheckShiftI64(12, unchecked((long)0x0000000000000000UL), 0, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero shifts by 0
        pass = CheckShiftI64(13, unchecked((long)0x0000000000000000UL), 1, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero shifts by 1
        pass = CheckShiftI64(14, unchecked((long)0x0000000000000000UL), 31, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero shifts by 31
        pass = CheckShiftI64(15, unchecked((long)0x0000000000000000UL), 32, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero shifts by 32
        pass = CheckShiftI64(16, unchecked((long)0x0000000000000000UL), 63, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Zero shifts by 63
        pass = CheckNegI64(17, unchecked((long)0x0000000000000001UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), pass); // -(One)
        pass = CheckNotI64(18, unchecked((long)0x0000000000000001UL), unchecked((long)0xFFFFFFFFFFFFFFFEUL), pass); // ~(One)
        pass = CheckAddI64(19, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000002UL), pass); // One + One
        pass = CheckSubI64(20, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // One - One
        pass = CheckMulI64(21, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // One * One
        pass = CheckDivI64(22, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // One / One
        pass = CheckRemI64(23, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // One % One
        pass = CheckCmpI64(24, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), 41, pass); // One vs One
        pass = CheckAddI64(25, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000002UL), pass); // One + OneSelf
        pass = CheckSubI64(26, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // One - OneSelf
        pass = CheckMulI64(27, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // One * OneSelf
        pass = CheckDivI64(28, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // One / OneSelf
        pass = CheckRemI64(29, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // One % OneSelf
        pass = CheckCmpI64(30, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), 41, pass); // One vs OneSelf
        pass = CheckShiftI64(31, unchecked((long)0x0000000000000001UL), 0, unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // One shifts by 0
        pass = CheckShiftI64(32, unchecked((long)0x0000000000000001UL), 1, unchecked((long)0x0000000000000002UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // One shifts by 1
        pass = CheckShiftI64(33, unchecked((long)0x0000000000000001UL), 31, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // One shifts by 31
        pass = CheckShiftI64(34, unchecked((long)0x0000000000000001UL), 32, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // One shifts by 32
        pass = CheckShiftI64(35, unchecked((long)0x0000000000000001UL), 63, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // One shifts by 63
        pass = CheckNegI64(36, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // -(NegOne)
        pass = CheckNotI64(37, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // ~(NegOne)
        pass = CheckAddI64(38, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // NegOne + One
        pass = CheckSubI64(39, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0xFFFFFFFFFFFFFFFEUL), pass); // NegOne - One
        pass = CheckMulI64(40, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), pass); // NegOne * One
        pass = CheckDivI64(41, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), pass); // NegOne / One
        pass = CheckRemI64(42, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // NegOne % One
        pass = CheckCmpI64(43, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), 50, pass); // NegOne vs One
        pass = CheckAddI64(44, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFEUL), pass); // NegOne + NegOneSelf
        pass = CheckSubI64(45, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // NegOne - NegOneSelf
        pass = CheckMulI64(46, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // NegOne * NegOneSelf
        pass = CheckDivI64(47, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // NegOne / NegOneSelf
        pass = CheckRemI64(48, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // NegOne % NegOneSelf
        pass = CheckCmpI64(49, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), 41, pass); // NegOne vs NegOneSelf
        pass = CheckShiftI64(50, unchecked((long)0xFFFFFFFFFFFFFFFFUL), 0, unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), pass); // NegOne shifts by 0
        pass = CheckShiftI64(51, unchecked((long)0xFFFFFFFFFFFFFFFFUL), 1, unchecked((long)0xFFFFFFFFFFFFFFFEUL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), pass); // NegOne shifts by 1
        pass = CheckShiftI64(52, unchecked((long)0xFFFFFFFFFFFFFFFFUL), 31, unchecked((long)0xFFFFFFFF80000000UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x00000001FFFFFFFFUL), pass); // NegOne shifts by 31
        pass = CheckShiftI64(53, unchecked((long)0xFFFFFFFFFFFFFFFFUL), 32, unchecked((long)0xFFFFFFFF00000000UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), pass); // NegOne shifts by 32
        pass = CheckShiftI64(54, unchecked((long)0xFFFFFFFFFFFFFFFFUL), 63, unchecked((long)0x8000000000000000UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // NegOne shifts by 63
        pass = CheckNegI64(55, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0xFFFFFFFF80000001UL), pass); // -(Max32)
        pass = CheckNotI64(56, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0xFFFFFFFF80000000UL), pass); // ~(Max32)
        pass = CheckAddI64(57, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000080000000UL), pass); // Max32 + One
        pass = CheckSubI64(58, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x000000007FFFFFFEUL), pass); // Max32 - One
        pass = CheckMulI64(59, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x000000007FFFFFFFUL), pass); // Max32 * One
        pass = CheckDivI64(60, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x000000007FFFFFFFUL), pass); // Max32 / One
        pass = CheckRemI64(61, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // Max32 % One
        pass = CheckCmpI64(62, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000001UL), 14, pass); // Max32 vs One
        pass = CheckAddI64(63, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x00000000FFFFFFFEUL), pass); // Max32 + Max32Self
        pass = CheckSubI64(64, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // Max32 - Max32Self
        pass = CheckMulI64(65, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x3FFFFFFF00000001UL), pass); // Max32 * Max32Self
        pass = CheckDivI64(66, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // Max32 / Max32Self
        pass = CheckRemI64(67, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // Max32 % Max32Self
        pass = CheckCmpI64(68, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), 41, pass); // Max32 vs Max32Self
        pass = CheckShiftI64(69, unchecked((long)0x000000007FFFFFFFUL), 0, unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), pass); // Max32 shifts by 0
        pass = CheckShiftI64(70, unchecked((long)0x000000007FFFFFFFUL), 1, unchecked((long)0x00000000FFFFFFFEUL), unchecked((long)0x000000003FFFFFFFUL), unchecked((long)0x000000003FFFFFFFUL), pass); // Max32 shifts by 1
        pass = CheckShiftI64(71, unchecked((long)0x000000007FFFFFFFUL), 31, unchecked((long)0x3FFFFFFF80000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Max32 shifts by 31
        pass = CheckShiftI64(72, unchecked((long)0x000000007FFFFFFFUL), 32, unchecked((long)0x7FFFFFFF00000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Max32 shifts by 32
        pass = CheckShiftI64(73, unchecked((long)0x000000007FFFFFFFUL), 63, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Max32 shifts by 63
        pass = CheckNegI64(74, unchecked((long)0x0000000080000000UL), unchecked((long)0xFFFFFFFF80000000UL), pass); // -(Boundary33)
        pass = CheckNotI64(75, unchecked((long)0x0000000080000000UL), unchecked((long)0xFFFFFFFF7FFFFFFFUL), pass); // ~(Boundary33)
        pass = CheckAddI64(76, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000080000001UL), pass); // Boundary33 + One
        pass = CheckSubI64(77, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x000000007FFFFFFFUL), pass); // Boundary33 - One
        pass = CheckMulI64(78, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000080000000UL), pass); // Boundary33 * One
        pass = CheckDivI64(79, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000080000000UL), pass); // Boundary33 / One
        pass = CheckRemI64(80, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33 % One
        pass = CheckCmpI64(81, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000001UL), 14, pass); // Boundary33 vs One
        pass = CheckAddI64(82, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000100000000UL), pass); // Boundary33 + Boundary33Self
        pass = CheckSubI64(83, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33 - Boundary33Self
        pass = CheckMulI64(84, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), unchecked((long)0x4000000000000000UL), pass); // Boundary33 * Boundary33Self
        pass = CheckDivI64(85, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000001UL), pass); // Boundary33 / Boundary33Self
        pass = CheckRemI64(86, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33 % Boundary33Self
        pass = CheckCmpI64(87, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), 41, pass); // Boundary33 vs Boundary33Self
        pass = CheckShiftI64(88, unchecked((long)0x0000000080000000UL), 0, unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), pass); // Boundary33 shifts by 0
        pass = CheckShiftI64(89, unchecked((long)0x0000000080000000UL), 1, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000040000000UL), unchecked((long)0x0000000040000000UL), pass); // Boundary33 shifts by 1
        pass = CheckShiftI64(90, unchecked((long)0x0000000080000000UL), 31, unchecked((long)0x4000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // Boundary33 shifts by 31
        pass = CheckShiftI64(91, unchecked((long)0x0000000080000000UL), 32, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33 shifts by 32
        pass = CheckShiftI64(92, unchecked((long)0x0000000080000000UL), 63, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33 shifts by 63
        pass = CheckNegI64(93, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0xFFFFFFFF00000001UL), pass); // -(UMax32)
        pass = CheckNotI64(94, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0xFFFFFFFF00000000UL), pass); // ~(UMax32)
        pass = CheckAddI64(95, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000100000000UL), pass); // UMax32 + One
        pass = CheckSubI64(96, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x00000000FFFFFFFEUL), pass); // UMax32 - One
        pass = CheckMulI64(97, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x00000000FFFFFFFFUL), pass); // UMax32 * One
        pass = CheckDivI64(98, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x00000000FFFFFFFFUL), pass); // UMax32 / One
        pass = CheckRemI64(99, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // UMax32 % One
        pass = CheckCmpI64(100, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000001UL), 14, pass); // UMax32 vs One
        pass = CheckAddI64(101, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000001FFFFFFFEUL), pass); // UMax32 + UMax32Self
        pass = CheckSubI64(102, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // UMax32 - UMax32Self
        pass = CheckMulI64(103, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0xFFFFFFFE00000001UL), pass); // UMax32 * UMax32Self
        pass = CheckDivI64(104, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // UMax32 / UMax32Self
        pass = CheckRemI64(105, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // UMax32 % UMax32Self
        pass = CheckCmpI64(106, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), 41, pass); // UMax32 vs UMax32Self
        pass = CheckShiftI64(107, unchecked((long)0x00000000FFFFFFFFUL), 0, unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), pass); // UMax32 shifts by 0
        pass = CheckShiftI64(108, unchecked((long)0x00000000FFFFFFFFUL), 1, unchecked((long)0x00000001FFFFFFFEUL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), pass); // UMax32 shifts by 1
        pass = CheckShiftI64(109, unchecked((long)0x00000000FFFFFFFFUL), 31, unchecked((long)0x7FFFFFFF80000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // UMax32 shifts by 31
        pass = CheckShiftI64(110, unchecked((long)0x00000000FFFFFFFFUL), 32, unchecked((long)0xFFFFFFFF00000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // UMax32 shifts by 32
        pass = CheckShiftI64(111, unchecked((long)0x00000000FFFFFFFFUL), 63, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // UMax32 shifts by 63
        pass = CheckNegI64(112, unchecked((long)0x0000000100000000UL), unchecked((long)0xFFFFFFFF00000000UL), pass); // -(Boundary33b)
        pass = CheckNotI64(113, unchecked((long)0x0000000100000000UL), unchecked((long)0xFFFFFFFEFFFFFFFFUL), pass); // ~(Boundary33b)
        pass = CheckAddI64(114, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000100000001UL), pass); // Boundary33b + One
        pass = CheckSubI64(115, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x00000000FFFFFFFFUL), pass); // Boundary33b - One
        pass = CheckMulI64(116, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000100000000UL), pass); // Boundary33b * One
        pass = CheckDivI64(117, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000100000000UL), pass); // Boundary33b / One
        pass = CheckRemI64(118, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33b % One
        pass = CheckCmpI64(119, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000001UL), 14, pass); // Boundary33b vs One
        pass = CheckAddI64(120, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000200000000UL), pass); // Boundary33b + Boundary33bSelf
        pass = CheckSubI64(121, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33b - Boundary33bSelf
        pass = CheckMulI64(122, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33b * Boundary33bSelf
        pass = CheckDivI64(123, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000001UL), pass); // Boundary33b / Boundary33bSelf
        pass = CheckRemI64(124, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33b % Boundary33bSelf
        pass = CheckCmpI64(125, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), 41, pass); // Boundary33b vs Boundary33bSelf
        pass = CheckShiftI64(126, unchecked((long)0x0000000100000000UL), 0, unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), unchecked((long)0x0000000100000000UL), pass); // Boundary33b shifts by 0
        pass = CheckShiftI64(127, unchecked((long)0x0000000100000000UL), 1, unchecked((long)0x0000000200000000UL), unchecked((long)0x0000000080000000UL), unchecked((long)0x0000000080000000UL), pass); // Boundary33b shifts by 1
        pass = CheckShiftI64(128, unchecked((long)0x0000000100000000UL), 31, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000002UL), unchecked((long)0x0000000000000002UL), pass); // Boundary33b shifts by 31
        pass = CheckShiftI64(129, unchecked((long)0x0000000100000000UL), 32, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000001UL), pass); // Boundary33b shifts by 32
        pass = CheckShiftI64(130, unchecked((long)0x0000000100000000UL), 63, unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // Boundary33b shifts by 63
        pass = CheckNegI64(131, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x8000000000000001UL), pass); // -(MaxValue)
        pass = CheckNotI64(132, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x8000000000000000UL), pass); // ~(MaxValue)
        pass = CheckAddI64(133, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x8000000000000000UL), pass); // MaxValue + One
        pass = CheckSubI64(134, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x7FFFFFFFFFFFFFFEUL), pass); // MaxValue - One
        pass = CheckMulI64(135, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), pass); // MaxValue * One
        pass = CheckDivI64(136, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), pass); // MaxValue / One
        pass = CheckRemI64(137, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // MaxValue % One
        pass = CheckCmpI64(138, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), 14, pass); // MaxValue vs One
        pass = CheckAddI64(139, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0xFFFFFFFFFFFFFFFEUL), pass); // MaxValue + MaxValueSelf
        pass = CheckSubI64(140, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // MaxValue - MaxValueSelf
        pass = CheckMulI64(141, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // MaxValue * MaxValueSelf
        pass = CheckDivI64(142, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // MaxValue / MaxValueSelf
        pass = CheckRemI64(143, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000000UL), pass); // MaxValue % MaxValueSelf
        pass = CheckCmpI64(144, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), 41, pass); // MaxValue vs MaxValueSelf
        pass = CheckShiftI64(145, unchecked((long)0x7FFFFFFFFFFFFFFFUL), 0, unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), pass); // MaxValue shifts by 0
        pass = CheckShiftI64(146, unchecked((long)0x7FFFFFFFFFFFFFFFUL), 1, unchecked((long)0xFFFFFFFFFFFFFFFEUL), unchecked((long)0x3FFFFFFFFFFFFFFFUL), unchecked((long)0x3FFFFFFFFFFFFFFFUL), pass); // MaxValue shifts by 1
        pass = CheckShiftI64(147, unchecked((long)0x7FFFFFFFFFFFFFFFUL), 31, unchecked((long)0xFFFFFFFF80000000UL), unchecked((long)0x00000000FFFFFFFFUL), unchecked((long)0x00000000FFFFFFFFUL), pass); // MaxValue shifts by 31
        pass = CheckShiftI64(148, unchecked((long)0x7FFFFFFFFFFFFFFFUL), 32, unchecked((long)0xFFFFFFFF00000000UL), unchecked((long)0x000000007FFFFFFFUL), unchecked((long)0x000000007FFFFFFFUL), pass); // MaxValue shifts by 32
        pass = CheckShiftI64(149, unchecked((long)0x7FFFFFFFFFFFFFFFUL), 63, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // MaxValue shifts by 63
        pass = CheckNegI64(150, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), pass); // -(MinValue)
        pass = CheckNotI64(151, unchecked((long)0x8000000000000000UL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), pass); // ~(MinValue)
        pass = CheckAddI64(152, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x8000000000000001UL), pass); // MinValue + One
        pass = CheckSubI64(153, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x7FFFFFFFFFFFFFFFUL), pass); // MinValue - One
        pass = CheckMulI64(154, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x8000000000000000UL), pass); // MinValue * One
        pass = CheckDivI64(155, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x8000000000000000UL), pass); // MinValue / One
        pass = CheckRemI64(156, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000001UL), unchecked((long)0x0000000000000000UL), pass); // MinValue % One
        pass = CheckCmpI64(157, unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000001UL), 50, pass); // MinValue vs One
        pass = CheckAddI64(158, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // MinValue + MinValueSelf
        pass = CheckSubI64(159, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // MinValue - MinValueSelf
        pass = CheckMulI64(160, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // MinValue * MinValueSelf
        pass = CheckDivI64(161, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000001UL), pass); // MinValue / MinValueSelf
        pass = CheckRemI64(162, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), unchecked((long)0x0000000000000000UL), pass); // MinValue % MinValueSelf
        pass = CheckCmpI64(163, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), 41, pass); // MinValue vs MinValueSelf
        pass = CheckShiftI64(164, unchecked((long)0x8000000000000000UL), 0, unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), unchecked((long)0x8000000000000000UL), pass); // MinValue shifts by 0
        pass = CheckShiftI64(165, unchecked((long)0x8000000000000000UL), 1, unchecked((long)0x0000000000000000UL), unchecked((long)0xC000000000000000UL), unchecked((long)0x4000000000000000UL), pass); // MinValue shifts by 1
        pass = CheckShiftI64(166, unchecked((long)0x8000000000000000UL), 31, unchecked((long)0x0000000000000000UL), unchecked((long)0xFFFFFFFF00000000UL), unchecked((long)0x0000000100000000UL), pass); // MinValue shifts by 31
        pass = CheckShiftI64(167, unchecked((long)0x8000000000000000UL), 32, unchecked((long)0x0000000000000000UL), unchecked((long)0xFFFFFFFF80000000UL), unchecked((long)0x0000000080000000UL), pass); // MinValue shifts by 32
        pass = CheckShiftI64(168, unchecked((long)0x8000000000000000UL), 63, unchecked((long)0x0000000000000000UL), unchecked((long)0xFFFFFFFFFFFFFFFFUL), unchecked((long)0x0000000000000001UL), pass); // MinValue shifts by 63
        pass = CheckNotU64(169, 0x0000000000000000UL, 0xFFFFFFFFFFFFFFFFUL, pass); // ~(Zero)
        pass = CheckAddU64(170, 0x0000000000000000UL, 0x0000000000000001UL, 0x0000000000000001UL, pass); // Zero + One
        pass = CheckSubU64(171, 0x0000000000000000UL, 0x0000000000000001UL, 0xFFFFFFFFFFFFFFFFUL, pass); // Zero - One
        pass = CheckMulU64(172, 0x0000000000000000UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // Zero * One
        pass = CheckDivU64(173, 0x0000000000000000UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // Zero / One
        pass = CheckRemU64(174, 0x0000000000000000UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // Zero % One
        pass = CheckCmpU64(175, 0x0000000000000000UL, 0x0000000000000001UL, 50, pass); // Zero vs One
        pass = CheckAddU64(176, 0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero + ZeroSelf
        pass = CheckSubU64(177, 0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero - ZeroSelf
        pass = CheckMulU64(178, 0x0000000000000000UL, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero * ZeroSelf
        pass = CheckCmpU64(179, 0x0000000000000000UL, 0x0000000000000000UL, 41, pass); // Zero vs ZeroSelf
        pass = CheckShiftU64(180, 0x0000000000000000UL, 0, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero shifts by 0
        pass = CheckShiftU64(181, 0x0000000000000000UL, 1, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero shifts by 1
        pass = CheckShiftU64(182, 0x0000000000000000UL, 31, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero shifts by 31
        pass = CheckShiftU64(183, 0x0000000000000000UL, 32, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero shifts by 32
        pass = CheckShiftU64(184, 0x0000000000000000UL, 63, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Zero shifts by 63
        pass = CheckNotU64(185, 0x0000000000000001UL, 0xFFFFFFFFFFFFFFFEUL, pass); // ~(One)
        pass = CheckAddU64(186, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000002UL, pass); // One + One
        pass = CheckSubU64(187, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // One - One
        pass = CheckMulU64(188, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000001UL, pass); // One * One
        pass = CheckDivU64(189, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000001UL, pass); // One / One
        pass = CheckRemU64(190, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // One % One
        pass = CheckCmpU64(191, 0x0000000000000001UL, 0x0000000000000001UL, 41, pass); // One vs One
        pass = CheckAddU64(192, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000002UL, pass); // One + OneSelf
        pass = CheckSubU64(193, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // One - OneSelf
        pass = CheckMulU64(194, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000001UL, pass); // One * OneSelf
        pass = CheckDivU64(195, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000001UL, pass); // One / OneSelf
        pass = CheckRemU64(196, 0x0000000000000001UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // One % OneSelf
        pass = CheckCmpU64(197, 0x0000000000000001UL, 0x0000000000000001UL, 41, pass); // One vs OneSelf
        pass = CheckShiftU64(198, 0x0000000000000001UL, 0, 0x0000000000000001UL, 0x0000000000000001UL, pass); // One shifts by 0
        pass = CheckShiftU64(199, 0x0000000000000001UL, 1, 0x0000000000000002UL, 0x0000000000000000UL, pass); // One shifts by 1
        pass = CheckShiftU64(200, 0x0000000000000001UL, 31, 0x0000000080000000UL, 0x0000000000000000UL, pass); // One shifts by 31
        pass = CheckShiftU64(201, 0x0000000000000001UL, 32, 0x0000000100000000UL, 0x0000000000000000UL, pass); // One shifts by 32
        pass = CheckShiftU64(202, 0x0000000000000001UL, 63, 0x8000000000000000UL, 0x0000000000000000UL, pass); // One shifts by 63
        pass = CheckNotU64(203, 0x00000000FFFFFFFFUL, 0xFFFFFFFF00000000UL, pass); // ~(UMax32)
        pass = CheckAddU64(204, 0x00000000FFFFFFFFUL, 0x0000000000000001UL, 0x0000000100000000UL, pass); // UMax32 + One
        pass = CheckSubU64(205, 0x00000000FFFFFFFFUL, 0x0000000000000001UL, 0x00000000FFFFFFFEUL, pass); // UMax32 - One
        pass = CheckMulU64(206, 0x00000000FFFFFFFFUL, 0x0000000000000001UL, 0x00000000FFFFFFFFUL, pass); // UMax32 * One
        pass = CheckDivU64(207, 0x00000000FFFFFFFFUL, 0x0000000000000001UL, 0x00000000FFFFFFFFUL, pass); // UMax32 / One
        pass = CheckRemU64(208, 0x00000000FFFFFFFFUL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // UMax32 % One
        pass = CheckCmpU64(209, 0x00000000FFFFFFFFUL, 0x0000000000000001UL, 14, pass); // UMax32 vs One
        pass = CheckAddU64(210, 0x00000000FFFFFFFFUL, 0x00000000FFFFFFFFUL, 0x00000001FFFFFFFEUL, pass); // UMax32 + UMax32Self
        pass = CheckSubU64(211, 0x00000000FFFFFFFFUL, 0x00000000FFFFFFFFUL, 0x0000000000000000UL, pass); // UMax32 - UMax32Self
        pass = CheckMulU64(212, 0x00000000FFFFFFFFUL, 0x00000000FFFFFFFFUL, 0xFFFFFFFE00000001UL, pass); // UMax32 * UMax32Self
        pass = CheckDivU64(213, 0x00000000FFFFFFFFUL, 0x00000000FFFFFFFFUL, 0x0000000000000001UL, pass); // UMax32 / UMax32Self
        pass = CheckRemU64(214, 0x00000000FFFFFFFFUL, 0x00000000FFFFFFFFUL, 0x0000000000000000UL, pass); // UMax32 % UMax32Self
        pass = CheckCmpU64(215, 0x00000000FFFFFFFFUL, 0x00000000FFFFFFFFUL, 41, pass); // UMax32 vs UMax32Self
        pass = CheckShiftU64(216, 0x00000000FFFFFFFFUL, 0, 0x00000000FFFFFFFFUL, 0x00000000FFFFFFFFUL, pass); // UMax32 shifts by 0
        pass = CheckShiftU64(217, 0x00000000FFFFFFFFUL, 1, 0x00000001FFFFFFFEUL, 0x000000007FFFFFFFUL, pass); // UMax32 shifts by 1
        pass = CheckShiftU64(218, 0x00000000FFFFFFFFUL, 31, 0x7FFFFFFF80000000UL, 0x0000000000000001UL, pass); // UMax32 shifts by 31
        pass = CheckShiftU64(219, 0x00000000FFFFFFFFUL, 32, 0xFFFFFFFF00000000UL, 0x0000000000000000UL, pass); // UMax32 shifts by 32
        pass = CheckShiftU64(220, 0x00000000FFFFFFFFUL, 63, 0x8000000000000000UL, 0x0000000000000000UL, pass); // UMax32 shifts by 63
        pass = CheckNotU64(221, 0x0000000100000000UL, 0xFFFFFFFEFFFFFFFFUL, pass); // ~(Boundary33)
        pass = CheckAddU64(222, 0x0000000100000000UL, 0x0000000000000001UL, 0x0000000100000001UL, pass); // Boundary33 + One
        pass = CheckSubU64(223, 0x0000000100000000UL, 0x0000000000000001UL, 0x00000000FFFFFFFFUL, pass); // Boundary33 - One
        pass = CheckMulU64(224, 0x0000000100000000UL, 0x0000000000000001UL, 0x0000000100000000UL, pass); // Boundary33 * One
        pass = CheckDivU64(225, 0x0000000100000000UL, 0x0000000000000001UL, 0x0000000100000000UL, pass); // Boundary33 / One
        pass = CheckRemU64(226, 0x0000000100000000UL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // Boundary33 % One
        pass = CheckCmpU64(227, 0x0000000100000000UL, 0x0000000000000001UL, 14, pass); // Boundary33 vs One
        pass = CheckAddU64(228, 0x0000000100000000UL, 0x0000000100000000UL, 0x0000000200000000UL, pass); // Boundary33 + Boundary33Self
        pass = CheckSubU64(229, 0x0000000100000000UL, 0x0000000100000000UL, 0x0000000000000000UL, pass); // Boundary33 - Boundary33Self
        pass = CheckMulU64(230, 0x0000000100000000UL, 0x0000000100000000UL, 0x0000000000000000UL, pass); // Boundary33 * Boundary33Self
        pass = CheckDivU64(231, 0x0000000100000000UL, 0x0000000100000000UL, 0x0000000000000001UL, pass); // Boundary33 / Boundary33Self
        pass = CheckRemU64(232, 0x0000000100000000UL, 0x0000000100000000UL, 0x0000000000000000UL, pass); // Boundary33 % Boundary33Self
        pass = CheckCmpU64(233, 0x0000000100000000UL, 0x0000000100000000UL, 41, pass); // Boundary33 vs Boundary33Self
        pass = CheckShiftU64(234, 0x0000000100000000UL, 0, 0x0000000100000000UL, 0x0000000100000000UL, pass); // Boundary33 shifts by 0
        pass = CheckShiftU64(235, 0x0000000100000000UL, 1, 0x0000000200000000UL, 0x0000000080000000UL, pass); // Boundary33 shifts by 1
        pass = CheckShiftU64(236, 0x0000000100000000UL, 31, 0x8000000000000000UL, 0x0000000000000002UL, pass); // Boundary33 shifts by 31
        pass = CheckShiftU64(237, 0x0000000100000000UL, 32, 0x0000000000000000UL, 0x0000000000000001UL, pass); // Boundary33 shifts by 32
        pass = CheckShiftU64(238, 0x0000000100000000UL, 63, 0x0000000000000000UL, 0x0000000000000000UL, pass); // Boundary33 shifts by 63
        pass = CheckNotU64(239, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000000UL, pass); // ~(MaxValue)
        pass = CheckAddU64(240, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // MaxValue + One
        pass = CheckSubU64(241, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, 0xFFFFFFFFFFFFFFFEUL, pass); // MaxValue - One
        pass = CheckMulU64(242, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, 0xFFFFFFFFFFFFFFFFUL, pass); // MaxValue * One
        pass = CheckDivU64(243, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, 0xFFFFFFFFFFFFFFFFUL, pass); // MaxValue / One
        pass = CheckRemU64(244, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, 0x0000000000000000UL, pass); // MaxValue % One
        pass = CheckCmpU64(245, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, 14, pass); // MaxValue vs One
        pass = CheckAddU64(246, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFEUL, pass); // MaxValue + MaxValueSelf
        pass = CheckSubU64(247, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000000UL, pass); // MaxValue - MaxValueSelf
        pass = CheckMulU64(248, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, pass); // MaxValue * MaxValueSelf
        pass = CheckDivU64(249, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000001UL, pass); // MaxValue / MaxValueSelf
        pass = CheckRemU64(250, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL, 0x0000000000000000UL, pass); // MaxValue % MaxValueSelf
        pass = CheckCmpU64(251, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL, 41, pass); // MaxValue vs MaxValueSelf
        pass = CheckShiftU64(252, 0xFFFFFFFFFFFFFFFFUL, 0, 0xFFFFFFFFFFFFFFFFUL, 0xFFFFFFFFFFFFFFFFUL, pass); // MaxValue shifts by 0
        pass = CheckShiftU64(253, 0xFFFFFFFFFFFFFFFFUL, 1, 0xFFFFFFFFFFFFFFFEUL, 0x7FFFFFFFFFFFFFFFUL, pass); // MaxValue shifts by 1
        pass = CheckShiftU64(254, 0xFFFFFFFFFFFFFFFFUL, 31, 0xFFFFFFFF80000000UL, 0x00000001FFFFFFFFUL, pass); // MaxValue shifts by 31
        pass = CheckShiftU64(255, 0xFFFFFFFFFFFFFFFFUL, 32, 0xFFFFFFFF00000000UL, 0x00000000FFFFFFFFUL, pass); // MaxValue shifts by 32
        pass = CheckShiftU64(256, 0xFFFFFFFFFFFFFFFFUL, 63, 0x8000000000000000UL, 0x0000000000000001UL, pass); // MaxValue shifts by 63
        return pass;
    }

    private static int CheckNegI64(int idx, long v, long expected, int pass)
    {
        long actual = -v;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckNotI64(int idx, long v, long expected, int pass)
    {
        long actual = ~v;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckAddI64(int idx, long a, long b, long expected, int pass)
    {
        long actual = a + b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckSubI64(int idx, long a, long b, long expected, int pass)
    {
        long actual = a - b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckMulI64(int idx, long a, long b, long expected, int pass)
    {
        long actual = a * b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckDivI64(int idx, long a, long b, long expected, int pass)
    {
        long actual = a / b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckRemI64(int idx, long a, long b, long expected, int pass)
    {
        long actual = a % b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    // expectedMask packs all 6 comparisons into one int (bit0=eq, bit1=ne,
    // bit2=gt, bit3=ge, bit4=lt, bit5=le) - the unpacked 10-param form
    // (idx, a, b, + 6 expected flags, pass) exceeded this compiler's 8-arg
    // (including `this`) call-convention limit (X64Abi.MaxArgCount).
    private static int CheckCmpI64(int idx, long a, long b, int expectedMask, int pass)
    {
        int eq = a == b ? 1 : 0;
        int ne = a != b ? 1 : 0;
        int gt = a > b ? 1 : 0;
        int ge = a >= b ? 1 : 0;
        int lt = a < b ? 1 : 0;
        int le = a <= b ? 1 : 0;
        int mask = eq | (ne << 1) | (gt << 2) | (ge << 3) | (lt << 4) | (le << 5);
        if (mask != expectedMask) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckShiftI64(int idx, long v, int amount, long shlExp, long shrExp, long shrUExp, int pass)
    {
        long shl = v << amount;
        long shr = v >> amount;
        long shru = (long)((ulong)v >>> amount);
        int ok = 1;
        if (shl != shlExp) ok = 0;
        if (shr != shrExp) ok = 0;
        if (shru != shrUExp) ok = 0;
        if (ok == 0) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckNotU64(int idx, ulong v, ulong expected, int pass)
    {
        ulong actual = ~v;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckAddU64(int idx, ulong a, ulong b, ulong expected, int pass)
    {
        ulong actual = a + b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckSubU64(int idx, ulong a, ulong b, ulong expected, int pass)
    {
        ulong actual = a - b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckMulU64(int idx, ulong a, ulong b, ulong expected, int pass)
    {
        ulong actual = a * b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckDivU64(int idx, ulong a, ulong b, ulong expected, int pass)
    {
        ulong actual = a / b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckRemU64(int idx, ulong a, ulong b, ulong expected, int pass)
    {
        ulong actual = a % b;
        if (actual != expected) { ReportFail(idx); return 0; }
        return pass;
    }

    // Deliberately ternary-shaped (not if/else) for the four ordering
    // comparisons - this is exactly the C# shape that exposed the missing
    // bge.un/bgt.un/ble.un/blt.un decode (see docs/EN/RegressionTestTable.md)
    // before it was fixed, so this also stands as a regression check for
    // that fix specifically. Same expectedMask packing as CheckCmpI64.
    private static int CheckCmpU64(int idx, ulong a, ulong b, int expectedMask, int pass)
    {
        int eq = a == b ? 1 : 0;
        int ne = a != b ? 1 : 0;
        int gt = a > b ? 1 : 0;
        int ge = a >= b ? 1 : 0;
        int lt = a < b ? 1 : 0;
        int le = a <= b ? 1 : 0;
        int mask = eq | (ne << 1) | (gt << 2) | (ge << 3) | (lt << 4) | (le << 5);
        if (mask != expectedMask) { ReportFail(idx); return 0; }
        return pass;
    }

    private static int CheckShiftU64(int idx, ulong v, int amount, ulong shlExp, ulong shrExp, int pass)
    {
        ulong shl = v << amount;
        ulong shr = v >> amount; // already logical for an unsigned operand
        int ok = 1;
        if (shl != shlExp) ok = 0;
        if (shr != shrExp) ok = 0;
        if (ok == 0) { ReportFail(idx); return 0; }
        return pass;
    }

    private static void ReportFail(int idx)
    {
        CT.Fail("I64Test", idx);
    }
}
