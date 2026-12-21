using ModderLords.Coop.Live;

namespace ModderLords.Remote;

/// <summary>A file in a folder on the Linux machine: its name, last write (UTC) and size.</summary>
public sealed record RemoteFileInfo(string Name, DateTime WrittenUtc, long Size);

/// <summary>The file operations the live settings channel needs on the Linux machine. <see cref="RemoteShell"/> does them over SFTP.</summary>
public interface IRemoteFiles
{
    /// <summary>The files (not folders) in a folder; empty when it does not exist.</summary>
    IReadOnlyList<RemoteFileInfo> List(string remoteDir);
    void Download(string remotePath, string localPath);
    /// <summary>Replaces the file in one step, so the server never reads half of it.</summary>
    void Upload(string localPath, string remotePath);
    void Delete(string remotePath);
}

/// <summary>
/// Keeps a folder on this PC in step with the live settings folder on the Linux machine, so the Mod settings tab and
/// the Host tab's rules work on a Linux server unchanged: they read and write the folder on this PC
/// (<see cref="LiveSettingsClient"/>), and each <see cref="SyncOnce"/> carries the files across.
/// <list type="bullet">
/// <item>From the machine: settings.json and the acks (ack-*). An ack for a request is deleted there once fetched,
/// as <see cref="LiveProtocol.TakeAck"/> deletes it here.</item>
/// <item>To the machine: everything else, which is what the launcher writes (requests, overrides.json). A request
/// that the server has taken (gone there, unchanged here) is deleted here too.</item>
/// <item>Single files (the ban list) go to the machine whenever they change here.</item>
/// </list>
/// </summary>
public sealed class LiveFolderMirror
{
    private readonly IRemoteFiles _files;
    private readonly string? _localDir;
    private readonly string _remoteDir;
    private readonly IReadOnlyList<(string Local, string Remote)> _singles;
    private readonly Dictionary<string, (DateTime, long)> _fetched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime, long)> _sent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime, long)> _sentSingles = new(StringComparer.Ordinal);

    /// <param name="localDir">The folder on this PC; null to send only the single files (Settings sync off).</param>
    /// <param name="alreadySent">The files now in the local folder are on the machine already (reconnecting to a
    /// running server): only later changes are sent.</param>
    public LiveFolderMirror(IRemoteFiles files, string? localDir, string remoteDir,
        IReadOnlyList<(string Local, string Remote)>? singles = null, bool alreadySent = false)
    {
        _files = files;
        _localDir = localDir;
        _remoteDir = remoteDir.TrimEnd('/');
        _singles = singles ?? [];
        if (localDir is not null) Directory.CreateDirectory(localDir);
        if (alreadySent)
        {
            foreach (var path in Outgoing()) _sent[Path.GetFileName(path)] = Stamp(path);
            foreach (var (local, remote) in _singles) if (File.Exists(local)) _sentSingles[remote] = Stamp(local);
        }
    }

    /// <summary>One pass both ways. Returns how many files moved.</summary>
    public int SyncOnce()
    {
        var moved = 0;
        if (_localDir is null) return moved + SendSingles();
        var there = _files.List(_remoteDir).ToDictionary(f => f.Name, StringComparer.Ordinal);

        foreach (var file in there.Values)
        {
            if (!IsIncoming(file.Name)) continue;
            var stamp = (file.WrittenUtc, file.Size);
            if (_fetched.TryGetValue(file.Name, out var seen) && seen == stamp) continue;
            var remotePath = _remoteDir + "/" + file.Name;
            var local = Path.Combine(_localDir, file.Name);
            var tmp = local + ".tmp";
            _files.Download(remotePath, tmp);
            File.Move(tmp, local, overwrite: true);
            _fetched[file.Name] = stamp;
            moved++;
            if (IsRequestAck(file.Name))
            {
                _files.Delete(remotePath);
                _fetched.Remove(file.Name);
            }
        }

        var here = Outgoing().ToList();
        foreach (var path in here)
        {
            var name = Path.GetFileName(path);
            var stamp = Stamp(path);
            if (_sent.TryGetValue(name, out var sent) && sent == stamp)
            {
                // Sent before and gone there: the server took the request.
                if (!there.ContainsKey(name) && name.StartsWith(LiveProtocol.RequestPrefix, StringComparison.Ordinal))
                {
                    File.Delete(path);
                    _sent.Remove(name);
                }
                continue;
            }
            _files.Upload(path, _remoteDir + "/" + name);
            _sent[name] = stamp;
            moved++;
        }
        foreach (var gone in _sent.Keys.Where(k => !here.Any(p => Path.GetFileName(p) == k)).ToList())
            _sent.Remove(gone);

        return moved + SendSingles();
    }

    private int SendSingles()
    {
        var moved = 0;
        foreach (var (local, remote) in _singles)
        {
            if (!File.Exists(local)) continue;
            var stamp = Stamp(local);
            if (_sentSingles.TryGetValue(remote, out var sent) && sent == stamp) continue;
            _files.Upload(local, remote);
            _sentSingles[remote] = stamp;
            moved++;
        }
        return moved;
    }

    private IEnumerable<string> Outgoing() => _localDir is null ? [] :
        Directory.EnumerateFiles(_localDir).Where(p =>
        {
            var name = Path.GetFileName(p);
            return !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !IsIncoming(name);
        });

    private static bool IsIncoming(string name) =>
        (name == LiveProtocol.SettingsFileName || name.StartsWith(LiveProtocol.AckPrefix, StringComparison.Ordinal))
        && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private static bool IsRequestAck(string name) =>
        name.StartsWith(LiveProtocol.AckPrefix, StringComparison.Ordinal) && name != LiveProtocol.OverridesAckFileName;

    private static (DateTime, long) Stamp(string path)
    {
        var info = new FileInfo(path);
        return (info.LastWriteTimeUtc, info.Length);
    }
}

