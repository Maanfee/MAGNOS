using M12.AOT.CodeGen;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.IL;
using M12.AOT.Metadata;

namespace M12.AOT.Compilation;

/// <summary>Which static constructors are folded into data and which run.</summary>
internal sealed class StaticConstructors(CompilationUnit unit, UnitTypes types, UnitMethods methods, TypeLayouts layouts)
{
    private readonly MetadataReader mdReader = unit.Reader;

    /// <summary>The types whose static constructor runs: the label of its guard and of the method.</summary>
    public readonly Dictionary<TypeDefinitionHandle, (string Base, string Cctor)> Lazy = new();

    public void Collect()
    {
        foreach (var th in mdReader.TypeDefinitions)
            foreach (var mh in mdReader.GetTypeDefinition(th).GetMethods())
            {
                var cm = mdReader.GetMethodDefinition(mh);
                if (mdReader.GetString(cm.Name) == ".cctor" && cm.RelativeVirtualAddress != 0 && !Analyze(cm).AllSimple)
                    Lazy[th] = ($"m12_cctor_{SymbolMangler.Sanitize(types.LabelName[th])}", methods.Info[MetadataTokens.GetToken(mh)].Label);
            }
    }

    // A .cctor that only stores constants is folded into .data (StaticData.EmitFields); any
    // other one is REAL and runs lazily (CctorRuntimeGenerator.CctorFile): before
    // the first static field access from outside it, and - for a precise
    // type (no beforefieldinit: an explicit static constructor) - before
    // its first static method call or instance construction. Found in a
    // pre-pass, since methods of other types are compiled before it.
    public (bool AllSimple, Dictionary<int, int> Resolved) Analyze(MethodDefinition cm)
    {
        var pending = new Stack<long>();
        var resolved = new Dictionary<int, int>();
        try
        {
            var cctorBody = unit.PeReader.GetMethodBody(cm.RelativeVirtualAddress);
            foreach (var ci in ILReader.Decode(cctorBody.GetILContent().ToArray()))
            {
                switch (ci.Op)
                {
                    case M12Op.Nop:
                    case M12Op.Ret:
                        break;
                    case M12Op.LdcI4:
                        pending.Push(ci.IntOperand);
                        break;
                    case M12Op.StSFld:
                        // (a [ThreadStatic] field's initial value is stored by the thread that
                        // runs the .cctor, for itself: never folded into .data)
                        if (pending.Count == 0 || !layouts.StaticLabel.ContainsKey((int)ci.IntOperand) || layouts.ThreadStatic.Contains((int)ci.IntOperand))
                            return (false, resolved);
                        resolved[(int)ci.IntOperand] = (int)pending.Pop();
                        break;
                    default:
                        return (false, resolved);
                }
            }
        }
        catch
        {
            return (false, resolved);
        }
        return (true, resolved);
    }
}
