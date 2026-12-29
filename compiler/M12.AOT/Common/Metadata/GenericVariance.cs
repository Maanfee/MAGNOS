using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.Compilation;
using M12.AOT.IL;

namespace M12.AOT.Metadata;

/// <summary>
/// Generic variance (C# roadmap 2.4; ECMA II.9.11, I.8.7.1): which closed
/// interface and delegate types convert to which others, by their names. Used
/// by step 2.5, which creates a slot for a variant corlib interface
/// instantiation no type implements itself (IEnumerable&lt;Animal&gt; over a
/// List&lt;Dog&gt;), and by InterfaceImplementations.
/// </summary>
internal sealed class GenericVariance(CompilationUnit unit, UnitTypes types, ObjectModel om, BclInterfaces bcl)
{
    private readonly MetadataReader mdReader = unit.Reader;

    /// <summary>The unit's own closed variant types.</summary>
    public readonly Dictionary<TypeDefinitionHandle, (int Def, byte[] Variance, string[] Args)> Definitions = new();
    public readonly Dictionary<string, TypeDefinitionHandle> TypeByName = new(StringComparer.Ordinal);
    /// <summary>The closed corlib interfaces the unit names, by SlotNames.GenericInterfaceKey.</summary>
    public readonly Dictionary<string, TypeSpecificationHandle> SpecByKey = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, byte[]> corlibVariance = new(StringComparer.Ordinal)
    {
        ["System.Collections.Generic.IEnumerable`1"] = new byte[] { 1 },
        ["System.Collections.Generic.IEnumerator`1"] = new byte[] { 1 },
        ["System.Collections.Generic.IReadOnlyCollection`1"] = new byte[] { 1 },
        ["System.Collections.Generic.IReadOnlyList`1"] = new byte[] { 1 },
        ["System.Collections.Generic.IComparer`1"] = new byte[] { 2 },
        ["System.Collections.Generic.IEqualityComparer`1"] = new byte[] { 2 },
        ["System.IComparable`1"] = new byte[] { 2 },
        ["System.IObservable`1"] = new byte[] { 1 },
        ["System.IObserver`1"] = new byte[] { 2 },
        ["System.Linq.IGrouping`2"] = new byte[] { 1, 1 },
    };

    public void Collect()
    {
        foreach (var (vtok, vi) in unit.VariantTypes)
            Definitions[MetadataTokens.TypeDefinitionHandle(vtok)] = (vi.Def, vi.Variance, vi.Args.Select(a => om.Names.TypeNameOf(MetadataTokens.EntityHandle(a))).ToArray());
        foreach (var th in mdReader.TypeDefinitions)
            TypeByName.TryAdd(om.Names.TypeNameOf(th), th);
        for (int row = 1; row <= mdReader.GetTableRowCount(TableIndex.TypeSpec); row++)
        {
            var tsh = MetadataTokens.TypeSpecificationHandle(row);
            if (mdReader.GetBlobReader(mdReader.GetTypeSpecification(tsh).Signature).ReadByte() == 0x15)
                SpecByKey.TryAdd(om.Names.GenericInterfaceKey(tsh), tsh);
        }
        om.Names.IsVariantInterfaceKey = key => Of(InterfaceNameOf(key)) != null || bcl.Implemented(InterfaceNameOf(key));
    }

