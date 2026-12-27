using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using ModderLords.App.ViewModels;
using ModderLords.Coop.Launch;
using ModderLords.Core.Reports;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>Update server on the Host tab. The restart itself needs a server, so it is checked in the running app.</summary>
public class UpdateServerTests
{
    [Fact]
    public void An_update_stops_before_it_would_change_the_game_version()
    {
        Assert.Contains("v1.5.6", HostViewModel.OtherGame("v1.5.6.1234", "v1.5.7"));
        Assert.Null(HostViewModel.OtherGame("v1.5.7.1234", "v1.5.7"));
        Assert.Null(HostViewModel.OtherGame(null, "v1.5.7"));
    }

    [Fact]
    public void Each_change_reads_as_a_line()
    {
        Assert.Equal("Smith v1.0.0 → v1.1.0", HostViewModel.Describe(new ServerUpdate.Change("Smith", "v1.0.0", "v1.1.0")));
        Assert.Equal("Smith v1.0.0 is new", HostViewModel.Describe(new ServerUpdate.Change("Smith", null, "v1.0.0")));
        Assert.Equal("Smith goes", HostViewModel.Describe(new ServerUpdate.Change("Smith", "v1.0.0", null)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 5)]
    public void Players_online_get_five_minutes_unless_the_host_says_otherwise(int online, int minutes) => Sta(() =>
    {
        var window = new UpdateServerWindow(new(["Smith v1.0.0 → v1.1.0"], online, new LiveServerMark("lab-rat", 2)));
        Assert.Equal(TimeSpan.FromMinutes(minutes), window.Answer.Wait);
        Assert.Equal(Visibility.Collapsed, ((TextBlock)window.FindName("NoWarning")).Visibility);
        ((TextBox)window.FindName("LiveChanges")).Text = "One.\r\n\r\n Two. ";
        Assert.Equal(["One.", "Two."], window.Answer.LiveChanges);
        window.Close();
    });

    [Fact]
    public void A_server_that_cannot_warn_its_players_says_so() => Sta(() =>
    {
        var window = new UpdateServerWindow(new([], 2, null, CanWarn: false));
        Assert.Equal(Visibility.Visible, ((TextBlock)window.FindName("NoWarning")).Visibility);
        Assert.DoesNotContain("warned", ((TextBlock)window.FindName("WarnNote")).Text);
        window.Close();
    });

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)), "UI test did not finish");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
