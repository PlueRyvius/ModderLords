using System.Net;
using System.Text;
using ModderLords.Core.Compat;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>The Live Servers list, how a server compares with this PC, and the profile made for it (docs/LIVE-SERVERS.md).</summary>
[Collection(nameof(CompatReleasesTests))]
public sealed class LiveServersTests : IDisposable
{
    private const string Sync = "ModderLords.Compat";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-live-servers-" + Guid.NewGuid().ToString("N"));
    private readonly string? _rootBefore = ProfileStore.RootDirOverride;
    private readonly string? _bundledBefore = CompatReleaseStore.BundledRoot;

    public LiveServersTests()
    {
        Directory.CreateDirectory(_root);
        ProfileStore.RootDirOverride = Path.Combine(_root, "data");
        DownloadedMods.RootOverride = Path.Combine(_root, "store");
        CompatReleases.Override = new();
        CompatReleaseStore.BundledRoot = Path.Combine(_root, "app");
        Module(Path.Combine(CompatReleaseStore.BundledRoot, "compat"), Sync, "v1.0.0");
    }

    public void Dispose()
    {
        ProfileStore.RootDirOverride = _rootBefore;
        DownloadedMods.RootOverride = null;
        CompatReleaseStore.BundledRoot = _bundledBefore;
        CompatReleases.Override = null;
        LiveServers.Override = null;
        Directory.Delete(_root, true);
    }

    private static string Module(string root, string id, string version, string? folderName = null)
    {
        var folder = Path.Combine(root, folderName ?? id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"<Module><Name value='{id}'/><Id value='{id}'/><Version value='{version}'/><SubModules/></Module>");
        return folder;
    }

    private string Workshop => Path.Combine(_root, "steam", "steamapps", "workshop", "content", ModuleCatalog.BannerlordAppId.ToString());
    private ModuleCatalog Catalog() => ModuleCatalog.Scan(Path.Combine(_root, "none"), Path.Combine(_root, "game"), [Path.Combine(_root, "steam")], []);

    private const string Coop = """{ "id": "Coop", "version": "v0.1.9", "workshopId": 5 }""";
    private const string Smith = """{ "id": "Smith", "version": "v2.0.0", "workshopId": 6 }""";
    private const string OurCompat = """{ "id": "ModderLords.Compat", "version": "v1.0.0" }""";

    private static string File_(params string[] servers) => $$"""{ "schemaVersion": 1, "servers": [ {{string.Join(",", servers)}} ] }""";
    private static string Entry(string mods, string id = "lab-rat", string address = "play.example.org:7210", int revision = 1, string more = "", string name = "Lab Rat") =>
        $$"""{ "id": "{{id}}", "name": "{{name}}", "address": "{{address}}", "revision": {{revision}}, "mods": [ {{mods}} ] {{more}} }""";

    private static LiveServer Server(string mods, int revision = 1, string more = "") => LiveServers.Parse(File_(Entry(mods, revision: revision, more: more))).Servers.Single();

    // ---- the list ------------------------------------------------------------------------------------------------

    [Fact]
    public void The_bundled_list_reads()
    {
        var repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", ".."));
        Assert.Equal(1, LiveServers.Parse(File.ReadAllText(Path.Combine(repo, "src", "ModderLords.Core", LiveServers.BundledFileName))).SchemaVersion);
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string here = "") => here;

