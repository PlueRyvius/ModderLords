using System.Text;
using System.Text.RegularExpressions;
using ModderLords.Core.Reports;
using ModderLords.Core.Testing;

namespace ModderLords.Core.Drops;

/// <summary>An exception found in a log: its type and top frames (scrubbed, as reports send them), and the file it was in.</summary>
public sealed record FoundException(string File, ReportSignature Signature);

/// <summary>
/// What a set of game, watchdog and Coop logs says, read on this PC only: nothing here is sent anywhere. See
/// <see cref="LogDiagnosis.Analyze"/>.
/// </summary>
public sealed partial record LogDiagnosis(
    IReadOnlyList<string> FilesRead,
    string? GameVersion,
    IReadOnlyList<ReportedMod> Modules,
    string? Crash,
    IReadOnlyList<FoundException> Exceptions,
    IReadOnlyList<string> ModsInStack,
    IReadOnlyList<ReportedMismatch> RefusedJoin,
    IReadOnlyList<string> Notes)
{
    /// <summary>Text read in all, so a folder of huge logs cannot fill memory. A file over the per-file limit is skipped.</summary>
    public const int MaxTotalBytes = 32 << 20, MaxFileBytes = 16 << 20;

    /// <summary>
    /// Reads the logs in <paramref name="path"/>: one log file, a folder, or a zip, 7z or rar of them (only files with
    /// the game's, the watchdog's or Coop's log names, never the dump). <paramref name="stats"/>, when given, adds the
    /// week's public crash counts for the modules found.
    /// </summary>
    public static LogDiagnosis Analyze(string path, CrashStats? stats = null)
    {
        var files = new List<(string Name, string Text)>();
        var notes = new List<string>();
        if (File.Exists(path) && !ArchiveReader.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
        {
            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes) notes.Add($"{info.Name} is larger than {MaxFileBytes >> 20} MB, so it was not read.");
            else files.Add((info.Name, File.ReadAllText(path)));
        }
        else
        {
            using var archive = ArchiveReader.Open(path);
            long total = 0;
            // The game's own log first, then the watchdog's and Coop's, newest pid last within each.
            foreach (var entry in archive.Entries.Where(e => DropClassifier.IsLogName(System.IO.Path.GetFileName(e.Path))
                         && !e.Path.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase)).OrderBy(e => Rank(e.Path)).ThenBy(e => e.Path))
            {
                if (entry.Size > MaxFileBytes || total + entry.Size > MaxTotalBytes)
                {
                    notes.Add($"{entry.Path} was not read: the logs are larger than ModderLords reads at once.");
                    continue;
                }
                if (archive.Read(entry.Path, MaxFileBytes) is not { } bytes) continue;
                total += bytes.Length;
                files.Add((entry.Path, Encoding.UTF8.GetString(bytes)));
            }
        }
        return From(files, notes, stats);
    }

    private static int Rank(string path)
    {
        var name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        return name.StartsWith("rgl_log_errors") ? 1 : name.StartsWith("rgl_log") ? 0 : name.StartsWith("watchdog") ? 2 : name == "crash_tags.txt" ? 3 : 4;
    }

    /// <summary>The reading itself, on text already loaded. Each file name says what kind of log it is.</summary>
    public static LogDiagnosis From(IReadOnlyList<(string Name, string Text)> files, IEnumerable<string>? notes = null, CrashStats? stats = null)
    {
        var allNotes = notes?.ToList() ?? [];
        string? game = null, crash = null;
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<string>? order = null;
        var exceptions = new List<FoundException>();
        var refused = new List<ReportedMismatch>();

        foreach (var (name, text) in files)
        {
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            var watch = new ServerSessionWatch();
            var before = (ReportSignature?)null;
            foreach (var line in lines)
            {
                if (game is null && BuildVersionRx().Match(line) is { Success: true } v) game = v.Groups[1].Value;
                if (UsedModuleRx().Match(line) is { Success: true } m) versions.TryAdd(m.Groups["id"].Value, m.Groups["v"].Value.Trim());
                if (order is null && ModulesArgRx().Match(line) is { Success: true } a)
                    order = a.Groups[1].Value.Split('*', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (JoinRefusalWatch.Observe(line) is { Count: > 0 } r) refused.AddRange(r);
                watch.Observe(line);
                // Every exception, not only the last: a later one is often a consequence of the first.
                Take(watch.LastClosed);
            }
            Take(watch.LastSignature);

            void Take(ReportSignature? sig)
            {
                if (sig is null || ReferenceEquals(sig, before)) return;
                before = sig;
                if (sig.Frames.Count > 0 && !exceptions.Any(e => SameSignature(e.Signature, sig))) exceptions.Add(new FoundException(name, sig));
            }
            if (System.IO.Path.GetFileName(name).StartsWith("watchdog", StringComparison.OrdinalIgnoreCase) && CrashWatch.ExceptionName(text) is { } what)
                crash ??= what;
        }

        var ids = order ?? versions.Keys.ToList();
        var modules = ids.Select(id => new ReportedMod(id, versions.TryGetValue(id, out var v) ? v : null))
            .Concat(versions.Keys.Where(k => !ids.Contains(k, StringComparer.OrdinalIgnoreCase)).Select(k => new ReportedMod(k, versions[k])))
            .ToList();
        var inStack = ModsInFrames(modules.Select(m => m.Id), exceptions.SelectMany(e => e.Signature.Frames));
        if (exceptions.SelectMany(e => e.Signature.Frames).Any(f => f.Contains("DMD<", StringComparison.Ordinal) || f.Contains("_Patch", StringComparison.Ordinal)))
            allNotes.Add("A Harmony patch is in the stack: a mod changed the method that failed.");
        if (stats is not null)
            foreach (var m in modules)
                if (stats.ForMod(m.Id, m.Version) is { } note)
                    allNotes.Add($"{m.Id} {m.Version} crashed on {note.ModSets} other mod sets this week" + (note.Where is { } w ? $", most often in {w}." : "."));
        if (files.Count == 0) allNotes.Add("No game, watchdog or Coop log was found.");
        return new LogDiagnosis(files.Select(f => f.Name).ToList(), game, modules, crash, exceptions.Take(5).ToList(), inStack,
            refused.DistinctBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToList(), allNotes);
    }

    private static bool SameSignature(ReportSignature a, ReportSignature b) => a.Type == b.Type && a.Frames.SequenceEqual(b.Frames);

    /// <summary>
    /// Modules whose code is in the frames: a frame's namespace starts with the module id, dots and case aside
    /// ("Bannerlord.ButterLib.Foo" is Bannerlord.ButterLib's). The game's own modules never count; ids under four
    /// letters are too short to tell.
    /// </summary>
    public static IReadOnlyList<string> ModsInFrames(IEnumerable<string> moduleIds, IEnumerable<string> frames)
    {
        var framesKey = frames.Select(Key).ToList();
        return moduleIds.Where(id => !GameModules.Contains(id) && Key(id) is { Length: >= 4 } k && framesKey.Any(f => f.StartsWith(k, StringComparison.Ordinal)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    private static readonly HashSet<string> GameModules = new(StringComparer.OrdinalIgnoreCase)
        { "Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle", "BirthAndDeath", "Multiplayer", "NavalDLC" };

    /// <summary>The summary as plain text, for the window and its Copy button.</summary>
    public string ToText()
    {
        var b = new StringBuilder();
        if (Crash is not null) b.AppendLine($"The game crashed: {Crash}.");
        if (GameVersion is not null) b.AppendLine($"Bannerlord {GameVersion}");
        if (RefusedJoin.Count > 0)
        {
            b.AppendLine().AppendLine("Coop refused the join because these mods differ from the server's:");
            foreach (var r in RefusedJoin) b.AppendLine($"  {r.Id}: server {r.Server ?? "none"}, this PC {r.Client ?? "none"}");
            if (JoinRefusalWatch.FromModderLords(RefusedJoin) is { Count: > 0 } ours)
                b.AppendLine($"Update ModderLords on this PC to the host's version, then start the game from ModderLords (Play or Launch client): it installs {string.Join(" and ", ours.Select(o => o.Id))}, so the versions match.");
        }
        if (Exceptions.Count > 0)
        {
            b.AppendLine().AppendLine(Exceptions.Count == 1 ? "The error:" : "Errors, first one first:");
            foreach (var e in Exceptions)
            {
                b.AppendLine($"  {e.Signature.Type} (in {e.File})");
                foreach (var f in e.Signature.Frames) b.AppendLine($"    at {f}");
            }
        }
        if (ModsInStack.Count > 0) b.AppendLine().AppendLine("Mods whose code is in those errors: " + string.Join(", ", ModsInStack));
        if (Notes.Count > 0)
        {
            b.AppendLine();
            foreach (var n in Notes) b.AppendLine(n);
        }
        if (Modules.Count > 0)
        {
            b.AppendLine().AppendLine($"Modules loaded ({Modules.Count}), in load order:");
            foreach (var m in Modules) b.AppendLine($"  {m.Id} {m.Version}".TrimEnd());
        }
        b.AppendLine().AppendLine("Read: " + string.Join(", ", FilesRead));
        return b.ToString().TrimEnd() + Environment.NewLine;
    }

    // The crash dumper separates fields with "#TW#"; a crash_tags.txt may use tabs or spaces.
    [GeneratedRegex(@"Build Version(?:#TW#|[^\w.])+(v\d+(?:\.\d+)+)")]
    private static partial Regex BuildVersionRx();

    [GeneratedRegex(@"Used Modules(?:#TW#|[^\w.])+(?<id>[\w.\-]+?)(?:#TW#|[^\w.\-])+Exists and Active \(Version: (?<v>[^)]+)\)")]
    private static partial Regex UsedModuleRx();

    [GeneratedRegex(@"_MODULES_\*(.+?)\*_MODULES_")]
    private static partial Regex ModulesArgRx();
}
