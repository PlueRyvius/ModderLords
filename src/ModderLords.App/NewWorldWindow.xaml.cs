using System.Windows;
using ModderLords.App.Localization;
using ModderLords.App.ViewModels;
using ModderLords.Coop.Config;
using ModderLords.Coop.Launch;
using ModderLords.Core.Profiles;

namespace ModderLords.App;

/// <summary>
/// The New world box (<see cref="NewWorldChoices"/>): shown before a Host launch that is about to make a new world,
/// with the settings that world keeps for good. Create returns <see cref="Answer"/>; Cancel, closing the window and
/// Review Gameplay settings launch nothing.
/// </summary>
public partial class NewWorldWindow : Window
{
    private readonly NewWorldChoices.Current _current;
    private readonly Func<string, bool> _saveExists;

    /// <summary>What the host picked; set when the window closes with Create.</summary>
    public NewWorldChoices.Answer? Answer { get; private set; }

    /// <summary>The host asked to see the Gameplay tab instead of launching.</summary>
    public bool ReviewGameplayRequested { get; private set; }

    public NewWorldWindow(NewWorldChoices.Current current, Func<string, bool> saveExists,
        IReadOnlyList<GameplayPresetChoice> presets, string difficultySummary, IReadOnlyList<ServerVisibility> visibilities)
    {
        InitializeComponent();
        _current = current;
        _saveExists = saveExists;
        NameBox.Text = current.SaveName;

        GenerateBox.IsChecked = current.IsTaom || current.GenerateWithMods;
        GenerateBox.IsEnabled = current.HasMods && !current.IsTaom;
        GenerateBox.Visibility = current.HasMods || current.IsTaom ? Visibility.Visible : Visibility.Collapsed;

        WarSailsBox.IsChecked = current.BuildCanRunWarSails && current.WarSailsOn;
        WarSailsBox.Visibility = NewWorldChoices.OffersWarSails(current) ? Visibility.Visible : Visibility.Collapsed;

        // Custom is offered only when the values are custom now: it means "keep them as they are".
        var offered = presets.Where(p => p.Name != DifficultyPresets.Custom || current.DifficultyPreset == DifficultyPresets.Custom).ToList();
        PresetBox.ItemsSource = offered;
        PresetBox.SelectedItem = offered.FirstOrDefault(p => p.Name.Equals(current.DifficultyPreset, StringComparison.OrdinalIgnoreCase)) ?? offered.LastOrDefault();
        DifficultyText.Text = difficultySummary;

        var server = current.ServerNow;
        ServerNameBox.Text = server.ServerName;
        PasswordBox.Text = server.Password;
        SteamBox.IsChecked = server.Steam;
        VisibilityBox.ItemsSource = visibilities;
        VisibilityBox.SelectedItem = server.Visibility;
        SyncBox.IsChecked = server.SettingsSync;
        GuardsBox.IsChecked = server.CompatGuards;
        CacheBox.IsChecked = server.UseModDistanceCache;

        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
        Update();
    }

    private NewWorldChoices.Answer Picked() => new(NameBox.Text, GenerateBox.IsChecked == true, WarSailsBox.IsChecked == true,
        (PresetBox.SelectedItem as GameplayPresetChoice)?.Name ?? _current.DifficultyPreset,
        new NewWorldChoices.ServerChoices(ServerNameBox.Text, PasswordBox.Text, SteamBox.IsChecked == true,
            VisibilityBox.SelectedItem is ServerVisibility v ? v : _current.ServerNow.Visibility,
            SyncBox.IsChecked == true, GuardsBox.IsChecked == true, CacheBox.IsChecked == true));

    private void Changed(object sender, RoutedEventArgs e) => Update();

    private void Update()
    {
        // Events fire while InitializeComponent is still building the controls.
        if (CreateButton is null || ProblemText is null || GenerateText is null || WarSailsText is null || CacheBox is null
            || VisibilityBox is null || SyncBox is null || GuardsBox is null || ServerNameBox is null || PasswordBox is null) return;
        VisibilityBox.IsEnabled = SteamBox.IsChecked == true;
        var answer = Picked();
        var mods = _current.ModCount;
        GenerateText.Text =
            _current.IsTaom ? Loc.T("TAOM worlds are always made with your mods, in an extra engine run before the server starts.")
            : !_current.HasMods ? Loc.T("No mods are enabled, so this is a Bannerlord world without mods.")
            : answer.GenerateWithMods ? Loc.F("On: the engine runs once with your {0} mod(s) loaded and makes the world from them before the server starts. This takes a few extra minutes, longer with heavy mods.", mods)
            : Loc.F("Off: the world is a copy of Coop's vanilla world, so it has none of your {0} mod(s) in it. Mods that set up the campaign when it starts will be missing from it.", mods);
        WarSailsText.Text = NewWorldChoices.OffersWarSails(_current)
            ? Loc.T("The world remembers this, and Coop will not load it with War Sails the other way round. Players join with War Sails on when this is on, and off when it is off.")
            : Loc.T("This Coop server cannot run War Sails, so the world is made without it.");

        var problem = NewWorldChoices.Problem(_current, answer, _saveExists);
        var syncNeeds = string.Join(", ", _current.SyncNeeds.Select(Loc.T));
        ProblemText.Text = problem is null ? "" : string.Format(Loc.T(problem), answer.SaveName.Trim(), syncNeeds);
        ProblemText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        CreateButton.IsEnabled = problem is null;
    }

    private void Create(object sender, RoutedEventArgs e)
    {
        var answer = Picked();
        if (NewWorldChoices.Problem(_current, answer, _saveExists) is not null) return;
        Answer = answer;
        DialogResult = true;
    }

    private void ReviewGameplay(object sender, RoutedEventArgs e)
    {
        ReviewGameplayRequested = true;
        DialogResult = false;
    }
}
