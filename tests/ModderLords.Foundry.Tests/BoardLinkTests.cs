using System.Net;
using System.Text;
using System.Text.Json;

namespace ModderLords.Foundry.Tests;

public sealed class BoardLinkTests : IDisposable
{
    private const string Key = "a-test-foundry-key-that-is-long-enough";
    private static readonly Uri BoardUrl = new("https://board.example/"), Suggestions = new("https://intake.example/suggestions");
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly List<(HttpRequestMessage Request, string Body)> _sent = [];
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Fake(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            answer(request, request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct));
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private Board Link(Func<HttpRequestMessage, HttpResponseMessage> answer, bool withKey = true)
    {
        var keyPath = Path.Combine(_dir, "key.txt");
        if (withKey) File.WriteAllText(keyPath, Key + "\n");
        return new(new HttpClient(new Fake((r, body) => { _sent.Add((r, body)); return answer(r); })), BoardUrl, Suggestions, keyPath);
    }

    private const string Nexus = "https://www.nexusmods.com/mountandblade2bannerlord/mods/10493";
    private const string Requests = """
        { "requests": [ { "name": "Proven Steel", "link": "https://nexusmods.com/mountandblade2bannerlord/mods/10493?tab=files", "count": 2, "latest": "2026-12-25" },
                        { "name": "No Link Mod", "link": null, "count": 1 } ],
          "mods": [ { "id": 1, "name": "Proven Steel", "link": "https://www.nexusmods.com/mountandblade2bannerlord/mods/10493", "size": "large", "status": "hidden" },
                    { "id": 2, "name": "Never Asked For", "link": null, "size": "small", "status": "funding" } ] }
        """;
    private const string Suggested = """
        { "suggestions": [ { "id": 1, "name": "Proven Steel (Nexus)", "url": "https://www.nexusmods.com/mountandblade2bannerlord/mods/10493", "site": "nexus", "votes": 3, "voted": false },
                           { "id": 2, "name": "Workshop Mod", "url": "https://steamcommunity.com/sharedfiles/filedetails/?id=123", "site": "steam", "votes": 1, "voted": false } ] }
        """;

    [Fact]
    public async Task Board_requests_and_app_suggestions_become_one_line_per_mod()
    {
        var link = Link(r => Json(r.RequestUri!.Host == "board.example" ? Requests : Suggested));
        var asked = await link.AskedAsync();
        Assert.Equal("", asked.Problem);
        Assert.Equal(["Proven Steel", "No Link Mod", "Workshop Mod"], asked.Mods.Select(m => m.Name));
        var steel = asked.Mods[0];
        Assert.Equal((5, true, true, "hidden", Nexus), (steel.Count, steel.OnBoardForm, steel.InApp, steel.BoardStatus, steel.Link));
        Assert.DoesNotContain(asked.Mods, m => m.Name == "Never Asked For");
        var toBoard = _sent.Single(s => s.Request.RequestUri!.Host == "board.example").Request;
        Assert.Equal(("Bearer", Key, "/api/requests"), (toBoard.Headers.Authorization!.Scheme, toBoard.Headers.Authorization.Parameter, toBoard.RequestUri!.AbsolutePath));
        Assert.Null(_sent.Single(s => s.Request.RequestUri!.Host == "intake.example").Request.Headers.Authorization);
    }

    [Fact]
    public async Task Without_the_key_the_board_is_not_asked_and_suggestions_still_show()
    {
        var link = Link(_ => Json(Suggested), withKey: false);
        var asked = await link.AskedAsync();
        Assert.Contains("key is not on this PC", asked.Problem);
        Assert.Equal(2, asked.Mods.Count);
        Assert.DoesNotContain(_sent, s => s.Request.RequestUri!.Host == "board.example");
        Assert.False((await link.PublishAsync("X", null, "large", null, null)).Ok);
        Assert.Single(_sent);
    }

    [Fact]
    public async Task A_board_that_refuses_the_key_says_so_and_the_other_source_still_shows()
    {
        var link = Link(r => r.RequestUri!.Host == "board.example" ? Json("""{ "error": "That is not the key." }""", HttpStatusCode.Unauthorized) : Json(Suggested));
        var asked = await link.AskedAsync();
        Assert.Contains("refused this PC's key", asked.Problem);
        Assert.Equal(2, asked.Mods.Count);
    }

