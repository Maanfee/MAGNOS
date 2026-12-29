using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// Replaces x*N with x&lt;&lt;log2(N), x/N (unsigned) with x&gt;&gt;&gt;log2(N), and
/// x%N (unsigned) with x&amp;(N-1), whenever N is a compile-time constant power
/// of two written literally at the operator's own call site.
///
/// SAFE BY CONSTRUCTION, learned the hard way from a real bug in this
/// pipeline's other new pass (Cse.cs - see that file's own header comment):
/// every substitution here is a same-arity, 1-for-1 node swap AT EXISTING
/// flat-list positions - no position is ever added or removed. Verified
/// directly against X64CodeGenerator.EmitBinary that Mul/Shl/DivUn/ShrUn/
/// RemUn/And are ALL "pop 2, push 1" (RemUn pushes rdx instead of rax, but
/// the COUNT is identical) - so there is no possible stack-arity mismatch,
/// unlike Cse's original bug (replacing a 2-or-1-operand-consuming node
/// with a 0-operand-consuming IRLocalRef, silently orphaning the operand
/// pushes). Nothing here needs a Pop-insertion trick because nothing here
/// changes how many values flow through a given flat-list position.
///
/// Scope, deliberately narrow and safety-motivated, not just less work:
///   - Only the constant-on-the-RIGHT shape (x*8, never 8*x). x*8's
///     constant is always the flat-list entry IMMEDIATELY preceding the
///     operator (IRGraphBuilder pushes the right operand last, right
///     before the binary op itself, regardless of how complex the left
///     operand's own subexpression was). 8*x's constant is pushed BEFORE
///     the entire left-operand subexpression, which can span arbitrarily
///     many flat-list positions - finding it needs a general by-reference
///     position lookup across the block, which reopens a real risk this
///     adjacency check avoids for free: a Dup'd/shared constant used by
///     multiple consumers (only one of which wants the transformed value)
///     is naturally excluded by strict adjacency, since a Dup'd value's
///     SECOND use is never immediately preceded by the original producing
///     node - the IRMarker{Op=Dup} (or something else) sits there instead.
///   - Only literal constants written directly at the call site (x*8), not
///     constants reached through a local ConstProp already folded (int
///     c=8; x*c). ConstProp.Run always mints a BRAND-NEW IRConst object
///     rather than updating the original IRLocalRef reference in place
///     (see ConstProp.cs's own rewrite loop) - so Right's stale reference
///     never becomes reference-equal to the folded constant's flat-list
///     slot. This fails closed (a missed optimization, never a wrong one,
///     the same "staleness can only cause a MISSED match" property Cse.cs
///     documents) - reaching through a folded local would need a
///     value-based redesign, not attempted here.
///   - Only Mul (any signedness - multiplying by a positive power of two
///     is exactly a left shift regardless of sign) and DivUn/RemUn
///     (unsigned only). Signed Div/Rem are excluded: confirmed via
///     EmitBinary's actual idiv codegen that signed division truncates
///     toward zero (-7/2 == -3) while an arithmetic shift rounds toward
///     negative infinity (-7>>1 == -4) - a real, provable difference for
///     negative operands with a nonzero remainder, not just extra work.
///     Correctly strength-reducing signed div/rem needs a bias correction
///     this pass does not attempt.
///
/// Side effect worth knowing about: Cse.cs's own candidate list excludes
/// DivUn/RemUn (caution around divide-trap semantics) but includes
/// Shl/ShrUn/And - so this pass doesn't just make Mul/DivUn/RemUn cheaper,
/// it also newly exposes previously CSE-ineligible expressions to CSE once
/// reduced to shift/mask form (a shift or bitwise-and can't trap). This is
/// safe: two independently-reduced x*8 occurrences produce structurally
/// identical NodeKeys in Cse.cs (value-based comparison for Const/Local/
/// Arg operands) even though the new IRConst/IRBinary objects here are
/// different instances each time.
/// </summary>
public static class StrengthReduction
{
    public static int Run(Dictionary<BasicBlock, List<IRNode>> emission, IReadOnlyList<BasicBlock> blocks)
    {
        int reduced = 0;
        foreach (var block in blocks)
        {
            if (!emission.TryGetValue(block, out var nodes))
                continue;

            for (int i = 1; i < nodes.Count; i++)
            {
                if (nodes[i] is not IRBinary b)
                    continue;
                if (nodes[i - 1] is not IRConst c || !ReferenceEquals(b.Right, c))
                    continue;
                if (c.Op == M12Op.LdStr || c.ResultType.Kind == TypeKind.Null)
                    continue;
                // a float constant's IntValue is its IEEE bits: x * 2.0 is not a shift
                if (TypedValue.IsFloat(c.ResultType.Kind) || TypedValue.IsFloat(b.ResultType.Kind))
                    continue;
                if (!IsPowerOfTwo(c.IntValue))
                    continue;

                M12Op? newOp = b.Op switch
                {
                    M12Op.Mul => M12Op.Shl,
                    M12Op.DivUn => M12Op.ShrUn,
                    M12Op.RemUn => M12Op.And,
                    _ => null
                };
                if (newOp == null)
                    continue;

                long newVal = b.Op == M12Op.RemUn ? c.IntValue - 1 : Log2(c.IntValue);
                // A shift count is always an int32 (CIL), but the RemUn mask
                // has the operand's width: for a 64-bit x % 2^k with k >= 32
                // the mask 2^k - 1 does not fit an int32, and emitting it as
                // LdcI4 truncated it to -1 (mov eax, -1 = 0xFFFFFFFF), so
                // x % 2^33 silently became x & 0xFFFFFFFF. Found by
                // ArithTest ([ulong] #13).
                var newConst = b.ResultType.Wide && newOp == M12Op.And
                    ? new IRConst { Op = M12Op.LdcI8, IntValue = newVal, ResultType = TypedValue.I64, Offset = c.Offset, Source = c.Source }
                    : new IRConst { Op = M12Op.LdcI4, IntValue = newVal, ResultType = TypedValue.I32, Offset = c.Offset, Source = c.Source };
                var newBinary = new IRBinary { Op = newOp.Value, Left = b.Left, Right = newConst, ResultType = b.ResultType, Offset = b.Offset, Source = b.Source };

                // In-place swap at the SAME two positions - no insertion,
                // no removal, so nodes.Count never changes and no rebuild
                // pass is needed (unlike Cse.cs, which adds positions).
                nodes[i - 1] = newConst;
                nodes[i] = newBinary;
                reduced++;
            }
        }

        return reduced;
    }

    private static bool IsPowerOfTwo(long v) => v > 0 && (v & (v - 1)) == 0;

    private static int Log2(long v)
    {
        int k = 0;
        while (v > 1)
        {
            v >>= 1;
            k++;
        }
        return k;
    }
}
