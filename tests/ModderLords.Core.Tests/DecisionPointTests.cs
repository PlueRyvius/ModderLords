using ModderLords.Core.Config;
using ModderLords.Core.Reports;
using ModderLords.Core.Support;
using ModderLords.Coop.Config;
using ModderLords.Coop.Launch;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// The choices users have run into say what they decided and why. Shares the record's collection: the record is one
/// per process, so these never run alongside its own tests.
/// </summary>
[Collection(nameof(DecisionRecordTests))]
public sealed class DecisionPointTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-decision-points-" + Guid.NewGuid().ToString("N"));

    public DecisionPointTests() => DecisionRecord.Reset();

    public void Dispose()
    {
        DecisionRecord.Reset();
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void A_refused_join_records_which_mods_differ()
    {
        const string line = "[21:10:03 WRN] Join validation denied for peer 3 (203.0.113.42:51234): ModuleValidation; " +
            "\"Wrong version of module 'Improved Garrisons' (ImprovedGarrisons) detected. Server uses 'v1.0.5', client uses 'v1.0.4'.\"";
        Assert.NotNull(JoinRefusalWatch.Observe(line));

        var d = DecisionRecord.Latest("server.join")!;
        Assert.Equal("refused", d.Outcome);
        Assert.Contains("ImprovedGarrisons (server 1.0.5, player 1.0.4)", d.Reason.Replace("v1", "1"));
        Assert.DoesNotContain("203.0.113.42", d.Reason);
    }

    [Fact]
    public void Gameplay_settings_added_from_a_newer_Coop_are_recorded()
    {
        var paths = new ServerPaths(_root, Path.Combine(_root, "data"), Path.Combine(_root, "coopdata"));
        var coop = Path.Combine(paths.StockModulesRoot, "Coop");
        Directory.CreateDirectory(coop);
        File.WriteAllText(Path.Combine(coop, "mod-config.default.json"), "{ \"modOptions\": { \"battleSize\": 1000, \"warSails\": false } }");
        Directory.CreateDirectory(paths.CoopDataDir);
        File.WriteAllText(paths.ModConfigPath, "{ \"modOptions\": { \"battleSize\": 500 } }");

        Assert.Equal(1, ModConfig.AddMissing(paths));

        var d = DecisionRecord.Latest("server.gameplaySettings.added")!;
        Assert.Equal("changed", d.Outcome);
        Assert.Equal("modOptions.warSails = false", d.Inputs["01"]);
    }

    [Fact]
    public void A_server_without_War_Sails_says_why_the_box_is_hidden()
    {
        var paths = new ServerPaths(_root, Path.Combine(_root, "data"), Path.Combine(_root, "coopdata"));
        Directory.CreateDirectory(Path.Combine(paths.StockModulesRoot, "Coop"));
        var current = new NewWorldChoices.Current("World", 0, false, false, false, false, false, "Warrior");

        NewWorldChoices.RecordWarSails(current, paths);

        var d = DecisionRecord.Latest("host.newWorld.warSails")!;
        Assert.Equal("hidden", d.Outcome);
        Assert.Contains("no War Sails", d.Reason);
        Assert.True(DecisionRecord.IsNotable(d));
    }
}
