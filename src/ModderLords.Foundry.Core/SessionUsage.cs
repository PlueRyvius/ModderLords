using System.Globalization;
using System.Text.Json;

namespace ModderLords.Foundry;

/// <summary>What one Claude Code session used, counted from its transcript and its helpers' transcripts.</summary>
public sealed record SessionCount(long Input, long Output, long CacheWrite, long CacheRead, int Messages, int Helpers, IReadOnlyDictionary<string, long> Models)
{
    public long Tokens => Input + Output + CacheWrite + CacheRead;
}

/// <summary>
/// Counts a Claude Code session's tokens from the transcript Claude Code keeps on this PC. The account's usage meter
/// cannot do this: it also moves for every other chat that is running. A session's transcript is
/// <c>&lt;projects&gt;\&lt;project&gt;\&lt;session id&gt;.jsonl</c>, and its helpers' are in
/// <c>&lt;session id&gt;\subagents\agent-*.jsonl</c> beside it. Nothing here writes to those files.
/// </summary>
public static class SessionUsage
{
    /// <summary>Where Claude Code keeps its transcripts. The tests point MODDERLORDS_CLAUDE_PROJECTS at a folder of their own.</summary>
    public static string ProjectsRoot => Environment.GetEnvironmentVariable("MODDERLORDS_CLAUDE_PROJECTS") is { Length: > 0 } set ? set
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    /// <summary>A session id is a GUID. It becomes part of a path, so anything but letters, digits and dashes is refused.</summary>
    public static bool IsSessionId(string? id) => id is { Length: >= 8 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>The session's transcript, in whichever project folder has it. Null when the id is not one or no file is found.</summary>
    public static string? Find(string? session, string? projects = null)
    {
        if (!IsSessionId(session)) return null;
        try
        {
            var root = projects ?? ProjectsRoot;
            if (!Directory.Exists(root)) return null;
            return Directory.EnumerateDirectories(root).Select(d => Path.Combine(d, session + ".jsonl")).FirstOrDefault(File.Exists);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The session's totals, or null when its transcript cannot be found or read. With a start or an end,
    /// only the messages stamped inside them count: one chat may do several requests in one session.</summary>
    public static SessionCount? Count(string? session, DateTimeOffset? start = null, DateTimeOffset? end = null, string? projects = null)
    {
        if (Find(session, projects) is not { } main) return null;
        try
        {
            // One list for the session and its helpers: a helper that was forked from the session may hold copies
            // of the session's own messages, and a message id is counted once wherever it turns up.
            var seen = new Dictionary<string, Message>();
            Read(main, seen);
            var helpers = 0;
            var folder = Path.Combine(Path.GetDirectoryName(main)!, session!, "subagents");
            if (Directory.Exists(folder))
                foreach (var file in Directory.EnumerateFiles(folder, "agent-*.jsonl").Order(StringComparer.Ordinal))
                    if (Read(file, seen, start, end)) helpers++;

            long input = 0, output = 0, write = 0, read = 0;
            var messages = 0;
            var models = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (var m in seen.Values.Where(m => Inside(m.At, start, end)))
            {
                (input, output, write, read) = (input + m.Input, output + m.Output, write + m.CacheWrite, read + m.CacheRead);
                messages++;
                models[m.Model] = models.GetValueOrDefault(m.Model) + m.Input + m.Output + m.CacheWrite + m.CacheRead;
            }
            return new(input, output, write, read, messages, helpers, models);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed record Message(string Model, DateTimeOffset? At, long Input, long Output, long CacheWrite, long CacheRead);

    private static bool Inside(DateTimeOffset? at, DateTimeOffset? start, DateTimeOffset? end) =>
        (start == null && end == null) || (at is { } t && (start == null || t >= start) && (end == null || t <= end));

    /// <summary>Adds the file's messages to <paramref name="seen"/>. A message is often written on several lines
    /// with the same id; the last line of a file is the one kept, since it has the finished count. An id already
    /// taken from an earlier file is left alone. True when the file gave at least one new message inside the window.</summary>
    private static bool Read(string path, Dictionary<string, Message> seen, DateTimeOffset? start = null, DateTimeOffset? end = null)
    {
        var mine = new Dictionary<string, Message>();
        // Claude Code may be writing the file right now, so it is opened without asking for it alone.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        using var reader = new StreamReader(stream);
        var number = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            // Most of a transcript is tool output, some of it very long. Only a line that could hold a count is parsed.
            if (!line.Contains("\"usage\"", StringComparison.Ordinal)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "assistant") continue;
                if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) continue;
                if (!message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) continue;
                var model = Text(message, "model") is { Length: > 0 } named ? named : "unknown";
                if (model == "<synthetic>") continue;   // a line Claude Code wrote itself: no model was asked anything
                DateTimeOffset? at = DateTimeOffset.TryParse(Text(root, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
                var id = Text(message, "id") is { Length: > 0 } given ? given : $"{path}:{number}";
                mine[id] = new(model, at, Number(usage, "input_tokens"), Number(usage, "output_tokens"),
                    Number(usage, "cache_creation_input_tokens"), Number(usage, "cache_read_input_tokens"));
            }
            catch (JsonException) { }   // a bad or half-written line is skipped
        }
        var gave = false;
        foreach (var (id, m) in mine)
            if (seen.TryAdd(id, m) && Inside(m.At, start, end)) gave = true;
        return gave;
    }

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static long Number(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
