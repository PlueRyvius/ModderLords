using System.Net.Http;
using System.Text.Json;

namespace ModderLords.Core.CoopDownload;

/// <summary>What asking for the latest Coop release found. <see cref="Reached"/> is false when GitHub could not be asked.</summary>
public sealed record CoopFeedResult(CoopManifest? Manifest, bool Reached, string? Problem = null)
{
    public static CoopFeedResult Unreachable(string? why = null) => new(null, false, why);
}

/// <summary>
/// Finds the newest Bannerlord Coop release: GitHub's <c>releases/latest</c> (which skips drafts and prereleases), then
/// that release's <c>manifest.json</c>. Read-only and quiet: it runs on startup, so every failure means "nothing to
/// offer", never an error in front of the user.
/// </summary>
public static class CoopReleaseFeed
{
    public const string Repository = "Bannerlord-Coop-Team/BannerlordCoop";
    public const string ManifestAssetName = "manifest.json";

    /// <summary>
    /// Points the check at a local manifest.json (or an https URL of one) so the whole download path can be tried
    /// without GitHub. Not documented for users.
    /// </summary>
    public const string FeedOverrideEnvVar = "MODDERLORDS_COOP_FEED";

    /// <summary>A manifest is under 1 KB; anything past this is not one.</summary>
    private const int MaxManifestBytes = 64 * 1024;

    public static string LatestReleaseApi => $"https://api.github.com/repos/{Repository}/releases/latest";

    public static string ReleasesPage => $"https://github.com/{Repository}/releases/latest";

    /// <summary>The manifest asset's download URL in a release object from the GitHub API. Null when it has none.</summary>
    public static (string Tag, string Url)? ManifestUrl(string releaseJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(releaseJson);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (Flag(r, "draft") || Flag(r, "prerelease")) return null;
            if (!r.TryGetProperty("tag_name", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() is not { Length: > 0 } tag) return null;
            if (!r.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
            foreach (var a in assets.EnumerateArray())
            {
                if (!a.TryGetProperty("name", out var n) || !string.Equals(n.GetString(), ManifestAssetName, StringComparison.OrdinalIgnoreCase)) continue;
                if (a.TryGetProperty("browser_download_url", out var u) && u.ValueKind == JsonValueKind.String && u.GetString() is { Length: > 0 } url)
                    return (tag, url);
            }
            return null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The whole check. Never throws, except for the caller's own cancellation.</summary>
    public static async Task<CoopFeedResult> LatestAsync(HttpClient http, CancellationToken ct = default)
    {
        try
        {
            if (Environment.GetEnvironmentVariable(FeedOverrideEnvVar) is { Length: > 0 } custom)
            {
                var text = File.Exists(custom) ? await File.ReadAllTextAsync(custom, ct) : await GetAsync(http, custom, ct);
                return text is null ? CoopFeedResult.Unreachable() : Result(CoopManifest.Parse(text, allowLocalFiles: true), null);
            }

            var release = await GetAsync(http, LatestReleaseApi, ct);
            if (release is null) return CoopFeedResult.Unreachable();
            if (ManifestUrl(release) is not { } found) return new CoopFeedResult(null, true, "the latest Coop release has no manifest.json");
            var json = await GetAsync(http, found.Url, ct);
            if (json is null) return CoopFeedResult.Unreachable();
            return Result(CoopManifest.Parse(json), found.Tag);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return CoopFeedResult.Unreachable(ex.Message); }
    }

    /// <summary>A manifest must name the release it came from: one copied from another release is not trusted.</summary>
    private static CoopFeedResult Result(CoopManifest? manifest, string? releaseTag)
    {
        if (manifest is null) return new CoopFeedResult(null, true, "the Coop release's manifest.json could not be read");
        if (releaseTag is not null && !string.Equals(manifest.Tag, releaseTag.Trim(), StringComparison.OrdinalIgnoreCase))
            return new CoopFeedResult(null, true, $"the Coop release {releaseTag} carries a manifest for {manifest.Tag}");
        return new CoopFeedResult(manifest, true);
    }

    private static async Task<string?> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ModderLords-coop-check");
        if (url.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        if (response.Content.Headers.ContentLength > MaxManifestBytes * 16) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return bytes.Length > MaxManifestBytes * 16 ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
