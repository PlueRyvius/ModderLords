using ModderLords.Coop.Launch;
using ModderLords.Coop.Linux;
using ModderLords.Core.Launch;
using ModderLords.Core.Reports;

namespace ModderLords.Remote;

/// <summary>
/// Sets up and controls a profile's Coop server on a Linux host, over one <see cref="RemoteShell"/>. The steps, each
/// safe to repeat:
/// <list type="number">
/// <item><see cref="ProvisionAsync"/>: packages, the server user, steamcmd and TaleWorlds' Linux server.</item>
/// <item><see cref="UploadCoopAsync"/>: the Coop package's files, from the package on this PC (only changes go).</item>
/// <item><see cref="UploadModsAsync"/>: the profile's mods exactly as a Windows launch would give them to the engine.</item>
/// <item><see cref="InstallAsync"/>: builds the profile's server folder, writes its launch files and systemd unit.</item>
/// </list>
/// The server then runs under systemd as its own user and keeps running when ModderLords closes.
/// </summary>
public sealed class LinuxServerSetup(RemoteShell shell, Action<string> progress)
{
    public async Task<string?> ProvisionAsync(CancellationToken cancel = default)
    {
        string? stockVersion = null;
        string? failure = null;
        var rc = await shell.RunScriptAsync("provision.sh", [], line =>
        {
            if (line.StartsWith("STOCK-VERSION ", StringComparison.Ordinal)) stockVersion = line[14..].Trim();
            else if (line.StartsWith("STEP-FAIL ", StringComparison.Ordinal)) failure = line[10..];
            else if (line.StartsWith("STEP ", StringComparison.Ordinal)) progress("setup: " + line[5..]);
            else if (IsSteamProgress(line)) progress("  " + line.Trim());
        }, cancel);
        if (rc != 0) throw new InvalidOperationException("Setting up the machine failed: " + (failure ?? $"exit code {rc}"));
        return stockVersion;
    }

    private static bool IsSteamProgress(string line) =>
        line.Contains("Update state", StringComparison.Ordinal) || line.Contains("Success!", StringComparison.Ordinal) ||
        line.StartsWith("installing ", StringComparison.Ordinal) || line.Contains("Error", StringComparison.OrdinalIgnoreCase);

