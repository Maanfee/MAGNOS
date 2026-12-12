using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// SSA for method locals (StLoc/LdLoc):
///   1. Place φ at dominance frontiers (Cytron)
///   2. Rename — assign <see cref="IRLocalRef.SsaVersion"/> /
///      <see cref="IRLocalStore.SsaVersion"/> / <see cref="IRLocalPhi.SsaVersion"/>
///
/// Args are not versioned (ABI slots). Codegen still ignores versions;
/// const/copy prop will consume them next.
/// </summary>
public static class SSA
{
    public static int PlacePhis(
        Dictionary<BasicBlock, List<IRNode>> emission,
        IReadOnlyList<BasicBlock> blocks,
        DominatorTree dom,
        int localCount)
    {
        if (localCount <= 0 || blocks.Count == 0)
            return 0;

        var defSites = new List<BasicBlock>[localCount];
        for (int i = 0; i < localCount; i++)
            defSites[i] = new List<BasicBlock>();

        foreach (var block in blocks)
        {
            if (!emission.TryGetValue(block, out var nodes))
                continue;
            var seen = new HashSet<int>();
            foreach (var n in nodes)
            {
                if (n is IRLocalStore st && !st.IsArg)
                {
                    int idx = st.Index;
                    if (idx >= 0 && idx < localCount && seen.Add(idx))
                        defSites[idx].Add(block);
                }
            }
        }

        var hasPhi = new bool[localCount][];
        for (int i = 0; i < localCount; i++)
            hasPhi[i] = new bool[blocks.Count];

        var blockIndex = new Dictionary<BasicBlock, int>();
        for (int i = 0; i < blocks.Count; i++)
            blockIndex[blocks[i]] = i;

        int phiCount = 0;
        var placed = new Dictionary<(BasicBlock, int), IRLocalPhi>();

        for (int v = 0; v < localCount; v++)
        {
            var work = new Queue<BasicBlock>();
            foreach (var d in defSites[v])
                work.Enqueue(d);

            while (work.Count > 0)
            {
                var b = work.Dequeue();
                if (!dom.DominanceFrontier.TryGetValue(b, out var df))
                    continue;
                foreach (var d in df)
                {
                    if (!blockIndex.TryGetValue(d, out int di))
                        continue;
                    if (hasPhi[v][di])
                        continue;
                    hasPhi[v][di] = true;

                    var phi = new IRLocalPhi
                    {
                        LocalIndex = v,
                        Block = d,
                        Incoming = new List<(BasicBlock, IRNode?)>(),
                        IncomingVersions = new List<int>(),
                        ResultType = TypedValue.I32,
                        Offset = d.Start
                    };
                    placed[(d, v)] = phi;

                    if (!emission.TryGetValue(d, out var list))
                    {
                        list = new List<IRNode>();
                        emission[d] = list;
                    }
                    list.Insert(0, phi);
                    phiCount++;
                    work.Enqueue(d);
                }
            }
        }

        // Preliminary operand wiring (refined by Rename)
        foreach (var kv in placed)
        {
            var block = kv.Key.Item1;
            int v = kv.Key.Item2;
            var phi = kv.Value;
            TypedValue best = TypedValue.I32;
            foreach (var pred in block.Predecessors)
            {
                var def = FindLastDef(emission, pred, v);
                phi.Incoming.Add((pred, def));
                if (def != null && def.ResultType.Kind != TypeKind.AnyZero)
                    best = def.ResultType;
            }
            if (best.Kind != TypeKind.I32 || phi.ResultType.Kind == TypeKind.I32)
            {
                // Replace with typed phi if we learned a better type
                if (best.Kind != phi.ResultType.Kind)
                {
                    var typed = new IRLocalPhi
                    {
                        LocalIndex = phi.LocalIndex,
                        Block = phi.Block,
                        Incoming = phi.Incoming,
                        IncomingVersions = phi.IncomingVersions,
                        ResultType = best,
                        Offset = phi.Offset
                    };
                    var list = emission[phi.Block];
                    int at = list.IndexOf(phi);
                    if (at >= 0)
                        list[at] = typed;
                    placed[kv.Key] = typed;
                }
            }
        }

        return phiCount;
    }

