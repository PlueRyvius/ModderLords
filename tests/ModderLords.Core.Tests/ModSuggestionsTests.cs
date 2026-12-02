using System.Net;
using System.Text;
using ModderLords.Core.ThankYou;
using Xunit;

namespace ModderLords.Core.Tests;

public class ModSuggestionsTests
{
    // The same cases as worker/compat-intake/test/suggestions.test.js, so the app and the worker agree on links.
    [Theory]
    [InlineData("https://www.nexusmods.com/mountandblade2bannerlord/mods/1234?tab=files", "nexus:1234", "https://www.nexusmods.com/mountandblade2bannerlord/mods/1234")]
    [InlineData("https://nexusmods.com/games/mountandblade2bannerlord/mods/1234/", "nexus:1234", "https://www.nexusmods.com/mountandblade2bannerlord/mods/1234")]
    [InlineData("  https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632&searchtext= ", "steam:2859188632", "https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632")]
    [InlineData("https://steamcommunity.com/workshop/filedetails/?id=2859188632", "steam:2859188632", "https://steamcommunity.com/sharedfiles/filedetails/?id=2859188632")]
    public void Nexus_and_Steam_links_are_recognised(string link, string key, string url)
    {
        var parsed = ModSuggestionLink.Parse(link);
        Assert.NotNull(parsed);
        Assert.Equal(key, parsed.Key);
        Assert.Equal(url, parsed.Url);
    }

    [Theory]
    [InlineData("nexusmods.com/mountandblade2bannerlord/mods/1234")]
    [InlineData("https://www.nexusmods.com/skyrimspecialedition/mods/1234")]
    [InlineData("https://steamcommunity.com/id/someone")]
    [InlineData("https://steamcommunity.evil.example/sharedfiles/filedetails/?id=1")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_links_are_refused(string? link) => Assert.Null(ModSuggestionLink.Parse(link));

    [Theory]
    [InlineData("  Diplomacy \n Fixes ", "Diplomacy Fixes")]
    [InlineData("x", null)]
    [InlineData("see https://example.com", null)]
    [InlineData(null, null)]
    public void Names_are_tidied_or_refused(string? name, string? expected) => Assert.Equal(expected, ModSuggestionLink.CleanName(name));

    [Fact]
    public async Task The_list_is_read_from_the_worker_reply()
    {
        var json = """{"suggestions":[{"id":3,"name":"Diplomacy","url":"https://www.nexusmods.com/mountandblade2bannerlord/mods/1234","site":"nexus","votes":5,"voted":true}]}""";
        using var http = new HttpClient(new Handler(HttpStatusCode.OK, json));
        var result = await ModSuggestionsClient.ListAsync(http, new Uri("https://w.example/suggestions"));
        Assert.True(result.Ok);
        var s = Assert.Single(result.Suggestions);
        Assert.Equal((3L, "Diplomacy", 5, true), (s.Id, s.Name, s.Votes, s.Voted));
    }

    [Fact]
    public async Task A_vote_goes_to_the_suggestions_own_address()
    {
        var handler = new Handler(HttpStatusCode.OK, """{"suggestion":{"id":3,"name":"A","url":"u","site":"steam","votes":2,"voted":false}}""");
        using var http = new HttpClient(handler);
        var result = await ModSuggestionsClient.VoteAsync(http, new Uri("https://w.example/suggestions"), 3, vote: false);
        Assert.True(result.Ok);
        Assert.Equal(HttpMethod.Delete, handler.Last!.Method);
        Assert.Equal("https://w.example/suggestions/3/vote", handler.Last.RequestUri!.ToString());
        Assert.Equal(2, result.Suggestion!.Votes);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"error":"refused","problems":["The link must be a mod page."]}""", "The link must be a mod page")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":"Too many suggestions from here in the last hour."}""", "Too many suggestions from here in the last hour")]
    [InlineData(HttpStatusCode.NotFound, """{"error":"Not found."}""", "suggestions are not available yet")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":"x"}""", "suggestions are not available yet")]
    [InlineData(HttpStatusCode.BadGateway, "<html>", "the server answered 502")]
    public async Task Refusals_say_why(HttpStatusCode status, string reply, string message)
    {
        using var http = new HttpClient(new Handler(status, reply));
        var result = await ModSuggestionsClient.SuggestAsync(http, new Uri("https://w.example/suggestions"), "A", "https://example.com");
        Assert.False(result.Ok);
        Assert.Equal(message, result.Message);
    }

    private sealed class Handler(HttpStatusCode status, string reply) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(reply, Encoding.UTF8, "application/json") });
        }
    }
}
