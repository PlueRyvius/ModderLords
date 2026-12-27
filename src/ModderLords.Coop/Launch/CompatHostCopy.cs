using ModderLords.Core.Compat;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;

namespace ModderLords.Coop.Launch;

/// <summary>
/// The server's own copy of a chosen ModderLords.Compat release, <c>compat-host\&lt;profile&gt;\ModderLords.Compat</c> in
/// the data folder. The launcher writes recipes.json beside the module and the module reads it from there. In the shared
/// release folder that file would also be read by this PC's game, which would then apply one server's rules on another.
/// </summary>
public static class CompatHostCopy
{
    public static string Root => Path.Combine(ProfileStore.RootDir, "compat-host");

    public static string FolderFor(string profile) => Path.Combine(ProfileDir(profile), LaunchSession.SyncModuleId);

    /// <summary>Named as the profile's overlay folder is.</summary>
    private static string ProfileDir(string profile) => Path.Combine(Root, Path.GetFileName(ProfileStore.OverlayDirFor(profile)));

    /// <summary>For a profile that is deleted: the copy is made again at the next launch that needs one.</summary>
    public static void Remove(string profile)
    {
        if (Directory.Exists(ProfileDir(profile))) Directory.Delete(ProfileDir(profile), recursive: true);
    }

    public static bool Holds(string folder) => Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Swaps a ModderLords.Compat that comes from the release store for the profile's own copy. Without
    /// <paramref name="create"/> (a preview, a re-sync) only a copy already made for the same version is used.
    /// </summary>
    public static IReadOnlyList<ModSelection> Use(Profile profile, IReadOnlyList<ModSelection> selections, bool create) =>
        selections.Select(s => s.Module.Id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase) && CompatReleaseStore.Holds(s.Module.FolderPath)
            && For(profile.Name, s.Module, create) is { } own ? s with { Module = own } : s).ToList();

    private static DiscoveredModule? For(string profile, DiscoveredModule release, bool create)
    {
        var target = FolderFor(profile);
        var same = Directory.Exists(target) && ClientModuleInstaller.SameContent(release.FolderPath, target);
        if (!same)
        {
            if (!create) return null;
            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                ClientModuleInstaller.CopyDirectory(release.FolderPath, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Could not put {release.Id} {release.Version} in place for this server ({ex.Message}). If the server is still running, stop it first.", ex);
            }
        }
        return ModuleCatalog.TryParse(target, ModuleSourceKind.Custom, out _);
    }
}
