using ModderLords.CompatSync;
using ModderLords.Core.Launch;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>Starting the game for a Live Server also joins it: what the launcher passes and what the module makes of it.</summary>
[Collection(nameof(CompatReleasesTests))]
public sealed class JoinOnLaunchTests : IDisposable
{
    public void Dispose() => LiveServers.Override = null;

    private static LiveServer Server(string address = "play.example.org:7210", string compat = "v0.1.71", bool password = false) => new()
    {
        Id = "live:lab-rat-1", Name = "Lab Rat 1", Address = address, Password = password,
        Mods = [new() { Id = "ModderLords.Compat", Version = compat }, new() { Id = "Coop", Version = "v0.1.9" }],
    };

    [Theory]
    [InlineData("play.example.org:7210", "play.example.org", 7210)]
    [InlineData("203.0.113.7", "203.0.113.7", 4200)]
    public void The_module_reads_back_the_server_the_launcher_names(string address, string host, int port)
    {
        var args = JoinOnLaunch.Arguments(Server(address));
        Assert.DoesNotContain(args, a => a.Contains(' '));
        var request = JoinRequest.From(["Bannerlord.exe", "_MODULES_*Native*_MODULES_", .. args])!;
        Assert.Equal((host, port, "Lab Rat 1"), (request.Host, request.Port, request.Name));
        Assert.Equal(JoinOnLaunch.Flag, JoinRequest.Flag);
    }

    [Fact]
    public void Only_a_listed_Live_Servers_profile_joins()
    {
        LiveServers.Override = new() { Servers = [Server()] };
        Assert.NotEmpty(JoinOnLaunch.Arguments(new Profile { VerifiedId = "live:lab-rat-1" }));
        Assert.Empty(JoinOnLaunch.Arguments(new Profile { VerifiedId = "live:gone" }));
        Assert.Empty(JoinOnLaunch.Arguments(new Profile()));
    }

    [Fact]
    public void A_server_with_an_older_module_or_a_password_is_joined_by_hand()
    {
        Assert.True(JoinOnLaunch.Works(Server()));
        Assert.True(JoinOnLaunch.Works(Server(compat: "v0.2.0")));
        Assert.False(JoinOnLaunch.Works(Server(compat: "v0.1.70")));
        Assert.False(JoinOnLaunch.Works(Server(password: true)));
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("/modderlords-join")]
    [InlineData("/modderlords-join", "no-port")]
    [InlineData("/modderlords-join", "host:0")]
    [InlineData("/modderlords-join", "host:99999")]
    public void Anything_else_joins_nothing(params string[] args) => Assert.Null(JoinRequest.From(args));

    [Fact]
    public void It_joins_once_when_no_question_has_been_open_for_a_moment()
    {
        var t = new JoinTiming();
        Assert.False(t.Tick(5f, atMenu: false, questionOpen: false));   // still loading
        Assert.False(t.Tick(1f, true, false));
        Assert.False(t.Tick(9f, true, true));                           // Coop asks something
        Assert.False(t.Tick(1f, true, false));                          // the next question may follow
        Assert.True(t.Tick(1f, true, false));
        Assert.False(t.Tick(9f, true, false));                          // back at the menu later: not again
    }

    [Fact]
    public void A_player_who_leaves_the_menu_first_is_left_alone()
    {
        var t = new JoinTiming();
        t.Tick(1f, true, false);
        t.Tick(1f, false, false);
        Assert.True(t.Done);
        Assert.False(t.Tick(9f, true, false));
    }
}
