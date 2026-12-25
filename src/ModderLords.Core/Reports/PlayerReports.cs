using System.Text.RegularExpressions;
using ModderLords.Core.Testing;

namespace ModderLords.Core.Reports;

/// <summary>
/// Decides whether the player's own game, started from ModderLords, crashed, and builds the report.
///
/// A crash is what the engine's watchdog says ("Crash occurred" in <c>watchdog_log_&lt;pid&gt;.txt</c>), or an exit
/// with an exception code (0xC0000005, 0xE0434352, ...). Closing the game, Alt+F4, Ctrl+C or ending it in Task Manager
/// is not a crash. The reason is the exception the watchdog names (<see cref="CrashWatch.ExceptionName"/>), else the
/// exit code; the signature is the last exception with a stack trace in the game's own log, scrubbed like a server's.
/// </summary>
public static partial class GameSessionReport
{
    /// <summary>The game's log lines read for a signature: the end of the log, where a crash is.</summary>
    public const int LogLinesRead = 4000;

    private const int CtrlC = unchecked((int)0xC000013A);

    /// <summary>
    /// True when the exit code is an exception: an NTSTATUS error (0xC.......) or a software exception such as the
    /// CLR's 0xE0434352. Not Ctrl+C, and not -1, which is what ending the process gives.
    /// </summary>
    public static bool IsExceptionExit(int exitCode) => exitCode != CtrlC && ((uint)exitCode >> 28) is 0xC or 0xE && exitCode != -1;

    /// <summary>
    /// The report, or null when the game did not crash. <paramref name="watchdogLog"/> is the text of the game's
    /// watchdog log, if it wrote one; <paramref name="gameLog"/> the lines of its <c>rgl_log_&lt;pid&gt;.txt</c>.
    /// </summary>
    public static ServerReport? Build(int exitCode, TimeSpan ran, string? watchdogLog, IEnumerable<string>? gameLog,
        ReportVersions versions, IEnumerable<ReportedMod> mods)
    {
        var watchdogSawIt = watchdogLog?.Contains(CrashWatch.CrashLine, StringComparison.Ordinal) == true;
        if (!watchdogSawIt && !IsExceptionExit(exitCode)) return null;

        var named = watchdogLog is null ? null : CrashWatch.ExceptionName(watchdogLog);
        var reason = named is not null && ReasonRx().IsMatch(named) && named.Length <= 200 ? named : "exit " + ExitText(exitCode);

        ReportSignature? signature = null;
        if (gameLog is not null)
        {
            var watch = new ServerSessionWatch();
            foreach (var line in gameLog.TakeLast(LogLinesRead)) watch.Observe(line);
            signature = watch.LastSignature;
        }
        var (list, clean, seconds) = Scrub(mods, versions, ran);
        return new ServerReport(ServerReport.CurrentSchema, ServerReport.GameCrash, reason, signature, exitCode, seconds, clean, list);
    }

    /// <summary>The mod list, versions and length as the worker takes them: what <see cref="ServerSessionWatch.Finish"/> does.</summary>
    internal static (List<ReportedMod> Mods, ReportVersions Versions, int Seconds) Scrub(IEnumerable<ReportedMod> mods, ReportVersions versions, TimeSpan ran) => (
        mods.Select(m => ServerReportScrubber.ModId(m.Id) is { } id ? new ReportedMod(id, ServerReportScrubber.Version(m.Version)) : null)
            .OfType<ReportedMod>().Take(ServerReport.MaxMods).ToList(),
        new ReportVersions(ServerReportScrubber.Version(versions.ModderLords), ServerReportScrubber.Version(versions.Coop), ServerReportScrubber.Version(versions.Game)),
        (int)Math.Clamp(ran.TotalSeconds, 0, 366 * 86400));

    private static string ExitText(int code) => code is >= -1 and < 256 ? code.ToString() : "0x" + code.ToString("X8");

    // What the worker allows in a reason.
    [GeneratedRegex(@"^[A-Za-z0-9_.,:()\-+ ]+$")]
    private static partial Regex ReasonRx();
}

