using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModderLords.Core.Testing;

/// <summary>A mod a suite requires, with the version that ran (null when the profile did not have it, or it has none).</summary>
public sealed record TestHistoryMod(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("version")] string? Version);

/// <summary>
/// One line of the results history: one suite in one launch of a run (docs/INGAME-TEST-HARNESS.md, "Results history").
/// </summary>
public sealed record TestHistoryEntry
{
    /// <summary>The line's format; <see cref="TestHistory.Version"/> when written. A reader skips versions it does not know.</summary>
    [JsonPropertyName("v")] public int V { get; init; }
    /// <summary>The launch's run id, which is its folder under the tests folder (kept for the newest 50 runs only).</summary>
    [JsonPropertyName("run")] public string Run { get; init; } = "";
    /// <summary>When the launch ended, UTC.</summary>
    [JsonPropertyName("at"), JsonConverter(typeof(TestHistory.StampConverter))] public DateTimeOffset At { get; init; }
    /// <summary>The suite's test module; "" for a suite file that names none.</summary>
    [JsonPropertyName("module")] public string Module { get; init; } = "";
    /// <summary>The suite's own name; an upgrade suite's copy is <c>suite@version</c>.</summary>
    [JsonPropertyName("suite")] public string Suite { get; init; } = "";
    /// <summary><c>module/suite</c>, or the suite's name alone when it has no module: what <see cref="TestHistory.Latest"/> keys on.</summary>
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    /// <summary><see cref="TestHistory.Pass"/>, <see cref="TestHistory.Fail"/> or <see cref="TestHistory.Skipped"/>: the suite's own steps only.</summary>
    [JsonPropertyName("result")] public string Result { get; init; } = "";
    [JsonPropertyName("game")] public string? Game { get; init; }
    /// <summary>Null in single player.</summary>
    [JsonPropertyName("coop")] public string? Coop { get; init; }
    [JsonPropertyName("modderlords")] public string? ModderLords { get; init; }
    /// <summary><see cref="TestHistory.SinglePlayerMode"/> or <see cref="TestHistory.CoopMode"/>, as a suite's "mode" names them.</summary>
    [JsonPropertyName("mode")] public string Mode { get; init; } = "";
    [JsonPropertyName("pc")] public string Pc { get; init; } = "";
    [JsonPropertyName("mods")] public IReadOnlyList<TestHistoryMod> Mods { get; init; } = [];
    /// <summary>
    /// The launch's closing <c>end</c> check ran and did not pass. It cannot say which suite the error came from, so
    /// it is on every line of the launch and no line's <see cref="Result"/> changes.
    /// </summary>
    [JsonPropertyName("endFailed")] public bool EndFailed { get; init; }
    /// <summary>
    /// The launch failed in a way no suite's steps and not the <c>end</c> check show: a check the launcher makes itself
    /// (<c>harness.newPlayer</c>), or Coop's smoke report failing after every step passed (a crash, a fatal Coop error).
    /// </summary>
    [JsonPropertyName("launchFailed")] public bool LaunchFailed { get; init; }

    /// <summary>What a reader counts as passed: the suite's own steps passed, and nothing failed the launch around it.</summary>
    [JsonIgnore] public bool Passed => Result == TestHistory.Pass && !EndFailed && !LaunchFailed;
}

/// <summary>
/// The results history (decision 18): one JSON Lines file, <c>history.jsonl</c>, that every run appends to, one line
/// per suite and launch. The run folders are pruned to the newest 50 (<see cref="TestRunRetention"/>) and their
/// reports name suites without their module; this file is never pruned and names them in full, so the last result of
/// each suite can be read back. Its folder can be a share that several PCs write to.
/// </summary>
public static class TestHistory
{
    public const int Version = 1;
    public const string FileName = "history.jsonl";
    /// <summary>Names the history's folder, when <c>test --history-dir</c> does not.</summary>
    public const string FolderVariable = "MODDERLORDS_TEST_HISTORY_DIR";

    /// <summary>Every step of the suite passed (a step marked known-failing that failed counts as passed, as in the report).</summary>
    public const string Pass = "pass";
    /// <summary>A step of the suite failed, gave no result (a crash or hang), or passed while marked known-failing.</summary>
    public const string Fail = "fail";
    /// <summary>
    /// The suite did not run to an answer: the run stopped before it (a game crashed or never joined), or was
    /// cancelled before or part way through it with nothing failed.
    /// </summary>
    public const string Skipped = "skipped";