/// <summary>
/// Runs a <see cref="LiveFolderMirror"/> every second on its own SSH connection while a Linux server runs, and
/// reconnects when the connection drops. Problems go to <c>problem</c> once until a pass works again.
/// </summary>
public sealed class RemoteLiveSync : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public RemoteLiveSync(RemoteHost host, string? localDir, string remoteDir,
        IReadOnlyList<(string Local, string Remote)> singles, bool alreadySent, Action<string> problem)
    {
        var files = new CurrentShell();
        // The mirror remembers what it moved, so a new connection carries on where the last one stopped.
        var mirror = new LiveFolderMirror(files, localDir, remoteDir, singles, alreadySent);
        _loop = Task.Run(async () =>
        {
            var said = false;
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    if (files.Shell is not { IsConnected: true })
                    {
                        files.Shell?.Dispose();
                        files.Shell = null;
                        files.Shell = RemoteShell.Connect(host);
                    }
                    mirror.SyncOnce();
                    said = false;
                }
                catch (Exception ex) when (!_stop.IsCancellationRequested)
                {
                    if (!said) problem(ex.Message);
                    said = true;
                    files.Shell?.Dispose();
                    files.Shell = null;
                }
                try { await Task.Delay(Interval, _stop.Token); } catch (OperationCanceledException) { }
            }
            files.Shell?.Dispose();
        });
    }

    private sealed class CurrentShell : IRemoteFiles
    {
        public RemoteShell? Shell;
        private RemoteShell Now => Shell ?? throw new InvalidOperationException("not connected");
        public IReadOnlyList<RemoteFileInfo> List(string remoteDir) => Now.List(remoteDir);
        public void Download(string remotePath, string localPath) => Now.Download(remotePath, localPath);
        public void Upload(string localPath, string remotePath) => Now.Upload(localPath, remotePath);
        public void Delete(string remotePath) => Now.Delete(remotePath);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop.Wait(TimeSpan.FromSeconds(5)); } catch { }
        _stop.Dispose();
    }
}
