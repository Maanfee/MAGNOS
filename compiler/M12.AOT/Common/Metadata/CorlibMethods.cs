using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.Compilation;
using M12.AOT.IL;
using static M12.AOT.Metadata.SignatureTypes;

namespace M12.AOT.Metadata;

/// <summary>The methods of M12.CoreLib that stand for those of corlib's own types.</summary>
internal sealed class CorlibMethods(CompilationUnit unit, UnitMethods methods, ObjectModel om, BclInterfaces bcl, InterfaceImplementations implementations)
{
    private readonly MetadataReader mdReader = unit.Reader;

    // static class M12.CoreLib.Corlib<type>'s method `name` with `this`
    // (by ref) + mpc parameters: the constrained call's target for a
    // primitive T (Equals: the one taking an object, Object::Equals's).
    public string? ShimMethod(string type, string name, int mpc)
    {
        foreach (var th in mdReader.TypeDefinitions)
        {
            var td = mdReader.GetTypeDefinition(th);
            if (mdReader.GetString(td.Name) != "Corlib" + type || mdReader.GetString(td.Namespace) != "M12.CoreLib")
                continue;
            foreach (var cand in td.GetMethods())
            {
                var cd = mdReader.GetMethodDefinition(cand);
                if (cd.RelativeVirtualAddress == 0 || mdReader.GetString(cd.Name) != name || SigParamCount(mdReader, cd) != mpc + 1)
                    continue;
                var br = mdReader.GetBlobReader(cd.Signature);
                br.ReadSignatureHeader();
                br.ReadCompressedInteger();                 // parameter count
                br.ReadSignatureTypeCode();                 // return type (a primitive / string)
                if (br.ReadSignatureTypeCode() != SignatureTypeCode.ByReference)
                    continue;
                br.ReadSignatureTypeCode();                 // the primitive itself
                bool ok = true;
                for (int i = 0; i < mpc; i++)
                    ok &= br.ReadSignatureTypeCode() == SignatureTypeCode.Object;
                if (ok && methods.Info.TryGetValue(MetadataTokens.GetToken(cand), out var mi))
                    return mi.Label;
            }
        }
        return null;
    }

    // M12.CoreLib.CorlibString.name(string this[, object]): what
    // System.String's slot of that name calls; null in a unit without it
    public string? StringMethod(string name, int mpc)
    {
        foreach (var th in mdReader.TypeDefinitions)
        {
            var td = mdReader.GetTypeDefinition(th);
            if (mdReader.GetString(td.Name) != "CorlibString" || mdReader.GetString(td.Namespace) != "M12.CoreLib")
                continue;
            foreach (var cand in td.GetMethods())
            {
                var cd = mdReader.GetMethodDefinition(cand);
                if (cd.RelativeVirtualAddress == 0 || mdReader.GetString(cd.Name) != name || SigParamCount(mdReader, cd) != mpc + 1)
                    continue;
                var br = mdReader.GetBlobReader(cd.Signature);
                br.ReadSignatureHeader();
                br.ReadCompressedInteger();                 // parameter count
                br.ReadSignatureTypeCode();                 // return type
                bool ok = br.ReadSignatureTypeCode() == SignatureTypeCode.String;
                for (int i = 0; i < mpc && ok; i++)
                    ok = br.ReadSignatureTypeCode() == SignatureTypeCode.Object;
                if (ok && methods.Info.TryGetValue(MetadataTokens.GetToken(cand), out var mi))
                    return mi.Label;
            }
        }
        return null;
    }

