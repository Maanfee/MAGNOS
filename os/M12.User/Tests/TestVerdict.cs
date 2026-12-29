namespace M12.User;

/// <summary>
/// The verdict of the test currently running in this process, and the two
/// ways every userland test reports it. Every userland test (Tests/*.cs:
/// Test.cs's own Run* methods, ConsoleTest, ElfFuzz, ElfMut, GcStress, Fsck,
/// CrashFs, CompilerTestMain) goes through Pass()/Fail(), so a verdict is
/// both printed (`[Passed] &lt;detail&gt;`) AND remembered here - the process
/// then exits with EXIT_PASSED / EXIT_FAILED, which is what the `test all`
/// runner reads back through Sys.WaitStatus().
///
/// The exit code is the only channel that survives a test which never
/// prints a verdict at all (a crash) and it cannot be confused by whatever
/// text a test happens to print - which is why `test all` never parses the
/// output it captures. It is also what makes `test all` honest: a missing
/// print can no longer look like a pass.
/// </summary>
public static class TestVerdict
{
    public const int EXIT_PASSED = 0;
    public const int EXIT_FAILED = 1;
    // the test could not run here (e.g. HELLOC.ELF not built: no gcc on the
    // build host) - neither a pass nor a failure; `test all` counts it apart
    public const int EXIT_SKIPPED = 2;

    private static int verdict;

    /// <summary>Start a fresh verdict for this process's test.</summary>
    public static void Begin() { verdict = 0; }

    /// <summary>End this process with EXIT_PASSED / EXIT_FAILED.</summary>
    public static void Finish()
    {
        // Passed only with at least one Pass and no Fail: a test that
        // crashed or never reported anything is a failure.
        if (verdict == 1)
            Sys.ExitStatus(EXIT_PASSED);
        if (verdict == 2)
            Sys.ExitStatus(EXIT_SKIPPED);
        Sys.ExitStatus(EXIT_FAILED);
    }

    // ---- the verdict itself ----

    // The marker alone in colour - green [Passed], red [Failed] (ESC[38;5;Nm,
    // Console's own form; ConsoleColor numbers) - then white again. stderr
    // (err = 1) gets the same escapes written into its own stream, so the
    // colour stays in order with the text around it.
    private static void Tag(int pass, int err)
    {
        if (err != 0)
        {
            if (pass != 0)
                Console.Error.Write("\u001b[38;5;10m[Passed]");
            else
                Console.Error.Write("\u001b[38;5;12m[Failed]");
            Console.Error.WriteLine("\u001b[38;5;15m ");
            return;
        }
        if (pass != 0)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("[Passed]");
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Write("[Failed]");
        }
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine(" ");
    }

    /// <summary>Not run here (yellow [Skipped]); a later Fail still wins.</summary>
    public static void Skip(string detail)
    {
        if (verdict == 0)
            verdict = 2;
        Console.WriteLine(detail);
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.Write("[Skipped]");
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine(" ");
    }

    public static void Skip(string format, long a0)
    {
        if (verdict == 0)
            verdict = 2;
        Console.WriteLine(format, a0);
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.Write("[Skipped]");
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine(" ");
    }

    public static void Pass()
    {
        if (verdict == 0)
            verdict = 1;
        Tag(1, 0);
    }

    public static void Fail()
    {
        verdict = -1;
        Tag(0, 0);
    }

    public static void Pass(string detail)
    {
        if (verdict == 0)
            verdict = 1;
        Console.WriteLine(detail);
        Tag(1, 0);
    }

    public static void Fail(string detail)
    {
        verdict = -1;
        Console.WriteLine(detail);
        Tag(0, 0);
    }

    public static void Pass(string format, long a0)
    {
        if (verdict == 0)
            verdict = 1;
        Console.WriteLine(format, a0);
        Tag(1, 0);
    }

    public static void Fail(string format, long a0)
    {
        verdict = -1;
        Console.WriteLine(format, a0);
        Tag(0, 0);
    }

    public static void Pass(string format, long a0, long a1)
    {
        if (verdict == 0)
            verdict = 1;
        Console.WriteLine(format, a0, a1);
        Tag(1, 0);
    }

    public static void Fail(string format, long a0, long a1)
    {
        verdict = -1;
        Console.WriteLine(format, a0, a1);
        Tag(0, 0);
    }

    public static void Pass(string format, long a0, long a1, long a2)
    {
        if (verdict == 0)
            verdict = 1;
        Console.WriteLine(format, a0, a1, a2);
        Tag(1, 0);
    }

    public static void Fail(string format, long a0, long a1, long a2)
    {
        verdict = -1;
        Console.WriteLine(format, a0, a1, a2);
        Tag(0, 0);
    }

    // ---- stderr form: some tests (fat, fatbig, vfs) report there ----

    public static void PassErr(string detail)
    {
        if (verdict == 0)
            verdict = 1;
        Console.Error.WriteLine(detail);
        Tag(1, 1);
    }

    public static void FailErr(string detail)
    {
        verdict = -1;
        Console.Error.WriteLine(detail);
        Tag(0, 1);
    }

    /// <summary>stderr marker only, terminated with a newline (the
    /// Console.Error.WriteLine form of Pass()/Fail()).</summary>
    public static void PassErrLine()
    {
        if (verdict == 0)
            verdict = 1;
        Tag(1, 1);
    }

    public static void FailErrLine()
    {
        verdict = -1;
        Tag(0, 1);
    }

    // ---- prefix forms: a caller that reports in several Console.Write
    // pieces takes just the marker (and records the verdict) from here.

    public static void PassPrefix()
    {
        if (verdict == 0)
            verdict = 1; 
        Tag(1, 0);
    }

    public static void FailPrefix()
    {
        verdict = -1;
        Tag(0, 0);
    }

    public static void FailErrPrefix()
    {
        verdict = -1;
        Tag(0, 1);
    }
}
