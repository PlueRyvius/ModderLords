using System.Text.Json;

namespace ModderLords.Foundry.Tests;

public sealed class BoardTextTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Good = """
        { "does": "Turns soldiers into companions.", "why": "Most of it runs on one player's PC.",
          "work": [ { "label": "player actions", "count": 9 }, { "label": "battle features", "count": 5 } ],
          "off": [ "Companion swap" ], "assessed": "2026-12-25", "mod_version": "1.5.3.3", "coop_version": "0.1.9" }
        """;

    private static string With(Action<Dictionary<string, object?>> change)
    {
        var o = JsonSerializer.Deserialize<Dictionary<string, object?>>(Good)!;
        change(o);
        return JsonSerializer.Serialize(o);
    }

    [Fact] public void Text_the_board_takes_has_no_problems() => Assert.Empty(BoardText.Problems(Good, 31));

    [Fact]
    public void The_versions_are_read_under_the_boards_names()
    {
        var t = JsonSerializer.Deserialize<BoardText>(Good, FoundryStore.Json)!;
        Assert.Equal(("1.5.3.3", "0.1.9"), (t.ModVersion, t.CoopVersion));
    }

    [Theory]
    [InlineData("", "no board text")]
    [InlineData("{ oops", "not valid JSON")]
    public void Text_that_is_missing_or_broken_is_named(string json, string expected) =>
        Assert.Contains(expected, Assert.Single(BoardText.Problems(json, 31)));

    [Fact] public void A_missing_why_stops_it() => Assert.Contains(BoardText.Problems(With(o => o["why"] = " "), 31), p => p.Contains("\"why\" is empty"));
    [Fact] public void A_why_the_board_would_cut_stops_it() => Assert.Contains(BoardText.Problems(With(o => o["why"] = new string('x', 701)), 31), p => p.Contains("\"why\" is over"));
    [Fact] public void A_day_in_another_form_stops_it() => Assert.Contains(BoardText.Problems(With(o => o["assessed"] = "25 Dec 2026"), 31), p => p.Contains("assessed"));
    [Fact] public void Work_that_adds_up_to_more_than_the_table_stops_it() => Assert.Contains(BoardText.Problems(Good, 13), p => p.Contains("adds up to 14"));
    [Fact] public void A_work_line_without_a_count_stops_it() =>
        Assert.Contains(BoardText.Problems(With(o => o["work"] = new[] { new { label = "player actions", count = 0 } }), 31), p => p.Contains("count from 1 to 999"));
    [Fact] public void Text_over_the_boards_limit_stops_it() =>
        Assert.Contains("over 4000", Assert.Single(BoardText.Problems(With(o => o["off"] = Enumerable.Repeat(new string('x', 150), 30).ToArray()), 31)));

    [Fact]
    public void The_request_asks_for_the_public_text_only()
    {
        var store = new FoundryStore(Path.Combine(_dir, "data"));
        var text = Instructions.Board(store, new() { Id = "ProvenSteel", Name = "Proven Steel", Version = "v1.5.3.3" }, 31, "0.1.9");
        Assert.Contains(store.BoardPath("ProvenSteel"), text);
        Assert.Contains(store.AssessmentPath("ProvenSteel"), text);
        Assert.Contains("\"coop_version\": \"0.1.9\"", text);
        Assert.Contains("the mod's author, their permissions", text);
        Assert.Contains("the recommendation (go, hold or no)", text);
        Assert.Contains("{REQUEST}.json", text);
        Assert.DoesNotContain("How Coop runs", text); // it reads the finished table, not the code
    }

    [Fact]
    public void Edited_text_is_kept_as_written()
    {
        var store = new FoundryStore(Path.Combine(_dir, "data"));
        Directory.CreateDirectory(store.ModDir("M"));
        Assert.Equal("", store.LoadBoard("M"));
        store.SaveBoard("M", Good);
        Assert.Equal(Good, store.LoadBoard("M"));
    }
}
