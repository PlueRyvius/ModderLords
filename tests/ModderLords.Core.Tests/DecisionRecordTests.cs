using System.Runtime.CompilerServices;
using System.Text.Json;
using ModderLords.Core.Support;
using Xunit;

namespace ModderLords.Core.Tests;

internal static class DecisionRecordTestSetup
{
    /// <summary>Code under test records choices; none of it may write to the user's real logs folder.</summary>
    [ModuleInitializer]
    internal static void Init() => DecisionRecord.FileOff = true;
}

/// <summary>The record is process-wide, so these tests share one collection and never run alongside each other.</summary>
[Collection(nameof(DecisionRecordTests))]
[CollectionDefinition(nameof(DecisionRecordTests), DisableParallelization = true)]
public sealed class DecisionRecordTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-decisions-" + Guid.NewGuid().ToString("N"));

    public DecisionRecordTests()
    {
        DecisionRecord.Reset();
    }

    public void Dispose()
    {
        DecisionRecord.Reset();
        DecisionRecord.FileOff = true;
        try { Directory.Delete(_root, true); } catch { }
    }

    /// <summary>Other test classes may record their own choices meanwhile; only these tests' keys are counted.</summary>
    private static IEnumerable<Decision> Mine(IEnumerable<Decision> all) => all.Where(d => d.Key.StartsWith("test.", StringComparison.Ordinal));

    [Fact]
    public void Keeps_the_latest_outcome_and_the_reason()
    {
        DecisionRecord.Shown("test.box", false, "The server can't run it.", ("serverCoop", "0.1.8"));

        var latest = DecisionRecord.Latest("test.box");
        Assert.NotNull(latest);
        Assert.Equal("hidden", latest!.Outcome);
        Assert.Equal("The server can't run it.", DecisionRecord.Why("test.box"));
        Assert.Equal("0.1.8", latest.Inputs["serverCoop"]);
    }

    [Fact]
    public void The_same_outcome_again_adds_nothing_to_the_trail()
    {
        Assert.True(DecisionRecord.Allowed("test.launch", true, "Ready."));
        Assert.False(DecisionRecord.Allowed("test.launch", true, "Ready."));
        Assert.True(DecisionRecord.Allowed("test.launch", false, "No server found."));

        Assert.Equal(["allowed", "refused"], Mine(DecisionRecord.Trail()).Select(d => d.Outcome));
    }

    [Fact]
    public void A_changed_input_is_a_change()
    {
        DecisionRecord.Shown("test.box", true, "Ready.", ("version", "1"));
        Assert.True(DecisionRecord.Shown("test.box", true, "Ready.", ("version", "2")));
        Assert.Equal(2, Mine(DecisionRecord.Trail()).Count());
    }

    [Fact]
    public void The_trail_is_capped()
    {
        for (var i = 0; i < DecisionRecord.TrailCap + 20; i++) DecisionRecord.Record("test.count", i.ToString(), "Counting.");
        Assert.Equal(DecisionRecord.TrailCap, DecisionRecord.Trail().Count);
        Assert.Equal((DecisionRecord.TrailCap + 19).ToString(), DecisionRecord.Latest("test.count")!.Outcome);
    }

    [Fact]
    public void Inputs_are_written_plainly()
    {
        DecisionRecord.Record("test.inputs", "x", "r", ("flag", true), ("count", 1.5), ("list", new[] { "a", "b" }), ("none", null));
        var inputs = DecisionRecord.Latest("test.inputs")!.Inputs;
        Assert.Equal("true", inputs["flag"]);
        Assert.Equal("1.5", inputs["count"]);
        Assert.Equal("a, b", inputs["list"]);
        Assert.Equal("", inputs["none"]);
    }

    [Fact]
    public void Changes_are_appended_to_the_file_in_the_data_folder()
    {
        DecisionRecord.FilePathOverride = Path.Combine(_root, "logs", DecisionRecord.FileName);
        try
        {
            DecisionRecord.FileOff = false;
            DecisionRecord.Shown("test.file", true, "First.");
            DecisionRecord.Shown("test.file", true, "First.");
            DecisionRecord.Shown("test.file", false, "Second.");

            var lines = File.ReadAllLines(Path.Combine(_root, "logs", DecisionRecord.FileName));
            Assert.Equal(2, lines.Length);
            Assert.Equal("Second.", JsonDocument.Parse(lines[1]).RootElement.GetProperty("Reason").GetString());
        }
        finally
        {
            DecisionRecord.FilePathOverride = null;
        }
    }

    [Fact]
    public void The_report_json_has_the_latest_and_the_changes()
    {
        DecisionRecord.Shown("test.a", true, "A.");
        DecisionRecord.Shown("test.a", false, "Not A.");
        DecisionRecord.Allowed("test.b", true, "B.");

        var doc = JsonDocument.Parse(DecisionRecord.ToJson()).RootElement;
        static int Count(JsonElement list) => list.EnumerateArray().Count(d => d.GetProperty("Key").GetString()!.StartsWith("test.", StringComparison.Ordinal));
        Assert.Equal(2, Count(doc.GetProperty("Latest")));
        Assert.Equal(3, Count(doc.GetProperty("Changes")));
    }

    [Fact]
    public void The_dashboard_treats_the_same_outcomes_as_normal()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ModderLords.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var js = File.ReadAllText(Path.Combine(dir!.FullName, "worker", "compat-intake", "src", "bundle-summary.js"));
        var set = System.Text.RegularExpressions.Regex.Match(js, @"const NORMAL = new Set\(\[(?<list>[^\]]*)\]\)").Groups["list"].Value;
        var names = System.Text.RegularExpressions.Regex.Matches(set, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Equal(DecisionRecord.NormalOutcomes.OrderBy(x => x), names.OrderBy(x => x));
    }

    [Fact]
    public void Hidden_and_refused_are_notable()
    {
        DecisionRecord.Shown("test.n1", false, "x");
        DecisionRecord.Allowed("test.n2", true, "x");
        Assert.True(DecisionRecord.IsNotable(DecisionRecord.Latest("test.n1")!));
        Assert.False(DecisionRecord.IsNotable(DecisionRecord.Latest("test.n2")!));
    }
}
