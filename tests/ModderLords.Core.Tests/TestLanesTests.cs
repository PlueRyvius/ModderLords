using ModderLords.Coop.Launch;
using ModderLords.Coop.Testing;
using ModderLords.Core.Launch;
using ModderLords.Core.Smoke;
using ModderLords.Core.Testing;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>Several test runs at once (<c>test-lanes</c>).</summary>
public sealed class TestLanesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ml-lanes-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Each_line_of_the_file_is_a_lane_and_quotes_keep_a_name_together()
    {
        Assert.Null(TestLanePlan.Parse(["# two mods", "", "--profile \"My Host\" --modules bellum", "  --profile Other --suite a,b"], out var lanes));
        Assert.Equal([["--profile", "My Host", "--modules", "bellum"], ["--profile", "Other", "--suite", "a,b"]], lanes);
        Assert.Equal("My Host", TestLanePlan.Value(lanes[0], "--profile"));
    }

    [Theory]
    [InlineData("# nothing", "no lanes")]
    [InlineData("--suite a", "lane 1 needs --profile")]
    [InlineData("--profile A --single-player", "lanes are for Coop runs")]
    [InlineData("--profile A --keep-server", "would keep the lanes from ending")]
    [InlineData("--profile A\n--profile A\n--profile A\n--profile A\n--profile A", "5 lanes; the most is 4")]
    public void A_file_that_cannot_run_as_lanes_is_refused(string file, string why) =>
        Assert.Contains(why, TestLanePlan.Parse(file.Split('\n'), out _));

    [Fact]
    public void Lanes_and_an_ordinary_server_never_share_a_port()
    {
        var lanes = Enumerable.Range(1, TestLanePlan.MaxLanes).ToList();
        var ports = lanes.Select(TestLane.JoinPort).Concat(lanes.Select(TestLane.EnginePort)).Append(4200).Append(7210).ToList();
        Assert.Equal(ports.Count, ports.Distinct().Count());
    }

    [Fact]
    public void A_lane_gets_the_profile_and_worlds_but_keeps_a_newer_world_of_its_own()
    {
        void Write(string file, string text, DateTime at)
        {
            var path = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, at);
        }
        var old = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Write(@"main\profiles\A.json", "a", old);
        Write(@"main\profiles\B.json", "b", old);
        Write(@"main\coop-installs.json", "installs", old);
        Write(@"main\test-worlds\kept.sav", "main", old);
        Write(@"main\test-worlds\newer.sav", "main", old.AddDays(2));
        var lane = Path.Combine(_root, "lane");
        Write(@"lane\test-worlds\kept.sav", "lane", old.AddDays(1));
        Write(@"lane\test-worlds\newer.sav", "lane", old.AddDays(1));

        TestLanePlan.Prepare(Path.Combine(_root, "main"), lane, "A");

        Assert.True(File.Exists(Path.Combine(lane, "profiles", "A.json")));
        Assert.False(File.Exists(Path.Combine(lane, "profiles", "B.json")));
        Assert.Equal("installs", File.ReadAllText(Path.Combine(lane, "coop-installs.json")));
        Assert.Equal("lane", File.ReadAllText(Path.Combine(lane, "test-worlds", "kept.sav")));
        Assert.Equal("main", File.ReadAllText(Path.Combine(lane, "test-worlds", "newer.sav")));
    }

    [Fact]
    public void A_lane_without_the_hosts_acceptance_of_Coops_terms_is_named()
    {
        var accepted = Path.Combine(TestLane.RootUnder(_root, 1), "CoopData", "DedicatedServer");
        Directory.CreateDirectory(accepted);
        File.WriteAllText(Path.Combine(accepted, "eula.txt"), "");
        Assert.Equal([Path.Combine(TestLane.RootUnder(_root, 2), "CoopData", "DedicatedServer")], TestLanes.MissingTerms(_root, 2));
    }

    [Fact]
    public void Only_one_game_starts_at_a_time()
    {
        var file = Path.Combine(_root, "lanes", "game-start.lock");
        using (var first = TestLane.EnterGate(file, TimeSpan.Zero))
        {
            Assert.NotNull(first);
            Assert.Null(TestLane.EnterGate(file, TimeSpan.Zero));
        }
        using var next = TestLane.EnterGate(file, TimeSpan.Zero);
        Assert.NotNull(next);
    }

    [Fact]
    public void Another_lanes_lines_in_the_shared_Coop_log_are_left_out()
    {
        var owner = 0;
        Assert.Equal(["[(7) 01:00:00 INF A] mine", "   more of it"],
            SmokeRunner.LinesOf(["[(9) 01:00:00 INF A] other", "   its stack", "[(7) 01:00:00 INF A] mine", "   more of it", "[(9) 01:00:01 INF A] other"], 7, ref owner));
        // The next read goes on with the last line's writer.
        Assert.Empty(SmokeRunner.LinesOf(["   more of the other's"], 7, ref owner));
    }

    [Fact]
    public void A_server_told_to_use_its_config_file_gets_no_save_or_password_argument()
    {
        LaunchPlan Plan(bool fromFile) => new()
        {
            Paths = ServerPaths.Create(_root, _root, _root), ModuleIds = ["Coop"], SaveName = "w", Password = "secret", ServeFromConfigFile = fromFile,
        };
        Assert.Contains("/coopsave", Plan(false).Arguments());
        foreach (var plan in new[] { Plan(true), Plan(true).WithEnvironment("A", "b") })
        {
            Assert.DoesNotContain("/coopsave", plan.Arguments());
            Assert.DoesNotContain("/cooppassword", plan.Arguments());
        }
    }

    [Theory]
    [InlineData("[ModderLords] launch 1/2: core", true)]
    [InlineData("  suites: core PASS, end PASS", true)]
    [InlineData("  [FAIL ]  9. game.noErrors on server - x", true)]
    [InlineData("[test]    Pass", false)]
    public void The_parent_shows_only_a_lanes_launches_and_results(string line, bool shown) => Assert.Equal(shown, TestLanes.Headline(line));
}
