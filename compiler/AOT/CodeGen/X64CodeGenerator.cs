using M12.AOT.IL;
using M12.AOT.IR;
using M12.AOT.Lowering;
using System.Text;

namespace M12.AOT.CodeGen;

/// <summary>
/// Converts a method's per-block IR (see M12.AOT.IR.IRNode / IRGraphBuilder)
/// to NASM x64 code.
/// Calling convention: at most X64Abi.MaxArgCount arguments (including this for
/// instance methods) - the first four are register-passed (rcx/rdx/r8/r9), the
/// rest stack-passed; more is a clear NotSupportedException. Full details of
/// the convention: see X64Abi.cs.
///
/// Input: `List&lt;BasicBlock&gt;` and, per block, IRGraphBuilder's emission
/// order - one typed node per original instruction, in program order. Each
/// block is lowered (IRLowering.LowerBlock) into MachineOps, and EmitMachine
/// emits them in that order; operand VALUES flow through the real machine
/// stack. The operand graph (Left/Right/Args) is never walked to decide what
/// to emit: `Dup` references one node from two places, and a recursive
/// operand walk would emit that node twice - a duplicated side effect for a
/// call. See docs/EN/CompilerArchitecture.md, section 3.
/// </summary>
public sealed partial class X64CodeGenerator
{
    private readonly string _label;
    private readonly int _argCount;
    private readonly int[] _argStructCopyBytes;
    private readonly int[] _localSizes;
    private readonly int[] _localLowOffset;   // precomputed: distance from rbp to the lowest byte of each local
    private readonly int _localsTotalBytes;
    private readonly bool _returnsVoid;
    private readonly List<BasicBlock> _blocks;
    private readonly Dictionary<BasicBlock, List<IRNode>> _emission;
    private readonly Func<int, (string Label, int ArgCount, bool ReturnsVoid, bool IsInstance, bool IsVirtual, int VirtualSlot)> _resolveCallTarget;
    // narrowed from (Offset,Size,Signed) - Size/
    // Signed now come from instr.ResultType.ByteSize/.Signed (TypedValue.
    // FromField, set by Verifier.cs from the exact same underlying metadata)
    // instead of a second, independent resolver round-trip for the same
    // field. Offset is real memory layout, not a type property, so it still
    // needs its own resolver call.
    private readonly Func<int, int> _resolveFieldOffset;
    private readonly Func<int, (int Size, string CtorLabel, int CtorParamCount, string VTableLabel, GcRefKind[] ParamKinds)> _resolveNewObj;
    private readonly Func<int, string>? _resolveStringOffset;
    // Same narrowing as _resolveFieldOffset, for the same reason - Label is
    // memory layout (a symbol name), Size/Signed come from instr.ResultType.
    private readonly Func<int, string> _resolveStaticField;
    private readonly Func<int, int> _resolveInitobjSize;
    private readonly Func<int, int> _resolveArrayElemSize;
    private readonly HashSet<string> _directInstanceCallAllowlist;
    private readonly GcRefKind[]? _argRefKinds;
    private readonly GcRefKind[]? _localRefKinds;
    // pure C# bookkeeping populated by
    // EmitNewObj, one entry per newobj call site that has at least one
    // Object/Array-typed explicit constructor argument. Deliberately NOT
    // NASM text emitted inline at the call site itself (that would splice
    // raw data bytes into the linear .text instruction stream - see
    // EmitCtorSafepointSection's own doc comment for why this two-step
    // capture-then-emit-at-the-end shape is load-bearing, not stylistic).
    private readonly List<(int CallSiteOffset, List<(int RspOffset, int Kind)> Entries)> _ctorSafepoints = new();
    private readonly StringBuilder _sb = new();
    private readonly HashSet<string> _externs = new();
    private readonly List<ExceptionHandler> _ehRegions;

    /// <summary>Catch HandlerStart -> hidden local holding the object that
    /// handler caught, for every handler containing a `throw;` (rethrow).
    /// Filled by Program.cs before Generate().</summary>
    public Dictionary<int, int> RethrowSlots { get; set; } = new();

    /// <summary>The precise stack (docs/EN/GC.md §14, the kernel): per argument,
    /// whether its word may hold a reference; per declared local, the byte
    /// offsets of its words that may (null: every word). Set by Program.cs:
    /// the method then gets m12_fmap_label and m12_fend_label
    /// (EmitFrameMap). Left null, nothing is emitted.</summary>
    public bool[]? FrameArgRefs { get; set; }
    public List<int>?[]? FrameLocalRefs { get; set; }

    // (exception handling, SJLJ-style - see IL/ExceptionHandler.cs
    // for the full design explanation): these three are only populated in
    // Generate() and are read by EmitEhPreamble/EmitNode(Leave).
    //   _ehPushAtOffset:      IL_offset (=TryStart) -> regions that must
    //                         push an SJLJ frame (rbp/rsp/handler) right there.
    //   _ehCatchPrologueAt:   IL_offset (=HandlerStart of a Catch region) -> that
    //                         region (to emit "fetch the exception object from global
    //                         and push it" before the first real instruction of the handler).
    //   _ehLeaveActions:      IL_offset of a Leave instruction -> ordered steps,
    //                         innermost region first: pop its SJLJ frame, then
    //                         call its finally (see PrepareEhMaps).
    private Dictionary<int, List<ExceptionHandler>> _ehPushAtOffset = new();
    private Dictionary<int, ExceptionHandler> _ehCatchPrologueAt = new();
    private Dictionary<int, List<string>> _ehLeaveActions = new();
    private const string LeavePop = "pop";   // a leave step: pop one SJLJ frame (else: a finally label to call)

    public X64CodeGenerator(
        string label,
        int argCount,
        int[] localSizes,
        bool returnsVoid,
        List<BasicBlock> blocks,
        Dictionary<BasicBlock, List<IRNode>> emission,
        Func<int, (string Label, int ArgCount, bool ReturnsVoid, bool IsInstance, bool IsVirtual, int VirtualSlot)> resolveCallTarget,
        Func<int, int> resolveFieldOffset,
        Func<int, (int Size, string CtorLabel, int CtorParamCount, string VTableLabel, GcRefKind[] ParamKinds)> resolveNewObj,
        Func<int, string>? resolveStringOffset = null,
        Func<int, string>? resolveStaticField = null,
        Func<int, int>? resolveInitobjSize = null,
        Func<int, int>? resolveArrayElemSize = null,
        HashSet<string>? directInstanceCallAllowlist = null,
        // (GC): which argument/local is a heap-managed pointer
        // (Object or Array) - only used to emit the descriptive table
        // m12_stackmap_<label> (see the "GC" section further down in
        // Generate). Nothing consumes this table yet - it is a reservation/
        // documentation, not a hookup of a real collector. Full details in
        // docs/EN/GC.md.
        GcRefKind[]? argRefKinds = null,
        GcRefKind[]? localRefKinds = null,
        // try/catch/finally regions of this method (read from
        // MethodBodyBlock.ExceptionRegions in Program.cs step 5 and
        // preprocessed). null or empty means this method has no
        // try/catch/finally - throw is still allowed (it just means there is
        // no local handler for it and it propagates straight to the caller),
        // but endfinally in this case gives a clear internal error.
        List<ExceptionHandler>? ehRegions = null,
        // byte size of each parameter that is a struct >8 bytes (0 for every
        // other parameter) - see EmitPrologue: such a parameter arrives as
        // the address of the CALLER's struct and is copied on entry.
        int[]? argStructCopyBytes = null,
        // IL evaluation-stack depth before / after every instruction offset
        // (Verifier) - what StackBalance checks the generated code against.
        Dictionary<int, int>? ilEntryDepths = null,
        Dictionary<int, int>? ilExitDepths = null,
        // struct return >8 bytes: this method's size (0 = not one), and a
        // call target's (by call token) - see ReserveReturnBuffers
        int structReturnSize = 0,
        Func<int, int>? resolveCallReturnSize = null)
    {
        _label = label;
        _argCount = argCount;
        _argStructCopyBytes = argStructCopyBytes ?? new int[argCount];
        _ilEntryDepths = ilEntryDepths;
        _ilExitDepths = ilExitDepths;
        _structReturnSize = structReturnSize;
        _resolveCallReturnSize = resolveCallReturnSize ?? (_ => 0);
        _localSizes = localSizes;
        _returnsVoid = returnsVoid;
        _blocks = blocks;
        _emission = emission;
        _ehRegions = ehRegions ?? new List<ExceptionHandler>();
        _resolveCallTarget = resolveCallTarget;
        _resolveFieldOffset = resolveFieldOffset;
        _resolveNewObj = resolveNewObj;
        _resolveStringOffset = resolveStringOffset;
        _resolveStaticField = resolveStaticField ?? (_ => throw new NotSupportedException("Static field access not supported (no resolver provided)"));
        _resolveInitobjSize = resolveInitobjSize ?? (_ => throw new NotSupportedException("initobj not supported (no resolver provided)"));
        _resolveArrayElemSize = resolveArrayElemSize ?? (_ => 4); // previous default: always 4 (int[])
        // Methods allowed to be instance but called with a non-virtual call
        // (not callvirt) - only needed for the specific intrinsic
        // fixed(char* p = someString), because Roslyn's actual lowering for
        // String.GetPinnableReference() uses a plain call, not callvirt (it
        // has already null-checked with brfalse beforehand).
        _directInstanceCallAllowlist = directInstanceCallAllowlist ?? new HashSet<string>();
        _argRefKinds = argRefKinds;
        _localRefKinds = localRefKinds;

        // Previously every local was exactly one identical 8-byte slot
        // (LocalOffset(i) = 8*(argCount+i+1)) - now, since a local can be a
        // multi-byte struct, the offsets are computed cumulatively. Important
        // note: because [rbp-X] means the address rbp-X and reads/writes the
        // local's bytes toward rbp (smaller X), each local must add its own
        // size to X earlier (not the next local), so it doesn't overlap with
        // the previous (shallower) local. For ordinary locals (size=8, the
        // same previous default), this formula gives exactly the previous
        // result.
        _localLowOffset = new int[_localSizes.Length];
        int running = 8 * _argCount;
        for (int i = 0; i < _localSizes.Length; i++)
        {
            running += _localSizes[i];
            _localLowOffset[i] = running;
        }
        _localsTotalBytes = running - 8 * _argCount;
    }

    public string Generate()
    {
        // A branch target can only ever be a block's own first instruction
        // (BasicBlockBuilder's leader rule (b) - every IRBranch.Target/
        // Targets entry is itself some block's Start) - so scanning every
        // node of every block for IRBranch nodes and collecting their
        // targets' Start offsets gives exactly the same label set the old
        // flat-list scan did, just derived from typed nodes instead of raw
        // ILInstruction.BranchTarget/SwitchTargets.
        var branchTargets = new HashSet<int>();
        foreach (var block in _blocks)
            foreach (var node in _emission[block])
            {
                if (node is not IRBranch br)
                    continue;
                if (br.Target != null)
                    branchTargets.Add(br.Target.Start);
                if (br.Targets != null)
                    foreach (var t in br.Targets)
                        branchTargets.Add(t.Start);
            }

        // The HandlerStart of each EH region must also get a real NASM
        // label - even if no other IL instruction directly jumps to it -
        // because the push-frame code (below) takes its address with lea, and
        // the leave-triggered call code calls its address. Without this,
        // LabelFor(handlerStart) would refer to a label that is never emitted
        // in _sb.
        foreach (var eh in _ehRegions)
        {
            branchTargets.Add(eh.HandlerStart);
            if (eh.FilterStart >= 0)
                branchTargets.Add(eh.FilterStart);
        }

        PrepareEhMaps();

        // We build the method body first (which meanwhile populates
        // _externs), then build the header (including the extern lines) based
        // on that set and prepend it. Important note that the previous
        // version lacked: NASM, unlike some assemblers, does not automatically
        // assume a symbol referenced from another file is external - it must
        // be explicitly declared with extern, otherwise it gives a "symbol not
        // defined" error even if that symbol is actually defined somewhere
        // else (e.g. another file that gets linked).
        _sb.AppendLine($"{_label}:");
        ReserveReturnBuffers();
        EmitPrologue();

        // _blocks is in ascending source-offset order (BasicBlockBuilder sorts
        // its leaders), so this walk emits the instructions in program order.
        // A branch target or an EH push / catch-prologue offset is always a
        // block's Start, so the label and the EH preamble are emitted once per
        // block, before its nodes.
        var emitted = new List<EmittedBlock>();
        foreach (var block in _blocks)
        {
            if (branchTargets.Contains(block.Start))
                _sb.AppendLine($"{LabelFor(block.Start)}:");

            int pre = _sb.Length;
            EmitEhPreamble(block.Start);
            var eb = new EmittedBlock(block, _sb.ToString(pre, _sb.Length - pre));

            // Typed IR → Lowering → machine ops → backend emission.
            // Backend switches on MachineOpKind + Type, not semantic M12Op.
            var machine = IRLowering.LowerBlock(_emission[block]);
            int mi = 0;
            foreach (var node in _emission[block])
            {
                EmitStackAnnotation(node);
                int at = _sb.Length;
                EmitComment(node);
                EmitMachine(machine[mi], node);
                eb.Nodes.Add((node, _sb.ToString(at, _sb.Length - at)));
                mi = mi + 1;
            }
            emitted.Add(eb);
        }
        EmitCatchDispatchStubs();

        // Generated code vs IL: rsp must sit exactly 8 * (IL stack depth)
        // below the frame at every instruction boundary, and every ret must
        // restore it (see CodeGen/StackBalance.cs). Throws on a mismatch.
        VerifyStackBalance(emitted);

        var header = new StringBuilder();
        header.AppendLine($"; ==== Auto-generated by M12 Compiler from IL - Method: {_label} ====");
        header.AppendLine("bits 64");
        header.AppendLine("section .text");
        header.AppendLine($"global {_label}");
        // If the method recursively calls itself (target == this method), it
        // must not be both extern and global - because that's a contradiction
        // (extern means "defined elsewhere").
        _externs.Remove(_label);
        foreach (var ext in _externs.OrderBy(e => e, StringComparer.Ordinal))
            header.AppendLine($"extern {ext}");
        header.AppendLine();

        // Note: string bytes (ldstr) are not emitted here - all of them are
        // written at once in a shared file (m12_strings.asm in outDir) by
        // Program.cs, because a string may be used by multiple different
        // methods and must not be duplicated.

        return header.ToString() + _sb.ToString() + EmitFrameMap() + EmitStackMapSection() + EmitCtorSafepointSection();
    }

