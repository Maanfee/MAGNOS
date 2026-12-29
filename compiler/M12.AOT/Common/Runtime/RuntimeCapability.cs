namespace M12.AOT.Runtime;

/// <summary>What a unit's runtime may have. A capability is here only when the
/// compiler decides something by it (docs/RuntimeArchitecture.md, section 4).</summary>
public enum RuntimeCapability
{
    /// <summary>Objects, arrays and boxed values on a heap.</summary>
    Allocation,
    /// <summary>`throw`, and what throws by itself (a signed division, a checked
    /// conversion, an array index, a cast): somewhere to go when nothing catches it.</summary>
    Exceptions,
    /// <summary>try blocks: frames and the dispatcher that unwinds them.</summary>
    ExceptionFrames,
    /// <summary>A divide error or a null access becomes an exception.</summary>
    HardwareFaults,
    /// <summary>[ThreadStatic]: a thread control block.</summary>
    Threads,
    /// <summary>A static constructor runs once among several threads.</summary>
    LockedStaticConstructors,
    /// <summary>[ModuleInitializer].</summary>
    ModuleInitializer,
    /// <summary>The reflection tables of the unit's types.</summary>
    Reflection,
}

public enum RuntimeSupport
{
    /// <summary>Using it is a compile error, or the unit gets the simpler form.</summary>
    Unsupported,
    /// <summary>The compiler writes it.</summary>
    Generated,
    /// <summary>A library or the host has it; the compiler only names its symbols.</summary>
    External,
}
