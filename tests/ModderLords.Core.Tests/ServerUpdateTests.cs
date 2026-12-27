using ModderLords.Coop.Launch;
using ModderLords.Core.Export;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using ModderLords.Core.Reports;
using ModderLords.Remote;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>Update server: what changes, when players are told, and the next list of Live Servers.</summary>
public sealed class ServerUpdateTests
{
    private static ServerRunInfo Runs(params (string Id, string? Version)[] mods) =>
        new(new ReportVersions("1.28.0", "0.1.9", "v1.5.7"), mods.Select(m => new ReportedMod(m.Id, m.Version)).ToList());

    [Fact]
    public void The_changes_are_the_new_the_moved_on_and_the_gone()
    {
        var changes = ServerUpdate.Changes(Runs(("Native", "v1.5.7"), ("Smith", "v1.0"), ("Old", "v3.0.0")), Runs(("Native", "v1.5.7.0"), ("smith", "v1.1.0"), ("New", "v2.0.0")));
        Assert.Equal([new("smith", "v1.0", "v1.1.0"), new("New", null, "v2.0.0"), new("Old", "v3.0.0", null)], changes);
        Assert.Empty(ServerUpdate.Changes(Runs(("A", "v1.0.0")), Runs(("A", "v1.0.0"))));
    }

    [Fact]
    public void Another_build_of_the_same_version_is_a_change()
    {
        ServerRunInfo Built(string? print) => Runs(("Retinues", "v2.0.0.16")) with { Builds = print is null ? null : new Dictionary<string, string> { ["Retinues"] = print } };
        Assert.True(Assert.Single(ServerUpdate.Changes(Built("aaaa"), Built("bbbb"))).IsRebuild);
        Assert.Empty(ServerUpdate.Changes(Built("aaaa"), Built("aaaa")));
        // A server set up before builds were written down: nothing to go by.
        Assert.Empty(ServerUpdate.Changes(Built(null), Built("bbbb")));
        // It survives the trip through the machine's file.
        Assert.Single(ServerUpdate.Changes(ServerRunInfo.Parse(Built("aaaa").ToJson())!, Built("bbbb")));
    }

