using ModderLords.App.Controls;
using ModderLords.Core.Support;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>
/// Which choice a Why? link explains, and how I have a problem names it. The record is one per process, so each test
/// uses keys of its own rather than resetting it under other tests.
/// </summary>
public sealed class WhyLinkTests
{
    private static string Key(string name) => $"whytest.{Guid.NewGuid():N}.{name}";

    [Fact]
    public void A_link_shows_only_for_a_choice_that_took_something_away()
    {
        var shown = Key("shown");
        var hidden = Key("hidden");
        DecisionRecord.Shown(shown, true, "Here.");
        DecisionRecord.Shown(hidden, false, "Not offered on this server.");

        Assert.Null(WhyLink.Pick(shown));
        Assert.Equal("Not offered on this server.", WhyLink.Pick(hidden)!.Reason);
        Assert.Null(WhyLink.Pick(null));
        Assert.Null(WhyLink.Pick(Key("never")));
    }

    [Fact]
    public void Of_several_keys_the_newest_notable_choice_wins()
    {
        var older = Key("older");
        var newer = Key("newer");
        var fine = Key("fine");
        DecisionRecord.Allowed(older, false, "Old refusal.");
        Thread.Sleep(5);
        DecisionRecord.Allowed(newer, false, "New refusal.");
        DecisionRecord.Allowed(fine, true, "Fine.");

        Assert.Equal("New refusal.", WhyLink.Pick($"{older}, {newer},{fine}")!.Reason);
    }

    [Fact]
    public void A_choice_made_right_again_hides_its_link()
    {
        var key = Key("launch");
        DecisionRecord.Allowed(key, false, "No server found.");
        Assert.NotNull(WhyLink.Pick(key));
        DecisionRecord.Allowed(key, true, "Ready to start.");
        Assert.Null(WhyLink.Pick(key));
    }

    [Fact]
    public void I_have_a_problem_names_choices_in_words()
    {
        var at = DateTime.UtcNow;
        Decision D(string key, string outcome) => new(key, outcome, "Because.", new Dictionary<string, string>(), at);

        Assert.Equal("Diplomacy on the server (left out)", ChoseItem.Name(D("server.mod.Diplomacy", "left out")));
        Assert.Equal("Starting the server", ChoseItem.Name(D("server.launch", "refused")));
        Assert.Equal("some.new.key", ChoseItem.Name(D("some.new.key", "refused")));

        var items = ChoseItem.Notable([D("server.launch", "allowed"), D("server.join", "refused")]);
        Assert.Equal(["server.join"], items.Select(i => i.Key));
    }

    [Fact]
    public void A_link_in_a_window_appears_when_a_choice_is_refused_on_another_thread()
    {
        var key = Key("live");
        Exception? failure = null;
        var sta = new Thread(() =>
        {
            try
            {
                var link = new WhyLink { Keys = $"{Key("other")},{key}" };
                var window = new System.Windows.Window
                {
                    Content = link, ShowActivated = false, ShowInTaskbar = false,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 200, Height = 100,
                };
                window.Show();
                Pump();
                Assert.Equal(System.Windows.Visibility.Collapsed, link.Visibility);

                Task.Run(() => DecisionRecord.Allowed(key, false, "Port in use.")).Wait();
                Pump();
                Assert.Equal(System.Windows.Visibility.Visible, link.Visibility);
                Assert.Equal("Port in use.", link.ToolTip);
                window.Close();
            }
            catch (Exception ex) { failure = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (failure is not null) throw failure;
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Thread.Sleep(20);
        }
    }
}
