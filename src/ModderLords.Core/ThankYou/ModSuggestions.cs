using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModderLords.Core.Compat;

namespace ModderLords.Core.ThankYou;

/// <summary>A mod page a player can suggest: a Bannerlord mod on Nexus Mods, or a Steam Workshop item.</summary>
/// <param name="Site">"nexus" or "steam".</param>
/// <param name="Key">The mod whatever form the link took, e.g. nexus:1234.</param>
/// <param name="Url">The plain address shown and opened.</param>
public sealed partial record ModSuggestionLink(string Site, string Key, string Url)
{
    public const int MaxName = 80;

    /// <summary>The page a link points at, or null. The same rules as the worker's parseModLink (worker/compat-intake).</summary>
    public static ModSuggestionLink? Parse(string? text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp))
            return null;
        var host = u.Host.ToLowerInvariant();
        if (host is "nexusmods.com" or "www.nexusmods.com")
        {
            var m = NexusPath().Match(u.AbsolutePath);
            if (!m.Success) return null;
            var id = long.Parse(m.Groups[1].Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new("nexus", "nexus:" + id, "https://www.nexusmods.com/mountandblade2bannerlord/mods/" + id);
        }
        if (host is "steamcommunity.com" or "www.steamcommunity.com")
        {
            if (!SteamPath().IsMatch(u.AbsolutePath)) return null;
            var query = System.Web.HttpUtility.ParseQueryString(u.Query);
            var id = query["id"];
            if (id is null || !SteamId().IsMatch(id)) return null;
            id = id.TrimStart('0') is { Length: > 0 } t ? t : "0";
            return new("steam", "steam:" + id, "https://steamcommunity.com/sharedfiles/filedetails/?id=" + id);
        }
        return null;
    }

    /// <summary>The name as it will be shown, or null when the worker would refuse it.</summary>
    public static string? CleanName(string? text)
    {
        if (text is null) return null;
        var name = Whitespace().Replace(ControlChars().Replace(text, " "), " ").Trim();
        if (name.Length < 2 || name.Length > MaxName) return null;
        if (LinkLike().IsMatch(name)) return null;
        return name;
    }

    [GeneratedRegex(@"^/(?:games/)?mountandblade2bannerlord/mods/(\d{1,9})(?:/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex NexusPath();
    [GeneratedRegex(@"^/(?:sharedfiles|workshop)/filedetails/?$", RegexOptions.IgnoreCase)]
    private static partial Regex SteamPath();
    [GeneratedRegex(@"^\d{1,20}$")]
    private static partial Regex SteamId();
    [GeneratedRegex(@"[\u0000-\u001f\u007f]")]
    private static partial Regex ControlChars();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
    [GeneratedRegex(@"https?:|www\.", RegexOptions.IgnoreCase)]
    private static partial Regex LinkLike();
}

/// <summary>One suggested mod, as the worker lists it. <see cref="Voted"/> is whether this PC's address voted for it.</summary>
public sealed record ModSuggestion(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("site")] string Site,
    [property: JsonPropertyName("votes")] int Votes,
    [property: JsonPropertyName("voted")] bool Voted);

/// <summary>How a request went: the list or the one suggestion on success, otherwise <see cref="Message"/> says why not.</summary>
public sealed record ModSuggestionsResult(bool Ok, IReadOnlyList<ModSuggestion> Suggestions, ModSuggestion? Suggestion, bool Existed, string Message);

/// <summary>
/// Talks to the mod-suggestion endpoints of ModderLords' worker (<c>worker/compat-intake</c>, src/suggestions.js), for
/// the Thank you tab: list the suggestions, suggest a mod by its Nexus or Steam page, vote and take a vote back.
/// </summary>
public static class ModSuggestionsClient
{
    public const string DefaultEndpoint = "https://modderlords-compat-intake.andrewhemphill-ah.workers.dev/suggestions";

    /// <summary>Overrides <see cref="DefaultEndpoint"/>, for a worker run locally.</summary>
    public const string EndpointVariable = "MODDERLORDS_SUGGESTIONS";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Where to send, or null. Only https, except to this PC (a local worker).</summary>
    public static Uri? Endpoint => CompatIntakeClient.Parse(Environment.GetEnvironmentVariable(EndpointVariable) is { Length: > 0 } v ? v : DefaultEndpoint);

    public static Task<ModSuggestionsResult> ListAsync(HttpClient http, Uri endpoint, CancellationToken ct = default) =>
        Send(http, new HttpRequestMessage(HttpMethod.Get, endpoint), ct);

    public static Task<ModSuggestionsResult> SuggestAsync(HttpClient http, Uri endpoint, string name, string url, CancellationToken ct = default) =>
        Send(http, new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(new { name, url }) }, ct);

    public static Task<ModSuggestionsResult> VoteAsync(HttpClient http, Uri endpoint, long id, bool vote, CancellationToken ct = default) =>
        Send(http, new HttpRequestMessage(vote ? HttpMethod.Post : HttpMethod.Delete, new Uri(endpoint.ToString().TrimEnd('/') + $"/{id}/vote")), ct);

    private static async Task<ModSuggestionsResult> Send(HttpClient http, HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using (request)
            using (var response = await http.SendAsync(request, timeout.Token))
            {
                var reply = await ReadReply(response, timeout.Token);
                if (response.IsSuccessStatusCode && reply is not null)
                    return new ModSuggestionsResult(true, reply.Suggestions ?? [], reply.Suggestion, reply.Existed, "ok");
                var why = response.StatusCode switch
                {
                    HttpStatusCode.UnprocessableEntity => reply?.Problems is { Length: > 0 } p ? string.Join(" ", p.Take(3)) : reply?.Error ?? "the suggestion was refused",
                    HttpStatusCode.TooManyRequests => reply?.Error ?? "too many requests for now",
                    // 404: a worker deployed before suggestions existed; 503: deployed without the database yet.
                    HttpStatusCode.ServiceUnavailable or HttpStatusCode.NotFound => "suggestions are not available yet",
                    _ => reply?.Error ?? $"the server answered {(int)response.StatusCode}",
                };
                return Failed(why.TrimEnd('.'));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Failed("the server did not answer in time"); }
        catch (HttpRequestException ex) { return Failed("could not reach the server (" + ex.Message + ")"); }
    }

    private static ModSuggestionsResult Failed(string why) => new(false, [], null, false, why);

    private sealed record Reply(
        [property: JsonPropertyName("suggestions")] ModSuggestion[]? Suggestions,
        [property: JsonPropertyName("suggestion")] ModSuggestion? Suggestion,
        [property: JsonPropertyName("existed")] bool Existed,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("problems")] string[]? Problems);

    private static async Task<Reply?> ReadReply(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadFromJsonAsync<Reply>(ct); }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}
