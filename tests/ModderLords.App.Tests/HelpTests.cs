using System.IO;
using System.Text.RegularExpressions;
using ModderLords.App.Help;
using Xunit;

namespace ModderLords.App.Tests;

public sealed class HelpTests
{
    private const string Guide = """
        # How ModderLords works

        Intro, not help.

        # Part 1: Using it

        ## The tabs
        <!-- help-keywords: overview -->

        | Tab | What it is for |
        |---|---|
        | **Mods** | Every mod on this PC. [More](../README.md#mods) |
        | **Host** | Running the server. |
        | **Share** | Send the list to players. |

        ## How do I…

        Short answers.

        ### Send my mod list to a friend?
        <!-- help-keywords: share code, friend, ML- -->

        Press **Get share code** on the Share tab. [More](#share-codes)

        ### Find out why the game crashed?
        <!-- help-keywords: crash, logs -->

        Drop the crash folder on the window.

        ## The Host tab
        <!-- help-tab: Host -->

        - **Campaign time**: Pause, 1x and 2x.
          Works while the server runs.
        - **Server upkeep**: restart every N hours.

        ## Share codes

        Codes such as `ML-7KQ2XD` are deleted after 90 days. Mods mods mods mods.

        ---

        # Part 2: How it works underneath

        ## The projects

        Contributors only: crash internals.
        """;

    private static HelpLibrary Library() => HelpLibrary.Parse(Guide);

    private static string[] Titles(IEnumerable<HelpResult> results) => results.Select(r => r.Article.Title).ToArray();

    [Fact]
    public void Only_part_one_becomes_articles_one_per_heading()
    {
        var lib = Library();
        Assert.Equal(
            ["The tabs", "The Mods tab", "The Share tab", "How do I…", "Send my mod list to a friend?", "Find out why the game crashed?", "The Host tab", "Share codes"],
            lib.Articles.Select(a => a.Title).ToArray());
        Assert.DoesNotContain(lib.Articles, a => a.Title == "The projects");
        Assert.Equal("How do I…", lib.Articles.Single(a => a.Title == "Send my mod list to a friend?").Parent);
        Assert.Null(lib.Articles.Single(a => a.Title == "The Host tab").Parent);
        // The rule before Part 2 is not part of the last article, and the comments are not shown.
        Assert.DoesNotContain("---", lib.Articles.Last().Body);
        Assert.DoesNotContain(lib.Articles, a => a.Body.Contains("<!--"));
    }

    [Fact]
    public void Keywords_and_tabs_come_from_the_comments()
    {
        var lib = Library();
        var share = lib.Articles.Single(a => a.Title == "Send my mod list to a friend?");
        Assert.Equal(["share code", "friend", "ml-"], share.Keywords);
        Assert.Equal("Host", lib.Articles.Single(a => a.Title == "The Host tab").Tab);
    }

    [Fact]
    public void Each_tab_in_the_table_gets_an_article_unless_it_has_a_section()
    {
        var lib = Library();
        Assert.Equal("Every mod on this PC. [More](../README.md#mods)", lib.ForTab("Mods")!.Body);
        Assert.Equal("The tabs", lib.ForTab("Mods")!.Parent);
        Assert.Equal("The Host tab", lib.ForTab("host")!.Title);
        Assert.Single(lib.Articles, a => a.Tab == "Host");
        Assert.Null(lib.ForTab("Console"));
        Assert.Null(lib.ForTab(null));
    }

    [Fact]
    public void Empty_search_lists_everything_in_the_guide_order()
    {
        var lib = Library();
        Assert.Equal(lib.Articles.Select(a => a.Title), Titles(lib.Search("")));
        Assert.Equal(lib.Articles.Select(a => a.Title), Titles(lib.Search("   ")));
    }

    [Fact]
    public void A_title_match_ranks_above_a_text_match()
    {
        // "Share codes" has it in its title; the friend question only in its text and keywords; the Share tab row in its title too.
        var results = Library().Search("share codes");
        Assert.Equal("Share codes", results[0].Article.Title);
        Assert.Contains("Send my mod list to a friend?", Titles(results));
    }

    [Fact]
    public void Keywords_find_articles_whose_text_lacks_the_word()
    {
        Assert.Equal("Send my mod list to a friend?", Library().Search("friend")[0].Article.Title);
        Assert.Equal(["Find out why the game crashed?"], Titles(Library().Search("logs")));
    }

    [Fact]
    public void Every_word_must_match_and_question_words_are_ignored()
    {
        Assert.Empty(Library().Search("crash upkeep"));
        Assert.Equal(["Find out why the game crashed?"], Titles(Library().Search("How do I find why my game crashed?")));
        // A word the help never uses is left out instead of hiding every result.
        Assert.Equal(["Find out why the game crashed?"], Titles(Library().Search("why did the game crash")));
        Assert.Equal(["share", "list"], HelpLibrary.Terms("How do I share my list?"));
        // A query of nothing but question words still searches them.
        Assert.Equal(["how", "do", "i"], HelpLibrary.Terms("how do I"));
    }

    [Fact]
    public void Search_is_case_blind_and_finds_singulars_from_plurals()
    {
        Assert.Equal(Titles(Library().Search("SERVER")), Titles(Library().Search("server")));
        Assert.Contains("The Host tab", Titles(Library().Search("restarts")));
    }

    [Fact]
    public void Search_does_not_match_link_targets_or_markup()
    {
        // "readme" is only in a link's address, never in text a reader sees.
        Assert.Empty(Library().Search("readme"));
        Assert.Empty(Library().Search("help-keywords"));
    }

