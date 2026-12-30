using System.Diagnostics;

namespace ModderLords.Core.Launch;

/// <summary>
/// Closes a game ModderLords started. Killing it outright makes Coop's crash reporter write a report for a game that
/// did not crash: that reporter only takes the exit for a normal one when the engine got to shut down.
/// </summary>
public static class GameClose
{
    /// <summary>How long the game gets to shut down by itself before it is killed.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan AfterKill = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Asks the game's window to close, as its X button does, and kills the game when it has no window or is still
    /// running after <paramref name="grace"/>. True when it closed by itself.
    /// </summary>
    /// <param name="ask">Asks the process to close; false when it could not be asked. Replaceable for tests.</param>
    public static async Task<bool> CloseAsync(Process game, TimeSpan grace, Func<Process, bool>? ask = null)
    {
        if (game.HasExited) return true;
        if ((ask ?? AskWindow)(game) && await ExitsWithinAsync(game, grace)) return true;
        if (game.HasExited) return true;
        game.Kill();
        await ExitsWithinAsync(game, AfterKill);
        return false;
    }

    private static bool AskWindow(Process game)
    {
        try
        {
            game.Refresh();   // the window handle is cached from when it was first read
            return game.CloseMainWindow();
        }
        catch (InvalidOperationException) { return false; }   // exited meanwhile
    }

    private static async Task<bool> ExitsWithinAsync(Process game, TimeSpan time)
    {
        try { await game.WaitForExitAsync().WaitAsync(time); return true; }
        catch (TimeoutException) { return false; }
    }
}
