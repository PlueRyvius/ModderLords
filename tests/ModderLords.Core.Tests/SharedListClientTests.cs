using System.Net;
using System.Net.Http;
using System.Text.Json;
using ModderLords.Core.Export;
using ModderLords.Core.Overlay;

namespace ModderLords.Core.Tests;

/// <summary>Share codes for mod lists (2026-12-04): the app's side of worker/compat-intake/src/lists.js.</summary>
public sealed class SharedListClientTests
{
    private static ModListFile List => new()
    {
        Name = "weekend",
        Coop = new ModListFile.CoopRef("Coop", "v0.1.8"),
        Mods = [new ModListFile.ModEntry("Bannerlord.Harmony", "v2.4.2", "https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632", ServerRole.Run, false),
                new ModListFile.ModEntry("Coop", "v0.1.8", null, ServerRole.Run, false)],
        ClientOfficialModules = ["Native", "SandBoxCore", "Sandbox"],
    };

    [Theory]
    [InlineData("ML-7KQ2XD", "ML-7KQ2XD")]
    [InlineData(" ml-7kq2xd ", "ML-7KQ2XD")]
    [InlineData("7kq2xd", "ML-7KQ2XD")]
    [InlineData("ML7KQ2XD", "ML-7KQ2XD")]
    [InlineData("7KQ2OI", "ML-7KQ201")]
    [InlineData("7KQ2X", null)]
    [InlineData("7KQ2XU", null)]
    [InlineData("", null)]
    public void Reads_codes_the_way_people_type_them(string typed, string? expected) => Assert.Equal(expected, SharedListClient.NormalizeCode(typed));

    /// <summary>
    /// The worker refuses fields it does not know. If ModListFile gains a property, add it to TOP (or DERIVED, for a
    /// read-only one) in worker/compat-intake/src/lists.js, then here.
    /// </summary>
    [Fact]
    public void Exports_only_the_fields_the_worker_knows()
    {
        using var doc = JsonDocument.Parse(List.ToJson());
        Assert.Equal(["ClientOfficialModules", "ClientOptionalIds", "Coop", "CoopPositionUnknown", "ExportedAt", "FormatVersion", "Mods", "Name"],
            doc.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Id", "Role", "ServerAuthoritative", "Source", "Version"],
            doc.RootElement.GetProperty("Mods")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Shares_a_list_and_reads_it_back()
    {
        string? posted = null;
        var http = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posted = await request.Content!.ReadAsStringAsync();
                return Json(HttpStatusCode.Created, """{"code":"ML-7KQ2XD","keptDays":90}""");
            }
            Assert.Equal("https://w.example/lists/ML-7KQ2XD", request.RequestUri!.AbsoluteUri);
            return Json(HttpStatusCode.OK, posted!);
        }));
        var endpoint = new Uri("https://w.example/lists");

        var shared = await SharedListClient.ShareAsync(http, endpoint, List);
        Assert.True(shared.Ok, shared.Message);
        Assert.Equal("ML-7KQ2XD", shared.Code);

        var read = await SharedListClient.GetAsync(http, endpoint, "ml-7kq2xd");
        Assert.True(read.Ok, read.Message);
        Assert.Equal(["Bannerlord.Harmony", "Coop"], read.List!.Mods.Select(m => m.Id));
    }

    [Fact]
    public async Task Says_why_when_the_worker_refuses_or_the_code_is_unknown()
    {
        var http = new HttpClient(new Handler(request => Task.FromResult(request.Method == HttpMethod.Post
            ? Json(HttpStatusCode.TooManyRequests, """{"error":"Too many lists shared from here today. Try again tomorrow."}""")
            : Json(HttpStatusCode.NotFound, """{"error":"No list has that share code."}"""))));
        var endpoint = new Uri("https://w.example/lists");
        Assert.Contains("Too many lists", (await SharedListClient.ShareAsync(http, endpoint, List)).Message);
        Assert.Contains("may have expired", (await SharedListClient.GetAsync(http, endpoint, "ML-000000")).Message);
        Assert.Contains("not a share code", (await SharedListClient.GetAsync(http, endpoint, "hello")).Message);
    }

    [Fact]
    public async Task A_server_address_travels_with_the_list_and_back()
    {
        string? posted = null;
        var http = new HttpClient(new Handler(async request =>
        {
            if (request.Method == HttpMethod.Post) { posted = await request.Content!.ReadAsStringAsync(); return Json(HttpStatusCode.Created, """{"code":"ML-7KQ2XD"}"""); }
            return Json(HttpStatusCode.OK, posted!);
        }));
        var endpoint = new Uri("https://w.example/lists");
        var shared = await SharedListClient.ShareAsync(http, endpoint, List with { ServerAddress = "203.0.113.7:4200" });
        Assert.True(shared.Ok, shared.Message);
        Assert.False(shared.AddressLeftOut);
        Assert.Equal("203.0.113.7:4200", (await SharedListClient.GetAsync(http, endpoint, "ML-7KQ2XD")).List!.ServerAddress);
        // Absent when there is none, so the worker's other lists are unchanged.
        Assert.DoesNotContain("ServerAddress", List.ToJson());
    }

    [Fact]
    public async Task A_share_server_older_than_the_address_still_gets_the_list()
    {
        var bodies = new List<string>();
        var http = new HttpClient(new Handler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            bodies.Add(body);
            return body.Contains("ServerAddress")
                ? Json((HttpStatusCode)422, """{"error":"The list was refused.","problems":["Unknown field \"ServerAddress\"."]}""")
                : Json(HttpStatusCode.Created, """{"code":"ML-7KQ2XD"}""");
        }));
        var shared = await SharedListClient.ShareAsync(http, new Uri("https://w.example/lists"), List with { ServerAddress = "203.0.113.7:4200" });
        Assert.True(shared.Ok, shared.Message);
        Assert.True(shared.AddressLeftOut);
        Assert.Equal(2, bodies.Count);
    }

    [Theory]
    [InlineData("203.0.113.7", 4200, "203.0.113.7:4200")]
    [InlineData("play.example.org", 7210, "play.example.org:7210")]
    [InlineData("2001:db8::7", 4200, "[2001:db8::7]:4200")]
    [InlineData("203.0.113.7", 0, null)]
    [InlineData("a b", 4200, null)]
    [InlineData("", 4200, null)]
    public void Server_addresses_are_written_as_players_type_them(string host, int port, string? expected) =>
        Assert.Equal(expected, ModListFile.FormatServerAddress(host, port));

    [Fact]
    public void A_list_naming_something_other_than_an_address_shows_none()
    {
        var json = (List with { ServerAddress = "203.0.113.7:4200" }).ToJson().Replace("203.0.113.7:4200", "javascript:alert(1)");
        Assert.Null(ModListFile.Parse(json, "test").ServerAddress);
    }

    [Fact]
    public void The_endpoint_can_be_moved_or_turned_off()
    {
        Assert.Equal(SharedListClient.DefaultEndpoint, SharedListClient.EndpointFor(null)!.AbsoluteUri);
        Assert.Null(SharedListClient.EndpointFor("off"));
        Assert.Equal("http://localhost:8787/lists", SharedListClient.EndpointFor("http://localhost:8787/lists")!.AbsoluteUri);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer(request);
    }
}
