using ModderLords.Core.Saves;

namespace ModderLords.Coop.Launch;

/// <summary>
/// Compares a save's War Sails (module NavalDLC in its header) with the server's <c>modOptions.warSails</c>. When they
/// disagree, Coop stops the server with exit code 9 after a long start; checked before launching instead.
/// </summary>
public static class SaveWarSailsCheck
{
    public const string WarSailsModuleId = "NavalDLC";

    public enum Verdict
    {
        /// <summary>No save to compare, or the save and the setting agree.</summary>
        Match,
        /// <summary>The save was made with War Sails and the setting is off.</summary>
        TurnOn,
        /// <summary>The save was made without War Sails and the setting is on.</summary>
        TurnOff,
        /// <summary>The save was made with War Sails and this Coop build cannot run it (exit code 10 if turned on).</summary>
        BuildCannotRun,
    }

    public static bool SaveHasWarSails(SaveHeader save) =>
        save.ModuleIds.Any(id => id.Equals(WarSailsModuleId, StringComparison.OrdinalIgnoreCase));

    public static Verdict Compare(SaveHeader? save, bool serverWarSailsOn, bool buildCanRunWarSails)
    {
        if (save is null) return Verdict.Match;
        var saveOn = SaveHasWarSails(save);
        if (saveOn == serverWarSailsOn) return Verdict.Match;
        if (saveOn) return buildCanRunWarSails ? Verdict.TurnOn : Verdict.BuildCannotRun;
        return Verdict.TurnOff;
    }

    /// <summary>
    /// Whether this server package can run War Sails: it ships the NavalDLC module and its mod-config template has the
    /// <c>modOptions.warSails</c> switch. Packages without either stop with exit code 10 when War Sails is turned on.
    /// Only the package is read, never the CoopData copy: that copy is made once and kept across Coop updates, so one
    /// made by an older Coop has no switch even when the package now has it (<see cref="Config.ModConfig.AddMissing"/>).
    /// </summary>
    public static bool BuildCanRun(ServerPaths paths)
    {
        if (!Directory.Exists(Path.Combine(paths.StockModulesRoot, WarSailsModuleId))) return false;
        var file = Config.ModConfig.TemplatePath(paths);
        if (file is null) return false;
        try { return File.ReadAllText(file).Contains("warSails", StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
