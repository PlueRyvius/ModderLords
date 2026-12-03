using System.Net;
using System.Net.Http.Json;
using ModderLords.Core.Compat;

namespace ModderLords.Core.Reports;

/// <summary>How a report went: sent, or why not. Reports are best effort; a failure is said once and dropped.</summary>
public sealed record ServerReportResult(bool Sent, string Message);

/// <summary>Sends a <see cref="ServerReport"/> to the reports endpoint of ModderLords' worker (src/reports.js).</summary>
public static class ServerReportClient
{
    public const string DefaultEndpoint = "https://modderlords-compat-intake.andrewhemphill-ah.workers.dev/reports";

    /// <summary>Overrides <see cref="DefaultEndpoint"/>, for a worker run locally; "off" sends nothing whatever the checkbox says.</summary>
    public const string EndpointVariable = "MODDERLORDS_SERVER_REPORTS";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Where to send, or null for nowhere. Only https, except to this PC (a local worker).</summary>
    public static Uri? Endpoint => EndpointFor(Environment.GetEnvironmentVariable(EndpointVariable));

    public static Uri? EndpointFor(string? variable) => variable?.Trim().ToLowerInvariant() switch
    {
        null or "" => CompatIntakeClient.Parse(DefaultEndpoint),
        "off" or "0" or "false" or "no" => null,
        _ => CompatIntakeClient.Parse(variable),
    };

    public static async Task<ServerReportResult> SendAsync(HttpClient http, Uri endpoint, ServerReport report, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await http.PostAsJsonAsync(endpoint, report, timeout.Token);
            return response.StatusCode == HttpStatusCode.Created
                ? new ServerReportResult(true, "sent")
                : new ServerReportResult(false, $"the report server answered {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new ServerReportResult(false, "the report server did not answer in time"); }
        catch (HttpRequestException ex) { return new ServerReportResult(false, "could not reach the report server (" + ex.Message + ")"); }
    }
}
