using System.Globalization;

namespace ModderLords.Foundry;

/// <summary>Row ids, and the values a row's ours and weight may hold.</summary>
public static class TableRows
{
    public const string Built = "built", Partly = "partly", Minor = "minor", Normal = "normal", Major = "major";

    /// <summary>A value as it is compared and kept: trimmed and in lower case. Null is empty.</summary>
    public static string Plain(string? value) => (value ?? "").Trim().ToLowerInvariant();
    public static bool IsOurs(string? value) => Plain(value) is "" or Built or Partly;
    /// <summary>Empty counts: it means normal.</summary>
    public static bool IsWeight(string? value) => Plain(value) is "" or Minor or Normal or Major;

    private static int Number(string? id) =>
        id?.Trim() is { Length: > 1 } text && text[0] is 'R' or 'r' && int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>
    /// Gives every row without a usable id the next unused one, and puts ours and weight in lower case. An id is never
    /// given twice: not one a row has, not one <paramref name="previous"/> (the table before a re-map) had, and not one
    /// below the table's <see cref="Assessment.LastId"/>. A second row with the same id gets a new one. True when
    /// anything changed, so the caller saves.
    /// </summary>
    public static bool Tidy(Assessment a, Assessment? previous = null)
    {
        var top = Math.Max(a.LastId, previous?.LastId ?? 0);
        foreach (var row in a.Rows.Concat(previous?.Rows ?? [])) top = Math.Max(top, Number(row.Id));
        var changed = false;
        var seen = new HashSet<int>();
        foreach (var row in a.Rows)
        {
            var n = Number(row.Id);
            if (n < 1 || !seen.Add(n)) seen.Add(n = ++top);
            var (id, ours, weight) = ("R" + n.ToString(CultureInfo.InvariantCulture), Plain(row.Ours), Plain(row.Weight));
            changed |= row.Id != id || row.Ours != ours || row.Weight != weight || row.OursNote == null || row.Suites == null;
            (row.Id, row.Ours, row.Weight) = (id, ours, weight);
            row.OursNote ??= "";
            row.Suites ??= [];
        }
        changed |= a.LastId != top;
        a.LastId = top;
        return changed;
    }

    /// <summary>After a re-map: a row that kept its id keeps its suites, unless the new table names its own.</summary>
    public static void Carry(Assessment previous, Assessment now)
    {
        var old = previous.Rows.Where(r => Number(r.Id) > 0).GroupBy(r => Number(r.Id)).ToDictionary(g => g.Key, g => g.First());
        foreach (var row in now.Rows)
            if (row.Suites.Count == 0 && old.TryGetValue(Number(row.Id), out var was) && was.Suites is { Count: > 0 }) row.Suites = [.. was.Suites];
    }
}