    [Fact]
    public async Task Publishing_sends_only_what_it_was_given()
    {
        var link = Link(_ => Json("""{ "id": 7, "status": "hidden", "created": true }"""));
        var features = Feature.ForBoard([new() { Label = " Guard parties ", Rows = ["R1", "R4", "R9"], State = Feature.Off, Note = "Not tested yet" }, new() { Label = "Settings", Rows = ["R2"] }]);
        var result = await link.PublishAsync("Proven Steel", Nexus, "large", """{ "why": "Because." }""", features);
        Assert.Equal((true, true, "hidden"), (result.Ok, result.Created, result.Status));
        var (request, body) = Assert.Single(_sent);
        Assert.Equal((HttpMethod.Post, "/api/mod"), (request.Method, request.RequestUri!.AbsolutePath));
        var sent = JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal(("Proven Steel", Nexus, "large", "Because."), (sent.GetProperty("name").GetString(), sent.GetProperty("link").GetString(), sent.GetProperty("size").GetString(), sent.GetProperty("why").GetProperty("why").GetString()));
        var first = sent.GetProperty("features")[0];
        Assert.Equal(("Guard parties", "off", 3, "Not tested yet"), (first.GetProperty("label").GetString(), first.GetProperty("state").GetString(), first.GetProperty("count").GetInt32(), first.GetProperty("note").GetString()));
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("features")[1].GetProperty("note").ValueKind);

        _sent.Clear();
        await link.PublishAsync("Proven Steel", "", "record-only", null, features);
        sent = JsonSerializer.Deserialize<JsonElement>(_sent[0].Body);
        Assert.False(sent.TryGetProperty("size", out _) || sent.TryGetProperty("why", out _) || sent.TryGetProperty("link", out _));
    }

    [Fact]
    public async Task A_refused_publish_gives_the_boards_reason()
    {
        var link = Link(_ => Json("""{ "error": "The size must be small, medium, large or huge." }""", HttpStatusCode.BadRequest));
        var result = await link.PublishAsync("X", null, "large", null, null);
        Assert.Equal((false, "The size must be small, medium, large or huge."), (result.Ok, result.Problem));
    }

    [Fact]
    public void The_same_mod_is_matched_by_its_page_whatever_form_the_link_took()
    {
        Assert.Equal(Board.Match("a", Nexus), Board.Match("b", "http://nexusmods.com/games/mountandblade2bannerlord/mods/10493/?tab=posts"));
        Assert.Equal(Board.Match(" Proven STEEL ", null), Board.Match("proven steel", "https://example.com/x"));
        Assert.Equal(["Nexus", "Workshop", "GitHub", "No link", "Other site"],
            new[] { Nexus, "https://steamcommunity.com/sharedfiles/filedetails/?id=5", "https://github.com/a/b", "", "https://example.com" }.Select(Board.Site));
    }

    private static Feature F(string label, string state, params int[] rows) => new() { Label = label, State = state, Rows = [.. rows.Select(r => "R" + r)] };
    private static List<MapRow> Table(int rows) => [.. Enumerable.Range(1, rows).Select(i => new MapRow { Id = "R" + i })];

    [Fact]
    public void A_feature_list_is_checked_against_the_table()
    {
        Assert.Empty(Feature.Problems([F("A", Feature.Working, 1, 2), F("B", Feature.NotStarted, 4)], Table(5)));
        Assert.Contains(Feature.Problems([F("A", Feature.Working, 1), F("B", Feature.Off, 1)], Table(5)), p => p.Contains("Row R1 is in more than one"));
        Assert.Contains(Feature.Problems([F("A", Feature.Working, 6)], Table(5)), p => p.Contains("names row R6"));
        Assert.Contains(Feature.Problems([F("A", "done", 1)], Table(5)), p => p.Contains("does not know"));
        Assert.Contains(Feature.Problems([F("A", Feature.Working)], Table(5)), p => p.Contains("no rows"));
        Assert.NotEmpty(Feature.Problems([], Table(5)));
    }

    [Fact]
    public void Progress_is_counted_in_rows()
    {
        var (working, total, rest, _, _) = Feature.Progress([F("A", Feature.Working, 1, 2, 3), F("B", Feature.InProgress, 4), F("C", Feature.Off, 5, 6), F("D", Feature.NotStarted, 7)]);
        Assert.Equal((3, 7, "1 in progress · 2 off in Coop · 1 not started"), (working, total, rest));
    }

    [Fact]
    public void The_feature_list_is_kept_with_the_mod_and_the_request_asks_for_it()
    {
        var store = new FoundryStore(Path.Combine(_dir, "data"));
        Assert.Empty(store.LoadFeatures("M"));
        store.SaveFeatures("M", [F("A", Feature.Blocked, 2, 3)]);
        var back = Assert.Single(store.LoadFeatures("M"));
        Assert.Equal(("A", Feature.Blocked, 2), (back.Label, back.State, back.Rows.Count));
        var text = Instructions.Board(store, new() { Id = "M", Name = "M", Version = "v1" }, 5, "0.1.9");
        Assert.Contains(store.FeaturesPath("M"), text);
        Assert.Contains("keep the `state` and `note`", text);
    }
}
