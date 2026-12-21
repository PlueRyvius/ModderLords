using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ModderLords.Core.Compat;

namespace ModderLords.Core.Export;

/// <summary>How sharing or opening a list went: the code or the list, or why not, in words for the status bar.</summary>
/// <param name="AddressLeftOut">The share server is older than <see cref="ModListFile.ServerAddress"/> and refused it,
/// so the list was shared without it.</param>
public sealed record SharedListResult(bool Ok, string Message, string? Code = null, ModListFile? List = null, bool AddressLeftOut = false);

/// <summary>
/// Share codes for mod lists, through the lists endpoint of ModderLords' worker (worker/compat-intake/src/lists.js).
/// What is sent is the list Export writes: its name, the mods with their versions, roles, links and client-only
/// folders, and where Coop loads. Nothing else, and only when the user presses Get share code.
/// </summary>
public static class SharedListClient
{
    public const string DefaultEndpoint = "https://modderlords-compat-intake.modderlords.workers.dev/lists";

    /// <summary>Overrides <see cref="DefaultEndpoint"/>, for a worker run locally; "off" turns share codes off.</summary>
    public const string EndpointVariable = "MODDERLORDS_SHARED_LISTS";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The worker's alphabet: Crockford base32, upper case.</summary>
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static Uri? Endpoint => EndpointFor(Environment.GetEnvironmentVariable(EndpointVariable));

    public static Uri? EndpointFor(string? variable) => variable?.Trim().ToLowerInvariant() switch
    {
        null or "" => CompatIntakeClient.Parse(DefaultEndpoint),
        "off" or "0" or "false" or "no" => null,
        _ => CompatIntakeClient.Parse(variable),
    };

    /// <summary>
    /// A code as people type it ("ml-7kq2xd", "7KQ2XD", O for 0, I or L for 1) in the form shown, "ML-7KQ2XD"; null when
    /// it cannot be one. The worker reads codes the same way.
    /// </summary>
    public static string? NormalizeCode(string? text)
    {
        var raw = (text ?? "").Trim().ToUpperInvariant();
        if (raw.StartsWith("ML-", StringComparison.Ordinal)) raw = raw[3..];
        else if (raw.StartsWith("ML", StringComparison.Ordinal) && raw.Length == 8) raw = raw[2..];
        raw = raw.Replace('O', '0').Replace('I', '1').Replace('L', '1');
        return raw.Length == 6 && raw.All(Alphabet.Contains) ? "ML-" + raw : null;
    }

    public static async Task<SharedListResult> ShareAsync(HttpClient http, Uri endpoint, ModListFile list, CancellationToken ct = default)
    {
        var result = await PostAsync(http, endpoint, list, ct);
        // A share server from before ServerAddress refuses fields it does not know: the mod list still matters more.
        if (!result.Ok && list.ServerAddress is not null && result.Message.Contains("\"ServerAddress\"", StringComparison.Ordinal))
            return await PostAsync(http, endpoint, list with { ServerAddress = null }, ct) with { AddressLeftOut = true };
        return result;
    }

    private static async Task<SharedListResult> PostAsync(HttpClient http, Uri endpoint, ModListFile list, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var content = new StringContent(list.ToJson(), Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await http.PostAsync(endpoint, content, timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            if (response.StatusCode != HttpStatusCode.Created) return new SharedListResult(false, ErrorFrom(response.StatusCode, body));
            return Field(body, "code") is { } code && NormalizeCode(code) is { } clean
                ? new SharedListResult(true, "shared", clean)
                : new SharedListResult(false, "the share server did not give a code");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new SharedListResult(false, "the share server did not answer in time"); }
        catch (HttpRequestException ex) { return new SharedListResult(false, "could not reach the share server (" + ex.Message + ")"); }
    }

    public static async Task<SharedListResult> GetAsync(HttpClient http, Uri endpoint, string code, CancellationToken ct = default)
    {
        if (NormalizeCode(code) is not { } clean) return new SharedListResult(false, "that is not a share code (they look like ML-7KQ2XD)");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await http.GetAsync(new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/" + clean), timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return new SharedListResult(false, $"no list has the share code {clean}; it may have expired");
            if (response.StatusCode != HttpStatusCode.OK) return new SharedListResult(false, ErrorFrom(response.StatusCode, body));
            try { return new SharedListResult(true, "read", clean, ModListFile.Parse(body, clean)); }
            catch (InvalidOperationException ex) { return new SharedListResult(false, ex.Message); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new SharedListResult(false, "the share server did not answer in time"); }
        catch (HttpRequestException ex) { return new SharedListResult(false, "could not reach the share server (" + ex.Message + ")"); }
    }

    private static string? Field(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The worker's own reason ("Too many lists shared from here today…") and what it refused, or the status code.</summary>
    private static string ErrorFrom(HttpStatusCode status, string body)
    {
        if (Field(body, "error") is not { } e) return $"the share server answered {(int)status}";
        var problems = Problems(body);
        return $"the share server answered {(int)status}: {e}" + (problems.Count > 0 ? " (" + string.Join(" ", problems) + ")" : "");
    }

    private static List<string> Problems(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("problems", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(5).ToList()
                : [];
        }
        catch (JsonException) { return []; }
    }
}
