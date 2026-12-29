using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModderLords.App.Localization;
using ModderLords.Core.Compat;
using ModderLords.Core.Launch;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;

namespace ModderLords.App.ViewModels;

/// <summary>A mod the player has to download by hand, for the card's link.</summary>
public sealed record LiveServerLink(string Text, string Url);

/// <summary>One card on the Live Servers tab. Made again at each look, so nothing on it changes.</summary>
public sealed class LiveServerRow
{
    /// <param name="check">Null while the mods are being looked at.</param>
    public LiveServerRow(LiveServer server, LiveServerCheck? check, bool isOpen)
    {
        (Server, Check, IsOpen) = (server, check, isOpen);
        ModLines = server.Mods.Select(m => ModLine(m, check?.Mods.FirstOrDefault(c => c.Mod == m))).ToList();
        ByHand = check?.ToGet.Where(c => c.Fetch == VerifiedFetch.Page).Select(c => new LiveServerLink(Loc.F("Download {0} {1} from Nexus", c.Mod.Id, c.Mod.Version), c.Mod.Page!)).ToList() ?? [];
    }

    public LiveServer Server { get; }
    public LiveServerCheck? Check { get; }
    /// <summary>Its profile is the one that is open.</summary>
    public bool IsOpen { get; }
    public string Name => Server.Name;
    public string Description => Server.Description;
    public string Address => Server.Address;
    public IReadOnlyList<string> Changes => Server.Changes;
    public IReadOnlyList<string> TryThis => Server.TryThis;
    public bool HasChanges => Changes.Count > 0;
    public bool HasTryThis => TryThis.Count > 0;
    public IReadOnlyList<string> ModLines { get; }
    public IReadOnlyList<LiveServerLink> ByHand { get; }

    public string ChangesHeader => Server.RevisionDate is { } date ? Loc.F("What changed ({0})", date) : Loc.T("What changed");
    public string ModsHeader => Loc.F("{0} mods", Server.Mods.Count);

    public string Facts => string.Join("  ·  ", new[]
    {
        Server.Game.Length > 0 ? Loc.F("game {0}", Server.Game) : null,
        Server.WorldStarted is { } date ? Loc.F("world started {0}", date) : null,
        Server.WarSails ? Loc.T("needs the War Sails DLC") : null,
        Server.Password ? Loc.T("asks for a password") : null,
    }.Where(f => f is not null));

    public LiveServerState? State => Check?.State;
    public bool IsReady => State == LiveServerState.Ready;
    public bool NeedsAttention => State is LiveServerState.UpdateNeeded or LiveServerState.NeedsNewerModderLords or LiveServerState.Ahead;

    public string StateText => State switch
    {
        null => Loc.T("Checking…"),
        LiveServerState.NotSetUp => Loc.T("Not set up"),
        LiveServerState.UpdateNeeded => Loc.T("Update needed"),
        LiveServerState.Ahead => Loc.T("You are ahead"),
        LiveServerState.NeedsNewerModderLords => Loc.T("Needs a newer ModderLords"),
        _ => Loc.T("Ready"),
    };

    public string StateDetail => State switch
    {
        null => "",
        LiveServerState.NeedsNewerModderLords => Loc.F("This ModderLords can't get {0}. Press Updates at the top, then come back.", Join(Check!.CannotGet)),
        _ when Check!.NoWarSails => Loc.T("This server's world has War Sails. You need the DLC to join it."),
        LiveServerState.NotSetUp when Check.ToGet.Count == 0 && Check.Ahead.Count > 0 => AheadText(Check),
        LiveServerState.NotSetUp when Check.ToGet.Count == 0 => Loc.T("You have every mod it needs."),
        LiveServerState.NotSetUp => Loc.F("To get: {0}.", Join(Check.ToGet)),
        LiveServerState.UpdateNeeded => UpdateText(Check),
        LiveServerState.Ahead => AheadText(Check),
        _ => "",
    };

