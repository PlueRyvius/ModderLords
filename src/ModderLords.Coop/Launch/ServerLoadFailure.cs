using ModderLords.Core.Overlay;
using ModderLords.Core.Support;

namespace ModderLords.Coop.Launch;

/// <summary>
/// A server (or world creation) that ended because one mod threw while loading: which mod, why, and what the host can
/// do. Read from the engine's own log, since the console never says it (<see cref="SubModuleLoadFailure"/>).
/// </summary>
/// <param name="ModuleId">The mod that ships the DLL; null when none of the launch's mods does.</param>
/// <param name="SuggestClientOnly">The mod's code ran on the server by the host's choice, and could be left off it.</param>
public sealed record ServerLoadFailure(SubModuleLoadFailure Failure, string? ModuleId, string? ModuleVersion, bool SuggestClientOnly)
{
    /// <summary>What engine process <paramref name="pid"/> logged about a mod that failed to load, or null.</summary>
    public static ServerLoadFailure? Read(int? pid, DateTimeOffset startedAt, IEnumerable<ModSelection> selections, string? logsDir = null) =>
        pid is { } id && SubModuleLoadFailure.FromEngineLog(logsDir ?? ServerPaths.EngineLogsDir, id, startedAt) is { } failure
            ? For(failure, selections) : null;

    public static ServerLoadFailure For(SubModuleLoadFailure failure, IEnumerable<ModSelection> selections)
    {
        var mods = selections.ToList();
        var owner = failure.Owner(mods.Select(s => (s.Module.Id, s.Module.Info.SubModules.Select(x => x.DLLName ?? ""))));
        var mod = mods.FirstOrDefault(s => s.Module.Id.Equals(owner, StringComparison.OrdinalIgnoreCase));
        return new ServerLoadFailure(failure, mod?.Module.Id, mod?.Module.Version,
            mod is { Role: ServerRole.Run or ServerRole.AsShipped } && !NeededOnServer(mod.Module.Id));
    }

    // The game's and Coop's own modules, ours, and the ones a TAOM world is made of: Client only is no way out for these.
    private static bool NeededOnServer(string id) =>
        ModderLords.Core.Modules.ModuleCatalog.IsServerPackageModule(id)
        || id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase)
        || LaunchSession.CompanionModules.Values.Contains(id, StringComparer.OrdinalIgnoreCase)
        || TaomLaunchPolicy.NeedsPreparation(id);

    /// <summary>What to tell the host. English, like the console and the exit codes it replaces.</summary>
    public string Describe()
    {
        var who = ModuleId is null ? $"The submodule '{Failure.SubModule}' ({Failure.Dll})" : $"{ModuleId} {ModuleVersion}".TrimEnd();
        var why = Failure.ExceptionType + (Failure.Message.Length > 0 ? ": " + Failure.Message : "");
        if (!why.EndsWith('.')) why += ".";
        return $"{who} failed while the server was loading mods, and that stopped it. {why} "
               + (SuggestClientOnly
                   ? $"If it only changes what players see (screens, camera, sounds), set its role to {RoleLabels.ClientOnly} on the Mods tab; otherwise update it or turn it off."
                   : "Update it, or turn it off if you can do without it.");
    }
}
