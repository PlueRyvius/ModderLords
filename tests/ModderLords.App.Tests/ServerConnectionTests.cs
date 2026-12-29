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
        public bool Send(string command)
        {
            if (command == "stop") Interlocked.Increment(ref Changes);
            foreach (var l in Answer(command)) _line?.Invoke(l);
            return true;
        }
        /// <summary>What the server prints for a command, and any other line it prints while connected.</summary>
        public Func<string, IEnumerable<string>> Answer = _ => [];
        public void Print(string l) => _line!(l);
        private volatile Action<string>? _line;
        public int? MainPid() => Active ? 4242 : null;
        public int? ExitCode() => 0;
        public RemoteProcessSample? Sample(int pid) => null;
        public int ProcessorCount() => 4;
        public void Exit() { Active = false; _wake.Writer.TryWrite(true); }
        public async Task TailAsync(int pid, int skipLines, Action<string> line, CancellationToken cancel)
        {
            Interlocked.Increment(ref Tails);
            _line = line;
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
        public readonly List<IReadOnlyList<string>> Asked = [];
        public MachineChoice Answer = new(null, Keep: true);
        /// <summary>This test's machine only: others may be left in the shared list of machines.</summary>
        public ServerRow Row(string name) => Assert.Single(Host.YourServers, r => r.Machine == Box && r.Name == name);
        public bool Lists(string name) => Host.YourServers.Any(r => r.Machine == Box && r.Name == name);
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
            foreach (var (name, box) in new[] { (Remote, Box), (Local, null) })
            {
                var p = new Profile { Name = name, GameRoot = Root, DedicatedServerRoot = Path.Combine(Root, "no-server") };
                p.Server.RemoteHost = box;
                ProfileStore.Save(p);
            }
            Servers.Add(new RemoteServer(RemoteHosts.Slug(Remote), Remote, true, 4200));
            Main = new MainViewModel(false) { Profile = ProfileStore.Load(Local)! };
            // The machine is added after the stand-ins below: Host mode looks at every machine at once, and one another test
            // left behind would be looked for on the network.
            Directory.CreateDirectory(RemoteHosts.Dir);
            File.Delete(Path.Combine(RemoteHosts.Dir, "hosts.json"));
            Main.Mode = AppMode.Host;
            Host.ReadServers = _ => Servers;
            Host.CreateRemoteControl = (_, _) => Machine;
            Host.AskAboutMachine = (_, _, others) => { Asked.Add(others); return Answer; };
            // Port 9 on this PC: the settings mirror, which these tests do not look at, fails at once.
            RemoteHosts.Save(new RemoteHost(Box, "127.0.0.1", 9, "root", "fingerprint"));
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
        Until(() => s.Host.LinkText == $"Not connected to a server. {s.Remote} is running on {s.Box}.");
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
    public void The_characters_are_read_again_once_the_admin_commands_are_ready() => Sta(() =>
    {
        using var s = new Setup();
        var ready = false;
        s.Machine.Log.Remove(Players2);
        s.Machine.Answer = command =>
        {
            if (!command.StartsWith("modderlords.", StringComparison.Ordinal)) return [];
            var (name, id) = (command.Split(' ')[0]["modderlords.".Length..], command.Split(' ')[1]);
            return !ready ? [$"[DedicatedServer] no game console command 'modderlords.{name}'"]
                : [$"@ML@{{\"ev\":\"{name}\",\"req\":\"{id}\",\"ok\":true,\"list\":[{{\"steamId\":\"1\",\"name\":\"Gweth\",\"online\":true}}],\"settlements\":[],\"clans\":[]}}"];
        };
        var characters = s.Host.Characters;
        s.Main.SwitchTo(s.Remote, out _);
        // The server says it is up a moment before its admin commands exist.
        Until(() => characters.Headline == ModderLords.Coop.Admin.AdminClient.NotLoaded);
        Assert.Empty(characters.Players);

        ready = true;
        s.Machine.Print("[ModderLords.Compat] server admin commands ready; ban list /x/bans.json");
        Until(() => characters.HoldingStatus.StartsWith("0 town(s)", StringComparison.Ordinal));
        Assert.Equal("Gweth", Assert.Single(characters.Players).Name);
        Assert.Equal("", characters.Headline);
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

    [Fact]
    public void Your_servers_lists_what_can_be_managed_opened_or_only_seen() => Sta(() =>
    {
        using var s = new Setup();
        s.Servers[0] = s.Servers[0] with { Serving = true, Players = 2, Live = true };
        s.Servers.Add(new RemoteServer("old-test", null, true, 4300));
        s.Servers.Add(new RemoteServer("left-over", null, false, 4200));
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => s.Lists("old-test") && !s.Host.IsReadingServers);

        var lab = s.Row(s.Remote);
        Assert.Equal((true, false, true, "Up · 2 players"), (lab.CanManage, lab.CanOpen, lab.IsLive, lab.Status));
        var old = s.Row("old-test");
        Assert.False(old.CanManage || old.CanOpen || old.CanDisconnect);
        Assert.Contains("No profile on this PC", old.Tip);
        Assert.False(s.Lists("left-over"));   // stopped, and nobody here to open it for

        // Stopped, it can still be opened.
        s.Servers[0] = s.Servers[0] with { Running = false, Serving = false, Players = null };
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => s.Row(s.Remote).CanOpen);
        Assert.Equal("Stopped", s.Row(s.Remote).Status);

        s.Host.ReadServers = _ => throw new IOException("no route to host");
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => s.Lists(s.Box));
        Assert.Equal((true, "no route to host"), (s.Row(s.Box).IsProblem, s.Row(s.Box).Tip));
        Assert.Equal(0, s.Machine.Changes);
    });

    [Fact]
    public void Manage_opens_the_servers_profile_and_connects_and_the_list_says_so() => Sta(() =>
    {
        using var s = new Setup();
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => s.Lists(s.Remote));
        s.Host.ManageServerCommand.Execute(s.Row(s.Remote));
        Until(() => s.Host.IsServing);
        Assert.Equal(s.Remote, s.Main.Profile.Name);
        Until(() => s.Row(s.Remote) is { IsConnected: true, CanDisconnect: true, CanManage: false, Status: "Up · 2 players" });

        s.Host.DisconnectCommand.Execute(null);
        Until(() => !s.Host.IsLaunching && s.Row(s.Remote).CanManage);
        s.Host.ManageServerCommand.Execute(s.Row(s.Remote));   // its profile is already open
        Until(() => s.Host.IsServing);
        Assert.False(s.Main.IsDirty);
        Assert.Equal(0, s.Machine.Changes);
    });

    [Fact]
    public void A_machine_that_is_off_holds_up_neither_the_others_nor_the_question() => Sta(() =>
    {
        using var s = new Setup();
        using var off = new ManualResetEventSlim();
        var looks = 0;
        RemoteHosts.Save(new RemoteHost("off-" + s.Tag, "127.0.0.1", 9, "root", "fingerprint"));
        s.Host.ReadServers = h => { if (h.Name == s.Box) { Interlocked.Increment(ref looks); return s.Servers; } off.Wait(TimeSpan.FromSeconds(30)); throw new IOException("timed out"); };
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => s.Lists(s.Remote));
        s.Host.RefreshServersCommand.Execute(null);   // and again while the other is still being tried
        Until(() => Volatile.Read(ref looks) == 2);
        s.Answer = new MachineChoice(null, Keep: false);
        s.Host.ServerLocationValue = s.Box;
        Until(() => s.Asked.Count == 1);
        Assert.True(s.Host.IsReadingServers);
        off.Set();
        Until(() => !s.Host.IsReadingServers);
        Assert.Contains(s.Host.YourServers, r => r.IsProblem && r.Machine == "off-" + s.Tag);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Picking_a_machine_that_runs_another_server_offers_to_manage_that_one(bool listed) => Sta(() =>
    {
        using var s = new Setup();
        s.Answer = new MachineChoice(s.Remote, Keep: false);
        if (listed) { s.Host.RefreshServersCommand.Execute(null); Until(() => s.Lists(s.Remote) && !s.Host.IsReadingServers); }
        else s.Main.IsDirty = false;
        // Not read before: the choice counts as an edit by then, and the question about unsaved changes is not for a test.
        s.Host.ServerLocationValue = s.Box;
        if (!listed) s.Answer = new MachineChoice(null, Keep: false);
        Until(() => s.Asked.Count == 1);
        Assert.Equal([s.Remote], s.Asked[0]);
        if (listed)
        {
            Until(() => s.Host.IsServing);
            Assert.Equal(s.Remote, s.Main.Profile.Name);
            Assert.False(s.Main.IsDirty);
        }
        else Until(() => s.Main.Profile.Server.RemoteHost is null);
        Assert.Null(ProfileStore.Load(s.Local)!.Server.RemoteHost);
        Assert.Equal(0, s.Machine.Changes);
    });

    [Fact]
    public void Running_another_server_there_too_keeps_the_choice_and_cancel_puts_it_back() => Sta(() =>
    {
        using var s = new Setup();
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => s.Lists(s.Remote) && !s.Host.IsReadingServers);
        s.Host.ServerLocationValue = s.Box;
        Until(() => s.Asked.Count == 1);
        For(TimeSpan.FromMilliseconds(100));
        Assert.Equal((s.Box, true), (s.Main.Profile.Server.RemoteHost, s.Main.IsDirty));

        s.Host.ServerLocationValue = "";
        s.Main.IsDirty = false;
        s.Answer = new MachineChoice(null, Keep: false);
        s.Host.ServerLocationValue = s.Box;
        Until(() => s.Asked.Count == 2 && s.Main.Profile.Server.RemoteHost is null);
        Assert.Equal("", s.Host.ServerLocationValue);
        Assert.False(s.Main.IsDirty);
        Assert.Equal(s.Local, s.Main.Profile.Name);

        // Nothing else runs there: nothing to ask.
        s.Servers.Clear();
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => !s.Lists(s.Remote) && !s.Host.IsReadingServers);
        s.Host.ServerLocationValue = s.Box;
        For(TimeSpan.FromMilliseconds(200));
        Assert.Equal(2, s.Asked.Count);
    });

    [Fact]
    public void The_line_points_at_a_running_server_of_another_profile() => Sta(() =>
    {
        using var s = new Setup();
        s.Host.RefreshServersCommand.Execute(null);
        Until(() => s.Lists(s.Remote));
        Assert.Equal($"Not connected to a server. {s.Remote} is running on {s.Box}.", s.Host.LinkText);
        Assert.True(s.Host.ShowManageHint);
        s.Host.ManageServerCommand.Execute(s.Host.HintServer);
        Until(() => s.Host.IsServing);
        Assert.False(s.Host.ShowManageHint);
        s.Host.DisconnectCommand.Execute(null);
        Until(() => !s.Host.IsLaunching);
        Assert.False(s.Host.ShowManageHint);   // its own server: that is what Connect is for
        Assert.True(s.Host.ShowConnect);
    });

    [Fact]
    public void The_question_has_a_button_for_every_server() => Sta(() =>
    {
        var window = new MachineInUseWindow("potato", "!Modular", ["Lab_Rat 1", "Winter"]);
        var manage = ((System.Windows.Controls.StackPanel)window.FindName("ManageButtons")).Children.OfType<System.Windows.Controls.Button>().ToList();
        Assert.Equal(["Manage Lab_Rat 1", "Manage Winter"], manage.Select(b => ((System.Windows.Controls.TextBlock)b.Content).Text));
        Assert.Equal(new MachineChoice(null, false), window.Choice);
        manage[1].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal(new MachineChoice("Winter", false), window.Choice);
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