    // The frame map m12_gc_scan_stack reads (docs/EN/GC.md §14), and the end of
    // this method's code. Low region [rbp - 8 * low, rbp): the register
    // arguments' home slots, then the locals (EmitPrologue, LocalOffset) -
    // the word at rbp - 8(j+1) is bit j. High region: the stack-passed
    // arguments, the word at rbp + 16 + 8j is bit low + j. A bit is 0 only
    // for a word whose declared type certainly holds no reference; unused
    // slots, CSE temps, rethrow slots and anything unlisted stay 1.
    private string EmitFrameMap()
    {
        if (FrameArgRefs == null)
            return "";
        int low = (8 * _argCount + _localsTotalBytes) / 8;
        int high = Math.Max(0, _argCount - X64Abi.RegisterArgCount);
        var bits = new bool[low + high];
        for (int j = 0; j < bits.Length; j++)
            bits[j] = true;
        for (int i = 0; i < _argCount && i < X64Abi.RegisterArgCount; i++)
            if (i < FrameArgRefs.Length && !FrameArgRefs[i])
                bits[-X64Abi.ArgFrameOffset(i) / 8 - 1] = false;
        for (int i = X64Abi.RegisterArgCount; i < _argCount; i++)
            if (i < FrameArgRefs.Length && !FrameArgRefs[i])
                bits[low + (X64Abi.ArgFrameOffset(i) - 16) / 8] = false;
        if (FrameLocalRefs != null)
            for (int k = 0; k < FrameLocalRefs.Length && k < _localSizes.Length; k++)
            {
                var refs = FrameLocalRefs[k];
                if (refs == null)
                    continue;
                for (int o = 0; o + 8 <= _localSizes[k]; o += 8)
                    if (!refs.Contains(o))
                        bits[(LocalOffset(k) - o) / 8 - 1] = false;
            }
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("section .text");
        sb.AppendLine($"global m12_fend_{_label}");
        sb.AppendLine($"m12_fend_{_label}:                  ; the end of {_label}'s code (m12_gc_frame_map)");
        sb.AppendLine("section .rodata");
        sb.AppendLine("align 4");
        sb.AppendLine($"global m12_fmap_{_label}");
        sb.Append($"m12_fmap_{_label}: dd {low}, {high}");
        var bytes = new byte[(bits.Length + 7) / 8 + 4];   // + 4: bt reads a whole dword
        for (int j = 0; j < bits.Length; j++)
            if (bits[j])
                bytes[j / 8] |= (byte)(1 << (j % 8));
        sb.AppendLine();
        sb.AppendLine("    db " + string.Join(", ", bytes));
        // this method's entry in the frame table: the linker scripts gather
        // every linked method's (m12_gc_frames_start .. _end) - only the
        // methods a program links, not the whole unit
        sb.AppendLine("section m12_frames progbits alloc noexec nowrite align=8");
        sb.AppendLine($"    dq {_label}, m12_fend_{_label}, m12_fmap_{_label}");
        return sb.ToString();
    }

    // (GC): a purely descriptive (not executable) data table of
    // the offset of each argument/local slot that is actually a heap-managed
    // pointer - full details in docs/EN/GC.md. Nothing reads this symbol yet
    // (the collector scans the stack conservatively); a precise collector
    // would first need a return address -> method lookup to consume it.
    private string EmitStackMapSection()
    {
        var entries = new List<(int Offset, int Kind)>(); // Kind: 0=object (hdrPtr=ptr-8), 1=array (hdrPtr=ptr-24)
        if (_argRefKinds != null)
        {
            for (int i = 0; i < _argRefKinds.Length; i++)
            {
                if (_argRefKinds[i] == GcRefKind.None) continue;
                entries.Add((X64Abi.ArgFrameOffset(i), _argRefKinds[i] == GcRefKind.Object ? 0 : 1));
            }
        }
        if (_localRefKinds != null)
        {
            for (int i = 0; i < _localRefKinds.Length; i++)
            {
                if (_localRefKinds[i] == GcRefKind.None) continue;
                entries.Add((-LocalOffset(i), _localRefKinds[i] == GcRefKind.Object ? 0 : 1));
            }
        }
        if (entries.Count == 0)
            return "";

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine($"; ==== GC Phase 2a stack map for {_label} - descriptive only, nothing reads this yet ====");
        sb.AppendLine("section .data");
        sb.AppendLine($"global m12_stackmap_{_label}");
        sb.AppendLine($"m12_stackmap_{_label}:");
        sb.AppendLine($"    dd {entries.Count}          ; entry count");
        foreach (var (offset, kind) in entries)
            sb.AppendLine($"    dd {offset}, {kind}      ; offset from rbp, kind (0=object 1=array)");
        return sb.ToString();
    }

    // a real,
    // PER-CALL-SITE (not per-method) stack map for the transient
    // constructor-argument region at each newobj site that has at least
    // one Object/Array-typed explicit parameter. Separate from (and
    // additional to) EmitStackMapSection's per-method local/arg table
    // above, which stays completely unchanged - this covers the region
    // EmitStackMapSection cannot (transient values never assigned to a
    // named local/arg slot - see docs/EN/GC.md).
    //
    // Like EmitStackMapSection, this is purely descriptive - nothing reads
    // these `m12_safepoint_ctor_*` symbols yet (no return-address lookup,
    // no GC runtime change, no behavior change of any kind). It exists so
    // a future stage can wire up the mark phase's synchronous
    // (allocation-triggered) path to consult it instead of blindly
    // scanning, for exactly the innermost, currently-allocating frame -
    // the async (timer-interrupt-triggered) path is a separate, deferred
    // problem (see docs/EN/GC.md on why that trigger needs a safepoint-aware
    // redesign first).
    //
    // Deliberately built via a two-step capture-then-emit shape, not
    // inline at the call site: EmitNewObj only ever appends to
    // _ctorSafepoints (pure C# bookkeeping, zero NASM text), and this
    // method is called exactly once, here, after the ENTIRE method body
    // (_sb) is already finalized - emitting `section .data` bytes inline
    // at the `call m12_rt_alloc` site itself would splice raw data bytes
    // into the linear .text instruction stream the CPU is executing,
    // corrupting the constructor call/cleanup that follows. This mirrors
    // EmitStackMapSection's own established safe pattern exactly.
    private string EmitCtorSafepointSection()
    {
        if (_ctorSafepoints.Count == 0)
            return "";

        var sb = new StringBuilder();
        foreach (var (callSiteOffset, entries) in _ctorSafepoints)
        {
            sb.AppendLine();
            sb.AppendLine($"; ==== Precise GC Stage 1: ctor-arg safepoint for {_label} at IL_{callSiteOffset:X4} - descriptive only, nothing reads this yet ====");
            sb.AppendLine("section .data");
            sb.AppendLine($"global m12_safepoint_ctor_{_label}_{callSiteOffset:X4}");
            sb.AppendLine($"m12_safepoint_ctor_{_label}_{callSiteOffset:X4}:");
            sb.AppendLine($"    dd {entries.Count}          ; entry count");
            foreach (var (rspOffset, kind) in entries)
                sb.AppendLine($"    dd {rspOffset}, {kind}      ; offset from rsp at the call m12_rt_alloc instant, kind (0=object 1=array)");
        }
        return sb.ToString();
    }

    private void EmitPrologue()
    {
        // Compute the total number of frame bytes: the parameters (including
        // this) at 8 bytes each + the actual total size of the locals (which
        // for a struct-typed local can be larger than 8; previously this was
        // simpler, (argCount+localCount)*8, because every local was always
        // exactly one 8-byte slot - now that is no longer necessarily true).
        // Plus a private copy of every struct >8 bytes parameter, below the
        // locals (see the copy loop at the end of this method).
        int copyBytes = 0;
        for (int i = 0; i < _argCount && i < _argStructCopyBytes.Length; i++)
            copyBytes = copyBytes + ((_argStructCopyBytes[i] + 7) & ~7);
        int frameBytes = X64Abi.Align16(8 * _argCount + _localsTotalBytes + copyBytes + _retBufBytes);

        _sb.AppendLine("    push rbp");
        _sb.AppendLine("    mov rbp, rsp");
        if (frameBytes > 0)
            _sb.AppendLine($"    sub rsp, {frameBytes}");

        // Important note: for an instance method, IL itself treats ldarg.0 as
        // equivalent to this - meaning it's enough for argCount to already
        // include this (this is done in Program.cs), and right here it is
        // spilled like any other parameter with an identical loop. No separate
        // code is needed for this; the previous version had a bug right here
        // (ecx for a static method was never spilled because it was only
        // active in the instance case).
        //
        // (8-byte arg width): always spilled with the full 64-bit
        // register (rcx/rdx/r8/r9), not its 32-bit version - because every
        // argument slot (whether register-passed here, or stack-passed >4
        // which was already moved with the full rax in EmitCall) is private
        // and is not packed next to any other argument (the always-8-byte
        // spacing of ArgFrameOffset), this is safe for all arguments - no
        // need to know the real type of each parameter. Previously only the
        // low 32 bits of each argument were spilled, meaning long/double/
        // references (which are really carried as 8 bytes) lost their upper
        // half right at method entry.
        for (int i = 0; i < _argCount && i < X64Abi.RegisterArgCount; i++)
            _sb.AppendLine($"    mov qword {X64Abi.ArgAddr(i)}, {X64Abi.ArgRegs64[i]}");
        // Args 4.. already on stack at [rbp+16], [rbp+24], ... (see EmitCall)

        // Struct >8 bytes parameters are passed BY VALUE in C#, but arrive as
        // the address of the caller's own struct (the IL stack carries such a
        // struct as its address). Copy each into this frame and point the
        // argument slot at the copy, so writes to the parameter (p.A = x,
        // via ldarga) stay in this call. Without this a callee silently
        // modified the caller's variable - for every call kind (call,
        // callvirt, newobj, recursion). Found by AbiMatrixTest.
        int copyOff = 8 * _argCount + _localsTotalBytes;
        for (int i = 0; i < _argCount && i < _argStructCopyBytes.Length; i++)
        {
            int size = _argStructCopyBytes[i];
            if (size <= 8)
                continue;
            copyOff = copyOff + ((size + 7) & ~7);
            _sb.AppendLine($"    mov rsi, qword {X64Abi.ArgAddr(i)}   ; struct arg{i}: caller's address");
            _sb.AppendLine($"    lea rdi, [rbp-{copyOff}]   ; -> private copy");
            EmitStructCopy("rsi", "rdi", size);
            _sb.AppendLine($"    mov qword {X64Abi.ArgAddr(i)}, rdi");
        }
        // A precise type (explicit static constructor): every static method
        // and constructor runs it first - after the spill, so the argument
        // registers are safe in their frame slots.
        if (PrologueCctorBase != null && PrologueCctorBase != CurrentCctorBase)
            EmitCctorCheck(PrologueCctorBase, $".{_label}_entry");
    }

    // Reproduces the exact same "; IL_xxxx: Op operand" comment line the old
    // flat-instruction-list codegen emitted - via node.Source (the original
    // ILInstruction every node is built from - see IRGraphBuilder.cs's `Emit`
    // helper), not by re-deriving an operand-display value per node type.
    // This is pure diagnostic text, never a codegen decision - every real
    // decision below reads a node's own typed fields, never Source.
    private void EmitComment(IRNode node)
    {
        var instr = node.Source!;
        _sb.AppendLine($"    ; IL_{instr.Offset:X4}: {instr.Op}" +
                        (instr.IntOperand != 0 ? $" {instr.IntOperand}" : ""));
    }

