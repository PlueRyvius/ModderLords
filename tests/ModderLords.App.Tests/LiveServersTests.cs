using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ModderLords.App.ViewModels;
using ModderLords.Core.Compat;
using ModderLords.Core.Modules;
using ModderLords.Core.Launch;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>The Live Servers tab and the check before the game starts.</summary>
[Collection("launch history")]
public sealed class LiveServersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ModderLords-ui-tests", Guid.NewGuid().ToString("N"));
    private readonly string _name = "Lab Rat " + Guid.NewGuid().ToString("N")[..8];

    public LiveServersTests()
    {
        GamePaths.SteamLibrariesOverride = () => [Path.Combine(_root, "steam")];
        Directory.CreateDirectory(GamePaths.ClientBin(_root));
        File.WriteAllText(Path.Combine(GamePaths.ClientBin(_root), "Bannerlord.exe"), "fixture only");
        foreach (var id in new[] { "Native", "SandBoxCore", "Sandbox" }) Module(id, "v1.0.0");
    }

    public void Dispose()
    {
        GamePaths.SteamLibrariesOverride = null;
        LiveServers.Override = null;
        foreach (var n in ProfileStore.List().Where(n => n.StartsWith(_name, StringComparison.Ordinal))) ProfileStore.Delete(n, keepCopy: false);
        Directory.Delete(_root, true);
    }

    private void Module(string id, string version)
    {
        var folder = Path.Combine(_root, "Modules", id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), $"<Module><Name value='{id}'/><Id value='{id}'/><Version value='{version}'/><SubModules/></Module>");
    }

    private MainViewModel Main() => new(false)
    {
        Profile = new Profile { Name = "ui-test-" + Guid.NewGuid().ToString("N"), GameRoot = _root, DedicatedServerRoot = Path.Combine(_root, "no-server"),
            ClientOfficialModules = ["Native", "SandBoxCore", "Sandbox"] },
        CrashStatsCacheFactory = () => new ModderLords.Core.Reports.CrashStatsCache(Path.Combine(_root, "no-crash-stats"), null),
    };

    private void List(int revision, params (string Id, string Version)[] mods) => List(revision, mods.Select(m => new VerifiedMod { Id = m.Id, Version = m.Version, WorkshopId = 5 }).ToList());
    private void List(int revision, List<VerifiedMod> mods) => LiveServers.Override = new()
    {
        Servers = [new()
        {
            Id = "live:lab-rat", Name = _name, Address = "play.example.org:7210", Game = "v1.5.7", Revision = revision, RevisionDate = "2026-12-27", WorldStarted = "2026-12-20",
            Description = "Modular Smithing with Retinues, on a world everyone shares.", Changes = ["Smithing no longer loses a crafted weapon after a siege."], TryThis = ["Craft a weapon, then join a siege."],
            Mods = mods,
        }],
    };

    private static LiveServersViewModel Live(MainViewModel main)
    {
        main.Live.FetchList = () => Task.FromResult(CompatDbRemoteOutcome.Updated);
        main.Live.Ask = (text, _) => throw new InvalidOperationException("asked: " + text);
        main.Live.DownloadFromGitHub = _ => throw new InvalidOperationException("downloaded");
        main.Live.SubscribeFromWorkshop = _ => throw new InvalidOperationException("subscribed");
        return main.Live;
    }

    [Theory]
    [InlineData("v0.1.71", "Join", false)]
    [InlineData("v0.1.70", "Start the game", true)]
    public void The_card_has_Join_and_no_address_when_starting_the_game_joins(string compat, string button, bool byHand)
    {
        List(1, ("Coop", "v0.1.9"), ("ModderLords.Compat", compat));
        var server = LiveServers.Current.Single();
        var row = new LiveServerRow(server, new LiveServerCheck(server, [], new Profile { VerifiedId = server.Id }, false), true);
        Assert.Equal((button, !byHand), (row.StartText, row.JoinsByItself));
        Assert.Equal(byHand, row.ShowAddress);
        Assert.Equal(byHand, LiveServersViewModel.HowToJoin(server).Contains("play.example.org:7210"));
    }

    [Fact]
    public void Getting_ready_fetches_what_is_missing_and_opens_a_profile_of_its_own() => Sta(async () =>
    {
        List(1, ("Coop", "v0.1.9"), ("Smith", "v2.0.0"));
        Module("Coop", "v0.1.9");
        var main = Main();
        var live = Live(main);
        await live.Refresh();
        var row = Assert.Single(live.Rows);
        Assert.Equal((LiveServerState.NotSetUp, true, false), (row.State!.Value, row.CanGetReady, row.CanStart));
        Assert.Contains("Smith v2.0.0", row.StateDetail);

        // Steam has not delivered it yet: no profile is made that could not join.
        var asked = new List<string>();
        live.SubscribeFromWorkshop = items => { asked.AddRange(items.Select(i => i.ModId)); return false; };
        await live.GetReadyCommand.ExecuteAsync(row);
        Assert.Equal(["Smith"], asked);
        Assert.Contains("Still missing: Smith v2.0.0", live.Message);
        Assert.False(ProfileStore.Exists(_name));

        live.SubscribeFromWorkshop = _ => { Module("Smith", "v2.0.0"); return true; };
        await live.GetReadyCommand.ExecuteAsync(row);
        Assert.Contains("play.example.org:7210", live.Message);
        Assert.Equal((_name, "live:lab-rat", 1), (main.Profile.Name, main.Profile.VerifiedId, main.Profile.LiveRevision));
        row = Assert.Single(live.Rows);
        Assert.True(row.IsOpen);
        Assert.True(row.CanStart);
        Assert.True(await live.BeforePlayAsync());
    });

    [Fact]
    public void A_mod_from_Nexus_is_a_link_on_the_card() => Sta(async () =>
    {
        List(1, (List<VerifiedMod>)[new() { Id = "Coop", Version = "v0.1.9", WorkshopId = 5 }, new() { Id = "Hats", Version = "v1.0.0", Page = "https://www.nexusmods.com/mountandblade2bannerlord/mods/1" }]);
        Module("Coop", "v0.1.9");
        var live = Live(Main());
        await live.Refresh();
        Assert.Equal("https://www.nexusmods.com/mountandblade2bannerlord/mods/1", Assert.Single(Assert.Single(live.Rows).ByHand).Url);
        await live.GetReadyCommand.ExecuteAsync(live.Rows[0]);
        Assert.Contains("Download Hats", live.Message);
        Module("Hats", "v1.0.0");
        await live.GetReadyCommand.ExecuteAsync(live.Rows[0]);
        Assert.True(Assert.Single(live.Rows).CanStart);
    });

    [Fact]
    public void Play_offers_to_update_when_the_server_moved_on() => Sta(async () =>
    {
        List(1, ("Coop", "v0.1.9"));
        Module("Coop", "v0.1.9");
        var main = Main();
        var live = Live(main);
        await live.Refresh();
        await live.GetReadyCommand.ExecuteAsync(live.Rows[0]);

        List(2, ("Coop", "v0.1.9"), ("Smith", "v2.0.0"));
        Module("Smith", "v2.0.0");
        await live.Refresh();
        Assert.Equal(LiveServerState.UpdateNeeded, live.Rows[0].State);
        Assert.Contains("Smith v2.0.0 is new", live.Rows[0].StateDetail);

        var answer = MessageBoxResult.Cancel;
        live.Ask = (text, _) => { Assert.Contains("Smith v2.0.0 is new", text); return answer; };
        Assert.False(await live.BeforePlayAsync());
        answer = MessageBoxResult.No;
        Assert.True(await live.BeforePlayAsync());
        Assert.Equal(1, main.Profile.LiveRevision);
        Assert.NotNull(await live.MovedOnAsync());
        answer = MessageBoxResult.Yes;
        Assert.True(await live.BeforePlayAsync());
        Assert.Equal(2, main.Profile.LiveRevision);
        Assert.Equal(["Coop", "Smith"], main.Profile.EnabledMods.Select(m => m.Id));
        Assert.Null(await live.MovedOnAsync());
    });

    [Fact]
    public void Being_ahead_is_said_and_there_is_nothing_to_press() => Sta(async () =>
    {
        List(1, ("Coop", "v0.1.9"));
        Module("Coop", "v0.1.9");
        var main = Main();
        var live = Live(main);
        await live.Refresh();
        await live.GetReadyCommand.ExecuteAsync(live.Rows[0]);
        Module("Coop", "v0.1.10");
        await live.Refresh();
        var row = live.Rows[0];
        Assert.Equal((LiveServerState.Ahead, false, false), (row.State!.Value, row.CanGetReady, row.CanStart));
        Assert.Contains("Coop v0.1.9, you have v0.1.10", row.StateDetail);
        live.Ask = (_, buttons) => { Assert.Equal(MessageBoxButton.OKCancel, buttons); return MessageBoxResult.Cancel; };
        Assert.False(await live.BeforePlayAsync());
    });

    [Fact]
    public void Without_a_list_the_game_still_starts_and_with_downloads_off_none_is_shown() => Sta(async () =>
    {
        List(1, ("Coop", "v0.1.9"));
        Module("Coop", "v0.1.9");
        var main = Main();
        var live = Live(main);
        Assert.True(await live.BeforePlayAsync());   // not a Live Server's profile: nothing is asked or fetched
        await live.Refresh();
        await live.GetReadyCommand.ExecuteAsync(live.Rows[0]);
        List(2, ("Coop", "v0.1.10"));
        foreach (var outcome in new[] { CompatDbRemoteOutcome.Unreachable, CompatDbRemoteOutcome.Rejected, CompatDbRemoteOutcome.Disabled })
        {
            live.FetchList = () => Task.FromResult(outcome);
            Assert.True(await live.BeforePlayAsync());
        }
        live.PlayWait = TimeSpan.FromMilliseconds(50);
        live.FetchList = () => new TaskCompletionSource<CompatDbRemoteOutcome>().Task;
        Assert.True(await live.BeforePlayAsync());

        live.FetchList = () => Task.FromResult(CompatDbRemoteOutcome.Disabled);
        await live.Refresh();
        Assert.Empty(live.Rows);
        Assert.Contains("turned off", live.ListNote);
    });

    [Fact]
    public void Changing_a_Live_Servers_mods_makes_a_profile_of_your_own() => Sta(async () =>
    {
        List(1, ("Coop", "v0.1.9"));
        Module("Coop", "v0.1.9");
        Module("Hats", "v1.0.0");
        var main = Main();
        var live = Live(main);
        await live.Refresh();
        await live.GetReadyCommand.ExecuteAsync(live.Rows[0]);
        main.Mods.Single(m => m.Id == "Hats").Enabled = true;
        main.AskOwnCopyName = _ => throw new InvalidOperationException("asked as a verified profile");
        main.AskOwnLiveCopyName = _ => _name + " mine";
        main.SaveProfileCommand.Execute(null);
        Assert.Equal((_name + " mine", null, null), (main.Profile.Name, main.Profile.VerifiedId, main.Profile.LiveRevision));
        Assert.Equal(["Coop"], ProfileStore.Load(_name)!.EnabledMods.Select(m => m.Id));
    });

    [Fact]
    public void The_tab_lays_out_its_cards() => Sta(async () =>
    {
        List(1, (List<VerifiedMod>)[new() { Id = "Coop", Version = "v0.1.9", WorkshopId = 5 }, new() { Id = "Hats", Version = "v1.0.0", Page = "https://www.nexusmods.com/mountandblade2bannerlord/mods/1" }]);
        Module("Coop", "v0.1.9");
        var live = Live(Main());
        await live.Refresh();
        var view = new LiveServersView { DataContext = live };
        Snapshot(view, "live-servers-not-set-up.png");
        Module("Hats", "v1.0.0");
        await live.GetReadyCommand.ExecuteAsync(live.Rows[0]);
        Snapshot(view, "live-servers-ready.png");
    });

    private static void Snapshot(FrameworkElement root, string file)
    {
        const int width = 960, height = 620;
        for (var i = 0; i < 2; i++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        }
        Assert.True(root.ActualHeight > 0);
        if (Environment.GetEnvironmentVariable("MODDERLORDS_SNAPSHOT_DIR") is not { Length: > 0 } dir) return;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var white = new DrawingVisual();
        using (var dc = white.RenderOpen()) dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
        bitmap.Render(white);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(dir, file));
        encoder.Save(stream);
    }

    /// <summary>On a UI thread that pumps, so what follows an await runs where the app would run it.</summary>
    private static void Sta(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var frame = new DispatcherFrame();
            async void Run() { try { await test(); } catch (Exception ex) { failure = ex; } finally { frame.Continue = false; } }
            Run();
            Dispatcher.PushFrame(frame);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "UI test did not finish");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
