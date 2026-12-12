namespace M12.CompilerTests;

/// <summary>
/// Result sink for the shared compiler-correctness suites. The suites only
/// call Fail / FailValues; how text is written is supplied per build by the
/// partial Write / WriteNum methods - Console on the host
/// (compiler/CompilerTests.Host), Sys.Write inside M12 (os/M12.User/Tests/
/// CompilerTestMain.cs) - so the suite sources are identical in both.
///
/// Three layers run the same code (docs/EN/CompilerArchitecture.md):
///   1. host: every suite on the real CLR (the oracle for the expected
///      values) + M12AOT over the user DLL must compile every suite;
///   2. generated ELF: build.sh links the suites into ctest.elf;
///   3. runtime: `test compiler` runs BIN/CTEST.ELF in ring 3.
/// A suite that passes on the host and fails in M12 is a compiler bug.
/// </summary>
public static partial class CT
{
    public static int Failures;

    public static void Fail(string suite, int check)
    {
        Failures = Failures + 1;
        Write(suite);
        Write(" FAIL #");
        WriteNum(check);
        Write("\n");
    }

    public static void FailValues(string suite, string tag, int check, int expected, int actual)
    {
        Failures = Failures + 1;
        Write(suite);
        Write(" FAIL [");
        Write(tag);
        Write("] #");
        WriteNum(check);
        Write(" expected=");
        WriteNum(expected);
        Write(" actual=");
        WriteNum(actual);
        Write("\n");
    }

    /// <summary>Run every suite; prints one verdict line per suite and
    /// returns the number of suites that failed (0 = all pass).</summary>
    public static int RunAll()
    {
        Failures = 0;
        int failed = 0;
        failed = failed + Verdict("I64Test", I64Test.Run());
        failed = failed + Verdict("NarrowCastTest", NarrowCastTest.Run());
        failed = failed + Verdict("AbiRegressionTest", AbiRegressionTest.Run());
        failed = failed + Verdict("SsaOptRegressionTest", SsaOptRegressionTest.Run());
        failed = failed + Verdict("ArithTest", ArithTest.Run());
        failed = failed + Verdict("AbiMatrixTest", AbiMatrixTest.Run());
        failed = failed + Verdict("EhStackTest", EhStackTest.Run());
        failed = failed + Verdict("EhMatrixTest", EhMatrixTest.Run());
        failed = failed + Verdict("OptFuzzTest", OptFuzzTest.Run());
        failed = failed + Verdict("StructTest", StructTest.Run());
        failed = failed + Verdict("CompilerFeatureTest", CompilerFeatureTest.Run());
        failed = failed + Verdict("NumericTest", NumericTest.Run());
        failed = failed + Verdict("GenericTest", GenericTest.Run());
        failed = failed + Verdict("IteratorTest", IteratorTest.Run());
        failed = failed + Verdict("ListTest", ListTest.Run());
        failed = failed + Verdict("IntMapTest", IntMapTest.Run());
        return failed;
    }

    // Prints "<suite>: pass" / "<suite>: FAIL"; returns 1 if it failed.
    private static int Verdict(string suite, int pass)
    {
        Write(suite);
        if (pass != 0)
        {
            Write(": pass\n");
            return 0;
        }
        Write(": FAIL\n");
        return 1;
    }

    static partial void Write(string s);
    static partial void WriteNum(int n);

    /// <summary>A checksum of a string's characters (h = h * 31 + c, a non-ASCII
    /// character counts as '?' - what M12's byte strings hold), so a suite can
    /// compare ToString / Type.Name results on both sides.</summary>
    public static int Text(string s) => TextCode(s);
    private static partial int TextCode(string s);
}
