using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModderLords.Core.Testing;

namespace ModderLords.Foundry;

/// <summary>One in-game test suite a mod's rows can be linked to. <see cref="Name"/> is what a row's <c>suites</c>
/// holds, and what the results history calls the suite.</summary>
public sealed record ModSuite(string Module, string ModuleTitle, string Suite, string Description, string Steps, string ModuleDescription = "")
{
    public string Name => $"{Module}/{Suite}";
}

/// <summary>What the results history says of one linked suite. The order is worst first, so a row is as good as its
/// worst suite.</summary>
public enum SuiteState { Unknown, Failed, NotRun, OtherVersion, Passed }

/// <summary>What the results history says of one row.</summary>
public enum RowTest { NoSuite, Unknown, Failed, NotRun, OtherVersion, Passed }

/// <summary>One name in a row's <c>suites</c>, as written, with the suite it means (null when it means none) and
/// its latest result.</summary>
public sealed record SuiteResult(string Written, string? Name, SuiteState State, string Text, TestHistoryEntry? Entry);

/// <summary>A row's state in game, with a short reason.</summary>
public sealed record RowResult(RowTest State, string Text, IReadOnlyList<SuiteResult> Suites)
{
    /// <summary>A word or two, for a column.</summary>
    public string Short => State switch
    {
        RowTest.Passed => "Passed", RowTest.Failed => "Failed", RowTest.NotRun => "Not run",
        RowTest.OtherVersion => "Other version", RowTest.Unknown => "Unknown suite", _ => "No suite",
    };
}

/// <summary>tests.json: what a <c>tests</c> request hands back.</summary>
public sealed class TestLinks
{
    public List<TestLinkRow> Rows { get; set; } = [];
    /// <summary>The rows the chat found no suite for. Listed only: the app changes nothing for them.</summary>
    public List<string> None { get; set; } = [];
}

public sealed class TestLinkRow
{
    public string Id { get; set; } = "";
    public List<string> Suites { get; set; } = [];
}

/// <summary>What a tests.json would change, worked out before anything is written.</summary>
/// <param name="Changes">The new <c>suites</c> of each row to write, by row id.</param>
/// <param name="UnknownRows">Lines that name a row the table does not have.</param>
/// <param name="UnknownSuites">Names that are not a suite of this mod. They are left out.</param>
/// <param name="LeftAlone">Rows named with no usable suite: they keep what they had.</param>
/// <param name="None">Rows of the table the chat listed as covered by no suite.</param>
public sealed record TestsMerge(IReadOnlyDictionary<string, IReadOnlyList<string>> Changes, int UnknownRows, int UnknownSuites, int LeftAlone, int None);

/// <summary>
/// The link between a mod's rows and the in-game test harness (docs/FOUNDRY.md, "In-game tests"). The suites come
/// from the test modules built into ModderLords.Core; the results from the harness's history file, which is written
/// on the PC the games run on and read here from a folder the two share or that is copied by hand.
/// </summary>
public sealed class InGame
{
    /// <summary>Where the harness keeps its results when nothing says otherwise.</summary>
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModderLords", "tests");

    /// <summary>The folder the history is read from: the harness's own variable (<see cref="TestHistory.FolderVariable"/>)
    /// when it is set, else the Foundry's setting, else <see cref="DefaultFolder"/>.</summary>
    public static string Folder(string? setting, Func<string, string?>? environment = null) =>
        FromEnvironment(environment) ?? (string.IsNullOrWhiteSpace(setting) ? DefaultFolder : setting.Trim());

