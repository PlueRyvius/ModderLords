using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModderLords.App.Localization;
using ModderLords.Core.Compat;

namespace ModderLords.App.ViewModels;

/// <summary>One mod in the Supported mods tab: collapsed to its name and status, expanded to what ModderLords does for it.</summary>
public partial class SupportedModRow : ObservableObject
{
    public SupportedModRow(SupportedMod mod) => Mod = mod;

    public SupportedMod Mod { get; }
    public string Name => Mod.Name;
    public string Summary => Mod.Summary;
    public IReadOnlyList<string> Details => Mod.Details;
    public IReadOnlyList<string> Setup => Mod.Setup;
    public IReadOnlyList<string> Limits => Mod.Limits;
    public bool HasDetails => Mod.Details.Count > 0;
    public bool HasSetup => Mod.Setup.Count > 0;
    public bool HasLimits => Mod.Limits.Count > 0;
    public string StatusText => Mod.Status switch
    {
        "Works" => Loc.T("Works"),
        "Settings" => Loc.T("Works with Settings sync"),
        "Partial" => Loc.T("Partly works"),
        "Broken" => Loc.T("Does not work"),
        _ => Mod.Status,
    };
    public string Ids => Loc.T("Module id: ") + string.Join(", ", Mod.ModuleIds);
    public string Footer => string.Join("  ·  ", new[]
    {
        Mod.NeedsCompat ? Loc.T("Players need ModderLords.Compat (Settings sync on)") : null,
        Mod.Since.Length > 0 ? Loc.T("Since ModderLords ") + Mod.Since : null,
    }.Where(s => s is not null));
    public bool HasFooter => Footer.Length > 0;

    /// <summary>
    /// The card's gold "Donate toward full Coop support" flag, which opens the commissions board at this mod: only for a
    /// mod marked "commission" in supported-mods.json, that is one on the board taking donations.
    /// </summary>
    public bool WantsCoopPatch => Mod.Commission;

    /// <summary>Any of its module ids is installed on this PC.</summary>
    [ObservableProperty] private bool _installed;
}

/// <summary>One "for every mod" point, split at its first colon into a bold lead and the explanation.</summary>
public sealed record GeneralPoint(string Lead, string Text)
{
    public static GeneralPoint From(string line)
    {
        var at = line.IndexOf(": ", StringComparison.Ordinal);
        return at > 0 && at < 60 ? new GeneralPoint(line[..at], line[(at + 2)..]) : new GeneralPoint("", line);
    }
}

/// <summary>A choice in the Supported mods tab's verdict filter.</summary>
public sealed record VerdictFilter(string Label, string[] Statuses)
{
    public override string ToString() => Label;
}

/// <summary>
/// The Supported mods tab: the bundled <see cref="SupportedModList"/>, installed mods first, kept in step with the Mods
/// tab's list as it is rescanned. The cards can be filtered by text, by installed, and by verdict.
/// </summary>
public sealed partial class SupportedModsViewModel : ObservableObject
{
    private readonly ObservableCollection<ModRow> _installed;

    public SupportedModsViewModel(ObservableCollection<ModRow> installed) : this(installed, Load()) { }

    internal SupportedModsViewModel(ObservableCollection<ModRow> installed, SupportedModList list)
    {
        _installed = installed;
        General = list.General.Select(GeneralPoint.From).ToList();
        foreach (var m in list.Mods) Rows.Add(new SupportedModRow(m));
        Verdicts =
        [
            new(Loc.T("Any verdict"), []),
            new(Loc.T("Works"), ["Works", "Settings"]),
            new(Loc.T("Partly works"), ["Partial"]),
            new(Loc.T("Does not work"), ["Broken"]),
        ];
        _verdict = Verdicts[0];
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => o is SupportedModRow r && Matches(r);
        Refresh();
        installed.CollectionChanged += OnInstalledChanged;
    }

    public IReadOnlyList<GeneralPoint> General { get; }

    /// <summary>The banner's "Open the commissions board".</summary>
    [RelayCommand]
    private static void OpenBoard() => Browse(ModderLords.Core.ThankYou.CommissionsBoard.Url);

    /// <summary>A card's "Donate toward full Coop support": the board at that mod, by its name.</summary>
    [RelayCommand]
    private static void OpenOnBoard(SupportedModRow? row)
    {
        if (row is not null) Browse(ModderLords.Core.ThankYou.CommissionsBoard.ForMod(row.Name, null));
    }

    private static void Browse(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { /* no browser: nothing useful to do */ }
    }
    public ObservableCollection<SupportedModRow> Rows { get; } = new();

    /// <summary>The cards as shown: <see cref="Rows"/> through the filters.</summary>
    public ICollectionView View { get; }

    public IReadOnlyList<VerdictFilter> Verdicts { get; }

    /// <summary>Whether "For every mod" is open. Open the first time; the window remembers it once it is closed.</summary>
    [ObservableProperty] private bool _generalExpanded = true;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _installedOnly;
    [ObservableProperty] private VerdictFilter _verdict;

    partial void OnSearchChanged(string value) => Requery();
    partial void OnInstalledOnlyChanged(bool value) => Requery();
    partial void OnVerdictChanged(VerdictFilter value) => Requery();

    public bool IsFiltered => Search.Trim().Length > 0 || InstalledOnly || Verdict.Statuses.Length > 0;
    public int ShownCount => Rows.Count(Matches);
    public string CountText => IsFiltered ? Loc.F("{0} of {1} mods", ShownCount, Rows.Count) : Loc.F("{0} mods", Rows.Count);
    public bool NothingMatches => ShownCount == 0 && Rows.Count > 0;

    internal bool Matches(SupportedModRow r)
    {
        if (InstalledOnly && !r.Installed) return false;
        if (Verdict.Statuses.Length > 0 && !Verdict.Statuses.Contains(r.Mod.Status)) return false;
        var q = Search.Trim();
        if (q.Length == 0) return true;
        bool Has(string s) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
        return Has(r.Name) || Has(r.Summary) || r.Mod.ModuleIds.Any(Has)
               || r.Details.Any(Has) || r.Setup.Any(Has) || r.Limits.Any(Has);
    }

    private void Requery()
    {
        View.Refresh();
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(ShownCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(NothingMatches));
    }

    private static SupportedModList Load()
    {
        try { return SupportedModList.Bundled(); }
        catch (Exception) { return new SupportedModList(); }
    }

    private void OnInstalledChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move) Refresh();
    }

    /// <summary>Marks what is installed and puts those first, keeping the list's own order otherwise.</summary>
    internal void Refresh()
    {
        var ids = new HashSet<string>(_installed.Where(r => !r.IsMissing).Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows) row.Installed = row.Mod.ModuleIds.Any(ids.Contains);
        var ordered = Rows.Select((r, i) => (r, i)).OrderByDescending(x => x.r.Installed).ThenBy(x => x.i).Select(x => x.r).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var at = Rows.IndexOf(ordered[i]);
            if (at != i) Rows.Move(at, i);
        }
        Requery();
    }
}
