
using ModderLords.Core.Compat;
using ModderLords.Core.Config;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Core.Logs;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Perf;
using ModderLords.Core.Profiles;
using ModderLords.Core.Saves;
using ModderLords.Coop.Compat;
using ModderLords.Coop.Config;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Live;
using ModderLords.Coop.Saves;

namespace ModderLords.Coop.Launch;

/// <summary>
/// Keeps the shared ModderLords.Compat module installed in the game's Modules folder, where the client loads from.
///
/// The module has to be on both sides of the handshake, but only the server side is ours to place: the client copy
/// is a folder in the game install that a player would otherwise have to copy out of the release zip by hand, and
/// that silently rots when the launcher ships a newer build. So the launcher installs it, and replaces it when the
/// build it carries is newer than the one on disk. It never downgrades, and never touches any other module.
/// </summary>
public static class ClientModuleInstaller
{
    public enum InstallOutcome
    {
        /// <summary>The installed copy is the same version or newer; nothing written.</summary>
        UpToDate,
        /// <summary>No copy was there; one was written.</summary>
        Installed,
        /// <summary>An older copy was replaced.</summary>
        Updated,
        /// <summary>Nothing to install: the launcher has no bundled copy, or the game install was not found.</summary>
        Unavailable,
        /// <summary>The game folder refused the write; the message says why.</summary>
        Failed,
    }

    public sealed record InstallResult(InstallOutcome Outcome, string? InstalledVersion, string? BundledVersion, string Message, string? BackupPath = null);

    /// <summary>Replaced copies are kept here, next to the profiles, so a bad update can be put back by hand.</summary>
    public static string BackupRoot() => Path.Combine(ProfileStore.RootDir, "module-backups");

    public static string TargetDir(string gameRoot, string moduleId = LaunchSession.SyncModuleId) => Path.Combine(gameRoot, "Modules", moduleId);

    /// <summary>
    /// Files that belong to the host's copy and must never be installed on a client. recipes.json is the only one:
    /// the launcher writes it into its own bundled copy on every host launch, so on a machine that also hosts it
    /// holds the recipe of the last server THIS machine ran. A client applies whatever recipe sits next to the
    /// module as soon as the session arms (before the server's own recipe arrives, and the gates it adds are not
    /// taken back when it does), so copying it in would gate behaviours the server being joined never asked for.
    /// The client gets the authoritative recipe over the wire; it never needs one on disk.
    /// </summary>
    private static readonly HashSet<string> HostOnlyFiles = new(StringComparer.OrdinalIgnoreCase) { RecipeSet.FileName };

    /// <summary>
    /// Installs or updates the client copy of the sync module. Safe to call on every launch: it does nothing at all
    /// when the installed version is already current.
    /// </summary>
    public static InstallResult Ensure(string? gameRoot, string? backupRoot = null)
    {
        var bundled = LaunchSession.LocateSyncModule();
        if (bundled is null)
            return new InstallResult(InstallOutcome.Unavailable, null, null,
                $"the launcher has no bundled {LaunchSession.SyncModuleId} to install (expected it under compat\\ next to the exe)");
        return Ensure(bundled, gameRoot, backupRoot);
    }

    /// <summary>The same, with the bundled copy supplied rather than located next to the exe.</summary>
    public static InstallResult Ensure(DiscoveredModule bundled, string? gameRoot, string? backupRoot = null)
    {
        if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
            return new InstallResult(InstallOutcome.Unavailable, null, bundled.Version, $"the game install was not found, so {bundled.Id} cannot be installed for the client");

        var id = bundled.Id;
        var target = TargetDir(gameRoot, id);
        var installed = Directory.Exists(target) && File.Exists(Path.Combine(target, "SubModule.xml"))
            ? ModuleCatalog.TryParse(target, ModuleSourceKind.GameModules, out _)?.Version
            : null;

        // A newer installed copy is never touched. The same version is only left alone when its files match: the
        // module version is bumped by hand, and a release that changed the DLLs without bumping it would otherwise
        // leave every client on the old build with nothing said.
        var comparison = installed is null ? 1 : SaveHeaderReader.CompareVersions(bundled.Version, installed);
        if (comparison < 0 || (comparison == 0 && SameContent(bundled.FolderPath, target)))
        {
            // A copy the player extracted by hand is usually still marked-of-the-web, which reads as a blocked DLL.
            // We are not replacing it, but clearing that costs nothing and is the difference between loading and not.
            BlockedFiles.UnblockFolder(target);
            RemoveHostOnlyFiles(target);
            return new InstallResult(InstallOutcome.UpToDate, installed, bundled.Version,
                $"{id} {installed} is already installed for the client");
        }

        try
        {
            string? backup = null;
            if (Directory.Exists(target))
            {
                // Keep the copy we are about to replace: it is the only way back if a new build misbehaves mid-session.
                backup = Path.Combine(backupRoot ?? BackupRoot(), DateTime.Now.ToString("yyyyMMdd-HHmmssfff"), id);
                CopyDirectory(target, backup);
                Directory.Delete(target, recursive: true);
            }
            CopyDirectory(bundled.FolderPath, target);
            return installed is null
                ? new InstallResult(InstallOutcome.Installed, bundled.Version, bundled.Version,
                    $"installed {id} {bundled.Version} for the client", backup)
                : new InstallResult(InstallOutcome.Updated, bundled.Version, bundled.Version, comparison == 0
                    ? $"refreshed the client's {id} {installed}: its files differed from the launcher's build"
                    : $"updated the client's {id} from {installed} to {bundled.Version}", backup);
        }
        catch (UnauthorizedAccessException ex)
        {
            // Game installs usually live under Program Files, where a non-elevated write is refused.
            return new InstallResult(InstallOutcome.Failed, installed, bundled.Version,
                $"could not write {target} ({ex.Message}). Run the launcher as administrator once, or copy compat\\{id} there by hand.");
        }
        catch (Exception ex)
        {
            return new InstallResult(InstallOutcome.Failed, installed, bundled.Version, $"could not install {id} for the client: {ex.Message}");
        }
    }

