using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// The node-based IR (docs/EN/CompilerArchitecture.md, "Node-based IR"): typed
/// nodes with explicit operands, e.g. `IRBinary{Op=Add, Left, Right,
/// ResultType=I64}`, instead of a flat `M12Op`-tagged `ILInstruction` with a
/// separate type. Deliberately its own namespace
/// (`M12.AOT.IR`, not `M12.AOT.IL`) - this is a genuinely new representation
/// built FROM the IL layer, not an extension of it. Built by
/// `IRGraphBuilder`, lowered by `IrLowering` into `MachineOp`, then emitted
/// by `X64CodeGenerator` (backend sees machine ops, not semantic M12Op).
///
/// One deliberate scope boundary, not a bug: this graph is built PER BASIC
/// BLOCK, not per method. Giving instructions explicit operand references
/// (instead of the current stack-machine's implicit Pop/Push) means every
/// "value on top of the stack" must resolve to one concrete node - trivial
/// within a straight-line run, but at a real control-flow merge point two
/// predecessor paths can each supply a different node for the same stack
/// position. A value flowing into a block from outside it is first built as
/// an opaque <see cref="IRBlockEntryValue"/> placeholder while that block is
/// built in isolation; `IRGraphBuilder.Build`'s own resolution pass
/// then runs once, after every block's graph exists, and sets
/// each placeholder's `Resolved` to either the single node every real
/// (non-back-edge) predecessor agrees on, or a real <see cref="IRPhi"/> when
/// they disagree - minimal SSA-shaped join construction for the stack
/// (locals get full SSA separately: SSA.cs). Code generation does not read
/// `Resolved`; it is structure for analyses.
/// </summary>
public abstract class IRNode
{
    /// <summary>The real type of the value this node produces. Meaningless (left at its default) for a
    /// node with no result, e.g. IRReturn.</summary>
    public TypedValue ResultType { get; init; }

    /// <summary>The IL offset of the instruction this node was built from -
    /// for diagnostics/traceback only, never consumed for a decision.</summary>
    public int Offset { get; init; }

    /// <summary>The original instruction this node was built from - used
    /// ONLY by X64CodeGenerator's per-instruction comment line (the exact
    /// same "; IL_xxxx: Op operand" text emitted before this migration),
    /// which is pure diagnostic text, never a codegen decision. Every real
    /// codegen decision reads a node's own typed fields (Left/Right/Token/
    /// Index/etc.), never this - see docs/EN/CompilerArchitecture.md's
    /// node-based IR section.</summary>
    public ILInstruction? Source { get; init; }
}

/// <summary>LdcI4, LdcI8, LdStr, and the Null literal case of LdcI4 (ldnull).
/// Every opcode that pushes a value with no operand of its own. `Op`
/// distinguishes which one codegen needs, since LdcI4/LdcI8 (mov eax vs mov
/// rax) and LdStr (label lookup via IntValue as a string token, StringValue
/// unused by codegen - only kept for a future consumer) are genuinely
/// different shapes despite sharing this one node class.
///
/// Final IR rule (no AnyZero): a numeric `ldc.i4.0` is always
/// Const{Value=0, Type=I32} - ResultType is TypedValue.I32, never
/// TypeKind.AnyZero. A real `ldnull` stays ResultType=Null and is kept
/// completely separate; Null compatibility lives in the type system
/// (Null→Object/Array only, never Null→I32 or Null as an arithmetic operand).</summary>
public sealed class IRConst : IRNode
{
    public M12Op Op { get; init; }
    public long IntValue { get; init; }
    public string? StringValue { get; init; }
}

/// <summary>LdArg, LdLoc - reads a local/argument slot by index.</summary>
public sealed class IRLocalRef : IRNode
{
    public int Index { get; init; }
    public bool IsArg { get; init; }
    /// <summary>SSA version of this local use (0 = unrenamed / entry).</summary>
    public int SsaVersion { get; set; }
}

/// <summary>Ldloca - the address of a local/argument slot, not its value.</summary>
public sealed class IRLocalAddr : IRNode
{
    public int Index { get; init; }
    public bool IsArg { get; init; }
}

/// <summary>StArg, StLoc - writes a value into a local/argument slot. An
/// effect, not a value producer (never Push()ed - see IRLocalRef for the
/// read side, a genuinely different shape since a store has no ResultType
/// of its own to give a later consumer).</summary>
public sealed class IRLocalStore : IRNode
{
    public int Index { get; init; }
    public bool IsArg { get; init; }
    public IRNode Value { get; init; } = null!;
    /// <summary>SSA version this store defines.</summary>
    public int SsaVersion { get; set; }
}

/// <summary>Every opcode with exactly one operand and no side effect beyond
/// producing a value: Neg, Not, and every Conv* (ConvI4/ConvU1/ConvU2/
/// ConvI1/ConvI2/ConvI8/ConvU8). Also reused for Initobj (an effect, not a
/// value producer - never Push()ed), which is the only case that needs
/// `Token` (the value-type token, resolved to a byte size at codegen time) -
/// left at its default 0 for every other opcode this node shape covers.</summary>
public sealed class IRUnary : IRNode
{
    public M12Op Op { get; init; }
    public IRNode Operand { get; init; } = null!;
    public int Token { get; init; }
}

