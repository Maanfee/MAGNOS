using M12.AOT.Output;
using System.Text;

namespace M12.AOT.CodeGen;

/// <summary>
/// The text of the unit's data that no method's code is part of: string
/// literals, static fields, array initializers. Data only, of no CPU's; which
/// labels there are is decided by Compilation/StringLiterals.cs and StaticData.cs.
/// </summary>
internal static class StaticDataGenerator
{
    /// <summary>One string literal: its object and, under Sys.StrPtr, its UTF-8 bytes (label null: none).</summary>
    public readonly record struct Literal(string Label, string Text, string? Utf8Label);

    /// <summary>
    /// Every string literal as a string object (StringObject).
    /// ownSections: each in a section of its own, so that a program keeps the
    /// ones its code refers to (build.sh links the programs with --gc-sections),
    /// not the whole unit's. The EFI loader is linked to PE, where every such
    /// section would stay: one plain .rodata there.
    /// </summary>
    public static string Strings(string stringDescriptor, IEnumerable<Literal> literals, bool ownSections)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: All User String Pool Constants ====");
        sb.AppendLine("bits 64");
        sb.AppendLine($"extern {stringDescriptor}");
        string SectionOf(string label) => ownSections ? OutputSections.ConstantOf(label) : OutputSections.Constants;
        foreach (var (label, text, utf8Label) in literals)
        {
            sb.AppendLine($"global {label}");
            sb.AppendLine(SectionOf(label));
            sb.Append(StringObject(label, text));
            if (utf8Label != null)
            {
                sb.AppendLine($"global {utf8Label}");
                sb.AppendLine(SectionOf(utf8Label));
                sb.AppendLine($"{utf8Label}: db {string.Join(",", Encoding.UTF8.GetBytes(text).Append((byte)0))}");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// The symbols of all static fields: zero in .bss, [ThreadStatic] in m12_tls,
    /// and the ones with a first value in .data. Size: a field's bytes (1/2/4/8,
    /// or a struct's).
    /// </summary>
    public static string StaticFields(IEnumerable<string> labels, IReadOnlyCollection<(string Label, int Size)> zero,
        IReadOnlyCollection<(string Label, int Size)> threadStatic, IReadOnlyCollection<(string Label, int Value)> initialized)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: All Static Fields (.bss/.data) ====");
        sb.AppendLine("bits 64");
        foreach (string label in labels)
            sb.AppendLine($"global {label}");

        // Every label is aligned on its own (fields have any mix of
        // sizes; one alignment at the top would only align the first).
        // ALIGNB, not ALIGN: ALIGN pads with data bytes, which .bss does
        // not allow (NASM warns "attempt to initialize memory in BSS
        // section"); ALIGNB pads with reservations.
        void Reserve(string section, IReadOnlyCollection<(string Label, int Size)> fields)
        {
            if (fields.Count == 0)
                return;
            sb.AppendLine(section);
            foreach (var (label, size) in fields)
            {
                sb.AppendLine($"alignb {Math.Max(1, Math.Min(size, 8))}");   // a struct static (16, 24, ... bytes) aligns to 8
                sb.AppendLine($"{label}: resb {size}");
            }
        }
        Reserve(OutputSections.Zero, zero);
        Reserve(OutputSections.ThreadStatics, threadStatic);

        if (initialized.Count > 0)
        {
            sb.AppendLine(OutputSections.Data);
            sb.AppendLine("align 4");
            foreach (var (label, value) in initialized)
                sb.AppendLine($"{label}: dd {value}");
        }
        return sb.ToString();
    }

    /// <summary>
    /// An array initializer's bytes (`new int[] { 1, 2, 3 }`), their count below
    /// the label: m12_rt_init_array reads it.
    /// </summary>
    public static string FieldData(string label, byte[] data)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; ==== Automatic Generation: array initializer data ====");
        sb.AppendLine("bits 64");
        sb.AppendLine($"global {label}");
        sb.AppendLine(OutputSections.Constants);
        sb.AppendLine("align 8");
        sb.AppendLine($"    dq {data.Length}");
        sb.AppendLine($"{label}:");
        if (data.Length > 0)
            sb.AppendLine("    db " + string.Join(",", data));
        return sb.ToString();
    }

    // A string object, as .NET's: the type's descriptor, the length (int), the
    // UTF-16 characters and a NUL character after them that Length does not
    // count (`fixed (char* p = s)`). A new one is m12_rt_str_new's.
    /// <summary>A constant string object in read-only data: a literal, a type's
    /// name. The zero dword before it is where a heap block has its layout
    /// (m12_rt_arr_desc reads that word of any reference: 0 - no array).</summary>
    public static string StringObject(string label, string s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("align 8");
        sb.AppendLine("    dd 0, 0");
        sb.AppendLine($"{label}: dq m12_type_System_String");
        sb.AppendLine($"    dd {s.Length}");
        sb.AppendLine("    dw " + string.Concat(s.Select(c => ((int)c).ToString() + ",")) + "0");
        return sb.ToString();
    }
}
