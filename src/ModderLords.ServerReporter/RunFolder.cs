using System.Globalization;
using ModderLords.Core.Reports;

namespace ModderLords.ServerReporter;

/// <summary>One finished run, as finish.sh kept it in logs/runs.</summary>
public sealed record FinishedRun(string Id, string Folder, DateTimeOffset Started, DateTimeOffset Ended, string Result, string Code, string Status)
{
    public string Log => Path.Combine(Folder, Id + ".log");
    public string Info => Path.Combine(Folder, Id + ".info");
    public string Live => Path.Combine(Folder, Id + ".live");
    public string Done => Path.Combine(Folder, Id + ".done");

    /// <summary>The machine went down with the server, so nobody knows how it ended.</summary>
    public bool Lost => Result == "lost";

    /// <summary>systemd stopped it (systemctl stop, or the machine shutting down): a clean end, however .NET took the signal.</summary>
    public bool StoppedBySystem => Result == "success" || Code == "killed" && Status is "INT" or "TERM" || Code == "exited" && Status is "130" or "143";

    /// <summary>The exit code as the app reads it: the code, or 128 and the signal that killed it.</summary>
    public int ExitCode => Code == "exited"
        ? int.TryParse(Status, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 1
        : 128 + Status switch { "HUP" => 1, "INT" => 2, "QUIT" => 3, "ILL" => 4, "TRAP" => 5, "ABRT" => 6, "BUS" => 7, "FPE" => 8, "KILL" => 9, "SEGV" => 11, "PIPE" => 13, "TERM" => 15, _ => 0 };
}

/// <summary>The runs finish.sh kept that have not been reported yet, oldest first.</summary>
public static class RunFolder
{
    public const string LiveFile = "live-server.json";

    /// <summary>What ModderLords writes into the log when it asks the server to stop (LinuxServerSetup, restart.sh).</summary>
    public const string StopLine = "[ModderLords] stop requested";

    public static string In(string data) => Path.Combine(data, "logs", "runs");

    public static IReadOnlyList<FinishedRun> Waiting(string data)
    {
        var folder = In(data);
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.run").Order(StringComparer.Ordinal).Select(Read).OfType<FinishedRun>()
            .Where(r => !File.Exists(r.Done) && File.Exists(r.Log)).ToList();
    }

    public static FinishedRun? Read(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(file))
            if (line.IndexOf('=') is > 0 and var at) values[line[..at]] = line[(at + 1)..].Trim();
        DateTimeOffset? When(string key) => long.TryParse(values.GetValueOrDefault(key), out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : null;
        return When("started") is { } started && When("ended") is { } ended
            ? new FinishedRun(Path.GetFileNameWithoutExtension(file), Path.GetDirectoryName(file)!, started, ended < started ? started : ended,
                values.GetValueOrDefault("result", ""), values.GetValueOrDefault("code", ""), values.GetValueOrDefault("status", ""))
            : null;
    }

    /// <summary>A log the server may still be writing to.</summary>
    public static StreamReader Open(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
}
