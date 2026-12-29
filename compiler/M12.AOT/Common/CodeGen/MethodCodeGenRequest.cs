using M12.AOT.IL;
using M12.AOT.Intrinsics;
using M12.AOT.IR;

namespace M12.AOT.CodeGen;

/// <summary>
/// Everything a code-generation backend gets for one method, filled by the
/// compiler (Compilation/MethodCompiler.cs): the method's frame, its IR, the
/// metadata resolvers (call targets, fields, constructors, strings, types,
/// layouts), its exception regions, the IL stack depths the stack-balance
/// check compares against, GC frame metadata and rethrow slots. A resolver
/// throws NotSupportedException for what it cannot resolve. Defaults are a
/// method without exception regions, GC frame map or static constructor.
/// </summary>
public sealed class MethodCodeGenRequest
{
    // ---- the method ----
    public required string Label { get; init; }
    /// <summary>Machine arguments, `this` included.</summary>
    public required int ArgCount { get; init; }
    /// <summary>Byte size of every local (declared, CSE temps, rethrow slots).</summary>
    public required int[] LocalSizes { get; init; }
    public required bool ReturnsVoid { get; init; }
    /// <summary>[UnmanagedCallersOnly]: the label unmanaged code calls it by; null = none.</summary>
    public string? UnmanagedEntry { get; init; }
    /// <summary>Struct return of more than 8 bytes: its size (0 = none).</summary>
    public int StructReturnSize { get; init; }
    /// <summary>Byte size of each parameter that is a struct of more than 8 bytes (0 for the others).</summary>
    public int[]? ArgStructCopyBytes { get; init; }

    // ---- its IR ----
    public required List<BasicBlock> Blocks { get; init; }
    /// <summary>Per block, IRGraphBuilder's emission order.</summary>
    public required Dictionary<BasicBlock, List<IRNode>> Emission { get; init; }
    /// <summary>try / catch / finally regions; null = none.</summary>
    public List<ExceptionHandler>? EhRegions { get; init; }
    /// <summary>IL evaluation-stack depth before / after every instruction offset (Verifier).</summary>
    public Dictionary<int, int>? IlEntryDepths { get; init; }
    public Dictionary<int, int>? IlExitDepths { get; init; }

    // ---- metadata resolvers (by token) ----
    public required Func<int, (string Label, int ArgCount, bool ReturnsVoid, bool IsInstance, bool IsVirtual, int VirtualSlot)> ResolveCallTarget { get; init; }
    /// <summary>The instructions of an [Intrinsic] method, put in place of a call to it; null = an ordinary call.</summary>
    public Func<int, InlineCode?>? InlineCodeOf { get; init; }
    public required Func<int, int> ResolveFieldOffset { get; init; }
    public required Func<int, (int Size, string CtorLabel, int CtorParamCount, string VTableLabel)> ResolveNewObj { get; init; }
    public Func<int, bool, string>? ResolveStringOffset { get; init; }
    public Func<int, string>? ResolveStaticField { get; init; }
    public Func<int, int>? ResolveInitobjSize { get; init; }
    public Func<int, int>? ResolveArrayElemSize { get; init; }
    /// <summary>A call's struct return of more than 8 bytes (by call token): its size, 0 = none.</summary>
    public Func<int, int>? ResolveCallReturnSize { get; init; }
    /// <summary>Instance methods a plain `call` (not callvirt) may target.</summary>
    public HashSet<string>? DirectInstanceCallAllowlist { get; init; }
    /// <summary>Unmanaged: the platform's calling convention (TargetProfile.UnmanagedAbi).</summary>
    public Func<int, (int ArgCount, bool ReturnsVoid, bool Unmanaged)>? ResolveCalliSig { get; init; }
    public Func<int, TypeCodegenInfo>? TypeInfoOf { get; init; }
    public Func<int, string>? MethodLabelOf { get; init; }
    public Func<int, int>? VirtualSlotOf { get; init; }
    /// <summary>An interface method an array implements (method token): what it calls when `this` is one, null = none.</summary>
    public Func<int, string?>? ArrayImplOf { get; init; }
    /// <summary>Labels a call through the method's slot must link (what corlib types implement it with), null = none.</summary>
    public Func<int, IReadOnlyList<string>?>? DispatchNeeds { get; init; }
    public Func<int, string>? FieldDataOf { get; init; }
    /// <summary>ObjectModel.UnboxAs.</summary>
    public Func<int, (int Code, string Primitive)>? UnboxAs { get; init; }
    public Func<int, bool>? CtorIsValueType { get; init; }
    /// <summary>(constrained type token, method token) -> the value type's own implementation label, or null.</summary>
    public Func<int, int, string?>? ConstrainedImpl { get; init; }
    public Func<int, bool>? TakesObject { get; init; }
    /// <summary>catch type token -> descriptor label, "" = catches everything.</summary>
    public Func<int, string>? CatchTypeDescriptor { get; init; }
    /// <summary>newarr's element token -> the array type's descriptor label, null = none.</summary>
    public Func<int, string?>? ArrayTypeOfElement { get; init; }

    // ---- static constructors ----
    /// <summary>static field token -> base label of its type's lazy static constructor, null = none.</summary>
    public Func<int, string?>? CctorOfStaticField { get; init; }
    /// <summary>This method is that type's .cctor.</summary>
    public string? CurrentCctorBase { get; init; }
    /// <summary>Static methods and constructors of a precise type run its .cctor first.</summary>
    public string? PrologueCctorBase { get; init; }

    // ---- GC ----
    /// <summary>Precise frame map (docs/GC.md §14): per argument, may it hold a
    /// reference; per declared local, the offsets of its words that may (null:
    /// every word). Null = no frame map.</summary>
    public bool[]? FrameArgRefs { get; init; }
    public List<int>?[]? FrameLocalRefs { get; init; }
    /// <summary>Heap layout label of a newobj's object (ctor token), a
    /// newarr's array (element token), a box's value (type token); null = none.</summary>
    public Func<int, string?>? GcLayoutOfNewObj { get; init; }
    public Func<int, string?>? GcLayoutOfArray { get; init; }
    public Func<int, string?>? GcLayoutOfBox { get; init; }

    // ---- exceptions ----
    /// <summary>Catch HandlerStart -> hidden local holding the caught object, for every handler containing a `throw;`.</summary>
    public Dictionary<int, int> RethrowSlots { get; init; } = new();
    /// <summary>The unit is a program's, not the kernel's: exception state in the
    /// thread control block, hardware faults become exceptions.</summary>
    public bool HardwareFaultExceptions { get; init; }
    /// <summary>Throws when the method refers to a runtime routine the unit's runtime
    /// does not have (Runtime/RuntimeSymbols.cs).</summary>
    public Action<string>? RequireSymbol { get; init; }
    /// <summary>Is the static field (token) a [ThreadStatic] one?</summary>
    public Func<int, bool>? IsThreadStatic { get; init; }
}

/// <summary>
/// What CodeGen needs to know about a type token (ldobj/box/isinst/...):
/// storage size, value vs reference type, signedness of a small primitive,
/// its type descriptor label ("" = none) and two shortcuts - System.Object
/// (every cast succeeds) and arrays (no header, casts unsupported).
/// </summary>
public readonly record struct TypeCodegenInfo(int Size, bool IsValueType, bool Signed, string Descriptor, bool IsObject, bool IsArray);
