using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// Classic iterative dominator computation over the CFG produced by
/// <see cref="BasicBlockBuilder"/>. Prerequisite for full SSA construction
/// (Cytron et al. phi placement uses the dominance frontier).
///
/// Algorithm: data-flow fixed point
///   Dom(entry) = {entry}
///   Dom(b) = {b} ∪ ⋂ Dom(p) for p in preds(b)
/// Reverse postorder iteration; ignores exception edges (same policy as the
/// existing IRPhi resolution pass — EH joins stay special).
/// </summary>
public sealed class DominatorTree
{
    public BasicBlock Entry { get; }
    public IReadOnlyList<BasicBlock> Blocks { get; }

    /// <summary>Immediate dominator; null for entry.</summary>
    public IReadOnlyDictionary<BasicBlock, BasicBlock?> IDom { get; }

    /// <summary>All dominators of b, including b itself.</summary>
    public IReadOnlyDictionary<BasicBlock, HashSet<BasicBlock>> Dom { get; }

    /// <summary>Children in the dominator tree (blocks that b immediately dominates).</summary>
    public IReadOnlyDictionary<BasicBlock, List<BasicBlock>> Children { get; }

    /// <summary>Dominance frontier: blocks where a definition in b may need a φ.</summary>
    public IReadOnlyDictionary<BasicBlock, HashSet<BasicBlock>> DominanceFrontier { get; }

    private DominatorTree(
        BasicBlock entry,
        IReadOnlyList<BasicBlock> blocks,
        Dictionary<BasicBlock, BasicBlock?> idom,
        Dictionary<BasicBlock, HashSet<BasicBlock>> dom,
        Dictionary<BasicBlock, List<BasicBlock>> children,
        Dictionary<BasicBlock, HashSet<BasicBlock>> df)
    {
        Entry = entry;
        Blocks = blocks;
        IDom = idom;
        Dom = dom;
        Children = children;
        DominanceFrontier = df;
    }

    public bool Dominates(BasicBlock a, BasicBlock b)
        => Dom.TryGetValue(b, out var set) && set.Contains(a);

    public bool StrictlyDominates(BasicBlock a, BasicBlock b)
        => a != b && Dominates(a, b);

    /// <summary>
    /// Build dominators for a method CFG. <paramref name="blocks"/> must be
    /// the list returned by <see cref="BasicBlockBuilder.Build"/> (entry = blocks[0]).
    /// </summary>
    public static DominatorTree Build(IReadOnlyList<BasicBlock> blocks)
    {
        if (blocks == null || blocks.Count == 0)
            throw new ArgumentException("CFG has no blocks", nameof(blocks));

        var entry = blocks[0];
        var blockSet = new HashSet<BasicBlock>(blocks);

        // Reverse postorder on normal edges only
        var rpo = ReversePostOrder(entry, blockSet);

        var all = new HashSet<BasicBlock>(rpo);
        var dom = new Dictionary<BasicBlock, HashSet<BasicBlock>>();
        foreach (var b in rpo)
            dom[b] = b == entry ? new HashSet<BasicBlock> { entry } : new HashSet<BasicBlock>(all);

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var b in rpo)
            {
                if (b == entry)
                    continue;

                HashSet<BasicBlock>? inter = null;
                foreach (var p in b.Predecessors)
                {
                    if (!dom.ContainsKey(p))
                        continue;
                    if (inter == null)
                        inter = new HashSet<BasicBlock>(dom[p]);
                    else
                        inter.IntersectWith(dom[p]);
                }
                inter ??= new HashSet<BasicBlock>();
                inter.Add(b);

                if (!dom[b].SetEquals(inter))
                {
                    dom[b] = inter;
                    changed = true;
                }
            }
        }

        // Immediate dominator: closest strict dominator
        var idom = new Dictionary<BasicBlock, BasicBlock?>();
        idom[entry] = null;
        foreach (var b in rpo)
        {
            if (b == entry)
                continue;
            BasicBlock? best = null;
            int bestDepth = -1;
            foreach (var d in dom[b])
            {
                if (d == b)
                    continue;
                int depth = dom[d].Count;
                if (depth > bestDepth)
                {
                    bestDepth = depth;
                    best = d;
                }
            }
            idom[b] = best;
        }

        var children = new Dictionary<BasicBlock, List<BasicBlock>>();
        foreach (var b in rpo)
            children[b] = new List<BasicBlock>();
        foreach (var b in rpo)
        {
            if (idom[b] is { } parent)
                children[parent].Add(b);
        }

        // Dominance frontier (Cytron et al.)
        var df = new Dictionary<BasicBlock, HashSet<BasicBlock>>();
        foreach (var b in rpo)
            df[b] = new HashSet<BasicBlock>();

        foreach (var b in rpo)
        {
            if (b.Predecessors.Count < 2)
                continue;
            foreach (var p in b.Predecessors)
            {
                if (!idom.ContainsKey(p))
                    continue;
                var runner = p;
                while (runner != null && runner != idom[b])
                {
                    df[runner].Add(b);
                    runner = idom[runner];
                }
            }
        }

        return new DominatorTree(entry, rpo, idom, dom, children, df);
    }

    private static List<BasicBlock> ReversePostOrder(BasicBlock entry, HashSet<BasicBlock> allowed)
    {
        var visited = new HashSet<BasicBlock>();
        var post = new List<BasicBlock>();

        void Dfs(BasicBlock b)
        {
            if (!allowed.Contains(b) || !visited.Add(b))
                return;
            foreach (var s in b.Successors)
                Dfs(s);
            post.Add(b);
        }

        Dfs(entry);
        post.Reverse();
        return post;
    }
}
