using System.Globalization;
using System.Text;
using System.Text.Json;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;
using ModderLords.Core.Updates;

namespace ModderLords.Core.Compat;

/// <summary>
/// One entry of Coodsz's community compatibility list (<c>compat-list/mods.json</c> in Coodsz/Coodsz-Coop-and-Friends):
/// what players reported about a mod under Coop. Only <see cref="Id"/>, <see cref="Name"/>, <see cref="Status"/>,
/// <see cref="Works"/> and <see cref="Broken"/> are always there.
/// </summary>
public sealed class CommunityMod
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Works, Broken, ClientOnly or Unknown, as the list spells it. Anything else is kept as written.</summary>
    public string Status { get; init; } = "Unknown";
    public int Works { get; init; }
    public int Broken { get; init; }
    /// <summary>The Coop version the reports were made on, e.g. "v0.1.6".</summary>
    public string? Coop { get; init; }
    public string? Note { get; init; }
    public string? LastReport { get; init; }
    public ulong? Workshop { get; init; }
    public long? Nexus { get; init; }
    public string? Category { get; init; }
    public List<string> TestedWith { get; init; } = new();
    /// <summary>The <see cref="Id"/> was guessed (from the name, mostly), not read from the mod's manifest.</summary>
    public bool IdGuess { get; init; }

    /// <summary>Whether there is anything to show: a status, a report or a note. Most of the list is none of these.</summary>
    public bool HasNews => !Status.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || Works > 0 || Broken > 0
                           || !string.IsNullOrWhiteSpace(Note);
}

/// <summary>What the Mods tab's Community chip shows for one mod. Never acted on: the launcher goes by <see cref="CompatDb"/> alone.</summary>
/// <param name="Mod">The list's entry, or null when only a compat record matched.</param>
/// <param name="Record">Coodsz's record for the mod in our own format (<c>compat-list/compat-records.json</c>), if any.</param>
/// <param name="OlderCoop">The reports were made on a Coop older than the one installed.</param>
/// <param name="ByWorkshop">Matched on the Workshop item id rather than the module id.</param>
public sealed record CommunityBadge(CommunityMod? Mod, CompatRecord? Record, bool OlderCoop, bool ByWorkshop)
{
    /// <summary>The status word: the list's, else the record's verdict.</summary>
    public string Status => Mod?.Status ?? Record?.Verdict.ToString() ?? "Unknown";
    public string? Coop => Mod?.Coop ?? Record?.TestedCoopVersion;
}

/// <summary>
/// Coodsz's community compatibility list, matched against installed mods. Shown beside ModderLords' own verdicts,
/// never in place of them: nothing here feeds roles, folders, settings or load order.
///
/// Matching: the Workshop item id first, which is a fact about the installed copy; then the module id. Most of the
/// list's ids are guesses (<see cref="CommunityMod.IdGuess"/>), and a guessed id counts only when the name agrees too,
/// so a mod is not credited with reports about a different mod that happens to share a guessed id.
/// </summary>
public sealed class CommunityCompat
{
    public const string ModsUrl = "https://raw.githubusercontent.com/Coodsz/Coodsz-Coop-and-Friends/main/compat-list/mods.json";
    public const string RecordsUrl = "https://raw.githubusercontent.com/Coodsz/Coodsz-Coop-and-Friends/main/compat-list/compat-records.json";

    private readonly Dictionary<ulong, List<CommunityMod>> _byWorkshop = new();
    private readonly Dictionary<string, List<CommunityMod>> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CompatRecord> _records = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CommunityMod> Mods { get; }
    public IReadOnlyCollection<CompatRecord> Records => _records.Values;

    public static readonly CommunityCompat Empty = new(Array.Empty<CommunityMod>(), Array.Empty<CompatRecord>());

    public CommunityCompat(IReadOnlyList<CommunityMod> mods, IEnumerable<CompatRecord> records)
    {
        Mods = mods;
        foreach (var m in mods)
        {
            if (m.Workshop is { } w) Add(_byWorkshop, w, m);
            if (m.Id.Length > 0) Add(_byId, m.Id, m);
        }
        foreach (var r in records)
            if (r.Id.Length > 0) _records.TryAdd(r.Id, r);
    }

