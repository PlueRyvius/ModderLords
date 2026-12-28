using System.Diagnostics;
using System.Text;

namespace ModderLords.Foundry;

public sealed record ProcessResult(int ExitCode, string Output, string Error);

public static class Processes
{
    /// <summary>Runs a program to its end, with arguments passed as a list so nothing is parsed by a shell.</summary>
    public static async Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, string? workingDir = null,
        string? input = null, Action<string>? onLine = null, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDir ?? "",
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        // Started from inside a Claude Code session, the app would hand that session's identity to its own jobs.
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)).ToList())
            info.Environment.Remove(key);
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) info.Environment[key] = value;

        using var process = new Process { StartInfo = info };
        var output = new StringBuilder();
        var error = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data == null) return; lock (output) output.AppendLine(e.Data); onLine?.Invoke(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (error) error.AppendLine(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            if (input != null) await process.StandardInput.WriteAsync(input.AsMemory(), ct);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        catch (IOException) { await process.WaitForExitAsync(ct); } // it exited before reading its input; the exit code says why
        return new(process.ExitCode, output.ToString(), error.ToString());
    }

    /// <summary>The full path of a program on the PATH, or null.</summary>
    public static string? Find(string exe) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools"))
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"))
        .Where(d => d.Length > 0).Select(d => Path.Combine(d.Trim('"'), exe)).FirstOrDefault(File.Exists);
}