    internal static string AheadText(LiveServerCheck check) =>
        Loc.F("The server has not updated yet: {0}. Steam gives out only the newest version, so there is nothing for you to do but wait.",
            string.Join(", ", check.Ahead.Select(c => Loc.F("{0} {1}, you have {2}", c.Mod.Id, c.Mod.Version, c.Installed ?? ""))));

    internal static string UpdateText(LiveServerCheck check)
    {
        var parts = LiveServers.Differences(check.Server, check.Profile!).Select(d => d switch
        {
            { From: null } => Loc.F("{0} {1} is new", d.Mod, d.To!),
            { To: null } => Loc.F("{0} is gone", d.Mod),
            _ => Loc.F("{0} is now {1}", d.Mod, d.To),
        }).ToList();
        // Same list as before, but a copy on this PC went away or moved on.
        if (parts.Count == 0) parts.AddRange(check.ToGet.Select(c => c.Installed is null ? Loc.F("{0} {1} is not installed any more", c.Mod.Id, c.Mod.Label)
            : Loc.F("{0} has to be {1}, you have {2}", c.Mod.Id, c.Mod.Label, Have(c))));
        return parts.Count == 0 ? Loc.T("Its profile has to be brought up to date.") : string.Join(", ", parts) + ".";
    }

    private static string Join(IEnumerable<VerifiedModCheck> mods) => string.Join(", ", mods.Select(c => $"{c.Mod.Id} {c.Mod.Label}"));

    private static string Have(VerifiedModCheck c) => c.Mod.NamesABuild && c.Installed is { } have && have.Split(", ").Any(v => Core.Saves.SaveHeaderReader.VersionsEqual(v, c.Mod.Version))
        ? Loc.T("another build") : c.Installed ?? "";

    public bool CanGetReady => State is LiveServerState.NotSetUp or LiveServerState.UpdateNeeded && !Check!.NoWarSails;
    public string GetReadyText => State == LiveServerState.UpdateNeeded ? Loc.T("Update") : Loc.T("Get ready to join");
    public bool CanStart => State is LiveServerState.Ready;
    /// <summary>Starting the game also joins the server.</summary>
    public bool JoinsByItself => JoinOnLaunch.Works(Server);
    public string StartText => JoinsByItself ? Loc.T("Join") : Loc.T("Start the game");
    public string StartToolTip => JoinsByItself ? Loc.T("Opens this server's profile, starts Bannerlord with it and joins the server.") : Loc.T("Opens this server's profile and starts Bannerlord with it.");
    /// <summary>Only where the player has to type it: Join takes the game there by itself.</summary>
    public bool ShowAddress => !JoinsByItself;
    public bool ShowHowToJoin => CanStart && !JoinsByItself;

    private static string ModLine(VerifiedMod m, VerifiedModCheck? check)
    {
        var line = $"{m.Id} {m.Label}";
        if (check is null || check.State == VerifiedModState.Match) return line;
        line += " · " + (check.State == VerifiedModState.Missing ? Loc.T("not installed") : Loc.F("you have {0}", Have(check)));
        return line + check.Fetch switch
        {
            VerifiedFetch.GitHub or VerifiedFetch.Compat => " · " + Loc.T("from GitHub"),
            VerifiedFetch.Workshop => " · " + Loc.T("from the Workshop"),
            VerifiedFetch.Page => " · " + Loc.T("from Nexus, by hand"),
            _ => "",
        };
    }
}

