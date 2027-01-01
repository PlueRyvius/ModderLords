using ModderLords.CompatSync;
using ModderLords.CompatSync.Coop.Fourberie;

namespace ModderLords.Core.Tests;

public sealed class FourberiePvpTests
{
    private static readonly (string Hero, string? Clan)[] Players = { ("me", "clan_me"), ("other", "clan_other"), ("ally", "clan_me"), ("lone", null) };

    [Theory]
    [InlineData("other", "clan_other", true)]        // another player
    [InlineData("other_wife", "clan_other", true)]   // someone of their clan
    [InlineData(null, "clan_other", true)]           // their town or party
    [InlineData("lone", null, true)]                 // a player without a clan
    [InlineData("ally", "clan_me", true)]            // a player who shares my clan
    [InlineData("me", "clan_me", false)]
    [InlineData(null, "clan_me", false)]             // my own town, also when another player shares the clan
    [InlineData("my_brother", "clan_me", false)]
    [InlineData("lord_1", "clan_lord", false)]
    [InlineData("notable", null, false)]
    [InlineData(null, null, false)]
    public void KnowsWhatIsAnotherPlayers(string? hero, string? clan, bool expected) =>
        Assert.Equal(expected, FbPvpRules.IsAnotherPlayers("me", "clan_me", hero, clan, Players));

    [Fact]
    public void AnActorWithoutAClanDoesNotOwnEveryClanlessTarget()
    {
        Assert.False(FbPvpRules.IsAnotherPlayers("lone", null, "notable", null, Players));
        Assert.True(FbPvpRules.IsAnotherPlayers("lone", null, null, "clan_me", Players));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]   // bribe
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, false)]   // locate
    [InlineData(8, true)]
    public void OnlyHarmfulSchemesUnderWayAreCalledOff(int kind, bool harmful)
    {
        foreach (var slot in new[] { 7, 8 })
        {
            Assert.Equal(harmful, FbPvpRules.IsHarmfulSchemeUnderWay(new Dictionary<int, int> { [slot] = kind, [slot * 100 + 40] = 3 }, slot));
            Assert.Equal(harmful, FbPvpRules.IsHarmfulScheme(new Dictionary<int, int> { [slot * 10 + 2] = kind }, slot));
            Assert.False(FbPvpRules.IsHarmfulSchemeUnderWay(new Dictionary<int, int> { [slot] = kind }, slot));   // only being planned
        }
    }

    [Fact]
    public void AnUnreadableSchemeCountsAsHarmful() => Assert.True(FbPvpRules.IsHarmfulScheme(new Dictionary<int, int>(), 7));

    [Fact]
    public void FollowersOfAnotherPlayerAreTakenBackOut()
    {
        var mine = new List<string> { "bandits_1", "bandits_2", "bandits_3" };
        Assert.Equal(1, FbPvpRules.RemoveTaken(mine, new[] { "bandits_2", "bandits_9" }));
        Assert.Equal(new[] { "bandits_1", "bandits_3" }, mine);
    }

    [Theory]
    [InlineData(10_000, 10_000, true)]
    [InlineData(10_900, 10_000, true)]
    [InlineData(12_000, 10_000, false)]
    [InlineData(0, 0, false)]
    public void AWorkshopPaymentIsKnownByItsPrice(int paid, int price, bool expected) => Assert.Equal(expected, FbPvpRules.IsAbout(paid, price));

    /// <summary>A town paying a hero reaches the server as the hero giving the town a negative amount (seen in a real game: every such payout was refused).</summary>
    [Fact]
    public void ATownPayingAHeroIsBelievableAndTheTownIsTheOneWhoPays()
    {
        Assert.True(FbEffectWire.IsBelievableGold(-2500));
        Assert.False(FbEffectWire.IsBelievableGold(-20_000_000));
        Assert.Equal(new object?[] { null, "town", "hero", null, 2500, true, "" }, FbPvpRules.PaidForward(new object?[] { "hero", null, null, "town", -2500, true, "" }));
        var plain = new object?[] { "hero", null, null, "town", 2500, true, "" };
        Assert.Same(plain, FbPvpRules.PaidForward(plain));
    }

    [Fact]
    public void OneRefusedActionSaysOneLine()
    {
        var notices = new FbPvpNotices();
        var now = new DateTime(2027, 1, 1);
        Assert.True(notices.ShouldSay("me", "no", now));
        Assert.False(notices.ShouldSay("me", "no", now.AddSeconds(1)));
        Assert.True(notices.ShouldSay("other", "no", now.AddSeconds(1)));
        Assert.True(notices.ShouldSay("me", "something else", now.AddSeconds(1)));
        Assert.True(notices.ShouldSay("me", "no", now + FbPvpNotices.Quiet));
    }

    [Fact]
    public void TheSettingIsOffUntilTheHostTurnsItOn()
    {
        var property = Assert.Single(typeof(FourberieCoopSettings).GetProperties());
        Assert.Equal(nameof(FourberieCoopSettings.PlayersMayActAgainstEachOther), property.Name);
        Assert.False(FourberieCoopSettings.PlayersMayActAgainstEachOther);
        Assert.True(ValueConverter.IsSupported(property.PropertyType));
        // What the Mod settings tab sends is text.
        foreach (var (text, expected) in new[] { ("true", true), ("False", false) })
        {
            Assert.True(ValueConverter.TryParse(text, property.PropertyType, out var value));
            Assert.Equal(expected, value);
        }
        Assert.False(ValueConverter.TryParse("maybe", property.PropertyType, out _));
    }
}
