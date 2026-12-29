using M12.AOT.Targets;

namespace M12.AOT.CodeGen;

/// <summary>
/// A code-generation backend for one method. The CPU (<see cref="ICpuBackend"/>)
/// builds it from a <see cref="MethodCodeGenRequest"/> (the method's IR,
/// frame, metadata resolvers, exception regions, GC frame metadata, rethrow
/// slots); the compiler core only calls <see cref="Generate"/>. A method the
/// backend cannot compile throws NotSupportedException - the compiler reports
/// it and skips that method. The stack-balance check runs inside Generate (a
/// mismatch is such an exception); its totals over a unit come from
/// <see cref="ICpuBackend.TakeUnitReport"/>. The x64 backend is
/// X64CodeGenerator.
/// </summary>
public interface ICodeGenerator
{
    /// <summary>The method's complete assembly file (NASM for x64).</summary>
    string Generate();
}
