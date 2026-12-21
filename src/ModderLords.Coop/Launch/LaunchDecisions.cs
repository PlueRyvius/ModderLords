using ModderLords.Core.Compat;
using ModderLords.Core.CoopDownload;
using ModderLords.Core.Launch;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using ModderLords.Core.Support;

namespace ModderLords.Coop.Launch;

/// <summary>
/// What a server launch decided, for the decision record (<see cref="DecisionRecord"/>): which server package was
/// picked and why, what became of each ticked mod on the server, whether the launch went ahead, and its warnings.
/// Recorded for real launches only; a preview (a problem report's launch plan) records nothing.
/// </summary>
public static class LaunchDecisions
{
    /// <summary>The server package this profile hosts from, and why it was the one picked.</summary>
    public static void RecordServerChoice(Profile profile, string? gameRoot, CoopGameSupport.ServerChoice choice)
    {
        var root = choice.Root;
        var reason = root is null ? LaunchSession.NoServerMessage
            : choice.Note ?? (string.Equals(root, profile.DedicatedServerRoot, StringComparison.OrdinalIgnoreCase)
                ? "The Coop server set in Folders… runs this game."
                : "The Coop server found on this PC that runs this game.");
        DecisionRecord.Record("server.package", root is null ? "none" : "picked", reason,
            ("root", root), ("profileFolder", profile.DedicatedServerRoot), ("gameRoot", gameRoot),
            ("gameVersion", gameRoot is null ? null : SafeVersion(() => CoopGameSupport.GameVersion(gameRoot))),
            ("serverGameVersion", root is null ? null : SafeVersion(() => CoopGameSupport.ServerGameVersion(root))),
            ("serverCoop", root is null ? null : CoopInstaller.ServerCoopVersion(root)));
    }

    /// <summary>A launch refused while it was being prepared.</summary>
    public static void RecordRefused(Profile profile, Exception ex) =>
        DecisionRecord.Allowed("server.launch", false, ex.Message, ("profile", profile.Name), ("mods", profile.EnabledMods.Count()));

    /// <summary>A launch that was prepared: each mod's fate on the server, and the launch's warnings.</summary>
    public static void RecordPrepared(Profile profile, LaunchSession.Prepared prepared)
    {
        var warnings = prepared.Messages.Where(m => m.Contains("WARNING", StringComparison.Ordinal)).ToList();
        DecisionRecord.Allowed("server.launch", true,
            warnings.Count == 0 ? "Ready to start." : $"Ready to start, with {warnings.Count} warning(s).",
            ("profile", profile.Name), ("mods", prepared.Selections.Count), ("warnings", warnings.Count));
        DecisionRecord.Record("server.launch.warnings", warnings.Count == 0 ? "clean" : "warned",
            warnings.Count == 0 ? "No warnings." : string.Join(" | ", warnings.Take(3)),
            warnings.Select((w, i) => ($"{i + 1:D2}", (object?)w)).ToArray());

        var onServer = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in prepared.OverlayPlan.Entries)
        {
            var module = entry.Selection.Module;
            onServer.Add(module.Id);
            RecordMod(module.Id, entry.Selection.Role, entry.Notes, module.FolderPath, module.Version.ToString(),
                entry.ExcludedFolders, entry.Kind.ToString());
        }
        foreach (var optional in prepared.ClientOptional)
            DecisionRecord.Record($"server.mod.{optional.Module.Id}", "client only",
                "Client optional: each player may run it or not, so the server never loads it and leaves it out of the join check.",
                ("folder", optional.Module.FolderPath), ("version", optional.Module.Version.ToString()));
        foreach (var mod in profile.EnabledMods.Where(m => !onServer.Contains(m.Id) && m.Role != ServerRole.ClientOptional
                     && !prepared.ClientOptional.Any(o => o.Module.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase))))
        {
            var stock = prepared.Catalog.Modules.Any(x => x.IsStock && x.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase));
            var coop = ModderLords.Core.Export.ClientManifest.CoopClientModuleIds.Contains(mod.Id);
            DecisionRecord.Record($"server.mod.{mod.Id}", coop || stock ? DecisionRecord.ServerCopy : "left out",
                coop ? "The Coop mod itself: the server runs its own copy from the server package."
                : stock ? "The server package already has its own copy of this module."
                : "Ticked in the profile but not found on this PC, so the server can't load it.",
                ("role", mod.Role));
        }
    }

    private static void RecordMod(string id, ServerRole role, IReadOnlyList<string> notes, string folder, string version,
        IReadOnlyList<string>? excluded, string kind)
    {
        var outcome = role switch
        {
            ServerRole.Run => "included",
            ServerRole.DependencyOnly => "dependency only",
            ServerRole.AsShipped => "as shipped",
            _ => role.ToString().ToLowerInvariant(),
        };
        var reason = role switch
        {
            ServerRole.Run => "The server loads it and runs its code.",
            ServerRole.DependencyOnly => "The server loads its files for other mods but doesn't run its code.",
            ServerRole.AsShipped => "The server loads it exactly as the mod ships it.",
            _ => RoleLabels.InLog(role),
        };
        var leftOut = excluded is { Count: > 0 } ? $" Folders left out: {string.Join(", ", excluded)}." : "";
        var why = notes.FirstOrDefault(n => n.StartsWith("WARNING", StringComparison.Ordinal) || n.Contains("role", StringComparison.OrdinalIgnoreCase));
        DecisionRecord.Record($"server.mod.{id}", outcome, reason + leftOut + (why is null ? "" : " " + why),
            ("folder", folder), ("version", version), ("kind", kind), ("excludedFolders", excluded),
            ("notes", notes.Count == 0 ? null : string.Join(" | ", notes)));
    }

    private static string? SafeVersion(Func<string?> read)
    {
        try { return read(); }
        catch { return null; }
    }
}
