using M12.AOT.CodeGen;
using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.X64;

/// <summary>
/// Magnos's own x64 calling convention (<see cref="X64Abi"/>: rcx, rdx, r8,
/// r9, then the stack; rax; no shadow space) as the <see cref="TargetAbi"/>
/// the compiler core sees. The only one the x64 backend compiles methods with
/// (<see cref="X64Backend.EnsureSupported"/>).
/// </summary>
public sealed class M12X64Abi : TargetAbi
{
    public static readonly M12X64Abi Instance = new();

    M12X64Abi() { }

    public override string Name => "m12-x64";

    public override TargetArchitecture Architecture => TargetArchitecture.X64;

    public override int MaxArgCount => X64Abi.MaxArgCount;
}
