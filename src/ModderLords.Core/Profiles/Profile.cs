using System.Text.Json;
using System.Text.Json.Serialization;
using ModderLords.Core.Launch;
using ModderLords.Core.Overlay;

namespace ModderLords.Core.Profiles;

/// <summary>Who may see a hosted server in the Steam listing. Stored in the profile, so it lives here rather
/// than with the launch code that consumes it.</summary>
public enum ServerVisibility { Public, FriendsOnly, None }

/// <summary>One community mod in a profile. SourcePath pins a specific copy; null = pick the best match by id.</summary>
public sealed class ProfileMod
{
    public string Id { get; set; } = "";
    public ServerRole Role { get; set; } = ServerRole.Run;
    public bool Enabled { get; set; } = true;
    public string? SourcePath { get; set; }
    public string? DownloadUrl { get; set; }
    /// <summary>Version seen when the profile was last synced/launched; used for drift warnings.</summary>
    public string? LastVersion { get; set; }
    /// <summary>Layer 1: run this mod's behaviours on the server only; clients skip them (needs ModderLords.Compat on both sides).</summary>
    public bool ServerAuthoritative { get; set; }
    /// <summary>
    /// Behaviour type names (from the scan) that stay client-side even when ServerAuthoritative is on; e.g. a mod's
    /// UI behaviour. Everything the scan finds and is not listed here is gated on clients.
    /// </summary>
    public List<string> ClientSideBehaviors { get; set; } = new();
    /// <summary>
    /// With settings sync on: whether players' games are given this mod's settings (MCM and its own settings classes)
    /// from the host. Null, the default, is locked to the host, as it always was; false lets each player keep their own.
    /// </summary>
    public bool? LockSettingsToHost { get; set; }
    /// <summary>
    /// Top-level folders of this mod the dedicated server is not shown (see <see cref="ServerFolderExclusions"/>).
    /// Three states, and the difference matters: null is "no opinion", so the compat record's list applies; an empty
    /// list is "leave nothing out", which overrules a record that says otherwise; anything else replaces the record's
    /// list. Opt-in per mod because nothing here is proven: a host suspected RuntimeDataCache (and earlier
    /// AssetSources, EmAssetPackages, SceneEditData) of hanging the server, and that is still only a suspicion.
    /// </summary>
    public List<string>? ServerExcludedFolders { get; set; }
    /// <summary>
    /// Top-level folders of this mod that only the dedicated server uses: a game started through ModderLords is not
    /// shown them (see <see cref="Launch.ClientFolderExclusions"/>). The same three states as the list above: null
    /// follows the compat record, an empty list is "none" whatever the record says. It travels with the
    /// profile because the person who receives it may play rather than host. A game started from Steam or the
    /// TaleWorlds launcher never passes through here and sees the whole mod.
    /// </summary>
    public List<string>? ClientExcludedFolders { get; set; }
}

public sealed class ServerSettings
{
    /// <summary>The port Coop's server listens on when nothing else is asked for.</summary>
    public const int CoopJoinPort = 4200;

    /// <summary>UDP port Coop clients join (server-config.json "port"). <see cref="JoinPortInUse"/> is the one the server opens.</summary>
    public int JoinPort { get; set; } = CoopJoinPort;
    /// <summary>
    /// True when the server cannot use <see cref="JoinPort"/> and stays on Coop's own. Coop reads the port from
    /// server-config.json only when the save is not named on its command line, and started that way it leaves the
    /// other command line settings alone (seen with the password, Coop v0.1.9). The file has no Steam visibility, so a
    /// server meant for friends or hidden could be listed for everyone: the visibility wins over the port.
    /// </summary>
    [JsonIgnore] public bool VisibilityHoldsJoinPort =>
        JoinPort != CoopJoinPort && Steam && Visibility != ServerVisibility.Public && string.IsNullOrEmpty(RemoteHost);
    /// <summary>The UDP port the server really listens on, for everything that repeats or checks it.</summary>
    [JsonIgnore] public int JoinPortInUse => VisibilityHoldsJoinPort ? CoopJoinPort : JoinPort;
    public int EnginePort { get; set; } = 7210;
    public string Region { get; set; } = "EU";
    public string Password { get; set; } = "";
    /// <summary>
    /// The name players see for the server in Coop's server browser. Coop has no setting for it and shows the Steam
    /// name of the account logged in on the server machine; the server guards module swaps that name. Empty = the Steam name.
    /// </summary>
    public string ServerName { get; set; } = "";
    public bool Steam { get; set; } = true;
    public int AutosaveMinutes { get; set; } = 5;
    public bool LogFile { get; set; } = true;
    public ServerVisibility Visibility { get; set; } = ServerVisibility.Public;
    /// <summary>
    /// Where the server runs: null for this PC, or the name of a Linux machine in remote\hosts.json
    /// (ModderLords.Remote). A Linux server keeps running when ModderLords closes, and players join it by address.
    /// </summary>
    public string? RemoteHost { get; set; }
    // Diagnostics only, and deliberately NOT persisted: JsonIgnore means these are always off when the
    // app opens, whatever a profile file happens to contain. With one of these on the engine prints
    // hundreds of thousands of lines a second, so a trace switch that survived a restart — silently, in a
    // file nobody reads — would be a footgun. Tick one, launch, diagnose, and it is gone next session.
    [JsonIgnore] public bool TraceTick { get; set; }
    [JsonIgnore] public bool TracePublish { get; set; }
    [JsonIgnore] public bool TraceBandits { get; set; }
}

