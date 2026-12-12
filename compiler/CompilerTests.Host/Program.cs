using System.Diagnostics;
using System.Text.RegularExpressions;
using M12.CompilerTests;

// Layer 1 of the compiler tests (see ../CompilerTests/CT.cs).
//   a) oracle: every shared suite on the real CLR - if a suite fails HERE,
//      its expected values are wrong, not the M12 compiler;
//   b) compile: M12AOT over bin/M12.User.dll (which contains the same
//      suites): hard failures 0, and every suite's Run() plus the ctest.elf
//      entry must have been compiled.
// Exit code 0 = both pass. Optional argument: repo root (default: found by
// walking up from the current directory to the one containing bin/ and os/).

string root = args.Length > 0 ? args[0] : FindRepoRoot(Directory.GetCurrentDirectory());
int exit = 0;

Console.WriteLine("== layer 1a: shared suites on the host CLR (oracle)");
int failedSuites = CT.RunAll();
if (failedSuites != 0)
{
    Console.WriteLine($"FAIL: {failedSuites} suite(s) fail on the CLR itself - fix the expected values first");
    exit = 1;
}

Console.WriteLine("== layer 1b: M12AOT compiles the suites (bin/M12.User.dll)");
string aot = Path.Combine(root, "bin", "M12AOT.dll");
string dll = Path.Combine(root, "bin", "M12.User.dll");
if (!File.Exists(aot) || !File.Exists(dll))
{
    Console.WriteLine($"FAIL: build the compiler and M12.User first ({aot}, {dll})");
    return 1;
}
string outDir = Path.Combine(Path.GetTempPath(), "m12-ctest-" + Environment.ProcessId);
var psi = new ProcessStartInfo("dotnet", $"\"{aot}\" \"{dll}\" -o \"{outDir}\"")
{
    WorkingDirectory = root,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
};
using (var p = Process.Start(psi)!)
{
    string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
    p.WaitForExit();
    Match m = Regex.Match(output, @"Result: Compiled (\d+) - Skipped (\d+) \(hard failures: (\d+)\)");
    if (!m.Success)
    {
        Console.WriteLine("FAIL: no result line from M12AOT - its last output:");
        foreach (string line in output.Split('\n').TakeLast(8))
            Console.WriteLine("  | " + line.TrimEnd());
        exit = 1;
    }
    else
    {
        Console.WriteLine(m.Value);
        if (m.Groups[3].Value != "0")
            exit = 1;
    }
    string[] required =
    {
        "m12_I64Test_Run", "m12_NarrowCastTest_Run", "m12_AbiRegressionTest_Run",
        "m12_SsaOptRegressionTest_Run", "m12_CT_RunAll", "m12_CompilerTestMain_Main", "m12_CompilerFeatureTest_Run",
        "m12_GenericTest_Run", "m12_IteratorTest_Run", "m12_ListTest_Run", "m12_IntMapTest_Run",
    };
    foreach (string label in required)
    {
        if (!File.Exists(Path.Combine(outDir, label + ".asm")))
        {
            Console.WriteLine($"FAIL: {label} was not compiled");
            exit = 1;
        }
    }
}
try { Directory.Delete(outDir, true); } catch { }

Console.WriteLine(exit == 0
    ? "PASS layer 1 - now build ctest.elf (layer 2, build.sh) and run `test compiler` in M12 (layer 3)"
    : "FAIL layer 1");
return exit;

static string FindRepoRoot(string dir)
{
    for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
        if (Directory.Exists(Path.Combine(d.FullName, "bin")) && Directory.Exists(Path.Combine(d.FullName, "os")))
            return d.FullName;
    return dir;
}
