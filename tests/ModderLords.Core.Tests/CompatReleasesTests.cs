using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using ModderLords.Coop.Compat;
using ModderLords.Coop.Launch;
using ModderLords.Core.Compat;
using ModderLords.Core.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>Alone: these tests move ModderLords' whole data folder, which other tests read.</summary>
[CollectionDefinition(nameof(CompatReleasesTests), DisableParallelization = true)]
public sealed class CompatReleasesCollection;

/// <summary>Compat files in releases of their own (docs/LIVE-SERVERS.md): the index, the store, and what a launch uses.</summary>
[Collection(nameof(CompatReleasesTests))]
public sealed class CompatReleasesTests : IDisposable
{
    private const string Sync = LaunchSession.SyncModuleId;
    private const string Hash = "c60a7c6622298b6851fedfb8523200111b9604b88829e9f84e43b3180dc5ed36";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-compat-releases-" + Guid.NewGuid().ToString("N"));
    private readonly string? _rootBefore = ProfileStore.RootDirOverride;

    public CompatReleasesTests()
    {
        Directory.CreateDirectory(_root);
        ProfileStore.RootDirOverride = Path.Combine(_root, "data");
        CompatReleases.Override = new();
    }

    public void Dispose()
    {
        ProfileStore.RootDirOverride = _rootBefore;
        CompatReleases.Override = null;
        Directory.Delete(_root, true);
    }

