using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ModderLords.Foundry;

/// <summary>
/// One entry of a mod's usage.json: what one request used. The app writes it when the request ends, counted from the
/// transcript of the session that did the work. Entries from before that were written by the chat, as a reading of
/// the account's weekly meter before and after; they are kept as they are.
/// </summary>
public sealed class UsageEntry
{
    public string Request { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Day { get; set; } = "";
    /// <summary>The Claude Code session that did the work. Null in an old entry, and when the chat gave none.</summary>
    public string? Session { get; set; }
    public long? Input { get; set; }
    public long? Output { get; set; }
    public long? CacheWrite { get; set; }
    public long? CacheRead { get; set; }
    /// <summary>The four counts added up. In an old entry: what the chat's helpers reported, or null.</summary>
    public long? Tokens { get; set; }
    public int? Messages { get; set; }
    public int? Helpers { get; set; }
    /// <summary>Tokens for each model that answered.</summary>
    public Dictionary<string, long>? Models { get; set; }
    public string? Note { get; set; } = "";

    /// <summary>Old entries only: the account's weekly meter, in percent. Never written by the app.</summary>
    [JsonPropertyName("weekly_before"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? WeeklyBefore { get; set; }
    [JsonPropertyName("weekly_after"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? WeeklyAfter { get; set; }

    /// <summary>True for an entry the app counted from a transcript.</summary>
    [JsonIgnore] public bool Counted => Input != null && Output != null && CacheWrite != null && CacheRead != null;
    /// <summary>True for an entry the chat wrote from the account's meter: it may include other work on the account.</summary>
    [JsonIgnore] public bool Meter => !Counted && string.IsNullOrEmpty(Session) && (WeeklyBefore != null || WeeklyAfter != null || Tokens != null);
}

/// <summary>Reads and adds to a mod's usage.json. Nothing here may stop a request from finishing.</summary>
public static class UsageLog
{
    public enum Added { Yes, AlreadyThere, LeftAlone }

    /// <summary>Said of every entry the chat wrote from the account's meter.</summary>
    public const string MeterLabel = "Meter reading, may include other work on the account";

    private static readonly object Gate = new();
    private static readonly JsonDocumentOptions Loose = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>The file's entries; an empty list when there is no file. An entry that is not an object, or has a
    /// value of the wrong kind, is left out. A file that is not a JSON list throws, and is left as it is.</summary>
    public static List<UsageEntry> Read(string path)
    {
        var list = new List<UsageEntry>();
        if (Parse(path) is not { } array) return list;
        foreach (var node in array)
        {
            if (node is not JsonObject) continue;
            try { if (node.Deserialize<UsageEntry>(FoundryStore.Json) is { } entry) list.Add(entry); }
            catch (JsonException) { }
        }
        return list;
    }

    /// <summary>Adds the entry to the end of the file, starting the file when it is not there. The entries already
    /// in it are written back as they were read. A request that already has an entry gets no second one, and a file
    /// that cannot be read as a list is never written over. It never throws.</summary>
    public static Added Append(string path, UsageEntry entry)
    {
        lock (Gate)
        {
            try
            {
                var array = Parse(path) ?? [];
                if (array.Any(n => n is JsonObject o && o["request"] is JsonValue v && v.TryGetValue<string>(out var id) && id == entry.Request)) return Added.AlreadyThere;
                array.Add(JsonSerializer.SerializeToNode(entry, FoundryStore.Json));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", array.ToJsonString(FoundryStore.Json));
                File.Move(path + ".tmp", path, overwrite: true);
                return Added.Yes;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return Added.LeftAlone; }
        }
    }

    /// <summary>Counts what the request used and adds its entry. <paramref name="session"/> is what the chat put in
    /// the request's done file. With none, or with no transcript to read, the entry is still added, with no counts
    /// and a note saying why. It never throws. The entry is returned whether or not it was added.</summary>
    public static (UsageEntry Entry, Added Added) Record(string path, string request, string kind, string? session, DateTimeOffset? start, DateTimeOffset end, string? projects = null)
    {
        session = string.IsNullOrWhiteSpace(session) ? null : session.Trim();
        var entry = new UsageEntry { Request = request, Kind = kind, Day = end.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        if (session == null) entry.Note = "Not counted: the chat gave no session id in its done file.";
        else if (!SessionUsage.IsSessionId(session)) entry.Note = "Not counted: what the chat gave as its session id is not one.";
        else
        {
            entry.Session = session;
            SessionCount? count = null;
            try { count = SessionUsage.Count(session, start, end, projects); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }   // whatever is wrong with a transcript, the request still ends
            if (count == null) entry.Note = "Not counted: no transcript for this session was found on this PC.";
            else
            {
                (entry.Input, entry.Output, entry.CacheWrite, entry.CacheRead, entry.Tokens) = (count.Input, count.Output, count.CacheWrite, count.CacheRead, count.Tokens);
                (entry.Messages, entry.Helpers, entry.Models) = (count.Messages, count.Helpers, new(count.Models));
                if (count.Messages == 0) entry.Note = "The session's transcript has no messages between the request being taken and its end.";
            }
        }
        return (entry, Append(path, entry));
    }

    /// <summary>The two sums for a mod. They are kept apart because they are not the same measure: one is counted
    /// from transcripts, the other is what the chats' helpers reported. The weekly percents are never added up.</summary>
    public static (long Counted, int CountedEntries, long Reported, int ReportedEntries) Totals(IEnumerable<UsageEntry> entries)
    {
        long counted = 0, reported = 0;
        int c = 0, r = 0;
        foreach (var e in entries)
        {
            if (e.Counted) { counted += Fresh(e); c++; }
            else if (e.Tokens is { } t) { reported += t; r++; }
        }
        return (counted, c, reported, r);
    }

    /// <summary>A counted entry's headline: what was sent new and what was written. Rereads from the cache are left
    /// out of it and shown beside it, because a long chat rereads its whole history on every reply and that figure
    /// would swamp the rest (it is most of the raw total).</summary>
    public static long Fresh(UsageEntry e) => e.Input!.Value + e.CacheWrite!.Value + e.Output!.Value;

    /// <summary>A count in a form that reads at a glance: 950, 12.3K, 2.6M, 1.2B.</summary>
    public static string Short(long n) => n switch
    {
        < 1_000 => n.ToString(CultureInfo.InvariantCulture),
        < 999_500 => Scaled(n / 1_000.0, "K"),
        < 999_500_000 => Scaled(n / 1_000_000.0, "M"),
        _ => Scaled(n / 1_000_000_000.0, "B"),
    };
    private static string Scaled(double value, string unit) => value.ToString(value >= 99.95 ? "0" : "0.#", CultureInfo.InvariantCulture) + unit;

    /// <summary>The request's kind as the app's buttons name it.</summary>
    public static string KindName(string kind) => kind switch
    {
        RequestKind.Map => "Map", RequestKind.Review => "Second pass", RequestKind.Board => "Board text", RequestKind.Fill => "Fill in weights",
        RequestKind.Tests => "Test links", RequestKind.Update => "Update the table",
        { Length: > 0 } => kind, _ => "Request",
    };

    /// <summary>An entry's amount, for the Summary tab. "in" is everything sent that was not read back from the
    /// cache (new input plus what was written to the cache), and "cached" is what was read back from it.</summary>
    public static string Amount(UsageEntry e)
    {
        if (e.Counted)
        {
            return $"{Short(Fresh(e))} tokens: {Short(e.Input!.Value + e.CacheWrite!.Value)} in / {Short(e.Output!.Value)} out, plus {Short(e.CacheRead!.Value)} reread from cache"
                + (e.Helpers is { } h ? h == 1 ? ", 1 helper" : $", {h} helpers" : "");
        }
        var meter = e.WeeklyBefore is { } before && e.WeeklyAfter is { } after ? $", weekly meter {Percent(before)} to {Percent(after)}" : "";
        return (e.Tokens is { } t ? $"{Short(t)} tokens reported" : "No token count") + meter;
    }
    private static string Percent(double value) => value.ToString("0.#", CultureInfo.InvariantCulture) + "%";

    private static JsonArray? Parse(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonNode.Parse(File.ReadAllText(path), null, Loose) as JsonArray ?? throw new InvalidDataException($"{path} is not a list."); }
        catch (JsonException ex) { throw new InvalidDataException($"{path} is not valid JSON: {ex.Message}", ex); }
    }
}
