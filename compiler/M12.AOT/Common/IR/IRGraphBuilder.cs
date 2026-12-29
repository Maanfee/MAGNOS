using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// Builds the <see cref="IRNode"/> graph from
/// an already-Verifier-approved, already-BasicBlockBuilder-partitioned
/// method. See IRNode.cs's own class doc comment for the per-block build
/// strategy and how block-entry values get resolved afterward.
///
/// Reuses Verifier.cs's exact per-opcode arity (how many values each opcode
/// pops, whether it pushes) - not reinventing it - and reads
/// `instr.ResultType` (the TypedValue already computed and verified
/// correct by Verifier) directly for every new node's ResultType, instead of
/// recomputing anything.
/// </summary>
public static class IRGraphBuilder
{
    /// <summary>Everything BuildBlock computes for one block: the emission-
    /// order list (what X64CodeGenerator consumes), plus the two pieces of
    /// data needed to resolve that block's IRBlockEntryValue placeholders
    /// afterward - EntryValues (which depths actually underflowed) and
    /// ExitStack (the real node left at each depth when the block's own
    /// instructions ran out). Deliberately its own type, not new fields on
    /// BasicBlock itself - BasicBlock's own class doc comment states it
    /// carries no stack-shape/type information, and that separation (CFG
    /// geometry in the IL layer, stack/type shape in the IR layer) is worth
    /// keeping.</summary>
    private sealed class IRBlockGraph
    {
        public List<IRNode> Emitted { get; init; } = new();
        public Dictionary<int, IRBlockEntryValue> EntryValues { get; init; } = new();
        public List<IRNode> ExitStack { get; init; } = new();
    }

