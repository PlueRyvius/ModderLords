using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using ModderLords.Core.Testing;

namespace ModderLords.Foundry.App;

/// <summary>Where our own Coop module for a mod is read from: a GitHub repository (with a branch and a folder inside
/// it), or a local folder, or, with everything empty, nowhere because we have none.</summary>
public sealed record OursChoice(string Repo = "", string Branch = "", string Path = "", string Folder = "")
{
    public static OursChoice Of(ModStatus mod) => new(mod.OursRepo, mod.OursBranch, mod.OursPath, mod.OursFolder);
    /// <summary>The same choice in the form it is saved in. Throws <see cref="OursCopyException"/> for a name git could not be given.</summary>
    public OursChoice Checked()
    {
        var repo = OursCopy.Repo(Repo);
        return repo.Length > 0 ? new(repo, OursCopy.Branch(Branch), OursCopy.Folder(Path)) : new(Folder: Folder.Trim());
    }
}

/// <summary>One card on the Needs you tab.</summary>
public sealed record Card(string Title, string Detail, string Action, Command Run);

public sealed record StepVm(string Name, string Look);

public sealed class ModVm(ModStatus status) : Observable
{
    public ModStatus Status { get; } = status;
    public string Title => Status.Name;
    public string Subtitle => $"{Status.Id}  {Status.Version}";
    public Assessment? Assessment { get; private set; }
    public IReadOnlyList<string> Problems { get; private set; } = [];
    public string Busy { get; private set; } = "";

    public string StateText => Busy.Length > 0 ? Busy : Status.Attention switch
    {
        Attention.OnHold => "On hold",
        Attention.Declined => "Declined",
        Attention.Approved => "Approved, ready to build",
        Attention.Failed => "Stopped: " + (Status.Note.Length > 0 ? Status.Note : "see Activity"),
        Attention.NeedsYou when Outdated => "Needs assessing again",
        Attention.NeedsYou when Status.Step == Step.Decide => "Needs your decision",
        Attention.NeedsYou => "Ready to assess",
        _ => "Working",
    };

    public IReadOnlyList<StepVm> Steps => Enum.GetValues<Step>().Select(s => new StepVm(
        s switch { Step.Review => "Second pass", _ => s.ToString() }, s < Status.Step ? "Done" : s == Status.Step ? "Now" : "Later")).ToList();
    public bool HasAssessment => Assessment is { Rows.Count: > 0 };
    public bool CanAssess => Busy.Length == 0 && Status.Step is Step.Map or Step.Review or Step.Decide;
    public string AssessLabel => HasAssessment ? "Assess again" : "Assess";
    /// <summary>An assessment from before the Foundry asked for something it now requires.</summary>
    public bool Outdated => Status.Step == Step.Decide && Problems.Count > 0;
    public bool CanDecide => Busy.Length == 0 && Status.Step >= Step.Decide && HasAssessment && Problems.Count == 0;
    public int Total => Assessment?.Rows.Count ?? 0;
    public int Unknown => Count(Patterns.Unknown);
    public int Blocked => Count("blocked");
    public int Standard => Total - Unknown - Blocked;
    public string Recommendation => Assessment == null ? "" : Assessment.Recommendation switch { "go" => "Go", "hold" => "Hold", "no" => "Don't do it", var r => r };
    public string Size => Assessment == null ? "" : Assessment.Size switch { "record-only" => "Record only", { Length: > 0 } s => char.ToUpper(s[0]) + s[1..], _ => "" };
    public string Risks => string.Join("\n", (Assessment?.Risks ?? []).Select(r => "•  " + r));
    public string Questions => string.Join("\n", (Assessment?.Questions ?? []).Select(r => "•  " + r));
    public string ProblemText => string.Join("\n", Problems.Take(8).Select(p => "•  " + p)) + (Problems.Count > 8 ? $"\n…and {Problems.Count - 8} more" : "");
    /// <summary>The rows shown. The list is kept until the table or the filter changes, so the grid keeps its
    /// place and its selected row while other things on the page are refreshed.</summary>
    public IReadOnlyList<RowVm> Rows => _rows ??= (Assessment?.Rows ?? []).Where(Shown).Select(r => new RowVm(r, row => ShowTests ? Tests.Row(row) : null)).OrderBy(r => r.Order).ToList();
    private IReadOnlyList<RowVm>? _rows;
    private string _selected = "";
    private RowDetailVm? _detail;
    /// <summary>The row whose texts and test links show under the table.</summary>
    public RowVm? SelectedRow
    {
        get => _selected.Length == 0 ? null : Rows.FirstOrDefault(r => r.Id == _selected);
        set { var id = value?.Id ?? ""; if (id == _selected) return; _selected = id; _detail = null; Raise(); Raise(nameof(Detail)); Raise(nameof(HasDetail)); }
    }
    public void SelectRow(string id) => SelectedRow = Rows.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    public RowDetailVm? Detail => _detail ??= SelectedRow is { } row ? new RowDetailVm(row.Row, Tests) : null;
    public bool HasDetail => SelectedRow != null;
    /// <summary>Builds the row list again, keeping the selected row when it is still shown.</summary>
    private void Rebuild()
    {
        var keep = _selected;
        (_rows, _detail) = (null, null);
        Refresh();
        // The grid clears its selection when its list is replaced; put it back.
        if (_selected != keep && Rows.Any(r => r.Id == keep)) { _selected = keep; Raise(nameof(SelectedRow)); Raise(nameof(Detail)); Raise(nameof(HasDetail)); }
    }

    /// <summary>The mod's in-game test suites and what the results history says of them. Read when the mod is
    /// loaded and when Refresh is pressed; never watched.</summary>
    public InGame Tests { get; private set; } = new(status.Id, status.Version, [], []);
    /// <summary>The file's mark when the table was read, so a save from the UI never goes over a file that changed since.</summary>
    public string? TableStamp { get; set; }
    public void SetTests(InGame tests)
    {
        Tests = tests;
        RowSaved();
    }
    /// <summary>After a row's suites were saved: its line, its pane and the counts are shown again.</summary>
    public void RowSaved()
    {
        _detail = null;
        foreach (var r in _rows ?? []) r.Refresh();
        foreach (var f in Features) f.Refresh();
        Refresh();
    }
    public bool HasSuites => Tests.Suites.Count > 0;
    public bool HasLinks => InGame.AnyLinked(Assessment?.Rows);
    /// <summary>Whether the Table tab's In game column shows. A mod with no suites and no links shows nothing.</summary>
    public bool ShowTests => HasSuites || HasLinks;
    public bool CanProposeTests => Busy.Length == 0 && HasAssessment && HasSuites;
    public string SuitesLine
    {
        get
        {
            var modules = Tests.Suites.Select(s => s.Module).Distinct().ToList();
            return !HasSuites ? "No in-game test module needs this mod, so there is no suite to link its rows to."
                : $"{(Tests.Suites.Count == 1 ? "1 in-game suite needs" : $"{Tests.Suites.Count} in-game suites need")} this mod ({string.Join(", ", modules)}). Select a row to link it.";
        }
    }
    /// <summary>The in-game count beside "built, by reading". Empty for a mod no row of which names a suite.</summary>
    public string ProgressTested
    {
        get
        {
            if (!HasLinks) return "";
            var mine = FeatureList.SelectMany(f => f.Rows).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (passed, total) = Tests.Count((Assessment?.Rows ?? []).Where(r => mine.Contains(r.Id)));
            return $"Passed in game: {passed} of {total} {(total == 1 ? "row" : "rows")}, on {(Tests.ModVersion.Length > 0 ? "this mod's version, " + Tests.ModVersion + "," : "no known version of the mod,")} and "
                + (Tests.Coop.Length > 0 ? $"Coop {Tests.Coop}, the newest Coop in the results history." : "no Coop version: the results history names none.");
        }
    }
    /// <summary>The Table tab's choices for which rows to show, by what our own module does about them.</summary>
    public static IReadOnlyList<string> OursFilters => Filters;
    private static readonly string[] Filters = ["All rows", "Built", "Partly built", "Nothing yet"];
    private string _oursFilter = Filters[0];
    public string OursFilter { get => _oursFilter; set { if (value == null || _oursFilter == value) return; _oursFilter = value; Raise(); Rebuild(); } }
    private bool Shown(MapRow row) => Array.IndexOf(Filters, _oursFilter) switch
    {
        1 => row.Ours == TableRows.Built,
        2 => row.Ours == TableRows.Partly,
        3 => row.Ours.Length == 0 && TableRows.NeedsWork(row),
        _ => true,
    };
    /// <summary>Where our own Coop module for this mod is read from. Setting it, even to none, records that the
    /// question was answered. A repository and a local folder are not kept together: the one set last is the one read.</summary>
    public void SetOurs(OursChoice choice)
    {
        if (OursChoice.Of(Status) with { Folder = "" } != choice with { Folder = "" }) (Status.OursRead, OursRemote) = (null, "");
        (Status.OursRepo, Status.OursBranch, Status.OursPath, Status.OursFolder, Status.OursAsked) = (choice.Repo, choice.Branch, choice.Path, choice.Folder, true);
        Changed?.Invoke(this);
        Refresh();
    }
    public bool HasOursRepo => Status.OursRepo.Length > 0;
    public bool HasOursFolder => !HasOursRepo && Status.OursFolder.Length > 0;
    public string OursFolderText => HasOursRepo ? $"{Status.OursRepo} on GitHub · {(Status.OursBranch.Length > 0 ? "branch " + Status.OursBranch : "its default branch")} · {(Status.OursPath.Length > 0 ? "folder " + Status.OursPath : "the whole repository")}"
        : HasOursFolder ? Status.OursFolder + "  (local, may be out of date)"
        : Status.OursAsked ? "None: we have no module of our own for this mod" : "Not set yet";
    /// <summary>The commit the last map or second pass read. Shown only for a repository.</summary>
    public string OursReadText => !HasOursRepo ? ""
        : Status.OursRead is { } read ? $"Last read at commit {Short(read.Commit)}, {read.At.ToLocalTime():d MMM yyyy, HH:mm}. It is fetched again before every Assess."
        : "Not read yet. It is fetched when you press Assess.";
    private static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;
    /// <summary>The commit the branch is at on GitHub, when the app last managed to ask. Empty: not known. Never saved.</summary>
    public string OursRemote { get; private set; } = "";
    public void SetOursRemote(string commit) { if (OursRemote == commit) return; OursRemote = commit; Refresh(); }
    public bool OursChanged => HasOursRepo && Status.OursRead is { } read && OursRemote.Length > 0 && OursRemote != read.Commit;
    public string OursChangedText => OursChanged ? $"Our module has changed since it was read: the branch is now at commit {Short(OursRemote)}. Assess again to read the new code." : "";
    /// <summary>True when any row says what our module does about it.</summary>
    public bool HasOurs => Assessment?.Rows.Any(r => r.Ours.Length > 0) ?? false;
    /// <summary>Whether the Summary line and the Table tab's column and filter show.</summary>
    public bool ShowOurs => HasOursRepo || HasOursFolder || HasOurs;
    public string OursSummary
    {
        get
        {
            var c = TableRows.CountOurs(Assessment?.Rows ?? []);
            return $"Our module, by reading: {c.Built} built, {c.Partly} partly, {c.Nothing} nothing, of {c.Total} {(c.Total == 1 ? "row that needs" : "rows that need")} work";
        }
    }
    public string GameTitle => $"This build doesn't match your game ({Status.CheckedGame})";
    public string GameText => string.Join("\n", Status.GameProblems.Take(6).Select(p => "•  " + p))
        + (Status.GameProblems.Count > 6 ? $"\n…and {Status.GameProblems.Count - 6} more" : "")
        + "\nIt may be an old download, so look for a newer version before you use Claude on it.";
    /// <summary>Background parts that no row accounts for, so nobody can say they were looked at.</summary>
    public IReadOnlyList<BackgroundPart> Unseen { get; private set; } = [];
    private int _parts;
    public bool HasUnseen => HasAssessment && Busy.Length == 0 && Unseen.Count > 0;
    public string Seen => _parts == 0 ? "Not listed" : $"{_parts - Unseen.Count} of {_parts}";
    public string UnseenTitle => Unseen.Count == 1 ? "1 background part isn't accounted for" : $"{Unseen.Count} background parts aren't accounted for";
    public string UnseenText => string.Join("\n", Unseen.Take(8).Select(p => $"•  {p.Kind}: {p.What} ({p.Where})")) + (Unseen.Count > 8 ? $"\n…and {Unseen.Count - 8} more" : "");
    public IReadOnlyList<AreaVm> Background => Areas.All.Select(a => new AreaVm(a.Name, Assessment?.Areas.GetValueOrDefault(a.Id) ?? "")).Where(a => a.Answer.Length > 0).ToList();
    /// <summary>The board text, as JSON the user may edit before copying it.</summary>
    public string BoardText { get; set; } = "";
    public bool CanWriteBoard => Busy.Length == 0 && HasAssessment && Problems.Count == 0 && Status.Step >= Step.Decide;
    public string BoardLabel => BoardText.Length > 0 ? "Write it again" : "Write board text";
    public bool HasBoardText => BoardText.Trim().Length > 0;
    /// <summary>The mod's Nexus or Workshop page: how the board knows which mod this is.</summary>
    public string Page { get => Status.Page; set { if (Status.Page == value.Trim()) return; Status.Page = value.Trim(); Changed?.Invoke(this); Raise(); } }
    public string Published => Status.PublishedAt is { } at ? $"Last published {at:d MMM, HH:mm}" : "Not published yet";
    /// <summary>Raised when the page or a feature's state or note is edited, so it can be saved.</summary>
    public event Action<ModVm>? Changed;
    public ObservableCollection<FeatureVm> Features { get; } = [];
    public bool HasFeatures => Features.Count > 0;
    public string ProgressTitle { get { var (working, total, _, _, _) = Feature.Progress(FeatureList); return $"{working} of {total} {(total == 1 ? "row" : "rows")}, {ImportancePercent}% by importance"; } }
    public string ProgressRest { get { var (_, _, rest, _, _) = Feature.Progress(FeatureList); return "working" + (rest.Length > 0 ? " · " + rest : ""); } }
    /// <summary>The bar follows importance, as the board's does. With no weights that is the share of rows.</summary>
    public double ProgressPercent { get { var (working, total) = Feature.Importance(FeatureList, Assessment?.Rows); return total == 0 ? 0 : 100.0 * working / total; } }
    private int ImportancePercent { get { var (working, total) = Feature.Importance(FeatureList, Assessment?.Rows); return Feature.Percent(working, total); } }
    /// <summary>What our own module has built, as read from its code. It stands beside the states above and changes
    /// none of them. Empty for a mod whose table has no such values.</summary>
    public string ProgressRead
    {
        get
        {
            if (!HasOurs) return "";
            var (_, total, _, built, partly) = Feature.Progress(FeatureList, Assessment);
            return $"Our module, by reading: {built} built, {partly} partly, of {total} rows. Reading is not a test: only you mark a feature Working.";
        }
    }
    public IReadOnlyList<Feature> FeatureList => Features.Select(f => f.Feature).ToList();
    public void LoadFeatures(IEnumerable<Feature> list)
    {
        Features.Clear();
        foreach (var f in list) Features.Add(new(f, () => { Changed?.Invoke(this); Raise(nameof(ProgressTitle)); Raise(nameof(ProgressRest)); Raise(nameof(ProgressPercent)); },
            () => HasOurs ? Assessment : null, () => Assessment?.Rows, () => HasLinks ? Tests : null));
        Refresh();
    }
    public string History => string.Join("\n", Status.Decisions.Select(d => $"{d.At:d MMM yyyy}  {d.What}"));

