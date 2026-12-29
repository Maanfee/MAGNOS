namespace M12.AOT.Output;

/// <summary>
/// The sections of the output, as NASM directives, and the names the linker
/// scripts share with them: the one place for both. A section with a name of
/// its own is gathered over all objects of a program, between the two symbols
/// given here: `make_ld` in build/build.sh (programs) and build/linker.ld (the
/// kernel) have the other half; abi/Check-Abi.ps1, before every build, looks for
/// each name there. (The runtime's assembly text writes the symbols itself:
/// RuntimeSymbols refuses one that is not here.)
/// </summary>
internal static class OutputSections
{
    public const string Code = "section .text";
    public const string Constants = "section .rodata";
    public const string Data = "section .data";
    public const string Zero = "section .bss";

    // a Type IS its descriptor: the runtime tells one by its address
    public const string Types = "section .data.m12_types progbits alloc noexec write align=8";
    public const string TypesStart = "m12_types_start", TypesEnd = "m12_types_end";
    // ... and an array's by its place among them
    public const string ArrayTypes = "section .data.m12_arrtypes progbits alloc noexec write align=8";
    public const string ArrayTypesStart = "m12_arrtypes_start", ArrayTypesEnd = "m12_arrtypes_end";
    // the collector's frame table; its bounds are lib/M12.GC's to name (m12_gc_frames_start / _end)
    public const string Frames = "section m12_frames progbits alloc noexec nowrite align=8";
    // [ThreadStatic]: the main thread's copy; its bounds are the programs' start code's (m12_tls_start / _end)
    public const string ThreadStatics = "section m12_tls nobits alloc noexec write align=16";
    // programs with reflection
    public const string ReflectionIndex = "section m12_refl_index progbits alloc noexec nowrite align=8";
    public const string ReflectionIndexStart = "m12_refl_index_start", ReflectionIndexEnd = "m12_refl_index_end";
    /// <summary>A type's reflection table is its descriptor's name with this; weak, linked by build.sh link_user_program.</summary>
    public const string ReflectionSuffix = "__refl";

    /// <summary>One constant in a section of its own: --gc-sections drops the ones a program does not use.</summary>
    public static string ConstantOf(string label) => $"section .rodata.{label} progbits alloc noexec nowrite align=8";

    /// <summary>One runtime routine in a section of its own.</summary>
    public static string CodeOf(string label) => $"section .text.{label} progbits alloc exec nowrite align=16";
}
