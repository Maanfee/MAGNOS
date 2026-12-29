using M12.AOT.CodeGen;
using M12.AOT.Intrinsics;
using M12.AOT.Targets;

namespace M12.AOT;

/// <summary>
/// The command line:
///   M12AOT [options] &lt;dll&gt; [output-dir]
///   M12AOT [options] &lt;dll&gt; -o &lt;out&gt; [&lt;dll&gt; -o &lt;out&gt; ...]
/// An output that ends in .tar: the unit's .asm files in that one archive
/// (Output/NasmOutput.cs). The options may stand anywhere and apply to every job:
///   -O1            default: the SSA optimizer pipeline (ConstProp, CopyProp,
///                  StrengthReduction, CSE, DceLocals) runs on every method
///                  that passes its gates
///   -O0            the pipeline is off - same IR, no rewriting. The point of
///                  having both: the same program built twice must behave
///                  identically (`test opt` in M12 runs CTEST.ELF (-O1) and
///                  CTEST0.ELF (-O0) and compares their output byte for byte;
///                  any difference is a compiler bug in the optimizer).
///   --target &lt;id&gt;  a target of Targets/TargetResolver.cs; without it,
///                  TargetResolver.DefaultTarget ("magnos")
///   -r &lt;file.dll&gt;  an assembly a unit references (C# roadmap 4.2,
///                  Assemblies/AssemblyMerger.cs); one that is beside the
///                  unit's dll is found without it
/// </summary>
internal sealed class CompilerOptions
{
    public bool Optimize { get; private set; } = true;
    public TargetProfile Target { get; private set; } = null!;      // (Parse gives no options without one)
    public List<string> References { get; } = new();
    public List<(string Dll, string OutDir)> Jobs { get; private set; } = new();
    /// <summary>The compiler runtime's methods by name: one table for every unit.</summary>
    public IReadOnlyDictionary<(string Type, string Method), (string Label, int ArgCount, bool ReturnsVoid)> Intrinsics { get; } = IntrinsicRegistry.Build();

    /// <summary>Null: a command line that asks for nothing that can be done - the reason was printed.</summary>
    public static CompilerOptions? Parse(string[] args)
    {
        var options = new CompilerOptions();
        string? targetId = null;
        var jobArgs = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "-O0")
                options.Optimize = false;
            else if (a == "-O1")
                options.Optimize = true;
            else if (a == "--target")
            {
                if (i + 1 >= args.Length)
                    return Refuse("--target needs a target identifier (supported: " + string.Join(", ", TargetResolver.KnownTargets) + ")");
                targetId = args[++i];
            }
            else if (a == "-r")
            {
                if (i + 1 >= args.Length)
                    return Refuse("-r needs an assembly file");
                options.References.Add(args[++i]);
            }
            else
                jobArgs.Add(a);
        }
        Console.WriteLine(options.Optimize ? "Optimization: -O1 (SSA pipeline on)" : "Optimization: -O0 (SSA pipeline off)");

        try
        {
            var target = options.Target = TargetResolver.Resolve(targetId ?? TargetResolver.DefaultTarget);
            Console.WriteLine("Target: " + target.Name + (targetId == null ? " (default)" : "") + ", architecture: " + target.Architecture + ", calling convention: " + target.Abi.Name);
            // a code-generation backend for that architecture and calling convention (ICpuBackend),
            // checked once here: otherwise every method would fail on its own
            CpuBackends.For(target.Architecture).EnsureSupported(target.Abi, target.UnmanagedAbi);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Refuse(ex.Message);
        }

        try
        {
            options.Jobs = ParseJobs(jobArgs);
        }
        catch (ArgumentException ex)
        {
            Refuse(ex.Message);
            PrintUsage();
            Console.WriteLine("Example:");
            Console.WriteLine("  M12.AOT.exe M12.Kernel.dll -o asm M12.User.dll -o asm/user");
            return null;
        }
        if (options.Jobs.Count == 0)
        {
            PrintUsage();
            return null;
        }
        return options;
    }

    private static List<(string Dll, string OutDir)> ParseJobs(List<string> a)
    {
        var jobs = new List<(string, string)>();
        if (a.Count == 0)
            return jobs;
        if (!a.Contains("-o"))
        {
            jobs.Add((a[0], a.Count >= 2 ? a[1] : "asm"));
            return jobs;
        }
        int i = 0;
        while (i < a.Count)
        {
            string dll = a[i++];
            if (dll == "-o")
                throw new ArgumentException("Expected dll path before -o");
            if (i >= a.Count || a[i] != "-o")
                throw new ArgumentException("Expected -o after '" + dll + "'");
            i++;
            if (i >= a.Count)
                throw new ArgumentException("Missing output dir for '" + dll + "'");
            jobs.Add((dll, a[i++]));
        }
        // the second would replace the first
        if (jobs.GroupBy(j => Path.TrimEndingDirectorySeparator(Path.GetFullPath(j.Item2)), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
            throw new ArgumentException("Two units have the same output, '" + same.First().Item2 + "'");
        return jobs;
    }

    private static CompilerOptions? Refuse(string why)
    {
        Console.WriteLine("Error: " + why);
        return null;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Usage:");
        Console.WriteLine("  M12.AOT [--target <id>] [-O0|-O1] <dll> [output-dir]");
        Console.WriteLine("  M12.AOT [--target <id>] [-O0|-O1] <dll> -o <dir> [<dll> -o <dir> ...]");
    }
}
