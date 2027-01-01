using ModderLords.Coop.Testing;
using ModderLords.Core.Profiles;
using ModderLords.Core.Testing;
using ModderLords.Testing;
using Xunit;
using CoreOutcome = ModderLords.Core.Testing.StepOutcome;

namespace ModderLords.Core.Tests;

/// <summary>The suite format: the built-in suites parse, and a mistake is caught before a game starts.</summary>
public class TestPlanTests
{
    [Theory]
    [InlineData("stash")]
    [InlineData("sync-basics")]
    [InlineData("hero-level")]
    [InlineData("both-perks")]
    [InlineData("parity")]
    public void The_built_in_suites_parse(string name)
    {
        var plan = TestSuites.Load(name);
        Assert.Equal(name, plan.Name);
        Assert.Equal(["server", "client:1"], plan.Sides);
        Assert.Equal(1, plan.Clients);
        Assert.False(plan.SinglePlayer);
        // The run's setup waits for the join and stops time; the suite runs on the world the suite before it left.
        Assert.Equal(2, plan.Api);
        Assert.Equal(SuiteMode.Coop, plan.Mode);
        Assert.True(plan.SharesWorld);
        Assert.DoesNotContain(plan.Steps, s => s.Id is "game.onMap" or "game.joined" or "game.pause");
    }

    [Fact]
    public void A_takeover_suite_needs_a_coop_world_of_its_own()
    {
        var kept = TestPlan.Parse("""{ "api": 2, "name": "t", "mode": "coop", "world": "kept", "takeover": true, "steps": [ { "id": "a", "side": "server" } ] }""");
        Assert.True(SuiteSelection.Compose("selected", [kept], SuiteSelection.CoopSetup).Takeover);
        Assert.True(TestPlan.Parse("""{ "api": 2, "name": "t", "mode": "coop", "world": "kept", "takeover": true, "steps": [ { "id": "a", "side": "server" } ] }""").Takeover);
        Assert.Throws<FormatException>(() => TestPlan.Parse("""{ "api": 2, "name": "t", "mode": "coop", "takeover": true, "steps": [ { "id": "a", "side": "server" } ] }"""));
    }

