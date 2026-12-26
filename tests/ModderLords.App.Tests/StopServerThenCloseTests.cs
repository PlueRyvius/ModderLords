using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// Closing the main window while the server runs: the server is stopped first, then the window closes, once. Uses a
/// real window with a handle that is never shown, so WPF's own closing rules apply without taking the desktop.
/// </summary>
public class StopServerThenCloseTests
{
    /// <summary>A window wired up the way MainWindow's Closing handler is.</summary>
    private sealed class Host
    {
        public readonly Window Window = new();
        public readonly StopServerThenClose Close;
        public Func<bool> Ask = () => true;
        public Func<Task> Stop = () => Task.CompletedTask;
        public int Asked, Stops, Closed;
        public Task Run = Task.CompletedTask;

        public Host()
        {
            Close = new StopServerThenClose(Window);
            new WindowInteropHelper(Window).EnsureHandle();
            Window.Closed += (_, _) => Closed++;
            Window.Closing += (_, e) =>
            {
                if (Close.HoldsOff(e) || Close.Confirmed) return;
                Run = Close.RunAsync(e, () => { Asked++; return Ask(); }, () => { Stops++; return Stop(); });
            };
        }
    }

    /// <summary>The reported error: nothing was left to stop, so the window was closed from inside its own Closing.</summary>
    [Fact]
    public void A_server_that_exited_while_the_question_was_open_still_closes_the_window() => Ui(async () =>
    {
        var host = new Host();
        host.Window.Close();
        await host.Run;
        Assert.Equal((1, 1, 1), (host.Asked, host.Stops, host.Closed));
    });

    [Fact]
    public void The_window_stays_until_the_server_has_stopped() => Ui(async () =>
    {
        var stopped = new TaskCompletionSource();
        var host = new Host { Stop = () => stopped.Task };
        host.Window.Close();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(0, host.Closed);

        stopped.SetResult();
        await host.Run;
        Assert.Equal((1, 1, 1), (host.Asked, host.Stops, host.Closed));
    });

    [Fact]
    public void Pressing_X_again_while_the_server_stops_neither_asks_nor_stops_again() => Ui(async () =>
    {
        var stopped = new TaskCompletionSource();
        var host = new Host { Stop = () => stopped.Task };
        host.Window.Close();
        host.Window.Close();
        host.Window.Close();
        Assert.Equal((1, 1, 0), (host.Asked, host.Stops, host.Closed));

        stopped.SetResult();
        await host.Run;
        Assert.Equal((1, 1, 1), (host.Asked, host.Stops, host.Closed));
    });

    [Fact]
    public void No_leaves_the_window_open_and_the_next_X_asks_again() => Ui(async () =>
    {
        var host = new Host { Ask = () => false };
        host.Window.Close();
        await host.Run;
        Assert.Equal((1, 0, 0), (host.Asked, host.Stops, host.Closed));

        host.Ask = () => true;
        host.Window.Close();
        await host.Run;
        Assert.Equal((2, 1, 1), (host.Asked, host.Stops, host.Closed));
    });

    [Fact]
    public void A_stop_that_fails_leaves_a_window_that_can_still_be_closed() => Ui(async () =>
    {
        var host = new Host { Stop = () => Task.FromException(new TimeoutException()) };
        host.Window.Close();
        await Assert.ThrowsAsync<TimeoutException>(() => host.Run);
        Assert.Equal(0, host.Closed);

        host.Stop = () => Task.CompletedTask;
        host.Window.Close();
        await host.Run;
        Assert.Equal(1, host.Closed);
    });

    /// <summary>Runs on an STA thread with a running dispatcher, which the awaits come back to as they do in the app.</summary>
    private static void Ui(Func<Task> action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); }
                catch (Exception ex) { failure = ex; }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "UI test did not finish");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
