using System.Net;
using System.Text;
using ModderLords.Core.Reports;

namespace ModderLords.Core.Tests;

/// <summary>
/// The public crash counts behind the Mods tab's advisory notes: when a mod or a mod set is worth a note, the mod-set
/// hash matching the worker's, and the cache that fails quietly and ages out.
/// </summary>
public sealed class CrashStatsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ml-crashstats-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static CrashStatsMod Mod(string id, int modSets, int crashes = 5, int clean = 0, double? rate = null, string? frame = "Diplomacy.Behaviors.WarBehavior.Tick()") =>
        new(id, "v1.2.13", modSets, crashes, clean, rate, frame is null ? null : new CrashStatsTop("System.NullReferenceException", frame));

    private static CrashStats Stats(double? allRate = 0.1, CrashStatsMod[]? mods = null, CrashStatsModSet[]? sets = null) =>
        new(new CrashStatsFile("2026-11-25", 7, new CrashStatsTotals(10, 100, allRate), mods ?? [], sets ?? []), Now);

    [Fact]
    public void A_mod_is_named_once_it_crashed_in_enough_mod_sets_with_where()
    {
        var stats = Stats(mods: [Mod("Diplomacy", CrashStats.MinModSets, crashes: 9), Mod("Rare", CrashStats.MinModSets - 1)]);
        var note = stats.ForMod("Diplomacy", "v1.2.13");
        Assert.Equal(new CrashModNote(CrashStats.MinModSets, 9, "Diplomacy.Behaviors.WarBehavior.Tick"), note);
        Assert.Null(stats.ForMod("Rare", "v1.2.13"));
        Assert.Null(stats.ForMod("Diplomacy", "v1.2.14"));   // another version is another row
        Assert.NotNull(stats.ForMod("diplomacy", "v1.2.13")); // ids as the game compares them
        Assert.Null(stats.ForMod("Unknown", "v1"));
    }

    [Fact]
    public void A_mod_whose_crash_rate_is_ordinary_is_not_named()
    {
        // Harmony is in every crashed mod set; with enough clean sessions its rate shows it is no worse than any.
        var stats = Stats(allRate: 0.1, mods: [Mod("Bannerlord.Harmony", 20, clean: 200, rate: 0.15), Mod("Bad", 20, clean: 200, rate: 0.16), Mod("Few", 20, clean: CrashStats.MinCleanForRate - 1, rate: 0.01)]);
        Assert.Null(stats.ForMod("Bannerlord.Harmony", "v1.2.13"));
        Assert.NotNull(stats.ForMod("Bad", "v1.2.13"));
        Assert.NotNull(stats.ForMod("Few", "v1.2.13")); // too few clean sessions to clear it
        Assert.NotNull(Stats(allRate: null, mods: [Mod("NoRate", 20, clean: 200, rate: 0.01)]).ForMod("NoRate", "v1.2.13"));
    }

    [Fact]
    public void A_mod_set_is_named_after_repeated_crashes_unless_its_rate_is_ordinary()
    {
        var stats = Stats(sets: [new("aaaa000000000000", CrashStats.MinSetCrashes, 0, null), new("bbbb000000000000", 1, 0, null), new("cccc000000000000", 5, 100, 0.05)]);
        Assert.Equal(new CrashSetNote(CrashStats.MinSetCrashes, 0), stats.ForModSet("aaaa000000000000"));
        Assert.Null(stats.ForModSet("bbbb000000000000"));
        Assert.Null(stats.ForModSet("cccc000000000000"));
        Assert.Null(stats.ForModSet("dddd000000000000"));
        Assert.Null(stats.ForModSet(null));
    }

    [Fact]
    public void Where_drops_the_parameters_and_keeps_it_short()
    {
        Assert.Equal("A.B.C", CrashStats.Where(new("T", "A.B.C(Int32, String)")));
        Assert.Null(CrashStats.Where(new("T", null)));
        Assert.Null(CrashStats.Where(null));
        Assert.Equal(120, CrashStats.Where(new("T", new string('x', 300)))!.Length);
    }

    [Fact]
    public void The_mod_set_hash_is_the_workers()
    {
        // The worker's hash of "Native@v1.3.4\nBannerlord.Harmony@v2.3.3\nDiplomacy@v1.2.13\nNoVersion@" (node, crypto.subtle).
        ReportedMod[] mods = [new("Native", "v1.3.4"), new("Bannerlord.Harmony", "v2.3.3"), new("Diplomacy", "v1.2.13"), new("NoVersion", null)];
        Assert.Equal("f53fba8fdefd143d", CrashStats.ModSetHash(mods));
        Assert.NotEqual(CrashStats.ModSetHash(mods), CrashStats.ModSetHash(mods.Reverse()));
    }

    private const string Answer = """
        {"since":"2026-11-25","days":7,"totals":{"crashes":4,"clean":2,"rate":2},
         "mods":[{"id":"Diplomacy","version":"v1.2.13","modSets":3,"crashes":4,"clean":2,"rate":2,"top":{"type":"System.NullReferenceException","frame":"Diplomacy.Behaviors.WarBehavior.Tick()"}}],
         "modSets":[{"modSet":"f53fba8fdefd143d","crashes":2,"clean":0,"rate":null}]}
        """;

    [Fact]
    public async Task A_fetched_copy_is_cached_and_not_fetched_again_until_it_is_due()
    {
        var cache = new CrashStatsCache(_dir, new Uri("https://w.example/reports/public"));
        var handler = new Handler(_ => Ok(Answer));
        using var http = new HttpClient(handler);
        Assert.True(cache.NeedsRefresh(Now));
        Assert.True(await cache.RefreshAsync(http, Now));
        Assert.Equal("https://w.example/reports/public", handler.Requests.Single().RequestUri!.AbsoluteUri);
        Assert.Null(handler.Requests.Single().Content); // a GET with nothing in it

        var stats = cache.Load(Now.AddHours(1));
        Assert.NotNull(stats?.ForMod("Diplomacy", "v1.2.13"));
        Assert.NotNull(stats.ForModSet("f53fba8fdefd143d"));

        Assert.False(await cache.RefreshAsync(http, Now.AddHours(1)));
        Assert.Single(handler.Requests);
        Assert.True(cache.NeedsRefresh(Now + CrashStatsCache.RefreshAfter + TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task A_copy_older_than_a_week_is_not_used()
    {
        var cache = new CrashStatsCache(_dir, new Uri("https://w.example/reports/public"));
        using var http = new HttpClient(new Handler(_ => Ok(Answer)));
        await cache.RefreshAsync(http, Now);
        Assert.NotNull(cache.Load(Now + CrashStatsCache.MaxAge - TimeSpan.FromHours(1)));
        Assert.Null(cache.Load(Now + CrashStatsCache.MaxAge + TimeSpan.FromHours(1)));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, Answer)]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"days":7,"mods":null,"modSets":[]}""")]
    [InlineData(HttpStatusCode.OK, """{"days":7,"mods":[{"id":"X","modSets":-1}],"modSets":[]}""")]
    [InlineData(HttpStatusCode.OK, """{"days":0,"mods":[],"modSets":[]}""")]
    public async Task A_bad_answer_keeps_the_last_good_copy_and_throws_nothing(HttpStatusCode status, string body)
    {
        var cache = new CrashStatsCache(_dir, new Uri("https://w.example/reports/public"));
        using (var good = new HttpClient(new Handler(_ => Ok(Answer)))) await cache.RefreshAsync(good, Now);
        var later = Now + CrashStatsCache.RefreshAfter + TimeSpan.FromHours(1);
        using var bad = new HttpClient(new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));
        Assert.False(await cache.RefreshAsync(bad, later));
        Assert.Equal(Now, cache.Load(later)!.FetchedAtUtc);
    }

    [Fact]
    public async Task Offline_too_large_or_switched_off_is_quiet()
    {
        var cache = new CrashStatsCache(_dir, new Uri("https://w.example/reports/public"));
        using (var offline = new HttpClient(new Handler(_ => throw new HttpRequestException("no network"))))
            Assert.False(await cache.RefreshAsync(offline, Now));
        var huge = "{\"days\":7,\"modSets\":[],\"mods\":[" + string.Join(",", Enumerable.Repeat("""{"id":"X","modSets":1,"crashes":1,"clean":0}""", 20000)) + "]}";
        using (var big = new HttpClient(new Handler(_ => Ok(huge))))
            Assert.False(await cache.RefreshAsync(big, Now));
        Assert.Null(cache.Load(Now));

        var off = new CrashStatsCache(_dir, CrashStatsCache.PublicUri(ServerReportClient.EndpointFor("off")));
        Assert.False(off.Enabled);
        Assert.False(off.NeedsRefresh(Now));
        Assert.Equal("https://x.example/reports/public", CrashStatsCache.PublicUri(new Uri("https://x.example/reports/"))!.AbsoluteUri);
    }

    [Fact]
    public void A_damaged_cache_file_is_ignored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, CrashStatsCache.FileName), "{ broken");
        var cache = new CrashStatsCache(_dir, new Uri("https://w.example/reports/public"));
        Assert.Null(cache.Load(Now));
        Assert.True(cache.NeedsRefresh(Now));
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }
}
