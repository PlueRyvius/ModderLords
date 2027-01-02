using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModderLords.Core.Compat;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Live;
using ModderLords.Core.Logs;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Perf;
using ModderLords.Core.Profiles;
using ModderLords.Core.Support;
using ModderLords.Core.Reports;
using ModderLords.Core.Saves;
using ModderLords.Core.Smoke;
using ModderLords.Coop.Saves;
using ModderLords.Coop.Config;
using ModderLords.App.Localization;
using ModderLords.Remote;

namespace ModderLords.App.ViewModels;

/// <summary>
/// The hosting half of the app: the dedicated server, its console, its saves and its gameplay settings, plus the
/// mod-list sync that makes this PC's own game join the server it is running.
///
/// It exists so none of that is constructed in Player mode. <c>ModderLords.Core</c> already cannot reach the coop
/// assemblies at all (the compiler enforces the Phase 2 split), so this is about not paying for the server: no
/// flush timer, no bounded queues, no resource sampler and no live-settings channel for someone who only wants to
/// launch their mods. Built on the first switch to Host mode and then kept, because throwing it away while a
/// server was running would orphan the engine process.
///
/// Everything shared with the mod list - the profile, the mod rows, Status, Messages - stays on
/// <see cref="MainViewModel"/> and is reached through <see cref="Main"/>.
/// </summary>
public partial class HostViewModel : ObservableObject
{
    /// <summary>The mod-list half of the app. Host mode is an addition to it, never a replacement.</summary>
    public MainViewModel Main { get; }

    public HostViewModel(MainViewModel main)
    {
        Main = main;
        ConsoleView = CollectionViewSource.GetDefaultView(Console);
        ConsoleView.Filter = FilterLine;
        _flushTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _flushTimer.Tick += (_, _) => FlushConsole();
        _flushTimer.Start();
        _creationTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _creationTimer.Tick += (_, _) => RefreshCreationProgress();
        _restartTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _restartTimer.Tick += async (_, _) => await CheckScheduledRestart();
        _restartTimer.Start();
        Smoke = new SmokeTestViewModel(this);
        Characters = new CharactersViewModel(this);
    }

    // Passed through so the coop tabs, whose DataContext is this object, can still bind the profile and the
    // one-line status the whole window shares.
    public Profile Profile => Main.Profile;
    public string Status { get => Main.Status; set => Main.Status = value; }
    public ObservableCollection<string> Messages => Main.Messages;
    public string ClientManifestText => Main.ClientManifestText;

    public string[] Regions { get; } = ["EU", "NA", "SA", "AS", "OC", "AF"];
    public ServerVisibility[] Visibilities { get; } = [ServerVisibility.Public, ServerVisibility.FriendsOnly, ServerVisibility.None];

    private IServerHost? _engine;
    /// <summary>Makes the server this tab runs. Replaceable so a later host can run it somewhere else.</summary>
    internal Func<IServerHost> CreateServerHost { get; set; } = () => new LocalServerHost();
    /// <summary>The running server's lines, commands and exit, for the other tabs.</summary>
    private readonly ServerHostRelay _server = new();
    /// <summary>
    /// Lines waiting to reach the console, capped. It used to be an unbounded queue draining at only
    /// 1500 lines per 250 ms tick, so any engine talking faster than 6000 lines/second grew it forever:
    /// one session with a Trace switch on reached 19.8 GB of working set and drove the machine into
    /// paging. The console only ever shows the newest lines, so discarding the oldest waiting ones is
    /// right - but never silently, hence the drop count reported in FlushConsole.
    /// </summary>
    private readonly BoundedQueue<ConsoleLine> _pending = new(100_000);
    /// <summary>The Performance tab's state. Fed on the console flush tick; see DrainPerf.</summary>
    public PerformanceViewModel Performance { get; } = new();
    private readonly System.Windows.Threading.DispatcherTimer _flushTimer;
    /// <summary>
    /// Perf samples waiting to be applied. Bounded like the console queue, though at one line per ten seconds this
    /// is a formality: it exists so a duplicated or runaway sampler can never grow memory the way v0.8.3 did.
    /// </summary>
    private readonly BoundedQueue<PerfSample> _pendingPerf = new(1000);
    /// <summary>Takes a running backup of the hosted save now and then while the server runs (see <see cref="SaveBackups"/>).</summary>
    private System.Threading.Timer? _backupTimer;
    private DateTime _lastPerfSave = DateTime.MinValue;
    /// <summary>Raised on the UI thread after a batch of console lines was added (the view scrolls once per batch).</summary>
    public event Action? ConsoleFlushed;
    private LaunchSession.Prepared? _prepared;
    private LaunchSession.Prepared? _runningPrepared;
    private Profile? _runningProfile;
    internal LaunchSession.Prepared? ClientTarget => _runningPrepared ?? _prepared;
    internal Profile ClientProfile => _runningProfile ?? ProfileStore.Snapshot(Profile);
    internal void InvalidatePreview() => _prepared = null;

    /// <param name="prepared">Null for a server on a Linux machine that this PC has no plan for (it only watches it).</param>
    internal void RecordRunningSession(LaunchSession.Prepared? prepared, Profile profile)
    {
        _runningPrepared = prepared;
        _runningInfo = prepared is null ? null : Task.Run(() => ServerUpdate.RunInfoFor(prepared));
        _runningProfile = ProfileStore.Snapshot(profile);
        IsRunning = true;
        Main.UpdateShareText();
    }
    /// <summary>
    /// Until when engine output is attributed to the last command the host sent. The engine offers no request/reply
    /// protocol on stdin, so this is a time window and nothing more: lines that arrive inside it and are not already
    /// errors, warnings or milestones get tagged CommandReply. Lines the server would have printed anyway can land
    /// in the window; the tagging is a reading aid, not a guarantee.
    /// </summary>
    private DateTime _replyWindowEnds = DateTime.MinValue;
    private string _lastCommand = "";
    private int _repliesSeen;
    private static readonly TimeSpan ReplyWindow = TimeSpan.FromSeconds(3);
    private CappedLogWriter? _launchLog;
    /// <summary>Per launch: is the server about to host the world on the map it was built on? See MapIdentityCheck.</summary>
    private MapIdentityCheck _mapIdentity = new();
    /// <summary>Per launch: keeps an endlessly repeated engine line from burying the console. The log keeps them all.</summary>
    private RepeatCollapser _repeats = new();
    private StartupNoiseFolder _startupNoise = new();
    private long _totalDropped;
    private IServerHost? _creationEngine;
    private readonly System.Windows.Threading.DispatcherTimer _creationTimer;
    private DateTimeOffset? _creationStartedAt;
    private string _creationPhase = "starting";
    private CreationProgress? _creationProgress;
    private string? _creationProfile;

    public ObservableCollection<SaveRow> Saves { get; } = new();
    public BulkObservableCollection<ConsoleLine> Console { get; } = new();
    public ICollectionView ConsoleView { get; }
    /// <summary>Mod settings tab: the running server's MCM settings, edited live through the sync module.</summary>
    public LiveSettingsViewModel LiveSettings { get; } = new();

    [ObservableProperty] private bool _isRunning;
    /// <summary>The running server has printed SERVING (reset when it exits).</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SetTimeCommand)), NotifyCanExecuteChangedFor(nameof(UpdateServerCommand))] private bool _isServing;

    /// <summary>Any thread: every line the running server prints, for listeners such as the smoke test.</summary>
    internal event Action<string>? ServerLineObserved { add => _server.LineObserved += value; remove => _server.LineObserved -= value; }
    /// <summary>The server's engine exited, with its code.</summary>
    internal event Action<int>? ServerExited { add => _server.Exited += value; remove => _server.Exited -= value; }

    /// <summary>Smoke test tab: this PC's game joins the server by itself and both sides are checked.</summary>
    public SmokeTestViewModel Smoke { get; private set; } = null!;

    /// <summary>Characters tab: the server's players (list, kick) and its ban list.</summary>
    public CharactersViewModel Characters { get; private set; } = null!;
    [ObservableProperty] private string _commandText = "";
    [ObservableProperty] private string _consoleFilter = "";
    [ObservableProperty] private bool _showEngine;
    [ObservableProperty] private bool _showModuleLoad = true;
    [ObservableProperty] private bool _showServer = true;
    [ObservableProperty] private bool _showCoop = true;
    [ObservableProperty] private bool _showWarnings = true;
    [ObservableProperty] private bool _errorsOnly;
    /// <summary>
    /// Show only what the launcher itself said. A launch prints tens of thousands of engine lines - one measured
    /// today ran to 1,345 repeats of a single line in 21 seconds - and the handful of messages that actually tell
    /// you what to DO are ours. They were findable only by knowing to type "[ModderLords" into Find.
    /// </summary>
    [ObservableProperty] private bool _ourMessagesOnly;
    [ObservableProperty] private bool _autoScroll = true;
    [ObservableProperty] private bool _showProbes;
    /// <summary>Console tab: show the commands the host typed and whatever the server said back.</summary>
    [ObservableProperty] private bool _showConsoleIo = true;
    /// <summary>Perf lines are data for the Performance tab, not prose; showing them every 10 s forever just crowds the console.</summary>
    [ObservableProperty] private bool _showPerf;
    /// <summary>One-line feedback under the command box: what was sent, and whether anything came back.</summary>
    [ObservableProperty] private string _commandStatus = "";
    [ObservableProperty] private SaveRow? _selectedSave;
    [ObservableProperty] private string _saveDiff = "";
    [ObservableProperty] private string _clientCheckText = "";
    /// <summary>Visible creation phase and elapsed time. Unlike the normal launch log this starts before the engine.</summary>
    [ObservableProperty] private string _creationProgressText = "";
    /// <summary>
    /// The creation bar, 0..100: each reported phase is a mark, paced between marks by this profile's last creation
    /// (<see cref="CreationProgress"/>). Shown from the start of a creation pass until the next one.
    /// </summary>
    [ObservableProperty] private double _creationProgressValue;
    [ObservableProperty] private bool _showCreationProgress;

    /// <summary>Points the live-settings channel at the newly selected profile. Called by
    /// <see cref="MainViewModel.LoadProfile"/>, and only in Host mode: mod settings are a channel to a running
    /// dedicated server, so there is nothing for a player to be connected to.</summary>
    internal void OnProfileSelected()
    {
        OnPropertyChanged(nameof(Profile));
        RefreshServerLocations();
        RefreshCompatChoices();
        _ = Connect();
        _ = RefreshServers();
        LiveSettings.Log ??= s => Application.Current.Dispatcher.BeginInvoke(() => AddLine(LogCategory.Tool, "[ModderLords] " + s));
        try { LiveSettings.OnProfileSelected(Profile.Name); }
        catch (Exception ex) { Messages.Add("mod settings: " + ex.Message); }
    }

    /// <summary>
    /// Builds the server plan for the Mods tab's order preview, keeping the copy this view model needs for the save
    /// diff, the mod-list sync and the launch itself. Reuses the last Rescan's catalogue, so an edit to the list does
    /// not rescan the disk. The client-mode counterpart lives on <see cref="MainViewModel"/>.
    /// </summary>
    internal MainViewModel.PreviewResult PrepareServerPreview()
    {
        _prepared = null;
        var p = LaunchSession.Prepare(Profile, applySideEffects: false, scanned: Main.ScannedCatalog, experimentalCompat: Main.ExperimentalCompat);
        _prepared = p;
        return new MainViewModel.PreviewResult(p.Catalog, p.Order, p.Modules, p.Messages);
    }

    /// <summary>The plan the last Mods-tab preview built; null before one, or when it failed.</summary>
    internal LaunchSession.Prepared? PreviewPrepared => _prepared;

    private void BeginCreationProgress(DateTimeOffset startedAt)
    {
        _creationStartedAt = startedAt;
        _creationPhase = "starting";
        _creationProfile = Profile.Name;
        _creationProgress = new CreationProgress(CreationTimes.Load(_creationProfile));
        _creationProgress.Start(startedAt);
        ShowCreationProgress = true;
        RefreshCreationProgress();
        _creationTimer.Start();
    }

    private void RefreshCreationProgress()
    {
        if (_creationStartedAt is not { } started) return;
        var elapsed = DateTimeOffset.Now - started;
        CreationProgressText = Loc.F("World creation: {0} · elapsed {1:hh\\:mm\\:ss}", _creationPhase, elapsed);
        if (_creationProgress != null) CreationProgressValue = Math.Round(_creationProgress.Fraction(DateTimeOffset.Now) * 100, 1);
    }

    private void ObserveCreationLine(string text)
    {
        const string phase = "worldcreate: phase=";
        const string failure = "worldcreate: fail phase=";
        var index = text.IndexOf(phase, StringComparison.OrdinalIgnoreCase);
        var start = index >= 0 ? index + phase.Length : -1;
        if (start < 0)
        {
            index = text.IndexOf(failure, StringComparison.OrdinalIgnoreCase);
            start = index >= 0 ? index + failure.Length : -1;
        }
        if (start < 0) return;
        var value = text[start..].Trim();
        var end = value.IndexOfAny([' ', '\t', '\r', '\n', ';', ',']);
        if (end >= 0) value = value[..end];
        if (value.Length == 0) return;
        _creationPhase = value;
        // Only a phase reached moves the bar; a "fail phase=" line names the phase that failed.
        if (index >= 0 && text.IndexOf(failure, StringComparison.OrdinalIgnoreCase) < 0) _creationProgress?.Reached(value, DateTimeOffset.Now);
        RefreshCreationProgress();
    }

    private void FinishCreationProgress(int exitCode, bool timedOut, bool saveExists)
    {
        _creationTimer.Stop();
        if (timedOut) _creationPhase = "timed out";
        else if (exitCode == 11 && saveExists) _creationPhase = "saved";
        else _creationPhase = $"failed (exit {exitCode})";
        if (exitCode == 11 && saveExists && !timedOut && _creationProgress != null)
        {
            _creationProgress.Reached("saved", DateTimeOffset.Now);
            CreationProgressValue = 100;
            // The next creation for this profile is paced by this one.
            if (_creationProgress.Durations() is { } seconds && _creationProfile != null) CreationTimes.Save(_creationProfile, seconds);
        }
        if (_creationStartedAt is { } started)
        {
            var elapsed = DateTimeOffset.Now - started;
            CreationProgressText = Loc.F("World creation: {0} · elapsed {1:hh\\:mm\\:ss}", _creationPhase, elapsed);
        }
        _creationStartedAt = null;
    }

    // ---- saves ----------------------------------------------------------------------------------------

