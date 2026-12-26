using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace ModderLords.App;

/// <summary>
/// Closing the main window while the server runs: the close is called off, the server is stopped, and then the window
/// closes for real. WPF refuses <see cref="Window.Close"/> while a <see cref="Window.Closing"/> handler is still on
/// the stack, so the second close always waits until that handler has returned, and only one stop is ever in progress.
/// </summary>
internal sealed class StopServerThenClose(Window window)
{
    private bool _busy;

    /// <summary>The server has been stopped and the window is closing for real; its Closing handler lets it.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>
    /// First thing in the Closing handler: true, with the close called off, while the question is open or the server
    /// is still stopping. The window closes by itself after that, so another press of X must not ask again.
    /// </summary>
    public bool HoldsOff(CancelEventArgs e)
    {
        if (!_busy) return false;
        e.Cancel = true;
        return true;
    }

    /// <summary>
    /// Calls off this close, and closes the window once <paramref name="ask"/> says yes and <paramref name="stop"/> is
    /// done. If the stop fails the window stays open and can be closed again.
    /// </summary>
    public async Task RunAsync(CancelEventArgs e, Func<bool> ask, Func<Task> stop)
    {
        e.Cancel = true;
        _busy = true;
        try
        {
            if (!ask()) return;
            await stop();
            // The server may have exited while the question was open. Then there was nothing to wait for and this is
            // still inside the Closing handler, where Close() throws.
            await Dispatcher.Yield(DispatcherPriority.Normal);
            Confirmed = true;
        }
        finally { _busy = false; }
        window.Close();
    }
}
