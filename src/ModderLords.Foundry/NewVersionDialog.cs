using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ModderLords.Foundry.App;

/// <summary>Asks where a newer download of a mod is: a zip, a folder, or the link it first came from. It says what
/// happens to the files that are there now before anything is chosen. Nothing is read here.</summary>
public sealed class NewVersionDialog : Window
{
    private string? _answer;

    public NewVersionDialog(Window owner, string mod, string version, string before, string source)
    {
        Owner = owner;
        Title = "New version";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBackground");
        SetResourceReference(ForegroundProperty, "Foreground");

        var page = new StackPanel { Margin = new(16) };
        page.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"Take in a newer download of {mod}{(version.Length > 0 ? $", which is {version} here now" : "")}.\n\n"
                + before + "\n\n"
                + "The Foundry then lists which files were added, removed and changed. The table, the feature list, the faults, the usage and the board text stay as they are, and so do the mod's step and your decision. "
                + "If the new download cannot be read, nothing is changed.",
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        buttons.Children.Add(Button("Choose zip…", () =>
        {
            var dialog = new OpenFileDialog { Title = "Choose the new download", Filter = "Mod archives|*.zip;*.7z;*.rar" };
            if (dialog.ShowDialog(this) == true) Close(dialog.FileName);
        }, isDefault: true));
        buttons.Children.Add(Button("Choose folder…", () =>
        {
            var dialog = new OpenFolderDialog { Title = "Choose the new version's folder" };
            if (dialog.ShowDialog(this) == true) Close(dialog.FolderName);
        }));
        // A mod that came from GitHub or the Workshop can be fetched from there again.
        var site = Board.Site(source);
        if (site is "GitHub" or "Workshop")
            buttons.Children.Add(Button(site == "GitHub" ? "Get it from GitHub again" : "Read it from the Workshop again", () => Close(source)));
        buttons.Children.Add(Button("Cancel", () => Close(null), isCancel: true));
        page.Children.Add(buttons);
        Content = page;
    }

    /// <summary>Shows the dialog. Null: closed without a choice.</summary>
    public string? Ask() { ShowDialog(); return _answer; }

    private void Close(string? answer) { _answer = answer; Close(); }

    private static Button Button(string text, Action run, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button { Content = text, Padding = new(12, 4, 12, 4), Margin = new(6, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
        button.Click += (_, _) => run();
        return button;
    }
}
