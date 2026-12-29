using ModderLords.Coop.Testing;
using ModderLords.Core.Testing;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>The results history: one line per suite and launch, appended to a file that is never pruned.</summary>
public sealed class TestHistoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("modderlords-history").FullName;
    private static readonly DateTimeOffset Started = new(2026, 12, 28, 6, 0, 0, TimeSpan.FromHours(1));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static TestPlan Suite(string module, string name, params ModRequirement[] requires) =>
        TestPlan.Parse("{ \"api\": 2, \"name\": \"" + name + "\", \"mode\": \"coop\", \"steps\": [ { \"id\": \"a\", \"side\": \"server\" } ] }")
            with { Module = module, Requires = requires };

    private static TestReport Report(string runId, params (string Suite, StepOutcome Outcome)[] steps) => new()
    {
        Suite = "selected", RunId = runId, Started = Started, Duration = TimeSpan.FromSeconds(90),
        Steps = steps.Select((s, i) => new StepReport { Index = i + 1, Step = "a", Side = "server", Suite = s.Suite, Outcome = s.Outcome }).ToList(),
        Versions = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["client:1"] = new Dictionary<string, string> { ["game"] = "v1.5.6", ["coop"] = "v0.1.8", ["modderlords"] = "0.1.62" },
            ["server"] = new Dictionary<string, string> { ["game"] = "v1.5.7", ["coop"] = "v0.1.9", ["modderlords"] = "0.1.63" },
        },
    };

    private static readonly Dictionary<string, string?> Mods = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Retinues"] = "v2.0.1", ["NoVersion"] = null,
    };

    private static IReadOnlyList<TestHistoryEntry> Entries(TestReport report, IReadOnlyList<TestPlan> suites, int exit = 0, bool singlePlayer = false) =>
        TestHistory.Entries(report, suites, Mods, singlePlayer, exit, "PC-ONE");

    [Fact]
    public void A_launch_writes_one_line_per_suite_named_with_its_module()
    {
        // takeover-check is in two modules: the report's steps name it bare, the history does not.
        var entries = Entries(Report("20261228-060000-selected-ab12", ("core", StepOutcome.Pass), ("takeover-check", StepOutcome.Fail), ("end", StepOutcome.Pass)),
            [Suite("core", "core"), Suite("session", "takeover-check")]);
        Assert.Equal(["core/core", "session/takeover-check"], entries.Select(e => e.Name));
        Assert.Equal([TestHistory.Pass, TestHistory.Fail], entries.Select(e => e.Result));
        var other = Entries(Report("20261228-070000-selected-cd34", ("takeover-check", StepOutcome.Pass), ("end", StepOutcome.Pass)), [Suite("retinues", "takeover-check")]);
        Assert.Equal("retinues/takeover-check", other[0].Name);

        Assert.Null(TestHistory.Append(_root, entries));
        Assert.Null(TestHistory.Append(_root, other));
        var latest = TestHistory.Latest(TestHistory.Read(_root));
        Assert.Equal(TestHistory.Fail, latest["session/takeover-check"].Result);
        Assert.Equal(TestHistory.Pass, latest["retinues/takeover-check"].Result);

        var entry = entries[1];
        Assert.Equal(1, entry.V);
        Assert.Equal("20261228-060000-selected-ab12", entry.Run);
        Assert.Equal(("session", "takeover-check"), (entry.Module, entry.Suite));
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 5, 1, 30, TimeSpan.Zero), entry.At);   // when the launch ended, UTC
        // The server's versions, not a player's game that is out of date.
        Assert.Equal(("v1.5.7", "v0.1.9", "0.1.63"), (entry.Game, entry.Coop, entry.ModderLords));
        Assert.Equal((TestHistory.CoopMode, "PC-ONE"), (entry.Mode, entry.Pc));
        Assert.False(entry.EndFailed);
        Assert.False(entry.LaunchFailed);
    }

    [Fact]
    public void A_line_is_one_line_of_JSON_with_the_documented_names()
    {
        var entry = Entries(Report("r1", ("a", StepOutcome.Pass), ("end", StepOutcome.Pass)), [Suite("m", "a", new ModRequirement("Retinues", ">=2.0"))])[0];
        Assert.Equal(
            "{\"v\":1,\"run\":\"r1\",\"at\":\"2026-12-28T05:01:30Z\",\"module\":\"m\",\"suite\":\"a\",\"name\":\"m/a\",\"result\":\"pass\"," +
            "\"game\":\"v1.5.7\",\"coop\":\"v0.1.9\",\"modderlords\":\"0.1.63\",\"mode\":\"coop\",\"pc\":\"PC-ONE\"," +
            "\"mods\":[{\"id\":\"Retinues\",\"version\":\"v2.0.1\"}],\"endFailed\":false,\"launchFailed\":false}",
            TestHistory.Line(entry));
        Assert.Equal(entry with { Mods = [] }, TestHistory.Parse(TestHistory.Line(entry))! with { Mods = [] });
    }

    [Fact]
    public void Each_required_mod_is_listed_with_the_version_that_ran_or_none()
    {
        var suite = Suite("m", "a", new ModRequirement("Retinues", ">=2.0"), new ModRequirement("NoVersion"), new ModRequirement("NotInTheProfile"));
        var entry = Entries(Report("r1", ("a", StepOutcome.Pass)), [suite])[0];
        Assert.Equal([new("Retinues", "v2.0.1"), new("NoVersion", null), new("NotInTheProfile", null)], entry.Mods);
        Assert.Contains("{\"id\":\"NoVersion\",\"version\":null}", TestHistory.Line(entry));
        Assert.Null(TestHistory.Append(_root, [entry]));
        Assert.Equal(entry.Mods, TestHistory.Read(_root)[0].Mods);
        // A suite that requires nothing lists nothing.
        Assert.Empty(Entries(Report("r1", ("a", StepOutcome.Pass)), [Suite("m", "a")])[0].Mods);
    }

    [Fact]
    public void A_failed_end_check_marks_every_line_of_the_launch_and_changes_no_result()
    {
        IReadOnlyList<TestPlan> suites = [Suite("m", "a"), Suite("m", "b")];
        var failed = Entries(Report("r1", ("a", StepOutcome.Pass), ("b", StepOutcome.Fail), ("end", StepOutcome.Pass), ("end", StepOutcome.Fail)), suites, exit: 1);
        Assert.Equal(["m/a", "m/b"], failed.Select(e => e.Name));   // the end check gets no line of its own
        Assert.Equal([TestHistory.Pass, TestHistory.Fail], failed.Select(e => e.Result));
        Assert.All(failed, e => Assert.True(e.EndFailed));
        Assert.All(failed, e => Assert.False(e.Passed));
        Assert.All(failed, e => Assert.False(e.LaunchFailed));   // the end check explains the exit code

        // A side that stopped answering at the end check did not pass it either.
        Assert.True(Entries(Report("r2", ("a", StepOutcome.Pass), ("end", StepOutcome.NoResult)), suites, exit: 1)[0].EndFailed);
        // A check that never ran (the run stopped earlier) did not fail; the suite that stopped the run says so.
        var crashed = Entries(Report("r3", ("a", StepOutcome.Pass), ("b", StepOutcome.NoResult), ("end", StepOutcome.Skipped)), suites, exit: 1);
        Assert.Equal([false, false], crashed.Select(e => e.EndFailed));
        Assert.Equal([TestHistory.Pass, TestHistory.Fail], crashed.Select(e => e.Result));

        var passed = Entries(Report("r4", ("a", StepOutcome.Pass), ("b", StepOutcome.KnownFail), ("end", StepOutcome.Pass)), suites);
        Assert.All(passed, e => Assert.True(e.Passed));
    }

    [Fact]
    public void A_launch_that_failed_outside_its_suites_is_marked()
    {
        IReadOnlyList<TestPlan> suites = [Suite("m", "a")];
        // Coop's smoke report failed after every step passed (the game crashed afterwards, or Coop logged a fatal error).
        var smoke = Entries(Report("r1", ("a", StepOutcome.Pass), ("end", StepOutcome.Pass)), suites, exit: 1)[0];
        Assert.Equal((TestHistory.Pass, true, false), (smoke.Result, smoke.LaunchFailed, smoke.Passed));
        // The launcher's own check, which belongs to no suite (harness.newPlayer).
        var launcher = Entries(Report("r2", ("a", StepOutcome.Pass), ("end", StepOutcome.Pass), ("", StepOutcome.Fail)), suites, exit: 1)[0];
        Assert.Equal((TestHistory.Pass, true), (launcher.Result, launcher.LaunchFailed));
    }

    [Fact]
    public void A_suite_that_did_not_run_to_an_answer_is_skipped_and_never_replaces_a_result()
    {
        IReadOnlyList<TestPlan> suites = [Suite("m", "a"), Suite("m", "b"), Suite("m", "c")];
        // a gave no result, so b's steps were skipped; c has no step in the report at all.
        var entries = Entries(Report("r2", ("a", StepOutcome.Pass), ("a", StepOutcome.NoResult), ("b", StepOutcome.Skipped)), suites, exit: 1);
        Assert.Equal([TestHistory.Fail, TestHistory.Skipped, TestHistory.Skipped], entries.Select(e => e.Result));
        // Cancelled part way through, with nothing failed.
        Assert.Equal(TestHistory.Skipped, Entries(Report("r3", ("a", StepOutcome.Pass), ("a", StepOutcome.Skipped)), [suites[0]], exit: 1)[0].Result);
        // A failure skips the rest of its own suite: that is a failure.
        Assert.Equal(TestHistory.Fail, Entries(Report("r4", ("a", StepOutcome.Fail), ("a", StepOutcome.Skipped)), [suites[0]], exit: 1)[0].Result);
        Assert.Equal(TestHistory.Fail, Entries(Report("r5", ("a", StepOutcome.UnexpectedPass)), [suites[0]], exit: 1)[0].Result);

        var earlier = Entries(Report("r1", ("b", StepOutcome.Pass)), [suites[1]]) [0] with { At = Started.AddDays(-1) };
        var latest = TestHistory.Latest([earlier, .. entries]);
        Assert.Equal(("r1", TestHistory.Pass), (latest["m/b"].Run, latest["m/b"].Result));
        Assert.Equal(TestHistory.Skipped, latest["m/c"].Result);   // never had a result
    }

    [Fact]
    public void A_suite_run_as_it_is_gets_one_line_from_all_its_steps()
    {
        // An API v1 suite's steps carry no suite name, and there is no end check.
        var v1 = Suite("stash", "stash");
        var passed = Entries(Report("r1", ("", StepOutcome.Pass), ("", StepOutcome.Pass)), [v1])[0];
        Assert.Equal(("stash/stash", TestHistory.Pass, false, false), (passed.Name, passed.Result, passed.EndFailed, passed.LaunchFailed));
        Assert.Equal(TestHistory.Fail, Entries(Report("r2", ("", StepOutcome.Pass), ("", StepOutcome.Fail), ("", StepOutcome.Skipped)), [v1], exit: 1)[0].Result);
        // A suite file that names no module.
        Assert.Equal("mine", Entries(Report("r3", ("", StepOutcome.Pass)), [Suite("", "mine")])[0].Name);
    }

    [Fact]
    public void Single_player_has_no_Coop_version_and_reads_the_games_own()
    {
        var report = Report("r1", ("a", StepOutcome.Pass)) with
        {
            Versions = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["game"] = new Dictionary<string, string> { ["game"] = "v1.5.7", ["coop"] = "", ["modderlords"] = "0.1.63" },
            },
        };
        var entry = Entries(report, [Suite("m", "a")], singlePlayer: true)[0];
        Assert.Equal((TestHistory.SinglePlayerMode, "v1.5.7", null, "0.1.63"), (entry.Mode, entry.Game, entry.Coop, entry.ModderLords));
        Assert.Contains("\"coop\":null", TestHistory.Line(entry));
        // No side ever said hello: the versions are unknown, and the line is still written.
        var none = Entries(report with { Versions = new Dictionary<string, IReadOnlyDictionary<string, string>>() }, [Suite("m", "a")], singlePlayer: true)[0];
        Assert.Null(none.Game);
    }

    [Fact]
    public void Runs_append_and_the_latest_entry_of_each_suite_is_found()
    {
        IReadOnlyList<TestPlan> suites = [Suite("m", "a"), Suite("m", "b")];
        var first = Entries(Report("r1", ("a", StepOutcome.Fail), ("b", StepOutcome.Pass)), suites, exit: 1);
        var second = Entries(Report("r2", ("a", StepOutcome.Pass)) with { Started = Started.AddHours(2) }, [suites[0]]);
        Assert.Null(TestHistory.Append(_root, first));
        Assert.Null(TestHistory.Append(_root, second));
        Assert.Null(TestHistory.Append(_root, []));   // nothing to add writes nothing

        var lines = File.ReadAllLines(Path.Combine(_root, TestHistory.FileName));
        Assert.Equal(3, lines.Length);
        Assert.All(lines, line => Assert.StartsWith("{\"v\":1,", line));
        var read = TestHistory.Read(_root);
        Assert.Equal(["r1", "r1", "r2"], read.Select(e => e.Run));

        var latest = TestHistory.Latest(read);
        Assert.Equal(2, latest.Count);
        Assert.Equal(("r2", TestHistory.Pass), (latest["m/a"].Run, latest["m/a"].Result));
        Assert.Equal("r1", latest["M/B"].Run);   // names compare without case, as mod ids do
        // Whatever order the lines are in (two PCs' files joined by hand), the newest time wins; a tie goes to the later line.
        Assert.Equal("r2", TestHistory.Latest(read.Reverse())["m/a"].Run);
        Assert.Equal("again", TestHistory.Latest([.. read, read[2] with { Run = "again", Result = TestHistory.Fail }])["m/a"].Run);
    }

    [Fact]
    public void Reading_leaves_out_lines_that_are_not_whole_entries()
    {
        var good = Entries(Report("r1", ("a", StepOutcome.Pass)), [Suite("m", "a")])[0];
        var line = TestHistory.Line(good);
        File.WriteAllLines(Path.Combine(_root, TestHistory.FileName),
        [
            line,
            "",
            "not json",
            line[..(line.Length / 2)],                                // half written
            line.Replace("\"v\":1", "\"v\":2"),                        // a later format
            line.Replace("\"v\":1,", ""),                              // no format
            line.Replace("\"result\":\"pass\"", "\"result\":\"maybe\""),
            line.Replace("\"suite\":\"a\"", "\"suite\":\"\""),
            line.Replace("\"at\":\"2026-12-28T05:01:30Z\"", "\"at\":\"yesterday\""),
            "[1,2]",
            "null",
            line.Replace("\"endFailed\":false", "\"endFailed\":true,\"later\":{\"field\":1}").Replace("\"name\":\"m/a\"", "\"name\":\"spelt/otherwise\"").Replace("\"mods\":[]", "\"mods\":null"),
        ]);
        var read = TestHistory.Read(_root);
        Assert.Equal(2, read.Count);
        Assert.Equal(good with { Mods = [] }, read[0] with { Mods = [] });
        // Fields this build does not know are passed over, and the name is made from the module and suite.
        Assert.Equal(("m/a", true), (read[1].Name, read[1].EndFailed));
        Assert.Empty(read[1].Mods);

        // A writer died part way through a line: the next writer's lines start on their own, and only that line is lost.
        File.AppendAllText(Path.Combine(_root, TestHistory.FileName), line[..(line.Length / 2)]);
        Assert.Null(TestHistory.Append(_root, [good with { Run = "after" }]));
        Assert.Equal(["r1", "r1", "after"], TestHistory.Read(_root).Select(e => e.Run));

        Assert.Empty(TestHistory.Read(Path.Combine(_root, "missing")));
        Assert.Empty(TestHistory.Read("\0not a folder"));
    }

    [Fact]
    public void The_folder_is_the_option_else_the_variable_else_the_tests_folder()
    {
        var tests = Path.Combine(_root, "tests");
        Assert.Equal(tests, TestHistory.Folder(null, tests, _ => null));
        Assert.Equal(tests, TestHistory.Folder(" ", tests, _ => ""));
        Assert.Equal(@"\\nas\share\tests", TestHistory.Folder(null, tests, name => name == TestHistory.FolderVariable ? @"\\nas\share\tests" : null));
        Assert.Equal(@"D:\picked", TestHistory.Folder(@"D:\picked", tests, _ => @"\\nas\share\tests"));
    }

    [Fact]
    public void A_run_writes_to_the_folder_its_options_name_and_says_so()
    {
        var shared = Path.Combine(_root, "share", "history");   // made when missing
        var said = new List<string>();
        InGameTestRun.RecordHistory(new InGameTestOptions { ProfileName = "p", HistoryDir = shared },
            Report("r1", ("a", StepOutcome.Pass), ("end", StepOutcome.Pass)), [Suite("m", "a", new ModRequirement("Retinues"))], Mods,
            singlePlayer: false, launchExitCode: 0, said.Add, testsFolder: Path.Combine(_root, "tests"));
        var entry = Assert.Single(TestHistory.Read(shared));
        Assert.Equal(("m/a", Environment.MachineName, "v2.0.1"), (entry.Name, entry.Pc, entry.Mods[0].Version));
        Assert.False(Directory.Exists(Path.Combine(_root, "tests")));
        Assert.Contains(said, line => line.Contains("results history: 1 suite(s) added to " + Path.Combine(shared, TestHistory.FileName)));
    }

    [Fact]
    public void A_history_that_cannot_be_written_is_said_and_fails_nothing()
    {
        IReadOnlyList<TestHistoryEntry> entries = Entries(Report("r1", ("a", StepOutcome.Pass)), [Suite("m", "a")]);
        // The folder's name is taken by a file.
        var blocked = Path.Combine(_root, "blocked");
        File.WriteAllText(blocked, "");
        Assert.Contains("was not written", TestHistory.Append(blocked, entries));
        Assert.Contains("was not written", TestHistory.Append("\0not a folder", entries));

        // Held by another writer for longer than the retries wait.
        Assert.Null(TestHistory.Append(_root, entries));
        using (new FileStream(Path.Combine(_root, TestHistory.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Contains("was not written", TestHistory.Append(_root, entries, attempts: 2, wait: TimeSpan.FromMilliseconds(10)));
        Assert.Single(TestHistory.Read(_root));

        // The run's own call says it and returns; the mods being unreadable does not stop it either.
        var said = new List<string>();
        InGameTestRun.RecordHistory(new InGameTestOptions { ProfileName = "p", HistoryDir = blocked }, Report("r1", ("a", StepOutcome.Pass)),
            [Suite("m", "a", new ModRequirement("Retinues"))], mods: null, singlePlayer: false, launchExitCode: 0, said.Add);
        Assert.Contains("was not written", Assert.Single(said));
    }

    [Fact]
    public async Task A_writer_that_finds_the_file_held_waits_and_then_writes()
    {
        IReadOnlyList<TestHistoryEntry> entries = Entries(Report("r1", ("a", StepOutcome.Pass)), [Suite("m", "a")]);
        Assert.Null(TestHistory.Append(_root, entries));
        var held = new FileStream(Path.Combine(_root, TestHistory.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var waiting = Task.Run(() => TestHistory.Append(_root, entries, attempts: 200, wait: TimeSpan.FromMilliseconds(25)));
        await Task.Delay(150);
        held.Dispose();
        Assert.Null(await waiting);
        Assert.Equal(2, TestHistory.Read(_root).Count);
    }

    [Fact]
    public async Task Writers_at_the_same_time_never_mix_a_line()
    {
        // Two PCs on one share, as several writers here: every line read back is whole.
        IReadOnlyList<TestPlan> suites = [Suite("m", "a"), Suite("m", "b"), Suite("m", "c")];
        var writers = Enumerable.Range(0, 8).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < 25; i++)
                Assert.Null(TestHistory.Append(_root, Entries(Report($"w{w}-{i}", ("a", StepOutcome.Pass), ("b", StepOutcome.Fail), ("c", StepOutcome.Pass)), suites, exit: 1), attempts: 2000, wait: TimeSpan.FromMilliseconds(2)));
        }));
        await Task.WhenAll(writers);
        Assert.Equal(8 * 25 * 3, File.ReadAllLines(Path.Combine(_root, TestHistory.FileName)).Length);
        var read = TestHistory.Read(_root);
        Assert.Equal(8 * 25 * 3, read.Count);
        // Each launch's lines stay together, in order.
        for (var i = 0; i < read.Count; i += 3)
            Assert.Equal((read[i].Run, read[i].Run, "m/a", "m/b", "m/c"), (read[i + 1].Run, read[i + 2].Run, read[i].Name, read[i + 1].Name, read[i + 2].Name));
    }

    [Fact]
    public void The_history_is_not_a_run_folder_so_retention_leaves_it()
    {
        Assert.Null(TestHistory.Append(_root, Entries(Report("r1", ("a", StepOutcome.Pass)), [Suite("m", "a")])));
        for (var n = 0; n < 4; n++) Directory.CreateDirectory(Path.Combine(_root, $"20261228-0600{n:00}-selected-ab{n:00}"));
        TestRunRetention.Prune(_root, DateTimeOffset.Now, keepRuns: 1);
        Assert.Single(Directory.GetDirectories(_root));
        Assert.Single(TestHistory.Read(_root));
    }
}