    internal void RefreshSaves(ServerPaths paths)
    {
        Saves.Clear();
        var headers = SaveHeaderReader.ReadAll(paths.SavesDir).ToList();
        var names = new HashSet<string>(headers.Select(h => h.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var h in headers)
        {
            // Coop's own previous copies (<save>.backup1, .backup2) are listed inside their save, not beside it.
            if (SaveBackups.IsCoopCopy(h.Name, out var owner) && names.Contains(owner)) continue;
            var row = new SaveRow { Header = h };
            LoadVersions(row, paths);
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SaveRow.ChosenVersion)) OnVersionChosen(row); };
            Saves.Add(row);
        }
        SelectedSave = Saves.FirstOrDefault(s => s.Name.Equals(Profile.SaveName, StringComparison.OrdinalIgnoreCase));
        RefreshClientSaves();
        LoadRemoteVersions();
    }

    /// <summary>
    /// When ModderLords opens: picks the save this profile launched last (<see cref="DifferentSaveCheck.ToContinue"/>), so
    /// Launch server goes on where the host was, and says so when another one was picked.
    /// </summary>
    internal void ContinueLastSave()
    {
        var was = Profile.SaveName;
        if (DifferentSaveCheck.ToContinue(LaunchHistory.Load(), Profile.Name, was, Saves.Select(s => s.Name).ToList()) is not { } last) return;
        ChooseSave(Saves.First(s => s.Name == last), "opening ModderLords");
        // Short: the status line is cut off in a narrow window. The Console has the whole of it.
        Main.Status = string.IsNullOrWhiteSpace(was) ? Loc.F("Continuing '{0}'", last) : Loc.F("Continuing '{0}', not '{1}'", last, was);
        AddLine(LogCategory.Tool, $"[ModderLords] Launch server continues '{last}', the save this profile launched last"
            + (string.IsNullOrWhiteSpace(was) ? "" : $". '{was}' was picked; pick it on the Saves tab to host it instead"));
    }

    private string _saveChosenBy = SavesList;
    private const string SavesList = "Saves list";

    /// <summary>Selects a save for the host, and says so in the change log: it would read as the host's own click.</summary>
    private void ChooseSave(SaveRow? row, string by)
    {
        _saveChosenBy = by;
        try { SelectedSave = row; }
        finally { _saveChosenBy = SavesList; }
    }

    partial void OnSelectedSaveChanged(SaveRow? value)
    {
        if (value is not null)
        {
            ProfileChangeLog.SaveChosen(Profile.Name, _saveChosenBy, Profile.SaveName, value.Name);
            Profile.SaveName = value.Name;
        }
        OnPropertyChanged(nameof(Profile));
        UpdateSaveDiff();
    }

    internal void UpdateSaveDiff()
    {
        if (SelectedSave is null || _prepared is null) { SaveDiff = SelectedSave is null ? "Pick a save, or type a new name to start a fresh world." : ""; return; }
        // Added/removed modules and a version bump are not the same thing, and saying "with a warning" for both
        // understates the case that actually stalls a load. Same severity split the CLI reports.
        var r = SaveModuleCheck.Compare(SelectedSave.Header, LaunchSession.PlannedCommunityVersions(_prepared));
        var lines = new List<string>();
        // A story campaign matches its own mod list and still cannot be hosted, so it is said before anything else.
        if (SaveCampaignKind.IsStoryCampaign(SelectedSave.Header) == true)
        {
            lines.Add("This is a Story Mode campaign (started with Campaign, not Sandbox). The server has no StoryMode module and is expected to crash while loading it.");
            lines.Add("  Start a Sandbox campaign in the game with the same mods and import that save.");
        }
        if (r.IsClean) { SaveDiff = lines.Count > 0 ? string.Join("\n", lines) : "Save and profile agree on every community module."; return; }

        if (r.IsSevere)
        {
            lines.Add("This world was not built with this module set. The engine will force the load and the campaign may stall while the world initialises.");
            if (r.Removed.Count > 0) lines.Add("  missing now: " + string.Join(", ", r.Removed));
            if (r.Added.Count > 0) lines.Add("  new in this profile: " + string.Join(", ", r.Added));
            lines.Add("  To host these mods, start a campaign in the game with them and import that save.");
        }
        foreach (var d in r.VersionChanges) lines.Add($"  {d.ModuleId}: version changed (save {d.SaveVersion ?? "-"}, now {d.CurrentVersion ?? "-"})");
        SaveDiff = string.Join("\n", lines);
    }

    // ---- save backups ---------------------------------------------------------------------------------

    /// <summary>
    /// Copies the hosted save aside. Any thread. A failed backup is reported and never stops a launch: losing the
    /// copy is bad, losing the session because of it would be worse.
    /// </summary>
    internal void BackUpSave(ServerPaths paths, string? saveName, SaveBackups.Kind kind, bool serverRunning)
    {
        if (string.IsNullOrWhiteSpace(saveName)) return;
        try
        {
            if (SaveBackups.Take(paths, saveName, kind, DateTime.Now, serverRunning) is { } b)
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    AddLine(LogCategory.Tool, $"[ModderLords] backed up save '{saveName}' ({b.Label}) to {Path.GetDirectoryName(b.SavePath)}");
                    if (Saves.FirstOrDefault(r => r.Name.Equals(saveName, StringComparison.OrdinalIgnoreCase)) is { } row) LoadVersions(row, paths);
                });
        }
        catch (Exception ex)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
                AddLine(LogCategory.Warning, $"[ModderLords] could not back up save '{saveName}': {ex.Message}"));
        }
    }

    /// <summary>
    /// Checks every few minutes and copies the save once <see cref="SaveBackups.RunningInterval"/> has passed since the
    /// last copy. A save the server wrote moments ago is left for the next check rather than copied half-written.
    /// </summary>
    private void StartRunningBackups(ServerPaths paths, string? saveName)
    {
        _backupTimer?.Dispose();
        if (string.IsNullOrWhiteSpace(saveName)) return;
        var last = DateTime.Now;
        var check = TimeSpan.FromMinutes(5);
        _backupTimer = new System.Threading.Timer(_ =>
        {
            // A timer callback that throws ends the process, so nothing may escape it.
            try
            {
                if (DateTime.Now - last < SaveBackups.RunningInterval) return;
                var save = SavePreparer.SavePath(paths, saveName);
                if (File.Exists(save) && DateTime.Now.ToUniversalTime() - File.GetLastWriteTimeUtc(save) < SaveBackups.Settled) return;
                BackUpSave(paths, saveName, SaveBackups.Kind.Running, serverRunning: true);
                last = DateTime.Now;
            }
            catch (Exception) { /* BackUpSave reports its own failures; a missed check is retried in five minutes */ }
        }, null, check, check);
    }

    private bool _loadingVersions;

    /// <summary>Fills a save's version list, shown under it on the Saves tab. Must run on the UI thread.</summary>
    private void LoadVersions(SaveRow row, ServerPaths paths)
    {
        // A Linux server's worlds and their backups are on that machine (LoadRemoteVersions).
        if (IsRemote) return;
        var keep = row.ChosenVersion?.Version.SavePath;
        _loadingVersions = true;
        try
        {
            row.Versions.Clear();
            try { foreach (var v in SaveBackups.Versions(paths, row.Name)) row.Versions.Add(SaveVersionRow.From(v)); }
            catch (Exception ex) { AddLine(LogCategory.Tool, $"[ModderLords] could not list the versions of '{row.Name}': " + ex.Message); }
            row.VersionsChanged(keep);
        }
        finally { _loadingVersions = false; }
    }

    /// <summary>
    /// The host picked a version under a save: that save becomes the one to host, and the status bar says what the
    /// next launch will do, so the click visibly registers.
    /// </summary>
    private void OnVersionChosen(SaveRow row)
    {
        if (_loadingVersions || row.ChosenVersion is not { } chosen) return;
        if (!ReferenceEquals(SelectedSave, row)) SelectedSave = row;
        Status = chosen.Version.IsCurrent
            ? Loc.F("'{0}': the next launch loads the save as it is now.", row.Name)
            : Loc.F("'{0}': the next launch loads the version from {1}. The save as it is now is backed up first, so you can come back to it.", row.Name, chosen.Taken)
              + (chosen.Version.SessionPath is null ? Loc.T(" That version has no player file, so players will make new characters.") : "");
    }

    /// <summary>
    /// Before a launch: when an older version of the save to host was chosen, puts it in the save's place (after
    /// backing the save up) and goes back to "newest". Any thread. Throws when it could not, so the launch stops rather
    /// than hosting something other than what was chosen.
    /// </summary>
    internal void ApplyChosenVersion(ServerPaths paths, string saveName, SaveBackups.SaveVersion? chosen)
    {
        if (chosen is null || chosen.IsCurrent) return;
        var kept = SaveBackups.LoadVersion(paths, saveName, chosen, DateTime.Now);
        Application.Current?.Dispatcher.Invoke(() =>
        {
            AddLine(LogCategory.Tool, $"[ModderLords] loading the version of '{saveName}' from {chosen.Label}"
                + (kept is null ? "" : $"; the save as it was is backed up ({kept.Label})")
                + (chosen.SessionPath is null ? "; that version has no player file, so players will make new characters" : ""));
            if (Saves.FirstOrDefault(r => r.Name.Equals(saveName, StringComparison.OrdinalIgnoreCase)) is { } row)
            {
                row.ChosenVersion = null;   // the chosen state is now the save itself
                LoadVersions(row, paths);
            }
        });
    }

    private int _remoteVersionsGeneration;

    /// <summary>
    /// For a Linux server: lists each save's versions on the machine (the world there, Coop's previous copies and
    /// backup.sh's copies) under its row, in the background. A save the machine does not have yet lists none.
    /// </summary>
    internal void LoadRemoteVersions()
    {
        if (Profile.Server.RemoteHost is not { Length: > 0 } name || RemoteHosts.Find(name) is not { } host
            || !host.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return;
        var profileName = Profile.Name;
        var rows = Saves.ToList();
        if (rows.Count == 0) return;
        var generation = ++_remoteVersionsGeneration;
        Task.Run(() =>
        {
            using var shell = RemoteShell.Connect(host);
            var layout = RemoteLayout.For(profileName);
            return rows.Select(r => (Row: r, Versions: RemoteSaveVersions.List(shell, layout, r.Name))).ToList();
        }).ContinueWith(t => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (generation != _remoteVersionsGeneration || Profile.Name != profileName) return;
            if (t.Exception is { } ex)
            {
                AddLine(LogCategory.Tool, $"[ModderLords] could not list the save versions on {host.Name}: {ex.InnerException?.Message ?? ex.Message}");
                return;
            }
            foreach (var (row, versions) in t.Result)
            {
                var keep = row.ChosenVersion?.Version.SavePath;
                _loadingVersions = true;
                try
                {
                    row.Versions.Clear();
                    foreach (var v in versions) row.Versions.Add(SaveVersionRow.FromMachine(v));
                    row.VersionsChanged(keep);
                }
                finally { _loadingVersions = false; }
            }
        }), TaskScheduler.Default);
    }

    /// <summary>
    /// Copies the version chosen under a save from the Linux machine to this PC, in that save's place here (the copy
    /// here is backed up first). To keep a world from the machine, or to host it on this PC again.
    /// </summary>
    [RelayCommand]
    private async Task CopyVersionToThisPc(SaveRow? row)
    {
        if (row?.ChosenVersion?.Version is not { OnMachine: true } version) return;
        if (Profile.Server.RemoteHost is not { Length: > 0 } name || RemoteHosts.Find(name) is not { } host) return;
        if (version.IsCurrent && IsRunning)
        {
            Status = Loc.T("The server is writing that save while it runs. Stop it first, or pick one of the backups under it.");
            return;
        }
        var paths = LaunchSession.ResolvePaths(Profile);
        var saveName = row.Name;
        var local = SavePreparer.SavePath(paths, saveName);
        Status = Loc.F("Copying '{0}' ({1}) from {2}…", saveName, version.Label, host.Name);
        try
        {
            var kept = await Task.Run(() =>
            {
                var backup = File.Exists(local) ? SaveBackups.Take(paths, saveName, SaveBackups.Kind.Replaced, DateTime.Now, always: true) : null;
                using var shell = RemoteShell.Connect(host);
                RemoteSaveVersions.Download(shell, version, local);
                return backup;
            });
            AddLine(LogCategory.Tool, $"[ModderLords] copied '{saveName}' ({version.Label}) from {host.Name} to {local}"
                + (kept is null ? "" : $"; the copy that was here is backed up ({kept.Label})"));
            Status = Loc.F("'{0}' ({1}) is now on this PC too.", saveName, version.Label);
            RefreshSaves(paths);
        }
        catch (Exception ex)
        {
            AddLine(LogCategory.Warning, $"[ModderLords] could not copy '{saveName}' from {host.Name}: {ex.Message}");
            Status = Loc.F("Could not copy '{0}' from {1}: {2}", saveName, host.Name, ex.Message);
        }
    }

    /// <summary>The player's own saves, for seeding the server with a world built by the real game (see SavePreparer.ImportFrom).</summary>
    public ObservableCollection<SaveRow> ClientSaves { get; } = new();

    [ObservableProperty] private SaveRow? _selectedClientSave;

    /// <summary>Import: one player takes over the save's own character instead of making a new one.</summary>
    [ObservableProperty] private bool _takeOverCharacter;
    /// <summary>The player who does: one of this PC's Steam accounts as listed, or a Steam ID typed in.</summary>
    [ObservableProperty] private string _takeoverPlayer = "";
    public ObservableCollection<string> TakeoverAccounts { get; } = new();
    private IReadOnlyList<SteamAccount> _steamAccounts = [];

    partial void OnTakeOverCharacterChanged(bool value)
    {
        if (!value || TakeoverAccounts.Count > 0) return;
        _steamAccounts = SteamAccounts.OnThisPc();
        foreach (var a in _steamAccounts) TakeoverAccounts.Add(a.ToString());
        if (TakeoverPlayer.Length == 0 && TakeoverAccounts.Count > 0) TakeoverPlayer = TakeoverAccounts[0];
    }

    /// <summary>The request the Import button makes, or null with <paramref name="problem"/> when the player is not named.</summary>
    internal CharacterTakeover? ChosenTakeover(out string? problem)
    {
        problem = null;
        if (!TakeOverCharacter) return null;
        var text = TakeoverPlayer.Trim();
        if (_steamAccounts.FirstOrDefault(a => a.ToString() == text) is { } listed) return new CharacterTakeover(listed.Id, listed.Name);
        if (CharacterTakeover.IsValidId(text) && text.Length == 17)
            return new CharacterTakeover(text, _steamAccounts.FirstOrDefault(a => a.Id == text)?.Name);
        problem = Loc.T("Choose who takes over the character: pick a Steam account, or type the player's 17-digit Steam ID.");
        return null;
    }

    [RelayCommand]
    internal void RefreshClientSaves()
    {
        ClientSaves.Clear();
        try { foreach (var h in SavePreparer.ClientSaves()) ClientSaves.Add(new SaveRow { Header = h }); }
        catch (Exception ex) { AddLine(LogCategory.Tool, "[ModderLords] could not read the game's saves: " + ex.Message); }
    }

    [RelayCommand]
    private void ImportClientSave()
    {
        if (SelectedClientSave is null) { Status = Loc.T("Pick one of the game's saves to import."); return; }
        var takeover = ChosenTakeover(out var problem);
        if (problem is not null) { Status = problem; return; }
        ImportSaveFrom(SelectedClientSave.Header.Path, SelectedClientSave.Name, takeover);
    }

    /// <summary>
    /// Copies the save at <paramref name="path"/> into the server's saves as <paramref name="name"/>, asking before it
    /// replaces one (the old one is kept). Returns true when it was imported.
    /// </summary>
    internal bool ImportSaveFrom(string path, string name, CharacterTakeover? takeover = null)
    {
        try
        {
            var paths = LaunchSession.ResolvePaths(Profile);
            var exists = SavePreparer.Exists(paths, name);
            // Replacing a hosted world is not something to do on a single click without saying so.
            if (exists && MessageBox.Show(
                    Loc.F("The server already has a save called '{0}'. Replace it?\n\nThe existing one is kept alongside it, not deleted.", name),
                    Loc.T("Import save"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return false;

            var r = SavePreparer.ImportFrom(path, paths, name, overwrite: exists, takeover: takeover);
            ProfileChangeLog.Did(Profile.Name, "import a save", exists ? "in place of one with that name" : null, name);
            foreach (var w in r.Warnings) AddLine(LogCategory.Warning, "[ModderLords] " + w);
            AddLine(LogCategory.Tool, $"[ModderLords] imported '{name}' into {paths.SavesDir}");
            AddLine(LogCategory.Tool, "[ModderLords] " + SessionLine(r));
            RefreshSaves(paths);
            ChooseSave(Saves.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)), "import a save");
            Status = Loc.F("Imported save '{0}'", name);
            return true;
        }
        catch (Exception ex)
        {
            AddLine(LogCategory.Error, "[ModderLords] import failed: " + ex.Message);
            Status = Loc.T("Import failed: ") + ex.Message;
            return false;
        }
    }

    /// <summary>What an import says about the players' characters, so a host knows before anyone joins.</summary>
    internal static string SessionLine(SavePreparer.ImportResult r) => r switch
    {
        { Takeover: { } t } => $"{(t.PlatformName is { Length: > 0 } n ? n : t.ControllerId)} takes over the save's character when they join",
        { SessionCopied: false } => "no co-op session file was beside that save, so it carries no player characters: everyone makes a new one on joining",
        { SessionPlayers: null } => "the co-op session file came with it",
        { SessionPlayers: 0 } => "the co-op session file came with it; it lists no player characters",
        _ => $"the co-op session file came with it: {r.SessionPlayers} player character(s) carried over",
    };

    // ---- drift / resync / gameplay --------------------------------------------------------------------

    [ObservableProperty] private string _driftText = "";
    public ObservableCollection<GameplayRow> Gameplay { get; } = new();

    /// <summary>The Gameplay tab's Difficulty preset list: the game's three presets, then Custom.</summary>
    public IReadOnlyList<GameplayPresetChoice> GameplayPresets { get; } =
    [
        new("Freebooter", Loc.T("Freebooter (very easy)")),
        new("Warrior", Loc.T("Warrior (easy)")),
        new("Bannerlord", Loc.T("Bannerlord (realistic)")),
        new(Coop.Config.DifficultyPresets.Custom, Loc.T("Custom")),
    ];

    /// <summary>The preset the Gameplay rows match now, or Custom; picking one sets the rows (saved with Save, like any edit).</summary>
    [ObservableProperty] private GameplayPresetChoice? _gameplayPreset;
    private bool _detectingPreset;

    partial void OnGameplayPresetChanged(GameplayPresetChoice? value)
    {
        if (_detectingPreset || value is null) return;
        var values = Coop.Config.DifficultyPresets.ValuesFor(value.Name);
        if (values.Count == 0) return;
        foreach (var (path, v) in values)
            if (Gameplay.FirstOrDefault(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } row) row.Value = v;
        DetectGameplayPreset();
    }

    private void DetectGameplayPreset()
    {
        var name = Coop.Config.DifficultyPresets.Detect(path => Gameplay.FirstOrDefault(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase))?.Value);
        _detectingPreset = true;
        try { GameplayPreset = GameplayPresets.FirstOrDefault(p => p.Name == name); }
        finally { _detectingPreset = false; }
    }

    private void GameplayRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GameplayRow.Value)) DetectGameplayPreset();
    }

    public void RefreshDrift()
    {
        try
        {
            // Rescan has just walked every mod folder; a second walk here doubled the cost of every rescan.
            var catalog = Main.ScannedCatalog?.Catalog ?? LaunchSession.Scan(Profile, LaunchSession.ResolvePaths(Profile), out _);
            var drift = LaunchSession.DetectDrift(Profile, catalog);
            DriftText = drift.Count == 0 ? "" :
                Loc.T("Mod versions changed since the last launch: ") + string.Join(", ", drift.Select(d => $"{d.ModuleId} {d.LastVersion} → {d.CurrentVersion}"))
                + Loc.T(". Players must update to match") + (IsRunning ? Loc.T("; restart the server to pick them up.") : ".");
        }
        catch (Exception ex)
        {
            DriftText = "";
            Messages.Add("version drift check: " + ex.Message);
        }
    }

    [RelayCommand]
    private void Resync()
    {
        try
        {
            Main.CollectProfileFromRows();
            var r = LaunchSession.Resync(Profile);
            Status = Loc.F("Re-synced {0} junction(s), removed {1}", r.Applied.Count, r.Removed.Count) + (r.Warnings.Count > 0 ? Loc.F(", {0} warning(s)", r.Warnings.Count) : "");
            foreach (var w in r.Warnings) Messages.Add("WARNING " + w);
            if (IsRunning) Status += " (running server keeps the old files until restart)";
        }
        catch (Exception ex) { Status = Loc.T("Re-sync failed: ") + ex.Message; }
    }

    [RelayCommand]
    public void LoadGameplay()
    {
        try
        {
            var paths = LaunchSession.ResolvePaths(Profile);
            foreach (var old in Gameplay) old.PropertyChanged -= GameplayRowChanged;
            Gameplay.Clear();
            foreach (var s in Coop.Config.ModConfig.Read(paths))
            {
                var row = new GameplayRow { Path = s.Path, Kind = s.Kind, Original = s.RawValue, Value = s.Display,
                    Choices = Coop.Config.ModConfig.Choices.TryGetValue(s.Path, out var c) ? c : (s.Kind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? ["true", "false"] : null) };
                row.PropertyChanged += GameplayRowChanged;
                Gameplay.Add(row);
            }
            DetectGameplayPreset();
        }
        catch (Exception ex) { Status = Loc.T("mod-config.json: ") + ex.Message; }
    }

    [RelayCommand]
    private void SaveGameplay()
    {
        try
        {
            var paths = LaunchSession.ResolvePaths(Profile);
            var changes = new List<(string, string)>();
            foreach (var row in Gameplay)
            {
                var raw = Coop.Config.ModConfig.Encode(row.Kind, row.Value);
                if (raw != row.Original) changes.Add((row.Path, raw));
            }
            var n = Coop.Config.ModConfig.Apply(paths, changes);
            if (n > 0) ProfileChangeLog.SettingsChanged(Profile.Name, "gameplay settings", changes.Select(c => c.Item1), IsRunning ? "server running" : "server not running");
            Status = n == 0 ? Loc.T("Gameplay settings unchanged") : Loc.F("Saved {0} gameplay setting(s) to mod-config.json", n) + (IsRunning ? Loc.T(" (applies on next server start)") : "");
            LoadGameplay();
        }
        catch (Exception ex) { Status = Loc.T("mod-config.json: ") + ex.Message; }
    }

    [RelayCommand]
    private void CheckMyClient()
    {
        Main.RefreshPreview();
        if (ClientTarget is not { } target) return;
        var checks = ClientManifest.CompareWithLauncherData(ClientManifest.From(target.Modules), ClientManifest.DefaultLauncherDataPath(),
            Main.InstalledClientVersions());
        ClientCheckText = checks.Count == 0 ? Loc.T("No community modules to compare.") :
            string.Join("\n", checks.Select(c => Loc.F("{0}{1,-30} server {2,-12} client {3,-12} {4}", (c.Verdict == "ok" ? "  ok " : "  !! "), c.Id, c.ServerVersion ?? "-", c.ClientVersion ?? "-", c.Verdict)));
    }

    // ---- launch ------------------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private Task Launch() => LaunchFlow(newWorld: false);

    /// <summary>Create new world: the New world box even when the profile's save exists, and a launch of the world it makes.</summary>
    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private Task CreateNewWorld() => LaunchFlow(newWorld: true);

    private async Task LaunchFlow(bool newWorld, bool attach = false)
    {
        // Either button disables both until the launch is under way or given up.
        _launching = true;
        _attaching = attach;
        _look++;
        _lookingAt = _waitingFor = null;
        _linkProblem = "";
        LaunchCommand.NotifyCanExecuteChanged();
        CreateNewWorldCommand.NotifyCanExecuteChanged();
        RefreshLink();
        try
        {
            var launchProfile = await LaunchOnce(eulaAccepted: false, newWorld, attach);
            // Coop's server stopped for its terms: started once more only if the host read them and accepted.
            if (_eulaRefused && launchProfile is not null && OfferCoopTerms(launchProfile))
                await LaunchOnce(eulaAccepted: true);
        }
        finally
        {
            _launching = _attaching = _leaving = false;
            LaunchCommand.NotifyCanExecuteChanged();
            CreateNewWorldCommand.NotifyCanExecuteChanged();
            RefreshLink();
        }
    }

    private bool _launching;

    /// <summary>A launch from either button is being prepared (the server may not be running yet).</summary>
    public bool IsLaunching => _launching;

    /// <summary>
    /// Copies of the profile's mods that sit as real folders in the server's engine\Modules stop ModderLords linking
    /// those mods in, and a copy made by hand has no server build, so the mod never runs on the server
    /// (<see cref="ServerModuleCopies"/>). Asks the host to move them aside. False only when the host cancels.
    /// </summary>
    private async Task<bool> CheckSaveWarSails(Profile launchProfile)
    {
        if (string.IsNullOrWhiteSpace(launchProfile.SaveName)) return true;
        var paths = LaunchSession.ResolvePaths(launchProfile);
        var savePath = SavePreparer.SavePath(paths, launchProfile.SaveName);
        var (verdict, serverOn) = await Task.Run(() =>
        {
            var header = File.Exists(savePath) ? SaveHeaderReader.TryRead(savePath, out _) : null;
            var on = LaunchSession.WarSailsOn(paths);
            return (SaveWarSailsCheck.Compare(header, on, SaveWarSailsCheck.BuildCanRun(paths)), on);
        });
        return ConfirmSaveWarSails(verdict, launchProfile.SaveName, () => ModConfig.Apply(paths, [("modOptions.warSails", serverOn ? "false" : "true")]));
    }

    /// <summary>
    /// The New world box (<see cref="NewWorldWindow"/>, <see cref="NewWorldChoices"/>): when this launch is about to
    /// make a new world, shows the settings that world keeps, and writes what the host picks to the profile and to
    /// mod-config.json, as the Server and Gameplay tabs would. False when the host cancels: launch nothing.
    /// <paramref name="newWorld"/> (Create new world) asks even when the profile's save exists, and offers a new name.
    /// </summary>
    private async Task<bool> ConfirmNewWorld(Profile launchProfile, bool newWorld)
    {
        ServerPaths paths;
        try { paths = LaunchSession.ResolvePaths(launchProfile); }
        catch (Exception) { return true; } // Preflight says what is wrong with the server folder.
        var asks = NewWorldChoices.Asks(launchProfile.SaveName, name => SavePreparer.Exists(paths, name));
        if (!asks && !newWorld) return true;

        // The names the Mods tab shows, read here on the UI thread that owns the rows.
        var names = Main.Mods.GroupBy(r => r.Module.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Module.Info.Name, StringComparer.OrdinalIgnoreCase);
        var (current, keys, summary) = await Task.Run(() =>
        {
            var ids = launchProfile.EnabledMods.Where(m => m.Role != ServerRole.ClientOptional).Select(m => m.Id).ToList();
            var isTaom = TaomLaunchPolicy.IsTaom(launchProfile.EnabledMods.Select(m => m.Id));
            IReadOnlyList<ModConfig.Setting> settings;
            try { settings = ModConfig.Read(paths); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { settings = []; }
            string? Value(string path) => settings.FirstOrDefault(s => s.Path.Equals(path, StringComparison.OrdinalIgnoreCase))?.Display;
            // The profile's own name when it names no save yet; otherwise (none, or an existing one) a fresh one.
            var name = asks && !string.IsNullOrWhiteSpace(launchProfile.SaveName) ? launchProfile.SaveName.Trim() : NewWorldChoices.NewSaveName(isTaom, DateTime.Now);
            var now = new NewWorldChoices.Current(name, ids.Count, isTaom, launchProfile.GenerateWorldWithActiveMods,
                LaunchSession.WarSailsOn(paths), SaveWarSailsCheck.BuildCanRun(paths), SavePreparer.FindTemplate(paths, warSails: true) is not null,
                settings.Count == 0 ? DifficultyPresets.Custom : DifficultyPresets.Detect(Value),
                NewWorldChoices.ServerChoices.From(launchProfile),
                NewWorldChoices.SyncNeededFor(ids, launchProfile.EnabledMods.Any(m => m.Role == ServerRole.ClientOptional)),
                NewWorldChoices.SetupSkippedFor(launchProfile.EnabledMods),
                NewWorldChoices.GameHasWarSails(ClientLauncher.ResolveGameRoot(launchProfile)),
                NewWorldChoices.WorldModsFor(launchProfile.EnabledMods, id => names.GetValueOrDefault(id)));
            NewWorldChoices.RecordWarSails(now, paths);
            var birth = Value("difficulty.birthAndDeath");
            var text = (birth is null ? "" : Loc.F("Aging, births and natural deaths: {0}. ", birth == "true" ? Loc.T("on") : Loc.T("off")))
                + Loc.T("Coop applies the difficulty at every server start, so you can change it later on the Gameplay tab. Fast forward, cheats, battle size and Coop's other options are there too.");
            return (now, settings.Select(s => s.Path).ToHashSet(StringComparer.OrdinalIgnoreCase), text);
        });

        var window = new NewWorldWindow(current, name => SavePreparer.Exists(paths, name), GameplayPresets, summary, Visibilities,
            steamListing: launchProfile.Server.RemoteHost is null) { Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true || window.Answer is not { } answer)
        {
            if (window.ReviewTab is { } tab)
            {
                if (tab == "Gameplay") LoadGameplay();
                (Application.Current.MainWindow as MainWindow)?.GoToTab(tab);
            }
            AddLine(LogCategory.Tool, "[ModderLords] new world: cancelled; nothing was launched");
            return false;
        }

        var changes = NewWorldChoices.ChangesFor(current, answer, keys.Contains);
        try
        {
            if (changes.ModConfig.Count > 0) ModConfig.Apply(paths, changes.ModConfig);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidDataException)
        {
            AddLine(LogCategory.Error, "[ModderLords] new world: could not change mod-config.json: " + ex.Message);
            MessageBox.Show(Loc.F("Could not save the new world's settings to mod-config.json, so the server was not launched:\n\n{0}", ex.Message),
                Loc.T("New world"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        launchProfile.SaveName = Profile.SaveName = changes.SaveName;
        if (changes.GenerateWithMods is { } generate) launchProfile.GenerateWorldWithActiveMods = Profile.GenerateWorldWithActiveMods = generate;
        if (changes.Server is { } server)
        {
            server.ApplyTo(launchProfile);
            server.ApplyTo(Profile);
            OnPropertyChanged(nameof(Profile)); // the Server tab binds into Profile, which raises nothing itself
        }
        ProfileStore.Save(Profile);
        if (changes.ModConfig.Count > 0) LoadGameplay();

        var generated = NewWorldChoices.Generates(current, answer);
        AddLine(LogCategory.Tool, $"[ModderLords] new world '{changes.SaveName}': " +
            (generated ? $"made with {current.ModCount} mod(s)" : current.HasMods ? "copied from Coop's vanilla world, without the mods" : "a world without mods") +
            (current.BuildCanRunWarSails ? $", War Sails {(answer.WarSails ? "on" : "off")}" : "") + $", difficulty {answer.DifficultyPreset}");
        if (changes.Server is { } s) AddLine(LogCategory.Tool, $"[ModderLords] new world: server settings saved to the profile (Settings sync {(s.SettingsSync ? "on" : "off")}, " +
            $"Server guards {(s.CompatGuards ? "on" : "off")}, Steam {(s.Steam ? s.Visibility.ToString() : "off")})");
        foreach (var (path, raw) in changes.ModConfig) AddLine(LogCategory.Tool, $"[ModderLords] new world: set {path} = {raw} in mod-config.json");
        return true;
    }

    /// <summary>
    /// Asks the host what to do when the save's War Sails and the server's <c>modOptions.warSails</c> disagree, which
    /// Coop would otherwise only report by stopping the server with exit code 9. True: launch.
    /// </summary>
    internal bool ConfirmSaveWarSails(SaveWarSailsCheck.Verdict verdict, string saveName, Func<int> switchSetting)
    {
        var title = Loc.T("War Sails");
        DecisionRecord.Record("host.launch.saveWarSails", verdict switch
            {
                SaveWarSailsCheck.Verdict.Match => "allowed",
                SaveWarSailsCheck.Verdict.BuildCannotRun => "refused",
                _ => "asked",
            },
            verdict switch
            {
                SaveWarSailsCheck.Verdict.Match => "The save and the server agree on War Sails.",
                SaveWarSailsCheck.Verdict.BuildCannotRun => $"The save '{saveName}' was made with War Sails, and this Coop server can't run War Sails.",
                SaveWarSailsCheck.Verdict.TurnOn => $"The save '{saveName}' was made with War Sails and the server has it off; the host was asked to turn it on.",
                _ => $"The save '{saveName}' was made without War Sails and the server has it on; the host was asked to turn it off.",
            },
            ("save", saveName), ("verdict", verdict));
        switch (verdict)
        {
            case SaveWarSailsCheck.Verdict.Match:
                return true;
            case SaveWarSailsCheck.Verdict.BuildCannotRun:
                AddLine(LogCategory.Error, $"[ModderLords] the save '{saveName}' was made with War Sails, and this Coop server build cannot run War Sails.");
                MessageBox.Show(Loc.F("The save '{0}' was made with War Sails (NavalDLC), and this Coop server build cannot run War Sails, so it cannot load this save.\n\nPick another save, or install a Coop build that supports War Sails.", saveName),
                    title, MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
        }
        var turnOn = verdict == SaveWarSailsCheck.Verdict.TurnOn;
        var text = turnOn
            ? Loc.F("The save '{0}' was made with War Sails (NavalDLC), and War Sails is off on this server (modOptions.warSails in mod-config.json). Coop would stop the server (exit code 9).\n\nTurn War Sails on and launch?", saveName)
            : Loc.F("The save '{0}' was made without War Sails (NavalDLC), and War Sails is on on this server (modOptions.warSails in mod-config.json). Coop would stop the server (exit code 9).\n\nTurn War Sails off and launch?", saveName);
        if (MessageBox.Show(text, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return false;
        try
        {
            switchSetting();
            AddLine(LogCategory.Tool, $"[ModderLords] turned modOptions.warSails {(turnOn ? "on" : "off")} to match the save '{saveName}'");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddLine(LogCategory.Error, "[ModderLords] could not change modOptions.warSails: " + ex.Message);
            MessageBox.Show(Loc.F("Could not change War Sails in mod-config.json, so the server was not launched:\n\n{0}", ex.Message), title, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private async Task<bool> OfferToMoveServerModuleCopies(Profile launchProfile)
    {
        var paths = LaunchSession.ResolvePaths(launchProfile);
        var ids = launchProfile.EnabledMods.Where(m => m.Role != ServerRole.ClientOptional).Select(m => m.Id).ToList();
        IReadOnlyList<ServerModuleCopies.Copy> copies;
        try
        {
            copies = await Task.Run(() => ServerModuleCopies.Blocking(paths.StockModulesRoot,
                ModuleCatalog.Scan(paths.StockModulesRoot, null, [], []).ForeignServerModules, ids));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        if (copies.Count == 0) return true;

        var list = string.Join("\n", copies.Select(c => "  " + c.FolderName + (c.FolderName.Equals(c.Id, StringComparison.OrdinalIgnoreCase) ? "" : $" ({c.Id})")));
        var destination = Path.Combine(paths.DedicatedServerRoot, ServerModuleCopies.MovedAsideFolderName);
        var answer = MessageBox.Show(
            Loc.F("The dedicated server's Modules folder has its own copies of mods this profile enables:\n\n{0}\n\nThe server loads these copies instead of your mods, and copies taken from the game's Modules folder have no server files, so those mods do not run on the server and their settings never reach the Mod settings tab.\n\nMove them to {1} and launch? Nothing is deleted.\n\nYes: move them and launch.\nNo: launch with the copies as they are.\nCancel: do not launch.", list, destination),
            Loc.T("Mods copied into the server"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer != MessageBoxResult.Yes)
        {
            AddLine(LogCategory.Warning, "[ModderLords] launching with the mod copies in the server's Modules folder left in place: " + string.Join(", ", copies.Select(c => c.FolderName)));
            return true;
        }
        try
        {
            var moved = await Task.Run(() => ServerModuleCopies.MoveAside(paths.DedicatedServerRoot, copies, DateTime.Now));
            foreach (var m in moved) AddLine(LogCategory.Tool, $"[ModderLords] moved {m.From} to {m.To}");
            return true;
        }
        catch (IOException ex)
        {
            AddLine(LogCategory.Error, "[ModderLords] " + ex.Message);
            MessageBox.Show(Loc.F("Could not move the copies aside, so the server was not launched:\n\n{0}\n\nClose any program using that folder and launch again.", ex.Message),
                Loc.T("Mods copied into the server"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>
    /// One launch. <paramref name="eulaAccepted"/> is true only straight after the host accepted Coop's terms in
    /// <see cref="CoopEulaWindow"/>; that launch alone carries Coop's acceptance switch, and Coop records it itself.
    /// Returns the profile snapshot it launched; null when the server was left (<see cref="Leave"/>).
    /// </summary>
    private async Task<Profile?> LaunchOnce(bool eulaAccepted, bool newWorld = false, bool attach = false)
    {
        _eulaRefused = false;
        _stopRequested = false;
        var session = ++_session;
        bool Left() => session != _session;
        // For what the server's threads hand to the window: a server left in the meantime has no say in it any more.
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        void OnUi(Action action) => ui.BeginInvoke(() => { if (!Left()) action(); });
        _playersOnline = null;
        _lost = false;
        // Connecting only watches: unsaved edits stay unsaved.
        if (!attach)
        {
            Main.CollectProfileFromRows();
            ProfileStore.Save(Profile);
            Main.IsDirty = false;
        }
        var launchProfile = LaunchSnapshot();
        var experimentalCompat = Main.ExperimentalCompat;
        ProfileChangeLog.Did(launchProfile.Name, attach ? "reconnect to the server" : newWorld ? "launch the server with a new world" : "launch the server",
            saveName: launchProfile.SaveName);
        Console.Clear();
        Status = Loc.T("Checking…");
        var autoCreateWorld = false;
        try
        {
            // A Linux server (Run this profile's server on, on the Host tab). One that is already running is reconnected to,
            // never set up again: setting up stops the running server first.
            var remote = RemoteHostOf(launchProfile);
            await _leftCleanup;
            if (remote is not null)
            {
                AddLine(LogCategory.Tool, $"[ModderLords] this profile's server runs on the Linux machine {remote.Name} ({remote.Describe()})");
                if (!attach)
                {
                    Status = Loc.F("Connecting to {0}…", remote.Name);
                    var servers = await Task.Run(() => ReadServers(remote));
                    if (RemoteServerList.Mine(servers, launchProfile.Name, ProfileStore.Exists) is { Running: true })
                    {
                        AddLine(LogCategory.Milestone, $"[ModderLords] the server is already running on {remote.Name}; reconnecting to it instead of starting another");
                        attach = _attaching = true;
                        RefreshLink();
                    }
                    else if (ConflictText(RemoteServerList.Conflict(servers, launchProfile.Name, launchProfile.Server.JoinPort, ProfileStore.Exists), launchProfile, remote) is { } inTheWay)
                    {
                        Status = _linkProblem = inTheWay;
                        AddLine(LogCategory.Error, "[ModderLords] " + inTheWay);
                        DecisionRecord.Allowed("server.launch", false, inTheWay, ("machine", remote.Name));
                        return launchProfile;
                    }
                }
            }

            // Asked once, before anything else: the answer decides the save name and whether the world is generated.
            // Not again for the relaunch after accepting Coop's terms, nor for an unattended scheduled restart.
            if (!attach && !eulaAccepted && !_restarting && !await ConfirmNewWorld(launchProfile, newWorld))
            {
                Status = Loc.T("Not launched.");
                IsRunning = false;
                return launchProfile;
            }

            // Before anything is made or moved. A world the box above just named is not on disk yet, so it is not asked about.
            if (!attach && !eulaAccepted && !await ConfirmDifferentSave(launchProfile))
            {
                Status = Loc.T("Not launched.");
                IsRunning = false;
                return launchProfile;
            }

            var profileModuleIds = launchProfile.EnabledMods.Select(m => m.Id).ToList();
            // Asked for either by the tick box or by TAOM, which cannot be served from the vanilla template at all.
            var worldPaths = LaunchSession.ResolvePaths(launchProfile);
            var hadSaveName = !string.IsNullOrWhiteSpace(launchProfile.SaveName);
            if (!attach) autoCreateWorld = WorldCreationRun.Needed(launchProfile, name => SavePreparer.Exists(worldPaths, name),
                isTaom => (isTaom ? "taom_" : "world_") + DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                m => AddLine(LogCategory.Tool, "[ModderLords] " + m));
            if (!hadSaveName && !string.IsNullOrWhiteSpace(launchProfile.SaveName))
            {
                Profile.SaveName = launchProfile.SaveName;
                ProfileStore.Save(Profile);
            }
            var pre = attach ? [] : await Task.Run(() =>
            {
                var paths = LaunchSession.ResolvePaths(launchProfile);
                // This PC's ports say nothing about a server on another machine.
                return Preflight.Run(paths, launchProfile.Server.JoinPortInUse, launchProfile.Server.EnginePort, launchProfile.EnabledMods.Any(),
                    portsOnThisPc: remote is null);
            });
            foreach (var p in pre) AddLine(p.Blocking ? LogCategory.Error : LogCategory.Warning, "[ModderLords] " + p.Message);
            if (pre.Any(p => p.Blocking))
            {
                Status = Loc.T("Not launched: ") + pre.First(p => p.Blocking).Message;
                IsRunning = false;
                return launchProfile;
            }

            if (!attach && !await OfferToMoveServerModuleCopies(launchProfile))
            {
                Status = Loc.T("Not launched.");
                IsRunning = false;
                return launchProfile;
            }

            // An older version picked while the server ran waits for the host's own launch, like another save does.
            var chosenVersion = _restartSave is not null ? null
                : Saves.FirstOrDefault(r => r.Name.Equals(launchProfile.SaveName, StringComparison.OrdinalIgnoreCase))?.ChosenVersion?.Version;
            // A version on a Linux machine is put in place there, by the setup before the server starts.
            if (!attach && chosenVersion is { IsCurrent: false, OnMachine: false } && remote is null)
            {
                Status = Loc.T("Loading the chosen version of the save…");
                try
                {
                    await Task.Run(() => ApplyChosenVersion(LaunchSession.ResolvePaths(launchProfile), launchProfile.SaveName, chosenVersion));
                    ProfileChangeLog.Did(launchProfile.Name, "load an older version of the save", chosenVersion.Label, launchProfile.SaveName);
                }
                catch (Exception ex)
                {
                    AddLine(LogCategory.Error, $"[ModderLords] could not load the chosen version of '{launchProfile.SaveName}': {ex.Message}");
                    Status = Loc.T("Not launched: the chosen version of the save could not be loaded (") + ex.Message + ")";
                    IsRunning = false;
                    return launchProfile;
                }
            }

            if (!attach && !await CheckSaveWarSails(launchProfile))
            {
                Status = Loc.T("Not launched.");
                IsRunning = false;
                return launchProfile;
            }

            if (!attach)
            {
                await DownloadCompatChoicesAsync(launchProfile);
                // Not again after Coop's terms were accepted. A Linux machine's saves are not on this PC to look at.
                if (!eulaAccepted && remote is null && !await ConfirmOlderCompat(launchProfile))
                {
                    Status = Loc.T("Not launched.");
                    IsRunning = false;
                    return launchProfile;
                }
            }

            Status = Loc.T("Preparing…");
            // Watching a running server needs no plan, so nothing on this PC is prepared for it, and what is missing here
            // (the server package, a mod) does not matter. The plan is still made when it can be, for Launch client.
            LaunchSession.Prepared? planned = null;
            if (!attach) planned = await Task.Run(() => LaunchSession.Prepare(launchProfile, allowWorldCreation: autoCreateWorld, experimentalCompat: experimentalCompat));
            else
            {
                try { planned = await Task.Run(() => LaunchSession.Prepare(launchProfile, applySideEffects: false, experimentalCompat: experimentalCompat)); }
                catch (Exception ex) { AddLine(LogCategory.Tool, "[ModderLords] this PC could not launch this server itself, which does not matter for watching it: " + ex.Message); }
                if (Left()) return null;
                // Fresh, as for a launch: settings of an earlier run are not this one's.
                if (launchProfile.SettingsSync) await Task.Run(() => LiveProtocol.Reset(LiveProtocol.LiveDirFor(launchProfile.Name)));
                if (Left()) return null;
            }
            var prepared = planned!;   // null only when attached; every use below that a reconnect reaches allows for it
            if (eulaAccepted) prepared = CoopEula.Accepting(prepared);
            if (planned is not null) _prepared = prepared;
            // Preparing can take long enough for the user to save more edits. Merge observations into
            // the latest saved document instead of overwriting it with the launch snapshot.
            var saved = attach ? null : ProfileStore.Load(launchProfile.Name);
            if (saved is not null)
            {
                ProfileStore.MergeLastVersions(saved, launchProfile);
                ProfileStore.Save(saved);
            }
            if (!attach && Profile.Name == launchProfile.Name) ProfileStore.MergeLastVersions(Profile, launchProfile);
            DriftText = "";

            // Open the log before anything is reported into it. The preparation messages and the plan description
            // (cwd, exe, args, env) are the most useful thing a launch log can hold, and they were being written
            // before this line existed — so they never reached disk at all.
            var logDir = Path.Combine(ProfileStore.RootDir, "logs");
            Directory.CreateDirectory(logDir);
            var rotated = Preflight.RotateLogs(logDir, "launch-*.log", keep: 20);
            // Crash reports are ~540 MB each and land in a folder shared with the retail game, so they are capped
            // rather than cleared. Warnings no longer dump, but a real crash still does, and should.
            var rotatedCrashes = attach ? 0 : Preflight.RotateCrashDirs(ServerPaths.CrashesDir);
            // The engine's error logs sit next to the crash folder and are unbounded: a single assert storm wrote 2.7 GB
            // in one session (2026-09-12). The size cap keeps the newest, so the session being diagnosed survives.
            var rotatedEngineLogs = attach ? 0 : Preflight.RotateLogs(ServerPaths.EngineLogsDir, "rgl_log_errors_*.txt", keep: 6);
            _launchLog = new CappedLogWriter(Path.Combine(logDir, $"launch-{DateTime.Now:yyyyMMdd-HHmmss}.log"));
            _pending.Clear();
            _totalDropped = 0;
            _mapIdentity = new MapIdentityCheck();
            _repeats = new RepeatCollapser();
            _startupNoise = new StartupNoiseFolder();
            if (rotated > 0) AddLine(LogCategory.Tool, $"[ModderLords] removed {rotated} old launch log(s)");
            if (rotatedCrashes > 0) AddLine(LogCategory.Tool, $"[ModderLords] removed {rotatedCrashes} old engine crash report(s)");
            if (rotatedEngineLogs > 0) AddLine(LogCategory.Tool, $"[ModderLords] removed {rotatedEngineLogs} old engine error log(s)");

            // Kept so a crash can repeat them at the bottom. Preparation runs before the engine starts, so its
            // warnings land in the first few lines and the crash lands thousands of lines later - on 2026-09-19 a
            // warning that named the cause exactly sat on line 3 of a 2,687-line log while the failure was on line
            // 2,687. Having said it once, off-screen, is not the same as having told anyone.
            var launchWarnings = new List<string>();
            void Report(string m)
            {
                AddLine(LogCategory.Tool, "[ModderLords] " + m);
                if (m.Contains("WARNING", StringComparison.Ordinal)) launchWarnings.Add(m);
            }
            void ReportPrepared(LaunchSession.Prepared p)
            {
                foreach (var m in p.Messages) Report(m);
                // The command line and folders of a server on this PC; a Linux server's are written to its own launch file.
                if (remote is null)
                    foreach (var l in p.Plan.Describe().Split('\n', StringSplitOptions.RemoveEmptyEntries)) Report(l.TrimEnd());
            }

            // Not for a reconnect: it is what this PC would do, not what the running server did.
            if (!attach) ReportPrepared(prepared);

            if (autoCreateWorld)
            {
                Status = Loc.F("Generating world '{0}'…", launchProfile.SaveName);
                AddLine(LogCategory.Milestone, $"[ModderLords] generating world '{launchProfile.SaveName}' with {profileModuleIds.Count} active mod(s) before starting the server");
                var creationWatch = new ServerSessionWatch();
                try
                {
                    await WorldCreationRun.RunAsync(prepared, launchProfile.SaveName, launchProfile.Server, logDir,
                        m => AddLine(m.Contains("stopped", StringComparison.Ordinal) || m.Contains("instead of", StringComparison.Ordinal)
                            ? LogCategory.Error : LogCategory.Tool, "[ModderLords] " + m),
                        new WorldCreationRun.Hooks
                        {
                            Started = creation =>
                            {
                                _creationEngine = LocalServerHost.Wrap(creation);
                                IsRunning = true;
                                BeginCreationProgress(creation.StartedAt);
                            },
                            Line = line =>
                            {
                                // Everything the creation process says goes to the log and the console, exactly as the run
                                // phase does. Only the worldcreate milestones were kept before, so when creation failed the
                                // engine's own explanation — the one line that says why — had already been thrown away.
                                creationWatch.Observe(line.Text);
                                var c = LogClassifier.Classify(line.Text);
                                _launchLog?.WriteLine($"{line.At:HH:mm:ss.fff} {c.Category,-10} {line.Text}");
                                _pending.Enqueue(new ConsoleLine(line.At.ToString("HH:mm:ss"), c.Category, line.Text));
                                if (CoopEula.IsRefusalLine(line.Text)) _eulaRefused = true;
                                _mapIdentity.ObserveCreation(line.Text);
                                if (line.Text.Contains("worldcreate:", StringComparison.OrdinalIgnoreCase) ||
                                    line.Text.Contains("phase=", StringComparison.OrdinalIgnoreCase))
                                    Application.Current.Dispatcher.BeginInvoke(() => { ObserveCreationLine(line.Text); AddLine(LogCategory.Milestone, "[ModderLords] " + line.Text); });
                            },
                            Finished = FinishCreationProgress,
                        });
                }
                catch (WorldCreationFailedException failed)
                {
                    BeginHistory(prepared, launchProfile, experimentalCompat);
                    EndHistory(LaunchEnd.NeverStarted, failed.ExitCode, failed.Ran);
                    ReportCreation(creationWatch, failed, prepared);
                    throw;
                }
                finally { _creationEngine = null; }
                AddLine(LogCategory.Milestone, $"[ModderLords] world '{launchProfile.SaveName}' saved; starting the server");
                prepared = await Task.Run(() => LaunchSession.Prepare(launchProfile, experimentalCompat: experimentalCompat));
                if (eulaAccepted) prepared = CoopEula.Accepting(prepared);
                _prepared = prepared;
                // The serve phase is a second, independently prepared plan with its own environment. Describing
                // only the creation plan hid a real divergence between the two: the served world loaded the vanilla
                // map while the generated one used TAOM's, and the env that decides it was never written down.
                //
                // Its warnings replace the creation plan's rather than adding to them: this is the plan that will
                // actually serve, so repeating the other one's at the end would attribute the wrong cause.
                launchWarnings.Clear();
                ReportPrepared(prepared);
            }

            // Before the engine can write to it: this is the copy to go back to if the session ruins the world.
            // A Linux server's world lives on that machine, so this PC's copies would not be of it.
            var backupPaths = planned?.Paths!;   // used for a server on this PC only
            var backupSave = launchProfile.SaveName;
            if (remote is null) await Task.Run(() => BackUpSave(backupPaths, backupSave, SaveBackups.Kind.Start, serverRunning: false));

            if (remote is null)
            {
                _engine = CreateServerHost();
                await _engine.StartAsync(prepared.Plan);
            }
            else
            {
                var setUp = prepared;
                var accept = eulaAccepted;
                var restore = chosenVersion is { IsCurrent: false, OnMachine: true } ? chosenVersion : null;
                var linux = new LinuxServerHost(CreateRemoteControl(remote, launchProfile.Name), (_, cancel) => SetUpLinuxServerAsync(remote, launchProfile, setUp, accept, cancel, restore));
                _engine = linux;
                if (attach)
                {
                    Status = Loc.F("Reconnecting to the server on {0}…", remote.Name);
                    var there = await linux.AttachAsync();
                    if (Left()) return null;
                    if (!there)
                    {
                        _engine = null;
                        linux.Dispose();
                        _launchLog?.Dispose(); _launchLog = null;
                        Status = _linkProblem = Loc.F("{0} is not running on {1}.", launchProfile.Name, remote.Name);
                        AddLine(LogCategory.Tool, "[ModderLords] " + Status);
                        IsRunning = false;
                        return launchProfile;
                    }
                }
                else
                {
                    Status = Loc.F("Setting up the server on {0}…", remote.Name);
                    await linux.StartAsync(prepared.Plan);
                }
                AddLine(LogCategory.Milestone, $"[ModderLords] players join {remote.Address}:{launchProfile.Server.JoinPort} (Direct IP in Coop's server list). " +
                    "The server keeps running when you close ModderLords; ModderLords reconnects to it when you open it again.");
                // Mod settings, the Host tab's rules and the ban list reach the machine through a folder on this PC
                // that is kept in step with the one there.
                _liveSync = new RemoteLiveSync(remote, launchProfile.SettingsSync ? LiveProtocol.LiveDirFor(launchProfile.Name) : null,
                    RemoteLayout.For(launchProfile.Name).Live,
                    LocalBansPath(launchProfile) is { } bans ? [(bans, RemoteLayout.For(launchProfile.Name).Bans)] : [],
                    alreadySent: attach,
                    problem: m => OnUi(() => AddLine(LogCategory.Warning, $"[ModderLords] {remote.Name}: mod settings and the ban list could not be synced ({m}); retrying")));
            }
            // A Live Server's machine sends its own reports and logs; sent from here too, each would count twice.
            var machineReports = remote is not null && await Task.Run(() => IsLiveServer(remote, launchProfile.Name));
            if (Left()) return null;
            _machineReports = machineReports;
            if (_engine is LinuxServerHost watched) watched.ConnectionChanged += connected => OnUi(() => { _lost = !connected; RefreshLink(); });
            if (_machineReports) AddLine(LogCategory.Tool, $"[ModderLords] this is a Live Server: {remote!.Name} sends its reports and crash logs itself");
            var reportWatch = _reportWatch = new ServerSessionWatch();
            var startedAt = _engine.StartedAt;
            // Reconnecting to a Linux server is the launch already in the history, not another one.
            if (!attach) BeginHistory(prepared, launchProfile, experimentalCompat);
            _joinRefusalsSent.Clear();
            _updateHintsSaid.Clear();
            RecordRunningSession(planned, launchProfile);
            if (remote is null) StartRunningBackups(backupPaths, backupSave);
            Performance.SessionStarted();
            // CPU and working set, from the host watching the server, so they cost the server nothing and work even
            // when the compat module is not loaded. Its own timer; never the dispatcher.
            _engine.SampleReady += r => OnUi(() => Performance.Apply(r));
            Status = remote is null ? Loc.F("Engine pid {0}, loading…", _engine.ProcessId) : Loc.F("Server on {0}, pid {1}, loading…", remote.Name, _engine.ProcessId);
            // A load that repeats one state forever produces no error and no exit. Say so instead of looking healthy.
            // The quiet period is per profile: a heavy mod can load for hours without anything being wrong.
            var stall = new LoadStallDetector(_engine.StartedAt,
                launchProfile.StallWarningSeconds is { } secs ? TimeSpan.FromSeconds(secs) : null);
            LiveSettings.Log ??= s => Application.Current.Dispatcher.BeginInvoke(() => AddLine(LogCategory.Tool, "[ModderLords] " + s));
            // The live channel is a folder on this PC; for a Linux server, the one _liveSync keeps in step with the machine's.
            LiveSettings.OnLaunched(remote is not null ? (launchProfile.SettingsSync ? LiveProtocol.LiveDirFor(launchProfile.Name) : null)
                : prepared.Plan.ExtraEnvironment.TryGetValue(LiveProtocol.EnvVar, out var liveDir) ? liveDir : null, launchProfile.SettingsSync, launchProfile.Name);
            _engine.LineReceived += line =>
            {
                if (Left()) return;
                reportWatch.Observe(line.Text);
                if (PlayersOnline(line.Text) is { } online) OnUi(() => { _playersOnline = online; RefreshLink(); });
                ObserveHistory(line.Text);
                if (JoinRefusalWatch.ObserveAny(line.Text) is { } refusal)
                    OnUi(() =>
                    {
                        NoteRefused(refusal);
                        SayUpdateModderLords(refusal.Mismatches);
                        SayCodeMissing(refusal, planned?.Selections ?? []);
                        if (refusal.Mismatches.Count > 0 && planned is not null) ReportJoinRefused(refusal.Mismatches, DateTimeOffset.Now - startedAt, prepared);
                    });
                if (CoopEula.IsRefusalLine(line.Text)) _eulaRefused = true;
                if (line.Text.Contains("Applying server time control", StringComparison.Ordinal) || line.Text.Contains(SmokeSignals.ServerEventMarker, StringComparison.Ordinal))
                    OnUi(() => ObserveTime(line.Text));
                // Two load-time bursts from Coop that say nothing about the session become one counted line each
                // (StartupNoiseFolder says which, why, and until when). The launch log still gets every line.
                var noise = _startupNoise.Observe(line.Text);
                foreach (var folded in noise.Summaries)
                {
                    _launchLog?.WriteLine($"{line.At:HH:mm:ss.fff} {LogCategory.Tool,-10} {folded}");
                    _pending.Enqueue(new ConsoleLine(line.At.ToString("HH:mm:ss"), LogCategory.Tool, folded));
                }
                var c = LogClassifier.Classify(line.Text);
                c = AttributeToCommand(c);
                _launchLog?.WriteLine($"{line.At:HH:mm:ss.fff} {c.Category,-10} {line.Text}");
                // Never touch the UI per line: the engine prints thousands during load. Queue and flush on a timer.
                // Bounded: if the engine outruns the flush timer the oldest waiting lines are dropped and
                // counted, rather than the queue growing without limit.
                //
                // The console also collapses a line the server repeats without end -- the launch log above keeps
                // every one, so nothing is lost for diagnosis; this is only about what a person can read.
                if (!noise.Folded && _repeats.Filter(line.Text) is { } shown)
                    _pending.Enqueue(new ConsoleLine(line.At.ToString("HH:mm:ss"), c.Category, shown));
                // Parse here (cheap, off the UI thread) but apply on the flush tick, so a perf line is no more
                // able to touch the UI per line than any other.
                if (c.Category == LogCategory.Perf && PerfLineParser.TryParse(line.Text, line.At) is { } sample)
                    _pendingPerf.Enqueue(sample);
                // A map mismatch has to be said out loud before SERVING makes the run look healthy: the engine will
                // not report it, and the failure it eventually produces is a native crash with no explanation.
                if (_mapIdentity.ObserveServing(line.Text) is { } mismatch)
                    OnUi(() =>
                    {
                        AddLine(LogCategory.Error, "[ModderLords] WRONG MAP: " + mismatch);
                        Status = Loc.T("Wrong map — stop the server");
                    });
                if (c.Category == LogCategory.Milestone && line.Text.Contains("SERVING"))
                    OnUi(() =>
                        (IsServing, Status) = (true, _mapIdentity.ServedOn is { } s && _mapIdentity.CreatedOn is { } b && s != b
                            ? "SERVING on the WRONG MAP — stop the server"
                            : "SERVING, waiting for clients"));
                // LineReceived runs on the stream-reader thread, so this has to hop to the dispatcher like the
                // SERVING line above; AddLine touches an ObservableCollection a CollectionView is bound to. Fires at
                // most once per launch, so BeginInvoke here costs nothing and does not need the batched queue.
                if (stall.Observe(line.Text, line.At) is { } warning)
                    OnUi(() => AddLine(LogCategory.Warning, "[ModderLords] " + warning));
            };
            // After the handler above, which is the first listener: a Linux server keeps the lines it read before anyone
            // listened (a reattach replays its whole log at once) and gives them to the first one.
            _server.Attach(_engine);
            int code;
            try { code = await _engine.Exited; }
            catch (OperationCanceledException) when (Left()) { return null; }
            if (Left()) return null;   // it stopped in the moment it was left
            IsRunning = false;
            IsServing = false;
            EndHistory(_stopRequested || code is 0 or 11 or unchecked((int)0xC000013A) ? LaunchEnd.Stopped   // 11: made a world; the last is Ctrl+C
                : reportWatch.ReachedServing ? LaunchEnd.Crashed : LaunchEnd.NeverStarted, code, DateTimeOffset.Now - startedAt);
            _backupTimer?.Dispose(); _backupTimer = null;
            // The stop writes the save one last time; keep that state too. Skipped when nothing changed, so a server
            // that crashes while loading does not push good copies out.
            if (remote is null) await Task.Run(() => BackUpSave(backupPaths, backupSave, SaveBackups.Kind.Running, serverRunning: false));
            _server.ReportExit(code);
            if (Performance.WriteSessionSummary(launchProfile.Name) is { } summary)
                AddLine(LogCategory.Tool, "[ModderLords] performance summary written to " + summary);
            // A launch that never reached serving still says what was folded.
            foreach (var folded in _startupNoise.Report()) AddLine(LogCategory.Tool, folded);
            // What was collapsed, so a quietened console still ends with the honest totals.
            foreach (var (message, count) in _repeats.Totals.Take(5).Select(kv => (kv.Key, kv.Value)))
                AddLine(LogCategory.Warning, $"[ModderLords] repeated {count:N0} times: {message}");
            // Repeat the preparation warnings at the point of failure. 11 is a deliberate stop (world created), and a
            // clean exit needs no post-mortem; everything else is a crash the user now has to explain, and the
            // explanation is almost always something we already said before the engine started.
            if (code != 0 && code != 11 && launchWarnings.Count > 0)
            {
                AddLine(LogCategory.Warning, $"[ModderLords] {launchWarnings.Count} warning(s) were raised before this launch; the cause is usually among them:");
                foreach (var w in launchWarnings) AddLine(LogCategory.Warning, "[ModderLords]   " + w);
            }
            // A mod that throws while loading ends the engine before anything reaches the console; the engine's own log
            // on this PC names it, which beats any guess from the exit code.
            var loadFailure = remote is null && code != 0 && !_stopRequested && !reportWatch.ReachedServing
                ? ServerLoadFailure.Read(_engine.ProcessId, _engine.StartedAt, prepared.Selections) : null;
            Status = Loc.F("Engine exited with {0}: {1}", code, loadFailure?.Describe() ?? ExitCodeExplainer.Explain(code));
            AddLine(loadFailure is null ? LogCategory.Milestone : LogCategory.Error, "[ModderLords] " + Status);
            if (!_stopRequested && code is not (0 or 11 or unchecked((int)0xC000013A))) SaySinceItWorked();
            if (planned is not null) ReportSession(reportWatch, code, DateTimeOffset.Now - _engine.StartedAt, prepared, loadFailure);
            _launchLog?.Dispose(); _launchLog = null;
            _server.Detach();
            _liveSync?.Dispose(); _liveSync = null;
            _engine.Dispose(); _engine = null; _reportWatch = null;
            _machineReports = false;
            // The machine restarts the server on schedule (restart.sh) and after a crash (its systemd unit), so a stop
            // nobody asked for here is usually followed by a start.
            if (remote is not null && !_stopRequested) _ = FollowRemoteRestartAsync(remote, launchProfile.Name);
        }
        catch (Exception) when (Left()) { return null; }
        catch (Exception ex)
        {
            _creationEngine = null;
            IsRunning = false;
            IsServing = false;
            Status = ex.Message;
            if (attach) _linkProblem = Loc.F("Could not connect: {0}", ex.Message);
            AddLine(LogCategory.Error, "[ModderLords] " + ex);
        }
        LaunchCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        if (_eulaRefused && eulaAccepted)
            // Coop refused a launch that carried its own acceptance switch; asking again would only loop.
            AddLine(LogCategory.Error, "[ModderLords] " + Loc.T("Coop's server still asked for its terms after you accepted them. Run ServerTUI.exe (BannerlordCoopServer.exe before Coop 0.1.9) once from the server folder to accept them there."));
        return launchProfile;
    }

    /// <summary>Set from the engine's output thread when Coop's server stops because its terms have not been accepted.</summary>
    private volatile bool _eulaRefused;

    /// <summary>
    /// Coop's server stopped because its terms have not been accepted: shows the host Coop's own documents in full.
    /// True only when they read both to the end and accepted; declining, or closing the window, accepts nothing.
    /// </summary>
    private bool OfferCoopTerms(Profile launchProfile)
    {
        string root;
        try { root = LaunchSession.ResolvePaths(launchProfile).DedicatedServerRoot; }
        catch (Exception ex) { AddLine(LogCategory.Error, "[ModderLords] " + ex.Message); return false; }
        if (CoopEula.ReadTerms(root) is not { } documents)
        {
            AddLine(LogCategory.Error, "[ModderLords] " + Loc.F("Coop's server needs its terms accepted, but EULA.md or LICENSE.txt could not be read in {0}. Re-download the server package.", root));
            DecisionRecord.Allowed("host.launch.coopTerms", false, "Coop's server needs its terms accepted, but EULA.md or LICENSE.txt is missing from the server package.", ("root", root));
            return false;
        }
        Status = Loc.T("Coop's server is waiting for you to accept its terms");
        var window = new CoopEulaWindow(documents) { Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true)
        {
            AddLine(LogCategory.Warning, "[ModderLords] " + Loc.T("Coop's terms were not accepted, so the server was not started."));
            Status = Loc.T("Not started: Coop's terms were not accepted");
            DecisionRecord.Allowed("host.launch.coopTerms", false, "Coop's terms were not accepted, so the server was not started.", ("root", root));
            return false;
        }
        AddLine(LogCategory.Milestone, "[ModderLords] " + Loc.T("You accepted Coop's terms; starting the server again. Coop records your acceptance itself."));
        DecisionRecord.Allowed("host.launch.coopTerms", true, "The host accepted Coop's terms.", ("root", root));
        return true;
    }

    private bool CanLaunch() => !IsRunning && !_launching;

    /// <summary>Where Coop belongs in a synthesized client list; see <see cref="ServerMatchedClient.CoopInsertIndex"/>.</summary>
    internal static int CoopInsertIndex(IReadOnlyList<ProfileMod> mods, IReadOnlyList<ProfileMod> profile, string coopId)
        => ServerMatchedClient.CoopInsertIndex(mods, profile, coopId);

    internal ClientLaunchSession.Prepared PrepareClientLaunch() =>
        ServerMatchedClient.Prepare(ClientTarget ?? throw new InvalidOperationException("No valid server selection is available."), ClientProfile);

    /// <summary>
    /// Brings this PC's LauncherData.xml in line with the server before the client starts, so the join is not
    /// refused over a mod list. Returns false only when the player cancels the confirmation; anything the sync
    /// cannot fix is reported and we launch anyway, since Coop's own rejection message says more than we could.
    /// </summary>
    /// <summary>
    /// Shows the mod-list diff on demand, including when there is nothing to change — Launch client only opens it
    /// when there are edits, so this is how you check what it would do without launching anything.
    /// </summary>
    [RelayCommand]
    private void MatchServer()
    {
        Main.RefreshPreview();
        if (ClientTarget is not { } target) { Status = Loc.T("Nothing to compare yet: rescan the mods first."); return; }
        EnsureClientModules(target);
        Main.RefreshPreview();
        var path = ClientManifest.DefaultLauncherDataPath();
        var plan = LauncherDataSync.ComputePlan(ClientManifest.From(target.Modules), target.Order, path, Main.InstalledClientSide(), ClientProfile.ClientOfficialModules.ToHashSet(StringComparer.OrdinalIgnoreCase),
            installedVersions: Main.InstalledClientVersions(), clientOptional: target.Modules.ClientOptionalIds);
        var win = new LauncherSyncWindow(plan, path, LauncherDataSync.DefaultBackupRoot(), launching: false) { Owner = Application.Current.MainWindow };
        if (win.ShowDialog() != true) return;
        try
        {
            var result = LauncherDataSync.Apply(plan, path, LauncherDataSync.DefaultBackupRoot());
            Status = result is null
                ? Loc.T("Your mod list already matches the server.")
                : Loc.F("Mod list synced ({0} on, {1} added, {2} off, {3} moved, {4} duplicates removed).", result.Enabled, result.Added, result.Disabled, result.Moved, result.DuplicatesRemoved);
            if (result is not null) AddLine(LogCategory.Tool, $"[ModderLords] mod list synced (backup: {result.BackupPath})");
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    /// <summary>
    /// Installs or updates the client's copy of the shared sync module before we launch, so the player never has to
    /// copy it out of the release zip and it cannot fall behind the launcher's build. Only when the profile actually
    /// uses it, or when an older copy is already there and would otherwise drift.
    /// </summary>
    internal void EnsureClientModule(bool serverRequiresIt = false)
    {
        var gameRoot = ClientLauncher.ResolveGameRoot(ClientProfile);
        var alreadyThere = gameRoot is not null && Directory.Exists(ClientModuleInstaller.TargetDir(gameRoot));
        // The decisive vote is the server's: a joining player has no reason to have ticked Settings sync on their own
        // profile, and without the module their mod list can never match a server that carries it.
        if (!serverRequiresIt && !ClientProfile.SettingsSync && !alreadyThere) return;

        var r = ClientModuleInstaller.Ensure(gameRoot);
        if (ClientModuleInstaller.Export(ClientProfile) is { } exported) AddLine(LogCategory.Tool, "[ModderLords] " + exported);
        switch (r.Outcome)
        {
            case ClientModuleInstaller.InstallOutcome.Installed:
            case ClientModuleInstaller.InstallOutcome.Updated:
                AddLine(LogCategory.Tool, "[ModderLords] " + r.Message);
                break;
            case ClientModuleInstaller.InstallOutcome.Failed:
                AddLine(LogCategory.Error, "[ModderLords] " + r.Message);
                break;
            case ClientModuleInstaller.InstallOutcome.Unavailable when serverRequiresIt || ClientProfile.SettingsSync:
                AddLine(LogCategory.Warning, "[ModderLords] " + r.Message);
                break;
        }
    }

    /// <summary>
    /// Everything the server's list needs on this machine's game: the sync module, and the co-op compat modules the
    /// launcher added after their mods (<see cref="LaunchSession.CompanionModules"/>).
    /// </summary>
    internal void EnsureClientModules(LaunchSession.Prepared target)
    {
        EnsureClientModule(ServerCarriesSyncModule(target));
        foreach (var r in ClientModuleInstaller.EnsureCompanions(target.Selections.Select(s => s.Module.Id), ClientLauncher.ResolveGameRoot(ClientProfile)))
            if (r.Outcome is ClientModuleInstaller.InstallOutcome.Installed or ClientModuleInstaller.InstallOutcome.Updated)
                AddLine(LogCategory.Tool, "[ModderLords] " + r.Message);
            else if (r.Outcome is ClientModuleInstaller.InstallOutcome.Failed or ClientModuleInstaller.InstallOutcome.Unavailable)
                AddLine(LogCategory.Warning, "[ModderLords] " + r.Message);
    }

    /// <summary>Whether the server's own mod list carries the shared sync module, which every client then needs too.</summary>
    internal static bool ServerCarriesSyncModule(LaunchSession.Prepared target) =>
        target.Selections.Any(s => s.Module.Id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase));

    internal bool SyncLauncherData()
    {
        Main.RefreshPreview();
        var path = ClientManifest.DefaultLauncherDataPath();
        if (ClientTarget is not { } target)
        {
            AddLine(LogCategory.Warning, "[ModderLords] Launch client: no valid server plan. Rescan before launching.");
            Status = Loc.T("Launch client: no valid server plan. Rescan before launching.");
            return false;
        }

        // Install before the plan is computed, so a freshly installed module is seen as present rather than missing.
        EnsureClientModules(target);
        Main.RefreshPreview();

        var plan = LauncherDataSync.ComputePlan(ClientManifest.From(target.Modules), target.Order, path, Main.InstalledClientSide(), ClientProfile.ClientOfficialModules.ToHashSet(StringComparer.OrdinalIgnoreCase),
            installedVersions: Main.InstalledClientVersions(), clientOptional: target.Modules.ClientOptionalIds);
        foreach (var b in plan.Blockers) AddLine(LogCategory.Warning, $"[ModderLords] mod list: {b.Id} — {b.Detail}");
        if (!plan.HasChanges)
        {
            AddLine(LogCategory.Tool, "[ModderLords] mod list already matches the server");
            return true;
        }

        var backupRoot = LauncherDataSync.DefaultBackupRoot();
        if (!ClientProfile.AutoSyncLauncherData)
        {
            var win = new LauncherSyncWindow(plan, path, backupRoot) { Owner = Application.Current.MainWindow };
            if (win.ShowDialog() != true)
            {
                Status = Loc.T("Launch client cancelled.");
                return false;
            }
            if (win.DontAskAgain)
            {
                ClientProfile.AutoSyncLauncherData = true;
                var saved = ProfileStore.Load(ClientProfile.Name);
                if (saved is not null) { saved.AutoSyncLauncherData = true; ProfileStore.Save(saved); }
                if (Profile.Name == ClientProfile.Name) Profile.AutoSyncLauncherData = true;
            }
        }

        var result = LauncherDataSync.Apply(plan, path, backupRoot);
        if (result is not null)
        {
            AddLine(LogCategory.Tool, $"[ModderLords] mod list synced: {result.Enabled} enabled, {result.Added} added, {result.Disabled} disabled, {result.Moved} reordered, {result.DuplicatesRemoved} duplicates removed (backup: {result.BackupPath})");
            Status = Loc.F("Mod list synced ({0} on, {1} added, {2} off, {3} moved, {4} duplicates removed).", result.Enabled, result.Added, result.Disabled, result.Moved, result.DuplicatesRemoved);
        }
        return true;
    }

    /// <summary>Picks the folder that also gets a copy of the client ModderLords.Compat module.</summary>
    [RelayCommand]
    private void BrowseCompatExportFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Also export ModderLords.Compat to this folder") };
        if (Directory.Exists(Profile.CompatExportFolder)) dialog.InitialDirectory = Profile.CompatExportFolder;
        if (dialog.ShowDialog() != true) return;
        SetCompatExportFolder(dialog.FolderName);
    }

    [RelayCommand]
    private void ClearCompatExportFolder() => SetCompatExportFolder("");

    private void SetCompatExportFolder(string folder)
    {
        Profile.CompatExportFolder = folder;
        OnPropertyChanged(nameof(Profile));
        ProfileStore.Save(Profile);
        if (ClientModuleInstaller.Export(Profile) is { } exported) AddLine(LogCategory.Tool, "[ModderLords] " + exported);
        Status = folder.Length == 0 ? Loc.T("ModderLords.Compat export turned off.") : Loc.T("ModderLords.Compat is exported to ") + folder;
    }

    // ---- time control ---------------------------------------------------------------------------------

    private readonly ServerTime _time = new();

    /// <summary>The Host tab's line: the speed the server runs at, and who a join pause is waiting for.</summary>
    [ObservableProperty] private string _timeStatus = "";

    private void ObserveTime(string line)
    {
        _time.PauseOnJoin = Profile.PauseOnJoin;
        var before = (_time.Holding, _time.Effective);
        if (_time.Observe(line) is { } command)
        {
            AddLine(LogCategory.Tool, _time.Holding
                ? "[ModderLords] pausing while " + string.Join(", ", _time.Joining) + " joins"
                : "[ModderLords] everyone has joined; resuming " + (_time.Requested ?? ""));
            _ = SendTime(command);
        }
        if (before != (_time.Holding, _time.Effective)) UpdateTimeStatus();
    }

    private void UpdateTimeStatus() => TimeStatus = _time.Effective is not { } now ? ""
        : Loc.T("Server time: ") + now + (_time.Holding ? Loc.T(" (paused while a player joins)") : "");

    private async Task SendTime(string command)
    {
        try { await SendServerCommandAsync(command); }
        catch (Exception ex) { AddLine(LogCategory.Warning, "[ModderLords] could not set server time: " + ex.Message); }
    }

    [RelayCommand(CanExecute = nameof(IsServing))]
    private async Task SetTime(string mode)
    {
        _time.Chosen(mode);
        UpdateTimeStatus();
        await SendTime(ServerTime.Command(mode));
    }

    // ---- scheduled restart ---------------------------------------------------------------------------

    private readonly System.Windows.Threading.DispatcherTimer _restartTimer;
    private DateTime? _restartDueAt;
    private bool _restarting;
    /// <summary>During a scheduled restart: the save that was running, which is hosted again whatever is picked now.</summary>
    internal string? _restartSave;

    /// <summary>The profile as it is launched. What is picked on the Saves tab stays picked there.</summary>
    internal Profile LaunchSnapshot()
    {
        var snapshot = ProfileStore.Snapshot(Profile);
        if (!string.IsNullOrWhiteSpace(_restartSave)) snapshot.SaveName = _restartSave;
        return snapshot;
    }
    private bool _warned10, _warned1;

    partial void OnIsServingChanged(bool value)
    {
        if (!value) TimeStatus = "";
        RefreshLink();
        _warned10 = _warned1 = false;
        if (value) ForgetPreviousServer();
        // How the last update ended is old news once a server starts by any other way.
        if (value && !IsUpdating) UpdateStatus = "";
        // A Linux server's restarts are the machine's own (restart.sh), so they happen while ModderLords is closed too.
        if (value && Profile.AutoRestartHours > 0 && _engine is LinuxServerHost)
        {
            _restartDueAt = null;
            AddLine(LogCategory.Tool, $"[ModderLords] the Linux machine restarts the server every {Profile.AutoRestartHours} h, counted from this start, warning players 10 minutes and 1 minute before");
            return;
        }
        _restartDueAt = value && Profile.AutoRestartHours > 0 ? DateTime.Now.AddHours(Profile.AutoRestartHours) : null;
        if (_restartDueAt is { } due)
            AddLine(LogCategory.Tool, $"[ModderLords] scheduled restart at {due:HH:mm} (every {Profile.AutoRestartHours} h)");
    }

    /// <summary>Says so in the Console and on every player's screen (needs Settings sync, which loads the compat module on clients).</summary>
    private Task WarnRestart(string when, string why = "") =>
        Announce($"The server restarts{(why.Length > 0 ? " " + why : "")} in {when}. The campaign is saved first; rejoin once it is back.");

    private async Task Announce(string text)
    {
        AddLine(LogCategory.Warning, "[ModderLords] " + text);
        try { await SendServerCommandAsync("modderlords.announce - " + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(text)).ToLowerInvariant()); }
        catch (Exception ex) { AddLine(LogCategory.Warning, "[ModderLords] could not warn players in game: " + ex.Message); }
    }

    /// <summary>Every 30 s: warns before a scheduled restart, then stops the server and launches it again.</summary>
    private async Task CheckScheduledRestart()
    {
        if (_restarting || IsUpdating || _restartDueAt is not { } due || !IsServing) return;
        var left = due - DateTime.Now;
        if (left > TimeSpan.Zero)
        {
            if (!_warned10 && left <= TimeSpan.FromMinutes(10)) { _warned10 = true; await WarnRestart("10 minutes"); }
            else if (!_warned1 && left <= TimeSpan.FromMinutes(1)) { _warned1 = true; await WarnRestart("1 minute"); }
            return;
        }
        // Nobody may be there: the world that runs now comes back, not one clicked on the Saves tab since.
        await RestartAsync("scheduled restart", _runningProfile?.SaveName);
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task Stop()
    {
        if ((_creationEngine ?? _engine) is { } process) await StopAsync(process, TimeSpan.FromSeconds(30));
    }

    private async Task StopAsync(IServerHost process, TimeSpan graceful)
    {
        _stopRequested = true;
        ProfileChangeLog.Did(Profile.Name, "stop the server");
        _reportWatch?.Stopping();
        Status = Loc.T("Stopping…");
        await process.StopAsync(graceful);
    }

    // ---- crash and desync reports ----------------------------------------------------------------------

    /// <summary>The host (or a scheduled restart) pressed Stop, so the exit that follows is not a crash.</summary>
    private volatile bool _stopRequested;

    /// <summary>The server runs on a machine that sends its reports itself (a Live Server), so this app does not.</summary>
    private volatile bool _machineReports;

    /// <summary>The running server's report watch, told when Stop is pressed so shutdown noise is not reported.</summary>
    private ServerSessionWatch? _reportWatch;

    /// <summary>
    /// Sends a report, or null when no report server is configured (<see cref="ServerReportClient.Endpoint"/>).
    /// Replaceable so tests never reach the network.
    /// </summary>
    internal Func<ServerReport, Task<ServerReportResult>>? SendServerReport { get; set; } = ServerReportClient.Endpoint is { } endpoint
        ? report => ServerReportClient.SendAsync(ReportHttp, endpoint, report)
        : null;

    private static readonly System.Net.Http.HttpClient ReportHttp = new();

    /// <summary>
    /// After the server's engine exits: sends a crash, failed-start, desync or clean-session report when there is one
    /// and the host has not turned reports off (Server tab). Never waits on the network and never fails the launch; the
    /// console says what was sent, so the host sees it happen. After a crash or failed start the banner asks whether to
    /// send the logs too (<see cref="OfferCrashLogs"/>).
    /// </summary>
    internal Task? ReportSession(ServerSessionWatch watch, int exitCode, TimeSpan ran, LaunchSession.Prepared prepared, ServerLoadFailure? loadFailure = null)
    {
        if (_machineReports || !Main.SendServerReports || SendServerReport is not { } send) return null;
        ServerReport? report;
        try { report = watch.Finish(exitCode, _stopRequested, ran, ReportVersionsFor(prepared), ReportModsFor(prepared), loadFailure?.Failure.ExceptionType); }
        catch (Exception ex) { AddLine(LogCategory.Tool, "[ModderLords] crash report skipped: " + ex.Message); return null; }
        return report is null ? null : SendReport(report, send);
    }

    /// <summary>
    /// A world creation that ended without a world: the engine died before there was a server, so it is reported as a
    /// failed start with the same fields. Not when the launcher stopped it at the time limit or the host pressed Stop,
    /// nor for the setup exits a server's report skips (<see cref="ServerSessionWatch.SetupExitCodes"/>).
    /// </summary>
    internal Task? ReportCreation(ServerSessionWatch watch, WorldCreationFailedException failed, LaunchSession.Prepared prepared) =>
        failed.TimedOut || watch.ReachedServing ? null : ReportSession(watch, failed.ExitCode, failed.Ran, prepared, failed.LoadFailure);

    /// <summary>
    /// The hosted server refused a player because their mods differ (<see cref="JoinRefusalWatch"/>): reports which
    /// mods, once per distinct set of differences and at most <see cref="MaxJoinRefusalReports"/> times a launch, so a
    /// player trying again and again is one report. Null when nothing is sent.
    /// </summary>
    internal Task? ReportJoinRefused(IReadOnlyList<ReportedMismatch> mismatches, TimeSpan serverRan, LaunchSession.Prepared prepared)
    {
        if (_machineReports || !Main.SendServerReports || SendServerReport is not { } send) return null;
        if (_joinRefusalsSent.Count >= MaxJoinRefusalReports || !_joinRefusalsSent.Add(JoinRefusalWatch.Key(mismatches))) return null;
        ServerReport report;
        try { report = JoinRefusalWatch.Report(mismatches, serverRan, ReportVersionsFor(prepared), ReportModsFor(prepared)); }
        catch (Exception ex) { AddLine(LogCategory.Tool, "[ModderLords] refused-join report skipped: " + ex.Message); return null; }
        return SendReport(report, send);
    }

    /// <summary>
    /// A player refused over a module ModderLords installs (<see cref="JoinRefusalWatch.LauncherModules"/>) has a
    /// different ModderLords, or started the game without it: says so in the Console, whatever the report setting, once
    /// per distinct difference a launch.
    /// </summary>
    internal void SayUpdateModderLords(IReadOnlyList<ReportedMismatch> mismatches)
    {
        var ours = JoinRefusalWatch.FromModderLords(mismatches);
        if (ours.Count == 0 || !_updateHintsSaid.Add(JoinRefusalWatch.Key(ours))) return;
        AddLine(LogCategory.Warning, "[ModderLords] " + Loc.F(
            "A player could not join because their {0} differs from the server's. They should update ModderLords to this version ({1}), then start the game from ModderLords (Play or Launch client), which installs it.",
            string.Join(", ", ours.Select(o => JoinRefusalWatch.Describe(o))), OwnVersion()));
    }

    /// <summary>
    /// A player refused although the mod lists match: Coop's words name types, not what to do about them. Says which mod
    /// it is and which setting decides it, once per distinct refusal a launch.
    /// </summary>
    internal void SayCodeMissing(JoinRefusalWatch.Refusal refusal, IReadOnlyList<ModSelection> onServer)
    {
        if (refusal.Mismatches.Count > 0 || refusal.CodeRoots.Count == 0 || !_updateHintsSaid.Add(refusal.Key)) return;
        foreach (var root in refusal.CodeRoots)
        {
            var mod = onServer.FirstOrDefault(s => s.Module.Id.Equals(root, StringComparison.OrdinalIgnoreCase))
                      ?? onServer.FirstOrDefault(s => s.Module.Info.SubModules.Any(d => root.Equals(Path.GetFileNameWithoutExtension(d.DLLName ?? ""), StringComparison.OrdinalIgnoreCase)));
            AddLine(LogCategory.Warning, "[ModderLords] " + (mod is null
                ? Loc.F("A player could not join: their game runs {0} and this server does not. Turn it on for the server too, or have them turn it off.", root)
                : mod.Role == ServerRole.Run
                    ? Loc.F("A player could not join: this server has {0} on, but its code did not register what the player's game expects. Look for errors from {0} further up in the Console, and check that you both have the same version.", mod.Module.Id)
                    : Loc.F("A player could not join: {0} is set to {1}, so this server does not run its code but the player's game does. Set {0} to {2} on the Mods tab and launch again.", mod.Module.Id, RoleLabels.For(mod.Role), RoleLabels.ServerAndClient)));
        }
    }

    // ---- the launch history ------------------------------------------------------------------------

    /// <summary>This launch in the history; the task because reading the mods' files takes a moment and the launch does not wait.</summary>
    private Task<string>? _history;
    private bool _historyServed, _historyOnMap;

    internal void BeginHistory(LaunchSession.Prepared prepared, Profile launched, bool experimentalCompat)
    {
        (_historyServed, _historyOnMap) = (false, false);
        _saidSince = 0;
        var id = Guid.NewGuid().ToString("N");
        var at = DateTime.UtcNow;
        _history = Task.Run(() => LaunchHistory.Begin(HistoryRecord(id, at, prepared, launched, experimentalCompat)));
    }

    internal static LaunchRecord HistoryRecord(string id, DateTime atUtc, LaunchSession.Prepared prepared, Profile launched, bool experimentalCompat)
    {
        var versions = ReportVersionsFor(prepared);
        LaunchedMod Mod(string moduleId, string? version)
        {
            var s = prepared.Selections.Concat(prepared.ClientOptional).FirstOrDefault(x => x.Module.Id.Equals(moduleId, StringComparison.OrdinalIgnoreCase));
            var own = s is null || OfficialModules.IsGameModule(moduleId);   // the game's own modules change only with the game
            return new LaunchedMod(moduleId, version, own ? null : s!.Role.ToString(), own ? null : LaunchHistory.Fingerprint(s!.Module));
        }
        return new LaunchRecord
        {
            Id = id, Kind = LaunchRecord.Server, StartedUtc = atUtc,
            Profile = LaunchHistory.Code(launched.Name),
            Save = string.IsNullOrWhiteSpace(launched.SaveName) ? null : LaunchHistory.Code(launched.SaveName),
            ModderLords = versions.ModderLords, Coop = versions.Coop, BannerlordVersion = versions.Game,
            Mods = ReportModsFor(prepared).Concat(prepared.ClientOptional.Select(s => new ReportedMod(s.Module.Id, s.Module.Version)))
                .DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(m => Mod(m.Id, m.Version)).ToList(),
            Settings = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["Compat guards"] = OnOff(launched.CompatGuards),
                ["Settings sync"] = OnOff(launched.SettingsSync),
                ["Automatic compatibility"] = OnOff(launched.AutomaticCompatibility),
                ["Experimental compatibility"] = OnOff(experimentalCompat),
                ["My order wins"] = OnOff(launched.ManualLoadOrder),
                ["Gameplay settings"] = LaunchHistory.FileCode(prepared.Paths.ModConfigPath),
                ["Mod settings"] = LaunchHistory.FileCode(ProfileStore.SettingsOverridesPath(launched.Name)),
            },
        };
    }

    private static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>The server's lines, on its output thread: up, and the first player on the map.</summary>
    internal void ObserveHistory(string line)
    {
        if (!_historyServed && SmokeSignals.IsServing(line)) { _historyServed = true; UpdateHistory(l => l with { Served = true }); }
        if (!_historyOnMap && SmokeSignals.IsPlayerOnMap(line)) { _historyOnMap = true; UpdateHistory(l => l with { PlayerOnMap = true }); }
    }

    internal void NoteRefused(JoinRefusalWatch.Refusal refusal)
    {
        var over = refusal.Mismatches.Count > 0 ? string.Join("; ", refusal.Mismatches.Select(m => JoinRefusalWatch.Describe(m)))
            : refusal.CodeRoots.Count > 0 ? "the player runs code the server does not: " + string.Join(", ", refusal.CodeRoots)
            : refusal.Reason ?? refusal.Kind;
        AfterHistory(id => LaunchHistory.Refused(id, over));
        SaySinceItWorked();
    }

    /// <summary>Once a launch, in the Console: what is different from the last launch that worked. Nothing when this one did.</summary>
    internal void SaySinceItWorked()
    {
        if (Interlocked.Exchange(ref _saidSince, 1) != 0) return;
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        AfterHistory(_ =>
        {
            if (SinceItWorked.Lines(LaunchRecord.Server) is not { } lines) return;
            ui.BeginInvoke(() => { foreach (var l in SinceItWorked.ForConsole(lines)) AddLine(LogCategory.Warning, l); });
        });
    }
    private int _saidSince;

    internal void EndHistory(string end, int exitCode, TimeSpan ran) =>
        UpdateHistory(l => l with { End = end, ExitCode = exitCode, Seconds = (int)ran.TotalSeconds });

    private void UpdateHistory(Func<LaunchRecord, LaunchRecord> change) => AfterHistory(id => LaunchHistory.Update(id, change));

    /// <summary>In order, off the UI thread, each once the one before is written.</summary>
    private void AfterHistory(Action<string> then)
    {
        lock (_historyGate)
            _history = _history?.ContinueWith(t => { then(t.Result); return t.Result; }, TaskContinuationOptions.OnlyOnRanToCompletion);
    }
    private readonly object _historyGate = new();

    /// <summary>Tests only: everything written so far.</summary>
    internal Task HistoryWritten => _history ?? Task.CompletedTask;

    private static string OwnVersion() =>
        typeof(HostViewModel).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "?";

    private readonly HashSet<string> _updateHintsSaid = new(StringComparer.Ordinal);

    /// <summary>Refused joins reported per launch at most; the differences are already in the first few.</summary>
    internal const int MaxJoinRefusalReports = 5;
    private readonly HashSet<string> _joinRefusalsSent = new(StringComparer.Ordinal);

    /// <summary>
    /// Sends a report in the background and says in the Console what was sent; after a crash, failed start or game
    /// crash the banner asks about the logs. Also used by Launch client's game watch (<see cref="MainViewModel"/>).
    /// Null when reports are off or nowhere to go.
    /// </summary>
    internal Task? SendReport(ServerReport report, Func<ServerReport, Task<ServerReportResult>>? send = null)
    {
        send ??= Main.SendServerReports ? SendServerReport : null;
        if (send is null) return null;
        var what = report.Kind switch
        {
            ServerReport.Crash => Loc.T("crash"), ServerReport.Desync => Loc.T("desync"), ServerReport.Clean => Loc.T("clean session"),
            ServerReport.GameCrash => Loc.T("game crash"), ServerReport.JoinRefused => Loc.T("refused join"), _ => Loc.T("failed start"),
        };
        // Called on the UI thread; the outcome goes back there (the Console and the banner).
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        return Task.Run(async () =>
        {
            ServerReportResult result;
            try { result = await send(report); }
            catch (Exception ex) { result = new ServerReportResult(false, ex.Message); }
            var text = !result.Sent ? Loc.F("The {0} report was not sent: {1}", what, result.Message)
                : report.Kind switch
                {
                    ServerReport.Clean => Loc.T("Counted this clean session, so crashes can be counted as rates: the mod list and versions and how long it ran; nothing personal. Turn reports off on the Server tab."),
                    ServerReport.JoinRefused => Loc.F("A player could not join because their mods differ ({0}). Sent an anonymous report of which mods and versions differed, with the server's mod list; nothing about the player. Turn reports off on the Server tab.",
                        string.Join(", ", report.Mismatches?.Select(m => m.Id) ?? [])),
                    _ => Loc.F("Sent an anonymous {0} report: the mod list and versions, and the error's type and methods; nothing personal. Turn reports off on the Server tab.", what),
                };
            void Show()
            {
                AddLine(LogCategory.Tool, "[ModderLords] " + text);
                if (result.Sent && report.CanTakeLogs && result.Id is { } id) OfferCrashLogs(id, what);
            }
            dispatcher.BeginInvoke(Show);
        });
    }

    // ---- the logs for a crash, on request ----------------------------------------------------------------

    /// <summary>The banner's question while it waits for an answer; empty when there is nothing to ask.</summary>
    [ObservableProperty] private string _crashLogsOffer = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCrashLogsCommand))]
    private bool _sendingCrashLogs;

    /// <summary>The worker's id for the crash the banner asks about; the logs go to it and nowhere else.</summary>
    private string? _crashLogsReportId;

    /// <summary>Uploads the logs for a report id. Replaceable so tests never build a bundle or reach the network.</summary>
    internal Func<string, Task<BundleUploadResult>>? UploadCrashLogs { get; set; }

    public bool HasCrashLogsOffer => CrashLogsOffer.Length > 0;
    partial void OnCrashLogsOfferChanged(string value) => OnPropertyChanged(nameof(HasCrashLogsOffer));

    /// <summary>Asks, once per report, whether to send the logs too. Nothing is sent until the host says Yes.</summary>
    internal void OfferCrashLogs(string reportId, string what)
    {
        _crashLogsReportId = reportId;
        CrashLogsOffer = Loc.F("The {0} report was sent. Send the logs for this {0} too? They are the I have a problem ZIP, redacted the same way, without any save. Only the ModderLords maintainer can read them, and they are deleted after 30 days.", what);
    }

    [RelayCommand(CanExecute = nameof(CanSendCrashLogs))]
    private async Task SendCrashLogs()
    {
        if (_crashLogsReportId is not { } id) return;
        SendingCrashLogs = true;
        try
        {
            AddLine(LogCategory.Tool, "[ModderLords] " + Loc.T("Sending the logs for this crash…"));
            BundleUploadResult result;
            try { result = await (UploadCrashLogs ?? (reportId => SupportUpload.SendAsync(SupportReportService.Capture(Main), reportId)))(id); }
            catch (Exception ex) { result = new BundleUploadResult(false, ex.Message); }
            if (result.Sent)
            {
                AddLine(LogCategory.Tool, "[ModderLords] " + Loc.F("Sent the logs for this crash (id {0}). Quote the id if you open an issue about it.", result.Id ?? id));
                _crashLogsReportId = null;
                CrashLogsOffer = "";
            }
            else AddLine(LogCategory.Warning, "[ModderLords] " + Loc.F("The logs were not sent: {0}", result.Message));
        }
        finally { SendingCrashLogs = false; }
    }

    private bool CanSendCrashLogs() => !SendingCrashLogs;

    [RelayCommand]
    private void DeclineCrashLogs()
    {
        _crashLogsReportId = null;
        CrashLogsOffer = "";
    }

    /// <summary>ModderLords' version, and the Coop and game versions of the server package that ran.</summary>
    private static ReportVersions ReportVersionsFor(LaunchSession.Prepared prepared) => LinuxServerSetup.RunInfoFor(prepared).Versions;

    /// <summary>The modules the server ran, in load order, with the version of the copy that was chosen.</summary>
    internal static IEnumerable<ReportedMod> ReportModsFor(LaunchSession.Prepared prepared) => LinuxServerSetup.RunInfoFor(prepared).Mods;

    /// <summary>Sends one command to the running server, echoed in the Console like a typed one (the smoke test uses it).</summary>
    internal async Task SendServerCommandAsync(string command)
    {
        await _server.SendCommandAsync(command);
        AddLine(LogCategory.Command, "> " + command);
    }

    [RelayCommand]
    private async Task SendCommand()
    {
        if (_engine is null || string.IsNullOrWhiteSpace(CommandText)) return;
        var sent = CommandText.Trim();
        try
        {
            await _engine.SendCommandAsync(sent);
            _lastCommand = sent;
            _repliesSeen = 0;
            _replyWindowEnds = DateTime.Now + ReplyWindow;
            AddLine(LogCategory.Command, "> " + sent);
            CommandText = "";
            CommandStatus = Loc.F("Sent \u201c{0}\u201d \u2014 waiting for the server\u2026", sent);
            // Report what came back, so a command that the engine silently ignores is visibly different from one
            // that answered. The engine does not acknowledge commands, so silence is a real and common outcome.
            await Task.Delay(ReplyWindow);
            CommandStatus = _repliesSeen > 0
                ? Loc.F("\u201c{0}\u201d \u2014 {1} line(s) back from the server", _lastCommand, _repliesSeen)
                : Loc.F("\u201c{0}\u201d \u2014 sent, but the server said nothing (many commands answer in the game log, not here)", _lastCommand);
        }
        catch (Exception ex)
        {
            AddLine(LogCategory.Error, "[ModderLords] " + ex.Message);
            CommandStatus = Loc.F("\u201c{0}\u201d could not be sent: {1}", sent, ex.Message);
        }
    }

    /// <summary>
    /// Re-tags a line as CommandReply when it lands inside the window opened by the last command sent. Errors,
    /// warnings and milestones keep their own category: those matter more than what prompted them.
    /// </summary>
    private ClassifiedLine AttributeToCommand(ClassifiedLine c)
    {
        if (DateTime.Now > _replyWindowEnds) return c;
        if (c.Category is LogCategory.Error or LogCategory.Warning or LogCategory.Milestone or LogCategory.Probe) return c;
        _repliesSeen++;
        return c with { Category = LogCategory.CommandReply };
    }

    partial void OnIsRunningChanged(bool value)
    {
        if (!value)
        {
            _runningPrepared = null;
            _runningInfo = null;
            _runningProfile = null;
            LiveSettings.OnStopped();
            Main.RefreshPreview();
        }
        RefreshLink();
        LaunchCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    // ---- console -------------------------------------------------------------------------------------

    internal void AddLine(LogCategory c, string text)
    {
        // The launcher's own lines are the ones a bug report needs most — the plan, the env, the worldcreate
        // phases — and they used to exist only in this window. Write them to the launch log too; AddLine is
        // low-volume (the engine's thousands of lines go through LineReceived), so this costs nothing.
        var at = DateTime.Now;
        _launchLog?.WriteLine($"{at:HH:mm:ss.fff} {c,-10} {text}");
        Console.Add(new ConsoleLine(at.ToString("HH:mm:ss"), c, text));
        ConsoleFlushed?.Invoke();
    }

    private void FlushConsole()
    {
        DrainPerf();
        // The launch log buffers rather than flushing per line; push it to disk on every tick. This has to happen
        // before the early return below: a creation-only phase produces launcher lines and no queued engine lines,
        // so a flush gated on _pending left the file at zero bytes for the whole run.
        _launchLog?.Flush();
        if (_pending.IsEmpty) return;
        // No DeferRefresh here: a ListCollectionView throws if its source changes while a refresh is deferred.
        var n = 0;
        while (n < 1500 && _pending.TryDequeue(out var l)) { Console.Add(l); n++; }
        // The counter has to move as lines arrive, not only when a filter is touched: "showing 12 of 48,003" is how
        // a filtered console is told apart from a stopped one, and that distinction is needed while output is flowing.
        if (n > 0) RefreshConsoleCounts();

        // Tell the user when output is being discarded; a console that silently skips lines is worse
        // than one that admits it. Reported once per tick, only when something was actually dropped.
        var dropped = _pending.TakeDropped();
        if (dropped > 0)
        {
            _totalDropped += dropped;
            Console.Add(new ConsoleLine(DateTime.Now.ToString("HH:mm:ss"), LogCategory.Warning,
                $"[ModderLords] console overloaded: dropped {dropped:N0} lines ({_totalDropped:N0} total). " +
                "The engine is printing faster than this window can show. If a Trace switch is on under the Server tab, turn it off."));
        }

        // Engine chatter is the bulk of the output; drop it first so module-load, probe, server and error lines survive a whole campaign load.
        if (Console.Count > 60000) Console.TrimTo(50000, l => l.Category is LogCategory.Engine);
        ConsoleFlushed?.Invoke();
    }

    /// <summary>
    /// Applies whatever perf samples arrived since the last tick. At one line per ten seconds this is almost always
    /// nothing; it rides the console timer so there is no second timer and no per-line UI work.
    /// </summary>
    private void DrainPerf()
    {
        while (_pendingPerf.TryDequeue(out var sample)) Performance.Apply(sample);
        _pendingPerf.TakeDropped();
        // Keep a summary on disk even if the session ends badly; every five minutes is cheap and loses little.
        if (IsRunning && DateTime.Now - _lastPerfSave > TimeSpan.FromMinutes(5))
        {
            _lastPerfSave = DateTime.Now;
            Performance.WriteSessionSummary(ClientProfile.Name);
        }
    }

    private bool FilterLine(object o)
    {
        if (o is not ConsoleLine l) return false;
        // Console I/O is deliberately checked before ErrorsOnly: when you are driving the server by hand you want
        // your own commands and their replies visible even while filtered down to errors.
        if (l.Category is LogCategory.Command or LogCategory.CommandReply) return ShowConsoleIo && MatchesFilter(l);
        if (l.Category is LogCategory.Perf) return ShowPerf && MatchesFilter(l);
        // Checked before ErrorsOnly so the two compose: our own warnings and advice are not all Errors or Milestones,
        // and the whole point of this one is to surface the Tool lines that neither of those catches.
        if (OurMessagesOnly && !IsOurs(l)) return false;
        if (ErrorsOnly && l.Category is not (LogCategory.Error or LogCategory.Milestone)) return false;
        var visible = l.Category switch
        {
            LogCategory.Engine => ShowEngine,
            LogCategory.ModuleLoad => ShowModuleLoad,
            LogCategory.Server => ShowServer,
            LogCategory.Coop => ShowCoop,
            LogCategory.Warning => ShowWarnings,
            LogCategory.Probe => ShowProbes,
            _ => true,
        };
        if (!visible) return false;
        return MatchesFilter(l);
    }

    /// <summary>
    /// A line the launcher wrote rather than the engine. Every one of ours carries a bracketed prefix - the
    /// launcher's own "[ModderLords]" and the two game modules' "[ModderLords.Compat]" / "[ModderLords.Hook]" - so
    /// one prefix test covers all of them, and an engine line that merely mentions us in passing does not qualify.
    /// </summary>
    private static bool IsOurs(ConsoleLine l) =>
        l.Text.TrimStart().StartsWith("[ModderLords", StringComparison.Ordinal);

    /// <summary>The Find box, applied on its own so every category path uses the same rule.</summary>
    private bool MatchesFilter(ConsoleLine l) =>
        string.IsNullOrEmpty(ConsoleFilter) || l.Text.Contains(ConsoleFilter, StringComparison.OrdinalIgnoreCase);

    partial void OnShowEngineChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnShowModuleLoadChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnShowServerChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnShowCoopChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnShowWarningsChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnShowProbesChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnShowConsoleIoChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnShowPerfChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnErrorsOnlyChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }
    partial void OnOurMessagesOnlyChanged(bool value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }

    /// <summary>
    /// "showing 12 of 48,003", or a plain count when nothing is filtered. A console that is hiding everything
    /// arriving looks exactly like a console that has stopped, and twice in one session a healthy server was read
    /// as hung because of it - once with ErrorsOnly and a Find term stacked, while the engine was printing a hundred
    /// Server lines a minute behind them. The counter is the only thing that tells those two states apart.
    /// </summary>
    public string ConsoleCounts
    {
        get
        {
            var total = Console.Count;
            var shown = ConsoleView.Cast<ConsoleLine>().Count();
            return shown == total ? $"{total:N0} line(s)" : $"showing {shown:N0} of {total:N0} — filters are hiding {total - shown:N0}";
        }
    }

    /// <summary>Recomputed from the same places that refresh the view, plus each drain, so it cannot go stale.</summary>
    private void RefreshConsoleCounts() => OnPropertyChanged(nameof(ConsoleCounts));
    partial void OnConsoleFilterChanged(string value) { ConsoleView.Refresh(); RefreshConsoleCounts(); }

    /// <summary>
    /// Everything the console is currently showing, as text, on the clipboard. The filters decide what that is, so
    /// "ModderLords only" plus this is the whole report in two clicks. Copying the SELECTION is on the list itself
    /// (Ctrl+C and the right-click menu); this is the no-selection path, which is the common one.
    /// </summary>
    [RelayCommand]
    private void CopyShown()
    {
        var text = string.Join(Environment.NewLine, ConsoleView.Cast<ConsoleLine>().Select(Format));
        if (text.Length == 0) { CommandStatus = Loc.T("Nothing to copy: the console is empty or fully filtered out."); return; }
        if (TrySetClipboard(text))
            CommandStatus = Loc.F("Copied {0} shown line(s) to the clipboard.", ConsoleView.Cast<ConsoleLine>().Count());
    }

    /// <summary>The same shape the launch log uses on disk, so a pasted excerpt and the file read alike.</summary>
    public static string Format(ConsoleLine l) => $"{l.Time} {l.Category,-10} {l.Text}";

    /// <summary>
    /// The clipboard belongs to the whole desktop and any app can be holding it open, in which case WPF throws a
    /// COMException. That is a "try again" for the user, never a reason to take the launcher down mid-session.
    /// </summary>
    public bool TrySetClipboard(string text)
    {
        try { System.Windows.Clipboard.SetText(text); return true; }
        catch (Exception ex)
        {
            CommandStatus = Loc.T("Could not write to the clipboard (another app may be holding it): ") + ex.Message;
            return false;
        }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        var d = Path.Combine(ProfileStore.RootDir, "logs");
        Directory.CreateDirectory(d);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(d) { UseShellExecute = true });
    }

    /// <summary>Make the active buffered launch log visible to a support snapshot before it is copied.</summary>
    internal void FlushSupportLogs() => _launchLog?.Flush();

    /// <summary>
    /// Stops whatever Stop would, a world being created included, before the window closes. Done at once when the
    /// server has already exited or has not started yet.
    /// </summary>
    public async Task OnClosingAsync()
    {
        if ((_creationEngine ?? _engine) is { IsRunning: true } process) await StopAsync(process, TimeSpan.FromSeconds(20));
    }

    /// <summary>The running server is on a Linux machine, so closing ModderLords leaves it running.</summary>
    public bool ServerKeepsRunning => _engine is LinuxServerHost { IsRunning: true };

    /// <summary>Stops watching a Linux server without stopping it, for closing ModderLords (<see cref="ServerKeepsRunning"/>).</summary>
    public void LeaveServerRunning()
    {
        if (_engine is not LinuxServerHost linux) return;
        _launchLog?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {LogCategory.Tool,-10} [ModderLords] ModderLords closed; the server keeps running on the Linux machine");
        _launchLog?.Flush();
        _liveSync?.Dispose(); _liveSync = null;
        linux.Dispose();
    }

    /// <summary>Keeps the live settings folder and the ban list in step with a Linux server's while it runs.</summary>
    private RemoteLiveSync? _liveSync;

    /// <summary>The ban list on this PC (the Characters tab's), sent to a Linux server.</summary>
    private static string? LocalBansPath(Profile profile)
    {
        try { return new ModderLords.Coop.Admin.BanStore(LaunchSession.ResolvePaths(profile).DataDir).Path; }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// A Linux server stopped while this PC watched it and nobody pressed Stop here: a scheduled restart on the
    /// machine does that, and so does a crash, which the machine starts it again after. Reconnects once it is running
    /// again, for up to five minutes.
    /// </summary>
    private async Task FollowRemoteRestartAsync(RemoteHost host, string profileName)
    {
        AddLine(LogCategory.Tool, $"[ModderLords] the server on {host.Name} stopped; the machine starts it again after a crash or for a scheduled restart, and ModderLords reconnects once it is back");
        var look = ++_look;
        _waitingFor = host.Name;
        RefreshLink();
        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            if (look != _look) return;
            bool active;
            try { active = (await Task.Run(() => ReadServers(host))).Any(s => s.Running && s.Slug == RemoteHosts.Slug(profileName)); }
            catch (Exception) { continue; }
            if (look != _look) return;
            if (!active) continue;
            AddLine(LogCategory.Milestone, $"[ModderLords] the server on {host.Name} is running again; reconnecting");
            await LaunchFlow(newWorld: false, attach: true);
            return;
        }
        _waitingFor = null;
        _linkProblem = Loc.F("{0} is not running on {1}.", profileName, host.Name);
        RefreshLink();
    }

    // ---- compat files --------------------------------------------------------------------------------------

    /// <summary>A row per module of ModderLords' own that this profile's server runs; see <see cref="CompatChoice"/>.</summary>
    public ObservableCollection<CompatChoice> CompatChoices { get; } = new();

    /// <summary>
    /// ModderLords.Compat always; a mod's co-op compat module when the mod is ticked, or the profile has a version of it
    /// chosen. Called when a profile opens, when the Server tab is shown and when a newer list of releases came in.
    /// </summary>
    internal void RefreshCompatChoices()
    {
        var index = CompatReleases.Current;
        var ticked = Main.Mods.Where(r => r.Enabled).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var companions = LaunchSession.CompanionModules.Where(c => ticked.Contains(c.Key) || Profile.CompatVersionOf(c.Value) is not null).Select(c => c.Value);
        CompatChoices.Clear();
        foreach (var id in companions.Prepend(LaunchSession.SyncModuleId))
            CompatChoices.Add(new CompatChoice(Profile, id, index, () => { Main.IsDirty = true; InvalidatePreview(); }));
    }

    /// <summary>Downloads the versions the profile chose, and says in the Console what it got or could not get.</summary>
    private async Task DownloadCompatChoicesAsync(Profile launchProfile)
    {
        if (launchProfile.CompatVersions is null) return;
        Status = Loc.T("Getting the compat files…");
        foreach (var m in await Task.Run(() => CompatReleaseStore.DownloadChosenAsync(launchProfile, CompatHttp, refresh: true)))
            AddLine(m.StartsWith("WARNING", StringComparison.Ordinal) ? LogCategory.Warning : LogCategory.Tool, "[ModderLords] " + m);
        RefreshCompatChoices();
    }

    internal static readonly System.Net.Http.HttpClient CompatHttp = new() { Timeout = TimeSpan.FromMinutes(1) };

    /// <summary>
    /// Asks before hosting another save than this profile hosted last (<see cref="DifferentSaveCheck"/>). True to go on.
    /// A restart is not asked (nobody may be there); it goes on, and the Console has the warning.
    /// </summary>
    /// <param name="savesDir">Where the saves are; the server's own folder when null. Tests use one of their own.</param>
    internal async Task<bool> ConfirmDifferentSave(Profile launchProfile, string? savesDir = null)
    {
        var last = await Task.Run(() =>
        {
            string dir;
            try { dir = savesDir ?? LaunchSession.ResolvePaths(launchProfile).SavesDir; }
            catch (Exception) { return null; }   // Preflight says what is wrong with the server folder.
            return DifferentSaveCheck.Find(LaunchHistory.Load(), launchProfile.Name, launchProfile.SaveName, DifferentSaveCheck.SavesIn(dir));
        });
        if (last is null) return true;
        var save = launchProfile.SaveName.Trim();
        AddLine(LogCategory.Warning, $"[ModderLords] this launch hosts the save '{save}'; last time this profile hosted '{last.Save}'");
        var go = _restarting || AskDifferentSave(
            Loc.F("This launch hosts another save than last time.\n\nLast time: {0}\n(server started {1})\n\nThis launch: {2}\n\nPlayers get the characters they have in the save you host. The other save is not changed. To host it again, press Cancel and pick it on the Saves tab.\n\nHost '{2}'?",
                last.Save, last.StartedUtc.ToLocalTime().ToString("g"), save));
        DecisionRecord.Record("host.launch.differentSave", _restarting ? "warned" : go ? "allowed" : "refused",
            _restarting ? "A restart hosts another save than last time; it does not ask." : go ? "The host chose to host another save than last time." : "The host cancelled: it was another save than last time.",
            ("save", save), ("lastSave", last.Save));
        return go;
    }

    /// <summary>Shows the question; true is OK. Replaceable so tests need no window.</summary>
    internal Func<string, bool> AskDifferentSave { get; set; } = text =>
        MessageBox.Show(text, Loc.T("Another save than last time"), MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    /// <summary>
    /// Asks before a world is loaded with older compat files than it was last saved with. True to go on. A scheduled
    /// restart is not asked (nobody may be there); it goes on, and the Console has the warning.
    /// </summary>
    private async Task<bool> ConfirmOlderCompat(Profile launchProfile)
    {
        if (string.IsNullOrWhiteSpace(launchProfile.SaveName)) return true;
        var older = await Task.Run(() =>
        {
            var path = SavePreparer.SavePath(LaunchSession.ResolvePaths(launchProfile), launchProfile.SaveName);
            return LaunchSession.OlderThanSave(launchProfile, File.Exists(path) ? SaveHeaderReader.TryRead(path, out _) : null);
        });
        if (older.Count == 0) return true;
        var list = string.Join("\n", older.Select(o => Loc.F("  {0}: the save has {1}, this launch uses {2}", o.Module, o.Save, o.Launch)));
        AddLine(LogCategory.Warning, $"[ModderLords] the save '{launchProfile.SaveName}' was last played with newer compat files: "
            + string.Join(", ", older.Select(o => $"{o.Module} {o.Save} (this launch uses {o.Launch})")));
        if (_restarting) return true;
        return MessageBox.Show(
            Loc.F("The save '{0}' was last played with newer compat files than this launch uses:\n\n{1}\n\nThey keep data in the world, and an older version may not read it. You can choose the version under Compat files on the Server tab.\n\nLaunch anyway?", launchProfile.SaveName, list),
            Loc.T("Compat files"), MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    // ---- where the server runs ---------------------------------------------------------------------------

    /// <summary>One choice under Run this profile's server on: <see cref="Value"/> is "" for this PC, or a Linux machine's name.</summary>
    public sealed record ServerLocation(string Label, string Value);

    public ObservableCollection<ServerLocation> ServerLocations { get; } = new();

    /// <summary>The profile's choice (<see cref="ServerSettings.RemoteHost"/>); saved with the profile, like the Server tab.</summary>
    public string ServerLocationValue
    {
        // Nothing while the list is rebuilt: a box that kept its value through that would show none (RefreshServerLocations).
        get => _refreshingLocations ? null! : Profile.Server.RemoteHost ?? "";
        set
        {
            // Emptying the list makes the box report "nothing chosen", which is not the host picking This PC.
            if (_refreshingLocations) return;
            var (before, wasDirty) = (Profile.Server.RemoteHost, Main.IsDirty);
            if (SetServerLocation(value)) _ = CheckPickedMachine(before, wasDirty);
        }
    }

    /// <summary>Changes the profile's choice without asking anything. False when it already was that.</summary>
    private bool SetServerLocation(string? value)
    {
        var next = string.IsNullOrEmpty(value) ? null : value;
        if (next == Profile.Server.RemoteHost) return false;
        Profile.Server.RemoteHost = next;
        // What was last said is about the machine picked before.
        if (!IsRunning) { _look++; _lookingAt = _waitingFor = null; _linkProblem = ""; }
        Main.IsDirty = true;
        RaiseServerLocation();
        // The saves' versions are this PC's or the machine's, by where the server runs.
        try { RefreshSaves(LaunchSession.ResolvePaths(Profile)); }
        catch (Exception ex) { AddLine(LogCategory.Tool, "[ModderLords] could not list the saves: " + ex.Message); }
        return true;
    }

    /// <summary>The profile's server runs on a Linux machine: the Server tab hides what only a Windows server has.</summary>
    public bool IsRemote => !string.IsNullOrEmpty(Profile.Server.RemoteHost);

    /// <summary>
    /// Show Run this profile's server on: only once "Are you Cool?" is ticked on the Thank you tab, or when the profile already
    /// runs on a Linux server (so it can be switched back to This PC).
    /// </summary>
    public bool ShowServerLocation
    {
        get
        {
            var show = Main.AreYouCool || IsRemote;
            DecisionRecord.OptIn("host.serverLocation", show,
                show ? IsRemote ? "This profile's server runs on a Linux machine." : "\"Are you Cool?\" is ticked on the Thank you tab."
                     : "Linux servers are shown once \"Are you Cool?\" is ticked on the Thank you tab.",
                ("areYouCool", Main.AreYouCool), ("remote", IsRemote));
            return show;
        }
    }

    /// <summary>
    /// Where players join this profile's server with Direct IP ("address:port"), for share codes: known for a server on
    /// a Linux machine. Null for a server on this PC, whose players find it on Steam (and whose public address this PC
    /// does not know).
    /// </summary>
    public string? ServerAddressForPlayers =>
        Profile.Server.RemoteHost is { Length: > 0 } name && RemoteHosts.Find(name) is { } host && host.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            ? ModListFile.FormatServerAddress(host.Address, Profile.Server.JoinPort)
            : null;

    /// <summary>The Host tab's note for a Linux server: where players join and what closing ModderLords does.</summary>
    public string RemoteNote
    {
        get
        {
            if (Profile.Server.RemoteHost is not { Length: > 0 } name) return "";
            if (RemoteHosts.Find(name) is not { } host || !host.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return Loc.F("The Linux machine {0} is not in this PC's list. Add it again, or pick This PC.", name);
            return Loc.F("Players join {0}:{1} with Direct IP in Coop's server list; there is no Steam listing for a Linux server. The first launch sets the machine up, and later launches send only what changed. The server keeps running when you close ModderLords, and ModderLords reconnects to it when you open it again. Scheduled restarts and save backups are done by the machine, so they happen while ModderLords is closed too; the Saves tab lists the backups there.",
                host.Address, Profile.Server.JoinPort);
        }
    }

    /// <summary>Whose setting it is: the open profile's, not that of a server which is already running somewhere.</summary>
    public string ServerLocationNote => Loc.F("For the open profile, {0}: where its server runs from the next launch. It does not connect to another server. Saved with the profile (Save, or Launch); it cannot change while the server is running.", Profile.Name);

    internal void RaiseServerLocation()
    {
        OnPropertyChanged(nameof(ServerLocationNote));
        OnPropertyChanged(nameof(ShowYourServers));
        OnPropertyChanged(nameof(ServerLocationValue));
        OnPropertyChanged(nameof(IsRemote));
        OnPropertyChanged(nameof(RemoteNote));
        OnPropertyChanged(nameof(ShowServerLocation));
        RefreshLink();
    }

    /// <summary>This PC, then every Linux machine added on this PC (and the profile's, if it was removed since).</summary>
    internal void RefreshServerLocations()
    {
        _refreshingLocations = true;
        OnPropertyChanged(nameof(ServerLocationValue));
        try { FillServerLocations(); }
        finally { _refreshingLocations = false; }
        RaiseServerLocation();
    }

    private bool _refreshingLocations;

    private void FillServerLocations()
    {
        ServerLocations.Clear();
        ServerLocations.Add(new ServerLocation(Loc.T("This PC"), ""));
        foreach (var h in RemoteHosts.All())
            ServerLocations.Add(new ServerLocation(Loc.F("Linux server: {0} ({1})", h.Name, h.Describe()), h.Name));
        if (Profile.Server.RemoteHost is { Length: > 0 } chosen && !ServerLocations.Any(l => l.Value.Equals(chosen, StringComparison.OrdinalIgnoreCase)))
            ServerLocations.Add(new ServerLocation(Loc.F("Linux server: {0} (not on this PC)", chosen), chosen));
    }

    [RelayCommand]
    private void AddLinuxServer()
    {
        var window = new AddLinuxServerWindow { Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true || window.Added is not { } host) return;
        RefreshServerLocations();
        _machines.Remove(host.Name);   // one added again may be at another address
        _ = RefreshServers();
        if (!IsRunning) ServerLocationValue = host.Name;
        AddLine(LogCategory.Tool, $"[ModderLords] added the Linux machine {host.Name} ({host.Describe()})");
    }

    /// <summary>The Linux machine a profile's server runs on, or null for this PC. Throws when it names one this PC does not know.</summary>
    private static RemoteHost? RemoteHostOf(Profile profile)
    {
        if (profile.Server.RemoteHost is not { Length: > 0 } name) return null;
        return RemoteHosts.Find(name) is { } host && host.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            ? host
            : throw new InvalidOperationException(Loc.F("Not launched: the Linux machine {0} is not in this PC's list. Add it again on the Host tab, or pick This PC.", name));
    }

    /// <summary>False also when it cannot be told: a report too many is better than none.</summary>
    private static bool IsLiveServer(RemoteHost host, string profileName)
    {
        try
        {
            using var shell = RemoteShell.Connect(host);
            return new LinuxServerSetup(shell, _ => { }).IsLive(RemoteLayout.For(profileName));
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Brings the Linux machine up to date before a start: packages and TaleWorlds' server, Coop's files and the mods
    /// as this PC prepared them (only what changed is sent), then the server folder, launch files and service.
    /// </summary>
    private Task SetUpLinuxServerAsync(RemoteHost host, Profile profile, LaunchSession.Prepared prepared, bool acceptEula, CancellationToken cancel,
        SaveBackups.SaveVersion? restore = null) => Task.Run(async () =>
    {
        void Say(string m) => Application.Current.Dispatcher.BeginInvoke(() => AddLine(LogCategory.Tool, $"[ModderLords] {host.Name}: {m}"));
        using var shell = RemoteShell.Connect(host);
        var setup = new LinuxServerSetup(shell, Say);
        var layout = RemoteLayout.For(profile.Name);
        // An update leaves TaleWorlds' server as it is: steamcmd could move it to a newer game version.
        var update = _linuxUpdate;
        if (update is null)
        {
            Say("setting up the machine (packages, steamcmd, TaleWorlds' Linux server); the first time downloads about 2 GB");
            var stock = await setup.ProvisionAsync(cancel);
            Say($"TaleWorlds' Linux server {stock ?? "(version unknown)"} is installed");
        }
        var hook = HookSetup.LocateHook() ?? throw new InvalidOperationException("ModderLords.Hook.dll is missing next to ModderLords; reinstall ModderLords.");
        await setup.UploadCoopAsync(prepared.Paths, hook, cancel);
        var modIds = await setup.UploadModsAsync(prepared, cancel);
        var spec = RemoteLaunchSpec.From(prepared.Plan, layout, modIds, acceptEula);
        foreach (var d in spec.Dropped) Say("not used on Linux: " + d);
        await setup.InstallAsync(layout, profile.Name, spec, modIds, prepared, profile.Server.JoinPort, cancel,
            restartHours: profile.AutoRestartHours,
            localLiveDir: profile.SettingsSync ? LiveProtocol.LiveDirFor(profile.Name) : null,
            localBans: LocalBansPath(profile),
            restoreVersion: restore?.SavePath);
        if (update?.Mark is { } mark)
        {
            setup.SetLive(layout, mark, key: null);
            Say($"Live Server {mark.Server} is at revision {mark.Revision}");
        }
        if (restore is not null)
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                // The chosen state is now the save itself, on the machine.
                if (Saves.FirstOrDefault(r => r.Name.Equals(profile.SaveName, StringComparison.OrdinalIgnoreCase)) is { } row) row.ChosenVersion = null;
                LoadRemoteVersions();
            });
    }, cancel);
}

/// <summary>One version of a save, as the Saves tab lists it under the save.</summary>
public sealed class SaveVersionRow
{
    public required SaveBackups.SaveVersion Version { get; init; }
    public string Taken => Version.Label;
    public string Day { get; init; } = "";
    public string Size { get; init; } = "";
    /// <summary>Coop's record of which player owns which character; without it players make new characters.</summary>
    public string Players => Version.SessionPath is null ? "missing" : "included";

    public static SaveVersionRow From(SaveBackups.SaveVersion v)
    {
        var header = SaveHeaderReader.TryRead(v.SavePath, out _);
        long length = 0;
        try { length = new FileInfo(v.SavePath).Length; } catch (IOException) { }
        return new SaveVersionRow { Version = v, Day = header?.DayLong.ToString("0") ?? "?", Size = $"{length / (1024.0 * 1024):0.0} MB" };
    }

    /// <summary>A version on a Linux machine: its day is in the file there, which is not read for the list.</summary>
    public static SaveVersionRow FromMachine(RemoteSaveVersion v) =>
        new() { Version = v.Version, Day = "-", Size = $"{v.Size / (1024.0 * 1024):0.0} MB" };
}
