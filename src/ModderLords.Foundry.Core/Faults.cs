using System.Globalization;
using System.Text.Json;

namespace ModderLords.Foundry;

/// <summary>One thing our own Coop module for a mod does wrongly. Not something it has not built yet: that is a row
/// of the table without <c>ours</c>. Private, like everything about our module: it never goes to the board.</summary>
public sealed class Fault
{
    /// <summary>"F1", "F2"… Given by the app, kept for the fault's life and never given to another fault.</summary>
    public string Id { get; set; } = "";
    public string What { get; set; } = "";
    /// <summary>The mod's type and method the fault is about, as a row's <c>where</c> gives it.</summary>
    public string Where { get; set; } = "";
    /// <summary>The file in our module.</summary>
    public string File { get; set; } = "";
    /// <summary>"read" or "seen in game".</summary>
    public string HowFound { get; set; } = "";
    /// <summary>How it would be shown, or shown to be gone, in a game.</summary>
    public string Test { get; set; } = "";
    /// <summary>One of <see cref="Faults.States"/>. The maintainer's to set.</summary>
    public string State { get; set; } = "";
    /// <summary>The maintainer's own words. A second pass never changes them.</summary>
    public string Note { get; set; } = "";
}

/// <summary>faults.json: a mod's faults, and the highest number ever given so a removed fault's id is not given again.</summary>
public sealed class FaultList
{
    public int LastId { get; set; }
    public List<Fault> Faults { get; set; } = [];
}

/// <summary>What merging a second pass's faults did.</summary>
public sealed record FaultMerge(int Added, int Refreshed, int LeftOut);

/// <summary>Fault ids, the values a fault's fields may hold, and how a second pass's faults join the list.</summary>
public static class Faults
{
    public const string Open = "open", Confirmed = "confirmed", Fixed = "fixed", NotAFault = "not a fault";
    public const string Read = "read", SeenInGame = "seen in game";
    public static readonly IReadOnlyList<string> States = [Open, Confirmed, Fixed, NotAFault];

    private static string Plain(string? value) => (value ?? "").Trim().ToLowerInvariant();
    private static string Or(string? better, string current) => string.IsNullOrWhiteSpace(better) ? current : better.Trim();

    /// <summary>Faults still to deal with: open and confirmed.</summary>
    public static int OpenCount(IEnumerable<Fault> faults) => faults.Count(f => f.State is Open or Confirmed);

    private static int Number(string? id) =>
        id?.Trim() is { Length: > 1 } text && text[0] is 'F' or 'f' && int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>Gives every fault without a usable id the next unused one, and puts its state and how it was found in
    /// their known forms: a state that is empty or unknown becomes open, and an empty "how found" becomes read. An id
    /// is never given twice, and never one at or below <see cref="FaultList.LastId"/>. True when anything changed, so
    /// the caller saves.</summary>
    public static bool Tidy(FaultList list)
    {
        list.Faults ??= [];
        var changed = list.Faults.RemoveAll(f => f == null) > 0;
        var top = list.LastId;
        foreach (var fault in list.Faults) top = Math.Max(top, Number(fault.Id));
        var seen = new HashSet<int>();
        foreach (var fault in list.Faults)
        {
            var n = Number(fault.Id);
            if (n < 1 || !seen.Add(n)) seen.Add(n = ++top);
            var id = "F" + n.ToString(CultureInfo.InvariantCulture);
            var state = States.Contains(Plain(fault.State)) ? Plain(fault.State) : Open;
            var how = Plain(fault.HowFound) switch { "" or Read => Read, SeenInGame => SeenInGame, _ => fault.HowFound.Trim() };
            changed |= fault.Id != id || fault.State != state || fault.HowFound != how
                || fault.What == null || fault.Where == null || fault.File == null || fault.Test == null || fault.Note == null;
            (fault.Id, fault.State, fault.HowFound) = (id, state, how);
            (fault.What, fault.Where, fault.File, fault.Test, fault.Note) = (fault.What ?? "", fault.Where ?? "", fault.File ?? "", fault.Test ?? "", fault.Note ?? "");
        }
        changed |= list.LastId != top;
        list.LastId = top;
        return changed;
    }

    /// <summary>Adds a fault the maintainer saw in a game, as open, and returns it with its new id.</summary>
    public static Fault Add(FaultList list, string what, string where, string file, string test)
    {
        var fault = new Fault { What = what.Trim(), Where = where.Trim(), File = file.Trim(), Test = test.Trim(), HowFound = SeenInGame, State = Open };
        list.Faults.Add(fault);
        Tidy(list);
        return fault;
    }

    /// <summary>
    /// Adds what a second pass found to the list. A fault is the same one when its <c>where</c> and <c>file</c> match,
    /// whatever their case or the spaces round them. One the list has keeps its id, state, note and how it was found,
    /// and takes the new wording; a new one is added as open and found by reading. A fault the second pass did not
    /// mention is left exactly as it was. A found fault that says nothing, or names neither a place nor a file, is
    /// left out and counted.
    /// </summary>
    public static FaultMerge Merge(FaultList list, IEnumerable<Fault?> found)
    {
        Tidy(list);
        var (added, refreshed, leftOut) = (0, 0, 0);
        var touched = new HashSet<Fault>();
        foreach (var f in found)
        {
            if (f == null || string.IsNullOrWhiteSpace(f.What) || (string.IsNullOrWhiteSpace(f.Where) && string.IsNullOrWhiteSpace(f.File))) { leftOut++; continue; }
            var (where, file) = (Plain(f.Where), Plain(f.File));
            if (list.Faults.FirstOrDefault(x => Plain(x.Where) == where && Plain(x.File) == file) is { } old)
            {
                (old.What, old.Where, old.File, old.Test) = (Or(f.What, old.What), Or(f.Where, old.Where), Or(f.File, old.File), Or(f.Test, old.Test));
                if (touched.Add(old)) refreshed++;
                continue;
            }
            var fresh = new Fault { What = f.What.Trim(), Where = (f.Where ?? "").Trim(), File = (f.File ?? "").Trim(), Test = (f.Test ?? "").Trim(), HowFound = Read, State = Open };
            list.Faults.Add(fresh);
            touched.Add(fresh);
            added++;
        }
        Tidy(list);
        return new(added, refreshed, leftOut);
    }

    /// <summary>Reads faults.json or faults-review.json. Either may be a plain list of faults, as a person or a second
    /// pass writes it, or the form the app saves, which also holds the highest id given. Null when the file is
    /// missing. A file that cannot be read throws with its name: it is never replaced silently.</summary>
    public static FaultList? ReadFile(string path)
    {
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var list = doc.RootElement.ValueKind switch
            {
                JsonValueKind.Array => new FaultList { Faults = doc.RootElement.Deserialize<List<Fault>>(FoundryStore.Json) ?? [] },
                JsonValueKind.Object => doc.RootElement.Deserialize<FaultList>(FoundryStore.Json) ?? new(),
                _ => throw new InvalidDataException($"{path} must hold a list of faults."),
            };
            list.Faults ??= [];
            return list;
        }
        catch (JsonException ex) { throw new InvalidDataException($"{path} is not valid JSON: {ex.Message}", ex); }
    }
}
