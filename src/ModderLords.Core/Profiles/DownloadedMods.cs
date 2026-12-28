using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using ModderLords.Core.Modules;
using ModderLords.Core.Saves;

namespace ModderLords.Core.Profiles;

/// <summary>
/// ModderLords' own store of mods: the maintainer's GitHub releases that a verified profile names when the Workshop
/// does not serve that version yet (docs/PROFILE-MANAGER.md, decision 12), and mods the user dropped on the window.
///
/// Each version gets its own folder, <c>&lt;root&gt;\&lt;Id&gt;\&lt;version&gt;\&lt;Id&gt;</c> (a package that
/// ships separate client and server copies keeps them as <c>&lt;version&gt;\Client\&lt;Id&gt;</c> and
/// <c>&lt;version&gt;\Server\&lt;Id&gt;</c>), and a profile pins it (<see cref="ProfileMod.SourcePath"/>). Nothing is
/// written to the Workshop's folders; the game's Modules folder only when the user asks for a copy there.
///
/// The root is a <c>Mods</c> folder beside ModderLords.exe, so deleting the app's folder takes its mods with it and
/// they are easy to find. When that folder cannot be written (Program Files) or is synced by OneDrive (placeholders
/// and sync locks break DLL loading), it is <c>%LOCALAPPDATA%\ModderLords\mods</c>, where every copy lived before
/// 1.15; copies there stay readable either way.
/// </summary>
public static class DownloadedMods
{
    /// <summary>The largest release accepted. Modular Smithing 2 is about 450 MB.</summary>
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Where new copies go: see the class summary.</summary>
    public static string Root => RootOverride ?? (_root ??= ChooseRoot(AppContext.BaseDirectory, LegacyRoot, OneDriveFolders()));

    private static string? _root;

    /// <summary>Where every copy lived before 1.15, and the fallback when the app's folder will not do.</summary>
    public static string LegacyRoot => Path.Combine(ProfileStore.RootDir, "mods");

    /// <summary>Every folder copies are read from, the one new copies go to first.</summary>
    public static IReadOnlyList<string> Roots => RootOverride is { } only ? [only]
        : new[] { Root, LegacyRoot }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Test seam: one root, used for both writing and reading.</summary>
    internal static string? RootOverride { get; set; }

    /// <summary>
    /// <c>&lt;appDir&gt;\Mods</c> when the app's folder can be written and is not inside a OneDrive folder;
    /// <paramref name="fallback"/> otherwise.
    /// </summary>
    internal static string ChooseRoot(string appDir, string fallback, IEnumerable<string?> oneDrive)
    {
        try
        {
            var app = Path.GetFullPath(appDir).TrimEnd('\\');
            foreach (var synced in oneDrive)
            {
                if (string.IsNullOrWhiteSpace(synced)) continue;
                var top = Path.GetFullPath(synced).TrimEnd('\\');
                if (app.Equals(top, StringComparison.OrdinalIgnoreCase) || app.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase)) return fallback;
            }
            var probe = Path.Combine(app, $".modderlords-write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return Path.Combine(app, "Mods");
        }
        catch (Exception) { return fallback; }
    }

