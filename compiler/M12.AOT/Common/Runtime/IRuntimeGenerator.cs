using M12.AOT.Targets;

namespace M12.AOT.Runtime;

/// <summary>Writes one group of runtime routines as one file. It does not
/// compile C# methods (ICodeGenerator does).</summary>
public interface IRuntimeGenerator
{
    /// <summary>Part of the file's name: m12_objrt_&lt;name&gt;_&lt;unit&gt;.asm.</summary>
    string Name { get; }

    /// <summary>Adds nothing when the unit's runtime does not have the group.</summary>
    void Generate(RuntimeGenerationContext context, RuntimeText text);
}

/// <summary>All a runtime generator may know of the unit.</summary>
public sealed class RuntimeGenerationContext
{
    public required RuntimeProfile Runtime { get; init; }

    public required TargetAbi Abi { get; init; }

    /// <summary>(namespace, name) of a corlib type -> its descriptor's label.</summary>
    public required Func<string, string, string> TypeDescriptor { get; init; }

    /// <summary>"Double/ToString" -> the M12.CoreLib method behind that slot of a boxed
    /// double / float; empty in a unit without them.</summary>
    public required IReadOnlyDictionary<string, string> BoxMethods { get; init; }
}
