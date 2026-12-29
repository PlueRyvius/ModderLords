using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModderLords.Foundry;

/// <summary>Files added, removed and changed between two versions, as paths with forward slashes.</summary>
public sealed class FileChanges
{
    public List<string> Added { get; set; } = [];
    public List<string> Removed { get; set; } = [];
    public List<string> Changed { get; set; } = [];
    /// <summary>How many files are in both versions and did not change.</summary>
    public int Same { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool Any => Added.Count + Removed.Count + Changed.Count > 0;
    /// <summary>How many files the new version has.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Files => Same + Changed.Count + Added.Count;
}

/// <summary>A background part named in changed.json. <see cref="Rows"/> and <see cref="Cleared"/> say who accounted
/// for a part that has gone.</summary>
public sealed class PartRef
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string What { get; set; } = "";
    public string Where { get; set; } = "";
    /// <summary>The rows whose <c>covers</c> named it.</summary>
    public List<string> Rows { get; set; } = [];
    /// <summary>True when the table's <c>clear</c> named it.</summary>
    public bool Cleared { get; set; }
}

/// <summary>What a new version did to the background list.</summary>
public sealed class BackgroundChanges
{
    /// <summary>Parts in both versions. Their ids were rewritten in the table.</summary>
    public int Matched { get; set; }
    /// <summary>Parts of the old version the new one does not have, with their old ids. They were taken out of
    /// every <c>covers</c> and <c>clear</c>.</summary>
    public List<PartRef> Dropped { get; set; } = [];
    /// <summary>Parts only the new version has, with their new ids.</summary>
    public List<PartRef> Added { get; set; } = [];
    /// <summary>The new ids no row covers and nothing clears, when the version was taken in.</summary>
    public List<string> Uncovered { get; set; } = [];
}

/// <summary>changed.json: what a new version of a mod changed, written when it is taken in. The source lists are
/// paths inside the source folder (<see cref="Reading.SourceDir(FoundryStore, string)"/>), compared by a hash that ignores
/// whitespace. <see cref="Data"/> is every other file under <c>module</c>, compared byte for byte.</summary>
public sealed class VersionChange
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public List<string> Added { get; set; } = [];
    public List<string> Removed { get; set; } = [];
    public List<string> Changed { get; set; } = [];
    public int Same { get; set; }
    public FileChanges Data { get; set; } = new();
    public BackgroundChanges Background { get; set; } = new();
    /// <summary>How many <c>reading</c> entries were taken off the table: those of changed and removed files, whose
    /// new text nobody has read.</summary>
    public int ReadingDropped { get; set; }
    /// <summary>True once an update request has brought the table to <see cref="To"/>, or when the mod had no table.</summary>
    public bool TableUpdated { get; set; }

    /// <summary>True when anything changed in the source or the data files.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Any => Added.Count + Removed.Count + Changed.Count > 0 || Data.Any;
    /// <summary>How many source files the new version has.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Files => Same + Changed.Count + Added.Count;
    /// <summary>True while the table still describes <see cref="From"/>: there is something an update would read.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Pending => !TableUpdated && Any;

    /// <summary>"Of 1221 source files: 40 changed, 6 added, 2 removed. Of 310 other files: 1 changed, 0 added, 0 removed."</summary>
    public string Counts() =>
        $"Of {Files} source {(Files == 1 ? "file" : "files")}: {Changed.Count} changed, {Added.Count} added, {Removed.Count} removed. "
        + $"Of {Data.Files} other {(Data.Files == 1 ? "file" : "files")}: {Data.Changed.Count} changed, {Data.Added.Count} added, {Data.Removed.Count} removed.";
}

/// <summary>
/// A new version of a mod that is already in the Foundry (docs/FOUNDRY.md, "A new version of a mod"). The old
/// <c>module</c> and <c>code</c> move to <c>previous</c>, changed.json says which files differ, and the background
/// ids the table holds are rewritten to the new list's, because that list is numbered afresh on every read.
/// <see cref="Intake.NewVersionAsync"/> gets the new files ready; everything here only compares and moves.
/// </summary>
public static class Versions
{
    /// <summary>Folders that hold nothing of the mod's own: build output of a mod that came with source, and git's.</summary>
    private static readonly string[] SkippedData = ["obj", ".git", ".vs"];

