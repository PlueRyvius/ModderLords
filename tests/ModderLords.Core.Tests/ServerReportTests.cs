using System.Net;
using System.Text;
using System.Text.Json;
using ModderLords.Core.Profiles;
using ModderLords.Core.Reports;

namespace ModderLords.Core.Tests;

/// <summary>
/// Automatic crash and desync reports (ServerReport, worker/compat-intake/src/reports.js). What matters most is what
/// is NOT in them: these feed a console full of personal details through and check none of it comes out.
/// </summary>
public sealed class ServerReportTests
{
    private static readonly ReportVersions Versions = new("1.11.0", "v0.1.8", "v1.3.4");
    private static readonly ReportedMod[] Mods = [new("Native", "v1.3.4"), new("Bannerlord.Harmony", "v2.3.3.207"), new("Diplomacy", "v1.2.13")];

    // A console with everything a report must never carry: Windows and Unix user paths, a Steam id, an IP, a player's
    // hero, a save name, a machine name, and exception messages that quote them.
    private static readonly string[] PersonalConsole =
    [
        @"[12:00:01] Loading save 'Andy_Kingdom_Campaign' from C:\Users\AndyH\Documents\Mount and Blade II Bannerlord\Game Saves\Andy_Kingdom_Campaign.sav",
        "[12:00:02] Steam user 76561198012345678 (AndyTheGreat) on DESKTOP-ANDYPC",
        "[12:00:05] [DedicatedServer] SERVING on 0.0.0.0:7777",
        "[12:01:00] Player AndyTheGreat connected from 203.0.113.42:51234",
        "[12:05:00 ERR] Failed to handle NetworkPartyMoved for hero 'Lord Andy of Vlandia'",
        "System.NullReferenceException: Object reference not set to an instance of an object. Hero 'Lord Andy of Vlandia' save 'Andy_Kingdom_Campaign'",
        @"   at Diplomacy.Behaviors.WarExhaustionBehavior.OnTick(Hero hero) in C:\Users\AndyH\source\repos\Diplomacy\WarExhaustionBehavior.cs:line 42",
        @"   at DMD<TaleWorlds.CampaignSystem.Campaign::Tick>(Campaign this) [0x00012] in /home/andy/build/Campaign.cs:0",
        "   at Coop.Core.Server.Services.<>c__DisplayClass5_0.<Handle>b__0()",
        "[12:05:01] still serving",
    ];

    private static string Json(ServerReport r) => JsonSerializer.Serialize(r);

