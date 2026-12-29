using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace M12.AOT.Generics;

// Static abstract and static virtual members of an interface (C# roadmap 4.4,
// ECMA-335 II.10.3.2 augment, III.2.1 "constrained. T call M"): T is known here,
// so the call is bound to T's method once and for all - as CoreCLR's JIT does for
// a value type. The prefix becomes nops and the token the method's own.
internal sealed partial class GenericInstantiator
{
    /// <summary>`constrained. t call target`: t's implementation of the static
    /// interface method; null when target is not one.</summary>
    private OMethod? StaticVirtual(OMethod target, TS t)
    {
        if (target.Def.IsNil || target.Synthetic != Synth.None || (target.Owner.Attributes & TypeAttributes.Interface) == 0)
            return null;
        var md = _md.GetMethodDefinition(target.Def);
        if ((md.Attributes & (MethodAttributes.Static | MethodAttributes.Virtual)) != (MethodAttributes.Static | MethodAttributes.Virtual))
            return null;
        string name = _md.GetString(md.Name);
        var want = TypeSigOps.SubstSig(MethodSig(md.Signature), target.Owner.Args, target.MethodArgs);
        for (OType? o = OwnTypeOf(t); o != null; o = o.Base != null ? OwnTypeOf(o.Base) : null)
        {
            var td = _md.GetTypeDefinition(o.Def);
            foreach (var ih in td.GetMethodImplementations())
            {
                var impl = _md.GetMethodImplementation(ih);
                if (impl.MethodBody.Kind == HandleKind.MethodDefinition && Declares(impl.MethodDeclaration, CtxOf(o), target))
                    return Closed(o, (MethodDefinitionHandle)impl.MethodBody, target.MethodArgs);
            }
            foreach (var mh in td.GetMethods())
            {
                var cand = _md.GetMethodDefinition(mh);
                if ((cand.Attributes & MethodAttributes.Static) == 0 || _md.GetString(cand.Name) != name || cand.GetGenericParameters().Count != target.MethodArgs.Length)
                    continue;
                var have = TypeSigOps.SubstSig(MethodSig(cand.Signature), o.Args, target.MethodArgs);
                if (have.ParameterTypes.Select(TypeSigOps.StripMods).SequenceEqual(want.ParameterTypes.Select(TypeSigOps.StripMods))
                    && TypeSigOps.StripMods(have.ReturnType).Equals(TypeSigOps.StripMods(want.ReturnType)))
                    return Closed(o, mh, target.MethodArgs);
            }
        }
        if (md.RelativeVirtualAddress != 0)
            return target;                      // static virtual with a body of its own
        throw new NotSupportedException($"generic: {Display(t)} has no {target.Owner.Name}::{name}");
    }

    private OMethod Closed(OType o, MethodDefinitionHandle mh, TS[] margs) => margs.Length == 0 ? o.MethodOf[mh] : GetClosedMethod(o, mh, margs);

    // a MethodImpl's declaration names the interface method `target` is made of
    private bool Declares(EntityHandle declaration, Ctx ctx, OMethod target)
    {
        if (declaration.Kind == HandleKind.MethodDefinition)
            return (MethodDefinitionHandle)declaration == target.Def;
        if (declaration.Kind != HandleKind.MemberReference)
            return false;
        var mr = _md.GetMemberReference((MemberReferenceHandle)declaration);
        return _md.GetString(mr.Name) == _md.GetString(_md.GetMethodDefinition(target.Def).Name)
            && OwnTypeOf(ParentType(mr.Parent, ctx)) == target.Owner && FindMethod(target.Owner, mr, target.MethodArgs.Length) == target.Def;
    }
}
