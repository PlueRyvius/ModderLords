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
        foreach (var row in a.Rows)
        {
            var name = string.IsNullOrWhiteSpace(row.What) ? "(unnamed row)" : row.What;
            if (string.IsNullOrWhiteSpace(row.What)) problems.Add("A row does not say what the mod does.");
            if (Patterns.Find(row.Pattern) is not { } pattern) { problems.Add($"{name}: \"{row.Pattern}\" is not a known pattern."); continue; }
            if (string.IsNullOrWhiteSpace(row.Where)) problems.Add($"{name}: no place in the code is given.");
            if (pattern.Id != "safe" && string.IsNullOrWhiteSpace(row.Fix)) problems.Add($"{name}: no fix is given.");
            if (pattern.Id is not "safe" and not Patterns.Unknown && string.IsNullOrWhiteSpace(row.Test)) problems.Add($"{name}: no test is given.");
        }
        return problems;
    }

    /// <summary>Adds what the second pass found. Returns corrections that name no row in the table.</summary>
    public static IReadOnlyList<Correction> Merge(Assessment a, Review review)
    {
        var unmatched = new List<Correction>();
        foreach (var c in review.Corrections)
        {
            var rows = a.Rows.Where(r => r.Where.Equals(c.Where, StringComparison.OrdinalIgnoreCase)).ToList();
            if (rows.Count > 1) rows = rows.Where(r => r.What.Equals(c.Row, StringComparison.OrdinalIgnoreCase)).ToList();
            var row = rows.Count == 1 ? rows[0] : null;   // never guess which row was meant
            if (row == null || Patterns.Find(c.Pattern) == null) { unmatched.Add(c); continue; }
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
            a.Rows.Add(row);
        }
        a.Summary = Or(review.Summary, a.Summary);
        a.Size = Or(review.Size, a.Size);
        a.Recommendation = Or(review.Recommendation, a.Recommendation);
        a.Why = Or(review.Why, a.Why);
        a.Risks = review.Risks ?? a.Risks;
        a.Questions = review.Questions ?? a.Questions;
        foreach (var (id, answer) in review.Areas) a.Areas[id] = Or(answer, a.Areas.GetValueOrDefault(id, ""));
        a.Clear.AddRange(review.Clear);
        return unmatched;
    }

    private static string Or(string better, string current) => string.IsNullOrWhiteSpace(better) ? current : better;
}