    /// <summary>
    /// Cytron rename over the dominator tree. Assigns SsaVersion on every
    /// local load/store/φ and fills IRLocalPhi.IncomingVersions.
    /// </summary>
    public static int Rename(
        Dictionary<BasicBlock, List<IRNode>> emission,
        DominatorTree dom,
        int localCount)
    {
        if (localCount <= 0)
            return 0;

        var counter = new int[localCount];
        var stacks = new Stack<int>[localCount];
        for (int i = 0; i < localCount; i++)
        {
            stacks[i] = new Stack<int>();
            stacks[i].Push(0); // version 0 = undefined / entry
            counter[i] = 0;
        }

        int versionedUses = 0;

        void RenameBlock(BasicBlock block)
        {
            if (!emission.TryGetValue(block, out var nodes))
                nodes = new List<IRNode>();

            // defs pushed in this block (for pop on exit)
            var pushed = new List<int>();

            // 1) φ at block entry define new versions first
            foreach (var n in nodes)
            {
                if (n is IRLocalPhi phi)
                {
                    int v = phi.LocalIndex;
                    if (v < 0 || v >= localCount)
                        continue;
                    counter[v]++;
                    int ver = counter[v];
                    stacks[v].Push(ver);
                    pushed.Add(v);
                    phi.SsaVersion = ver;
                }
            }

            // 2) body: uses then defs
            foreach (var n in nodes)
            {
                if (n is IRLocalPhi)
                    continue;

                if (n is IRLocalRef ld && !ld.IsArg)
                {
                    int v = ld.Index;
                    if (v >= 0 && v < localCount)
                    {
                        ld.SsaVersion = stacks[v].Peek();
                        versionedUses++;
                    }
                }
                else if (n is IRLocalStore st && !st.IsArg)
                {
                    int v = st.Index;
                    if (v >= 0 && v < localCount)
                    {
                        // Value side already walked as separate nodes in emission order
                        counter[v]++;
                        int ver = counter[v];
                        stacks[v].Push(ver);
                        pushed.Add(v);
                        st.SsaVersion = ver;
                    }
                }
            }

            // 3) fill φ operands on successors
            foreach (var succ in block.Successors)
            {
                if (!emission.TryGetValue(succ, out var succNodes))
                    continue;
                foreach (var sn in succNodes)
                {
                    if (sn is not IRLocalPhi phi)
                        break; // φs only at front
                    int v = phi.LocalIndex;
                    if (v < 0 || v >= localCount)
                        continue;

                    int ver = stacks[v].Peek();
                    // Ensure Incoming has one slot per pred; set version for this pred
                    int predIdx = -1;
                    for (int i = 0; i < phi.Incoming.Count; i++)
                    {
                        if (phi.Incoming[i].Predecessor == block)
                        {
                            predIdx = i;
                            break;
                        }
                    }
                    if (predIdx < 0)
                    {
                        phi.Incoming.Add((block, null));
                        predIdx = phi.Incoming.Count - 1;
                    }
                    while (phi.IncomingVersions.Count <= predIdx)
                        phi.IncomingVersions.Add(0);
                    phi.IncomingVersions[predIdx] = ver;
                }
            }

            // 4) children in dominator tree
            if (dom.Children.TryGetValue(block, out var kids))
            {
                foreach (var child in kids)
                    RenameBlock(child);
            }

            // 5) pop versions defined in this block
            for (int i = pushed.Count - 1; i >= 0; i--)
            {
                int v = pushed[i];
                if (stacks[v].Count > 1)
                    stacks[v].Pop();
            }
        }

        RenameBlock(dom.Entry);
        return versionedUses;
    }

    /// <summary>Place φs then rename. Returns (phiCount, versionedUseCount).</summary>
    public static (int Phis, int Uses) Build(
        Dictionary<BasicBlock, List<IRNode>> emission,
        IReadOnlyList<BasicBlock> blocks,
        DominatorTree dom,
        int localCount)
    {
        int phis = PlacePhis(emission, blocks, dom, localCount);
        int uses = Rename(emission, dom, localCount);
        return (phis, uses);
    }

    private static IRNode? FindLastDef(
        Dictionary<BasicBlock, List<IRNode>> emission,
        BasicBlock block,
        int localIndex)
    {
        if (!emission.TryGetValue(block, out var nodes))
            return null;
        for (int i = nodes.Count - 1; i >= 0; i--)
        {
            if (nodes[i] is IRLocalStore st && !st.IsArg && st.Index == localIndex)
                return st;
            if (nodes[i] is IRLocalPhi lp && lp.LocalIndex == localIndex)
                return lp;
        }
        return null;
    }
}
