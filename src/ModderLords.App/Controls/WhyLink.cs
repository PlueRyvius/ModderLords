using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using ModderLords.App.Localization;
using ModderLords.Core.Support;

namespace ModderLords.App.Controls;

/// <summary>
/// A "Why?" link beside something ModderLords hid, refused or left out. It reads the decision record
/// (<see cref="DecisionRecord"/>): <see cref="Keys"/> names one or more choices, comma-separated, and the link shows
/// only while the newest of them took something away (<see cref="DecisionRecord.IsNotable"/>). Hovering shows the
/// reason; clicking shows it in a box, so it works from the keyboard too. It follows the record as it changes.
/// </summary>
public sealed class WhyLink : TextBlock
{
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(
        nameof(Keys), typeof(string), typeof(WhyLink), new PropertyMetadata(null, (d, _) => ((WhyLink)d).Refresh()));

    /// <summary>The choices this link explains: decision keys, comma-separated, such as <c>server.mod.Diplomacy</c>.</summary>
    public string? Keys
    {
        get => (string?)GetValue(KeysProperty);
        set => SetValue(KeysProperty, value);
    }

    private Decision? _shown;

    public WhyLink()
    {
        var link = new Hyperlink(new Run(Loc.T("Why?")));
        link.Click += (_, _) => Explain();
        Inlines.Add(link);
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
        ToolTipService.SetShowDuration(this, 60_000);
        Loaded += (_, _) =>
        {
            DecisionRecord.Changed += OnChanged;
            Refresh();
        };
        Unloaded += (_, _) => DecisionRecord.Changed -= OnChanged;
    }

    /// <summary>The choice the link explains now: the newest notable one among <paramref name="keys"/>, or null.</summary>
    public static Decision? Pick(string? keys)
    {
        if (string.IsNullOrWhiteSpace(keys)) return null;
        return keys.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(DecisionRecord.Latest)
            .Where(d => d is not null && DecisionRecord.IsNotable(d))
            .OrderByDescending(d => d!.AtUtc)
            .FirstOrDefault();
    }

    /// <summary>The reason as a player reads it, translated when the reason is a fixed sentence the app knows.</summary>
    public static string Text(Decision decision) => Loc.T(decision.Reason);

    // The record raises Changed on whichever thread made the choice (preflight and preparing run on worker threads),
    // and Keys is a dependency property that only the UI thread may read. So nothing here is touched before the hop.
    private void OnChanged(Decision decision) => Dispatcher.BeginInvoke(() =>
    {
        var keys = Keys;
        if (keys is not null && keys.Split(',').Any(k => k.Trim().Equals(decision.Key, StringComparison.OrdinalIgnoreCase)))
            Refresh();
    });

    private void Refresh()
    {
        _shown = Pick(Keys);
        Visibility = _shown is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTip = _shown is null ? null : Text(_shown);
    }

    private void Explain()
    {
        if (_shown is null) return;
        if (Window.GetWindow(this) is { } owner)
            MessageBox.Show(owner, Text(_shown), Loc.T("Why?"), MessageBoxButton.OK, MessageBoxImage.Information);
        else
            MessageBox.Show(Text(_shown), Loc.T("Why?"), MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
