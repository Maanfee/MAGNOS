using M12.AOT.CodeGen;
using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.X64;

/// <summary>
/// The Microsoft x64 calling convention: UEFI firmware's, and Windows's. A
/// target names it as its UnmanagedAbi; X64Unmanaged.cs writes the code on both
/// sides of the border.
///   - arguments 0..3 in rcx, rdx, r8, r9; the rest on the stack from [rsp + 32]
///     at the call, above 32 bytes of shadow space the callee may use;
///   - rsp 16-byte aligned at the call, the direction flag clear;
///   - the result in rax;
///   - the callee keeps rbx, rbp, rsi, rdi, r12-r15 and xmm6-xmm15.
/// The first four registers are those of Magnos's own convention (X64Abi). That
/// one has no shadow space and no alignment, and its callee keeps rbp only.
/// </summary>
public sealed class MicrosoftX64Abi : TargetAbi
{
    public static readonly MicrosoftX64Abi Instance = new();

    MicrosoftX64Abi() { }

    public override string Name => "microsoft-x64";

    public override TargetArchitecture Architecture => TargetArchitecture.X64;

    public override int MaxArgCount => X64Abi.MaxArgCount;

    public const int ShadowBytes = 32;

    /// <summary>What a callee keeps besides rbp.</summary>
    public static readonly string[] KeptRegs = { "rbx", "rsi", "rdi", "r12", "r13", "r14", "r15" };
    public const int FirstKeptXmm = 6, KeptXmms = 10;
}
