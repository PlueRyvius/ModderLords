using System.Globalization;
using System.Text.Json;

namespace ModderLords.Core.CoopDownload;

/// <summary>One download a Coop release offers: the file's name, its exact size, its SHA-256 and where to get it.</summary>
public sealed record CoopPackage(string Name, long Bytes, string Sha256, string Url);

/// <summary>
/// The <c>manifest.json</c> asset every Bannerlord Coop GitHub release carries (Bannerlord-Coop-Team/BannerlordCoop):
/// the release tag, the client module zip (<c>client</c>) and the Windows dedicated server archive (<c>windows</c>),
/// each with its size and SHA-256. Every download ModderLords makes is checked against these before it is used.
/// </summary>
public sealed record CoopManifest(string Tag, Version Version, CoopPackage Client, CoopPackage Server)
{
    /// <summary>The largest file accepted, whatever a manifest says: the v0.1.8 server is 2.6 GB.</summary>
    public const long MaxPackageBytes = 16L * 1024 * 1024 * 1024;

    /// <summary>
    /// Reads a manifest. Null when anything the install relies on is missing or malformed: a tag that is not a plain
    /// release version, a package without an https URL, a size that is not positive, or a SHA-256 that is not 64 hex
    /// characters. A file name with a path in it is refused too, since it names a file on this PC.
    /// <paramref name="allowLocalFiles"/> also accepts file:// URLs: only for a test feed (<see cref="CoopReleaseFeed.FeedOverrideEnvVar"/>).
    /// </summary>
    public static CoopManifest? Parse(string json, bool allowLocalFiles = false)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (Text(r, "tag") is not { } tag || ParseVersion(tag) is not { } version) return null;
            if (Package(r, "client", allowLocalFiles) is not { } client || Package(r, "windows", allowLocalFiles) is not { } server) return null;
            return new CoopManifest(tag.Trim(), version, client, server);
        }
        catch (JsonException) { return null; }
    }

    private static CoopPackage? Package(JsonElement root, string name, bool allowLocalFiles)
    {
        if (!root.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.Object) return null;
        var file = Text(p, "name");
        var url = Text(p, "url");
        var sha = Text(p, "sha256");
        var bytes = p.TryGetProperty("bytes", out var b) && b.ValueKind == JsonValueKind.Number && b.TryGetInt64(out var n) ? n : 0;
        if (string.IsNullOrWhiteSpace(file) || file != Path.GetFileName(file) || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !(uri.Scheme == Uri.UriSchemeHttps || (allowLocalFiles && uri.IsFile))) return null;
        if (bytes <= 0 || bytes > MaxPackageBytes) return null;
        if (sha is null || sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return null;
        return new CoopPackage(file, bytes, sha.ToLowerInvariant(), url!);
    }

    /// <summary>
    /// "v0.1.8", "0.1.8" or "v0.1.8.0" to a version with at least three parts; null for anything else. A suffix
    /// (-rc1, -nightly) is refused: only plain releases are offered.
    /// </summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        var parts = t.Split('.');
        if (parts.Length is < 3 or > 4 || !parts.All(p => p.Length is > 0 and < 10 && p.All(char.IsAsciiDigit))) return null;
        var n = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        return n.Length == 3 ? new Version(n[0], n[1], n[2]) : new Version(n[0], n[1], n[2], n[3]);
    }

    /// <summary>Compares two versions with a missing fourth part read as 0, so v0.1.8 equals v0.1.8.0.</summary>
    public static int Compare(Version a, Version b) => Pad(a).CompareTo(Pad(b));

    private static Version Pad(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
