namespace ModderLords.Foundry;

/// <summary>One line of a map's or a second pass's <c>reading</c>: a source file, and how far the chat went with it.</summary>
public sealed class ReadEntry
{
    /// <summary>The file, as a path inside the mod's source folder. Either slash, any case.</summary>
    public string File { get; set; } = "";
    /// <summary>One of <see cref="Reading.Read"/>, <see cref="Reading.Searched"/> or <see cref="Reading.NotOpened"/>.</summary>
    public string How { get; set; } = "";
}

/// <summary>A source file on disk: its path inside the source folder, with forward slashes, and its size in bytes.</summary>
public sealed record SourceFile(string Path, long Size);

/// <summary>A source file with what was reported for it. <paramref name="How"/> is empty when nothing was.</summary>
public sealed record FileReading(string Path, long Size, string How);

/// <summary>The files on disk by what was reported for them, and how many entries name a file that is not there.</summary>
public sealed record ReadingCount(int Files, int Read, int Searched, int NotOpened, int NotReported, int Missing);

/// <summary>
/// What a chat says it read of a mod's source. The app counts the files itself, so a file the chat never mentions
/// shows as not reported. It is the chat's own report and nothing checks it.
/// </summary>
public static class Reading
{
    public const string Read = "read", Searched = "searched", NotOpened = "not opened";

    /// <summary>How many of the largest files not yet read a second pass is given as the place to start.</summary>
    public const int StartWith = 20;

    /// <summary>Source files are C# files. Build output is left out: it is not the mod's own writing.</summary>
    private const string Extension = ".cs";
    private static readonly string[] Skipped = ["bin", "obj"];

    /// <summary>not opened is below searched, which is below read. 0 is a value the Foundry does not know, or none.</summary>
    public static int Rank(string? how) => Plain(how) switch { Read => 3, Searched => 2, NotOpened => 1, _ => 0 };

    private static string Plain(string? value) => string.Join(' ', (value ?? "").ToLowerInvariant().Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A path as it is compared: forward slashes, lower case, nothing in front.</summary>
    public static string Key(string? file)
    {
        var path = (file ?? "").Trim().Replace('\\', '/').ToLowerInvariant();
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        return path.Trim('/');
    }

    /// <summary>The folder a mod's source is in: <c>code</c>, the decompiled code, when it holds any; else
    /// <c>module</c>, for a mod that came with its source. Null when the mod has neither.</summary>
    public static string? SourceDir(FoundryStore store, string id) => SourceDir(store.CodeDir(id), store.ModuleDir(id));

    /// <summary>The same choice for any pair of folders, such as a version kept in <c>previous</c>.</summary>
    public static string? SourceDir(string code, string module) => Files(code).Count > 0 ? code : Directory.Exists(module) ? module : null;

    /// <summary>Every source file under a folder, largest first. Empty for no folder or one that cannot be read.</summary>
    public static IReadOnlyList<SourceFile> Files(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return [];
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles("*" + Extension, SearchOption.AllDirectories)
                .Where(f => f.Extension.Equals(Extension, StringComparison.OrdinalIgnoreCase))   // "*.cs" also finds ".csproj" on some systems
                .Select(f => new SourceFile(Path.GetRelativePath(dir, f.FullName).Replace('\\', '/'), f.Length))
                .Where(f => !f.Path.Split('/')[..^1].Any(part => Skipped.Contains(part, StringComparer.OrdinalIgnoreCase)))
                .OrderByDescending(f => f.Size).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The highest thing reported for each file named, by its path as compared. Entries with no file, or
    /// with a value the Foundry does not know, are left out.</summary>
    private static Dictionary<string, int> Highest(IEnumerable<ReadEntry?>? entries)
    {
        var highest = new Dictionary<string, int>();
        foreach (var e in entries ?? [])
        {
            if (e == null || Key(e.File) is not { Length: > 0 } key) continue;
            highest[key] = Math.Max(Rank(e.How), highest.GetValueOrDefault(key));
        }
        return highest;
    }

    private static string Name(int rank) => rank switch { 3 => Read, 2 => Searched, 1 => NotOpened, _ => "" };

    /// <summary>Every file on disk with what was reported for it, in the order given. A file named twice gets the
    /// highest of its entries.</summary>
    public static IReadOnlyList<FileReading> Status(IReadOnlyList<SourceFile> files, IEnumerable<ReadEntry?>? entries)
    {
        var highest = Highest(entries);
        return files.Select(f => new FileReading(f.Path, f.Size, Name(highest.GetValueOrDefault(Key(f.Path))))).ToList();
    }

    /// <summary>Counts the files on disk by what was reported. An entry for a file that is not there counts for
    /// nothing but <see cref="ReadingCount.Missing"/>.</summary>
    public static ReadingCount Count(IReadOnlyList<SourceFile> files, IEnumerable<ReadEntry?>? entries)
    {
        var status = Status(files, entries);
        var there = files.Select(f => Key(f.Path)).ToHashSet();
        return new(files.Count, status.Count(f => f.How == Read), status.Count(f => f.How == Searched), status.Count(f => f.How == NotOpened),
            status.Count(f => f.How.Length == 0), Highest(entries).Keys.Count(k => !there.Contains(k)));
    }

    /// <summary>The largest files not yet reported as read, largest first.</summary>
    public static IReadOnlyList<FileReading> LargestUnread(IReadOnlyList<SourceFile> files, IEnumerable<ReadEntry?>? entries, int max = 8) =>
        Status(files, entries).Where(f => f.How != Read).OrderByDescending(f => f.Size).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Take(max).ToList();

    /// <summary>
    /// Adds a second pass's list to the stored one. A file's entry only ever goes up: searched to read, never read to
    /// searched. A file the stored list never named is added. An entry with a value the Foundry does not know changes
    /// nothing. Returns how many files were raised or added.
    /// </summary>
    public static int Merge(List<ReadEntry> stored, IEnumerable<ReadEntry?>? found)
    {
        stored.RemoveAll(e => e == null);
        var changed = 0;
        foreach (var (key, rank) in Highest(found))
        {
            if (rank == 0) continue;
            var same = stored.Where(e => Key(e.File) == key).ToList();
            if (same.Count == 0) { stored.Add(new() { File = Shown(found!, key), How = Name(rank) }); changed++; continue; }
            if (same.Max(e => Rank(e.How)) >= rank) continue;
            same[0].How = Name(rank);
            stored.RemoveAll(e => same.Skip(1).Contains(e));
            changed++;
        }
        return changed;
    }

    /// <summary>The path as the second pass wrote it, with forward slashes.</summary>
    private static string Shown(IEnumerable<ReadEntry?> found, string key) =>
        found.First(e => e != null && Key(e.File) == key)!.File.Trim().Replace('\\', '/').Trim('/');

    /// <summary>"Of 30 files: 12 read, 5 searched, 3 not opened, 10 not reported".</summary>
    public static string Line(ReadingCount c) => c.Files == 0 ? "No source files were found in this mod's folder."
        : $"Of {c.Files} {(c.Files == 1 ? "file" : "files")}: {c.Read} read, {c.Searched} searched, {c.NotOpened} not opened, {c.NotReported} not reported";

    /// <summary>A file's size in whole KB, never less than 1.</summary>
    public static string Kb(long bytes) => $"{Math.Max(1, (bytes + 512) / 1024)} KB";

    /// <summary>"not reported" for a file with no entry.</summary>
    public static string HowText(string how) => how.Length == 0 ? "not reported" : how;
}
