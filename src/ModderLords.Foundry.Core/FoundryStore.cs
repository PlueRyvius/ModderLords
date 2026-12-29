using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModderLords.Foundry;

/// <summary>
/// The Foundry's folder. Every mod has its own folder of plain files, so closing the app loses nothing and any Claude
/// Code session can pick a mod up. It is kept out of the repo because it holds other people's mods and decompiled code.
/// </summary>
public sealed class FoundryStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly string[] DefaultShipped =
        ["Retinues", "ModularSmithing2", "BellumCivile.CoopCompat", "BetterEconomy.CoopCompat", "ModderLords.Compat", "CoopWarehouses"];

    private const string DefaultRules = """
        # House rules

        Design answers that hold for every mod. Claude reads these before asking a question.

        - Full is the goal: every feature works for every player, or is listed as off with the reason.
        - Coop work never removes anything from single player.
        - The host's settings win.
        """;

    public string Root { get; }
    public string ModsDir => Path.Combine(Root, "mods");
    public string VersionsDir => Path.Combine(Root, "versions");
    public string RulesPath => Path.Combine(Root, "house-rules.md");
    private string ShippedPath => Path.Combine(Root, "shipped.json");
    private string JobsPath => Path.Combine(Root, "jobs.json");
    private string SettingsPath => Path.Combine(Root, "settings.json");

    public FoundryStore(string? root = null)
    {
        var overridden = Environment.GetEnvironmentVariable("MODDERLORDS_FOUNDRY_DIR");
        Root = root ?? (string.IsNullOrEmpty(overridden)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ModderLords Foundry")
            : overridden);
        Directory.CreateDirectory(ModsDir);
    }

    public string ModDir(string id) => Path.Combine(ModsDir, SafeName(id));
    /// <summary>The Foundry's own copy of the repository our module for this mod is in. See <see cref="OursCopy"/>.</summary>
    public string OursDir(string id) => Path.Combine(Root, "ours", SafeName(id));
    public string AssessmentPath(string id) => Path.Combine(ModDir(id), "assessment.json");
    /// <summary>The table as it was before the mod was sent to be mapped again. Gone once the new table is taken in.</summary>
    public string PreviousAssessmentPath(string id) => Path.Combine(ModDir(id), "assessment.previous.json");
    /// <summary>What a fill request hands back: a list of row ids with their weight.</summary>
    public string FillPath(string id) => Path.Combine(ModDir(id), "fill.json");
    /// <summary>What a tests request hands back: which in-game suites cover which rows.</summary>
    public string TestsPath(string id) => Path.Combine(ModDir(id), "tests.json");
    public TestLinks? LoadTests(string id) => Read<TestLinks>(TestsPath(id));
    public string ReviewPath(string id) => Path.Combine(ModDir(id), "review.json");
    public string BackgroundPath(string id) => Path.Combine(ModDir(id), "background.json");
    public string BoardPath(string id) => Path.Combine(ModDir(id), "board.json");
    public string FeaturesPath(string id) => Path.Combine(ModDir(id), "features.json");
    /// <summary>What each request for this mod used: a list of entries. The app adds one when a request ends. See <see cref="UsageLog"/>.</summary>
    public string UsagePath(string id) => Path.Combine(ModDir(id), "usage.json");
    /// <summary>What our own module for this mod does wrongly. Private: it never goes to the board.</summary>
    public string FaultsPath(string id) => Path.Combine(ModDir(id), "faults.json");
    /// <summary>The faults a second pass found while reading our module, before they are merged into the list.</summary>
    public string FaultsReviewPath(string id) => Path.Combine(ModDir(id), "faults-review.json");
    /// <summary>The version before the one in <c>module</c> and <c>code</c>, with its own <c>module</c> and <c>code</c>. Only one is kept.</summary>
    public string PreviousDir(string id) => Path.Combine(ModDir(id), "previous");
    /// <summary>What a new version changed: files, background parts. Written when one is taken in. See <see cref="Versions"/>.</summary>
    public string ChangedPath(string id) => Path.Combine(ModDir(id), "changed.json");
    public VersionChange? LoadChanged(string id) => Read<VersionChange>(ChangedPath(id));
    public void SaveChanged(string id, VersionChange change) => Write(ChangedPath(id), change);
    /// <summary>What an update request hands back: rows to add, change and drop.</summary>
    public string UpdatePath(string id) => Path.Combine(ModDir(id), "update.json");
    /// <summary>What each update did to the table, newest first.</summary>
    public string UpdateLogPath(string id) => Path.Combine(ModDir(id), "update-log.json");
    public List<UpdateLogEntry> LoadUpdateLog(string id) => Read<List<UpdateLogEntry>>(UpdateLogPath(id)) ?? [];
    public void SaveUpdateLog(string id, IReadOnlyList<UpdateLogEntry> log) => Write(UpdateLogPath(id), log.Take(50).ToList());
    /// <summary>How a mod too big for one reading is cut into parts. Written by the app only. See <see cref="Parts"/>.</summary>
    public string PartsPath(string id) => Path.Combine(ModDir(id), "parts.json");
    public PartsFile? LoadParts(string id) => Read<PartsFile>(PartsPath(id));
    public void SaveParts(string id, PartsFile parts) => Write(PartsPath(id), parts);
    public string CodeDir(string id) => Path.Combine(ModDir(id), "code");
    public string ModuleDir(string id) => Path.Combine(ModDir(id), "module");

    /// <summary>A module id becomes a folder name, so it may hold only characters that cannot leave the mods folder.</summary>
    public static string SafeName(string id)
    {
        var name = new string(id.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' ? c : '_').ToArray()).Trim(' ', '.');
        if (name.Length == 0) throw new InvalidDataException("The mod has no usable id.");
        return name;
    }

    public IReadOnlyList<ModStatus> LoadMods() => Directory.EnumerateDirectories(ModsDir)
        .Select(d => Read<ModStatus>(Path.Combine(d, "status.json"))).OfType<ModStatus>()
        .OrderByDescending(m => m.AddedAt).ToList();

    public void Save(ModStatus mod) => Write(Path.Combine(ModDir(mod.Id), "status.json"), mod);

    /// <summary>The mod's table. Rows without an id are given one here, and the file is saved so the ids stay.</summary>
    public Assessment? LoadAssessment(string id)
    {
        var a = Read<Assessment>(AssessmentPath(id));
        if (a != null && TableRows.Tidy(a, Read<Assessment>(PreviousAssessmentPath(id)))) Save(id, a);
        return a;
    }

    /// <summary>Call before the mod is sent to be mapped again: keeps a copy of the table for <see cref="TakeRemap"/>.</summary>
    public void KeepPrevious(string id)
    {
        if (TakeRemap(id) is { } a) Write(PreviousAssessmentPath(id), a);   // a re-map that never finished is taken in first
    }

    /// <summary>The table after a map. When a copy of the one before was kept, what the map cannot know (the suites)
    /// is carried over to the rows that kept their id, and the copy is removed.</summary>
    public Assessment? TakeRemap(string id)
    {
        var a = LoadAssessment(id);
        if (a == null || Read<Assessment>(PreviousAssessmentPath(id)) is not { } previous) return a;
        TableRows.Carry(previous, a);
        Save(id, a);
        File.Delete(PreviousAssessmentPath(id));
        return a;
    }

    public List<Correction> LoadFill(string id) => Read<List<Correction>>(FillPath(id)) ?? [];
    public void Save(string id, Assessment a) => Write(AssessmentPath(id), a);
    public Review? LoadReview(string id) => Read<Review>(ReviewPath(id));

    public IReadOnlyList<BackgroundPart> LoadBackground(string id) => Read<List<BackgroundPart>>(BackgroundPath(id)) ?? [];
    public void SaveBackground(string id, IReadOnlyList<BackgroundPart> parts) => Write(BackgroundPath(id), parts);

    /// <summary>The board text as it was written or last edited; empty when there is none.</summary>
    public string LoadBoard(string id) => File.Exists(BoardPath(id)) ? File.ReadAllText(BoardPath(id)) : "";
    public void SaveBoard(string id, string json) => File.WriteAllText(BoardPath(id), json);

    /// <summary>The mod's features. A file that names rows by their place in the table is changed to row ids and saved.</summary>
    public List<Feature> LoadFeatures(string id)
    {
        var list = Read<List<Feature>>(FeaturesPath(id)) ?? [];
        if (list.Any(f => f.Rows.Any(Feature.IsPlace)) && LoadAssessment(id) is { } a && Feature.ToIds(list, a.Rows)) SaveFeatures(id, list);
        return list;
    }
    public void SaveFeatures(string id, IReadOnlyList<Feature> list) => Write(FeaturesPath(id), list);

    /// <summary>The mod's faults; an empty list when there is no file. Faults without an id are given one here, and
    /// the file is saved so the ids stay. A file that cannot be read throws, and is left as it is.</summary>
    public FaultList LoadFaults(string id)
    {
        var list = Faults.ReadFile(FaultsPath(id));
        if (list != null && Faults.Tidy(list)) SaveFaults(id, list);
        return list ?? new();
    }
    public void SaveFaults(string id, FaultList list) => Write(FaultsPath(id), list);

    /// <summary>After a second pass: merges faults-review.json into faults.json. It never throws for a file that is
    /// missing or cannot be read, because the faults must not stop the second pass. It returns a line to show when
    /// there is something to say, else null. <paramref name="expected"/> is true when the second pass was asked for
    /// the file, which it is only for a mod that has our own module.</summary>
    public string? MergeFaultsReview(string id, bool expected)
    {
        try
        {
            if (Faults.ReadFile(FaultsReviewPath(id)) is not { } found)
                return expected ? "The second pass wrote no faults-review.json, so the faults list is as it was." : null;
            var list = LoadFaults(id);
            var merge = Faults.Merge(list, found.Faults);
            SaveFaults(id, list);
            return $"Faults from the second pass: {merge.Added} new, {merge.Refreshed} already listed."
                + (merge.LeftOut > 0 ? $" {merge.LeftOut} left out for saying nothing or naming no place." : "");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return "The faults from the second pass were not taken in, and the faults list is as it was: " + ex.Message;
        }
    }

    public List<ShippedMod> LoadShipped() => Read<List<ShippedMod>>(ShippedPath)
        ?? DefaultShipped.Select(id => new ShippedMod { Id = id, Name = id }).ToList();
    public void Save(IEnumerable<ShippedMod> mods) => Write(ShippedPath, mods.ToList());

    public List<JobRecord> LoadJobs() => Read<List<JobRecord>>(JobsPath) ?? [];
    public void Save(IEnumerable<JobRecord> jobs) => Write(JobsPath, jobs.Take(500).ToList());

    public FoundrySettings LoadSettings() => Read<FoundrySettings>(SettingsPath) ?? new();
    public void Save(FoundrySettings settings) => Write(SettingsPath, settings);

    public string LoadRules() => File.Exists(RulesPath) ? File.ReadAllText(RulesPath) : DefaultRules;
    public void SaveRules(string text) => File.WriteAllText(RulesPath, text);

    /// <summary>Null when the file is missing. A file that cannot be read throws with its name: it is never replaced silently.</summary>
    public static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (JsonException ex) { throw new InvalidDataException($"{path} is not valid JSON: {ex.Message}", ex); }
    }

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, overwrite: true);
    }
}

public sealed class FoundrySettings
{
    public bool Dark { get; set; } = true;
    /// <summary>The folder the in-game results history (history.jsonl) is read from. Empty: the harness's own
    /// tests folder on this PC. See <see cref="InGame.Folder"/>.</summary>
    public string TestHistoryDir { get; set; } = "";

}
