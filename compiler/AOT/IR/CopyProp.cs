using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// Copy propagation over SSA local versions:
///   x_i = y_j  (store of a local load) → a USE of x_i may become a use of
///   y_j, but ONLY when y_j is provably still the physical slot's live
///   value AT THAT SPECIFIC USE.
///
/// This compiler's codegen has no register allocator - every SSA version of
/// a local shares ONE physical stack slot keyed purely by its raw local
/// index (see <c>IRLowering.Lower</c>'s <c>IRLocalRef</c>/<c>IRLocalStore</c>
/// cases, which read only <c>.Index</c>/<c>.IsArg</c>, never
/// <c>.SsaVersion</c>). Classic SSA copy propagation is sound because each
/// SSA version conceptually has its own storage - that assumption doesn't
/// hold here, so an earlier version of this pass (rewrite unconditionally,
/// like textbook copy propagation) was a real, silent wrong-value bug:
/// `y = 5; x = y; y = 10; use(x);` would have `use(x)` rewritten to read
/// local `y`'s CURRENT physical slot (10), not the value true at the copy
/// site (5).
///
/// Fix: before rewriting a use of x_i to y_j, verify via
/// <see cref="IsVersionLiveAt"/> that no OTHER definition of local index y
/// (any SSA version) lies between y_j's own definition and this specific
/// use. This is the standard "which SSA version reaches this point" query -
/// walk the dominator tree backward from the use (scanning each block
/// backward for the nearest def), which is EXACT (not an approximation)
/// specifically because SSA's own phi-placement guarantees no two
/// genuinely different incoming values for a local can reach a point
/// without a phi being inserted at the join; an uninterrupted walk that
/// finds y_j's own definition first, with no other def or phi for y in
/// between, means y_j really is the unique value flowing to that point
/// along every real path.
///
/// Only ever call this from <see cref="SsaOptPipeline.TryRun"/>, after its
/// two safety gates (full reachability, no local-address-taken) have
/// already passed - <see cref="IsVersionLiveAt"/> assumes `dom` covers
/// every block in `blocks` (Gate A), which is only guaranteed there.
/// </summary>
public static class CopyProp
{
    private readonly record struct SsaSite(int Local, int Version);

    /// <summary>Returns number of LdLoc nodes retargeted to the copy source.</summary>
    public static int Run(
        Dictionary<BasicBlock, List<IRNode>> emission,
        IReadOnlyList<BasicBlock> blocks,
        DominatorTree dom,
        int localCount)
    {
        if (localCount <= 0)
            return 0;

        // (local, ver) -> (srcLocal, srcVer) - direct, one-hop copies only.
        // Chains (x=y, y=z) resolve naturally through the fixed-point loop
        // below: each hop is independently re-verified sound at the use's
        // own (unmoved) position, so compressing the chain up front (as the
        // old unsound version did) isn't needed and would bypass that
        // per-hop verification.
        var copyOf = new Dictionary<SsaSite, SsaSite>();
        foreach (var block in blocks)
        {
            if (!emission.TryGetValue(block, out var nodes))
                continue;
            foreach (var n in nodes)
            {
                if (n is not IRLocalStore st || st.IsArg)
                    continue;
                if (st.Index < 0 || st.Index >= localCount)
                    continue;
                if (st.Value is IRLocalRef lr && !lr.IsArg && lr.Index >= 0 && lr.Index < localCount)
                    copyOf[new SsaSite(st.Index, st.SsaVersion)] = new SsaSite(lr.Index, lr.SsaVersion);
            }
        }

        if (copyOf.Count == 0)
            return 0;

        int rewritten = 0;
        bool changed = true;
        int guard = 0;
        while (changed && guard < 64)
        {
            changed = false;
            guard++;

            foreach (var block in blocks)
            {
                if (!emission.TryGetValue(block, out var nodes))
                    continue;

                for (int i = 0; i < nodes.Count; i++)
                {
                    if (nodes[i] is not IRLocalRef ld || ld.IsArg)
                        continue;
                    if (ld.Index < 0 || ld.Index >= localCount)
                        continue;
                    if (!copyOf.TryGetValue(new SsaSite(ld.Index, ld.SsaVersion), out var src))
                        continue;
                    if (src.Local == ld.Index && src.Version == ld.SsaVersion)
                        continue;
                    if (!IsVersionLiveAt(src.Local, src.Version, block, i, dom, emission))
                        continue;

                    nodes[i] = new IRLocalRef
                    {
                        Index = src.Local,
                        IsArg = false,
                        SsaVersion = src.Version,
                        ResultType = ld.ResultType,
                        Offset = ld.Offset,
                        Source = ld.Source
                    };
                    rewritten++;
                    changed = true;
                }

                // Phi incoming versions follow copies too, under the same
                // soundness rule - a phi's incoming-edge value is exactly
                // "the live value at the END of that predecessor block".
                foreach (var n in nodes)
                {
                    if (n is not IRLocalPhi phi)
                        continue;
                    int local = phi.LocalIndex;
                    for (int p = 0; p < phi.IncomingVersions.Count && p < phi.Incoming.Count; p++)
                    {
                        int inVer = phi.IncomingVersions[p];
                        if (!copyOf.TryGetValue(new SsaSite(local, inVer), out var src) || src.Local != local)
                            continue;

                        var predBlock = phi.Incoming[p].Predecessor;
                        int predEnd = emission.TryGetValue(predBlock, out var predNodes) ? predNodes.Count : 0;
                        if (IsVersionLiveAt(src.Local, src.Version, predBlock, predEnd, dom, emission))
                        {
                            phi.IncomingVersions[p] = src.Version;
                            changed = true;
                        }
                    }
                }
            }
        }

        return rewritten;
    }

    /// <summary>
    /// True if SSA version <paramref name="version"/> of local
    /// <paramref name="localIndex"/> is still the physical slot's live
    /// definition immediately before position <paramref name="posInBlock"/>
    /// of <paramref name="block"/> - i.e. a plain ldloc placed exactly
    /// there would read this version. Walks backward within
    /// <paramref name="block"/>, then up the dominator tree (each ancestor
    /// scanned backward from its own end), for the nearest
    /// IRLocalStore/IRLocalPhi definition of <paramref name="localIndex"/>.
    /// </summary>
    private static bool IsVersionLiveAt(
        int localIndex,
        int version,
        BasicBlock block,
        int posInBlock,
        DominatorTree dom,
        Dictionary<BasicBlock, List<IRNode>> emission)
    {
        BasicBlock? current = block;
        int pos = posInBlock;
        int guard = 0;
        while (current != null && guard < 4096)
        {
            guard++;
            if (emission.TryGetValue(current, out var nodes))
            {
                int start = Math.Min(pos, nodes.Count) - 1;
                for (int i = start; i >= 0; i--)
                {
                    if (nodes[i] is IRLocalStore st && !st.IsArg && st.Index == localIndex)
                        return st.SsaVersion == version;
                    if (nodes[i] is IRLocalPhi phi && phi.LocalIndex == localIndex)
                        return phi.SsaVersion == version;
                }
            }

            if (!dom.IDom.TryGetValue(current, out var parent) || parent == null)
                return version == 0; // reached entry with no def found - only the "undefined" sentinel could match

            current = parent;
            pos = emission.TryGetValue(current, out var parentNodes) ? parentNodes.Count : 0;
        }

        return false;
    }
}
