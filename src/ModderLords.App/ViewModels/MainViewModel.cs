using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using ModderLords.Core.Compat;
using ModderLords.Coop.Compat;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Live;
using ModderLords.Core.Logs;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Perf;
using ModderLords.Core.Profiles;
using ModderLords.Core.Support;
using ModderLords.Core.Saves;
using ModderLords.Coop.Saves;
using ModderLords.App.Localization;

namespace ModderLords.App.ViewModels;

public partial class ModRow : ObservableObject
{
    public required DiscoveredModule Module { get; init; }
    public bool IsMissing { get; init; }
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RoleChoice))] private ServerRole _role;
    /// <summary>Layer 1: behaviours run on the server only; clients skip them (needs the shared module on both sides).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RoleChoice))] private bool _serverAuthoritative;
    /// <summary>With settings sync on: players get this mod's settings from the host (ticked) or keep their own.</summary>
    [ObservableProperty] private bool _lockSettings = true;

    /// <summary>
    /// Whether the grid this row is in shows the experimental columns (<see cref="MainViewModel.ShowExperimentalCompat"/>,
    /// which hands it to every row). It decides how the Role cell reads a ticked Server-only logic: with it off the
    /// tick is hidden and a launch ignores it, so the cell must not show - or change - something nobody can see.
    /// </summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RoleChoice))] private bool _showExperimental;

    /// <summary>
    /// What the Role cell shows and edits: <see cref="Role"/> and <see cref="ServerAuthoritative"/> together, in the
    /// words of <see cref="RoleLabels"/>. Nothing is stored under this name - the profile keeps the role and the tick.
    ///
    /// "Server only" is Run with the tick, and exists only while the experimental columns are shown. With them hidden:
    /// a ticked Run row reads "Server + Client", which is what a launch does with it, and choosing a role leaves the
    /// tick exactly as it was - the host cannot see it and did not ask for it to change, and it has to still be there
    /// when the switch comes back on. With them shown, "Server + Client" clears the tick and "Server only" sets it.
    ///
    /// "Client only" and "Mod decides" never touch the tick, as changing Role never did. A tick on such a row is kept
    /// and shown in the Server-only logic column, and the cell goes on naming the role: the tick only moves the cell
    /// between "Server + Client" and "Server only".
    /// </summary>
    public RoleChoice RoleChoice
    {
        get => RoleLabels.Choice(Role, ServerAuthoritative, ShowExperimental);
        set
        {
            // Not offered while the experimental columns are hidden, so there is nothing a host could have meant by it.
            if (value == RoleChoice.ServerOnly && !ShowExperimental) return;
            var before = RoleChoice;
            // The tick first: going from "Client only" to "Server only" then passes through nothing but the two.
            if (ShowExperimental && value is RoleChoice.ServerOnly or RoleChoice.ServerAndClient)
                ServerAuthoritative = value == RoleChoice.ServerOnly;
            Role = RoleLabels.Role(value);
            if (RoleChoice != before) RoleChosen?.Invoke(before);
        }
    }
    /// <summary>The Role cell itself was used, with what it showed before. Nothing else sets the role this way, so the
    /// change log can tell a choice made in the drop-down from a role that came with a list or a verified profile.</summary>
    internal Action<RoleChoice>? RoleChosen { get; set; }

    /// <summary>Behaviours excluded from gating (kept on clients), edited in the Behaviours window.</summary>
    public List<string> ClientSideBehaviors { get; set; } = new();
    /// <summary>The assembly scan, computed on demand. The grid's columns never call this: reading a mod's DLLs for
    /// every row on the UI thread froze the first draw, so Rescan fills them from a background pass instead.</summary>
    public ModderLords.Core.Compat.ScanResult Scan => _scan ??= ModderLords.Core.Compat.AssemblyScan.Scan(Module);

    /// <summary>Shown in the scan columns until the background pass reaches this row.</summary>
    private const string Scanning = "…";

    /// <summary>Hands this row the result of the background scan and tells the grid to redraw its scan columns.</summary>
    internal void ApplyScan(ModderLords.Core.Compat.ScanResult scan)
    {
        _scan = scan;
        OnPropertyChanged(nameof(Behaviors));
        OnPropertyChanged(nameof(ServerVerdict));
        OnPropertyChanged(nameof(ServerVerdictDetail));
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(SettingsTip));
        OnPropertyChanged(nameof(HasSettings));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(NotesTip));
    }

    /// <summary>The scan found settings for this mod (MCM or its own classes), so the Locked to host tick means something.</summary>
    public bool HasSettings => !IsMissing && _scan is { } s && (s.UsesMcm || s.SettingsClasses.Count > 0);

    public string Behaviors => IsMissing ? "" : _scan is not { } s ? Scanning
        : s.CampaignBehaviors.Count + s.MissionBehaviors.Count == 0 ? "" : $"{s.CampaignBehaviors.Count} campaign, {s.MissionBehaviors.Count} mission";

    /// <summary>
    /// Only an entry whose mod is no longer installed can be taken off the list. An installed mod is simply unticked:
    /// it is still on disk, so the next scan would put it straight back.
    /// </summary>
    public bool CanRemove => IsMissing && !IsLocked;
    public string Id => Module.Id;
    public string Version => Module.Version;
    /// <summary>The Version cell: the version, or for a downloaded release whose tag says which build it is, that tag.</summary>
    public string VersionLabel => _versionLabel ??= DownloadedMods.BuildOf(Module) ?? Version;
    private string? _versionLabel;

    /// <summary>True for a module TaleWorlds ship. Decided by id, never by the module's own ModuleType claim.</summary>
    public bool IsGameModule => OfficialModules.IsGameModule(Module.Id);

    /// <summary>
    /// A framework that the game's own modules load AFTER - Harmony, ButterLib, UIExtenderEx, MCM. Its manifest
    /// says so, and both the engine order and this list read the same fact, so they cannot disagree.
    /// </summary>
    public bool LoadsBeforeGame => !IsGameModule && LoadOrder.LoadsBeforeNative(Module);

    /// <summary>
    /// The three bands of the load order: frameworks, then the game's own modules, then everything else. A row can
    /// be dragged freely inside its band and never out of it, because which band it is in is decided by the
    /// manifests, not by preference - moving a mod across would simply be undone by the next sort.
    /// </summary>
    public int Band => LoadsBeforeGame ? 0 : IsGameModule ? 1 : 2;

    public string BandName
    {
        get
        {
            if (IsMissing && IsLocked) return "Part of the base game, but not found in the game's Modules folder. Bannerlord cannot start without it. Check the game folder (Folders…), or verify the game's files.";
            if (IsMissing) return "Not installed. This entry is kept from the profile. Download it and Rescan, untick it to launch without it, or right-click → Remove from profile if you deleted it.";
            var band = Band switch
            {
                0 => "loads before the game's own modules (its manifest asks for it)",
                1 => "part of the game; the engine places it",
                _ => "loads after the game's own modules",
            };
            return HasVersionSiblings
                ? band + $"\n\n{VersionCount} copies of {Id} are installed, at different versions or with different contents. Only one can be on: ticking this one unticks the others.\nThis copy: {Folder}"
                : band;
        }
    }

    /// <summary>The game will not start without Native, SandBoxCore or SandBox, so their checkbox is read-only.</summary>
    public bool IsLocked => OfficialModules.IsRequired(Module.Id);
    public bool CanToggle => !IsLocked && !IsCoopClientMarker;

    /// <summary>
    /// The Coop row as Host mode shows it: the server supplies Coop itself, so this row is not a choice about the
    /// server at all. It is there because its position IS a choice -- the one that decides where Coop loads on the
    /// players' machines, which the host is the one handing out. In Player mode Coop is an ordinary mod and this is
    /// false.
    /// </summary>
    public bool IsCoopClientMarker { get; init; }

    /// <summary>True for Coop in either mode, so the list can say what it is rather than calling it "Mod".</summary>
    public bool IsCoop => IsCoopClientMarker || ClientManifest.CoopClientModuleIds.Contains(Module.Id);

    /// <summary>Shown in its own column so a game module is never mistaken for a mod you installed.</summary>
    // Deliberately short: the column sits between Module and Version, and "required" is already obvious from the
    // checkbox being greyed out. The tooltip carries the explanation.
    public string Kind => IsMissing ? "Missing" : IsCoop ? "Coop" : IsGameModule ? (OfficialModules.IsDlc(Module.Id) ? "DLC" : "Game") : LoadsBeforeGame ? "Framework" : "Mod";

    public string KindTip => IsCoopClientMarker
        ? Loc.T("The Coop mod. This row shows where it loads on players' machines — drag it to change that. On the server it is always last; the dedicated server pins it there and this list cannot change it.\n\nMods that patch Coop (CoopMarriage, CoopModPatch) must sit BELOW this row on a player's machine, or their game crashes at startup.\n\nAlways on: the server supplies Coop and every player needs it.")
        : IsCoop
        ? Loc.T("The Coop mod. Mods that patch it — CoopMarriage, CoopModPatch — must load after it, or their Harmony patches find nothing to patch and the game crashes at startup.")
        : LoadsBeforeGame
        ? Loc.T("A framework. Its own manifest says the game's modules load after it, so it sits above them - the TaleWorlds launcher does the same. Drag it among the other frameworks.")
        : !IsGameModule ? Loc.T("A mod. Enable it and drag it to place it in the load order.")
        : IsLocked ? Loc.T("Part of the base game. It cannot be turned off - the game will not start without it.")
        : OfficialModules.IsDlc(Module.Id) ? Loc.T("A paid expansion. Coop refuses to let a client join with a DLC enabled, so leave it off for coop sessions.")
        : HostMode
            ? Loc.T("Part of the base game, and safe to turn off. Coop does not work with Birth and Aging or Fast Mode enabled.")
            : Loc.T("Part of the base game, and safe to turn off.");

    /// <summary>Whether the row is being shown in Host mode. Only the wording depends on it: a player should not be
    /// told which game modules break coop.</summary>
    public bool HostMode { get; init; }

    /// <summary>
    /// How many copies of this module id have a row: one per version, and per distinct set of top-level folders
    /// within a version. More than one means this row is one of several and only one of them can be ticked,
    /// because the engine loads a module id once.
    /// </summary>
    public int VersionCount { get; set; } = 1;

    public bool HasVersionSiblings => VersionCount > 1;

    public string Source => IsMissing ? IsLocked ? "MISSING — verify the game's files" : "MISSING — download then Rescan" : Module.Source.ToString();
    public string Folder => Module.FolderPath;
    public string Bins => (Module.HasServerBin ? "server" : "") + (Module.HasServerBin && Module.HasClientBin ? " + " : "") + (Module.HasClientBin ? "client" : "");
    /// <summary>
    /// What the public crash counts say about this mod at this version, in Host mode; null when nothing (most mods).
    /// Advisory only: it is shown in Notes and its tooltip and changes nothing about a launch.
    /// </summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Notes), nameof(NotesTip))] private ModderLords.Core.Reports.CrashModNote? _crashNote;

    /// <summary>The notes in full, for the Notes cell's tooltip: the crash note and the save-data note; null hides the tooltip.</summary>
    public string? NotesTip
    {
        get
        {
            var crash = CrashNote is { } c
                ? (c.Where is { } where
                    ? Loc.F("Crashed in {0} mod sets this week, mostly in {1}.", c.ModSets, where)
                    : Loc.F("Crashed in {0} mod sets this week.", c.ModSets))
                  + " " + Loc.T("From anonymous crash reports sent by ModderLords hosts. Advisory only: it may be another mod in those sets, and nothing stops you launching.")
                : null;
            var save = !IsMissing && _scan is { SavesOwnData: true } s
                ? Loc.T("Saves its own data: this mod") + " " + string.Join(Loc.T(" and "), s.SaveData!) + ".\n"
                  + Loc.T("Removing it from a world that has used it loses that data, and can stop the save from loading. In Coop, that data is in the server's world.")
                : null;
            return crash is null && save is null ? null : string.Join("\n\n", new[] { crash, save }.Where(x => x is not null));
        }
    }

    public string Notes => IsMissing ? "Download then Rescan" : string.Join(", ", new[]
    {
        CrashNote is { } crash ? Loc.F("crashed in {0} mod sets this week", crash.ModSets) : null,
        Module.HasUnparsableVersion ? "version the game cannot read" : null,
        Module.HasHeadlessExclusions ? "client-only tags" : null,
        Module.HasCode ? null : "data only",
        _scan is { SavesOwnData: true } ? "saves its own data" : null,
        Module.HasServerBin ? null : "no server bin",
    }.Where(s => s is not null));

    /// <summary>
    /// What the Role drop-down offers. "Server only" is in it only while the experimental columns are shown: with them
    /// hidden a launch would not act on it. The entries are shared between the two lists, so swapping one list for
    /// the other leaves every cell's selection where it was.
    /// </summary>
    public static IReadOnlyList<RoleChoiceItem> RoleChoicesFor(bool showExperimental) => showExperimental ? ExperimentalRoleChoices : StandardRoleChoices;

    private static readonly RoleChoiceItem ServerAndClientItem = new(RoleChoice.ServerAndClient);
    private static readonly RoleChoiceItem ClientOnlyItem = new(RoleChoice.ClientOnly);
    private static readonly RoleChoiceItem ClientOptionalItem = new(RoleChoice.ClientOptional);
    private static readonly RoleChoiceItem ModDecidesItem = new(RoleChoice.ModDecides);
    private static readonly IReadOnlyList<RoleChoiceItem> StandardRoleChoices = [ServerAndClientItem, ClientOnlyItem, ClientOptionalItem, ModDecidesItem];
    private static readonly IReadOnlyList<RoleChoiceItem> ExperimentalRoleChoices =
        [ServerAndClientItem, ClientOnlyItem, ClientOptionalItem, new(RoleChoice.ServerOnly), ModDecidesItem];

    private ModderLords.Core.Compat.ScanResult? _scan;

    /// <summary>The scan if the background pass has already produced one. Never computes: reading a mod's DLLs on
    /// the UI thread is exactly what the background pass exists to avoid.</summary>
    internal ModderLords.Core.Compat.ScanResult? ScanIfDone => _scan;
    /// <summary>IL-metadata verdict: server-safe / guarded / needs review. Computed lazily, never executes mod code.</summary>
    public string ServerVerdict => IsMissing ? "not installed" : _scan?.Summary ?? Scanning;
    public string ServerVerdictDetail => _scan is null ? "" : string.Join("\n", _scan.UiAssemblies.Concat(_scan.StoryModeAssemblies).Concat(_scan.GuardedCalls).Concat(_scan.Notes));
    /// <summary>What the Mod settings tab will find for this mod (metadata scan): MCM, its own settings classes, or nothing.</summary>
    public string Settings => IsMissing ? "" : _scan?.SettingsSummary ?? Scanning;
    public string? SettingsTip => _scan is not { } s ? null
        : s.SettingsClasses.Count == 0
            ? (s.UsesMcm ? Loc.T("Uses MCM; its settings appear in the Mod settings tab.") : Loc.T("No settings class found by the scan. If the mod does have one, add its type name to the compat record as a settings hint (SettingsTypes in compat-db.local.json)."))
            : Loc.T("Settings classes found (shown in the Mod settings tab once the server has created them):\n") + string.Join("\n", s.SettingsClasses) + (s.UsesMcm ? Loc.T("\nPlus MCM settings.") : "");

    /// <summary>Curated verdict from the compat database (bundled + local override); refreshed by Rescan and after Record….</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownCompat), nameof(CompatText), nameof(CompatVerdictValue), nameof(CompatTip), nameof(IsAutoCompat))]
    private CompatBadge _compat = CompatBadge.None;

    /// <summary>
    /// The launcher's own verdict for this mod (<see cref="AutoCompat"/>), worked out by the background scan. Shown only
    /// while <see cref="Compat"/> has no record: a curated record always wins.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownCompat), nameof(CompatText), nameof(CompatVerdictValue), nameof(CompatTip), nameof(IsAutoCompat))]
    private AutoCompatResult? _autoCompat;

    /// <summary>What the Compat cell shows: the record's badge, or the auto one where there is no record.</summary>
    public CompatBadge ShownCompat => CompatBadge.WithAuto(Compat, IsMissing ? null : AutoCompat);

    /// <summary>The cell shows the launcher's guess rather than a record; drawn in italics so the two are not confused.</summary>
    public bool IsAutoCompat => ShownCompat.Source == CompatSource.Auto;

    /// <summary>The signals the background scan gathered for <see cref="AutoCompat"/>, kept so a new crash note can redo the verdict.</summary>
    internal AutoCompatSignals? AutoSignals { get; set; }

    /// <summary>Works the auto verdict out again from the gathered signals and the current crash note.</summary>
    internal void RefreshAutoCompat()
    {
        if (AutoSignals is { } signals && !IsMissing)
            AutoCompat = ModderLords.Core.Compat.AutoCompat.Judge(Module, signals with { Crash = CrashNote });
    }

    partial void OnCrashNoteChanged(ModderLords.Core.Reports.CrashModNote? value) => RefreshAutoCompat();

    public string CompatText => ShownCompat switch
    {
        { Source: CompatSource.Auto } b => b.LikelyWorks ? Loc.T("Likely works (auto)") : Loc.T("Unknown (auto)"),
        { Verdict: CompatVerdict.Works } => Loc.T("Works"),
        { Verdict: CompatVerdict.NeedsRecipe } => Loc.T("Needs recipe"),
        { Verdict: CompatVerdict.Broken } => Loc.T("Broken"),
        _ => Compat.Source == CompatSource.None ? "" : Loc.T("Unknown"),
    } + (Compat.VersionUntested ? Loc.T(" · untested version") : "");

    /// <summary>
    /// The verdict itself, for the Mods grid to colour by. The colour used to be a hex string built here,
    /// which meant the Compat column ignored the theme entirely; the view now maps this to a theme brush.
    /// </summary>
    public CompatVerdict CompatVerdictValue => Compat.Verdict;

    /// <summary>
    /// What the shipped operation contracts say about this mod (<see cref="ContractCoverage"/>), filled by the
    /// background scan; empty for the many mods no contract covers. Shown under every Compat tooltip.
    /// </summary>
    internal IReadOnlyList<string> ContractLines
    {
        get => _contractLines;
        set { _contractLines = value; OnPropertyChanged(nameof(CompatTip)); }
    }
    private IReadOnlyList<string> _contractLines = [];

    public string CompatTip => ContractLines.Count == 0 ? CompatTipWithoutContracts
        : CompatTipWithoutContracts + "\n\nCoop support for parts of this mod:\n" + string.Join("\n", ContractLines.Select(l => "• " + l));

    private string CompatTipWithoutContracts
    {
        get
        {
            var r = Compat.Record;
            if (r is null && ShownCompat.Auto is { } auto)
                return (auto.LikelyWorks
                           ? "Likely works: worked out by ModderLords from this mod's files, not tested by anyone."
                           : "Unknown: ModderLords could not tell from this mod's files.")
                       + "\n" + string.Join("\n", auto.Reasons.Select(x => "• " + x))
                       + "\nNo record in the compatibility database. A record (Record… or Submit…) replaces this.";
            if (r is null) return "No record in the compatibility database. Use Record… after testing this mod.";
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(r.Notes)) lines.Add(r.Notes);
            lines.Add(r.TestedVersions.Count == 0 ? "Tested versions: (none recorded)" : "Tested versions: " + string.Join(", ", r.TestedVersions) + (Compat.VersionUntested ? $" (this copy is {Version})" : ""));
            if (r.TestedCoopVersion is not null) lines.Add("Coop: " + r.TestedCoopVersion);
            if (r.DefaultRole is not null || r.ServerAuthoritative is not null)
                lines.Add($"Defaults: role {RoleLabels.Describe(r.DefaultRole, r.ServerAuthoritative, "-")}" +
                          (r.ClientSideBehaviors.Count > 0 ? $", client-side: {string.Join(", ", r.ClientSideBehaviors)}" : ""));
            if (r.ServerExcludedFolders.Count > 0) lines.Add("Left out on the server: " + string.Join(", ", r.ServerExcludedFolders));
            if (r.ClientExcludedFolders.Count > 0) lines.Add("Left out of the game: " + string.Join(", ", r.ClientExcludedFolders));
            if (!string.IsNullOrWhiteSpace(r.Url)) lines.Add(r.Url);
            lines.Add("Source: " + (Compat.Source != CompatSource.Local ? "bundled with the launcher"
                : "your local record (compat-db.local.json)" + (Compat.OverBundled ? ", over the one bundled with the launcher" : "")));
            return string.Join("\n", lines);
        }
    }
}

/// <summary>One entry of the Role drop-down: the choice the cell stores and the label it shows for it.</summary>
public sealed record RoleChoiceItem(RoleChoice Choice)
{
    public string Label => RoleLabels.For(Choice);

    /// <summary>
    /// The label, not the record's own dump. A closed combo shows its selection through the theme's template, and the
    /// first build of this showed "RoleChoiceItem { Choice = ..." in every Role cell because that template did not
    /// pass DisplayMemberPath on. The template is fixed; this keeps the cell readable if another one forgets.
    /// </summary>
    public override string ToString() => Label;
}

