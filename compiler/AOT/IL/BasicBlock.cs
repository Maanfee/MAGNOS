namespace M12.AOT.IL;

/// <summary>
/// A maximal straight-line run of IL instructions with no internal branch
/// targets or terminators - built as a separate, read-only pass AFTER
/// Verifier.Verify() has already succeeded (see BasicBlockBuilder.Build).
/// Pure control-flow geometry: carries no stack-shape/type information -
/// that remains VerifyStack's job, entirely unchanged by this pass.
///
/// Reference-identity type (not a record/struct) - two structurally
/// identical blocks (e.g. two single-Nop blocks) must never collide as
/// dictionary/hashset keys.
/// </summary>
public sealed class BasicBlock
{
    public List<ILInstruction> Instructions { get; } = new();
    public List<BasicBlock> Successors { get; } = new();
    public List<BasicBlock> Predecessors { get; } = new();

    // Exception edges - kept separate from Successors/Predecessors
    // deliberately. An exception edge doesn't originate from "falling off
    // the end" of this block the way every Successors edge does - it can
    // conceptually fire from ANY instruction in the block (a fault at any
    // point inside a protected region can transfer to the handler) - so
    // conflating the two would corrupt any future normal-control-flow-only
    // analysis (reachability, dominance) that assumes Successors means only
    // that. ProtectedBy lists every enclosing try region, innermost first
    // (see BasicBlockBuilder.Build's wiring pass) - empty for a block not
    // inside any try region at all.
    public List<BasicBlock> ExceptionSuccessors { get; } = new();
    public List<BasicBlock> ExceptionPredecessors { get; } = new();
    public List<ExceptionHandler> ProtectedBy { get; } = new();

    public int Start => Instructions[0].Offset;
    public int End => Instructions[Instructions.Count - 1].NextOffset;
}

/// <summary>
/// Builds a CFG of BasicBlocks from an already-Verifier-approved
/// instruction list. Standard leader-identification + partition + wire
/// algorithm - see class doc on Build for the exact leader rules.
/// </summary>
public static class BasicBlockBuilder
{
    /// <summary>
    /// A leader is: (a) the method's first instruction; (b) any branch
    /// target (BranchTarget, every SwitchTargets entry); (c) the
    /// instruction immediately following any branch/terminator opcode
    /// (Br, BrTrue, BrFalse, Beq, Bne, Bgt, Bge, Blt, Ble, Leave, Switch,
    /// Ret, Throw, EndFinally); (d) any exception handler's HandlerStart,
    /// unconditionally - independent of (a)-(c), since a HandlerStart not
    /// otherwise a leader could be silently absorbed into a preceding
    /// block; (e) any exception handler's TryStart, unconditionally, for
    /// the identical reason - otherwise a try region's own start could be
    /// silently absorbed into whatever block precedes it, making "is this
    /// whole block inside the region" ambiguous (TryEnd needs no such rule:
    /// a well-formed try body's last instruction is always one of the
    /// terminators already covered by rule (c), whose NextOffset is already
    /// a leader). instrs must be non-empty and already Verifier-approved
    /// (guarantees every offset referenced by (b)/(d)/(e) is a real
    /// instruction offset - CheckTarget/CheckIndex already enforced this).
    /// </summary>
    public static List<BasicBlock> Build(List<ILInstruction> instrs, List<ExceptionHandler> ehRegions)
    {
        ValidateRegionNesting(ehRegions);

        var offsetToIndex = new Dictionary<int, int>();
        for (int i = 0; i < instrs.Count; i++)
            offsetToIndex[instrs[i].Offset] = i;

        // NextOffset off the final instruction in the method points past the
        // last real instruction (Verify() already guarantees the method ends
        // in a terminator) - only add a NextOffset as a leader when it's an
        // actual instruction offset, never the method's end-of-code marker.
        var leaders = new HashSet<int> { instrs[0].Offset };
        foreach (var ins in instrs)
        {
            if (IsConditionalBranch(ins.Op) || ins.Op == M12Op.Br || ins.Op == M12Op.Leave)
                leaders.Add(ins.BranchTarget);
            if (ins.Op == M12Op.Switch && ins.SwitchTargets != null)
                foreach (var t in ins.SwitchTargets)
                    leaders.Add(t);
            if (IsBranchOrTerminator(ins.Op) && offsetToIndex.ContainsKey(ins.NextOffset))
                leaders.Add(ins.NextOffset);
        }
        foreach (var eh in ehRegions)
        {
            leaders.Add(eh.HandlerStart);
            leaders.Add(eh.TryStart);
            if (eh.FilterStart >= 0)
                leaders.Add(eh.FilterStart);
        }

        var sorted = leaders.OrderBy(x => x).ToList();

        var blocks = new List<BasicBlock>();
        var blockByStart = new Dictionary<int, BasicBlock>();
        for (int i = 0; i < sorted.Count; i++)
        {
            int startIdx = offsetToIndex[sorted[i]];
            int endIdx = (i + 1 < sorted.Count) ? offsetToIndex[sorted[i + 1]] : instrs.Count;
            var block = new BasicBlock();
            for (int j = startIdx; j < endIdx; j++)
                block.Instructions.Add(instrs[j]);
            blocks.Add(block);
            blockByStart[sorted[i]] = block;
        }

        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var last = block.Instructions[block.Instructions.Count - 1];
            var next = (i + 1 < blocks.Count) ? blocks[i + 1] : null;

            if (last.Op == M12Op.Ret || last.Op == M12Op.Throw || last.Op == M12Op.Rethrow || last.Op == M12Op.EndFinally || last.Op == M12Op.EndFilter)
            {
                // zero successors
            }
            else if (last.Op == M12Op.Leave || last.Op == M12Op.Br)
            {
                AddSucc(block, blockByStart[last.BranchTarget]);
            }
            else if (last.Op == M12Op.Switch)
            {
                if (last.SwitchTargets != null)
                    foreach (var t in last.SwitchTargets)
                        AddSucc(block, blockByStart[t]);
                if (next != null)
                    AddSucc(block, next); // Switch always also falls through
            }
            else if (IsConditionalBranch(last.Op))
            {
                AddSucc(block, blockByStart[last.BranchTarget]);
                if (next != null)
                    AddSucc(block, next);
            }
            else if (next != null)
            {
                AddSucc(block, next); // ordinary fallthrough
            }
        }

