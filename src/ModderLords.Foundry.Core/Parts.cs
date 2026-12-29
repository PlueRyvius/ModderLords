using System.Globalization;
using System.Text.RegularExpressions;

namespace ModderLords.Foundry;

/// <summary>One part of a big mod's source: the files one helper reads, and the background parts found in them.</summary>
public sealed class ModPart
{
    /// <summary><c>P1</c>, <c>P2</c>… in the order of the cut.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Lines { get; set; }
    /// <summary>Paths inside the mod's source folder, with forward slashes.</summary>
    public List<string> Files { get; set; } = [];
    /// <summary>The ids of the background parts whose <c>where</c> is in these files.</summary>
    public List<string> Background { get; set; } = [];
}

/// <summary>What the cut was made from: enough to see, without reading a file, that the source has changed.</summary>
public sealed class PartsSource
{
    public int Files { get; set; }
    public long Bytes { get; set; }
}

/// <summary><c>parts.json</c>: how a mod too big for one reading is cut. Written by the app, never by a chat.</summary>
public sealed class PartsFile
{
    public int Lines { get; set; }
    public int Target { get; set; }
    public DateTimeOffset Made { get; set; }
    public string Version { get; set; } = "";
    public PartsSource Source { get; set; } = new();
    public List<ModPart> Parts { get; set; } = [];
    /// <summary>Background parts that are in no part's files: data files, required mods, server files.</summary>
    public List<string> Shared { get; set; } = [];
}

/// <summary>A source file as the cut sees it. <paramref name="Types"/> are the type names it declares.</summary>
public sealed record SourceLines(string Path, int Lines, string Namespace, IReadOnlyList<string> Types);

/// <summary>A part with what the chat last said of it in the progress file. <paramref name="State"/> is empty
/// when no line named the part.</summary>
public sealed record PartState(ModPart Part, int Number, string State);

/// <summary>
/// Cuts a big mod's source into parts, so that a map can give one helper each part. The cut is made by the app from
/// the files alone: the same files always give the same parts.
///
/// How it is cut:
/// 1. Files that share a stem are one unit and never separated: <c>Ransom.cs</c>, <c>RansomVM.cs</c>,
///    <c>RansomBehavior.cs</c>, <c>RansomPatch.cs</c> and <c>Ransom.Offers.cs</c>, anywhere under the same top
///    namespace. The unit lives where its biggest file does.
/// 2. Units are grouped by namespace (the folder, for a file with no <c>namespace</c> line).
/// 3. A namespace over the limit is split by the folders under it, and those again by theirs.
/// 4. What is still over the limit sits in one folder. Its units are grouped by the leading word of their stem
///    ("Court" of <c>CourtAgenda</c>), together with those of every other such folder of the same top namespace.
///    A word still over the limit is cut into alphabetical runs.
/// 5. Words are joined with their neighbours, in alphabetical order, until a part is near the target. Folders
///    and whole namespaces are dealt out by size instead: biggest first, each to the part with the fewest lines.
/// 6. A part left under a quarter of the target joins the smallest part it fits in.
/// </summary>
public static partial class Parts
{
    /// <summary>A mod with more source lines than this is cut into parts.</summary>
    public const int Threshold = 60_000;
    /// <summary>The size a part is filled towards, in lines. The two mods over the threshold on 2026-12-28 have
    /// 268,000 and 197,000 lines: at 20,000 that is 14 and 11 helpers, each with a part it can read through, where
    /// 15,000 gave more parts than a chat merges well and 25,000 left parts too long to read whole.</summary>
    public const int Target = 20_000;
    /// <summary>A group up to a quarter over the target is left whole, and no part is filled beyond that.</summary>
    public static int Limit(int target) => target + target / 4;