    // `constrained. T callvirt M` on a value type T: T's own M (a struct's
    // override, or the runtime routine of a primitive), null = box `this`.
    public string? ConstrainedImplOf(int ctok, int mtok)
    {
        var mh = MetadataTokens.EntityHandle(mtok);
        string mname;
        int mpc;
        if (mh.Kind == HandleKind.MethodDefinition)
        {
            var md0 = mdReader.GetMethodDefinition((MethodDefinitionHandle)mh);
            mname = mdReader.GetString(md0.Name);
            mpc = SigParamCount(mdReader, md0);
        }
        else if (mh.Kind == HandleKind.MemberReference)
        {
            var mr = mdReader.GetMemberReference((MemberReferenceHandle)mh);
            var sb0 = mdReader.GetBlobReader(mr.Signature);
            var hd = sb0.ReadSignatureHeader();
            if (hd.IsGeneric)
                sb0.ReadCompressedInteger();
            mname = mdReader.GetString(mr.Name);
            mpc = sb0.ReadCompressedInteger();
        }
        else
            return null;
        var th = MetadataTokens.EntityHandle(ctok);
        if (th.Kind == HandleKind.TypeDefinition)
        {
            // the value type's own implementation of the very slot M dispatches
            // through first (an explicit `object IEnumerator.Current` next to
            // its own `public int Current` - same name, different slots)
            if (methods.SlotOfToken.TryGetValue(mtok, out int cslot)
                && methods.OwnVirtuals.TryGetValue((TypeDefinitionHandle)th, out var cowns))
                foreach (var kv in cowns)
                    if (kv.Key.Name.Contains('|') && methods.Slots[kv.Key] == cslot)
                        return implementations.Defaults.Contains(kv.Value) ? null : kv.Value;
            // by name and parameter count - and among overloads of that shape
            // (a struct's `bool Equals(S other)` next to its `override bool
            // Equals(object)`: ValueTuple) the one whose return and
            // parameter types are M's own bytes, else a virtual one (M is a
            // virtual method: constrained. only precedes callvirt). It took
            // the first before, and the boxed argument went in as an S.
            byte[] want = SigTypesBytes(mdReader, mh.Kind == HandleKind.MethodDefinition
                ? mdReader.GetMethodDefinition((MethodDefinitionHandle)mh).Signature
                : mdReader.GetMemberReference((MemberReferenceHandle)mh).Signature);
            string? first = null, virt = null;
            foreach (var cand in mdReader.GetTypeDefinition((TypeDefinitionHandle)th).GetMethods())
            {
                var cd = mdReader.GetMethodDefinition(cand);
                if (cd.RelativeVirtualAddress == 0 || mdReader.GetString(cd.Name) != mname || SigParamCount(mdReader, cd) != mpc)
                    continue;
                string lbl = methods.Info[MetadataTokens.GetToken(cand)].Label;
                if (SigTypesBytes(mdReader, cd.Signature).AsSpan().SequenceEqual(want))
                    return lbl;
                first ??= lbl;
                if (virt == null && (cd.Attributes & MethodAttributes.Virtual) != 0)
                    virt = lbl;
            }
            return virt ?? first;
        }
        if (th.Kind == HandleKind.TypeReference)
        {
            var (ns0, n0) = Sig.TypeRefNames[(TypeReferenceHandle)th];
            if (ns0 != "System" || n0 is "Object" or "String")
                return null;
            // M's parameter types tell int.Equals(int) from int.Equals(object)
            if (mh.Kind == HandleKind.MemberReference && bcl.MethodFor(ns0 + "." + n0, "", mname + om.Names.SlotSuffix((MemberReferenceHandle)mh), t => methods.Info[t].Label) is string typed)
                return typed;
            // a M12.CoreLib shim's method first (CorlibNumbers.cs:
            // Double / Single have no runtime routines)
            string? shim = ShimMethod(n0, mname, mpc);
            if (shim != null)
                return shim;
            string k0 = CorlibTypes.PrimKind(n0);
            return (mname, mpc) switch
            {
                ("ToString", 0) => $"m12_rt_{k0}_tostring",
                ("GetHashCode", 0) => $"m12_rt_{k0}_hash",
                ("Equals", 1) => $"m12_rt_{k0}_equals_obj",
                _ => null,
            };
        }
        return null;
    }
}
