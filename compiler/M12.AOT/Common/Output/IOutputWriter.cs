namespace M12.AOT.Output;

/// <summary>What a piece of the compiler's output is (docs/CompilerArchitecture.md, "The output").</summary>
internal enum OutputKind
{
    /// <summary>A method of the unit.</summary>
    Method,
    /// <summary>The runtime the compiler generates: casts, exceptions, delegates, static constructors, box thunks.</summary>
    Runtime,
    /// <summary>What the program knows of its types: descriptors, reflection tables, GC layouts and roots.</summary>
    Metadata,
    /// <summary>Literals, static fields, array initializers.</summary>
    StaticData,
}

/// <summary>
/// Where one unit's output goes. The compiler's steps hand it finished pieces,
/// each under a name of its own; what a name becomes on the disk, and in what
/// container, only the writer knows. It decides nothing about the content: no
/// code, no layout, no ABI.
/// </summary>
internal interface IOutputWriter
{
    /// <summary>Adds one piece; its name must be new. Returns where it goes, for the log.</summary>
    string Write(OutputKind kind, string name, string text);

    /// <summary>The unit compiled: its output appears now, all of it. Not called for
    /// one that failed, which leaves none, not even an older one.</summary>
    void Complete();
}
