using System.Globalization;
using ModderLords.Core.Overlay;

namespace ModderLords.Core.Support;

/// <summary>One difference between two launches: a template the app can translate, and what fills it.</summary>
public sealed record LaunchChange(string Format, params string[] Args)
{
    public string English => string.Format(CultureInfo.InvariantCulture, Format, Args);
}

/// <summary>
/// The newest launch against the last one that worked. It lists what is different and never says which difference is
/// the cause: that is for whoever reads it. Null when there is nothing to compare, or the newest launch worked too.
/// </summary>
public sealed record LaunchComparison(LaunchRecord Worked, LaunchRecord Latest, IReadOnlyList<LaunchChange> Changes)
{
    public const string ArchiveName = "launch-changes.txt";

    public static LaunchComparison? For(IReadOnlyList<LaunchRecord> history, string kind)
    {
        var mine = history.Where(l => l.Kind == kind).ToList();
        if (mine.Count == 0 || mine[^1] is not { Worked: false } latest) return null;
        var earlier = mine.Take(mine.Count - 1).Where(l => l.Worked).ToList();
        // The same save first: another save on the same profile can have been made with other mods. Never another
        // profile's launch: its mods differ because they are meant to.
        var worked = earlier.LastOrDefault(l => l.Save is not null && l.Save == latest.Save) ?? earlier.LastOrDefault(l => l.Profile == latest.Profile);
        return worked is null ? null : new LaunchComparison(worked, latest, Compare(worked, latest));
    }

    public static IReadOnlyList<LaunchChange> Compare(LaunchRecord before, LaunchRecord after)
    {
        var changes = new List<LaunchChange>();
        void Version(string what, string? from, string? to)
        {
            if (from != to && from is not null && to is not null) changes.Add(new("{0} went from {1} to {2}.", what, from, to));
        }
        var old = before.Mods.DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var now = after.Mods.DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        // Roles and ticks first: they are what a host changes without thinking of it as a change.
        foreach (var m in after.Mods)
            if (old.TryGetValue(m.Id, out var was) && was.Role != m.Role && was.Role is not null && m.Role is not null)
                changes.Add(new("{0} went from {1} to {2}.", m.Id, RoleName(was.Role), RoleName(m.Role)));
        foreach (var m in after.Mods.Where(m => !old.ContainsKey(m.Id))) changes.Add(new("{0} was added.", m.Id));
        foreach (var m in before.Mods.Where(m => !now.ContainsKey(m.Id))) changes.Add(new("{0} was turned off or removed.", m.Id));
        foreach (var m in after.Mods)
        {
            // Our own modules change with ModderLords, which has a line of its own.
            if (!old.TryGetValue(m.Id, out var was) || m.Id.StartsWith("ModderLords.", StringComparison.OrdinalIgnoreCase)) continue;
            if (was.Version != m.Version) Version(m.Id, was.Version, m.Version);
            else if (was.Files is not null && m.Files is not null && was.Files != m.Files)
                changes.Add(new("{0}'s files changed, though its version is still {1}.", m.Id, m.Version ?? "?"));
        }
        if (!before.Mods.Select(m => m.Id).Where(now.ContainsKey).SequenceEqual(after.Mods.Select(m => m.Id).Where(old.ContainsKey), StringComparer.OrdinalIgnoreCase))
            changes.Add(new("The load order changed."));
        foreach (var (name, value) in after.Settings)
            if (before.Settings.TryGetValue(name, out var was) && was != value)
                changes.Add(value is "on" or "off" ? new("{0} was turned {1}.", name, value) : new("{0} changed.", name));
        if (before.Save != after.Save) changes.Add(new("A different save was loaded."));
        Version("ModderLords", before.ModderLords, after.ModderLords);
        Version("Coop", before.Coop, after.Coop);
        Version("Bannerlord", before.BannerlordVersion, after.BannerlordVersion);
        return changes;
    }

    private static string RoleName(string role) => Enum.TryParse<ServerRole>(role, out var r) ? RoleLabels.For(r) : role;

    /// <summary>For the report, in English and UTC whatever the player's own language and clock.</summary>
    public string Describe()
    {
        var lines = new List<string>
        {
            (Latest.Kind == LaunchRecord.Server ? "The server last worked (a player reached the map) " : "The game last closed normally ") +
            Worked.StartedUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC. Changed since then:",
        };
        lines.AddRange(Changes.Count > 0 ? Changes.Select(c => "- " + c.English) : ["- Nothing ModderLords keeps track of."]);
        return string.Join("\n", lines);
    }
}
