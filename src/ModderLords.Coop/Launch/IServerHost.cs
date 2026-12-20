using ModderLords.Core.Perf;

namespace ModderLords.Coop.Launch;

/// <summary>
/// One dedicated server run, wherever it runs: the Host tab starts it, reads its output, sends it console commands,
/// stops it and watches its CPU and memory through this, never through a process directly.
///
/// <see cref="LocalServerHost"/> runs the engine on this PC. Nothing here may assume that: no local files, and the
/// process id is only for showing, never for opening the process.
/// </summary>
public interface IServerHost : IDisposable
{
    /// <summary>Every line the server prints, on a background thread. Known harmless noise is already filtered.</summary>
    event Action<EngineLine>? LineReceived;

    /// <summary>CPU share and memory every few seconds while the server runs, on a background thread.</summary>
    event Action<ResourceSample>? SampleReady;

    /// <summary>Starts the server from <paramref name="plan"/>. Once only.</summary>
    Task StartAsync(LaunchPlan plan);

    /// <summary>When <see cref="StartAsync"/> started the server.</summary>
    DateTimeOffset StartedAt { get; }

    /// <summary>The server's process id where it runs, for showing only; null when not known.</summary>
    int? ProcessId { get; }

    /// <summary>Completes with the exit code when the server process ends.</summary>
    Task<int> Exited { get; }

    bool IsRunning { get; }

    /// <summary>Writes one console command to the server. Throws when it is not running.</summary>
    Task SendCommandAsync(string command);

    /// <summary>Asks the server to stop (the stop command), then kills it once <paramref name="graceful"/> has passed.</summary>
    Task<int> StopAsync(TimeSpan graceful);
}