    public const string SinglePlayerMode = "singleplayer";
    public const string CoopMode = "coop";

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Where the history is: <paramref name="option"/> (<c>--history-dir</c>), else <see cref="FolderVariable"/>, else
    /// <paramref name="testsFolder"/> (the tests folder the run folders are in).
    /// </summary>
    public static string Folder(string? option, string testsFolder, Func<string, string?>? environment = null)
    {
        if (!string.IsNullOrWhiteSpace(option)) return option.Trim();
        var fromEnvironment = (environment ?? Environment.GetEnvironmentVariable)(FolderVariable);
        return string.IsNullOrWhiteSpace(fromEnvironment) ? testsFolder : fromEnvironment.Trim();
    }

    public static string ModuleQualified(string module, string suite) => module.Length > 0 ? $"{module}/{suite}" : suite;

    /// <summary>
    /// The lines for one launch: one per suite in <paramref name="suites"/>, in their order. The closing <c>end</c>
    /// check is not a suite and gets no line of its own.
    /// </summary>
    /// <param name="report">The launch's report.</param>
    /// <param name="suites">The suites the launch was made of (one, for a suite run as it is).</param>
    /// <param name="mods">The profile's mods: id → the version that loads (null when unknown), as suite requirements read them.</param>
    /// <param name="launchExitCode">The launch's own exit code: not 0 with every step passed means Coop's smoke report failed.</param>
    public static IReadOnlyList<TestHistoryEntry> Entries(TestReport report, IReadOnlyList<TestPlan> suites,
        IReadOnlyDictionary<string, string?> mods, bool singlePlayer, int launchExitCode, string pc)
    {
        static bool Bad(StepReport s) => s.Outcome is StepOutcome.Fail or StepOutcome.UnexpectedPass or StepOutcome.NoResult;
        // A run of several suites tags every step with its suite; a suite run as it is (API v1) tags none.
        var composed = report.Steps.Any(s => s.Suite.Length > 0);
        var endFailed = report.Steps.Any(s => s.Suite == SuiteSelection.EndSuite && Bad(s));
        var launchFailed = (composed && report.Steps.Any(s => s.Suite.Length == 0 && Bad(s))) || (launchExitCode != 0 && report.Passed);
        // The sides agree on these unless a player's game is out of date; the server's is the one the world ran on.
        var versions = report.Versions.TryGetValue("server", out var server) ? server
            : report.Versions.TryGetValue(TestPlan.GameSide, out var game) ? game
            : report.Versions.Values.FirstOrDefault();
        string? VersionOf(string key) => versions is not null && versions.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
        var at = (report.Started + report.Duration).ToUniversalTime();

        var entries = new List<TestHistoryEntry>();
        foreach (var suite in suites)
        {
            var steps = report.Steps.Where(s => composed ? s.Suite == suite.Name : true).ToList();
            // Steps skipped with none failed: the run stopped before the suite, or was cancelled part way through it,
            // which says nothing about it. (A failure skips the rest of its suite, and Fail has seen it by then.)
            var result = steps.Any(Bad) ? Fail
                : steps.Count == 0 || steps.Any(s => s.Outcome == StepOutcome.Skipped) ? Skipped
                : Pass;
            entries.Add(new TestHistoryEntry
            {
                V = Version,
                Run = report.RunId,
                At = at,
                Module = suite.Module,
                Suite = suite.Name,
                Name = ModuleQualified(suite.Module, suite.Name),
                Result = result,
                Game = VersionOf("game"),
                Coop = singlePlayer ? null : VersionOf("coop"),
                ModderLords = VersionOf("modderlords"),
                Mode = singlePlayer ? SinglePlayerMode : CoopMode,
                Pc = pc,
                Mods = suite.Requires.Select(r => new TestHistoryMod(r.Id, mods.TryGetValue(r.Id, out var version) ? version : null)).ToList(),
                EndFailed = endFailed,
                LaunchFailed = launchFailed,
            });
        }
        return entries;
    }

    /// <summary>One entry as its line, without the line break.</summary>
    public static string Line(TestHistoryEntry entry) => JsonSerializer.Serialize(entry, Json);

