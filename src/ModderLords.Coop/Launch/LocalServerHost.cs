using ModderLords.Core.Perf;

namespace ModderLords.Coop.Launch;

/// <summary>
/// The server on this PC: an <see cref="EngineProcess"/> (which keeps the engine in the launcher's kill-on-close job
/// and filters <see cref="KnownNoise"/>) watched by a <see cref="ProcessResourceSampler"/>.
/// </summary>
public sealed class LocalServerHost : IServerHost
{
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _owned;
    private EngineProcess? _engine;
    private ProcessResourceSampler? _sampler;

    public event Action<EngineLine>? LineReceived;
    public event Action<ResourceSample>? SampleReady;

    public LocalServerHost() => _owned = true;

    private LocalServerHost(EngineProcess engine)
    {
        _owned = false;
        Attach(engine);
    }

    /// <summary>
    /// An engine someone else started and disposes (a world creation pass), seen as a host so it can be stopped the
    /// same way. No resource samples.
    /// </summary>
    public static LocalServerHost Wrap(EngineProcess engine) => new(engine);

    public Task StartAsync(LaunchPlan plan)
    {
        if (_engine is not null) throw new InvalidOperationException("This server has already been started.");
        Attach(EngineProcess.Start(plan));
        // CPU and working set come from the launcher watching the process, so they cost the server nothing and
        // work even when the compat module is not loaded. Its own timer; never the dispatcher.
        if (_engine!.ProcessId is { } pid)
        {
            _sampler = new ProcessResourceSampler(pid);
            _sampler.SampleReady += s => SampleReady?.Invoke(s);
            _sampler.Start();
        }
        return Task.CompletedTask;
    }

    private void Attach(EngineProcess engine)
    {
        _engine = engine;
        engine.LineReceived += line => LineReceived?.Invoke(line);
        engine.Exited.ContinueWith(t =>
        {
            // The meter stops with the process, before anyone hears of the exit, so no sample lands after it.
            _sampler?.Dispose(); _sampler = null;
            _exit.TrySetResult(t.Result);
        }, TaskContinuationOptions.ExecuteSynchronously);
    }

    private EngineProcess Engine => _engine ?? throw new InvalidOperationException("Engine is not running");

    public DateTimeOffset StartedAt => Engine.StartedAt;
    public int? ProcessId => _engine?.ProcessId;
    public Task<int> Exited => _exit.Task;
    public bool IsRunning => _engine is { IsRunning: true };

    public Task SendCommandAsync(string command) => Engine.SendCommandAsync(command);

    public Task<int> StopAsync(TimeSpan graceful) => _engine is null ? Exited : StopAndWait(_engine, graceful);

    private async Task<int> StopAndWait(EngineProcess engine, TimeSpan graceful)
    {
        await engine.StopAsync(graceful);
        return await Exited;
    }

    public void Dispose()
    {
        _sampler?.Dispose(); _sampler = null;
        if (_owned) _engine?.Dispose();
    }
}
