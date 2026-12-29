using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using M12.AOT.Assemblies;
using M12.AOT.Generics;
using M12.AOT.IL;
using M12.AOT.Output;
using M12.AOT.Runtime;
using M12.AOT.Targets;

namespace M12.AOT.Compilation;

/// <summary>
/// One assembly being compiled: its image as the compiler's steps read it (the
/// assemblies it references merged in, every generic type and method closed),
/// what kind of unit it is, and where its output goes. Read only once opened.
/// </summary>
internal sealed class CompilationUnit : IDisposable
{
    private CompilationUnit(string tag, UnitReferences output, CompilerOptions options, RuntimeProfile runtime, PEReader image,
        IReadOnlyDictionary<int, (int Def, byte[] Variance, int[] Args)> variantTypes)
    {
        Tag = tag;
        Output = output;
        Options = options;
        Runtime = runtime;
        PeReader = image;
        Reader = image.GetMetadataReader();
        VariantTypes = variantTypes;
        Stubs = CpuBackends.For(options.Target.Architecture).Stubs;
    }

    /// <summary>The assembly's name as a part of labels and of the output's names.</summary>
    public string Tag { get; }
    public UnitReferences Output { get; }
    public CompilerOptions Options { get; }
    public TargetProfile Target => Options.Target;
    public RuntimeProfile Runtime { get; }
    public IRuntimeStubs Stubs { get; }
    public PEReader PeReader { get; }
    public MetadataReader Reader { get; }
    /// <summary>The closed variant types (`out T` / `in T`): GenericVariance.</summary>
    public IReadOnlyDictionary<int, (int Def, byte[] Variance, int[] Args)> VariantTypes { get; }

    public static CompilationUnit Open(string dllPath, IOutputWriter output, CompilerOptions options)
    {
        string unitTag = Path.GetFileNameWithoutExtension(dllPath).Replace(".", "_").Replace("-", "_");
        if (unitTag.Length > 24)
            unitTag = unitTag.Substring(0, 24);

        // Real generics (Generics/GenericInstantiator.cs): a unit with generic
        // definitions is specialized first - every instantiation it uses becomes
        // a closed, ordinary TypeDef / MethodDef in a rewritten image, which
        // every step reads exactly like Roslyn's own output. A unit
        // without generics is read as it is (null = no rewrite).
        // M12AOT_GENERICS_DUMP=<file> saves the rewritten image (for ildasm etc.).
        byte[] dllImage = File.ReadAllBytes(dllPath);
        // kernel, program or loader: the unit says it itself (Runtime/RuntimeProfile.cs)
        RuntimeProfile runtime;
        using (var original = new PEReader(ImmutableArray.Create(dllImage)))
            runtime = RuntimeProfile.Resolve(original.GetMetadataReader(), options.Target);
        Console.WriteLine($"Unit: {unitTag} ({runtime.Name})");
        // the assemblies it references become part of it (C# roadmap 4.2)
        dllImage = AssemblyMerger.Merge(dllPath, dllImage, options.References, Console.WriteLine) ?? dllImage;
        byte[]? instantiated = GenericInstantiator.Expand(dllImage, Console.WriteLine);
        var variantTypes = GenericInstantiator.LastVariance.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (instantiated != null && Environment.GetEnvironmentVariable("M12AOT_GENERICS_DUMP") is { Length: > 0 } dumpPath)
            File.WriteAllBytes(dumpPath, instantiated);
        var unit = new CompilationUnit(unitTag, new UnitReferences(output), options, runtime, new PEReader(ImmutableArray.Create(instantiated ?? dllImage)), variantTypes);
        EnumTypes.Collect(unit.Reader);
        Sig.Collect(unit.Reader);
        return unit;
    }

    public void Dispose() => PeReader.Dispose();
}
