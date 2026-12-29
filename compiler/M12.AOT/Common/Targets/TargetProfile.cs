using M12.Compiler.Core;

namespace M12.AOT.Targets;

// What the compiler needs to know about the system it compiles for: the
// platform's identity (Name, the identifier TargetResolver knows it by), the
// CPU architecture it runs on (Architecture), the calling convention its code
// uses (Abi), and which kinds of unit it takes (Runtimes). Code generation, the runtime
// (Runtime/RuntimeProfile.cs) and GC are not part of a profile; Architecture only states which CPU the target is.
public abstract class TargetProfile
{
    public abstract string Name { get; }

    public abstract TargetArchitecture Architecture { get; }

    // Stated by the target, not derived from Architecture (TargetAbi.cs).
    public abstract TargetAbi Abi { get; }

    // The convention of code that is not Magnos's: what a `delegate* unmanaged`
    // calls and what calls an [UnmanagedCallersOnly] method. Null: there is
    // none, and using either is an error.
    public virtual TargetAbi? UnmanagedAbi => null;

    // The kinds of unit it takes; the unit names its own ([assembly: UnitRuntime]).
    // Another kind is an error before anything is compiled.
    public abstract IReadOnlyList<RuntimeKind> Runtimes { get; }

    // Is the output linked with a linker script of ours (build.sh make_ld,
    // linker.ld)? Then every string literal has a section of its own, so that
    // the linker drops the unused ones (CodeGen/StaticDataGenerator.cs), and it gathers the
    // array type descriptors (TypeDescriptorWriter.EmitArrayTypes). Not the EFI loader
    // (PE: each would stay a section of the file).
    public virtual bool LinkerSections => true;
}