    private static void Add<TKey>(Dictionary<TKey, List<CommunityMod>> map, TKey key, CommunityMod m) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<CommunityMod>();
        list.Add(m);
    }

    /// <summary>The cached lists in the user's data folder; <see cref="Empty"/> when none has been downloaded.</summary>
    public static CommunityCompat LoadCached(CommunityModsRemote mods, CommunityRecordsRemote records) =>
        new(mods.TryReadCache() ?? new List<CommunityMod>(), records.TryReadCache() ?? new List<CompatRecord>());

    /// <summary>
    /// The chip for a mod, or null when the list says nothing about it. <paramref name="installedCoop"/> is the Coop
    /// version this install runs (manifest form); reports on an older one are marked as such.
    /// </summary>
    public CommunityBadge? For(string moduleId, string? moduleName, ulong? workshopId, string? installedCoop)
    {
        CommunityMod? mod = null;
        var byWorkshop = false;
        if (workshopId is { } w && _byWorkshop.TryGetValue(w, out var ws))
        {
            mod = Best(ws);
            byWorkshop = true;
        }
        if (mod is null && _byId.TryGetValue(moduleId, out var ids))
            mod = Best(ids.Where(m => !m.IdGuess || NameMatches(m.Name, moduleName)));
        if (mod is not null && !mod.HasNews) mod = null;

        var record = _records.GetValueOrDefault(moduleId);
        if (mod is null && record is null) return null;
        var coop = mod?.Coop ?? record?.TestedCoopVersion;
        return new CommunityBadge(mod, record, IsOlder(coop, installedCoop), mod is not null && byWorkshop);
    }

    /// <summary>Two entries for one mod: the one with the most reports, then the one with something to say.</summary>
    private static CommunityMod? Best(IEnumerable<CommunityMod> candidates) =>
        candidates.OrderByDescending(m => m.Works + m.Broken).ThenByDescending(m => m.HasNews).FirstOrDefault();

    /// <summary>
    /// The list's name against the manifest's name, ignoring case, spaces and punctuation: "Adjustable Bandits" is
    /// "AdjustableBandits" is "adjustable-bandits". Nothing looser - a near miss is a different mod as often as not.
    /// Never against the module id: a guessed id is mostly the name itself, so that would confirm the guess with itself.
    /// </summary>
    public static bool NameMatches(string listed, string? moduleName)
    {
        var want = Fold(listed);
        return want.Length > 0 && want == Fold(moduleName);
    }

    private static string Fold(string? s) =>
        s is null ? "" : new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>True only when both versions read and the reported one is the older. An unreadable version says nothing.</summary>
    public static bool IsOlder(string? reported, string? installed) =>
        ParseCoop(reported) is { } r && ParseCoop(installed) is { } i && r < i;

    /// <summary>"v0.1.6", "0.1.6", "v0.1.8.0" → 0.1.6 / 0.1.8. Null for anything else.</summary>
    public static Version? ParseCoop(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var s = v.Trim().TrimStart('v', 'V', 'e', 'E');
        var digits = new string(s.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).TrimEnd('.');
        if (!Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var parsed)) return null;
        return new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
    }

    /// <summary>
    /// The Workshop item a module was installed from: the folder under <c>steamapps\workshop\content\261550\</c>.
    /// Null for a module anywhere else.
    /// </summary>
    public static ulong? WorkshopIdOf(DiscoveredModule module) => WorkshopIdOf(module.FolderPath);

    public static ulong? WorkshopIdOf(string folderPath)
    {
        var parts = folderPath.Split('\\', '/');
        var app = ModuleCatalog.BannerlordAppId.ToString(CultureInfo.InvariantCulture);
        for (var i = 1; i + 1 < parts.Length; i++)
            if (parts[i] == app && parts[i - 1].Equals("content", StringComparison.OrdinalIgnoreCase))
                return ulong.TryParse(parts[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
        return null;
    }

    // ---- parsing -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Reads <c>mods.json</c> leniently: the file is another project's, so an entry this launcher cannot read is
    /// skipped rather than costing the rest, numbers are accepted as strings and the other way round, and unknown
    /// fields are ignored. Throws only when the file is not JSON or has no <c>mods</c> array.
    /// </summary>
    public static List<CommunityMod> ParseMods(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !TryGet(doc.RootElement, "mods", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("no mods list");
        var mods = new List<CommunityMod>();
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var id = Text(e, "id")?.Trim() ?? "";
            var name = Text(e, "name")?.Trim() ?? "";
            if (id.Length == 0 && name.Length == 0) continue;
            mods.Add(new CommunityMod
            {
                Id = id,
                Name = name,
                Status = Text(e, "status")?.Trim() is { Length: > 0 } s ? s : "Unknown",
                Works = (int)Math.Clamp(Number(e, "works") ?? 0, 0, int.MaxValue),
                Broken = (int)Math.Clamp(Number(e, "broken") ?? 0, 0, int.MaxValue),
                Coop = Text(e, "coop")?.Trim() is { Length: > 0 } c ? c : null,
                Note = Text(e, "note")?.Trim() is { Length: > 0 } n ? n : null,
                LastReport = Text(e, "lastReport")?.Trim() is { Length: > 0 } l ? l : null,
                Workshop = Number(e, "workshop") is { } w && w > 0 ? (ulong)w : null,
                Nexus = Number(e, "nexus") is { } x && x > 0 ? x : null,
                Category = Text(e, "category")?.Trim() is { Length: > 0 } cat ? cat : null,
                TestedWith = TryGet(e, "testedWith", out var tw) && tw.ValueKind == JsonValueKind.Array
                    ? tw.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).ToList()
                    : new List<string>(),
                IdGuess = TryGet(e, "idGuess", out var g) && (g.ValueKind == JsonValueKind.True
                          || g.ValueKind == JsonValueKind.String && bool.TryParse(g.GetString(), out var gb) && gb),
            });
        }
        return mods;
    }

    /// <summary>
    /// Reads <c>compat-records.json</c>, which is in our own record format, as leniently as our own files are read
    /// (<see cref="CompatDb.Parse"/>), keeping only records that have an id. An empty list is a valid file.
    /// </summary>
    public static List<CompatRecord> ParseRecords(string json)
    {
        CompatDbFile file;
        try { file = CompatDb.Parse(json); }
        catch (NullReferenceException) { throw new InvalidDataException("no record list"); }
        return (file.Records ?? new List<CompatRecord>()).Where(r => r is not null && r.Id.Length > 0).ToList();
    }

    internal static string Decode(byte[] bytes) =>
        new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');

    private static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        foreach (var p in e.EnumerateObject())
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        value = default;
        return false;
    }

    private static string? Text(JsonElement e, string name) =>
        !TryGet(e, name, out var v) ? null
        : v.ValueKind == JsonValueKind.String ? v.GetString()
        : v.ValueKind == JsonValueKind.Number ? v.GetRawText()
        : null;

    private static long? Number(JsonElement e, string name) =>
        !TryGet(e, name, out var v) ? null
        : v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n
        : v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s
        : null;
}

