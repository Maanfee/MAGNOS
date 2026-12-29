using M12.Compiler.Core;

namespace M12.Kernel;

/// <summary>
/// GDT + TSS initialization and User Mode entry.
/// Implementation is in gdt.asm.
/// </summary>
public static class GDT
{
    [Native(TargetArchitecture.X64, "gdt_init")]
    public static extern void Initialize();

    [Native(TargetArchitecture.X64, "enter_user_mode")]
    public static extern void EnterUserMode(int entryPoint, int userStack);

    /// <summary>
    /// Test: jump to a simple function in Ring 3
    /// </summary>
    [Native(TargetArchitecture.X64, "m12_GDT_EnterUserModeTest")]
    public static extern void EnterUserModeTest();
}
