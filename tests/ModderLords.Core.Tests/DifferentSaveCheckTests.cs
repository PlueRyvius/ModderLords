using ModderLords.Coop.Launch;
using ModderLords.Core.Support;

namespace ModderLords.Core.Tests;

/// <summary>A host (2027-01) launched an older world twice without noticing and reported the newest one as lost.</summary>
public class DifferentSaveCheckTests
{
    private static readonly string[] OnDisk = ["jardin", "jardin 1", "world_1"];
    private static readonly DateTime At = new(2027, 1, 1, 17, 0, 0, DateTimeKind.Utc);

    private static LaunchRecord Hosted(string save, string profile = "default", bool served = true, string kind = LaunchRecord.Server) => new()
    {
        Id = Guid.NewGuid().ToString("N"), Kind = kind, StartedUtc = At, Served = served,
        Profile = LaunchHistory.Code(profile), Save = LaunchHistory.Code(save),
    };

    private static string? Last(string? save, params LaunchRecord[] history) => DifferentSaveCheck.Find(history, "default", save, OnDisk)?.Save;

    [Fact]
    public void Another_save_than_last_time_is_named_with_its_start()
    {
        var found = DifferentSaveCheck.Find([Hosted("world_1"), Hosted("jardin 1")], "default", "jardin", OnDisk);
        Assert.Equal(new DifferentSaveCheck.LastHosted("jardin 1", At), found);
    }

    [Fact] public void The_same_save_is_not_asked_about() => Assert.Null(Last("Jardin 1", Hosted("world_1"), Hosted("jardin 1")));
    [Fact] public void A_first_launch_is_not_asked_about() => Assert.Null(Last("jardin"));
    [Fact] public void No_save_name_is_not_asked_about() => Assert.Null(Last(" ", Hosted("jardin 1")));
    [Fact] public void A_new_world_is_not_asked_about() => Assert.Null(Last("brand new", Hosted("jardin 1")));
    [Fact] public void A_save_that_is_gone_is_not_asked_about() => Assert.Null(Last("jardin", Hosted("deleted")));
    [Fact] public void Another_profiles_save_does_not_count() => Assert.Null(Last("jardin", Hosted("jardin 1", profile: "other")));
    [Fact] public void A_players_game_does_not_count() => Assert.Null(Last("jardin", Hosted("jardin 1", kind: LaunchRecord.Game)));

    [Fact]
    public void A_launch_that_never_came_up_does_not_count()
    {
        Assert.Null(Last("jardin", Hosted("jardin"), Hosted("jardin 1", served: false)));
        Assert.Equal("jardin", Last("jardin 1", Hosted("jardin"), Hosted("jardin 1", served: false)));
    }

    private static string? Continue(string? save, params LaunchRecord[] history) => DifferentSaveCheck.ToContinue(history, "default", save, OnDisk);

    [Fact] public void Opening_goes_back_to_the_save_launched_last() => Assert.Equal("jardin 1", Continue("jardin", Hosted("jardin"), Hosted("jardin 1")));
    [Fact] public void Opening_with_no_save_picked_takes_the_last() => Assert.Equal("jardin", Continue("", Hosted("jardin")));
    [Fact] public void Opening_changes_nothing_when_the_last_is_picked() => Assert.Null(Continue("jardin", Hosted("jardin 1"), Hosted("jardin")));
    [Fact] public void Opening_keeps_a_save_never_launched() => Assert.Null(Continue("world_1", Hosted("jardin")));
    [Fact] public void Opening_keeps_a_name_with_no_save_yet() => Assert.Null(Continue("deleted", Hosted("deleted"), Hosted("jardin")));
    [Fact] public void Opening_keeps_the_pick_when_the_last_save_is_gone() => Assert.Null(Continue("jardin", Hosted("jardin"), Hosted("deleted")));
    [Fact] public void Opening_ignores_other_profiles_and_games() =>
        Assert.Null(Continue("jardin", Hosted("jardin"), Hosted("jardin 1", profile: "other"), Hosted("jardin 1", kind: LaunchRecord.Game)));
    [Fact] public void Opening_stays_on_a_new_world_whose_first_start_failed() => Assert.Null(Continue("world_1", Hosted("jardin"), Hosted("world_1", served: false)));

    [Fact]
    public void A_saves_folder_that_is_not_there_has_none() =>
        Assert.Empty(DifferentSaveCheck.SavesIn(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
}
