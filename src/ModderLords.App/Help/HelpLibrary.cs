using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ModderLords.App.Help;

/// <summary>One help article: a heading of docs/HOW-IT-WORKS.md Part 1 and the text under it.</summary>
/// <param name="Title">The heading, without its hashes.</param>
/// <param name="Parent">The <c>##</c> heading a <c>###</c> article sits under; null for a top-level one.</param>
/// <param name="Anchor">GitHub's anchor for the heading, so the doc's own <c>#links</c> open articles in the app.</param>
/// <param name="Body">The section's Markdown, comments removed.</param>
/// <param name="Keywords">Extra search words from <c>&lt;!-- help-keywords: … --&gt;</c>, lower case.</param>
/// <param name="Tab">The main window tab (English header) the article is about, or null.</param>
public sealed record HelpArticle(string Title, string? Parent, string Anchor, string Body, IReadOnlyList<string> Keywords, string? Tab)
{
    /// <summary>The body as plain text: what search reads and snippets come from.</summary>
    public string PlainText { get; } = HelpLibrary.ToPlainText(Body);

    /// <summary>Order in the guide; ties in search keep this order.</summary>
    public int Order { get; init; }
}

/// <summary>A search hit: the article, its score, and a line of its text around the first match.</summary>
public sealed record HelpResult(HelpArticle Article, int Score, string Snippet);

/// <summary>
/// The app's help. It is Part 1 of docs/HOW-IT-WORKS.md, embedded at build time, so the help and the docs are the
/// same text and cannot drift apart. Each <c>##</c> or <c>###</c> heading is an article. The "The tabs" table also
/// gives each tab without a section of its own a short article, so F1 has something to open on every tab.
/// </summary>
public sealed partial class HelpLibrary
{
    public const string RepoUrl = "https://github.com/PlueRyvius/ModderLords";
    public const string GuideUrl = RepoUrl + "/blob/main/docs/HOW-IT-WORKS.md";
    public const string ReadmeUrl = RepoUrl + "/blob/main/README.md";

    private const string ResourceName = "ModderLords.App.Help.HOW-IT-WORKS.md";
    private const string HowDoI = "How do I…";

    public IReadOnlyList<HelpArticle> Articles { get; }

    public HelpLibrary(IReadOnlyList<HelpArticle> articles) => Articles = articles;

    private static HelpLibrary? _embedded;

    /// <summary>The help that ships with the app. An unreadable resource gives an empty library, never an exception.</summary>
    public static HelpLibrary Embedded => _embedded ??= LoadEmbedded();

    private static HelpLibrary LoadEmbedded()
    {
        try
        {
            using var s = typeof(HelpLibrary).Assembly.GetManifestResourceStream(ResourceName);
            if (s is null) return new([]);
            using var r = new StreamReader(s, Encoding.UTF8);
            return Parse(r.ReadToEnd());
        }
        catch (Exception) { return new([]); }
    }

    // ---- parsing ---------------------------------------------------------------------------------------

    [GeneratedRegex(@"^<!--\s*help-(keywords|tab):\s*(.*?)\s*-->\s*$")]
    private static partial Regex CommentLine();

    [GeneratedRegex(@"^\|\s*\*\*(.+?)\*\*\s*\|\s*(.+?)\s*\|\s*$")]
    private static partial Regex TabRow();

    /// <summary>Splits the guide into articles. Only Part 1 ("Using it") is read; Part 2 is for contributors.</summary>
    public static HelpLibrary Parse(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        int start = Array.FindIndex(lines, l => l.StartsWith("# Part 1", StringComparison.Ordinal));
        int end = Array.FindIndex(lines, l => l.StartsWith("# Part 2", StringComparison.Ordinal));
        if (start < 0) start = -1;
        if (end < 0) end = lines.Length;

        var articles = new List<HelpArticle>();
        string? section = null;
        string? title = null, parent = null, tab = null;
        var keywords = new List<string>();
        var body = new List<string>();

        void Flush()
        {
            if (title is null) return;
            var text = string.Join('\n', body).Trim('\n', ' ');
            // A trailing rule separates Part 1 from Part 2 on GitHub; it is not part of the last article.
            if (text.EndsWith("---", StringComparison.Ordinal)) text = text[..^3].TrimEnd();
            articles.Add(new HelpArticle(title, parent, Slug(title), text, keywords.ToArray(), tab) { Order = articles.Count });
        }

        for (int i = start + 1; i < end; i++)
        {
            var line = lines[i];
            int level = line.StartsWith("### ", StringComparison.Ordinal) ? 3 : line.StartsWith("## ", StringComparison.Ordinal) ? 2 : 0;
            if (level > 0)
            {
                Flush();
                title = line[(level + 1)..].Trim();
                if (level == 2) { section = title; parent = null; }
                else parent = section;
                tab = null;
                keywords = [];
                body = [];
                continue;
            }
            if (title is null) continue;
            if (CommentLine().Match(line) is { Success: true } m)
            {
                if (m.Groups[1].Value == "tab") tab = m.Groups[2].Value;
                else keywords.AddRange(m.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(k => k.ToLowerInvariant()));
                continue;
            }
            body.Add(line);
        }
        Flush();

        AddTabArticles(articles);
        return new HelpLibrary(articles);
    }