/// <summary>A named mod set + order + server settings. Stored as JSON under %LOCALAPPDATA%\ModderLords\profiles.</summary>
public sealed class Profile
{
    public int SchemaVersion { get; set; } = 1;
    public string Name { get; set; } = "default";
    /// <summary>The group the Profiles window shows it under (docs/PROFILE-MANAGER.md, decision 4); empty = Ungrouped.</summary>
    public string Group { get; set; } = "";
    /// <summary>Shown first in the profile button's quick-switch menu and in the Pinned group.</summary>
    public bool Pinned { get; set; }
    /// <summary>
    /// Set on the profile file written when a verified profile is used (docs/PROFILE-MANAGER.md, decision 9): the id
    /// of its entry in verified-profiles.json. Its mods stay as verified; saving a change to them asks for a copy of
    /// the user's own instead.
    /// </summary>
    public string? VerifiedId { get; set; }
    /// <summary>For the profile of a Live Server (<see cref="LiveServers"/>): the server's revision it was made or updated for.</summary>
    public int? LiveRevision { get; set; }
    public string? DedicatedServerRoot { get; set; }
    public string? GameRoot { get; set; }
    public List<string> CustomModRoots { get; set; } = new();
    public List<ProfileMod> Mods { get; set; } = new();
    public string SaveName { get; set; } = "";
    /// <summary>Load the launcher's own DedicatedServer.ModderLordsCompat module (headless guards) on the server.</summary>
    public bool CompatGuards { get; set; } = true;
    /// <summary>Also load the shared ModderLords.Compat module (settings sync). Players must install it too; it is part of the
    /// handshake. On in a new profile; a saved one keeps what it says, since every save writes this.</summary>
    public bool SettingsSync { get; set; } = true;
    /// <summary>
    /// Compat modules this profile uses in a version of their own (docs/LIVE-SERVERS.md), by module id: "v0.1.71", or "newest".
    /// Null, or a module not named, is the copy that came with ModderLords. Read with <see cref="CompatVersionOf"/>.
    /// </summary>
    public Dictionary<string, string>? CompatVersions { get; set; }
    /// <summary>
    /// An extra folder (e.g. a shared drive) that also gets a copy of the client ModderLords.Compat module whenever the
    /// launcher installs or checks the one in Modules. Empty = none.
    /// </summary>
    public string CompatExportFolder { get; set; } = "";
    /// <summary>Only shipped, fingerprint-matched and validated operation contracts may activate automatically.</summary>
    public bool AutomaticCompatibility { get; set; } = true;
    /// <summary>
    /// Skip the confirmation when Launch client brings this PC's LauncherData.xml in line with the server. Set by
    /// ticking "don't ask again" in that dialog; warnings the sync cannot fix are still reported either way.
    /// </summary>
    public bool AutoSyncLauncherData { get; set; }
    /// <summary>
    /// Restart the server this many hours after it starts serving; 0 = never. The Host tab stops it (which saves the
    /// campaign), waits for it to exit, and launches the same profile again.
    /// </summary>
    public int AutoRestartHours { get; set; }
    /// <summary>
    /// Hold the server at Pause while a player is joining (from connecting until they reach the campaign map), then go
    /// back to the speed it ran at. The Host tab sends Coop's time command; see ServerTime.
    /// </summary>
    public bool PauseOnJoin { get; set; }
    /// <summary>
    /// Set when a shared mod list was imported into the Bannerlord launcher while some of its mods were not installed.
    /// LauncherData.xml cannot hold a mod that is not on disk, so this profile remembers the rest of the list and the
    /// app offers to apply it again once they appear, rather than making the player import the file a second time.
    /// </summary>
    public bool PendingLauncherApply { get; set; }
    /// <summary>
    /// Take the mod order in <see cref="Mods"/> exactly as written, instead of moving mods to satisfy the ordering
    /// their manifests declare.
    ///
    /// The computed order is a suggestion built from metadata, and metadata is sometimes wrong: TAOM_Map ships
    /// <c>&lt;DependedModuleMetadata id="TAOM" order="LoadBeforeThis"/&gt;</c>, which contradicts the load order
    /// TAOM's own authors publish. No amount of dependency logic covers every such case, so the user has to be able
    /// to win. Conflicts are still computed and still reported — this changes who decides, not what is said.
    /// </summary>
    public bool ManualLoadOrder { get; set; }
    /// <summary>
    /// Seconds of no loading progress before the launch console says so; 0 turns the warning off entirely. Null uses
    /// <see cref="Logs.LoadStallDetector.DefaultThreshold"/>. Per profile because how long is "too long" is a fact
    /// about the mods, not about the launcher: TAOM's authors put its load at up to two hours.
    /// </summary>
    public int? StallWarningSeconds { get; set; }

