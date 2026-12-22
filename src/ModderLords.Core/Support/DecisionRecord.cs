using System.Text.Json;
using ModderLords.Core.Profiles;

namespace ModderLords.Core.Support;

/// <summary>
/// One choice ModderLords made that changes what someone sees or gets: an option shown or hidden, a button enabled or
/// not, a launch or join refused, a mod left out, a setting changed for them. <see cref="Reason"/> is written for the
/// player, so the app can show it as is; <see cref="Inputs"/> holds the values the choice was based on.
/// </summary>
public sealed record Decision(string Key, string Outcome, string Reason, IReadOnlyDictionary<string, string> Inputs, DateTime AtUtc);

/// <summary>
/// The decision record: the latest outcome of every choice in this run, a trail of changes, and a file of changes
/// across runs (<c>logs\decisions.jsonl</c>). Problem reports carry all three, so a report says why something was
/// hidden or refused, not just that it was. Recording the same outcome again changes nothing.
/// </summary>
public static class DecisionRecord
{
    /// <summary>Most changes kept in memory for this run.</summary>
    public const int TrailCap = 300;

    /// <summary>The file is started afresh (the old one kept as <c>decisions.old.jsonl</c>) once it passes this size.</summary>
    public const long FileCap = 512 * 1024;

    public const string FileName = "decisions.jsonl";

    /// <summary>
    /// Outcomes that take nothing away from anyone. A report's summary lists only the others (hidden, refused, left out,
    /// changed, missing...), so the few that explain a problem stand out. The report dashboard keeps the same list
    /// (worker/compat-intake/src/bundle-summary.js).
    /// </summary>
    public static readonly IReadOnlySet<string> NormalOutcomes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "shown", "allowed", "included", "picked", "found", "loaded", "matches", "clean", "not used",
        "client only", "dependency only", "as shipped", OptInOff, ServerCopy,
    };

    /// <summary>A module the server takes from its own package (Coop, the game's own modules), not the profile's copy.</summary>
    public const string ServerCopy = "server's own copy";

    /// <summary>An opt-in feature left off, as it is by default: hidden, but nothing anyone lost.</summary>
    public const string OptInOff = "opt-in off";

    /// <summary>An opt-in feature: shown when turned on, otherwise <see cref="OptInOff"/>, which reports don't list.</summary>
    public static bool OptIn(string key, bool on, string reason, params (string Name, object? Value)[] inputs) =>
        Record(key, on ? "shown" : OptInOff, reason, inputs);

    /// <summary>Whether an outcome took something away: anything not in <see cref="NormalOutcomes"/>.</summary>
    public static bool IsNotable(Decision decision) => !NormalOutcomes.Contains(decision.Outcome);
    public const string OldFileName = "decisions.old.jsonl";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Decision> LatestByKey = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<Decision> Changes = new();
    private static bool _rotated;

    private static readonly JsonSerializerOptions LineOptions = new() { WriteIndented = false };

    /// <summary>Raised after a choice's outcome or reason changes, outside the record's lock.</summary>
    public static event Action<Decision>? Changed;

    /// <summary>Where changes are appended: the app's logs folder, worked out at each write so a test's data folder is
    /// honoured. Set <see cref="FileOff"/> to keep the record in memory only.</summary>
    public static string FilePath => FilePathOverride ?? Path.Combine(ProfileStore.RootDir, "logs", FileName);

    /// <summary>Tests only: a file of their own, without moving the whole data folder under other tests.</summary>
    internal static string? FilePathOverride { get; set; }

    /// <summary>Keeps the record in memory only (tools that run without the app's data folder).</summary>
    public static bool FileOff { get; set; }

    /// <summary>Records a choice. Returns true when it differs from the last time it was recorded.</summary>
    public static bool Record(string key, string outcome, string reason, params (string Name, object? Value)[] inputs)
    {
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in inputs) values[name] = Format(value);
        var decision = new Decision(key, outcome, reason, values, DateTime.UtcNow);

        lock (Gate)
        {
            if (LatestByKey.TryGetValue(key, out var last) && Same(last, decision)) return false;
            LatestByKey[key] = decision;
            Changes.Enqueue(decision);
            while (Changes.Count > TrailCap) Changes.Dequeue();
            Append(decision);
        }

        // Each listener on its own: one that throws must not keep the rest (a Why? link elsewhere) from hearing it.
        foreach (var listener in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action<Decision>)listener)(decision); }
            catch { }
        }
        return true;
    }

    /// <summary>An option or section shown or hidden.</summary>
    public static bool Shown(string key, bool shown, string reason, params (string Name, object? Value)[] inputs) =>
        Record(key, shown ? "shown" : "hidden", reason, inputs);

    /// <summary>Something allowed or refused: a launch, a join, a button.</summary>
    public static bool Allowed(string key, bool allowed, string reason, params (string Name, object? Value)[] inputs) =>
        Record(key, allowed ? "allowed" : "refused", reason, inputs);

    /// <summary>The latest outcome of one choice, or null when it has not been made in this run.</summary>
    public static Decision? Latest(string key)
    {
        lock (Gate) return LatestByKey.TryGetValue(key, out var d) ? d : null;
    }

    /// <summary>The reason given the last time the choice was made, for a "Why?" link.</summary>
    public static string? Why(string key) => Latest(key)?.Reason;

    /// <summary>The latest outcome of every choice made in this run, by key.</summary>
    public static IReadOnlyList<Decision> Latest()
    {
        lock (Gate) return LatestByKey.Values.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>This run's changes, oldest first.</summary>
    public static IReadOnlyList<Decision> Trail()
    {
        lock (Gate) return Changes.ToList();
    }

    /// <summary>The report's <c>decisions.json</c>: every choice's latest outcome, then this run's changes.</summary>
    public static string ToJson() => JsonSerializer.Serialize(new { Latest = Latest(), Changes = Trail() },
        new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Forgets everything recorded in this run. For tests.</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            LatestByKey.Clear();
            Changes.Clear();
            _rotated = false;
        }
    }

    private static bool Same(Decision a, Decision b) =>
        a.Outcome == b.Outcome && a.Reason == b.Reason && a.Inputs.Count == b.Inputs.Count &&
        a.Inputs.All(kv => b.Inputs.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private static string Format(object? value) => value switch
    {
        null => "",
        bool b => b ? "true" : "false",
        string s => s,
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        System.Collections.IEnumerable list => string.Join(", ", list.Cast<object?>().Select(Format)),
        _ => value.ToString() ?? "",
    };

    private static void Append(Decision decision)
    {
        if (FileOff) return;
        var path = FilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!_rotated)
            {
                _rotated = true;
                var info = new FileInfo(path);
                if (info.Exists && info.Length > FileCap)
                    File.Move(path, Path.Combine(info.DirectoryName!, OldFileName), overwrite: true);
            }
            File.AppendAllText(path, JsonSerializer.Serialize(decision, LineOptions) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
