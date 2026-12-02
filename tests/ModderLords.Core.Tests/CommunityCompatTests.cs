using System.Net;
using System.Net.Http;
using System.Text;
using ModderLords.Core.Compat;

namespace ModderLords.Core.Tests;

/// <summary>Coodsz's community list: parsing, matching, and the cached download. No test touches the network.</summary>
public sealed class CommunityCompatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mbc-community-" + Guid.NewGuid().ToString("N"));

    public CommunityCompatTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    // The shapes the live file uses, copied from its first entries and its Broken ones.
    private const string Sample = """
        {
          "mods": [
            { "id": "MBGA_AchievementEnabler", "name": "Achievement Enabler", "status": "Unknown", "works": 1, "broken": 0,
              "lastReport": "2026-11-05", "testedWith": ["ProvenSteel", "TournamentTracker"] },
            { "id": "Achievement Unblocker", "name": "Achievement Unblocker", "status": "Unknown", "nexus": 4587,
              "category": "Utility", "works": 0, "broken": 0, "idGuess": true },
            { "id": "Adjustable Bandits", "name": "Adjustable Bandits", "status": "Broken", "workshop": "2896450980",
              "coop": "v0.1.6", "note": "Desyncs parties.", "works": 0, "broken": 2, "idGuess": true },
            { "id": "sy.AdjustableLeveling", "name": "Adjustable Leveling", "status": "Works", "workshop": 2896410558,
              "coop": "v0.1.8", "works": 3, "broken": 0, "someFutureField": { "x": 1 } },
            "not an object",
            { "id": "", "name": "" },
            { "id": "Weird", "name": "Weird", "status": "Works", "works": "two", "broken": null, "workshop": "n/a" },
          ]
        }
        """;

    [Fact]
    public void Parses_every_readable_entry_and_skips_the_rest()
    {
        var mods = CommunityCompat.ParseMods(Sample);
        Assert.Equal(5, mods.Count);

        var bandits = mods.Single(m => m.Id == "Adjustable Bandits");
        Assert.Equal("Broken", bandits.Status);
        Assert.Equal((ulong)2896450980, bandits.Workshop);     // a string in the file
        Assert.Equal(2, bandits.Broken);
        Assert.Equal("v0.1.6", bandits.Coop);
        Assert.Equal("Desyncs parties.", bandits.Note);
        Assert.True(bandits.IdGuess);

        var leveling = mods.Single(m => m.Id == "sy.AdjustableLeveling");
        Assert.Equal((ulong)2896410558, leveling.Workshop);    // a number in the file
        Assert.False(leveling.IdGuess);

        var first = mods[0];
        Assert.Equal(new[] { "ProvenSteel", "TournamentTracker" }, first.TestedWith);
        Assert.Equal("2026-11-05", first.LastReport);
        Assert.Null(first.Coop);
        Assert.Equal(4587, mods[1].Nexus);

        var weird = mods.Single(m => m.Id == "Weird");
        Assert.Equal(0, weird.Works);
        Assert.Null(weird.Workshop);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"mods\": {}}")]
    [InlineData("not json")]
    public void A_file_without_a_mods_list_is_refused(string json) =>
        Assert.ThrowsAny<Exception>(() => CommunityCompat.ParseMods(json));

    [Fact]
    public void Records_read_leniently_and_an_empty_list_is_valid()
    {
        Assert.Empty(CommunityCompat.ParseRecords("""{ "SchemaVersion": 1, "Records": [] }"""));
        var records = CommunityCompat.ParseRecords("""
            { "schemaVersion": 1, "records": [ { "id": " Foo ", "verdict": "Works", "testedCoopVersion": "v0.1.7", "extra": 1 }, { "id": "" } ] }
            """);
        var foo = Assert.Single(records);
        Assert.Equal("Foo", foo.Id);
        Assert.Equal(CompatVerdict.Works, foo.Verdict);
        Assert.Throws<InvalidDataException>(() => CommunityCompat.ParseRecords("""{ "SchemaVersion": 99, "Records": [] }"""));
    }

    private static CommunityCompat List(params CompatRecord[] records) => new(CommunityCompat.ParseMods(Sample), records);

    [Fact]
    public void Workshop_id_matches_first_whatever_the_module_id()
    {
        var badge = List().For("SomethingElse", "Some other name", 2896410558, "v0.1.8");
        Assert.NotNull(badge);
        Assert.True(badge.ByWorkshop);
        Assert.Equal("Works", badge.Status);
        Assert.Equal(3, badge.Mod!.Works);
        Assert.False(badge.OlderCoop);
    }

    [Fact]
    public void Module_id_matches_when_the_id_was_read_not_guessed()
    {
        var badge = List().For("sy.AdjustableLeveling", "Totally different", null, null);
        Assert.NotNull(badge);
        Assert.False(badge.ByWorkshop);
        Assert.Equal("Adjustable Leveling", badge.Mod!.Name);
    }

    [Fact]
    public void A_guessed_id_needs_the_name_to_agree()
    {
        var list = List();
        Assert.Null(list.For("Adjustable Bandits", "Bandit Overhaul", null, null));
        Assert.NotNull(list.For("Adjustable Bandits", "adjustable-bandits", null, null));
        // The guessed id is the name, so the id cannot vouch for itself: no manifest name, no match.
        Assert.Null(list.For("Adjustable Bandits", null, null, null));
    }

    [Fact]
    public void An_entry_with_nothing_to_say_gives_no_chip()
    {
        // Unknown, no reports, no note: the case for most of the list.
        Assert.Null(List().For("Achievement Unblocker", "Achievement Unblocker", null, null));
        // Unknown but one report: worth showing.
        Assert.NotNull(List().For("MBGA_AchievementEnabler", "Achievement Enabler", null, null));
    }

    [Fact]
    public void Reports_on_an_older_coop_are_marked()
    {
        var badge = List().For("Adjustable Bandits", "Adjustable Bandits", 2896450980, "v0.1.8.0");
        Assert.True(badge!.OlderCoop);
        Assert.False(List().For("Adjustable Bandits", "Adjustable Bandits", 2896450980, "v0.1.6")!.OlderCoop);
        Assert.False(List().For("Adjustable Bandits", "Adjustable Bandits", 2896450980, null)!.OlderCoop);
    }

    [Fact]
    public void A_compat_record_alone_makes_a_chip()
    {
        var list = List(new CompatRecord { Id = "RecordOnly", Verdict = CompatVerdict.Broken, TestedCoopVersion = "v0.1.7" });
        var badge = list.For("recordonly", "Record Only", null, "v0.1.8");
        Assert.NotNull(badge);
        Assert.Null(badge.Mod);
        Assert.Equal("Broken", badge.Status);
        Assert.True(badge.OlderCoop);
    }

    [Theory]
    [InlineData("v0.1.6", "v0.1.8", true)]
    [InlineData("v0.1.8", "v0.1.8.0", false)]
    [InlineData("0.1.10", "v0.1.9", false)]
    [InlineData("legacy", "v0.1.8", false)]
    [InlineData(null, "v0.1.8", false)]
    public void Coop_versions_compare_as_numbers(string? reported, string? installed, bool older) =>
        Assert.Equal(older, CommunityCompat.IsOlder(reported, installed));

    [Theory]
    [InlineData(@"C:\Steam\steamapps\workshop\content\261550\2896450980", 2896450980UL)]
    [InlineData(@"C:\Steam\steamapps\workshop\content\261550\2896450980\Nested", 2896450980UL)]
    [InlineData(@"C:\Games\Bannerlord\Modules\Foo", null)]
    [InlineData(@"C:\x\261550\123", null)]
    public void Workshop_id_comes_from_the_content_folder(string path, ulong? expected) =>
        Assert.Equal(expected, CommunityCompat.WorkshopIdOf(path));

    // ---- the download -------------------------------------------------------------------------------------------

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(string body) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };

    [Fact]
    public async Task A_download_is_one_plain_get_and_is_read_back_offline()
    {
        var handler = new Handler(_ => Ok(Sample));
        var remote = new CommunityModsRemote(_dir, new Version(1, 10, 0));
        using (var http = new HttpClient(handler))
            Assert.Equal(CompatDbRemoteOutcome.Updated, (await remote.RefreshAsync(http, null)).Outcome);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(CommunityCompat.ModsUrl, request.RequestUri!.ToString());
        Assert.Null(request.Content);
        Assert.Equal("", request.RequestUri.Query);

        // Offline from here: a new instance reads what the first one cached.
        var cached = new CommunityModsRemote(_dir, new Version(1, 10, 0)).TryReadCache();
        Assert.Equal(5, cached!.Count);
        var both = CommunityCompat.LoadCached(new CommunityModsRemote(_dir, new Version(1, 10, 0)), new CommunityRecordsRemote(_dir, new Version(1, 10, 0)));
        Assert.Equal(5, both.Mods.Count);
        Assert.Empty(both.Records);
    }

    [Fact]
    public async Task A_bad_file_leaves_the_cache_as_it_was()
    {
        var remote = new CommunityModsRemote(_dir, new Version(1, 10, 0));
        using (var http = new HttpClient(new Handler(_ => Ok(Sample))))
            await remote.RefreshAsync(http, null);
        using (var http = new HttpClient(new Handler(_ => Ok("<html>rate limited</html>"))))
            Assert.Equal(CompatDbRemoteOutcome.Rejected, (await remote.RefreshAsync(http, null)).Outcome);
        Assert.Equal(5, remote.TryReadCache()!.Count);
    }

    [Fact]
    public async Task Switched_off_it_neither_asks_nor_reads()
    {
        var on = new CommunityRecordsRemote(_dir, new Version(1, 10, 0));
        using (var http = new HttpClient(new Handler(_ => Ok("""{ "SchemaVersion": 1, "Records": [ { "Id": "A" } ] }"""))))
            Assert.Equal(CompatDbRemoteOutcome.Updated, (await on.RefreshAsync(http, null)).Outcome);
        Assert.Single(on.TryReadCache()!);

        var handler = new Handler(_ => throw new InvalidOperationException("must not be called"));
        var off = new CommunityRecordsRemote(_dir, new Version(1, 10, 0), enabled: false);
        using (var http = new HttpClient(handler))
            Assert.Equal(CompatDbRemoteOutcome.Disabled, (await off.RefreshAsync(http, null)).Outcome);
        Assert.Empty(handler.Requests);
        Assert.Null(off.TryReadCache());
    }
}
