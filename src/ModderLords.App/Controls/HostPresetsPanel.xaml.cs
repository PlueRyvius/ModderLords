using System.Windows.Controls;

namespace ModderLords.App.Controls;

/// <summary>The Host tab's mod presets: one row per mod, one button per preset. DataContext: LiveSettingsViewModel.</summary>
public partial class HostPresetsPanel : UserControl
{
    public HostPresetsPanel() => InitializeComponent();
}