    /// <summary>What comes after a stem in a sibling's name. <c>RansomVM</c> and <c>RansomBehavior</c> go with <c>Ransom</c>.</summary>
    private static readonly string[] Roles =
        ["ViewModel", "VM", "Mixin", "Behavior", "Behaviour", "Patches", "Patch", "Screen", "View", "Widget", "Logic", "Handler", "Helper", "Service", "Manager", "Model", "Record", "Decision", "Extensions"];

    // ---- measuring ----

    /// <summary>How many lines a text has. A last line with no line end counts; an empty file has none.</summary>
    public static int CountLines(string text)
    {
        if (text.Length == 0) return 0;
        var n = 0;
        foreach (var c in text) if (c == '\n') n++;
        return text[^1] == '\n' ? n : n + 1;
    }

    [GeneratedRegex(@"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline)]
    private static partial Regex NamespaceLine();
    [GeneratedRegex(@"\b(?:class|struct|interface|enum|record)\s+([A-Za-z_]\w*)")]
    private static partial Regex TypeName();
    [GeneratedRegex(@"[A-Z]+(?=[A-Z][a-z])|[A-Z]?[a-z]+|[A-Z]+|\d+")]
    private static partial Regex Word();

    /// <summary>One file's lines, namespace and type names, from its text. The namespace is empty for a file with
    /// no <c>namespace</c> line; the cut then gives it its folder's.</summary>
    public static SourceLines Measure(string path, string text)
    {
        path = path.Replace('\\', '/');
        var ns = NamespaceLine().Match(text) is { Success: true } m ? m.Groups[1].Value.Trim('.') : "";
        return new(path, CountLines(text), ns, [.. TypeName().Matches(text).Select(t => t.Groups[1].Value).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>Every source file of a folder, as <see cref="Reading.Files"/> finds them, measured. In path order.</summary>
    public static IReadOnlyList<SourceLines> Measure(string? dir)
    {
        var list = new List<SourceLines>();
        foreach (var f in Reading.Files(dir))
        {
            string text;
            try { text = File.ReadAllText(Path.Combine(dir!, f.Path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text = ""; }
            list.Add(Measure(f.Path, text));
        }
        return [.. list.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    /// <summary>The lines of some of a folder's source files, by their path inside it. A path that is not there counts for nothing.</summary>
    public static int Lines(string? dir, IEnumerable<string> paths)
    {
        if (string.IsNullOrEmpty(dir)) return 0;
        var total = 0;
        foreach (var p in paths)
            try { if (Path.Combine(dir, p) is var full && File.Exists(full)) total += CountLines(File.ReadAllText(full)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return total;
    }

    // ---- the cut ----

    /// <summary>Files that are never separated, with where they live and what they are sorted and named by.</summary>
    private sealed record Unit(IReadOnlyList<SourceLines> Files, int Lines, string Namespace, string Dir, string Stem);

    /// <summary>Units that go into a part together. <paramref name="Scope"/> and <paramref name="Label"/> name it.</summary>
    private sealed record Piece(IReadOnlyList<Unit> Units, int Lines, string Scope, string Label);

    private static string FileStem(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        // Ransom.Offers.cs is a piece of Ransom; Foo`1.cs is Foo.
        if (name.IndexOfAny(['.', '`']) is > 0 and var dot) name = name[..dot];
        return name;
    }

    /// <summary>The name with what marks its role taken off the end: <c>RansomOfferVM</c> is <c>RansomOffer</c>.</summary>
    public static string Stem(string path)
    {
        var name = FileStem(path);
        for (var again = true; again;)
        {
            again = false;
            foreach (var role in Roles)
            {
                // "VM" follows anything; a word must start where the one before it ends, so "Preview" keeps its "view".
                if (name.Length <= role.Length || !name.EndsWith(role, StringComparison.Ordinal)) continue;
                if (role != "VM" && char.IsUpper(name[^(role.Length + 1)])) continue;
                name = name[..^role.Length];
                again = true;
                break;
            }
        }
        return name;
    }

    private static string Root(string ns) => ns.Split('.')[0];
    private static string Dir(string path) => path.LastIndexOf('/') is >= 0 and var i ? path[..i] : "";
    private static string LastSegment(string ns) => ns.Length == 0 ? "No namespace" : ns[(ns.LastIndexOf('.') + 1)..];
    private static readonly StringComparer Order = StringComparer.OrdinalIgnoreCase;

    /// <summary>The namespace each file is grouped under. A file with no <c>namespace</c> line goes with its
    /// folder: the namespace most of that folder's lines are in, else its parent's, else the folder's own path.</summary>
    private static Dictionary<string, string> Namespaces(IReadOnlyList<SourceLines> files)
    {
        var inFolder = files.Where(f => f.Namespace.Length > 0).GroupBy(f => Dir(f.Path), Order).ToDictionary(g => g.Key,
            g => g.GroupBy(f => f.Namespace, StringComparer.Ordinal).OrderByDescending(n => n.Sum(f => f.Lines)).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key, Order);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            if (f.Namespace.Length > 0) { result[f.Path] = f.Namespace; continue; }
            var dir = Dir(f.Path);
            string? found = null;
            for (var up = dir; found == null; up = Dir(up))
            {
                if (inFolder.TryGetValue(up, out var ns)) found = ns;
                if (up.Length == 0) break;
            }
            result[f.Path] = found ?? dir.Replace('/', '.');
        }
        return result;
    }

    private static List<Unit> Units(IEnumerable<SourceLines> files) =>
        [.. files.GroupBy(f => (Root(f.Namespace).ToLowerInvariant(), Stem(f.Path).ToLowerInvariant()))
            .Select(g =>
            {
                var all = g.OrderBy(f => f.Path, Order).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();
                var home = all.OrderByDescending(f => f.Lines).First();
                return new Unit(all, all.Sum(f => f.Lines), home.Namespace, Dir(home.Path), Stem(home.Path));
            })
            .OrderBy(u => u.Stem, Order).ThenBy(u => u.Files[0].Path, Order).ThenBy(u => u.Files[0].Path, StringComparer.Ordinal)];

    /// <summary>The leading word of a unit's stem, past the mod's own name: "Court" of <c>BellumCourtAgenda</c>.</summary>
    private static string Keyword(Unit unit, HashSet<string> own)
    {
        var words = Word().Matches(unit.Stem).Select(m => m.Value).ToList();
        return words.FirstOrDefault(w => !own.Contains(w) && !char.IsDigit(w[0])) ?? unit.Stem;
    }

    /// <summary>
    /// Cuts the files into parts and says which background parts fall in each. Every file is in exactly one part.
    /// No part is over the limit (a quarter over <paramref name="target"/>) unless one unit of sibling files is.
    /// </summary>
    public static (List<ModPart> Parts, List<string> Shared) Cut(IReadOnlyList<SourceLines> files, IReadOnlyList<BackgroundPart> background, int target = Target)
    {
        target = Math.Max(1, target);
        var limit = Limit(target);
        var grouped = Namespaces(files);
        var units = Units(files.Select(f => f with { Namespace = grouped[f.Path] }));
        // The mod's own name says nothing about a file: the words of its top namespaces are passed over.
        var own = units.SelectMany(u => Word().Matches(Root(u.Namespace)).Select(m => m.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Groups that fit. The folders of a namespace over the limit are dealt out among themselves; the
        // namespaces that fit whole are dealt out together, under "".
        var scopes = new SortedDictionary<string, List<Piece>>(Order);
        void Whole(string scope, Piece piece) { if (!scopes.TryGetValue(scope, out var list)) scopes[scope] = list = []; list.Add(piece); }
        var pooled = new SortedDictionary<string, List<Unit>>(Order);  // top namespace -> units of folders still over the limit
        void Split(List<Unit> group, string ns, string under)
        {
            var lines = group.Sum(u => u.Lines);
            var label = under.Length > 0 ? under[(under.LastIndexOf('/') + 1)..] : "";
            if (lines <= limit) { Whole(label.Length > 0 ? ns : "", new(group, lines, label.Length > 0 ? LastSegment(ns) : "", label.Length > 0 ? label : LastSegment(ns))); return; }
            var dirs = group.Select(u => u.Dir.Split('/', StringSplitOptions.RemoveEmptyEntries)).ToList();
            var shared = 0;
            while (dirs.All(d => d.Length > shared) && dirs.All(d => Order.Equals(d[shared], dirs[0][shared]))) shared++;
            var below = group.GroupBy(u => u.Dir.Split('/', StringSplitOptions.RemoveEmptyEntries) is var d && d.Length > shared ? d[shared] : "", Order)
                .OrderBy(g => g.Key, Order).ToList();
            if (below.Count < 2)
            {
                // One folder, too big: its units are cut by their names instead.
                if (!pooled.TryGetValue(Root(ns), out var pool)) pooled[Root(ns)] = pool = [];
                pool.AddRange(group);
                return;
            }
            foreach (var g in below)
                if (g.Key.Length > 0) Split([.. g], ns, (under.Length > 0 ? under + "/" : "") + g.Key);
                else
                {
                    var here = g.ToList();
                    var sum = here.Sum(u => u.Lines);
                    if (sum <= limit) Whole(ns, new(here, sum, LastSegment(ns), label.Length > 0 ? label + ", loose files" : "loose files"));
                    else { if (!pooled.TryGetValue(Root(ns), out var pool)) pooled[Root(ns)] = pool = []; pool.AddRange(here); }
                }
        }
        foreach (var ns in units.GroupBy(u => u.Namespace, StringComparer.Ordinal).OrderBy(g => g.Key, Order).ThenBy(g => g.Key, StringComparer.Ordinal))
            Split([.. ns], ns.Key, "");

        var cut = new List<(List<Piece> Pieces, string? Run)>();
        foreach (var pool in pooled.Values)
        {
            var words = new List<Piece>();
            foreach (var word in pool.GroupBy(u => Keyword(u, own), Order).OrderBy(g => g.Key, Order))
            {
                var inWord = word.OrderBy(u => u.Stem, Order).ThenBy(u => u.Files[0].Path, Order).ToList();
                var lines = inWord.Sum(u => u.Lines);
                var name = Plain(Keyword(inWord[0], own));
                if (lines <= limit) { words.Add(new(inWord, lines, "", name)); continue; }
                // A word too big for one part: its units in alphabetical runs. The packed words before it are closed first.
                if (words.Count > 0) { cut.AddRange(Pack(words, target).Select(p => (p, (string?)null))); words = []; }
                foreach (var run in Pack([.. inWord.Select(u => new Piece([u], u.Lines, "", name))], target))
                    cut.Add((run, RunName(name, run, own)));
            }
            if (words.Count > 0) cut.AddRange(Pack(words, target).Select(p => (p, (string?)null)));
        }
        foreach (var scope in scopes.OrderBy(s => s.Key.Length == 0).ThenBy(s => s.Key, Order))
            cut.AddRange(Deal(scope.Value, target).Select(p => (p, (string?)null)));

        // A part left under a quarter of the target is not worth a helper: it joins the smallest part it fits in.
        static long Size(List<Piece> pieces) => pieces.Sum(p => (long)p.Lines);
        for (var i = 0; i < cut.Count && cut.Count > 1;)
        {
            var small = Size(cut[i].Pieces);
            var into = small * 4 >= target ? -1 : Enumerable.Range(0, cut.Count).Where(j => j != i && Size(cut[j].Pieces) + small <= limit)
                .OrderBy(j => Size(cut[j].Pieces)).ThenBy(j => j).Cast<int?>().FirstOrDefault() ?? -1;
            if (into < 0) { i++; continue; }
            cut[into].Pieces.AddRange(cut[i].Pieces);
            cut.RemoveAt(i);
            i = 0;
        }

        var parts = new List<ModPart>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pieces, run) in cut)
        {
            var name = run ?? Name(pieces);
            for (var n = 2; !names.Add(name); n++) name = $"{run ?? Name(pieces)} {n}";
            var mine = pieces.SelectMany(p => p.Units).SelectMany(u => u.Files).OrderBy(f => f.Path, Order).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();
            parts.Add(new() { Id = "P" + (parts.Count + 1), Name = name, Lines = mine.Sum(f => f.Lines), Files = [.. mine.Select(f => f.Path)] });
        }
        return (parts, Assign(files, parts, background));
    }

    /// <summary>
    /// Joins neighbours, in the order given, into parts near the target. Each new part aims for an even share of
    /// what is left, and is closed before the piece that would take it past the limit or further from its share.
    /// </summary>
    private static List<List<Piece>> Pack(IReadOnlyList<Piece> pieces, int target)
    {
        var limit = Limit(target);
        var packed = new List<List<Piece>>();
        var left = pieces.Sum(p => (long)p.Lines);
        var now = new List<Piece>();
        long sum = 0;
        double share = 0;
        foreach (var p in pieces)
        {
            if (now.Count > 0 && (sum + p.Lines > limit || sum + p.Lines / 2.0 > share))
            {
                packed.Add(now);
                left -= sum;
                (now, sum) = ([], 0);
            }
            if (now.Count == 0) share = (double)left / Math.Max(1, Math.Max((long)Math.Round((double)left / target), (left + limit - 1) / limit));
            now.Add(p);
            sum += p.Lines;
        }
        if (now.Count > 0) packed.Add(now);
        return packed;
    }

    /// <summary>
    /// Deals folders or namespaces out into parts: as many parts as the target asks for, the biggest piece first,
    /// each to the part with the fewest lines so far. Their names are in no useful order, so only the sizes count.
    /// </summary>
    private static List<List<Piece>> Deal(IReadOnlyList<Piece> pieces, int target)
    {
        var limit = Limit(target);
        var total = pieces.Sum(p => (long)p.Lines);
        var bins = Enumerable.Range(0, (int)Math.Max(1, (total + target - 1) / target)).Select(_ => (Pieces: new List<Piece>(), Lines: 0L)).ToList();
        foreach (var p in pieces.OrderByDescending(p => p.Lines).ThenBy(p => p.Scope, Order).ThenBy(p => p.Label, Order).ThenBy(p => p.Units[0].Files[0].Path, StringComparer.Ordinal))
        {
            var at = 0;
            for (var i = 1; i < bins.Count; i++) if (bins[i].Lines < bins[at].Lines) at = i;
            if (bins[at].Pieces.Count > 0 && bins[at].Lines + p.Lines > limit) { bins.Add(([], 0)); at = bins.Count - 1; }
            bins[at].Pieces.Add(p);
            bins[at] = (bins[at].Pieces, bins[at].Lines + p.Lines);
        }
        return [.. bins.Where(b => b.Pieces.Count > 0).Select(b => b.Pieces)];
    }

    /// <summary>"CivilWar" as "Civil war"; "NavalDLCPatch" as "Naval DLC patch".</summary>
    private static string Plain(string name)
    {
        var words = Word().Matches(name).Select(m => m.Value).ToList();
        if (words.Count == 0) return name;
        return string.Join(' ', words.Select((w, i) => w.Length > 1 && w.All(char.IsUpper) ? w : i == 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w.ToLowerInvariant()));
    }

    private static string Lower(string label) => label.Length > 1 && char.IsUpper(label[0]) && char.IsLower(label[1]) ? char.ToLowerInvariant(label[0]) + label[1..] : label;

    /// <summary>A part's name from its biggest pieces: "Court, council and civil war", "Settlements and spoils (RBMCampaign)".</summary>
    private static string Name(IReadOnlyList<Piece> pieces)
    {
        var scope = pieces.Select(p => p.Scope).Distinct(Order).ToList() is [{ Length: > 0 } one] ? one : "";
        var labels = pieces.Select(p => (Label: scope.Length > 0 || p.Scope.Length == 0 ? Plain(p.Label) : $"{p.Scope} {Lower(Plain(p.Label))}", p.Lines))
            .GroupBy(l => l.Label, Order).Select(g => (Label: g.Key, Lines: g.Sum(l => l.Lines), First: g.First()))
            .OrderByDescending(l => l.Lines).ThenBy(l => l.Label, Order).Select(l => l.Label).ToList();
        var shown = labels.Take(3).Select((l, i) => i == 0 ? l : Lower(l)).ToList();
        var text = labels.Count > 3 ? string.Join(", ", shown) + " and others"
            : shown.Count == 1 ? shown[0] : string.Join(", ", shown.Take(shown.Count - 1)) + " and " + shown[^1];
        return (scope.Length > 0 ? $"{text} ({scope})" : text).Replace(':', ' ');
    }

    /// <summary>"Feudal (claim to title)": a word's run, by what follows the word in its first and last names.</summary>
    private static string RunName(string word, IReadOnlyList<Piece> run, HashSet<string> own)
    {
        string After(Unit u)
        {
            var words = Word().Matches(u.Stem).Select(m => m.Value).SkipWhile(w => own.Contains(w)).Skip(1).ToList();
            return words.Count == 0 ? "" : Lower(Plain(string.Concat(words.Take(2))));
        }
        var (first, last) = (After(run[0].Units[0]), After(run[^1].Units[0]));
        var range = first.Length == 0 && last.Length == 0 ? "" : first == last ? first : $"{(first.Length > 0 ? first : "start")} to {(last.Length > 0 ? last : "end")}";
        return range.Length > 0 ? $"{word} ({range})" : word;
    }

    /// <summary>Puts each background part's id on the part that holds the file its <c>where</c> names: the file
    /// called after the type, else one that declares it. Returns the ids that are in no part.</summary>
    private static List<string> Assign(IReadOnlyList<SourceLines> files, List<ModPart> parts, IReadOnlyList<BackgroundPart> background)
    {
        var partOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < parts.Count; i++) foreach (var f in parts[i].Files) partOf[f] = i;
        var named = files.ToLookup(f => FileStem(f.Path), StringComparer.Ordinal);
        var declared = files.SelectMany(f => f.Types.Select(t => (Type: t, File: f))).ToLookup(x => x.Type, x => x.File, StringComparer.Ordinal);
        var shared = new List<string>();
        foreach (var b in background)
        {
            var type = b.Where.Split("::")[0].Split('+')[0].Split('`')[0].Trim();
            var found = type.Length == 0 || type.Contains('/') ? [] : named[type].ToList() is { Count: > 0 } byName ? byName : declared[type].ToList();
            if (b.Feature.Length > 0 && found.Where(f => f.Namespace == b.Feature).ToList() is { Count: > 0 } sameNamespace) found = sameNamespace;
            if (found.Count == 0) { shared.Add(b.Id); continue; }
            // A type in several files (partial classes) goes where most of it is.
            var part = found.GroupBy(f => partOf[f.Path]).OrderByDescending(g => g.Sum(f => f.Lines)).ThenBy(g => g.Key).First().Key;
            parts[part].Background.Add(b.Id);
        }
        return shared;
    }

    // ---- parts.json ----

    private static PartsSource Signature(IReadOnlyList<SourceFile> files) => new() { Files = files.Count, Bytes = files.Sum(f => f.Size) };

    /// <summary>The cut for a mod as it is on disk now, or null for a mod at or under the threshold.</summary>
    public static PartsFile? Make(FoundryStore store, ModStatus mod, int threshold = Threshold, int target = Target)
    {
        var dir = Reading.SourceDir(store, mod.Id);
        var files = Measure(dir);
        var lines = files.Sum(f => f.Lines);
        if (lines <= threshold) return null;
        IReadOnlyList<BackgroundPart> background;
        try { background = store.LoadBackground(mod.Id); } catch (InvalidDataException) { background = []; }
        var (parts, shared) = Cut(files, background, target);
        return new() { Lines = lines, Target = target, Made = DateTimeOffset.Now, Version = mod.Version, Source = Signature(Reading.Files(dir)), Parts = parts, Shared = shared };
    }

    /// <summary>Writes <c>parts.json</c> again from the source on disk, or removes it for a mod at or under the
    /// threshold. Called when the source changes and before a map is sent.</summary>
    public static PartsFile? Refresh(FoundryStore store, ModStatus mod, int threshold = Threshold, int target = Target)
    {
        var made = Make(store, mod, threshold, target);
        if (made == null) File.Delete(store.PartsPath(mod.Id));
        else store.SaveParts(mod.Id, made);
        return made;
    }

    /// <summary>The cut, made again only when the file is missing, unreadable, or was made from other source: another
    /// version of the mod, another number of files or bytes, or a background list written since. Cheap for a mod
    /// that has a file; a mod without one is counted, which is quick for a mod under the threshold.</summary>
    public static PartsFile? Ensure(FoundryStore store, ModStatus mod)
    {
        try
        {
            if (store.LoadParts(mod.Id) is { } have && have.Version == mod.Version && have.Target == Target && Signature(Reading.Files(Reading.SourceDir(store, mod.Id))) is var now
                && now.Files == have.Source.Files && now.Bytes == have.Source.Bytes
                && (!File.Exists(store.BackgroundPath(mod.Id)) || File.GetLastWriteTimeUtc(store.BackgroundPath(mod.Id)) <= File.GetLastWriteTimeUtc(store.PartsPath(mod.Id))))
                return have;
        }
        catch (InvalidDataException) { }   // a broken parts.json is the app's own file: it is made again
        return Refresh(store, mod);
    }

    /// <summary><see cref="Ensure"/> for callers that must not fail because of it: null when the cut could not be made.</summary>
    public static PartsFile? TryEnsure(FoundryStore store, ModStatus mod, bool always = false)
    {
        try { return always ? Refresh(store, mod) : Ensure(store, mod); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>"267,737 lines in 14 parts".</summary>
    public static string Line(PartsFile p) => $"{Number(p.Lines)} lines in {p.Parts.Count} {(p.Parts.Count == 1 ? "part" : "parts")}";
    public static string Number(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

    // ---- progress lines ----

    [GeneratedRegex(@"^\s*Part\s+(\d+)\s+of\s+\d+\b[\s,:.\-–—]*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex PartLine();

    /// <summary>
    /// Each part with the latest thing the progress file says of it. A line counts when it begins "Part N of M",
    /// as the instructions ask: "Part 3 of 9, Court and council: done, 41 rows" gives part 3 "done, 41 rows". Any
    /// other line, and a number no part has, is passed over.
    /// </summary>
    public static IReadOnlyList<PartState> States(IEnumerable<string>? progress, IReadOnlyList<ModPart> parts)
    {
        var latest = new Dictionary<int, string>();
        foreach (var line in progress ?? [])
        {
            if (PartLine().Match(line) is not { Success: true } m || !int.TryParse(m.Groups[1].Value, out var n) || n < 1 || n > parts.Count) continue;
            var rest = m.Groups[2].Value.Trim();
            var name = parts[n - 1].Name;
            if (rest.StartsWith(name, StringComparison.OrdinalIgnoreCase)) rest = rest[name.Length..].TrimStart(' ', ',', ':', '.', '-', '–', '—');
            else if (rest.IndexOf(':') is >= 0 and var colon) rest = rest[(colon + 1)..].Trim();
            latest[n] = rest.Length > 0 ? rest : "started";
        }
        return [.. parts.Select((p, i) => new PartState(p, i + 1, latest.GetValueOrDefault(i + 1, "")))];
    }
}
