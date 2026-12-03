using System.Windows.Controls;

namespace ModderLords.App.Controls;

/// <summary>The banner that asks whether to send a crash's logs too. DataContext: HostViewModel.</summary>
public partial class CrashLogsBanner : UserControl
{
    public CrashLogsBanner() => InitializeComponent();
}
