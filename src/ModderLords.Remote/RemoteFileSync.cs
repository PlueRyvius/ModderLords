using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ModderLords.Remote;

/// <summary>One local file and where it goes, relative to the remote folder, with '/' separators.</summary>
public sealed record SyncFile(string RelativePath, string LocalPath);

/// <summary>What one sync did.</summary>
public sealed record SyncResult(int Sent, int Removed, int Unchanged, long BytesSent);

/// <summary>
/// Keeps a remote folder identical to a set of local files, sending only what changed. The remote folder holds a
/// manifest of what was sent (path to SHA-256 and size); files whose hash matches are skipped, files no longer in the
/// set are deleted, and the rest go as one gzipped tar, unpacked on the box. One archive instead of thousands of SFTP
/// transfers: a Coop package is over 4000 files, and each transfer costs a round trip.
/// </summary>
public static class RemoteFileSync
{
    public const string ManifestName = ".ml-manifest.json";

    public static async Task<SyncResult> SyncAsync(RemoteShell shell, string remoteDir, IReadOnlyList<SyncFile> files,
        Action<string> progress, CancellationToken cancel = default)
    {
        foreach (var f in files) CheckRelative(f.RelativePath);
        var cache = HashCache.Load();
        var local = new Dictionary<string, string>(StringComparer.Ordinal);
        var byPath = new Dictionary<string, SyncFile>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            local[f.RelativePath] = cache.Entry(f.LocalPath);
            byPath[f.RelativePath] = f;
        }
        cache.Save();

        var remote = ParseManifest(shell.ReadText(remoteDir + "/" + ManifestName));
        var (changed, removed) = Diff(local, remote);

        long bytes = 0;
        if (changed.Count > 0)
        {
            var archive = Path.Combine(Path.GetTempPath(), $"modderlords-sync-{Guid.NewGuid():N}.tgz");
            try
            {
                bytes = changed.Sum(r => new FileInfo(byPath[r].LocalPath).Length);
                progress($"packing {changed.Count} file(s), {bytes / 1048576.0:F1} MB");
                await Task.Run(() => WriteArchive(archive, changed.Select(r => byPath[r])), cancel);
                var remoteArchive = $"/tmp/modderlords-sync-{Guid.NewGuid():N}.tgz";
                progress($"uploading {new FileInfo(archive).Length / 1048576.0:F1} MB");
                await using (var stream = File.OpenRead(archive)) await Task.Run(() => shell.Upload(stream, remoteArchive), cancel);
                var unpack = shell.Run($"mkdir -p {RemoteShell.Quote(remoteDir)} && tar -xzf {remoteArchive} -C {RemoteShell.Quote(remoteDir)}; rc=$?; rm -f {remoteArchive}; exit $rc",
                    TimeSpan.FromMinutes(30));
                if (!unpack.Ok) throw new InvalidOperationException("Could not unpack the upload on the server: " + unpack.Error.Trim());
            }
            finally { try { File.Delete(archive); } catch { } }
        }
        if (removed.Count > 0)
        {
            var list = $"/tmp/modderlords-remove-{Guid.NewGuid():N}";
            shell.WriteText(list, string.Join("\0", removed));
            var rm = shell.Run($"cd {RemoteShell.Quote(remoteDir)} && xargs -0 rm -f -- < {list}; rc=$?; rm -f {list}; exit $rc");
            if (!rm.Ok) throw new InvalidOperationException("Could not remove old files on the server: " + rm.Error.Trim());
        }
        shell.Run($"mkdir -p {RemoteShell.Quote(remoteDir)}");
        shell.WriteText(remoteDir + "/" + ManifestName, JsonSerializer.Serialize(local));
        return new SyncResult(changed.Count, removed.Count, local.Count - changed.Count, bytes);
    }

    /// <summary>Paths to send (new or different) and paths to delete (no longer wanted), each in ordinal order.</summary>
    public static (List<string> Changed, List<string> Removed) Diff(IReadOnlyDictionary<string, string> local, IReadOnlyDictionary<string, string> remote)
    {
        var changed = local.Where(kv => !remote.TryGetValue(kv.Key, out var r) || r != kv.Value).Select(kv => kv.Key)
            .OrderBy(k => k, StringComparer.Ordinal).ToList();
        var removed = remote.Keys.Where(k => !local.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        return (changed, removed);
    }

    public static Dictionary<string, string> ParseManifest(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(StringComparer.Ordinal);
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(StringComparer.Ordinal); }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    /// <summary>Refuses anything that could land outside the target folder.</summary>
    public static void CheckRelative(string path)
    {
        if (path.Length == 0 || path.StartsWith('/') || path.Contains('\\') || path.Split('/').Any(p => p is "" or "." or ".."))
            throw new ArgumentException("Not a safe relative path: " + path);
    }

    public static void WriteArchive(string archivePath, IEnumerable<SyncFile> files)
    {
        using var output = File.Create(archivePath);
        using var gzip = new GZipStream(output, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false);
        foreach (var f in files)
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, f.RelativePath)
            {
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                ModificationTime = File.GetLastWriteTimeUtc(f.LocalPath),
            };
            using var data = File.OpenRead(f.LocalPath);
            entry.DataStream = data;
            tar.WriteEntry(entry);
        }
    }

    /// <summary>File hashes, remembered by path, size and modification time so an unchanged 500 MB mod is not re-read.</summary>
    private sealed class HashCache
    {
        private static string FilePath => Path.Combine(RemoteHosts.Dir, "hash-cache.json");
        private readonly Dictionary<string, string> _entries;
        private bool _dirty;

        private HashCache(Dictionary<string, string> entries) => _entries = entries;

        public static HashCache Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return new HashCache(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new());
            }
            catch (Exception e) when (e is IOException or JsonException) { }
            return new HashCache(new());
        }

        /// <summary>"sha256hex:size" for a file.</summary>
        public string Entry(string path)
        {
            var info = new FileInfo(path);
            var key = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            if (_entries.TryGetValue(key, out var known)) return known;
            using var stream = info.OpenRead();
            var value = Convert.ToHexStringLower(SHA256.HashData(stream)) + ":" + info.Length;
            _entries[key] = value;
            _dirty = true;
            return value;
        }

        public void Save()
        {
            if (!_dirty) return;
            Directory.CreateDirectory(RemoteHosts.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_entries));
        }
    }
}
