namespace M12.Compiler.Core;

// The CPU a target runs on - separate from the target itself (the platform:
// TargetProfile.Name, e.g. "magnos"). The code generator (Arch/X64/CodeGen/X64*.cs)
// produces x64 only, so X64 is the only value.
public enum TargetArchitecture
{
    X64,
}
