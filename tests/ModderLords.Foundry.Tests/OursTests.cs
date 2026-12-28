using System.Text.Json;

namespace ModderLords.Foundry.Tests;

/// <summary>What the Foundry knows about our own Coop module for a mod: the folder, the instructions and the counts.</summary>
public sealed class OursTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    public OursTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Folder = @"D:\src\coop-compat\SomeModCoopCompat";
    private static ModStatus Mod(string folder = "") => new() { Id = "M", Name = "M", Version = "v1", OursFolder = folder };
    private static MapRow Row(string id, string ours = "", string pattern = "server-only") =>
        new() { Id = id, What = "Does " + id, Where = "T::" + id, Pattern = pattern, Fix = "gate", Test = "run", Ours = ours };
    private static Assessment Table(params MapRow[] rows) => new() { Summary = "s", Size = "small", Recommendation = "go", Why = "w", Permission = "MIT", Rows = [.. rows],
        Areas = Areas.All.ToDictionary(a => a.Id, _ => "Doesn't apply: data only") };
    private static Feature F(string label, string state, params string[] rows) => new() { Label = label, State = state, Rows = [.. rows] };

    [Fact]
    public void The_folder_and_whether_it_was_asked_are_saved_with_the_mod()
    {
        var mod = Mod(Folder);
        mod.OursAsked = true;
        _store.Save(mod);
        var json = File.ReadAllText(Path.Combine(_store.ModDir("M"), "status.json"));
        Assert.Contains("\"oursFolder\":", json);
        Assert.Contains("\"oursAsked\": true", json);
        var back = Assert.Single(_store.LoadMods());
        Assert.Equal((Folder, true), (back.OursFolder, back.OursAsked));
    }

    [Fact]
    public void A_status_file_from_before_has_no_folder_and_was_never_asked()
    {
        Directory.CreateDirectory(_store.ModDir("Old"));
        File.WriteAllText(Path.Combine(_store.ModDir("Old"), "status.json"), """{ "id": "Old", "name": "Old", "version": "v1", "step": "decide" }""");
        var mod = Assert.Single(_store.LoadMods());
        Assert.Equal(("", false), (mod.OursFolder, mod.OursAsked));
    }

    [Fact]
    public void The_standing_rules_allow_reading_our_module_and_reach_a_folder_made_before()
    {
        var requests = new Requests(_store);
        File.WriteAllText(requests.ConnectPath, "the rules as an older Foundry wrote them");
        requests.Prepare();
        var text = File.ReadAllText(requests.ConnectPath);
        Assert.DoesNotContain("older Foundry", text);
        Assert.Contains("and read, never change, the folder a request names as our own", text);
    }

    [Fact]
    public void Without_a_folder_the_map_and_the_second_pass_say_nothing_new()
    {
        BackgroundPart[] unseen = [new("B12", "Battle code", "x", "y")];
        var maps = (Without: Instructions.Map(_store, Mod()), With: Instructions.Map(_store, Mod(Folder)));
        var reviews = (Without: Instructions.Review(_store, Mod(), unseen, []), With: Instructions.Review(_store, Mod(Folder), unseen, []));
        foreach (var (without, with) in new[] { maps, reviews })
        {
            Assert.DoesNotContain("Our own module", without);
            Assert.DoesNotContain("`ours`", without);
            Assert.DoesNotContain("oursNote", without);
            // The folder only adds one section, just before the closing part: every other word is the same.
            var end = without.IndexOf("## Usage", StringComparison.Ordinal);
            Assert.True(end > 0);
            Assert.StartsWith(without[..end].TrimEnd() + Environment.NewLine + Environment.NewLine + "## Our own module", with);
            Assert.EndsWith(without[end..], with);
            Assert.Equal(end, without.LastIndexOf("## Usage", StringComparison.Ordinal));
            Assert.True(with.Length > without.Length);
        }
        // A folder of only spaces is no folder.
        Assert.Equal(maps.Without, Instructions.Map(_store, Mod("   ")));
    }

    [Fact]
    public void With_a_folder_the_map_names_it_and_asks_for_ours_on_each_row()
    {
        var text = Instructions.Map(_store, Mod(Folder));
        Assert.Contains($"`{Folder}`", text);
        Assert.Contains("never change anything in it", text);
        Assert.Contains("search that folder for the row's type and method names", text);
        Assert.Contains("`ours`: `built`", text);
        Assert.Contains("`oursNote`", text);
        Assert.DoesNotContain("at least ten", text);   // that is the second pass's job
    }

    [Fact]
    public void With_a_folder_the_second_pass_reads_ten_files_a_part_and_corrects_by_id()
    {
        var text = Instructions.Review(_store, Mod(Folder), [], []);
        Assert.Contains($"`{Folder}`", text);
        Assert.Contains("open at least ten of its files", text);
        Assert.Contains("name the files you opened in `notes`", text);
        Assert.Contains("correct each `ours` or `oursNote` that is wrong", text);
        Assert.Contains("\"ours\": \"none\"", text);
    }

    [Fact]
    public void Only_rows_that_need_work_are_counted()
    {
        var count = TableRows.CountOurs([Row("R1", "built"), Row("R2", "partly"), Row("R3"), Row("R4"), Row("R5", "built", "safe"), Row("R6", "", "safe")]);
        Assert.Equal(new OursCount(1, 1, 2), count);
        Assert.Equal(4, count.Total);
        Assert.False(TableRows.CountOurs([Row("R1"), Row("R2", "built", "safe")]).Any);
    }

    [Fact]
    public void Progress_counts_what_reads_as_built_beside_the_states()
    {
        var a = Table(Row("R1", "built"), Row("R2", "built"), Row("R3", "partly"), Row("R4"), Row("R5"), Row("R6", "built", "safe"));
        List<Feature> list = [F("A", Feature.NotStarted, "R1", "R3"), F("B", Feature.Working, "r2", "R4"), F("C", Feature.InProgress, "R5")];

        Assert.Equal((2, 5, "1 in progress · 2 not started", 2, 1), Feature.Progress(list, a));
        Assert.Equal(new OursCount(1, 1, 0), list[0].Read(a));
        Assert.Equal(new OursCount(1, 0, 1), list[1].Read(a));
        Assert.Equal(new OursCount(0, 0, 1), list[2].Read(a));
        // Reading never moves a state.
        Assert.Equal([Feature.NotStarted, Feature.Working, Feature.InProgress], list.Select(f => f.State));

        // No table, or a table without the values: the same numbers as before, and nothing beside them.
        Assert.Equal((2, 5, "1 in progress · 2 not started", 0, 0), Feature.Progress(list));
        Assert.Equal((2, 5, "1 in progress · 2 not started", 0, 0), Feature.Progress(list, Table(Row("R1"), Row("R2"), Row("R3"), Row("R4"), Row("R5"))));
    }

    [Fact]
    public void The_board_may_say_in_progress_from_reading_but_never_working()
    {
        var text = Instructions.Board(_store, Mod(), 5, "0.1.9");
        Assert.Contains("written `in_progress` when any of its rows", text);
        Assert.Contains("Never write `working`", text);
        Assert.Contains("a feature still `not_started`, which is raised to `in_progress`", text);
        Assert.Contains("keep the `state` and `note` of every feature you keep", text);
        var privateList = text[text.IndexOf("Leave all of this out", StringComparison.Ordinal)..];
        Assert.Contains("our own module, its file names and its faults", privateList);
    }

    [Fact]
    public void A_second_pass_can_set_ours_and_take_a_wrong_one_off()
    {
        var a = Table(Row("R1", "built"), Row("R2"), Row("R3", "partly"));
        a.Rows[0].OursNote = "Old.cs does it";
        var unmatched = AssessmentCheck.Merge(a, new Review
        {
            Corrections = [new() { Id = "R1", Ours = "None" }, new() { Id = "R2", Ours = "partly", OursNote = "Half.cs: no answer sent" }, new() { Id = "R3", Ours = "done" }],
        });
        Assert.Equal(("", ""), (a.Rows[0].Ours, a.Rows[0].OursNote));
        Assert.Equal(("partly", "Half.cs: no answer sent"), (a.Rows[1].Ours, a.Rows[1].OursNote));
        Assert.Equal("partly", a.Rows[2].Ours);
        Assert.Equal("R3", Assert.Single(unmatched).Id);
        Assert.All(a.Rows, r => Assert.False(r.FromReview));
        Assert.Empty(AssessmentCheck.Problems(a));

        // In the table itself "none" is not a value: a row with nothing built leaves ours empty.
        a.Rows[0].Ours = "none";
        Assert.Contains(AssessmentCheck.Problems(a), p => p.Contains("not a known value for ours"));
    }

    [Fact]
    public void A_table_with_ours_is_read_and_saved_with_its_notes()
    {
        Directory.CreateDirectory(_store.ModDir("M"));
        var a = Table(Row("R1", "built"), Row("R2"));
        a.Rows[0].OursNote = "Bribe.cs";
        _store.Save("M", a);
        var back = _store.LoadAssessment("M")!;
        Assert.Equal(("built", "Bribe.cs"), (back.Rows[0].Ours, back.Rows[0].OursNote));
        var row = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(_store.AssessmentPath("M"))).GetProperty("rows")[0];
        Assert.Equal("built", row.GetProperty("ours").GetString());
        Assert.Equal("Bribe.cs", row.GetProperty("oursNote").GetString());
    }
}
