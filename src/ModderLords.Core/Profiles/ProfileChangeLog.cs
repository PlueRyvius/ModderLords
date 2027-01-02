using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModderLords.Core.Profiles;

/// <summary>One mod's setting before and after a save. <see cref="What"/> names it: Role, Enabled, ServerAuthoritative...</summary>
public sealed record ModChange(string Id, string What, string? From, string? To);

/// <summary>
/// One line of the log. <see cref="Kind"/> is <c>opened</c> (with every ticked mod's role), <c>edited</c> (someone used
/// a control, saved or not), <c>saved</c> (what the file held before and after) or <c>did</c> (an action, such as a
/// launch, that says in what order things happened; <see cref="Save"/> is the save's code). <see cref="By"/> is the code that
/// did it. <see cref="OtherWriter"/>: the file on disk was not what this process last read or wrote, so another copy of
/// ModderLords, or a person, changed it in between.
/// </summary>
public sealed record ProfileChange(DateTime AtUtc, string Kind, string Profile, string By, string App, int Process,
    bool OtherWriter = false, IReadOnlyList<ModChange>? Mods = null, IReadOnlyList<string>? Settings = null,
    IReadOnlyList<string>? On = null, string? Note = null, string? Save = null);

/// <summary>
/// What changed a profile's mods, and when (<c>logs\profile-changes.jsonl</c>). A host's role changed between two
/// launches and nothing in the report could say how, so every save is compared with the file it replaces, and the
/// controls that change a role say so themselves. Problem reports carry the file.
///
/// It goes to someone else, so a profile is a short code rather than its name, and settings other than the mods' are
/// named without their values: the server password is one of them. It never throws: a log must not stop a save.
/// </summary>
public static class ProfileChangeLog
{
    public const string FileName = "profile-changes.jsonl";
    public const string OldFileName = "profile-changes.old.jsonl";

    /// <summary>The file is started afresh (the old one kept) once it passes this size.</summary>
    public const long FileCap = 256 * 1024;

    private static readonly object Gate = new();
    /// <summary>What this process last read from or wrote to each profile file.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Line = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static string FilePath => Path.Combine(ProfileStore.RootDir, "logs", FileName);

    /// <summary>A profile was opened from disk: the roles it starts with.</summary>
    public static void Opened(Profile profile, string by) => Safely(() =>
    {
        var path = ProfileStore.PathFor(profile.Name);
        var json = File.Exists(path) ? File.ReadAllText(path) : null;
        Append(New("opened", profile.Name, by) with { OtherWriter = Moved(path, json), On = OnList(profile) });
        if (json is not null) Known[path] = Hash(json);
    });

    /// <summary>Someone used a control that changes one mod. Written straight away: the edit may never be saved.</summary>
    public static void Edited(string profileName, string by, ModChange change) =>
        Safely(() => Append(New("edited", profileName, by) with { Mods = [change] }));

    /// <summary>Something that changes several mods at once, such as adding dropped mods.</summary>
    public static void Edited(string profileName, string by, string note) =>
        Safely(() => Append(New("edited", profileName, by) with { Note = note }));

    /// <summary>
    /// The save to host changed: picked in the list, typed, or chosen by the app. A host's world was "lost" because this
    /// happened while another one ran, and the log had only the next save of the profile. Both saves are codes.
    /// </summary>
    public static void SaveChosen(string profileName, string by, string? from, string? to) => Safely(() =>
    {
        static string? Code(string? save) => string.IsNullOrWhiteSpace(save) ? null : Support.LaunchHistory.Code(save);
        if (Code(from) == Code(to)) return;
        Append(New("edited", profileName, by) with { Settings = ["SaveName"], Save = Code(to), Note = "was " + (Code(from) ?? "none") });
    });

    /// <summary>At most this many settings are named in one line; the rest are counted.</summary>
    public const int MaxSettings = 50;

    /// <summary>
    /// Settings kept outside the profile file (gameplay settings, a mod's own) were changed. By name only: a value can
    /// be a password.
    /// </summary>
    public static void SettingsChanged(string profileName, string by, IEnumerable<string> settings, string? note = null) => Safely(() =>
    {
        var names = settings.ToList();
        if (names.Count == 0) return;
        if (names.Count > MaxSettings) names = [.. names.Take(MaxSettings), $"and {names.Count - MaxSettings} more"];
        Append(New("edited", profileName, by) with { Settings = names, Note = note });
    });

    /// <summary>
    /// Someone did something that matters when a problem is put in order: launched, stopped, loaded an older save. The
    /// note is ours, never anything typed; a save is written as a code (<see cref="Support.LaunchHistory.Code"/>).
    /// </summary>
    public static void Did(string profileName, string action, string? note = null, string? saveName = null) =>
        Safely(() => Append(New("did", profileName, action) with
        {
            Note = note, Save = string.IsNullOrWhiteSpace(saveName) ? null : Support.LaunchHistory.Code(saveName),
        }));

