using ModderLords.Remote;

namespace ModderLords.Core.Tests;

/// <summary><see cref="RemoteServerList"/>: which servers a Linux machine has, and what is in the way of another.</summary>
public class RemoteServerListTests
{
    private const string Output = """
        Welcome to the machine
        PORT 22
        SERVER lab-rat-1
        STATE active
        NAME Lab Rat 1
        PORT 4200
        SERVER linux
        STATE inactive
        NAME 
        PORT 4200
        SERVER crashed
        STATE activating
        NAME Crashed
        PORT 
        """;

    private static bool Exists(string name) => true;

    [Fact]
    public void Reads_each_server_and_ignores_what_the_machine_prints_first()
    {
        var servers = RemoteServerList.Parse(Output.Replace("\n", "\r\n"));
        Assert.Equal([
            new RemoteServer("lab-rat-1", "Lab Rat 1", true, 4200),
            new RemoteServer("linux", null, false, 4200),
            new RemoteServer("crashed", "Crashed", true, null),   // waiting to start again counts as running
        ], servers);
        Assert.Equal("linux", servers[1].Name);
        Assert.Empty(RemoteServerList.Parse(""));
    }

    [Theory]
    [InlineData("failed", false)]
    [InlineData("inactive", false)]
    [InlineData("", false)]
    [InlineData("deactivating", true)]
    public void A_server_that_is_still_stopping_counts_as_running(string state, bool running) =>
        Assert.Equal(running, Assert.Single(RemoteServerList.Parse($"SERVER a\nSTATE {state}\n")).Running);

    [Theory]
    [InlineData("active", "players=3", true, 3)]
    [InlineData("active", "SERVING", true, null)]
    [InlineData("active", "", false, null)]                // still loading the world
    [InlineData("active", "players=99999999999", true, null)]
    [InlineData("activating", "players=3", false, null)]   // crashed: the log is the last run's
    [InlineData("inactive", "players=3", false, null)]
    public void The_log_says_whether_it_is_up_and_how_many_play(string state, string last, bool serving, int? players)
    {
        var server = Assert.Single(RemoteServerList.Parse($"SERVER a\nSTATE {state}\nNAME A\nPORT 4200\nLIVE yes\nLAST {last}\n"));
        Assert.Equal((serving, players, true), (server.Serving, server.Players, server.Live));
    }

    [Fact]
    public void Another_running_server_on_the_join_port_is_in_the_way_and_a_free_port_is_offered()
    {
        var servers = new[] { new RemoteServer("lab-rat-1", "Lab Rat 1", true, 4200), new RemoteServer("old", null, false, 4201) };
        var conflict = RemoteServerList.Conflict(servers, "!Modular", 4200, Exists)!;
        Assert.Equal("Lab Rat 1", conflict.Other.Name);
        Assert.False(conflict.SameFolder);
        Assert.Equal(4202, conflict.FreeJoinPort);   // 4201 belongs to a stopped server, which would clash once it starts

        Assert.Null(RemoteServerList.Conflict(servers, "!Modular", 4300, Exists));
        Assert.Null(RemoteServerList.Conflict(servers, "!Modular", 4201, Exists));   // stopped: not in the way now
        Assert.Null(RemoteServerList.Conflict(servers, "Lab Rat 1", 4200, Exists));  // its own server
    }

    [Fact]
    public void A_folder_of_another_profile_is_not_taken_over_even_when_its_server_is_stopped()
    {
        var servers = new[] { new RemoteServer("lab-rat-1", "Lab Rat 1", false, 4200) };
        var conflict = RemoteServerList.Conflict(servers, "lab-rat-1", 4300, Exists)!;
        Assert.True(conflict.SameFolder);
        Assert.Null(RemoteServerList.Mine(servers, "lab-rat-1", Exists));
        Assert.NotNull(RemoteServerList.Mine(servers, "Lab Rat 1", Exists));
    }

    [Fact]
    public void A_renamed_profile_and_a_server_with_no_name_keep_their_folder()
    {
        var servers = new[] { new RemoteServer("lab-rat-1", "Lab Rat 1", true, 4200), new RemoteServer("linux", null, true, 4300) };
        Assert.NotNull(RemoteServerList.Mine(servers, "Lab-Rat 1", _ => false));
        Assert.Null(RemoteServerList.Conflict(servers, "Lab-Rat 1", 4200, _ => false));
        Assert.NotNull(RemoteServerList.Mine(servers, "Linux", Exists));
        Assert.Null(RemoteServerList.Conflict(servers, "Linux", 4300, Exists));
    }
}
