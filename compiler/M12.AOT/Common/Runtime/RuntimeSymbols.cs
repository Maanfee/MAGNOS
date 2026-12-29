using M12.AOT.Output;

namespace M12.AOT.Runtime;

/// <summary>
/// The runtime names (m12_rt_*, m12_ex_*, ...) generated code may refer to.
/// The compiler's own generators say themselves what they define; this table
/// is the rest: what the host, the collector and the linker script must define.
/// A name nobody has, or one that leads to a capability the unit's runtime does
/// not have - itself, or through the routines it calls - is an error of the
/// compiler, not of the linker: at the method that uses it (Require), and once
/// more for the whole unit (RequireUnit), since a type's table names routines too.
/// </summary>
public sealed class RuntimeSymbols
{
    /// <summary>By whom a name is defined, and with which capability only (null: always).</summary>
    public static readonly IReadOnlyDictionary<string, (string Definer, RuntimeCapability? Needs)> External = Table();

    private static Dictionary<string, (string, RuntimeCapability?)> Table()
    {
        var t = new Dictionary<string, (string, RuntimeCapability?)>(StringComparer.Ordinal);
        void Add(string definer, RuntimeCapability? needs, params string[] names)
        {
            foreach (string n in names)
                t.Add(n, (definer, needs));
        }
        const string host = "the host (runtime.asm, user_sys.asm)", gc = "lib/M12.GC", script = "the linker script";
        Add(host, RuntimeCapability.Exceptions, "m12_rt_unhandled_exception", "m12_rt_null_fail", "m12_rt_bounds_fail");
        Add(host, RuntimeCapability.Allocation, "m12_rt_array_size_fail");
        Add(host, RuntimeCapability.Threads, "m12_rt_gc_lock", "m12_rt_gc_unlock", "m12_sys_futex_wait", "m12_sys_futex_wake",
            "m12_rt_tcb", "m12_rt_thread_create", "m12_rt_thread_forget", "m12_rt_tls_base", "m12_rt_tls_size", "m12_rt_foreground_word",
            "m12_rt_identity", "m12_rt_sync_slot", "m12_rt_sync_base", "m12_rt_initial_stack");
        Add(host, RuntimeCapability.HardwareFaults, "m12_sys_ex_handler");
        Add(gc, RuntimeCapability.Allocation, "m12_rt_alloc", $"m12_gc_abi_{M12.Abi.GcABI.GC_ABI_VERSION}");
        // the layout "no references" is with the unit's other layouts (GcMetadataGenerator)
        Add("the unit's GC data", RuntimeCapability.Allocation, "m12_gcl_none");
        Add(script, null, OutputSections.ArrayTypesStart, OutputSections.ArrayTypesEnd, OutputSections.TypesStart, OutputSections.TypesEnd);
        Add(script, RuntimeCapability.Reflection, OutputSections.ReflectionIndexStart, OutputSections.ReflectionIndexEnd);
        return t;
    }

    private readonly RuntimeProfile _profile;
    // a generated label -> what its section needs, read from the text itself (RuntimeText.Sections)
    private readonly Dictionary<string, SortedSet<string>> _generated = new(StringComparer.Ordinal);
    // the names Require has followed to their end
    private readonly HashSet<string> _complete = new(StringComparer.Ordinal);

    public RuntimeSymbols(RuntimeProfile profile, IEnumerable<(List<string> Defined, SortedSet<string> Needs)> generated)
    {
        _profile = profile;
        foreach (var (defined, needs) in generated)
            foreach (string label in defined)
                _generated.Add(label, needs);
    }

    /// <summary>A method's code refers to `name`. Names that are not the
    /// runtime's (methods, types, statics, the program's own assembly) pass.</summary>
    public void Require(string name)
    {
        if (IsRuntimeName(name) && !_complete.Contains(name))
            _complete.UnionWith(Follow(new[] { name }, null));
    }

    /// <summary>
    /// Every method is compiled and every type's table written: what the unit's
    /// methods reach, through all of its pieces, exists and its runtime has it.
    /// A piece no method reaches is not linked and may name anything. Returns
    /// whether the unit needs GC data: something it reaches allocates, or names
    /// a heap layout - `new`, but also a box, a number's text, a delegate's list.
    /// </summary>
    internal bool RequireUnit(UnitReferences unit) =>
        Follow(unit.Methods, unit).Any(n => IsLayout(n) || (External.TryGetValue(n, out var e) && e.Needs == RuntimeCapability.Allocation));

    // The names reached from `roots`; unit: also through its own pieces.
    private IEnumerable<string> Follow(IReadOnlyList<string> roots, UnitReferences? unit)
    {
        var neededBy = new Dictionary<string, string?>(StringComparer.Ordinal);
        var next = new Queue<string>();
        string what = unit == null ? "the runtime routine " : "";       // (else the path begins at a method)
        foreach (string root in roots)
            if (neededBy.TryAdd(root, null))
                next.Enqueue(root);
        while (next.TryDequeue(out string? n))
        {
            // (a runtime file's routines first: the linker drops them one by one)
            IEnumerable<string>? needs = _generated.TryGetValue(n, out var section) ? section : unit?.NeedsOf(n);
            if (needs != null)
            {
                foreach (string needed in needs)
                    if (neededBy.TryAdd(needed, n))
                        next.Enqueue(needed);
            }
            else if (External.TryGetValue(n, out var e))
            {
                if (e.Needs is { } capability && !_profile.Has(capability))
                    throw new NotSupportedException((neededBy[n] == null ? "" : $"{what}{PathTo(n, neededBy)}: ") + _profile.Lacks(capability));
            }
            else if (IsRuntimeName(n) && (unit != null || neededBy[n] == null))
                throw new NotSupportedException($"{what}{PathTo(n, neededBy)} does not exist in the {_profile.Name} runtime");
            // else a method, or - before the unit is whole - a type's table or a
            // library method: RequireUnit follows those
        }
        return neededBy.Keys;
    }

    /// <summary>"m12_rt_i4_tostring -> ... -> m12_rt_alloc".</summary>
    private static string PathTo(string name, Dictionary<string, string?> neededBy)
    {
        string path = name;
        while (neededBy[name] is string by)
            path = (name = by) + " -> " + path;
        return path;
    }

    /// <summary>A runtime routine refers to `name`: somebody must define it. Whether this
    /// unit has it does not matter: the linker drops a routine nothing calls.</summary>
    public bool Known(string name) => _generated.ContainsKey(name) || External.ContainsKey(name);

    // (GcMetadataGenerator writes them last)
    private static bool IsLayout(string name) => name.StartsWith("m12_gcl_", StringComparison.Ordinal);

    private static bool IsRuntimeName(string name) =>
        name.StartsWith("m12_rt_", StringComparison.Ordinal) || name.StartsWith("m12_ex_", StringComparison.Ordinal);
}