/// <summary>
/// Reads the hosted server's console for Coop's join-check refusals and says which mods differed.
///
/// Coop's server logs one warning per refused join: "Join validation denied for peer N (address): ModuleValidation;
/// client build ..., server build ...; reason", where the reason lists each difference, joined by " | ":
/// <list type="bullet">
/// <item>"To join the server the module 'Name' (Id) with version 'v' is required." The player lacks it.</item>
/// <item>"Wrong version of module 'Name' (Id) detected. Server uses 'a', client uses 'b'."</item>
/// <item>"Server does not support module 'Name' (Id)." The player runs a mod the server does not.</item>
/// </list>
/// Only the ids and versions are taken. The peer, its address and the module's display name are never kept.
/// <see cref="Observe"/> runs on the engine's output thread.
/// </summary>
public static partial class JoinRefusalWatch
{
    /// <summary>
    /// Any join Coop refused, whatever it said. The mismatches are the differences ModderLords understands, and are
    /// what a report sends; Coop has refused joins whose mod lists matched (a mod's own kingdom decision types), and
    /// those passed unseen when only the list wordings counted.
    /// </summary>
    /// <param name="Kind">Coop's word for it: ModuleValidation, BuildMismatch...</param>
    /// <param name="CodeRoots">Mods whose code the player runs and the server does not, by the namespace their types are in.</param>
    /// <param name="Reason">Coop's own words for a mods refusal, without addresses, shortened. Null for other kinds.</param>
    public sealed record Refusal(string Kind, IReadOnlyList<ReportedMismatch> Mismatches, IReadOnlyList<string> CodeRoots, string? Reason)
    {
        /// <summary>The same refusal again, from a player who keeps trying.</summary>
        public string Key => Mismatches.Count > 0 ? JoinRefusalWatch.Key(Mismatches) : $"{Kind}|{string.Join(",", CodeRoots)}|{(CodeRoots.Count > 0 ? "" : Reason)}";
    }

    /// <summary>The refusal in one console line, or null when it is not one. Notes it in the decision record.</summary>
    public static Refusal? ObserveAny(string line)
    {
        var m = DeniedRx().Match(line);
        if (!m.Success) return null;
        var kind = m.Groups["kind"].Value;
        if (Observe(line) is { } listed) return new Refusal(kind, listed, [], null);   // noted there
        if (kind != "ModuleValidation")
        {
            Support.DecisionRecord.Allowed("server.join", false, $"Coop refused a player: {kind}.", ("kind", kind));
            return new Refusal(kind, [], [], null);
        }
        var roots = ClientOnlyTypeRx().Matches(line).Select(t => ServerReportScrubber.ModId(t.Groups["root"].Value)).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToList();
        var text = AddressRx().Replace(line[(m.Index + m.Length)..], "[address]");
        // Coop puts both build numbers before the reason; they are the same here and say nothing.
        var build = text.LastIndexOf("server build ", StringComparison.Ordinal);
        var end = build < 0 ? -1 : text.IndexOf(';', build);
        if (end >= 0) text = text[(end + 1)..];
        text = text.Trim(' ', ';', '"');
        if (text.Length > 300) text = text[..300] + "...";
        Support.DecisionRecord.Allowed("server.join", false, roots.Count > 0
                ? $"Coop refused a player: their game runs code from {string.Join(", ", roots)} that this server does not."
                : "Coop refused a player over their mods: " + text,
            ("kind", kind), ("reason", text));
        return new Refusal(kind, [], roots, text);
    }

    [GeneratedRegex(@"Join validation denied for peer \d+ \([^)]*\): (?<kind>\w{1,60})")]
    private static partial Regex DeniedRx();

    [GeneratedRegex(@"This client syncs [\w ]{1,60} type '(?<root>[A-Za-z_]\w{0,80})[.'][^|]{0,300}?the server does not")]
    private static partial Regex ClientOnlyTypeRx();

    [GeneratedRegex(@"\b\d{1,3}(?:\.\d{1,3}){3}(?::\d+)?\b")]
    private static partial Regex AddressRx();

    /// <summary>The differences in one console line, or null when it is not a join refused over the mods.</summary>
    public static IReadOnlyList<ReportedMismatch>? Observe(string line)
    {
        if (!line.Contains("Join validation denied", StringComparison.Ordinal) || !line.Contains("ModuleValidation", StringComparison.Ordinal)) return null;
        var found = new List<ReportedMismatch>();
        foreach (Match m in RequiredRx().Matches(line)) Add(found, m, m.Groups["v"].Value, null);
        foreach (Match m in WrongVersionRx().Matches(line)) Add(found, m, m.Groups["s"].Value, m.Groups["c"].Value);
        foreach (Match m in UnsupportedRx().Matches(line)) Add(found, m, null, null);
        if (found.Count == 0) return null;
        var list = found.DistinctBy(f => f.Id, StringComparer.OrdinalIgnoreCase).Take(ServerReport.MaxMismatches).ToList();
        ModderLords.Core.Support.DecisionRecord.Allowed("server.join", false,
            "Coop refused a player because their mods don't match the server's: " + string.Join("; ", list.Select(Describe)) + ".",
            list.Select((m, i) => ($"{i + 1:D2}", (object?)Describe(m))).ToArray());
        return list;
    }

