extern alias reporter;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModderLords.Core.Reports;
using ModderLords.Core.Support;
using ModderLords.Remote;
using reporter::ModderLords.ServerReporter;
using Mark = reporter::ModderLords.Core.Reports.LiveServerMark;

namespace ModderLords.Core.Tests;

/// <summary>
/// A Live Server's own reports (src/ModderLords.ServerReporter, run on the Linux machine), and the scripts that keep its
/// runs. The program is driven over folders laid out as finish.sh leaves them, against a stand-in for the worker.
/// </summary>
public sealed class LiveServerTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "ml-live-" + Guid.NewGuid().ToString("N"));
    private readonly Worker _worker = new();
    private readonly List<string> _said = [];
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public LiveServerTests() => Directory.CreateDirectory(Path.Combine(_data, "logs", "runs"));
    public void Dispose() { try { Directory.Delete(_data, true); } catch { } }

    private const string Crash = """
        [ModderLords] SERVING on port 4200
        [ModderLords] perf players count=3
        player Ragnar (76561198000000001) joined from 203.0.113.7:51234
        Unhandled exception. System.NullReferenceException: Object reference not set
           at Diplomacy.War.Tick() in C:\src\War.cs:line 12
        """;

    private void Run(string id, string log, string code = "exited", string status = "1", string result = "exit-code", int revision = 3, DateTimeOffset? ended = null)
    {
        var runs = Path.Combine(_data, "logs", "runs");
        var end = ended ?? _now.AddMinutes(-1);
        File.WriteAllText(Path.Combine(runs, id + ".log"), log);
        File.WriteAllText(Path.Combine(runs, id + ".info"), new ServerRunInfo(new ReportVersions("1.27.0", "0.1.9", "1.5.7"), [new("Native", "v1.5.7"), new("Diplomacy", "v1.2")]).ToJson());
        File.WriteAllText(Path.Combine(runs, id + ".live"), JsonSerializer.Serialize(new LiveServerMark("lab-rat-1", revision)));
        File.WriteAllText(Path.Combine(runs, id + ".run"), $"started={end.AddHours(-2).ToUnixTimeSeconds()}\nended={end.ToUnixTimeSeconds()}\nresult={result}\ncode={code}\nstatus={status}\n");
    }

    private Reporter NewReporter()
    {
        var http = new HttpClient(_worker);
        return new Reporter(http, new LiveServerSettings(new Uri("https://w.example/reports"), "key", new Mark("lab-rat-1", 9)), _data, _said.Add, () => _now);
    }

    private string? Done(string id) => File.Exists(Path.Combine(_data, "logs", "runs", id + ".done")) ? File.ReadAllText(Path.Combine(_data, "logs", "runs", id + ".done")).Trim() : null;

    [Fact]
    public async Task A_crash_is_reported_with_its_revision_and_its_logs_go_without_asking()
    {
        Run("r1", Crash);

        await NewReporter().SendRunsAsync();

        var report = Assert.Single(_worker.Reports);
        Assert.Equal("crash", report.GetProperty("kind").GetString());
        Assert.Equal(7200, report.GetProperty("sessionSeconds").GetInt32());
        // The revision that ran, not the one the server has moved on to since.
        Assert.Equal(3, report.GetProperty("live").GetProperty("revision").GetInt32());
        Assert.Equal("Diplomacy.War.Tick()", report.GetProperty("signature").GetProperty("frames")[0].GetString());
        Assert.DoesNotContain("Ragnar", report.GetRawText());
        Assert.Contains("Ragnar (76561198000000001) joined from 203.0.113.7:51234", _worker.Text(0, "logs/server.log"));
        Assert.Contains("with its logs", Done("r1"));

        await NewReporter().SendRunsAsync();
        Assert.Single(_worker.Reports);
    }

    [Fact]
    public async Task Passwords_and_keys_are_taken_out_of_the_logs()
    {
        File.WriteAllText(Path.Combine(_data, "launch.args"), "starter.dll\n/cooppassword\nhunter22\n");
        File.WriteAllText(Path.Combine(_data, "server-config.json"), """{ "Admin": { "AdminPassword": "letmein99" }, "Name": "Lab Rat" }""");
        Run("r1", "joined with hunter22\nadmin letmein99\ntoken: abcdef\nplayer Ragnar\n" + Crash);

        await NewReporter().SendRunsAsync();

        var log = _worker.Text(0, "logs/server.log");
        Assert.DoesNotContain("hunter22", log);
        Assert.DoesNotContain("letmein99", log);
        Assert.DoesNotContain("abcdef", log);
        Assert.Contains("player Ragnar", log);
    }

    [Fact]
    public async Task The_same_error_again_is_counted_but_its_logs_go_once_per_revision()
    {
        Run("r1", Crash); Run("r2", Crash); Run("r3", Crash, revision: 4);

        await NewReporter().SendRunsAsync();

        Assert.Equal(3, _worker.Reports.Count);
        Assert.Equal(2, _worker.Zips.Count);
    }

    [Theory]
    [InlineData("exited", "0", "success")]
    [InlineData("exited", "130", "success")]
    [InlineData("killed", "INT", "success")]
    public async Task A_stopped_server_is_a_clean_session(string code, string status, string result)
    {
        Run("r1", "SERVING\n[ModderLords] perf players count=5\n[ModderLords] stop requested\nSystem.InvalidOperationException: Steam is shut down\n   at Coop.Tunnel.Poll()\n", code, status, result);

        await NewReporter().SendRunsAsync();

        var report = Assert.Single(_worker.Reports);
        Assert.Equal("clean", report.GetProperty("kind").GetString());
        Assert.Equal(5, report.GetProperty("peakPlayers").GetInt32());
        Assert.Empty(_worker.Zips);
    }

    [Theory]
    [InlineData("killed", "KILL", 137)]
    [InlineData("dumped", "SEGV", 139)]
    [InlineData("dumped", "ABRT", 134)]
    public async Task A_killed_server_is_a_crash_with_the_exit_code_the_app_would_read(string code, string status, int exit)
    {
        Run("r1", "SERVING\n", code, status, "signal");
        await NewReporter().SendRunsAsync();
        Assert.Equal((exit, "crash"), (_worker.Reports[0].GetProperty("exitCode").GetInt32(), _worker.Reports[0].GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task A_setup_exit_and_a_run_the_machine_took_down_send_nothing()
    {
        Run("r1", "terms not accepted\n", status: ServerSessionWatch.SetupExitCodes.First(c => c > 0).ToString());
        Run("r2", "SERVING\n", code: "", status: "", result: "lost");
        await NewReporter().SendRunsAsync();
        Assert.Empty(_worker.Reports);
        Assert.NotNull(Done("r1"));
        Assert.NotNull(Done("r2"));
    }

    [Fact]
    public async Task A_mod_that_failed_to_load_is_named_from_the_engines_log()
    {
        Run("r1", "loading\n");
        Directory.CreateDirectory(Path.Combine(_data, "logs", "engine"));
        var engine = Path.Combine(_data, "logs", "engine", "rgl_log_12.txt");
        File.WriteAllText(engine, "[17:02:54.594] OnSubModuleLoad failed for Diplomacy (Diplomacy.dll): TypeLoadException: no such type\n");
        File.SetLastWriteTimeUtc(engine, _now.AddMinutes(-2).UtcDateTime);

        await NewReporter().SendRunsAsync();

        Assert.Equal("failed-start", _worker.Reports[0].GetProperty("kind").GetString());
        Assert.Equal("TypeLoadException", _worker.Reports[0].GetProperty("signature").GetProperty("type").GetString());
        Assert.Contains("OnSubModuleLoad failed", _worker.Text(0, "logs/engine/rgl_log_12.txt"));
    }

    [Fact]
    public async Task What_could_not_be_sent_is_tried_again_and_nothing_goes_twice()
    {
        Run("r1", Crash); Run("r2", "SERVING\n", status: "0", result: "success");
        _worker.RefuseUploads = true;

        await NewReporter().SendRunsAsync();
        Assert.Null(Done("r1"));
        Assert.NotNull(Done("r2")); // one run that cannot be sent does not hold the others up

        _worker.RefuseUploads = false;
        await NewReporter().SendRunsAsync();
        Assert.Empty(_worker.Zips); // too soon to read the whole log again

        _now += Reporter.TryAgainAfter;
        await NewReporter().SendRunsAsync();
        Assert.Single(_worker.Zips);
        Assert.Single(_worker.Reports, r => r.GetProperty("kind").GetString() == "crash");
        Assert.NotNull(Done("r1"));
    }

    [Fact]
    public async Task A_run_is_given_up_after_two_days()
    {
        _worker.Offline = true;
        Run("r1", Crash, ended: _now - TimeSpan.FromDays(3));
        await NewReporter().SendRunsAsync();
        Assert.StartsWith("not sent", Done("r1"));
    }

    [Fact]
    public void A_log_too_long_to_send_keeps_its_start_and_its_end()
    {
        // Text that does not compress, so the ZIP is as long as the log.
        var random = new Random(1);
        var noise = string.Concat(Enumerable.Range(0, 20_000).Select(_ => Convert.ToHexString(BitConverter.GetBytes(random.NextInt64())) + "\n"));
        Run("r1", "first line\n" + noise + "last line\n");
        var zip = Path.Combine(_data, "out.zip");

        RunLogs.Pack(RunFolder.Waiting(_data).Single(), Info, new Mark("lab-rat-1", 1), _data, zip, 100_000);

        Assert.True(new FileInfo(zip).Length <= 100_000);
        using var archive = ZipFile.OpenRead(zip);
        using var reader = new StreamReader(archive.GetEntry("logs/server.log")!.Open());
        var text = reader.ReadToEnd();
        Assert.StartsWith("first line", text);
        Assert.EndsWith("last line\n", text);
        Assert.Contains("left out here", text);
    }

    private static readonly reporter::ModderLords.Core.Reports.ServerRunInfo Info = new(new("1.27.0", "0.1.9", "1.5.7"), []);

    [Theory]
    [InlineData("up", "loading\n", "starting", null)]
    [InlineData("up", "SERVING\n[ModderLords] perf players count=2\n[ModderLords] perf players count=4\n", "up", 4)]
    [InlineData("down", "SERVING\n", "down", null)]
    public async Task The_status_says_whether_it_serves_and_how_many_play(string state, string log, string sent, int? players)
    {
        File.WriteAllText(Path.Combine(_data, "server.log"), log);
        Assert.True(await NewReporter().SendStatusAsync(state));
        var status = Assert.Single(_worker.Statuses);
        Assert.Equal(sent, status.GetProperty("state").GetString());
        Assert.Equal(players, status.TryGetProperty("players", out var n) ? n.GetInt32() : null);
        Assert.Equal(9, status.GetProperty("revision").GetInt32());
    }

    // ---- what the machine is given -----------------------------------------------------------------------

    [Fact]
    public void A_crash_restarts_the_server_but_a_setup_problem_does_not()
    {
        var unit = Scripts.Read("modderlords-coop@.service");
        Assert.Contains("\nRestart=on-failure\n", unit);
        var codes = Regex.Match(unit, @"\nRestartPreventExitStatus=([\d ]+)\n").Groups[1].Value.Split(' ').Select(int.Parse).Order();
        Assert.Equal(ServerSessionWatch.SetupExitCodes.Where(c => c > 0).Order(), codes);
    }

    [Fact]
    public void The_reports_run_only_where_there_is_a_key()
    {
        var layout = new RemoteLayout("lab");
        Assert.Contains($"\nConditionPathExists={layout.LiveKey.Replace("lab", "%i")}\n", Scripts.Read("modderlords-report@.service"));
        Assert.Equal(LinuxServerSetup.StopLine, RunFolder.StopLine);
        Assert.Contains($"echo \"{LinuxServerSetup.StopLine}\"", Scripts.Read("restart.sh"));
        Assert.Contains($"echo \"{LinuxServerSetup.StopLine}\"", Scripts.Read("stop.sh"));
        Assert.Contains($"grep -aqxF \"{LinuxServerSetup.StopLine}\"", Scripts.Read("report.sh"));
        Assert.Equal(Path.GetFileName(layout.LiveServerFile), RunFolder.LiveFile);
    }

    [Fact]
    public void The_reporter_is_carried_whole()
    {
        foreach (var name in Scripts.ReporterFiles)
        {
            using var file = Scripts.OpenReporterFile(name);
            Assert.True(file.Length > 100, name);
        }
    }

    [Theory]
    [InlineData("lab-rat-1", true)]
    [InlineData("Lab Rat", false)]
    [InlineData("-x", false)]
    [InlineData("", false)]
    public void A_live_servers_name_is_what_the_worker_takes(string name, bool ok) => Assert.Equal(ok, LinuxServerSetup.IsLiveServerName(name));

    [Fact]
    public void An_ordinary_report_says_nothing_of_a_live_server() =>
        Assert.DoesNotContain("live", JsonSerializer.Serialize(new ServerReport(1, "clean", null, null, 0, 1, new(null, null, null), [])));

    [Fact]
    public void What_everyone_else_sends_still_loses_names_and_addresses()
    {
        const string line = "76561198000000001 joined from 203.0.113.7";
        Assert.Equal(line, SupportRedactor.RedactSecrets(line, []));
        Assert.Equal("[REDACTED-STEAM-ID] joined from [REDACTED-IP]", new SupportRedactor(new Dictionary<string, string>(), []).Redact(line));
    }

    private sealed class Worker : HttpMessageHandler
    {
        public List<JsonElement> Reports { get; } = [];
        public List<JsonElement> Statuses { get; } = [];
        public List<byte[]> Zips { get; } = [];
        public bool Offline { get; set; }
        public bool RefuseUploads { get; set; }

        public string Text(int zip, string entry)
        {
            using var archive = new ZipArchive(new MemoryStream(Zips[zip]));
            using var reader = new StreamReader(archive.GetEntry(entry)!.Open());
            return reader.ReadToEnd();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Offline) throw new HttpRequestException("no network");
            var path = request.RequestUri!.AbsolutePath;
            var body = await request.Content!.ReadAsByteArrayAsync(ct);
            if (path.EndsWith("/bundle"))
            {
                if (RefuseUploads) return new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
                Zips.Add(body);
                return new(HttpStatusCode.Created) { Content = new StringContent("{\"id\":\"7k2m-q9xd-0hfa-3wvz\"}") };
            }
            var json = JsonDocument.Parse(body).RootElement.Clone();
            if (path.EndsWith("/live")) { Statuses.Add(json); return new(HttpStatusCode.OK); }
            Reports.Add(json);
            var logs = json.GetProperty("kind").GetString() is "crash" or "failed-start";
            return new(HttpStatusCode.Created) { Content = new StringContent(logs ? "{\"id\":\"7k2m-q9xd-0hfa-3wvz\"}" : "{}") };
        }
    }
}