    /// <summary>Coop's files, the Linux deps.json and ModderLords' hook, into the shared Coop upload.</summary>
    public async Task<SyncResult> UploadCoopAsync(ServerPaths paths, string hookPath, CancellationToken cancel = default)
    {
        var plan = LinuxServerLayout.Plan(paths.StockEngineRoot);
        if (plan.Problems.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, plan.Problems));
        var deps = Path.Combine(Path.GetTempPath(), $"modderlords-{Guid.NewGuid():N}.deps.json");
        await File.WriteAllTextAsync(deps, plan.DepsJson, cancel);
        try
        {
            var files = plan.Files.Select(f => new SyncFile(f.Target, f.Source)).ToList();
            files.Add(new SyncFile(LinuxServerLayout.BinDir + "/" + LinuxServerLayout.DepsFile, deps));
            files.Add(new SyncFile(LinuxServerLayout.BinDir + "/" + RemoteLaunchSpec.HookFile, hookPath));
            progress($"Coop package: {files.Count} file(s), modules {string.Join(", ", plan.ModuleNames)}");
            return await RemoteFileSync.SyncAsync(shell, RemoteLayout.CoopUpload, files, m => progress("  " + m), cancel);
        }
        finally { try { File.Delete(deps); } catch { } }
    }

    /// <summary>
    /// Each mod as the engine would see it in a Windows launch: the folder under the server's Modules that the
    /// overlay built, with ModderLords' rewritten SubModule.xml, followed through its links to the real files.
    /// </summary>
    public async Task<IReadOnlyList<string>> UploadModsAsync(LaunchSession.Prepared prepared, CancellationToken cancel = default)
    {
        var ids = new List<string>();
        foreach (var entry in prepared.OverlayPlan.Entries)
        {
            var id = entry.Selection.Module.Id;
            var dir = entry.EngineModulePath;
            var files = FilesUnder(dir).ToList();
            progress($"mod {id}: {files.Count} file(s)");
            var result = await RemoteFileSync.SyncAsync(shell, $"{RemoteLayout.ModsUpload}/{id}", files, m => progress("  " + m), cancel);
            if (result.Sent == 0 && result.Removed == 0) progress("  unchanged");
            ids.Add(id);
        }
        return ids;
    }

    /// <summary>Every file under a folder, through junctions and hidden files included, as relative '/' paths.</summary>
    public static IEnumerable<SyncFile> FilesUnder(string dir)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var path in Directory.EnumerateFiles(dir, "*", options).OrderBy(p => p, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(dir, path).Replace('\\', '/');
            if (relative.Split('/').Any(p => p == RemoteFileSync.ManifestName)) continue;
            yield return new SyncFile(relative, path);
        }
    }

    /// <summary>
    /// Builds the profile's server folder and writes its launch files, config and save, then installs the unit.
    /// Stops the profile's server first if it is running.
    /// </summary>
    /// <param name="restartHours">Restart the server every so many hours, on the machine (0: never). See <see cref="InstallRestarts"/>.</param>
    /// <param name="localLiveDir">This launch's live settings folder on this PC: the folder on the machine starts
    /// empty but for what is staged here (overrides.json). Null when Settings sync is off.</param>
    /// <param name="localBans">The ban list on this PC, sent so the server refuses the same players.</param>
    /// <param name="profileName">Kept on the machine, so the server can be told from one whose name shortens to the same folder.</param>
    public async Task InstallAsync(RemoteLayout layout, string profileName, RemoteLaunchSpec spec, IReadOnlyList<string> modIds, LaunchSession.Prepared prepared,
        int joinPort, CancellationToken cancel = default, int restartHours = 0, string? localLiveDir = null, string? localBans = null,
        string? restoreVersion = null)
    {
        if (IsActive(layout)) progress("stopping the running server first");
        // A scheduled restart that is already counting down would stop the new server.
        shell.Run($"systemctl stop {Q($"modderlords-restart@{layout.Profile}.service")} 2>/dev/null");
        // Also when it is not running: it may be waiting to start again after a crash.
        await StopAsync(layout, TimeSpan.FromSeconds(60));

        var modsFile = $"/tmp/modderlords-mods-{Guid.NewGuid():N}";
        shell.WriteText(modsFile, string.Join("\n", modIds) + "\n");
        string? failure = null;
        var rc = await shell.RunScriptAsync("assemble.sh", [layout.Profile, modsFile], line =>
        {
            if (line.StartsWith("STEP-FAIL ", StringComparison.Ordinal)) failure = line[10..];
            else if (line.StartsWith("STEP ", StringComparison.Ordinal)) progress("server folder: " + line[5..]);
        }, cancel);
        shell.Run($"rm -f {modsFile}");
        if (rc != 0) throw new InvalidOperationException("Building the server folder failed: " + (failure ?? $"exit code {rc}"));

        var data = layout.Data;
        Must(shell.Run($"mkdir -p {Q(data)}/CoopData {Q(data + "/Game Saves")} {Q(data)}/logs"), "create the data folder");
        shell.WriteText(data + "/launch.env", spec.EnvironmentFile());
        shell.WriteText(data + "/launch.args", spec.ArgumentsFile());
        CopyIfPresent(prepared.Paths.ServerConfigPath, data + "/server-config.json", overwrite: true);
        CopyIfPresent(prepared.Paths.ModConfigPath, data + "/CoopData/mod-config.json", overwrite: true);
        if (prepared.Plan.SaveName is { Length: > 0 } save)
        {
            // The box's copy of a world is the live one once it runs there; only a world it does not have yet is sent.
            if (CopyIfPresent(Path.Combine(prepared.Paths.SavesDir, save + ".sav"), $"{data}/Game Saves/{save}.sav", overwrite: false))
                progress($"world {save}: sent from this PC");
        }
        shell.WriteText(layout.RunInfo, RunInfoFor(prepared).ToJson() + "\n");
        shell.WriteText(layout.ProfileNameFile, profileName.ReplaceLineEndings(" ") + "\n");
        shell.WriteText(layout.SaveNameFile, (prepared.Plan.SaveName ?? "") + "\n");
        shell.WriteText(RemoteLayout.BackupScript, Scripts.Read("backup.sh"));
        Must(shell.Run($"chmod 755 {RemoteLayout.BackupScript}"), "install the save backups");
        if (restoreVersion is not null)
        {
            var restored = shell.Run($"{RemoteLayout.BackupScript} {Q(layout.Profile)} restore {Q(restoreVersion)}");
            foreach (var line in restored.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) progress(line.Replace("[ModderLords] ", ""));
            Must(restored, "load the chosen version of the world");
        }
        // A fresh live folder each start, as on this PC, so nothing from the last run is taken for this one.
        Must(shell.Run($"rm -rf {Q(layout.Live)} && mkdir -p {Q(layout.Live)} {Q(data)}/ModderLords"), "create the live settings folder");
        if (localLiveDir is not null) new LiveFolderMirror(shell, localLiveDir, layout.Live).SyncOnce();
        if (localBans is not null && File.Exists(localBans)) { shell.Upload(localBans, layout.Bans); progress("ban list: sent from this PC"); }
        Must(shell.Run($"chown -R {RemoteLayout.User}:{RemoteLayout.User} {Q(data)} && chmod 600 {Q(data)}/launch.env {Q(data)}/launch.args"), "set the data folder's owner");

        shell.WriteText(RemoteLayout.StartScript, Scripts.Read("start.sh"));
        shell.WriteText("/etc/systemd/system/modderlords-coop@.service", Scripts.Read("modderlords-coop@.service"));
        shell.WriteText("/etc/systemd/system/modderlords-backup@.service", Scripts.Read("modderlords-backup@.service"));
        shell.WriteText("/etc/systemd/system/modderlords-backup@.timer", Scripts.Read("modderlords-backup@.timer"));
        InstallRestarts(layout, restartHours);
        InstallReporter();
        Must(shell.Run($"chmod 755 {RemoteLayout.StartScript} {RemoteLayout.RestartScript} && systemctl daemon-reload"), "install the service");
        if (restartHours > 0) progress($"scheduled restarts: every {restartHours} h, done on the machine, so also while ModderLords is closed");
        // Opened only where a firewall is already on; one that is off is left off.
        var ufw = shell.Run($"command -v ufw >/dev/null && ufw status | grep -q '^Status: active' && ufw allow {joinPort}/udp || true");
        if (ufw.Output.Contains("Rule", StringComparison.Ordinal)) progress($"firewall: opened UDP {joinPort}");
        progress($"installed {layout.Unit}");
    }

    /// <summary>
    /// Scheduled restarts run on the machine (restart.sh), so they happen while ModderLords is closed too. The timer
    /// fires ten minutes before the restart is due, for the warnings; it counts from each start of the server, which
    /// restarts it. Zero hours removes the profile's interval and stops its timer.
    /// </summary>
    public void InstallRestarts(RemoteLayout layout, int hours)
    {
        shell.WriteText(RemoteLayout.RestartScript, Scripts.Read("restart.sh"));
        shell.WriteText("/etc/systemd/system/modderlords-restart@.service", Scripts.Read("modderlords-restart@.service"));
        shell.WriteText("/etc/systemd/system/modderlords-restart@.timer", Scripts.Read("modderlords-restart@.timer"));
        if (hours > 0)
        {
            Must(shell.Run($"mkdir -p {Q(layout.RestartTimerDropIn)}"), "set up scheduled restarts");
            shell.WriteText(layout.RestartTimerDropIn + "/interval.conf", RestartInterval(hours));
        }
        else
        {
            shell.Run($"systemctl stop {Q(layout.RestartTimer)} 2>/dev/null; rm -rf {Q(layout.RestartTimerDropIn)}");
        }
    }

    /// <summary>The timer's drop-in: it fires ten minutes before the restart is due, counted from the server's start.</summary>
    public static string RestartInterval(int hours) => $"[Timer]\nOnActiveSec={hours * 60 - 10}min\n";

    private bool CopyIfPresent(string local, string remote, bool overwrite)
    {
        if (!File.Exists(local)) return false;
        if (!overwrite && shell.Run($"test -e {Q(remote)}").Ok) return false;
        using var stream = File.OpenRead(local);
        shell.Upload(stream, remote);
        return true;
    }

    public bool IsActive(RemoteLayout layout) => shell.Run($"systemctl is-active --quiet {layout.Unit}").Ok;

    /// <summary>
    /// Starts the server, and has the machine start it again after a reboot until <see cref="StopAsync"/>. A start asked
    /// for here is not one of the few systemd allows after crashes, so their count begins again.
    /// </summary>
    public RemoteResult Start(RemoteLayout layout) =>
        shell.Run($"systemctl reset-failed {layout.Unit} 2>/dev/null; systemctl enable --quiet {layout.Unit}; systemctl start {layout.Unit}");

    /// <summary>Asks the server to stop through its console, as a local stop does; systemd stops it if it does not.</summary>
    public async Task StopAsync(RemoteLayout layout, TimeSpan graceful)
    {
        // First: whoever watches the server closes this connection as soon as it exits, so nothing after the wait is sure
        // to run, and a stopped server must stay stopped when the machine reboots.
        shell.Run($"systemctl disable --quiet {layout.Unit} 2>/dev/null");
        if (IsActive(layout))
        {
            Send(layout, "stop");
            var until = DateTime.UtcNow + graceful;
            while (DateTime.UtcNow < until && IsActive(layout)) await Task.Delay(1000);
        }
        // Always: a server that ended with an error is about to be started again by systemd.
        shell.Run($"systemctl stop {layout.Unit} 2>/dev/null", TimeSpan.FromMinutes(3));
    }

    /// <summary>One console command, written into the server's console FIFO.</summary>
    public RemoteResult Send(RemoteLayout layout, string command)
    {
        if (command.Contains('\n')) throw new ArgumentException("One command per call.");
        // So the run's log says it was asked to stop, and what it logs while stopping is not taken for a fault.
        if (command.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase))
            shell.Run($"test -f {Q(layout.Log)} && echo {Q(StopLine)} >> {Q(layout.Log)}");
        return shell.Run($"test -p {Q(layout.Console)} && timeout 5 sh -c 'printf \"%s\\n\" \"$1\" > \"$2\"' _ {Q(command)} {Q(layout.Console)}");
    }

    /// <summary>Marks an asked-for stop in the server's log; the reporter reads it (RunFolder.StopLine there).</summary>
    public const string StopLine = "[ModderLords] stop requested";

    // ---- a Live Server (docs/LIVE-SERVERS.md) ------------------------------------------------------------

    /// <summary>What the server runs: its mods in load order, and ModderLords', Coop's and the game's versions.</summary>
    public static ServerRunInfo RunInfoFor(LaunchSession.Prepared prepared) => ServerUpdate.RunInfoFor(prepared);

    /// <summary>
    /// The scripts that keep each run's log, and the reporter with its service and timer. On every server, but the
    /// service does nothing until <see cref="SetLive"/> gives the profile a key.
    /// </summary>
    public void InstallReporter()
    {
        shell.WriteText(RemoteLayout.StopScript, Scripts.Read("stop.sh"));
        shell.WriteText(RemoteLayout.FinishScript, Scripts.Read("finish.sh"));
        shell.WriteText(RemoteLayout.ReportScript, Scripts.Read("report.sh"));
        shell.WriteText("/etc/systemd/system/modderlords-report@.service", Scripts.Read("modderlords-report@.service"));
        shell.WriteText("/etc/systemd/system/modderlords-report@.timer", Scripts.Read("modderlords-report@.timer"));
        Must(shell.Run($"mkdir -p {RemoteLayout.Reporter}"), "create the reporter's folder");
        foreach (var name in Scripts.ReporterFiles)
        {
            using var file = Scripts.OpenReporterFile(name);
            shell.Upload(file, $"{RemoteLayout.Reporter}/{name}");
        }
        Must(shell.Run($"chmod 755 {RemoteLayout.StopScript} {RemoteLayout.FinishScript} {RemoteLayout.ReportScript} && systemctl daemon-reload"), "install the reporter");
    }

    // ---- updating a server (docs/HOW-IT-WORKS.md, "Update server") ------------------------------------------

    /// <summary>What the machine's server was last set up to run; null when it does not say.</summary>
    public ServerRunInfo? ReadRunInfo(RemoteLayout layout) =>
        shell.Run($"cat {Q(layout.RunInfo)}") is { Ok: true } r ? ServerRunInfo.Parse(r.Output) : null;

    /// <summary>The version of TaleWorlds' server on the machine; null when it cannot be read.</summary>
    public string? StockVersion() =>
        shell.Run($"grep -o '<Version value *= *\"[^\"]*\"' {RemoteLayout.Root}/stock/Modules/Native/SubModule.xml | head -1 | cut -d'\"' -f2") is { Ok: true } r
            && r.Output.Trim() is { Length: > 0 } v ? v : null;

    /// <summary>The Live Server's name and revision, or null for an ordinary server.</summary>
    public LiveServerMark? ReadLiveMark(RemoteLayout layout)
    {
        if (!IsLive(layout) || shell.Run($"cat {Q(layout.LiveServerFile)}") is not { Ok: true } r) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<LiveServerMark>(r.Output) is { Server.Length: > 0 } mark ? mark : null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The server is serving, so the one it replaced is no longer needed (assemble.sh keeps it until then).</summary>
    public void ForgetPrevious(RemoteLayout layout) => shell.Run($"rm -rf {Q(layout.PreviousServer)} {Q(layout.PreviousLaunch)}");

    /// <summary>
    /// Whether the machine sends this server's reports itself, so the app must not send them a second time.
    /// </summary>
    public bool IsLive(RemoteLayout layout) => shell.Run($"test -f {Q(layout.LiveKey)}").Ok;

    /// <summary>
    /// Makes the profile's server a Live Server, or changes its revision or notice: from now on the machine reports its
    /// runs, crash logs included, and whether it is up.
    /// </summary>
    /// <param name="key">The report server's key for Live Servers. Null keeps the one already there.</param>
    /// <param name="endpoint">Another report server, for testing. Null for ModderLords' own.</param>
    /// <param name="notice">What players are told when they reach the map. Null keeps what is there; empty removes it.</param>
    public void SetLive(RemoteLayout layout, LiveServerMark mark, string? key, string? endpoint = null, string? notice = null)
    {
        if (!IsLiveServerName(mark.Server)) throw new ArgumentException("A Live Server's name is 1 to 40 lowercase letters, digits and dashes.");
        if (mark.Revision is < 1 or > MaxRevision) throw new ArgumentException($"The revision is a number from 1 to {MaxRevision}.");
        if (key is null && !IsLive(layout)) throw new ArgumentException("This server has no Live Server key yet.");
        if (!shell.Run($"test -d {Q(layout.Data)}").Ok) throw new InvalidOperationException("This profile's server is not set up on that machine yet: run remote setup first.");
        InstallReporter();
        shell.WriteText(layout.LiveServerFile, System.Text.Json.JsonSerializer.Serialize(mark) + "\n");
        if (notice is { Length: > 0 }) shell.WriteText(layout.JoinNotice, notice.Trim() + "\n");
        else if (notice is not null) shell.Run($"rm -f {Q(layout.JoinNotice)}");
        Must(shell.Run($"chown -f {RemoteLayout.User}:{RemoteLayout.User} {Q(layout.LiveServerFile)} {Q(layout.JoinNotice)}; mkdir -p {RemoteLayout.LiveKeyDir} && chmod 700 {RemoteLayout.LiveKeyDir}"), "create the key's folder");
        if (key is not null)
        {
            shell.WriteText(layout.LiveKey, System.Text.Json.JsonSerializer.Serialize(endpoint is null
                ? new Dictionary<string, string> { ["key"] = key } : new Dictionary<string, string> { ["key"] = key, ["endpoint"] = endpoint }) + "\n");
            Must(shell.Run($"chmod 600 {Q(layout.LiveKey)}"), "protect the key");
        }
        Must(shell.Run($"systemctl enable --now --quiet {layout.ReportTimer}"), "start the regular reports");
    }

    /// <summary>An ordinary server again: nothing more is sent, and the key is deleted.</summary>
    public void SetNotLive(RemoteLayout layout) =>
        Must(shell.Run($"systemctl disable --now --quiet {layout.ReportTimer} 2>/dev/null; rm -f {Q(layout.LiveKey)} {Q(layout.LiveServerFile)} {Q(layout.JoinNotice)}"), "stop the reports");

    /// <summary>The worker's own rule (live.js).</summary>
    public static bool IsLiveServerName(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9][a-z0-9-]{0,39}$");
    public const int MaxRevision = 1_000_000;

    private static string Q(string value) => RemoteShell.Quote(value);

    private static void Must(RemoteResult result, string what)
    {
        if (!result.Ok) throw new InvalidOperationException($"Could not {what}: {(result.Error.Length > 0 ? result.Error : result.Output).Trim()}");
    }
}