    private static string Describe(ReportedMismatch m) =>
        m.Server is null && m.Client is null ? $"{m.Id} (not allowed)"
        : m.Client is null ? $"{m.Id} {m.Server} (the player lacks it)"
        : $"{m.Id} (server {m.Server ?? "?"}, player {m.Client})";

    /// <summary>The report for one refused join: the server's mods and versions, and what differed.</summary>
    public static ServerReport Report(IReadOnlyList<ReportedMismatch> mismatches, TimeSpan serverRan, ReportVersions versions, IEnumerable<ReportedMod> serverMods)
    {
        var (list, clean, seconds) = GameSessionReport.Scrub(serverMods, versions, serverRan);
        return new ServerReport(ServerReport.CurrentSchema, ServerReport.JoinRefused, Reason, null, 0, seconds, clean, list,
            Mismatches: mismatches.Take(ServerReport.MaxMismatches).ToList());
    }

    /// <summary>The one reason a join-refused report gives: Coop's module check, the only refusal reported.</summary>
    public const string Reason = "module validation";

    /// <summary>
    /// The modules ModderLords itself installs on players' games: ModderLords.Compat and the standalone co-op compat
    /// modules. A player never updates these by hand, so a difference in one means their ModderLords is older or newer
    /// than the host's, or the game was started without it (Steam, the game's launcher), which skips the install.
    /// Kept in step with LaunchSession's SyncModuleId and CompanionModules by a test.
    /// </summary>
    public static readonly IReadOnlySet<string> LauncherModules =
        new HashSet<string>(["ModderLords.Compat", "BellumCivile.CoopCompat", "BetterEconomy.CoopCompat"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The differences in modules ModderLords installs (<see cref="LauncherModules"/>); empty when none.</summary>
    public static IReadOnlyList<ReportedMismatch> FromModderLords(IEnumerable<ReportedMismatch> mismatches) =>
        mismatches.Where(m => LauncherModules.Contains(m.Id)).ToList();

    /// <summary>One difference as the player reads it: "ModderLords.Compat (server v0.1.67, player v0.1.66)".</summary>
    public static string Describe(ReportedMismatch m, string thisSide = "player") =>
        $"{m.Id} (server {m.Server ?? "none"}, {thisSide} {m.Client ?? "none"})";

    /// <summary>The same differences, in any order, are one key: a player trying again is not a new report.</summary>
    public static string Key(IEnumerable<ReportedMismatch> mismatches) =>
        string.Join("\n", mismatches.Select(m => $"{m.Id}@{m.Server}@{m.Client}").Order(StringComparer.Ordinal));

    private static void Add(List<ReportedMismatch> found, Match m, string? server, string? client)
    {
        // "'Name' (Id)", or "'Id'" when the module has no other name.
        var raw = m.Groups["id"].Success ? m.Groups["id"].Value : m.Groups["name"].Value;
        if (raw.Equals("Coop", StringComparison.Ordinal) || ServerReportScrubber.ModId(raw) is not { } id) return;
        found.Add(new ReportedMismatch(id, ServerReportScrubber.Version(server), ServerReportScrubber.Version(client)));
    }

    // The name may hold an apostrophe ("Andy's Tweaks"), so it ends where Coop's own text goes on.
    private const string Module = @"module '(?<name>[^\n]{1,200}?)'(?: \((?<id>[^()]{1,200})\))?(?=\.| with version | detected\.)";

    [GeneratedRegex(@"the " + Module + @" with version '(?<v>[^']{0,80})' is required")]
    private static partial Regex RequiredRx();

    [GeneratedRegex(@"Wrong version of " + Module + @" detected\. Server uses '(?<s>[^']{0,80})', client uses '(?<c>[^']{0,80})'")]
    private static partial Regex WrongVersionRx();

    [GeneratedRegex(@"Server does not support " + Module)]
    private static partial Regex UnsupportedRx();
}
