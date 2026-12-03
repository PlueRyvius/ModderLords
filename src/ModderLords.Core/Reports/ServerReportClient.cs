using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModderLords.Core.Compat;

namespace ModderLords.Core.Reports;

/// <summary>
/// How a report went: sent, or why not. Reports are best effort; a failure is said once and dropped. <see cref="Id"/>
/// is what the worker answered for a crash or failed start, to attach the logs to if the host says Yes.
/// </summary>
public sealed record ServerReportResult(bool Sent, string Message, string? Id = null);

/// <summary>How an upload of logs went. <see cref="Id"/> is what the player quotes; null when nothing was stored.</summary>
public sealed record BundleUploadResult(bool Sent, string Message, string? Id = null);

/// <summary>Sends a <see cref="ServerReport"/> to the reports endpoint of ModderLords' worker (src/reports.js).</summary>
public static partial class ServerReportClient
{
    public const string DefaultEndpoint = "https://modderlords-compat-intake.modderlords.workers.dev/reports";

    /// <summary>Overrides <see cref="DefaultEndpoint"/>, for a worker run locally; "off" sends nothing whatever the checkbox says.</summary>
    public const string EndpointVariable = "MODDERLORDS_SERVER_REPORTS";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Uploads are up to <see cref="MaxBundleBytes"/>, so they get longer than a report.</summary>
    public static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(3);

    /// <summary>The largest ZIP the worker stores (its MAX.bundleBytes). The bundle is built to fit.</summary>
    public const long MaxBundleBytes = 10 * 1024 * 1024;

    /// <summary>Where to send, or null for nowhere. Only https, except to this PC (a local worker).</summary>
    public static Uri? Endpoint => EndpointFor(Environment.GetEnvironmentVariable(EndpointVariable));

    public static Uri? EndpointFor(string? variable) => variable?.Trim().ToLowerInvariant() switch
    {
        null or "" => CompatIntakeClient.Parse(DefaultEndpoint),
        "off" or "0" or "false" or "no" => null,
        _ => CompatIntakeClient.Parse(variable),
    };

    /// <summary>Where the logs for one report go (<paramref name="reportId"/>), or logs on their own (null).</summary>
    public static Uri BundleUri(Uri endpoint, string? reportId) =>
        new(endpoint.AbsoluteUri.TrimEnd('/') + (reportId is null ? "/bundles" : "/" + reportId + "/bundle"));

    /// <summary>An id as the worker makes them, e.g. 7k2m-q9xd-0hfa-3wvz. Anything else is never put in a URL.</summary>
    public static bool IsBundleId(string? id) => id is not null && BundleIdRx().IsMatch(id);

    public static async Task<ServerReportResult> SendAsync(HttpClient http, Uri endpoint, ServerReport report, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await http.PostAsJsonAsync(endpoint, report, timeout.Token);
            if (response.StatusCode != HttpStatusCode.Created)
                return new ServerReportResult(false, $"the report server answered {(int)response.StatusCode}");
            return new ServerReportResult(true, "sent", await IdFrom(response, timeout.Token));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new ServerReportResult(false, "the report server did not answer in time"); }
        catch (HttpRequestException ex) { return new ServerReportResult(false, "could not reach the report server (" + ex.Message + ")"); }
    }

    /// <summary>
    /// Uploads a support ZIP: the logs for the crash report <paramref name="reportId"/>, or on their own when it is
    /// null. Only ever called after the player said Yes to this one upload.
    /// </summary>
    public static async Task<BundleUploadResult> UploadBundleAsync(HttpClient http, Uri endpoint, string? reportId, string zipPath, CancellationToken ct = default)
    {
        if (reportId is not null && !IsBundleId(reportId)) return new BundleUploadResult(false, "the report id is not one the report server gave");
        var length = new FileInfo(zipPath).Length;
        if (length > MaxBundleBytes) return new BundleUploadResult(false, $"the logs are larger than {MaxBundleBytes / (1024 * 1024)} MB");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(UploadTimeout);
        try
        {
            await using var file = File.OpenRead(zipPath);
            using var content = new StreamContent(file);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            content.Headers.ContentLength = length;
            using var response = await http.PostAsync(BundleUri(endpoint, reportId), content, timeout.Token);
            if (response.StatusCode != HttpStatusCode.Created)
                return new BundleUploadResult(false, await ErrorFrom(response, timeout.Token));
            return await IdFrom(response, timeout.Token) is { } id
                ? new BundleUploadResult(true, "sent", id)
                : new BundleUploadResult(false, "the report server did not say where it stored the logs");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new BundleUploadResult(false, "the report server did not answer in time"); }
        catch (HttpRequestException ex) { return new BundleUploadResult(false, "could not reach the report server (" + ex.Message + ")"); }
    }

    private static async Task<string?> IdFrom(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id", out var id)
                   && id.ValueKind == JsonValueKind.String && IsBundleId(id.GetString())
                ? id.GetString()
                : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The worker's own reason ("The logs are larger than 10 MB."), or the status code.</summary>
    private static async Task<string> ErrorFrom(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                return $"the report server answered {(int)response.StatusCode}: {e.GetString()}";
        }
        catch (JsonException) { }
        return $"the report server answered {(int)response.StatusCode}";
    }

    [GeneratedRegex("^[0-9a-hjkmnp-tv-z]{4}(?:-[0-9a-hjkmnp-tv-z]{4}){3}$")]
    private static partial Regex BundleIdRx();
}
