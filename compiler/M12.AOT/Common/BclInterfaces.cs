using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace M12.AOT;

/// <summary>
/// The interfaces corlib's own types have (C# roadmap 4.1.2): System.String and
/// the primitives (IComparable, IComparable&lt;self&gt;, IEquatable&lt;self&gt;,
/// IFormattable; a string is also an IEnumerable&lt;char&gt;) and arrays
/// (IEnumerable, ICollection, IList and their generic forms). Their methods are
/// static C# methods of M12.CoreLib whose first parameter is `this`:
/// CorlibX for System.X (by reference for a value type), Bcl.SzArray&lt;T&gt; and
/// Bcl.SzArrayObject for arrays. A method is found by name and parameter types;
/// where two interfaces have methods that differ in the return type only
/// (GetEnumerator), its name is Interface_Method ("IEnumerable1_GetEnumerator"
/// for IEnumerable&lt;T&gt;). A unit without them (the kernel, the EFI loader) has
/// none of this.
/// </summary>
public sealed class BclInterfaces
{
    /// <summary>The corlib types with an interface table.</summary>
    public static readonly string[] Types =
    {
        "System.String", "System.Boolean", "System.Char", "System.SByte", "System.Byte", "System.Int16", "System.UInt16", "System.Int32",
        "System.UInt32", "System.Int64", "System.UInt64", "System.IntPtr", "System.UIntPtr", "System.Single", "System.Double",
    };