    /// <summary>
    /// Appends <paramref name="entries"/> to the history in <paramref name="folder"/> (made when missing) as whole
    /// lines. The file is held for the write, with others still free to read it, so two PCs writing to a shared folder
    /// never mix or lose a line: a writer that finds it held tries again for a few seconds. (Opening it for append and
    /// sharing the write is not enough: each writer then writes where the file ended when it opened it, over the
    /// other's lines.) Never throws: null when written, else why not, for the run to say. A run does not fail because
    /// its history could not be written.
    /// </summary>
    public static string? Append(string folder, IReadOnlyList<TestHistoryEntry> entries, int attempts = 40, TimeSpan? wait = null)
    {
        if (entries.Count == 0) return null;
        var path = Path.Combine(folder, FileName);
        try
        {
            var bytes = new UTF8Encoding(false).GetBytes(string.Concat(entries.Select(e => Line(e) + "\n")));
            Directory.CreateDirectory(folder);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.None);
                    // A writer that died part way through a line left no line break: these lines start on their own.
                    var broken = false;
                    if (stream.Length > 0)
                    {
                        stream.Seek(-1, SeekOrigin.End);
                        broken = stream.ReadByte() != '\n';
                    }
                    stream.Seek(0, SeekOrigin.End);
                    if (broken) stream.WriteByte((byte)'\n');
                    stream.Write(bytes, 0, bytes.Length);
                    return null;
                }
                // Held by another writer (a sharing violation), or a share that did not answer this time.
                catch (IOException ex) when (attempt < attempts && ex is not (DirectoryNotFoundException or FileNotFoundException or PathTooLongException))
                {
                    Thread.Sleep(wait ?? TimeSpan.FromMilliseconds(100));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            return $"the results history was not written ({path}): {ex.Message}";
        }
    }

    /// <summary>
    /// Every entry in <paramref name="folder"/>'s history, in file order. A missing file is no entries. A line that is
    /// not a whole entry (half written, damaged, not JSON) or is of a format this build does not know is left out.
    /// </summary>
    public static IReadOnlyList<TestHistoryEntry> Read(string folder)
    {
        var entries = new List<TestHistoryEntry>();
        try
        {
            var path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) return entries;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
                if (Parse(line) is { } entry) entries.Add(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
        return entries;
    }

    /// <summary>One line as an entry; null for a line that is not one, or of another format version.</summary>
    public static TestHistoryEntry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            var entry = JsonSerializer.Deserialize<TestHistoryEntry>(line, Json);
            if (entry is null || entry.V != Version) return null;
            if (entry.Suite is not { Length: > 0 } || entry.Result is not (Pass or Fail or Skipped) || entry.Module is null) return null;
            // The name is made again from its parts, so a reader's key never depends on how a line spelt it.
            return entry with { Name = ModuleQualified(entry.Module, entry.Suite), Mods = entry.Mods ?? [], Run = entry.Run ?? "", Mode = entry.Mode ?? "", Pc = entry.Pc ?? "" };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or FormatException) { return null; }
    }

    /// <summary>
    /// The newest entry of each suite, by <c>module/suite</c>. Newest is the latest <see cref="TestHistoryEntry.At"/>,
    /// and of two at the same time the later line. A <see cref="Skipped"/> entry says nothing about the suite, so it
    /// never replaces a result; it is a suite's latest only when it never had one.
    /// </summary>
    public static IReadOnlyDictionary<string, TestHistoryEntry> Latest(IEnumerable<TestHistoryEntry> entries)
    {
        var latest = new Dictionary<string, TestHistoryEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (!latest.TryGetValue(entry.Name, out var have)) { latest[entry.Name] = entry; continue; }
            var ran = entry.Result != Skipped;
            var hadRun = have.Result != Skipped;
            if (ran != hadRun) { if (ran) latest[entry.Name] = entry; continue; }
            if (entry.At >= have.At) latest[entry.Name] = entry;
        }
        return latest;
    }

    /// <summary>Writes a time as <see cref="Stamp"/> does; reads any ISO 8601 time.</summary>
    public sealed class StampConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateTimeOffset.TryParse(reader.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
                ? at : throw new JsonException("not a time");

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteStringValue(Stamp(value));
    }

    /// <summary>The time as the history writes it, to the second: "2026-12-28T05:10:30Z".</summary>
    public static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