    /// <summary>
    /// When a save has to be <i>created</i>, run the engine once with this profile's mods loaded and generate the
    /// campaign, instead of copying the pre-baked vanilla template.
    ///
    /// It only ever applies to creation. A save that already exists is loaded untouched — generating over someone's
    /// campaign is not a thing a tick box should be able to do.
    ///
    /// Off by default because generation costs a full extra engine run (up to the 15-minute budget in
    /// <c>LaunchSession.DefaultCreateWorldTimeoutSeconds</c>), so it stays a deliberate choice. With it off and mods
    /// enabled, the launch says out loud that the world it made is a vanilla one — which is the failure this exists
    /// for: <c>default_new_game.sav</c> lists Native;SandBoxCore;Sandbox;Coop and nothing else, so a modded server
    /// that bootstraps from it silently serves a world its mods were never part of.
    /// </summary>
    public bool GenerateWorldWithActiveMods { get; set; }

    public ServerSettings Server { get; set; } = new();

    /// <summary>
    /// Official modules to load when this profile launches the player's own game. The default is the set the game
    /// ships selected for single player; BirthAndDeath, FastMode and Multiplayer are off, as they are in a stock
    /// LauncherData.xml. Ordering is not taken from here — the sorter places them.
    /// </summary>
    public List<string> ClientOfficialModules { get; set; } = new() { "Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle" };

    /// <summary>The version this profile uses of a compat module, or null for the one that came with ModderLords.</summary>
    public string? CompatVersionOf(string module) =>
        CompatVersions?.FirstOrDefault(v => v.Key.Equals(module, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } version ? version : null;

    /// <summary>Chooses a version of a compat module; null goes back to the one that came with ModderLords.</summary>
    public void UseCompatVersion(string module, string? version)
    {
        var others = (CompatVersions ?? []).Where(v => !v.Key.Equals(module, StringComparison.OrdinalIgnoreCase)).ToDictionary(v => v.Key, v => v.Value);
        if (version is { Length: > 0 }) others[module] = version;
        CompatVersions = others.Count == 0 ? null : others;
    }

    [JsonIgnore] public IEnumerable<ProfileMod> EnabledMods => Mods.Where(m => m.Enabled);

    /// <summary>Role for a mod not yet in a profile: from the compat database, falling back to the pre-DB table (frameworks = DependencyOnly).</summary>
    public static ServerRole DefaultRoleFor(string id) => Compat.CompatDb.Current.DefaultRoleFor(id);
}

public static class ProfileStore
{
    public static Profile Snapshot(Profile profile)
    {
        var copy = JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(profile, Json), Json)!;
        copy.Server.TraceTick = profile.Server.TraceTick;
        copy.Server.TracePublish = profile.Server.TracePublish;
        copy.Server.TraceBandits = profile.Server.TraceBandits;
        return copy;
    }

