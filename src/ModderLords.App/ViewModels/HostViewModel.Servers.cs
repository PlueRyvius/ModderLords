using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using ModderLords.App.Localization;
using ModderLords.Core.Logs;
using ModderLords.Core.Profiles;
using ModderLords.Remote;

namespace ModderLords.App.ViewModels;

/// <summary>A line of Your servers on the Host tab.</summary>
/// <param name="ProfileName">The profile on this PC it is managed with, or null: then it is only shown.</param>
/// <param name="Machine">The Linux machine's name, or null for this PC.</param>
public sealed record ServerRow(string Name, string? ProfileName, string? Machine, string Where, string Status)
{
    public bool IsLive { get; init; }
    public bool IsRunning { get; init; }
    /// <summary>A machine that did not answer, instead of a server.</summary>
    public bool IsProblem { get; init; }
    public bool IsConnected { get; init; }
    public bool CanDisconnect { get; init; }
    /// <summary>It runs, and Manage opens its profile and connects.</summary>
    public bool CanManage { get; init; }
    /// <summary>It is stopped, and Open opens its profile.</summary>
    public bool CanOpen { get; init; }
    /// <summary>What to say where the button would be.</summary>
    public string Note { get; init; } = "";
    public string? Tip { get; init; }

    // For a screen reader, which reads the buttons without the line they are on.
    public string ManageLabel => Loc.F("Manage {0}", Name);
    public string OpenLabel => Loc.F("Open {0}", Name);
    public string DisconnectLabel => Loc.F("Disconnect from {0}", Name);
}

/// <summary>What the host chose when the machine they picked already runs another profile's server.</summary>
/// <param name="Manage">The profile to manage, or null.</param>
/// <param name="Keep">Run this profile's server there too. With neither, the choice is put back.</param>
public sealed record MachineChoice(string? Manage, bool Keep);

/// <summary>Your servers on the Host tab: every server on the Linux machines added here, and one running on this PC (docs/YOUR-SERVERS.md).</summary>
public partial class HostViewModel
{
    /// <summary>What a machine last answered: its servers, or why it could not be read.</summary>
    private sealed record MachineAnswer(IReadOnlyList<RemoteServer> Servers, string? Problem);

    private readonly Dictionary<string, MachineAnswer> _machines = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Profiles of this PC set to run on a Linux machine: name and machine, as saved.</summary>
    private IReadOnlyList<(string Name, string Machine)> _remoteProfiles = [];
    /// <summary>Machines being read now, and those to read once more after that, because something changed meanwhile.</summary>
    private readonly Dictionary<string, Task> _readingMachines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RemoteHost> _readAgain = new(StringComparer.OrdinalIgnoreCase);
    private ServerLink _listedLink;

    /// <summary>Asks what to do when the machine picked already runs other servers. Replaced in tests.</summary>
    internal Func<string, string, IReadOnlyList<string>, MachineChoice> AskAboutMachine { get; set; } = (machine, profile, others) =>
    {
        var window = new MachineInUseWindow(machine, profile, others) { Owner = System.Windows.Application.Current.MainWindow };
        window.ShowDialog();
        return window.Choice;
    };

    public ObservableCollection<ServerRow> YourServers { get; } = new();

    /// <summary>Linux hosting stays out of sight (<see cref="ShowServerLocation"/>) until a machine was added.</summary>
    public bool ShowYourServers => Main.AreYouCool || IsRemote || RemoteHosts.All().Count > 0;
    public bool IsReadingServers => _readingMachines.Count > 0;
    public string YourServersNote => RemoteHosts.All().Count == 0
        ? Loc.T("No Linux machine added yet. A server that runs on this PC shows here too.")
        : YourServers.Count == 0 ? IsReadingServers ? Loc.T("Looking for servers…") : Loc.T("No servers yet. Launch a profile's server and it shows here.") : "";