    private static string Repo([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string Index(params string[] entries) => $$"""{ "schemaVersion": 1, "releases": [ {{string.Join(",", entries)}} ] }""";

    private static string Entry(string version, string more = "", string module = Sync, string sha = Hash, string repo = CompatReleases.Repository) => $$"""
        { "module": "{{module}}", "version": "{{version}}", "minModderLords": "1.0.0", "commit": "abc",
          "gitHub": { "repo": "{{repo}}", "tag": "t", "asset": "a.zip", "sha256": "{{sha}}" } {{more}} }
        """;

    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    // ---- the index ----------------------------------------------------------------------------------------------

    [Fact]
    public void The_bundled_index_reads() =>
        Assert.Equal(1, CompatReleases.Parse(File.ReadAllText(Path.Combine(Repo(), "src", "ModderLords.Core", CompatReleases.BundledFileName))).SchemaVersion);

    [Fact]
    public void The_modules_are_the_ones_players_install() =>
        Assert.Equal(LaunchSession.CompanionModules.Values.Prepend(Sync).Order(), CompatReleases.Modules.Order());

    [Fact]
    public void An_index_that_cannot_be_trusted_in_full_is_refused()
    {
        void Refused(string why, string index) => Assert.Contains(why, Assert.Throws<InvalidDataException>(() => CompatReleases.Parse(index)).Message);
        Refused("not a module that is released", Index(Entry("v1.0.0", module: LaunchSession.CompatModuleId)));
        Refused("not a version", Index(Entry("..\\\\..\\\\x")));
        Refused("listed twice", Index(Entry("v1.0.0"), Entry("v1.0.0.0")));
        Refused("downloads from", Index(Entry("v1.0.0", repo: "PlueRyvius/ModderLords")));
        Refused("downloads from", Index(Entry("v1.0.0", repo: "SomeoneElse/ModderLords-Compat")));
        Refused("SHA-256", Index(Entry("v1.0.0", sha: "")));
        Refused("without a reason", Index(Entry("v1.0.0", """, "withdrawn": " " """)));
        Refused("which ModderLords", Index(Entry("v1.0.0").Replace("1.0.0\", \"commit", "\", \"commit")));
        Refused("newer than this", """{ "schemaVersion": 2, "releases": [] }""");
    }

    [Fact]
    public void Newest_skips_test_builds_withdrawn_ones_and_ones_for_another_ModderLords()
    {
        var file = CompatReleases.Parse(Index(Entry("v0.1.9"), Entry("v0.1.10"), Entry("v0.1.11", """, "test": true """),
            Entry("v0.1.12", """, "withdrawn": "crashes" """), Entry("v0.1.13").Replace("\"1.0.0\"", "\"2.0.0\""), Entry("v0.1.14", """, "maxModderLords": "1.1.0" """)));
        Assert.Equal("v0.1.10", file.Newest(Sync, new Version(1, 5, 0))!.Version);
        Assert.Equal("v0.1.13", file.Newest(Sync, new Version(2, 0, 0))!.Version);
        Assert.Null(file.Newest("BellumCivile.CoopCompat", new Version(1, 5, 0)));
        Assert.Contains("crashes", file.Find(Sync, "v0.1.12")!.Problem(new Version(1, 5, 0)));
        Assert.Contains("needs ModderLords 2.0.0", file.Find(Sync, "v0.1.13")!.Problem(new Version(1, 5, 0)));
        Assert.Contains("up to 1.1.0", file.Find(Sync, "v0.1.14")!.Problem(new Version(1, 5, 0)));
    }

    [Fact]
    public void A_downloaded_index_cannot_change_drop_or_un_withdraw_what_was_listed()
    {
        var shipped = CompatReleases.Parse(Index(Entry("v1.0.0"), Entry("v1.1.0", """, "withdrawn": "crashes" """)));
        void Refused(string why, string index) => Assert.Contains(why, Assert.Throws<InvalidDataException>(() => CompatReleasesRemote.Validate(Bytes(index), shipped)).Message);
        Refused("no longer listed", Index(Entry("v1.0.0")));
        Refused("not the same file", Index(Entry("v1.0.0", sha: new string('a', 64)), Entry("v1.1.0", """, "withdrawn": "crashes" """)));
        Refused("no longer withdrawn", Index(Entry("v1.0.0"), Entry("v1.1.0")));
        var good = Index(Entry("v1.0.0", """, "withdrawn": "loses saves" """), Entry("v1.1.0", """, "withdrawn": "crashes" """), Entry("v1.2.0"));
        Assert.Equal(3, CompatReleasesRemote.Validate(Bytes(good), shipped).Releases.Count);
    }

    // ---- getting one --------------------------------------------------------------------------------------------

    /// <summary>A release's zip, and its entry with the right hash.</summary>
    private (string Zip, CompatRelease Release) Package(string version, string module = Sync, string more = "")
    {
        var folder = Path.Combine(_root, "package-" + Guid.NewGuid().ToString("N"));
        Module(Path.Combine(folder, module), module, version);
        var zip = folder + ".zip";
        ZipFile.CreateFromDirectory(folder, zip);
        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
        return (zip, CompatReleases.Parse(Index(Entry(version, more, module, sha))).Releases[0]);
    }

    private static DiscoveredModule Module(string folder, string id, string version)
    {
        Directory.CreateDirectory(Path.Combine(folder, "bin", "Win64_Shipping_Client"));
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"<Module><Name value=\"{id}\" /><Id value=\"{id}\" /><Version value=\"{version}\" /><SubModules /></Module>");
        File.WriteAllText(Path.Combine(folder, "bin", "Win64_Shipping_Client", "code.dll"), version);
        return ModuleCatalog.TryParse(folder, ModuleSourceKind.Custom, out _)!;
    }

    private sealed class Serves(byte[]? body) : HttpMessageHandler
    {
        public string? Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri!.ToString();
            return Task.FromResult(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    [Fact]
    public async Task A_listed_release_is_downloaded_once_into_its_own_folder()
    {
        var (zip, release) = Package("v0.2.0");
        var github = new Serves(File.ReadAllBytes(zip));
        var folder = await CompatReleaseStore.InstallAsync(release, new HttpClient(github));
        Assert.Equal("https://github.com/PlueRyvius/ModderLords-Compat/releases/download/t/a.zip", github.Asked);
        Assert.True(CompatReleaseStore.Holds(folder));
        Assert.False(DownloadedMods.IsDownloaded(folder));   // not among the user's own mods
        Assert.Equal("v0.2.0", CompatReleaseStore.Installed(Sync, "v0.2.0")!.Version);
        Assert.Equal(folder, await CompatReleaseStore.InstallAsync(release, new HttpClient(new Serves(null))));
    }

    [Fact]
    public async Task A_file_that_is_not_the_listed_one_is_refused_downloaded_or_local()
    {
        var (zip, _) = Package("v0.2.0");
        var other = Package("v0.2.0", more: """, "notes": "x" """).Release;
        other.GitHub.Sha256 = new string('a', 64);
        await Assert.ThrowsAsync<InvalidDataException>(() => CompatReleaseStore.InstallAsync(other, new HttpClient(new Serves(File.ReadAllBytes(zip)))));
        await Assert.ThrowsAsync<InvalidDataException>(() => CompatReleaseStore.InstallAsync(other, new HttpClient(new Serves(null)), zip));
        Assert.Null(CompatReleaseStore.Installed(Sync, "v0.2.0"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(CompatReleaseStore.Root));   // nothing half-done is left behind
        Assert.True(File.Exists(zip));
    }

    [Fact]
    public async Task A_withdrawn_release_is_not_downloaded_but_a_copy_already_here_still_runs_with_a_warning()
    {
        var (zip, release) = Package("v0.2.0");
        await CompatReleaseStore.InstallAsync(release, new HttpClient(new Serves(null)), zip);
        release.Withdrawn = "loses saves";
        CompatReleases.Override = new() { Releases = [release] };
        Assert.Contains("loses saves", (await Assert.ThrowsAsync<InvalidOperationException>(() => CompatReleaseStore.InstallAsync(release, new HttpClient(new Serves(null)), zip))).Message);
        var copy = CompatReleaseStore.Chosen(Choosing("v0.2.0"), Sync, out var problem, out var note);
        Assert.NotNull(copy);
        Assert.Null(problem);
        Assert.Contains("loses saves", note);
    }

    // ---- what a launch uses -------------------------------------------------------------------------------------

    private static Profile Choosing(string? version, string module = Sync)
    {
        var p = new Profile { Name = "Host", SettingsSync = true, CompatGuards = false };
        p.UseCompatVersion(module, version);
        return p;
    }

    private async Task<Profile> HostOn(string version)
    {
        var (zip, release) = Package(version);
        CompatReleases.Override!.Releases.Add(release);
        await CompatReleaseStore.InstallAsync(release, new HttpClient(new Serves(null)), zip);
        return Choosing(version);
    }

    [Fact]
    public void A_profile_keeps_its_choice_and_says_nothing_when_it_has_none()
    {
        var p = ProfileStore.Snapshot(Choosing("v0.2.0"));
        Assert.Equal("v0.2.0", p.CompatVersionOf("modderlords.compat"));
        p.UseCompatVersion("modderlords.compat", null);
        Assert.Null(p.CompatVersions);
        Assert.Null(CompatReleaseStore.Chosen(p, Sync, out var problem, out var note));
        Assert.Null(problem);
        Assert.Null(note);
    }

    [Fact]
    public void A_choice_that_is_not_on_this_pc_or_does_not_fit_is_a_problem_not_a_quiet_fallback()
    {
        Assert.Null(CompatReleaseStore.Chosen(Choosing("v0.2.0"), Sync, out var missing, out _));
        Assert.Contains("not on this PC", missing);
        CompatReleases.Override = CompatReleases.Parse(Index(Entry("v0.2.0").Replace("\"1.0.0\"", "\"99.0.0\"")));
        Assert.Null(CompatReleaseStore.Chosen(Choosing("v0.2.0"), Sync, out var tooNew, out _));
        Assert.Contains("needs ModderLords 99.0.0", tooNew);
    }

    [Fact]
    public async Task The_server_runs_the_chosen_version_from_a_copy_of_its_own()
    {
        var profile = await HostOn("v0.2.0");
        var selections = LaunchSession.WithCompat(profile, [], []);
        var chosen = Assert.Single(selections, s => s.Module.Id == Sync).Module;
        Assert.Equal("v0.2.0", chosen.Version);

        // A preview makes nothing; a launch makes the copy, and the recipes go there and not where the game reads them.
        Assert.Equal(chosen.FolderPath, CompatHostCopy.Use(profile, selections, create: false)[0].Module.FolderPath);
        Assert.False(Directory.Exists(CompatHostCopy.Root));
        var launched = CompatHostCopy.Use(profile, selections, create: true);
        Assert.Equal(CompatHostCopy.FolderFor("Host"), launched[0].Module.FolderPath);
        LaunchSession.WriteRecipes(profile, launched, []);
        Assert.True(File.Exists(Path.Combine(CompatHostCopy.FolderFor("Host"), RecipeSet.FileName)));
        Assert.False(File.Exists(Path.Combine(chosen.FolderPath, RecipeSet.FileName)));
        // A re-sync keeps to that copy, recipes and all.
        Assert.Equal(CompatHostCopy.FolderFor("Host"), CompatHostCopy.Use(profile, selections, create: false)[0].Module.FolderPath);
        Assert.True(File.Exists(Path.Combine(CompatHostCopy.FolderFor("Host"), RecipeSet.FileName)));
    }

    [Fact]
    public async Task Another_version_replaces_the_servers_copy_and_a_deleted_profile_takes_it_along()
    {
        var first = await HostOn("v0.2.0");
        CompatHostCopy.Use(first, LaunchSession.WithCompat(first, [], []), create: true);
        var second = await HostOn("v0.1.0");   // going back works too
        Assert.Equal("v0.1.0", CompatHostCopy.Use(second, LaunchSession.WithCompat(second, [], []), create: true).Single(s => s.Module.Id == Sync).Module.Version);
        CompatHostCopy.Remove("Host");
        Assert.False(Directory.Exists(CompatHostCopy.FolderFor("Host")));
        Assert.NotNull(CompatReleaseStore.Installed(Sync, "v0.2.0"));
    }

    // ---- newest -------------------------------------------------------------------------------------------------

    /// <summary>Serves a release's own zip for its download address, and nothing else.</summary>
    private sealed class Hub(params (string Zip, CompatRelease Release)[] releases) : HttpMessageHandler
    {
        public int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var hit = releases.FirstOrDefault(r => request.RequestUri!.ToString().EndsWith($"/{r.Release.GitHub.Tag}/a.zip"));
            if (hit.Zip is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            Downloads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(hit.Zip)) });
        }
    }

    private (string Zip, CompatRelease Release) Listed(string version, bool test = false)
    {
        var p = Package(version);
        p.Release.GitHub.Tag = version;
        p.Release.Test = test;
        CompatReleases.Override!.Releases.Add(p.Release);
        return p;
    }

    [Fact]
    public async Task Newest_follows_the_releases_and_never_takes_a_test_build()
    {
        var hub = new Hub(Listed("v900.0.1"), Listed("v900.0.2"), Listed("v900.0.3", test: true));
        var profile = Choosing(CompatReleaseStore.Newest);
        Assert.Equal("v900.0.2", Assert.Single(CompatReleaseStore.Missing(profile)).Version);
        var messages = await CompatReleaseStore.DownloadChosenAsync(profile, new HttpClient(hub), refresh: false);
        Assert.Contains("downloaded", Assert.Single(messages));
        Assert.Equal("v900.0.2", LaunchSession.LocateFor(profile, Sync)!.Version);
        Assert.Empty(await CompatReleaseStore.DownloadChosenAsync(profile, new HttpClient(hub), refresh: false));
        Assert.Equal(1, hub.Downloads);
        Assert.Equal(CompatReleaseStore.Newest, profile.CompatVersionOf(Sync));   // it keeps following
    }

    [Fact]
    public async Task Newest_without_a_connection_uses_the_newest_one_already_here_and_says_so()
    {
        var first = Listed("v900.0.1");
        var profile = Choosing(CompatReleaseStore.Newest);
        await CompatReleaseStore.DownloadChosenAsync(profile, new HttpClient(new Hub(first)), refresh: false);
        Listed("v900.0.2");
        Assert.StartsWith("WARNING", Assert.Single(await CompatReleaseStore.DownloadChosenAsync(profile, new HttpClient(new Hub()), refresh: false)));
        Assert.Equal("v900.0.1", CompatReleaseStore.Chosen(profile, Sync, out var problem, out var note)!.Version);
        Assert.Null(problem);
        Assert.Contains("v900.0.2 is the newest", note);
        // Withdrawn since: not used, even though it is here.
        first.Release.Withdrawn = "loses saves";
        Assert.Null(CompatReleaseStore.Chosen(profile, Sync, out problem, out _));
        Assert.Null(problem);
    }

    [Fact]
    public void Newest_is_the_one_that_came_with_ModderLords_when_no_release_is_newer()
    {
        CompatReleaseStore.BundledRoot = Path.Combine(_root, "app");
        try
        {
            Module(Path.Combine(_root, "app", "compat", Sync), Sync, "v0.1.70");
            Listed("v0.1.69");
            var profile = Choosing(CompatReleaseStore.Newest);
            Assert.Empty(CompatReleaseStore.Missing(profile));
            Assert.Null(CompatReleaseStore.Chosen(profile, Sync, out var problem, out var note));
            Assert.Null(problem);
            Assert.Null(note);
            Assert.Equal("v0.1.70", LaunchSession.LocateFor(profile, Sync)!.Version);
        }
        finally { CompatReleaseStore.BundledRoot = null; }
    }

    [Fact]
    public async Task A_save_played_with_newer_compat_files_is_noticed_and_an_equal_or_older_one_is_not()
    {
        var profile = await HostOn("v0.2.0");
        Core.Saves.SaveHeader Save(string v) => new("w.sav", [Sync], new Dictionary<string, string> { [Sync] = v }, "", "", "", 0, DateTime.UtcNow, 1);
        var older = Assert.Single(LaunchSession.OlderThanSave(profile, Save("v0.2.1.0")));
        Assert.Equal((Sync, "v0.2.1.0", "v0.2.0"), older);
        Assert.Empty(LaunchSession.OlderThanSave(profile, Save("v0.2.0.0")));
        Assert.Empty(LaunchSession.OlderThanSave(profile, Save("v0.1.9.0")));
        Assert.Empty(LaunchSession.OlderThanSave(profile, null));
    }

    [Fact]
    public async Task The_shared_folder_gets_the_version_the_server_uses()
    {
        var profile = await HostOn("v0.2.0");
        profile.CompatExportFolder = Path.Combine(_root, "shared");
        Assert.Contains("v0.2.0", ClientModuleInstaller.Export(profile));
        Assert.Null(ClientModuleInstaller.Export(profile));
        Assert.Equal("v0.2.0", File.ReadAllText(Path.Combine(_root, "shared", Sync, "bin", "Win64_Shipping_Client", "code.dll")));
    }

    // ---- the player's game ---------------------------------------------------------------------------------------

    private Profile Player(string? version)
    {
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(GamePaths.ClientBin(game));
        File.WriteAllText(Path.Combine(GamePaths.ClientBin(game), ClientLauncher.GameExeName), "");
        Module(Path.Combine(game, "Modules", "Native"), "Native", "v1.5.7");
        Module(Path.Combine(game, "Modules", Sync), Sync, "v0.1.70");
        var p = new Profile { Name = "Player", GameRoot = game, ClientOfficialModules = ["Native"], AutomaticCompatibility = false, Mods = [new ProfileMod { Id = Sync, Role = ServerRole.AsShipped }] };
        p.UseCompatVersion(Sync, version);
        return p;
    }

    private static ClientLaunchSession.Prepared Prepare(Profile p) =>
        ClientLaunchSession.Prepare(p, (ModuleCatalog.Scan("", p.GameRoot, [], []), p.GameRoot));

    [Fact]
    public async Task The_game_loads_the_chosen_version_and_the_copy_in_its_Modules_folder_stays()
    {
        await HostOn("v0.2.0");
        var chosen = Prepare(Player("v0.2.0"));
        Assert.Equal(CompatReleaseStore.Installed(Sync, "v0.2.0")!.FolderPath, Assert.Single(chosen.Mods).FolderPath);
        Assert.True(chosen.Plan.UsesIsolatedView);
        Assert.Empty(chosen.Plan.MissingModules);

        var shipped = Prepare(Player(null));
        Assert.Equal("v0.1.70", Assert.Single(shipped.Mods).Version);
        Assert.False(shipped.Plan.UsesIsolatedView);
    }

    [Fact]
    public void The_game_does_not_start_with_another_version_than_the_one_chosen()
    {
        var prepared = Prepare(Player("v0.2.0"));
        Assert.Contains($"{Sync} v0.2.0", prepared.Plan.MissingModules);
        Assert.Contains(prepared.Messages, m => m.Contains("not on this PC"));
    }
}