    /// <summary>Merge observed versions without reverting edits made while a launch was preparing.</summary>
    public static void MergeLastVersions(Profile destination, Profile launched)
    {
        foreach (var mod in destination.Mods)
        {
            var observed = launched.Mods.FirstOrDefault(m => m.Id.Equals(mod.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(m.SourcePath, mod.SourcePath, StringComparison.OrdinalIgnoreCase));
            if (observed is not null) mod.LastVersion = observed.LastVersion;
        }
    }
    /// <summary>
    /// ModderLords' data folder, <c>%LOCALAPPDATA%\ModderLords</c>. Everything the app keeps (profiles, the profile
    /// index, ui-state.json, overlays, test worlds, logs) is found from here.
    /// </summary>
    public static string RootDir => RootDirOverride
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModderLords");

    /// <summary>Tests only: a data folder of their own, so a test run never touches the user's real profiles.</summary>
    internal static string? RootDirOverride { get; set; }
    public static string ProfilesDir => Path.Combine(RootDir, "profiles");
    public static string OverlayDirFor(string profileName) => Path.Combine(RootDir, "overlay", Safe(profileName));
    /// <summary>Where the private server views live, one per dedicated server folder (see ServerView).</summary>
    public static string ServerViewsDir => Path.Combine(RootDir, "server-view");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string PathFor(string name) => Path.Combine(ProfilesDir, Safe(name) + ".json");

    public static IReadOnlyList<string> List()
    {
        if (!Directory.Exists(ProfilesDir)) return Array.Empty<string>();
        return ListIn(ProfilesDir);
    }

    public static IReadOnlyList<string> ListIn(string directory) => Directory.EnumerateFiles(directory, "*.json")
        .Where(p => !p.EndsWith(".settings.json", StringComparison.OrdinalIgnoreCase))
        .Select(p => Path.GetFileNameWithoutExtension(p)).OrderBy(n => n).ToList();

    public static Profile? Load(string name)
    {
        var p = PathFor(name);
        if (!File.Exists(p)) return null;
        return JsonSerializer.Deserialize<Profile>(File.ReadAllText(p), Json);
    }

    /// <summary>
    /// <see cref="Load"/> for callers that must carry on when a profile cannot be read. A profile saved by a newer
    /// ModderLords can hold a value this one does not know, and one such file must not stop the app from starting:
    /// the update that could read it is offered only once the window is up. Null with no problem means there is no
    /// such profile. Null with a problem means the file is there and must be left alone, never saved over.
    /// </summary>
    public static Profile? TryLoad(string name, out string? problem) => TryLoadFile(PathFor(name), name, out problem);

    public static Profile? TryLoadFile(string path, string name, out string? problem)
    {
        problem = null;
        if (!File.Exists(path)) return null;
        try
        {
            if (JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), Json) is { } profile) return profile;
            problem = Unreadable(name, "the file is empty");
        }
        catch (JsonException ex) { problem = Unreadable(name, Detail(ex)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = Unreadable(name, ex.Message); }
        return null;
    }

    private static string Unreadable(string name, string detail) =>
        $"Profile “{name}” cannot be opened by this version of ModderLords. It was probably saved by a newer one: update ModderLords to open it. The profile has not been changed. ({detail})";

    /// <summary>Where in the file it went wrong, without the .NET type names around it.</summary>
    private static string Detail(JsonException ex) =>
        string.IsNullOrEmpty(ex.Path) ? $"line {ex.LineNumber + 1}" : $"{ex.Path}, line {ex.LineNumber + 1}";