/// <summary>Every opcode with exactly two operands and no side effect beyond
/// producing a value: Add/Sub/Mul/Div/DivUn/Rem/RemUn, And/Or/Xor/Shl/Shr/
/// ShrUn, Ceq/Cgt/CgtUn/Clt/CltUn.</summary>
public sealed class IRBinary : IRNode
{
    public M12Op Op { get; init; }
    public IRNode Left { get; init; } = null!;
    public IRNode Right { get; init; } = null!;
}

/// <summary>LdFld/StFld/Ldflda/LdSFld/StSFld. `Receiver` is null for the two
/// static-field opcodes (LdSFld/StSFld have no objref on the stack - see
/// M12Op.cs's own comment). `StoredValue` is set only for StFld/StSFld.</summary>
public sealed class IRFieldAccess : IRNode
{
    public M12Op Op { get; init; }
    public IRNode? Receiver { get; init; }
    public int Token { get; init; }
    public IRNode? StoredValue { get; init; }
}

/// <summary>LdIndI1/U1/I2/U2/I4/I8 and StIndI1/I2/I4/I8 - raw pointer
/// dereference. `StoredValue` is set only for the StInd* opcodes.</summary>
public sealed class IRIndirect : IRNode
{
    public M12Op Op { get; init; }
    public IRNode Address { get; init; } = null!;
    public IRNode? StoredValue { get; init; }
}

/// <summary>NewArr, LdLen, LdElemI4/U1/I8, StElemI4/I1/I8, Ldelema. Not every
/// field applies to every Op - `ArrayRef` is null for NewArr (nothing to
/// index yet), `Index`/`StoredValue` are null for LdLen, `StoredValue` is
/// set only for the StElem* opcodes. `Token` is the newarr/ldelema element-
/// type token (0 when not applicable).</summary>
public sealed class IRArrayAccess : IRNode
{
    public M12Op Op { get; init; }
    public IRNode? ArrayRef { get; init; }
    public IRNode? Index { get; init; }
    public IRNode? StoredValue { get; init; }
    public int Token { get; init; }
}

/// <summary>Call, CallVirt, NewObj - `Args` is in the same left-to-right
/// order the original IL pushed them (NOT reversed - matches PopArgs'
/// own "last pushed is popped first" reasoning in Verifier.cs, undone
/// here so this list reads naturally).</summary>
public sealed class IRCall : IRNode
{
    public M12Op Op { get; init; }
    public int Token { get; init; }
    public List<IRNode> Args { get; init; } = new();
}

/// <summary>Br, BrTrue, BrFalse, Beq/Bne/Bgt/Bge/Blt/Ble, Switch - every
/// opcode that transfers control. `Left` is the tested value for
/// BrTrue/BrFalse, `Left`+`Right` are the compared values for Beq..Ble, both
/// null for a plain Br. `Target`/`Targets` are resolved BasicBlocks (see
/// IRGraphBuilder - the raw IL offset on the source ILInstruction is turned
/// into an actual block reference here, since that's the point of building
/// a node graph instead of reading label strings).</summary>
public sealed class IRBranch : IRNode
{
    public M12Op Op { get; init; }
    public IRNode? Left { get; init; }
    public IRNode? Right { get; init; }
    public IL.BasicBlock? Target { get; init; }
    public List<IL.BasicBlock>? Targets { get; init; } // Switch only
}

/// <summary>Ret - `Value` is null for a void return.</summary>
public sealed class IRReturn : IRNode
{
    public IRNode? Value { get; init; }
}

/// <summary>Throw.</summary>
public sealed class IRThrow : IRNode
{
    public IRNode Value { get; init; } = null!;
    /// <summary>`throw;` (CIL rethrow): no operand - Value is null; codegen
    /// rethrows the object the enclosing catch handler caught.</summary>
    public bool Rethrow { get; init; }
}

/// <summary>Placeholder for a value that flows into a block from outside it
/// (a live stack slot at block entry), created while that block is still
/// being built in isolation - see this file's class doc comment.
/// `StackSlot` is the 0-based depth this value occupied in the block's OWN
/// local simulation at the moment of underflow (position, not identity - two
/// blocks each producing their own IRBlockEntryValue at slot 0 are unrelated
/// objects, never compared against each other by identity).</summary>
public sealed class IRBlockEntryValue : IRNode
{
    public int StackSlot { get; init; }

