using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using System.Windows.Threading;
using ModderLords.App.ViewModels;
using ModderLords.Core.Launch;
using ModderLords.Core.Profiles;
using ModderLords.Remote;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>Connecting to, leaving and switching away from a server on a Linux machine (docs/YOUR-SERVERS.md).</summary>
[Collection("launch history")]
public class ServerConnectionTests
{
    private const string Players2 = "@DS@{\"ev\":\"players\",\"list\":[{\"name\":\"A\"},{\"name\":\"B\"}]}";

    /// <summary>A machine whose server runs until the test ends it. Counts everything that would change it.</summary>
    private sealed class FakeMachine : IRemoteServerControl
    {
        private readonly Channel<bool> _wake = Channel.CreateUnbounded<bool>();
        public readonly List<string> Log = ["loading", "SERVING on 4200", Players2];
        public volatile bool Active = true;
        public int Changes, Tails;
        public bool IsActive() => Active;
        public void Start() => Interlocked.Increment(ref Changes);
        public Task StopAsync(TimeSpan graceful) { Interlocked.Increment(ref Changes); return Task.CompletedTask; }
        // Reading the player list is a console command too, and changes nothing.
        public bool Send(string command) { if (command == "stop") Interlocked.Increment(ref Changes); return true; }
        public int? MainPid() => Active ? 4242 : null;
        public int? ExitCode() => 0;
        public RemoteProcessSample? Sample(int pid) => null;
        public int ProcessorCount() => 4;
        public void Exit() { Active = false; _wake.Writer.TryWrite(true); }
        public async Task TailAsync(int pid, int skipLines, Action<string> line, CancellationToken cancel)
        {
            Interlocked.Increment(ref Tails);
            foreach (var l in Log.Skip(skipLines)) line(l);
            await _wake.Reader.ReadAsync(cancel);
        }
        public void Dispose() { }
    }

