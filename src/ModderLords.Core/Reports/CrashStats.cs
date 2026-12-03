using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModderLords.Core.Profiles;

namespace ModderLords.Core.Reports;

/// <summary>
/// The worker's public crash counts (GET /reports/public in worker/compat-intake/src/reports.js): the last week of
/// servers' crashes and failed starts, per mod and version and per mod set. Counts only; nothing about who.
/// </summary>
public sealed record CrashStatsFile(
    [property: JsonPropertyName("since")] string? Since,
    [property: JsonPropertyName("days")] int Days,
    [property: JsonPropertyName("totals")] CrashStatsTotals? Totals,
    [property: JsonPropertyName("mods")] IReadOnlyList<CrashStatsMod>? Mods,
    [property: JsonPropertyName("modSets")] IReadOnlyList<CrashStatsModSet>? ModSets);

public sealed record CrashStatsTotals(
    [property: JsonPropertyName("crashes")] int Crashes,
    [property: JsonPropertyName("clean")] int Clean,
    [property: JsonPropertyName("rate")] double? Rate);

/// <summary>One mod version: in how many distinct mod sets it crashed, how often, and the error seen most.</summary>
public sealed record CrashStatsMod(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("modSets")] int ModSets,
    [property: JsonPropertyName("crashes")] int Crashes,
    [property: JsonPropertyName("clean")] int Clean,
    [property: JsonPropertyName("rate")] double? Rate,
    [property: JsonPropertyName("top")] CrashStatsTop? Top);

public sealed record CrashStatsTop(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("frame")] string? Frame);

/// <summary>One mod set, by the hash the worker gives it (<see cref="CrashStats.ModSetHash"/>).</summary>
public sealed record CrashStatsModSet(
    [property: JsonPropertyName("modSet")] string? ModSet,
    [property: JsonPropertyName("crashes")] int Crashes,
    [property: JsonPropertyName("clean")] int Clean,
    [property: JsonPropertyName("rate")] double? Rate);

/// <summary>What the Mods tab says about one mod: crashed in <see cref="ModSets"/> mod sets this week, mostly in <see cref="Where"/>.</summary>
public sealed record CrashModNote(int ModSets, int Crashes, string? Where);

/// <summary>What the Mods tab says about the mod set the next launch would run.</summary>
public sealed record CrashSetNote(int Crashes, int Clean);

/// <summary>
/// Turns the public counts into advisory notes. Advisory only: nothing here stops a launch. A note is only made when
/// the counts say more than chance: a mod that crashed in a few mod sets, or a mod set that crashed more than once,
/// and in either case not when its crash rate is no worse than everyone's (a mod every server runs, like Harmony,
/// is in every crashed mod set and would otherwise always be named).
/// </summary>
public sealed class CrashStats
{
    /// <summary>A mod is named when it crashed in at least this many distinct mod sets this week.</summary>
    public const int MinModSets = 3;

    /// <summary>A mod set is named when it crashed at least this many times this week.</summary>
    public const int MinSetCrashes = 2;

    /// <summary>Below this many clean sessions a rate says too little to clear anything.</summary>
    public const int MinCleanForRate = 10;

    /// <summary>A rate at most this many times everyone's is ordinary, and gets no note.</summary>
    public const double OrdinaryRateFactor = 1.5;

    private readonly Dictionary<(string Id, string Version), CrashStatsMod> _mods = new();
    private readonly Dictionary<string, CrashStatsModSet> _sets = new(StringComparer.OrdinalIgnoreCase);

    public CrashStats(CrashStatsFile file, DateTime fetchedAtUtc)
    {
        File = file;
        FetchedAtUtc = fetchedAtUtc;
        foreach (var m in file.Mods ?? [])
            if (m?.Id is { Length: > 0 } id) _mods.TryAdd((id.ToLowerInvariant(), m.Version ?? ""), m);
        foreach (var s in file.ModSets ?? [])
            if (s?.ModSet is { Length: > 0 } hash) _sets.TryAdd(hash, s);
    }

    public CrashStatsFile File { get; }
    public DateTime FetchedAtUtc { get; }

    /// <summary>The note for one mod at this version, or null when there is nothing worth saying.</summary>
    public CrashModNote? ForMod(string id, string? version)
    {
        var key = (ServerReportScrubber.ModId(id)?.ToLowerInvariant() ?? "", ServerReportScrubber.Version(version) ?? "");
        if (!_mods.TryGetValue(key, out var m) || m.ModSets < MinModSets) return null;
        if (Ordinary(m.Rate, m.Clean)) return null;
        return new CrashModNote(m.ModSets, m.Crashes, Where(m.Top));
    }

    /// <summary>The note for a whole mod set, by its hash, or null when there is nothing worth saying.</summary>
    public CrashSetNote? ForModSet(string? hash)
    {
        if (hash is null || !_sets.TryGetValue(hash, out var s) || s.Crashes < MinSetCrashes) return null;
        return Ordinary(s.Rate, s.Clean) ? null : new CrashSetNote(s.Crashes, s.Clean);
    }

    private bool Ordinary(double? rate, int clean) =>
        rate is { } r && clean >= MinCleanForRate && File.Totals?.Rate is { } all && r <= all * OrdinaryRateFactor;

