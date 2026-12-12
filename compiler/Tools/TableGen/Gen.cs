// Prints the expected-value table of a generated compiler suite by running
// the suite's own code on the CLR (the oracle). Usage, from the repo root:
//   dotnet run --project compiler/tools/TableGen -- ArithTest
//   dotnet run --project compiler/tools/TableGen -- OptFuzzTest
//   dotnet run --project compiler/tools/TableGen -- StructTest
// ArithTest: paste into ArithTest.ArithExpected. OptFuzzTest: feed to
// `OptFuzzGen fill` (see compiler/tools/OptFuzzGen/Gen.cs).
using M12.CompilerTests;

string which = args.Length > 0 ? args[0] : "ArithTest";
if (which == "ArithTest")
{
    for (int t = 0; t < 4; t++)
        for (int g = 0; g < ArithTest.Groups; g++)
            Console.WriteLine($"        if (i == {t * ArithTest.Groups + g}) return {ArithTest.Sum(t, g)};");
}
else if (which == "OptFuzzTest")
{
    for (int f = 0; f < OptFuzzTest.Functions; f++)
        Console.WriteLine($"        if (i == {f}) return {OptFuzzTest.Sum(f)};");
}
else if (which == "StructTest")
{
    for (int k = 0; k < StructTest.Shapes; k++)
        for (int u = 0; u < StructTest.Uses; u++)
            Console.WriteLine($"        if (i == {k * StructTest.Uses + u}) return {StructTest.Sum(k, u)};");
}
else
    Console.WriteLine("unknown suite: " + which);
