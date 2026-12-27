using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModderLords.Core.Compat;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Saves;
using ModderLords.Core.Updates;

namespace ModderLords.Core.Profiles;

/// <summary>live-servers.json (docs/LIVE-SERVERS.md).</summary>
public sealed class LiveServersFile
{
    public int SchemaVersion { get; set; } = 1;
    public List<LiveServer> Servers { get; set; } = [];
}

/// <summary>
/// A test server anyone can join from the app: a verified profile with an address and a revision. The profile made for
/// it is compared, fetched and kept unchanged by the same code. <see cref="VerifiedProfile.Id"/> is the file's id behind
/// <see cref="LiveServers.IdPrefix"/> once parsed, so it never meets a verified profile's.
/// </summary>
public sealed class LiveServer : VerifiedProfile
{
    /// <summary>What a player types under Direct IP: a host name or IPv4 address, with a port when it is not Coop's own.</summary>
    public string Address { get; set; } = "";
    /// <summary>The server asks for a password. The password itself is never in the file.</summary>
    public bool Password { get; set; }
    /// <summary>The world has War Sails: every player needs the DLC, switched on.</summary>
    public bool WarSails { get; set; }
    /// <summary>When the world was last started afresh, yyyy-MM-dd.</summary>
    public string? WorldStarted { get; set; }
    /// <summary>Goes up by one at each change to the server.</summary>
    public int Revision { get; set; }
    public string? RevisionDate { get; set; }
    /// <summary>What this revision changed, one line each.</summary>
    public List<string> Changes { get; set; } = [];
    /// <summary>What to try, one line each.</summary>
    public List<string> TryThis { get; set; } = [];
}

/// <summary>How a Live Server stands on this PC.</summary>
public enum LiveServerState
{
    /// <summary>No profile for it here yet.</summary>
    NotSetUp,
    /// <summary>The server moved on since the profile was made, or something it needs is gone from this PC.</summary>
    UpdateNeeded,
    /// <summary>Only that Steam already serves a newer version of a mod than the server runs. Nothing for the player to do.</summary>
    Ahead,
    /// <summary>A compat module this ModderLords cannot get: it has to be updated first.</summary>
    NeedsNewerModderLords,
    Ready,
}

/// <param name="Profile">The profile made for the server, or null.</param>
/// <param name="NoWarSails">The server needs War Sails and this PC does not have it.</param>
public sealed record LiveServerCheck(LiveServer Server, IReadOnlyList<VerifiedModCheck> Mods, Profile? Profile, bool NoWarSails)
{
    public IReadOnlyList<VerifiedModCheck> Ahead { get; } = Mods.Where(LiveServers.IsAhead).ToList();
    /// <summary>What has to be got before joining.</summary>
    public IReadOnlyList<VerifiedModCheck> ToGet { get; } = Mods.Where(c => c.State != VerifiedModState.Match && !LiveServers.IsAhead(c)).ToList();
    public IReadOnlyList<VerifiedModCheck> CannotGet => ToGet.Where(c => LiveServers.IsCompatModule(c.Mod.Id) && c.Fetch == VerifiedFetch.None).ToList();

    public LiveServerState State =>
        CannotGet.Count > 0 ? LiveServerState.NeedsNewerModderLords
        : Profile is null ? LiveServerState.NotSetUp
        : ToGet.Count > 0 || NoWarSails || !LiveServers.IsUpToDate(Server, Profile, Mods) ? LiveServerState.UpdateNeeded
        : Ahead.Count > 0 ? LiveServerState.Ahead
        : LiveServerState.Ready;
}

public static class LiveServers
{
    public const string BundledFileName = "live-servers.json";
    public const int SupportedSchema = 1;
    public const string IdPrefix = "live:";
    /// <summary>The group the Profiles window shows their profiles under.</summary>
    public const string Group = "Live Servers";
    /// <summary>A path to a list read instead of the bundled and downloaded ones, to join a server before it is listed.</summary>
    public const string FileEnvVar = "MODDERLORDS_LIVE_SERVERS";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>In the release's data\ folder beside the compat database; next to the exe in a dev build.</summary>
    public static string BundledPath
    {
        get
        {
            var inData = Path.Combine(AppContext.BaseDirectory, CompatDb.DataFolder, BundledFileName);
            return File.Exists(inData) ? inData : Path.Combine(AppContext.BaseDirectory, BundledFileName);
        }
    }

    /// <summary>Test seam: the list Current returns instead of the files.</summary>
    internal static LiveServersFile? Override { get; set; }

