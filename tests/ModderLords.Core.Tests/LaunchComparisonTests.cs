using ModderLords.Core.Support;
using Xunit;

namespace ModderLords.Core.Tests;

public class LaunchComparisonTests
{
    private static readonly LaunchRecord Good = new()
    {
        Id = "1", Kind = LaunchRecord.Server, Profile = "p", Save = "a", StartedUtc = new DateTime(2026, 12, 25, 16, 50, 0, DateTimeKind.Utc),
        ModderLords = "1.26.1", Coop = "v0.1.9", BannerlordVersion = "v1.5.7", PlayerOnMap = true, End = LaunchEnd.Stopped,
        Mods = [new("Native", "v1.5.7"), new("BellumCivile", "v1.0.0", "Run", "aa"), new("Diplomacy", "v1.2.0", "Run", "bb"), new("ModderLords.Compat", "v1.0.0", "Run", "cc")],
        Settings = new Dictionary<string, string> { ["Compat guards"] = "on", ["Gameplay settings"] = "11" },
    };

    private static readonly LaunchRecord Bad = Good with { Id = "2", PlayerOnMap = false, Refused = 4, End = LaunchEnd.Stopped };

    private static string[] Lines(LaunchRecord now) => LaunchComparison.Compare(Good, now).Select(c => c.English).ToArray();

    /// <summary>The question report 00dj could not answer: a role changed between the launch that worked and the refusals.</summary>
    [Fact]
    public void A_changed_role_is_the_first_thing_it_says()
    {
        var now = Bad with { ModderLords = "1.26.2", Mods = [Good.Mods[0], Good.Mods[1] with { Role = "DependencyOnly" }, Good.Mods[2], Good.Mods[3] with { Files = "dd" }] };
        var since = LaunchComparison.For([Good, now], LaunchRecord.Server)!;
        Assert.Equal("""
            The server last worked (a player reached the map) 2026-12-25 16:50 UTC. Changed since then:
            - BellumCivile went from Server + Client to Client only.
            - ModderLords went from 1.26.1 to 1.26.2.
            """.ReplaceLineEndings("\n"), since.Describe());
    }

    [Fact]
    public void Every_kind_of_change_is_listed_once()
    {
        Assert.Equal(["Extra was added.", "Diplomacy was turned off or removed.", "BellumCivile went from v1.0.0 to v1.1.0."],
            Lines(Bad with { Mods = [Good.Mods[0], Good.Mods[1] with { Version = "v1.1.0", Files = "zz" }, new("Extra", "v1", "Run"), Good.Mods[3]] }));
        Assert.Equal(["Diplomacy's files changed, though its version is still v1.2.0.", "The load order changed."],
            Lines(Bad with { Mods = [Good.Mods[0], Good.Mods[2] with { Files = "zz" }, Good.Mods[1], Good.Mods[3]] }));
        Assert.Equal(["Compat guards was turned off.", "Gameplay settings changed.", "A different save was loaded."],
            Lines(Bad with { Save = "b", Settings = new Dictionary<string, string> { ["Compat guards"] = "off", ["Gameplay settings"] = "22", ["New"] = "on" } }));
        Assert.Empty(Lines(Bad));
        // A copy whose files could not be read says nothing either way.
        Assert.Empty(Lines(Bad with { Mods = [.. Good.Mods.Select(m => m with { Files = null })] }));
    }

    [Fact]
    public void It_compares_with_the_last_working_launch_of_the_same_save_and_only_when_the_newest_did_not_work()
    {
        var other = Good with { Id = "3", Save = "b", Coop = "v0.1.8" };
        Assert.Equal("1", LaunchComparison.For([Good, other, Bad], LaunchRecord.Server)!.Worked.Id);
        Assert.Equal("3", LaunchComparison.For([other, Bad], LaunchRecord.Server)!.Worked.Id);
        Assert.Null(LaunchComparison.For([Bad, Good], LaunchRecord.Server));
        Assert.Null(LaunchComparison.For([Bad], LaunchRecord.Server));
        Assert.Null(LaunchComparison.For([Good, Bad], LaunchRecord.Game));
        Assert.Null(LaunchComparison.For([Good, Bad with { Profile = "q", Save = "c" }], LaunchRecord.Server));
        Assert.Contains("Nothing ModderLords keeps track of", LaunchComparison.For([Good, Bad], LaunchRecord.Server)!.Describe());
    }
}
