using System.Formats.Tar;
using System.Text;

namespace M12.AOT.Output;

/// <summary>
/// A unit's output as NASM source, one .asm file for each piece: `-o dir` puts
/// them in that directory, `-o file.tar` in one archive (docs/MasterRoadmap.md
/// 0.1.8). The files are the same either way, one per method / type, so the
/// objects and the programs linked from them are the same bytes; only the
/// ~13000 small files a unit are not made on the Windows side, where opening,
/// copying and deleting them took longer than compiling (the virus scanner
/// looks at each).
/// </summary>
internal abstract class NasmOutput : IOutputWriter
{
    // file -> text, in ordinal order; nothing is on the disk before Complete
    protected readonly SortedDictionary<string, string> Files = new(StringComparer.Ordinal);
    protected readonly SortedDictionary<OutputKind, int> Count = new();

    public static IOutputWriter Open(string output) =>
        output.EndsWith(".tar", StringComparison.Ordinal) ? new NasmArchive(output) : new NasmDirectory(output);

    public string Write(OutputKind kind, string name, string text)
    {
        string file = FileName(name);
        // two pieces under one name: the later would replace the earlier, and
        // the program would miss it at link time, or take the wrong one
        if (!Files.TryAdd(file, text))
            throw new InvalidOperationException($"two pieces of the output are named {file}");
        Count[kind] = Count.GetValueOrDefault(kind) + 1;
        return PlaceOf(file);
    }

    public abstract void Complete();

    /// <summary>For the log: where the file will be.</summary>
    protected abstract string PlaceOf(string file);

    protected void Report(string output) =>
        Console.WriteLine($"[OK]     {output} ({Files.Count} files: {string.Join(", ", Count.Select(c => $"{c.Value} {c.Key}"))})");

    /// <summary>
    /// The file of one name: cut when a file system would refuse it (255 bytes
    /// with build.sh's prefix; generic types nested in generic types).
    /// </summary>
    private static string FileName(string name)
    {
        if (name.Length > 180)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in name)
                h = (h ^ c) * 1099511628211UL;
            name = name.Substring(0, 160) + "_" + h.ToString("x16");
        }
        return name + ".asm";
    }
}

/// <summary>
/// A file each, in one directory. Others use it too (hand-written .asm files, a
/// second unit's directory below it), so a list of the unit's own files is kept
/// there: those are deleted before the next compilation, and nothing else is.
/// </summary>
internal sealed class NasmDirectory : NasmOutput
{
    private const string ListName = "m12aot.files", PartName = "m12aot.part";
    private readonly string directory, list, part;

    public NasmDirectory(string directory)
    {
        this.directory = directory;
        list = Path.Combine(directory, ListName);
        part = Path.Combine(directory, PartName);
        Directory.CreateDirectory(directory);
        Clear();
    }

    protected override string PlaceOf(string file) => Path.Combine(directory, file);

    public override void Complete()
    {
        try
        {
            Directory.CreateDirectory(part);
            foreach (var (file, text) in Files)
                File.WriteAllText(Path.Combine(part, file), text);
            File.WriteAllLines(list, Files.Keys);       // (first: a move that fails can be undone)
            foreach (string file in Files.Keys)
                File.Move(Path.Combine(part, file), PlaceOf(file), overwrite: true);
            Directory.Delete(part);
        }
        catch
        {
            Clear();
            throw;
        }
        Report(directory);
    }

    private void Clear()
    {
        if (Directory.Exists(part))
            Directory.Delete(part, recursive: true);
        if (!File.Exists(list))
            return;
        foreach (string file in File.ReadLines(list))
            if (file.EndsWith(".asm", StringComparison.Ordinal) && Path.GetFileName(file) == file)
                File.Delete(PlaceOf(file));
        File.Delete(list);
    }
}

/// <summary>
/// All of them in one archive: its members in ordinal order with a fixed time,
/// so the same unit gives the same bytes. It appears only when the unit compiled.
/// </summary>
internal sealed class NasmArchive : NasmOutput
{
    private static readonly DateTimeOffset memberTime = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string archive;

    public NasmArchive(string archive)
    {
        this.archive = archive;
        if (Path.GetDirectoryName(archive) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        File.Delete(archive);                    // (an older one never stands for a unit that fails)
    }

    // (no path anything can open: the file is a member)
    protected override string PlaceOf(string file) => $"{archive}: {file}";

    public override void Complete()
    {
        string part = archive + ".part";
        using (var file = new BufferedStream(File.Create(part), 1 << 20))
        using (var tar = new TarWriter(file, TarEntryFormat.Gnu))
            foreach (var (name, text) in Files)
                tar.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name)
                {
                    ModificationTime = memberTime,
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                    DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)),
                });
        File.Move(part, archive, overwrite: true);
        Report(archive);
    }
}