    [Fact]
    public void Players_are_told_at_once_and_at_one_minute()
    {
        Assert.Empty(ServerUpdate.Warnings(TimeSpan.Zero));
        Assert.Equal([TimeSpan.FromMinutes(1)], ServerUpdate.Warnings(TimeSpan.FromMinutes(1)));
        Assert.Equal([TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1)], ServerUpdate.Warnings(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void A_preview_says_what_a_launch_would_refuse()
    {
        // Update server asks this before it stops a server that runs, so a mod that is gone must not wait for the launch.
        var root = Path.Combine(Path.GetTempPath(), "ml-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            void Put(string file, string text) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file))!); File.WriteAllText(Path.Combine(root, file), text); }
            foreach (var f in new[] { "server/ServerTUI.exe", "server/engine/dotnet/dotnet.exe", "server/engine/bin/Win64_Shipping_Server/TaleWorlds.Starter.DotNetCore.dll" }) Put(f, "");
            foreach (var m in new[] { "Native", "SandBoxCore", "SandBox", "Coop", "DedicatedServer.Windows" })
                Put($"server/engine/Modules/{m}/SubModule.xml", $"<Module><Name value='{m}'/><Id value='{m}'/><Version value='v1.5.7'/><SubModules/></Module>");
            Put("game/Modules/Native/SubModule.xml", "<Module><Name value='Native'/><Id value='Native'/><Version value='v1.5.7'/><SubModules/></Module>");
            var profile = new Profile { Name = "update-preview", DedicatedServerRoot = Path.Combine(root, "server"), GameRoot = Path.Combine(root, "game"),
                CompatGuards = false, SettingsSync = false, AutomaticCompatibility = false, GenerateWorldWithActiveMods = false };
            Assert.Empty(LaunchSession.Prepare(profile, applySideEffects: false).Refusals);
            profile.Mods = [new ProfileMod { Id = "GoneMod", Role = ServerRole.AsShipped }];
            Assert.Contains("GoneMod", Assert.Single(LaunchSession.Prepare(profile, applySideEffects: false).Refusals));
            Assert.Throws<InvalidOperationException>(() => LaunchSession.Prepare(profile));
        }
        finally { Directory.Delete(root, true); }
    }

    // ---- the next list -------------------------------------------------------------------------------------------

    private const string Hash = "c60a7c6622298b6851fedfb8523200111b9604b88829e9f84e43b3180dc5ed36";

    private static ModListFile Mods(params (string Id, string Version, string? Source)[] mods) =>
        new() { Mods = mods.Select(m => new ModListFile.ModEntry(m.Id, m.Version, m.Source, ServerRole.AsShipped, false)).ToList() };

    private static LiveServerList.Update To(int revision, params string[] downloaded) => To(revision, [], downloaded);
    private static LiveServerList.Update To(int revision, string[] rebuilt, string[] downloaded) => new("lab-rat", revision, new DateOnly(2026, 12, 28), ["Smithing is fixed."],
        "10.0.0.5:4200", "v1.5.7", WarSails: false, Password: true, downloaded.ToHashSet(), rebuilt.ToHashSet());

    private static string Item(int id) => $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}";

    private static IReadOnlyList<LiveServer> Listed() => LiveServers.Parse($$"""
        { "schemaVersion": 1, "servers": [
          { "id": "other", "name": "Other", "address": "o.example.org", "revision": 4, "mods": [ { "id": "Coop", "version": "v0.1.9", "workshopId": 5 } ] },
          { "id": "lab-rat", "name": "Lab Rat", "description": "Written by hand.", "address": "play.example.org:7210", "worldStarted": "2026-12-01", "revision": 1,
            "tryThis": ["Craft."], "changes": ["Old news."],
            "mods": [ { "id": "Coop", "version": "v0.1.9", "workshopId": 5 }, { "id": "Hats", "version": "v1.0.0", "page": "https://www.nexusmods.com/x/mods/1" },
              { "id": "Smith", "version": "v2.0.0", "gitHub": { "repo": "PlueRyvius/Smith", "tag": "v2.0.0", "asset": "s.zip", "sha256": "{{Hash}}" } } ] } ] }
        """).Servers;

    [Fact]
    public void An_update_replaces_what_the_server_runs_and_keeps_what_a_person_wrote()
    {
        var made = LiveServerList.Make(Listed(), To(2),
            Mods(("Coop", "v0.1.10", Item(5)), ("Hats", "v1.1.0", null), ("Smith", "v2.0.0", null), ("ModderLords.Compat", "v0.1.70", null)), []);
        Assert.Empty(made.Problems);
        var servers = LiveServers.Parse(made.Json).Servers;
        Assert.Equal(["live:other", "live:lab-rat"], servers.Select(s => s.Id));
        Assert.Equal(4, servers[0].Revision);
        var s = servers[1];
        Assert.Equal(("Lab Rat", "Written by hand.", "play.example.org:7210", "2026-12-01", 2, "2026-12-28", true),
            (s.Name, s.Description, s.Address, s.WorldStarted, s.Revision, s.RevisionDate, s.Password));
        Assert.Equal(["Smithing is fixed."], s.Changes);
        Assert.Equal(["Craft."], s.TryThis);
        Assert.Equal(["Coop v0.1.10", "Hats v1.1.0", "Smith v2.0.0", "ModderLords.Compat v0.1.70"], s.Mods.Select(m => $"{m.Id} {m.Version}"));
        Assert.Equal(5ul, s.Mods[0].WorkshopId);
        Assert.NotNull(s.Mods[1].Page);
        Assert.Equal("v2.0.0", s.Mods[2].GitHub!.Tag);
    }

    [Fact]
    public void What_it_cannot_know_is_said_instead_of_guessed()
    {
        // From ModderLords' own store, so the Workshop link is not where this version came from.
        var made = LiveServerList.Make(Listed(), To(2, "Smith"), Mods(("Coop", "v0.1.9", Item(5)), ("Smith", "v2.1.0", Item(6))), []);
        Assert.Contains(made.Problems, p => p.Contains("Smith v2.1.0"));
        Assert.Contains(made.Problems, p => p.Contains("would refuse"));

        var release = new VerifiedMod { Id = "Smith", Version = "v2.1.0", GitHub = new() { Repo = "PlueRyvius/Smith", Tag = "v2.1.0", Asset = "s.zip", Sha256 = Hash } };
        made = LiveServerList.Make(Listed(), To(2, "Smith"), Mods(("Coop", "v0.1.9", Item(5)), ("Smith", "v2.1.0", Item(6))), [release]);
        Assert.Empty(made.Problems);
        Assert.Equal("v2.1.0", LiveServers.Parse(made.Json).Servers[1].Mods[1].GitHub!.Tag);
    }

    [Fact]
    public void A_new_build_of_the_same_version_does_not_keep_the_old_release()
    {
        var mods = Mods(("Coop", "v0.1.9", Item(5)), ("Smith", "v2.0.0", null));
        Assert.Empty(LiveServerList.Make(Listed(), To(2), mods, []).Problems);
        Assert.Contains(LiveServerList.Make(Listed(), To(2, ["Smith"], []), mods, []).Problems, p => p.Contains("Smith v2.0.0"));
    }

    [Fact]
    public void A_server_that_is_not_listed_yet_is_added()
    {
        var made = LiveServerList.Make([], To(1), Mods(("Coop", "v0.1.9", Item(5))), []);
        Assert.Contains("was not on the list", Assert.Single(made.Problems));
        Assert.Equal("10.0.0.5:4200", Assert.Single(LiveServers.Parse(made.Json).Servers).Address);
    }

    [Fact]
    public void The_previous_server_is_kept_beside_the_new_one()
    {
        var layout = new RemoteLayout("lab");
        var script = Scripts.Read("assemble.sh");
        Assert.Equal("/opt/modderlords/servers/lab.old", layout.PreviousServer);
        Assert.Contains("mv \"$S\" \"$S.old\"", script);
        // Nothing removes it after the new folder is in place.
        Assert.DoesNotContain("rm -rf \"$S.old\"", script[script.IndexOf("mv \"$NEW\" \"$S\"", StringComparison.Ordinal)..]);
    }
}
