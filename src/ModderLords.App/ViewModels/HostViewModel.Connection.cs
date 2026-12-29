using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using ModderLords.App.Localization;
using ModderLords.Core.Logs;
using ModderLords.Core.Profiles;
using ModderLords.Core.Smoke;
using ModderLords.Remote;

namespace ModderLords.App.ViewModels;

/// <summary>What the line at the top of the window says about the server (docs/YOUR-SERVERS.md).</summary>
public enum ServerLink
{
    None,
    /// <summary>Looking whether the profile's server runs on its Linux machine, or reconnecting to it.</summary>
    Connecting,
    /// <summary>Watching a server on a Linux machine.</summary>
    Connected,
    /// <summary>The Linux machine stopped answering; its server is probably still running.</summary>
    Lost,
    /// <summary>The server on the Linux machine stopped by itself and may come back (a restart, a crash).</summary>
    Waiting,
    /// <summary>A launch is being prepared.</summary>
    Starting,
    /// <summary>The server runs on this PC.</summary>
    ThisPc,
}

/// <summary>
/// Connecting to and leaving a server on a Linux machine. Neither changes anything there or stops it: connecting reads
/// its log and console, and leaving only stops reading.
/// </summary>
public partial class HostViewModel
{
    // Replaced in tests, which have no Linux machine.
    internal Func<RemoteHost, IReadOnlyList<RemoteServer>> ReadServers { get; set; } = RemoteServerList.Read;
    internal Func<RemoteHost, string, IRemoteServerControl> CreateRemoteControl { get; set; } = (host, profile) => new SshServerControl(host, RemoteLayout.For(profile));

    /// <summary>Goes up when a server is launched, connected to or left. What an earlier one still has to say is dropped.</summary>
    private volatile int _session;
    /// <summary>Goes up when a new look at a Linux machine starts, or an earlier one no longer matters.</summary>
    private int _look;
    /// <summary>The launch flow is reconnecting to a running server, not starting one.</summary>
    private bool _attaching;
    /// <summary>A left server's launch flow has not ended yet.</summary>
    private bool _leaving;
    private Task _leftCleanup = Task.CompletedTask;
    private bool _lost;
    private string? _lookingAt, _waitingFor;
    private string _linkProblem = "";
    private int? _playersOnline;

    public ServerLink Link =>
        IsRunning ? _engine is LinuxServerHost ? _lost ? ServerLink.Lost : ServerLink.Connected : ServerLink.ThisPc
        : _launching && !_leaving ? _attaching ? ServerLink.Connecting : ServerLink.Starting
        : _lookingAt is not null ? ServerLink.Connecting
        : _waitingFor is not null ? ServerLink.Waiting
        : ServerLink.None;

    public string LinkText
    {
        get
        {
            var name = (_runningProfile ?? Profile).Name;
            var machine = (_runningProfile ?? Profile).Server.RemoteHost ?? "";
            return Link switch
            {
                ServerLink.Connecting => Loc.F("Connecting to {0} on {1}…", name, machine),
                ServerLink.Connected => Loc.F("Connected to {0} on {1}", name, machine) + UpText(),
                ServerLink.Lost => Loc.F("Lost the connection to {0}. The server is probably still running; trying again…", machine),
                ServerLink.Waiting => Loc.F("{0} stopped on {1}. Waiting for it to come back…", name, machine),
                ServerLink.Starting => Loc.F("Starting {0}…", name),
                ServerLink.ThisPc => Loc.F("Hosting {0} on this PC", name) + UpText(),
                _ => IdleText(),
            };
        }
    }

    private string IdleText()
    {
        var text = _linkProblem.Length > 0 ? _linkProblem
            : IsRemote || HintServer is not null ? Loc.T("Not connected to a server.") : Loc.T("This profile's server is not running.");
        return text + HintText(text);
    }

    private string UpText() => " · " + (!IsServing ? Loc.T("loading the world")
        : Loc.T("up") + (_playersOnline switch { null => "", 1 => " · " + Loc.T("1 player"), { } n => " · " + Loc.F("{0} players", n) }));

    /// <summary>Colours the line: a server is there.</summary>
    public bool LinkIsUp => Link is ServerLink.Connected or ServerLink.ThisPc;
    /// <summary>Colours the line: something needs reading.</summary>
    public bool LinkIsWarning => Link is ServerLink.Lost or ServerLink.Waiting || (Link == ServerLink.None && _linkProblem.Length > 0);
    public bool ShowDisconnect => Link is ServerLink.Connecting or ServerLink.Connected or ServerLink.Lost or ServerLink.Waiting;
    public bool ShowConnect => Link == ServerLink.None && IsRemote;

    private void RefreshLink()
    {
        OnPropertyChanged(nameof(Link));
        OnPropertyChanged(nameof(LinkText));
        OnPropertyChanged(nameof(LinkIsUp));
        OnPropertyChanged(nameof(LinkIsWarning));
        OnPropertyChanged(nameof(ShowDisconnect));
        OnPropertyChanged(nameof(ShowConnect));
        ConnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        OnLinkChanged();
    }

    /// <summary>Coop's own line when someone joins or leaves, which lists everyone who is on.</summary>
    internal static int? PlayersOnline(string line)
    {
        const string start = SmokeSignals.ServerEventMarker + "{\"ev\":\"players\"";
        var at = line.IndexOf(start, StringComparison.Ordinal);
        if (at < 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(line[(at + SmokeSignals.ServerEventMarker.Length)..]);
            return doc.RootElement.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : null;
        }
        catch (JsonException) { return null; }
    }

