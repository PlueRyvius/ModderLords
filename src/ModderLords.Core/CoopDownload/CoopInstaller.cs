using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using ModderLords.Core.Drops;
using ModderLords.Core.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;

namespace ModderLords.Core.CoopDownload;

/// <summary>
/// A client unpacked next to the game's Modules\Coop, checked, and not yet moved into place. <see cref="Id"/> is Coop
/// for a release, or CoopNightly for a nightly package the user dropped, which goes to Modules\CoopNightly.
/// </summary>
public sealed record StagedCoopClient(string StagingDir, string ModuleDir, string Version, string? BuiltForGame,
    string Id = CoopInstallPlanner.ClientModuleId)
{
    public bool IsNightly => Id.Equals(CoopInstallPlanner.NightlyModuleId, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Installs what <see cref="CoopPackageDownloader"/> fetched. The client replaces the game's Modules\Coop as a whole
/// (never merged: Coop's server checks its DLLs by hash), and only when that folder holds the release client or
/// nothing. The server always goes to a new folder, so an existing server is never overwritten. Workshop folders are
/// never written: Steam owns them.
/// </summary>
public static class CoopInstaller
{
    private const string StagingPrefix = ".modderlords-coop-";
    private const string PartialSuffix = ".modderlords-partial";

    /// <summary>Where downloads wait until they are installed: %LOCALAPPDATA%\ModderLords\downloads\coop\&lt;tag&gt;.</summary>
    public static string DownloadDir(string tag) => Path.Combine(ProfileStore.RootDir, "downloads", "coop", Safe(tag));

    private static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    // ---- what is installed ------------------------------------------------------------------------------------------

    /// <summary>
    /// Every Coop client module on this PC: any folder in the game's Modules whose manifest id is Coop or CoopNightly,
    /// and the Workshop item's copy in each <paramref name="workshopFolders"/>.
    /// </summary>
    public static IReadOnlyList<InstalledCoopClient> FindClients(string? gameRoot, IEnumerable<string> workshopFolders)
    {
        var found = new List<InstalledCoopClient>();
        if (gameRoot is not null && Directory.Exists(Path.Combine(gameRoot, "Modules")))
        {
            foreach (var dir in SafeDirs(Path.Combine(gameRoot, "Modules")))
                if (Read(dir, ModuleSourceKind.GameModules) is { } m) found.Add(new InstalledCoopClient(m.Id, m.Version, dir, false));
        }
        foreach (var dir in workshopFolders)
            if (Directory.Exists(dir) && Read(dir, ModuleSourceKind.Workshop) is { } m) found.Add(new InstalledCoopClient(m.Id, m.Version, dir, true));
        return found;

        static DiscoveredModule? Read(string dir, ModuleSourceKind kind) =>
            File.Exists(Path.Combine(dir, "SubModule.xml")) && ModuleCatalog.TryParse(dir, kind, out _) is { } m && CoopGameSupport.IsCoop(m.Id) ? m : null;
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Why the game's Modules\Coop cannot take the release client (see <see cref="CoopInstallPlanner.ClientFolderProblem"/>).</summary>
    public static string? ClientFolderProblem(string gameRoot)
    {
        var folder = CoopInstallPlanner.ClientFolder(gameRoot);
        if (!Directory.Exists(folder)) return null;
        var isLink = new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint);
        var id = File.Exists(Path.Combine(folder, "SubModule.xml")) ? ModuleCatalog.TryParse(folder, ModuleSourceKind.GameModules, out _)?.Id : null;
        if (id is null && !isLink && Directory.EnumerateFileSystemEntries(folder).Any())
            return "Modules\\Coop holds files that are not a module, so it is left alone";
        return CoopInstallPlanner.ClientFolderProblem(id, isLink);
    }

    /// <summary>The Coop version a server package carries: its engine's Modules\Coop manifest. Null when unreadable.</summary>
    public static string? ServerCoopVersion(string serverRoot)
    {
        try
        {
            var doc = new XmlDocument();
            doc.Load(Path.Combine(serverRoot, "engine", "Modules", "Coop", "SubModule.xml"));
            return (doc.SelectSingleNode("/Module/Version") as XmlElement)?.GetAttribute("value") is { Length: > 0 } v ? v : null;
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException) { return null; }
    }

    // ---- the client -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Unpacks the client zip into a staging folder inside the game's Modules (same drive, so the swap is a rename) and
    /// checks it holds the Coop module at the release's version. One level deeper than a module, so the game never
    /// sees the staging folder as a module.
    /// </summary>
    public static StagedCoopClient StageClient(string zipPath, CoopManifest manifest, string gameRoot)
    {
        var modules = Path.Combine(gameRoot, "Modules");
        CleanStaleStaging(modules);
        var staging = Path.Combine(modules, StagingPrefix + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            ZipFile.ExtractToDirectory(zipPath, Path.Combine(staging, "new"));   // refuses entries that would land outside it
            var module = Path.Combine(staging, "new", CoopInstallPlanner.ClientModuleId);
            if (ModuleCatalog.TryParse(module, ModuleSourceKind.GameModules, out _) is not { } m
                || !m.Id.Equals(CoopInstallPlanner.ClientModuleId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{manifest.Client.Name} does not hold the Coop module folder.");
            if (CoopManifest.ParseVersion(m.Version) is not { } v || CoopManifest.Compare(v, manifest.Version) != 0)
                throw new InvalidDataException($"{manifest.Client.Name} holds Coop {m.Version}, not {manifest.Tag}.");
            return new StagedCoopClient(staging, module, m.Version, CoopGameSupport.BuiltFor(m));
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    /// <summary>
    /// Unpacks a Coop client package the user dropped (zip, 7z or rar; no manifest) the same way, and reads its version
    /// from the package's own SubModule.xml. The module may sit up to three folders down. A Coop release goes to
    /// Modules\Coop as a download does; a CoopNightly package goes to Modules\CoopNightly.
    /// </summary>
    public static StagedCoopClient StageLocalClient(string archivePath, string gameRoot)
    {
        var modules = Path.Combine(gameRoot, "Modules");
        CleanStaleStaging(modules);
        var staging = Path.Combine(modules, StagingPrefix + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using (var archive = ArchiveReader.Open(archivePath)) archive.Extract(Path.Combine(staging, "new"));
            var found = FindCoopModule(Path.Combine(staging, "new"), 3)
                ?? throw new InvalidDataException($"{Path.GetFileName(archivePath)} does not hold a Coop or CoopNightly module.");
            return new StagedCoopClient(staging, found.FolderPath, found.Version, CoopGameSupport.BuiltFor(found), found.Id);
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    private static DiscoveredModule? FindCoopModule(string dir, int depth)
    {
        if (File.Exists(Path.Combine(dir, "SubModule.xml")))
            return ModuleCatalog.TryParse(dir, ModuleSourceKind.GameModules, out _) is { } m && CoopGameSupport.IsCoop(m.Id) ? m : null;
        if (depth == 0) return null;
        foreach (var sub in SafeDirs(dir))
            if (FindCoopModule(sub, depth - 1) is { } m) return m;
        return null;
    }

    /// <summary>Why the game's Modules\CoopNightly cannot take a nightly, or null when it can.</summary>
    public static string? NightlyFolderProblem(string gameRoot)
    {
        var folder = Path.Combine(gameRoot, "Modules", CoopInstallPlanner.NightlyModuleId);
        if (!Directory.Exists(folder)) return null;
        if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            return "Modules\\CoopNightly is a link to another folder, so it is left alone";
        var id = File.Exists(Path.Combine(folder, "SubModule.xml")) ? ModuleCatalog.TryParse(folder, ModuleSourceKind.GameModules, out _)?.Id : null;
        if (id is null ? Directory.EnumerateFileSystemEntries(folder).Any() : !id.Equals(CoopInstallPlanner.NightlyModuleId, StringComparison.OrdinalIgnoreCase))
            return "Modules\\CoopNightly holds something other than the Coop nightly, so it is left alone";
        return null;
    }

    /// <summary>
    /// Null when the staged client was built for <paramref name="gameVersion"/> (or either is unknown); otherwise why it
    /// must not be installed: Coop for another game version crashes the game when it loads.
    /// </summary>
    public static string? FitProblem(StagedCoopClient staged, string? gameVersion, string tag) =>
        staged.BuiltForGame is null || gameVersion is null || CoopGameSupport.SameGame(staged.BuiltForGame, gameVersion)
            ? null
            : $"Coop {tag} is for Bannerlord {staged.BuiltForGame}, and this PC's game is {CoopGameSupport.ShortVersion(gameVersion)}. Nothing was installed.";

    /// <summary>
    /// Swaps the staged client into Modules\Coop. The old folder is moved into the staging folder first and put back
    /// if the swap fails, so Modules\Coop is never left half-written. Bannerlord must not be running.
    /// </summary>
    public static void CommitClient(StagedCoopClient staged, string gameRoot)
    {
        if (staged.IsNightly)
        {
            CommitNightly(staged, gameRoot);
            return;
        }
        var target = CoopInstallPlanner.ClientFolder(gameRoot);
        if (ClientFolderProblem(gameRoot) is { } problem) throw new InvalidOperationException(problem);
        var previous = Path.Combine(staged.StagingDir, "previous");
        var moved = false;
        try
        {
            if (Directory.Exists(target))
            {
                Directory.CreateDirectory(previous);
                Directory.Move(target, Path.Combine(previous, CoopInstallPlanner.ClientModuleId));
                moved = true;
            }
            Directory.Move(staged.ModuleDir, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (moved && !Directory.Exists(target))
                try { Directory.Move(Path.Combine(previous, CoopInstallPlanner.ClientModuleId), target); } catch (Exception) { }
            throw new IOException($"Modules\\Coop could not be replaced ({ex.Message}). Close Bannerlord and try again.", ex);
        }
        TryDelete(staged.StagingDir);
    }

    /// <summary>
    /// A nightly into Modules\CoopNightly. The nightly it replaces is moved to replaced-modules (a nightly cannot be
    /// downloaded again later), and put back if the new one does not land.
    /// </summary>
    private static void CommitNightly(StagedCoopClient staged, string gameRoot)
    {
        var target = Path.Combine(gameRoot, "Modules", CoopInstallPlanner.NightlyModuleId);
        if (NightlyFolderProblem(gameRoot) is { } problem) throw new InvalidOperationException(problem);
        string? aside = null;
        try
        {
            if (Directory.Exists(target))
            {
                Directory.CreateDirectory(ModPackageInstaller.ReplacedModulesDir);
                aside = Path.Combine(ModPackageInstaller.ReplacedModulesDir, $"{CoopInstallPlanner.NightlyModuleId}-{DateTime.Now:yyyyMMdd-HHmmss}");
                MoveDirectory(target, aside);
            }
            Directory.Move(staged.ModuleDir, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (aside is not null && !Directory.Exists(target))
                try { MoveDirectory(aside, target); } catch (Exception) { }
            throw new IOException($"Modules\\CoopNightly could not be replaced ({ex.Message}). Close Bannerlord and try again.", ex);
        }
        TryDelete(staged.StagingDir);
    }

    /// <summary>A rename, or a copy and delete when the two folders are on different drives.</summary>
    private static void MoveDirectory(string from, string to)
    {
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(from, to);
            return;
        }
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        Directory.Delete(from, true);
    }

    public static void Discard(StagedCoopClient staged) => TryDelete(staged.StagingDir);

    /// <summary>Staging folders an interrupted install left in Modules. They never hold the live module.</summary>
    private static void CleanStaleStaging(string modules)
    {
        foreach (var dir in SafeDirs(modules))
            if (Path.GetFileName(dir).StartsWith(StagingPrefix, StringComparison.Ordinal)) TryDelete(dir);
    }

    // ---- the server -------------------------------------------------------------------------------------------------

    /// <summary>The unpacked size of a .7z, read from its header.</summary>
    public static long UnpackedSize(string archivePath)
    {
        using var archive = ArchiveReader.Open(archivePath);
        return archive.UnpackedSize;
    }

    /// <summary>
    /// Unpacks the server archive into <paramref name="folder"/> (new or empty). It is unpacked beside it first and
    /// renamed into place only when complete and checked, so a cancelled or failed attempt leaves no half server
    /// behind, and a retry starts clean. <paramref name="progress"/> is unpacked bytes.
    /// </summary>
    public static async Task InstallServerAsync(string archivePath, CoopManifest manifest, string folder, IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        await InstallServerFromAsync(archivePath, manifest.Server.Name, manifest.Version, manifest.Tag, folder, progress, ct);
        Remember(manifest.Tag, folder);
    }

    /// <summary>
    /// Installs a server package the user dropped (no manifest) the same way: into a new or empty folder, checked to
    /// hold the server and its Coop module. Returns the Coop version it carries, read from the package itself.
    /// </summary>
    public static async Task<string> InstallLocalServerAsync(string archivePath, string folder, IProgress<long>? progress = null,
        CancellationToken ct = default)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var version = await InstallServerFromAsync(archivePath, Path.GetFileName(archivePath), null, null, folder, progress, ct);
        Remember("v" + version, folder);
        return version;
    }

    private static async Task<string> InstallServerFromAsync(string archivePath, string label, Version? expected, string? tag, string folder,
        IProgress<long>? progress, CancellationToken ct)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException($"{folder} is not empty. Choose a new or empty folder.");
        var partial = folder + PartialSuffix;
        TryDelete(partial);
        Directory.CreateDirectory(partial);
        try
        {
            await Task.Run(() => Extract(archivePath, partial, progress, ct), ct);
            var root = File.Exists(Path.Combine(partial, CoopInstallPlanner.ServerExeName)) ? partial
                : Directory.GetDirectories(partial) is [var only] && File.Exists(Path.Combine(only, CoopInstallPlanner.ServerExeName)) ? only
                : throw new InvalidDataException($"{label} does not hold {CoopInstallPlanner.ServerExeName}.");
            var version = ServerCoopVersion(root);
            if (CoopManifest.ParseVersion(version) is not { } v)
                throw new InvalidDataException($"{label} does not say which Coop it carries (engine\\Modules\\Coop\\SubModule.xml).");
            if (expected is not null && CoopManifest.Compare(v, expected) != 0)
                throw new InvalidDataException($"{label} carries Coop {version}, not {tag}.");

            if (Directory.Exists(folder)) Directory.Delete(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            Directory.Move(root, folder);
            return version!;
        }
        finally { TryDelete(partial); }
    }

    private static void Extract(string archivePath, string into, IProgress<long>? progress, CancellationToken ct)
    {
        using var archive = ArchiveReader.Open(archivePath);
        archive.Extract(into, progress: progress, ct: ct);
    }

    // ---- servers ModderLords installed ------------------------------------------------------------------------------

    private sealed record Installed(string Tag, string Root, DateTime InstalledUtc);

    public static string InstallsFile => InstallsFileOverride ?? Path.Combine(ProfileStore.RootDir, "coop-installs.json");

    /// <summary>Test seam.</summary>
    internal static string? InstallsFileOverride { get; set; }

    /// <summary>Every server ModderLords installed that is still there, newest first, so host lookups can find them.</summary>
    public static IReadOnlyList<string> KnownServerRoots() =>
        Load().OrderByDescending(i => i.InstalledUtc)
            .Select(i => i.Root)
            .Where(r => File.Exists(Path.Combine(r, CoopInstallPlanner.ServerExeName)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void Remember(string tag, string root)
    {
        var all = Load().Where(i => !i.Root.Equals(root, StringComparison.OrdinalIgnoreCase)).ToList();
        all.Add(new Installed(tag, root, DateTime.UtcNow));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(InstallsFile)!);
            File.WriteAllText(InstallsFile, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static List<Installed> Load()
    {
        try { return File.Exists(InstallsFile) ? JsonSerializer.Deserialize<List<Installed>>(File.ReadAllText(InstallsFile)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