    /// <summary>The list is a file named by <see cref="FileEnvVar"/>, or a test's: there is nothing to download.</summary>
    public static bool IsLocal => Override is not null || Environment.GetEnvironmentVariable(FileEnvVar) is { Length: > 0 };

    /// <summary>The list in use, read afresh each time. Never throws: a file that cannot be read lists nothing.</summary>
    public static IReadOnlyList<LiveServer> Current
    {
        get
        {
            if (Override is { } set) return set.Servers;
            if (Environment.GetEnvironmentVariable(FileEnvVar) is { Length: > 0 } custom) return ReadFile(custom)?.Servers ?? [];
            var bundled = ReadFile(BundledPath);
            return (LiveServersRemote.Default.TryReadCache(bundled) ?? bundled)?.Servers ?? [];
        }
    }

    public static LiveServersFile? ReadFile(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : null; }
        catch (Exception) { return null; }
    }

    /// <summary>The server a profile was made for, or null when it is not on the list.</summary>
    public static LiveServer? For(Profile profile) => IsLive(profile) ? Current.FirstOrDefault(s => s.Id == profile.VerifiedId) : null;

    public static bool IsLive(Profile profile) => profile.VerifiedId?.StartsWith(IdPrefix, StringComparison.Ordinal) == true;

    /// <summary>
    /// Refuses a file this launcher cannot trust in full: what <see cref="VerifiedProfiles.Parse"/> refuses, plus an
    /// address or a date that is not one, a mod with nowhere to get it, and a compat module with a download of its own
    /// (compat-releases.json is the only thing that vouches for those).
    /// </summary>
    public static LiveServersFile Parse(string json)
    {
        var file = JsonSerializer.Deserialize<LiveServersFile>(json, Json) ?? throw new InvalidDataException("empty");
        if (file.SchemaVersion > SupportedSchema) throw new InvalidDataException($"schema {file.SchemaVersion} is newer than this ModderLords reads");
        file.Servers ??= [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in file.Servers)
        {
            if (!Regex.IsMatch(s.Id ?? "", "^[a-z0-9][a-z0-9-]{0,39}\\z")) throw new InvalidDataException($"\"{s.Id}\" is not a server id (small letters, digits and dashes)");
            if (!ids.Add(s.Id!)) throw new InvalidDataException($"two servers are called {s.Id}");
            if (string.IsNullOrWhiteSpace(s.Name) || ProfileStore.NameProblem(s.Name, currentName: s.Name) is not null) throw new InvalidDataException($"{s.Id}: \"{s.Name}\" cannot be a profile's name");
            if (!IsAddress(s.Address)) throw new InvalidDataException($"{s.Id}: \"{s.Address}\" is not an address");
            if (s.Revision < 1) throw new InvalidDataException($"{s.Id} has no revision");
            foreach (var date in new[] { s.WorldStarted, s.RevisionDate })
                if (date is not null && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new InvalidDataException($"{s.Id}: \"{date}\" is not a date (yyyy-MM-dd)");
            s.Mods ??= [];
            s.Verifications ??= [];
            s.Changes ??= [];
            s.TryThis ??= [];
            s.Description ??= "";
            var mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in s.Mods)
            {
                if (string.IsNullOrWhiteSpace(m.Id) || string.IsNullOrWhiteSpace(m.Version)) throw new InvalidDataException($"{s.Id}: a mod has no id or version");
                if (!mods.Add(m.Id)) throw new InvalidDataException($"{s.Id} lists {m.Id} twice");
                if (OfficialModules.IsGameModule(m.Id)) throw new InvalidDataException($"{s.Id}: {m.Id} is part of the game, not a mod");
                if (m.GitHub is { } gh) VerifiedProfiles.CheckRelease(s.Id!, m.Id, gh);
                if (m.Page is { } page && !IsNexusPage(page)) throw new InvalidDataException($"{s.Id}: {m.Id}'s page is not on nexusmods.com");
                var sources = m.GitHub is not null || m.WorkshopId is not null || m.Page is not null;
                if (IsCompatModule(m.Id) && sources) throw new InvalidDataException($"{s.Id}: {m.Id} takes only a version; its release is in {CompatReleases.BundledFileName}");
                if (!IsCompatModule(m.Id) && !sources) throw new InvalidDataException($"{s.Id} does not say where to get {m.Id}");
            }
            if (!s.Mods.Any(m => m.Id is "Coop" or "CoopNightly")) throw new InvalidDataException($"{s.Id} does not list Coop");
            s.Id = IdPrefix + s.Id;
        }
        return file;
    }

    private static bool IsAddress(string? address)
    {
        var m = Regex.Match(address ?? "", "^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?(:([0-9]{1,5}))?\\z");
        return m.Success && (!m.Groups[3].Success || int.Parse(m.Groups[3].Value) is > 0 and < 65536);
    }

    private static bool IsNexusPage(string page) => Uri.TryCreate(page, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.UserInfo.Length == 0 && u.Host is "www.nexusmods.com" or "nexusmods.com";

    public static bool IsCompatModule(string id) => CompatReleases.Modules.Contains(id, StringComparer.OrdinalIgnoreCase);

    // ---- comparing with what is installed ------------------------------------------------------------------------

    public static LiveServerCheck Check(LiveServer server, ModuleCatalog catalog, Profile? profile) => new(server,
        VerifiedProfiles.Compare(server, id => Copies(id, catalog)).Select(ByRelease).ToList(), profile, server.WarSails && !catalog.Modules.Any(m => m.Id.Equals("NavalDLC", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// A release the list pins is where a mod comes from, even with the Workshop at the same version: Steam gives out only
    /// its newest, which leaves players stuck when that moves ahead of the server. When several builds share the version,
    /// only the copy from that release will do.
    /// </summary>
    private static VerifiedModCheck ByRelease(VerifiedModCheck c) =>
        !c.Mod.NamesABuild ? c with { Fetch = c.Fetch == VerifiedFetch.Workshop && c.Mod.GitHub is not null ? VerifiedFetch.GitHub : c.Fetch }
        : DownloadedMods.FromRelease(c.Mod) is { } copy ? new(c.Mod, VerifiedModState.Match, copy.Version, copy, VerifiedFetch.None)
        : c with { State = c.State == VerifiedModState.Missing ? c.State : VerifiedModState.Different, Copy = null, Fetch = VerifiedFetch.GitHub };

    /// <summary>
    /// Every copy the player's game could load. A compat module comes from ModderLords or its releases only: the copy in
    /// the game's Modules folder is shared by every profile and moves on by itself.
    /// </summary>
    private static IEnumerable<DiscoveredModule> Copies(string id, ModuleCatalog catalog) => IsCompatModule(id)
        ? new[] { CompatReleaseStore.Bundled(id) }.OfType<DiscoveredModule>().Concat(CompatReleaseStore.Installed(id))
        : catalog.Candidates(id).Concat(DownloadedMods.Copies(id)).Where(m => m.HasClientBin || !m.HasServerBin);   // never a server's cut-down copy

    /// <summary>
    /// Newer here than on the server, and only the Workshop has it. Steam serves nothing but the newest version, so the
    /// player can only wait for the server.
    /// </summary>
    internal static bool IsAhead(VerifiedModCheck c) => c is { State: VerifiedModState.Different, Fetch: VerifiedFetch.Workshop, Installed: { } have }
        && have.Split(", ").All(v => SaveHeaderReader.CompareVersions(v, c.Mod.Version) > 0);

    /// <summary>Whether the profile still loads what the server runs, from the copies that are here now.</summary>
    internal static bool IsUpToDate(LiveServer server, Profile profile, IReadOnlyList<VerifiedModCheck> checks) =>
        profile.LiveRevision == server.Revision && VerifiedProfiles.SameMods(server, profile)
        && checks.All(c => c.Copy is not { } copy || (IsCompatModule(c.Mod.Id)
            ? SaveHeaderReader.VersionsEqual(profile.CompatVersionOf(c.Mod.Id) ?? CompatReleaseStore.Bundled(c.Mod.Id)?.Version, c.Mod.Version)
            : profile.Mods.First(m => m.Id.Equals(c.Mod.Id, StringComparison.OrdinalIgnoreCase)).SourcePath is { } pinned && Junction.PathsEqual(pinned, copy.FolderPath)));

    /// <summary>What a player's profile has to change to follow the server: a mod with no From is new, one with no To is gone.</summary>
    public static IReadOnlyList<(string Mod, string? From, string? To)> Differences(LiveServer server, Profile profile)
    {
        var had = profile.EnabledMods.ToList();
        return server.Mods
            .Select(m => (Mod: m, Had: had.FirstOrDefault(h => h.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase))))
            .Where(d => d.Had is null || !SaveHeaderReader.VersionsEqual(d.Had.LastVersion, d.Mod.Version)
                || (d.Mod.NamesABuild && !(d.Had.SourcePath is { } pinned && DownloadedMods.FromRelease(d.Mod) is { } copy && Junction.PathsEqual(pinned, copy.FolderPath))))
            .Select(d => (Mod: d.Mod.Id, From: d.Had is null ? null : d.Had.LastVersion ?? "", To: (string?)d.Mod.Label))
            .Concat(had.Where(h => !server.Mods.Any(m => m.Id.Equals(h.Id, StringComparison.OrdinalIgnoreCase))).Select(h => (h.Id, (string?)h.LastVersion ?? "", (string?)null)))
            .ToList();
    }

    // ---- the profile ---------------------------------------------------------------------------------------------

    /// <summary>
    /// <see cref="VerifiedProfiles.ToProfile"/>, with every mod pinned to the copy that was compared, the server's compat
    /// versions, and nothing of what <paramref name="setup"/> hosts: a first use must not take over the user's own server.
    /// </summary>
    public static Profile ToProfile(LiveServer server, string name, Profile setup, IReadOnlyList<VerifiedModCheck> checks)
    {
        var refresh = setup.VerifiedId == server.Id;
        var p = VerifiedProfiles.ToProfile(server, name, setup, checks);
        p.LiveRevision = server.Revision;
        p.CompatVersions = null;
        foreach (var (mod, check) in p.Mods.Zip(server.Mods, (mod, m) => (mod, checks.FirstOrDefault(c => c.Mod == m))))
        {
            mod.DownloadUrl ??= check?.Mod.Page;
            // A compat module goes by its version, not a folder: ModderLords' own copy moves on with every update.
            mod.SourcePath = IsCompatModule(mod.Id) ? null : check?.Copy?.FolderPath;
            if (check?.Copy is { } copy && IsCompatModule(mod.Id) && copy.FolderPath != CompatReleaseStore.Bundled(mod.Id)?.FolderPath)
                p.UseCompatVersion(mod.Id, copy.Version);
        }
        p.ClientOfficialModules = new Profile().ClientOfficialModules;
        if (server.WarSails) p.ClientOfficialModules.Add("NavalDLC");
        p.SettingsSync = server.Mods.Any(m => m.Id == "ModderLords.Compat");
        p.ManualLoadOrder = false;
        if (refresh) return p;
        p.Group = Group;
        p.Server = new ServerSettings();
        p.AutoRestartHours = 0;
        p.CompatExportFolder = "";
        return p;
    }

    /// <summary>The profile made for a server, or null.</summary>
    public static Profile? ProfileFor(LiveServer server) =>
        ProfileStore.List().Select(n => ProfileStore.TryLoad(n, out _)).FirstOrDefault(p => p?.VerifiedId == server.Id);
}

/// <summary>Picks up a newer live-servers.json, as <see cref="VerifiedProfilesRemote"/> does the verified profiles.</summary>
public sealed class LiveServersRemote : RemoteDataFile<LiveServersFile?, LiveServersFile>
{
    public const string CacheFileName = "live-servers.remote.json";
    public const string MetaFileName = "live-servers.remote.meta.json";
    public const int MaxBytes = 1024 * 1024;

    public static string Url => $"https://raw.githubusercontent.com/{UpdateChecker.Repository}/main/src/ModderLords.Core/{LiveServers.BundledFileName}";

    public LiveServersRemote(string directory, Version running, bool enabled = true)
        : base(directory, CacheFileName, MetaFileName, running, enabled) { }

    protected override string SourceUrl => Url;
    protected override int ByteLimit => MaxBytes;
    protected override string Agent => "ModderLords-live-servers";
    protected override LiveServersFile Check(byte[] bytes, LiveServersFile? bundled) => Validate(bytes, bundled);

    /// <summary>The same switches as the compat database: one choice, "use data newer than this release".</summary>
    public static LiveServersRemote Default => new(ProfileStore.RootDir, CompatReleases.Running,
        EnabledFor(Environment.GetEnvironmentVariable(CompatDbRemote.EnvVar)) && UiStateStore.Load().DownloadCompatDb);

    public LiveServersFile? TryReadCache(LiveServersFile? bundled) => ReadCache(bundled)?.Content;

    /// <summary>
    /// <see cref="LiveServers.Parse"/>, plus that no server went back a revision. An empty list is good: it is how the
    /// only server is taken down.
    /// </summary>
    internal static LiveServersFile Validate(byte[] bytes, LiveServersFile? bundled)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException($"larger than {MaxBytes / 1024} KB");
        var file = LiveServers.Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF'));
        foreach (var s in file.Servers)
            if (bundled?.Servers.FirstOrDefault(b => b.Id == s.Id) is { } shipped && s.Revision < shipped.Revision)
                throw new InvalidDataException($"{s.Name} is at revision {s.Revision}, where the bundled file has {shipped.Revision}");
        return file;
    }
}
