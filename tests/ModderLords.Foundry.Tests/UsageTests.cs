using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModderLords.Foundry.Tests;

/// <summary>Counting a session's tokens from its transcript, and the usage.json entry the app writes from it.</summary>
public sealed class UsageTests : IDisposable
{
    private const string Session = "11111111-2222-3333-4444-555555555555";
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry-usage").FullName;
    private readonly string _projects;
    private readonly string _project;
    private readonly string _usage;

    public UsageTests()
    {
        _projects = Path.Combine(_dir, "projects");
        _project = Path.Combine(_projects, "D--Some-Project");
        Directory.CreateDirectory(Path.Combine(_projects, "C--Another"));
        Directory.CreateDirectory(_project);
        _usage = Path.Combine(_dir, "mod", "usage.json");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("MODDERLORDS_CLAUDE_PROJECTS", null);
        Directory.Delete(_dir, true);
    }

    private static string Line(string id, string time, int input, int output, int write = 0, int read = 0, string model = "claude-a") => JsonSerializer.Serialize(new
    {
        type = "assistant",
        timestamp = time,
        message = new { model, id, usage = new { input_tokens = input, cache_creation_input_tokens = write, cache_read_input_tokens = read, output_tokens = output, service_tier = "standard" } },
    });

    private void Main(params string[] lines) => File.WriteAllLines(Path.Combine(_project, Session + ".jsonl"), lines);
    private void Helper(string name, params string[] lines)
    {
        var folder = Path.Combine(_project, Session, "subagents");
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, name), lines);
    }
    private static DateTimeOffset At(string time) => DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void A_message_written_on_several_lines_is_counted_once_with_its_last_line()
    {
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1, 100, 1000),
             Line("msg_1", "2026-12-28T10:00:01.000Z", 10, 5, 100, 1000),
             Line("msg_2", "2026-12-28T10:01:00.000Z", 20, 7, 0, 2000));
        var count = SessionUsage.Count(Session, projects: _projects)!;
        Assert.Equal((30, 12, 100, 3000, 2, 0), (count.Input, count.Output, count.CacheWrite, count.CacheRead, count.Messages, count.Helpers));
        Assert.Equal(3142, count.Tokens);
    }

    [Fact]
    public void Only_messages_inside_the_window_count()
    {
        Main(Line("msg_1", "2026-12-28T09:59:59.000Z", 1, 1),
             Line("msg_2", "2026-12-28T10:00:00.000Z", 10, 10),
             Line("msg_3", "2026-12-28T10:30:00.000Z", 100, 100),
             Line("msg_4", "2026-12-28T11:00:01.000Z", 1000, 1000),
             Line("msg_5", "not a time", 5000, 5000));
        var (start, end) = (At("2026-12-28T10:00:00Z"), At("2026-12-28T11:00:00Z"));
        Assert.Equal((110, 2), (SessionUsage.Count(Session, start, end, _projects)!.Input, SessionUsage.Count(Session, start, end, _projects)!.Messages));
        Assert.Equal(1110, SessionUsage.Count(Session, start, null, _projects)!.Input);
        Assert.Equal(111, SessionUsage.Count(Session, null, end, _projects)!.Input);
        Assert.Equal(6111, SessionUsage.Count(Session, projects: _projects)!.Input);   // with no window, a line without a time still counts
        // The window is given in any time zone: 12:00 at +02:00 is 10:00 UTC.
        Assert.Equal(110, SessionUsage.Count(Session, At("2026-12-28T12:00:00+02:00"), end, _projects)!.Input);
    }

    [Fact]
    public void Helpers_are_counted_and_only_those_that_did_something_in_the_window()
    {
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        Helper("agent-a1.jsonl", Line("msg_a", "2026-12-28T10:05:00.000Z", 100, 2), Line("msg_a", "2026-12-28T10:05:01.000Z", 100, 4));
        Helper("agent-a2.jsonl", Line("msg_b", "2026-12-28T12:00:00.000Z", 1000, 8));
        // A helper forked from the session repeats the session's own message: that is not counted again.
        Helper("agent-a3.jsonl", Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        Helper("agent-a1.meta.json", "{ \"usage\": 1 }");
        Helper("notes.jsonl", Line("msg_x", "2026-12-28T10:05:00.000Z", 9999, 9999));

        var all = SessionUsage.Count(Session, projects: _projects)!;
        Assert.Equal((1110, 13, 3, 2), (all.Input, all.Output, all.Messages, all.Helpers));
        var early = SessionUsage.Count(Session, At("2026-12-28T10:00:00Z"), At("2026-12-28T11:00:00Z"), _projects)!;
        Assert.Equal((110, 5, 2, 1), (early.Input, early.Output, early.Messages, early.Helpers));
    }

    [Fact]
    public void Tokens_are_totalled_for_each_model()
    {
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1, 2, 3, "claude-big"), Line("msg_2", "2026-12-28T10:01:00.000Z", 5, 5, 5, 5, "claude-big"),
             JsonSerializer.Serialize(new { type = "assistant", timestamp = "2026-12-28T10:02:00.000Z", message = new { model = "<synthetic>", id = "msg_s", usage = new { input_tokens = 0, output_tokens = 0 } } }));
        Helper("agent-a1.jsonl", Line("msg_a", "2026-12-28T10:05:00.000Z", 100, 20, 0, 0, "claude-small"));
        var count = SessionUsage.Count(Session, projects: _projects)!;
        Assert.Equal(new Dictionary<string, long> { ["claude-big"] = 36, ["claude-small"] = 120 }, count.Models);
        Assert.Equal(count.Tokens, count.Models.Values.Sum());
        Assert.Equal(3, count.Messages);
    }

    [Fact]
    public void Bad_lines_and_lines_that_are_not_answers_are_skipped()
    {
        Main("{ \"type\": \"assistant\", \"message\": { \"usage\": {",                       // half written
             "not json at all, though it says \"usage\"",
             "[\"usage\"]",
             "",
             JsonSerializer.Serialize(new { type = "user", timestamp = "2026-12-28T10:00:00.000Z", message = new { content = "the \"usage\" of a word", usage = new { input_tokens = 500 } } }),
             JsonSerializer.Serialize(new { type = "assistant", timestamp = "2026-12-28T10:00:00.000Z", message = "\"usage\"" }),
             JsonSerializer.Serialize(new { type = "assistant", timestamp = "2026-12-28T10:00:00.000Z", message = new { id = "msg_0", usage = new { input_tokens = "many", output_tokens = 3 } } }),
             Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        var count = SessionUsage.Count(Session, projects: _projects)!;
        Assert.Equal((10, 4, 2), (count.Input, count.Output, count.Messages));
        Assert.Equal(["claude-a", "unknown"], count.Models.Keys);
    }

    [Fact]
    public void A_transcript_that_is_being_written_can_still_be_read()
    {
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        using var open = new FileStream(Path.Combine(_project, Session + ".jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read);
        Assert.Equal(10, SessionUsage.Count(Session, projects: _projects)!.Input);
    }

    [Fact]
    public void A_missing_transcript_gives_nothing()
    {
        Assert.Null(SessionUsage.Count("99999999-2222-3333-4444-555555555555", projects: _projects));
        Assert.Null(SessionUsage.Count(Session, projects: Path.Combine(_dir, "nowhere")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("..\\D--Some-Project\\11111111-2222-3333-4444-555555555555")]
    [InlineData("../D--Some-Project/11111111-2222-3333-4444-555555555555")]
    [InlineData("11111111-2222-3333-4444-555555555555.jsonl")]
    [InlineData("11111111 2222 3333 4444 555555555555")]
    [InlineData("*-2222-3333-4444-555555555555")]
    public void Anything_that_is_not_a_session_id_is_never_used_as_a_path(string? id)
    {
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        File.Copy(Path.Combine(_project, Session + ".jsonl"), Path.Combine(_project, "short.jsonl"));
        Assert.False(SessionUsage.IsSessionId(id));
        Assert.Null(SessionUsage.Find(id, _projects));
        Assert.Null(SessionUsage.Count(id, projects: _projects));
    }

    [Fact]
    public void The_projects_folder_can_be_set_by_the_environment()
    {
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        Environment.SetEnvironmentVariable("MODDERLORDS_CLAUDE_PROJECTS", _projects);
        Assert.Equal(_projects, SessionUsage.ProjectsRoot);
        Assert.Equal(10, SessionUsage.Count(Session)!.Input);
        Environment.SetEnvironmentVariable("MODDERLORDS_CLAUDE_PROJECTS", null);
        Assert.EndsWith(Path.Combine(".claude", "projects"), SessionUsage.ProjectsRoot);
    }

    private const string Old = """
        [
         { "request": "20261228-061341-06ab", "kind": "map", "day": "2026-12-28", "weekly_before": 42, "weekly_after": 46, "tokens": 2571642, "note": "Eleven helpers' reported totals.", "extra": { "kept": true } },
         { "request": "20261228-064720-5175", "kind": "board", "day": "2026-12-28", "weekly_before": 49, "weekly_after": 49.5, "tokens": null, "note": "The meter did not move." }
        ]
        """;

    private void WriteUsage(string text) { Directory.CreateDirectory(Path.GetDirectoryName(_usage)!); File.WriteAllText(_usage, text); }

    [Fact]
    public void A_finished_request_adds_one_entry_counted_from_its_session()
    {
        Main(Line("msg_0", "2026-12-28T09:00:00.000Z", 7000, 7000),
             Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1, 100, 1000, "claude-big"));
        Helper("agent-a1.jsonl", Line("msg_a", "2026-12-28T10:05:00.000Z", 100, 20, 0, 0, "claude-small"));
        var end = At("2026-12-28T11:00:00Z");

        var (entry, added) = UsageLog.Record(_usage, "20261228-100000-abcd", "review", $" {Session} ", At("2026-12-28T10:00:00Z"), end, _projects);
        Assert.Equal(UsageLog.Added.Yes, added);
        Assert.True(entry.Counted);
        Assert.False(entry.Meter);

        var saved = Assert.Single(JsonNode.Parse(File.ReadAllText(_usage))!.AsArray())!.AsObject();
        Assert.Equal(["request", "kind", "day", "session", "input", "output", "cacheWrite", "cacheRead", "tokens", "messages", "helpers", "models", "note"], saved.Select(p => p.Key));
        Assert.Equal("20261228-100000-abcd", (string)saved["request"]!);
        Assert.Equal("review", (string)saved["kind"]!);
        Assert.Equal(end.ToLocalTime().ToString("yyyy-MM-dd"), (string)saved["day"]!);
        Assert.Equal(Session, (string)saved["session"]!);
        Assert.Equal((110, 21, 100, 1000, 1231, 2, 1), ((long)saved["input"]!, (long)saved["output"]!, (long)saved["cacheWrite"]!, (long)saved["cacheRead"]!, (long)saved["tokens"]!, (int)saved["messages"]!, (int)saved["helpers"]!));
        Assert.Equal(1111, (long)saved["models"]!["claude-big"]!);
        Assert.Equal(120, (long)saved["models"]!["claude-small"]!);
        Assert.Equal("", (string)saved["note"]!);
    }

    [Fact]
    public void Entries_are_added_after_the_ones_there_which_stay_as_they_were_and_a_request_gets_no_second_entry()
    {
        WriteUsage(Old);
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        Assert.Equal(UsageLog.Added.Yes, UsageLog.Record(_usage, "20261228-100000-abcd", "fill", Session, null, DateTimeOffset.Now, _projects).Added);
        Assert.Equal(UsageLog.Added.AlreadyThere, UsageLog.Record(_usage, "20261228-100000-abcd", "fill", Session, null, DateTimeOffset.Now, _projects).Added);
        // Nor for a request the chat already wrote an entry for itself.
        Assert.Equal(UsageLog.Added.AlreadyThere, UsageLog.Record(_usage, "20261228-061341-06ab", "map", Session, null, DateTimeOffset.Now, _projects).Added);

        var saved = JsonNode.Parse(File.ReadAllText(_usage))!.AsArray();
        Assert.Equal(3, saved.Count);
        var before = JsonNode.Parse(Old)!.AsArray();
        Assert.True(JsonNode.DeepEquals(before[0], saved[0]));
        Assert.True(JsonNode.DeepEquals(before[1], saved[1]));
        Assert.False(saved[2]!.AsObject().ContainsKey("weekly_before"));
        Assert.False(File.Exists(_usage + ".tmp"));
    }

    [Theory]
    [InlineData("[ broken")]
    [InlineData("{ \"request\": \"one entry, not a list\" }")]
    [InlineData("")]
    public void A_file_that_cannot_be_read_is_left_alone(string text)
    {
        WriteUsage(text);
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 10, 1));
        var (entry, added) = UsageLog.Record(_usage, "20261228-100000-abcd", "map", Session, null, DateTimeOffset.Now, _projects);
        Assert.Equal(UsageLog.Added.LeftAlone, added);
        Assert.Equal(10, entry.Input);
        Assert.Equal(text, File.ReadAllText(_usage));
        Assert.Throws<InvalidDataException>(() => UsageLog.Read(_usage));
    }

    [Theory]
    [InlineData(null, "no session id")]
    [InlineData("  ", "no session id")]
    [InlineData("..\\..\\somewhere", "is not one")]
    [InlineData("99999999-2222-3333-4444-555555555555", "no transcript")]
    public void With_no_session_or_no_transcript_the_entry_is_still_added_with_no_counts_and_the_reason(string? session, string reason)
    {
        var (entry, added) = UsageLog.Record(_usage, "20261228-100000-abcd", "board", session, null, At("2026-12-28T11:00:00Z"), _projects);
        Assert.Equal(UsageLog.Added.Yes, added);
        Assert.Contains(reason, entry.Note);
        Assert.False(entry.Counted);
        Assert.False(entry.Meter);

        var saved = Assert.Single(JsonNode.Parse(File.ReadAllText(_usage))!.AsArray())!.AsObject();
        foreach (var key in new[] { "input", "output", "cacheWrite", "cacheRead", "tokens", "messages", "helpers", "models" })
        {
            Assert.True(saved.ContainsKey(key));
            Assert.Null(saved[key]);
        }
        Assert.Equal(session is { Length: > 30 } ? session : null, (string?)saved["session"]);
        Assert.Equal("No token count", UsageLog.Amount(Assert.Single(UsageLog.Read(_usage))));
        Assert.Equal((0, 0, 0, 0), UsageLog.Totals(UsageLog.Read(_usage)));
    }

    [Fact]
    public void Old_entries_from_the_meter_are_read_and_marked_and_summed_apart()
    {
        WriteUsage(Old);
        Main(Line("msg_1", "2026-12-28T10:00:00.000Z", 1_000_000, 50_000, 200_000, 30_000_000));
        Helper("agent-a1.jsonl", Line("msg_a", "2026-12-28T10:05:00.000Z", 1, 1));
        UsageLog.Record(_usage, "20261228-100000-abcd", "review", Session, null, DateTimeOffset.Now, _projects);

        var entries = UsageLog.Read(_usage);
        Assert.Equal(3, entries.Count);
        Assert.Equal((42, 46, 2571642L, true, false), (entries[0].WeeklyBefore, entries[0].WeeklyAfter, entries[0].Tokens, entries[0].Meter, entries[0].Counted));
        Assert.Equal((49, 49.5, null, true), (entries[1].WeeklyBefore, entries[1].WeeklyAfter, entries[1].Tokens, entries[1].Meter));
        Assert.Equal((false, true), (entries[2].Meter, entries[2].Counted));

        Assert.Equal("2.6M tokens reported, weekly meter 42% to 46%", UsageLog.Amount(entries[0]));
        Assert.Equal("No token count, weekly meter 49% to 49.5%", UsageLog.Amount(entries[1]));
        Assert.Equal("1.3M tokens: 1.2M in / 50K out, plus 30M reread from cache, 1 helper", UsageLog.Amount(entries[2]));
        // Two sums, never one, and the percents are in neither.
        Assert.Equal((1_250_002, 1, 2_571_642, 1), UsageLog.Totals(entries));
    }

    [Fact]
    public void An_entry_of_the_wrong_shape_is_left_out_of_the_list_but_kept_in_the_file()
    {
        WriteUsage("""[ "a word", { "request": "r1", "kind": "map", "tokens": "lots" }, { "request": "r2", "kind": "map", "tokens": 5, "weekly_before": null, "weekly_after": null }, ]""");
        var entry = Assert.Single(UsageLog.Read(_usage));
        Assert.Equal(("r2", true), (entry.Request, entry.Meter));
        Assert.Equal(UsageLog.Added.Yes, UsageLog.Append(_usage, new() { Request = "r3", Kind = "map" }));
        Assert.Equal(4, JsonNode.Parse(File.ReadAllText(_usage))!.AsArray().Count);
        Assert.Empty(UsageLog.Read(Path.Combine(_dir, "none.json")));
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(999, "999")]
    [InlineData(1_000, "1K")]
    [InlineData(12_340, "12.3K")]
    [InlineData(999_499, "999K")]
    [InlineData(999_500, "1M")]
    [InlineData(2_571_642, "2.6M")]
    [InlineData(154_000_000, "154M")]
    [InlineData(1_200_000_000, "1.2B")]
    public void A_count_is_shortened_to_read_at_a_glance(long n, string text) => Assert.Equal(text, UsageLog.Short(n));

    [Fact]
    public void The_done_file_may_name_the_session_and_the_count_starts_when_the_request_was_taken()
    {
        var store = new FoundryStore(Path.Combine(_dir, "data"));
        var requests = new Requests(store);
        store.Save(new ModStatus { Id = "MyMod" });
        var request = requests.Send("MyMod", RequestKind.Map, "do {REQUEST}");
        var made = Requests.Made(request.Id)!.Value;
        Assert.InRange(made, DateTimeOffset.Now.AddSeconds(-5), DateTimeOffset.Now.AddSeconds(1));
        Assert.Null(Requests.Made("abc"));
        Assert.Null(Requests.Made("2026122x-101010-abcd"));

        // What listen.ps1 does: moves the request to "taken" and stamps it with the time.
        var requestsDir = Path.Combine(store.Root, "requests");
        var taken = Path.Combine(requestsDir, "taken", request.Id + ".json");
        File.Move(Path.Combine(requestsDir, request.Id + ".json"), taken);
        var at = DateTime.UtcNow.AddMinutes(3);
        File.SetLastWriteTimeUtc(taken, at);
        Assert.Null(requests.TryFinish(request.Id));

        File.WriteAllText(Path.Combine(requestsDir, "done", request.Id + ".json"), $$"""{ "ok": true, "detail": "mapped", "session": "{{Session}}" }""");
        var result = requests.TryFinish(request.Id)!;
        Assert.Equal((true, "mapped", Session), (result.Ok, result.Detail, result.Session));
        Assert.Equal(at, result.Started!.Value.UtcDateTime);
        Assert.False(File.Exists(taken));

        // The old contract still stands, and with the "taken" file gone the count starts when the request was made.
        var second = requests.Send("MyMod", RequestKind.Board, "do {REQUEST}");
        File.WriteAllText(Path.Combine(requestsDir, "done", second.Id + ".json"), """{ "ok": false, "detail": "stopped" }""");
        var plain = requests.TryFinish(second.Id)!;
        Assert.Equal((false, "stopped", null), (plain.Ok, plain.Detail, plain.Session));
        Assert.Equal(Requests.Made(second.Id), plain.Started);
    }

    [Fact]
    public void The_listener_and_the_connect_text_leave_the_usage_to_the_app()
    {
        var store = new FoundryStore(Path.Combine(_dir, "data"));
        var requests = new Requests(store);
        requests.Prepare();
        Assert.Contains("LastWriteTime = Get-Date", File.ReadAllText(Path.Combine(store.Root, "listen.ps1")));
        var connect = File.ReadAllText(requests.ConnectPath);
        Assert.Contains("Don't read the plan's usage meter", connect);
        Assert.Contains("the app counts each request's usage", connect);
    }
}
