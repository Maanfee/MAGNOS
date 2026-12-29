// System.Attribute and the attributes of the System namespace a program can ask
// reflection for (C# roadmap 4.3). An attribute whose class is not here (the
// compiler's own) is not in the reflection tables
// (compiler/M12.AOT/Common/Generics/GenericInstantiator.Attributes.cs).

namespace M12.CoreLib.Bcl;

public abstract partial class Attribute
{
    protected Attribute() { }
    public virtual bool IsDefaultAttribute() { return false; }
}

[System.Flags]
public enum AttributeTargets
{
    Assembly = 1,
    Module = 2,
    Class = 4,
    Struct = 8,
    Enum = 16,
    Constructor = 32,
    Method = 64,
    Property = 128,
    Field = 256,
    Event = 512,
    Interface = 1024,
    Parameter = 2048,
    Delegate = 4096,
    ReturnValue = 8192,
    GenericParameter = 16384,
    All = 32767
}

public sealed class AttributeUsageAttribute : System.Attribute
{
    private readonly System.AttributeTargets validOn;
    private bool inherited = true;

    public AttributeUsageAttribute(System.AttributeTargets validOn) { this.validOn = validOn; }
    public System.AttributeTargets ValidOn { get { return validOn; } }
    public bool AllowMultiple { get; set; }
    public bool Inherited { get { return inherited; } set { inherited = value; } }
}

public sealed class ObsoleteAttribute : System.Attribute
{
    public ObsoleteAttribute() { }
    public ObsoleteAttribute(string? message) { Message = message; }
    public ObsoleteAttribute(string? message, bool error) { Message = message; IsError = error; }
    public string? Message { get; }
    public bool IsError { get; }
    public string? DiagnosticId { get; set; }
    public string? UrlFormat { get; set; }
}

public class FlagsAttribute : System.Attribute
{
    public FlagsAttribute() { }
}
