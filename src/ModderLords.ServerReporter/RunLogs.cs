using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ModderLords.Core.Reports;
using ModderLords.Core.Support;

namespace ModderLords.ServerReporter;

/// <summary>
/// The logs of one run as a ZIP: the server's output, the engine's own logs and what ran. Names, Steam ids and
/// addresses stay in, since this is a Live Server's own log and its players were told; passwords and keys do not
/// (<see cref="SupportRedactor.RedactSecrets"/>).
/// </summary>
public static class RunLogs
{
    /// <summary>The engine's logs written during the run (logs/engine on the machine).</summary>
    public static IEnumerable<string> EngineLogs(string data, FinishedRun run)
    {
        var dir = Path.Combine(data, "logs", "engine");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.txt")
            .Where(f => File.GetLastWriteTimeUtc(f) >= run.Started.UtcDateTime.AddSeconds(-2) && File.GetLastWriteTimeUtc(f) <= run.Ended.UtcDateTime.AddMinutes(1))
            .Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Writes the ZIP, at most <paramref name="maxBytes"/>. A log too long to fit loses its middle: its start says what
    /// loaded and its end what went wrong.
    /// </summary>
    public static void Pack(FinishedRun run, ServerRunInfo info, LiveServerMark mark, string data, string zip, long maxBytes = ServerReportClient.MaxBundleBytes)
    {
        var secrets = Secrets(data);
        for (var perLog = 128L * 1024 * 1024; ; perLog /= 2)
        {
            Write(run, info, mark, data, zip, secrets, perLog);
            if (new FileInfo(zip).Length <= maxBytes) return;
            if (perLog < 64 * 1024) throw new InvalidDataException("the logs do not fit in an upload");
        }
    }

    private static void Write(FinishedRun run, ServerRunInfo info, LiveServerMark mark, string data, string zip, IReadOnlyList<string> secrets, long perLog)
    {
        using var file = new FileStream(zip, FileMode.Create);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        // The names the intake reads for its summary (worker/compat-intake/src/bundle-summary.js).
        AddText(archive, "environment.json", JsonSerializer.Serialize(new
        {
            Mode = "Live server", ModderLordsVersion = info.Versions.ModderLords, BannerlordVersion = info.Versions.Game, CoopVersion = info.Versions.Coop,
        }));
        AddText(archive, "modules.json", JsonSerializer.Serialize(new { EffectiveLoadOrder = info.Mods }));
        AddText(archive, "triage.txt", $"{mark.Server} revision {mark.Revision}: ended with {run.Code} {run.Status} ({run.Result}) after {run.Ended - run.Started:d\\.hh\\:mm\\:ss}\n" +
                                       $"started {run.Started:u}\nended   {run.Ended:u}\n");
        AddLog(archive, "logs/server.log", run.Log, secrets, perLog);
        foreach (var log in EngineLogs(data, run)) AddLog(archive, "logs/engine/" + Path.GetFileName(log), log, secrets, perLog);
        var hook = Path.Combine(data, "logs", "hook.log");
        if (File.Exists(hook)) AddLog(archive, "logs/hook.log", hook, secrets, perLog);
    }

    private static void AddText(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static void AddLog(ZipArchive archive, string name, string path, IReadOnlyList<string> secrets, long max)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        using var reader = RunFolder.Open(path);
        var length = reader.BaseStream.Length;
        long read = 0;
        var cut = false;
        // Line by line: a log can be larger than the machine's free memory.
        while (reader.ReadLine() is { } line)
        {
            read += line.Length + 1;
            writer.Write(SupportRedactor.RedactSecrets(line, secrets));
            writer.Write('\n');
            if (cut || length <= max || read < max / 4) continue;
            cut = true;
            var from = length - max * 3 / 4;
            writer.Write($"[ModderLords] ... {from - read:N0} bytes left out here to fit the upload; the whole log is on the machine ...\n");
            reader.DiscardBufferedData();
            reader.BaseStream.Seek(from, SeekOrigin.Begin);
            reader.ReadLine(); // most likely half a line, which could also hide half a password
        }
    }

    /// <summary>The passwords this server was started with: its join password, and any its settings file holds.</summary>
    internal static IReadOnlyList<string> Secrets(string data)
    {
        var found = new List<string>();
        var args = Path.Combine(data, "launch.args");
        if (File.Exists(args))
        {
            var lines = File.ReadAllLines(args);
            for (var i = 0; i + 1 < lines.Length; i++) if (lines[i] == "/cooppassword") found.Add(lines[i + 1]);
        }
        var config = Path.Combine(data, "server-config.json");
        if (File.Exists(config))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(config), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                Collect(doc.RootElement, found);
            }
            catch (JsonException) { }
        }
        return found.Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length).ToList();
    }

    private static void Collect(JsonElement element, List<string> found)
    {
        if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) Collect(item, found);
        if (element.ValueKind != JsonValueKind.Object) return;
        foreach (var p in element.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String && (p.Name.Contains("password", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("token", StringComparison.OrdinalIgnoreCase)))
                found.Add(p.Value.GetString() ?? "");
            else Collect(p.Value, found);
        }
    }
}