    private sealed class Setup : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "ModderLords-ui-tests", Guid.NewGuid().ToString("N"));
        public readonly string Tag = Guid.NewGuid().ToString("N")[..8];
        public readonly FakeMachine Machine = new();
        public readonly MainViewModel Main;
        public readonly List<RemoteServer> Servers = [];
        public string Remote => "Remote " + Tag;
        public string Local => "Local " + Tag;
        public string Box => "box-" + Tag;
        public HostViewModel Host => Main.Host!;

        public Setup()
        {
            GamePaths.SteamLibrariesOverride = () => [Path.Combine(Root, "no-steam")];
            Directory.CreateDirectory(GamePaths.ClientBin(Root));
            File.WriteAllText(Path.Combine(GamePaths.ClientBin(Root), "Bannerlord.exe"), "fixture only");
            foreach (var id in new[] { "Native", "SandBoxCore", "Sandbox" })
            {
                Directory.CreateDirectory(Path.Combine(Root, "Modules", id));
                File.WriteAllText(Path.Combine(Root, "Modules", id, "SubModule.xml"), $"<Module><Name value='{id}'/><Id value='{id}'/><Version value='v1.0.0'/><SubModules/></Module>");
            }
            // Port 9 on this PC: the settings mirror, which these tests do not look at, fails at once.
            RemoteHosts.Save(new RemoteHost(Box, "127.0.0.1", 9, "root", "fingerprint"));
            foreach (var (name, box) in new[] { (Remote, Box), (Local, null) })
            {
                var p = new Profile { Name = name, GameRoot = Root, DedicatedServerRoot = Path.Combine(Root, "no-server") };
                p.Server.RemoteHost = box;
                ProfileStore.Save(p);
            }
            Servers.Add(new RemoteServer(RemoteHosts.Slug(Remote), Remote, true, 4200));
            Main = new MainViewModel(false) { Profile = ProfileStore.Load(Local)! };
            Main.Mode = AppMode.Host;
            Host.ReadServers = _ => Servers;
            Host.CreateRemoteControl = (_, _) => Machine;
        }

        public void Dispose()
        {
            Host.Leave();
            GamePaths.SteamLibrariesOverride = null;
            foreach (var n in new[] { Remote, Local }) ProfileStore.Delete(n, keepCopy: false);
            Directory.Delete(Root, true);
        }
    }

    [Fact]
    public void Opening_the_profile_connects_and_switching_away_leaves_the_server_running() => Sta(() =>
    {
        using var s = new Setup();
        Assert.Equal(ServerLink.None, s.Host.Link);
        Assert.False(s.Host.ShowConnect);   // its server is on this PC
        var before = File.ReadAllText(ProfileStore.PathFor(s.Remote));

        Assert.True(s.Main.SwitchTo(s.Remote, out _));
        Until(() => s.Host.IsServing);
        Assert.Equal(ServerLink.Connected, s.Host.Link);
        Until(() => s.Host.LinkText == $"Connected to {s.Remote} on {s.Box} · up · 2 players");
        Assert.True(s.Host.ShowDisconnect);
        Assert.Equal(before, File.ReadAllText(ProfileStore.PathFor(s.Remote)));   // connecting saved nothing

        Assert.True(s.Main.SwitchTo(s.Local, out var why), why);
        Assert.Equal(s.Local, s.Main.Profile.Name);
        Assert.False(s.Host.IsRunning);
        Until(() => !s.Host.IsLaunching);
        Assert.Equal("This profile's server is not running.", s.Host.LinkText);
        Assert.True(s.Host.LaunchCommand.CanExecute(null));

        // And back, without a pause: the run it left must not get in the way of the new connection.
        Assert.True(s.Main.SwitchTo(s.Remote, out _));
        Assert.True(s.Main.SwitchTo(s.Local, out _));
        Assert.True(s.Main.SwitchTo(s.Remote, out _));
        Until(() => s.Host.IsServing);
        Assert.Equal(s.Remote, s.Host.ClientProfile.Name);
        Assert.Equal(0, s.Machine.Changes);
    });

    [Fact]
    public void Disconnect_stays_disconnected_until_Connect_is_pressed() => Sta(() =>
    {
        using var s = new Setup();
        s.Main.SwitchTo(s.Remote, out _);
        Until(() => s.Host.IsServing);
        s.Host.DisconnectCommand.Execute(null);
        Until(() => !s.Host.IsLaunching);
        Assert.Equal(ServerLink.None, s.Host.Link);
        Assert.Contains("keeps running", s.Main.Status);
        Assert.True(s.Host.ShowConnect);
        Assert.False(s.Host.StopCommand.CanExecute(null));

        s.Host.ConnectCommand.Execute(null);
        Until(() => s.Host.IsServing);
        Assert.Equal(0, s.Machine.Changes);
    });

    [Fact]
    public void Connecting_keeps_unsaved_edits_unsaved() => Sta(() =>
    {
        using var s = new Setup();
        s.Main.SwitchTo(s.Local, out _);
        s.Host.ServerLocationValue = s.Box;   // "potato" picked for another profile, not saved
        s.Servers[0] = s.Servers[0] with { Slug = RemoteHosts.Slug(s.Local), ProfileName = s.Local };
        s.Host.ConnectCommand.Execute(null);
        Until(() => s.Host.IsServing);
        Assert.True(s.Main.IsDirty);
        Assert.Null(ProfileStore.Load(s.Local)!.Server.RemoteHost);
    });

    [Fact]
    public void The_line_says_why_it_is_not_connected() => Sta(() =>
    {
        using var s = new Setup();
        s.Servers[0] = s.Servers[0] with { Running = false };
        s.Main.SwitchTo(s.Remote, out _);
        Until(() => s.Host.LinkText == $"{s.Remote} is not running on {s.Box}.");
        Assert.True(s.Host.LinkIsWarning);

        s.Host.ReadServers = _ => throw new IOException("no route to host");
        s.Host.ConnectCommand.Execute(null);
        Until(() => s.Host.LinkText == $"Could not reach {s.Box}: no route to host");
        Assert.True(s.Host.ShowConnect);
    });

    [Fact]
    public void A_slow_answer_about_the_profile_left_behind_is_ignored() => Sta(() =>
    {
        using var s = new Setup();
        using var answer = new ManualResetEventSlim();
        s.Host.ReadServers = _ => { answer.Wait(TimeSpan.FromSeconds(20)); return s.Servers; };
        s.Main.SwitchTo(s.Remote, out _);
        Assert.Equal(ServerLink.Connecting, s.Host.Link);
        Assert.True(s.Main.SwitchTo(s.Local, out _));
        answer.Set();
        For(TimeSpan.FromMilliseconds(300));
        Assert.Equal(ServerLink.None, s.Host.Link);
        Assert.Equal(0, s.Machine.Tails);
    });

    [Fact]
    public void A_server_that_stops_by_itself_is_waited_for_and_the_wait_can_be_called_off() => Sta(() =>
    {
        using var s = new Setup();
        s.Main.SwitchTo(s.Remote, out _);
        Until(() => s.Host.IsServing);
        s.Machine.Exit();
        Until(() => s.Host.Link == ServerLink.Waiting);
        s.Host.DisconnectCommand.Execute(null);
        Assert.Equal(ServerLink.None, s.Host.Link);
    });

    [Fact]
    public void Launching_beside_another_server_on_the_same_port_is_refused_before_anything_is_sent() => Sta(() =>
    {
        using var s = new Setup();
        s.Host.ServerLocationValue = s.Box;
        s.Host.LaunchCommand.Execute(null);
        Until(() => !s.Host.IsLaunching);
        Assert.Contains($"already runs \"{s.Remote}\" on join port 4200. Port 4201 is free", s.Host.LinkText);
        Assert.Equal(0, s.Machine.Changes);
        Assert.Equal(0, s.Machine.Tails);
    });

    [Fact]
    public void The_box_for_where_the_server_runs_still_shows_the_choice_after_its_list_is_rebuilt() => Sta(() =>
    {
        using var s = new Setup();
        s.Host.ServerLocationValue = s.Box;
        var box = new System.Windows.Controls.ComboBox { SelectedValuePath = "Value", ItemsSource = s.Host.ServerLocations, DataContext = s.Host };
        box.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, nameof(HostViewModel.ServerLocationValue));
        for (var i = 0; i < 2; i++)
        {
            s.Host.RefreshServerLocations();
            Assert.Equal(s.Box, (box.SelectedItem as HostViewModel.ServerLocation)?.Value);
        }
        Assert.Equal(s.Box, s.Main.Profile.Server.RemoteHost);
    });

    [Theory]
    [InlineData("@DS@{\"ev\":\"players\",\"list\":[]}", 0)]
    [InlineData("12:00 @DS@{\"ev\":\"players\",\"list\":[{\"id\":\"1\"}]}", 1)]
    [InlineData("@DS@{\"ev\":\"players\",\"list\":[{", null)]
    [InlineData("@DS@{\"ev\":\"other\"}", null)]
    public void Players_are_counted_from_Coops_line(string line, int? players) => Assert.Equal(players, HostViewModel.PlayersOnline(line));

    private static void For(TimeSpan time) { var end = DateTime.UtcNow + time; while (DateTime.UtcNow < end) Step(); }
    private static void Step() { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(10); }
    private static void Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition()) { Assert.True(DateTime.UtcNow < deadline, "the condition was not met in time"); Step(); }
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try { action(); } catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "UI test did not finish");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
