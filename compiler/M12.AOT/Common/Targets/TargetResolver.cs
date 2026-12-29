namespace M12.AOT.Targets;

// Target identifier -> profile. The compiler's entry point names a target
// (`--target <id>`, or DefaultTarget when none is given) and never constructs
// a profile itself. The targets are those of the CPUs (ICpuBackend.Targets).
public static class TargetResolver
{
    // The build (build/Check-Deterministic.ps1, CompilerTests.Host, the
    // Bootstrapper) passes no target: it gets this one, as before.
    public const string DefaultTarget = "magnos";

    static readonly Dictionary<string, Func<TargetProfile>> targets =
        CpuBackends.All.SelectMany(b => b.Targets).ToDictionary(t => t.Id, t => t.Create, StringComparer.Ordinal);

    public static IEnumerable<string> KnownTargets => targets.Keys;

    // An unknown identifier is an error naming the supported ones; it never
    // falls back to the default.
    public static TargetProfile Resolve(string id)
    {
        if (!targets.TryGetValue(id, out var create))
            throw new ArgumentException($"unknown target '{id}' (supported: {string.Join(", ", KnownTargets)})");
        TargetProfile profile = create();
        if (profile.Name != id)
            throw new InvalidOperationException($"target '{id}' resolved to profile '{profile.Name}'");
        if (profile.Abi.Architecture != profile.Architecture)
            throw new InvalidOperationException($"target '{id}': calling convention '{profile.Abi.Name}' is for {profile.Abi.Architecture}, the target is {profile.Architecture}");
        return profile;
    }
}
