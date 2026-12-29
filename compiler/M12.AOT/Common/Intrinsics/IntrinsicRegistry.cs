using M12.AOT.Intrinsics.Providers;

namespace M12.AOT.Intrinsics;

// The compiler runtime's own methods, by name: a method of M12.CoreLib or of the
// collector's Gc class, by its type's short name and its own name, whose body is
// not compiled - every call goes to a routine this compiler generates or the
// collector library has (Label) with ArgCount machine arguments. ReturnsVoid is
// kept for reference only; the method's real signature decides (UnitMethods.Collect,
// CompileOne). Everything else that has no C# body is an `extern` method with
// [Intrinsic] or [Native] (MachineMethod.cs).
public sealed class IntrinsicRegistry
{
    readonly Dictionary<(string Type, string Method), (string Label, int ArgCount, bool ReturnsVoid)> map = new();

    // A key registered twice is an error: never one routine silently in another's place.
    public void Add(string type, string method, string label, int argCount, bool returnsVoid)
    {
        if (!map.TryAdd((type, method), (label, argCount, returnsVoid)))
            throw new InvalidOperationException($"intrinsic {type}.{method} registered twice");
    }

    public static IReadOnlyDictionary<(string Type, string Method), (string Label, int ArgCount, bool ReturnsVoid)> Build()
    {
        var registry = new IntrinsicRegistry();
        CoreRuntimeIntrinsics.Register(registry);
        return registry.map;
    }
}
