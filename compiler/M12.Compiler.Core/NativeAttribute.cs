namespace M12.Compiler.Core;

// The method is a hand-written assembly routine: every call goes to the label
// Symbol, with the target's calling convention.
// Only on a `static extern` method; one row per architecture.
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class NativeAttribute : Attribute
{
    public TargetArchitecture TargetArchitecture { get; }
    public string Symbol { get; }

    public NativeAttribute(TargetArchitecture targetArchitecture, string symbol)
    {
        TargetArchitecture = targetArchitecture;
        Symbol = symbol;
    }
}