    /// <summary>What our own module does wrongly, from faults.json. Private: none of it goes to the board.</summary>
    public ObservableCollection<FaultVm> Faults { get; } = [];
    public FaultList FaultList { get; private set; } = new();
    /// <summary>Raised when a fault's state or note is edited, or one is added, so the list can be saved.</summary>
    public event Action<ModVm>? FaultsChanged;
    /// <summary>Why faults.json could not be read. While it is set nothing is shown, added or saved, so the file
    /// stays as it is for someone to mend.</summary>
    public string FaultsProblem { get; private set; } = "";
    /// <summary>What the last second pass did to the list, until the app is closed.</summary>
    public string FaultsNote { get; private set; } = "";
    public bool HasFaults => Faults.Count > 0;
    public bool NoFaults => Faults.Count == 0 && FaultsProblem.Length == 0;
    public bool CanAddFault => FaultsProblem.Length == 0;
    public int OpenFaults => ModderLords.Foundry.Faults.OpenCount(FaultList.Faults);
    /// <summary>For the mods list. Empty when no fault is open, so nothing shows.</summary>
    public string OpenFaultsText => OpenFaults switch { 0 => "", 1 => "1 open fault", var n => $"{n} open faults" };
    public string FaultsSummary => Faults.Count == 0 ? "" : $"{(Faults.Count == 1 ? "1 fault" : $"{Faults.Count} faults")}, {OpenFaults} still open (open or confirmed)";
    public void LoadFaults(FaultList list, string note = "")
    {
        (FaultList, FaultsProblem, FaultsNote) = (list, "", note);
        Faults.Clear();
        foreach (var f in list.Faults) Faults.Add(new(f, () => { FaultsChanged?.Invoke(this); Refresh(); }));
        Refresh();
    }
    public void FailFaults(string why, string note = "")
    {
        (FaultList, FaultsProblem, FaultsNote) = (new(), "The faults file could not be read, so no faults are shown and none can be added. Mend or delete the file, then start the Foundry again. " + why, note);
        Faults.Clear();
        Refresh();
    }
    private string _newWhat = "", _newWhere = "", _newFile = "", _newTest = "";
    public string NewFaultWhat { get => _newWhat; set => Set(ref _newWhat, value ?? ""); }
    public string NewFaultWhere { get => _newWhere; set => Set(ref _newWhere, value ?? ""); }
    public string NewFaultFile { get => _newFile; set => Set(ref _newFile, value ?? ""); }
    public string NewFaultTest { get => _newTest; set => Set(ref _newTest, value ?? ""); }
    /// <summary>Adds a fault seen in a game, as open. It needs only its "what".</summary>
    public Command AddFault => new(() =>
    {
        if (!CanAddFault || NewFaultWhat.Trim().Length == 0) return;
        var fault = ModderLords.Foundry.Faults.Add(FaultList, NewFaultWhat, NewFaultWhere, NewFaultFile, NewFaultTest);
        Faults.Add(new(fault, () => { FaultsChanged?.Invoke(this); Refresh(); }));
        (_newWhat, _newWhere, _newFile, _newTest) = ("", "", "", "");
        FaultsChanged?.Invoke(this);
        Refresh();
    });

    /// <summary>What each request for this mod used, from usage.json, oldest first.</summary>
    public IReadOnlyList<UsageVm> Usage { get; private set; } = [];
    /// <summary>The quiet line under the heading: that there is nothing yet, or why the file could not be shown.</summary>
    public string UsageNote { get; private set; } = "No usage recorded yet";
    /// <summary>The mod's tokens. Two sums when it has both kinds of entry, since they are not the same measure.</summary>
    public string UsageTotal { get; private set; } = "";
    public void LoadUsage(IReadOnlyList<UsageEntry> entries)
    {
        Usage = entries.Select(e => new UsageVm(e)).ToList();
        var (counted, c, reported, r) = UsageLog.Totals(entries);
        UsageTotal = string.Join("\n", new[]
        {
            c > 0 ? $"Counted from transcripts: {UsageLog.Short(counted)} tokens over {(c == 1 ? "1 request" : $"{c} requests")}" : "",
            r > 0 ? $"Older, as the chats reported: {UsageLog.Short(reported)} tokens over {(r == 1 ? "1 request" : $"{r} requests")}" : "",
        }.Where(l => l.Length > 0));
        UsageNote = entries.Count == 0 ? "No usage recorded yet" : "";
        Refresh();
    }
    public void FailUsage(string why)
    {
        (Usage, UsageTotal, UsageNote) = ([], "", "The usage file could not be read, so nothing is shown and nothing is added to it. " + why);
        Refresh();
    }

    /// <summary>The mod's source files, counted by the app, largest first.</summary>
    private IReadOnlyList<SourceFile> _source = [];
    public void SetSource(IReadOnlyList<SourceFile> files) { _source = files; Refresh(); }
    private List<ReadEntry>? Read => Assessment?.Reading;
    /// <summary>"Of 30 files: 12 read, 5 searched, 3 not opened, 10 not reported".</summary>
    public string ReadingLine => Reading.Line(Reading.Count(_source, Read));
    /// <summary>Quiet lines under the count: that nothing was reported, and entries that name no file.</summary>
    public string ReadingNote
    {
        get
        {
            if (_source.Count == 0) return "";
            var missing = Reading.Count(_source, Read).Missing;
            return string.Join("\n", new[]
            {
                Read is not { Count: > 0 } ? "This table was made before the chat was asked what it read, so every file is not reported. Assess again to have it say." : "",
                missing == 1 ? "1 entry names a file that is not there." : missing > 1 ? $"{missing} entries name files that are not there." : "",
            }.Where(l => l.Length > 0));
        }
    }
    /// <summary>The largest files not yet reported as read: where a gap is most likely to matter.</summary>
    public IReadOnlyList<string> ReadingLargest => Reading.LargestUnread(_source, Read).Select(f => $"{f.Path}  ·  {Reading.Kb(f.Size)}  ·  {Reading.HowText(f.How)}").ToList();
    public bool HasReadingLargest => ReadingLargest.Count > 0;

