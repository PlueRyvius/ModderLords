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
    /// <summary>The table's rows this stands for, counted from 1 in the table's order.</summary>
    public List<int> Rows { get; set; } = [];
    public string State { get; set; } = NotStarted;
    /// <summary>A few public words, such as why it is off.</summary>
    public string Note { get; set; } = "";

    public static string Name(string state) => state switch
    {
        Working => "Working", InProgress => "In progress", Off => "Off in Coop", Blocked => "Blocked", _ => "Not started",
    };

    /// <summary>What is wrong with a list, for a table of <paramref name="rows"/> rows. Rows left out need nothing done.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyList<Feature> list, int rows)
    {
        var problems = new List<string>();
        if (list.Count == 0) problems.Add("The feature list is empty.");
        if (list.Count > Max) problems.Add($"There are more than {Max} features, and the board refuses that.");
        var seen = new HashSet<int>();
        foreach (var f in list)
        {
            if (f.Label.Trim().Length == 0) problems.Add("A feature has no name.");
            if (f.Label.Length > MaxLabel) problems.Add($"\"{f.Label[..20]}…\" is over {MaxLabel} characters.");
            if (f.Note.Length > MaxNote) problems.Add($"The note on \"{f.Label}\" is over {MaxNote} characters.");
            if (!States.Contains(f.State)) problems.Add($"\"{f.Label}\" has a state the board does not know: {f.State}.");
            if (f.Rows.Count == 0) problems.Add($"\"{f.Label}\" stands for no rows.");
            foreach (var r in f.Rows)
            {
                if (r < 1 || r > rows) problems.Add($"\"{f.Label}\" names row {r}, and the table has {rows}.");
                else if (!seen.Add(r)) problems.Add($"Row {r} is in more than one feature.");
            }
        }
        return problems;
    }

    public static IReadOnlyList<BoardFeature> ForBoard(IEnumerable<Feature> list) =>
        list.Select(f => new BoardFeature(f.Label.Trim(), f.State, Math.Max(1, f.Rows.Count), f.Note.Trim().Length > 0 ? f.Note.Trim() : null)).ToList();

    /// <summary>"9 of 27 working · 4 in progress · …", counted in rows.</summary>
    public static (int Working, int Total, string Others) Progress(IReadOnlyList<Feature> list)
    {
        int Of(string state) => list.Where(f => f.State == state).Sum(f => f.Rows.Count);
        var rest = new[] { (Of(InProgress), "in progress"), (Of(Off), "off in Coop"), (Of(Blocked), "blocked"), (Of(NotStarted), "not started") }
            .Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}");
        return (Of(Working), list.Sum(f => f.Rows.Count), string.Join(" · ", rest));
    }
}