    [Fact]
    public void A_list_that_cannot_be_trusted_in_full_is_refused()
    {
        void Refused(string why, string json) => Assert.Contains(why, Assert.Throws<InvalidDataException>(() => LiveServers.Parse(json)).Message);
        Refused("newer than this ModderLords", """{ "schemaVersion": 2 }""");
        Refused("not a server id", File_(Entry(Coop, id: "Lab Rat")));
        Refused("two servers", File_(Entry(Coop), Entry(Coop)));
        Refused("profile's name", File_(Entry(Coop, name: "a/b")));
        foreach (var bad in new[] { "", "a b", "http://x.org", "x.org/y", "x.org:0", "x.org:70000", "-x" }) Refused("not an address", File_(Entry(Coop, address: bad)));
        Refused("no revision", File_(Entry(Coop, revision: 0)));
        Refused("not a date", File_(Entry(Coop, more: """, "worldStarted": "yesterday" """)));
        Refused("does not list Coop", File_(Entry(Smith)));
        Refused("twice", File_(Entry(Coop + "," + Coop)));
        Refused("part of the game", File_(Entry(Coop + """, { "id": "NavalDLC", "version": "v1" }""")));
        Refused("where to get", File_(Entry(Coop + """, { "id": "X", "version": "v1" }""")));
        Refused("nexusmods.com", File_(Entry(Coop + """, { "id": "X", "version": "v1", "page": "https://example.org/x" }""")));
        Refused("nexusmods.com", File_(Entry(Coop + """, { "id": "X", "version": "v1", "page": "https://nexusmods.com@example.org/x" }""")));
        Refused("takes only a version", File_(Entry(Coop + """, { "id": "ModderLords.Compat", "version": "v1", "workshopId": 9 }""")));
        Refused("not an allowed GitHub account", File_(Entry(Coop + """, { "id": "X", "version": "v1", "gitHub": { "repo": "someone/x", "tag": "t", "asset": "a.zip" } }""")));
    }

    [Fact]
    public void An_empty_list_takes_the_only_server_down_but_a_server_never_goes_back_a_revision()
    {
        var bundled = LiveServers.Parse(File_(Entry(Coop, revision: 3)));
        Assert.Empty(LiveServersRemote.Validate(Encoding.UTF8.GetBytes(File_()), bundled).Servers);
        Assert.Contains("revision 2", Assert.Throws<InvalidDataException>(() => LiveServersRemote.Validate(Encoding.UTF8.GetBytes(File_(Entry(Coop, revision: 2))), bundled)).Message);
    }