    /// <summary>The folder the harness's variable names; null when it is not set.</summary>
    public static string? FromEnvironment(Func<string, string?>? environment = null) =>
        (environment ?? Environment.GetEnvironmentVariable)(TestHistory.FolderVariable) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>The suites that need this mod: every suite whose requirements, its module's included, name the mod's
    /// id. For a module that needs the mod, that is all of its suites.</summary>
    public static IReadOnlyList<ModSuite> SuitesFor(string modId, IReadOnlyList<TestModule>? modules = null) =>
        string.IsNullOrWhiteSpace(modId) ? [] : (modules ?? TestSuites.Modules())
            .SelectMany(m => m.Suites.Where(s => s.Requires.Any(r => r.Id.Equals(modId.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Select(s => new ModSuite(m.Id, m.Title, s.Name, s.Description, string.Join(", ", s.Steps.Select(step => step.Id).Distinct()), m.Description)))
            .ToList();

    /// <summary>The suite a name in a row's <c>suites</c> means. <c>module/suite</c> is the form; a bare name is
    /// taken only when one suite of the mod has it. Null with the reason when it means none.</summary>
    public static (ModSuite? Suite, string Problem) Resolve(string? written, IReadOnlyList<ModSuite> suites)
    {
        var name = (written ?? "").Trim();
        if (name.Length == 0) return (null, "No name");
        if (name.Contains('/'))
            return suites.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exact ? (exact, "") : (null, "No such suite for this mod now");
        var bare = suites.Where(s => s.Suite.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return bare.Count switch
        {
            1 => (bare[0], ""),
            0 => (null, "No such suite for this mod now"),
            _ => (null, $"In {bare.Count} test modules: write it as module/suite"),
        };
    }

    /// <summary>A version as numbers, for comparing: "v1.5.9" and "1.5.9.0" are the same. Null when it is not one.</summary>
    public static Version? AsVersion(string? text)
    {
        var plain = (text ?? "").Trim().TrimStart('v', 'V');
        if (plain.Length == 0 || !plain.All(c => char.IsAsciiDigit(c) || c == '.')) return null;
        if (!plain.Contains('.')) plain += ".0";
        return Version.TryParse(plain, out var v) ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) : null;
    }

    public static bool SameVersion(string? a, string? b) =>
        AsVersion(a) is { } x && AsVersion(b) is { } y ? x == y : string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>What "the current Coop version" means here. The Foundry is not on the PC the games run on, so it is
    /// the newest Coop version any result in the history was run on: the highest, when every one reads as a version,
    /// else the one of the latest result. Empty when no result names one.</summary>
    public static string CurrentCoop(IEnumerable<TestHistoryEntry> entries)
    {
        var ran = entries.Where(e => !string.IsNullOrWhiteSpace(e.Coop)).ToList();
        if (ran.Count == 0) return "";
        var versions = ran.Select(e => e.Coop!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return versions.All(v => AsVersion(v) != null) ? versions.MaxBy(AsVersion)! : ran.MaxBy(e => e.At)!.Coop!.Trim();
    }

    public string ModId { get; }
    /// <summary>The mod's version in status.json: a result counts only when it was run on this one.</summary>
    public string ModVersion { get; }
    public IReadOnlyList<ModSuite> Suites { get; }
    /// <summary>See <see cref="CurrentCoop"/>.</summary>
    public string Coop { get; }
    /// <summary>How many results the history holds, for every mod.</summary>
    public int Entries { get; }
    private readonly IReadOnlyDictionary<string, TestHistoryEntry> _latest;

    public InGame(string modId, string? modVersion, IReadOnlyList<ModSuite> suites, IReadOnlyList<TestHistoryEntry> entries)
    {
        (ModId, ModVersion, Suites, Entries) = (modId, (modVersion ?? "").Trim(), suites, entries.Count);
        Coop = CurrentCoop(entries);
        _latest = TestHistory.Latest(entries);
    }

    /// <summary>For a mod and the history in <paramref name="entries"/> (<see cref="TestHistory.Read"/>).</summary>
    public static InGame For(ModStatus mod, IReadOnlyList<TestHistoryEntry> entries, IReadOnlyList<TestModule>? modules = null) =>
        new(mod.Id, mod.Version, SuitesFor(mod.Id, modules), entries);

    private static string Day(TestHistoryEntry e) => e.At.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>One name of a row's <c>suites</c>: the suite it means and what its latest result says.</summary>
    public SuiteResult Suite(string written)
    {
        var (suite, problem) = Resolve(written, Suites);
        if (suite == null) return new(written, null, SuiteState.Unknown, problem, null);
        if (!_latest.TryGetValue(suite.Name, out var e)) return new(written, suite.Name, SuiteState.NotRun, "Not run yet", null);
        if (e.Result == TestHistory.Skipped) return new(written, suite.Name, SuiteState.NotRun, $"Not run yet (skipped on {Day(e)})", e);
        if (e.Result != TestHistory.Pass) return new(written, suite.Name, SuiteState.Failed, $"Failed on {Day(e)}", e);
        if (e.EndFailed) return new(written, suite.Name, SuiteState.Failed, $"Its steps passed on {Day(e)}, but the run's closing check failed", e);
        if (e.LaunchFailed) return new(written, suite.Name, SuiteState.Failed, $"Its steps passed on {Day(e)}, but the launch failed", e);
        var ran = e.Mods.FirstOrDefault(m => m.Id.Equals(ModId, StringComparison.OrdinalIgnoreCase))?.Version;
        var other = ModVersion.Length == 0 ? "the mod has no version in status.json to compare"
            : string.IsNullOrWhiteSpace(ran) ? "the run recorded no version for this mod"
            : !SameVersion(ran, ModVersion) ? $"on mod version {ran!.Trim()}; this is {ModVersion}"
            : e.Mode == TestHistory.SinglePlayerMode ? "in single player, not in Coop"
            : string.IsNullOrWhiteSpace(e.Coop) ? "the run recorded no Coop version"
            : !SameVersion(e.Coop, Coop) ? $"on Coop {e.Coop!.Trim()}; current is {Coop}"
            : "";
        return other.Length > 0 ? new(written, suite.Name, SuiteState.OtherVersion, $"Passed on {Day(e)}, but {other}", e)
            : new(written, suite.Name, SuiteState.Passed, $"Passed in game on {Day(e)}", e);
    }

    /// <summary>A row passed in game when it has a suite and every suite it names passed, on this version of the mod
    /// and the current Coop. Otherwise the reason is its worst suite's.</summary>
    public RowResult Row(MapRow row)
    {
        var suites = (row.Suites ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(Suite).ToList();
        if (suites.Count == 0) return new(RowTest.NoSuite, "No suite linked", suites);
        var worst = suites.MinBy(s => s.State)!;
        if (worst.State == SuiteState.Passed) return new(RowTest.Passed, suites.Count == 1 ? worst.Text : $"Passed in game: all {suites.Count} suites", suites);
        var state = worst.State switch { SuiteState.Unknown => RowTest.Unknown, SuiteState.Failed => RowTest.Failed, SuiteState.NotRun => RowTest.NotRun, _ => RowTest.OtherVersion };
        return new(state, $"{worst.Name ?? worst.Written}: {worst.Text}", suites);
    }

    /// <summary>Of the rows that need work, how many passed in game.</summary>
    public (int Passed, int Total) Count(IEnumerable<MapRow> rows)
    {
        var need = rows.Where(TableRows.NeedsWork).ToList();
        return (need.Count(r => Row(r).State == RowTest.Passed), need.Count);
    }

    /// <summary>True when any row names a suite. A mod with none shows nothing about in-game tests.</summary>
    public static bool AnyLinked(IEnumerable<MapRow>? rows) => rows?.Any(r => r.Suites is { Count: > 0 } s && s.Any(n => !string.IsNullOrWhiteSpace(n))) ?? false;

    /// <summary>What a tests.json would change in the table. A row's suites are replaced only when the chat names the
    /// row with at least one suite of this mod; a name that is no suite is left out, and a row left with none keeps
    /// what it had. Rows the chat does not name, or lists under <c>none</c>, are not touched.</summary>
    public static TestsMerge Plan(Assessment table, TestLinks? links, IReadOnlyList<ModSuite> suites)
    {
        var ids = table.Rows.ToDictionary(r => r.Id, r => r.Id, StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var (unknownRows, unknownSuites, leftAlone) = (0, 0, 0);
        foreach (var line in links?.Rows ?? [])
        {
            if (line == null || !ids.TryGetValue((line.Id ?? "").Trim(), out var id)) { unknownRows++; continue; }
            var names = new List<string>();
            foreach (var written in line.Suites ?? [])
            {
                if (Resolve(written, suites).Suite is not { } suite) { unknownSuites++; continue; }
                if (!names.Contains(suite.Name)) names.Add(suite.Name);
            }
            if (names.Count == 0) { leftAlone++; changes.Remove(id); continue; }
            changes[id] = names;
        }
        return new(changes, unknownRows, unknownSuites, leftAlone, (links?.None ?? []).Count(n => ids.ContainsKey((n ?? "").Trim())));
    }
}

/// <summary>
/// Changes to assessment.json made from the UI, written through the file's own JSON so that nothing else in it is
/// touched: a field the app does not know stays where it was.
/// </summary>
public static class TableFile
{
    public enum Outcome { Saved, FileChanged, NoSuchRow }

    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>What the file holds now, as a mark to compare later. Null when there is no file.</summary>
    public static string? Stamp(string path)
    {
        try { return File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The name a field has in this object, whatever its case. Null when it has none.</summary>
    public static string? Key(JsonObject o, string name) => o.Select(p => p.Key).FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A JSON file as a tree, so that it can be changed without losing a field the app does not know.
    /// Throws <see cref="InvalidDataException"/> for a file that is not a JSON object.</summary>
    public static JsonObject Load(string path)
    {
        try { return JsonNode.Parse(File.ReadAllBytes(path), null, Loose) as JsonObject ?? throw new InvalidDataException($"{path} is not a table."); }
        catch (JsonException ex) { throw new InvalidDataException($"{path} is not valid JSON: {ex.Message}", ex); }
    }

    public static void Save(string path, JsonObject root)
    {
        File.WriteAllText(path + ".tmp", root.ToJsonString(FoundryStore.Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>The table's rows, by the name the file gives the list. Null when it has none.</summary>
    public static JsonArray? Rows(JsonObject root) => Key(root, "rows") is { } key ? root[key] as JsonArray : null;

    /// <summary>A field's text; empty when it is missing or not text.</summary>
    public static string Text(JsonObject o, string name) =>
        Key(o, name) is { } key && o[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text ?? "" : "";

    /// <summary>
    /// Sets the <c>suites</c> of the rows named in <paramref name="byRow"/> (row id → names) and nothing else. With
    /// <paramref name="loaded"/> (the file's <see cref="Stamp"/> when the table was read), nothing is written if the
    /// file has changed since. Nothing is written either when a named row is not in the file. Returns the file's new
    /// stamp. Throws <see cref="InvalidDataException"/> for a file that is not a table.
    /// </summary>
    public static (Outcome Outcome, string? Stamp) SetSuites(string path, IReadOnlyDictionary<string, IReadOnlyList<string>> byRow, string? loaded = null)
    {
        if (!File.Exists(path)) return loaded == null ? throw new InvalidDataException($"{path} is not there.") : (Outcome.FileChanged, null);
        var bytes = File.ReadAllBytes(path);
        var now = Convert.ToHexString(SHA256.HashData(bytes));
        if (loaded != null && loaded != now) return (Outcome.FileChanged, now);
        JsonObject root;
        try { root = JsonNode.Parse(bytes, null, Loose) as JsonObject ?? throw new InvalidDataException($"{path} is not a table."); }
        catch (JsonException ex) { throw new InvalidDataException($"{path} is not valid JSON: {ex.Message}", ex); }
        if (Key(root, "rows") is not { } rowsKey || root[rowsKey] is not JsonArray rows) throw new InvalidDataException($"{path} has no rows.");
        var wanted = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, names) in byRow) wanted[id.Trim()] = names;
        var left = new HashSet<string>(wanted.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (Key(row, "id") is not { } idKey || row[idKey] is not JsonValue value || !value.TryGetValue<string>(out var id)) continue;
            if (!left.Remove(id.Trim())) continue;
            row[Key(row, "suites") ?? "suites"] = new JsonArray(wanted[id.Trim()].Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
        }
        if (left.Count > 0) return (Outcome.NoSuchRow, now);
        if (byRow.Count == 0) return (Outcome.Saved, now);
        var text = root.ToJsonString(FoundryStore.Json);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
        return (Outcome.Saved, Stamp(path));
    }
}
