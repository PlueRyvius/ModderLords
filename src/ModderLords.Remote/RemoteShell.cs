using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ModderLords.Remote;

/// <summary>The result of one remote command.</summary>
public sealed record RemoteResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>The host key was not the one recorded for this host.</summary>
public sealed class HostKeyChangedException(string expected, string actual) : Exception(
    $"The machine's SSH key has changed (expected SHA256:{expected}, got SHA256:{actual}). That happens when the machine " +
    "was reinstalled, or when something is between you and it. ModderLords will not connect. If you reinstalled it, " +
    "remove it from ModderLords and add it again.");

/// <summary>
/// One SSH connection to a Linux host: commands, scripts and file uploads. Authenticates with ModderLords' own key
/// (<see cref="RemoteKeys"/>), or once with a password or an existing key file to install it.
/// </summary>
public sealed class RemoteShell : IDisposable, IRemoteFiles
{
    private readonly SshClient _ssh;
    private readonly SftpClient _sftp;

    /// <summary>The host key fingerprint seen on this connection (SHA-256, base64 as OpenSSH prints it).</summary>
    public string HostKeySha256 { get; private set; } = "";

    private RemoteShell(ConnectionInfo info, Func<string, bool> trustHostKey)
    {
        _ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        _sftp = new SftpClient(info);
        // Both connections see the same key; ask about it once.
        bool? decided = null;
        void Check(object? _, HostKeyEventArgs e)
        {
            if (decided is { } d && e.FingerPrintSHA256 == HostKeySha256) { e.CanTrust = d; return; }
            HostKeySha256 = e.FingerPrintSHA256;
            decided = trustHostKey(e.FingerPrintSHA256);
            e.CanTrust = decided.Value;
        }
        _ssh.HostKeyReceived += Check;
        _sftp.HostKeyReceived += Check;
    }