public sealed record ConsoleLine(string Time, LogCategory Category, string Text);

public sealed partial class SaveRow : ObservableObject
{
    public required SaveHeader Header { get; init; }

    /// <summary>
    /// The versions of this save the next launch can load, shown under it when the row is expanded: the save as it is
    /// now first, then Coop's previous copies and the launcher's backups. Server saves only.
    /// </summary>
    public ObservableCollection<SaveVersionRow> Versions { get; } = new();
    public bool HasVersions => Versions.Count > 1;
    public string VersionsTip => Loc.F("Choose which of the {0} versions of this save the next launch loads", Versions.Count);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandGlyph))]
    private bool _isExpanded;

    public string ExpandGlyph => IsExpanded ? "\u2212" : "+";

    /// <summary>The version the next launch loads. The first (current) one unless the host picked an older one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Loads))]
    private SaveVersionRow? _chosenVersion;

    /// <summary>What the main list says the next launch loads.</summary>
    public string Loads => ChosenVersion is null || ChosenVersion.Version.IsCurrent ? "newest" : ChosenVersion.Taken;

    /// <summary>Call after <see cref="Versions"/> was refilled: keeps the choice when it is still there, else the newest.</summary>
    public void VersionsChanged(string? keepPath)
    {
        ChosenVersion = Versions.FirstOrDefault(v => keepPath is not null && v.Version.SavePath.Equals(keepPath, StringComparison.OrdinalIgnoreCase))
                        ?? Versions.FirstOrDefault();
        if (!HasVersions) IsExpanded = false;
        OnPropertyChanged(nameof(HasVersions));
        OnPropertyChanged(nameof(VersionsTip));
    }

    public string Name => Header.Name;
    public string Character => Header.CharacterName;
    public string Level => Header.MainHeroLevel;
    public string Day => Header.DayLong.ToString("0");
    public string Written => Header.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string Mods => string.Join(", ", Header.CommunityModuleIds);
}

public partial class MainViewModel : ObservableObject
{

    public ObservableCollection<string> ProfileNames { get; } = new();
    public ObservableCollection<ModRow> Mods { get; } = new();
    /// <summary>The Supported mods tab.</summary>
    public SupportedModsViewModel Supported { get; }
    /// <summary>The Live Servers tab.</summary>
    public LiveServersViewModel Live { get; }
    /// <summary>The Tests tab: the in-game test harness, on this profile.</summary>
    public TestsViewModel Tests { get; }
    public ObservableCollection<string> Messages { get; } = new();