    public static Dictionary<BasicBlock, List<IRNode>> Build(
        List<BasicBlock> blocks,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind, bool ReturnWide, bool ReturnsVoid)> resolveCall,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind)> resolveCtor,
        bool methodReturnsVoid,
        Dictionary<int, int> entryDepths,
        out int phiCount)
    {
        // Every block's Start is a leader IL offset (see BasicBlockBuilder's
        // own doc comment) - needed to turn a raw branch-target IL offset on
        // an ILInstruction into an actual BasicBlock reference, which is the
        // whole point of building a node graph instead of reading label
        // strings the way X64CodeGenerator still does.
        var blockByStart = new Dictionary<int, BasicBlock>();
        foreach (var b in blocks)
            blockByStart[b.Start] = b;

        var graphs = new Dictionary<BasicBlock, IRBlockGraph>();
        foreach (var block in blocks)
        {
            // Verifier.cs's own worklist-based stack-shape simulation
            // (VerifyStack's `recorded`) already knows the exact, correct
            // stack DEPTH at every reachable offset, including this block's
            // Start - seeding the block's own local simulation with that
            // many placeholders up front (instead of discovering underflow
            // lazily, only when this block's own instructions happen to pop
            // that deep) is what makes ExitStack's length correct even for a
            // slot this block's body never itself touches (a real bug found
            // while verifying this pass - a block that passes an inherited
            // stack value straight through, untouched, used to be silently
            // reported as having an empty exit stack at that depth).
            int startDepth = entryDepths.TryGetValue(block.Start, out var d) ? d : 0;
            graphs[block] = BuildBlock(block, blockByStart, resolveCall, resolveCtor, methodReturnsVoid, startDepth);
        }

        phiCount = ResolveBlockEntries(blocks, graphs);

        var result = new Dictionary<BasicBlock, List<IRNode>>();
        foreach (var block in blocks)
            result[block] = graphs[block].Emitted;
        return result;
    }

    /// <summary>Runs once, after every block's own graph has already been
    /// built in isolation: resolves each block's IRBlockEntryValue
    /// placeholders to either the single real node every actual (non-back-
    /// edge) predecessor agrees on at that stack depth, or a real IRPhi when
    /// they disagree. Returns the number of real IRPhi nodes created (a
    /// diagnostic - see MethodCompiler's call site).
    ///
    /// Processes blocks in reverse-postorder (a plain DFS from the method's
    /// entry block, blocks[0], classifying each BasicBlock.Successors edge
    /// as forward or back via the standard white/gray/black coloring) so
    /// every forward-edge predecessor of a block is already resolved by the
    /// time that block itself is processed - no fixed-point worklist needed
    /// (unlike Verifier.cs's own join-point handling, which needs one for an
    /// unrelated reason - AnyZero type refinement, not node identity). A
    /// loop back-edge's source is excluded from "real predecessors" - this
    /// codebase's own established invariant (Verifier.cs's class doc
    /// comment) already guarantees every loop back-edge's stack is empty, so
    /// a back-edge predecessor never legitimately contributes a value; if
    /// one ever did, that's a real unsupported case (a loop-carried stack
    /// value) and surfaces as an explicit exception, not a silent wrong
    /// answer.
    /// </summary>
    private static int ResolveBlockEntries(List<BasicBlock> blocks, Dictionary<BasicBlock, IRBlockGraph> graphs)
    {
        if (blocks.Count == 0)
            return 0;

        var order = new List<BasicBlock>();
        var state = new Dictionary<BasicBlock, int>(); // 0/absent=unvisited, 1=on the current DFS stack, 2=done
        var backEdges = new HashSet<(BasicBlock From, BasicBlock To)>();

        void Visit(BasicBlock b)
        {
            state[b] = 1;
            foreach (var succ in b.Successors)
            {
                if (!state.TryGetValue(succ, out var s))
                    Visit(succ);
                else if (s == 1)
                    backEdges.Add((b, succ)); // target still on the DFS stack - a loop back-edge
            }
            state[b] = 2;
            order.Add(b); // postorder
        }
        Visit(blocks[0]);
        order.Reverse(); // reverse-postorder: every forward edge's source precedes its target

        // A block reachable only through exception edges (a catch/finally
        // handler - see BasicBlockBuilder's ExceptionSuccessors, kept
        // separate from Successors) never gets visited by the walk above at
        // all, since it starts from Successors only - append any leftover
        // blocks so every block still gets its entries resolved (or
        // correctly left unresolved, per the zero-real-predecessors case
        // below), just without a meaningful topological position.
        foreach (var b in blocks)
            if (!state.ContainsKey(b))
                order.Add(b);

        // Dereferences through an already-resolved IRBlockEntryValue so
        // identity comparison below is never fooled by two different
        // placeholder objects that both ended up resolving to the same real
        // value (possible once predecessors themselves had their own
        // placeholders resolved earlier in this same reverse-postorder walk).
        static IRNode Deref(IRNode n) => n is IRBlockEntryValue { Resolved: { } r } ? r : n;

        int phiCount = 0;
        foreach (var block in order)
        {
            var graph = graphs[block];
            if (graph.EntryValues.Count == 0)
                continue;

            var realPreds = block.Predecessors.Where(p => !backEdges.Contains((p, block))).ToList();

            foreach (var (slot, placeholder) in graph.EntryValues)
            {
                if (realPreds.Count == 0)
                    // No real predecessor at all - the method's own entry
                    // block (shouldn't have any EntryValues in valid IL), or
                    // a block reached only via exception edges (a catch
                    // handler's implicit exception-object slot doesn't come
                    // from any predecessor's stack). Leave unresolved rather
                    // than guess.
                    continue;

                IRNode? agreed = null;
                bool conflict = false;
                var incoming = new List<(BasicBlock, IRNode)>();
                foreach (var pred in realPreds)
                {
                    var predExit = graphs[pred].ExitStack;
                    int idxFromTop = predExit.Count - 1 - slot;
                    if (idxFromTop < 0)
                        throw new NotSupportedException(
                            $"IRGraphBuilder.ResolveBlockEntries: predecessor block's exit stack " +
                            $"(depth {predExit.Count}) is shallower than the required stack slot {slot} - " +
                            "either a malformed CFG, or a genuine loop-carried stack value (this " +
                            "resolution pass assumes every loop back-edge's stack is empty, per " +
                            "Verifier.cs's own established invariant - it does not support a value " +
                            "surviving across a loop iteration on the stack itself).");
                    var value = Deref(predExit[idxFromTop]);
                    incoming.Add((pred, value));
                    if (agreed == null)
                        agreed = value;
                    else if (!ReferenceEquals(agreed, value))
                        conflict = true;
                }

                if (conflict)
                {
                    placeholder.Resolved = new IRPhi
                    {
                        Block = block,
                        StackSlot = slot,
                        Incoming = incoming,
                        Offset = placeholder.Offset,
                    };
                    phiCount++;
                }
                else
                {
                    placeholder.Resolved = agreed;
                }
            }
        }
        return phiCount;
    }

    private static IRBlockGraph BuildBlock(
        BasicBlock block,
        Dictionary<int, BasicBlock> blockByStart,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind, bool ReturnWide, bool ReturnsVoid)> resolveCall,
        Func<int, (GcRefKind[] ParamKinds, bool[] ParamWidths, int[] ParamSizes, int[] ParamStructTokens, GcRefKind ReturnKind)> resolveCtor,
        bool methodReturnsVoid,
        int entryDepth)
    {
        // Emission order: every node constructed while walking this block,
        // in the exact order block.Instructions itself is in (one entry per
        // original IL instruction - including Dup/Pop/Nop/EndFinally, via
        // IRMarker, which produce no value-carrying node otherwise). This is
        // what X64CodeGenerator now iterates directly instead of the old
        // roots-only list - see IRNode.cs's IRMarker doc comment and
        // docs/EN/CompilerArchitecture.md's node-based IR section for why a
        // node's construction order alone is already a valid, safe emission
        // schedule (no need to walk Left/Right/Args to decide order).
        var emitted = new List<IRNode>();
        IRNode Emit(IRNode n) { emitted.Add(n); return n; }

        // See IRBlockEntryValue's own doc comment - one placeholder per
        // known entry depth, memoized so a later reference to the same slot
        // (e.g. a value read twice before anything in this block produced
        // it) reuses one node instead of minting a new one. Seeded up front
        // for the FULL known entry depth (from Verifier.cs's own already-
        // verified stack shape at this block's Start - see Build's own
        // comment on why), not discovered lazily only when this block's own
        // instructions happen to pop that deep - a block that passes an
        // inherited value straight through without ever touching it must
        // still carry that placeholder into its own ExitStack.
        var entryValues = new Dictionary<int, IRBlockEntryValue>();
        var stack = new List<IRNode>();
        for (int slot = entryDepth - 1; slot >= 0; slot--)
        {
            var seed = new IRBlockEntryValue { StackSlot = slot };
            entryValues[slot] = seed;
            stack.Add(seed);
        }
        int underflowDepth = entryDepth;

        IRNode Pop()
        {
            if (stack.Count > 0)
            {
                var v = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                return v;
            }
            if (!entryValues.TryGetValue(underflowDepth, out var placeholder))
            {
                placeholder = new IRBlockEntryValue { StackSlot = underflowDepth };
                entryValues[underflowDepth] = placeholder;
            }
            underflowDepth++;
            return placeholder;
        }
        // Aggregate struct-by-value support, real IR representation
        // A node whose ResultType is TypeKind.Struct gets
        // wrapped in an IRStructValue before it reaches the block's own
        // stack - see that type's own doc comment for why this is safe
        // (never separately emitted, never read by codegen, purely
        // structural). Guards against double-wrapping an already-wrapped
        // value (e.g. Dup re-pushing the same struct value twice).
        void Push(IRNode n)
        {
            if (n.ResultType.Kind == TypeKind.Struct && n is not IRStructValue)
                n = new IRStructValue
                {
                    Address = n,
                    Size = n.ResultType.ByteSize,
                    Alignment = 8,
                    TypeToken = n.ResultType.StructToken,
                    ResultType = n.ResultType,
                    Offset = n.Offset,
                    Source = n.Source,
                };
            stack.Add(n);
        }

        // Call/CallVirt/NewObj pop their arguments in REVERSE (last pushed
        // is popped first - same reasoning as Verifier.cs's own PopArgs) but
        // an IRCall's Args list should read left-to-right like the original
        // source - popped into a temp list, then reversed once.
        // A float load / store moves the value's bits: the integer op of that
        // size (ResultType keeps the float type).
        static M12Op FloatAsInt(M12Op op) => op switch
        {
            M12Op.LdIndR4 => M12Op.LdIndI4, M12Op.LdIndR8 => M12Op.LdIndI8,
            M12Op.StIndR4 => M12Op.StIndI4, M12Op.StIndR8 => M12Op.StIndI8,
            M12Op.LdElemR4 => M12Op.LdElemI4, M12Op.LdElemR8 => M12Op.LdElemI8,
            M12Op.StElemR4 => M12Op.StElemI4, M12Op.StElemR8 => M12Op.StElemI8,
            _ => op,
        };
        List<IRNode> PopArgsInOrder(int count)
        {
            var reversed = new List<IRNode>(count);
            for (int i = 0; i < count; i++)
                reversed.Add(Pop());
            reversed.Reverse();
            return reversed;
        }

        foreach (var instr in block.Instructions)
        {
            switch (instr.Op)
            {
                case M12Op.Nop:
                case M12Op.EndFinally:
                    Emit(new IRMarker { Op = instr.Op, Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.Dup:
                    {
                        Emit(new IRMarker { Op = instr.Op, Offset = instr.Offset, Source = instr });
                        var top = Pop();
                        Push(top);
                        Push(top);
                    }
                    break;

                case M12Op.Pop:
                    Emit(new IRMarker { Op = instr.Op, Offset = instr.Offset, Source = instr });
                    Pop();
                    break;

                case M12Op.LdcI4:
                    {
                        // Final IR shape: numeric ldc.i4.0 is always
                        // Const{Value=0, Type=I32} - never TypeKind.AnyZero.
                        // Verifier still uses AnyZero on the typed stack for
                        // the long x = 0 (ldc.i4.0; stloc wide) case during
                        // simulation, but the node-based IR does not carry
                        // that escape hatch. ldnull is a different path
                        // (IsNullLiteral) and stays ResultType=Null.
                        var rt = instr.ResultType;
                        if (!instr.IsNullLiteral && instr.IntOperand == 0)
                            rt = TypedValue.I32;
                        else if (instr.IsNullLiteral)
                            rt = TypedValue.Null;
                        Push(Emit(new IRConst { Op = instr.Op, IntValue = instr.IntOperand, ResultType = rt, Offset = instr.Offset, Source = instr }));
                    }
                    break;

                case M12Op.LdcI8:
                case M12Op.LdcR4:
                case M12Op.LdcR8:
                    Push(Emit(new IRConst { Op = instr.Op, IntValue = instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.LdStr:
                    // Codegen resolves the string LABEL from the raw token
                    // (IntValue), not from the decoded StringValue text - see
                    // X64CodeGenerator's LdStr case (_resolveStringOffset).
                    Push(Emit(new IRConst { Op = instr.Op, IntValue = instr.IntOperand, StringValue = instr.StringValue, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.LdArg:
                    Push(Emit(new IRLocalRef { Index = (int)instr.IntOperand, IsArg = true, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.LdLoc:
                    Push(Emit(new IRLocalRef { Index = (int)instr.IntOperand, IsArg = false, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.Ldloca:
                    // Always a local, never an arg - see M12Op.cs's own
                    // comment ("address of a local").
                    Push(Emit(new IRLocalAddr { Index = (int)instr.IntOperand, IsArg = false, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.StArg:
                    Emit(new IRLocalStore { Index = (int)instr.IntOperand, IsArg = true, Value = Pop(), ResultType = instr.ResultType, Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.Ldarga:
                    Push(Emit(new IRLocalAddr { Index = (int)instr.IntOperand, IsArg = true, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.StLoc:
                    Emit(new IRLocalStore { Index = (int)instr.IntOperand, IsArg = false, Value = Pop(), ResultType = instr.ResultType, Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.Add:
                case M12Op.Sub:
                case M12Op.Mul:
                case M12Op.AddOvf:
                case M12Op.AddOvfUn:
                case M12Op.SubOvf:
                case M12Op.SubOvfUn:
                case M12Op.MulOvf:
                case M12Op.MulOvfUn:
                case M12Op.Div:
                case M12Op.DivUn:
                case M12Op.Rem:
                case M12Op.RemUn:
                case M12Op.And:
                case M12Op.Or:
                case M12Op.Xor:
                case M12Op.Ceq:
                case M12Op.Cgt:
                case M12Op.CgtUn:
                case M12Op.Clt:
                case M12Op.CltUn:
                    {
                        var b = Pop();
                        var a = Pop();
                        Push(Emit(new IRBinary { Op = instr.Op, Left = a, Right = b, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    }
                    break;

                case M12Op.Shl:
                case M12Op.Shr:
                case M12Op.ShrUn:
                    {
                        // Shift count is popped second (see Verifier.cs's
                        // identical comment) - Right is always the count,
                        // Left the shifted value, regardless of pop order.
                        var count = Pop();
                        var value = Pop();
                        Push(Emit(new IRBinary { Op = instr.Op, Left = value, Right = count, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    }
                    break;

                case M12Op.Neg:
                case M12Op.Not:
                case M12Op.ConvI4:
                case M12Op.ConvU1:
                case M12Op.ConvU2:
                case M12Op.ConvI1:
                case M12Op.ConvI2:
                case M12Op.ConvI8:
                case M12Op.ConvU8:
                case M12Op.ConvR4:
                case M12Op.ConvR8:
                case M12Op.ConvRUn:
                case M12Op.Ckfinite:
                    Push(Emit(new IRUnary { Op = instr.Op, Operand = Pop(), ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.Br:
                    Emit(new IRBranch { Op = instr.Op, Target = blockByStart[instr.BranchTarget], Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.BrTrue:
                case M12Op.BrFalse:
                    Emit(new IRBranch { Op = instr.Op, Left = Pop(), Target = blockByStart[instr.BranchTarget], ResultType = instr.ResultType, Offset = instr.Offset, Source = instr });
                    break;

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
                    {
                        var b = Pop();
                        var a = Pop();
                        Emit(new IRBranch { Op = instr.Op, Left = a, Right = b, Target = blockByStart[instr.BranchTarget], ResultType = instr.ResultType, Offset = instr.Offset, Source = instr });
                    }
                    break;

                case M12Op.Switch:
                    {
                        var selector = Pop();
                        var targets = new List<BasicBlock>();
                        if (instr.SwitchTargets != null)
                            foreach (var t in instr.SwitchTargets)
                                targets.Add(blockByStart[t]);
                        Emit(new IRBranch { Op = instr.Op, Left = selector, Targets = targets, Offset = instr.Offset, Source = instr });
                        // Switch always ALSO falls through (see M12Op.cs's
                        // own comment) - the fallthrough edge itself needs no
                        // extra node here, same as every other opcode's
                        // implicit fallthrough to the next block.
                    }
                    break;

                case M12Op.Leave:
                    // Stack is empty by construction here (Verifier.cs
                    // already enforces this) - a plain unconditional branch.
                    Emit(new IRBranch { Op = instr.Op, Target = blockByStart[instr.BranchTarget], Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.Call:
                case M12Op.CallVirt:
                    {
                        var (paramKinds, _, _, _, _, _, returnsVoid) = resolveCall((int)instr.IntOperand);
                        var args = PopArgsInOrder(paramKinds.Length);
                        var call = new IRCall { Op = instr.Op, Token = (int)instr.IntOperand, Args = args, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr };
                        Emit(call);
                        if (!returnsVoid)
                            Push(call);
                    }
                    break;

                case M12Op.Calli:
                    {
                        // the function pointer was pushed last: it is the last Arg
                        var fn = Pop();
                        var (paramKinds, _, _, _, _, _, returnsVoid) = resolveCall((int)instr.IntOperand);
                        var args = PopArgsInOrder(paramKinds.Length);
                        args.Add(fn);
                        var call = new IRCall { Op = instr.Op, Token = (int)instr.IntOperand, Args = args, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr };
                        Emit(call);
                        if (!returnsVoid)
                            Push(call);
                    }
                    break;

                case M12Op.Break:
                    Emit(new IRMarker { Op = instr.Op, Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.NewObj:
                    {
                        var (paramKinds, _, _, _, _) = resolveCtor((int)instr.IntOperand);
                        var args = PopArgsInOrder(paramKinds.Length);
                        Push(Emit(new IRCall { Op = instr.Op, Token = (int)instr.IntOperand, Args = args, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    }
                    break;

                case M12Op.NewArr:
                    Push(Emit(new IRArrayAccess { Op = instr.Op, Index = Pop(), Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.LdLen:
                    Push(Emit(new IRArrayAccess { Op = instr.Op, ArrayRef = Pop(), ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.LdElemI4:
                case M12Op.LdElemU1:
                case M12Op.LdElemU2:
                case M12Op.LdElemI8:
                case M12Op.LdElemI1:
                case M12Op.LdElemI2:
                case M12Op.LdElemI:
                case M12Op.LdElemRef:
                case M12Op.LdElemR4:
                case M12Op.LdElemR8:
                    {
                        var index = Pop();
                        var arr = Pop();
                        Push(Emit(new IRArrayAccess { Op = FloatAsInt(instr.Op), ArrayRef = arr, Index = index, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    }
                    break;

                case M12Op.Ldelema:
                    {
                        var index = Pop();
                        var arr = Pop();
                        Push(Emit(new IRArrayAccess { Op = instr.Op, ArrayRef = arr, Index = index, Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    }
                    break;

                case M12Op.LdElemAny:
                    {
                        var index = Pop();
                        var arr = Pop();
                        Push(Emit(new IRArrayAccess { Op = instr.Op, ArrayRef = arr, Index = index, Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    }
                    break;

                case M12Op.StElemAny:
                    {
                        var value = Pop();
                        var index = Pop();
                        var arr = Pop();
                        Emit(new IRArrayAccess { Op = instr.Op, ArrayRef = arr, Index = index, StoredValue = value, Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr });
                    }
                    break;

                case M12Op.Ldsflda:
                    Push(Emit(new IRFieldAccess { Op = instr.Op, Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.StElemI4:
                case M12Op.StElemI1:
                case M12Op.StElemI2:
                case M12Op.StElemI8:
                case M12Op.StElemI:
                case M12Op.StElemRef:
                case M12Op.StElemR4:
                case M12Op.StElemR8:
                    {
                        var value = Pop();
                        var index = Pop();
                        var arr = Pop();
                        Emit(new IRArrayAccess { Op = FloatAsInt(instr.Op), ArrayRef = arr, Index = index, StoredValue = value, Offset = instr.Offset, Source = instr });
                    }
                    break;

                case M12Op.LdFld:
                    Push(Emit(new IRFieldAccess { Op = instr.Op, Receiver = Pop(), Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.Ldflda:
                    Push(Emit(new IRFieldAccess { Op = instr.Op, Receiver = Pop(), Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.StFld:
                    {
                        var value = Pop();
                        var receiver = Pop();
                        Emit(new IRFieldAccess { Op = instr.Op, Receiver = receiver, Token = (int)instr.IntOperand, StoredValue = value, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr });
                    }
                    break;

                case M12Op.LdSFld:
                    // No objref on the stack (see M12Op.cs's own comment) -
                    // Receiver stays null.
                    Push(Emit(new IRFieldAccess { Op = instr.Op, Token = (int)instr.IntOperand, ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.StSFld:
                    Emit(new IRFieldAccess { Op = instr.Op, Token = (int)instr.IntOperand, StoredValue = Pop(), ResultType = instr.ResultType, Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.Initobj:
                    // An effect (zeroes memory at the popped address), not a
                    // value producer - reuses IRUnary's one-operand shape.
                    Emit(new IRUnary { Op = instr.Op, Operand = Pop(), Token = (int)instr.IntOperand, Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.LdIndI1:
                case M12Op.LdIndU1:
                case M12Op.LdIndI2:
                case M12Op.LdIndU2:
                case M12Op.LdIndI4:
                case M12Op.LdIndI8:
                case M12Op.LdIndI:
                case M12Op.LdIndRef:
                case M12Op.LdIndR4:
                case M12Op.LdIndR8:
                    Push(Emit(new IRIndirect { Op = FloatAsInt(instr.Op), Address = Pop(), ResultType = instr.ResultType, Offset = instr.Offset, Source = instr }));
                    break;

                case M12Op.StIndI1:
                case M12Op.StIndI2:
                case M12Op.StIndI4:
                case M12Op.StIndI8:
                case M12Op.StIndI:
                case M12Op.StIndRef:
                case M12Op.StIndR4:
                case M12Op.StIndR8:
                    {
                        var value = Pop();
                        var address = Pop();
                        Emit(new IRIndirect { Op = FloatAsInt(instr.Op), Address = address, StoredValue = value, Offset = instr.Offset, Source = instr });
                    }
                    break;

                case M12Op.Throw:
                    Emit(new IRThrow { Value = Pop(), Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.Rethrow:
                    Emit(new IRThrow { Value = null!, Rethrow = true, Offset = instr.Offset, Source = instr });
                    break;

                case M12Op.LdObj:
                case M12Op.StObj:
                case M12Op.CpObj:
                case M12Op.CpBlk:
                case M12Op.InitBlk:
                case M12Op.SizeOf:
                case M12Op.Localloc:
                case M12Op.ConvOvf:
                case M12Op.Box:
                case M12Op.Unbox:
                case M12Op.UnboxAny:
                case M12Op.IsInst:
                case M12Op.CastClass:
                case M12Op.LdToken:
                case M12Op.Ldftn:
                case M12Op.Ldvirtftn:
                case M12Op.EndFilter:
                    {
                        var (pops, pushes) = GenericArity(instr.Op);
                        var node = new IROp
                        {
                            Op = instr.Op,
                            Token = (int)instr.IntOperand,
                            Aux = instr.Aux,
                            Operands = PopArgsInOrder(pops),
                            Pushes = pushes,
                            ResultType = instr.ResultType,
                            Offset = instr.Offset,
                            Source = instr,
                        };
                        Emit(node);
                        if (pushes)
                            Push(node);
                    }
                    break;

                case M12Op.Ret:
                    // ResultType default (I32) is meaningless here, matching
                    // IRNode's own doc comment - Ret has no result of its own.
                    // Whether to pop depends on the METHOD's own ReturnsVoid,
                    // not on this block's local stack.Count - a void check
                    // via stack.Count alone would be wrong the moment a
                    // non-void return's value flows in from outside this
                    // block (e.g. `return cond ? a : b;`, where the merged
                    // value arrives via IRBlockEntryValue underflow, not a
                    // same-block push).
                    Emit(new IRReturn { Value = methodReturnsVoid ? null : Pop(), Offset = instr.Offset, Source = instr });
                    break;

                default:
                    throw new NotSupportedException(
                        $"IRGraphBuilder has no node shape for {instr.Op} - see IRGraphBuilder.cs's own switch, " +
                        "which must cover all 80 M12Op members (mirrors Verifier.VerifyStack's own completeness guard).");
            }
        }

        return new IRBlockGraph { Emitted = emitted, EntryValues = entryValues, ExitStack = stack };
    }

    /// <summary>Stack effect of the IROp-shaped opcodes: (values popped, pushes a result).</summary>
    private static (int Pops, bool Pushes) GenericArity(M12Op op) => op switch
    {
        M12Op.SizeOf or M12Op.LdToken or M12Op.Ldftn => (0, true),
        M12Op.LdObj or M12Op.Localloc or M12Op.ConvOvf or M12Op.Box or M12Op.Unbox or M12Op.UnboxAny
            or M12Op.IsInst or M12Op.CastClass or M12Op.Ldvirtftn => (1, true),
        M12Op.EndFilter => (1, false),
        M12Op.StObj or M12Op.CpObj => (2, false),
        M12Op.CpBlk or M12Op.InitBlk => (3, false),
        _ => throw new NotSupportedException($"GenericArity: {op}"),
    };
}
