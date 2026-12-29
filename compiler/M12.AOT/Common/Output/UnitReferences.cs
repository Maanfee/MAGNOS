namespace M12.AOT.Output;

/// <summary>
/// The unit's output, and who names whom in it. Each piece is one object file of
/// the program: what is linked with it is what it says itself, its `extern` lines
/// (a weak one links nothing) and a method's `required` ones. RuntimeSymbols.
/// RequireUnit follows them from the methods to the end, as the linker will.
/// </summary>
internal sealed class UnitReferences(IOutputWriter output) : IOutputWriter
{
    private readonly Dictionary<string, List<string>> _pieceOf = new(StringComparer.Ordinal);
    private readonly List<string> _methods = new();

    /// <summary>The label of every method written.</summary>
    public IReadOnlyList<string> Methods => _methods;

    /// <summary>What the piece that defines `label` does not link without; null: none of the unit's does.</summary>
    public IReadOnlyList<string>? NeedsOf(string label) => _pieceOf.GetValueOrDefault(label);

    public string Write(OutputKind kind, string name, string text)
    {
        string place = output.Write(kind, name, text);
        if (kind == OutputKind.Method)
            _methods.Add(name);
        var needs = new List<string>();
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.TrimStart();
            if (line.StartsWith("global "))
                _pieceOf[NameIn(line)] = needs;
            else if (line.StartsWith("required ") || (line.StartsWith("extern ") && !line.EndsWith(":weak")))
                needs.Add(NameIn(line));
        }
        return place;
    }

    public void Complete() => output.Complete();

    private static string NameIn(ReadOnlySpan<char> line)
    {
        var name = line[(line.IndexOf(' ') + 1)..];
        int end = name.IndexOfAny(' ', ';');
        return (end < 0 ? name : name[..end]).ToString();
    }
}
