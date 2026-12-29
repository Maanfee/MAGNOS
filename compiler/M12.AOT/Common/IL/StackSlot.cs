namespace M12.AOT.IL;

/// <summary>
/// The evaluation stack's unit, and the compiler's one rule about size: a value
/// that fits a slot is in it; a struct that does not is there by the address of
/// a copy. Calls follow from it (Targets/TargetAbi.cs): such a struct is passed by
/// address and returned through a buffer of the caller's, a hidden last argument.
/// </summary>
public static class StackSlot
{
    public const int Size = 8;

    public static bool Fits(int bytes) => bytes <= Size;

    /// <summary>The bytes a value of that size takes on the stack or as a local: whole slots.</summary>
    public static int Bytes(int size) => Fits(size) ? Size : (size + Size - 1) / Size * Size;
}