    /// <summary>
    /// Installs or updates the bundled companion modules (<see cref="LaunchSession.CompanionModules"/>) the server's list
    /// carries, the same way as the sync module. Players' games then have them when the mod-list sync enables them.
    /// </summary>
    public static IReadOnlyList<InstallResult> EnsureCompanions(IEnumerable<string> serverModuleIds, string? gameRoot, string? backupRoot = null)
    {
        var results = new List<InstallResult>();
        foreach (var id in serverModuleIds.Where(id => LaunchSession.CompanionModules.Values.Contains(id, StringComparer.OrdinalIgnoreCase)))
        {
            results.Add(LaunchSession.LocateCompanion(id) is { } bundled
                ? Ensure(bundled, gameRoot, backupRoot)
                : new InstallResult(InstallOutcome.Unavailable, null, null, $"the launcher has no bundled {id} to install (expected it under compat\\ next to the exe)"));
        }
        return results;
    }

    /// <summary>
    /// Also copies the module, in the version the profile's server uses, to <c>&lt;folder&gt;\ModderLords.Compat</c>, e.g. a shared folder friends install
    /// from. Replaced only when its files differ. Null when there is nothing to report (no folder set, already current).
    /// </summary>
    public static string? Export(Profile profile)
    {
        if (profile.CompatExportFolder is not { } folder || string.IsNullOrWhiteSpace(folder)) return null;
        if (LaunchSession.LocateFor(profile, LaunchSession.SyncModuleId) is not { } bundled) return null;
        var target = Path.Combine(folder.Trim(), LaunchSession.SyncModuleId);
        try
        {
            if (Directory.Exists(target) && SameContent(bundled.FolderPath, target)) return null;
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            CopyDirectory(bundled.FolderPath, target);
            return $"exported {LaunchSession.SyncModuleId} {bundled.Version} to {target}";
        }
        catch (Exception ex) { return $"could not export {LaunchSession.SyncModuleId} to {target}: {ex.Message}"; }
    }

    /// <summary>
    /// True when the installed copy holds exactly the bundled files, byte for byte. Host-only files are ignored on
    /// both sides; any other extra or missing file counts as a difference, since a stale DLL is itself a problem.
    /// </summary>
    internal static bool SameContent(string bundledDir, string installedDir)
    {
        string[] Files(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => !HostOnlyFiles.Contains(Path.GetFileName(f)))
            .Select(f => Path.GetRelativePath(dir, f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            var bundledFiles = Files(bundledDir);
            if (!bundledFiles.SequenceEqual(Files(installedDir), StringComparer.OrdinalIgnoreCase)) return false;
            foreach (var rel in bundledFiles)
            {
                var a = new FileInfo(Path.Combine(bundledDir, rel));
                var b = new FileInfo(Path.Combine(installedDir, rel));
                if (a.Length != b.Length || !File.ReadAllBytes(a.FullName).AsSpan().SequenceEqual(File.ReadAllBytes(b.FullName))) return false;
            }
            return true;
        }
        // Unreadable means we cannot vouch for it; the install path reports a write failure properly if it comes to that.
        catch (Exception) { return false; }
    }

    internal static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            if (HostOnlyFiles.Contains(Path.GetFileName(file))) continue;
            var copied = Path.Combine(destination, Path.GetRelativePath(source, file));
            File.Copy(file, copied, overwrite: true);
            BlockedFiles.Unblock(copied);
        }
    }

    /// <summary>
    /// Deletes any <see cref="HostOnlyFiles"/> left in a client copy — by an older launcher that copied them in, or
    /// by a player who installed the folder by hand out of a host's launcher directory.
    /// </summary>
    private static void RemoveHostOnlyFiles(string dir)
    {
        try
        {
            foreach (var name in HostOnlyFiles)
            {
                var path = Path.Combine(dir, name);
                if (File.Exists(path)) File.Delete(path);
            }
        }
        catch { /* a read-only or locked file; the client would still prefer the server's recipe on the next message. */ }
    }
}
