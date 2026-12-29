using M12.AOT.Runtime;
using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.X64;

// MAGNOS (target "magnos", TargetResolver.cs; the default) on x64. Used for every
// unit of a run, the kernel (M12.Kernel.dll) and user programs
// (M12.User.dll) alike.
public sealed class KernelProfile : TargetProfile
{
    public override string Name => "magnos";

    public override TargetArchitecture Architecture => TargetArchitecture.X64;

    public override TargetAbi Abi => M12X64Abi.Instance;

    public override IReadOnlyList<RuntimeKind> Runtimes { get; } = new[] { RuntimeKind.Program, RuntimeKind.Kernel };
}