    /// <summary>How the app cut this mod's source into parts, from parts.json. Null for a mod at or under the threshold.</summary>
    public PartsFile? Cut { get; private set; }
    /// <summary>The lines of the running request's progress file. Empty when nothing is running for this mod.</summary>
    private IReadOnlyList<string> _progress = [];
    public void SetParts(PartsFile? cut) { Cut = cut is { Parts.Count: > 0 } ? cut : null; Refresh(); }
    public void SetProgress(IReadOnlyList<string> lines)
    {
        if (lines.Count == _progress.Count && (lines.Count == 0 || lines[^1] == _progress[^1])) return;
        _progress = lines;
        if (HasParts) Refresh();
    }
    public bool HasParts => Cut != null;
    /// <summary>Above the tabs, for a mod with no table yet: its first map is the one that runs in parts.</summary>
    public bool ShowPartsAbove => HasParts && !HasAssessment;
    /// <summary>On the Summary tab: at the top while Claude works on the mod, so each part's state can be watched, and
    /// under "What was read" otherwise.</summary>
    public bool ShowPartsFirst => HasParts && Busy.Length > 0;
    public bool ShowPartsBelow => HasParts && Busy.Length == 0;
    /// <summary>"267,737 lines in 14 parts".</summary>
    public string PartsLine => Cut is { } cut ? Parts.Line(cut) : "";
    public string PartsNote => Cut is not { } cut ? "" : $"Over {Parts.Number(Parts.Threshold)} lines, so the app cut the source into parts near {Parts.Number(cut.Target)} lines, by namespace, folder and file name. A map gives one helper each part."
        + (cut.Shared.Count > 0 ? $" {(cut.Shared.Count == 1 ? "1 background part is" : $"{cut.Shared.Count} background parts are")} in no part's files and stay with the chat that merges." : "");
    /// <summary>Each part, with what the running request last said of it.</summary>
    public IReadOnlyList<PartVm> PartRows
    {
        get
        {
            if (Cut is not { } cut) return [];
            var states = Parts.States(_progress, cut.Parts);
            var any = states.Any(s => s.State.Length > 0);
            return states.Select(s => new PartVm($"{s.Number}", s.Part.Name,
                $"{Parts.Number(s.Part.Lines)} lines  ·  {s.Part.Files.Count} {(s.Part.Files.Count == 1 ? "file" : "files")}", any ? s.State.Length > 0 ? s.State : "not started" : "", s.State.Length > 0)).ToList();
        }
    }

    /// <summary>What the last new version changed, from changed.json. Null for a mod that never had one taken in.</summary>
    public VersionChange? Changes { get; private set; }
    /// <summary>What each update request did to the table, from update-log.json, newest first.</summary>
    public IReadOnlyList<UpdateLogEntry> UpdateLog { get; private set; } = [];
    /// <summary>Why changed.json or update-log.json could not be read. Nothing is offered while it is set.</summary>
    public string VersionsProblem { get; private set; } = "";
    public void SetVersions(VersionChange? changes, IReadOnlyList<UpdateLogEntry> log, string problem = "")
    {
        (Changes, UpdateLog, VersionsProblem) = (changes, log, problem);
        Refresh();
    }
    public bool ShowVersions => Changes != null || UpdateLog.Count > 0 || VersionsProblem.Length > 0;
    /// <summary>"v1.5.10 was taken in on 28 Dec 2026. The files of v1.5.9 are kept in previous."</summary>
    public string VersionLine => Changes is not { } c ? "" : $"{(c.To.Length > 0 ? c.To : "A new version")} was taken in on {c.At.ToLocalTime():d MMM yyyy}."
        + (Status.PreviousVersion.Length > 0 ? $" The files of {Status.PreviousVersion} are kept in the mod's previous folder." : "");
    /// <summary>"Of 1221 source files: 40 changed, 6 added, 2 removed. Of 310 other files: …"</summary>
    public string VersionCounts => Changes?.Counts() ?? "";
    /// <summary>What the table needs now, and what taking the version in did to it.</summary>
    public string VersionNote
    {
        get
        {
            if (Changes is not { } c) return "";
            var (gone, added) = (c.Background.Dropped.Count, c.Background.Added.Count);
            return string.Join("\n", new[]
            {
                !c.Any ? "Nothing changed in its source or its other files, so the table needs no update."
                    : !HasAssessment ? "" : c.TableUpdated ? "The table has been updated for this version."
                    : $"The table still describes {(c.From.Length > 0 ? c.From : "the version before")}. Update the table has Claude read only the changed and added files. {AssessLabel} maps the whole mod afresh.",
                gone + added > 0 ? $"Background parts: {gone} gone and taken off the rows that covered them, {added} new. The ids in the table were rewritten to the new list's." : "",
                c.ReadingDropped > 0 ? $"What was read: {(c.ReadingDropped == 1 ? "1 entry" : $"{c.ReadingDropped} entries")} for changed or removed files {(c.ReadingDropped == 1 ? "was" : "were")} taken off, since the new text has not been read." : "",
            }.Where(l => l.Length > 0));
        }
    }
    /// <summary>Whether the Update the table button shows: the table still describes the version before.</summary>
    public bool CanUpdate => HasAssessment && VersionsProblem.Length == 0 && Changes is { Pending: true };
    public string LastUpdate => UpdateLog.Count > 0 ? UpdateLog[0].Text() : "";
    public string LastUpdateSummary => UpdateLog.Count > 0 ? UpdateLog[0].Summary : "";
    /// <summary>Earlier updates, one line each.</summary>
    public IReadOnlyList<string> OlderUpdates => UpdateLog.Skip(1).Select(e => $"{e.At.ToLocalTime():d MMM yyyy}: {e.Text()}").ToList();
    public bool HasOlderUpdates => UpdateLog.Count > 1;

    private int Count(string pattern) => Assessment?.Rows.Count(r => r.Pattern == pattern) ?? 0;
    public void SetBusy(string text) { if (Busy == text) return; Busy = text; Refresh(); }
    public void Load(Assessment? assessment, IReadOnlyList<BackgroundPart> parts)
    {
        _parts = parts.Count;
        Unseen = assessment == null ? [] : Checklist.Unaccounted(parts, assessment);
        Assessment = assessment;
        Problems = assessment == null ? [] : AssessmentCheck.Problems(assessment);
        foreach (var f in Features) f.Refresh();
        Rebuild();
    }
    public void Refresh() => Raise("");
}

public sealed record AreaVm(string Name, string Answer);

/// <summary>One line of the Parts block. <paramref name="State"/> is empty unless a running request has named a part.</summary>
public sealed record PartVm(string Number, string Name, string Size, string State, bool Named);

/// <summary>One feature on the Status tab. The state and the note are the user's to set.</summary>
public sealed class FeatureVm(Feature feature, Action changed, Func<Assessment?> read, Func<IReadOnlyList<MapRow>?> rows, Func<InGame?> tests) : Observable
{
    public Feature Feature { get; } = feature;
    public static IReadOnlyList<string> StateNames { get; } = Feature.States.Select(Feature.Name).ToList();
    public string Label => Feature.Label;
    /// <summary>The row count and, for a mod whose table says what our module does, how much of it reads as built.</summary>
    public string Detail => (Feature.Rows.Count == 1 ? "1 row" : $"{Feature.Rows.Count} rows")
        + (Feature.Count(rows()) is var count && count != Feature.Rows.Count ? $" · counts as {count} by importance" : "")
        + (read() is { } a ? $" · by reading: {Feature.Read(a).Text}" : "")
        + (tests() is { } t && Feature.Tested(rows(), t) is var (passed, total) ? $" · {passed} of {total} {(total == 1 ? "row" : "rows")} passed in game" : "");
    /// <summary>True when every row of the feature that needs work passed in game and it is not Working yet.</summary>
    public bool OfferWorking => tests() is { } t && Feature.OfferWorking(rows(), t);
    /// <summary>Sets the state to Working, exactly as the list beside it does. Nothing is published.</summary>
    public Command MarkWorking => new(() => { if (OfferWorking) State = Feature.Name(Feature.Working); });
    public void Refresh() => Raise("");
    public string State
    {
        get => Feature.Name(Feature.State);
        set { var state = Feature.States.FirstOrDefault(s => Feature.Name(s) == value); if (state == null || state == Feature.State) return; Feature.State = state; Raise(); Raise(nameof(Look)); Raise(nameof(OfferWorking)); changed(); }
    }
    public string Look => Feature.State;
    public string Note { get => Feature.Note; set { if (Feature.Note == value) return; Feature.Note = value; Raise(); changed(); } }
}

/// <summary>One fault on the Faults tab. The state and the note are the user's to set.</summary>
public sealed class FaultVm(Fault fault, Action changed) : Observable
{
    public Fault Fault { get; } = fault;
    public static IReadOnlyList<string> StateNames { get; } = ModderLords.Foundry.Faults.States.Select(Name).ToList();
    private static string Name(string state) => state.Length == 0 ? "" : char.ToUpperInvariant(state[0]) + state[1..];
    public string Id => Fault.Id;
    public string What => Fault.What;
    public string Where => Fault.Where.Length > 0 ? Fault.Where : "not given";
    public string File => Fault.File.Length > 0 ? Fault.File : "not given";
    public string HowFound => Fault.HowFound switch { ModderLords.Foundry.Faults.Read => "By reading the code", ModderLords.Foundry.Faults.SeenInGame => "Seen in game", var other => other };
    public string Test => Fault.Test.Length > 0 ? Fault.Test : "none given";
    public string Label => $"State of {Fault.Id}";
    public string State
    {
        get => Name(Fault.State);
        set { var state = ModderLords.Foundry.Faults.States.FirstOrDefault(s => Name(s) == value); if (state == null || state == Fault.State) return; Fault.State = state; Raise(); Raise(nameof(Look)); changed(); }
    }
    /// <summary>The state as the file holds it, for the colour.</summary>
    public string Look => Fault.State;
    public string Note { get => Fault.Note; set { value ??= ""; if (Fault.Note == value) return; Fault.Note = value; Raise(); changed(); } }
}

/// <summary>One entry of the Summary tab's AI usage list.</summary>
public sealed class UsageVm(UsageEntry entry)
{
    public string Head => (entry.Day.Length > 0 ? entry.Day + " · " : "") + UsageLog.KindName(entry.Kind);
    public string Amount => UsageLog.Amount(entry);
    /// <summary>Set only for an entry the chat wrote from the account's meter.</summary>
    public string Label => entry.Meter ? UsageLog.MeterLabel : "";
    public string Note => entry.Note?.Trim() ?? "";
}

