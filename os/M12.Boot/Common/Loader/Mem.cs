namespace M12.Boot;

/// <summary>
/// Block fill and copy, one string instruction each on x64: the kernel's
/// segments and the modules are megabytes.
/// </summary>
public static unsafe class Mem
{
    public static void Fill(byte* to, byte value, ulong count) => M12.Arch.Common.X64.RepStosb((long)to, value, (long)count);
    public static void Copy(byte* to, byte* from, ulong count) => M12.Arch.Common.X64.RepMovsb((long)to, (long)from, (long)count);
}
