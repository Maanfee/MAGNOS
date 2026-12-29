namespace M12.Boot.Uefi;

/// <summary>
/// Calls into the firmware. Its functions have the platform's own calling
/// convention, not Magnos's: `delegate* unmanaged` (the compiler writes the
/// border, TargetProfile.UnmanagedAbi). Unused arguments are 0.
/// </summary>
public static unsafe class Efi
{
    public static ulong Call(ulong function, ulong a1, ulong a2, ulong a3, ulong a4, ulong a5) =>
        ((delegate* unmanaged<ulong, ulong, ulong, ulong, ulong, ulong>)function)(a1, a2, a3, a4, a5);
}
