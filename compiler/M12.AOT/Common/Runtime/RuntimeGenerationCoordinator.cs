using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.Runtime;

/// <summary>Runs the runtime generators of the target's CPU, in a fixed order,
/// and checks that every name they use is defined by somebody.</summary>
public static class RuntimeGenerationCoordinator
{
    /// <summary>The unit's runtime files, and the names a method may refer to.</summary>
    public static (List<(string Name, string Text)> Files, RuntimeSymbols Symbols) Generate(
        TargetArchitecture architecture, string unitTag, RuntimeGenerationContext context)
    {
        var sections = new List<(List<string> Defined, SortedSet<string> Needs)>();
        var files = new List<(string, string)>();
        var used = new List<(string Generator, string Name)>();
        foreach (var generator in CpuBackends.For(architecture).CreateRuntimeGenerators())
        {
            var text = new RuntimeText();
            generator.Generate(context, text);
            if (text.IsEmpty)
                continue;
            sections.AddRange(text.Sections());
            used.AddRange(text.Names().Used.Select(n => (generator.Name, n)));
            files.Add(($"m12_objrt_{generator.Name}_{unitTag}", text.File($"M12 runtime, {generator.Name} - see compiler/M12.AOT/Common/Runtime")));
        }

        var symbols = new RuntimeSymbols(context.Runtime, sections);
        foreach (var (generator, name) in used)
            if (!symbols.Known(name) && !name.StartsWith("m12_type_", StringComparison.Ordinal) && !context.BoxMethods.Values.Contains(name))
                throw new InvalidOperationException($"runtime generator '{generator}': nobody defines {name} (RuntimeSymbols.External)");
        return (files, symbols);
    }
}
