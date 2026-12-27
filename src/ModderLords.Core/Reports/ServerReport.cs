using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModderLords.Core.Logs;

namespace ModderLords.Core.Reports;

/// <summary>
/// An automatic report about a hosted server that crashed, failed to start, desynced, ran cleanly or refused a player
/// whose mods differed, or about the player's own game crashing, sent to ModderLords' worker
/// (<c>worker/compat-intake</c>, src/reports.js) so we learn which mods and mod sets break without anyone submitting
/// anything. On by default; the host turns it off on the Server tab (<see cref="Profiles.UiState.SendServerReports"/>).
///
/// What it holds is the whole list, and the worker refuses anything else: the mod list with versions in load order,
/// the ModderLords, Coop and game versions, the kind of event with a short reason, the exception type and up to five
/// method names (<see cref="ServerReportScrubber"/>), the exit code and how long the server ran, and for a clean
/// session (<see cref="Clean"/>) the most players it had at once. Never Steam ids, player or hero names, save names,
/// IPs, machine or user names, paths, exception messages or log text. Logs go only with the host's Yes for that one
/// crash (<see cref="ServerReportClient.UploadBundleAsync"/>).
/// </summary>
public sealed record ServerReport(
    [property: JsonPropertyName("schema")] int Schema,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("signature")] ReportSignature? Signature,
    [property: JsonPropertyName("exitCode")] int ExitCode,
    [property: JsonPropertyName("sessionSeconds")] int SessionSeconds,
    [property: JsonPropertyName("versions")] ReportVersions Versions,
    [property: JsonPropertyName("mods")] IReadOnlyList<ReportedMod> Mods,
    [property: JsonPropertyName("peakPlayers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PeakPlayers = null,
    [property: JsonPropertyName("mismatches"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ReportedMismatch>? Mismatches = null,
    [property: JsonPropertyName("live"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LiveServerMark? Live = null)
{
    public const int CurrentSchema = 1;
    public const string Crash = "crash";
    public const string Desync = "desync";
    public const string FailedStart = "failed-start";

    /// <summary>
    /// A session that ended without a problem (the host's Stop, a scheduled restart, or a clean exit) after it was
    /// serving. Counted so crashes become crash rates: no reason, no signature, and the most players it had at once
    /// when the server said (<see cref="PeakPlayers"/>, sent with this kind only).
    /// </summary>
    public const string Clean = "clean";

    /// <summary>
    /// The player's own game, started from ModderLords (Play or Launch client), crashed. <see cref="Mods"/> is the
    /// game's load order and the versions are the game's and its Coop's (<see cref="GameSessionReport"/>).
    /// </summary>
    public const string GameCrash = "game-crash";

    /// <summary>
    /// The hosted server refused a player because Coop's join check found their mods differ. <see cref="Mods"/> is the
    /// server's list and <see cref="Mismatches"/> names which mods differed and how, sent with this kind only
    /// (<see cref="JoinRefusalWatch"/>). Nothing about the player.
    /// </summary>
    public const string JoinRefused = "join-refused";

    /// <summary>The kinds the app offers to send the logs for once the report is sent (the worker's BUNDLE_KINDS).</summary>
    [JsonIgnore]
    public bool CanTakeLogs => Kind is Crash or FailedStart or GameCrash;

    /// <summary>The same limits as the worker's MAX.</summary>
    public const int MaxMods = 400, MaxFrames = 5, MaxIdLength = 100, MaxVersionLength = 40, MaxTypeLength = 120, MaxFrameLength = 200, MaxPeakPlayers = 1000,
        MaxMismatches = 50;
}

/// <summary>
/// Which Live Server a report is from, and the revision of its mods. Only such a server sends it, and the worker takes
/// it only with that server's key. No host's or player's report ever has one.
/// </summary>
public sealed record LiveServerMark(
    [property: JsonPropertyName("server")] string Server,
    [property: JsonPropertyName("revision")] int Revision);

/// <summary>
/// One mod Coop's join check found different: its id, the server's version and the player's. A version is null when
/// that side does not run the mod at all, or Coop did not say.
/// </summary>
public sealed record ReportedMismatch(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("server")] string? Server,
    [property: JsonPropertyName("client")] string? Client);

/// <summary>An exception's type and the methods at the top of its stack. Never its message.</summary>
public sealed record ReportSignature(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("frames")] IReadOnlyList<string> Frames);

public sealed record ReportVersions(
    [property: JsonPropertyName("modderLords")] string? ModderLords,
    [property: JsonPropertyName("coop")] string? Coop,
    [property: JsonPropertyName("game")] string? Game);

/// <summary>One module the server ran. Its place in <see cref="ServerReport.Mods"/> is its place in the load order.</summary>
public sealed record ReportedMod(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("version")] string? Version);

/// <summary>
/// Makes text safe to report by keeping only what the worker allows: identifiers and method signatures, never a path,
/// quote or free text. Paths are cut before the character filter, so "Foo() in C:\Users\me\Foo.cs:line 3" is "Foo()".
/// </summary>
public static partial class ServerReportScrubber
{
    /// <summary>A stack frame as a method name: no " in path:line", no IL offsets, Harmony's "::" as ".". Null when nothing is left.</summary>
    public static string? Frame(string frame)
    {
        var t = frame.Trim();
        if (t.StartsWith("at ", StringComparison.Ordinal)) t = t[3..];
        var cut = InPathRx().Match(t);
        if (cut.Success) t = t[..cut.Index];
        t = IlOffsetRx().Replace(t, "").Replace("::", ".");
        return Keep(t, FrameChar, ServerReport.MaxFrameLength);
    }

    /// <summary>An exception type, such as System.NullReferenceException. Null when it is not one.</summary>
    public static string? Type(string type)
    {
        var t = type.Trim();
        return t.Length is > 0 and <= ServerReport.MaxTypeLength && TypeRx().IsMatch(t) ? t : null;
    }

    /// <summary>A module id; characters the worker would refuse become '_'. Null when nothing is left.</summary>
    public static string? ModId(string? id) => Keep(id, IdChar, ServerReport.MaxIdLength, '_');

    /// <summary>
    /// The mod list as a server report sends it: each id and version scrubbed, ids with nothing left dropped, at most
    /// <see cref="ServerReport.MaxMods"/>. <see cref="CrashStats.ModSetHash"/> hashes the same list, so it matches the worker.
    /// </summary>
    public static List<ReportedMod> Mods(IEnumerable<ReportedMod> mods) =>
        mods.Select(m => ModId(m.Id) is { } id ? new ReportedMod(id, Version(m.Version)) : null)
            .OfType<ReportedMod>().Take(ServerReport.MaxMods).ToList();

    /// <summary>A version; anything but letters, digits and ._-+ becomes '_'. Null when empty.</summary>
    public static string? Version(string? version) => Keep(version, VersionChar, ServerReport.MaxVersionLength, '_');

    private static bool FrameChar(char c) => char.IsAsciiLetterOrDigit(c) || "_.`+<>[](), &*|$-".Contains(c);
    private static bool IdChar(char c) => char.IsLetterOrDigit(c) || "_.-+ ()'&".Contains(c);
    private static bool VersionChar(char c) => char.IsAsciiLetterOrDigit(c) || "_.-+ ".Contains(c);

    private static string? Keep(string? text, Func<char, bool> allowed, int max, char? replacement = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var sb = new StringBuilder(Math.Min(text.Length, max));
        foreach (var c in text.Trim())
        {
            if (sb.Length == max) break;
            if (allowed(c)) sb.Append(c);
            else if (replacement is { } r) sb.Append(r);
        }
        var result = WhitespaceRx().Replace(sb.ToString(), " ").Trim();
        return result.Length == 0 ? null : result;
    }

    // " in C:\...", " in /home/...", " in <guid>:0" and anything after it.
    [GeneratedRegex(@"\s+in\s+(?:[A-Za-z]:[\\/]|[\\/]|<|\S+[\\/]).*$")]
    private static partial Regex InPathRx();

    [GeneratedRegex(@"\s*\[0x[0-9A-Fa-f]+\]")]
    private static partial Regex IlOffsetRx();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.`+]*$")]
    private static partial Regex TypeRx();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRx();
}

/// <summary>
/// Watches one server run's console and, when it ends, says whether it is worth a report and builds it.
///
/// Crash: the server exited on its own with an error after reaching SERVING. Failed start: it exited with an error
/// before. Desync: it kept running (or the host stopped it) but logged an exception with a stack trace while serving,
/// before the host asked it to stop. Exceptions after <see cref="Stopping"/> are shutdown noise: Coop 0.1.8 shuts the
/// Steam game server down while its tunnel still polls, which logs one InvalidOperationException on every stop.
/// Coop's server prints no message of its own when players' worlds drift apart; a synced change whose handler throws
/// on the server is how they do, so that is what counts. Two kinds are left out, since neither can part the worlds:
/// one logged as a warning or below (whoever logged it caught it and went on), and a failed web call (the host's
/// internet; Coop's own traffic does not use System.Net.Http). Clean: it was serving and ended without any of those, which
/// is what turns the others into rates. Exits that are setup problems rather than mod problems (terms not accepted, a
/// modified Coop, War Sails settings, a creation pass stopping itself) are never reported, and neither is a run stopped
/// before it served. A world creation whose engine died is watched the same way and is a failed start.
///
/// <see cref="Observe"/> runs on the engine's output thread; <see cref="Finish"/> after the process has exited.
/// </summary>
public sealed partial class ServerSessionWatch
{
    private readonly object _gate = new();
    private bool _serving;
    private bool _stopping;
    private string? _openType;
    private bool _openWhileServing;
    private bool _handledHeader; // the line before was a log header of warning level or below
    private readonly List<string> _openFrames = new();
    private ReportSignature? _last;
    private ReportSignature? _firstWhileServing;
    private int _servingExceptions;
    private int? _peakPlayers;

    public bool ReachedServing { get { lock (_gate) return _serving; } }

    /// <summary>The last exception with its frames seen so far, scrubbed; what a game crash reads from the game's log.</summary>
    public ReportSignature? LastSignature { get { lock (_gate) { Close(); return _last; } } }

    /// <summary>The last exception already finished, leaving one still being read open (to list every exception in a log).</summary>
    internal ReportSignature? LastClosed { get { lock (_gate) return _last; } }

    /// <summary>The most players connected at once, from the Coop adapter's perf lines (Settings sync on); null when it never said.</summary>
    public int? PeakPlayers { get { lock (_gate) return _peakPlayers; } }

    /// <summary>Exceptions with a stack trace logged after SERVING.</summary>
    public int ServingExceptions { get { lock (_gate) return _servingExceptions; } }

    /// <summary>Exit codes that mean the host's setup, not a mod: see ExitCodeExplainer.</summary>
    public static readonly IReadOnlySet<int> SetupExitCodes = new HashSet<int> { 4, 6, 9, 10, 11, 12, int.MinValue };

    private const int CtrlC = unchecked((int)0xC000013A);

    /// <summary>The host (or a scheduled restart) asked the server to stop: exceptions from here on are not counted.</summary>
    public void Stopping()
    {
        lock (_gate) _stopping = true;
    }

    public void Observe(string line)
    {
        lock (_gate)
        {
            if (line.Contains("SERVING", StringComparison.Ordinal)) _serving = true;
            if (line.Contains(PerfLineParser.Prefix, StringComparison.Ordinal))
            {
                var perf = PerfLineParser.TryParse(line, DateTimeOffset.MinValue);
                var players = perf?.Kind switch { PerfKind.Players => perf.Count("count"), PerfKind.Net => perf.Count("peers"), _ => null };
                if (players is >= 0) _peakPlayers = Math.Min(Math.Max(_peakPlayers ?? 0, players.Value), ServerReport.MaxPeakPlayers);
                return;
            }
            var frame = FrameRx().Match(line);
            if (frame.Success)
            {
                if (_openType is not null && _openFrames.Count < ServerReport.MaxFrames && ServerReportScrubber.Frame(frame.Groups[1].Value) is { } f)
                    _openFrames.Add(f);
                return;
            }
            if (line.Contains("--- End of", StringComparison.Ordinal)) return;
            var level = LevelRx().Match(line);
            if (level.Success) _handledHeader = level.Groups[1].Value is not ("ERR" or "FTL");
            var type = TypeLineRx().Match(line);
            if (type.Success && ServerReportScrubber.Type(type.Groups[1].Value) is { } t)
            {
                // An inner exception ("---> X: ...") comes before any frame and owns the frames that follow, so it
                // replaces the outer type; a type after frames is a new exception.
                if (_openType is not null && _openFrames.Count > 0)
                {
                    Close();
                    if (!level.Success) _handledHeader = false; // the header was the last exception's
                }
                if (_openType is null) _openWhileServing = _serving && !_stopping && !_handledHeader;
                _openType = t;
                return;
            }
            Close();
            if (!level.Success) _handledHeader = false;
        }
    }

    private void Close()
    {
        if (_openType is null) return;
        var signature = new ReportSignature(_openType, _openFrames.ToArray());
        _last = signature;
        if (_openWhileServing && _openFrames.Count > 0 && !IsWebCall(_openFrames))
        {
            _servingExceptions++;
            _firstWhileServing ??= signature;
        }
        _openType = null;
        _openFrames.Clear();
    }

    /// <summary>
    /// The report for this run, or null when there is nothing to report. <paramref name="stopRequested"/> is true when
    /// the host (or a scheduled restart) stopped the server, so whatever exit code that produced is not a crash.
    /// <paramref name="loadFailureType"/> is the exception type the engine's own log gives for a mod that failed to load
    /// (<see cref="Support.SubModuleLoadFailure"/>): the error behind a failed start, which the console never shows.
    /// Only the type is taken; its message names files on the host's PC.
    /// </summary>
    public ServerReport? Finish(int exitCode, bool stopRequested, TimeSpan ran, ReportVersions versions, IEnumerable<ReportedMod> mods,
        string? loadFailureType = null)
    {
        string kind;
        string? reason;
        ReportSignature? signature;
        int? peak = null;
        lock (_gate)
        {
            Close();
            if (SetupExitCodes.Contains(exitCode)) return null;
            var stopped = stopRequested || exitCode == 0 || exitCode == CtrlC;
            if (!stopped)
            {
                kind = _serving ? ServerReport.Crash : ServerReport.FailedStart;
                reason = "exit " + ExitText(exitCode);
                signature = _last;
                // The console's own trace of the same exception says more (its methods), so it stays when there is one.
                if (!_serving && loadFailureType is not null && ServerReportScrubber.Type(loadFailureType) is { } failed
                    && !(_last is { Frames.Count: > 0 } last && ShortName(last.Type) == ShortName(failed)))
                    signature = new ReportSignature(failed, []);
            }
            else if (_servingExceptions > 0)
            {
                kind = ServerReport.Desync;
                reason = _servingExceptions == 1 ? "1 exception while serving" : $"{Math.Min(_servingExceptions, 99999)} exceptions while serving";
                signature = _firstWhileServing;
            }
            else if (_serving)
            {
                kind = ServerReport.Clean;
                reason = null;
                signature = null;
                peak = _peakPlayers;
            }
            else return null;
        }
        var list = ServerReportScrubber.Mods(mods);
        var clean = new ReportVersions(ServerReportScrubber.Version(versions.ModderLords), ServerReportScrubber.Version(versions.Coop), ServerReportScrubber.Version(versions.Game));
        var seconds = (int)Math.Clamp(ran.TotalSeconds, 0, 366 * 86400);
        return new ServerReport(ServerReport.CurrentSchema, kind, reason, signature, exitCode, seconds, clean, list, peak);
    }

    // Thrown inside a web request: the first frame that is not .NET's task or socket plumbing is the web client's. A
    // request that timed out (#561) starts in System.Threading.Tasks. A mod's own code on top is the mod's exception.
    private static bool IsWebCall(IEnumerable<string> frames) =>
        frames.SkipWhile(f => Starts(f, "System.Threading.") || Starts(f, "System.Runtime.") || Starts(f, "System.Net.Sockets."))
            .FirstOrDefault() is { } first && (Starts(first, "System.Net.Security.") || Starts(first, "System.Net.Http."));

    private static bool Starts(string frame, string prefix) => frame.StartsWith(prefix, StringComparison.Ordinal);

    private static string ShortName(string type) => type[(type.LastIndexOf('.') + 1)..];

    private static string ExitText(int code) => code is >= -1 and < 256 ? code.ToString() : "0x" + code.ToString("X8");

    // "   at Foo.Bar(...)", with or without the engine's timestamp in front.
    [GeneratedRegex(@"^(?:\[[\d:.]+\]\s*)?\s*at\s+(\S.*)$")]
    private static partial Regex FrameRx();

    // The level in a log header: Coop writes "[() 21:43:13 WRN Some.Context] message", others "[21:10:03 WRN]" or "[ERR]".
    [GeneratedRegex(@"^\[[^\]]{0,40}?\b(VRB|DBG|INF|WRN|ERR|FTL)\b")]
    private static partial Regex LevelRx();

    // A namespaced exception type followed by ':' or the end of the line, as .NET writes them; also after "--->" or
    // "Unhandled exception." A bare "Exception" in a sentence has no namespace and is not one.
    [GeneratedRegex(@"(?:^|[\s>\]])((?:[A-Za-z_]\w*\.)+[A-Za-z_]\w*(?:Exception|Error))(?::|\s*$)")]
    private static partial Regex TypeLineRx();
}
