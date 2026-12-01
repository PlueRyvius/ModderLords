using ModderLords.Core.Overlay;

namespace ModderLords.Core.Modules;

/// <summary>
/// Copies of the profile's own mods that sit as real folders in the dedicated server's engine\Modules. ModderLords
/// links a mod in as a junction at engine\Modules\&lt;Id&gt; and never touches a real folder there, so the server
/// loads the copy instead of the mod the profile picked. Copies made by hand from the game's Modules folder have no
/// bin\Win64_Shipping_Server, so the mod's code never runs on the server at all.
///
/// Support case 2026-12-01: a host had copied ButterLib, Harmony, MCM, UIExtenderEx, Ben's Armory and Retinues into
/// the server. The server could not find MCMv5.dll or Retinues.dll, so neither ran and the Mod settings tab stayed
/// empty. The only sign was a WARNING line in the launch log.
///
/// The Host tab offers to move these folders out of the way before it launches (<see cref="MoveAside"/>).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class ServerModuleCopies
{
    /// <summary>Where moved folders go, under the dedicated server's root folder.</summary>
    public const string MovedAsideFolderName = "ModderLords moved aside";

    public sealed record Copy(string Id, string FolderPath)
    {
        public string FolderName => Path.GetFileName(FolderPath.TrimEnd('\\', '/'));
    }

    public sealed record Moved(string Id, string From, string To);

    /// <summary>
    /// The real folders in <paramref name="serverModulesRoot"/> that stand in for a mod the server is to load:
    /// a copy with the same id (<paramref name="foreignServerModules"/>, see <see cref="ModuleCatalog.ForeignServerModules"/>),
    /// and any real folder named after the id, which blocks the junction even without a readable SubModule.xml.
    /// Modules the server package ships are never listed.
    /// </summary>
    public static IReadOnlyList<Copy> Blocking(string serverModulesRoot, IReadOnlyList<DiscoveredModule> foreignServerModules,
        IEnumerable<string> serverModIds)
    {
        var result = new List<Copy>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in serverModIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ModuleCatalog.IsServerPackageModule(id)) continue;
            foreach (var f in foreignServerModules.Where(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                if (seen.Add(Normal(f.FolderPath))) result.Add(new Copy(id, f.FolderPath));
            var atId = Path.Combine(serverModulesRoot, id);
            if (Directory.Exists(atId) && !Junction.IsJunction(atId) && seen.Add(Normal(atId)))
                result.Add(new Copy(id, atId));
        }
        return result;
    }

    /// <summary>
    /// Moves each folder to <c>&lt;server root&gt;\ModderLords moved aside\&lt;time&gt;\&lt;folder&gt;</c>. Nothing is deleted, and the
    /// destination is on the same drive, so the move is a rename. Stops at the first folder that cannot be moved
    /// (a file open in another program) and reports the ones already moved in the exception's message.
    /// </summary>
    public static IReadOnlyList<Moved> MoveAside(string dedicatedServerRoot, IEnumerable<Copy> copies, DateTime now)
    {
        var dest = Path.Combine(dedicatedServerRoot, MovedAsideFolderName, now.ToString("yyyyMMdd-HHmmss"));
        var moved = new List<Moved>();
        foreach (var c in copies)
        {
            var to = Path.Combine(dest, c.FolderName);
            for (var n = 2; Directory.Exists(to) || File.Exists(to); n++) to = Path.Combine(dest, $"{c.FolderName} ({n})");
            try
            {
                Directory.CreateDirectory(dest);
                Directory.Move(c.FolderPath, to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var done = moved.Count == 0 ? "" : $" Already moved: {string.Join(", ", moved.Select(m => m.Id))}.";
                throw new IOException($"Could not move {c.FolderPath} to {to}: {ex.Message}.{done}", ex);
            }
            moved.Add(new Moved(c.Id, c.FolderPath, to));
        }
        return moved;
    }

    private static string Normal(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');
}
