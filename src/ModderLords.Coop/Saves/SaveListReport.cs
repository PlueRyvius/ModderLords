using System.Text.Json;
using System.Text.Json.Serialization;
using ModderLords.Coop.Launch;
using ModderLords.Core.Saves;
using ModderLords.Core.Support;

namespace ModderLords.Coop.Saves;

/// <summary>
/// Every save the server has, for a problem report (<c>saves.json</c>). A report described only the selected save, so
/// when a host wrote that their world was gone nothing could say whether its file was still there. Saves are the codes
/// of the launch history (<see cref="LaunchHistory.Code"/>), never names, so the two can be matched.
/// </summary>
public static class SaveListReport
{
    public const string ArchiveName = "saves.json";

    /// <summary>One save. Without <see cref="OnDisk"/> only ModderLords' backups of it are left.</summary>
    /// <param name="CoopCopyOf">The save this is Coop's own previous copy of (&lt;save&gt;.backupN).</param>
    /// <param name="Readable">False for a file whose header cannot be read: the Saves tab does not list it.</param>
    public sealed record Entry(string Save, bool OnDisk, bool Selected, string? CoopCopyOf = null, bool? Readable = null,
        DateTime? LastWriteUtc = null, long? Bytes = null, double? CampaignDay = null, int Backups = 0, DateTime? NewestBackupUtc = null);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Newest first, then the ones only backups are left of.</summary>
    public static IReadOnlyList<Entry> List(ServerPaths paths, string? selectedSave)
    {
        bool IsSelected(string name) => name.Equals(selectedSave?.Trim(), StringComparison.OrdinalIgnoreCase);
        var entries = new List<Entry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = Directory.Exists(paths.SavesDir) ? new DirectoryInfo(paths.SavesDir).GetFiles("*.sav") : [];
        foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var name = Path.GetFileNameWithoutExtension(file.Name);
            if (name.Equals(SaveHeaderReader.TemplateSaveName, StringComparison.OrdinalIgnoreCase)) continue;
            names.Add(name);
            var header = SaveHeaderReader.TryRead(file.FullName, out _);
            var backups = SaveBackups.List(paths, name);
            entries.Add(new Entry(LaunchHistory.Code(name), true, IsSelected(name),
                SaveBackups.IsCoopCopy(name, out var owner) ? LaunchHistory.Code(owner) : null, header is not null,
                file.LastWriteTimeUtc, file.Length, header?.DayLong, backups.Count, backups.FirstOrDefault()?.TakenAt.ToUniversalTime()));
        }
        var root = SaveBackups.Root(paths);
        foreach (var dir in Directory.Exists(root) ? Directory.GetDirectories(root) : [])
        {
            var name = Path.GetFileName(dir);
            if (names.Contains(name) || SaveBackups.List(paths, name) is not { Count: > 0 } backups) continue;
            entries.Add(new Entry(LaunchHistory.Code(name), false, IsSelected(name), Backups: backups.Count, NewestBackupUtc: backups[0].TakenAt.ToUniversalTime()));
        }
        return entries;
    }

    /// <summary>The file's text. <paramref name="remote"/>: the server runs on another machine, whose saves are not these.</summary>
    public static string Describe(ServerPaths paths, string? selectedSave, bool remote)
    {
        object value;
        try
        {
            value = new
            {
                Selected = string.IsNullOrWhiteSpace(selectedSave) ? null : LaunchHistory.Code(selectedSave),
                ServerIsOnAnotherMachine = remote,
                Saves = List(paths, selectedSave),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            value = new { Error = ex.GetType().Name };   // its message would name the save
        }
        return JsonSerializer.Serialize(value, Json);
    }
}
