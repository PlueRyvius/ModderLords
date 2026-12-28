using System.IO.Compression;
using System.Text.Json;

namespace ModderLords.Foundry.Tests;

public sealed class ProcessTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    private readonly FoundryStore _store;
    public ProcessTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose() => Directory.Delete(_dir, true);

    private static MapRow Row(string pattern = "server-only") => new() { What = "Daily gold", Where = "A::B", Pattern = pattern, Fix = "gate", Test = "run" };
    private static Assessment Good(params MapRow[] rows) => new() { Summary = "s", Size = "small", Recommendation = "go", Why = "w", Permission = "MIT", Rows = [.. rows],
        Areas = Areas.All.ToDictionary(a => a.Id, _ => "Doesn't apply: data only") };

    [Fact] public void A_complete_table_passes() => Assert.Empty(AssessmentCheck.Problems(Good(Row())));
    [Fact] public void An_unknown_row_is_allowed_without_a_test() { var r = Row("unknown"); r.Test = ""; Assert.Empty(AssessmentCheck.Problems(Good(r))); }
    [Fact] public void A_row_without_a_real_pattern_stops_it() => Assert.Contains(AssessmentCheck.Problems(Good(Row("magic"))), p => p.Contains("magic"));
    [Fact] public void An_empty_table_stops_it() => Assert.NotEmpty(AssessmentCheck.Problems(Good()));

    [Fact]
    public void Every_background_area_needs_an_answer_and_the_second_pass_can_give_it()
    {
        var a = Good(Row());
        var area = Areas.All[0];
        a.Areas[area.Id] = " ";
        Assert.Contains(area.Name, Assert.Single(AssessmentCheck.Problems(a)));
        AssessmentCheck.Merge(a, new() { Areas = { [area.Id] = "It replaces the map" } });
        Assert.Empty(AssessmentCheck.Problems(a));
    }

    [Fact]
    public void Background_parts_stay_on_the_list_until_a_row_or_a_reason_accounts_for_them()
    {
        var parts = Enumerable.Range(1, 8).Select(i => new BackgroundPart("B" + i, "Game event", "x", "y")).ToList();
        var r = Row(); r.Covers = ["B1", "b3 - B5"];
        var a = Good(r);
        a.Clear = [new() { Parts = ["B6"], Why = "draws an icon" }, new() { Parts = ["B7"] }, new() { Parts = ["all", "B8-", "B9-B2"], Why = "fine" }];
        Assert.Equal(["B2", "B7", "B8"], Checklist.Unaccounted(parts, a).Select(p => p.Id));
        AssessmentCheck.Merge(a, new() { Corrections = [new() { Where = "A::B", Pattern = "server-only", Covers = ["B2"] }], Clear = [new() { Parts = ["B7-B8"], Why = "read" }] });
        Assert.Empty(Checklist.Unaccounted(parts, a));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(60, 20)]
    [InlineData(400, 100)]
    [InlineData(2000, 200)]
    public void The_recheck_takes_a_random_share_of_the_cleared_parts_only(int cleared, int expected)
    {
        var parts = Enumerable.Range(1, cleared + 50).Select(i => new BackgroundPart("B" + i, "Game event", "x", "y")).ToList();
        var a = Good(Row());
        a.Clear = [new() { Parts = [$"B1-B{cleared}"], Why = "read" }];
        var picked = Checklist.Recheck(parts, a, new Random(1)).Select(p => int.Parse(p.Id[1..])).ToList();
        Assert.Equal(expected, picked.Distinct().Count());
        Assert.All(picked, i => Assert.InRange(i, 1, cleared));
        if (expected < cleared) Assert.NotEqual(picked, Checklist.Recheck(parts, a, new Random(2)).Select(p => int.Parse(p.Id[1..])));
    }

    [Fact]
    public void The_second_pass_is_told_which_parts_were_left_out()
    {
        var text = Instructions.Review(_store, new ModStatus { Id = "MyMod" }, [new("B12", "Battle code", "x", "y")], [new("B30", "Battle code", "x", "y")]);
        Assert.Contains("left out: B12.", text);
        Assert.Contains("at random: B30.", text);
        Assert.All(Areas.All, a => Assert.Contains($"`{a.Id}`", text));
    }

    [Fact]
    public void A_map_is_told_the_size_bands_and_every_request_to_give_its_session_id_for_the_usage_count()
    {
        var mod = new ModStatus { Id = "MyMod" };
        var map = Instructions.Map(_store, mod);
        Assert.Contains("`medium`: 10 to 40", map);
        Assert.Contains("`huge`: over 100", map);
        Assert.Contains("Move it up one size, once", map);
        foreach (var text in new[] { map, Instructions.Review(_store, mod, [], []), Instructions.Board(_store, mod, 5, "0.1.9"), Instructions.Fill(_store, mod) })
        {
            // The app counts the usage from the session's transcript, so all it asks for is the session's id.
            Assert.Contains(_store.UsagePath("MyMod"), text);
            Assert.Contains("CLAUDE_CODE_SESSION_ID", text);
            Assert.Contains("\"session\": \"the session id\"", text);
            Assert.Contains("{\"ok\": true, \"detail\": \"one line\"", text);
            Assert.Contains("never guess", text);
            Assert.DoesNotContain("weekly", text.Replace("weekly events", ""), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"tokens\"", text);
            Assert.Contains("Don't read your plan's usage meter", text);
        }
    }

    [Fact]
    public void The_second_pass_adds_rows_and_corrects_patterns()
    {
        var a = Good(Row());
        var left = AssessmentCheck.Merge(a, new()
        {
            Missing = [new() { What = "Bribe", Where = "C::D", Pattern = "player-action" }],
            Corrections = [new() { Where = "a::b", Pattern = "safe" }, new() { Where = "Z::Z", Pattern = "safe" }],
        });
        Assert.Equal(2, a.Rows.Count);
        Assert.Equal("safe", a.Rows[0].Pattern);
        Assert.All(a.Rows, r => Assert.True(r.FromReview));
        Assert.Equal("Z::Z", Assert.Single(left).Where);
    }

    [Fact]
    public void A_correction_can_supply_the_test_its_new_pattern_needs()
    {
        var r = Row("unknown"); r.Test = "";
        var a = Good(r);
        AssessmentCheck.Merge(a, new() { Corrections = [new() { Where = "A::B", Pattern = "shared-state", Test = "two players agree" }] });
        Assert.Empty(AssessmentCheck.Problems(a));
        Assert.Equal("gate", r.Fix);
    }

    [Fact]
    public void A_correction_never_guesses_between_rows_in_the_same_place()
    {
        var other = Row(); other.What = "Weekly gold";
        var a = Good(Row(), other);
        var left = AssessmentCheck.Merge(a, new() { Corrections = [new() { Where = "A::B", Pattern = "settings" }, new() { Where = "A::B", Row = "Weekly gold", Pattern = "one-player" }] });
        Assert.Equal("settings", Assert.Single(left).Pattern);
        Assert.Equal(("server-only", "one-player"), (a.Rows[0].Pattern, a.Rows[1].Pattern));
    }

    [Fact]
    public void The_second_pass_can_change_the_headline_and_keeps_what_it_leaves_empty()
    {
        var a = Good(Row());
        a.Risks = ["old"]; a.Questions = ["keep?"];
        AssessmentCheck.Merge(a, new() { Recommendation = "hold", Why = "broken on this game version", Risks = ["new"] });
        Assert.Equal(("hold", "broken on this game version", "s", "small"), (a.Recommendation, a.Why, a.Summary, a.Size));
        Assert.Equal("new", Assert.Single(a.Risks));
        Assert.Equal("keep?", Assert.Single(a.Questions));
    }

    [Fact]
    public async Task A_zip_becomes_a_mod_folder_and_cannot_be_added_twice()
    {
        var zip = Path.Combine(_dir, "mod.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(archive.CreateEntry("Wrapper/MyMod/SubModule.xml").Open());
            w.Write("<Module><Name value=\"My Mod\"/><Id value=\"MyMod\"/><Version value=\"v1.2.3\"/><SubModules/></Module>");
        }
        var intake = new Intake(_store, new Installs(_store, Path.Combine(_dir, "nogame"), []));
        var mod = await intake.AddAsync(zip);
        Assert.Equal(("MyMod", "v1.2.3", Step.Map), (mod.Id, mod.Version, mod.Step));
        Assert.True(File.Exists(Path.Combine(_store.ModuleDir("MyMod"), "SubModule.xml")));
        Assert.Equal("MyMod", Assert.Single(_store.LoadMods()).Id);
        await Assert.ThrowsAsync<InvalidDataException>(() => intake.AddAsync(zip));
    }

    [Theory]
    [InlineData("https://www.nexusmods.com/mountandblade2bannerlord/mods/1")]
    [InlineData("https://example.com/mod.zip")]
    [InlineData("C:\\does\\not\\exist.zip")]
    [InlineData("")]
    public async Task Inputs_it_cannot_use_are_refused(string input) =>
        await Assert.ThrowsAsync<InvalidDataException>(() => new Intake(_store, new Installs(_store, _dir, [])).AddAsync(input));

    [Theory]
    [InlineData("..\\..\\evil", "_.._evil")]
    [InlineData("A/B:C", "A_B_C")]
    public void A_module_id_cannot_leave_the_mods_folder(string id, string expected) => Assert.Equal(expected, FoundryStore.SafeName(id));

    [Fact]
    public async Task The_listener_hands_over_a_request_and_the_result_comes_back()
    {
        var requests = new Requests(_store);
        _store.Save(new ModStatus { Id = "MyMod" });
        requests.Prepare();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var listening = Processes.RunAsync("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(_store.Root, "listen.ps1")], ct: stop.Token);
        while (!requests.IsListening) await Task.Delay(200, stop.Token);

        var sent = requests.Send("MyMod", "map", "Do it. {REQUEST}");
        var written = DateTimeOffset.UtcNow;
        var heard = JsonSerializer.Deserialize<Request>((await listening).Output, FoundryStore.Json)!;
        Assert.Equal(sent, heard);
        Assert.Contains(sent.Id, File.ReadAllText(heard.Instructions));
        Assert.True(requests.IsTaken(sent.Id));
        Assert.True(requests.IsBusy);
        Assert.Null(requests.TryFinish(sent.Id));

        File.WriteAllText(Path.Combine(_store.Root, "requests", "done", sent.Id + ".json"), "{\"ok\":true,\"detail\":\"fine\"}");
        var result = requests.TryFinish(sent.Id)!;
        Assert.Equal((true, "fine", null), (result.Ok, result.Detail, result.Session));
        // The listener stamps the request as it takes it, and the usage count starts from there, not from when it was made.
        Assert.InRange(result.Started!.Value, written, DateTimeOffset.UtcNow);
        Assert.False(requests.IsBusy);
    }
}
