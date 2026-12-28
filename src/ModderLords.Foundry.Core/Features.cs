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
    public const int MaxLabel = 80, MaxNote = 120, Max = 30;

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
            foreach (var r in f.Rows)
            {
                if (!ids.Contains(r)) problems.Add($"\"{f.Label}\" names row {r}, and the table has no such row.");
                else if (!seen.Add(r)) problems.Add($"Row {r} is in more than one feature.");
            }
        }
        return problems;
    }

    public static IReadOnlyList<BoardFeature> ForBoard(IEnumerable<Feature> list) =>
        list.Select(f => new BoardFeature(f.Label.Trim(), f.State, Math.Max(1, f.Rows.Count), f.Note.Trim().Length > 0 ? f.Note.Trim() : null)).ToList();

    /// <summary>How many of this feature's rows our own module has built or partly built, as read from its code.
    /// Only rows that need work count. It stands beside <see cref="State"/>, which only the maintainer sets.</summary>
    public OursCount Read(Assessment? assessment)
    {
        if (assessment == null) return new(0, 0, 0);
        var mine = Rows.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return TableRows.CountOurs(assessment.Rows.Where(r => mine.Contains(r.Id)));
    }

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