    /// <summary>The method an error came from, without its parameter list, short enough for a grid cell.</summary>
    internal static string? Where(CrashStatsTop? top)
    {
        var frame = top?.Frame?.Trim();
        if (string.IsNullOrEmpty(frame)) return null;
        var paren = frame.IndexOf('(');
        if (paren > 0) frame = frame[..paren];
        return frame.Length > 120 ? "…" + frame[^119..] : frame;
    }

    /// <summary>
    /// The worker's hash of a mod set: the first 16 hex digits of SHA-256 over "id@version" lines in load order, of the
    /// list exactly as a server report sends it (<see cref="ServerReportScrubber.Mods"/>).
    /// </summary>
    public static string ModSetHash(IEnumerable<ReportedMod> mods)
    {
        var text = string.Join("\n", ServerReportScrubber.Mods(mods).Select(m => m.Id + "@" + (m.Version ?? "")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 8));
    }
}

/// <summary>
/// The public crash counts, kept in a file beside the compat database's cache and refreshed from the worker now and
/// then. Like the compat database's refresh it fails quietly: offline, a server error, a file too large or not what
/// it should be all leave the last good copy in place, and nothing here throws. The request sends nothing but itself.
/// </summary>
public sealed class CrashStatsCache
{
    public const string FileName = "crash-stats.json";

    /// <summary>Larger than any answer the worker gives (its PUBLIC_MAX), so only a broken one is refused.</summary>
    public const int MaxBytes = 512 * 1024;

    /// <summary>A copy younger than this is not fetched again; the worker itself caches for an hour.</summary>
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(6);

    /// <summary>A copy older than this is not used: it no longer says anything about "this week".</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = false };

    public CrashStatsCache(string directory, Uri? source)
    {
        CachePath = Path.Combine(directory, FileName);
        Source = source;
    }

    /// <summary>Next to the compat database's cache; from the reports endpoint, so MODDERLORDS_SERVER_REPORTS=off turns it off too.</summary>
    public static CrashStatsCache Default => new(ProfileStore.RootDir, PublicUri(ServerReportClient.Endpoint));

    public string CachePath { get; }
    public Uri? Source { get; }
    public bool Enabled => Source is not null;

    /// <summary>GET /reports/public beside the reports endpoint; null when reports are off.</summary>
    public static Uri? PublicUri(Uri? reportsEndpoint) =>
        reportsEndpoint is null ? null : new Uri(reportsEndpoint.AbsoluteUri.TrimEnd('/') + "/public");

    /// <summary>The cached counts, or null when there are none, they are damaged, or older than <see cref="MaxAge"/>.</summary>
    public CrashStats? Load(DateTime nowUtc)
    {
        try
        {
            if (!System.IO.File.Exists(CachePath) || new FileInfo(CachePath).Length > MaxBytes * 2) return null;
            var stored = JsonSerializer.Deserialize<Stored>(System.IO.File.ReadAllBytes(CachePath), Json);
            if (stored?.Stats is null || !Valid(stored.Stats)) return null;
            var age = nowUtc - stored.FetchedAtUtc;
            if (age > MaxAge || age < -TimeSpan.FromDays(1)) return null;
            return new CrashStats(stored.Stats, stored.FetchedAtUtc);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Whether a fetch is due: no usable copy, or one older than <see cref="RefreshAfter"/>.</summary>
    public bool NeedsRefresh(DateTime nowUtc) => Enabled && (Load(nowUtc) is not { } s || nowUtc - s.FetchedAtUtc > RefreshAfter);

    /// <summary>
    /// Fetches the counts when <see cref="NeedsRefresh"/> says so. True when a new copy was stored. Never throws, except
    /// that the caller's own cancellation is passed on.
    /// </summary>
    public async Task<bool> RefreshAsync(HttpClient http, DateTime nowUtc, CancellationToken ct = default)
    {
        if (!NeedsRefresh(nowUtc)) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(FetchTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, Source);
            request.Headers.UserAgent.ParseAdd("ModderLords-crash-stats");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.OK) return false;
            if (response.Content.Headers.ContentLength > MaxBytes) return false;
            var bytes = await ReadCappedAsync(response.Content, timeout.Token);
            if (bytes is null) return false;
            var stats = JsonSerializer.Deserialize<CrashStatsFile>(bytes, Json);
            if (stats is null || !Valid(stats)) return false;
            Write(JsonSerializer.SerializeToUtf8Bytes(new Stored(nowUtc, stats), Json));
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return false; }
    }

    /// <summary>The shape the worker sends: a window of days and lists, with no negative counts.</summary>
    internal static bool Valid(CrashStatsFile f) =>
        f.Days is > 0 and <= 366 && f.Mods is not null && f.ModSets is not null
        && f.Mods.All(m => m is { Id.Length: > 0, ModSets: >= 0, Crashes: >= 0, Clean: >= 0 })
        && f.ModSets.All(s => s is { ModSet.Length: > 0, Crashes: >= 0, Clean: >= 0 });

    private static async Task<byte[]?> ReadCappedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private void Write(byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
        var tmp = CachePath + ".tmp";
        try
        {
            System.IO.File.WriteAllBytes(tmp, bytes);
            System.IO.File.Move(tmp, CachePath, overwrite: true);
        }
        finally
        {
            try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); }
            catch (Exception) { }
        }
    }

    private sealed record Stored(
        [property: JsonPropertyName("fetchedAtUtc")] DateTime FetchedAtUtc,
        [property: JsonPropertyName("stats")] CrashStatsFile? Stats);
}
