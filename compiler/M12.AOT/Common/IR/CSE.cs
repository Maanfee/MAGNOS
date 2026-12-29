using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// Single-basic-block common subexpression elimination over IRBinary/IRUnary
/// nodes (arithmetic/comparison/conversion only - never IRFieldAccess/
/// IRArrayAccess/IRCall/IRIndirect, since this compiler has no alias
/// analysis to prove a memory read is stable across two occurrences; never
/// Div/DivUn/Rem/RemUn out of caution around divide-trap semantics; never
/// Initobj, which reuses IRUnary's one-operand shape but is an EFFECT, not
/// a value producer - never Push()ed, see IRGraphBuilder.cs's Initobj case -
/// excluded by construction via an explicit allow-list, not a blanket
/// "is IRUnary" check).
///
/// Must only be called from SsaOptPipeline.TryRun, strictly after
/// SSA.Rename (this pass's Local-operand key is built directly from
/// IRLocalRef/IRLocalStore.SsaVersion, meaningless before Rename runs) and
/// the two ConstProp passes (more operands are recognizably equal after
/// folding), and before DceLocals.Run/the phi-strip step.
///
/// Mechanism: this compiler's per-block emission list is a literal replay
/// of the original CIL stack machine (see IRGraphBuilder.BuildBlock) - a
/// node's position IS its runtime push/pop point, and an IRBinary/IRUnary
/// node's OWN operand-producing nodes (Left/Right/Operand) are separate,
/// EARLIER entries in that same flat list that keep executing and keep
/// pushing their values regardless of what happens at the operator's own
/// position - they are never removed. This means eliminating the SECOND
/// occurrence is NOT a bare 1-for-1 swap (an IRLocalRef alone would only
/// PUSH, silently leaving the operand(s) it should have consumed sitting
/// unpopped on the stack - 1 extra value per eliminated IRUnary, 2 per
/// eliminated IRBinary). A real, previously-shipped bug: the replacement
/// must first POP exactly as many values as the original operator would
/// have consumed (1 for IRUnary, 2 for IRBinary) to discard what its
/// still-executing operand nodes just pushed, THEN push the cached temp -
/// net stack effect "pop N, push 1", matching the eliminated operator
/// exactly. Harmless in straight-line code (a method's own `mov rsp, rbp`
/// epilogue wipes out any leftover imbalance), but fatal inside a loop -
/// each iteration through a block containing an elimination accumulates
/// more unpopped garbage, eventually overflowing the stack. Capturing the
/// FIRST occurrence's value additionally requires inserting BOTH an
/// IRMarker{Op=Dup} and an IRLocalStore right after it - Dup+Store nets to
/// leaving exactly one copy of the value on the stack, identical to what
/// was there before CSE touched anything, so whatever originally consumed
/// the first occurrence (immediately next, later in this block, or carried
/// to a successor block) is unaffected. A bare IRLocalStore with no Dup
/// would silently steal that value out from under its real consumer - do
/// not "simplify" this by removing the Dup.
///
/// Operand-key staleness: IRBinary.Left/IRBinary.Right/IRUnary.Operand are
/// set once at IRGraphBuilder time and never updated in place by ConstProp/
/// CopyProp (both replace flat-list SLOTS, not node objects - see
/// CopyProp.cs's own header comment) - so by the time this pass runs, those
/// fields can be stale relative to the flat list's current rendering at
/// that position. This is safe by construction, not by luck: the Local key
/// is (Index, SsaVersion), permanently meaningful regardless of staleness
/// thanks to SSA's single-assignment invariant; the Const key is a literal-
/// value comparison; the Arg key (see below) is never subject to rewriting
/// by ConstProp/CopyProp at all (both explicitly skip IsArg nodes); the
/// Opaque fallback requires true reference identity, the strictest
/// possible criterion. Staleness can only cause a MISSED match here, never
/// a false one - do not "fix" the Opaque case to do anything structural or
/// recursive without re-deriving this argument first.
/// </summary>
public static class CSE
{
    private enum KeyTag { Const, Local, Arg, Opaque }

    private readonly record struct OperandKey(KeyTag Tag, long Imm, int Index, int Version, TypeKind Kind, IRNode? Ref);

    private readonly record struct NodeKey(M12Op Op, OperandKey A, OperandKey B);

