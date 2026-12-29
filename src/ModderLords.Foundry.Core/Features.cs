using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModderLords.Foundry;

/// <summary>
/// One feature on a mod's Status tab: a group of the table's rows under a name a player would use, with how far it is.
/// features.json holds the list. Claude makes the groups when it writes the board text; the maintainer sets the states.
/// </summary>
public sealed class Feature
{
    public const string Working = "working", InProgress = "in_progress", Off = "off", Blocked = "blocked", NotStarted = "not_started";
    public static readonly IReadOnlyList<string> States = [NotStarted, InProgress, Working, Off, Blocked];
    public const int MaxLabel = 80, MaxNote = 120, Max = 60;
    /// <summary>The board reads a count of this or more as 1, so a feature may not reach it.</summary>
    public const int CountLimit = 1000;

    public string Label { get; set; } = "";
    /// <summary>The ids of the table's rows this stands for: "R8". A file from before rows had ids holds numbers,
    /// counted from 1 in the table's order; those are read as "8" and turned into ids by <see cref="ToIds"/>.</summary>
    [JsonConverter(typeof(RowRefs))]
    public List<string> Rows { get; set; } = [];
    public string State { get; set; } = NotStarted;
    /// <summary>A few public words, such as why it is off.</summary>
    public string Note { get; set; } = "";

    public static string Name(string state) => state switch
    {
        Working => "Working", InProgress => "In progress", Off => "Off in Coop", Blocked => "Blocked", _ => "Not started",
    };

    /// <summary>True for a row named the old way, by its place in the table.</summary>
    public static bool IsPlace(string row) => row.Length > 0 && row.All(char.IsAsciiDigit);

    /// <summary>Turns rows named by place into ids, for a list from before rows had ids. A place the table does not have
    /// is left as it is, for <see cref="Problems"/> to report. True when anything changed.</summary>
    public static bool ToIds(IReadOnlyList<Feature> list, IReadOnlyList<MapRow> rows)
    {
        var changed = false;
        foreach (var f in list)
            for (var i = 0; i < f.Rows.Count; i++)
            {
                if (!IsPlace(f.Rows[i]) || !int.TryParse(f.Rows[i], NumberStyles.None, CultureInfo.InvariantCulture, out var place) || place < 1 || place > rows.Count) continue;
                f.Rows[i] = rows[place - 1].Id;
                changed = true;
            }
        return changed;
    }

    /// <summary>What is wrong with a list, for a table of <paramref name="rows"/>. Rows left out need nothing done.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyList<Feature> list, IReadOnlyList<MapRow> rows)
    {
        var ids = rows.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        if (list.Count == 0) problems.Add("The feature list is empty.");
        if (list.Count > Max) problems.Add($"There are more than {Max} features, and the board refuses that.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in list)
        {
            if (f.Label.Trim().Length == 0) problems.Add("A feature has no name.");
            if (f.Label.Length > MaxLabel) problems.Add($"\"{f.Label[..20]}…\" is over {MaxLabel} characters.");
            if (f.Note.Length > MaxNote) problems.Add($"The note on \"{f.Label}\" is over {MaxNote} characters.");
            if (!States.Contains(f.State)) problems.Add($"\"{f.Label}\" has a state the board does not know: {f.State}.");
            if (f.Rows.Count == 0) problems.Add($"\"{f.Label}\" stands for no rows.");
            if (f.Count(rows) is var count && count >= CountLimit)
                problems.Add($"\"{f.Label}\" counts for {count} on the board, and the board takes at most {CountLimit - 1} for one feature. Split it into smaller features.");
            foreach (var r in f.Rows)
            {
                if (!ids.Contains(r)) problems.Add($"\"{f.Label}\" names row {r}, and the table has no such row.");
                else if (!seen.Add(r)) problems.Add($"Row {r} is in more than one feature.");
            }
        }
        return problems;
    }

    /// <summary>How much this feature counts for, by importance: its rows' weights added up (<see cref="TableRows.Weigh"/>),
    /// rounded up and never below 1. A row the table does not have counts as a normal one, so a table with no weights
    /// gives the plain number of rows.</summary>
    public int Count(IReadOnlyList<MapRow>? rows)
    {
        var byId = new Dictionary<string, MapRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows ?? []) byId.TryAdd(row.Id ?? "", row);
        return Math.Max(1, (int)Math.Ceiling(Rows.Sum(id => byId.TryGetValue(id, out var row) ? TableRows.Weigh(row.Weight) : 1.0)));
    }

