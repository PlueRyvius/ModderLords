using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;
using ModderLords.Core.Saves;
using ModderLords.Core.Updates;

namespace ModderLords.Core.Compat;

/// <summary>compat-releases.json: every release of a compat module on its own (docs/LIVE-SERVERS.md).</summary>
public sealed class CompatReleasesFile
{
    public int SchemaVersion { get; set; } = 1;
    public List<CompatRelease> Releases { get; set; } = [];
}

/// <summary>One version of one compat module, where it is downloaded from and which ModderLords it works with.</summary>
public sealed class CompatRelease
{
    public string Module { get; set; } = "";
    public string Version { get; set; } = "";
    public GitHubRelease GitHub { get; set; } = new();
    /// <summary>The oldest ModderLords it works with ("1.26.4"): the launcher and the module talk to each other.</summary>
    public string MinModderLords { get; set; } = "";
    /// <summary>The newest one, once a later ModderLords no longer works with it. Null while none is known.</summary>
    public string? MaxModderLords { get; set; }
    /// <summary>A test build: used only when its version is asked for, never as the newest.</summary>
    public bool Test { get; set; }
    /// <summary>Why it was pulled back; null while it is good. A withdrawn version is not downloaded any more.</summary>
    public string? Withdrawn { get; set; }
    /// <summary>The commit it was built from, so the packaging script can tell whether the code changed since.</summary>
    public string Commit { get; set; } = "";
    public string? Date { get; set; }
    public string? Notes { get; set; }

    /// <summary>Whether this ModderLords and the module work together.</summary>
    public bool Fits(Version app) =>
        SaveHeaderReader.CompareVersions(UpdateChecker.Format(app), MinModderLords) >= 0
        && (MaxModderLords is null || SaveHeaderReader.CompareVersions(UpdateChecker.Format(app), MaxModderLords) <= 0);

    /// <summary>Why it cannot be got for this ModderLords, or null when it can.</summary>
    public string? Problem(Version app) =>
        Withdrawn is { } why ? $"{Module} {Version} was withdrawn: {why}"
        : Fits(app) ? null
        : MaxModderLords is { } max && SaveHeaderReader.CompareVersions(UpdateChecker.Format(app), max) > 0
            ? $"{Module} {Version} works with ModderLords up to {max}; this is {UpdateChecker.Format(app)}"
            : $"{Module} {Version} needs ModderLords {MinModderLords} or newer; this is {UpdateChecker.Format(app)}";
}

/// <summary>
/// The index of compat releases: the bundled file, or a newer one from the default branch. It is the only thing that
/// vouches for a version, so nothing here accepts a release that is not in it.
/// </summary>
public static class CompatReleases
{
    public const string BundledFileName = "compat-releases.json";
    public const int SupportedSchema = 1;
    /// <summary>A repository of their own: the app updater reads ModderLords' latest release, which must stay an app release.</summary>
    public const string Repository = "PlueRyvius/ModderLords-Compat";
    /// <summary>A path to an index read instead of the bundled and downloaded ones, to try a release before it is listed.</summary>
    public const string IndexEnvVar = "MODDERLORDS_COMPAT_INDEX";

    /// <summary>The modules released on their own. The server guards are not one: they belong to the app that starts the server.</summary>
    public static readonly IReadOnlyList<string> Modules = ["ModderLords.Compat", "BellumCivile.CoopCompat", "BetterEconomy.CoopCompat"];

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

    /// <summary>The version of the ModderLords that is running.</summary>
    public static Version Running => typeof(CompatReleases).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>Test seam: the index Current returns instead of the files.</summary>
    internal static CompatReleasesFile? Override { get; set; }

    /// <summary>
    /// The index in use, read afresh each time: a launch asks once per chosen module, and a refresh or a withdrawal
    /// must not wait for a restart. Never throws: a file that cannot be read lists nothing.
    /// </summary>
    public static CompatReleasesFile Current
    {
        get
        {
            if (Override is { } set) return set;
            if (Environment.GetEnvironmentVariable(IndexEnvVar) is { Length: > 0 } custom)
            {
                try { return Parse(File.ReadAllText(custom)); }
                catch (Exception) { return new(); }
            }
            return Load(BundledPath, CompatReleasesRemote.Default);
        }
    }

