using System.Net.Http;
using ModderLords.Core.Reports;
using ModderLords.Core.Support;

namespace ModderLords.App;

/// <summary>
/// Sends the Report a problem ZIP to ModderLords' worker (POST /reports/&lt;id&gt;/bundle or /reports/bundles), only
/// ever after the player said Yes to that one upload: the crash banner's "Send the logs", or Report a problem's Send.
/// The ZIP is built the same way as the one saved for GitHub, already redacted, but held to the worker's cap and never
/// with a save. It stays on this PC as well, in the same support folder.
/// </summary>
internal static class SupportUpload
{
    private static readonly HttpClient Http = new();

    /// <summary>False when uploads are switched off (<see cref="ServerReportClient.EndpointVariable"/> is "off").</summary>
    public static bool Available => ServerReportClient.Endpoint is not null;

    /// <summary>The request for an upload: the same bundle without a save, small enough for the worker.</summary>
    public static SupportBundleRequest RequestFor(SupportReportContext context) =>
        context.BuildRequest(null) with { IncludeSave = false, DiagnosticMaxBytes = ServerReportClient.MaxBundleBytes };

    /// <summary>Builds the bundle and uploads it, for the report <paramref name="reportId"/> or on its own (null).</summary>
    public static async Task<BundleUploadResult> SendAsync(SupportReportContext context, string? reportId)
    {
        var (result, _) = await BuildAndSendAsync(context, reportId);
        return result;
    }

    /// <summary>As <see cref="SendAsync"/>, with the local bundle too, so the player can see what was sent.</summary>
    public static async Task<(BundleUploadResult Upload, SupportBundleResult? Bundle)> BuildAndSendAsync(SupportReportContext context, string? reportId)
    {
        if (ServerReportClient.Endpoint is not { } endpoint)
            return (new BundleUploadResult(false, "uploads are switched off on this PC (" + ServerReportClient.EndpointVariable + ")"), null);
        var request = await Task.Run(() => RequestFor(context));
        var bundle = await SupportBundleBuilder.CreateAsync(request);
        return (await ServerReportClient.UploadBundleAsync(Http, endpoint, reportId, bundle.DiagnosticPath), bundle);
    }
}
