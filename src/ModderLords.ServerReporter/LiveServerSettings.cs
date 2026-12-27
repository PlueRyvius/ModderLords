using System.Text.Json;
using ModderLords.Core.Compat;
using ModderLords.Core.Reports;

namespace ModderLords.ServerReporter;

/// <summary>Where this Live Server reports, with which key, and what it is called there.</summary>
public sealed record LiveServerSettings(Uri Endpoint, string Key, LiveServerMark Mark)
{
    public const string KeyHeader = "X-Live-Server-Key";

    /// <summary>
    /// The key file (root's: "key", and "endpoint" when it is not ModderLords' own) and the server's name and revision
    /// beside its data. Null when either is missing or damaged.
    /// </summary>
    public static LiveServerSettings? Read(string keyFile, string markFile)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(keyFile));
            var key = doc.RootElement.GetProperty("key").GetString();
            var endpoint = doc.RootElement.TryGetProperty("endpoint", out var e) ? e.GetString() : null;
            var uri = CompatIntakeClient.Parse(endpoint ?? ServerReportClient.DefaultEndpoint);
            return key is { Length: > 0 } && uri is not null && ReadMark(markFile) is { } mark ? new LiveServerSettings(uri, key, mark) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    public static LiveServerMark? ReadMark(string file)
    {
        try { return JsonSerializer.Deserialize<LiveServerMark>(File.ReadAllText(file)) is { Server.Length: > 0 } mark ? mark : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
