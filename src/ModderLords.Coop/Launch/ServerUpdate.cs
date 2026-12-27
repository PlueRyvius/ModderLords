using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Core.Profiles;
using ModderLords.Core.Reports;
using ModderLords.Core.Saves;
using ModderLords.Core.Support;

namespace ModderLords.Coop.Launch;

/// <summary>Update server (the Host tab): what a restart would change, and when the players are warned of it.</summary>
public static class ServerUpdate
{
    /// <summary>One mod: no From is a new one, no To is one that goes, and both alike are another build of that version.</summary>
    public sealed record Change(string Mod, string? From, string? To)
    {
        public bool IsRebuild => From is not null && From == To;
    }

    /// <summary>What a prepared launch runs: its mods in load order, and ModderLords', Coop's and the game's versions.</summary>
    public static ServerRunInfo RunInfoFor(LaunchSession.Prepared prepared)
    {
        var v = typeof(LaunchSession).Assembly.GetName().Version;
        var root = prepared.Paths.DedicatedServerRoot;
        return new ServerRunInfo(
            new ReportVersions(v is null ? null : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}",
                ModderLords.Core.CoopDownload.CoopInstaller.ServerCoopVersion(root), CoopGameSupport.ServerGameVersion(root)),
            prepared.Order.ModuleIds.Select(id => new ReportedMod(id,
                (prepared.Selections.FirstOrDefault(s => s.Module.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Module ?? prepared.Catalog.Find(id))?.Version)).ToList())
        {
            // ModderLords' own modules are left out: a server runs copies of them that a launch prepares.
            Builds = prepared.Selections.Where(s => !LiveServers.IsCompatModule(s.Module.Id) && !ClientManifest.IsServerOnly(s.Module.Id))
                .Select(s => (s.Module.Id, Print: LaunchHistory.Fingerprint(s.Module))).Where(b => b.Print is not null)
                .GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First().Print!),
        };
    }

    /// <summary>What <paramref name="next"/> has that the running server does not: mods by id and version, in the new load order.</summary>
    public static IReadOnlyList<Change> Changes(ServerRunInfo running, ServerRunInfo next)
    {
        ReportedMod? In(ServerRunInfo info, string id) => info.Mods.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        string? Build(ServerRunInfo info, string id) => info.Builds?.FirstOrDefault(b => b.Key.Equals(id, StringComparison.OrdinalIgnoreCase)).Value;
        bool Rebuilt(string id) => Build(running, id) is { } was && Build(next, id) is { } now && was != now;
        return next.Mods
            .Select(m => (Now: m, Was: In(running, m.Id)))
            .Select(p => (p.Now, p.Was, Same: p.Was is not null && SaveHeaderReader.VersionsEqual(p.Was.Version, p.Now.Version)))
            .Where(p => !p.Same || Rebuilt(p.Now.Id))
            .Select(p => new Change(p.Now.Id, p.Was is null ? null : p.Same ? p.Now.Version ?? "" : p.Was.Version ?? "", p.Now.Version ?? ""))
            .Concat(running.Mods.Where(m => In(next, m.Id) is null).Select(m => new Change(m.Id, m.Version ?? "", null)))
            .ToList();
    }

    /// <summary>The waits a host can choose, in minutes.</summary>
    public static readonly IReadOnlyList<int> Waits = [0, 1, 5, 10];

    /// <summary>When the players are told, as time left: at once, and again at one minute.</summary>
    public static IReadOnlyList<TimeSpan> Warnings(TimeSpan wait) =>
        wait <= TimeSpan.Zero ? [] : wait > TimeSpan.FromMinutes(1) ? [wait, TimeSpan.FromMinutes(1)] : [wait];
}
