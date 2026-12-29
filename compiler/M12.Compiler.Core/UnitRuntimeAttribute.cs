namespace M12.Compiler.Core;

// What kind of unit an assembly is: which runtime features its C# may use
// (compiler/M12.AOT/Common/Runtime/RuntimeProfile.cs, docs/RuntimeArchitecture.md).
public enum RuntimeKind
{
    Program,
    Kernel,
    Loader,
}

// [assembly: UnitRuntime(RuntimeKind.Kernel)]. An assembly without it is a program.
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class UnitRuntimeAttribute : Attribute
{
    public RuntimeKind Kind { get; }

    public UnitRuntimeAttribute(RuntimeKind kind)
    {
        Kind = kind;
    }
}