    // "Def`n<A,B[x,y],C<d>>" -> its arguments, split at top-level commas
    private static List<string> SplitTypeArgs(string s)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '<' or '[') depth++;
            else if (c is '>' or ']') depth--;
            else if (c == ',' && depth == 0)
            {
                parts.Add(s.Substring(start, i - start));
                start = i + 1;
            }
        }
        parts.Add(s.Substring(start));
        return parts;
    }
    public (string Def, byte[] Variance, string[] Args)? Of(string name)
    {
        if (TypeByName.TryGetValue(name, out var vh))
            return Definitions.TryGetValue(vh, out var vd) ? ("def:" + vd.Def, vd.Variance, vd.Args) : null;
        int lt = name.IndexOf('<');
        if (lt < 0 || !name.EndsWith('>') || !corlibVariance.TryGetValue(name.Substring(0, lt), out var cv))
            return null;
        var args = SplitTypeArgs(name.Substring(lt + 1, name.Length - lt - 2));
        return args.Count == cv.Length ? (name.Substring(0, lt), cv, args.ToArray()) : null;
    }
    public bool Converts(string a, string b, int depth)
    {
        if (a == b)
            return true;
        if (depth > 8 || Of(a) is not { } va || Of(b) is not { } vb || va.Def != vb.Def)
            return false;
        for (int k = 0; k < va.Args.Length; k++)
        {
            string x = va.Args[k], y = vb.Args[k];
            if (x == y || (va.Variance[k] == 1 && ReferenceConverts(x, y, depth + 1)) || (va.Variance[k] == 2 && ReferenceConverts(y, x, depth + 1)))
                continue;
            return false;
        }
        return true;
    }
    // a reference conversion from -> to (ECMA I.8.7.1 "compatible-with" for
    // reference types); false for any value type except by identity
    public bool ReferenceConverts(string from, string to, int depth)
    {
        if (from == to)
            return true;
        if (depth > 8)
            return false;
        if (TypeByName.TryGetValue(from, out var fh))
        {
            if ((types.IsStruct.TryGetValue(fh, out var fst) && fst) || EnumTypes.Underlying.ContainsKey(fh))
                return false;
            if (to == "System.Object")
                return true;
            for (TypeDefinitionHandle? cur = fh; cur.HasValue; cur = types.BaseOf.TryGetValue(cur.Value, out var bh) ? bh : null)
            {
                if (cur.Value != fh && om.Names.TypeNameOf(cur.Value) == to)
                    return true;
                foreach (var ih in mdReader.GetTypeDefinition(cur.Value).GetInterfaceImplementations())
                {
                    string iname = om.Names.TypeNameOf(mdReader.GetInterfaceImplementation(ih).Interface);
                    if (iname == to || Converts(iname, to, depth + 1))
                        return true;
                }
            }
            return Converts(from, to, depth + 1);
        }
        if (from.EndsWith("[]"))   // array covariance: Dog[] -> Animal[] (reference elements)
            return to is "System.Object" or "System.Array" or "System.Collections.IEnumerable" or "System.Collections.ICollection" or "System.Collections.IList"
                || (BclInterfaces.ArrayInterfaceArg(to) is string ta && ReferenceConverts(from.Substring(0, from.Length - 2), ta, depth + 1))
                || (to.EndsWith("[]") && ReferenceConverts(from.Substring(0, from.Length - 2), to.Substring(0, to.Length - 2), depth + 1));
        if (from == "System.String")
            return to == "System.Object" || bcl.TypeImplements("System.String", to);
        // what the corlib interfaces derive from
        if (from.StartsWith("System.Collections.Generic.I", StringComparison.Ordinal) && to == "System.Collections.IEnumerable")
            return !from.Contains(".IEqualityComparer`1") && !from.Contains(".IComparer`1");
        if (BclInterfaces.ArrayInterfaceArg(from) is string fa && !from.StartsWith("System.Collections.Generic.IEnumerable`1", StringComparison.Ordinal)
            && BclInterfaces.ArrayInterfaceArg(to) is string tb && to.StartsWith("System.Collections.Generic.IEnumerable`1", StringComparison.Ordinal))
            return fa == tb || ReferenceConverts(fa, tb, depth + 1);
        if (Of(from) != null)
            return to == "System.Object" || Converts(from, to, depth + 1);
        return false;
    }

    public string InterfaceNameOf(string key) => SpecByKey.TryGetValue(key, out var sh) ? om.Names.TypeNameOf(sh) : key;
}
