using ModderLords.Coop.Saves;

namespace ModderLords.Remote;

/// <summary>A version of a world on a Linux machine, with its size there.</summary>
public sealed record RemoteSaveVersion(SaveBackups.SaveVersion Version, long Size);

/// <summary>
/// The versions of a world hosted on a Linux machine, as the Saves tab lists them: the save there as it is now, Coop's
/// own previous copies beside it, and the copies backup.sh takes. The same list as <see cref="SaveBackups.Versions"/>
/// for a save on this PC, with paths on the machine (<see cref="SaveBackups.SaveVersion.OnMachine"/>).
/// </summary>
public static class RemoteSaveVersions
{
    /// <summary>Newest first after the current save; empty when the machine does not have the world.</summary>
    public static IReadOnlyList<RemoteSaveVersion> List(IRemoteFiles files, RemoteLayout layout, string saveName)
    {
        var saves = files.List(layout.Saves).ToDictionary(f => f.Name, StringComparer.Ordinal);
        if (!saves.TryGetValue(saveName + ".sav", out var current)) return [];
        bool HasSession(IReadOnlyDictionary<string, RemoteFileInfo> folder, string savFile) =>
            folder.ContainsKey(Path.ChangeExtension(savFile, ".json"));

        var older = new List<RemoteSaveVersion>();
        for (var n = 1; n <= 9; n++)
        {
            if (!saves.TryGetValue($"{saveName}.backup{n}.sav", out var copy)) continue;
            var at = copy.WrittenUtc.ToLocalTime();
            older.Add(new(new(layout.Saves + "/" + copy.Name, SaveBackups.VersionKind.CoopPrevious, at, SaveBackups.CoopCopyLabel(at, n),
                OnMachine: true, MachineHasSession: HasSession(saves, copy.Name)), copy.Size));
        }
        var dir = layout.BackupsFor(saveName);
        var backups = files.List(dir).ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (var file in backups.Values)
        {
            // backup.sh stamps its copies in UTC.
            if (SaveBackups.ParseName(file.Name) is not { } parsed) continue;
            var at = DateTime.SpecifyKind(parsed.At, DateTimeKind.Utc).ToLocalTime();
            older.Add(new(new(dir + "/" + file.Name, SaveBackups.VersionKind.Backup, at, SaveBackups.LabelFor(at, parsed.Kind),
                OnMachine: true, MachineHasSession: HasSession(backups, file.Name)), file.Size));
        }
        var now = current.WrittenUtc.ToLocalTime();
        var versions = new List<RemoteSaveVersion>
        {
            new(new(layout.Saves + "/" + current.Name, SaveBackups.VersionKind.Current, now, $"{now:yyyy-MM-dd HH:mm} current save on the machine (newest)",
                OnMachine: true, MachineHasSession: HasSession(saves, current.Name)), current.Size),
        };
        versions.AddRange(older.OrderByDescending(v => v.Version.WrittenAt));
        return versions;
    }

    /// <summary>
    /// Copies one version (and its session file, when it has one) to this PC as <paramref name="localSavePath"/>. The
    /// files are written beside it first and moved into place, so a broken connection leaves the old file whole.
    /// </summary>
    public static void Download(IRemoteFiles files, SaveBackups.SaveVersion version, string localSavePath)
    {
        var localSession = Path.ChangeExtension(localSavePath, ".json");
        var tmpSave = localSavePath + ".modderlords-tmp";
        var tmpSession = localSession + ".modderlords-tmp";
        try
        {
            files.Download(version.SavePath, tmpSave);
            if (version.SessionPath is { } session) files.Download(session, tmpSession);
            if (File.Exists(tmpSession)) File.Move(tmpSession, localSession, overwrite: true);
            else if (File.Exists(localSession)) File.Delete(localSession);   // it would describe a different world
            File.Move(tmpSave, localSavePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpSave)) File.Delete(tmpSave);
            if (File.Exists(tmpSession)) File.Delete(tmpSession);
        }
    }
}
