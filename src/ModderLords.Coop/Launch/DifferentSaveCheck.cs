using ModderLords.Core.Support;

namespace ModderLords.Coop.Launch;

/// <summary>
/// Whether a launch is about to host another save than the profile hosted last. Clicking a row on the Saves tab sets
/// the save to host, also while a server runs, and nothing said so at the next launch: a host (2027-01) got an older
/// world with an older character and took the newest one for lost.
/// </summary>
public static class DifferentSaveCheck
{
    /// <summary>The save the profile hosted last, and when that server was started.</summary>
    public sealed record LastHosted(string Save, DateTime StartedUtc);

    /// <summary>
    /// The save hosted last when it is not <paramref name="saveName"/>; null when there is nothing to ask. Only launches
    /// that came up count: one that never served showed nobody a world. The history holds codes, so the name comes from
    /// <paramref name="savesOnDisk"/>; a save that was deleted or renamed since is not one to go back to, and a
    /// <paramref name="saveName"/> that is not there yet is a new world the host just asked for.
    /// </summary>
    public static LastHosted? Find(IEnumerable<LaunchRecord> history, string profile, string? saveName, IReadOnlyCollection<string> savesOnDisk)
    {
        if (string.IsNullOrWhiteSpace(saveName)) return null;
        var code = LaunchHistory.Code(saveName);
        if (!savesOnDisk.Any(s => LaunchHistory.Code(s) == code)) return null;
        var profileCode = LaunchHistory.Code(profile);
        var last = history.LastOrDefault(l => l.Kind == LaunchRecord.Server && l.Served && l.Save is not null && l.Profile == profileCode);
        if (last is null || last.Save == code) return null;
        return savesOnDisk.FirstOrDefault(s => LaunchHistory.Code(s) == last.Save) is { } name ? new LastHosted(name, last.StartedUtc) : null;
    }

    /// <summary>
    /// The save to select when ModderLords opens, so that Launch server goes on with the world launched last; null to
    /// leave <paramref name="saveName"/> as it is. A save this profile never launched stays picked: it is a new or an
    /// imported world. So does a name with no save yet, and everything when the last save is gone. Any launch counts,
    /// also one that failed: a new world whose first start crashed is still the one the host was at.
    /// </summary>
    public static string? ToContinue(IEnumerable<LaunchRecord> history, string profile, string? saveName, IReadOnlyCollection<string> savesOnDisk)
    {
        var profileCode = LaunchHistory.Code(profile);
        var mine = history.Where(l => l.Kind == LaunchRecord.Server && l.Save is not null && l.Profile == profileCode).ToList();
        if (mine.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(saveName))
        {
            var code = LaunchHistory.Code(saveName);
            if (mine[^1].Save == code || mine.All(l => l.Save != code) || savesOnDisk.All(s => LaunchHistory.Code(s) != code)) return null;
        }
        return savesOnDisk.FirstOrDefault(s => LaunchHistory.Code(s) == mine[^1].Save);
    }

    /// <summary>The names of the saves in <paramref name="savesDir"/>; none when it cannot be read.</summary>
    public static IReadOnlyCollection<string> SavesIn(string savesDir)
    {
        try { return Directory.Exists(savesDir) ? Directory.EnumerateFiles(savesDir, "*.sav").Select(f => Path.GetFileNameWithoutExtension(f)).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
