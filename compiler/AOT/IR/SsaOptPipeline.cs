using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// The safety-gated entry point of the SSA local optimizer: Dominators ->
/// SSA (PlacePhis + Rename) -> ConstProp -> CopyProp -> ConstProp (again)
/// -> StrengthReduction -> Cse -> DceLocals -> phi strip. Each pass is
/// correct only within the scope the two gates of TryRun establish (every
/// block reachable; no local's address taken). CopyProp checks every
/// rewrite against the dominator tree (all SSA versions of a local share
/// one stack slot - see its header), and Cse/StrengthReduction keep the
/// stack arity of every node they replace (see their headers).
/// </summary>
public static class SSAOptPipeline
{
    public readonly struct Result
    {
        public bool Ran { get; init; }
        public bool AllBlocksReachable { get; init; }
        public bool HadLocalAddr { get; init; }
        public int PhisPlaced { get; init; }
        public int PhisStripped { get; init; }
        public int ConstFolded { get; init; }
        public int CopiesPropagated { get; init; }
        public int StrengthReduced { get; init; }
        public int CseEliminated { get; init; }
        public List<TypedValue> CseNewTemps { get; init; }
        public int StoresKilled { get; init; }

        /// <summary>-O0: the pipeline is switched off - nothing ran, nothing
        /// was skipped by a gate (so the "skipped" counters stay 0).</summary>
        public static Result Disabled => new Result { Ran = false, AllBlocksReachable = true, HadLocalAddr = false, CseNewTemps = new List<TypedValue>() };
    }

