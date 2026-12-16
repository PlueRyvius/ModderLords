using ModderLords.Core.Support;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>A player's report and the host's carry the same code for the Steam lobby both sides logged.</summary>
public sealed class LobbyLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ml-lobby-" + Guid.NewGuid().ToString("N"));

    public LobbyLinkTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private string Log(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void The_host_and_the_player_get_the_same_code_for_the_same_lobby()
    {
        var server = Log("coop-server-1.log",
            "[(1) 20:00:01 INF Coop.Steam.SteamLobbyAdvertiser] Steam lobby 109775241080835519 created\n");
        var client = Log("Coop_client.log",
            "[(2) 20:01:00 INF Coop.Steam.SteamJoinListener] Joining Steam lobby 109775241080835519\n" +
            "[(2) 20:01:01 INF Coop.Steam.SteamJoinListener] Joined session Steam lobby 109775241080835519\n");

        var host = LobbyLink.Describe([server], []);
        var player = LobbyLink.Describe([], [client]);

        var code = LobbyLink.Code("109775241080835519");
        Assert.Equal($"hosted: {code}\n", host);
        Assert.Equal($"joined: {code}\n", player);
        Assert.Matches("^[0-9a-f]{12}$", code);
        Assert.DoesNotContain("109775241080835519", host + player);
    }

    [Fact]
    public void The_last_lobby_joined_counts_and_a_lobby_the_player_advertised_is_not_a_join()
    {
        var client = Log("Coop_client.log",
            "INF Coop.Steam.SteamLobbyAdvertiser] Steam lobby 111111111111111111 created\n" +
            "INF Coop.Steam.SteamJoinListener] Joined session Steam lobby 222222222222222222\n" +
            "INF Coop.Steam.SteamJoinListener] Joined session Steam lobby 333333333333333333\n");

        Assert.Equal($"joined: {LobbyLink.Code("333333333333333333")}\n", LobbyLink.Describe([], [client]));
    }

    [Fact]
    public void The_newest_server_log_with_a_lobby_wins_and_one_pc_can_be_both_sides()
    {
        var newest = Log("coop-server-2.log", "started without Steam\n");
        var older = Log("coop-server-1.log", "Steam lobby 444444444444444444 created\n");
        var client = Log("Coop_client.log", "Joined session Steam lobby 444444444444444444\n");

        var code = LobbyLink.Code("444444444444444444");
        Assert.Equal($"hosted: {code}\njoined: {code}\n", LobbyLink.Describe([newest, older], [client]));
    }

    [Fact]
    public void No_lobby_and_missing_files_give_nothing()
    {
        Assert.Null(LobbyLink.Describe([Path.Combine(_dir, "absent.log")], [Log("Coop_client.log", "Attempting connection to 127.0.0.1:4200...\n")]));
    }
}
