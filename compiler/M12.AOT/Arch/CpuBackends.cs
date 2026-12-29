using M12.AOT.X64;
using M12.Compiler.Core;

namespace M12.AOT.Targets;

/// <summary>
/// The CPUs the compiler can generate code for: the only place that names them.
/// A new one is a folder next to X64, and a line here. One without a backend is
/// the same clear error everywhere.
/// </summary>
public static class CpuBackends
{
    public static readonly IReadOnlyList<ICpuBackend> All = new ICpuBackend[] { new X64Backend() };

    public static ICpuBackend For(TargetArchitecture architecture) =>
        All.FirstOrDefault(b => b.Architecture == architecture)
        ?? throw new NotSupportedException(
            $"no code generator for target architecture '{architecture}' (supported: {string.Join(", ", All.Select(b => b.Architecture))})");
}