    // ============================================================
    // Exception handling (SJLJ-style) - see IL/ExceptionHandler.cs
    // for a full description of the design and why SJLJ (not a real unwind
    // table).
    //
    // Three global data structures shared between all methods of this binary
    // (their actual definition is once in a shared asm file, by Program.cs -
    // see EmitExceptionsRuntimeAsm in that file):
    //   m12_ex_current : dq   - pointer to the exception object being thrown/caught
    //   m12_ex_sp      : dq   - number of active frames (next empty index)
    //   m12_ex_frames  : array of 3×dq per frame: [rbp, rsp, handler_addr]
    //   m12_ex_kinds   : array of 1×byte per frame: 0=Catch (jmp and stop
    //                    unwind) 1=Finally (call, then continue unwind)
    // ============================================================

    /// <summary>
    /// Populates the _ehPushAtOffset / _ehCatchPrologueAt / _ehLeaveActions
    /// maps from _ehRegions. Called once at the start of Generate().
    /// </summary>
    private void PrepareEhMaps()
    {
        _ehPushAtOffset = new();
        _ehCatchPrologueAt = new();
        _ehLeaveActions = new();

        foreach (var eh in _ehRegions)
        {
            if (eh.NeedsFrame)
            {
                if (!_ehPushAtOffset.TryGetValue(eh.TryStart, out var list))
                    _ehPushAtOffset[eh.TryStart] = list = new List<ExceptionHandler>();
                list.Add(eh);
            }

            if (eh.Kind == EhKind.Catch)
                _ehCatchPrologueAt[eh.HandlerStart] = eh;
            if (eh.Kind == EhKind.Catch && eh.FilterStart >= 0)
                _ehCatchPrologueAt[eh.FilterStart] = eh;   // a filter starts with the exception pushed too
        }

        // Several try blocks starting at the same instruction (a try nested
        // directly at the start of another) must push their frames OUTER
        // first, so the inner one is on top: m12_ex_throw unwinds from the
        // top, and a leave pops its frames from the top. The EH table lists
        // inner clauses first (ECMA order) and the frames used to be pushed
        // in that order - the outer frame ended up on top, so a throw went
        // straight to the outer catch and SKIPPED the inner finally, and
        // leaving the inner try popped the outer try's frame instead of its
        // own. Found by EhStackTest case 3. Outer = the longer try range.
        foreach (var list in _ehPushAtOffset.Values)
        {
            var ordered = list.OrderByDescending(e => e.TryEnd - e.TryStart).ToList();
            list.Clear();
            list.AddRange(ordered);
        }

        foreach (var block in _blocks)
            foreach (var node in _emission[block])
            {
                if (node is not IRBranch { Op: M12Op.Leave } leave)
                    continue;

                int leaveOffset = leave.Offset;
                int target = leave.Target!.Start;

                // Which finallys does this leave actually "exit"? The general
                // formula per ECMA-335: a region is exited by a leave if (a) the
                // leave source is inside that region's own try body, or inside
                // the handler body of a sibling Catch with the same try range
                // (i.e. it is exiting the whole combined try/catch/finally), and
                // (b) the leave target is outside that same try range (otherwise
                // it hasn't exited anything at all).
                var exitedFinallys = _ehRegions
                    .Where(eh => eh.Kind == EhKind.Finally && ExitsRegion(eh, leaveOffset, target, _ehRegions));

                // Frames to pop: only regions whose own try body (not their
                // handler body - a catch already entered had its frame popped
                // by m12_ex_throw) contains the source, and NOT the target - an
                // outer try that contains the target too is still active.
                // (Counting every try that contains the source used to pop the
                // outer frame too: the outer leave popped it again, m12_ex_sp
                // went to -1 and the next frame push took the "> 64 frames"
                // path to m12_rt_unhandled_exception - EhMatrixTest case 6/7.)
                var exitedFrames = _ehRegions
                    .Where(eh => eh.NeedsFrame && eh.TryStart <= leaveOffset && leaveOffset < eh.TryEnd
                        && !(eh.TryStart <= target && target < eh.TryEnd));

                // One ordered step list, innermost region first (nested trys
                // always have the smaller range): pop the region's frame, THEN
                // call its finally. Popping first matters when a finally
                // throws: its own frame must already be gone (it used to be
                // popped after all the calls, so the unwinder found it and ran
                // the same finally a second time - EhMatrixTest case 18),
                // while the frames of the OUTER exited finallys are still in
                // place, so the unwinder runs them on the way out.
                var steps = new List<string>();
                foreach (var eh in exitedFrames.Union(exitedFinallys)
                             .OrderBy(eh => eh.TryEnd - eh.TryStart)
                             .ThenBy(eh => eh.Kind == EhKind.Catch ? 0 : 1))
                {
                    if (eh.NeedsFrame && exitedFrames.Contains(eh))
                        steps.Add(LeavePop);
                    if (eh.Kind == EhKind.Finally && exitedFinallys.Contains(eh))
                        steps.Add(LabelFor(eh.HandlerStart));
                }

                _ehLeaveActions[leaveOffset] = steps;
            }
    }

    /// <summary>
    /// Is the EH region with a leave exited from source offset to target
    /// offset? See the explanation inside PrepareEhMaps above. Only called
    /// for Finally regions (Catch itself has no handler for "being exited" -
    /// its catching is popped via its SJLJ frame, not via leave).
    /// </summary>
    private static bool ExitsRegion(ExceptionHandler eh, int leaveOffset, int target, List<ExceptionHandler> allRegions)
    {
        bool sourceInsideOwnTry = eh.TryStart <= leaveOffset && leaveOffset < eh.TryEnd;

        // Combined try/catch/finally: a leave from inside the body of a
        // sibling catch must also call this finally, because it is exiting
        // the whole structure.
        bool sourceInsideSiblingCatchHandler = eh.HasSiblingCatch && allRegions.Any(sib =>
            sib.Kind == EhKind.Catch &&
            sib.TryStart == eh.TryStart && sib.TryEnd == eh.TryEnd &&
            sib.HandlerStart <= leaveOffset && leaveOffset < sib.HandlerEnd);

        bool targetOutsideTry = !(eh.TryStart <= target && target < eh.TryEnd);
        return (sourceInsideOwnTry || sourceInsideSiblingCatchHandler) && targetOutsideTry;
    }

    /// <summary>
    /// Emits the necessary code (if any) right before the real instruction at
    /// offset:
    ///   - if offset is the start of one or more try regions: push an SJLJ frame.
    ///   - if offset is the start of a Catch region's handler: load the
    ///     exception object from the global and push it onto the simulated IL
    ///     stack (exactly what the real CLR does on entry to a catch handler).
    /// </summary>
    private void EmitEhPreamble(int offset)
    {
        if (_ehPushAtOffset.TryGetValue(offset, out var pushList))
        {
            foreach (var eh in pushList)
            {
                _externs.Add("m12_ex_sp");
                _externs.Add("m12_ex_frames");
                _externs.Add("m12_ex_kinds");
                _externs.Add("m12_rt_unhandled_exception");

                _sb.AppendLine($"    ; --- push exception frame (Kind={eh.Kind}) for try at IL_{eh.TryStart:X4} ---");
                _sb.AppendLine("    mov rax, [rel m12_ex_sp]");
                EmitFirstFrameHook();
                _sb.AppendLine("    cmp rax, 64");
                // Stack frame overflow (more than 64 simultaneously active
                // nested trys, across the whole call chain) is a truly fatal
                // and unrecoverable error for this version of the exception
                // runtime - not a silent bug. We use the same "no handler
                // found" path so we don't need another new manual extern.
                _sb.AppendLine("    jae m12_rt_unhandled_exception");
                _sb.AppendLine("    lea rbx, [rel m12_ex_frames]");
                _sb.AppendLine("    mov rcx, rax");
                _sb.AppendLine("    imul rcx, rcx, 24");
                _sb.AppendLine("    add rbx, rcx");
                _sb.AppendLine("    mov [rbx], rbp");
                _sb.AppendLine("    mov [rbx+8], rsp");
                _sb.AppendLine($"    lea rdx, [rel {(eh.Kind == EhKind.Catch && eh.Dispatch ? DispatchLabel(eh) : LabelFor(eh.HandlerStart))}]");
                _sb.AppendLine("    mov [rbx+16], rdx");
                _sb.AppendLine("    lea rbx, [rel m12_ex_kinds]");
                _sb.AppendLine("    add rbx, rax");
                _sb.AppendLine($"    mov byte [rbx], {(eh.Kind == EhKind.Catch ? 0 : 1)}");
                _sb.AppendLine("    inc rax");
                _sb.AppendLine("    mov [rel m12_ex_sp], rax");
            }
        }

        if (_ehCatchPrologueAt.TryGetValue(offset, out var catchEh))
        {
            _externs.Add("m12_ex_current");
            _sb.AppendLine($"    ; --- catch handler entry (IL_{catchEh.HandlerStart:X4}): push exception object ---");
            _sb.AppendLine("    mov rax, [rel m12_ex_current]");
            // A handler containing `throw;` keeps its own copy: m12_ex_current
            // is overwritten by any throw/catch nested inside the handler, but
            // rethrow must raise the object THIS handler caught.
            if (RethrowSlots.TryGetValue(catchEh.HandlerStart, out int slot))
                _sb.AppendLine($"    mov [rbp-{LocalOffset(slot)}], rax   ; saved for rethrow");
            _sb.AppendLine("    push rax");
        }
    }

    /// <summary>
    /// Backend entry: machine-level only. Arithmetic/width uses
    /// <paramref name="mop"/>.Type; complex ops still take the IR node for
    /// operand structure (call args already on stack — token on mop).
    /// </summary>
    private void EmitMachine(MachineOp mop, IRNode node)
    {
        if (TryEmitFloat(node))
            return;
        switch (mop.Kind)
        {
            // ---- fully lowered (no M12Op) ----
            case MachineOpKind.Nop:
            case MachineOpKind.Phi:
                break;

            case MachineOpKind.Const:
                if (mop.Type == TypeKind.I64)
                {
                    _sb.AppendLine($"    mov rax, {mop.Imm}");
                    _sb.AppendLine("    push rax");
                }
                else
                {
                    _sb.AppendLine($"    mov eax, {(int)mop.Imm}");
                    _sb.AppendLine("    push rax");
                }
                break;

            case MachineOpKind.LdNull:
                _sb.AppendLine("    xor eax, eax");
                _sb.AppendLine("    push rax");
                break;

            case MachineOpKind.Dup:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    push rax");
                _sb.AppendLine("    push rax");
                break;

            case MachineOpKind.Pop:
                _sb.AppendLine("    pop rax");
                break;

            case MachineOpKind.Add: BinOp(node.ResultType, "add"); break;
            case MachineOpKind.Sub: BinOp(node.ResultType, "sub"); break;
            case MachineOpKind.Mul: BinOp(node.ResultType, "imul"); break;
            case MachineOpKind.And: BinOp(node.ResultType, "and"); break;
            case MachineOpKind.Or: BinOp(node.ResultType, "or"); break;
            case MachineOpKind.Xor: BinOp(node.ResultType, "xor"); break;
            case MachineOpKind.Ceq: Compare(node.ResultType, "sete"); break;
            case MachineOpKind.Cgt: Compare(node.ResultType, "setg"); break;
            case MachineOpKind.CgtUn: Compare(node.ResultType, "seta"); break;
            case MachineOpKind.Clt: Compare(node.ResultType, "setl"); break;
            case MachineOpKind.CltUn: Compare(node.ResultType, "setb"); break;

            case MachineOpKind.Neg:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine($"    neg {Acc(node.ResultType)}");
                _sb.AppendLine("    push rax");
                break;

            case MachineOpKind.Not:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine($"    not {Acc(node.ResultType)}");
                _sb.AppendLine("    push rax");
                break;

            // Remaining ops still share existing IR-shaped emitters until
            // each is rewritten against MachineOp fields only.
            default:
                EmitNode(node);
                break;
        }
    }

