namespace M12.AOT.IL;

/// <summary>
/// A lightweight verification pass, run once per method right after
/// ILReader.Decode (and any ctor-chain rewriting) and before X64CodeGenerator
/// ever sees the instruction list. Originally purely structural (branch
/// targets, arg/local index bounds, fall-through) - see the three checks
/// still first in Verify() below.
///
/// Extended with a real typed stack simulation. The three original
/// checks never needed a type system - this one does, and it's worth being
/// explicit about what "type" means here, because this compiler's own IR
/// has already thrown almost all of it away by the time an ILInstruction
/// exists: M12Op has no type tag on any operand, and X64CodeGenerator used
/// to compile every Add/Sub/Ceq/etc as a plain 32-bit register op
/// regardless of what the two operands conceptually are. The one type
/// distinction this compiler DOES already carry through its metadata layer
/// is GcRefKind (None/Object/Array), computed by SignatureTypes'
/// GetParamRefKinds/GetLocalSizes/ResolveTypeSize for GC root-table
/// purposes. This pass reuses exactly that - it does not invent a new type
/// system, and it does not touch the GC's own (deliberately still coarse)
/// tracking. It only asks, at compile time, using metadata the compiler
/// already reads for other reasons: does the simulated evaluation stack's
/// shape make sense at every point in this method, including at every
/// place two flows of control merge?
///
/// What "make sense" means concretely:
///   - Every opcode's declared arity (how many values it pops/pushes) is
///     modeled exactly (cross-checked against X64CodeGenerator's own
///     per-opcode codegen, not guessed from the general CIL spec - a few of
///     this compiler's opcodes have simplified semantics, e.g. Switch always
///     falls through in addition to conditionally jumping).
///   - Arithmetic/bitwise ops (Add, Sub, Mul, Shl, Not, ...) reject an
///     Object or Array operand - Add(int,int) is valid, Add(object,int) is
///     not.
///   - A value stored into a local/argument/field/static field must be
///     compatible with that slot's declared kind (an Object can't be
///     silently stored where the declared type is a plain value, or vice
///     versa).
///   - A branch/switch/leave target, and an exception handler's entry point,
///     must see the SAME stack shape (same height, same per-slot kind)
///     regardless of which predecessor control arrived from - this is the
///     actual "stack simulation across control flow" this pass adds; the
///     three pre-existing checks above only ever verified a target offset
///     *exists*, never what the stack looks like when execution gets there.
///
/// Real i64/u64 support: every stack slot also carries a WIDTH
/// (32-bit vs 64-bit), resolved from the exact same metadata as GcRefKind
/// (a Value-kind slot is wide only for a declared long/ulong - see
/// ResolveTypeSize's own doc comment on why native int/native uint
/// deliberately stay non-wide for now). This pass is what actually decides
/// width for width-sensitive opcodes (Add/Sub/Mul/Div/DivUn/Rem/RemUn/Neg/
/// Not/And/Or/Xor/Shl/Shr/ShrUn/Ceq/Cgt/CgtUn/Clt/CltUn/Beq/Bne/Bgt/Bge/Blt/
/// Ble/BrTrue/BrFalse) and writes it back onto the instruction itself
/// (ILInstruction.ResultType) for X64CodeGenerator to read.
///
/// Worklist over basic-block entry points, NOT a single linear pass:
/// the original version of this pass walked `instrs` once, top to bottom,
/// treating anything reached only by falling through an unconditional
/// terminator (with no OTHER already-recorded incoming edge yet) as
/// "provably dead code" to skip. That is wrong for an extremely common
/// compiled shape this codebase's own `while`/`for` loops all produce:
/// an unconditional `br` PAST the loop body straight to a condition check
/// placed at the bottom, with the body itself reached ONLY via that
/// condition check's own backward branch - which, in a single top-to-
/// bottom pass, hasn't been visited yet by the time the scan first reaches
/// the body. The body was therefore silently never simulated at all - not
/// wrongly typed, just never checked, and (worse) any
/// width-sensitive instruction inside it never got its `Wide` flag set,
/// silently defaulting to 32-bit codegen for what was actually a 64-bit
/// operation. Found for real: Scheduler.OnTimerTick's sleep-expiry loop
/// comparing `long` deadlines via `cmp eax, ebx` instead of `cmp rax, rbx`.
/// Fixed by driving the simulation from a proper worklist of individual
/// instruction offsets (see VerifyStack below) - every offset is enqueued
/// exactly by the real edges that can reach it (fall-through and/or branch,
/// forward or backward), regardless of which one is discovered first, and
/// is only skipped if it is never actually enqueued by anything (truly
/// unreachable code, which then has nothing to verify).
///
/// One deliberate wrinkle: LdcI4 with operand 0 is ambiguous by construction
/// - ILReader.cs maps CIL's `ldnull` onto the exact same M12Op.LdcI4(0) as a
/// plain `ldc.i4.0` (see that file's own comment on opcode 0x14), so the two
/// still can't be told apart at the M12Op level itself. (real null vs
/// zero): ILReader now additionally tags the instruction with
/// ILInstruction.IsNullLiteral for the one case that actually came from a
/// real `ldnull`, so this pass CAN tell them apart, and treats them as two
/// separate kinds instead of one shared escape hatch:
///   - TypeKind.Null (from a real `ldnull`) is compatible only with Object/
///     Array (or another Null) - never with a plain Value. A null reference
///     can be assigned/returned/compared wherever an object/array is
///     expected (the alternative would reject every `SomeRef x = null;` in
///     the codebase), but can no longer silently reach an arithmetic op.
///   - TypeKind.AnyZero (from a real `ldc.i4.0`-shaped literal) stays a
///     polymorphic Value of unknown WIDTH only (never any kind but Value) -
///     `long x = 0;` really does compile to `ldc.i4.0` with no width tag, so
///     this is what lets that keep working, refined toward a concrete width
///     the first time a join point or store reveals one. (LdcI4(0) is never
///     itself wide - a real 64-bit zero constant is `ldc.i8 0`, a different
///     M12Op, LdcI8 - so this leniency costs nothing: 0 zero-extended is
///     bit-identical to 0 sign-extended.)
///
/// AnyZero is not carried on IR nodes. `IRGraphBuilder` forces numeric `ldc.i4.0` to
/// `Const{Value=0, Type=I32}` and keeps `ldnull` as `ResultType=Null`
/// completely separate. Verifier still pushes `TypeKind.AnyZero` on the
/// *typed stack simulation* so `long x = 0;` (`ldc.i4.0; stloc` with no
/// conv) continues to type-check - that escape hatch is Verifier-only and
/// does not appear in the final IR. Null compatibility:
/// Null→Object ✓, Null→Array ✓, Null→I32 ✗, Null as arithmetic operand ✗.
///
/// What this still does NOT do (real, honest limits, not full ECMA-335
/// verification): `TypeKind` distinguishes int32/uint32/int64/uint64/native-int/native-uint/pointer as
/// separate kinds (see TypedValue.cs), but `Compatible` deliberately treats
/// all of them as mutually interchangeable at a store/join/arg-pass as long
/// as they agree on width (`IsScalar()` + `Wide`, not exact `Kind` equality)
/// - CIL itself freely mixes native int and int32 in arithmetic too, and
/// this preserves that same leniency rather than newly rejecting it. Native
/// int/native uint stay non-wide by deliberate scope choice (see
/// ResolveTypeSize).
/// </summary>
public static class Verifier
{
    public static void Verify(
        string methodDesc,
        List<ILInstruction> instrs,
        int argCount,
        int localCount,
        GcRefKind[] argKinds,
        bool[] argWidths,
        int[] argSizes,
        int[] argStructTokens,
        GcRefKind[] localKinds,
        bool[] localWidths,
        int[] localSizes,
        int[] localStructTokens,
        GcRefKind returnKind,
        bool returnWide,
        bool returnsVoid,
        List<ExceptionHandler> ehRegions,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind, bool ReturnWide, bool ReturnsVoid)> resolveCall,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind)> resolveCtor,
        Func<int, (GcRefKind Kind, TypeKind NumericKind, int Size, bool Signed, int StructToken)> resolveFieldKind,
        // struct return types (token, size; token 0 = not a struct): of a
        // call target, and of the method being verified
        Func<int, (int StructToken, int Size)> resolveReturnStruct,
        (int StructToken, int Size) currentReturnStruct,
        // struct element type of ldelem / stelem <token>: (struct token, size), 0 = not a struct
        Func<int, (int StructToken, int Size)> resolveElemStruct,
        out Dictionary<int, int> entryDepths,
        out Dictionary<int, int> exitDepths,
        Func<int, TypeTokenInfo>? resolveType = null,
        Func<int, TypedValue?>? resolveCtorValue = null)
    {
        var offsets = new HashSet<int>();
        foreach (var i in instrs)
            offsets.Add(i.Offset);

        foreach (var instr in instrs)
        {
            switch (instr.Op)
            {
                case M12Op.Br:
                case M12Op.BrTrue:
                case M12Op.BrFalse:
                case M12Op.Beq:
                case M12Op.Bne:
                case M12Op.Bgt:
                case M12Op.Bge:
                case M12Op.Blt:
                case M12Op.Ble:
                case M12Op.BgeUn:
                case M12Op.BgtUn:
                case M12Op.BleUn:
                case M12Op.BltUn:
                case M12Op.Leave:
                    CheckTarget(methodDesc, instr.Offset, instr.BranchTarget, offsets);
                    break;

                case M12Op.Switch:
                    foreach (int t in instr.SwitchTargets!)
                        CheckTarget(methodDesc, instr.Offset, t, offsets);
                    break;

                case M12Op.LdArg:
                case M12Op.StArg:
                case M12Op.Ldarga:
                    CheckIndex(methodDesc, instr.Offset, "argument", (int)instr.IntOperand, argCount);
                    break;

                case M12Op.LdLoc:
                case M12Op.StLoc:
                case M12Op.Ldloca:
                    CheckIndex(methodDesc, instr.Offset, "local", (int)instr.IntOperand, localCount);
                    break;
            }
        }

        if (instrs.Count > 0)
        {
            var last = instrs[instrs.Count - 1];
            bool isTerminal = last.Op == M12Op.Ret || last.Op == M12Op.Throw || last.Op == M12Op.Rethrow
                || last.Op == M12Op.Br || last.Op == M12Op.Leave || last.Op == M12Op.EndFinally;
            if (!isTerminal)
                throw new NotSupportedException(
                    $"{methodDesc}: method body falls off its own end - last instruction at IL_{last.Offset:X4} " +
                    $"is {last.Op}, not a terminator (Ret/Throw/Br/Leave/EndFinally). Malformed IL - this would " +
                    "otherwise run off the end of its code into whatever follows it.");
        }

        VerifyStack(methodDesc, instrs, argKinds, argWidths, argSizes, argStructTokens, localKinds, localWidths, localSizes, localStructTokens,
            returnKind, returnWide, returnsVoid, ehRegions,
            resolveCall, resolveCtor, resolveFieldKind, resolveReturnStruct, currentReturnStruct, resolveElemStruct, out entryDepths, out exitDepths, resolveType, resolveCtorValue);
    }

    private static void CheckTarget(string methodDesc, int fromOffset, int target, HashSet<int> offsets)
    {
        if (!offsets.Contains(target))
            throw new NotSupportedException(
                $"{methodDesc}: branch at IL_{fromOffset:X4} targets IL_{target:X4}, which is not the start of " +
                "any instruction in this method. Malformed IL.");
    }

    private static void CheckIndex(string methodDesc, int offset, string kind, int index, int count)
    {
        if (index < 0 || index >= count)
            throw new NotSupportedException(
                $"{methodDesc}: IL_{offset:X4} references {kind} #{index}, but this method only has {count} " +
                $"{kind}(s). Malformed IL - this would otherwise silently read/write the wrong stack-frame slot " +
                "instead of failing to build.");
    }

    // ================= : typed stack simulation =================
    //
    // the kind+width type this simulation computes is no
    // longer a private TypeKind/TypedValue local to this pass - it's the public
    // TypeKind/TypedValue in TypedValue.cs, so the result can actually be
    // persisted onto the instruction (see the Push() local function below)
    // instead of being thrown away. See docs/EN/CompilerArchitecture.md's Typed
    // IR roadmap.

    private static TypedValue FromGc(GcRefKind k, bool wide) => k switch
    {
        GcRefKind.Object => TypedValue.Obj,
        GcRefKind.Array => TypedValue.Arr,
        _ => wide ? TypedValue.I64 : TypedValue.I32,
    };

    // Aggregate struct-by-value support: same as FromGc, but for a local/arg
    // slot that might be a struct >8 bytes (structToken!=0 && size>8) -
    // represented as TypeKind.Struct (an address - see that kind's own doc
    // comment). A struct <=8 bytes falls through to the unchanged FromGc
    // path (structToken is still nonzero there, but size<=8 keeps it on the
    // pre-existing plain-Value behavior).
    // A struct >8 bytes is carried as its address (TypeKind.Struct). A struct
    // of <=8 bytes is carried as its raw bytes in one 8-byte stack slot - a
    // scalar - but keeps its StructToken, so ldfld on such a VALUE (ldarg p;
    // ldfld A) reads the field out of the slot instead of treating the bytes
    // as an address (see X64CodeGenerator's LdFld).
    private static TypedValue FromGcOrStruct(GcRefKind k, bool wide, int size, int structToken)
    {
        if (structToken == TypedValue.F32Token)
            return TypedValue.F32;
        if (structToken == TypedValue.F64Token)
            return TypedValue.F64;
        if (structToken != 0 && !StackSlot.Fits(size))
            return TypedValue.FromStruct(structToken, size);
        if (structToken != 0)
            return FromGc(k, wide) with { StructToken = structToken };
        return FromGc(k, wide);
    }

    private static TypedValue ReturnValueType(GcRefKind k, bool wide, (int StructToken, int Size) rs) =>
        rs.StructToken != 0 ? FromGcOrStruct(k, wide, rs.Size, rs.StructToken) : FromGc(k, wide);

    /// <summary>Kind+width compatible for a store/arg-pass/merge check.
    /// AnyZero (LdcI4(0)/ldnull) is compatible with anything, any width -
    /// see this file's class doc comment on why that costs nothing.</summary>
    private static bool Compatible(TypedValue a, TypedValue b)
    {
        if (a.Kind == TypeKind.Null || b.Kind == TypeKind.Null)
        {
            // Null is only ever a valid Object/Array-typed value (or another
            // Null) - never a plain Value. This is the actual fix: unlike the
            // old AnyZero, a real null can no longer merge with a numeric
            // value.
            var other = a.Kind == TypeKind.Null ? b : a;
            return other.Kind == TypeKind.Object || other.Kind == TypeKind.Array || other.Kind == TypeKind.Null;
        }
        if (a.Kind == TypeKind.AnyZero || b.Kind == TypeKind.AnyZero)
        {
            // AnyZero is now purely "a numeric 0 of unknown width" (ldnull no
            // longer reaches this branch at all - see LdcI4 below) - compatible
            // with any scalar width, but, unlike before, never with Object/Array.
            var other = a.Kind == TypeKind.AnyZero ? b : a;
            return other.Kind.IsScalar() || other.Kind == TypeKind.AnyZero;
        }
        if (a.Kind == TypeKind.Struct || b.Kind == TypeKind.Struct)
        {
            // Aggregate struct-by-value support: unlike Object/Array (where
            // every value of that Kind is interchangeable - all objects are
            // TypeKind.Object regardless of class), two struct values are
            // only compatible when they're the SAME struct type - byte
            // layout differs per type, so a byte-safe memberwise copy
            // requires it. A plain Kind==Kind check (the fallback below)
            // would wrongly accept two different struct types just because
            // both happen to be TypeKind.Struct.
            return a.Kind == TypeKind.Struct && b.Kind == TypeKind.Struct && a.StructToken == b.StructToken;
        }
        // Real TypeKind split: I32/U32/I64/U64/NativeInt/
        // NativeUInt/Pointer are all mutually compatible as long as they
        // agree on width (IsScalar()+Wide, not exact Kind equality) - this
        // is deliberately the SAME leniency `a.Kind == b.Kind` gave back
        // when they were all one shared ValueKind.Value member, so nothing
        // that compiled before this split stops compiling now (see this
        // file's own class doc comment).
        if (a.Kind.IsScalar() && b.Kind.IsScalar())
            return a.Wide == b.Wide;
        // an array is an object (object o = arr; Array-typed parameters)
        if ((a.Kind == TypeKind.Object && b.Kind == TypeKind.Array) || (a.Kind == TypeKind.Array && b.Kind == TypeKind.Object))
            return true;
        return a.Kind == b.Kind;
    }

    private static string Describe(TypedValue s) => s.Kind switch
    {
        TypeKind.Object => "object",
        TypeKind.Array => "array",
        TypeKind.AnyZero => "0 (numeric)",
        TypeKind.Null => "null",
        TypeKind.Struct => $"struct (type token 0x{s.StructToken:X}, {s.ByteSize} bytes)",
        TypeKind.I32 => "int",
        TypeKind.U32 => "uint",
        TypeKind.I64 => "long",
        TypeKind.U64 => "ulong",
        TypeKind.NativeInt => "nint",
        TypeKind.NativeUInt => "nuint",
        TypeKind.Pointer => "pointer",
        _ => s.Wide ? "64-bit value" : "value",
    };

    private static void VerifyStack(
        string methodDesc,
        List<ILInstruction> instrs,
        GcRefKind[] argKinds,
        bool[] argWidths,
        int[] argSizes,
        int[] argStructTokens,
        GcRefKind[] localKinds,
        bool[] localWidths,
        int[] localSizes,
        int[] localStructTokens,
        GcRefKind returnKind,
        bool returnWide,
        bool returnsVoid,
        List<ExceptionHandler> ehRegions,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind, bool ReturnWide, bool ReturnsVoid)> resolveCall,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind)> resolveCtor,
        Func<int, (GcRefKind Kind, TypeKind NumericKind, int Size, bool Signed, int StructToken)> resolveFieldKind,
        // struct return types (token, size; token 0 = not a struct): of a
        // call target, and of the method being verified
        Func<int, (int StructToken, int Size)> resolveReturnStruct,
        (int StructToken, int Size) currentReturnStruct,
        // struct element type of ldelem / stelem <token>: (struct token, size), 0 = not a struct
        Func<int, (int StructToken, int Size)> resolveElemStruct,
        out Dictionary<int, int> entryDepths,
        out Dictionary<int, int> exitDepths,
        Func<int, TypeTokenInfo>? resolveType = null,
        Func<int, TypedValue?>? resolveCtorValue = null)
    {
        entryDepths = new Dictionary<int, int>();
        exitDepths = new Dictionary<int, int>();
        var exitDepthsW = exitDepths;   // (out params cannot be captured)
        if (instrs.Count == 0)
            return;

        var indexOf = new Dictionary<int, int>();
        for (int idx = 0; idx < instrs.Count; idx++)
            indexOf[instrs[idx].Offset] = idx;

        // The stack shape KNOWN at a given IL offset, from whichever edges
        // (fall-through and/or branch, forward or backward) have been
        // processed so far. Seeded up front for exception handler entries -
        // see EH regions below - populated lazily everywhere else, by
        // Enqueue, the first time any real edge into that offset is found.
        var recorded = new Dictionary<int, List<TypedValue>>();

        // One offset = one worklist item = simulate exactly that one
        // instruction, then Enqueue whatever it falls through to / branches
        // to. `queued` avoids duplicate pending entries; `settled` marks an
        // offset that has already been simulated at least once with its
        // CURRENT recorded shape, so a later edge into it that doesn't
        // actually change that shape (already-consistent, or a no-op
        // refinement) doesn't re-simulate the same instruction again -
        // refinement (AnyZero -> a concrete kind/width) is the only thing
        // that ever changes an already-recorded shape, and it can only
        // happen a bounded number of times (once per stack slot, ever), so
        // this always terminates.
        var worklist = new Queue<int>();
        var queued = new HashSet<int>();
        var settled = new HashSet<int>();

        void Enqueue(int offset, List<TypedValue> incoming)
        {
            if (recorded.TryGetValue(offset, out var existing))
            {
                if (!StacksMatch(existing, incoming))
                    throw Mismatch(methodDesc, offset, existing, incoming);
                bool unchanged = SlotsIdentical(existing, incoming);
                RefineInto(existing, incoming);
                if (unchanged && settled.Contains(offset))
                    return;
            }
            else
            {
                recorded[offset] = new List<TypedValue>(incoming);
            }
            if (queued.Add(offset))
                worklist.Enqueue(offset);
        }

        Enqueue(instrs[0].Offset, new List<TypedValue>());
        // A catch handler's entry has the caught exception object
        // already on the stack (X64CodeGenerator really does push it there,
        // matching CLR semantics - see its own "push exception object"
        // comment); a finally/fault handler's entry is always empty. Either
        // way, this offset is never reached by a normal branch or
        // fall-through in the IL stream, so nothing would otherwise ever
        // enqueue it.
        foreach (var eh in ehRegions)
        {
            Enqueue(eh.HandlerStart, eh.Kind == EhKind.Catch ? new List<TypedValue> { TypedValue.Obj } : new List<TypedValue>());
            if (eh.FilterStart >= 0)
                Enqueue(eh.FilterStart, new List<TypedValue> { TypedValue.Obj });
        }

        while (worklist.Count > 0)
        {
            int offset = worklist.Dequeue();
            queued.Remove(offset);
            settled.Add(offset);

            int idx = indexOf[offset];
            var instr = instrs[idx];
            var stack = new List<TypedValue>(recorded[offset]);

            // centralized here instead of scattered
            // instr.Wide writes - every stack-producing case in the switch
            // below routes through this one closure, so every one of them
            // now persists its real computed type onto the instruction
            // itself, not just the width-sensitive subset ResolveOpWidth
            // covers below.
            void Push(TypedValue s)
            {
                stack.Add(s);
                instr.ResultType = s;
            }
            TypedValue Pop(string what)
            {
                if (stack.Count == 0)
                    throw new NotSupportedException(
                        $"{methodDesc}: IL_{instr.Offset:X4} ({instr.Op}) pops {what} off an empty stack. " +
                        "Malformed IL - operand count doesn't match this opcode's real arity.");
                var v = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                return v;
            }
            void Require(TypedValue v, bool ok, string what)
            {
                if (!ok)
                    throw new NotSupportedException(
                        $"{methodDesc}: IL_{instr.Offset:X4} ({instr.Op}) - {what}, but the operand is " +
                        $"{Describe(v)}.");
            }
            void RequireValue(TypedValue v, string what) => Require(v, v.Kind.IsScalar() || v.Kind == TypeKind.AnyZero, what);
            static bool IsFl(TypedValue v) => TypedValue.IsFloat(v.Kind);
            // float / double operands of a binary op or comparison: both float;
            // mixed float + double computes in double (ECMA: both are type F).
            // instr.ResultType = that float type (a comparison or branch keeps
            // its operand type there, exactly as for integers - ResolveOpWidth).
            // the operand of a conv.*: an integer or a float (codegen reads which
            // through instr.OperandType)
            TypedValue ConvSource()
            {
                var v = Pop("the converted value");
                if (!IsFl(v))
                    RequireValue(v, "a numeric conversion needs a plain value operand");
                instr.OperandType = v;
                return v;
            }
            TypedValue FloatPair(TypedValue a, TypedValue b, string what)
            {
                Require(IsFl(a) ? b : a, IsFl(a) && IsFl(b), what + " needs two float operands");
                // Roslyn always converts explicitly (conv.r8) before mixing float
                // and double; codegen relies on one operand type
                Require(b, a.Kind == b.Kind, what + " mixes float and double without a conv");
                var r = a.Kind == TypeKind.F64 ? TypedValue.F64 : TypedValue.F32;
                instr.ResultType = r;
                return r;
            }
            // Reject only Array (arrays have no fields) - a field receiver is
            // legitimately either a real heap object reference (ldarg/ldloc/
            // ldfld on a class-typed value) OR a raw struct address pushed by
            // Ldloca/Ldflda/Ldelema (ldloca_s + ldfld struct-field access) -
            // X64CodeGenerator's LdFld/StFld/Ldflda codegen is identical
            // either way (plain pop rax + [rax+offset]), so both are valid.
            // ... or a struct >8 bytes as a VALUE (ldarg/ldloc of a struct
            // parameter or local, then ldfld): such a value is carried as its
            // address (TypeKind.Struct), so the same [rax+offset] codegen
            // applies - this used to be rejected, so a method could take a
            // struct parameter but never read its fields (AbiMatrixTest).
            void RequireFieldReceiver(TypedValue v, string what) => Require(v, v.Kind == TypeKind.Object || v.Kind.IsScalar() || v.Kind == TypeKind.Null || v.Kind == TypeKind.Struct, what);
            void RequireArray(TypedValue v, string what) => Require(v, v.Kind == TypeKind.Array || v.Kind == TypeKind.Null, what);
            void RequireObject(TypedValue v, string what) => Require(v, v.Kind == TypeKind.Object || v.Kind == TypeKind.Null, what);
            static bool IsRef(TypedValue v) => v.Kind == TypeKind.Object || v.Kind == TypeKind.Array || v.Kind == TypeKind.Null;
            TypeTokenInfo Resolve(ILInstruction ins)
            {
                if (resolveType == null)
                    throw new NotSupportedException($"{methodDesc}: IL_{ins.Offset:X4} ({ins.Op}) needs type information (no resolver)");
                return resolveType((int)ins.IntOperand);
            }
            void CheckStore(TypedValue declared, TypedValue value, string what)
            {
                if (!Compatible(declared, value))
                    throw new NotSupportedException(
                        $"{methodDesc}: IL_{instr.Offset:X4} ({instr.Op}) stores a {Describe(value)} into " +
                        $"{what}, which is declared {Describe(declared)}. This would compile today but is not " +
                        "a valid assignment.");
            }
            // For a width-sensitive binary op, resolves the real
            // operand width (erroring on a genuine mismatch between two
            // known-width value operands - AnyZero defers to whichever side
            // actually has a width, per this file's class doc comment) and
            // annotates instr.ResultType so X64CodeGenerator picks the right
            // register size. Also used by ops that push nothing themselves
            // (the branch/compare cases below) - there, ResultType records
            // the operand type that decided the comparison's width, not a
            // pushed value's type (see ILInstruction.ResultType's own doc
            // comment on this dual role).
            bool ResolveOpWidth(TypedValue a, TypedValue b, string what)
            {
                bool aKnown = a.Kind != TypeKind.AnyZero;
                bool bKnown = b.Kind != TypeKind.AnyZero;
                // An int32 meeting a 64-bit operand widens to it, sign-extended
                // (ECMA-335 III.1.6: int32 with native int gives native int -
                // Roslyn emits `p + 1`, `p - n` so, with no conv.i before the
                // int). Native int, pointers and addresses are 64-bit:
                // a pointer local reads as I64, so a long meets
                // the same rule (Roslyn never mixes a long without conv.i8).
                // instr.Widen tells codegen which operand to extend.
                bool wide = (aKnown && a.Wide) || (bKnown && b.Wide);
                instr.Widen = (wide && aKnown && !a.Wide ? 1 : 0) | (wide && bKnown && !b.Wide ? 2 : 0);
                instr.ResultType = wide ? TypedValue.I64 : TypedValue.I32;
                return wide;
            }

            // Set for anything that ends this offset's edge without a
            // fall-through successor (Br/Leave/Throw/Ret/EndFinally).
            // Everything else falls through to instrs[idx+1] in addition to
            // whatever branch target(s) it also enqueues.
            bool noFallThrough = false;

            switch (instr.Op)
            {
                case M12Op.Nop:
                    break;

                case M12Op.LdcI4:
                    Push(instr.IsNullLiteral ? TypedValue.Null : (instr.IntOperand == 0 ? TypedValue.AnyZero : TypedValue.I32));
                    break;

                case M12Op.LdcI8:
                    Push(TypedValue.I64);
                    break;

                case M12Op.LdStr:
                    // a string object; Aux 1 (StringLiterals.cs, Sys.StrPtr("...")):
                    // the address of the literal's UTF-8 bytes - an nint, all
                    // 64 bits of the lea (64-bit plan step 3)
                    Push(instr.Aux == 1 ? TypedValue.NativeInt : TypedValue.Obj);
                    break;

                case M12Op.LdArg:
                    {
                        int i = (int)instr.IntOperand;
                        Push(FromGcOrStruct(argKinds[i], argWidths[i], argSizes[i], argStructTokens[i]));
                    }
                    break;

                case M12Op.StArg:
                    {
                        int i = (int)instr.IntOperand;
                        CheckStore(FromGcOrStruct(argKinds[i], argWidths[i], argSizes[i], argStructTokens[i]), Pop("a value"), $"argument #{i}");
                    }
                    break;

                case M12Op.Ldarga:
                    {
                        // A struct >8 bytes is already carried as its address
                        // (the slot holds the pointer to the callee's private
                        // copy), so ldarga of it is the same value as ldarg -
                        // typed Struct, which codegen reads to emit `mov`
                        // instead of `lea`. Any other argument: the address of
                        // its spill slot, a plain address like Ldloca's.
                        // On the stack the value IS an address (I32, like
                        // Ldloca's) - `ldarga s; call S::M` passes it as the
                        // struct method's `this` pointer; only the instruction
                        // keeps the Struct type, for codegen's mov-vs-lea.
                        int i = (int)instr.IntOperand;
                        Push(TypedValue.Pointer);
                        if (argStructTokens[i] != 0 && !StackSlot.Fits(argSizes[i]))
                            instr.ResultType = FromGcOrStruct(argKinds[i], argWidths[i], argSizes[i], argStructTokens[i]);
                    }
                    break;

                case M12Op.LdLoc:
                    {
                        int i = (int)instr.IntOperand;
                        Push(FromGcOrStruct(localKinds[i], localWidths[i], localSizes[i], localStructTokens[i]));
                    }
                    break;

                case M12Op.StLoc:
                    {
                        int i = (int)instr.IntOperand;
                        CheckStore(FromGcOrStruct(localKinds[i], localWidths[i], localSizes[i], localStructTokens[i]), Pop("a value"), $"local #{i}");
                    }
                    break;

                case M12Op.Ldloca:
                    Push(TypedValue.Pointer); // an address: 64 bits, never itself Object/Array
                    break;

                case M12Op.Add:
                case M12Op.AddOvf:
                case M12Op.AddOvfUn:
                case M12Op.SubOvf:
                case M12Op.SubOvfUn:
                case M12Op.MulOvf:
                case M12Op.MulOvfUn:
                case M12Op.Sub:
                case M12Op.Mul:
                case M12Op.Div:
                case M12Op.DivUn:
                case M12Op.Rem:
                case M12Op.RemUn:
                case M12Op.And:
                case M12Op.Or:
                case M12Op.Xor:
                    {
                        var b = Pop("the second operand");
                        var a = Pop("the first operand");
                        if (IsFl(a) || IsFl(b))
                        {
                            Require(a, instr.Op is M12Op.Add or M12Op.Sub or M12Op.Mul or M12Op.Div or M12Op.Rem,
                                "only add / sub / mul / div / rem apply to float values");
                            Push(FloatPair(a, b, "float arithmetic"));
                            break;
                        }
                        RequireValue(a, "arithmetic/bitwise ops need a plain value operand");
                        RequireValue(b, "arithmetic/bitwise ops need a plain value operand");
                        bool wide = ResolveOpWidth(a, b, "a width mismatch");
                        Push(wide ? TypedValue.I64 : TypedValue.I32);
                    }
                    break;

                case M12Op.Shl:
                case M12Op.Shr:
                case M12Op.ShrUn:
                    {
                        // Shift count (b) is always a plain 32-bit value in
                        // CIL regardless of the shifted value's own width -
                        // only `a` (the value being shifted) determines the
                        // result width.
                        var b = Pop("the shift count");
                        var a = Pop("the shifted value");
                        RequireValue(a, "arithmetic/bitwise ops need a plain value operand");
                        RequireValue(b, "arithmetic/bitwise ops need a plain value operand");
                        bool wide = a.Kind != TypeKind.AnyZero && a.Wide;
                        Push(wide ? TypedValue.I64 : TypedValue.I32);
                    }
                    break;

                case M12Op.Neg:
                case M12Op.Not:
                    {
                        var a = Pop("its operand");
                        if (IsFl(a))
                        {
                            Require(a, instr.Op == M12Op.Neg, "bitwise not of a float value");
                            Push(a.Kind == TypeKind.F64 ? TypedValue.F64 : TypedValue.F32);
                            break;
                        }
                        RequireValue(a, "arithmetic/bitwise ops need a plain value operand");
                        bool wide = a.Kind != TypeKind.AnyZero && a.Wide;
                        Push(wide ? TypedValue.I64 : TypedValue.I32);
                    }
                    break;

                case M12Op.Ceq:
                    {
                        var b = Pop("the second operand");
                        var a = Pop("the first operand");
                        if (IsFl(a) || IsFl(b))
                        {
                            Push(TypedValue.I32);
                            FloatPair(a, b, "a float comparison");
                            break;
                        }
                        // Equality is meaningful for ANY matching kind -
                        // Value==Value, Object==Object (reference identity),
                        // Array==Array, or either side against Null/AnyZero
                        // (Compatible already special-cases those). Ordering
                        // comparisons (Cgt/Clt/their .Un variants, below) do
                        // NOT share this - see that case's own comment for
                        // why they're handled separately now.
                        Require(b, Compatible(a, b) || (a.Kind != TypeKind.AnyZero && b.Kind != TypeKind.AnyZero && a.Kind == b.Kind)
                            || (a.Kind.IsScalar() && b.Kind.IsScalar()),
                            $"comparing a {Describe(a)} against an incompatible operand");
                        // Compare's own RESULT is always a plain 32-bit 0/1,
                        // but the COMPARISON ITSELF (cmp eax,ebx vs cmp
                        // rax,rbx) needs the operands' width, same reasoning
                        // as arithmetic ops above - only checked (not
                        // required equal) when both sides are Value-kind,
                        // since an object/array reference comparison is
                        // always pointer-width (32-bit) in this compiler.
                        //
                        // Push() must run FIRST here, not
                        // after ResolveOpWidth - Push stamps instr.ResultType
                        // with the pushed 0/1 result's type (always I32), but
                        // ResolveOpWidth stamps instr.ResultType with the
                        // OPERANDS' width, which is what X64CodeGenerator's
                        // Compare actually reads (cmp eax,ebx vs cmp rax,rbx)
                        // - the operand-width write must be the one that
                        // survives, so it has to come second.
                        Push(TypedValue.I32);
                        if (a.Kind.IsScalar() || b.Kind.IsScalar() || a.Kind == TypeKind.AnyZero || b.Kind == TypeKind.AnyZero)
                            ResolveOpWidth(a, b, "a width mismatch");
                        else
                            instr.ResultType = TypedValue.Pointer;   // two references: all 64 bits
                    }
                    break;

                case M12Op.Cgt:
                case M12Op.CgtUn:
                case M12Op.Clt:
                case M12Op.CltUn:
                    {
                        // Unlike Ceq, an ORDERING comparison is only
                        // meaningful on a plain value (int/long) - a
                        // reference type has no defined ordering in this
                        // compiler's semantics. Roslyn itself never emits
                        // cgt/clt/cgt.un/clt.un on an Object/Array operand
                        // (reference comparison only ever compiles to ceq,
                        // or a direct beq/bne branch) - the old shared case
                        // for all five comparison opcodes wrongly accepted
                        // "same kind" for these four too, which would have
                        // silently let `object > object`-shaped malformed IL
                        // through. Rejected explicitly now, same standard as
                        // this file's other operand-kind hardening
                        // (RequireArray/RequireObject/etc. above).
                        var b = Pop("the second operand");
                        var a = Pop("the first operand");
                        if (IsFl(a) || IsFl(b))
                        {
                            Push(TypedValue.I32);
                            FloatPair(a, b, "a float comparison");
                            break;
                        }
                        if (instr.Op == M12Op.CgtUn && IsRef(a) && IsRef(b))
                        {
                            Push(TypedValue.I32);   // `x != null` on a reference: cgt.un ref, null
                            break;
                        }
                        RequireValue(a, "an ordering comparison (>, <, >=, <=) needs a plain value operand, not a reference");
                        RequireValue(b, "an ordering comparison (>, <, >=, <=) needs a plain value operand, not a reference");
                        Push(TypedValue.I32);
                        ResolveOpWidth(a, b, "a width mismatch");
                    }
                    break;

                case M12Op.Dup:
                    {
                        if (stack.Count == 0)
                            throw new NotSupportedException($"{methodDesc}: IL_{instr.Offset:X4} (Dup) on an empty stack.");
                        Push(stack[^1]);
                    }
                    break;

                case M12Op.Pop:
                    Pop("a value");
                    break;

                case M12Op.Br:
                    Enqueue(instr.BranchTarget, stack);
                    noFallThrough = true;
                    break;

                case M12Op.BrTrue:
                case M12Op.BrFalse:
                    {
                        // Legitimately Object/Array too (a null check) - no
                        // kind restriction. : width matters even then in
                        // principle, but Object/Array/AnyZero are always
                        // non-wide by construction (see FromGc) - only a
                        // Value-kind operand can make this test/jump wide.
                        var v = Pop("the tested value");
                        Require(v, !IsFl(v), "brtrue / brfalse on a float value");
                        // a reference is tested in all its 64 bits too
                        bool wide = (v.Kind.IsScalar() && v.Wide) || IsRef(v);
                        instr.ResultType = wide ? TypedValue.I64 : TypedValue.I32;
                        Enqueue(instr.BranchTarget, stack);
                    }
                    break;

                case M12Op.Beq:
                case M12Op.Bne:
                    {
                        // Equality branches, same reasoning as Ceq -
                        // meaningful for any matching kind including
                        // Object==Object/Array==Array. Ordering branches
                        // (Bgt/Bge/Blt/Ble/*.Un, below) do NOT share this.
                        var b = Pop("the second operand");
                        var a = Pop("the first operand");
                        if (IsFl(a) || IsFl(b))
                        {
                            FloatPair(a, b, "a float comparison");
                            Enqueue(instr.BranchTarget, stack);
                            break;
                        }
                        Require(b, Compatible(a, b) || (a.Kind != TypeKind.AnyZero && b.Kind != TypeKind.AnyZero && a.Kind == b.Kind)
                            || (a.Kind.IsScalar() && b.Kind.IsScalar()),
                            $"comparing a {Describe(a)} against an incompatible operand");
                        if (a.Kind.IsScalar() || b.Kind.IsScalar() || a.Kind == TypeKind.AnyZero || b.Kind == TypeKind.AnyZero)
                            ResolveOpWidth(a, b, "a width mismatch");
                        else
                            instr.ResultType = TypedValue.Pointer;   // two references: all 64 bits
                        Enqueue(instr.BranchTarget, stack);
                    }
                    break;

                case M12Op.Bgt:
                case M12Op.Bge:
                case M12Op.Blt:
                case M12Op.Ble:
                case M12Op.BgeUn:
                case M12Op.BgtUn:
                case M12Op.BleUn:
                case M12Op.BltUn:
                    {
                        // Ordering branches, same reasoning as
                        // Cgt/CgtUn/Clt/CltUn (see that case's own comment) -
                        // a reference type has no defined ordering, and
                        // Roslyn never emits these against an Object/Array
                        // operand. RequireValue guarantees both operands are
                        // Value/AnyZero before ResolveOpWidth runs, so the
                        // old conditional guard around that call is
                        // unconditional here too, same as Cgt/Clt.
                        var b = Pop("the second operand");
                        var a = Pop("the first operand");
                        if (IsFl(a) || IsFl(b))
                        {
                            FloatPair(a, b, "a float comparison");
                            Enqueue(instr.BranchTarget, stack);
                            break;
                        }
                        RequireValue(a, "an ordering comparison (>, <, >=, <=) needs a plain value operand, not a reference");
                        RequireValue(b, "an ordering comparison (>, <, >=, <=) needs a plain value operand, not a reference");
                        ResolveOpWidth(a, b, "a width mismatch");
                        Enqueue(instr.BranchTarget, stack);
                    }
                    break;

                case M12Op.Switch:
                    {
                        // X64CodeGenerator's switch dispatch is a plain
                        // cmp/je chain against the LOW 32 BITS only (`pop
                        // rax; cmp eax, <case>`) - it has no 64-bit
                        // comparison path at all. ECMA-335's own `switch`
                        // instruction is inherently int32-only (Roslyn never
                        // emits it for a genuine long/ulong selector - a
                        // `switch` on those lowers to a beq/blt chain
                        // instead), so this can't fire on valid Roslyn
                        // output; it's defense-in-depth against a wide value
                        // reaching here some other way (a refined AnyZero at
                        // a join point, hand-crafted IL, or a future
                        // IL-rewriting bug) - same standard already applied
                        // to LdLen/LdElem*/Throw's operand-kind checks. A
                        // real fix that WIDENS switch dispatch to handle a
                        // genuine 64-bit selector, instead of rejecting one,
                        // is Typed-IR-roadmap work, not this pass's job.
                        var selector = Pop("the selector value");
                        Require(selector, selector.Kind.IsScalar() || selector.Kind == TypeKind.AnyZero,
                            "a switch selector must be a plain (non-reference) value");
                        if (selector.Kind.IsScalar() && selector.Wide)
                            throw new NotSupportedException(
                                $"{methodDesc}: IL_{instr.Offset:X4} (Switch) - the selector is a 64-bit value, " +
                                "but the switch instruction takes an int32 (ECMA-335 III.3.66): its upper 32 bits would be " +
                                "silently lost. Narrow it explicitly first (e.g. `(int)x`).");
                    }
                    foreach (int t in instr.SwitchTargets!)
                        Enqueue(t, stack);
                    break; // always also falls through - see M12Op.cs's own comment

                case M12Op.Leave:
                    if (stack.Count != 0)
                        throw new NotSupportedException(
                            $"{methodDesc}: IL_{instr.Offset:X4} (Leave) with {stack.Count} value(s) still on " +
                            "the stack - leave must only ever run with an empty stack.");
                    Enqueue(instr.BranchTarget, stack);
                    noFallThrough = true;
                    break;

                case M12Op.EndFinally:
                    if (stack.Count != 0)
                        throw new NotSupportedException(
                            $"{methodDesc}: IL_{instr.Offset:X4} (EndFinally) with {stack.Count} value(s) still " +
                            "on the stack - a finally/fault block must leave the stack empty before returning.");
                    noFallThrough = true;
                    break;

                case M12Op.Call:
                    {
                        var (paramKinds, paramWidths, paramSizes, paramStructTokens, retKind, retWide, retVoid) = resolveCall((int)instr.IntOperand);
                        // constrained. of a member bound to a CorlibX static method
                        // (Enum.ToString(string)): `this` is a managed pointer to T
                        PopArgs(methodDesc, instr, Pop, paramKinds, paramWidths, paramSizes, paramStructTokens, lenientThis: instr.ConstrainedToken != 0);
                        if (!retVoid)
                            Push(ReturnValueType(retKind, retWide, resolveReturnStruct((int)instr.IntOperand)));
                    }
                    break;

                case M12Op.Calli:
                    {
                        // the target address is pushed last (ldftn / a delegate* value)
                        RequireValue(Pop("the function pointer"), "calli needs a function pointer");
                        var (paramKinds, paramWidths, paramSizes, paramStructTokens, retKind, retWide, retVoid) = resolveCall((int)instr.IntOperand);
                        PopArgs(methodDesc, instr, Pop, paramKinds, paramWidths, paramSizes, paramStructTokens);
                        if (!retVoid)
                            Push(ReturnValueType(retKind, retWide, resolveReturnStruct((int)instr.IntOperand)));
                    }
                    break;

                case M12Op.CallVirt:
                    {
                        var (paramKinds, paramWidths, paramSizes, paramStructTokens, retKind, retWide, retVoid) = resolveCall((int)instr.IntOperand);
                        // paramKinds[0] is the synthetic `this` slot (GetParamRefKinds
                        // always prepends GcRefKind.Object for an instance method) -
                        // PopArgs pops every slot in paramKinds in reverse, so this
                        // is already exactly right without special-casing `this` here.
                        PopArgs(methodDesc, instr, Pop, paramKinds, paramWidths, paramSizes, paramStructTokens, lenientThis: instr.ConstrainedToken != 0);
                        if (!retVoid)
                            Push(ReturnValueType(retKind, retWide, resolveReturnStruct((int)instr.IntOperand)));
                    }
                    break;

                case M12Op.NewObj:
                    {
                        var (paramKinds, paramWidths, paramSizes, paramStructTokens, _) = resolveCtor((int)instr.IntOperand);
                        PopArgs(methodDesc, instr, Pop, paramKinds, paramWidths, paramSizes, paramStructTokens);
                        // a value type's newobj pushes the struct value itself
                        Push(resolveCtorValue?.Invoke((int)instr.IntOperand) ?? TypedValue.Obj);
                    }
                    break;

                case M12Op.NewArr:
                    RequireValue(Pop("the array length"), "an array length must be a plain value");
                    Push(TypedValue.Arr);
                    break;

                case M12Op.LdcR4:
                    Push(TypedValue.F32);
                    break;

                case M12Op.LdcR8:
                    Push(TypedValue.F64);
                    break;

                case M12Op.ConvR4:
                    ConvSource();
                    Push(TypedValue.F32);
                    break;

                case M12Op.ConvR8:
                    ConvSource();
                    Push(TypedValue.F64);
                    break;

                case M12Op.ConvRUn:
                    {
                        var v = ConvSource();
                        Require(v, !IsFl(v), "conv.r.un of a float value");
                        Push(TypedValue.F64);
                    }
                    break;

                case M12Op.Ckfinite:
                    {
                        var v = Pop("the checked value");
                        Require(v, IsFl(v), "ckfinite needs a float value");
                        instr.OperandType = v;
                        Push(v.Kind == TypeKind.F64 ? TypedValue.F64 : TypedValue.F32);
                    }
                    break;

                case M12Op.LdIndR4:
                case M12Op.LdIndR8:
                    RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    Push(instr.Op == M12Op.LdIndR4 ? TypedValue.F32 : TypedValue.F64);
                    break;

                case M12Op.StIndR4:
                case M12Op.StIndR8:
                    {
                        var v = Pop("the stored value");
                        Require(v, IsFl(v), "stind.r4 / stind.r8 store a float value");
                        RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    }
                    break;

                case M12Op.LdElemR4:
                case M12Op.LdElemR8:
                    RequireValue(Pop("the element index"), "an array index must be a plain value");
                    RequireArray(Pop("the array reference"), "array element access requires an array operand");
                    Push(instr.Op == M12Op.LdElemR4 ? TypedValue.F32 : TypedValue.F64);
                    break;

                case M12Op.StElemR4:
                case M12Op.StElemR8:
                    {
                        var v = Pop("the stored value");
                        Require(v, IsFl(v), "stelem.r4 / stelem.r8 store a float value");
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                    }
                    break;

                case M12Op.Break:
                    break;

                case M12Op.LdLen:
                    RequireArray(Pop("the array"), "LdLen requires an array operand");
                    Push(TypedValue.I32);
                    break;

                case M12Op.LdElemI4:
                case M12Op.LdElemU1:
                case M12Op.LdElemU2:
                    {
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                        Push(TypedValue.I32);
                    }
                    break;

                case M12Op.StElemI4:
                case M12Op.StElemI1:
                case M12Op.StElemI2:
                    {
                        RequireValue(Pop("the stored value"), "this compiler's array element ops only store plain int/byte values");
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                    }
                    break;

                case M12Op.LdElemI8:
                    {
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                        Push(TypedValue.I64);
                    }
                    break;

                case M12Op.StElemI8:
                    {
                        RequireValue(Pop("the stored value"), "this compiler's array element ops only store plain values");
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                    }
                    break;

                case M12Op.Ldelema:
                    {
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                        Push(TypedValue.Pointer); // an address - see Ldloca's identical reasoning
                    }
                    break;

                case M12Op.LdElemAny:
                case M12Op.StElemAny:
                    {
                        // whole struct element: >8 bytes is an address (load =
                        // the element's address, store = copy), <=8 bytes a value
                        var (elemToken, elemSize) = resolveElemStruct((int)instr.IntOperand);
                        if (elemToken == 0)
                            throw new NotSupportedException(
                                $"{methodDesc}: IL_{instr.Offset:X4} ({instr.Op}) on a non-struct element type - " +
                                "only struct elements are supported (primitives use ldelem.i4 / stelem.i4 etc.)");
                        var declared = FromGcOrStruct(GcRefKind.None, false, elemSize, elemToken);
                        if (instr.Op == M12Op.StElemAny)
                        {
                            instr.ResultType = declared;
                            CheckStore(declared, Pop("the stored value"), "an array element");
                        }
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                        if (instr.Op == M12Op.LdElemAny)
                            Push(declared);
                    }
                    break;

                case M12Op.Ldsflda:
                    resolveFieldKind((int)instr.IntOperand); // validates the token
                    Push(TypedValue.Pointer); // an address
                    break;

                case M12Op.LdFld:
                    {
                        // TypedValue.FromField
                        // (real byte-size+signedness), not the coarse FromGc
                        // - see TypedValue.cs's own doc comment on why this
                        // is the one opcode family with that data available.
                        // Aggregate struct-by-value support: FromFieldOrStruct
                        // instead of FromField - a struct field >8 bytes
                        // becomes TypeKind.Struct (an address).
                        var (fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken) = resolveFieldKind((int)instr.IntOperand);
                        RequireFieldReceiver(Pop("the object reference"), "field access requires an object reference or struct address, not an array");
                        Push(TypedValue.FromFieldOrStruct(fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken));
                    }
                    break;

                case M12Op.StFld:
                    {
                        var (fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken) = resolveFieldKind((int)instr.IntOperand);
                        var declared = TypedValue.FromFieldOrStruct(fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken);
                        // StFld pushes nothing, so this doesn't go through
                        // Push() - stamped directly instead, same as
                        // BrTrue/BrFalse/ResolveOpWidth above, so
                        // X64CodeGenerator can still read the field's real
                        // size off instr.ResultType instead of needing its
                        // own second resolver round-trip for it.
                        instr.ResultType = declared;
                        var value = Pop("the stored value");
                        RequireFieldReceiver(Pop("the object reference"), "field access requires an object reference or struct address, not an array");
                        CheckStore(declared, value, "a field");
                    }
                    break;

                case M12Op.Ldflda:
                    resolveFieldKind((int)instr.IntOperand); // validates the token even though the result is unused
                    RequireFieldReceiver(Pop("the object reference"), "field access requires an object reference or struct address, not an array");
                    Push(TypedValue.Pointer); // an address
                    break;

                case M12Op.LdSFld:
                    {
                        var (fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken) = resolveFieldKind((int)instr.IntOperand);
                        Push(TypedValue.FromFieldOrStruct(fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken));
                    }
                    break;

                case M12Op.StSFld:
                    {
                        var (fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken) = resolveFieldKind((int)instr.IntOperand);
                        var declared = TypedValue.FromFieldOrStruct(fieldKind, fieldNumericKind, fieldSize, fieldSigned, fieldStructToken);
                        instr.ResultType = declared; // see StFld's identical reasoning above
                        CheckStore(declared, Pop("the stored value"), "a static field");
                    }
                    break;

                case M12Op.Initobj:
                    Pop("the address");
                    break;

                case M12Op.ConvI4:
                case M12Op.ConvU1:
                case M12Op.ConvU2:
                case M12Op.ConvI1:
                case M12Op.ConvI2:
                    // The RESULT is always non-wide regardless of the
                    // input's width - this is exactly conv.i4/u4's real job
                    // (truncate to 32 bits), same reasoning ConvI8 documents
                    // for the opposite direction.
                    ConvSource();
                    // conv.i / conv.u (ConvI4 with Aux 2 / 3, ILReader): a
                    // native int, 64 bits - `(byte*)someLong`
                    // used to keep only the low 32 bits of the address
                    Push(instr.Op == M12Op.ConvI4 && instr.Aux == 2 ? TypedValue.NativeInt
                        : instr.Op == M12Op.ConvI4 && instr.Aux == 3 ? TypedValue.NativeUInt
                        : TypedValue.I32);
                    break;

                case M12Op.ConvI8:
                    // Real i64/u64 support: a genuine widening
                    // sign-extend - see M12Op.cs's own doc comment on why
                    // this is the one conv.* that can't stay a no-op.
                    ConvSource();
                    Push(TypedValue.I64);
                    break;

                case M12Op.ConvU8:
                    // Real i64/u64 support: zero-extends a 32-bit source
                    // (X64CodeGenerator's case), and the
                    // TRACKED result must be wide, unlike ConvI4 - see M12Op.cs's own doc comment for the real
                    // false positive (VGA.WriteCharInternal) this fixes.
                    ConvSource();
                    Push(TypedValue.I64);
                    break;

                case M12Op.LdIndI1:
                case M12Op.LdIndU1:
                case M12Op.LdIndI2:
                case M12Op.LdIndU2:
                case M12Op.LdIndI4:
                    RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    Push(TypedValue.I32);
                    break;

                case M12Op.LdIndI8:
                    // Real i64/u64 support: *(long*)p - a genuine
                    // 8-byte dereference.
                    RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    Push(TypedValue.I64);
                    break;

                case M12Op.StIndI1:
                case M12Op.StIndI2:
                case M12Op.StIndI4:
                case M12Op.StIndI8:
                    {
                        RequireValue(Pop("the stored value"), "storing a managed reference through a raw pointer is not valid");
                        RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    }
                    break;

                case M12Op.Rethrow:
                    // ECMA: legal only inside a catch handler (codegen enforces
                    // that - it needs the handler for the hidden slot); takes
                    // nothing from the stack.
                    noFallThrough = true;
                    break;

                case M12Op.Throw:
                    RequireObject(Pop("the exception object"), "throw requires an exception object operand");
                    noFallThrough = true;
                    break;

                case M12Op.Ret:
                    if (returnsVoid)
                    {
                        if (stack.Count != 0)
                            throw new NotSupportedException(
                                $"{methodDesc}: IL_{instr.Offset:X4} (Ret) with {stack.Count} value(s) on the " +
                                "stack in a void method.");
                    }
                    else
                    {
                        var v = Pop("the return value");
                        var declaredRet = ReturnValueType(returnKind, returnWide, currentReturnStruct);
                        Require(v, Compatible(declaredRet, v),
                            $"this method's declared return type is {Describe(declaredRet)}");
                        if (stack.Count != 0)
                            throw new NotSupportedException(
                                $"{methodDesc}: IL_{instr.Offset:X4} (Ret) with {stack.Count} extra value(s) " +
                                "still on the stack besides the return value.");
                    }
                    noFallThrough = true;
                    break;

                case M12Op.LdIndI:
                    RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    Push(TypedValue.NativeInt);
                    break;

                case M12Op.LdIndRef:
                    RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    Push(TypedValue.AnyRef);
                    break;

                case M12Op.StIndI:
                    RequireValue(Pop("the stored value"), "stind.i stores a plain value");
                    RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    break;

                case M12Op.StIndRef:
                    {
                        var v = Pop("the stored reference");
                        Require(v, IsRef(v), "stind.ref stores an object reference");
                        RequireValue(Pop("the address"), "pointer dereference needs a plain address, not a managed reference");
                    }
                    break;

                case M12Op.LdElemI1:
                case M12Op.LdElemI2:
                case M12Op.LdElemI:
                case M12Op.LdElemRef:
                    RequireValue(Pop("the element index"), "an array index must be a plain value");
                    RequireArray(Pop("the array reference"), "array element access requires an array operand");
                    Push(instr.Op == M12Op.LdElemRef ? TypedValue.AnyRef : instr.Op == M12Op.LdElemI ? TypedValue.NativeInt : TypedValue.I32);
                    break;

                case M12Op.StElemI:
                case M12Op.StElemRef:
                    {
                        var v = Pop("the stored value");
                        if (instr.Op == M12Op.StElemRef)
                        {
                            Require(v, IsRef(v), "stelem.ref stores an object reference");
                            // the stored value's type, merges included, for the
                            // store check (X64Features.EmitStoreCheck)
                            instr.OperandType = v;
                        }
                        else
                            RequireValue(v, "stelem.i stores a plain value");
                        RequireValue(Pop("the element index"), "an array index must be a plain value");
                        RequireArray(Pop("the array reference"), "array element access requires an array operand");
                    }
                    break;

                case M12Op.LdObj:
                    {
                        var t = Resolve(instr);
                        var a = Pop("the address");
                        Require(a, a.Kind != TypeKind.Array, "ldobj needs an address");
                        Push(t.Value);
                    }
                    break;

                case M12Op.StObj:
                    {
                        var t = Resolve(instr);
                        instr.ResultType = t.Value;
                        CheckStore(t.Value, Pop("the stored value"), "the target of stobj");
                        var a = Pop("the address");
                        Require(a, a.Kind != TypeKind.Array, "stobj needs an address");
                    }
                    break;

                case M12Op.CpObj:
                    Resolve(instr);
                    Pop("the source address");
                    Pop("the destination address");
                    break;

                case M12Op.CpBlk:
                case M12Op.InitBlk:
                    RequireValue(Pop("the byte count"), "cpblk/initblk take a byte count");
                    RequireValue(Pop("the source / fill value"), "cpblk/initblk take a plain source address or byte");
                    RequireValue(Pop("the destination address"), "cpblk/initblk take a plain destination address");
                    break;

                case M12Op.SizeOf:
                    Resolve(instr);
                    Push(TypedValue.I32);
                    break;

                case M12Op.Localloc:
                    RequireValue(Pop("the byte count"), "localloc takes a byte count");
                    if (stack.Count != 0)
                        throw new NotSupportedException(
                            $"{methodDesc}: IL_{instr.Offset:X4} (Localloc) with {stack.Count} other value(s) on the stack - " +
                            "ECMA requires the stack to hold only the size.");
                    Push(TypedValue.NativeInt);
                    break;

                case M12Op.ConvOvf:
                    {
                        var v = Pop("the converted value");
                        instr.OperandType = v;
                        if (!IsFl(v))
                            RequireValue(v, "a numeric conversion needs a plain value operand");
                        if (v.Kind.IsScalar() && v.Wide)
                            instr.Aux |= 0x200;   // 64-bit source
                        var target = (ConvOvfTarget)(instr.Aux & 0xFF);
                        Push(target is ConvOvfTarget.I8 or ConvOvfTarget.U8 ? TypedValue.I64
                            : target is ConvOvfTarget.I or ConvOvfTarget.U ? TypedValue.NativeInt
                            : TypedValue.I32);
                    }
                    break;

                case M12Op.Box:
                    {
                        var t = Resolve(instr);
                        var v = Pop("the boxed value");
                        Require(v, t.IsValueType ? !IsRef(v) : IsRef(v), "box of an incompatible value");
                        Push(TypedValue.Obj);
                    }
                    break;

                case M12Op.Unbox:
                case M12Op.UnboxAny:
                    {
                        var t = Resolve(instr);
                        RequireObject(Pop("the boxed object"), "unbox needs an object reference");
                        if (instr.Op == M12Op.Unbox)
                            Push(TypedValue.Pointer);   // the address of the boxed value
                        else
                            Push(t.Value);
                    }
                    break;

                case M12Op.IsInst:
                case M12Op.CastClass:
                    {
                        var t = Resolve(instr);
                        if (t.IsArray)
                        {
                            // T[]: checked against the array's type descriptor
                            // (arr-4); the source may be typed as an
                            // array already (a downcast object[] -> string[])
                            var av = Pop("the object");
                            Require(av, av.Kind is TypeKind.Object or TypeKind.Null or TypeKind.Array, "isinst/castclass need an object reference");
                            Push(TypedValue.Arr);
                            break;
                        }
                        var v = Pop("the object");
                        Require(v, v.Kind == TypeKind.Object || v.Kind == TypeKind.Null, "isinst/castclass need an object reference");
                        Push(t.IsValueType ? TypedValue.Obj : t.Value);
                    }
                    break;

                case M12Op.LdToken:
                case M12Op.Ldftn:
                    Push(TypedValue.NativeInt);
                    break;

                case M12Op.Ldvirtftn:
                    RequireObject(Pop("the object"), "ldvirtftn needs an object reference");
                    Push(TypedValue.NativeInt);
                    break;

                case M12Op.EndFilter:
                    RequireValue(Pop("the filter verdict"), "endfilter takes an int verdict");
                    if (stack.Count != 0)
                        throw new NotSupportedException(
                            $"{methodDesc}: IL_{instr.Offset:X4} (EndFilter) with {stack.Count} extra value(s) on the stack.");
                    noFallThrough = true;
                    break;

                default:
                    throw new NotSupportedException($"{methodDesc}: IL_{instr.Offset:X4} - Verifier has no stack rule for {instr.Op}");
            }

            // IL stack depth right AFTER this instruction - with entryDepths,
            // the "stack before / after" StackBalanceVerifier checks the
            // generated code against.
            exitDepthsW[instr.Offset] = stack.Count;

            if (!noFallThrough && idx + 1 < instrs.Count)
                Enqueue(instrs[idx + 1].Offset, stack);
        }

        // Real block-entry merging: expose the exact, already-
        // verified stack DEPTH known at every reachable offset - this is
        // what lets IRGraphBuilder seed a block's own local stack simulation
        // with the right number of entry placeholders up front, instead of
        // discovering underflow lazily only when the block's own
        // instructions happen to touch a given depth (which silently
        // undercounts a block that passes an inherited stack value through
        // untouched - a real bug this fixed, not a hypothetical one).
        foreach (var (offset, shape) in recorded)
            entryDepths[offset] = shape.Count;
    }

    private static void PopArgs(string methodDesc, ILInstruction instr, Func<string, TypedValue> pop, GcRefKind[] paramKinds, bool[] paramWidths, int[] paramSizes, int[] paramStructTokens, bool lenientThis = false)
    {
        // Pop in reverse (the last parameter is deepest... no: the LAST
        // pushed argument is on TOP, and arguments are pushed left-to-right,
        // so the last parameter is popped FIRST).
        for (int i = paramKinds.Length - 1; i >= 0; i--)
        {
            var declared = FromGcOrStruct(paramKinds[i], paramWidths[i], paramSizes[i], paramStructTokens[i]);
            var v = pop($"argument #{i}");
            if (lenientThis && i == 0)
                continue;   // constrained. callvirt: `this` is a managed pointer to T
            if (!Compatible(declared, v))
                throw new NotSupportedException(
                    $"{methodDesc}: IL_{instr.Offset:X4} ({instr.Op}) passes a {Describe(v)} for parameter #{i}, " +
                    $"which is declared {Describe(declared)}.");
        }
    }

    private static bool StacksMatch(List<TypedValue> a, List<TypedValue> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
            if (!Compatible(a[i], b[i]))
                return false;
        return true;
    }

    private static bool SlotsIdentical(List<TypedValue> a, List<TypedValue> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i])
                return false;
        return true;
    }

    /// <summary>Widens any AnyZero slot in `into` toward whichever concrete
    /// kind/width `from` has at that position - so once any edge into a join
    /// point reveals a real kind (e.g. a local that was `= null` on one path
    /// and `= new Foo()` on another), later comparisons against this same
    /// join point compare against that refined kind instead of staying stuck
    /// on "could be anything".</summary>
    private static void RefineInto(List<TypedValue> into, List<TypedValue> from)
    {
        for (int i = 0; i < into.Count; i++)
        {
            if (into[i].Kind == TypeKind.AnyZero && from[i].Kind != TypeKind.AnyZero)
                into[i] = from[i];
            else if (into[i].Kind == TypeKind.Null && from[i].Kind != TypeKind.Null)
                into[i] = from[i];
        }
    }

    private static NotSupportedException Mismatch(string methodDesc, int offset, List<TypedValue> expected, List<TypedValue> actual)
    {
        string Fmt(List<TypedValue> s) => "[" + string.Join(", ", s.ConvertAll(Describe)) + "]";
        return new NotSupportedException(
            $"{methodDesc}: IL_{offset:X4} is reached with an inconsistent stack shape - expected " +
            $"{Fmt(expected)} (from an earlier edge into this point) but got {Fmt(actual)} here. Malformed IL - " +
            "different control-flow paths into the same point must agree on what's on the stack.");
    }
}