    private readonly MetadataReader _md;
    private readonly ObjectModel _om;
    // corlib type name / array element type name -> its methods: (name, "(types)", token)
    private readonly Dictionary<string, List<(string Name, string Suffix, int Token)>> _methods = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Name, string Suffix, int Token)>> _array = new(StringComparer.Ordinal);
    private readonly List<(string Name, string Suffix, int Token)> _arrayObject = new();

    /// <summary>The unit has M12.CoreLib.Bcl's CorlibX classes / SzArray.</summary>
    public bool HasTypes { get; }
    public bool HasArrays { get; }

    public BclInterfaces(MetadataReader md, ObjectModel om)
    {
        _md = md;
        _om = om;
        foreach (var th in md.TypeDefinitions)
        {
            var td = md.GetTypeDefinition(th);
            string ns = md.GetString(td.Namespace), name = md.GetString(td.Name);
            if (ns != "M12.CoreLib" && ns != "M12.CoreLib.Bcl")
                continue;
            if (name.StartsWith("Corlib", StringComparison.Ordinal))
            {
                HasTypes |= ns == "M12.CoreLib.Bcl" && name == "CorlibString";
                Add(_methods, "System." + name.Substring(6), td);
            }
            else if (name == "SzArrayObject")
            {
                HasArrays = true;
                foreach (var mh in td.GetMethods())
                    _arrayObject.Add((md.GetString(md.GetMethodDefinition(mh).Name), om.Names.SlotSuffix(mh), MetadataTokens.GetToken(mh)));
            }
            else if (name.StartsWith("SzArray`1[", StringComparison.Ordinal)
                && Generics.GenericInstantiator.LastClosedArgs.TryGetValue(MetadataTokens.GetToken(th), out var args) && args.Length == 1)
                Add(_array, om.Names.TypeNameOf(MetadataTokens.EntityHandle(args[0])), td);
        }
    }

    private void Add(Dictionary<string, List<(string, string, int)>> to, string key, TypeDefinition td)
    {
        if (!to.TryGetValue(key, out var l))
            to[key] = l = new List<(string, string, int)>();
        foreach (var mh in td.GetMethods())
            if (_md.GetMethodDefinition(mh).GetGenericParameters().Count == 0)
                l.Add((_md.GetString(_md.GetMethodDefinition(mh).Name), _om.Names.SlotSuffix(mh), MetadataTokens.GetToken(mh)));
    }

    /// <summary>X of IEnumerable&lt;X&gt; and the other generic interfaces an array has; null for any other name.</summary>
    public static string? ArrayInterfaceArg(string iface)
    {
        const string p = "System.Collections.Generic.";
        int lt = iface.IndexOf('<');
        if (lt < 0 || !iface.EndsWith('>') || !iface.StartsWith(p, StringComparison.Ordinal))
            return null;
        return iface.Substring(p.Length, lt - p.Length) is "IEnumerable`1" or "ICollection`1" or "IList`1" or "IReadOnlyCollection`1" or "IReadOnlyList`1"
            ? iface.Substring(lt + 1, iface.Length - lt - 2) : null;
    }

    public static IEnumerable<string> PlainInterfacesOf(string type) => type == "System.String"
        ? new[] { "System.IComparable", "System.Collections.IEnumerable" } : new[] { "System.IComparable", "System.IFormattable" };

    /// <summary>The corlib type implements the interface (names as SlotNames.TypeNameOf).</summary>
    public bool TypeImplements(string type, string iface)
    {
        if (!HasTypes || !_methods.ContainsKey(type) || Array.IndexOf(Types, type) < 0)
            return false;
        if (iface == "System.IComparable" || iface == "System.IComparable`1<" + type + ">" || iface == "System.IEquatable`1<" + type + ">")
            return true;
        if (type == "System.String")
            return iface is "System.Collections.IEnumerable" or "System.Collections.Generic.IEnumerable`1<System.Char>";
        // (an enum type's: CorlibEnum's methods take the box, a System.Enum)
        return iface == "System.IFormattable" && type != "System.Boolean";
    }

    /// <summary>Some corlib type or array implements the interface: a call
    /// through it gets a slot although no type of the unit does.</summary>
    public bool Implemented(string iface)
    {
        if (HasArrays && (iface is "System.Collections.IEnumerable" or "System.Collections.ICollection" or "System.Collections.IList" || ArrayInterfaceArg(iface) != null))
            return true;
        return HasTypes && Types.Any(t => TypeImplements(t, iface));
    }

    private static string? Find(List<(string Name, string Suffix, int Token)> l, string self, string iface, string slot, Func<int, string> label)
    {
        int paren = slot.IndexOf('(');
        string name = paren < 0 ? slot : slot.Substring(0, paren);
        string want = paren < 0 ? "(" + self + ")" : "(" + self + "," + slot.Substring(paren + 1);
        string shortIface = iface;
        int lt = shortIface.IndexOf('<');
        if (lt >= 0)
            shortIface = shortIface.Substring(0, lt);
        shortIface = shortIface.Substring(shortIface.LastIndexOf('.') + 1).Replace("`", "");
        foreach (string n in new[] { shortIface + "_" + name, "Instance" + name, name })
            foreach (var m in l)
                if (m.Name == n && m.Suffix == want)
                    return label(m.Token);
        return null;
    }

    /// <summary>The method that implements an interface slot ("CompareTo(System.Int32)")
    /// of the interface for a corlib type; "" = any interface.</summary>
    public string? MethodFor(string type, string iface, string slot, Func<int, string> label)
    {
        string? r = _methods.TryGetValue(type, out var l) ? Find(l, type is "System.String" or "System.Enum" or "System.Exception" ? type : type + "&", iface, slot, label) : null;
        // int.Equals(int): the runtime compares the bytes
        if (r == null && type != "System.String" && type is not ("System.Single" or "System.Double" or "System.Enum") && slot == "Equals(" + type + ")")
            return "m12_rt_eq" + type switch
            {
                "System.Boolean" or "System.SByte" or "System.Byte" => 1,
                "System.Char" or "System.Int16" or "System.UInt16" => 2,
                "System.Int32" or "System.UInt32" => 4,
                _ => 8,
            };
        return r;
    }

    /// <summary>What a call of the interface's slot does when `this` is an array; null = nothing (no array is one).</summary>
    public string? ArrayMethodFor(string iface, string slot, Func<int, string> label)
    {
        if (iface is "System.Collections.IEnumerable" or "System.Collections.ICollection" or "System.Collections.IList")
            return HasArrays ? Find(_arrayObject, "System.Array", iface, slot, label) : null;
        return ArrayInterfaceArg(iface) is string x && _array.TryGetValue(x, out var l) ? Find(l, x + "[]", iface, slot, label) : null;
    }
}