    private void EmitNode(IRNode node)
    {
        if (TryEmitFloat(node))
            return;
        switch (node)
        {
            case IRMarker m: EmitMarker(m); break;
            case IRConst c: EmitConst(c); break;
            case IRLocalRef r: EmitLocalRef(r); break;
            case IRLocalAddr a when a.IsArg:
                // ldarga: a struct >8 bytes (typed Struct by the Verifier) is
                // passed as the address of the callee's private copy - the
                // slot's VALUE is the address. Anything else: the slot's own
                // address (a <=8-byte struct's bytes live in the slot itself).
                if (a.ResultType.Kind == TypeKind.Struct)
                    _sb.AppendLine($"    mov rax, qword {X64Abi.ArgAddr(a.Index)}");
                else
                    _sb.AppendLine($"    lea rax, {X64Abi.ArgAddr(a.Index)}");
                _sb.AppendLine("    push rax");
                break;
            case IRLocalAddr a:
                // Address of a local (not its value) - for initobj and
                // accessing a field of a local struct (ldloca + ldflda/ldfld/stfld).
                _sb.AppendLine($"    lea rax, [rbp-{LocalOffset(a.Index)}]");
                _sb.AppendLine("    push rax");
                break;
            case IRLocalStore s: EmitLocalStore(s); break;
            case IRBinary b: EmitBinary(b); break;
            case IRUnary u: EmitUnary(u); break;
            case IRBranch br: EmitBranch(br); break;
            case IRCall call when call.Op == M12Op.NewObj: EmitNewObj(call); break;
            case IRCall call when call.Op == M12Op.Calli: EmitCalli(call); break;
            case IRCall call: EmitCall(call, isVirtual: call.Op == M12Op.CallVirt); break;
            case IRArrayAccess arr: EmitArrayAccess(arr); break;
            case IRFieldAccess f: EmitFieldAccess(f); break;
            case IRIndirect ind: EmitIndirect(ind); break;
            case IROp op: EmitGenericOp(op); break;
            case IRThrow { Rethrow: true } rt:
                {
                    // `throw;`: the innermost catch handler containing this
                    // instruction saved its object in its hidden slot.
                    var handler = _ehRegions
                        .Where(eh => eh.Kind == EhKind.Catch && eh.HandlerStart <= rt.Offset && rt.Offset < eh.HandlerEnd)
                        .OrderBy(eh => eh.HandlerEnd - eh.HandlerStart)
                        .FirstOrDefault();
                    if (handler == null || !RethrowSlots.TryGetValue(handler.HandlerStart, out int rslot))
                        throw new NotSupportedException($"rethrow at IL_{rt.Offset:X4} is not inside a catch handler");
                    _externs.Add("m12_ex_current");
                    _externs.Add("m12_ex_throw");
                    _sb.AppendLine($"    mov rax, [rbp-{LocalOffset(rslot)}]   ; rethrow: the handler's own object");
                    _sb.AppendLine("    mov [rel m12_ex_current], rax");
                    _sb.AppendLine("    jmp m12_ex_throw");
                    break;
                }
            case IRThrow:
                {
                    // Pop the exception object from the simulated stack, put it
                    // in a global (shared between all methods of this binary),
                    // and hand control to the global unwind dispatcher
                    // (m12_ex_throw, defined once in m12_exceptions_*.asm - see
                    // Program.cs). m12_ex_throw never returns here - it either
                    // jmps to a catch handler, or, in the absence of any
                    // handler, reaches m12_rt_unhandled_exception (which each
                    // binary - kernel/user - defines in its own way, panic or
                    // exit).
                    _externs.Add("m12_ex_current");
                    _externs.Add("m12_ex_throw");
                    _sb.AppendLine("    pop rax                  ; exception object");
                    _sb.AppendLine("    mov [rel m12_ex_current], rax");
                    _sb.AppendLine("    jmp m12_ex_throw");
                    break;
                }
            case IRReturn when _structReturnSize > 0:
                // struct return >8 bytes: copy the value (its address is on
                // the IL stack) into the caller's buffer - the hidden last
                // argument - and return that buffer's address
                _sb.AppendLine("    pop rsi                  ; the struct being returned");
                _sb.AppendLine($"    mov rdi, qword {X64Abi.ArgAddr(_argCount - 1)}   ; caller's buffer");
                EmitStructCopy("rsi", "rdi", _structReturnSize);
                _sb.AppendLine("    mov rax, rdi");
                _sb.AppendLine("    mov rsp, rbp");
                _sb.AppendLine("    pop rbp");
                _sb.AppendLine("    ret");
                break;
            case IRReturn:
                if (!_returnsVoid)
                    _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov rsp, rbp");
                _sb.AppendLine("    pop rbp");
                _sb.AppendLine("    ret");
                break;

            default:
                throw new NotSupportedException($"CodeGen has no case for node type {node.GetType().Name} at IL_{node.Offset:X4}");
        }
    }

    private void EmitMarker(IRMarker m)
    {
        switch (m.Op)
        {
            case M12Op.Nop:
                // The RESULT is always non-wide (32-bit) regardless of
                // the input - see Verifier.cs's identical reasoning for why
                // this stays a genuine no-op (truncating to the low 32 bits
                // of rax needs no instruction: every consumer that reads
                // this value as 32-bit already only looks at eax).
                break;

            case M12Op.Dup:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    push rax");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.Pop:
                _sb.AppendLine("    pop rax");
                break;

            case M12Op.Break:
                _sb.AppendLine("    int3");
                break;

            case M12Op.EndFinally:
                // A finally handler is always called via call (both the normal
                // leave path and the exceptional unwind path in m12_ex_throw) -
                // so endfinally is exactly equivalent to a simple ret, not a
                // global jmp.
                if (!_ehRegions.Any(eh => eh.IsFinallyLike &&
                                          eh.HandlerStart <= m.Offset && m.Offset < eh.HandlerEnd))
                    throw new NotSupportedException(
                        $"endfinally at IL_{m.Offset:X4} is not inside any known finally handler region");
                _sb.AppendLine("    ret");
                break;

            default:
                throw new NotSupportedException($"CodeGen for marker {m.Op} not yet implemented");
        }
    }

    private void EmitConst(IRConst c)
    {
        switch (c.Op)
        {
            case M12Op.LdcI4:
                _sb.AppendLine($"    mov eax, {c.IntValue}");
                _sb.AppendLine("    push rax");
                break;

            // Real i64/u64 support: a genuine 64-bit immediate -
            // NASM accepts a full 64-bit literal directly in `mov reg64,
            // imm64` form. Previously unhandled entirely (any method with a
            // `long`/`ulong` literal failed to compile - see ILReader.cs's
            // own comment on why 0x21/ldc.i8 fell through to the decoder's
            // default NotSupportedException before this pass).
            case M12Op.LdcI8:
                _sb.AppendLine($"    mov rax, {c.IntValue}");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.LdStr:
                if (_resolveStringOffset != null)
                {
                    string strLabel = _resolveStringOffset((int)c.IntValue);
                    _externs.Add(strLabel);
                    _sb.AppendLine($"    lea rax, [rel {strLabel}]");
                    _sb.AppendLine("    push rax");
                }
                else
                {
                    throw new NotSupportedException("String resolution not provided");
                }
                break;

            default:
                throw new NotSupportedException($"CodeGen for const {c.Op} not yet implemented");
        }
    }

    private void EmitLocalRef(IRLocalRef r)
    {
        if (r.IsArg)
        {
            // qword not dword - every argument slot is private
            // (no packing, see EmitPrologue) so reading all 8 bytes is
            // always safe, whether the real value is 4 bytes (the upper
            // half was already zero/sign-extended - since every push
            // happens with the full rax) or long/double/reference which
            // really needs all 8 bytes.
            _sb.AppendLine($"    mov rax, qword {X64Abi.ArgAddr(r.Index)}");
            EmitStructSnapshot(r);
            _sb.AppendLine("    push rax");
            return;
        }

        // Aggregate struct-by-value support: a struct >8 bytes is
        // represented on the simulated IL stack as its ADDRESS, not
        // its raw bytes (see TypeKind.Struct's own doc comment) -
        // same shape Ldloca already emits, just reached from a
        // different opcode. Falls through to the unchanged scalar
        // path below for every non-struct or <=8-byte-struct local.
        if (r.ResultType.Kind == TypeKind.Struct)
        {
            _sb.AppendLine($"    lea rax, [rbp-{LocalOffset(r.Index)}]");
            EmitStructSnapshot(r);
            _sb.AppendLine("    push rax");
            return;
        }
        // Width-correct, not always dword - a local packed
        // tightly against its neighbors (see EmitPrologue's frame
        // layout comment / _localLowOffset) must be read with
        // exactly its own size, or a 4-byte read on an 8-byte
        // (long/double/reference) local truncates it, while a
        // 4-byte read on a 1/2-byte local drags in whatever bytes
        // of the NEXT local happen to sit right after it.
        EmitLoadSized($"[rbp-{LocalOffset(r.Index)}]", _localSizes[r.Index]);
    }

    private void EmitLocalStore(IRLocalStore s)
    {
        if (s.IsArg)
        {
            // Directly writing to a parameter's slot (like irq -= 8;) -
            // exactly like StLoc but with ArgOffset instead of LocalOffset,
            // because parameters occupy the frame earlier than locals.
            _sb.AppendLine("    pop rax");
            _sb.AppendLine($"    mov qword {X64Abi.ArgAddr(s.Index)}, rax");
            return;
        }

        // Aggregate struct-by-value support: the value on the stack
        // is the SOURCE struct's address (pushed by the preceding
        // LdLoc/LdFld/etc that produced it - see LdLoc's own comment
        // above) - memberwise-copy from it into this local's real
        // storage, instead of a single scalar mov.
        // (decided by the local's own size: the verifier never stamps a
        // type on stloc, and only a struct local is wider than 8 bytes)
        if (s.ResultType.Kind == TypeKind.Struct || _localSizes[s.Index] > 8)
        {
            _sb.AppendLine("    pop rsi");
            EmitStructCopy("rsi", $"rbp-{LocalOffset(s.Index)}", _localSizes[s.Index]);
            return;
        }
        EmitStoreSized($"[rbp-{LocalOffset(s.Index)}]", _localSizes[s.Index]);
    }

    private void EmitUnary(IRUnary u)
    {
        switch (u.Op)
        {
            case M12Op.ConvI4:
                // The RESULT is 32-bit: truncate for real (mov eax, eax
                // zero-extends), so an int on the stack always has a clean
                // upper half - the form every 32-bit instruction leaves and
                // ConvU8 below relies on. This used to be a no-op ("every
                // consumer only reads eax"), but ConvU8 is a no-op too: so
                // (long)(uint)(int)x kept x's upper 32 bits - found by `test
                // cstress` (a LAL mmap whose int flags arrived with garbage
                // above bit 31 was refused). ConvI8's movsxd was never affected.
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov eax, eax");
                _sb.AppendLine("    push rax");
                break;

            // Real i64/u64 support: conv.u8 - CODEGEN-wise a genuine
            // no-op, exactly like ConvI4 (x86-64 already zero-extends every
            // 32-bit result into the full rax this compiler pushes) - only
            // Verifier.cs's TRACKED TYPE differs (marks the result wide),
            // which needed a distinct opcode from ConvI4 precisely because
            // codegen for the two must stay identical while their typing
            // must not. See M12Op.cs's own doc comment for the real bug
            // (VGA.WriteCharInternal) this split fixes.
            case M12Op.ConvU8:
                break;

            // Real i64/u64 support: conv.i8 - a genuine sign-extend,
            // unlike ConvI4/ConvU8/ConvU1/ConvU2 which are all either true
            // no-ops or narrowing masks. movsxd sign-extends the low 32
            // bits (eax) into the full 64-bit rax - this is the one
            // conversion that couldn't just ride on x86-64's automatic
            // zero-extension-on-32-bit-write behavior.
            case M12Op.ConvI8:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    movsxd rax, eax");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.ConvU1:
                // (byte)x - must actually zero the high bits, otherwise if the
                // value on the simulated stack is a full 32-bit pattern (e.g.
                // from an OR/shift), the result would differ from the real
                // meaning of byte.
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    and eax, 0xFF");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.ConvU2:
                // (ushort)x - same logic, just 16 bits
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    and eax, 0xFFFF");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.ConvI1:
                // (sbyte)x - sign-extend the low byte back to a full 32-bit
                // value (mirrors ConvU1's masking, but preserves sign instead
                // of zeroing it) - e.g. (sbyte)200 must become -56.
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    movsx eax, al");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.ConvI2:
                // (short)x - same logic, just 16 bits
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    movsx eax, ax");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.Neg:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine($"    neg {Acc(u.ResultType)}");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.Not:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine($"    not {Acc(u.ResultType)}");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.Initobj:
                {
                    // Pop the address from the stack and zero N bytes (the
                    // struct's own size) - equivalent to default-initializing
                    // a local/field struct.
                    int size = _resolveInitobjSize(u.Token);
                    _sb.AppendLine("    pop rdi");
                    if (size > 0)
                    {
                        _sb.AppendLine("    cld");
                        _sb.AppendLine("    xor eax, eax");
                        if (size % 8 == 0)
                        {
                            _sb.AppendLine($"    mov ecx, {size / 8}");
                            _sb.AppendLine("    rep stosq");
                        }
                        else
                        {
                            _sb.AppendLine($"    mov ecx, {size}");
                            _sb.AppendLine("    rep stosb");
                        }
                    }
                    break;
                }

            default:
                throw new NotSupportedException($"CodeGen for unary {u.Op} not yet implemented");
        }
    }