    /// <summary>Set once, by IRGraphBuilder.Build's resolution pass, after
    /// every block's graph has been built: the real node every actual
    /// predecessor agrees on at this slot, or a new IRPhi when they
    /// disagree. Stays null when this slot has no real (non-back-edge)
    /// predecessor at all - the method's own entry block, or a catch
    /// handler's implicit exception-object slot (reachable only via
    /// ExceptionPredecessors, never a real stack value from any
    /// predecessor's own ExitStack) - left unresolved rather than guessed
    /// at. Not `init` - deliberately mutated after construction, since every
    /// reference to this same placeholder object (from other nodes' Left/
    /// Right/Args, built earlier while still unresolved) must see the same
    /// resolution once it's known, which a fresh replacement object could
    /// not provide.</summary>
    public IRNode? Resolved { get; set; }
}

/// <summary>A real join of possibly-different incoming values at a block's
/// entry stack position - one entry per real (non-back-edge) predecessor.
/// Only created when predecessors actually disagree (different node
/// identity) at that position - see IRGraphBuilder.Build's resolution pass.
/// `Block`/`StackSlot` identify where this join lives, for diagnostics.</summary>
public sealed class IRPhi : IRNode
{
    public IL.BasicBlock Block { get; init; } = null!;
    public int StackSlot { get; init; }
    public List<(IL.BasicBlock Predecessor, IRNode Value)> Incoming { get; init; } = new();
}

/// <summary>
/// SSA φ for a method local (not a stack-slot join). Placed at block entry
/// by <c>SsaLocals.PlacePhis</c> using the dominance frontier. Not a stack
/// producer — codegen treats it as a no-op until rename/opt consume it.
/// </summary>
public sealed class IRLocalPhi : IRNode
{
    public int LocalIndex { get; init; }
    public IL.BasicBlock Block { get; init; } = null!;
    public List<(IL.BasicBlock Predecessor, IRNode? Value)> Incoming { get; init; } = new();
    /// <summary>SSA version this φ defines at block entry.</summary>
    public int SsaVersion { get; set; }
    /// <summary>Per-predecessor SSA version (parallel to Incoming).</summary>
    public List<int> IncomingVersions { get; set; } = new();
}

/// <summary>
/// A struct value (>8 bytes) in the IR:
/// wraps whatever node actually produces a struct's ADDRESS (an `IRLocalRef`
/// for `ldloc` of a struct local, `IRFieldAccess` for `ldfld`/`ldsfld` of a
/// struct field, etc.) so a struct value is a real, named shape in the graph
/// - `Address`/`Size`/`Alignment`/`TypeToken` - instead of a plain
/// `TypeKind.Struct` tag sitting on whatever generic node happened to
/// produce it. It describes the value; the struct ABI is unchanged by it
/// (address passing + memberwise copy, a hidden buffer for a >8-byte return;
/// a struct <=8 bytes stays on the ordinary scalar path and is never wrapped).
///
/// NOT separately emitted: `IRGraphBuilder`'s `Push()` wraps a struct-kind
/// node in one of these before it reaches the block's local `stack`, but
/// only the WRAPPED node (`Address`) itself is ever added to the per-block
/// emission-order list - `IRStructValue` never appears there, so it never
/// reaches `IRLowering`/`X64CodeGenerator` directly. It only shows up
/// structurally, as whatever a later opcode's `Value`/`Left`/`Right`/`Args`
/// field points to once it pops this stack position. Codegen is provably unaffected: it already never reads those fields for
/// value flow (only the real machine stack does, via `Address`'s own
/// already-emitted "push the struct's address" code), so wrapping the
/// reference sitting IN those fields changes nothing X64CodeGenerator does.
/// `Size`/`Alignment` mirror `Address.ResultType.ByteSize` and this
/// compiler's existing "every struct size is rounded up to a multiple of 8"
/// invariant (Program.cs's struct-layout pass) - not a new alignment model,
/// just naming what already holds.</summary>
public sealed class IRStructValue : IRNode
{
    public IRNode Address { get; init; } = null!;
    public int Size { get; init; }
    public int Alignment { get; init; }
    public int TypeToken { get; init; }
}

/// <summary>Dup, Pop, Nop, EndFinally - opcodes with no real operand
/// structure worth naming as their own node shape. Exists only so the
/// per-block emission-order list (see IRGraphBuilder.Build) has exactly one
/// entry for every original IL instruction, including these - X64CodeGenerator
/// still needs to emit real code for Dup/Pop (stack manipulation) and
/// EndFinally (EH-region-dependent), even though they produce no typed
/// value and have no operand worth naming.</summary>
public sealed class IRMarker : IRNode
{
    public M12Op Op { get; init; }
}

/// <summary>
/// The opcodes added after the core IR (checked conversions, typed memory,
/// boxing/casts, function pointers, localloc, endfilter, ...): one generic
/// shape - the popped Operands in IL order, whether it pushes a result, and
/// the instruction's own token / extra operand. Opaque to every SSA pass
/// (like IRCall), so none of them can fold, copy or eliminate it.
/// </summary>
public sealed class IROp : IRNode
{
    public M12Op Op { get; init; }
    public int Token { get; init; }
    public int Aux { get; init; }
    public List<IRNode> Operands { get; init; } = new();
    public bool Pushes { get; init; }
}
