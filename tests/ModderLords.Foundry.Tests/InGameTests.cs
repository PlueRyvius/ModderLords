using System.Text.Json.Nodes;
using ModderLords.Core.Testing;

namespace ModderLords.Foundry.Tests;

/// <summary>Rows linked to in-game test suites, and what the harness's results history says of them.</summary>
public sealed class InGameTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    public InGameTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Mod = "RansomMod", Version = "v1.5.9", Coop = "0.1.9";
    private static readonly DateTimeOffset Day = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private static TestPlan Suite(string name, string extra = "") =>
        TestPlan.Parse($$"""{ "api": 2, "name": "{{name}}", "mode": "coop", "description": "Checks {{name}}.", {{extra}} "steps": [ { "id": "game.whoAmI", "side": "client:1" }, { "id": "ransom.offer", "side": "server" }, { "id": "game.whoAmI", "side": "server" } ] }""");

    /// <summary>Two modules that need the mod, one that does not, and a suite elsewhere that asks for it itself.</summary>
    private static IReadOnlyList<TestModule> Modules() =>
    [
        TestModule.Parse("""{ "id": "ransom", "title": "Ransom", "description": "The ransom screens.", "requires": [ { "id": "RansomMod" } ] }""",
            [Suite("offer"), Suite("vote")]),
        TestModule.Parse("""{ "id": "ransom-late", "title": "Ransom, late joiners", "requires": [ "ransommod", "Other" ] }""", [Suite("vote"), Suite("join")]),
        TestModule.Parse("""{ "id": "session", "title": "Session" }""", [Suite("plain"), Suite("with-ransom", "\"requires\": [ \"RansomMod\" ],")]),
    ];

    private static IReadOnlyList<ModSuite> Suites() => InGame.SuitesFor(Mod, Modules());

    private static TestHistoryEntry Entry(string name, string result = TestHistory.Pass, string? mod = Version, string? coop = Coop, int daysAgo = 0,
        bool end = false, bool launch = false, string mode = TestHistory.CoopMode)
    {
        var slash = name.IndexOf('/');
        return new()
        {
            V = 1, Module = name[..slash], Suite = name[(slash + 1)..], Name = name, Result = result, Coop = coop, Mode = mode, At = Day.AddDays(-daysAgo),
            Mods = [new(Mod, mod), new("Other", "1.0")], EndFailed = end, LaunchFailed = launch,
        };
    }

    private static InGame Results(params TestHistoryEntry[] entries) => new(Mod, Version, Suites(), entries);
    private static MapRow Row(string id, params string[] suites) => new() { Id = id, What = "Does " + id, Where = "T::" + id, Pattern = "server-only", Fix = "gate", Test = "run", Suites = [.. suites] };

    [Fact]
    public void The_suites_for_a_mod_come_from_the_test_modules_that_need_it()
    {
        Assert.Equal(["ransom/offer", "ransom/vote", "ransom-late/vote", "ransom-late/join", "session/with-ransom"], Suites().Select(s => s.Name));
        var offer = Suites()[0];
        Assert.Equal(("Ransom", "Checks offer.", "game.whoAmI, ransom.offer", "The ransom screens."), (offer.ModuleTitle, offer.Description, offer.Steps, offer.ModuleDescription));
        Assert.Equal(5, InGame.SuitesFor("ransommod", Modules()).Count);      // the id's case does not matter
        Assert.Empty(InGame.SuitesFor("NoSuchMod", Modules()));
        Assert.Empty(InGame.SuitesFor("", Modules()));
    }

    [Fact]
    public void The_built_in_modules_give_Bellum_its_suites_and_another_mod_none()
    {
        var bellum = InGame.SuitesFor("BellumCivile");
        Assert.NotEmpty(bellum);
        Assert.All(bellum, s => Assert.Equal("bellum", s.Module));
        Assert.Contains(bellum, s => s.Name == "bellum/coop");
        Assert.All(bellum, s => Assert.Contains(s.Name, TestSuites.Names()));   // the names are the harness's own
        Assert.Empty(InGame.SuitesFor("A.Mod.Nobody.Tests"));
    }

    [Fact]
    public void A_name_is_a_suite_when_it_is_qualified_or_the_only_one_of_that_name()
    {
        var suites = Suites();
        Assert.Equal("ransom/vote", InGame.Resolve("ransom/vote", suites).Suite?.Name);
        Assert.Equal("ransom-late/vote", InGame.Resolve(" Ransom-Late/Vote ", suites).Suite?.Name);
        Assert.Equal("ransom/offer", InGame.Resolve("offer", suites).Suite?.Name);          // bare and unique
        var twice = InGame.Resolve("vote", suites);                                          // bare and in two modules
        Assert.Null(twice.Suite);
        Assert.Contains("module/suite", twice.Problem);
        Assert.Null(InGame.Resolve("ransom/gone", suites).Suite);
        Assert.Null(InGame.Resolve("gone", suites).Suite);
        Assert.Null(InGame.Resolve("session/plain", suites).Suite);                          // a suite, but not one for this mod
        Assert.Null(InGame.Resolve("", suites).Suite);
    }

    [Fact]
    public void A_row_passed_in_game_only_when_every_linked_suite_passed_on_these_versions()
    {
        var results = Results(Entry("ransom/offer"), Entry("ransom/vote"), Entry("ransom-late/join", TestHistory.Fail));

        Assert.Equal(RowTest.NoSuite, results.Row(Row("R1")).State);
        Assert.Equal("No suite linked", results.Row(Row("R1")).Text);

        var passed = results.Row(Row("R2", "ransom/offer"));
        Assert.Equal((RowTest.Passed, "Passed in game on 27 Dec 2026"), (passed.State, passed.Text));
        Assert.Equal(RowTest.Passed, results.Row(Row("R3", "ransom/offer", "ransom/vote", "offer")).State);

        var notRun = results.Row(Row("R4", "ransom-late/vote"));
        Assert.Equal((RowTest.NotRun, "ransom-late/vote: Not run yet"), (notRun.State, notRun.Text));

        var failed = results.Row(Row("R5", "ransom/offer", "ransom-late/join"));     // one of two failed
        Assert.Equal((RowTest.Failed, "ransom-late/join: Failed on 27 Dec 2026"), (failed.State, failed.Text));
        Assert.Equal(2, failed.Suites.Count);
    }

    [Fact]
    public void A_linked_name_that_is_no_suite_is_shown_and_never_dropped()
    {
        var results = Results(Entry("ransom/offer"));
        var row = results.Row(Row("R1", "ransom/offer", "ransom/gone", "vote"));
        Assert.Equal(RowTest.Unknown, row.State);
        Assert.Equal("ransom/gone: No such suite for this mod now", row.Text);
        Assert.Equal(["ransom/offer", "ransom/gone", "vote"], row.Suites.Select(s => s.Written));
        Assert.Equal([SuiteState.Passed, SuiteState.Unknown, SuiteState.Unknown], row.Suites.Select(s => s.State));
        Assert.Equal("Unknown suite", row.Short);
    }

    [Fact]
    public void A_pass_does_not_count_with_a_failed_launch_or_on_other_versions()
    {
        static (SuiteState, string) Of(InGame results) { var s = results.Suite("ransom/offer"); return (s.State, s.Text); }

        Assert.Equal((SuiteState.Failed, "Its steps passed on 27 Dec 2026, but the run's closing check failed"), Of(Results(Entry("ransom/offer", end: true))));
        Assert.Equal((SuiteState.Failed, "Its steps passed on 27 Dec 2026, but the launch failed"), Of(Results(Entry("ransom/offer", launch: true))));
        Assert.Equal((SuiteState.OtherVersion, "Passed on 27 Dec 2026, but on mod version v1.5.8; this is v1.5.9"), Of(Results(Entry("ransom/offer", mod: "v1.5.8"))));
        Assert.Equal((SuiteState.OtherVersion, "Passed on 27 Dec 2026, but the run recorded no version for this mod"), Of(Results(Entry("ransom/offer", mod: null))));
        // An older Coop: another suite ran on 0.1.9, so that is the current one.
        Assert.Equal((SuiteState.OtherVersion, "Passed on 27 Dec 2026, but on Coop 0.1.8; current is 0.1.9"), Of(Results(Entry("ransom/offer", coop: "0.1.8"), Entry("ransom/vote"))));
        Assert.Equal((SuiteState.OtherVersion, "Passed on 27 Dec 2026, but in single player, not in Coop"),
            Of(Results(Entry("ransom/offer", coop: null, mode: TestHistory.SinglePlayerMode), Entry("ransom/vote"))));
        // The mod has no version in status.json: nothing can be said to be on it.
        var unversioned = new InGame(Mod, "", Suites(), [Entry("ransom/offer")]);
        Assert.Equal((SuiteState.OtherVersion, "Passed on 27 Dec 2026, but the mod has no version in status.json to compare"), Of(unversioned));
        Assert.Equal(RowTest.OtherVersion, unversioned.Row(Row("R1", "ransom/offer")).State);
        // The same version written two ways is the same version.
        Assert.Equal(SuiteState.Passed, Results(Entry("ransom/offer", mod: "1.5.9.0", coop: "v0.1.9")).Suite("ransom/offer").State);
    }

    [Fact]
    public void Only_a_suites_latest_result_counts_and_a_skip_is_not_a_result()
    {
        // Passed a week ago, failed today.
        Assert.Equal(SuiteState.Failed, Results(Entry("ransom/offer", daysAgo: 7), Entry("ransom/offer", TestHistory.Fail)).Suite("ransom/offer").State);
        // Failed a week ago, passed today.
        Assert.Equal(SuiteState.Passed, Results(Entry("ransom/offer", TestHistory.Fail, daysAgo: 7), Entry("ransom/offer")).Suite("ransom/offer").State);
        // A later skip leaves the pass standing; a skip alone is not a run.
        Assert.Equal(SuiteState.Passed, Results(Entry("ransom/offer", daysAgo: 7), Entry("ransom/offer", TestHistory.Skipped)).Suite("ransom/offer").State);
        var skipped = Results(Entry("ransom/offer", TestHistory.Skipped)).Suite("ransom/offer");
        Assert.Equal((SuiteState.NotRun, "Not run yet (skipped on 27 Dec 2026)"), (skipped.State, skipped.Text));
    }

    [Fact]
    public void The_current_Coop_is_the_newest_one_in_the_history()
    {
        Assert.Equal("", InGame.CurrentCoop([]));
        Assert.Equal("", InGame.CurrentCoop([Entry("ransom/offer", coop: null)]));
        // The highest version, though an older one ran later (a second PC not yet updated).
        Assert.Equal("0.1.10", InGame.CurrentCoop([Entry("ransom/offer", coop: "0.1.10", daysAgo: 5), Entry("ransom/vote", coop: "0.1.9"), Entry("ransom-late/join", coop: null)]));
        // One that is not a version: the latest run's.
        Assert.Equal("nightly-b", InGame.CurrentCoop([Entry("ransom/offer", coop: "0.1.10", daysAgo: 5), Entry("ransom/vote", coop: "nightly-b", daysAgo: 1), Entry("ransom-late/join", coop: "nightly-a", daysAgo: 2)]));
        // It is taken from every result, another mod's too.
        var other = Entry("ransom/vote", coop: "0.2.0") with { Module = "aging", Suite = "x", Name = "aging/x", Mods = [] };
        Assert.Equal("0.2.0", Results(Entry("ransom/offer"), other).Coop);
        Assert.Equal(2, Results(Entry("ransom/offer"), other).Entries);
    }

    [Fact]
    public void A_feature_counts_its_rows_that_passed_and_is_offered_as_working_when_all_did()
    {
        var results = Results(Entry("ransom/offer"), Entry("ransom/vote", TestHistory.Fail));
        var safe = Row("R4", "ransom/offer");
        safe.Pattern = "safe";
        List<MapRow> rows = [Row("R1", "ransom/offer"), Row("R2", "ransom/vote"), Row("R3"), safe, Row("R5", "offer")];

        var mixed = new Feature { Label = "Mixed", Rows = ["R1", "R2", "R3", "R4", "R9"], State = Feature.InProgress };
        Assert.Equal((1, 3), mixed.Tested(rows, results));       // the safe row and the row the table lost are not counted
        Assert.False(mixed.OfferWorking(rows, results));

        var done = new Feature { Label = "Done", Rows = ["R1", "R5", "R4"], State = Feature.InProgress };
        Assert.Equal((2, 2), done.Tested(rows, results));
        Assert.True(done.OfferWorking(rows, results));
        Assert.Equal(Feature.InProgress, done.State);            // an offer: nothing sets the state but the maintainer
        done.State = Feature.Working;
        Assert.False(done.OfferWorking(rows, results));          // already Working

        Assert.False(new Feature { Label = "Only safe", Rows = ["R4"] }.OfferWorking(rows, results));   // nothing that needs work
        Assert.Equal((2, 4), results.Count(rows));               // R1 and R5 of the four that need work
        Assert.True(InGame.AnyLinked(rows));
        Assert.False(InGame.AnyLinked([Row("R1"), Row("R2", " ")]));
        Assert.False(InGame.AnyLinked(null));
    }

    private const string Table = """
        {
          // a table as a later Foundry might write it
          "summary": "s", "size": "small", "futureField": { "kept": [1, 2, 3] },
          "rows": [
            { "id": "R1", "what": "One", "pattern": "server-only", "where": "T::A", "weight": "major", "ours": "built", "mystery": "stays", "suites": ["old/one"] },
            { "id": "R2", "what": "Two", "pattern": "server-only", "where": "T::B", "weight": "minor" },
            { "id": "R3", "what": "Three", "pattern": "safe", "where": "T::C", "suites": ["ransom/vote"] }
          ],
          "lastId": 3
        }
        """;

    private string WriteTable()
    {
        Directory.CreateDirectory(_store.ModDir("M"));
        File.WriteAllText(_store.AssessmentPath("M"), Table);
        return _store.AssessmentPath("M");
    }

    private static Dictionary<string, IReadOnlyList<string>> For(string id, params string[] suites) => new() { [id] = suites };

    [Fact]
    public void Saving_one_rows_suites_changes_nothing_else_in_the_file()
    {
        var path = WriteTable();
        var before = JsonNode.Parse(Table, null, new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip })!;
        var stamp = TableFile.Stamp(path);

        var (outcome, after) = TableFile.SetSuites(path, For("r2", "ransom/offer", "ransom/vote"), stamp);

        Assert.Equal(TableFile.Outcome.Saved, outcome);
        Assert.Equal(TableFile.Stamp(path), after);
        Assert.NotEqual(stamp, after);
        var now = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(["ransom/offer", "ransom/vote"], now["rows"]![1]!["suites"]!.AsArray().Select(n => n!.GetValue<string>()));
        // Take the one change back out, and the file means exactly what it did: unknown fields included.
        now["rows"]![1]!.AsObject().Remove("suites");
        Assert.True(JsonNode.DeepEquals(before, now));
        Assert.Equal("stays", now["rows"]![0]!["mystery"]!.GetValue<string>());
        Assert.Equal(3, now["futureField"]!["kept"]!.AsArray().Count);
        // The app reads it back as usual.
        var table = _store.LoadAssessment("M")!;
        Assert.Equal(["ransom/offer", "ransom/vote"], table.Rows[1].Suites);
        Assert.Equal(["old/one"], table.Rows[0].Suites);
        Assert.Equal(("major", "built"), (table.Rows[0].Weight, table.Rows[0].Ours));

        // A second save with the new stamp replaces the list; an empty one clears it.
        Assert.Equal(TableFile.Outcome.Saved, TableFile.SetSuites(path, For("R2"), after).Outcome);
        Assert.Empty(JsonNode.Parse(File.ReadAllText(path))!["rows"]![1]!["suites"]!.AsArray());
    }

    [Fact]
    public void Nothing_is_written_when_the_file_changed_since_it_was_read()
    {
        var path = WriteTable();
        var stamp = TableFile.Stamp(path);
        var changed = Table.Replace("\"One\"", "\"One, edited elsewhere\"");
        File.WriteAllText(path, changed);

        var (outcome, now) = TableFile.SetSuites(path, For("R2", "ransom/offer"), stamp);

        Assert.Equal(TableFile.Outcome.FileChanged, outcome);
        Assert.Equal(changed, File.ReadAllText(path));
        Assert.Equal(TableFile.Stamp(path), now);
        // A row the file does not have: nothing is written either, not even for the rows it does have.
        Assert.Equal(TableFile.Outcome.NoSuchRow, TableFile.SetSuites(path, new Dictionary<string, IReadOnlyList<string>> { ["R2"] = ["ransom/offer"], ["R99"] = ["ransom/offer"] }, now).Outcome);
        Assert.Equal(changed, File.ReadAllText(path));
        // A file that has gone since it was read is a changed file.
        File.Delete(path);
        Assert.Equal(TableFile.Outcome.FileChanged, TableFile.SetSuites(path, For("R2", "ransom/offer"), now).Outcome);
        Assert.False(File.Exists(path));
        Assert.Null(TableFile.Stamp(path));
    }

    [Fact]
    public void A_tests_file_sets_only_the_suites_of_the_rows_it_names()
    {
        var path = WriteTable();
        var table = _store.LoadAssessment("M")!;
        File.WriteAllText(_store.TestsPath("M"), """
            { "rows": [ { "id": "R2", "suites": ["ransom/offer", "offer", "ransom/gone", "vote"] },
                        { "id": "R77", "suites": ["ransom/offer"] },
                        { "id": "R3", "suites": ["nothing/real"] },
                        { "id": "R1", "suites": [] } ],
              "none": ["R1", "R88"] }
            """);

        var plan = InGame.Plan(table, _store.LoadTests("M"), Suites());

        // R2 gets the one suite that is real (named twice, once bare); "ransom/gone" and the bare "vote", which two
        // modules have, are left out. R77 is no row. R3 and R1 are named with no usable suite, so they keep theirs.
        Assert.Equal(["R2"], plan.Changes.Keys);
        Assert.Equal(["ransom/offer"], plan.Changes["R2"]);
        Assert.Equal((1, 3, 2, 1), (plan.UnknownRows, plan.UnknownSuites, plan.LeftAlone, plan.None));

        Assert.Equal(TableFile.Outcome.Saved, TableFile.SetSuites(path, plan.Changes).Outcome);
        var now = _store.LoadAssessment("M")!;
        Assert.Equal(["ransom/offer"], now.Rows[1].Suites);
        Assert.Equal(["old/one"], now.Rows[0].Suites);              // linked by hand, not replaced
        Assert.Equal(["ransom/vote"], now.Rows[2].Suites);
        Assert.Equal(("major", "built", "minor"), (now.Rows[0].Weight, now.Rows[0].Ours, now.Rows[1].Weight));
        Assert.Contains("\"mystery\": \"stays\"", File.ReadAllText(path));

        // No file, or an empty one, changes nothing.
        Assert.Empty(InGame.Plan(table, null, Suites()).Changes);
        Assert.Empty(InGame.Plan(table, new TestLinks(), Suites()).Changes);
    }

    [Fact]
    public void The_tests_request_gives_the_chat_the_suites_and_keeps_the_mods_step()
    {
        var mod = new ModStatus { Id = Mod, Name = "Ransom Mod", Version = Version };
        var text = Instructions.Tests(_store, mod, Suites());

        Assert.Contains(_store.AssessmentPath(Mod), text);
        Assert.Contains(_store.TestsPath(Mod), text);
        Assert.Contains("\"none\"", text);
        Assert.Contains("### `ransom`: Ransom", text);
        Assert.Contains("The ransom screens.", text);
        Assert.Contains("- `ransom-late/join`: Checks join. Steps: game.whoAmI, ransom.offer.", text);
        Assert.Contains("- `session/with-ransom`", text);

        Assert.DoesNotContain("session/plain", text);
        Assert.Contains("only the user marks a feature as working", text);
        // The same ending as every request: the session id for the usage count, and the done file.
        Assert.Contains("CLAUDE_CODE_SESSION_ID", text);
        Assert.Contains(Path.Combine(_store.Root, "requests", "done", "{REQUEST}.json"), text);

        Assert.True(RequestKind.KeepsStep(RequestKind.Tests));
        Assert.Equal("Test links", UsageLog.KindName(RequestKind.Tests));
        Assert.EndsWith("tests.json", _store.TestsPath(Mod));
    }

    [Fact]
    public void The_history_folder_is_the_harness_variable_then_the_setting_then_the_default()
    {
        static Func<string, string?> Env(string? value) => name => name == TestHistory.FolderVariable ? value : null;
        Assert.Equal(@"X:\share", InGame.Folder(@"D:\mine", Env(@" X:\share ")));
        Assert.Equal(@"D:\mine", InGame.Folder(@" D:\mine ", Env(null)));
        Assert.Equal(@"D:\mine", InGame.Folder(@"D:\mine", Env("  ")));
        Assert.Equal(InGame.DefaultFolder, InGame.Folder("", Env(null)));
        Assert.Equal(InGame.DefaultFolder, InGame.Folder(null, Env(null)));
        Assert.EndsWith(Path.Combine("ModderLords", "tests"), InGame.DefaultFolder);
        Assert.Equal("", new FoundrySettings().TestHistoryDir);
    }

    [Fact]
    public void Results_are_read_from_the_harness_history_file()
    {
        var folder = Path.Combine(_dir, "history");
        Assert.Null(TestHistory.Append(folder, [Entry("ransom/offer", TestHistory.Fail, daysAgo: 3), Entry("ransom/offer"), Entry("ransom/vote", end: true)]));
        File.AppendAllText(Path.Combine(folder, TestHistory.FileName), "not a line\n");

        var results = InGame.For(new ModStatus { Id = Mod, Version = Version }, TestHistory.Read(folder), Modules());

        Assert.Equal((3, Coop), (results.Entries, results.Coop));
        Assert.Equal(RowTest.Passed, results.Row(Row("R1", "ransom/offer")).State);
        Assert.Equal(RowTest.Failed, results.Row(Row("R2", "ransom/vote")).State);
        Assert.Equal(RowTest.NotRun, results.Row(Row("R3", "ransom-late/join")).State);
        // No history at all: every linked row is simply not run.
        Assert.Equal(RowTest.NotRun, InGame.For(new ModStatus { Id = Mod, Version = Version }, TestHistory.Read(Path.Combine(_dir, "none")), Modules()).Row(Row("R1", "ransom/offer")).State);
    }
}