/// <summary>Whether the community list is fetched and shown at all.</summary>
public static class CommunityCompatSwitch
{
    /// <summary>Set to 0 (or off / false / no) to neither download Coodsz's community list nor show a downloaded one.</summary>
    public const string EnvVar = "MODDERLORDS_COMMUNITY_COMPAT";

    /// <summary>
    /// Its own variable, and also the compat database's switches: "use data newer than this release" covers this
    /// list too, so turning that off leaves the launcher talking to nobody but the updater.
    /// </summary>
    public static bool Enabled =>
        CompatDbRemote.EnabledFor(Environment.GetEnvironmentVariable(EnvVar))
        && CompatDbRemote.EnabledFor(Environment.GetEnvironmentVariable(CompatDbRemote.EnvVar))
        && UiStateStore.Load().DownloadCompatDb;

    internal static Version Running => typeof(CommunityCompat).Assembly.GetName().Version ?? new Version(0, 0, 0);
}

/// <summary>
/// Coodsz's <c>mods.json</c>, fetched with a plain GET and cached so the Mods tab shows it offline. There is no bundled
/// copy to measure a download against: any file that parses and has a mods list is taken.
/// </summary>
public sealed class CommunityModsRemote : RemoteDataFile<object?, List<CommunityMod>>
{
    public const string CacheFileName = "community-mods.remote.json";
    public const string MetaFileName = "community-mods.remote.meta.json";
    /// <summary>The file was 140 KB at 585 entries.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    public CommunityModsRemote(string directory, Version running, bool enabled = true)
        : base(directory, CacheFileName, MetaFileName, running, enabled) { }

    public static CommunityModsRemote Default => new(ProfileStore.RootDir, CommunityCompatSwitch.Running, CommunityCompatSwitch.Enabled);

    protected override string SourceUrl => CommunityCompat.ModsUrl;
    protected override int ByteLimit => MaxBytes;
    protected override string Agent => "ModderLords-community-compat";
    protected override List<CommunityMod> Check(byte[] bytes, object? bundled) => CommunityCompat.ParseMods(CommunityCompat.Decode(bytes));

    public List<CommunityMod>? TryReadCache() => ReadCache(null)?.Content;
}

/// <summary>Coodsz's <c>compat-records.json</c> (our own record format), fetched and cached like <see cref="CommunityModsRemote"/>.</summary>
public sealed class CommunityRecordsRemote : RemoteDataFile<object?, List<CompatRecord>>
{
    public const string CacheFileName = "community-records.remote.json";
    public const string MetaFileName = "community-records.remote.meta.json";
    public const int MaxBytes = 2 * 1024 * 1024;

    public CommunityRecordsRemote(string directory, Version running, bool enabled = true)
        : base(directory, CacheFileName, MetaFileName, running, enabled) { }

    public static CommunityRecordsRemote Default => new(ProfileStore.RootDir, CommunityCompatSwitch.Running, CommunityCompatSwitch.Enabled);

    protected override string SourceUrl => CommunityCompat.RecordsUrl;
    protected override int ByteLimit => MaxBytes;
    protected override string Agent => "ModderLords-community-compat";
    protected override List<CompatRecord> Check(byte[] bytes, object? bundled) => CommunityCompat.ParseRecords(CommunityCompat.Decode(bytes));

    public List<CompatRecord>? TryReadCache() => ReadCache(null)?.Content;
}
