using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;
using ModderLords.Core.Saves;

namespace ModderLords.Core.Drops;

/// <summary>How a dropped module compares with what is installed.</summary>
public enum DropModuleStatus
{
    /// <summary>Not installed anywhere ModderLords looks.</summary>
    New,
    /// <summary>Newer than every installed copy.</summary>
    Newer,
    /// <summary>The store already has this version, built the same way (same files, same sizes).</summary>
    Same,
    /// <summary>The same version as a copy in the store, but different files: a rebuild or a hotfix without a version bump.</summary>
    DifferentBuild,
    /// <summary>Older than an installed copy. Installed on request: the store keeps both.</summary>
    Older,
}

/// <summary>
/// One module of a drop, compared: what is installed, which of its required mods are missing, and anything the host
/// should know. <see cref="Sides"/> holds one entry, or two for a package with separate client and server copies.
/// </summary>
public sealed record DropModulePlan(
    string Id,
    string Version,
    IReadOnlyList<DropModule> Sides,
    DropModuleStatus Status,
    string? InstalledVersion,
    IReadOnlyList<string> MissingDependencies,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Ticked in the preview unless it is already there or would go backwards.</summary>
    public bool InstallByDefault => Status is DropModuleStatus.New or DropModuleStatus.Newer;
}

/// <summary>What one install did for one module.</summary>
/// <param name="Folder">The store copy a profile should pin: the server side in host mode when a package has both.</param>
/// <param name="ModulesCopy">The game's Modules copy written on request, or null.</param>
/// <param name="MovedAside">Where a Modules copy it replaced went, or null.</param>
public sealed record InstalledModule(string Id, string Version, string Folder, string? ModulesCopy, string? MovedAside);

/// <summary>Choices from the preview.</summary>
/// <param name="GameModulesDir">The game's Modules folder to copy into as well, or null for the store only.</param>
/// <param name="ReplaceDifferentBuild">Ids whose same-version store copy the user agreed to replace.</param>
public sealed record DropInstallOptions(bool HostMode, string? GameModulesDir = null, IReadOnlySet<string>? ReplaceDifferentBuild = null);

/// <summary>
/// Puts dropped mods into ModderLords' store (<see cref="DownloadedMods"/>), and into the game's Modules folder when
/// asked. A module is unpacked beside its target, checked (same id, same version), unblocked, then renamed into place,
/// so a failure leaves nothing half-written. A Modules copy it replaces is moved aside, never deleted
/// (docs/PROFILE-MANAGER.md, decision 11). Workshop folders are never written.
/// </summary>
public static class ModPackageInstaller
{
    /// <summary>Bannerlord runs on .NET Framework, whose paths stop at 260 characters; warn with some room to spare.</summary>
    public const int PathWarnLength = 240;

    /// <summary>Where Modules copies that a drop replaced are kept.</summary>
    public static string ReplacedModulesDir => ReplacedModulesDirOverride ?? Path.Combine(ProfileStore.RootDir, "replaced-modules");

    internal static string? ReplacedModulesDirOverride { get; set; }