    /// <summary>Connects to a known host with ModderLords' key; refuses a changed host key.</summary>
    public static RemoteShell Connect(RemoteHost host)
    {
        var key = new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(RemoteKeys.PrivatePem(host.Name))));
        var info = new ConnectionInfo(host.Address, host.Port, host.User, new PrivateKeyAuthenticationMethod(host.User, key))
            { Timeout = TimeSpan.FromSeconds(20) };
        string? seen = null;
        var shell = new RemoteShell(info, fingerprint => { seen = fingerprint; return fingerprint == host.HostKeySha256; });
        try { shell.Open(); }
        catch (SshConnectionException) when (seen is not null && seen != host.HostKeySha256)
        {
            shell.Dispose();
            throw new HostKeyChangedException(host.HostKeySha256, seen);
        }
        catch { shell.Dispose(); throw; }
        return shell;
    }

    /// <summary>
    /// First contact: logs in with a password or an existing key file, asking <paramref name="trustHostKey"/> about
    /// the host key (the caller shows the fingerprint), then installs ModderLords' key for later connections.
    /// </summary>
    public static RemoteShell ConnectFirstTime(string name, string address, int port, string user,
        string? password, string? identityFile, Func<string, bool> trustHostKey)
    {
        AuthenticationMethod auth = identityFile is not null
            ? new PrivateKeyAuthenticationMethod(user, new PrivateKeyFile(identityFile))
            : new PasswordAuthenticationMethod(user, password ?? "");
        var info = new ConnectionInfo(address, port, user, auth) { Timeout = TimeSpan.FromSeconds(20) };
        var shell = new RemoteShell(info, trustHostKey);
        try
        {
            shell.Open();
            var line = RemoteKeys.PublicLine(name);
            var install = shell.Run(
                "umask 077; mkdir -p ~/.ssh && touch ~/.ssh/authorized_keys && " +
                $"(grep -qxF {Quote(line)} ~/.ssh/authorized_keys || printf '%s\\n' {Quote(line)} >> ~/.ssh/authorized_keys)");
            if (!install.Ok) throw new InvalidOperationException("Could not install ModderLords' SSH key: " + install.Error.Trim());
            return shell;
        }
        catch { shell.Dispose(); throw; }
    }

    /// <summary>Whether both connections are still up (a long-lived user reconnects when not).</summary>
    public bool IsConnected => _ssh.IsConnected && _sftp.IsConnected;

    private void Open()
    {
        _ssh.Connect();
        _sftp.Connect();
    }

    public RemoteResult Run(string command, TimeSpan? timeout = null)
    {
        using var cmd = _ssh.CreateCommand(command);
        cmd.CommandTimeout = timeout ?? TimeSpan.FromMinutes(5);
        cmd.Execute();
        return new RemoteResult(cmd.ExitStatus ?? -1, cmd.Result, cmd.Error);
    }

    /// <summary>
    /// Runs a command and reports each line of its output as it arrives (stdout and stderr together), for long steps
    /// such as the Steam download. Returns the exit code.
    /// </summary>
    public async Task<int> RunStreamingAsync(string command, Action<string> line, CancellationToken cancel = default)
    {
        using var cmd = _ssh.CreateCommand(command + " 2>&1");
        cmd.CommandTimeout = Timeout.InfiniteTimeSpan;
        var running = cmd.ExecuteAsync(cancel);
        using (var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8))
        {
            while (await reader.ReadLineAsync(cancel) is { } text) line(text);
        }
        await running;
        return cmd.ExitStatus ?? -1;
    }

    /// <summary>Runs one of the embedded scripts with bash, as the connected user, with LF line endings.</summary>
    public Task<int> RunScriptAsync(string scriptName, IEnumerable<string> args, Action<string> line, CancellationToken cancel = default)
    {
        var remote = $"/tmp/modderlords-{Guid.NewGuid():N}.sh";
        WriteText(remote, Scripts.Read(scriptName));
        return RunStreamingAsync(ScriptCommand(remote, args), line, cancel);
    }

    /// <summary>
    /// The command that runs an uploaded script. Its input is /dev/null: the SSH channel never ends its input, so a
    /// command in the script that reads it (a grep that lost its file name, say) would otherwise wait forever.
    /// </summary>
    internal static string ScriptCommand(string remote, IEnumerable<string> args) =>
        $"bash {remote} {string.Join(" ", args.Select(Quote))} < /dev/null; rc=$?; rm -f {remote}; exit $rc";

    public void Upload(Stream content, string remotePath) => _sftp.UploadFile(content, remotePath, canOverride: true);

    public void WriteText(string remotePath, string text)
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));
        Upload(ms, remotePath);
    }

    public string? ReadText(string remotePath)
    {
        if (!_sftp.Exists(remotePath)) return null;
        return _sftp.ReadAllText(remotePath);
    }

    public IReadOnlyList<RemoteFileInfo> List(string remoteDir)
    {
        if (!_sftp.Exists(remoteDir)) return [];
        return _sftp.ListDirectory(remoteDir)
            .Where(f => f.IsRegularFile)
            .Select(f => new RemoteFileInfo(f.Name, f.LastWriteTimeUtc, f.Length))
            .ToList();
    }

    public void Download(string remotePath, string localPath)
    {
        using var stream = File.Create(localPath);
        _sftp.DownloadFile(remotePath, stream);
    }

    public void Upload(string localPath, string remotePath)
    {
        // Written beside it, then renamed over it: the server reads the whole file or the old one, never half.
        var tmp = remotePath + ".tmp";
        using (var stream = File.OpenRead(localPath)) _sftp.UploadFile(stream, tmp, canOverride: true);
        _sftp.RenameFile(tmp, remotePath, isPosix: true);
    }

    public void Delete(string remotePath)
    {
        if (_sftp.Exists(remotePath)) _sftp.DeleteFile(remotePath);
    }

    /// <summary>Single-quotes a value for a POSIX shell.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    public void Dispose()
    {
        try { _sftp.Dispose(); } catch { }
        try { _ssh.Dispose(); } catch { }
    }
}

/// <summary>The shell scripts and unit file embedded in this assembly (Scripts\).</summary>
public static class Scripts
{
    public static string Read(string name)
    {
        using var stream = typeof(Scripts).Assembly.GetManifestResourceStream("ModderLords.Remote.Scripts." + name)
            ?? throw new InvalidOperationException("Missing embedded script " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    /// <summary>The Live Server reporter's files (src/ModderLords.ServerReporter), as built.</summary>
    public static IReadOnlyList<string> ReporterFiles { get; } = ["ModderLords.ServerReporter.dll", "ModderLords.ServerReporter.runtimeconfig.json"];

    public static Stream OpenReporterFile(string name) =>
        typeof(Scripts).Assembly.GetManifestResourceStream("ModderLords.Remote.Reporter." + name)
        ?? throw new InvalidOperationException("Missing embedded reporter file " + name);
}
