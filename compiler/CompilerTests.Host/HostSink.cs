namespace M12.CompilerTests;

// Host-side output for the shared compiler suites (see CT.cs).
public static partial class CT
{
    static partial void Write(string s) => Console.Write(s);

    static partial void WriteNum(int n) => Console.Write(n);
}
