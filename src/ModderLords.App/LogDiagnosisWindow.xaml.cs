using System.IO;
using System.Windows;
using ModderLords.App.Localization;
using ModderLords.Core.Drops;

namespace ModderLords.App;

/// <summary>What dropped logs say (<see cref="LogDiagnosis"/>): read-only, with a Copy button.</summary>
public partial class LogDiagnosisWindow : Window
{
    public LogDiagnosisWindow(LogDiagnosis diagnosis, string path)
    {
        InitializeComponent();
        Source.Text = Path.GetFileName(path.TrimEnd('\\', '/'));
        Report.Text = diagnosis.ToText();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Report.Text);
            CopyButton.Content = Loc.T("Copied");
        }
        catch (System.Runtime.InteropServices.ExternalException) { CopyButton.Content = Loc.T("Copy failed; try again"); }
    }
}
