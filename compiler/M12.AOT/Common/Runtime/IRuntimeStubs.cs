namespace M12.AOT.Runtime;

/// <summary>Runtime code there is one of a method, a type or a unit, unlike
/// the routines of IRuntimeGenerator: its text on one CPU.</summary>
public interface IRuntimeStubs
{
    /// <summary>`label`: calls `target`, a value type's method, with a boxed value -
    /// `this` is the box, the method takes the value inside it. Its lines, without a section.</summary>
    string[] UnboxThunk(string label, string target);

    /// <summary>The file of a type's lazy static constructor: `label` runs `cctor` once.</summary>
    string StaticConstructor(string label, string cctor, RuntimeProfile runtime);

    /// <summary>The file of m12_module_init; null: the unit has no module initializer.</summary>
    string ModuleInitializer(string? cctor);
}
