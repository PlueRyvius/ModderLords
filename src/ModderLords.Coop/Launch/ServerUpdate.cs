using ModderLords.Core.Launch;
using ModderLords.Core.Reports;
using ModderLords.Core.Saves;

namespace ModderLords.Coop.Launch;

/// <summary>Update server (the Host tab): what a restart would change, and when the players are warned of it.</summary>
public static class ServerUpdate
{
    /// <summary>One mod: no From is a new one, no To is one that goes.</summary>
    public sealed record Change(string Mod, string? From, string? To);

    /// <summary>What a prepared launch runs: its mods in load order, and ModderLords', Coop's and the game's versions.</summary>
    public static ServerRunInfo RunInfoFor(LaunchSession.Prepared prepared)
    {
        var v = typeof(LaunchSession).Assembly.GetName().Version;
        var root = prepared.Paths.DedicatedServerRoot;
        return new ServerRunInfo(
            new ReportVersions(v is null ? null : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}",
                ModderLords.Core.CoopDownload.CoopInstaller.ServerCoopVersion(root), CoopGameSupport.ServerGameVersion(root)),
            prepared.Order.ModuleIds.Select(id => new ReportedMod(id,
                (prepared.Selections.FirstOrDefault(s => s.Module.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Module ?? prepared.Catalog.Find(id))?.Version)).ToList());
    }

    /// <summary>What <paramref name="next"/> has that the running server does not: mods by id and version, in the new load order.</summary>
    public static IReadOnlyList<Change> Changes(ServerRunInfo running, ServerRunInfo next)
    {
        ReportedMod? In(ServerRunInfo info, string id) => info.Mods.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        return next.Mods
            .Select(m => (Now: m, Was: In(running, m.Id)))
            .Where(p => p.Was is null || !SaveHeaderReader.VersionsEqual(p.Was.Version, p.Now.Version))
            .Select(p => new Change(p.Now.Id, p.Was is null ? null : p.Was.Version ?? "", p.Now.Version ?? ""))
            .Concat(running.Mods.Where(m => In(next, m.Id) is null).Select(m => new Change(m.Id, m.Version ?? "", null)))
            .ToList();
    }

    /// <summary>The waits a host can choose, in minutes.</summary>
    public static readonly IReadOnlyList<int> Waits = [0, 1, 5, 10];

    /// <summary>When the players are told, as time left: at once, and again at one minute.</summary>
    public static IReadOnlyList<TimeSpan> Warnings(TimeSpan wait) =>
        wait <= TimeSpan.Zero ? [] : wait > TimeSpan.FromMinutes(1) ? [wait, TimeSpan.FromMinutes(1)] : [wait];
}
