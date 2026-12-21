using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ModderLords.App.Localization;
using ModderLords.Core.Drops;

namespace ModderLords.App.ViewModels;

/// <summary>One dropped module in the preview: tick it to install it.</summary>
public partial class DropModRow : ObservableObject
{
    public DropModRow(DropModulePlan plan)
    {
        Plan = plan;
        _install = plan.InstallByDefault;
    }

    public DropModulePlan Plan { get; }
    public string Id => Plan.Id;
    public string Version => Plan.Version;

    [ObservableProperty] private bool _install;

    /// <summary>For a different build at the same version: replace the store's copy with this one.</summary>
    [ObservableProperty] private bool _replaceBuild;

    public bool IsDifferentBuild => Plan.Status == DropModuleStatus.DifferentBuild;

    public string StatusText => Plan.Status switch
    {
        DropModuleStatus.New => Loc.T("New"),
        DropModuleStatus.Newer => Loc.F("Newer than your {0}", Plan.InstalledVersion ?? "?"),
        DropModuleStatus.Same => Loc.T("Already installed"),
        DropModuleStatus.DifferentBuild => Loc.T("Same version, different files"),
        DropModuleStatus.Older => Loc.F("Older than your {0}", Plan.InstalledVersion ?? "?"),
        _ => "",
    };

    /// <summary>Missing requirements and warnings, one per line; empty when there are none.</summary>
    public string Details => string.Join(Environment.NewLine,
        (Plan.MissingDependencies.Count == 0 ? [] : new[] { Plan.MissingDependencies.Count == 1
            ? Loc.F("Needs {0}, which is not installed.", Plan.MissingDependencies[0])
            : Loc.F("Needs {0}, which are not installed.", string.Join(", ", Plan.MissingDependencies)) })
        .Concat(Plan.Sides.Count > 1 ? [Loc.T("Ships separate client and server copies; both are kept.")] : [])
        .Concat(Plan.Warnings));

    public bool HasDetails => Details.Length > 0;
}

/// <summary>One dropped file or folder in the preview.</summary>
public partial class DropPreviewItem : ObservableObject
{
    public DropPreviewItem(DropItem item, IReadOnlyList<DropModulePlan> plans)
    {
        Item = item;
        foreach (var p in plans) Mods.Add(new DropModRow(p));
    }

    public DropItem Item { get; }
    public string Name => Item.Name;
    public ObservableCollection<DropModRow> Mods { get; } = new();
    public bool IsMods => Item.Kind == DropKind.Mods;

    public string KindText => Item.Kind switch
    {
        DropKind.Mods => Mods.Count == 1 ? Loc.T("1 mod") : Loc.F("{0} mods", Mods.Count),
        DropKind.CoopClient => Loc.T("Bannerlord Coop (game client)"),
        DropKind.CoopServer => Loc.T("Bannerlord Coop dedicated server"),
        DropKind.ModList => Loc.T("Shared mod list"),
        DropKind.Character => Loc.T("Character file"),
        DropKind.Save => Loc.T("Saved game"),
        DropKind.Logs => Loc.T("Game logs"),
        _ => Loc.T("Not something ModderLords can use"),
    };

    /// <summary>Why nothing happens with it, notes from reading it, and what the drop will do.</summary>
    public string Notes => string.Join(Environment.NewLine,
        new[] { Item.Problem, Action }.Where(s => !string.IsNullOrEmpty(s)).Concat(Item.Notes));

    public bool HasNotes => Notes.Length > 0;

    /// <summary>What happens with a kind that is not a set of mods; set by the main view model.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Notes), nameof(HasNotes))]
    private string? _action;

    /// <summary>
    /// The checkbox for a kind that is not a set of mods, shown when ModderLords can do something with it now
    /// (<see cref="ActLabel"/> says what). Set by the main view model before the preview opens.
    /// </summary>
    public bool CanAct { get; set; }
    public string ActLabel { get; set; } = "";
    public bool ShowAct => !IsMods && CanAct;
    [ObservableProperty] private bool _act;

    /// <summary>A text box some kinds need: the folder for a server, the name for a save. Hidden when null.</summary>
    public string? InputLabel { get; set; }
    public bool HasInput => InputLabel is not null;

    /// <summary>Checks <see cref="Input"/>; the reason it cannot be used, or null.</summary>
    public Func<string, string?>? CheckInput { get; set; }

    [ObservableProperty] private string _input = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasInputProblem))] private string? _inputProblem;
    public bool HasInputProblem => !string.IsNullOrEmpty(InputProblem);

    partial void OnInputChanged(string value) => InputProblem = CheckInput?.Invoke(value.Trim());

    /// <summary>Sets the input and checks it. Call after <see cref="CheckInput"/>.</summary>
    public void SetInput(string value)
    {
        Input = value;
        InputProblem = CheckInput?.Invoke(value.Trim());
    }
}

/// <summary>
/// The preview shown for every drop before anything is written: each file, what it is, and for mods which to
/// install, into which profile, and whether to copy them into the game's Modules folder too.
/// </summary>
public partial class DropPreviewViewModel : ObservableObject
{
    public DropPreviewViewModel(IEnumerable<DropPreviewItem> items, IEnumerable<string> profiles, string? selectedProfile, bool canCopyToModules)
    {
        foreach (var i in items) Items.Add(i);
        ProfileChoices.Add(NoProfile);
        foreach (var p in profiles) ProfileChoices.Add(p);
        _selectedProfile = selectedProfile is not null && ProfileChoices.Contains(selectedProfile) ? selectedProfile : NoProfile;
        CanCopyToModules = canCopyToModules;
    }

    /// <summary>The choice that installs into the store without touching any profile.</summary>
    public static string NoProfile => Loc.T("(do not add to a profile)");

    public ObservableCollection<DropPreviewItem> Items { get; } = new();
    public ObservableCollection<string> ProfileChoices { get; } = new();

    [ObservableProperty] private string _selectedProfile;

    /// <summary>The profile to add installed mods to, or null for none.</summary>
    public string? TargetProfile => SelectedProfile == NoProfile ? null : SelectedProfile;

    /// <summary>Player mode with a game found. Host mode never writes the game's folder.</summary>
    public bool CanCopyToModules { get; }

    [ObservableProperty] private bool _copyToModules;

    public bool HasMods => Items.Any(i => i.IsMods && i.Mods.Count > 0);

    /// <summary>The other kinds ticked to act on.</summary>
    public IEnumerable<DropPreviewItem> ChosenOthers => Items.Where(i => i.ShowAct && i.Act);

    /// <summary>The rows ticked to install, with the drop each belongs to.</summary>
    public IEnumerable<(DropPreviewItem Item, DropModRow Row)> Chosen =>
        Items.SelectMany(i => i.Mods.Where(r => r.Install).Select(r => (i, r)));
}
