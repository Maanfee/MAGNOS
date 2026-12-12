// Generates compiler/CompilerTests.Host/AbiMatrixTest.cs
using System.Text;

string[] T = { "int", "long", "uint", "ulong", "AmBox", "int[]", "AmPair" };
string[] TN = { "int", "long", "uint", "ulong", "object", "array", "struct" };
string[] F = { "FI", "FL", "FU", "FQ", "FO", "FA", "FS" };
const int NT = 7;          // + column 7 = mixed
const int MAXN = 8;
const int DEPTH = 3;

string TypeAt(int col, int n, int k) => col < NT ? T[col] : T[(k + n) % NT];
int TypeIdxAt(int col, int n, int k) => col < NT ? col : (k + n) % NT;
string Suffix(int col, int n) => n == 0 ? "0" : (col < NT ? TN[col] : "mixed") + "_" + n;
IEnumerable<(int col, int n)> Sigs()
{
    yield return (0, 0);
    for (int n = 1; n <= MAXN; n++)
        for (int col = 0; col <= NT; col++)
            yield return (col, n);
}
string Params(int col, int n) => string.Join(", ", Enumerable.Range(0, n).Select(k => $"{TypeAt(col, n, k)} a{k}"));
string FoldExpr(int col, int n, Func<int, string> argName)
{
    if (n == 0) return "0";
    return string.Join(" + ", Enumerable.Range(0, n).Select(k => $"AbiMatrixTest.{F[TypeIdxAt(col, n, k)]}({argName(k)}) * {2 * k + 3}"));
}
// struct params: the callee scribbles over its own copy after folding
string Scribble(int col, int n)
{
    var sb = new StringBuilder();
    for (int k = 0; k < n; k++)
        if (TypeIdxAt(col, n, k) == 6)
            sb.Append($"        a{k}.A = 0; a{k}.B = 0;\n");
    return sb.ToString();
}