    /// <summary>The list as the board takes it. Each feature's count is its weighted one, for a table of <paramref name="rows"/>.</summary>
    public static IReadOnlyList<BoardFeature> ForBoard(IEnumerable<Feature> list, IReadOnlyList<MapRow>? rows = null) =>
        list.Select(f => new BoardFeature(f.Label.Trim(), f.State, f.Count(rows), f.Note.Trim().Length > 0 ? f.Note.Trim() : null)).ToList();

    /// <summary>Progress by importance, as the board shows it: the weighted counts of the working features, and of all.</summary>
    public static (int Working, int Total) Importance(IReadOnlyList<Feature> list, IReadOnlyList<MapRow>? rows = null) =>
        (list.Where(f => f.State == Working).Sum(f => f.Count(rows)), list.Sum(f => f.Count(rows)));

    /// <summary>A share as a whole percent that never says 0 for something or 100 for less than all.</summary>
    public static int Percent(int part, int total)
    {
        if (total <= 0 || part <= 0) return 0;
        if (part >= total) return 100;
        return Math.Clamp((int)Math.Round(100.0 * part / total, MidpointRounding.AwayFromZero), 1, 99);
    }

    /// <summary>How many of this feature's rows our own module has built or partly built, as read from its code.
    /// Only rows that need work count. It stands beside <see cref="State"/>, which only the maintainer sets.</summary>
    public OursCount Read(Assessment? assessment)
    {
        if (assessment == null) return new(0, 0, 0);
        var mine = Rows.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return TableRows.CountOurs(assessment.Rows.Where(r => mine.Contains(r.Id)));
    }

    /// <summary>Of this feature's rows that need work, how many passed in game (<see cref="InGame.Row"/>).</summary>
    public (int Passed, int Total) Tested(IReadOnlyList<MapRow>? rows, InGame results)
    {
        var mine = Rows.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return results.Count((rows ?? []).Where(r => mine.Contains(r.Id)));
    }

    /// <summary>True when every row of the feature that needs work passed in game and the feature is not Working
    /// yet. It is an offer: only the maintainer's click sets the state.</summary>
    public bool OfferWorking(IReadOnlyList<MapRow>? rows, InGame results) =>
        State != Working && Tested(rows, results) is { Total: > 0 } count && count.Passed == count.Total;

    /// <summary>"9 of 27 working · 4 in progress · …", counted in rows, and beside it how many of the features' rows
    /// the <paramref name="assessment"/> says our own module has built or partly built. A row in two features is
    /// counted once there.</summary>
    public static (int Working, int Total, string Others, int Built, int Partly) Progress(IReadOnlyList<Feature> list, Assessment? assessment = null)
    {
        var read = new Feature { Rows = [.. list.SelectMany(f => f.Rows)] }.Read(assessment);
        int Of(string state) => list.Where(f => f.State == state).Sum(f => f.Rows.Count);
        var rest = new[] { (Of(InProgress), "in progress"), (Of(Off), "off in Coop"), (Of(Blocked), "blocked"), (Of(NotStarted), "not started") }
            .Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}");
        return (Of(Working), list.Sum(f => f.Rows.Count), string.Join(" · ", rest), read.Built, read.Partly);
    }
}

/// <summary>Reads a feature's rows as ids, taking the numbers an older file holds as text.</summary>
public sealed class RowRefs : JsonConverter<List<string>>
{
    public override List<string> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var rows = new List<string>();
        if (reader.TokenType == JsonTokenType.Null) return rows;
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A feature's rows must be a list.");
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            rows.Add(reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString()!.Trim(),
                JsonTokenType.Number when reader.TryGetInt32(out var place) => place.ToString(CultureInfo.InvariantCulture),
                _ => throw new JsonException("A feature's row must be a row id such as \"R8\"."),
            });
        return rows;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var row in value) writer.WriteStringValue(row);
        writer.WriteEndArray();
    }
}
