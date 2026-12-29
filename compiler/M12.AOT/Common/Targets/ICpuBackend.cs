using M12.AOT.CodeGen;
using M12.AOT.Intrinsics;
using M12.AOT.Runtime;
using M12.Compiler.Core;

namespace M12.AOT.Targets;

/// <summary>
/// All the compiler asks of one CPU. Its folder is Arch/&lt;CPU&gt;, and nothing in
/// Common names a CPU: Arch/CpuBackends.cs is the list of them.
/// </summary>
public interface ICpuBackend
{
    TargetArchitecture Architecture { get; }

    /// <summary>The targets that run on it: `--target` identifier -> profile. An
    /// identifier belongs to one CPU.</summary>
    IReadOnlyList<(string Id, Func<TargetProfile> Create)> Targets { get; }

    /// <summary>Throws when it does not implement <paramref name="abi"/> or, at the
    /// border to other code, <paramref name="unmanagedAbi"/> (one CPU can have
    /// several calling conventions). The compiler calls it once, before compiling
    /// anything: otherwise every method would fail on its own - or, with the wrong
    /// convention, compile into calls nobody understands.</summary>
    void EnsureSupported(TargetAbi abi, TargetAbi? unmanagedAbi);

    /// <summary>The code generator of one method.</summary>
    ICodeGenerator CreateGenerator(MethodCodeGenRequest request);

    /// <summary>Its checks over the unit just compiled, as one log line (x64: the
    /// stack-balance totals); the next unit's totals start from zero.</summary>
    string TakeUnitReport();

    /// <summary>The instructions of the intrinsic `name` ([Intrinsic]), null = there is none.</summary>
    InlineCode? FindIntrinsic(string name);

    /// <summary>The runtime's routines, in a fixed order: each refers only to groups before it.</summary>
    IReadOnlyList<IRuntimeGenerator> CreateRuntimeGenerators();

    /// <summary>The runtime code there is one of a method, a type or a unit.</summary>
    IRuntimeStubs Stubs { get; }
}