    /// <summary>Returns (eliminated count, newly allocated temps in
    /// allocation order - the caller assigns each temp the real local index
    /// localCountAtEntry + its position in this list). Every temp's type is
    /// the eliminated expression's own ResultType - for this pass's current
    /// scope (IRBinary/IRUnary only) always a non-struct scalar with
    /// GcRefKind.None (arithmetic never produces Object/Array/Struct), but
    /// returned as a real TypedValue rather than hardcoded so a future
    /// widening of candidacy doesn't have to change this shape.</summary>
    public static (int Eliminated, List<TypedValue> NewTemps) Run(
        Dictionary<BasicBlock, List<IRNode>> emission,
        IReadOnlyList<BasicBlock> blocks,
        int localCount)
    {
        int eliminated = 0;
        var newTemps = new List<TypedValue>();

        foreach (var block in blocks)
        {
            if (!emission.TryGetValue(block, out var nodes) || nodes.Count == 0)
                continue;

            var argEpoch = new Dictionary<int, int>();
            var firstSeen = new Dictionary<NodeKey, int>();
            var tempForKey = new Dictionary<NodeKey, int>();
            Dictionary<int, (IRNode Dup, IRNode Store)>? insertAfter = null;
            Dictionary<int, List<IRNode>>? replaceAt = null;

            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];

                if (n is IRLocalStore { IsArg: true } argSt)
                {
                    argEpoch[argSt.Index] = argEpoch.GetValueOrDefault(argSt.Index) + 1;
                    continue;
                }

                if (!IsCandidate(n, out var op, out var resultType))
                    continue;

                NodeKey key = n switch
                {
                    IRBinary b => new NodeKey(op, OperandKeyOf(b.Left, argEpoch, localCount), OperandKeyOf(b.Right, argEpoch, localCount)),
                    IRUnary u => new NodeKey(op, OperandKeyOf(u.Operand, argEpoch, localCount), default),
                    _ => default
                };

                if (!firstSeen.TryGetValue(key, out int firstPos))
                {
                    firstSeen[key] = i;
                    continue;
                }

                if (!tempForKey.TryGetValue(key, out int tempIndex))
                {
                    tempIndex = localCount + newTemps.Count;
                    newTemps.Add(resultType);
                    tempForKey[key] = tempIndex;

                    var firstNode = nodes[firstPos];
                    (insertAfter ??= new())[firstPos] = (
                        new IRMarker { Op = M12Op.Dup, ResultType = firstNode.ResultType, Offset = firstNode.Offset, Source = firstNode.Source },
                        new IRLocalStore { Index = tempIndex, IsArg = false, Value = firstNode, ResultType = firstNode.ResultType, SsaVersion = 0, Offset = firstNode.Offset, Source = firstNode.Source });
                }

                // The operand(s) that fed n (n.Left/n.Right/n.Operand) are
                // separate, earlier flat-list entries that still execute
                // and still push their values - they are never removed.
                // Discard exactly as many as the eliminated operator would
                // have consumed (1 for IRUnary, 2 for IRBinary) before
                // pushing the cached temp, or this silently leaves that
                // many extra values on the stack per elimination - see this
                // file's own header comment for why that is fatal inside a
                // loop, not just untidy.
                int operandCount = n is IRBinary ? 2 : 1;
                var replacement = new List<IRNode>(operandCount + 1);
                for (int k = 0; k < operandCount; k++)
                    replacement.Add(new IRMarker { Op = M12Op.Pop, ResultType = TypedValue.I32, Offset = n.Offset, Source = n.Source });
                replacement.Add(new IRLocalRef { Index = tempIndex, IsArg = false, SsaVersion = 0, ResultType = resultType, Offset = n.Offset, Source = n.Source });
                (replaceAt ??= new())[i] = replacement;
                eliminated++;
            }

            if (replaceAt == null)
                continue; // nothing to do in this block
            var replaceAtNonNull = replaceAt;

            var next = new List<IRNode>(nodes.Count + (insertAfter?.Count ?? 0) * 2 + replaceAtNonNull.Count * 2);
            for (int i = 0; i < nodes.Count; i++)
            {
                if (replaceAtNonNull.TryGetValue(i, out var repl))
                    next.AddRange(repl);
                else
                    next.Add(nodes[i]);
                if (insertAfter != null && insertAfter.TryGetValue(i, out var pair))
                {
                    next.Add(pair.Dup);
                    next.Add(pair.Store);
                }
            }
            emission[block] = next;
        }

        return (eliminated, newTemps);
    }

    private static bool IsCandidate(IRNode n, out M12Op op, out TypedValue resultType)
    {
        switch (n)
        {
            case IRBinary b when b.Op is M12Op.Add or M12Op.Sub or M12Op.Mul or
                M12Op.And or M12Op.Or or M12Op.Xor or M12Op.Shl or M12Op.Shr or M12Op.ShrUn or
                M12Op.Ceq or M12Op.Cgt or M12Op.CgtUn or M12Op.Clt or M12Op.CltUn:
                op = b.Op; resultType = b.ResultType; return true;
            case IRUnary u when u.Op is M12Op.Neg or M12Op.Not or
                M12Op.ConvI4 or M12Op.ConvI8 or M12Op.ConvU8 or M12Op.ConvU1 or M12Op.ConvU2 or M12Op.ConvI1 or M12Op.ConvI2:
                op = u.Op; resultType = u.ResultType; return true;
            default:
                op = default; resultType = default; return false;
        }
    }

    private static OperandKey OperandKeyOf(IRNode? n, Dictionary<int, int> argEpoch, int localCount)
    {
        switch (n)
        {
            case IRConst c when c.Op != M12Op.LdStr && c.ResultType.Kind != TypeKind.Null:
                return new OperandKey(KeyTag.Const, c.IntValue, 0, 0, c.ResultType.Kind, null);
            case IRLocalRef { IsArg: false } lr when lr.Index >= 0 && lr.Index < localCount:
                return new OperandKey(KeyTag.Local, 0, lr.Index, lr.SsaVersion, TypeKind.I32, null);
            case IRLocalRef { IsArg: true } lr:
                return new OperandKey(KeyTag.Arg, 0, lr.Index, argEpoch.GetValueOrDefault(lr.Index), TypeKind.I32, null);
            default:
                return new OperandKey(KeyTag.Opaque, 0, 0, 0, TypeKind.I32, n);
        }
    }
}
