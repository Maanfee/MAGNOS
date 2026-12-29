using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// Dead-code elimination for SSA local stores and φs.
/// A version is live if loaded (IRLocalRef) or used as a φ incoming version
/// of a live φ. Dead <see cref="IRLocalStore"/> becomes Pop (stack balance).
/// Dead <see cref="IRLocalPhi"/> is removed (no stack effect).
/// </summary>
public static class DCELocals
{
    /// <summary>Returns (storesKilled, phisRemoved).</summary>
    public static (int StoresKilled, int PhisRemoved) Run(
        Dictionary<BasicBlock, List<IRNode>> emission,
        IReadOnlyList<BasicBlock> blocks,
        int localCount)
    {
        if (localCount <= 0)
            return (0, 0);

        var live = new HashSet<(int, int)>();

        // Seed: all loads
        foreach (var block in blocks)
        {
            if (!emission.TryGetValue(block, out var nodes))
                continue;
            foreach (var n in nodes)
            {
                if (n is IRLocalRef ld && !ld.IsArg && ld.Index >= 0 && ld.Index < localCount)
                    live.Add((ld.Index, ld.SsaVersion));
            }
        }

        // φ operands of live φs mark incoming versions live (iterate)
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
                foreach (var n in nodes)
                {
                    if (n is not IRLocalPhi phi)
                        continue;
                    int v = phi.LocalIndex;
                    if (v < 0 || v >= localCount)
                        continue;
                    if (!live.Contains((v, phi.SsaVersion)))
                        continue;
                    if (phi.IncomingVersions == null)
                        continue;
                    foreach (int inVer in phi.IncomingVersions)
                    {
                        if (live.Add((v, inVer)))
                            changed = true;
                    }
                }
            }
        }

        int storesKilled = 0;
        int phisRemoved = 0;

        foreach (var block in blocks)
        {
            if (!emission.TryGetValue(block, out var nodes))
                continue;

            var next = new List<IRNode>(nodes.Count);
            foreach (var n in nodes)
            {
                if (n is IRLocalPhi phi)
                {
                    int v = phi.LocalIndex;
                    if (v >= 0 && v < localCount && !live.Contains((v, phi.SsaVersion)))
                    {
                        phisRemoved++;
                        continue; // drop dead φ
                    }
                    next.Add(n);
                    continue;
                }

                if (n is IRLocalStore st && !st.IsArg)
                {
                    int v = st.Index;
                    if (v >= 0 && v < localCount && !live.Contains((v, st.SsaVersion)))
                    {
                        // Keep stack balance: value was pushed before store
                        next.Add(new IRMarker
                        {
                            Op = M12Op.Pop,
                            Offset = st.Offset,
                            Source = st.Source
                        });
                        storesKilled++;
                        continue;
                    }
                }

                next.Add(n);
            }

            emission[block] = next;
        }

        return (storesKilled, phisRemoved);
    }
}
