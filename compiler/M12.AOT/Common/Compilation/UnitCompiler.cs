using M12.AOT.Metadata;
using M12.AOT.Output;
using M12.AOT.Runtime;

namespace M12.AOT.Compilation;

/// <summary>
/// One assembly, from its dll to its output. Only the steps and their order
/// are here; each is a class of its own that reads the results of the ones
/// before it (docs/CompilerArchitecture.md, "The driver").
/// </summary>
internal static class UnitCompiler
{
    /// <summary>False: the unit cannot be linked (the log says which methods are missing).</summary>
    public static bool Compile(string dllPath, string outputPath, CompilerOptions options)
    {
        Console.WriteLine();
        Console.WriteLine("=== Compiling " + dllPath + " -> " + outputPath + " ===");
        if (!File.Exists(dllPath))
        {
            Console.WriteLine("Error: file not found: " + dllPath);
            return false;
        }
        using var unit = CompilationUnit.Open(dllPath, NasmOutput.Open(outputPath), options);

        // what the metadata says: types, methods, slots, layouts, descriptors
        var types = new UnitTypes(unit);
        types.Collect();
        var om = new ObjectModel(unit.Reader, types.IsStruct, types.IsInterface, types.BaseOf, types.StructSizes, types.LabelName);
        var methods = new UnitMethods(unit, types, om);
        methods.Collect();

        var bcl = new BclInterfaces(unit.Reader, om);
        if (bcl.MethodFor("System.Exception", "", "MessageOf", t => methods.Info[t].Label) is string exMessage)
            om.ExceptionMessage = exMessage;
        if (bcl.MethodFor("System.Exception", "", "TextOf", t => methods.Info[t].Label) is string exText)
            om.ExceptionToString = exText;
        var variance = new GenericVariance(unit, types, om, bcl);
        variance.Collect();
        methods.ResolveMemberReferences();
        var implementations = new InterfaceImplementations(unit, types, om, methods, bcl, variance);
        implementations.ResolveImplicit();
        implementations.ResolveVariant();
        implementations.ResolveCorlibInterfaces();

        var layouts = new TypeLayouts(unit, types, om);
        layouts.Compute();
        var gc = new GcLayouts(unit, types, om, layouts);
        var descriptors = new TypeDescriptors(unit, types, om, methods, bcl, variance, implementations, layouts, gc);
        descriptors.Build();

        // the methods
        var literals = new StringLiterals(unit, om, methods);
        literals.Collect();
        var constructors = new StaticConstructors(unit, types, methods, layouts);
        constructors.Collect();
        var statics = new StaticData(unit, layouts);
        var corlib = new CorlibMethods(unit, methods, om, bcl, implementations);
        var (runtimeFiles, runtimeSymbols) = GenerateRuntime(unit, om, corlib);
        var compiler = new MethodCompiler(unit, types, om, methods, layouts, gc, descriptors, literals, constructors, statics, corlib, runtimeSymbols);
        compiler.CompileAll();
        compiler.Report();

        // the data
        literals.Emit();
        statics.EmitFields();
        var data = new UnitOutput(unit, types, om, methods, layouts, gc, descriptors, constructors, statics, corlib, compiler, runtimeSymbols);
        data.EmitReflection();
        data.EmitObjectModel(runtimeFiles);
        data.EmitModuleInitializer();
        if (compiler.HardSkipped > 0)
        {
            Console.WriteLine("Done: " + dllPath);
            return false;
        }
        data.EmitGcData();
        Console.WriteLine("Done: " + dllPath);
        unit.Output.Complete();
        return true;
    }

    // The runtime's routines (Arch/X64/Runtime), before any method is compiled: a
    // method that names one this unit does not have is an error there.
    private static (List<(string Name, string Text)> Files, RuntimeSymbols Symbols) GenerateRuntime(CompilationUnit unit, ObjectModel om, CorlibMethods corlib)
    {
        foreach (var type in new[] { "Double", "Single" })
            foreach (var (name, parameters) in new[] { ("ToString", 0), ("Equals", 1), ("GetHashCode", 0) })
                if (corlib.ShimMethod(type, name, parameters) is string shim)
                    om.BoxShimLabels[$"{type}/{name}"] = shim;
        return RuntimeGenerationCoordinator.Generate(unit.Target.Architecture, unit.Tag, new RuntimeGenerationContext
        {
            Runtime = unit.Runtime,
            Abi = unit.Target.Abi,
            TypeDescriptor = om.External,
            BoxMethods = om.BoxShimLabels,
        });
    }
}
