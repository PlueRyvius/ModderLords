namespace ModderLords.Coop.Launch;

/// <summary>
/// The running server as the rest of the Host tab sees it (Characters, the smoke test, join watching): its lines to
/// whoever listens, commands to it, and its exit once the Host tab has finished its own after-exit work.
/// </summary>
public sealed class ServerHostRelay
{
    private IServerHost? _current;

    /// <summary>The text of every line the current server prints, on a background thread.</summary>
    public event Action<string>? LineObserved;

    /// <summary>The current server's exit code, raised by <see cref="ReportExit"/>.</summary>
    public event Action<int>? Exited;

    /// <summary>Makes <paramref name="host"/> the server lines come from and commands go to.</summary>
    public void Attach(IServerHost host)
    {
        Detach();
        _current = host;
        host.LineReceived += OnLine;
    }

    /// <summary>No server any more: lines stop and commands are refused.</summary>
    public void Detach()
    {
        if (_current is not null) _current.LineReceived -= OnLine;
        _current = null;
    }

    private void OnLine(EngineLine line) => LineObserved?.Invoke(line.Text);

    /// <summary>Sends one console command to the current server.</summary>
    public Task SendCommandAsync(string command) =>
        _current is null ? throw new InvalidOperationException("The server is not running.") : _current.SendCommandAsync(command);

    /// <summary>Tells listeners the server exited with <paramref name="code"/>.</summary>
    public void ReportExit(int code) => Exited?.Invoke(code);
}