/// <summary>
/// The Live Servers tab (docs/LIVE-SERVERS.md): ModderLords' own test servers, what each needs on this PC, and a profile
/// per server that is made and kept up to date from the list.
/// </summary>
public sealed partial class LiveServersViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private Task? _looking;

    public LiveServersViewModel(MainViewModel main)
    {
        _main = main;
        SubscribeFromWorkshop = main.SubscribeToWorkshop;
    }

    public ObservableCollection<LiveServerRow> Rows { get; } = new();

    /// <summary>
    /// The tab is there while a server is listed, while the open profile belongs to one that no longer is, and with
    /// downloads turned off, where it says that the list cannot be read.
    /// </summary>
    [ObservableProperty] private bool _showTab;
    [ObservableProperty] private bool _isEmpty;
    /// <summary>Why the list may be old, or is not shown.</summary>
    [ObservableProperty] private string _listNote = "";
    /// <summary>What the last action did, or why it could not.</summary>
    [ObservableProperty] private string _message = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;
    public bool IsIdle => !IsBusy;

    // ---- replaceable for tests -----------------------------------------------------------------------------------

    internal Func<IReadOnlyList<VerifiedMod>, bool> DownloadFromGitHub { get; set; } = mods =>
    {
        var window = new ModDownloadWindow(mods) { Owner = Application.Current?.MainWindow };
        window.ShowDialog();
        return window.AnyInstalled;
    };

    internal Func<IReadOnlyList<(ulong WorkshopId, string ModId)>, bool> SubscribeFromWorkshop { get; set; }

    /// <summary>Asks before the game starts for a server that moved on. Yes updates first, No starts as it is.</summary>
    internal Func<string, MessageBoxButton, MessageBoxResult> Ask { get; set; } = (text, buttons) =>
        MessageBox.Show(text, Loc.T("Live Servers"), buttons, MessageBoxImage.Question, buttons == MessageBoxButton.OKCancel ? MessageBoxResult.Cancel : MessageBoxResult.Yes);

    /// <summary>Reads the list again. Replaceable for tests.</summary>
    internal Func<Task<CompatDbRemoteOutcome>> FetchList { get; set; } = async () =>
    {
        if (LiveServers.IsLocal) return CompatDbRemoteOutcome.Updated;
        var remote = LiveServersRemote.Default;
        return (await Task.Run(() => remote.RefreshAsync(HostViewModel.CompatHttp, LiveServers.ReadFile(LiveServers.BundledPath)))).Outcome;
    };

    // ---- looking -------------------------------------------------------------------------------------------------

    /// <summary>At startup: whether there is a server to show the tab for. The mods are looked at when the tab opens.</summary>
    internal async Task StartAsync()
    {
        UpdateTab();
        await FetchList();
        UpdateTab();
    }

    internal void UpdateTab() => ShowTab = LiveServers.Current.Count > 0 || LiveServers.IsLive(_main.Profile) || (!LiveServers.IsLocal && !LiveServersRemote.Default.Enabled);

    /// <summary>The tab was opened, or Refresh pressed: the newest list, and each server against this PC.</summary>
    [RelayCommand]
    internal Task Refresh() => _looking is { IsCompleted: false } running ? running : _looking = LookAsync();

    private async Task LookAsync()
    {
        try
        {
            if (Rows.Count == 0) Show(null);
            var outcome = await FetchList();
            // An old list would send people to a server that has moved on, so with downloads off nothing is shown.
            ListNote = outcome switch
            {
                CompatDbRemoteOutcome.Disabled => Loc.T("ModderLords' data downloads are turned off on this PC, so the list of servers can't be read."),
                CompatDbRemoteOutcome.Unreachable => Loc.T("The newest list couldn't be read. This is the last one ModderLords has, and it may be out of date."),
                CompatDbRemoteOutcome.Rejected => Loc.T("This ModderLords can't read the newest list. Press Updates at the top. This is the last one it could read."),
                _ => "",
            };
            if (outcome == CompatDbRemoteOutcome.Disabled) { Rows.Clear(); IsEmpty = false; return; }
            Show(await ScanAsync());
        }
        catch (Exception ex) { Message = ex.Message; }
        finally { UpdateTab(); }
    }

    private void Show(ModuleCatalog? catalog)
    {
        Rows.Clear();
        foreach (var s in LiveServers.Current)
            Rows.Add(new LiveServerRow(s, catalog is null ? null : LiveServers.Check(s, catalog, LiveServers.ProfileFor(s)), _main.Profile.VerifiedId == s.Id));
        IsEmpty = Rows.Count == 0;
    }

    /// <summary>What the player's game could load now: Steam may have updated a mod since the app's own scan.</summary>
    private Task<ModuleCatalog> ScanAsync()
    {
        var profile = ProfileStore.Snapshot(_main.Profile);
        return Task.Run(() => ClientLaunchSession.Scan(profile, out _));
    }

    // ---- getting ready -------------------------------------------------------------------------------------------

    [RelayCommand]
    private Task GetReady(LiveServerRow? row) => row is null ? Task.CompletedTask : RunAsync(async () =>
    {
        // The card may be hours old.
        await FetchList();
        if (LiveServers.Current.FirstOrDefault(s => s.Id == row.Server.Id) is not { } server)
        {
            Message = Loc.F("{0} is no longer on the list.", row.Name);
            return;
        }
        if (await PrepareAsync(server)) Message = Loc.F("Ready. {0}", HowToJoin(server));
    });

    internal static string HowToJoin(LiveServer server) => JoinOnLaunch.Works(server) ? Loc.T("Press Join to start the game and join.") :
        Loc.F("Start the game, choose Join Co-op Sandbox, then Direct IP, and enter {0}.", server.Address);

    /// <summary>
    /// Gets what is missing and writes and opens the server's profile. False, with the reason in <see cref="Message"/>,
    /// while something still has to be got: a profile that cannot join yet is not made.
    /// </summary>
    private async Task<bool> PrepareAsync(LiveServer server)
    {
        if (_main.Host is { } host && !host.MayLeave(out var stay)) { Message = stay!; return false; }
        var check = LiveServers.Check(server, await ScanAsync(), LiveServers.ProfileFor(server));
        if (check.State == LiveServerState.NeedsNewerModderLords || check.NoWarSails) { Message = new LiveServerRow(server, check, false).StateDetail; return false; }

        var problems = new List<string>();
        foreach (var c in check.ToGet.Where(c => c.Fetch == VerifiedFetch.Compat))
        {
            Message = Loc.F("Getting {0} {1}…", c.Mod.Id, c.Mod.Version);
            try { await CompatReleaseStore.InstallAsync(CompatReleases.Current.Find(c.Mod.Id, c.Mod.Version)!, HostViewModel.CompatHttp); }
            catch (Exception ex) { problems.Add(Loc.F("{0} could not be downloaded: {1}", c.Mod.Id, ex.Message)); }
        }
        Message = "";
        var fromGitHub = check.ToGet.Where(c => c.Fetch == VerifiedFetch.GitHub).Select(c => c.Mod).ToList();
        if (fromGitHub.Count > 0) DownloadFromGitHub(fromGitHub);
        var fromWorkshop = check.ToGet.Where(c => c.Fetch == VerifiedFetch.Workshop).Select(c => (c.Mod.WorkshopId!.Value, c.Mod.Id)).ToList();
        if (fromWorkshop.Count > 0) SubscribeFromWorkshop(fromWorkshop);

        if (check.ToGet.Count > 0) check = LiveServers.Check(server, await ScanAsync(), check.Profile);
        if (check.ToGet.Count > 0)
        {
            var byHand = check.ToGet.Where(c => c.Fetch == VerifiedFetch.Page).Select(c => c.Mod.Id).ToList();
            var others = check.ToGet.Where(c => c.Fetch != VerifiedFetch.Page).Select(c => $"{c.Mod.Id} {c.Mod.Label}").ToList();
            if (others.Count > 0) problems.Add(Loc.F("Still missing: {0}. Steam may need a moment to download or update it; then press the button again.", string.Join(", ", others)));
            if (byHand.Count > 0) problems.Add(Loc.F("Download {0} with the links on the card, drop each file on this window, then press the button again.", string.Join(", ", byHand)));
            Message = string.Join("\n", problems);
            return false;
        }
        if (!_main.OpenVerified(server, check.Mods, out var why)) { Message = why ?? ""; return false; }
        if (check.Ahead.Count > 0) { Message = LiveServerRow.AheadText(check); return false; }
        return true;
    }

    /// <summary>Opens the server's profile when another one is open, and starts the game.</summary>
    [RelayCommand]
    private Task Start(LiveServerRow? row) => row is null ? Task.CompletedTask : RunAsync(async () =>
    {
        if (_main.Profile.VerifiedId != row.Server.Id && !await PrepareAsync(row.Server)) return;
        await _main.LaunchClientCommand.ExecuteAsync(null);
        Message = _main.Status;
    });

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        Message = "";
        try { await action(); }
        catch (Exception ex) { Message = ex.Message; }
        finally { IsBusy = false; }
        await Refresh();
    }

    // ---- before the game starts ----------------------------------------------------------------------------------

    /// <summary>
    /// The open profile belongs to a Live Server and the game is about to start: checks that the server has not moved on,
    /// and offers to update first. False when the game should not start. Without a list to go by it starts.
    /// </summary>
    internal async Task<bool> BeforePlayAsync()
    {
        if (!LiveServers.IsLive(_main.Profile)) return true;
        _main.Status = Loc.T("Checking the Live Server…");
        if (await FetchInTimeAsync() is CompatDbRemoteOutcome.Disabled or CompatDbRemoteOutcome.Unreachable or CompatDbRemoteOutcome.Rejected)
        {
            _main.Log(Core.Logs.LogCategory.Tool, "[ModderLords] The list of Live Servers could not be read; starting the game with the mods this profile has.");
            return true;
        }
        if (LiveServers.For(_main.Profile) is not { } server)
        {
            _main.Log(Core.Logs.LogCategory.Warning, $"[ModderLords] '{_main.Profile.Name}' is no longer on the list of Live Servers.");
            return true;
        }
        var check = LiveServers.Check(server, await ScanAsync(), _main.Profile);
        switch (check.State)
        {
            case LiveServerState.Ready:
                return true;
            case LiveServerState.UpdateNeeded when !check.NoWarSails:
                switch (Ask(Loc.F("{0} has moved on: {1}\n\nUpdate and play?\n\nYes: update first.\nNo: start the game as it is. The server will probably refuse you.", server.Name, LiveServerRow.UpdateText(check)), MessageBoxButton.YesNoCancel))
                {
                    case MessageBoxResult.Yes:
                        if (await PrepareAsync(server)) return true;
                        _main.Status = Message;
                        return false;
                    case MessageBoxResult.No:
                        return true;
                    default:
                        _main.Status = Loc.T("Not launched.");
                        return false;
                }
            default:
                if (Ask(new LiveServerRow(server, check, true).StateDetail + "\n\n" + Loc.T("Start the game anyway? The server will probably refuse you."), MessageBoxButton.OKCancel) == MessageBoxResult.OK) return true;
                _main.Status = Loc.T("Not launched.");
                return false;
        }
    }

    /// <summary>A network that hangs must not hold up the game.</summary>
    private async Task<CompatDbRemoteOutcome> FetchInTimeAsync()
    {
        try { return await FetchList().WaitAsync(PlayWait); }
        catch (TimeoutException) { return CompatDbRemoteOutcome.Unreachable; }
    }

    internal TimeSpan PlayWait { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Coop refused the join and the open profile belongs to a Live Server that has a new revision since: what to update
    /// it to. Null when the list does not explain the refusal.
    /// </summary>
    internal async Task<LiveServer?> MovedOnAsync()
    {
        if (!LiveServers.IsLive(_main.Profile)) return null;
        await FetchList();
        return LiveServers.For(_main.Profile) is { } server && server.Revision != _main.Profile.LiveRevision ? server : null;
    }

    internal Task<bool> UpdateAsync(LiveServer server) => PrepareAsync(server);

    // ---- small things --------------------------------------------------------------------------------------------

    [RelayCommand]
    private void CopyAddress(LiveServerRow? row)
    {
        if (row is null) return;
        try { Clipboard.SetText(row.Address); Message = Loc.F("Copied {0}.", row.Address); }
        catch (System.Runtime.InteropServices.ExternalException) { /* busy clipboard: the address is selectable too */ }
    }

    [RelayCommand]
    private static void OpenLink(string? url)
    {
        if (url is null) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { /* no browser: nothing useful to do */ }
    }
}
