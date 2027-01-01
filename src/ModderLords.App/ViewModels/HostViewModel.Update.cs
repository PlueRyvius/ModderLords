using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModderLords.App.Localization;
using ModderLords.Coop.Launch;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Core.Logs;
using ModderLords.Core.Profiles;
using ModderLords.Core.Reports;
using ModderLords.Remote;

namespace ModderLords.App.ViewModels;

/// <summary>
/// Update server (the Host tab): restarts a running server with the newest of what its profile asks for. Everything that
/// can fail without the server is checked first, so a server is only stopped for an update that can start.
/// </summary>
public partial class HostViewModel
{
    /// <summary>What the window shows. <paramref name="Live"/>: the name and new revision, for a Live Server.
    /// <paramref name="CanWarn"/>: the server has the module that shows players a message.</summary>
    public sealed record UpdateQuestion(IReadOnlyList<string> Changes, int PlayersOnline, LiveServerMark? Live, bool CanWarn = true);
    public sealed record UpdateAnswer(TimeSpan Wait, IReadOnlyList<string> LiveChanges);

    /// <summary>Asks how to go on; null cancels. Replaceable for tests.</summary>
    internal Func<UpdateQuestion, UpdateAnswer?> AskUpdate { get; set; } = question =>
    {
        var window = new UpdateServerWindow(question) { Owner = Application.Current?.MainWindow };
        return window.ShowDialog() == true ? window.Answer : null;
    };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateServerCommand))]
    private bool _isUpdating;

    /// <summary>What the update is doing, or how the last one ended.</summary>
    [ObservableProperty] private string _updateStatus = "";
    /// <summary>Counting down to the restart, which can still be called off.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelUpdateCommand))]
    private bool _isUpdateWaiting;

    private CancellationTokenSource? _updateWait;
    /// <summary>What this PC's running server was started with, read at the launch: its files may be replaced since.</summary>
    private Task<ServerRunInfo>? _runningInfo;

    /// <summary>What the launch of an update does differently on a Linux machine; null for any other launch.</summary>
    private sealed record LinuxUpdate(LiveServerMark? Mark);
    private LinuxUpdate? _linuxUpdate;

    private bool CanUpdateServer() => IsServing && !IsUpdating && !_restarting;

    [RelayCommand(CanExecute = nameof(CanUpdateServer))]
    private async Task UpdateServer()
    {
        if (!CanUpdateServer()) return;
        IsUpdating = true;
        try { await UpdateServerAsync(); }
        catch (Exception ex)
        {
            UpdateStatus = Loc.F("Not updated: {0}", ex.Message);
            AddLine(LogCategory.Error, "[ModderLords] update: " + ex);
        }
        finally { IsUpdating = false; IsUpdateWaiting = false; _linuxUpdate = null; }
    }

    private bool CanCancelUpdate() => IsUpdateWaiting;

    [RelayCommand(CanExecute = nameof(CanCancelUpdate))]
    private void CancelUpdate() => _updateWait?.Cancel();

    /// <summary>What a Linux machine says about the server that runs there.</summary>
    private sealed record MachineState(ServerRunInfo? Runs, string? Stock, LiveServerMark? Mark);

    private async Task UpdateServerAsync()
    {
        UpdateStatus = Loc.T("Looking for what changed…");
        Main.CollectProfileFromRows();
        var profile = ProfileStore.Snapshot(Profile);
        var experimentalCompat = Main.ExperimentalCompat;
        // While the server still runs, so a slow or failed download costs no time offline.
        await DownloadCompatChoicesAsync(profile);
        var next = await Task.Run(() => LaunchSession.Prepare(profile, applySideEffects: false, experimentalCompat: experimentalCompat));
        var remote = RemoteHostOf(profile);
        if (next.Refusals.Count > 0) { UpdateStatus = Loc.F("Not updated: {0}", string.Join(Environment.NewLine, next.Refusals)); return; }
        var nextInfo = await Task.Run(() => ServerUpdate.RunInfoFor(next));

        MachineState? machine = null;
        if (remote is not null)
        {
            machine = await Task.Run(() =>
            {
                using var shell = RemoteShell.Connect(remote);
                var setup = new LinuxServerSetup(shell, _ => { });
                var layout = RemoteLayout.For(profile.Name);
                return new MachineState(setup.ReadRunInfo(layout), setup.StockVersion(), setup.ReadLiveMark(layout));
            });
            if (OtherGame(machine.Stock, nextInfo.Versions.Game) is { } why) { UpdateStatus = why; return; }
        }
        else if (!await ConfirmOlderCompat(profile)) { UpdateStatus = Loc.T("Not updated."); return; }
        // The save picked may have changed while the server ran. Asked while it still does: the restart itself asks nothing.
        if (!await ConfirmDifferentSave(profile)) { UpdateStatus = Loc.T("Not updated."); return; }

        var running = machine is not null ? machine.Runs : _runningInfo is { } info ? await info : null;
        var changes = running is null ? [] : ServerUpdate.Changes(running, nextInfo);
        // A restart with the same files is no new revision.
        var mark = machine?.Mark is { } m && changes.Count > 0 ? m with { Revision = m.Revision + 1 } : null;
        UpdateStatus = "";
        if (AskUpdate(new UpdateQuestion(changes.Select(Describe).ToList(), Characters.Players.Count(r => r.Player.Online), mark,
                running?.Mods.Any(m => m.Id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase)) ?? profile.SettingsSync)) is not { } answer) return;

        var list = mark is null ? null : WriteLiveList(mark, profile, next, nextInfo, changes, answer.LiveChanges, remote!);

        if (!await WarnAndWait(answer.Wait)) return;

        _linuxUpdate = remote is null ? null : new LinuxUpdate(mark);
        ProfileChangeLog.Did(profile.Name, "update the server", string.Join(", ", changes.Select(c => c.Mod)));
        UpdateStatus = Loc.T("Restarting the server…");
        if (await RestartAsync("update"))
        {
            UpdateStatus = changes.Count == 0 ? Loc.T("The server is back.") : Loc.F("Updated. The server is back with {0} change(s).", changes.Count);
            if (list is not null)
            {
                UpdateStatus += " " + Loc.F("Join it once to check, then publish the new list: {0}", list.Path);
                // Said now: the launch emptied the Console.
                foreach (var problem in list.Problems) AddLine(LogCategory.Warning, "[ModderLords] the new list: " + problem);
            }
        }
        else
        {
            UpdateStatus = Loc.F("The server did not come back: {0}", Status);
            if (remote is not null)
                AddLine(LogCategory.Warning, $"[ModderLords] the server that ran before this update is kept on {remote.Name} until one serves again: "
                    + $"{RemoteLayout.For(profile.Name).PreviousServer}, and its launch files and mod list in {RemoteLayout.For(profile.Name).PreviousLaunch}");
            if (list is not null) AddLine(LogCategory.Warning, "[ModderLords] do not publish the new list of Live Servers: players would be sent to a server that is down");
        }
        AddLine(LogCategory.Milestone, "[ModderLords] update: " + UpdateStatus);
    }

    /// <summary>
    /// Why an update cannot go on because the machine has TaleWorlds' server for another game version than this PC's Coop
    /// package. An update leaves that server as it is; an ordinary launch brings it up to date.
    /// </summary>
    internal static string? OtherGame(string? onMachine, string? here) =>
        CoopGameSupport.ShortVersion(onMachine) is { } there && CoopGameSupport.ShortVersion(here) is { } mine && there != mine
            ? Loc.F("Not updated: the server there runs game {0}, and Coop on this PC is for {1}. An update never changes the game version. To move the server, press Stop, then Launch server.", there, mine)
            : null;

    internal static string Describe(ServerUpdate.Change c) =>
        c.From is null ? Loc.F("{0} {1} is new", c.Mod, c.To!) : c.To is null ? Loc.F("{0} goes", c.Mod)
        : c.IsRebuild ? Loc.F("{0} {1}: another build of the same version", c.Mod, c.To) : Loc.F("{0} {1} → {2}", c.Mod, c.From, c.To);

    /// <summary>Tells the players, and waits. False when it was called off, or the server stopped by itself.</summary>
    private async Task<bool> WarnAndWait(TimeSpan wait)
    {
        if (wait <= TimeSpan.Zero) return true;
        using var cancel = _updateWait = new CancellationTokenSource();
        var due = DateTime.Now + wait;
        var warnings = new Queue<TimeSpan>(ServerUpdate.Warnings(wait));
        IsUpdateWaiting = true;
        try
        {
            while (due - DateTime.Now is var left && left > TimeSpan.Zero)
            {
                if (!IsServing) { UpdateStatus = Loc.T("Not updated: the server stopped."); return false; }
                if (warnings.Count > 0 && left <= warnings.Peek())
                {
                    var minutes = (int)Math.Round(warnings.Dequeue().TotalMinutes);
                    await WarnRestart(minutes == 1 ? "1 minute" : $"{minutes} minutes", "for an update");
                }
                UpdateStatus = Loc.F("Restarting for the update in {0}", left.ToString(@"m\:ss"));
                await Task.Delay(TimeSpan.FromSeconds(1), cancel.Token);
            }
            if (!IsServing) { UpdateStatus = Loc.T("Not updated: the server stopped."); return false; }
            return true;
        }
        catch (OperationCanceledException)
        {
            UpdateStatus = Loc.T("The update was called off.");
            if (IsServing) await Announce("The restart is called off.");
            return false;
        }
        finally { IsUpdateWaiting = false; _updateWait = null; }
    }

    /// <summary>
    /// Stops the server (which saves) and launches it again through the normal launch, which backs the world up. True once
    /// it serves; false when it did not stop, or ended before serving. A heavy mod can load for hours, so there is no limit.
    /// </summary>
    /// <param name="save">The save to host whatever is picked now; null for the one picked.</param>
    private async Task<bool> RestartAsync(string what, string? save = null)
    {
        _restarting = true;
        _restartSave = save;
        UpdateServerCommand.NotifyCanExecuteChanged();
        try
        {
            AddLine(LogCategory.Milestone, $"[ModderLords] {what}: stopping the server");
            await Stop();
            // Launch's own await ends when the engine exits; wait for it to settle before launching again.
            for (var i = 0; i < 120 && (IsRunning || _launching); i++) await Task.Delay(1000);
            if (IsRunning || _launching) { AddLine(LogCategory.Error, $"[ModderLords] {what}: the server did not stop; not restarting"); return false; }
            AddLine(LogCategory.Milestone, $"[ModderLords] {what}: launching again");
            if (!LaunchCommand.CanExecute(null)) return false;
            // Not awaited: the launch task runs for as long as the server does.
            LaunchCommand.Execute(null);
            while (!IsServing && _launching) await Task.Delay(500);
            return IsServing;
        }
        finally { _restarting = false; _restartSave = null; UpdateServerCommand.NotifyCanExecuteChanged(); }
    }

    private sealed record LiveListFile(string Path, IReadOnlyList<string> Problems);

    /// <summary>Writes the next live-servers.json beside the profiles; null when it could not.</summary>
    private LiveListFile? WriteLiveList(LiveServerMark mark, Profile profile, LaunchSession.Prepared next, ServerRunInfo info, IReadOnlyList<ServerUpdate.Change> changes,
        IReadOnlyList<string> notes, RemoteHost remote)
    {
        try
        {
            var downloaded = next.Modules.ForPlayers.Where(s => DownloadedMods.IsDownloaded(s.Module.FolderPath)).Select(s => s.Module.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var made = LiveServerList.Make(LiveServers.Current,
                new LiveServerList.Update(mark.Server, mark.Revision, DateOnly.FromDateTime(DateTime.Now), notes,
                    $"{remote.Address}:{profile.Server.JoinPort}", info.Versions.Game, LaunchSession.WarSailsOn(next.Paths), !string.IsNullOrEmpty(profile.Server.Password), downloaded,
                    changes.Where(c => c.IsRebuild).Select(c => c.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase)),
                ModListFile.From(next.Modules, profile),
                VerifiedProfiles.Current.Profiles.SelectMany(p => p.Mods).ToList());
            var path = Path.Combine(ProfileStore.RootDir, "live-servers.next.json");
            File.WriteAllText(path, made.Json);
            AddLine(LogCategory.Tool, $"[ModderLords] the list of Live Servers for revision {mark.Revision} is in {path}; nothing is published");
            return new LiveListFile(path, made.Problems);
        }
        catch (Exception ex) { AddLine(LogCategory.Warning, "[ModderLords] the new list of Live Servers could not be made: " + ex.Message); return null; }
    }

    /// <summary>The server on a Linux machine serves, so the folder it replaced can go.</summary>
    private void ForgetPreviousServer()
    {
        RemoteHost? host;
        try { host = RemoteHostOf(Profile); }
        catch (InvalidOperationException) { return; }
        if (host is null || _engine is not LinuxServerHost) return;
        var layout = RemoteLayout.For(Profile.Name);
        _ = Task.Run(() =>
        {
            // Kept for longer than needed at worst; the next setup decides by the server's own log.
            try { using var shell = RemoteShell.Connect(host); new LinuxServerSetup(shell, _ => { }).ForgetPrevious(layout); }
            catch (Exception) { }
        });
    }
}