    private void EmitBinary(IRBinary b)
    {
        // Type → lowering: Acc/Scratch map ResultType.Kind (I64/U64 vs
        // everything else) to rax/rbx or eax/ebx. No Wide bool involved.
        switch (b.Op)
        {
            case M12Op.AddOvf:
            case M12Op.AddOvfUn:
            case M12Op.SubOvf:
            case M12Op.SubOvfUn:
            case M12Op.MulOvf:
            case M12Op.MulOvfUn:
                EmitCheckedBinary(b);
                break;
            case M12Op.Add: BinOp(b.ResultType, "add"); break;
            case M12Op.Sub: BinOp(b.ResultType, "sub"); break;
            case M12Op.Mul: BinOp(b.ResultType, "imul"); break;
            case M12Op.And: BinOp(b.ResultType, "and"); break;
            case M12Op.Or: BinOp(b.ResultType, "or"); break;
            case M12Op.Xor: BinOp(b.ResultType, "xor"); break;

            // Type → lowering: I64/U64 → cqo + idiv rbx; else cdq + idiv ebx.
            // Shift count (bl/cl) is always a plain byte regardless of width -
            // CIL's shift count is always int32; only the shifted value's
            // own type varies (see Verifier.cs ResolveOpWidth for Shl/Shr).
            case M12Op.Div:
                EmitSignedDivide(b, remainder: false);
                break;

            case M12Op.DivUn:
                // div.un: unsigned division - edx must be zeroed (cdq/cqo
                // would sign-extend, which is wrong when the high bit is
                // meant as magnitude, not sign), and the unsigned "div"
                // instruction used instead of "idiv". `xor edx, edx`
                // already zeroes the FULL rdx (not just its low 32 bits) -
                // x86-64 register writes zero-extend automatically - so
                // this one line is already correct for both widths.
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    xor edx, edx");
                _sb.AppendLine($"    div {Scratch(b.ResultType)}");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.Rem:
                EmitSignedDivide(b, remainder: true);
                break;

            case M12Op.RemUn:
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    xor edx, edx");
                _sb.AppendLine($"    div {Scratch(b.ResultType)}");
                _sb.AppendLine("    push rdx");
                break;

            case M12Op.Shl:
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov cl, bl");
                _sb.AppendLine($"    shl {Acc(b.ResultType)}, cl");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.Shr:
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov cl, bl");
                _sb.AppendLine($"    sar {Acc(b.ResultType)}, cl");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.ShrUn:
                // shr.un: logical right shift (zero-fill), NOT arithmetic -
                // this used to be merged into M12Op.Shr and always emitted
                // sar, so an unsigned right-shift of a value with the high
                // bit set (e.g. uint 0xFFFFFFFF >> 1) sign-extended instead
                // of zero-filling, giving 0xFFFFFFFF instead of 0x7FFFFFFF.
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov cl, bl");
                _sb.AppendLine($"    shr {Acc(b.ResultType)}, cl");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.Ceq: Compare(b.ResultType, "sete"); break;
            case M12Op.Cgt: Compare(b.ResultType, "setg"); break;
            case M12Op.CgtUn: Compare(b.ResultType, "seta"); break;   // unsigned: "above" instead of "greater than"
            case M12Op.Clt: Compare(b.ResultType, "setl"); break;
            case M12Op.CltUn: Compare(b.ResultType, "setb"); break;   // unsigned: "below" instead of "less than"

            default:
                throw new NotSupportedException($"CodeGen for binary {b.Op} not yet implemented");
        }
    }

    private void EmitBranch(IRBranch br)
    {
        switch (br.Op)
        {
            case M12Op.Br:
                _sb.AppendLine($"    jmp {LabelFor(br.Target!.Start)}");
                break;

            // Type → lowering: I64/U64 must test the full rax — a
            // `test eax, eax` would miss a value like 0x100000000
            // (nonzero overall, zero in low 32 bits).
            case M12Op.BrTrue:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine($"    test {Acc(br.ResultType)}, {Acc(br.ResultType)}");
                _sb.AppendLine($"    jnz {LabelFor(br.Target!.Start)}");
                break;

            case M12Op.BrFalse:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine($"    test {Acc(br.ResultType)}, {Acc(br.ResultType)}");
                _sb.AppendLine($"    jz {LabelFor(br.Target!.Start)}");
                break;

            case M12Op.Beq: CondBranch(br, "je"); break;
            case M12Op.Bne: CondBranch(br, "jne"); break;
            case M12Op.Bgt: CondBranch(br, "jg"); break;
            case M12Op.Bge: CondBranch(br, "jge"); break;
            case M12Op.Blt: CondBranch(br, "jl"); break;
            case M12Op.Ble: CondBranch(br, "jle"); break;
            // Unsigned counterparts (ja/jae/jb/jbe instead of
            // jg/jge/jl/jle) - see M12Op.cs's own comment on BgeUn/BgtUn/
            // BleUn/BltUn for why these opcodes exist.
            case M12Op.BgtUn: CondBranch(br, "ja"); break;
            case M12Op.BgeUn: CondBranch(br, "jae"); break;
            case M12Op.BltUn: CondBranch(br, "jb"); break;
            case M12Op.BleUn: CondBranch(br, "jbe"); break;

            case M12Op.Switch:
                {
                    // Implementation as a cmp/je chain (not a real jump
                    // table with a computed address) - deliberately, because
                    // this is exactly the style the rest of this CodeGen
                    // (conditional branches, bounds checks, etc.) uses
                    // everywhere: simple, inspectable, without needing a
                    // separate address table in .rodata. For the usual number
                    // of cases in a shell/dispatcher (a few to a few dozen),
                    // the runtime cost is completely acceptable.
                    _sb.AppendLine("    pop rax");
                    var targets = br.Targets!;
                    for (int k = 0; k < targets.Count; k++)
                    {
                        _sb.AppendLine($"    cmp eax, {k}");
                        _sb.AppendLine($"    je {LabelFor(targets[k].Start)}");
                    }
                    // A value outside the range [0,n): per the IL spec it just
                    // falls through to the next instruction - which the
                    // Generate loop itself does without any extra code (the
                    // next block in _blocks is exactly this block's fallthrough
                    // successor).
                    break;
                }

            case M12Op.Leave:
                {
                    if (!_ehLeaveActions.TryGetValue(br.Offset, out var action))
                        throw new NotSupportedException(
                            $"Internal error: leave at IL_{br.Offset:X4} has no precomputed action " +
                            "(PrepareEhMaps did not see this instruction - this should not happen)");

                    // Innermost region first: pop its SJLJ frame (no longer
                    // needed - an unrelated later throw must not hit it), then
                    // call its finally as a subroutine (endfinally returns
                    // right there with ret). Consecutive pops are merged.
                    // Covers the normal path and the half of a combined
                    // try/catch/finally where the catch leaves the structure.
                    int pendingPops = 0;
                    foreach (var step in action)
                    {
                        if (step == LeavePop)
                        {
                            pendingPops = pendingPops + 1;
                            continue;
                        }
                        if (pendingPops > 0)
                        {
                            _externs.Add("m12_ex_sp");
                            _sb.AppendLine($"    sub qword [rel m12_ex_sp], {pendingPops}");
                            pendingPops = 0;
                        }
                        _sb.AppendLine($"    call {step}");
                    }
                    if (pendingPops > 0)
                    {
                        _externs.Add("m12_ex_sp");
                        _sb.AppendLine($"    sub qword [rel m12_ex_sp], {pendingPops}");
                    }

                    _sb.AppendLine($"    jmp {LabelFor(br.Target!.Start)}");
                    break;
                }

            default:
                throw new NotSupportedException($"CodeGen for branch {br.Op} not yet implemented");
        }
    }

    private void EmitArrayAccess(IRArrayAccess arr)
    {
        switch (arr.Op)
        {
            case M12Op.NewArr:
                {
                    // The size computation used to run entirely in
                    // 32-bit registers (lea ecx,.../imul ecx,eax,elemSize)
                    // before calling m12_rt_alloc, whose own size parameter
                    // (ecx) is genuinely only 32 bits wide - a length whose
                    // true size didn't fit silently wrapped (e.g. length=-1
                    // with elemSize=8 wrapped to exactly 0), so the allocator
                    // happily returned a tiny block while the array's header
                    // still recorded the caller's huge/negative length - a
                    // real heap-corruption primitive, not just a wrong
                    // answer. Fixed by validating length>=0 first, then doing
                    // the entire multiply+header computation in the full
                    // 64-bit rax (length<=0x7FFFFFFF times any realistic
                    // element size, plus 8, cannot itself overflow 64 bits),
                    // and only THEN checking the true result actually fits in
                    // ecx before ever calling the allocator.
                    int elemSize = _resolveArrayElemSize(arr.Token);
                    _externs.Add("m12_rt_alloc");
                    _externs.Add("m12_rt_array_size_fail");
                    _sb.AppendLine("    pop rax");
                    _sb.AppendLine("    mov ebx, eax");
                    _sb.AppendLine("    test eax, eax");
                    _sb.AppendLine($"    js {LabelFor(arr.Offset)}_size_fail");
                    if (IsHardwareScale(elemSize))
                    {
                        if (elemSize == 1)
                            _sb.AppendLine("    lea rax, [rax+8]");
                        else if (elemSize == 2)
                            _sb.AppendLine("    lea rax, [rax*2+8]");
                        else if (elemSize == 4)
                            _sb.AppendLine("    lea rax, [rax*4+8]");
                        else // elemSize == 8, the only value IsHardwareScale still lets through here
                            _sb.AppendLine("    lea rax, [rax*8+8]");
                    }
                    else
                    {
                        // The element size (size of an arbitrary struct) doesn't
                        // match any of lea's allowed scales (1/2/4/8) - explicit
                        // multiplication, still in the full 64-bit rax.
                        _sb.AppendLine($"    imul rax, rax, {elemSize}");
                        _sb.AppendLine("    add rax, 8");
                    }
                    // `cmp rax, 0xFFFFFFFF` (a plain 64-bit-register-vs-
                    // immediate compare) has NO 64-bit-immediate encoding in
                    // x86-64 - the assembler can only sign-extend 0xFFFFFFFF
                    // to 0xFFFFFFFFFFFFFFFF (-1) first, so this compared rax
                    // against the UNSIGNED MAXIMUM 64-bit value - `ja` could
                    // never fire, silently disabling this entire overflow
                    // check (caught by NASM's own "signed dword exceeds
                    // bounds" warning, not by any test in this environment,
                    // which cannot execute the generated code). Fixed by
                    // zero-extending 0xFFFFFFFF into a register first (a
                    // 32-bit register write always zero-extends into its
                    // 64-bit form - the same convention this file relies on
                    // everywhere else) before comparing register-to-register.
                    _sb.AppendLine("    mov ecx, 0xFFFFFFFF");
                    _sb.AppendLine("    cmp rax, rcx");
                    _sb.AppendLine($"    ja {LabelFor(arr.Offset)}_size_fail");
                    _sb.AppendLine("    mov ecx, eax");
                    _sb.AppendLine("    call m12_rt_alloc");
                    _sb.AppendLine("    test eax, eax");
                    _sb.AppendLine($"    jz {LabelFor(arr.Offset)}_oom");
                    _sb.AppendLine("    mov dword [eax], ebx");
                    EmitGcLayout(GcLayoutOfArray?.Invoke(arr.Token), "rax", "rcx");
                    _sb.AppendLine("    add eax, 8");
                    _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_done");
                    _sb.AppendLine($"{LabelFor(arr.Offset)}_size_fail:");
                    _sb.AppendLine("    call m12_rt_array_size_fail");
                    _sb.AppendLine($"{LabelFor(arr.Offset)}_oom:");
                    _sb.AppendLine("    xor eax, eax");
                    _sb.AppendLine($"{LabelFor(arr.Offset)}_done:");
                    _sb.AppendLine("    push rax");
                    break;
                }

            case M12Op.LdLen:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov eax, dword [rax-8]");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.LdElemU1:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rbx"); // index
                _sb.AppendLine("    pop rax"); // array data pointer
                _sb.AppendLine("    mov ecx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, ecx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    movzx eax, byte [rax + rbx]");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.LdElemI1: EmitElemLoad(arr, "movsx eax, byte [rax + rbx]"); break;
            case M12Op.LdElemI2: EmitElemLoad(arr, "movsx eax, word [rax + rbx*2]"); break;
            case M12Op.LdElemI:
            case M12Op.LdElemRef: EmitElemLoad(arr, "mov rax, qword [rax + rbx*8]"); break;
            case M12Op.StElemI:
            case M12Op.StElemRef: EmitElemStore(arr, "mov qword [rax + rbx*8], rcx"); break;
            case M12Op.LdElemU2:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rbx"); // index
                _sb.AppendLine("    pop rax"); // array data pointer
                _sb.AppendLine("    mov ecx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, ecx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    movzx eax, word [rax + rbx*2]");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.StElemI2:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rcx"); // value
                _sb.AppendLine("    pop rbx"); // index
                _sb.AppendLine("    pop rax"); // array data pointer
                _sb.AppendLine("    mov edx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, edx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    mov word [rax + rbx*2], cx");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                break;

            case M12Op.LdElemI4:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov ecx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, ecx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    mov eax, dword [rax + rbx*4]");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.StElemI1:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rcx"); // value
                _sb.AppendLine("    pop rbx"); // index
                _sb.AppendLine("    pop rax"); // array data pointer
                _sb.AppendLine("    mov edx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, edx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    mov byte [rax + rbx], cl");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                break;

            case M12Op.StElemI4:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov edx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, edx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    mov dword [rax + rbx*4], ecx");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                break;

            case M12Op.LdElemI8:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov ecx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, ecx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    mov rax, qword [rax + rbx*8]");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.StElemI8:
                _externs.Add("m12_rt_throw_bounds");
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rbx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov edx, dword [rax-8]");
                _sb.AppendLine("    cmp ebx, edx");
                _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                _sb.AppendLine("    mov qword [rax + rbx*8], rcx");
                _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                _sb.AppendLine("    call m12_rt_throw_bounds");
                _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                break;