    private sealed class Serves(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    [Fact]
    public async Task A_downloaded_list_is_used_and_with_downloads_off_neither_fetched_nor_read()
    {
        var on = new LiveServersRemote(_root, new Version(1, 0, 0));
        using var http = new HttpClient(new Serves(File_(Entry(Coop))));
        Assert.Equal(CompatDbRemoteOutcome.Updated, (await on.RefreshAsync(http, null)).Outcome);
        Assert.Equal("live:lab-rat", on.TryReadCache(null)!.Servers.Single().Id);
        var off = new LiveServersRemote(_root, new Version(1, 0, 0), enabled: false);
        Assert.Equal(CompatDbRemoteOutcome.Disabled, (await off.RefreshAsync(http, null)).Outcome);
        Assert.Null(off.TryReadCache(null));
    }

    // ---- against this PC -----------------------------------------------------------------------------------------

    private LiveServerCheck Check(LiveServer server, Profile? profile = null) => LiveServers.Check(server, Catalog(), profile);
    private static Profile Make(LiveServer server, LiveServerCheck check, Profile? setup = null) => LiveServers.ToProfile(server, "Lab Rat", setup ?? new Profile(), check.Mods);

    [Fact]
    public void A_server_goes_from_not_set_up_to_ready_to_update_needed()
    {
        var server = Server(Coop + "," + Smith + "," + OurCompat);
        var before = Check(server);
        Assert.Equal(LiveServerState.NotSetUp, before.State);
        Assert.Equal(["Coop", "Smith"], before.ToGet.Select(c => c.Mod.Id));   // the shipped compat module already fits

        Module(Workshop, "Coop", "v0.1.9", "5");
        var smith = Module(Workshop, "Smith", "v2.0.0", "6");
        var check = Check(server);
        Assert.Empty(check.ToGet);
        var profile = Make(server, check);
        Assert.Equal(LiveServerState.Ready, Check(server, profile).State);
        Assert.Equal(smith, profile.Mods[1].SourcePath);
        Assert.Null(profile.Mods[2].SourcePath);
        Assert.Null(profile.CompatVersions);
        Assert.True(profile.SettingsSync);

        // Only the revision moved: the profile still has to follow, so the card can say what changed.
        Assert.Equal(LiveServerState.UpdateNeeded, Check(Server(Coop + "," + Smith + "," + OurCompat, revision: 2), profile).State);
        // The mod went away.
        Directory.Delete(smith, true);
        Assert.Equal(LiveServerState.UpdateNeeded, Check(server, profile).State);
    }

    [Fact]
    public void A_pinned_release_is_used_even_with_the_Workshop_at_that_version()
    {
        Module(Workshop, "Coop", "v0.1.9", "5");
        Module(Workshop, "Smith", "v2.1.0", "6");   // Steam moved on before the server did
        var server = Server(Coop + $$""", { "id": "Smith", "version": "v2.0.0", "workshopId": 6, "workshopVersion": "v2.0.0", "gitHub": { "repo": "PlueRyvius/Smith", "tag": "v2.0.0", "asset": "s.zip", "sha256": "{{new string('a', 64)}}" } }""");
        var check = Check(server);
        Assert.Equal(VerifiedFetch.GitHub, Assert.Single(check.ToGet).Fetch);
        Assert.Empty(check.Ahead);
    }

    [Fact]
    public void Of_builds_that_share_a_version_only_the_servers_own_release_will_do()
    {
        string Build(int n) => $$"""{ "id": "Retinues", "version": "v2.0.0.16", "gitHub": { "repo": "PlueRyvius/bannerlord-retinues-coop", "tag": "v2.0.0.16-coop.{{n}}-pre", "asset": "r.zip", "sha256": "{{new string('a', 64)}}" } }""";
        Module(Workshop, "Coop", "v0.1.9", "5");
        Module(Workshop, "Retinues", "v2.0.0.16", "8");
        var nine = Server(Coop + "," + Build(9));

        // The same version, but nobody can say which build it is.
        var need = Assert.Single(Check(nine).ToGet);
        Assert.Equal((VerifiedModState.Different, VerifiedFetch.GitHub, "v2.0.0.16-coop.9-pre"), (need.State, need.Fetch, need.Mod.Label));

        var folder = Module(Path.Combine(DownloadedMods.Root, "Retinues", "v2.0.0.16-coop.9-pre"), "Retinues", "v2.0.0.16");
        var profile = Make(nine, Check(nine));
        Assert.Equal(folder, profile.Mods[1].SourcePath);
        Assert.Equal(LiveServerState.Ready, Check(nine, profile).State);

        // The server moves to the next build, with the version as it was.
        var ten = Server(Coop + "," + Build(10), revision: 2);
        Assert.Equal(LiveServerState.UpdateNeeded, Check(ten, profile).State);
        Assert.Equal("Retinues", Assert.Single(Check(ten, profile).ToGet).Mod.Id);
        Assert.Equal([("Retinues", "v2.0.0.16", "v2.0.0.16-coop.10-pre")], LiveServers.Differences(ten, profile));
    }

    [Fact]
    public void Downloaded_builds_that_share_a_version_are_separate_choices()
    {
        string Stored(string label) => Module(Path.Combine(DownloadedMods.Root, "Retinues", label), "Retinues", "v2.0.0.16");
        var (nine, ten, plain) = (Stored("v2.0.0.16-coop.9-pre"), Stored("v2.0.0.16-coop.10-pre"), Stored("v2.0.0.16"));
        var workshop = Module(Workshop, "Retinues", "v2.0.0.16", "8");
        DiscoveredModule Read(string folder) => ModuleCatalog.TryParse(folder, ModuleSourceKind.Custom, out _)!;

        Assert.Equal("v2.0.0.16-coop.10-pre", DownloadedMods.BuildOf(Read(ten)));
        Assert.Null(DownloadedMods.BuildOf(Read(plain)));      // its folder says no more than the version does
        Assert.Null(DownloadedMods.BuildOf(Read(workshop)));   // not from the store

        // The two that nobody can tell apart stay one row.
        Assert.Equal([plain, nine, ten], ModuleCopies.Distinct(new[] { plain, nine, workshop, ten }.Select(Read), "Retinues").Select(m => m.FolderPath));
    }

    [Fact]
    public void Another_copy_than_the_one_that_was_compared_is_not_ready()
    {
        var server = Server(Coop);
        Module(Workshop, "Coop", "v0.1.9", "5");
        var profile = Make(server, Check(server));
        profile.Mods[0].SourcePath = Path.Combine(_root, "elsewhere");
        Assert.Equal(LiveServerState.UpdateNeeded, Check(server, profile).State);
    }

    [Fact]
    public void A_newer_mod_than_the_servers_is_ahead_and_an_older_one_has_to_be_updated()
    {
        var server = Server(Coop + "," + Smith);
        Module(Workshop, "Coop", "v0.1.9", "5");
        Module(Workshop, "Smith", "v2.1.0", "6");
        var check = Check(server);
        Assert.Equal("Smith", Assert.Single(check.Ahead).Mod.Id);
        Assert.Empty(check.ToGet);
        Assert.Equal(LiveServerState.NotSetUp, check.State);
        Assert.Equal(LiveServerState.Ahead, Check(server, Make(server, check)).State);

        Module(Workshop, "Smith", "v1.9.0", "6");
        Assert.Equal("Smith", Assert.Single(Check(server).ToGet).Mod.Id);
        Assert.Empty(Check(server).Ahead);
    }

    [Fact]
    public void A_compat_version_comes_from_its_releases_or_needs_a_newer_ModderLords()
    {
        var server = Server(Coop + """, { "id": "ModderLords.Compat", "version": "v900.0.1" }""");
        Module(Workshop, "Coop", "v0.1.9", "5");
        // The copy in the game's own folder is every profile's, so it does not count.
        Module(Path.Combine(_root, "game", "Modules"), Sync, "v900.0.1");
        Assert.Equal(LiveServerState.NeedsNewerModderLords, Check(server).State);

        CompatReleases.Override!.Releases.Add(new CompatRelease { Module = Sync, Version = "v900.0.1", MinModderLords = "0.0.1" });
        Assert.Equal(VerifiedFetch.Compat, Assert.Single(Check(server).ToGet).Fetch);

        Module(CompatReleaseStore.Root, Sync, "v900.0.1", Path.Combine(Sync, "v900.0.1", Sync));
        var check = Check(server);
        Assert.Empty(check.ToGet);
        var profile = Make(server, check);
        Assert.Equal("v900.0.1", profile.CompatVersionOf(Sync));
        Assert.Equal(LiveServerState.Ready, Check(server, profile).State);
        profile.UseCompatVersion(Sync, null);
        Assert.Equal(LiveServerState.UpdateNeeded, Check(server, profile).State);
    }

    [Fact]
    public void War_Sails_has_to_be_there_and_is_switched_on()
    {
        var server = Server(Coop, more: """, "warSails": true """);
        Module(Workshop, "Coop", "v0.1.9", "5");
        Assert.True(Check(server).NoWarSails);
        Module(Path.Combine(_root, "game", "Modules"), "NavalDLC", "v1.0.0");
        var check = Check(server);
        Assert.False(check.NoWarSails);
        Assert.Contains("NavalDLC", Make(server, check).ClientOfficialModules);
    }

    [Fact]
    public void A_first_use_takes_nothing_of_what_the_open_profile_hosts_and_a_refresh_keeps_the_players_own()
    {
        var server = Server(Coop);
        Module(Workshop, "Coop", "v0.1.9", "5");
        var mine = new Profile { Name = "Mine", GameRoot = @"C:\game", AutoRestartHours = 6, SaveName = "world", ClientOfficialModules = ["Native", "NavalDLC"] };
        mine.Server.ServerName = "My server";
        mine.UseCompatVersion(Sync, "v5.0.0");
        var made = Make(server, Check(server), mine);
        Assert.Equal((@"C:\game", 0, "", LiveServers.Group), (made.GameRoot, made.AutoRestartHours, made.SaveName, made.Group));
        Assert.NotEqual("My server", made.Server.ServerName);
        Assert.Null(made.CompatVersions);
        Assert.DoesNotContain("NavalDLC", made.ClientOfficialModules);
        Assert.Equal("My server", mine.Server.ServerName);
        made.Group = "Friends";
        Assert.Equal("Friends", Make(server, Check(server), made).Group);
    }

    [Fact]
    public void The_differences_name_new_changed_and_removed_mods()
    {
        Module(Workshop, "Coop", "v0.1.9", "5");
        var old = Server(Coop + "," + Smith);
        var profile = Make(old, Check(old));
        var now = Server("""{ "id": "Coop", "version": "v0.1.10", "workshopId": 5 }, { "id": "New", "version": "v1.0.0", "workshopId": 7 }""", revision: 2);
        Assert.Equal([("Coop", "v0.1.9", "v0.1.10"), ("New", null, "v1.0.0"), ("Smith", "v2.0.0", null)], LiveServers.Differences(now, profile));
    }
}