        // Exception edges - independent of normal successor wiring
        // above (which only looks at a block's LAST instruction). An
        // exception can conceptually occur at ANY instruction inside a
        // protected region, so this is a separate, per-block check against
        // every enclosing try region, not tied to how the block's own last
        // instruction happens to end. A block can be enclosed by more than
        // one region at once (nested try, or a combined try/catch/finally's
        // two sibling regions sharing one TryStart/TryEnd) - ProtectedBy
        // records all of them, innermost (smallest range) first. Nested
        // try-inside-catch (a region whose TryStart falls inside an outer
        // handler's body) needs no special-casing: it's still just "does
        // this block's start fall within this region's numeric range,"
        // regardless of whether that range happens to sit inside a handler
        // body or the method's normal flow.
        foreach (var block in blocks)
        {
            var enclosing = ehRegions
                .Where(eh => eh.TryStart <= block.Start && block.Start < eh.TryEnd)
                .OrderBy(eh => eh.TryEnd - eh.TryStart);
            foreach (var eh in enclosing)
            {
                block.ProtectedBy.Add(eh);
                AddExceptionSucc(block, blockByStart[eh.HandlerStart]);
                if (eh.FilterStart >= 0)
                    AddExceptionSucc(block, blockByStart[eh.FilterStart]);
            }
        }

        return blocks;
    }

    /// <summary>
    /// Standard "well-formed exception table" invariant (also required by
    /// the JVM spec, implicit in ECMA-335): any two regions must be either
    /// fully disjoint or properly nested (one entirely inside the other) -
    /// never partially overlapping. Equal ranges (a combined try/catch/
    /// finally's sibling Catch/Finally entries share one TryStart/TryEnd)
    /// correctly satisfy "nested" both ways, so they are not flagged.
    /// </summary>
    private static void ValidateRegionNesting(List<ExceptionHandler> ehRegions)
    {
        for (int i = 0; i < ehRegions.Count; i++)
            for (int j = i + 1; j < ehRegions.Count; j++)
            {
                var a = ehRegions[i];
                var b = ehRegions[j];
                bool disjoint = a.TryEnd <= b.TryStart || b.TryEnd <= a.TryStart;
                bool nested = (a.TryStart <= b.TryStart && b.TryEnd <= a.TryEnd)
                           || (b.TryStart <= a.TryStart && a.TryEnd <= b.TryEnd);
                if (!disjoint && !nested)
                    throw new NotSupportedException(
                        $"Exception regions [IL_{a.TryStart:X4}, IL_{a.TryEnd:X4}) and " +
                        $"[IL_{b.TryStart:X4}, IL_{b.TryEnd:X4}) partially overlap - malformed IL. " +
                        "Exception regions must be either fully disjoint or properly nested.");
            }
    }

    private static void AddSucc(BasicBlock from, BasicBlock to)
    {
        from.Successors.Add(to);
        to.Predecessors.Add(from);
    }

    private static void AddExceptionSucc(BasicBlock from, BasicBlock to)
    {
        from.ExceptionSuccessors.Add(to);
        to.ExceptionPredecessors.Add(from);
    }

    private static bool IsConditionalBranch(M12Op op) =>
        op is M12Op.BrTrue or M12Op.BrFalse or M12Op.Beq or M12Op.Bne
           or M12Op.Bgt or M12Op.Bge or M12Op.Blt or M12Op.Ble
           or M12Op.BgeUn or M12Op.BgtUn or M12Op.BleUn or M12Op.BltUn;

    private static bool IsBranchOrTerminator(M12Op op) =>
        op is M12Op.Br or M12Op.Leave or M12Op.Switch or M12Op.Ret or M12Op.Throw or M12Op.Rethrow or M12Op.EndFinally or M12Op.EndFilter
           || IsConditionalBranch(op);
}
