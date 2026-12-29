using System.Text;
using M12.AOT.IL;

namespace M12.AOT.CodeGen;

/// <summary>
/// Centralizes this compiler's NASM label-naming convention - previously three
/// independent call sites in UnitMethods, TypeLayouts and TypeDescriptors (methods/ctors, static fields, vtables)
/// each built "m12_{shortTypeName}_..." directly, using only ECMA-335's Name
/// property (never Namespace) and no parameter-type info at all. Two types with
/// the same short name in different namespaces, or two overloads of the same
/// method/constructor, would silently produce the identical label - undetected
/// until now because every type in this codebase happens to live in one flat
/// namespace per project and no overloading is used yet (see
/// docs/EN/CompilerArchitecture.md's symbol-mangling entry for the full writeup).
/// </summary>
public static class SymbolMangler
{
    public const string Prefix = "m12"; // one place to change if this ever targets something else

    private static string Ns(string ns) => string.IsNullOrEmpty(ns) ? "" : ns.Replace('.', '_') + "_";

    /// <summary>A metadata name as a NASM/ELF-safe symbol part: compiler-generated
    /// names (lambdas `<Main>b__0_0`, closures `<>c__DisplayClass0_0`, the
    /// `<PrivateImplementationDetails>` class) contain `<` `>` `=` `-` and the
    /// like - `<` becomes "lt_", `>` "_gt", anything else unsafe `_`.</summary>
    public static string Clean(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length + 8);
        foreach (char c in name)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '_' || c == '.')
                sb.Append(c);
            else if (c == '<')
                sb.Append("lt_");
            else if (c == '>')
                sb.Append("_gt");
            else
                sb.Append('_');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Resolves each type's own label-facing name - the short name alone if no
    /// OTHER type in the assembly shares it, namespace-prefixed only for the
    /// specific types that actually collide. This is the same collision-only
    /// philosophy already applied to method/ctor overloads (ResolveCollisions
    /// below), extended to cover type-name collisions too: a type whose short
    /// name is already unique - true for every type in this codebase today -
    /// keeps EXACTLY its pre-mangling label shape. That's not just cosmetic:
    /// hand-written boot assembly (init.asm) and the build script hardcode a
    /// number of these exact unqualified names as ELF entry points and
    /// extern/call targets (m12_Kernel_Init, m12_Shell_Main, m12_Init_Main,
    /// and 9 more - see docs/EN/CompilerArchitecture.md) - unconditionally
    /// namespace-qualifying every label, even ones with no collision at all,
    /// broke every one of those hardcoded contracts. Only ever add the
    /// namespace segment where a real collision makes it necessary.
    /// </summary>
    public static Dictionary<TKey, string> ResolveTypeNames<TKey>(
        Dictionary<TKey, (string Namespace, string ShortName)> types) where TKey : notnull
    {
        var byShortName = new Dictionary<string, List<TKey>>();
        foreach (var (key, info) in types)
        {
            if (!byShortName.TryGetValue(info.ShortName, out var list))
                byShortName[info.ShortName] = list = new List<TKey>();
            list.Add(key);
        }

        var result = new Dictionary<TKey, string>();
        foreach (var (key, info) in types)
        {
            result[key] = Clean(byShortName[info.ShortName].Count == 1
                ? info.ShortName
                : $"{Ns(info.Namespace)}{info.ShortName}");
        }
        return result;
    }

    public static string MethodBase(string qualifiedTypeName, string methodName) =>
        methodName == ".ctor" ? $"{Prefix}_{qualifiedTypeName}_ctor"
        : methodName == ".cctor" ? $"{Prefix}_{qualifiedTypeName}_cctor"
        : $"{Prefix}_{qualifiedTypeName}_{Clean(methodName)}";

    public static string StaticField(string qualifiedTypeName, string fieldName) =>
        $"{Prefix}_sfld_{qualifiedTypeName}_{Clean(fieldName)}";

    public static string VTable(string qualifiedTypeName) =>
        $"{Prefix}_vtable_{qualifiedTypeName}";

    /// <summary>
    /// Coarse parameter-type shorthand for disambiguation ONLY - as precise as
    /// this compiler's own type tracking (GcRefKind + Wide), not full CLR type
    /// fidelity (e.g. int and uint both show as "i4"). That's fine: this is a
    /// tiebreaker, not a full mangling scheme, and ResolveCollisions below falls
    /// back to the method's own metadata token (guaranteed unique) on the rare
    /// case two overloads still look identical under this shorthand.
    /// </summary>
    public static string SignatureShorthand(GcRefKind[] kinds, bool[] widths, int startIndex)
    {
        if (startIndex >= kinds.Length)
            return "v";
        var sb = new System.Text.StringBuilder();
        for (int i = startIndex; i < kinds.Length; i++)
            sb.Append(kinds[i] switch
            {
                GcRefKind.Object => "o",
                GcRefKind.Array => "a",
                _ => widths[i] ? "i8" : "i4",
            });
        return sb.ToString();
    }

    /// <summary>
    /// Takes every method/ctor's BASE label (namespace+type+method-qualified,
    /// no signature) and returns the final label to actually use - unchanged
    /// for the overwhelming majority (no collision), disambiguated only for
    /// the specific tokens that share a base label with another token.
    /// `shorthandFor` is called lazily, only for tokens that need it.
    /// </summary>
    public static Dictionary<int, string> ResolveCollisions(
        Dictionary<int, string> baseLabelByToken, Func<int, string> shorthandFor)
    {
        var byBase = new Dictionary<string, List<int>>();
        foreach (var (token, label) in baseLabelByToken)
        {
            if (!byBase.TryGetValue(label, out var list))
                byBase[label] = list = new List<int>();
            list.Add(token);
        }

        var result = new Dictionary<int, string>();
        foreach (var (baseLabel, tokens) in byBase)
        {
            if (tokens.Count == 1)
            {
                result[tokens[0]] = baseLabel;
                continue;
            }
            tokens.Sort(); // deterministic output regardless of dictionary enumeration order
            var seen = new HashSet<string>();
            foreach (var token in tokens)
            {
                string candidate = $"{baseLabel}_{shorthandFor(token)}";
                if (!seen.Add(candidate))
                    candidate = $"{baseLabel}_{token:x8}";
                result[token] = candidate;
            }
        }
        return result;
    }

    /// <summary>`s` with every character a label cannot have as `_`.</summary>
    public static string Sanitize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        return sb.ToString();
    }
}