    /// <param name="by">Filled in by the compiler: the change log names the code that saved.</param>
    public static void Save(Profile profile, [System.Runtime.CompilerServices.CallerMemberName] string by = "")
    {
        Directory.CreateDirectory(ProfilesDir);
        var p = PathFor(profile.Name);
        var tmp = p + ".tmp";
        var json = JsonSerializer.Serialize(profile, Json);
        string? before = null;
        try { if (File.Exists(p)) before = File.ReadAllText(p); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        File.WriteAllText(tmp, json);
        File.Move(tmp, p, overwrite: true);
        ProfileChangeLog.Saved(profile, p, before, json, by);
    }

    /// <summary>Host overrides for this profile's mod settings. Written by the coop side, but the profile folder's
    /// layout is owned here, so deleting a profile can take its sidecars with it without reaching across.</summary>
    public static string SettingsOverridesPath(string profileName) => Path.Combine(ProfilesDir, Safe(profileName) + ".settings.json");

    /// <summary>Cached descriptions of a profile's mod settings, so the editor can open offline.</summary>
    public static string SettingsCachePath(string profileName) => Path.Combine(RootDir, "cache", Safe(profileName) + ".settings-cache.json");

    /// <summary>Where deleted profiles go: <c>deleted-profiles\&lt;name&gt;-&lt;time&gt;\</c>, so a delete can be undone by hand.</summary>
    public static string DeletedDir => Path.Combine(RootDir, "deleted-profiles");

    /// <summary>
    /// Takes the profile and its sidecars out of the profiles folder. They are moved to <see cref="DeletedDir"/>, not
    /// erased: a profile is the user's own work (docs/PROFILE-MANAGER.md, decision 11). Returns where they went, or
    /// null when there was nothing to move. <paramref name="keepCopy"/> false erases them (tests cleaning up after themselves).
    /// </summary>
    public static string? Delete(string name, bool keepCopy = true)
    {
        var files = new[] { PathFor(name), SettingsOverridesPath(name), SettingsCachePath(name) }.Where(File.Exists).ToList();
        if (files.Count == 0) return null;
        if (!keepCopy)
        {
            foreach (var file in files) File.Delete(file);
            return null;
        }
        var target = Path.Combine(DeletedDir, $"{Safe(name)}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(target);
        foreach (var file in files) File.Move(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        ProfileIndexStore.Forget(name);
        return target;
    }

    /// <summary>A deleted profile waiting in <see cref="DeletedDir"/>: its folder, its name, and when it was deleted.</summary>
    public sealed record DeletedProfile(string Folder, string Name, DateTime DeletedAt);

    /// <summary>The profiles in <see cref="DeletedDir"/>, newest first. A folder without a readable profile is skipped.</summary>
    public static IReadOnlyList<DeletedProfile> ListDeleted()
    {
        if (!Directory.Exists(DeletedDir)) return [];
        var list = new List<DeletedProfile>();
        foreach (var folder in Directory.EnumerateDirectories(DeletedDir))
        {
            var file = Directory.EnumerateFiles(folder, "*.json").FirstOrDefault(f => !f.EndsWith(".settings.json", StringComparison.OrdinalIgnoreCase)
                && !f.EndsWith(".settings-cache.json", StringComparison.OrdinalIgnoreCase));
            if (file is null) continue;
            if (TryLoadFile(file, Path.GetFileNameWithoutExtension(file), out _) is { } profile)
                list.Add(new DeletedProfile(folder, profile.Name, Directory.GetCreationTime(folder)));
        }
        return list.OrderByDescending(d => d.DeletedAt).ToList();
    }

    /// <summary>
    /// Puts a deleted profile back where it was, with its sidecars, and returns its name. Refused (with the reason) when
    /// a profile of that name exists again: rename that one first.
    /// </summary>
    public static string Restore(string deletedFolder)
    {
        var deleted = ListDeleted().FirstOrDefault(d => PathsMatch(d.Folder, deletedFolder))
            ?? throw new InvalidOperationException("That deleted profile is no longer there.");
        if (Exists(deleted.Name)) throw new InvalidOperationException($"A profile called “{deleted.Name}” exists again. Rename it first, then restore this one.");
        foreach (var (from, to) in new[]
                 {
                     (Path.Combine(deletedFolder, Path.GetFileName(PathFor(deleted.Name))), PathFor(deleted.Name)),
                     (Path.Combine(deletedFolder, Path.GetFileName(SettingsOverridesPath(deleted.Name))), SettingsOverridesPath(deleted.Name)),
                     (Path.Combine(deletedFolder, Path.GetFileName(SettingsCachePath(deleted.Name))), SettingsCachePath(deleted.Name)),
                 })
        {
            if (!File.Exists(from)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
        }
        if (!Directory.EnumerateFileSystemEntries(deletedFolder).Any()) Directory.Delete(deletedFolder);
        ProfileChangeLog.Did(deleted.Name, "restore a deleted profile");
        return deleted.Name;
    }

    /// <summary>
    /// Changes only a profile's place in the Profiles window (its group, its pin) on disk, leaving the rest of the file
    /// as saved: the one open in the app may have unsaved mod edits that this must neither save nor lose.
    /// </summary>
    public static void UpdatePlacement(string name, string? group = null, bool? pinned = null)
    {
        var profile = Load(name) ?? throw new FileNotFoundException("no profile " + name);
        if (group is not null) profile.Group = group;
        if (pinned is { } pin) profile.Pinned = pin;
        Save(profile);
    }

    /// <summary>A copy of <paramref name="name"/> under <paramref name="newName"/>, unpinned, in the same group.</summary>
    public static Profile Duplicate(string name, string newName)
    {
        var copy = Load(name) ?? throw new FileNotFoundException("no profile " + name);
        copy.Name = newName;
        copy.Pinned = false;
        Save(copy);
        ProfileChangeLog.Did(newName, "copy a profile", "from " + Support.LaunchHistory.Code(name));
        return copy;
    }

    /// <summary>Whether a profile of this name already exists on disk, compared the way the file system compares it.</summary>
    public static bool Exists(string name) => File.Exists(PathFor(name));

    /// <summary>
    /// Why a name cannot be used, or null when it can. Names become file names, so the rules are the file system's:
    /// something has to be left after the invalid characters are stripped, and it must not collide with a profile
    /// that already exists. <paramref name="currentName"/> exempts a rename that only changes capitalisation.
    /// </summary>
    public static string? NameProblem(string? name, string? currentName = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Enter a name.";
        if (name.Trim().Length > 64) return "That name is too long (64 characters at most).";
        // Refuse anything Safe() would rewrite rather than quietly renaming it. Accepting them would let the name on
        // screen differ from the name on disk, and would let two different names ("a/b" and "a\b") collide on one
        // file. Safe() stays as the guard for names that reach the store by other routes.
        var trimmed = name.Trim();
        var bad = trimmed.Where(c => Path.GetInvalidFileNameChars().Contains(c)).Distinct().ToArray();
        if (bad.Length > 0) return "A profile name cannot contain " + string.Join(" ", bad.Select(c => char.IsControl(c) ? "control characters" : c.ToString()).Distinct()) + ".";
        var safe = Safe(name);
        if (currentName is not null && Safe(currentName).Equals(safe, StringComparison.OrdinalIgnoreCase)) return null;
        return Exists(name) ? $"A profile called “{safe}” already exists." : null;
    }

    /// <summary>
    /// Renames a profile and everything named after it: the settings overrides, the settings cache and the overlay
    /// folder. Junctions inside the overlay survive the move, because moving a directory keeps its reparse points.
    /// Never call this while the profile is hosting — the running server holds paths under the old overlay folder.
    /// </summary>
    public static void Rename(string oldName, string newName)
    {
        if (NameProblem(newName, oldName) is { } problem) throw new InvalidOperationException(problem);
        var profile = Load(oldName) ?? throw new InvalidOperationException($"No profile called “{oldName}”.");

        // Write the new profile first: if anything below fails, the profile still exists under one name or the other,
        // never neither.
        profile.Name = newName.Trim();
        Save(profile);

        foreach (var (from, to) in new[]
                 {
                     (SettingsOverridesPath(oldName), SettingsOverridesPath(newName)),
                     (SettingsCachePath(oldName), SettingsCachePath(newName)),
                 })
        {
            if (!File.Exists(from) || PathsMatch(from, to)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to, overwrite: true);
        }

        var overlayFrom = OverlayDirFor(oldName);
        var overlayTo = OverlayDirFor(newName);
        if (Directory.Exists(overlayFrom) && !PathsMatch(overlayFrom, overlayTo) && !Directory.Exists(overlayTo))
            Directory.Move(overlayFrom, overlayTo);

        var old = PathFor(oldName);
        if (!PathsMatch(old, PathFor(newName)) && File.Exists(old)) File.Delete(old);
        ProfileIndexStore.Renamed(oldName, newName.Trim());
    }

    private static bool PathsMatch(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    public static string Safe(string name)
    {
        var chars = name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray();
        var s = new string(chars).Trim();
        return s.Length == 0 ? "default" : s;
    }
}
