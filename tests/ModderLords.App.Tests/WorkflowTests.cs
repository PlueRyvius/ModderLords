using System.IO;
using System.Text.Json;
using System.Reflection;
using System.Runtime.ExceptionServices;
using ModderLords.App.ViewModels;
using ModderLords.Core.Compat;
using ModderLords.Core.Launch;
using ModderLords.Core.Profiles;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Support;
using ModderLords.Coop.Launch;
using Xunit;
using System.Windows.Controls;
using System.Windows.Data;

namespace ModderLords.App.Tests;

[Collection("launch history")]   // one history file a run: LaunchHistoryTests must not add launches in the middle
public class WorkflowTests
{
    [Fact]
    public void Support_destination_opens_the_issue_then_selects_the_generated_bundle()
    {
        var launcher = new FakeSupportLauncher();
        var result = new ModderLords.Core.Support.SupportBundleResult("id", @"C:\Reports\bundle.zip", null,
            123, null, [], []);

        SupportDestination.Open(result, launcher);

        Assert.Equal(["issue:" + SupportReportService.IssueUrl, @"file:C:\Reports\bundle.zip"], launcher.Actions);
    }

    private sealed class FakeSupportLauncher : ISupportDestinationLauncher
    {
        public List<string> Actions { get; } = new();
        public void SelectFile(string path) => Actions.Add("file:" + path);
        public void OpenIssueForm(string url) => Actions.Add("issue:" + url);
    }

    [Fact]
    public void Support_dialog_defaults_to_no_save_and_disables_save_attachments_while_hosting() => Sta(() =>
    {
        var save = new SupportSaveInfo(@"C:\Saves\campaign.sav", "campaign", "v1", ["Native"],
            new Dictionary<string, string>(), 1, DateTime.UtcNow, 10);
        SupportReportContext Context(bool running) => new()
        {
            Profile = new Profile(),
            Environment = new SupportEnvironment("Host", "1", "1", "1", "Windows", "X64", ".NET"),
            CatalogModules = [],
            ModuleStates = new Dictionary<string, (bool, bool, string?)>(),
            LoadOrder = [], Sources = [], Generated = [], Warnings = [],
            PathTokens = new Dictionary<string, string>(), KnownSecrets = [],
            SaveChoices = [new SupportSaveChoice("None (recommended)", null), new SupportSaveChoice("campaign", save)],
            Categories = [new SupportCategoryEstimate("Configuration", "Sanitized", 1)],
            ServerRunning = running,
        };

        var stopped = new SupportReportWindow(Context(false));
        Assert.Null(stopped.SelectedSave.Save);
        Assert.True(stopped.SaveBox.IsEnabled);
        Assert.Contains("No save is included by default", stopped.SaveNote.Text);

        var running = new SupportReportWindow(Context(true));
        Assert.Null(running.SelectedSave.Save);
        Assert.False(running.SaveBox.IsEnabled);
        Assert.Contains("Stop the server", running.SaveNote.Text);
    });