    /// <summary>One short article per row of "The tabs" table, for tabs that have no section of their own.</summary>
    private static void AddTabArticles(List<HelpArticle> articles)
    {
        int at = articles.FindIndex(a => a.Title == "The tabs");
        if (at < 0) return;
        var table = articles[at];
        var covered = articles.Where(a => a.Tab is not null).Select(a => a.Tab!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<HelpArticle>();
        foreach (var line in table.Body.Split('\n'))
        {
            if (TabRow().Match(line) is not { Success: true } m) continue;
            var name = m.Groups[1].Value;
            if (covered.Contains(name)) continue;
            var title = $"The {name} tab";
            added.Add(new HelpArticle(title, table.Title, Slug(title), m.Groups[2].Value, [name.ToLowerInvariant()], name));
        }
        articles.InsertRange(at + 1, added);
        for (int i = 0; i < articles.Count; i++) articles[i] = articles[i] with { Order = i };
    }

    /// <summary>GitHub's heading anchor: lower case, punctuation dropped, spaces to hyphens.</summary>
    public static string Slug(string heading)
    {
        var sb = new StringBuilder();
        foreach (var c in heading.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            else if (c == ' ') sb.Append('-');
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    internal static string ToPlainText(string markdown)
    {
        var s = MarkdownLink().Replace(markdown, "$1");
        s = s.Replace("**", "").Replace("`", "").Replace("|", " ");
        var lines = s.Split('\n').Select(l => l.Trim().TrimStart('-', '*', ' ').Trim()).Where(l => l.Length > 0 && !l.StartsWith("---", StringComparison.Ordinal));
        return string.Join(' ', lines);
    }

    // ---- lookups ---------------------------------------------------------------------------------------

    /// <summary>The tabs the shipped help has an article for, by English header.</summary>
    public static IReadOnlyList<string> TabNames =>
        Embedded.Articles.Where(a => a.Tab is not null).Select(a => a.Tab!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public HelpArticle? ByAnchor(string anchor) =>
        Articles.FirstOrDefault(a => string.Equals(a.Anchor, anchor.TrimStart('#'), StringComparison.OrdinalIgnoreCase));

    /// <summary>The article F1 opens on a tab: the tab's own section, else its row of "The tabs".</summary>
    public HelpArticle? ForTab(string? tab) =>
        tab is null ? null : Articles.FirstOrDefault(a => string.Equals(a.Tab, tab, StringComparison.OrdinalIgnoreCase));

    /// <summary>The <c>###</c> articles under a <c>##</c> one, listed at its end.</summary>
    public IEnumerable<HelpArticle> Children(HelpArticle article) =>
        article.Parent is null ? Articles.Where(a => a.Parent == article.Title) : [];

    /// <summary>
    /// Where a link in the guide goes: an article in this help (<c>#anchor</c> of a Part 1 heading), or a page on
    /// GitHub. Relative links are read from docs/, where HOW-IT-WORKS.md lives.
    /// </summary>
    public (HelpArticle? Article, Uri? External) ResolveLink(string href)
    {
        if (href.StartsWith('#'))
            return ByAnchor(href) is { } a ? (a, null) : (null, new Uri(GuideUrl + href));
        if (Uri.TryCreate(href, UriKind.Absolute, out var abs) && abs.Scheme is "http" or "https") return (null, abs);
        // ../README.md#x is the repo's root; DEVELOPMENT.md and the like sit beside HOW-IT-WORKS.md.
        var path = href.StartsWith("../", StringComparison.Ordinal) ? href[3..] : "docs/" + href;
        return (null, new Uri($"{RepoUrl}/blob/main/{path}"));
    }

    // ---- search ----------------------------------------------------------------------------------------

    /// <summary>Words that say nothing about what is wanted: "how do I share my list" searches "share list".</summary>
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "how", "do", "does", "i", "my", "to", "is", "it", "can", "what", "why", "where", "when",
        "of", "in", "on", "for", "and", "or", "with", "me", "you", "your", "this", "that", "be", "are", "get", "?",
    };

    /// <summary>The words of a query that search uses, lower case.</summary>
    public static string[] Terms(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var words = query.ToLowerInvariant()
            .Split([' ', '\t', '?', '!', ',', '.', ';', ':', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Distinct().ToArray();
        var kept = words.Where(w => !StopWords.Contains(w)).ToArray();
        // "how do I" alone still searches something.
        return kept.Length > 0 ? kept : words;
    }

    /// <summary>
    /// Ranked search. Every term must appear in an article (title, keywords or text) for it to be listed, apart from
    /// words that appear nowhere in the help, which are ignored. A term in
    /// the title counts most, then a keyword, then the text. "mods" also finds "mod". An empty query lists every
    /// article in the guide's order.
    /// </summary>
    public IReadOnlyList<HelpResult> Search(string? query)
    {
        var asked = Terms(query);
        if (asked.Length == 0) return Articles.Select(a => new HelpResult(a, 0, "")).ToList();
        // A word no article has at all ("why did the server crash": "did") is left out rather than matching nothing.
        var terms = asked.Where(t => Articles.Any(a => TermScore(a, t) > 0 || (t.Length > 3 && t.EndsWith('s') && TermScore(a, t[..^1]) > 0))).ToArray();
        if (terms.Length == 0) return [];

        var phrase = string.Join(' ', terms);
        var results = new List<HelpResult>();
        foreach (var a in Articles)
        {
            int total = 0;
            bool all = true;
            foreach (var term in terms)
            {
                int s = TermScore(a, term);
                if (s == 0 && term.Length > 3 && term.EndsWith('s')) s = TermScore(a, term[..^1]);
                if (s == 0) { all = false; break; }
                total += s;
            }
            if (!all) continue;
            if (terms.Length > 1 && a.Title.Contains(phrase, StringComparison.OrdinalIgnoreCase)) total += 8;
            // The "How do I…" answers are written as ways in: short, and linking to the details.
            if (a.Parent == HowDoI) total += 5;
            results.Add(new HelpResult(a, total, Snippet(a.PlainText, terms)));
        }
        return results.OrderByDescending(r => r.Score).ThenBy(r => r.Article.Order).ToList();
    }

    private static int TermScore(HelpArticle a, string term)
    {
        int score = 0;
        if (StartsWord(a.Title, term)) score += 10;
        else if (a.Title.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 6;
        if (a.Keywords.Any(k => k == term)) score += 6;
        else if (a.Keywords.Any(k => k.Contains(term, StringComparison.Ordinal))) score += 4;
        score += Math.Min(3, Count(a.PlainText, term));
        return score;
    }

    private static bool StartsWord(string text, string term)
    {
        for (int i = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); i >= 0;
             i = text.IndexOf(term, i + 1, StringComparison.OrdinalIgnoreCase))
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true;
        return false;
    }

    private static int Count(string text, string term)
    {
        int n = 0;
        for (int i = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); i >= 0 && n < 10;
             i = text.IndexOf(term, i + term.Length, StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    /// <summary>About 140 characters of the text around the first term found, cut at word edges.</summary>
    internal static string Snippet(string text, string[] terms, int width = 140)
    {
        if (text.Length <= width) return text;
        int hit = terms.Select(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        int from = Math.Max(0, hit - width / 3);
        if (from > 0) { int sp = text.IndexOf(' ', from); from = sp >= 0 && sp < hit ? sp + 1 : from; }
        int to = Math.Min(text.Length, from + width);
        if (to < text.Length) { int sp = text.LastIndexOf(' ', to); if (sp > from) to = sp; }
        return (from > 0 ? "…" : "") + text[from..to].Trim() + (to < text.Length ? "…" : "");
    }
}
