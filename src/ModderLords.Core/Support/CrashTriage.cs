using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ModderLords.Core.Support;

/// <summary>A module as the triage sees it: its id and the namespace roots its code runs under.</summary>
public sealed record TriageModule(string Id, IReadOnlyList<string> CodeRoots, bool Framework);

/// <summary>One distinct error, with every repeat of it counted.</summary>
public sealed record TriageError(
    string Type,
    string Detail,
    string? ModuleId,
    string? BlamedFrame,
    string? GameState,
    string File,
    int Line,
    int Count,
    IReadOnlyList<string> TopFrames);

/// <summary>A log file on this PC, with the times that tell which game session wrote it.</summary>
public sealed record TriageLogFile(string Path, DateTime CreatedUtc, DateTime WrittenUtc);

public sealed record TriageReport(IReadOnlyList<TriageError> Errors, IReadOnlyList<string> FilesRead)
{
    /// <summary>The earliest error a mod's own code threw; the errors the game throws afterwards are usually fallout.</summary>
    public TriageError? LikelyCause => Errors.FirstOrDefault(e => e.ModuleId is not null);
}

/// <summary>
/// Reads a support bundle's logs and names the error most likely behind a crash or broken screen: it parses .NET stack
/// traces and the engine's own line for a mod that failed to load (<see cref="SubModuleLoadFailure"/>), collapses repeats, puts the first error thrown by a mod's own code first and names that mod from the
/// bundle's manifests. Deterministic; no network.
/// </summary>
public static partial class CrashTriage
{
    // Code that belongs to the runtime, the game or the patching machinery, never to a mod.
    private static readonly string[] NotModCode =
        ["System.", "Microsoft.", "TaleWorlds.", "SandBox.", "StoryMode.", "ManagedCallbacks.", "HarmonyLib.", "MonoMod.", "Mono.", "(wrapper", "DMD<", "NavalDLC."];

