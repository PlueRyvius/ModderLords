using ModderLords.Coop.Launch;
using ModderLords.Core.Logs;
using ModderLords.Core.Perf;

namespace ModderLords.Remote;

/// <summary>
/// A profile's Coop server on a Linux box, as the Host tab sees any server (<see cref="IServerHost"/>). It runs under
/// systemd (see <see cref="LinuxServerSetup"/>):
/// <list type="bullet">
/// <item>its lines come from following server.log;</item>
/// <item>commands go into its console FIFO;</item>
/// <item>starting and stopping go through systemctl, and the exit code is systemd's record of the run;</item>
/// <item>CPU and memory come from /proc on the box.</item>
/// </list>
/// Unlike a server on this PC, it keeps running when this object is disposed (ModderLords closing): that is what a
/// server on another machine is for. <see cref="AttachAsync"/> picks a running one up again.
/// </summary>
public sealed class LinuxServerHost : IServerHost
{
    public static readonly TimeSpan DefaultSampleInterval = ProcessResourceSampler.DefaultInterval;

    private readonly IRemoteServerControl _control;
    private readonly Func<LaunchPlan, CancellationToken, Task>? _prepare;
    private readonly TimeSpan _sampleInterval;
    private readonly TimeSpan _retryDelay;
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cancel = new();
    private readonly NoiseCounter _noise = new();
    private int _linesSeen;
    private volatile bool _running;
    private bool _started;

    /// <summary>
    /// The server's lines. Those that arrive before anyone listens are kept and given to the first listener, in order:
    /// a reattach replays the log at once, often before the caller has subscribed, and SERVING is among those lines.
    /// </summary>
    public event Action<EngineLine>? LineReceived
    {
        add
        {
            lock (_lines)
            {
                _lineReceived += value;
                if (_unheard is null) return;
                var replay = _unheard;
                _unheard = null;
                foreach (var line in replay) value?.Invoke(line);
            }
        }
        remove { lock (_lines) _lineReceived -= value; }
    }

    private readonly object _lines = new();
    private Action<EngineLine>? _lineReceived;
    /// <summary>Lines no one has heard yet; null once someone listens. Bounded, so an unwatched host cannot grow without limit.</summary>
    private List<EngineLine>? _unheard = new();
    private const int MaxUnheard = 200_000;
    public event Action<ResourceSample>? SampleReady;
    /// <summary>False when the machine cannot be reached, true once it can again. Not raised for the first connection.</summary>
    public event Action<bool>? ConnectionChanged;
    private bool _connected = true;

    /// <param name="host">The box, as added with <c>remote add</c>.</param>
    /// <param name="profileName">The profile whose server it is (one server per profile on a box).</param>
    /// <param name="prepare">
    /// Runs before each start with the launch's plan: the caller's chance to bring the box up to date (upload the mods,
    /// write the launch files). Null when the server is already set up.
    /// </param>
    public LinuxServerHost(RemoteHost host, string profileName, Func<LaunchPlan, CancellationToken, Task>? prepare = null)
        : this(new SshServerControl(host, RemoteLayout.For(profileName)), prepare) { }

    public LinuxServerHost(IRemoteServerControl control, Func<LaunchPlan, CancellationToken, Task>? prepare = null,
        TimeSpan? sampleInterval = null, TimeSpan? retryDelay = null)
    {
        _control = control;
        _prepare = prepare;
        _sampleInterval = sampleInterval ?? DefaultSampleInterval;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(5);
    }

    public DateTimeOffset StartedAt { get; private set; }
    public int? ProcessId { get; private set; }
    public Task<int> Exited => _exit.Task;
    public bool IsRunning => _running;

    public async Task StartAsync(LaunchPlan plan)
    {
        Claim();
        if (_prepare is not null) await _prepare(plan, _cancel.Token);
        await Task.Run(() =>
        {
            if (_control.IsActive())
                throw new InvalidOperationException("This profile's server is already running on that machine. Reattach to it instead of starting another.");
            _control.Start();
        });
        StartedAt = DateTimeOffset.Now;
        await WatchAsync();
    }

    /// <summary>
    /// Picks up the profile's server if it is running (after ModderLords was closed and opened again): its lines from
    /// the start of this run, commands, samples and exit, exactly as after <see cref="StartAsync"/>. False, and
    /// nothing watched, when it is not running.
    /// </summary>
    public async Task<bool> AttachAsync()
    {
        Claim();
        if (!await Task.Run(_control.IsActive)) { _started = false; return false; }
        StartedAt = DateTimeOffset.Now;
        await WatchAsync();
        return true;
    }

    private void Claim()
    {
        if (_started) throw new InvalidOperationException("This server has already been started.");
        _started = true;
    }

