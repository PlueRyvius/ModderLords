using System.Windows;
using System.Windows.Controls;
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

    /// <summary>A line of the side list of mods.</summary>
    /// <param name="Muted">Greyed: a mod that is Client only on the Mods tab (stored as DependencyOnly), whose campaign-start setup won't run.</param>
    public sealed record ModLine(string Text, bool Muted);

    /// <summary>A Steam visibility with the words the box shows for it.</summary>
    private sealed record VisibilityChoice(ServerVisibility Value, string Label);

    /// <summary>What the host picked; set when the window closes with Create.</summary>
    public NewWorldChoices.Answer? Answer { get; private set; }

    /// <summary>The tab the host asked to see instead of launching (English header), or null.</summary>
    public string? ReviewTab { get; private set; }

    public NewWorldWindow(NewWorldChoices.Current current, Func<string, bool> saveExists,
        IReadOnlyList<GameplayPresetChoice> presets, string difficultySummary, IReadOnlyList<ServerVisibility> visibilities,
        bool steamListing = true)
    {
        InitializeComponent();
        // A server on a Linux machine has no Steam listing: players join it by its address.
        if (!steamListing) SteamLabel.Visibility = SteamRow.Visibility = SteamText.Visibility = Visibility.Collapsed;
        MaxHeight = SystemParameters.WorkArea.Height * 0.95;
        _current = current;
        _saveExists = saveExists;
        NameBox.Text = current.SaveName;

        GenerateBox.IsChecked = current.IsTaom || current.GenerateWithMods;
        GenerateBox.IsEnabled = current.HasMods && !current.IsTaom;
        GenerateBox.Visibility = current.HasMods || current.IsTaom ? Visibility.Visible : Visibility.Collapsed;

        WarSailsBox.IsChecked = NewWorldChoices.StartsWithWarSails(current);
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
        // Said as who sees it: "None" next to a ticked Steam box read as a contradiction.
        var choices = visibilities.Select(v => new VisibilityChoice(v, v switch
        {
            ServerVisibility.Public => Loc.T("everyone"),
            ServerVisibility.FriendsOnly => Loc.T("my Steam friends"),
            _ => Loc.T("nobody (hidden)"),
        })).ToList();
        VisibilityBox.ItemsSource = choices;
        VisibilityBox.SelectedItem = choices.FirstOrDefault(c => c.Value == server.Visibility);
        SyncBox.IsChecked = server.SettingsSync;
        GuardsBox.IsChecked = server.CompatGuards;
        // The Mod settings tab is open only with Settings sync on, as the profile has it now.
        ModSettingsLink.Visibility = server.SettingsSync ? Visibility.Visible : Visibility.Collapsed;

        ModsList.ItemsSource = current.Mods.Select(m => m.DependencyOnly
            ? new ModLine(Loc.F("{0} (client only)", m.Name), true)
            : new ModLine(m.Name, false)).ToList();

        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
        Update();
    }

    private NewWorldChoices.Answer Picked() => new(NameBox.Text, GenerateBox.IsChecked == true, WarSailsBox.IsChecked == true,
        (PresetBox.SelectedItem as GameplayPresetChoice)?.Name ?? _current.DifficultyPreset,
        new NewWorldChoices.ServerChoices(ServerNameBox.Text, PasswordBox.Text, SteamBox.IsChecked == true,
            VisibilityBox.SelectedItem is VisibilityChoice v ? v.Value : _current.ServerNow.Visibility,
            SyncBox.IsChecked == true, GuardsBox.IsChecked == true));

    private void Changed(object sender, RoutedEventArgs e) => Update();

    private void Update()
    {
        // Events fire while InitializeComponent is still building the controls.
        if (CreateButton is null || ProblemText is null || ModsHeading is null || ModsNote is null || ModsScroll is null || GenerateText is null || WarSailsText is null || SetupText is null || ModSettingsPanel is null
            || VisibilityBox is null || SyncBox is null || GuardsBox is null || ServerNameBox is null || PasswordBox is null || SteamText is null) return;
        VisibilityBox.IsEnabled = SteamBox.IsChecked == true;
        SteamText.Text = SteamBox.IsChecked != true
            ? Loc.T("Not on Steam: players join by IP address, with the join port forwarded on your router.")
            : (VisibilityBox.SelectedItem as VisibilityChoice)?.Value switch
            {
                ServerVisibility.FriendsOnly => Loc.T("Your Steam friends see the server in Coop's server browser and join without port forwarding. Others join by IP address."),
                ServerVisibility.None => Loc.T("The server is hidden from Coop's server browser, so nobody finds it there: give players its address to join."),
                _ => Loc.T("Anyone sees the server in Coop's server browser and joins without port forwarding."),
            };
        var answer = Picked();
        var mods = _current.ModCount;
        GenerateText.Text =
            _current.IsTaom ? Loc.T("TAOM worlds are always made with your mods, in an extra engine run before the server starts.")
            : !_current.HasMods ? Loc.T("No mods are enabled, so this is a Bannerlord world without mods.")
            : answer.GenerateWithMods ? Loc.F("On: the engine runs once with your {0} mod(s) loaded and makes the world from them before the server starts. This takes a few extra minutes, longer with heavy mods.", mods)
            : Loc.F("Off: the world is a copy of Coop's vanilla world, so it has none of your {0} mod(s) in it. Mods that set up the campaign when it starts will be missing from it.", mods);
        // What a generated world misses, said only when the world is generated: a copy of the template runs no mod code.
        var generates = NewWorldChoices.Generates(_current, answer);
        SetupText.Text = _current.SkippedSetup.Count == 0 ? "" : Loc.F("{0}: Client only on the Mods tab, so their code won't run while the world is made, and anything they set up when a campaign starts will be missing from it. Give them another role if that matters.", string.Join(", ", _current.SkippedSetup));
        SetupText.Visibility = generates && _current.SkippedSetup.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ModSettingsPanel.Visibility = generates ? Visibility.Visible : Visibility.Collapsed;
        // The side list: the mods the world is made with, or why it has none. TAOM counts as generated.
        var inWorld = generates ? _current.Mods.Count : 0;
        ModsHeading.Text = Loc.F("In this world ({0})", inWorld);
        ModsNote.Text = !_current.HasMods ? Loc.T("No mods are enabled on the Mods tab.")
            : !generates ? Loc.T("None: this is Coop's vanilla world. Your mods still load when it is hosted.")
            : Loc.T("From the Mods tab, in load order.");
        ModsScroll.Visibility = generates ? Visibility.Visible : Visibility.Collapsed;
        WarSailsText.Text = !NewWorldChoices.OffersWarSails(_current)
            ? Loc.T("This Coop server is too old for War Sails, so the world is made without it. Owning War Sails isn't enough: the server needs Coop's build for Bannerlord v1.5.7 or later. Click Updates in the main window to get it, or point Folders… at a newer Coop server you already have.")
            : _current.HostHasWarSails == false
                ? Loc.T("Your game doesn't have War Sails, so you couldn't join a world made with it. Every player needs the DLC. Tick it only to host for players who own it.")
                : Loc.T("The world remembers this, and Coop will not load it with War Sails the other way round. Players join with War Sails on when this is on, and off when it is off.");
        WarSailsText.SetResourceReference(TextBlock.ForegroundProperty, _current.HostHasWarSails == false && WarSailsBox.IsChecked == true ? "WarningForeground" : "MutedForeground");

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

    private void ReviewGameplay(object sender, RoutedEventArgs e) => Review("Gameplay");

    private void ReviewModSettings(object sender, RoutedEventArgs e) => Review("Mod settings");

    private void Review(string tab)
    {
        ReviewTab = tab;
        DialogResult = false;
    }
}
