using System.Reflection.Metadata;
using System.Text.RegularExpressions;
using M12.AOT.Compilation;

namespace M12.AOT.Metadata;

/// <summary>
/// Which method fills each interface slot of each type (UnitMethods.ownVirtualMethodsOf
/// gets the answers), and which interfaces a type, a corlib type or an array
/// converts to.
/// </summary>
internal sealed class InterfaceImplementations(CompilationUnit unit, UnitTypes types, ObjectModel om, UnitMethods methods, BclInterfaces bcl, GenericVariance variance)
{
    private readonly MetadataReader mdReader = unit.Reader;

    /// <summary>The labels of default interface methods that fill a slot.</summary>
    public readonly HashSet<string> Defaults = new(StringComparer.Ordinal);
    /// <summary>The slots of a type's interfaces that nothing fills.</summary>
    public readonly Dictionary<TypeDefinitionHandle, List<int>> Unfilled = new();
    private readonly Dictionary<string, TypeDefinitionHandle> ifaceByKey = new(StringComparer.Ordinal);

    // Implicit interface implementations: every interface slot ("name|iface",
    // see SlotNames.SlotName / InterfaceSlotName) of an interface a type
    // implements gets that type's implementation, found the way the CLR's
    // interface map finds it: from the most derived type that lists the
    // interface itself (its InterfaceImpl rows) upwards, the first type with
    // either an explicit implementation (MethodImpl) or a virtual method
    // really named so (UnitMethods.OwnNamedVirtuals - never another interface's
    // explicit body). A named method that is not sealed may be overridden
    // further down: the most derived override (the nearest same-name method
    // from the type itself upwards) is what the slot gets. Reads only the
    // MethodImpl / named tables, never this pass's own results, so the order
    // in which types are visited does not matter.
    public void ResolveImplicit()
    {
        foreach (var h in mdReader.TypeDefinitions)
            if (types.IsInterface.TryGetValue(h, out var isI) && isI && om.Names.InterfaceKey(h) is string ik0)
                ifaceByKey[ik0] = h;

        foreach (var typeHandle in mdReader.TypeDefinitions)
        {
            if (types.IsInterface.TryGetValue(typeHandle, out var selfIface) && selfIface)
                continue;
            var chain = new List<TypeDefinitionHandle>();
            for (TypeDefinitionHandle? cur = typeHandle; cur.HasValue; cur = types.BaseOf.TryGetValue(cur.Value, out var bh) ? bh : null)
                chain.Add(cur.Value);
            var direct = chain.Select(t => om.Names.DirectInterfacesOf(t).ToHashSet(StringComparer.Ordinal)).ToList();
            if (direct.All(d => d.Count == 0))
                continue;
            foreach (var (slotName, slotPc) in methods.Slots.Keys.ToList())
            {
                int bar = slotName.IndexOf('|');
                if (bar < 0)
                    continue;
                string iface = slotName.Substring(bar + 1);
                int d0 = direct.FindIndex(d => d.Contains(iface));
                if (d0 < 0)
                    continue;
                string? impl = ResolveIfaceImpl(chain, d0, (slotName, slotPc)) ?? DefaultIfaceImpl(chain, (slotName, slotPc), iface);
                if (impl == null)
                {
                    if (!Unfilled.TryGetValue(typeHandle, out var un))
                        Unfilled[typeHandle] = un = new List<int>();
                    un.Add(methods.Slots[(slotName, slotPc)]);
                    continue;
                }
                if (!methods.OwnVirtuals.TryGetValue(typeHandle, out var mine))
                    methods.OwnVirtuals[typeHandle] = mine = new Dictionary<(string, int), string>();
                mine[(slotName, slotPc)] = impl;
            }
        }
    }

    // from chain[d0] (the most derived type listing the interface) upwards:
    // the first explicit body (MethodImpl) or virtual method really named so;
    // a named method that is not sealed: the most derived override.
    private string? ResolveIfaceImpl(List<TypeDefinitionHandle> chain, int d0, (string Name, int ParamCount) slot)
    {
        string plain = slot.Name.Substring(0, slot.Name.IndexOf('|'));
        for (int i = d0; i < chain.Count; i++)
        {
            if (methods.ExplicitImpls.TryGetValue(chain[i], out var ex) && ex.TryGetValue(slot, out var exLabel))
                return exLabel;
            if (methods.OwnNamedVirtuals.TryGetValue(chain[i], out var nm) && nm.TryGetValue((plain, slot.ParamCount), out var nmLabel))
            {
                if (!methods.FinalLabels.Contains(nmLabel))
                    for (int j = 0; j < i; j++)
                        if (methods.OwnNamedVirtuals.TryGetValue(chain[j], out var nj) && nj.TryGetValue((plain, slot.ParamCount), out var njLabel))
                            return njLabel;     // the most derived override
                return nmLabel;
            }
            if (methods.AbstractSlots.Contains((chain[i], (plain, slot.ParamCount))))
            {
                for (int j = 0; j < i; j++)
                    if (methods.OwnNamedVirtuals.TryGetValue(chain[j], out var nj) && nj.TryGetValue((plain, slot.ParamCount), out var njLabel))
                        return njLabel;
                return null;                    // an abstract class: no object has its table
            }
        }
        return null;
    }

