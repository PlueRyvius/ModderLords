using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace ModderLords.Core.CoopDownload;

/// <summary>
/// Downloads one Coop package into a folder and proves it is the file the manifest names (size and SHA-256). Resumes
/// an interrupted download from its <c>.part</c> file, and keeps a finished, verified file so a failed install can be
/// retried without downloading 2.6 GB again. A file that fails the check is deleted and never used.
/// </summary>
public static class CoopPackageDownloader
{
    public const string PartSuffix = ".part";

    /// <summary>Hashes a file from the start; progress is bytes read.</summary>
    public static async Task<string> Sha256Async(string path, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        await AppendAsync(sha, file, long.MaxValue, progress, 0, ct);
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>
    /// The verified file at <c><paramref name="folder"/>\&lt;package name&gt;</c>. <paramref name="progress"/> is bytes
    /// of the package so far, including what an earlier attempt already had.
    /// </summary>
    public static async Task<string> DownloadAsync(CoopPackage package, string folder, HttpClient http, IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var final = Path.Combine(folder, package.Name);
        var part = final + PartSuffix;

        // Kept from an earlier attempt that got as far as verifying it.
        if (File.Exists(final))
        {
            if (new FileInfo(final).Length == package.Bytes && Matches(await Sha256Async(final, progress, ct), package)) return final;
            File.Delete(final);
        }

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long have = 0;
        if (File.Exists(part))
        {
            if (new FileInfo(part).Length > package.Bytes) File.Delete(part);
            else
            {
                // The hash runs over the whole file, so the part already on disk is read once before resuming.
                await using var existing = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
                have = await AppendAsync(sha, existing, long.MaxValue, progress, 0, ct);
            }
        }

        if (have < package.Bytes)
        {
            await using var source = await OpenAsync(package, have, http, ct);
            if (source.Offset != have)
            {
                // The server would not resume: start again from the first byte.
                sha.GetHashAndReset();
                have = 0;
            }
            await using var file = new FileStream(part, have == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            var buffer = new byte[1 << 20];
            int read;
            while ((read = await source.Stream.ReadAsync(buffer, ct)) > 0)
            {
                if (have + read > package.Bytes)
                {
                    file.Close();
                    File.Delete(part);
                    throw new InvalidDataException($"{package.Name} is larger than the release says ({package.Bytes} bytes), so it was not used.");
                }
                sha.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                have += read;
                progress?.Report(have);
            }
        }

        if (have != package.Bytes)
            throw new IOException($"The download of {package.Name} stopped at {have >> 20} of {package.Bytes >> 20} MB. Try again to resume it.");
        if (!Matches(Convert.ToHexString(sha.GetHashAndReset()), package))
        {
            File.Delete(part);
            throw new InvalidDataException($"{package.Name} is not the file the Coop release names (its SHA-256 differs), so it was deleted and not used.");
        }
        File.Move(part, final, overwrite: true);
        return final;
    }

    private static bool Matches(string hex, CoopPackage package) => hex.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase);

    private sealed record Source(Stream Stream, long Offset, IDisposable? Owner) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Stream.DisposeAsync();
            Owner?.Dispose();
        }
    }

    /// <summary>The package from byte <paramref name="from"/> when the server allows it, else from the start (Offset 0).</summary>
    private static async Task<Source> OpenAsync(CoopPackage package, long from, HttpClient http, CancellationToken ct)
    {
        var uri = new Uri(package.Url);
        if (uri.IsFile)
        {
            var local = new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
            local.Seek(from, SeekOrigin.Begin);
            return new Source(local, from, null);
        }

        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("ModderLords-coop-download");
        if (from > 0) request.Headers.Range = new RangeHeaderValue(from, null);
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        request.Dispose();
        if (from > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // The part file is no use to this server; ask for the whole file instead.
            response.Dispose();
            return await OpenAsync(package, 0, http, ct);
        }
        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"The download server answered {code} for {package.Name}.");
        }
        var offset = response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == from ? from : 0;
        return new Source(await response.Content.ReadAsStreamAsync(ct), offset, response);
    }

    private static async Task<long> AppendAsync(IncrementalHash sha, Stream from, long limit, IProgress<long>? progress, long start, CancellationToken ct)
    {
        var buffer = new byte[1 << 20];
        long done = start;
        int read;
        while (done - start < limit && (read = await from.ReadAsync(buffer, ct)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            done += read;
            progress?.Report(done);
        }
        return done - start;
    }
}
