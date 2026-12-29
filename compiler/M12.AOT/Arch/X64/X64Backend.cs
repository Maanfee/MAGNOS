using M12.AOT.CodeGen;
using M12.AOT.Intrinsics;
using M12.AOT.Runtime;
using M12.AOT.Targets;
using M12.Compiler.Core;

namespace M12.AOT.X64;

/// <summary>x64: what the compiler core asks of the CPU, answered by the classes of this folder.</summary>
public sealed class X64Backend : ICpuBackend
{
    public TargetArchitecture Architecture => TargetArchitecture.X64;

    public IReadOnlyList<(string Id, Func<TargetProfile> Create)> Targets { get; } = new (string, Func<TargetProfile>)[]
    {
        ("magnos", () => new KernelProfile()),
        ("magnos-efi", () => new EfiLoaderProfile()),
    };

    public void EnsureSupported(TargetAbi abi, TargetAbi? unmanagedAbi)
    {
        if (abi is not M12X64Abi)
            throw new NotSupportedException(
                $"the {Architecture} code generator does not implement the calling convention '{abi.Name}' (supported: {M12X64Abi.Instance.Name})");
        if (unmanagedAbi is not (null or MicrosoftX64Abi))
            throw new NotSupportedException(
                $"the {Architecture} code generator cannot call code with the calling convention '{unmanagedAbi.Name}' (supported: {MicrosoftX64Abi.Instance.Name})");
    }

    public ICodeGenerator CreateGenerator(MethodCodeGenRequest request) => new X64CodeGenerator(request);

    public string TakeUnitReport() => X64CodeGenerator.TakeStackReport();

    public InlineCode? FindIntrinsic(string name) => X64Intrinsics.Find(name);

    public IReadOnlyList<IRuntimeGenerator> CreateRuntimeGenerators() => new IRuntimeGenerator[]
    {
        new ExceptionDispatchRuntimeGenerator(), new ExceptionRuntimeGenerator(), new TypeSystemRuntimeGenerator(), new StringRuntimeGenerator(), new ObjectRuntimeGenerator(),
        new BoxedFloatRuntimeGenerator(), new ArrayRuntimeGenerator(), new DelegateRuntimeGenerator(), new HardwareFaultRuntimeGenerator(),
        new CctorRuntimeGenerator(),
    };

    public IRuntimeStubs Stubs { get; } = new X64RuntimeStubs();
}
