namespace M12.User;

/// <summary>A built-in command: the line is its name alone (Exact), or
/// its name followed by the end or a space and arguments.</summary>
public sealed class Command
{
    public string Name;
    public int Exact;
    public Action Run;

    public Command(string name, int exact, Action run)
    {
        Name = name;
        Exact = exact;
        Run = run;
    }
}
