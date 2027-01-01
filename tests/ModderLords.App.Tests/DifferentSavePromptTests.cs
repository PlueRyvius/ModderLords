using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using ModderLords.App.ViewModels;
using ModderLords.Core.Profiles;
using ModderLords.Core.Support;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>The question before hosting another save than last time. The rules are in DifferentSaveCheckTests (Core).</summary>
[Collection("launch history")]
public class DifferentSavePromptTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_host_is_asked_with_both_names_and_the_answer_decides(bool answer) => Sta(async () =>
    {
        var profile = new Profile { Name = "Save prompt " + Guid.NewGuid().ToString("N")[..8] };
        var saves = Directory.CreateTempSubdirectory("ml-saves-").FullName;
        var (older, newest) = (profile.Name + " world", profile.Name + " world 1");
        try
        {
            foreach (var n in new[] { older, newest }) File.WriteAllText(Path.Combine(saves, n + ".sav"), "fixture only");
            LaunchHistory.Begin(LaunchHistoryTests.New(LaunchHistory.Code(newest)) with { Profile = LaunchHistory.Code(profile.Name), Served = true });
            var asked = new List<string>();
            var host = new MainViewModel(false) { Mode = AppMode.Host }.Host!;
            host.AskDifferentSave = text => { asked.Add(text); return answer; };

            profile.SaveName = newest;
            Assert.True(await host.ConfirmDifferentSave(profile, saves));
            Assert.Empty(asked);

            profile.SaveName = older;
            Assert.Equal(answer, await host.ConfirmDifferentSave(profile, saves));
            var text = Assert.Single(asked);
            Assert.Contains("Last time: " + newest + "\n", text);
            Assert.Contains("This launch: " + older + "\n", text);
        }
        finally { Directory.Delete(saves, true); }
    });

    [Fact]
    public void A_scheduled_restart_launches_the_save_that_ran_and_leaves_the_pick() => Sta(() =>
    {
        var main = new MainViewModel(false) { Mode = AppMode.Host, Profile = new Profile { Name = "Restart save", SaveName = "picked since" } };
        main.Host!._restartSave = "running";
        Assert.Equal("running", main.Host.LaunchSnapshot().SaveName);
        Assert.Equal("picked since", main.Profile.SaveName);
        main.Host._restartSave = null;
        Assert.Equal("picked since", main.Host.LaunchSnapshot().SaveName);
        return Task.CompletedTask;
    });

    [Fact]
    public void The_profile_open_last_opens_again()
    {
        Assert.Equal("B", MainViewModel.ProfileToOpen(["b", "A"], ["A", "B"]));
        Assert.Equal("A", MainViewModel.ProfileToOpen(["gone", "B"], ["A", "B"]));
        Assert.Equal("A", MainViewModel.ProfileToOpen([], ["A", "B"]));
        Assert.Equal("default", MainViewModel.ProfileToOpen([], []));
    }

    private static void Sta(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try { test().Pump(); } catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "UI test did not finish");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