            case M12Op.Ldelema:
                {
                    // Like LdElemI4 (identical bounds check) but instead of
                    // reading the value, pushes the element's address - and
                    // multiplies by the real element size (not always 4 bytes).
                    // Needed for arr[i].Field = x when arr is a struct array.
                    int elemSize = _resolveArrayElemSize(arr.Token);
                    _externs.Add("m12_rt_throw_bounds");
                    _sb.AppendLine("    pop rbx");
                    _sb.AppendLine("    pop rax");
                    _sb.AppendLine("    mov ecx, dword [rax-8]");
                    _sb.AppendLine("    cmp ebx, ecx");
                    _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
                    if (IsHardwareScale(elemSize))
                        _sb.AppendLine($"    lea rax, [rax + rbx*{elemSize}]");
                    else
                    {
                        _sb.AppendLine($"    imul ebx, ebx, {elemSize}");
                        _sb.AppendLine("    add rax, rbx");
                    }
                    _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
                    _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
                    _sb.AppendLine("    call m12_rt_throw_bounds");
                    _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
                    _sb.AppendLine("    push rax");
                    break;
                }

            case M12Op.LdElemAny:
                {
                    // whole struct element: >8 bytes -> push its ADDRESS (a
                    // struct >8 bytes travels as its address; whoever stores
                    // it copies), <=8 bytes -> push its value
                    int elemSize = _resolveArrayElemSize(arr.Token);
                    _sb.AppendLine("    pop rbx");
                    _sb.AppendLine("    pop rax");
                    EmitElemAddress(arr, elemSize);
                    if (elemSize > 8)
                    {
                        EmitStructSnapshot(arr);
                            _sb.AppendLine("    push rax");
                    }
                    else
                        EmitLoadSized("[rax]", elemSize, false);
                    break;
                }

            case M12Op.StElemAny:
                {
                    // whole struct element store: >8 bytes -> copy from the
                    // value's address, <=8 bytes -> store the value
                    int elemSize = _resolveArrayElemSize(arr.Token);
                    _sb.AppendLine("    pop rsi                  ; value (or its address if >8 bytes)");
                    _sb.AppendLine("    pop rbx");
                    _sb.AppendLine("    pop rax");
                    EmitElemAddress(arr, elemSize);
                    if (elemSize > 8)
                    {
                        _sb.AppendLine("    mov rdi, rax");
                        EmitStructCopy("rsi", "rdi", elemSize);
                    }
                    else
                    {
                        _sb.AppendLine("    mov rcx, rsi");
                        switch (elemSize)
                        {
                            case 1: _sb.AppendLine("    mov byte [rax], cl"); break;
                            case 2: _sb.AppendLine("    mov word [rax], cx"); break;
                            case 4: _sb.AppendLine("    mov dword [rax], ecx"); break;
                            case 8: _sb.AppendLine("    mov qword [rax], rcx"); break;
                            default: throw new NotSupportedException($"stelem of a {elemSize}-byte struct");
                        }
                    }
                    break;
                }

