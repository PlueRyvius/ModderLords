using System.Xml;
using ModderLords.Core.CoopDownload;
using ModderLords.Core.Export;
using ModderLords.Core.Modules;

namespace ModderLords.Core.Drops;

/// <summary>What a dropped file or folder turned out to be.</summary>
public enum DropKind { Mods, CoopClient, CoopServer, ModList, Character, Save, Logs, Unknown }

/// <summary>
/// One module found inside a drop. <paramref name="EntryFolder"/> is the folder holding its SubModule.xml, as a path
/// inside the archive or folder ("" when that is the top). <paramref name="Side"/> is "Client" or "Server" when the
/// package keeps one copy per side (<c>X\Client\Id</c>, <c>X\Server\Id</c>). <paramref name="LongestFile"/> is the
/// longest path inside the module folder, for the 260-character warning.
/// </summary>
public sealed record DropModule(DiscoveredModule Module, string EntryFolder, string? Side, long Bytes, int Files, int LongestFile, bool HasCode, bool HasServerBin)
{
    public string Id => Module.Id;
    public string Version => Module.Version;
}

/// <summary>A classified drop. <see cref="Problem"/> says why an <see cref="DropKind.Unknown"/> one is left alone.</summary>
public sealed record DropItem(string Path, DropKind Kind, IReadOnlyList<DropModule> Modules, ModListFile? ModList, string? Problem)
{
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));
    /// <summary>Notes for the preview: Coop modules found beside other mods, unreadable SubModule.xml files.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Looks inside a dropped file or folder without unpacking it and says what it is. It reads the archive's file list,
/// each SubModule.xml, and the head of a .json; nothing is written.
/// </summary>
public static class DropClassifier
{
    /// <summary>How deep a SubModule.xml may sit: <c>wrapper\Modules\Client\Id\SubModule.xml</c> is four folders down.</summary>
    public const int MaxModuleDepth = 5;

    /// <summary>File names that mark a folder or archive as the game's or Coop's logs.</summary>
    internal static bool IsLogName(string fileName) =>
        fileName.StartsWith("rgl_log", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("watchdog_log", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("crash_tags.txt", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("module_list.txt", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("dump.dmp", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("Coop", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase);

    public static DropItem Classify(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var ext = Path.GetExtension(path);
                if (ext.Equals(".mlchar", StringComparison.OrdinalIgnoreCase)) return new DropItem(path, DropKind.Character, [], null, null);
                if (ext.Equals(".sav", StringComparison.OrdinalIgnoreCase)) return new DropItem(path, DropKind.Save, [], null, null);
                if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase)) return ClassifyJson(path);
                if (IsLogName(Path.GetFileName(path))) return new DropItem(path, DropKind.Logs, [], null, null);
                if (!ArchiveReader.Extensions.Contains(ext))
                    return Unknown(path, $"ModderLords does not know what to do with a {ext} file.");
            }
            else if (!Directory.Exists(path)) return Unknown(path, "It is not there any more.");

            using var archive = ArchiveReader.Open(path);
            return ClassifyContents(path, archive);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Unknown(path, ex.Message);
        }
    }

    private static DropItem Unknown(string path, string why) => new(path, DropKind.Unknown, [], null, why);

    private static DropItem ClassifyJson(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > 4 << 20) return Unknown(path, "It is too large to be a mod list.");
        try { return new DropItem(path, DropKind.ModList, [], ModListFile.Parse(File.ReadAllText(path), info.Name), null); }
        catch (InvalidOperationException ex) { return Unknown(path, ex.Message); }
    }

    internal static DropItem ClassifyContents(string path, ArchiveReader archive)
    {
        // A Coop server package holds dozens of modules under engine\Modules; it is one thing, not a pile of mods.
        if (archive.Entries.Any(e => Depth(e.Path) <= 1 && Path.GetFileName(e.Path).Equals(CoopInstallPlanner.ServerExeName, StringComparison.OrdinalIgnoreCase)))
            return new DropItem(path, DropKind.CoopServer, [], null, null);

        var notes = new List<string>();
        var modules = FindModules(archive, notes);
        if (modules.Count > 0)
        {
            var coop = modules.Where(m => ClientManifest.CoopClientModuleIds.Contains(m.Id)).ToList();
            if (coop.Count == modules.Count && coop.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                return new DropItem(path, DropKind.CoopClient, coop, null, null) { Notes = notes };
            foreach (var c in coop)
                notes.Add($"{c.Id} {c.Version} is in here too. Coop is installed from its own package, so it is left out.");
            return new DropItem(path, DropKind.Mods, modules.Except(coop).ToList(), null, null) { Notes = notes };
        }

        if (archive.Entries.Any(e => IsLogName(Path.GetFileName(e.Path))))
            return new DropItem(path, DropKind.Logs, [], null, null);
        var why = notes.Count > 0 ? string.Join(" ", notes) : "There are no Bannerlord mods, Coop package or game logs inside.";
        return Unknown(path, why);
    }

    private static int Depth(string entryPath) => entryPath.Count(c => c == '\\');

    private static List<DropModule> FindModules(ArchiveReader archive, List<string> notes)
    {
        var found = new List<DropModule>();
        var manifests = archive.Entries
            .Where(e => Path.GetFileName(e.Path).Equals("SubModule.xml", StringComparison.OrdinalIgnoreCase) && Depth(e.Path) <= MaxModuleDepth)
            .OrderBy(e => Depth(e.Path)).ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in manifests)
        {
            var folder = Path.GetDirectoryName(manifest.Path) ?? "";
            // A SubModule.xml inside a module found already belongs to that module (a copy in its ModuleData, say).
            if (found.Any(f => f.EntryFolder.Length == 0 || folder.StartsWith(f.EntryFolder + "\\", StringComparison.OrdinalIgnoreCase))) continue;

            var bytes = archive.Read(manifest.Path);
            if (bytes is null) { notes.Add($"{manifest.Path} is too large to be a SubModule.xml."); continue; }
            var doc = new XmlDocument();
            var label = Path.Combine(archive.SourcePath, folder);
            try
            {
                using var stream = new MemoryStream(bytes);
                doc.Load(stream);
            }
            catch (XmlException ex) { notes.Add($"{manifest.Path} cannot be read: {ex.Message}"); continue; }
            if (ModuleCatalog.TryParse(doc, label, ModuleSourceKind.Custom, out var problem) is not { } module)
            {
                notes.Add(problem ?? $"{manifest.Path} names no module.");
                continue;
            }

            var prefix = folder.Length == 0 ? "" : folder + "\\";
            var files = archive.Entries.Where(e => e.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            var parent = Path.GetFileName(Path.GetDirectoryName(folder) ?? "");
            var side = DownloadedModsSide(parent);
            found.Add(new DropModule(module, folder, side, files.Sum(f => f.Size), files.Count, files.Max(f => f.Path.Length - prefix.Length),
                HasCode: files.Any(f => f.Path.StartsWith(prefix + "bin\\", StringComparison.OrdinalIgnoreCase) && f.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)),
                HasServerBin: files.Any(f => f.Path.StartsWith(prefix + "bin\\Win64_Shipping_Server\\", StringComparison.OrdinalIgnoreCase))));
        }
        return found;
    }

    private static string? DownloadedModsSide(string parentFolder) =>
        Profiles.DownloadedMods.Sides.FirstOrDefault(s => s.Equals(parentFolder, StringComparison.OrdinalIgnoreCase));
}