var o = new StringBuilder();
o.Append(@"namespace M12.CompilerTests;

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
");
foreach (var (col, n) in Sigs())
    o.Append($"    public int M_{Suffix(col, n)}({Params(col, n)})\n    {{\n        int r = Seed + {FoldExpr(col, n, k => "a" + k)};\n{Scribble(col, n)}        return r;\n    }}\n");
o.Append("}\n\npublic class AmVBase\n{\n");
foreach (var (col, n) in Sigs())
    o.Append($"    public virtual int V_{Suffix(col, n)}({Params(col, n)}) {{ return -1; }}\n");
o.Append("}\n\npublic sealed class AmVImpl : AmVBase\n{\n");
foreach (var (col, n) in Sigs())
    o.Append($"    public override int V_{Suffix(col, n)}({Params(col, n)})\n    {{\n        int r = 13 + {FoldExpr(col, n, k => "a" + k)};\n{Scribble(col, n)}        return r;\n    }}\n");
o.Append("}\n\n");
foreach (var (col, n) in Sigs())
    o.Append($"public sealed class AmC_{Suffix(col, n)}\n{{\n    public int R;\n    public AmC_{Suffix(col, n)}({Params(col, n)})\n    {{\n        R = 17 + {FoldExpr(col, n, k => "a" + k)};\n{Scribble(col, n).Replace("        ", "        ")}    }}\n}}\n\n");

o.Append(@"public static class AbiMatrixTest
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
            CT.FailValues(""AbiMatrixTest"", kind, id, expected, actual);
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

");
// static + recursive methods
foreach (var (col, n) in Sigs())
    o.Append($"    private static int S_{Suffix(col, n)}({Params(col, n)})\n    {{\n        int r = 7 + {FoldExpr(col, n, k => "a" + k)};\n{Scribble(col, n)}        return r;\n    }}\n");
foreach (var (col, n) in Sigs())
{
    bool rotate = col < NT && n > 1;
    string recArgs = rotate
        ? string.Join(", ", Enumerable.Range(0, n).Select(k => "a" + ((k + 1) % n)))
        : string.Join(", ", Enumerable.Range(0, n).Select(k => "a" + k));
    o.Append($"    private static int Rc_{Suffix(col, n)}({Params(col, n)})\n    {{\n        if (recLeft <= 0)\n        {{\n            int r = {FoldExpr(col, n, k => "a" + k)};\n{Scribble(col, n).Replace("        ", "            ")}            return r;\n        }}\n        recLeft = recLeft - 1;\n        return Rc_{Suffix(col, n)}({recArgs}) + 1;\n    }}\n");
}

string ValueExpr(int ti, int k) => ti switch
{
    0 => $"VI({k})", 1 => $"VL({k})", 2 => $"VU({k})", 3 => $"VQ({k})", 4 => $"VO({k})", 5 => $"VA({k})", _ => ""
};
// call-site block: declare a0..a{n-1}, call, then the inline expected fold
string CallBlock(string kind, int col, int n, string callExpr, int marker, bool recursive)
{
    var sb = new StringBuilder();
    sb.Append("        {\n");
    for (int k = 0; k < n; k++)
    {
        int ti = TypeIdxAt(col, n, k);
        if (ti == 6)
        {
            sb.Append($"            AmPair a{k};\n            a{k}.A = VL({k});\n            a{k}.B = ~VL({k + 9});\n");
        }
        else
            sb.Append($"            {T[ti]} a{k} = {ValueExpr(ti, k)};\n");
    }
    if (recursive)
        sb.Append($"            recLeft = {DEPTH};\n");
    sb.Append($"            int got = 1000 + {callExpr};\n");
    string expFold;
    if (recursive && col < NT && n > 1)
        expFold = FoldExpr(col, n, k => "a" + ((k + DEPTH) % n));
    else
        expFold = FoldExpr(col, n, k => "a" + k);
    int extra = recursive ? DEPTH : 0;
    sb.Append($"            int exp = 1000 + {marker + extra} + {expFold};\n");
    int typeId = n == 0 ? 0 : col;
    sb.Append($"            Check(\"{kind}\", {n * 10 + typeId}, exp, got);\n");
    sb.Append("        }\n");
    return sb.ToString();
}
string ArgList(int n) => string.Join(", ", Enumerable.Range(0, n).Select(k => "a" + k));

o.Append("    private static void RunStatic()\n    {\n");
foreach (var (col, n) in Sigs()) o.Append(CallBlock("static", col, n, $"S_{Suffix(col, n)}({ArgList(n)})", 7, false));
o.Append("    }\n\n    private static void RunInstance()\n    {\n        AmInst inst = new AmInst();\n        inst.Seed = 11;\n");
foreach (var (col, n) in Sigs()) o.Append(CallBlock("instance", col, n, $"inst.M_{Suffix(col, n)}({ArgList(n)})", 11, false));
o.Append("    }\n\n    private static AmVBase MakeV()\n    {\n        return new AmVImpl();\n    }\n\n    private static void RunVirtual()\n    {\n        AmVBase vb = MakeV();\n");
foreach (var (col, n) in Sigs()) o.Append(CallBlock("virtual", col, n, $"vb.V_{Suffix(col, n)}({ArgList(n)})", 13, false));
o.Append("    }\n\n    private static void RunCtor()\n    {\n");
foreach (var (col, n) in Sigs())
{
    // bind the newobj result to a local first (see AbiRegressionTest: a
    // chained new X(...).R compiles to a shape this compiler rejects)
    string blk = CallBlock("constructor", col, n, $"Ctor_{Suffix(col, n)}({ArgList(n)})", 17, false);
    o.Append(blk);
}
o.Append("    }\n\n");
foreach (var (col, n) in Sigs())
    o.Append($"    private static int Ctor_{Suffix(col, n)}({Params(col, n)})\n    {{\n        AmC_{Suffix(col, n)} c = new AmC_{Suffix(col, n)}({ArgList(n)});\n        return c.R;\n    }}\n");
o.Append("\n    private static void RunRecursive()\n    {\n");
foreach (var (col, n) in Sigs()) o.Append(CallBlock("recursive", col, n, $"Rc_{Suffix(col, n)}({ArgList(n)})", 0, true));
o.Append("    }\n}\n");

File.WriteAllText(args[0], o.ToString());
Console.WriteLine("written " + o.Length + " chars");