    /// <summary>
    /// Reads every machine again. Only reads. Each is read on its own in the background, so one that is off, which takes
    /// 20 seconds to find out, holds up neither the others nor the next look at them.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    internal async Task RefreshServers()
    {
        try
        {
            var hosts = RemoteHosts.All();
            foreach (var gone in _machines.Keys.Where(k => !hosts.Any(h => h.Name.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList()) _machines.Remove(gone);
            if (hosts.Count > 0) _remoteProfiles = ReadRemoteProfiles();
            var reads = hosts.Select(ReadMachine).ToList();
            ShowServers();
            await Task.WhenAll(reads);
        }
        catch (Exception ex) { AddLine(LogCategory.Warning, "[ModderLords] could not list the servers: " + ex.Message); }
    }

    /// <summary>Ends once the machine was read after this call. One already being read is read once more afterwards.</summary>
    private Task ReadMachine(RemoteHost host)
    {
        if (_readingMachines.TryGetValue(host.Name, out var reading)) { _readAgain[host.Name] = host; return reading; }
        return _readingMachines[host.Name] = Read(host);

        async Task Read(RemoteHost? next)
        {
            await Task.Yield();   // so the entry above is made before this can remove it
            while (next is { } now)
            {
                MachineAnswer answer;
                try { answer = new MachineAnswer(await Task.Run(() => ReadServers(now)), null); }
                catch (Exception ex) { answer = new MachineAnswer([], ex.Message); }
                _machines[now.Name] = answer;
                if (!_readAgain.Remove(now.Name, out next)) _readingMachines.Remove(now.Name);
                ShowServers();
            }
        }
    }

    /// <summary>
    /// Read on the window's thread, which is also where profiles are saved: a file being read in the background makes a
    /// save or delete at that moment fail. Only files that changed since the last look are read again.
    /// </summary>
    private IReadOnlyList<(string, string)> ReadRemoteProfiles()
    {
        var list = new List<(string, string)>();
        foreach (var name in ProfileStore.List())
        {
            var saved = File.GetLastWriteTimeUtc(ProfileStore.PathFor(name));
            if (!_profileMachines.TryGetValue(name, out var known) || known.Saved != saved)
                _profileMachines[name] = known = (saved, ProfileStore.TryLoad(name, out _)?.Server.RemoteHost);
            if (known.Machine is { Length: > 0 } machine) list.Add((name, machine));
        }
        return list;
    }

    private readonly Dictionary<string, (DateTime Saved, string? Machine)> _profileMachines = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The profile on this PC whose server this is: one set to run on that machine, with this folder.</summary>
    private string? ProfileOf(RemoteServer server, string machine)
    {
        var names = _remoteProfiles.Where(p => p.Machine.Equals(machine, StringComparison.OrdinalIgnoreCase)).Select(p => p.Name);
        // The connected one needs no saved choice: it is open and answering.
        if (Link is ServerLink.Connected or ServerLink.Lost && (_runningProfile ?? Profile) is { } p && machine.Equals(p.Server.RemoteHost, StringComparison.OrdinalIgnoreCase)) names = names.Prepend(p.Name);
        return names.FirstOrDefault(n => RemoteServerList.Mine([server], n, ProfileStore.Exists) is not null);
    }

    /// <summary>Builds the list from what the machines last said and from the server that is connected now.</summary>
    private void ShowServers()
    {
        var rows = new List<ServerRow>();
        var link = Link;
        var running = _runningProfile ?? Profile;
        if (link == ServerLink.ThisPc)
            rows.Add(new ServerRow(running.Name, running.Name, null, Loc.T("This PC"), UpStatus(IsServing, _playersOnline)) { IsRunning = true, IsConnected = true, Note = Loc.T("Hosting") });
        foreach (var (machine, state) in _machines.OrderBy(m => m.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (state.Problem is { } problem)
                rows.Add(new ServerRow(machine, null, machine, "", Loc.T("Could not be reached")) { IsProblem = true, Tip = problem });
            foreach (var s in state.Servers)
            {
                var profile = ProfileOf(s, machine);
                if (profile is null && !s.Running) continue;   // left over from a profile this PC does not have
                var connected = link is ServerLink.Connected or ServerLink.Lost && profile is not null && profile.Equals(running.Name, StringComparison.OrdinalIgnoreCase)
                    && machine.Equals(running.Server.RemoteHost, StringComparison.OrdinalIgnoreCase);
                var open = profile is not null && profile.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase);
                rows.Add(new ServerRow(profile ?? s.Name, profile, machine, machine,
                    link == ServerLink.Lost && connected ? Loc.T("Connection lost")
                    : connected ? UpStatus(IsServing, _playersOnline)
                    : s.Running ? UpStatus(s.Serving, s.Players) : Loc.T("Stopped"))
                {
                    IsLive = s.Live,
                    IsRunning = s.Running || connected,
                    IsConnected = connected,
                    CanDisconnect = connected,
                    CanManage = profile is not null && s.Running && !connected,
                    CanOpen = profile is not null && !s.Running && !connected && !open,
                    Note = connected ? Loc.T("Connected") : open && !s.Running ? Loc.T("Open now") : "",
                    Tip = profile is null ? Loc.F("No profile on this PC is set to run this server on {0}, so it cannot be managed from here.", machine) : null,
                });
            }
        }
        // Replaced only when something changed: a rebuilt list loses the keyboard focus.
        if (!rows.SequenceEqual(YourServers))
        {
            YourServers.Clear();
            foreach (var row in rows) YourServers.Add(row);
        }
        OnPropertyChanged(nameof(ShowYourServers));
        OnPropertyChanged(nameof(IsReadingServers));
        OnPropertyChanged(nameof(YourServersNote));
        OnPropertyChanged(nameof(LinkText));
        OnPropertyChanged(nameof(LinkIsWarning));
        OnPropertyChanged(nameof(HintServer));
        OnPropertyChanged(nameof(ShowManageHint));
    }

    private static string UpStatus(bool serving, int? players) => !serving ? Loc.T("Starting")
        : players switch { null => Loc.T("Up"), 1 => Loc.T("Up · 1 player"), { } n => Loc.F("Up · {0} players", n) };

    /// <summary>The connection changed, so the list did too; the machine is asked again when a server came or went.</summary>
    private void OnLinkChanged()
    {
        ShowServers();
        if (Link == _listedLink) return;
        _listedLink = Link;
        if (Link is ServerLink.None or ServerLink.Connected && _machines.Count > 0) _ = RefreshServers();
    }

    /// <summary>The one server to point at in the line at the top while nothing is connected, or null.</summary>
    public ServerRow? HintServer => Link == ServerLink.None && YourServers.Where(r => r.CanManage).ToList() is [var one] && one.ProfileName != Profile.Name ? one : null;
    public bool ShowManageHint => HintServer is not null;

    /// <summary>What the line at the top adds while nothing is connected. Not when the line already names that server.</summary>
    private string HintText(string line) => HintServer is { } s && !line.Contains(s.Name, StringComparison.Ordinal) ? " " + Loc.F("{0} is running on {1}.", s.Name, s.Machine!) : "";

    /// <summary>Opens a server's profile, which connects to it when it runs. Asks about unsaved changes first, like switching profiles.</summary>
    [RelayCommand]
    private async Task ManageServer(ServerRow? row)
    {
        if (row?.ProfileName is not { } name) return;
        if (!name.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase))
        {
            if (!Main.SwitchTo(name, out var why) && why is not null) Status = why;
            return;
        }
        if (!MayLeave(out var blocked)) { Status = blocked!; return; }
        // The open profile may have been pointed somewhere else since, and not saved.
        if (row.Machine is not null) SetServerLocation(row.Machine);
        await Connect();
    }

    // ---- picking a machine that is in use ---------------------------------------------------------------

    /// <summary>
    /// The host picked a machine for this profile's server. If it already runs a server of another profile here, that may be
    /// what they were after: picking a machine does not connect to anything (docs/YOUR-SERVERS.md, the problem).
    /// </summary>
    internal async Task CheckPickedMachine(string? before, bool wasDirty)
    {
        var (profile, picked) = (Profile, Profile.Server.RemoteHost);
        if (picked is null || IsRunning || RemoteHosts.Find(picked) is not { } host) return;
        var known = _machines.TryGetValue(host.Name, out var state) && state.Problem is null;
        if (!known)
        {
            _remoteProfiles = ReadRemoteProfiles();
            await ReadMachine(host);
            if (!_machines.TryGetValue(host.Name, out state)) return;
        }
        else await Task.Yield();   // the box is still busy with the choice, and ignores one made now
        bool Moved() => !ReferenceEquals(Profile, profile) || Profile.Server.RemoteHost != picked || IsRunning || _launching;
        if (Moved()) return;
        // Its own server there: the Connect button is for that.
        if (RemoteServerList.Mine(state!.Servers, profile.Name, ProfileStore.Exists) is { Running: true }) return;
        var others = state.Servers.Where(s => s.Running).Select(s => ProfileOf(s, host.Name)).OfType<string>().ToList();
        if (others.Count == 0) return;
        var choice = AskAboutMachine(host.Name, profile.Name, others);
        if (choice.Keep || Moved()) return;
        SetServerLocation(before);
        // Put back at once, so nothing else can have been edited since; after a wait it might have.
        if (known && !wasDirty) Main.IsDirty = false;
        if (choice.Manage is { } name && YourServers.FirstOrDefault(r => r.CanManage && r.ProfileName == name && r.Machine == host.Name) is { } row) await ManageServer(row);
    }
}
