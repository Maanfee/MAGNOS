namespace M12.User;

/// <summary>Minimal second user program — proof of multi-ELF exec.</summary>
public static class Hello
{
    public static void Main()
    {
        Console.WriteLine("Hello ...");
        Sys.Exit();
    }
}
