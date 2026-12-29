using System.Text;
using GcABI = M12.Abi.GcABI;
using M12.AOT.Output;

namespace M12.AOT.CodeGen;

/// <summary>
/// The garbage collector's per-unit data: the heap layouts the unit's
/// allocations name (m12_gc_layouts_&lt;unit&gt;.asm) and the table of its
/// static roots (m12_gc_roots_&lt;unit&gt;.asm): no code of any CPU. The collector itself is a library, the same code for every unit
/// (lib/M12.GC/X64/gc_core.asm, docs/GC.md); the third piece of data it reads,
/// the frame maps, comes with each method (X64CodeGenerator.EmitFrameMap).
/// The formats are the contract of abi/GcABI.inc.
/// </summary>
public static class GcMetadataGenerator
{
    /// <summary>
    /// The layouts the unit's newobj / newarr / box sites store in their
    /// blocks (Metadata/GcLayouts.cs;
    /// read by m12_gc_scan_object). m12_gcl_none (no reference at all - also
    /// what the runtime's string helpers store) always exists.
    /// </summary>
    public static void EmitLayouts(StringBuilder sb, IReadOnlyDictionary<string, (int Stride, int[] Offsets)> layouts)
    {
        sb.AppendLine("; ==== GC heap layouts: which words of a block may hold a reference (m12_gc_scan_object) ====");
        sb.AppendLine(OutputSections.Constants);
        sb.AppendLine("align 4");
        // The version lock: only a library that reads these formats defines it
        // (an undefined symbol at link time otherwise)
        sb.AppendLine($"extern m12_gc_abi_{GcABI.GC_ABI_VERSION}");
        sb.AppendLine($"    dd m12_gc_abi_{GcABI.GC_ABI_VERSION}");
        if (!layouts.ContainsKey("m12_gcl_none"))
        {
            sb.AppendLine("global m12_gcl_none");
            sb.AppendLine("m12_gcl_none: dd 0, 0");
        }
        foreach (var (label, (stride, offsets)) in layouts)
        {
            sb.AppendLine($"global {label}");
            sb.Append($"{label}: dd {stride}, {offsets.Length}");
            foreach (int o in offsets)
                sb.Append($", {o}");
            sb.AppendLine();
        }
    }

    /// <summary>
    /// m12_gc_static_roots: the address of every static word of the unit that
    /// holds a heap reference, a label or label+offset (a reference inside a
    /// struct-typed static). The library reads the table (gc_core.asm
    /// m12_gc_mark) once Gc.RegisterStaticRoots has given it to it.
    ///
    /// Needed in the kernel: with no root a collection would free every live
    /// block, also the arrays allocated once at Initialize() time. A C#
    /// program does not need it: its runtime scans the whole data and bss
    /// (m12_rt_gc_extra_roots), and it links this file only if it registers.
    /// Locals and arguments are found by the stack scan; a reference held only
    /// in raw memory is registered with Gc.RegisterRoot.
    /// </summary>
    public static void EmitStaticRoots(StringBuilder sb, IReadOnlyList<string> staticRootLabels)
    {
        sb.AppendLine("; ==== GC static roots: the static words that hold a reference (m12_gc_mark) ====");
        foreach (var label in staticRootLabels.Select(l => l.Split('+')[0]).Distinct())
            sb.AppendLine($"extern {label}");
        sb.AppendLine(OutputSections.Constants);
        sb.AppendLine("align 8");
        sb.AppendLine("global m12_gc_static_roots");
        sb.AppendLine($"m12_gc_static_roots: dq {staticRootLabels.Count}");
        foreach (var label in staticRootLabels)
            sb.AppendLine($"    dq {label}");
    }
}
