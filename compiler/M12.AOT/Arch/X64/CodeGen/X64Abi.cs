using M12.AOT.CodeGen;

namespace M12.AOT.X64;

/// <summary>
/// The M12 x64 calling convention for M12-to-M12 calls (call/callvirt/newobj's
/// constructor call). Centralizes register lists and arg-slot math so EmitCall
/// and EmitNewObj cannot drift apart.
///
/// Convention:
///   - args 0..3 (including `this` for instance methods) pass in
///     rcx, rdx, r8, r9 as full 64-bit registers, regardless of the
///     parameter's real declared width (see EmitPrologue's comment for
///     why spilling the full 64 bits is always safe).
///   - args 4 and up pass on the real stack, ordered so arg4 ends up closest
///     to the return address: [rbp+16]=arg4, [rbp+24]=arg5, ... (see
///     EmitCall), up to MaxArgCount arguments in all.
///   - return value in rax.
///   - no shadow space (this is not the Windows ABI, despite reusing its
///     register order) - callee spills its own register args wherever its
///     frame layout wants them (see EmitPrologue).
/// </summary>
public static class X64Abi
{
    public const int RegisterArgCount = 4;
    // The first 4 are register-passed (ArgRegs64), the rest stack-passed.
    // The stack part is placed by pushing copies (EmitPushStackArgsForCall),
    // which has no limit of its own; AbiMatrixTest covers 0..8 explicit
    // arguments for every call kind.
    public const int MaxArgCount = 16;

    public static readonly string[] ArgRegs64 = { "rcx", "rdx", "r8", "r9" };

    /// <summary>Signed byte offset from rbp for argument `index`'s home slot.
    /// Register args (index &lt; 4) are spilled here by EmitPrologue; stack-passed
    /// args (index >= 4) already live here on entry - see EmitCall.</summary>
    public static int ArgFrameOffset(int index)
    {
        if (index < RegisterArgCount)
            return -(8 * (index + 1));
        return 16 + 8 * (index - RegisterArgCount);
    }

    public static string ArgAddr(int index)
    {
        int off = ArgFrameOffset(index);
        return off < 0 ? $"[rbp{off}]" : $"[rbp+{off}]";
    }

    public static int Align16(int bytes) => (bytes + 15) & ~15;

    // -------------------------------------------------------------------------
    // Call lowering — shared classification for EmitCall / EmitNewObj
    // -------------------------------------------------------------------------

    /// <summary>
    /// Result of classifying a call's argument list under this ABI.
    /// Both EmitCall and EmitNewObj (constructor call half) use this so
    /// register/stack splits cannot diverge again.
    /// </summary>
    public readonly struct CallSignature
    {
        /// <summary>Total arguments in the list being classified
        /// (for a normal call: all args including this; for newobj: only the
        /// explicit ctor params — this is supplied later into rcx).</summary>
        public int TotalArgs { get; init; }

        /// <summary>How many of TotalArgs go in registers.</summary>
        public int RegisterArgs { get; init; }

        /// <summary>How many of TotalArgs are stack-passed.</summary>
        public int StackArgs { get; init; }

        /// <summary>First index into <see cref="ArgRegs64"/> used for this
        /// list (0 for a normal call; 1 for newobj explicit params so rcx
        /// stays free for this).</summary>
        public int RegisterArgBase { get; init; }

        /// <summary>Byte size of the original IL-stack arg region
        /// (TotalArgs * 8).</summary>
        public int ArgsRegionBytes => TotalArgs * 8;
    }

    /// <summary>Classify a normal call/callvirt (arg0 may be this).</summary>
    public static CallSignature ClassifyCall(int totalArgCount)
    {
        if (totalArgCount < 0)
            throw new ArgumentOutOfRangeException(nameof(totalArgCount));
        if (totalArgCount > MaxArgCount)
            throw new NotSupportedException(
                $"Call has {totalArgCount} arguments; maximum is {MaxArgCount}");

        int reg = Math.Min(totalArgCount, RegisterArgCount);
        return new CallSignature
        {
            TotalArgs = totalArgCount,
            RegisterArgs = reg,
            StackArgs = totalArgCount - reg,
            RegisterArgBase = 0,
        };
    }

    /// <summary>
    /// Classify a newobj constructor's *explicit* parameters only.
    /// Slot 0 / rcx is reserved for the allocated this, loaded after
    /// m12_rt_alloc — so at most RegisterArgCount-1 explicit params fit in
    /// registers (rdx/r8/r9).
    /// </summary>
    public static CallSignature ClassifyNewObjExplicit(int explicitParamCount)
    {
        if (explicitParamCount < 0)
            throw new ArgumentOutOfRangeException(nameof(explicitParamCount));
        int totalWithThis = explicitParamCount + 1;
        if (totalWithThis > MaxArgCount)
            throw new NotSupportedException(
                $"Constructor has {explicitParamCount} explicit parameters (+ this = {totalWithThis} total); maximum is {MaxArgCount}");

        int availableRegs = RegisterArgCount - 1; // rcx reserved for this
        int reg = Math.Min(explicitParamCount, availableRegs);
        return new CallSignature
        {
            TotalArgs = explicitParamCount,
            RegisterArgs = reg,
            StackArgs = explicitParamCount - reg,
            RegisterArgBase = 1,
        };
    }

    /// <summary>
    /// Byte offset from current rsp to argument i, when args sit on the stack
    /// in push order (arg0 deepest / highest address, last arg at [rsp]).
    /// Same formula EmitCall and EmitNewObj both used independently before.
    /// </summary>
    public static int ArgOffsetFromRsp(int argIndex, int totalArgs) =>
        8 * (totalArgs - 1 - argIndex);
}
