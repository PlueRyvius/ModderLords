using System.Linq;
using ModderLords.CompatSync.Coop;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// The rules behind NewPlayerSetup: on a Coop server, the steps a mod declares with CoopPlayerSetup run once for each
/// player who makes a character after load. Found 2026-12-20: Retinues' "Always Unlocked" troops never reached such a player.
/// </summary>
public class NewPlayerSetupPolicyTests
{
    [Theory]
    [InlineData(@"D:\Bannerlord\Modules\Retinues\bin\Win64_Shipping_Server\Retinues.dll", "Retinues")]
    [InlineData("/srv/bannerlord/Modules/TAOM/bin/Gaming.Desktop.x64_Shipping_Client/TAOM.dll", "TAOM")]
    [InlineData(@"D:\Bannerlord\bin\Win64_Shipping_Server\TaleWorlds.CampaignSystem.dll", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_module_folder_comes_from_the_assembly_path(string? location, string? folder) =>
        Assert.Equal(folder, NewPlayerSetupPolicy.ModuleFolder(location));

    [Theory]
    [InlineData(@"D:\BL\Modules\Retinues\bin\Win64_Shipping_Server\Retinues.dll", true)]
    [InlineData(@"D:\BL\Modules\ModderLords.Compat\bin\Win64_Shipping_Server\ModderLords.CompatSync.dll", true)]
    [InlineData(@"D:\BL\Modules\SandBox\bin\Win64_Shipping_Server\SandBox.dll", false)]
    [InlineData(@"D:\BL\Modules\coop\bin\Win64_Shipping_Server\Coop.Core.dll", false)]
    [InlineData(@"D:\BL\Modules\CoopNightly\bin\Win64_Shipping_Server\GameInterface.dll", false)]
    [InlineData(@"D:\BL\Modules\Bannerlord.Harmony\bin\Win64_Shipping_Client\Bannerlord.Harmony.dll", false)]
    [InlineData(@"D:\BL\bin\Win64_Shipping_Server\TaleWorlds.CampaignSystem.dll", false)]
    [InlineData(null, false)]
    public void Only_mods_assemblies_count_as_a_mod(string? location, bool mod) =>
        Assert.Equal(mod, NewPlayerSetupPolicy.IsModAssembly(location, NewPlayerSetupPolicy.SkippedModules));

    [Fact]
    public void A_folder_the_game_marks_official_is_skipped_too()
    {
        var skipped = new System.Collections.Generic.List<string>(NewPlayerSetupPolicy.SkippedModules) { "SomeOfficialDlc" };
        Assert.False(NewPlayerSetupPolicy.IsModAssembly(@"D:\BL\Modules\SomeOfficialDlc\bin\x\Dlc.dll", skipped));
    }

    private sealed class Hero { }

    [Fact]
    public void Only_a_hero_made_after_load_is_new()
    {
        var old = new Hero();
        var tracker = new NewPlayerTracker<Hero>();
        tracker.Loaded(new[] { old });
        Assert.False(tracker.IsNew(old));          // rejoining, or a restart, is not making a character
        Assert.True(tracker.IsNew(new Hero()));
        Assert.Equal(1, tracker.AtLoad);
    }

    [Fact]
    public void A_step_runs_once_per_hero_and_survives_a_reload()
    {
        var ledger = new StepLedger();
        Assert.True(ledger.Mark("Retinues/unlock", "Player2863", "clan_p", 500, System.DateTime.UtcNow));
        Assert.False(ledger.Mark("Retinues/unlock", "Player2863", "clan_p", 600, System.DateTime.UtcNow));
        Assert.True(ledger.HasRun("Retinues/unlock", "Player2863"));
        Assert.False(ledger.HasRun("Retinues/unlock", "Player"));
        Assert.False(ledger.HasRun("Other/step", "Player2863"));

        var reloaded = StepLedger.Parse(ledger.Lines, nowTime: 900, out var forgotten);
        Assert.Equal(0, forgotten);
        Assert.True(reloaded.HasRun("Retinues/unlock", "Player2863"));
    }

    [Fact]
    public void Runs_after_the_loaded_save_was_made_are_forgotten()
    {
        var ledger = new StepLedger();
        ledger.Mark("M/a", "Player", "c", 100, System.DateTime.UtcNow);
        ledger.Mark("M/b", "Player", "c", 300, System.DateTime.UtcNow);
        var older = StepLedger.Parse(ledger.Lines.Concat(new[] { "broken line", "" }), nowTime: 200, out var forgotten);
        Assert.Equal(1, forgotten);
        Assert.True(older.HasRun("M/a", "Player"));
        Assert.False(older.HasRun("M/b", "Player"));   // the host went back to a save from before it ran
    }

    [Fact]
    public void Step_names_that_would_break_an_id_are_refused()
    {
        var refused = new System.Collections.Generic.List<string>();
        var kept = NewPlayerSetupPolicy.CleanSteps(new[] { "unlock", " unlock ", "", null, "a/b", "x\ty", "retinues" }, refused);
        Assert.Equal(new[] { "unlock", "retinues" }, kept);
        Assert.Equal(new[] { "a/b", "x\ty" }, refused);
        Assert.Equal("Retinues/unlock", NewPlayerSetupPolicy.StepId("Retinues", "unlock"));
    }
}
