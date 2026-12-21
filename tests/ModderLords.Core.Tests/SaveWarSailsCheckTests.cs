using ModderLords.Coop.Launch;
using ModderLords.Core.Saves;
using static ModderLords.Coop.Launch.SaveWarSailsCheck;

namespace ModderLords.Core.Tests;

/// <summary>
/// The War Sails check before a Coop launch. A player reported (2026-12) that a save made with War Sails was loaded
/// with modOptions.warSails off and only failed at exit code 9.
/// </summary>
public class SaveWarSailsCheckTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-naval-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static SaveHeader Save(params string[] modules) =>
        new("x.sav", modules, new Dictionary<string, string>(), "v1.5.7", "", "", 0, DateTime.UtcNow, 0);

    [Fact] public void NoSaveIsAMatch() => Assert.Equal(Verdict.Match, Compare(null, true, true));
    [Fact] public void BothOn() => Assert.Equal(Verdict.Match, Compare(Save("Native", "NavalDLC"), true, true));
    [Fact] public void BothOff() => Assert.Equal(Verdict.Match, Compare(Save("Native", "SandBox"), false, false));
    [Fact] public void SaveNeedsItOn() => Assert.Equal(Verdict.TurnOn, Compare(Save("Native", "navaldlc"), false, true));
    [Fact] public void SaveNeedsItOff() => Assert.Equal(Verdict.TurnOff, Compare(Save("Native"), true, true));
    [Fact] public void BuildCannotRunIt() => Assert.Equal(Verdict.BuildCannotRun, Compare(Save("NavalDLC"), false, false));

    [Fact]
    public void BuildCanRunNeedsModuleAndSwitch()
    {
        var paths = new ServerPaths(_root, Path.Combine(_root, "data"), Path.Combine(_root, "coopdata"));
        var coop = Path.Combine(paths.StockModulesRoot, "Coop");
        Directory.CreateDirectory(coop);
        File.WriteAllText(Path.Combine(coop, "mod-config.default.json"), "{\"modOptions\":{\"warSails\": false}}");
        Assert.False(BuildCanRun(paths));
        Directory.CreateDirectory(Path.Combine(paths.StockModulesRoot, "NavalDLC"));
        Assert.True(BuildCanRun(paths));
        File.WriteAllText(Path.Combine(coop, "mod-config.default.json"), "{\"modOptions\":{}}");
        Assert.False(BuildCanRun(paths));
    }

    [Fact]
    public void BuildCanRunIgnoresAStaleSavedCopy()
    {
        // A CoopData copy made by an older Coop has no switch; the package decides.
        var paths = new ServerPaths(_root, Path.Combine(_root, "data"), Path.Combine(_root, "coopdata"));
        var coop = Path.Combine(paths.StockModulesRoot, "Coop");
        Directory.CreateDirectory(coop);
        Directory.CreateDirectory(Path.Combine(paths.StockModulesRoot, "NavalDLC"));
        File.WriteAllText(Path.Combine(coop, "mod-config.default.json"), "{\"modOptions\":{\"warSails\": false}}");
        Directory.CreateDirectory(paths.CoopDataDir);
        File.WriteAllText(paths.ModConfigPath, "{\"modOptions\":{\"battleSize\": 500}}");
        Assert.True(BuildCanRun(paths));
    }
}