    [Fact]
    public void ExperimentalSwitchPreservesSettingsAndManualChoices() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("TestMod");
        var vm = fixture.ViewModel(); vm.Rescan(); vm.Mode = AppMode.Host;
        vm.Profile.SettingsSync = true;
        var row = vm.Mods.Single(m => m.Id == "TestMod");
        row.ServerAuthoritative = true;
        Assert.False(vm.ExperimentalCompat);
        Assert.False(vm.ShowExperimentalCompat);
        Assert.True(vm.Host!.ClientProfile.SettingsSync);
        vm.ExperimentalCompat = true;
        Assert.True(vm.ShowExperimentalCompat);
        vm.ExperimentalCompat = false;
        Assert.True(vm.Profile.SettingsSync);
        Assert.True(row.ServerAuthoritative);
    });

    [Fact]
    public void EmbeddedWindowIconDecodesAtEveryOriginalSize() => Sta(() =>
    {
        var resources = new System.Resources.ResourceManager("ModderLords.g", typeof(MainViewModel).Assembly);
        using var stream = resources.GetStream("appicon.ico");
        Assert.NotNull(stream);
        var icon = new System.Windows.Media.Imaging.IconBitmapDecoder(stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        Assert.Equal(new[] { 16, 24, 32, 48, 64, 128, 256 }, icon.Frames.Select(f => f.PixelWidth));
        foreach (var frame in icon.Frames)
        {
            var stride = (frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8;
            frame.CopyPixels(new byte[stride * frame.PixelHeight], stride, 0);
        }
    });

    [Fact]
    public void SaveKeepsTheProfileSelectedInTheBoundDropdown() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        var profile = vm.Profile;
        var path = ProfileStore.PathFor(profile.Name);
        Assert.False(File.Exists(path)); // The test owns only this generated profile file.
        vm.ProfileNames.Add(profile.Name);
        vm.SelectedProfileName = profile.Name;
        var dropdown = new ComboBox { DataContext = vm };
        dropdown.SetBinding(ComboBox.ItemsSourceProperty, new Binding(nameof(vm.ProfileNames)));
        dropdown.SetBinding(ComboBox.SelectedItemProperty, new Binding(nameof(vm.SelectedProfileName)) { Mode = BindingMode.TwoWay });
        Assert.Equal(profile.Name, dropdown.SelectedItem);
        try
        {
            vm.SaveProfileCommand.Execute(null);
            Assert.True(File.Exists(path));
            Assert.Equal(profile.Name, vm.SelectedProfileName);
            Assert.Equal(profile.Name, dropdown.SelectedItem);
            Assert.Same(profile, vm.Profile);
            vm.SaveProfileCommand.Execute(null);
            Assert.Equal(profile.Name, dropdown.SelectedItem);
        }
        finally
        {
            BindingOperations.ClearAllBindings(dropdown);
            if (File.Exists(path)) File.Delete(path);
        }
    });

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "UI test did not finish");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ModderLords-ui-tests", Guid.NewGuid().ToString("N"));
        public Fixture()
        {
            // Without this the scan walks this machine's real Steam Workshop, so a fixture that means to describe
            // three modules describes however many the developer happens to have installed — and the same test
            // passes here and fails on a build agent.
            GamePaths.SteamLibrariesOverride = () => [Path.Combine(Root, "no-steam")];
            Directory.CreateDirectory(GamePaths.ClientBin(Root));
            File.WriteAllText(Path.Combine(GamePaths.ClientBin(Root), "Bannerlord.exe"), "fixture only");
            Module("Native"); Module("SandBoxCore"); Module("Sandbox");
        }
        public void Module(string id)
        {
            var folder = Path.Combine(Root, "Modules", id);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"<Module><Name value='{id}'/><Id value='{id}'/><Version value='v1.0.0'/><SubModules/></Module>");
        }
        /// <summary>A copy of a mod anywhere under the fixture, with the given top-level folders inside it.</summary>
        public string Copy(string relativeFolder, string id, params string[] folders)
        {
            var folder = Path.Combine(Root, relativeFolder);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"<Module><Name value='{id}'/><Id value='{id}'/><Version value='v1.0.0'/><SubModules/></Module>");
            foreach (var f in folders) Directory.CreateDirectory(Path.Combine(folder, f));
            return folder;
        }
        public MainViewModel ViewModel() => new(false)
        {
            Profile = new Profile { Name = "ui-test-" + Guid.NewGuid().ToString("N"), GameRoot = Root,
                DedicatedServerRoot = Path.Combine(Root, "no-server"), ClientOfficialModules = ["Native", "SandBoxCore", "Sandbox"] },
            // Never this PC's own cached crash counts: a test gets the ones it sets.
            CrashStatsCacheFactory = () => new ModderLords.Core.Reports.CrashStatsCache(Path.Combine(Path.GetTempPath(), "ModderLords-ui-tests", "no-crash-stats"), null),
        };
        public void Dispose()
        {
            GamePaths.SteamLibrariesOverride = null;
            Directory.Delete(Root, true); // This fixture never creates links.
        }
    }

    [Fact]
    public void TestsTabListsEveryModuleWithTheCoreChecksAlwaysOn() => Sta(() =>
    {
        using var fixture = new Fixture();
        var tests = fixture.ViewModel().Tests;
        Assert.Equal("core", tests.Modules[0].Id);
        Assert.True(tests.Modules[0].IsPicked);
        Assert.False(tests.Modules[0].CanPick);
        Assert.Contains(tests.Modules, m => m.Id == "stash" && !m.IsPicked && m.CanPick);
    });

    [Fact]
    public void TestsTabRefusesUnsavedChangesAndCoopWithoutATestWorld() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        vm.IsDirty = true;
        vm.Tests.RunCommand.ExecuteAsync(null).Wait();
        Assert.Contains("Save the profile first", vm.Tests.Headline);

        // Coop steps change the world, so a run never uses the profile's own campaign.
        vm.IsDirty = false;
        vm.Tests.IsCoop = true;
        vm.Tests.RunCommand.ExecuteAsync(null).Wait();
        Assert.Contains("Pick a test world", vm.Tests.Headline);
        Assert.False(vm.Tests.IsTesting);
    });

    [Fact]
    public void ProfilesWindowFindsByModMovesToGroupsAndPins() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("TestMod");
        var vm = fixture.ViewModel();
        vm.Rescan();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var a = $"ui-pm-a-{stamp}";
        var b = $"ui-pm-b-{stamp}";
        // The same game folder as the open profile: the window reuses its scan rather than starting another.
        ProfileStore.Save(new Profile { Name = a, GameRoot = vm.Profile.GameRoot, Mods = [new() { Id = "TestMod" }, new() { Id = "CoopNightly" }] });
        ProfileStore.Save(new Profile { Name = b, GameRoot = vm.Profile.GameRoot, Mods = [new() { Id = $"Missing{stamp}" }] });
        try
        {
            var profiles = new ProfilesViewModel(vm);
            profiles.Search = stamp;
            Assert.Equal([a, b], profiles.Rows.Select(r => r.Name));

            // The search matches mods too, and the status says what this PC lacks.
            profiles.Search = $"Missing{stamp}";
            var rowB = Assert.Single(profiles.Rows);
            Assert.Equal(ProfileStatus.Missing, rowB.Status);
            Assert.Equal("1 missing", rowB.StatusText);

            profiles.Search = a;
            var rowA = Assert.Single(profiles.Rows);
            Assert.True(rowA.HasCoop);

            profiles.MoveTo(rowA, $"Group {stamp}");
            profiles.TogglePinCommand.Execute(profiles.Rows.Single());
            var saved = ProfileStore.Load(a)!;
            Assert.Equal($"Group {stamp}", saved.Group);
            Assert.True(saved.Pinned);
            Assert.Contains(profiles.Groups, g => g.Key == $"Group {stamp}" && g.Count == 1);
            Assert.Contains(a, vm.QuickSwitchLists().Pinned);
        }
        finally
        {
            ProfileStore.Delete(a, keepCopy: false);
            ProfileStore.Delete(b, keepCopy: false);
        }
    });

    [Fact]
    public void GroupsRenameAndDeleteWithoutLosingProfilesAndADeletedProfileComesBack() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var name = $"ui-pm-g-{stamp}";
        var group = $"Group {stamp}";
        ProfileStore.Save(new Profile { Name = name, GameRoot = vm.Profile.GameRoot, Group = group });
        string? deletedFolder = null;
        try
        {
            var profiles = new ProfilesViewModel(vm) { AskName = (_, _, _, _) => group + " renamed", ConfirmDelete = _ => true };
            profiles.RenameGroupCommand.Execute(profiles.Groups.Single(g => g.Key == group));
            Assert.Equal(group + " renamed", ProfileStore.Load(name)!.Group);
            Assert.DoesNotContain(profiles.Groups, g => g.Key == group);

            // Deleting a group keeps its profiles, in Ungrouped.
            profiles.DeleteGroupCommand.Execute(profiles.Groups.Single(g => g.Key == group + " renamed"));
            Assert.Equal("", ProfileStore.Load(name)!.Group);
            Assert.True(ProfileStore.Exists(name));

            // A deleted profile waits in Recently deleted, and Restore brings it back.
            profiles.Search = name;
            profiles.DeleteCommand.Execute(profiles.Rows.Single());
            Assert.False(ProfileStore.Exists(name));
            profiles.Search = "";
            profiles.SelectedGroup = profiles.Groups.Single(g => g.Key == ProfileGroupRow.DeletedKey);
            var deleted = profiles.Rows.First(r => r.Name == name);
            deletedFolder = deleted.DeletedFolder;
            profiles.RestoreCommand.Execute(deleted);
            Assert.True(ProfileStore.Exists(name));
            Assert.False(Directory.Exists(deletedFolder));
        }
        finally
        {
            ProfileStore.Delete(name, keepCopy: false);
            if (deletedFolder is not null && Directory.Exists(deletedFolder)) Directory.Delete(deletedFolder, true);
        }
    });

    [Fact]
    public void AVerifiedProfileIsUsedThroughItsOwnFileFetchesWhatIsMissingAndKeepsItsModsUnderTheBadge() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("Shared");
        var vm = fixture.ViewModel();
        vm.Rescan();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var name = $"ui-verified-{stamp}";
        var entry = new VerifiedProfile
        {
            Id = $"v-{stamp}", Name = name, Game = "v1.4.8",
            Mods =
            [
                new() { Id = "Shared", Version = "v1.0.0", WorkshopId = 1 },
                new() { Id = $"Mine{stamp}", Version = "v2.0.0", WorkshopId = 2, GitHub = new() { Repo = "PlueRyvius/Mine", Tag = "v2.0.0", Asset = "Mine.zip", Sha256 = new string('a', 64) } },
                new() { Id = $"Theirs{stamp}", Version = "v3.0.0", WorkshopId = 3 },
            ],
            Verifications = [new() { Level = VerificationLevel.Gold, Date = "2026-11-08", Tests = "core" }],
        };
        VerifiedProfiles.Override = new VerifiedProfileList([entry], false, []);
        string? copy = null;
        try
        {
            var profiles = new ProfilesViewModel(vm);
            var verified = profiles.Groups.Single(g => g.Key == ProfileGroupRow.VerifiedKey);
            Assert.Equal(1, verified.Count);
            profiles.SelectedGroup = verified;
            var row = Assert.Single(profiles.Rows);
            Assert.Equal((ProfileStatus.Missing, "2 missing", "Verified by ModderLords"), (row.Status, row.StatusText, row.Badge));
            Assert.False(row.CanEdit);
            Assert.Contains(row.ModLines, l => l.Contains($"Mine{stamp}") && l.Contains("from GitHub"));

            // Get missing mods: the maintainer's release from GitHub, the other mod from the Workshop.
            var gitHub = new List<string>();
            var workshop = new List<ulong>();
            profiles.DownloadFromGitHub = mods => { gitHub.AddRange(mods.Select(m => m.Id)); return false; };
            profiles.SubscribeFromWorkshop = items => { workshop.AddRange(items.Select(i => i.WorkshopId)); return false; };
            profiles.GetMissingCommand.Execute(row);
            Assert.Equal([$"Mine{stamp}"], gitHub);
            Assert.Equal([3UL], workshop);

            // Use writes a profile file of its own, tied to the entry, with this PC's game folder.
            profiles.UseCommand.Execute(row);
            Assert.Equal(name, vm.Profile.Name);
            var saved = ProfileStore.Load(name)!;
            Assert.Equal((entry.Id, vm.Profile.GameRoot), (saved.VerifiedId, saved.GameRoot));
            Assert.Equal(entry.Mods.Select(m => m.Id), saved.Mods.Select(m => m.Id));

            // A change to its mods is saved as a copy of the user's own; the verified file stays as verified.
            vm.Profile.Mods[0].Enabled = false;
            vm.AskOwnCopyName = _ => copy = $"{name} mine";
            Assert.True(vm.KeepVerifiedModsUnchanged());
            Assert.Equal((copy, (string?)null), (vm.Profile.Name, vm.Profile.VerifiedId));
            Assert.True(ProfileStore.Load(name)!.Mods.All(m => m.Enabled));
        }
        finally
        {
            VerifiedProfiles.Override = null;
            ProfileStore.Delete(name, keepCopy: false);
            if (copy is not null) ProfileStore.Delete(copy, keepCopy: false);
        }
    });

    /// <summary>
    /// A server that crashes sends one report, with the mods in load order; unticking the Server tab's checkbox sends
    /// nothing. Reports are on until someone turns them off.
    /// </summary>
    [Fact]
    public void ACrashIsReportedUnlessTheHostTurnedReportsOff() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("CrashyMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.Mods.Single(m => m.Id == "CrashyMod").Enabled = true;
        var client = ClientLaunchSession.Prepare(vm.Profile);
        var paths = ServerPaths.Create(vm.Profile.DedicatedServerRoot!, fixture.Root, fixture.Root);
        var selections = client.Modules.Selections;
        var prepared = new LaunchSession.Prepared(paths, client.Catalog, selections, client.Order,
            OverlayPlanner.Plan(Path.Combine(fixture.Root, "overlay"), paths.ModulesRoot, selections),
            new LaunchPlan { Paths = paths, ModuleIds = client.Order.ModuleIds }, []);
        vm.Mode = AppMode.Host;
        var sent = new List<ModderLords.Core.Reports.ServerReport>();
        vm.Host!.SendServerReport = r => { sent.Add(r); return Task.FromResult(new ModderLords.Core.Reports.ServerReportResult(true, "sent")); };
        ModderLords.Core.Reports.ServerSessionWatch Crashed()
        {
            var w = new ModderLords.Core.Reports.ServerSessionWatch();
            w.Observe("[DedicatedServer] SERVING");
            w.Observe("System.NullReferenceException: Object reference not set");
            w.Observe("   at CrashyMod.Behavior.Tick()");
            return w;
        }

        Assert.True(vm.SendServerReports);
        vm.Host.ReportSession(Crashed(), 3, TimeSpan.FromMinutes(5), prepared)!.Wait();
        var report = Assert.Single(sent);
        Assert.Equal("crash", report.Kind);
        Assert.Equal(client.Order.ModuleIds, report.Mods.Select(m => m.Id));
        Assert.Equal("v1.0.0", report.Mods.Single(m => m.Id == "CrashyMod").Version);

        // A mod that threw while loading: the report has the type the engine's log gave, and nothing of its message.
        var load = ServerLoadFailure.For(ModderLords.Core.Support.SubModuleLoadFailure.Parse(
            @"[17:02:54.594] OnSubModuleLoad failed for Crashy (CrashyMod.dll): DirectoryNotFoundException: Could not find a part of the path 'C:\Users\someone\x.xml'.")!, selections);
        vm.Host.ReportSession(new(), unchecked((int)0xE0434352), TimeSpan.FromSeconds(6), prepared, load)!.Wait();
        Assert.Equal(("failed-start", "DirectoryNotFoundException"), (sent[1].Kind, sent[1].Signature!.Type));
        Assert.Empty(sent[1].Signature!.Frames);

        // The same while a new world is being made; not when it ran out of time, gave up by itself (12) or began serving.
        WorldCreationFailedException Failed(int code, bool timedOut = false) => new(code, timedOut, TimeSpan.FromSeconds(6), load);
        vm.Host.ReportCreation(new(), Failed(unchecked((int)0xE0434352)), prepared)!.Wait();
        Assert.Equal(("failed-start", "DirectoryNotFoundException", 6), (sent[2].Kind, sent[2].Signature!.Type, sent[2].SessionSeconds));
        Assert.Null(vm.Host.ReportCreation(new(), Failed(-1, timedOut: true), prepared));
        Assert.Null(vm.Host.ReportCreation(new(), Failed(12), prepared));
        Assert.Null(vm.Host.ReportCreation(Crashed(), Failed(3), prepared));

        vm.SendServerReports = false;
        Assert.Null(vm.Host.ReportSession(Crashed(), 3, TimeSpan.FromMinutes(5), prepared));
        Assert.Null(vm.Host.ReportCreation(new(), Failed(3), prepared));
        Assert.Equal(3, sent.Count);
    });

    private static void Pump() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

    /// <summary>
    /// A clean stop after serving is counted, with no question asked. A crash whose report the worker gave an id asks
    /// whether to send the logs too, and nothing is uploaded until the host says Yes; No sends nothing.
    /// </summary>
    [Fact]
    public void A_clean_session_is_counted_and_a_crash_asks_before_sending_its_logs() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("CrashyMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.Mods.Single(m => m.Id == "CrashyMod").Enabled = true;
        var client = ClientLaunchSession.Prepare(vm.Profile);
        var paths = ServerPaths.Create(vm.Profile.DedicatedServerRoot!, fixture.Root, fixture.Root);
        var selections = client.Modules.Selections;
        var prepared = new LaunchSession.Prepared(paths, client.Catalog, selections, client.Order,
            OverlayPlanner.Plan(Path.Combine(fixture.Root, "overlay"), paths.ModulesRoot, selections),
            new LaunchPlan { Paths = paths, ModuleIds = client.Order.ModuleIds }, []);
        vm.Mode = AppMode.Host;
        var host = vm.Host!;
        var sent = new List<ModderLords.Core.Reports.ServerReport>();
        host.SendServerReport = r =>
        {
            sent.Add(r);
            return Task.FromResult(new ModderLords.Core.Reports.ServerReportResult(true, "sent", r.CanTakeLogs ? "7k2m-q9xd-0hfa-3wvz" : null));
        };
        var uploads = new List<string>();
        host.UploadCrashLogs = id => { uploads.Add(id); return Task.FromResult(new ModderLords.Core.Reports.BundleUploadResult(true, "sent", id)); };

        var quiet = new ModderLords.Core.Reports.ServerSessionWatch();
        quiet.Observe("[DedicatedServer] SERVING");
        quiet.Observe("[ModderLords] perf players count=3");
        host.ReportSession(quiet, 0, TimeSpan.FromHours(2), prepared)!.Wait();
        Pump();
        Assert.Equal("clean", Assert.Single(sent).Kind);
        Assert.Equal(3, sent[0].PeakPlayers);
        Assert.False(host.HasCrashLogsOffer);
        Assert.Contains(host.Console, l => l.Text.Contains("Counted this clean session"));

        ModderLords.Core.Reports.ServerSessionWatch Crashed()
        {
            var w = new ModderLords.Core.Reports.ServerSessionWatch();
            w.Observe("[DedicatedServer] SERVING");
            w.Observe("System.NullReferenceException: Object reference not set");
            w.Observe("   at CrashyMod.Behavior.Tick()");
            return w;
        }
        host.ReportSession(Crashed(), 3, TimeSpan.FromMinutes(5), prepared)!.Wait();
        Pump();
        Assert.True(host.HasCrashLogsOffer);
        Assert.Contains("Send the logs for this crash too?", host.CrashLogsOffer);
        Assert.Empty(uploads);

        host.DeclineCrashLogsCommand.Execute(null);
        Assert.False(host.HasCrashLogsOffer);
        host.SendCrashLogsCommand.ExecuteAsync(null).Wait();
        Assert.Empty(uploads);   // No means no, even if the command runs afterwards

        host.ReportSession(Crashed(), 3, TimeSpan.FromMinutes(5), prepared)!.Wait();
        Pump();
        host.SendCrashLogsCommand.ExecuteAsync(null).Wait();
        Assert.Equal(["7k2m-q9xd-0hfa-3wvz"], uploads);
        Assert.False(host.HasCrashLogsOffer);
        Assert.Contains(host.Console, l => l.Text.Contains("Sent the logs for this crash (id 7k2m-q9xd-0hfa-3wvz)"));
    });

    /// <summary>
    /// The player's side: a refused join is reported once per set of differences, and the player's own game crashing
    /// is reported from its logs and, in Host mode, asks about the logs like a server crash. Reports off sends neither.
    /// </summary>
    [Fact]
    public void Refused_joins_and_game_crashes_are_reported_once_and_only_with_reports_on() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("CrashyMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.Mods.Single(m => m.Id == "CrashyMod").Enabled = true;
        var client = ClientLaunchSession.Prepare(vm.Profile);
        var paths = ServerPaths.Create(vm.Profile.DedicatedServerRoot!, fixture.Root, fixture.Root);
        var selections = client.Modules.Selections;
        var prepared = new LaunchSession.Prepared(paths, client.Catalog, selections, client.Order,
            OverlayPlanner.Plan(Path.Combine(fixture.Root, "overlay"), paths.ModulesRoot, selections),
            new LaunchPlan { Paths = paths, ModuleIds = client.Order.ModuleIds }, []);
        vm.Mode = AppMode.Host;
        var host = vm.Host!;
        var sent = new List<ModderLords.Core.Reports.ServerReport>();
        host.SendServerReport = r =>
        {
            sent.Add(r);
            return Task.FromResult(new ModderLords.Core.Reports.ServerReportResult(true, "sent", r.CanTakeLogs ? "7k2m-q9xd-0hfa-3wvz" : null));
        };

        var line = "[21:10:03 WRN] Join validation denied for peer 3 (203.0.113.42:51234): ModuleValidation; client build a, server build a; " +
                   "Wrong version of module 'Crashy' (CrashyMod) detected. Server uses 'v1.0.0', client uses 'v0.9.0'.";
        var mismatches = ModderLords.Core.Reports.JoinRefusalWatch.Observe(line)!;
        host.ReportJoinRefused(mismatches, TimeSpan.FromMinutes(30), prepared)!.Wait();
        Assert.Null(host.ReportJoinRefused(mismatches, TimeSpan.FromMinutes(31), prepared));   // the same player trying again
        Pump();
        var refused = Assert.Single(sent);
        Assert.Equal("join-refused", refused.Kind);
        Assert.Equal(new ModderLords.Core.Reports.ReportedMismatch("CrashyMod", "v1.0.0", "v0.9.0"), Assert.Single(refused.Mismatches!));
        Assert.Equal(client.Order.ModuleIds, refused.Mods.Select(m => m.Id));
        Assert.False(host.HasCrashLogsOffer);
        Assert.Contains(host.Console, l => l.Text.Contains("could not join because their mods differ (CrashyMod)"));

        // Refused with matching lists: the server lists the mod but does not run it.
        var off = selections.Select(s => s.Module.Id == "CrashyMod" ? s with { Role = ServerRole.DependencyOnly } : s).ToList();
        var typed = ModderLords.Core.Reports.JoinRefusalWatch.ObserveAny("[Coop] Join validation denied for peer 0 (203.0.113.42:51234): ModuleValidation; client build a, server build a; " +
            "This client syncs kingdom decision type 'CrashyMod.PactDecision', but the server does not.")!;
        host.SayCodeMissing(typed, off);
        host.SayCodeMissing(typed, off);
        Pump();
        Assert.Single(host.Console, l => l.Text.Contains("CrashyMod is set to Client only") && l.Text.Contains("Set CrashyMod to Server + Client"));

        // The same launch in the history: roles, the save as a code, and how it went from the server's own lines.
        vm.Profile.SaveName = "My Secret Save";
        var before = LaunchHistory.Load().Select(l => l.Id).ToHashSet();
        host.BeginHistory(prepared with { Selections = off }, vm.Profile, false);
        host.ObserveHistory("[DedicatedServer] SERVING");
        host.NoteRefused(typed);
        host.ObserveHistory("[DedicatedServer] player entered the campaign: peer 1");
        host.EndHistory(LaunchEnd.Stopped, 0, TimeSpan.FromMinutes(12));
        host.HistoryWritten.Wait();
        var launch = Assert.Single(LaunchHistory.Load(), l => !before.Contains(l.Id) && l.Save == LaunchHistory.Code("My Secret Save"));
        Assert.Equal(("DependencyOnly", "v1.0.0"), (launch.Mods.Single(m => m.Id == "CrashyMod").Role, launch.Mods.Single(m => m.Id == "CrashyMod").Version));
        Assert.True(launch.Served && launch.PlayerOnMap && launch.Worked);
        Assert.Equal((1, 720), (launch.Refused, launch.Seconds!.Value));
        Assert.Contains("CrashyMod", Assert.Single(launch.RefusedOver));
        // The next launch of that save runs the mod's code again and is refused: the Console says what differs, once.
        host.BeginHistory(prepared with { Selections = selections.Select(s => s with { Role = ServerRole.Run }).ToList() }, vm.Profile, false);
        host.NoteRefused(typed);
        host.NoteRefused(typed);
        host.HistoryWritten.Wait();
        Pump();
        Assert.Single(host.Console, l => l.Text.Contains("CrashyMod went from Client only to Server + Client."));
        Assert.Single(host.Console, l => l.Text.Contains("worked: a player reached the map. Since then:"));
        Assert.DoesNotContain("Secret", File.ReadAllText(LaunchHistory.FilePath));
        Assert.DoesNotContain("203.0.113", File.ReadAllText(LaunchHistory.FilePath));
        for (var i = 0; i < 10; i++)
            host.ReportJoinRefused([new("Other" + i, "1", "2")], TimeSpan.FromMinutes(40), prepared)?.Wait();
        Assert.Equal(HostViewModel.MaxJoinRefusalReports, sent.Count);

        var logs = Path.Combine(fixture.Root, "game-logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "watchdog_log_4242.txt"), "Crash occurred\nExceptionCode: 0xC0000005\n");
        File.WriteAllLines(Path.Combine(logs, "rgl_log_4242.txt"), ["[1] System.NullReferenceException: x", "[1]    at CrashyMod.Behavior.Tick()"]);
        var mods = MainViewModel.GameReportMods(client);
        Assert.Null(MainViewModel.GameCrashReport(4242, 0, TimeSpan.FromMinutes(5), Path.Combine(fixture.Root, "nothing"), new(null, null, null), mods));
        var crash = MainViewModel.GameCrashReport(4242, 0, TimeSpan.FromMinutes(5), logs, new("1.14.0", null, null), mods)!;
        Assert.Equal("game-crash", crash.Kind);
        Assert.Equal("CrashyMod.Behavior.Tick()", Assert.Single(crash.Signature!.Frames));
        Assert.Equal("v1.0.0", crash.Mods.Single(m => m.Id == "CrashyMod").Version);

        sent.Clear();
        vm.ReportGameCrash(crash)!.Wait();
        Pump();
        Assert.Equal("game-crash", Assert.Single(sent).Kind);
        Assert.True(host.HasCrashLogsOffer);
        Assert.Contains("game crash", host.CrashLogsOffer);

        vm.SendServerReports = false;
        Assert.Null(vm.ReportGameCrash(crash));
        Assert.Null(host.ReportJoinRefused([new("New", "1", "2")], TimeSpan.Zero, prepared));
        Assert.Single(sent);
    });

    /// <summary>The crash-logs banner, laid out off screen; MODDERLORDS_SNAPSHOT_DIR saves a picture of it.</summary>
    [Fact]
    public void The_crash_logs_banner_asks_with_two_buttons() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        vm.Mode = AppMode.Host;
        vm.Host!.OfferCrashLogs("7k2m-q9xd-0hfa-3wvz", "crash");
        var banner = new ModderLords.App.Controls.CrashLogsBanner { DataContext = vm.Host };
        const int width = 900, height = 70;
        banner.Measure(new System.Windows.Size(width, height));
        banner.Arrange(new System.Windows.Rect(0, 0, width, height));
        banner.UpdateLayout();
        Pump();
        var buttons = Descendants<Button>(banner).Select(b => b.Content as string).ToList();
        Assert.Equal(["Send the logs", "No"], buttons);
        Assert.Contains(Descendants<TextBlock>(banner), t => t.Text.Contains("Send the logs for this crash too?"));
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir)
            Snapshot(banner, width, height, Path.Combine(dir, "crash-logs-banner.png"));
    });

    private static ModderLords.Core.Reports.CrashStats WeekOfCrashes(params ModderLords.Core.Reports.CrashStatsModSet[] sets) =>
        new(new ModderLords.Core.Reports.CrashStatsFile("2026-11-25", 7, new(12, 40, 0.3),
            [new("Diplomacy", "v1.0.0", 9, 12, 0, null, new("System.NullReferenceException", "Diplomacy.Behaviors.WarBehavior.Tick()")),
             new("Native", "v1.0.0", 9, 12, 0, null, null)], sets), DateTime.UtcNow);

    /// <summary>The public crash counts put an advisory note on a mod's row in Host mode, and never in Player mode.</summary>
    [Fact]
    public void A_mod_that_crashed_in_several_mod_sets_gets_an_advisory_note_in_Host_mode() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("Diplomacy");
        fixture.Module("Calm");
        var vm = fixture.ViewModel();
        vm.Rescan();
        vm.CrashStats = WeekOfCrashes();
        Assert.All(vm.Mods, r => Assert.Null(r.CrashNote)); // Player mode: the counts are servers'

        vm.Mode = AppMode.Host;
        var diplomacy = vm.Mods.Single(r => r.Id == "Diplomacy");
        Assert.Equal(new ModderLords.Core.Reports.CrashModNote(9, 12, "Diplomacy.Behaviors.WarBehavior.Tick"), diplomacy.CrashNote);
        Assert.StartsWith("crashed in 9 mod sets this week", diplomacy.Notes);
        Assert.Contains("Crashed in 9 mod sets this week, mostly in Diplomacy.Behaviors.WarBehavior.Tick.", diplomacy.NotesTip);
        Assert.Contains("Advisory only", diplomacy.NotesTip);
        Assert.DoesNotContain("server", diplomacy.NotesTip, StringComparison.OrdinalIgnoreCase);
        Assert.Null(vm.Mods.Single(r => r.Id == "Calm").CrashNote);
        Assert.Null(vm.Mods.Single(r => r.Id == "Native").CrashNote); // the game's own modules are in every set
        Assert.Null(vm.Mods.Single(r => r.Id == "Calm").NotesTip);
        Assert.False(vm.IsDirty, "a note is not an edit");
    });

    /// <summary>
    /// A mod nobody has recorded gets the launcher's own verdict once the background scan reaches it: a data-only mod
    /// "Likely works (auto)", the same mod with a crash note this week "Unknown (auto)", and a record always wins.
    /// </summary>
    [Fact]
    public void A_mod_with_no_record_gets_the_auto_verdict_and_a_record_replaces_it() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("Diplomacy");
        fixture.Module("Calm");
        var vm = fixture.ViewModel();
        vm.Mode = AppMode.Host;
        vm.Rescan();
        var calm = vm.Mods.Single(r => r.Id == "Calm");
        var diplomacy = vm.Mods.Single(r => r.Id == "Diplomacy");
        var until = DateTime.UtcNow.AddSeconds(20);
        while ((calm.AutoCompat is null || diplomacy.AutoCompat is null) && DateTime.UtcNow < until) { Pump(); Thread.Sleep(20); }

        Assert.Equal("Likely works (auto)", calm.CompatText);
        Assert.True(calm.IsAutoCompat);
        Assert.Contains("Data only", calm.CompatTip);
        Assert.Contains("not tested by anyone", calm.CompatTip);

        vm.CrashStats = WeekOfCrashes();
        Assert.Equal("Unknown (auto)", diplomacy.CompatText);
        Assert.Contains("Crashed in 9 mod sets this week", diplomacy.CompatTip);

        // A record, even one that knows nothing, is somebody's and wins.
        calm.Compat = new CompatBadge(CompatVerdict.Broken, false, CompatSource.Local, new CompatRecord { Id = "Calm", Verdict = CompatVerdict.Broken });
        Assert.Equal("Broken", calm.CompatText);
        Assert.False(calm.IsAutoCompat);
        Assert.False(vm.IsDirty, "a verdict is not an edit");
    });

    /// <summary>The mod-set note: only for this exact list, in load order; shown above the Mods list off screen.</summary>
    [Fact]
    public void A_mod_set_that_crashed_this_week_gets_an_advisory_banner() => Sta(() =>
    {
        ModderLords.Core.Reports.ReportedMod[] mods = [new("Native", "v1.0.0"), new("Diplomacy", "v1.0.0"), new("Coop", "v0.1.8")];
        var hash = ModderLords.Core.Reports.CrashStats.ModSetHash(mods);
        var stats = WeekOfCrashes(new ModderLords.Core.Reports.CrashStatsModSet(hash, 4, 0, null));
        var text = MainViewModel.CrashSetNoteFor(stats, mods);
        Assert.StartsWith("This exact mod set crashed 4 times this week.", text);
        Assert.Contains("Advisory only", text);
        Assert.DoesNotContain("server", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", MainViewModel.CrashSetNoteFor(stats, mods.Reverse()));
        Assert.Contains("against 30 sessions that ended cleanly", MainViewModel.CrashSetNoteFor(WeekOfCrashes(new ModderLords.Core.Reports.CrashStatsModSet(hash, 40, 30, 1.33)), mods));

        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        var note = new ModderLords.App.Controls.CrashSetNote { DataContext = vm };
        const int width = 900, height = 60;
        note.Measure(new System.Windows.Size(width, height));
        Pump();
        Assert.Equal(System.Windows.Visibility.Collapsed, note.Visibility);
        vm.CrashSetNoteText = text;
        note.Measure(new System.Windows.Size(width, height));
        note.Arrange(new System.Windows.Rect(0, 0, width, height));
        note.UpdateLayout();
        Pump();
        Assert.Equal(System.Windows.Visibility.Visible, note.Visibility);
        Assert.Contains(Descendants<TextBlock>(note), t => t.Text == text);
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir)
            Snapshot(note, width, height, Path.Combine(dir, "crash-set-note.png"));
    });

    private static IEnumerable<T> Descendants<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    /// <summary>Send uploads the same bundle as Create, but never a save and within the worker's cap.</summary>
    [Fact]
    public void Report_a_problems_upload_never_carries_a_save_and_fits_the_workers_cap() => Sta(() =>
    {
        var save = new SupportSaveInfo(@"C:\Saves\campaign.sav", "campaign", "v1", ["Native"],
            new Dictionary<string, string>(), 1, DateTime.UtcNow, 10);
        var context = new SupportReportContext
        {
            Profile = new Profile(),
            Environment = new SupportEnvironment("Host", "1", "1", "1", "Windows", "X64", ".NET"),
            CatalogModules = [],
            ModuleStates = new Dictionary<string, (bool, bool, string?)>(),
            LoadOrder = [], Sources = [], Generated = [], Warnings = [],
            PathTokens = new Dictionary<string, string>(), KnownSecrets = [],
            SaveChoices = [new SupportSaveChoice("None (recommended)", null), new SupportSaveChoice("campaign", save)],
            DefaultSaveMetadata = save,
            Categories = [new SupportCategoryEstimate("Configuration", "Sanitized", 1)],
            ServerRunning = false,
        };
        var request = SupportUpload.RequestFor(context);
        Assert.False(request.IncludeSave);
        Assert.Equal(ModderLords.Core.Reports.ServerReportClient.MaxBundleBytes, request.DiagnosticMaxBytes);

        var window = new SupportReportWindow(context);
        Assert.True(window.SendButton.IsEnabled);
        Assert.False(window.SendChosen);
        var off = new SupportReportWindow(context, canSend: false);
        Assert.False(off.SendButton.IsEnabled);
        Assert.Equal(System.Windows.Visibility.Collapsed, off.SendNote.Visibility);

        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is { Length: > 0 } dir)
            Snapshot((System.Windows.FrameworkElement)window.Content, 720, 620, Path.Combine(dir, "support-report-window.png"));
        window.Close();
        off.Close();
    });

    /// <summary>Lays out and renders an element off screen, never shown, so the test does not take the desktop.</summary>
    private static void Snapshot(System.Windows.FrameworkElement root, int width, int height, string path)
    {
        root.Measure(new System.Windows.Size(width, height));
        root.Arrange(new System.Windows.Rect(0, 0, width, height));
        root.UpdateLayout();
        Pump();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var background = new System.Windows.Media.DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new System.Windows.Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    [Fact]
    public void SwitchingProfileIsRefusedWhileTheServerRuns() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        vm.Mode = AppMode.Host;
        vm.Host!.IsRunning = true;
        Assert.False(vm.SwitchTo("some-other-profile", out var why));
        Assert.Contains("Stop the server", why);
        vm.Host.IsRunning = false;
    });

    [Fact]
    public void PlayerHostPlayerUsesClientPreviewAndKeepsSelection() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("TestMod");
        var vm = fixture.ViewModel();
        vm.Rescan();
        vm.Mods.Single(m => m.Id == "TestMod").Enabled = true;
        vm.Mode = AppMode.Host;
        Assert.NotNull(vm.Host);
        vm.Mode = AppMode.Player;
        Assert.NotNull(vm.Host); // Retaining the object must not retain host routing.
        Assert.Contains("TestMod", vm.LoadOrderPreview);
        Assert.DoesNotContain("DedicatedServer.Windows", vm.LoadOrderPreview);
        Assert.True(vm.Mods.Single(m => m.Id == "TestMod").Enabled);
        Assert.Equal("", vm.ServerRoot);
    });

    [Fact]
    public void CoopCanBeEnabledAndIncludedInPlayerLaunch() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("CoopNightly");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.Mods.Single(m => m.Id == "CoopNightly" && m.Folder.StartsWith(fixture.Root, StringComparison.OrdinalIgnoreCase)).Enabled = true;
        Assert.Contains("CoopNightly", vm.LoadOrderPreview);
        Assert.Contains("CoopNightly", ClientLaunchSession.Prepare(vm.Profile).Plan.ModuleIds);
    });

    /// <summary>
    /// The crash of 2026-09-18. Host mode has no row for Coop's server copy, and a save used to append every
    /// row-less entry to the end of the profile — walking CoopNightly past the mods that patch it. The next client
    /// launch then loaded CoopMarriage first, its Harmony patch found nothing to patch, and Bannerlord died at
    /// startup before the main menu.
    /// </summary>
    [Fact]
    public void HostModeSaveKeepsCoopsIndex() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("Bannerlord.Harmony"); fixture.Module("CoopNightly"); fixture.Module("CoopMarriage");
        var vm = fixture.ViewModel();
        vm.Profile.Mods =
        [
            new ProfileMod { Id = "CoopNightly", Enabled = true },
            new ProfileMod { Id = "CoopMarriage", Enabled = true },
        ];
        vm.Rescan();
        Assert.Equal(0, vm.Profile.Mods.FindIndex(m => m.Id == "CoopNightly"));
        var before = 0;

        // What Host mode does to the list: the server supplies Coop, so its row is not among the rows being saved.
        foreach (var row in vm.Mods.Where(r => r.Id == "CoopNightly").ToList()) vm.Mods.Remove(row);
        vm.CollectProfileFromRows();

        Assert.Equal(before, vm.Profile.Mods.FindIndex(m => m.Id == "CoopNightly"));
        Assert.True(vm.Profile.Mods.FindIndex(m => m.Id == "CoopNightly")
                  < vm.Profile.Mods.FindIndex(m => m.Id == "CoopMarriage"),
            "Coop must still load before the mod that patches it: " + string.Join(", ", vm.Profile.Mods.Select(m => m.Id)));
    });

    /// <summary>
    /// Launching the client from the Server panel builds a client list from the server's selections. Coop used to be
    /// appended to it, so a host handed their own game the server's arrangement — Coop after every mod — which is
    /// the token the 2026-09-18 crash ran with.
    /// </summary>
    [Fact]
    public void TheHostsClientLaunchPutsCoopWhereTheProfileWantsIt()
    {
        List<ProfileMod> Profile(params string[] ids) => ids.Select(id => new ProfileMod { Id = id }).ToList();

        // Profile order: Harmony, Coop, CoopMarriage. The synthesized list has the two mods; Coop goes between them.
        var mods = Profile("Bannerlord.Harmony", "CoopMarriage");
        Assert.Equal(1, HostViewModel.CoopInsertIndex(mods, Profile("Bannerlord.Harmony", "CoopNightly", "CoopMarriage"), "CoopNightly"));

        // Profile puts Coop first: nothing precedes it.
        Assert.Equal(0, HostViewModel.CoopInsertIndex(mods, Profile("CoopNightly", "Bannerlord.Harmony", "CoopMarriage"), "CoopNightly"));

        // Profile puts Coop last: so does the launch.
        Assert.Equal(2, HostViewModel.CoopInsertIndex(mods, Profile("Bannerlord.Harmony", "CoopMarriage", "CoopNightly"), "CoopNightly"));

        // A profile that never mentions Coop has said nothing, so the server's own convention stands.
        Assert.Equal(2, HostViewModel.CoopInsertIndex(mods, Profile("Bannerlord.Harmony", "CoopMarriage"), "CoopNightly"));
    }

    /// <summary>
    /// The mods list and the engine load order are computed separately, and this bug lived in the gap between them:
    /// the list said one thing and the launch token said another, with nothing asserting they agree. Every enabled
    /// row must appear in the preview, in the same relative order, or the list is lying about what will load.
    /// </summary>
    [Fact]
    public void TheModsListAndTheEnginePreviewAgree() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("CoopNightly"); fixture.Module("CoopMarriage"); fixture.Module("ZebraMod");
        var vm = fixture.ViewModel();
        vm.Profile.Mods =
        [
            new ProfileMod { Id = "CoopNightly", Enabled = true },
            new ProfileMod { Id = "CoopMarriage", Enabled = true },
            new ProfileMod { Id = "ZebraMod", Enabled = true },
        ];
        vm.Rescan();

        var preview = vm.LoadOrderPreview.ToList();
        var listed = vm.Mods.Where(r => r.Enabled && !r.IsMissing && !r.IsGameModule).Select(r => r.Id).Distinct().ToList();

        foreach (var id in listed)
            Assert.True(preview.Contains(id), $"{id} is ticked but never loads. Preview: {string.Join(", ", preview)}");

        // Same relative order, ignoring anything the preview places that the list does not show.
        var listedInPreview = preview.Where(id => listed.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.Equal(listed.Where(id => listedInPreview.Contains(id, StringComparer.OrdinalIgnoreCase)), listedInPreview);
    });

    [Fact]
    public void AnEntryWithNoRowKeepsItsIndex()
    {
        var previous = new List<ProfileMod>
        {
            new() { Id = "A" }, new() { Id = "Hidden" }, new() { Id = "B" }, new() { Id = "C" },
        };
        var rows = new List<ProfileMod> { previous[0], previous[2], previous[3] };

        var merged = MainViewModel.MergeKeepingPosition(rows, previous);

        Assert.Equal(["A", "Hidden", "B", "C"], merged.Select(m => m.Id));
    }

    [Fact]
    public void SeveralHiddenEntriesKeepTheirOrderAmongThemselves()
    {
        var previous = new List<ProfileMod>
        {
            new() { Id = "H1" }, new() { Id = "A" }, new() { Id = "H2" },
        };

        var merged = MainViewModel.MergeKeepingPosition([previous[1]], previous);

        Assert.Equal(["H1", "A", "H2"], merged.Select(m => m.Id));
    }

    /// <summary>Coop's position on a player is a choice, so the launcher offers the fix rather than making it.</summary>
    [Fact]
    public void AModThatPatchesCoopPlacedFirstIsReportedAndFixable() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("CoopMarriage"); fixture.Module("CoopNightly");
        var vm = fixture.ViewModel();
        vm.Profile.Mods =
        [
            new ProfileMod { Id = "CoopMarriage", Enabled = true },
            new ProfileMod { Id = "CoopNightly", Enabled = true },
        ];
        vm.Rescan();

        Assert.NotNull(vm.CoopOrderWarning);
        Assert.Contains("CoopMarriage", vm.CoopOrderWarning);

        vm.FixCoopOrderCommand.Execute(null);

        Assert.Null(vm.CoopOrderWarning);
        Assert.True(vm.Mods.IndexOf(vm.Mods.First(r => r.Id == "CoopNightly"))
                  < vm.Mods.IndexOf(vm.Mods.First(r => r.Id == "CoopMarriage")));
    });

    [Fact]
    public void CoopInTheRightPlaceIsNotComplainedAbout() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("CoopMarriage"); fixture.Module("CoopNightly");
        var vm = fixture.ViewModel();
        vm.Profile.Mods =
        [
            new ProfileMod { Id = "CoopNightly", Enabled = true },
            new ProfileMod { Id = "CoopMarriage", Enabled = true },
        ];
        vm.Rescan();

        Assert.Null(vm.CoopOrderWarning);
    });

    [Fact]
    public void MissingImportRemainsVisibleAndBecomesInstalledAfterRescan() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        vm.Profile.Mods.Add(new ProfileMod { Id = "PendingMod", LastVersion = "v1.0.0", DownloadUrl = "https://example.test/mod" });
        vm.Rescan();
        Assert.True(vm.Mods.Single(m => m.Id == "PendingMod").IsMissing);
        Assert.Contains(vm.Profile.EnabledMods, m => m.Id == "PendingMod");
        var plan = ClientLaunchSession.Prepare(vm.Profile).Plan;
        Assert.Contains("PendingMod", plan.MissingModules);
        Assert.Throws<InvalidOperationException>(() => ClientLaunchSession.Start(plan));
        fixture.Module("PendingMod"); vm.Rescan();
        var row = vm.Mods.Single(m => m.Id == "PendingMod");
        Assert.False(row.IsMissing); Assert.True(row.Enabled);
        Assert.Empty(ClientLaunchSession.Prepare(vm.Profile).Plan.MissingModules);
    });

    [Fact]
    public void OrdinaryCheckboxEditsRefreshShareTextImmediately() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("TestMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        var row = vm.Mods.Single(m => m.Id == "TestMod");
        row.Enabled = true;
        Assert.Contains("TestMod", vm.ClientManifestText);
        row.Enabled = false;
        Assert.DoesNotContain("TestMod", vm.ClientManifestText);
        Assert.DoesNotContain(vm.CurrentExport()!.Mods, m => m.Id == "TestMod");
        row.Enabled = true;
        Assert.Contains(vm.CurrentExport()!.Mods, m => m.Id == "TestMod");
    });

    [Fact]
    public void SharingAndClientLaunchKeepRunningSnapshotWhenEditorChanges() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("RunningMod"); fixture.Module("NextMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.Mods.Single(m => m.Id == "RunningMod").Enabled = true;
        var client = ClientLaunchSession.Prepare(vm.Profile);
        var runningProfile = ProfileStore.Snapshot(vm.Profile);
        var paths = ServerPaths.Create(vm.Profile.DedicatedServerRoot!, fixture.Root, fixture.Root);
        var selections = client.Modules.Selections;
        var prepared = new LaunchSession.Prepared(paths, client.Catalog, selections, client.Order,
            OverlayPlanner.Plan(Path.Combine(fixture.Root, "overlay"), paths.ModulesRoot, selections),
            new LaunchPlan { Paths = paths, ModuleIds = client.Order.ModuleIds }, []);
        vm.Mode = AppMode.Host;
        vm.Host!.RecordRunningSession(prepared, runningProfile);
        vm.Profile = new Profile { Name = "next-profile", GameRoot = fixture.Root,
            DedicatedServerRoot = Path.Combine(fixture.Root, "missing-server"), Mods = [new ProfileMod { Id = "NextMod" }] };
        vm.Rescan(); // Invalid next server paths must not erase the live server's snapshot.
        var export = vm.CurrentExport()!;
        Assert.Equal(runningProfile.Name, export.Name);
        Assert.Contains(export.Mods, m => m.Id == "RunningMod");
        Assert.DoesNotContain(export.Mods, m => m.Id == "NextMod");
        Assert.Contains("RunningMod", vm.ClientManifestText);
        Assert.DoesNotContain("NextMod", vm.ClientManifestText);
        var launch = vm.Host.PrepareClientLaunch();
        Assert.Contains("RunningMod", launch.Plan.ModuleIds);
        Assert.DoesNotContain("NextMod", launch.Plan.ModuleIds);
    });

    [Fact]
    public void HostWithNoServerInstalledStillListsTheGamesMods() => Sta(() =>
    {
        // A player who took only the Coop game module has no server: the Mods tab must still list the game's mods.
        using var fixture = new Fixture(); fixture.Module("PlayerMod");
        // Not this PC's own list of servers ModderLords downloaded.
        ModderLords.Core.CoopDownload.CoopInstaller.InstallsFileOverride = Path.Combine(fixture.Root, "coop-installs.json");
        ServerPaths.NightlyInstallerRootOverride = Path.Combine(fixture.Root, "no-nightly");
        try
        {
            var vm = fixture.ViewModel();
            vm.Profile.DedicatedServerRoot = null;      // a new profile: no server chosen, none found
            vm.Mode = AppMode.Host;
            vm.Rescan();
            Assert.Contains(vm.Mods, m => m.Id == "PlayerMod");
            Assert.Contains(vm.Mods, m => m.Id == "Native" && m.IsGameModule);
            Assert.NotNull(vm.ScannedCatalog);
            Assert.Equal(LaunchSession.NoServerMessage, vm.Status);
            Assert.Equal("", vm.ServerRoot);
            // The preview is a player's, from the profile's own mods: no second, "preview:" copy of the message.
            Assert.Single(vm.Messages, m => m.Contains(LaunchSession.NoServerMessage));
            vm.Mods.Single(m => m.Id == "PlayerMod").Enabled = true;
            vm.RefreshPreview();
            Assert.Contains("PlayerMod", vm.LoadOrderPreview);
            Assert.DoesNotContain(vm.Messages, m => m.StartsWith("preview:"));
        }
        finally
        {
            ModderLords.Core.CoopDownload.CoopInstaller.InstallsFileOverride = null;
            ServerPaths.NightlyInstallerRootOverride = null;
        }
    });

    [Fact]
    public void MissingDlcRequirementSurvivesRescanAndExport() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel(); vm.Profile.ClientOfficialModules.Add("NavalDLC"); vm.Rescan();
        Assert.True(vm.Mods.Single(m => m.Id == "NavalDLC").IsMissing);
        Assert.Contains("NavalDLC", vm.CurrentExport()!.ClientOfficialModules!);
        Assert.Contains("NavalDLC", ClientLaunchSession.Prepare(vm.Profile).Plan.MissingModules);
        vm.Mods.Single(m => m.Id == "NavalDLC").Enabled = false;
        Assert.DoesNotContain("NavalDLC", ClientLaunchSession.Prepare(vm.Profile).Plan.MissingModules);
    });

    [Fact]
    public void RemovingAMissingModTakesItOffTheProfileForGood() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        vm.Profile.Mods.Add(new ProfileMod { Id = "DeletedMod", LastVersion = "v1.0.0" });
        vm.Rescan();
        vm.SelectedMod = vm.Mods.Single(m => m.Id == "DeletedMod");
        Assert.True(vm.RemoveModCommand.CanExecute(null));
        vm.RemoveModCommand.Execute(null);
        Assert.DoesNotContain(vm.Mods, m => m.Id == "DeletedMod");
        Assert.True(vm.IsDirty);
        // The two things that used to bring it back: collecting rows into the profile, and the next scan.
        vm.CollectProfileFromRows();
        Assert.DoesNotContain(vm.Profile.Mods, m => m.Id == "DeletedMod");
        vm.Rescan();
        Assert.DoesNotContain(vm.Mods, m => m.Id == "DeletedMod");
        Assert.Equal(0, vm.MissingCount);
        Assert.DoesNotContain(vm.Messages, m => m.Contains("DeletedMod"));
    });

    [Fact]
    public void AnInstalledModCannotBeRemovedOnlyUnticked() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("TestMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.SelectedMod = vm.Mods.Single(m => m.Id == "TestMod");
        Assert.False(vm.RemoveModCommand.CanExecute(null));
    });

    /// <summary>
    /// Rows are rebuilt from the profile on every Rescan and the profile is rebuilt from the rows on every save, so
    /// a per-mod option that lives in only one of them is lost on the first round trip. The two folder lists must
    /// survive both directions, and the server's list in all three of its states.
    /// </summary>
    [Fact]
    public void FolderChoicesSurviveCollectAndRescan() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("Named"); fixture.Module("Nothing"); fixture.Module("NoOpinion");
        var vm = fixture.ViewModel(); vm.Rescan();
        Assert.False(vm.IsDirty);

        // None of the three is in the profile yet: setting the lists has to create the entry, not drop the edit.
        vm.SetModFolders(vm.Mods.Single(m => m.Id == "Named"), ["RuntimeDataCache", "AssetSources"], ["DsData"]);
        Assert.True(vm.IsDirty);
        Assert.Contains("RuntimeDataCache", vm.Status);
        Assert.Contains("DsData", vm.Status);
        vm.SetModFolders(vm.Mods.Single(m => m.Id == "Nothing"), [], []);
        vm.SetModFolders(vm.Mods.Single(m => m.Id == "NoOpinion"), null, null);

        void AssertKept(Profile profile)
        {
            Assert.Equal(["RuntimeDataCache", "AssetSources"], profile.Mods.Single(m => m.Id == "Named").ServerExcludedFolders);
            Assert.Equal(["DsData"], profile.Mods.Single(m => m.Id == "Named").ClientExcludedFolders);
            Assert.Empty(profile.Mods.Single(m => m.Id == "Nothing").ServerExcludedFolders!);
            // "Server only" has no record behind it, so an empty list says nothing null does not and is not stored.
            Assert.Null(profile.Mods.Single(m => m.Id == "Nothing").ClientExcludedFolders);
            Assert.Null(profile.Mods.Single(m => m.Id == "NoOpinion").ServerExcludedFolders);
            Assert.Null(profile.Mods.Single(m => m.Id == "NoOpinion").ClientExcludedFolders);
        }

        AssertKept(vm.Profile);
        vm.CollectProfileFromRows(); AssertKept(vm.Profile);
        vm.Rescan(); AssertKept(vm.Profile);
        // An unrelated edit to the same row, then the save path's collect: the lists must not be rewritten from the row.
        vm.Mods.Single(m => m.Id == "Named").Enabled = true;
        vm.CollectProfileFromRows(); AssertKept(vm.Profile);
        vm.Rescan(); vm.CollectProfileFromRows(); AssertKept(vm.Profile);
        // And through the file format the launch reads.
        AssertKept(ProfileStore.Snapshot(vm.Profile));

        // Clearing them again is an edit like any other.
        vm.SetModFolders(vm.Mods.Single(m => m.Id == "Named"), null, null);
        vm.Rescan();
        Assert.Null(vm.Profile.Mods.Single(m => m.Id == "Named").ServerExcludedFolders);
        Assert.Null(vm.Profile.Mods.Single(m => m.Id == "Named").ClientExcludedFolders);
    });

    /// <summary>Set where a server is set up: offered for a mod in Host mode, never in Player mode or for the game's own modules.</summary>
    [Fact]
    public void FolderChoicesAreAHostModeChoiceForMods() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("TestMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.SelectedMod = vm.Mods.Single(m => m.Id == "TestMod");
        Assert.False(vm.EditModFoldersCommand.CanExecute(null));

        // Setting it for a game module is refused outright rather than writing Native into Profile.Mods.
        vm.SetModFolders(vm.Mods.Single(m => m.Id == "Native"), ["ModuleData"], ["GUI"]);
        Assert.DoesNotContain(vm.Profile.Mods, m => m.Id == "Native");
    });

    /// <summary>
    /// The dialog lists the folders of the copy the row shows, and what it stores is what the launch reads. Opening
    /// it and pressing OK without touching anything is not an edit.
    /// </summary>
    [Fact]
    public void TheFoldersDialogReadsTheModsOwnFoldersAndStoresTheChoices() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Copy(Path.Combine("Modules", "FolderMod"), "FolderMod", "bin", "ModuleData", "RuntimeDataCache", "DsData");
        var vm = fixture.ViewModel(); vm.Rescan();
        var row = vm.Mods.Single(m => m.Id == "FolderMod");

        // A data-only mod with no record starts from the automatic list, which is what a launch would do with it.
        var untouched = vm.ModFolderChoicesFor(row);
        Assert.Equal(["bin", "DsData", "ModuleData", "RuntimeDataCache"], untouched.Rows.Select(r => r.Name));
        Assert.Equal(FolderSide.ClientOnly, untouched.Rows.Single(r => r.Name == "RuntimeDataCache").Side);
        Assert.All(untouched.Rows.Where(r => r.Name != "RuntimeDataCache"), r => Assert.Equal(FolderSide.Both, r.Side));
        vm.SetModFolders(row, untouched.ServerExcluded, untouched.ClientExcluded);
        Assert.False(vm.IsDirty);

        var edited = vm.ModFolderChoicesFor(row);
        edited.Rows.Single(r => r.Name == "RuntimeDataCache").Choice = ModFolderRow.BothLabel;
        edited.Rows.Single(r => r.Name == "DsData").Choice = ModFolderRow.ServerOnlyLabel;
        vm.SetModFolders(row, edited.ServerExcluded, edited.ClientExcluded);
        Assert.True(vm.IsDirty);
        var stored = vm.Profile.Mods.Single(m => m.Id == "FolderMod");
        Assert.Equal([], stored.ServerExcludedFolders); // empty overrules the automatic list
        Assert.Equal(["DsData"], stored.ClientExcludedFolders);

        // Opened again, the dialog shows what was stored.
        var reopened = vm.ModFolderChoicesFor(vm.Mods.Single(m => m.Id == "FolderMod"));
        Assert.Equal(FolderSide.Both, reopened.Rows.Single(r => r.Name == "RuntimeDataCache").Side);
        Assert.Equal(FolderSide.ServerOnly, reopened.Rows.Single(r => r.Name == "DsData").Side);
        Assert.Equal(FolderSide.Both, reopened.Rows.Single(r => r.Name == "ModuleData").Side);
    });

    [Fact]
    public void FolderRowsStartFromTheListsAndTheCompatRecord()
    {
        // The profile has no opinion about the server's list, so the record's applies.
        var choices = new ModFolderChoices(
            ["SceneObj", "bin", "AssetPackages", "RuntimeDataCache", "DsData", "ModuleData"],
            profileServerExcluded: null, recordServerExcluded: ["runtimedatacache"], profileClientExcluded: ["DsData", "Gone"]);

        Assert.Equal(["AssetPackages", "bin", "DsData", "Gone", "ModuleData", "RuntimeDataCache", "SceneObj"], choices.Rows.Select(r => r.Name));
        ModFolderRow Row(string name) => choices.Rows.Single(r => r.Name == name);
        Assert.Equal(FolderSide.ClientOnly, Row("RuntimeDataCache").Side);
        Assert.Equal(FolderSide.ServerOnly, Row("DsData").Side);
        Assert.Equal(FolderSide.Both, Row("ModuleData").Side);
        Assert.Equal(FolderSide.Both, Row("SceneObj").Side);

        // bin and AssetPackages are listed, but their side is not a choice, and the row says why.
        Assert.True(Row("bin").IsLocked);
        Assert.False(Row("bin").CanChange);
        Assert.Equal(ModFolderRow.BothLabel, Row("bin").Choice);
        Assert.Contains("code", Row("bin").Note);
        Assert.True(Row("AssetPackages").IsLocked);
        Assert.Equal(ModFolderRow.ClientOnlyLabel, Row("AssetPackages").Choice);
        Assert.Contains("never shown AssetPackages", Row("AssetPackages").Note);

        // A stored name this copy has no folder for is still a row, so a host can see it and clear it.
        Assert.False(Row("Gone").IsPresent);
        Assert.Equal(FolderSide.ServerOnly, Row("Gone").Side);
        Assert.Contains("Not present in this copy", Row("Gone").Note);
        Assert.True(Row("Gone").CanChange);
        Assert.True(Row("DsData").IsPresent);
        Assert.Equal("", Row("DsData").Note);

        // Untouched, the profile keeps following the database: null, not a copy of the record's list.
        Assert.Null(choices.ServerExcluded);
        Assert.Equal(["DsData", "Gone"], choices.ClientExcluded);

        Row("Gone").Choice = ModFolderRow.BothLabel;
        Assert.Equal(["DsData"], choices.ClientExcluded);
    }

    [Fact]
    public void FolderRowsTurnBackIntoTheRightProfileValues()
    {
        // A record list and no opinion: overruling it is an explicit list, and "nothing" is an EMPTY list, not null.
        var following = new ModFolderChoices(["RuntimeDataCache", "ModuleData"], null, ["RuntimeDataCache"], null);
        following.Rows.Single(r => r.Name == "RuntimeDataCache").Choice = ModFolderRow.BothLabel;
        Assert.NotNull(following.ServerExcluded);
        Assert.Empty(following.ServerExcluded!);
        following.Rows.Single(r => r.Name == "ModuleData").Choice = ModFolderRow.ClientOnlyLabel;
        Assert.Equal(["ModuleData"], following.ServerExcluded);
        // Back to exactly what the record says is "no opinion" again.
        following.Rows.Single(r => r.Name == "ModuleData").Choice = ModFolderRow.BothLabel;
        following.Rows.Single(r => r.Name == "RuntimeDataCache").Choice = ModFolderRow.ClientOnlyLabel;
        Assert.Null(following.ServerExcluded);
        Assert.Null(following.ClientExcluded);

        // The profile already overrules the record with "nothing": that survives an untouched OK.
        var nothing = new ModFolderChoices(["RuntimeDataCache"], [], ["RuntimeDataCache"], null);
        Assert.Equal(FolderSide.Both, nothing.Rows.Single().Side);
        Assert.Empty(nothing.ServerExcluded!);

        // No record list: nothing chosen is null, never a pinned empty list.
        Assert.Null(new ModFolderChoices(["ModuleData"], null, [], null).ServerExcluded);
        Assert.Null(new ModFolderChoices(["ModuleData"], [], [], []).ServerExcluded);
        Assert.Null(new ModFolderChoices(["ModuleData"], [], [], []).ClientExcluded);
        Assert.Empty(new ModFolderChoices([], null, [], null).Rows);

        // One choice per folder: picking "Server only" for a client-only folder takes it off the server's list.
        var own = new ModFolderChoices(["RuntimeDataCache", "AssetSources"], ["RuntimeDataCache", "AssetSources"], [], null);
        Assert.Equal(["AssetSources", "RuntimeDataCache"], own.ServerExcluded);
        own.Rows.Single(r => r.Name == "AssetSources").Choice = ModFolderRow.ServerOnlyLabel;
        Assert.Equal(["RuntimeDataCache"], own.ServerExcluded);
        Assert.Equal(["AssetSources"], own.ClientExcluded);
        // A label the drop-down never offers changes nothing.
        own.Rows.Single(r => r.Name == "AssetSources").Choice = "Nobody";
        Assert.Equal(FolderSide.ServerOnly, own.Rows.Single(r => r.Name == "AssetSources").Side);
        Assert.Equal(["Server + Client", "Server only", "Client only"], ModFolderRow.Labels);
    }

    /// <summary>
    /// A locked row is not a choice, so it must never read as an edit: whatever the server's list said about bin or
    /// AssetPackages comes back unchanged (the launch ignores both), and neither can be made "Server only".
    /// </summary>
    [Fact]
    public void LockedFolderRowsNeverChangeWhatIsStored()
    {
        var record = new ModFolderChoices(["bin", "AssetPackages", "ModuleData"], null, ["AssetPackages"], ["bin", "AssetPackages"]);
        Assert.Null(record.ServerExcluded);
        Assert.Null(record.ClientExcluded);

        var profile = new ModFolderChoices(["bin", "AssetPackages", "ModuleData"], ["AssetPackages", "ModuleData"], [], null);
        Assert.Equal(["AssetPackages", "ModuleData"], profile.ServerExcluded);

        // A name the launch would refuse is shown with the reason and can be cleared like any other.
        var invalid = new ModFolderChoices(["ModuleData"], ["..\\Other"], [], null);
        var row = invalid.Rows.Single(r => r.Name == "..\\Other");
        Assert.Contains("Ignored when launching", row.Note);
        row.Choice = ModFolderRow.BothLabel;
        Assert.Null(invalid.ServerExcluded);
    }

    /// <summary>
    /// Unpacked Assets are never the server's, and neither are the AssetSources and RuntimeDataCache beside them, so
    /// those rows are locked to "Client only". Without Assets the other two stay a choice.
    /// </summary>
    [Fact]
    public void UnpackedAssetFolderRowsAreLockedToClientOnly()
    {
        var unpacked = new ModFolderChoices(["Assets", "AssetSources", "RuntimeDataCache", "ModuleData"], [], [], null);
        foreach (var name in new[] { "Assets", "AssetSources", "RuntimeDataCache" })
        {
            var row = unpacked.Rows.Single(r => r.Name == name);
            Assert.True(row.IsLocked);
            Assert.Equal(ModFolderRow.ClientOnlyLabel, row.Choice);
            Assert.Contains("never shown", row.Note);
        }
        Assert.False(unpacked.Rows.Single(r => r.Name == "ModuleData").IsLocked);
        // Locked rows are not edits: nothing beyond what the (empty) record says, so the profile keeps following it.
        Assert.Null(unpacked.ServerExcluded);

        var packed = new ModFolderChoices(["AssetSources", "RuntimeDataCache"], null, [], null);
        Assert.All(packed.Rows, r => Assert.False(r.IsLocked));
    }

    /// <summary>The dialog itself, never shown: its XAML loads, it shows the model's rows and says what the choices mean.</summary>
    [Fact]
    public void TheFoldersDialogShowsTheRowsAndExplainsTheChoices() => Sta(() =>
    {
        var choices = new ModFolderChoices(["bin", "RuntimeDataCache"], null, ["RuntimeDataCache"], null);
        var win = new ModFoldersWindow("Mod", choices);
        Assert.Same(choices.Rows, win.Grid.ItemsSource);
        Assert.Equal(System.Windows.Visibility.Visible, win.Grid.Visibility);
        Assert.Contains("Mod", win.Header.Text);
        foreach (var label in ModFolderRow.Labels) Assert.Contains(label, win.IntroText.Text);
        Assert.Contains("never changed", win.IntroText.Text);
        Assert.Contains("Steam", win.IntroText.Text);

        var empty = new ModFoldersWindow("Mod", new ModFolderChoices([], null, [], null));
        Assert.Equal(System.Windows.Visibility.Collapsed, empty.Grid.Visibility);
        Assert.Equal(System.Windows.Visibility.Visible, empty.EmptyText.Visibility);
    });

    [Fact]
    public void RemoveMissingClearsCommunityAndOfficialEntries() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("KeptMod");
        var vm = fixture.ViewModel();
        vm.Profile.Mods.Add(new ProfileMod { Id = "GoneA" });
        vm.Profile.Mods.Add(new ProfileMod { Id = "GoneB" });
        vm.Profile.Mods.Add(new ProfileMod { Id = "KeptMod" });
        vm.Profile.ClientOfficialModules.Add("NavalDLC");
        vm.Rescan();
        Assert.Equal(3, vm.MissingCount);
        vm.RemoveMissingRows();
        Assert.Equal(0, vm.MissingCount);
        // Not an exact list: the catalogue also scans this PC's Steam Workshop, whose mods join the profile unticked.
        Assert.DoesNotContain(vm.Profile.Mods, m => m.Id is "GoneA" or "GoneB");
        Assert.Contains(vm.Profile.Mods, m => m.Id == "KeptMod");
        Assert.DoesNotContain("NavalDLC", vm.Profile.ClientOfficialModules);
        Assert.DoesNotContain("NavalDLC", vm.CurrentExport()!.ClientOfficialModules ?? []);
        Assert.Empty(ClientLaunchSession.Prepare(vm.Profile).Plan.MissingModules);
    });

    [Fact]
    public void RequiredGameModulesAreNotLostWhenAScanDoesNotFindThem() => Sta(() =>
    {
        using var fixture = new Fixture();
        var core = Path.Combine(fixture.Root, "Modules", "SandBoxCore");
        Directory.Delete(core, true);
        var vm = fixture.ViewModel();
        // As a profile saved before the fix: the missing one is already off the list.
        vm.Profile.ClientOfficialModules = ["Native", "Sandbox"];
        vm.Rescan();
        var row = vm.Mods.Single(m => m.Id == "SandBoxCore");
        Assert.True(row.IsMissing);
        Assert.False(row.CanToggle);

        // Neither way of taking a missing mod off the list may take this one.
        Assert.Equal(0, vm.MissingCount);
        vm.RemoveMissingRows();
        vm.SelectedMod = row;
        Assert.False(vm.RemoveModCommand.CanExecute(null));
        vm.CollectProfileFromRows();
        Assert.Contains("SandBoxCore", vm.Profile.ClientOfficialModules);

        fixture.Module("SandBoxCore");
        vm.Rescan();
        Assert.False(vm.Mods.Single(m => m.Id == "SandBoxCore").IsMissing);
        Assert.Contains("SandBoxCore", ClientLaunchSession.Prepare(vm.Profile).Plan.ModuleIds);
    });

    [Fact]
    public void LaunchClientRefusesWithoutTheGamesOwnModules() => Sta(() =>
    {
        if (ClientLauncher.IsClientRunning()) return;   // it would say that instead
        using var fixture = new Fixture();
        Directory.Delete(Path.Combine(fixture.Root, "Modules", "SandBoxCore"), true);
        var vm = fixture.ViewModel();
        // A second reason not to start, whose "untick them" advice must not be the one shown.
        vm.Profile.Mods.Add(new ProfileMod { Id = "GoneMod" });
        vm.Rescan();
        vm.LaunchClientCommand.ExecuteAsync(null).Wait();
        Assert.Contains("SandBoxCore", vm.Status);
        Assert.Contains(Path.Combine(fixture.Root, "Modules"), vm.Status);
        Assert.DoesNotContain("GoneMod", vm.Status);
    });

    [Fact]
    public void AClientMatchedToARunningServerIsRefusedWithoutTheGamesOwnModules() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("RunningMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        vm.Mods.Single(m => m.Id == "RunningMod").Enabled = true;
        var client = ClientLaunchSession.Prepare(vm.Profile);
        var paths = ServerPaths.Create(vm.Profile.DedicatedServerRoot!, fixture.Root, fixture.Root);
        var selections = client.Modules.Selections;
        var prepared = new LaunchSession.Prepared(paths, client.Catalog, selections, client.Order,
            OverlayPlanner.Plan(Path.Combine(fixture.Root, "overlay"), paths.ModulesRoot, selections),
            new LaunchPlan { Paths = paths, ModuleIds = client.Order.ModuleIds }, []);

        Directory.Delete(Path.Combine(fixture.Root, "Modules", "SandBoxCore"), true);
        var launch = ServerMatchedClient.Prepare(prepared, vm.Profile);

        var refused = Assert.Throws<MissingBaseModulesException>(() => ClientLaunchSession.Start(launch.Plan));
        Assert.Equal(["SandBoxCore"], refused.Modules);
    });

    [Fact]
    public void RepeatedPreviewsDoNotRepeatMessages() => Sta(() =>
    {
        using var fixture = new Fixture();
        // A dependency that is not installed, so the order preview has something to say.
        var folder = Path.Combine(fixture.Root, "Modules", "NeedsDep");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"),
            "<Module><Name value='NeedsDep'/><Id value='NeedsDep'/><Version value='v1.0.0'/>" +
            "<DependedModules><DependedModule Id='AbsentDep'/></DependedModules><SubModules/></Module>");
        var vm = fixture.ViewModel(); vm.Rescan();
        var row = vm.Mods.Single(m => m.Id == "NeedsDep");
        for (var i = 0; i < 5; i++) { row.Enabled = !row.Enabled; vm.RefreshPreview(); }
        Assert.Equal(vm.Messages.Count, vm.Messages.Distinct().Count());
    });

    [Fact]
    public void PreviewReusesTheLastScanUntilRescan() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel(); vm.Rescan();
        // Installed after the scan: an edit must not notice it, because an edit must not walk the disk.
        fixture.Module("LateMod");
        vm.Profile.Mods.Add(new ProfileMod { Id = "LateMod" });
        vm.RefreshPreview();
        Assert.DoesNotContain("LateMod", vm.LoadOrderPreview);
        vm.Rescan();
        Assert.False(vm.Mods.Single(m => m.Id == "LateMod").IsMissing);
        Assert.Contains("LateMod", vm.LoadOrderPreview);
    });

    [Fact]
    public void UnsavedEditsAreTrackedAndCancelKeepsTheProfile() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("TestMod");
        var vm = fixture.ViewModel(); vm.Rescan();
        var path = ProfileStore.PathFor(vm.Profile.Name);
        try
        {
            Assert.False(vm.IsDirty);
            vm.Mods.Single(m => m.Id == "TestMod").Enabled = true;
            Assert.True(vm.IsDirty);
            vm.SaveProfileCommand.Execute(null);
            Assert.False(vm.IsDirty);

            vm.Mods.Single(m => m.Id == "TestMod").Enabled = false;
            var asked = 0;
            vm.AskUnsaved = _ => { asked++; return System.Windows.MessageBoxResult.Cancel; };
            var name = vm.Profile.Name;
            vm.SelectedProfileName = "some-other-profile";
            Assert.Equal(1, asked);
            Assert.Equal(name, vm.Profile.Name);
            Assert.True(vm.IsDirty);
            Assert.False(vm.ResolveUnsavedChanges());

            vm.AskUnsaved = _ => System.Windows.MessageBoxResult.No;
            Assert.True(vm.ResolveUnsavedChanges());
            Assert.False(vm.IsDirty);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    });

    [Fact]
    public void FoldersPinAnExtraModFolderAndRescan() => Sta(() =>
    {
        using var fixture = new Fixture();
        var mod = Path.Combine(fixture.Root, "ExtraMods", "SideMod");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, "SubModule.xml"),
            "<Module><Name value='SideMod'/><Id value='SideMod'/><Version value='v1.0.0'/><SubModules/></Module>");
        var vm = fixture.ViewModel(); vm.Rescan();
        Assert.DoesNotContain(vm.Mods, m => m.Id == "SideMod");
        // Picking the mod itself must add the folder it sits in: the catalogue scans an extra folder's children.
        vm.ApplyFolders(fixture.Root, null, [FolderChecks.ModRootFor(mod)]);
        Assert.Equal([Path.Combine(fixture.Root, "ExtraMods")], vm.Profile.CustomModRoots);
        Assert.Contains(vm.Mods, m => m.Id == "SideMod" && m.Source == "Custom");
        Assert.True(vm.IsDirty);
    });

    // ---- two copies of one mod at one version (the pinned server copy that "reverted", 1.2.5) -------------------

    /// <summary>The host's layout: the full mod in the game's Modules, the same version minus RuntimeDataCache in
    /// a folder of their own for the server.</summary>
    private static (string Game, string Server) FullAndServerCopies(Fixture fixture, bool sameFolders = false)
    {
        var game = fixture.Copy(Path.Combine("Modules", "TwinMod"), "TwinMod", "ModuleData", "RuntimeDataCache");
        var server = sameFolders
            ? fixture.Copy(Path.Combine("ServerMods", "TwinMod"), "TwinMod", "ModuleData", "RuntimeDataCache")
            : fixture.Copy(Path.Combine("ServerMods", "TwinMod"), "TwinMod", "ModuleData");
        return (game, server);
    }

    private static MainViewModel PinnedTo(Fixture fixture, string? pin, bool scanServerFolder = true)
    {
        var vm = fixture.ViewModel();
        if (scanServerFolder) vm.Profile.CustomModRoots = [Path.Combine(fixture.Root, "ServerMods")];
        vm.Profile.Mods = [new ProfileMod { Id = "TwinMod", Enabled = true, SourcePath = pin, LastVersion = "v1.0.0" }];
        return vm;
    }

    private static string? PinOf(Profile profile) => profile.Mods.Single(m => m.Id == "TwinMod").SourcePath;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APinOnEitherOfTwoSameVersionCopiesSurvivesRescanSaveAndLoad(bool pinServerCopy) => Sta(() =>
    {
        using var fixture = new Fixture();
        var (game, server) = FullAndServerCopies(fixture);
        var pin = pinServerCopy ? server : game;
        var vm = PinnedTo(fixture, pin);
        var path = ProfileStore.PathFor(vm.Profile.Name);
        try
        {
            vm.Rescan();

            // Both copies are listed, told apart by folder, and the pinned one is the one that is on.
            var rows = vm.Mods.Where(r => r.Id == "TwinMod").ToList();
            Assert.Equal(new[] { game, server }.Order(), rows.Select(r => r.Folder).Order());
            Assert.Equal(pin, rows.Single(r => r.Enabled).Folder);
            Assert.All(rows, r => Assert.Contains(r.Folder, r.BandName));
            Assert.Contains(vm.Messages, m => m.Contains("TwinMod: 2 copies installed") && m.Contains(game) && m.Contains(server));

            vm.CollectProfileFromRows();
            Assert.Equal(pin, PinOf(vm.Profile));

            vm.SaveProfileCommand.Execute(null);
            var loaded = ProfileStore.Load(vm.Profile.Name)!;
            Assert.Equal(pin, PinOf(loaded));

            vm.Profile = loaded;
            vm.Rescan();
            vm.CollectProfileFromRows();
            Assert.Equal(pin, PinOf(vm.Profile));
            Assert.Equal(pin, vm.Mods.Single(r => r.Id == "TwinMod" && r.Enabled).Folder);
            // The list and the launch agree on the copy.
            Assert.Equal(pin, ClientLaunchSession.Prepare(vm.Profile).Mods.Single(m => m.Id == "TwinMod").FolderPath);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    });

    [Fact]
    public void IdenticalSameVersionCopiesAreStillOneRow() => Sta(() =>
    {
        using var fixture = new Fixture();
        var (game, server) = FullAndServerCopies(fixture, sameFolders: true);

        // Nothing pinned: one row, the copy the launch would pick.
        var vm = PinnedTo(fixture, null);
        vm.Rescan();
        Assert.Equal(game, vm.Mods.Single(r => r.Id == "TwinMod").Folder);
        Assert.DoesNotContain(vm.Messages, m => m.Contains("TwinMod: 2"));

        // Pinned to the one that would have been folded away: still one row, and it is the pinned copy.
        vm = PinnedTo(fixture, server);
        vm.Rescan();
        Assert.Equal(server, vm.Mods.Single(r => r.Id == "TwinMod").Folder);
        vm.CollectProfileFromRows();
        Assert.Equal(server, PinOf(vm.Profile));
    });

    [Fact]
    public void APinOutsideEveryScannedFolderSurvives() => Sta(() =>
    {
        using var fixture = new Fixture();
        var (game, server) = FullAndServerCopies(fixture);
        var vm = PinnedTo(fixture, server, scanServerFolder: false);
        vm.Rescan();

        var rows = vm.Mods.Where(r => r.Id == "TwinMod").ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(server, rows.Single(r => r.Enabled).Folder);
        Assert.DoesNotContain(rows, r => r.IsMissing);
        vm.CollectProfileFromRows();
        Assert.Equal(server, PinOf(vm.Profile));
        vm.Rescan();
        vm.CollectProfileFromRows();
        Assert.Equal(server, PinOf(vm.Profile));
        Assert.Equal(server, ClientLaunchSession.Prepare(vm.Profile).Mods.Single(m => m.Id == "TwinMod").FolderPath);
        Assert.Equal(game, rows.Single(r => !r.Enabled).Folder);
    });

    [Fact]
    public void APinnedCopyThatIsTheOnlyOneInstalledIsNotReportedMissing() => Sta(() =>
    {
        using var fixture = new Fixture();
        var server = fixture.Copy(Path.Combine("ServerMods", "TwinMod"), "TwinMod", "ModuleData");
        var vm = PinnedTo(fixture, server, scanServerFolder: false);
        vm.Rescan();

        var row = vm.Mods.Single(r => r.Id == "TwinMod");
        Assert.False(row.IsMissing);
        Assert.True(row.Enabled);
        Assert.Equal(server, row.Folder);
        Assert.Equal(0, vm.MissingCount);
    });

    [Fact]
    public void TickingTheOtherCopyMovesThePin() => Sta(() =>
    {
        using var fixture = new Fixture();
        var (game, server) = FullAndServerCopies(fixture);
        var vm = PinnedTo(fixture, server);
        vm.Rescan();

        vm.Mods.Single(r => r.Id == "TwinMod" && r.Folder == game).Enabled = true;

        Assert.False(vm.Mods.Single(r => r.Id == "TwinMod" && r.Folder == server).Enabled);
        Assert.Contains(game, vm.Status);
        vm.CollectProfileFromRows();
        Assert.Equal(game, PinOf(vm.Profile));
        vm.Rescan();
        Assert.Equal(game, vm.Mods.Single(r => r.Id == "TwinMod" && r.Enabled).Folder);
    });

    [Fact]
    public void UntickingAModDoesNotMoveItsPin() => Sta(() =>
    {
        using var fixture = new Fixture();
        var (game, server) = FullAndServerCopies(fixture);
        var vm = PinnedTo(fixture, server);
        vm.Rescan();

        // Off, and with the other copy dragged above it: "the first row" is now the copy that was NOT chosen.
        var pinned = vm.Mods.Single(r => r.Id == "TwinMod" && r.Folder == server);
        pinned.Enabled = false;
        vm.Mods.Move(vm.Mods.IndexOf(vm.Mods.Single(r => r.Id == "TwinMod" && r.Folder == game)), vm.Mods.IndexOf(pinned));
        Assert.Equal(game, vm.Mods.First(r => r.Id == "TwinMod").Folder);

        vm.CollectProfileFromRows();

        Assert.False(vm.Profile.Mods.Single(m => m.Id == "TwinMod").Enabled);
        Assert.Equal(server, PinOf(vm.Profile));
    });

    /// <summary>
    /// Launch client builds the game's mod list from the SERVER's selections. Once the server's pin holds, that
    /// would point the host's own game at the copy cut down for the server.
    /// </summary>
    [Fact]
    public void TheHostsClientLaunchUsesTheFullCopyWhenTheServerRunsACutDownOne() => Sta(() =>
    {
        using var fixture = new Fixture();
        var (game, server) = FullAndServerCopies(fixture);
        var vm = PinnedTo(fixture, server);
        vm.Rescan();
        var selected = ClientLaunchSession.Prepare(vm.Profile);
        Assert.Equal(server, selected.Mods.Single(m => m.Id == "TwinMod").FolderPath);   // what the server links
        var paths = ServerPaths.Create(vm.Profile.DedicatedServerRoot!, fixture.Root, fixture.Root);
        var selections = selected.Modules.Selections;
        var prepared = new LaunchSession.Prepared(paths, selected.Catalog, selections, selected.Order,
            OverlayPlanner.Plan(Path.Combine(fixture.Root, "overlay"), paths.ModulesRoot, selections),
            new LaunchPlan { Paths = paths, ModuleIds = selected.Order.ModuleIds }, []);
        vm.Mode = AppMode.Host;
        vm.Host!.RecordRunningSession(prepared, ProfileStore.Snapshot(vm.Profile));

        var launch = vm.Host.PrepareClientLaunch();

        Assert.Equal(game, launch.Mods.Single(m => m.Id == "TwinMod").FolderPath);
    });

    [Fact]
    public void FolderChecksTellTheGameFolderFromTheWrongOne()
    {
        using var fixture = new Fixture();
        Assert.True(FolderChecks.Game(fixture.Root, null).Ok);
        Assert.False(FolderChecks.Game(Path.Combine(fixture.Root, "Modules"), null).Ok);
        Assert.False(FolderChecks.Game(Path.Combine(fixture.Root, "absent"), null).Ok);
        Assert.True(FolderChecks.Game(null, fixture.Root).Ok);
        Assert.False(FolderChecks.Game(null, null).Ok);
    }

    /// <summary>
    /// Submit… with the browser, the clipboard and the question replaced, against a database built in the fixture
    /// folder: the real one lives in this machine's profile folder and a test must not read meaning into it.
    /// </summary>
    private sealed class SubmitHarness
    {
        public List<string> Opened { get; } = new();
        public List<string> Copied { get; } = new();
        public List<CompatSubmissionFields> Sent { get; } = new();

        /// <summary>Gives the view model an intake that answers <paramref name="result"/> and remembers what it was sent.</summary>
        public void WithIntake(CompatIntakeResult result) => Vm.SendCompatSubmission = fields => { Sent.Add(fields); return result; };
        public List<string> Asked { get; } = new();
        public bool Answer { get; set; } = true;
        /// <summary>The questions about sending the other ready mods too, and what is answered: all, this one, or cancel.</summary>
        public List<string> AskedAboutOthers { get; } = new();
        public bool? IncludeOthers { get; set; } = false;
        public bool ClipboardWorks { get; set; } = true;
        public MainViewModel Vm { get; }
        private readonly string _dir;

        public SubmitHarness(Fixture fixture)
        {
            _dir = Path.Combine(fixture.Root, "compat");
            fixture.Module("TestMod"); fixture.Module("BundledMod"); fixture.Module("PlainMod");
            Vm = fixture.ViewModel(); Vm.Rescan();
            Vm.ConfirmCompatSubmit = message => { Asked.Add(message); return Answer; };
            Vm.AskCompatSubmitOthers = message => { AskedAboutOthers.Add(message); return IncludeOthers; };
            Vm.OpenCompatSubmitPage = Opened.Add;
            Vm.CopyCompatSubmitText = text => { Copied.Add(text); return ClipboardWorks; };
            // No intake unless a test asks for one, whatever this PC's environment says.
            Vm.SendCompatSubmission = null;
            // This PC's own proofs must neither help nor hinder a test.
            Vm.CompatProofPath = Path.Combine(_dir, CompatProofStore.FileName);
        }

        /// <summary>What a hosted session leaves behind once a player is on the map, for the fixture's mods as they are set now.</summary>
        public void PlayerJoined(params string[] modIds)
        {
            Vm.CollectProfileFromRows();
            Vm.RecordSessionProof(ProfileStore.Snapshot(Vm.Profile), modIds.Select(id => (id, (string?)"v1.0.0")), CompatDb.Empty(),
                new DateTime(2026, 10, 6, 12, 0, 0, DateTimeKind.Utc));
        }

        public void Submit(string? modId, params CompatRecord[] local)
        {
            var bundled = Path.Combine(_dir, CompatDb.BundledFileName);
            var mine = Path.Combine(_dir, CompatDb.LocalFileName);
            CompatDb.WriteFile(bundled, [new CompatRecord { Id = "BundledMod", Verdict = CompatVerdict.Works }]);
            CompatDb.WriteFile(mine, local);
            Vm.SelectedMod = modId is null ? null : Vm.Mods.Single(m => m.Id == modId);
            Vm.SubmitCompatFrom(CompatDb.Load(bundled, mine));
        }
    }

    [Fact]
    public void SubmitOpensThePrefilledIssueOnlyAfterTheUserAgrees() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        var record = new CompatRecord { Id = "TestMod", Verdict = CompatVerdict.Broken, Notes = "dies & never recovers" };

        h.Answer = false;
        h.Submit("TestMod", record);
        Assert.Contains("public issue", Assert.Single(h.Asked));
        Assert.Contains("your own GitHub account", h.Asked[0]);
        Assert.Contains("Nothing is sent by pressing OK", h.Asked[0]);
        Assert.Empty(h.Opened);

        h.Answer = true;
        h.Submit("TestMod", record);
        var url = Assert.Single(h.Opened);
        Assert.Equal(CompatSubmission.Build(record, "v1.0.0", null).Url, url);
        Assert.Contains("&mod=TestMod&mod-version=v1.0.0&record=", url);
        Assert.Empty(h.Copied);
        Assert.Contains("Nothing is posted until you press Submit", h.Vm.Status);
        // The privacy property, end to end: the fixture's folder, profile and other mods are nowhere in the link.
        var sent = Uri.UnescapeDataString(url);
        Assert.DoesNotContain(Path.GetFileName(fixture.Root), sent);
        Assert.DoesNotContain(h.Vm.Profile.Name, sent);
        Assert.DoesNotContain("PlainMod", sent);
    });

    [Fact]
    public void WithAnIntakeSubmitSendsDirectlyAndOpensTheNewIssue() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        h.WithIntake(new CompatIntakeResult(true, "https://github.com/PlueRyvius/ModderLords/issues/9", "sent"));
        var record = new CompatRecord { Id = "TestMod", Verdict = CompatVerdict.Works };

        h.Answer = false;
        h.Submit("TestMod", record);
        Assert.Contains("posted by ModderLords' bot", Assert.Single(h.Asked));
        Assert.Contains("No GitHub account is needed", h.Asked[0]);
        Assert.Empty(h.Sent);

        h.Answer = true;
        h.Submit("TestMod", record);
        var sent = Assert.Single(h.Sent);
        Assert.Equal("TestMod", sent.Mod);
        Assert.Equal("v1.0.0", sent.ModVersion);
        Assert.Equal(CompatSubmission.RecordJson(record), sent.Record);
        Assert.Equal("https://github.com/PlueRyvius/ModderLords/issues/9", Assert.Single(h.Opened));
        Assert.Contains("now a public issue", h.Vm.Status);
        // The same privacy property as the link: nothing about this PC rides along.
        var all = JsonSerializer.Serialize(sent);
        Assert.DoesNotContain(Path.GetFileName(fixture.Root), all);
        Assert.DoesNotContain(h.Vm.Profile.Name, all);
        Assert.DoesNotContain("PlainMod", all);
    });

    [Fact]
    public void WhenTheIntakeFailsSubmitFallsBackToTheForm() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        h.WithIntake(new CompatIntakeResult(false, null, "the intake answered 502"));
        var record = new CompatRecord { Id = "TestMod", Verdict = CompatVerdict.Works };

        h.Submit("TestMod", record);
        Assert.Single(h.Sent);
        Assert.Equal(CompatSubmission.Build(record, "v1.0.0", null).Url, Assert.Single(h.Opened));
        Assert.Contains("Could not send it directly (the intake answered 502)", h.Vm.Status);
        Assert.Contains("Nothing is posted until you press Submit", h.Vm.Status);
    });

    [Fact]
    public void SubmitHasNothingToSendWithoutALocalRecord() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);

        h.Submit(null);
        Assert.Equal("Select a mod first", h.Vm.Status);

        h.Submit("PlainMod");
        Assert.Contains("nothing to submit yet", h.Vm.Status);
        Assert.Contains("have a player reach the campaign map", h.Vm.Status);
        Assert.Contains("Record…", h.Vm.Status);

        // The maintainer wrote the bundled record; sending it back says nothing.
        h.Submit("BundledMod");
        Assert.Contains("bundled record", h.Vm.Status);

        Assert.Empty(h.Asked);
        Assert.Empty(h.Opened);
        Assert.Empty(h.Copied);
    });

    [Fact]
    public void SubmitCopiesARecordTooLargeForALinkAndSaysSo() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        var record = new CompatRecord { Id = "TestMod", Verdict = CompatVerdict.Broken, Notes = new string('x', CompatSubmission.MaxUrlLength) };

        h.Submit("TestMod", record);
        Assert.Contains("copied to the clipboard", Assert.Single(h.Asked));
        Assert.Equal(CompatSubmission.RecordJson(record), Assert.Single(h.Copied));
        var url = Assert.Single(h.Opened);
        Assert.True(url.Length <= CompatSubmission.MaxUrlLength);
        Assert.Contains("&mod=TestMod&", url);
        Assert.Contains("copied to the clipboard", h.Vm.Status);
        Assert.Contains("paste", h.Vm.Status);

        // A clipboard that refuses must not leave the user at a form with nothing to paste.
        h.ClipboardWorks = false;
        h.Submit("TestMod", record);
        Assert.Single(h.Opened);
        Assert.Contains("Export…", h.Vm.Status);
    });

    [Fact]
    public void SubmitSendsTheModsTabSettingsOnceAPlayerHasJoinedWithThem() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        var row = h.Vm.Mods.Single(m => m.Id == "PlainMod");
        row.Enabled = true;
        row.Role = ServerRole.DependencyOnly;
        h.Vm.SetModFolders(row, ["RuntimeDataCache"], ["DsData"]);
        h.PlayerJoined("PlainMod", "Native");

        // No Record… step: the hosted session is the record.
        h.Submit("PlainMod");
        var sent = Uri.UnescapeDataString(Assert.Single(h.Opened));
        var record = CompatIntake.ValidateSubmission(Field(h.Opened[0], "record"), "PlainMod").Record!;
        Assert.Equal(CompatVerdict.Works, record.Verdict);
        Assert.Equal(["v1.0.0"], record.TestedVersions);
        Assert.Equal(ServerRole.DependencyOnly, record.DefaultRole);
        Assert.Equal(["RuntimeDataCache"], record.ServerExcludedFolders);
        Assert.Equal(["DsData"], record.ClientExcludedFolders);
        Assert.Contains("a player reached the campaign map", Field(h.Opened[0], "notes"));
        Assert.Contains("2026-10-06", Field(h.Opened[0], "notes"));
        Assert.Contains("client-only folders: RuntimeDataCache", h.Asked[0]);
        Assert.Contains("server-only folders: DsData", h.Asked[0]);
        Assert.DoesNotContain(h.Vm.Profile.Name, sent);
        Assert.DoesNotContain(Path.GetFileName(fixture.Root), sent);

        // Proof is of the settings that were hosted. Change one and it is proof of something else.
        h.Vm.SetModFolders(row, ["RuntimeDataCache", "AssetSources"], ["DsData"]);
        h.Submit("PlainMod");
        Assert.Single(h.Opened);
        Assert.Contains("no longer counts", h.Vm.Status);
    });

    [Fact]
    public void SubmitAddsTheFolderChoicesToARecordTheUserWrote() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        h.Vm.SetModFolders(h.Vm.Mods.Single(m => m.Id == "TestMod"), ["RuntimeDataCache"], null);

        h.Submit("TestMod", new CompatRecord { Id = "TestMod", Verdict = CompatVerdict.NeedsRecipe, Notes = "leave the cache out" });

        var record = CompatIntake.ValidateSubmission(Field(Assert.Single(h.Opened), "record"), "TestMod").Record!;
        Assert.Equal(CompatVerdict.NeedsRecipe, record.Verdict);
        Assert.Equal("leave the cache out", record.Notes);
        Assert.Equal(["RuntimeDataCache"], record.ServerExcludedFolders);
        // Nobody watched this work, and the form must not say otherwise.
        Assert.Empty(record.TestedVersions);
        Assert.DoesNotContain("&notes=", h.Opened[0]);
        Assert.Contains("has not watched a player join", h.Asked[0]);
    });

    [Fact]
    public void SubmitAfterAJoinHasNothingNewWhenTheBundledRecordAlreadySaysIt() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        h.Vm.Mods.Single(m => m.Id == "BundledMod").Enabled = true;
        h.PlayerJoined("BundledMod");

        // Bundled says Works with no version; the join adds this version, which is news.
        h.Submit("BundledMod");
        Assert.Equal(["v1.0.0"], CompatIntake.ValidateSubmission(Field(Assert.Single(h.Opened), "record"), "BundledMod").Record!.TestedVersions);
    });

    [Fact]
    public void SubmitOffersEveryModTheSessionProvedInOneIssue() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);
        foreach (var id in new[] { "PlainMod", "TestMod" }) h.Vm.Mods.Single(m => m.Id == id).Enabled = true;
        h.Vm.SetModFolders(h.Vm.Mods.Single(m => m.Id == "TestMod"), ["Assets"], null);
        h.PlayerJoined("PlainMod", "TestMod", "Native");

        // Cancel at the question: nothing is asked further and nothing opens.
        h.IncludeOthers = null;
        h.Submit("PlainMod");
        Assert.Contains("TestMod", Assert.Single(h.AskedAboutOthers));
        Assert.DoesNotContain("BundledMod", h.AskedAboutOthers[0]);
        Assert.Empty(h.Asked);
        Assert.Empty(h.Opened);

        // No: the selected mod alone, exactly as before.
        h.IncludeOthers = false;
        h.Submit("PlainMod");
        Assert.Equal("PlainMod", Field(Assert.Single(h.Opened), "mod"));
        Assert.DoesNotContain("TestMod", Uri.UnescapeDataString(h.Opened[0]));

        // Yes: one issue, both records, each as it would have gone alone.
        h.IncludeOthers = true;
        h.Submit("PlainMod");
        var url = h.Opened[1];
        Assert.Equal("Compat records: 2 mods", Field(url, "title"));
        Assert.Equal("PlainMod, TestMod", Field(url, "mod"));
        var sent = CompatIntake.ValidateSubmission(Field(url, "record"), Field(url, "mod"));
        Assert.True(sent.IsValid, string.Join(" | ", sent.Problems));
        Assert.Equal(["PlainMod", "TestMod"], sent.Records.Select(r => r.Id));
        Assert.All(sent.Records, r => Assert.Equal(CompatVerdict.Works, r.Verdict));
        Assert.Equal(["Assets"], sent.Records[1].ServerExcludedFolders);
        Assert.Contains("- PlainMod: 2026-10-06", Field(url, "notes"));
        Assert.Contains("- TestMod: 2026-10-06", Field(url, "notes"));
        Assert.Contains("2 mods", h.Asked[^1]);
        Assert.Contains("public issue", h.Asked[^1]);
        Assert.Contains("the records of 2 mods", h.Vm.Status);
        // Still nothing about the machine, the profile or a mod that had nothing to send.
        var text = Uri.UnescapeDataString(url);
        Assert.DoesNotContain(Path.GetFileName(fixture.Root), text);
        Assert.DoesNotContain(h.Vm.Profile.Name, text);
        Assert.DoesNotContain("BundledMod", text);
    });

    [Fact]
    public void SubmitSaysWhyWhenTheFormWouldRefuseTheRecord() => Sta(() =>
    {
        using var fixture = new Fixture();
        var h = new SubmitHarness(fixture);

        h.Submit("TestMod", new CompatRecord { Id = "TestMod", Verdict = CompatVerdict.Works, Url = "ftp://example.org/mod" });

        Assert.Contains("the GitHub form would refuse this record", h.Vm.Status);
        Assert.Contains("Url must be", h.Vm.Status);
        Assert.Empty(h.Asked);
        Assert.Empty(h.Opened);
    });

    private static string Field(string url, string name) =>
        Uri.UnescapeDataString(url[(url.IndexOf('?') + 1)..].Split('&').Select(p => p.Split('=', 2)).Single(p => p[0] == name)[1]);

    // ---- the Role cell: plain-language choices over the stored role and Server-only logic tick ------------------

    private static ModRow RoleRow(ServerRole role, bool tick, bool experimental) => new()
    {
        Module = new DiscoveredModule("RoleMod", "v1.0.0", "", ModuleSourceKind.Custom,
            new Bannerlord.ModuleManager.ModuleInfoExtended { Id = "RoleMod", Name = "RoleMod" }),
        Role = role, ServerAuthoritative = tick, ShowExperimental = experimental,
    };

    /// <summary>Every stored state, with the switch off and on, and what the Role cell says for it.</summary>
    [Theory]
    [InlineData(ServerRole.Run, false, false, RoleChoice.ServerAndClient)]
    [InlineData(ServerRole.Run, true, false, RoleChoice.ServerAndClient)]      // the tick is hidden and a launch ignores it
    [InlineData(ServerRole.DependencyOnly, false, false, RoleChoice.ClientOnly)]
    [InlineData(ServerRole.DependencyOnly, true, false, RoleChoice.ClientOnly)]
    [InlineData(ServerRole.AsShipped, false, false, RoleChoice.ModDecides)]
    [InlineData(ServerRole.AsShipped, true, false, RoleChoice.ModDecides)]
    [InlineData(ServerRole.Run, false, true, RoleChoice.ServerAndClient)]
    [InlineData(ServerRole.Run, true, true, RoleChoice.ServerOnly)]
    [InlineData(ServerRole.DependencyOnly, false, true, RoleChoice.ClientOnly)]
    [InlineData(ServerRole.DependencyOnly, true, true, RoleChoice.ClientOnly)]  // a tick does not change what the role is
    [InlineData(ServerRole.AsShipped, false, true, RoleChoice.ModDecides)]
    [InlineData(ServerRole.AsShipped, true, true, RoleChoice.ModDecides)]
    public void TheRoleCellShowsTheStoredRoleAndTick(ServerRole role, bool tick, bool experimental, RoleChoice shown)
    {
        Assert.Equal(shown, RoleRow(role, tick, experimental).RoleChoice);
        Assert.Equal(shown, RoleLabels.Choice(role, tick, experimental));
    }

    /// <summary>
    /// Every choice, made from every stored state, with the switch off and on. The role always follows the choice.
    /// The tick moves only for the two choices that are about it, and only while its column is on screen.
    /// </summary>
    [Fact]
    public void ChoosingARoleWritesTheStoredRoleAndOnlyTouchesAVisibleTick()
    {
        foreach (var experimental in new[] { false, true })
        foreach (var role in Enum.GetValues<ServerRole>())
        foreach (var tick in new[] { false, true })
        foreach (var choice in Enum.GetValues<RoleChoice>())
        {
            var row = RoleRow(role, tick, experimental);
            row.RoleChoice = choice;
            var what = $"{role}, tick {tick}, switch {experimental}, chose {choice}";

            if (choice == RoleChoice.ServerOnly && !experimental)
            {
                // Not in the drop-down with the switch off, so it changes nothing.
                Assert.True(row.Role == role && row.ServerAuthoritative == tick, what);
                continue;
            }
            var expectedRole = choice switch
            {
                RoleChoice.ClientOnly => ServerRole.DependencyOnly,
                RoleChoice.ClientOptional => ServerRole.ClientOptional,
                RoleChoice.ModDecides => ServerRole.AsShipped,
                _ => ServerRole.Run,
            };
            var expectedTick = !experimental ? tick
                : choice == RoleChoice.ServerOnly || (choice != RoleChoice.ServerAndClient && tick);
            Assert.True(row.Role == expectedRole, what + $": role is {row.Role}");
            Assert.True(row.ServerAuthoritative == expectedTick, what + $": tick is {row.ServerAuthoritative}");
            // With the switch on the cell then shows exactly what was chosen.
            if (experimental) Assert.True(row.RoleChoice == choice, what + $": cell shows {row.RoleChoice}");
        }
    }

    /// <summary>
    /// Switch off: a tick made earlier is still in the profile but its column is hidden and a launch ignores it. The
    /// cell says what the launch will do, and picking roles must not quietly throw the tick away.
    /// </summary>
    [Fact]
    public void AHiddenTickReadsAsServerAndClientAndSurvivesRoleChanges()
    {
        var row = RoleRow(ServerRole.Run, tick: true, experimental: false);
        Assert.Equal(RoleChoice.ServerAndClient, row.RoleChoice);

        row.RoleChoice = RoleChoice.ClientOnly;
        row.RoleChoice = RoleChoice.ModDecides;
        row.RoleChoice = RoleChoice.ServerAndClient;

        Assert.Equal(ServerRole.Run, row.Role);
        Assert.True(row.ServerAuthoritative);
        Assert.Equal(RoleChoice.ServerAndClient, row.RoleChoice);
        // And it is what it always was once the switch is back on.
        row.ShowExperimental = true;
        Assert.Equal(RoleChoice.ServerOnly, row.RoleChoice);
    }

    /// <summary>
    /// Switch on: the Role cell and the Server-only logic checkbox are two views of one row, and each must hear
    /// about a change made through the other or they disagree on screen.
    /// </summary>
    [Fact]
    public void TheRoleCellAndTheServerOnlyCheckboxStayInStep()
    {
        var row = RoleRow(ServerRole.Run, tick: false, experimental: true);
        var raised = new List<string?>();
        row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        // The checkbox moves the cell.
        row.ServerAuthoritative = true;
        Assert.Equal(RoleChoice.ServerOnly, row.RoleChoice);
        Assert.Contains(nameof(ModRow.RoleChoice), raised);
        raised.Clear();
        row.ServerAuthoritative = false;
        Assert.Equal(RoleChoice.ServerAndClient, row.RoleChoice);
        Assert.Contains(nameof(ModRow.RoleChoice), raised);

        // The cell moves the checkbox.
        raised.Clear();
        row.RoleChoice = RoleChoice.ServerOnly;
        Assert.True(row.ServerAuthoritative);
        Assert.Contains(nameof(ModRow.ServerAuthoritative), raised);
        Assert.Contains(nameof(ModRow.RoleChoice), raised);
        raised.Clear();
        row.RoleChoice = RoleChoice.ServerAndClient;
        Assert.False(row.ServerAuthoritative);
        Assert.Contains(nameof(ModRow.ServerAuthoritative), raised);
        Assert.Contains(nameof(ModRow.RoleChoice), raised);

        // Anything that sets Role directly (a rescan, a record's defaults) moves the cell too.
        raised.Clear();
        row.Role = ServerRole.DependencyOnly;
        Assert.Equal(RoleChoice.ClientOnly, row.RoleChoice);
        Assert.Contains(nameof(ModRow.RoleChoice), raised);

        // Ticking the checkbox on a row that is not Run is stored and leaves the role alone: the tick only moves
        // the cell between Server + Client and Server only.
        row.ServerAuthoritative = true;
        Assert.Equal(ServerRole.DependencyOnly, row.Role);
        Assert.Equal(RoleChoice.ClientOnly, row.RoleChoice);
        row.Role = ServerRole.AsShipped;
        Assert.True(row.ServerAuthoritative);
        Assert.Equal(RoleChoice.ModDecides, row.RoleChoice);

        // Server only from Client only: one visible step, never a flash of a third choice the host did not pick.
        row.Role = ServerRole.DependencyOnly; row.ServerAuthoritative = false;
        var seen = new List<RoleChoice>();
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ModRow.RoleChoice)) seen.Add(row.RoleChoice); };
        row.RoleChoice = RoleChoice.ServerOnly;
        Assert.Equal([RoleChoice.ClientOnly, RoleChoice.ServerOnly], seen.Distinct());
    }

    /// <summary>
    /// Server only is offered only with the experimental columns, and the list and the rows change in the order that
    /// never leaves a cell holding a choice its drop-down does not list (which a ComboBox shows as blank).
    /// </summary>
    [Fact]
    public void ServerOnlyIsOfferedOnlyWithExperimentalCompatibility() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("TestMod");
        var vm = fixture.ViewModel(); vm.Rescan(); vm.Mode = AppMode.Host;
        var row = vm.Mods.Single(m => m.Id == "TestMod");
        row.Role = ServerRole.Run; row.ServerAuthoritative = true;

        RoleChoice[] offered() => vm.RoleChoices.Select(c => c.Choice).ToArray();
        Assert.Equal([RoleChoice.ServerAndClient, RoleChoice.ClientOnly, RoleChoice.ClientOptional, RoleChoice.ModDecides], offered());
        Assert.Equal(["Server + Client", "Client only", "Client optional", "Mod decides"], vm.RoleChoices.Select(c => c.Label));
        Assert.Equal(RoleChoice.ServerAndClient, row.RoleChoice);

        // What a bound cell would see at each notification: its own choice must be in the list at that moment.
        var orphaned = new List<string>();
        void Check(string at) { if (!offered().Contains(row.RoleChoice)) orphaned.Add($"{at}: {row.RoleChoice}"); }
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.RoleChoices)) Check("list changed"); };
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ModRow.RoleChoice)) Check("row changed"); };

        vm.ExperimentalCompat = true;
        Assert.Equal([RoleChoice.ServerAndClient, RoleChoice.ClientOnly, RoleChoice.ClientOptional, RoleChoice.ServerOnly, RoleChoice.ModDecides], offered());
        Assert.Equal("Server only", vm.RoleChoices.Single(c => c.Choice == RoleChoice.ServerOnly).Label);
        Assert.Equal(RoleChoice.ServerOnly, row.RoleChoice);

        vm.ExperimentalCompat = false;
        Assert.DoesNotContain(RoleChoice.ServerOnly, offered());
        Assert.Equal(RoleChoice.ServerAndClient, row.RoleChoice);
        Assert.True(row.ServerAuthoritative);
        Assert.Empty(orphaned);

        // Rows built by a later scan are told too, and Player mode never offers it whatever the switch says.
        vm.ExperimentalCompat = true;
        vm.Rescan();
        Assert.All(vm.Mods, r => Assert.True(r.ShowExperimental));
        vm.Mode = AppMode.Player;
        Assert.DoesNotContain(RoleChoice.ServerOnly, offered());
        Assert.All(vm.Mods, r => Assert.False(r.ShowExperimental));
    });

    /// <summary>
    /// The Role column's own wiring, on a ComboBox set up the way the column sets up its cells: label shown, choice
    /// stored, and the list swapped by the window when the view model says so. A cell must keep its selection
    /// through both swaps, and a pick must reach the row.
    /// </summary>
    [Fact]
    public void ABoundRoleCellKeepsItsSelectionWhenTheListChanges() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("TestMod");
        var vm = fixture.ViewModel(); vm.Rescan(); vm.Mode = AppMode.Host;
        var row = vm.Mods.Single(m => m.Id == "TestMod");
        row.Role = ServerRole.Run; row.ServerAuthoritative = true;

        var cell = new ComboBox { DataContext = row, DisplayMemberPath = "Label", SelectedValuePath = "Choice", ItemsSource = vm.RoleChoices };
        cell.SetBinding(ComboBox.SelectedValueProperty,
            new Binding(nameof(ModRow.RoleChoice)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.RoleChoices)) cell.ItemsSource = vm.RoleChoices; };
        string? Shown() => (cell.SelectedItem as RoleChoiceItem)?.Label;
        try
        {
            Assert.Equal("Server + Client", Shown());

            vm.ExperimentalCompat = true;
            Assert.Equal("Server only", Shown());
            cell.SelectedValue = RoleChoice.ServerAndClient;      // the host picks from the drop-down
            Assert.False(row.ServerAuthoritative);
            Assert.Equal("Server + Client", Shown());
            cell.SelectedValue = RoleChoice.ServerOnly;
            Assert.True(row.ServerAuthoritative);
            Assert.Equal(ServerRole.Run, row.Role);
            row.ServerAuthoritative = false;                      // the checkbox in the next column
            Assert.Equal("Server + Client", Shown());
            row.ServerAuthoritative = true;
            Assert.Equal("Server only", Shown());

            vm.ExperimentalCompat = false;
            Assert.Equal("Server + Client", Shown());
            Assert.True(row.ServerAuthoritative);
            cell.SelectedValue = RoleChoice.ClientOnly;
            Assert.Equal(ServerRole.DependencyOnly, row.Role);
            Assert.True(row.ServerAuthoritative);
            Assert.Equal("Client only", Shown());
        }
        finally { BindingOperations.ClearAllBindings(cell); }
    });

    /// <summary>
    /// The labels are a way of showing the row, not a new thing to store. A profile and a shared list written after
    /// choosing from the drop-down hold the same role names and the same separate tick they always did.
    /// </summary>
    [Fact]
    public void ChoicesMadeInTheRoleCellAreStoredAsTheRoleAndTheTick() => Sta(() =>
    {
        using var fixture = new Fixture();
        fixture.Module("Both"); fixture.Module("ClientSide"); fixture.Module("ServerSide"); fixture.Module("Decides");
        var vm = fixture.ViewModel(); vm.Rescan(); vm.Mode = AppMode.Host; vm.ExperimentalCompat = true;
        var path = ProfileStore.PathFor(vm.Profile.Name);
        ModRow Row(string id) => vm.Mods.Single(m => m.Id == id);
        try
        {
            Assert.False(vm.IsDirty);
            foreach (var id in new[] { "Both", "ClientSide", "ServerSide", "Decides" }) Row(id).Enabled = true;
            Row("Both").RoleChoice = RoleChoice.ServerAndClient;
            Row("ClientSide").RoleChoice = RoleChoice.ClientOnly;
            Row("ServerSide").RoleChoice = RoleChoice.ServerOnly;
            Row("Decides").RoleChoice = RoleChoice.ModDecides;
            Assert.True(vm.IsDirty);

            vm.SaveProfileCommand.Execute(null);

            void AssertStored(Profile profile)
            {
                (ServerRole, bool) Stored(string id) { var m = profile.Mods.Single(m => m.Id == id); return (m.Role, m.ServerAuthoritative); }
                Assert.Equal((ServerRole.Run, false), Stored("Both"));
                Assert.Equal((ServerRole.DependencyOnly, false), Stored("ClientSide"));
                Assert.Equal((ServerRole.Run, true), Stored("ServerSide"));
                Assert.Equal((ServerRole.AsShipped, false), Stored("Decides"));
            }
            AssertStored(vm.Profile);
            AssertStored(ProfileStore.Load(vm.Profile.Name)!);

            // The file itself: the stored names, and none of the labels or the display-only property.
            var json = File.ReadAllText(path);
            Assert.Contains("\"DependencyOnly\"", json);
            Assert.Contains("\"AsShipped\"", json);
            Assert.Contains("\"Run\"", json);
            foreach (var label in new[] { "RoleChoice", "ServerOnly", "ClientOnly", "ModDecides", "Server only", "Client only", "Mod decides", "Server + Client" })
                Assert.DoesNotContain(label, json, StringComparison.OrdinalIgnoreCase);

            // The shared list a player imports says the same.
            var export = ModderLords.Core.Export.ModListFile.From(ClientLaunchSession.Prepare(vm.Profile).Modules, vm.Profile, "ModderLords");
            Assert.Contains(export.Mods, m => m.Id == "ServerSide" && m.Role == ServerRole.Run && m.ServerAuthoritative);
            Assert.Contains(export.Mods, m => m.Id == "ClientSide" && m.Role == ServerRole.DependencyOnly && !m.ServerAuthoritative);

            // And reading it back shows the choices that were made.
            vm.Profile = ProfileStore.Load(vm.Profile.Name)!;
            vm.Rescan();
            Assert.Equal(RoleChoice.ServerAndClient, Row("Both").RoleChoice);
            Assert.Equal(RoleChoice.ClientOnly, Row("ClientSide").RoleChoice);
            Assert.Equal(RoleChoice.ServerOnly, Row("ServerSide").RoleChoice);
            Assert.Equal(RoleChoice.ModDecides, Row("Decides").RoleChoice);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    });

    /// <summary>The game's own modules and Host mode's Coop marker are built As-shipped; the cell must go on saying so.</summary>
    [Fact]
    public void GameModulesAndTheCoopMarkerKeepTheRoleTheyAreBuiltWith() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("CoopNightly");
        var vm = fixture.ViewModel(); vm.Rescan(); vm.Mode = AppMode.Host;
        foreach (var experimental in new[] { false, true })
        {
            vm.ExperimentalCompat = experimental;
            var fixed_ = vm.Mods.Where(r => r.IsGameModule || r.IsCoopClientMarker).ToList();
            Assert.Contains(fixed_, r => r.IsGameModule);
            Assert.Contains(fixed_, r => r.IsCoopClientMarker);
            Assert.All(fixed_, r => Assert.Equal(RoleChoice.ModDecides, r.RoleChoice));
        }
    });

    /// <summary>The places a host reads a stored default: the Compat tooltip and the Record dialog use the tab's words.</summary>
    [Fact]
    public void StoredDefaultsAreDescribedInTheModsTabsWords()
    {
        Assert.Equal("Server only", RoleLabels.Describe(ServerRole.Run, true, "-"));
        Assert.Equal("Server + Client, server-only logic off", RoleLabels.Describe(ServerRole.Run, false, "-"));
        Assert.Equal("Client only, server-only logic -", RoleLabels.Describe(ServerRole.DependencyOnly, null, "-"));
        Assert.Equal("Mod decides, server-only logic on", RoleLabels.Describe(ServerRole.AsShipped, true, "-"));
        Assert.Equal("(unset), server-only logic on", RoleLabels.Describe(null, true, "(unset)"));
        Assert.Equal("DependencyOnly (\"Client only\" on the Mods tab)", RoleLabels.InLog(ServerRole.DependencyOnly));

        var row = RoleRow(ServerRole.Run, tick: false, experimental: false);
        row.Compat = new CompatBadge(CompatVerdict.NeedsRecipe, false, CompatSource.Bundled,
            new CompatRecord { Id = "RoleMod", DefaultRole = ServerRole.DependencyOnly, ServerAuthoritative = false });
        Assert.Contains("Defaults: role Client only, server-only logic off", row.CompatTip);
        Assert.DoesNotContain("DependencyOnly", row.CompatTip);
    }

    // ---- files dropped on the window -----------------------------------------------------------------------------

    private static string DropZip(string folder, string name, params string[] ids)
    {
        var path = Path.Combine(folder, name);
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var id in ids)
            using (var w = new StreamWriter(zip.CreateEntry($"{id}/SubModule.xml").Open()))
                w.Write($"<Module><Name value='{id}'/><Id value='{id}'/><Version value='v2.0.0'/><SubModules/></Module>");
        return path;
    }

    [Fact]
    public void DroppedModsAreInstalledIntoTheStoreAndPinnedInTheOpenProfile() => Sta(() =>
    {
        using var fixture = new Fixture();
        ModderLords.Core.Profiles.DownloadedMods.RootOverride = Path.Combine(fixture.Root, "store");
        var vm = fixture.ViewModel();
        try
        {
            vm.Rescan();
            var zip = DropZip(fixture.Root, "pack.zip", "DropA", "DropB");
            DropPreviewViewModel? shown = null;
            vm.ShowDropPreview = m => { shown = m; return true; };

            vm.DropFilesAsync([zip]).GetAwaiter().GetResult();

            Assert.NotNull(shown);
            Assert.Equal(vm.Profile.Name, shown!.SelectedProfile);
            Assert.False(shown.CanCopyToModules && shown.CopyToModules);   // off unless asked
            var saved = ProfileStore.Load(vm.Profile.Name);
            foreach (var id in new[] { "DropA", "DropB" })
            {
                var pm = Assert.Single(saved.Mods, m => m.Id == id);
                Assert.True(pm.Enabled);
                Assert.Equal(ModderLords.Core.Profiles.DownloadedMods.FolderFor(id, "v2.0.0"), pm.SourcePath);
                Assert.Contains(vm.Mods, r => r.Id == id && r.Enabled && r.Folder == pm.SourcePath);
            }
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "Modules", "DropA")));   // the game's folder is untouched
        }
        finally
        {
            ModderLords.Core.Profiles.DownloadedMods.RootOverride = null;
            ProfileStore.Delete(vm.Profile.Name, keepCopy: false);
        }
    });

    [Fact]
    public void EachDownloadedBuildOfOneVersionIsARowToSwitchTo() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("Twin");
        ModderLords.Core.Profiles.DownloadedMods.RootOverride = Path.Combine(fixture.Root, "store");
        try
        {
            var game = Path.Combine(fixture.Root, "Modules", "Twin");
            var nine = fixture.Copy(@"store\Twin\v1.0.0-coop.9-pre\Twin", "Twin");
            var ten = fixture.Copy(@"store\Twin\v1.0.0-coop.10-pre\Twin", "Twin");
            var vm = fixture.ViewModel();
            vm.Profile.Mods.Add(new ProfileMod { Id = "Twin", Enabled = true });
            vm.Rescan();

            // Having them changes nothing by itself: the launch would still use the game's copy.
            Assert.Equal(game, Assert.Single(vm.Mods, r => r.Id == "Twin" && r.Enabled).Folder);
            Assert.Equal(["v1.0.0", "v1.0.0-coop.10-pre", "v1.0.0-coop.9-pre"], vm.Mods.Where(r => r.Id == "Twin").Select(r => r.VersionLabel).Order(StringComparer.Ordinal));

            foreach (var folder in new[] { nine, ten })
            {
                vm.Mods.Single(r => r.Folder == folder).Enabled = true;
                vm.CollectProfileFromRows();
                Assert.Equal(folder, vm.Profile.Mods.Single(m => m.Id == "Twin").SourcePath);
                vm.Rescan();
                Assert.Equal(folder, Assert.Single(vm.Mods, r => r.Id == "Twin" && r.Enabled).Folder);
                Assert.Equal(3, vm.Mods.Count(r => r.Id == "Twin"));
            }
        }
        finally { ModderLords.Core.Profiles.DownloadedMods.RootOverride = null; }
    });

    [Fact]
    public void ADroppedCoopNightlyGoesIntoModulesCoopNightlyAndLeavesTheReleaseAlone() => Sta(() =>
    {
        using var fixture = new Fixture(); fixture.Module("Coop");
        ModderLords.Core.Profiles.DownloadedMods.RootOverride = Path.Combine(fixture.Root, "store");
        try
        {
            var vm = fixture.ViewModel();
            vm.Rescan();
            var zip = Path.Combine(fixture.Root, "BannerlordCoop-nightly.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(archive.CreateEntry("Modules/CoopNightly/SubModule.xml").Open()))
                w.Write("<Module><Name value='CoopNightly'/><Id value='CoopNightly'/><Version value='v0.1.8.300'/><SubModules/></Module>");
            DropPreviewViewModel? shown = null;
            vm.ShowDropPreview = m => { shown = m; return true; };

            vm.DropFilesAsync([zip]).GetAwaiter().GetResult();

            var item = Assert.Single(shown!.Items);
            Assert.True(item.ShowAct && item.Act);
            Assert.False(shown.HasMods);   // Coop is not a mod for the store
            Assert.Contains("v0.1.8.300", File.ReadAllText(Path.Combine(fixture.Root, "Modules", "CoopNightly", "SubModule.xml")));
            Assert.Contains("v1.0.0", File.ReadAllText(Path.Combine(fixture.Root, "Modules", "Coop", "SubModule.xml")));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "store")));
        }
        finally { ModderLords.Core.Profiles.DownloadedMods.RootOverride = null; }
    });

    [Fact]
    public void ASaveDroppedInPlayerModeIsListedButNothingIsDone() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        vm.Rescan();
        var save = Path.Combine(fixture.Root, "My World.sav");
        File.WriteAllBytes(save, [1, 2, 3]);
        DropPreviewViewModel? shown = null;
        vm.ShowDropPreview = m => { shown = m; return true; };

        vm.DropFilesAsync([save]).GetAwaiter().GetResult();

        var item = Assert.Single(shown!.Items);
        Assert.False(item.ShowAct);
        Assert.Contains("Host mode", item.Notes);
        Assert.Empty(shown.ChosenOthers);
    });

    [Fact]
    public void FilesDroppedOnAProfileInTheProfilesWindowGoIntoThatProfile() => Sta(() =>
    {
        using var fixture = new Fixture();
        ModderLords.Core.Profiles.DownloadedMods.RootOverride = Path.Combine(fixture.Root, "store");
        var vm = fixture.ViewModel();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var other = $"ui-drop-{stamp}";
        try
        {
            ProfileStore.Save(new Profile { Name = other, GameRoot = fixture.Root });
            vm.Rescan();
            DropPreviewViewModel? shown = null;
            vm.ShowDropPreview = m => { shown = m; return true; };
            var profiles = new ProfilesViewModel(vm) { Search = stamp };
            var row = Assert.Single(profiles.Rows);

            profiles.DropFilesOnAsync(row, [DropZip(fixture.Root, "pack.zip", "DropA")]).GetAwaiter().GetResult();

            Assert.Equal(other, shown!.SelectedProfile);
            Assert.Contains(ProfileStore.Load(other).Mods, m => m.Id == "DropA" && m.Enabled);
            Assert.DoesNotContain(vm.Profile.Mods, m => m.Id == "DropA");
        }
        finally
        {
            ModderLords.Core.Profiles.DownloadedMods.RootOverride = null;
            ProfileStore.Delete(other, keepCopy: false);
        }
    });

    [Fact]
    public void DroppedLogsAreReadAndShownWithoutWritingAnything() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel();
        vm.Rescan();
        var log = Path.Combine(fixture.Root, "rgl_log_123.txt");
        File.WriteAllLines(log, ["[10:00:00.000] System.NullReferenceException: Object reference not set to an instance of an object.",
            "[10:00:00.000]    at SomeMod.Behaviors.Thing.Tick()", "[10:00:00.001] next line"]);
        DropPreviewViewModel? shown = null;
        vm.ShowDropPreview = m => { shown = m; return true; };
        ModderLords.Core.Drops.LogDiagnosis? read = null;
        vm.ShowLogDiagnosis = (d, _) => read = d;

        vm.DropFilesAsync([log]).GetAwaiter().GetResult();

        Assert.True(Assert.Single(shown!.Items).ShowAct);
        var e = Assert.Single(read!.Exceptions);
        Assert.Equal("System.NullReferenceException", e.Signature.Type);
        Assert.Equal(["rgl_log_123.txt"], read.FilesRead);
    });

    [Fact]
    public void CancellingTheDropPreviewWritesNothing() => Sta(() =>
    {
        using var fixture = new Fixture();
        ModderLords.Core.Profiles.DownloadedMods.RootOverride = Path.Combine(fixture.Root, "store");
        try
        {
            var vm = fixture.ViewModel();
            vm.Rescan();
            vm.ShowDropPreview = _ => false;
            vm.DropFilesAsync([DropZip(fixture.Root, "pack.zip", "DropA")]).GetAwaiter().GetResult();
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "store")));
            Assert.DoesNotContain(vm.Profile.Mods, m => m.Id == "DropA");
        }
        finally { ModderLords.Core.Profiles.DownloadedMods.RootOverride = null; }
    });

    [Fact]
    public void ModsDroppedForAnotherProfileChangeOnlyThatProfile() => Sta(() =>
    {
        using var fixture = new Fixture();
        ModderLords.Core.Profiles.DownloadedMods.RootOverride = Path.Combine(fixture.Root, "store");
        var vm = fixture.ViewModel();
        var other = "ui-test-other-" + Guid.NewGuid().ToString("N");
        try
        {
            ProfileStore.Save(new Profile { Name = other, GameRoot = fixture.Root });
            vm.Rescan();
            vm.ShowDropPreview = _ => true;
            vm.DropFilesAsync([DropZip(fixture.Root, "pack.zip", "DropA")], other).GetAwaiter().GetResult();

            Assert.Contains(ProfileStore.Load(other).Mods, m => m.Id == "DropA" && m.Enabled);
            Assert.DoesNotContain(vm.Profile.Mods, m => m.Id == "DropA");
        }
        finally
        {
            ModderLords.Core.Profiles.DownloadedMods.RootOverride = null;
            ProfileStore.Delete(other, keepCopy: false);
        }
    });

    [Fact]
    public void Where_the_server_runs_lists_this_PC_and_the_Linux_machines_and_saves_the_choice_on_the_profile() => Sta(() =>
    {
        using var fixture = new Fixture();
        var name = "box-" + Guid.NewGuid().ToString("N")[..8];
        ModderLords.Remote.RemoteHosts.Save(new ModderLords.Remote.RemoteHost(name, "203.0.113.7", 2222, "root", "fingerprint"));
        var vm = fixture.ViewModel(); vm.Rescan(); vm.Mode = AppMode.Host;
        var host = vm.Host!;
        host.RefreshServerLocations();

        Assert.Equal("", host.ServerLocations[0].Value);
        Assert.Contains(host.ServerLocations, l => l.Value == name && l.Label.Contains("root@203.0.113.7:2222"));
        Assert.Equal("", host.ServerLocationValue);
        Assert.False(host.IsRemote);

        vm.IsDirty = false;
        host.ServerLocationValue = name;
        // The drop-down reports "nothing chosen" while its list is rebuilt; that is not the host picking This PC.
        void Emptied(object? _, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) { if (host.ServerLocations.Count == 0) host.ServerLocationValue = null!; }
        host.ServerLocations.CollectionChanged += Emptied;
        host.RefreshServerLocations();
        host.ServerLocations.CollectionChanged -= Emptied;
        Assert.Equal(name, vm.Profile.Server.RemoteHost);
        Assert.Equal(name, vm.Profile.Server.RemoteHost);
        Assert.True(host.IsRemote);
        Assert.True(vm.IsDirty);
        Assert.Contains("203.0.113.7:" + vm.Profile.Server.JoinPort, host.RemoteNote);
        Assert.Contains("keeps running", host.RemoteNote);

        host.ServerLocationValue = "";
        Assert.Null(vm.Profile.Server.RemoteHost);
        Assert.False(host.IsRemote);
        Assert.Equal("", host.RemoteNote);
    });

    [Fact]
    public void A_profile_naming_a_Linux_machine_this_PC_does_not_know_says_so() => Sta(() =>
    {
        using var fixture = new Fixture();
        var vm = fixture.ViewModel(); vm.Rescan(); vm.Mode = AppMode.Host;
        var host = vm.Host!;
        vm.Profile.Server.RemoteHost = "gone-" + Guid.NewGuid().ToString("N")[..8];
        host.RefreshServerLocations();

        Assert.Contains(host.ServerLocations, l => l.Value == vm.Profile.Server.RemoteHost && l.Label.Contains("not on this PC"));
        Assert.True(host.IsRemote);
        Assert.Contains("not in this PC's list", host.RemoteNote);
    });

    [Theory]
    [InlineData("box", "203.0.113.7", "22", "root", true)]
    [InlineData("", "203.0.113.7", "22", "root", false)]
    [InlineData("box", "", "22", "root", false)]
    [InlineData("box", "203.0.113 .7", "22", "root", false)]
    [InlineData("box", "203.0.113.7", "0", "root", false)]
    [InlineData("box", "203.0.113.7", "ssh", "root", false)]
    [InlineData("box", "203.0.113.7", "22", " ", false)]
    public void Add_Linux_server_explains_a_field_it_cannot_use(string name, string address, string port, string user, bool ok) =>
        Assert.Equal(ok, AddLinuxServerWindow.Problem(name, address, port, user) is null);

    [Fact]
    public void Where_the_server_runs_is_kept_in_the_profile_file()
    {
        var profile = new Profile { Name = "remote-roundtrip-" + Guid.NewGuid().ToString("N")[..8] };
        profile.Server.RemoteHost = "potato";
        ProfileStore.Save(profile);
        try { Assert.Equal("potato", ProfileStore.Load(profile.Name)!.Server.RemoteHost); }
        finally { ProfileStore.Delete(profile.Name, keepCopy: false); }
    }
}
