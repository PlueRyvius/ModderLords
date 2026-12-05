using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using ModderLords.App.Help;
using ModderLords.App.Localization;

namespace ModderLords.App;

/// <summary>
/// Searchable help (<see cref="HelpLibrary"/>): a search box and topic list on the left, the article on the right.
/// Opened by Help on the top bar or F1, which opens the article for the tab in front. Not modal.
/// </summary>
public partial class HelpWindow : Window
{
    private readonly HelpViewModel _vm;
    private readonly Func<string, bool> _goToTab;
    private readonly Action _reportProblem;
    private readonly Stack<HelpArticle> _history = new();
    private HelpArticle? _shown;
    private bool _navigatingBack;
    private bool _followingLink;

    /// <param name="goToTab">Brings the main window's tab (English header) to the front; false when it is hidden.</param>
    /// <param name="reportProblem">Opens Report a problem on the main window.</param>
    public HelpWindow(HelpLibrary library, Func<string, bool> goToTab, Action reportProblem)
    {
        InitializeComponent();
        _goToTab = goToTab;
        _reportProblem = reportProblem;
        _vm = new HelpViewModel(library);
        DataContext = _vm;
        _vm.PropertyChanged += Vm_PropertyChanged;
        InputBindings.Add(new KeyBinding(new RelayKey(FocusSearch), Key.F1, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayKey(FocusSearch), Key.F, ModifierKeys.Control));
        Loaded += (_, _) => { ShowSelected(); FocusSearch(); };
    }

    /// <summary>Shows one article, as F1 does for the tab in front.</summary>
    public void ShowArticle(HelpArticle? article)
    {
        if (article is not null) _vm.Show(article);
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HelpViewModel.Selected)) ShowSelected();
    }

    private void ShowSelected()
    {
        var article = _vm.Selected?.Article;
        if (article == _shown) return;
        // Back returns from a link followed inside an article, not from picking another topic or searching.
        if (_shown is not null && _followingLink) _history.Push(_shown);
        else if (!_navigatingBack) _history.Clear();
        _shown = article;
        BackButton.Visibility = _history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_vm.Selected is not null) ResultsList.ScrollIntoView(_vm.Selected);

        if (article is null)
        {
            ArticleTitle.Text = "";
            ArticleParent.Text = "";
            GoToTabButton.Visibility = Visibility.Collapsed;
            ArticleView.Document = new FlowDocument();
            return;
        }

        ArticleTitle.Text = article.Title;
        ArticleParent.Text = article.Parent ?? "";
        GoToTabButton.Visibility = article.Tab is null ? Visibility.Collapsed : Visibility.Visible;
        GoToTabButton.Content = article.Tab is null ? "" : Loc.F("Go to the {0} tab", Loc.T(article.Tab));

        var renderer = new HelpRenderer(_vm.Terms, OpenLink);
        var doc = renderer.Render(article.Body);
        // A section with sub-articles ends with links to them, so a reader of "How do I…" sees every question.
        var children = _vm.Library.Children(article).ToList();
        if (children.Count > 0)
        {
            var list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 4, 0, 0) };
            foreach (var child in children)
            {
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
                renderer.AddInlines(p.Inlines, $"[{child.Title}](#{child.Anchor})");
                list.ListItems.Add(new ListItem(p));
            }
            doc.Blocks.Add(new Paragraph(new Bold(new Run(Loc.T("In this section")))) { Margin = new Thickness(0, 8, 0, 2) });
            doc.Blocks.Add(list);
        }
        ArticleView.Document = doc;
    }

    private void OpenLink(string href)
    {
        var (article, external) = _vm.Library.ResolveLink(href);
        if (article is not null)
        {
            _followingLink = true;
            try { _vm.Show(article); }
            finally { _followingLink = false; }
        }
        else if (external is not null) OpenUrl(external.AbsoluteUri);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count == 0) return;
        _navigatingBack = true;
        try { _vm.Show(_history.Pop()); }
        finally { _navigatingBack = false; }
        BackButton.Visibility = _history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GoToTab_Click(object sender, RoutedEventArgs e)
    {
        if (_shown?.Tab is not { } tab) return;
        if (!_goToTab(tab))
            MessageBox.Show(this, Loc.F("The {0} tab is not shown right now.", Loc.T(tab)), Loc.T("ModderLords help"),
                MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Down from the search box goes into the list; Escape clears the search first, then closes.
        if (e.Key == Key.Down && ResultsList.Items.Count > 0)
        {
            ResultsList.Focus();
            if (ResultsList.ItemContainerGenerator.ContainerFromItem(ResultsList.SelectedItem ?? ResultsList.Items[0]) is UIElement item) item.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
        {
            _vm.Query = "";
            e.Handled = true;
        }
    }

    private void ReportProblem_Click(object sender, RoutedEventArgs e) => _reportProblem();
    private void FullGuide_Click(object sender, RoutedEventArgs e) => OpenUrl(HelpLibrary.GuideUrl);
    private void Readme_Click(object sender, RoutedEventArgs e) => OpenUrl(HelpLibrary.ReadmeUrl);
    private void Issues_Click(object sender, RoutedEventArgs e) => OpenUrl(HelpLibrary.RepoUrl + "/issues");

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Could not open the link"), MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>A key binding's command that just runs an action.</summary>
    private sealed class RelayKey(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }
}