    /// <summary>A profile file is about to be replaced. <paramref name="before"/> is null for a new one.</summary>
    internal static void Saved(Profile profile, string path, string? before, string after, string by) => Safely(() =>
    {
        var other = Moved(path, before);
        Known[path] = Hash(after);
        if (before is null)
        {
            Append(New("saved", profile.Name, by) with { Note = "new profile", On = OnList(profile) });
            return;
        }
        var (mods, settings) = Compare(before, after);
        if (mods.Count == 0 && settings.Count == 0 && !other) return;
        Append(New("saved", profile.Name, by) with
        {
            OtherWriter = other, Mods = mods.Count > 0 ? mods : null, Settings = settings.Count > 0 ? settings : null,
        });
    });

    /// <summary>What differs between two profile files: the mods' settings with values, everything else by name only.</summary>
    internal static (List<ModChange> Mods, List<string> Settings) Compare(string before, string after)
    {
        var mods = new List<ModChange>();
        var settings = new List<string>();
        var a = Parse(before);
        var b = Parse(after);
        var old = Mods(a);
        var now = Mods(b);
        foreach (var (id, was) in old)
        {
            if (!now.TryGetValue(id, out var isNow)) { mods.Add(new ModChange(id, "removed", Role(was), null)); continue; }
            foreach (var name in was.Select(p => p.Key).Union(isNow.Select(p => p.Key)))
                // Every launch writes down the version it saw; that is not a change anyone made.
                if (name is not ("Id" or "LastVersion") && !JsonNode.DeepEquals(was[name], isNow[name]))
                    mods.Add(new ModChange(id, name, Text(was[name]), Text(isNow[name])));
        }
        foreach (var (id, isNow) in now)
            if (!old.ContainsKey(id)) mods.Add(new ModChange(id, "added", null, Role(isNow)));
        var kept = now.Keys.Where(old.ContainsKey).ToList();
        if (!kept.SequenceEqual(old.Keys.Where(now.ContainsKey), StringComparer.OrdinalIgnoreCase)) settings.Add("order of Mods");

        foreach (var name in a.Select(p => p.Key).Union(b.Select(p => p.Key)).Where(n => n != "Mods"))
        {
            if (JsonNode.DeepEquals(a[name], b[name])) continue;
            if (a[name] is JsonObject x && b[name] is JsonObject y)
                settings.AddRange(x.Select(p => p.Key).Union(y.Select(p => p.Key)).Where(n => !JsonNode.DeepEquals(x[n], y[n])).Select(n => $"{name}.{n}"));
            else settings.Add(name);
        }
        return (mods, settings);
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json) as JsonObject ?? [];

    /// <summary>In file order. A profile names each mod once; were one there twice, the first is used, as a launch does.</summary>
    private static OrderedDictionary<string, JsonObject> Mods(JsonObject profile)
    {
        var result = new OrderedDictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in (profile["Mods"] as JsonArray ?? []).OfType<JsonObject>())
            if (mod["Id"]?.ToString() is { Length: > 0 } id) result.TryAdd(id, mod);
        return result;
    }

    private static string Role(JsonObject mod) => $"{mod["Role"]}{(mod["Enabled"]?.ToString() == "false" ? ", off" : "")}";
    private static string? Text(JsonNode? value) => value is null ? null : value is JsonValue v ? v.ToString() : value.ToJsonString();
    private static List<string> OnList(Profile profile) => profile.EnabledMods.Select(m => $"{m.Id}={m.Role}").ToList();

    /// <summary>The file is not what this process last read or wrote. Unknown files are not counted.</summary>
    private static bool Moved(string path, string? json) => Known.TryGetValue(path, out var hash) && json is not null && hash != Hash(json);

    private static ProfileChange New(string kind, string profileName, string by) => new(DateTime.UtcNow, kind, Hash(profileName.ToLowerInvariant())[..8], by,
        typeof(ProfileChangeLog).Assembly.GetName().Version?.ToString(3) ?? "", Environment.ProcessId);

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static void Append(ProfileChange change)
    {
        var path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var info = new FileInfo(path);
        if (info.Exists && info.Length > FileCap) File.Move(path, Path.Combine(info.DirectoryName!, OldFileName), overwrite: true);
        // Shared, so a second copy of ModderLords writing at the same moment loses neither line.
        using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        file.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(change, Line) + Environment.NewLine));
    }

    private static void Safely(Action write)
    {
        try { lock (Gate) write(); }
        catch (Exception) { }   // whatever went wrong, the profile itself still has to open or save
    }
}