    // A default interface method (C# roadmap 4.4, ECMA II.12.2): no class of
    // the chain has the method, so it is the interface's own body, or that of
    // an interface that overrides it (`void IA.M() { }` in IB : IA) - the most
    // derived of those the type implements. Its `this` is the object, a value
    // type's box too (Defaults: no unboxing thunk). Two that are
    // unrelated are an error of the C# compiler (the diamond, CS8705).
    private string? DefaultIfaceImpl(List<TypeDefinitionHandle> chain, (string Name, int ParamCount) slot, string iface)
    {
        TypeDefinitionHandle best = default;
        string? label = null;
        var seen = new HashSet<TypeDefinitionHandle>();
        foreach (var t in chain)
            foreach (string key in om.Names.DirectInterfacesOf(t))
            {
                if (!ifaceByKey.TryGetValue(key, out var ih) || !seen.Add(ih))
                    continue;
                string? l = methods.ExplicitImpls.TryGetValue(ih, out var ex) && ex.TryGetValue(slot, out var el) ? el
                    : key == iface && methods.OwnVirtuals.TryGetValue(ih, out var ov) && ov.TryGetValue(slot, out var ol) ? ol : null;
                if (l != null && (label == null || om.Names.DirectInterfacesOf(ih).Contains(om.Names.InterfaceKey(best)!)))
                    (best, label) = (ih, l);
            }
        if (label != null)
            Defaults.Add(label);
        return label;
    }

    // Generic variance (C# roadmap 2.4; ECMA II.9.11, I.8.7.1):
    // `IProduce<Animal> p = new DogMaker()` (DogMaker : IProduce<Dog>, `out T`)
    // is a plain reference conversion - no cast in the IL - and the call
    // then dispatches through the IProduce<Animal> slot, which DogMaker never
    // named: every closed interface is known here, so a type gets each
    // variant interface slot it converts to filled with its implementation
    // of the corresponding slot of the instantiation it does implement (own
    // interfaces: the same method position; corlib ones - IEnumerable<out T>,
    // IComparer<in T>, ...: the slot's open form "CompareTo(!0)" with that
    // instantiation's arguments). Its descriptor lists the closed own
    // interfaces it converts to (isinst). A covariant argument converts by a
    // reference conversion (identity, a base class, an implemented
    // interface, Object, a variant interface in turn), a contravariant one the
    // other way round; a value-type argument only by identity.
    public void ResolveVariant()
    {
        var variantSlots = methods.Slots.Keys
            .Where(k => k.Name.Contains('|'))
            .Select(k => (Key: k, Iface: variance.InterfaceNameOf(k.Name.Substring(k.Name.IndexOf('|') + 1))))
            .Where(x => variance.Of(x.Iface) != null)
            .ToList();
        var variantIfaceTypes = variance.Definitions.Keys.Where(h => types.IsInterface.TryGetValue(h, out var vi) && vi).ToList();
        var variantSpecs = variance.SpecByKey.Values.Select(sh => (Spec: sh, Name: om.Names.TypeNameOf(sh))).Where(x => variance.Of(x.Name) != null).ToList();
        var variantIfacesOf = new Dictionary<TypeDefinitionHandle, List<string>>();
        if (variantSlots.Count > 0 || variantIfaceTypes.Count > 0 || variantSpecs.Count > 0)
            foreach (var typeHandle in mdReader.TypeDefinitions)
            {
                if (types.IsInterface.TryGetValue(typeHandle, out var selfIface2) && selfIface2)
                    continue;
                var chain = new List<TypeDefinitionHandle>();
                for (TypeDefinitionHandle? cur = typeHandle; cur.HasValue; cur = types.BaseOf.TryGetValue(cur.Value, out var bh) ? bh : null)
                    chain.Add(cur.Value);
                // every interface the type implements: (name, slot key, chain index)
                var mineIfaces = new List<(string Name, string Key, int Level)>();
                for (int lv = 0; lv < chain.Count; lv++)
                    foreach (var ih in mdReader.GetTypeDefinition(chain[lv]).GetInterfaceImplementations())
                    {
                        var ifh = mdReader.GetInterfaceImplementation(ih).Interface;
                        if (om.Names.InterfaceKey(ifh) is string ik)
                            mineIfaces.Add((om.Names.TypeNameOf(ifh), ik, lv));
                    }
                if (mineIfaces.Count == 0)
                    continue;
                var names = mineIfaces.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
                foreach (var vt in variantIfaceTypes)
                {
                    string vn = om.Names.TypeNameOf(vt);
                    if (!names.Contains(vn) && mineIfaces.Any(m => variance.Converts(m.Name, vn, 0)))
                    {
                        if (!variantIfacesOf.TryGetValue(typeHandle, out var vl))
                            variantIfacesOf[typeHandle] = vl = new List<string>();
                        vl.Add(om.DescriptorOf(vt));
                    }
                }
                // corlib variant interface instantiations (IEnumerable<Animal> for
                // a List<Dog>): their own descriptors (ObjectModel.GenericInterfaceDescriptor)
                foreach (var vs in variantSpecs)
                    if (!names.Contains(vs.Name) && mineIfaces.Any(m => variance.Converts(m.Name, vs.Name, 0)) && om.GenericInterfaceDescriptor(vs.Spec) is string gd)
                    {
                        if (!variantIfacesOf.TryGetValue(typeHandle, out var vl))
                            variantIfacesOf[typeHandle] = vl = new List<string>();
                        vl.Add(gd);
                    }
                foreach (var (slotKey, yName) in variantSlots)
                {
                    if (names.Contains(yName))
                        continue;   // implemented itself: the implicit pass above
                    foreach (var x in mineIfaces)
                    {
                        if (!variance.Converts(x.Name, yName, 0))
                            continue;
                        (string Name, int ParamCount)? keyX = null;
                        if (variance.TypeByName.TryGetValue(yName, out var yh) && variance.TypeByName.TryGetValue(x.Name, out var xh))
                        {
                            int idx = methods.InterfaceSlotsOf.TryGetValue(yh, out var ys) ? ys.IndexOf(slotKey) : -1;
                            if (idx >= 0 && methods.InterfaceSlotsOf.TryGetValue(xh, out var xs) && idx < xs.Count)
                                keyX = xs[idx];
                        }
                        else if (om.Names.SlotOpenName(slotKey.Name) is string open && variance.Of(x.Name) is { } xv)
                        {
                            string plainX = Regex.Replace(open, @"(?<!!)!(\d+)",
                                mt => int.Parse(mt.Groups[1].Value) < xv.Args.Length ? xv.Args[int.Parse(mt.Groups[1].Value)] : mt.Value);
                            keyX = (plainX + "|" + x.Key, slotKey.ParamCount);
                        }
                        if (keyX == null)
                            continue;
                        if (!methods.OwnVirtuals.TryGetValue(typeHandle, out var mineV))
                            methods.OwnVirtuals[typeHandle] = mineV = new Dictionary<(string, int), string>();
                        string? impl = mineV.TryGetValue(keyX.Value, out var known) ? known : ResolveIfaceImpl(chain, x.Level, keyX.Value);
                        if (impl == null)
                            continue;
                        mineV[slotKey] = impl;
                        break;
                    }
                }
            }
        om.VariantInterfacesOf = t => variantIfacesOf.TryGetValue(t, out var l) ? l : Enumerable.Empty<string>();
    }

