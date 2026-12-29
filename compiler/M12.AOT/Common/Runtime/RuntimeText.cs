using M12.AOT.Output;
using System.Text;
using System.Text.RegularExpressions;

namespace M12.AOT.Runtime;

/// <summary>
/// The assembly text of one runtime file. A generator adds its routines; this
/// class gives each its own section and writes the `extern` lines from the names
/// the text uses.
/// </summary>
public sealed class RuntimeText
{
    private static readonly Regex Name = new(@"\bm12_\w+", RegexOptions.CultureInvariant);

    private readonly StringBuilder _text = new();
    private readonly SortedSet<string> _weak = new(StringComparer.Ordinal);

    /// <summary>One or more lines.</summary>
    public void Add(string lines)
    {
        foreach (string line in lines.Split('\n'))
            _text.Append(line.TrimEnd('\r')).Append('\n');
    }

    /// <summary>`name` may be missing from the link: its address is 0 then.</summary>
    public void Weak(string name) => _weak.Add(name);

    public bool IsEmpty => _text.Length == 0;

    /// <summary>The labels this file defines / names it uses and does not define.</summary>
    public (SortedSet<string> Defined, SortedSet<string> Used) Names()
    {
        var defined = new SortedSet<string>(StringComparer.Ordinal);
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string line in _text.ToString().Split('\n'))
        {
            string code = line.Split(';')[0];
            if (code.StartsWith("global ", StringComparison.Ordinal))
                continue;
            foreach (Match m in Name.Matches(code))
                (m.Index == 0 && code.AsSpan(m.Length).StartsWith(":") ? defined : used).Add(m.Value);
        }
        used.ExceptWith(defined);
        return (defined, used);
    }

    /// <summary>
    /// The file's sections as the linker keeps or drops them, each whole: the
    /// labels in it, and the names it does not link without (no weak ones).
    /// </summary>
    public List<(List<string> Defined, SortedSet<string> Needs)> Sections()
    {
        var sections = new List<(List<string> Defined, SortedSet<string> Needs)>();
        foreach (string line in SectionPerRoutine(_text.ToString()).Split('\n'))
        {
            string code = line.Split(';')[0];
            if (code.StartsWith("section ", StringComparison.Ordinal))
                sections.Add((new(), new(StringComparer.Ordinal)));
            else if (!code.StartsWith("global ", StringComparison.Ordinal))
                foreach (Match m in Name.Matches(code))
                {
                    if (m.Index == 0 && code.AsSpan(m.Length).StartsWith(":"))
                        sections[^1].Defined.Add(m.Value);
                    else if (!_weak.Contains(m.Value))
                        sections[^1].Needs.Add(m.Value);
                }
        }
        return sections;
    }

    /// <summary>The whole file.</summary>
    public string File(string title)
    {
        var sb = new StringBuilder();
        sb.Append("; ==== Automatic Generation: ").Append(title).Append(" ====\nbits 64\n");
        foreach (string name in Names().Used)
            sb.Append("extern ").Append(name).Append(_weak.Contains(name) ? ":weak\n" : "\n");
        sb.Append(OutputSections.Code).Append('\n');
        return sb.Append(SectionPerRoutine(_text.ToString())).ToString();
    }

    /// <summary>
    /// Gives every routine a section, .text.&lt;routine&gt;: the linker
    /// (--gc-sections, build.sh) keeps those the image reaches. A routine that
    /// the one above runs into (its last instruction is no jmp or ret) stays in
    /// that one's section. Nothing refers to them by address range, so their
    /// order and distance do not matter.
    /// </summary>
    private static string SectionPerRoutine(string text)
    {
        var sb = new StringBuilder();
        bool inText = true, ended = true;
        foreach (string line in text.Split('\n'))
        {
            string code = line.Split(';')[0].Trim();
            if (code.StartsWith("section ", StringComparison.Ordinal))
            {
                inText = code == OutputSections.Code;
                ended = true;
            }
            else if (inText && code.Length > 0 && !code.StartsWith("global ", StringComparison.Ordinal))
            {
                int colon = code.IndexOf(':');
                if (ended && line[0] == 'm' && colon > 0)
                    sb.Append(OutputSections.CodeOf(code[..colon])).Append('\n');
                ended = code == "ret" || code.StartsWith("jmp ", StringComparison.Ordinal);
            }
            sb.Append(line).Append('\n');
        }
        sb.Length--;                    // Split's last piece is empty
        return sb.ToString();
    }
}
