using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using M12.AOT.CodeGen;
using M12.AOT.Metadata;
using M12.AOT.Output;
using M12.AOT.Runtime;

namespace M12.AOT.Compilation;

/// <summary>Step 7.4 to 9: the output that says what the unit is - its types, its runtime, its GC data.</summary>
internal sealed class UnitOutput(CompilationUnit unit, UnitTypes types, ObjectModel om, UnitMethods methods, TypeLayouts layouts, GcLayouts gc,
    TypeDescriptors descriptors, StaticConstructors constructors, StaticData statics, CorlibMethods corlib, MethodCompiler compiler, RuntimeSymbols runtimeSymbols)
{
    private readonly MetadataReader mdReader = unit.Reader;
    private readonly RuntimeProfile runtime = unit.Runtime;
    private readonly TypeDescriptorWriter writer = new(unit, types, om);
    private readonly bool reflection = ReflectionMetadataCollector.UsesReflection(unit.Reader);

    // Step 7.4: the reflection tables, in a unit with M12.CoreLib's reflection
    // (M12.User). Before 7.5: the descriptors point at them (ObjectModel.ReflOf),
    // and the array / external descriptors they name must be registered before
    // those files are written.
    public void EmitReflection()
    {
        if (!reflection)
            return;
        runtime.Require(RuntimeCapability.Reflection);
        var collector = new ReflectionMetadataCollector(mdReader, om)
        {
            VtableLabelOf = descriptors.LabelOf,
            IsInterface = types.IsInterface,
            IsStruct = types.IsStruct,
            StructSizes = types.StructSizes,
            ObjectSizes = layouts.ObjectSize,
            LayoutOfBox = gc.LayoutOfBox,
            LayoutOfClass = gc.LayoutOfClass,
            MethodLabel = token => methods.Info.TryGetValue(token, out var mi) && compiler.CompiledLabels.Contains(mi.Label) ? mi.Label : null,
            SlotOf = descriptors.PlaceOfToken,
            FieldOffset = layouts.FieldOffset,
            StaticFieldLabel = token => !layouts.ThreadStatic.Contains(token) && layouts.StaticLabel.TryGetValue(token, out var sl) ? sl : null,
            StaticConstructor = t => constructors.Lazy.TryGetValue(t, out var rcc) ? rcc.Base : null,
        };
        string stringDescriptor = om.External("System", "String");
        var reflOf = new Dictionary<TypeDefinitionHandle, string>();
        foreach (var (type, table) in collector.Collect())
        {
            reflOf[type] = ReflectionTables.Label(table.Desc);
            unit.Output.Write(OutputKind.Metadata, reflOf[type], ReflectionTables.Emit(stringDescriptor, table));
        }
        om.ReflOf = t => reflOf.TryGetValue(t, out var rl) ? rl : null;
        Console.WriteLine($"[OK]     reflection: {reflOf.Count} type table(s)");
    }

    // Step 7.5: the object model's files (TypeDescriptorWriter.cs). One descriptor
    // file per type (the archive then links only the types a program uses,
    // with their virtual methods); the synthetic corlib descriptors and the
    // runtime routines (casts, runtime exceptions, Object/primitive methods,
    // delegates, ...) in one file each; one file per lazy static constructor
    // and per array-initializer blob.
    public void EmitObjectModel(List<(string Name, string Text)> runtimeFiles)
    {
        // System.Object / System.ValueType: their tables come with the runtime
        // (EmitObjectReflection) - the members every class / struct inherits
        if (reflection)
        {
            string obj = om.External("System", "Object"), vt = om.External("System", "ValueType");
            om.ExternalReflOf = l => l == obj || l == vt ? ReflectionTables.Label(l) : null;
            foreach (var (name, text) in ReflectionTables.EmitObjectTables(obj, vt, om.External("System", "String"),
                         om.External("System", "Boolean"), om.External("System", "Int32"), om.External("System", "Type")))
                unit.Output.Write(OutputKind.Metadata, name, text);
        }
        var typeFiles = writer.EmitTypeFiles(descriptors.LabelOf.Keys.OrderBy(t => descriptors.LabelOf[t], StringComparer.Ordinal), t => descriptors.TableOf[t]);
        foreach (var (name, text) in typeFiles)
            unit.Output.Write(OutputKind.Metadata, name, text);
        foreach (var (op, pc) in new[] { ("ToString", 0), ("Equals", 1), ("GetHashCode", 0) })
            if (corlib.StringMethod(op, pc) is string slotLabel)
                om.StringSlotLabels[op] = slotLabel;
        // array types first: they register System.Array and their element
        // types' synthetic descriptors
        foreach (var (name, text) in writer.EmitArrayTypes(unit.Target.LinkerSections, unit.Tag).Concat(writer.EmitExternalTypes()))
            unit.Output.Write(OutputKind.Metadata, name, text);
        foreach (var (name, text) in runtimeFiles)
            unit.Output.Write(OutputKind.Runtime, name, text);
        foreach (var (b, cl) in constructors.Lazy.Values)
            unit.Output.Write(OutputKind.Runtime, b, unit.Stubs.StaticConstructor(b, cl, runtime));
        foreach (var (label, data) in statics.FieldData)
            unit.Output.Write(OutputKind.StaticData, label, StaticDataGenerator.FieldData(label, data));
        Console.WriteLine($"[OK]     object model: {typeFiles.Count} type descriptor(s) ({descriptors.SlotCount} virtual slot(s) in {descriptors.PlaceCount} place(s)), " +
            $"{constructors.Lazy.Count} lazy static constructor(s), {statics.FieldData.Count} array initializer(s)");
    }

    // the module initializers ([ModuleInitializer]: the C# compiler's static
    // constructor of <Module>): user_sys.asm calls them before Main
    public void EmitModuleInitializer()
    {
        string? moduleCctor = null;
        foreach (var th in mdReader.TypeDefinitions)
            if (om.IsModuleType(th))
                foreach (var mh in mdReader.GetTypeDefinition(th).GetMethods())
                    if (mdReader.GetString(mdReader.GetMethodDefinition(mh).Name) == ".cctor")
                        moduleCctor = methods.Info[MetadataTokens.GetToken(mh)].Label;
        if (moduleCctor != null)
            runtime.Require(RuntimeCapability.ModuleInitializer);
        if (runtime.Has(RuntimeCapability.ModuleInitializer))
            unit.Output.Write(OutputKind.Runtime, "m12_module_init", unit.Stubs.ModuleInitializer(moduleCctor));
    }

    // Step 9: the rest of the unit is written, so what it needs of its runtime is
    // known in full (RuntimeSymbols.RequireUnit) - an error here if that is not
    // there. The garbage collector's data for this unit, the static roots and the
    // layouts, only when something it links allocates. The collector itself is a
    // library (lib/M12.GC, build.sh gc_core.o).
    public void EmitGcData()
    {
        if (!runtimeSymbols.RequireUnit(unit.Output))
            return;
        var gcSb = new StringBuilder();
        // Always emitted, even with no static roots (an empty table):
        // Gc.RegisterStaticRoots (lib/M12.GC/X64/gc_roots.asm) names it.
        var sortedRootLabels = layouts.StaticRootLabels.OrderBy(l => l, StringComparer.Ordinal).ToList();
        GcMetadataGenerator.EmitStaticRoots(gcSb, sortedRootLabels);
        string rootsFile = unit.Output.Write(OutputKind.Metadata, $"m12_gc_roots_{unit.Tag}", gcSb.ToString());
        Console.WriteLine($"[OK]     {rootsFile} (GC data: {sortedRootLabels.Count} static root(s))");

        // Its own file (= its own object in the programs' archive): every
        // program that allocates links the layouts, and with the static roots
        // in the same object it would link every static field of the unit too.
        gcSb.Clear();
        GcMetadataGenerator.EmitLayouts(gcSb, gc.Layouts);
        string layoutsFile = unit.Output.Write(OutputKind.Metadata, $"m12_gc_layouts_{unit.Tag}", gcSb.ToString());
        Console.WriteLine($"[OK]     {layoutsFile} (GC data: {gc.Layouts.Count} layouts)");
    }
}