    // Interfaces of corlib types and arrays (C# roadmap 4.1.2, BclInterfaces.cs)
    public void ResolveCorlibInterfaces()
    {
        var specNames = variance.SpecByKey.Values.Select(sh => (Spec: sh, Name: om.Names.TypeNameOf(sh))).ToList();
        if (bcl.HasTypes)
            om.ExternalInterfacesOf = full =>
            {
                var l = BclInterfaces.PlainInterfacesOf(full).Where(n => bcl.TypeImplements(full, n))
                    .Select(n => ObjectModel.Weak + om.External(n.Substring(0, n.LastIndexOf('.')), n.Substring(n.LastIndexOf('.') + 1))).ToList();
                foreach (var (spec, name) in specNames)
                    if (bcl.TypeImplements(full, name) && om.GenericInterfaceDescriptor(spec) is string gd)
                        l.Add(ObjectModel.Weak + gd);
                return l.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            };
        if (bcl.HasArrays)
        {
            var nameOfDesc = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var th in mdReader.TypeDefinitions)
                nameOfDesc.TryAdd(om.DescriptorOf(th), om.Names.TypeNameOf(th));
            string NameOf(ObjectModel.ArrayElem e)
            {
                if (nameOfDesc.TryGetValue(e.Desc, out var n))
                    return n;
                if (e.Desc.StartsWith("m12_arrt_", StringComparison.Ordinal) && om.ElementOf(e.Desc) is { } inner)
                    return NameOf(inner) + "[" + new string(',', inner.Rank - 1) + "]";
                return om.ExternalFullName(e.Desc);
            }
            var arraySpecs = new List<(string Label, ObjectModel.ArrayElem Arg)>();
            foreach (var (spec, name) in specNames)
                if (BclInterfaces.ArrayInterfaceArg(name) != null && om.SingleArgOf(spec) is { } arg && om.GenericInterfaceDescriptor(spec) is string gd)
                    arraySpecs.Add((gd, arg));
            om.ArrayInterfacesOf = e =>
            {
                var l = new[] { "IEnumerable", "ICollection", "IList" }.Select(n => ObjectModel.Weak + om.External("System.Collections", n)).ToList();
                foreach (var (label, arg) in e.Rank > 1 ? new() : arraySpecs)       // T[,] has none of the generic ones
                    if (e.Desc == arg.Desc || (e.IsValue ? arg.IsValue && e.Reduced == arg.Reduced
                            : !arg.IsValue && variance.ReferenceConverts(NameOf(e), NameOf(arg), 0)))
                        l.Add(ObjectModel.Weak + label);
                return l.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            };
        }
    }
}