    [Fact]
    public void Snippets_show_the_text_around_the_match()
    {
        var text = string.Join(' ', Enumerable.Repeat("filler", 60)) + " the needle is here " + string.Join(' ', Enumerable.Repeat("tail", 60));
        var snippet = HelpLibrary.Snippet(text, ["needle"]);
        Assert.Contains("needle", snippet);
        Assert.StartsWith("…", snippet);
        Assert.EndsWith("…", snippet);
        Assert.True(snippet.Length <= 145);
        Assert.Equal("short text", HelpLibrary.Snippet("short text", ["x"]));
    }

    [Theory]
    [InlineData("How do I…", "how-do-i")]
    [InlineData("Roles: where a mod's code runs", "roles-where-a-mods-code-runs")]
    [InlineData("Coop's server terms", "coops-server-terms")]
    [InlineData("Bannerlord v1.5.7", "bannerlord-v157")]
    public void Anchors_are_githubs(string heading, string anchor) => Assert.Equal(anchor, HelpLibrary.Slug(heading));

    [Fact]
    public void Links_open_articles_here_or_pages_on_GitHub()
    {
        var lib = Library();
        Assert.Equal("Share codes", lib.ResolveLink("#share-codes").Article!.Title);
        Assert.Equal(HelpLibrary.GuideUrl + "#the-projects", lib.ResolveLink("#the-projects").External!.AbsoluteUri);
        Assert.Equal(HelpLibrary.RepoUrl + "/blob/main/README.md#mods", lib.ResolveLink("../README.md#mods").External!.AbsoluteUri);
        Assert.Equal(HelpLibrary.RepoUrl + "/blob/main/docs/DEVELOPMENT.md", lib.ResolveLink("DEVELOPMENT.md").External!.AbsoluteUri);
        Assert.Equal("https://example.com/", lib.ResolveLink("https://example.com").External!.AbsoluteUri);
    }

    [Fact]
    public void Picking_a_result_and_clearing_the_search_keeps_the_article()
    {
        var vm = new HelpViewModel(Library());
        Assert.False(vm.IsSearching);
        Assert.Equal("The tabs", vm.Selected!.Article.Title);

        vm.Query = "crash";
        Assert.True(vm.IsSearching);
        Assert.Equal("Find out why the game crashed?", vm.Selected!.Article.Title);
        Assert.Equal("1 of 8 topics", vm.CountText);

        vm.Query = "";
        Assert.Equal("Find out why the game crashed?", vm.Selected!.Article.Title);
        Assert.Equal(8, vm.Results.Count);

        vm.Query = "zzzz";
        Assert.True(vm.NothingFound);
        Assert.Null(vm.Selected);
    }

    [Fact]
    public void Showing_an_article_outside_the_results_clears_the_search()
    {
        var lib = Library();
        var vm = new HelpViewModel(lib) { Query = "crash" };
        vm.Show(lib.ForTab("Host")!);
        Assert.Equal("", vm.Query);
        Assert.Equal("The Host tab", vm.Selected!.Article.Title);
    }

    // ---- the help that ships -------------------------------------------------------------------------------

    [Fact]
    public void The_shipped_help_is_part_one_of_the_guide()
    {
        var lib = HelpLibrary.Embedded;
        Assert.True(lib.Articles.Count > 30, $"only {lib.Articles.Count} articles");
        Assert.Contains(lib.Articles, a => a.Title == "Hosting");
        Assert.DoesNotContain(lib.Articles, a => a.Title == "The projects");   // Part 2
        Assert.Equal(lib.Articles.Count, lib.Articles.Select(a => a.Anchor).Distinct().Count());
    }

    [Theory]
    [InlineData("share my mods", "Send my mod list to a friend?")]
    [InlineData("crash", "Find out why the game or server crashed?")]
    [InlineData("install mod zip", "Add mods I downloaded?")]
    [InlineData("host a server", "Host a Coop server?")]
    [InlineData("backup", "Go back to an older save?")]
    public void Common_questions_find_their_answer_near_the_top(string query, string expected)
    {
        var top = HelpLibrary.Embedded.Search(query).Take(3).Select(r => r.Article.Title).ToList();
        Assert.True(top.Contains(expected), $"'{query}' gave: " + string.Join("; ", top));
    }

    [Fact]
    public void Every_link_inside_the_help_leads_somewhere()
    {
        var lib = HelpLibrary.Embedded;
        // A #link to a Part 1 heading must open its article; anything else goes to GitHub, where it must exist.
        var guide = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "HOW-IT-WORKS.md"));
        var anchors = Regex.Matches(guide, @"^#{1,4} (.+)$", RegexOptions.Multiline).Select(m => HelpLibrary.Slug(m.Groups[1].Value.Trim())).ToHashSet();
        foreach (var a in lib.Articles)
            foreach (Match m in Regex.Matches(a.Body, @"\]\((#[^)]+)\)"))
            {
                var href = m.Groups[1].Value;
                Assert.True(anchors.Contains(href[1..]), $"'{a.Title}' links to {href}, which is no heading of HOW-IT-WORKS.md");
            }
    }

    [Fact]
    public void Every_tab_of_the_main_window_has_help()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "ModderLords.App", "MainWindow.xaml"));
        // The main TabControl's own tabs are indented 12 spaces; the Characters tab's inner tabs are deeper.
        var tabs = Regex.Matches(xaml, @"^ {12}<TabItem Header=""\{l:T '([^']+)'\}""", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.True(tabs.Count >= 10, $"found only {tabs.Count} tabs");
        foreach (var tab in tabs)
            Assert.True(HelpLibrary.Embedded.ForTab(tab) is not null, $"The {tab} tab has no help: add it to \"The tabs\" in docs/HOW-IT-WORKS.md");
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "docs", "HOW-IT-WORKS.md"))) return dir.FullName;
        throw new DirectoryNotFoundException("repo root");
    }
}