            default:
                throw new NotSupportedException($"CodeGen for array op {arr.Op} not yet implemented");
        }
    }

    private void EmitFieldAccess(IRFieldAccess f)
    {
        switch (f.Op)
        {
            case M12Op.LdFld:
                {
                    // width-correct (see EmitLoadSized) - a 4-byte-only
                    // read here used to silently truncate every long/double/
                    // reference field to its low 4 bytes.
                    //
                    // Size/Signed come from
                    // instr.ResultType (TypedValue.FromField, set by
                    // Verifier.cs from the exact same underlying metadata) -
                    // _resolveFieldOffset narrowed to just the memory offset.
                    int offset = _resolveFieldOffset(f.Token);
                    // The receiver is a struct of <=8 bytes as a VALUE (ldarg
                    // p / ldloc s of a small struct, then ldfld): its bytes
                    // ARE the struct - read the field out of the stack slot
                    // holding them, then replace that slot with the field.
                    // (Treating the bytes as an address read garbage.)
                    var recv = f.Receiver?.ResultType;
                    if (recv.HasValue && recv.Value.StructToken != 0 && recv.Value.Kind != TypeKind.Struct)
                    {
                        if (f.ResultType.Kind == TypeKind.Struct)
                            throw new NotSupportedException("ldfld of a >8-byte field from a <=8-byte struct value");
                        EmitLoadSized($"[rsp+{offset}]", f.ResultType.ByteSize, f.ResultType.Signed);
                        _sb.AppendLine("    pop rax");
                        _sb.AppendLine("    mov qword [rsp], rax   ; the field replaces the struct value");
                        break;
                    }
                    _sb.AppendLine("    pop rax");
                    // Aggregate struct-by-value support: a struct field >8
                    // bytes is represented as its ADDRESS - see LdLoc's
                    // identical reasoning above.
                    if (f.ResultType.Kind == TypeKind.Struct)
                    {
                        if (offset != 0)
                            _sb.AppendLine($"    add rax, {offset}");
                        EmitStructSnapshot(f);
                        _sb.AppendLine("    push rax");
                        break;
                    }
                    EmitLoadSized($"[rax+{offset}]", f.ResultType.ByteSize, f.ResultType.Signed);
                    break;
                }

            case M12Op.StFld:
                {
                    int offset = _resolveFieldOffset(f.Token);
                    int size = f.ResultType.ByteSize;
                    // Aggregate struct-by-value support: the stored value is
                    // the SOURCE struct's address (see StLoc's identical
                    // reasoning above) - memberwise-copy into this field.
                    if (f.ResultType.Kind == TypeKind.Struct)
                    {
                        // EmitStructCopy uses rax as its own copy scratch
                        // register, so the destination address must be
                        // computed into a DIFFERENT register (rdi) first -
                        // using rax itself here would have the copy loop
                        // clobber the very address it's writing to after the
                        // first qword.
                        _sb.AppendLine("    pop rsi");
                        _sb.AppendLine("    pop rax");
                        _sb.AppendLine(offset == 0 ? "    mov rdi, rax" : $"    lea rdi, [rax+{offset}]");
                        EmitStructCopy("rsi", "rdi", size);
                        break;
                    }
                    _sb.AppendLine("    pop rcx");
                    _sb.AppendLine("    pop rax");
                    switch (size)
                    {
                        case 1: _sb.AppendLine($"    mov byte [rax+{offset}], cl"); break;
                        case 2: _sb.AppendLine($"    mov word [rax+{offset}], cx"); break;
                        case 4: _sb.AppendLine($"    mov dword [rax+{offset}], ecx"); break;
                        case 8: _sb.AppendLine($"    mov qword [rax+{offset}], rcx"); break;
                        default:
                            throw new NotSupportedException(
                                $"Store of a {size}-byte field is not supported - only scalar 1/2/4/8-byte " +
                                "field stores are implemented; a struct-by-value field needs a memberwise copy.");
                    }
                    break;
                }

            case M12Op.Ldflda:
                {
                    // Like LdFld but instead of the value, pushes the field's
                    // address - for a struct-in-struct field or passing the
                    // address of a field.
                    int offset = _resolveFieldOffset(f.Token);
                    _sb.AppendLine("    pop rax");
                    if (offset != 0)
                        _sb.AppendLine($"    add rax, {offset}");
                    _sb.AppendLine("    push rax");
                    break;
                }

            case M12Op.LdSFld:
                {
                    EmitStaticFieldCctor(f);
                    // Unlike LdFld: there is no objref on the stack - we read
                    // directly from a global symbol in .bss (the real symbol is
                    // defined in m12_static_fields.asm, so it must be extern
                    // too), at the real width of that symbol (Size/Signed from
                    // instr.ResultType, as for LdFld above).
                    string label = _resolveStaticField(f.Token);
                    _externs.Add(label);
                    if (f.ResultType.Kind == TypeKind.Struct)
                    {
                        // struct static >8 bytes: its address (see LdFld)
                        _sb.AppendLine($"    lea rax, [rel {label}]");
                        EmitStructSnapshot(f);
                        _sb.AppendLine("    push rax");
                        break;
                    }
                    EmitLoadSized($"[rel {label}]", f.ResultType.ByteSize, f.ResultType.Signed);
                    break;
                }

            case M12Op.StSFld:
                {
                    EmitStaticFieldCctor(f);
                    string label = _resolveStaticField(f.Token);
                    _externs.Add(label);
                    if (f.ResultType.Kind == TypeKind.Struct)
                    {
                        // struct static >8 bytes: copy from the value's address
                        _sb.AppendLine("    pop rsi");
                        _sb.AppendLine($"    lea rdi, [rel {label}]");
                        EmitStructCopy("rsi", "rdi", f.ResultType.ByteSize);
                        break;
                    }
                    EmitStoreSized($"[rel {label}]", f.ResultType.ByteSize);
                    break;
                }

            case M12Op.Ldsflda:
                {
                    EmitStaticFieldCctor(f);
                    // address of a static field (SF.A = x on a struct static)
                    string label = _resolveStaticField(f.Token);
                    _externs.Add(label);
                    _sb.AppendLine($"    lea rax, [rel {label}]");
                    _sb.AppendLine("    push rax");
                    break;
                }

            default:
                throw new NotSupportedException($"CodeGen for field op {f.Op} not yet implemented");
        }
    }

    private void EmitIndirect(IRIndirect ind)
    {
        switch (ind.Op)
        {
            case M12Op.LdIndI1:
                // *(sbyte*)p - pop the address (int32), read one byte, sign-extend
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    movsx eax, byte [rax]");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.LdIndU1:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    movzx eax, byte [rax]");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.LdIndI2:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    movsx eax, word [rax]");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.LdIndU2:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    movzx eax, word [rax]");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.LdIndI4:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov eax, dword [rax]");
                _sb.AppendLine("    push rax");
                break;

            // (real i64/u64 support): *(long*)p - a genuine 8-byte
            // dereference. No sign/zero-extend distinction to make (unlike
            // the 1/2/4-byte variants above) - the full 64-bit register is
            // just loaded/stored as-is, same as CIL's own single ldind.i8
            // (no separate ldind.u8 - see M12Op.cs's comment).
            case M12Op.LdIndI:
            case M12Op.LdIndRef:
            case M12Op.LdIndI8:
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov rax, qword [rax]");
                _sb.AppendLine("    push rax");
                break;

            case M12Op.StIndI1:
                // Stack: ..., address, value -> empty (value sits on top of address, so it is popped first)
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov byte [rax], cl");
                break;

            case M12Op.StIndI2:
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov word [rax], cx");
                break;

            case M12Op.StIndI4:
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov dword [rax], ecx");
                break;

            // Real i64/u64 support: *(long*)p = value.
            case M12Op.StIndI:
            case M12Op.StIndRef:
            case M12Op.StIndI8:
                _sb.AppendLine("    pop rcx");
                _sb.AppendLine("    pop rax");
                _sb.AppendLine("    mov qword [rax], rcx");
                break;

            default:
                throw new NotSupportedException($"CodeGen for indirect op {ind.Op} not yet implemented");
        }
    }

    // (width-correct scalar load/store): a field/static slot that is
    // packed tightly against its neighbors (instance fields: ComputeLayoutFor
    // in Program.cs; static fields: the .bss/.data emission in Program.cs)
    // must be read/written with EXACTLY its own byte size - not a blanket
    // dword like before, which silently truncated any 8-byte (long/double/
    // reference) slot to its low 4 bytes, and could over-read/over-write
    // past a 1/2-byte slot into whatever sits right after it. (Locals are
    // NOT part of this - GetLocalSizes in Program.cs always gives every
    // scalar local a flat 8-byte slot, so LdLoc/StLoc never hit the 1/2-byte
    // cases below at all.)
    // Sbyte/short sign-extension: 1/2-byte loads now sign-extend
    // (movsx) instead of always zero-extending when `isSigned` is set - this
    // used to unconditionally movzx, silently treating a negative sbyte/
    // short field as a large positive value on load (e.g. a -1 sbyte field
    // read back as 255). `isSigned` comes from ResolveTypeSize's own I1/I2
    // classification (Program.cs), threaded through fieldSigned/
    // staticFieldSigned - byte/ushort/char correctly stay false (movzx).
    // `addr` is a NASM memory operand like "[rbp-12]" or "[rax+8]" - no size
    // keyword prefix, added here based on `size`.
    private void EmitLoadSized(string addr, int size, bool isSigned = false)
    {
        switch (size)
        {
            case 1: _sb.AppendLine(isSigned ? $"    movsx eax, byte {addr}" : $"    movzx eax, byte {addr}"); break;
            case 2: _sb.AppendLine(isSigned ? $"    movsx eax, word {addr}" : $"    movzx eax, word {addr}"); break;
            case 4: _sb.AppendLine($"    mov eax, dword {addr}"); break;
            case 8: _sb.AppendLine($"    mov rax, qword {addr}"); break;
            default:
                // A struct-shaped slot (>8 bytes, or some other odd size) -
                // scalar push/pop can't carry it; a real fix needs a
                // memberwise-copy load, not a single mov. Explicit failure
                // here, not a silent 4-byte truncation of the struct's
                // first field only.
                throw new NotSupportedException(
                    $"Load of a {size}-byte value ({addr}) is not supported - only scalar 1/2/4/8-byte " +
                    "loads are implemented; a struct-by-value load/store needs a memberwise copy.");
        }
        _sb.AppendLine("    push rax");
    }

    /// <summary>rax = array, rbx = index -> rax = address of the element
    /// (elemSize bytes each), after the same bounds check Ldelema does
    /// (length at [rax-8]; out of range -> m12_rt_throw_bounds).</summary>
    private void EmitElemAddress(IRArrayAccess arr, int elemSize)
    {
        _externs.Add("m12_rt_throw_bounds");
        _sb.AppendLine("    mov ecx, dword [rax-8]");
        _sb.AppendLine("    cmp ebx, ecx");
        _sb.AppendLine($"    jae {LabelFor(arr.Offset)}_bounds_fail");
        if (IsHardwareScale(elemSize))
            _sb.AppendLine($"    lea rax, [rax + rbx*{elemSize}]");
        else
        {
            _sb.AppendLine($"    imul ebx, ebx, {elemSize}");
            _sb.AppendLine("    add rax, rbx");
        }
        _sb.AppendLine($"    jmp {LabelFor(arr.Offset)}_ok");
        _sb.AppendLine($"{LabelFor(arr.Offset)}_bounds_fail:");
        _sb.AppendLine("    call m12_rt_throw_bounds");
        _sb.AppendLine($"{LabelFor(arr.Offset)}_ok:");
    }

    private void EmitStoreSized(string addr, int size)
    {
        _sb.AppendLine("    pop rax");
        switch (size)
        {
            case 1: _sb.AppendLine($"    mov byte {addr}, al"); break;
            case 2: _sb.AppendLine($"    mov word {addr}, ax"); break;
            case 4: _sb.AppendLine($"    mov dword {addr}, eax"); break;
            case 8: _sb.AppendLine($"    mov qword {addr}, rax"); break;
            default:
                throw new NotSupportedException(
                    $"Store of a {size}-byte value ({addr}) is not supported - only scalar 1/2/4/8-byte " +
                    "loads/stores are implemented; a struct-by-value load/store needs a memberwise copy.");
        }
    }

    // Aggregate struct-by-value support: memberwise-copies `size` bytes
    // (always a multiple of 8 - struct sizes are always 8-aligned, see
    // Program.cs's struct-layout pass) from the address `srcAddrExpr` to
    // `dstAddrExpr` - both raw NASM address expressions with no brackets
    // (e.g. "rax", "rbp-40"), so `[{expr}+{off}]` is always a valid operand.
    // Same style as Initobj's existing memberwise byte-zeroing loop just
    // above - the established precedent for a variable-size struct op in
    // this file, not a new invention.
    private void EmitStructCopy(string srcAddrExpr, string dstAddrExpr, int size)
    {
        for (int off = 0; off < size; off += 8)
        {
            string srcOp = off == 0 ? $"[{srcAddrExpr}]" : $"[{srcAddrExpr}+{off}]";
            string dstOp = off == 0 ? $"[{dstAddrExpr}]" : $"[{dstAddrExpr}+{off}]";
            _sb.AppendLine($"    mov rax, qword {srcOp}");
            _sb.AppendLine($"    mov qword {dstOp}, rax");
        }
    }

    // Whether elemSize can be used directly as an x86 SIB scale factor (the
    // lea-based fast path NewArr and Ldelema both use) vs needing an
    // explicit imul (any other struct size). Named once instead of the same
    // "1 or 2 or 4 or 8" check spelled out independently at both call sites.
    private static bool IsHardwareScale(int elemSize) => elemSize == 1 || elemSize == 2 || elemSize == 4 || elemSize == 8;

    // Type → machine-representation lowering. Backend decides register
    // width from the semantic TypeKind on the IR node (I64/U64 → rax/rbx,
    // everything else → eax/ebx). Does NOT read a Wide bool — Wide remains
    // a Verifier convenience for stack-width agreement only.
    private static bool Uses64BitArith(TypedValue t) =>
        t.Kind is TypeKind.I64 or TypeKind.U64;

    private static string Acc(TypedValue t) => Uses64BitArith(t) ? "rax" : "eax";
    private static string Scratch(TypedValue t) => Uses64BitArith(t) ? "rbx" : "ebx";

    private void BinOp(TypedValue resultType, string mnemonic)
    {
        _sb.AppendLine("    pop rbx");
        _sb.AppendLine("    pop rax");
        _sb.AppendLine($"    {mnemonic} {Acc(resultType)}, {Scratch(resultType)}");
        _sb.AppendLine("    push rax");
    }

    private void Compare(TypedValue resultType, string setInstr)
    {
        _sb.AppendLine("    pop rbx");
        _sb.AppendLine("    pop rax");
        _sb.AppendLine($"    cmp {Acc(resultType)}, {Scratch(resultType)}");
        _sb.AppendLine($"    {setInstr} al");
        _sb.AppendLine("    movzx eax, al");
        _sb.AppendLine("    push rax");
    }

    private void CondBranch(IRBranch br, string jcc)
    {
        _sb.AppendLine("    pop rbx");
        _sb.AppendLine("    pop rax");
        _sb.AppendLine($"    cmp {Acc(br.ResultType)}, {Scratch(br.ResultType)}");
        _sb.AppendLine($"    {jcc} {LabelFor(br.Target!.Start)}");
    }

    // -----------------------------------------------------------------
    // Call lowering — shared between EmitCall and EmitNewObj.
    // Classification: X64Abi.CallSignature / ClassifyCall / ClassifyNewObjExplicit.
    // -----------------------------------------------------------------

    /// <summary>
    /// Load <paramref name="sig"/>.RegisterArgs from the IL arg region at
    /// the top of the machine stack into ArgRegs64[RegisterArgBase..], by
    /// address (no pop). Leaves the region intact for GC visibility.
    /// </summary>
    private void EmitLoadRegisterArgsByAddress(X64Abi.CallSignature sig)
    {
        for (int i = 0; i < sig.RegisterArgs; i++)
        {
            int off = X64Abi.ArgOffsetFromRsp(i, sig.TotalArgs);
            string reg = X64Abi.ArgRegs64[sig.RegisterArgBase + i];
            _sb.AppendLine($"    mov {reg}, qword [rsp + {off}]   ; arg{i}");
        }
    }

    /// <summary>
    /// EmitCall path: after the register args are loaded by address, push a
    /// copy of each stack-passed arg below the IL arg region - the last one
    /// first, so the first stack arg ends up at [rsp] (= the callee's
    /// [rbp+16]). The arg region itself stays where it is (and stays
    /// GC-visible) until EmitCall drops it together with these copies after
    /// the call. Pushing has no size limit: the old in-place relocation
    /// reused the region's own lower slots, which only fit while
    /// StackArgs <= RegisterArgs (at most 8 args in total).
    /// </summary>
    private void EmitPushStackArgsForCall(X64Abi.CallSignature sig)
    {
        int pushed = 0;
        for (int i = sig.TotalArgs - 1; i >= sig.RegisterArgs; i--)
        {
            int srcOff = X64Abi.ArgOffsetFromRsp(i, sig.TotalArgs) + 8 * pushed;
            _sb.AppendLine($"    push qword [rsp + {srcOff}]   ; arg{i} (stack-passed)");
            pushed = pushed + 1;
        }
    }

    private void EmitNewObj(IRCall call)
    {
        if (CtorIsValueType?.Invoke(call.Token) == true)
        {
            EmitValueTypeNewObj(call);
            return;
        }
        var (size, ctorLabel, ctorParamCount, vtableLabel, paramKinds) = _resolveNewObj(call.Token);
        _externs.Add("m12_rt_alloc");
        _externs.Add(ctorLabel);
        if (!string.IsNullOrEmpty(vtableLabel))
            _externs.Add(vtableLabel);

        // Shared ABI classification with EmitCall (rcx reserved for this).
        var sig = X64Abi.ClassifyNewObjExplicit(ctorParamCount);
        int regParamCount = sig.RegisterArgs;
        int stackParamCount = sig.StackArgs;

        // record which of this newobj's
        // explicit constructor arguments are Object/Array-typed, and at
        // what rsp-relative offset each one sits at the exact instant
        // `call m12_rt_alloc` executes below (in EITHER branch). Unified
        // offset formula, verified by hand against this function's own
        // existing offset arithmetic: the ORIGINAL arg region (read by
        // address, never popped - see the GC-visibility comments in both
        // branches below) persists, just rsp-shifted, through the alloc
        // call in both branches - extraShift=0 for the <=3-param branch
        // (no scratch region exists), extraShift=8*(stackParamCount+1)
        // for the 4+-param branch (the scratch region's own `sub rsp`,
        // reserved further down, before `call m12_rt_alloc`, shifts the
        // ORIGINAL region's rsp-relative offset by exactly that much -
        // matches this function's own `srcOff` formula for the
        // stack-passed indices once that shift is accounted for). This is
        // pure C# bookkeeping - no NASM text is emitted here, in either
        // branch; see EmitCtorSafepointSection for why.
        if (paramKinds != null && paramKinds.Length > 0)
        {
            int extraShift = stackParamCount == 0 ? 0 : 8 * (stackParamCount + 1);
            List<(int, int)>? entries = null;
            for (int i = 0; i < paramKinds.Length; i++)
            {
                if (paramKinds[i] == GcRefKind.None)
                    continue;
                int rspOffset = 8 * (ctorParamCount - 1 - i) + extraShift;
                int kind = paramKinds[i] == GcRefKind.Object ? 0 : 1;
                (entries ??= new()).Add((rspOffset, kind));
            }
            if (entries != null)
                _ctorSafepoints.Add((call.Offset, entries));
        }

        if (stackParamCount == 0)
        {
            // All explicit params fit in rdx/r8/r9 (<=3 of them) - simple
            // case, no scratch region needed. Constructor arguments are
            // already sitting on the IL stack (newobj itself doesn't pop
            // them).
            //
            // GC-visibility fix: this used to `EmitPopArgsToRegisters`
            // (destructively POP each arg off the real stack into its
            // register) before calling m12_rt_alloc below. m12_rt_alloc
            // itself doesn't clobber rdx/r8/r9 (confirmed by reading
            // runtime.asm - it only pushes/pops its OWN registers), but a
            // POPPED argument no longer has ANY stack-resident copy - if
            // that argument is an Object/Array reference with no other live
            // root, and m12_rt_alloc's own OOM-retry path triggers a real
            // GC collection internally, the conservative stack scanner
            // (which only ever scans the real stack, never registers) would
            // not see it and could wrongly collect it, right before the
            // constructor's own prologue would otherwise have re-spilled it
            // to a scanned stack slot. Fixed by reading register args BY
            // ADDRESS instead - exactly the technique the stackParamCount>0
            // branch below already uses, for the identical reason - leaving
            // the original arg region on the stack (still scanned) until it's
            // explicitly discarded after the constructor call, in the shared
            // tail below.
            //
            // This used to also hardcode 32-bit register names (edx/
            // r8d/r9d) and `mov edx, eax`, silently truncating a long/ulong
            // argument's real upper bits - already fixed separately (see
            // EmitPopArgsToRegisters's own doc comment); this read-by-address
            // loop keeps that same full-64-bit-register behavior.
            EmitLoadRegisterArgsByAddress(sig);
        }
        else
        {
            // 4-7 explicit params (5-8 total with `this`) - some are
            // stack-passed. Unlike EmitCall (whose stack-passed args only
            // need to survive until its OWN immediately-following `call`),
            // a constructor's args must survive `call m12_rt_alloc` (and an
            // optional vtable write) BEFORE `call ctorLabel` ever happens -
            // their original stack positions can't just be "relocated in
            // place" the way EmitCall does, because rsp moves around
            // (m12_rt_alloc's own push/pop of its saved registers, and this
            // method's own `push`/`add rsp`) in between.
            //
            // Fix: reserve a dedicated scratch region - `stackParamCount`
            // slots for the stack-passed args, +1 for the objref itself -
            // via `sub rsp` BEFORE calling m12_rt_alloc (register-bound
            // args are read directly into rdx/r8/r9 first, same survival
            // guarantee as the simple case above). Writing below rsp
            // WITHOUT first reserving it via `sub rsp` would be unsafe here
            // even briefly - a hardware interrupt (this kernel's timer,
            // possibly triggering a scheduler preemption) pushes ITS OWN
            // frame at whatever rsp currently is, with no "red zone"
            // concept protecting unclaimed memory below it - so the
            // reservation must happen first, always.
            //
            // The original ctorParamCount arg slots (now fully copied out -
            // into registers, or into the new scratch region) become dead
            // space sitting directly above the scratch region. There is no
            // way to free "the middle of the stack" while keeping the
            // scratch region below it alive (rsp can only reclaim from the
            // top) - so both regions are freed together in ONE combined
            // `add rsp` right before the final `push rax` result, once the
            // objref has been read back out of the scratch region.
            EmitLoadRegisterArgsByAddress(sig);

            int scratchSlots = stackParamCount + 1; // + 1 for the objref slot
            _sb.AppendLine($"    sub rsp, {8 * scratchSlots}   ; scratch: {stackParamCount} stack-passed ctor arg(s) + objref, survives the alloc call below");
            for (int k = 0; k < stackParamCount; k++)
            {
                int i = regParamCount + k;
                int srcOff = 8 * (ctorParamCount - 1 - i) + 8 * scratchSlots;
                int dstOff = 8 * k;
                _sb.AppendLine($"    mov rax, qword [rsp + {srcOff}]   ; ctor arg{i} (stack-passed)");
                _sb.AppendLine($"    mov qword [rsp + {dstOff}], rax   ; -> scratch");
            }
            int objrefSlotOff = 8 * stackParamCount;

            _sb.AppendLine($"    mov ecx, {size}");
            _sb.AppendLine("    call m12_rt_alloc              ; eax = objref (zeroed by m12_rt_alloc, also for a reused block)");
            _sb.AppendLine($"    mov qword [rsp + {objrefSlotOff}], rax   ; stash into scratch (0 if alloc failed) - survives the ctor call below");
            _sb.AppendLine("    test eax, eax");
            _sb.AppendLine($"    jz {LabelFor(call.Offset)}_skipctor");

            if (!string.IsNullOrEmpty(vtableLabel))
            {
                _sb.AppendLine($"    lea rbx, [rel {vtableLabel}]    ; rbx = this class's vtable");
                _sb.AppendLine("    mov [rax], rbx                  ; object header (offset 0) = vtable pointer");
            }
            EmitGcLayout(GcLayoutOfNewObj?.Invoke(call.Token), "rax", "rbx");

            // Stack-passed ctor args, copied from scratch into their real
            // pre-call slots - same "arg4 ends up closest to the return
            // address" convention EmitCall uses (ArgFrameOffset's own
            // [rbp+16]=arg4, [rbp+24]=arg5, ... from the callee's side).
            // rsp doesn't move between here and `call ctorLabel`, so these
            // land exactly where the call needs them.
            // Pushed in REVERSE order (k=stackParamCount-1 first, k=0 last)
            // so k=0 (the first stack-passed param) ends up on top - closest
            // to the return address, matching the convention above. Each
            // iteration reads from a CONSTANT offset relative to whatever
            // rsp currently is (`8*(stackParamCount-1)`, verified by hand:
            // as rsp drops by 8 per push, the absolute address this offset
            // resolves to also drops by 8, walking through the scratch
            // region's remaining unconsumed entries in exactly the right
            // order) - not `8*k`, which would re-read the same slot forever
            // once rsp starts moving.
            for (int m = 0; m < stackParamCount; m++)
            {
                _sb.AppendLine($"    mov rax, qword [rsp + {8 * (stackParamCount - 1)}]   ; next scratch ctor arg, reverse push order");
                _sb.AppendLine("    push rax");
            }
            // objref's distance from rsp doubled (to 2*stackParamCount
            // slots) after those pushes - verified by hand: objref sat
            // `stackParamCount` slots above the scratch base before any
            // push, and `stackParamCount` pushes each added 1 more slot of
            // distance from the (now much lower) rsp.
            _sb.AppendLine($"    mov rcx, qword [rsp + {8 * (2 * stackParamCount)}]   ; this = objref");
            _sb.AppendLine($"    call {ctorLabel}");
            // Drop the just-pushed stack args (caller cleanup, matching
            // EmitCall's own convention) - objref is still at the same
            // scratch offset relative to rsp now that these are gone.
            _sb.AppendLine($"    add rsp, {8 * stackParamCount}");
            _sb.AppendLine($"{LabelFor(call.Offset)}_skipctor:");
            _sb.AppendLine($"    mov rax, qword [rsp + {objrefSlotOff}]   ; retrieve objref (rax may have been clobbered by the ctor call)");
            _sb.AppendLine($"    add rsp, {8 * scratchSlots}   ; release scratch");
            _sb.AppendLine($"    add rsp, {8 * ctorParamCount}   ; release the original (now dead) arg slots - see this branch's own comment above");
            _sb.AppendLine("    push rax                        ; newobj result is the same objref");
            return;
        }

        _sb.AppendLine($"    mov ecx, {size}");
        _sb.AppendLine("    call m12_rt_alloc              ; eax = objref (zeroed by m12_rt_alloc, also for a reused block)");
        _sb.AppendLine("    test eax, eax");
        _sb.AppendLine($"    jz {LabelFor(call.Offset)}_oom");

        // (real virtual dispatch): object header - offset 0 of every
        // class instance holds a pointer to its class's vtable (own fields
        // start right after it, at +8 - see ComputeLayoutFor in Program.cs).
        // Written here, before the constructor runs, so a virtual call made
        // from inside the constructor already dispatches correctly. This is
        // separate from the GC's own bookkeeping header at objref-16 (size/
        // mark bits) - a conservative GC scan sees this word too, but since
        // vtableLabel lives in static .data (never inside m12_heap), it's
        // silently ignored as "not a valid heap block" rather than treated
        // as a reference to trace.
        if (!string.IsNullOrEmpty(vtableLabel))
        {
            _sb.AppendLine($"    lea rbx, [rel {vtableLabel}]    ; rbx = this class's vtable");
            _sb.AppendLine("    mov [rax], rbx                  ; object header (offset 0) = vtable pointer");
        }
        EmitGcLayout(GcLayoutOfNewObj?.Invoke(call.Token), "rax", "rbx");

        // Keep objref on the real stack (not a register) because the
        // constructor body may touch any register (like rbx for its own
        // arithmetic operations) - the stack is the only place guaranteed to
        // stay intact.
        _sb.AppendLine("    push rax                        ; save objref before calling constructor");
        _sb.AppendLine("    mov ecx, eax                    ; this = objref");
        _sb.AppendLine($"    call {ctorLabel}");
        _sb.AppendLine("    pop rax                         ; restore objref (constructor is void, no return value)");
        _sb.AppendLine($"    jmp {LabelFor(call.Offset)}_done");
        _sb.AppendLine($"{LabelFor(call.Offset)}_oom:");
        _sb.AppendLine("    xor eax, eax                    ; allocation failed -> objref = NULL");
        _sb.AppendLine($"{LabelFor(call.Offset)}_done:");
        if (ctorParamCount > 0)
            // Discard the original (now dead) ctor-arg region - left on the
            // stack until now specifically so the GC-visibility fix above
            // (register args read by address, not popped) actually works;
            // safe to drop unconditionally here since both the OOM and
            // success paths converge at this label, and the ctor call (if
            // it happened) never itself depended on this region.
            _sb.AppendLine($"    add rsp, {8 * ctorParamCount}   ; release the original ctor-arg region");
        _sb.AppendLine("    push rax                        ; newobj result is the same objref");
    }

    /// <summary>
    /// Destructive pop into ArgRegs64[regOffset..]. Part of call lowering —
    /// only for EmitCall when all args fit in registers. EmitNewObj always
    /// uses EmitLoadRegisterArgsByAddress instead (GC-visible across alloc).
    /// Full 64-bit moves only (never edx/r8d/r9d).
    /// </summary>
    private void EmitPopArgsToRegisters(int count, int regOffset)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            _sb.AppendLine("    pop rax");
            _sb.AppendLine($"    mov {X64Abi.ArgRegs64[regOffset + i]}, rax");
        }
    }

    private void EmitCall(IRCall call, bool isVirtual)
    {
        var (target, argCount, returnsVoid, isInstance, targetIsVirtual, virtualSlot) = _resolveCallTarget(call.Token);

        // call is only valid for static methods, callvirt only for instance
        // methods - this check prevents a silent miscompile (like forgetting
        // this).
        if (isVirtual && !isInstance)
            throw new NotSupportedException($"callvirt on a static method ({target}) is invalid");

        // A plain `call` to an instance method (base.M(), a struct method,
        // `new C().M()`) is a direct, non-virtual call without a null check -
        // exactly ECMA's meaning of call.

        if (argCount > X64Abi.MaxArgCount)
            throw new NotSupportedException(
                $"Calling {target}: {argCount} arguments exceeds maximum {X64Abi.MaxArgCount} (including this)");

        // Struct return >8 bytes: argCount already counts the hidden LAST
        // argument - the address of this call site's own buffer in our frame
        // (reserved before the prologue, see ReserveReturnBuffers). Pushing
        // it here makes it the last IL argument; the callee copies its result
        // there and returns the same address in rax, which is pushed below as
        // the struct value (a struct >8 bytes travels as its address).
        if (_retBufOffset.TryGetValue(call, out int retBuf))
        {
            _sb.AppendLine($"    lea rax, [rbp-{retBuf}]   ; hidden struct-return buffer (last argument)");
            _sb.AppendLine("    push rax");
        }
        int constrainedTok = call.Source?.ConstrainedToken ?? 0;
        if (constrainedTok != 0 && isVirtual)
            EmitConstrainedThis(call, constrainedTok, argCount, ref target, ref isVirtual, ref targetIsVirtual);

        // IL eval stack (real hw stack) holds, from top (rsp) down:
        //   [rsp + 0]                = arg(argCount-1)  (last arg, pushed last)
        //   [rsp + 8*(argCount-1)]   = arg0             (first arg, pushed first)
        // i.e. arg i lives at [rsp + 8*(argCount-1-i)].
        //
        // Args 0..3 go in rcx,rdx,r8,r9 (full 64-bit registers - see
        // EmitPrologue's comment on why this is always safe here). Args
        // 4..N-1 go on the real stack, ordered so arg4 ends up closest to
        // the return address (matching ArgFrameOffset: [rbp+16]=arg4,
        // [rbp+24]=arg5, ...).
        // Shared ABI classification with EmitNewObj.
        var sig = X64Abi.ClassifyCall(argCount);

        if (sig.StackArgs == 0)
        {
            // All args fit in registers - plain pop is fine here.
            EmitPopArgsToRegisters(argCount, 0);
        }
        else
        {
            // >4 args: load register args by address, push copies of the
            // stack args (same register helper EmitNewObj uses).
            EmitLoadRegisterArgsByAddress(sig);
            EmitPushStackArgsForCall(sig);
        }

        if (isVirtual)
        {
            // callvirt always simulates C#'s free null-check
            // (NullReferenceException) - whether dispatch is direct or via
            // vtable: if this is zero, we panic instead of accessing invalid
            // memory.
            _externs.Add("m12_rt_throw_null");
            _sb.AppendLine("    test ecx, ecx                ; this == null?");
            _sb.AppendLine($"    jnz {LabelFor(call.Offset)}_notnull");
            _sb.AppendLine("    call m12_rt_throw_null          ; Never comeback (panic + halt)");
            _sb.AppendLine($"{LabelFor(call.Offset)}_notnull:");
        }

        // (real virtual dispatch): callvirt to a truly virtual method
        // (class override or interface method - both have a single global
        // slot, step 2 in Program.cs) dispatches from the object's own
        // vtable, not a static compile-time resolve. A non-virtual method
        // (whether called with call, or with callvirt - the latter only for
        // the free null-check) is always called directly, because only one
        // implementation is possible.
        if (isVirtual && targetIsVirtual && virtualSlot >= 0)
        {
            // ecx from the argument-loading loop above already has this right now.
            _sb.AppendLine($"    ; virtual dispatch: {target} (slot {virtualSlot})");
            _sb.AppendLine("    mov eax, ecx                 ; eax = this");
            _sb.AppendLine("    mov rbx, [rax]                ; rbx = vtable pointer (object header)");
            _sb.AppendLine($"    call qword [rbx + {virtualSlot * 8}]");
        }
        else
        {
            _externs.Add(target);   // if target is this same method (recursive call), it's removed below
            _sb.AppendLine($"    call {target}");
        }
        // Drop the pushed stack-arg copies AND the whole IL arg region below
        // them - everything this call put on the stack. (Getting this count
        // wrong is how an earlier version leaked TotalArgs - 2*StackArgs
        // slots per call: `x + F(5 args)` popped a leftover argument instead
        // of x - found by test mmapstress; AbiRegressionTest.RunStackBalance
        // guards it.)
        if (sig.StackArgs > 0)
            _sb.AppendLine($"    add rsp, {8 * (sig.StackArgs + sig.TotalArgs)}   ; stack-arg copies + the arg region");

        if (!returnsVoid)
            _sb.AppendLine("    push rax");
    }

    // Register args 0..3: [rbp-8], [rbp-16], ...
    // Stack args 4..: [rbp+16], [rbp+24], ... (ret at +8, saved rbp at +0)
    // (ABI centralization): ArgAddr/ArgFrameOffset/Align16 moved to
    // X64Abi.cs - this file now calls X64Abi.* everywhere it used to have
    // its own copy. See X64Abi.cs's doc comment for why.
    private int ArgOffset(int index) => 8 * (index + 1); // frame slot index for sizing only
    private int LocalOffset(int index) => _localLowOffset[index];
    private string LabelFor(int ilOffset) => $".{_label}_L_{ilOffset:X4}";
}
