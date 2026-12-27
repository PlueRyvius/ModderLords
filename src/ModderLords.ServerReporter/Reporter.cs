using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using ModderLords.Core.Logs;
using ModderLords.Core.Reports;
using ModderLords.Core.Support;

namespace ModderLords.ServerReporter;

/// <summary>
/// Sends a Live Server's finished runs, each once: the report the app would send for a server it hosts
/// (<see cref="ServerSessionWatch"/>, over the run's kept log), the joins it refused, and after a crash or failed start
/// the logs, without asking. What could not be sent is tried again at the next call. Then says whether the server is up.
/// </summary>
public sealed class Reporter(HttpClient http, LiveServerSettings settings, string data, Action<string> say, Func<DateTimeOffset>? clock = null)
{
    /// <summary>As the app (HostViewModel): refused joins reported per run, each distinct set of differences once.</summary>
    public const int MaxRefusals = 5;

    /// <summary>A run that still cannot be sent after this long is left alone; its log stays on the machine.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(2);

    /// <summary>Between two tries for the same run: each reads its whole log again.</summary>
    public static readonly TimeSpan TryAgainAfter = TimeSpan.FromMinutes(10);

    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);

    public async Task SendRunsAsync()
    {
        foreach (var run in RunFolder.Waiting(data))
        {
            var tried = Path.Combine(run.Folder, run.Id + ".tried");
            if (File.Exists(tried) && _now() - File.GetLastWriteTimeUtc(tried) < TryAgainAfter) continue;
            string? outcome;
            try { outcome = await SendRunAsync(run); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { say($"run {run.Id}: {ex.Message}"); outcome = null; }
            if (outcome is null && _now() - run.Ended > GiveUpAfter) outcome = "not sent: tried for two days";
            if (outcome is null)
            {
                File.WriteAllText(tried, "");
                File.SetLastWriteTimeUtc(tried, _now().UtcDateTime);
                continue;
            }
            File.WriteAllText(run.Done, outcome + "\n");
            File.Delete(tried);
            say($"run {run.Id}: {outcome}");
        }
    }

    /// <summary>What was done about a run, or null to try again later.</summary>
    private async Task<string?> SendRunAsync(FinishedRun run)
    {
        if (run.Lost) return "nothing sent: the machine went down with it";
        if (!File.Exists(run.Info) || ServerRunInfo.Parse(File.ReadAllText(run.Info)) is not { } info) return "nothing sent: what it ran is not known";
        // The revision that ran, which an update may have replaced since.
        var mark = LiveServerSettings.ReadMark(run.Live) is { } was && was.Server == settings.Mark.Server ? was : settings.Mark;

        var watch = new ServerSessionWatch();
        var refusals = new Dictionary<string, IReadOnlyList<ReportedMismatch>>(StringComparer.Ordinal);
        var stopped = run.StoppedBySystem;
        using (var log = RunFolder.Open(run.Log))
            while (await log.ReadLineAsync() is { } line)
            {
                if (line.StartsWith(RunFolder.StopLine, StringComparison.Ordinal)) { stopped = true; watch.Stopping(); }
                watch.Observe(line);
                if (refusals.Count < MaxRefusals && JoinRefusalWatch.Observe(line) is { } mismatches) refusals.TryAdd(JoinRefusalWatch.Key(mismatches), mismatches);
            }

        var ran = run.Ended - run.Started;
        var failure = watch.ReachedServing ? null : LoadFailure(run);
        var report = watch.Finish(run.ExitCode, stopped, ran, info.Versions, info.Mods, failure?.ExceptionType);
        // Each part is remembered as it is sent, so trying again after a failure half way sends nothing twice.
        var sent = new SentParts(run);
        foreach (var (key, mismatches) in refusals)
            if (!await sent.OnceAsync("join " + Hash(key), async () => (await PostAsync(JoinRefusalWatch.Report(mismatches, ran, info.Versions, info.Mods) with { Live = mark })).Sent)) return null;
        if (report is null) return refusals.Count == 0 ? "nothing to report" : $"sent {refusals.Count} refused join(s)";

        string? id = sent.Value("report");
        if (id is null)
        {
            var result = await PostAsync(report with { Live = mark });
            if (!result.Sent) return null;
            sent.Add("report", id = result.Id ?? "none");
        }
        if (!report.CanTakeLogs || !ServerReportClient.IsBundleId(id)) return $"sent: {report.Kind}";

        // One upload for each error in a revision: the same crash again adds a count, not another ZIP.
        var error = Hash($"{mark.Server}\n{mark.Revision}\n{report.Kind}\n{report.Reason}\n{report.Signature?.Type}\n{string.Join("\n", report.Signature?.Frames ?? [])}");
        var uploaded = Path.Combine(RunFolder.In(data), "uploaded.txt");
        if (File.Exists(uploaded) && File.ReadLines(uploaded).Contains(error)) return $"sent: {report.Kind} (its logs were sent for the same error before)";
        var zip = Path.Combine(Path.GetTempPath(), $"modderlords-{Guid.NewGuid():N}.zip");
        try
        {
            RunLogs.Pack(run, info, mark, data, zip);
            var upload = await ServerReportClient.UploadBundleAsync(http, settings.Endpoint, id, zip);
            if (!upload.Sent)
            {
                say($"run {run.Id}: logs not sent: {upload.Message}");
                return null;
            }
        }
        finally { File.Delete(zip); }
        File.AppendAllText(uploaded, error + "\n");
        return $"sent: {report.Kind}, with its logs ({id})";
    }

    private async Task<ServerReportResult> PostAsync(ServerReport report)
    {
        var result = await ServerReportClient.SendAsync(http, settings.Endpoint, report);
        if (!result.Sent) say($"{report.Kind} report not sent: {result.Message}");
        return result;
    }

    /// <summary>The error the engine's own log gives for a mod that failed to load, which the console never shows.</summary>
    private SubModuleLoadFailure? LoadFailure(FinishedRun run)
    {
        SubModuleLoadFailure? last = null;
        foreach (var file in RunLogs.EngineLogs(data, run))
        {
            using var reader = RunFolder.Open(file);
            while (reader.ReadLine() is { } line) last = SubModuleLoadFailure.Parse(line) ?? last;
        }
        return last;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    // ---- status ------------------------------------------------------------------------------------------

    /// <summary>How much of the end of the log is read for the player count: the adapter prints it every few seconds.</summary>
    private const long StatusTail = 512 * 1024;

    /// <summary>
    /// Sends whether the server is up and how many are playing. <paramref name="state"/> is systemd's view; a server
    /// that runs but does not serve yet is "starting".
    /// </summary>
    public async Task<bool> SendStatusAsync(string state)
    {
        int? players = null;
        if (state == "up")
        {
            var log = Path.Combine(data, "server.log");
            if (!Serving(log)) state = "starting";
            else players = Players(log);
        }
        try
        {
            using var timeout = new CancellationTokenSource(ServerReportClient.Timeout);
            using var response = await http.PostAsJsonAsync(StatusUri(settings.Endpoint), new Status(settings.Mark.Server, settings.Mark.Revision, state, players), timeout.Token);
            if (response.StatusCode == HttpStatusCode.OK) return true;
            say($"status not sent: the report server answered {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { say("status not sent: could not reach the report server"); }
        return false;
    }

    public static Uri StatusUri(Uri endpoint) => new(endpoint.AbsoluteUri.TrimEnd('/') + "/live");

    private static bool Serving(string log)
    {
        if (!File.Exists(log)) return false;
        using var reader = RunFolder.Open(log);
        while (reader.ReadLine() is { } line) if (line.Contains("SERVING", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>The last count the Coop adapter printed (Settings sync on), or null when it never did.</summary>
    internal static int? Players(string log)
    {
        using var reader = RunFolder.Open(log);
        if (reader.BaseStream.Length > StatusTail) reader.BaseStream.Seek(-StatusTail, SeekOrigin.End);
        int? last = null;
        while (reader.ReadLine() is { } line)
            if (PerfLineParser.TryParse(line, DateTimeOffset.MinValue) is { } perf)
                last = perf.Kind switch { PerfKind.Players => perf.Count("count"), PerfKind.Net => perf.Count("peers"), _ => null } ?? last;
        return last is { } n ? Math.Clamp(n, 0, ServerReport.MaxPeakPlayers) : null;
    }

    private sealed record Status(
        [property: JsonPropertyName("server")] string Server,
        [property: JsonPropertyName("revision")] int Revision,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("players"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Players);

    /// <summary>The parts of a run already sent, one "name=value" a line, in a file beside the run.</summary>
    private sealed class SentParts(FinishedRun run)
    {
        private readonly string _file = Path.Combine(run.Folder, run.Id + ".sent");

        public string? Value(string name) => !File.Exists(_file) ? null
            : File.ReadLines(_file).FirstOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

        public void Add(string name, string value) => File.AppendAllText(_file, $"{name}={value}\n");

        public async Task<bool> OnceAsync(string name, Func<Task<bool>> send)
        {
            if (Value(name) is not null) return true;
            if (!await send()) return false;
            Add(name, "sent");
            return true;
        }
    }
}
