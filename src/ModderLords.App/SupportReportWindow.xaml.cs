using System.Windows;
using ModderLords.App.Localization;
using ModderLords.Core.Support;

namespace ModderLords.App;

/// <summary>
/// I have a problem: first reads the last game session's logs and names the mod most likely behind an error, with a
/// button to turn it off; then, under "Still stuck?", the player's own description (for problems that are not a
/// crash) and the support bundle for GitHub or the maintainer.
/// </summary>
public partial class SupportReportWindow : Window
{
    public SupportSaveChoice SelectedSave => SaveBox.SelectedItem as SupportSaveChoice
        ?? new SupportSaveChoice("None", null);

    /// <summary>True when the player pressed Send to ModderLords rather than creating the bundle for GitHub.</summary>
    public bool SendChosen { get; private set; }

    private readonly SupportReportContext _context;
    private readonly Func<string, bool>? _disableMod;
    private readonly bool _hosting;
    private TriageError? _cause;

    /// <param name="disableMod">Turns a mod off in the current profile and saves it; false when it is not in the list.</param>
    /// <param name="hosting">Host mode: the server's logs are read too, so "ask the host" makes no sense.</param>
    internal SupportReportWindow(SupportReportContext context, bool canSend = true, Func<string, bool>? disableMod = null, bool hosting = false)
    {
        InitializeComponent();
        _context = context;
        _disableMod = disableMod;
        _hosting = hosting;
        CategoriesGrid.ItemsSource = context.Categories;
        if (SinceItWorked.Lines(hosting ? LaunchRecord.Server : LaunchRecord.Game) is { } since)
        {
            SinceWhen.Text = since[0];
            SinceList.ItemsSource = since.Skip(1).ToList();
            SincePanel.Visibility = Visibility.Visible;
        }
        var chose = ChoseItem.Notable(DecisionRecord.Latest());
        ChoseList.ItemsSource = chose;
        ChosePanel.Visibility = chose.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveBox.ItemsSource = context.SaveChoices;
        SaveBox.SelectedIndex = 0;
        SaveBox.IsEnabled = !context.ServerRunning && context.SaveChoices.Count > 1;
        SaveNote.Text = context.ServerRunning
            ? "Stop the server before including a save; a live save may be changing. Safe save metadata is still included."
            : context.SaveChoices.Count > 1
                ? "No save is included by default. Choose one only when reproducing the problem requires campaign state."
                : "No server save was found. Safe metadata will be included when one is available.";
        // MODDERLORDS_SERVER_REPORTS=off switches uploads off too.
        SendButton.IsEnabled = canSend;
        SendNote.Visibility = canSend ? Visibility.Visible : Visibility.Collapsed;
        Loaded += async (_, _) => await DiagnoseAsync();
    }

    private async Task DiagnoseAsync()
    {
        TriageReport report;
        try { report = await Task.Run(_context.RunTriage); }
        catch (Exception ex)
        {
            DiagnosisStatus.Text = Loc.T("Could not read the logs: ") + ex.Message;
            ReportExpander.IsExpanded = true;
            return;
        }
        _context.Triage = report;
        ShowDiagnosis(report);
    }

    private void ShowDiagnosis(TriageReport report)
    {
        _cause = report.LikelyCause;
        if (_cause is null)
        {
            DiagnosisStatus.Text = report.Errors.Count == 0
                ? Loc.T("No errors were found in your last game session.")
                : Loc.F("Your last game session logged {0} kind(s) of error, but none comes from a mod's own code.", report.Errors.Count);
            if (!_hosting)
                DiagnosisStatus.Text += " " + Loc.T("If you play on someone else's server, the error may be on their side: ask the host to open I have a problem too.");
            DiagnosisStatus.Text += " " + Loc.T("If something else went wrong, describe it below and send a report: the maintainer will look.");
            ReportExpander.IsExpanded = true;
            DescriptionBox.Focus();
            return;
        }

        DiagnosisStatus.Text = Loc.F("Checked {0} log file(s) from your last game session.", report.FilesRead.Count);
        var where = CrashTriage.Activity(_cause.GameState);
        CauseHeadline.Text = where is null
            ? Loc.F("Likely cause: {0}", _cause.ModuleId!)
            : Loc.F("Likely cause: {0}, which failed {1}", _cause.ModuleId!, Loc.T(where));
        var hint = CrashTriage.Hint(_cause.Type);
        CauseHint.Text = hint.Length > 0 ? Loc.T(hint) : "";
        CauseHint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CauseDetails.Text = $"{_cause.Type}{(_cause.Detail.Length > 0 ? ": " + _cause.Detail : "")}\n" +
                            $"at {_cause.BlamedFrame}\n" +
                            Loc.F("Seen {0} time(s).", _cause.Count);
        DisableButton.Content = Loc.F("Turn off {0}", _cause.ModuleId!);
        DisableButton.ToolTip = Loc.T("Unticks the mod in this profile and saves the profile. Tick it again on the Mods tab to undo.");
        DisableButton.Visibility = _disableMod is null ? Visibility.Collapsed : Visibility.Visible;
        // Coop and the libraries other mods need cannot simply be turned off; the bundle is the way forward there.
        DisableButton.IsEnabled = !_cause.ModuleId!.Equals("Coop", StringComparison.OrdinalIgnoreCase)
                                  && !_cause.ModuleId.StartsWith("Bannerlord.", StringComparison.OrdinalIgnoreCase);
        DisableNote.Text = _hosting
            ? Loc.T("Turning a mod off changes what everyone on your server needs: players get the new mod list when they join.")
            : Loc.T("In co-op your mods must match the host's: ask the host to turn it off as well.");
        CausePanel.Visibility = Visibility.Visible;
    }

    private void Disable_Click(object sender, RoutedEventArgs e)
    {
        if (_cause?.ModuleId is not { } id || _disableMod is null) return;
        if (_disableMod(id))
        {
            DisableButton.IsEnabled = false;
            DisableNote.Text = Loc.F("{0} is turned off in this profile. Start the game again to check the problem is gone.", id);
        }
        else DisableNote.Text = Loc.F("{0} is not ticked in this profile. It may be loaded by another profile or by the host.", id);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_context.Triage is { } report)
            try { Clipboard.SetText(CrashTriage.Format(report)); } catch { }
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        _context.Description = DescriptionBox.Text;
        DialogResult = true;
        Close();
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        SendChosen = true;
        _context.Description = DescriptionBox.Text;
        DialogResult = true;
        Close();
    }
}
