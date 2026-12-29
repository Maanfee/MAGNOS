namespace M12.User.DDK;

/// <summary>
/// Which PCI functions a driver is for: one vendor and device, or a class code
/// (class, subclass and interface, or without the interface). An id is as
/// DEV_INFO 1 gives it (vendor | device &lt;&lt; 16), a class code as DEV_INFO 10
/// (class &lt;&lt; 16 | subclass &lt;&lt; 8 | interface).
/// </summary>
public sealed class DriverMatch
{
    // how exact a match is: the greater one wins (DriverTable.Find)
    public const int None = 0, BySubclass = 1, ByClass = 2, ById = 3;

    /// <summary>BySubclass, ByClass or ById.</summary>
    public readonly int Strength;
    private readonly int value;

    private DriverMatch(int strength, int value)
    {
        Strength = strength;
        this.value = value;
    }

    /// <summary>One vendor's one device.</summary>
    public static DriverMatch Id(int vendor, int device)
    {
        return new DriverMatch(ById, vendor | (device << 16));
    }

    /// <summary>A class code, all three bytes.</summary>
    public static DriverMatch Class(int code)
    {
        return new DriverMatch(ByClass, code);
    }

    /// <summary>A class code's first two bytes (0x0106: SATA), any interface.</summary>
    public static DriverMatch Subclass(int code)
    {
        return new DriverMatch(BySubclass, code);
    }

    /// <summary>How exactly the function matches: None, or this match's Strength.</summary>
    public int Of(int id, int classCode)
    {
        int seen = Strength == ById ? id : Strength == ByClass ? classCode : classCode >> 8;
        return seen == value ? Strength : None;
    }

    /// <summary>Do both match the same functions with the same strength?</summary>
    public bool Same(DriverMatch other)
    {
        return Strength == other.Strength && value == other.value;
    }

    /// <summary>Can a function be like this? No device has the vendor 0 or
    /// 0xFFFF (what an empty slot reads), a class code has 24 bits, a subclass 16.</summary>
    public bool Valid()
    {
        if (Strength == ById)
            return (value & 0xFFFF) != 0 && (value & 0xFFFF) != 0xFFFF;
        return value > 0 && value <= (Strength == ByClass ? 0xFFFFFF : 0xFFFF);
    }
}
