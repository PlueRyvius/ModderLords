using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModderLords.Foundry;

/// <summary>One entry of update-log.json: what an update request did to a mod's table.</summary>
public sealed class UpdateLogEntry
{
    public DateTimeOffset At { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>The ids of the rows added, changed and dropped.</summary>
    public List<string> Added { get; set; } = [];
    public List<string> Changed { get; set; } = [];
    public List<string> Dropped { get; set; } = [];
    /// <summary>Change and drop lines that named a row the table does not have.</summary>
    public int UnknownIds { get; set; }
    /// <summary>Lines that were not applied, each with the reason.</summary>
    public List<string> LeftOut { get; set; } = [];
    /// <summary>The features a changed or dropped row belongs to.</summary>
    public List<string> Features { get; set; } = [];
    /// <summary>Features left with no rows. They are kept, for the maintainer to remove or refill.</summary>
    public List<string> EmptyFeatures { get; set; } = [];
    /// <summary>New rows that need work and are in no feature yet. 0 for a mod with no feature list.</summary>
    public int Unfeatured { get; set; }
    /// <summary>Set when the update changed the mod's size.</summary>
    public string SizeFrom { get; set; } = "";
    public string SizeTo { get; set; } = "";
    /// <summary>The chat's own words on what the new version changed.</summary>
    public string Summary { get; set; } = "";

    private static string Rows(int n) => n == 1 ? "1 row" : $"{n} rows";

    /// <summary>"Updated from 1.5.9 to 1.5.10: 12 rows added, 30 changed, 4 dropped. Features changed: A, B."</summary>
    public string Text()
    {
        var versions = From.Length > 0 && To.Length > 0 ? $" from {From} to {To}" : To.Length > 0 ? $" to {To}" : "";
        var parts = new List<string> { $"Updated{versions}: {Rows(Added.Count)} added, {Changed.Count} changed, {Dropped.Count} dropped." };
        if (Features.Count > 0) parts.Add($"Features changed: {string.Join(", ", Features)}.");
        if (EmptyFeatures.Count > 0) parts.Add($"Left with no rows: {string.Join(", ", EmptyFeatures)}.");
        if (Unfeatured > 0) parts.Add($"{(Unfeatured == 1 ? "1 new row is" : $"{Unfeatured} new rows are")} in no feature yet: write the board text again to place {(Unfeatured == 1 ? "it" : "them")}.");
        if (SizeTo.Length > 0) parts.Add($"Size: {SizeTo}, was {(SizeFrom.Length > 0 ? SizeFrom : "not set")}.");
        if (UnknownIds > 0) parts.Add($"{(UnknownIds == 1 ? "1 line named a row" : $"{UnknownIds} lines named rows")} the table does not have.");
        if (LeftOut.Count > 0) parts.Add($"{(LeftOut.Count == 1 ? "1 line was" : $"{LeftOut.Count} lines were")} left out: {LeftOut[0]}{(LeftOut.Count > 1 ? $" (and {LeftOut.Count - 1} more, in update-log.json)" : "")}");
        return string.Join(" ", parts);
    }
}

/// <summary>What <see cref="TableUpdates.Merge"/> did to a table.</summary>
public sealed class UpdateOutcome
{
    public List<string> Added { get; } = [];
    public List<string> Changed { get; } = [];
    public List<string> Dropped { get; } = [];
    public int UnknownIds { get; set; }
    public List<string> LeftOut { get; } = [];
    public string SizeFrom { get; set; } = "";
    public string SizeTo { get; set; } = "";
    public string Summary { get; set; } = "";
}

/// <summary>
/// Takes an update request's update.json into the table (docs/FOUNDRY.md, "A new version of a mod"). It is not
/// the second pass's merge: it can drop a row, it never marks a row as found by the second pass, a change needs no
/// pattern, and it leaves the mod's step and attention alone. The table is changed through its own JSON, so a row
/// the update does not name is byte for byte what it was, and a changed row keeps every field the update does not
/// give, including ones the Foundry does not know.
/// </summary>
public static class TableUpdates
{
    /// <summary>The fields of a row a change may set. Anything else in a change line is ignored, so an update can
    /// neither renumber a row nor mark it as the second pass's.</summary>
    private static readonly string[] Settable = ["what", "pattern", "where", "state", "fix", "test", "covers", "ours", "oursNote", "weight", "suites"];

    private static int Number(string? id) =>
        id?.Trim() is { Length: > 1 } text && text[0] is 'R' or 'r' && int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static JsonArray? List(JsonObject o, string name) => TableFile.Key(o, name) is { } key ? o[key] as JsonArray : null;