    /// <summary>A source file's hash with every whitespace character left out, so a file that was only laid out
    /// again, or decompiled with other line ends, counts as the same.</summary>
    public static string SourceHash(string path) => TextHash(File.ReadAllText(path));

    public static string TextHash(string text)
    {
        var kept = new StringBuilder(text.Length);
        foreach (var c in text) if (!char.IsWhiteSpace(c) && c != '\uFEFF') kept.Append(c);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kept.ToString())));
    }

    private static string FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>The source files of two folders compared, by <see cref="SourceHash"/>. The files are the ones
    /// <see cref="Reading.Files"/> counts. A missing folder has no files.</summary>
    public static FileChanges CompareSource(string? oldDir, string? newDir) => Compare(
        Reading.Files(oldDir).ToDictionary(f => Reading.Key(f.Path), f => (f.Path, Full: Path.Combine(oldDir!, f.Path))),
        Reading.Files(newDir).ToDictionary(f => Reading.Key(f.Path), f => (f.Path, Full: Path.Combine(newDir!, f.Path))),
        (was, now) => SourceHash(was) == SourceHash(now));

    /// <summary>Every other file under two <c>module</c> folders compared, byte for byte: XML, assets, anything a
    /// mod changes the game with that is not code. Left out are source files, debug symbols, the mod's own DLLs
    /// named in <paramref name="ownDlls"/> (their code is compared as source) and build or git folders.</summary>
    public static FileChanges CompareData(string? oldModule, string? newModule, IEnumerable<string>? ownDlls = null)
    {
        var own = new HashSet<string>(ownDlls ?? [], StringComparer.OrdinalIgnoreCase);
        return Compare(DataFiles(oldModule, own), DataFiles(newModule, own),
            (was, now) => new FileInfo(was).Length == new FileInfo(now).Length && FileHash(was) == FileHash(now));
    }

    private static Dictionary<string, (string Path, string Full)> DataFiles(string? dir, HashSet<string> own)
    {
        var files = new Dictionary<string, (string, string)>();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return files;
        foreach (var full in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(dir, full).Replace('\\', '/');
            var extension = Path.GetExtension(full);
            if (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) || extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            if (extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) && own.Contains(Path.GetFileName(full))) continue;
            if (path.Split('/')[..^1].Any(part => SkippedData.Contains(part, StringComparer.OrdinalIgnoreCase))) continue;
            files[Reading.Key(path)] = (path, full);
        }
        return files;
    }

    private static FileChanges Compare(Dictionary<string, (string Path, string Full)> old, Dictionary<string, (string Path, string Full)> now, Func<string, string, bool> same)
    {
        var changes = new FileChanges();
        foreach (var (key, file) in now)
        {
            if (!old.TryGetValue(key, out var was)) changes.Added.Add(file.Path);
            else if (same(was.Full, file.Full)) changes.Same++;
            else changes.Changed.Add(file.Path);
        }
        changes.Removed.AddRange(old.Where(f => !now.ContainsKey(f.Key)).Select(f => f.Value.Path));
        foreach (var list in new[] { changes.Added, changes.Removed, changes.Changed }) list.Sort(StringComparer.OrdinalIgnoreCase);
        return changes;
    }

    // ---- background parts ----

    private const string CoopToo = ", which Coop changes too";

    /// <summary>What makes two parts the same one across versions: kind, what and where. Whether Coop patches the
    /// same method is left out, since that changes with the installed Coop and not with the mod.</summary>
    private static (string, string, string) PartKey(BackgroundPart p) =>
        (p.Kind, p.What.EndsWith(CoopToo, StringComparison.Ordinal) ? p.What[..^CoopToo.Length] : p.What, p.Where);

    /// <summary>The new id of each old part that the new list still has, by kind, what and where. When several parts
    /// share those, the one in the same namespace is taken first, and no new part is given to two old ones. An old
    /// part that is not in the result has gone.</summary>
    public static IReadOnlyDictionary<string, string> MatchParts(IReadOnlyList<BackgroundPart> old, IReadOnlyList<BackgroundPart> now)
    {
        var free = now.GroupBy(PartKey).ToDictionary(g => g.Key, g => g.ToList());
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sameFeature in new[] { true, false })
            foreach (var part in old)
            {
                if (map.ContainsKey(part.Id) || !free.TryGetValue(PartKey(part), out var candidates)) continue;
                var match = candidates.FirstOrDefault(c => !sameFeature || c.Feature == part.Feature);
                if (match == null) continue;
                candidates.Remove(match);
                map[part.Id] = match.Id;
            }
        return map;
    }

    private static int Number(string id) => int.TryParse(id.Trim().TrimStart('B', 'b'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    /// <summary>The numbers one entry of a <c>covers</c> or <c>parts</c> list stands for, as <see cref="Checklist"/>
    /// reads it: "B4" or "B4-B9". Null for anything else, which covers nothing and is left as it is.</summary>
    private static IReadOnlyList<int>? Numbers(string entry)
    {
        var ends = entry.Split('-').Select(Number).ToArray();
        return ends is [> 0 and var one] ? [one] : ends is [> 0 and var from, var to] && to >= from && to - from < 10000 ? [.. Enumerable.Range(from, to - from + 1)] : null;
    }

    /// <summary>
    /// One <c>covers</c> or <c>parts</c> list with every id changed to its new one. Ids that have gone are left out
    /// and given to <paramref name="gone"/>. Runs are written "B4-B9" again. An entry that is no id is kept.
    /// </summary>
    public static List<string> Rewrite(IEnumerable<string?> entries, IReadOnlyDictionary<string, string> map, Action<string>? gone = null)
    {
        var numbers = new SortedSet<int>();
        var others = new List<string>();
        foreach (var entry in entries)
        {
            if (entry == null) continue;
            if (Numbers(entry) is not { } old) { others.Add(entry); continue; }
            foreach (var n in old)
            {
                var id = "B" + n.ToString(CultureInfo.InvariantCulture);
                if (map.TryGetValue(id, out var now) && Number(now) > 0) numbers.Add(Number(now));
                else gone?.Invoke(id);
            }
        }
        var result = new List<string>();
        var (start, last) = (0, 0);
        void Close()
        {
            if (start == 0) return;
            if (last - start >= 2) result.Add($"B{start}-B{last}");
            else for (var n = start; n <= last; n++) result.Add($"B{n}");
        }
        foreach (var n in numbers)
        {
            if (start > 0 && n == last + 1) { last = n; continue; }
            Close();
            (start, last) = (n, n);
        }
        Close();
        result.AddRange(others);
        return result;
    }

    private static List<string?> Strings(JsonNode? node) =>
        node is JsonArray list ? [.. list.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)] : [];

    private static JsonArray Array(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);

    /// <summary>
    /// Rewrites, in the table's own JSON, every <c>covers</c> and every <c>clear</c> to the new background ids, and
    /// takes the <c>reading</c> entries of <paramref name="unread"/> files off. Nothing else in the table is touched.
    /// Returns, for each old id that has gone, the rows that covered it and whether it was cleared; and how many
    /// reading entries were taken off.
    /// </summary>
    public static (Dictionary<string, PartRef> Gone, int ReadingDropped) RewriteTable(JsonObject table, IReadOnlyDictionary<string, string> map, IEnumerable<string> unread)
    {
        var gone = new Dictionary<string, PartRef>(StringComparer.OrdinalIgnoreCase);
        PartRef Gone(string id) => gone.TryGetValue(id, out var part) ? part : gone[id] = new() { Id = id };
        foreach (var row in TableFile.Rows(table)?.OfType<JsonObject>() ?? [])
        {
            if (TableFile.Key(row, "covers") is not { } key || row[key] is not JsonArray covers) continue;
            var id = TableFile.Text(row, "id");
            row[key] = Array(Rewrite(Strings(covers), map, old => { if (!Gone(old).Rows.Contains(id)) Gone(old).Rows.Add(id); }));
        }
        if (TableFile.Key(table, "clear") is { } clearKey && table[clearKey] is JsonArray clear)
            foreach (var entry in clear.OfType<JsonObject>())
                if (TableFile.Key(entry, "parts") is { } key && entry[key] is JsonArray parts)
                    entry[key] = Array(Rewrite(Strings(parts), map, old => Gone(old).Cleared = true));

        var dropped = 0;
        var files = unread.Select(Reading.Key).ToHashSet();
        if (files.Count > 0 && TableFile.Key(table, "reading") is { } readingKey && table[readingKey] is JsonArray reading)
            for (var i = reading.Count - 1; i >= 0; i--)
                if (reading[i] is JsonObject entry && files.Contains(Reading.Key(TableFile.Text(entry, "file")))) { reading.RemoveAt(i); dropped++; }
        return (gone, dropped);
    }

    // ---- taking a new version in ----

    /// <summary>Said before a new version is taken in: what happens to the files that are there now.</summary>
    public static string Before(FoundryStore store, ModStatus mod)
    {
        var now = mod.Version.Length > 0 ? mod.Version : "the version here now";
        if (KeepsPrevious(store, mod.Id, out var waiting))
            return $"The table has not been updated since {(waiting!.From.Length > 0 ? waiting.From : "the version before")}, whose files are in `previous`. They stay there, so the update still compares against the version the table describes. The files of {now} are replaced by the new version and not kept.";
        return Directory.Exists(store.PreviousDir(mod.Id))
            ? $"The files of {now} move to `previous`. Only one earlier version is kept: the copy of {(mod.PreviousVersion.Length > 0 ? mod.PreviousVersion : "the version before")} that is there now is deleted."
            : $"The files of {now} move to `previous`. Only one earlier version is kept there.";
    }

    /// <summary>True while a version was taken in and the table was never updated for it: the table still describes
    /// what is in <c>previous</c>, so that stays the version to compare against.</summary>
    private static bool KeepsPrevious(FoundryStore store, string id, out VersionChange? waiting)
    {
        try { waiting = store.LoadChanged(id); } catch (InvalidDataException) { waiting = null; }
        return waiting is { Pending: true } && Directory.Exists(Path.Combine(store.PreviousDir(id), "module"));
    }

    /// <summary>
    /// Puts a new version, made ready in <paramref name="incoming"/> (its <c>module</c>, its <c>code</c> when it
    /// was decompiled, its <c>scan.json</c> when one was made), in the mod's place. Everything is worked out first;
    /// then the folders are moved and the files written, and if any of that fails it is all put back and the mod is
    /// as it was. <paramref name="next"/> holds what was read from the new files: version, DLL hashes, game check.
    /// <paramref name="mod"/> is changed only at the end, once nothing can fail.
    /// </summary>
    public static VersionChange TakeIn(FoundryStore store, ModStatus mod, ModStatus next, string incoming, IReadOnlyList<BackgroundPart> parts, string source)
    {
        var id = mod.Id;
        var (module, code, previous) = (store.ModuleDir(id), store.CodeDir(id), store.PreviousDir(id));
        var (newModule, newCode) = (Path.Combine(incoming, "module"), Path.Combine(incoming, "code"));
        var keep = KeepsPrevious(store, id, out var waiting);
        // The version the table describes: what is in place now, or what is still in previous.
        var (baseModule, baseCode) = keep ? (Path.Combine(previous, "module"), Path.Combine(previous, "code")) : (module, code);
        var from = keep ? waiting!.From : mod.Version;

        var sources = CompareSource(Reading.SourceDir(baseCode, baseModule), Reading.SourceDir(newCode, newModule));
        var change = new VersionChange
        {
            From = from, To = next.Version, At = DateTimeOffset.Now,
            Added = sources.Added, Removed = sources.Removed, Changed = sources.Changed, Same = sources.Same,
            Data = CompareData(baseModule, newModule, mod.Files.Keys.Concat(next.Files.Keys)),
        };

        // The table's background ids. The ids it holds are those of background.json as it is now.
        var oldParts = File.Exists(store.BackgroundPath(id)) ? store.LoadBackground(id) : [];
        var map = MatchParts(oldParts, parts);
        var matched = map.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        change.Background.Matched = map.Count;
        change.Background.Added = [.. parts.Where(p => !matched.Contains(p.Id)).Select(p => new PartRef { Id = p.Id, Kind = p.Kind, What = p.What, Where = p.Where })];
        JsonObject? table = null;
        var tablePath = store.AssessmentPath(id);
        var gone = new Dictionary<string, PartRef>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(tablePath))
        {
            table = TableFile.Load(tablePath);
            (gone, change.ReadingDropped) = RewriteTable(table, map, change.Changed.Concat(change.Removed));
            Assessment after;
            try { after = table.Deserialize<Assessment>(FoundryStore.Json) ?? new(); }
            catch (JsonException ex) { throw new InvalidDataException($"{tablePath} is not a table the Foundry can read: {ex.Message}", ex); }
            change.Background.Uncovered = [.. Checklist.Unaccounted(parts, after).Select(p => p.Id)];
        }
        else change.TableUpdated = true;   // no table, so nothing for an update to do
        change.Background.Dropped = [.. oldParts.Where(p => !map.ContainsKey(p.Id)).Select(p => new PartRef
        {
            Id = p.Id, Kind = p.Kind, What = p.What, Where = p.Where,
            Rows = gone.TryGetValue(p.Id, out var g) ? g.Rows : [], Cleared = gone.TryGetValue(p.Id, out g) && g.Cleared,
        })];
        if (keep)
        {
            // Parts that went with the version in between are still gone, and still worth telling the update.
            change.Background.Dropped.InsertRange(0, waiting!.Background.Dropped);
            change.ReadingDropped += waiting.ReadingDropped;
        }

        // From here on things move. Each step says how to put itself back.
        var undo = new Stack<Action>();
        void Move(string a, string b) { Directory.Move(a, b); undo.Push(() => Directory.Move(b, a)); }
        void Keep(string path)
        {
            var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
            undo.Push(() => { if (bytes == null) File.Delete(path); else File.WriteAllBytes(path, bytes); });
        }
        var aside = Path.Combine(store.ModDir(id), "previous.old");
        try
        {
            if (Directory.Exists(aside)) DeleteTree(aside);
            if (keep)
            {
                Directory.CreateDirectory(aside);
                undo.Push(() => Directory.Delete(aside));
                Move(module, Path.Combine(aside, "module"));
                if (Directory.Exists(code)) Move(code, Path.Combine(aside, "code"));
            }
            else
            {
                if (Directory.Exists(previous)) Move(previous, aside);
                Directory.CreateDirectory(previous);
                undo.Push(() => Directory.Delete(previous));
                Move(module, Path.Combine(previous, "module"));
                if (Directory.Exists(code)) Move(code, Path.Combine(previous, "code"));
            }
            Move(newModule, module);
            if (Directory.Exists(newCode)) Move(newCode, code);

            if (table != null) { Keep(tablePath); TableFile.Save(tablePath, table); }
            Keep(store.BackgroundPath(id));
            store.SaveBackground(id, parts);
            var (scan, newScan) = (Path.Combine(store.ModDir(id), "scan.json"), Path.Combine(incoming, "scan.json"));
            Keep(scan);
            if (File.Exists(newScan)) File.Copy(newScan, scan, overwrite: true); else File.Delete(scan);   // an old scan would describe the old version
            Keep(store.ChangedPath(id));
            store.SaveChanged(id, change);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var back = true;
            while (undo.Count > 0)
                try { undo.Pop()(); } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { back = false; }
            throw new InvalidDataException(back ? $"The new version was not taken in, and the old one is back in place. {ex.Message}"
                : $"The new version was not taken in, and not everything could be put back: look at the mod's folder. {ex.Message}", ex);
        }

        var before = mod.Version;
        (mod.Version, mod.Files, mod.GameProblems, mod.CheckedGame, mod.Source) = (next.Version, next.Files, next.GameProblems, next.CheckedGame, source);
        if (!keep) mod.PreviousVersion = before;
        store.Save(mod);
        Parts.TryEnsure(store, mod, always: true);   // the cut is of the source now in place; a failure here never undoes the version
        try { if (Directory.Exists(aside)) DeleteTree(aside); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return change;
    }

    internal static void DeleteTree(string folder)
    {
        // git marks its objects read-only
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }
}
