using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModderLords.Foundry;

public sealed class BoardWork
{
    public string Label { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>
/// board.json: the public "why it's this size" text for the donation board, written from the assessment. The maintainer
/// reads it, edits it and pastes it into the board's admin page; the Foundry never sends it anywhere. The board keeps
/// these fields and no others (worker/commissions/src/data.js, cleanWhy), so the limits here are the board's.
/// </summary>
public sealed class BoardText
{
    public const int MaxLength = 4000, MaxDoes = 400, MaxWhy = 700, MaxLabel = 60, MaxOff = 200, MaxWork = 10, MaxOffs = 8;

    public string Does { get; set; } = "";
    public string Why { get; set; } = "";
    public List<BoardWork> Work { get; set; } = [];
    public List<string> Off { get; set; } = [];
    /// <summary>The day it was looked at, as 2026-12-25.</summary>
    public string Assessed { get; set; } = "";
    [JsonPropertyName("mod_version")] public string ModVersion { get; set; } = "";
    [JsonPropertyName("coop_version")] public string CoopVersion { get; set; } = "";

    /// <summary>What would make the board refuse the text or cut it short. <paramref name="rows"/> is how many things the
    /// assessment lists; the work can't add up to more.</summary>
    public static IReadOnlyList<string> Problems(string json, int rows)
    {
        if (string.IsNullOrWhiteSpace(json)) return ["There is no board text."];
        if (json.Trim().Length > MaxLength) return [$"It is over {MaxLength} characters, and the board refuses that."];
        BoardText? t;
        try { t = JsonSerializer.Deserialize<BoardText>(json, FoundryStore.Json); }
        catch (JsonException ex) { return ["It is not valid JSON: " + ex.Message]; }
        if (t == null) return ["It is not a JSON object."];
        var problems = new List<string>();
        if (t.Why.Trim().Length == 0) problems.Add("\"why\" is empty, and the board needs it.");
        if (t.Why.Length > MaxWhy) problems.Add($"\"why\" is over {MaxWhy} characters; the board would cut it.");
        if (t.Does.Length > MaxDoes) problems.Add($"\"does\" is over {MaxDoes} characters; the board would cut it.");
        if (t.Work.Count > MaxWork) problems.Add($"\"work\" has more than {MaxWork} lines; the board would drop the rest.");
        if (t.Off.Count > MaxOffs) problems.Add($"\"off\" has more than {MaxOffs} lines; the board would drop the rest.");
        foreach (var w in t.Work)
        {
            if (w.Label.Trim().Length == 0 || w.Count is < 1 or > 999) problems.Add($"A \"work\" line needs a label and a count from 1 to 999 (\"{w.Label}\": {w.Count}).");
            if (w.Label.Length > MaxLabel) problems.Add($"The \"work\" label \"{w.Label[..20]}…\" is over {MaxLabel} characters.");
        }
        if (t.Off.Any(o => o.Length > MaxOff)) problems.Add($"An \"off\" line is over {MaxOff} characters; the board would cut it.");
        if (t.Assessed.Length > 0 && !DateOnly.TryParseExact(t.Assessed, "yyyy-MM-dd", out _)) problems.Add("\"assessed\" must be a day such as 2026-12-25.");
        if (rows > 0 && t.Work.Sum(w => w.Count) > rows) problems.Add($"The work adds up to {t.Work.Sum(w => w.Count)}, but the assessment lists {rows} things.");
        return problems;
    }
}
