using System.Text.Json;

namespace ModderLords.Foundry.Tests;

public sealed class RowIdTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    public RowIdTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose() => Directory.Delete(_dir, true);

    private static MapRow Row(string where, string id = "") => new() { Id = id, What = "Does " + where, Where = where, Pattern = "server-only", Fix = "gate", Test = "run" };
    private static Assessment Good(params MapRow[] rows) => new() { Summary = "s", Size = "small", Recommendation = "go", Why = "w", Permission = "MIT", Rows = [.. rows],
        Areas = Areas.All.ToDictionary(a => a.Id, _ => "Doesn't apply: data only") };

    /// <summary>A file as it was before rows had ids: none of the new keys.</summary>
    private void WriteOldTable(string mod, int rows)
    {
        Directory.CreateDirectory(_store.ModDir(mod));
        var list = string.Join(",", Enumerable.Range(1, rows).Select(i => $$"""{ "what": "Thing {{i}}", "pattern": "server-only", "where": "T::M{{i}}", "state": "", "fix": "gate", "test": "run", "covers": [] }"""));
        File.WriteAllText(_store.AssessmentPath(mod), $$"""{ "summary": "s", "size": "small", "recommendation": "go", "why": "w", "permission": "MIT", "rows": [{{list}}] }""");
    }

    [Fact]
    public void An_old_table_gets_ids_in_order_and_keeps_them()
    {
        WriteOldTable("M", 3);
        var a = _store.LoadAssessment("M")!;
        Assert.Equal(["R1", "R2", "R3"], a.Rows.Select(r => r.Id));
        Assert.All(a.Rows, r => Assert.Equal(("", "", "", 0), (r.Ours, r.OursNote, r.Weight, r.Suites.Count)));
        Assert.Contains("\"id\": \"R2\"", File.ReadAllText(_store.AssessmentPath("M")));   // saved, so they stay

        // The file is not written again when nothing changed.
        var written = File.GetLastWriteTimeUtc(_store.AssessmentPath("M"));
        Assert.Equal(["T::M1", "T::M2", "T::M3"], _store.LoadAssessment("M")!.Rows.Select(r => r.Where));
        Assert.Equal(written, File.GetLastWriteTimeUtc(_store.AssessmentPath("M")));
    }

    [Fact]
    public void An_id_is_never_given_twice_even_after_its_row_has_gone()
    {
        var a = Good(Row("A"), Row("B"), Row("C"));
        Assert.True(TableRows.Tidy(a));
        a.Rows.RemoveAt(2);                    // R3 goes
        a.Rows.Insert(0, Row("D"));            // a new row, put first
        a.Rows.Add(Row("E", "r2"));            // a second R2
        a.Rows.Add(Row("F", "seven"));         // not an id
        TableRows.Tidy(a);
        Assert.Equal(["R4", "R1", "R2", "R5", "R6"], a.Rows.Select(r => r.Id));
        Assert.Equal(6, a.LastId);
        Assert.False(TableRows.Tidy(a));
    }

    [Fact]
    public void An_old_feature_file_is_changed_to_ids_and_counts_the_same()
    {
        WriteOldTable("M", 7);
        File.WriteAllText(_store.FeaturesPath("M"), """
            [ { "label": "A", "rows": [3, 1, 2], "state": "working", "note": "" },
              { "label": "B", "rows": [7], "state": "in_progress", "note": "" },
              { "label": "C", "rows": [5, 6], "state": "off", "note": "why" } ]
            """);
        var list = _store.LoadFeatures("M");
        Assert.Equal(["R3", "R1", "R2"], list[0].Rows);
        Assert.Equal((3, 6, "1 in progress · 2 off in Coop", 0, 0), Feature.Progress(list));
        Assert.Equal([3, 1, 2], Feature.ForBoard(list).Select(f => f.Count));
        Assert.Empty(Feature.Problems(list, _store.LoadAssessment("M")!.Rows));
        Assert.Equal("why", list[2].Note);

        var saved = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(_store.FeaturesPath("M")));
        Assert.Equal("R7", saved[1].GetProperty("rows")[0].GetString());
        Assert.Equal(["R5", "R6"], _store.LoadFeatures("M")[2].Rows);
    }

    [Fact]
    public void A_feature_row_the_table_does_not_have_is_reported_not_guessed()
    {
        WriteOldTable("M", 2);
        File.WriteAllText(_store.FeaturesPath("M"), """[ { "label": "A", "rows": [1, 9, "R2", "R8"], "state": "working" } ]""");
        var list = _store.LoadFeatures("M");
        Assert.Equal(["R1", "9", "R2", "R8"], list[0].Rows);
        var problems = Feature.Problems(list, _store.LoadAssessment("M")!.Rows);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("names row 9"));
    }

    [Fact]
    public void A_correction_by_id_lands_on_its_row_after_rows_were_added_before_it()
    {
        var a = Good(Row("A"), Row("B"), Row("C"));
        TableRows.Tidy(a);
        a.Rows.Insert(0, Row("B"));            // a new row before it, in the same place in the code
        a.Rows.Insert(0, Row("Z"));
        TableRows.Tidy(a);
        var left = AssessmentCheck.Merge(a, new()
        {
            Corrections = [new() { Id = "r2", Pattern = "settings", Weight = "Major" }, new() { Id = "R9", Pattern = "safe" }],
            Missing = [new() { Id = "R1", What = "Bribe", Where = "C::D", Pattern = "player-action" }],
        });
        var row = a.Rows.Single(r => r.Id == "R2");
        Assert.Equal(("B", "settings", "major", true), (row.Where, row.Pattern, row.Weight, row.FromReview));
        Assert.Equal(1, a.Rows.Count(r => r.Pattern == "settings"));
        Assert.Equal("R9", Assert.Single(left).Id);
        Assert.Equal(["R4", "R5", "R1", "R2", "R3", "R6"], a.Rows.Select(r => r.Id));   // the missing row's own id is not kept
    }

    [Fact]
    public void A_correction_with_only_a_weight_needs_no_pattern_and_leaves_the_rest_alone()
    {
        var a = Good(Row("A"), Row("B"));
        var left = AssessmentCheck.Merge(a, new()
        {
            Corrections = [new() { Id = "R1", Weight = "minor", Why = "only a log line" }, new() { Where = "B", Ours = "PARTLY", OursNote = "no rejoin" },
                           new() { Id = "R2", Weight = "heavy" }, new() { Id = "R2", Fix = "other" }],
        });
        Assert.Equal(("server-only", "minor", false, ""), (a.Rows[0].Pattern, a.Rows[0].Weight, a.Rows[0].FromReview, a.Rows[0].State));
        Assert.Equal(("partly", "no rejoin", "", "gate"), (a.Rows[1].Ours, a.Rows[1].OursNote, a.Rows[1].Weight, a.Rows[1].Fix));
        Assert.Equal(["heavy", ""], left.Select(c => c.Weight));   // an unknown weight, and a change of text with no pattern
        Assert.Empty(AssessmentCheck.Problems(a));
    }

    [Fact]
    public void An_unknown_weight_or_ours_is_a_problem_and_case_does_not_matter()
    {
        var a = Good(Row("A"), Row("B"), Row("C"));
        (a.Rows[0].Weight, a.Rows[0].Ours) = (" MAJOR ", "Built");
        a.Rows[1].Weight = "Huge";
        a.Rows[2].Ours = "done";
        var problems = AssessmentCheck.Problems(a);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("Does B") && p.Contains("\"Huge\" is not a known weight"));
        Assert.Contains(problems, p => p.Contains("\"done\""));
        TableRows.Tidy(a);
        Assert.Equal(("major", "built"), (a.Rows[0].Weight, a.Rows[0].Ours));

        // null, as a chat may write it, is the default.
        var read = JsonSerializer.Deserialize<MapRow>("""{ "what": "x", "weight": null, "ours": null, "oursNote": null, "suites": null }""", FoundryStore.Json)!;
        var b = Good(Row("A"));
        b.Rows[0] = read; (read.Where, read.Pattern, read.Fix, read.Test) = ("A", "server-only", "f", "t");
        Assert.Empty(AssessmentCheck.Problems(b));
        TableRows.Tidy(b);
        Assert.Equal(("", "", "", 0), (read.Weight, read.Ours, read.OursNote, read.Suites.Count));
    }

    [Fact]
    public void A_remap_keeps_suites_by_id_and_never_reuses_an_old_id()
    {
        var old = Good(Row("A"), Row("B"), Row("C"));
        TableRows.Tidy(old);
        old.Rows[0].Suites = ["bellum/taxes"];
        old.Rows[1].Suites = ["bellum/war"];
        (old.Rows[0].Weight, old.Rows[0].Ours) = ("major", "built");
        old.Rows[2].Suites = ["bellum/gone"];
        _store.Save("M", old);

        _store.KeepPrevious("M");
        Assert.True(File.Exists(_store.PreviousAssessmentPath("M")));
        // The new map: B moved first and kept its id, A kept its id, C is gone, and two rows are new.
        var now = Good(Row("B", "R2"), Row("New1"), Row("A", "R1"), Row("New2"));
        now.Rows[0].Suites = ["bellum/other"];
        now.Rows[2].Weight = "minor";
        File.WriteAllText(_store.AssessmentPath("M"), JsonSerializer.Serialize(now, FoundryStore.Json));

        // Loading it before the request is finished must not hand C's old id to a new row.
        Assert.Equal(["R2", "R4", "R1", "R5"], _store.LoadAssessment("M")!.Rows.Select(r => r.Id));
        var a = _store.TakeRemap("M")!;
        Assert.Equal(["R2", "R4", "R1", "R5"], a.Rows.Select(r => r.Id));
        Assert.Equal(["bellum/other"], a.Rows[0].Suites);                  // the new table's own
        Assert.Equal(["bellum/taxes"], a.Rows[2].Suites);                  // carried over
        Assert.Equal(("minor", ""), (a.Rows[2].Weight, a.Rows[2].Ours));   // weight and ours are the new map's
        Assert.Empty(a.Rows[1].Suites);
        Assert.False(File.Exists(_store.PreviousAssessmentPath("M")));
        Assert.Equal(["bellum/taxes"], _store.LoadAssessment("M")!.Rows[2].Suites);
    }

    [Fact]
    public void A_remap_that_never_finished_does_not_lose_the_suites()
    {
        var old = Good(Row("A"));
        TableRows.Tidy(old);
        old.Rows[0].Suites = ["s"];
        _store.Save("M", old);
        _store.KeepPrevious("M");
        File.WriteAllText(_store.AssessmentPath("M"), JsonSerializer.Serialize(Good(Row("A", "R1")), FoundryStore.Json));   // written, then cancelled
        _store.KeepPrevious("M");
        Assert.Equal(["s"], FoundryStore.Read<Assessment>(_store.PreviousAssessmentPath("M"))!.Rows[0].Suites);
    }

    [Fact]
    public void A_fill_is_applied_by_id()
    {
        var a = Good(Row("A"), Row("B"), Row("C"));
        _store.Save("M", a);
        Assert.Empty(_store.LoadFill("M"));
        File.WriteAllText(_store.FillPath("M"), """
            [ { "id": "R3", "weight": "Major" }, { "id": "r1", "weight": "minor", "ours": "built", "oursNote": "Gate.cs" },
              { "id": "R8", "weight": "minor" }, { "id": "R2", "weight": "lots" }, { "weight": "minor" } ]
            """);
        a = _store.LoadAssessment("M")!;
        var problems = AssessmentCheck.Fill(a, _store.LoadFill("M"));
        Assert.Equal(["minor", "", "major"], a.Rows.Select(r => r.Weight));
        Assert.Equal(("built", "Gate.cs"), (a.Rows[0].Ours, a.Rows[0].OursNote));
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("R8"));
        Assert.Contains(problems, p => p.Contains("lots"));
        Assert.All(a.Rows, r => Assert.Equal(("server-only", false), (r.Pattern, r.FromReview)));
    }

    [Fact]
    public void Board_and_fill_requests_leave_the_mods_step_alone_and_the_others_do_not()
    {
        Assert.True(RequestKind.KeepsStep(RequestKind.Board));
        Assert.True(RequestKind.KeepsStep(RequestKind.Fill));
        Assert.False(RequestKind.KeepsStep(RequestKind.Map));
        Assert.False(RequestKind.KeepsStep(RequestKind.Review));
        Assert.False(RequestKind.KeepsStep(""));     // a record from before kinds were kept was a map or a review
        Assert.False(RequestKind.KeepsStep(null));
    }

    [Fact]
    public void The_map_lists_the_old_ids_only_when_there_is_a_table()
    {
        var mod = new ModStatus { Id = "MyMod" };
        var first = Instructions.Map(_store, mod);
        Assert.DoesNotContain("The table from last time", first);
        Assert.DoesNotContain("`R1`", first);
        Assert.DoesNotContain("The table from last time", Instructions.Map(_store, mod, Good()));

        var a = Good(Row("Tax::Daily"), Row("War::Start"));
        TableRows.Tidy(a);
        var again = Instructions.Map(_store, mod, a);
        Assert.Contains("- `R1`: Tax::Daily", again);
        Assert.Contains("- `R2`: War::Start", again);
        Assert.Contains("its old `id`", again);
        Assert.Contains(_store.PreviousAssessmentPath("MyMod"), again);
        Assert.Contains("## The job", again);
    }

    [Fact]
    public void Every_request_that_sets_a_weight_gives_the_same_rule()
    {
        var mod = new ModStatus { Id = "MyMod" };
        var fill = Instructions.Fill(_store, mod);
        foreach (var text in new[] { Instructions.Map(_store, mod), Instructions.Review(_store, mod, [], []), fill })
        {
            Assert.Contains("`major` when a player loses something, is acted on without being asked, or the server cannot run", text);
            Assert.Contains("`minor` when only a notice, a label or a log is affected; else `normal`", text);
            Assert.Contains("\"weight\"", text);
            Assert.Contains("\"id\"", text);
            Assert.DoesNotContain("our own module", text);
        }
        Assert.Contains(_store.FillPath("MyMod"), fill);
        Assert.Contains(_store.UsagePath("MyMod"), fill);
        Assert.Contains("\"kind\": \"fill\"", fill);
        Assert.Contains("\"rows\": [\"R8\", \"R4\", \"R21\"]", Instructions.Board(_store, mod, 5, "0.1.9"));
    }
}
