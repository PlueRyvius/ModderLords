using System.Globalization;

namespace ModderLords.Remote;

/// <summary>A server process's CPU time so far and its resident memory, read on the box.</summary>
public sealed record RemoteProcessSample(TimeSpan Cpu, long RssBytes);

/// <summary>
/// What <see cref="LinuxServerHost"/> needs from the box, one profile's systemd unit: start and stop it, write to its
/// console, follow its log, read its exit status and its process counters. <see cref="SshServerControl"/> does this
/// over SSH; tests use a fake.
/// </summary>
public interface IRemoteServerControl : IDisposable
{
    /// <summary>Whether the profile's unit is running.</summary>
    bool IsActive();

    /// <summary>Starts the unit; throws with systemd's reason when it cannot.</summary>
    void Start();

    /// <summary>The stop command through the console, then systemd's stop once <paramref name="graceful"/> has passed.</summary>
    Task StopAsync(TimeSpan graceful);

    /// <summary>Writes one command into the server's console; false when the server is not there to read it.</summary>
    bool Send(string command);

    /// <summary>The unit's main process id, or null when it has none.</summary>
    int? MainPid();

    /// <summary>
    /// Follows the server log of process <paramref name="pid"/> from line <paramref name="skipLines"/> + 1, calling
    /// <paramref name="line"/> for each. Returns when that process has exited and its last lines are read, or when the
    /// connection drops (the caller tells the two apart with <see cref="IsActive"/>).
    /// </summary>
    Task TailAsync(int pid, int skipLines, Action<string> line, CancellationToken cancel);

    /// <summary>How the last run ended: its exit code, or 128 + the signal that killed it. Null when unknown.</summary>
    int? ExitCode();

    /// <summary>Counters of process <paramref name="pid"/>, or null when it is gone.</summary>
    RemoteProcessSample? Sample(int pid);

    /// <summary>The box's processor count, for turning CPU time into a share of the machine.</summary>
    int ProcessorCount();
}

/// <summary>
/// <see cref="IRemoteServerControl"/> over SSH. Two connections: one held by the log tail, which runs as long as the
/// server does, and one for everything else, so a status read never waits behind the tail.
/// </summary>
public sealed class SshServerControl : IRemoteServerControl
{
    private readonly RemoteHost _host;
    private readonly RemoteLayout _layout;
    private readonly object _gate = new();
    private RemoteShell? _shell;
    private int? _processors;
    private int? _clockTicks;

    public SshServerControl(RemoteHost host, RemoteLayout layout)
    {
        _host = host;
        _layout = layout;
    }

    /// <summary>The command connection, reconnected when it has dropped.</summary>
    private RemoteShell Shell
    {
        get
        {
            lock (_gate)
            {
                if (_shell is { IsConnected: true }) return _shell;
                _shell?.Dispose();
                _shell = null;   // connecting may fail, and a closed one kept here would fail every later try
                return _shell = RemoteShell.Connect(_host);
            }
        }
    }

    private LinuxServerSetup Setup => new(Shell, _ => { });

    public bool IsActive() => Setup.IsActive(_layout);

    public void Start()
    {
        var result = Setup.Start(_layout);
        if (!result.Ok)
            throw new InvalidOperationException($"systemd could not start {_layout.Unit}: {(result.Error.Length > 0 ? result.Error : result.Output).Trim()}");
    }

    public Task StopAsync(TimeSpan graceful) => Setup.StopAsync(_layout, graceful);

    public bool Send(string command) => Setup.Send(_layout, command).Ok;

    public int? MainPid() => ParseMainPid(Shell.Run($"systemctl show -p MainPID --value {_layout.Unit}").Output);

    internal static int? ParseMainPid(string output) =>
        int.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) && pid > 0 ? pid : null;

    public async Task TailAsync(int pid, int skipLines, Action<string> line, CancellationToken cancel)
    {
        // Its own connection: the tail holds a channel for the whole run.
        using var tail = RemoteShell.Connect(_host);
        await tail.RunStreamingAsync(TailCommand(pid, _layout.Log, skipLines), line, cancel);
    }

    /// <summary>
    /// Waits until the process writes to <paramref name="log"/> (start.sh moves the previous run's log aside first, so
    /// this run's is the one its output points at), then follows it until the process is gone.
    /// </summary>
    internal static string TailCommand(int pid, string log, int skipLines)
    {
        var q = RemoteShell.Quote(log);
        return $"for i in $(seq 1 100); do [ \"$(readlink /proc/{pid}/fd/1 2>/dev/null)\" = {q} ] && break; " +
               $"kill -0 {pid} 2>/dev/null || break; sleep 0.1; done; " +
               $"exec tail -n +{skipLines + 1} -F --pid={pid} {q} 2>/dev/null";
    }

    public int? ExitCode() =>
        ParseExitCode(Shell.Run($"systemctl show -p ExecMainCode -p ExecMainStatus {_layout.Unit}").Output);

    /// <summary>
    /// systemd's ExecMainCode is how the process ended (1 exited, 2 killed, 3 dumped core) and ExecMainStatus the exit
    /// code or the signal number.
    /// </summary>
    internal static int? ParseExitCode(string output)
    {
        int? how = null, status = null;
        foreach (var raw in output.Split('\n'))
        {
            var parts = raw.Trim().Split('=', 2);
            if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) continue;
            if (parts[0] == "ExecMainCode") how = value;
            else if (parts[0] == "ExecMainStatus") status = value;
        }
        if (status is null) return null;
        return how is 2 or 3 ? 128 + status : status;
    }

    public RemoteProcessSample? Sample(int pid)
    {
        _clockTicks ??= int.TryParse(Shell.Run("getconf CLK_TCK").Output.Trim(), out var hz) && hz > 0 ? hz : 100;
        var output = Shell.Run($"sed 's/.*) //' /proc/{pid}/stat 2>/dev/null; grep '^VmRSS:' /proc/{pid}/status 2>/dev/null").Output;
        return ParseSample(output, _clockTicks.Value);
    }

    /// <summary>
    /// /proc/PID/stat after the command name (fields from 3 on: utime is the 12th of those, stime the 13th, in clock
    /// ticks), then the VmRSS line of /proc/PID/status in kB.
    /// </summary>
    internal static RemoteProcessSample? ParseSample(string output, int clockTicks)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) return null;
        var fields = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 13
            || !long.TryParse(fields[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out var utime)
            || !long.TryParse(fields[12], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stime)) return null;
        var rss = lines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (rss.Length < 2 || !long.TryParse(rss[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb)) return null;
        return new RemoteProcessSample(TimeSpan.FromSeconds((utime + stime) / (double)clockTicks), kb * 1024);
    }

    public int ProcessorCount() =>
        _processors ??= int.TryParse(Shell.Run("nproc").Output.Trim(), out var n) && n > 0 ? n : 1;

    public void Dispose()
    {
        lock (_gate) { _shell?.Dispose(); _shell = null; }
    }
}