/// <summary>One line of the Requested online tab.</summary>
public sealed class AskedVm(Asked asked, ModVm? mod)
{
    public Asked Asked { get; } = asked;
    public ModVm? Mod { get; } = mod;
    public string Name => Asked.Name;
    public string Detail => $"{Board.Site(Asked.Link)} · asked {(Asked.Count == 1 ? "once" : $"{Asked.Count} times")} · {(Asked.OnBoardForm && Asked.InApp ? "board and app" : Asked.InApp ? "app" : "board")}"
        + (Asked.BoardStatus.Length > 0 ? $" · on the board ({Asked.BoardStatus.Replace('_', ' ')})" : "");
    /// <summary>A Workshop or GitHub link goes straight into intake; anything else has to be downloaded by hand first.</summary>
    public bool CanAdd => Board.Site(Asked.Link) is "Workshop" or "GitHub";
    public string State => Mod != null ? "In Foundry" : Asked.Link.Length == 0 ? "No link" : CanAdd ? "New" : "Needs the download";
    public string Look => Mod != null ? "working" : CanAdd ? "not_started" : "off";
    public string Action => Mod != null ? "Open" : CanAdd ? "Add" : Asked.Link.Length > 0 ? "Open page" : "";
}

/// <summary>One suite in a row's picker: ticked when the row is linked to it.</summary>
public sealed class SuitePickVm(string name, string label, string description, string result, bool on) : Observable
{
    /// <summary>What goes into the row's suites: module/suite, or the name as written for one that is no suite now.</summary>
    public string Name { get; } = name;
    public string Label { get; } = label;
    public string Description { get; } = description;
    /// <summary>The suite's latest result and its date, from the results history.</summary>
    public string Result { get; } = result;
    private bool _on = on;
    public bool On { get => _on; set => Set(ref _on, value); }
}

public sealed record SuiteGroupVm(string Title, IReadOnlyList<SuitePickVm> Suites);

/// <summary>The pane under the table for the selected row: its texts, and the in-game suites it is linked to.</summary>
public sealed class RowDetailVm
{
    public MapRow Row { get; }
    public RowDetailVm(MapRow row, InGame tests)
    {
        Row = row;
        var result = tests.Row(row);
        InGameText = result.Text;
        var linked = result.Suites.Where(s => s.Name != null).Select(s => s.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A linked name that is no suite of this mod now stays listed, ticked, until the maintainer unticks it.
        Gone = result.Suites.Where(s => s.Name == null).Select(s => new SuitePickVm(s.Written, s.Written, "", s.Text, true)).ToList();
        Groups = tests.Suites.GroupBy(s => s.Module).Select(g => new SuiteGroupVm($"{g.First().ModuleTitle} ({g.Key})",
            g.OrderByDescending(s => linked.Contains(s.Name)).Select(s => new SuitePickVm(s.Name, s.Suite, s.Description, tests.Suite(s.Name).Text, linked.Contains(s.Name))).ToList())).ToList();
    }
    public string Id => Row.Id;
    public string What => Row.What;
    public string Where => Row.Where;
    public string Pattern => Patterns.Find(Row.Pattern)?.Name ?? Row.Pattern;
    public string State => Row.State;
    public string Fix => Row.Fix;
    public string Test => Row.Test;
    public string Ours => Row.Ours.Length == 0 ? "" : (Row.Ours == TableRows.Built ? "Built" : "Partly built") + (string.IsNullOrWhiteSpace(Row.OursNote) ? "" : ": " + Row.OursNote);
    public string InGameText { get; }
    public IReadOnlyList<SuitePickVm> Gone { get; }
    public bool HasGone => Gone.Count > 0;
    public IReadOnlyList<SuiteGroupVm> Groups { get; }
    public bool NoGroups => Groups.Count == 0;
    /// <summary>The ticked names, as they are saved.</summary>
    public List<string> Chosen => [.. Groups.SelectMany(g => g.Suites).Concat(Gone).Where(s => s.On).Select(s => s.Name)];
}

public sealed class RowVm(MapRow row, Func<MapRow, RowResult?> test) : Observable
{
    public MapRow Row => row;
    /// <summary>"Passed", "Failed", "Not run"… Empty for a mod that shows nothing about in-game tests.</summary>
    public string InGame => test(row)?.Short ?? "";
    /// <summary>The reason, as the tip. Null when there is none, so no empty tip shows.</summary>
    public string? InGameWhy => test(row)?.Text;
    public void Refresh() => Raise("");
    public string Id => row.Id;
    public string What => row.What;
    public string Pattern => Patterns.Find(row.Pattern)?.Name ?? row.Pattern;
    public string Where => row.Where;
    public string Fix => row.Fix;
    public string Test => row.Test;
    public string FoundBy => row.FromReview ? "Second pass" : "First pass";
    public string Ours => row.Ours switch { TableRows.Built => "Built", TableRows.Partly => "Partly", _ => "" };
    /// <summary>Null when there is none, so no empty tip shows.</summary>
    public string? OursNote => string.IsNullOrWhiteSpace(row.OursNote) ? null : row.OursNote;
    public int Order => row.Pattern switch { Patterns.Unknown => 0, "blocked" => 1, "safe" => 3, _ => 2 };
}

public sealed class ShippedVm(ShippedMod mod, string version, string? folder) : Observable
{
    public ShippedMod Mod { get; } = mod;
    public string? Folder { get; } = folder;
    public string Name { get; } = mod.Name;
    public string Version { get; } = folder == null ? "Not installed here" : version;
    public string Tested => Mod.TestedCoop.Length == 0 ? "Not recorded" : $"{Mod.TestedCoop}, {Mod.TestedAt:d MMM}";
    public IReadOnlyList<SupportChoice> Levels => SupportChoice.All;
    public SupportLevel Support { get => Mod.Support; set { if (Mod.Support == value) return; Mod.Support = value; Raise(); SupportChanged?.Invoke(); } }
    public event Action? SupportChanged;
    public string Coop { get; private set; } = folder == null ? "" : "Not checked";
    public string Game { get; private set; } = folder == null ? "" : "Not checked";
    public string CoopLook { get; private set; } = "";
    public string GameLook { get; private set; } = "";
    public UpdateCheck? Result { get; private set; }
    public string Headline { get; private set; } = "Press a check button to see what changed for this mod.";
    public IReadOnlyList<ChangeVm> Changes => Result == null ? [] : Result.Missing.OrderBy(m => m.Dependency.Kind).Concat(Result.Changed).Select(c => new ChangeVm(c)).ToList();

    public void Show(string product, UpdateCheck check, string from, string to)
    {
        Result = check;
        var (text, look) = check.WillBreak ? ("Something is missing", "Bad")
            : check.Missing.Any() ? ("A name is missing", "Warn")
            : check.Changed.Any() ? ($"{check.Changed.Count()} changed", "Warn") : ("Nothing it uses changed", "Good");
        if (product == Installs.Coop) { Coop = text; CoopLook = look; } else { Game = text; GameLook = look; }
        Headline = $"{Name}, {from} to {to}: {check.Items.Count} things checked, {check.Missing.Count()} missing, {check.Changed.Count()} changed."
            + (check.Unresolved > 0 ? $" {check.Unresolved} could not be found in either version." : "");
        Raise("");
    }
    public void Fail(string product, string why) { if (product == Installs.Coop) { Coop = why; CoopLook = "Bad"; } else { Game = why; GameLook = "Bad"; } Raise(""); }
    public void Refresh() => Raise("");
}

public sealed record SupportChoice(SupportLevel Value, string Name)
{
    public static readonly IReadOnlyList<SupportChoice> All =
        [new(SupportLevel.Supported, "Supported"), new(SupportLevel.BestEffort, "Best effort"), new(SupportLevel.Retired, "Retired")];
}

public sealed class ChangeVm(DependencyChange change)
{
    public string Change => change.Change == ModderLords.Foundry.Change.Missing ? "Missing" : "Changed";
    public string Look => change.Change == ModderLords.Foundry.Change.Missing ? change.Dependency.Kind == UseKind.Called ? "Bad" : "Warn" : "";
    public string What => change.Dependency.Display;
    public string Use => change.Dependency.Kind == UseKind.Called ? "Called directly" : "Found by name";
    public string Means => (change.Change, change.Dependency.Kind) switch
    {
        (ModderLords.Foundry.Change.Missing, UseKind.Called) => "Will fail when the mod reaches it",
        (ModderLords.Foundry.Change.Missing, _) => "Fails, unless the mod tries another name",
        _ => "Still there, but works differently inside",
    };
}

public sealed class JobVm(JobRecord job) : Observable
{
    public JobRecord Job { get; } = job;
    public string Mod => Job.Mod;
    public string What => Job.What;
    public string Started => Job.StartedAt.ToString("d MMM, HH:mm");
    public string Took => Job.EndedAt is { } end ? (end - Job.StartedAt) switch { { TotalMinutes: < 1 } t => $"{t.TotalSeconds:0} s", var t => $"{t.TotalMinutes:0} min" } : "";
    public string Outcome => Job.Outcome;
    public string Detail => Job.Detail;
    public bool IsRunning => Job.EndedAt == null;
    public void Refresh() => Raise("");
}

public sealed class MainViewModel : Observable
{
    private readonly FoundryStore _store;
    private readonly Installs _installs;
    private readonly Requests _requests;
    private readonly Intake _intake;
    private readonly FoundrySettings _settings;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    public ObservableCollection<Card> Cards { get; } = [];
    public ObservableCollection<ModVm> Mods { get; } = [];
    public ObservableCollection<ShippedVm> Shipped { get; } = [];
    public ObservableCollection<JobVm> Jobs { get; } = [];
    public IReadOnlyList<ProductVersion> CoopVersions { get; private set; } = [];
    public IReadOnlyList<Pattern> AllPatterns => Patterns.All;
    /// <summary>The New mods tab's place in the window. Maintenance follows it.</summary>
    public const int ModsTab = 2;
    public ObservableCollection<AskedVm> AskedMods { get; } = [];
    private string _askedNote = "Not checked yet";
    public string AskedNote { get => _askedNote; set => Set(ref _askedNote, value); }
    private int _modTab;
    /// <summary>Which of a mod's own tabs is open: Summary, Status, Table, Board text, Faults.</summary>
    public int ModTab { get => _modTab; set => Set(ref _modTab, value); }
    private readonly Board _board = new(new HttpClient());
    private bool _asking, _publishing;
    /// <summary>Asks whether we have a Coop module of our own for the named mod. It returns where its source is (a
    /// repository, a local folder, or neither for none), or null when the question was not answered. The window sets
    /// it; left unset, as it is when the app only saves pictures of itself, nothing is ever asked.</summary>
    public Func<string, OursChoice?>? AskOurs { get; set; }
    /// <summary>Whether the app may ask GitHub if our module's branch has moved on. Off, as it is when the app only
    /// saves pictures of itself, nothing is asked.</summary>
    public bool WatchOurs { get; set; }
    private readonly OursCopy _ours;
    private readonly Dictionary<ModVm, DateTime> _oursChecked = [];
    /// <summary>The in-game results history, as last read. It is read when the app starts, when a mod is added and
    /// when Refresh is pressed; never watched.</summary>
    private IReadOnlyList<TestHistoryEntry> _history = [];
    private string _historyLine = "";
    /// <summary>Where the results are read from, how many there are, and which Coop version counts as current.</summary>
    public string HistoryLine { get => _historyLine; private set => Set(ref _historyLine, value); }
    /// <summary>True when the folder is the Foundry's own setting, so there is something to set back.</summary>
    public bool HistorySet => _settings.TestHistoryDir.Length > 0;

