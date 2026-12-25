using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;

namespace ModderLords.Core.Support;

/// <summary>One mod of a launch, in load order. <see cref="Files"/> is a fingerprint of its code and manifest: Workshop
/// authors change files without changing the version. <see cref="Role"/> is null for a player's game.</summary>
public sealed record LaunchedMod(string Id, string? Version, string? Role = null, string? Files = null);

/// <summary>One launch of the server or of the player's game. Saves and profiles are short codes, never names.</summary>
public sealed record LaunchRecord
{
    public const string Server = "server", Game = "game";

    public required string Id { get; init; }
    public required string Kind { get; init; }
    public DateTime StartedUtc { get; init; }
    public string Profile { get; init; } = "";
    public string? Save { get; init; }
    public string? ModderLords { get; init; }
    public string? Coop { get; init; }
    public string? BannerlordVersion { get; init; }
    public IReadOnlyList<LaunchedMod> Mods { get; init; } = [];
    /// <summary>Settings that decide how mods run, by the name a person knows them by. Files of settings are fingerprints.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>The server was up and waiting for players.</summary>
    public bool Served { get; init; }
    /// <summary>A player reached the campaign map: the one thing that shows a hosted set-up works.</summary>
    public bool PlayerOnMap { get; init; }
    /// <summary>Joins Coop refused, and what the first few were over.</summary>
    public int Refused { get; init; }
    public IReadOnlyList<string> RefusedOver { get; init; } = [];

    /// <summary>One of <see cref="LaunchEnd"/>; null while running, or when ModderLords or the PC went down first.</summary>
    public string? End { get; init; }
    public int? ExitCode { get; init; }
    public int? Seconds { get; init; }

    /// <summary>
    /// Whether this launch is one to compare later ones with. A server worked when a player got in and it did not crash;
    /// a game has no such moment of its own, so one that ran a while and closed normally has to do.
    /// </summary>
    [JsonIgnore]
    public bool Worked => Kind == Server ? PlayerOnMap && End != LaunchEnd.Crashed : End == LaunchEnd.Closed && Seconds >= 300;
}

public static class LaunchEnd
{
    public const string Stopped = "stopped", Closed = "closed", Crashed = "crashed", NeverStarted = "never started";
}

/// <summary>
/// The last launches and how they ended (<c>logs\launch-history.json</c>), for "it worked yesterday". Launch logs are
/// large, so a report carries only the newest few; by the time someone asks for help, the launch that worked is
/// usually older than those. An entry is written when a launch starts and updated as it goes, so one that takes the
/// PC down with it is still there. Kept on this PC unless its owner sends a report. Never throws.
/// </summary>
public static class LaunchHistory
{
    public const string FileName = "launch-history.json";
    public const int Keep = 50;
    /// <summary>What a refusal was over, at most: the first few say it.</summary>
    private const int MaxReasons = 5;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string FilePath => Path.Combine(ProfileStore.RootDir, "logs", FileName);

    /// <summary>Oldest first. Empty when there is no history yet or it cannot be read.</summary>
    public static IReadOnlyList<LaunchRecord> Load()
    {
        lock (Gate) return Read();
    }

    /// <summary>Adds a launch that is starting. Returns its id for <see cref="Update"/>.</summary>
    public static string Begin(LaunchRecord launch)
    {
        Change(all => all.Add(launch));
        return launch.Id;
    }

    /// <summary>Changes one launch; nothing happens when it is not there any more.</summary>
    public static void Update(string? id, Func<LaunchRecord, LaunchRecord> change)
    {
        if (id is null) return;
        Change(all =>
        {
            var i = all.FindIndex(l => l.Id == id);
            if (i >= 0) all[i] = change(all[i]);
        });
    }

    /// <summary>A join Coop refused, counted; <paramref name="over"/> is kept when it is new.</summary>
    public static void Refused(string? id, string over) => Update(id, l => l with
    {
        Refused = l.Refused + 1,
        RefusedOver = l.RefusedOver.Count >= MaxReasons || l.RefusedOver.Contains(over) ? l.RefusedOver : [.. l.RefusedOver, over],
    });

    /// <summary>
    /// The newest launches, and with them the last one that worked for each save (or profile, without a save), however
    /// old: it is the one a later problem is compared with.
    /// </summary>
    internal static List<LaunchRecord> Trim(List<LaunchRecord> all)
    {
        if (all.Count <= Keep) return all;
        var keep = all.TakeLast(Keep).Select(l => l.Id).ToHashSet();
        foreach (var worked in all.Where(l => l.Worked).GroupBy(l => (l.Kind, l.Save ?? l.Profile)).Select(g => g.Last()).TakeLast(Keep)) keep.Add(worked.Id);
        return all.Where(l => keep.Contains(l.Id)).ToList();
    }

    /// <summary>A name as a code: the same one each time, and not readable back.</summary>
    public static string Code(string name) => Hash(Encoding.UTF8.GetBytes(name.Trim().ToLowerInvariant()))[..8];

    /// <summary>A settings file as a code, or "none".</summary>
    public static string FileCode(string path)
    {
        try { return File.Exists(path) ? Hash(File.ReadAllBytes(path))[..8] : "none"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "unreadable"; }
    }

    /// <summary>
    /// A fingerprint of what makes a mod behave as it does: its DLLs' and manifest's contents, and the names and sizes
    /// of its data files. Not times: Steam writes those afresh for files it did not change. Null when it cannot be read.
    /// </summary>
    public static string? Fingerprint(DiscoveredModule module)
    {
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Add(string file, bool contents)
            {
                sha.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(module.FolderPath, file).ToLowerInvariant() + "|" + new FileInfo(file).Length + "|"));
                if (contents) sha.AppendData(File.ReadAllBytes(file));
            }
            var manifest = Path.Combine(module.FolderPath, "SubModule.xml");
            if (!File.Exists(manifest)) return null;
            Add(manifest, true);
            foreach (var (folder, pattern, contents) in new[] { ("bin", "*.dll", true), ("ModuleData", "*", false) })
            {
                var dir = Path.Combine(module.FolderPath, folder);
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)) Add(file, contents);
            }
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant()[..8];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static List<LaunchRecord> Read()
    {
        try
        {
            return File.Exists(FilePath)
                ? (JsonSerializer.Deserialize<List<LaunchRecord>>(File.ReadAllText(FilePath), Json) ?? []).Where(l => l is not null).ToList() : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return []; }
    }

    private static void Change(Action<List<LaunchRecord>> change)
    {
        try
        {
            lock (Gate)
            {
                // A second ModderLords on this PC reads and writes the same file; without this one would undo the other.
                using var across = new Mutex(false, "ModderLords.LaunchHistory");
                var mine = false;
                try { mine = across.WaitOne(TimeSpan.FromSeconds(2)); }
                catch (AbandonedMutexException) { mine = true; }
                if (!mine) return;
                try
                {
                    var all = Read();
                    change(all);
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(Trim(all), Json));
                    File.Move(tmp, FilePath, overwrite: true);
                }
                finally { across.ReleaseMutex(); }
            }
        }
        catch (Exception) { }   // a history must never stop a launch
    }
}
