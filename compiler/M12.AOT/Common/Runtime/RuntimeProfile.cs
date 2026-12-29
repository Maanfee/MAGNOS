using System.Reflection.Metadata;
using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.Runtime;

/// <summary>
/// The runtime of one unit: which features its C# may use, and who has them
/// (docs/RuntimeArchitecture.md). The unit names its own kind with
/// [assembly: UnitRuntime(...)]; one without it is a program. The target only
/// says which kinds it takes.
/// </summary>
public abstract class RuntimeProfile
{
    /// <summary>For messages: "kernel".</summary>
    public abstract string Name { get; }

    public abstract RuntimeKind Kind { get; }

    public abstract RuntimeSupport Of(RuntimeCapability capability);

    public bool Has(RuntimeCapability capability) => Of(capability) != RuntimeSupport.Unsupported;

    /// <summary>A block's header says which of its words are references
    /// (docs/GC.md section 12). M12_GC_CONSERVATIVE_KERNEL=1, a diagnostic
    /// switch, builds a kernel without that: every word is scanned.</summary>
    public virtual bool GcLayouts => Environment.GetEnvironmentVariable("M12_GC_CONSERVATIVE_KERNEL") != "1";

    /// <summary>The unit's C# uses the capability: an error when it is not there.</summary>
    public void Require(RuntimeCapability capability)
    {
        if (!Has(capability))
            throw new NotSupportedException(Lacks(capability));
    }

    /// <summary>The error for a capability that is not there.</summary>
    public string Lacks(RuntimeCapability capability) => $"{UseOf(capability)}: the {Name} runtime does not have it";

    private static string UseOf(RuntimeCapability capability) => capability switch
    {
        RuntimeCapability.Allocation => "an object, an array or a boxed value on the heap",
        RuntimeCapability.Exceptions => "an exception, or an operation that can throw one (a signed division, a checked conversion, an array index, a cast)",
        RuntimeCapability.ExceptionFrames => "a try block (also `using`, `lock` and `foreach` over an enumerator)",
        RuntimeCapability.HardwareFaults => "a hardware fault as an exception",
        RuntimeCapability.Threads => "a [ThreadStatic] field",
        RuntimeCapability.LockedStaticConstructors => "a static constructor shared by threads",
        RuntimeCapability.ModuleInitializer => "a module initializer",
        _ => "reflection",
    };

    /// <summary>The unit's profile. md: the assembly as the C# compiler wrote it.</summary>
    public static RuntimeProfile Resolve(MetadataReader md, TargetProfile target)
    {
        RuntimeKind kind = KindOf(md);
        if (!target.Runtimes.Contains(kind))
            throw new NotSupportedException($"target '{target.Name}' takes units of the kind {string.Join(" or ", target.Runtimes)}; "
                + $"this one is {kind} ([assembly: UnitRuntime(...)]; without it a unit is a Program)");
        return kind switch
        {
            RuntimeKind.Kernel => new KernelRuntime(),
            RuntimeKind.Loader => new LoaderRuntime(),
            _ => new ProgramRuntime(),
        };
    }

    private static RuntimeKind KindOf(MetadataReader md)
    {
        foreach (var h in md.GetAssemblyDefinition().GetCustomAttributes())
        {
            var ca = md.GetCustomAttribute(h);
            if (ca.Constructor.Kind != HandleKind.MemberReference
                || md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent is not { Kind: HandleKind.TypeReference } type)
                continue;
            var tr = md.GetTypeReference((TypeReferenceHandle)type);
            if (md.GetString(tr.Name) != nameof(UnitRuntimeAttribute) || md.GetString(tr.Namespace) != typeof(UnitRuntimeAttribute).Namespace)
                continue;
            // the value: prolog 1, the enum (int32) (ECMA-335 II.23.3)
            var r = md.GetBlobReader(ca.Value);
            if (r.ReadUInt16() == 1 && (RuntimeKind)r.ReadInt32() is var kind && Enum.IsDefined(kind))
                return kind;
            throw new NotSupportedException("[assembly: UnitRuntime(...)] cannot be read");
        }
        return RuntimeKind.Program;
    }
}

public sealed class KernelRuntime : RuntimeProfile
{
    public override string Name => "kernel";
    public override RuntimeKind Kind => RuntimeKind.Kernel;
    public override RuntimeSupport Of(RuntimeCapability capability) =>
        capability is RuntimeCapability.Allocation or RuntimeCapability.Exceptions ? RuntimeSupport.External : RuntimeSupport.Unsupported;
}

public sealed class ProgramRuntime : RuntimeProfile
{
    public override string Name => "program";
    public override RuntimeKind Kind => RuntimeKind.Program;
    public override bool GcLayouts => true;
    public override RuntimeSupport Of(RuntimeCapability capability) =>
        capability is RuntimeCapability.Allocation or RuntimeCapability.Exceptions or RuntimeCapability.Threads ? RuntimeSupport.External : RuntimeSupport.Generated;
}

/// <summary>The EFI loader: it runs on the firmware, with nothing below it.</summary>
public sealed class LoaderRuntime : RuntimeProfile
{
    public override string Name => "loader";
    public override RuntimeKind Kind => RuntimeKind.Loader;
    public override bool GcLayouts => false;        // no heap, so no block to describe
    public override RuntimeSupport Of(RuntimeCapability capability) => RuntimeSupport.Unsupported;
}
