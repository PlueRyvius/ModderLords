using ModderLords.CompatSync.Coop;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// The rules behind NewPlayerSetup: on a Coop server, mods' character-creation listeners run again for each player who
/// makes a character after load. Found 2026-12-20: Retinues' "Always Unlocked" troops never reached such a player.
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
    public void Only_mods_listeners_are_replayed(string? location, bool replayed) =>
        Assert.Equal(replayed, NewPlayerSetupPolicy.IsModListener(location, NewPlayerSetupPolicy.SkippedModules));

    [Fact]
    public void A_folder_the_game_marks_official_is_skipped_too()
    {
        var skipped = new System.Collections.Generic.List<string>(NewPlayerSetupPolicy.SkippedModules) { "SomeOfficialDlc" };
        Assert.False(NewPlayerSetupPolicy.IsModListener(@"D:\BL\Modules\SomeOfficialDlc\bin\x\Dlc.dll", skipped));
    }

    private sealed class Hero { }

    [Fact]
    public void A_hero_made_after_load_is_replayed_once_and_only_when_ready()
    {
        var old = new Hero();
        var made = new Hero();
        var tracker = new NewPlayerTracker<Hero>();
        tracker.Loaded(new[] { old });

        Assert.False(tracker.TakeNew(old, ready: true));    // rejoining with a hero from before is not making one
        Assert.False(tracker.TakeNew(made, ready: false));  // no clan or party yet
        Assert.True(tracker.TakeNew(made, ready: true));
        Assert.False(tracker.TakeNew(made, ready: true));   // once
    }

    [Fact]
    public void A_new_campaign_starts_over()
    {
        var hero = new Hero();
        var tracker = new NewPlayerTracker<Hero>();
        tracker.Loaded(new Hero[0]);
        Assert.True(tracker.TakeNew(hero, ready: true));
        tracker.Loaded(new[] { hero });
        Assert.False(tracker.TakeNew(hero, ready: true));
        Assert.Equal(1, tracker.AtLoad);
    }
}
