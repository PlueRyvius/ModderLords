using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ModderLords.App.Help;

/// <summary>
/// Draws an article's Markdown as a FlowDocument: paragraphs, bullet and numbered lists (nested), tables, bold,
/// italic, code and links, with the search words highlighted. Only what HOW-IT-WORKS.md Part 1 uses is supported;
/// anything else shows as plain text, never as an error. Colours are theme resources, so it follows Light and Dark.
/// </summary>
public sealed partial class HelpRenderer(IReadOnlyList<string> terms, Action<string> onLink)
{
    [GeneratedRegex(@"^(?<indent>\s*)(?<mark>[-*]|\d+\.)\s+(?<text>.*)$")]
    private static partial Regex ListLine();

    [GeneratedRegex(@"\*\*(?<b>.+?)\*\*|`(?<c>[^`]+)`|\[(?<lt>[^\]]+)\]\((?<lu>[^)\s]+)\)|(?<![\w*])\*(?<i>[^*\s][^*]*?)\*(?![\w*])")]
    private static partial Regex InlineToken();

    public FlowDocument Render(string markdown)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0), FontSize = 14, LineHeight = 21 };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Foreground");
        doc.FontFamily = new FontFamily("Segoe UI");
        foreach (var b in Blocks(markdown)) doc.Blocks.Add(b);
        return doc;
    }

    /// <summary>The blocks of a piece of Markdown, in order.</summary>
    public IEnumerable<Block> Blocks(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        // Open lists, outermost first: the indent of their items, the list, and its last item.
        var lists = new List<(int Indent, List List, ListItem? Last)>();
        var output = new List<Block>();

        void EndParagraph()
        {
            if (paragraph.Count == 0) return;
            output.Add(Para(string.Join(' ', paragraph)));
            paragraph.Clear();
        }
        void EndLists()
        {
            if (lists.Count > 0) output.Add(lists[0].List);
            lists.Clear();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0) { EndParagraph(); continue; }

            if (line.TrimStart().StartsWith('|'))
            {
                EndParagraph(); EndLists();
                var rows = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('|')) rows.Add(lines[i++].Trim());
                i--;
                output.Add(Table(rows));
                continue;
            }

            int indent = line.Length - line.TrimStart().Length;
            if (ListLine().Match(line) is { Success: true } m)
            {
                EndParagraph();
                indent = m.Groups["indent"].Value.Length;
                bool numbered = char.IsDigit(m.Groups["mark"].Value[0]);
                while (lists.Count > 0 && lists[^1].Indent > indent) lists.RemoveAt(lists.Count - 1);
                if (lists.Count == 0 || lists[^1].Indent < indent)
                {
                    var list = new List { MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 2, 0, 6), Padding = new Thickness(22, 0, 0, 0) };
                    if (lists.Count > 0 && lists[^1].Last is { } owner) owner.Blocks.Add(list);
                    lists.Add((indent, list, null));
                }
                var item = new ListItem(Para(m.Groups["text"].Value, bottom: 2));
                lists[^1].List.ListItems.Add(item);
                lists[^1] = lists[^1] with { Last = item };
                continue;
            }

            if (lists.Count > 0 && indent > 0)
            {
                // Indented text under a list item: a wrapped line of the item, or a paragraph of its own inside it.
                var owner = lists.LastOrDefault(l => l.Indent < indent).Last ?? lists[^1].Last;
                if (owner is not null)
                {
                    bool joins = i > 0 && lines[i - 1].Trim().Length > 0 && owner.Blocks.LastBlock is Paragraph;
                    if (joins) AddInlines(((Paragraph)owner.Blocks.LastBlock).Inlines, " " + line.Trim());
                    else
                    {
                        while (lists.Count > 0 && lists[^1].Last != owner) lists.RemoveAt(lists.Count - 1);
                        owner.Blocks.Add(Para(line.Trim(), bottom: 2));
                    }
                    continue;
                }
            }

            EndLists();
            paragraph.Add(line.Trim());
        }
        EndParagraph();
        EndLists();
        return output;
    }

    private Paragraph Para(string text, double bottom = 10)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, bottom) };
        AddInlines(p.Inlines, text);
        return p;
    }

    private Table Table(List<string> rows)
    {
        static string[] Cells(string row) => row.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
        var header = Cells(rows[0]);
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 10) };
        for (int c = 0; c < header.Length; c++)
            table.Columns.Add(new TableColumn { Width = new GridLength(c == 0 ? 1 : 4, GridUnitType.Star) });
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        foreach (var (row, index) in rows.Select((r, n) => (r, n)))
        {
            if (index == 1 && row.Replace("|", "").Trim().Trim('-', ':', ' ').Length == 0) continue;
            var tr = new TableRow();
            foreach (var text in Cells(row))
            {
                var p = Para(text, bottom: 0);
                if (index == 0) p.FontWeight = FontWeights.Bold;
                var cell = new TableCell(p) { Padding = new Thickness(6, 4, 6, 4), BorderThickness = new Thickness(0, 0, 0, 1) };
                cell.SetResourceReference(TableCell.BorderBrushProperty, "GridLine");
                tr.Cells.Add(cell);
            }
            group.Rows.Add(tr);
        }
        return table;
    }

    /// <summary>Adds Markdown inline text: bold, italic, code and links, with search words highlighted.</summary>
    public void AddInlines(InlineCollection target, string text)
    {
        int at = 0;
        foreach (Match m in InlineToken().Matches(text))
        {
            if (m.Index > at) AddText(target, text[at..m.Index]);
            if (m.Groups["b"].Success)
            {
                var bold = new Bold();
                AddInlines(bold.Inlines, m.Groups["b"].Value);
                target.Add(bold);
            }
            else if (m.Groups["c"].Success)
            {
                var code = new Span { FontFamily = new FontFamily("Consolas") };
                code.SetResourceReference(TextElement.BackgroundProperty, "ControlBackground");
                AddText(code.Inlines, m.Groups["c"].Value);
                target.Add(code);
            }
            else if (m.Groups["lt"].Success)
            {
                var href = m.Groups["lu"].Value;
                var link = new Hyperlink { ToolTip = href.StartsWith('#') ? null : href };
                link.SetResourceReference(TextElement.ForegroundProperty, "LogTool");
                AddInlines(link.Inlines, m.Groups["lt"].Value);
                link.Click += (_, _) => onLink(href);
                target.Add(link);
            }
            else
            {
                var italic = new Italic();
                AddInlines(italic.Inlines, m.Groups["i"].Value);
                target.Add(italic);
            }
            at = m.Index + m.Length;
        }
        if (at < text.Length) AddText(target, text[at..]);
    }

    /// <summary>Plain text, with each search word wrapped in a highlight.</summary>
    private void AddText(InlineCollection target, string text)
    {
        int at = 0;
        while (at < text.Length)
        {
            var (index, length) = NextHit(text, at);
            if (index < 0) break;
            if (index > at) target.Add(new Run(text[at..index]));
            var hit = new Run(text.Substring(index, length));
            hit.SetResourceReference(TextElement.BackgroundProperty, "GoldBackground");
            hit.SetResourceReference(TextElement.ForegroundProperty, "GoldForeground");
            target.Add(hit);
            at = index + length;
        }
        if (at < text.Length) target.Add(new Run(text[at..]));
    }

    private (int Index, int Length) NextHit(string text, int from)
    {
        int best = -1, length = 0;
        foreach (var t in terms)
        {
            if (t.Length < 2) continue;
            int i = text.IndexOf(t, from, StringComparison.OrdinalIgnoreCase);
            if (i >= 0 && (best < 0 || i < best || (i == best && t.Length > length))) { best = i; length = t.Length; }
        }
        return (best, length);
    }
}
