using System.Windows.Input;
using ModderLords.App.ViewModels;
using ModderLords.Coop.Live;
using Xunit;

namespace ModderLords.App.Tests;

public sealed class LiveSettingsButtonsTests
{
    /// <summary>
    /// A button asks its command only when told to. Going from a profile with no reported settings to one with some
    /// left Apply grey, with a mod selected and edited, until Reload was pressed.
    /// </summary>
    [Fact]
    public void Apply_and_Revert_turn_on_when_a_profile_with_settings_is_opened()
    {
        var with = "settings " + Guid.NewGuid().ToString("N");
        SettingsOverridesStore.SaveCache(with, new LiveSettingsDocument
        {
            WrittenAt = DateTime.UtcNow,
            Objects = [new() { SettingsId = "Smith_v1", DisplayName = "Smith", Groups = [new() { Name = "All", Properties = [new() { Id = "A", DisplayName = "A", Value = "x", Editable = true }] }] }],
        });
        var live = new LiveSettingsViewModel();
        live.OnProfileSelected("settings " + Guid.NewGuid().ToString("N"));
        var commands = new ICommand[] { live.ApplyCommand, live.RevertCommand };
        var shown = commands.Select(c => c.CanExecute(null)).ToArray();   // what each button last heard
        for (var i = 0; i < commands.Length; i++) { var n = i; commands[n].CanExecuteChanged += (_, _) => shown[n] = commands[n].CanExecute(null); }
        Assert.Equal([false, false], shown);

        live.OnProfileSelected(with);
        Assert.Equal([true, true], shown);
    }
}
