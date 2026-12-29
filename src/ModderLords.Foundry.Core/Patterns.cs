namespace ModderLords.Foundry;

public sealed record Pattern(string Id, string Name, string Example, string Fix, string StandardTest, string SeenIn);

/// <summary>The kinds of thing a mod does, each with its standard fix and test. Every map row names one of these.</summary>
public static class Patterns
{
    public const string Unknown = "unknown";

    public static readonly IReadOnlyList<Pattern> All =
    [
        new("safe", "Safe as is", "Something visual, or local to one player", "None", "The session loads and the feature still shows", ""),
        new("server-only", "Server only", "A daily tick that changes gold", "Stop it running on players' games", "It runs once on the server and never on a client", "Living Economy, Bellum Civile"),
        new("player-action", "Player action", "Clicking \"bribe\"", "Send it to the server, check it, run it as that player", "It works, is refused when not allowed, and cannot happen twice", "Retinues, Living Economy, Bellum Civile, Warehouses"),
        new("shared-state", "Shared state", "The mod's own saved data", "The server owns it and sends copies", "Both sides match after a change, a rejoin and a reload", "Retinues, Living Economy, Warehouses"),
        new("one-player", "Assumes one player", "Code that reads the main hero", "Make it work for each player", "Two players each get their own result", "Retinues, Living Economy"),
        new("new-objects", "New objects", "Items or troops made during play", "Register them with Coop and send their contents", "A player who joins late sees the same object", "Modular Smithing 2, Retinues"),
        new("battle", "Battle code", "Giving soldiers banners in a fight", "Run it only on the PC that controls the soldier, and send the result", "Two players in one battle see the same soldiers, gear and deaths", "TAOM, Retinues"),
        new("setup", "World and server setup", "A new campaign map, or files only a player's game has", "Give the server what it needs, and make the world with the mod loaded", "A new world is made, the server starts, a player joins, and it survives a restart", "TAOM"),
        new("campaign-start", "Campaign-start setup", "Unlocking troops for every clan when the campaign starts, or giving each hero something in a start-up loop", "Pick out only the part that belongs to one clan or hero and run that once for each player's new clan and hero; never rerun the whole start-up, which can give things twice or redo world setup", "A player who makes a character after the server has loaded gets the same setup; a rejoin or restart does not run it again; other clans are untouched", "Retinues"),
        new("rejoin", "Joining and rejoining", "A hello or report a player's game sends once per game session, or state the server sends only once a game day", "Do it again for each campaign the player's game loads, not once per game session; have the player's game ask for the server's state as soon as the channel is up, and ask again if nothing comes; let the server forget connections that have closed", "A new character and a player who leaves and joins again are each answered at once and get the server's state, even while the server is paused", "Living Economy, Bellum Civile, TAOM"),
        new("settings", "Settings", "Mod options", "The host's settings win", "A client's own setting does not change the session", "Retinues, Living Economy"),
        new("messages", "Pop-ups and messages", "A prompt that fires on the server", "Send it to the right player", "Only the right player sees it, and the answer counts", "Bellum Civile, Living Economy"),
        new("blocked", "Blocked", "Coop has no support for it, the mod turns it off in Coop, or it is broken on this game version", "Work around it, or turn it off and say why", "It is off in Coop, with a reason, and still on in single player", "Retinues"),
        new(Unknown, "Unknown", "Nothing fits", "Investigate", "Decided once it is understood", ""),
    ];

