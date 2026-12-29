namespace M12.AOT.IL;

/// <summary>
/// The kind of an exception-handling region in a method body.
///
/// - Catch:   try { } catch (T e) { } - typed (CatchType token, 0 = catch
///            everything), optionally with a `when` filter (FilterStart).
///            Several clauses on one try share ONE frame whose handler is a
///            generated dispatch stub testing each clause in order
///            (X64CodeGenerator.EmitCatchDispatchStubs).
/// - Finally: try { } finally { } (and the finally half in a combined
///            try/catch/finally)
/// - Fault:   a finally that runs only while an exception unwinds (never
///            on leave) - IL may contain it, C# does not emit it.
/// </summary>
public enum EhKind
{
    Catch,
    Finally,
    Fault,
}

/// <summary>
/// A try/catch or try/finally region in a method body, taken directly from
/// System.Reflection.Metadata.MethodBodyBlock.ExceptionRegions (by MethodBodyReader,
/// step 5) and given to X64CodeGenerator to emit the SJLJ-style
/// (setjmp/longjmp) code needed for throw/leave/endfinally.
///
/// All offsets are raw IL offsets (the same ones used by
/// ILInstruction.Offset/BranchTarget), not raw PE bytes.
///
/// Why SJLJ and not a real unwind table (DWARF/SEH)? Because M12 runs on
/// bare-metal, there is no OS unwinder around to read these tables - we must
/// unwind ourselves. The SJLJ approach (a global stack of frames
/// {rbp, rsp, handler address} that throw manually walks) is the same one
/// GCC/Clang use on platforms without unwind tables (like old ARM targets or
/// WebAssembly before the exception-handling proposal); for a small bare-metal
/// AOT, it is the simplest correct option.
/// </summary>
public sealed class ExceptionHandler
{
    public EhKind Kind { get; set; }

    public int TryStart { get; set; }
    public int TryEnd { get; set; }

    public int HandlerStart { get; set; }
    public int HandlerEnd { get; set; }

    /// <summary>
    /// Only for Kind==Finally: Does a sibling Catch region with exactly the
    /// same TryStart/TryEnd also exist for this try (i.e., this is a combined
    /// try/catch/finally, not a lone try/finally)? If yes, this finally never
    /// directly takes a frame on the SJLJ stack (because its sibling catch
    /// always gets there first) and is only called via leave (both from the
    /// try body and from the catch body). If no (lone try/finally, without
    /// catch), this finally must itself take an SJLJ frame so that if an
    /// exception is thrown from inside the try that no local catch caught, it
    /// runs during unwind and then propagation continues.
    /// </summary>
    public bool HasSiblingCatch { get; set; }

    /// <summary>Catch only: the caught type token (TypeDef/TypeRef), 0 = every exception.</summary>
    public int CatchType { get; set; }

    /// <summary>Catch only: IL offset of the `when` filter block, -1 = no filter.</summary>
    public int FilterStart { get; set; } = -1;

    /// <summary>Catch only: false for the 2nd..nth clause of one try - they share the
    /// first clause's frame (one dispatch stub tests them all).</summary>
    public bool OwnsFrame { get; set; } = true;

    /// <summary>Catch frame owner only: the frame resumes at a generated dispatch stub
    /// (typed clauses, filters, several clauses) instead of directly at HandlerStart.</summary>
    public bool Dispatch { get; set; }

    /// <summary>Runs on the exceptional path (called by m12_ex_throw, returns via
    /// endfinally/endfault): finally and fault.</summary>
    public bool IsFinallyLike => Kind == EhKind.Finally || Kind == EhKind.Fault;

    /// <summary>
    /// Should this region actually put a frame on the SJLJ stack (i.e., can
    /// throw reach it directly)? Catch always yes. Finally only when it has no
    /// sibling Catch (see above).
    /// </summary>
    public bool NeedsFrame => (Kind == EhKind.Catch && OwnsFrame) || (Kind == EhKind.Finally && !HasSiblingCatch) || Kind == EhKind.Fault;
}