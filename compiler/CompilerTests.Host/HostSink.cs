namespace M12.CompilerTests;

// Host-side output for the shared compiler suites (see CT.cs).
public static partial class CT
{
    static partial void Write(string s) => Console.Write(s);

    static partial void WriteNum(int n) => Console.Write(n);

    private static partial int TextCode(string s)
    {
        int h = 0;
        foreach (char c in s)
            h = h * 31 + (c < 128 ? c : '?');
        return h;
    }
}