    [Fact]
    public void The_built_in_Coop_suites_run_in_one_launch_on_cores_world()
    {
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var picked = SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, [],
            modules: ["stash", "sync", "perks", "parity"]);
        var launches = SuiteSelection.CoopLaunches(picked);
        Assert.Equal([["core", "parity", "both-perks", "stash", "hero-level", "sync-basics"]], launches.Select(l => l.Select(p => p.Name).ToArray()));
        var plan = SuiteSelection.Compose("selected", launches[0], SuiteSelection.CoopSetup);
        Assert.Equal([["core", "parity", "both-perks", "stash", "hero-level", "sync-basics"]], plan.Worlds.Select(w => w.ToArray()));
        Assert.Single(plan.Steps, s => s.Id == "game.joined");
    }

    [Fact]
    public void The_built_in_suites_are_grouped_into_test_modules_with_core_first()
    {
        var modules = TestSuites.Modules();
        Assert.Equal("core", modules[0].Id);
        Assert.Equal(["core", "aging", "away", "bellum", "economy", "fourberie", "messages", "parity", "party", "perks", "players", "retinues", "session", "smithing", "stash", "sync", "taom", "the-armor", "video", "world"], modules.Select(m => m.Id));
        // The smithing module (Modular Smithing 2): a new world (armor), an ongoing one (upgrade), and the manual
        // suite that keeps the upgrade world.
        var smithing = TestSuites.Module("smithing")!;
        Assert.Equal("ModderLords.Tests.Smithing.dll", smithing.StepsDll);
        Assert.True(smithing.Suites.Single(s => s.Name == "upgrade").OnUpgradeWorlds);
        Assert.True(smithing.Suites.Single(s => s.Name == "keep-upgrade-world").Manual);
        Assert.All(smithing.Suites, s => Assert.Contains(s.Requires, r => r.Id == "ModularSmithing2"));
        Assert.Equal(["hero-level", "sync-basics"], TestSuites.Module("sync")!.Suites.Select(s => s.Name));
        Assert.All(modules, m => Assert.All(m.Suites, s => Assert.Equal(m.Id, s.Module)));
        Assert.All(modules, m => Assert.False(string.IsNullOrWhiteSpace(m.Description)));
        Assert.Equal("sync", TestSuites.Load("sync/hero-level").Module);
        Assert.Equal("hero-level", TestSuites.Load("hero-level").Name);
        Assert.Contains("sync/sync-basics", TestSuites.Names());
    }

    [Fact]
    public void The_offline_aging_suite_is_a_two_player_suite_that_runs_only_when_picked()
    {
        var plan = TestSuites.Load("aging/offline-aging");
        Assert.Equal(2, plan.Clients);
        Assert.Equal(SuiteMode.Coop, plan.Mode);
        // client:2 leaves and joins again inside the suite, while the server lets time pass.
        Assert.Contains(plan.Steps, s => s.Id == "coop.leave" && s.Side == "client:2");
        Assert.Contains(plan.Steps, s => s.Id == "coop.join" && s.Side == "client:2");
        var notes = new List<string>();
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, notes), p => p.Module == "aging");
        Assert.Contains(SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, [], modules: ["aging"]), p => p.Name == "offline-aging");
    }

    [Fact]
    public void The_away_summary_suite_is_a_two_player_suite_that_runs_only_when_picked()
    {
        var plan = TestSuites.Load("away/away-summary");
        Assert.Equal(2, plan.Clients);
        Assert.Equal(SuiteMode.Coop, plan.Mode);
        // The death happens between client:2 leaving and joining again, and the pop-up is checked on client:2.
        var ids = plan.Steps.Select(s => (s.Id, s.Side)).ToList();
        Assert.True(ids.IndexOf(("coop.leave", "client:2")) < ids.IndexOf(("hero.kill", "server")));
        Assert.True(ids.IndexOf(("hero.kill", "server")) < ids.IndexOf(("coop.join", "client:2")));
        Assert.Contains(plan.Steps, s => s.Id == "game.sawMessage" && s.Side == "client:2");
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, new List<string>()), p => p.Module == "away");
        Assert.Contains(SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, [], modules: ["away"]), p => p.Name == "away-summary");
    }

    [Fact]
    public void A_modules_requirements_are_added_to_each_of_its_suites()
    {
        var suite = TestPlan.Parse("""{ "api": 2, "name": "ammo", "mode": "singleplayer", "requires": [ "Harmony" ], "steps": [ { "id": "a", "side": "game" } ] }""");
        var module = TestModule.Parse("""{ "id": "smithing", "title": "Smithing", "requires": [ { "id": "ModularSmithing2", "version": ">=0.9.49" } ], "steps": "ModderLords.Tests.Smithing.dll" }""", [suite]);
        Assert.Equal([new ModRequirement("ModularSmithing2", ">=0.9.49"), new ModRequirement("Harmony")], module.Suites[0].Requires);
        Assert.Equal("ModderLords.Tests.Smithing.Steps", module.StepsType);
        Assert.Throws<FormatException>(() => TestModule.Parse("""{ "id": "x", "steps": "Steps.exe" }""", []));
    }

    [Fact]
    public void A_module_whose_step_dll_this_build_lacks_is_reported_missing()
    {
        var root = Path.Combine(Path.GetTempPath(), "ml-stepsdll-" + Guid.NewGuid().ToString("N"));
        try
        {
            var module = TestModule.Parse("""{ "id": "smithing", "title": "Smithing", "steps": "ModderLords.Tests.Smithing.dll" }""", []);
            Assert.Equal(Path.Combine(root, "compat", "ModderLords.Tests.Smithing.dll"), ModderLords.Coop.Testing.InGameTestRun.MissingStepsDll(module, root));
            Directory.CreateDirectory(Path.Combine(root, "compat"));
            File.WriteAllBytes(Path.Combine(root, "compat", "ModderLords.Tests.Smithing.dll"), []);
            Assert.Null(ModderLords.Coop.Testing.InGameTestRun.MissingStepsDll(module, root));
            Assert.Null(ModderLords.Coop.Testing.InGameTestRun.MissingStepsDll(TestSuites.Module("stash")!, root));   // no DLL of its own
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void A_mods_coop_adapters_are_found_beside_its_dlls()
    {
        var bin = Path.Combine(Path.GetTempPath(), "ml-adapters-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(bin);
            foreach (var name in new[] { "Retinues.dll", "Retinues.Coop.dll", "ModderLords.CompatSync.Coop.dll", "Coop.dll", "CoopWarehouses.dll" })
                File.WriteAllBytes(Path.Combine(bin, name), []);
            Assert.Equal(["ModderLords.CompatSync.Coop.dll", "Retinues.Coop.dll"],
                ModderLords.Coop.Testing.InGameTestRun.CoopAdapters(bin).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Empty(ModderLords.Coop.Testing.InGameTestRun.CoopAdapters(Path.Combine(bin, "missing")));
        }
        finally { if (Directory.Exists(bin)) Directory.Delete(bin, true); }
    }

    [Fact]
    public void Picking_modules_runs_only_their_suites_and_core()
    {
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var picked = SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, [], modules: ["sync"]);
        Assert.Equal(["core", "hero-level", "sync-basics"], picked.Select(p => p.Name));
        var none = SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, []);
        Assert.Equal(["core", "parity", "upgrade", "both-perks", "battle", "new-player-setup", "rejoin", "stash", "hero-level", "sync-basics", "join-port", "save", "reload"], none.Select(p => p.Name));
        var notes = new List<string>();
        var single = SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: true, onlyMod: null, withOthers: false, notes, modules: ["sync", "world"]);
        Assert.Equal(["core", "sp-world"], single.Select(p => p.Name));
        Assert.Contains("sync/hero-level: Coop only", notes);
    }

    [Fact]
    public void The_list_shows_every_module_and_whether_a_profile_can_run_it()
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(TestCatalog.ToJson(TestSuites.Modules(), new Dictionary<string, string?>(), "P"))!;
        var listed = json["modules"]!.AsArray();
        Assert.Equal("core", listed[0]!["id"]!.GetValue<string>());
        Assert.True(listed[0]!["available"]!.GetValue<bool>());
        var ms2 = listed.Single(m => m!["id"]!.GetValue<string>() == "smithing")!;
        Assert.Equal("ModularSmithing2 (not in this profile)", ms2["available"]![0]!.GetValue<string>());
        var ammo = ms2["suites"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "smithing/ammo")!;
        Assert.Contains("smithing.craft", ammo["steps"]!.AsArray().Select(s => s!.GetValue<string>()));
        var keep = ms2["suites"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "smithing/keep-upgrade-world")!;
        Assert.True(keep["manual"]!.GetValue<bool>());
    }

    [Fact]
    public void The_core_suite_runs_both_ways()
    {
        var core = TestSuites.Load(SuiteSelection.CoreSuite);
        Assert.Equal(SuiteMode.Both, core.Mode);
        var single = core.ForMode(singlePlayer: true);
        Assert.Equal(["game"], single.Sides);
        Assert.DoesNotContain(single.Steps, s => s.IsCompare || s.Id == "hero.addGold");
        var coop = core.ForMode(singlePlayer: false);
        Assert.Equal(["server", "client:1"], coop.Sides);
        Assert.Contains(coop.Steps, s => s.IsCompare && s.Id == "hero.parity");
        Assert.Equal(2, coop.Steps.Count(s => s.Id == "mods.started"));
    }

    [Fact]
    public void Requirements_and_mode_are_read_from_a_v2_suite()
    {
        var plan = TestPlan.Parse("""
            { "api": 2, "name": "t", "mode": "coop", "continuity": true, "world": "shared",
              "requires": [ "CoopWarehouses", { "id": "ModularArmor2", "version": ">=1.2" } ],
              "steps": [ { "id": "a", "side": "server" } ] }
            """);
        Assert.Equal(SuiteMode.Coop, plan.Mode);
        Assert.True(plan.Continuity);
        Assert.True(plan.SharesWorld);
        Assert.Equal([new ModRequirement("CoopWarehouses"), new ModRequirement("ModularArmor2", ">=1.2")], plan.Requires);
    }

    [Theory]
    [InlineData("v1.2.3", ">=1.2", true)]
    [InlineData("v1.1.9", ">=1.2", false)]
    [InlineData("v1.2", "=1.2.0", true)]
    [InlineData("e1.4.8", "<2", true)]
    [InlineData("v2.0.0", "<2", false)]
    [InlineData("v1.3.0", "1.3", true)]
    [InlineData("v1.3.1", ">1.3", true)]
    public void Version_ranges_compare_number_by_number(string installed, string range, bool matches) =>
        Assert.Equal(matches, VersionRange.Matches(installed, range));

    private static TestPlan BothSuite(string name, string extra = "") =>
        TestPlan.Parse("{ \"api\": 2, \"name\": \"" + name + "\", \"mode\": \"both\"" + extra + ", \"steps\": [ { \"id\": \"a\", \"side\": \"game\" } ] }");

    [Fact]
    public void Selection_puts_core_first_and_keeps_only_suites_the_mods_meet()
    {
        var available = new[]
        {
            BothSuite("shared-one", ", \"world\": \"shared\""),
            BothSuite("needs-armor", ", \"requires\": [ { \"id\": \"ModularArmor2\", \"version\": \">=1.2\" } ]"),
            BothSuite("needs-old-armor", ", \"requires\": [ { \"id\": \"ModularArmor2\", \"version\": \"<1\" } ]"),
            BothSuite("needs-warehouses", ", \"requires\": [ \"CoopWarehouses\" ]"),
            TestPlan.Parse("""{ "api": 2, "name": "coop-only", "mode": "coop", "steps": [ { "id": "a", "side": "server" } ] }"""),
            TestPlan.Parse("""{ "name": "v1", "steps": [ { "id": "a", "side": "server" } ] }"""),
            TestSuites.Load(SuiteSelection.CoreSuite),
        };
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["ModularArmor2"] = "v1.3.0" };

        var notes = new List<string>();
        var picked = SuiteSelection.Select(available, mods, singlePlayer: true, onlyMod: null, withOthers: false, notes);
        Assert.Equal(["core", "shared-one", "needs-armor"], picked.Select(p => p.Name));
        Assert.Contains(notes, n => n.StartsWith("needs-old-armor: needs ModularArmor2 <1 (this profile has v1.3.0)", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.StartsWith("needs-warehouses: needs CoopWarehouses (not in this profile)", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.StartsWith("coop-only: Coop only", StringComparison.Ordinal));

        var onlyArmor = SuiteSelection.Select(available, mods, singlePlayer: true, onlyMod: "ModularArmor2", withOthers: false, []);
        Assert.Equal(["core", "needs-armor"], onlyArmor.Select(p => p.Name));
        var withOthers = SuiteSelection.Select(available, mods, singlePlayer: true, onlyMod: "ModularArmor2", withOthers: true, []);
        Assert.Equal(["core", "shared-one", "needs-armor"], withOthers.Select(p => p.Name));
    }

    [Fact]
    public void A_fresh_world_starts_a_Coop_launch_and_a_shared_one_joins_the_last()
    {
        TestPlan Suite(string name, bool shared) => TestPlan.Parse("{ \"api\": 2, \"name\": \"" + name + "\", \"mode\": \"coop\"" +
            (shared ? ", \"world\": \"shared\"" : "") + ", \"steps\": [ { \"id\": \"a\", \"side\": \"server\" } ] }");
        var launches = SuiteSelection.CoopLaunches([Suite("core", false), Suite("a", false), Suite("b", true), Suite("c", true)]);
        Assert.Equal([["core"], ["a", "b", "c"]], launches.Select(l => l.Select(p => p.Name).ToArray()));
    }

    private static TestPlan CoopSuite(string name, string module = "m", string extra = "", string side = "server", string step = "a") =>
        TestPlan.Parse("{ \"api\": 2, \"name\": \"" + name + "\", \"mode\": \"coop\"" + extra +
            ", \"steps\": [ { \"id\": \"" + step + "\", \"side\": \"" + side + "\" } ] }") with { Module = module };

    private static string[][] Names(IEnumerable<IReadOnlyList<TestPlan>> launches) => launches.Select(l => l.Select(p => p.Name).ToArray()).ToArray();

    private static TestReport Report(params (string Suite, StepOutcome Outcome)[] steps) => new()
    {
        Suite = "selected-2", RunId = "r", Started = DateTimeOffset.Now,
        Steps = steps.Select((s, i) => new StepReport { Index = i + 1, Step = "a", Side = "server", Suite = s.Suite, Outcome = s.Outcome }).ToList(),
    };

    [Fact]
    public void Coop_suites_that_can_share_a_world_are_grouped_by_module_and_the_rest_keep_their_own()
    {
        TestPlan[] suites =
        [
            CoopSuite("core", "core", ", \"newPlayer\": true"), CoopSuite("rides", "m", ", \"world\": \"shared\""),
            CoopSuite("a"), CoopSuite("fresh", extra: ", \"world\": \"fresh\""), CoopSuite("b"), CoopSuite("two", side: "client:2"),
            CoopSuite("save", step: "coop.saveWorld"), CoopSuite("reload", extra: ", \"after\": \"save\""),
            CoopSuite("new", extra: ", \"newPlayer\": true"), CoopSuite("c"), CoopSuite("x", "n"), CoopSuite("y", "n"),
        ];
        Assert.Equal([["core", "rides"], ["a", "b"], ["c"], ["x", "y"], ["fresh"], ["two"], ["save"], ["reload"], ["new"]],
            Names(SuiteSelection.CoopLaunches(SuiteSelection.ShareWorlds(suites, perWorld: 2))));
        Assert.Null(suites[3].NamedWorld);   // "fresh" is not a test world's name
    }

    [Fact]
    public void A_suite_that_must_go_first_starts_a_shared_world_and_the_others_follow()
    {
        TestPlan First(string name) => CoopSuite(name) with { World = TestPlan.FirstInWorld };
        IReadOnlyList<TestPlan> suites = [CoopSuite("a"), First("p"), CoopSuite("b"), First("q"), CoopSuite("c")];
        Assert.Equal([["p", "a", "c"], ["q", "b"]], Names(SuiteSelection.CoopLaunches(SuiteSelection.ShareWorlds(suites))));
        // No world goes over the limit, and one with no first suite is made when the others need it.
        Assert.Equal([["p", "b"], ["q", "c"], ["a"]], Names(SuiteSelection.CoopLaunches(SuiteSelection.ShareWorlds(suites, perWorld: 2))));
        Assert.Null(First("p").NamedWorld);
        // It gets the run's hero save like any suite, and failing first on a shared world still reruns it alone.
        var launch = SuiteSelection.ShareWorlds([First("p"), CoopSuite("a")]);
        Assert.Equal([["p"]], Names(SuiteSelection.Reruns(launch, Report(("p", StepOutcome.Fail), ("a", StepOutcome.Pass)))));
    }

    [Fact]
    public void Between_suites_on_one_world_the_run_tidies_both_sides()
    {
        var plan = SuiteSelection.Compose("selected-2", SuiteSelection.ShareWorlds([CoopSuite("a"), CoopSuite("b")]), SuiteSelection.CoopSetup);
        Assert.Equal(["server", "client:1"], plan.Steps.Where(s => s.Suite == "b" && s.Id == SuiteSelection.TidyStep).Select(s => s.Side));
        Assert.DoesNotContain(plan.Steps, s => s.Suite == "a" && s.Id == SuiteSelection.TidyStep);
        Assert.Equal([["a", "b"]], plan.Worlds);
    }

    [Fact]
    public void A_suite_that_fails_in_a_shared_world_runs_again_alone_and_that_settles_it()
    {
        var launch = SuiteSelection.ShareWorlds([CoopSuite("a"), CoopSuite("b"), CoopSuite("c")]);
        var report = Report(("a", StepOutcome.Pass), ("b", StepOutcome.Fail), ("b", StepOutcome.Skipped), ("c", StepOutcome.Pass), ("end", StepOutcome.Pass));
        var again = SuiteSelection.Reruns(launch, report);
        Assert.Equal([["b"]], Names(again));
        Assert.False(again[0][0].SharesWorld);
        Assert.True(SuiteSelection.RerunsSettle(launch, report));
        // Alone, a failure is a failure.
        Assert.Empty(SuiteSelection.Reruns(again[0], Report(("b", StepOutcome.Fail))));
        Assert.False(SuiteSelection.RerunsSettle(again[0], Report(("b", StepOutcome.Fail))));
    }

    [Fact]
    public void Suite_names_several_suites_with_commas_but_a_file_path_stays_whole()
    {
        Assert.Equal(["retinues/recruit", "retinues/captains"], SuiteSelection.SplitNames("retinues/recruit, retinues/captains,,Retinues/Recruit", _ => false));
        Assert.Equal(["stash"], SuiteSelection.SplitNames("stash", _ => false));
        Assert.Equal([@"C:\scratch\a,b.json"], SuiteSelection.SplitNames(@"C:\scratch\a,b.json", _ => true));
        Assert.Empty(SuiteSelection.SplitNames(",", _ => false));
    }

    [Fact]
    public void A_crash_or_a_late_error_fails_the_run_whatever_the_suites_do_alone()
    {
        var launch = SuiteSelection.ShareWorlds([CoopSuite("a"), CoopSuite("b"), CoopSuite("c"), CoopSuite("d")]);
        var crash = Report(("a", StepOutcome.Pass), ("b", StepOutcome.NoResult), ("c", StepOutcome.Skipped), ("d", StepOutcome.Skipped), ("end", StepOutcome.Skipped));
        Assert.Equal([["b"], ["c", "d"]], Names(SuiteSelection.Reruns(launch, crash)));
        Assert.False(SuiteSelection.RerunsSettle(launch, crash));
        var late = Report(("a", StepOutcome.Fail), ("b", StepOutcome.Pass), ("c", StepOutcome.Pass), ("d", StepOutcome.Pass), ("end", StepOutcome.Fail));
        Assert.False(SuiteSelection.RerunsSettle(launch, late));
        // A launch where nothing ran is not grouped again, or it could go on for ever.
        var none = Report(("a", StepOutcome.Skipped), ("b", StepOutcome.Skipped), ("c", StepOutcome.Skipped), ("d", StepOutcome.Skipped));
        Assert.Equal([["a"], ["b"], ["c"], ["d"]], Names(SuiteSelection.Reruns(launch, none)));
    }

    [Fact]
    public void What_a_suite_changed_is_put_back_once_newest_first()
    {
        var state = new Dictionary<string, object?>();
        ModderLords.Testing.StepContext Step() => new("s", "server", new Dictionary<string, string>(), state, (_, _) => { });
        var undone = new List<string>();
        Step().OnSuiteEnd("x", () => undone.Add("x was 1"));
        Step().OnSuiteEnd("y", () => undone.Add("y was 1"));
        Step().OnSuiteEnd("x", () => undone.Add("x was 2"));
        Assert.Equal(["y", "x"], Step().RunSuiteEnd());
        Assert.Equal(["y was 1", "x was 1"], undone);
        Assert.Empty(Step().RunSuiteEnd());
    }

    [Fact]
    public void A_two_player_suite_runs_only_when_its_module_is_picked_in_a_launch_of_its_own()
    {
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();
        // Unpicked: left out, saying how to run it.
        Assert.DoesNotContain(SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, notes), p => p.Module == "players");
        Assert.Contains(notes, n => n == "players/two: starts 2 players' games; runs only when its module is picked (--modules players)");

        var picked = SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, [], modules: ["players"]);
        var launches = SuiteSelection.CoopLaunches(picked);
        Assert.Equal([["core"], ["two"]], launches.Select(l => l.Select(p => p.Name).ToArray()));
        Assert.Equal(2, launches[1][0].Clients);

        // Its setup waits for both players' games to be on the map and joined.
        var plan = SuiteSelection.Compose("selected-2", launches[1], SuiteSelection.CoopSetup);
        Assert.Equal(["server", "client:1", "client:2"], plan.Sides);
        // client:2 makes its character before its join finishes, so its setup waits longer than client:1's.
        Assert.Equal(TimeSpan.FromMinutes(10), plan.Steps.Single(s => s.Id == "game.joined" && s.Side == "client:2").Timeout);
        Assert.Equal(TimeSpan.FromSeconds(60), plan.Steps.Single(s => s.Id == "game.joined" && s.Side == "client:1").Timeout);
        Assert.Contains(plan.Steps, s => s.Id == "game.onMap" && s.Side == "client:2");
        // A one-player launch keeps the setup it had.
        var one = SuiteSelection.Compose("selected-1", launches[0], SuiteSelection.CoopSetup);
        Assert.DoesNotContain(one.Steps, s => s.Side == "client:2");
    }

    [Fact]
    public void A_two_player_suite_starts_a_launch_even_on_a_shared_world()
    {
        TestPlan Suite(string name, string side) => TestPlan.Parse("{ \"api\": 2, \"name\": \"" + name + "\", \"mode\": \"coop\", \"world\": \"shared\"" +
            ", \"steps\": [ { \"id\": \"a\", \"side\": \"" + side + "\" } ] }");
        var launches = SuiteSelection.CoopLaunches([Suite("core", "server"), Suite("two", "client:2"), Suite("after", "client:1")]);
        Assert.Equal([["core"], ["two", "after"]], launches.Select(l => l.Select(p => p.Name).ToArray()));
    }

    [Fact]
    public void A_suite_with_its_own_join_port_starts_a_launch_and_checks_that_port()
    {
        TestPlan Suite(string name, string more) => TestPlan.Parse("{ \"api\": 2, \"name\": \"" + name + "\", \"mode\": \"coop\"" + more +
            ", \"steps\": [ { \"id\": \"a\", \"side\": \"server\" } ] }");
        var launches = SuiteSelection.CoopLaunches([Suite("core", ""), Suite("port", ", \"world\": \"shared\", \"joinPort\": 4277")]);
        Assert.Equal([["core"], ["port"]], launches.Select(l => l.Select(p => p.Name).ToArray()));
        Assert.False(Suite("port", ", \"joinPort\": 4277").CanShare);   // never grouped into another suite's world

        // The built-in one: a port that is not Coop's own.
        Assert.NotEqual(4200, Assert.NotNull(TestSuites.Load("session/join-port").JoinPort));

        // The launcher's check fails when the server stayed on Coop's own port, whatever port the game was sent to.
        Assert.Equal(StepOutcome.Pass, ModderLords.Coop.Testing.InGameTestRun.JoinPortCheck(4277, [7210, 4277], 1).Outcome);
        var stayed = ModderLords.Coop.Testing.InGameTestRun.JoinPortCheck(4277, [7210, 4200], 1);
        Assert.Equal(StepOutcome.Fail, stayed.Outcome);
        Assert.Contains("UDP 4200, Coop's own, is open", stayed.Message);
    }

    [Theory]
    [InlineData("""{ "api": 2, "name": "x", "mode": "singleplayer", "joinPort": 4277, "steps": [ { "id": "a", "side": "game" } ] }""", "needs \"mode\": \"coop\"")]
    [InlineData("""{ "api": 2, "name": "x", "mode": "coop", "joinPort": 70000, "steps": [ { "id": "a", "side": "server" } ] }""", "between 1 and 65535")]
    public void A_join_port_is_checked(string json, string expected)
    {
        Assert.Contains(expected, Assert.Throws<FormatException>(() => TestPlan.Parse(json)).Message);
    }

    [Fact]
    public void A_suite_that_continues_another_runs_in_the_launch_after_it_and_reads_its_values()
    {
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();
        var picked = SuiteSelection.Select(TestSuites.LoadAll(), mods, singlePlayer: false, onlyMod: null, withOthers: false, notes, modules: ["session"]);
        // The shared suites ride on core's launch; save needs a fresh world, and reload follows it in a launch of its own.
        var launches = SuiteSelection.CoopLaunches(picked);
        Assert.Equal([["core", "battle", "new-player-setup", "rejoin"], ["join-port"], ["save"], ["reload"]], launches.Select(l => l.Select(p => p.Name).ToArray()));
        Assert.Equal("save", launches[3][0].After);

        // Its references to the suite before are left as they are, for the values that launch reported.
        var plan = SuiteSelection.Compose("selected-4", launches[3], SuiteSelection.CoopSetup);
        var gold = plan.Steps.First(s => s.Name == "reload/sameHero");
        Assert.Equal("$save/me.heroName", gold.Args["heroName"]);
        Assert.Equal("$save/gold.value", gold.Args["expected"]);

        // Without the suite it continues, it is left out, saying why.
        var alone = TestSuites.LoadAll().Where(p => p.Name != "save");
        Assert.DoesNotContain(SuiteSelection.Select(alone, mods, false, null, false, notes, modules: ["session"]), p => p.Name == "reload");
        Assert.Contains(notes, n => n == "session/reload: runs after save, which this run does not include");
    }

    [Theory]
    [InlineData("""{ "api": 2, "name": "x", "mode": "singleplayer", "after": "y", "steps": [ { "id": "a", "side": "game" } ] }""", "needs \"mode\": \"coop\"")]
    [InlineData("""{ "api": 2, "name": "x", "mode": "coop", "after": "y", "world": "shared", "steps": [ { "id": "a", "side": "server" } ] }""", "takes no \"world\"")]
    [InlineData("""{ "api": 2, "name": "x", "mode": "coop", "steps": [ { "id": "a", "side": "server", "args": { "v": "$y/b.value" } } ] }""", "only the suite named in \"after\"")]
    public void A_continuing_suite_is_checked(string json, string expected)
    {
        var ex = Assert.Throws<FormatException>(() => TestPlan.Parse(json));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void A_suite_can_ask_for_a_new_player()
    {
        Assert.True(TestPlan.Parse("""{ "api": 2, "name": "j", "mode": "coop", "newPlayer": true, "steps": [ { "id": "a", "side": "server" } ] }""").NewPlayer);
        Assert.False(TestPlan.Parse("""{ "api": 2, "name": "k", "mode": "coop", "steps": [ { "id": "a", "side": "server" } ] }""").NewPlayer);
        // The suites that check the join and a player's own hero keep a world without the run's hero.
        Assert.True(TestSuites.Load("core").NewPlayer);
    }

    [Fact]
    public void A_runs_values_seed_the_next_launch()
    {
        var plan = TestPlan.Parse("""{ "api": 2, "name": "r", "mode": "coop", "after": "s", "steps": [ { "id": "a", "side": "server", "args": { "v": "$s/b.value" } } ] }""")
            with { Seed = new Dictionary<string, string> { ["s/b.value"] = "42" } };
        Assert.True(TestSequencer.TrySubstitute(plan.Steps[0].Args, plan.Seed, out var args, out _));
        Assert.Equal("42", args["v"]);
    }

    [Fact]
    public void Composing_prefixes_names_and_references_and_adds_each_suites_setup()
    {
        var a = TestPlan.Parse("""{ "name": "a", "steps": [ { "id": "x", "side": "game", "as": "me" }, { "id": "y", "side": "game", "args": { "n": "$me.heroName" } } ] }""");
        var b = TestPlan.Parse("""{ "name": "b", "steps": [ { "id": "x", "side": "game", "as": "me" } ] }""");
        var plan = SuiteSelection.Compose("selected", [a, b], (suite, i) => SuiteSelection.SinglePlayerSetup(suite, i, world: null));
        Assert.Equal(["a/world", "a/me", "a/y", "b/leave", "b/world", "b/pause", "b/me", "end/noErrors.game"], plan.Steps.Select(s => s.Name));
        Assert.Equal("true", plan.Steps[^1].Args["new"]);
        Assert.Equal("$a/me.heroName", plan.Steps[2].Args["n"]);
        Assert.Equal(SuiteSelection.RunWorld, plan.Steps[0].Args["name"]);
        Assert.Equal([["a"], ["b"]], plan.Worlds.Select(w => w.ToArray()));
        Assert.Equal("game.createWorld", plan.Steps[0].Id);
        Assert.Equal("game.loadSave", plan.Steps[4].Id);
        Assert.All(plan.Steps.Take(3), s => Assert.Equal("a", s.Suite));
    }

    private static TestPlan SpSuite(string name, string extra = "") =>
        TestPlan.Parse("{ \"api\": 2, \"name\": \"" + name + "\", \"mode\": \"singleplayer\"" + extra + ", \"steps\": [ { \"id\": \"a\", \"side\": \"game\" } ] }");

    [Fact]
    public void An_upgrade_suite_runs_once_on_each_kept_upgrade_world_of_its_mod_oldest_first()
    {
        var upgrade = SpSuite("upgrade", ", \"world\": \"upgrade\", \"requires\": [ \"ModularSmithing2\" ]");
        Assert.True(upgrade.OnUpgradeWorlds);
        Assert.Null(upgrade.NamedWorld);
        var worlds = new[] { "harness-vanilla", "upgrade-ModularSmithing2-v0.9.100", "upgrade-ModularSmithing2-v0.9.49", "upgrade-Retinues-v1.2" };
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["ModularSmithing2"] = "v0.9.50" };

        var picked = SuiteSelection.Select([upgrade, TestSuites.Load(SuiteSelection.CoreSuite)], mods, singlePlayer: true, onlyMod: null, withOthers: false, [], worlds: worlds);
        Assert.Equal(["core", "upgrade@v0.9.49", "upgrade@v0.9.100"], picked.Select(p => p.Name));
        Assert.Equal("upgrade-ModularSmithing2-v0.9.49", picked[1].NamedWorld);

        var notes = new List<string>();
        var none = SuiteSelection.Select([upgrade, TestSuites.Load(SuiteSelection.CoreSuite)], mods, singlePlayer: true, onlyMod: null, withOthers: false, notes, worlds: ["harness-vanilla"]);
        Assert.Equal(["core"], none.Select(p => p.Name));
        Assert.Contains(notes, n => n.StartsWith("upgrade: no upgrade world kept for ModularSmithing2", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("v1.5.7.125802", "v1.4.8", true)]
    [InlineData("v1.5.7", "v1.4.8", true)]
    [InlineData("v1.4.10", "v1.4.8", true)]      // by number, not by text
    [InlineData("v1.4.8.118999", "v1.4.8", false)] // a save's build number is the same game
    [InlineData("v1.4.8", "v1.5.7", false)]
    [InlineData("v1.3.15.110062", "v1.4.8", false)]
    [InlineData("e1.5.7", "v1.4.8", true)]
    [InlineData("", "v1.4.8", false)]           // unknown: the world runs
    [InlineData("v1.5.7", null, false)]
    [InlineData("not a version", "v1.4.8", false)]
    public void A_world_is_from_a_newer_game_by_major_minor_revision(string? saved, string? installed, bool newer) =>
        Assert.Equal(newer, SuiteSelection.NewerGame(saved, installed));

    [Fact]
    public void A_game_version_is_shown_without_its_build_number()
    {
        Assert.Equal("v1.5.7", SuiteSelection.ShortGameVersion("v1.5.7.125802"));
        Assert.Equal("v1.4.8", SuiteSelection.ShortGameVersion("v1.4.8"));
        Assert.Equal("odd", SuiteSelection.ShortGameVersion("odd"));
    }

    [Fact]
    public void An_upgrade_world_saved_on_a_newer_game_is_left_out_with_a_line()
    {
        var upgrade = SpSuite("upgrade", ", \"world\": \"upgrade\", \"requires\": [ \"ModularSmithing2\" ]");
        var mods = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["ModularSmithing2"] = "v0.9.50" };
        var worlds = new[] { "upgrade-ModularSmithing2-v0.9.48", "upgrade-ModularSmithing2-v0.9.49", "upgrade-ModularSmithing2-v0.9.50", "upgrade-ModularSmithing2-v0.9.51" };
        var savedOn = new Dictionary<string, string?>
        {
            ["upgrade-ModularSmithing2-v0.9.48"] = "v1.4.8.118999",  // same game: runs
            ["upgrade-ModularSmithing2-v0.9.49"] = "v1.5.7.125802",  // newer: left out
            ["upgrade-ModularSmithing2-v0.9.50"] = "v1.5.7",         // newer (from a note): left out
            ["upgrade-ModularSmithing2-v0.9.51"] = null,             // unknown: runs
        };

        var notes = new List<string>();
        var picked = SuiteSelection.Select([upgrade, TestSuites.Load(SuiteSelection.CoreSuite)], mods, singlePlayer: true, onlyMod: null, withOthers: false,
            notes, worlds: worlds, savedOn: w => savedOn[w], installedGame: "v1.4.8");
        Assert.Equal(["core", "upgrade@v0.9.48", "upgrade@v0.9.51"], picked.Select(p => p.Name));
        Assert.Equal(
            ["upgrade@v0.9.49: its world was saved on game v1.5.7, newer than the installed v1.4.8 (an older game crashes loading it)",
             "upgrade@v0.9.50: its world was saved on game v1.5.7, newer than the installed v1.4.8 (an older game crashes loading it)"],
            notes);

        // Every world newer: the suite is left out by those lines alone, not as if no world were kept.
        notes.Clear();
        var none = SuiteSelection.Select([upgrade, TestSuites.Load(SuiteSelection.CoreSuite)], mods, singlePlayer: true, onlyMod: null, withOthers: false,
            notes, worlds: worlds[1..3], savedOn: w => savedOn[w], installedGame: "v1.4.8");
        Assert.Equal(["core"], none.Select(p => p.Name));
        Assert.Equal(2, notes.Count);
        Assert.DoesNotContain(notes, n => n.Contains("no upgrade world kept", StringComparison.Ordinal));

        // On the newer game itself, or with the installed game unknown, they all run.
        Assert.Equal(4, SuiteSelection.UpgradeWorlds(upgrade, worlds, w => savedOn[w], "v1.5.7").Count);
        Assert.Equal(4, SuiteSelection.UpgradeWorlds(upgrade, worlds, w => savedOn[w], installedGame: null).Count);
    }

    [Fact]
    public void A_kept_worlds_game_version_comes_from_its_save_header_else_its_note()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ml-savedon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            static void Save(string path, string header)
            {
                var json = System.Text.Encoding.UTF8.GetBytes(header);
                using var fs = File.Create(path);
                fs.Write(BitConverter.GetBytes(json.Length));
                fs.Write(json);
                fs.Write(new byte[16]);
            }
            Save(Path.Combine(dir, "a.sav"), """{"List":{"ApplicationVersion":"v1.5.7.125802","Modules":"Native"}}""");
            File.WriteAllText(Path.Combine(dir, "a.json"), """{ "versions": { "game": { "game": "v1.4.8" } } }""");
            Save(Path.Combine(dir, "b.sav"), """{"List":{"Modules":"Native"}}""");
            File.WriteAllText(Path.Combine(dir, "b.json"), """{ "versions": { "game": { "modderlords": "0.1.54", "game": "v1.5.7" } } }""");
            Save(Path.Combine(dir, "c.sav"), """{"List":{"Modules":"Native"}}""");
            Save(Path.Combine(dir, "d.sav"), """{"List":{"Modules":"Native"}}""");
            File.WriteAllText(Path.Combine(dir, "d.json"), """{ "Players": [] }""");
            File.WriteAllText(Path.Combine(dir, "d.kept.json"), """{ "versions": { "game": { "game": "v1.5.6" } } }""");

            Assert.Equal("v1.5.6", ModderLords.Coop.Testing.InGameTestRun.WorldSavedOn(dir, "d"));
            Assert.Equal("v1.5.7.125802", ModderLords.Coop.Testing.InGameTestRun.WorldSavedOn(dir, "a"));
            Assert.Equal("v1.5.7", ModderLords.Coop.Testing.InGameTestRun.WorldSavedOn(dir, "b"));
            Assert.Null(ModderLords.Coop.Testing.InGameTestRun.WorldSavedOn(dir, "c"));
            Assert.Null(ModderLords.Coop.Testing.InGameTestRun.WorldSavedOn(dir, "missing"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void An_upgrade_suite_is_single_player_only_for_now()
    {
        var ex = Assert.Throws<FormatException>(() => BothSuite("upgrade", ", \"world\": \"upgrade\""));
        Assert.Contains("single player only", ex.Message);
    }

    [Fact]
    public void A_manual_suite_runs_only_when_named()
    {
        var keep = SpSuite("keep-world", ", \"manual\": true");
        Assert.True(keep.Manual);
        var notes = new List<string>();
        var picked = SuiteSelection.Select([keep, TestSuites.Load(SuiteSelection.CoreSuite)], new Dictionary<string, string?>(), singlePlayer: true, onlyMod: null, withOthers: false, notes);
        Assert.Equal(["core"], picked.Select(p => p.Name));
        Assert.Contains(notes, n => n.StartsWith("keep-world: runs only when named", StringComparison.Ordinal));
    }

    [Fact]
    public void A_suite_with_its_own_world_loads_it_in_single_player()
    {
        var core = SpSuite("core");
        var onUpgrade = SpSuite("upgrade") with { Name = "upgrade@v0.9.49", World = "upgrade-ModularSmithing2-v0.9.49" };
        var fresh = SpSuite("fresh");
        var plan = SuiteSelection.Compose("selected", [core, onUpgrade, fresh], (suite, i) => SuiteSelection.SinglePlayerSetup(suite, i, world: null));
        var loads = plan.Steps.Where(s => s.Id is "game.loadSave" or "game.createWorld").Select(s => s.Args["name"]).ToList();
        Assert.Equal([SuiteSelection.RunWorld, "mltest-upgrade-ModularSmithing2-v0.9.49", SuiteSelection.RunWorld], loads);

        // Named alone, it starts on its own world.
        var alone = SuiteSelection.SinglePlayerSetup(onUpgrade, 0, world: null);
        Assert.Equal("game.loadSave", alone.Single().Id);
        Assert.Equal("mltest-upgrade-ModularSmithing2-v0.9.49", alone.Single().Args["name"]);
    }

    [Fact]
    public void A_coop_launch_starts_on_its_suites_own_world()
    {
        var options = new ModderLords.Coop.Testing.InGameTestOptions { ProfileName = "p", World = "run-world" };
        var plain = TestPlan.Parse("""{ "api": 2, "name": "plain", "mode": "coop", "steps": [ { "id": "x", "side": "server" } ] }""");
        var own = plain with { Name = "own", World = "retinues-hosted" };

        Assert.Equal("retinues-hosted", ModderLords.Coop.Testing.InGameTestRun.ForLaunch(options, [own]).World);
        Assert.Equal("run-world", ModderLords.Coop.Testing.InGameTestRun.ForLaunch(options, [plain]).World);
        Assert.Equal("run-world", ModderLords.Coop.Testing.InGameTestRun.ForLaunch(options, [plain with { World = TestPlan.SharedWorld }]).World);

        // Nor does it start from the run's hero save, which is a copy of the run's world.
        Assert.False(ModderLords.Coop.Testing.InGameTestRun.StartsOnRunWorld([own]));
        Assert.True(ModderLords.Coop.Testing.InGameTestRun.StartsOnRunWorld([plain]));
        Assert.False(ModderLords.Coop.Testing.InGameTestRun.StartsOnRunWorld([plain with { NewPlayer = true }]));
        Assert.False(ModderLords.Coop.Testing.InGameTestRun.StartsOnRunWorld([plain with { After = "own" }]));
    }

    [Fact]
    public void A_hero_save_serves_later_runs_until_what_it_was_made_from_changes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ml-hero-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string World(string name) { var f = Path.Combine(dir, name + ".sav"); File.WriteAllText(f, name); File.WriteAllText(Path.ChangeExtension(f, ".json"), "{}"); return f; }
            var world = World("world");
            string? Key(string game = "v1.5.7", string mod = "v1.0.0", string account = "1") => ModderLords.Coop.Testing.HeroWorldCache.Key(
                world, game, "1.0", ["A", "B"], new Dictionary<string, string?> { ["A"] = mod, ["B"] = null, ["NavalDLC"] = "v1" }, [account]);
            var cache = new ModderLords.Coop.Testing.HeroWorldCache(Path.Combine(dir, "hero-worlds"), "world");

            // The first small run only asks; the next one is told to make the save.
            Assert.False(cache.AskedBefore(Key()));
            Assert.True(cache.AskedBefore(Key()));
            Assert.False(cache.AskedBefore(Key(mod: "v1.0.1")));

            Assert.Null(cache.Find(Key()));
            Assert.True(cache.Keep(World("hero"), Key()));
            Assert.Equal("hero", File.ReadAllText(cache.Find(Key())!));
            Assert.Null(cache.Find(Key(game: "v1.5.8")));
            Assert.Null(cache.Find(Key(mod: "v1.0.1")));
            Assert.Null(cache.Find(Key(account: "2")));
            File.WriteAllText(world, "another world");
            Assert.Null(cache.Find(Key()));
            File.WriteAllText(world, "world");
            Assert.NotNull(cache.Find(Key()));
            cache.Drop();
            Assert.Null(cache.Find(Key()));
            // No world yet (it is generated on the first run): nothing to match.
            File.Delete(world);
            Assert.Null(Key());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_new_player_launch_on_the_run_world_has_its_test_players_taken_out()
    {
        var plain = TestPlan.Parse("""{ "api": 2, "name": "plain", "mode": "coop", "steps": [ { "id": "x", "side": "server" } ] }""");
        var fresh = plain with { Name = "fresh", NewPlayer = true };

        Assert.True(ModderLords.Coop.Testing.InGameTestRun.StartsAsNewPlayer([fresh]));
        // A shared newPlayer suite makes its whole launch one.
        Assert.True(ModderLords.Coop.Testing.InGameTestRun.StartsAsNewPlayer([plain, fresh with { World = TestPlan.SharedWorld }]));
        Assert.False(ModderLords.Coop.Testing.InGameTestRun.StartsAsNewPlayer([plain]));
        // A suite's own world, or a kept one, keeps its players: session/takeover-reload needs the taken-over hero back.
        Assert.False(ModderLords.Coop.Testing.InGameTestRun.StartsAsNewPlayer([fresh with { World = "takeover-again" }]));
        Assert.False(ModderLords.Coop.Testing.InGameTestRun.StartsAsNewPlayer([fresh with { After = "save" }]));
        // The profile's save is never run in place.
        Assert.Equal("mltest-own-mltest-coop018", ModderLords.Coop.Testing.InGameTestRun.OwnSaveCopy("mltest-coop018"));
    }

    [Fact]
    public void A_new_player_who_made_no_character_fails_the_launch()
    {
        var report = new TestReport
        {
            Suite = "selected", RunId = "run1", Started = DateTimeOffset.Now,
            Steps = [new StepReport { Index = 3, Step = "game.whoAmI", Side = "client:1", Outcome = CoreOutcome.Pass, Suite = "new-player-setup" }],
        };
        var failed = ModderLords.Coop.Testing.InGameTestRun.NewPlayerCheck(report, gameLogSeen: true, characterStarted: false);
        Assert.NotNull(failed);
        Assert.Equal(CoreOutcome.Fail, failed!.Outcome);
        Assert.Equal(4, failed.Index);
        Assert.False((report with { Steps = [.. report.Steps, failed] }).Passed);

        Assert.Null(ModderLords.Coop.Testing.InGameTestRun.NewPlayerCheck(report, gameLogSeen: true, characterStarted: true));
        // Without the game's log there is no telling.
        Assert.Null(ModderLords.Coop.Testing.InGameTestRun.NewPlayerCheck(report, gameLogSeen: false, characterStarted: false));
    }

    [Fact]
    public void A_kept_world_is_copied_from_the_games_saves_with_a_note()
    {
        var root = Path.Combine(Path.GetTempPath(), "ml-keep-" + Guid.NewGuid().ToString("N"));
        var saves = Path.Combine(root, "saves");
        var worlds = Path.Combine(root, "worlds");
        Directory.CreateDirectory(saves);
        try
        {
            File.WriteAllText(Path.Combine(saves, "mltest-keep-upgrade-ModularSmithing2-v0.9.49.sav"), "save bytes");
            StepReport Step(CoreOutcome outcome, string world) => new()
            {
                Index = 0, Step = "keep", Side = "game", Outcome = outcome, Suite = "keep-world",
                Values = new Dictionary<string, string> { ["keptSave"] = "mltest-keep-" + world, ["keptWorld"] = world },
            };
            var report = new TestReport
            {
                Suite = "selected", RunId = "run1", Started = DateTimeOffset.Now,
                Steps = [Step(CoreOutcome.Pass, "upgrade-ModularSmithing2-v0.9.49"), Step(CoreOutcome.Fail, "upgrade-ModularSmithing2-v0.9.50")],
            };
            // Left from a world this one replaces: Coop's session file, or a note from before it was .kept.json.
            Directory.CreateDirectory(worlds);
            File.WriteAllText(Path.Combine(worlds, "upgrade-ModularSmithing2-v0.9.49.json"), "{}");
            var said = ModderLords.Coop.Testing.InGameTestRun.KeepWorlds(report, saves, worlds);
            Assert.Single(said);
            Assert.Equal("save bytes", File.ReadAllText(Path.Combine(worlds, "upgrade-ModularSmithing2-v0.9.49.sav")));
            Assert.Contains("run1", File.ReadAllText(Path.Combine(worlds, "upgrade-ModularSmithing2-v0.9.49.kept.json")));
            Assert.False(File.Exists(Path.Combine(worlds, "upgrade-ModularSmithing2-v0.9.49.json")));
            Assert.False(File.Exists(Path.Combine(worlds, "upgrade-ModularSmithing2-v0.9.50.sav")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Every_suites_error_patterns_reach_every_error_check()
    {
        var a = TestPlan.Parse("""{ "api": 2, "name": "a", "mode": "coop", "errorPatterns": [ "\\[MSmith\\].*failed" ], "steps": [ { "id": "game.noErrors", "side": "server" } ] }""");
        var b = TestPlan.Parse("""{ "api": 2, "name": "b", "mode": "coop", "errorPatterns": [ "Armor broke" ], "steps": [ { "id": "x", "side": "client:1" } ] }""");
        var plan = SuiteSelection.Compose("selected", [a, b], (_, _) => []);
        var checks = plan.Steps.Where(s => s.Id == "game.noErrors").ToList();
        Assert.Equal(["a/game.noErrors", "end/noErrors.server", "end/noErrors.client:1"], checks.Select(s => s.Name));
        Assert.All(checks, s => Assert.Equal("""["\\[MSmith\\].*failed","Armor broke"]""", s.Args["patterns"]));
    }

    [Fact]
    public void A_bad_error_pattern_is_caught_when_the_suite_loads()
    {
        var ex = Assert.Throws<FormatException>(() => TestPlan.Parse("""{ "api": 2, "name": "t", "errorPatterns": [ "([" ], "steps": [ { "id": "a", "side": "server" } ] }"""));
        Assert.Contains("not a regular expression", ex.Message);
    }

    [Theory]
    [InlineData("[MSmith] catalog load failed: stat 'ammo.missile_speed' not allowed", "", true)]
    [InlineData("Exception while loading the armour catalog", "", true)]
    [InlineData("You have gained 5 renown", "", false)]
    [InlineData("Unfailing loyalty", "", false)]
    [InlineData("Armor broke in two", "[\"Armor broke\"]", true)]
    [InlineData("Armor broke in two", "Armor broke", true)]
    // A count of none is not an error; a count of some is. MS2 shows the first after every load.
    [InlineData("[MSmith] Rehydrated 0 crafted item(s) on load, 0 failed.", "", false)]
    [InlineData("[MSmith] Rehydrated 3 crafted item(s) on load, 1 failed.", "", true)]
    [InlineData("Loaded with no errors", "", false)]
    [InlineData("0 failed, but an exception was thrown", "", true)]
    // The run closes each game without TAOM's clean exit, so TAOM offers a bug report on the next launch: not an error.
    [InlineData("17:04:23 pop-up: TAOM: the last game ended unexpectedly: Your last game closed without TAOM's normal shutdown. That happens after a crash", "", false)]
    [InlineData("17:04:23 pop-up: TAOM: something else crashed", "", true)]
    public void On_screen_errors_match_the_default_words_and_a_suites_own_patterns(string message, string extra, bool isError) =>
        Assert.Equal(isError, ModderLords.Testing.ErrorPatterns.Matches([message], ModderLords.Testing.ErrorPatterns.From(extra)).Count == 1);

    // pax-coop makes the server refuse a craft on purpose; coop-craft's "host denied craft" pattern reaches its check too.
    [Theory]
    [InlineData("23:32:32 message: [MSmith:Coop] host denied craft: catalog/config mismatch (host 3eb5, client a311)", "[\"host denied craft: catalog/config mismatch\"]", false)]
    [InlineData("23:32:32 message: [MSmith:Coop] host denied craft: recipe fingerprint mismatch.", "[\"host denied craft: catalog/config mismatch\"]", true)]
    [InlineData("23:32:32 message: [MSmith:Coop] host denied craft: catalog/config mismatch (host 3eb5, client a311)", "", true)]
    public void A_check_leaves_out_the_messages_its_suite_expects(string message, string except, bool isError) =>
        Assert.Equal(isError, ModderLords.Testing.ErrorPatterns.Matches([message], ModderLords.Testing.ErrorPatterns.From("[\"host denied craft\"]"), except).Count == 1);

    [Fact]
    public void A_single_player_suite_runs_on_the_game_alone()
    {
        var plan = TestSuites.Load("sp-world");
        Assert.Equal(["game"], plan.Sides);
        Assert.True(plan.SinglePlayer);
        Assert.Equal(0, plan.Clients);
    }

    [Fact]
    public void Numbers_in_args_travel_as_text_and_references_are_kept()
    {
        var plan = TestPlan.Parse("""
            { "name": "t", "steps": [
              { "id": "a", "side": "server", "args": { "n": 5, "flag": true } },
              { "id": "b", "side": "client:1", "args": { "x": "$a.value" } } ] }
            """);
        Assert.Equal("5", plan.Steps[0].Args["n"]);
        Assert.Equal("true", plan.Steps[0].Args["flag"]);
        Assert.Equal("$a.value", plan.Steps[1].Args["x"]);
    }

    [Theory]
    [InlineData("""{ "name": "t", "steps": [ { "id": "a", "side": "client" } ] }""", "client:N")]
    [InlineData("""{ "name": "t", "steps": [ { "compare": "a", "sides": ["server"] } ] }""", "two or more")]
    [InlineData("""{ "name": "t", "steps": [ { "id": "a", "side": "server", "args": { "x": "$b.value" } } ] }""", "not an earlier step")]
    [InlineData("""{ "api": 3, "name": "t", "steps": [ { "id": "a", "side": "server" } ] }""", "v3")]
    [InlineData("""{ "name": "t", "steps": [] }""", "no steps")]
    [InlineData("""{ "name": "t", "steps": [ { "side": "server" } ] }""", "neither")]
    [InlineData("""{ "name": "t", "steps": [ { "id": "a", "side": "game" }, { "id": "b", "side": "server" } ] }""", "one or the other")]
    [InlineData("""{ "name": "t", "mode": "coop", "steps": [ { "id": "a", "side": "server" } ] }""", "need \"api\": 2")]
    [InlineData("""{ "api": 2, "name": "t", "mode": "both", "steps": [ { "id": "a", "side": "server" } ] }""", "names \"game\" and \"player\"")]
    [InlineData("""{ "api": 2, "name": "t", "mode": "coop", "steps": [ { "id": "a", "side": "player" } ] }""", "not \"player\"")]
    [InlineData("""{ "api": 2, "name": "t", "mode": "coop", "steps": [ { "id": "a", "side": "server", "mode": "coop" } ] }""", "belongs to a suite")]
    [InlineData("""{ "api": 2, "name": "t", "mode": "sometimes", "steps": [ { "id": "a", "side": "server" } ] }""", "singleplayer, coop or both")]
    [InlineData("""{ "api": 2, "name": "t", "requires": [ { "id": "X", "version": ">=abc" } ], "steps": [ { "id": "a", "side": "server" } ] }""", "not a version")]
    public void A_bad_suite_names_its_problem(string json, string expected)
    {
        var ex = Assert.Throws<FormatException>(() => TestPlan.Parse(json));
        Assert.Contains(expected, ex.Message);
    }

    [Theory]
    [InlineData("$me.hero", "me", "hero")]
    [InlineData("$stash.deposit.value", "stash.deposit", "value")]
    public void A_reference_splits_at_the_last_dot(string value, string step, string key)
    {
        Assert.Equal((step, key), TestPlan.Reference(value));
    }

    [Theory]
    [InlineData("hero")]
    [InlineData("$nodot")]
    [InlineData("$a.")]
    public void Plain_values_are_not_references(string value) => Assert.Null(TestPlan.Reference(value));
}

/// <summary>The waits a step yields, against a clock the test moves.</summary>
public class StepRunnerTests
{
    private static readonly DateTime T0 = new(2026, 11, 6, 12, 0, 0, DateTimeKind.Utc);

    private static StepRunner Runner(StepBody body, TimeSpan? timeout = null) =>
        new(body, new StepContext("s", "client:1", new Dictionary<string, string> { ["n"] = "3" }, new Dictionary<string, object?>(), (_, _) => { }),
            T0, timeout ?? TimeSpan.FromSeconds(60));

    [Fact]
    public void A_step_that_returns_passes_and_keeps_its_values()
    {
        var runner = Runner(ctx => Once(() => ctx.Report("value", ctx.ArgInt("n") * 2)));
        var end = Run(runner, 1);
        Assert.True(end!.Passed);
        Assert.Equal("6", runner.Context.Values["value"]);
    }

    [Fact]
    public void A_failed_assert_fails_with_its_message_alone()
    {
        var end = Run(Runner(ctx => Once(() => ctx.Assert(false, "stash holds 10, expected 5"))), 1);
        Assert.False(end!.Passed);
        Assert.Equal("stash holds 10, expected 5", end.Message);
    }

    [Fact]
    public void An_exception_fails_the_step_with_its_type()
    {
        var end = Run(Runner(_ => Once(() => throw new InvalidOperationException("boom"))), 1);
        Assert.Equal("InvalidOperationException: boom", end!.Message);
    }

    [Fact]
    public void A_missing_argument_fails_by_name()
    {
        var end = Run(Runner(ctx => Once(() => ctx.Arg("town"))), 1);
        Assert.Contains("'town'", end!.Message);
    }

    [Fact]
    public void Until_resumes_when_the_condition_holds_and_fails_on_its_own_timeout()
    {
        var ready = false;
        var runner = Runner(ctx => Yield(ctx.Until(() => ready, "the map", TimeSpan.FromSeconds(10))));
        Assert.Null(runner.Tick(T0));
        Assert.Null(runner.Tick(T0.AddSeconds(5)));
        ready = true;
        Assert.True(Tick(runner, T0.AddSeconds(6))!.Passed);

        var never = Runner(ctx => Yield(ctx.Until(() => false, "the map", TimeSpan.FromSeconds(10))));
        never.Tick(T0);
        Assert.Null(never.Tick(T0.AddSeconds(10)));
        Assert.Equal("timed out waiting for the map", never.Tick(T0.AddSeconds(11))!.Message);
    }

    [Fact]
    public void Settled_waits_until_the_value_has_stopped_changing()
    {
        var value = 0;
        var runner = Runner(ctx => Yield(ctx.Settled(() => value, "the stash", quiet: TimeSpan.FromSeconds(2))));
        runner.Tick(T0);
        Assert.Null(runner.Tick(T0.AddSeconds(1.5)));
        value = 5;                                              // a sync still arriving restarts the quiet period
        Assert.Null(runner.Tick(T0.AddSeconds(2.5)));
        Assert.Null(runner.Tick(T0.AddSeconds(4)));
        Assert.True(Tick(runner, T0.AddSeconds(4.6))!.Passed);
    }

    [Fact]
    public void Settled_with_an_expected_value_waits_for_that_value_then_quiet()
    {
        var value = 10;
        var runner = Runner(ctx => Yield(ctx.Settled(() => value, "the stash", expected: 5, timeout: TimeSpan.FromSeconds(30))));
        runner.Tick(T0);
        Assert.Null(runner.Tick(T0.AddSeconds(5)));             // stable, but wrong
        value = 5;
        Assert.Null(runner.Tick(T0.AddSeconds(6)));
        Assert.True(Tick(runner, T0.AddSeconds(8.1))!.Passed);

        var wrong = Runner(ctx => Yield(ctx.Settled(() => 10, "the stash", expected: 5, timeout: TimeSpan.FromSeconds(30))));
        wrong.Tick(T0);
        Assert.Equal("timed out waiting for the stash to be 5", wrong.Tick(T0.AddSeconds(31))!.Message);
    }

    [Fact]
    public void The_steps_own_timeout_ends_any_wait()
    {
        var runner = Runner(ctx => Yield(ctx.Until(() => false, "a reply")), TimeSpan.FromSeconds(5));
        runner.Tick(T0);
        Assert.Equal("the step timed out waiting for a reply", runner.Tick(T0.AddSeconds(6))!.Message);
    }

    [Fact]
    public void Yielding_null_waits_exactly_one_tick()
    {
        var steps = 0;
        var runner = Runner(_ => Frames(() => steps++));
        Assert.Null(runner.Tick(T0));
        Assert.Equal(1, steps);
        Assert.Null(runner.Tick(T0));
        Assert.Equal(2, steps);
    }

    private static IEnumerable<StepWait?> Once(Action action) { action(); yield break; }
    private static IEnumerable<StepWait?> Yield(StepWait wait) { yield return wait; }
    private static IEnumerable<StepWait?> Frames(Action each) { while (true) { each(); yield return null; } }

    private static StepEnd? Run(StepRunner runner, int ticks)
    {
        StepEnd? end = null;
        for (int i = 0; i < ticks + 1 && end is null; i++) end = runner.Tick(T0);
        return end;
    }

    /// <summary>Ticks once at <paramref name="now"/>, and once more if that resumed the step (which then returns).</summary>
    private static StepEnd? Tick(StepRunner runner, DateTime now) => runner.Tick(now) ?? runner.Tick(now);
}

/// <summary>
/// The launcher's sequencer against the real in-game agent, through a real run folder: both ends of the file protocol,
/// with no game. The registry is static, so these run one at a time.
/// </summary>
[Collection(nameof(InGameTests))]
public sealed class TestSequencerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-test-harness-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, int> _stash = new() { ["server"] = 0, ["client:1"] = 0, ["game"] = 0 };

    public TestSequencerTests()
    {
        InGameTests.Clear();
        InGameTests.Register("stash.deposit", StepSide.Client, ctx => Do(() => { _stash["server"] += ctx.ArgInt("count"); _stash[ctx.Side] += ctx.ArgInt("count"); ctx.Report("value", _stash[ctx.Side]); }));
        InGameTests.Register("stash.count", StepSide.Any, ctx => Do(() => ctx.Report("value", _stash[ctx.Side])));
        InGameTests.Register("stash.double", StepSide.Client, ctx => Do(() => _stash[ctx.Side] *= 2));
        InGameTests.Register("check", StepSide.Any, ctx => Do(() => ctx.Assert(ctx.Arg("got") == ctx.Arg("want"), $"got {ctx.Arg("got")}, want {ctx.Arg("want")}")));
        InGameTests.Register("fail", StepSide.Any, ctx => Do(() => ctx.Assert(false, "broken upstream")));
        InGameTests.Register("hang", StepSide.Any, ctx => Hang(ctx));
        InGameTests.Register("game.noErrors", StepSide.Any, ctx => Do(() => ctx.Report("value", "none")));
    }

    public void Dispose()
    {
        InGameTests.Clear();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void A_control_line_read_in_the_middle_of_a_character_keeps_the_character()
    {
        // The agent can read control.jsonl while the launcher is still writing a line; a read ending between the two
        // bytes of 'é' must not turn it into replacement characters.
        InGameTests.Register("echo", StepSide.Any, ctx => Do(() => ctx.Report("value", ctx.Arg("name"))));
        var folder = Directory.CreateDirectory(Path.Combine(_root, "split")).FullName;
        File.WriteAllText(Path.Combine(folder, "run.json"), """{"api":1,"runId":"r","suite":"t","token":"tok"}""");
        var control = Path.Combine(folder, "control.jsonl");
        File.WriteAllText(control, "");
        var agent = new TestAgent(TestRunSwitch.Parse(folder + "|server|tok")!, _ => { });
        var line = System.Text.Encoding.UTF8.GetBytes("""{"op":"step","seq":1,"side":"server","step":"echo","args":{"name":"Renée"},"timeoutMs":5000}""" + "\n");
        var cut = Array.IndexOf(line, (byte)0xC3) + 1;   // inside the two bytes of 'é'

        using (var s = new FileStream(control, FileMode.Append)) s.Write(line, 0, cut);
        agent.Tick(DateTime.UtcNow);
        using (var s = new FileStream(control, FileMode.Append)) s.Write(line, cut, line.Length - cut);
        for (int i = 0; i < 5; i++) agent.Tick(DateTime.UtcNow);

        var result = File.ReadAllLines(Path.Combine(folder, TestAgent.ResultsFile("server"))).Last();
        Assert.Contains("\"value\":\"Renée\"", result);
    }

    [Fact]
    public async Task A_single_player_game_runs_server_and_client_steps_alike()
    {
        // The game is both the world and the player: a Server step and a Client step both run there.
        InGameTests.Register("world.change", StepSide.Server, ctx => Do(() => ctx.Report("value", "changed")));
        var report = await Run("""
            { "name": "t", "steps": [
              { "id": "world.change", "side": "game", "as": "change" },
              { "id": "stash.double", "side": "game" },
              { "id": "check", "side": "game", "args": { "got": "$change.value", "want": "changed" } } ] }
            """);
        Assert.True(report.Passed, report.ToText());
    }

    [Fact]
    public async Task Values_flow_between_sides_and_a_compare_passes_when_both_agree()
    {
        var report = await Run("""
            { "name": "t", "steps": [
              { "id": "stash.deposit", "side": "client:1", "as": "deposit", "args": { "count": 5 } },
              { "id": "check", "side": "server", "args": { "got": "$deposit.value", "want": "5" } },
              { "compare": "stash.count", "sides": ["server", "client:1"] } ] }
            """);
        Assert.True(report.Passed, report.ToText());
        Assert.Equal("all read 5", report.Steps[2].Message);
        Assert.Equal("5", report.Steps[2].Values["value@server"]);
    }

    [Fact]
    public async Task A_compare_fails_when_the_sides_disagree_and_later_steps_are_skipped()
    {
        var report = await Run("""
            { "name": "t", "steps": [
              { "id": "stash.deposit", "side": "client:1", "args": { "count": 5 } },
              { "id": "stash.double", "side": "client:1" },
              { "compare": "stash.count", "sides": ["server", "client:1"] },
              { "id": "stash.count", "side": "server" } ] }
            """);
        Assert.False(report.Passed);
        Assert.Equal(CoreOutcome.Fail, report.Steps[2].Outcome);
        Assert.Equal("the sides disagree: server 5, client:1 10", report.Steps[2].Message);
        Assert.Equal(CoreOutcome.Skipped, report.Steps[3].Outcome);
    }

    [Fact]
    public async Task A_failure_skips_the_rest_of_its_suite_and_the_next_suite_still_runs()
    {
        var a = TestPlan.Parse("""{ "name": "a", "steps": [ { "id": "fail", "side": "server" }, { "id": "stash.count", "side": "server" } ] }""");
        var b = TestPlan.Parse("""{ "name": "b", "steps": [ { "id": "stash.count", "side": "server" } ] }""");
        var report = await Run(SuiteSelection.Compose("selected", [a, b], (_, _) => []));
        // The closing on-screen error check runs last, whatever failed before it.
        Assert.Equal([CoreOutcome.Fail, CoreOutcome.Skipped, CoreOutcome.Pass, CoreOutcome.Pass], report.Steps.Select(s => s.Outcome));
        Assert.Equal([("a", false), ("b", true), ("end", true)], report.Suites);
        Assert.Contains("suites: a FAIL, b PASS, end PASS", report.ToText());
    }

    [Fact]
    public async Task The_report_says_which_suites_shared_a_world()
    {
        var a = TestPlan.Parse("""{ "name": "a", "steps": [ { "id": "stash.count", "side": "server" } ] }""");
        var b = TestPlan.Parse("""{ "name": "b", "world": "shared", "steps": [ { "id": "stash.count", "side": "server" } ] }""");
        var c = TestPlan.Parse("""{ "name": "c", "steps": [ { "id": "stash.count", "side": "server" } ] }""");
        var report = await Run(SuiteSelection.Compose("selected", [a, b, c], (_, _) => []));
        Assert.Equal([["a", "b"], ["c"]], report.Worlds.Select(w => w.ToArray()));
        Assert.Contains("world 1: a, b (shared)", report.ToText());
        Assert.Contains("world 2: c" + Environment.NewLine, report.ToText());
    }

    [Fact]
    public async Task A_module_dll_is_skipped_on_a_side_without_its_mod()
    {
        var plan = TestPlan.Parse("""{ "name": "t", "steps": [ { "id": "stash.count", "side": "server" } ] }""")
            with { Loads = [new ModuleLoad("smithing", Path.Combine(_root, "missing.dll"), "ModderLords.Tests.Smithing.Steps", ["ModularSmithing2"])] };
        var report = await Run(plan);
        Assert.True(report.Passed, report.ToText());
        Assert.Contains("server: test module smithing not loaded here: this game has no ModularSmithing2", report.Notes);
    }

    [Fact]
    public async Task A_module_dll_that_will_not_load_stops_the_run_before_any_step()
    {
        var plan = TestPlan.Parse("""{ "name": "t", "steps": [ { "id": "stash.count", "side": "server" } ] }""")
            with { Loads = [new ModuleLoad("smithing", Path.Combine(_root, "missing.dll"), "ModderLords.Tests.Smithing.Steps", [])] };
        var report = await Run(plan);
        Assert.Equal(CoreOutcome.Skipped, report.Steps[0].Outcome);
        Assert.Contains(report.Notes, n => n.StartsWith("server could not load a test module: smithing: missing.dll", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Known_failures_do_not_fail_the_run_and_unexpected_passes_do()
    {
        var known = await Run("""
            { "name": "t", "steps": [
              { "id": "fail", "side": "server", "knownFailing": "https://example.invalid/1" },
              { "id": "stash.count", "side": "server" } ] }
            """);
        Assert.True(known.Passed, known.ToText());
        Assert.Equal(CoreOutcome.KnownFail, known.Steps[0].Outcome);
        Assert.Equal(CoreOutcome.Pass, known.Steps[1].Outcome);

        var fixedUpstream = await Run("""{ "name": "t", "steps": [ { "id": "stash.count", "side": "server", "knownFailing": "https://example.invalid/1" } ] }""");
        Assert.False(fixedUpstream.Passed);
        Assert.Equal(CoreOutcome.UnexpectedPass, fixedUpstream.Steps[0].Outcome);
    }

    [Fact]
    public async Task ContinueOnFail_runs_the_next_step()
    {
        var report = await Run("""
            { "name": "t", "steps": [
              { "id": "fail", "side": "client:1", "continueOnFail": true },
              { "id": "stash.count", "side": "client:1" } ] }
            """);
        Assert.Equal(CoreOutcome.Fail, report.Steps[0].Outcome);
        Assert.Equal("broken upstream", report.Steps[0].Message);
        Assert.Equal(CoreOutcome.Pass, report.Steps[1].Outcome);
    }

    [Fact]
    public async Task A_step_no_game_has_is_found_before_anything_runs()
    {
        var report = await Run("""
            { "name": "t", "steps": [
              { "id": "stash.deposit", "side": "client:1", "args": { "count": 5 } },
              { "id": "stash.deposit", "side": "server", "args": { "count": 5 } },
              { "id": "nope", "side": "server" } ] }
            """);
        Assert.All(report.Steps, s => Assert.Equal(CoreOutcome.Skipped, s.Outcome));
        Assert.Contains("stash.deposit on server, nope on server", report.Notes[0]);
        Assert.Equal(0, _stash["client:1"]);
    }

    [Fact]
    public async Task A_game_that_stops_answering_is_reported_as_no_result()
    {
        var report = await Run("""{ "name": "t", "steps": [ { "id": "hang", "side": "server", "timeoutSeconds": 0.2 } ] }""", stopAgents: true);
        Assert.Equal(CoreOutcome.NoResult, report.Steps[0].Outcome);
        Assert.Contains("crashed or hung", report.Steps[0].Message);
    }

    [Fact]
    public async Task A_step_the_game_times_out_is_a_failure_not_a_missing_result()
    {
        // A long grace: the game's own timeout report must win however slowly a busy CI runner ticks the agent.
        // The sequencer stops waiting as soon as that report arrives, so this costs no time.
        var report = await Run("""{ "name": "t", "steps": [ { "id": "hang", "side": "client:1", "timeoutSeconds": 0.3 } ] }""",
            grace: TimeSpan.FromSeconds(10));
        Assert.Equal(CoreOutcome.Fail, report.Steps[0].Outcome);
        Assert.Contains("timed out", report.Steps[0].Message);
    }

    [Fact]
    public async Task A_game_started_for_another_run_refuses_it()
    {
        var report = await Run("""{ "name": "t", "steps": [ { "id": "stash.count", "side": "server" } ] }""", token: "not-the-token");
        Assert.All(report.Steps, s => Assert.Equal(CoreOutcome.Skipped, s.Outcome));
        Assert.Contains("refused the run", report.Notes[0]);
    }

    [Theory]
    [InlineData(new[] { "/autoconnect", "127.0.0.1:4200", "/modderlords-test", "C:\\runs\\r1|client:1|abc" }, null, false, "client:1")]
    [InlineData(new string[0], "C:\\runs\\r1|server|abc", true, "server")]
    [InlineData(new[] { "/modderlords-test", "C:\\runs\\r1|game|abc" }, null, false, "game")]
    [InlineData(new string[0], "C:\\runs\\r1|server|abc", false, null)]     // the environment counts on the server only
    [InlineData(new[] { "/modderlords-test", "C:\\runs\\r1|client|abc" }, null, false, null)]
    [InlineData(new[] { "/modderlords-test", "C:\\runs\\r1|client:1" }, null, false, null)]
    public void The_switch_is_read_from_the_right_place(string[] args, string? env, bool isServer, string? side)
    {
        Assert.Equal(side, TestRunSwitch.From(args, env, isServer)?.Side);
    }

    /// <summary>
    /// TestPlayerId (a Harmony patch on Coop's player id, shipped in ModderLords.CompatSync.Coop) is installed only for
    /// a test switch naming client:2 or higher: never without the switch, nor for client:1, the server or single player.
    /// </summary>
    [Theory]
    [InlineData(new string[0], null, false, 0)]                                                                  // a normal launch
    [InlineData(new[] { "/autoconnect", "127.0.0.1:4200" }, null, false, 0)]                                     // a normal Coop join
    [InlineData(new string[0], null, true, 0)]                                                                   // a hosted server
    [InlineData(new[] { "/modderlords-test", "C:\\runs\\r1|client:1|abc" }, null, false, 0)]
    [InlineData(new string[0], "C:\\runs\\r1|server|abc", true, 0)]
    [InlineData(new[] { "/modderlords-test", "C:\\runs\\r1|game|abc" }, null, false, 0)]
    [InlineData(new[] { "/modderlords-test", "C:\\runs\\r1|client:2|abc" }, null, false, 2)]
    [InlineData(new[] { "/modderlords-test", "C:\\runs\\r1|client:3|abc" }, null, false, 3)]
    public void The_test_player_id_is_installed_only_for_client_2_and_up(string[] args, string? env, bool isServer, int slot)
    {
        Assert.Equal(slot, TestRunSwitch.From(args, env, isServer)?.TestPlayerIdSlot ?? 0);
    }

    [Fact]
    public void A_run_json_still_being_written_is_read_on_a_later_tick()
    {
        // A game kept across suites waits for the next run's run.json and can look while the launcher writes it.
        var folder = Directory.CreateDirectory(Path.Combine(_root, "locked")).FullName;
        var runPath = Path.Combine(folder, "run.json");
        var agent = new TestAgent(TestRunSwitch.Parse(folder + "|client:1|tok")!, _ => { });
        using (var writing = new FileStream(runPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            writing.Write("{\"api\":1,"u8);
            agent.Tick(DateTime.UtcNow);
            Assert.False(agent.Ended);
        }
        File.WriteAllText(runPath, "{\"api\":1,");   // half written, readable
        agent.Tick(DateTime.UtcNow);
        Assert.False(agent.Ended);
        File.WriteAllText(runPath, """{"api":1,"runId":"r","suite":"t","token":"tok"}""");
        agent.Tick(DateTime.UtcNow);
        Assert.False(agent.Ended);
        Assert.Contains("\"op\":\"hello\"", File.ReadAllText(Path.Combine(folder, TestAgent.ResultsFile("client:1"))));
    }

    [Fact]
    public async Task One_players_game_is_handed_from_one_run_to_the_next()
    {
        // A Coop run keeps the player's game across suites: the first run is left open for a step outside the plan
        // (the game leaving the server), then the game is told where the next run will be, and joins it there.
        var plan1 = TestPlan.Parse("""{ "name": "one", "steps": [ { "id": "stash.deposit", "side": "client:1", "args": { "count": 3 } } ] }""");
        var plan2 = TestPlan.Parse("""{ "name": "two", "steps": [ { "id": "stash.count", "side": "client:1", "as": "n" }, { "id": "stash.count", "side": "server" } ] }""");
        var options = new TestSequencerOptions { HelloTimeout = TimeSpan.FromSeconds(5), Grace = TimeSpan.FromSeconds(0.5), Poll = TimeSpan.FromMilliseconds(10) };
        var channel1 = FileTestRunChannel.Create(_root, plan1, DateTimeOffset.Now);
        var agents = new Dictionary<string, TestAgent>
        {
            ["server"] = new(TestRunSwitch.Parse(channel1.SwitchValue("server"))!, _ => { }),
            ["client:1"] = new(TestRunSwitch.Parse(channel1.SwitchValue("client:1"))!, _ => { }),
        };
        using var stop = new CancellationTokenSource();
        var game = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                lock (agents)
                    foreach (var (side, agent) in agents.ToList())
                    {
                        agent.Tick(DateTime.UtcNow);
                        // As TestHost does: a game handed over goes on with a new agent in the next run's folder.
                        if (agent.Ended && agent.Next is { } next) agents[side] = new TestAgent(next, _ => { });
                    }
                await Task.Delay(5);
            }
        });

        var first = new TestSequencer(channel1, options);
        var report1 = await first.RunAsync(plan1, channel1.RunId, CancellationToken.None, end: false);
        Assert.True(report1.Passed, report1.ToText());
        var between = await first.RunStepAsync("client:1", "stash.count", TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(CoreOutcome.Pass, between.Outcome);
        Assert.Equal("3", between.Values["value"]);
        var reserved = FileTestRunChannel.Reserve(_root, plan2.Name, DateTimeOffset.Now);
        first.End("client:1", reserved);
        Assert.Single(report1.Steps);

        // The next run's server is a new game; the player's game is the same one.
        var channel2 = FileTestRunChannel.Create(_root, plan2, DateTimeOffset.Now, reserved);
        lock (agents) agents["server"] = new TestAgent(TestRunSwitch.Parse(channel2.SwitchValue("server"))!, _ => { });
        var report2 = await new TestSequencer(channel2, options).RunAsync(plan2, channel2.RunId, CancellationToken.None);
        stop.Cancel();
        await game;

        Assert.True(report2.Passed, report2.ToText());
        Assert.Equal("3", report2.Values["n.value"]);
        Assert.Equal(reserved.Folder, channel2.Folder);
        Assert.True(File.Exists(Path.Combine(channel2.Folder, TestAgent.ResultsFile("client:1"))));
        Assert.NotEqual(channel1.Folder, channel2.Folder);
    }

    private Task<TestReport> Run(string suite, bool stopAgents = false, string? token = null, TimeSpan? grace = null) =>
        Run(TestPlan.Parse(suite), stopAgents, token, grace);

    private async Task<TestReport> Run(TestPlan plan, bool stopAgents = false, string? token = null, TimeSpan? grace = null)
    {
        var channel = FileTestRunChannel.Create(_root, plan, DateTimeOffset.Now);
        var agents = plan.Sides.Select(side => new TestAgent(
            TestRunSwitch.Parse(token is null ? channel.SwitchValue(side) : $"{channel.Folder}|{side}|{token}")!, _ => { })).ToList();
        using var stop = new CancellationTokenSource();
        var game = Task.Run(async () =>
        {
            var hellos = 0;
            while (!stop.IsCancellationRequested)
            {
                foreach (var agent in agents) agent.Tick(DateTime.UtcNow);
                // The "crashed" game: answers hello, then never ticks again.
                if (stopAgents && ++hellos > 1) return;
                await Task.Delay(5);
            }
        });
        var sequencer = new TestSequencer(channel, new TestSequencerOptions
        {
            HelloTimeout = TimeSpan.FromSeconds(5),
            Grace = grace ?? TimeSpan.FromSeconds(0.5),
            Poll = TimeSpan.FromMilliseconds(10),
        });
        var report = await sequencer.RunAsync(plan, channel.RunId, CancellationToken.None);
        stop.Cancel();
        await game;
        return report;
    }

    [Fact]
    public void A_profile_loaded_again_for_a_launch_still_gets_the_package_under_test()
    {
        var options = new InGameTestOptions { ProfileName = "p", PackagePin = ("Bellum.Compat", @"C:\unpacked\Bellum.Compat") };
        // Two launches, each with the profile as it is on disk.
        for (var launch = 0; launch < 2; launch++)
        {
            var profile = new Profile { Name = "p", Mods = [new ProfileMod { Id = "bellum.compat", Enabled = false, SourcePath = @"C:\game\Modules\Bellum.Compat" }, new ProfileMod { Id = "Other", SourcePath = "other" }] };
            InGameTestRun.WithPackage(profile, options);
            Assert.Equal(@"C:\unpacked\Bellum.Compat", profile.Mods[0].SourcePath);
            Assert.True(profile.Mods[0].Enabled);
            Assert.Equal("other", profile.Mods[1].SourcePath);
        }
        var plain = new Profile { Name = "p", Mods = [new ProfileMod { Id = "Bellum.Compat", SourcePath = "installed" }] };
        Assert.Equal("installed", InGameTestRun.WithPackage(plain, options with { PackagePin = null }).Mods[0].SourcePath);
    }

    private static IEnumerable<StepWait?> Do(Action action) { action(); yield break; }
    private static IEnumerable<StepWait?> Hang(StepContext ctx) { yield return ctx.Until(() => false, "forever"); }
}
