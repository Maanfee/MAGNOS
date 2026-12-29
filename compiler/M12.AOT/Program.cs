using System.Reflection;
using M12.AOT;
using M12.AOT.Compilation;

// The compiler's entry point: the command line (CompilerOptions.cs), then each
// assembly in turn (Compilation/UnitCompiler.cs: the steps and their order).

Console.WriteLine(new string('-', 50));
Console.WriteLine($"M12 AOT Version {Assembly.GetExecutingAssembly().GetName().Version}");
Console.WriteLine(new string('-', 50));

if (CompilerOptions.Parse(args) is not { } options)
    return 1;

foreach (var (dll, outDir) in options.Jobs)
{
    try
    {
        if (!UnitCompiler.Compile(dll, outDir, options))
            return 1;
    }
    catch (NotSupportedException ex)      // of the unit, not of one method: those are reported and skipped
    {
        Console.WriteLine("Error: " + ex.Message);
        return 1;
    }
}
return 0;
