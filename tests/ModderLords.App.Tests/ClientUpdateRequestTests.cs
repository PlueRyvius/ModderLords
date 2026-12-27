using System.IO;
using ModderLords.Coop.Launch;
using Xunit;
using static ModderLords.Coop.Launch.ClientUpdateRequest;

namespace ModderLords.App.Tests;

/// <summary>The game's note after Coop refused its join over ModderLords' own module, and what ModderLords does about it.</summary>
public class ClientUpdateRequestTests
{
    private static Note One(string server, string? client, string id = "ModderLords.Compat") => new(1, [new Module(id, server, client)]);

    [Fact]
    public void A_newer_server_copy_this_ModderLords_already_has_is_a_reinstall() =>
        Assert.Equal(ClientUpdateRequest.Action.Reinstall, Decide(One("v0.1.67", "v0.1.66"), _ => "v0.1.67"));

    [Fact]
    public void A_newer_server_copy_than_this_ModderLords_has_is_an_update() =>
        Assert.Equal(ClientUpdateRequest.Action.UpdateModderLords, Decide(One("v0.1.67", "v0.1.66"), _ => "v0.1.66"));

    [Fact]
    public void A_missing_companion_this_ModderLords_does_not_carry_is_an_update() =>
        Assert.Equal(ClientUpdateRequest.Action.UpdateModderLords, Decide(One("v1.0.0", null, "BellumCivile.CoopCompat"), _ => null));

    [Fact]
    public void An_older_server_copy_is_the_hosts_to_fix() =>
        Assert.Equal(ClientUpdateRequest.Action.ServerOlder, Decide(One("v0.1.66", "v0.1.67"), _ => "v0.1.67"));

    [Fact]
    public void A_version_the_profile_chose_is_never_reinstalled_over_and_restarted_again_and_again()
    {
        Assert.Equal(ClientUpdateRequest.Action.ChosenVersion, Decide(One("v0.1.67", "v0.1.66"), _ => "v0.1.67", _ => "v0.1.66"));
        Assert.Equal(ClientUpdateRequest.Action.ChosenVersion, Decide(One("v0.1.66", "v0.1.67"), _ => "v0.1.66", _ => "v0.1.67"));
        Assert.Equal(ClientUpdateRequest.Action.Reinstall, Decide(One("v0.1.67", "v0.1.66"), _ => "v0.1.67", _ => null));
    }

    [Fact]
    public void Reads_the_note_for_its_own_game_only()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ml-update-request-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{\"pid\":42,\"modules\":[{\"id\":\"ModderLords.Compat\",\"server\":\"v0.1.67\",\"client\":\"v0.1.66\"},{\"id\":\"BetterEconomy.CoopCompat\",\"server\":\"v1.0\",\"client\":null}]}");
        try
        {
            Assert.Null(TryRead(path, 7));
            var note = TryRead(path, 42)!;
            Assert.Equal([new Module("ModderLords.Compat", "v0.1.67", "v0.1.66"), new Module("BetterEconomy.CoopCompat", "v1.0", null)], note.Modules);
        }
        finally { File.Delete(path); }
    }
}
