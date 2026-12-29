using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using M12.AOT.CodeGen;
using M12.AOT.Metadata;
using M12.AOT.Output;

namespace M12.AOT.Compilation;

/// <summary>The unit's static fields and the bytes of its array initializers.</summary>
internal sealed class StaticData(CompilationUnit unit, TypeLayouts layouts)
{
    private readonly MetadataReader mdReader = unit.Reader;
    private readonly Dictionary<int, string> fieldDataLabel = new();

    /// <summary>The array initializers a compiled method names.</summary>
    public readonly List<(string Label, byte[] Data)> FieldData = new();

    // ldtoken <field> for an array initializer: the field's RVA bytes
    // (`new int[] { 1, 2, 3 }` = newarr + ldtoken + RuntimeHelpers.InitializeArray).
    public string FieldDataOf(int ftok)
    {
        if (fieldDataLabel.TryGetValue(ftok, out var known))
            return known;
        var fd = mdReader.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(ftok));
        int rva = fd.GetRelativeVirtualAddress();
        if (rva == 0)
            throw new NotSupportedException($"ldtoken of field 0x{ftok:X}: it has no RVA data");
        var fb = mdReader.GetBlobReader(fd.Signature);
        fb.ReadSignatureHeader();
        byte et = fb.ReadByte();
        int size;
        if (et == 0x11)
        {
            var th = fb.ReadTypeHandle();
            size = th.Kind == HandleKind.TypeDefinition ? mdReader.GetTypeDefinition((TypeDefinitionHandle)th).GetLayout().Size : 0;
        }
        else
            size = et switch { 0x02 or 0x04 or 0x05 => 1, 0x03 or 0x06 or 0x07 => 2, 0x08 or 0x09 => 4, 0x0A or 0x0B => 8, _ => 0 };
        if (size <= 0)
            throw new NotSupportedException($"ldtoken of field 0x{ftok:X}: unknown data size");
        var bytes = unit.PeReader.GetSectionData(rva).GetContent(0, size).ToArray();
        string label = $"m12_fdata_{unit.Tag}_{ftok:X}";
        fieldDataLabel[ftok] = label;
        FieldData.Add((label, bytes));
        return label;
    }

    /// <summary>Step 7: the symbols of all static fields, in one shared file.</summary>
    public void EmitFields()
    {
        if (layouts.StaticLabel.Count == 0)
            return;
        // A field whose initial value was resolved (TypeLayouts.StaticInitialValue)
        // goes into .data with that value instead of .bss (always zero).
        var initialValue = new Dictionary<string, int>();
        foreach (var kv in layouts.StaticLabel)
            if (layouts.StaticInitialValue.TryGetValue(kv.Key, out var v) && v != 0)
                initialValue[kv.Value] = v;
        var size = new Dictionary<string, int>();
        foreach (var kv in layouts.StaticLabel)
            size[kv.Value] = layouts.StaticSize.TryGetValue(kv.Key, out var sz) ? sz : 4;
        var threadStatic = layouts.StaticLabel.Where(kv => layouts.ThreadStatic.Contains(kv.Key)).Select(kv => kv.Value).ToHashSet();

        var labels = layouts.StaticLabel.Values.Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();
        var initialized = labels.Where(initialValue.ContainsKey).Select(l => (l, initialValue[l])).ToList();
        string file = unit.Output.Write(OutputKind.StaticData, $"m12_static_fields_{unit.Tag}", StaticDataGenerator.StaticFields(labels,
            labels.Where(l => !initialValue.ContainsKey(l) && !threadStatic.Contains(l)).Select(l => (l, size[l])).ToList(),
            labels.Where(threadStatic.Contains).Select(l => (l, size[l])).ToList(), initialized));
        Console.WriteLine($"[OK]     {file} ({labels.Count} static fields, {initialized.Count} with resolved non-zero initializer)");
    }
}