    private bool CanConnect() => ShowConnect;

    /// <summary>
    /// Connects to the open profile's server if it runs on its Linux machine: its log from the start of the run, its
    /// console and its players. Also done when the app opens on such a profile or switches to one.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task Connect()
    {
        // A profile with no Linux machine too: a look for the profile that was open before no longer matters.
        var look = ++_look;
        _lookingAt = _waitingFor = null;
        _linkProblem = "";
        while (_leaving && look == _look) await Task.Delay(50);
        if (look != _look) return;
        RemoteHost? host = null;
        try { host = RemoteHostOf(Profile); }
        catch (InvalidOperationException) { }   // RemoteNote says so
        if (host is null || _engine is not null || _launching || IsRunning) { RefreshLink(); return; }

        _lookingAt = host.Name;
        RefreshLink();
        var name = Profile.Name;
        var running = false;
        var problem = "";
        try
        {
            var servers = await Task.Run(() => ReadServers(host));
            running = RemoteServerList.Mine(servers, name, ProfileStore.Exists) is { Running: true };
            if (!running) problem = Loc.F("{0} is not running on {1}.", name, host.Name);
        }
        catch (Exception ex)
        {
            problem = Loc.F("Could not reach {0}: {1}", host.Name, ex.Message);
            if (look == _look) AddLine(LogCategory.Warning, $"[ModderLords] could not reach {host.Name} to see whether this profile's server is running there: {ex.Message}");
        }
        if (look != _look) return;
        _lookingAt = null;
        _linkProblem = problem;
        if (running && _engine is null && !_launching && !IsRunning) await LaunchFlow(newWorld: false, attach: true);
        else RefreshLink();
    }

    /// <summary>
    /// Whether another profile can be opened now. A server on a Linux machine is left running (<see cref="Leave"/>); one
    /// on this PC is not something to walk away from, and nor is a launch, stop or restart that is half done.
    /// </summary>
    internal bool MayLeave(out string? why)
    {
        why = null;
        if (Smoke.RunCommand.IsRunning) why = Loc.T("Wait until the smoke test has finished before switching profiles.");
        else if (IsRunning && _engine is not LinuxServerHost) why = Loc.T("Stop the server before switching profiles: it is running this profile's mods.");
        else if (IsUpdating || _restarting || (IsRunning && _stopRequested) || (_launching && !_leaving && !IsRunning && !_attaching))
            why = Loc.T("Wait until the server has finished starting, stopping or restarting before switching profiles.");
        return why is null;
    }

    private bool CanDisconnect() => ShowDisconnect && MayLeave(out _);

    /// <summary>Disconnect: this profile stays open, and the server goes on without this PC.</summary>
    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect()
    {
        if (!MayLeave(out _)) return;
        var (name, machine) = ((_runningProfile ?? Profile).Name, (_runningProfile ?? Profile).Server.RemoteHost);
        var was = Link;
        Leave();
        Status = was is ServerLink.Connected or ServerLink.Lost ? Loc.F("Disconnected from {0}. It keeps running on {1}.", name, machine) : Loc.T("Not connected to a server.");
        AddLine(LogCategory.Tool, "[ModderLords] " + Status);
    }

    /// <summary>
    /// Stops watching a Linux server, or gives up a connection being made. Nothing is sent to the machine, so its server
    /// runs on, and the run is not recorded as ended. Does nothing for a server on this PC.
    /// </summary>
    internal void Leave()
    {
        _look++;
        _lookingAt = _waitingFor = null;
        _linkProblem = "";
        var linux = _engine as LinuxServerHost;
        if (linux is not null || (_launching && _attaching))
        {
            _session++;
            _leaving = _launching;
            _server.Detach();
            _launchLog?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {LogCategory.Tool,-10} [ModderLords] disconnected; the server keeps running on the Linux machine");
            _launchLog?.Dispose(); _launchLog = null;
            _pending.Clear();
            _pendingPerf.Clear();
            var sync = _liveSync;
            (_engine, _liveSync, _reportWatch, _machineReports) = (null, null, null, false);
            lock (_historyGate) _history = null;
            linux?.Leave();
            // Closing a connection can wait for one that is still being made.
            _leftCleanup = Task.Run(() => { sync?.Dispose(); linux?.Dispose(); });
            IsRunning = false;
            IsServing = false;
            _playersOnline = null;
            _lost = false;
            Characters.OnDisconnected();
        }
        RefreshLink();
    }

    /// <summary>What the machine has in the way of this launch, in words, or null. See <see cref="RemoteServerList.Conflict"/>.</summary>
    private static string? ConflictText(ServerConflict? conflict, Profile profile, RemoteHost host) => conflict switch
    {
        null => null,
        { SameFolder: true } => Loc.F("Not launched: {0} keeps the server of the profile \"{1}\" in the folder this profile would use, because the two names shorten to the same one. Rename one of the profiles.", host.Name, conflict.Other.Name),
        _ => Loc.F("Not launched: {0} already runs \"{1}\" on join port {2}. Port {3} is free: change it on the Server tab, or stop the other server.", host.Name, conflict.Other.Name, profile.Server.JoinPort, conflict.FreeJoinPort),
    };
}