    /// <summary>
    /// Before v0.9.0 the launcher's in-game modules were called ModularCoop.Compat and
    /// DedicatedServer.ModularCoopCompat. Upgrading leaves those folders behind in the game install, where they
    /// are dead weight and — because the old community module has the same shape as the new one — a confusing
    /// second entry in every mod list. Say so rather than deleting anything inside the player's game folder.
    /// </summary>
    private static IEnumerable<string> LegacyModuleNotice(string? gameRoot, ServerPaths? paths)
    {
        // Both roots. The client module lands in the game install, but DedicatedServer.ModularCoopCompat is a
        // SERVER module and lives in the dedicated server's engine\Modules -- so looking only at the game root
        // could never find the one it was most likely to find. Verified on a real install 2026-09-11: a 0.8.7
        // DedicatedServer.ModularCoopCompat junction had survived every upgrade there, unreported.
        foreach (var root in new[]
                 {
                     string.IsNullOrWhiteSpace(gameRoot) ? null : System.IO.Path.Combine(gameRoot, "Modules"),
                     paths?.ModulesRoot,
                 })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            foreach (var id in new[] { "ModularCoop.Compat", "DedicatedServer.ModularCoopCompat" })
            {
                var dir = System.IO.Path.Combine(root, id);
                if (System.IO.Directory.Exists(dir))
                    yield return $"left over from the old name: the module folder {id} is no longer used and can be deleted ({dir})";
            }
        }
    }
    public ObservableCollection<string> LoadOrderPreview { get; } = new();

    [ObservableProperty] private Profile _profile = new();
    [ObservableProperty] private string _selectedProfileName = "default";
    [ObservableProperty] private string _status = "Idle";
    [ObservableProperty] private string _serverRoot = "";
    [ObservableProperty] private string _gameRoot = "";
    [ObservableProperty] private string _clientManifestText = "";
    [ObservableProperty] private ModRow? _selectedMod;


    /// <summary>
    /// Player or Host. Player mode is a mod loader: the Mods and Share tabs, and nothing that mentions a server.
    /// Setting this to Host builds <see cref="Host"/>; the coop view model — and the engine, console and sampler
    /// it owns — is never constructed for someone who only wants to play.
    /// </summary>
    [ObservableProperty] private AppMode _mode = AppMode.Player;

    /// <summary>
    /// The hosting half of the app, or null in Player mode. The coop tabs take this as their DataContext, so a
    /// null here leaves them bound to nothing — which is correct, because they are collapsed at the same time.
    /// </summary>
    [ObservableProperty] private HostViewModel? _host;

    /// <summary>The update banner. Set by the window once it exists; null in tests, where nothing checks for updates.</summary>
    [ObservableProperty] private UpdateViewModel? _update;

    public bool IsHost => Mode == AppMode.Host;

    /// <summary>
    /// Host mode with a dedicated server found by the last scan. Without one - a player who only joins servers - the
    /// preview and Launch client work as a player's, from the profile's own mods. The same goes for a Live Server's
    /// profile, which is for joining that server, not one of this PC's (unless the user hosts with it all the same).
    /// </summary>
    private bool HostsAServer => IsHost && Host is not null && !string.IsNullOrEmpty(ServerRoot) && (!LiveServers.IsLive(Profile) || Host.IsRunning);

    /// <summary>
    /// App-wide, off by default: explicit legacy behavior gating and diagnostic tracing. It works
    /// for some behaviour-plus-settings mods only, so it is hidden and, when off, not applied at launch either.
    /// </summary>
    [ObservableProperty] private bool _experimentalCompat;

    /// <summary>"Are you Cool?" (Thank you tab, <see cref="UiState.AreYouCool"/>): shows the Host tab's Your servers and Run this profile's server on.</summary>
    [ObservableProperty] private bool _areYouCool;

    /// <summary>Subscribe to an imported list's missing Workshop mods through Steam. Opt-in, remembered in UiState.</summary>
    [ObservableProperty] private bool _autoSubscribeWorkshop;

    /// <summary>Make sure the Bannerlord Coop Workshop item is subscribed whenever a list is imported. Remembered in UiState.</summary>
    [ObservableProperty] private bool _alwaysSubscribeCoop = true;

    /// <summary>Send a short, anonymous report when a hosted server crashes, fails to start or desyncs. On by default; remembered in UiState.</summary>
    [ObservableProperty] private bool _sendServerReports = true;

    /// <summary>Whether Steam has the Coop Workshop item on disk in any library.</summary>
    private static bool CoopOnWorkshop() => GamePaths.SteamLibraries().Any(lib => Directory.Exists(
        Path.Combine(lib, "steamapps", "workshop", "content", GamePaths.BannerlordAppId.ToString(), ServerPaths.CoopWorkshopItemId.ToString())));

    /// <summary>The experimental columns and buttons are shown only in Host mode with experimental compatibility on.</summary>
    public bool ShowExperimentalCompat
    {
        get
        {
            var show = IsHost && ExperimentalCompat;
            DecisionRecord.OptIn("mods.experimentalColumns", show,
                show ? "Experimental compatibility is on (Server tab, Advanced)."
                : IsHost ? "Experimental compatibility is off (Server tab, Advanced), so Server-only logic isn't offered." : "Only shown in Host mode.",
                ("host", IsHost), ("experimental", ExperimentalCompat));
            return show;
        }
    }

    /// <summary>What the Role drop-down offers: "Server only" is there only while the experimental columns are.</summary>
    public IReadOnlyList<RoleChoiceItem> RoleChoices => ModRow.RoleChoicesFor(ShowExperimentalCompat);

    /// <summary>
    /// Says <see cref="ShowExperimentalCompat"/> may have changed, and takes the rows and the Role drop-down with it.
    /// The order is the point: a cell whose choice is not in the drop-down goes blank, so "Server only" is added to the
    /// list before any row starts showing it, and taken out only after every row has stopped.
    /// </summary>
    private void ShowExperimentalCompatChanged()
    {
        OnPropertyChanged(nameof(ShowExperimentalCompat));
        var show = ShowExperimentalCompat;
        if (show) OnPropertyChanged(nameof(RoleChoices));
        foreach (var row in Mods) row.ShowExperimental = show;
        if (!show) OnPropertyChanged(nameof(RoleChoices));
    }

    partial void OnAreYouCoolChanged(bool value) => Host?.RaiseServerLocation();

    partial void OnExperimentalCompatChanged(bool value)
    {
        ShowExperimentalCompatChanged();
        Host?.InvalidatePreview();
        RefreshPreview();
    }

    partial void OnModeChanged(AppMode value)
    {
        // Built once and kept: switching back to Host must not lose the console scrollback or, far worse, orphan a
        // running server. HostViewModel disposes nothing on the way out because nothing about it is per-session.
        if (value == AppMode.Host) Host ??= NewHost();
        OnPropertyChanged(nameof(IsHost));
        ShowExperimentalCompatChanged();
        EditModFoldersCommand.NotifyCanExecuteChanged();
        Rescan();
        if (IsHost) Host?.OnProfileSelected();
    }

    /// <summary>
    /// Somewhere to put a log line in either mode. Host mode has the console; Player mode has the Messages list on
    /// the Mods tab, which is the only log surface a player is shown.
    /// </summary>
    public void Log(LogCategory category, string text)
    {
        if (IsHost && Host is not null) Host.AddLine(category, text);
        else if (category is LogCategory.Warning or LogCategory.Error or LogCategory.Tool) Messages.Add(text);
    }

    /// <summary>
    /// Puts the shared ModderLords.Compat module in the game's Modules folder once per app start, so it is already
    /// there whenever a server turns out to need it. This lives here rather than on HostViewModel because the player
    /// it exists for is in Player mode, where there is no HostViewModel at all.
    ///
    /// The folder alone changes nothing: the module only does anything when the Bannerlord launcher has it enabled,
    /// which is still the mod-list sync's job, and only when the server runs it too. What it buys is that "the server
    /// has a mod you do not have" stops being reachable for this one module. A refused write is logged: it is the one
    /// way a player stays on an old module after updating the launcher, and the next launch may be days away.
    /// </summary>
    public async Task EnsureClientModuleAtStartupAsync()
    {
        try
        {
            // Off the UI thread: resolving the game root can walk the Steam libraries and the install copies a folder,
            // and this runs on the first frame. The await returns here on the UI thread, where the log surfaces live.
            var profile = Profile;
            var r = await Task.Run(() => ClientModuleInstaller.Ensure(ClientLauncher.ResolveGameRoot(profile)));
            if (r.Outcome is ClientModuleInstaller.InstallOutcome.Installed or ClientModuleInstaller.InstallOutcome.Updated)
                Log(LogCategory.Tool, "[ModderLords] " + r.Message);
            else if (r.Outcome is ClientModuleInstaller.InstallOutcome.Failed)
                Log(LogCategory.Warning, "[ModderLords] " + r.Message);
            if (await Task.Run(() => ClientModuleInstaller.Export(profile)) is { } exported)
                Log(LogCategory.Tool, "[ModderLords] " + exported);
            LogCompanionInstalls(await Task.Run(() => InstallCompanionModules(profile)));
        }
        catch (Exception ex) { Log(LogCategory.Tool, "[ModderLords] client module check skipped: " + ex.Message); }
    }

    /// <summary>
    /// The co-op compat modules for mods this profile enables (<see cref="LaunchSession.CompanionModules"/>), put in the
    /// game's Modules folder. A mod list imported from a ModderLords host lists them after their mods, and the Bannerlord
    /// launcher can only enable a module that is there.
    /// </summary>
    private static IReadOnlyList<ClientModuleInstaller.InstallResult> InstallCompanionModules(Profile profile)
    {
        var wanted = LaunchSession.CompanionModules
            .Where(kv => profile.EnabledMods.Any(m => m.Id.Equals(kv.Key, StringComparison.OrdinalIgnoreCase) || m.Id.Equals(kv.Value, StringComparison.OrdinalIgnoreCase)))
            .Select(kv => kv.Value).ToList();
        return wanted.Count == 0 ? [] : ClientModuleInstaller.EnsureCompanions(wanted, ClientLauncher.ResolveGameRoot(profile));
    }

    private void LogCompanionInstalls(IEnumerable<ClientModuleInstaller.InstallResult> results)
    {
        foreach (var r in results)
            if (r.Outcome is ClientModuleInstaller.InstallOutcome.Installed or ClientModuleInstaller.InstallOutcome.Updated)
                Log(LogCategory.Tool, "[ModderLords] " + r.Message);
            else if (r.Outcome is ClientModuleInstaller.InstallOutcome.Failed)
                Log(LogCategory.Warning, "[ModderLords] " + r.Message);
    }

    public MainViewModel() : this(true) { }

    internal MainViewModel(bool initialize)
    {
        // Every reorder - drag, Move up/down, Use engine order - moves an item; Rescan only ever adds and clears. So a
        // move is exactly "the user changed the order", in one place rather than at each of the three call sites.
        Mods.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move) IsDirty = true;
            // Every row is told how its Role cell should read as it joins the list, whoever built it.
            if (e.NewItems is not null)
                foreach (ModRow row in e.NewItems) row.ShowExperimental = ShowExperimentalCompat;
        };
        Supported = new SupportedModsViewModel(Mods);
        Tests = new TestsViewModel(this);
        Live = new LiveServersViewModel(this);
        if (!initialize) return;
        LoadProfileList();
        LoadProfile(ProfileToOpen(ProfileIndexStore.Load().Recent, ProfileNames));
    }

    /// <summary>The profile open last when it is still there, else the first one: reopening goes on where the user was.</summary>
    internal static string ProfileToOpen(IReadOnlyList<string> recent, IReadOnlyList<string> names) =>
        names.FirstOrDefault(n => n.Equals(recent.FirstOrDefault(), StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault() ?? "default";

    /// <summary>Applies the saved mode at startup, before the first scan, so the app never briefly scans as the
    /// wrong half of itself.</summary>
    public void ApplyMode(AppMode mode)
    {
        if (mode == AppMode.Host) Host ??= NewHost();
        var changed = Mode != mode;
        Mode = mode;
        OnPropertyChanged(nameof(IsHost));
        ShowExperimentalCompatChanged();
        if (!changed)
        {
            Rescan();               // OnModeChanged did not fire, but the first scan still has to happen
            if (IsHost) Host?.OnProfileSelected();
        }
    }

    // ---- profiles ---------------------------------------------------------------------------------

    /// <summary>Re-reads the profiles folder without disturbing the current selection (called when the dropdown opens).</summary>
    public void RefreshProfileList()
    {
        var current = SelectedProfileName;
        LoadProfileList();
        if (current is not null && ProfileNames.Contains(current)) SelectedProfileName = current;
    }

    private void LoadProfileList()
    {
        ProfileNames.Clear();
        foreach (var n in ProfileStore.List()) ProfileNames.Add(n);
        if (ProfileNames.Count == 0) ProfileNames.Add("default");
    }

    /// <summary>
    /// True when the mod list has been edited since the profile was last loaded or saved. Ticks, drags, removals and
    /// the order switch set it; the window title shows it, and switching profile or closing asks before losing it.
    /// Before this, all of those silently threw the edits away.
    /// </summary>
    [ObservableProperty] private bool _isDirty;

    /// <summary>How the unsaved-changes question is asked. Replaceable so tests never block on a message box.</summary>
    internal Func<string, MessageBoxResult> AskUnsaved { get; set; } = profileName => MessageBox.Show(
        Loc.F("The mod list in profile '{0}' has unsaved changes. Save them?", profileName),
        Loc.T("Unsaved changes"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

    /// <summary>
    /// Settles unsaved edits before they would be lost: Yes saves, No discards, Cancel stops. Returns false only on
    /// Cancel, meaning whatever was about to happen should not.
    /// </summary>
    public bool ResolveUnsavedChanges()
    {
        if (!IsDirty) return true;
        switch (AskUnsaved(Profile.Name))
        {
            case MessageBoxResult.Yes:
                CollectProfileFromRows();
                if (!KeepVerifiedModsUnchanged()) return false;
                ProfileStore.Save(Profile);
                Status = Loc.F("Profile '{0}' saved", Profile.Name);
                break;
            case MessageBoxResult.No:
                break;
            default:
                return false;
        }
        IsDirty = false;
        return true;
    }

    partial void OnSelectedProfileNameChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == Profile.Name) return;
        if (!ResolveUnsavedChanges())
        {
            // The dropdown is mid-update when this runs and ignores a change made now, so put the name back once
            // it has finished.
            var current = Profile.Name;
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => SelectedProfileName = current);
            return;
        }
        LoadProfile(value);
    }

    public void LoadProfile(string name)
    {
        var profile = ProfileStore.TryLoad(name, out var problem);
        if (problem is not null)
        {
            if (_profileOpened && ProfileStore.Exists(Profile.Name))
            {
                // Stay on the profile that is open. The dropdown is mid-update and ignores a change made now.
                var current = Profile.Name;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => SelectedProfileName = current);
                ProfileProblem = problem;
                Status = problem;
                return;
            }
            // Nothing is open yet (startup, or the open profile was just deleted): open another one instead. Never
            // a blank profile under the unreadable one's name, which the next Save would write over it.
            profile = FirstReadableProfile() ?? new Profile { Name = UnusedProfileName() };
            if (!ProfileNames.Contains(profile.Name)) ProfileNames.Add(profile.Name);
        }
        Profile = profile ?? new Profile { Name = name };
        ProfileChangeLog.Opened(Profile, nameof(LoadProfile));
        _profileOpened = true;
        if (problem is not null) ProfileProblem = problem;
        SelectedProfileName = Profile.Name;
        Rescan();
        if (IsHost) Host?.OnProfileSelected();
        Live.UpdateTab();
        IsDirty = false;
        if (problem is null) ProfileIndexStore.Used(Profile.Name);
    }

    /// <summary>
    /// Opens another profile for the Profiles window and the quick-switch menu (docs/PROFILE-MANAGER.md, decision 11):
    /// refused while a server runs on this PC, since it is serving this profile's mods; one on a Linux machine is left
    /// running there (docs/YOUR-SERVERS.md). Unsaved edits are settled first. False, with the reason, when it did not switch.
    /// </summary>
    internal bool SwitchTo(string name, out string? why)
    {
        why = null;
        if (name.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase)) return true;
        if (Host is { } host && !host.MayLeave(out why)) return false;
        if (!ResolveUnsavedChanges()) { why = Loc.T("Kept the current profile."); return false; }
        Host?.Leave();
        LoadProfile(name);
        if (Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        // It could not be read, so this profile stays open: back to its server.
        if (IsHost) Host?.OnProfileSelected();
        return false;
    }

    /// <summary>The quick-switch menu's lists: pinned profiles, then recent ones that are not pinned.</summary>
    internal (IReadOnlyList<string> Pinned, IReadOnlyList<string> Recent) QuickSwitchLists()
    {
        var names = ProfileStore.List();
        var pinned = names.Where(n => n.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase) ? Profile.Pinned : ProfileStore.TryLoad(n, out _)?.Pinned == true).ToList();
        var recent = ProfileIndexStore.Load().Recent
            .Where(r => names.Contains(r, StringComparer.OrdinalIgnoreCase) && !pinned.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        return (pinned, recent);
    }

    /// <summary>The Profiles window changed the open profile's group or pin on disk: follow it here, without marking it dirty.</summary>
    internal void SetPlacement(string? group, bool? pinned)
    {
        if (group is not null) Profile.Group = group;
        if (pinned is { } pin) Profile.Pinned = pin;
        OnPropertyChanged(nameof(ProfileHasCoop));
    }

    /// <summary>Whether the open profile has the Coop mod enabled, for the badge on the profile button.</summary>
    public bool ProfileHasCoop => Profile.EnabledMods.Any(m => m.Id is "Coop" or "CoopNightly");

    /// <summary>Saves a copy of the open profile, as it is on screen (unsaved edits included), under another name.</summary>
    internal void SaveCurrentAs(string name)
    {
        CollectProfileFromRows();
        var copy = ProfileStore.Snapshot(Profile);
        copy.Name = name;
        copy.Pinned = false;
        ProfileStore.Save(copy);
        ProfileChangeLog.Did(name, "copy a profile", "from " + LaunchHistory.Code(Profile.Name) + ", with what was on screen");
        LoadProfileList();
        SelectedProfileName = Profile.Name;
    }

    /// <summary>
    /// Asks for a name for a copy of the user's own. Null keeps the verified profile as it is. Replaceable for tests.
    /// </summary>
    internal Func<string, string?> AskOwnCopyName { get; set; } = verifiedName => AskCopyName(verifiedName, Loc.T("Verified profile"),
        Loc.F("'{0}' is a verified profile, so its mods stay as they were verified.\n\nSave your changes as a profile of your own?", verifiedName));

    /// <summary>The same for a Live Server's profile.</summary>
    internal Func<string, string?> AskOwnLiveCopyName { get; set; } = serverName => AskCopyName(serverName, Loc.T("Live Servers"),
        Loc.F("'{0}' is a Live Server's profile, so its mods stay the ones the server runs.\n\nSave your changes as a profile of your own?", serverName));

    private static string? AskCopyName(string verifiedName, string title, string text)
    {
        if (MessageBox.Show(text, title, MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return null;
        var n = 1;
        string suggested;
        do { suggested = n == 1 ? $"{verifiedName} (mine)" : $"{verifiedName} (mine {n})"; n++; } while (ProfileStore.Exists(suggested));
        var ask = new NameProfileWindow(Loc.T("Name your copy"), suggested, null, s => ProfileStore.NameProblem(s)) { Owner = Application.Current?.MainWindow };
        return ask.ShowDialog() == true ? ask.ProfileName : null;
    }

    /// <summary>
    /// Before the open profile is saved: a verified profile's file keeps the verified mods (docs/PROFILE-MANAGER.md,
    /// decision 9). When they were changed, the changes go to a copy of the user's own, which becomes the open
    /// profile. False when the user said no: nothing is to be saved.
    /// </summary>
    internal bool KeepVerifiedModsUnchanged()
    {
        if (Profile.VerifiedId is not { } id) return true;
        var live = LiveServers.IsLive(Profile);
        var entry = live ? LiveServers.For(Profile) : VerifiedProfiles.Current.Profiles.FirstOrDefault(p => p.Id == id);
        if (entry is null || VerifiedProfiles.SameMods(entry, Profile)) return true;
        // The server moved on: the mods differ because the list does, and Play or the tab brings them in line.
        if (entry is LiveServer { Revision: var now } && now != Profile.LiveRevision) return true;
        if ((live ? AskOwnLiveCopyName : AskOwnCopyName)(Profile.Name) is not { } name) return false;
        Profile.Name = name;
        Profile.VerifiedId = null;
        Profile.LiveRevision = null;
        Profile.Pinned = false;
        LoadProfileList();
        SelectedProfileName = name;
        return true;
    }

    /// <summary>
    /// Opens a verified profile through its profile file: written on first use, its mods refreshed from the entry on
    /// every later one (the entry may have moved on, or a missing mod been downloaded since).
    /// </summary>
    internal bool OpenVerified(VerifiedProfile entry, IReadOnlyList<VerifiedModCheck> checks, out string? why)
    {
        why = null;
        var name = VerifiedProfiles.FileNameFor(entry);
        var isOpen = name.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase);
        if (Host is { } host && !host.MayLeave(out why)) return false;
        if (!ResolveUnsavedChanges()) { why = Loc.T("Kept the current profile."); return false; }
        Host?.Leave();
        var setup = (isOpen ? Profile : ProfileStore.TryLoad(name, out _)) is { } existing && existing.VerifiedId == entry.Id ? existing : Profile;
        ProfileStore.Save(entry is LiveServer server ? LiveServers.ToProfile(server, name, setup, checks) : VerifiedProfiles.ToProfile(entry, name, setup, checks));
        if (isOpen) { _profileOpened = false; LoadProfile(name); }
        else if (!SwitchTo(name, out why)) return false;
        LoadProfileList();
        SelectedProfileName = Profile.Name;
        return true;
    }

    /// <summary>Subscribes to Workshop items for the Profiles window's Get missing mods. True when any finished installing.</summary>
    internal bool SubscribeToWorkshop(IReadOnlyList<(ulong WorkshopId, string ModId)> items)
    {
        if (items.Count == 0) return false;
        var auto = AutoSubscribeWorkshop || AskToSubscribe();
        var win = new WorkshopSubscribeWindow(items, [], ClientLauncher.ResolveGameRoot(Profile), auto)
        {
            Owner = Application.Current?.Windows.OfType<ProfilesWindow>().FirstOrDefault() ?? Application.Current?.MainWindow,
        };
        win.ShowDialog();
        if (win.AnyInstalled && !IsDirty) Rescan();
        return win.AnyInstalled;
    }

    /// <summary>Opens the Profiles window (the profile button's Manage profiles…, or Ctrl+P).</summary>
    [RelayCommand]
    private void OpenProfiles()
    {
        var window = new ProfilesWindow(new ProfilesViewModel(this)) { Owner = Application.Current?.MainWindow };
        window.ShowDialog();
        RefreshProfileList();
    }

    /// <summary>False until a profile has been opened, so a failure at startup falls back instead of staying put.</summary>
    private bool _profileOpened;

    /// <summary>The last profile that could not be read, for the window to tell the user about once. Status alone is
    /// replaced by the next thing that happens.</summary>
    [ObservableProperty] private string? _profileProblem;

    private static Profile? FirstReadableProfile()
    {
        foreach (var candidate in ProfileStore.List())
            if (ProfileStore.TryLoad(candidate, out _) is { } readable) return readable;
        return null;
    }

    private static string UnusedProfileName()
    {
        if (!ProfileStore.Exists("default")) return "default";
        for (var n = 2; ; n++)
            if (!ProfileStore.Exists($"default {n}")) return $"default {n}";
    }

    [RelayCommand]
    private void SaveProfile()
    {
        CollectProfileFromRows();
        if (!KeepVerifiedModsUnchanged()) return;
        ProfileStore.Save(Profile);
        LoadProfileList();
        // Clearing ItemsSource clears ComboBox.SelectedItem through its two-way binding.
        // Re-select the saved profile once its item exists again; do not reload its contents.
        SelectedProfileName = Profile.Name;
        IsDirty = false;
        OnPropertyChanged(nameof(ProfileHasCoop));
        Status = Loc.F("Profile '{0}' saved", Profile.Name);
    }

    [RelayCommand]
    private void NewProfile()
    {
        if (!ResolveUnsavedChanges()) return;
        var n = 1;
        string suggested;
        do { suggested = $"profile{n++}"; } while (ProfileNames.Contains(suggested));

        var ask = new NameProfileWindow("Name this profile", suggested) { Owner = Application.Current?.MainWindow };
        if (ask.ShowDialog() != true) return;
        var name = ask.ProfileName;

        Profile = new Profile { Name = name, SaveName = Profile.SaveName };
        ProfileStore.Save(Profile);
        LoadProfileList();
        SelectedProfileName = name;
        Rescan();
    }

    /// <summary>
    /// Renames this profile and the files named after it. Blocked while the profile is hosting: the running server
    /// holds paths under the overlay folder that the rename moves.
    /// </summary>
    [RelayCommand]
    private void RenameProfile()
    {
        if (Host?.IsRunning == true)
        {
            Status = Loc.T("Stop the server before renaming this profile.");
            return;
        }
        var old = Profile.Name;
        var ask = new NameProfileWindow("Rename this profile", old, currentName: old) { Owner = Application.Current?.MainWindow };
        if (ask.ShowDialog() != true || ask.ProfileName == old) return;
        if (RenameNamed(old, ask.ProfileName) is { } problem) Status = problem;
    }

    /// <summary>
    /// Renames a profile and the files named after it; null when it worked, else why not. The open one is saved first
    /// (a rename must not quietly discard edits made since the last save) and is blocked while hosting: the running
    /// server holds paths under the overlay folder that the rename moves.
    /// </summary>
    internal string? RenameNamed(string old, string newName)
    {
        var isOpen = old.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase);
        if (isOpen && Host?.IsRunning == true) return Loc.T("Stop the server before renaming this profile.");
        if (isOpen)
        {
            CollectProfileFromRows();
            ProfileStore.Save(Profile);
        }
        try { ProfileStore.Rename(old, newName); }
        catch (Exception ex) { return Loc.T("Rename failed: ") + ex.Message; }
        ProfileChangeLog.Did(old, "rename the profile", "now " + LaunchHistory.Code(newName));

        if (isOpen)
        {
            Profile.Name = newName.Trim();
            IsDirty = false;
            // Name is a plain property: the profile button shows it through Profile.
            OnPropertyChanged(nameof(Profile));
        }
        LoadProfileList();
        SelectedProfileName = Profile.Name;
        Status = Loc.F("Renamed “{0}” to “{1}”", old, newName.Trim());
        return null;
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (MessageBox.Show(Loc.F("Delete profile '{0}'? Junctions it created are removed too.", Profile.Name), Loc.T("Delete profile"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        Status = DeleteNamed(Profile.Name);
    }

    /// <summary>
    /// Deletes a profile (asked already): its junctions are removed and its files moved to the deleted-profiles
    /// folder. The open one is replaced by the first other profile. Returns what happened, for the status line.
    /// </summary>
    internal string DeleteNamed(string name)
    {
        var isOpen = name.Equals(Profile.Name, StringComparison.OrdinalIgnoreCase);
        if (isOpen && Host?.IsRunning == true) return Loc.T("Stop the server before deleting this profile.");
        string? junctionError = null;
        try { new OverlayApplier().RemoveAll(ProfileStore.OverlayDirFor(name)); CompatHostCopy.Remove(name); }
        catch (Exception ex) { junctionError = ex.Message; }
        string? movedTo;
        try { movedTo = ProfileStore.Delete(name); }
        catch (Exception ex) { return Loc.T("Delete failed: ") + ex.Message; }
        ProfileChangeLog.Did(name, "delete the profile");
        LoadProfileList();
        if (isOpen)
        {
            IsDirty = false;
            LoadProfile(ProfileNames.First());
        }
        else SelectedProfileName = Profile.Name;
        // After the reload, which clears Messages: said before it, this would vanish at once.
        if (junctionError is not null)
            Messages.Add($"profile '{name}' deleted, but some of its junctions could not be removed: {junctionError}");
        return movedTo is null ? Loc.F("Deleted '{0}'.", name) : Loc.F("Deleted '{0}' (moved to {1}).", name, movedTo);
    }

    // ---- folders ----------------------------------------------------------------------------------

    [RelayCommand]
    private void EditFolders()
    {
        var win = new FoldersWindow(Profile.GameRoot, Profile.DedicatedServerRoot, Profile.CustomModRoots, IsHost)
            { Owner = Application.Current.MainWindow };
        if (win.ShowDialog() != true) return;
        ApplyFolders(win.GameRoot, win.ServerRoot, win.ModRoots);
    }

    /// <summary>
    /// Pins (or un-pins, with null) the profile's folders and rescans, since every one of them changes what the
    /// catalogue contains. The current list is collected first so ticks made before opening the dialog survive the scan.
    /// </summary>
    internal void ApplyFolders(string? gameRoot, string? serverRoot, IReadOnlyList<string> modRoots)
    {
        static string? Clean(string? p) => string.IsNullOrWhiteSpace(p) ? null : p.Trim();
        var roots = modRoots.Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (string.Equals(Clean(gameRoot), Profile.GameRoot, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Clean(serverRoot), Profile.DedicatedServerRoot, StringComparison.OrdinalIgnoreCase)
            && roots.SequenceEqual(Profile.CustomModRoots, StringComparer.OrdinalIgnoreCase))
            return;
        CollectProfileFromRows();
        Profile.GameRoot = Clean(gameRoot);
        Profile.DedicatedServerRoot = Clean(serverRoot);
        Profile.CustomModRoots = roots;
        Rescan();
        IsDirty = true;
    }

    /// <summary>
    /// Ids the CLIENT can load: the game's own Modules folder and the Steam workshop. Lets a mod-list sync tell a
    /// mod the Bannerlord launcher has simply never scanned from one that really is not installed.
    /// </summary>
    internal IReadOnlySet<string> InstalledClientSide() =>
        _preview is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : _preview.Catalog.Modules
                .Where(m => m.Source is ModuleSourceKind.GameModules or ModuleSourceKind.Workshop)
                .Select(m => m.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The on-disk version of each module in <see cref="InstalledClientSide"/>, for the mod-list sync's version check.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> InstalledClientVersions()
    {
        // With the releases of ModderLords' own modules on this PC: Launch client loads the one the server runs from there,
        // whatever version the game's Modules folder has.
        var have = LauncherDataSync.ClientSideVersions(_preview?.Catalog.Modules ?? []).ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var id in CompatReleases.Modules)
            if (CompatReleaseStore.Installed(id).Select(m => m.Version).OfType<string>().ToList() is { Count: > 0 } releases)
                have[id] = [.. have.GetValueOrDefault(id) ?? [], .. releases];
        return have;
    }

    internal IReadOnlySet<string> OfficialSelection()
    {
        CollectProfileFromRows();
        return new HashSet<string>(Profile.ClientOfficialModules, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Copies of one mod id, in the order they should be listed: the pinned one first, then the folder actually
    /// named after the mod, then newest version first. Same tie-breakers ModuleSelector uses when nothing is
    /// pinned, so the top row is the copy that would load if you never chose.
    /// </summary>
    private static List<DiscoveredModule> OrderCopies(List<DiscoveredModule> copies, string id, DiscoveredModule? pinned) =>
        copies.OrderByDescending(c => pinned is not null && ReferenceEquals(c, pinned))
              .ThenByDescending(c => c.FolderName.Equals(id, StringComparison.OrdinalIgnoreCase))
              .ThenByDescending(c => c.Version, StringComparer.OrdinalIgnoreCase)
              .ToList();

    /// <summary>Guards the untick cascade below against re-entering itself.</summary>
    private bool _syncingVersions;

    /// <summary>
    /// The engine loads a module id once, so ticking one copy unticks the others. Without this you could tick two
    /// versions of the same mod, and the launch would silently pick one of them - the list would be saying
    /// something the engine cannot do.
    /// </summary>
    private void ModRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_syncingVersions || e.PropertyName is not (nameof(ModRow.Enabled) or nameof(ModRow.Role) or nameof(ModRow.ServerAuthoritative) or nameof(ModRow.LockSettings))) return;
        if (sender is not ModRow row) return;
        IsDirty = true;
        if (e.PropertyName != nameof(ModRow.Enabled) || !row.Enabled || row.IsGameModule || !row.HasVersionSiblings)
        {
            RefreshPreview();
            return;
        }
        _syncingVersions = true;
        try
        {
            foreach (var other in Mods)
                if (!ReferenceEquals(other, row) && !other.IsGameModule
                    && other.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase) && other.Enabled)
                {
                    other.Enabled = false;
                    // The folder, not just the version: two copies at one version are told apart by nothing else.
                    Status = Loc.F("{0}: using {1} from {2}; the other copy was switched off.", row.Id, row.Version, row.Folder);
                }
        }
        finally { _syncingVersions = false; }
        RefreshPreview();
    }

    internal void CollectProfileFromRows()
    {
        // Game modules are a separate list on the profile: they have no role, no source path and no place in the
        // mod order, and writing them into Profile.Mods would make every exported mod list mention Native.
        var officialRows = Mods.Where(r => r.IsGameModule).ToList();
        if (officialRows.Count > 0)
            Profile.ClientOfficialModules = OfficialModules.WithRequired(officialRows.Where(r => r.Enabled || r.IsLocked).Select(r => r.Id));

        // A profile names each mod once, so the rows for one id collapse back to a single entry: the ticked copy
        // if there is one, otherwise the first. SourcePath is what carries the choice of copy to the launch.
        // GroupBy keeps first-appearance order, so the profile keeps the order shown in the list.
        var byId = Profile.Mods.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<ProfileMod>();
        foreach (var g in Mods.Where(r => !r.IsGameModule).GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase))
        {
            var row = g.FirstOrDefault(r => r.Enabled) ?? g.First();
            if (!byId.TryGetValue(g.Key, out var pm)) pm = new ProfileMod { Id = g.Key };
            pm.Enabled = row.Enabled;
            pm.Role = row.Role;
            pm.ServerAuthoritative = row.ServerAuthoritative;
            pm.LockSettingsToHost = row.LockSettings ? null : false;
            pm.ClientSideBehaviors = row.ClientSideBehaviors.ToList();
            // The pin moves only when a copy is ticked: that is the one way a user says "this copy". With every copy
            // unticked the rows say nothing about which, so a pin that still names a folder is left alone - taking
            // the first row instead is one of the ways a pinned server copy became the game's (1.2.5).
            if (!row.IsMissing && (row.Enabled || pm.SourcePath is null || !Directory.Exists(pm.SourcePath)))
                pm.SourcePath = row.Folder;
            ordered.Add(pm);
        }
        // Entries with no row this session are requirements, not a request to delete them from the profile -- and
        // not a request to MOVE them either. Appending them used to silently walk a hidden module to the end of the
        // load order on every save, which is how CoopNightly ended up loading after the mods that patch it.
        Profile.Mods = MergeKeepingPosition(ordered, Profile.Mods);
    }

    /// <summary>
    /// Puts back the entries that had no row, each at the index it held before. A save made in a mode that cannot
    /// show a row for something must not be the thing that reorders it.
    /// </summary>
    internal static List<ProfileMod> MergeKeepingPosition(List<ProfileMod> ordered, IReadOnlyList<ProfileMod> previous)
    {
        var present = new HashSet<string>(ordered.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        // Ascending, so several missing entries keep their order relative to each other as well.
        for (var i = 0; i < previous.Count; i++)
        {
            if (present.Contains(previous[i].Id)) continue;
            ordered.Insert(Math.Min(i, ordered.Count), previous[i]);
        }
        return ordered;
    }

    // ---- catalog / mods ----------------------------------------------------------------------------

    [RelayCommand]
    public void Rescan()
    {
        Mods.Clear();
        _preview = null;
        ScannedCatalog = null;
        _previewLines.Clear();
        _scanGeneration++;          // any background scan still running is for rows that no longer exist
        Host?.InvalidatePreview();
        LoadOrderPreview.Clear();
        try
        {
            // With no dedicated server installed - the normal case for a player, who only joins servers - the game's
            // own mods are scanned as a player's: the Mods tab, drops and Launch client still work, and only the
            // hosting parts wait for a server.
            var paths = IsHost && Host is not null ? LaunchSession.TryResolvePaths(Profile, out _) : null;
            ModuleCatalog catalog;
            string? gameRoot;
            if (paths is not null)
            {
                ServerRoot = paths.DedicatedServerRoot;
                catalog = LaunchSession.Scan(Profile, paths, out gameRoot);
            }
            else
            {
                ServerRoot = "";
                catalog = ClientLaunchSession.Scan(Profile, out gameRoot);
            }
            var noServer = IsHost && paths is null ? Loc.T(LaunchSession.NoServerMessage) : null;
            GameRoot = gameRoot ?? "(game install not found)";
            ScannedCatalog = (catalog, gameRoot);
            Messages.Clear();
            _blockedFiles.Clear();
            BlockedFileCount = 0;       // the background scan fills this in again
            foreach (var p in catalog.Problems) Messages.Add("catalog: " + p);
            var db = CompatDb.Reload();
            foreach (var p in db.Problems) Messages.Add("compat db: " + p);
            if (db.DownloadedAtUtc is { } downloaded)
                Messages.Add($"compat db: using the database downloaded {downloaded.ToLocalTime():yyyy-MM-dd HH:mm} in place of the bundled one");
            foreach (var m in LegacyModuleNotice(gameRoot, paths)) Messages.Add(m);
            if (noServer is not null) Messages.Add(noServer);
            CoopVersion = catalog.Modules.FirstOrDefault(m => m.IsStock && m.FolderName == "Coop")?.Version;

            // One row per module id AND version. The same mod routinely exists in the game's Modules folder and in
            // the workshop at different versions, and which one loads changes what you are playing - so both are
            // shown and you pick. Two copies at the SAME version are one row only while they also hold the same
            // top-level folders (ModuleCopies): a host's cut-down server copy next to the full one is a real choice,
            // and treating it as "nothing to choose" is what sent a pinned server copy back to the game's (1.2.5).
            // Every copy is kept here; the folding happens per mod below, once the copy that loads is known, so
            // that copy is never the one folded away.
            // The server supplies Coop in Host mode; in Player mode it is an ordinary selectable client mod.
            var stockIds = new HashSet<string>(catalog.Modules.Where(m => m.IsStock).Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
            // Coop is the exception to "stock modules are not rows". In Host mode the server supplies it, so it is
            // stock AND usually installed from the workshop as well - and where the workshop copy loads on the
            // players' machines is a real choice, made here, by the host who hands the list out. Prefer the
            // workshop copy: that is the one that actually loads on a player. Never a version sibling: one row.
            var byId = catalog.Modules.Where(m => !m.IsStock && !OfficialModules.IsGameModule(m.Id)
                                                  && (!stockIds.Contains(m.Id) || ClientManifest.CoopClientModuleIds.Contains(m.Id)))
                .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var side = paths is not null ? ModuleSelector.ModuleSide.Server : ModuleSelector.ModuleSide.Client;

            Mods.Clear();

            // The game's own modules come first and are shown as what they are. They were invisible before, which
            // meant a coop host had no way to turn off Birth and Aging or Fast Mode - both of which break coop -
            // without leaving the launcher for the TaleWorlds one.
            // Build every mod row first, in the profile's order, then place them. Which band a row belongs to is a
            // fact about its manifest, so the rows do not need to know about it while they are being made.
            var modRows = new List<ModRow>();
            foreach (var pm in Profile.Mods)
            {
                // Host mode: one Coop row, marking where Coop loads on the players' machines. The server's own copy
                // decides nothing here, so a version sibling would be a choice about nothing - show a single row.
                if (IsHost && ClientManifest.CoopClientModuleIds.Contains(pm.Id))
                {
                    var coop = (byId.TryGetValue(pm.Id, out var coopCopies) ? ModuleCopies.Distinct(coopCopies, pm.Id).FirstOrDefault() : null)
                               ?? catalog.Modules.FirstOrDefault(m => m.IsStock && m.FolderName == "Coop");
                    byId.Remove(pm.Id);
                    if (coop is null) continue;      // no Coop anywhere: nothing to place
                    modRows.Add(new ModRow
                    {
                        Module = coop, Enabled = true, Role = ServerRole.AsShipped,
                        IsCoopClientMarker = true, HostMode = true,
                    });
                    continue;
                }
                if (!byId.TryGetValue(pm.Id, out var copies))
                {
                    if (IsHost && stockIds.Contains(pm.Id)) continue;
                    copies = [];
                }
                // A pinned folder outside every scanned folder still loads - the launch reads it directly - so it
                // gets a row like any other copy. Without one the list showed, and then saved, a different copy.
                if (ModuleSelector.Pinned(pm, copies) is { } pinned && !copies.Contains(pinned)) copies.Add(pinned);
                if (copies.Count == 0)
                {
                    Messages.Add($"MISSING: {pm.Id} — download it, then Rescan, or right-click it → Remove from profile."
                                 + (string.IsNullOrWhiteSpace(pm.DownloadUrl) ? "" : " " + pm.DownloadUrl));
                    modRows.Add(new ModRow
                    {
                        Module = new DiscoveredModule(pm.Id, pm.LastVersion ?? "unknown", "", ModuleSourceKind.Custom,
                            new Bannerlord.ModuleManager.ModuleInfoExtended { Id = pm.Id, Name = pm.Id }),
                        IsMissing = true, Enabled = pm.Enabled, Role = pm.Role,
                        ServerAuthoritative = pm.ServerAuthoritative, ClientSideBehaviors = pm.ClientSideBehaviors.ToList(),
                        LockSettings = pm.LockSettingsToHost != false,
                    });
                    continue;
                }
                // The copy that is on is the one the launch would link, asked of ModuleSelector itself rather than
                // worked out again here; the rest are shown alongside it, newest first, and are off.
                var chosen = ModuleSelector.Pick(pm, copies, side)!;
                // Other builds of it that were downloaded, to switch to or go back to. After the pick: the launch does
                // not look in that folder for a copy nobody ticked, so they must not decide which one is on.
                copies = copies.Concat(DownloadedMods.Copies(pm.Id).Where(m => DownloadedMods.BuildOf(m) is not null
                    && !copies.Any(c => ModderLords.Core.Overlay.Junction.PathsEqual(c.FolderPath, m.FolderPath)))).ToList();
                foreach (var c in OrderCopies(ModuleCopies.Distinct(copies, pm.Id, chosen), pm.Id, chosen))
                    modRows.Add(new ModRow
                    {
                        Module = c, Enabled = pm.Enabled && ReferenceEquals(c, chosen), Role = pm.Role,
                        ServerAuthoritative = pm.ServerAuthoritative, ClientSideBehaviors = pm.ClientSideBehaviors.ToList(),
                        LockSettings = pm.LockSettingsToHost != false,
                    });
                byId.Remove(pm.Id);
            }
            // Mods new to this profile take their defaults from the compat database; existing entries are never rewritten.
            foreach (var kv in byId.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                // A host whose profile has never named Coop still needs the marker, so there is somewhere to say
                // where Coop loads on a player. Last is the honest default: it is where the server loads it.
                if (IsHost && ClientManifest.CoopClientModuleIds.Contains(kv.Key))
                {
                    modRows.Add(new ModRow
                    {
                        Module = ModuleCopies.Distinct(kv.Value, kv.Key)[0], Enabled = true, Role = ServerRole.AsShipped,
                        IsCoopClientMarker = true, HostMode = true,
                    });
                    continue;
                }
                var rec = db.Find(kv.Key);
                foreach (var c in OrderCopies(ModuleCopies.Distinct(kv.Value, kv.Key), kv.Key, null))
                    modRows.Add(new ModRow
                    {
                        Module = c, Enabled = false, Role = db.DefaultRoleFor(kv.Key),
                        ServerAuthoritative = rec?.ServerAuthoritative ?? false,
                        ClientSideBehaviors = rec?.ClientSideBehaviors.ToList() ?? new List<string>(),
                    });
            }

            // Tell each row how many siblings it has, and say so once in Messages - a mod installed twice at two
            // versions is worth noticing even if you never open the tooltip.
            foreach (var g in modRows.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase))
            {
                var n = g.Count();
                foreach (var r in g) r.VersionCount = n;
                // Two rows at one version cannot be told apart by version, so that case names the folders instead.
                if (n > 1) Messages.Add(g.Select(r => r.VersionLabel).Distinct(StringComparer.OrdinalIgnoreCase).Count() == n
                    ? $"{g.Key}: {n} versions installed ({string.Join(", ", g.Select(r => r.VersionLabel))}); only the ticked one loads"
                    : $"{g.Key}: {n} copies installed ({string.Join("; ", g.Select(r => r.Version + " in " + r.Folder))}); only the ticked one loads");
                foreach (var r in g.Where(r => !r.IsMissing && r.Module.HasUnparsableVersion))
                    Messages.Add($"{r.Id}: SubModule.xml says version “{r.Version}”, which Bannerlord cannot parse "
                               + "(a prefix letter then numbers only, e.g. v0.9.30). Everything that reads it, Coop's module check included, sees a0.0.0.");
            }

            // Band 0: frameworks. The list used to open with the game's own modules and say mods load after them,
            // which is not true of Harmony, ButterLib, UIExtenderEx or MCM - and the engine order panel next to it
            // said so. Same rule as LoadOrder.Compute, read from the same manifests.
            foreach (var row in modRows.Where(r => r.LoadsBeforeGame)) Mods.Add(row);

            // Band 1: the game's own modules. They were invisible before v0.8, which meant a coop host had no way to
            // turn off Birth and Aging or Fast Mode - both of which break coop - without leaving for the TaleWorlds
            // launcher.
            var wantedOfficials = new HashSet<string>(Profile.ClientOfficialModules, StringComparer.OrdinalIgnoreCase);
            foreach (var g in catalog.Modules
                         .Where(m => m.Source == ModuleSourceKind.GameModules && OfficialModules.IsGameModule(m.Id))
                         .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => OfficialModules.IsRequired(g.Key) ? 0 : OfficialModules.IsDlc(g.Key) ? 2 : 1)
                         .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var m = g.First();
                var on = OfficialModules.IsRequired(m.Id)
                         || wantedOfficials.Contains(m.Id) || wantedOfficials.Contains(m.FolderName);
                Mods.Add(new ModRow { Module = m, Enabled = on, Role = ServerRole.AsShipped, HostMode = IsHost });
            }
            // A required one shows as missing even when the saved list has lost it.
            foreach (var id in OfficialModules.WithRequired(Profile.ClientOfficialModules).Where(id => !Mods.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
                Mods.Add(new ModRow
                {
                    Module = new DiscoveredModule(id, "not installed", "", ModuleSourceKind.GameModules,
                        new Bannerlord.ModuleManager.ModuleInfoExtended { Id = id, Name = id }),
                    IsMissing = true, Enabled = true, Role = ServerRole.AsShipped, HostMode = IsHost,
                });

            // Band 2: everything else.
            foreach (var row in modRows.Where(r => !r.LoadsBeforeGame)) Mods.Add(row);

            // Rows are rebuilt on every scan, so the old ones (and their handlers) go with them.
            foreach (var row in Mods)
            {
                row.PropertyChanged += ModRowChanged;
                row.RoleChosen = before => ProfileChangeLog.Edited(Profile.Name, "Role drop-down",
                    new ModChange(row.Id, "Role", RoleLabels.For(before), RoleLabels.For(row.RoleChoice)));
            }

            foreach (var row in Mods) row.Compat = db.For(row.Id, row.Version);
            ApplyCrashNotes(updateSetNote: false); // RefreshPreview below does the mod set's
            NotifyMissingChanged();
            CheckCoopOrder();
            StartBackgroundScan();

            if (IsHost && Host is not null && paths is not null) Host.RefreshSaves(paths);
            RefreshPreview();
            UpdateModFolderWatch(gameRoot);
            OfferPendingLauncherApply();
            if (IsHost)
            {
                Host?.RefreshDrift();
                Host?.LoadGameplay();
            }
            Status = noServer ?? Loc.F("{0} installed mods enabled, "
                   + "{1} selected modules missing, "
                   + "{2} game modules", modRows.Count(r => r.Enabled && !r.IsMissing), Mods.Count(r => r.IsMissing && r.Enabled), Mods.Count(r => r.IsGameModule && r.Enabled && !r.IsMissing));
        }
        catch (Exception ex)
        {
            Status = ex.Message;
            ClientManifestText = Loc.T("Cannot scan this selection: ") + ex.Message;
            if (IsHost && Host?.ClientTarget is not null) UpdateShareText();
            Messages.Add(ex.Message);
        }
    }

    [RelayCommand]
    private void EditBehaviors()
    {
        if (SelectedMod is null) { Status = Loc.T("Select a mod first"); return; }
        var scan = SelectedMod.Scan;
        if (scan.CampaignBehaviors.Count + scan.MissionBehaviors.Count == 0) { Status = Loc.F("{0} has no campaign or mission behaviours to gate", SelectedMod.Id); return; }
        var win = new BehaviorsWindow(SelectedMod.Id, scan, SelectedMod.ClientSideBehaviors) { Owner = Application.Current.MainWindow };
        if (win.ShowDialog() == true)
        {
            SelectedMod.ClientSideBehaviors = win.ClientSide;
            if (!SelectedMod.ServerAuthoritative && win.ClientSide.Count < scan.CampaignBehaviors.Count + scan.MissionBehaviors.Count) SelectedMod.ServerAuthoritative = true;
            Status = Loc.F("{0}: {1} behaviour(s) server-only, {2} kept client-side", SelectedMod.Id, scan.CampaignBehaviors.Count + scan.MissionBehaviors.Count - win.ClientSide.Count, win.ClientSide.Count);
        }
    }

    [RelayCommand]
    private void ShowAuthority()
    {
        if (SelectedMod is null) { Status = Loc.T("Select a mod first"); return; }
        if (!SelectedMod.Module.HasCode) { Status = Loc.F("{0} has no code to analyse", SelectedMod.Id); return; }
        new AuthorityWindow(SelectedMod.Module) { Owner = Application.Current.MainWindow }.Show();
    }

    // ---- compat database ---------------------------------------------------------------------------

    /// <summary>Coop's version from the last scan (recorded as TestedCoopVersion); null when the server was not found.</summary>
    [ObservableProperty] private string? _coopVersion;

    /// <summary>
    /// Called once the window has drawn: asks GitHub for a newer compat database, off the UI thread. Silent when
    /// there is nothing to say, which includes being offline.
    ///
    /// A database that arrives is NOT applied here. It lands in the cache and is picked up by the next Rescan (which
    /// reloads the database anyway) or the next start. Reloading from this continuation could swap the database under
    /// a launch that is already preparing: LaunchSession reads CompatDb.Current several times while it plans, and
    /// those reads have to agree. Rescan is the point where the rows and their defaults are rebuilt from one database,
    /// so that is where a new one belongs.
    /// </summary>
    public async Task DownloadCompatDbAtStartupAsync()
    {
        var remote = CompatDbRemote.Default;
        if (!remote.Enabled) { Live.UpdateTab(); return; }
        using var http = ModderLords.Core.Updates.UpdateChecker.CreateCheckClient();
        var result = await Task.Run(() => remote.RefreshAsync(http, CompatDbRemote.ReadBundled(CompatDb.BundledPath)));
        if (result.Outcome == CompatDbRemoteOutcome.Updated)
            Messages.Add("compat db: a newer database was downloaded; it is used from the next \"Rescan mods\" or restart");
        // Once per refused file, not once per start: the sidecar remembers which one it was.
        else if (result is { Outcome: CompatDbRemoteOutcome.Rejected, AlreadyReported: false })
            Messages.Add($"compat db: the downloaded database was not used ({result.Reason}); keeping the one in use");

        // The verified profiles come the same way and are read fresh each time the Profiles window opens.
        var verified = VerifiedProfilesRemote.Default;
        var bundled = VerifiedProfiles.Load(VerifiedProfiles.BundledPath, null);
        var file = new VerifiedProfilesFile { Profiles = bundled.Profiles.ToList() };
        var outcome = await Task.Run(() => verified.RefreshAsync(http, bundled.Problems.Count > 0 ? null : file));
        if (outcome is { Outcome: CompatDbRemoteOutcome.Rejected, AlreadyReported: false })
            Messages.Add($"verified profiles: the downloaded file was not used ({outcome.Reason}); keeping the one in use");

        // And the list of compat releases, which is read again at every launch.
        var releases = await Task.Run(() => CompatReleasesRemote.Default.RefreshAsync(http, CompatReleases.ReadBundled(CompatReleases.BundledPath)));
        if (releases is { Outcome: CompatDbRemoteOutcome.Rejected, AlreadyReported: false })
            Messages.Add($"compat releases: the downloaded list was not used ({releases.Reason}); keeping the one in use");
        Host?.RefreshCompatChoices();

        await Live.StartAsync();
    }

    // ---- public crash counts (advisory notes on the Mods tab) ---------------------------------------------

    /// <summary>
    /// The week's public crash counts, from the cache (<see cref="CrashStatsCache"/>); null until read or when there are
    /// none. Read lazily the first time rows are built, and replaced when <see cref="RefreshCrashStatsAsync"/> fetches.
    /// Tests set it directly.
    /// </summary>
    internal ModderLords.Core.Reports.CrashStats? CrashStats
    {
        get
        {
            if (!_crashStatsRead)
            {
                _crashStatsRead = true;
                try { _crashStats = CrashStatsCacheFactory().Load(DateTime.UtcNow); }
                catch (Exception) { _crashStats = null; }
            }
            return _crashStats;
        }
        set { _crashStats = value; _crashStatsRead = true; ApplyCrashNotes(); }
    }
    private ModderLords.Core.Reports.CrashStats? _crashStats;
    private bool _crashStatsRead;

    /// <summary>Where the counts are kept and fetched from; tests point it at a folder of their own.</summary>
    internal Func<ModderLords.Core.Reports.CrashStatsCache> CrashStatsCacheFactory { get; set; } = () => ModderLords.Core.Reports.CrashStatsCache.Default;

    /// <summary>
    /// On the Mods tab in Host mode, above the list: the exact mod set the next launch would run crashed more than once
    /// this week. Empty hides it. Advisory only, like the per-mod notes: nothing about a launch depends on it.
    /// </summary>
    [ObservableProperty] private string _crashSetNoteText = "";

    /// <summary>
    /// Called once the window has drawn, after the compat database's refresh: fetches the public crash counts when the
    /// cached copy is due (every few hours), then shows them. Quiet when offline or when reports are switched off
    /// (MODDERLORDS_SERVER_REPORTS=off). The request carries nothing but itself.
    /// </summary>
    public async Task RefreshCrashStatsAsync()
    {
        var cache = CrashStatsCacheFactory();
        if (!cache.NeedsRefresh(DateTime.UtcNow)) return;
        using var http = ModderLords.Core.Updates.UpdateChecker.CreateCheckClient();
        if (await Task.Run(() => cache.RefreshAsync(http, DateTime.UtcNow)))
            CrashStats = cache.Load(DateTime.UtcNow);
    }

    /// <summary>Puts each mod's note on its row (Host mode only; the counts are servers'), then the mod set's.</summary>
    private void ApplyCrashNotes(bool updateSetNote = true)
    {
        var stats = IsHost ? CrashStats : null;
        foreach (var row in Mods)
            row.CrashNote = stats is null || row.IsMissing || row.IsGameModule ? null : stats.ForMod(row.Id, row.Version);
        if (updateSetNote) UpdateCrashSetNote();
    }

    /// <summary>The mod-set note for what the last preview would launch, hashed exactly as a server report would be.</summary>
    private void UpdateCrashSetNote()
    {
        CrashSetNoteText = IsHost && CrashStats is { } stats && Host?.PreviewPrepared is { } prepared
            ? CrashSetNoteFor(stats, HostViewModel.ReportModsFor(prepared))
            : "";
    }

    /// <summary>The banner text for this mod list (in load order, as a server report sends it); empty for none.</summary>
    internal static string CrashSetNoteFor(ModderLords.Core.Reports.CrashStats stats, IEnumerable<ModderLords.Core.Reports.ReportedMod> mods)
    {
        if (stats.ForModSet(ModderLords.Core.Reports.CrashStats.ModSetHash(mods)) is not { } note) return "";
        return (note.Clean > 0
                ? Loc.F("This exact mod set crashed {0} times this week, against {1} sessions that ended cleanly.", note.Crashes, note.Clean)
                : Loc.F("This exact mod set crashed {0} times this week.", note.Crashes))
            + " " + Loc.T("From anonymous crash reports sent by ModderLords hosts, which may include yours. Advisory only: you can still launch.");
    }

    private void RefreshCompatBadges()
    {
        var db = CompatDb.Reload();
        foreach (var p in db.Problems) Messages.Add("compat db: " + p);
        foreach (var row in Mods) row.Compat = db.For(row.Id, row.Version);
    }

    [RelayCommand]
    private void RecordCompat()
    {
        if (SelectedMod is null) { Status = Loc.T("Select a mod first"); return; }
        var win = new CompatRecordWindow(SelectedMod, CoopVersion) { Owner = Application.Current.MainWindow };
        if (win.ShowDialog() != true) return;
        try
        {
            if (win.RemoveLocal)
            {
                CompatDb.RemoveLocal(CompatDb.LocalPath, SelectedMod.Id);
                ProfileChangeLog.Did(Profile.Name, "remove a compat record", SelectedMod.Id);
                RefreshCompatBadges();
                Status = Loc.F("{0}: local record removed", SelectedMod.Id) + (SelectedMod.Compat.Source == CompatSource.Bundled ? Loc.T(", showing the bundled one") : "");
            }
            else if (CompatDb.LocalPart(win.Result, CompatDb.Current.FindBundled(SelectedMod.Id)) is { } part)
            {
                // Only what differs from the bundled record is stored. The dialog edits the effective record, and saving
                // that whole would pin today's bundled values in the local file, hiding every later bundled fix.
                CompatDb.SaveLocal(CompatDb.LocalPath, part);
                ProfileChangeLog.Did(Profile.Name, "edit a compat record", $"{SelectedMod.Id}: {win.Result.Verdict}, role {win.Result.DefaultRole?.ToString() ?? "not set"}");
                RefreshCompatBadges();
                Status = Loc.F("{0}: recorded as {1} in {2}", SelectedMod.Id, SelectedMod.CompatText, CompatDb.LocalPath);
            }
            else
            {
                // Nothing differs from the bundled record, so there is nothing of the user's to keep.
                CompatDb.RemoveLocal(CompatDb.LocalPath, SelectedMod.Id);
                ProfileChangeLog.Did(Profile.Name, "edit a compat record", SelectedMod.Id + ": same as the bundled one, none kept");
                RefreshCompatBadges();
                Status = Loc.F("{0}: same as the bundled record, no local record kept", SelectedMod.Id);
            }
        }
        catch (Exception ex) { Status = ex.Message; Messages.Add("compat db: " + ex.Message); }
    }

    [RelayCommand]
    private void ExportCompat()
    {
        var db = CompatDb.Current;
        // The user's own record as stored, not the effective one: an export of the merged record would hand the recipient
        // a copy of today's bundled values that then masks their own bundled record. A mod with only a bundled record
        // still exports that.
        var selected = SelectedMod is not null ? db.FindLocal(SelectedMod.Id) ?? db.Find(SelectedMod.Id) : null;
        var records = selected is not null ? new[] { selected } : db.LocalRecords.ToArray();
        if (records.Length == 0) { Status = Loc.T("Nothing to export: select a mod with a record, or record one first"); return; }
        var dlg = new SaveFileDialog
        {
            Title = selected is not null ? Loc.F("Export the {0} record", selected.Id) : Loc.T("Export all local records"),
            Filter = "Compat records (*.json)|*.json",
            FileName = selected is not null ? $"compat-{ProfileStore.Safe(selected.Id)}.json" : "compat-db.local.json",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            CompatDb.WriteFile(dlg.FileName, records);
            Status = Loc.F("Exported {0} record(s) to {1}", records.Length, dlg.FileName);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    /// <summary>How Submit… asks before opening the browser. Replaceable so tests never block on a message box.</summary>
    internal Func<string, bool> ConfirmCompatSubmit { get; set; } = message => MessageBox.Show(
        message, Loc.T("Submit compatibility record"), MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK;

    /// <summary>
    /// Sends a submission to the intake worker, or null when none is configured (<see cref="CompatIntakeClient.Endpoint"/>).
    /// It waits for the answer, at most <see cref="CompatIntakeClient.Timeout"/>. Replaceable so tests never reach the network.
    /// </summary>
    internal Func<CompatSubmissionFields, CompatIntakeResult>? SendCompatSubmission { get; set; } = CompatIntakeClient.Endpoint is { } endpoint
        ? fields => Task.Run(() => CompatIntakeClient.SendAsync(IntakeHttp, endpoint, fields)).GetAwaiter().GetResult()
        : null;

    private static readonly System.Net.Http.HttpClient IntakeHttp = new();

    /// <summary>Opens the issue form in the default browser. Replaceable so tests never start one.</summary>
    internal Action<string> OpenCompatSubmitPage { get; set; } = url =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });

    /// <summary>Puts an oversized record on the clipboard; false when Windows refuses. Replaceable for the same reason.</summary>
    internal Func<string, bool> CopyCompatSubmitText { get; set; } = text =>
    {
        try { Clipboard.SetText(text); return true; }
        catch (Exception) { return false; }
    };

    [RelayCommand]
    private void SubmitCompat() => SubmitCompatFrom(CompatDb.Current);

    /// <summary>Where the proofs of a working set-up are kept. Replaceable so tests never touch this PC's own file.</summary>
    internal string CompatProofPath { get; set; } = CompatProofStore.DefaultPath;

    /// <summary>
    /// How Submit… asks whether the other mods that are ready should go in the same issue: true for all of them,
    /// false for the selected mod alone, null to call it off. Replaceable so tests never block on a message box.
    /// </summary>
    internal Func<string, bool?> AskCompatSubmitOthers { get; set; } = message => MessageBox.Show(
        message, Loc.T("Submit compatibility records"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
    {
        MessageBoxResult.Yes => true,
        MessageBoxResult.No => false,
        _ => null,
    };

    /// <summary>What Submit… would send for one mod: its record, and the proof behind it when a player joined with exactly this.</summary>
    private sealed record CompatSubmitItem(ModRow Row, CompatRecord Record, ModSettings? Settings, CompatProof? Proof)
    {
        public bool Proven => Proof is not null;
    }

    /// <summary>
    /// The record Submit… would send for <paramref name="row"/>, or null with the reason there is nothing to send.
    /// What is sent is the mod's record with its settings on the Mods tab (role, server-only logic, the two folder
    /// lists) written into it: those live in the profile, so a record on its own never carried them.
    ///
    /// No Record… step is needed once ModderLords has watched the set-up work: a server hosted with this version and
    /// these settings, and a player on the campaign map (<see cref="RecordSessionProof"/>). Without that, only a
    /// record the user wrote themselves is offered - the bundled one came from the maintainer, and settings nobody
    /// has seen working are not something to send to every host.
    /// </summary>
    private CompatSubmitItem? CompatSubmitItemFor(ModRow row, CompatDb db, out string reason)
    {
        reason = "";
        var pm = row.IsGameModule ? null : Profile.Mods.FirstOrDefault(m => m.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        var effective = db.Find(row.Id);
        var settings = pm is null ? null : ModSettings.From(pm, effective, AutoServerExcluded(row.IsMissing ? null : row.Module, effective));
        var proof = settings is null ? null : CompatProofStore.Find(CompatProofPath, row.Id);
        var proven = proof is not null && proof.Covers(row.Version, CoopVersion, settings!);
        if (!proven && db.SourceOf(row.Id) != CompatSource.Local)
        {
            const string how = "host a server with it and have a player reach the campaign map (the Smoke test tab does both), then press Submit… again";
            reason = proof is not null
                ? $"{row.Id}: its version, Coop's version or its settings changed since a player last joined with it, so that no longer counts. To submit it, {how}."
                : effective is not null
                    ? $"{row.Id} shows the bundled record, which the maintainer already has. To send your own settings for it, {how}. Or press Record… to write a record by hand."
                    : $"{row.Id} has nothing to submit yet: {how}. Or press Record… to write a record by hand.";
            return null;
        }

        var record = settings?.Over(row.Id, effective) ?? effective!;
        if (proven)
        {
            // A join says the set-up runs; it does not overrule a verdict somebody chose.
            if (record.Verdict == CompatVerdict.Unknown) record.Verdict = CompatVerdict.Works;
            if (!record.IsVersionTested(row.Version)) record.TestedVersions.Add(row.Version);
            if (CoopVersion is not null) record.TestedCoopVersion = CoopVersion;
        }
        if (db.FindBundled(row.Id) is { } bundled && CompatSubmission.SameContent(bundled, record))
        {
            reason = $"{record.Id}: the bundled record already says exactly this, so there is nothing new to send";
            return null;
        }
        // The form's own gate, run here first: a record it would refuse is better stopped before the browser opens.
        if (CompatIntake.ValidateSubmission(CompatSubmission.RecordJson(record), record.Id).Problems is { Count: > 0 } refused)
        {
            reason = $"{record.Id}: the GitHub form would refuse this record. {refused[0].Replace("`", "'")}";
            return null;
        }
        return new CompatSubmitItem(row, record, settings, proven ? proof : null);
    }

    /// <summary>
    /// Opens a prefilled GitHub issue for the selected mod. When other mods of the profile have something to send as
    /// well (one hosted session proves every mod in it at once), it first offers to put them all in the same issue.
    /// </summary>
    internal void SubmitCompatFrom(CompatDb db)
    {
        if (SelectedMod is not { } row) { Status = Loc.T("Select a mod first"); return; }
        // The Role cell and the tick are edited on the row; the profile entry only has them once collected.
        CollectProfileFromRows();
        if (CompatSubmitItemFor(row, db, out var reason) is not { } chosen) { Status = reason; return; }

        var others = Mods.Where(m => !ReferenceEquals(m, row)).Select(m => CompatSubmitItemFor(m, db, out _)).OfType<CompatSubmitItem>()
            .Take(CompatIntake.MaxRecordsPerIssue - 1).ToList();
        if (others.Count > 0)
        {
            var answer = AskCompatSubmitOthers(
                $"{others.Count} other mod(s) also have a record ready to send: {string.Join(", ", others.Select(o => o.Record.Id))}.\n\n"
                + $"Yes: put them in the same GitHub issue as {chosen.Record.Id}.\nNo: send {chosen.Record.Id} alone.\n\n"
                + "Either way you are shown what will be sent before anything opens.");
            if (answer is null) return;
            if (answer == true) { SubmitSeveral([chosen, .. others]); return; }
        }

        var (record, settings, proof) = (chosen.Record, chosen.Settings, chosen.Proof);
        var link = CompatSubmission.Build(record, row.Version, CoopVersion, chosen.Proven ? CompatSubmission.ProofNote(proof!.ProvenAtUtc) : null);
        var message = $"This submits a compatibility record for {record.Id}: verdict {record.Verdict}, "
                    + (settings is null ? "" : $"its settings on the Mods tab ({settings.Describe()}), ")
                    + "the versions it was tested with, the defaults and notes in the record, plus this mod's version and Coop's. "
                    + (chosen.Proven
                        ? $"It also says that a server hosted this way started and a player reached the campaign map on {proof!.ProvenAtUtc:yyyy-MM-dd}. "
                        : "ModderLords has not watched a player join with these settings, so the form does not claim they were tried. ")
                    + "Nothing else about this PC, your profile or your other mods is included.";
        OpenCompatSubmission(link, message, $"the {record.Id} record", "is",
            "This record is too large to put in a link, so it will be copied to the clipboard (replacing what is there) for you to paste into the form.");
    }

    /// <summary>Several mods' records in one issue: one form, one review, and each record still checked on its own.</summary>
    private void SubmitSeveral(IReadOnlyList<CompatSubmitItem> items)
    {
        var records = items.Select(i => i.Record).ToList();
        var link = CompatSubmission.Build(records, CoopVersion,
            CompatSubmission.ProofNote(items.Select(i => (i.Record.Id, i.Proof?.ProvenAtUtc)).ToList()));
        var lines = items.Select(i => $"- {i.Record.Id}: verdict {i.Record.Verdict}"
            + (i.Settings is null ? "" : $", {i.Settings.Describe()}")
            + (i.Proven ? $"; a player reached the map with this on {i.Proof!.ProvenAtUtc:yyyy-MM-dd}" : "; not watched by ModderLords, so the form does not claim it was tried"));
        var message = $"This submits compatibility records for {items.Count} mods, in one issue:\n\n"
                    + string.Join("\n", lines) + "\n\n"
                    + "Each record carries its settings on the Mods tab, the versions it was tested with and the defaults and notes in the record, plus Coop's version. "
                    + "Nothing else about this PC, your profile or your other mods is included.";
        OpenCompatSubmission(link, message, $"the records of {items.Count} mods", "are",
            "These records are too large to put in a link, so they will be copied to the clipboard (replacing what is there) for you to paste into the form.");
    }

    /// <summary>
    /// Asks, then sends the submission straight to the intake when there is one (<see cref="SendCompatSubmission"/>).
    /// Without one, or when sending fails, it opens the prefilled form instead, putting the record on the clipboard first
    /// when the link could not carry it.
    /// </summary>
    private void OpenCompatSubmission(CompatSubmissionLink link, string description, string what, string verb, string clipboardNote)
    {
        var send = SendCompatSubmission;
        var message = description + "\n\n" + (send is not null
            ? "Pressing OK sends it straight to ModderLords on GitHub, where it becomes a public issue posted by ModderLords' bot. "
              + "No GitHub account is needed and nothing is posted from yours. If sending fails, the GitHub form opens instead."
            : "Nothing is sent by pressing OK here. Once you press Submit on GitHub it becomes a public issue posted from your own GitHub account.")
            + (link.RecordInUrl ? "" : (send is not null ? "\n\nIf the form has to open: " : "\n\n") + clipboardNote);
        if (!ConfirmCompatSubmit(message)) return;
        var subject = char.ToUpperInvariant(what[0]) + what[1..];

        var fellBack = "";
        if (send is not null)
        {
            var result = send(link.Fields);
            if (result.Sent)
            {
                try { OpenCompatSubmitPage(result.IssueUrl!); } catch (Exception) { /* the issue exists; the status says where */ }
                Status = Loc.F("Sent {0}: it is now a public issue on GitHub ({1}), where it is checked and then reviewed by the maintainer", what, result.IssueUrl);
                return;
            }
            fellBack = Loc.F("Could not send it directly ({0}), so the GitHub form opened instead. ", result.Message);
        }
        try
        {
            if (!link.RecordInUrl && !CopyCompatSubmitText(link.RecordJson))
            {
                Status = fellBack + Loc.F("{0} {1} too large for a link and could not be copied to the clipboard: use Export… and attach the file instead", subject, verb);
                return;
            }
            OpenCompatSubmitPage(link.Url);
            Status = fellBack + (link.RecordInUrl
                ? Loc.F("Opened the GitHub form for {0}. Nothing is posted until you press Submit there", what)
                : Loc.F("{0} {1} too large for a link, so that was copied to the clipboard: paste it into the Record field of the GitHub form that just opened, then press Submit there", subject, verb));
        }
        catch (Exception ex) { Status = fellBack + Loc.T("Could not open the GitHub form: ") + ex.Message; }
    }

    // ---- proof that a set-up works -----------------------------------------------------------------

    private JoinWatch _joinWatch = new();

    /// <summary>The Server tab's view model, wired so that a player reaching the map is remembered for Submit….</summary>
    private HostViewModel NewHost()
    {
        var host = new HostViewModel(this);
        // Any thread, once per server line; the watch does nothing after its first hit, and the write waits its turn
        // on the dispatcher like everything else that reads the profile.
        host.ServerLineObserved += line =>
        {
            if (_joinWatch.Observe(line)) Application.Current?.Dispatcher.BeginInvoke(() => OnPlayerJoined(host));
        };
        host.ServerExited += _ => _joinWatch = new JoinWatch();
        return host;
    }

    private void OnPlayerJoined(HostViewModel host)
    {
        try
        {
            var mods = host.ClientTarget?.Selections.Select(s => (s.Module.Id, (string?)s.Module.Version)).ToList() ?? [];
            var count = RecordSessionProof(host.ClientProfile, mods, CompatDb.Current, DateTime.UtcNow);
            if (count > 0)
                host.AddLine(LogCategory.Tool, $"[ModderLords] a player reached the campaign map: Submit… on the Mods tab can now send the settings of the {count} mod(s) hosted here as compatibility records");
        }
        catch (Exception ex) { Log(LogCategory.Tool, "[ModderLords] could not note that this set-up worked: " + ex.Message); }
    }

    /// <summary>
    /// Remembers, for every community mod of the profile the server was launched with, the version and settings it
    /// was hosted at when a player reached the map. Returns how many were noted.
    /// </summary>
    internal int RecordSessionProof(Profile launched, IEnumerable<(string Id, string? Version)> hosted, CompatDb db, DateTime nowUtc)
    {
        var proofs = new List<CompatProof>();
        foreach (var (id, version) in hosted)
        {
            if (OfficialModules.IsGameModule(id) || ClientManifest.CoopClientModuleIds.Contains(id)) continue;
            // The launcher's own modules ride along in the selection without a profile entry; they are not a mod's settings.
            var pm = launched.Mods.FirstOrDefault(m => m.Enabled && m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (pm is null) continue;
            var record = db.Find(id);
            proofs.Add(new CompatProof(pm.Id, version, CoopVersion, nowUtc, ModSettings.From(pm, record, AutoServerExcluded(InstalledModule(id), record))));
        }
        CompatProofStore.Add(CompatProofPath, proofs);
        return proofs.Count;
    }

    /// <summary>Which mods' records an import changed, for the change log: the first few by id, and how many were kept.</summary>
    internal static string ImportedRecords(CompatDb.ImportResult r)
    {
        static string Ids(IReadOnlyCollection<string> ids) => ids.Count == 0 ? "none"
            : string.Join(", ", ids.Take(20)) + (ids.Count > 20 ? $" and {ids.Count - 20} more" : "");
        return $"added {Ids(r.Added)}; updated {Ids(r.Updated)}; kept {r.Kept.Count}";
    }

    [RelayCommand]
    private void ImportCompat()
    {
        var dlg = new OpenFileDialog { Title = Loc.T("Import compat records"), Filter = "Compat records (*.json)|*.json|All files (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var r = CompatDb.ImportLocal(CompatDb.LocalPath, File.ReadAllText(dlg.FileName));
            ProfileChangeLog.Did(Profile.Name, "import compat records", ImportedRecords(r));
            RefreshCompatBadges();
            if (r.Added.Count > 0) Messages.Add("compat import: added " + string.Join(", ", r.Added));
            if (r.Updated.Count > 0) Messages.Add("compat import: updated " + string.Join(", ", r.Updated));
            foreach (var id in r.Kept) Messages.Add($"compat import: kept your local {id} record (the file's copy is not newer)");
            Status = Loc.F("Import: {0} added, {1} updated, {2} kept", r.Added.Count, r.Updated.Count, r.Kept.Count);
        }
        catch (Exception ex) { Status = ex.Message; Messages.Add("compat import: " + ex.Message); }
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    private bool CanMoveUp() => CanMove(-1);
    private bool CanMoveDown() => CanMove(1);

    /// <summary>
    /// Whether the selected row can move that way at all. The buttons are bound to this, so a row at the top or
    /// bottom of its band shows two greyed buttons instead of two that quietly do nothing - which is how the old
    /// ones behaved, and the reason the rules felt arbitrary.
    /// </summary>
    private bool CanMove(int delta)
    {
        if (SelectedMod is null || SelectedMod.IsGameModule) return false;
        var i = Mods.IndexOf(SelectedMod);
        var j = i + delta;
        return i >= 0 && j >= 0 && j < Mods.Count && Mods[j].Band == SelectedMod.Band;
    }

    partial void OnSelectedModChanged(ModRow? value)
    {
        NotifyMoveability();
        RemoveModCommand.NotifyCanExecuteChanged();
        OpenModFolderCommand.NotifyCanExecuteChanged();
        SetSourceLinkCommand.NotifyCanExecuteChanged();
        RequestCoopPatchCommand.NotifyCanExecuteChanged();
        EditModFoldersCommand.NotifyCanExecuteChanged();
    }

    // ---- removing mods that are gone ---------------------------------------------------------------

    /// <summary>
    /// The catalogue from the last Rescan, with the game root it found. Previews reuse it so an edit to the list never
    /// walks the disk; only Rescan (and a real launch, which ignores this) looks at the folders again. Null until a
    /// scan has succeeded, and after one that failed.
    /// </summary>
    internal (ModuleCatalog Catalog, string? GameRoot)? ScannedCatalog { get; private set; }

    /// <summary>Rows kept from the profile whose mod is no longer installed. Drives the "Remove missing" button, so it
    /// leaves out the game's required modules: with those removed, a launch used to start the game without them.</summary>
    public int MissingCount => Mods.Count(r => r.CanRemove);

    [RelayCommand(CanExecute = nameof(CanRemoveMod))]
    private void RemoveMod()
    {
        if (SelectedMod is not { CanRemove: true } row) return;
        RemoveRows([row]);
        Status = Loc.F("{0} removed from profile '{1}'. Save to keep the change.", row.Id, Profile.Name);
    }

    private bool CanRemoveMod() => SelectedMod is { CanRemove: true };

    [RelayCommand(CanExecute = nameof(HasMissing))]
    private void RemoveAllMissing()
    {
        var ids = Mods.Where(r => r.CanRemove).Select(r => r.Id).ToList();
        if (ids.Count == 0) return;
        if (MessageBox.Show(Loc.F("Take these {0} mod(s) that are no longer installed off profile '{1}'?\n\n{2}", ids.Count, Profile.Name, string.Join("\n", ids)),
                Loc.T("Remove missing mods"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        RemoveMissingRows();
    }

    private bool HasMissing() => MissingCount > 0;

    /// <summary>Subscribes to the missing mods on the Workshop (or, with auto-subscribe off, offers their pages).</summary>
    [RelayCommand(CanExecute = nameof(HasMissing))]
    private void SubscribeMissing() => SubscribeToMissing(auto: AutoSubscribeWorkshop || AskToSubscribe(),
        includeCoop: AlwaysSubscribeCoop && !CoopOnWorkshop());

    private bool AskToSubscribe() => MessageBox.Show(
        Loc.T("Subscribe to the missing mods through Steam? Steam shows you as playing Bannerlord for as long as it takes.\n\n"
        + "No opens their Workshop pages instead, so you can subscribe to each yourself."),
        Loc.T("Subscribe to missing mods"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>
    /// The profile's missing mods, split into those with a Workshop id (from the link the list carried) and those
    /// nothing here can fetch.
    /// </summary>
    internal (List<(ulong WorkshopId, string ModId)> Workshop, List<(string ModId, string? Link)> Manual) MissingBySource(IEnumerable<string> missingIds)
    {
        var workshop = new List<(ulong, string)>();
        var manual = new List<(string, string?)>();
        foreach (var id in missingIds.Where(id => !OfficialModules.IsGameModule(id)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var link = Profile.Mods.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.DownloadUrl;
            if (Core.Workshop.WorkshopEvent.ParseWorkshopId(link) is { } wid) workshop.Add((wid, id));
            else manual.Add((id, link));
        }
        return (workshop, manual);
    }

    /// <param name="includeCoop">Add the Bannerlord Coop Workshop item, which no list names as a missing mod.</param>
    /// <param name="onlyCoop">Subscribe to Coop and nothing else (the Coop toggle is on, general auto-subscribe is off).</param>
    private void SubscribeToMissing(bool auto, bool includeCoop = false, bool onlyCoop = false)
    {
        var ids = onlyCoop ? [] : Mods.Where(r => r.IsMissing && r.Enabled).Select(r => r.Id)
            .Concat(Profile.PendingLauncherApply ? ModListFile.AsListed(Profile).NotInstalled(InstalledClientSide()) : []);
        var (workshop, manual) = MissingBySource(ids);
        if ((includeCoop || onlyCoop) && !workshop.Any(w => w.WorkshopId == (ulong)ServerPaths.CoopWorkshopItemId))
            workshop.Insert(0, ((ulong)ServerPaths.CoopWorkshopItemId, "Bannerlord Coop"));
        if (workshop.Count == 0 && manual.Count == 0) return;
        var win = new WorkshopSubscribeWindow(workshop, manual, ClientLauncher.ResolveGameRoot(Profile), auto)
        {
            Owner = Application.Current.MainWindow,
        };
        win.ShowDialog();
        // The folder watch would get there too, a few seconds later; a rescan now shows the result as the window closes.
        if (!win.AnyInstalled || IsDirty) return;
        Rescan();
        ReportVersionMismatches(workshop.Select(w => w.ModId));
    }

    /// <summary>
    /// The Workshop only ever serves an item's latest version, so a freshly downloaded mod can be newer than the one
    /// the list was made with, and a server running the older one will turn the player away. Say so rather than let
    /// "installed" read as "ready".
    /// </summary>
    private void ReportVersionMismatches(IEnumerable<string> ids)
    {
        var mismatches = VersionMismatches(ids);
        if (mismatches.Count == 0) return;
        foreach (var m in mismatches)
            Log(LogCategory.Warning, $"[ModderLords] {m.Id}: the list wants {m.Wanted}, the Workshop gave {m.Installed}");
        MessageBox.Show(
            Loc.T("These mods downloaded at a different version from the one in the list. The Workshop only serves the latest, "
            + "so the host may need to update too, or send you the version they run:\n\n")
            + string.Join("\n", mismatches.Select(m => Loc.F("{0}: list {1}, installed {2}", m.Id, m.Wanted, m.Installed))),
            Loc.T("Version mismatch"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Mods in <paramref name="ids"/> installed at a version other than the one the profile recorded.</summary>
    internal List<(string Id, string Wanted, string Installed)> VersionMismatches(IEnumerable<string> ids)
    {
        var found = new List<(string, string, string)>();
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var wanted = Profile.Mods.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.LastVersion;
            if (string.IsNullOrWhiteSpace(wanted)) continue;
            var installed = Mods.Where(r => !r.IsMissing && r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
            // Any installed copy at the wanted version will do: it is the one the launch can pin.
            if (installed.Count == 0 || installed.Any(r => SaveHeaderReader.VersionsEqual(r.Version, wanted))) continue;
            found.Add((id, wanted, installed[0].Version));
        }
        return found;
    }

    /// <summary>
    /// The Mods tab's right-click "Request a Coop patch for this mod…": opens the commissions board at the selected mod,
    /// by its name and its download link (the one set with Set download link…, else its Workshop page).
    /// CommissionsBoard.ForMod sends only a Nexus or Workshop page.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSetSourceLink))]
    private void RequestCoopPatch()
    {
        if (SelectedMod is not { IsGameModule: false } row) return;
        var link = Profile.Mods.FirstOrDefault(m => m.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase))?.DownloadUrl
                   ?? ClientManifest.WorkshopUrl(row.Folder);
        var name = string.IsNullOrWhiteSpace(row.Module.Info?.Name) ? row.Id : row.Module.Info.Name;
        var url = ModderLords.Core.ThankYou.CommissionsBoard.ForMod(name, link);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Status = Loc.F("Could not open the commissions board: {0}", ex.Message); }
    }

    /// <summary>Records where the selected mod can be downloaded, so exported lists can tell importers.</summary>
    [RelayCommand(CanExecute = nameof(CanSetSourceLink))]
    private void SetSourceLink()
    {
        if (SelectedMod is not { IsGameModule: false } row) return;
        CollectProfileFromRows();
        var pm = Profile.Mods.FirstOrDefault(m => m.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        if (pm is null) return;
        var win = new SourceLinkWindow(row.Id, pm.DownloadUrl ?? ClientManifest.WorkshopUrl(row.Folder)) { Owner = Application.Current.MainWindow };
        if (win.ShowDialog() != true) return;
        pm.DownloadUrl = win.Link.Length == 0 ? null : win.Link;
        IsDirty = true;
        Status = Loc.F("{0}: download link {1}. Save to keep it.", row.Id, (pm.DownloadUrl is null ? "removed" : "set"));
    }

    private bool CanSetSourceLink() => SelectedMod is { IsGameModule: false };

    // ---- folders: server and client ------------------------------------------------------------------

    /// <summary>Lets a host say, folder by folder, whether the selected mod's folders are for the server, the game, or both.</summary>
    [RelayCommand(CanExecute = nameof(CanEditModFolders))]
    private void EditModFolders()
    {
        if (!CanEditModFolders() || SelectedMod is not { } row) return;
        var choices = ModFolderChoicesFor(row);
        var win = new ModFoldersWindow(row.Id, choices) { Owner = Application.Current.MainWindow };
        if (win.ShowDialog() != true) return;
        SetModFolders(row, choices.ServerExcluded, choices.ClientExcluded);
    }

    /// <summary>Set where a server is set up, so Host mode only; Coop's marker row and the game's own modules are never overlaid by choice.</summary>
    private bool CanEditModFolders() => IsHost && SelectedMod is { IsGameModule: false, IsCoopClientMarker: false };

    /// <summary>
    /// The dialog's rows for this row's mod: the folders of the copy the row shows, with the profile's two lists and
    /// the compat record's laid over them.
    /// </summary>
    internal ModFolderChoices ModFolderChoicesFor(ModRow row)
    {
        var pm = Profile.Mods.FirstOrDefault(m => m.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        var record = CompatDb.Current.Find(row.Id);
        // With no record, a data-only mod's automatic list stands where the record's would: it is what a launch does.
        return new ModFolderChoices(ModFolderChoices.FoldersIn(row.Folder), pm?.ServerExcludedFolders,
            (IReadOnlyList<string>?)record?.ServerExcludedFolders ?? AutoServerExcluded(row.Module, record) ?? [], pm?.ClientExcludedFolders,
            record?.ClientExcludedFolders);
    }

    /// <summary>The automatic "Client only" list for a mod with no record (<see cref="OverlayPlanner.RequestedExclusions"/>); null for none.</summary>
    internal static IReadOnlyList<string>? AutoServerExcluded(DiscoveredModule? module, CompatRecord? record) =>
        module is null || record is not null ? null : OverlayPlanner.RequestedExclusions(module, null, null).Requested;

    /// <summary>The installed copy a profile mod launches from, as the Mods tab shows it; null when it is not installed.</summary>
    private DiscoveredModule? InstalledModule(string id) =>
        (Mods.FirstOrDefault(r => r.Enabled && !r.IsMissing && r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
         ?? Mods.FirstOrDefault(r => !r.IsMissing && r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))?.Module;

    /// <summary>
    /// Stores the two lists on the profile entry, not on the row. Rows are thrown away and rebuilt from the profile
    /// on every Rescan, and <see cref="CollectProfileFromRows"/> writes back only what a row carries - so anything
    /// kept on the row has to be copied in both directions or it is lost. The profile entry itself survives both (it
    /// is reused by id), which is how the download link is kept too.
    /// </summary>
    /// <param name="serverExcluded">"Client only" folders: null = no opinion (the compat record decides), empty = none.</param>
    /// <param name="clientExcluded">"Server only" folders, the same way. With no record behind the list the two mean the same and null is stored.</param>
    internal void SetModFolders(ModRow row, List<string>? serverExcluded, List<string>? clientExcluded)
    {
        if (row.IsGameModule) return;
        // A mod that has only ever been a row has no profile entry yet; collecting creates one.
        CollectProfileFromRows();
        var pm = Profile.Mods.FirstOrDefault(m => m.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        if (pm is null) return;
        var recordHasServerOnly = CompatDb.Current.Find(row.Id)?.ClientExcludedFolders.Count > 0;
        if (clientExcluded is { Count: 0 } && !recordHasServerOnly) clientExcluded = null;
        // OK on an untouched dialog is not an edit, and must not ask for a save.
        if ((serverExcluded is null) == (pm.ServerExcludedFolders is null)
            && (clientExcluded is null) == (pm.ClientExcludedFolders is null)
            && ModFolderChoices.SameNames(serverExcluded, pm.ServerExcludedFolders)
            && ModFolderChoices.SameNames(clientExcluded, pm.ClientExcludedFolders))
            return;
        pm.ServerExcludedFolders = serverExcluded;
        pm.ClientExcludedFolders = clientExcluded;
        IsDirty = true;
        var clientOnly = serverExcluded switch
        {
            null => "client-only folders follow the compatibility database",
            { Count: 0 } => "no folder is client only",
            _ => "client only: " + string.Join(", ", serverExcluded),
        };
        var serverOnly = clientExcluded switch
        {
            null when recordHasServerOnly => "server-only folders follow the compatibility database",
            null or { Count: 0 } => "no folder is server only",
            _ => "server only: " + string.Join(", ", clientExcluded),
        };
        Status = Loc.F("{0}: {1}; {2}. Applies from the next launch. Save to keep it.", row.Id, clientOnly, serverOnly);
        // The preview's messages are where a host sees what the launch will do with the lists (and a rejected name).
        RefreshPreview();
    }

    /// <summary>Removes every missing row without asking. The command asks first; tests call this directly.</summary>
    internal void RemoveMissingRows()
    {
        var rows = Mods.Where(r => r.CanRemove).ToList();
        if (rows.Count == 0) return;
        RemoveRows(rows);
        Status = Loc.F("Removed {0} missing mod(s) from profile '{1}'. Save to keep the change.", rows.Count, Profile.Name);
    }

    /// <summary>
    /// Takes rows off the list AND out of the profile. Deleting the row alone is not enough: CollectProfileFromRows
    /// deliberately keeps profile entries that have no row (a shared list's requirements must survive), so the entry
    /// would simply come back on the next scan.
    /// </summary>
    private void RemoveRows(IReadOnlyList<ModRow> rows)
    {
        foreach (var row in rows)
        {
            row.PropertyChanged -= ModRowChanged;
            Mods.Remove(row);
            if (row.IsGameModule)
                Profile.ClientOfficialModules.RemoveAll(id => id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
            // Another installed copy of the same id keeps the entry; only the last row for an id takes it away.
            else if (!Mods.Any(r => !r.IsGameModule && r.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase)))
                Profile.Mods.RemoveAll(m => m.Id.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
            foreach (var m in Messages.Where(m => m.StartsWith($"MISSING: {row.Id} ", StringComparison.OrdinalIgnoreCase)).ToList())
                Messages.Remove(m);
        }
        if (rows.Contains(SelectedMod)) SelectedMod = null;
        IsDirty = true;
        NotifyMissingChanged();
        RefreshPreview();
    }

    private void NotifyMissingChanged()
    {
        OnPropertyChanged(nameof(MissingCount));
        RemoveModCommand.NotifyCanExecuteChanged();
        RemoveAllMissingCommand.NotifyCanExecuteChanged();
        SubscribeMissingCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanOpenModFolder))]
    private void OpenModFolder()
    {
        if (SelectedMod is not { IsMissing: false } row || !Directory.Exists(row.Folder)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(row.Folder) { UseShellExecute = true }); }
        catch (Exception ex) { Status = Loc.T("Could not open the folder: ") + ex.Message; }
    }

    private bool CanOpenModFolder() => SelectedMod is { IsMissing: false };

    /// <summary>Re-asks both buttons whether they are still available. Needed after a move as well as after a
    /// selection change: moving a row to the end of its band is what disables the button you just pressed.</summary>
    public void NotifyMoveability()
    {
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    private void Move(int delta)
    {
        if (SelectedMod is null) return;
        var i = Mods.IndexOf(SelectedMod);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= Mods.Count) return;
        if (!TryMove(i, j)) return;
        RefreshPreview();
    }

    /// <summary>
    /// The half-open range of rows sharing a band, so a drag can be clamped to it. Bands are contiguous by
    /// construction (Rescan builds them in order and no move can cross one), so a scan outwards is enough.
    /// </summary>
    public (int Start, int End) BandRange(int band)
    {
        var start = 0;
        while (start < Mods.Count && Mods[start].Band < band) start++;
        var end = start;
        while (end < Mods.Count && Mods[end].Band == band) end++;
        return (start, end);
    }

    /// <summary>
    /// Moves a row to an insertion point - the gap BEFORE index <paramref name="insertAt"/> - clamped into its own
    /// band. Clamping rather than refusing is deliberate: dragging past the end of a band parks the row at the end
    /// of the band, which is what the insertion line was showing, instead of silently doing nothing.
    /// </summary>
    /// <summary>
    /// The crashing arrangement, if this profile holds it: a mod that patches Coop placed before Coop. Bound to the
    /// Fix load order button's visibility, and reported in Messages by Rescan.
    /// </summary>
    [ObservableProperty] private string? _coopOrderWarning;

    private void CheckCoopOrder()
    {
        var finding = CoopOrderCheck.Inspect(Mods.Where(r => !r.IsGameModule)
            .Select(r => new ProfileMod { Id = r.Id, Enabled = r.Enabled || r.IsCoopClientMarker }).ToList(),
            CompatDb.Current.ClientFollowsCoop());
        CoopOrderWarning = finding?.Message(Profile.ManualLoadOrder);
        // Runs again once the background scan lands, so each line is said once rather than once per pass.
        void Say(string m) { if (!Messages.Contains(m)) Messages.Add(m); }
        if (CoopOrderWarning is not null) Say(CoopOrderWarning);

        // Mods nothing has placed, whose own submodule binds to Coop. The scan is filled in by the background pass,
        // so rows it has not reached yet simply do not report -- the next Rescan catches them.
        var binders = CoopOrderCheck.UnplacedCoopBinders(
            Mods.Where(r => !r.IsGameModule).Select(r => new ProfileMod { Id = r.Id, Enabled = r.Enabled || r.IsCoopClientMarker }).ToList(),
            Mods.Where(r => !r.IsMissing && r.ScanIfDone is { CoopAssemblyReferences.Count: > 0 }).Select(r => r.Id).ToList(),
            CompatDb.Current.ClientFollowsCoop(),
            id => Mods.FirstOrDefault(r => r.Id == id) is { IsMissing: false } row
                  && LoadOrder.LoadsAfterCoop(row.Module, ClientManifest.CoopClientModuleIds));
        foreach (var id in binders)
            Say($"{id} is listed before Coop and its own submodule references Coop's assemblies, which usually means it "
                       + "must load after Coop. Nothing records that, so it has not been moved — if the game crashes at startup, "
                       + "drag it below Coop and add a compatibility record.");
    }

    /// <summary>
    /// Moves Coop above the mods that patch it. Deliberately a button and not something Rescan does on its own:
    /// the user sees the move in the list and can drag it back before saving.
    /// </summary>
    [RelayCommand]
    private void FixCoopOrder()
    {
        var coop = Mods.FirstOrDefault(r => r.IsCoop);
        if (coop is null) return;
        var follows = CompatDb.Current.ClientFollowsCoop();
        var first = Mods.FirstOrDefault(r => follows.Contains(r.Id, StringComparer.OrdinalIgnoreCase));
        if (first is null || Mods.IndexOf(first) > Mods.IndexOf(coop)) return;
        if (!TryMoveTo(coop, Mods.IndexOf(first))) return;
        IsDirty = true;
        CheckCoopOrder();
        Status = Loc.F("Moved {0} above the mods that patch it — save the profile to keep it", coop.Id);
    }

    public bool TryMoveTo(ModRow row, int insertAt)
    {
        var from = Mods.IndexOf(row);
        if (from < 0 || row.IsGameModule) return false;
        var (start, end) = BandRange(row.Band);
        insertAt = Math.Clamp(insertAt, start, end);
        var to = from < insertAt ? insertAt - 1 : insertAt;
        if (to == from) return false;
        Mods.Move(from, to);
        NotifyMoveability();
        RefreshPreview();
        return true;
    }

    /// <summary>
    /// Moves a row, refusing any move that would take it out of its band. Shared by the buttons and by dragging.
    /// Returns false (having said why) when the move is not one the engine would honour.
    /// </summary>
    public bool TryMove(int from, int to)
    {
        if (from < 0 || from >= Mods.Count || to < 0 || to >= Mods.Count || from == to) return false;
        var row = Mods[from];
        if (row.IsGameModule)
        {
            Status = Loc.F("{0} is part of the game; the engine places it, not you.", row.Id);
            return false;
        }
        if (Mods[to].Band != row.Band)
        {
            Status = row.LoadsBeforeGame
                ? Loc.F("{0} is a framework: the game's own modules load after it because its manifest says so, so it stays above them.", row.Id)
                : Loc.F("{0} loads after the game's own modules. Only frameworks that ask for it (Harmony, ButterLib, UIExtenderEx, MCM) sit above them.", row.Id);
            return false;
        }
        Mods.Move(from, to);
        NotifyMoveability();
        return true;
    }

    /// <summary>
    /// Sorts the mod list into the order the engine actually uses. Your own order is only a preference: when it
    /// would load a mod before something it depends on, the whole preference is discarded and the dependency sort
    /// wins — which leaves the list on the left disagreeing with the engine order on the right, with no obvious way
    /// to reconcile them. This is that way.
    /// </summary>
    [RelayCommand]
    private void UseEngineOrder()
    {
        if (_preview is null) RefreshPreview();
        if (_preview is null) { Status = Loc.T("Nothing to order yet: rescan the mods first."); return; }

        var position = _preview.Order.ModuleIds
            .Select((id, i) => (id, i))
            .ToDictionary(x => x.id, x => x.i, StringComparer.OrdinalIgnoreCase);
        // Band first: a disabled mod is in no engine order at all, so sorting on position alone dropped every
        // disabled row to the bottom - including disabled frameworks, which would then sit below the game.
        var sorted = Mods.OrderBy(m => m.Band)
                         .ThenBy(m => position.TryGetValue(m.Id, out var i) ? i : int.MaxValue)
                         .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
        for (var target = 0; target < sorted.Count; target++)
        {
            var from = Mods.IndexOf(sorted[target]);
            if (from != target) Mods.Move(from, target);
        }
        RefreshPreview();
        Status = Loc.T("Mod list sorted into the engine's load order.");
    }

    /// <summary>
    /// What the next launch would load, for the Mods tab's order preview and the shared mod list. The two modes
    /// prepare through different sessions — the server plan builds an overlay and a save diff, the client plan
    /// builds neither — but both hand back the same module selection and order, which is all this needs.
    /// </summary>
    public sealed record PreviewResult(ModuleCatalog Catalog, LoadOrder.Result Order, ModuleSelectionResult Modules, IReadOnlyList<string> Messages);

    private PreviewResult? _preview;

    /// <summary>
    /// Opens the operation analysis for the current selection. A tool for writing operation contracts, so the Mods tab
    /// offers it only with Experimental compatibility on; launches run the analysis themselves when a contract applies.
    /// </summary>
    [RelayCommand]
    private async Task AnalyzeOperations(CancellationToken cancellationToken)
    {
        try
        {
            CollectProfileFromRows();
            var snapshot = ProfileStore.Snapshot(Profile);
            var request = IsHost ? OperationPreparation.Resolve(snapshot) : CreateClientAnalysisRequest(snapshot);
            Status = Loc.T("Analyzing selected operations…");
            var report = await Task.Run(() => OperationAnalysisService.Analyze(request, cancellationToken), cancellationToken);
            Status = report.Summary;
            new OperationAnalysisWindow(report) { Owner = Application.Current.MainWindow }.Show();
        }
        catch (OperationCanceledException) { Status = Loc.T("Analysis cancelled"); }
        catch (Exception ex) { Status = Loc.T("Operation analysis failed: ") + ex.Message; }
    }
    private static ModderLords.Analysis.AnalysisRequest CreateClientAnalysisRequest(Profile profile)
    {
        var prepared = ClientLaunchSession.Prepare(profile);
        return OperationAnalysisService.CreateRequest(profile, prepared.Modules, prepared.GameRoot);
    }

    /// <summary>
    /// Whether this list is the load order or merely a request. Wraps the profile flag so toggling it re-runs the
    /// preview immediately — the whole point is to see the order change.
    /// </summary>
    public bool ManualLoadOrder
    {
        get => Profile.ManualLoadOrder;
        set
        {
            if (Profile.ManualLoadOrder == value) return;
            Profile.ManualLoadOrder = value;
            IsDirty = true;
            OnPropertyChanged();
            Host?.InvalidatePreview();
            RefreshPreview();
        }
    }

    /// <summary>Switching profile changes the flag without anything assigning to it.</summary>
    partial void OnProfileChanged(Profile value)
    {
        OnPropertyChanged(nameof(ManualLoadOrder));
        OnPropertyChanged(nameof(ProfileHasCoop));
        Tests?.ProfileChanged();
    }

    [RelayCommand]
    public void RefreshPreview()
    {
        try
        {
            CollectProfileFromRows();
            _preview = HostsAServer ? Host!.PrepareServerPreview() : PrepareClientPreview();
            var p = _preview;
            LoadOrderPreview.Clear();
            foreach (var id in p.Order.ModuleIds) LoadOrderPreview.Add(id);
            SetPreviewMessages(p.Messages.Where(m => m.StartsWith("order:") || m.StartsWith(CoopWarningPrefix, StringComparison.Ordinal)));
            CoopWarningText = p.Messages.FirstOrDefault(m => m.StartsWith(CoopWarningPrefix, StringComparison.Ordinal)) is { } coopWarning
                ? coopWarning["WARNING: ".Length..] : "";
            UpdateShareText();
            if (IsHost) Host?.UpdateSaveDiff();
            UpdateCrashSetNote();
        }
        catch (Exception ex)
        {
            _preview = null;
            CrashSetNoteText = "";
            LoadOrderPreview.Clear();
            ClientManifestText = Loc.T("Cannot prepare this selection: ") + ex.Message;
            if (IsHost && Host?.ClientTarget is not null) UpdateShareText();
            SetPreviewMessages(["preview: " + ex.Message]);
        }
    }

    /// <summary>How CoopGameSupport's warning starts: the Coop this profile loads does not fit the installed game.</summary>
    private const string CoopWarningPrefix = "WARNING: Coop ";

    /// <summary>
    /// The banner under the top bar while this profile's Coop does not support the installed game (a game update came
    /// before Coop's): a player's game crashes as it loads Coop. Empty hides it. Set by every preview.
    /// </summary>
    [ObservableProperty] private string _coopWarningText = "";

    /// <summary>The lines the last preview put in Messages, so the next preview can take them back out.</summary>
    private readonly List<string> _previewLines = new();

    /// <summary>
    /// Replaces the previous preview's lines rather than adding to them. The preview runs on every tick and every
    /// drag, and it used to append each time, so one ordering warning filled the Messages list after a few clicks.
    /// </summary>
    private void SetPreviewMessages(IEnumerable<string> lines)
    {
        foreach (var old in _previewLines) Messages.Remove(old);
        _previewLines.Clear();
        foreach (var line in lines.Distinct())
        {
            if (Messages.Contains(line)) continue;
            Messages.Add(line);
            _previewLines.Add(line);
        }
    }

    private PreviewResult PrepareClientPreview()
    {
        var c = ClientLaunchSession.Prepare(Profile, ScannedCatalog);
        return new PreviewResult(c.Catalog, c.Order, c.Modules, c.Messages);
    }

    /// <summary>Bumped by every Rescan, so a background scan that outlives its rows stops instead of feeding them.</summary>
    private int _scanGeneration;

    /// <summary>
    /// Reads each installed mod's assemblies off the UI thread and hands the result to its row. The Behaviours,
    /// Settings and Server verdict columns show "…" until then; computing them while the grid drew froze the window
    /// on a large mod list.
    /// </summary>
    private void StartBackgroundScan()
    {
        var rows = Mods.Where(r => !r.IsMissing).ToList();
        if (rows.Count == 0) return;
        // For the contract lines: a module by id, the ticked copy first. Read here, on the UI thread, from the rows.
        var installed = rows.GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (g.FirstOrDefault(r => r.Enabled) ?? g.First()).Module, StringComparer.OrdinalIgnoreCase);
        var generation = _scanGeneration;
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Task.Run(() =>
        {
            var scanned = new List<(ModRow Row, AutoCompatSignals Signals)>();
            foreach (var row in rows)
            {
                if (generation != _scanGeneration) return;
                ModderLords.Core.Compat.ScanResult scan;
                try { scan = ModderLords.Core.Compat.AssemblyScan.Scan(row.Module); }
                catch { continue; }     // a mod removed mid-scan; the next Rescan drops its row anyway
                var signals = AutoSignalsFor(row.Module, scan);
                scanned.Add((row, signals));
                IReadOnlyList<string> contractLines;
                try { contractLines = ContractCoverage.Describe(row.Module, id => installed.GetValueOrDefault(id)); }
                catch { contractLines = []; }
                dispatcher.BeginInvoke(() =>
                {
                    if (generation != _scanGeneration) return;
                    row.ApplyScan(scan);
                    row.ContractLines = contractLines;
                    row.AutoSignals = signals;
                    row.RefreshAutoCompat();
                });
            }
            // The authority classifier last, and only for mods every cheaper check passed: it reads Coop's own code
            // and the mod's in full, so a large list would otherwise hold up the scan columns.
            ClassifyAuthorityForAutoCompat(scanned, generation, dispatcher);
            // Only the enabled rows: a blocked assembly in a mod nobody has ticked is not a problem anyone has.
            var blocked = rows.Where(r => r.Enabled)
                .Select(r => (Row: r, Files: BlockedFiles.Find(r.Module.FolderPath)))
                .Where(x => x.Files.Count > 0)
                .ToList();
            if (generation != _scanGeneration) return;
            dispatcher.BeginInvoke(() =>
            {
                if (generation != _scanGeneration) return;
                ReportBlocked(blocked);
                CheckCoopOrder();   // the coop-binding check reads the scans, so it only has an answer once they are in
            });
        });
    }

    /// <summary>The cheap signals for the auto verdict: the scan, and server classes the manifest names but the DLLs lack.</summary>
    private static AutoCompatSignals AutoSignalsFor(DiscoveredModule module, ModderLords.Core.Compat.ScanResult scan)
    {
        IReadOnlyList<string>? missing;
        try { missing = module.HasCode ? OverlayPlanner.MissingServerSubmoduleClasses(module, ModderLords.Core.Compat.AssemblyScan.ModuleTypeNames) : []; }
        catch { missing = null; }
        return new AutoCompatSignals(scan, missing, null, null);
    }

    /// <summary>
    /// Runs the authority classifier for the code mods with no record that passed every cheaper check, against the
    /// installed Coop, and redoes their auto verdict. Without Coop's GameInterface.dll they stay Unknown and say why.
    /// </summary>
    private void ClassifyAuthorityForAutoCompat(IReadOnlyList<(ModRow Row, AutoCompatSignals Signals)> scanned, int generation,
        System.Windows.Threading.Dispatcher dispatcher)
    {
        var db = CompatDb.Current;
        // The signals as this pass gathered them, not read back from the rows: those are set on the UI thread later.
        var pending = scanned.Where(x => !x.Row.IsGameModule && !x.Row.IsCoop && db.Find(x.Row.Id) is null
                                         && ModderLords.Core.Compat.AutoCompat.NeedsAuthority(x.Row.Module, x.Signals))
            .ToList();
        if (pending.Count == 0) return;
        ModderLords.Core.Compat.Authority.CoopSinkCatalogue? coop = null;
        try
        {
            if (ModderLords.Core.Compat.Authority.CoopSinks.FindGameInterface(GamePaths.SteamLibraries()) is { } gameInterface)
                coop = ModderLords.Core.Compat.Authority.CoopSinks.Load(gameInterface);
        }
        catch { coop = null; }
        if (coop is null) return; // they keep "not classified" as their reason
        foreach (var (row, signals) in pending)
        {
            if (generation != _scanGeneration) return;
            ModderLords.Core.Compat.Authority.AuthorityReport report;
            try { report = ModderLords.Core.Compat.Authority.AuthorityScan.Classify(ModderLords.Core.Compat.Authority.ModAnalysis.Analyse(row.Module), coop); }
            catch (Exception ex) { report = new ModderLords.Core.Compat.Authority.AuthorityReport { ModuleId = row.Id, NotAnalysable = true, Notes = { ex.Message } }; }
            var withAuthority = signals with { Authority = report };
            dispatcher.BeginInvoke(() =>
            {
                if (generation != _scanGeneration) return;
                row.AutoSignals = withAuthority;
                row.RefreshAutoCompat();
            });
        }
    }

    /// <summary>
    /// Says, in the Messages list, which enabled mods Windows has blocked, and arms the button that clears them.
    /// This is worth its own notice rather than a line per mod: a player whose zip was blocked usually has EVERY
    /// mod from it blocked at once, and the symptom they came here with is that none of them do anything.
    /// </summary>
    private void ReportBlocked(IReadOnlyList<(ModRow Row, IReadOnlyList<string> Files)> blocked)
    {
        _blockedFiles = blocked.SelectMany(b => b.Files).ToList();
        BlockedFileCount = _blockedFiles.Count;
        if (blocked.Count == 0) return;
        Messages.Add($"BLOCKED: Windows is blocking {_blockedFiles.Count} file(s) in {blocked.Count} enabled mod(s), so the "
                   + "game loads the mod's folder but none of its code — the usual cause is extracting a download without "
                   + "unblocking the zip first. Use “Unblock them” to clear it, then restart the game.");
        foreach (var b in blocked.OrderBy(b => b.Row.Id, StringComparer.OrdinalIgnoreCase))
            Messages.Add($"  blocked: {b.Row.Id} — {b.Files.Count} file(s)");
    }

    /// <summary>Files the last scan found blocked, kept so the command does not have to walk the disk again.</summary>
    private List<string> _blockedFiles = new();

    [ObservableProperty] private int _blockedFileCount;

    public bool HasBlockedFiles => BlockedFileCount > 0;

    partial void OnBlockedFileCountChanged(int value) => OnPropertyChanged(nameof(HasBlockedFiles));

    /// <summary>Clears the mark-of-the-web the scan found. Nothing is undone by it and nothing needs elevating.</summary>
    [RelayCommand]
    private void UnblockMods()
    {
        var files = _blockedFiles.ToList();
        if (files.Count == 0) return;
        var cleared = BlockedFiles.UnblockAll(files);
        var failed = files.Count - cleared;
        Log(LogCategory.Tool, $"[ModderLords] unblocked {cleared} file(s)"
            + (failed > 0 ? $"; {failed} refused — close the game and the Bannerlord launcher, then try again" : ""));
        if (failed == 0) Messages.Add("Unblocked. Restart Bannerlord for the mods to load.");
        _blockedFiles = files.Where(BlockedFiles.IsBlocked).ToList();
        BlockedFileCount = _blockedFiles.Count;
    }

    internal void UpdateShareText()
    {
        var shared = IsHost ? Host?.ClientTarget : null;
        var modules = shared?.Modules ?? _preview?.Modules;
        if (modules is null) return;
        var entries = ClientManifest.From(modules);
        if (!IsHost) ClientManifestText = ClientManifest.ToPlayerText(entries);
        else
        {
            var coop = modules.Catalog.Modules.FirstOrDefault(m => m.IsStock && m.FolderName == "Coop");
            ClientManifestText = ClientManifest.ToText(entries, coop?.Id ?? "Coop", coop?.Version ?? "");
            if (Host?.IsRunning == true) ClientManifestText = Loc.T("Running server — ") + Host.ClientProfile.Name + "\n" + ClientManifestText;
        }
        if (Host?.IsRunning != true || !IsHost)
        {
            var missing = Mods.Where(m => m.Enabled && m.IsMissing).Select(m => m.Id).ToList();
            if (missing.Count > 0) ClientManifestText = Loc.T("INCOMPLETE — download these selected mods before launching: ") + string.Join(", ", missing) + "\n\n" + ClientManifestText;
        }
    }

    internal ModListFile? CurrentExport()
    {
        RefreshPreview();
        var shared = IsHost ? Host?.ClientTarget : null;
        var modules = shared?.Modules ?? _preview?.Modules;
        if (modules is null) return null;
        var file = ModListFile.From(modules, IsHost ? Host?.ClientProfile ?? Profile : Profile, "ModderLords");
        // A Linux server has no Steam listing: the list says where to join it.
        return IsHost && Host?.ServerAddressForPlayers is { } address ? file with { ServerAddress = address } : file;
    }

    // ---- export ------------------------------------------------------------------------------------

    [RelayCommand]
    private void CopyManifest()
    {
        RefreshPreview();
        if (_preview is not null || (IsHost && Host?.ClientTarget is not null)) Clipboard.SetText(ClientManifestText);
    }

    /// <summary>Writes the current mod list, versions and load order to a file another player or host can import.</summary>
    [RelayCommand]
    private void ExportList()
    {
        var file = CurrentExport();
        if (file is null) { Status = Loc.T("Nothing to export yet: rescan the mods first."); return; }
        var dlg = new SaveFileDialog
        {
            Title = Loc.T("Export this mod list"),
            Filter = "Mod list (*.json)|*.json",
            FileName = $"modlist-{ProfileStore.Safe(file.Name ?? Profile.Name)}.json",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            ModListFile.Write(dlg.FileName, file);
            Status = Loc.F("Exported {0} mods to {1}", file.Mods.Count, dlg.FileName);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    /// <summary>
    /// Reads a shared mod list and offers the two things it is good for: setting this PC's Bannerlord launcher up to
    /// match, and creating a server profile that runs the same set in the same order.
    /// </summary>
    [RelayCommand]
    private void ImportList()
    {
        var dlg = new OpenFileDialog { Title = Loc.T("Import a shared mod list"), Filter = "Mod list (*.json)|*.json|All files (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;
        ModListFile file;
        try { file = ModListFile.Read(dlg.FileName); }
        catch (Exception ex) { Status = ex.Message; Messages.Add("import: " + ex.Message); return; }
        ImportListFrom(file, dlg.FileName);
    }

    /// <summary>The rest of an import once the list is read: from the file picker, a dropped file or a share code.</summary>
    internal void ImportListFrom(ModListFile file, string label)
    {
        if (file.ServerAddress is { } address)
            Log(LogCategory.Tool, $"[ModderLords] {label}: the host's server is at {address}; join it with Direct IP in Coop's server list");
        var win = new ImportListWindow(file, label, ProfileStore.List().ToList(), AutoSubscribeWorkshop, AlwaysSubscribeCoop) { Owner = Application.Current.MainWindow };
        if (win.ShowDialog() != true) return;
        AutoSubscribeWorkshop = win.AutoSubscribe;
        AlwaysSubscribeCoop = win.AlwaysSubscribeCoop;

        try
        {
            // Mods the launcher cannot be given yet. Without a profile to hold them they would only be logged and
            // then forgotten, and downloading them would mean importing the file all over again.
            var missing = file.NotInstalled(InstalledClientSide());
            if (win.CreateProfile || (win.ApplyToLauncher && missing.Count > 0))
            {
                var name = win.ProfileNameText.Length > 0 ? win.ProfileNameText : "shared";
                var imported = file.ToProfile(name);
                imported.PendingLauncherApply = win.ApplyToLauncher && missing.Count > 0;
                ProfileChangeLog.Did(imported.Name, "import a mod list", $"{file.Mods.Count} mods, {missing.Count} not installed");
                ProfileStore.Save(imported);
                LoadProfileList();
                SelectedProfileName = imported.Name;
                Log(LogCategory.Tool, $"[ModderLords] imported profile “{imported.Name}” with {file.Mods.Count} mods");
                if (missing.Count > 0)
                    Log(LogCategory.Warning, $"[ModderLords] {missing.Count} mods from the shared list are not installed: {string.Join(", ", missing)}. "
                                           + $"Profile “{imported.Name}” keeps them; once they are downloaded you will be offered the launcher update again.");
            }
            // Before the launcher update, so whatever downloads while the window is open goes into LauncherData.xml too.
            var coop = AlwaysSubscribeCoop && !CoopOnWorkshop();
            if (AutoSubscribeWorkshop && (missing.Count > 0 || coop)) SubscribeToMissing(auto: true, includeCoop: coop);
            else if (coop) SubscribeToMissing(auto: true, onlyCoop: true);
            if (win.ApplyToLauncher) ApplyListToLauncher(file, "the shared file");
            Status = missing.Count > 0 ? Loc.F("Import done — {0} mods still to download.", missing.Count) : Loc.T("Import done.");
        }
        catch (Exception ex) { Status = ex.Message; Log(LogCategory.Error, "[ModderLords] import: " + ex); }
    }

    /// <summary>
    /// Shows what bringing LauncherData.xml in line with <paramref name="file"/> would change and, on confirmation,
    /// does it. Returns whether the launcher list was written.
    /// </summary>
    private bool ApplyListToLauncher(ModListFile file, string what)
    {
        var path = ClientManifest.DefaultLauncherDataPath();
        // A format 2 list knows where Coop loads on a player, so the sync may place it. Format 1 does not.
        var plan = LauncherDataSync.ComputePlan(file.ToClientEntries(), file.ToOrder(), path, InstalledClientSide(),
            file.ClientOfficialModules?.ToHashSet(StringComparer.OrdinalIgnoreCase),
            orderIncludesCoopPosition: file.FormatVersion >= 2, installedVersions: InstalledClientVersions(),
            clientOptional: file.ClientOptionalIds);
        if (file.CoopPositionUnknown)
            Log(LogCategory.Warning, "[ModderLords] shared list: written by an older ModderLords and does not record where Coop loads. "
                                   + "Coop has been left where it is; if you use mods that patch Coop, drag it above them.");
        foreach (var b in plan.Blockers) Log(LogCategory.Warning, $"[ModderLords] shared list: {b.Id} — {b.Detail}");
        var confirm = new LauncherSyncWindow(plan, path, LauncherDataSync.DefaultBackupRoot()) { Owner = Application.Current.MainWindow };
        if (confirm.ShowDialog() != true) return false;
        var applied = LauncherDataSync.Apply(plan, path, LauncherDataSync.DefaultBackupRoot());
        if (applied is null) return false;
        Log(LogCategory.Tool, $"[ModderLords] launcher mod list set from {what} (backup: {applied.BackupPath})");
        return true;
    }

    /// <summary>Missing-mod count last seen per pending profile, so the offer is made when it drops, not on every scan.</summary>
    private readonly Dictionary<string, int> _pendingMissingSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// After a scan: if this profile holds an imported list the launcher could not fully take, and some of what was
    /// missing has since been installed, offer to apply it again. Runs after the scan returns, never inside it.
    /// </summary>
    private void OfferPendingLauncherApply()
    {
        if (!Profile.PendingLauncherApply || Application.Current is null) return;
        var file = ModListFile.AsListed(Profile);
        var missing = file.NotInstalled(InstalledClientSide());
        var name = Profile.Name;
        var seen = _pendingMissingSeen.TryGetValue(name, out var s) ? s : (int?)null;
        _pendingMissingSeen[name] = missing.Count;
        if (missing.Count > 0 && (seen is null || missing.Count >= seen)) return;

        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (!Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return;
            var text = missing.Count == 0
                ? $"Every mod from the list imported into “{name}” is now installed. Set up the Bannerlord launcher to match?"
                : $"Some mods from the list imported into “{name}” are now installed ({missing.Count} still missing). Update the Bannerlord launcher with what is here so far?";
            if (MessageBox.Show(text, Loc.T("Imported mod list"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                if (!ApplyListToLauncher(file, $"profile “{name}”") || missing.Count > 0) return;
                // Cleared on the stored copy too, without saving any unsaved edits in the list along with it.
                var stored = ProfileStore.Load(name);
                if (stored is not null) { stored.PendingLauncherApply = false; ProfileStore.Save(stored); }
                Profile.PendingLauncherApply = false;
                _pendingMissingSeen.Remove(name);
                Status = Loc.F("Launcher set up from “{0}” — nothing left to download.", name);
            }
            catch (Exception ex) { Status = ex.Message; Log(LogCategory.Error, "[ModderLords] pending import: " + ex); }
        });
    }

    // ---- watching for downloads -------------------------------------------------------------------

    private readonly List<FileSystemWatcher> _modFolderWatchers = new();
    private System.Windows.Threading.DispatcherTimer? _modFolderDebounce;

    /// <summary>
    /// While the list has mods that are not installed, watch the Workshop content folder and the game's Modules so a
    /// finished download is picked up without anyone pressing Rescan. Stopped as soon as nothing is missing.
    /// </summary>
    private void UpdateModFolderWatch(string? gameRoot)
    {
        foreach (var w in _modFolderWatchers) w.Dispose();
        _modFolderWatchers.Clear();
        if (Application.Current is null || !(Profile.PendingLauncherApply || Mods.Any(r => r.IsMissing && r.Enabled))) return;

        var folders = GamePaths.SteamLibraries()
            .Select(lib => Path.Combine(lib, "steamapps", "workshop", "content", GamePaths.BannerlordAppId.ToString()))
            .Append(gameRoot is null ? "" : Path.Combine(gameRoot, "Modules"))
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            try
            {
                var w = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.DirectoryName, IncludeSubdirectories = false };
                w.Created += OnModFolderChanged;
                w.Renamed += OnModFolderChanged;
                w.EnableRaisingEvents = true;
                _modFolderWatchers.Add(w);
            }
            catch (Exception ex) { Log(LogCategory.Warning, $"[ModderLords] cannot watch {folder} for downloads: {ex.Message}"); }
        }
    }

    private void OnModFolderChanged(object sender, FileSystemEventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // Steam creates the item folder as the download lands; wait for it to go quiet before scanning.
            _modFolderDebounce ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _modFolderDebounce.Tick -= ModFolderSettled;
            _modFolderDebounce.Tick += ModFolderSettled;
            _modFolderDebounce.Stop();
            _modFolderDebounce.Start();
        });

    private void ModFolderSettled(object? sender, EventArgs e)
    {
        _modFolderDebounce?.Stop();
        // A rescan rebuilds the rows from the saved profile, so it would throw away unsaved ticks and drags.
        if (IsDirty) { Status = Loc.T("New mods were downloaded — save, then Rescan to pick them up."); return; }
        Rescan();
    }

    /// <summary>
    /// Starts the player's own Bannerlord with exactly the mods this profile enables.
    ///
    /// Player mode uses the editable profile; Host mode uses the running server snapshot when available.
    /// Both launch an explicit module token. Ambiguous copies use a private launch view; invalid selections
    /// report an error instead of silently falling back to an unrelated launcher selection.
    /// </summary>
    [RelayCommand]
    private Task LaunchClient() => LaunchClientAsync(checkLiveServer: true);

    /// <param name="checkLiveServer">False after a refused join, where what the server runs is known better than the list says.</param>
    private async Task LaunchClientAsync(bool checkLiveServer)
    {
        var clientLog = BeginClientLaunchLog();
        try
        {
            if (ClientLauncher.IsClientRunning())
            {
                Status = Loc.T("Bannerlord is already running.");
                return;
            }

            if (checkLiveServer && !HostsAServer && !await Live.BeforePlayAsync())
            {
                AppendClientLaunchLog(clientLog, "not started: " + Status);
                return;
            }

            // Host mode joins the server this app is running, so the server's mod list is the one that must be
            // matched; the client plan would happily launch a set the server rejects. With no server installed
            // there is nothing to match, and the game starts with the profile's own mods, as in Player mode.
            if (HostsAServer)
            {
                // Its own server's versions are on this PC once it ran; a refused join elsewhere may have chosen another.
                if (!Host!.IsRunning) await DownloadCompatChoicesAsync(clientLog);
                if (!Host!.SyncLauncherData()) return;
                var client = Joining(Host.PrepareClientLaunch(), Host.ClientProfile);
                AppendClientLaunchLog(clientLog, client.Plan.Describe());
                foreach (var message in client.Messages) AppendClientLaunchLog(clientLog, message);
                var process = ClientLaunchSession.Start(client.Plan, note => { Log(LogCategory.Tool, "[ModderLords] " + note); AppendClientLaunchLog(clientLog, note); });
                Status = Loc.F("Client started for server profile '{0}' (pid {1}).", Host!.ClientProfile.Name, process.Id);
                AppendClientLaunchLog(clientLog, $"started pid={process.Id}");
                ProfileChangeLog.Did(Host!.ClientProfile.Name, "start the game", "for the server");
                WatchGame(process, client);
                WatchForUpdateRequest(process);
                return;
            }

            // Saved first, as Host mode's Launch does: what you played with is what the profile holds next time.
            CollectProfileFromRows();
            if (!KeepVerifiedModsUnchanged()) return;
            ProfileStore.Save(Profile);
            IsDirty = false;
            // Before Prepare, so a compat module installed now is found rather than reported missing.
            LogCompanionInstalls(InstallCompanionModules(Profile));
            await DownloadCompatChoicesAsync(clientLog);
            var prepared = Joining(ClientLaunchSession.Prepare(Profile), Profile);

            foreach (var m in prepared.Messages) Log(LogCategory.Tool, "[ModderLords] " + m);
            AppendClientLaunchLog(clientLog, prepared.Plan.Describe());
            foreach (var message in prepared.Messages) AppendClientLaunchLog(clientLog, message);
            var p = ClientLaunchSession.Start(prepared.Plan, note => { Log(LogCategory.Tool, "[ModderLords] " + note); AppendClientLaunchLog(clientLog, note); });
            Status = Loc.F("Bannerlord started with {0} modules (pid {1}).", prepared.Order.ModuleIds.Count, p.Id);
            Log(LogCategory.Tool, $"[ModderLords] Play: {prepared.Plan.Exe} (pid {p.Id})");
            AppendClientLaunchLog(clientLog, $"started pid={p.Id}");
            ProfileChangeLog.Did(Profile.Name, "start the game");
            WatchGame(p, prepared);
            WatchForUpdateRequest(p);
        }
        catch (MissingBaseModulesException ex)
        {
            var text = Loc.F(MissingBaseModulesException.MessageFormat, string.Join(", ", ex.Modules), ex.Folder);
            Status = text.ReplaceLineEndings(" ");
            Log(LogCategory.Error, "[ModderLords] Play: " + ex.Message);
            AppendClientLaunchLog(clientLog, "not started: " + ex.Message);
            // Too long for the one-line status, and the game's absence needs explaining.
            if (Application.Current is not null)
                MessageBox.Show(text, Loc.T("Game files missing"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Status = Loc.T("Play: ") + ex.Message;
            Log(LogCategory.Error, "[ModderLords] Play: " + ex);
            AppendClientLaunchLog(clientLog, "FAILED\n" + ex);
        }
    }

    /// <summary>For a Live Server's profile the game also joins that server (<see cref="JoinOnLaunch"/>).</summary>
    internal static ClientLaunchSession.Prepared Joining(ClientLaunchSession.Prepared prepared, Profile profile) =>
        JoinOnLaunch.Arguments(profile) is { Count: > 0 } join ? prepared with { Plan = prepared.Plan with { ExtraArguments = join } } : prepared;

    /// <summary>Before the game starts: the versions of ModderLords' modules this profile chose, or a refused join chose for it.</summary>
    private async Task DownloadCompatChoicesAsync(string? clientLog)
    {
        if (CompatReleaseStore.Missing(Profile).Count == 0) return;
        Status = Loc.T("Getting the compat files…");
        foreach (var m in await CompatReleaseStore.DownloadChosenAsync(ProfileStore.Snapshot(Profile), HostViewModel.CompatHttp, refresh: false))
        {
            Log(m.StartsWith("WARNING", StringComparison.Ordinal) ? LogCategory.Warning : LogCategory.Tool, "[ModderLords] " + m);
            AppendClientLaunchLog(clientLog, m);
        }
        Host?.InvalidatePreview();
    }

    // ---- the player's game refused over ModderLords' own module ------------------------------------------

    /// <summary>
    /// While the game Play or Launch client started runs, waits for its note that Coop refused the join over a module
    /// ModderLords installs (<see cref="ClientUpdateRequest"/>), then fixes it: closes the game, installs the server's
    /// version (updating ModderLords itself when it does not carry it yet) and starts the game again.
    /// </summary>
    private void WatchForUpdateRequest(System.Diagnostics.Process process)
    {
        var pid = process.Id;
        var path = ClientUpdateRequest.FilePath;
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!process.HasExited)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    if (ClientUpdateRequest.TryRead(path, pid) is not { } note) continue;
                    try { File.Delete(path); } catch (Exception) { }
                    await dispatcher.InvokeAsync(() => HandleUpdateRequestAsync(note, process)).Task.Unwrap();
                    return;
                }
            }
            catch (Exception ex) { _ = dispatcher.BeginInvoke(() => Log(LogCategory.Tool, "[ModderLords] join update watch stopped: " + ex.Message)); }
        });
    }

    /// <summary>What the game's note asks for (see <see cref="WatchForUpdateRequest"/>). Runs on the UI thread.</summary>
    internal async Task HandleUpdateRequestAsync(ClientUpdateRequest.Note note, System.Diagnostics.Process game)
    {
        string Bundled(string id) => (id.Equals(LaunchSession.SyncModuleId, StringComparison.OrdinalIgnoreCase)
            ? LaunchSession.LocateSyncModule() : LaunchSession.LocateCompanion(id))?.Version!;
        var what = string.Join(", ", note.Modules.Select(m => $"{m.Id} (server {m.Server}, this game {m.Client ?? "none"})"));
        var action = ClientUpdateRequest.Decide(note, Bundled, Profile.CompatVersionOf);
        Log(LogCategory.Tool, $"[ModderLords] Coop refused the join over {what}.");
        if (Host?.IsRunning != true && await Live.MovedOnAsync() is { } live)
        {
            Status = Loc.F("{0} has moved on; updating and restarting Bannerlord…", live.Name);
            Log(LogCategory.Tool, $"[ModderLords] {live.Name} is at revision {live.Revision} and this profile is at {Profile.LiveRevision}; updating it.");
            await CloseGameAsync(game);
            if (await Live.UpdateAsync(live)) await LaunchClientAsync(checkLiveServer: false);
            else Status = Live.Message;
            return;
        }
        // While this profile's own server runs, its game follows that server, and the choice is that server's.
        if (Host?.IsRunning != true && await SwitchesForAsync(note, Bundled) is { } switches)
        {
            Status = Loc.T("Restarting Bannerlord with the server's version of ModderLords' module…");
            await CloseGameAsync(game);
            foreach (var (id, version) in switches)
            {
                Profile.UseCompatVersion(id, version);
                Log(LogCategory.Tool, $"[ModderLords] this profile now uses {id} {version ?? Bundled(id) + ", which came with ModderLords"}, as that server does.");
            }
            // Only the choice: other edits the user has not saved yet stay unsaved.
            if (ProfileStore.Load(Profile.Name) is { } saved)
            {
                foreach (var (id, version) in switches) saved.UseCompatVersion(id, version);
                ProfileStore.Save(saved);
            }
            Host?.InvalidatePreview();
            Host?.RefreshCompatChoices();
            var gameRoot = ClientLauncher.ResolveGameRoot(Profile);
            await Task.Run(() => { ClientModuleInstaller.Ensure(gameRoot); ClientModuleInstaller.EnsureCompanions(switches.Keys, gameRoot); });
            await LaunchClientAsync(checkLiveServer: false);
            return;
        }
        switch (action)
        {
            case ClientUpdateRequest.Action.ChosenVersion:
                Status = Loc.F("This profile uses its own version of ModderLords' module, and the server runs another: {0}. Use the server's version in this profile.", what);
                Log(LogCategory.Warning, "[ModderLords] " + Status);
                return;
            case ClientUpdateRequest.Action.ServerOlder:
                Status = Loc.T("The server runs an older ModderLords than you. Ask the host to update ModderLords.");
                Log(LogCategory.Warning, "[ModderLords] " + Status);
                return;
            case ClientUpdateRequest.Action.Reinstall:
                Status = Loc.T("Restarting Bannerlord with the server's version of ModderLords' module…");
                Log(LogCategory.Tool, "[ModderLords] " + Status);
                await CloseGameAsync(game);
                var root = ClientLauncher.ResolveGameRoot(Profile);
                var installs = await Task.Run(() => new[] { ClientModuleInstaller.Ensure(root) }
                    .Concat(ClientModuleInstaller.EnsureCompanions(note.Modules.Select(m => m.Id), root)).ToList());
                foreach (var r in installs) Log(r.Outcome == ClientModuleInstaller.InstallOutcome.Failed ? LogCategory.Warning : LogCategory.Tool, "[ModderLords] " + r.Message);
                await LaunchClientAsync(checkLiveServer: false);
                return;
            case ClientUpdateRequest.Action.UpdateModderLords:
                var release = await UpdateViewModel.FindNewerAsync();
                if (release is null || Update is not { } update)
                {
                    Status = Loc.T("The server runs a newer ModderLords than the latest release. Ask the host which version to install.");
                    Log(LogCategory.Warning, "[ModderLords] " + Status);
                    return;
                }
                Status = Loc.F("The server runs a newer ModderLords. Updating to {0}, then restarting Bannerlord…", ModderLords.Core.Updates.UpdateChecker.Format(release.Version));
                Log(LogCategory.Tool, "[ModderLords] " + Status);
                await CloseGameAsync(game);
                if (!await update.InstallAsync(release, play: true))
                    Log(LogCategory.Warning, "[ModderLords] The update did not install, so Bannerlord was not restarted. Update ModderLords, then press Play.");
                return;
        }
    }

    /// <summary>
    /// <see cref="ClientUpdateRequest.Switch"/> against the list of releases, which is read again first when the server's
    /// version is not in it: a server may run a release that is newer than this app's start.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string?>?> SwitchesForAsync(ClientUpdateRequest.Note note, Func<string, string?> bundled)
    {
        IReadOnlyDictionary<string, string?>? Try()
        {
            var index = CompatReleases.Current;
            return ClientUpdateRequest.Switch(note, bundled, Profile.CompatVersionOf,
                (id, version) => index.Find(id, version) is { } r && r.Problem(CompatReleases.Running) is null);
        }
        if (Try() is { } known) return known;
        try { await CompatReleasesRemote.Default.RefreshAsync(HostViewModel.CompatHttp, CompatReleases.ReadBundled(CompatReleases.BundledPath)); }
        catch (Exception) { return null; }
        return Try();
    }

    private async Task CloseGameAsync(System.Diagnostics.Process game)
    {
        try
        {
            if (game.HasExited) return;
            // The game sits on Coop's refusal pop-up: no campaign is open on a client, so nothing is lost.
            if (!await GameClose.CloseAsync(game, GameClose.Grace))
                Log(LogCategory.Tool, "[ModderLords] Bannerlord did not close when asked, so ModderLords ended it. Coop may list that as a crash.");
            // Windows still lists it for a few seconds while it frees the game's memory, and the launch that follows
            // would stop at "already running".
            for (var i = 0; i < 40 && ClientLauncher.IsClientRunning(); i++) await Task.Delay(500);
        }
        catch (Exception) { }
    }

    /// <summary>Started by the updater with <see cref="App.PlayArg"/>: the game again, as the refused join left off.</summary>
    internal void PlayAfterUpdate()
    {
        Log(LogCategory.Tool, "[ModderLords] Updated to join the server; starting Bannerlord.");
        _ = LaunchClient();
    }

    // ---- the player's game crashing --------------------------------------------------------------------

    /// <summary>
    /// Sends a game-crash report, or null when no report server is configured. Used in Player mode; Host mode sends
    /// through <see cref="HostViewModel.SendReport"/>, so the Console says so and the banner can ask about the logs.
    /// Replaceable so tests never reach the network.
    /// </summary>
    internal Func<ModderLords.Core.Reports.ServerReport, Task<ModderLords.Core.Reports.ServerReportResult>>? SendGameReport { get; set; } =
        ModderLords.Core.Reports.ServerReportClient.Endpoint is { } endpoint
            ? report => ModderLords.Core.Reports.ServerReportClient.SendAsync(GameReportHttp, endpoint, report)
            : null;

    private static readonly System.Net.Http.HttpClient GameReportHttp = new();

    /// <summary>Where the game writes rgl_log_&lt;pid&gt;.txt and the watchdog's log: beside the crashes folder.</summary>
    internal static string GameLogsDir => ServerPaths.EngineLogsDir;

    /// <summary>
    /// Waits, off the UI thread, for the game Play or Launch client started to exit; if it crashed, reports it
    /// (<see cref="ModderLords.Core.Reports.GameSessionReport"/>) unless reports are off (Server tab). Never holds
    /// anything up: the game runs detached, and closing ModderLords first simply sends nothing.
    /// </summary>
    private void WatchGame(System.Diagnostics.Process process, ClientLaunchSession.Prepared prepared)
    {
        var mods = GameReportMods(prepared);
        var versions = GameReportVersions(prepared);
        var started = DateTimeOffset.Now;
        var pid = process.Id;
        var profile = HostsAServer ? Host!.ClientProfile.Name : Profile.Name;
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _ = Task.Run(async () =>
        {
            // On this PC only, so it does not wait on the report setting.
            var history = LaunchHistory.Begin(GameHistory(Guid.NewGuid().ToString("N"), started.UtcDateTime, profile, versions, mods, prepared));
            int code;
            try { await process.WaitForExitAsync(); code = process.ExitCode; }
            catch (Exception) { return; }   // not ours to wait on, or gone without a code
            var ran = DateTimeOffset.Now - started;
            var report = GameCrashReport(pid, code, ran, GameLogsDir, versions, mods);
            LaunchHistory.Update(history, l => l with { End = report is null ? LaunchEnd.Closed : LaunchEnd.Crashed, ExitCode = code, Seconds = (int)ran.TotalSeconds });
            // Reads the setting itself, as it is now: a game can run for hours.
            if (report is null) return;
            var since = SinceItWorked.Lines(LaunchRecord.Game);
            await dispatcher.InvokeAsync(() =>
            {
                if (since is not null) foreach (var l in SinceItWorked.ForConsole(since)) Log(LogCategory.Warning, l);
                return ReportGameCrash(report);
            });
        });
    }

    internal static LaunchRecord GameHistory(string id, DateTime atUtc, string profile, ModderLords.Core.Reports.ReportVersions versions,
        IReadOnlyList<ModderLords.Core.Reports.ReportedMod> mods, ClientLaunchSession.Prepared prepared) => new()
    {
        Id = id, Kind = LaunchRecord.Game, StartedUtc = atUtc, Profile = LaunchHistory.Code(profile),
        ModderLords = versions.ModderLords, Coop = versions.Coop, BannerlordVersion = versions.Game,
        Mods = mods.Select(m => new LaunchedMod(m.Id, m.Version, null,
            prepared.Mods.FirstOrDefault(p => p.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase)) is { } own ? LaunchHistory.Fingerprint(own) : null)).ToList(),
    };

    /// <summary>The report for game <paramref name="pid"/> that exited with <paramref name="code"/>, from its logs in <paramref name="logsDir"/>.</summary>
    internal static ModderLords.Core.Reports.ServerReport? GameCrashReport(int pid, int code, TimeSpan ran, string logsDir,
        ModderLords.Core.Reports.ReportVersions versions, IReadOnlyList<ModderLords.Core.Reports.ReportedMod> mods)
    {
        try
        {
            var watchdog = ReadShared(Path.Combine(logsDir, $"watchdog_log_{pid}.txt"));
            var gameLog = ReadShared(Path.Combine(logsDir, $"rgl_log_{pid}.txt"))?.Split('\n');
            return ModderLords.Core.Reports.GameSessionReport.Build(code, ran, watchdog, gameLog, versions, mods);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Sends a game-crash report: through the Host side when there is one (Console line, logs banner).</summary>
    internal Task? ReportGameCrash(ModderLords.Core.Reports.ServerReport report)
    {
        if (!SendServerReports) return null;
        if (Host is not null) return Host.SendReport(report);
        if (SendGameReport is not { } send) return null;
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        return Task.Run(async () =>
        {
            ModderLords.Core.Reports.ServerReportResult result;
            try { result = await send(report); }
            catch (Exception ex) { result = new ModderLords.Core.Reports.ServerReportResult(false, ex.Message); }
            var text = result.Sent
                ? Loc.T("Your game crashed. Sent an anonymous game crash report: the mod list and versions, and the error's type and methods; nothing personal.")
                : Loc.F("The {0} report was not sent: {1}", Loc.T("game crash"), result.Message);
            _ = dispatcher.BeginInvoke(() => Log(LogCategory.Tool, "[ModderLords] " + text));
        });
    }

    /// <summary>The game's modules in load order, with the version of the copy it loaded.</summary>
    internal static IReadOnlyList<ModderLords.Core.Reports.ReportedMod> GameReportMods(ClientLaunchSession.Prepared prepared) =>
        prepared.Order.ModuleIds.Select(id => new ModderLords.Core.Reports.ReportedMod(id,
            (prepared.Mods.Concat(prepared.Officials).FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? prepared.Catalog.Find(id))?.Version)).ToList();

    /// <summary>ModderLords' version, the game's Coop and the installed game.</summary>
    private static ModderLords.Core.Reports.ReportVersions GameReportVersions(ClientLaunchSession.Prepared prepared)
    {
        var v = typeof(MainViewModel).Assembly.GetName().Version;
        var coop = prepared.Order.ModuleIds.FirstOrDefault(id => ClientManifest.CoopClientModuleIds.Contains(id)) is { } coopId
            ? (prepared.Mods.FirstOrDefault(m => m.Id.Equals(coopId, StringComparison.OrdinalIgnoreCase)) ?? prepared.Catalog.Find(coopId))?.Version
            : null;
        string? game = null;
        try { game = CoopGameSupport.GameVersion(prepared.GameRoot); } catch (Exception) { }
        return new ModderLords.Core.Reports.ReportVersions(v is null ? null : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}", coop, game);
    }

    private static string? ReadShared(string path)
    {
        if (!File.Exists(path)) return null;
        // The watchdog and the engine may still hold their logs open.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    private string BeginClientLaunchLog()
    {
        var directory = Path.Combine(ProfileStore.RootDir, "logs");
        Directory.CreateDirectory(directory);
        Preflight.RotateLogs(directory, "client-launch-*.log", keep: 20, maxTotalBytes: 64L * 1024 * 1024);
        var path = Path.Combine(directory, $"client-launch-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
        AppendClientLaunchLog(path, $"{DateTimeOffset.Now:O} mode={Mode} profile={Profile.Name}");
        return path;
    }

    private static void AppendClientLaunchLog(string path, string text)
    {
        try { File.AppendAllText(path, text + Environment.NewLine); } catch { }
    }

}

public partial class GameplayRow : ObservableObject
{
    public required string Path { get; init; }
    public required System.Text.Json.JsonValueKind Kind { get; init; }
    public required string Original { get; init; }
    public string[]? Choices { get; init; }
    public bool HasChoices => Choices is not null;
    [ObservableProperty] private string _value = "";
    public string Section => Path.Contains('.') ? Path[..Path.IndexOf('.')] : "";
    public string Key => Path.Contains('.') ? Path[(Path.IndexOf('.') + 1)..] : Path;
}

/// <summary>An entry of the Gameplay tab's Difficulty preset list: a <see cref="Coop.Config.DifficultyPresets"/> name and how it reads.</summary>
public sealed record GameplayPresetChoice(string Name, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The width of the Share tab's second column: a star in Host mode, zero in Player mode. A collapsed child does
/// not shrink its grid column, so without this the mod list would sit in half a tab with nothing beside it.
/// </summary>
public sealed class HostColumnWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is true ? new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) : new System.Windows.GridLength(0);
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Shows the Server tab's note while the server cannot use the join port typed there (ServerSettings.VisibilityHoldsJoinPort).
/// Takes the join port, Steam, visibility and whether the server is on another machine.</summary>
public sealed class JoinPortNoteConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        values is [int port, bool steam, ServerVisibility visibility, bool remote] && !remote
        && new ServerSettings { JoinPort = port, Steam = steam, Visibility = visibility }.VisibilityHoldsJoinPort
            ? Visibility.Visible : Visibility.Collapsed;
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