    /// <summary>
    /// Compares each module of <paramref name="item"/> with <paramref name="installed"/> (the scan's modules) and the
    /// store. A required mod counts as present when it is installed, in the store, or in the same drop.
    /// </summary>
    public static IReadOnlyList<DropModulePlan> Plan(DropItem item, IEnumerable<DiscoveredModule> installed, bool hostMode)
    {
        var all = installed.ToList();
        var present = new HashSet<string>(all.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var m in item.Modules) present.Add(m.Id);

        var plans = new List<DropModulePlan>();
        foreach (var group in item.Modules.GroupBy(m => (m.Id.ToLowerInvariant(), Version: m.Version)))
        {
            var sides = group.OrderBy(s => s.Side).ToList();
            var first = sides[0];
            var store = DownloadedMods.Copies(first.Id).ToList();
            var others = all.Where(m => m.Id.Equals(first.Id, StringComparison.OrdinalIgnoreCase)).Concat(store).ToList();

            DropModuleStatus status;
            string? installedVersion = others.Select(o => o.Version).OrderByDescending(v => v, Comparer<string>.Create(SaveHeaderReader.CompareVersions)).FirstOrDefault();
            var sameInStore = store.Where(s => SaveHeaderReader.VersionsEqual(s.Version, first.Version)).ToList();
            if (sameInStore.Count > 0)
                status = sides.All(side => sameInStore.Any(s => SameFiles(s.FolderPath, side))) ? DropModuleStatus.Same : DropModuleStatus.DifferentBuild;
            else if (installedVersion is null) status = DropModuleStatus.New;
            else status = SaveHeaderReader.CompareVersions(first.Version, installedVersion) >= 0 ? DropModuleStatus.Newer : DropModuleStatus.Older;

            var missing = first.Module.Info.DependentModules
                .Where(d => !d.IsOptional && !present.Contains(d.Id) && !IsGameModule(d.Id))
                .Select(d => d.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var warnings = new List<string>();
            if (hostMode && first.HasCode && !sides.Any(s => s.HasServerBin))
                warnings.Add("It has no server build (bin\\Win64_Shipping_Server), so it runs on players' games only.");
            var longest = sides.Max(s => DownloadedMods.FolderFor(s.Id, s.Version, s.Side).Length + 1 + s.LongestFile);
            if (longest > PathWarnLength)
                warnings.Add($"Some of its file paths will be {longest} characters long; Bannerlord fails to load files past 260. Move ModderLords to a shorter folder if it does not load.");

            plans.Add(new DropModulePlan(first.Id, first.Version, sides, status, installedVersion, missing, warnings));
        }
        return plans;
    }

    /// <summary>The game's own modules, which a dependency may name and nobody installs.</summary>
    private static bool IsGameModule(string id) =>
        id is "Native" or "SandBoxCore" or "Sandbox" or "SandBox" or "StoryMode" or "CustomBattle" or "BirthAndDeath" or "NavalDLC" or "Multiplayer";

    private static bool SameFiles(string storeFolder, DropModule side)
    {
        try
        {
            var files = Directory.EnumerateFiles(storeFolder, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
            return files.Count == side.Files && files.Sum(f => f.Length) == side.Bytes;
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Installs the chosen modules of <paramref name="item"/>. Returns one result per module, in the order given.
    /// Throws on the first failure; modules finished before it stay installed.
    /// </summary>
    public static IReadOnlyList<InstalledModule> Install(DropItem item, IEnumerable<DropModulePlan> chosen, DropInstallOptions options,
        IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var plans = chosen.ToList();
        if (plans.Count == 0) return [];
        if (options.GameModulesDir is not null && BannerlordRunning())
            throw new IOException("Bannerlord is running. Close it before copying mods into its Modules folder.");

        var results = new List<InstalledModule>();
        long before = 0;
        using var archive = ArchiveReader.Open(item.Path);
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            var folders = new List<(DropModule Side, string Folder)>();
            foreach (var side in plan.Sides)
            {
                var target = DownloadedMods.FolderFor(side.Id, side.Version, side.Side);
                var replace = options.ReplaceDifferentBuild?.Contains(side.Id) == true;
                if (plan.Status == DropModuleStatus.Same || Directory.Exists(target) && !replace && IsSameVersion(target, side))
                {
                    folders.Add((side, target));
                    continue;
                }
                var offset = before;
                var stepProgress = progress is null ? null : new Progress<long>(n => progress.Report(offset + n));
                Unpack(archive, side, target, stepProgress, ct);
                before += side.Bytes;
                folders.Add((side, target));
            }

            var pin = folders.FirstOrDefault(f => f.Side.Side == (options.HostMode ? "Server" : "Client")).Folder ?? folders[0].Folder;
            string? copy = null, aside = null;
            if (options.GameModulesDir is not null)
            {
                var client = folders.FirstOrDefault(f => f.Side.Side == "Client").Folder ?? folders.First(f => f.Side.Side is null or "Client").Folder;
                (copy, aside) = CopyToModules(client, plan.Id, options.GameModulesDir, ct);
            }
            results.Add(new InstalledModule(plan.Id, plan.Version, pin, copy, aside));
        }
        return results;
    }

    private static bool IsSameVersion(string folder, DropModule side) =>
        ModuleCatalog.TryParse(folder, ModuleSourceKind.Custom, out _) is { } have && SaveHeaderReader.VersionsEqual(have.Version, side.Version);

    private static void Unpack(ArchiveReader archive, DropModule side, string target, IProgress<long>? progress, CancellationToken ct)
    {
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(DownloadedMods.Root, $".staging-{Guid.NewGuid():N}");
        try
        {
            var prefix = side.EntryFolder.Length == 0 ? "" : side.EntryFolder + "\\";
            archive.Extract(staging, e => e.StartsWith(prefix, StringComparison.OrdinalIgnoreCase), e => e[prefix.Length..], progress, ct);
            if (ModuleCatalog.TryParse(staging, ModuleSourceKind.Custom, out var problem) is not { } found)
                throw new InvalidDataException($"{side.Id} could not be read after unpacking: {problem}");
            if (!found.Id.Equals(side.Id, StringComparison.OrdinalIgnoreCase) || !SaveHeaderReader.VersionsEqual(found.Version, side.Version))
                throw new InvalidDataException($"{archive.SourcePath} changed while it was being installed ({side.Id} {side.Version} became {found.Id} {found.Version}).");
            BlockedFiles.UnblockFolder(staging);

            // A copy of the same version is replaced whole, never merged into: ModuleData and DLLs must match.
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(staging, target);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception) { }
        }
    }

    /// <summary>Copies a store folder to <c>Modules\&lt;id&gt;</c>, moving any copy already there aside first.</summary>
    internal static (string Copy, string? Aside) CopyToModules(string storeFolder, string id, string modulesDir, CancellationToken ct)
    {
        var target = ArchiveReader.Inside(modulesDir, DownloadedMods.Safe(id));
        var staging = Path.Combine(modulesDir, $".modderlords-drop-{Guid.NewGuid():N}");
        string? aside = null;
        try
        {
            CopyTree(storeFolder, staging, ct);
            if (Directory.Exists(target))
            {
                if (new DirectoryInfo(target).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Modules\\{id} is a link ModderLords did not make, so it was left alone.");
                Directory.CreateDirectory(ReplacedModulesDir);
                aside = Path.Combine(ReplacedModulesDir, $"{DownloadedMods.Safe(id)}-{DateTime.Now:yyyyMMdd-HHmmss}");
                MoveFolder(target, aside);
            }
            Directory.Move(staging, target);
            return (target, aside);
        }
        catch
        {
            // Put the user's copy back if the new one did not make it in.
            if (aside is not null && !Directory.Exists(target) && Directory.Exists(aside))
                try { MoveFolder(aside, target); aside = null; } catch (Exception) { }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception) { }
        }
    }

    private static void CopyTree(string from, string to, CancellationToken ct)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
    }

    /// <summary>A rename on the same drive; a copy and delete across drives (Modules on D:, AppData on C:).</summary>
    private static void MoveFolder(string from, string to)
    {
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(from)), Path.GetPathRoot(Path.GetFullPath(to)), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(from, to);
            return;
        }
        CopyTree(from, to, CancellationToken.None);
        Directory.Delete(from, true);
    }

    /// <summary>Test seam.</summary>
    internal static Func<bool>? BannerlordRunningOverride { get; set; }

    private static bool BannerlordRunning() => BannerlordRunningOverride?.Invoke() ?? Launch.ClientLauncher.IsClientRunning();
}
