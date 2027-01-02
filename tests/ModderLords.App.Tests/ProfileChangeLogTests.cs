using System.IO;
using System.Text.Json;
using Bannerlord.ModuleManager;
using ModderLords.App.ViewModels;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// What a problem report can say about a role that changed. Other tests save profiles into the same run's log, so each
/// test reads only its own profile's lines.
/// </summary>
public sealed class ProfileChangeLogTests
{
    private static Profile New() => new()
    {
        Name = "log " + Guid.NewGuid().ToString("N"),
        Mods = [new ProfileMod { Id = "BellumCivile" }, new ProfileMod { Id = "Diplomacy" }],
    };

    private static string Text()
    {
        using var file = new StreamReader(new FileStream(ProfileChangeLog.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return file.ReadToEnd();
    }

    private static List<ProfileChange> Lines(Profile profile)
    {
        return Text().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonSerializer.Deserialize<ProfileChange>(l)!).Where(l => l.Profile == Code(profile)).ToList();
    }

    private static string Code(Profile profile) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(profile.Name.ToLowerInvariant()))).ToLowerInvariant()[..8];

    [Fact]
    public void A_role_that_changed_is_logged_with_both_values_and_who_saved_it()
    {
        var profile = New();
        ProfileStore.Save(profile);
        profile.Mods[0].Role = ServerRole.DependencyOnly;
        profile.Mods[1].Enabled = false;
        ProfileStore.Save(profile);

        var lines = Lines(profile);
        Assert.Equal(["BellumCivile=Run", "Diplomacy=Run"], lines[0].On);
        var saved = lines[1];
        Assert.Equal("saved", saved.Kind);
        Assert.Equal(nameof(A_role_that_changed_is_logged_with_both_values_and_who_saved_it), saved.By);
        Assert.Equal([new ModChange("BellumCivile", "Role", "Run", "DependencyOnly"), new ModChange("Diplomacy", "Enabled", "true", "false")], saved.Mods);
        Assert.False(saved.OtherWriter);
    }

    [Fact]
    public void A_save_that_changes_nothing_adds_no_line()
    {
        var profile = New();
        ProfileStore.Save(profile);
        ProfileStore.Save(profile);
        profile.Mods[0].LastVersion = "v1.5.9";   // written down by every launch
        ProfileStore.Save(profile);
        Assert.Single(Lines(profile));
    }

    [Fact]
    public void Neither_the_profile_name_nor_the_password_is_written_down()
    {
        var profile = New();
        profile.Server.Password = "first-password";
        ProfileStore.Save(profile);
        profile.Server.Password = "second-password";
        profile.Mods.Reverse();
        ProfileStore.Save(profile);

        Assert.Equal(["order of Mods", "Server.Password"], Lines(profile).Last().Settings);
        var text = Text();
        Assert.DoesNotContain("first-password", text);
        Assert.DoesNotContain("second-password", text);
        Assert.DoesNotContain(profile.Name, text);
    }

    /// <summary>What was done, in order, with the save as the code the launch history uses, so the two line up.</summary>
    [Fact]
    public void Actions_are_logged_in_order_without_names()
    {
        var profile = New();
        ProfileStore.Save(profile);
        ProfileChangeLog.Did(profile.Name, "launch the server", saveName: "Uncle Bob's World");
        ProfileChangeLog.Did(profile.Name, "stop the server");
        var renamed = profile.Name + " again";
        Assert.Null(new MainViewModel(false).RenameNamed(profile.Name, renamed));

        var did = Lines(profile).Where(l => l.Kind == "did").ToList();
        Assert.Equal(["launch the server", "stop the server", "rename the profile"], did.Select(l => l.By));
        Assert.Equal(ModderLords.Core.Support.LaunchHistory.Code("Uncle Bob's World"), did[0].Save);
        Assert.Equal("now " + Code(new Profile { Name = renamed }), did[2].Note);
        Assert.DoesNotContain("Uncle Bob", Text());
    }

    [Fact]
    public void A_file_something_else_changed_is_marked()
    {
        var profile = New();
        ProfileStore.Save(profile);
        var path = ProfileStore.PathFor(profile.Name);
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Run\"", "\"DependencyOnly\""));
        ProfileStore.Save(profile);

        var saved = Lines(profile).Last();
        Assert.True(saved.OtherWriter);
        Assert.Contains(new ModChange("BellumCivile", "Role", "DependencyOnly", "Run"), saved.Mods!);
    }

    [Fact]
    public void An_unreadable_old_file_never_stops_a_save()
    {
        var profile = New();
        ProfileStore.Save(profile);
        File.WriteAllText(ProfileStore.PathFor(profile.Name), "not json");
        ProfileStore.Save(profile);
        Assert.Equal(2, ProfileStore.Load(profile.Name)!.Mods.Count);
    }

    [Fact]
    public void Opening_choosing_a_role_and_saving_in_the_app_all_reach_the_problem_report()
    {
        var profile = New();
        ProfileStore.Save(profile);
        var main = new MainViewModel(false);
        main.LoadProfile(profile.Name);
        main.Mods.Single(r => r.Id == "BellumCivile").RoleChoice = RoleChoice.ClientOnly;
        main.SaveProfileCommand.Execute(null);

        var lines = Lines(profile);
        Assert.Contains("BellumCivile=Run", lines.Single(l => l.Kind == "opened").On!);
        var edited = lines.Single(l => l.Kind == "edited");
        Assert.Equal("Role drop-down", edited.By);
        Assert.Equal([new ModChange("BellumCivile", "Role", "Server + Client", "Client only")], edited.Mods);
        var saved = lines.Last();
        Assert.Equal("SaveProfile", saved.By);
        Assert.Contains(new ModChange("BellumCivile", "Role", "Run", "DependencyOnly"), saved.Mods!);
        Assert.False(saved.OtherWriter);

        Assert.Contains(SupportReportService.Capture(main).Sources, s => s.Path == ProfileChangeLog.FilePath);
    }

    /// <summary>A host's world was "lost" because another save got picked while the server ran, and nothing said so.</summary>
    [Fact]
    public void Picking_another_save_is_logged_at_once_as_codes()
    {
        var profile = New();
        profile.SaveName = "Newest world";
        var host = new MainViewModel(false) { Mode = AppMode.Host, Profile = profile }.Host!;
        var rows = new[] { "Newest world", "Older world" }.Select(n => new SaveRow
        {
            Header = new Core.Saves.SaveHeader(n + ".sav", [], new Dictionary<string, string>(), "", "", "", 0, DateTime.UtcNow, 1),
        }).ToList();
        host.SelectedSave = rows[0];   // the same save: a refresh of the list, not a pick
        host.SelectedSave = rows[1];

        var line = Assert.Single(Lines(profile));
        Assert.Equal(("edited", "Saves list"), (line.Kind, line.By));
        Assert.Equal(["SaveName"], line.Settings);
        Assert.Equal(Core.Support.LaunchHistory.Code("Older world"), line.Save);
        Assert.Equal("was " + Core.Support.LaunchHistory.Code("Newest world"), line.Note);
        Assert.DoesNotContain("Older world", Text());
    }

    [Fact]
    public void Settings_outside_the_profile_are_named_and_a_long_list_is_cut()
    {
        var profile = New();
        ProfileChangeLog.SettingsChanged(profile.Name, "gameplay settings", []);
        ProfileChangeLog.SettingsChanged(profile.Name, "gameplay settings", Enumerable.Range(0, 60).Select(i => "s" + i), "server running");
        var line = Assert.Single(Lines(profile));
        Assert.Equal(ProfileChangeLog.MaxSettings + 1, line.Settings!.Count);
        Assert.Equal("and 10 more", line.Settings[^1]);
        Assert.Equal("server running", line.Note);
    }

    [Fact]
    public void Mod_settings_changed_and_cleared_with_no_server_are_logged_by_name_only()
    {
        var profile = New();
        var live = new LiveSettingsViewModel();
        live.OnProfileSelected(profile.Name);
        live.AwaySummary = !live.AwaySummary;
        live.ApplyHostOptionsCommand.Execute(null);
        live.BothPerks = !live.BothPerks;
        live.ApplyHostOptionsCommand.Execute(null);
        live.ApplyHostOptionsCommand.Execute(null);   // nothing new

        var lines = Lines(profile);
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Equal(("host options", "server not running"), (l.By, l.Note)));
        // The first Apply stores all the options; only the one that changed is named.
        Assert.EndsWith(".AwaySummary", Assert.Single(lines[0].Settings!));
        Assert.EndsWith(".BothPerks", Assert.Single(lines[1].Settings!));
    }

    [Fact]
    public void Copying_and_restoring_a_profile_are_logged()
    {
        var profile = New();
        ProfileStore.Save(profile);
        var copy = new Profile { Name = profile.Name + " copy" };
        ProfileStore.Duplicate(profile.Name, copy.Name);
        ProfileStore.Restore(ProfileStore.Delete(copy.Name)!);

        var did = Lines(copy).Where(l => l.Kind == "did").ToList();
        Assert.Equal(["copy a profile", "restore a deleted profile"], did.Select(l => l.By));
        Assert.Equal("from " + Code(profile), did[0].Note);
    }

    [Fact]
    public void An_import_of_compat_records_names_the_mods_it_changed() =>
        Assert.Equal("added A, B; updated none; kept 1", MainViewModel.ImportedRecords(new(["A", "B"], [], ["C"])));

    [Fact]
    public void Only_the_drop_down_says_a_role_was_chosen()
    {
        var row = new ModRow
        {
            Module = new DiscoveredModule("BellumCivile", "v1.5.9", "", ModuleSourceKind.Custom, new ModuleInfoExtended { Id = "BellumCivile", Name = "Bellum" }),
            Role = ServerRole.Run,
        };
        var from = new List<RoleChoice>();
        row.RoleChosen = from.Add;
        row.RoleChoice = RoleChoice.ServerAndClient;   // the same one again
        row.Role = ServerRole.AsShipped;               // set by the app
        row.RoleChoice = RoleChoice.ClientOnly;
        Assert.Equal([RoleChoice.ModDecides], from);
    }
}
