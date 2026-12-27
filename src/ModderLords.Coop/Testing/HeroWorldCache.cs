using System.Security.Cryptography;
using System.Text;
using ModderLords.Coop.Saves;

namespace ModderLords.Coop.Testing;

/// <summary>
/// The hero save of a Coop run (the run's world with the test player's character already made), kept between runs so a
/// run of one or two suites need not make a character either. It is used only while everything it was made from is
/// unchanged (<see cref="Key"/>), is always copied fresh, and is dropped when a launch from it never reaches the map.
/// </summary>
public sealed class HeroWorldCache(string folder, string world)
{
    private string SavePath => Path.Combine(folder, world + ".sav");
    private string KeyPath => Path.Combine(folder, world + ".key.txt");
    private string WantedPath => Path.Combine(folder, world + ".wanted.txt");

    /// <summary>
    /// What a hero save depends on, one fact per line: the game, ModderLords, every mod with its version in load order,
    /// the world's files and this PC's Steam accounts (Coop ties a hero to one). Null when the world is not there yet.
    /// A mod rebuilt with the same version keeps the save: that is the fix-and-retest loop it is for (--new-hero makes
    /// a new one).
    /// </summary>
    public static string? Key(string worldFile, string? gameVersion, string launcherVersion,
        IEnumerable<string> modIds, IReadOnlyDictionary<string, string?> versions, IEnumerable<string> accounts)
    {
        try
        {
            if (!File.Exists(worldFile)) return null;
            var session = SavePreparer.SessionPath(worldFile);
            var lines = new List<string> { "game " + gameVersion, "modderlords " + launcherVersion, "world " + Hash(File.ReadAllBytes(worldFile)),
                "session " + (File.Exists(session) ? Hash(File.ReadAllBytes(session)) : "none"),
                "accounts " + Hash(Encoding.UTF8.GetBytes(string.Join('|', accounts.Order(StringComparer.Ordinal)))) };
            var ids = modIds.ToList();
            lines.AddRange(ids.Select(id => $"mod {id} {versions.GetValueOrDefault(id)}"));
            lines.AddRange(versions.Where(v => !ids.Contains(v.Key, StringComparer.OrdinalIgnoreCase))
                .OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => $"also {v.Key} {v.Value}"));
            return string.Join('\n', lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The kept save when it was made from exactly this; null otherwise.</summary>
    public string? Find(string? key) =>
        key is not null && Same(KeyPath, key) && File.Exists(SavePath) && File.Exists(SavePreparer.SessionPath(SavePath)) ? SavePath : null;

    /// <summary>
    /// Whether a run with too few launches to repay a hero save should make one all the same: an earlier run asked for
    /// the same one, so this is a suite being run over and over. Notes the ask when it is the first.
    /// </summary>
    public bool AskedBefore(string? key)
    {
        if (key is null) return false;
        if (Same(WantedPath, key)) return true;
        try { Directory.CreateDirectory(folder); File.WriteAllText(WantedPath, key); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>Keeps a copy of a hero save just made; returns false when it could not be kept.</summary>
    public bool Keep(string heroSave, string? key)
    {
        if (key is null) return false;
        try
        {
            Directory.CreateDirectory(folder);
            // The key goes last: a save half-copied over has none, so it is never used.
            File.Delete(KeyPath);
            File.Copy(heroSave, SavePath, overwrite: true);
            File.Copy(SavePreparer.SessionPath(heroSave), SavePreparer.SessionPath(SavePath), overwrite: true);
            File.WriteAllText(KeyPath, key);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Forgets the kept save, so the next run makes its own.</summary>
    public void Drop()
    {
        foreach (var file in new[] { KeyPath, SavePath, SavePreparer.SessionPath(SavePath) })
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool Same(string file, string key)
    {
        try { return File.Exists(file) && File.ReadAllText(file) == key; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
