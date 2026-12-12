using M12.AOT.IL;

namespace M12.AOT.IR;

/// <summary>
/// Sparse conditional-style constant propagation over SSA local versions.
/// Propagates:
///   - <see cref="IRLocalStore"/> of an <see cref="IRConst"/>
///   - store of a local load that is already const
///   - <see cref="IRLocalPhi"/> whose every incoming version is the same const
/// Then rewrites <see cref="IRLocalRef"/> uses of those versions to
/// <see cref="IRConst"/> in the emission lists (stack codegen sees real immediates).
/// </summary>
public static class ConstProp
{
    /// <summary>Returns number of LdLoc nodes replaced by constants.</summary>
    public static int Run(
        Dictionary<BasicBlock, List<IRNode>> emission,
        IReadOnlyList<BasicBlock> blocks,
        int localCount)
    {
        if (localCount <= 0)
            return 0;

        // (localIndex, ssaVersion) → integer constant
        var constOf = new Dictionary<(int Local, int Ver), long>();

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
                    if (n is IRLocalStore st && !st.IsArg)
                    {
                        int v = st.Index;
                        if (v < 0 || v >= localCount)
                            continue;
                        if (TryConstValue(st.Value, constOf, out long imm))
                        {
                            var key = (v, st.SsaVersion);
                            if (!constOf.TryGetValue(key, out long old) || old != imm)
                            {
                                constOf[key] = imm;
                                changed = true;
                            }
                        }
                    }
                    else if (n is IRLocalPhi phi)
                    {
                        int v = phi.LocalIndex;
                        if (v < 0 || v >= localCount)
                            continue;
                        if (phi.IncomingVersions == null || phi.IncomingVersions.Count == 0)
                            continue;

                        long? common = null;
                        bool allConst = true;
                        foreach (int inVer in phi.IncomingVersions)
                        {
                            if (!constOf.TryGetValue((v, inVer), out long imm))
                            {
                                allConst = false;
                                break;
                            }
                            if (common == null)
                                common = imm;
                            else if (common.Value != imm)
                            {
                                allConst = false;
                                break;
                            }
                        }
                        if (allConst && common != null)
                        {
                            var key = (v, phi.SsaVersion);
                            if (!constOf.TryGetValue(key, out long old) || old != common.Value)
                            {
                                constOf[key] = common.Value;
                                changed = true;
                            }
                        }
                    }
                }
            }
        }

        // Rewrite loads of const versions → IRConst in emission order
        int replaced = 0;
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
                if (!constOf.TryGetValue((ld.Index, ld.SsaVersion), out long imm))
                    continue;

                var c = new IRConst
                {
                    Op = ld.ResultType.Kind is TypeKind.I64 or TypeKind.U64
                        ? M12Op.LdcI8
                        : ld.ResultType.Kind == TypeKind.F32 ? M12Op.LdcR4
                        : ld.ResultType.Kind == TypeKind.F64 ? M12Op.LdcR8
                        : M12Op.LdcI4,
                    IntValue = imm,
                    ResultType = ld.ResultType.Kind == TypeKind.Null
                        ? TypedValue.I32
                        : ld.ResultType,
                    Offset = ld.Offset,
                    Source = ld.Source
                };
                nodes[i] = c;
                replaced++;
            }
        }

        return replaced;
    }

    private static bool TryConstValue(
        IRNode? node,
        Dictionary<(int Local, int Ver), long> constOf,
        out long imm)
    {
        imm = 0;
        if (node == null)
            return false;

        if (node is IRConst c)
        {
            // ldnull is not an integer const for arithmetic prop
            if (c.ResultType.Kind == TypeKind.Null)
                return false;
            if (c.Op == M12Op.LdStr)
                return false;
            imm = c.IntValue;
            return true;
        }

        if (node is IRLocalRef lr && !lr.IsArg)
        {
            if (constOf.TryGetValue((lr.Index, lr.SsaVersion), out imm))
                return true;
        }

        return false;
    }
}