    // Libraries that run other mods' code (UI mixins, settings, patches): blamed only when no other mod is in the trace.
    private static readonly HashSet<string> Frameworks = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bannerlord.Harmony", "Bannerlord.ButterLib", "Bannerlord.UIExtenderEx", "Bannerlord.MBOptionScreen", "Coop", "ModderLords.Compat",
    };

    // Modules whose code runs under namespaces other than their DLL names.
    private static readonly Dictionary<string, string[]> ExtraRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Coop"] = ["GameInterface", "Coop", "Missions"],
        ["Bannerlord.MBOptionScreen"] = ["MCM"],
    };

    private static readonly Dictionary<string, string> StateNames = new(StringComparer.Ordinal)
    {
        ["PartyState"] = "in the party screen", ["InventoryState"] = "in the inventory screen", ["MapState"] = "on the campaign map",
        ["MissionState"] = "in a mission (battle, scene or tournament)", ["CharacterDeveloperState"] = "in the character screen",
        ["ClanState"] = "in the clan screen", ["KingdomState"] = "in the kingdom screen", ["CraftingState"] = "in the smithing screen",
        ["GameLoadingState"] = "while loading a save", ["QuestsState"] = "in the quests screen", ["EncyclopediaState"] = "in the encyclopedia",
        ["BarterState"] = "in a barter", ["ArmyManagementState"] = "in army management", ["InitialState"] = "in the main menu",
    };

    public static TriageReport AnalyzeBundle(string zipOrFolder)
    {
        var files = new List<(string Name, string Text)>();
        if (Directory.Exists(zipOrFolder))
        {
            foreach (var path in Directory.EnumerateFiles(zipOrFolder, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                files.Add((Path.GetRelativePath(zipOrFolder, path).Replace('\\', '/'), File.ReadAllText(path)));
        }
        else
        {
            using var zip = ZipFile.OpenRead(zipOrFolder);
            foreach (var entry in zip.Entries.Where(e => e.Length > 0).OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(entry.Open());
                files.Add((entry.FullName.Replace('\\', '/'), reader.ReadToEnd()));
            }
        }
        var modules = ReadManifests(files.Where(f => f.Name.StartsWith("manifests/", StringComparison.OrdinalIgnoreCase)).Select(f => f.Text));
        var logs = files.Where(f => f.Name.StartsWith("logs/", StringComparison.OrdinalIgnoreCase)
                                    && (f.Name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
                        .OrderBy(f => LogRank(f.Name)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
        return Analyze(logs, modules);
    }

    // The game's own logs first: their errors are the ones players see.
    private static int LogRank(string name) =>
        name.Contains("/game logs/", StringComparison.OrdinalIgnoreCase) ? 0
        : name.Contains("Coop server", StringComparison.OrdinalIgnoreCase) ? 1
        : name.Contains("/mod logs/", StringComparison.OrdinalIgnoreCase) ? 2 : 3;

    public static IReadOnlyList<TriageModule> ReadManifests(IEnumerable<string> manifestTexts) =>
        ModulesFrom(manifestTexts.Select(text => (IdRx().Match(text), text))
            .Where(m => m.Item1.Success)
            .Select(m => (m.Item1.Groups[1].Value, DllRx().Matches(m.text).Select(d => d.Groups[1].Value))));

    /// <summary>Modules from ids and the DLL names their SubModule.xml lists, as the app's own catalogue has them.</summary>
    public static IReadOnlyList<TriageModule> ModulesFrom(IEnumerable<(string Id, IEnumerable<string> DllNames)> modules)
    {
        var byId = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, dlls) in modules)
        {
            var roots = byId.TryGetValue(id, out var r) ? r : byId[id] = new(StringComparer.Ordinal);
            foreach (var dll in dlls.Where(d => !string.IsNullOrWhiteSpace(d)))
                roots.Add(Path.GetFileNameWithoutExtension(dll.Trim()));
        }
        return byId.Select(kv =>
        {
            var roots = kv.Value.Concat(ExtraRoots.GetValueOrDefault(kv.Key) ?? []).Append(kv.Key).Distinct(StringComparer.Ordinal).ToList();
            return new TriageModule(kv.Key, roots, Frameworks.Contains(kv.Key));
        }).ToList();
    }

    /// <summary>
    /// The logs of the newest game session on this PC, so an error from days ago is not blamed for today's problem.
    /// Each game process writes its own <c>rgl_log_&lt;pid&gt;.txt</c>; the newest one marks when the session started.
    /// <c>Coop_client.log</c> is rewritten at every launch and the newest Coop server log belongs to the last hosting.
    /// Any other log counts when it was written after the session started.
    /// </summary>
    public static IReadOnlyList<string> LastSession(IReadOnlyList<TriageLogFile> files)
    {
        static string Name(TriageLogFile f) => System.IO.Path.GetFileName(f.Path);
        bool IsGameLog(TriageLogFile f) => Name(f).StartsWith("rgl_log_", StringComparison.OrdinalIgnoreCase)
                                           && !Name(f).StartsWith("rgl_log_errors_", StringComparison.OrdinalIgnoreCase);
        bool IsServerLog(TriageLogFile f) => Name(f).StartsWith("coop-server-", StringComparison.OrdinalIgnoreCase);

        var game = files.Where(IsGameLog).MaxBy(f => f.WrittenUtc);
        var server = files.Where(IsServerLog).MaxBy(f => f.WrittenUtc);
        var anchors = new[] { game, server }.OfType<TriageLogFile>().ToList();
        if (anchors.Count == 0) return files.Select(f => f.Path).ToList();
        // A session started when its newest game or server log was created.
        var start = anchors.Max(f => f.CreatedUtc) - TimeSpan.FromMinutes(2);
        // The server log may come from an earlier hosting than the game log, and vice versa; keep only the latest.
        var kept = anchors.Where(f => f.WrittenUtc >= start).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return files.Where(f => kept.Contains(f.Path) || (!IsGameLog(f) && !IsServerLog(f) && f.WrittenUtc >= start))
            .Select(f => f.Path).ToList();
    }

    /// <summary>Reads log files on this PC, including ones a running game still has open.</summary>
    public static TriageReport AnalyzeFiles(IEnumerable<string> paths, IReadOnlyList<TriageModule> modules) =>
        Analyze(paths.OrderBy(LocalRank).Select(p => (Path: p, Text: ReadShared(p)))
            .Where(f => f.Text is not null).Select(f => (f.Path, f.Text!)), modules);

    private static int LocalRank(string path)
    {
        var name = Path.GetFileName(path);
        if (name.StartsWith("rgl_log_", StringComparison.OrdinalIgnoreCase) || name.Equals("Coop_client.log", StringComparison.OrdinalIgnoreCase)) return 0;
        return name.StartsWith("coop-server-", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }

    private static string? ReadShared(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Where the player was when the error happened, in words ("in the party screen"), or null.</summary>
    public static string? Activity(string? gameState) =>
        gameState is null ? null : StateNames.GetValueOrDefault(gameState);

    public static TriageReport Analyze(IEnumerable<(string Name, string Text)> logs, IReadOnlyList<TriageModule> modules)
    {
        var groups = new Dictionary<string, (TriageError Error, int Order)>(StringComparer.Ordinal);
        var read = new List<string>();
        var order = 0;
        foreach (var (name, text) in logs)
        {
            read.Add(name);
            foreach (var e in Parse(name, text, modules))
            {
                var key = e.Type + "|" + (e.BlamedFrame ?? e.TopFrames.FirstOrDefault()) + "|" + e.Detail;
                groups[key] = groups.TryGetValue(key, out var g)
                    ? (g.Error with { Count = g.Error.Count + 1 }, g.Order)
                    : (e, order++);
            }
        }
        var errors = groups.Values
            .OrderBy(g => g.Error.ModuleId is null ? 1 : 0)
            .ThenBy(g => g.Order)
            .Select(g => g.Error).ToList();
        return new TriageReport(errors, read);
    }

    private static IEnumerable<TriageError> Parse(string file, string text, IReadOnlyList<TriageModule> modules)
    {
        var lines = text.Split('\n');
        string? state = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var s = StateRx().Match(line);
            if (s.Success) { state = s.Groups[1].Value; continue; }

            // A mod that threw while loading: one line, no stack trace, but the DLL says whose it is.
            if (SubModuleLoadFailure.Parse(line) is { } load)
            {
                var where = $"OnSubModuleLoad ({load.Dll})";
                yield return new TriageError(ShortType(load.ExceptionType), load.Message, load.Owner(modules.Select(m => (m.Id, (IEnumerable<string>)m.CodeRoots))),
                    where, state, file, i + 1, 1, [where]);
                continue;
            }

            var start = ExceptionRx().Match(line);
            if (!start.Success) continue;

            // "Outer: msg ---> Inner: msg": the innermost exception is the one that was really thrown.
            var innermost = line.Split(" ---> ")[^1];
            var head = ExceptionRx().Match(innermost);
            if (!head.Success) head = start;
            var type = head.Groups["type"].Value;
            var details = new List<string>();
            var message = head.Groups["msg"].Value.Trim();
            if (message.Length > 0 && !message.StartsWith("Exception of type ", StringComparison.Ordinal)) details.Add(message);

            var inner = new List<string>();
            var all = new List<string>();
            var pastInner = false;
            var firstLine = i + 1;
            while (i + 1 < lines.Length)
            {
                var next = lines[i + 1].TrimEnd('\r');
                var trimmed = next.TrimStart();
                if (trimmed.StartsWith("at ", StringComparison.Ordinal))
                {
                    var frame = FrameName(trimmed[3..]);
                    all.Add(frame);
                    if (!pastInner) inner.Add(frame);
                }
                else if (trimmed.StartsWith("--- End of inner exception stack trace", StringComparison.Ordinal)) pastInner = true;
                else if (trimmed.StartsWith("--- End of stack trace", StringComparison.Ordinal)) { }
                else if (all.Count == 0 && trimmed.Length > 0 && !trimmed.StartsWith("[(", StringComparison.Ordinal) && details.Count < 4)
                    details.Add(trimmed);
                else break;
                i++;
            }

            var (moduleId, blamed) = Blame(inner, modules);
            if (moduleId is null) (moduleId, blamed) = Blame(all, modules);
            yield return new TriageError(ShortType(type), string.Join("; ", details), moduleId, blamed, state, file, firstLine, 1,
                inner.Concat(all).Distinct().Take(5).ToList());
        }
    }

    private static (string? Module, string? Frame) Blame(IReadOnlyList<string> frames, IReadOnlyList<TriageModule> modules)
    {
        (string, string)? framework = null;
        foreach (var frame in frames)
        {
            if (NotModCode.Any(p => frame.StartsWith(p, StringComparison.Ordinal))) continue;
            var module = Owner(frame, modules);
            if (module is null) continue;
            if (!module.Framework) return (module.Id, frame);
            framework ??= (module.Id, frame);
        }
        return framework is { } f ? (f.Item1, f.Item2) : (null, null);
    }

    private static TriageModule? Owner(string frame, IReadOnlyList<TriageModule> modules)
    {
        TriageModule? best = null;
        var bestLength = 0;
        foreach (var m in modules)
            foreach (var root in m.CodeRoots)
                if (root.Length > bestLength && frame.StartsWith(root + ".", StringComparison.Ordinal)) { best = m; bestLength = root.Length; }
        if (best is not null) return best;
        // A namespace root that a module id begins with ("EquipBestItem" for EquipBestItemReloaded).
        var ns = frame.Split('.')[0];
        return ns.Length >= 5 ? modules.FirstOrDefault(m => m.Id.StartsWith(ns, StringComparison.Ordinal)) : null;
    }

    private static string FrameName(string frame)
    {
        var paren = frame.IndexOf('(');
        return (paren > 0 ? frame[..paren] : frame).Trim();
    }

    private static string ShortType(string type) => type.Contains('.') ? type[(type.LastIndexOf('.') + 1)..] : type;

    public static string Hint(string type) => type switch
    {
        "ArgumentOutOfRangeException" or "IndexOutOfRangeException" or "KeyNotFoundException" or "InvalidEnumArgumentException" =>
            "The mod met a value it does not know. Another mod often adds it (a troop role, item, culture), or the mod's saved settings or save data came from an older version.",
        "MissingMethodException" or "MissingFieldException" or "TypeLoadException" or "EntryPointNotFoundException" =>
            "The mod was built for a different version of the game or of a library it uses. Update it, or match the game version it was made for.",
        "FileNotFoundException" or "DirectoryNotFoundException" or "FileLoadException" or "DllNotFoundException" =>
            "A file the mod needs is missing. Check its dependencies are installed and enabled, and verify the mod's files.",
        "InvalidCastException" => "Two mods disagree about what an object is, often because one replaces a game class the other expects.",
        "NullReferenceException" => "The mod used something that was not there. Often load order, a missing dependency or a save made without the mod.",
        _ => "",
    };

    public static string Format(TriageReport report)
    {
        var sb = new StringBuilder();
        if (report.Errors.Count == 0)
        {
            sb.AppendLine($"No .NET exceptions found in {report.FilesRead.Count} log file(s).");
            return sb.ToString();
        }
        var cause = report.LikelyCause;
        if (cause is not null)
        {
            sb.AppendLine($"Likely cause: {cause.ModuleId}");
            AppendError(sb, cause);
            var hint = Hint(cause.Type);
            if (hint.Length > 0) sb.AppendLine("  why:    " + hint);
            sb.AppendLine($"  try:    disable {cause.ModuleId} to confirm, then check its settings and its page for an update or a known issue.");
        }
        else sb.AppendLine("No mod's own code is in these traces; the errors below come from the game or an unknown assembly.");

        var rest = report.Errors.Where(e => e != cause).ToList();
        if (rest.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(cause is null ? "Errors:" : "Other errors (game-only ones that follow the cause are usually its fallout):");
            foreach (var e in rest.Take(8))
            {
                sb.AppendLine($"- {e.ModuleId ?? "game/unknown"}");
                AppendError(sb, e);
            }
            if (rest.Count > 8) sb.AppendLine($"... and {rest.Count - 8} more distinct error(s).");
        }
        return sb.ToString();
    }

    private static void AppendError(StringBuilder sb, TriageError e)
    {
        sb.AppendLine($"  error:  {e.Type}{(e.Detail.Length > 0 ? ": " + e.Detail : "")}");
        sb.AppendLine($"  in:     {e.BlamedFrame ?? e.TopFrames.FirstOrDefault() ?? "(no stack trace)"}");
        if (e.GameState is not null)
            sb.AppendLine($"  where:  {StateNames.GetValueOrDefault(e.GameState, "in game state " + e.GameState)}");
        sb.AppendLine($"  seen:   {e.Count}x, first at {e.File}:{e.Line}");
    }

    [GeneratedRegex(@"Game State is changing to (\w+)")]
    private static partial Regex StateRx();

    [GeneratedRegex(@"^\s*(?<type>[A-Za-z_][\w.`]*Exception)(?::\s?(?<msg>.*))?$")]
    private static partial Regex ExceptionRx();

    [GeneratedRegex(@"<Id\s+value\s*=\s*""([^""]+)""")]
    private static partial Regex IdRx();

    [GeneratedRegex(@"<DLLName\s+value\s*=\s*""([^""]+)""")]
    private static partial Regex DllRx();
}
