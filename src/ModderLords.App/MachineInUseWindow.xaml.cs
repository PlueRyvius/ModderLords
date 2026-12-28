using System.Windows;
using System.Windows.Controls;
using ModderLords.App.Localization;
using ModderLords.App.ViewModels;

namespace ModderLords.App;

/// <summary>Asks whether the host meant to manage a server that already runs on the machine they picked.</summary>
public partial class MachineInUseWindow : Window
{
    public MachineInUseWindow(string machine, string profile, IReadOnlyList<string> others)
    {
        InitializeComponent();
        Heading.Text = others.Count == 1
            ? Loc.F("{0} is already running {1}. What do you want to do?", machine, others[0])
            : Loc.F("{0} is already running {1} servers. What do you want to do?", machine, others.Count);
        Explain.Text = Loc.F("Managing a server opens its profile and connects to it. The other choice gives {0} a server of its own on {1}, on another join port.", profile, machine);
        foreach (var name in others)
        {
            // A TextBlock, so an underscore in a name is not taken for a shortcut key.
            var button = new Button { Content = new TextBlock { Text = Loc.F("Manage {0}", name) }, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10, 5, 10, 5), HorizontalContentAlignment = HorizontalAlignment.Left, IsDefault = others.Count == 1 };
            System.Windows.Automation.AutomationProperties.SetName(button, Loc.F("Manage {0}", name));
            button.Click += (_, _) => Close(new MachineChoice(name, Keep: false));
            ManageButtons.Children.Add(button);
        }
        KeepButton.Content = new TextBlock { Text = Loc.F("Run {0} there too", profile) };
        System.Windows.Automation.AutomationProperties.SetName(KeepButton, Loc.F("Run {0} there too", profile));
    }

    /// <summary>Closing the window any other way is Cancel.</summary>
    public MachineChoice Choice { get; private set; } = new(null, Keep: false);

    private void Keep_Click(object sender, RoutedEventArgs e) => Close(new MachineChoice(null, Keep: true));

    private void Close(MachineChoice choice) { Choice = choice; Close(); }
}