    private static IEnumerable<string?> OneDriveFolders() =>
        new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable);

    /// <summary>The folder for one version. <paramref name="side"/> is "Client" or "Server" for a package that ships both.</summary>
    public static string FolderFor(string id, string version, string? side = null) => FolderFor(Root, id, version, side);

    private static string FolderFor(string root, string id, string version, string? side) =>
        side is null ? Path.Combine(root, Safe(id), Safe(version), Safe(id)) : Path.Combine(root, Safe(id), Safe(version), Safe(side), Safe(id));

    internal static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    /// <summary>The side folders a package may keep its copies in.</summary>
    public static readonly IReadOnlyList<string> Sides = ["Client", "Server"];

    /// <summary>Every copy of a mod in the store, in every root and on every side.</summary>
    public static IEnumerable<DiscoveredModule> Copies(string id)
    {
        foreach (var root in Roots)
        {
            var dir = Path.Combine(root, Safe(id));
            if (!Directory.Exists(dir)) continue;
            foreach (var version in Directory.EnumerateDirectories(dir))
            {
                if (Path.GetFileName(version).StartsWith('.')) continue;
                foreach (var folder in Sides.Select(side => Path.Combine(version, side, Safe(id))).Prepend(Path.Combine(version, Safe(id))))
                {
                    if (Directory.Exists(folder) && ModuleCatalog.TryParse(folder, ModuleSourceKind.Custom, out _) is { } m
                        && m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) yield return m;
                }
            }
        }
    }

    /// <summary>The copy that was downloaded from exactly the release <paramref name="mod"/> names, or null.</summary>
    public static DiscoveredModule? FromRelease(VerifiedMod mod) => Roots.Select(root => FolderFor(root, mod.Id, mod.Label, null))
        .Where(Directory.Exists).Select(folder => ModuleCatalog.TryParse(folder, ModuleSourceKind.Custom, out _))
        .FirstOrDefault(m => m is not null && m.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase) && SaveHeaderReader.VersionsEqual(m.Version, mod.Version));

    /// <summary>
    /// The release a copy in the store came from, when its folder is named after a tag that says which build it is
    /// (<see cref="VerifiedMod.NamesABuild"/>). Null for every other copy, in the store or not.
    /// </summary>
    public static string? BuildOf(DiscoveredModule module)
    {
        if (!IsDownloaded(module.FolderPath)) return null;
        var folder = Path.GetDirectoryName(Path.GetFullPath(module.FolderPath).TrimEnd('\\'));
        if (Sides.Contains(Path.GetFileName(folder), StringComparer.OrdinalIgnoreCase)) folder = Path.GetDirectoryName(folder);
        return Path.GetFileName(folder) is { Length: > 0 } label && VerifiedMod.SaysWhichBuild(label, module.Version) ? label : null;
    }

    /// <summary>Whether a folder is one of ours, so a profile pins it rather than leaving the choice to the scan.</summary>
    public static bool IsDownloaded(string folder) => folder.Length > 0 && Roots.Any(root =>
        Path.GetFullPath(folder).StartsWith(Path.GetFullPath(root).TrimEnd('\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Downloads the release, refuses it unless its SHA-256 is the one the verified profile pins, and unpacks it into
    /// its version's folder. The zip must hold the mod's folder (<c>&lt;Id&gt;/SubModule.xml</c>) at the version the
    /// profile names. Returns that folder; one already there at that version is kept and returned without a download.
    /// </summary>
    /// <param name="progress">Bytes so far, and the total when the server says.</param>
    /// <param name="root">Another store with the same layout (compat releases); null for this one.</param>
    /// <param name="localZip">The zip, already on this PC, checked like a download.</param>
    public static async Task<string> InstallAsync(VerifiedMod mod, HttpClient http, IProgress<(long Done, long? Total)>? progress = null,
        CancellationToken ct = default, string? root = null, string? localZip = null)
    {
        // Another store goes by version alone. In this one, a build that shares its version with others has a folder of
        // its own, so neither replaces the other.
        var folder = root is null ? mod.Label : mod.Version;
        root ??= Root;
        var release = mod.GitHub ?? throw new InvalidOperationException($"{mod.Id} has no GitHub release");
        var target = FolderFor(root, mod.Id, folder, null);
        if (Directory.Exists(target) && ModuleCatalog.TryParse(target, ModuleSourceKind.Custom, out _) is { } have
            && SaveHeaderReader.VersionsEqual(have.Version, mod.Version)) return target;

        Directory.CreateDirectory(root);
        var zip = Path.Combine(root, $".download-{Guid.NewGuid():N}.zip");
        var staging = Path.Combine(root, $".staging-{Guid.NewGuid():N}");
        try
        {
            if (localZip is null) await DownloadAsync(release, zip, http, progress, ct);
            else
            {
                // Copied first, so the file that is checked is the file that is unpacked.
                File.Copy(localZip, zip);
                await using var copied = File.OpenRead(zip);
                CheckHash(release, await SHA256.HashDataAsync(copied, ct));
            }
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, staging), ct);   // refuses entries that would land outside staging
            var unpacked = Path.Combine(staging, mod.Id);
            if (ModuleCatalog.TryParse(unpacked, ModuleSourceKind.Custom, out _) is not { } found || !found.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{release.Asset} does not hold a {mod.Id} folder");
            if (!SaveHeaderReader.VersionsEqual(found.Version, mod.Version))
                throw new InvalidDataException($"{release.Asset} holds {mod.Id} {found.Version}, not {mod.Version}");

            // A half-written folder from an earlier attempt is replaced as a whole, never merged into: a mod's
            // ModuleData and its DLLs must come from the same release.
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(unpacked, target);
            return target;
        }
        finally
        {
            try { if (File.Exists(zip)) File.Delete(zip); } catch (Exception) { }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception) { }
        }
    }

    private static async Task DownloadAsync(GitHubRelease release, string path, HttpClient http, IProgress<(long, long?)>? progress, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, release.DownloadUrl);
        request.Headers.UserAgent.ParseAdd("ModderLords-mod-download");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"GitHub answered {(int)response.StatusCode} for {release.Asset}");
        var total = response.Content.Headers.ContentLength;
        if (total > MaxBytes) throw new InvalidDataException($"{release.Asset} is larger than {MaxBytes >> 20} MB");

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = File.Create(path))
        {
            var chunk = new byte[1 << 16];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(chunk, ct)) > 0)
            {
                done += read;
                if (done > MaxBytes) throw new InvalidDataException($"{release.Asset} is larger than {MaxBytes >> 20} MB");
                sha.AppendData(chunk, 0, read);
                await file.WriteAsync(chunk.AsMemory(0, read), ct);
                progress?.Report((done, total));
            }
        }
        CheckHash(release, sha.GetHashAndReset());
    }

    private static void CheckHash(GitHubRelease release, byte[] hash)
    {
        if (!Convert.ToHexString(hash).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{release.Asset} is not the file ModderLords lists (its SHA-256 differs), so it was not used");
    }
}
