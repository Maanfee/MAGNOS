namespace M12.Compiler.Core;

// The compiler puts the machine instructions named Name in place of every call
// (M12.AOT/Arch/X64/CodeGen/X64Intrinsics.cs lists the names and their signatures).
// Only on a `static extern` method; one row per architecture.
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class IntrinsicAttribute : Attribute
{
    public TargetArchitecture TargetArchitecture { get; }
    public string Name { get; }

    public IntrinsicAttribute(TargetArchitecture targetArchitecture, string name)
    {
        TargetArchitecture = targetArchitecture;
        Name = name;
    }
}
