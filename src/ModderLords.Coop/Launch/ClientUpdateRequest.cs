using System.Text.Json;
using ModderLords.Core.Saves;

namespace ModderLords.Coop.Launch;

/// <summary>
/// The note the player's game leaves when Coop refuses its join over a module ModderLords installs
/// (ModderLords.CompatSync's JoinRefusalNotice), and what ModderLords does about it.
/// </summary>
public static class ClientUpdateRequest
{
    public sealed record Module(string Id, string Server, string? Client);
    public sealed record Note(int Pid, IReadOnlyList<Module> Modules);

    public enum Action
    {
        /// <summary>Nothing to do: the note names nothing, or the server's copy is not newer.</summary>
        None,
        /// <summary>The server runs an OLDER copy: only the host can fix it.</summary>
        ServerOlder,
        /// <summary>This ModderLords already carries the server's version: install it and restart the game.</summary>
        Reinstall,
        /// <summary>The server runs a newer copy than this ModderLords carries: update ModderLords, then restart the game.</summary>
        UpdateModderLords,
        /// <summary>The profile uses a version of its own (Profile.CompatVersions) and it is not the server's: a reinstall
        /// would start the same version again, so the player has to change the choice.</summary>
        ChosenVersion,
    }

    /// <summary>ModLogs\ModderLords.update-request-client.json, where the game writes it.</summary>
    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "Mount and Blade II Bannerlord", "Configs", "ModLogs", "ModderLords.update-request-client.json");

    /// <summary>The note for game <paramref name="pid"/>, or null when there is none for it (another game's, or unreadable).</summary>
    public static Note? TryRead(string path, int pid)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.GetProperty("pid").GetInt32() != pid) return null;
            var modules = root.GetProperty("modules").EnumerateArray()
                .Select(m => new Module(m.GetProperty("id").GetString()!, m.GetProperty("server").GetString() ?? "",
                    m.TryGetProperty("client", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null))
                .ToList();
            return new Note(pid, modules);
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// The versions to put in the player's profile so the join works: module to the server's version, or to null for the
    /// one that came with ModderLords. Null when that cannot fix it (a version this PC cannot get, or one the profile is
    /// on already), or when nothing has to be chosen; <see cref="Decide"/> then says what to do.
    /// </summary>
    /// <param name="canGet">Whether a version is a listed release that this ModderLords can use.</param>
    public static IReadOnlyDictionary<string, string?>? Switch(Note note, Func<string, string?> bundledVersion, Func<string, string?> chosenVersion,
        Func<string, string, bool> canGet)
    {
        var switches = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in note.Modules.Where(m => m.Client is null || !SaveHeaderReader.VersionsEqual(m.Server, m.Client)))
        {
            var chosen = chosenVersion(m.Id);
            if (chosen is not null && SaveHeaderReader.VersionsEqual(chosen, m.Server)) return null;
            // The game's own copy is brought up to the one ModderLords carries, never down to it.
            var bundled = SaveHeaderReader.VersionsEqual(bundledVersion(m.Id), m.Server)
                && (chosen is not null || m.Client is null || SaveHeaderReader.CompareVersions(m.Client, m.Server) < 0);
            if (!bundled && !canGet(m.Id, m.Server)) return null;
            switches[m.Id] = bundled ? null : m.Server;
        }
        return switches.Any(s => s.Value is not null || chosenVersion(s.Key) is not null) ? switches : null;
    }

    /// <summary>
    /// What to do, given the version of each module this ModderLords carries (null when it carries none). Any module
    /// the server has newer than this ModderLords means an update; else any it has newer than the game means a reinstall.
    /// </summary>
    /// <param name="chosenVersion">The version the profile chose for a module, null for the one ModderLords carries.</param>
    public static Action Decide(Note note, Func<string, string?> bundledVersion, Func<string, string?>? chosenVersion = null)
    {
        if (chosenVersion is not null && note.Modules.Any(m => chosenVersion(m.Id) is { } own && !SaveHeaderReader.VersionsEqual(own, m.Server)))
            return Action.ChosenVersion;
        var action = Action.None;
        foreach (var m in note.Modules)
        {
            if (m.Client is not null && SaveHeaderReader.CompareVersions(m.Server, m.Client) < 0)
            {
                if (action == Action.None) action = Action.ServerOlder;
                continue;
            }
            var bundled = bundledVersion(m.Id);
            if (bundled is null || SaveHeaderReader.CompareVersions(bundled, m.Server) < 0) return Action.UpdateModderLords;
            action = Action.Reinstall;
        }
        return action;
    }
}