    /// <summary>
    /// Runs the SSA-local-optimization pipeline on <paramref name="emission"/>
    /// in place, but ONLY when both gates below hold - otherwise the method
    /// is left untouched and compiles unoptimized (correct by omission).
    ///
    /// Gate A - full reachability (`dom.Blocks.Count == blocks.Count`):
    /// `DominatorTree.Build`'s RPO walk only follows `BasicBlock.Successors`,
    /// so it never visits a block reachable only via `ExceptionSuccessors`
    /// (a catch/finally body) OR a block of ordinary dead code
    /// `BasicBlockBuilder` still creates as its own disconnected block after
    /// an unconditional return/throw (its leader rule (c) fires
    /// unconditionally, regardless of whether anything actually branches
    /// there - a completely ordinary, legal C# shape, not just an EH one).
    /// `SSA.Rename` recurses only through `dom.Children`, built from that
    /// same restricted set, so it never visits such a block either - every
    /// local def/use inside one is left at `SsaVersion == 0`, the SAME
    /// sentinel value used for "undefined". `ConstProp`/`DceLocals` would
    /// then treat that sentinel as a real version, risking either a
    /// wrongly-dropped live store (a pre-try local read inside its own
    /// catch/finally) or wrong cross-contaminated constant-folding between
    /// two unrelated un-renamed sites that happen to share that version.
    ///
    /// Gate B - no local ever has its address taken
    /// (`IRLocalAddr { IsArg: false }` anywhere in the method):
    /// `SSA.PlacePhis`'s def-site scan only looks at `IRLocalStore` nodes. A
    /// write performed through a local's address (`ldloca.s x; stfld ...` -
    /// confirmed via Verifier.cs's own doc comment to be the ONLY way
    /// Roslyn ever writes a struct-typed local's field, not an edge case)
    /// produces no `IRLocalStore` at all, so it is invisible to the
    /// renamer as a def. A later plain `ldloc x` keeps whatever stale
    /// SsaVersion/constant status it had before the address was taken, and
    /// ConstProp could wrongly fold it to that stale value even though the
    /// real value was mutated through the address in between. Deliberately
    /// blunt - disables the whole pipeline for a method the moment ANY
    /// `ldloca` on a local appears, even a read-only one, since telling
    /// read-only from written-through apart needs alias analysis this
    /// project doesn't have, and getting this wrong is a silent miscompile,
    /// not a missed optimization.
    ///
    /// `CopyProp.Run` needs `dom` (its soundness check walks the dominator
    /// tree - see its own header comment for the fixed algorithm and why
    /// the original, unconditional-rewrite version was a real silent
    /// wrong-value bug). It runs once between two `ConstProp.Run` passes:
    /// the first exposes copies-of-constants for CopyProp to chase through
    /// phi incoming versions, and copies CopyProp resolves can in turn
    /// expose new constant-foldable phis the first ConstProp pass couldn't
    /// see yet - the second pass catches those. This is a fixed, 2-round
    /// schedule, not an open-ended convergence loop - each pass already
    /// internally iterates itself to a fixed point (see their own `while
    /// (changed ...)` loops), so two rounds captures the realistic benefit
    /// without unbounded iteration.
    ///
    /// Ordering below is load-bearing, not stylistic: the phi-strip step
    /// MUST run strictly last, after every other pass - all of them need to
    /// see live phis (and their IncomingVersions) to do their own jobs
    /// correctly.
    /// </summary>
    public static Result TryRun(
        Dictionary<BasicBlock, List<IRNode>> emission,
        List<BasicBlock> blocks,
        int localCount)
    {
        if (blocks.Count == 0 || localCount <= 0)
            return new Result { Ran = false, AllBlocksReachable = true, HadLocalAddr = false, CseNewTemps = new List<TypedValue>() };

        var dom = DominatorTree.Build(blocks);
        bool allReachable = dom.Blocks.Count == blocks.Count;

        bool hadLocalAddr = false;
        foreach (var list in emission.Values)
        {
            foreach (var n in list)
            {
                // Argument addresses too (ldarga): a write through one is
                // invisible to Cse's per-argument epoch (it only counts
                // starg), so a cached argument expression could go stale.
                if (n is IRLocalAddr)
                {
                    hadLocalAddr = true;
                    break;
                }
            }
            if (hadLocalAddr)
                break;
        }

        if (!allReachable || hadLocalAddr)
            return new Result { Ran = false, AllBlocksReachable = allReachable, HadLocalAddr = hadLocalAddr, CseNewTemps = new List<TypedValue>() };

        int phisPlaced = SSA.PlacePhis(emission, blocks, dom, localCount);
        SSA.Rename(emission, dom, localCount);
        int folded = ConstProp.Run(emission, blocks, localCount);
        int copied = CopyProp.Run(emission, blocks, dom, localCount);
        folded += ConstProp.Run(emission, blocks, localCount);
        int strengthReduced = StrengthReduction.Run(emission, blocks);
        var (cseEliminated, cseNewTemps) = CSE.Run(emission, blocks, localCount);
        // DceLocals deliberately keeps using the PRE-Cse localCount, not
        // localCount + cseNewTemps.Count - its own `Index < localCount`
        // bounds checks (DceLocals.cs) make a CSE temp's index simply never
        // match any liveness/removal decision, left untouched - provably
        // inert-safe, and simpler than extending it for zero realized
        // benefit, since every CSE temp's store+read pair is inserted
        // atomically and never needs DCE's help.
        var (storesKilled, _) = DCELocals.Run(emission, blocks, localCount);
        int phisStripped = StripLocalPhis(emission, blocks);

        return new Result
        {
            Ran = true,
            AllBlocksReachable = true,
            HadLocalAddr = false,
            PhisPlaced = phisPlaced,
            PhisStripped = phisStripped,
            ConstFolded = folded,
            CopiesPropagated = copied,
            StrengthReduced = strengthReduced,
            CseEliminated = cseEliminated,
            CseNewTemps = cseNewTemps,
            StoresKilled = storesKilled
        };
    }

    /// <summary>
    /// Unconditionally removes every remaining IRLocalPhi (live or dead)
    /// from every block's emission list. Safe because IRLowering.Lower has
    /// no case for IRLocalPhi at all (falls to its default throw), and
    /// because the shared-physical-slot local model already gives correct
    /// merge semantics for free (last writer to slot N on whichever path
    /// actually executed wins) - a live phi carries no additional
    /// codegen-relevant information beyond that, once ConstProp/DceLocals
    /// have already consumed it above. MUST run last, after both of those
    /// passes.
    /// </summary>
    private static int StripLocalPhis(Dictionary<BasicBlock, List<IRNode>> emission, List<BasicBlock> blocks)
    {
        int stripped = 0;
        foreach (var block in blocks)
        {
            if (!emission.TryGetValue(block, out var nodes))
                continue;
            int before = nodes.Count;
            nodes.RemoveAll(n => n is IRLocalPhi);
            stripped += before - nodes.Count;
        }
        return stripped;
    }
}
