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

int elf = LoaderElfTest.RunAll();
if (elf != 0)
{
    Console.WriteLine($"FAIL: the EFI loader's ELF check (LoaderElfTest) is wrong in {elf} cases");
    exit = 1;
}
else
    Console.WriteLine("LoaderElfTest: pass (18 kernels)");

int cfg = LoaderConfigTest.RunAll();
if (cfg != 0)
{
    Console.WriteLine($"FAIL: the EFI loader's MAGNOS.CFG or file size check (LoaderConfigTest) is wrong in {cfg} cases");
    exit = 1;
}
else
    Console.WriteLine($"LoaderConfigTest: pass ({LoaderConfigTest.Cases} cases)");

int utf8 = Utf8AgainstDotNet();
if (utf8 != 0)
{
    Console.WriteLine($"FAIL: M12.CoreLib.Utf8 differs from Encoding.UTF8 in {utf8} cases");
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
        "m12_I64Test_Run", "m12_NarrowCastTest_Run", "m12_NativeIntTest_Run", "m12_AbiRegressionTest_Run",
        "m12_SsaOptRegressionTest_Run", "m12_CT_RunAll", "m12_CompilerTestMain_Main", "m12_CompilerFeatureTest_Run",
        "m12_GenericTest_Run", "m12_IteratorTest_Run", "m12_ListTest_Run", "m12_IntMapTest_Run",
        "m12_CSharpCompatibilityTests_Run", "m12_ThreadingTest_Run", "m12_StringObjectTest_Run", "m12_BclTest_Run",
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

// M12.CoreLib.Utf8 (what Magnos uses at every system call) and .NET's
// Encoding.UTF8: every code point, every pair of UTF-16 halves' kinds, every
// sequence of one to three bytes, and a million random byte / character runs.
static unsafe int Utf8AgainstDotNet()
{
    int bad = 0;
    var utf8 = new System.Text.UTF8Encoding(false);
    byte* buf = stackalloc byte[256];
    void Text(string s)
    {
        byte[] want = utf8.GetBytes(s);
        int from = 0;
        int n = M12.CoreLib.Utf8.Encode(s, ref from, buf, 256);
        if (from != s.Length || M12.CoreLib.Utf8.Count(s) != want.Length || !new ReadOnlySpan<byte>(buf, n).SequenceEqual(want))
            bad++;
    }
    void Bytes(ReadOnlySpan<byte> b)
    {
        fixed (byte* p = b)
            if (M12.CoreLib.Utf8.Decode(p, b.Length) != utf8.GetString(b))
                bad++;
    }
    for (int v = 0; v < 0x110000; v++)
        Text(v < 0x10000 ? ((char)v).ToString() : char.ConvertFromUtf32(v));
    char[] kinds = { 'a', '\u0628', '\uD7FF', '\uD800', '\uDBFF', '\uDC00', '\uDFFF', '\uE000' };
    foreach (char a in kinds)
        foreach (char b in kinds)
            foreach (char c in kinds)
                Text(new string(new[] { a, b, c }));
    Span<byte> three = stackalloc byte[3];
    for (int v = 0; v < 0x1000000; v++)
    {
        three[0] = (byte)(v >> 16);
        three[1] = (byte)(v >> 8);
        three[2] = (byte)v;
        if (three[0] < 0x7F)            // ASCII first: the two-byte sequences again
        {
            v |= 0xFFFF;
            continue;
        }
        Bytes(three);
        if (v % 256 == 0)
            Bytes(three[..2]);
    }
    var random = new Random(12);
    byte[] lead = { 0x41, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC1, 0xC2, 0xDF, 0xE0, 0xED, 0xEF, 0xF0, 0xF4, 0xF5 };
    Span<byte> run = stackalloc byte[12];
    for (int i = 0; i < 1000000; i++)
    {
        int n = random.Next(1, 13);
        for (int k = 0; k < n; k++)
            run[k] = lead[random.Next(lead.Length)];
        Bytes(run[..n]);
    }
    return bad;
}

static string FindRepoRoot(string dir)
{
    for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
        if (Directory.Exists(Path.Combine(d.FullName, "bin")) && Directory.Exists(Path.Combine(d.FullName, "os")))
            return d.FullName;
    return dir;
}
