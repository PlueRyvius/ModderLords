using System.Diagnostics;
using ModderLords.Core.Launch;
using Xunit;

namespace ModderLords.Core.Tests;

public class GameCloseTests
{
    /// <summary>A program without a window that ends with code 7 once its input closes.</summary>
    private static Process StartChild() => Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"set /p x= & exit 7\"")
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
    })!;

    [Fact]
    public async Task A_game_that_closes_when_asked_is_not_killed()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = StartChild();
        Assert.True(await GameClose.CloseAsync(game, TimeSpan.FromSeconds(20), g => { g.StandardInput.Close(); return true; }));
        Assert.Equal(7, game.ExitCode);
    }

    [Fact]
    public async Task A_game_that_ignores_the_request_is_killed()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = StartChild();
        Assert.False(await GameClose.CloseAsync(game, TimeSpan.FromMilliseconds(300), _ => true));
        Assert.True(game.HasExited);
        Assert.Equal(-1, game.ExitCode);
    }

    [Fact]
    public async Task A_game_without_a_window_is_killed_at_once()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = StartChild();
        var clock = Stopwatch.StartNew();
        Assert.False(await GameClose.CloseAsync(game, TimeSpan.FromMinutes(5)));
        Assert.True(game.HasExited);
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_game_that_already_ended_is_left_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var game = StartChild();
        game.StandardInput.Close();
        await game.WaitForExitAsync();
        Assert.True(await GameClose.CloseAsync(game, TimeSpan.FromSeconds(1), _ => throw new InvalidOperationException("asked")));
    }
}