    private ProductVersion? _from, _to;
    public ProductVersion? From { get => _from; set => Set(ref _from, value); }
    public ProductVersion? To { get => _to; set => Set(ref _to, value); }
    private ModVm? _mod;
    public ModVm? Mod { get => _mod; set { if (Set(ref _mod, value)) _ = CheckOursAsync(value); } }
    private ShippedVm? _shippedMod;
    public ShippedVm? ShippedMod { get => _shippedMod; set => Set(ref _shippedMod, value); }
    private string _input = "", _status = "Ready", _rules;
    public string Input { get => _input; set => Set(ref _input, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Rules { get => _rules; set { if (Set(ref _rules, value)) RulesSaved = false; } }
    private bool _rulesSaved = true, _checking, _adding;
    public bool RulesSaved { get => _rulesSaved; set => Set(ref _rulesSaved, value); }
    public bool Dark { get; private set; }
    private string _claude = "Claude: not connected";
    public string Claude { get => _claude; set => Set(ref _claude, value); }
    private bool _connected;
    public bool Connected { get => _connected; set => Set(ref _connected, value); }
    private int _tab;
    public int Tab { get => _tab; set => Set(ref _tab, value); }
    public string AskedHeader => AskedMods.Count == 0 ? "Requested online" : $"Requested online ({AskedMods.Count(a => a.Mod == null)} new)";
    public string NeedsYouHeader => Cards.Count == 0 ? "Needs you" : $"Needs you ({Cards.Count})";
    public string FolderText => _store.Root;

    public Command Add { get; }
    public Command Assess { get; }
    public Command Go { get; }
    public Command Hold { get; }
    public Command Decline { get; }
    public Command Remove { get; }
    public Command OpenModFolder { get; }
    public Command OpenFolder { get; }
    public Command Connect { get; }
    public Command CopyConnect { get; }
    public Command CheckCoop { get; }
    public Command CheckGame { get; }
    public Command RecheckOne { get; }
    public Command MarkTested { get; }
    public Command SaveRules { get; }
    public Command CancelJob { get; }
    public Command WriteBoard { get; }
    public Command FillRows { get; }
    public Command CopyBoard { get; }
    public Command PublishBoard { get; }
    public Command PublishStatus { get; }
    public Command RefreshAsked { get; }
    public Command UseAsked { get; }
    public Command RefreshHistory { get; }
    public Command ProposeTests { get; }
    public Command SaveSuites { get; }
    public Command UpdateTable { get; }

    public MainViewModel(FoundryStore store)
    {
        _store = store;
        _installs = new(store);
        _requests = new(store);
        _intake = new(store, _installs);
        // The tests of the app itself point this at a folder of bare repositories, so nothing is fetched from GitHub.
        _ours = new(store, Environment.GetEnvironmentVariable("MODDERLORDS_OURS_REMOTE") is { Length: > 0 } remote ? remote : null);
        _settings = store.LoadSettings();
        Dark = _settings.Dark;
        _rules = store.LoadRules();
        if (!File.Exists(store.RulesPath)) store.SaveRules(_rules);
        _requests.Prepare();

        Add = new(async () => await AddAsync());
        Assess = new(p => { if ((p as ModVm ?? Mod) is { } m) { AskAboutOurs(m); _ = RequestAsync(m, RequestKind.Map); } });
        Go = new(() => Decide("Go ahead", Attention.Approved));
        Hold = new(() => Decide("Hold", Attention.OnHold));
        Decline = new(() => Decide("Decline", Attention.Declined));
        Remove = new(RemoveMod);
        OpenModFolder = new(() => { if (Mod != null) Open(_store.ModDir(Mod.Status.Id)); });
        OpenFolder = new(() => Open(_store.Root));
        WriteBoard = new(() => { if (Mod is { CanWriteBoard: true } m) _ = RequestAsync(m, RequestKind.Board); });
        FillRows = new(() => { if (Mod is { CanWriteBoard: true } m) _ = RequestAsync(m, RequestKind.Fill); });
        ProposeTests = new(() => { if (Mod is { CanProposeTests: true } m) _ = RequestAsync(m, RequestKind.Tests); });
        RefreshHistory = new(() => { ReadHistory(); Status = "Read the in-game results again."; });
        SaveSuites = new(SaveRowSuites);
        UpdateTable = new(() =>
        {
            if (Mod is not { CanUpdate: true } m) return;
            if (m.Busy.Length > 0) { Status = $"{m.Title}: wait until Claude has finished with it, then update the table."; return; }
            _ = RequestAsync(m, RequestKind.Update);
        });
        CopyBoard = new(CopyBoardText);
        PublishBoard = new(async () => await PublishAsync(text: true));
        PublishStatus = new(async () => await PublishAsync(text: false));
        RefreshAsked = new(async () => await RefreshAskedAsync());
        UseAsked = new(async p => { if (p is AskedVm a) await UseAskedAsync(a); });
        Connect = new(() => Open(_requests.ConnectLink));
        CopyConnect = new(() => { Clipboard.SetText(_requests.ConnectMessage); Status = "Copied. Paste it into any Claude Code chat on this PC."; });
        CheckCoop = new(async () => await CheckAllAsync(Installs.Coop));
        CheckGame = new(async () => await CheckAllAsync(Installs.Game));
        RecheckOne = new(async () => { if (ShippedMod != null) await CheckAllAsync(Installs.Coop, ShippedMod); });
        MarkTested = new(MarkAsTested);
        SaveRules = new(() => { _store.SaveRules(Rules); RulesSaved = true; Status = "House rules saved"; });
        CancelJob = new(p => { if (p is JobVm j) Cancel(j); });
        LoadHistory();
        Reload();
    }

    public void Start()
    {
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
        _ = RefreshAskedAsync();
        _ = CheckAllOursAsync();
    }

    private async Task CheckAllOursAsync() { foreach (var mod in Mods.ToList()) await CheckOursAsync(mod); }

    /// <summary>Asks GitHub, in the background, which commit our module's branch is at, so the Summary tab can say it
    /// has moved on since it was read. At most once every five minutes for a mod. A failure says nothing: the next
    /// Assess fetches, and that is where a problem is reported.</summary>
    private async Task CheckOursAsync(ModVm? mod)
    {
        if (!WatchOurs || mod is not { HasOursRepo: true, Status.OursRead: not null }) return;
        if (_oursChecked.TryGetValue(mod, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(5)) return;
        _oursChecked[mod] = DateTime.UtcNow;
        var asked = OursChoice.Of(mod.Status);
        try
        {
            var commit = await Task.Run(() => _ours.RemoteHeadAsync(mod.Status));
            if (asked == OursChoice.Of(mod.Status)) mod.SetOursRemote(commit);   // not when it was set to something else meanwhile
        }
        catch (OursCopyException) { }
    }

    private void Reload()
    {
        foreach (var m in _store.LoadMods()) Mods.Add(LoadMod(m));
        Mod = Mods.FirstOrDefault();
        var shipped = _store.LoadShipped();
        foreach (var m in shipped)
        {
            var folder = _installs.ModuleFolder(m);
            var module = folder == null ? null : Installs.Module(folder);
            if (m.Name == m.Id && module != null) m.Name = module.Info.Name;
            var vm = new ShippedVm(m, module?.Version ?? "", folder);
            vm.SupportChanged += () => _store.Save(shipped);
            Shipped.Add(vm);
        }
        ShippedMod = Shipped.FirstOrDefault(s => s.Folder != null);
        foreach (var j in _store.LoadJobs()) Jobs.Add(new(j));
        CoopVersions = _installs.Versions(Installs.Coop);
        To = CoopVersions.LastOrDefault();
        From = CoopVersions.Count > 1 ? CoopVersions[^2] : To;
        BuildCards();
    }

    /// <summary>Reads the results history from its folder, and says where that is and what it holds.</summary>
    private void LoadHistory()
    {
        var folder = InGame.Folder(_settings.TestHistoryDir);
        var path = Path.Combine(folder, TestHistory.FileName);
        _history = TestHistory.Read(folder);
        var coop = InGame.CurrentCoop(_history);
        HistoryLine = $"In-game results are read from {path}"
            + (InGame.FromEnvironment() != null ? $" (set by {TestHistory.FolderVariable})" : _settings.TestHistoryDir.Length == 0 ? " (the default folder)" : "")
            + (!File.Exists(path) ? ": there is no such file yet." : $": {(_history.Count == 1 ? "1 result" : $"{_history.Count} results")}, read at {DateTime.Now:HH:mm}.")
            + (coop.Length > 0 ? $" The current Coop version is taken to be {coop}, the newest one in it." : "");
        Raise(nameof(HistorySet));
    }

    /// <summary>Reads the history again and shows every mod against it.</summary>
    private void ReadHistory()
    {
        LoadHistory();
        foreach (var mod in Mods) mod.SetTests(InGame.For(mod.Status, _history));
    }

    /// <summary>The folder button on the Table tab. Empty sets it back to the default. The harness's own variable,
    /// when it is set, still comes first.</summary>
    public void SetHistoryFolder(string folder)
    {
        _settings.TestHistoryDir = folder.Trim();
        _store.Save(_settings);
        ReadHistory();
        Status = InGame.FromEnvironment() is { } named ? $"Saved, but {TestHistory.FolderVariable} is set, so the results are still read from {named}."
            : folder.Trim().Length > 0 ? $"In-game results are now read from {folder.Trim()}." : "In-game results are read from the default folder again.";
    }
    public string HistoryFolder => InGame.Folder(_settings.TestHistoryDir);

    /// <summary>Shows the table as the file now holds it, and marks the file so a later save can tell if it changed.</summary>
    private void ReloadTable(ModVm mod)
    {
        mod.Load(_store.LoadAssessment(mod.Status.Id), _store.LoadBackground(mod.Status.Id));
        mod.TableStamp = TableFile.Stamp(_store.AssessmentPath(mod.Status.Id));
    }

    /// <summary>Saves the selected row's ticked suites, and nothing else, to assessment.json. If the file changed
    /// since the table was read, nothing is written: the table is read again and the status line says so.</summary>
    private void SaveRowSuites()
    {
        if (Mod is not { Detail: { } detail } mod) return;
        if (mod.Busy.Length > 0) { Status = $"{mod.Title}: wait until Claude has finished with it, then save the row's test links."; return; }
        try
        {
            var chosen = detail.Chosen;
            var (outcome, stamp) = TableFile.SetSuites(_store.AssessmentPath(mod.Status.Id), new Dictionary<string, IReadOnlyList<string>> { [detail.Id] = chosen }, mod.TableStamp ?? "");
            if (outcome != TableFile.Outcome.Saved)
            {
                ReloadTable(mod);
                Status = $"{mod.Title}: nothing was saved, because the table's file changed since it was read. It has been read again; look at {detail.Id} and save once more.";
                return;
            }
            detail.Row.Suites = chosen;
            mod.TableStamp = stamp;
            mod.RowSaved();
            Status = $"{mod.Title}: {detail.Id} is linked to {(chosen.Count == 0 ? "no suite" : chosen.Count == 1 ? "1 suite" : $"{chosen.Count} suites")}.";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { Status = $"{mod.Title}: the test links were not saved. {ex.Message}"; }
    }

    private ModVm LoadMod(ModStatus status)
    {
        var vm = new ModVm(status);
        vm.Changed += SaveEdits;
        vm.FaultsChanged += SaveFaults;
        try { vm.Load(_store.LoadAssessment(status.Id), _store.LoadBackground(status.Id)); vm.BoardText = _store.LoadBoard(status.Id); vm.LoadFeatures(_store.LoadFeatures(status.Id)); }
        catch (InvalidDataException ex) { status.Attention = Attention.Failed; status.Note = ex.Message; }
        vm.TableStamp = TableFile.Stamp(_store.AssessmentPath(status.Id));
        vm.SetTests(InGame.For(status, _history));
        // Outside the try above: a faults file that cannot be read says so on its own tab, and the mod still loads.
        // The same goes for usage.json: a bad one becomes a line under "AI usage" on the Summary tab.
        LoadFaults(vm);
        LoadUsage(vm);
        // The source files are counted by the app, so a file the chat never mentions still shows.
        vm.SetSource(Reading.Files(Reading.SourceDir(_store, status.Id)));
        // A big mod's cut into parts. It is made here for a mod taken in before the app made one.
        vm.SetParts(Parts.TryEnsure(_store, status));
        LoadVersions(vm);
        return vm;
    }

    /// <summary>Reads changed.json and update-log.json into the mod's Summary tab. A file that cannot be read
    /// becomes a line there, and no update is offered.</summary>
    private void LoadVersions(ModVm mod)
    {
        try { mod.SetVersions(_store.LoadChanged(mod.Status.Id), _store.LoadUpdateLog(mod.Status.Id)); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { mod.SetVersions(null, [], ex.Message); }
    }

    /// <summary>Said in the New version window before anything is replaced.</summary>
    public string NewVersionNote => Mod is { } mod ? Versions.Before(_store, mod.Status) : "";

    /// <summary>Takes in a new version of the open mod, from a link, a zip or a folder. The old files move to
    /// previous and the Summary tab says what changed; the table, the features, the faults and the mod's step stay.
    /// Refused while Claude is busy with the mod.</summary>
    public async Task NewVersionAsync(string input)
    {
        if (Mod is not { } mod || _adding) return;
        if (mod.Busy.Length > 0) { Status = $"{mod.Title}: wait until Claude has finished with it, then take in the new version."; return; }
        _adding = true;
        mod.SetBusy("Taking in a new version");
        try
        {
            var report = new Progress<string>(s => Status = $"{mod.Title}: {s}…");
            var change = await Task.Run(() => _intake.NewVersionAsync(mod.Status, input, ((IProgress<string>)report).Report));
            mod.SetBusy("");
            ReloadMod(mod);
            Status = !change.Any ? $"{mod.Title} {change.To}: nothing changed in its source or its other files since {change.From}, so the table needs no update."
                : $"{mod.Title} is now {change.To}. {change.Counts()}" + (mod.CanUpdate ? " Press Update the table on its Summary tab." : "");
        }
        catch (Exception ex) { Status = $"{mod.Title}: {ex.Message}"; }
        finally { mod.SetBusy(""); _adding = false; }
    }

    /// <summary>Shows a mod again from its files, after a new version or an update changed several of them.</summary>
    private void ReloadMod(ModVm mod)
    {
        try
        {
            ReloadTable(mod);
            mod.LoadFeatures(_store.LoadFeatures(mod.Status.Id));
        }
        catch (InvalidDataException ex) { Status = $"{mod.Title}: {ex.Message}"; }
        mod.SetTests(InGame.For(mod.Status, _history));
        mod.SetSource(Reading.Files(Reading.SourceDir(_store, mod.Status.Id)));
        mod.SetParts(Parts.TryEnsure(_store, mod.Status));
        LoadVersions(mod);
        BuildCards();
    }

    /// <summary>Reads usage.json into the mod's Summary tab. A file that cannot be read becomes a line there.</summary>
    private void LoadUsage(ModVm mod)
    {
        try { mod.LoadUsage(UsageLog.Read(_store.UsagePath(mod.Status.Id))); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { mod.FailUsage(ex.Message); }
    }

    /// <summary>Counts what a finished request used, from the transcript of the session named in its done file, and
    /// adds the entry to the mod's usage.json. A transcript can be hundreds of megabytes, so it is read off the
    /// window's thread, and the request has already ended by then: nothing here can hold it up or fail it.</summary>
    private async Task RecordUsageAsync(JobVm job, ModVm mod, RequestResult result)
    {
        try
        {
            var (path, id, kind, end) = (_store.UsagePath(mod.Status.Id), job.Job.Id, job.Job.Kind, DateTimeOffset.Now);
            await Task.Run(() => UsageLog.Record(path, id, kind, result.Session, result.Started, end));
            if (Mods.Contains(mod)) LoadUsage(mod);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Status = $"{mod.Title}: the request's usage was not recorded. {ex.Message}"; }
    }

    /// <summary>Reads faults.json into the mod's Faults tab. A file that cannot be read becomes a line there.</summary>
    private void LoadFaults(ModVm mod, string note = "")
    {
        try { mod.LoadFaults(_store.LoadFaults(mod.Status.Id), note); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { mod.FailFaults(ex.Message, note); }
    }

    private void SaveFaults(ModVm mod)
    {
        if (mod.FaultsProblem.Length > 0) return;   // never over a file that could not be read
        try { _store.SaveFaults(mod.Status.Id, mod.FaultList); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = $"{mod.Title}: the faults were not saved. {ex.Message}"; }
    }

    private void BuildCards()
    {
        Cards.Clear();
        foreach (var m in Mods)
        {
            if (m.Busy.Length > 0) continue;
            Command show = new(() => { Mod = m; Tab = ModsTab; });
            if (m.Status.Attention == Attention.Failed) Cards.Add(new($"{m.Title} stopped", m.Status.Note, "Look at it", show));
            else if (m.Status.Attention == Attention.NeedsYou && m.Outdated)
                Cards.Add(new($"{m.Title} needs assessing again", "The Foundry now asks for more than its assessment answers.", "Open", show));
            else if (m.Status.Attention == Attention.NeedsYou && m.Status.Step == Step.Decide)
                Cards.Add(new($"{m.Title}: go ahead?", $"{m.Size}. Recommendation: {m.Recommendation}. {m.Assessment?.Why}", "Read and decide", show));
            else if (m.Status.Attention == Attention.NeedsYou) Cards.Add(new($"{m.Title} is ready to assess", "Claude reads the code and fills in the table, then a second pass looks for anything missed.", "Open", show));
        }
        foreach (var s in Shipped.Where(s => s.Mod.Support != SupportLevel.Retired && s.Result is { WillBreak: true }))
            Cards.Add(new($"{s.Name} will break", s.Headline, "See what is missing", new(() => { ShippedMod = s; Tab = ModsTab + 1; })));
        Raise(nameof(NeedsYouHeader));
    }

    private async Task AddAsync()
    {
        if (_adding) return;
        _adding = true;
        try
        {
            var report = new Progress<string>(s => Status = s + "…");
            var input = Input;
            var added = await Task.Run(() => _intake.AddAsync(input, ((IProgress<string>)report).Report));
            ReadHistory();
            var vm = LoadMod(added);
            Mods.Insert(0, vm);
            Mod = vm;
            Tab = ModsTab;
            Input = "";
            GuessPage(vm);
            Status = $"Added {added.Name}";
            BuildCards();
            AskAboutOurs(vm);
        }
        catch (Exception ex) { Status = ex.Message; }
        finally { _adding = false; }
    }

    /// <summary>Asks once per mod, after it is added, and again before a map if that was never answered: the map is
    /// where the answer is used. Not answering leaves it to be asked again, or set on the Summary tab.</summary>
    private void AskAboutOurs(ModVm mod)
    {
        if (mod.Status.OursAsked || mod.Busy.Length > 0 || AskOurs?.Invoke(mod.Title) is not { } choice) return;
        SetOurs(mod, choice);
    }

    /// <summary>The Summary tab's buttons: a repository, a local folder, or neither for none.</summary>
    public void SetOurs(OursChoice choice) { if (Mod is { } mod) SetOurs(mod, choice); }

    private void SetOurs(ModVm mod, OursChoice choice)
    {
        // A request on its way was given the old place, and its commit is recorded when it ends.
        if (mod.Busy.Length > 0) { Status = $"{mod.Title}: wait until Claude has finished with it, then set our own module."; return; }
        try { choice = choice.Checked(); }
        catch (OursCopyException ex) { Status = $"{mod.Title}: our own module was not changed. {ex.Message}"; return; }
        mod.SetOurs(choice);
        _oursChecked.Remove(mod);
        Status = choice.Repo.Length > 0 ? $"{mod.Title}: our own module is read from {choice.Repo} on GitHub, fetched before every Assess. Assess again to have the table say what it has built."
            : choice.Folder.Length > 0 ? $"{mod.Title}: our own module is read from {choice.Folder}. Assess again to have the table say what it has built."
            : $"{mod.Title}: recorded that we have no module of our own for it.";
    }

    public async Task AddPathAsync(string path) { Input = path; Tab = ModsTab; await AddAsync(); }

    private async Task RequestAsync(ModVm mod, string kind)
    {
        if (mod.Busy.Length > 0) return;
        mod.SetBusy("Getting it ready for Claude");
        try
        {
            if (!File.Exists(_store.BackgroundPath(mod.Status.Id))) await Task.Run(() => _intake.ListBackground(mod.Status));
            // parts.json is the app's: written again before every map, and checked against the source before any other request.
            mod.SetParts(await Task.Run(() => Parts.TryEnsure(_store, mod.Status, always: kind == RequestKind.Map)));
            if (RequestKind.KeepsStep(kind))
            {
                // A side job: it reads the finished table and leaves the mod's step and decision alone.
                // An old list is never applied again.
                if (kind == RequestKind.Fill) File.Delete(_store.FillPath(mod.Status.Id));
                if (kind == RequestKind.Tests) File.Delete(_store.TestsPath(mod.Status.Id));
                if (kind == RequestKind.Update)
                {
                    File.Delete(_store.UpdatePath(mod.Status.Id));
                    // Our own module is fetched as for a map, so the update never reads an old copy.
                    if (mod.HasOursRepo)
                    {
                        mod.SetBusy("Fetching our own module from GitHub");
                        try { await Task.Run(() => _ours.FetchAsync(mod.Status)); }
                        catch (OursCopyException ex) { mod.SetBusy(""); Status = $"{mod.Title} was not sent to Claude, because our own module could not be fetched. {ex.Message}"; return; }
                    }
                }
                var (what, wanted) = kind switch
                {
                    RequestKind.Update => ("Update the table", Instructions.Update(_store, mod.Status, mod.Changes ?? new(), mod.Unseen)),
                    RequestKind.Fill => ("Fill in weights", Instructions.Fill(_store, mod.Status)),
                    RequestKind.Tests => ("Propose test links", Instructions.Tests(_store, mod.Status, mod.Tests.Suites)),
                    _ => ("Board text", Instructions.Board(_store, mod.Status, mod.Total, To?.Version ?? "")),
                };
                var side = _requests.Send(mod.Status.Id, kind, wanted);
                Jobs.Insert(0, new(new() { Id = side.Id, Mod = mod.Title, What = what, Kind = kind }));
                SaveJobs();
                Tick();
                return;
            }
            // Our own module is fetched first, so the request never names an old copy. A fetch that fails stops here.
            var commit = "";
            if (mod.HasOursRepo)
            {
                mod.SetBusy("Fetching our own module from GitHub");
                commit = await Task.Run(() => _ours.FetchAsync(mod.Status));
            }
            if (kind == RequestKind.Map) _store.KeepPrevious(mod.Status.Id);   // so the new table's rows can keep what the old ones had
            else File.Delete(_store.FaultsReviewPath(mod.Status.Id));          // so an old second pass's faults are never taken for this one's
            var text = kind == RequestKind.Map ? Instructions.Map(_store, mod.Status, mod.Assessment) : Instructions.Review(_store, mod.Status, mod.Unseen,
                mod.Assessment is { } a ? Checklist.Recheck(_store.LoadBackground(mod.Status.Id), a, Random.Shared) : [], mod.Assessment);
            var request = _requests.Send(mod.Status.Id, kind, text);
            mod.Status.Step = kind == RequestKind.Map ? Step.Map : Step.Review;
            mod.Status.Attention = Attention.Working;
            mod.Status.Note = "";
            _store.Save(mod.Status);
            Jobs.Insert(0, new(new() { Id = request.Id, Mod = mod.Title, What = kind == RequestKind.Map ? "Map the mod" : "Second pass", Kind = kind, OursCommit = commit }));
            SaveJobs();
            Tick();
            BuildCards();
        }
        catch (OursCopyException ex)
        {
            mod.SetBusy("");
            Status = $"{mod.Title} was not sent to Claude, because our own module could not be fetched. {ex.Message}";
            if (mod.Status.Attention != Attention.Working) return;
            // The second pass follows the map by itself, so nobody pressed anything: leave it where it can be seen and started again.
            mod.Status.Attention = Attention.Failed;
            mod.Status.Note = "Our own module could not be fetched. " + ex.Message;
            _store.Save(mod.Status);
            mod.Refresh();
            BuildCards();
        }
        catch (Exception ex) { mod.SetBusy(""); Status = $"{mod.Title} was not sent to Claude: {ex.Message}"; }
    }

    private void Tick()
    {
        var listening = _requests.IsListening;
        var running = Jobs.Where(j => j.IsRunning).ToList();
        var working = running.Any(j => _requests.IsTaken(j.Job.Id));
        Connected = listening || working;
        Claude = working ? "Claude: working" : listening ? "Claude: connected" : "Claude: not connected";
        foreach (var job in running)
        {
            var mod = Mods.FirstOrDefault(m => m.Title == job.Mod);
            if (_requests.TryFinish(job.Job.Id) is { } result) { Finish(job, mod, result); continue; }
            var text = _requests.IsTaken(job.Job.Id) ? _requests.LastProgress(job.Job.Id) ?? "Claude has started" : Connected ? "Waiting its turn" : "Waiting for Claude to be connected";
            mod?.SetBusy(text);
            mod?.SetProgress(_requests.IsTaken(job.Job.Id) ? _requests.ProgressLines(job.Job.Id) : []);
            if (job.Job.Detail != text) { job.Job.Detail = text; job.Refresh(); }
        }
    }

    private void Finish(JobVm job, ModVm? mod, RequestResult result)
    {
        End(job, result.Ok ? "Done" : "Stopped", result.Detail);
        if (mod == null) return;
        if (job.Job.Kind.Length > 0) _ = RecordUsageAsync(job, mod, result);
        mod.SetBusy("");
        mod.SetProgress([]);
        if (job.Job.Kind == RequestKind.Board) { FinishBoard(mod, result); return; }
        if (job.Job.Kind == RequestKind.Fill) { FinishFill(mod, result); return; }
        if (job.Job.Kind == RequestKind.Tests) { FinishTests(mod, result); return; }
        if (job.Job.Kind == RequestKind.Update) { FinishUpdate(mod, result); return; }
        var next = false;
        if (result.Ok && job.Job.OursCommit.Length > 0 && mod.HasOursRepo)
        {
            mod.Status.OursRead = new(job.Job.OursCommit, DateTimeOffset.Now);
            _oursChecked.Remove(mod);
            _ = CheckOursAsync(mod);
        }
        try
        {
            if (!result.Ok) throw new InvalidDataException(result.Detail);
            var assessment = (mod.Status.Step == Step.Map ? _store.TakeRemap(mod.Status.Id) : _store.LoadAssessment(mod.Status.Id)) ?? throw new InvalidDataException("Claude reported done, but wrote no table.");
            if (mod.Status.Step == Step.Review)
            {
                var review = _store.LoadReview(mod.Status.Id) ?? throw new InvalidDataException("Claude reported done, but wrote no second pass.");
                var unmatched = AssessmentCheck.Merge(assessment, review);
                foreach (var c in unmatched) assessment.Risks.Add($"Second pass disagreed about {(c.Where.Length > 0 ? c.Where : c.Id)}: {c.Why}");
                _store.Save(mod.Status.Id, assessment);
                // The faults it found in our module. Whatever is wrong with that file, the second pass still stands.
                var faults = _store.MergeFaultsReview(mod.Status.Id, expected: mod.HasOursRepo || mod.HasOursFolder);
                LoadFaults(mod, faults ?? "");
                if (faults != null) Status = $"{mod.Title}: {faults}";
            }
            mod.Load(assessment, _store.LoadBackground(mod.Status.Id));
            mod.TableStamp = TableFile.Stamp(_store.AssessmentPath(mod.Status.Id));
            if (mod.Problems.Count > 0) throw new InvalidDataException($"The table is not complete ({mod.Problems.Count} problems).");
            next = mod.Status.Step == Step.Map;
            if (!next) { mod.Status.Step = Step.Decide; mod.Status.Attention = Attention.NeedsYou; }
        }
        catch (InvalidDataException ex) { mod.Status.Attention = Attention.Failed; mod.Status.Note = ex.Message; }
        _store.Save(mod.Status);
        mod.Refresh();
        if (next) _ = RequestAsync(mod, RequestKind.Review);
        BuildCards();
    }

    private void FinishBoard(ModVm mod, RequestResult result)
    {
        if (!result.Ok) { Status = $"The board text for {mod.Title} was not written: {result.Detail}"; return; }
        mod.BoardText = _store.LoadBoard(mod.Status.Id);
        IReadOnlyList<string> problems = BoardText.Problems(mod.BoardText, mod.Total);
        try
        {
            var features = _store.LoadFeatures(mod.Status.Id);
            mod.LoadFeatures(features);
            if (problems.Count == 0) problems = Feature.Problems(features, mod.Assessment?.Rows ?? []);
        }
        catch (InvalidDataException ex) { problems = [ex.Message]; }
        Status = problems.Count == 0 ? $"The board text and feature list for {mod.Title} are ready to read." : $"The board text for {mod.Title} needs a fix: {problems[0]}";
        mod.Refresh();
    }

    /// <summary>Applies fill.json to the table by row id. Like the board text, it never touches the mod's step or attention.</summary>
    private void FinishFill(ModVm mod, RequestResult result)
    {
        if (!result.Ok) { Status = $"The weights for {mod.Title} were not filled in: {result.Detail}"; return; }
        try
        {
            var assessment = _store.LoadAssessment(mod.Status.Id) ?? throw new InvalidDataException("the mod has no table.");
            var lines = _store.LoadFill(mod.Status.Id);
            var problems = AssessmentCheck.Fill(assessment, lines);
            _store.Save(mod.Status.Id, assessment);
            mod.Load(assessment, _store.LoadBackground(mod.Status.Id));
            mod.TableStamp = TableFile.Stamp(_store.AssessmentPath(mod.Status.Id));
            var left = assessment.Rows.Count(r => r.Weight.Length == 0);
            Status = lines.Count == 0 ? $"Claude reported done, but wrote no weights for {mod.Title}."
                : problems.Count > 0 ? $"The weights for {mod.Title} were filled in, but {problems.Count} lines were left out: {problems[0]}"
                : $"The weights for {mod.Title} are filled in." + (left > 0 ? $" {left} rows still have none." : "");
        }
        catch (InvalidDataException ex) { Status = $"The weights for {mod.Title} were not filled in: {ex.Message}"; }
    }

    /// <summary>Applies tests.json to the table by row id: only a row's suites, and only for the rows the chat
    /// names with a suite of this mod. Like the board text, it never touches the mod's step, its attention or a
    /// feature's state.</summary>
    private void FinishTests(ModVm mod, RequestResult result)
    {
        if (!result.Ok) { Status = $"The test links for {mod.Title} were not proposed: {result.Detail}"; return; }
        try
        {
            var assessment = _store.LoadAssessment(mod.Status.Id) ?? throw new InvalidDataException("the mod has no table.");
            var links = _store.LoadTests(mod.Status.Id) ?? throw new InvalidDataException("Claude reported done, but wrote no tests.json.");
            var plan = InGame.Plan(assessment, links, mod.Tests.Suites);
            TableFile.SetSuites(_store.AssessmentPath(mod.Status.Id), plan.Changes);
            ReloadTable(mod);
            var left = new[]
            {
                plan.UnknownRows > 0 ? $"{plan.UnknownRows} named no row of the table" : "",
                plan.UnknownSuites > 0 ? $"{plan.UnknownSuites} suite names are not suites of this mod" : "",
                plan.LeftAlone > 0 ? $"{plan.LeftAlone} rows were named with no usable suite and keep what they had" : "",
            }.Where(l => l.Length > 0).ToList();
            Status = $"Test links for {mod.Title}: {(plan.Changes.Count == 1 ? "1 row" : $"{plan.Changes.Count} rows")} linked, {plan.None} listed as having no suite."
                + (left.Count > 0 ? " Left out: " + string.Join("; ", left) + "." : "");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { Status = $"The test links for {mod.Title} were not taken in: {ex.Message}"; }
    }

    /// <summary>Applies update.json to the table: rows added, changed and dropped by id, dropped rows taken out
    /// of the feature list, and a line kept in update-log.json. It is not the second pass's merge, and like the
    /// board text it never touches the mod's step or attention. Nothing is published.</summary>
    private void FinishUpdate(ModVm mod, RequestResult result)
    {
        if (!result.Ok) { Status = $"The table for {mod.Title} was not updated: {result.Detail}"; return; }
        try
        {
            var entry = TableUpdates.Apply(_store, mod.Status);
            ReloadMod(mod);
            Status = $"{mod.Title}: {entry.Text()}";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { Status = $"The table for {mod.Title} was not updated: {ex.Message}"; }
    }

    private void SaveEdits(ModVm mod)
    {
        _store.Save(mod.Status);
        if (mod.HasFeatures) _store.SaveFeatures(mod.Status.Id, mod.FeatureList);
    }

    /// <summary>Sends the mod to the donation board: with <paramref name="text"/>, its size and "why it's this size"
    /// text as accepted here, plus the feature list when there is one; without, the feature list alone.</summary>
    private async Task PublishAsync(bool text)
    {
        if (Mod is not { } mod || _publishing) return;
        IReadOnlyList<string> problems = text ? BoardText.Problems(mod.BoardText, mod.Total) : [];
        if (problems.Count == 0 && mod.HasFeatures) problems = Feature.Problems(mod.FeatureList, mod.Assessment?.Rows ?? []);
        if (problems.Count == 0 && !text && !mod.HasFeatures) problems = ["There is no feature list yet."];
        if (problems.Count > 0) { Status = "Not published: " + problems[0]; return; }
        _publishing = true;
        try
        {
            if (text) _store.SaveBoard(mod.Status.Id, mod.BoardText);
            Status = $"Publishing {mod.Title}…";
            var result = await _board.PublishAsync(mod.Title, mod.Page, text ? mod.Assessment?.Size : null, text ? mod.BoardText : null,
                mod.HasFeatures ? Feature.ForBoard(mod.FeatureList, mod.Assessment?.Rows) : null);
            if (!result.Ok) { Status = $"Not published. {(result.Problem.StartsWith("The board's key") ? result.Problem : "The board: " + result.Problem)}"; return; }
            mod.Status.PublishedAt = DateTimeOffset.Now;
            _store.Save(mod.Status);
            mod.Refresh();
            Status = result.Created ? $"{mod.Title} was added to the board as hidden. Set its status on the board's admin page when it should show."
                : result.Status == "hidden" ? $"Published. {mod.Title} is hidden on the board, so nobody sees it yet."
                : $"Published. {mod.Title} is live on the board.";
        }
        finally { _publishing = false; }
    }

    private async Task RefreshAskedAsync()
    {
        if (_asking) return;
        _asking = true;
        AskedNote = "Checking…";
        try
        {
            var result = await _board.AskedAsync();
            AskedMods.Clear();
            foreach (var a in result.Mods) AskedMods.Add(new(a, Mods.FirstOrDefault(m => Same(m, a))));
            foreach (var m in Mods) GuessPage(m);
            Raise(nameof(AskedHeader));
            AskedNote = $"Checked {DateTime.Now:HH:mm}" + (result.Problem.Length > 0 ? ". " + result.Problem : "");
        }
        catch (Exception ex) { AskedNote = "Could not check: " + ex.Message; }
        finally { _asking = false; }
    }

    private static string Plain(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static bool Same(ModVm mod, Asked asked) =>
        (mod.Page.Length > 0 && Board.Match(null, mod.Page) == Board.Match(null, asked.Link)) || (Plain(mod.Title).Length > 0 && Plain(mod.Title) == Plain(asked.Name));

    /// <summary>Fills in a mod's page when it is not set: the link it was added from, else the page of the request with its name.</summary>
    private void GuessPage(ModVm mod)
    {
        if (mod.Page.Length > 0) return;
        if (Board.Site(mod.Status.Source) is "Nexus" or "Workshop") mod.Page = mod.Status.Source;
        else if (AskedMods.FirstOrDefault(a => a.Asked.Link.Length > 0 && Plain(a.Name) == Plain(mod.Title)) is { } asked) mod.Page = asked.Asked.Link;
    }

    private async Task UseAskedAsync(AskedVm asked)
    {
        if (asked.Mod is { } mod) { Mod = mod; Tab = ModsTab; return; }
        if (asked.CanAdd)
        {
            await AddPathAsync(asked.Asked.Link);
            await RefreshAskedAsync();
            return;
        }
        if (asked.Asked.Link.Length == 0) return;
        Open(asked.Asked.Link);
        Tab = ModsTab;
        Status = $"Download {asked.Name} from its page, then drop the zip on this window.";
    }

    /// <summary>Saves the text as edited and copies it. Text the board would refuse or cut is not copied.</summary>
    private void CopyBoardText()
    {
        if (Mod is not { } mod) return;
        var problems = BoardText.Problems(mod.BoardText, mod.Total);
        if (problems.Count > 0) { Status = "Not copied: " + problems[0]; return; }
        _store.SaveBoard(mod.Status.Id, mod.BoardText);
        Clipboard.SetText(mod.BoardText.Trim());
        Status = "Copied. Paste it into the mod's \"Why it's this size\" box on the board's admin page.";
    }

    private void Cancel(JobVm job)
    {
        if (!job.IsRunning) return;
        _requests.Cancel(job.Job.Id);
        End(job, "Cancelled", "");
        if (Mods.FirstOrDefault(m => m.Title == job.Mod) is not { } mod) return;
        mod.SetBusy("");
        mod.SetProgress([]);
        if (RequestKind.KeepsStep(job.Job.Kind)) return;
        mod.Status.Step = Step.Map;
        mod.Status.Attention = Attention.NeedsYou;
        _store.Save(mod.Status);
        mod.Refresh();
        BuildCards();
    }

    private void End(JobVm job, string outcome, string detail)
    {
        job.Job.EndedAt = DateTimeOffset.Now;
        job.Job.Outcome = outcome;
        job.Job.Detail = detail;
        job.Refresh();
        SaveJobs();
    }

    private void SaveJobs() => _store.Save(Jobs.Select(j => j.Job));

    private void Decide(string what, Attention attention)
    {
        if (Mod is not { CanDecide: true } mod) return;
        mod.Status.Decisions.Add(new(DateTimeOffset.Now, what, ""));
        mod.Status.Attention = attention;
        mod.Status.Step = attention == Attention.Approved ? Step.Build : Step.Decide;
        _store.Save(mod.Status);
        mod.Refresh();
        BuildCards();
        Status = $"{mod.Title}: {what}";
    }

    private void RemoveMod()
    {
        if (Mod is not { } mod || mod.Busy.Length > 0) return;
        if (MessageBox.Show($"Move {mod.Title}'s folder, with its table and decisions, to the Recycle Bin?", "Remove mod", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(_store.ModDir(mod.Status.Id),
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        Mods.Remove(mod);
        Mod = Mods.FirstOrDefault();
        BuildCards();
    }

    public async Task CheckAllAsync(string product, ShippedVm? only = null)
    {
        if (_checking) return;
        _checking = true;
        var what = product == Installs.Coop ? "Coop" : "game";
        try
        {
            var (from, to) = (From, To);
            if (product == Installs.Game)
            {
                var versions = _installs.Versions(Installs.Game);
                to = versions.LastOrDefault();
                from = versions.Count > 1 ? versions[^2] : to;
            }
            if (from == null || to == null) { Status = $"No {what} install was found on this PC."; return; }
            Status = $"Reading {from.Version} and {to.Version}…";
            var (old, now) = await Task.Run(() => (_installs.Load(from), _installs.Load(to)));
            if (from == to)
            {
                Status = product == Installs.Game ? $"Saved game {to.Version}. The next game update will be compared with it." : "Pick two different Coop versions to compare.";
                return;
            }
            foreach (var mod in Shipped.Where(s => s.Folder != null && (only == null ? s.Mod.Support != SupportLevel.Retired : s == only)))
            {
                Status = $"Checking {mod.Name}…";
                try { mod.Show(product, await Task.Run(() => _installs.Check(mod.Folder!, old, now)), from.Version, to.Version); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { mod.Fail(product, ex.Message); }
            }
            var broken = Shipped.Count(s => s.Result is { WillBreak: true });
            Status = $"Checked against {what} {to.Version}. " + (broken == 0 ? "Nothing the mods call directly is missing." : $"{broken} will break.") + " An in-game test is still needed.";
            BuildCards();
        }
        catch (Exception ex) { Status = ex.Message; }
        finally { _checking = false; }
    }

    private void MarkAsTested()
    {
        if (ShippedMod is not { } mod || To is not { } to) return;
        if (MessageBox.Show($"Record that {mod.Name} {mod.Version} passed an in-game test on Coop {to.Version}?\n\nOnly do this after a real test. The code check does not count.",
                "Mark as tested", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        mod.Mod.TestedCoop = to.Version;
        mod.Mod.TestedAt = DateTimeOffset.Now;
        _store.Save(Shipped.Select(s => s.Mod));
        mod.Refresh();
    }

    public void ToggleTheme()
    {
        Dark = !Dark;
        _settings.Dark = Dark;
        _store.Save(_settings);
        App.ApplyTheme(Dark);
        Raise(nameof(Dark));
    }

    private void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Status = "Windows could not open that. Use Copy message and paste it into a Claude Code chat instead."; }
    }
}