    private static MapRow? AsRow(JsonNode node)
    {
        try { return node.Deserialize<MapRow>(FoundryStore.Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Applies an update to a table, both as JSON trees.
    /// <list type="bullet">
    /// <item><c>change</c>: by <c>id</c>. A text field that is given and not empty replaces the row's; a list that
    /// is given replaces the row's, even when empty; <c>"ours": "none"</c> clears it. The row as it would become is
    /// checked as a map's rows are, and a change that would make it worse is left out.</item>
    /// <item><c>drop</c>: by <c>id</c>, as <c>{ "id", "why" }</c> or the bare id.</item>
    /// <item><c>add</c>: rows without an id; each is checked as a map's rows are and given the next unused id.</item>
    /// <item><c>clear</c> is added to the table's; <c>reading</c> is merged upward; <c>size</c> and <c>why</c>
    /// replace the table's when given.</item>
    /// </list>
    /// A line that names a row the table does not have is counted, and nothing else is done with it.
    /// </summary>
    public static UpdateOutcome Merge(JsonObject table, JsonObject update)
    {
        var outcome = new UpdateOutcome { Summary = TableFile.Text(update, "summary").Trim() };
        if (TableFile.Rows(table) is not { } rows) throw new InvalidDataException("The table has no rows.");
        JsonObject? Find(string id) => rows.OfType<JsonObject>().FirstOrDefault(r => TableFile.Text(r, "id").Trim().Equals(id, StringComparison.OrdinalIgnoreCase));

        foreach (var line in List(update, "change") ?? [])
        {
            if (line is not JsonObject change || TableFile.Text(change, "id").Trim() is not { Length: > 0 } id) { outcome.UnknownIds++; continue; }
            if (Find(id) is not { } row) { outcome.UnknownIds++; continue; }
            id = TableFile.Text(row, "id").Trim();
            var merged = (JsonObject)row.DeepClone();
            foreach (var name in Settable)
            {
                if (TableFile.Key(change, name) is not { } given || change[given] is not { } value) continue;
                if (value is JsonValue v && v.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text)) continue;   // empty keeps the row's
                merged[TableFile.Key(merged, name) ?? name] = value.DeepClone();
            }
            Tidy(merged, clearing: true);
            if (AsRow(merged) is not { } after) { outcome.LeftOut.Add($"{id}: a field has the wrong kind of value."); continue; }
            var before = AsRow(row) is { } was ? AssessmentCheck.RowProblems(was) : [];
            if (AssessmentCheck.RowProblems(after).Except(before).FirstOrDefault() is { } problem) { outcome.LeftOut.Add($"{id}: {problem}"); continue; }
            if (JsonNode.DeepEquals(row, merged)) continue;
            rows[rows.IndexOf(row)] = merged;
            outcome.Changed.Add(id);
        }

        foreach (var line in List(update, "drop") ?? [])
        {
            var id = (line is JsonObject drop ? TableFile.Text(drop, "id") : line is JsonValue v && v.TryGetValue<string>(out var bare) ? bare : "").Trim();
            if (id.Length == 0 || Find(id) is not { } row) { outcome.UnknownIds++; continue; }
            id = TableFile.Text(row, "id").Trim();
            rows.Remove(row);
            outcome.Changed.Remove(id);
            outcome.Dropped.Add(id);
        }

        // New rows get ids above every id the table ever gave, as a map's do.
        var top = TableFile.Key(table, "lastId") is { } lastKey && table[lastKey] is JsonValue last && last.TryGetValue<int>(out var highest) ? highest : 0;
        foreach (var row in rows.OfType<JsonObject>()) top = Math.Max(top, Number(TableFile.Text(row, "id")));
        foreach (var id in outcome.Dropped) top = Math.Max(top, Number(id));
        foreach (var line in List(update, "add") ?? [])
        {
            if (line is not JsonObject added || AsRow(added) is not { } row) { outcome.LeftOut.Add("A new row is not a row."); continue; }
            (row.Id, row.FromReview, row.Ours, row.Weight) = ("", false, TableRows.Plain(row.Ours), TableRows.Plain(row.Weight));
            (row.Covers, row.Suites, row.OursNote) = (row.Covers ?? [], row.Suites ?? [], row.OursNote ?? "");
            if (AssessmentCheck.RowProblems(row).FirstOrDefault() is { } problem) { outcome.LeftOut.Add("New row: " + problem); continue; }
            if (rows.OfType<JsonObject>().Any(r => TableFile.Text(r, "where") == row.Where && TableFile.Text(r, "what") == row.What)) { outcome.LeftOut.Add($"New row: \"{row.What}\" is in the table already."); continue; }
            row.Id = "R" + (++top).ToString(CultureInfo.InvariantCulture);
            rows.Add(JsonSerializer.SerializeToNode(row, FoundryStore.Json));
            outcome.Added.Add(row.Id);
        }
        table[TableFile.Key(table, "lastId") ?? "lastId"] = top;

        if (List(update, "clear") is { } clear)
        {
            var kept = clear.OfType<JsonObject>().Where(c => List(c, "parts") is { Count: > 0 } && TableFile.Text(c, "why").Trim().Length > 0).Select(c => c.DeepClone()).ToList();
            if (kept.Count > 0)
            {
                if (List(table, "clear") is not { } mine) table[TableFile.Key(table, "clear") ?? "clear"] = mine = [];
                foreach (var entry in kept) mine.Add(entry);
            }
        }

        if (List(update, "reading") is { } reading)
        {
            List<ReadEntry> stored, found;
            try
            {
                stored = List(table, "reading")?.Deserialize<List<ReadEntry>>(FoundryStore.Json) ?? [];
                found = reading.Deserialize<List<ReadEntry>>(FoundryStore.Json) ?? [];
            }
            catch (JsonException) { (stored, found) = ([], []); outcome.LeftOut.Add("The reading list is not a list of files."); }
            if (Reading.Merge(stored, found) > 0) table[TableFile.Key(table, "reading") ?? "reading"] = JsonSerializer.SerializeToNode(stored, FoundryStore.Json);
        }

        var size = TableFile.Text(update, "size").Trim().ToLowerInvariant();
        var sizeNow = TableFile.Text(table, "size");
        if (size.Length > 0 && !AssessmentCheck.IsSize(size)) outcome.LeftOut.Add($"\"{size}\" is not a size.");
        else if (size.Length > 0 && size != sizeNow)
        {
            (outcome.SizeFrom, outcome.SizeTo) = (sizeNow, size);
            table[TableFile.Key(table, "size") ?? "size"] = size;
        }
        if (TableFile.Text(update, "why").Trim() is { Length: > 0 } why) table[TableFile.Key(table, "why") ?? "why"] = why;
        return outcome;
    }

    /// <summary>Puts a row's ours and weight in lower case. With <paramref name="clearing"/>, "none" takes ours and
    /// its note off, as in a correction.</summary>
    private static void Tidy(JsonObject row, bool clearing)
    {
        foreach (var name in new[] { "ours", "weight" })
            if (TableFile.Key(row, name) is { } key && row[key] is JsonValue v && v.TryGetValue<string>(out var text) && text != TableRows.Plain(text)) row[key] = TableRows.Plain(text);
        if (!clearing || TableFile.Text(row, "ours") != TableRows.None) return;
        row[TableFile.Key(row, "ours")!] = "";
        row[TableFile.Key(row, "oursNote") ?? "oursNote"] = "";
    }

    /// <summary>
    /// After an update request: merges update.json into assessment.json, takes dropped rows out of features.json,
    /// adds an entry to update-log.json and marks changed.json as done. Nothing is written when the table or
    /// update.json cannot be read. A feature left with no rows is kept and named in the entry.
    /// </summary>
    public static UpdateLogEntry Apply(FoundryStore store, ModStatus mod)
    {
        var id = mod.Id;
        if (!File.Exists(store.UpdatePath(id))) throw new InvalidDataException("Claude reported done, but wrote no update.json.");
        if (store.LoadAssessment(id) == null) throw new InvalidDataException("the mod has no table.");   // also gives ids to rows that have none
        var update = TableFile.Load(store.UpdatePath(id));
        var table = TableFile.Load(store.AssessmentPath(id));
        var outcome = Merge(table, update);
        var change = store.LoadChanged(id);

        var entry = new UpdateLogEntry
        {
            At = DateTimeOffset.Now, From = change?.From ?? mod.PreviousVersion, To = change?.To ?? mod.Version,
            Added = outcome.Added, Changed = outcome.Changed, Dropped = outcome.Dropped, UnknownIds = outcome.UnknownIds, LeftOut = outcome.LeftOut,
            SizeFrom = outcome.SizeFrom, SizeTo = outcome.SizeTo, Summary = outcome.Summary,
        };
        var features = store.LoadFeatures(id);
        var (dropped, changed) = (outcome.Dropped.ToHashSet(StringComparer.OrdinalIgnoreCase), outcome.Changed.ToHashSet(StringComparer.OrdinalIgnoreCase));
        foreach (var f in features)
        {
            if (f.Rows.Any(r => dropped.Contains(r) || changed.Contains(r))) entry.Features.Add(f.Label);
            if (f.Rows.RemoveAll(dropped.Contains) > 0 && f.Rows.Count == 0) entry.EmptyFeatures.Add(f.Label);
        }
        if (features.Count > 0)
        {
            var added = outcome.Added.ToHashSet(StringComparer.OrdinalIgnoreCase);
            entry.Unfeatured = (TableFile.Rows(table) ?? []).OfType<JsonObject>().Count(r => added.Contains(TableFile.Text(r, "id")) && AsRow(r) is { } row && TableRows.NeedsWork(row));
        }

        TableFile.Save(store.AssessmentPath(id), table);
        if (dropped.Count > 0 && features.Count > 0) store.SaveFeatures(id, features);
        var log = store.LoadUpdateLog(id);
        log.Insert(0, entry);
        store.SaveUpdateLog(id, log);
        if (change != null) { change.TableUpdated = true; store.SaveChanged(id, change); }
        return entry;
    }
}
