using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace ModderLords.Core.Drops;

/// <summary>One file in an archive or folder, by its path inside it (backslashes, no leading separator).</summary>
public sealed record ArchiveEntryInfo(string Path, long Size);

/// <summary>
/// Reads a .zip, .7z or .rar (through SharpCompress) or a plain folder the same way: list what is inside, read a small
/// file, and extract some or all of it. Extraction never writes outside the target folder, checks free space first,
/// and refuses anything that unpacks to more than <see cref="MaxUnpackedBytes"/>.
/// </summary>
public sealed class ArchiveReader : IDisposable
{
    /// <summary>The most a dropped archive may unpack to. The Coop server is about 1.5 GB; Modular Smithing 2 is 450 MB.</summary>
    public const long MaxUnpackedBytes = 8L * 1024 * 1024 * 1024;

    /// <summary>The archive types this reads, by extension.</summary>
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar" };

    private readonly IArchive? _archive;
    private readonly string? _folder;

    public string SourcePath { get; }
    public bool IsFolder => _folder is not null;

    /// <summary>Every file inside, folders left out.</summary>
    public IReadOnlyList<ArchiveEntryInfo> Entries { get; }

    public long UnpackedSize => Entries.Sum(e => e.Size);

    private ArchiveReader(string path, IArchive? archive, string? folder, IReadOnlyList<ArchiveEntryInfo> entries)
    {
        SourcePath = path;
        _archive = archive;
        _folder = folder;
        Entries = entries;
    }

    /// <summary>Opens a folder or an archive. Throws <see cref="InvalidDataException"/> for anything else.</summary>
    public static ArchiveReader Open(string path)
    {
        if (Directory.Exists(path))
        {
            var root = Path.GetFullPath(path);
            var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Select(f => new ArchiveEntryInfo(Path.GetRelativePath(root, f), new FileInfo(f).Length)).ToList();
            return new ArchiveReader(path, null, root, files);
        }
        if (!File.Exists(path)) throw new FileNotFoundException($"{Path.GetFileName(path)} is not there any more.", path);
        IArchive archive;
        try { archive = ArchiveFactory.OpenArchive(path, new ReaderOptions()); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not an archive ModderLords can open ({ex.Message}).", ex);
        }
        try
        {
            var entries = new List<ArchiveEntryInfo>();
            foreach (var e in archive.Entries)
            {
                if (e.IsDirectory || e.Key is not { Length: > 0 } key) continue;
                if (e.IsEncrypted) throw new InvalidDataException($"{Path.GetFileName(path)} is password-protected.");
                entries.Add(new ArchiveEntryInfo(Normalize(key), e.Size));
            }
            return new ArchiveReader(path, archive, null, entries);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <summary>The key as a relative Windows path: forward slashes turned round, leading separators dropped.</summary>
    internal static string Normalize(string key) => key.Replace('/', '\\').TrimStart('\\');

    /// <summary>A small file's bytes (a SubModule.xml, a log), or null when it is missing or larger than <paramref name="maxBytes"/>.</summary>
    public byte[]? Read(string entryPath, int maxBytes = 1 << 20)
    {
        var info = Entries.FirstOrDefault(e => e.Path.Equals(entryPath, StringComparison.OrdinalIgnoreCase));
        if (info is null || info.Size > maxBytes) return null;
        if (_folder is not null)
        {
            var full = Inside(_folder, info.Path);
            return File.ReadAllBytes(full);
        }
        var entry = _archive!.Entries.First(e => !e.IsDirectory && e.Key is { } k && Normalize(k).Equals(info.Path, StringComparison.OrdinalIgnoreCase));
        using var stream = entry.OpenEntryStream();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.Length > maxBytes ? null : buffer.ToArray();
    }

    /// <summary>
    /// Writes the files <paramref name="include"/> accepts (all of them when null) into <paramref name="into"/>, keeping
    /// their paths. <paramref name="rename"/> may map an entry path to the path to write it at (to drop a wrapper
    /// folder); it gets the entry's path and returns a relative path. <paramref name="progress"/> is bytes written.
    /// </summary>
    public void Extract(string into, Func<string, bool>? include = null, Func<string, string>? rename = null,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var top = Path.GetFullPath(into).TrimEnd('\\') + "\\";
        var wanted = Entries.Where(e => include?.Invoke(e.Path) ?? true).ToList();
        var size = wanted.Sum(e => e.Size);
        if (size > MaxUnpackedBytes)
            throw new InvalidDataException($"{Path.GetFileName(SourcePath)} unpacks to {size >> 20} MB, more than the {MaxUnpackedBytes >> 30} GB ModderLords accepts.");
        var free = new DriveInfo(Path.GetPathRoot(top)!).AvailableFreeSpace;
        if (size > free)
            throw new IOException($"{Path.GetFileName(SourcePath)} needs {size >> 20} MB on {Path.GetPathRoot(top)} and {free >> 20} MB is free.");

        // Every target is checked before anything is written, so a bad entry leaves nothing behind.
        var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in wanted) targets[e.Path] = Inside(top, rename?.Invoke(e.Path) ?? e.Path);
        Directory.CreateDirectory(top);

        long done = 0;
        var chunk = new byte[1 << 20];
        void Copy(Stream source, string dest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var file = File.Create(dest);
            int read;
            while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                file.Write(chunk, 0, read);
                done += read;
                progress?.Report(done);
            }
        }

        if (_folder is not null)
        {
            foreach (var (path, dest) in targets)
            {
                ct.ThrowIfCancellationRequested();
                using var source = File.OpenRead(Inside(_folder, path));
                Copy(source, dest);
            }
            return;
        }

        // Solid archives (and every 7z) are read front to back in one pass: opening their entries one by one would
        // unpack everything before each of them again. Zip and non-solid rar entries open on their own.
        if (_archive!.IsSolid || _archive.Type == ArchiveType.SevenZip)
        {
            using var reader = _archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                var entry = reader.Entry;
                if (entry.IsDirectory || entry.Key is not { Length: > 0 } key) continue;
                if (!targets.TryGetValue(Normalize(key), out var dest)) continue;
                using var source = reader.OpenEntryStream();
                Copy(source, dest);
            }
            return;
        }
        foreach (var entry in _archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory || entry.Key is not { Length: > 0 } key) continue;
            if (!targets.TryGetValue(Normalize(key), out var dest)) continue;
            using var source = entry.OpenEntryStream();
            Copy(source, dest);
        }
    }

    /// <summary>The full path of <paramref name="relative"/> under <paramref name="root"/>; throws when it would leave it.</summary>
    internal static string Inside(string root, string relative)
    {
        var top = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        string full;
        try { full = Path.GetFullPath(Path.Combine(top, relative)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"An archive names a file ModderLords cannot write ({relative}), so it was not used.", ex);
        }
        if (Path.IsPathRooted(relative) && !Path.GetPathRoot(relative)!.Equals("\\", StringComparison.Ordinal) || !full.StartsWith(top, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"An archive names a file outside its folder ({relative}), so it was not used.");
        return full;
    }

    public void Dispose() => _archive?.Dispose();
}