    public static Pattern? Find(string id) => All.FirstOrDefault(p => p.Id.Equals(id?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>The gate between mapping and your decision. It proves the table is complete, not that it is right.</summary>
public static class AssessmentCheck
{
    private static readonly string[] Sizes = ["record-only", "small", "medium", "large", "huge"];
    private static readonly string[] Recommendations = ["go", "hold", "no"];

    public static IReadOnlyList<string> Problems(Assessment a)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(a.Summary)) problems.Add("There is no summary of what the mod does.");
        if (a.Rows.Count == 0) problems.Add("The table has no rows.");
        if (!Sizes.Contains(a.Size)) problems.Add($"The size must be one of: {string.Join(", ", Sizes)}.");
        if (!Recommendations.Contains(a.Recommendation)) problems.Add($"The recommendation must be one of: {string.Join(", ", Recommendations)}.");
        if (string.IsNullOrWhiteSpace(a.Why)) problems.Add("The recommendation has no reason.");
        if (string.IsNullOrWhiteSpace(a.Permission)) problems.Add("Nothing is said about the author's permission or licence.");
        foreach (var area in Areas.All.Where(x => string.IsNullOrWhiteSpace(a.Areas.GetValueOrDefault(x.Id))))
            problems.Add($"{area.Name}: not answered.");
        foreach (var row in a.Rows) problems.AddRange(RowProblems(row));
        return problems;
    }

    public static bool IsSize(string? size) => Sizes.Contains(size);

    /// <summary>What is wrong with one row. The same rules hold for a row of a map and for one an update adds or changes.</summary>
    public static IReadOnlyList<string> RowProblems(MapRow row)
    {
        var problems = new List<string>();
        var name = string.IsNullOrWhiteSpace(row.What) ? "(unnamed row)" : row.What;
        if (string.IsNullOrWhiteSpace(row.What)) problems.Add("A row does not say what the mod does.");
        if (!TableRows.IsOurs(row.Ours)) problems.Add($"{name}: \"{row.Ours}\" is not a known value for ours. Use built, partly or nothing.");
        if (!TableRows.IsWeight(row.Weight)) problems.Add($"{name}: \"{row.Weight}\" is not a known weight. Use minor, normal or major.");
        if (Patterns.Find(row.Pattern) is not { } pattern) { problems.Add($"{name}: \"{row.Pattern}\" is not a known pattern."); return problems; }
        if (string.IsNullOrWhiteSpace(row.Where)) problems.Add($"{name}: no place in the code is given.");
        if (pattern.Id != "safe" && string.IsNullOrWhiteSpace(row.Fix)) problems.Add($"{name}: no fix is given.");
        if (pattern.Id is not "safe" and not Patterns.Unknown && string.IsNullOrWhiteSpace(row.Test)) problems.Add($"{name}: no test is given.");
        return problems;
    }

    /// <summary>Adds what the second pass found. Returns corrections that name no row in the table, or that hold a
    /// pattern, an ours or a weight the Foundry does not know. A correction that changes only ours, its note or the
    /// weight needs no pattern, and leaves the rest of the row, "found by" included, as it was.</summary>
    public static IReadOnlyList<Correction> Merge(Assessment a, Review review)
    {
        TableRows.Tidy(a);
        var unmatched = new List<Correction>();
        foreach (var c in review.Corrections)
        {
            var row = Find(a, c);
            var fieldsOnly = !(Blank(c.Ours) && Blank(c.OursNote) && Blank(c.Weight))
                && Blank(c.Pattern) && Blank(c.What) && Blank(c.State) && Blank(c.Fix) && Blank(c.Test) && c.Covers.Count == 0;
            if (row == null || !TableRows.IsOursChange(c.Ours) || !TableRows.IsWeight(c.Weight) || (!fieldsOnly && Patterns.Find(c.Pattern) == null)) { unmatched.Add(c); continue; }
            SetFields(row, c);
            if (fieldsOnly) continue;
            row.Pattern = c.Pattern;
            row.FromReview = true;
            row.What = Or(c.What, row.What);
            row.State = Or(c.State, string.IsNullOrWhiteSpace(c.Why) ? row.State : $"{row.State} (second pass: {c.Why})".Trim());
            row.Fix = Or(c.Fix, row.Fix);
            row.Test = Or(c.Test, row.Test);
            row.Covers = [.. row.Covers.Union(c.Covers)];
        }
        // After the corrections, which are about the first table's rows.
        foreach (var row in review.Missing)
        {
            if (a.Rows.Any(r => r.Where == row.Where && r.What == row.What)) continue;
            row.FromReview = true;
            row.Id = "";   // a new row's id is the app's to give
            a.Rows.Add(row);
        }
        TableRows.Tidy(a);
        a.Summary = Or(review.Summary, a.Summary);
        a.Size = Or(review.Size, a.Size);
        a.Recommendation = Or(review.Recommendation, a.Recommendation);
        a.Why = Or(review.Why, a.Why);
        a.Risks = review.Risks ?? a.Risks;
        a.Questions = review.Questions ?? a.Questions;
        foreach (var (id, answer) in review.Areas) a.Areas[id] = Or(answer, a.Areas.GetValueOrDefault(id, ""));
        a.Clear.AddRange(review.Clear);
        // What the second pass says it read. It can raise a file (searched to read) and never lower one.
        Reading.Merge(a.Reading ??= [], review.Reading);
        return unmatched;
    }

    /// <summary>Sets the weight, ours and its note on rows named by id, from fill.json. Returns what could not be applied.</summary>
    public static IReadOnlyList<string> Fill(Assessment a, IReadOnlyList<Correction> lines)
    {
        TableRows.Tidy(a);
        var problems = new List<string>();
        foreach (var c in lines)
        {
            var row = Blank(c.Id) ? null : Find(a, c);
            if (row == null) problems.Add($"\"{c.Id}\" is not a row of the table.");
            else if (!TableRows.IsWeight(c.Weight)) problems.Add($"{row.Id}: \"{c.Weight}\" is not a known weight.");
            else if (!TableRows.IsOursChange(c.Ours)) problems.Add($"{row.Id}: \"{c.Ours}\" is not a known value for ours.");
            else SetFields(row, c);
        }
        return problems;
    }

    /// <summary>The row a correction is about: by id when it gives one, else by place in the code. Never a guess.</summary>
    private static MapRow? Find(Assessment a, Correction c)
    {
        if (!Blank(c.Id)) return a.Rows.FirstOrDefault(r => r.Id.Equals(c.Id.Trim(), StringComparison.OrdinalIgnoreCase));
        var rows = a.Rows.Where(r => r.Where.Equals(c.Where, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count > 1) rows = rows.Where(r => r.What.Equals(c.Row, StringComparison.OrdinalIgnoreCase)).ToList();
        return rows.Count == 1 ? rows[0] : null;
    }

    private static void SetFields(MapRow row, Correction c)
    {
        // "none" takes a wrong built or partly off the row, and its old note with it.
        if (TableRows.Plain(c.Ours) == TableRows.None) (row.Ours, row.OursNote) = ("", c.OursNote ?? "");
        else (row.Ours, row.OursNote) = (Or(TableRows.Plain(c.Ours), row.Ours), Or(c.OursNote, row.OursNote));
        row.Weight = Or(TableRows.Plain(c.Weight), row.Weight);
    }

    private static bool Blank(string? text) => string.IsNullOrWhiteSpace(text);
    private static string Or(string better, string current) => string.IsNullOrWhiteSpace(better) ? current : better;
}
