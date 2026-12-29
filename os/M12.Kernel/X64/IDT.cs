using M12.Compiler.Core;

namespace M12.Kernel;

public static class IDT
{
    [Native(TargetArchitecture.X64, "idt_init")]
    public static extern void Initialize();
}
