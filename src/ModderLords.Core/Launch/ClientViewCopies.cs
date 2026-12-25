using System.Security.Cryptography;
using System.Text.Json;

namespace ModderLords.Core.Launch;

/// <summary>
/// The parts of a private game view (<see cref="ClientModuleView"/>) that are real copies rather than links, and the
/// way back for what the game changes in them.
///
/// A mod that ships its own program needs real files. Windows gives a program the real path behind a junction, so the
/// program and the mod disagree about where the mod is. Reported 2026-12-24: Limitless starts System\Limitless.Injector.exe,
/// which loads Limitless.Patcher.dll by its real path; Limitless then finds the patcher "from a different location"
/// than the view it runs from and turns itself off. Reproduced the same day on game v1.5.7: active from the game's
/// Modules folder, off through a junction, active again from a copy in the view.
///
/// A copy is thrown away with its view, so a setting saved into it would be lost. What was copied is written to a ledger
/// beside the view, and once no game is running each file the game changed or added goes back to the installed mod.
/// </summary>
public static class ClientViewCopies
{
    /// <summary>In the view's own folder, next to its "common": a view without one has nothing to carry back.</summary>
    internal const string LedgerName = "copied-files.json";

    /// <param name="Installed">The mod's own folder.</param>
    /// <param name="Copy">Its real folder in the view.</param>
    /// <param name="Folders">Top-level folders copied whole; the rest of the mod's folders are links.</param>
    /// <param name="Files">Relative path to the SHA-256 it had when it was copied.</param>
    internal sealed record Entry(string Installed, string Copy, List<string> Folders, Dictionary<string, string> Files);

    /// <summary>Top-level folders of a mod that hold a program (.exe) at any depth, and so must be real files in a view.</summary>
    public static IReadOnlyList<string> FoldersWithPrograms(string modFolder)
    {
        try
        {
            return Directory.EnumerateDirectories(modFolder)
                .Where(d => Directory.EnumerateFiles(d, "*.exe", SearchOption.AllDirectories).Any())
                .Select(d => Path.GetFileName(d)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Whether a link to this mod would mislead a program it ships.</summary>
    public static bool Needed(string modFolder)
    {
        if (FoldersWithPrograms(modFolder).Count > 0) return true;
        try { return Directory.EnumerateFiles(modFolder, "*.exe").Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Copies the mod's top-level files and the named folders into <paramref name="copy"/>, which must exist.</summary>
    internal static Entry Copy(string installed, string copy, IReadOnlyList<string> folders)
    {
        var entry = new Entry(installed, copy, folders.ToList(), new(StringComparer.OrdinalIgnoreCase));
        foreach (var file in FilesIn(installed, folders))
        {
            var target = Path.Combine(copy, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(installed, file), target);
            entry.Files[file] = Hash(target);
        }
        return entry;
    }

    internal static void WriteLedger(string view, IReadOnlyList<Entry> entries)
    {
        if (entries.Count > 0) File.WriteAllText(Path.Combine(view, LedgerName), JsonSerializer.Serialize(entries));
    }

    /// <summary>
    /// Takes what games changed in their copies back to the installed mods. Callers check first that no game is running.
    /// A file that also changed in the installed mod since the launch (an update, another edit) is left as it is there.
    /// </summary>
    /// <returns>The installed files that were written.</returns>
    public static IReadOnlyList<string> CarryBackAll(string viewsRoot)
    {
        var written = new List<string>();
        if (!Directory.Exists(viewsRoot)) return written;
        // Oldest first, so when two launches changed the same file the later one is what stays.
        foreach (var ledger in Directory.EnumerateDirectories(viewsRoot).Select(v => new FileInfo(Path.Combine(v, LedgerName)))
                     .Where(f => f.Exists).OrderBy(f => f.LastWriteTimeUtc).ToList())
        {
            try
            {
                var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(ledger.FullName)) ?? [];
                foreach (var entry in entries) written.AddRange(CarryBack(entry));
                ledger.Delete();
            }
            // Kept for the next try: the file may only be held for a moment, by a virus scan say.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return written;
    }

    private static IEnumerable<string> CarryBack(Entry entry)
    {
        // The mod was removed since: nothing to give its settings to, and its folder must not come back half filled.
        if (!Directory.Exists(entry.Installed) || !Directory.Exists(entry.Copy)) yield break;
        var launched = new Dictionary<string, string>(entry.Files, StringComparer.OrdinalIgnoreCase);
        foreach (var file in FilesIn(entry.Copy, entry.Folders).ToList())
        {
            var copy = Path.Combine(entry.Copy, file);
            var installed = Path.Combine(entry.Installed, file);
            var before = launched.GetValueOrDefault(file);
            if (Hash(copy) == before) continue;
            var now = File.Exists(installed) ? Hash(installed) : null;
            if (now != before) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
            File.Copy(copy, installed, overwrite: true);
            yield return installed;
        }
    }

    /// <summary>Relative paths of the top-level files and of everything in the named top-level folders.</summary>
    private static IEnumerable<string> FilesIn(string root, IReadOnlyList<string> folders) =>
        Directory.EnumerateFiles(root)
            .Concat(folders.Select(f => Path.Combine(root, f)).Where(Directory.Exists)
                .SelectMany(f => Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories)))
            .Select(f => Path.GetRelativePath(root, f));

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