    private async Task WatchAsync()
    {
        ProcessId = await Task.Run(_control.MainPid);
        if (ProcessId is not { } pid)
        {
            // Gone before we looked: it failed at once. systemd still has its exit code.
            await FinishAsync();
            return;
        }
        _running = true;
        _ = Task.Run(() => FollowAsync(pid));
        _ = Task.Run(() => SampleAsync(pid));
    }

    /// <summary>
    /// Follows the log until the server exits. A tail that ends while the server still runs was a dropped connection:
    /// it resumes after the last line seen, so nothing is repeated and, once the connection is back, nothing is lost.
    /// </summary>
    private async Task FollowAsync(int pid)
    {
        var token = _cancel.Token;
        var told = false;
        while (!token.IsCancellationRequested)
        {
            // Following again would wait for the next line, so while the machine is away it is first asked whether it is back.
            try { if (_connected) await _control.TailAsync(pid, _linesSeen, Emit, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (!told) Tell("[ModderLords] lost the connection to the server's log, retrying: " + ex.Message);
                told = true;
            }

            bool stillRunning;
            try
            {
                stillRunning = await Task.Run(() => _control.IsActive() && _control.MainPid() == pid);
                Connected(true);
            }
            catch   // cannot reach the box: it may well still be running; keep trying
            {
                stillRunning = true;
                Connected(false);
            }
            if (!stillRunning) { await FinishAsync(); return; }
            try { await Task.Delay(_retryDelay, token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Connected(bool value)
    {
        if (_connected == value || _cancel.IsCancellationRequested) return;
        _connected = value;
        ConnectionChanged?.Invoke(value);
    }

    private void Emit(string text)
    {
        _linesSeen++;
        if (_noise.Hide(text, out var explanation))
        {
            if (explanation != null) Tell(explanation);
            return;
        }
        Tell(text);
    }

    private void Tell(string text)
    {
        var line = new EngineLine(DateTimeOffset.Now, OutputStream.Stdout, text);
        // Under the lock, so a listener that subscribes now gets the kept lines before this one, never after.
        lock (_lines)
        {
            if (_unheard is not null) { if (_unheard.Count < MaxUnheard) _unheard.Add(line); return; }
            _lineReceived?.Invoke(line);
        }
    }

    private async Task FinishAsync()
    {
        _running = false;
        int? code;
        try { code = await Task.Run(_control.ExitCode); }
        catch { code = null; }
        foreach (var total in _noise.Totals()) Tell(total);
        _exit.TrySetResult(code ?? int.MinValue);
    }

    /// <summary>CPU share and memory every interval, from the box's own counters. A failed read skips that sample.</summary>
    private async Task SampleAsync(int pid)
    {
        var token = _cancel.Token;
        RemoteProcessSample? last = null;
        var lastAt = DateTimeOffset.UtcNow;
        while (_running && !token.IsCancellationRequested)
        {
            try
            {
                var processors = _control.ProcessorCount();
                var sample = _control.Sample(pid);
                var now = DateTimeOffset.UtcNow;
                if (sample is not null && last is not null)
                    SampleReady?.Invoke(new ResourceSample(now, ResourceMath.CpuPercent(sample.Cpu - last.Cpu, now - lastAt, processors), sample.RssBytes));
                (last, lastAt) = (sample, now);
            }
            catch { last = null; }
            try { await Task.Delay(_sampleInterval, token); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task SendCommandAsync(string command)
    {
        if (!_running) throw new InvalidOperationException("Engine is not running");
        if (!await Task.Run(() => _control.Send(command)))
            throw new InvalidOperationException("The server did not take the command: it is not running.");
    }

    public async Task<int> StopAsync(TimeSpan graceful)
    {
        if (!_started) throw new InvalidOperationException("This server was never started.");
        if (_running)
        {
            try { await Task.Run(() => _control.StopAsync(graceful)); }
            // The server exited while it was being stopped (the unit can take a while longer to finish, e.g. its save
            // backup), and whoever watched the exit closed this host: the stop is done, and Exited says how it ended.
            catch (ObjectDisposedException) when (_exit.Task.IsCompleted) { }
        }
        return await Exited;
    }

    /// <summary>
    /// Stops watching and says so: <see cref="Exited"/> is cancelled, so whoever waits for the exit goes on without one.
    /// The server itself keeps running on the box; nothing is sent to it. Then <see cref="Dispose"/> closes the connection.
    /// </summary>
    public void Leave()
    {
        _running = false;
        _cancel.Cancel();
        _exit.TrySetCanceled();
    }

    /// <summary>Stops watching. The server itself keeps running on the box.</summary>
    public void Dispose()
    {
        _cancel.Cancel();
        _control.Dispose();
    }
}
