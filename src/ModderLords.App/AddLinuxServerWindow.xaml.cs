using System.Windows;
using ModderLords.App.Localization;
using ModderLords.Remote;

namespace ModderLords.App;

/// <summary>
/// Adds a Linux machine to host on (<see cref="RemoteHosts"/>): logs in once with the password, shows the machine's
/// SSH key to confirm, and installs ModderLords' own key (<see cref="RemoteKeys"/>), so the password is never needed
/// or kept. Setting the machine up for a profile happens at its first launch.
/// </summary>
public partial class AddLinuxServerWindow : Window
{
    /// <summary>The machine added, once the dialog closes with OK.</summary>
    public RemoteHost? Added { get; private set; }

    public AddLinuxServerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => { NameBox.Focus(); FieldChanged(this, null!); };
    }

    /// <summary>Why the fields cannot be used yet, or null.</summary>
    internal static string? Problem(string name, string address, string port, string user)
    {
        if (string.IsNullOrWhiteSpace(name)) return Loc.T("Give the machine a name.");
        if (string.IsNullOrWhiteSpace(address)) return Loc.T("Enter the machine's address.");
        if (address.Trim().Contains(' ')) return Loc.T("The address has a space in it.");
        if (!int.TryParse(port, out var p) || p is < 1 or > 65535) return Loc.T("The SSH port is a number from 1 to 65535.");
        if (string.IsNullOrWhiteSpace(user)) return Loc.T("Enter the user to log in as.");
        return null;
    }

    private void FieldChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (NameBox is null || AddressBox is null || PortBox is null || UserBox is null || AddButton is null) return;
        var problem = Problem(NameBox.Text, AddressBox.Text, PortBox.Text, UserBox.Text);
        // Empty fields say nothing until the host has typed something; a dead button is explained once they have.
        ProblemText.Text = problem ?? "";
        ProblemText.Visibility = problem is null || (NameBox.Text.Length == 0 && AddressBox.Text.Length == 0) ? Visibility.Collapsed : Visibility.Visible;
        AddButton.IsEnabled = problem is null;
    }

    private async void Add(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var address = AddressBox.Text.Trim();
        var user = UserBox.Text.Trim();
        if (Problem(name, address, PortBox.Text, user) is not null) return;
        var port = int.Parse(PortBox.Text);
        var password = PasswordBox.Password;
        if (RemoteHosts.Find(name) is { } existing && existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            MessageBox.Show(this, Loc.F("A machine named {0} is already added ({1}). Replace it?", existing.Name, existing.Describe()),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        SetBusy(true, Loc.F("Connecting to {0}…", address));
        try
        {
            var (host, system) = await Task.Run(() =>
            {
                using var shell = RemoteShell.ConnectFirstTime(name, address, port, user, password.Length > 0 ? password : null, null,
                    fingerprint => Dispatcher.Invoke(() => MessageBox.Show(this,
                        Loc.F("The machine at {0} identifies itself with this SSH key:\n\nSHA256:{1}\n\nIf you set the machine up yourself, or your provider shows this key, it is the machine you mean. ModderLords remembers it and refuses to connect if it ever changes.\n\nTrust this machine?", address, fingerprint),
                        Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes));
                var added = new RemoteHost(name, address, port, user, shell.HostKeySha256);
                RemoteHosts.Save(added);
                var who = shell.Run("uname -m; . /etc/os-release 2>/dev/null && echo \"$PRETTY_NAME\"").Output.Trim();
                return (added, who);
            });
            Added = host;
            var lines = system.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var arch = lines.ElementAtOrDefault(0) ?? "";
            var os = lines.ElementAtOrDefault(1) ?? "";
            var note = arch is "x86_64" or "" ? "" : "\n\n" + Loc.F("This machine is {0}. The Bannerlord server runs on x86-64 (64-bit Intel or AMD) only, so it will not start there.", arch);
            MessageBox.Show(this, Loc.F("{0} is added ({1}). ModderLords' key is installed, so the password is not needed again.\n\nYour servers on the Host tab lists what runs there. To run the open profile there, press Launch server: the first launch sets the machine up, which downloads TaleWorlds' server (about 2 GB) and sends Coop and your mods.", name, os.Length > 0 ? os : host.Describe()) + note,
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            SetBusy(false, "");
            ProblemText.Text = Loc.T("Could not add the machine: ") + ex.Message;
            ProblemText.Visibility = Visibility.Visible;
        }
    }

    private void SetBusy(bool busy, string text)
    {
        AddButton.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
        NameBox.IsEnabled = AddressBox.IsEnabled = PortBox.IsEnabled = UserBox.IsEnabled = PasswordBox.IsEnabled = !busy;
        ProgressText.Text = text;
        ProgressText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (busy) ProblemText.Visibility = Visibility.Collapsed;
    }
}
