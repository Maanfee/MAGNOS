namespace M12.User.DDK;

/// <summary>What a driver serves.</summary>
public enum DriverKind
{
    Block,
    Network,
    Usb,
}

/// <summary>
/// One row of the driver table: which devices, and what drives them - a
/// program the device manager starts from the root volume, or a boot service
/// (SVC_*) the kernel started before there was one. The manager starts nothing
/// for a boot service: it only shows the device with its owner.
/// </summary>
public sealed class DriverEntry
{
    public const int NoService = -1;

    public readonly string Name;
    public readonly DriverMatch Match;
    /// <summary>The program's path on the root volume; null: a boot service.</summary>
    public readonly string Program;
    /// <summary>The boot service's number, or NoService.</summary>
    public readonly int Service;
    public readonly DriverKind Kind;
    /// <summary>How many devices it is started for at once, one process each. One
    /// more device of its kind stays without a driver.</summary>
    public readonly int Limit;

    public DriverEntry(string name, DriverMatch match, string program, DriverKind kind, int limit = 1)
    {
        Name = name;
        Match = match;
        Program = program;
        Service = NoService;
        Kind = kind;
        Limit = limit;
    }

    public DriverEntry(string name, DriverMatch match, int service, DriverKind kind)
    {
        Name = name;
        Match = match;
        Service = service;
        Kind = kind;
        Limit = 1;
    }

    /// <summary>The kernel starts it, not the manager.</summary>
    public bool Boot { get { return Program == null; } }
}
