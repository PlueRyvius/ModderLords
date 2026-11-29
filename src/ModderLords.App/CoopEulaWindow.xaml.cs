using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ModderLords.App.Localization;
using ModderLords.Coop.Launch;

namespace ModderLords.App;

/// <summary>
/// Shows Coop's server terms (<see cref="CoopEula"/>) in full, one tab per document, as the server package ships them.
/// The agreement box unlocks only once every document has been scrolled to its end, and Accept only once the host has
/// ticked it themselves. Closing the window, or Decline, accepts nothing.
/// </summary>
public partial class CoopEulaWindow : Window
{
    private readonly HashSet<string> _readToEnd = [];
    private readonly IReadOnlyList<CoopEula.Document> _documents;

    public CoopEulaWindow(IReadOnlyList<CoopEula.Document> documents)
    {
        InitializeComponent();
        _documents = documents;
        IntroText.Text = Loc.T("Bannerlord Coop's dedicated server will not start until you accept its terms. These are Coop's own documents, "
            + "exactly as they came with your server. ModderLords does not accept them for you. Read both to the end to continue.");
        foreach (var document in documents)
        {
            var text = new TextBox
            {
                Text = document.Text,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
                FontFamily = new FontFamily("Consolas"),
                Padding = new Thickness(6),
                ToolTip = document.Path,
            };
            // Fires on the first layout too, so a document short enough to fit counts as read once it is shown.
            text.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
            {
                if (e.ExtentHeight > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 2) MarkRead(document.Name);
            }));
            Documents.Items.Add(new TabItem { Header = document.Name, Content = text });
        }
        Documents.SelectedIndex = 0;
        UpdateProgress();
    }

    private void MarkRead(string name)
    {
        if (!_readToEnd.Add(name)) return;
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        var left = _documents.Where(d => !_readToEnd.Contains(d.Name)).Select(d => d.Name).ToList();
        AgreeBox.IsEnabled = left.Count == 0;
        ProgressText.Text = left.Count == 0 ? "" : Loc.F("Scroll to the end of: {0}", string.Join(", ", left));
        ProgressText.Visibility = left.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AgreeChanged(this, null!);
    }

    private void AgreeChanged(object sender, RoutedEventArgs e)
    {
        if (AcceptButton is null) return;
        AcceptButton.IsEnabled = AgreeBox.IsEnabled && AgreeBox.IsChecked == true;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!(AgreeBox.IsEnabled && AgreeBox.IsChecked == true)) return;
        DialogResult = true;
    }
}
