using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModderLords.Core.ThankYou;

namespace ModderLords.Foundry;

/// <summary>One mod people asked for, whether on the donation board, in the app's suggestions, or both.</summary>
public sealed class Asked
{
    public string Name { get; set; } = "";
    public string Link { get; set; } = "";
    /// <summary>How many asked: board requests plus votes in the app.</summary>
    public int Count { get; set; }
    public bool OnBoardForm { get; set; }
    public bool InApp { get; set; }
    /// <summary>The board's status for the mod when it is already there (funding, in_progress, released, hidden), else empty.</summary>
    public string BoardStatus { get; set; } = "";
}

public sealed record AskedResult(IReadOnlyList<Asked> Mods, string Problem);
public sealed record PublishResult(bool Ok, bool Created, string Status, string Problem);

/// <summary>One line of a mod's public feature list, as the board takes it.</summary>
public sealed record BoardFeature(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("note")] string? Note);

/// <summary>
/// The Foundry's link to the donation board (worker/commissions, src/api.js) and to the app's suggestions. It reads
/// what people asked for and publishes a mod's size, "why it's this size" text and feature list. The board's key is a
/// file in the user's profile, never in the Foundry's folder, and can do only those two things.
/// </summary>
public sealed class Board(HttpClient http, Uri? board = null, Uri? suggestions = null, string? keyPath = null)
{
    public const string DefaultBoard = "https://modderlords-commissions.modderlords.workers.dev/";
    /// <summary>Overrides <see cref="DefaultBoard"/>, for a board run locally.</summary>
    public const string BoardVariable = "MODDERLORDS_BOARD";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly Uri _board = board ?? new Uri(Environment.GetEnvironmentVariable(BoardVariable) is { Length: > 0 } v ? v : DefaultBoard);
    private readonly Uri? _suggestions = suggestions ?? ModSuggestionsClient.Endpoint;
    public string KeyPath { get; } = keyPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "modderlords-foundry-board-key.txt");

    private string? Key => File.Exists(KeyPath) && File.ReadAllText(KeyPath).Trim() is { Length: >= 24 } key ? key : null;
    public bool HasKey => Key != null;
    public string NoKey => $"The board's key is not on this PC. It belongs in {KeyPath}.";

    /// <summary>The same mod, whatever form its link took: its Nexus or Workshop page, else its name ignoring case.</summary>
    public static string Match(string? name, string? link) =>
        ModSuggestionLink.Parse(link)?.Key ?? "name:" + (name ?? "").Trim().ToLowerInvariant();

    /// <summary>Where a link leads, in a word.</summary>
    public static string Site(string? link) => ModSuggestionLink.Parse(link)?.Site switch
    {
        "nexus" => "Nexus",
        "steam" => "Workshop",
        _ => Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase) ? "GitHub"
            : string.IsNullOrWhiteSpace(link) ? "No link" : "Other site",
    };

    /// <summary>Everything people asked for, most asked first. A source that fails is named in Problem; the other still shows.</summary>
    public async Task<AskedResult> AskedAsync(CancellationToken ct = default)
    {
        var mods = new Dictionary<string, Asked>();
        var problems = new List<string>();
        Asked Get(string name, string? link)
        {
            var key = Match(name, link);
            if (!mods.TryGetValue(key, out var a)) mods[key] = a = new() { Name = name, Link = ModSuggestionLink.Parse(link)?.Url ?? link ?? "" };
            if (a.Link.Length == 0 && !string.IsNullOrWhiteSpace(link)) a.Link = link;
            return a;
        }

        if (Key is not { } key) problems.Add(NoKey);
        else
        {
            var (reply, problem) = await Send<RequestsReply>(new(HttpMethod.Get, new Uri(_board, "api/requests")), key, ct);
            if (reply == null) problems.Add("The board: " + problem);
            else
            {
                foreach (var r in reply.Requests ?? [])
                {
                    var a = Get(r.Name ?? "", r.Link);
                    a.Count += Math.Max(1, r.Count);
                    a.OnBoardForm = true;
                }
                // A mod already on the board only marks a line that someone asked for; it adds none.
                foreach (var m in reply.Mods ?? [])
                    if (mods.TryGetValue(Match(m.Name, m.Link), out var a)) a.BoardStatus = m.Status ?? "";
            }
        }

        if (_suggestions != null)
        {
            var list = await ModSuggestionsClient.ListAsync(http, _suggestions, ct);
            if (!list.Ok) problems.Add("The app's suggestions: " + list.Message);
            foreach (var s in list.Suggestions)
            {
                var a = Get(s.Name, s.Url);
                a.Count += Math.Max(1, s.Votes);
                a.InApp = true;
            }
        }
        return new(mods.Values.Where(a => a.Name.Length > 0).OrderByDescending(a => a.Count).ThenBy(a => a.Name).ToList(), string.Join(" ", problems));
    }

    /// <summary>Sets a mod's size, "why" text and feature list on the board; null leaves that one as it is. A mod the
    /// board does not have is added hidden. <paramref name="size"/> other than small, medium, large or huge is not sent.</summary>
    public async Task<PublishResult> PublishAsync(string name, string? link, string? size, string? whyJson, IReadOnlyList<BoardFeature>? features, CancellationToken ct = default)
    {
        if (Key is not { } key) return new(false, false, "", NoKey);
        var body = new Dictionary<string, object?> { ["name"] = name };
        if (!string.IsNullOrWhiteSpace(link)) body["link"] = link;
        if (size is "small" or "medium" or "large" or "huge") body["size"] = size;
        if (whyJson != null) body["why"] = JsonSerializer.Deserialize<JsonElement>(whyJson);
        if (features != null) body["features"] = features;
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_board, "api/mod")) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        var (reply, problem) = await Send<PublishReply>(request, key, ct);
        return reply == null ? new(false, false, "", problem) : new(true, reply.Created, reply.Status ?? "", "");
    }

    private async Task<(T? Reply, string Problem)> Send<T>(HttpRequestMessage request, string key, CancellationToken ct) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using (request)
            using (var response = await http.SendAsync(request, timeout.Token))
            {
                var text = await response.Content.ReadAsStringAsync(timeout.Token);
                if (response.IsSuccessStatusCode) return (JsonSerializer.Deserialize<T>(text, FoundryStore.Json), "it sent an empty answer");
                var error = Try(() => JsonSerializer.Deserialize<ErrorReply>(text, FoundryStore.Json)?.Error);
                return (null, response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "it refused this PC's key.",
                    HttpStatusCode.NotFound => "it has no key set, or is an older version.",
                    _ => error ?? $"it answered {(int)response.StatusCode}.",
                });
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, "it did not answer in time."); }
        catch (HttpRequestException ex) { return (null, $"it could not be reached ({ex.Message})."); }
        catch (JsonException) { return (null, "its answer could not be read."); }
    }

    private static string? Try(Func<string?> read) { try { return read(); } catch (JsonException) { return null; } }

    private sealed record RequestsReply(List<RequestLine>? Requests, List<ModLine>? Mods);
    private sealed record RequestLine(string? Name, string? Link, int Count);
    private sealed record ModLine(string? Name, string? Link, string? Status);
    private sealed record PublishReply(string? Status, bool Created);
    private sealed record ErrorReply(string? Error);
}
