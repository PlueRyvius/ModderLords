using System.Windows;
using ModderLords.App.Localization;
using ModderLords.App.ViewModels;
using ModderLords.Coop.Launch;

namespace ModderLords.App;

/// <summary>Shows what Update server will change, and asks how long to warn the players.</summary>
public partial class UpdateServerWindow : Window
{
    private sealed record Wait(string Label, int Minutes) { public override string ToString() => Label; }

    public UpdateServerWindow(HostViewModel.UpdateQuestion question)
    {
        InitializeComponent();
        ChangesTitle.Text = question.Changes.Count == 0
            ? Loc.T("Nothing has changed since the server started. This restarts it with the same files.")
            : Loc.T("What changes:");
        ChangesList.ItemsSource = question.Changes;
        PlayersNote.Visibility = question.Changes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (question.Live is { } live)
        {
            LivePanel.Visibility = Visibility.Visible;
            LiveTitle.Text = Loc.F("Live Server {0}: this becomes revision {1}", live.Server, live.Revision);
        }
        NoWarning.Visibility = question.CanWarn ? Visibility.Collapsed : Visibility.Visible;
        WarnNote.Text = question.CanWarn
            ? Loc.T("Unless it restarts now, players are warned in game first. The server saves, stops, backs the world up and starts again with the new files.")
            : Loc.T("The server saves, stops, backs the world up and starts again with the new files.");
        WaitBox.ItemsSource = ServerUpdate.Waits.Select(m => new Wait(m switch
        {
            0 => Loc.T("now, without a warning"),
            1 => Loc.T("in 1 minute"),
            _ => Loc.F("in {0} minutes", m),
        }, m)).ToList();
        // Nobody to warn, nothing to wait for.
        WaitBox.SelectedIndex = question.PlayersOnline == 0 ? 0 : ServerUpdate.Waits.ToList().IndexOf(5);
    }

    public HostViewModel.UpdateAnswer Answer => new(TimeSpan.FromMinutes(((Wait)WaitBox.SelectedItem).Minutes),
        LiveChanges.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList());

    private void Ok(object sender, RoutedEventArgs e) => DialogResult = true;
}
