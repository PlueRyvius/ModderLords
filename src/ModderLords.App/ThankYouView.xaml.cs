using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ModderLords.App.Localization;
using ModderLords.Core.ThankYou;

namespace ModderLords.App;

/// <summary>The Thank you tab: donors, and the Claude tokens ModderLords and each mod's Coop support took.</summary>
public partial class ThankYouView : UserControl
{
    public ThankYouView()
    {
        InitializeComponent();
        DataContext = new ThankYouViewModel(ClaudeTokenCounts.Bundled());
    }

    // Suggestions are fetched only once someone opens the tab.
    private async void UserControl_Loaded(object sender, RoutedEventArgs e) =>
        await ((ThankYouViewModel)DataContext).Suggestions.EnsureLoadedAsync();
}

public sealed class ThankYouViewModel
{
    public sealed record Row(string Name, string Total, string TotalExact, FontWeight Weight);

    public ThankYouViewModel(ClaudeTokenCounts counts)
    {
        Donors = Core.ThankYou.Donors.All;
        Rows = counts.Groups
            .Select((g, i) => new Row(g.Name, ClaudeTokenCounts.Format(g.Total), Exact(g.Total), i == 0 ? FontWeights.SemiBold : FontWeights.Normal))
            .ToList();
        GrandTotal = ClaudeTokenCounts.Format(counts.GrandTotal);
        GrandTotalExact = Exact(counts.GrandTotal);
        AsOf = Loc.F("Counted as of {0}.", counts.AsOf);
        PartialNote = counts.Partial
            ? Loc.T("Partial: the work is spread across several PCs and these come from one of them, so the real totals are higher.")
            : "";
    }

    private static string Exact(long tokens) => Loc.F("{0} tokens", tokens.ToString("N0", CultureInfo.CurrentCulture));

    public ModSuggestionsViewModel Suggestions { get; } = new(ModSuggestionsClient.Endpoint);
    public IReadOnlyList<string> Donors { get; }
    public IReadOnlyList<Row> Rows { get; }
    public string GrandTotal { get; }
    public string GrandTotalExact { get; }
    public string AsOf { get; }
    public string PartialNote { get; }
}