    public static CompatReleasesFile? ReadBundled(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : null; }
        catch (Exception) { return null; }
    }

    public static CompatReleasesFile Load(string bundledPath, CompatReleasesRemote? remote)
    {
        var bundled = ReadBundled(bundledPath);
        return remote?.TryReadCache(bundled) ?? bundled ?? new();
    }

    /// <summary>
    /// Refuses a file this launcher cannot trust in full: a newer schema, a module that is not one of ours, the same
    /// version twice, a release from anywhere but <see cref="Repository"/>, or one without a SHA-256 pin.
    /// </summary>
    public static CompatReleasesFile Parse(string json)
    {
        var file = JsonSerializer.Deserialize<CompatReleasesFile>(json, Json) ?? throw new InvalidDataException("empty");
        if (file.SchemaVersion > SupportedSchema) throw new InvalidDataException($"schema {file.SchemaVersion} is newer than this ModderLords reads");
        file.Releases ??= [];
        for (var i = 0; i < file.Releases.Count; i++)
        {
            var r = file.Releases[i];
            if (!Modules.Contains(r.Module, StringComparer.Ordinal)) throw new InvalidDataException($"\"{r.Module}\" is not a module that is released on its own");
            if (!IsVersion(r.Version)) throw new InvalidDataException($"{r.Module}: \"{r.Version}\" is not a version");
            var name = $"{r.Module} {r.Version}";
            if (file.Releases.Take(i).Any(o => Same(o, r))) throw new InvalidDataException($"{name} is listed twice");
            if (r.GitHub is null) throw new InvalidDataException($"{name} has no release");
            if (!r.GitHub.Repo.Equals(Repository, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{name} downloads from {r.GitHub.Repo}, not {Repository}");
            VerifiedProfiles.CheckRelease(name, r.Module, r.GitHub);
            if (!IsVersion(r.MinModderLords) || (r.MaxModderLords is not null && !IsVersion(r.MaxModderLords)))
                throw new InvalidDataException($"{name} does not say which ModderLords it works with");
            if (r.Withdrawn is not null && string.IsNullOrWhiteSpace(r.Withdrawn)) throw new InvalidDataException($"{name} is withdrawn without a reason");
        }
        return file;
    }

    private static bool IsVersion(string? v) => v is not null && Version.TryParse(v.StartsWith('v') ? v[1..] : v, out _);

    internal static bool Same(CompatRelease a, CompatRelease b) => a.Module == b.Module && SaveHeaderReader.VersionsEqual(a.Version, b.Version);

    public static CompatRelease? Find(this CompatReleasesFile file, string module, string version) => file.Releases.FirstOrDefault(r =>
        r.Module.Equals(module, StringComparison.OrdinalIgnoreCase) && SaveHeaderReader.VersionsEqual(r.Version, version));

    /// <summary>The newest release this ModderLords can use that is neither a test build nor withdrawn.</summary>
    public static CompatRelease? Newest(this CompatReleasesFile file, string module, Version app) => file.Releases
        .Where(r => r.Module.Equals(module, StringComparison.OrdinalIgnoreCase) && !r.Test && r.Problem(app) is null)
        .Aggregate((CompatRelease?)null, (best, r) => best is null || SaveHeaderReader.CompareVersions(r.Version, best.Version) > 0 ? r : best);
}

/// <summary>Picks up a newer compat-releases.json between releases, as <see cref="VerifiedProfilesRemote"/> does the verified profiles.</summary>
public sealed class CompatReleasesRemote : RemoteDataFile<CompatReleasesFile?, CompatReleasesFile>
{
    public const string CacheFileName = "compat-releases.remote.json";
    public const string MetaFileName = "compat-releases.remote.meta.json";
    public const int MaxBytes = 1024 * 1024;

    public static string Url => $"https://raw.githubusercontent.com/{UpdateChecker.Repository}/main/src/ModderLords.Core/{CompatReleases.BundledFileName}";

    public CompatReleasesRemote(string directory, Version running, bool enabled = true)
        : base(directory, CacheFileName, MetaFileName, running, enabled) { }

    protected override string SourceUrl => Url;
    protected override int ByteLimit => MaxBytes;
    protected override string Agent => "ModderLords-compat-releases";
    protected override CompatReleasesFile Check(byte[] bytes, CompatReleasesFile? bundled) => Validate(bytes, bundled);

    /// <summary>The same switches as the compat database: one choice, "use data newer than this release".</summary>
    public static CompatReleasesRemote Default => new(ProfileStore.RootDir, CompatReleases.Running,
        EnabledFor(Environment.GetEnvironmentVariable(CompatDbRemote.EnvVar)) && UiStateStore.Load().DownloadCompatDb);

    public CompatReleasesFile? TryReadCache(CompatReleasesFile? bundled) => ReadCache(bundled)?.Content;

    /// <summary>
    /// <see cref="CompatReleases.Parse"/>, plus the file's own rule: a version, once listed, keeps its bytes, never
    /// disappears, and stays withdrawn once it is.
    /// </summary>
    internal static CompatReleasesFile Validate(byte[] bytes, CompatReleasesFile? bundled)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException($"larger than {MaxBytes / 1024} KB");
        var file = CompatReleases.Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF'));
        foreach (var shipped in bundled?.Releases ?? [])
        {
            var name = $"{shipped.Module} {shipped.Version}";
            var now = file.Releases.FirstOrDefault(r => CompatReleases.Same(r, shipped)) ?? throw new InvalidDataException($"{name} is no longer listed");
            if (!now.GitHub.Sha256.Equals(shipped.GitHub.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{name} is not the same file any more");
            if (shipped.Withdrawn is not null && now.Withdrawn is null) throw new InvalidDataException($"{name} is no longer withdrawn");
        }
        return file;
    }
}

/// <summary>
/// The compat releases on this PC, <c>compat-releases\&lt;Id&gt;\&lt;version&gt;\&lt;Id&gt;</c> in the data folder. Not
/// the mod store: that also holds folders the user dropped on the window, and those are not what the index vouches for.
/// Every game and server that uses a version shares its folder, so nothing is written into one after it is unpacked.
/// </summary>
public static class CompatReleaseStore
{
    public static string Root => Path.Combine(ProfileStore.RootDir, "compat-releases");

    /// <summary>The unpacked copy of a version, or null when it is not on this PC.</summary>
    public static DiscoveredModule? Installed(string module, string version) =>
        Installed(module).FirstOrDefault(m => SaveHeaderReader.VersionsEqual(m.Version, version));

    /// <summary>Every release of a module on this PC.</summary>
    public static IReadOnlyList<DiscoveredModule> Installed(string module)
    {
        var dir = Path.Combine(Root, DownloadedMods.Safe(module));
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir).Where(v => !Path.GetFileName(v).StartsWith('.'))
            .Select(v => ModuleCatalog.TryParse(Path.Combine(v, DownloadedMods.Safe(module)), ModuleSourceKind.Custom, out _))
            .OfType<DiscoveredModule>().Where(m => m.Id.Equals(module, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static bool Holds(string folder) => Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets a listed version and returns its folder; one already here is kept. Refuses a withdrawn one and one for
    /// another ModderLords.
    /// </summary>
    /// <param name="localZip">The release's zip, already on this PC. It has to match the index like a download does.</param>
    public static async Task<string> InstallAsync(CompatRelease release, HttpClient http, string? localZip = null,
        IProgress<(long Done, long? Total)>? progress = null, CancellationToken ct = default)
    {
        if (release.Problem(CompatReleases.Running) is { } problem) throw new InvalidOperationException(problem);
        return Installed(release.Module, release.Version)?.FolderPath
            ?? await DownloadedMods.InstallAsync(new VerifiedMod { Id = release.Module, Version = release.Version, GitHub = release.GitHub }, http, progress, ct, Root, localZip);
    }

    /// <summary>The choice that follows the releases: whatever is newest when the server or game starts.</summary>
    public const string Newest = "newest";

    /// <summary>The folder that holds compat\, when it is not the exe's own (the CLI's --bundle-root).</summary>
    public static string? BundledRoot { get; set; }

    /// <summary>The copy that came with ModderLords, or null when this build carries none.</summary>
    public static DiscoveredModule? Bundled(string module)
    {
        var dir = Path.Combine(BundledRoot ?? AppContext.BaseDirectory, "compat", module);
        return File.Exists(Path.Combine(dir, "SubModule.xml")) ? ModuleCatalog.TryParse(dir, ModuleSourceKind.Custom, out _) : null;
    }

    /// <summary>The release Newest means now, or null when the copy that came with ModderLords is at least as new.</summary>
    public static CompatRelease? NewestFor(string module, CompatReleasesFile index) =>
        index.Newest(module, CompatReleases.Running) is { } r && SaveHeaderReader.CompareVersions(r.Version, Bundled(module)?.Version) > 0 ? r : null;

    /// <summary>The releases a profile's choices need that are not on this PC and can be downloaded.</summary>
    public static IReadOnlyList<CompatRelease> Missing(Profile profile)
    {
        if (profile.CompatVersions is null) return [];
        var index = CompatReleases.Current;
        return CompatReleases.Modules.Select(m => profile.CompatVersionOf(m) switch
            {
                null => null,
                Newest => NewestFor(m, index),
                var version => index.Find(m, version),
            })
            .OfType<CompatRelease>().Where(r => r.Problem(CompatReleases.Running) is null && Installed(r.Module, r.Version) is null).ToList();
    }

    /// <summary>
    /// Before a launch: downloads what the profile's choices need. Never throws for a failed download; it is in the
    /// messages, and <see cref="Chosen"/> then decides whether the launch can go on without it.
    /// </summary>
    /// <param name="refresh">Read the list of releases from the repository first (a server start; the app also does it at its own start).</param>
    public static async Task<IReadOnlyList<string>> DownloadChosenAsync(Profile profile, HttpClient http, bool refresh, CancellationToken ct = default)
    {
        var messages = new List<string>();
        if (profile.CompatVersions is null) return messages;
        if (refresh) await CompatReleasesRemote.Default.RefreshAsync(http, CompatReleases.ReadBundled(CompatReleases.BundledPath), ct);
        foreach (var r in Missing(profile))
        {
            try
            {
                await InstallAsync(r, http, ct: ct);
                messages.Add($"downloaded {r.Module} {r.Version}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                messages.Add($"WARNING could not download {r.Module} {r.Version}: {ex.Message}");
            }
        }
        return messages;
    }

    /// <summary>
    /// The copy a profile's choice (<see cref="Profile.CompatVersions"/>) loads: null with no problem when it uses the
    /// one that came with ModderLords, null with one when its choice cannot be used here.
    /// </summary>
    /// <param name="note">Something to say about a copy that is used all the same.</param>
    public static DiscoveredModule? Chosen(Profile profile, string module, out string? problem, out string? note)
    {
        problem = note = null;
        if (profile.CompatVersionOf(module) is not { } version) return null;
        var index = CompatReleases.Current;
        if (version == Newest)
        {
            // Without a connection: the newest one already here, so a server that ran yesterday starts today.
            var wanted = NewestFor(module, index);
            var best = index.Releases.Where(r => r.Module.Equals(module, StringComparison.OrdinalIgnoreCase) && !r.Test && r.Problem(CompatReleases.Running) is null
                    && SaveHeaderReader.CompareVersions(r.Version, Bundled(module)?.Version) > 0)
                .OrderByDescending(r => r.Version, Comparer<string>.Create(SaveHeaderReader.CompareVersions))
                .Select(r => Installed(module, r.Version)).FirstOrDefault(m => m is not null);
            if (wanted is not null && !SaveHeaderReader.VersionsEqual(best?.Version, wanted.Version))
                note = $"{module} {wanted.Version} is the newest and is not on this PC yet; without it, {best?.Version ?? Bundled(module)?.Version ?? "none"} is used";
            return best;
        }
        var release = index.Find(module, version);
        // One that no longer works with this ModderLords cannot be used; a withdrawn one still can, since a world may
        // be running on it, but the host has to hear about it.
        if (release is not null && !release.Fits(CompatReleases.Running)) { problem = (release.Withdrawn is null ? release.Problem(CompatReleases.Running) : $"{module} {version} does not work with this ModderLords") + ". Choose another version for this profile."; return null; }
        if (Installed(module, version) is not { } copy)
        {
            problem = $"This profile uses {module} {version}, which is not on this PC. ModderLords downloads it at launch. If that failed, check your internet connection or choose another version for this profile.";
            return null;
        }
        if (release?.Withdrawn is { } why) note = $"WARNING {module} {version} was withdrawn: {why}. Choose another version for this profile.";
        else if (release is null) note = $"WARNING {module} {version} is not in the list of compat releases, so nothing vouches for it.";
        return copy;
    }
}
