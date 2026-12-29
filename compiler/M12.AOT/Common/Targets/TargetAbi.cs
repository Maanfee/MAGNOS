using M12.Compiler.Core;

namespace M12.AOT.Targets;

// A calling convention, as far as the compiler core needs one: three
// separate things describe a target -
//   Architecture  the CPU (TargetArchitecture);
//   Backend       what writes its machine code (CodeGen/ICodeGenerator.cs,
//                 picked by ICpuBackend);
//   ABI           how a compiled method passes arguments, returns a value and
//                 uses the stack (this class; TargetProfile.Abi).
// An ABI belongs to one CPU, but a CPU may have several: two targets can both
// be X64 and call differently. So an ABI is never derived from the
// architecture: the profile names it, and the backend
// is asked whether it implements it.
//
// The core only decides which signatures it accepts, so only that is here.
// One rule is the core's for every ABI: what does not fit a slot of the
// evaluation stack (IL/StackSlot.cs) is passed by address and returned through
// a hidden last argument. A backend never gets it in registers.
// Registers, stack slots and frame offsets are the backend's (Arch/X64/
// CodeGen/X64Abi.cs for x64). The runtime routines of Arch/X64/Runtime follow
// m12-x64 literally: a second convention on x64 needs those too, not only a
// second code generator.
public abstract class TargetAbi
{
    // For messages and the log, e.g. "m12-x64".
    public abstract string Name { get; }

    // The CPU whose registers it names. TargetResolver refuses a profile
    // whose own architecture is another one.
    public abstract TargetArchitecture Architecture { get; }

    // The most arguments a method can take - with `this` and, for a struct
    // returned through the caller's buffer, that hidden argument.
    public abstract int MaxArgCount { get; }
}