    /// <summary>The report as text with nothing escaped, so a check for '\' or a name sees what the worker will store.</summary>
    private static string Readable(ServerReport r) =>
        JsonSerializer.Serialize(r, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    [Fact]
    public void A_report_carries_nothing_personal_and_no_paths()
    {
        var watch = new ServerSessionWatch();
        foreach (var line in PersonalConsole) watch.Observe(line);
        var report = watch.Finish(0, stopRequested: true, TimeSpan.FromMinutes(90), Versions, Mods);

        Assert.NotNull(report);
        Assert.Equal(ServerReport.Desync, report!.Kind);
        var json = Readable(report);
        foreach (var personal in new[] { "Andy", "andy", "Users", "home", "76561198012345678", "203.0.113.42", "DESKTOP", "Vlandia", "Campaign.sav",
                     "Kingdom", "Object reference", ".cs", "line 42", "C:", "\\", "0x00012" })
            Assert.DoesNotContain(personal, json);
        // Short names (one letter on some PCs) would match anything; the support report draws the same line.
        if (Environment.UserName.Length >= 4) Assert.DoesNotContain(Environment.UserName, json, StringComparison.OrdinalIgnoreCase);
        if (Environment.MachineName.Length >= 4) Assert.DoesNotContain(Environment.MachineName, json, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("System.NullReferenceException", report.Signature!.Type);
        Assert.Equal(["Diplomacy.Behaviors.WarExhaustionBehavior.OnTick(Hero hero)", "DMD<TaleWorlds.CampaignSystem.Campaign.Tick>(Campaign this)",
            "Coop.Core.Server.Services.<>c__DisplayClass5_0.<Handle>b__0()"], report.Signature.Frames);
        Assert.Equal(5400, report.SessionSeconds);
    }

    [Fact]
    public void The_payload_has_exactly_the_agreed_fields()
    {
        var watch = new ServerSessionWatch();
        foreach (var line in PersonalConsole) watch.Observe(line);
        using var doc = JsonDocument.Parse(Json(watch.Finish(0, true, TimeSpan.FromSeconds(1), Versions, Mods)!));
        var root = doc.RootElement;
        Assert.Equal(["exitCode", "kind", "mods", "reason", "schema", "sessionSeconds", "signature", "versions"], root.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["frames", "type"], root.GetProperty("signature").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["coop", "game", "modderLords"], root.GetProperty("versions").EnumerateObject().Select(p => p.Name).Order());
        foreach (var mod in root.GetProperty("mods").EnumerateArray())
            Assert.Equal(["id", "version"], mod.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["Native", "Bannerlord.Harmony", "Diplomacy"], root.GetProperty("mods").EnumerateArray().Select(m => m.GetProperty("id").GetString()));
        Assert.Equal(1, root.GetProperty("schema").GetInt32());
    }

    [Theory]
    [InlineData(@"Foo.Bar() in C:\Users\someone\src\Foo.cs:line 3", "Foo.Bar()")]
    [InlineData(@"at Foo.Bar(String path) in D:\Mods\x.cs:line 9", "Foo.Bar(String path)")]
    [InlineData("Foo.Bar () [0x0001a] in <8a7e3c2f1b>:0", "Foo.Bar ()")]
    [InlineData("Foo.Bar() in /home/someone/x.cs:12", "Foo.Bar()")]
    [InlineData(@"Foo.Bar() in \\server\share\x.cs:line 1", "Foo.Bar()")]
    [InlineData("System.Collections.Generic.Dictionary`2.FindValue(TKey key)", "System.Collections.Generic.Dictionary`2.FindValue(TKey key)")]
    [InlineData("Foo.Bar(\"quoted 'text'\")", "Foo.Bar(quoted text)")]
    public void Frames_lose_their_paths(string frame, string expected) => Assert.Equal(expected, ServerReportScrubber.Frame(frame));

    [Fact]
    public void Mod_ids_and_versions_keep_only_what_the_worker_allows()
    {
        Assert.Equal("Diplomacy", ServerReportScrubber.ModId("Diplomacy"));
        Assert.Equal("骑砍中文模组", ServerReportScrubber.ModId("骑砍中文模组"));
        Assert.Equal("C__Users_x", ServerReportScrubber.ModId(@"C:\Users\x"));
        Assert.Equal("v1.2.3_beta", ServerReportScrubber.Version("v1.2.3/beta"));
        Assert.Null(ServerReportScrubber.Version("  "));
        Assert.Equal(ServerReport.MaxIdLength, ServerReportScrubber.ModId(new string('a', 300))!.Length);
        Assert.Null(ServerReportScrubber.Type("System.Exception: with a message"));
    }

    [Fact]
    public void A_crash_after_serving_is_a_crash_with_the_last_exception()
    {
        var watch = new ServerSessionWatch();
        watch.Observe("[DedicatedServer] SERVING");
        watch.Observe("Unhandled exception. System.InvalidOperationException: Collection was modified");
        watch.Observe("   at System.Collections.Generic.List`1.Enumerator.MoveNext()");
        watch.Observe("   at Some.Mod.Behavior.DailyTick()");
        var r = watch.Finish(unchecked((int)0xE0434352), false, TimeSpan.FromSeconds(61.7), Versions, Mods)!;
        Assert.Equal(ServerReport.Crash, r.Kind);
        Assert.Equal("exit 0xE0434352", r.Reason);
        Assert.Equal("System.InvalidOperationException", r.Signature!.Type);
        Assert.Equal(2, r.Signature.Frames.Count);
        Assert.Equal(61, r.SessionSeconds);
    }

    [Fact]
    public void An_inner_exception_owns_the_frames_that_follow_it()
    {
        var watch = new ServerSessionWatch();
        watch.Observe("System.Reflection.TargetInvocationException: Exception has been thrown by the target of an invocation.");
        watch.Observe(" ---> System.IO.FileNotFoundException: Could not load file or assembly 'X'");
        watch.Observe("   at Mod.SubModule.OnSubModuleLoad()");
        watch.Observe("   --- End of inner exception stack trace ---");
        var r = watch.Finish(2, false, TimeSpan.Zero, Versions, Mods)!;
        Assert.Equal(ServerReport.FailedStart, r.Kind);
        Assert.Equal("exit 2", r.Reason);
        Assert.Equal("System.IO.FileNotFoundException", r.Signature!.Type);
        Assert.Equal(["Mod.SubModule.OnSubModuleLoad()"], r.Signature.Frames);
    }

    [Fact]
    public void Clean_stops_after_serving_are_clean_sessions_and_setup_problems_are_not_reported()
    {
        ServerReport? Run(int code, bool stop, bool serving = true)
        {
            var w = new ServerSessionWatch();
            if (serving) w.Observe("SERVING");
            return w.Finish(code, stop, TimeSpan.FromMinutes(1), Versions, Mods);
        }
        Assert.Equal(ServerReport.Clean, Run(0, false)!.Kind);
        Assert.Equal(ServerReport.Clean, Run(-1, true)!.Kind);                          // the host pressed Stop and the engine was killed
        Assert.Equal(ServerReport.Clean, Run(unchecked((int)0xC000013A), false)!.Kind);  // Ctrl+C
        Assert.Null(Run(0, true, serving: false));                                      // stopped before it ever served: nothing to count
        Assert.Null(Run(-1, true, serving: false));
        foreach (var setup in new[] { 4, 6, 9, 10, 11, 12 })
        {
            Assert.Null(Run(setup, false, serving: false));
            Assert.Null(Run(setup, false));
        }
        Assert.Equal(ServerReport.FailedStart, Run(-1, false, serving: false)!.Kind);
        Assert.Null(Run(-1, false, serving: false)!.Signature);
    }

    [Fact]
    public void A_clean_session_carries_no_reason_or_error_and_the_most_players_it_had()
    {
        var watch = new ServerSessionWatch();
        foreach (var line in PersonalConsole.Where(l => !l.StartsWith("System.") && !l.TrimStart().StartsWith("at "))) watch.Observe(line);
        Assert.Null(watch.PeakPlayers);
        watch.Observe("[ModderLords] perf players count=2");
        watch.Observe("[ModderLords] perf net peers=5 upKbps=12.5 downKbps=3.0");
        watch.Observe("[ModderLords] perf players count=1");
        watch.Observe("[ModderLords] perf players count=junk");
        Assert.Equal(5, watch.PeakPlayers);
        var report = watch.Finish(0, stopRequested: true, TimeSpan.FromHours(3), Versions, Mods)!;

        Assert.Equal(ServerReport.Clean, report.Kind);
        Assert.False(report.CanTakeLogs);
        Assert.Null(report.Reason);
        Assert.Null(report.Signature);
        Assert.Equal(5, report.PeakPlayers);
        Assert.Equal(3 * 3600, report.SessionSeconds);
        using var doc = JsonDocument.Parse(Json(report));
        Assert.Equal(["exitCode", "kind", "mods", "peakPlayers", "reason", "schema", "sessionSeconds", "signature", "versions"],
            doc.RootElement.EnumerateObject().Select(p => p.Name).Order());
        var json = Readable(report);
        foreach (var personal in new[] { "Andy", "andy", "Users", "76561198012345678", "203.0.113.42", "DESKTOP", "Vlandia", "Kingdom", "C:", "\\" })
            Assert.DoesNotContain(personal, json);
    }

    [Fact]
    public void The_player_peak_is_sent_with_clean_sessions_only_and_stays_in_range()
    {
        var crashed = new ServerSessionWatch();
        crashed.Observe("SERVING");
        crashed.Observe("[ModderLords] perf players count=4");
        var crash = crashed.Finish(3, false, TimeSpan.FromMinutes(1), Versions, Mods)!;
        Assert.Equal(ServerReport.Crash, crash.Kind);
        Assert.True(crash.CanTakeLogs);
        Assert.Null(crash.PeakPlayers);
        Assert.DoesNotContain("peakPlayers", Json(crash));

        var busy = new ServerSessionWatch();
        busy.Observe("SERVING");
        busy.Observe("[ModderLords] perf players count=99999");
        busy.Observe("[ModderLords] perf players count=-3");
        Assert.Equal(ServerReport.MaxPeakPlayers, busy.Finish(0, true, TimeSpan.FromMinutes(1), Versions, Mods)!.PeakPlayers);

        var quiet = new ServerSessionWatch();
        quiet.Observe("SERVING");
        var noPeak = quiet.Finish(0, true, TimeSpan.FromMinutes(1), Versions, Mods)!;
        Assert.Null(noPeak.PeakPlayers);
        Assert.DoesNotContain("peakPlayers", Json(noPeak));
    }

    [Fact]
    public void An_exception_before_serving_or_without_a_stack_is_not_a_desync()
    {
        var w = new ServerSessionWatch();
        w.Observe("System.Exception: thrown while loading");
        w.Observe("   at Mod.Load()");
        w.Observe("SERVING");
        w.Observe("Warning: TaleWorlds.Library.SomeError");
        w.Observe("done");
        Assert.Equal(0, w.ServingExceptions);
        Assert.Equal(ServerReport.Clean, w.Finish(0, true, TimeSpan.FromHours(1), Versions, Mods)!.Kind);
    }

    [Fact]
    public void Reports_are_on_by_default_and_turning_them_off_is_remembered()
    {
        var dir = Directory.CreateTempSubdirectory("ml-reports-");
        try
        {
            var path = Path.Combine(dir.FullName, "ui-state.json");
            Assert.True(new UiState().SendServerReports);
            Assert.True(UiStateStore.LoadFrom(path).SendServerReports, "no state file yet");
            File.WriteAllText(path, "{ \"Theme\": \"Dark\" }");
            Assert.True(UiStateStore.LoadFrom(path).SendServerReports, "a state file from before the setting existed");
            File.WriteAllText(path, JsonSerializer.Serialize(new UiState { SendServerReports = false }));
            Assert.False(UiStateStore.LoadFrom(path).SendServerReports);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("off", false)]
    [InlineData("0", false)]
    [InlineData("http://localhost:8787/reports", true)]
    [InlineData("http://example.com/reports", false)]
    public void The_endpoint_is_https_or_this_PC_and_can_be_switched_off(string? variable, bool sends) =>
        Assert.Equal(sends, ServerReportClient.EndpointFor(variable) is not null);

    private sealed class Handler(HttpStatusCode status, string answer = "{}") : HttpMessageHandler
    {
        public List<string> Sent { get; } = new();
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<byte[]> Bodies { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            var body = await request.Content!.ReadAsByteArrayAsync(ct);
            Bodies.Add(body);
            Sent.Add(Encoding.UTF8.GetString(body));
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }

    [Theory]
    [InlineData("{\"stored\":true,\"id\":\"7k2m-q9xd-0hfa-3wvz\"}", "7k2m-q9xd-0hfa-3wvz")]
    [InlineData("{\"stored\":true}", null)]
    [InlineData("{\"stored\":true,\"id\":\"../../summary\"}", null)]
    [InlineData("{\"stored\":true,\"id\":42}", null)]
    [InlineData("not json", null)]
    public async Task The_id_to_attach_logs_to_is_taken_only_in_the_workers_own_form(string answer, string? id)
    {
        var report = new ServerReport(1, ServerReport.Crash, "exit 3", null, 3, 10, Versions, Mods);
        var result = await ServerReportClient.SendAsync(new HttpClient(new Handler(HttpStatusCode.Created, answer)), new Uri("http://localhost/reports"), report);
        Assert.True(result.Sent);
        Assert.Equal(id, result.Id);
    }

    [Fact]
    public async Task Logs_are_posted_as_a_zip_to_their_report_or_on_their_own()
    {
        var zip = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(zip, [0x50, 0x4b, 0x03, 0x04, 1, 2, 3]);
            var endpoint = new Uri("http://localhost:8787/reports");
            var handler = new Handler(HttpStatusCode.Created, "{\"id\":\"7k2m-q9xd-0hfa-3wvz\",\"report\":true}");
            var linked = await ServerReportClient.UploadBundleAsync(new HttpClient(handler), endpoint, "7k2m-q9xd-0hfa-3wvz", zip);
            Assert.True(linked.Sent);
            Assert.Equal("7k2m-q9xd-0hfa-3wvz", linked.Id);
            Assert.Equal("http://localhost:8787/reports/7k2m-q9xd-0hfa-3wvz/bundle", handler.Requests[0].RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
            Assert.Equal("application/zip", handler.Requests[0].Content!.Headers.ContentType!.MediaType);
            Assert.Equal(File.ReadAllBytes(zip), handler.Bodies[0]);

            var alone = await ServerReportClient.UploadBundleAsync(new HttpClient(handler), endpoint, null, zip);
            Assert.True(alone.Sent);
            Assert.Equal("http://localhost:8787/reports/bundles", handler.Requests[1].RequestUri!.AbsoluteUri);

            var refused = await ServerReportClient.UploadBundleAsync(new HttpClient(new Handler(HttpStatusCode.Conflict, "{\"error\":\"The logs for this report were already sent.\"}")),
                endpoint, "7k2m-q9xd-0hfa-3wvz", zip);
            Assert.False(refused.Sent);
            Assert.Contains("already sent", refused.Message);

            var unused = new Handler(HttpStatusCode.Created);
            Assert.False((await ServerReportClient.UploadBundleAsync(new HttpClient(unused), endpoint, "../summary", zip)).Sent);
            using (var big = File.OpenWrite(zip)) big.SetLength(ServerReportClient.MaxBundleBytes + 1);
            Assert.False((await ServerReportClient.UploadBundleAsync(new HttpClient(unused), endpoint, null, zip)).Sent);
            Assert.Empty(unused.Requests);
        }
        finally { File.Delete(zip); }
    }

    [Theory]
    [InlineData(HttpStatusCode.Created, true)]
    [InlineData(HttpStatusCode.UnprocessableEntity, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    public async Task Sending_posts_the_report_as_json(HttpStatusCode status, bool sent)
    {
        var handler = new Handler(status);
        var report = new ServerReport(1, ServerReport.Crash, "exit 3", null, 3, 10, Versions, Mods);
        var result = await ServerReportClient.SendAsync(new HttpClient(handler), new Uri("http://localhost/reports"), report);
        Assert.Equal(sent, result.Sent);
        Assert.Equal(Json(report), Assert.Single(handler.Sent));
    }

    [Fact]
    public void The_workers_limits_match_the_apps()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ModderLords.slnx"))) dir = dir.Parent;
        var js = File.ReadAllText(Path.Combine(dir!.FullName, "worker", "compat-intake", "src", "reports.js"));
        Assert.Contains($"export const SCHEMA = {ServerReport.CurrentSchema};", js);
        Assert.Contains($"mods: {ServerReport.MaxMods},", js);
        Assert.Contains($"idLength: {ServerReport.MaxIdLength},", js);
        Assert.Contains($"versionLength: {ServerReport.MaxVersionLength},", js);
        Assert.Contains($"typeLength: {ServerReport.MaxTypeLength},", js);
        Assert.Contains($"frames: {ServerReport.MaxFrames},", js);
        Assert.Contains($"frameLength: {ServerReport.MaxFrameLength},", js);
        Assert.Contains($"peakPlayers: {ServerReport.MaxPeakPlayers},", js);
        Assert.Contains($"bundleBytes: {ServerReportClient.MaxBundleBytes / (1024 * 1024)} * 1024 * 1024,", js);
        Assert.Contains("export const BUNDLE_KINDS = [\"crash\", \"failed-start\", \"game-crash\"];", js);
        Assert.Contains($"mismatches: {ServerReport.MaxMismatches},", js);
        foreach (var kind in new[] { ServerReport.Crash, ServerReport.Desync, ServerReport.FailedStart, ServerReport.Clean, ServerReport.GameCrash, ServerReport.JoinRefused }) Assert.Contains($"\"{kind}\"", js);
    }

    [Fact]
    public void Exceptions_after_the_host_presses_Stop_are_not_reported()
    {
        // Coop 0.1.8 shuts the Steam game server down while its tunnel still polls, so every stop logs this once.
        var watch = new ServerSessionWatch();
        watch.Observe("[DedicatedServer] SERVING");
        watch.Stopping();
        watch.Observe("[ERR] Polling function threw an exception; the poll loop will continue");
        watch.Observe("System.InvalidOperationException: Steamworks is not initialized.");
        watch.Observe("   at Steamworks.InteropHelp.TestIfAvailableGameServer()");
        watch.Observe("   at Coop.Steam.SteamTunnelHost.Update(TimeSpan deltaTime)");
        watch.Observe("Game server shut down");

        var report = watch.Finish(0, stopRequested: true, TimeSpan.FromMinutes(40), Versions, Mods);

        Assert.NotNull(report);
        Assert.Equal(ServerReport.Clean, report!.Kind);
        Assert.Equal(0, watch.ServingExceptions);
    }

    [Theory]
    // Caught and logged as a warning: Coop's barter breakdown, an extra log line about an offer it had already refused.
    [InlineData("[() 21:43:13 WRN GameInterface.Services.Barters.Handlers.LordBarterHandler] Could not build the lord barter value breakdown",
        "System.NullReferenceException: Object reference not set", "TaleWorlds.CampaignSystem.BarterSystem.Barterables.SafePassageBarterable.GetPlayerStrengthRatioInEncounter()", 0)]
    [InlineData("[21:10:03 WRN] could not read it", "System.IO.IOException: in use", "Some.Mod.Read()", 0)]
    // The host's internet, whatever level it was logged at.
    [InlineData("[() 21:43:13 ERR Some.Uploader] upload failed", "System.IO.IOException: Unable to read data from the transport connection",
        "System.Net.Security.SslStream.ReceiveHandshakeFrameAsync[TIOAdapter](CancellationToken cancellationToken)", 0)]
    [InlineData("[() 21:43:13 ERR Coop.Core.Handler] PublishEvent failed", "System.NullReferenceException: Object reference not set", "Some.Mod.Apply()", 1)]
    [InlineData("a line with no level", "System.NullReferenceException: Object reference not set", "Some.Mod.Apply()", 1)]
    public void Only_exceptions_that_can_part_the_worlds_count_as_a_desync(string header, string exception, string frame, int counted)
    {
        var watch = new ServerSessionWatch();
        watch.Observe("[DedicatedServer] SERVING");
        watch.Observe(header);
        watch.Observe(exception);
        watch.Observe("   at " + frame);
        watch.Observe("[() 21:43:14 INF Some.Context] still serving");

        var report = watch.Finish(0, stopRequested: true, TimeSpan.FromMinutes(40), Versions, Mods);

        Assert.Equal(counted, watch.ServingExceptions);
        Assert.Equal(counted > 0 ? ServerReport.Desync : ServerReport.Clean, report!.Kind);
    }

    [Theory]
    [InlineData("System.Net.Http.HttpConnectionPool.SendWithVersionDetectionAndRetryAsync(HttpRequestMessage request)", 0)] // #561
    [InlineData("Some.Mod.Apply()", 1)]
    public void A_timeout_counts_unless_a_web_request_timed_out(string caller, int counted)
    {
        var watch = new ServerSessionWatch();
        watch.Observe("[DedicatedServer] SERVING");
        watch.Observe("System.Threading.Tasks.TaskCanceledException: The request was canceled due to the configured HttpClient.Timeout");
        watch.Observe("   at System.Threading.Tasks.TaskCompletionSourceWithCancellation`1.WaitWithCancellationAsync(CancellationToken cancellationToken)");
        watch.Observe("   at " + caller);
        watch.Observe("done");

        Assert.Equal(counted, watch.ServingExceptions);
    }

    [Theory]
    [InlineData("System.NullReferenceException: a second one, with no header of its own")]
    [InlineData("a plain line")]
    public void A_warning_covers_only_the_exception_it_was_logged_with(string next)
    {
        var watch = new ServerSessionWatch();
        watch.Observe("[DedicatedServer] SERVING");
        watch.Observe("[() 21:43:13 WRN Some.Context] caught");
        watch.Observe("System.InvalidOperationException: handled");
        watch.Observe("   at Some.Mod.Try()");
        watch.Observe(next);
        watch.Observe("System.NullReferenceException: Object reference not set");
        watch.Observe("   at Some.Mod.Apply()");
        watch.Observe("done");

        Assert.Equal(1, watch.ServingExceptions);
    }

    [Fact]
    public void An_exception_before_Stop_is_still_a_desync()
    {
        var watch = new ServerSessionWatch();
        watch.Observe("[DedicatedServer] SERVING");
        watch.Observe("System.NullReferenceException: Object reference not set");
        watch.Observe("   at CrashyMod.Behavior.Tick()");
        watch.Observe("[12:05:01] still serving");
        watch.Stopping();

        var report = watch.Finish(0, stopRequested: true, TimeSpan.FromMinutes(40), Versions, Mods);

        Assert.Equal(ServerReport.Desync, report!.Kind);
        Assert.Equal("System.NullReferenceException", report.Signature!.Type);
    }
}
